using AtrapalhanciaDatabase.Tables;
using Headless.AtrapalhanciaHandler;
using Headless.Shared;
using Headless.Shared.Providers;
using TwitchHandler;

namespace JotasAtrapalhanciaPortal;

internal static class Program
{
    private static string? Env(string name) => Environment.GetEnvironmentVariable(name)?.Trim();

    static void Main(string[] args)
    {
        bool local = args.Contains("--local", StringComparer.Ordinal);
        var sockets = new WebSocketServerManager();
        var router = new LiveEventRouter();
        var adapters = new Dictionary<string, ILiveProvider>(StringComparer.Ordinal);
        TwitchChannelSetup? twitch = null;
        var clientId = Env("ATRA_TWITCH_CLIENT_ID") ?? "fzrpx1kxpqk3cyklu4uhw9q0mpux2y";
        var clientSecret = "";
        if (!local)
        {
            clientSecret = Env("ATRA_TWITCH_CLIENT_SECRET") ?? File.ReadAllText("client_secret.txt").Trim();
            var secret = Env("ATRA_TWITCH_WEBHOOK_SECRET");
            var bot = Env("ATRA_TWITCH_BOT_ID");
            var url = Env("ATRA_TWITCH_CALLBACK") ?? "https://api.atrapalhancias.com.br/webhooks/twitch";
            if (secret is null || secret.Length is < 32 or > 100 || !secret.All(char.IsAscii) ||
                string.IsNullOrEmpty(bot) || !bot.All(char.IsAsciiDigit) || string.IsNullOrEmpty(clientSecret) ||
                !Uri.TryCreate(url, UriKind.Absolute, out var callback) || callback.Scheme != "https" ||
                callback.Port != 443 || callback.Query != "" || callback.Fragment != "" || callback.UserInfo != "" ||
                !(callback.AbsolutePath.TrimEnd('/') is "/twitch-reward-eventsub" or "/webhooks/twitch"))
                throw new InvalidOperationException("Configure ATRA_TWITCH_WEBHOOK_SECRET, ATRA_TWITCH_BOT_ID and the HTTPS Twitch callback.");

            var commands = (Env("ATRA_TWITCH_CHAT_COMMANDS") ?? "jump=jump")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(part => part.Split('=', 2, StringSplitOptions.TrimEntries))
                .ToDictionary(parts => parts[0], parts => parts.Length == 2 ? parts[1] :
                    throw new InvalidOperationException("ATRA_TWITCH_CHAT_COMMANDS must be command=effect pairs."), StringComparer.OrdinalIgnoreCase);
            int min = int.TryParse(Env("ATRA_TWITCH_MIN_BITS"), out int n) && n > 0 ? n : 100;
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var eventSub = new EventSub(http, clientId, clientSecret, secret, callback, bot);
            twitch = new(eventSub, http, clientId, clientSecret, commands, Env("ATRA_TWITCH_BITS_EFFECT"), min);
            adapters.Add(callback.AbsolutePath.TrimEnd('/'), new TwitchAdapter(secret, bot));
        }

        sockets.Initialize(local);
        LiveGameBinding? FindBinding(string portalUserId)
        {
            var relation = Broadcaster.GetInstance(portalUserId)?.TwitchRelation;
            if (relation?.AccessToken is null || twitch is null) return null;
            return new(new LiveChannel("twitch", relation.BroadcasterId),
                (game, ct) => twitch.PrepareAsync(relation, game, ct));
        }

        HttpServer.Run(local ? null : new FirebaseAuthHandler(), sockets.SocketServer, adapters, router,
            local ? null : FindBinding, clientId, clientSecret, local);
    }
}
