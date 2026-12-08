from __future__ import annotations

import json
import socket
import threading
from datetime import datetime, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from typing import Any, Dict, List, Optional

from . import i18n
from .analytics import HistoryStore, make_bucket_key
from .models import APP_VERSION, MultiQuotaSnapshot, ProviderStatus

_MOBILE_HTML = """<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="UTF-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover" />
  <meta name="apple-mobile-web-app-capable" content="yes" />
  <meta name="apple-mobile-web-app-status-bar-style" content="black-translucent" />
  <meta name="theme-color" content="#070B12" />
  <link rel="manifest" href="/manifest.json" />
  <title>AI Quota HUD · Companion</title>
  <style>
    :root { --bg:#070B12; --card:#111622; --bd:rgba(255,255,255,0.14); --text:#F8FAFC; --muted:#94A3B8; --g:#34D399; --a:#FBBF24; --r:#F87171; }
    * { box-sizing:border-box; margin:0; padding:0; }
    body { background:radial-gradient(circle at 50% 0%, #111B2E 0%, var(--bg) 65%); color:var(--text); font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,sans-serif; min-height:100vh; padding:18px 16px 32px; }
    .wrap { max-width:560px; margin:0 auto; }
    .top { display:flex; align-items:center; justify-content:space-between; margin-bottom:16px; }
    .brand { display:flex; align-items:center; gap:10px; font-size:20px; font-weight:800; }
    .dot { width:11px; height:11px; border-radius:50%; background:#38BDF8; box-shadow:0 0 12px currentColor; }
    .meta { display:flex; align-items:center; gap:8px; font-size:12px; color:var(--muted); font-variant-numeric:tabular-nums; }
    .wake-btn { padding:6px 11px; border-radius:999px; border:1px solid var(--bd); background:rgba(255,255,255,0.06); color:var(--text); font-size:12px; font-weight:600; cursor:pointer; }
    .wake-btn.on { border-color:var(--g); color:var(--g); background:rgba(52,211,153,0.14); }
    .card { background:rgba(17,22,34,0.92); border:1px solid var(--bd); border-radius:16px; padding:15px 16px; margin-bottom:12px; box-shadow:0 12px 32px rgba(0,0,0,0.45); }
    .p-head { display:flex; justify-content:space-between; align-items:center; margin-bottom:10px; }
    .p-name { display:flex; align-items:center; gap:8px; font-weight:700; font-size:16px; }
    .p-src { font-size:12px; color:var(--muted); }
    .bucket { margin-top:10px; }
    .b-row { display:flex; justify-content:space-between; align-items:center; gap:8px; margin-bottom:5px; }
    .b-lbl { font-size:13.5px; color:#CBD5E1; }
    .b-right { display:flex; align-items:center; gap:8px; font-variant-numeric:tabular-nums; }
    .b-pct { font-size:15px; font-weight:800; }
    .bar { height:7px; border-radius:999px; background:rgba(255,255,255,0.10); overflow:hidden; }
    .fill { height:100%; border-radius:999px; transition:width 0.35s ease; }
    .sub { margin-top:4px; font-size:11.5px; color:var(--muted); display:flex; justify-content:space-between; gap:8px; flex-wrap:wrap; }
    .eta { color:#FBBF24; font-weight:600; }
    .weekly { font-size:13px; color:#CBD5E1; display:flex; flex-wrap:wrap; gap:8px 16px; margin-top:6px; }
  </style>
</head>
<body>
  <div class="wrap">
    <div class="top">
      <div class="brand"><span class="dot" id="top-dot"></span><span>AI Quota HUD</span></div>
      <div class="meta">
        <span id="updated">--:--</span>
        <button class="wake-btn" id="wake-btn" type="button">Keep Awake</button>
      </div>
    </div>
    <div id="cards"></div>
    <div id="weekly-card"></div>
  </div>
  <script>
    function col(p){ return p>=50 ? '#34D399' : p>=20 ? '#FBBF24' : '#F87171'; }
    function sparkSvg(pts, color){
      if(!pts || pts.length < 2) return '';
      var w=48, h=14, coords=[];
      for(var i=0;i<pts.length;i++){
        var x = (i/(pts.length-1))*w;
        var y = h - 1 - ((Math.max(0,Math.min(100,pts[i]))/100)*(h-2));
        coords.push(x.toFixed(1)+','+y.toFixed(1));
      }
      return '<svg width="48" height="14" viewBox="0 0 48 14"><polyline fill="none" stroke="'+color+'" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" points="'+coords.join(' ')+'" /></svg>';
    }
    function render(data){
      document.getElementById('updated').textContent = (data.is_demo ? 'DEMO · ' : '') + data.updated_local;
      var dot = document.getElementById('top-dot');
      dot.style.background = data.worst_percent == null ? '#38BDF8' : col(data.worst_percent);
      var html = '';
      (data.providers || []).forEach(function(p){
        html += '<div class="card"><div class="p-head"><div class="p-name"><span style="color:'+p.accent+'">●</span><span>'+p.name+'</span></div><span class="p-src">'+(p.plan || p.source || p.status)+'</span></div>';
        if(p.status === 'ok' && p.buckets && p.buckets.length){
          p.buckets.forEach(function(b){
            var c = col(b.percent);
            html += '<div class="bucket"><div class="b-row"><span class="b-lbl">'+b.label+'</span><div class="b-right">'+sparkSvg(b.sparkline, c)+'<span class="b-pct" style="color:'+c+'">'+b.percent+'%</span></div></div>';
            html += '<div class="bar"><div class="fill" style="width:'+b.percent+'%;background:'+c+'"></div></div>';
            html += '<div class="sub"><span>'+b.reset_text+(b.extra_note ? ' · '+b.extra_note : '')+'</span>'+(b.eta_text ? '<span class="eta">'+b.eta_text+'</span>' : '')+'</div></div>';
          });
        } else {
          html += '<div style="color:#94A3B8;font-size:13px;">'+(p.message || p.status)+'</div>';
        }
        html += '</div>';
      });
      document.getElementById('cards').innerHTML = html;
      var w = data.weekly || {};
      var keys = Object.keys(w.consumed || {});
      var wh = '';
      if(keys.length || (w.peak_hour != null && w.peak_hour >= 0)){
        wh += '<div class="card"><div class="p-name" style="font-size:14px;">7-Day Local Stats</div><div class="weekly">';
        if(w.peak_hour != null && w.peak_hour >= 0) wh += '<span>Peak hour: <b>'+w.peak_hour+':00</b></span>';
        keys.forEach(function(k){ wh += '<span>'+k+': <b>'+w.consumed[k]+'%</b></span>'; });
        wh += '</div></div>';
      }
      document.getElementById('weekly-card').innerHTML = wh;
    }
    async function poll(){
      try{
        var r = await fetch('/api/quota', {cache:'no-store'});
        if(r.ok) render(await r.json());
      }catch(e){}
    }
    poll();
    setInterval(poll, 3000);
    var lock = null;
    document.getElementById('wake-btn').addEventListener('click', async function(){
      var btn = this;
      try{
        if(!lock && 'wakeLock' in navigator){
          lock = await navigator.wakeLock.request('screen');
          btn.classList.add('on');
          btn.textContent = 'Awake ON';
          lock.addEventListener('release', function(){ lock=null; btn.classList.remove('on'); btn.textContent='Keep Awake'; });
        } else if(lock){
          await lock.release();
          lock = null;
        }
      }catch(e){}
    });
  </script>
</body>
</html>"""

_MANIFEST_JSON = json.dumps(
    {
        "name": "AI Quota HUD",
        "short_name": "AI Quota",
        "start_url": "/",
        "display": "standalone",
        "background_color": "#070B12",
        "theme_color": "#070B12",
    }
)


def get_local_lan_ip() -> str:
    try:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
            s.connect(("8.8.8.8", 65530))
            ip = s.getsockname()[0]
            if ip and not ip.startswith("127."):
                return ip
    except Exception:
        pass
    try:
        host_ip = socket.gethostbyname(socket.gethostname())
        if host_ip and not host_ip.startswith("127."):
            return host_ip
    except Exception:
        pass
    return "127.0.0.1"


class CompanionServer:
    def __init__(self) -> None:
        self._lock = threading.Lock()
        self._httpd: Optional[ThreadingHTTPServer] = None
        self._thread: Optional[threading.Thread] = None
        self._bound_port: int = 0
        self._running: bool = False
        self._snapshot: Optional[MultiQuotaSnapshot] = None
        self._history: Optional[HistoryStore] = None

    @property
    def is_running(self) -> bool:
        return self._running

    @property
    def port(self) -> int:
        return self._bound_port

    def get_lan_url(self) -> str:
        p = self._bound_port if self._bound_port > 0 else 7890
        return f"http://{get_local_lan_ip()}:{p}/"

    def update_data(self, snapshot: Optional[MultiQuotaSnapshot], history: Optional[HistoryStore]) -> None:
        with self._lock:
            self._snapshot = snapshot
            self._history = history

    def start(self, preferred_port: int = 7890) -> bool:
        if self._running:
            return True
        port_base = max(1024, min(65535, int(preferred_port)))
        owner = self

        class _Handler(BaseHTTPRequestHandler):
            def do_GET(self) -> None:  # noqa: N802
                path = self.path.split("?", 1)[0]
                if path == "/api/quota":
                    self._send(200, "application/json; charset=utf-8", owner.build_quota_json())
                elif path == "/manifest.json":
                    self._send(200, "application/manifest+json; charset=utf-8", _MANIFEST_JSON)
                elif path in ("/", "/index.html"):
                    self._send(200, "text/html; charset=utf-8", _MOBILE_HTML)
                else:
                    self._send(404, "text/plain; charset=utf-8", "Not Found")

            def _send(self, code: int, ctype: str, body: str) -> None:
                raw = body.encode("utf-8")
                self.send_response(code)
                self.send_header("Content-Type", ctype)
                self.send_header("Content-Length", str(len(raw)))
                self.send_header("Cache-Control", "no-store, max-age=0")
                self.send_header("Access-Control-Allow-Origin", "*")
                self.end_headers()
                self.wfile.write(raw)

            def log_message(self, format: str, *args: Any) -> None:  # noqa: A002
                return

        for offset in range(10):
            candidate = port_base + offset
            if candidate > 65535:
                break
            try:
                httpd = ThreadingHTTPServer(("0.0.0.0", candidate), _Handler)
                httpd.daemon_threads = True
                self._httpd = httpd
                self._bound_port = httpd.server_address[1]
                self._running = True
                self._thread = threading.Thread(target=httpd.serve_forever, daemon=True)
                self._thread.start()
                return True
            except OSError:
                continue
        return False

    def stop(self) -> None:
        self._running = False
        if self._httpd is not None:
            try:
                self._httpd.shutdown()
                self._httpd.server_close()
            except Exception:
                pass
            self._httpd = None
        self._bound_port = 0

    def build_quota_json(self) -> str:
        with self._lock:
            snap = self._snapshot
            history = self._history

        now_utc = datetime.now(timezone.utc)
        worst = snap.get_worst_fraction() if snap is not None else None

        providers_out: List[Dict[str, Any]] = []
        if snap is not None:
            for p in snap.providers:
                buckets_out: List[Dict[str, Any]] = []
                for b in p.buckets:
                    if b.disabled:
                        continue
                    key = make_bucket_key(p.provider, b.id)
                    countdown = b.get_reset_countdown_text(now_utc)
                    reset_due = i18n.t("reset_due")
                    reset_text = (
                        i18n.t("cycle_unknown")
                        if countdown == "—"
                        else (countdown if countdown == reset_due else i18n.t("reset_in", countdown=countdown))
                    )
                    eta_text = ""
                    spark: List[int] = []
                    if snap.is_demo:
                        spark = HistoryStore.get_demo_sparkline(key)
                    elif history is not None:
                        eta = history.estimate_time_to_empty(key, now_utc)
                        if eta is not None:
                            eta_text = i18n.t("eta_left", eta=i18n.format_countdown(int(eta.total_seconds())))
                        spark = history.get_sparkline_points(key, 18)

                    buckets_out.append(
                        {
                            "id": b.id,
                            "label": i18n.localize_bucket_label(b.id, b.display_name, b.window),
                            "percent": b.percent,
                            "reset_text": reset_text,
                            "eta_text": eta_text,
                            "extra_note": b.extra_note,
                            "sparkline": spark,
                        }
                    )

                providers_out.append(
                    {
                        "id": p.provider.value,
                        "name": p.display_name,
                        "short_code": p.short_code,
                        "accent": p.accent_hex,
                        "plan": p.plan,
                        "source": p.source,
                        "status": p.status.value,
                        "message": p.get_localized_message(),
                        "buckets": buckets_out,
                    }
                )

        weekly_obj: Dict[str, Any] = {"peak_hour": -1, "consumed": {}}
        if history is not None:
            summary = history.get_weekly_summary(now_utc)
            weekly_obj = {"peak_hour": summary.peak_local_hour, "consumed": summary.consumed_by_provider}

        payload = {
            "app_version": APP_VERSION,
            "is_demo": bool(snap and snap.is_demo),
            "updated_local": snap.fetched_at_utc.astimezone().strftime("%H:%M:%S") if snap else "--:--",
            "worst_percent": int(round(worst * 100.0)) if worst is not None else None,
            "providers": providers_out,
            "weekly": weekly_obj,
        }
        return json.dumps(payload)
