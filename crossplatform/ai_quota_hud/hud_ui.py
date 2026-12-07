from __future__ import annotations

import subprocess
import sys
from datetime import datetime, timezone
from typing import Dict, List, Optional, Tuple

from PySide6.QtCore import QPoint, Qt, Signal
from PySide6.QtGui import QAction, QColor, QGuiApplication, QMouseEvent
from PySide6.QtWidgets import (
    QFrame,
    QHBoxLayout,
    QLabel,
    QMenu,
    QProgressBar,
    QPushButton,
    QVBoxLayout,
    QWidget,
)

from .models import AppSettings, MultiQuotaSnapshot, ProviderId, ProviderSnapshot, ProviderStatus, QuotaBucket
from .providers import AntigravityProvider, ClaudeProvider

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
        return "Chưa cài"
    if status == ProviderStatus.NEEDS_SETUP:
        return "Cần kết nối"
    if status == ProviderStatus.WAITING_FOR_DATA:
        return "Đang chờ"
    if status == ProviderStatus.ERROR:
        return "Lỗi"
    return ""


def _format_bucket_subtext(bucket: QuotaBucket, utc_now: datetime) -> str:
    countdown = bucket.get_reset_countdown_text(utc_now)
    reset_part = (
        "Chu kỳ: —"
        if countdown == "—"
        else (countdown if countdown == "Đã đến hạn reset" else f"Reset sau {countdown}")
    )
    if bucket.extra_note:
        return f"{reset_part} · {bucket.extra_note}"
    return reset_part


class HudWindow(QWidget):
    refresh_requested = Signal()
    settings_changed = Signal()
    exit_requested = Signal()

    def __init__(self, settings: AppSettings) -> None:
        super().__init__()
        self.settings = settings
        self._snapshot: Optional[MultiQuotaSnapshot] = None
        self._is_loading = False
        self._drag_offset: Optional[QPoint] = None
        self._bucket_rows: List[Tuple[QuotaBucket, QLabel]] = []
        self._tab_buttons: Dict[str, QPushButton] = {}

        flags = Qt.WindowType.FramelessWindowHint | Qt.WindowType.WindowStaysOnTopHint | Qt.WindowType.Tool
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

        self._exit_demo_btn = self._create_pill_btn("Thoát Demo", "rgba(56, 189, 248, 42)", "#7DD3FC")
        self._exit_demo_btn.setVisible(False)
        self._exit_demo_btn.clicked.connect(self.exit_demo_mode)
        row.addWidget(self._exit_demo_btn)

        row.addStretch(1)

        for glyph, tip, slot in [
            ("⇄", "Đổi góc Trái / Phải", self.toggle_left_right),
            ("⇕", "Đổi góc Trên / Dưới", self.toggle_top_bottom),
            ("↻", "Làm mới ngay", self.refresh_requested.emit),
            ("▸", "Thu gọn thành thanh nhỏ", self.toggle_compact_mode),
            ("×", "Ẩn xuống khay hệ thống", self.hide),
        ]:
            btn = self._create_icon_btn(glyph, tip)
            btn.clicked.connect(slot)
            row.addWidget(btn)

        return header

    def _build_tabs(self) -> QWidget:
        bar = QWidget()
        row = QHBoxLayout(bar)
        row.setContentsMargins(0, 0, 0, 0)
        row.setSpacing(4)

        for key, label in [("All", "Tất cả"), ("Antigravity", "AGY"), ("Claude", "Claude"), ("Codex", "Codex")]:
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

        self._footer_left = QLabel("Đang tải...")
        self._footer_left.setStyleSheet("color: #94A3B8; font-size: 10px;")
        row.addWidget(self._footer_left)

        self._footer_demo_btn = self._create_pill_btn("Xem Demo", "rgba(255, 255, 255, 30)", "#CBD5E1")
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

        self._pill_exit_demo_btn = self._create_pill_btn("Demo ×", "rgba(56, 189, 248, 42)", "#7DD3FC")
        self._pill_exit_demo_btn.setVisible(False)
        self._pill_exit_demo_btn.clicked.connect(self.exit_demo_mode)
        row.addWidget(self._pill_exit_demo_btn)

        lr_btn = self._create_icon_btn("⇄", "Đổi góc Trái / Phải")
        lr_btn.clicked.connect(self.toggle_left_right)
        row.addWidget(lr_btn)

        exp_btn = self._create_icon_btn("▾", "Mở rộng chi tiết")
        exp_btn.clicked.connect(self.toggle_compact_mode)
        row.addWidget(exp_btn)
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
            self._footer_left.setText("Đang cập nhật...")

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
            self._footer_left.setText("Chế độ Demo")
            self._footer_right.setText("3 nguồn mẫu")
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
        self._footer_left.setText(f"Cập nhật {local_dt.strftime('%H:%M')}")
        ok_count = self._snapshot.count_ok_providers()
        self._footer_right.setText(f"{ok_count} nguồn hoạt động" if ok_count > 0 else "Chưa có dữ liệu")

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

        if self._snapshot is None or not self._snapshot.providers:
            lbl = QLabel("Đang kiểm tra các nguồn quota...")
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
            lbl = QLabel("Nguồn này đang bị tắt trong menu.")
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
            buckets = p.buckets[:2] if compact_spacing else p.buckets
            now_utc = datetime.now(timezone.utc)
            for b in buckets:
                col.addWidget(self._build_bucket_row(b, now_utc))
        else:
            msg = QLabel(p.message)
            msg.setWordWrap(True)
            msg.setStyleSheet("color: #CBD5E1; font-size: 10.5px; border: none; background: transparent;")
            col.addWidget(msg)

            btn_row = QHBoxLayout()
            btn_row.setContentsMargins(0, 2, 0, 0)
            btn_row.setSpacing(5)

            if p.provider == ProviderId.ANTIGRAVITY and p.status == ProviderStatus.NOT_INSTALLED:
                b = self._create_pill_btn("Cài agy", "#38BDF8", "#0F172A")
                b.clicked.connect(self._launch_agy_install)
                btn_row.addWidget(b)
            elif p.provider == ProviderId.ANTIGRAVITY and p.status == ProviderStatus.NEEDS_SETUP:
                b = self._create_pill_btn("Đăng nhập agy", "#38BDF8", "#0F172A")
                b.clicked.connect(self._launch_agy_login)
                btn_row.addWidget(b)
            elif p.provider == ProviderId.CLAUDE and p.status == ProviderStatus.NEEDS_SETUP:
                b = self._create_pill_btn("Kết nối Claude", "#F59E0B", "#0F172A")
                b.clicked.connect(self._connect_claude_bridge)
                btn_row.addWidget(b)

            retry = self._create_pill_btn("Thử lại", "rgba(255, 255, 255, 34)", "#E2E8F0")
            retry.clicked.connect(self.refresh_requested.emit)
            btn_row.addWidget(retry)
            btn_row.addStretch(1)
            col.addLayout(btn_row)

        return card

    def _build_bucket_row(self, bucket: QuotaBucket, now_utc: datetime) -> QWidget:
        holder = QWidget()
        holder.setStyleSheet("border: none; background: transparent;")
        col = QVBoxLayout(holder)
        col.setContentsMargins(0, 1, 0, 0)
        col.setSpacing(2)

        top = QHBoxLayout()
        top.setContentsMargins(0, 0, 0, 0)
        lbl = QLabel(bucket.display_name)
        lbl.setStyleSheet("color: #CBD5E1; font-size: 11px;")
        top.addWidget(lbl)
        top.addStretch(1)

        color = _health_hex(bucket.remaining_fraction)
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

        reset_lbl = QLabel(_format_bucket_subtext(bucket, now_utc))
        reset_lbl.setStyleSheet("color: #94A3B8; font-size: 9.5px;")
        col.addWidget(reset_lbl)

        self._bucket_rows.append((bucket, reset_lbl))
        return holder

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
            primary = p.get_primary_bucket()
            if primary is None:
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

            pct = QLabel(f"{primary.percent}%")
            pct.setStyleSheet(f"color: {_health_hex(primary.remaining_fraction)}; font-size: 11.5px; font-weight: 700;")
            self._pill_summary_layout.addWidget(pct)
            shown += 1

        if shown == 0:
            lbl = QLabel("● AI Quota · Setup")
            lbl.setStyleSheet("color: #FBBF24; font-size: 11.5px; font-weight: 600;")
            self._pill_summary_layout.addWidget(lbl)

    def tick_countdowns(self) -> None:
        if self._is_loading or not self._bucket_rows:
            return
        now_utc = datetime.now(timezone.utc)
        for bucket, lbl in self._bucket_rows:
            lbl.setText(_format_bucket_subtext(bucket, now_utc))

    def apply_settings_to_visuals(self) -> None:
        self.setWindowOpacity(self.settings.opacity)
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

        act_refresh = QAction("Làm mới ngay", menu)
        act_refresh.triggered.connect(self.refresh_requested.emit)
        menu.addAction(act_refresh)

        act_compact = QAction("Chế độ thu gọn (Pill)", menu, checkable=True, checked=self.settings.compact_mode)
        act_compact.triggered.connect(self.toggle_compact_mode)
        menu.addAction(act_compact)

        tab_menu = menu.addMenu("Tab hiển thị")
        for key, title in [("All", "Tất cả"), ("Antigravity", "Antigravity"), ("Claude", "Claude"), ("Codex", "Codex")]:
            a = QAction(title, tab_menu, checkable=True, checked=(self.settings.active_tab.lower() == key.lower()))
            a.triggered.connect(lambda _c=False, k=key: self.select_tab(k))
            tab_menu.addAction(a)

        prov_menu = menu.addMenu("Nguồn dữ liệu")
        for attr, title in [("enable_antigravity", "Antigravity (agy)"), ("enable_claude", "Claude Code"), ("enable_codex", "Codex CLI")]:
            cur = getattr(self.settings, attr)
            a = QAction(title, prov_menu, checkable=True, checked=cur)
            a.triggered.connect(lambda _c=False, name=attr, val=not cur: self._toggle_provider(name, val))
            prov_menu.addAction(a)

        corner_menu = menu.addMenu("Vị trí góc màn hình")
        for key, title in [("TopRight", "Trên - Phải"), ("TopLeft", "Trên - Trái"), ("BottomRight", "Dưới - Phải"), ("BottomLeft", "Dưới - Trái")]:
            a = QAction(title, corner_menu, checkable=True, checked=(self.settings.corner.lower() == key.lower()))
            a.triggered.connect(lambda _c=False, k=key: self.snap_to_corner(k, persist=True))
            corner_menu.addAction(a)

        int_menu = menu.addMenu("Chu kỳ cập nhật")
        for sec, title in [(30, "30 giây"), (60, "1 phút"), (120, "2 phút"), (300, "5 phút")]:
            a = QAction(title, int_menu, checkable=True, checked=(self.settings.refresh_interval_seconds == sec))
            a.triggered.connect(lambda _c=False, s=sec: self._set_interval(s))
            int_menu.addAction(a)

        op_menu = menu.addMenu("Độ trong suốt")
        for op, title in [(1.0, "100%"), (0.92, "92%"), (0.80, "80%"), (0.65, "65%")]:
            a = QAction(title, op_menu, checkable=True, checked=(abs(self.settings.opacity - op) < 0.03))
            a.triggered.connect(lambda _c=False, val=op: self._set_opacity(val))
            op_menu.addAction(a)

        act_demo = QAction("Chế độ Demo (dữ liệu mẫu)", menu, checkable=True, checked=self.settings.demo_mode)
        act_demo.triggered.connect(lambda: self.exit_demo_mode() if self.settings.demo_mode else self.enable_demo_mode())
        menu.addAction(act_demo)

        menu.addSeparator()
        act_hide = QAction("Ẩn xuống khay hệ thống", menu)
        act_hide.triggered.connect(self.hide)
        menu.addAction(act_hide)

        act_exit = QAction("Thoát", menu)
        act_exit.triggered.connect(self.exit_requested.emit)
        menu.addAction(act_exit)

        menu.exec(global_pos)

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
