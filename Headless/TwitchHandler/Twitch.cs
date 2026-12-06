using TwitchLib.Api;
using TwitchLib.Api.Helix.Models.ChannelPoints.CreateCustomReward;

namespace TwitchHandler;

// Keep the existing TwitchLib reward API, independent of the EventSub transport.
public sealed class Twitch(string clientId, string broadcasterId, string accessToken)
{
    private readonly TwitchAPI api = MakeApi(clientId, accessToken);

    private static TwitchAPI MakeApi(string clientId, string accessToken)
    {
        var api = new TwitchAPI();
        api.Settings.ClientId = clientId;
        api.Settings.AccessToken = accessToken;
        return api;
    }

    public async Task<IReadOnlyDictionary<string, string>> ReadManagedRewardsAsync()
    {
        var result = await api.Helix.ChannelPoints.GetCustomRewardAsync(broadcasterId, null, true, accessToken);
        return result.Data.ToDictionary(x => x.Id, x => x.Title, StringComparer.Ordinal);
    }

    public async Task<string> CreateRewardAsync(CreateCustomRewardsRequest request)
    {
        var result = await api.Helix.ChannelPoints.CreateCustomRewardsAsync(broadcasterId, request, accessToken);
        return result.Data.Single().Id;
    }

    public Task DeleteRewardAsync(string id) => api.Helix.ChannelPoints.DeleteCustomRewardAsync(broadcasterId, id);
}
