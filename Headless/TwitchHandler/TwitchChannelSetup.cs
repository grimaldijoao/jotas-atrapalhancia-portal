using System.Net.Http.Json;
using System.Text.Json;
using TwitchLib.Api.Core.Exceptions;
using AtrapalhanciaDatabase.Tables;
using Headless.Shared;
using Headless.Shared.Providers;

namespace TwitchHandler;

public sealed class TwitchChannelSetup(EventSub eventSub, HttpClient http, string clientId, string clientSecret,
    IReadOnlyDictionary<string, string> chatCommands, string? bitsEffect, int minimumBits)
{
    public async Task<GameTriggers> PrepareAsync(TwitchRelation relation, string game, CancellationToken ct)
    {
        var effects = new TwitchAtrapalhanciaBuilder().BuildAtrapalhanciasFromFile(
            Path.Combine("Atrapalhancias", game + ".dll"));
        if (effects.Values.Select(reward => reward.Title).Distinct(StringComparer.OrdinalIgnoreCase).Count() != effects.Count)
            throw new InvalidOperationException("Game has duplicate Twitch reward titles.");

        await eventSub.EnsureChannelAsync(relation.BroadcasterId, ct);
        var api = new Twitch(clientId, relation.BroadcasterId, relation.AccessToken!);
        IReadOnlyDictionary<string, string> manageable;
        try { manageable = await api.ReadManagedRewardsAsync(); }
        catch (Exception ex) when (ex is BadTokenException or TokenExpiredException)
        {
            api = new Twitch(clientId, relation.BroadcasterId, await RefreshAsync(relation, ct));
            manageable = await api.ReadManagedRewardsAsync();
        }

        var registered = TwitchReward.GetRewardsByChannelName(relation.ChannelName);
        var activeTitles = effects.Values.Select(x => x.Title).ToHashSet(StringComparer.Ordinal);
        // Touch only rewards this app recorded for this broadcaster. Don't delete on disconnect.
        foreach (var previous in registered.Where(x => !manageable.TryGetValue(x.Id, out var title) || !activeTitles.Contains(title)))
        {
            ct.ThrowIfCancellationRequested();
            if (manageable.ContainsKey(previous.Id))
            {
                try { await api.DeleteRewardAsync(previous.Id); }
                catch (BadResourceException) { }
            }
            previous.Delete();
        }

        var rewards = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (effect, request) in effects)
        {
            ct.ThrowIfCancellationRequested();
            var rewardId = manageable.FirstOrDefault(x => x.Value == request.Title).Key
                ?? await api.CreateRewardAsync(request);
            if (!registered.Any(r => r.Id == rewardId && r.Name == request.Title))
                TwitchReward.Create(rewardId, request.Title, relation.Id);
            rewards.Add(rewardId, effect);
        }
        var commands = chatCommands.Where(x => effects.ContainsKey(x.Value))
            .ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase);
        return new(commands, rewards, bitsEffect is not null && effects.ContainsKey(bitsEffect) ? bitsEffect : null, minimumBits);
    }

    private async Task<string> RefreshAsync(TwitchRelation relation, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(relation.RefreshToken))
            throw new InvalidOperationException("Twitch authorization needs renewal.");
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId, ["client_secret"] = clientSecret,
            ["grant_type"] = "refresh_token", ["refresh_token"] = relation.RefreshToken
        });
        using var response = await http.PostAsync("https://id.twitch.tv/oauth2/token", content, ct);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        var access = result.GetProperty("access_token").GetString()!;
        var refresh = result.GetProperty("refresh_token").GetString()!;
        if (string.IsNullOrEmpty(access) || string.IsNullOrEmpty(refresh) ||
            !TwitchRelation.ReplaceTokens(relation.Id, relation.RefreshToken, access, refresh))
            throw new InvalidOperationException("Twitch authorization changed; reconnect the game.");
        return access;
    }
}
