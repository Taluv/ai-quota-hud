from __future__ import annotations

import json
import re
from datetime import datetime, timedelta, timezone
from typing import Any, Dict, Iterable, List, Optional

from . import i18n
from .models import ProviderId, ProviderSnapshot, ProviderStatus, QuotaBucket

TEXT_QUOTA_LINE_RE = re.compile(
    r"(?P<label>[A-Za-z0-9][A-Za-z0-9\s\-\/_().]{1,36}?)\s*[:\-|]\s*(?P<pct>\d{1,3}(?:\.\d+)?)\s*%",
    re.MULTILINE,
)


def _strip_bom(text: str) -> str:
    if not text:
        return ""
    return text.lstrip("\ufeff").strip()


def _try_deserialize_dict(text: str) -> Optional[Dict[str, Any]]:
    clean = _strip_bom(text)
    if not clean:
        return None
    try:
        obj = json.loads(clean)
        if isinstance(obj, dict):
            return obj
    except Exception:
        pass

    first_brace = clean.find("{")
    last_brace = clean.rfind("}")
    if first_brace >= 0 and last_brace > first_brace:
        try:
            obj2 = json.loads(clean[first_brace : last_brace + 1])
            if isinstance(obj2, dict):
                return obj2
        except Exception:
            return None
    return None


def _get_ci(d: Dict[str, Any], *keys: str) -> Any:
    for key in keys:
        if key in d:
            return d[key]
        low = key.lower()
        for k, v in d.items():
            if k.lower() == low:
                return v
    return None


def _get_str(d: Dict[str, Any], *keys: str) -> str:
    val = _get_ci(d, *keys)
    return str(val).strip() if val is not None else ""


def _try_float(d: Dict[str, Any], *keys: str) -> Optional[float]:
    val = _get_ci(d, *keys)
    if val is None or isinstance(val, bool):
        return None
    try:
        return float(val)
    except (TypeError, ValueError):
        return None


def _try_int(d: Dict[str, Any], *keys: str) -> Optional[int]:
    val = _get_ci(d, *keys)
    if val is None or isinstance(val, bool):
        return None
    try:
        return int(val)
    except (TypeError, ValueError):
        return None


def parse_timestamp(raw: Any) -> Optional[datetime]:
    if raw is None or isinstance(raw, bool):
        return None
    if isinstance(raw, (int, float)):
        return _from_unix_seconds(float(raw))
    text = str(raw).strip()
    if not text:
        return None
    try:
        return _from_unix_seconds(float(text))
    except ValueError:
        pass

    try:
        iso = text[:-1] + "+00:00" if text.endswith("Z") else text
        dt = datetime.fromisoformat(iso)
        if dt.tzinfo is None:
            dt = dt.replace(tzinfo=timezone.utc)
        else:
            dt = dt.astimezone(timezone.utc)
        return dt if dt.year > 1971 else None
    except Exception:
        return None


def _from_unix_seconds(val: float) -> Optional[datetime]:
    if val <= 0:
        return None
    if val > 1_000_000_000_000.0:
        val /= 1000.0
    dt = datetime.fromtimestamp(val, tz=timezone.utc)
    return dt if dt.year > 1971 else None


def _add_unique_bucket(snapshot: ProviderSnapshot, bucket: Optional[QuotaBucket]) -> None:
    if bucket is None:
        return
    for existing in snapshot.buckets:
        if existing.id.lower() == bucket.id.lower():
            return
    snapshot.buckets.append(bucket)


def _format_agy_window(window: str) -> str:
    w = (window or "").strip().lower()
    if w in ("7 days", "7d", "weekly"):
        return "7d"
    if w in ("5 hours", "5h"):
        return "5h"
    return (window or "").strip()


def _prettify_agy_label(bucket_id: str) -> str:
    low = (bucket_id or "").lower()
    if low in ("gemini-5h", "gemini-5-hour"):
        return "Gemini 5h"
    if low in ("gemini-weekly", "gemini-7d"):
        return "Gemini Weekly"
    if low in ("3p-weekly", "3p_weekly", "3p-7d", "3p_7d", "third-party-weekly"):
        return "Claude/GPT Weekly"
    if low in ("3p-5h", "3p_5h", "3p-5-hour", "third-party-5h"):
        return "Claude/GPT 5h"
    if low in ("claude-weekly", "claude-gpt-weekly", "claude-gpt"):
        return "Claude / GPT"
    if low == "claude-5h":
        return "Claude / GPT 5h"
    cleaned = (bucket_id or "").replace("-", " ").replace("_", " ").strip()
    if not cleaned:
        return "Quota"
    titled = cleaned.title()
    return titled.replace("Gpt", "GPT").replace("5H", "5h")


def _build_agy_bucket(bucket_id: str, d: Dict[str, Any]) -> Optional[QuotaBucket]:
    fraction = _try_float(d, "remaining_fraction", "remainingFraction")
    if fraction is None:
        return None
    effective_id = bucket_id or _get_str(d, "id", "name") or "default"
    reset_dt = parse_timestamp(_get_ci(d, "reset_time", "resetTime"))
    reset_sec = _try_int(d, "reset_in_seconds", "resetInSeconds")
    if reset_sec is not None and reset_sec > 0 and reset_dt is None:
        reset_dt = datetime.now(timezone.utc) + timedelta(seconds=reset_sec)

    return QuotaBucket(
        id=effective_id,
        display_name=_prettify_agy_label(effective_id),
        window=_format_agy_window(_get_str(d, "window")),
        remaining_fraction=fraction,
        reset_time_utc=reset_dt,
        reset_in_seconds=reset_sec if (reset_sec and reset_sec > 0) else None,
        disabled=bool(_get_ci(d, "disabled") or False),
    )


def _parse_agy_root(root: Dict[str, Any], snapshot: ProviderSnapshot) -> None:
    if not snapshot.account:
        snapshot.account = _get_str(root, "account", "email", "user_email")
    if not snapshot.plan:
        snapshot.plan = _get_str(root, "plan", "tier", "plan_name")

    # Shape A: groups/buckets
    groups = _get_ci(root, "groups")
    if groups is None and isinstance(_get_ci(root, "data"), dict):
        groups = _get_ci(_get_ci(root, "data"), "groups")
    if groups is None and isinstance(_get_ci(root, "command"), dict):
        cmd_data = _get_ci(_get_ci(root, "command"), "data")
        if isinstance(cmd_data, dict):
            groups = _get_ci(cmd_data, "groups")

    if isinstance(groups, list):
        for grp in groups:
            if not isinstance(grp, dict):
                continue
            buckets = _get_ci(grp, "buckets")
            if not isinstance(buckets, list):
                continue
            for b in buckets:
                if isinstance(b, dict):
                    _add_unique_bucket(snapshot, _build_agy_bucket(_get_str(b, "id", "name"), b))

    # Shape B: quota map
    quota_map = _get_ci(root, "quota")
    if isinstance(quota_map, dict):
        for key, val in quota_map.items():
            if isinstance(val, dict):
                _add_unique_bucket(snapshot, _build_agy_bucket(key, val))

    # Shape C: structured_output / response envelope
    structured = _get_ci(root, "structured_output", "structuredOutput")
    if isinstance(structured, dict):
        _parse_agy_root(structured, snapshot)

    response_text = _get_str(root, "response", "text", "output")
    if response_text:
        inner = _try_deserialize_dict(response_text)
        if inner is not None:
            _parse_agy_root(inner, snapshot)
        elif not snapshot.buckets:
            _parse_plain_text_lines(response_text, snapshot)

    if not snapshot.buckets:
        _walk_remaining_fraction(root, "", snapshot, 0)


def _walk_remaining_fraction(node: Any, key_hint: str, snapshot: ProviderSnapshot, depth: int) -> None:
    if node is None or depth > 8:
        return
    if isinstance(node, dict):
        frac = _try_float(node, "remaining_fraction", "remainingFraction")
        if frac is not None:
            bid = _get_str(node, "id", "name", "bucket") or key_hint or f"quota-{len(snapshot.buckets) + 1}"
            _add_unique_bucket(snapshot, _build_agy_bucket(bid, node))
            return
        for k, v in node.items():
            _walk_remaining_fraction(v, str(k), snapshot, depth + 1)
    elif isinstance(node, list):
        for idx, elem in enumerate(node):
            _walk_remaining_fraction(elem, f"{key_hint}-{idx}", snapshot, depth + 1)


def _parse_plain_text_lines(text: str, snapshot: ProviderSnapshot) -> None:
    for m in TEXT_QUOTA_LINE_RE.finditer(text):
        label = m.group("label").strip()
        try:
            pct = float(m.group("pct").strip())
        except ValueError:
            continue
        if 0.0 <= pct <= 100.0:
            _add_unique_bucket(
                snapshot,
                QuotaBucket(
                    id=label.lower().replace(" ", "-"),
                    display_name=label,
                    remaining_fraction=pct / 100.0,
                ),
            )


def parse_antigravity(raw_output: str, source: str = "agy") -> ProviderSnapshot:
    snap = ProviderSnapshot.create_default(ProviderId.ANTIGRAVITY)
    snap.source = source or "agy"
    snap.fetched_at_utc = datetime.now(timezone.utc)
    snap.raw_output = raw_output or ""

    if not raw_output or not raw_output.strip():
        snap.status = ProviderStatus.ERROR
        snap.message_key = "msg_agy_no_data"
        snap.message = i18n.t("msg_agy_no_data")
        return snap

    root = _try_deserialize_dict(raw_output)
    if root is not None:
        _parse_agy_root(root, snap)

    if not snap.buckets:
        _parse_plain_text_lines(raw_output, snap)

    if snap.buckets:
        snap.status = ProviderStatus.OK
    else:
        snap.status = ProviderStatus.ERROR
        snap.message_key = "msg_agy_parse_fail"
        snap.message = i18n.t("msg_agy_parse_fail")
    return snap


def parse_claude_statusline(raw_json: str, fetched_at_utc: Optional[datetime] = None) -> ProviderSnapshot:
    snap = ProviderSnapshot.create_default(ProviderId.CLAUDE)
    snap.source = "statusline"
    snap.fetched_at_utc = fetched_at_utc or datetime.now(timezone.utc)
    snap.raw_output = raw_json or ""

    root = _try_deserialize_dict(raw_json)
    if root is None:
        snap.status = ProviderStatus.ERROR
        snap.message_key = "msg_claude_invalid"
        snap.message = i18n.t("msg_claude_invalid")
        return snap

    model = _get_ci(root, "model")
    if isinstance(model, dict):
        snap.plan = _get_str(model, "display_name", "name", "id")

    rate_limits = _get_ci(root, "rate_limits")
    if not isinstance(rate_limits, dict):
        snap.status = ProviderStatus.WAITING_FOR_DATA
        snap.message_key = "msg_claude_first_turn"
        snap.message = i18n.t("msg_claude_first_turn")
        return snap

    known = [
        ("five_hour", "Claude 5h", "5h", False),
        ("seven_day", "Claude Weekly", "7d", False),
        ("spend_limit", "Spend Limit", "spend", True),
    ]
    seen_keys = set()
    for key, label, win, is_spend in known:
        seen_keys.add(key)
        _parse_claude_bucket(rate_limits, key, label, win, snap, is_spend)

    for key, _val in rate_limits.items():
        if key.lower() in seen_keys:
            continue
        _parse_claude_bucket(rate_limits, key, key.replace("_", " "), "", snap, False)

    if snap.buckets:
        snap.status = ProviderStatus.OK
    else:
        snap.status = ProviderStatus.WAITING_FOR_DATA
        snap.message_key = "msg_claude_wait_limits"
        snap.message = i18n.t("msg_claude_wait_limits")
    return snap


def parse_claude_oauth_usage(
    raw_json: str,
    fetched_at_utc: Optional[datetime] = None,
    subscription_type: str = "",
) -> ProviderSnapshot:
    snap = ProviderSnapshot.create_default(ProviderId.CLAUDE)
    snap.source = "oauth"
    snap.fetched_at_utc = fetched_at_utc or datetime.now(timezone.utc)
    if subscription_type:
        snap.plan = subscription_type

    root = _try_deserialize_dict(raw_json)
    if root is None:
        snap.status = ProviderStatus.ERROR
        snap.message_key = "msg_claude_invalid"
        snap.message = i18n.t("msg_claude_invalid")
        return snap

    for key, label, win, is_spend in (
        ("five_hour", "Claude 5h", "5h", False),
        ("seven_day", "Claude Weekly", "7d", False),
        ("seven_day_sonnet", "Sonnet Weekly", "7d", False),
        ("seven_day_opus", "Opus Weekly", "7d", False),
    ):
        _parse_claude_bucket(root, key, label, win, snap, is_spend)

    extra = _get_ci(root, "extra_usage")
    if isinstance(extra, dict) and bool(_get_ci(extra, "is_enabled")):
        _parse_claude_bucket(root, "extra_usage", "Extra Usage", "spend", snap, True)

    if snap.buckets:
        snap.status = ProviderStatus.OK
    else:
        snap.status = ProviderStatus.WAITING_FOR_DATA
        snap.message_key = "msg_claude_wait_limits"
        snap.message = i18n.t("msg_claude_wait_limits")
    return snap


def _parse_claude_bucket(
    rate_limits: Dict[str, Any],
    key: str,
    label: str,
    window: str,
    snap: ProviderSnapshot,
    is_spend: bool,
) -> None:
    b_dict = _get_ci(rate_limits, key)
    if not isinstance(b_dict, dict):
        return

    used_pct = _try_float(b_dict, "used_percentage", "used_percent", "utilization")
    rem_pct = _try_float(b_dict, "remaining_percentage", "remaining_percent")
    rem_frac = _try_float(b_dict, "remaining_fraction", "remainingFraction")

    if used_pct is not None:
        fraction = 1.0 - (used_pct / 100.0)
    elif rem_pct is not None:
        fraction = rem_pct / 100.0
    elif rem_frac is not None:
        fraction = rem_frac
    else:
        return

    reset_dt = parse_timestamp(_get_ci(b_dict, "resets_at", "reset_time"))
    if reset_dt is not None and reset_dt <= datetime.now(timezone.utc):
        fraction = 1.0
        reset_dt = None

    extra_note = ""
    if is_spend:
        used_usd = _try_float(b_dict, "used_usd", "used_credits")
        limit_usd = _try_float(b_dict, "limit_usd", "monthly_limit")
        if used_usd is not None and limit_usd is not None:
            extra_note = f"${used_usd:.2f} / ${limit_usd:.2f}"

    _add_unique_bucket(
        snap,
        QuotaBucket(
            id=key,
            display_name=label,
            window=window,
            remaining_fraction=fraction,
            reset_time_utc=reset_dt,
            extra_note=extra_note,
        ),
    )


def _format_compact_tokens(tokens: int) -> str:
    if tokens >= 1_000_000:
        return f"{tokens / 1_000_000.0:.1f}M"
    if tokens >= 1_000:
        return f"{tokens // 1_000}K"
    return str(tokens)


def _format_local_plan_display(raw_tier: str) -> str:
    lower = (raw_tier or "").lower()
    if "20x" in lower:
        return "Max 20x (Local)"
    if "5x" in lower or "max" in lower:
        return "Max (Local)"
    if "team" in lower:
        return "Team (Local)"
    if "pro" in lower:
        return "Pro (Local)"
    return "Local Est."


def parse_claude_local_sessions(
    jsonl_paths: Iterable[Path],
    plan_tier: str = "",
    utc_now: Optional[datetime] = None,
) -> ProviderSnapshot:
    now = utc_now or datetime.now(timezone.utc)
    cutoff = now - timedelta(days=7)
    snap = ProviderSnapshot.create_default(ProviderId.CLAUDE)
    snap.source = "local-est"
    snap.fetched_at_utc = now
    snap.plan = _format_local_plan_display(plan_tier)

    seen_ids = set()
    turns: List[tuple] = []
    for path in jsonl_paths:
        try:
            with open(path, "r", encoding="utf-8", errors="ignore") as fp:
                for line in fp:
                    if len(line) < 20 or '"assistant"' not in line or '"usage"' not in line:
                        continue
                    try:
                        root = json.loads(line)
                    except Exception:
                        continue
                    if not isinstance(root, dict) or str(root.get("type") or "").lower() != "assistant":
                        continue
                    msg = root.get("message")
                    usage = msg.get("usage") if isinstance(msg, dict) else None
                    if not isinstance(usage, dict):
                        continue
                    ts_dt = parse_timestamp(root.get("timestamp"))
                    if ts_dt is None or ts_dt < cutoff:
                        continue
                    uid = str(msg.get("id") or root.get("uuid") or "")
                    if uid:
                        if uid in seen_ids:
                            continue
                        seen_ids.add(uid)
                    inp = int(usage.get("input_tokens") or 0)
                    outp = int(usage.get("output_tokens") or 0)
                    cc = int(usage.get("cache_creation_input_tokens") or 0)
                    cr = int(usage.get("cache_read_input_tokens") or 0)
                    turns.append((ts_dt, inp, outp, cc, cr))
        except Exception:
            continue

    if not turns:
        snap.status = ProviderStatus.WAITING_FOR_DATA
        snap.message_key = "msg_claude_waiting"
        snap.message = i18n.t("msg_claude_waiting")
        return snap

    turns.sort(key=lambda t: t[0])

    weekly_weighted = 0.0
    weekly_out = 0
    weekly_turns = 0
    earliest_weekly = turns[0][0]

    block_start: Optional[datetime] = None
    block_end: Optional[datetime] = None
    block_weighted = 0.0
    block_out = 0
    block_turns = 0

    for ts_dt, inp, outp, cc, cr in turns:
        w = outp + 0.15 * inp + 0.05 * cc + 0.001 * cr
        weekly_weighted += w
        weekly_out += outp
        weekly_turns += 1
        if block_start is None or (block_end is not None and ts_dt >= block_end):
            block_start = ts_dt
            block_end = block_start + timedelta(hours=5)
            block_weighted = w
            block_out = outp
            block_turns = 1
        else:
            block_weighted += w
            block_out += outp
            block_turns += 1

    tier_low = (plan_tier or "").lower()
    if "20x" in tier_low:
        budget_5h, budget_7d = 2_250_000.0, 16_000_000.0
    elif "5x" in tier_low or "max" in tier_low:
        budget_5h, budget_7d = 1_100_000.0, 7_500_000.0
    else:
        budget_5h, budget_7d = 450_000.0, 3_200_000.0

    def _clamp(raw: float, active: bool) -> float:
        if not active:
            return 1.0
        return max(0.02, min(1.0, raw))

    if block_end is not None and block_end > now:
        rem_5h = _clamp(1.0 - (block_weighted / budget_5h), block_turns > 0)
        reset_5h: Optional[datetime] = block_end
        note_5h = f"{block_turns} turns · {_format_compact_tokens(block_out)} out (est.)"
    else:
        rem_5h = 1.0
        reset_5h = None
        note_5h = "est."

    rem_7d = _clamp(1.0 - (weekly_weighted / budget_7d), weekly_turns > 0)
    reset_7d = earliest_weekly + timedelta(days=7)
    note_7d = f"{weekly_turns} turns · {_format_compact_tokens(weekly_out)} out (est.)"

    _add_unique_bucket(
        snap,
        QuotaBucket(
            id="five_hour",
            display_name="Claude 5h",
            window="5h",
            remaining_fraction=rem_5h,
            reset_time_utc=reset_5h,
            extra_note=note_5h,
        ),
    )
    _add_unique_bucket(
        snap,
        QuotaBucket(
            id="seven_day",
            display_name="Claude Weekly",
            window="7d",
            remaining_fraction=rem_7d,
            reset_time_utc=reset_7d,
            extra_note=note_7d,
        ),
    )
    snap.status = ProviderStatus.OK
    return snap


def parse_codex_wham_usage(raw_json: str, fetched_at_utc: Optional[datetime] = None) -> ProviderSnapshot:
    snap = ProviderSnapshot.create_default(ProviderId.CODEX)
    snap.source = "codex-api"
    snap.fetched_at_utc = fetched_at_utc or datetime.now(timezone.utc)

    root = _try_deserialize_dict(raw_json)
    if root is None:
        snap.status = ProviderStatus.WAITING_FOR_DATA
        snap.message_key = "msg_codex_no_limits"
        snap.message = i18n.t("msg_codex_no_limits")
        return snap

    plan = _get_str(root, "plan_type", "limit_id")
    if plan:
        snap.plan = plan

    rate_limit = _get_ci(root, "rate_limit", "rate_limits")
    if isinstance(rate_limit, dict):
        _parse_codex_window(rate_limit, "primary_window", snap, bucket_id="primary")
        _parse_codex_window(rate_limit, "secondary_window", snap, bucket_id="secondary")
        if not snap.buckets:
            _parse_codex_window(rate_limit, "primary", snap, bucket_id="primary")
            _parse_codex_window(rate_limit, "secondary", snap, bucket_id="secondary")

    if snap.buckets:
        snap.status = ProviderStatus.OK
    else:
        snap.status = ProviderStatus.WAITING_FOR_DATA
        snap.message_key = "msg_codex_no_limits"
        snap.message = i18n.t("msg_codex_no_limits")
    return snap


def parse_codex_jsonl_lines(lines: Iterable[str], fetched_at_utc: Optional[datetime] = None) -> ProviderSnapshot:
    snap = ProviderSnapshot.create_default(ProviderId.CODEX)
    snap.source = "session-log"
    snap.fetched_at_utc = fetched_at_utc or datetime.now(timezone.utc)

    line_list = list(lines)
    for line in reversed(line_list):
        if not line or "rate_limits" not in line.lower():
            continue
        root = _try_deserialize_dict(line)
        if root is None:
            continue
        payload = _get_ci(root, "payload")
        rate_limits = _get_ci(payload, "rate_limits") if isinstance(payload, dict) else None
        if not isinstance(rate_limits, dict):
            rate_limits = _get_ci(root, "rate_limits")
        if not isinstance(rate_limits, dict):
            continue

        plan = _get_str(rate_limits, "limit_id", "plan_type")
        if plan:
            snap.plan = plan

        _parse_codex_window(rate_limits, "primary", snap, bucket_id="primary")
        _parse_codex_window(rate_limits, "secondary", snap, bucket_id="secondary")

        if snap.buckets:
            snap.status = ProviderStatus.OK
            return snap

    snap.status = ProviderStatus.WAITING_FOR_DATA
    snap.message_key = "msg_codex_no_limits"
    snap.message = i18n.t("msg_codex_no_limits")
    return snap


def _parse_codex_window(
    rate_limits: Dict[str, Any],
    key: str,
    snap: ProviderSnapshot,
    bucket_id: Optional[str] = None,
) -> None:
    win = _get_ci(rate_limits, key)
    if not isinstance(win, dict):
        return

    used_pct = _try_float(win, "used_percent", "used_percentage")
    rem_pct = _try_float(win, "remaining_percent", "remaining_percentage")
    rem_frac = _try_float(win, "remaining_fraction", "remainingFraction")

    if used_pct is not None:
        fraction = 1.0 - (used_pct / 100.0)
    elif rem_pct is not None:
        fraction = rem_pct / 100.0
    elif rem_frac is not None:
        fraction = rem_frac
    else:
        return

    bid = bucket_id or key
    mins = _try_int(win, "window_minutes") or 0
    if mins <= 0:
        secs = _try_int(win, "limit_window_seconds") or 0
        if secs > 0:
            mins = secs // 60

    if 0 < mins <= 360:
        hrs = mins // 60
        label = f"Codex {hrs}h" if hrs > 0 else f"Codex {mins}m"
        tag = f"{hrs}h" if hrs > 0 else f"{mins}m"
    elif mins >= 1440:
        label = "Codex Weekly"
        tag = "7d"
    elif mins > 0:
        label = f"Codex {mins}m"
        tag = f"{mins}m"
    else:
        is_sec = bid.lower() == "secondary"
        label = "Codex Weekly" if is_sec else "Codex 5h"
        tag = "7d" if is_sec else "5h"

    reset_dt = parse_timestamp(_get_ci(win, "resets_at", "reset_at", "reset_time"))
    if reset_dt is None:
        reset_after = _try_int(win, "reset_after_seconds")
        if reset_after is not None and reset_after > 0:
            reset_dt = datetime.now(timezone.utc) + timedelta(seconds=reset_after)

    if reset_dt is not None and reset_dt <= datetime.now(timezone.utc):
        fraction = 1.0
        reset_dt = None

    _add_unique_bucket(
        snap,
        QuotaBucket(
            id=bid,
            display_name=label,
            window=tag,
            remaining_fraction=fraction,
            reset_time_utc=reset_dt,
        ),
    )
