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
CACHE_FILE="$CACHE_DIR/agy_quota.json"
TMP_FILE="$CACHE_FILE.tmp.$$"

printf '%s' "$RAW" > "$TMP_FILE" && mv -f "$TMP_FILE" "$CACHE_FILE"

if command -v python3 >/dev/null 2>&1; then
  printf '%s' "$RAW" | python3 -c '
import json, sys
try:
    d = json.load(sys.stdin)
    q = d.get("quota") or {}
    parts = []
    for k, v in q.items():
        if isinstance(v, dict) and v.get("remaining_fraction") is not None:
            parts.append(f"{k}: {round(float(v[\"remaining_fraction\"]) * 100)}%")
    if parts:
        print(" | ".join(parts))
except Exception:
    pass
' 2>/dev/null || true
fi
