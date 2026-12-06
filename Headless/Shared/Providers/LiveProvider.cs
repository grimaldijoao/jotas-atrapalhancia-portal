using System.Collections.Specialized;

namespace Headless.Shared.Providers;

public readonly record struct LiveChannel(string Provider, string Id);
public enum LiveEventKind { Chat, Reward, Bits }
public sealed record LiveEvent(LiveChannel Channel, string MessageId, DateTimeOffset OccurredAt,
    LiveEventKind Kind, string Viewer, string? Text = null, string? RewardId = null, int Bits = 0);
public sealed record WebhookResult(int Status, LiveEvent? Event = null, string? Challenge = null);
public sealed record GameTriggers(IReadOnlyDictionary<string, string> Chat,
    IReadOnlyDictionary<string, string> Rewards, string? BitsEffect, int MinimumBits)
{
    public string? Resolve(LiveEvent evt) => evt.Kind switch
    {
        LiveEventKind.Chat when evt.Text is not null => Chat.GetValueOrDefault(evt.Text.Trim()),
        LiveEventKind.Reward when evt.RewardId is not null => Rewards.GetValueOrDefault(evt.RewardId),
        LiveEventKind.Bits when evt.Bits >= MinimumBits => BitsEffect,
        _ => null
    };
}

public sealed record LiveGameBinding(LiveChannel Channel,
    Func<string, CancellationToken, Task<GameTriggers>> PrepareAsync);

public interface ILiveProvider
{
    string Id { get; }
    WebhookResult ReadWebhook(NameValueCollection headers, byte[] body, DateTimeOffset now);
}
