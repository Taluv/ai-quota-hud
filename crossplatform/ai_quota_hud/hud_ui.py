from __future__ import annotations

import subprocess
import sys
from datetime import datetime, timezone
from typing import Dict, List, Optional, Tuple

from PySide6.QtCore import QPoint, QPointF, Qt, QUrl, Signal
from PySide6.QtGui import QAction, QColor, QDesktopServices, QGuiApplication, QMouseEvent, QPainter, QPen, QPolygonF
from PySide6.QtWidgets import (
    QDialog,
    QFrame,
    QHBoxLayout,
    QLabel,
    QLineEdit,
    QMenu,
    QProgressBar,
    QPushButton,
    QVBoxLayout,
    QWidget,
)

from . import i18n
from .analytics import HistoryStore, WeeklySummary, make_bucket_key
from .companion_server import CompanionServer
from .models import (
    AppSettings,
    MultiQuotaSnapshot,
    ProviderId,
    ProviderSnapshot,
    ProviderStatus,
    QuotaBucket,
    is_startup_enabled,
    set_startup_enabled,
)
from .providers import AntigravityProvider, ClaudeProvider
from .qr_code import encode_qr
from .updater import RELEASES_PAGE_URL, UpdateCheckResult

SCREEN_MARGIN = 14
EXPANDED_WIDTH = 286


def _health_hex(fraction: float) -> str:
    if fraction >= 0.5:
        return "#34D399"
    if fraction >= 0.2:
        return "#FBBF24"
    return "#F87171"


def _status_badge_text(status: ProviderStatus) -> str:
    if status == ProviderStatus.NOT_INSTALLED:
        return i18n.t("status_not_installed")
    if status == ProviderStatus.NEEDS_SETUP:
        return i18n.t("status_needs_setup")
    if status == ProviderStatus.WAITING_FOR_DATA:
        return i18n.t("status_waiting")
    if status == ProviderStatus.ERROR:
        return i18n.t("status_error")
    return ""


def _format_bucket_subtext(
    bucket: QuotaBucket,
    utc_now: datetime,
    provider_id: Optional[ProviderId] = None,
    is_demo: bool = False,
    history: Optional[HistoryStore] = None,
) -> str:
    countdown = bucket.get_reset_countdown_text(utc_now)
    reset_due = i18n.t("reset_due")
    reset_part = (
        i18n.t("cycle_unknown")
        if countdown == "—"
        else (countdown if countdown == reset_due else i18n.t("reset_in", countdown=countdown))
    )
    parts = [reset_part]
    if not is_demo and history is not None and provider_id is not None:
        key = make_bucket_key(provider_id, bucket.id)
        eta = history.estimate_time_to_empty(key, utc_now)
        if eta is not None:
            parts.append(i18n.t("eta_left", eta=i18n.format_countdown(int(eta.total_seconds()))))
    if bucket.extra_note:
        parts.append(bucket.extra_note)
    return " · ".join(parts)


class SparklineWidget(QWidget):
    def __init__(self, points: List[int], color_hex: str) -> None:
        super().__init__()
        self._points = points
        self._color = color_hex
        self.setFixedSize(36, 11)

    def paintEvent(self, event) -> None:  # noqa: N802
        if len(self._points) < 2:
            return
        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)
        painter.setPen(QPen(QColor(self._color), 1.3))
        w = float(self.width())
        h = float(self.height())
        poly = QPolygonF()
        n = len(self._points)
        for idx, val in enumerate(self._points):
            x = (idx / (n - 1)) * (w - 2.0) + 1.0
            clamped = max(0, min(100, val))
            y = h - 1.5 - (clamped / 100.0) * (h - 3.0)
            poly.append(QPointF(x, y))
        painter.drawPolyline(poly)
        painter.end()


class _QrMatrixWidget(QWidget):
    def __init__(self, text: str, size_px: int = 196) -> None:
        super().__init__()
        self._matrix = encode_qr(text)
        self._size_px = size_px
        self.setFixedSize(size_px, size_px)

    def set_text(self, text: str) -> None:
        self._matrix = encode_qr(text)
        self.update()

    def paintEvent(self, event) -> None:  # noqa: N802
        painter = QPainter(self)
        painter.fillRect(0, 0, self.width(), self.height(), QColor("#FFFFFF"))
        n = len(self._matrix)
        if n == 0:
            painter.end()
            return
        cell = float(min(self.width(), self.height())) / float(n + 4)
        painter.setBrush(QColor("#000000"))
        painter.setPen(Qt.PenStyle.NoPen)
        for r in range(n):
            for c in range(n):
                if self._matrix[r][c]:
                    painter.drawRect(
                        int((c + 2) * cell),
                        int((r + 2) * cell),
                        max(1, int(cell + 0.9)),
                        max(1, int(cell + 0.9)),
                    )
        painter.end()


class HudWindow(QWidget):
    refresh_requested = Signal()
    settings_changed = Signal()
    exit_requested = Signal()
    mobile_server_toggle_requested = Signal()
    check_update_requested = Signal()

    def __init__(self, settings: AppSettings) -> None:
        super().__init__()
        self.settings = settings
        self._snapshot: Optional[MultiQuotaSnapshot] = None
        self._history: Optional[HistoryStore] = None
        self._companion_server: Optional[CompanionServer] = None
        self._update_info: Optional[UpdateCheckResult] = None
        self._is_loading = False
        self._show_stats_view = False
        self._drag_offset: Optional[QPoint] = None
        self._bucket_rows: List[Tuple[QuotaBucket, QLabel, ProviderId, bool]] = []
        self._tab_buttons: Dict[str, QPushButton] = {}
        self._qr_dialog: Optional[QDialog] = None

        flags = Qt.WindowType.FramelessWindowHint | Qt.WindowType.WindowStaysOnTopHint | Qt.WindowType.Tool
        if self.settings.click_through_mode:
            flags |= Qt.WindowType.WindowTransparentForInput
        self.setWindowFlags(flags)
        self.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground, True)
        self.setWindowTitle("AI Quota HUD")

        self._build_ui()
        self.apply_settings_to_visuals()

    def _build_ui(self) -> None:
        outer = QVBoxLayout(self)
        outer.setContentsMargins(0, 0, 0, 0)

        self._card = QFrame()
        self._card.setObjectName("HudCard")
        self._card.setStyleSheet(
            """
            #HudCard {
                background-color: rgba(17, 22, 34, 236);
                border: 1px solid rgba(255, 255, 255, 56);
                border-radius: 12px;
            }
            QLabel {
                color: #E2E8F0;
                font-family: -apple-system, "Segoe UI", "Inter", sans-serif;
            }
            """
        )
        outer.addWidget(self._card)

        card_layout = QVBoxLayout(self._card)
        card_layout.setContentsMargins(10, 8, 10, 8)
        card_layout.setSpacing(0)

        # 1. Expanded root
        self._expanded_widget = QWidget()
        self._expanded_widget.setFixedWidth(EXPANDED_WIDTH)
        exp_layout = QVBoxLayout(self._expanded_widget)
        exp_layout.setContentsMargins(0, 0, 0, 0)
        exp_layout.setSpacing(6)

        exp_layout.addWidget(self._build_header())
        exp_layout.addWidget(self._build_tabs())

        self._body_widget = QWidget()
        self._body_layout = QVBoxLayout(self._body_widget)
        self._body_layout.setContentsMargins(0, 0, 0, 0)
        self._body_layout.setSpacing(6)
        exp_layout.addWidget(self._body_widget)

        exp_layout.addWidget(self._build_footer())
        card_layout.addWidget(self._expanded_widget)

        # 2. Compact pill root
        self._compact_widget = self._build_compact_pill()
        self._compact_widget.setVisible(False)
        card_layout.addWidget(self._compact_widget)

    def _build_header(self) -> QWidget:
        header = QWidget()
        row = QHBoxLayout(header)
        row.setContentsMargins(0, 0, 0, 0)
        row.setSpacing(4)

        self._status_dot = QLabel("●")
        self._status_dot.setStyleSheet("color: #38BDF8; font-size: 10px;")
        row.addWidget(self._status_dot)

        self._title_label = QLabel("AI Quota")
        self._title_label.setStyleSheet("color: #F1F5F9; font-size: 12px; font-weight: 600;")
        row.addWidget(self._title_label)

        self._exit_demo_btn = self._create_pill_btn(i18n.t("exit_demo"), "rgba(56, 189, 248, 42)", "#7DD3FC")
        self._exit_demo_btn.setToolTip(i18n.t("tip_exit_demo"))
        self._exit_demo_btn.setVisible(False)
        self._exit_demo_btn.clicked.connect(self.exit_demo_mode)
        row.addWidget(self._exit_demo_btn)

        self._update_badge_btn = self._create_pill_btn("↑", "rgba(52, 211, 153, 42)", "#6EE7B7")
        self._update_badge_btn.setVisible(False)
        self._update_badge_btn.clicked.connect(self.open_update_page)
        row.addWidget(self._update_badge_btn)

        row.addStretch(1)

        self._lr_btn = self._create_icon_btn("⇄", i18n.t("tip_lr"))
        self._lr_btn.clicked.connect(self.toggle_left_right)
        row.addWidget(self._lr_btn)

        self._tb_btn = self._create_icon_btn("⇕", i18n.t("tip_tb"))
        self._tb_btn.clicked.connect(self.toggle_top_bottom)
        row.addWidget(self._tb_btn)

        self._refresh_btn = self._create_icon_btn("↻", i18n.t("tip_refresh"))
        self._refresh_btn.clicked.connect(self.refresh_requested.emit)
        row.addWidget(self._refresh_btn)

        self._compact_btn = self._create_icon_btn("▸", i18n.t("tip_compact"))
        self._compact_btn.clicked.connect(self.toggle_compact_mode)
        row.addWidget(self._compact_btn)

        self._hide_btn = self._create_icon_btn("×", i18n.t("tip_hide"))
        self._hide_btn.clicked.connect(self.hide)
        row.addWidget(self._hide_btn)

        return header

    def _build_tabs(self) -> QWidget:
        bar = QWidget()
        row = QHBoxLayout(bar)
        row.setContentsMargins(0, 0, 0, 0)
        row.setSpacing(4)

        for key, label in [("All", i18n.t("tab_all")), ("Antigravity", "AGY"), ("Claude", "Claude"), ("Codex", "Codex")]:
            btn = QPushButton(label)
            btn.setCursor(Qt.CursorShape.PointingHandCursor)
            btn.clicked.connect(lambda _checked=False, k=key: self.select_tab(k))
            self._tab_buttons[key] = btn
            row.addWidget(btn)

        row.addStretch(1)
        self._update_tab_styles()
        return bar

    def _build_footer(self) -> QWidget:
        footer = QWidget()
        row = QHBoxLayout(footer)
        row.setContentsMargins(0, 2, 0, 0)
        row.setSpacing(6)

        self._footer_left = QLabel(i18n.t("loading"))
        self._footer_left.setStyleSheet("color: #94A3B8; font-size: 10px;")
        row.addWidget(self._footer_left)

        self._footer_demo_btn = self._create_pill_btn(i18n.t("try_demo"), "rgba(255, 255, 255, 30)", "#CBD5E1")
        self._footer_demo_btn.setVisible(False)
        self._footer_demo_btn.clicked.connect(self.enable_demo_mode)
        row.addWidget(self._footer_demo_btn)

        row.addStretch(1)

        self._footer_right = QLabel("")
        self._footer_right.setStyleSheet("color: #64748B; font-size: 10px;")
        row.addWidget(self._footer_right)
        return footer

    def _build_compact_pill(self) -> QWidget:
        pill = QWidget()
        row = QHBoxLayout(pill)
        row.setContentsMargins(0, 0, 0, 0)
        row.setSpacing(5)

        self._pill_summary_container = QWidget()
        self._pill_summary_layout = QHBoxLayout(self._pill_summary_container)
        self._pill_summary_layout.setContentsMargins(0, 0, 4, 0)
        self._pill_summary_layout.setSpacing(4)
        row.addWidget(self._pill_summary_container)

        self._pill_exit_demo_btn = self._create_pill_btn(i18n.t("demo_chip"), "rgba(56, 189, 248, 42)", "#7DD3FC")
        self._pill_exit_demo_btn.setToolTip(i18n.t("tip_exit_demo"))
        self._pill_exit_demo_btn.setVisible(False)
        self._pill_exit_demo_btn.clicked.connect(self.exit_demo_mode)
        row.addWidget(self._pill_exit_demo_btn)

        self._pill_lr_btn = self._create_icon_btn("⇄", i18n.t("tip_lr"))
        self._pill_lr_btn.clicked.connect(self.toggle_left_right)
        row.addWidget(self._pill_lr_btn)

        self._pill_exp_btn = self._create_icon_btn("▾", i18n.t("tip_expand"))
        self._pill_exp_btn.clicked.connect(self.toggle_compact_mode)
        row.addWidget(self._pill_exp_btn)
        return pill

    def _create_icon_btn(self, glyph: str, tooltip: str) -> QPushButton:
        btn = QPushButton(glyph)
        btn.setToolTip(tooltip)
        btn.setFixedSize(20, 20)
        btn.setCursor(Qt.CursorShape.PointingHandCursor)
        btn.setStyleSheet(
            """
            QPushButton {
                color: #CBD5E1;
                background: transparent;
                border: none;
                border-radius: 4px;
                font-size: 11px;
                padding: 0;
            }
            QPushButton:hover {
                background: rgba(255, 255, 255, 36);
            }
            """
        )
        return btn

    def _create_pill_btn(self, text: str, bg: str, fg: str) -> QPushButton:
        btn = QPushButton(text)
        btn.setCursor(Qt.CursorShape.PointingHandCursor)
        btn.setStyleSheet(
            f"""
            QPushButton {{
                color: {fg};
                background: {bg};
                border: none;
                border-radius: 4px;
                font-size: 10px;
                font-weight: 600;
                padding: 2px 6px;
            }}
            QPushButton:hover {{
                background: rgba(255, 255, 255, 55);
            }}
            """
        )
        return btn

    def _update_tab_styles(self) -> None:
        active = self.settings.active_tab.lower()
        for key, btn in self._tab_buttons.items():
            selected = key.lower() == active
            bg = "rgba(255, 255, 255, 34)" if selected else "rgba(255, 255, 255, 13)"
            fg = "#F8FAFC" if selected else "#94A3B8"
            btn.setStyleSheet(
                f"""
                QPushButton {{
                    color: {fg};
                    background: {bg};
                    border: none;
                    border-radius: 6px;
                    font-size: 10.5px;
                    font-weight: 600;
                    padding: 3px 8px;
                }}
                QPushButton:hover {{
                    background: rgba(255, 255, 255, 42);
                }}
                """
            )

    def select_tab(self, tab_key: str) -> None:
        self.settings.active_tab = tab_key or "All"
        self.settings.save()
        self._update_tab_styles()
        self._render_body()
        self._repack_and_snap()
        self.settings_changed.emit()

    def set_loading(self, loading: bool) -> None:
        self._is_loading = loading
        if loading:
            self._status_dot.setStyleSheet("color: #38BDF8; font-size: 10px;")
            self._footer_left.setText(i18n.t("updating"))

    def set_language(self, code: str) -> None:
        self.settings.language = i18n.set_language(code)
        self.settings.save()
        self.apply_language()
        self.settings_changed.emit()

    def apply_language(self) -> None:
        self._exit_demo_btn.setText(i18n.t("exit_demo"))
        self._exit_demo_btn.setToolTip(i18n.t("tip_exit_demo"))
        self._pill_exit_demo_btn.setText(i18n.t("demo_chip"))
        self._pill_exit_demo_btn.setToolTip(i18n.t("tip_exit_demo"))
        self._footer_demo_btn.setText(i18n.t("try_demo"))

        self._lr_btn.setToolTip(i18n.t("tip_lr"))
        self._tb_btn.setToolTip(i18n.t("tip_tb"))
        self._refresh_btn.setToolTip(i18n.t("tip_refresh"))
        self._compact_btn.setToolTip(i18n.t("tip_compact"))
        self._hide_btn.setToolTip(i18n.t("tip_hide"))
        self._pill_lr_btn.setToolTip(i18n.t("tip_lr"))
        self._pill_exp_btn.setToolTip(i18n.t("tip_expand"))

        if "All" in self._tab_buttons:
            self._tab_buttons["All"].setText(i18n.t("tab_all"))

        if self._snapshot is not None:
            self.update_snapshot(self._snapshot)
        else:
            self._footer_left.setText(i18n.t("updating") if self._is_loading else i18n.t("loading"))
            self._render_body()
            self._render_compact_pill()
            self._repack_and_snap()

    def update_snapshot(self, snapshot: MultiQuotaSnapshot) -> None:
        self._snapshot = snapshot
        self._is_loading = False
        self._exit_demo_btn.setVisible(self.settings.demo_mode)
        self._pill_exit_demo_btn.setVisible(self.settings.demo_mode)
        self._render_body()
        self._render_compact_pill()
        self._update_header_footer()
        self._repack_and_snap()

    def _update_header_footer(self) -> None:
        if self._snapshot is None:
            return
        if self.settings.demo_mode:
            self._status_dot.setStyleSheet("color: #38BDF8; font-size: 10px;")
            self._footer_left.setText(i18n.t("demo_mode_label"))
            self._footer_right.setText(i18n.t("demo_sources"))
            self._footer_demo_btn.setVisible(False)
            return

        worst = self._snapshot.get_worst_fraction()
        if worst is not None:
            self._status_dot.setStyleSheet(f"color: {_health_hex(worst)}; font-size: 10px;")
            self._footer_demo_btn.setVisible(False)
        else:
            self._status_dot.setStyleSheet("color: #F59E0B; font-size: 10px;")
            self._footer_demo_btn.setVisible(True)

        local_dt = self._snapshot.fetched_at_utc.astimezone()
        self._footer_left.setText(i18n.t("updated_at", time=local_dt.strftime("%H:%M")))
        ok_count = self._snapshot.count_ok_providers()
        self._footer_right.setText(
            i18n.t("active_sources", count=ok_count) if ok_count > 0 else i18n.t("no_data")
        )

    @staticmethod
    def _clear_layout(layout) -> None:
        while layout.count():
            item = layout.takeAt(0)
            w = item.widget()
            if w is not None:
                w.deleteLater()

    def _render_body(self) -> None:
        self._bucket_rows.clear()
        self._clear_layout(self._body_layout)

        if self._show_stats_view:
            self._body_layout.addWidget(self._build_stats_card())
            return

        if self._snapshot is None or not self._snapshot.providers:
            lbl = QLabel(i18n.t("checking_sources"))
            lbl.setStyleSheet("color: #94A3B8; font-size: 11px;")
            self._body_layout.addWidget(lbl)
            return

        tab = self.settings.active_tab.lower()
        visible = [
            p
            for p in self._snapshot.providers
            if tab == "all" or p.display_name.lower() == tab
        ]
        if not visible:
            lbl = QLabel(i18n.t("provider_disabled"))
            lbl.setStyleSheet("color: #94A3B8; font-size: 11px;")
            self._body_layout.addWidget(lbl)
            return

        is_all = tab == "all"
        for p in visible:
            self._body_layout.addWidget(self._build_provider_card(p, compact_spacing=is_all))

    def _build_provider_card(self, p: ProviderSnapshot, compact_spacing: bool) -> QFrame:
        card = QFrame()
        card.setStyleSheet(
            """
            QFrame {
                background-color: rgba(255, 255, 255, 18);
                border: 1px solid rgba(255, 255, 255, 26);
                border-radius: 8px;
            }
            """
        )
        col = QVBoxLayout(card)
        col.setContentsMargins(8, 6, 8, 6)
        col.setSpacing(4)

        top = QHBoxLayout()
        top.setContentsMargins(0, 0, 0, 0)
        dot = QLabel("●")
        dot.setStyleSheet(f"color: {p.accent_hex}; font-size: 9px; border: none; background: transparent;")
        top.addWidget(dot)

        name = QLabel(p.display_name)
        name.setStyleSheet("color: #F1F5F9; font-size: 11.5px; font-weight: 600; border: none; background: transparent;")
        top.addWidget(name)
        top.addStretch(1)

        meta_text = (p.plan or p.source) if p.status == ProviderStatus.OK else _status_badge_text(p.status)
        meta = QLabel(meta_text)
        meta.setStyleSheet("color: #94A3B8; font-size: 10px; border: none; background: transparent;")
        top.addWidget(meta)
        col.addLayout(top)

        if p.status == ProviderStatus.OK and p.buckets:
            filtered = [
                b for b in p.buckets
                if not (p.provider == ProviderId.ANTIGRAVITY and not self.settings.show_antigravity_3p and b.is_third_party_bucket())
            ]
            if not filtered:
                filtered = p.buckets
            buckets = filtered[:2] if compact_spacing else filtered
            now_utc = datetime.now(timezone.utc)
            for b in buckets:
                col.addWidget(self._build_bucket_row(b, now_utc, p.provider, self.settings.demo_mode))
        else:
            msg = QLabel(p.get_localized_message())
            msg.setWordWrap(True)
            msg.setStyleSheet("color: #CBD5E1; font-size: 10.5px; border: none; background: transparent;")
            col.addWidget(msg)

            btn_row = QHBoxLayout()
            btn_row.setContentsMargins(0, 2, 0, 0)
            btn_row.setSpacing(5)

            if p.provider == ProviderId.ANTIGRAVITY and p.status == ProviderStatus.NOT_INSTALLED:
                b = self._create_pill_btn(i18n.t("btn_install_agy"), "#38BDF8", "#0F172A")
                b.clicked.connect(self._launch_agy_install)
                btn_row.addWidget(b)
            elif p.provider == ProviderId.ANTIGRAVITY and p.status == ProviderStatus.NEEDS_SETUP:
                b = self._create_pill_btn(i18n.t("btn_login_agy"), "#38BDF8", "#0F172A")
                b.clicked.connect(self._launch_agy_login)
                btn_row.addWidget(b)
            elif p.provider == ProviderId.CLAUDE and p.status == ProviderStatus.NEEDS_SETUP:
                b = self._create_pill_btn(i18n.t("btn_connect_claude"), "#F59E0B", "#0F172A")
                b.clicked.connect(self._connect_claude_bridge)
                btn_row.addWidget(b)

            retry = self._create_pill_btn(i18n.t("btn_retry"), "rgba(255, 255, 255, 34)", "#E2E8F0")
            retry.clicked.connect(self.refresh_requested.emit)
            btn_row.addWidget(retry)
            btn_row.addStretch(1)
            col.addLayout(btn_row)

        return card

    def _build_bucket_row(
        self,
        bucket: QuotaBucket,
        now_utc: datetime,
        provider_id: ProviderId,
        is_demo: bool,
    ) -> QWidget:
        holder = QWidget()
        holder.setStyleSheet("border: none; background: transparent;")
        col = QVBoxLayout(holder)
        col.setContentsMargins(0, 1, 0, 0)
        col.setSpacing(2)

        top = QHBoxLayout()
        top.setContentsMargins(0, 0, 0, 0)
        lbl = QLabel(i18n.localize_bucket_label(bucket.id, bucket.display_name, bucket.window))
        lbl.setStyleSheet("color: #CBD5E1; font-size: 11px;")
        top.addWidget(lbl)
        top.addStretch(1)

        color = _health_hex(bucket.remaining_fraction)

        if self.settings.show_sparklines:
            key = make_bucket_key(provider_id, bucket.id)
            pts = (
                HistoryStore.get_demo_sparkline(key)
                if is_demo
                else (self._history.get_sparkline_points(key, 18) if self._history is not None else [])
            )
            if len(pts) >= 2:
                top.addWidget(SparklineWidget(pts, color))

        pct = QLabel(f"{bucket.percent}%")
        pct.setStyleSheet(f"color: {color}; font-size: 11.5px; font-weight: 700;")
        top.addWidget(pct)
        col.addLayout(top)

        bar = QProgressBar()
        bar.setRange(0, 100)
        bar.setValue(bucket.percent)
        bar.setTextVisible(False)
        bar.setFixedHeight(5)
        bar.setStyleSheet(
            f"""
            QProgressBar {{
                background: rgba(255, 255, 255, 34);
                border: none;
                border-radius: 2px;
            }}
            QProgressBar::chunk {{
                background: {color};
                border-radius: 2px;
            }}
            """
        )
        col.addWidget(bar)

        reset_lbl = QLabel(_format_bucket_subtext(bucket, now_utc, provider_id, is_demo, self._history))
        reset_lbl.setStyleSheet("color: #94A3B8; font-size: 9.5px;")
        col.addWidget(reset_lbl)

        self._bucket_rows.append((bucket, reset_lbl, provider_id, is_demo))
        return holder

    def _build_stats_card(self) -> QFrame:
        card = QFrame()
        card.setStyleSheet(
            """
            QFrame {
                background-color: rgba(255, 255, 255, 18);
                border: 1px solid rgba(255, 255, 255, 26);
                border-radius: 8px;
            }
            """
        )
        col = QVBoxLayout(card)
        col.setContentsMargins(9, 8, 9, 8)
        col.setSpacing(4)

        head = QLabel(i18n.t("stats_title"))
        head.setStyleSheet("color: #F1F5F9; font-size: 11.5px; font-weight: 600; border: none; background: transparent;")
        col.addWidget(head)

        summary = self._history.get_weekly_summary(datetime.now(timezone.utc)) if self._history else WeeklySummary()
        if not summary.consumed_by_provider and summary.peak_local_hour < 0:
            empty = QLabel(i18n.t("stats_no_history"))
            empty.setWordWrap(True)
            empty.setStyleSheet("color: #94A3B8; font-size: 10.5px; border: none; background: transparent;")
            col.addWidget(empty)
        else:
            if summary.peak_local_hour >= 0:
                peak = QLabel(i18n.t("stats_peak_hour", hour=f"{summary.peak_local_hour:02d}"))
                peak.setStyleSheet("color: #7DD3FC; font-size: 10.5px; border: none; background: transparent;")
                col.addWidget(peak)
            for prov_name, consumed in summary.consumed_by_provider.items():
                row_lbl = QLabel(i18n.t("stats_weekly_used", provider=prov_name, pct=consumed))
                row_lbl.setStyleSheet("color: #CBD5E1; font-size: 10.5px; border: none; background: transparent;")
                col.addWidget(row_lbl)

        back_btn = self._create_pill_btn(i18n.t("stats_close"), "rgba(56, 189, 248, 42)", "#7DD3FC")
        back_btn.setFixedHeight(22)
        back_btn.clicked.connect(self.toggle_stats_view)
        col.addWidget(back_btn, alignment=Qt.AlignmentFlag.AlignLeft)
        return card

    def _render_compact_pill(self) -> None:
        self._clear_layout(self._pill_summary_layout)
        if self._snapshot is None or not self._snapshot.providers:
            lbl = QLabel("AI Quota ...")
            lbl.setStyleSheet("color: #CBD5E1; font-size: 11.5px; font-weight: 600;")
            self._pill_summary_layout.addWidget(lbl)
            return

        shown = 0
        for p in self._snapshot.providers:
            if p.status != ProviderStatus.OK:
                continue
            compact_buckets = p.get_compact_buckets()
            if not compact_buckets:
                continue
            if shown > 0:
                sep = QLabel("·")
                sep.setStyleSheet("color: #475569; font-size: 11px;")
                self._pill_summary_layout.addWidget(sep)

            dot = QLabel("●")
            dot.setStyleSheet(f"color: {p.accent_hex}; font-size: 9px;")
            self._pill_summary_layout.addWidget(dot)

            code = QLabel(p.short_code)
            code.setStyleSheet("color: #CBD5E1; font-size: 11px; font-weight: 600;")
            self._pill_summary_layout.addWidget(code)

            for b in compact_buckets:
                pct = QLabel(f"{b.percent}%")
                pct.setToolTip(f"{i18n.localize_bucket_label(b.id, b.display_name, b.window)}: {b.percent}%")
                pct.setStyleSheet(f"color: {_health_hex(b.remaining_fraction)}; font-size: 11.5px; font-weight: 700;")
                self._pill_summary_layout.addWidget(pct)
            shown += 1

        if shown == 0:
            lbl = QLabel(i18n.t("setup_pill"))
            lbl.setStyleSheet("color: #FBBF24; font-size: 11.5px; font-weight: 600;")
            self._pill_summary_layout.addWidget(lbl)

    def tick_countdowns(self) -> None:
        if self._is_loading or not self._bucket_rows:
            return
        now_utc = datetime.now(timezone.utc)
        for bucket, lbl, provider_id, is_demo in self._bucket_rows:
            lbl.setText(_format_bucket_subtext(bucket, now_utc, provider_id, is_demo, self._history))

    def attach_services(self, history: HistoryStore, companion_server: CompanionServer) -> None:
        self._history = history
        self._companion_server = companion_server

    def set_update_available(self, info: Optional[UpdateCheckResult]) -> None:
        self._update_info = info
        if info is not None and info.update_available and info.latest_version:
            self._update_badge_btn.setText(i18n.t("update_badge", version=info.latest_version))
            self._update_badge_btn.setToolTip(i18n.t("menu_update_available", version=info.latest_version))
            self._update_badge_btn.setVisible(True)
        else:
            self._update_badge_btn.setVisible(False)

    def open_update_page(self) -> None:
        url = self._update_info.release_url if (self._update_info and self._update_info.release_url) else RELEASES_PAGE_URL
        QDesktopServices.openUrl(QUrl(url))

    @property
    def is_stats_view_open(self) -> bool:
        return self._show_stats_view

    def toggle_stats_view(self) -> None:
        self._show_stats_view = not self._show_stats_view
        if self.settings.compact_mode and self._show_stats_view:
            self.settings.compact_mode = False
            self.settings.save()
            self.apply_settings_to_visuals()
        self._render_body()
        self._repack_and_snap()
        self.settings_changed.emit()

    def set_click_through(self, enabled: bool) -> None:
        self.settings.click_through_mode = enabled
        self.settings.save()
        was_visible = self.isVisible()
        flags = Qt.WindowType.FramelessWindowHint | Qt.WindowType.WindowStaysOnTopHint | Qt.WindowType.Tool
        if enabled:
            flags |= Qt.WindowType.WindowTransparentForInput
        self.setWindowFlags(flags)
        self.apply_settings_to_visuals()
        if was_visible:
            self.show()
        self.settings_changed.emit()

    def toggle_click_through(self) -> None:
        self.set_click_through(not self.settings.click_through_mode)

    def apply_settings_to_visuals(self) -> None:
        op = min(self.settings.opacity, 0.42) if self.settings.click_through_mode else self.settings.opacity
        self.setWindowOpacity(op)
        border_col = "rgba(56, 189, 248, 120)" if self.settings.click_through_mode else "rgba(255, 255, 255, 56)"
        self._card.setStyleSheet(
            f"""
            #HudCard {{
                background-color: rgba(17, 22, 34, 236);
                border: 1px solid {border_col};
                border-radius: 12px;
            }}
            QLabel {{
                color: #E2E8F0;
                font-family: -apple-system, "Segoe UI", "Inter", sans-serif;
            }}
            """
        )
        self._exit_demo_btn.setVisible(self.settings.demo_mode)
        self._pill_exit_demo_btn.setVisible(self.settings.demo_mode)
        self._update_tab_styles()
        self._expanded_widget.setVisible(not self.settings.compact_mode)
        self._compact_widget.setVisible(self.settings.compact_mode)
        self._repack_and_snap()

    def _repack_and_snap(self) -> None:
        self.adjustSize()
        if self.settings.corner.lower() != "custom":
            self.snap_to_corner(self.settings.corner, persist=False)

    def toggle_compact_mode(self) -> None:
        self.settings.compact_mode = not self.settings.compact_mode
        self.settings.save()
        self.apply_settings_to_visuals()
        self.settings_changed.emit()

    def enable_demo_mode(self) -> None:
        self.settings.demo_mode = True
        self.settings.save()
        self.apply_settings_to_visuals()
        self.settings_changed.emit()
        self.refresh_requested.emit()

    def exit_demo_mode(self) -> None:
        self.settings.demo_mode = False
        self.settings.save()
        self.apply_settings_to_visuals()
        self.settings_changed.emit()
        self.refresh_requested.emit()

    def toggle_left_right(self) -> None:
        cur = self.settings.corner
        mapping = {
            "TopRight": "TopLeft",
            "TopLeft": "TopRight",
            "BottomRight": "BottomLeft",
            "BottomLeft": "BottomRight",
        }
        nxt = mapping.get(cur)
        if nxt is None:
            screen = QGuiApplication.primaryScreen().availableGeometry()
            is_right = (self.x() + self.width() / 2) >= (screen.left() + screen.width() / 2)
            is_bottom = (self.y() + self.height() / 2) >= (screen.top() + screen.height() / 2)
            nxt = ("BottomLeft" if is_bottom else "TopLeft") if is_right else ("BottomRight" if is_bottom else "TopRight")
        self.snap_to_corner(nxt, persist=True)

    def toggle_top_bottom(self) -> None:
        cur = self.settings.corner
        mapping = {
            "TopRight": "BottomRight",
            "BottomRight": "TopRight",
            "TopLeft": "BottomLeft",
            "BottomLeft": "TopLeft",
        }
        nxt = mapping.get(cur)
        if nxt is None:
            screen = QGuiApplication.primaryScreen().availableGeometry()
            is_right = (self.x() + self.width() / 2) >= (screen.left() + screen.width() / 2)
            is_bottom = (self.y() + self.height() / 2) >= (screen.top() + screen.height() / 2)
            nxt = ("TopRight" if is_right else "TopLeft") if is_bottom else ("BottomRight" if is_right else "BottomLeft")
        self.snap_to_corner(nxt, persist=True)

    def snap_to_corner(self, corner: str, persist: bool = True) -> None:
        self.adjustSize()
        screen = QGuiApplication.primaryScreen().availableGeometry()
        w = max(self.width(), 140)
        h = max(self.height(), 36)

        c = (corner or "TopRight").lower()
        if c == "topleft":
            x = screen.left() + SCREEN_MARGIN
            y = screen.top() + SCREEN_MARGIN
            norm = "TopLeft"
        elif c == "bottomright":
            x = screen.right() - w - SCREEN_MARGIN
            y = screen.bottom() - h - SCREEN_MARGIN
            norm = "BottomRight"
        elif c == "bottomleft":
            x = screen.left() + SCREEN_MARGIN
            y = screen.bottom() - h - SCREEN_MARGIN
            norm = "BottomLeft"
        else:
            x = screen.right() - w - SCREEN_MARGIN
            y = screen.top() + SCREEN_MARGIN
            norm = "TopRight"

        self.move(int(x), int(y))
        if persist:
            self.settings.corner = norm
            self.settings.save()
            self.settings_changed.emit()

    def ensure_on_screen(self) -> None:
        if self.settings.corner.lower() == "custom":
            screen = QGuiApplication.primaryScreen().availableGeometry()
            x = max(screen.left(), min(int(self.settings.custom_left), screen.right() - self.width()))
            y = max(screen.top(), min(int(self.settings.custom_top), screen.bottom() - self.height()))
            self.move(x, y)
        else:
            self.snap_to_corner(self.settings.corner, persist=False)

    def _connect_claude_bridge(self) -> None:
        ClaudeProvider.configure_statusline_bridge()
        self.refresh_requested.emit()

    @staticmethod
    def _launch_agy_install() -> None:
        if sys.platform == "darwin":
            subprocess.Popen(
                ["osascript", "-e", 'tell app "Terminal" to do script "curl -fsSL https://antigravity.google/cli/install.sh | sh && echo Run: agy"']
            )
        else:
            subprocess.Popen(["x-terminal-emulator", "-e", "bash -lc 'curl -fsSL https://antigravity.google/cli/install.sh | sh; exec bash'"])

    def _launch_agy_login(self) -> None:
        exe = AntigravityProvider.find_executable(self.settings) or "agy"
        if sys.platform == "darwin":
            subprocess.Popen(["osascript", "-e", f'tell app "Terminal" to do script "{exe}"'])
        else:
            subprocess.Popen(["x-terminal-emulator", "-e", exe])

    def mousePressEvent(self, event: QMouseEvent) -> None:
        if event.button() == Qt.MouseButton.LeftButton:
            self._drag_offset = event.globalPosition().toPoint() - self.frameGeometry().topLeft()
            event.accept()
        elif event.button() == Qt.MouseButton.RightButton:
            self._open_context_menu(event.globalPosition().toPoint())
            event.accept()

    def mouseMoveEvent(self, event: QMouseEvent) -> None:
        if self._drag_offset is not None and (event.buttons() & Qt.MouseButton.LeftButton):
            self.move(event.globalPosition().toPoint() - self._drag_offset)
            event.accept()

    def mouseReleaseEvent(self, event: QMouseEvent) -> None:
        if event.button() == Qt.MouseButton.LeftButton and self._drag_offset is not None:
            self._drag_offset = None
            self.settings.corner = "Custom"
            self.settings.custom_left = float(self.x())
            self.settings.custom_top = float(self.y())
            self.settings.save()
            self.settings_changed.emit()

    def mouseDoubleClickEvent(self, event: QMouseEvent) -> None:
        if event.button() == Qt.MouseButton.LeftButton:
            self.toggle_compact_mode()
            event.accept()

    def _open_context_menu(self, global_pos: QPoint) -> None:
        menu = QMenu(self)

        act_refresh = QAction(i18n.t("menu_refresh"), menu)
        act_refresh.triggered.connect(self.refresh_requested.emit)
        menu.addAction(act_refresh)

        act_compact = QAction(i18n.t("menu_compact"), menu, checkable=True, checked=self.settings.compact_mode)
        act_compact.triggered.connect(self.toggle_compact_mode)
        menu.addAction(act_compact)

        tab_menu = menu.addMenu(i18n.t("menu_tabs"))
        for key, title in [("All", i18n.t("tab_all")), ("Antigravity", "Antigravity"), ("Claude", "Claude"), ("Codex", "Codex")]:
            a = QAction(title, tab_menu, checkable=True, checked=(self.settings.active_tab.lower() == key.lower()))
            a.triggered.connect(lambda _c=False, k=key: self.select_tab(k))
            tab_menu.addAction(a)

        prov_menu = menu.addMenu(i18n.t("menu_providers"))
        for attr, title in [
            ("enable_antigravity", "Antigravity (agy)"),
            ("enable_claude", "Claude Code"),
            ("enable_codex", "Codex CLI"),
            ("show_antigravity_3p", i18n.t("menu_show_3p")),
        ]:
            cur = getattr(self.settings, attr)
            a = QAction(title, prov_menu, checkable=True, checked=cur)
            a.triggered.connect(lambda _c=False, name=attr, val=not cur: self._toggle_provider(name, val))
            prov_menu.addAction(a)

        corner_menu = menu.addMenu(i18n.t("menu_corner"))
        for key, title in [
            ("TopRight", i18n.t("corner_tr")),
            ("TopLeft", i18n.t("corner_tl")),
            ("BottomRight", i18n.t("corner_br")),
            ("BottomLeft", i18n.t("corner_bl")),
        ]:
            a = QAction(title, corner_menu, checkable=True, checked=(self.settings.corner.lower() == key.lower()))
            a.triggered.connect(lambda _c=False, k=key: self.snap_to_corner(k, persist=True))
            corner_menu.addAction(a)

        lang_menu = menu.addMenu(i18n.t("menu_language"))
        for code, native in i18n.SUPPORTED_LANGUAGES:
            a = QAction(native, lang_menu, checkable=True, checked=(self.settings.language.lower() == code))
            a.triggered.connect(lambda _c=False, c=code: self.set_language(c))
            lang_menu.addAction(a)

        int_menu = menu.addMenu(i18n.t("menu_interval"))
        for sec, title in [(30, i18n.t("int_30s")), (60, i18n.t("int_1m")), (120, i18n.t("int_2m")), (300, i18n.t("int_5m"))]:
            a = QAction(title, int_menu, checkable=True, checked=(self.settings.refresh_interval_seconds == sec))
            a.triggered.connect(lambda _c=False, s=sec: self._set_interval(s))
            int_menu.addAction(a)

        op_menu = menu.addMenu(i18n.t("menu_opacity"))
        for op, title in [(1.0, "100%"), (0.92, "92%"), (0.80, "80%"), (0.65, "65%")]:
            a = QAction(title, op_menu, checkable=True, checked=(abs(self.settings.opacity - op) < 0.03))
            a.triggered.connect(lambda _c=False, val=op: self._set_opacity(val))
            op_menu.addAction(a)

        act_demo = QAction(i18n.t("menu_demo"), menu, checkable=True, checked=self.settings.demo_mode)
        act_demo.triggered.connect(lambda: self.exit_demo_mode() if self.settings.demo_mode else self.enable_demo_mode())
        menu.addAction(act_demo)

        act_startup = QAction(i18n.t("menu_startup"), menu, checkable=True, checked=is_startup_enabled())
        act_startup.triggered.connect(lambda: (set_startup_enabled(not is_startup_enabled()), self.settings_changed.emit()))
        menu.addAction(act_startup)

        menu.addSeparator()

        act_alerts = QAction(i18n.t("menu_alerts"), menu, checkable=True, checked=self.settings.enable_alerts)
        act_alerts.triggered.connect(self._toggle_alerts)
        menu.addAction(act_alerts)

        thresh_menu = menu.addMenu(i18n.t("menu_alert_threshold"))
        for pct in (10, 15, 20, 30):
            a = QAction(f"{pct}%", thresh_menu, checkable=True, checked=(self.settings.alert_threshold_percent == pct))
            a.triggered.connect(lambda _c=False, v=pct: self._set_alert_threshold(v))
            thresh_menu.addAction(a)

        act_spark = QAction(i18n.t("menu_sparklines"), menu, checkable=True, checked=self.settings.show_sparklines)
        act_spark.triggered.connect(self._toggle_sparklines)
        menu.addAction(act_spark)

        act_stats = QAction(i18n.t("menu_history_stats"), menu, checkable=True, checked=self._show_stats_view)
        act_stats.triggered.connect(self.toggle_stats_view)
        menu.addAction(act_stats)

        act_ghost = QAction(i18n.t("menu_ghost_mode"), menu, checkable=True, checked=self.settings.click_through_mode)
        act_ghost.triggered.connect(self.toggle_click_through)
        menu.addAction(act_ghost)

        act_mobile = QAction(i18n.t("menu_mobile_hud"), menu)
        act_mobile.triggered.connect(self.show_mobile_qr_dialog)
        menu.addAction(act_mobile)

        update_lbl = (
            i18n.t("menu_update_available", version=self._update_info.latest_version)
            if (self._update_info and self._update_info.update_available)
            else i18n.t("menu_check_updates")
        )
        act_update = QAction(update_lbl, menu)
        act_update.triggered.connect(
            lambda: self.open_update_page()
            if (self._update_info and self._update_info.update_available)
            else self.check_update_requested.emit()
        )
        menu.addAction(act_update)

        menu.addSeparator()
        act_hide = QAction(i18n.t("menu_hide"), menu)
        act_hide.triggered.connect(self.hide)
        menu.addAction(act_hide)

        act_exit = QAction(i18n.t("menu_exit"), menu)
        act_exit.triggered.connect(self.exit_requested.emit)
        menu.addAction(act_exit)

        menu.exec(global_pos)

    def _toggle_alerts(self) -> None:
        self.settings.enable_alerts = not self.settings.enable_alerts
        self.settings.save()
        self.settings_changed.emit()

    def _set_alert_threshold(self, pct: int) -> None:
        self.settings.alert_threshold_percent = pct
        self.settings.save()
        self.settings_changed.emit()

    def _toggle_sparklines(self) -> None:
        self.settings.show_sparklines = not self.settings.show_sparklines
        self.settings.save()
        self._render_body()
        self._repack_and_snap()
        self.settings_changed.emit()

    def show_mobile_qr_dialog(self) -> None:
        if self._companion_server is not None and not self._companion_server.is_running:
            self.settings.enable_mobile_server = True
            self.settings.save()
            self.mobile_server_toggle_requested.emit()

        if self._qr_dialog is not None:
            self._qr_dialog.close()
            self._qr_dialog = None

        dlg = QDialog()
        dlg.setWindowTitle(i18n.t("qr_title"))
        dlg.setWindowFlags(dlg.windowFlags() | Qt.WindowType.WindowStaysOnTopHint)
        dlg.setFixedWidth(330)
        dlg.setStyleSheet("QDialog { background-color: #0F172A; color: #F8FAFC; }")

        col = QVBoxLayout(dlg)
        col.setContentsMargins(16, 14, 16, 14)
        col.setSpacing(8)

        title = QLabel(i18n.t("qr_title"))
        title.setStyleSheet("font-size: 15px; font-weight: 700; color: #F8FAFC;")
        col.addWidget(title)

        sub = QLabel(i18n.t("qr_subtitle"))
        sub.setWordWrap(True)
        sub.setStyleSheet("font-size: 11.5px; color: #94A3B8;")
        col.addWidget(sub)

        url = self._companion_server.get_lan_url() if self._companion_server else "http://127.0.0.1:7890/"
        qr_widget = _QrMatrixWidget(url, 196)
        col.addWidget(qr_widget, alignment=Qt.AlignmentFlag.AlignCenter)

        url_edit = QLineEdit(url)
        url_edit.setReadOnly(True)
        url_edit.setAlignment(Qt.AlignmentFlag.AlignCenter)
        url_edit.setStyleSheet(
            "background: #1E293B; color: #7DD3FC; border: 1px solid #334155; border-radius: 6px; padding: 5px; font-family: monospace;"
        )
        col.addWidget(url_edit)

        hint = QLabel(i18n.t("qr_hint"))
        hint.setWordWrap(True)
        hint.setStyleSheet("font-size: 10.5px; color: #94A3B8;")
        col.addWidget(hint)

        btn_row = QHBoxLayout()
        copy_btn = self._create_pill_btn(i18n.t("qr_copy_url"), "#38BDF8", "#0F172A")
        copy_btn.clicked.connect(
            lambda: (QGuiApplication.clipboard().setText(url_edit.text()), copy_btn.setText(i18n.t("qr_copied")))
        )
        btn_row.addWidget(copy_btn)

        is_on = bool(self._companion_server and self._companion_server.is_running)
        srv_btn = self._create_pill_btn(
            i18n.t("qr_server_on") if is_on else i18n.t("qr_server_off"),
            "#1E293B",
            "#E2E8F0",
        )

        def _toggle_srv() -> None:
            if self._companion_server is None:
                return
            self.settings.enable_mobile_server = not self._companion_server.is_running
            self.settings.save()
            self.mobile_server_toggle_requested.emit()
            running_now = self._companion_server.is_running
            srv_btn.setText(i18n.t("qr_server_on") if running_now else i18n.t("qr_server_off"))
            if running_now:
                nxt = self._companion_server.get_lan_url()
                url_edit.setText(nxt)
                qr_widget.set_text(nxt)
            self.settings_changed.emit()

        srv_btn.clicked.connect(_toggle_srv)
        btn_row.addWidget(srv_btn)

        close_btn = self._create_pill_btn(i18n.t("qr_close"), "#334155", "#F8FAFC")
        close_btn.clicked.connect(dlg.close)
        btn_row.addWidget(close_btn)
        col.addLayout(btn_row)

        self._qr_dialog = dlg
        dlg.show()

    def _toggle_provider(self, attr: str, value: bool) -> None:
        setattr(self.settings, attr, value)
        self.settings.save()
        self.settings_changed.emit()
        self.refresh_requested.emit()

    def _set_interval(self, seconds: int) -> None:
        self.settings.refresh_interval_seconds = seconds
        self.settings.save()
        self.settings_changed.emit()

    def _set_opacity(self, opacity: float) -> None:
        self.settings.opacity = opacity
        self.settings.save()
        self.apply_settings_to_visuals()
        self.settings_changed.emit()
