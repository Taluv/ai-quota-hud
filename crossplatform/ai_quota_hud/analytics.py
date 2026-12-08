from __future__ import annotations

import json
import threading
from dataclasses import dataclass, field
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Dict, List, Optional

from . import i18n
from .models import (
    AppSettings,
    MultiQuotaSnapshot,
    ProviderId,
    ProviderSnapshot,
    ProviderStatus,
    get_history_path,
)

SEVEN_DAYS_SECONDS = 7 * 86400
MAX_SAMPLES_PER_KEY = 500


@dataclass
class WeeklySummary:
    consumed_by_provider: Dict[str, int] = field(default_factory=dict)
    peak_local_hour: int = -1
    total_samples: int = 0


def make_bucket_key(provider: ProviderId, bucket_id: str) -> str:
    return f"{provider.value}:{(bucket_id or '').lower()}"


def _to_unix_seconds(dt: datetime) -> int:
    if dt.tzinfo is None:
        dt = dt.replace(tzinfo=timezone.utc)
    else:
        dt = dt.astimezone(timezone.utc)
    return max(0, int(dt.timestamp()))


class HistoryStore:
    def __init__(self, file_path: Optional[Path] = None) -> None:
        self._path = file_path or get_history_path()
        self._lock = threading.Lock()
        self._series: Dict[str, List[Dict[str, int]]] = {}
        self.load()

    def load(self) -> None:
        with self._lock:
            self._series = {}
            try:
                if not self._path.exists():
                    return
                raw = json.loads(self._path.read_text(encoding="utf-8"))
                if isinstance(raw, dict):
                    for k, v in raw.items():
                        if isinstance(v, list):
                            cleaned = [
                                {"ts": int(pt["ts"]), "pct": int(pt["pct"])}
                                for pt in v
                                if isinstance(pt, dict) and "ts" in pt and "pct" in pt
                            ]
                            self._series[str(k)] = cleaned
            except Exception:
                self._series = {}

    def save(self) -> None:
        with self._lock:
            try:
                self._path.parent.mkdir(parents=True, exist_ok=True)
                self._path.write_text(json.dumps(self._series), encoding="utf-8")
            except Exception:
                pass

    def record_sample(self, key: str, pct: int, utc_time: datetime) -> None:
        if not key:
            return
        ts = _to_unix_seconds(utc_time)
        if ts <= 0:
            return
        pct = max(0, min(100, int(pct)))
        with self._lock:
            pts = self._series.setdefault(key, [])
            if not pts or (ts - pts[-1]["ts"]) >= 300 or abs(pct - pts[-1]["pct"]) >= 1:
                pts.append({"ts": ts, "pct": pct})
                self._prune_locked(pts, ts)

    def record_snapshot(self, snap: Optional[MultiQuotaSnapshot]) -> None:
        if snap is None or snap.is_demo or not snap.providers:
            return
        utc_now = snap.fetched_at_utc if snap.fetched_at_utc.year > 1971 else datetime.now(timezone.utc)
        now_ts = _to_unix_seconds(utc_now)
        changed = False

        with self._lock:
            for p in snap.providers:
                if p.status != ProviderStatus.OK:
                    continue
                for b in p.buckets:
                    if b.disabled:
                        continue
                    key = make_bucket_key(p.provider, b.id)
                    pts = self._series.setdefault(key, [])
                    if not pts or (now_ts - pts[-1]["ts"]) >= 300 or abs(b.percent - pts[-1]["pct"]) >= 1:
                        pts.append({"ts": now_ts, "pct": b.percent})
                        self._prune_locked(pts, now_ts)
                        changed = True

        if changed:
            self.save()

    @staticmethod
    def _prune_locked(pts: List[Dict[str, int]], now_ts: int) -> None:
        cutoff = now_ts - SEVEN_DAYS_SECONDS
        while pts and pts[0]["ts"] < cutoff:
            pts.pop(0)
        if len(pts) > MAX_SAMPLES_PER_KEY:
            del pts[: len(pts) - MAX_SAMPLES_PER_KEY]

    def estimate_time_to_empty(self, key: str, utc_now: Optional[datetime] = None) -> Optional[timedelta]:
        now_ts = _to_unix_seconds(utc_now or datetime.now(timezone.utc))
        window_start = now_ts - 3600

        with self._lock:
            pts = self._series.get(key) or []
            recent = [pt for pt in pts if window_start <= pt["ts"] <= now_ts]
            if len(recent) < 2:
                return None
            oldest = recent[0]
            newest = recent[-1]
            elapsed_min = (newest["ts"] - oldest["ts"]) / 60.0
            if elapsed_min < 2.0 or newest["pct"] <= 0:
                return None
            drop_per_min = (oldest["pct"] - newest["pct"]) / elapsed_min
            if drop_per_min < 0.05:
                return None
            mins_left = newest["pct"] / drop_per_min
            if mins_left > 720.0:
                return None
            return timedelta(minutes=max(1.0, mins_left))

    def get_sparkline_points(self, key: str, max_points: int = 20) -> List[int]:
        max_points = max(2, int(max_points))
        with self._lock:
            pts = self._series.get(key) or []
            if not pts:
                return []
            if len(pts) <= max_points:
                return [pt["pct"] for pt in pts]
            out: List[int] = []
            for i in range(max_points):
                idx = round(i * (len(pts) - 1) / (max_points - 1))
                idx = max(0, min(len(pts) - 1, idx))
                out.append(pts[idx]["pct"])
            return out

    @staticmethod
    def get_demo_sparkline(key: str) -> List[int]:
        low = (key or "").lower()
        if "claude" in low:
            return [96, 92, 88, 82, 76, 70, 64, 58]
        if "codex" in low:
            return [98, 95, 92, 89, 86, 82, 78, 74]
        return [100, 98, 95, 92, 90, 88, 86, 84]

    def get_weekly_summary(self, utc_now: Optional[datetime] = None) -> WeeklySummary:
        summary = WeeklySummary()
        cutoff = _to_unix_seconds(utc_now or datetime.now(timezone.utc)) - SEVEN_DAYS_SECONDS
        hour_weights = [0] * 24

        with self._lock:
            for key, pts in self._series.items():
                provider_name = _extract_provider_display_name(key)
                consumed = 0
                prev: Optional[Dict[str, int]] = None
                for pt in pts:
                    if pt["ts"] < cutoff:
                        continue
                    summary.total_samples += 1
                    if prev is not None:
                        delta = prev["pct"] - pt["pct"]
                        if delta > 0:
                            consumed += delta
                            local_hour = datetime.fromtimestamp(pt["ts"], tz=timezone.utc).astimezone().hour
                            hour_weights[local_hour] += delta
                    prev = pt
                if consumed > 0:
                    summary.consumed_by_provider[provider_name] = (
                        summary.consumed_by_provider.get(provider_name, 0) + consumed
                    )

        best_weight = 0
        for h, w in enumerate(hour_weights):
            if w > best_weight:
                best_weight = w
                summary.peak_local_hour = h
        return summary


def _extract_provider_display_name(key: str) -> str:
    low = (key or "").lower()
    if low.startswith("antigravity:"):
        return "Antigravity"
    if low.startswith("claude:"):
        return "Claude"
    if low.startswith("codex:"):
        return "Codex"
    return "Other"


@dataclass
class AlertNotification:
    title: str
    body: str
    is_reset: bool
    provider: ProviderId
    bucket_id: str


class AlertEngine:
    def __init__(self) -> None:
        self._last_pct_by_key: Dict[str, int] = {}
        self._low_alerted_keys: set[str] = set()

    def evaluate(self, snap: Optional[MultiQuotaSnapshot], settings: Optional[AppSettings]) -> List[AlertNotification]:
        alerts: List[AlertNotification] = []
        if snap is None or snap.is_demo or settings is None or not settings.enable_alerts:
            return alerts

        threshold = settings.alert_threshold_percent

        for p in snap.providers:
            if p.status != ProviderStatus.OK:
                continue
            for b in p.buckets:
                if b.disabled:
                    continue
                key = make_bucket_key(p.provider, b.id)
                bucket_label = i18n.localize_bucket_label(b.id, b.display_name, b.window)
                prev_pct = self._last_pct_by_key.get(key)

                if prev_pct is not None and prev_pct < 60 and b.percent >= 90 and (b.percent - prev_pct) >= 35:
                    self._low_alerted_keys.discard(key)
                    alerts.append(
                        AlertNotification(
                            title=i18n.t("alert_reset_title", provider=p.display_name),
                            body=i18n.t("alert_reset_body", provider=bucket_label, pct=b.percent),
                            is_reset=True,
                            provider=p.provider,
                            bucket_id=b.id,
                        )
                    )
                elif b.percent < threshold:
                    if key not in self._low_alerted_keys:
                        self._low_alerted_keys.add(key)
                        body = i18n.t("alert_low_body", provider=bucket_label, pct=b.percent)
                        alt = self._find_best_alternative(snap, p.provider)
                        if alt is not None:
                            alt_bucket = alt.get_primary_bucket()
                            if alt_bucket is not None:
                                body += " " + i18n.t(
                                    "alert_low_switch", alt=alt.display_name, alt_pct=alt_bucket.percent
                                )
                        alerts.append(
                            AlertNotification(
                                title=i18n.t("alert_low_title", provider=bucket_label, pct=b.percent),
                                body=body,
                                is_reset=False,
                                provider=p.provider,
                                bucket_id=b.id,
                            )
                        )
                elif b.percent >= threshold + 10:
                    self._low_alerted_keys.discard(key)

                self._last_pct_by_key[key] = b.percent

        return alerts

    @staticmethod
    def _find_best_alternative(snap: MultiQuotaSnapshot, exclude: ProviderId) -> Optional[ProviderSnapshot]:
        best: Optional[ProviderSnapshot] = None
        best_pct = 39
        for cand in snap.providers:
            if cand.provider == exclude or cand.status != ProviderStatus.OK:
                continue
            primary = cand.get_primary_bucket()
            if primary is not None and primary.percent > best_pct:
                best_pct = primary.percent
                best = cand
        return best
