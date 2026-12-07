using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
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
                          cdx.Buckets[1].DisplayName == "Codex Tuần" &&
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
                s1.SaveTo(tempFile);

                AppSettings s2 = AppSettings.LoadFrom(tempFile);
                try { File.Delete(tempFile); } catch { }

                bool ok = s2.Corner == "BottomLeft" &&
                          s2.CompactMode &&
                          s2.ActiveTab == "Claude" &&
                          !s2.EnableCodex &&
                          s2.RefreshIntervalSeconds == 120 &&
                          Math.Abs(s2.Opacity - 0.80) < 0.01 &&
                          s2.DemoMode;
                if (ok) { passed++; lines.Add("PASS: AppSettings round-trip"); }
                else { failed++; lines.Add("FAIL: AppSettings round-trip"); }
            }
            catch (Exception ex) { failed++; lines.Add("FAIL: AppSettings round-trip: " + ex.Message); }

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

        public void RunApp()
        {
            _settings = AppSettings.Load();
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

            Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();

            Forms.ToolStripMenuItem showItem = new Forms.ToolStripMenuItem("Hiện / Ẩn HUD");
            showItem.Click += delegate { ToggleHudVisibility(); };
            menu.Items.Add(showItem);

            Forms.ToolStripMenuItem refreshItem = new Forms.ToolStripMenuItem("Làm mới ngay");
            refreshItem.Click += delegate { TriggerRefreshAsync(); };
            menu.Items.Add(refreshItem);

            menu.Items.Add(new Forms.ToolStripSeparator());

            Forms.ToolStripMenuItem cornerMenu = new Forms.ToolStripMenuItem("Vị trí góc");
            AddTrayCorner(cornerMenu, "Trên - Phải", "TopRight");
            AddTrayCorner(cornerMenu, "Trên - Trái", "TopLeft");
            AddTrayCorner(cornerMenu, "Dưới - Phải", "BottomRight");
            AddTrayCorner(cornerMenu, "Dưới - Trái", "BottomLeft");
            menu.Items.Add(cornerMenu);

            _trayCompactItem = new Forms.ToolStripMenuItem("Chế độ thu gọn (Pill)");
            _trayCompactItem.Click += delegate { _hud.ToggleCompactMode(); };
            menu.Items.Add(_trayCompactItem);

            _trayOnlyAiItem = new Forms.ToolStripMenuItem("Chỉ hiện khi mở AI app");
            _trayOnlyAiItem.Click += delegate
            {
                _settings.OnlyShowWhenAiAppRunning = !_settings.OnlyShowWhenAiAppRunning;
                _settings.Save();
                OnSettingsChanged();
            };
            menu.Items.Add(_trayOnlyAiItem);

            _trayDemoItem = new Forms.ToolStripMenuItem("Chế độ Demo");
            _trayDemoItem.Click += delegate
            {
                if (_settings.DemoMode) _hud.ExitDemoMode();
                else _hud.EnableDemoMode();
            };
            menu.Items.Add(_trayDemoItem);

            _trayStartupItem = new Forms.ToolStripMenuItem("Khởi động cùng Windows");
            _trayStartupItem.Click += delegate
            {
                bool next = !AppSettings.IsStartupEnabled();
                string exePath = Assembly.GetExecutingAssembly().Location;
                AppSettings.SetStartupEnabled(next, exePath);
                SyncTrayMenuChecks();
            };
            menu.Items.Add(_trayStartupItem);

            menu.Items.Add(new Forms.ToolStripSeparator());

            Forms.ToolStripMenuItem exitItem = new Forms.ToolStripMenuItem("Thoát");
            exitItem.Click += delegate { ShutdownAll(); };
            menu.Items.Add(exitItem);

            _trayIcon.ContextMenuStrip = menu;
            SyncTrayMenuChecks();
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
            SyncTrayMenuChecks();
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
                    tooltip = "AI Quota HUD (Chưa có nguồn dữ liệu)";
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
