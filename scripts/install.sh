#!/usr/bin/env bash
set -euo pipefail

# One-line installer / updater for AI Quota HUD (macOS & Linux)
# Usage: curl -fsSL https://raw.githubusercontent.com/Taluv/ai-quota-hud/main/scripts/install.sh | bash

REPO="Taluv/ai-quota-hud"
OS="$(uname -s)"
TMP_DIR="$(mktemp -d)"
cleanup() { rm -rf "$TMP_DIR"; }
trap cleanup EXIT

if [[ "$OS" == "Darwin" ]]; then
  URL="https://github.com/${REPO}/releases/latest/download/AIQuotaHUD-macos-arm64.zip"
  ARCHIVE="${TMP_DIR}/AIQuotaHUD-macos-arm64.zip"
  echo "Downloading AI Quota HUD for macOS..."
  curl -fsSL "$URL" -o "$ARCHIVE"
  ditto -xk "$ARCHIVE" "$TMP_DIR"
  TARGET="/Applications/AIQuotaHUD.app"
  rm -rf "$TARGET"
  mv "${TMP_DIR}/AIQuotaHUD.app" "$TARGET"
  xattr -dr com.apple.quarantine "$TARGET" 2>/dev/null || true
  echo "Installed to ${TARGET}"
  open "$TARGET" || true
elif [[ "$OS" == "Linux" ]]; then
  URL="https://github.com/${REPO}/releases/latest/download/AIQuotaHUD-linux-x64.tar.gz"
  ARCHIVE="${TMP_DIR}/AIQuotaHUD-linux-x64.tar.gz"
  INSTALL_DIR="${HOME}/.local/bin"
  mkdir -p "$INSTALL_DIR"
  echo "Downloading AI Quota HUD for Linux..."
  curl -fsSL "$URL" -o "$ARCHIVE"
  tar -xzf "$ARCHIVE" -C "$TMP_DIR"
  chmod +x "${TMP_DIR}/AIQuotaHUD"
  mv "${TMP_DIR}/AIQuotaHUD" "${INSTALL_DIR}/AIQuotaHUD"
  echo "Installed to ${INSTALL_DIR}/AIQuotaHUD"
  echo "Run with: ${INSTALL_DIR}/AIQuotaHUD &"
else
  echo "Unsupported OS: $OS (use install.ps1 on Windows)" >&2
  exit 1
fi
