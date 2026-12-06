using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NeuroJack.Radio;

sealed class FrameServer
{
    const string GuidKey = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    readonly RadioSession _session;
    readonly Action _onShow;
    readonly Action? _onToggle;
    readonly List<WsClient> _sockets = new();
    readonly List<LineClient> _writers = new();
    readonly object _gate = new();
    CancellationTokenSource? _cts;
    Task? _task;
    readonly ManualResetEventSlim _ready = new(false);

    public string BindFailure { get; private set; } = "";
    public bool Listening { get; private set; }

    public FrameServer(RadioSession session, Action onShow, Action? onToggle = null)
    {
        _session = session;
        _onShow = onShow;
        _onToggle = onToggle;
    }

    public bool Start()
    {
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _task = Task.Run(() => Serve(token));
        if (!_ready.Wait(2000) && BindFailure.Length == 0)
            BindFailure = "Plugin ports did not open";
        return Listening;
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        CloseClients();
        try { _task?.Wait(1500); } catch { }
    }

    void CloseClients()
    {
        List<WsClient> sockets;
        List<LineClient> writers;
        lock (_gate)
        {
            sockets = _sockets.ToList();
            writers = _writers.ToList();
        }
        foreach (var client in sockets)
            client.Dispose();
        foreach (var client in writers)
            client.Dispose();
    }

    public static bool HandoffShow()
    {
        try
        {
            return Task.Run(SendShow).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            RadioLog.Warning("neurojack", "show handoff failed: " + ex.Message);
            return false;
        }
    }

    static async Task<bool> SendShow()
    {
        using (var probe = new TcpClient())
        {
            Task openPort = probe.ConnectAsync(BoardCatalog.Host, BoardCatalog.WsPort);
            if (await Task.WhenAny(openPort, Task.Delay(250)) != openPort)
                return false;
            await openPort;
            if (!probe.Connected)
                return false;
        }
        using var socket = new System.Net.WebSockets.ClientWebSocket();
        using var open = new CancellationTokenSource(TimeSpan.FromMilliseconds(600));
        await socket.ConnectAsync(new Uri("ws://" + BoardCatalog.Host + ":" + BoardCatalog.WsPort), open.Token);
        byte[] payload = Encoding.UTF8.GetBytes("{\"cmd\":\"show\"}");
        using var close = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
        await socket.SendAsync(payload, System.Net.WebSockets.WebSocketMessageType.Text, true, close.Token);
        try
        {
            await socket.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "", close.Token);
        }
        catch
        {
        }
        return true;
    }

    async Task Serve(CancellationToken token)
    {
        TcpListener? ws = null;
        TcpListener? tcp = null;
        try
        {
            ws = new TcpListener(IPAddress.Loopback, BoardCatalog.WsPort);
            tcp = new TcpListener(IPAddress.Loopback, BoardCatalog.TcpPort);
            if (!Bind(ws, BoardCatalog.WsPort) || !Bind(tcp, BoardCatalog.TcpPort))
            {
                _ready.Set();
                return;
            }
            Listening = true;
            RadioLog.Info(
                "neurojack.server",
                "listening ws://" + BoardCatalog.Host + ":" + BoardCatalog.WsPort
                + " and tcp://" + BoardCatalog.Host + ":" + BoardCatalog.TcpPort);
            _ready.Set();
            _ = AcceptWs(ws, token);
            _ = AcceptTcp(tcp, token);
            var ping = DateTime.UtcNow;
            long interval = System.Diagnostics.Stopwatch.Frequency / FeatureEngine.PollHz;
            long next = System.Diagnostics.Stopwatch.GetTimestamp();
            while (!token.IsCancellationRequested)
            {
                await Broadcast(token);
                if ((DateTime.UtcNow - ping).TotalSeconds >= 20)
                {
                    await Ping(token);
                    ping = DateTime.UtcNow;
                }
                next += interval;
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                if (next <= now)
                    next = now + interval;
                else
                {
                    int ms = (int)((next - now) * 1000 / System.Diagnostics.Stopwatch.Frequency);
                    if (ms > 0)
                        await Task.Delay(ms, token);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (BindFailure.Length == 0)
                BindFailure = "Plugin ports did not open";
            RadioLog.Error("neurojack.server", "localhost server stopped", ex);
            _ready.Set();
        }
        finally
        {
            try { ws?.Stop(); } catch { }
            try { tcp?.Stop(); } catch { }
            lock (_gate)
            {
                foreach (var client in _sockets)
                    client.Dispose();
                _sockets.Clear();
                foreach (var client in _writers)
                    client.Dispose();
                _writers.Clear();
            }
        }
    }

    bool Bind(TcpListener listener, int port)
    {
        try
        {
            listener.Start();
            return true;
        }
        catch (SocketException ex)
        {
            bool taken = ex.SocketErrorCode == SocketError.AddressAlreadyInUse;
            BindFailure = taken ? "Port " + port + " is already in use" : "Port " + port + " did not open";
            if (taken)
                RadioLog.Warning("neurojack.server", BindFailure);
            else
                RadioLog.Error("neurojack.server", BindFailure, ex);
            return false;
        }
    }

    async Task AcceptWs(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(token);
            }
            catch
            {
                return;
            }
            if (!Loopback(client))
            {
                client.Dispose();
                continue;
            }
            _ = HandleWs(client, token);
        }
    }

    async Task AcceptTcp(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(token);
            }
            catch
            {
                return;
            }
            if (!Loopback(client))
            {
                client.Dispose();
                continue;
            }
            var writer = new LineClient(client);
            lock (_gate)
                _writers.Add(writer);
            _ = HandleTcp(writer, token);
        }
    }

    async Task HandleWs(TcpClient client, CancellationToken token)
    {
        WsClient? socket = null;
        try
        {
            client.NoDelay = true;
            var stream = client.GetStream();
            if (!await Handshake(stream, token))
            {
                client.Dispose();
                return;
            }
            socket = new WsClient(client, stream);
            lock (_gate)
                _sockets.Add(socket);
            while (!token.IsCancellationRequested)
            {
                var frame = await socket.Read(token);
                if (frame == null)
                    break;
                if (frame.Value.Opcode == 8)
                    break;
                if (frame.Value.Opcode == 9)
                {
                    await socket.Send(0x8A, frame.Value.Payload, token);
                    continue;
                }
                if (frame.Value.Opcode != 1)
                    continue;
                string? reply = Consider(Encoding.UTF8.GetString(frame.Value.Payload));
                if (reply != null)
                    await socket.SendText(reply, token);
            }
        }
        catch
        {
        }
        finally
        {
            if (socket != null)
            {
                lock (_gate)
                    _sockets.Remove(socket);
                socket.Dispose();
            }
        }
    }

    async Task HandleTcp(LineClient writer, CancellationToken token)
    {
        try
        {
            writer.NoDelay = true;
            using var reader = new StreamReader(writer.Stream, Encoding.UTF8, false, 1024, true);
            while (!token.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(token);
                if (line == null)
                    break;
                string? reply = Consider(line);
                if (reply == null)
                    continue;
                await writer.Send(Encoding.UTF8.GetBytes(reply + "\n"), token);
            }
        }
        catch
        {
        }
        finally
        {
            Drop(writer);
        }
    }

    async Task Broadcast(CancellationToken token)
    {
        List<WsClient> sockets;
        List<LineClient> writers;
        lock (_gate)
        {
            if (_sockets.Count == 0 && _writers.Count == 0)
                return;
            sockets = _sockets.ToList();
            writers = _writers.ToList();
        }
        string payload = FrameJson.Compact(_session.PublicFrame());
        foreach (var socket in sockets)
        {
            try
            {
                await socket.SendText(payload, token);
            }
            catch
            {
                lock (_gate)
                    _sockets.Remove(socket);
                socket.Dispose();
            }
        }
        if (writers.Count == 0)
            return;
        byte[] line = Encoding.UTF8.GetBytes(payload + "\n");
        foreach (var writer in writers)
        {
            try
            {
                await writer.Send(line, token);
            }
            catch
            {
                Drop(writer);
            }
        }
    }

    void Drop(LineClient writer)
    {
        lock (_gate)
        {
            if (!_writers.Remove(writer))
                return;
        }
        writer.Dispose();
    }

    async Task Ping(CancellationToken token)
    {
        List<WsClient> sockets;
        lock (_gate)
            sockets = _sockets.ToList();
        foreach (var socket in sockets)
        {
            try
            {
                await socket.Send(0x89, Array.Empty<byte>(), token);
            }
            catch
            {
                lock (_gate)
                    _sockets.Remove(socket);
                socket.Dispose();
            }
        }
    }

    string? Consider(string message)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(message);
        }
        catch
        {
            return null;
        }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            if (!doc.RootElement.TryGetProperty("cmd", out var cmd))
                return null;
            string? name = cmd.GetString();
            if (name == "show")
            {
                try { _onShow(); } catch { }
                return null;
            }
            if (name == "toggle")
            {
                try { (_onToggle ?? _onShow)(); } catch { }
                return null;
            }
            if (name == "history")
            {
                string? series = doc.RootElement.TryGetProperty("series", out var seriesEl) ? JsonText(seriesEl) : "bands";
                object? seconds = doc.RootElement.TryGetProperty("seconds", out var secondsEl) ? JsonText(secondsEl) : 30;
                object? at = doc.RootElement.TryGetProperty("at", out var atEl) ? JsonText(atEl) : null;
                return FrameJson.Compact(_session.History(series, seconds, at));
            }
            return null;
        }
    }

    static string? JsonText(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null => null,
            _ => element.ToString(),
        };
    }

    static bool Loopback(TcpClient client)
    {
        if (client.Client.RemoteEndPoint is not IPEndPoint end)
            return false;
        var address = end.Address;
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        return IPAddress.IsLoopback(address);
    }

    static async Task<bool> Handshake(NetworkStream stream, CancellationToken token)
    {
        var buffer = new MemoryStream();
        var one = new byte[1];
        while (buffer.Length < 8192)
        {
            int read = await stream.ReadAsync(one, token);
            if (read == 0)
                return false;
            buffer.Write(one, 0, 1);
            if (buffer.Length >= 4)
            {
                var bytes = buffer.ToArray();
                int n = bytes.Length;
                if (bytes[n - 4] == '\r' && bytes[n - 3] == '\n' && bytes[n - 2] == '\r' && bytes[n - 1] == '\n')
                    break;
            }
        }
        string request = Encoding.ASCII.GetString(buffer.ToArray());
        string? key = null;
        foreach (string line in request.Split("\r\n"))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0)
                continue;
            if (line[..colon].Trim().Equals("Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase))
                key = line[(colon + 1)..].Trim();
        }
        if (string.IsNullOrEmpty(key))
            return false;
        string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + GuidKey)));
        string response =
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            "Sec-WebSocket-Accept: " + accept + "\r\n\r\n";
        byte[] header = Encoding.ASCII.GetBytes(response);
        await stream.WriteAsync(header, token);
        return true;
    }

    sealed class WsClient : IDisposable
    {
        readonly TcpClient _client;
        readonly NetworkStream _stream;
        readonly SemaphoreSlim _write = new(1, 1);
        byte[]? _partial;
        int _partialOpcode;

        public WsClient(TcpClient client, NetworkStream stream)
        {
            _client = client;
            _stream = stream;
        }

        public async Task SendText(string text, CancellationToken token)
        {
            await Send(0x81, Encoding.UTF8.GetBytes(text), token);
        }

        public async Task Send(byte opcode, byte[] payload, CancellationToken token)
        {
            byte[] header = Header(opcode, payload.Length);
            await _write.WaitAsync(token);
            try
            {
                await _stream.WriteAsync(header, token);
                if (payload.Length > 0)
                    await _stream.WriteAsync(payload, token);
            }
            finally
            {
                _write.Release();
            }
        }

        public async Task<(int Opcode, byte[] Payload)?> Read(CancellationToken token)
        {
            while (true)
            {
                var head = new byte[2];
                if (!await ReadExact(head, token))
                    return null;
                bool fin = (head[0] & 0x80) != 0;
                int opcode = head[0] & 0x0F;
                bool masked = (head[1] & 0x80) != 0;
                long length = head[1] & 0x7F;
                if (length == 126)
                {
                    var ext = new byte[2];
                    if (!await ReadExact(ext, token))
                        return null;
                    length = (ext[0] << 8) | ext[1];
                }
                else if (length == 127)
                {
                    var ext = new byte[8];
                    if (!await ReadExact(ext, token))
                        return null;
                    length = 0;
                    for (int i = 0; i < 8; i++)
                        length = (length << 8) | ext[i];
                }
                if (length < 0 || length > 8_000_000)
                    return null;
                byte[] mask = Array.Empty<byte>();
                if (masked)
                {
                    mask = new byte[4];
                    if (!await ReadExact(mask, token))
                        return null;
                }
                var payload = new byte[length];
                if (length > 0 && !await ReadExact(payload, token))
                    return null;
                if (masked)
                {
                    for (int i = 0; i < payload.Length; i++)
                        payload[i] ^= mask[i % 4];
                }
                if (opcode == 0)
                    opcode = _partialOpcode;
                else
                    _partialOpcode = opcode;
                _partial = _partial == null ? payload : _partial.Concat(payload).ToArray();
                if (!fin)
                    continue;
                var message = _partial;
                _partial = null;
                return (opcode, message);
            }
        }

        async Task<bool> ReadExact(byte[] buffer, CancellationToken token)
        {
            int got = 0;
            while (got < buffer.Length)
            {
                int read = await _stream.ReadAsync(buffer.AsMemory(got, buffer.Length - got), token);
                if (read == 0)
                    return false;
                got += read;
            }
            return true;
        }

        static byte[] Header(byte opcode, int length)
        {
            if (length < 126)
                return new[] { opcode, (byte)length };
            if (length <= ushort.MaxValue)
                return new[] { opcode, (byte)126, (byte)(length >> 8), (byte)length };
            var big = new byte[10];
            big[0] = opcode;
            big[1] = 127;
            for (int i = 0; i < 8; i++)
                big[9 - i] = (byte)((length >> (8 * i)) & 0xFF);
            return big;
        }

        public void Dispose()
        {
            try { _client.Dispose(); } catch { }
        }
    }

    sealed class LineClient : IDisposable
    {
        readonly TcpClient _client;
        readonly SemaphoreSlim _write = new(1, 1);

        public LineClient(TcpClient client) => _client = client;

        public bool NoDelay
        {
            set => _client.NoDelay = value;
        }

        public NetworkStream Stream => _client.GetStream();

        public async Task Send(byte[] payload, CancellationToken token)
        {
            await _write.WaitAsync(token);
            try
            {
                await Stream.WriteAsync(payload, token);
            }
            finally
            {
                _write.Release();
            }
        }

        public void Dispose()
        {
            try { _client.Dispose(); } catch { }
        }
    }
}
