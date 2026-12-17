# Privacy Policy — AI Quota HUD

*Last updated: December 2026*

## Summary

**AI Quota HUD** is an open-source, 100% local desktop utility for monitoring AI coding assistant usage quotas (Antigravity, Claude Code, and Codex CLI). We do **not** collect, store, sell, or transmit your personal data, prompts, code, API keys, or usage telemetry to any developer-controlled server.

## Data Processed Locally on Your Device

To display remaining quota bars, burn-rate estimates, and 7-day history charts, the application reads only local data sources on your machine:

1. **Antigravity IDE**: queries Antigravity's local loopback service or reads local cache metadata (`statusline-agy`) on `127.0.0.1`.
2. **Claude Code CLI**: reads quota status JSON written locally to `%LOCALAPPDATA%\AIQuotaHUD\claude_quota.json`.
3. **Codex CLI**: scans recent local session JSONL logs under `%USERPROFILE%\.codex\sessions\`.
4. **Local Settings & History**: user preferences, 7-day numeric percentage samples, and optional update-check cache are stored solely in `%LOCALAPPDATA%\AIQuotaHUD\` (`settings.json`, `history.json`).

## Network Access

- **Mobile Companion Web HUD (Optional, Disabled by Default)**: When explicitly enabled by the user, the app starts a local TCP HTTP server on your local Wi-Fi / LAN (`TcpListener`) so your phone or tablet on the same network can view your quota percentages. No data leaves your local network.
- **GitHub Update Check (Disabled in Microsoft Store MSIX Builds)**: Standalone GitHub `.exe` releases may perform a read-only HTTPS GET request to `https://api.github.com/repos/Taluv/ai-quota-hud/releases/latest` (unless disabled in menu). Microsoft Store MSIX builds rely solely on the Microsoft Store for updates and do not make GitHub update-check requests.

## Third-Party Trademarks

Antigravity, Claude, Claude Code, OpenAI, and Codex are trademarks of their respective owners. AI Quota HUD is an independent third-party developer utility and is not affiliated with or endorsed by Google, Anthropic, or OpenAI.

## Contact

For privacy questions or support, please open an issue at:
https://github.com/Taluv/ai-quota-hud/issues

---

## Chính sách quyền riêng tư (Tiếng Việt)

**AI Quota HUD** là công cụ mã nguồn mở chạy **100% cục bộ trên máy của bạn**:
- Không thu thập, lưu trữ hay gửi mã nguồn, prompt, API key hoặc dữ liệu sử dụng về máy chủ bên ngoài.
- Dữ liệu cài đặt và lịch sử quota 7 ngày chỉ lưu cục bộ trong `%LOCALAPPDATA%\AIQuotaHUD\`.
- Tính năng **Mobile Companion** (tùy chọn bật thủ công) chỉ truyền dữ liệu phần trăm quota trong mạng Wi-Fi / LAN nội bộ của bạn.
- Phiên bản phát hành qua **Microsoft Store (MSIX)** tắt cơ chế kiểm tra cập nhật từ GitHub và nhận cập nhật trực tiếp qua Microsoft Store.
