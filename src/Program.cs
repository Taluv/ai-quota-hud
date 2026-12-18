using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.7.2", FrameworkDisplayName = ".NET Framework 4.7.2")]

namespace AIQuotaHUD
{
    public static class Program
    {
        private static void EnableLongPaths()
        {
            try
            {
                Type appCtx = typeof(object).Assembly.GetType("System.AppContext");
                if (appCtx != null)
                {
                    MethodInfo setSwitch = appCtx.GetMethod("SetSwitch", new Type[] { typeof(string), typeof(bool) });
                    if (setSwitch != null)
                    {
                        setSwitch.Invoke(null, new object[] { "Switch.System.IO.BlockLongPaths", false });
                        setSwitch.Invoke(null, new object[] { "Switch.System.IO.UseLegacyPathHandling", false });
                    }
                }
            }
            catch
            {
            }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            EnableLongPaths();
            if (args != null && args.Length >= 1)
            {
                if (string.Equals(args[0], "--self-test", StringComparison.OrdinalIgnoreCase))
                {
                    string reportPath = args.Length >= 2 ? args[1] : "self-test-report.txt";
                    return RunSelfTests(reportPath);
                }
                if (string.Equals(args[0], "--smoke-test", StringComparison.OrdinalIgnoreCase))
                {
                    string reportPath = args.Length >= 2 ? args[1] : "smoke-test-report.txt";
                    return RunSmokeTest(reportPath);
                }
                if (string.Equals(args[0], "--capture-demo", StringComparison.OrdinalIgnoreCase))
                {
                    string outputDir = args.Length >= 2 ? args[1] : "assets";
                    return RunCaptureDemo(outputDir);
                }
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, @"Local\AIQuotaHUD_SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    return 0;
                }

                HudApplication app = new HudApplication();
                app.RunApp();
                return 0;
            }
        }

        private static int RunSelfTests(string reportPath)
        {
            List<string> lines = new List<string>();
            int passed = 0;
            int failed = 0;

            // 1. Antigravity Shape A
            try
            {
                string jsonA = @"{
                    ""account"": ""dev@example.com"",
                    ""plan"": ""AI Ultra"",
                    ""command"": {
                        ""status"": ""success"",
                        ""data"": {
                            ""groups"": [
                                {
                                    ""id"": ""gemini-models"",
                                    ""buckets"": [
                                        { ""id"": ""gemini-5h"", ""window"": ""5 hours"", ""remaining_fraction"": 0.85, ""reset_time"": ""2099-06-15T13:59:03Z"" },
                                        { ""id"": ""gemini-weekly"", ""window"": ""7 days"", ""remaining_fraction"": 0.38699, ""reset_time"": ""2099-06-20T13:59:03Z"" }
                                    ]
                                }
                            ]
                        }
                    }
                }";
                ProviderSnapshot snapA = AntigravityParser.Parse(jsonA, "agy");
                bool ok = snapA.Status == ProviderStatus.Ok &&
                          snapA.Buckets.Count == 2 &&
                          snapA.Buckets[0].Percent == 85 &&
                          snapA.Buckets[1].Percent == 39;
                if (ok) { passed++; lines.Add("PASS: Antigravity Shape A"); }
                else { failed++; lines.Add("FAIL: Antigravity Shape A"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: Antigravity Shape A: " + ex.Message); }

            // 2. Antigravity Shape B (statusLine quota map)
            try
            {
                string jsonB = @"{ ""quota"": { ""gemini-weekly"": { ""remaining_fraction"": 0.9378, ""reset_in_seconds"": 560580 } } }";
                ProviderSnapshot snapB = AntigravityParser.Parse(jsonB, "statusline");
                bool ok = snapB.Status == ProviderStatus.Ok && snapB.Buckets.Count == 1 && snapB.Buckets[0].Percent == 94;
                if (ok) { passed++; lines.Add("PASS: Antigravity Shape B"); }
                else { failed++; lines.Add("FAIL: Antigravity Shape B"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: Antigravity Shape B: " + ex.Message); }

            // 3. Antigravity Shape C (response JSON string) + plain-text fallback
            try
            {
                string inner = "{\\\"quota\\\":{\\\"gemini-5h\\\":{\\\"remaining_fraction\\\":0.71,\\\"reset_in_seconds\\\":7200}}}";
                string jsonC = "{\"status\":\"SUCCESS\",\"response\":\"" + inner + "\"}";
                ProviderSnapshot snapC = AntigravityParser.Parse(jsonC, "agy");

                string jsonText = @"{""status"":""SUCCESS"",""response"":""Gemini 5h: 77%\nClaude / GPT: 51%""}";
                ProviderSnapshot snapT = AntigravityParser.Parse(jsonText, "agy");

                bool ok = snapC.Status == ProviderStatus.Ok && snapC.Buckets[0].Percent == 71 &&
                          snapT.Status == ProviderStatus.Ok && snapT.Buckets.Count == 2 && snapT.Buckets[0].Percent == 77;
                if (ok) { passed++; lines.Add("PASS: Antigravity Shape C & PlainText"); }
                else { failed++; lines.Add("FAIL: Antigravity Shape C & PlainText"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: Antigravity Shape C: " + ex.Message); }

            // 4. Claude statusLine JSON (five_hour + seven_day + spend_limit)
            try
            {
                string claudeJson = @"{
                    ""model"": { ""display_name"": ""Claude Opus"" },
                    ""rate_limits"": {
                        ""five_hour"": { ""used_percentage"": 42.0, ""resets_at"": 4099680000 },
                        ""seven_day"": { ""used_percentage"": 67.0, ""resets_at"": 4099766400 },
                        ""spend_limit"": { ""used_percentage"": 10.0, ""resets_at"": 4099852800, ""used_usd"": 5.0, ""limit_usd"": 50.0 }
                    }
                }";
                ProviderSnapshot cld = ClaudeParser.ParseStatusLineJson(claudeJson, DateTime.UtcNow);
                bool ok = cld.Status == ProviderStatus.Ok &&
                          cld.Plan == "Claude Opus" &&
                          cld.Buckets.Count == 3 &&
                          cld.Buckets[0].Percent == 58 &&
                          cld.Buckets[1].Percent == 33 &&
                          cld.Buckets[2].Percent == 90 &&
                          cld.Buckets[2].ExtraNote == "$5.00 / $50.00";
                if (ok) { passed++; lines.Add("PASS: Claude statusLine rate_limits"); }
                else { failed++; lines.Add("FAIL: Claude statusLine rate_limits"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: Claude statusLine: " + ex.Message); }

            // 5. Claude null rate_limits -> WaitingForData
            try
            {
                string claudeEmpty = @"{ ""model"": { ""display_name"": ""Claude Sonnet"" }, ""rate_limits"": null }";
                ProviderSnapshot cldWait = ClaudeParser.ParseStatusLineJson(claudeEmpty, DateTime.UtcNow);
                bool ok = cldWait.Status == ProviderStatus.WaitingForData && cldWait.Buckets.Count == 0;
                if (ok) { passed++; lines.Add("PASS: Claude null rate_limits -> WaitingForData"); }
                else { failed++; lines.Add("FAIL: Claude null rate_limits"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: Claude null rate_limits: " + ex.Message); }

            // 6. Codex reverse JSONL scan (skip trailing null rate_limits, extract primary + secondary)
            try
            {
                string[] codexLines = new string[]
                {
                    @"{""type"":""event_msg"",""payload"":{""type"":""token_count"",""rate_limits"":{""limit_id"":""codex"",""primary"":{""used_percent"":26.0,""window_minutes"":300,""resets_at"":4099680000},""secondary"":{""used_percent"":12.0,""window_minutes"":10080,""resets_at"":4099852800}}}}",
                    @"{""type"":""event_msg"",""payload"":{""type"":""token_count"",""rate_limits"":null}}"
                };
                ProviderSnapshot cdx = CodexParser.ParseSessionJsonlLines(codexLines, DateTime.UtcNow);
                bool ok = cdx.Status == ProviderStatus.Ok &&
                          cdx.Plan == "codex" &&
                          cdx.Buckets.Count == 2 &&
                          cdx.Buckets[0].DisplayName == "Codex 5h" &&
                          cdx.Buckets[0].Percent == 74 &&
                          cdx.Buckets[1].DisplayName == "Codex Weekly" &&
                          cdx.Buckets[1].Percent == 88;
                if (ok) { passed++; lines.Add("PASS: Codex reverse JSONL scan"); }
                else { failed++; lines.Add("FAIL: Codex reverse JSONL scan"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: Codex reverse JSONL: " + ex.Message); }

            // 7. AppSettings round-trip
            try
            {
                string tempFile = Path.Combine(Path.GetTempPath(), "ai_hud_test_" + Guid.NewGuid().ToString("N") + ".json");
                AppSettings s1 = new AppSettings();
                s1.Corner = "BottomLeft";
                s1.CompactMode = true;
                s1.ActiveTab = "Claude";
                s1.EnableCodex = false;
                s1.RefreshIntervalSeconds = 120;
                s1.Opacity = 0.80;
                s1.DemoMode = true;
                s1.Language = "vi";
                s1.SaveTo(tempFile);

                AppSettings s2 = AppSettings.LoadFrom(tempFile);
                try { File.Delete(tempFile); } catch { }

                bool ok = s2.Corner == "BottomLeft" &&
                          s2.CompactMode &&
                          s2.ActiveTab == "Claude" &&
                          !s2.EnableCodex &&
                          s2.RefreshIntervalSeconds == 120 &&
                          Math.Abs(s2.Opacity - 0.80) < 0.01 &&
                          s2.DemoMode &&
                          s2.Language == "vi";
                if (ok) { passed++; lines.Add("PASS: AppSettings round-trip"); }
                else { failed++; lines.Add("FAIL: AppSettings round-trip"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: AppSettings round-trip: " + ex.Message); }

            // 8. I18n localization & fallback
            try
            {
                I18n.SetLanguage("en");
                bool okEn = I18n.CurrentLanguage == "en" && I18n.T("exit_demo") == "Exit Demo";
                I18n.SetLanguage("vi");
                bool okVi = I18n.CurrentLanguage == "vi" && I18n.T("exit_demo") == "Thoát Demo";
                I18n.SetLanguage("ja");
                bool okJa = I18n.CurrentLanguage == "ja" && I18n.T("exit_demo") == "デモ終了";
                I18n.SetLanguage("xx");
                bool okFallback = I18n.CurrentLanguage == "en" && I18n.T("exit_demo") == "Exit Demo";
                I18n.SetLanguage("en");

                if (okEn && okVi && okJa && okFallback) { passed++; lines.Add("PASS: I18n localization & fallback"); }
                else { failed++; lines.Add("FAIL: I18n localization & fallback"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: I18n localization: " + ex.Message); }

            // 9. HistoryStore burn-rate ETA & weekly summary
            try
            {
                string histPath = Path.Combine(Path.GetTempPath(), "ai_hud_hist_" + Guid.NewGuid().ToString("N") + ".json");
                HistoryStore hs = new HistoryStore(histPath);
                DateTime baseUtc = DateTime.UtcNow.AddMinutes(-30);
                string key = HistoryStore.MakeBucketKey(ProviderId.Antigravity, "gemini-5h");
                hs.RecordSample(key, 80, baseUtc);
                hs.RecordSample(key, 50, baseUtc.AddMinutes(30));
                TimeSpan? eta = hs.EstimateTimeToEmpty(key, baseUtc.AddMinutes(30));
                WeeklySummary summary = hs.GetWeeklySummary(baseUtc.AddMinutes(30));
                List<int> spark = hs.GetSparklinePoints(key, 10);
                try { File.Delete(histPath); } catch { }

                int consumed = 0;
                summary.ConsumedByProvider.TryGetValue("Antigravity", out consumed);
                bool ok = eta.HasValue && Math.Abs(eta.Value.TotalMinutes - 50.0) < 2.0 && consumed == 30 && spark.Count == 2;
                if (ok) { passed++; lines.Add("PASS: HistoryStore burn-rate ETA & summary"); }
                else { failed++; lines.Add("FAIL: HistoryStore burn-rate ETA & summary"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: HistoryStore: " + ex.Message); }

            // 10. AlertEngine 2-way alerts (low + hysteresis + reset)
            try
            {
                I18n.SetLanguage("en");
                AlertEngine engine = new AlertEngine();
                AppSettings s = new AppSettings { EnableAlerts = true, AlertThresholdPercent = 20 };

                MultiQuotaSnapshot snap1 = new MultiQuotaSnapshot();
                ProviderSnapshot agy1 = ProviderSnapshot.CreateDefault(ProviderId.Antigravity);
                agy1.Buckets.Add(new QuotaBucket { Id = "gemini-5h", DisplayName = "Gemini 5h", RemainingFraction = 0.14 });
                ProviderSnapshot cdx1 = ProviderSnapshot.CreateDefault(ProviderId.Codex);
                cdx1.Buckets.Add(new QuotaBucket { Id = "primary", DisplayName = "Codex 5h", RemainingFraction = 0.90 });
                snap1.Providers.Add(agy1);
                snap1.Providers.Add(cdx1);

                List<AlertNotification> a1 = engine.Evaluate(snap1, s);
                // Re-eval at 12% must stay suppressed by hysteresis
                agy1.Buckets[0].RemainingFraction = 0.12;
                List<AlertNotification> a2 = engine.Evaluate(snap1, s);
                // Jump to 100% triggers reset recovery alert
                agy1.Buckets[0].RemainingFraction = 1.00;
                List<AlertNotification> a3 = engine.Evaluate(snap1, s);

                bool ok = a1.Count == 1 && !a1[0].IsReset && a1[0].Body.IndexOf("Codex") >= 0 &&
                          a2.Count == 0 &&
                          a3.Count == 1 && a3[0].IsReset;
                if (ok) { passed++; lines.Add("PASS: AlertEngine 2-way low & reset"); }
                else { failed++; lines.Add("FAIL: AlertEngine 2-way low & reset"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: AlertEngine: " + ex.Message); }

            // 11. QrCode encoder finder & matrix sanity
            try
            {
                bool[,] m = QrCode.Encode("http://192.168.1.42:7890/");
                int sz = m.GetLength(0);
                bool ok = sz >= 25 && m[0, 0] && m[3, 3] && m[6, 6] && !m[1, 1] && m[sz - 8, 8];
                if (ok) { passed++; lines.Add("PASS: QrCode encoder"); }
                else { failed++; lines.Add("FAIL: QrCode encoder"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: QrCode encoder: " + ex.Message); }

            // 12. CompanionServer JSON serialization
            try
            {
                CompanionServer srv = new CompanionServer();
                srv.UpdateData(MultiQuotaSnapshot.CreateDemo(), null);
                string json = srv.BuildQuotaJson();
                bool ok = !string.IsNullOrEmpty(json) && json.IndexOf("Antigravity") >= 0 && json.IndexOf(AppSettings.AppVersion) >= 0;
                if (ok) { passed++; lines.Add("PASS: CompanionServer payload JSON"); }
                else { failed++; lines.Add("FAIL: CompanionServer payload JSON"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: CompanionServer payload JSON: " + ex.Message); }

            // 13. UpdateChecker version comparison
            try
            {
                bool ok = UpdateChecker.CompareVersions("1.2.0", "v1.3.0") > 0 &&
                          UpdateChecker.CompareVersions("1.2.0", "v1.2.0") == 0 &&
                          UpdateChecker.CompareVersions("1.2.0", "1.1.9") < 0;
                if (ok) { passed++; lines.Add("PASS: UpdateChecker semver comparison"); }
                else { failed++; lines.Add("FAIL: UpdateChecker semver comparison"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: UpdateChecker: " + ex.Message); }

            // 14. AppSettings v1.2 fields round-trip
            try
            {
                string tempFile = Path.Combine(Path.GetTempPath(), "ai_hud_v12_" + Guid.NewGuid().ToString("N") + ".json");
                AppSettings s1 = new AppSettings();
                s1.EnableAlerts = false;
                s1.AlertThresholdPercent = 15;
                s1.ClickThroughMode = true;
                s1.ShowSparklines = false;
                s1.EnableMobileServer = true;
                s1.MobileServerPort = 8088;
                s1.CheckUpdates = false;
                s1.SaveTo(tempFile);

                AppSettings s2 = AppSettings.LoadFrom(tempFile);
                try { File.Delete(tempFile); } catch { }

                bool ok = !s2.EnableAlerts &&
                          s2.AlertThresholdPercent == 15 &&
                          s2.ClickThroughMode &&
                          !s2.ShowSparklines &&
                          s2.EnableMobileServer &&
                          s2.MobileServerPort == 8088 &&
                          !s2.CheckUpdates;
                if (ok) { passed++; lines.Add("PASS: AppSettings v1.2 fields round-trip"); }
                else { failed++; lines.Add("FAIL: AppSettings v1.2 fields round-trip"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: AppSettings v1.2 fields: " + ex.Message); }

            // 15. ProviderSnapshot.GetCompactBuckets returns [weekly, 5h] in order
            try
            {
                ProviderSnapshot agyFiveFirst = ProviderSnapshot.CreateDefault(ProviderId.Antigravity);
                agyFiveFirst.Buckets.Add(new QuotaBucket { Id = "gemini-5h", Window = "5h", RemainingFraction = 0.50 });
                agyFiveFirst.Buckets.Add(new QuotaBucket { Id = "gemini-weekly", Window = "7d", RemainingFraction = 0.30 });
                List<QuotaBucket> agyCompact = agyFiveFirst.GetCompactBuckets();

                ProviderSnapshot cld = ProviderSnapshot.CreateDefault(ProviderId.Claude);
                cld.Buckets.Add(new QuotaBucket { Id = "spend_limit", RemainingFraction = 0.90 });
                cld.Buckets.Add(new QuotaBucket { Id = "five_hour", Window = "5h", RemainingFraction = 0.58 });
                cld.Buckets.Add(new QuotaBucket { Id = "seven_day", Window = "7d", RemainingFraction = 0.71 });
                List<QuotaBucket> cldCompact = cld.GetCompactBuckets();

                bool ok = agyCompact.Count == 2 && agyCompact[0].Percent == 30 && agyCompact[1].Percent == 50 &&
                          cldCompact.Count == 2 && cldCompact[0].Percent == 71 && cldCompact[1].Percent == 58;
                if (ok) { passed++; lines.Add("PASS: GetCompactBuckets [weekly, 5h] order"); }
                else { failed++; lines.Add("FAIL: GetCompactBuckets [weekly, 5h] order"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: GetCompactBuckets: " + ex.Message); }

            // 16. Antigravity 3P friendly labels & compact bucket preference
            try
            {
                I18n.SetLanguage("en");
                ProviderSnapshot parsed3p = AntigravityParser.Parse(
                    @"{""quota"":{""3p-weekly"":{""remaining_fraction"":0.40,""window"":""7d""},""3p-5h"":{""remaining_fraction"":0.25,""window"":""5h""},""gemini-weekly"":{""remaining_fraction"":0.70,""window"":""7d""},""gemini-5h"":{""remaining_fraction"":0.85,""window"":""5h""}}}",
                    "agy");
                string enW = I18n.LocalizeBucketLabel(parsed3p.Buckets[0]);
                string en5 = I18n.LocalizeBucketLabel(parsed3p.Buckets[1]);
                I18n.SetLanguage("vi");
                string viW = I18n.LocalizeBucketLabel(parsed3p.Buckets[0]);
                I18n.SetLanguage("en");

                List<QuotaBucket> compact = parsed3p.GetCompactBuckets();
                bool ok = enW == "Claude/GPT Weekly" &&
                          en5 == "Claude/GPT 5h" &&
                          viW == "Claude/GPT Tuần" &&
                          compact.Count == 2 &&
                          compact[0].Id == "gemini-weekly" &&
                          compact[1].Id == "gemini-5h";
                if (ok) { passed++; lines.Add("PASS: Antigravity 3P labels & compact preference"); }
                else { failed++; lines.Add("FAIL: Antigravity 3P labels & compact preference"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: Antigravity 3P labels: " + ex.Message); }

            // 17. MSIX package detection is safe in standalone mode
            try
            {
                bool isMsix = AppSettings.IsRunningAsMsix();
                if (!isMsix) { passed++; lines.Add("PASS: MSIX package detection (standalone)"); }
                else { failed++; lines.Add("FAIL: MSIX package detection (expected false in standalone)"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: MSIX package detection: " + ex.Message); }

            // 18. Startup command path extraction, StartupApproved parsing & MOTW unblock safety
            try
            {
                string extracted = AppSettings.ExtractExecutablePath("\"C:\\Users\\dev\\Downloads\\AIQuotaHUD.exe\" --minimized");
                bool okBytes = AppSettings.IsStartupApprovedBytesEnabled(new byte[] { 2, 0, 0, 0 }) &&
                               !AppSettings.IsStartupApprovedBytesEnabled(new byte[] { 3, 0, 0, 0 });
                bool missingUnblock = AppSettings.UnblockZoneIdentifier(Path.Combine(Path.GetTempPath(), "nonexistent_" + Guid.NewGuid().ToString("N") + ".exe"));
                if (extracted == "C:\\Users\\dev\\Downloads\\AIQuotaHUD.exe" && okBytes && !missingUnblock)
                {
                    passed++;
                    lines.Add("PASS: Startup path parser, StartupApproved & UnblockZoneIdentifier");
                }
                else
                {
                    failed++;
                    lines.Add("FAIL: Startup helpers verification");
                }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: Startup helpers: " + ex.Message); }

            // 19. Codex live wham/usage API parser + expired window reset to 100%
            try
            {
                string whamJson = @"{
                    ""plan_type"": ""team"",
                    ""rate_limit"": {
                        ""primary_window"": { ""used_percent"": 10, ""limit_window_seconds"": 18000, ""reset_after_seconds"": 7800, ""reset_at"": 4099680000 },
                        ""secondary_window"": { ""used_percent"": 16, ""limit_window_seconds"": 604800, ""reset_after_seconds"": 510000, ""reset_at"": 4099766400 }
                    }
                }";
                ProviderSnapshot whamSnap = CodexParser.ParseWhamUsageJson(whamJson, DateTime.UtcNow);
                string[] expiredLines = new string[]
                {
                    @"{""type"":""event_msg"",""payload"":{""type"":""token_count"",""rate_limits"":{""limit_id"":""codex"",""primary"":{""used_percent"":66.0,""window_minutes"":300,""resets_at"":1000000000},""secondary"":{""used_percent"":12.0,""window_minutes"":10080,""resets_at"":4099852800}}}}"
                };
                ProviderSnapshot expiredSnap = CodexParser.ParseSessionJsonlLines(expiredLines, DateTime.UtcNow);
                bool ok = whamSnap.Status == ProviderStatus.Ok &&
                          whamSnap.Plan == "team" &&
                          whamSnap.Buckets.Count == 2 &&
                          whamSnap.Buckets[0].Percent == 90 &&
                          whamSnap.Buckets[1].Percent == 84 &&
                          expiredSnap.Status == ProviderStatus.Ok &&
                          expiredSnap.Buckets[0].Percent == 100 &&
                          expiredSnap.Buckets[1].Percent == 88;
                if (ok) { passed++; lines.Add("PASS: Codex wham usage & expired window auto-reset"); }
                else { failed++; lines.Add("FAIL: Codex wham usage & expired window auto-reset"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: Codex wham/expired: " + ex.Message); }

            // 20. Claude OAuth /api/oauth/usage JSON parser
            try
            {
                string oauthJson = @"{
                    ""five_hour"": { ""utilization"": 33.0, ""resets_at"": ""2099-04-11T07:00:00Z"" },
                    ""seven_day"": { ""utilization"": 13.0, ""resets_at"": ""2099-04-17T00:59:59Z"" },
                    ""extra_usage"": { ""is_enabled"": false, ""utilization"": null }
                }";
                ProviderSnapshot cldOauth = ClaudeParser.ParseOAuthUsageJson(oauthJson, DateTime.UtcNow, "max");
                bool ok = cldOauth.Status == ProviderStatus.Ok &&
                          cldOauth.Plan == "max" &&
                          cldOauth.Source == "oauth" &&
                          cldOauth.Buckets.Count == 2 &&
                          cldOauth.Buckets[0].Percent == 67 &&
                          cldOauth.Buckets[1].Percent == 87;
                if (ok) { passed++; lines.Add("PASS: Claude OAuth usage parser"); }
                else { failed++; lines.Add("FAIL: Claude OAuth usage parser"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: Claude OAuth usage parser: " + ex.Message); }

            // 21. Claude zero-login local JSONL session tracker
            try
            {
                DateTime nowUtc = DateTime.UtcNow;
                string ts1 = nowUtc.AddHours(-1).ToString("yyyy-MM-ddTHH:mm:ssZ");
                string ts2 = nowUtc.AddMinutes(-15).ToString("yyyy-MM-ddTHH:mm:ssZ");
                string sampleJsonl =
                    "{\"type\":\"user\",\"timestamp\":\"" + ts1 + "\"}\n" +
                    "{\"type\":\"assistant\",\"timestamp\":\"" + ts1 + "\",\"message\":{\"id\":\"m1\",\"model\":\"claude-opus-4\",\"usage\":{\"input_tokens\":100,\"output_tokens\":20000,\"cache_creation_input_tokens\":5000,\"cache_read_input_tokens\":100000}}}\n" +
                    "{\"type\":\"assistant\",\"timestamp\":\"" + ts1 + "\",\"message\":{\"id\":\"m1\",\"model\":\"claude-opus-4\",\"usage\":{\"input_tokens\":100,\"output_tokens\":20000,\"cache_creation_input_tokens\":5000,\"cache_read_input_tokens\":100000}}}\n" +
                    "{\"type\":\"assistant\",\"timestamp\":\"" + ts2 + "\",\"message\":{\"id\":\"m2\",\"model\":\"claude-opus-4\",\"usage\":{\"input_tokens\":50,\"output_tokens\":25000,\"cache_creation_input_tokens\":0,\"cache_read_input_tokens\":200000}}}\n";

                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                List<ClaudeParser.ClaudeTurnRecord> turns = new List<ClaudeParser.ClaudeTurnRecord>();
                using (StringReader sr = new StringReader(sampleJsonl))
                {
                    ClaudeParser.CollectTurnsFromJsonlStream(sr, nowUtc.AddDays(-7), seen, turns);
                }

                ProviderSnapshot localCld = ClaudeParser.BuildLocalSessionSnapshot(turns, nowUtc, "claude_pro");
                bool ok = turns.Count == 2 &&
                          localCld.Status == ProviderStatus.Ok &&
                          localCld.Source == "local-est" &&
                          localCld.Plan == "Pro (Local)" &&
                          localCld.Buckets.Count == 2 &&
                          localCld.Buckets[0].Percent > 0 && localCld.Buckets[0].Percent < 100 &&
                          localCld.Buckets[0].ExtraNote.IndexOf("(est.)") >= 0 &&
                          localCld.Buckets[0].ResetTimeUtc.HasValue;
                if (ok) { passed++; lines.Add("PASS: Claude zero-login local JSONL tracker"); }
                else { failed++; lines.Add("FAIL: Claude zero-login local JSONL tracker"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: Claude zero-login local JSONL: " + ex.Message); }

            // 22. Claude long-path (>260 chars) JSONL enumeration
            try
            {
                string tempRoot = Path.Combine(Path.GetTempPath(), "aiqh_lp_" + Guid.NewGuid().ToString("N"));
                string extRoot = ClaudeProvider.ToExtendedPath(tempRoot);
                try
                {
                    string seg1 = new string('a', 95);
                    string seg2 = new string('b', 95);
                    string seg3 = new string('c', 60);
                    string deepDir = Path.Combine(Path.Combine(Path.Combine(extRoot, seg1), seg2), seg3);
                    Directory.CreateDirectory(deepDir);
                    string deepFile = Path.Combine(deepDir, "agent-longpath-test.jsonl");
                    File.WriteAllText(deepFile, "{\"type\":\"assistant\"}\n", Encoding.UTF8);

                    List<string> found = ClaudeProvider.EnumerateJsonlFilesSafe(tempRoot);
                    bool hasDeep = found.Count == 1 && deepFile.Length > 270;
                    DateTime dt = hasDeep ? File.GetLastWriteTimeUtc(found[0]) : DateTime.MinValue;
                    string readBack = string.Empty;
                    if (hasDeep)
                    {
                        using (FileStream fs = new FileStream(found[0], FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (StreamReader sr = new StreamReader(fs, Encoding.UTF8, true))
                        {
                            readBack = sr.ReadToEnd();
                        }
                    }

                    bool ok = hasDeep && dt.Year > 2000 && readBack.IndexOf("assistant") >= 0;
                    if (ok) { passed++; lines.Add("PASS: Claude long-path >260-char JSONL enumeration"); }
                    else { failed++; lines.Add("FAIL: Claude long-path >260-char JSONL enumeration"); }
                }
                finally
                {
                    try { if (Directory.Exists(extRoot)) Directory.Delete(extRoot, true); }
                    catch { }
                }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: Claude long-path >260-char: " + ex.Message); }

            lines.Add(string.Format("SUMMARY: passed={0}, failed={1}", passed, failed));
            WriteReportSafe(reportPath, lines);
            return failed == 0 ? 0 : 1;
        }

        private static int RunSmokeTest(string reportPath)
        {
            List<string> lines = new List<string>();
            int exitCode = 1;
            try
            {
                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

                AppSettings settings = new AppSettings();
                settings.DemoMode = true;
                settings.Corner = "TopRight";
                settings.CompactMode = false;
                settings.ActiveTab = "All";

                HudWindow hud = new HudWindow(settings);
                hud.UpdateSnapshot(MultiQuotaSnapshot.CreateDemo());

                DispatcherTimer safetyTimer = new DispatcherTimer();
                safetyTimer.Interval = TimeSpan.FromMilliseconds(2500);
                safetyTimer.Tick += delegate
                {
                    safetyTimer.Stop();
                    app.Shutdown();
                };
                safetyTimer.Start();

                hud.Loaded += delegate
                {
                    try
                    {
                        hud.UpdateLayout();
                        double expandedW = hud.ActualWidth;
                        double expandedH = hud.ActualHeight;
                        bool demoBtnWasVisible = hud.IsDemoExitButtonVisible;

                        hud.SnapToCorner("TopRight", false);
                        double rightLeft = hud.Left;

                        hud.SnapToCorner("TopLeft", false);
                        double leftLeft = hud.Left;

                        hud.SelectTab("Claude");
                        hud.UpdateLayout();
                        double claudeH = hud.ActualHeight;

                        hud.SelectTab("Codex");
                        hud.UpdateLayout();
                        double codexH = hud.ActualHeight;

                        hud.SelectTab("All");
                        hud.ExitDemoMode();
                        hud.UpdateLayout();
                        bool demoBtnAfterExit = hud.IsDemoExitButtonVisible;

                        hud.SetCompactMode(true);
                        hud.UpdateLayout();
                        double compactW = hud.ActualWidth;
                        double compactH = hud.ActualHeight;

                        hud.SetCompactMode(false);
                        hud.ToggleStatsView();
                        bool statsOpened = hud.IsStatsViewOpen;
                        hud.ToggleStatsView();

                        hud.SetClickThrough(true);
                        bool ghostOn = settings.ClickThroughMode;
                        hud.SetClickThrough(false);
                        bool ghostOff = !settings.ClickThroughMode;

                        bool sizeOk = expandedW > 0 && expandedH > 0 && claudeH > 0 && codexH > 0 && compactW > 0 && compactH > 0;
                        bool snapOk = leftLeft < rightLeft;
                        bool demoToggleOk = demoBtnWasVisible && !demoBtnAfterExit;
                        bool compactOk = compactH < expandedH;
                        bool extrasOk = statsOpened && !hud.IsStatsViewOpen && ghostOn && ghostOff;

                        lines.Add(string.Format("Expanded(All): {0:F1}x{1:F1}, ClaudeH={2:F1}, CodexH={3:F1}", expandedW, expandedH, claudeH, codexH));
                        lines.Add(string.Format("Compact: {0:F1}x{1:F1}", compactW, compactH));
                        lines.Add(string.Format("TopRight.Left={0:F1}, TopLeft.Left={1:F1}", rightLeft, leftLeft));
                        lines.Add(string.Format("DemoExitVisible: before={0}, after={1}", demoBtnWasVisible, demoBtnAfterExit));
                        lines.Add(sizeOk && snapOk && demoToggleOk && compactOk && extrasOk ? "PASS: WPF multi-provider smoke test" : "FAIL: WPF smoke test assertions");

                        exitCode = (sizeOk && snapOk && demoToggleOk && compactOk && extrasOk) ? 0 : 1;
                    }
                    catch (Exception ex)
                    {
                        lines.Add("FAIL: Smoke test exception: " + ex.Message);
                        exitCode = 1;
                    }
                    finally
                    {
                        hud.Close();
                        app.Shutdown();
                    }
                };

                hud.Show();
                app.Run();
            }
            catch (Exception ex)
            {
                lines.Add("FAIL: WPF startup exception: " + ex.Message);
                exitCode = 1;
            }

            WriteReportSafe(reportPath, lines);
            return exitCode;
        }

        private static int RunCaptureDemo(string outputDir)
        {
            int exitCode = 1;
            try
            {
                I18n.SetLanguage("en");
                if (!Directory.Exists(outputDir))
                {
                    Directory.CreateDirectory(outputDir);
                }
                string previewPath = Path.Combine(outputDir, "preview.png");
                string tabsPath = Path.Combine(outputDir, "demo-tabs.png");
                string statesPath = Path.Combine(outputDir, "demo-states.png");
                string desktopPath = Path.Combine(outputDir, "demo-desktop.png");
                string mobileQrPath = Path.Combine(outputDir, "demo-mobile-qr.png");
                string alertsStatsPath = Path.Combine(outputDir, "demo-alerts-stats.png");

                string tempHistPath = Path.Combine(Path.GetTempPath(), "ai_hud_demo_hist_" + Guid.NewGuid().ToString("N") + ".json");
                HistoryStore demoHistory = new HistoryStore(tempHistPath);
                DateTime histBase = DateTime.UtcNow.AddHours(-3);
                demoHistory.RecordSample(HistoryStore.MakeBucketKey(ProviderId.Antigravity, "gemini-5h"), 96, histBase);
                demoHistory.RecordSample(HistoryStore.MakeBucketKey(ProviderId.Antigravity, "gemini-5h"), 84, histBase.AddHours(2));
                demoHistory.RecordSample(HistoryStore.MakeBucketKey(ProviderId.Claude, "five_hour"), 82, histBase);
                demoHistory.RecordSample(HistoryStore.MakeBucketKey(ProviderId.Claude, "five_hour"), 58, histBase.AddHours(2));
                demoHistory.RecordSample(HistoryStore.MakeBucketKey(ProviderId.Codex, "primary"), 90, histBase);
                demoHistory.RecordSample(HistoryStore.MakeBucketKey(ProviderId.Codex, "primary"), 74, histBase.AddHours(2));

                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

                AppSettings settings = new AppSettings();
                settings.DemoMode = true;
                settings.Corner = "TopLeft";
                settings.CompactMode = false;
                settings.ActiveTab = "All";
                settings.ShowSparklines = true;
                settings.Opacity = 1.0;

                HudWindow hud = new HudWindow(settings);
                hud.AttachServices(demoHistory, null);
                hud.UpdateSnapshot(MultiQuotaSnapshot.CreateDemo());

                DispatcherTimer safetyTimer = new DispatcherTimer();
                safetyTimer.Interval = TimeSpan.FromMilliseconds(10000);
                safetyTimer.Tick += delegate
                {
                    safetyTimer.Stop();
                    try { hud.Close(); } catch { }
                    app.Shutdown();
                };
                safetyTimer.Start();

                Drawing.Bitmap expandedDemoBmp = null;
                Drawing.Bitmap compactDemoBmp = null;
                Drawing.Bitmap agyTabBmp = null;
                Drawing.Bitmap claudeTabBmp = null;
                Drawing.Bitmap codexTabBmp = null;
                Drawing.Bitmap alertsBmp = null;
                Drawing.Bitmap setupBmp = null;
                Drawing.Bitmap compactLiveBmp = null;
                Drawing.Bitmap statsBmp = null;

                hud.Loaded += delegate
                {
                    int step = 0;
                    DispatcherTimer stepTimer = new DispatcherTimer();
                    stepTimer.Interval = TimeSpan.FromMilliseconds(160);
                    stepTimer.Tick += delegate
                    {
                        try
                        {
                            hud.UpdateLayout();
                            UIElement elem = hud.Content as UIElement;

                            if (step == 0)
                            {
                                expandedDemoBmp = CaptureElementToBitmap(elem);
                                hud.SetCompactMode(true);
                                step = 1;
                            }
                            else if (step == 1)
                            {
                                compactDemoBmp = CaptureElementToBitmap(elem);
                                hud.SetCompactMode(false);
                                hud.SelectTab("Antigravity");
                                step = 2;
                            }
                            else if (step == 2)
                            {
                                agyTabBmp = CaptureElementToBitmap(elem);
                                hud.SelectTab("Claude");
                                step = 3;
                            }
                            else if (step == 3)
                            {
                                claudeTabBmp = CaptureElementToBitmap(elem);
                                hud.SelectTab("Codex");
                                step = 4;
                            }
                            else if (step == 4)
                            {
                                codexTabBmp = CaptureElementToBitmap(elem);
                                settings.DemoMode = false;
                                hud.SelectTab("All");
                                hud.ApplySettingsToVisuals();
                                hud.UpdateSnapshot(CreateAlertSampleSnapshot());
                                step = 5;
                            }
                            else if (step == 5)
                            {
                                alertsBmp = CaptureElementToBitmap(elem);
                                hud.UpdateSnapshot(CreateSetupSampleSnapshot());
                                step = 6;
                            }
                            else if (step == 6)
                            {
                                setupBmp = CaptureElementToBitmap(elem);
                                hud.ToggleStatsView();
                                step = 7;
                            }
                            else if (step == 7)
                            {
                                statsBmp = CaptureElementToBitmap(elem);
                                hud.ToggleStatsView();
                                hud.SetCompactMode(true);
                                hud.UpdateSnapshot(CreateLiveSampleSnapshot());
                                step = 8;
                            }
                            else
                            {
                                stepTimer.Stop();
                                compactLiveBmp = CaptureElementToBitmap(elem);

                                ComposeShowcaseBanner(expandedDemoBmp, compactDemoBmp, previewPath);
                                ComposeTabsBanner(agyTabBmp, claudeTabBmp, codexTabBmp, tabsPath);
                                ComposeStatesBanner(alertsBmp, setupBmp, statesPath);
                                ComposeDesktopMockup(compactLiveBmp, desktopPath);
                                ComposeMobileQrBanner(mobileQrPath);
                                ComposeAlertsStatsBanner(statsBmp, alertsStatsPath);

                                bool allOk = File.Exists(previewPath) &&
                                             File.Exists(tabsPath) &&
                                             File.Exists(statesPath) &&
                                             File.Exists(desktopPath) &&
                                             File.Exists(mobileQrPath) &&
                                             File.Exists(alertsStatsPath);
                                exitCode = allOk ? 0 : 1;

                                DisposeBitmaps(
                                    expandedDemoBmp, compactDemoBmp, agyTabBmp, claudeTabBmp,
                                    codexTabBmp, alertsBmp, setupBmp, compactLiveBmp, statsBmp);
                                try { File.Delete(tempHistPath); } catch { }
                                safetyTimer.Stop();
                                hud.Close();
                                app.Shutdown();
                            }
                        }
                        catch
                        {
                            stepTimer.Stop();
                            DisposeBitmaps(
                                expandedDemoBmp, compactDemoBmp, agyTabBmp, claudeTabBmp,
                                codexTabBmp, alertsBmp, setupBmp, compactLiveBmp, statsBmp);
                            try { File.Delete(tempHistPath); } catch { }
                            safetyTimer.Stop();
                            try { hud.Close(); } catch { }
                            app.Shutdown();
                        }
                    };
                    stepTimer.Start();
                };

                hud.Show();
                app.Run();
            }
            catch
            {
                exitCode = 1;
            }
            return exitCode;
        }

        private static void DisposeBitmaps(params Drawing.Bitmap[] bitmaps)
        {
            if (bitmaps == null) return;
            for (int i = 0; i < bitmaps.Length; i++)
            {
                if (bitmaps[i] != null)
                {
                    try { bitmaps[i].Dispose(); } catch { }
                }
            }
        }

        private static MultiQuotaSnapshot CreateLiveSampleSnapshot()
        {
            MultiQuotaSnapshot snap = MultiQuotaSnapshot.CreateDemo();
            snap.IsDemo = false;
            return snap;
        }

        private static MultiQuotaSnapshot CreateAlertSampleSnapshot()
        {
            DateTime now = DateTime.UtcNow;
            MultiQuotaSnapshot snap = new MultiQuotaSnapshot();
            snap.IsDemo = false;
            snap.FetchedAtUtc = now;

            ProviderSnapshot agy = ProviderSnapshot.CreateDefault(ProviderId.Antigravity);
            agy.Plan = "AI Pro";
            agy.Source = "agy";
            agy.Status = ProviderStatus.Ok;
            agy.Buckets.Add(new QuotaBucket { Id = "gemini-5h", DisplayName = "Gemini 5h", Window = "5h", RemainingFraction = 0.14, ResetTimeUtc = now.AddMinutes(42) });
            agy.Buckets.Add(new QuotaBucket { Id = "gemini-weekly", DisplayName = "Gemini Weekly", Window = "7d", RemainingFraction = 0.42, ResetTimeUtc = now.AddDays(1).AddHours(6) });
            snap.Providers.Add(agy);

            ProviderSnapshot cld = ProviderSnapshot.CreateDefault(ProviderId.Claude);
            cld.Plan = "Claude Opus";
            cld.Source = "statusline";
            cld.Status = ProviderStatus.Ok;
            cld.Buckets.Add(new QuotaBucket { Id = "five_hour", DisplayName = "Claude 5h", Window = "5h", RemainingFraction = 0.28, ResetTimeUtc = now.AddHours(1).AddMinutes(15) });
            cld.Buckets.Add(new QuotaBucket { Id = "seven_day", DisplayName = "Claude Weekly", Window = "7d", RemainingFraction = 0.65, ResetTimeUtc = now.AddDays(3).AddHours(4) });
            snap.Providers.Add(cld);

            ProviderSnapshot cdx = ProviderSnapshot.CreateDefault(ProviderId.Codex);
            cdx.Plan = "codex-plus";
            cdx.Source = "session-log";
            cdx.Status = ProviderStatus.Ok;
            cdx.Buckets.Add(new QuotaBucket { Id = "primary", DisplayName = "Codex 5h", Window = "5h", RemainingFraction = 0.86, ResetTimeUtc = now.AddHours(4).AddMinutes(20) });
            snap.Providers.Add(cdx);

            return snap;
        }

        private static MultiQuotaSnapshot CreateSetupSampleSnapshot()
        {
            MultiQuotaSnapshot snap = new MultiQuotaSnapshot();
            snap.IsDemo = false;
            snap.FetchedAtUtc = DateTime.UtcNow;

            ProviderSnapshot agy = ProviderSnapshot.CreateDefault(ProviderId.Antigravity);
            agy.Status = ProviderStatus.NotInstalled;
            agy.MessageKey = "msg_agy_not_installed";
            agy.Message = I18n.T("msg_agy_not_installed");
            snap.Providers.Add(agy);

            ProviderSnapshot cld = ProviderSnapshot.CreateDefault(ProviderId.Claude);
            cld.Status = ProviderStatus.NeedsSetup;
            cld.MessageKey = "msg_claude_needs_setup";
            cld.Message = I18n.T("msg_claude_needs_setup");
            snap.Providers.Add(cld);

            ProviderSnapshot cdx = ProviderSnapshot.CreateDefault(ProviderId.Codex);
            cdx.Status = ProviderStatus.WaitingForData;
            cdx.MessageKey = "msg_codex_waiting";
            cdx.Message = I18n.T("msg_codex_waiting");
            snap.Providers.Add(cdx);

            return snap;
        }

        private static void ComposeTabsBanner(Drawing.Bitmap agyBmp, Drawing.Bitmap claudeBmp, Drawing.Bitmap codexBmp, string outPath)
        {
            const int width = 1040;
            const int height = 350;

            using (Drawing.Bitmap canvas = new Drawing.Bitmap(width, height, Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (Drawing.Graphics g = Drawing.Graphics.FromImage(canvas))
            {
                g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.InterpolationMode = Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                using (Drawing.Drawing2D.LinearGradientBrush bgBrush = new Drawing.Drawing2D.LinearGradientBrush(
                    new Drawing.Rectangle(0, 0, width, height),
                    Drawing.Color.FromArgb(11, 17, 32),
                    Drawing.Color.FromArgb(21, 30, 50),
                    45f))
                {
                    g.FillRectangle(bgBrush, 0, 0, width, height);
                }

                using (Drawing.Font headFont = new Drawing.Font("Segoe UI", 16f, Drawing.FontStyle.Bold))
                using (Drawing.Font capFont = new Drawing.Font("Segoe UI", 10.5f, Drawing.FontStyle.Bold))
                using (Drawing.SolidBrush whiteBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(248, 250, 252)))
                using (Drawing.SolidBrush agyBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(56, 189, 248)))
                using (Drawing.SolidBrush cldBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(245, 158, 11)))
                using (Drawing.SolidBrush cdxBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(16, 185, 129)))
                {
                    g.DrawString("Per-Provider Filter Tabs", headFont, whiteBrush, 40f, 18f);
                    g.DrawString("Antigravity Tab", capFont, agyBrush, 40f, 60f);
                    g.DrawString("Claude Code Tab", capFont, cldBrush, 372f, 60f);
                    g.DrawString("Codex CLI Tab", capFont, cdxBrush, 704f, 60f);
                }

                DrawScaledFit(g, agyBmp, 40, 86, 296, 240);
                DrawScaledFit(g, claudeBmp, 372, 86, 296, 240);
                DrawScaledFit(g, codexBmp, 704, 86, 296, 240);

                canvas.Save(outPath, Drawing.Imaging.ImageFormat.Png);
            }
        }

        private static void ComposeStatesBanner(Drawing.Bitmap alertsBmp, Drawing.Bitmap setupBmp, string outPath)
        {
            const int width = 1040;
            const int height = 520;

            using (Drawing.Bitmap canvas = new Drawing.Bitmap(width, height, Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (Drawing.Graphics g = Drawing.Graphics.FromImage(canvas))
            {
                g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.InterpolationMode = Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                using (Drawing.Drawing2D.LinearGradientBrush bgBrush = new Drawing.Drawing2D.LinearGradientBrush(
                    new Drawing.Rectangle(0, 0, width, height),
                    Drawing.Color.FromArgb(11, 17, 32),
                    Drawing.Color.FromArgb(21, 30, 50),
                    45f))
                {
                    g.FillRectangle(bgBrush, 0, 0, width, height);
                }

                using (Drawing.Font headFont = new Drawing.Font("Segoe UI", 16f, Drawing.FontStyle.Bold))
                using (Drawing.Font capFont = new Drawing.Font("Segoe UI", 10.5f, Drawing.FontStyle.Bold))
                using (Drawing.Font noteFont = new Drawing.Font("Segoe UI", 9.5f, Drawing.FontStyle.Regular))
                using (Drawing.SolidBrush whiteBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(248, 250, 252)))
                using (Drawing.SolidBrush capBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(125, 211, 252)))
                using (Drawing.SolidBrush mutedBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(148, 163, 184)))
                {
                    g.DrawString("Health Thresholds & 1-Click Onboarding", headFont, whiteBrush, 44f, 18f);
                    g.DrawString("Color-Coded Health Alerts (Green / Amber / Red)", capFont, capBrush, 44f, 58f);
                    g.DrawString("1-Click Provider Setup & Bridge", capFont, capBrush, 540f, 58f);
                    g.DrawString("Green >= 50%  ·  Amber 20-49%  ·  Red < 20%", noteFont, mutedBrush, 44f, 488f);
                    g.DrawString("Install agy / Connect Claude statusLine in 1 click", noteFont, mutedBrush, 540f, 488f);
                }

                DrawScaledFit(g, alertsBmp, 44, 84, 330, 392);
                DrawScaledFit(g, setupBmp, 540, 84, 330, 392);

                canvas.Save(outPath, Drawing.Imaging.ImageFormat.Png);
            }
        }

        private static void ComposeDesktopMockup(Drawing.Bitmap compactLiveBmp, string outPath)
        {
            const int width = 1040;
            const int height = 560;

            using (Drawing.Bitmap canvas = new Drawing.Bitmap(width, height, Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (Drawing.Graphics g = Drawing.Graphics.FromImage(canvas))
            {
                g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.InterpolationMode = Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                // Desktop wallpaper dark gradient
                using (Drawing.SolidBrush wallBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(10, 14, 24)))
                {
                    g.FillRectangle(wallBrush, 0, 0, width, height);
                }

                // Stylized IDE window frame
                Drawing.Rectangle ideRect = new Drawing.Rectangle(24, 20, 992, 484);
                using (Drawing.Drawing2D.GraphicsPath idePath = CreateRoundedRect(ideRect, 10))
                using (Drawing.SolidBrush ideBg = new Drawing.SolidBrush(Drawing.Color.FromArgb(19, 25, 39)))
                using (Drawing.Pen ideBorder = new Drawing.Pen(Drawing.Color.FromArgb(45, 255, 255, 255), 1f))
                {
                    g.FillPath(ideBg, idePath);
                    g.DrawPath(ideBorder, idePath);
                }

                // IDE Top bar & Sidebar
                using (Drawing.SolidBrush topBar = new Drawing.SolidBrush(Drawing.Color.FromArgb(26, 34, 52)))
                using (Drawing.SolidBrush sideBar = new Drawing.SolidBrush(Drawing.Color.FromArgb(15, 20, 33)))
                using (Drawing.SolidBrush termBg = new Drawing.SolidBrush(Drawing.Color.FromArgb(13, 18, 29)))
                {
                    g.FillRectangle(topBar, 25, 21, 990, 32);
                    g.FillRectangle(sideBar, 25, 53, 190, 450);
                    g.FillRectangle(termBg, 215, 368, 800, 135);
                }

                using (Drawing.Font uiFont = new Drawing.Font("Segoe UI", 9.5f, Drawing.FontStyle.Regular))
                using (Drawing.Font monoFont = new Drawing.Font("Consolas", 10f, Drawing.FontStyle.Regular))
                using (Drawing.SolidBrush muted = new Drawing.SolidBrush(Drawing.Color.FromArgb(148, 163, 184)))
                using (Drawing.SolidBrush kw = new Drawing.SolidBrush(Drawing.Color.FromArgb(125, 211, 252)))
                using (Drawing.SolidBrush fn = new Drawing.SolidBrush(Drawing.Color.FromArgb(251, 191, 36)))
                using (Drawing.SolidBrush str = new Drawing.SolidBrush(Drawing.Color.FromArgb(52, 211, 153)))
                using (Drawing.SolidBrush code = new Drawing.SolidBrush(Drawing.Color.FromArgb(203, 213, 225)))
                {
                    g.DrawString("ai-quota-hud  —  Visual Studio Code / Antigravity IDE", uiFont, muted, 44f, 29f);

                    // Sidebar tree items
                    string[] files = new string[] { "src/", "  Models.cs", "  Parsers.cs", "  Providers.cs", "  HudWindow.cs", "crossplatform/", "  hud_ui.py", "README.md" };
                    float fy = 72f;
                    for (int i = 0; i < files.Length; i++)
                    {
                        g.DrawString(files[i], uiFont, i == 3 ? kw : muted, 42f, fy);
                        fy += 26f;
                    }

                    // Code lines
                    g.DrawString("public class QuotaAggregator", monoFont, kw, 240f, 82f);
                    g.DrawString("{", monoFont, code, 240f, 106f);
                    g.DrawString("    public static MultiQuotaSnapshot FetchAll(AppSettings settings)", monoFont, fn, 240f, 130f);
                    g.DrawString("    {", monoFont, code, 240f, 154f);
                    g.DrawString("        // Poll Antigravity, Claude Code & Codex CLI in parallel", monoFont, muted, 240f, 178f);
                    g.DrawString("        return ParallelFetch(\"AGY\", \"Claude\", \"Codex\");", monoFont, str, 240f, 202f);
                    g.DrawString("    }", monoFont, code, 240f, 226f);
                    g.DrawString("}", monoFont, code, 240f, 250f);

                    // Terminal lines
                    g.DrawString("PS> agy -p \"/usage\" --output-format json", monoFont, str, 236f, 384f);
                    g.DrawString("{\"status\": \"ok\", \"providers\": [\"Antigravity\", \"Claude\", \"Codex\"]}", monoFont, code, 236f, 410f);
                    g.DrawString("AI Quota HUD pinned in top-right corner — always visible while coding.", monoFont, muted, 236f, 436f);
                }

                // Overlay REAL Compact Pill pinned top-right inside IDE
                int pillX = 720;
                int pillY = 64;
                if (compactLiveBmp != null)
                {
                    int pw = (int)Math.Round(compactLiveBmp.Width / 2.0);
                    int ph = (int)Math.Round(compactLiveBmp.Height / 2.0);
                    pillX = 1000 - pw;
                    g.DrawImage(compactLiveBmp, new Drawing.Rectangle(pillX, pillY, pw, ph));

                    using (Drawing.Font tagFont = new Drawing.Font("Segoe UI", 9.5f, Drawing.FontStyle.Bold))
                    using (Drawing.SolidBrush tagBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(125, 211, 252)))
                    using (Drawing.Pen arrowPen = new Drawing.Pen(Drawing.Color.FromArgb(180, 56, 189, 248), 1.5f))
                    {
                        g.DrawString("Pinned Top-Right (Compact Pill)", tagFont, tagBrush, pillX - 24f, pillY + ph + 12f);
                        g.DrawLine(arrowPen, pillX + pw / 2f, pillY + ph + 10f, pillX + pw / 2f, pillY + ph + 2f);
                    }
                }

                // Bottom taskbar with Tray ring badge
                using (Drawing.SolidBrush taskBar = new Drawing.SolidBrush(Drawing.Color.FromArgb(16, 22, 34)))
                {
                    g.FillRectangle(taskBar, 0, 518, width, 42);
                }
                using (Drawing.SolidBrush trayBg = new Drawing.SolidBrush(Drawing.Color.FromArgb(17, 22, 34)))
                using (Drawing.Pen trayRing = new Drawing.Pen(Drawing.Color.FromArgb(34, 197, 94), 2f))
                using (Drawing.SolidBrush trayCenter = new Drawing.SolidBrush(Drawing.Color.FromArgb(34, 197, 94)))
                using (Drawing.Font trayFont = new Drawing.Font("Segoe UI", 9f, Drawing.FontStyle.Bold))
                using (Drawing.SolidBrush trayText = new Drawing.SolidBrush(Drawing.Color.FromArgb(52, 211, 153)))
                {
                    g.FillEllipse(trayBg, 946, 531, 16, 16);
                    g.DrawEllipse(trayRing, 946, 531, 16, 16);
                    g.FillEllipse(trayCenter, 951, 536, 6, 6);
                    g.DrawString("System Tray Health Badge", trayFont, trayText, 766f, 531f);
                }

                canvas.Save(outPath, Drawing.Imaging.ImageFormat.Png);
            }
        }

        private static void DrawScaledFit(Drawing.Graphics g, Drawing.Bitmap bmp, int x, int y, int maxW, int maxH)
        {
            if (bmp == null) return;
            double logicalW = bmp.Width / 2.0;
            double logicalH = bmp.Height / 2.0;
            double scale = 1.0;
            if (logicalW > maxW) scale = Math.Min(scale, maxW / logicalW);
            if (logicalH > maxH) scale = Math.Min(scale, maxH / logicalH);
            int w = (int)Math.Round(logicalW * scale);
            int h = (int)Math.Round(logicalH * scale);
            g.DrawImage(bmp, new Drawing.Rectangle(x, y, w, h));
        }

        private static Drawing.Bitmap CaptureElementToBitmap(UIElement element)
        {
            if (element == null) return null;
            element.UpdateLayout();
            double w = element.RenderSize.Width;
            double h = element.RenderSize.Height;
            if (w <= 0 || h <= 0) return null;

            int pxW = (int)Math.Ceiling(w * 2.0);
            int pxH = (int)Math.Ceiling(h * 2.0);
            RenderTargetBitmap rtb = new RenderTargetBitmap(pxW, pxH, 192.0, 192.0, PixelFormats.Pbgra32);
            rtb.Render(element);

            PngBitmapEncoder encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using (MemoryStream ms = new MemoryStream())
            {
                encoder.Save(ms);
                ms.Position = 0;
                using (Drawing.Bitmap temp = new Drawing.Bitmap(ms))
                {
                    return new Drawing.Bitmap(temp);
                }
            }
        }

        private static void ComposeShowcaseBanner(Drawing.Bitmap expandedBmp, Drawing.Bitmap compactBmp, string outPath)
        {
            const int width = 1040;
            const int height = 560;

            using (Drawing.Bitmap canvas = new Drawing.Bitmap(width, height, Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (Drawing.Graphics g = Drawing.Graphics.FromImage(canvas))
            {
                g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.InterpolationMode = Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                using (Drawing.Drawing2D.LinearGradientBrush bgBrush = new Drawing.Drawing2D.LinearGradientBrush(
                    new Drawing.Rectangle(0, 0, width, height),
                    Drawing.Color.FromArgb(11, 17, 32),
                    Drawing.Color.FromArgb(21, 30, 50),
                    45f))
                {
                    g.FillRectangle(bgBrush, 0, 0, width, height);
                }

                // Subtle ambient glow top-left & bottom-right
                using (Drawing.SolidBrush glow1 = new Drawing.SolidBrush(Drawing.Color.FromArgb(22, 56, 189, 248)))
                using (Drawing.SolidBrush glow2 = new Drawing.SolidBrush(Drawing.Color.FromArgb(18, 16, 185, 129)))
                {
                    g.FillEllipse(glow1, -80, -80, 380, 380);
                    g.FillEllipse(glow2, width - 320, height - 260, 380, 380);
                }

                // Header
                using (Drawing.Font titleFont = new Drawing.Font("Segoe UI", 20f, Drawing.FontStyle.Bold))
                using (Drawing.Font subFont = new Drawing.Font("Segoe UI", 11.5f, Drawing.FontStyle.Regular))
                using (Drawing.SolidBrush titleBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(248, 250, 252)))
                using (Drawing.SolidBrush subBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(148, 163, 184)))
                {
                    g.DrawString("AI Quota HUD", titleFont, titleBrush, 42f, 22f);
                    g.DrawString("Antigravity  ·  Claude Code  ·  Codex CLI", subFont, subBrush, 244f, 30f);
                }

                using (Drawing.Font capFont = new Drawing.Font("Segoe UI", 10.5f, Drawing.FontStyle.Bold))
                using (Drawing.SolidBrush capBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(125, 211, 252)))
                {
                    g.DrawString("Expanded Card (All Providers)", capFont, capBrush, 44f, 76f);
                    g.DrawString("Compact Pill Mode", capFont, capBrush, 404f, 76f);
                }

                // Draw Expanded HUD
                if (expandedBmp != null)
                {
                    double targetW = expandedBmp.Width / 2.0;
                    double targetH = expandedBmp.Height / 2.0;
                    double maxH = height - 122.0;
                    if (targetH > maxH)
                    {
                        double scale = maxH / targetH;
                        targetW = targetW * scale;
                        targetH = maxH;
                    }
                    g.DrawImage(expandedBmp, new Drawing.Rectangle(44, 102, (int)Math.Round(targetW), (int)Math.Round(targetH)));
                }

                // Draw Compact Pill (Weekly + 5h per provider, fit inside right column)
                if (compactBmp != null)
                {
                    double cw = compactBmp.Width / 1.65;
                    double ch = compactBmp.Height / 1.65;
                    if (cw > 592.0)
                    {
                        double ratio = 592.0 / cw;
                        cw *= ratio;
                        ch *= ratio;
                    }
                    g.DrawImage(compactBmp, new Drawing.Rectangle(404, 104, (int)Math.Round(cw), (int)Math.Round(ch)));
                }

                // Feature summary card on right
                Drawing.Rectangle cardRect = new Drawing.Rectangle(404, 176, 592, 344);
                using (Drawing.Drawing2D.GraphicsPath cardPath = CreateRoundedRect(cardRect, 14))
                using (Drawing.SolidBrush cardFill = new Drawing.SolidBrush(Drawing.Color.FromArgb(200, 17, 24, 39)))
                using (Drawing.Pen cardBorder = new Drawing.Pen(Drawing.Color.FromArgb(45, 255, 255, 255), 1f))
                {
                    g.FillPath(cardFill, cardPath);
                    g.DrawPath(cardBorder, cardPath);
                }

                using (Drawing.Font cardTitleFont = new Drawing.Font("Segoe UI", 13.5f, Drawing.FontStyle.Bold))
                using (Drawing.Font itemFont = new Drawing.Font("Segoe UI", 11f, Drawing.FontStyle.Regular))
                using (Drawing.Font footFont = new Drawing.Font("Segoe UI", 9.5f, Drawing.FontStyle.Bold))
                using (Drawing.SolidBrush whiteBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(241, 245, 249)))
                using (Drawing.SolidBrush textBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(203, 213, 225)))
                using (Drawing.SolidBrush mutedBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(148, 163, 184)))
                {
                    g.DrawString("Always-on-top Corner Overlay for Dev Workspaces", cardTitleFont, whiteBrush, 428f, 200f);

                    string[] bullets = new string[]
                    {
                        "Compact Pill shows both Weekly & 5h quotas for AGY, Claude & Codex",
                        "Smart 2-way alerts (low < 20% switch hint + reset recovery) & Burn-Rate ETA",
                        "Global hotkeys Ctrl+Shift+Q (toggle) & Ctrl+Shift+G (click-through Ghost)",
                        "Mobile Companion HUD via LAN QR + inline sparklines & 7-day local stats",
                        "7 languages, 1-line installers & quiet GitHub Release update checker"
                    };
                    Drawing.Color[] dotColors = new Drawing.Color[]
                    {
                        Drawing.Color.FromArgb(56, 189, 248),
                        Drawing.Color.FromArgb(245, 158, 11),
                        Drawing.Color.FromArgb(16, 185, 129),
                        Drawing.Color.FromArgb(167, 139, 250),
                        Drawing.Color.FromArgb(244, 114, 182)
                    };

                    float y = 248f;
                    for (int i = 0; i < bullets.Length; i++)
                    {
                        using (Drawing.SolidBrush dotBrush = new Drawing.SolidBrush(dotColors[i]))
                        {
                            g.FillEllipse(dotBrush, 430f, y + 6f, 8f, 8f);
                        }
                        g.DrawString(bullets[i], itemFont, textBrush, 448f, y);
                        y += 42f;
                    }

                    g.DrawString("Zero external dependencies  ·  Native C# WPF  ·  MIT License", footFont, mutedBrush, 428f, 476f);
                }

                canvas.Save(outPath, Drawing.Imaging.ImageFormat.Png);
            }
        }

        private static void ComposeMobileQrBanner(string outPath)
        {
            const int width = 1040;
            const int height = 540;

            using (Drawing.Bitmap canvas = new Drawing.Bitmap(width, height, Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (Drawing.Graphics g = Drawing.Graphics.FromImage(canvas))
            {
                g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.InterpolationMode = Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                using (Drawing.Drawing2D.LinearGradientBrush bgBrush = new Drawing.Drawing2D.LinearGradientBrush(
                    new Drawing.Rectangle(0, 0, width, height),
                    Drawing.Color.FromArgb(11, 17, 32),
                    Drawing.Color.FromArgb(21, 30, 50),
                    45f))
                {
                    g.FillRectangle(bgBrush, 0, 0, width, height);
                }

                using (Drawing.Font headFont = new Drawing.Font("Segoe UI", 16f, Drawing.FontStyle.Bold))
                using (Drawing.Font subFont = new Drawing.Font("Segoe UI", 10.5f, Drawing.FontStyle.Regular))
                using (Drawing.Font titleFont = new Drawing.Font("Segoe UI", 12.5f, Drawing.FontStyle.Bold))
                using (Drawing.Font bodyFont = new Drawing.Font("Segoe UI", 10f, Drawing.FontStyle.Regular))
                using (Drawing.Font monoFont = new Drawing.Font("Consolas", 10.5f, Drawing.FontStyle.Bold))
                using (Drawing.SolidBrush whiteBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(248, 250, 252)))
                using (Drawing.SolidBrush mutedBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(148, 163, 184)))
                using (Drawing.SolidBrush cyanBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(125, 211, 252)))
                using (Drawing.SolidBrush greenBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(52, 211, 153)))
                using (Drawing.SolidBrush amberBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(251, 191, 36)))
                {
                    g.DrawString("Mobile Companion HUD (LAN QR)", headFont, whiteBrush, 44f, 20f);
                    g.DrawString("Scan with iPhone, Android or iPad on the same Wi-Fi — no app install needed", subFont, mutedBrush, 44f, 52f);

                    // Left: Desktop QR Modal
                    Drawing.Rectangle qrModalRect = new Drawing.Rectangle(44, 92, 396, 412);
                    using (Drawing.Drawing2D.GraphicsPath p = CreateRoundedRect(qrModalRect, 14))
                    using (Drawing.SolidBrush f = new Drawing.SolidBrush(Drawing.Color.FromArgb(235, 15, 23, 42)))
                    using (Drawing.Pen b = new Drawing.Pen(Drawing.Color.FromArgb(65, 56, 189, 248), 1.2f))
                    {
                        g.FillPath(f, p);
                        g.DrawPath(b, p);
                    }

                    g.DrawString("Desktop QR Modal", titleFont, whiteBrush, 70f, 114f);
                    g.DrawString("LAN HTTP server runs locally without Admin rights", bodyFont, mutedBrush, 70f, 140f);

                    // Real QR code rendered cleanly in white box
                    string demoUrl = "http://192.168.1.42:7890/";
                    Drawing.Rectangle qrBox = new Drawing.Rectangle(146, 174, 192, 192);
                    using (Drawing.Drawing2D.GraphicsPath qp = CreateRoundedRect(qrBox, 10))
                    using (Drawing.SolidBrush wf = new Drawing.SolidBrush(Drawing.Color.White))
                    {
                        g.FillPath(wf, qp);
                    }
                    bool[,] qr = QrCode.Encode(demoUrl);
                    int n = qr.GetLength(0);
                    float cell = 168f / n;
                    float ox = 158f;
                    float oy = 186f;
                    using (Drawing.SolidBrush blackBrush = new Drawing.SolidBrush(Drawing.Color.Black))
                    {
                        for (int r = 0; r < n; r++)
                        {
                            for (int c = 0; c < n; c++)
                            {
                                if (qr[r, c])
                                {
                                    g.FillRectangle(blackBrush, ox + c * cell, oy + r * cell, cell + 0.35f, cell + 0.35f);
                                }
                            }
                        }
                    }

                    Drawing.Rectangle urlPill = new Drawing.Rectangle(76, 384, 332, 34);
                    using (Drawing.Drawing2D.GraphicsPath up = CreateRoundedRect(urlPill, 8))
                    using (Drawing.SolidBrush ub = new Drawing.SolidBrush(Drawing.Color.FromArgb(30, 41, 59)))
                    using (Drawing.Pen upen = new Drawing.Pen(Drawing.Color.FromArgb(51, 65, 85), 1f))
                    {
                        g.FillPath(ub, up);
                        g.DrawPath(upen, up);
                    }
                    g.DrawString(demoUrl, monoFont, cyanBrush, 128f, 392f);

                    g.DrawString("Copy URL   ·   LAN Server: Running   ·   Add to Home Screen", bodyFont, greenBrush, 68f, 444f);

                    // Right: Phone / Tablet PWA Mockup
                    Drawing.Rectangle phoneRect = new Drawing.Rectangle(488, 92, 508, 412);
                    using (Drawing.Drawing2D.GraphicsPath pp = CreateRoundedRect(phoneRect, 20))
                    using (Drawing.SolidBrush pf = new Drawing.SolidBrush(Drawing.Color.FromArgb(245, 7, 11, 18)))
                    using (Drawing.Pen pb = new Drawing.Pen(Drawing.Color.FromArgb(80, 255, 255, 255), 1.5f))
                    {
                        g.FillPath(pf, pp);
                        g.DrawPath(pb, pp);
                    }

                    g.DrawString("● AI Quota HUD (Mobile Web)", titleFont, whiteBrush, 514f, 116f);
                    Drawing.Rectangle wakePill = new Drawing.Rectangle(874, 114, 96, 26);
                    using (Drawing.Drawing2D.GraphicsPath wp = CreateRoundedRect(wakePill, 13))
                    using (Drawing.SolidBrush wf2 = new Drawing.SolidBrush(Drawing.Color.FromArgb(38, 52, 211, 153)))
                    using (Drawing.Pen wpen = new Drawing.Pen(Drawing.Color.FromArgb(52, 211, 153), 1f))
                    {
                        g.FillPath(wf2, wp);
                        g.DrawPath(wpen, wp);
                    }
                    g.DrawString("Awake ON", bodyFont, greenBrush, 888f, 118f);

                    DrawMobileCardMock(g, 514, 158, 456, 102, "Antigravity", "Gemini Weekly 62%  ·  Gemini 5h 84%", 0.84f, "Reset in 3h 40m · ~1h 20m left", Drawing.Color.FromArgb(56, 189, 248), greenBrush);
                    DrawMobileCardMock(g, 514, 272, 456, 102, "Claude Code", "Claude Weekly 71%  ·  Claude 5h 58%", 0.58f, "Reset in 2h 15m · ~48m left", Drawing.Color.FromArgb(245, 158, 11), amberBrush);
                    DrawMobileCardMock(g, 514, 386, 456, 102, "Codex CLI", "Codex Weekly 88%  ·  Codex 5h 74%", 0.74f, "Reset in 4h 5m · Auto-synced", Drawing.Color.FromArgb(16, 185, 129), greenBrush);
                }

                canvas.Save(outPath, Drawing.Imaging.ImageFormat.Png);
            }
        }

        private static void DrawMobileCardMock(
            Drawing.Graphics g,
            int x,
            int y,
            int w,
            int h,
            string title,
            string metrics,
            float frac,
            string subtext,
            Drawing.Color accent,
            Drawing.Brush pctBrush)
        {
            Drawing.Rectangle rect = new Drawing.Rectangle(x, y, w, h);
            using (Drawing.Drawing2D.GraphicsPath p = CreateRoundedRect(rect, 12))
            using (Drawing.SolidBrush f = new Drawing.SolidBrush(Drawing.Color.FromArgb(225, 17, 22, 34)))
            using (Drawing.Pen b = new Drawing.Pen(Drawing.Color.FromArgb(36, 255, 255, 255), 1f))
            {
                g.FillPath(f, p);
                g.DrawPath(b, p);
            }

            using (Drawing.SolidBrush dot = new Drawing.SolidBrush(accent))
            using (Drawing.Font tFont = new Drawing.Font("Segoe UI", 11f, Drawing.FontStyle.Bold))
            using (Drawing.Font sFont = new Drawing.Font("Segoe UI", 9.5f, Drawing.FontStyle.Regular))
            using (Drawing.SolidBrush white = new Drawing.SolidBrush(Drawing.Color.FromArgb(248, 250, 252)))
            using (Drawing.SolidBrush muted = new Drawing.SolidBrush(Drawing.Color.FromArgb(148, 163, 184)))
            {
                g.FillEllipse(dot, x + 14f, y + 17f, 8f, 8f);
                g.DrawString(title, tFont, white, x + 28f, y + 12f);
                g.DrawString(metrics, sFont, pctBrush, x + 16f, y + 38f);

                // Bar track + fill
                using (Drawing.SolidBrush trackBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(30, 255, 255, 255)))
                {
                    g.FillRectangle(trackBrush, x + 16, y + 62, w - 32, 6);
                }
                g.FillRectangle(pctBrush, x + 16, y + 62, (int)((w - 32) * frac), 6);

                g.DrawString(subtext, sFont, muted, x + 16f, y + 74f);
            }
        }

        private static void ComposeAlertsStatsBanner(Drawing.Bitmap statsBmp, string outPath)
        {
            const int width = 1040;
            const int height = 540;

            using (Drawing.Bitmap canvas = new Drawing.Bitmap(width, height, Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (Drawing.Graphics g = Drawing.Graphics.FromImage(canvas))
            {
                g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.InterpolationMode = Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                using (Drawing.Drawing2D.LinearGradientBrush bgBrush = new Drawing.Drawing2D.LinearGradientBrush(
                    new Drawing.Rectangle(0, 0, width, height),
                    Drawing.Color.FromArgb(11, 17, 32),
                    Drawing.Color.FromArgb(21, 30, 50),
                    45f))
                {
                    g.FillRectangle(bgBrush, 0, 0, width, height);
                }

                using (Drawing.Font headFont = new Drawing.Font("Segoe UI", 16f, Drawing.FontStyle.Bold))
                using (Drawing.Font capFont = new Drawing.Font("Segoe UI", 10.5f, Drawing.FontStyle.Bold))
                using (Drawing.Font tFont = new Drawing.Font("Segoe UI", 11.5f, Drawing.FontStyle.Bold))
                using (Drawing.Font bFont = new Drawing.Font("Segoe UI", 10f, Drawing.FontStyle.Regular))
                using (Drawing.SolidBrush white = new Drawing.SolidBrush(Drawing.Color.FromArgb(248, 250, 252)))
                using (Drawing.SolidBrush cyan = new Drawing.SolidBrush(Drawing.Color.FromArgb(125, 211, 252)))
                using (Drawing.SolidBrush muted = new Drawing.SolidBrush(Drawing.Color.FromArgb(203, 213, 225)))
                using (Drawing.SolidBrush amber = new Drawing.SolidBrush(Drawing.Color.FromArgb(251, 191, 36)))
                using (Drawing.SolidBrush green = new Drawing.SolidBrush(Drawing.Color.FromArgb(52, 211, 153)))
                {
                    g.DrawString("Smart 2-Way Alerts, Ghost Mode & 7-Day Local Stats", headFont, white, 44f, 20f);
                    g.DrawString("OS Tray Alerts & Hotkeys", capFont, cyan, 44f, 58f);
                    g.DrawString("7-Day Usage Stats View (Real WPF Capture)", capFont, cyan, 608f, 58f);

                    // Alert Toast 1: Low Quota + Switch suggestion
                    DrawToastCard(g, 44, 90, 520, 96, Drawing.Color.FromArgb(245, 158, 11),
                        "⚠  Gemini 5h low quota (14%)",
                        "Gemini 5h is down to 14% (~12m left). Switch to Codex (88% left).",
                        tFont, bFont, amber, muted);

                    // Alert Toast 2: Reset Recovery
                    DrawToastCard(g, 44, 204, 520, 96, Drawing.Color.FromArgb(52, 211, 153),
                        "✓  Antigravity quota reset!",
                        "Gemini 5h recovered to 100% — ready to resume heavy coding.",
                        tFont, bFont, green, muted);

                    // Card 3: Ghost Mode + Global Hotkeys
                    Drawing.Rectangle hotkeyRect = new Drawing.Rectangle(44, 318, 520, 184);
                    using (Drawing.Drawing2D.GraphicsPath hp = CreateRoundedRect(hotkeyRect, 12))
                    using (Drawing.SolidBrush hf = new Drawing.SolidBrush(Drawing.Color.FromArgb(210, 17, 24, 39)))
                    using (Drawing.Pen hb = new Drawing.Pen(Drawing.Color.FromArgb(70, 56, 189, 248), 1.2f))
                    {
                        g.FillPath(hf, hp);
                        g.DrawPath(hb, hp);
                    }
                    g.DrawString("Global Hotkeys & Ghost Mode", tFont, white, 66f, 338f);
                    g.DrawString("Ctrl + Shift + Q   —   Show / Hide HUD instantly while screen sharing", bFont, muted, 66f, 374f);
                    g.DrawString("Ctrl + Shift + G   —   Click-through Ghost Mode (42% translucent)", bFont, cyan, 66f, 408f);
                    g.DrawString("Run at Login       —   Windows Registry · macOS LaunchAgent · Linux autostart", bFont, green, 66f, 442f);

                    if (statsBmp != null)
                    {
                        DrawScaledFit(g, statsBmp, 608, 90, 380, 412);
                    }
                }

                canvas.Save(outPath, Drawing.Imaging.ImageFormat.Png);
            }
        }

        private static void DrawToastCard(
            Drawing.Graphics g,
            int x,
            int y,
            int w,
            int h,
            Drawing.Color accent,
            string title,
            string body,
            Drawing.Font tFont,
            Drawing.Font bFont,
            Drawing.Brush titleBrush,
            Drawing.Brush bodyBrush)
        {
            Drawing.Rectangle rect = new Drawing.Rectangle(x, y, w, h);
            using (Drawing.Drawing2D.GraphicsPath p = CreateRoundedRect(rect, 12))
            using (Drawing.SolidBrush f = new Drawing.SolidBrush(Drawing.Color.FromArgb(225, 17, 22, 34)))
            using (Drawing.Pen b = new Drawing.Pen(Drawing.Color.FromArgb(140, accent), 1.3f))
            {
                g.FillPath(f, p);
                g.DrawPath(b, p);
            }
            g.DrawString(title, tFont, titleBrush, x + 18f, y + 16f);
            g.DrawString(body, bFont, bodyBrush, x + 18f, y + 48f);
        }

        private static Drawing.Drawing2D.GraphicsPath CreateRoundedRect(Drawing.Rectangle rect, int radius)
        {
            int d = radius * 2;
            Drawing.Drawing2D.GraphicsPath path = new Drawing.Drawing2D.GraphicsPath();
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static void WriteReportSafe(string path, List<string> lines)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllLines(path, lines.ToArray(), Encoding.UTF8);
            }
            catch
            {
                // Ignore report write failure
            }
        }
    }

    public class HudApplication
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private Application _wpfApp;
        private AppSettings _settings;
        private HudWindow _hud;
        private Forms.NotifyIcon _trayIcon;
        private IntPtr _currentIconHandle;

        private DispatcherTimer _pollTimer;
        private DispatcherTimer _uiTickTimer;
        private bool _isFetching;
        private bool _userHiddenManually;

        private HistoryStore _history;
        private AlertEngine _alerts;
        private CompanionServer _companion;
        private UpdateCheckResult _updateInfo;

        private Forms.ToolStripMenuItem _trayCompactItem;
        private Forms.ToolStripMenuItem _trayOnlyAiItem;
        private Forms.ToolStripMenuItem _trayDemoItem;
        private Forms.ToolStripMenuItem _trayStartupItem;
        private Forms.ToolStripMenuItem _trayAlertsItem;
        private Forms.ToolStripMenuItem _trayGhostItem;
        private Forms.ToolStripMenuItem _traySparkItem;
        private Forms.ToolStripMenuItem _trayStatsItem;
        private Forms.ToolStripMenuItem _trayUpdateItem;
        private string _lastMenuLanguage;

        public void RunApp()
        {
            _settings = AppSettings.Load();
            I18n.SetLanguage(_settings.Language);
            _lastMenuLanguage = I18n.CurrentLanguage;

            if (!AppSettings.IsRunningAsMsix() && AppSettings.IsStartupEnabled())
            {
                AppSettings.EnsureStartupUnblocked();
            }

            _history = new HistoryStore(AppSettings.GetHistoryPath());
            _alerts = new AlertEngine();
            _companion = new CompanionServer();

            _wpfApp = new Application();
            _wpfApp.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            _hud = new HudWindow(_settings);
            _hud.AttachServices(_history, _companion);
            _hud.RefreshRequested += delegate { TriggerRefreshAsync(); };
            _hud.SettingsChanged += delegate { OnSettingsChanged(); };
            _hud.ExitRequested += delegate { ShutdownAll(); };
            _hud.ToggleVisibilityRequested += delegate { ToggleHudVisibility(); };
            _hud.MobileServerToggleRequested += delegate { SyncMobileServerState(); };
            _hud.CheckUpdateRequested += delegate { TriggerUpdateCheck(true); };

            if (_settings.EnableMobileServer)
            {
                _companion.Start(_settings.MobileServerPort);
            }

            SetupTrayIcon();
            UpdateTrayIconBadge(null);

            _hud.SetLoading(true);
            UpdateVisibilityByProcess();

            _pollTimer = new DispatcherTimer();
            _pollTimer.Interval = TimeSpan.FromSeconds(_settings.RefreshIntervalSeconds);
            _pollTimer.Tick += delegate { TriggerRefreshAsync(); };
            _pollTimer.Start();

            _uiTickTimer = new DispatcherTimer();
            _uiTickTimer.Interval = TimeSpan.FromSeconds(1);
            _uiTickTimer.Tick += delegate
            {
                _hud.TickCountdowns();
                UpdateVisibilityByProcess();
            };
            _uiTickTimer.Start();

            TriggerRefreshAsync();
            if (_settings.CheckUpdates && !AppSettings.IsRunningAsMsix())
            {
                TriggerUpdateCheck(false);
            }
            _wpfApp.Run();
        }

        private void SetupTrayIcon()
        {
            _trayIcon = new Forms.NotifyIcon();
            _trayIcon.Text = "AI Quota HUD";
            _trayIcon.Visible = true;

            _trayIcon.MouseClick += delegate(object sender, Forms.MouseEventArgs e)
            {
                if (e.Button == Forms.MouseButtons.Left)
                {
                    ToggleHudVisibility();
                }
            };

            RebuildTrayMenu();
        }

        private void RebuildTrayMenu()
        {
            if (_trayIcon == null) return;
            Forms.ContextMenuStrip oldMenu = _trayIcon.ContextMenuStrip;

            Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();

            Forms.ToolStripMenuItem showItem = new Forms.ToolStripMenuItem(I18n.T("menu_show_hide"));
            showItem.Click += delegate { ToggleHudVisibility(); };
            menu.Items.Add(showItem);

            Forms.ToolStripMenuItem refreshItem = new Forms.ToolStripMenuItem(I18n.T("menu_refresh"));
            refreshItem.Click += delegate { TriggerRefreshAsync(); };
            menu.Items.Add(refreshItem);

            menu.Items.Add(new Forms.ToolStripSeparator());

            Forms.ToolStripMenuItem cornerMenu = new Forms.ToolStripMenuItem(I18n.T("menu_corner"));
            AddTrayCorner(cornerMenu, I18n.T("corner_tr"), "TopRight");
            AddTrayCorner(cornerMenu, I18n.T("corner_tl"), "TopLeft");
            AddTrayCorner(cornerMenu, I18n.T("corner_br"), "BottomRight");
            AddTrayCorner(cornerMenu, I18n.T("corner_bl"), "BottomLeft");
            menu.Items.Add(cornerMenu);

            Forms.ToolStripMenuItem langMenu = new Forms.ToolStripMenuItem(I18n.T("menu_language"));
            LanguageInfo[] langs = I18n.GetSupportedLanguages();
            for (int i = 0; i < langs.Length; i++)
            {
                string code = langs[i].Code;
                Forms.ToolStripMenuItem langItem = new Forms.ToolStripMenuItem(langs[i].NativeName);
                langItem.Checked = string.Equals(_settings.Language, code, StringComparison.OrdinalIgnoreCase);
                langItem.Click += delegate { _hud.SetLanguage(code); };
                langMenu.DropDownItems.Add(langItem);
            }
            menu.Items.Add(langMenu);

            _trayCompactItem = new Forms.ToolStripMenuItem(I18n.T("menu_compact"));
            _trayCompactItem.Click += delegate { _hud.ToggleCompactMode(); };
            menu.Items.Add(_trayCompactItem);

            _trayOnlyAiItem = new Forms.ToolStripMenuItem(I18n.T("menu_only_ai"));
            _trayOnlyAiItem.Click += delegate
            {
                _settings.OnlyShowWhenAiAppRunning = !_settings.OnlyShowWhenAiAppRunning;
                _settings.Save();
                OnSettingsChanged();
            };
            menu.Items.Add(_trayOnlyAiItem);

            _trayDemoItem = new Forms.ToolStripMenuItem(I18n.T("menu_demo"));
            _trayDemoItem.Click += delegate
            {
                if (_settings.DemoMode) _hud.ExitDemoMode();
                else _hud.EnableDemoMode();
            };
            menu.Items.Add(_trayDemoItem);

            _trayStartupItem = new Forms.ToolStripMenuItem(I18n.T("menu_startup"));
            _trayStartupItem.Click += delegate
            {
                if (AppSettings.IsRunningAsMsix())
                {
                    AppSettings.OpenWindowsStartupSettings();
                }
                else
                {
                    bool next = !AppSettings.IsStartupEnabled();
                    string exePath = Assembly.GetExecutingAssembly().Location;
                    AppSettings.SetStartupEnabled(next, exePath);
                    SyncTrayMenuChecks();
                }
            };
            menu.Items.Add(_trayStartupItem);

            menu.Items.Add(new Forms.ToolStripSeparator());

            _trayAlertsItem = new Forms.ToolStripMenuItem(I18n.T("menu_alerts"));
            _trayAlertsItem.Click += delegate
            {
                _settings.EnableAlerts = !_settings.EnableAlerts;
                _settings.Save();
                SyncTrayMenuChecks();
            };
            menu.Items.Add(_trayAlertsItem);

            _traySparkItem = new Forms.ToolStripMenuItem(I18n.T("menu_sparklines"));
            _traySparkItem.Click += delegate
            {
                _settings.ShowSparklines = !_settings.ShowSparklines;
                _settings.Save();
                _hud.ApplyLanguage();
                SyncTrayMenuChecks();
            };
            menu.Items.Add(_traySparkItem);

            _trayStatsItem = new Forms.ToolStripMenuItem(I18n.T("menu_history_stats"));
            _trayStatsItem.Click += delegate
            {
                _userHiddenManually = false;
                if (!_hud.IsVisible) _hud.Show();
                _hud.ToggleStatsView();
                SyncTrayMenuChecks();
            };
            menu.Items.Add(_trayStatsItem);

            _trayGhostItem = new Forms.ToolStripMenuItem(I18n.T("menu_ghost_mode"));
            _trayGhostItem.Click += delegate { _hud.ToggleClickThrough(); };
            menu.Items.Add(_trayGhostItem);

            Forms.ToolStripMenuItem mobileItem = new Forms.ToolStripMenuItem(I18n.T("menu_mobile_hud"));
            mobileItem.Click += delegate { _hud.ShowMobileQrDialog(); };
            menu.Items.Add(mobileItem);

            if (!AppSettings.IsRunningAsMsix())
            {
                _trayUpdateItem = new Forms.ToolStripMenuItem(
                    (_updateInfo != null && _updateInfo.UpdateAvailable)
                        ? I18n.Tf("menu_update_available", _updateInfo.LatestVersion)
                        : I18n.T("menu_check_updates"));
                _trayUpdateItem.Click += delegate
                {
                    if (_updateInfo != null && _updateInfo.UpdateAvailable)
                    {
                        _hud.OpenUpdatePage();
                    }
                    else
                    {
                        TriggerUpdateCheck(true);
                    }
                };
                menu.Items.Add(_trayUpdateItem);
            }
            else
            {
                _trayUpdateItem = null;
            }

            menu.Items.Add(new Forms.ToolStripSeparator());

            Forms.ToolStripMenuItem exitItem = new Forms.ToolStripMenuItem(I18n.T("menu_exit"));
            exitItem.Click += delegate { ShutdownAll(); };
            menu.Items.Add(exitItem);

            _trayIcon.ContextMenuStrip = menu;
            _lastMenuLanguage = I18n.CurrentLanguage;
            SyncTrayMenuChecks();

            if (oldMenu != null)
            {
                try { oldMenu.Dispose(); } catch { }
            }
        }

        private void AddTrayCorner(Forms.ToolStripMenuItem parent, string text, string cornerKey)
        {
            Forms.ToolStripMenuItem item = new Forms.ToolStripMenuItem(text);
            item.Click += delegate
            {
                _userHiddenManually = false;
                if (!_hud.IsVisible) _hud.Show();
                _hud.SnapToCorner(cornerKey, true);
            };
            parent.DropDownItems.Add(item);
        }

        private void SyncTrayMenuChecks()
        {
            if (_trayCompactItem != null) _trayCompactItem.Checked = _settings.CompactMode;
            if (_trayOnlyAiItem != null) _trayOnlyAiItem.Checked = _settings.OnlyShowWhenAiAppRunning;
            if (_trayDemoItem != null) _trayDemoItem.Checked = _settings.DemoMode;
            if (_trayStartupItem != null && !AppSettings.IsRunningAsMsix()) _trayStartupItem.Checked = AppSettings.IsStartupEnabled();
            if (_trayAlertsItem != null) _trayAlertsItem.Checked = _settings.EnableAlerts;
            if (_trayGhostItem != null) _trayGhostItem.Checked = _settings.ClickThroughMode;
            if (_traySparkItem != null) _traySparkItem.Checked = _settings.ShowSparklines;
            if (_trayStatsItem != null && _hud != null) _trayStatsItem.Checked = _hud.IsStatsViewOpen;
        }

        private void SyncMobileServerState()
        {
            if (_companion == null) return;
            if (_settings.EnableMobileServer)
            {
                if (!_companion.IsRunning)
                {
                    _companion.Start(_settings.MobileServerPort);
                }
            }
            else
            {
                _companion.Stop();
            }
        }

        private void TriggerUpdateCheck(bool manual)
        {
            UpdateChecker.CheckLatestReleaseAsync(AppSettings.AppVersion, manual, delegate(UpdateCheckResult res)
            {
                if (_wpfApp != null && _wpfApp.Dispatcher != null)
                {
                    _wpfApp.Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _updateInfo = res;
                        if (_hud != null)
                        {
                            _hud.SetUpdateAvailable(res);
                        }
                        if (_trayUpdateItem != null && res != null && res.UpdateAvailable)
                        {
                            _trayUpdateItem.Text = I18n.Tf("menu_update_available", res.LatestVersion);
                        }
                        if (manual && _trayIcon != null && res != null)
                        {
                            string title = res.UpdateAvailable
                                ? I18n.Tf("menu_update_available", res.LatestVersion)
                                : I18n.Tf("update_none", AppSettings.AppVersion);
                            _trayIcon.ShowBalloonTip(4000, "AI Quota HUD", title, Forms.ToolTipIcon.Info);
                        }
                    }));
                }
            });
        }

        private void OnSettingsChanged()
        {
            if (_pollTimer != null)
            {
                _pollTimer.Interval = TimeSpan.FromSeconds(_settings.RefreshIntervalSeconds);
            }
            if (!string.Equals(_lastMenuLanguage, I18n.CurrentLanguage, StringComparison.OrdinalIgnoreCase))
            {
                RebuildTrayMenu();
            }
            else
            {
                SyncTrayMenuChecks();
            }
            UpdateVisibilityByProcess();
        }

        private void ToggleHudVisibility()
        {
            if (_hud.IsVisible)
            {
                _userHiddenManually = true;
                _hud.Hide();
            }
            else
            {
                _userHiddenManually = false;
                _hud.Show();
                _hud.EnsurePositionOnScreen();
            }
        }

        private void UpdateVisibilityByProcess()
        {
            if (_userHiddenManually)
            {
                if (_hud.IsVisible) _hud.Hide();
                return;
            }

            if (_settings.OnlyShowWhenAiAppRunning)
            {
                bool running = QuotaAggregator.IsAnyAiAppRunning();
                if (running && !_hud.IsVisible)
                {
                    _hud.Show();
                    _hud.EnsurePositionOnScreen();
                }
                else if (!running && _hud.IsVisible)
                {
                    _hud.Hide();
                }
            }
            else
            {
                if (!_hud.IsVisible)
                {
                    _hud.Show();
                    _hud.EnsurePositionOnScreen();
                }
            }
        }

        private void TriggerRefreshAsync()
        {
            if (_isFetching) return;
            _isFetching = true;
            _hud.SetLoading(true);

            AppSettings snapshotSettings = _settings;
            ThreadPool.QueueUserWorkItem(delegate
            {
                MultiQuotaSnapshot snap = QuotaAggregator.FetchAll(snapshotSettings);
                if (_wpfApp != null && _wpfApp.Dispatcher != null)
                {
                    _wpfApp.Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _isFetching = false;
                        if (_history != null)
                        {
                            _history.RecordSnapshot(snap);
                        }
                        if (_companion != null)
                        {
                            _companion.UpdateData(snap, _history);
                        }
                        if (_alerts != null && _trayIcon != null)
                        {
                            List<AlertNotification> notifications = _alerts.Evaluate(snap, _settings);
                            for (int i = 0; i < notifications.Count; i++)
                            {
                                AlertNotification alert = notifications[i];
                                _trayIcon.ShowBalloonTip(
                                    5000,
                                    alert.Title,
                                    alert.Body,
                                    alert.IsReset ? Forms.ToolTipIcon.Info : Forms.ToolTipIcon.Warning);
                            }
                        }
                        _hud.UpdateSnapshot(snap);
                        UpdateTrayIconBadge(snap);
                    }));
                }
            });
        }

        private void UpdateTrayIconBadge(MultiQuotaSnapshot snap)
        {
            if (_trayIcon == null) return;

            Drawing.Color fillColor = Drawing.Color.FromArgb(56, 189, 248);
            string tooltip = "AI Quota HUD";

            if (snap != null)
            {
                double? worst = snap.GetWorstFraction();
                if (worst.HasValue)
                {
                    if (snap.IsDemo)
                    {
                        fillColor = Drawing.Color.FromArgb(56, 189, 248);
                    }
                    else if (worst.Value >= 0.5)
                    {
                        fillColor = Drawing.Color.FromArgb(34, 197, 94);
                    }
                    else if (worst.Value >= 0.2)
                    {
                        fillColor = Drawing.Color.FromArgb(245, 158, 11);
                    }
                    else
                    {
                        fillColor = Drawing.Color.FromArgb(239, 68, 68);
                    }

                    List<string> parts = new List<string>();
                    for (int i = 0; i < snap.Providers.Count; i++)
                    {
                        ProviderSnapshot p = snap.Providers[i];
                        if (p.Status != ProviderStatus.Ok) continue;
                        QuotaBucket b = p.GetPrimaryBucket();
                        if (b != null)
                        {
                            parts.Add(string.Format("{0} {1}%", p.ShortCode, b.Percent));
                        }
                    }
                    if (parts.Count > 0)
                    {
                        tooltip = "AI Quota: " + string.Join(" | ", parts.ToArray());
                    }
                }
                else
                {
                    fillColor = Drawing.Color.FromArgb(245, 158, 11);
                    tooltip = I18n.T("tray_no_data");
                }
            }

            if (tooltip.Length > 63)
            {
                tooltip = tooltip.Substring(0, 63);
            }
            _trayIcon.Text = tooltip;

            IntPtr oldHandle = _currentIconHandle;
            try
            {
                using (Drawing.Bitmap bmp = new Drawing.Bitmap(16, 16))
                using (Drawing.Graphics g = Drawing.Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.Clear(Drawing.Color.Transparent);

                    using (Drawing.SolidBrush bgBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(17, 22, 34)))
                    using (Drawing.Pen borderPen = new Drawing.Pen(fillColor, 1.8f))
                    {
                        g.FillEllipse(bgBrush, 1, 1, 13, 13);
                        g.DrawEllipse(borderPen, 1, 1, 13, 13);
                    }

                    using (Drawing.SolidBrush centerBrush = new Drawing.SolidBrush(fillColor))
                    {
                        g.FillEllipse(centerBrush, 5, 5, 6, 6);
                    }

                    IntPtr hIcon = bmp.GetHicon();
                    _currentIconHandle = hIcon;
                    _trayIcon.Icon = Drawing.Icon.FromHandle(hIcon);
                }
            }
            catch
            {
                // Keep existing icon on failure
            }

            if (oldHandle != IntPtr.Zero && oldHandle != _currentIconHandle)
            {
                try { DestroyIcon(oldHandle); } catch { }
            }
        }

        private void ShutdownAll()
        {
            if (_pollTimer != null) _pollTimer.Stop();
            if (_uiTickTimer != null) _uiTickTimer.Stop();
            if (_companion != null) _companion.Stop();

            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }

            if (_currentIconHandle != IntPtr.Zero)
            {
                try { DestroyIcon(_currentIconHandle); } catch { }
                _currentIconHandle = IntPtr.Zero;
            }

            if (_hud != null) _hud.Close();
            if (_wpfApp != null) _wpfApp.Shutdown();
        }
    }
}
