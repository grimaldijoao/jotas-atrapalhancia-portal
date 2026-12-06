using AtrapalhanciaWebSocket;

namespace Headless.AtrapalhanciaHandler;

public sealed class GameBehavior(string route) : BaseServiceBehavior(route)
{
    private string? game;
    private int claimed;
    private int closed;
    public bool IsClosed => Volatile.Read(ref closed) != 0;
    public event EventHandler? OnConnectionClosed;

    public bool TryClaim(string expectedGame) =>
        !IsClosed && string.Equals(Volatile.Read(ref game), expectedGame, StringComparison.Ordinal) &&
        Interlocked.CompareExchange(ref claimed, 1, 0) == 0;

    public void ReleaseClaim() => Interlocked.Exchange(ref claimed, 0);

    protected override void OnOpen() { }
    protected override void OnClose()
    {
        Interlocked.Exchange(ref closed, 1);
        OnConnectionClosed?.Invoke(this, EventArgs.Empty);
    }

    public static bool IsGameName(string name) => name.Length is > 0 and <= 80 &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    protected override void OnMessage(string message)
    {
        var args = message.Split('/');
        if (args.Length != 3 || args[0] != "game" || args[2] != "v2")
        {
            SendAsync("mismatch");
            return;
        }

        var name = args[1].EndsWith(".dll", StringComparison.Ordinal) ? args[1][..^4] : args[1];
        if (!IsGameName(name) || !File.Exists(Path.Combine("Atrapalhancias", name + ".dll")))
        {
            Close();
            return;
        }
        if (Interlocked.CompareExchange(ref game, name, null) is { } existing && existing != name)
        {
            Close();
            return;
        }
        SendAsync($"conectado/{Route.Split('/')[^1]}");
    }
}

public sealed class WebSocketServerManager
{
    public WebSocketServer SocketServer { get; private set; } = null!;
    public void Initialize(bool localTesting = false) => SocketServer = WebSocketServer.Listen(localTesting);
}
