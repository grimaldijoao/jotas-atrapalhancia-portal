using System.Threading.Channels;
using Headless.Shared.Providers;

namespace Headless.AtrapalhanciaHandler;

public sealed class LiveEventRouter
{
    private sealed record Session(GameBehavior Socket, GameTriggers Triggers)
    {
        public bool Active { get; set; }
    }
    private sealed record Delivery(Session Session, string Message, DateTimeOffset Deadline);
    private readonly Dictionary<LiveChannel, Session> sessions = new();
    private readonly Dictionary<(LiveChannel Channel, LiveEventKind Kind, string Id), DateTimeOffset> seen = new();
    private readonly Queue<((LiveChannel Channel, LiveEventKind Kind, string Id) Key, DateTimeOffset Expires)> retention = new();
    private readonly object gate = new();
    private readonly Channel<Delivery>[] queues = Enumerable.Range(0, 4)
        .Select(_ => Channel.CreateBounded<Delivery>(new BoundedChannelOptions(128)
        {
            FullMode = BoundedChannelFullMode.Wait, SingleReader = true
        })).ToArray();

    public LiveEventRouter()
    {
        foreach (var queue in queues) _ = RunAsync(queue.Reader);
    }

    public void Bind(LiveChannel channel, GameBehavior socket, GameTriggers triggers)
    {
        lock (gate)
        {
            if (socket.IsClosed || sessions.ContainsKey(channel)) throw new InvalidOperationException("Channel already has an active game.");
            sessions[channel] = new(socket, triggers);
        }
    }

    public bool HasSession(LiveChannel channel)
    {
        lock (gate) return sessions.ContainsKey(channel);
    }

    public void Activate(LiveChannel channel, GameBehavior socket)
    {
        lock (gate)
            if (sessions.TryGetValue(channel, out var session) && ReferenceEquals(session.Socket, socket))
                session.Active = true;
    }

    public void Unbind(GameBehavior socket)
    {
        lock (gate)
        {
            foreach (var key in sessions.Where(kv => ReferenceEquals(kv.Value.Socket, socket)).Select(kv => kv.Key).ToArray())
                sessions.Remove(key);
        }
    }

    // Capture the destination at ingress. Never reroute a queued effect to a newer game.
    public bool Offer(LiveEvent evt, DateTimeOffset now)
    {
        var deadline = evt.OccurredAt.AddSeconds(15);
        if (deadline < now || evt.OccurredAt > now.AddSeconds(5)) return true;
        lock (gate)
        {
            while (retention.TryPeek(out var old) && old.Expires <= now)
            {
                retention.Dequeue();
                seen.Remove(old.Key);
            }
            var key = (evt.Channel, evt.Kind, evt.MessageId);
            if (seen.ContainsKey(key)) return true;
            if (!sessions.TryGetValue(evt.Channel, out var session) || !session.Active ||
                session.Triggers.Resolve(evt) is not { } effect) return true;
            if (seen.Count >= 20000) return false;
            var viewer = Uri.EscapeDataString(evt.Viewer);
            var queue = queues[(int)((uint)evt.Channel.GetHashCode() % (uint)queues.Length)];
            if (!queue.Writer.TryWrite(new(session, $"atrapalhancia/{effect}/{viewer}/", deadline))) return false;
            var expires = now.AddMinutes(10);
            seen[key] = expires;
            retention.Enqueue((key, expires));
            return true;
        }
    }

    private static async Task RunAsync(ChannelReader<Delivery> reader)
    {
        await foreach (var delivery in reader.ReadAllAsync())
        {
            if (delivery.Session.Socket.IsClosed || delivery.Deadline < DateTimeOffset.UtcNow) continue;
            try { await delivery.Session.Socket.SendMessageAsync(delivery.Message); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException or System.Net.WebSockets.WebSocketException)
            {
                // No retry after an ambiguous send, especially for toggle effects.
            }
        }
    }
}
