using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace AIQuotaHUD
{
    public class QuotaHistoryPoint
    {
        public long ts { get; set; }
        public int pct { get; set; }
    }

    public class WeeklySummary
    {
        public Dictionary<string, int> ConsumedByProvider { get; set; }
        public int PeakLocalHour { get; set; }
        public int TotalSamples { get; set; }

        public WeeklySummary()
        {
            ConsumedByProvider = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            PeakLocalHour = -1;
            TotalSamples = 0;
        }
    }

    public class HistoryStore
    {
        private const long SevenDaysSeconds = 7L * 86400L;
        private const int MaxSamplesPerKey = 500;
        private static readonly DateTime UnixEpoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private readonly object _sync = new object();
        private readonly string _filePath;
        private Dictionary<string, List<QuotaHistoryPoint>> _series;

        public HistoryStore(string filePath)
        {
            _filePath = string.IsNullOrEmpty(filePath) ? AppSettings.GetHistoryPath() : filePath;
            _series = new Dictionary<string, List<QuotaHistoryPoint>>(StringComparer.OrdinalIgnoreCase);
            Load();
        }

        public static long ToUnixSeconds(DateTime utcNow)
        {
            DateTime utc = utcNow.Kind == DateTimeKind.Utc ? utcNow : utcNow.ToUniversalTime();
            if (utc <= UnixEpoch) return 0;
            return (long)(utc - UnixEpoch).TotalSeconds;
        }

        public static DateTime FromUnixSeconds(long unixSec)
        {
            return UnixEpoch.AddSeconds(unixSec);
        }

        public static string MakeBucketKey(ProviderId provider, string bucketId)
        {
            return string.Format("{0}:{1}", provider.ToString().ToLowerInvariant(), (bucketId ?? string.Empty).ToLowerInvariant());
        }

        public void Load()
        {
            lock (_sync)
            {
                _series = new Dictionary<string, List<QuotaHistoryPoint>>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    if (!File.Exists(_filePath)) return;
                    string json = File.ReadAllText(_filePath);
                    if (string.IsNullOrWhiteSpace(json)) return;
                    JavaScriptSerializer serializer = new JavaScriptSerializer();
                    Dictionary<string, List<QuotaHistoryPoint>> parsed =
                        serializer.Deserialize<Dictionary<string, List<QuotaHistoryPoint>>>(json);
                    if (parsed != null)
                    {
                        foreach (KeyValuePair<string, List<QuotaHistoryPoint>> kv in parsed)
                        {
                            if (kv.Value != null)
                            {
                                _series[kv.Key] = kv.Value;
                            }
                        }
                    }
                }
                catch
                {
                    _series = new Dictionary<string, List<QuotaHistoryPoint>>(StringComparer.OrdinalIgnoreCase);
                }
            }
        }

        public void Save()
        {
            lock (_sync)
            {
                try
                {
                    string dir = Path.GetDirectoryName(_filePath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }
                    JavaScriptSerializer serializer = new JavaScriptSerializer();
                    string json = serializer.Serialize(_series);
                    File.WriteAllText(_filePath, json);
                }
                catch
                {
                    // Never crash UI on persistence errors
                }
            }
        }

        public void RecordSample(string key, int pct, DateTime utcTime)
        {
            if (string.IsNullOrEmpty(key)) return;
            long ts = ToUnixSeconds(utcTime);
            if (ts <= 0) return;
            if (pct < 0) pct = 0;
            if (pct > 100) pct = 100;

            lock (_sync)
            {
                List<QuotaHistoryPoint> list;
                if (!_series.TryGetValue(key, out list) || list == null)
                {
                    list = new List<QuotaHistoryPoint>();
                    _series[key] = list;
                }

                bool shouldAdd = false;
                if (list.Count == 0)
                {
                    shouldAdd = true;
                }
                else
                {
                    QuotaHistoryPoint last = list[list.Count - 1];
                    if ((ts - last.ts) >= 300 || Math.Abs(pct - last.pct) >= 1)
                    {
                        shouldAdd = true;
                    }
                }

                if (shouldAdd)
                {
                    list.Add(new QuotaHistoryPoint { ts = ts, pct = pct });
                    PruneListLocked(list, ts);
                }
            }
        }

        public void RecordSnapshot(MultiQuotaSnapshot snap)
        {
            if (snap == null || snap.IsDemo || snap.Providers == null) return;
            DateTime utcNow = snap.FetchedAtUtc.Year > 1971 ? snap.FetchedAtUtc : DateTime.UtcNow;
            long nowTs = ToUnixSeconds(utcNow);
            bool anyAdded = false;

            lock (_sync)
            {
                for (int i = 0; i < snap.Providers.Count; i++)
                {
                    ProviderSnapshot p = snap.Providers[i];
                    if (p.Status != ProviderStatus.Ok || p.Buckets == null) continue;
                    for (int j = 0; j < p.Buckets.Count; j++)
                    {
                        QuotaBucket b = p.Buckets[j];
                        if (b.Disabled) continue;
                        string key = MakeBucketKey(p.Provider, b.Id);

                        List<QuotaHistoryPoint> list;
                        if (!_series.TryGetValue(key, out list) || list == null)
                        {
                            list = new List<QuotaHistoryPoint>();
                            _series[key] = list;
                        }

                        bool shouldAdd = list.Count == 0;
                        if (!shouldAdd)
                        {
                            QuotaHistoryPoint last = list[list.Count - 1];
                            if ((nowTs - last.ts) >= 300 || Math.Abs(b.Percent - last.pct) >= 1)
                            {
                                shouldAdd = true;
                            }
                        }

                        if (shouldAdd)
                        {
                            list.Add(new QuotaHistoryPoint { ts = nowTs, pct = b.Percent });
                            PruneListLocked(list, nowTs);
                            anyAdded = true;
                        }
                    }
                }
            }

            if (anyAdded)
            {
                Save();
            }
        }

        private static void PruneListLocked(List<QuotaHistoryPoint> list, long nowTs)
        {
            long cutoff = nowTs - SevenDaysSeconds;
            int removeBefore = 0;
            while (removeBefore < list.Count && list[removeBefore].ts < cutoff)
            {
                removeBefore++;
            }
            if (removeBefore > 0)
            {
                list.RemoveRange(0, removeBefore);
            }
            if (list.Count > MaxSamplesPerKey)
            {
                list.RemoveRange(0, list.Count - MaxSamplesPerKey);
            }
        }

        public TimeSpan? EstimateTimeToEmpty(string key, DateTime utcNow)
        {
            long nowTs = ToUnixSeconds(utcNow);
            long windowStart = nowTs - 3600;

            lock (_sync)
            {
                List<QuotaHistoryPoint> list;
                if (!_series.TryGetValue(key, out list) || list == null || list.Count < 2)
                {
                    return null;
                }

                QuotaHistoryPoint oldest = null;
                QuotaHistoryPoint newest = null;
                for (int i = 0; i < list.Count; i++)
                {
                    QuotaHistoryPoint pt = list[i];
                    if (pt.ts < windowStart || pt.ts > nowTs) continue;
                    if (oldest == null) oldest = pt;
                    newest = pt;
                }

                if (oldest == null || newest == null) return null;
                double elapsedMin = (newest.ts - oldest.ts) / 60.0;
                if (elapsedMin < 2.0 || newest.pct <= 0) return null;

                double drop = oldest.pct - newest.pct;
                double dropPerMin = drop / elapsedMin;
                if (dropPerMin < 0.05) return null;

                double minsLeft = newest.pct / dropPerMin;
                if (minsLeft > 720.0) return null;
                if (minsLeft < 1.0) minsLeft = 1.0;

                return TimeSpan.FromMinutes(minsLeft);
            }
        }

        public List<int> GetSparklinePoints(string key, int maxPoints)
        {
            List<int> result = new List<int>();
            if (maxPoints < 2) maxPoints = 2;

            lock (_sync)
            {
                List<QuotaHistoryPoint> list;
                if (!_series.TryGetValue(key, out list) || list == null || list.Count == 0)
                {
                    return result;
                }

                if (list.Count <= maxPoints)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        result.Add(list[i].pct);
                    }
                    return result;
                }

                for (int i = 0; i < maxPoints; i++)
                {
                    int idx = (int)Math.Round((double)i * (list.Count - 1) / (maxPoints - 1));
                    if (idx < 0) idx = 0;
                    if (idx >= list.Count) idx = list.Count - 1;
                    result.Add(list[idx].pct);
                }
                return result;
            }
        }

        public static List<int> GetDemoSparkline(string key)
        {
            string low = (key ?? string.Empty).ToLowerInvariant();
            if (low.IndexOf("claude") >= 0)
            {
                return new List<int> { 96, 92, 88, 82, 76, 70, 64, 58 };
            }
            if (low.IndexOf("codex") >= 0)
            {
                return new List<int> { 98, 95, 92, 89, 86, 82, 78, 74 };
            }
            return new List<int> { 100, 98, 95, 92, 90, 88, 86, 84 };
        }

        public WeeklySummary GetWeeklySummary(DateTime utcNow)
        {
            WeeklySummary summary = new WeeklySummary();
            long cutoff = ToUnixSeconds(utcNow) - SevenDaysSeconds;
            int[] hourWeights = new int[24];

            lock (_sync)
            {
                foreach (KeyValuePair<string, List<QuotaHistoryPoint>> kv in _series)
                {
                    List<QuotaHistoryPoint> list = kv.Value;
                    if (list == null || list.Count == 0) continue;

                    string providerName = ExtractProviderDisplayName(kv.Key);
                    int consumed = 0;
                    QuotaHistoryPoint prev = null;

                    for (int i = 0; i < list.Count; i++)
                    {
                        QuotaHistoryPoint pt = list[i];
                        if (pt.ts < cutoff) continue;
                        summary.TotalSamples++;
                        if (prev != null)
                        {
                            int delta = prev.pct - pt.pct;
                            if (delta > 0)
                            {
                                consumed += delta;
                                int localHour = FromUnixSeconds(pt.ts).ToLocalTime().Hour;
                                if (localHour >= 0 && localHour < 24)
                                {
                                    hourWeights[localHour] += delta;
                                }
                            }
                        }
                        prev = pt;
                    }

                    if (consumed > 0)
                    {
                        int cur = 0;
                        summary.ConsumedByProvider.TryGetValue(providerName, out cur);
                        summary.ConsumedByProvider[providerName] = cur + consumed;
                    }
                }
            }

            int bestHour = -1;
            int bestWeight = 0;
            for (int h = 0; h < 24; h++)
            {
                if (hourWeights[h] > bestWeight)
                {
                    bestWeight = hourWeights[h];
                    bestHour = h;
                }
            }
            summary.PeakLocalHour = bestHour;
            return summary;
        }

        private static string ExtractProviderDisplayName(string key)
        {
            string low = (key ?? string.Empty).ToLowerInvariant();
            if (low.StartsWith("antigravity:")) return "Antigravity";
            if (low.StartsWith("claude:")) return "Claude";
            if (low.StartsWith("codex:")) return "Codex";
            return "Other";
        }
    }

    public class AlertNotification
    {
        public string Title { get; set; }
        public string Body { get; set; }
        public bool IsReset { get; set; }
        public ProviderId Provider { get; set; }
        public string BucketId { get; set; }
    }

    public class AlertEngine
    {
        private readonly Dictionary<string, int> _lastPctByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _lowAlertedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public List<AlertNotification> Evaluate(MultiQuotaSnapshot snap, AppSettings settings)
        {
            List<AlertNotification> alerts = new List<AlertNotification>();
            if (snap == null || snap.IsDemo || settings == null || !settings.EnableAlerts || snap.Providers == null)
            {
                return alerts;
            }

            int threshold = settings.AlertThresholdPercent;

            for (int i = 0; i < snap.Providers.Count; i++)
            {
                ProviderSnapshot p = snap.Providers[i];
                if (p.Status != ProviderStatus.Ok || p.Buckets == null) continue;

                for (int j = 0; j < p.Buckets.Count; j++)
                {
                    QuotaBucket b = p.Buckets[j];
                    if (b.Disabled) continue;

                    string key = HistoryStore.MakeBucketKey(p.Provider, b.Id);
                    string bucketLabel = I18n.LocalizeBucketLabel(b);

                    int prevPct;
                    bool hasPrev = _lastPctByKey.TryGetValue(key, out prevPct);

                    // 1. Recovery / Reset notification
                    if (hasPrev && prevPct < 60 && b.Percent >= 90 && (b.Percent - prevPct) >= 35)
                    {
                        _lowAlertedKeys.Remove(key);
                        alerts.Add(new AlertNotification
                        {
                            Title = I18n.Tf("alert_reset_title", p.DisplayName),
                            Body = I18n.Tf("alert_reset_body", bucketLabel, b.Percent),
                            IsReset = true,
                            Provider = p.Provider,
                            BucketId = b.Id
                        });
                    }
                    // 2. Low-quota warning with hysteresis
                    else if (b.Percent < threshold)
                    {
                        if (!_lowAlertedKeys.Contains(key))
                        {
                            _lowAlertedKeys.Add(key);
                            string body = I18n.Tf("alert_low_body", bucketLabel, b.Percent);
                            ProviderSnapshot alt = FindBestAlternative(snap, p.Provider);
                            if (alt != null)
                            {
                                QuotaBucket altBucket = alt.GetPrimaryBucket();
                                if (altBucket != null)
                                {
                                    body = body + " " + I18n.Tf("alert_low_switch", alt.DisplayName, altBucket.Percent);
                                }
                            }

                            alerts.Add(new AlertNotification
                            {
                                Title = I18n.Tf("alert_low_title", bucketLabel, b.Percent),
                                Body = body,
                                IsReset = false,
                                Provider = p.Provider,
                                BucketId = b.Id
                            });
                        }
                    }
                    else if (b.Percent >= threshold + 10)
                    {
                        _lowAlertedKeys.Remove(key);
                    }

                    _lastPctByKey[key] = b.Percent;
                }
            }

            return alerts;
        }

        private static ProviderSnapshot FindBestAlternative(MultiQuotaSnapshot snap, ProviderId exclude)
        {
            ProviderSnapshot best = null;
            int bestPct = 39;

            for (int i = 0; i < snap.Providers.Count; i++)
            {
                ProviderSnapshot candidate = snap.Providers[i];
                if (candidate.Provider == exclude || candidate.Status != ProviderStatus.Ok) continue;
                QuotaBucket primary = candidate.GetPrimaryBucket();
                if (primary != null && primary.Percent > bestPct)
                {
                    bestPct = primary.Percent;
                    best = candidate;
                }
            }
            return best;
        }
    }
}
