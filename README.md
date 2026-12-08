# AI Quota HUD

A lightweight corner overlay for **Windows, macOS, and Linux** that monitors your remaining AI coding quota across **Google Antigravity (`agy`)**, **Claude Code (`claude`)**, and **OpenAI Codex CLI (`codex`)** — always on top, with a System Tray / Menu Bar icon.

![AI Quota HUD Preview](assets/preview.png)

> **Disclaimer:** This is an unofficial community utility. It reads quota solely through each tool's officially documented CLI output, `statusLine` hook, or local session logs — no credential scraping or undocumented internal API probing.

## Features

- **3 AI Providers in One Corner Widget:**
  - **Antigravity (`AGY`)** — via `agy -p "/usage" --output-format json` (and optional `statusLine` cache).
  - **Claude Code (`CLD`)** — via official `statusLine` JSON hook (`~/.claude/settings.json`).
  - **Codex CLI (`CDX`)** — via official local session logs (`~/.codex/sessions/**/*.jsonl`, reading `token_count` / `rate_limits`).
- **2 Display Modes:**
  - **Expanded Card:** Filter tabs (`All | AGY | Claude | Codex`), per-bucket health bars (Green ≥ 50%, Amber 20–49%, Red < 20%), and live reset countdowns.
  - **Compact Pill:** Ultra-small single-line corner strip (`AGY 62% · CLD 58% · CDX 74%`). Double-click the header or click `▸` / `▾` to toggle.
- **Instant Corner Controls:**
  - `⇄` Snap Left / Right & `⇕` Snap Top / Bottom
  - Free drag-and-drop anywhere on screen
  - 1-click **Exit Demo** button in the header whenever Demo Mode is active
- **Smart 2-Way Alerts & Burn-Rate ETA:**
  - Low-quota balloon alert (default `< 20%`, configurable `10–30%`) with a quick suggestion of which healthy provider to switch to
  - Reset recovery alert when a quota bounces back to `>= 90%`
  - Live burn-rate estimate (`~25m left`) computed from recent local drain speed
- **Global Hotkeys, Ghost Mode & Auto-Start:**
  - `Ctrl+Shift+Q` (Windows) — instant show/hide HUD during screen sharing
  - `Ctrl+Shift+G` (Windows) / **Ghost Mode** — translucent click-through overlay so the HUD never blocks clicks underneath
  - **Run at Login** across Windows (`HKCU Run`), macOS (`LaunchAgent`), and Linux (`~/.config/autostart`)
- **Mobile Companion HUD (LAN QR):**
  - Turn any phone, iPad, or tablet on the same Wi-Fi into a live desk monitor via a built-in LAN server (`TcpListener` / Python `ThreadingHTTPServer`) and built-in QR scanner modal — no App Store install needed (supports Add to Home Screen & Screen Wake Lock)
- **Inline Sparklines & 7-Day Local History:**
  - Mini sparkline trend curve next to every bucket % and a 7-day local usage summary (`peak coding hour` + `% consumed` per provider)
- **Built-In Update Checker & 1-Line Installers:**
  - Quietly checks GitHub Releases once every 24h and shows a tiny `↑ vX.Y` pill when a new version drops
- **Multi-Language UI (Live Switching):**
  - Default **English**, with instant switching via right-click or System Tray to **Tiếng Việt**, **中文 (简体)**, **日本語**, **한국어**, **Español**, and **Français**.
- **Cross-Platform Native Builds:**
  - **Windows:** Native C# WPF executable (~191 KB, zero extra runtime/SDK required).
  - **macOS & Linux:** PySide6 implementation (`crossplatform/`) with automated GitHub Actions builds.

## Screenshots

### Desktop Corner Placement & Tray Badge
![Desktop Corner Overlay](assets/demo-desktop.png)

### Per-Provider Filter Tabs
![Per-Provider Tabs](assets/demo-tabs.png)

### Color-Coded Health Alerts & 1-Click Setup
![Alerts and 1-Click Setup](assets/demo-states.png)

### Mobile Companion HUD (LAN QR)
![Mobile Companion QR HUD](assets/demo-mobile-qr.png)

### Smart Alerts, Burn-Rate ETA & 7-Day Stats
![Smart Alerts and 7-Day Stats](assets/demo-alerts-stats.png)

## Quick Start

### 1-Line Install / Update
- **Windows (PowerShell):**
  ```powershell
  irm https://raw.githubusercontent.com/Taluv/ai-quota-hud/main/scripts/install.ps1 | iex
  ```
- **macOS / Linux:**
  ```bash
  curl -fsSL https://raw.githubusercontent.com/Taluv/ai-quota-hud/main/scripts/install.sh | bash
  ```
- **Package Manager Manifests** (included under `packaging/`):
  - **Scoop (Windows):** `scoop install https://raw.githubusercontent.com/Taluv/ai-quota-hud/main/packaging/scoop/ai-quota-hud.json`
  - **Homebrew (macOS):** `brew install --cask https://raw.githubusercontent.com/Taluv/ai-quota-hud/main/packaging/homebrew/ai-quota-hud.rb`
  - **WinGet template:** `packaging/winget/Taluv.AIQuotaHUD.yaml`

### Windows
1. Download `AIQuotaHUD-windows-x64.exe` (or `AIQuotaHUD.exe`) from the **Releases** page and double-click to run.
2. Or build locally using the built-in Windows C# compiler (no .NET SDK needed):
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\build.ps1
   ```

### macOS
1. Download `AIQuotaHUD-macos-arm64.zip` from **Releases**, unzip, and open `AIQuotaHUD.app` (on first launch, right-click → **Open** if Gatekeeper prompts for an unsigned app).
2. Or run directly from source:
   ```bash
   python3 -m pip install -r crossplatform/requirements.txt
   python3 crossplatform/main.py
   ```

### Linux
1. Download `AIQuotaHUD-linux-x64.tar.gz` from **Releases**, extract, and run:
   ```bash
   tar -xzf AIQuotaHUD-linux-x64.tar.gz
   chmod +x AIQuotaHUD
   ./AIQuotaHUD
   ```
2. Or run directly from source:
   ```bash
   python3 -m pip install -r crossplatform/requirements.txt
   python3 crossplatform/main.py
   ```

## Connecting Each Provider

### 1. Google Antigravity (`agy`)
Install the official Antigravity CLI and sign in once:

- **Windows (PowerShell):**
  ```powershell
  irm https://antigravity.google/cli/install.ps1 | iex
  agy
  ```
- **macOS / Linux:**
  ```bash
  curl -fsSL https://antigravity.google/cli/install.sh | sh
  agy
  ```

*(You can also click **Install agy** / **Sign in agy** directly inside the HUD.)*

### 2. Claude Code (`claude`)
Click **Connect Claude** directly on the HUD:
- On **Windows**, it creates `%LOCALAPPDATA%\AIQuotaHUD\statusline-claude.ps1` and safely merges `statusLine` into `%USERPROFILE%\.claude\settings.json` (with a `.bak` backup).
- On **macOS / Linux**, it creates `statusline-claude.sh` in the app config folder (`~/Library/Application Support/AIQuotaHUD/` on macOS, `~/.config/ai-quota-hud/` on Linux) and safely merges `statusLine` into `~/.claude/settings.json` (with a `.bak` backup).

Once connected, Claude Code pushes live `rate_limits` (`five_hour`, `seven_day`, `spend_limit`) automatically after each turn.

### 3. OpenAI Codex CLI (`codex`)
No extra setup needed! As soon as you chat in Codex CLI, the HUD automatically reads the newest `rate_limits` entry from `~/.codex/sessions/**/*.jsonl`.

## Automated Multi-OS Releases (GitHub Actions)
- **CI (`.github/workflows/ci.yml`):** Automatically builds & self-tests Windows C# and runs Python unit tests on Ubuntu and macOS on every push/PR to `main`.
- **Multi-OS Release (`.github/workflows/release.yml`):** Pushing any version tag (e.g., `git tag v1.1.0 && git push origin v1.1.0`) automatically builds and publishes:
  - `AIQuotaHUD-windows-x64.exe`
  - `AIQuotaHUD-macos-arm64.zip`
  - `AIQuotaHUD-linux-x64.tar.gz`
