from __future__ import annotations

import json
import math
import os
import sys
from dataclasses import asdict, dataclass, field
from datetime import datetime, timedelta, timezone
from enum import Enum
from pathlib import Path
from typing import List, Optional

from . import i18n

APP_VERSION = "1.2.3"


class ProviderId(str, Enum):
    ANTIGRAVITY = "antigravity"
    CLAUDE = "claude"
    CODEX = "codex"


class ProviderStatus(str, Enum):
    OK = "ok"
    NOT_INSTALLED = "not_installed"
    NEEDS_SETUP = "needs_setup"
    WAITING_FOR_DATA = "waiting_for_data"
    ERROR = "error"


def clamp_fraction(value: float) -> float:
    try:
        v = float(value)
    except (TypeError, ValueError):
        return 0.0
    if math.isnan(v) or math.isinf(v):
        return 0.0
    if v < 0.0:
        return 0.0
    if v > 1.0:
        return 1.0
    return v


@dataclass
class QuotaBucket:
    id: str = ""
    display_name: str = ""
    window: str = ""
    remaining_fraction: float = 0.0
    reset_time_utc: Optional[datetime] = None
    reset_in_seconds: Optional[int] = None
    extra_note: str = ""
    disabled: bool = False

    def __post_init__(self) -> None:
        self.remaining_fraction = clamp_fraction(self.remaining_fraction)

    @property
    def percent(self) -> int:
        pct = int(round(self.remaining_fraction * 100.0))
        return max(0, min(100, pct))

    def is_third_party_bucket(self) -> bool:
        low = (self.id or "").lower()
        return low == "3p" or low.startswith("3p-") or low.startswith("3p_") or low.startswith("third-party")

    def get_reset_countdown_text(self, utc_now: Optional[datetime] = None) -> str:
        if utc_now is None:
            utc_now = datetime.now(timezone.utc)

        remaining: Optional[timedelta] = None
        if self.reset_time_utc is not None and self.reset_time_utc.year > 1971:
            diff = self.reset_time_utc - utc_now
            if diff.total_seconds() > 0:
                remaining = diff
            else:
                return i18n.t("reset_due")
        elif self.reset_in_seconds is not None and self.reset_in_seconds > 0:
            remaining = timedelta(seconds=int(self.reset_in_seconds))

        if remaining is None:
            return "—"

        return i18n.format_countdown(int(remaining.total_seconds()))


@dataclass
class ProviderSnapshot:
    provider: ProviderId
    display_name: str
    short_code: str
    accent_hex: str
    account: str = ""
    plan: str = ""
    fetched_at_utc: datetime = field(default_factory=lambda: datetime.now(timezone.utc))
    buckets: List[QuotaBucket] = field(default_factory=list)
    source: str = ""
    status: ProviderStatus = ProviderStatus.OK
    message: str = ""
    message_key: str = ""
    raw_output: str = ""

    def get_localized_message(self) -> str:
        if self.message_key:
            return i18n.t(self.message_key)
        return self.message

    def get_primary_bucket(self) -> Optional[QuotaBucket]:
        if not self.buckets:
            return None
        enabled = [b for b in self.buckets if not b.disabled]
        pool = enabled if enabled else self.buckets
        return min(pool, key=lambda b: b.remaining_fraction)

    def get_compact_buckets(self) -> List[QuotaBucket]:
        if not self.buckets:
            return []
        enabled = [b for b in self.buckets if not b.disabled]
        pool = enabled if enabled else self.buckets

        five_hour: Optional[QuotaBucket] = None
        weekly: Optional[QuotaBucket] = None

        for pass_idx in range(2):
            allow_3p = (pass_idx == 1) or (self.provider != ProviderId.ANTIGRAVITY)
            for b in pool:
                if not allow_3p and b.is_third_party_bucket():
                    continue
                bid = (b.id or "").lower()
                win = (b.window or "").lower()
                if five_hour is None and (
                    bid in ("five_hour", "primary")
                    or "5h" in bid
                    or "5-hour" in bid
                    or win.startswith("5h")
                    or win.startswith("5 hour")
                ):
                    five_hour = b
                    continue
                if weekly is None and (
                    bid in ("seven_day", "secondary")
                    or "weekly" in bid
                    or "7d" in bid
                    or win.startswith("7d")
                    or win.startswith("7 day")
                    or win.startswith("week")
                ):
                    weekly = b

        result: List[QuotaBucket] = []
        if weekly is not None:
            result.append(weekly)
        if five_hour is not None and five_hour is not weekly:
            result.append(five_hour)
        if result:
            return result

        for b in pool:
            if (b.id or "").lower() == "spend_limit" and len(pool) > 1:
                continue
            result.append(b)
            if len(result) >= 2:
                break
        if not result and pool:
            result.append(pool[0])
        return result

    @classmethod
    def create_default(cls, provider_id: ProviderId) -> "ProviderSnapshot":
        if provider_id == ProviderId.ANTIGRAVITY:
            return cls(
                provider=ProviderId.ANTIGRAVITY,
                display_name="Antigravity",
                short_code="AGY",
                accent_hex="#38BDF8",
            )
        if provider_id == ProviderId.CLAUDE:
            return cls(
                provider=ProviderId.CLAUDE,
                display_name="Claude",
                short_code="CLD",
                accent_hex="#F59E0B",
            )
        return cls(
            provider=ProviderId.CODEX,
            display_name="Codex",
            short_code="CDX",
            accent_hex="#10B981",
        )


@dataclass
class MultiQuotaSnapshot:
    providers: List[ProviderSnapshot] = field(default_factory=list)
    is_demo: bool = False
    fetched_at_utc: datetime = field(default_factory=lambda: datetime.now(timezone.utc))

    def get_by_id(self, provider_id: ProviderId) -> Optional[ProviderSnapshot]:
        for p in self.providers:
            if p.provider == provider_id:
                return p
        return None

    def get_worst_fraction(self) -> Optional[float]:
        worst: Optional[float] = None
        for p in self.providers:
            if p.status != ProviderStatus.OK:
                continue
            primary = p.get_primary_bucket()
            if primary is None:
                continue
            if worst is None or primary.remaining_fraction < worst:
                worst = primary.remaining_fraction
        return worst

    def count_ok_providers(self) -> int:
        return sum(1 for p in self.providers if p.status == ProviderStatus.OK and p.buckets)

    @classmethod
    def create_demo(cls) -> "MultiQuotaSnapshot":
        now = datetime.now(timezone.utc)

        agy = ProviderSnapshot.create_default(ProviderId.ANTIGRAVITY)
        agy.plan = "AI Pro (Demo)"
        agy.source = "demo"
        agy.status = ProviderStatus.OK
        agy.fetched_at_utc = now
        agy.buckets = [
            QuotaBucket(
                id="gemini-5h",
                display_name="Gemini 5h",
                window="5h",
                remaining_fraction=0.84,
                reset_time_utc=now + timedelta(hours=3, minutes=40),
            ),
            QuotaBucket(
                id="gemini-weekly",
                display_name="Gemini Weekly",
                window="7d",
                remaining_fraction=0.62,
                reset_time_utc=now + timedelta(days=2, hours=5),
            ),
        ]

        cld = ProviderSnapshot.create_default(ProviderId.CLAUDE)
        cld.plan = "Claude Opus (Demo)"
        cld.source = "demo"
        cld.status = ProviderStatus.OK
        cld.fetched_at_utc = now
        cld.buckets = [
            QuotaBucket(
                id="five_hour",
                display_name="Claude 5h",
                window="5h",
                remaining_fraction=0.58,
                reset_time_utc=now + timedelta(hours=2, minutes=15),
            ),
            QuotaBucket(
                id="seven_day",
                display_name="Claude Weekly",
                window="7d",
                remaining_fraction=0.71,
                reset_time_utc=now + timedelta(days=4, hours=8),
            ),
        ]

        cdx = ProviderSnapshot.create_default(ProviderId.CODEX)
        cdx.plan = "Codex Plus (Demo)"
        cdx.source = "demo"
        cdx.status = ProviderStatus.OK
        cdx.fetched_at_utc = now
        cdx.buckets = [
            QuotaBucket(
                id="primary",
                display_name="Codex 5h",
                window="5h",
                remaining_fraction=0.74,
                reset_time_utc=now + timedelta(hours=4, minutes=5),
            ),
            QuotaBucket(
                id="secondary",
                display_name="Codex Weekly",
                window="7d",
                remaining_fraction=0.88,
                reset_time_utc=now + timedelta(days=5, hours=12),
            ),
        ]

        return cls(providers=[agy, cld, cdx], is_demo=True, fetched_at_utc=now)


def get_app_data_dir() -> Path:
    if sys.platform == "darwin":
        return Path.home() / "Library" / "Application Support" / "AIQuotaHUD"
    if sys.platform.startswith("win"):
        local_app_data = os.environ.get("LOCALAPPDATA") or str(Path.home() / "AppData" / "Local")
        return Path(local_app_data) / "AIQuotaHUD"
    xdg = os.environ.get("XDG_CONFIG_HOME")
    base = Path(xdg) if xdg else (Path.home() / ".config")
    return base / "ai-quota-hud"


def get_settings_path() -> Path:
    return get_app_data_dir() / "settings.json"


def get_agy_cache_path() -> Path:
    return get_app_data_dir() / "agy_quota.json"


def get_claude_cache_path() -> Path:
    return get_app_data_dir() / "claude_quota.json"


def get_claude_bridge_script_path() -> Path:
    return get_app_data_dir() / "statusline-claude.sh"


def get_history_path() -> Path:
    return get_app_data_dir() / "history.json"


def get_update_cache_path() -> Path:
    return get_app_data_dir() / "update_cache.json"


def _startup_plist_path() -> Path:
    return Path.home() / "Library" / "LaunchAgents" / "com.taluv.ai-quota-hud.plist"


def _startup_desktop_path() -> Path:
    xdg = os.environ.get("XDG_CONFIG_HOME")
    base = Path(xdg) if xdg else (Path.home() / ".config")
    return base / "autostart" / "ai-quota-hud.desktop"


def _resolve_startup_command() -> List[str]:
    if getattr(sys, "frozen", False):
        return [sys.executable]
    main_script = str(Path(__file__).resolve().parents[1] / "main.py")
    return [sys.executable, main_script]


def is_startup_enabled() -> bool:
    try:
        if sys.platform == "darwin":
            return _startup_plist_path().is_file()
        if sys.platform.startswith("win"):
            import winreg

            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Microsoft\Windows\CurrentVersion\Run", 0, winreg.KEY_READ) as key:
                val, _ = winreg.QueryValueEx(key, "AIQuotaHUD")
                return bool(val)
        return _startup_desktop_path().is_file()
    except Exception:
        return False


def set_startup_enabled(enable: bool) -> bool:
    try:
        if sys.platform == "darwin":
            plist_path = _startup_plist_path()
            if not enable:
                if plist_path.exists():
                    plist_path.unlink()
                return True
            plist_path.parent.mkdir(parents=True, exist_ok=True)
            cmd = _resolve_startup_command()
            args_xml = "\n".join(f"      <string>{arg}</string>" for arg in cmd)
            plist = (
                '<?xml version="1.0" encoding="UTF-8"?>\n'
                '<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" '
                '"http://www.apple.com/DTDs/PropertyList-1.0.dtd">\n'
                '<plist version="1.0">\n'
                "<dict>\n"
                "  <key>Label</key><string>com.taluv.ai-quota-hud</string>\n"
                "  <key>ProgramArguments</key>\n"
                "  <array>\n"
                f"{args_xml}\n"
                "  </array>\n"
                "  <key>RunAtLoad</key><true/>\n"
                "</dict>\n"
                "</plist>\n"
            )
            plist_path.write_text(plist, encoding="utf-8")
            return True

        if sys.platform.startswith("win"):
            import winreg

            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Microsoft\Windows\CurrentVersion\Run", 0, winreg.KEY_SET_VALUE) as key:
                if enable:
                    cmd_str = " ".join(f'"{c}"' for c in _resolve_startup_command())
                    winreg.SetValueEx(key, "AIQuotaHUD", 0, winreg.REG_SZ, cmd_str)
                else:
                    try:
                        winreg.DeleteValue(key, "AIQuotaHUD")
                    except FileNotFoundError:
                        pass
            return True

        desktop_path = _startup_desktop_path()
        if not enable:
            if desktop_path.exists():
                desktop_path.unlink()
            return True
        desktop_path.parent.mkdir(parents=True, exist_ok=True)
        cmd_str = " ".join(f'"{c}"' if " " in c else c for c in _resolve_startup_command())
        desktop = (
            "[Desktop Entry]\n"
            "Type=Application\n"
            "Name=AI Quota HUD\n"
            f"Exec={cmd_str}\n"
            "Hidden=false\n"
            "NoDisplay=false\n"
            "X-GNOME-Autostart-enabled=true\n"
        )
        desktop_path.write_text(desktop, encoding="utf-8")
        return True
    except Exception:
        return False


@dataclass
class AppSettings:
    corner: str = "TopRight"
    custom_left: float = 0.0
    custom_top: float = 0.0
    refresh_interval_seconds: int = 60
    opacity: float = 0.92
    compact_mode: bool = False
    active_tab: str = "All"
    enable_antigravity: bool = True
    enable_claude: bool = False
    enable_codex: bool = True
    demo_mode: bool = False
    agy_path: str = ""
    language: str = "en"
    enable_alerts: bool = True
    alert_threshold_percent: int = 20
    click_through_mode: bool = False
    show_sparklines: bool = True
    enable_mobile_server: bool = False
    mobile_server_port: int = 7890
    check_updates: bool = True
    global_hotkey_enabled: bool = True
    show_antigravity_3p: bool = True

    def __post_init__(self) -> None:
        if not self.corner:
            self.corner = "TopRight"
        if not self.active_tab:
            self.active_tab = "All"
        if not self.language:
            self.language = "en"
        self.refresh_interval_seconds = max(15, min(3600, int(self.refresh_interval_seconds)))
        self.opacity = max(0.35, min(1.0, float(self.opacity)))
        self.alert_threshold_percent = max(5, min(50, int(self.alert_threshold_percent)))
        self.mobile_server_port = max(1024, min(65535, int(self.mobile_server_port)))

    @classmethod
    def load(cls, path: Optional[Path] = None) -> "AppSettings":
        target = path or get_settings_path()
        try:
            if not target.exists():
                return cls()
            data = json.loads(target.read_text(encoding="utf-8"))
            if not isinstance(data, dict):
                return cls()
            valid = {f.name: data[f.name] for f in cls.__dataclass_fields__.values() if f.name in data}
            return cls(**valid)
        except Exception:
            return cls()

    def save(self, path: Optional[Path] = None) -> None:
        target = path or get_settings_path()
        try:
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text(json.dumps(asdict(self), indent=2), encoding="utf-8")
        except Exception:
            pass
