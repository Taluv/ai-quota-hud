using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace AIQuotaHUD
{
    public class HudWindow : Window
    {
        private const int GwlExStyle = -20;
        private const int WsExToolWindow = 0x00000080;
        private const int WsExTransparent = 0x00000020;
        private const int WmHotkey = 0x0312;
        private const uint ModControl = 0x0002;
        private const uint ModShift = 0x0004;
        private const uint VkQ = 0x51;
        private const uint VkG = 0x47;
        private const int HotkeyToggleHudId = 9001;
        private const int HotkeyGhostModeId = 9002;
        private const double ScreenMargin = 14.0;
        private const double ExpandedWidth = 274.0;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private readonly AppSettings _settings;
        private MultiQuotaSnapshot _snapshot;
        private HistoryStore _history;
        private CompanionServer _companionServer;
        private UpdateCheckResult _updateInfo;
        private bool _isLoading;
        private bool _showStatsView;
        private IntPtr _hwnd;
        private HwndSource _hwndSource;
        private Window _qrDialog;

        private Border _cardBorder;
        private Grid _expandedRoot;
        private StackPanel _compactRoot;

        // Header controls
        private Ellipse _statusDot;
        private TextBlock _titleText;
        private Button _exitDemoBtn;
        private Button _updateBadgeBtn;
        private Button _lrBtn;
        private Button _tbBtn;
        private Button _refreshBtn;
        private Button _compactToggleBtn;
        private Button _hideBtn;

        // Tabs
        private StackPanel _tabsPanel;
        private readonly Dictionary<string, Border> _tabBorders;
        private readonly Dictionary<string, TextBlock> _tabLabels;

        // Body & footer
        private StackPanel _bodyPanel;
        private TextBlock _footerLeftText;
        private Button _footerDemoBtn;
        private TextBlock _footerRightText;

        // Compact pill controls
        private StackPanel _pillSummaryPanel;
        private Button _pillExitDemoBtn;
        private Button _pillLrBtn;
        private Button _pillExpandBtn;

        private readonly List<BucketRowRef> _bucketRows;

        public event Action RefreshRequested;
        public event Action SettingsChanged;
        public event Action ExitRequested;
        public event Action ToggleVisibilityRequested;
        public event Action MobileServerToggleRequested;
        public event Action CheckUpdateRequested;

        public HudWindow(AppSettings settings)
        {
            _settings = settings ?? new AppSettings();
            _tabBorders = new Dictionary<string, Border>();
            _tabLabels = new Dictionary<string, TextBlock>();
            _bucketRows = new List<BucketRowRef>();

            Title = "AI Quota HUD";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;

            BuildUi();
            ApplySettingsToVisuals();

            Loaded += delegate
            {
                EnsurePositionOnScreen();
            };

            SizeChanged += delegate
            {
                if (!string.Equals(_settings.Corner, "Custom", StringComparison.OrdinalIgnoreCase))
                {
                    SnapToCorner(_settings.Corner, false);
                }
            };
        }

        public bool IsDemoExitButtonVisible
        {
            get
            {
                return _exitDemoBtn != null && _exitDemoBtn.Visibility == Visibility.Visible;
            }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                WindowInteropHelper helper = new WindowInteropHelper(this);
                _hwnd = helper.Handle;
                ApplyClickThroughStyle();
                _hwndSource = HwndSource.FromHwnd(_hwnd);
                if (_hwndSource != null)
                {
                    _hwndSource.AddHook(WndProc);
                }
                if (_settings.GlobalHotkeyEnabled)
                {
                    RegisterHotKey(_hwnd, HotkeyToggleHudId, ModControl | ModShift, VkQ);
                    RegisterHotKey(_hwnd, HotkeyGhostModeId, ModControl | ModShift, VkG);
                }
            }
            catch
            {
                // Ignore if Win32 style or hotkeys cannot be registered
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            try
            {
                if (_hwnd != IntPtr.Zero)
                {
                    UnregisterHotKey(_hwnd, HotkeyToggleHudId);
                    UnregisterHotKey(_hwnd, HotkeyGhostModeId);
                }
                if (_hwndSource != null)
                {
                    _hwndSource.RemoveHook(WndProc);
                    _hwndSource = null;
                }
                if (_qrDialog != null)
                {
                    try { _qrDialog.Close(); } catch { }
                    _qrDialog = null;
                }
            }
            catch
            {
            }
            base.OnClosed(e);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmHotkey)
            {
                int id = wParam.ToInt32();
                if (id == HotkeyToggleHudId)
                {
                    Action handler = ToggleVisibilityRequested;
                    if (handler != null) handler();
                    handled = true;
                }
                else if (id == HotkeyGhostModeId)
                {
                    ToggleClickThrough();
                    handled = true;
                }
            }
            return IntPtr.Zero;
        }

        public void AttachServices(HistoryStore history, CompanionServer companionServer)
        {
            _history = history;
            _companionServer = companionServer;
        }

        public void SetUpdateAvailable(UpdateCheckResult updateInfo)
        {
            _updateInfo = updateInfo;
            if (_updateBadgeBtn == null) return;
            if (updateInfo != null && updateInfo.UpdateAvailable && !string.IsNullOrEmpty(updateInfo.LatestVersion))
            {
                _updateBadgeBtn.Content = I18n.Tf("update_badge", updateInfo.LatestVersion);
                _updateBadgeBtn.ToolTip = I18n.Tf("menu_update_available", updateInfo.LatestVersion);
                _updateBadgeBtn.Visibility = Visibility.Visible;
            }
            else
            {
                _updateBadgeBtn.Visibility = Visibility.Collapsed;
            }
        }

        public void SetClickThrough(bool enabled)
        {
            _settings.ClickThroughMode = enabled;
            _settings.Save();
            ApplyClickThroughStyle();
            RaiseSettingsChanged();
        }

        public void ToggleClickThrough()
        {
            SetClickThrough(!_settings.ClickThroughMode);
        }

        public bool IsStatsViewOpen
        {
            get { return _showStatsView; }
        }

        public void ToggleStatsView()
        {
            _showStatsView = !_showStatsView;
            if (_settings.CompactMode && _showStatsView)
            {
                SetCompactMode(false);
            }
            RenderBody();
        }

        private void ApplyClickThroughStyle()
        {
            if (_cardBorder != null)
            {
                _cardBorder.Opacity = _settings.ClickThroughMode ? Math.Min(_settings.Opacity, 0.42) : _settings.Opacity;
                _cardBorder.BorderBrush = _settings.ClickThroughMode ? CreateBrush("#6638BDF8") : CreateBrush("#38FFFFFF");
            }
            if (_hwnd != IntPtr.Zero)
            {
                try
                {
                    int exStyle = GetWindowLong(_hwnd, GwlExStyle) | WsExToolWindow;
                    if (_settings.ClickThroughMode)
                    {
                        exStyle |= WsExTransparent;
                    }
                    else
                    {
                        exStyle &= ~WsExTransparent;
                    }
                    SetWindowLong(_hwnd, GwlExStyle, exStyle);
                }
                catch
                {
                }
            }
        }

        private void BuildUi()
        {
            _cardBorder = new Border();
            _cardBorder.CornerRadius = new CornerRadius(12);
            _cardBorder.Background = CreateBrush("#EC111622");
            _cardBorder.BorderBrush = CreateBrush("#38FFFFFF");
            _cardBorder.BorderThickness = new Thickness(1);
            _cardBorder.Padding = new Thickness(10, 8, 10, 8);
            _cardBorder.SnapsToDevicePixels = true;

            DropShadowEffect shadow = new DropShadowEffect();
            shadow.Color = Colors.Black;
            shadow.BlurRadius = 16;
            shadow.ShadowDepth = 3;
            shadow.Opacity = 0.48;
            _cardBorder.Effect = shadow;

            _cardBorder.MouseRightButtonUp += delegate(object sender, MouseButtonEventArgs e)
            {
                OpenContextMenu();
                e.Handled = true;
            };

            Grid outerHost = new Grid();

            // 1. Expanded Layout
            _expandedRoot = new Grid();
            _expandedRoot.Width = ExpandedWidth;
            _expandedRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _expandedRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _expandedRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _expandedRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            DockPanel header = BuildHeaderBar();
            Grid.SetRow(header, 0);
            _expandedRoot.Children.Add(header);

            _tabsPanel = BuildTabsBar();
            Grid.SetRow(_tabsPanel, 1);
            _expandedRoot.Children.Add(_tabsPanel);

            _bodyPanel = new StackPanel();
            _bodyPanel.Margin = new Thickness(0, 6, 0, 2);
            Grid.SetRow(_bodyPanel, 2);
            _expandedRoot.Children.Add(_bodyPanel);

            DockPanel footer = BuildFooterBar();
            Grid.SetRow(footer, 3);
            _expandedRoot.Children.Add(footer);

            outerHost.Children.Add(_expandedRoot);

            // 2. Compact Pill Layout
            _compactRoot = BuildCompactPill();
            _compactRoot.Visibility = Visibility.Collapsed;
            outerHost.Children.Add(_compactRoot);

            _cardBorder.Child = outerHost;
            Content = _cardBorder;
        }

        private DockPanel BuildHeaderBar()
        {
            DockPanel header = new DockPanel();
            header.LastChildFill = true;
            header.Background = Brushes.Transparent;
            header.Cursor = Cursors.SizeAll;
            header.MouseLeftButtonDown += OnDragAreaMouseDown;

            StackPanel leftGroup = new StackPanel();
            leftGroup.Orientation = Orientation.Horizontal;
            leftGroup.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(leftGroup, Dock.Left);

            _statusDot = new Ellipse();
            _statusDot.Width = 8;
            _statusDot.Height = 8;
            _statusDot.Fill = CreateBrush("#38BDF8");
            _statusDot.Margin = new Thickness(0, 0, 6, 0);
            _statusDot.VerticalAlignment = VerticalAlignment.Center;
            leftGroup.Children.Add(_statusDot);

            _titleText = new TextBlock();
            _titleText.Text = "AI Quota";
            _titleText.FontFamily = new FontFamily("Segoe UI");
            _titleText.FontSize = 12;
            _titleText.FontWeight = FontWeights.SemiBold;
            _titleText.Foreground = CreateBrush("#F1F5F9");
            _titleText.VerticalAlignment = VerticalAlignment.Center;
            leftGroup.Children.Add(_titleText);

            _exitDemoBtn = CreatePillActionButton(I18n.T("exit_demo"), "#2A38BDF8", "#7DD3FC");
            _exitDemoBtn.Margin = new Thickness(6, 0, 0, 0);
            _exitDemoBtn.ToolTip = I18n.T("tip_exit_demo");
            _exitDemoBtn.Visibility = Visibility.Collapsed;
            _exitDemoBtn.Click += delegate { ExitDemoMode(); };
            leftGroup.Children.Add(_exitDemoBtn);

            _updateBadgeBtn = CreatePillActionButton("↑", "#2A34D399", "#6EE7B7");
            _updateBadgeBtn.Margin = new Thickness(5, 0, 0, 0);
            _updateBadgeBtn.Visibility = Visibility.Collapsed;
            _updateBadgeBtn.Click += delegate { OpenUpdatePage(); };
            leftGroup.Children.Add(_updateBadgeBtn);

            header.Children.Add(leftGroup);

            StackPanel btnGroup = new StackPanel();
            btnGroup.Orientation = Orientation.Horizontal;
            btnGroup.HorizontalAlignment = HorizontalAlignment.Right;
            btnGroup.VerticalAlignment = VerticalAlignment.Center;

            _lrBtn = CreateIconButton("⇄", I18n.T("tip_lr"));
            _lrBtn.Click += delegate { ToggleLeftRight(); };
            btnGroup.Children.Add(_lrBtn);

            _tbBtn = CreateIconButton("⇕", I18n.T("tip_tb"));
            _tbBtn.Click += delegate { ToggleTopBottom(); };
            btnGroup.Children.Add(_tbBtn);

            _refreshBtn = CreateIconButton("↻", I18n.T("tip_refresh"));
            _refreshBtn.Click += delegate { RaiseRefreshRequested(); };
            btnGroup.Children.Add(_refreshBtn);

            _compactToggleBtn = CreateIconButton("▸", I18n.T("tip_compact"));
            _compactToggleBtn.Click += delegate { ToggleCompactMode(); };
            btnGroup.Children.Add(_compactToggleBtn);

            _hideBtn = CreateIconButton("×", I18n.T("tip_hide"));
            _hideBtn.Click += delegate { Hide(); };
            btnGroup.Children.Add(_hideBtn);

            header.Children.Add(btnGroup);
            return header;
        }

        private StackPanel BuildTabsBar()
        {
            StackPanel bar = new StackPanel();
            bar.Orientation = Orientation.Horizontal;
            bar.Margin = new Thickness(0, 6, 0, 0);

            AddTabPill(bar, "All", I18n.T("tab_all"), null);
            AddTabPill(bar, "Antigravity", "AGY", "#38BDF8");
            AddTabPill(bar, "Claude", "Claude", "#F59E0B");
            AddTabPill(bar, "Codex", "Codex", "#10B981");

            UpdateTabHighlight();
            return bar;
        }

        private void AddTabPill(StackPanel bar, string key, string label, string dotHex)
        {
            Border bd = new Border();
            bd.CornerRadius = new CornerRadius(6);
            bd.Padding = new Thickness(7, 3, 7, 3);
            bd.Margin = new Thickness(0, 0, 4, 0);
            bd.Cursor = Cursors.Hand;
            bd.Background = Brushes.Transparent;

            StackPanel inner = new StackPanel();
            inner.Orientation = Orientation.Horizontal;
            inner.VerticalAlignment = VerticalAlignment.Center;

            if (!string.IsNullOrEmpty(dotHex))
            {
                Ellipse dot = new Ellipse();
                dot.Width = 6;
                dot.Height = 6;
                dot.Fill = CreateBrush(dotHex);
                dot.Margin = new Thickness(0, 0, 4, 0);
                dot.VerticalAlignment = VerticalAlignment.Center;
                inner.Children.Add(dot);
            }

            TextBlock txt = new TextBlock();
            txt.Text = label;
            txt.FontFamily = new FontFamily("Segoe UI");
            txt.FontSize = 10.5;
            txt.FontWeight = FontWeights.SemiBold;
            txt.Foreground = CreateBrush("#94A3B8");
            txt.VerticalAlignment = VerticalAlignment.Center;
            inner.Children.Add(txt);

            bd.Child = inner;
            bd.MouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e)
            {
                SelectTab(key);
                e.Handled = true;
            };

            _tabBorders[key] = bd;
            _tabLabels[key] = txt;
            bar.Children.Add(bd);
        }

        public void SelectTab(string tabKey)
        {
            if (string.IsNullOrEmpty(tabKey)) tabKey = "All";
            _settings.ActiveTab = tabKey;
            _settings.Save();
            UpdateTabHighlight();
            RenderBody();
            RaiseSettingsChanged();
        }

        private bool IsTabEnabled(string tabKey)
        {
            if (_settings.DemoMode) return true;
            if (string.Equals(tabKey, "Antigravity", StringComparison.OrdinalIgnoreCase)) return _settings.EnableAntigravity;
            if (string.Equals(tabKey, "Claude", StringComparison.OrdinalIgnoreCase)) return _settings.EnableClaude;
            if (string.Equals(tabKey, "Codex", StringComparison.OrdinalIgnoreCase)) return _settings.EnableCodex;
            return true;
        }

        private void UpdateTabHighlight()
        {
            string active = IsTabEnabled(_settings.ActiveTab) ? _settings.ActiveTab : "All";
            foreach (KeyValuePair<string, Border> kv in _tabBorders)
            {
                bool enabled = IsTabEnabled(kv.Key);
                kv.Value.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
                bool isSelected = enabled && string.Equals(kv.Key, active, StringComparison.OrdinalIgnoreCase);
                kv.Value.Background = isSelected ? CreateBrush("#22FFFFFF") : CreateBrush("#0DFFFFFF");
                TextBlock lbl = _tabLabels[kv.Key];
                lbl.Foreground = isSelected ? CreateBrush("#F8FAFC") : CreateBrush("#94A3B8");
            }
        }

        private DockPanel BuildFooterBar()
        {
            DockPanel footer = new DockPanel();
            footer.Margin = new Thickness(0, 6, 0, 0);
            footer.LastChildFill = true;

            StackPanel leftPanel = new StackPanel();
            leftPanel.Orientation = Orientation.Horizontal;
            leftPanel.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(leftPanel, Dock.Left);

            _footerLeftText = new TextBlock();
            _footerLeftText.FontFamily = new FontFamily("Segoe UI");
            _footerLeftText.FontSize = 10;
            _footerLeftText.Foreground = CreateBrush("#94A3B8");
            _footerLeftText.Text = I18n.T("loading");
            _footerLeftText.VerticalAlignment = VerticalAlignment.Center;
            leftPanel.Children.Add(_footerLeftText);

            _footerDemoBtn = CreatePillActionButton(I18n.T("try_demo"), "#1EFFFFFF", "#CBD5E1");
            _footerDemoBtn.Margin = new Thickness(6, 0, 0, 0);
            _footerDemoBtn.Visibility = Visibility.Collapsed;
            _footerDemoBtn.Click += delegate { EnableDemoMode(); };
            leftPanel.Children.Add(_footerDemoBtn);

            footer.Children.Add(leftPanel);

            _footerRightText = new TextBlock();
            _footerRightText.FontFamily = new FontFamily("Segoe UI");
            _footerRightText.FontSize = 10;
            _footerRightText.Foreground = CreateBrush("#64748B");
            _footerRightText.HorizontalAlignment = HorizontalAlignment.Right;
            _footerRightText.VerticalAlignment = VerticalAlignment.Center;
            _footerRightText.TextTrimming = TextTrimming.CharacterEllipsis;
            _footerRightText.Margin = new Thickness(8, 0, 0, 0);
            footer.Children.Add(_footerRightText);

            return footer;
        }

        private StackPanel BuildCompactPill()
        {
            StackPanel pill = new StackPanel();
            pill.Orientation = Orientation.Horizontal;
            pill.VerticalAlignment = VerticalAlignment.Center;
            pill.Background = Brushes.Transparent;
            pill.Cursor = Cursors.SizeAll;
            pill.MouseLeftButtonDown += OnDragAreaMouseDown;

            _pillSummaryPanel = new StackPanel();
            _pillSummaryPanel.Orientation = Orientation.Horizontal;
            _pillSummaryPanel.VerticalAlignment = VerticalAlignment.Center;
            pill.Children.Add(_pillSummaryPanel);

            TextBlock placeholder = new TextBlock();
            placeholder.Text = "AI Quota --%";
            placeholder.FontFamily = new FontFamily("Segoe UI");
            placeholder.FontSize = 11.5;
            placeholder.FontWeight = FontWeights.SemiBold;
            placeholder.Foreground = CreateBrush("#CBD5E1");
            placeholder.Margin = new Thickness(0, 0, 6, 0);
            _pillSummaryPanel.Children.Add(placeholder);

            _pillExitDemoBtn = CreatePillActionButton(I18n.T("demo_chip"), "#2A38BDF8", "#7DD3FC");
            _pillExitDemoBtn.Margin = new Thickness(0, 0, 4, 0);
            _pillExitDemoBtn.ToolTip = I18n.T("tip_exit_demo");
            _pillExitDemoBtn.Visibility = Visibility.Collapsed;
            _pillExitDemoBtn.Click += delegate { ExitDemoMode(); };
            pill.Children.Add(_pillExitDemoBtn);

            _pillLrBtn = CreateIconButton("⇄", I18n.T("tip_lr"));
            _pillLrBtn.Click += delegate { ToggleLeftRight(); };
            pill.Children.Add(_pillLrBtn);

            _pillExpandBtn = CreateIconButton("▾", I18n.T("tip_expand"));
            _pillExpandBtn.Click += delegate { ToggleCompactMode(); };
            pill.Children.Add(_pillExpandBtn);

            return pill;
        }

        private void OnDragAreaMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                ToggleCompactMode();
                e.Handled = true;
                return;
            }

            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try
                {
                    DragMove();
                    _settings.Corner = "Custom";
                    _settings.CustomLeft = Left;
                    _settings.CustomTop = Top;
                    _settings.Save();
                    RaiseSettingsChanged();
                }
                catch
                {
                    // Ignore drag release errors
                }
            }
        }

        public void SetLoading(bool loading)
        {
            _isLoading = loading;
            if (loading)
            {
                _statusDot.Fill = CreateBrush("#38BDF8");
                _footerLeftText.Text = I18n.T("updating");
            }
        }

        public void SetLanguage(string code)
        {
            I18n.SetLanguage(code);
            _settings.Language = I18n.CurrentLanguage;
            _settings.Save();
            ApplyLanguage();
            RaiseSettingsChanged();
        }

        public void ApplyLanguage()
        {
            _exitDemoBtn.Content = I18n.T("exit_demo");
            _exitDemoBtn.ToolTip = I18n.T("tip_exit_demo");
            _pillExitDemoBtn.Content = I18n.T("demo_chip");
            _pillExitDemoBtn.ToolTip = I18n.T("tip_exit_demo");
            _footerDemoBtn.Content = I18n.T("try_demo");

            _lrBtn.ToolTip = I18n.T("tip_lr");
            _tbBtn.ToolTip = I18n.T("tip_tb");
            _refreshBtn.ToolTip = I18n.T("tip_refresh");
            _compactToggleBtn.ToolTip = I18n.T("tip_compact");
            _hideBtn.ToolTip = I18n.T("tip_hide");
            _pillLrBtn.ToolTip = I18n.T("tip_lr");
            _pillExpandBtn.ToolTip = I18n.T("tip_expand");

            if (_tabLabels.ContainsKey("All"))
            {
                _tabLabels["All"].Text = I18n.T("tab_all");
            }

            if (_snapshot != null)
            {
                UpdateSnapshot(_snapshot);
            }
            else
            {
                _footerLeftText.Text = _isLoading ? I18n.T("updating") : I18n.T("loading");
                RenderBody();
                RenderCompactPill();
            }
        }

        public void UpdateSnapshot(MultiQuotaSnapshot snapshot)
        {
            _snapshot = snapshot;
            _isLoading = false;

            _exitDemoBtn.Visibility = _settings.DemoMode ? Visibility.Visible : Visibility.Collapsed;
            _pillExitDemoBtn.Visibility = _settings.DemoMode ? Visibility.Visible : Visibility.Collapsed;

            RenderBody();
            RenderCompactPill();
            UpdateHeaderAndFooter();
        }

        private void UpdateHeaderAndFooter()
        {
            if (_snapshot == null)
            {
                _statusDot.Fill = CreateBrush("#38BDF8");
                _footerLeftText.Text = I18n.T("loading");
                _footerRightText.Text = string.Empty;
                _footerDemoBtn.Visibility = Visibility.Collapsed;
                return;
            }

            if (_settings.DemoMode)
            {
                _statusDot.Fill = CreateBrush("#38BDF8");
                _titleText.Text = "AI Quota";
                _footerLeftText.Text = I18n.T("demo_mode_label");
                _footerRightText.Text = I18n.T("demo_sources");
                _footerDemoBtn.Visibility = Visibility.Collapsed;
                return;
            }

            double? worst = _snapshot.GetWorstFraction();
            if (worst.HasValue)
            {
                _statusDot.Fill = GetHealthBrush(worst.Value);
                _footerDemoBtn.Visibility = Visibility.Collapsed;
            }
            else
            {
                _statusDot.Fill = CreateBrush("#F59E0B");
                _footerDemoBtn.Visibility = Visibility.Visible;
            }

            _titleText.Text = "AI Quota";
            _footerLeftText.Text = I18n.Tf("updated_at", _snapshot.FetchedAtUtc.ToLocalTime().ToString("HH:mm"));
            int okCount = _snapshot.CountOkProviders();
            _footerRightText.Text = okCount > 0 ? I18n.Tf("active_sources", okCount) : I18n.T("no_data");
        }

        private void RenderBody()
        {
            _bucketRows.Clear();
            _bodyPanel.Children.Clear();

            if (_showStatsView)
            {
                RenderStatsBody();
                return;
            }

            if (_snapshot == null || _snapshot.Providers.Count == 0)
            {
                TextBlock empty = new TextBlock();
                empty.Text = I18n.T("checking_sources");
                empty.FontFamily = new FontFamily("Segoe UI");
                empty.FontSize = 11;
                empty.Foreground = CreateBrush("#94A3B8");
                _bodyPanel.Children.Add(empty);
                return;
            }

            List<ProviderSnapshot> visibleProviders = GetVisibleProvidersForTab();
            if (visibleProviders.Count == 0)
            {
                TextBlock none = new TextBlock();
                none.Text = I18n.T("provider_disabled");
                none.FontFamily = new FontFamily("Segoe UI");
                none.FontSize = 11;
                none.Foreground = CreateBrush("#94A3B8");
                _bodyPanel.Children.Add(none);
                return;
            }

            string effectiveTab = IsTabEnabled(_settings.ActiveTab) ? _settings.ActiveTab : "All";
            bool isAllTab = string.Equals(effectiveTab, "All", StringComparison.OrdinalIgnoreCase);
            for (int i = 0; i < visibleProviders.Count; i++)
            {
                AddProviderCard(visibleProviders[i], i > 0, isAllTab);
            }
        }

        private List<ProviderSnapshot> GetVisibleProvidersForTab()
        {
            List<ProviderSnapshot> list = new List<ProviderSnapshot>();
            string tab = IsTabEnabled(_settings.ActiveTab) ? _settings.ActiveTab : "All";

            for (int i = 0; i < _snapshot.Providers.Count; i++)
            {
                ProviderSnapshot p = _snapshot.Providers[i];
                if (string.Equals(tab, "All", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(tab, p.DisplayName, StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(p);
                }
            }
            return list;
        }

        private void AddProviderCard(ProviderSnapshot p, bool addTopMargin, bool compactSpacing)
        {
            Border card = new Border();
            card.CornerRadius = new CornerRadius(8);
            card.Background = CreateBrush("#12FFFFFF");
            card.BorderBrush = CreateBrush("#1AFFFFFF");
            card.BorderThickness = new Thickness(1);
            card.Padding = new Thickness(8, 6, 8, 6);
            if (addTopMargin)
            {
                card.Margin = new Thickness(0, 6, 0, 0);
            }

            StackPanel content = new StackPanel();

            // Provider Header
            DockPanel header = new DockPanel();
            header.LastChildFill = true;

            StackPanel left = new StackPanel();
            left.Orientation = Orientation.Horizontal;
            left.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(left, Dock.Left);

            Ellipse dot = new Ellipse();
            dot.Width = 7;
            dot.Height = 7;
            dot.Fill = CreateBrush(p.AccentHex);
            dot.Margin = new Thickness(0, 0, 5, 0);
            dot.VerticalAlignment = VerticalAlignment.Center;
            left.Children.Add(dot);

            TextBlock name = new TextBlock();
            name.Text = p.DisplayName;
            name.FontFamily = new FontFamily("Segoe UI");
            name.FontSize = 11.5;
            name.FontWeight = FontWeights.SemiBold;
            name.Foreground = CreateBrush("#F1F5F9");
            left.Children.Add(name);

            header.Children.Add(left);

            TextBlock meta = new TextBlock();
            meta.FontFamily = new FontFamily("Segoe UI");
            meta.FontSize = 10;
            meta.Foreground = CreateBrush("#94A3B8");
            meta.HorizontalAlignment = HorizontalAlignment.Right;
            meta.VerticalAlignment = VerticalAlignment.Center;
            meta.TextTrimming = TextTrimming.CharacterEllipsis;
            meta.Margin = new Thickness(6, 0, 0, 0);
            meta.Text = p.Status == ProviderStatus.Ok
                ? (!string.IsNullOrEmpty(p.Plan) ? p.Plan : p.Source)
                : GetStatusBadgeText(p.Status);
            header.Children.Add(meta);

            content.Children.Add(header);

            if (p.Status == ProviderStatus.Ok && p.Buckets.Count > 0)
            {
                List<QuotaBucket> displayBuckets = new List<QuotaBucket>();
                for (int i = 0; i < p.Buckets.Count; i++)
                {
                    QuotaBucket cand = p.Buckets[i];
                    if (p.Provider == ProviderId.Antigravity && !_settings.ShowAntigravity3P && cand.IsThirdPartyBucket())
                    {
                        continue;
                    }
                    displayBuckets.Add(cand);
                }
                if (displayBuckets.Count == 0)
                {
                    displayBuckets.AddRange(p.Buckets);
                }
                int maxBuckets = compactSpacing ? Math.Min(displayBuckets.Count, 2) : displayBuckets.Count;
                for (int i = 0; i < maxBuckets; i++)
                {
                    AddBucketRow(content, displayBuckets[i], i == 0 ? 5 : 4, p.Provider, _settings.DemoMode);
                }
            }
            else
            {
                TextBlock msg = new TextBlock();
                msg.Text = p.GetLocalizedMessage();
                msg.FontFamily = new FontFamily("Segoe UI");
                msg.FontSize = 10.5;
                msg.Foreground = CreateBrush("#CBD5E1");
                msg.TextWrapping = TextWrapping.Wrap;
                msg.Margin = new Thickness(0, 4, 0, 0);
                content.Children.Add(msg);

                StackPanel actions = BuildProviderActionButtons(p);
                if (actions.Children.Count > 0)
                {
                    actions.Margin = new Thickness(0, 5, 0, 0);
                    content.Children.Add(actions);
                }
            }

            card.Child = content;
            _bodyPanel.Children.Add(card);
        }

        private StackPanel BuildProviderActionButtons(ProviderSnapshot p)
        {
            StackPanel actions = new StackPanel();
            actions.Orientation = Orientation.Horizontal;

            if (p.Provider == ProviderId.Antigravity)
            {
                if (p.Status == ProviderStatus.NotInstalled)
                {
                    Button installBtn = CreatePillActionButton(I18n.T("btn_install_agy"), "#38BDF8", "#0F172A");
                    installBtn.Click += delegate { AntigravityProvider.LaunchInstallTerminal(); };
                    actions.Children.Add(installBtn);
                }
                else if (p.Status == ProviderStatus.NeedsSetup)
                {
                    Button loginBtn = CreatePillActionButton(I18n.T("btn_login_agy"), "#38BDF8", "#0F172A");
                    loginBtn.Click += delegate
                    {
                        string exe = AntigravityProvider.FindExecutable(_settings);
                        AntigravityProvider.LaunchLoginTerminal(exe);
                    };
                    actions.Children.Add(loginBtn);
                }
            }
            else if (p.Provider == ProviderId.Claude)
            {
                if (p.Status == ProviderStatus.NeedsSetup)
                {
                    Button connectBtn = CreatePillActionButton(I18n.T("btn_connect_claude"), "#F59E0B", "#0F172A");
                    connectBtn.Click += delegate
                    {
                        string msg;
                        ClaudeProvider.ConfigureStatusLineBridge(out msg);
                        RaiseRefreshRequested();
                    };
                    actions.Children.Add(connectBtn);
                }

                if (!ClaudeProvider.HasOAuthCredentials() && !string.IsNullOrEmpty(ClaudeProvider.FindClaudeExecutable()))
                {
                    Button loginClaudeBtn = CreatePillActionButton(I18n.T("btn_login_claude"), "#F59E0B", "#0F172A");
                    loginClaudeBtn.Margin = new Thickness(actions.Children.Count > 0 ? 5 : 0, 0, 0, 0);
                    loginClaudeBtn.Click += delegate
                    {
                        ClaudeProvider.LaunchOAuthLoginTerminal();
                    };
                    actions.Children.Add(loginClaudeBtn);
                }
            }

            Button retryBtn = CreatePillActionButton(I18n.T("btn_retry"), "#22FFFFFF", "#E2E8F0");
            retryBtn.Margin = new Thickness(actions.Children.Count > 0 ? 5 : 0, 0, 0, 0);
            retryBtn.Click += delegate { RaiseRefreshRequested(); };
            actions.Children.Add(retryBtn);

            return actions;
        }

        private void AddBucketRow(StackPanel container, QuotaBucket bucket, double topMargin, ProviderId providerId, bool isDemo)
        {
            StackPanel row = new StackPanel();
            row.Margin = new Thickness(0, topMargin, 0, 0);

            DockPanel top = new DockPanel();
            top.LastChildFill = true;

            TextBlock nameText = new TextBlock();
            nameText.Text = I18n.LocalizeBucketLabel(bucket);
            nameText.FontFamily = new FontFamily("Segoe UI");
            nameText.FontSize = 11;
            nameText.Foreground = CreateBrush("#CBD5E1");
            DockPanel.SetDock(nameText, Dock.Left);
            top.Children.Add(nameText);

            Brush healthBrush = GetHealthBrush(bucket.RemainingFraction);

            StackPanel rightGroup = new StackPanel();
            rightGroup.Orientation = Orientation.Horizontal;
            rightGroup.HorizontalAlignment = HorizontalAlignment.Right;
            rightGroup.VerticalAlignment = VerticalAlignment.Center;

            if (_settings.ShowSparklines)
            {
                string key = HistoryStore.MakeBucketKey(providerId, bucket.Id);
                List<int> pts = isDemo
                    ? HistoryStore.GetDemoSparkline(key)
                    : (_history != null ? _history.GetSparklinePoints(key, 18) : null);
                if (pts != null && pts.Count >= 2)
                {
                    rightGroup.Children.Add(BuildSparklineElement(pts, healthBrush));
                }
            }

            TextBlock pctText = new TextBlock();
            pctText.Text = string.Format("{0}%", bucket.Percent);
            pctText.FontFamily = new FontFamily("Segoe UI");
            pctText.FontSize = 11.5;
            pctText.FontWeight = FontWeights.Bold;
            pctText.Foreground = healthBrush;
            pctText.VerticalAlignment = VerticalAlignment.Center;
            rightGroup.Children.Add(pctText);

            top.Children.Add(rightGroup);
            row.Children.Add(top);

            Grid barHost = new Grid();
            barHost.Height = 4.5;
            barHost.Margin = new Thickness(0, 2.5, 0, 1.5);

            Border track = new Border();
            track.CornerRadius = new CornerRadius(2.25);
            track.Background = CreateBrush("#22FFFFFF");
            barHost.Children.Add(track);

            Border fill = new Border();
            fill.CornerRadius = new CornerRadius(2.25);
            fill.Background = healthBrush;
            fill.HorizontalAlignment = HorizontalAlignment.Left;
            double barMaxWidth = ExpandedWidth - 38.0;
            fill.Width = Math.Max(bucket.Percent > 0 ? 4.0 : 0.0, barMaxWidth * bucket.RemainingFraction);
            barHost.Children.Add(fill);

            row.Children.Add(barHost);

            TextBlock resetText = new TextBlock();
            resetText.FontFamily = new FontFamily("Segoe UI");
            resetText.FontSize = 9.5;
            resetText.Foreground = CreateBrush("#94A3B8");
            resetText.Text = FormatBucketSubtext(bucket, DateTime.UtcNow, providerId, isDemo, _history);
            row.Children.Add(resetText);

            container.Children.Add(row);

            BucketRowRef rowRef = new BucketRowRef();
            rowRef.Bucket = bucket;
            rowRef.ResetTextBlock = resetText;
            rowRef.ProviderId = providerId;
            rowRef.IsDemo = isDemo;
            _bucketRows.Add(rowRef);
        }

        private static Polyline BuildSparklineElement(List<int> pts, Brush stroke)
        {
            const double w = 36.0;
            const double h = 10.0;
            Polyline poly = new Polyline();
            poly.Width = w;
            poly.Height = h;
            poly.Stroke = stroke;
            poly.StrokeThickness = 1.3;
            poly.StrokeLineJoin = PenLineJoin.Round;
            poly.Margin = new Thickness(0, 0, 5, 0);
            poly.VerticalAlignment = VerticalAlignment.Center;
            PointCollection col = new PointCollection();
            for (int i = 0; i < pts.Count; i++)
            {
                double x = ((double)i / (pts.Count - 1)) * w;
                double clamped = Math.Max(0, Math.Min(100, pts[i]));
                double y = h - 1.0 - ((clamped / 100.0) * (h - 2.0));
                col.Add(new Point(x, y));
            }
            poly.Points = col;
            return poly;
        }

        private void RenderStatsBody()
        {
            Border card = new Border();
            card.CornerRadius = new CornerRadius(8);
            card.Background = CreateBrush("#12FFFFFF");
            card.BorderBrush = CreateBrush("#1AFFFFFF");
            card.BorderThickness = new Thickness(1);
            card.Padding = new Thickness(9, 8, 9, 8);

            StackPanel col = new StackPanel();
            TextBlock head = new TextBlock();
            head.Text = I18n.T("stats_title");
            head.FontFamily = new FontFamily("Segoe UI");
            head.FontSize = 11.5;
            head.FontWeight = FontWeights.SemiBold;
            head.Foreground = CreateBrush("#F1F5F9");
            col.Children.Add(head);

            WeeklySummary summary = _history != null ? _history.GetWeeklySummary(DateTime.UtcNow) : new WeeklySummary();
            if (summary.ConsumedByProvider.Count == 0 && summary.PeakLocalHour < 0)
            {
                TextBlock empty = new TextBlock();
                empty.Text = I18n.T("stats_no_history");
                empty.FontFamily = new FontFamily("Segoe UI");
                empty.FontSize = 10.5;
                empty.Foreground = CreateBrush("#94A3B8");
                empty.TextWrapping = TextWrapping.Wrap;
                empty.Margin = new Thickness(0, 6, 0, 0);
                col.Children.Add(empty);
            }
            else
            {
                if (summary.PeakLocalHour >= 0)
                {
                    TextBlock peak = new TextBlock();
                    peak.Text = I18n.Tf("stats_peak_hour", summary.PeakLocalHour.ToString("00"));
                    peak.FontFamily = new FontFamily("Segoe UI");
                    peak.FontSize = 10.5;
                    peak.Foreground = CreateBrush("#7DD3FC");
                    peak.Margin = new Thickness(0, 5, 0, 2);
                    col.Children.Add(peak);
                }

                foreach (KeyValuePair<string, int> kv in summary.ConsumedByProvider)
                {
                    TextBlock row = new TextBlock();
                    row.Text = I18n.Tf("stats_weekly_used", kv.Key, kv.Value);
                    row.FontFamily = new FontFamily("Segoe UI");
                    row.FontSize = 10.5;
                    row.Foreground = CreateBrush("#CBD5E1");
                    row.Margin = new Thickness(0, 3, 0, 0);
                    col.Children.Add(row);
                }
            }

            Button backBtn = CreatePillActionButton(I18n.T("stats_close"), "#2A38BDF8", "#7DD3FC");
            backBtn.HorizontalAlignment = HorizontalAlignment.Left;
            backBtn.Margin = new Thickness(0, 8, 0, 0);
            backBtn.Click += delegate
            {
                _showStatsView = false;
                RenderBody();
            };
            col.Children.Add(backBtn);

            card.Child = col;
            _bodyPanel.Children.Add(card);
        }

        private void RenderCompactPill()
        {
            _pillSummaryPanel.Children.Clear();
            if (_snapshot == null || _snapshot.Providers.Count == 0)
            {
                TextBlock loading = new TextBlock();
                loading.Text = "AI Quota ...";
                loading.FontFamily = new FontFamily("Segoe UI");
                loading.FontSize = 11.5;
                loading.FontWeight = FontWeights.SemiBold;
                loading.Foreground = CreateBrush("#CBD5E1");
                loading.Margin = new Thickness(0, 0, 6, 0);
                _pillSummaryPanel.Children.Add(loading);
                return;
            }

            int shown = 0;
            for (int i = 0; i < _snapshot.Providers.Count; i++)
            {
                ProviderSnapshot p = _snapshot.Providers[i];
                if (p.Status != ProviderStatus.Ok) continue;
                List<QuotaBucket> compactBuckets = p.GetCompactBuckets();
                if (compactBuckets.Count == 0) continue;

                if (shown > 0)
                {
                    TextBlock sep = new TextBlock();
                    sep.Text = "·";
                    sep.FontFamily = new FontFamily("Segoe UI");
                    sep.FontSize = 11.5;
                    sep.Foreground = CreateBrush("#475569");
                    sep.Margin = new Thickness(4, 0, 4, 0);
                    sep.VerticalAlignment = VerticalAlignment.Center;
                    _pillSummaryPanel.Children.Add(sep);
                }

                Ellipse dot = new Ellipse();
                dot.Width = 7;
                dot.Height = 7;
                dot.Fill = CreateBrush(p.AccentHex);
                dot.Margin = new Thickness(0, 0, 4, 0);
                dot.VerticalAlignment = VerticalAlignment.Center;
                _pillSummaryPanel.Children.Add(dot);

                TextBlock code = new TextBlock();
                code.Text = p.ShortCode;
                code.FontFamily = new FontFamily("Segoe UI");
                code.FontSize = 11;
                code.FontWeight = FontWeights.SemiBold;
                code.Foreground = CreateBrush("#CBD5E1");
                code.Margin = new Thickness(0, 0, 3, 0);
                code.VerticalAlignment = VerticalAlignment.Center;
                _pillSummaryPanel.Children.Add(code);

                for (int j = 0; j < compactBuckets.Count; j++)
                {
                    QuotaBucket b = compactBuckets[j];
                    TextBlock pct = new TextBlock();
                    pct.Text = string.Format("{0}%", b.Percent);
                    pct.ToolTip = string.Format("{0}: {1}%", I18n.LocalizeBucketLabel(b), b.Percent);
                    pct.FontFamily = new FontFamily("Segoe UI");
                    pct.FontSize = 11.5;
                    pct.FontWeight = FontWeights.Bold;
                    pct.Foreground = GetHealthBrush(b.RemainingFraction);
                    pct.Margin = new Thickness(j > 0 ? 4 : 0, 0, 0, 0);
                    pct.VerticalAlignment = VerticalAlignment.Center;
                    _pillSummaryPanel.Children.Add(pct);
                }

                shown++;
            }

            if (shown == 0)
            {
                Ellipse dot = new Ellipse();
                dot.Width = 7;
                dot.Height = 7;
                dot.Fill = CreateBrush("#F59E0B");
                dot.Margin = new Thickness(0, 0, 5, 0);
                dot.VerticalAlignment = VerticalAlignment.Center;
                _pillSummaryPanel.Children.Add(dot);

                TextBlock setup = new TextBlock();
                setup.Text = I18n.T("setup_pill");
                setup.FontFamily = new FontFamily("Segoe UI");
                setup.FontSize = 11.5;
                setup.FontWeight = FontWeights.SemiBold;
                setup.Foreground = CreateBrush("#FBBF24");
                setup.VerticalAlignment = VerticalAlignment.Center;
                _pillSummaryPanel.Children.Add(setup);
            }

            // Add right padding before action buttons
            FrameworkElement last = _pillSummaryPanel.Children[_pillSummaryPanel.Children.Count - 1] as FrameworkElement;
            if (last != null)
            {
                last.Margin = new Thickness(last.Margin.Left, last.Margin.Top, 6, last.Margin.Bottom);
            }
        }

        private static string FormatBucketSubtext(QuotaBucket bucket, DateTime utcNow, ProviderId providerId, bool isDemo, HistoryStore history)
        {
            string countdown = bucket.GetResetCountdownText(utcNow);
            string resetDue = I18n.T("reset_due");
            string resetPart = countdown == "—"
                ? I18n.T("cycle_unknown")
                : (countdown == resetDue ? countdown : I18n.Tf("reset_in", countdown));

            string sub = resetPart;
            if (!isDemo && history != null)
            {
                string key = HistoryStore.MakeBucketKey(providerId, bucket.Id);
                TimeSpan? eta = history.EstimateTimeToEmpty(key, utcNow);
                if (eta.HasValue)
                {
                    sub = string.Format("{0} · {1}", sub, I18n.Tf("eta_left", I18n.FormatCountdown(eta.Value)));
                }
            }
            if (!string.IsNullOrEmpty(bucket.ExtraNote))
            {
                sub = string.Format("{0} · {1}", sub, bucket.ExtraNote);
            }
            return sub;
        }

        private static string GetStatusBadgeText(ProviderStatus status)
        {
            if (status == ProviderStatus.NotInstalled) return I18n.T("status_not_installed");
            if (status == ProviderStatus.NeedsSetup) return I18n.T("status_needs_setup");
            if (status == ProviderStatus.WaitingForData) return I18n.T("status_waiting");
            if (status == ProviderStatus.Error) return I18n.T("status_error");
            return string.Empty;
        }

        public void TickCountdowns()
        {
            if (_isLoading || _bucketRows.Count == 0) return;
            DateTime nowUtc = DateTime.UtcNow;
            for (int i = 0; i < _bucketRows.Count; i++)
            {
                BucketRowRef row = _bucketRows[i];
                row.ResetTextBlock.Text = FormatBucketSubtext(row.Bucket, nowUtc, row.ProviderId, row.IsDemo, _history);
            }
        }

        public void ApplySettingsToVisuals()
        {
            ApplyClickThroughStyle();
            _exitDemoBtn.Visibility = _settings.DemoMode ? Visibility.Visible : Visibility.Collapsed;
            _pillExitDemoBtn.Visibility = _settings.DemoMode ? Visibility.Visible : Visibility.Collapsed;
            UpdateTabHighlight();

            if (_settings.CompactMode)
            {
                _expandedRoot.Visibility = Visibility.Collapsed;
                _compactRoot.Visibility = Visibility.Visible;
            }
            else
            {
                _expandedRoot.Visibility = Visibility.Visible;
                _compactRoot.Visibility = Visibility.Collapsed;
            }
            UpdateLayout();
        }

        public void ToggleCompactMode()
        {
            SetCompactMode(!_settings.CompactMode);
        }

        public void SetCompactMode(bool compact)
        {
            _settings.CompactMode = compact;
            ApplySettingsToVisuals();
            _settings.Save();
            if (!string.Equals(_settings.Corner, "Custom", StringComparison.OrdinalIgnoreCase))
            {
                SnapToCorner(_settings.Corner, false);
            }
            RaiseSettingsChanged();
        }

        public void EnableDemoMode()
        {
            _settings.DemoMode = true;
            _settings.Save();
            ApplySettingsToVisuals();
            RaiseSettingsChanged();
            RaiseRefreshRequested();
        }

        public void ExitDemoMode()
        {
            _settings.DemoMode = false;
            _settings.Save();
            ApplySettingsToVisuals();
            RaiseSettingsChanged();
            RaiseRefreshRequested();
        }

        public void ToggleLeftRight()
        {
            string current = _settings.Corner;
            string next = "TopLeft";
            if (current == "TopRight") next = "TopLeft";
            else if (current == "TopLeft") next = "TopRight";
            else if (current == "BottomRight") next = "BottomLeft";
            else if (current == "BottomLeft") next = "BottomRight";
            else
            {
                Rect wa = SystemParameters.WorkArea;
                bool currentlyRight = (Left + ActualWidth / 2.0) >= (wa.Left + wa.Width / 2.0);
                bool currentlyBottom = (Top + ActualHeight / 2.0) >= (wa.Top + wa.Height / 2.0);
                if (currentlyRight) next = currentlyBottom ? "BottomLeft" : "TopLeft";
                else next = currentlyBottom ? "BottomRight" : "TopRight";
            }
            SnapToCorner(next, true);
        }

        public void ToggleTopBottom()
        {
            string current = _settings.Corner;
            string next = "BottomRight";
            if (current == "TopRight") next = "BottomRight";
            else if (current == "BottomRight") next = "TopRight";
            else if (current == "TopLeft") next = "BottomLeft";
            else if (current == "BottomLeft") next = "TopLeft";
            else
            {
                Rect wa = SystemParameters.WorkArea;
                bool currentlyRight = (Left + ActualWidth / 2.0) >= (wa.Left + wa.Width / 2.0);
                bool currentlyBottom = (Top + ActualHeight / 2.0) >= (wa.Top + wa.Height / 2.0);
                if (currentlyBottom) next = currentlyRight ? "TopRight" : "TopLeft";
                else next = currentlyRight ? "BottomRight" : "BottomLeft";
            }
            SnapToCorner(next, true);
        }

        public void SnapToCorner(string corner, bool persist)
        {
            if (string.IsNullOrEmpty(corner)) corner = "TopRight";
            UpdateLayout();

            Rect workArea = SystemParameters.WorkArea;
            double width = ActualWidth > 0 ? ActualWidth : (_settings.CompactMode ? 180.0 : ExpandedWidth + 22.0);
            double height = ActualHeight > 0 ? ActualHeight : (_settings.CompactMode ? 36.0 : 240.0);

            if (string.Equals(corner, "TopLeft", StringComparison.OrdinalIgnoreCase))
            {
                Left = workArea.Left + ScreenMargin;
                Top = workArea.Top + ScreenMargin;
            }
            else if (string.Equals(corner, "BottomRight", StringComparison.OrdinalIgnoreCase))
            {
                Left = workArea.Right - width - ScreenMargin;
                Top = workArea.Bottom - height - ScreenMargin;
            }
            else if (string.Equals(corner, "BottomLeft", StringComparison.OrdinalIgnoreCase))
            {
                Left = workArea.Left + ScreenMargin;
                Top = workArea.Bottom - height - ScreenMargin;
            }
            else
            {
                corner = "TopRight";
                Left = workArea.Right - width - ScreenMargin;
                Top = workArea.Top + ScreenMargin;
            }

            if (persist)
            {
                _settings.Corner = corner;
                _settings.Save();
                RaiseSettingsChanged();
            }
        }

        public void EnsurePositionOnScreen()
        {
            if (string.Equals(_settings.Corner, "Custom", StringComparison.OrdinalIgnoreCase))
            {
                Rect wa = SystemParameters.WorkArea;
                double w = ActualWidth > 0 ? ActualWidth : 280;
                double h = ActualHeight > 0 ? ActualHeight : 220;
                Left = Math.Max(wa.Left, Math.Min(_settings.CustomLeft, wa.Right - w));
                Top = Math.Max(wa.Top, Math.Min(_settings.CustomTop, wa.Bottom - h));
            }
            else
            {
                SnapToCorner(_settings.Corner, false);
            }
        }

        private void OpenContextMenu()
        {
            ContextMenu menu = new ContextMenu();

            MenuItem refreshItem = new MenuItem { Header = I18n.T("menu_refresh") };
            refreshItem.Click += delegate { RaiseRefreshRequested(); };
            menu.Items.Add(refreshItem);

            MenuItem compactItem = new MenuItem
            {
                Header = I18n.T("menu_compact"),
                IsCheckable = true,
                IsChecked = _settings.CompactMode
            };
            compactItem.Click += delegate { ToggleCompactMode(); };
            menu.Items.Add(compactItem);

            MenuItem tabMenu = new MenuItem { Header = I18n.T("menu_tabs") };
            AddTabMenuItem(tabMenu, I18n.T("tab_all"), "All");
            AddTabMenuItem(tabMenu, "Antigravity", "Antigravity");
            AddTabMenuItem(tabMenu, "Claude", "Claude");
            AddTabMenuItem(tabMenu, "Codex", "Codex");
            menu.Items.Add(tabMenu);

            MenuItem providersMenu = new MenuItem { Header = I18n.T("menu_providers") };
            AddProviderToggleItem(providersMenu, "Antigravity (agy)", _settings.EnableAntigravity, delegate(bool val) { _settings.EnableAntigravity = val; });
            AddProviderToggleItem(providersMenu, "Claude Code", _settings.EnableClaude, delegate(bool val) { _settings.EnableClaude = val; });
            AddProviderToggleItem(providersMenu, "Codex CLI", _settings.EnableCodex, delegate(bool val) { _settings.EnableCodex = val; });
            providersMenu.Items.Add(new Separator());
            AddProviderToggleItem(providersMenu, I18n.T("menu_show_3p"), _settings.ShowAntigravity3P, delegate(bool val) { _settings.ShowAntigravity3P = val; });
            menu.Items.Add(providersMenu);

            MenuItem cornerMenu = new MenuItem { Header = I18n.T("menu_corner") };
            AddCornerMenuItem(cornerMenu, I18n.T("corner_tr"), "TopRight");
            AddCornerMenuItem(cornerMenu, I18n.T("corner_tl"), "TopLeft");
            AddCornerMenuItem(cornerMenu, I18n.T("corner_br"), "BottomRight");
            AddCornerMenuItem(cornerMenu, I18n.T("corner_bl"), "BottomLeft");
            menu.Items.Add(cornerMenu);

            MenuItem langMenu = new MenuItem { Header = I18n.T("menu_language") };
            LanguageInfo[] langs = I18n.GetSupportedLanguages();
            for (int i = 0; i < langs.Length; i++)
            {
                string langCode = langs[i].Code;
                MenuItem langItem = new MenuItem
                {
                    Header = langs[i].NativeName,
                    IsCheckable = true,
                    IsChecked = string.Equals(_settings.Language, langCode, StringComparison.OrdinalIgnoreCase)
                };
                langItem.Click += delegate { SetLanguage(langCode); };
                langMenu.Items.Add(langItem);
            }
            menu.Items.Add(langMenu);

            MenuItem intervalMenu = new MenuItem { Header = I18n.T("menu_interval") };
            AddIntervalMenuItem(intervalMenu, I18n.T("int_30s"), 30);
            AddIntervalMenuItem(intervalMenu, I18n.T("int_1m"), 60);
            AddIntervalMenuItem(intervalMenu, I18n.T("int_2m"), 120);
            AddIntervalMenuItem(intervalMenu, I18n.T("int_5m"), 300);
            menu.Items.Add(intervalMenu);

            MenuItem opacityMenu = new MenuItem { Header = I18n.T("menu_opacity") };
            AddOpacityMenuItem(opacityMenu, "100%", 1.0);
            AddOpacityMenuItem(opacityMenu, "92%", 0.92);
            AddOpacityMenuItem(opacityMenu, "80%", 0.80);
            AddOpacityMenuItem(opacityMenu, "65%", 0.65);
            menu.Items.Add(opacityMenu);

            MenuItem onlyAiItem = new MenuItem
            {
                Header = I18n.T("menu_only_ai"),
                IsCheckable = true,
                IsChecked = _settings.OnlyShowWhenAiAppRunning
            };
            onlyAiItem.Click += delegate
            {
                _settings.OnlyShowWhenAiAppRunning = !_settings.OnlyShowWhenAiAppRunning;
                _settings.Save();
                RaiseSettingsChanged();
            };
            menu.Items.Add(onlyAiItem);

            MenuItem demoItem = new MenuItem
            {
                Header = I18n.T("menu_demo"),
                IsCheckable = true,
                IsChecked = _settings.DemoMode
            };
            demoItem.Click += delegate
            {
                if (_settings.DemoMode) ExitDemoMode();
                else EnableDemoMode();
            };
            menu.Items.Add(demoItem);

            bool isMsix = AppSettings.IsRunningAsMsix();
            MenuItem startupItem = new MenuItem
            {
                Header = I18n.T("menu_startup"),
                IsCheckable = !isMsix,
                IsChecked = !isMsix && AppSettings.IsStartupEnabled()
            };
            startupItem.Click += delegate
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
                    RaiseSettingsChanged();
                }
            };
            menu.Items.Add(startupItem);

            menu.Items.Add(new Separator());

            MenuItem alertsItem = new MenuItem
            {
                Header = I18n.T("menu_alerts"),
                IsCheckable = true,
                IsChecked = _settings.EnableAlerts
            };
            alertsItem.Click += delegate
            {
                _settings.EnableAlerts = !_settings.EnableAlerts;
                _settings.Save();
                RaiseSettingsChanged();
            };
            menu.Items.Add(alertsItem);

            MenuItem thresholdMenu = new MenuItem { Header = I18n.T("menu_alert_threshold") };
            AddThresholdMenuItem(thresholdMenu, 10);
            AddThresholdMenuItem(thresholdMenu, 15);
            AddThresholdMenuItem(thresholdMenu, 20);
            AddThresholdMenuItem(thresholdMenu, 30);
            menu.Items.Add(thresholdMenu);

            MenuItem sparkItem = new MenuItem
            {
                Header = I18n.T("menu_sparklines"),
                IsCheckable = true,
                IsChecked = _settings.ShowSparklines
            };
            sparkItem.Click += delegate
            {
                _settings.ShowSparklines = !_settings.ShowSparklines;
                _settings.Save();
                RenderBody();
                RaiseSettingsChanged();
            };
            menu.Items.Add(sparkItem);

            MenuItem statsItem = new MenuItem
            {
                Header = I18n.T("menu_history_stats"),
                IsCheckable = true,
                IsChecked = _showStatsView
            };
            statsItem.Click += delegate
            {
                _showStatsView = !_showStatsView;
                if (_settings.CompactMode && _showStatsView) SetCompactMode(false);
                RenderBody();
            };
            menu.Items.Add(statsItem);

            MenuItem ghostItem = new MenuItem
            {
                Header = I18n.T("menu_ghost_mode"),
                IsCheckable = true,
                IsChecked = _settings.ClickThroughMode
            };
            ghostItem.Click += delegate { ToggleClickThrough(); };
            menu.Items.Add(ghostItem);

            MenuItem mobileItem = new MenuItem { Header = I18n.T("menu_mobile_hud") };
            mobileItem.Click += delegate { ShowMobileQrDialog(); };
            menu.Items.Add(mobileItem);

            if (!AppSettings.IsRunningAsMsix())
            {
                MenuItem updateItem = new MenuItem
                {
                    Header = (_updateInfo != null && _updateInfo.UpdateAvailable)
                        ? I18n.Tf("menu_update_available", _updateInfo.LatestVersion)
                        : I18n.T("menu_check_updates")
                };
                updateItem.Click += delegate
                {
                    if (_updateInfo != null && _updateInfo.UpdateAvailable)
                    {
                        OpenUpdatePage();
                    }
                    else
                    {
                        Action handler = CheckUpdateRequested;
                        if (handler != null) handler();
                    }
                };
                menu.Items.Add(updateItem);
            }

            menu.Items.Add(new Separator());

            MenuItem hideItem = new MenuItem { Header = I18n.T("menu_hide") };
            hideItem.Click += delegate { Hide(); };
            menu.Items.Add(hideItem);

            MenuItem exitItem = new MenuItem { Header = I18n.T("menu_exit") };
            exitItem.Click += delegate { RaiseExitRequested(); };
            menu.Items.Add(exitItem);

            menu.IsOpen = true;
        }

        private void AddThresholdMenuItem(MenuItem parent, int pct)
        {
            MenuItem item = new MenuItem
            {
                Header = string.Format("{0}%", pct),
                IsCheckable = true,
                IsChecked = _settings.AlertThresholdPercent == pct
            };
            item.Click += delegate
            {
                _settings.AlertThresholdPercent = pct;
                _settings.Save();
                RaiseSettingsChanged();
            };
            parent.Items.Add(item);
        }

        public void ShowMobileQrDialog()
        {
            if (_companionServer != null && !_companionServer.IsRunning)
            {
                _settings.EnableMobileServer = true;
                _settings.Save();
                Action toggleHandler = MobileServerToggleRequested;
                if (toggleHandler != null) toggleHandler();
                else _companionServer.Start(_settings.MobileServerPort);
            }

            if (_qrDialog != null)
            {
                try { _qrDialog.Close(); } catch { }
                _qrDialog = null;
            }

            Window dlg = new Window();
            dlg.Title = I18n.T("qr_title");
            dlg.Width = 340;
            dlg.SizeToContent = SizeToContent.Height;
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dlg.ResizeMode = ResizeMode.NoResize;
            dlg.Topmost = true;
            dlg.Background = CreateBrush("#0F172A");
            dlg.Foreground = CreateBrush("#F8FAFC");

            StackPanel root = new StackPanel();
            root.Margin = new Thickness(18, 16, 18, 16);

            TextBlock title = new TextBlock();
            title.Text = I18n.T("qr_title");
            title.FontFamily = new FontFamily("Segoe UI");
            title.FontSize = 15;
            title.FontWeight = FontWeights.Bold;
            title.Foreground = CreateBrush("#F8FAFC");
            root.Children.Add(title);

            TextBlock sub = new TextBlock();
            sub.Text = I18n.T("qr_subtitle");
            sub.FontFamily = new FontFamily("Segoe UI");
            sub.FontSize = 11.5;
            sub.Foreground = CreateBrush("#94A3B8");
            sub.Margin = new Thickness(0, 4, 0, 12);
            sub.TextWrapping = TextWrapping.Wrap;
            root.Children.Add(sub);

            string url = _companionServer != null ? _companionServer.GetLanUrl() : "http://127.0.0.1:7890/";

            Border qrFrame = new Border();
            qrFrame.Background = Brushes.White;
            qrFrame.CornerRadius = new CornerRadius(10);
            qrFrame.Padding = new Thickness(12);
            qrFrame.HorizontalAlignment = HorizontalAlignment.Center;
            qrFrame.Child = BuildQrCanvas(url, 196);
            root.Children.Add(qrFrame);

            TextBox urlBox = new TextBox();
            urlBox.Text = url;
            urlBox.IsReadOnly = true;
            urlBox.HorizontalContentAlignment = HorizontalAlignment.Center;
            urlBox.FontFamily = new FontFamily("Consolas");
            urlBox.FontSize = 12;
            urlBox.Foreground = CreateBrush("#7DD3FC");
            urlBox.Background = CreateBrush("#1E293B");
            urlBox.BorderBrush = CreateBrush("#334155");
            urlBox.BorderThickness = new Thickness(1);
            urlBox.Padding = new Thickness(8, 5, 8, 5);
            urlBox.Margin = new Thickness(0, 12, 0, 8);
            root.Children.Add(urlBox);

            TextBlock hint = new TextBlock();
            hint.Text = I18n.T("qr_hint");
            hint.FontFamily = new FontFamily("Segoe UI");
            hint.FontSize = 10.5;
            hint.Foreground = CreateBrush("#94A3B8");
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(0, 0, 0, 12);
            root.Children.Add(hint);

            StackPanel btnRow = new StackPanel();
            btnRow.Orientation = Orientation.Horizontal;
            btnRow.HorizontalAlignment = HorizontalAlignment.Center;

            Button copyBtn = CreatePillActionButton(I18n.T("qr_copy_url"), "#38BDF8", "#0F172A");
            copyBtn.Padding = new Thickness(10, 5, 10, 5);
            copyBtn.FontSize = 11;
            copyBtn.Click += delegate
            {
                try
                {
                    Clipboard.SetText(urlBox.Text);
                    copyBtn.Content = I18n.T("qr_copied");
                }
                catch
                {
                }
            };
            btnRow.Children.Add(copyBtn);

            Button srvBtn = CreatePillActionButton(
                (_companionServer != null && _companionServer.IsRunning) ? I18n.T("qr_server_on") : I18n.T("qr_server_off"),
                "#1E293B",
                "#E2E8F0");
            srvBtn.Padding = new Thickness(10, 5, 10, 5);
            srvBtn.FontSize = 11;
            srvBtn.Margin = new Thickness(8, 0, 0, 0);
            srvBtn.Click += delegate
            {
                if (_companionServer == null) return;
                bool next = !_companionServer.IsRunning;
                _settings.EnableMobileServer = next;
                _settings.Save();
                Action toggleHandler = MobileServerToggleRequested;
                if (toggleHandler != null) toggleHandler();
                srvBtn.Content = _companionServer.IsRunning ? I18n.T("qr_server_on") : I18n.T("qr_server_off");
                if (_companionServer.IsRunning)
                {
                    string nextUrl = _companionServer.GetLanUrl();
                    urlBox.Text = nextUrl;
                    qrFrame.Child = BuildQrCanvas(nextUrl, 196);
                }
                RaiseSettingsChanged();
            };
            btnRow.Children.Add(srvBtn);

            Button closeBtn = CreatePillActionButton(I18n.T("qr_close"), "#334155", "#F8FAFC");
            closeBtn.Padding = new Thickness(10, 5, 10, 5);
            closeBtn.FontSize = 11;
            closeBtn.Margin = new Thickness(8, 0, 0, 0);
            closeBtn.Click += delegate { dlg.Close(); };
            btnRow.Children.Add(closeBtn);

            root.Children.Add(btnRow);
            dlg.Content = root;
            dlg.Closed += delegate { _qrDialog = null; };
            _qrDialog = dlg;
            dlg.Show();
        }

        private static Canvas BuildQrCanvas(string text, int pixelSize)
        {
            bool[,] matrix = QrCode.Encode(text);
            int n = matrix.GetLength(0);
            double cell = (double)pixelSize / (n + 4);
            double total = cell * (n + 4);

            Canvas canvas = new Canvas();
            canvas.Width = total;
            canvas.Height = total;
            canvas.Background = Brushes.White;

            for (int r = 0; r < n; r++)
            {
                for (int c = 0; c < n; c++)
                {
                    if (!matrix[r, c]) continue;
                    Rectangle rect = new Rectangle();
                    rect.Width = Math.Ceiling(cell);
                    rect.Height = Math.Ceiling(cell);
                    rect.Fill = Brushes.Black;
                    Canvas.SetLeft(rect, (c + 2) * cell);
                    Canvas.SetTop(rect, (r + 2) * cell);
                    canvas.Children.Add(rect);
                }
            }
            return canvas;
        }

        public void OpenUpdatePage()
        {
            string url = (_updateInfo != null && !string.IsNullOrEmpty(_updateInfo.ReleaseUrl))
                ? _updateInfo.ReleaseUrl
                : UpdateChecker.ReleasesPageUrl;
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
            }
        }

        private void AddTabMenuItem(MenuItem parent, string header, string tabKey)
        {
            MenuItem item = new MenuItem
            {
                Header = header,
                IsCheckable = true,
                IsChecked = string.Equals(_settings.ActiveTab, tabKey, StringComparison.OrdinalIgnoreCase)
            };
            item.Click += delegate { SelectTab(tabKey); };
            parent.Items.Add(item);
        }

        private void AddProviderToggleItem(MenuItem parent, string header, bool currentVal, Action<bool> setter)
        {
            MenuItem item = new MenuItem
            {
                Header = header,
                IsCheckable = true,
                IsChecked = currentVal
            };
            item.Click += delegate
            {
                setter(!currentVal);
                _settings.Save();
                RaiseSettingsChanged();
                RaiseRefreshRequested();
            };
            parent.Items.Add(item);
        }

        private void AddCornerMenuItem(MenuItem parent, string header, string cornerKey)
        {
            MenuItem item = new MenuItem
            {
                Header = header,
                IsCheckable = true,
                IsChecked = string.Equals(_settings.Corner, cornerKey, StringComparison.OrdinalIgnoreCase)
            };
            item.Click += delegate { SnapToCorner(cornerKey, true); };
            parent.Items.Add(item);
        }

        private void AddIntervalMenuItem(MenuItem parent, string header, int seconds)
        {
            MenuItem item = new MenuItem
            {
                Header = header,
                IsCheckable = true,
                IsChecked = _settings.RefreshIntervalSeconds == seconds
            };
            item.Click += delegate
            {
                _settings.RefreshIntervalSeconds = seconds;
                _settings.Save();
                RaiseSettingsChanged();
            };
            parent.Items.Add(item);
        }

        private void AddOpacityMenuItem(MenuItem parent, string header, double opacity)
        {
            MenuItem item = new MenuItem
            {
                Header = header,
                IsCheckable = true,
                IsChecked = Math.Abs(_settings.Opacity - opacity) < 0.03
            };
            item.Click += delegate
            {
                _settings.Opacity = opacity;
                ApplySettingsToVisuals();
                _settings.Save();
                RaiseSettingsChanged();
            };
            parent.Items.Add(item);
        }

        private Button CreateIconButton(string glyph, string tooltip)
        {
            Button btn = new Button();
            btn.Content = glyph;
            btn.ToolTip = tooltip;
            btn.Width = 20;
            btn.Height = 20;
            btn.Margin = new Thickness(1, 0, 0, 0);
            btn.Padding = new Thickness(0);
            btn.FontFamily = new FontFamily("Segoe UI Symbol");
            btn.FontSize = 11;
            btn.Foreground = CreateBrush("#CBD5E1");
            btn.Background = Brushes.Transparent;
            btn.BorderThickness = new Thickness(0);
            btn.Cursor = Cursors.Hand;
            btn.Focusable = false;

            ControlTemplate template = new ControlTemplate(typeof(Button));
            FrameworkElementFactory borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.Name = "bd";
            borderFactory.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));

            FrameworkElementFactory presenterFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            presenterFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenterFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(presenterFactory);

            template.VisualTree = borderFactory;

            Trigger hoverTrigger = new Trigger();
            hoverTrigger.Property = UIElement.IsMouseOverProperty;
            hoverTrigger.Value = true;
            hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, CreateBrush("#24FFFFFF"), "bd"));
            template.Triggers.Add(hoverTrigger);

            btn.Template = template;
            return btn;
        }

        private Button CreatePillActionButton(string text, string bgHex, string fgHex)
        {
            Button btn = new Button();
            btn.Content = text;
            btn.Padding = new Thickness(6, 2, 6, 2);
            btn.FontFamily = new FontFamily("Segoe UI");
            btn.FontSize = 10;
            btn.FontWeight = FontWeights.SemiBold;
            btn.Foreground = CreateBrush(fgHex);
            btn.Background = CreateBrush(bgHex);
            btn.BorderThickness = new Thickness(0);
            btn.Cursor = Cursors.Hand;
            btn.Focusable = false;

            ControlTemplate template = new ControlTemplate(typeof(Button));
            FrameworkElementFactory borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.Name = "bd";
            borderFactory.SetValue(Border.BackgroundProperty, btn.Background);
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            borderFactory.SetValue(Border.PaddingProperty, btn.Padding);

            FrameworkElementFactory presenterFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            presenterFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenterFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(presenterFactory);
            template.VisualTree = borderFactory;

            Trigger hoverTrigger = new Trigger();
            hoverTrigger.Property = UIElement.IsMouseOverProperty;
            hoverTrigger.Value = true;
            hoverTrigger.Setters.Add(new Setter(Border.OpacityProperty, 0.85, "bd"));
            template.Triggers.Add(hoverTrigger);

            btn.Template = template;
            return btn;
        }

        private void RaiseRefreshRequested()
        {
            Action handler = RefreshRequested;
            if (handler != null) handler();
        }

        private void RaiseSettingsChanged()
        {
            Action handler = SettingsChanged;
            if (handler != null) handler();
        }

        private void RaiseExitRequested()
        {
            Action handler = ExitRequested;
            if (handler != null) handler();
        }

        private static Brush GetHealthBrush(double fraction)
        {
            if (fraction >= 0.5) return CreateBrush("#34D399");
            if (fraction >= 0.2) return CreateBrush("#FBBF24");
            return CreateBrush("#F87171");
        }

        private static SolidColorBrush CreateBrush(string hex)
        {
            Color c = (Color)ColorConverter.ConvertFromString(hex);
            SolidColorBrush brush = new SolidColorBrush(c);
            brush.Freeze();
            return brush;
        }

        private class BucketRowRef
        {
            public QuotaBucket Bucket;
            public TextBlock ResetTextBlock;
            public ProviderId ProviderId;
            public bool IsDemo;
        }
    }
}
