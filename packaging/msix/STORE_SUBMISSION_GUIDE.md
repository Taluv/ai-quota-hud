# Hướng dẫn đóng gói & đẩy **AI Quota HUD** lên Microsoft Store

Repo đã được chuẩn bị sẵn toàn bộ thay đổi cần thiết để đạt chuẩn duyệt Microsoft Store (bản MSIX `runFullTrust`):
- Tự động nhận diện môi trường MSIX (`AppSettings.IsRunningAsMsix()`): tắt kiểm tra cập nhật GitHub trong Store build và chuyển nút *Run at Login* sang mở **Windows Startup Apps** (`ms-settings:startupapps`) thay vì ghi trực tiếp Registry.
- Bộ icon gốc (`packaging/msix/Assets/`) không chứa logo bên thứ ba.
- Chính sách quyền riêng tư (`PRIVACY.md`) sẵn sàng gắn vào Store Listing.
- Workflow GitHub Actions (`.github/workflows/msix.yml`) tự build file `.msix` bằng `makeappx.exe` trên Windows runner (bạn **không cần** cài Windows SDK nặng máy ở local).

---

## Bước 1: Đăng ký tài khoản Microsoft Store Developer (Miễn phí)

1. Truy cập cổng đăng ký chính thức cho dev cá nhân: **https://storedeveloper.microsoft.com**
   *(Lưu ý vào đúng cổng này để được miễn phí hoàn toàn lệ phí $19 trước đây).*
2. Đăng nhập bằng tài khoản Microsoft cá nhân, chụp CCCD/Hộ chiếu + selfie xác minh danh tính theo hướng dẫn.

---

## Bước 2: Tạo App & lấy thông số Identity từ Partner Center

1. Vào **Windows & Xbox** → **Apps and games** → **New product** → **MSIX or PWA app**.
2. Đặt tên app (ví dụ: `AI Quota HUD` hoặc `AI Quota HUD - Usage Monitor` nếu trùng tên).
3. Vào **Product management → Product Identity** và copy 3 giá trị:
   - `Package/Identity/Name` (ví dụ: `12345Taluv.AIQuotaHUD`)
   - `Package/Identity/Publisher` (ví dụ: `CN=XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX`)
   - `Package/Properties/PublisherDisplayName` (tên hiển thị dev của bạn)

*(Mẹo: Bạn có thể lưu sẵn 3 giá trị này vào GitHub Repo **Settings → Secrets and variables → Actions → Variables** với tên `MSIX_IDENTITY_NAME`, `MSIX_PUBLISHER`, `MSIX_PUBLISHER_DISPLAY_NAME` để lần sau bấm tag `v*` là tự build chuẩn luôn!)*

---

## Bước 3: Build file `.msix` sạch trên GitHub Actions

1. Mở repo trên GitHub → tab **Actions** → chọn workflow **Build Microsoft Store MSIX**.
2. Nhấn **Run workflow** → dán `identity_name`, `publisher`, `publisher_display_name` vừa copy ở Bước 2 → đặt `version` (ví dụ `1.2.0.0`, lưu ý lần nộp sau version phải tăng lên, vd `1.2.1.0`).
3. Đợi ~1 phút → tải artifact `ai-quota-hud-msix-x64.zip`, giải nén sẽ được:
   - `AIQuotaHUD-store-x64.msix` (file gói Store **chưa cần tự ký**, Microsoft sẽ tự ký số miễn phí khi phát hành!)
   - `StoreIcon-300x300.png` (icon 300×300 để tải lên mục *Store logos*).

---

## Bước 4: Điền thông tin nộp duyệt (Copy-Paste nhanh)

### 1. Upload Package & Icon
- Tải `AIQuotaHUD-store-x64.msix` vào mục **Packages** (chọn **x64**).
- Tải `StoreIcon-300x300.png` + các ảnh demo trong thư mục `assets/` (`preview.png`, `demo-desktop.png`, `demo-mobile-qr.png`, `demo-alerts-stats.png`, `demo-tabs.png`) vào mục **Store listings**.
- **Privacy Policy URL**:
  `https://github.com/Taluv/ai-quota-hud/blob/main/PRIVACY.md`
- **Age ratings**: Chọn tất cả *No* (IARC 3+).

### 2. Notes for Certification (BẮT BUỘC vì có `runFullTrust`)
Copy nguyên đoạn tiếng Anh dưới đây dán vào ô **Submission options → Notes for certification**:

```text
AI Quota HUD is a lightweight open-source desktop utility (WPF/.NET Framework) that monitors remaining AI coding assistant usage quotas locally on the user's computer.

Why runFullTrust is required:
1. Local filesystem & loopback inspection: It reads local Claude Code quota cache files in %LOCALAPPDATA%, reads local Codex CLI JSONL session logs under %USERPROFILE%\.codex\sessions\, and queries local Antigravity IDE loopback status on 127.0.0.1.
2. Always-on-top HUD & Global Hotkeys: Registers desktop global hotkeys (Ctrl+Shift+Q / Ctrl+Shift+G) and Win32 extended window styles (WS_EX_TRANSPARENT) for click-through Ghost Mode over IDEs.
3. Optional LAN Companion Web HUD: When explicitly toggled on by the user, binds a local TcpListener socket on the local Wi-Fi network so a phone can monitor quotas without admin privileges.

Testing notes for reviewers:
- Launch the app and right-click the HUD or system tray icon to toggle "Demo Mode" (pre-populated sample data for Antigravity, Claude Code, and Codex CLI works immediately without external CLI tools installed).
- Use the Compact Pill toggle, 7-Day Stats view, Mobile QR dialog, and Ghost Mode hotkey (Ctrl+Shift+G) in Demo Mode.
```

### 3. Gợi ý chiến lược giá (Free vs Trả phí nhẹ)
- **Kênh 1 (Miễn phí kéo user & GitHub Stars)**: Đặt **Free** → lợi thế lớn nhất là có **chữ ký số Microsoft miễn phí**, xóa sạch cảnh báo xanh Windows SmartScreen khi người dùng tải về, kèm Dashboard thống kê lượt cài theo quốc gia.
- **Kênh 2 (Mô hình Open-Source Supporter như Files App / Screenbox)**: Code & bản `.exe` trên GitHub vẫn giữ miễn phí 100%, còn bản Store để giá **$1.99 – $2.99** (ghi rõ trong mô tả: *"Open-source on GitHub — buying on Microsoft Store supports development and gives you Microsoft-signed auto-updates without SmartScreen prompts"*).
