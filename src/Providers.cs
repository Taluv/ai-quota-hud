using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace AIQuotaHUD
{
    public interface IQuotaProvider
    {
        ProviderId Id { get; }
        ProviderSnapshot Fetch(AppSettings settings);
    }

    internal static class CliHelpers
    {
        public static string FindOnPath(params string[] exeNames)
        {
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            string[] dirs = pathEnv.Split(';');
            for (int i = 0; i < dirs.Length; i++)
            {
                string dir = dirs[i].Trim();
                if (string.IsNullOrEmpty(dir)) continue;
                for (int j = 0; j < exeNames.Length; j++)
                {
                    try
                    {
                        string candidate = Path.Combine(dir, exeNames[j]);
                        if (File.Exists(candidate))
                        {
                            return candidate;
                        }
                    }
                    catch
                    {
                        // Ignore invalid PATH segments
                    }
                }
            }
            return string.Empty;
        }

        public static string ReadAllTextShared(string path)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (StreamReader reader = new StreamReader(fs, Encoding.UTF8, true))
            {
                return reader.ReadToEnd();
            }
        }

        public static string[] ReadAllLinesShared(string path)
        {
            List<string> lines = new List<string>();
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (StreamReader reader = new StreamReader(fs, Encoding.UTF8, true))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    lines.Add(line);
                }
            }
            return lines.ToArray();
        }
    }

    public class AntigravityProvider : IQuotaProvider
    {
        private const int CliTimeoutMs = 20000;
        private const int CacheFreshSeconds = 120;

        public ProviderId Id
        {
            get { return ProviderId.Antigravity; }
        }

        public static string FindExecutable(AppSettings settings)
        {
            if (settings != null && !string.IsNullOrWhiteSpace(settings.AgyPath))
            {
                string custom = settings.AgyPath.Trim();
                if (File.Exists(custom)) return custom;
            }

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] candidates = new string[]
            {
                Path.Combine(localAppData, @"agy\bin\agy.exe"),
                Path.Combine(localAppData, @"agy\bin\agy.cmd"),
                Path.Combine(localAppData, @"Antigravity\agy.exe"),
                Path.Combine(localAppData, @"Programs\Antigravity\agy.exe")
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                if (File.Exists(candidates[i])) return candidates[i];
            }

            return CliHelpers.FindOnPath("agy.exe", "agy.cmd");
        }

        public ProviderSnapshot Fetch(AppSettings settings)
        {
            ProviderSnapshot cached = TryReadFreshCache();
            if (cached != null && cached.Status == ProviderStatus.Ok)
            {
                return cached;
            }

            string agyPath = FindExecutable(settings);
            if (string.IsNullOrEmpty(agyPath))
            {
                ProviderSnapshot notInstalled = ProviderSnapshot.CreateDefault(ProviderId.Antigravity);
                notInstalled.Status = ProviderStatus.NotInstalled;
                notInstalled.MessageKey = "msg_agy_not_installed";
                notInstalled.Message = I18n.T("msg_agy_not_installed");
                return notInstalled;
            }

            CliResult primary = RunCli(agyPath, "-p \"/usage\" --output-format json");
            ProviderSnapshot parsed = AntigravityParser.Parse(primary.Stdout, "agy");
            if (parsed.Status == ProviderStatus.Ok && parsed.Buckets.Count > 0)
            {
                return parsed;
            }

            string combined = (primary.Stdout + "\n" + primary.Stderr).ToLowerInvariant();
            if (LooksLikeAuthError(combined))
            {
                ProviderSnapshot authSnap = ProviderSnapshot.CreateDefault(ProviderId.Antigravity);
                authSnap.Status = ProviderStatus.NeedsSetup;
                authSnap.MessageKey = "msg_agy_needs_login";
                authSnap.Message = I18n.T("msg_agy_needs_login");
                return authSnap;
            }

            CliResult fallback = RunCli(agyPath, "usage --json");
            ProviderSnapshot fbParsed = AntigravityParser.Parse(fallback.Stdout, "agy");
            if (fbParsed.Status == ProviderStatus.Ok && fbParsed.Buckets.Count > 0)
            {
                return fbParsed;
            }

            string fbCombined = (fallback.Stdout + "\n" + fallback.Stderr).ToLowerInvariant();
            if (LooksLikeAuthError(fbCombined))
            {
                ProviderSnapshot authSnap2 = ProviderSnapshot.CreateDefault(ProviderId.Antigravity);
                authSnap2.Status = ProviderStatus.NeedsSetup;
                authSnap2.MessageKey = "msg_agy_needs_login";
                authSnap2.Message = I18n.T("msg_agy_needs_login");
                return authSnap2;
            }

            ProviderSnapshot errSnap = ProviderSnapshot.CreateDefault(ProviderId.Antigravity);
            errSnap.Status = ProviderStatus.Error;
            string snippet = !string.IsNullOrEmpty(primary.Stderr) ? primary.Stderr : primary.Stdout;
            if (string.IsNullOrWhiteSpace(snippet))
            {
                snippet = !string.IsNullOrEmpty(fallback.Stderr) ? fallback.Stderr : fallback.Stdout;
            }
            if (primary.TimedOut || fallback.TimedOut)
            {
                errSnap.MessageKey = "msg_agy_timeout";
                errSnap.Message = I18n.T("msg_agy_timeout");
            }
            else if (string.IsNullOrWhiteSpace(snippet))
            {
                errSnap.MessageKey = "msg_agy_read_fail";
                errSnap.Message = I18n.T("msg_agy_read_fail");
            }
            else
            {
                errSnap.Message = BuildShortError(snippet, false);
            }
            return errSnap;
        }

        private static ProviderSnapshot TryReadFreshCache()
        {
            try
            {
                string cachePath = AppSettings.GetAgyCachePath();
                if (!File.Exists(cachePath)) return null;

                DateTime lastWriteUtc = File.GetLastWriteTimeUtc(cachePath);
                if ((DateTime.UtcNow - lastWriteUtc).TotalSeconds > CacheFreshSeconds) return null;

                string content = CliHelpers.ReadAllTextShared(cachePath);
                if (string.IsNullOrWhiteSpace(content)) return null;

                ProviderSnapshot snap = AntigravityParser.Parse(content, "statusline");
                if (snap.Status == ProviderStatus.Ok && snap.Buckets.Count > 0)
                {
                    snap.FetchedAtUtc = lastWriteUtc;
                    return snap;
                }
            }
            catch
            {
                // Ignore cache read issues
            }
            return null;
        }

        private static bool LooksLikeAuthError(string lowerText)
        {
            if (string.IsNullOrEmpty(lowerText)) return false;
            return lowerText.Contains("not logged in") ||
                   lowerText.Contains("not authenticated") ||
                   lowerText.Contains("unauthorized") ||
                   lowerText.Contains("please sign in") ||
                   lowerText.Contains("login required") ||
                   lowerText.Contains("authenticate") ||
                   lowerText.Contains("credentials");
        }

        private static string BuildShortError(string raw, bool timedOut)
        {
            if (timedOut) return "Lệnh agy phản hồi quá lâu (timeout).";
            if (string.IsNullOrWhiteSpace(raw)) return "Không đọc được quota từ agy.";
            string single = raw.Replace("\r", " ").Replace("\n", " ").Trim();
            if (single.Length > 90) single = single.Substring(0, 87) + "...";
            return single;
        }

        private static CliResult RunCli(string exePath, string arguments)
        {
            CliResult result = new CliResult();
            Process process = null;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                if (exePath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
                {
                    psi.FileName = "cmd.exe";
                    psi.Arguments = string.Format("/c \"\"{0}\" {1}\"", exePath, arguments);
                }
                else
                {
                    psi.FileName = exePath;
                    psi.Arguments = arguments;
                }

                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;

                process = Process.Start(psi);
                if (process == null) return result;

                StringBuilder stdoutBuilder = new StringBuilder();
                StringBuilder stderrBuilder = new StringBuilder();

                process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data != null) stdoutBuilder.AppendLine(e.Data);
                };
                process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data != null) stderrBuilder.AppendLine(e.Data);
                };

                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                bool exited = process.WaitForExit(CliTimeoutMs);
                if (!exited)
                {
                    result.TimedOut = true;
                    try { process.Kill(); } catch { }
                }
                else
                {
                    process.WaitForExit();
                    result.ExitCode = process.ExitCode;
                }

                result.Stdout = stdoutBuilder.ToString();
                result.Stderr = stderrBuilder.ToString();
            }
            catch (Exception ex)
            {
                result.Stderr = ex.Message;
                result.ExitCode = -1;
            }
            finally
            {
                if (process != null) process.Dispose();
            }
            return result;
        }

        public static void LaunchInstallTerminal()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "powershell.exe";
                psi.Arguments = "-NoExit -Command \"irm https://antigravity.google/cli/install.ps1 | iex; Write-Host '`nSau khi cai xong, go: agy  de dang nhap lan dau.' -ForegroundColor Cyan\"";
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch { }
        }

        public static void LaunchLoginTerminal(string exePath)
        {
            try
            {
                string target = string.IsNullOrEmpty(exePath) ? "agy" : exePath;
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "powershell.exe";
                psi.Arguments = string.Format("-NoExit -Command \"& '{0}'\"", target.Replace("'", "''"));
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch { }
        }

        private class CliResult
        {
            public int ExitCode;
            public string Stdout;
            public string Stderr;
            public bool TimedOut;

            public CliResult()
            {
                ExitCode = -1;
                Stdout = string.Empty;
                Stderr = string.Empty;
            }
        }
    }

    public class ClaudeProvider : IQuotaProvider
    {
        private const int StatusLineFreshSeconds = 300;
        private const int OAuthCacheFreshSeconds = 180;
        private const int OAuthCacheStaleFallbackSeconds = 1800;

        public ProviderId Id
        {
            get { return ProviderId.Claude; }
        }

        private static string GetClaudeDir()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, ".claude");
        }

        private static string GetClaudeSettingsPath()
        {
            return Path.Combine(GetClaudeDir(), "settings.json");
        }

        private static string GetCredentialsPath()
        {
            return Path.Combine(GetClaudeDir(), ".credentials.json");
        }

        public static string FindClaudeExecutable()
        {
            return CliHelpers.FindOnPath("claude.exe", "claude.cmd", "claude");
        }

        public static bool HasOAuthCredentials()
        {
            string token;
            string subType;
            return TryReadOAuthToken(out token, out subType);
        }

        private static bool TryReadOAuthToken(out string accessToken, out string subscriptionType)
        {
            accessToken = string.Empty;
            subscriptionType = string.Empty;
            try
            {
                string credPath = GetCredentialsPath();
                if (!File.Exists(credPath)) return false;

                string raw = CliHelpers.ReadAllTextShared(credPath);
                Dictionary<string, object> root = JsonHelpers.TryDeserializeObject(raw);
                if (root == null) return false;

                Dictionary<string, object> oauth = JsonHelpers.GetObject(root, "claudeAiOauth") as Dictionary<string, object>;
                if (oauth == null) return false;

                accessToken = JsonHelpers.GetString(oauth, "accessToken", "access_token");
                subscriptionType = JsonHelpers.GetString(oauth, "subscriptionType", "rateLimitTier");
                return !string.IsNullOrEmpty(accessToken);
            }
            catch
            {
                accessToken = string.Empty;
                subscriptionType = string.Empty;
                return false;
            }
        }

        public static void LaunchOAuthLoginTerminal()
        {
            try
            {
                string exe = FindClaudeExecutable();
                if (string.IsNullOrEmpty(exe)) exe = "claude";
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "powershell.exe";
                psi.Arguments = string.Format(
                    "-NoExit -Command \"& '{0}' auth login; Write-Host '`nSau khi dang nhap thanh cong, quay lai AI Quota HUD va bam Thu lai.' -ForegroundColor Cyan\"",
                    exe.Replace("'", "''"));
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch
            {
            }
        }

        public static bool IsInstalled()
        {
            if (!string.IsNullOrEmpty(FindClaudeExecutable())) return true;
            if (HasOAuthCredentials()) return true;
            return IsBridgeConfigured();
        }

        public static bool IsBridgeConfigured()
        {
            try
            {
                string settingsPath = GetClaudeSettingsPath();
                if (!File.Exists(settingsPath)) return false;
                string content = CliHelpers.ReadAllTextShared(settingsPath);
                return content.IndexOf("statusline-claude.ps1", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return false;
            }
        }

        private static ProviderSnapshot TryFetchOAuthUsage()
        {
            string accessToken;
            string subscriptionType;
            if (!TryReadOAuthToken(out accessToken, out subscriptionType))
            {
                return null;
            }

            string oauthCachePath = AppSettings.GetClaudeOAuthCachePath();
            if (File.Exists(oauthCachePath))
            {
                try
                {
                    DateTime mtime = File.GetLastWriteTimeUtc(oauthCachePath);
                    if ((DateTime.UtcNow - mtime).TotalSeconds <= OAuthCacheFreshSeconds)
                    {
                        string cachedJson = CliHelpers.ReadAllTextShared(oauthCachePath);
                        ProviderSnapshot cachedSnap = ClaudeParser.ParseOAuthUsageJson(cachedJson, mtime, subscriptionType);
                        if (cachedSnap.Status == ProviderStatus.Ok && cachedSnap.Buckets.Count > 0)
                        {
                            return cachedSnap;
                        }
                    }
                }
                catch
                {
                }
            }

            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create("https://api.anthropic.com/api/oauth/usage");
                req.Method = "GET";
                req.Timeout = 8000;
                req.ReadWriteTimeout = 8000;
                req.UserAgent = "claude-code/2.1.347";
                req.Accept = "application/json";
                req.Headers["Authorization"] = "Bearer " + accessToken;
                req.Headers["anthropic-beta"] = "oauth-2025-04-20";

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream s = resp.GetResponseStream())
                using (StreamReader reader = new StreamReader(s, Encoding.UTF8))
                {
                    string body = reader.ReadToEnd();
                    ProviderSnapshot liveSnap = ClaudeParser.ParseOAuthUsageJson(body, DateTime.UtcNow, subscriptionType);
                    if (liveSnap.Status == ProviderStatus.Ok && liveSnap.Buckets.Count > 0)
                    {
                        try
                        {
                            string dir = Path.GetDirectoryName(oauthCachePath);
                            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                            File.WriteAllText(oauthCachePath, body, Encoding.UTF8);
                        }
                        catch
                        {
                        }
                        return liveSnap;
                    }
                }
            }
            catch
            {
                // Network error or 429 throttle: fall back to stale cache if reasonably recent
                if (File.Exists(oauthCachePath))
                {
                    try
                    {
                        DateTime mtime = File.GetLastWriteTimeUtc(oauthCachePath);
                        if ((DateTime.UtcNow - mtime).TotalSeconds <= OAuthCacheStaleFallbackSeconds)
                        {
                            string cachedJson = CliHelpers.ReadAllTextShared(oauthCachePath);
                            ProviderSnapshot fallbackSnap = ClaudeParser.ParseOAuthUsageJson(cachedJson, mtime, subscriptionType);
                            if (fallbackSnap.Status == ProviderStatus.Ok && fallbackSnap.Buckets.Count > 0)
                            {
                                return fallbackSnap;
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }
            return null;
        }

        private static string ReadPlanTierFromClaudeConfig()
        {
            try
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string cfgPath = Path.Combine(home, ".claude.json");
                if (!File.Exists(cfgPath)) return string.Empty;

                string raw = CliHelpers.ReadAllTextShared(cfgPath);
                Dictionary<string, object> root = JsonHelpers.TryDeserializeObject(raw);
                if (root == null) return string.Empty;

                Dictionary<string, object> oauthAccount = JsonHelpers.GetObject(root, "oauthAccount") as Dictionary<string, object>;
                if (oauthAccount != null)
                {
                    string rateTier = JsonHelpers.GetString(oauthAccount, "userRateLimitTier", "organizationRateLimitTier");
                    string orgType = JsonHelpers.GetString(oauthAccount, "organizationType");
                    if (!string.IsNullOrEmpty(rateTier) && rateTier.IndexOf("max", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return rateTier;
                    }
                    if (!string.IsNullOrEmpty(orgType))
                    {
                        return orgType;
                    }
                    return rateTier;
                }
            }
            catch
            {
            }
            return string.Empty;
        }

        internal static string ToExtendedPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;

            string full = path;
            try
            {
                if (path.Length < 248)
                {
                    full = Path.GetFullPath(path);
                }
            }
            catch
            {
                full = path;
            }

            if (full.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return @"\\?\UNC\" + full.Substring(2);
            }
            return @"\\?\" + full;
        }

        internal static List<string> EnumerateJsonlFilesSafe(string rootDir)
        {
            List<string> results = new List<string>();
            if (string.IsNullOrEmpty(rootDir)) return results;

            string startDir = ToExtendedPath(rootDir);
            Stack<string> pending = new Stack<string>();
            HashSet<string> visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            pending.Push(startDir);
            visited.Add(startDir);

            while (pending.Count > 0)
            {
                string currentDir = pending.Pop();
                try
                {
                    string[] files = Directory.GetFiles(currentDir, "*.jsonl", SearchOption.TopDirectoryOnly);
                    if (files != null)
                    {
                        for (int i = 0; i < files.Length; i++)
                        {
                            results.Add(ToExtendedPath(files[i]));
                        }
                    }
                }
                catch
                {
                    // Skip unreadable directory files without aborting sibling folders
                }

                try
                {
                    string[] subDirs = Directory.GetDirectories(currentDir);
                    if (subDirs != null)
                    {
                        for (int i = 0; i < subDirs.Length; i++)
                        {
                            string sub = ToExtendedPath(subDirs[i]);
                            try
                            {
                                if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0)
                                {
                                    continue;
                                }
                            }
                            catch
                            {
                                // Proceed cautiously if attribute check fails
                            }
                            if (visited.Add(sub))
                            {
                                pending.Push(sub);
                            }
                        }
                    }
                }
                catch
                {
                    // Skip unreadable subdirectories without aborting sibling folders
                }
            }

            return results;
        }

        private static ProviderSnapshot TryFetchLocalProjectSessions()
        {
            try
            {
                string projectsDir = Path.Combine(GetClaudeDir(), "projects");
                if (!Directory.Exists(ToExtendedPath(projectsDir))) return null;

                List<string> rawFiles = EnumerateJsonlFilesSafe(projectsDir);
                if (rawFiles.Count == 0) return null;

                List<KeyValuePair<string, DateTime>> datedFiles = new List<KeyValuePair<string, DateTime>>();
                for (int i = 0; i < rawFiles.Count; i++)
                {
                    string f = rawFiles[i];
                    try
                    {
                        DateTime mtimeUtc = File.GetLastWriteTimeUtc(f);
                        if (mtimeUtc.Year > 1601)
                        {
                            datedFiles.Add(new KeyValuePair<string, DateTime>(f, mtimeUtc));
                        }
                    }
                    catch
                    {
                        // Ignore unreadable file metadata
                    }
                }

                if (datedFiles.Count == 0) return null;

                datedFiles.Sort(delegate(KeyValuePair<string, DateTime> a, KeyValuePair<string, DateTime> b)
                {
                    return b.Value.CompareTo(a.Value);
                });

                DateTime utcNow = DateTime.UtcNow;
                DateTime cutoffUtc = utcNow.AddDays(-7);
                HashSet<string> seenIds = new HashSet<string>(StringComparer.Ordinal);
                List<ClaudeParser.ClaudeTurnRecord> turns = new List<ClaudeParser.ClaudeTurnRecord>();

                int maxFiles = Math.Min(datedFiles.Count, 25);
                for (int i = 0; i < maxFiles; i++)
                {
                    KeyValuePair<string, DateTime> entry = datedFiles[i];
                    if (entry.Value < cutoffUtc) break;

                    try
                    {
                        using (FileStream fs = new FileStream(entry.Key, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (StreamReader reader = new StreamReader(fs, Encoding.UTF8, true))
                        {
                            ClaudeParser.CollectTurnsFromJsonlStream(reader, cutoffUtc, seenIds, turns);
                        }
                    }
                    catch
                    {
                        // Ignore unreadable file
                    }
                }

                if (turns.Count == 0) return null;

                string planTier = ReadPlanTierFromClaudeConfig();
                ProviderSnapshot snap = ClaudeParser.BuildLocalSessionSnapshot(turns, utcNow, planTier);
                return (snap.Status == ProviderStatus.Ok && snap.Buckets.Count > 0) ? snap : null;
            }
            catch
            {
                return null;
            }
        }

        public ProviderSnapshot Fetch(AppSettings settings)
        {
            string cachePath = AppSettings.GetClaudeCachePath();
            ProviderSnapshot statuslineParsed = null;
            double statuslineAgeSeconds = double.MaxValue;

            if (File.Exists(cachePath))
            {
                try
                {
                    DateTime mtime = File.GetLastWriteTimeUtc(cachePath);
                    statuslineAgeSeconds = (DateTime.UtcNow - mtime).TotalSeconds;
                    string json = CliHelpers.ReadAllTextShared(cachePath);
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        statuslineParsed = ClaudeParser.ParseStatusLineJson(json, mtime);
                        if (statuslineParsed.Status == ProviderStatus.Ok && statuslineAgeSeconds <= StatusLineFreshSeconds)
                        {
                            return statuslineParsed;
                        }
                    }
                }
                catch
                {
                    // Fall through to OAuth & local session checks
                }
            }

            ProviderSnapshot oauthSnap = TryFetchOAuthUsage();
            if (oauthSnap != null && oauthSnap.Status == ProviderStatus.Ok && oauthSnap.Buckets.Count > 0)
            {
                return oauthSnap;
            }

            if (statuslineParsed != null && statuslineParsed.Status == ProviderStatus.Ok)
            {
                return statuslineParsed;
            }

            ProviderSnapshot localSnap = TryFetchLocalProjectSessions();
            if (localSnap != null && localSnap.Status == ProviderStatus.Ok && localSnap.Buckets.Count > 0)
            {
                return localSnap;
            }

            if (statuslineParsed != null && statuslineParsed.Status == ProviderStatus.WaitingForData)
            {
                return statuslineParsed;
            }

            if (!IsInstalled())
            {
                ProviderSnapshot notInstalled = ProviderSnapshot.CreateDefault(ProviderId.Claude);
                notInstalled.Status = ProviderStatus.NotInstalled;
                notInstalled.MessageKey = "msg_claude_not_installed";
                notInstalled.Message = I18n.T("msg_claude_not_installed");
                return notInstalled;
            }

            if (IsBridgeConfigured())
            {
                ProviderSnapshot waiting = ProviderSnapshot.CreateDefault(ProviderId.Claude);
                waiting.Status = ProviderStatus.WaitingForData;
                waiting.MessageKey = "msg_claude_waiting";
                waiting.Message = I18n.T("msg_claude_waiting");
                return waiting;
            }

            ProviderSnapshot needsSetup = ProviderSnapshot.CreateDefault(ProviderId.Claude);
            needsSetup.Status = ProviderStatus.NeedsSetup;
            needsSetup.MessageKey = "msg_claude_needs_setup";
            needsSetup.Message = I18n.T("msg_claude_needs_setup");
            return needsSetup;
        }

        public static bool ConfigureStatusLineBridge(out string statusMessage)
        {
            try
            {
                string appDir = AppSettings.GetAppDataDirectory();
                if (!Directory.Exists(appDir))
                {
                    Directory.CreateDirectory(appDir);
                }

                string bridgePath = AppSettings.GetClaudeBridgeScriptPath();
                string scriptContent =
                    "$ErrorActionPreference = 'SilentlyContinue'\r\n" +
                    "$raw = [Console]::In.ReadToEnd()\r\n" +
                    "if ([string]::IsNullOrWhiteSpace($raw)) { exit 0 }\r\n" +
                    "$dir = Join-Path $env:LOCALAPPDATA 'AIQuotaHUD'\r\n" +
                    "if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }\r\n" +
                    "$outFile = Join-Path $dir 'claude_quota.json'\r\n" +
                    "[System.IO.File]::WriteAllText($outFile, $raw, [System.Text.Encoding]::UTF8)\r\n" +
                    "try {\r\n" +
                    "  $d = $raw | ConvertFrom-Json\r\n" +
                    "  $parts = @()\r\n" +
                    "  if ($d.model -and $d.model.display_name) { $parts += $d.model.display_name }\r\n" +
                    "  if ($d.rate_limits -and $d.rate_limits.five_hour -and $null -ne $d.rate_limits.five_hour.used_percentage) {\r\n" +
                    "    $rem5 = [int][Math]::Round(100 - [double]$d.rate_limits.five_hour.used_percentage)\r\n" +
                    "    $parts += \"5h:$rem5%\"\r\n" +
                    "  }\r\n" +
                    "  if ($d.rate_limits -and $d.rate_limits.seven_day -and $null -ne $d.rate_limits.seven_day.used_percentage) {\r\n" +
                    "    $rem7 = [int][Math]::Round(100 - [double]$d.rate_limits.seven_day.used_percentage)\r\n" +
                    "    $parts += \"7d:$rem7%\"\r\n" +
                    "  }\r\n" +
                    "  if ($parts.Count -gt 0) { Write-Output ($parts -join ' | ') }\r\n" +
                    "} catch {}\r\n";

                File.WriteAllText(bridgePath, scriptContent, Encoding.UTF8);

                string claudeDir = GetClaudeDir();
                if (!Directory.Exists(claudeDir))
                {
                    Directory.CreateDirectory(claudeDir);
                }

                string settingsPath = GetClaudeSettingsPath();
                Dictionary<string, object> root = new Dictionary<string, object>();

                if (File.Exists(settingsPath))
                {
                    string existing = File.ReadAllText(settingsPath, Encoding.UTF8);
                    try
                    {
                        File.Copy(settingsPath, settingsPath + ".bak", true);
                    }
                    catch { }

                    Dictionary<string, object> parsed = JsonHelpers.TryDeserializeObject(existing);
                    if (parsed != null)
                    {
                        root = parsed;
                    }
                }

                Dictionary<string, object> statusLineObj = new Dictionary<string, object>();
                statusLineObj["type"] = "command";
                statusLineObj["command"] = string.Format(
                    "powershell -NoProfile -ExecutionPolicy Bypass -File \"{0}\"",
                    bridgePath);

                root["statusLine"] = statusLineObj;

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                string serialized = serializer.Serialize(root);
                File.WriteAllText(settingsPath, serialized, Encoding.UTF8);

                statusMessage = "Đã cấu hình statusLine cho Claude Code!";
                return true;
            }
            catch (Exception ex)
            {
                statusMessage = "Lỗi cấu hình Claude: " + ex.Message;
                return false;
            }
        }
    }

    public class CodexProvider : IQuotaProvider
    {
        public ProviderId Id
        {
            get { return ProviderId.Codex; }
        }

        private static string GetCodexDir()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, ".codex");
        }

        private static string GetSessionsDir()
        {
            return Path.Combine(GetCodexDir(), "sessions");
        }

        public static bool IsInstalled()
        {
            if (Directory.Exists(GetCodexDir())) return true;
            string exe = CliHelpers.FindOnPath("codex.exe", "codex.cmd", "codex");
            return !string.IsNullOrEmpty(exe);
        }

        private static ProviderSnapshot TryFetchWhamUsageApi()
        {
            try
            {
                string authPath = Path.Combine(GetCodexDir(), "auth.json");
                if (!File.Exists(authPath)) return null;

                string rawAuth = CliHelpers.ReadAllTextShared(authPath);
                Dictionary<string, object> authObj = JsonHelpers.TryDeserializeObject(rawAuth);
                if (authObj == null) return null;

                Dictionary<string, object> tokens = JsonHelpers.GetObject(authObj, "tokens") as Dictionary<string, object>;
                if (tokens == null) return null;

                string accessToken = JsonHelpers.GetString(tokens, "access_token");
                if (string.IsNullOrEmpty(accessToken)) return null;
                string accountId = JsonHelpers.GetString(tokens, "account_id");

                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create("https://chatgpt.com/backend-api/wham/usage");
                req.Method = "GET";
                req.Timeout = 8000;
                req.ReadWriteTimeout = 8000;
                req.UserAgent = "codex_cli_rs/0.0.0";
                req.Accept = "application/json";
                req.Headers["Authorization"] = "Bearer " + accessToken;
                if (!string.IsNullOrEmpty(accountId))
                {
                    req.Headers["ChatGPT-Account-Id"] = accountId;
                }

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream s = resp.GetResponseStream())
                using (StreamReader reader = new StreamReader(s, Encoding.UTF8))
                {
                    string body = reader.ReadToEnd();
                    ProviderSnapshot liveSnap = CodexParser.ParseWhamUsageJson(body, DateTime.UtcNow);
                    if (liveSnap.Status == ProviderStatus.Ok && liveSnap.Buckets.Count > 0)
                    {
                        return liveSnap;
                    }
                }
            }
            catch
            {
                // Fall back to local session JSONL logs
            }
            return null;
        }

        public ProviderSnapshot Fetch(AppSettings settings)
        {
            ProviderSnapshot liveApi = TryFetchWhamUsageApi();
            if (liveApi != null && liveApi.Status == ProviderStatus.Ok && liveApi.Buckets.Count > 0)
            {
                return liveApi;
            }

            string sessionsDir = GetSessionsDir();
            if (Directory.Exists(sessionsDir))
            {
                try
                {
                    string[] files = Directory.GetFiles(sessionsDir, "*.jsonl", SearchOption.AllDirectories);
                    if (files.Length > 0)
                    {
                        Array.Sort(files, delegate(string a, string b)
                        {
                            return File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a));
                        });

                        int maxFilesToCheck = Math.Min(files.Length, 5);
                        ProviderSnapshot fallbackWaiting = null;

                        for (int i = 0; i < maxFilesToCheck; i++)
                        {
                            string path = files[i];
                            DateTime mtime = File.GetLastWriteTimeUtc(path);
                            string[] lines = CliHelpers.ReadAllLinesShared(path);
                            ProviderSnapshot parsed = CodexParser.ParseSessionJsonlLines(lines, mtime);
                            if (parsed.Status == ProviderStatus.Ok && parsed.Buckets.Count > 0)
                            {
                                return parsed;
                            }
                            if (fallbackWaiting == null)
                            {
                                fallbackWaiting = parsed;
                            }
                        }

                        if (fallbackWaiting != null)
                        {
                            return fallbackWaiting;
                        }
                    }
                }
                catch
                {
                    // Fall through to status checks
                }
            }

            if (IsInstalled())
            {
                ProviderSnapshot waiting = ProviderSnapshot.CreateDefault(ProviderId.Codex);
                waiting.Status = ProviderStatus.WaitingForData;
                waiting.MessageKey = "msg_codex_waiting";
                waiting.Message = I18n.T("msg_codex_waiting");
                return waiting;
            }

            ProviderSnapshot notInstalled = ProviderSnapshot.CreateDefault(ProviderId.Codex);
            notInstalled.Status = ProviderStatus.NotInstalled;
            notInstalled.MessageKey = "msg_codex_not_installed";
            notInstalled.Message = I18n.T("msg_codex_not_installed");
            return notInstalled;
        }
    }

    public static class QuotaAggregator
    {
        public static MultiQuotaSnapshot FetchAll(AppSettings settings)
        {
            if (settings != null && settings.DemoMode)
            {
                return MultiQuotaSnapshot.CreateDemo();
            }

            List<IQuotaProvider> active = new List<IQuotaProvider>();
            if (settings == null || settings.EnableAntigravity) active.Add(new AntigravityProvider());
            if (settings == null || settings.EnableClaude) active.Add(new ClaudeProvider());
            if (settings == null || settings.EnableCodex) active.Add(new CodexProvider());

            MultiQuotaSnapshot result = new MultiQuotaSnapshot();
            result.IsDemo = false;
            result.FetchedAtUtc = DateTime.UtcNow;

            if (active.Count == 0)
            {
                return result;
            }

            ProviderSnapshot[] outputs = new ProviderSnapshot[active.Count];
            ManualResetEvent[] doneEvents = new ManualResetEvent[active.Count];

            for (int i = 0; i < active.Count; i++)
            {
                int index = i;
                IQuotaProvider provider = active[i];
                doneEvents[index] = new ManualResetEvent(false);

                ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        outputs[index] = provider.Fetch(settings);
                    }
                    catch (Exception ex)
                    {
                        ProviderSnapshot err = ProviderSnapshot.CreateDefault(provider.Id);
                        err.Status = ProviderStatus.Error;
                        err.Message = ex.Message;
                        outputs[index] = err;
                    }
                    finally
                    {
                        doneEvents[index].Set();
                    }
                });
            }

            for (int i = 0; i < doneEvents.Length; i++)
            {
                doneEvents[i].WaitOne(22000);
                doneEvents[i].Close();
                if (outputs[i] != null)
                {
                    result.Providers.Add(outputs[i]);
                }
            }

            return result;
        }

        public static bool IsAnyAiAppRunning()
        {
            int currentPid = 0;
            using (Process self = Process.GetCurrentProcess())
            {
                currentPid = self.Id;
            }

            Process[] procs = null;
            try
            {
                procs = Process.GetProcesses();
                for (int i = 0; i < procs.Length; i++)
                {
                    Process p = procs[i];
                    try
                    {
                        if (p.Id == currentPid) continue;
                        string name = (p.ProcessName ?? string.Empty).ToLowerInvariant();
                        if (name.Contains("antigravity") || name.Contains("claude") || name.Contains("codex"))
                        {
                            return true;
                        }
                    }
                    catch
                    {
                        // Ignore inaccessible process
                    }
                }
            }
            catch
            {
                return false;
            }
            finally
            {
                if (procs != null)
                {
                    for (int i = 0; i < procs.Length; i++)
                    {
                        try { procs[i].Dispose(); } catch { }
                    }
                }
            }
            return false;
        }
    }
}
