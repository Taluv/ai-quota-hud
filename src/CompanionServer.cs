using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace AIQuotaHUD
{
    public class CompanionServer
    {
        private readonly object _sync = new object();
        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _running;
        private int _boundPort;
        private MultiQuotaSnapshot _latestSnapshot;
        private HistoryStore _history;

        public bool IsRunning
        {
            get { return _running; }
        }

        public int Port
        {
            get { return _boundPort; }
        }

        public string GetLanUrl()
        {
            int p = _boundPort > 0 ? _boundPort : 7890;
            return string.Format("http://{0}:{1}/", GetLocalLanIp(), p);
        }

        public void UpdateData(MultiQuotaSnapshot snapshot, HistoryStore history)
        {
            lock (_sync)
            {
                _latestSnapshot = snapshot;
                _history = history;
            }
        }

        public bool Start(int preferredPort)
        {
            if (_running) return true;
            if (preferredPort < 1024 || preferredPort > 65535) preferredPort = 7890;

            for (int offset = 0; offset < 10; offset++)
            {
                int candidate = preferredPort + offset;
                if (candidate > 65535) break;
                try
                {
                    TcpListener listener = new TcpListener(IPAddress.Any, candidate);
                    listener.Start();
                    _listener = listener;
                    _boundPort = candidate;
                    _running = true;

                    _acceptThread = new Thread(AcceptLoop);
                    _acceptThread.IsBackground = true;
                    _acceptThread.Start();
                    return true;
                }
                catch
                {
                    // Try next port
                }
            }
            return false;
        }

        public void Stop()
        {
            _running = false;
            try
            {
                if (_listener != null)
                {
                    _listener.Stop();
                    _listener = null;
                }
            }
            catch
            {
            }
            _boundPort = 0;
        }

        private void AcceptLoop()
        {
            while (_running && _listener != null)
            {
                try
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(delegate(object state)
                    {
                        HandleClient((TcpClient)state);
                    }, client);
                }
                catch
                {
                    if (!_running) break;
                }
            }
        }

        private void HandleClient(TcpClient client)
        {
            try
            {
                client.ReceiveTimeout = 3000;
                client.SendTimeout = 3000;
                using (NetworkStream stream = client.GetStream())
                {
                    string reqLine = ReadRequestLine(stream);
                    if (string.IsNullOrEmpty(reqLine)) return;

                    string[] parts = reqLine.Split(' ');
                    string path = parts.Length >= 2 ? parts[1] : "/";
                    int qIdx = path.IndexOf('?');
                    if (qIdx >= 0) path = path.Substring(0, qIdx);

                    if (string.Equals(path, "/api/quota", StringComparison.OrdinalIgnoreCase))
                    {
                        string json = BuildQuotaJson();
                        WriteHttpResponse(stream, "200 OK", "application/json; charset=utf-8", json);
                    }
                    else if (string.Equals(path, "/manifest.json", StringComparison.OrdinalIgnoreCase))
                    {
                        WriteHttpResponse(stream, "200 OK", "application/manifest+json; charset=utf-8", BuildManifestJson());
                    }
                    else if (string.Equals(path, "/", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(path, "/index.html", StringComparison.OrdinalIgnoreCase))
                    {
                        WriteHttpResponse(stream, "200 OK", "text/html; charset=utf-8", BuildMobileHtml());
                    }
                    else
                    {
                        WriteHttpResponse(stream, "404 Not Found", "text/plain; charset=utf-8", "Not Found");
                    }
                }
            }
            catch
            {
                // Ignore transient socket disconnect
            }
            finally
            {
                try { client.Close(); } catch { }
            }
        }

        private static string ReadRequestLine(NetworkStream stream)
        {
            byte[] buf = new byte[4096];
            int total = 0;
            while (total < buf.Length)
            {
                int read = stream.Read(buf, total, buf.Length - total);
                if (read <= 0) break;
                total += read;
                string txt = Encoding.ASCII.GetString(buf, 0, total);
                int headerEnd = txt.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (headerEnd >= 0)
                {
                    int lineEnd = txt.IndexOf("\r\n", StringComparison.Ordinal);
                    return lineEnd >= 0 ? txt.Substring(0, lineEnd) : txt;
                }
            }
            if (total == 0) return string.Empty;
            string all = Encoding.ASCII.GetString(buf, 0, total);
            int eol = all.IndexOf("\r\n", StringComparison.Ordinal);
            return eol >= 0 ? all.Substring(0, eol) : all;
        }

        private static void WriteHttpResponse(NetworkStream stream, string status, string contentType, string body)
        {
            byte[] payload = Encoding.UTF8.GetBytes(body ?? string.Empty);
            string headers = string.Format(
                "HTTP/1.1 {0}\r\nContent-Type: {1}\r\nContent-Length: {2}\r\nCache-Control: no-store, max-age=0\r\nAccess-Control-Allow-Origin: *\r\nConnection: close\r\n\r\n",
                status,
                contentType,
                payload.Length);
            byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
            stream.Write(headerBytes, 0, headerBytes.Length);
            if (payload.Length > 0)
            {
                stream.Write(payload, 0, payload.Length);
            }
            stream.Flush();
        }

        public string BuildQuotaJson()
        {
            MultiQuotaSnapshot snap;
            HistoryStore history;
            lock (_sync)
            {
                snap = _latestSnapshot;
                history = _history;
            }

            DateTime nowUtc = DateTime.UtcNow;
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["app_version"] = AppSettings.AppVersion;
            root["is_demo"] = snap != null && snap.IsDemo;
            root["updated_local"] = snap != null ? snap.FetchedAtUtc.ToLocalTime().ToString("HH:mm:ss") : "--:--";

            double? worst = snap != null ? snap.GetWorstFraction() : null;
            root["worst_percent"] = worst.HasValue ? (object)(int)Math.Round(worst.Value * 100.0) : null;

            List<Dictionary<string, object>> providersList = new List<Dictionary<string, object>>();
            if (snap != null && snap.Providers != null)
            {
                for (int i = 0; i < snap.Providers.Count; i++)
                {
                    ProviderSnapshot p = snap.Providers[i];
                    Dictionary<string, object> pObj = new Dictionary<string, object>();
                    pObj["id"] = p.Provider.ToString().ToLowerInvariant();
                    pObj["name"] = p.DisplayName;
                    pObj["short_code"] = p.ShortCode;
                    pObj["accent"] = p.AccentHex;
                    pObj["plan"] = p.Plan;
                    pObj["source"] = p.Source;
                    pObj["status"] = p.Status.ToString().ToLowerInvariant();
                    pObj["message"] = p.GetLocalizedMessage();

                    List<Dictionary<string, object>> bucketsList = new List<Dictionary<string, object>>();
                    if (p.Buckets != null)
                    {
                        for (int j = 0; j < p.Buckets.Count; j++)
                        {
                            QuotaBucket b = p.Buckets[j];
                            if (b.Disabled) continue;
                            string key = HistoryStore.MakeBucketKey(p.Provider, b.Id);

                            string countdown = b.GetResetCountdownText(nowUtc);
                            string resetDue = I18n.T("reset_due");
                            string resetText = countdown == "—"
                                ? I18n.T("cycle_unknown")
                                : (countdown == resetDue ? countdown : I18n.Tf("reset_in", countdown));

                            string etaText = string.Empty;
                            List<int> spark = null;
                            if (snap.IsDemo)
                            {
                                spark = HistoryStore.GetDemoSparkline(key);
                            }
                            else if (history != null)
                            {
                                TimeSpan? eta = history.EstimateTimeToEmpty(key, nowUtc);
                                if (eta.HasValue)
                                {
                                    etaText = I18n.Tf("eta_left", I18n.FormatCountdown(eta.Value));
                                }
                                spark = history.GetSparklinePoints(key, 18);
                            }

                            Dictionary<string, object> bObj = new Dictionary<string, object>();
                            bObj["id"] = b.Id;
                            bObj["label"] = I18n.LocalizeBucketLabel(b);
                            bObj["percent"] = b.Percent;
                            bObj["reset_text"] = resetText;
                            bObj["eta_text"] = etaText;
                            bObj["extra_note"] = b.ExtraNote;
                            bObj["sparkline"] = spark ?? new List<int>();
                            bucketsList.Add(bObj);
                        }
                    }
                    pObj["buckets"] = bucketsList;
                    providersList.Add(pObj);
                }
            }
            root["providers"] = providersList;

            Dictionary<string, object> weeklyObj = new Dictionary<string, object>();
            if (history != null)
            {
                WeeklySummary summary = history.GetWeeklySummary(nowUtc);
                weeklyObj["peak_hour"] = summary.PeakLocalHour;
                weeklyObj["consumed"] = summary.ConsumedByProvider;
            }
            else
            {
                weeklyObj["peak_hour"] = -1;
                weeklyObj["consumed"] = new Dictionary<string, int>();
            }
            root["weekly"] = weeklyObj;

            JavaScriptSerializer serializer = new JavaScriptSerializer();
            return serializer.Serialize(root);
        }

        public static string GetLocalLanIp()
        {
            try
            {
                using (Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, 0))
                {
                    socket.Connect("8.8.8.8", 65530);
                    IPEndPoint ep = socket.LocalEndPoint as IPEndPoint;
                    if (ep != null && !IPAddress.IsLoopback(ep.Address))
                    {
                        return ep.Address.ToString();
                    }
                }
            }
            catch
            {
            }

            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface nic = nics[i];
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    IPInterfaceProperties props = nic.GetIPProperties();
                    for (int j = 0; j < props.UnicastAddresses.Count; j++)
                    {
                        UnicastIPAddressInformation ua = props.UnicastAddresses[j];
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        {
                            string s = ua.Address.ToString();
                            if (!s.StartsWith("169.254.", StringComparison.Ordinal))
                            {
                                return s;
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            return "127.0.0.1";
        }

        private static string BuildManifestJson()
        {
            return "{\"name\":\"AI Quota HUD\",\"short_name\":\"AI Quota\",\"start_url\":\"/\",\"display\":\"standalone\",\"background_color\":\"#070B12\",\"theme_color\":\"#070B12\"}";
        }

        private static string BuildMobileHtml()
        {
            return @"<!DOCTYPE html>
<html lang=""en"">
<head>
  <meta charset=""UTF-8"" />
  <meta name=""viewport"" content=""width=device-width, initial-scale=1, viewport-fit=cover"" />
  <meta name=""apple-mobile-web-app-capable"" content=""yes"" />
  <meta name=""apple-mobile-web-app-status-bar-style"" content=""black-translucent"" />
  <meta name=""theme-color"" content=""#070B12"" />
  <link rel=""manifest"" href=""/manifest.json"" />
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
  <div class=""wrap"">
    <div class=""top"">
      <div class=""brand""><span class=""dot"" id=""top-dot""></span><span>AI Quota HUD</span></div>
      <div class=""meta"">
        <span id=""updated"">--:--</span>
        <button class=""wake-btn"" id=""wake-btn"" type=""button"">Keep Awake</button>
      </div>
    </div>
    <div id=""cards""></div>
    <div id=""weekly-card""></div>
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
      return '<svg width=""48"" height=""14"" viewBox=""0 0 48 14""><polyline fill=""none"" stroke=""'+color+'"" stroke-width=""1.7"" stroke-linecap=""round"" stroke-linejoin=""round"" points=""'+coords.join(' ')+'"" /></svg>';
    }
    function render(data){
      document.getElementById('updated').textContent = (data.is_demo ? 'DEMO · ' : '') + data.updated_local;
      var dot = document.getElementById('top-dot');
      dot.style.background = data.worst_percent == null ? '#38BDF8' : col(data.worst_percent);
      var html = '';
      (data.providers || []).forEach(function(p){
        html += '<div class=""card""><div class=""p-head""><div class=""p-name""><span style=""color:'+p.accent+'"">●</span><span>'+p.name+'</span></div><span class=""p-src"">'+(p.plan || p.source || p.status)+'</span></div>';
        if(p.status === 'ok' && p.buckets && p.buckets.length){
          p.buckets.forEach(function(b){
            var c = col(b.percent);
            html += '<div class=""bucket""><div class=""b-row""><span class=""b-lbl"">'+b.label+'</span><div class=""b-right"">'+sparkSvg(b.sparkline, c)+'<span class=""b-pct"" style=""color:'+c+'"">'+b.percent+'%</span></div></div>';
            html += '<div class=""bar""><div class=""fill"" style=""width:'+b.percent+'%;background:'+c+'""></div></div>';
            html += '<div class=""sub""><span>'+b.reset_text+(b.extra_note ? ' · '+b.extra_note : '')+'</span>'+(b.eta_text ? '<span class=""eta"">'+b.eta_text+'</span>' : '')+'</div></div>';
          });
        } else {
          html += '<div style=""color:#94A3B8;font-size:13px;"">'+(p.message || p.status)+'</div>';
        }
        html += '</div>';
      });
      document.getElementById('cards').innerHTML = html;
      var w = data.weekly || {};
      var keys = Object.keys(w.consumed || {});
      var wh = '';
      if(keys.length || (w.peak_hour != null && w.peak_hour >= 0)){
        wh += '<div class=""card""><div class=""p-name"" style=""font-size:14px;"">7-Day Local Stats</div><div class=""weekly"">';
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
</html>";
        }
    }
}
