using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading;
using System.Web.Script.Serialization;

namespace AIQuotaHUD
{
    public class UpdateCheckResult
    {
        public string CurrentVersion { get; set; }
        public string LatestVersion { get; set; }
        public string ReleaseUrl { get; set; }
        public bool UpdateAvailable { get; set; }
        public bool FromCache { get; set; }
    }

    public class UpdateCacheData
    {
        public long checked_ts { get; set; }
        public string tag_name { get; set; }
        public string html_url { get; set; }
    }

    public static class UpdateChecker
    {
        public const string ReleasesApiUrl = "https://api.github.com/repos/Taluv/ai-quota-hud/releases/latest";
        public const string ReleasesPageUrl = "https://github.com/Taluv/ai-quota-hud/releases";
        private const long CacheTtlSeconds = 86400L;

        public static int CompareVersions(string current, string latest)
        {
            int[] curParts = ParseSemVer(current);
            int[] latParts = ParseSemVer(latest);
            for (int i = 0; i < 3; i++)
            {
                if (latParts[i] > curParts[i]) return 1;
                if (latParts[i] < curParts[i]) return -1;
            }
            return 0;
        }

        private static int[] ParseSemVer(string raw)
        {
            int[] parts = new int[] { 0, 0, 0 };
            if (string.IsNullOrEmpty(raw)) return parts;

            string s = raw.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(1);
            }
            int dash = s.IndexOf('-');
            if (dash >= 0) s = s.Substring(0, dash);
            int plus = s.IndexOf('+');
            if (plus >= 0) s = s.Substring(0, plus);

            string[] tokens = s.Split('.');
            for (int i = 0; i < Math.Min(3, tokens.Length); i++)
            {
                int val;
                if (int.TryParse(tokens[i], out val))
                {
                    parts[i] = val;
                }
            }
            return parts;
        }

        public static void CheckLatestReleaseAsync(string currentVersion, bool ignoreCache, Action<UpdateCheckResult> callback)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateCheckResult res = CheckLatestRelease(currentVersion, ignoreCache, AppSettings.GetUpdateCachePath());
                if (callback != null)
                {
                    callback(res);
                }
            });
        }

        public static UpdateCheckResult CheckLatestRelease(string currentVersion, bool ignoreCache, string cachePath)
        {
            UpdateCheckResult res = new UpdateCheckResult
            {
                CurrentVersion = string.IsNullOrEmpty(currentVersion) ? AppSettings.AppVersion : currentVersion,
                LatestVersion = string.Empty,
                ReleaseUrl = ReleasesPageUrl,
                UpdateAvailable = false,
                FromCache = false
            };

            long nowTs = HistoryStore.ToUnixSeconds(DateTime.UtcNow);
            if (!ignoreCache && !string.IsNullOrEmpty(cachePath))
            {
                UpdateCacheData cached = LoadCache(cachePath);
                if (cached != null && !string.IsNullOrEmpty(cached.tag_name) && (nowTs - cached.checked_ts) < CacheTtlSeconds)
                {
                    res.LatestVersion = cached.tag_name;
                    res.ReleaseUrl = string.IsNullOrEmpty(cached.html_url) ? ReleasesPageUrl : cached.html_url;
                    res.UpdateAvailable = CompareVersions(res.CurrentVersion, res.LatestVersion) > 0;
                    res.FromCache = true;
                    return res;
                }
            }

            try
            {
                // Enable TLS 1.2 on .NET Framework 4.x
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(ReleasesApiUrl);
                req.Method = "GET";
                req.Timeout = 6000;
                req.ReadWriteTimeout = 6000;
                req.UserAgent = "AIQuotaHUD/" + res.CurrentVersion;
                req.Accept = "application/vnd.github+json";

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream s = resp.GetResponseStream())
                using (StreamReader reader = new StreamReader(s))
                {
                    string json = reader.ReadToEnd();
                    JavaScriptSerializer serializer = new JavaScriptSerializer();
                    Dictionary<string, object> obj = serializer.DeserializeObject(json) as Dictionary<string, object>;
                    if (obj != null)
                    {
                        object tagObj;
                        object urlObj;
                        string tag = obj.TryGetValue("tag_name", out tagObj) && tagObj != null ? tagObj.ToString() : string.Empty;
                        string htmlUrl = obj.TryGetValue("html_url", out urlObj) && urlObj != null ? urlObj.ToString() : ReleasesPageUrl;

                        if (!string.IsNullOrEmpty(tag))
                        {
                            res.LatestVersion = tag;
                            res.ReleaseUrl = htmlUrl;
                            res.UpdateAvailable = CompareVersions(res.CurrentVersion, tag) > 0;

                            if (!string.IsNullOrEmpty(cachePath))
                            {
                                SaveCache(cachePath, new UpdateCacheData
                                {
                                    checked_ts = nowTs,
                                    tag_name = tag,
                                    html_url = htmlUrl
                                });
                            }
                        }
                    }
                }
            }
            catch
            {
                // Offline or rate-limited: fail silently
            }

            return res;
        }

        private static UpdateCacheData LoadCache(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                string json = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(json)) return null;
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                return serializer.Deserialize<UpdateCacheData>(json);
            }
            catch
            {
                return null;
            }
        }

        private static void SaveCache(string path, UpdateCacheData data)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                File.WriteAllText(path, serializer.Serialize(data));
            }
            catch
            {
            }
        }
    }
}
