using System;
using System.Collections.Generic;

namespace AIQuotaHUD
{
    public class LanguageInfo
    {
        private readonly string _code;
        private readonly string _nativeName;

        public LanguageInfo(string code, string nativeName)
        {
            _code = code;
            _nativeName = nativeName;
        }

        public string Code
        {
            get { return _code; }
        }

        public string NativeName
        {
            get { return _nativeName; }
        }
    }

    public static class I18n
    {
        private static string _currentLanguage = "en";

        private static readonly LanguageInfo[] SupportedLanguages = new LanguageInfo[]
        {
            new LanguageInfo("en", "English"),
            new LanguageInfo("vi", "Tiếng Việt"),
            new LanguageInfo("zh", "中文 (简体)"),
            new LanguageInfo("ja", "日本語"),
            new LanguageInfo("ko", "한국어"),
            new LanguageInfo("es", "Español"),
            new LanguageInfo("fr", "Français")
        };

        private static readonly Dictionary<string, Dictionary<string, string>> Strings = BuildStrings();

        public static string CurrentLanguage
        {
            get { return _currentLanguage; }
        }

        public static LanguageInfo[] GetSupportedLanguages()
        {
            return SupportedLanguages;
        }

        public static void SetLanguage(string code)
        {
            string norm = string.IsNullOrEmpty(code) ? "en" : code.Trim().ToLowerInvariant();
            if (Strings.ContainsKey(norm))
            {
                _currentLanguage = norm;
            }
            else
            {
                _currentLanguage = "en";
            }
        }

        public static string GetNativeName(string code)
        {
            string norm = string.IsNullOrEmpty(code) ? "en" : code.Trim().ToLowerInvariant();
            for (int i = 0; i < SupportedLanguages.Length; i++)
            {
                if (string.Equals(SupportedLanguages[i].Code, norm, StringComparison.OrdinalIgnoreCase))
                {
                    return SupportedLanguages[i].NativeName;
                }
            }
            return "English";
        }

        public static string T(string key)
        {
            if (string.IsNullOrEmpty(key)) return string.Empty;

            Dictionary<string, string> langMap;
            if (Strings.TryGetValue(_currentLanguage, out langMap))
            {
                string val;
                if (langMap.TryGetValue(key, out val))
                {
                    return val;
                }
            }

            Dictionary<string, string> enMap = Strings["en"];
            string fallback;
            if (enMap.TryGetValue(key, out fallback))
            {
                return fallback;
            }

            return key;
        }

        public static string Tf(string key, params object[] args)
        {
            string template = T(key);
            if (args == null || args.Length == 0) return template;
            try
            {
                return string.Format(template, args);
            }
            catch
            {
                return template;
            }
        }

        public static string FormatCountdown(TimeSpan span)
        {
            int totalDays = (int)span.TotalDays;
            int hours = span.Hours;
            int minutes = span.Minutes;

            if (totalDays > 0)
            {
                return Tf("fmt_days_hours", totalDays, hours);
            }
            if (hours > 0)
            {
                return Tf("fmt_hours_mins", hours, minutes);
            }
            if (minutes > 0)
            {
                return Tf("fmt_mins", minutes);
            }
            return T("fmt_less_1m");
        }

        public static string LocalizeBucketLabel(QuotaBucket bucket)
        {
            if (bucket == null) return string.Empty;
            string id = (bucket.Id ?? string.Empty).ToLowerInvariant();

            if (id == "gemini-5h" || id == "gemini-5-hour") return "Gemini 5h";
            if (id == "gemini-weekly" || id == "gemini-7d") return Tf("lbl_gemini_weekly");
            if (id == "3p-weekly" || id == "3p_weekly" || id == "3p-7d" || id == "3p_7d" || id == "third-party-weekly")
            {
                return T("lbl_3p_weekly");
            }
            if (id == "3p-5h" || id == "3p_5h" || id == "3p-5-hour" || id == "third-party-5h")
            {
                return T("lbl_3p_5h");
            }
            if (id == "claude-weekly" || id == "claude-gpt-weekly" || id == "claude-gpt") return "Claude / GPT";
            if (id == "claude-5h") return "Claude / GPT 5h";
            if (id == "five_hour") return "Claude 5h";
            if (id == "seven_day") return Tf("lbl_claude_weekly");
            if (id == "spend_limit") return T("lbl_spend_limit");
            if (id == "primary")
            {
                if (!string.IsNullOrEmpty(bucket.Window) && bucket.Window != "7d")
                {
                    return string.Format("Codex {0}", bucket.Window);
                }
                return "Codex 5h";
            }
            if (id == "secondary") return Tf("lbl_codex_weekly");

            return string.IsNullOrEmpty(bucket.DisplayName) ? bucket.Id : bucket.DisplayName;
        }

        private static Dictionary<string, Dictionary<string, string>> BuildStrings()
        {
            Dictionary<string, Dictionary<string, string>> map = new Dictionary<string, Dictionary<string, string>>();

            // English (Default)
            Dictionary<string, string> en = new Dictionary<string, string>();
            en["exit_demo"] = "Exit Demo";
            en["demo_chip"] = "Demo ×";
            en["tip_exit_demo"] = "Exit Demo mode and fetch live quota";
            en["tip_lr"] = "Snap Left / Right";
            en["tip_tb"] = "Snap Top / Bottom";
            en["tip_refresh"] = "Refresh now";
            en["tip_compact"] = "Collapse to compact pill";
            en["tip_expand"] = "Expand details";
            en["tip_hide"] = "Hide to system tray";

            en["tab_all"] = "All";
            en["loading"] = "Loading...";
            en["updating"] = "Updating...";
            en["demo_mode_label"] = "Demo Mode";
            en["demo_sources"] = "3 sample sources";
            en["updated_at"] = "Updated {0}";
            en["active_sources"] = "{0} active";
            en["no_data"] = "No data";
            en["try_demo"] = "Try Demo";
            en["checking_sources"] = "Checking quota sources...";
            en["provider_disabled"] = "This source is disabled in the menu.";

            en["status_not_installed"] = "Not installed";
            en["status_needs_setup"] = "Setup needed";
            en["status_waiting"] = "Waiting";
            en["status_error"] = "Error";

            en["btn_install_agy"] = "Install agy";
            en["btn_login_agy"] = "Sign in agy";
            en["btn_connect_claude"] = "Connect Claude";
            en["btn_login_claude"] = "Login Claude";
            en["btn_retry"] = "Retry";

            en["reset_due"] = "Reset due";
            en["reset_in"] = "Resets in {0}";
            en["cycle_unknown"] = "Cycle: —";
            en["fmt_days_hours"] = "{0}d {1}h";
            en["fmt_hours_mins"] = "{0}h {1}m";
            en["fmt_mins"] = "{0}m";
            en["fmt_less_1m"] = "<1m";

            en["lbl_gemini_weekly"] = "Gemini Weekly";
            en["lbl_claude_weekly"] = "Claude Weekly";
            en["lbl_codex_weekly"] = "Codex Weekly";
            en["lbl_spend_limit"] = "Spend Limit";

            en["msg_agy_not_installed"] = "Antigravity CLI (agy) not found.";
            en["msg_agy_needs_login"] = "Sign in to agy CLI once to read quota.";
            en["msg_agy_no_data"] = "No data returned from agy.";
            en["msg_agy_parse_fail"] = "No quota data found in agy output.";
            en["msg_agy_timeout"] = "agy command timed out.";
            en["msg_agy_read_fail"] = "Could not read quota from agy.";
            en["msg_claude_not_installed"] = "Claude Code not detected on this machine.";
            en["msg_claude_needs_setup"] = "Claude Code statusLine not connected yet.";
            en["msg_claude_waiting"] = "Using Claude Desktop? Chat once to log local usage, or use Claude Code CLI.";
            en["msg_claude_first_turn"] = "Claude connected — quota appears after first turn.";
            en["msg_claude_wait_limits"] = "Claude connected — waiting for rate_limits.";
            en["msg_claude_invalid"] = "Invalid Claude statusLine payload.";
            en["msg_codex_not_installed"] = "Codex CLI not detected on this machine.";
            en["msg_codex_waiting"] = "No Codex sessions yet. Chat once in Codex to see quota.";
            en["msg_codex_no_limits"] = "Codex session found — no rate_limits recorded yet.";

            en["menu_show_hide"] = "Show / Hide HUD";
            en["menu_refresh"] = "Refresh now";
            en["menu_compact"] = "Compact Pill mode";
            en["menu_tabs"] = "Active Tab";
            en["menu_providers"] = "Data Sources";
            en["menu_corner"] = "Corner Position";
            en["corner_tr"] = "Top - Right";
            en["corner_tl"] = "Top - Left";
            en["corner_br"] = "Bottom - Right";
            en["corner_bl"] = "Bottom - Left";
            en["menu_interval"] = "Refresh Interval";
            en["int_30s"] = "30 seconds";
            en["int_1m"] = "1 minute";
            en["int_2m"] = "2 minutes";
            en["int_5m"] = "5 minutes";
            en["menu_opacity"] = "Opacity";
            en["menu_language"] = "Language";
            en["menu_only_ai"] = "Only show when AI app is open";
            en["menu_demo"] = "Demo Mode (sample data)";
            en["menu_startup"] = "Run at Windows startup";
            en["menu_hide"] = "Hide to System Tray";
            en["menu_exit"] = "Exit";
            en["tray_no_data"] = "AI Quota HUD (No data yet)";
            en["setup_pill"] = "● AI Quota · Setup";
            en["eta_left"] = "~{0} left";
            en["alert_low_title"] = "{0} low quota ({1}%)";
            en["alert_low_body"] = "{0} is down to {1}%.";
            en["alert_low_switch"] = "Switch to {0} ({1}% left).";
            en["alert_reset_title"] = "{0} quota reset!";
            en["alert_reset_body"] = "{0} recovered to {1}% — ready to code.";
            en["menu_alerts"] = "Quota Alerts (Low & Reset)";
            en["menu_alert_threshold"] = "Alert Threshold";
            en["menu_ghost_mode"] = "Ghost Mode (Click-through · Ctrl+Shift+G)";
            en["menu_sparklines"] = "Inline Sparklines";
            en["menu_mobile_hud"] = "Mobile Companion HUD (QR)...";
            en["menu_history_stats"] = "Usage History & Stats";
            en["menu_check_updates"] = "Check for Updates";
            en["menu_update_available"] = "Update available: {0}";
            en["qr_title"] = "Mobile Companion HUD";
            en["qr_subtitle"] = "Scan QR on phone or tablet (same Wi-Fi):";
            en["qr_hint"] = "Open in Safari/Chrome → Add to Home Screen for an always-on desk monitor.";
            en["qr_copy_url"] = "Copy URL";
            en["qr_copied"] = "Copied!";
            en["qr_server_on"] = "LAN Server: Running";
            en["qr_server_off"] = "LAN Server: Stopped";
            en["qr_close"] = "Close";
            en["stats_title"] = "7-Day Local Usage Stats";
            en["stats_peak_hour"] = "Peak coding hour: {0}:00";
            en["stats_weekly_used"] = "{0}: {1}% consumed";
            en["stats_no_history"] = "Collecting samples... Keep HUD running to chart history.";
            en["stats_close"] = "Back to Quota";
            en["update_badge"] = "↑ {0}";
            en["update_none"] = "Up to date (v{0})";
            en["lbl_3p_weekly"] = "Claude/GPT Weekly";
            en["lbl_3p_5h"] = "Claude/GPT 5h";
            en["menu_show_3p"] = "Antigravity 3P (Claude/GPT)";
            map["en"] = en;

            // Tiếng Việt
            Dictionary<string, string> vi = new Dictionary<string, string>();
            vi["exit_demo"] = "Thoát Demo";
            vi["demo_chip"] = "Demo ×";
            vi["tip_exit_demo"] = "Tắt chế độ Demo và đọc dữ liệu thật";
            vi["tip_lr"] = "Đổi góc Trái / Phải";
            vi["tip_tb"] = "Đổi góc Trên / Dưới";
            vi["tip_refresh"] = "Làm mới ngay";
            vi["tip_compact"] = "Thu gọn thành thanh nhỏ";
            vi["tip_expand"] = "Mở rộng chi tiết";
            vi["tip_hide"] = "Ẩn xuống khay hệ thống";

            vi["tab_all"] = "Tất cả";
            vi["loading"] = "Đang tải...";
            vi["updating"] = "Đang cập nhật...";
            vi["demo_mode_label"] = "Chế độ Demo";
            vi["demo_sources"] = "3 nguồn mẫu";
            vi["updated_at"] = "Cập nhật {0}";
            vi["active_sources"] = "{0} nguồn hoạt động";
            vi["no_data"] = "Chưa có dữ liệu";
            vi["try_demo"] = "Xem Demo";
            vi["checking_sources"] = "Đang kiểm tra các nguồn quota...";
            vi["provider_disabled"] = "Nguồn này đang bị tắt trong menu.";

            vi["status_not_installed"] = "Chưa cài";
            vi["status_needs_setup"] = "Cần kết nối";
            vi["status_waiting"] = "Đang chờ";
            vi["status_error"] = "Lỗi";

            vi["btn_install_agy"] = "Cài agy";
            vi["btn_login_agy"] = "Đăng nhập agy";
            vi["btn_connect_claude"] = "Kết nối Claude";
            vi["btn_login_claude"] = "Đăng nhập Claude";
            vi["btn_retry"] = "Thử lại";

            vi["reset_due"] = "Đã đến hạn reset";
            vi["reset_in"] = "Reset sau {0}";
            vi["cycle_unknown"] = "Chu kỳ: —";
            vi["fmt_days_hours"] = "{0}n {1}g";
            vi["fmt_hours_mins"] = "{0}g {1}p";
            vi["fmt_mins"] = "{0}p";
            vi["fmt_less_1m"] = "<1p";

            vi["lbl_gemini_weekly"] = "Gemini Tuần";
            vi["lbl_claude_weekly"] = "Claude Tuần";
            vi["lbl_codex_weekly"] = "Codex Tuần";
            vi["lbl_spend_limit"] = "Hạn mức chi";

            vi["msg_agy_not_installed"] = "Chưa cài Antigravity CLI (agy).";
            vi["msg_agy_needs_login"] = "Cần đăng nhập agy CLI 1 lần.";
            vi["msg_agy_no_data"] = "Không nhận được dữ liệu từ agy.";
            vi["msg_agy_parse_fail"] = "Không tìm thấy dữ liệu quota trong phản hồi agy.";
            vi["msg_agy_timeout"] = "Lệnh agy phản hồi quá lâu (timeout).";
            vi["msg_agy_read_fail"] = "Không đọc được quota từ agy.";
            vi["msg_claude_not_installed"] = "Chưa phát hiện Claude Code trên máy.";
            vi["msg_claude_needs_setup"] = "Chưa nối statusLine của Claude Code.";
            vi["msg_claude_waiting"] = "Dùng Claude Desktop? Chat 1 lượt để ghi nhận sử dụng, hoặc chat trong Claude Code CLI.";
            vi["msg_claude_first_turn"] = "Đã kết nối Claude — sẽ hiện quota sau lượt chat đầu tiên.";
            vi["msg_claude_wait_limits"] = "Đã kết nối Claude — đang chờ dữ liệu rate_limits.";
            vi["msg_claude_invalid"] = "Dữ liệu Claude statusLine không hợp lệ.";
            vi["msg_codex_not_installed"] = "Chưa phát hiện Codex CLI trên máy.";
            vi["msg_codex_waiting"] = "Chưa có phiên Codex nào. Mở Codex chat 1 lượt để hiện quota.";
            vi["msg_codex_no_limits"] = "Đã thấy phiên Codex — chưa có dữ liệu rate_limits.";

            vi["menu_show_hide"] = "Hiện / Ẩn HUD";
            vi["menu_refresh"] = "Làm mới ngay";
            vi["menu_compact"] = "Chế độ thu gọn (Pill)";
            vi["menu_tabs"] = "Tab hiển thị";
            vi["menu_providers"] = "Nguồn dữ liệu";
            vi["menu_corner"] = "Vị trí góc màn hình";
            vi["corner_tr"] = "Trên - Phải";
            vi["corner_tl"] = "Trên - Trái";
            vi["corner_br"] = "Dưới - Phải";
            vi["corner_bl"] = "Dưới - Trái";
            vi["menu_interval"] = "Chu kỳ cập nhật";
            vi["int_30s"] = "30 giây";
            vi["int_1m"] = "1 phút";
            vi["int_2m"] = "2 phút";
            vi["int_5m"] = "5 phút";
            vi["menu_opacity"] = "Độ trong suốt";
            vi["menu_language"] = "Ngôn ngữ";
            vi["menu_only_ai"] = "Chỉ hiện khi mở AI app";
            vi["menu_demo"] = "Chế độ Demo (dữ liệu mẫu)";
            vi["menu_startup"] = "Khởi động cùng Windows";
            vi["menu_hide"] = "Ẩn xuống khay hệ thống";
            vi["menu_exit"] = "Thoát";
            vi["tray_no_data"] = "AI Quota HUD (Chưa có dữ liệu)";
            vi["setup_pill"] = "● AI Quota · Setup";
            vi["eta_left"] = "còn ~{0}";
            vi["alert_low_title"] = "{0} sắp hết quota ({1}%)";
            vi["alert_low_body"] = "{0} chỉ còn {1}%.";
            vi["alert_low_switch"] = "Chuyển sang {0} (còn {1}%).";
            vi["alert_reset_title"] = "{0} đã hồi quota!";
            vi["alert_reset_body"] = "{0} đã hồi lên {1}% — chiến tiếp thôi.";
            vi["menu_alerts"] = "Cảnh báo thông minh (Sắp hết & Hồi)";
            vi["menu_alert_threshold"] = "Ngưỡng cảnh báo";
            vi["menu_ghost_mode"] = "Chế độ Ghost (Xuyên chuột · Ctrl+Shift+G)";
            vi["menu_sparklines"] = "Biểu đồ Sparkline mini";
            vi["menu_mobile_hud"] = "Màn hình phụ Điện thoại (QR)...";
            vi["menu_history_stats"] = "Thống kê sử dụng 7 ngày";
            vi["menu_check_updates"] = "Kiểm tra cập nhật";
            vi["menu_update_available"] = "Có bản mới: {0}";
            vi["qr_title"] = "Màn hình phụ Điện thoại / Tablet";
            vi["qr_subtitle"] = "Quét mã QR bằng điện thoại (cùng Wi-Fi):";
            vi["qr_hint"] = "Mở bằng Safari/Chrome → Thêm vào màn hình chính để đặt làm đồng hồ bàn.";
            vi["qr_copy_url"] = "Sao chép link";
            vi["qr_copied"] = "Đã chép!";
            vi["qr_server_on"] = "LAN Server: Đang bật";
            vi["qr_server_off"] = "LAN Server: Đang tắt";
            vi["qr_close"] = "Đóng";
            vi["stats_title"] = "Thống kê 7 ngày (Local)";
            vi["stats_peak_hour"] = "Giờ code cao điểm: {0}:00";
            vi["stats_weekly_used"] = "{0}: đã dùng {1}%";
            vi["stats_no_history"] = "Đang thu thập mẫu... Mở HUD vài phút để vẽ lịch sử.";
            vi["stats_close"] = "Quay lại Quota";
            vi["update_badge"] = "↑ {0}";
            vi["update_none"] = "Đang ở bản mới nhất (v{0})";
            vi["lbl_3p_weekly"] = "Claude/GPT Tuần";
            vi["lbl_3p_5h"] = "Claude/GPT 5h";
            vi["menu_show_3p"] = "Antigravity 3P (Claude/GPT)";
            map["vi"] = vi;

            // 中文 (简体)
            Dictionary<string, string> zh = new Dictionary<string, string>();
            zh["exit_demo"] = "退出演示";
            zh["demo_chip"] = "演示 ×";
            zh["tip_exit_demo"] = "退出演示模式并读取真实配额";
            zh["tip_lr"] = "切换左 / 右侧";
            zh["tip_tb"] = "切换上 / 下角";
            zh["tip_refresh"] = "立即刷新";
            zh["tip_compact"] = "收起为迷你条";
            zh["tip_expand"] = "展开详情";
            zh["tip_hide"] = "隐藏到系统托盘";
            zh["tab_all"] = "全部";
            zh["loading"] = "加载中...";
            zh["updating"] = "更新中...";
            zh["demo_mode_label"] = "演示模式";
            zh["demo_sources"] = "3 个示例源";
            zh["updated_at"] = "更新于 {0}";
            zh["active_sources"] = "{0} 个已连接";
            zh["no_data"] = "暂无数据";
            zh["try_demo"] = "查看演示";
            zh["checking_sources"] = "正在检查配额来源...";
            zh["provider_disabled"] = "该数据源已在菜单中禁用。";
            zh["status_not_installed"] = "未安装";
            zh["status_needs_setup"] = "需配置";
            zh["status_waiting"] = "等待中";
            zh["status_error"] = "错误";
            zh["btn_install_agy"] = "安装 agy";
            zh["btn_login_agy"] = "登录 agy";
            zh["btn_connect_claude"] = "连接 Claude";
            zh["btn_login_claude"] = "登录 Claude";
            zh["btn_retry"] = "重试";
            zh["reset_due"] = "已到重置时间";
            zh["reset_in"] = "{0}后重置";
            zh["cycle_unknown"] = "周期: —";
            zh["fmt_days_hours"] = "{0}天{1}时";
            zh["fmt_hours_mins"] = "{0}时{1}分";
            zh["fmt_mins"] = "{0}分";
            zh["fmt_less_1m"] = "<1分";
            zh["lbl_gemini_weekly"] = "Gemini 每周";
            zh["lbl_claude_weekly"] = "Claude 每周";
            zh["lbl_codex_weekly"] = "Codex 每周";
            zh["lbl_spend_limit"] = "消费限额";
            zh["msg_agy_not_installed"] = "未检测到 Antigravity CLI (agy)。";
            zh["msg_agy_needs_login"] = "请先登录一次 agy CLI。";
            zh["msg_agy_no_data"] = "未从 agy 收到数据。";
            zh["msg_agy_parse_fail"] = "agy 返回中未找到配额数据。";
            zh["msg_agy_timeout"] = "agy 命令超时。";
            zh["msg_agy_read_fail"] = "无法读取 agy 配额。";
            zh["msg_claude_not_installed"] = "未检测到 Claude Code。";
            zh["msg_claude_needs_setup"] = "尚未连接 Claude Code statusLine。";
            zh["msg_claude_waiting"] = "已连接桥接 — 在 Claude Code 对话 1 次后显示配额。";
            zh["msg_claude_first_turn"] = "已连接 Claude — 首次回复后显示配额。";
            zh["msg_claude_wait_limits"] = "已连接 Claude — 等待 rate_limits 数据。";
            zh["msg_claude_invalid"] = "Claude statusLine 数据无效。";
            zh["msg_codex_not_installed"] = "未检测到 Codex CLI。";
            zh["msg_codex_waiting"] = "暂无 Codex 会话。对话一次后将显示配额。";
            zh["msg_codex_no_limits"] = "已找到 Codex 会话 — 暂无 rate_limits 记录。";
            zh["menu_show_hide"] = "显示 / 隐藏 HUD";
            zh["menu_refresh"] = "立即刷新";
            zh["menu_compact"] = "迷你条模式";
            zh["menu_tabs"] = "显示标签页";
            zh["menu_providers"] = "数据源";
            zh["menu_corner"] = "屏幕角落位置";
            zh["corner_tr"] = "右上角";
            zh["corner_tl"] = "左上角";
            zh["corner_br"] = "右下角";
            zh["corner_bl"] = "左下角";
            zh["menu_interval"] = "刷新频率";
            zh["int_30s"] = "30 秒";
            zh["int_1m"] = "1 分钟";
            zh["int_2m"] = "2 分钟";
            zh["int_5m"] = "5 分钟";
            zh["menu_opacity"] = "透明度";
            zh["menu_language"] = "语言";
            zh["menu_only_ai"] = "仅在打开 AI 应用时显示";
            zh["menu_demo"] = "演示模式（示例数据）";
            zh["menu_startup"] = "开机自启动";
            zh["menu_hide"] = "隐藏到托盘";
            zh["menu_exit"] = "退出";
            zh["tray_no_data"] = "AI Quota HUD（暂无数据）";
            zh["setup_pill"] = "● AI Quota · 待配置";
            zh["eta_left"] = "约剩 {0}";
            zh["alert_low_title"] = "{0} 配额偏低 ({1}%)";
            zh["alert_low_body"] = "{0} 仅剩 {1}%。";
            zh["alert_low_switch"] = "建议切换至 {0}（剩余 {1}%）。";
            zh["alert_reset_title"] = "{0} 配额已重置！";
            zh["alert_reset_body"] = "{0} 已恢复至 {1}% — 可继续编码。";
            zh["menu_alerts"] = "智能提醒（偏低与重置）";
            zh["menu_alert_threshold"] = "提醒阈值";
            zh["menu_ghost_mode"] = "幽灵模式（鼠标穿透 · Ctrl+Shift+G）";
            zh["menu_sparklines"] = "迷你趋势图";
            zh["menu_mobile_hud"] = "手机/平板副屏 (QR)...";
            zh["menu_history_stats"] = "7 天本地用量统计";
            zh["menu_check_updates"] = "检查更新";
            zh["menu_update_available"] = "发现新版本: {0}";
            zh["qr_title"] = "手机 / 平板副屏 HUD";
            zh["qr_subtitle"] = "同一 Wi-Fi 下使用手机扫码：";
            zh["qr_hint"] = "在 Safari/Chrome 打开 → 添加到主屏幕即可作为桌面看板。";
            zh["qr_copy_url"] = "复制链接";
            zh["qr_copied"] = "已复制！";
            zh["qr_server_on"] = "局域网服务：运行中";
            zh["qr_server_off"] = "局域网服务：已停止";
            zh["qr_close"] = "关闭";
            zh["stats_title"] = "7 天本地用量统计";
            zh["stats_peak_hour"] = "高频编码时段：{0}:00";
            zh["stats_weekly_used"] = "{0}：已消耗 {1}%";
            zh["stats_no_history"] = "正在记录样本... 保持运行即可生成历史曲线。";
            zh["stats_close"] = "返回配额";
            zh["update_badge"] = "↑ {0}";
            zh["update_none"] = "已是最新版 (v{0})";
            zh["lbl_3p_weekly"] = "Claude/GPT 每周";
            zh["lbl_3p_5h"] = "Claude/GPT 5h";
            zh["menu_show_3p"] = "Antigravity 3P (Claude/GPT)";
            map["zh"] = zh;

            // 日本語
            Dictionary<string, string> ja = new Dictionary<string, string>();
            ja["exit_demo"] = "デモ終了";
            ja["demo_chip"] = "デモ ×";
            ja["tip_exit_demo"] = "デモモードを終了して実データを取得";
            ja["tip_lr"] = "左右の角を切替";
            ja["tip_tb"] = "上下の角を切替";
            ja["tip_refresh"] = "今すぐ更新";
            ja["tip_compact"] = "ミニバーに折りたたむ";
            ja["tip_expand"] = "詳細を展開";
            ja["tip_hide"] = "トレイに隠す";
            ja["tab_all"] = "すべて";
            ja["loading"] = "読み込み中...";
            ja["updating"] = "更新中...";
            ja["demo_mode_label"] = "デモモード";
            ja["demo_sources"] = "サンプル 3 件";
            ja["updated_at"] = "更新 {0}";
            ja["active_sources"] = "{0} 件有効";
            ja["no_data"] = "データなし";
            ja["try_demo"] = "デモを見る";
            ja["checking_sources"] = "クォータを確認中...";
            ja["provider_disabled"] = "このソースはメニューで無効です。";
            ja["status_not_installed"] = "未導入";
            ja["status_needs_setup"] = "要設定";
            ja["status_waiting"] = "待機中";
            ja["status_error"] = "エラー";
            ja["btn_install_agy"] = "agy 導入";
            ja["btn_login_agy"] = "agy ログイン";
            ja["btn_connect_claude"] = "Claude 連携";
            ja["btn_login_claude"] = "Claude ログイン";
            ja["btn_retry"] = "再試行";
            ja["reset_due"] = "リセット時刻到達";
            ja["reset_in"] = "あと {0} でリセット";
            ja["cycle_unknown"] = "周期: —";
            ja["fmt_days_hours"] = "{0}日{1}時間";
            ja["fmt_hours_mins"] = "{0}時間{1}分";
            ja["fmt_mins"] = "{0}分";
            ja["fmt_less_1m"] = "<1分";
            ja["lbl_gemini_weekly"] = "Gemini 週間";
            ja["lbl_claude_weekly"] = "Claude 週間";
            ja["lbl_codex_weekly"] = "Codex 週間";
            ja["lbl_spend_limit"] = "利用上限";
            ja["msg_agy_not_installed"] = "Antigravity CLI (agy) が見つかりません。";
            ja["msg_agy_needs_login"] = "agy CLI に一度ログインしてください。";
            ja["msg_agy_no_data"] = "agy からデータを受信できませんでした。";
            ja["msg_agy_parse_fail"] = "agy の応答にクォータが見つかりません。";
            ja["msg_agy_timeout"] = "agy コマンドがタイムアウトしました。";
            ja["msg_agy_read_fail"] = "agy からクォータを取得できません。";
            ja["msg_claude_not_installed"] = "Claude Code が見つかりません。";
            ja["msg_claude_needs_setup"] = "Claude Code の statusLine が未連携です。";
            ja["msg_claude_waiting"] = "連携済み — Claude Code で1回会話すると表示されます。";
            ja["msg_claude_first_turn"] = "Claude 連携済み — 初回応答後に表示されます。";
            ja["msg_claude_wait_limits"] = "Claude 連携済み — rate_limits を待機中。";
            ja["msg_claude_invalid"] = "Claude statusLine データが無効です。";
            ja["msg_codex_not_installed"] = "Codex CLI が見つかりません。";
            ja["msg_codex_waiting"] = "Codex セッションがありません。1回会話してください。";
            ja["msg_codex_no_limits"] = "Codex セッション検出 — rate_limits がまだありません。";
            ja["menu_show_hide"] = "HUD 表示 / 非表示";
            ja["menu_refresh"] = "今すぐ更新";
            ja["menu_compact"] = "コンパクトピル表示";
            ja["menu_tabs"] = "表示タブ";
            ja["menu_providers"] = "データソース";
            ja["menu_corner"] = "画面の角の位置";
            ja["corner_tr"] = "右上";
            ja["corner_tl"] = "左上";
            ja["corner_br"] = "右下";
            ja["corner_bl"] = "左下";
            ja["menu_interval"] = "更新間隔";
            ja["int_30s"] = "30 秒";
            ja["int_1m"] = "1 分";
            ja["int_2m"] = "2 分";
            ja["int_5m"] = "5 分";
            ja["menu_opacity"] = "不透明度";
            ja["menu_language"] = "言語";
            ja["menu_only_ai"] = "AI アプリ起動時のみ表示";
            ja["menu_demo"] = "デモモード（サンプル）";
            ja["menu_startup"] = "Windows 起動時に実行";
            ja["menu_hide"] = "トレイに隠す";
            ja["menu_exit"] = "終了";
            ja["tray_no_data"] = "AI Quota HUD（データなし）";
            ja["setup_pill"] = "● AI Quota · 設定";
            ja["eta_left"] = "残り約 {0}";
            ja["alert_low_title"] = "{0} 残量低下 ({1}%)";
            ja["alert_low_body"] = "{0} の残量が {1}% です。";
            ja["alert_low_switch"] = "{0} へ切替推奨（残り {1}%）。";
            ja["alert_reset_title"] = "{0} リセット完了！";
            ja["alert_reset_body"] = "{0} が {1}% に回復しました。";
            ja["menu_alerts"] = "スマート通知（低下・回復）";
            ja["menu_alert_threshold"] = "通知しきい値";
            ja["menu_ghost_mode"] = "ゴーストモード（透過クリック · Ctrl+Shift+G）";
            ja["menu_sparklines"] = "スパークライン表示";
            ja["menu_mobile_hud"] = "スマホ・タブレット連携 (QR)...";
            ja["menu_history_stats"] = "7日間の使用統計";
            ja["menu_check_updates"] = "アップデート確認";
            ja["menu_update_available"] = "新バージョンあり: {0}";
            ja["qr_title"] = "モバイル副画面 HUD";
            ja["qr_subtitle"] = "同じ Wi-Fi で QR コードをスキャン：";
            ja["qr_hint"] = "Safari/Chrome で開きホーム画面に追加すると常時表示できます。";
            ja["qr_copy_url"] = "URL をコピー";
            ja["qr_copied"] = "コピー済み！";
            ja["qr_server_on"] = "LAN サーバー：稼働中";
            ja["qr_server_off"] = "LAN サーバー：停止中";
            ja["qr_close"] = "閉じる";
            ja["stats_title"] = "7日間のローカル統計";
            ja["stats_peak_hour"] = "ピーク時間帯: {0}:00";
            ja["stats_weekly_used"] = "{0}: {1}% 消費";
            ja["stats_no_history"] = "履歴を収集中... しばらく起動すると表示されます。";
            ja["stats_close"] = "クォータに戻る";
            ja["update_badge"] = "↑ {0}";
            ja["update_none"] = "最新版です (v{0})";
            ja["lbl_3p_weekly"] = "Claude/GPT 週間";
            ja["lbl_3p_5h"] = "Claude/GPT 5h";
            ja["menu_show_3p"] = "Antigravity 3P (Claude/GPT)";
            map["ja"] = ja;

            // 한국어
            Dictionary<string, string> ko = new Dictionary<string, string>();
            ko["exit_demo"] = "데모 종료";
            ko["demo_chip"] = "데모 ×";
            ko["tip_exit_demo"] = "데모 모드를 끄고 실제 할당량 불러오기";
            ko["tip_lr"] = "좌 / 우 모서리 전환";
            ko["tip_tb"] = "상 / 하 모서리 전환";
            ko["tip_refresh"] = "지금 새로고침";
            ko["tip_compact"] = "미니 바 모드로 축소";
            ko["tip_expand"] = "자세히 펼치기";
            ko["tip_hide"] = "트레이로 숨기기";
            ko["tab_all"] = "전체";
            ko["loading"] = "불러오는 중...";
            ko["updating"] = "업데이트 중...";
            ko["demo_mode_label"] = "데모 모드";
            ko["demo_sources"] = "샘플 3개";
            ko["updated_at"] = "업데이트 {0}";
            ko["active_sources"] = "{0}개 활성";
            ko["no_data"] = "데이터 없음";
            ko["try_demo"] = "데모 보기";
            ko["checking_sources"] = "할당량 소스 확인 중...";
            ko["provider_disabled"] = "메뉴에서 비활성화된 소스입니다.";
            ko["status_not_installed"] = "미설치";
            ko["status_needs_setup"] = "설정 필요";
            ko["status_waiting"] = "대기 중";
            ko["status_error"] = "오류";
            ko["btn_install_agy"] = "agy 설치";
            ko["btn_login_agy"] = "agy 로그인";
            ko["btn_connect_claude"] = "Claude 연결";
            ko["btn_login_claude"] = "Claude 로그인";
            ko["btn_retry"] = "다시 시도";
            ko["reset_due"] = "초기화 시간 도래";
            ko["reset_in"] = "{0} 후 초기화";
            ko["cycle_unknown"] = "주기: —";
            ko["fmt_days_hours"] = "{0}일 {1}시간";
            ko["fmt_hours_mins"] = "{0}시간 {1}분";
            ko["fmt_mins"] = "{0}분";
            ko["fmt_less_1m"] = "<1분";
            ko["lbl_gemini_weekly"] = "Gemini 주간";
            ko["lbl_claude_weekly"] = "Claude 주간";
            ko["lbl_codex_weekly"] = "Codex 주간";
            ko["lbl_spend_limit"] = "지출 한도";
            ko["msg_agy_not_installed"] = "Antigravity CLI (agy)를 찾을 수 없습니다.";
            ko["msg_agy_needs_setup"] = "agy CLI 로그인을 1회 진행하세요.";
            ko["msg_agy_needs_login"] = "agy CLI 로그인을 1회 진행하세요.";
            ko["msg_agy_no_data"] = "agy에서 데이터를 받지 못했습니다.";
            ko["msg_agy_parse_fail"] = "agy 응답에서 할당량 정보를 찾지 못했습니다.";
            ko["msg_agy_timeout"] = "agy 명령 시간이 초과되었습니다.";
            ko["msg_agy_read_fail"] = "agy에서 할당량을 읽지 못했습니다.";
            ko["msg_claude_not_installed"] = "Claude Code가 감지되지 않았습니다.";
            ko["msg_claude_needs_setup"] = "Claude Code statusLine이 아직 연결되지 않았습니다.";
            ko["msg_claude_waiting"] = "연결됨 — Claude Code에서 1회 대화하면 표시됩니다.";
            ko["msg_claude_first_turn"] = "Claude 연결됨 — 첫 응답 후 표시됩니다.";
            ko["msg_claude_wait_limits"] = "Claude 연결됨 — rate_limits 대기 중.";
            ko["msg_claude_invalid"] = "잘못된 Claude statusLine 데이터입니다.";
            ko["msg_codex_not_installed"] = "Codex CLI가 감지되지 않았습니다.";
            ko["msg_codex_waiting"] = "Codex 세션이 없습니다. 1회 대화 후 표시됩니다.";
            ko["msg_codex_no_limits"] = "Codex 세션 발견 — rate_limits 기록이 아직 없습니다.";
            ko["menu_show_hide"] = "HUD 표시 / 숨기기";
            ko["menu_refresh"] = "지금 새로고침";
            ko["menu_compact"] = "컴팩트 필 모드";
            ko["menu_tabs"] = "표시 탭";
            ko["menu_providers"] = "데이터 소스";
            ko["menu_corner"] = "모서리 위치";
            ko["corner_tr"] = "오른쪽 위";
            ko["corner_tl"] = "왼쪽 위";
            ko["corner_br"] = "오른쪽 아래";
            ko["corner_bl"] = "왼쪽 아래";
            ko["menu_interval"] = "새로고침 주기";
            ko["int_30s"] = "30초";
            ko["int_1m"] = "1분";
            ko["int_2m"] = "2분";
            ko["int_5m"] = "5분";
            ko["menu_opacity"] = "투명도";
            ko["menu_language"] = "언어";
            ko["menu_only_ai"] = "AI 앱 실행 시에만 표시";
            ko["menu_demo"] = "데모 모드 (샘플 데이터)";
            ko["menu_startup"] = "Windows 시작 시 자동 실행";
            ko["menu_hide"] = "트레이로 숨기기";
            ko["menu_exit"] = "종료";
            ko["tray_no_data"] = "AI Quota HUD (데이터 없음)";
            ko["setup_pill"] = "● AI Quota · 설정";
            ko["eta_left"] = "약 {0} 남음";
            ko["alert_low_title"] = "{0} 할당량 부족 ({1}%)";
            ko["alert_low_body"] = "{0} 잔량이 {1}%입니다.";
            ko["alert_low_switch"] = "{0}({1}% 남음)으로 전환하세요.";
            ko["alert_reset_title"] = "{0} 할당량 초기화!";
            ko["alert_reset_body"] = "{0}이(가) {1}%로 회복되었습니다.";
            ko["menu_alerts"] = "스마트 알림 (부족 및 초기화)";
            ko["menu_alert_threshold"] = "알림 임계값";
            ko["menu_ghost_mode"] = "고스트 모드 (클릭 통과 · Ctrl+Shift+G)";
            ko["menu_sparklines"] = "인라인 스파크라인";
            ko["menu_mobile_hud"] = "모바일 보조 화면 (QR)...";
            ko["menu_history_stats"] = "7일 사용 통계";
            ko["menu_check_updates"] = "업데이트 확인";
            ko["menu_update_available"] = "새 버전 있음: {0}";
            ko["qr_title"] = "모바일 보조 HUD";
            ko["qr_subtitle"] = "같은 Wi-Fi에서 QR 코드를 스캔하세요:";
            ko["qr_hint"] = "Safari/Chrome에서 열고 홈 화면에 추가해 보조 모니터로 쓰세요.";
            ko["qr_copy_url"] = "URL 복사";
            ko["qr_copied"] = "복사됨!";
            ko["qr_server_on"] = "LAN 서버: 실행 중";
            ko["qr_server_off"] = "LAN 서버: 중지됨";
            ko["qr_close"] = "닫기";
            ko["stats_title"] = "7일 로컬 사용 통계";
            ko["stats_peak_hour"] = "피크 코딩 시간: {0}:00";
            ko["stats_weekly_used"] = "{0}: {1}% 사용";
            ko["stats_no_history"] = "샘플 수집 중... 실행을 유지하면 기록이 표시됩니다.";
            ko["stats_close"] = "할당량으로 돌아가기";
            ko["update_badge"] = "↑ {0}";
            ko["update_none"] = "최신 버전입니다 (v{0})";
            ko["lbl_3p_weekly"] = "Claude/GPT 주간";
            ko["lbl_3p_5h"] = "Claude/GPT 5h";
            ko["menu_show_3p"] = "Antigravity 3P (Claude/GPT)";
            map["ko"] = ko;

            // Español
            Dictionary<string, string> es = new Dictionary<string, string>();
            es["exit_demo"] = "Salir Demo";
            es["demo_chip"] = "Demo ×";
            es["tip_exit_demo"] = "Salir del modo Demo y cargar datos reales";
            es["tip_lr"] = "Cambiar Izquierda / Derecha";
            es["tip_tb"] = "Cambiar Arriba / Abajo";
            es["tip_refresh"] = "Actualizar ahora";
            es["tip_compact"] = "Contraer a barra compacta";
            es["tip_expand"] = "Expandir detalles";
            es["tip_hide"] = "Ocultar en la bandeja";
            es["tab_all"] = "Todos";
            es["loading"] = "Cargando...";
            es["updating"] = "Actualizando...";
            es["demo_mode_label"] = "Modo Demo";
            es["demo_sources"] = "3 fuentes de muestra";
            es["updated_at"] = "Actualizado {0}";
            es["active_sources"] = "{0} activas";
            es["no_data"] = "Sin datos";
            es["try_demo"] = "Ver Demo";
            es["checking_sources"] = "Comprobando fuentes...";
            es["provider_disabled"] = "Fuente desactivada en el menú.";
            es["status_not_installed"] = "No instalado";
            es["status_needs_setup"] = "Requiere config.";
            es["status_waiting"] = "Esperando";
            es["status_error"] = "Error";
            es["btn_install_agy"] = "Instalar agy";
            es["btn_login_agy"] = "Iniciar agy";
            es["btn_connect_claude"] = "Conectar Claude";
            es["btn_login_claude"] = "Iniciar Claude";
            es["btn_retry"] = "Reintentar";
            es["reset_due"] = "Reinicio pendiente";
            es["reset_in"] = "Se reinicia en {0}";
            es["cycle_unknown"] = "Ciclo: —";
            es["fmt_days_hours"] = "{0}d {1}h";
            es["fmt_hours_mins"] = "{0}h {1}m";
            es["fmt_mins"] = "{0}m";
            es["fmt_less_1m"] = "<1m";
            es["lbl_gemini_weekly"] = "Gemini Semanal";
            es["lbl_claude_weekly"] = "Claude Semanal";
            es["lbl_codex_weekly"] = "Codex Semanal";
            es["lbl_spend_limit"] = "Límite de gasto";
            es["msg_agy_not_installed"] = "Antigravity CLI (agy) no encontrado.";
            es["msg_agy_needs_login"] = "Inicia sesión en agy CLI una vez.";
            es["msg_agy_no_data"] = "Sin respuesta de agy.";
            es["msg_agy_parse_fail"] = "No se encontró cuota en la salida de agy.";
            es["msg_agy_timeout"] = "Tiempo de espera agotado para agy.";
            es["msg_agy_read_fail"] = "No se pudo leer la cuota de agy.";
            es["msg_claude_not_installed"] = "Claude Code no detectado.";
            es["msg_claude_needs_setup"] = "statusLine de Claude aún no conectado.";
            es["msg_claude_waiting"] = "Conectado — envía 1 mensaje en Claude Code.";
            es["msg_claude_first_turn"] = "Claude conectado — aparecerá tras el primer turno.";
            es["msg_claude_wait_limits"] = "Claude conectado — esperando rate_limits.";
            es["msg_claude_invalid"] = "Datos de Claude statusLine no válidos.";
            es["msg_codex_not_installed"] = "Codex CLI no detectado.";
            es["msg_codex_waiting"] = "Sin sesiones de Codex aún. Chatea una vez.";
            es["msg_codex_no_limits"] = "Sesión Codex encontrada — sin rate_limits aún.";
            es["menu_show_hide"] = "Mostrar / Ocultar HUD";
            es["menu_refresh"] = "Actualizar ahora";
            es["menu_compact"] = "Modo píldora compacta";
            es["menu_tabs"] = "Pestaña visible";
            es["menu_providers"] = "Fuentes de datos";
            es["menu_corner"] = "Posición en esquina";
            es["corner_tr"] = "Arriba - Derecha";
            es["corner_tl"] = "Arriba - Izquierda";
            es["corner_br"] = "Abajo - Derecha";
            es["corner_bl"] = "Abajo - Izquierda";
            es["menu_interval"] = "Intervalo";
            es["int_30s"] = "30 segundos";
            es["int_1m"] = "1 minuto";
            es["int_2m"] = "2 minutos";
            es["int_5m"] = "5 minutos";
            es["menu_opacity"] = "Opacidad";
            es["menu_language"] = "Idioma";
            es["menu_only_ai"] = "Mostrar solo con app de IA abierta";
            es["menu_demo"] = "Modo Demo (datos de prueba)";
            es["menu_startup"] = "Iniciar con Windows";
            es["menu_hide"] = "Ocultar en bandeja";
            es["menu_exit"] = "Salir";
            es["tray_no_data"] = "AI Quota HUD (Sin datos)";
            es["setup_pill"] = "● AI Quota · Config";
            es["eta_left"] = "~{0} rest.";
            es["alert_low_title"] = "{0} cuota baja ({1}%)";
            es["alert_low_body"] = "{0} bajó al {1}%.";
            es["alert_low_switch"] = "Cambia a {0} ({1}% rest.).";
            es["alert_reset_title"] = "¡Cuota de {0} reiniciada!";
            es["alert_reset_body"] = "{0} volvió al {1}% — listo para programar.";
            es["menu_alerts"] = "Alertas inteligentes (Bajo y Reinicio)";
            es["menu_alert_threshold"] = "Umbral de alerta";
            es["menu_ghost_mode"] = "Modo fantasma (Clic a través · Ctrl+Shift+G)";
            es["menu_sparklines"] = "Mini gráficos Sparkline";
            es["menu_mobile_hud"] = "HUD móvil / tablet (QR)...";
            es["menu_history_stats"] = "Historial de 7 días";
            es["menu_check_updates"] = "Buscar actualizaciones";
            es["menu_update_available"] = "Actualización disponible: {0}";
            es["qr_title"] = "HUD Compañero Móvil";
            es["qr_subtitle"] = "Escanea el QR en tu teléfono (mismo Wi-Fi):";
            es["qr_hint"] = "Ábrelo en Safari/Chrome → Añadir a pantalla de inicio.";
            es["qr_copy_url"] = "Copiar URL";
            es["qr_copied"] = "¡Copiado!";
            es["qr_server_on"] = "Servidor LAN: Activo";
            es["qr_server_off"] = "Servidor LAN: Detenido";
            es["qr_close"] = "Cerrar";
            es["stats_title"] = "Estadísticas locales (7 días)";
            es["stats_peak_hour"] = "Hora pico: {0}:00";
            es["stats_weekly_used"] = "{0}: {1}% consumido";
            es["stats_no_history"] = "Recopilando muestras... Mantén el HUD abierto.";
            es["stats_close"] = "Volver a Cuota";
            es["update_badge"] = "↑ {0}";
            es["update_none"] = "Al día (v{0})";
            es["lbl_3p_weekly"] = "Claude/GPT Semanal";
            es["lbl_3p_5h"] = "Claude/GPT 5h";
            es["menu_show_3p"] = "Antigravity 3P (Claude/GPT)";
            map["es"] = es;

            // Français
            Dictionary<string, string> fr = new Dictionary<string, string>();
            fr["exit_demo"] = "Quitter Démo";
            fr["demo_chip"] = "Démo ×";
            fr["tip_exit_demo"] = "Quitter le mode Démo et charger les vraies données";
            fr["tip_lr"] = "Basculer Gauche / Droite";
            fr["tip_tb"] = "Basculer Haut / Bas";
            fr["tip_refresh"] = "Actualiser";
            fr["tip_compact"] = "Réduire en pilule";
            fr["tip_expand"] = "Développer";
            fr["tip_hide"] = "Masquer dans la barre";
            fr["tab_all"] = "Tous";
            fr["loading"] = "Chargement...";
            fr["updating"] = "Mise à jour...";
            fr["demo_mode_label"] = "Mode Démo";
            fr["demo_sources"] = "3 sources d'exemple";
            fr["updated_at"] = "Mis à jour {0}";
            fr["active_sources"] = "{0} actives";
            fr["no_data"] = "Aucune donnée";
            fr["try_demo"] = "Voir Démo";
            fr["checking_sources"] = "Vérification des sources...";
            fr["provider_disabled"] = "Source désactivée dans le menu.";
            fr["status_not_installed"] = "Non installé";
            fr["status_needs_setup"] = "À configurer";
            fr["status_waiting"] = "En attente";
            fr["status_error"] = "Erreur";
            fr["btn_install_agy"] = "Installer agy";
            fr["btn_login_agy"] = "Connexion agy";
            fr["btn_connect_claude"] = "Connecter Claude";
            fr["btn_login_claude"] = "Connexion Claude";
            fr["btn_retry"] = "Réessayer";
            fr["reset_due"] = "Réinitialisation due";
            fr["reset_in"] = "Réinit. dans {0}";
            fr["cycle_unknown"] = "Cycle : —";
            fr["fmt_days_hours"] = "{0}j {1}h";
            fr["fmt_hours_mins"] = "{0}h {1}m";
            fr["fmt_mins"] = "{0}m";
            fr["fmt_less_1m"] = "<1m";
            fr["lbl_gemini_weekly"] = "Gemini Hebdo";
            fr["lbl_claude_weekly"] = "Claude Hebdo";
            fr["lbl_codex_weekly"] = "Codex Hebdo";
            fr["lbl_spend_limit"] = "Plafond dépenses";
            fr["msg_agy_not_installed"] = "Antigravity CLI (agy) introuvable.";
            fr["msg_agy_needs_login"] = "Connectez-vous une fois à agy CLI.";
            fr["msg_agy_no_data"] = "Aucune donnée reçue d'agy.";
            fr["msg_agy_parse_fail"] = "Quota introuvable dans la réponse agy.";
            fr["msg_agy_timeout"] = "Délai dépassé pour agy.";
            fr["msg_agy_read_fail"] = "Impossible de lire le quota agy.";
            fr["msg_claude_not_installed"] = "Claude Code non détecté.";
            fr["msg_claude_needs_setup"] = "statusLine Claude Code non connecté.";
            fr["msg_claude_waiting"] = "Connecté — envoyez 1 message dans Claude Code.";
            fr["msg_claude_first_turn"] = "Claude connecté — affiché après le 1er tour.";
            fr["msg_claude_wait_limits"] = "Claude connecté — en attente de rate_limits.";
            fr["msg_claude_invalid"] = "Données Claude statusLine invalides.";
            fr["msg_codex_not_installed"] = "Codex CLI non détecté.";
            fr["msg_codex_waiting"] = "Aucune session Codex. Discutez une fois.";
            fr["msg_codex_no_limits"] = "Session Codex trouvée — pas encore de rate_limits.";
            fr["menu_show_hide"] = "Afficher / Masquer HUD";
            fr["menu_refresh"] = "Actualiser";
            fr["menu_compact"] = "Mode pilule compacte";
            fr["menu_tabs"] = "Onglet affiché";
            fr["menu_providers"] = "Sources de données";
            fr["menu_corner"] = "Position du coin";
            fr["corner_tr"] = "Haut - Droite";
            fr["corner_tl"] = "Haut - Gauche";
            fr["corner_br"] = "Bas - Droite";
            fr["corner_bl"] = "Bas - Gauche";
            fr["menu_interval"] = "Fréquence";
            fr["int_30s"] = "30 secondes";
            fr["int_1m"] = "1 minute";
            fr["int_2m"] = "2 minutes";
            fr["int_5m"] = "5 minutes";
            fr["menu_opacity"] = "Opacité";
            fr["menu_language"] = "Langue";
            fr["menu_only_ai"] = "Afficher uniquement avec app IA";
            fr["menu_demo"] = "Mode Démo (données fictives)";
            fr["menu_startup"] = "Lancer avec Windows";
            fr["menu_hide"] = "Masquer dans la barre";
            fr["menu_exit"] = "Quitter";
            fr["tray_no_data"] = "AI Quota HUD (Aucune donnée)";
            fr["setup_pill"] = "● AI Quota · Config";
            fr["eta_left"] = "~{0} rest.";
            fr["alert_low_title"] = "Quota {0} faible ({1}%)";
            fr["alert_low_body"] = "{0} est descendu à {1}%.";
            fr["alert_low_switch"] = "Passez à {0} ({1}% rest.).";
            fr["alert_reset_title"] = "Quota {0} réinitialisé !";
            fr["alert_reset_body"] = "{0} est revenu à {1}% — prêt à coder.";
            fr["menu_alerts"] = "Alertes intelligentes (Faible & Réinit.)";
            fr["menu_alert_threshold"] = "Seuil d'alerte";
            fr["menu_ghost_mode"] = "Mode fantôme (Clic traversant · Ctrl+Shift+G)";
            fr["menu_sparklines"] = "Mini courbes Sparkline";
            fr["menu_mobile_hud"] = "HUD mobile / tablette (QR)...";
            fr["menu_history_stats"] = "Historique 7 jours";
            fr["menu_check_updates"] = "Vérifier les mises à jour";
            fr["menu_update_available"] = "Mise à jour dispo : {0}";
            fr["qr_title"] = "HUD Compagnon Mobile";
            fr["qr_subtitle"] = "Scannez le QR sur mobile (même Wi-Fi) :";
            fr["qr_hint"] = "Ouvrez dans Safari/Chrome → Ajouter à l'écran d'accueil.";
            fr["qr_copy_url"] = "Copier l'URL";
            fr["qr_copied"] = "Copié !";
            fr["qr_server_on"] = "Serveur LAN : Actif";
            fr["qr_server_off"] = "Serveur LAN : Arrêté";
            fr["qr_close"] = "Fermer";
            fr["stats_title"] = "Stats locales sur 7 jours";
            fr["stats_peak_hour"] = "Heure de pointe : {0}h00";
            fr["stats_weekly_used"] = "{0} : {1}% consommé";
            fr["stats_no_history"] = "Collecte en cours... Gardez le HUD actif.";
            fr["stats_close"] = "Retour aux quotas";
            fr["update_badge"] = "↑ {0}";
            fr["update_none"] = "À jour (v{0})";
            fr["lbl_3p_weekly"] = "Claude/GPT Hebdo";
            fr["lbl_3p_5h"] = "Claude/GPT 5h";
            fr["menu_show_3p"] = "Antigravity 3P (Claude/GPT)";
            map["fr"] = fr;

            return map;
        }
    }
}
