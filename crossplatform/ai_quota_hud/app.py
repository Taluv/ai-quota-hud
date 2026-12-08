from __future__ import annotations

import sys
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
from typing import List, Optional

from . import i18n
from .analytics import AlertEngine, HistoryStore
from .companion_server import CompanionServer
from .models import (
    APP_VERSION,
    AppSettings,
    MultiQuotaSnapshot,
    ProviderStatus,
    is_startup_enabled,
    set_startup_enabled,
)
from .parsers import parse_antigravity, parse_claude_statusline, parse_codex_jsonl_lines
from .providers import QuotaAggregator
from .updater import UpdateCheckResult, check_latest_release


def run_self_test() -> int:
    """Headless parser & aggregator sanity check (requires no GUI dependencies)."""
    agy_sample = (
        '{"account":"dev@example.com","plan":"AI Pro","command":{"status":"success","data":{"groups":[{"id":"g",'
        '"buckets":[{"id":"gemini-5h","window":"5 hours","remaining_fraction":0.85,"reset_in_seconds":3600}]}]}}}'
    )
    claude_sample = (
        '{"model":{"display_name":"Claude Opus"},"rate_limits":{"five_hour":{"used_percentage":42.0,"resets_at":4099680000}}}'
    )
    codex_lines = [
        '{"type":"event_msg","payload":{"type":"token_count","rate_limits":{"limit_id":"codex","primary":{"used_percent":26.0,"window_minutes":300,"resets_at":4099680000}}}}'
    ]

    s1 = parse_antigravity(agy_sample, "agy")
    s2 = parse_claude_statusline(claude_sample, datetime.now(timezone.utc))
    s3 = parse_codex_jsonl_lines(codex_lines, datetime.now(timezone.utc))
    demo = MultiQuotaSnapshot.create_demo()

    ok = (
        s1.status == ProviderStatus.OK
        and s1.buckets[0].percent == 85
        and s2.status == ProviderStatus.OK
        and s2.buckets[0].percent == 58
        and s3.status == ProviderStatus.OK
        and s3.buckets[0].percent == 74
        and demo.count_ok_providers() == 3
    )
    print("SELF_TEST:", "PASS" if ok else "FAIL")
    return 0 if ok else 1


def main(argv: Optional[List[str]] = None) -> int:
    args = argv if argv is not None else sys.argv[1:]
    if args and args[0].lower() == "--self-test":
        return run_self_test()

    try:
        from PySide6.QtCore import QObject, Qt, QTimer, Signal
        from PySide6.QtGui import QAction, QColor, QIcon, QPainter, QPen, QPixmap
        from PySide6.QtWidgets import QApplication, QMenu, QSystemTrayIcon
    except ImportError as exc:
        print(
            "PySide6 is required for the cross-platform GUI. Install with:\n"
            "  pip install -r crossplatform/requirements.txt\n"
            f"Details: {exc}",
            file=sys.stderr,
        )
        return 1

    from .hud_ui import HudWindow

    class _PollBridge(QObject):
        finished = Signal(object)
        update_checked = Signal(object, bool)

    app = QApplication([sys.argv[0]] + args)
    app.setQuitOnLastWindowClosed(False)

    settings = AppSettings.load()
    i18n.set_language(settings.language)
    history = HistoryStore()
    alert_engine = AlertEngine()
    companion = CompanionServer()
    if settings.enable_mobile_server:
        companion.start(settings.mobile_server_port)

    hud = HudWindow(settings)
    hud.attach_services(history, companion)
    bridge = _PollBridge()
    executor = ThreadPoolExecutor(max_workers=2)
    fetching = {"active": False}
    last_lang = {"code": i18n.get_language()}
    latest_update: dict = {"info": None}

    def build_tray_icon(hex_color: str) -> QIcon:
        pm = QPixmap(32, 32)
        pm.fill(Qt.GlobalColor.transparent)
        painter = QPainter(pm)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)
        painter.setBrush(QColor(17, 22, 34))
        painter.setPen(QPen(QColor(hex_color), 3.0))
        painter.drawEllipse(3, 3, 26, 26)
        painter.setBrush(QColor(hex_color))
        painter.setPen(Qt.PenStyle.NoPen)
        painter.drawEllipse(11, 11, 10, 10)
        painter.end()
        return QIcon(pm)

    tray = QSystemTrayIcon(build_tray_icon("#38BDF8"), app)
    tray.setToolTip("AI Quota HUD")

    tray_refs = {}

    def toggle_hud() -> None:
        if hud.isVisible():
            hud.hide()
        else:
            hud.show()
            hud.ensure_on_screen()

    def rebuild_tray_menu() -> None:
        menu = QMenu()
        act_toggle = QAction(i18n.t("menu_show_hide"), menu)
        act_refresh = QAction(i18n.t("menu_refresh"), menu)
        act_compact = QAction(i18n.t("menu_compact"), menu, checkable=True, checked=settings.compact_mode)
        act_demo = QAction(i18n.t("menu_demo"), menu, checkable=True, checked=settings.demo_mode)
        act_startup = QAction(i18n.t("menu_startup"), menu, checkable=True, checked=is_startup_enabled())
        act_alerts = QAction(i18n.t("menu_alerts"), menu, checkable=True, checked=settings.enable_alerts)
        act_ghost = QAction(i18n.t("menu_ghost_mode"), menu, checkable=True, checked=settings.click_through_mode)
        act_mobile = QAction(i18n.t("menu_mobile_hud"), menu)
        act_stats = QAction(i18n.t("menu_history_stats"), menu, checkable=True, checked=hud.is_stats_view_open)
        info = latest_update["info"]
        update_lbl = (
            i18n.t("menu_update_available", version=info.latest_version)
            if (info is not None and info.update_available)
            else i18n.t("menu_check_updates")
        )
        act_update = QAction(update_lbl, menu)
        act_quit = QAction(i18n.t("menu_exit"), menu)

        act_toggle.triggered.connect(toggle_hud)
        act_refresh.triggered.connect(trigger_refresh)
        act_compact.triggered.connect(hud.toggle_compact_mode)
        act_demo.triggered.connect(lambda: hud.exit_demo_mode() if settings.demo_mode else hud.enable_demo_mode())
        act_startup.triggered.connect(lambda: (set_startup_enabled(not is_startup_enabled()), sync_tray_checks()))
        act_alerts.triggered.connect(lambda: (setattr(settings, "enable_alerts", not settings.enable_alerts), settings.save(), sync_tray_checks()))
        act_ghost.triggered.connect(hud.toggle_click_through)
        act_mobile.triggered.connect(hud.show_mobile_qr_dialog)
        act_stats.triggered.connect(hud.toggle_stats_view)
        act_update.triggered.connect(
            lambda: hud.open_update_page()
            if (latest_update["info"] is not None and latest_update["info"].update_available)
            else trigger_update_check(True)
        )
        act_quit.triggered.connect(shutdown_all)

        corner_menu = menu.addMenu(i18n.t("menu_corner"))
        for key, title in [
            ("TopRight", i18n.t("corner_tr")),
            ("TopLeft", i18n.t("corner_tl")),
            ("BottomRight", i18n.t("corner_br")),
            ("BottomLeft", i18n.t("corner_bl")),
        ]:
            a = QAction(title, corner_menu)
            a.triggered.connect(lambda _c=False, k=key: (hud.show(), hud.snap_to_corner(k, persist=True)))
            corner_menu.addAction(a)

        lang_menu = menu.addMenu(i18n.t("menu_language"))
        for code, native in i18n.SUPPORTED_LANGUAGES:
            a = QAction(native, lang_menu, checkable=True, checked=(settings.language.lower() == code))
            a.triggered.connect(lambda _c=False, c=code: hud.set_language(c))
            lang_menu.addAction(a)

        menu.addAction(act_toggle)
        menu.addAction(act_refresh)
        menu.addSeparator()
        menu.addMenu(corner_menu)
        menu.addMenu(lang_menu)
        menu.addAction(act_compact)
        menu.addAction(act_demo)
        menu.addAction(act_startup)
        menu.addSeparator()
        menu.addAction(act_alerts)
        menu.addAction(act_stats)
        menu.addAction(act_ghost)
        menu.addAction(act_mobile)
        menu.addAction(act_update)
        menu.addSeparator()
        menu.addAction(act_quit)

        old_menu = tray.contextMenu()
        tray.setContextMenu(menu)
        if old_menu is not None:
            old_menu.deleteLater()

        tray_refs["compact"] = act_compact
        tray_refs["demo"] = act_demo
        tray_refs["startup"] = act_startup
        tray_refs["alerts"] = act_alerts
        tray_refs["ghost"] = act_ghost
        tray_refs["stats"] = act_stats
        tray_refs["update"] = act_update
        last_lang["code"] = i18n.get_language()

    def sync_tray_checks() -> None:
        if "compact" in tray_refs:
            tray_refs["compact"].setChecked(settings.compact_mode)
        if "demo" in tray_refs:
            tray_refs["demo"].setChecked(settings.demo_mode)
        if "startup" in tray_refs:
            tray_refs["startup"].setChecked(is_startup_enabled())
        if "alerts" in tray_refs:
            tray_refs["alerts"].setChecked(settings.enable_alerts)
        if "ghost" in tray_refs:
            tray_refs["ghost"].setChecked(settings.click_through_mode)
        if "stats" in tray_refs:
            tray_refs["stats"].setChecked(hud.is_stats_view_open)

    def sync_mobile_server() -> None:
        if settings.enable_mobile_server:
            if not companion.is_running:
                companion.start(settings.mobile_server_port)
        else:
            companion.stop()

    def trigger_update_check(manual: bool = False) -> None:
        def _worker() -> None:
            res = check_latest_release(APP_VERSION, ignore_cache=manual)
            bridge.update_checked.emit(res, manual)

        executor.submit(_worker)

    def on_update_checked(res: UpdateCheckResult, manual: bool) -> None:
        latest_update["info"] = res
        hud.set_update_available(res)
        if "update" in tray_refs and res.update_available:
            tray_refs["update"].setText(i18n.t("menu_update_available", version=res.latest_version))
        if manual and tray.supportsMessages():
            msg = (
                i18n.t("menu_update_available", version=res.latest_version)
                if res.update_available
                else i18n.t("update_none", version=APP_VERSION)
            )
            tray.showMessage("AI Quota HUD", msg, QSystemTrayIcon.MessageIcon.Information, 4000)

    tray.activated.connect(lambda reason: toggle_hud() if reason == QSystemTrayIcon.ActivationReason.Trigger else None)
    tray.show()

    def trigger_refresh() -> None:
        if fetching["active"]:
            return
        fetching["active"] = True
        hud.set_loading(True)

        def _worker() -> None:
            snap = QuotaAggregator.fetch_all(settings)
            bridge.finished.emit(snap)

        executor.submit(_worker)

    def on_snapshot(snap: MultiQuotaSnapshot) -> None:
        fetching["active"] = False
        history.record_snapshot(snap)
        companion.update_data(snap, history)
        for alert in alert_engine.evaluate(snap, settings):
            if tray.supportsMessages():
                icon = QSystemTrayIcon.MessageIcon.Information if alert.is_reset else QSystemTrayIcon.MessageIcon.Warning
                tray.showMessage(alert.title, alert.body, icon, 5000)
        hud.update_snapshot(snap)

        worst = snap.get_worst_fraction()
        if snap.is_demo:
            color = "#38BDF8"
        elif worst is None:
            color = "#F59E0B"
        elif worst >= 0.5:
            color = "#22C55E"
        elif worst >= 0.2:
            color = "#F59E0B"
        else:
            color = "#EF4444"
        tray.setIcon(build_tray_icon(color))

        parts = []
        for p in snap.providers:
            b = p.get_primary_bucket()
            if p.status == ProviderStatus.OK and b is not None:
                parts.append(f"{p.short_code} {b.percent}%")
        tray.setToolTip("AI Quota: " + " | ".join(parts) if parts else "AI Quota HUD")

    poll_timer = QTimer()
    poll_timer.setInterval(settings.refresh_interval_seconds * 1000)
    poll_timer.timeout.connect(trigger_refresh)
    poll_timer.start()

    tick_timer = QTimer()
    tick_timer.setInterval(1000)
    tick_timer.timeout.connect(hud.tick_countdowns)
    tick_timer.start()

    def on_settings_changed() -> None:
        poll_timer.setInterval(settings.refresh_interval_seconds * 1000)
        if last_lang["code"] != i18n.get_language():
            rebuild_tray_menu()
        else:
            sync_tray_checks()

    def shutdown_all() -> None:
        poll_timer.stop()
        tick_timer.stop()
        companion.stop()
        tray.hide()
        hud.close()
        executor.shutdown(wait=False)
        app.quit()

    bridge.finished.connect(on_snapshot)
    bridge.update_checked.connect(on_update_checked)
    hud.refresh_requested.connect(trigger_refresh)
    hud.settings_changed.connect(on_settings_changed)
    hud.mobile_server_toggle_requested.connect(sync_mobile_server)
    hud.check_update_requested.connect(lambda: trigger_update_check(True))
    hud.exit_requested.connect(shutdown_all)

    rebuild_tray_menu()
    hud.show()
    hud.ensure_on_screen()
    trigger_refresh()
    if settings.check_updates:
        trigger_update_check(False)
    return app.exec()
