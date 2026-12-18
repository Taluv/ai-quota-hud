from __future__ import annotations

import json
import os
import shutil
import stat
import subprocess
import sys
import urllib.request
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
from pathlib import Path
from typing import Dict, List, Optional, Tuple

from . import i18n
from .models import (
    AppSettings,
    MultiQuotaSnapshot,
    ProviderId,
    ProviderSnapshot,
    ProviderStatus,
    get_agy_cache_path,
    get_claude_bridge_script_path,
    get_claude_cache_path,
)
from .parsers import (
    parse_antigravity,
    parse_claude_local_sessions,
    parse_claude_oauth_usage,
    parse_claude_statusline,
    parse_codex_jsonl_lines,
    parse_codex_wham_usage,
)

POSIX_CLAUDE_BRIDGE_CONTENT = """#!/usr/bin/env bash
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
        parts.append(f"5h:{round(100 - float(fh[\\"used_percentage\\"]))}%")
    sd = rl.get("seven_day") or {}
    if sd.get("used_percentage") is not None:
        parts.append(f"7d:{round(100 - float(sd[\\"used_percentage\\"]))}%")
    if parts:
        print(" | ".join(parts))
except Exception:
    pass
' 2>/dev/null || true
fi
"""


def _looks_like_auth_error(text: str) -> bool:
    low = (text or "").lower()
    return any(
        kw in low
        for kw in (
            "not logged in",
            "not authenticated",
            "unauthorized",
            "please sign in",
            "login required",
            "authenticate",
            "credentials",
        )
    )


def _short_error(raw: str, timed_out: bool) -> str:
    if timed_out:
        return "Lệnh agy phản hồi quá lâu (timeout)."
    single = " ".join((raw or "").split()).strip()
    if not single:
        return "Không đọc được quota từ agy."
    return single[:87] + "..." if len(single) > 90 else single


class AntigravityProvider:
    id = ProviderId.ANTIGRAVITY

    @staticmethod
    def find_executable(settings: Optional[AppSettings] = None) -> str:
        if settings and settings.agy_path:
            custom = Path(settings.agy_path.strip()).expanduser()
            if custom.is_file():
                return str(custom)

        found = shutil.which("agy")
        if found:
            return found

        home = Path.home()
        candidates = [
            home / ".local" / "bin" / "agy",
            home / "Library" / "Application Support" / "agy" / "bin" / "agy",
            Path("/opt/homebrew/bin/agy"),
            Path("/usr/local/bin/agy"),
        ]
        if sys.platform.startswith("win"):
            local_app_data = Path(os.environ.get("LOCALAPPDATA") or str(home / "AppData" / "Local"))
            candidates.extend(
                [
                    local_app_data / "agy" / "bin" / "agy.exe",
                    local_app_data / "agy" / "bin" / "agy.cmd",
                    local_app_data / "Antigravity" / "agy.exe",
                ]
            )

        for cand in candidates:
            if cand.is_file():
                return str(cand)
        return ""

    @staticmethod
    def _read_fresh_cache() -> Optional[ProviderSnapshot]:
        cache_path = get_agy_cache_path()
        if not cache_path.is_file():
            return None
        try:
            mtime = datetime.fromtimestamp(cache_path.stat().st_mtime, tz=timezone.utc)
            if (datetime.now(timezone.utc) - mtime).total_seconds() > 120:
                return None
            raw = cache_path.read_text(encoding="utf-8", errors="replace")
            if not raw.strip():
                return None
            snap = parse_antigravity(raw, source="statusline")
            if snap.status == ProviderStatus.OK and snap.buckets:
                snap.fetched_at_utc = mtime
                return snap
        except Exception:
            pass
        return None

    @staticmethod
    def _run_cli(exe_path: str, args: List[str]) -> Tuple[int, str, str, bool]:
        kwargs = {
            "capture_output": True,
            "text": True,
            "encoding": "utf-8",
            "errors": "replace",
            "timeout": 20,
        }
        if sys.platform.startswith("win"):
            kwargs["creationflags"] = getattr(subprocess, "CREATE_NO_WINDOW", 0)
        try:
            proc = subprocess.run([exe_path] + args, **kwargs)
            return proc.returncode, proc.stdout or "", proc.stderr or "", False
        except subprocess.TimeoutExpired as exc:
            out = exc.stdout.decode("utf-8", errors="replace") if isinstance(exc.stdout, bytes) else (exc.stdout or "")
            err = exc.stderr.decode("utf-8", errors="replace") if isinstance(exc.stderr, bytes) else (exc.stderr or "")
            return -1, out, err, True
        except Exception as exc:
            return -1, "", str(exc), False

    def fetch(self, settings: Optional[AppSettings] = None) -> ProviderSnapshot:
        cached = self._read_fresh_cache()
        if cached is not None:
            return cached

        exe = self.find_executable(settings)
        if not exe:
            snap = ProviderSnapshot.create_default(ProviderId.ANTIGRAVITY)
            snap.status = ProviderStatus.NOT_INSTALLED
            snap.message_key = "msg_agy_not_installed"
            snap.message = i18n.t("msg_agy_not_installed")
            return snap

        _rc1, out1, err1, to1 = self._run_cli(exe, ["-p", "/usage", "--output-format", "json"])
        parsed1 = parse_antigravity(out1, source="agy")
        if parsed1.status == ProviderStatus.OK and parsed1.buckets:
            return parsed1

        if _looks_like_auth_error(out1 + "\n" + err1):
            auth_snap = ProviderSnapshot.create_default(ProviderId.ANTIGRAVITY)
            auth_snap.status = ProviderStatus.NEEDS_SETUP
            auth_snap.message_key = "msg_agy_needs_login"
            auth_snap.message = i18n.t("msg_agy_needs_login")
            return auth_snap

        _rc2, out2, err2, to2 = self._run_cli(exe, ["usage", "--json"])
        parsed2 = parse_antigravity(out2, source="agy")
        if parsed2.status == ProviderStatus.OK and parsed2.buckets:
            return parsed2

        if _looks_like_auth_error(out2 + "\n" + err2):
            auth_snap2 = ProviderSnapshot.create_default(ProviderId.ANTIGRAVITY)
            auth_snap2.status = ProviderStatus.NEEDS_SETUP
            auth_snap2.message_key = "msg_agy_needs_login"
            auth_snap2.message = i18n.t("msg_agy_needs_login")
            return auth_snap2

        err_snap = ProviderSnapshot.create_default(ProviderId.ANTIGRAVITY)
        err_snap.status = ProviderStatus.ERROR
        snippet = err1 or out1 or err2 or out2
        if to1 or to2:
            err_snap.message_key = "msg_agy_timeout"
            err_snap.message = i18n.t("msg_agy_timeout")
        elif not (snippet or "").strip():
            err_snap.message_key = "msg_agy_read_fail"
            err_snap.message = i18n.t("msg_agy_read_fail")
        else:
            err_snap.message = _short_error(snippet, False)
        return err_snap


class ClaudeProvider:
    id = ProviderId.CLAUDE

    @staticmethod
    def _claude_dir() -> Path:
        return Path.home() / ".claude"

    @staticmethod
    def _claude_settings_path() -> Path:
        return Path.home() / ".claude" / "settings.json"

    @classmethod
    def is_installed(cls) -> bool:
        if cls._claude_dir().is_dir():
            return True
        return shutil.which("claude") is not None

    @classmethod
    def is_bridge_configured(cls) -> bool:
        settings_path = cls._claude_settings_path()
        if not settings_path.is_file():
            return False
        try:
            text = settings_path.read_text(encoding="utf-8", errors="replace")
            return "statusline-claude" in text.lower()
        except Exception:
            return False

    @classmethod
    def _try_fetch_oauth_usage(cls, oauth_cache_path: Path) -> Optional[ProviderSnapshot]:
        cred_path = cls._claude_dir() / ".credentials.json"
        if not cred_path.is_file():
            return None
        try:
            cred = json.loads(cred_path.read_text(encoding="utf-8", errors="replace"))
            oauth = cred.get("claudeAiOauth") or {}
            token = (oauth.get("accessToken") or oauth.get("access_token") or "").strip()
            sub_type = str(oauth.get("subscriptionType") or oauth.get("rateLimitTier") or "").strip()
            if not token:
                return None
        except Exception:
            return None

        now = datetime.now(timezone.utc)
        if oauth_cache_path.is_file():
            try:
                mtime = datetime.fromtimestamp(oauth_cache_path.stat().st_mtime, tz=timezone.utc)
                if (now - mtime).total_seconds() <= 180:
                    snap = parse_claude_oauth_usage(
                        oauth_cache_path.read_text(encoding="utf-8", errors="replace"),
                        fetched_at_utc=mtime,
                        subscription_type=sub_type,
                    )
                    if snap.status == ProviderStatus.OK and snap.buckets:
                        return snap
            except Exception:
                pass

        try:
            req = urllib.request.Request("https://api.anthropic.com/api/oauth/usage")
            req.add_header("Authorization", f"Bearer {token}")
            req.add_header("anthropic-beta", "oauth-2025-04-20")
            req.add_header("User-Agent", "claude-code/2.1.347")
            req.add_header("Accept", "application/json")
            with urllib.request.urlopen(req, timeout=8) as resp:
                body = resp.read().decode("utf-8", errors="replace")
            snap = parse_claude_oauth_usage(body, fetched_at_utc=now, subscription_type=sub_type)
            if snap.status == ProviderStatus.OK and snap.buckets:
                try:
                    oauth_cache_path.parent.mkdir(parents=True, exist_ok=True)
                    oauth_cache_path.write_text(body, encoding="utf-8")
                except Exception:
                    pass
                return snap
        except Exception:
            if oauth_cache_path.is_file():
                try:
                    mtime = datetime.fromtimestamp(oauth_cache_path.stat().st_mtime, tz=timezone.utc)
                    if (now - mtime).total_seconds() <= 1800:
                        snap = parse_claude_oauth_usage(
                            oauth_cache_path.read_text(encoding="utf-8", errors="replace"),
                            fetched_at_utc=mtime,
                            subscription_type=sub_type,
                        )
                        if snap.status == ProviderStatus.OK and snap.buckets:
                            return snap
                except Exception:
                    pass
        return None

    @staticmethod
    def _to_extended_path(path: Path) -> Path:
        raw = str(path)
        if os.name != "nt" or raw.startswith("\\\\?\\"):
            return path
        try:
            resolved = os.path.abspath(raw) if len(raw) < 248 else raw
        except OSError:
            resolved = raw
        if resolved.startswith("\\\\"):
            return Path("\\\\?\\UNC\\" + resolved[2:])
        return Path("\\\\?\\" + resolved)

    @staticmethod
    def _read_plan_tier_from_claude_config() -> str:
        try:
            cfg = Path.home() / ".claude.json"
            if not cfg.is_file():
                return ""
            data = json.loads(cfg.read_text(encoding="utf-8", errors="replace"))
            oa = data.get("oauthAccount") or {}
            rate_tier = str(oa.get("userRateLimitTier") or oa.get("organizationRateLimitTier") or "")
            org_type = str(oa.get("organizationType") or "")
            if "max" in rate_tier.lower():
                return rate_tier
            return org_type or rate_tier
        except Exception:
            return ""

    @classmethod
    def _try_fetch_local_project_sessions(cls) -> Optional[ProviderSnapshot]:
        try:
            projects_dir = cls._to_extended_path(cls._claude_dir() / "projects")
            if not projects_dir.is_dir():
                return None
            cutoff_ts = datetime.now(timezone.utc).timestamp() - 7 * 86400
            dated_files: List[Tuple[float, Path]] = []
            for root, _, names in os.walk(str(projects_dir)):
                for name in names:
                    if not name.lower().endswith(".jsonl"):
                        continue
                    fp = cls._to_extended_path(Path(root) / name)
                    try:
                        mtime = fp.stat().st_mtime
                        if mtime >= cutoff_ts:
                            dated_files.append((mtime, fp))
                    except OSError:
                        continue
            dated_files.sort(key=lambda item: item[0], reverse=True)
            files = [item[1] for item in dated_files[:25]]
            if not files:
                return None
            snap = parse_claude_local_sessions(files, plan_tier=cls._read_plan_tier_from_claude_config())
            if snap.status == ProviderStatus.OK and snap.buckets:
                return snap
        except Exception:
            pass
        return None

    def fetch(self, settings: Optional[AppSettings] = None) -> ProviderSnapshot:
        cache_path = get_claude_cache_path()
        parsed_statusline: Optional[ProviderSnapshot] = None
        if cache_path.is_file():
            try:
                mtime = datetime.fromtimestamp(cache_path.stat().st_mtime, tz=timezone.utc)
                raw = cache_path.read_text(encoding="utf-8", errors="replace")
                if raw.strip():
                    parsed_statusline = parse_claude_statusline(raw, fetched_at_utc=mtime)
                    age = (datetime.now(timezone.utc) - mtime).total_seconds()
                    if parsed_statusline.status == ProviderStatus.OK and age <= 300:
                        return parsed_statusline
            except Exception:
                pass

        oauth_snap = self._try_fetch_oauth_usage(cache_path.parent / "claude_oauth_cache.json")
        if oauth_snap is not None and oauth_snap.status == ProviderStatus.OK and oauth_snap.buckets:
            return oauth_snap

        if parsed_statusline is not None and parsed_statusline.status == ProviderStatus.OK:
            return parsed_statusline

        local_snap = self._try_fetch_local_project_sessions()
        if local_snap is not None and local_snap.status == ProviderStatus.OK and local_snap.buckets:
            return local_snap

        if parsed_statusline is not None and parsed_statusline.status == ProviderStatus.WAITING_FOR_DATA:
            return parsed_statusline

        if not self.is_installed():
            snap = ProviderSnapshot.create_default(ProviderId.CLAUDE)
            snap.status = ProviderStatus.NOT_INSTALLED
            snap.message_key = "msg_claude_not_installed"
            snap.message = i18n.t("msg_claude_not_installed")
            return snap

        if self.is_bridge_configured():
            snap = ProviderSnapshot.create_default(ProviderId.CLAUDE)
            snap.status = ProviderStatus.WAITING_FOR_DATA
            snap.message_key = "msg_claude_waiting"
            snap.message = i18n.t("msg_claude_waiting")
            return snap

        snap = ProviderSnapshot.create_default(ProviderId.CLAUDE)
        snap.status = ProviderStatus.NEEDS_SETUP
        snap.message_key = "msg_claude_needs_setup"
        snap.message = i18n.t("msg_claude_needs_setup")
        return snap

    @classmethod
    def configure_statusline_bridge(
        cls,
        settings_path: Optional[Path] = None,
        script_path: Optional[Path] = None,
    ) -> Tuple[bool, str]:
        try:
            target_script = script_path or get_claude_bridge_script_path()
            target_script.parent.mkdir(parents=True, exist_ok=True)
            target_script.write_text(POSIX_CLAUDE_BRIDGE_CONTENT, encoding="utf-8")
            try:
                mode = target_script.stat().st_mode
                target_script.chmod(mode | stat.S_IXUSR | stat.S_IXGRP | stat.S_IXOTH)
            except Exception:
                pass

            target_settings = settings_path or cls._claude_settings_path()
            target_settings.parent.mkdir(parents=True, exist_ok=True)

            data: Dict[str, object] = {}
            if target_settings.is_file():
                try:
                    shutil.copy2(target_settings, Path(str(target_settings) + ".bak"))
                except Exception:
                    pass
                try:
                    loaded = json.loads(target_settings.read_text(encoding="utf-8"))
                    if isinstance(loaded, dict):
                        data = loaded
                except Exception:
                    data = {}

            data["statusLine"] = {
                "type": "command",
                "command": f'"{target_script}"',
            }
            target_settings.write_text(json.dumps(data, indent=2), encoding="utf-8")
            return True, "Đã cấu hình statusLine cho Claude Code!"
        except Exception as exc:
            return False, f"Lỗi cấu hình Claude: {exc}"


class CodexProvider:
    id = ProviderId.CODEX

    def __init__(self, codex_dir: Optional[Path] = None) -> None:
        self._codex_dir = codex_dir

    def _get_codex_dir(self) -> Path:
        return self._codex_dir or (Path.home() / ".codex")

    def is_installed(self) -> bool:
        if self._get_codex_dir().is_dir():
            return True
        return shutil.which("codex") is not None

    def _try_fetch_wham_usage_api(self) -> Optional[ProviderSnapshot]:
        auth_path = self._get_codex_dir() / "auth.json"
        if not auth_path.is_file():
            return None
        try:
            auth = json.loads(auth_path.read_text(encoding="utf-8", errors="replace"))
            tokens = auth.get("tokens") or {}
            token = (tokens.get("access_token") or "").strip()
            account_id = (tokens.get("account_id") or "").strip()
            if not token:
                return None

            req = urllib.request.Request("https://chatgpt.com/backend-api/wham/usage")
            req.add_header("Authorization", f"Bearer {token}")
            if account_id:
                req.add_header("ChatGPT-Account-Id", account_id)
            req.add_header("User-Agent", "codex_cli_rs/0.0.0")
            req.add_header("Accept", "application/json")
            with urllib.request.urlopen(req, timeout=8) as resp:
                body = resp.read().decode("utf-8", errors="replace")
            snap = parse_codex_wham_usage(body, fetched_at_utc=datetime.now(timezone.utc))
            if snap.status == ProviderStatus.OK and snap.buckets:
                return snap
        except Exception:
            pass
        return None

    def fetch(self, settings: Optional[AppSettings] = None) -> ProviderSnapshot:
        live_snap = self._try_fetch_wham_usage_api()
        if live_snap is not None and live_snap.status == ProviderStatus.OK and live_snap.buckets:
            return live_snap

        sessions_dir = self._get_codex_dir() / "sessions"
        if sessions_dir.is_dir():
            try:
                files = sorted(
                    sessions_dir.rglob("*.jsonl"),
                    key=lambda p: p.stat().st_mtime,
                    reverse=True,
                )
                fallback_waiting: Optional[ProviderSnapshot] = None
                for path in files[:5]:
                    mtime = datetime.fromtimestamp(path.stat().st_mtime, tz=timezone.utc)
                    lines = path.read_text(encoding="utf-8", errors="replace").splitlines()
                    parsed = parse_codex_jsonl_lines(lines, fetched_at_utc=mtime)
                    if parsed.status == ProviderStatus.OK and parsed.buckets:
                        return parsed
                    if fallback_waiting is None:
                        fallback_waiting = parsed
                if fallback_waiting is not None:
                    return fallback_waiting
            except Exception:
                pass

        if self.is_installed():
            snap = ProviderSnapshot.create_default(ProviderId.CODEX)
            snap.status = ProviderStatus.WAITING_FOR_DATA
            snap.message_key = "msg_codex_waiting"
            snap.message = i18n.t("msg_codex_waiting")
            return snap

        snap = ProviderSnapshot.create_default(ProviderId.CODEX)
        snap.status = ProviderStatus.NOT_INSTALLED
        snap.message_key = "msg_codex_not_installed"
        snap.message = i18n.t("msg_codex_not_installed")
        return snap


class QuotaAggregator:
    @staticmethod
    def fetch_all(settings: Optional[AppSettings] = None) -> MultiQuotaSnapshot:
        if settings and settings.demo_mode:
            return MultiQuotaSnapshot.create_demo()

        providers = []
        if settings is None or settings.enable_antigravity:
            providers.append(AntigravityProvider())
        if settings is None or settings.enable_claude:
            providers.append(ClaudeProvider())
        if settings is None or settings.enable_codex:
            providers.append(CodexProvider())

        result = MultiQuotaSnapshot(is_demo=False, fetched_at_utc=datetime.now(timezone.utc))
        if not providers:
            return result

        def _run_one(prov) -> ProviderSnapshot:
            try:
                return prov.fetch(settings)
            except Exception as exc:
                err = ProviderSnapshot.create_default(prov.id)
                err.status = ProviderStatus.ERROR
                err.message = str(exc)
                return err

        with ThreadPoolExecutor(max_workers=len(providers)) as pool:
            result.providers = list(pool.map(_run_one, providers))
        return result
