using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace TwitchHandler;

public sealed class EventSub(HttpClient http, string clientId, string clientSecret, string secret, Uri callback, string botId)
{
    public const string Chat = "channel.chat.message";
    public const string Rewards = "channel.channel_points_custom_reward_redemption.add";
    public const string Bits = "channel.bits.use";
    private readonly SemaphoreSlim tokenLock = new(1);
    private string? appToken;
    private DateTimeOffset expiresAt;

    private async Task<string> GetAppTokenAsync(CancellationToken ct)
    {
        await tokenLock.WaitAsync(ct);
        try
        {
            if (appToken is not null && DateTimeOffset.UtcNow < expiresAt) return appToken;
            using var response = await http.PostAsync("https://id.twitch.tv/oauth2/token",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = clientId, ["client_secret"] = clientSecret, ["grant_type"] = "client_credentials"
                }), ct);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            appToken = json.GetProperty("access_token").GetString()!;
            expiresAt = DateTimeOffset.UtcNow.AddSeconds(Math.Max(0, json.GetProperty("expires_in").GetInt32() - 60));
            return appToken;
        }
        finally { tokenLock.Release(); }
    }

    public async Task EnsureChannelAsync(string broadcasterId, CancellationToken ct)
    {
        var token = await GetAppTokenAsync(ct);
        foreach (var type in new[] { Chat, Rewards, Bits })
        {
            var condition = new Dictionary<string, string> { ["broadcaster_user_id"] = broadcasterId };
            if (type == Chat) condition["user_id"] = botId;
            using var response = await SendAsync(HttpMethod.Post, "", token, ct,
                JsonContent.Create(new { type, version = "1", condition,
                    transport = new { method = "webhook", callback = callback.AbsoluteUri, secret } }));
            if (response.IsSuccessStatusCode) continue;
            if (response.StatusCode == HttpStatusCode.Conflict &&
                await HasActiveSubscriptionAsync(type, condition, token, ct)) continue;
            throw new HttpRequestException($"Twitch EventSub {type}: HTTP {(int)response.StatusCode}. Verifique escopos ou assinaturas antigas.");
        }
    }

    private async Task<bool> HasActiveSubscriptionAsync(string type, Dictionary<string, string> condition,
        string token, CancellationToken ct)
    {
        string? cursor = null;
        do
        {
            using var response = await SendAsync(HttpMethod.Get, $"?type={Uri.EscapeDataString(type)}" +
                (cursor is null ? "" : $"&after={Uri.EscapeDataString(cursor)}"), token, ct);
            response.EnsureSuccessStatusCode();
            var page = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            foreach (var entry in page.GetProperty("data").EnumerateArray())
            {
                if (entry.GetProperty("version").GetString() != "1" ||
                    entry.GetProperty("status").GetString() is not ("enabled" or "webhook_callback_verification_pending"))
                    continue;
                var transport = entry.GetProperty("transport");
                if (transport.GetProperty("method").GetString() != "webhook" ||
                    !transport.TryGetProperty("callback", out var url) || url.GetString() != callback.AbsoluteUri)
                    continue;
                var existing = entry.GetProperty("condition");
                if (existing.EnumerateObject().Count() == condition.Count &&
                    condition.All(kv => existing.TryGetProperty(kv.Key, out var value) && value.GetString() == kv.Value))
                    return true;
            }
            cursor = page.GetProperty("pagination").TryGetProperty("cursor", out var next) ? next.GetString() : null;
        } while (!string.IsNullOrEmpty(cursor));
        return false;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string query, string token,
        CancellationToken ct, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, "https://api.twitch.tv/helix/eventsub/subscriptions" + query);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("Client-Id", clientId);
        request.Content = content;
        return await http.SendAsync(request, ct);
    }
}
