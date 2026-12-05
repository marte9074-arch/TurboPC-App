using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TurboPC_App;

internal sealed class MonitorServer : IDisposable
{
    private readonly int _port;
    private TcpListener? _listener;
    private Thread? _thread;
    private volatile bool _running;
    private volatile PcSnapshot? _snapshot;
    private long _lastRequestTicks;
    private volatile string? _lastRemote;

    private readonly object _frameLock = new();
    private byte[]? _lastFrame;
    private long _lastFrameMs;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public MonitorServer(int port)
    {
        _port = port;
    }

    public bool IsRunning => _running;
    public int Port => _port;
    public string? LastError { get; private set; }

    public DateTime LastRequestUtc
    {
        get
        {
            long ticks = Interlocked.Read(ref _lastRequestTicks);
            return ticks == 0 ? DateTime.MinValue : new DateTime(ticks, DateTimeKind.Utc);
        }
    }

    public string? LastRemote => _lastRemote;

    public void UpdateSnapshot(PcSnapshot snapshot) => _snapshot = snapshot;

    public void Start()
    {
        if (_running) return;

        try
        {
            _listener = new TcpListener(IPAddress.Any, _port);
            _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _listener.Start();
            _running = true;

            _thread = new Thread(AcceptLoop)
            {
                IsBackground = true,
                Name = "TurboPC-Monitor"
            };
            _thread.Start();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _running = false;
            _listener = null;
        }
    }

    private void AcceptLoop()
    {
        while (_running && _listener is not null)
        {
            TcpClient client;

            try
            {
                client = _listener.AcceptTcpClient();
            }
            catch
            {
                if (!_running) break;
                continue;
            }

            _ = Task.Run(() => HandleClient(client));
        }
    }

    private void HandleClient(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                Interlocked.Exchange(ref _lastRequestTicks, DateTime.UtcNow.Ticks);
                try { _lastRemote = client.Client.RemoteEndPoint?.ToString(); } catch { }
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;

                using var stream = client.GetStream();
                string? path = ReadRequestPath(stream);
                if (path is null) return;

                var (status, contentType, body) = Route(path);
                WriteResponse(stream, status, contentType, body);
            }
            catch
            {
                // Cliente desconectado o petición inválida.
            }
        }
    }

    private (int Status, string ContentType, byte[] Body) Route(string path)
    {
        switch (path)
        {
            case "/":
            case "/index.html":
                return (200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(IndexHtml()));
            case "/ping":
                return (200, "application/json", Encoding.UTF8.GetBytes(
                    "{\"turbo\":true,\"name\":\"TurboPC\",\"port\":" + _port + "}"));
            case "/stats":
            {
                var snapshot = _snapshot;
                if (snapshot is null)
                {
                    return (200, "application/json", Encoding.UTF8.GetBytes("{}"));
                }

                string json = JsonSerializer.Serialize(snapshot, JsonOptions);
                return (200, "application/json", Encoding.UTF8.GetBytes(json));
            }
            case "/frame":
            case "/frame.jpg":
            case "/mirror":
                return (200, "image/jpeg", GetFrame());
            default:
                return (404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("No encontrado"));
        }
    }

    private byte[] GetFrame()
    {
        lock (_frameLock)
        {
            long now = Environment.TickCount64;
            if (_lastFrame is not null && now - _lastFrameMs < 120)
            {
                return _lastFrame;
            }

            var jpeg = ScreenCapture.CaptureJpeg(60);
            _lastFrame = jpeg;
            _lastFrameMs = now;
            return jpeg;
        }
    }

    private static string? ReadRequestPath(NetworkStream stream)
    {
        var buffer = new byte[4096];
        int total = 0;

        while (total < buffer.Length)
        {
            int read = stream.Read(buffer, total, buffer.Length - total);
            if (read <= 0) break;
            total += read;

            if (HasHeaderEnd(buffer, total)) break;
        }

        if (total == 0) return null;

        string text = Encoding.ASCII.GetString(buffer, 0, total);
        int lineEnd = text.IndexOf('\n');
        if (lineEnd < 0) return null;

        string line = text.Substring(0, lineEnd).Trim();
        var parts = line.Split(' ');
        if (parts.Length < 2) return null;

        string path = parts[1];
        int query = path.IndexOf('?');
        if (query >= 0) path = path.Substring(0, query);
        return path;
    }

    private static bool HasHeaderEnd(byte[] buffer, int length)
    {
        for (int i = 3; i < length; i++)
        {
            if (buffer[i] == '\n' && buffer[i - 1] == '\r' && buffer[i - 2] == '\n' && buffer[i - 3] == '\r')
            {
                return true;
            }
        }

        for (int i = 1; i < length; i++)
        {
            if (buffer[i] == '\n' && buffer[i - 1] == '\n')
            {
                return true;
            }
        }

        return false;
    }

    private static void WriteResponse(NetworkStream stream, int status, string contentType, byte[] body)
    {
        string reason = status switch
        {
            200 => "OK",
            404 => "Not Found",
            _ => "OK"
        };

        string header =
            $"HTTP/1.1 {status} {reason}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Access-Control-Allow-Origin: *\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: close\r\n\r\n";

        var headerBytes = Encoding.ASCII.GetBytes(header);
        stream.Write(headerBytes, 0, headerBytes.Length);
        stream.Write(body, 0, body.Length);
        stream.Flush();
    }

    private string IndexHtml()
    {
        return "<!doctype html><html><head><meta charset=\"utf-8\">" +
               "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
               "<title>TurboPC</title><style>body{background:#0f1115;color:#e5e7eb;font-family:sans-serif;margin:0;padding:12px}" +
               "img{width:100%;border-radius:10px;margin-top:10px}pre{white-space:pre-wrap;font-size:12px;color:#9ca3af}</style></head>" +
               "<body><h3>TurboPC · servidor activo</h3><div id=\"s\">Cargando…</div>" +
               "<img id=\"f\" alt=\"pantalla\"><pre id=\"j\"></pre><script>" +
               "async function t(){try{const r=await fetch('/stats');const d=await r.json();" +
               "document.getElementById('s').textContent='CPU '+((d.cpu&&d.cpu.usage)||0).toFixed(0)+'% · GPU '+((d.gpu&&d.gpu.load)||0).toFixed(0)+'%';" +
               "document.getElementById('j').textContent=JSON.stringify(d,null,1);}catch(e){document.getElementById('s').textContent='Sin datos'}" +
               "document.getElementById('f').src='/frame?t='+Date.now();}" +
               "setInterval(t,1200);t();</script></body></html>";
    }

    public void Stop()
    {
        _running = false;

        try { _listener?.Stop(); } catch { }
        _listener = null;
    }

    public void Dispose() => Stop();
}
