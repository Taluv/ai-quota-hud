from __future__ import annotations

import json
import sys
import tempfile
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path

CROSSPLATFORM_ROOT = Path(__file__).resolve().parents[1]
if str(CROSSPLATFORM_ROOT) not in sys.path:
    sys.path.insert(0, str(CROSSPLATFORM_ROOT))

from ai_quota_hud import i18n  # noqa: E402
from ai_quota_hud.analytics import AlertEngine, HistoryStore, make_bucket_key  # noqa: E402
from ai_quota_hud.companion_server import CompanionServer  # noqa: E402
from ai_quota_hud.models import AppSettings, MultiQuotaSnapshot, ProviderId, ProviderSnapshot, ProviderStatus, QuotaBucket  # noqa: E402
from ai_quota_hud.parsers import (  # noqa: E402
    parse_antigravity,
    parse_claude_local_sessions,
    parse_claude_oauth_usage,
    parse_claude_statusline,
    parse_codex_jsonl_lines,
    parse_codex_wham_usage,
)
from ai_quota_hud.providers import ClaudeProvider, CodexProvider  # noqa: E402
from ai_quota_hud.qr_code import encode_qr  # noqa: E402
from ai_quota_hud.updater import compare_versions  # noqa: E402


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

    def test_history_burn_rate_and_weekly_summary(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            hist_path = Path(tmp) / "history.json"
            hs = HistoryStore(hist_path)
            t0 = datetime.now(timezone.utc) - timedelta(minutes=30)
            key = make_bucket_key(ProviderId.ANTIGRAVITY, "gemini-5h")
            hs.record_sample(key, 80, t0)
            hs.record_sample(key, 50, t0 + timedelta(minutes=30))
            hs.save()

            hs2 = HistoryStore(hist_path)
            eta = hs2.estimate_time_to_empty(key, t0 + timedelta(minutes=30))
            self.assertIsNotNone(eta)
            self.assertAlmostEqual(eta.total_seconds() / 60.0, 50.0, places=0)
            summary = hs2.get_weekly_summary(t0 + timedelta(minutes=30))
            self.assertEqual(summary.consumed_by_provider.get("Antigravity"), 30)
            self.assertGreaterEqual(summary.peak_local_hour, 0)
            self.assertEqual(len(hs2.get_sparkline_points(key, 10)), 2)

    def test_alert_engine_low_hysteresis_and_reset(self) -> None:
        i18n.set_language("en")
        engine = AlertEngine()
        settings = AppSettings(enable_alerts=True, alert_threshold_percent=20)
        agy = ProviderSnapshot.create_default(ProviderId.ANTIGRAVITY)
        agy.buckets = [QuotaBucket(id="gemini-5h", display_name="Gemini 5h", remaining_fraction=0.14)]
        cdx = ProviderSnapshot.create_default(ProviderId.CODEX)
        cdx.buckets = [QuotaBucket(id="primary", display_name="Codex 5h", remaining_fraction=0.90)]
        snap = MultiQuotaSnapshot(providers=[agy, cdx], is_demo=False)

        first = engine.evaluate(snap, settings)
        self.assertEqual(len(first), 1)
        self.assertFalse(first[0].is_reset)
        self.assertIn("Codex", first[0].body)

        agy.buckets[0].remaining_fraction = 0.12
        suppressed = engine.evaluate(snap, settings)
        self.assertEqual(len(suppressed), 0)

        agy.buckets[0].remaining_fraction = 1.00
        recovered = engine.evaluate(snap, settings)
        self.assertEqual(len(recovered), 1)
        self.assertTrue(recovered[0].is_reset)

    def test_qr_encoder_companion_json_and_semver(self) -> None:
        matrix = encode_qr("http://192.168.1.42:7890/")
        sz = len(matrix)
        self.assertGreaterEqual(sz, 25)
        self.assertTrue(matrix[0][0])
        self.assertTrue(matrix[3][3])
        self.assertTrue(matrix[6][6])
        self.assertFalse(matrix[1][1])
        self.assertTrue(matrix[sz - 8][8])

        srv = CompanionServer()
        srv.update_data(MultiQuotaSnapshot.create_demo(), None)
        payload = json.loads(srv.build_quota_json())
        self.assertEqual(len(payload["providers"]), 3)
        self.assertTrue(payload["is_demo"])

        self.assertGreater(compare_versions("1.2.0", "v1.3.0"), 0)
        self.assertEqual(compare_versions("1.2.0", "v1.2.0"), 0)
        self.assertLess(compare_versions("1.2.0", "1.1.9"), 0)

    def test_settings_v12_fields_round_trip(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "settings.json"
            s1 = AppSettings(
                enable_alerts=False,
                alert_threshold_percent=15,
                click_through_mode=True,
                show_sparklines=False,
                enable_mobile_server=True,
                mobile_server_port=8088,
                check_updates=False,
            )
            s1.save(path)
            s2 = AppSettings.load(path)
            self.assertFalse(s2.enable_alerts)
            self.assertEqual(s2.alert_threshold_percent, 15)
            self.assertTrue(s2.click_through_mode)
            self.assertFalse(s2.show_sparklines)
            self.assertTrue(s2.enable_mobile_server)
            self.assertEqual(s2.mobile_server_port, 8088)
            self.assertFalse(s2.check_updates)

    def test_compact_buckets_shows_weekly_then_5h(self) -> None:
        agy = ProviderSnapshot.create_default(ProviderId.ANTIGRAVITY)
        agy.buckets = [
            QuotaBucket(id="gemini-5h", window="5h", remaining_fraction=0.50),
            QuotaBucket(id="gemini-weekly", window="7d", remaining_fraction=0.30),
        ]
        agy_c = agy.get_compact_buckets()
        self.assertEqual([b.percent for b in agy_c], [30, 50])

        cld = ProviderSnapshot.create_default(ProviderId.CLAUDE)
        cld.buckets = [
            QuotaBucket(id="spend_limit", remaining_fraction=0.90),
            QuotaBucket(id="five_hour", window="5h", remaining_fraction=0.58),
            QuotaBucket(id="seven_day", window="7d", remaining_fraction=0.71),
        ]
        cld_c = cld.get_compact_buckets()
        self.assertEqual([b.percent for b in cld_c], [71, 58])

        demo = MultiQuotaSnapshot.create_demo()
        cdx = demo.get_by_id(ProviderId.CODEX)
        assert cdx is not None
        self.assertEqual([b.percent for b in cdx.get_compact_buckets()], [88, 74])

    def test_antigravity_3p_labels_and_compact_preference(self) -> None:
        i18n.set_language("en")
        self.assertEqual(i18n.localize_bucket_label("3p-weekly", "3p Weekly", "7d"), "Claude/GPT Weekly")
        self.assertEqual(i18n.localize_bucket_label("3p-5h", "3p 5h", "5h"), "Claude/GPT 5h")
        i18n.set_language("vi")
        self.assertEqual(i18n.localize_bucket_label("3p-weekly", "3p Weekly", "7d"), "Claude/GPT Tuần")
        i18n.set_language("en")

        agy = ProviderSnapshot.create_default(ProviderId.ANTIGRAVITY)
        agy.buckets = [
            QuotaBucket(id="3p-weekly", window="7d", remaining_fraction=0.20),
            QuotaBucket(id="3p-5h", window="5h", remaining_fraction=0.10),
            QuotaBucket(id="gemini-5h", window="5h", remaining_fraction=0.80),
            QuotaBucket(id="gemini-weekly", window="7d", remaining_fraction=0.60),
        ]
        self.assertEqual([b.id for b in agy.get_compact_buckets()], ["gemini-weekly", "gemini-5h"])

    def test_codex_wham_api_and_expired_reset(self) -> None:
        wham = json.dumps(
            {
                "plan_type": "team",
                "rate_limit": {
                    "primary_window": {"used_percent": 10, "limit_window_seconds": 18000, "reset_at": 4099680000},
                    "secondary_window": {"used_percent": 16, "limit_window_seconds": 604800, "reset_at": 4099766400},
                },
            }
        )
        snap = parse_codex_wham_usage(wham)
        self.assertEqual(snap.status, ProviderStatus.OK)
        self.assertEqual(snap.plan, "team")
        self.assertEqual([b.percent for b in snap.buckets], [90, 84])

        expired_line = json.dumps(
            {
                "type": "event_msg",
                "payload": {
                    "type": "token_count",
                    "rate_limits": {
                        "limit_id": "codex",
                        "primary": {"used_percent": 66.0, "window_minutes": 300, "resets_at": 1000000000},
                        "secondary": {"used_percent": 12.0, "window_minutes": 10080, "resets_at": 4099852800},
                    },
                },
            }
        )
        snap2 = parse_codex_jsonl_lines([expired_line])
        self.assertEqual([b.percent for b in snap2.buckets], [100, 88])

    def test_claude_oauth_usage_parser(self) -> None:
        raw = json.dumps(
            {
                "five_hour": {"utilization": 33.0, "resets_at": "2099-04-11T07:00:00Z"},
                "seven_day": {"utilization": 13.0, "resets_at": "2099-04-17T00:59:59Z"},
                "extra_usage": {"is_enabled": False, "utilization": None},
            }
        )
        snap = parse_claude_oauth_usage(raw, subscription_type="max")
        self.assertEqual(snap.status, ProviderStatus.OK)
        self.assertEqual(snap.source, "oauth")
        self.assertEqual(snap.plan, "max")
        self.assertEqual([b.percent for b in snap.buckets], [67, 87])

    def test_claude_local_jsonl_sessions_zero_login(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            p = Path(tmp) / "session.jsonl"
            now = datetime.now(timezone.utc)
            ts1 = (now - timedelta(hours=1)).isoformat().replace("+00:00", "Z")
            ts2 = (now - timedelta(minutes=10)).isoformat().replace("+00:00", "Z")
            rows = [
                {"type": "user", "timestamp": ts1},
                {
                    "type": "assistant",
                    "timestamp": ts1,
                    "message": {"id": "m1", "model": "claude-opus-4", "usage": {"input_tokens": 100, "output_tokens": 20000, "cache_creation_input_tokens": 5000, "cache_read_input_tokens": 100000}},
                },
                {
                    "type": "assistant",
                    "timestamp": ts1,
                    "message": {"id": "m1", "model": "claude-opus-4", "usage": {"input_tokens": 100, "output_tokens": 20000, "cache_creation_input_tokens": 5000, "cache_read_input_tokens": 100000}},
                },
                {
                    "type": "assistant",
                    "timestamp": ts2,
                    "message": {"id": "m2", "model": "claude-opus-4", "usage": {"input_tokens": 50, "output_tokens": 25000, "cache_creation_input_tokens": 0, "cache_read_input_tokens": 200000}},
                },
            ]
            p.write_text("\n".join(json.dumps(r) for r in rows) + "\n", encoding="utf-8")
            snap = parse_claude_local_sessions([p], plan_tier="claude_pro", utc_now=now)
            self.assertEqual(snap.status, ProviderStatus.OK)
            self.assertEqual(snap.source, "local-est")
            self.assertEqual(snap.plan, "Pro (Local)")
            self.assertEqual(len(snap.buckets), 2)
            self.assertGreater(snap.buckets[0].percent, 0)
            self.assertLess(snap.buckets[0].percent, 100)
            self.assertIn("(est.)", snap.buckets[0].extra_note)


if __name__ == "__main__":
    unittest.main()
