#!/usr/bin/env bash
set -u

RAW="$(cat)"
[ -z "${RAW// /}" ] && exit 0

OS_NAME="$(uname -s 2>/dev/null || echo Linux)"
if [ "$OS_NAME" = "Darwin" ]; then
  CACHE_DIR="$HOME/Library/Application Support/AIQuotaHUD"
else
  CACHE_DIR="${XDG_CONFIG_HOME:-$HOME/.config}/ai-quota-hud"
fi

mkdir -p "$CACHE_DIR"
CACHE_FILE="$CACHE_DIR/claude_quota.json"
TMP_FILE="$CACHE_FILE.tmp.$$"

printf '%s' "$RAW" > "$TMP_FILE" && mv -f "$TMP_FILE" "$CACHE_FILE"

if command -v python3 >/dev/null 2>&1; then
  printf '%s' "$RAW" | python3 -c '
import json, sys
try:
    d = json.load(sys.stdin)
    parts = []
    m = d.get("model") or {}
    if m.get("display_name"):
        parts.append(str(m["display_name"]))
    rl = d.get("rate_limits") or {}
    fh = rl.get("five_hour") or {}
    if fh.get("used_percentage") is not None:
        parts.append(f"5h:{round(100 - float(fh[\"used_percentage\"]))}%")
    sd = rl.get("seven_day") or {}
    if sd.get("used_percentage") is not None:
        parts.append(f"7d:{round(100 - float(sd[\"used_percentage\"]))}%")
    if parts:
        print(" | ".join(parts))
except Exception:
    pass
' 2>/dev/null || true
fi
