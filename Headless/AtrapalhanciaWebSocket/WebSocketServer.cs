using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

namespace AtrapalhanciaWebSocket;

public sealed class WebSocketServer
{
    private readonly ConcurrentDictionary<string, (BaseServiceBehavior Behavior, DateTimeOffset Expires)> pending = new();
    private readonly ConcurrentDictionary<string, BaseServiceBehavior> active = new();
    private readonly object gate = new();

    public bool AddService(BaseServiceBehavior behavior)
    {
        lock (gate)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var entry in pending)
                if (entry.Value.Expires < now) pending.TryRemove(entry);
            return pending.Count + active.Count < 1024 && !active.ContainsKey(behavior.Route) &&
                pending.TryAdd(behavior.Route, (behavior, now.AddMinutes(2)));
        }
    }

    public BaseServiceBehavior? Find(string route) => active.GetValueOrDefault(route);

    private async Task HandleClientAsync(TcpClient tcp)
    {
        using var client = tcp;
        using var stream = client.GetStream();
        using var handshake = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        BaseServiceBehavior? behavior = null;
        try
        {
            var header = new byte[8192];
            int length = 0;
            while (length < header.Length)
            {
                if (await stream.ReadAsync(header.AsMemory(length, 1), handshake.Token) == 0) return;
                length++;
                if (length >= 4 && header.AsSpan(length - 4, 4).SequenceEqual("\r\n\r\n"u8)) break;
            }
            var lines = Encoding.ASCII.GetString(header, 0, length).Split("\r\n");
            var first = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (first.Length != 3 || first[0] != "GET" || first[2] != "HTTP/1.1") return;
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines.Skip(1))
            {
                var split = line.IndexOf(':');
                if (split > 0) headers.TryAdd(line[..split], line[(split + 1)..].Trim());
            }
            if (!string.Equals(headers.GetValueOrDefault("Upgrade"), "websocket", StringComparison.OrdinalIgnoreCase) ||
                headers.GetValueOrDefault("Sec-WebSocket-Version") != "13" ||
                !headers.TryGetValue("Sec-WebSocket-Key", out var key) || key.Length != 24 ||
                Convert.FromBase64String(key).Length != 16 ||
                !(headers.GetValueOrDefault("Connection") ?? "").Split(',').Any(s => s.Trim().Equals("Upgrade", StringComparison.OrdinalIgnoreCase)))
                return;

            lock (gate)
            {
                if (!pending.TryRemove(first[1], out var offered) || offered.Expires < DateTimeOffset.UtcNow) return;
                behavior = offered.Behavior;
                if (!active.TryAdd(behavior.Route, behavior))
                {
                    behavior = null;
                    return;
                }
            }

            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\n" +
                "Connection: Upgrade\r\nUpgrade: websocket\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n"), handshake.Token);
            using var ws = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.FromSeconds(25));
            using var writes = new SemaphoreSlim(1);
            behavior.close = () => client.Close();
            behavior.send = async message =>
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await writes.WaitAsync(timeout.Token);
                try
                {
                    await ws.SendAsync(Encoding.UTF8.GetBytes(message).AsMemory(), WebSocketMessageType.Text, true, timeout.Token);
                }
                finally { writes.Release(); }
            };
            ((IServiceBehaviorEventsInvoker)behavior).InvokeOpenEvent();

            var frame = new byte[4096];
            var received = 0;
            while (ws.State == WebSocketState.Open)
            {
                var part = await ws.ReceiveAsync(frame.AsMemory(received), CancellationToken.None);
                if (part.MessageType != WebSocketMessageType.Text) break;
                received += part.Count;
                if (!part.EndOfMessage)
                {
                    if (received == frame.Length) break;
                    continue;
                }
                ((IServiceBehaviorEventsInvoker)behavior).InvokeMessageEvent(Encoding.UTF8.GetString(frame, 0, received));
                received = 0;
            }
        }
        catch (Exception ex) when (ex is IOException or WebSocketException or ObjectDisposedException or OperationCanceledException or InvalidOperationException or FormatException)
        {
            // Client disconnected, timed out, or offered an invalid frame/handshake.
        }
        finally
        {
            if (behavior is not null)
            {
                active.TryRemove(new KeyValuePair<string, BaseServiceBehavior>(behavior.Route, behavior));
                ((IServiceBehaviorEventsInvoker)behavior).InvokeCloseEvent();
            }
        }
    }

    private async Task AcceptAsync(TcpListener listener)
    {
        while (true)
        {
            var client = await listener.AcceptTcpClientAsync();
            _ = HandleClientAsync(client);
        }
    }

    public static WebSocketServer Listen(bool localTesting = false)
    {
        var server = new WebSocketServer();
        var listener = new TcpListener(localTesting ? IPAddress.Loopback : IPAddress.Any, localTesting ? 15000 : 5000);
        listener.Start();
        _ = server.AcceptAsync(listener);
        Console.WriteLine($"WebSocket listening on {listener.LocalEndpoint}");
        return server;
    }
}
