using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MiniGameHub.Services;

public static class RemoteControlService
{
    private static TcpListener? _listener;
    private static CancellationTokenSource? _cts;
    public static int Port { get; private set; } = 5123;
    public static bool IsRunning { get; private set; }
    public static string CurrentQuizJson { get; set; } = "{}";
    private static string _sessionToken = Guid.NewGuid().ToString("N")[..8];
    private static string? _authorizedIp;
    public static event Action<string>? OnCommandReceived;
    public static event Action? OnPhoneConnected;

    public static string GetLocalIpAddress()
    {
        try
        {
            var candidates = NetworkInterface.GetAllNetworkInterfaces()
                .Where(ni => ni.OperationalStatus == OperationalStatus.Up &&
                             ni.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                             !ni.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) &&
                             !ni.Description.Contains("VPN", StringComparison.OrdinalIgnoreCase) &&
                             !ni.Description.Contains("Radmin", StringComparison.OrdinalIgnoreCase) &&
                             !ni.Description.Contains("VMware", StringComparison.OrdinalIgnoreCase))
                .SelectMany(ni => ni.GetIPProperties().UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))
                .Select(a => a.Address.ToString())
                .ToList();

            var lanIp = candidates.FirstOrDefault(ip =>
                ip.StartsWith("192.168.") || ip.StartsWith("10.") || ip.StartsWith("172."));
            if (lanIp != null) return lanIp;
            if (candidates.Count > 0) return candidates[0];
        }
        catch { }
        return "127.0.0.1";
    }

    public static List<(string Label, string Ip)> GetAllLocalIpEndpoints()
    {
        var results = new List<(string Label, string Ip)>();
        try
        {
            var interfaces = NetworkInterface.GetAllNetworkInterfaces()
                .Where(ni => ni.OperationalStatus == OperationalStatus.Up &&
                             ni.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                             !ni.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) &&
                             !ni.Description.Contains("VPN", StringComparison.OrdinalIgnoreCase) &&
                             !ni.Description.Contains("Radmin", StringComparison.OrdinalIgnoreCase) &&
                             !ni.Description.Contains("VMware", StringComparison.OrdinalIgnoreCase) &&
                             !ni.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) &&
                             !ni.Description.Contains("WSL", StringComparison.OrdinalIgnoreCase));

            foreach (var ni in interfaces)
            {
                string label = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                    ? "Wi-Fi / Hotspot 4G"
                    : (ni.Description.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) || ni.Name.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)
                        ? "Bluetooth Tethering"
                        : ni.Name);

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                    {
                        string ip = ua.Address.ToString();
                        if (!results.Any(r => r.Ip == ip))
                            results.Add(($"{label} ({ip})", ip));
                    }
                }
            }
        }
        catch { }

        if (results.Count == 0)
            results.Add(("Localhost (127.0.0.1)", "127.0.0.1"));
        return results;
    }

    public static string GetRemoteUrl()
    {
        _sessionToken = Guid.NewGuid().ToString("N")[..8];
        _authorizedIp = null;
        return $"http://{GetLocalIpAddress()}:{Port}/?token={_sessionToken}";
    }

    public static string GetRemoteUrlForIp(string ip)
    {
        return $"http://{ip}:{Port}/?token={_sessionToken}";
    }

    public static void Start()
    {
        if (IsRunning) return;

        _cts = new CancellationTokenSource();
        for (int p = 5123; p <= 5133; p++)
        {
            try
            {
                var l = new TcpListener(IPAddress.Any, p);
                l.Start();
                _listener = l;
                Port = p;
                break;
            }
            catch (SocketException)
            {
                if (p == 5133)
                {
                    var l = new TcpListener(IPAddress.Any, 0);
                    l.Start();
                    _listener = l;
                    Port = ((IPEndPoint)l.LocalEndpoint).Port;
                }
            }
        }
        IsRunning = true;

        _ = Task.Run(() => ListenLoopAsync(_cts.Token));
    }

    public static void Stop()
    {
        IsRunning = false;
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
    }

    private static async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener != null)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (SocketException) { break; }
            catch { }
        }
    }

    private static async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                string? requestLine = await reader.ReadLineAsync();
                if (string.IsNullOrWhiteSpace(requestLine)) return;

                // Drain headers
                while (true)
                {
                    string? header = await reader.ReadLineAsync();
                    if (string.IsNullOrEmpty(header)) break;
                }

                string[] parts = requestLine.Split(' ');
                string url = parts.Length > 1 ? parts[1] : "/";
                string clientIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "";

                if (_authorizedIp != null && _authorizedIp != clientIp)
                {
                    await WriteResponseAsync(stream, "403 Forbidden", "text/plain; charset=utf-8", "Thiết bị khác đã kết nối điều khiển!");
                    return;
                }

                if (url.StartsWith("/?", StringComparison.OrdinalIgnoreCase) || url == "/")
                {
                    if (_authorizedIp == null)
                    {
                        if (!url.Contains($"token={_sessionToken}", StringComparison.OrdinalIgnoreCase))
                        {
                            await WriteResponseAsync(stream, "403 Forbidden", "text/plain; charset=utf-8", "Thiếu mã QR hợp lệ!");
                            return;
                        }
                        _authorizedIp = clientIp;
                    }
                    OnPhoneConnected?.Invoke();
                    await WriteResponseAsync(stream, "200 OK", "text/html; charset=utf-8", BuildMobileHtml());
                    return;
                }

                if (url.Equals("/api/state", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteResponseAsync(stream, "200 OK", "application/json; charset=utf-8", CurrentQuizJson);
                    return;
                }

                if (url.StartsWith("/api/action", StringComparison.OrdinalIgnoreCase))
                {
                    int idx = url.IndexOf("cmd=", StringComparison.OrdinalIgnoreCase);
                    if (idx >= 0)
                    {
                        string cmd = Uri.UnescapeDataString(url[(idx + 4)..].Split('&')[0]);
                        if (!string.IsNullOrWhiteSpace(cmd))
                            OnCommandReceived?.Invoke(cmd);
                    }
                    await WriteResponseAsync(stream, "200 OK", "application/json; charset=utf-8", "{\"ok\":true}");
                    return;
                }

                OnPhoneConnected?.Invoke();
                await WriteResponseAsync(stream, "200 OK", "text/html; charset=utf-8", BuildMobileHtml());
            }
            catch { }
        }
    }

    private static async Task WriteResponseAsync(NetworkStream stream, string status, string contentType, string body)
    {
        byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
        string headers =
            $"HTTP/1.1 {status}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n" +
            "Connection: close\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
        await stream.WriteAsync(headerBytes);
        await stream.WriteAsync(bodyBytes);
    }

    private static string BuildMobileHtml() => """
<!DOCTYPE html>
<html lang="vi">
<head>
<meta charset="utf-8"/>
<meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1,user-scalable=no"/>
<link rel="icon" type="image/svg+xml" href="data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 100 100'%3E%3Ccircle cx='50' cy='50' r='50' fill='%23ef4444'/%3E%3Cpath d='M50 0v22' stroke='%23111' stroke-width='4'/%3E%3Crect x='22' y='35' width='56' height='30' rx='15' fill='%23f8fafc'/%3E%3Cpath d='M33 45v10M28 50h10' stroke='%231e293b' stroke-width='4' stroke-linecap='round'/%3E%3Ccircle cx='66' cy='46' r='3' fill='%231e293b'/%3E%3Ccircle cx='72' cy='52' r='3' fill='%231e293b'/%3E%3Ccircle cx='60' cy='52' r='3' fill='%231e293b'/%3E%3Ccircle cx='66' cy='56' r='3' fill='%231e293b'/%3E%3C/svg%3E"/>
<title>Mini Game Hub - Điều khiển</title>
  <style>
    * { box-sizing: border-box; }
    body { font-family: system-ui, sans-serif; background: radial-gradient(circle at top, #2e1a6b, #140f33); color: #fff; margin: 0; padding: 16px; min-height: 100vh; }
    .topbar { display: flex; justify-content: space-between; align-items: center; gap: 8px; margin-bottom: 14px; flex-wrap: wrap; }
    .chip { background: rgba(255,255,255,0.12); border: 1px solid rgba(255,255,255,0.2); color: #fff; padding: 8px 12px; border-radius: 999px; font-size: 13px; font-weight: 600; cursor: pointer; }
    h2 { text-align: center; margin: 4px 0 4px; font-size: 20px; letter-spacing: 0.5px; }
    .sub { text-align: center; font-size: 12px; color: #cbd5e1; margin-bottom: 16px; }
    .grid { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; max-width: 460px; margin: 0 auto; }
    .card { border: 1px solid rgba(255,255,255,0.2); border-radius: 18px; padding: 18px 12px; text-align: center; color: #fff; cursor: pointer; transition: transform 0.1s; }
    .card:active { transform: scale(0.96); }
    .c-quiz { background: linear-gradient(135deg, #2563eb, #4f46e5); }
    .c-random { background: linear-gradient(135deg, #c2410c, #be185d); }
    .c-duck { background: linear-gradient(135deg, #0d9488, #0369a1); }
    .c-lottery { background: linear-gradient(135deg, #9333ea, #be185d); }
    .icon { font-size: 28px; margin-bottom: 6px; }
    .title { font-size: 15px; font-weight: 800; margin-bottom: 4px; }
    .desc { font-size: 11px; color: rgba(255,255,255,0.85); }
    #status { text-align: center; margin-top: 14px; font-size: 13px; color: #fde047; min-height: 20px; }
  </style>
</head>
<body>
  <div class="topbar">
    <button class="chip" onclick="send('home')">🏠 Trang chủ</button>
    <button class="chip" style="background:#eab308;color:#000" onclick="send('start')">▶ Bắt đầu</button>
    <div>
      <button class="chip" onclick="send('theme')">🎄 Chủ đề</button>
      <button class="chip" onclick="send('mute')">🔊 Âm thanh</button>
    </div>
  </div>
  <h2>CHỌN PHÒNG CHƠI</h2>
  <div class="sub">Chạm để mở trực tiếp trên màn hình máy tính</div>
  <div class="grid">
    <div class="card c-quiz" onclick="selectMode('quiz')">
      <div class="icon">🧠</div>
      <div class="title">TRẮC NGHIỆM</div>
      <div class="desc">1 lựa chọn • Đúng/Sai • Số</div>
    </div>
    <div class="card c-random" onclick="selectMode('random')">
      <div class="icon">🎡</div>
      <div class="title">QUAY RANDOM</div>
      <div class="desc">Bốc thăm nhanh</div>
    </div>
    <div class="card c-duck" onclick="selectMode('duck')">
      <div class="icon">🦆</div>
      <div class="title">ĐUA VỊT</div>
      <div class="desc">Đường đua sôi động</div>
    </div>
    <div class="card c-lottery" onclick="selectMode('lottery')">
      <div class="icon">🎟️</div>
      <div class="title">XỔ SỐ</div>
      <div class="desc">Vòng quay may mắn</div>
    </div>
  </div>
  <div id="quizTypePanel" style="display:none;max-width:460px;margin:14px auto;background:rgba(255,255,255,0.08);border:1px solid rgba(255,255,255,0.2);border-radius:16px;padding:12px;">
    <div style="font-size:13px;font-weight:700;margin-bottom:8px;color:#93c5fd;">📝 Chọn loại câu hỏi Trắc nghiệm (có thể chọn nhiều)</div>
    <div style="display:flex;flex-direction:column;gap:8px;font-size:14px;">
      <label style="display:flex;align-items:center;gap:8px;cursor:pointer;"><input type="checkbox" id="chkAbcd" checked onchange="syncQuizTypes()" style="width:18px;height:18px;"/> Trắc nghiệm 1 lựa chọn</label>
      <label style="display:flex;align-items:center;gap:8px;cursor:pointer;"><input type="checkbox" id="chkTf" onchange="syncQuizTypes()" style="width:18px;height:18px;"/> Đúng / Sai</label>
      <label style="display:flex;align-items:center;gap:8px;cursor:pointer;"><input type="checkbox" id="chkSa" onchange="syncQuizTypes()" style="width:18px;height:18px;"/> Trả lời ngắn</label>
    </div>
    <div style="margin-top:10px;border-top:1px solid rgba(255,255,255,0.15);padding-top:10px;">
      <div style="font-size:13px;font-weight:700;margin-bottom:6px;color:#fde047;">👥 Chế độ: Đơn hoặc Theo nhóm</div>
      <input id="teamInput" type="text" placeholder="Để trống = Chơi đơn | Hoặc nhập số (vd: 5) / tên nhóm (Đỏ, Xanh)" style="width:100%;border-radius:10px;padding:8px;border:none;font-size:13px;" oninput="send('quizteams:' + this.value)" />
    </div>
    <div style="display:flex;gap:8px;margin-top:8px;">
      <button class="chip" style="flex:1;background:#16a34a;" onclick="send('teamplus')">+1 Điểm</button>
      <button class="chip" style="flex:1;background:#dc2626;" onclick="send('teamminus')">-1 Điểm</button>
      <button class="chip" style="flex:1;background:#7c3aed;" onclick="send('nextteam')">⇄ Đổi nhóm</button>
    </div>
    <button class="chip" style="width:100%;margin-top:10px;background:#16a34a;" onclick="send('start')">▶ Bắt đầu Trắc nghiệm</button>
  </div>
  <div id="tfBox" style="display:none;max-width:460px;margin:14px auto;background:rgba(255,255,255,0.08);border:1px solid rgba(255,255,255,0.2);border-radius:16px;padding:14px;">
    <div style="font-size:14px;font-weight:700;margin-bottom:10px;color:#fde047;">Chọn Đúng / Sai cho 4 ý:</div>
    <div style="display:flex;flex-direction:column;gap:8px;">
      <div style="display:flex;align-items:center;gap:8px;"><b style="width:24px;">a.</b><button class="chip" style="flex:1;background:#16a34a;" onclick="send('tf:0:true')">Đúng</button><button class="chip" style="flex:1;background:#dc2626;" onclick="send('tf:0:false')">Sai</button></div>
      <div style="display:flex;align-items:center;gap:8px;"><b style="width:24px;">b.</b><button class="chip" style="flex:1;background:#16a34a;" onclick="send('tf:1:true')">Đúng</button><button class="chip" style="flex:1;background:#dc2626;" onclick="send('tf:1:false')">Sai</button></div>
      <div style="display:flex;align-items:center;gap:8px;"><b style="width:24px;">c.</b><button class="chip" style="flex:1;background:#16a34a;" onclick="send('tf:2:true')">Đúng</button><button class="chip" style="flex:1;background:#dc2626;" onclick="send('tf:2:false')">Sai</button></div>
      <div style="display:flex;align-items:center;gap:8px;"><b style="width:24px;">d.</b><button class="chip" style="flex:1;background:#16a34a;" onclick="send('tf:3:true')">Đúng</button><button class="chip" style="flex:1;background:#dc2626;" onclick="send('tf:3:false')">Sai</button></div>
    </div>
    <button class="chip" style="width:100%;margin-top:10px;background:#eab308;color:#000;font-weight:800;" onclick="send('tfsubmit')">✔ CHỐT ĐÁP ÁN</button>
  </div>
  <div id="saBox" style="display:none;max-width:460px;margin:14px auto;background:rgba(255,255,255,0.08);border:1px solid rgba(255,255,255,0.2);border-radius:16px;padding:14px;">
    <div style="font-size:14px;font-weight:700;margin-bottom:8px;color:#fde047;">Nhập đáp án số:</div>
    <input id="saInput" type="text" inputmode="decimal" placeholder="Nhập số..." style="width:100%;border-radius:10px;padding:10px;border:none;font-size:16px;text-align:center;" />
    <button class="chip" style="width:100%;margin-top:10px;background:#eab308;color:#000;font-weight:800;" onclick="send('sa:' + document.getElementById('saInput').value)">✔ CHỐT ĐÁP ÁN</button>
  </div>
  <div id="quizBox" style="display:none;max-width:460px;margin:14px auto;background:rgba(255,255,255,0.08);border:1px solid rgba(255,255,255,0.2);border-radius:16px;padding:14px;">
    <div id="qText" style="font-size:15px;font-weight:700;margin-bottom:10px;color:#fde047;"></div>
    <div style="display:grid;grid-template-columns:1fr;gap:8px;">
      <button class="chip" style="text-align:left;padding:12px;" id="opt0" onclick="send('answer:0')"></button>
      <button class="chip" style="text-align:left;padding:12px;" id="opt1" onclick="send('answer:1')"></button>
      <button class="chip" style="text-align:left;padding:12px;" id="opt2" onclick="send('answer:2')"></button>
      <button class="chip" style="text-align:left;padding:12px;" id="opt3" onclick="send('answer:3')"></button>
    </div>
  </div>
  <div id="listPanel" style="display:none;max-width:460px;margin:14px auto;background:rgba(255,255,255,0.08);border:1px solid rgba(255,255,255,0.2);border-radius:16px;padding:12px;">
    <div style="font-size:13px;font-weight:700;margin-bottom:6px;color:#93c5fd;">📝 Danh sách</div>
    <textarea id="listInput" rows="3" placeholder="Mỗi dòng 1 tên hoặc số..." style="width:100%;border-radius:10px;padding:8px;border:none;font-size:14px;"></textarea>
    <div style="display:flex;gap:8px;margin-top:8px;">
      <button class="chip" style="flex:1;background:#2563eb;" onclick="send('setlist:' + document.getElementById('listInput').value)">📥 Gửi danh sách</button>
      <button class="chip" style="flex:1;background:#16a34a;" onclick="send('start')">▶ Bắt đầu</button>
    </div>
    <div id="duckControls" style="display:none;margin-top:8px;">
      <div style="display:flex;gap:8px;align-items:center;">
        <input id="duckSec" type="number" value="30" min="5" max="600" style="width:76px;border-radius:10px;padding:8px;border:none;font-size:14px;text-align:center;" />
        <button class="chip" style="background:#0ea5e9;" onclick="send('ducktime:' + document.getElementById('duckSec').value)">⏱ Đặt time</button>
        <button class="chip" style="flex:1;background:#eab308;color:#000;font-weight:800;" onclick="send('play')">🏁 Bắt đầu đua</button>
      </div>
      <div style="display:flex;gap:8px;margin-top:8px;">
        <button class="chip" style="flex:1;background:#8b5cf6;" onclick="send('shuffle')">🔀 Xáo trộn</button>
        <button class="chip" style="flex:1;background:#f59e0b;color:#000;" onclick="send('pause')">⏸ Tạm dừng</button>
        <button class="chip" style="flex:1;background:#475569;" onclick="send('closepopup')">✖ Đóng KQ</button>
      </div>
    </div>
    <div id="randomControls" style="display:none;margin-top:8px;gap:8px;">
      <button class="chip" style="flex:1;background:#8b5cf6;" onclick="send('shuffle')">🔀 Xáo trộn</button>
      <button class="chip" style="flex:1;background:#eab308;color:#000;font-weight:800;" onclick="send('play')">🎯 Quay ngay</button>
      <button class="chip" style="flex:1;background:#dc2626;" onclick="send('removewinner')">🗑️ Loại trúng</button>
    </div>
    <div id="lotteryControls" style="display:none;margin-top:8px;gap:8px;">
      <button class="chip" style="flex:1;background:#eab308;color:#000;font-weight:800;" onclick="send('play')">🎟️ Bốc thăm</button>
    </div>
  </div>
  <div id="status"></div>
  <script>
    function syncQuizTypes() {
      const vals = [];
      if (document.getElementById('chkAbcd').checked) vals.push('abcd');
      if (document.getElementById('chkTf').checked) vals.push('tf');
      if (document.getElementById('chkSa').checked) vals.push('sa');
      send('quiztypes:' + vals.join(','));
    }
    function selectMode(m) {
      send(m);
      const lp = document.getElementById('listPanel');
      const qp = document.getElementById('quizTypePanel');
      document.getElementById('duckControls').style.display = 'none';
      document.getElementById('randomControls').style.display = 'none';
      document.getElementById('lotteryControls').style.display = 'none';
      if (m === 'quiz') { lp.style.display = 'none'; qp.style.display = 'block'; return; }
      qp.style.display = 'none';
      document.getElementById('quizBox').style.display = 'none';
      document.getElementById('tfBox').style.display = 'none';
      document.getElementById('saBox').style.display = 'none';
      lp.style.display = 'block';
      if (m === 'duck') document.getElementById('duckControls').style.display = 'block';
      if (m === 'random') document.getElementById('randomControls').style.display = 'flex';
      if (m === 'lottery') document.getElementById('lotteryControls').style.display = 'flex';
    }
    async function send(cmd) {
      try {
        await fetch('/api/action?cmd=' + encodeURIComponent(cmd), { method: 'POST' });
        document.getElementById('status').textContent = 'Đã gửi lệnh: ' + cmd;
      } catch (e) {
        document.getElementById('status').textContent = 'Lỗi kết nối!';
      }
    }
    setInterval(async () => {
      try {
        const r = await fetch('/api/state');
        const d = await r.json();
        const box = document.getElementById('quizBox');
        const tfBox = document.getElementById('tfBox');
        const saBox = document.getElementById('saBox');
        if (d && d.type === 'tf') {
          box.style.display = 'none'; saBox.style.display = 'none'; tfBox.style.display = 'block';
        } else if (d && d.type === 'sa') {
          box.style.display = 'none'; tfBox.style.display = 'none'; saBox.style.display = 'block';
        } else if (d && d.question && d.options && d.options.length === 4) {
          tfBox.style.display = 'none'; saBox.style.display = 'none'; box.style.display = 'block';
          document.getElementById('qText').textContent = d.question;
          for (let i = 0; i < 4; i++) document.getElementById('opt' + i).textContent = d.options[i];
        } else {
          box.style.display = 'none'; tfBox.style.display = 'none'; saBox.style.display = 'none';
        }
      } catch {}
    }, 800);
  </script>
</body>
</html>
""";
}
