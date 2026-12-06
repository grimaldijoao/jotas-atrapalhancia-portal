using System.Collections.Specialized;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AtrapalhanciaWebSocket;
using Headless.AtrapalhanciaHandler;
using Headless.Shared.Providers;
using TwitchHandler;

const string secret = "synthetic-test-secret-000000000000";
const string bot = "99";
var now = DateTimeOffset.UtcNow;
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
var ct = timeout.Token;
var adapter = new TwitchAdapter(secret, bot);

static void Check(bool actual, string reason)
{
    if (!actual) throw new Exception(reason);
}

WebhookResult Webhook(string type, string channel, string id, object evt, string messageType = "notification",
    DateTimeOffset? time = null, bool tamper = false)
{
    var timestamp = (time ?? now).ToString("O");
    var body = JsonSerializer.SerializeToUtf8Bytes(new
    {
        subscription = new { type, version = "1", condition = new { broadcaster_user_id = channel, user_id = bot } },
        challenge = "twitch-challenge-test",
        @event = evt
    });
    var signature = HMACSHA256.HashData(Encoding.ASCII.GetBytes(secret), Encoding.UTF8.GetBytes(id + timestamp).Concat(body).ToArray());
    if (tamper) body[^2] ^= 1;
    return adapter.ReadWebhook(new NameValueCollection
    {
        ["Twitch-Eventsub-Message-Id"] = id, ["Twitch-Eventsub-Message-Timestamp"] = timestamp,
        ["Twitch-Eventsub-Message-Type"] = messageType, ["Twitch-Eventsub-Message-Signature"] = "sha256=" + Convert.ToHexString(signature)
    }, body, now);
}

Check(Webhook(EventSub.Chat, "1", "challenge", new { }, "webhook_callback_verification").Challenge == "twitch-challenge-test", "signed challenge");
Check(Webhook(EventSub.Chat, "1", "challenge", new { }, "webhook_callback_verification", tamper: true).Status == 403, "tampered challenge");
Check(Webhook(EventSub.Bits, "1", "old", new { }, time: now.AddMinutes(-11)).Status == 403, "expired signature");
Check(Webhook(EventSub.Chat, "1", "shared", new { broadcaster_user_id = "1", source_broadcaster_user_id = "2", message = new { text = "!banana" } }).Event is null, "Shared Chat copy");
Check(Webhook(EventSub.Chat, "1", "cheer-chat", new { broadcaster_user_id = "1", cheer = new { bits = 100 }, message = new { text = "!banana" } }).Event is null, "cheer never triggers chat");
Check(Webhook(EventSub.Chat, "1", "reward-chat", new { broadcaster_user_id = "1", channel_points_custom_reward_id = "reward1", message = new { text = "!banana" } }).Event is null, "reward message never triggers chat");
Check(Webhook(EventSub.Bits, "1", "wrong-channel", new { broadcaster_user_id = "2", bits = 100 }).Status == 400, "channel mismatch");

var twitchCalls = new TwitchStub();
var client = new HttpClient(twitchCalls);
var subscriptions = new EventSub(client, "client-id", "client-secret", secret, new Uri("https://callback.example/webhooks/twitch"), bot);
await Task.WhenAll(subscriptions.EnsureChannelAsync("1", ct), subscriptions.EnsureChannelAsync("2", ct));
Check(twitchCalls.TokenCount == 1, "application token shared");
foreach (string channel in new[] { "1", "2" })
{
    var reqs = twitchCalls.Requests.Where(x => x.GetProperty("condition").GetProperty("broadcaster_user_id").GetString() == channel).ToArray();
    Check(reqs.Length == 3 && reqs.Select(x => x.GetProperty("type").GetString()).ToHashSet()
        .SetEquals(new[] { EventSub.Chat, EventSub.Rewards, EventSub.Bits }), "all three subscriptions for each channel");
    Check(reqs.Single(x => x.GetProperty("type").GetString() == EventSub.Chat)
        .GetProperty("condition").GetProperty("user_id").GetString() == bot, "chat bot identity");
}

var existingEffects = new Headless.Shared.TwitchAtrapalhanciaBuilder().BuildAtrapalhanciasFromFile("Atrapalhancias/Tetris.dll");
Check(existingEffects.ContainsKey("shufflepieces"), "existing module is still read by the Twitch reward builder");

var server = WebSocketServer.Listen(localTesting: true);
var router = new LiveEventRouter();
var first = new GameBehavior("/channel/first");
var second = new GameBehavior("/channel/second");
first.OnConnectionClosed += (_, _) => router.Unbind(first);
second.OnConnectionClosed += (_, _) => router.Unbind(second);
Check(server.AddService(first) && server.AddService(second), "parallel sockets");
Check(!server.AddService(new GameBehavior("/channel/first")), "cannot replace offered socket");
using var a = new ClientWebSocket();
using var b = new ClientWebSocket();
await Task.WhenAll(a.ConnectAsync(new Uri("ws://127.0.0.1:15000/channel/first"), ct),
    b.ConnectAsync(new Uri("ws://127.0.0.1:15000/channel/second"), ct));
await a.SendAsync(Encoding.UTF8.GetBytes("game/Tetris/").AsMemory(), WebSocketMessageType.Text, false, ct);
await a.SendAsync(Encoding.UTF8.GetBytes("v2").AsMemory(), WebSocketMessageType.Text, true, ct);
await b.SendAsync(Encoding.UTF8.GetBytes("game/Tetris/v2").AsMemory(), WebSocketMessageType.Text, true, ct);
Check(await Read(a, ct) == "conectado/first" && await Read(b, ct) == "conectado/second", "existing handshake and fragmented frame");
Check(ReferenceEquals(server.Find(first.Route), first) && ReferenceEquals(server.Find(second.Route), second), "same IP, separate sockets");
Check(!first.TryClaim("SuperMarioWorld") && first.TryClaim("Tetris") && !first.TryClaim("Tetris"), "bind only once to handshake game");
var ca = new LiveChannel("twitch", "1");
var cb = new LiveChannel("twitch", "2");
router.Bind(ca, first, new(new Dictionary<string, string> { ["!banana"] = "first-chat" },
    new Dictionary<string, string> { ["reward1"] = "first-reward" }, "first-bits", 100));
router.Bind(cb, second, new(new Dictionary<string, string> { ["!banana"] = "second-chat" },
    new Dictionary<string, string> { ["reward2"] = "second-reward" }, "second-bits", 100));
Check(router.HasSession(ca) && router.HasSession(cb), "separate owners");
router.Activate(ca, first);
router.Activate(cb, second);
Check(router.Offer(new(new LiveChannel("future-provider", "2"), "isolated", now, LiveEventKind.Bits, "sender", Bits: 100), now),
    "another provider cannot target Twitch channel with the same id");

async Task Deliver(string channel, string reward)
{
    await Task.Yield();
    var chat = Webhook(EventSub.Chat, channel, "chat-" + channel, new { broadcaster_user_id = channel, message_id = "same-id", message = new { text = "!banana" } }).Event!;
    var points = Webhook(EventSub.Rewards, channel, "points-" + channel, new { broadcaster_user_id = channel, id = "same-id", reward = new { id = reward } }).Event!;
    var bits = Webhook(EventSub.Bits, channel, "bits-" + channel, new { broadcaster_user_id = channel, bits = 100 }).Event!;
    Check(router.Offer(chat, now) && router.Offer(chat, now) && router.Offer(points, now) &&
        router.Offer(points, now) && router.Offer(bits, now) && router.Offer(bits, now), "valid and duplicate offers");
}
await Task.WhenAll(Deliver("1", "reward1"), Deliver("2", "reward2"));
Check(await Read(a, ct) == "atrapalhancia/first-chat/viewer/" &&
      await Read(a, ct) == "atrapalhancia/first-reward/viewer/" &&
      await Read(a, ct) == "atrapalhancia/first-bits/anonymous/", "channel one exact ordering");
Check(await Read(b, ct) == "atrapalhancia/second-chat/viewer/" &&
      await Read(b, ct) == "atrapalhancia/second-reward/viewer/" &&
      await Read(b, ct) == "atrapalhancia/second-bits/anonymous/", "channel two exact ordering");

a.Abort();
for (int i = 0; i < 50 && router.HasSession(ca); i++) await Task.Delay(20, ct);
Check(!router.HasSession(ca) && router.HasSession(cb), "disconnect one leaves other live");
Check(router.Offer(new(ca, "offline", now, LiveEventKind.Bits, "sender", Bits: 100), now), "offline drops");
Check(router.Offer(new(cb, "stale", now.AddSeconds(-30), LiveEventKind.Bits, "sender", Bits: 100), now), "stale drops");
using var silence = new CancellationTokenSource(400);
try
{
    await Read(b, silence.Token);
    throw new Exception("unexpected extra delivery");
}
catch (OperationCanceledException) { }
Console.WriteLine("OK: Twitch signature, OAuth subscription payloads, three triggers in two same-IP sockets, dedup, stale events and disconnect.");

static async Task<string> Read(ClientWebSocket ws, CancellationToken cancellationToken)
{
    byte[] buffer = new byte[4096];
    var result = await ws.ReceiveAsync(buffer.AsMemory(), cancellationToken);
    if (result.MessageType != WebSocketMessageType.Text || !result.EndOfMessage) throw new Exception("expected text frame");
    return Encoding.UTF8.GetString(buffer, 0, result.Count);
}

sealed class TwitchStub : HttpMessageHandler
{
    public int TokenCount;
    public System.Collections.Concurrent.ConcurrentBag<JsonElement> Requests { get; } = new();
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.RequestUri!.Host == "id.twitch.tv")
        {
            Interlocked.Increment(ref TokenCount);
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"access_token":"test-app-token","expires_in":3600}""", Encoding.UTF8, "application/json")
            };
        }
        if (request.Headers.Authorization?.Parameter != "test-app-token" ||
            request.Headers.GetValues("Client-Id").Single() != "client-id")
            throw new Exception("wrong Twitch app headers");
        using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        Requests.Add(doc.RootElement.Clone());
        return new(HttpStatusCode.Accepted);
    }
}
