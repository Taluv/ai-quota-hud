from __future__ import annotations

import json
import sys
import tempfile
import unittest
from datetime import datetime, timezone
from pathlib import Path

CROSSPLATFORM_ROOT = Path(__file__).resolve().parents[1]
if str(CROSSPLATFORM_ROOT) not in sys.path:
    sys.path.insert(0, str(CROSSPLATFORM_ROOT))

from ai_quota_hud import i18n  # noqa: E402
from ai_quota_hud.models import AppSettings, MultiQuotaSnapshot, ProviderId, ProviderStatus  # noqa: E402
from ai_quota_hud.parsers import (  # noqa: E402
    parse_antigravity,
    parse_claude_statusline,
    parse_codex_jsonl_lines,
)
from ai_quota_hud.providers import ClaudeProvider, CodexProvider  # noqa: E402


class TestCore(unittest.TestCase):
    def test_antigravity_shape_a_groups(self) -> None:
        raw = json.dumps(
            {
                "account": "dev@example.com",
                "plan": "AI Ultra",
                "command": {
                    "status": "success",
                    "data": {
                        "groups": [
                            {
                                "id": "gemini-models",
                                "buckets": [
                                    {
                                        "id": "gemini-5h",
                                        "window": "5 hours",
                                        "remaining_fraction": 0.85,
                                        "reset_time": "2099-06-15T13:59:03Z",
                                    },
                                    {
                                        "id": "gemini-weekly",
                                        "window": "7 days",
                                        "remaining_fraction": 0.38699,
                                        "reset_time": "2099-06-20T13:59:03Z",
                                    },
                                ],
                            }
                        ]
                    },
                },
            }
        )
        snap = parse_antigravity(raw, "agy")
        self.assertEqual(snap.status, ProviderStatus.OK)
        self.assertEqual(snap.account, "dev@example.com")
        self.assertEqual(snap.plan, "AI Ultra")
        self.assertEqual(len(snap.buckets), 2)
        self.assertEqual(snap.buckets[0].percent, 85)
        self.assertEqual(snap.buckets[1].percent, 39)

    def test_antigravity_shape_b_and_c_and_plaintext(self) -> None:
        shape_b = json.dumps({"quota": {"gemini-weekly": {"remaining_fraction": 0.9378, "reset_in_seconds": 560580}}})
        snap_b = parse_antigravity(shape_b, "statusline")
        self.assertEqual(snap_b.status, ProviderStatus.OK)
        self.assertEqual(snap_b.buckets[0].percent, 94)

        inner = json.dumps({"quota": {"gemini-5h": {"remaining_fraction": 0.71, "reset_in_seconds": 7200}}})
        shape_c = json.dumps({"status": "SUCCESS", "response": inner})
        snap_c = parse_antigravity(shape_c, "agy")
        self.assertEqual(snap_c.status, ProviderStatus.OK)
        self.assertEqual(snap_c.buckets[0].percent, 71)

        plain = json.dumps({"status": "SUCCESS", "response": "Gemini 5h: 77%\nClaude / GPT: 51%"})
        snap_t = parse_antigravity(plain, "agy")
        self.assertEqual(snap_t.status, ProviderStatus.OK)
        self.assertEqual(len(snap_t.buckets), 2)
        self.assertEqual(snap_t.buckets[0].percent, 77)
        self.assertEqual(snap_t.buckets[1].percent, 51)

    def test_claude_statusline_and_null_rate_limits(self) -> None:
        raw = json.dumps(
            {
                "model": {"display_name": "Claude Opus"},
                "rate_limits": {
                    "five_hour": {"used_percentage": 42.0, "resets_at": 4099680000},
                    "seven_day": {"used_percentage": 67.0, "resets_at": 4099766400},
                    "spend_limit": {
                        "used_percentage": 10.0,
                        "resets_at": 4099852800,
                        "used_usd": 5.0,
                        "limit_usd": 50.0,
                    },
                },
            }
        )
        snap = parse_claude_statusline(raw, datetime.now(timezone.utc))
        self.assertEqual(snap.status, ProviderStatus.OK)
        self.assertEqual(snap.plan, "Claude Opus")
        self.assertEqual(len(snap.buckets), 3)
        self.assertEqual(snap.buckets[0].percent, 58)
        self.assertEqual(snap.buckets[1].percent, 33)
        self.assertEqual(snap.buckets[2].percent, 90)
        self.assertEqual(snap.buckets[2].extra_note, "$5.00 / $50.00")

        null_raw = json.dumps({"model": {"display_name": "Claude Sonnet"}, "rate_limits": None})
        wait_snap = parse_claude_statusline(null_raw, datetime.now(timezone.utc))
        self.assertEqual(wait_snap.status, ProviderStatus.WAITING_FOR_DATA)
        self.assertEqual(len(wait_snap.buckets), 0)

    def test_codex_reverse_jsonl_scan(self) -> None:
        lines = [
            json.dumps(
                {
                    "type": "event_msg",
                    "payload": {
                        "type": "token_count",
                        "rate_limits": {
                            "limit_id": "codex",
                            "primary": {"used_percent": 26.0, "window_minutes": 300, "resets_at": 4099680000},
                            "secondary": {"used_percent": 12.0, "window_minutes": 10080, "resets_at": 4099852800},
                        },
                    },
                }
            ),
            json.dumps({"type": "event_msg", "payload": {"type": "token_count", "rate_limits": None}}),
        ]
        snap = parse_codex_jsonl_lines(lines, datetime.now(timezone.utc))
        self.assertEqual(snap.status, ProviderStatus.OK)
        self.assertEqual(snap.plan, "codex")
        self.assertEqual(len(snap.buckets), 2)
        self.assertEqual(snap.buckets[0].display_name, "Codex 5h")
        self.assertEqual(snap.buckets[0].percent, 74)
        self.assertEqual(snap.buckets[1].display_name, "Codex Weekly")
        self.assertEqual(snap.buckets[1].percent, 88)

    def test_settings_round_trip(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "settings.json"
            s1 = AppSettings(
                corner="BottomLeft",
                compact_mode=True,
                active_tab="Claude",
                enable_codex=False,
                refresh_interval_seconds=120,
                opacity=0.80,
                demo_mode=True,
                language="vi",
            )
            s1.save(path)

            s2 = AppSettings.load(path)
            self.assertEqual(s2.corner, "BottomLeft")
            self.assertTrue(s2.compact_mode)
            self.assertEqual(s2.active_tab, "Claude")
            self.assertFalse(s2.enable_codex)
            self.assertEqual(s2.refresh_interval_seconds, 120)
            self.assertAlmostEqual(s2.opacity, 0.80, places=2)
            self.assertTrue(s2.demo_mode)
            self.assertEqual(s2.language, "vi")

    def test_i18n_languages_and_fallback(self) -> None:
        self.assertEqual(i18n.get_language(), "en")
        expected = {
            "en": "Exit Demo",
            "vi": "Thoát Demo",
            "zh": "退出演示",
            "ja": "デモ終了",
            "ko": "데모 종료",
            "es": "Salir Demo",
            "fr": "Quitter Démo",
        }
        try:
            for code, text in expected.items():
                i18n.set_language(code)
                self.assertEqual(i18n.get_language(), code)
                self.assertEqual(i18n.t("exit_demo"), text)

            i18n.set_language("unknown-lang")
            self.assertEqual(i18n.get_language(), "en")
            self.assertEqual(i18n.t("exit_demo"), "Exit Demo")
        finally:
            i18n.set_language("en")

    def test_claude_configure_bridge_preserves_existing_keys(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            tmp_dir = Path(tmp)
            settings_path = tmp_dir / "settings.json"
            script_path = tmp_dir / "statusline-claude.sh"
            settings_path.write_text(json.dumps({"theme": "dark", "model": "opus"}), encoding="utf-8")

            ok, _msg = ClaudeProvider.configure_statusline_bridge(
                settings_path=settings_path,
                script_path=script_path,
            )
            self.assertTrue(ok)
            self.assertTrue(script_path.is_file())
            self.assertTrue(Path(str(settings_path) + ".bak").is_file())

            merged = json.loads(settings_path.read_text(encoding="utf-8"))
            self.assertEqual(merged["theme"], "dark")
            self.assertEqual(merged["model"], "opus")
            self.assertIn("statusLine", merged)
            self.assertIn("statusline-claude.sh", merged["statusLine"]["command"])

    def test_codex_provider_reads_temp_session_file(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            codex_dir = Path(tmp)
            session_file = codex_dir / "sessions" / "2026" / "12" / "07" / "rollout-test.jsonl"
            session_file.parent.mkdir(parents=True, exist_ok=True)
            session_file.write_text(
                json.dumps(
                    {
                        "type": "event_msg",
                        "payload": {
                            "type": "token_count",
                            "rate_limits": {
                                "limit_id": "codex-plus",
                                "primary": {"used_percent": 30.0, "window_minutes": 300, "resets_at": 4099680000},
                            },
                        },
                    }
                )
                + "\n",
                encoding="utf-8",
            )
            snap = CodexProvider(codex_dir=codex_dir).fetch()
            self.assertEqual(snap.status, ProviderStatus.OK)
            self.assertEqual(snap.plan, "codex-plus")
            self.assertEqual(snap.buckets[0].percent, 70)

    def test_demo_snapshot(self) -> None:
        demo = MultiQuotaSnapshot.create_demo()
        self.assertTrue(demo.is_demo)
        self.assertEqual(demo.count_ok_providers(), 3)
        self.assertIsNotNone(demo.get_by_id(ProviderId.ANTIGRAVITY))
        self.assertIsNotNone(demo.get_by_id(ProviderId.CLAUDE))
        self.assertIsNotNone(demo.get_by_id(ProviderId.CODEX))
        worst = demo.get_worst_fraction()
        self.assertIsNotNone(worst)
        self.assertAlmostEqual(worst, 0.58, places=2)


if __name__ == "__main__":
    unittest.main()
