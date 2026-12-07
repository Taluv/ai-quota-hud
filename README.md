# AI Quota HUD

A lightweight, native Windows WPF corner overlay that monitors your remaining AI coding quota across **Google Antigravity (`agy`)**, **Claude Code (`claude`)**, and **OpenAI Codex CLI (`codex`)** — always on top, zero-dependency `.exe`, with a System Tray icon.

![AI Quota HUD Preview](assets/preview.png)

> **Disclaimer:** This is an unofficial community utility. It reads quota solely through each tool's officially documented CLI output, `statusLine` hook, or local session logs — no credential scraping or undocumented internal API probing.

## Features

- **3 AI Providers in One Corner Widget:**
  - **Antigravity (`AGY`)** — via `agy -p "/usage" --output-format json` (and optional `statusLine` cache).
  - **Claude Code (`CLD`)** — via official `statusLine` JSON hook (`~/.claude/settings.json`).
  - **Codex CLI (`CDX`)** — via official local session logs (`~/.codex/sessions/**/*.jsonl`, reading `token_count` / `rate_limits`).
- **2 Display Modes:**
  - **Expanded Card:** Filter tabs (`All | AGY | Claude | Codex`), per-bucket health bars (Green ≥ 50%, Amber 20–49%, Red < 20%), and live reset countdowns.
  - **Compact Pill:** Ultra-small single-line corner strip (`AGY 84% · CLD 58% · CDX 74%`). Double-click the header or click `▸` / `▾` to toggle.
- **Instant Corner Controls:**
  - `⇄` Snap Left / Right
  - `⇕` Snap Top / Bottom
  - Free drag-and-drop anywhere on screen
  - 1-click **Thoát Demo** button in the header whenever Demo Mode is active
- **System Tray & Smart Visibility:**
  - Color-coded tray badge reflecting your lowest active quota
  - Configurable polling interval (`30s` / `1m` / `2m` / `5m`), opacity, provider toggles, **"Only show when AI app is running"**, and **"Run at Windows startup"**.

## Quick Start

### Option A: Download Release (for GitHub users)
Download `AIQuotaHUD.exe` from the **Releases** page and double-click to run.

### Option B: Build Locally (No .NET SDK Required)
Windows includes the .NET Framework C# compiler (`csc.exe`) out of the box:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

The standalone binary is output to `dist\AIQuotaHUD.exe`.

## Connecting Each Provider

### 1. Google Antigravity (`agy`)
Install the official Antigravity CLI and sign in once:

```powershell
irm https://antigravity.google/cli/install.ps1 | iex
agy
```

*(You can also click **Cài agy** / **Đăng nhập agy** directly inside the HUD.)*

### 2. Claude Code (`claude`)
Click **Kết nối Claude** directly on the HUD (it writes a local bridge script to `%LOCALAPPDATA%\AIQuotaHUD\statusline-claude.ps1` and safely merges `statusLine` into `~/.claude/settings.json` with a `.bak` backup).

Or configure `~/.claude/settings.json` manually:

```json
{
  "statusLine": {
    "type": "command",
    "command": "powershell -NoProfile -ExecutionPolicy Bypass -File \"<path-to-repo>\\scripts\\statusline-claude.ps1\""
  }
}
```

Once connected, Claude Code pushes live `rate_limits` (`five_hour`, `seven_day`, `spend_limit`) automatically after each turn.

### 3. OpenAI Codex CLI (`codex`)
No extra setup needed! As soon as you chat in Codex CLI, the HUD automatically reads the newest `rate_limits` entry from `%USERPROFILE%\.codex\sessions\**\*.jsonl` (opened with `FileShare.ReadWrite` so active sessions are never locked).

## Publishing to GitHub
- `dist/` is excluded via `.gitignore` — attach `dist\AIQuotaHUD.exe` to a **GitHub Release** instead of committing binaries to Git.
- Personal settings and cached quota files are stored in `%LOCALAPPDATA%\AIQuotaHUD\`, never inside the repository.
