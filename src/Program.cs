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

namespace AIQuotaHUD
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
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

                        bool sizeOk = expandedW > 0 && expandedH > 0 && claudeH > 0 && codexH > 0 && compactW > 0 && compactH > 0;
                        bool snapOk = leftLeft < rightLeft;
                        bool demoToggleOk = demoBtnWasVisible && !demoBtnAfterExit;
                        bool compactOk = compactH < expandedH;

                        lines.Add(string.Format("Expanded(All): {0:F1}x{1:F1}, ClaudeH={2:F1}, CodexH={3:F1}", expandedW, expandedH, claudeH, codexH));
                        lines.Add(string.Format("Compact: {0:F1}x{1:F1}", compactW, compactH));
                        lines.Add(string.Format("TopRight.Left={0:F1}, TopLeft.Left={1:F1}", rightLeft, leftLeft));
                        lines.Add(string.Format("DemoExitVisible: before={0}, after={1}", demoBtnWasVisible, demoBtnAfterExit));
                        lines.Add(sizeOk && snapOk && demoToggleOk && compactOk ? "PASS: WPF multi-provider smoke test" : "FAIL: WPF smoke test assertions");

                        exitCode = (sizeOk && snapOk && demoToggleOk && compactOk) ? 0 : 1;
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

                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

                AppSettings settings = new AppSettings();
                settings.DemoMode = true;
                settings.Corner = "TopLeft";
                settings.CompactMode = false;
                settings.ActiveTab = "All";
                settings.Opacity = 1.0;

                HudWindow hud = new HudWindow(settings);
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
                                hud.SetCompactMode(true);
                                hud.UpdateSnapshot(CreateLiveSampleSnapshot());
                                step = 7;
                            }
                            else
                            {
                                stepTimer.Stop();
                                compactLiveBmp = CaptureElementToBitmap(elem);

                                ComposeShowcaseBanner(expandedDemoBmp, compactDemoBmp, previewPath);
                                ComposeTabsBanner(agyTabBmp, claudeTabBmp, codexTabBmp, tabsPath);
                                ComposeStatesBanner(alertsBmp, setupBmp, statesPath);
                                ComposeDesktopMockup(compactLiveBmp, desktopPath);

                                bool allOk = File.Exists(previewPath) &&
                                             File.Exists(tabsPath) &&
                                             File.Exists(statesPath) &&
                                             File.Exists(desktopPath);
                                exitCode = allOk ? 0 : 1;

                                DisposeBitmaps(
                                    expandedDemoBmp, compactDemoBmp, agyTabBmp, claudeTabBmp,
                                    codexTabBmp, alertsBmp, setupBmp, compactLiveBmp);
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
                                codexTabBmp, alertsBmp, setupBmp, compactLiveBmp);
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

                // Draw Compact Pill (~1.25x logical size)
                if (compactBmp != null)
                {
                    int cw = (int)Math.Round(compactBmp.Width / 1.6);
                    int ch = (int)Math.Round(compactBmp.Height / 1.6);
                    g.DrawImage(compactBmp, new Drawing.Rectangle(404, 104, cw, ch));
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
                    g.DrawString("Always-on-top Corner Overlay for Windows", cardTitleFont, whiteBrush, 428f, 200f);

                    string[] bullets = new string[]
                    {
                        "3 AI Providers in 1 HUD — Antigravity, Claude Code & Codex CLI",
                        "Snap Left / Right (⇄) & Top / Bottom (⇕), or drag anywhere",
                        "Double-click header to collapse into a tiny Compact Pill",
                        "1-click Claude statusLine setup & Demo preview mode",
                        "Color-coded System Tray badge & optional Windows startup"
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

        private Forms.ToolStripMenuItem _trayCompactItem;
        private Forms.ToolStripMenuItem _trayOnlyAiItem;
        private Forms.ToolStripMenuItem _trayDemoItem;
        private Forms.ToolStripMenuItem _trayStartupItem;
        private string _lastMenuLanguage;

        public void RunApp()
        {
            _settings = AppSettings.Load();
            I18n.SetLanguage(_settings.Language);
            _lastMenuLanguage = I18n.CurrentLanguage;

            _wpfApp = new Application();
            _wpfApp.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            _hud = new HudWindow(_settings);
            _hud.RefreshRequested += delegate { TriggerRefreshAsync(); };
            _hud.SettingsChanged += delegate { OnSettingsChanged(); };
            _hud.ExitRequested += delegate { ShutdownAll(); };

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
                bool next = !AppSettings.IsStartupEnabled();
                string exePath = Assembly.GetExecutingAssembly().Location;
                AppSettings.SetStartupEnabled(next, exePath);
                SyncTrayMenuChecks();
            };
            menu.Items.Add(_trayStartupItem);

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
            if (_trayStartupItem != null) _trayStartupItem.Checked = AppSettings.IsStartupEnabled();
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
