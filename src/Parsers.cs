using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace AIQuotaHUD
{
    internal static class JsonHelpers
    {
        public static string StripBom(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            string clean = text.Trim();
            if (clean.Length > 0 && clean[0] == '\uFEFF')
            {
                clean = clean.Substring(1).Trim();
            }
            return clean;
        }

        public static Dictionary<string, object> TryDeserializeObject(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string clean = StripBom(text);
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = 8 * 1024 * 1024;

            try
            {
                object obj = serializer.DeserializeObject(clean);
                Dictionary<string, object> dict = obj as Dictionary<string, object>;
                if (dict != null) return dict;
            }
            catch
            {
                // Fallback to brace slice
            }

            int firstBrace = clean.IndexOf('{');
            int lastBrace = clean.LastIndexOf('}');
            if (firstBrace >= 0 && lastBrace > firstBrace)
            {
                string slice = clean.Substring(firstBrace, lastBrace - firstBrace + 1);
                try
                {
                    object obj2 = serializer.DeserializeObject(slice);
                    return obj2 as Dictionary<string, object>;
                }
                catch
                {
                    return null;
                }
            }
            return null;
        }

        public static object GetObject(Dictionary<string, object> dict, params string[] keys)
        {
            if (dict == null || keys == null) return null;
            for (int i = 0; i < keys.Length; i++)
            {
                string target = keys[i];
                if (dict.ContainsKey(target))
                {
                    return dict[target];
                }
                foreach (KeyValuePair<string, object> kv in dict)
                {
                    if (string.Equals(kv.Key, target, StringComparison.OrdinalIgnoreCase))
                    {
                        return kv.Value;
                    }
                }
            }
            return null;
        }

        public static string GetString(Dictionary<string, object> dict, params string[] keys)
        {
            object raw = GetObject(dict, keys);
            return raw != null ? raw.ToString().Trim() : string.Empty;
        }

        public static bool GetBool(Dictionary<string, object> dict, params string[] keys)
        {
            object raw = GetObject(dict, keys);
            if (raw == null) return false;
            try
            {
                return Convert.ToBoolean(raw, CultureInfo.InvariantCulture);
            }
            catch
            {
                return false;
            }
        }

        public static bool TryGetDouble(Dictionary<string, object> dict, out double value, params string[] keys)
        {
            value = 0.0;
            object raw = GetObject(dict, keys);
            if (raw == null) return false;
            try
            {
                value = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                return !double.IsNaN(value) && !double.IsInfinity(value);
            }
            catch
            {
                return false;
            }
        }

        public static bool TryGetLong(Dictionary<string, object> dict, out long value, params string[] keys)
        {
            value = 0;
            object raw = GetObject(dict, keys);
            if (raw == null) return false;
            try
            {
                value = Convert.ToInt64(raw, CultureInfo.InvariantCulture);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static DateTime? ParseTimestamp(object raw)
        {
            if (raw == null) return null;

            double epochSeconds;
            try
            {
                if (raw is int || raw is long || raw is double || raw is float || raw is decimal)
                {
                    epochSeconds = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                    return FromUnixSeconds(epochSeconds);
                }
            }
            catch
            {
                // Continue to string parse
            }

            string text = raw.ToString().Trim();
            if (string.IsNullOrEmpty(text)) return null;

            double numEpoch;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out numEpoch))
            {
                return FromUnixSeconds(numEpoch);
            }

            DateTime parsedUtc;
            if (DateTime.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out parsedUtc))
            {
                if (parsedUtc.Year > 1971)
                {
                    return parsedUtc;
                }
            }
            return null;
        }

        private static DateTime? FromUnixSeconds(double value)
        {
            if (value <= 0) return null;
            if (value > 1000000000000.0)
            {
                value = value / 1000.0;
            }
            DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            DateTime result = epoch.AddSeconds(value);
            if (result.Year <= 1971) return null;
            return result;
        }

        public static void AddBucketIfUnique(ProviderSnapshot snapshot, QuotaBucket bucket)
        {
            if (snapshot == null || bucket == null) return;
            for (int i = 0; i < snapshot.Buckets.Count; i++)
            {
                if (string.Equals(snapshot.Buckets[i].Id, bucket.Id, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
            snapshot.Buckets.Add(bucket);
        }
    }

    public static class AntigravityParser
    {
        private static readonly Regex TextQuotaLineRegex = new Regex(
            @"(?<label>[A-Za-z0-9][A-Za-z0-9\s\-\/_().]{1,36}?)\s*[:\-|]\s*(?<pct>\d{1,3}(?:\.\d+)?)\s*%",
            RegexOptions.Compiled | RegexOptions.Multiline);

        public static ProviderSnapshot Parse(string rawOutput, string source)
        {
            ProviderSnapshot snapshot = ProviderSnapshot.CreateDefault(ProviderId.Antigravity);
            snapshot.Source = source ?? "agy";
            snapshot.FetchedAtUtc = DateTime.UtcNow;
            snapshot.RawOutput = rawOutput ?? string.Empty;

            if (string.IsNullOrWhiteSpace(rawOutput))
            {
                snapshot.Status = ProviderStatus.Error;
                snapshot.MessageKey = "msg_agy_no_data";
                snapshot.Message = I18n.T("msg_agy_no_data");
                return snapshot;
            }

            Dictionary<string, object> root = JsonHelpers.TryDeserializeObject(rawOutput);
            if (root != null)
            {
                ParseRootDictionary(root, snapshot);
            }

            if (snapshot.Buckets.Count == 0)
            {
                ParsePlainTextLines(rawOutput, snapshot);
            }

            if (snapshot.Buckets.Count > 0)
            {
                snapshot.Status = ProviderStatus.Ok;
            }
            else
            {
                snapshot.Status = ProviderStatus.Error;
                snapshot.MessageKey = "msg_agy_parse_fail";
                snapshot.Message = I18n.T("msg_agy_parse_fail");
            }

            return snapshot;
        }

        private static void ParseRootDictionary(Dictionary<string, object> root, ProviderSnapshot snapshot)
        {
            if (string.IsNullOrEmpty(snapshot.Account))
            {
                snapshot.Account = JsonHelpers.GetString(root, "account", "email", "user_email");
            }
            if (string.IsNullOrEmpty(snapshot.Plan))
            {
                snapshot.Plan = JsonHelpers.GetString(root, "plan", "tier", "plan_name");
            }

            object groupsObj = FindGroupsArray(root);
            if (groupsObj != null)
            {
                ParseGroupsArray(groupsObj, snapshot);
            }

            Dictionary<string, object> quotaDict = JsonHelpers.GetObject(root, "quota") as Dictionary<string, object>;
            if (quotaDict != null)
            {
                ParseQuotaMap(quotaDict, snapshot);
            }

            Dictionary<string, object> structuredDict = JsonHelpers.GetObject(root, "structured_output", "structuredOutput") as Dictionary<string, object>;
            if (structuredDict != null)
            {
                ParseRootDictionary(structuredDict, snapshot);
            }

            string responseText = JsonHelpers.GetString(root, "response", "text", "output");
            if (!string.IsNullOrEmpty(responseText))
            {
                Dictionary<string, object> innerRoot = JsonHelpers.TryDeserializeObject(responseText);
                if (innerRoot != null)
                {
                    ParseRootDictionary(innerRoot, snapshot);
                }
                else if (snapshot.Buckets.Count == 0)
                {
                    ParsePlainTextLines(responseText, snapshot);
                }
            }

            if (snapshot.Buckets.Count == 0)
            {
                WalkAndExtractRemainingFraction(root, string.Empty, snapshot, 0);
            }
        }

        private static object FindGroupsArray(Dictionary<string, object> root)
        {
            object directGroups = JsonHelpers.GetObject(root, "groups");
            if (directGroups != null) return directGroups;

            Dictionary<string, object> dataDict = JsonHelpers.GetObject(root, "data") as Dictionary<string, object>;
            if (dataDict != null)
            {
                object dataGroups = JsonHelpers.GetObject(dataDict, "groups");
                if (dataGroups != null) return dataGroups;
            }

            Dictionary<string, object> cmdDict = JsonHelpers.GetObject(root, "command") as Dictionary<string, object>;
            if (cmdDict != null)
            {
                Dictionary<string, object> cmdData = JsonHelpers.GetObject(cmdDict, "data") as Dictionary<string, object>;
                if (cmdData != null)
                {
                    object cmdGroups = JsonHelpers.GetObject(cmdData, "groups");
                    if (cmdGroups != null) return cmdGroups;
                }
            }
            return null;
        }

        private static void ParseGroupsArray(object groupsObj, ProviderSnapshot snapshot)
        {
            IEnumerable items = groupsObj as IEnumerable;
            if (items == null) return;

            foreach (object item in items)
            {
                Dictionary<string, object> groupDict = item as Dictionary<string, object>;
                if (groupDict == null) continue;

                IEnumerable buckets = JsonHelpers.GetObject(groupDict, "buckets") as IEnumerable;
                if (buckets == null) continue;

                foreach (object bucketObj in buckets)
                {
                    Dictionary<string, object> bDict = bucketObj as Dictionary<string, object>;
                    if (bDict == null) continue;

                    string id = JsonHelpers.GetString(bDict, "id", "name");
                    QuotaBucket bucket = BuildBucketFromDict(id, bDict);
                    JsonHelpers.AddBucketIfUnique(snapshot, bucket);
                }
            }
        }

        private static void ParseQuotaMap(Dictionary<string, object> quotaDict, ProviderSnapshot snapshot)
        {
            foreach (KeyValuePair<string, object> kv in quotaDict)
            {
                Dictionary<string, object> bDict = kv.Value as Dictionary<string, object>;
                if (bDict == null) continue;

                QuotaBucket bucket = BuildBucketFromDict(kv.Key, bDict);
                JsonHelpers.AddBucketIfUnique(snapshot, bucket);
            }
        }

        private static void WalkAndExtractRemainingFraction(object node, string keyHint, ProviderSnapshot snapshot, int depth)
        {
            if (node == null || depth > 8) return;

            Dictionary<string, object> dict = node as Dictionary<string, object>;
            if (dict != null)
            {
                double fraction;
                if (JsonHelpers.TryGetDouble(dict, out fraction, "remaining_fraction", "remainingFraction"))
                {
                    string id = JsonHelpers.GetString(dict, "id", "name", "bucket");
                    if (string.IsNullOrEmpty(id))
                    {
                        id = string.IsNullOrEmpty(keyHint) ? string.Format("quota-{0}", snapshot.Buckets.Count + 1) : keyHint;
                    }
                    QuotaBucket bucket = BuildBucketFromDict(id, dict);
                    if (bucket != null)
                    {
                        JsonHelpers.AddBucketIfUnique(snapshot, bucket);
                        return;
                    }
                }

                foreach (KeyValuePair<string, object> kv in dict)
                {
                    WalkAndExtractRemainingFraction(kv.Value, kv.Key, snapshot, depth + 1);
                }
                return;
            }

            if (node is string) return;

            IEnumerable arr = node as IEnumerable;
            if (arr != null)
            {
                int idx = 0;
                foreach (object elem in arr)
                {
                    WalkAndExtractRemainingFraction(elem, string.Format("{0}-{1}", keyHint, idx), snapshot, depth + 1);
                    idx++;
                }
            }
        }

        private static QuotaBucket BuildBucketFromDict(string id, Dictionary<string, object> dict)
        {
            double fraction;
            if (!JsonHelpers.TryGetDouble(dict, out fraction, "remaining_fraction", "remainingFraction"))
            {
                return null;
            }

            string effectiveId = !string.IsNullOrEmpty(id) ? id : JsonHelpers.GetString(dict, "id", "name");
            if (string.IsNullOrEmpty(effectiveId)) effectiveId = "default";

            QuotaBucket bucket = new QuotaBucket();
            bucket.Id = effectiveId;
            bucket.Window = FormatWindow(JsonHelpers.GetString(dict, "window"));
            bucket.DisplayName = PrettifyLabel(effectiveId);
            bucket.RemainingFraction = fraction;
            bucket.Disabled = JsonHelpers.GetBool(dict, "disabled");

            object resetObj = JsonHelpers.GetObject(dict, "reset_time", "resetTime");
            bucket.ResetTimeUtc = JsonHelpers.ParseTimestamp(resetObj);

            long resetSec;
            if (JsonHelpers.TryGetLong(dict, out resetSec, "reset_in_seconds", "resetInSeconds") && resetSec > 0)
            {
                bucket.ResetInSeconds = resetSec;
                if (!bucket.ResetTimeUtc.HasValue)
                {
                    bucket.ResetTimeUtc = DateTime.UtcNow.AddSeconds((double)resetSec);
                }
            }
            return bucket;
        }

        private static void ParsePlainTextLines(string text, ProviderSnapshot snapshot)
        {
            MatchCollection matches = TextQuotaLineRegex.Matches(text);
            for (int i = 0; i < matches.Count; i++)
            {
                Match m = matches[i];
                string label = m.Groups["label"].Value.Trim();
                string pctStr = m.Groups["pct"].Value.Trim();
                double pct;
                if (double.TryParse(pctStr, NumberStyles.Float, CultureInfo.InvariantCulture, out pct))
                {
                    if (pct >= 0.0 && pct <= 100.0)
                    {
                        QuotaBucket b = new QuotaBucket();
                        b.Id = label.ToLowerInvariant().Replace(" ", "-");
                        b.DisplayName = label;
                        b.RemainingFraction = pct / 100.0;
                        JsonHelpers.AddBucketIfUnique(snapshot, b);
                    }
                }
            }
        }

        private static string FormatWindow(string window)
        {
            if (string.IsNullOrWhiteSpace(window)) return string.Empty;
            string w = window.Trim().ToLowerInvariant();
            if (w == "7 days" || w == "7d" || w == "weekly") return "7d";
            if (w == "5 hours" || w == "5h") return "5h";
            return window.Trim();
        }

        private static string PrettifyLabel(string id)
        {
            string lower = (id ?? string.Empty).ToLowerInvariant();
            if (lower == "gemini-5h" || lower == "gemini-5-hour") return "Gemini 5h";
            if (lower == "gemini-weekly" || lower == "gemini-7d") return "Gemini Weekly";
            if (lower == "3p-weekly" || lower == "3p_weekly" || lower == "3p-7d" || lower == "3p_7d" || lower == "third-party-weekly")
            {
                return "Claude/GPT Weekly";
            }
            if (lower == "3p-5h" || lower == "3p_5h" || lower == "3p-5-hour" || lower == "third-party-5h")
            {
                return "Claude/GPT 5h";
            }
            if (lower == "claude-weekly" || lower == "claude-gpt-weekly" || lower == "claude-gpt") return "Claude / GPT";
            if (lower == "claude-5h") return "Claude / GPT 5h";

            string cleaned = (id ?? string.Empty).Replace("-", " ").Replace("_", " ").Trim();
            if (string.IsNullOrEmpty(cleaned)) return "Quota";
            TextInfo ti = CultureInfo.InvariantCulture.TextInfo;
            string titled = ti.ToTitleCase(cleaned);
            return titled.Replace("Gpt", "GPT").Replace("5h", "5h");
        }
    }

    public static class ClaudeParser
    {
        public static ProviderSnapshot ParseStatusLineJson(string json, DateTime fileWriteUtc)
        {
            ProviderSnapshot snapshot = ProviderSnapshot.CreateDefault(ProviderId.Claude);
            snapshot.Source = "statusline";
            snapshot.FetchedAtUtc = fileWriteUtc;
            snapshot.RawOutput = json ?? string.Empty;

            Dictionary<string, object> root = JsonHelpers.TryDeserializeObject(json);
            if (root == null)
            {
                snapshot.Status = ProviderStatus.Error;
                snapshot.MessageKey = "msg_claude_invalid";
                snapshot.Message = I18n.T("msg_claude_invalid");
                return snapshot;
            }

            Dictionary<string, object> modelDict = JsonHelpers.GetObject(root, "model") as Dictionary<string, object>;
            if (modelDict != null)
            {
                snapshot.Plan = JsonHelpers.GetString(modelDict, "display_name", "name", "id");
            }

            Dictionary<string, object> rateLimits = JsonHelpers.GetObject(root, "rate_limits") as Dictionary<string, object>;
            if (rateLimits == null)
            {
                snapshot.Status = ProviderStatus.WaitingForData;
                snapshot.MessageKey = "msg_claude_first_turn";
                snapshot.Message = I18n.T("msg_claude_first_turn");
                return snapshot;
            }

            ParseClaudeBucket(rateLimits, "five_hour", "Claude 5h", "5h", snapshot, false);
            ParseClaudeBucket(rateLimits, "seven_day", "Claude Weekly", "7d", snapshot, false);
            ParseClaudeBucket(rateLimits, "spend_limit", "Spend Limit", "spend", snapshot, true);

            foreach (KeyValuePair<string, object> kv in rateLimits)
            {
                if (string.Equals(kv.Key, "five_hour", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(kv.Key, "seven_day", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(kv.Key, "spend_limit", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                ParseClaudeBucket(rateLimits, kv.Key, kv.Key.Replace("_", " "), string.Empty, snapshot, false);
            }

            if (snapshot.Buckets.Count > 0)
            {
                snapshot.Status = ProviderStatus.Ok;
            }
            else
            {
                snapshot.Status = ProviderStatus.WaitingForData;
                snapshot.MessageKey = "msg_claude_wait_limits";
                snapshot.Message = I18n.T("msg_claude_wait_limits");
            }

            return snapshot;
        }

        public static ProviderSnapshot ParseOAuthUsageJson(string json, DateTime fetchedAtUtc, string subscriptionType)
        {
            ProviderSnapshot snapshot = ProviderSnapshot.CreateDefault(ProviderId.Claude);
            snapshot.Source = "oauth";
            snapshot.FetchedAtUtc = fetchedAtUtc;
            snapshot.Plan = subscriptionType ?? string.Empty;

            Dictionary<string, object> root = JsonHelpers.TryDeserializeObject(json);
            if (root == null)
            {
                snapshot.Status = ProviderStatus.Error;
                snapshot.MessageKey = "msg_claude_invalid";
                snapshot.Message = I18n.T("msg_claude_invalid");
                return snapshot;
            }

            ParseClaudeBucket(root, "five_hour", "Claude 5h", "5h", snapshot, false);
            ParseClaudeBucket(root, "seven_day", "Claude Weekly", "7d", snapshot, false);
            ParseClaudeBucket(root, "seven_day_sonnet", "Sonnet Weekly", "7d", snapshot, false);
            ParseClaudeBucket(root, "seven_day_opus", "Opus Weekly", "7d", snapshot, false);

            Dictionary<string, object> extraDict = JsonHelpers.GetObject(root, "extra_usage") as Dictionary<string, object>;
            if (extraDict != null && JsonHelpers.GetBool(extraDict, "is_enabled"))
            {
                ParseClaudeBucket(root, "extra_usage", "Extra Usage", "spend", snapshot, true);
            }

            if (snapshot.Buckets.Count > 0)
            {
                snapshot.Status = ProviderStatus.Ok;
            }
            else
            {
                snapshot.Status = ProviderStatus.WaitingForData;
                snapshot.MessageKey = "msg_claude_wait_limits";
                snapshot.Message = I18n.T("msg_claude_wait_limits");
            }
            return snapshot;
        }

        private static void ParseClaudeBucket(
            Dictionary<string, object> rateLimits,
            string key,
            string label,
            string window,
            ProviderSnapshot snapshot,
            bool isSpendLimit)
        {
            Dictionary<string, object> bDict = JsonHelpers.GetObject(rateLimits, key) as Dictionary<string, object>;
            if (bDict == null) return;

            double remainingFraction;
            double usedPct;
            double remPct;
            double remFracDirect;

            if (JsonHelpers.TryGetDouble(bDict, out usedPct, "used_percentage", "used_percent", "utilization"))
            {
                remainingFraction = 1.0 - (usedPct / 100.0);
            }
            else if (JsonHelpers.TryGetDouble(bDict, out remPct, "remaining_percentage", "remaining_percent"))
            {
                remainingFraction = remPct / 100.0;
            }
            else if (JsonHelpers.TryGetDouble(bDict, out remFracDirect, "remaining_fraction", "remainingFraction"))
            {
                remainingFraction = remFracDirect;
            }
            else
            {
                return;
            }

            QuotaBucket bucket = new QuotaBucket();
            bucket.Id = key;
            bucket.DisplayName = label;
            bucket.Window = window;
            bucket.RemainingFraction = remainingFraction;
            bucket.ResetTimeUtc = JsonHelpers.ParseTimestamp(JsonHelpers.GetObject(bDict, "resets_at", "reset_time"));

            if (bucket.ResetTimeUtc.HasValue && bucket.ResetTimeUtc.Value <= DateTime.UtcNow)
            {
                bucket.RemainingFraction = 1.0;
                bucket.ResetTimeUtc = null;
            }

            if (isSpendLimit)
            {
                double usedUsd;
                double limitUsd;
                if (JsonHelpers.TryGetDouble(bDict, out usedUsd, "used_usd", "used_credits") &&
                    JsonHelpers.TryGetDouble(bDict, out limitUsd, "limit_usd", "monthly_limit"))
                {
                    bucket.ExtraNote = string.Format("${0:F2} / ${1:F2}", usedUsd, limitUsd);
                }
            }

            JsonHelpers.AddBucketIfUnique(snapshot, bucket);
        }

        public class ClaudeTurnRecord
        {
            public DateTime TimestampUtc { get; set; }
            public string Model { get; set; }
            public long InputTokens { get; set; }
            public long OutputTokens { get; set; }
            public long CacheCreateTokens { get; set; }
            public long CacheReadTokens { get; set; }
        }

        public static void CollectTurnsFromJsonlStream(
            TextReader reader,
            DateTime cutoffUtc,
            HashSet<string> seenIds,
            List<ClaudeTurnRecord> output)
        {
            if (reader == null || output == null) return;
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.Length < 20) continue;
                if (line.IndexOf("\"assistant\"", StringComparison.Ordinal) < 0) continue;
                if (line.IndexOf("\"usage\"", StringComparison.Ordinal) < 0) continue;

                Dictionary<string, object> root = JsonHelpers.TryDeserializeObject(line);
                if (root == null) continue;

                string entryType = JsonHelpers.GetString(root, "type");
                if (!string.Equals(entryType, "assistant", StringComparison.OrdinalIgnoreCase)) continue;

                Dictionary<string, object> msg = JsonHelpers.GetObject(root, "message") as Dictionary<string, object>;
                if (msg == null) continue;

                Dictionary<string, object> usage = JsonHelpers.GetObject(msg, "usage") as Dictionary<string, object>;
                if (usage == null) continue;

                DateTime? tsUtc = JsonHelpers.ParseTimestamp(JsonHelpers.GetObject(root, "timestamp"));
                if (!tsUtc.HasValue || tsUtc.Value < cutoffUtc) continue;

                string uniqId = JsonHelpers.GetString(msg, "id");
                if (string.IsNullOrEmpty(uniqId)) uniqId = JsonHelpers.GetString(root, "uuid");
                if (!string.IsNullOrEmpty(uniqId) && seenIds != null)
                {
                    if (seenIds.Contains(uniqId)) continue;
                    seenIds.Add(uniqId);
                }

                long inp = 0, outp = 0, cc = 0, cr = 0;
                JsonHelpers.TryGetLong(usage, out inp, "input_tokens");
                JsonHelpers.TryGetLong(usage, out outp, "output_tokens");
                JsonHelpers.TryGetLong(usage, out cc, "cache_creation_input_tokens");
                JsonHelpers.TryGetLong(usage, out cr, "cache_read_input_tokens");

                output.Add(new ClaudeTurnRecord
                {
                    TimestampUtc = tsUtc.Value,
                    Model = JsonHelpers.GetString(msg, "model"),
                    InputTokens = inp,
                    OutputTokens = outp,
                    CacheCreateTokens = cc,
                    CacheReadTokens = cr
                });
            }
        }

        public static ProviderSnapshot BuildLocalSessionSnapshot(List<ClaudeTurnRecord> turns, DateTime utcNow, string planTier)
        {
            ProviderSnapshot snapshot = ProviderSnapshot.CreateDefault(ProviderId.Claude);
            snapshot.Source = "local-est";
            snapshot.FetchedAtUtc = utcNow;
            snapshot.Plan = FormatLocalPlanDisplay(planTier);

            if (turns == null || turns.Count == 0)
            {
                snapshot.Status = ProviderStatus.WaitingForData;
                snapshot.MessageKey = "msg_claude_waiting";
                snapshot.Message = I18n.T("msg_claude_waiting");
                return snapshot;
            }

            List<ClaudeTurnRecord> sorted = new List<ClaudeTurnRecord>(turns);
            sorted.Sort(delegate(ClaudeTurnRecord a, ClaudeTurnRecord b)
            {
                return a.TimestampUtc.CompareTo(b.TimestampUtc);
            });

            DateTime weeklyCutoff = utcNow.AddDays(-7);
            double weeklyWeighted = 0.0;
            long weeklyOutTokens = 0;
            int weeklyTurns = 0;
            DateTime? earliestWeeklyUtc = null;

            DateTime currentBlockStart = DateTime.MinValue;
            DateTime currentBlockEnd = DateTime.MinValue;
            double blockWeighted = 0.0;
            long blockOutTokens = 0;
            int blockTurns = 0;

            for (int i = 0; i < sorted.Count; i++)
            {
                ClaudeTurnRecord t = sorted[i];
                if (t.TimestampUtc < weeklyCutoff) continue;

                double w = t.OutputTokens + (0.15 * t.InputTokens) + (0.05 * t.CacheCreateTokens) + (0.001 * t.CacheReadTokens);
                weeklyWeighted += w;
                weeklyOutTokens += t.OutputTokens;
                weeklyTurns++;
                if (!earliestWeeklyUtc.HasValue)
                {
                    earliestWeeklyUtc = t.TimestampUtc;
                }

                if (currentBlockStart == DateTime.MinValue || t.TimestampUtc >= currentBlockEnd)
                {
                    currentBlockStart = t.TimestampUtc;
                    currentBlockEnd = currentBlockStart.AddHours(5);
                    blockWeighted = w;
                    blockOutTokens = t.OutputTokens;
                    blockTurns = 1;
                }
                else
                {
                    blockWeighted += w;
                    blockOutTokens += t.OutputTokens;
                    blockTurns++;
                }
            }

            if (weeklyTurns == 0)
            {
                snapshot.Status = ProviderStatus.WaitingForData;
                snapshot.MessageKey = "msg_claude_waiting";
                snapshot.Message = I18n.T("msg_claude_waiting");
                return snapshot;
            }

            double budget5h = 450000.0;
            double budget7d = 3200000.0;
            string tierLower = (planTier ?? string.Empty).ToLowerInvariant();
            if (tierLower.Contains("20x"))
            {
                budget5h = 2250000.0;
                budget7d = 16000000.0;
            }
            else if (tierLower.Contains("5x") || tierLower.Contains("max"))
            {
                budget5h = 1100000.0;
                budget7d = 7500000.0;
            }

            bool hasActive5hBlock = (currentBlockEnd > utcNow);
            double fiveHourRem = 1.0;
            DateTime? fiveHourReset = null;
            int shown5hTurns = 0;
            long shown5hOut = 0;
            if (hasActive5hBlock)
            {
                fiveHourRem = ClampEstimatedRemaining(1.0 - (blockWeighted / budget5h), blockTurns > 0);
                fiveHourReset = currentBlockEnd;
                shown5hTurns = blockTurns;
                shown5hOut = blockOutTokens;
            }

            double weeklyRem = ClampEstimatedRemaining(1.0 - (weeklyWeighted / budget7d), weeklyTurns > 0);
            DateTime? weeklyReset = earliestWeeklyUtc.HasValue ? (DateTime?)earliestWeeklyUtc.Value.AddDays(7) : null;

            QuotaBucket b5 = new QuotaBucket();
            b5.Id = "five_hour";
            b5.DisplayName = "Claude 5h";
            b5.Window = "5h";
            b5.RemainingFraction = fiveHourRem;
            b5.ResetTimeUtc = fiveHourReset;
            b5.ExtraNote = shown5hTurns > 0
                ? string.Format("{0} turns · {1} out (est.)", shown5hTurns, FormatCompactTokens(shown5hOut))
                : "est.";
            JsonHelpers.AddBucketIfUnique(snapshot, b5);

            QuotaBucket b7 = new QuotaBucket();
            b7.Id = "seven_day";
            b7.DisplayName = "Claude Weekly";
            b7.Window = "7d";
            b7.RemainingFraction = weeklyRem;
            b7.ResetTimeUtc = weeklyReset;
            b7.ExtraNote = string.Format("{0} turns · {1} out (est.)", weeklyTurns, FormatCompactTokens(weeklyOutTokens));
            JsonHelpers.AddBucketIfUnique(snapshot, b7);

            snapshot.Status = ProviderStatus.Ok;
            return snapshot;
        }

        private static double ClampEstimatedRemaining(double rawFrac, bool hasActivity)
        {
            if (!hasActivity) return 1.0;
            if (rawFrac < 0.02) return 0.02;
            if (rawFrac > 1.0) return 1.0;
            return rawFrac;
        }

        private static string FormatCompactTokens(long tokens)
        {
            if (tokens >= 1000000)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0:0.0}M", tokens / 1000000.0);
            }
            if (tokens >= 1000)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0}K", tokens / 1000);
            }
            return tokens.ToString(CultureInfo.InvariantCulture);
        }

        private static string FormatLocalPlanDisplay(string rawTier)
        {
            string lower = (rawTier ?? string.Empty).ToLowerInvariant();
            if (lower.Contains("20x")) return "Max 20x (Local)";
            if (lower.Contains("5x") || lower.Contains("max")) return "Max (Local)";
            if (lower.Contains("team")) return "Team (Local)";
            if (lower.Contains("pro")) return "Pro (Local)";
            return "Local Est.";
        }
    }

    public static class CodexParser
    {
        public static ProviderSnapshot ParseWhamUsageJson(string json, DateTime fetchedAtUtc)
        {
            ProviderSnapshot snapshot = ProviderSnapshot.CreateDefault(ProviderId.Codex);
            snapshot.Source = "codex-api";
            snapshot.FetchedAtUtc = fetchedAtUtc;

            Dictionary<string, object> root = JsonHelpers.TryDeserializeObject(json);
            if (root == null)
            {
                snapshot.Status = ProviderStatus.WaitingForData;
                snapshot.MessageKey = "msg_codex_no_limits";
                snapshot.Message = I18n.T("msg_codex_no_limits");
                return snapshot;
            }

            string planType = JsonHelpers.GetString(root, "plan_type", "limit_id");
            if (!string.IsNullOrEmpty(planType))
            {
                snapshot.Plan = planType;
            }

            Dictionary<string, object> rateLimit = JsonHelpers.GetObject(root, "rate_limit", "rate_limits") as Dictionary<string, object>;
            if (rateLimit != null)
            {
                ParseCodexWindow(rateLimit, "primary_window", "primary", snapshot);
                ParseCodexWindow(rateLimit, "secondary_window", "secondary", snapshot);
                if (snapshot.Buckets.Count == 0)
                {
                    ParseCodexWindow(rateLimit, "primary", "primary", snapshot);
                    ParseCodexWindow(rateLimit, "secondary", "secondary", snapshot);
                }
            }

            if (snapshot.Buckets.Count > 0)
            {
                snapshot.Status = ProviderStatus.Ok;
            }
            else
            {
                snapshot.Status = ProviderStatus.WaitingForData;
                snapshot.MessageKey = "msg_codex_no_limits";
                snapshot.Message = I18n.T("msg_codex_no_limits");
            }
            return snapshot;
        }

        public static ProviderSnapshot ParseSessionJsonlLines(string[] lines, DateTime fileWriteUtc)
        {
            ProviderSnapshot snapshot = ProviderSnapshot.CreateDefault(ProviderId.Codex);
            snapshot.Source = "session-log";
            snapshot.FetchedAtUtc = fileWriteUtc;

            if (lines == null || lines.Length == 0)
            {
                snapshot.Status = ProviderStatus.WaitingForData;
                snapshot.MessageKey = "msg_codex_no_limits";
                snapshot.Message = I18n.T("msg_codex_no_limits");
                return snapshot;
            }

            for (int i = lines.Length - 1; i >= 0; i--)
            {
                string line = lines[i];
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (line.IndexOf("rate_limits", StringComparison.OrdinalIgnoreCase) < 0) continue;

                Dictionary<string, object> root = JsonHelpers.TryDeserializeObject(line);
                if (root == null) continue;

                Dictionary<string, object> payload = JsonHelpers.GetObject(root, "payload") as Dictionary<string, object>;
                Dictionary<string, object> rateLimits = null;
                if (payload != null)
                {
                    rateLimits = JsonHelpers.GetObject(payload, "rate_limits") as Dictionary<string, object>;
                }
                if (rateLimits == null)
                {
                    rateLimits = JsonHelpers.GetObject(root, "rate_limits") as Dictionary<string, object>;
                }
                if (rateLimits == null) continue;

                string limitId = JsonHelpers.GetString(rateLimits, "limit_id", "plan_type");
                if (!string.IsNullOrEmpty(limitId))
                {
                    snapshot.Plan = limitId;
                }

                ParseCodexWindow(rateLimits, "primary", "primary", snapshot);
                ParseCodexWindow(rateLimits, "secondary", "secondary", snapshot);

                if (snapshot.Buckets.Count > 0)
                {
                    snapshot.Status = ProviderStatus.Ok;
                    return snapshot;
                }
            }

            snapshot.Status = ProviderStatus.WaitingForData;
            snapshot.MessageKey = "msg_codex_no_limits";
            snapshot.Message = I18n.T("msg_codex_no_limits");
            return snapshot;
        }

        private static void ParseCodexWindow(Dictionary<string, object> rateLimits, string jsonKey, string bucketId, ProviderSnapshot snapshot)
        {
            Dictionary<string, object> win = JsonHelpers.GetObject(rateLimits, jsonKey) as Dictionary<string, object>;
            if (win == null) return;

            double usedPct;
            double remPct;
            double remFrac;
            double remainingFraction;

            if (JsonHelpers.TryGetDouble(win, out usedPct, "used_percent", "used_percentage"))
            {
                remainingFraction = 1.0 - (usedPct / 100.0);
            }
            else if (JsonHelpers.TryGetDouble(win, out remPct, "remaining_percent", "remaining_percentage"))
            {
                remainingFraction = remPct / 100.0;
            }
            else if (JsonHelpers.TryGetDouble(win, out remFrac, "remaining_fraction", "remainingFraction"))
            {
                remainingFraction = remFrac;
            }
            else
            {
                return;
            }

            long windowMinutes = 0;
            if (!JsonHelpers.TryGetLong(win, out windowMinutes, "window_minutes"))
            {
                long windowSeconds = 0;
                if (JsonHelpers.TryGetLong(win, out windowSeconds, "limit_window_seconds") && windowSeconds > 0)
                {
                    windowMinutes = windowSeconds / 60;
                }
            }

            string label;
            string windowTag;
            if (windowMinutes > 0 && windowMinutes <= 360)
            {
                long hrs = windowMinutes / 60;
                label = hrs > 0 ? string.Format("Codex {0}h", hrs) : string.Format("Codex {0}m", windowMinutes);
                windowTag = hrs > 0 ? string.Format("{0}h", hrs) : string.Format("{0}m", windowMinutes);
            }
            else if (windowMinutes >= 1440)
            {
                label = "Codex Weekly";
                windowTag = "7d";
            }
            else if (windowMinutes > 0)
            {
                label = string.Format("Codex {0}m", windowMinutes);
                windowTag = string.Format("{0}m", windowMinutes);
            }
            else
            {
                bool isSec = string.Equals(bucketId, "secondary", StringComparison.OrdinalIgnoreCase);
                label = isSec ? "Codex Weekly" : "Codex 5h";
                windowTag = isSec ? "7d" : "5h";
            }

            QuotaBucket bucket = new QuotaBucket();
            bucket.Id = bucketId;
            bucket.DisplayName = label;
            bucket.Window = windowTag;
            bucket.RemainingFraction = remainingFraction;
            bucket.ResetTimeUtc = JsonHelpers.ParseTimestamp(JsonHelpers.GetObject(win, "resets_at", "reset_at", "reset_time"));

            if (!bucket.ResetTimeUtc.HasValue)
            {
                long resetAfterSec = 0;
                if (JsonHelpers.TryGetLong(win, out resetAfterSec, "reset_after_seconds") && resetAfterSec > 0)
                {
                    bucket.ResetTimeUtc = DateTime.UtcNow.AddSeconds((double)resetAfterSec);
                }
            }

            if (bucket.ResetTimeUtc.HasValue && bucket.ResetTimeUtc.Value <= DateTime.UtcNow)
            {
                bucket.RemainingFraction = 1.0;
                bucket.ResetTimeUtc = null;
            }

            JsonHelpers.AddBucketIfUnique(snapshot, bucket);
        }

        public class ClaudeTurnRecord
        {
            public DateTime TimestampUtc { get; set; }
            public string Model { get; set; }
            public long InputTokens { get; set; }
            public long OutputTokens { get; set; }
            public long CacheCreateTokens { get; set; }
            public long CacheReadTokens { get; set; }
        }

        public static void CollectTurnsFromJsonlStream(
            TextReader reader,
            DateTime cutoffUtc,
            HashSet<string> seenIds,
            List<ClaudeTurnRecord> output)
        {
            if (reader == null || output == null) return;
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.Length < 20) continue;
                if (line.IndexOf("\"assistant\"", StringComparison.Ordinal) < 0) continue;
                if (line.IndexOf("\"usage\"", StringComparison.Ordinal) < 0) continue;

                Dictionary<string, object> root = JsonHelpers.TryDeserializeObject(line);
                if (root == null) continue;

                string entryType = JsonHelpers.GetString(root, "type");
                if (!string.Equals(entryType, "assistant", StringComparison.OrdinalIgnoreCase)) continue;

                Dictionary<string, object> msg = JsonHelpers.GetObject(root, "message") as Dictionary<string, object>;
                if (msg == null) continue;

                Dictionary<string, object> usage = JsonHelpers.GetObject(msg, "usage") as Dictionary<string, object>;
                if (usage == null) continue;

                DateTime? tsUtc = JsonHelpers.ParseTimestamp(JsonHelpers.GetObject(root, "timestamp"));
                if (!tsUtc.HasValue || tsUtc.Value < cutoffUtc) continue;

                string uniqId = JsonHelpers.GetString(msg, "id");
                if (string.IsNullOrEmpty(uniqId)) uniqId = JsonHelpers.GetString(root, "uuid");
                if (!string.IsNullOrEmpty(uniqId) && seenIds != null)
                {
                    if (seenIds.Contains(uniqId)) continue;
                    seenIds.Add(uniqId);
                }

                long inp = 0, outp = 0, cc = 0, cr = 0;
                JsonHelpers.TryGetLong(usage, out inp, "input_tokens");
                JsonHelpers.TryGetLong(usage, out outp, "output_tokens");
                JsonHelpers.TryGetLong(usage, out cc, "cache_creation_input_tokens");
                JsonHelpers.TryGetLong(usage, out cr, "cache_read_input_tokens");

                output.Add(new ClaudeTurnRecord
                {
                    TimestampUtc = tsUtc.Value,
                    Model = JsonHelpers.GetString(msg, "model"),
                    InputTokens = inp,
                    OutputTokens = outp,
                    CacheCreateTokens = cc,
                    CacheReadTokens = cr
                });
            }
        }

        public static ProviderSnapshot BuildLocalSessionSnapshot(List<ClaudeTurnRecord> turns, DateTime utcNow, string planTier)
        {
            ProviderSnapshot snapshot = ProviderSnapshot.CreateDefault(ProviderId.Claude);
            snapshot.Source = "local-est";
            snapshot.FetchedAtUtc = utcNow;
            snapshot.Plan = FormatLocalPlanDisplay(planTier);

            if (turns == null || turns.Count == 0)
            {
                snapshot.Status = ProviderStatus.WaitingForData;
                snapshot.MessageKey = "msg_claude_waiting";
                snapshot.Message = I18n.T("msg_claude_waiting");
                return snapshot;
            }

            List<ClaudeTurnRecord> sorted = new List<ClaudeTurnRecord>(turns);
            sorted.Sort(delegate(ClaudeTurnRecord a, ClaudeTurnRecord b)
            {
                return a.TimestampUtc.CompareTo(b.TimestampUtc);
            });

            DateTime weeklyCutoff = utcNow.AddDays(-7);
            double weeklyWeighted = 0.0;
            long weeklyOutTokens = 0;
            int weeklyTurns = 0;
            DateTime? earliestWeeklyUtc = null;

            DateTime currentBlockStart = DateTime.MinValue;
            DateTime currentBlockEnd = DateTime.MinValue;
            double blockWeighted = 0.0;
            long blockOutTokens = 0;
            int blockTurns = 0;

            for (int i = 0; i < sorted.Count; i++)
            {
                ClaudeTurnRecord t = sorted[i];
                if (t.TimestampUtc < weeklyCutoff) continue;

                double w = t.OutputTokens + (0.15 * t.InputTokens) + (0.05 * t.CacheCreateTokens) + (0.001 * t.CacheReadTokens);
                weeklyWeighted += w;
                weeklyOutTokens += t.OutputTokens;
                weeklyTurns++;
                if (!earliestWeeklyUtc.HasValue)
                {
                    earliestWeeklyUtc = t.TimestampUtc;
                }

                if (currentBlockStart == DateTime.MinValue || t.TimestampUtc >= currentBlockEnd)
                {
                    currentBlockStart = t.TimestampUtc;
                    currentBlockEnd = currentBlockStart.AddHours(5);
                    blockWeighted = w;
                    blockOutTokens = t.OutputTokens;
                    blockTurns = 1;
                }
                else
                {
                    blockWeighted += w;
                    blockOutTokens += t.OutputTokens;
                    blockTurns++;
                }
            }

            if (weeklyTurns == 0)
            {
                snapshot.Status = ProviderStatus.WaitingForData;
                snapshot.MessageKey = "msg_claude_waiting";
                snapshot.Message = I18n.T("msg_claude_waiting");
                return snapshot;
            }

            double budget5h = 450000.0;
            double budget7d = 3200000.0;
            string tierLower = (planTier ?? string.Empty).ToLowerInvariant();
            if (tierLower.Contains("20x"))
            {
                budget5h = 2250000.0;
                budget7d = 16000000.0;
            }
            else if (tierLower.Contains("5x") || tierLower.Contains("max"))
            {
                budget5h = 1100000.0;
                budget7d = 7500000.0;
            }

            bool hasActive5hBlock = (currentBlockEnd > utcNow);
            double fiveHourRem = 1.0;
            DateTime? fiveHourReset = null;
            int shown5hTurns = 0;
            long shown5hOut = 0;
            if (hasActive5hBlock)
            {
                fiveHourRem = ClampEstimatedRemaining(1.0 - (blockWeighted / budget5h), blockTurns > 0);
                fiveHourReset = currentBlockEnd;
                shown5hTurns = blockTurns;
                shown5hOut = blockOutTokens;
            }

            double weeklyRem = ClampEstimatedRemaining(1.0 - (weeklyWeighted / budget7d), weeklyTurns > 0);
            DateTime? weeklyReset = earliestWeeklyUtc.HasValue ? (DateTime?)earliestWeeklyUtc.Value.AddDays(7) : null;

            QuotaBucket b5 = new QuotaBucket();
            b5.Id = "five_hour";
            b5.DisplayName = "Claude 5h";
            b5.Window = "5h";
            b5.RemainingFraction = fiveHourRem;
            b5.ResetTimeUtc = fiveHourReset;
            b5.ExtraNote = shown5hTurns > 0
                ? string.Format("{0} turns · {1} out (est.)", shown5hTurns, FormatCompactTokens(shown5hOut))
                : "est.";
            JsonHelpers.AddBucketIfUnique(snapshot, b5);

            QuotaBucket b7 = new QuotaBucket();
            b7.Id = "seven_day";
            b7.DisplayName = "Claude Weekly";
            b7.Window = "7d";
            b7.RemainingFraction = weeklyRem;
            b7.ResetTimeUtc = weeklyReset;
            b7.ExtraNote = string.Format("{0} turns · {1} out (est.)", weeklyTurns, FormatCompactTokens(weeklyOutTokens));
            JsonHelpers.AddBucketIfUnique(snapshot, b7);

            snapshot.Status = ProviderStatus.Ok;
            return snapshot;
        }

        private static double ClampEstimatedRemaining(double rawFrac, bool hasActivity)
        {
            if (!hasActivity) return 1.0;
            if (rawFrac < 0.02) return 0.02;
            if (rawFrac > 1.0) return 1.0;
            return rawFrac;
        }

        private static string FormatCompactTokens(long tokens)
        {
            if (tokens >= 1000000)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0:0.0}M", tokens / 1000000.0);
            }
            if (tokens >= 1000)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0}K", tokens / 1000);
            }
            return tokens.ToString(CultureInfo.InvariantCulture);
        }

        private static string FormatLocalPlanDisplay(string rawTier)
        {
            string lower = (rawTier ?? string.Empty).ToLowerInvariant();
            if (lower.Contains("20x")) return "Max 20x (Local)";
            if (lower.Contains("5x") || lower.Contains("max")) return "Max (Local)";
            if (lower.Contains("team")) return "Team (Local)";
            if (lower.Contains("pro")) return "Pro (Local)";
            return "Local Est.";
        }
    }
}
