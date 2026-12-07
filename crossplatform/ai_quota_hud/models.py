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

    def get_reset_countdown_text(self, utc_now: Optional[datetime] = None) -> str:
        if utc_now is None:
            utc_now = datetime.now(timezone.utc)

        remaining: Optional[timedelta] = None
        if self.reset_time_utc is not None and self.reset_time_utc.year > 1971:
            diff = self.reset_time_utc - utc_now
            if diff.total_seconds() > 0:
                remaining = diff
            else:
                return "Đã đến hạn reset"
        elif self.reset_in_seconds is not None and self.reset_in_seconds > 0:
            remaining = timedelta(seconds=int(self.reset_in_seconds))

        if remaining is None:
            return "—"

        total_seconds = int(remaining.total_seconds())
        days, rem = divmod(total_seconds, 86400)
        hours, rem = divmod(rem, 3600)
        minutes = rem // 60

        if days > 0:
            return f"{days}n {hours}g"
        if hours > 0:
            return f"{hours}g {minutes}p"
        if minutes > 0:
            return f"{minutes}p"
        return "<1p"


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
    raw_output: str = ""

    def get_primary_bucket(self) -> Optional[QuotaBucket]:
        if not self.buckets:
            return None
        enabled = [b for b in self.buckets if not b.disabled]
        pool = enabled if enabled else self.buckets
        return min(pool, key=lambda b: b.remaining_fraction)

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
                display_name="Gemini Tuần",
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
                display_name="Claude Tuần",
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
                display_name="Codex Tuần",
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
    enable_claude: bool = True
    enable_codex: bool = True
    demo_mode: bool = False
    agy_path: str = ""

    def __post_init__(self) -> None:
        if not self.corner:
            self.corner = "TopRight"
        if not self.active_tab:
            self.active_tab = "All"
        self.refresh_interval_seconds = max(15, min(3600, int(self.refresh_interval_seconds)))
        self.opacity = max(0.35, min(1.0, float(self.opacity)))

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
