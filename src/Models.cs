using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace AIQuotaHUD
{
    public enum ProviderId
    {
        Antigravity = 0,
        Claude = 1,
        Codex = 2
    }

    public enum ProviderStatus
    {
        Ok = 0,
        NotInstalled = 1,
        NeedsSetup = 2,
        WaitingForData = 3,
        Error = 4
    }

    public class QuotaBucket
    {
        private string _id;
        private string _displayName;
        private string _window;
        private double _remainingFraction;
        private DateTime? _resetTimeUtc;
        private long? _resetInSeconds;
        private string _extraNote;
        private bool _disabled;

        public QuotaBucket()
        {
            _id = string.Empty;
            _displayName = string.Empty;
            _window = string.Empty;
            _extraNote = string.Empty;
        }

        public string Id
        {
            get { return _id; }
            set { _id = value ?? string.Empty; }
        }

        public string DisplayName
        {
            get { return _displayName; }
            set { _displayName = value ?? string.Empty; }
        }

        public string Window
        {
            get { return _window; }
            set { _window = value ?? string.Empty; }
        }

        public double RemainingFraction
        {
            get { return _remainingFraction; }
            set
            {
                if (double.IsNaN(value) || double.IsInfinity(value))
                {
                    _remainingFraction = 0.0;
                }
                else if (value < 0.0)
                {
                    _remainingFraction = 0.0;
                }
                else if (value > 1.0)
                {
                    _remainingFraction = 1.0;
                }
                else
                {
                    _remainingFraction = value;
                }
            }
        }

        public DateTime? ResetTimeUtc
        {
            get { return _resetTimeUtc; }
            set { _resetTimeUtc = value; }
        }

        public long? ResetInSeconds
        {
            get { return _resetInSeconds; }
            set { _resetInSeconds = value; }
        }

        public string ExtraNote
        {
            get { return _extraNote; }
            set { _extraNote = value ?? string.Empty; }
        }

        public bool Disabled
        {
            get { return _disabled; }
            set { _disabled = value; }
        }

        public bool IsThirdPartyBucket()
        {
            string id = (_id ?? string.Empty).ToLowerInvariant();
            return id == "3p" || id.StartsWith("3p-", StringComparison.Ordinal) ||
                   id.StartsWith("3p_", StringComparison.Ordinal) ||
                   id.StartsWith("third-party", StringComparison.Ordinal);
        }

        public int Percent
        {
            get
            {
                int pct = (int)Math.Round(_remainingFraction * 100.0);
                if (pct < 0) return 0;
                if (pct > 100) return 100;
                return pct;
            }
        }

        public string GetResetCountdownText(DateTime utcNow)
        {
            TimeSpan? remaining = null;

            if (_resetTimeUtc.HasValue && _resetTimeUtc.Value.Year > 1971)
            {
                TimeSpan diff = _resetTimeUtc.Value - utcNow;
                if (diff.TotalSeconds > 0)
                {
                    remaining = diff;
                }
                else
                {
                    return I18n.T("reset_due");
                }
            }
            else if (_resetInSeconds.HasValue && _resetInSeconds.Value > 0)
            {
                remaining = TimeSpan.FromSeconds((double)_resetInSeconds.Value);
            }

            if (!remaining.HasValue)
            {
                return "—";
            }

            return I18n.FormatCountdown(remaining.Value);
        }
    }

    public class ProviderSnapshot
    {
        private ProviderId _provider;
        private string _displayName;
        private string _shortCode;
        private string _accentHex;
        private string _account;
        private string _plan;
        private DateTime _fetchedAtUtc;
        private List<QuotaBucket> _buckets;
        private string _source;
        private ProviderStatus _status;
        private string _message;
        private string _messageKey;
        private string _rawOutput;

        public ProviderSnapshot()
        {
            _displayName = string.Empty;
            _shortCode = string.Empty;
            _accentHex = "#38BDF8";
            _account = string.Empty;
            _plan = string.Empty;
            _fetchedAtUtc = DateTime.UtcNow;
            _buckets = new List<QuotaBucket>();
            _source = string.Empty;
            _status = ProviderStatus.Ok;
            _message = string.Empty;
            _messageKey = string.Empty;
            _rawOutput = string.Empty;
        }

        public ProviderId Provider
        {
            get { return _provider; }
            set { _provider = value; }
        }

        public string DisplayName
        {
            get { return _displayName; }
            set { _displayName = value ?? string.Empty; }
        }

        public string ShortCode
        {
            get { return _shortCode; }
            set { _shortCode = value ?? string.Empty; }
        }

        public string AccentHex
        {
            get { return _accentHex; }
            set { _accentHex = string.IsNullOrEmpty(value) ? "#38BDF8" : value; }
        }

        public string Account
        {
            get { return _account; }
            set { _account = value ?? string.Empty; }
        }

        public string Plan
        {
            get { return _plan; }
            set { _plan = value ?? string.Empty; }
        }

        public DateTime FetchedAtUtc
        {
            get { return _fetchedAtUtc; }
            set { _fetchedAtUtc = value; }
        }

        public List<QuotaBucket> Buckets
        {
            get { return _buckets; }
            set { _buckets = value ?? new List<QuotaBucket>(); }
        }

        public string Source
        {
            get { return _source; }
            set { _source = value ?? string.Empty; }
        }

        public ProviderStatus Status
        {
            get { return _status; }
            set { _status = value; }
        }

        public string Message
        {
            get { return _message; }
            set { _message = value ?? string.Empty; }
        }

        public string MessageKey
        {
            get { return _messageKey; }
            set { _messageKey = value ?? string.Empty; }
        }

        public string GetLocalizedMessage()
        {
            if (!string.IsNullOrEmpty(_messageKey))
            {
                return I18n.T(_messageKey);
            }
            return _message;
        }

        public string RawOutput
        {
            get { return _rawOutput; }
            set { _rawOutput = value ?? string.Empty; }
        }

        public QuotaBucket GetPrimaryBucket()
        {
            if (_buckets == null || _buckets.Count == 0)
            {
                return null;
            }

            QuotaBucket lowest = null;
            for (int i = 0; i < _buckets.Count; i++)
            {
                QuotaBucket b = _buckets[i];
                if (b.Disabled) continue;
                if (lowest == null || b.RemainingFraction < lowest.RemainingFraction)
                {
                    lowest = b;
                }
            }
            return lowest != null ? lowest : _buckets[0];
        }

        public List<QuotaBucket> GetCompactBuckets()
        {
            List<QuotaBucket> result = new List<QuotaBucket>();
            if (_buckets == null || _buckets.Count == 0)
            {
                return result;
            }

            List<QuotaBucket> pool = new List<QuotaBucket>();
            for (int i = 0; i < _buckets.Count; i++)
            {
                if (!_buckets[i].Disabled)
                {
                    pool.Add(_buckets[i]);
                }
            }
            if (pool.Count == 0)
            {
                pool.AddRange(_buckets);
            }

            QuotaBucket fiveHour = null;
            QuotaBucket weekly = null;

            // For Antigravity, prefer native Gemini buckets before 3P (Claude/GPT) buckets
            for (int pass = 0; pass < 2; pass++)
            {
                bool allowThirdParty = (pass == 1) || (_provider != ProviderId.Antigravity);
                for (int i = 0; i < pool.Count; i++)
                {
                    QuotaBucket b = pool[i];
                    if (!allowThirdParty && b.IsThirdPartyBucket()) continue;

                    string id = (b.Id ?? string.Empty).ToLowerInvariant();
                    string win = (b.Window ?? string.Empty).ToLowerInvariant();
                    if (fiveHour == null &&
                        (id == "five_hour" || id == "primary" || id.IndexOf("5h", StringComparison.Ordinal) >= 0 || id.IndexOf("5-hour", StringComparison.Ordinal) >= 0 ||
                         win.StartsWith("5h", StringComparison.Ordinal) || win.StartsWith("5 hour", StringComparison.Ordinal)))
                    {
                        fiveHour = b;
                        continue;
                    }
                    if (weekly == null &&
                        (id == "seven_day" || id == "secondary" || id.IndexOf("weekly", StringComparison.Ordinal) >= 0 || id.IndexOf("7d", StringComparison.Ordinal) >= 0 ||
                         win.StartsWith("7d", StringComparison.Ordinal) || win.StartsWith("7 day", StringComparison.Ordinal) || win.StartsWith("week", StringComparison.Ordinal)))
                    {
                        weekly = b;
                    }
                }
            }

            if (weekly != null) result.Add(weekly);
            if (fiveHour != null && !object.ReferenceEquals(fiveHour, weekly)) result.Add(fiveHour);

            if (result.Count > 0)
            {
                return result;
            }

            for (int i = 0; i < pool.Count && result.Count < 2; i++)
            {
                string id = (pool[i].Id ?? string.Empty).ToLowerInvariant();
                if (id == "spend_limit" && pool.Count > 1) continue;
                result.Add(pool[i]);
            }
            if (result.Count == 0 && pool.Count > 0)
            {
                result.Add(pool[0]);
            }
            return result;
        }

        public static ProviderSnapshot CreateDefault(ProviderId id)
        {
            ProviderSnapshot snap = new ProviderSnapshot();
            snap.Provider = id;
            if (id == ProviderId.Antigravity)
            {
                snap.DisplayName = "Antigravity";
                snap.ShortCode = "AGY";
                snap.AccentHex = "#38BDF8";
            }
            else if (id == ProviderId.Claude)
            {
                snap.DisplayName = "Claude";
                snap.ShortCode = "CLD";
                snap.AccentHex = "#F59E0B";
            }
            else
            {
                snap.DisplayName = "Codex";
                snap.ShortCode = "CDX";
                snap.AccentHex = "#10B981";
            }
            return snap;
        }
    }

    public class MultiQuotaSnapshot
    {
        private List<ProviderSnapshot> _providers;
        private bool _isDemo;
        private DateTime _fetchedAtUtc;

        public MultiQuotaSnapshot()
        {
            _providers = new List<ProviderSnapshot>();
            _fetchedAtUtc = DateTime.UtcNow;
        }

        public List<ProviderSnapshot> Providers
        {
            get { return _providers; }
            set { _providers = value ?? new List<ProviderSnapshot>(); }
        }

        public bool IsDemo
        {
            get { return _isDemo; }
            set { _isDemo = value; }
        }

        public DateTime FetchedAtUtc
        {
            get { return _fetchedAtUtc; }
            set { _fetchedAtUtc = value; }
        }

        public ProviderSnapshot GetById(ProviderId id)
        {
            for (int i = 0; i < _providers.Count; i++)
            {
                if (_providers[i].Provider == id)
                {
                    return _providers[i];
                }
            }
            return null;
        }

        public double? GetWorstFraction()
        {
            double? worst = null;
            for (int i = 0; i < _providers.Count; i++)
            {
                ProviderSnapshot p = _providers[i];
                if (p.Status != ProviderStatus.Ok) continue;
                QuotaBucket primary = p.GetPrimaryBucket();
                if (primary == null) continue;
                if (!worst.HasValue || primary.RemainingFraction < worst.Value)
                {
                    worst = primary.RemainingFraction;
                }
            }
            return worst;
        }

        public int CountOkProviders()
        {
            int count = 0;
            for (int i = 0; i < _providers.Count; i++)
            {
                if (_providers[i].Status == ProviderStatus.Ok && _providers[i].Buckets.Count > 0)
                {
                    count++;
                }
            }
            return count;
        }

        public static MultiQuotaSnapshot CreateDemo()
        {
            DateTime now = DateTime.UtcNow;
            MultiQuotaSnapshot multi = new MultiQuotaSnapshot();
            multi.IsDemo = true;
            multi.FetchedAtUtc = now;

            // 1. Antigravity demo
            ProviderSnapshot agy = ProviderSnapshot.CreateDefault(ProviderId.Antigravity);
            agy.Plan = "AI Pro (Demo)";
            agy.Source = "demo";
            agy.Status = ProviderStatus.Ok;
            agy.FetchedAtUtc = now;

            QuotaBucket a1 = new QuotaBucket();
            a1.Id = "gemini-5h";
            a1.DisplayName = "Gemini 5h";
            a1.Window = "5h";
            a1.RemainingFraction = 0.84;
            a1.ResetTimeUtc = now.AddHours(3).AddMinutes(40);
            agy.Buckets.Add(a1);

            QuotaBucket a2 = new QuotaBucket();
            a2.Id = "gemini-weekly";
            a2.DisplayName = "Gemini Weekly";
            a2.Window = "7d";
            a2.RemainingFraction = 0.62;
            a2.ResetTimeUtc = now.AddDays(2).AddHours(5);
            agy.Buckets.Add(a2);
            multi.Providers.Add(agy);

            // 2. Claude Code demo
            ProviderSnapshot cld = ProviderSnapshot.CreateDefault(ProviderId.Claude);
            cld.Plan = "Claude Opus (Demo)";
            cld.Source = "demo";
            cld.Status = ProviderStatus.Ok;
            cld.FetchedAtUtc = now;

            QuotaBucket c1 = new QuotaBucket();
            c1.Id = "five_hour";
            c1.DisplayName = "Claude 5h";
            c1.Window = "5h";
            c1.RemainingFraction = 0.58;
            c1.ResetTimeUtc = now.AddHours(2).AddMinutes(15);
            cld.Buckets.Add(c1);

            QuotaBucket c2 = new QuotaBucket();
            c2.Id = "seven_day";
            c2.DisplayName = "Claude Weekly";
            c2.Window = "7d";
            c2.RemainingFraction = 0.71;
            c2.ResetTimeUtc = now.AddDays(4).AddHours(8);
            cld.Buckets.Add(c2);
            multi.Providers.Add(cld);

            // 3. Codex CLI demo
            ProviderSnapshot cdx = ProviderSnapshot.CreateDefault(ProviderId.Codex);
            cdx.Plan = "Codex Plus (Demo)";
            cdx.Source = "demo";
            cdx.Status = ProviderStatus.Ok;
            cdx.FetchedAtUtc = now;

            QuotaBucket x1 = new QuotaBucket();
            x1.Id = "primary";
            x1.DisplayName = "Codex 5h";
            x1.Window = "5h";
            x1.RemainingFraction = 0.74;
            x1.ResetTimeUtc = now.AddHours(4).AddMinutes(5);
            cdx.Buckets.Add(x1);

            QuotaBucket x2 = new QuotaBucket();
            x2.Id = "secondary";
            x2.DisplayName = "Codex Weekly";
            x2.Window = "7d";
            x2.RemainingFraction = 0.88;
            x2.ResetTimeUtc = now.AddDays(5).AddHours(12);
            cdx.Buckets.Add(x2);
            multi.Providers.Add(cdx);

            return multi;
        }
    }

    public class AppSettings
    {
        public const string AppVersion = "1.2.3";
        private const string RunRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string StartupApprovedRunKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private const string RunValueName = "AIQuotaHUD";

        private string _corner;
        private double _customLeft;
        private double _customTop;
        private int _refreshIntervalSeconds;
        private double _opacity;
        private bool _compactMode;
        private string _activeTab;
        private bool _enableAntigravity;
        private bool _enableClaude;
        private bool _enableCodex;
        private bool _onlyShowWhenAiAppRunning;
        private bool _demoMode;
        private string _agyPath;
        private string _language;
        private bool _enableAlerts;
        private int _alertThresholdPercent;
        private bool _clickThroughMode;
        private bool _showSparklines;
        private bool _enableMobileServer;
        private int _mobileServerPort;
        private bool _checkUpdates;
        private bool _globalHotkeyEnabled;
        private bool _showAntigravity3P;

        public AppSettings()
        {
            _corner = "TopRight";
            _customLeft = 0.0;
            _customTop = 0.0;
            _refreshIntervalSeconds = 60;
            _opacity = 0.92;
            _compactMode = false;
            _activeTab = "All";
            _enableAntigravity = true;
            _enableClaude = false;
            _enableCodex = true;
            _onlyShowWhenAiAppRunning = false;
            _demoMode = false;
            _agyPath = string.Empty;
            _language = "en";
            _enableAlerts = true;
            _alertThresholdPercent = 20;
            _clickThroughMode = false;
            _showSparklines = true;
            _enableMobileServer = false;
            _mobileServerPort = 7890;
            _checkUpdates = true;
            _globalHotkeyEnabled = true;
            _showAntigravity3P = true;
        }

        public string Corner
        {
            get { return _corner; }
            set { _corner = string.IsNullOrEmpty(value) ? "TopRight" : value; }
        }

        public double CustomLeft
        {
            get { return _customLeft; }
            set { _customLeft = value; }
        }

        public double CustomTop
        {
            get { return _customTop; }
            set { _customTop = value; }
        }

        public int RefreshIntervalSeconds
        {
            get { return _refreshIntervalSeconds; }
            set
            {
                if (value < 15) _refreshIntervalSeconds = 15;
                else if (value > 3600) _refreshIntervalSeconds = 3600;
                else _refreshIntervalSeconds = value;
            }
        }

        public double Opacity
        {
            get { return _opacity; }
            set
            {
                if (value < 0.35) _opacity = 0.35;
                else if (value > 1.0) _opacity = 1.0;
                else _opacity = value;
            }
        }

        public bool CompactMode
        {
            get { return _compactMode; }
            set { _compactMode = value; }
        }

        public string ActiveTab
        {
            get { return _activeTab; }
            set { _activeTab = string.IsNullOrEmpty(value) ? "All" : value; }
        }

        public bool EnableAntigravity
        {
            get { return _enableAntigravity; }
            set { _enableAntigravity = value; }
        }

        public bool EnableClaude
        {
            get { return _enableClaude; }
            set { _enableClaude = value; }
        }

        public bool EnableCodex
        {
            get { return _enableCodex; }
            set { _enableCodex = value; }
        }

        public bool OnlyShowWhenAiAppRunning
        {
            get { return _onlyShowWhenAiAppRunning; }
            set { _onlyShowWhenAiAppRunning = value; }
        }

        public bool DemoMode
        {
            get { return _demoMode; }
            set { _demoMode = value; }
        }

        public string AgyPath
        {
            get { return _agyPath; }
            set { _agyPath = value ?? string.Empty; }
        }

        public string Language
        {
            get { return _language; }
            set { _language = string.IsNullOrEmpty(value) ? "en" : value; }
        }

        public bool EnableAlerts
        {
            get { return _enableAlerts; }
            set { _enableAlerts = value; }
        }

        public int AlertThresholdPercent
        {
            get { return _alertThresholdPercent; }
            set
            {
                if (value < 5) _alertThresholdPercent = 5;
                else if (value > 50) _alertThresholdPercent = 50;
                else _alertThresholdPercent = value;
            }
        }

        public bool ClickThroughMode
        {
            get { return _clickThroughMode; }
            set { _clickThroughMode = value; }
        }

        public bool ShowSparklines
        {
            get { return _showSparklines; }
            set { _showSparklines = value; }
        }

        public bool EnableMobileServer
        {
            get { return _enableMobileServer; }
            set { _enableMobileServer = value; }
        }

        public int MobileServerPort
        {
            get { return _mobileServerPort; }
            set
            {
                if (value < 1024) _mobileServerPort = 1024;
                else if (value > 65535) _mobileServerPort = 65535;
                else _mobileServerPort = value;
            }
        }

        public bool CheckUpdates
        {
            get { return _checkUpdates; }
            set { _checkUpdates = value; }
        }

        public bool GlobalHotkeyEnabled
        {
            get { return _globalHotkeyEnabled; }
            set { _globalHotkeyEnabled = value; }
        }

        public bool ShowAntigravity3P
        {
            get { return _showAntigravity3P; }
            set { _showAntigravity3P = value; }
        }

        public static string GetAppDataDirectory()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "AIQuotaHUD");
        }

        public static string GetSettingsPath()
        {
            return Path.Combine(GetAppDataDirectory(), "settings.json");
        }

        public static string GetHistoryPath()
        {
            return Path.Combine(GetAppDataDirectory(), "history.json");
        }

        public static string GetUpdateCachePath()
        {
            return Path.Combine(GetAppDataDirectory(), "update_cache.json");
        }

        public static string GetAgyCachePath()
        {
            return Path.Combine(GetAppDataDirectory(), "agy_quota.json");
        }

        public static string GetClaudeCachePath()
        {
            return Path.Combine(GetAppDataDirectory(), "claude_quota.json");
        }

        public static string GetClaudeOAuthCachePath()
        {
            return Path.Combine(GetAppDataDirectory(), "claude_oauth_cache.json");
        }

        public static string GetClaudeBridgeScriptPath()
        {
            return Path.Combine(GetAppDataDirectory(), "statusline-claude.ps1");
        }

        public static AppSettings Load()
        {
            return LoadFrom(GetSettingsPath());
        }

        public static AppSettings LoadFrom(string path)
        {
            AppSettings defaults = new AppSettings();
            try
            {
                if (!File.Exists(path))
                {
                    return defaults;
                }
                string json = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return defaults;
                }
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                AppSettings loaded = serializer.Deserialize<AppSettings>(json);
                return loaded != null ? loaded : defaults;
            }
            catch
            {
                return defaults;
            }
        }

        public void Save()
        {
            SaveTo(GetSettingsPath());
        }

        public void SaveTo(string path)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                string json = serializer.Serialize(this);
                File.WriteAllText(path, json);
            }
            catch
            {
                // Keep UI responsive even if persistence fails
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, StringBuilder packageFullName);

        private static bool? _isMsixCached;

        public static bool IsRunningAsMsix()
        {
            if (_isMsixCached.HasValue)
            {
                return _isMsixCached.Value;
            }
            bool detected = false;
            try
            {
                int length = 0;
                int rc = GetCurrentPackageFullName(ref length, null);
                // 0 = ERROR_SUCCESS, 122 = ERROR_INSUFFICIENT_BUFFER, 15700 = APPMODEL_ERROR_NO_PACKAGE
                detected = (rc == 0 || rc == 122);
            }
            catch
            {
                detected = false;
            }
            _isMsixCached = detected;
            return detected;
        }

        public static void OpenWindowsStartupSettings()
        {
            try
            {
                Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true });
            }
            catch
            {
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteFileW(string lpFileName);

        public static bool UnblockZoneIdentifier(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return false;
            try
            {
                return DeleteFileW(filePath + ":Zone.Identifier");
            }
            catch
            {
                return false;
            }
        }

        public static string ExtractExecutablePath(string commandLine)
        {
            if (string.IsNullOrEmpty(commandLine)) return string.Empty;
            string s = commandLine.Trim();
            if (s.Length == 0) return string.Empty;
            if (s[0] == '"')
            {
                int closeIdx = s.IndexOf('"', 1);
                if (closeIdx > 1)
                {
                    return s.Substring(1, closeIdx - 1);
                }
                return s.Trim('"');
            }
            if (File.Exists(s)) return s;
            int exeIdx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeIdx >= 0)
            {
                return s.Substring(0, exeIdx + 4);
            }
            int spIdx = s.IndexOf(' ');
            return spIdx > 0 ? s.Substring(0, spIdx) : s;
        }

        public static bool IsStartupApprovedBytesEnabled(byte[] data)
        {
            if (data == null || data.Length == 0) return true;
            return (data[0] & 1) == 0;
        }

        public static void EnsureStartupUnblocked()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegistryKey, false))
                {
                    if (key == null) return;
                    object val = key.GetValue(RunValueName);
                    string exePath = ExtractExecutablePath(val != null ? val.ToString() : string.Empty);
                    if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                    {
                        UnblockZoneIdentifier(exePath);
                    }
                }
            }
            catch
            {
            }
        }

        public static bool IsStartupEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegistryKey, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(RunValueName);
                    string exePath = ExtractExecutablePath(val != null ? val.ToString() : string.Empty);
                    if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
                    {
                        return false;
                    }
                }

                using (RegistryKey approvedKey = Registry.CurrentUser.OpenSubKey(StartupApprovedRunKey, false))
                {
                    if (approvedKey != null)
                    {
                        byte[] data = approvedKey.GetValue(RunValueName) as byte[];
                        if (!IsStartupApprovedBytesEnabled(data))
                        {
                            return false;
                        }
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool SetStartupEnabled(bool enable, string executablePath)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunRegistryKey))
                {
                    if (key == null) return false;
                    if (enable)
                    {
                        UnblockZoneIdentifier(executablePath);
                        string quoted = string.Format("\"{0}\"", executablePath);
                        key.SetValue(RunValueName, quoted);
                    }
                    else
                    {
                        if (key.GetValue(RunValueName) != null)
                        {
                            key.DeleteValue(RunValueName, false);
                        }
                    }
                }

                try
                {
                    if (enable)
                    {
                        using (RegistryKey approvedKey = Registry.CurrentUser.CreateSubKey(StartupApprovedRunKey))
                        {
                            if (approvedKey != null)
                            {
                                byte[] enabledBytes = new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
                                approvedKey.SetValue(RunValueName, enabledBytes, RegistryValueKind.Binary);
                            }
                        }
                    }
                    else
                    {
                        using (RegistryKey approvedKey = Registry.CurrentUser.OpenSubKey(StartupApprovedRunKey, true))
                        {
                            if (approvedKey != null && approvedKey.GetValue(RunValueName) != null)
                            {
                                approvedKey.DeleteValue(RunValueName, false);
                            }
                        }
                    }
                }
                catch
                {
                    // Non-fatal if StartupApproved subkey is unavailable
                }
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
