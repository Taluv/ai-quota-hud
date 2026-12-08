from __future__ import annotations

import json
import time
import urllib.request
from dataclasses import dataclass
from pathlib import Path
from typing import Optional, Tuple

from .models import APP_VERSION, get_update_cache_path

RELEASES_API_URL = "https://api.github.com/repos/Taluv/ai-quota-hud/releases/latest"
RELEASES_PAGE_URL = "https://github.com/Taluv/ai-quota-hud/releases"
CACHE_TTL_SECONDS = 86400


@dataclass
class UpdateCheckResult:
    current_version: str
    latest_version: str = ""
    release_url: str = RELEASES_PAGE_URL
    update_available: bool = False
    from_cache: bool = False


def _parse_semver(raw: str) -> Tuple[int, int, int]:
    s = (raw or "").strip()
    if s.lower().startswith("v"):
        s = s[1:]
    s = s.split("-", 1)[0].split("+", 1)[0]
    parts = s.split(".")
    nums = [0, 0, 0]
    for i in range(min(3, len(parts))):
        try:
            nums[i] = int(parts[i])
        except ValueError:
            nums[i] = 0
    return nums[0], nums[1], nums[2]


def compare_versions(current: str, latest: str) -> int:
    cur = _parse_semver(current)
    lat = _parse_semver(latest)
    if lat > cur:
        return 1
    if lat < cur:
        return -1
    return 0


def check_latest_release(
    current_version: str = APP_VERSION,
    ignore_cache: bool = False,
    cache_path: Optional[Path] = None,
) -> UpdateCheckResult:
    cur = current_version or APP_VERSION
    target_cache = cache_path or get_update_cache_path()
    res = UpdateCheckResult(current_version=cur)
    now_ts = int(time.time())

    if not ignore_cache and target_cache.exists():
        try:
            cached = json.loads(target_cache.read_text(encoding="utf-8"))
            tag = str(cached.get("tag_name") or "")
            checked_ts = int(cached.get("checked_ts") or 0)
            if tag and (now_ts - checked_ts) < CACHE_TTL_SECONDS:
                res.latest_version = tag
                res.release_url = str(cached.get("html_url") or RELEASES_PAGE_URL)
                res.update_available = compare_versions(cur, tag) > 0
                res.from_cache = True
                return res
        except Exception:
            pass

    try:
        req = urllib.request.Request(
            RELEASES_API_URL,
            headers={
                "User-Agent": f"AIQuotaHUD/{cur}",
                "Accept": "application/vnd.github+json",
            },
        )
        with urllib.request.urlopen(req, timeout=6) as resp:
            data = json.loads(resp.read().decode("utf-8"))
        tag = str(data.get("tag_name") or "")
        html_url = str(data.get("html_url") or RELEASES_PAGE_URL)
        if tag:
            res.latest_version = tag
            res.release_url = html_url
            res.update_available = compare_versions(cur, tag) > 0
            try:
                target_cache.parent.mkdir(parents=True, exist_ok=True)
                target_cache.write_text(
                    json.dumps({"checked_ts": now_ts, "tag_name": tag, "html_url": html_url}),
                    encoding="utf-8",
                )
            except Exception:
                pass
    except Exception:
        pass

    return res
