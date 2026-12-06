using System.Collections.Specialized;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Headless.Shared.Providers;

namespace TwitchHandler;

public sealed class TwitchAdapter(string secret, string botId) : ILiveProvider
{
    public string Id => "twitch";

    public WebhookResult ReadWebhook(NameValueCollection headers, byte[] body, DateTimeOffset now)
    {
        var messageId = headers["Twitch-Eventsub-Message-Id"];
        var timestamp = headers["Twitch-Eventsub-Message-Timestamp"];
        var signature = headers["Twitch-Eventsub-Message-Signature"];
        if (string.IsNullOrEmpty(messageId) || messageId.Length > 128 || timestamp is null ||
            !DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var occurred) ||
            occurred < now.AddMinutes(-10) || occurred > now.AddMinutes(1) ||
            signature is null || signature.Length != 71 || !signature.StartsWith("sha256=", StringComparison.Ordinal))
            return new(403);

        var prefix = Encoding.UTF8.GetBytes(messageId + timestamp);
        var bytes = new byte[prefix.Length + body.Length];
        prefix.CopyTo(bytes, 0);
        body.CopyTo(bytes, prefix.Length);
        try
        {
            var expected = HMACSHA256.HashData(Encoding.ASCII.GetBytes(secret), bytes);
            if (!CryptographicOperations.FixedTimeEquals(expected, Convert.FromHexString(signature[7..])))
                return new(403);
        }
        catch (FormatException) { return new(403); }

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var subscription = root.GetProperty("subscription");
            var condition = subscription.GetProperty("condition");
            var type = Text(subscription, "type");
            var channel = Text(condition, "broadcaster_user_id");
            if (string.IsNullOrEmpty(channel) || Text(subscription, "version") != "1" ||
                (type == EventSub.Chat && Text(condition, "user_id") != botId) ||
                type is not (EventSub.Chat or EventSub.Rewards or EventSub.Bits))
                return new(204);
            var messageType = headers["Twitch-Eventsub-Message-Type"];
            if (messageType == "webhook_callback_verification")
                return Text(root, "challenge") is { Length: > 0 } challenge ? new(200, Challenge: challenge) : new(400);
            if (messageType == "revocation")
            {
                Console.WriteLine($"Twitch EventSub {type} revoked for {channel}: {Text(subscription, "status")}");
                return new(204);
            }
            if (messageType != "notification") return new(400);

            var evt = root.GetProperty("event");
            if (Text(evt, "broadcaster_user_id") != channel) return new(400);
            var key = new LiveChannel(Id, channel);
            LiveEvent? normalized = type switch
            {
                EventSub.Chat when Text(evt, "chatter_user_id") != botId && !HasValue(evt, "cheer") &&
                    !HasValue(evt, "channel_points_custom_reward_id") && !HasValue(evt, "channel_points_animation_id") &&
                    (Text(evt, "source_broadcaster_user_id") is null || Text(evt, "source_broadcaster_user_id") == channel) &&
                    evt.TryGetProperty("message", out var msg) && Text(msg, "text") is { Length: > 0 } content =>
                    new(key, Text(evt, "source_message_id") ?? Text(evt, "message_id") ?? messageId, occurred,
                        LiveEventKind.Chat, Text(evt, "chatter_user_login") ?? "viewer", Text: content),
                EventSub.Rewards when evt.TryGetProperty("reward", out var reward) &&
                    Text(reward, "id") is { Length: > 0 } rewardId =>
                    new(key, Text(evt, "id") ?? messageId, occurred, LiveEventKind.Reward,
                        Text(evt, "user_login") ?? "viewer", RewardId: rewardId),
                EventSub.Bits when evt.TryGetProperty("bits", out var bits) && bits.TryGetInt32(out var amount) && amount > 0 =>
                    new(key, messageId, occurred, LiveEventKind.Bits, Text(evt, "user_login") ?? "anonymous", Bits: amount),
                _ => null
            };
            return new(204, normalized);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        { return new(400); }
    }

    private static string? Text(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool HasValue(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
}
