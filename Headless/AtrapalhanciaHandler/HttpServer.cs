using AtrapalhanciaDatabase;
using AtrapalhanciaDatabase.Tables;
using Headless.Shared;
using Headless.Shared.Interfaces;
using Headless.Shared.Utils;
using Newtonsoft.Json;
using System.Text.Json;
using System.Net;
using System.Text;
using AtrapalhanciaHandler;
using AtrapalhanciaWebSocket;
using Shared.Utils;
using Newtonsoft.Json.Linq;
using Headless.Shared.Providers;
using System.Collections.Concurrent;

namespace Headless.AtrapalhanciaHandler
{
    public class AtrapalhanciaFileUpdateBroadcaster
    {
        FileSystemWatcher watcher = new FileSystemWatcher();
        CancellationTokenSource? cancelTokenSource = null;

        public AtrapalhanciaFileUpdateBroadcaster()
        {

        }

        public void Watch()
        {
            if(!Directory.Exists(Environment.CurrentDirectory + "/Atrapalhancias"))
            {
                Directory.CreateDirectory(Environment.CurrentDirectory + "/Atrapalhancias");
            }

            watcher.Path = Environment.CurrentDirectory + "/Atrapalhancias";

            watcher.NotifyFilter = NotifyFilters.LastWrite;

            watcher.Filter = "*.dll";

            watcher.Changed += new FileSystemEventHandler(OnChanged);

            watcher.EnableRaisingEvents = true;
        }

        private void OnChanged(object sender, FileSystemEventArgs e)
        {
            if (e.ChangeType == WatcherChangeTypes.Changed)
            {
                Action reload = () =>
                {
                    //TODO mais de um service?
                    //Server.WebSocketServices["/channel/umjotas"].Sessions.Broadcast("reload"); //TODO mais de um user conectado no umjotas?
                };
                reload.Debounce(ref cancelTokenSource, 375);
            }
        }
    }

    public class HttpServer : IDisposable
    {
        private const string url = "http://+:8000/";
        private CancellationTokenSource CancellationToken = new CancellationTokenSource();

        private ITokenDecoder? TokenDecoder;
        private readonly bool localTesting;
        private HttpListener? listener;
        private WebSocketServer SocketServer;
        private readonly IReadOnlyDictionary<string, ILiveProvider> adapters;
        private readonly LiveEventRouter router;
        private readonly Func<string, LiveGameBinding?>? findBinding;
        private readonly string twitchClientId;
        private readonly string twitch_client_secret;
        private readonly ConcurrentDictionary<LiveChannel, byte> connecting = new();

        public HttpServer(ITokenDecoder? tokenDecoder, WebSocketServer socketServer,
            IReadOnlyDictionary<string, ILiveProvider> adapters, LiveEventRouter router,
            Func<string, LiveGameBinding?>? findBinding,
            string twitchClientId, string twitchClientSecret, bool localTesting = false)
        {
            this.localTesting = localTesting;
            TokenDecoder = localTesting ? null : tokenDecoder ?? throw new ArgumentNullException(nameof(tokenDecoder));
            twitch_client_secret = twitchClientSecret;
            this.twitchClientId = twitchClientId;
            SocketServer = socketServer;
            this.adapters = adapters;
            this.router = router;
            this.findBinding = findBinding;
        }

        private static byte[]? ReadWebhookBody(HttpListenerRequest req)
        {
            const int maxBytes = 64 * 1024;
            if (req.ContentLength64 > maxBytes) return null;
            using var time = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var body = new MemoryStream();
            var buffer = new byte[4096];
            while (true)
            {
                int read = req.InputStream.ReadAsync(buffer.AsMemory(), time.Token).AsTask().GetAwaiter().GetResult();
                if (read == 0) return body.ToArray();
                if (body.Length + read > maxBytes) return null;
                body.Write(buffer, 0, read);
            }
        }

        private void AddCORSHeaders(HttpListenerResponse resp)
        {
            resp.AddHeader("Access-Control-Allow-Origin", "*");
            resp.AddHeader("Access-Control-Allow-Methods", "GET, POST, OPTIONS");
            resp.AddHeader("Access-Control-Allow-Headers", "Content-Type");
        }

        private Dictionary<string,string> GetRequestBodyJSON(HttpListenerRequest request)
        {
            using (var reader = new StreamReader(request.InputStream, request.ContentEncoding))
            {
                var maybe = reader.ReadToEnd();
                return JsonConvert.DeserializeObject<Dictionary<string,string>>(maybe)!;
            }
        }

        private byte[] GetJSON(object json)
        {
            return System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(json);
        }

        private byte[] Ok()
        {
            return GetJSON(new { success = true });
        }

        private byte[] NotFound()
        {
            return GetJSON(new { error = "Rota não encontrada." });
        }

        private byte[] AtrapalhanciaNotFound()
        {
            return GetJSON(new { error = "Atrapalhancia não encontrada." });
        }

        private void RespondJSON(ref HttpListenerResponse resp, byte[] json, HttpStatusCode statusCode = HttpStatusCode.OK)
        {
            AddCORSHeaders(resp);
            resp.StatusCode = (int)statusCode;
            resp.ContentType = "application/json; charset=utf-8";
            resp.ContentLength64 = json.Length;
            resp.OutputStream.WriteAsync(json, 0, json.Length).GetAwaiter().GetResult();
            resp.Close();
        }

        private void RespondPlainText(ref HttpListenerResponse resp, byte[] text, HttpStatusCode statusCode = HttpStatusCode.OK)
        {
            AddCORSHeaders(resp);
            resp.StatusCode = (int)statusCode;
            resp.ContentType = "text/plain; charset=utf-8";
            resp.ContentLength64 = text.Length;
            resp.OutputStream.WriteAsync(text, 0, text.Length).GetAwaiter().GetResult();
            resp.Close();
        }

        private Task HandleIncomingConnections()
        {
            bool runServer = true;

            while (runServer)
            {
                if (CancellationToken.IsCancellationRequested)
                {
                    return Task.FromCanceled(CancellationToken.Token);
                }

                HttpListenerContext ctx = listener.GetContextAsync().GetAwaiter().GetResult();

                var bannedHosts = new string[] { "agenciakom.com" };

                new Task(() =>
                {
                    HttpListenerRequest req = ctx.Request;
                    HttpListenerResponse resp = ctx.Response;

                    try
                    {
                    foreach(var bannedHost in bannedHosts)
                    {
                        if(req.Url.ToString().Contains(bannedHost, StringComparison.OrdinalIgnoreCase))
                        {
                            resp.StatusCode = 403;
                            resp.Close();
                            return;
                        }
                    }

                    if (localTesting)
                    {
                        string path = req.Url!.AbsolutePath;
                        if (req.RemoteEndPoint == null || !IPAddress.IsLoopback(req.RemoteEndPoint.Address) ||
                            req.HttpMethod != "GET" ||
                            !(path == "/health" || path.StartsWith("/hash/", StringComparison.Ordinal) ||
                              path.StartsWith("/atrapalhancia/", StringComparison.Ordinal) ||
                              path.StartsWith("/request-socket/", StringComparison.Ordinal)))
                        {
                            RespondJSON(ref resp, NotFound(), HttpStatusCode.NotFound);
                            return;
                        }
                        if (path == "/health")
                        {
                            RespondJSON(ref resp, GetJSON(new { status = "ok", mode = "local" }));
                            return;
                        }
                    }

                    //TODO frameworkify
                    if (req.HttpMethod == "OPTIONS")
                    {
                        AddCORSHeaders(resp);
                        resp.StatusCode = (int)HttpStatusCode.NoContent; // 204 No Content
                        resp.Close();
                        return;
                    }

                    if (req.HttpMethod == "POST" && adapters.TryGetValue(req.Url!.AbsolutePath.TrimEnd('/'), out var adapter))
                    {
                        var body = ReadWebhookBody(req);
                        if (body is null)
                        {
                            resp.StatusCode = 413;
                            resp.Close();
                            return;
                        }
                        var now = DateTimeOffset.UtcNow;
                        var result = adapter.ReadWebhook(req.Headers, body, now);
                        if (result.Challenge is not null)
                            RespondPlainText(ref resp, Encoding.UTF8.GetBytes(result.Challenge));
                        else
                        {
                            resp.StatusCode = result.Event is not null && !router.Offer(result.Event, now) ? 503 : result.Status;
                            resp.Close();
                        }
                        return;
                    }

                    if (req.HttpMethod == "GET" && req.Url.AbsolutePath.StartsWith("/hash"))
                    {
                        var atrapalhanciaUrlSplit = string.Join("", req.Url.AbsolutePath.Split("/hash").Skip(1)).Split('/').Skip(1);
                        if (atrapalhanciaUrlSplit.Count() != 1)
                        {
                            RespondJSON(ref resp, NotFound(), HttpStatusCode.NotFound);
                            return;
                        }

                        if(Hashes.AtrapalhanciaFilenames.TryGetValue(atrapalhanciaUrlSplit.ElementAt(0), out var fileName))
                        {
                            RespondJSON(ref resp, Encoding.UTF8.GetBytes(fileName));
                            return;
                        }

                        RespondJSON(ref resp, NotFound(), HttpStatusCode.NotFound);
                        return;
                    }

                    if (req.HttpMethod == "GET" && req.Url.AbsolutePath.StartsWith("/atrapalhancia"))
                    {
                        var atrapalhanciaUrlSplit = req.Url.AbsolutePath.Split("/atrapalhancia");
                        var atrapalhanciaName = atrapalhanciaUrlSplit[1];

                        if (!atrapalhanciaName.Contains('/'))
                        {
                            RespondJSON(ref resp, AtrapalhanciaNotFound(), HttpStatusCode.NotFound);
                            return;
                        }

                        atrapalhanciaName = atrapalhanciaName.Split('/')[1];
                        var filePath = Path.Combine(Environment.CurrentDirectory, "Atrapalhancias", $"{atrapalhanciaName}.dll");

                        if (atrapalhanciaName == "" || !File.Exists(filePath))
                        {
                            RespondJSON(ref resp, AtrapalhanciaNotFound(), HttpStatusCode.NotFound);
                            return;
                        }

                        resp.Headers.Add("Content-Disposition", $"inline; filename=\"{atrapalhanciaName}.dll\"");
                        resp.ContentType = "application/x-msdownload";
                        resp.ContentEncoding = Encoding.UTF8;

                        using (Stream source = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                        {
                            resp.ContentLength64 = source.Length;
                            byte[] buffer = new byte[2048];
                            int bytesRead;
                            while ((bytesRead = source.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                try
                                {
                                    resp.OutputStream.WriteAsync(buffer, 0, bytesRead).GetAwaiter().GetResult();
                                }
                                catch (HttpListenerException)
                                {
                                    break;
                                }
                            }
                        }

                        resp.Close();
                        return;

                    }

                    //if (req.HttpMethod == "GET" && req.Url.AbsolutePath.StartsWith("/currentscreenshot.png") && External.CurrentScreenshotPath != "")
                    //{
                    //    resp.ContentType = "image/png";
                    //    resp.ContentEncoding = Encoding.UTF8;
                    //    using (Stream source = new FileStream(External.CurrentScreenshotPath + "/current.png", FileMode.Open, FileAccess.Read, FileShare.Read))
                    //    {
                    //        resp.ContentLength64 = source.Length;
                    //        byte[] buffer = new byte[2048];
                    //        int bytesRead;
                    //        while ((bytesRead = source.Read(buffer, 0, buffer.Length)) > 0)
                    //        {
                    //            try
                    //            {
                    //                resp.OutputStream.WriteAsync(buffer, 0, bytesRead).GetAwaiter().GetResult();
                    //            }
                    //            catch (HttpListenerException)
                    //            {
                    //                break;
                    //            }
                    //        }
                    //    }
                    //    resp.Close();
                    //    return;
                    //}

                    if (req.HttpMethod == "GET" && req.Url.AbsolutePath.StartsWith("/request-socket/", StringComparison.Ordinal))
                    {
                        var id = req.Url.AbsolutePath["/request-socket/".Length..];
                        if (id.Length == 0 || id.Length > 64 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
                            (!localTesting && !Guid.TryParseExact(id, "D", out _) && !Guid.TryParseExact(id, "N", out _)))
                        {
                            RespondJSON(ref resp, NotFound(), HttpStatusCode.NotFound);
                            return;
                        }
                        var socket = new GameBehavior($"/channel/{id}");
                        socket.OnConnectionClosed += (_, _) => router.Unbind(socket);
                        if (!SocketServer.AddService(socket))
                        {
                            RespondJSON(ref resp, GetJSON(new { error = "Socket unavailable." }), HttpStatusCode.Conflict);
                            return;
                        }
                        RespondJSON(ref resp, Ok());
                        return;
                    }

                    if (req.HttpMethod == "POST" && req.Url.AbsolutePath.TrimEnd('/') == "/twitch/register")
                    {
                        var requestBody = GetRequestBodyJSON(req);
                        var claims = TokenDecoder!.DecodeToken(requestBody["token"]);

                        if (claims["user_id"] != null)
                        {
                            var twitchCode = requestBody["twitchToken"]?.ToString();

                            if (string.IsNullOrWhiteSpace(twitchCode))
                            {
                                RespondJSON(ref resp, GetJSON(new { error = "Missing Twitch code." }), HttpStatusCode.BadRequest);
                                return;
                            }

                            var clientId = twitchClientId;
                            var redirectUri = "https://atrapalhancias.com.br/login/emulator/";

                            using var client = new HttpClient();
                            var tokenRequest = new FormUrlEncodedContent(new Dictionary<string, string>
                            {
                                { "client_id", clientId },
                                { "client_secret", twitch_client_secret },
                                { "code", twitchCode },
                                { "grant_type", "authorization_code" },
                                { "redirect_uri", redirectUri }
                            });

                            HttpResponseMessage twitchResp;
                            try
                            {
                                twitchResp = client.PostAsync("https://id.twitch.tv/oauth2/token", tokenRequest).GetAwaiter().GetResult();
                            }
                            catch (HttpRequestException)
                            {
                                RespondJSON(ref resp, GetJSON(new { error = "Failed to reach Twitch." }), HttpStatusCode.InternalServerError);
                                return;
                            }

                            if (!twitchResp.IsSuccessStatusCode)
                            {
                                    RespondJSON(ref resp, GetJSON(new { error = "Twitch token exchange failed." }), HttpStatusCode.Unauthorized);
                                return;
                            }

                            var tokenJson = twitchResp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                            var tokenData = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object>>(tokenJson);

                            try
                            {
                                var request = new HttpRequestMessage(HttpMethod.Get, "https://api.twitch.tv/helix/users");
                                request.Headers.Add("Client-Id", twitchClientId);
                                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", tokenData["access_token"].ToString());
                                
                                twitchResp = client.SendAsync(request).GetAwaiter().GetResult();
                            }
                            catch (HttpRequestException)
                            {
                                RespondJSON(ref resp, GetJSON(new { error = "Failed to reach Twitch." }), HttpStatusCode.InternalServerError);
                                return;
                            }

                            if (!twitchResp.IsSuccessStatusCode)
                            {
                                RespondJSON(ref resp, GetJSON(new { error = "Twitch profile lookup failed." }), HttpStatusCode.Unauthorized);
                                return;
                            }
                            var userJSON = twitchResp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                            
                            using var doc = JsonDocument.Parse(userJSON);
                            var root = doc.RootElement;

                            string broadcaster_id = root.GetProperty("data")[0].GetProperty("id").GetString();
                            string login = root.GetProperty("data")[0].GetProperty("login").GetString();

                            var twitchRelation = TwitchRelation.Create(broadcaster_id, login, tokenData["access_token"].ToString(), tokenData["refresh_token"].ToString())
                                ?? throw new InvalidOperationException("Twitch relation was not saved.");
                            Broadcaster.Create(claims["user_id"], twitchRelation.Id, claims.GetValueOrDefault("email") ?? "");

                            RespondJSON(ref resp, Ok());
                            return;
                        }
                    }

                    if (req.HttpMethod == "POST" && req.Url.AbsolutePath.StartsWith("/connect/", StringComparison.Ordinal))
                    {
                        var parts = req.Url.AbsolutePath["/connect/".Length..].TrimEnd('/').Split('/');
                        if (parts.Length != 3 || !GameBehavior.IsGameName(parts[1]))
                        {
                            RespondJSON(ref resp, NotFound(), HttpStatusCode.NotFound);
                            return;
                        }

                        var requestBody = GetRequestBodyJSON(req);
                        var claims = TokenDecoder!.DecodeToken(requestBody["token"]);
                        var binding = findBinding?.Invoke(claims["user_id"]);
                        if (binding is null)
                        {
                            RespondJSON(ref resp, GetJSON(new { code = "twitch-login" }), HttpStatusCode.Unauthorized);
                            return;
                        }

                        // v2 clients may include a second identifier in their login redirect. Only a
                        // real offered game route may be claimed; never fall back to a shared IP.
                        var gameSocket = SocketServer.Find($"/channel/{parts[0]}") as GameBehavior;
                        var alternate = SocketServer.Find($"/channel/{parts[2]}") as GameBehavior;
                        var socket = gameSocket ?? alternate;
                        if (socket is null || (gameSocket is not null && alternate is not null && alternate != gameSocket) ||
                            !socket.TryClaim(parts[1]))
                        {
                            RespondJSON(ref resp, GetJSON(new { code = "session-not-found" }), HttpStatusCode.Conflict);
                            return;
                        }

                        var channel = binding.Channel;
                        if (!connecting.TryAdd(channel, 0))
                        {
                            socket.ReleaseClaim();
                            RespondJSON(ref resp, GetJSON(new { code = "channel-connecting" }), HttpStatusCode.Conflict);
                            return;
                        }

                        try
                        {
                            if (router.HasSession(channel))
                            {
                                socket.ReleaseClaim();
                                RespondJSON(ref resp, GetJSON(new { code = "channel-connected" }), HttpStatusCode.Conflict);
                                return;
                            }
                            using var time = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                            var triggers = binding.PrepareAsync(parts[1], time.Token).GetAwaiter().GetResult();
                            if (!ReferenceEquals(SocketServer.Find(socket.Route), socket)) throw new InvalidOperationException("Game disconnected.");
                            router.Bind(channel, socket, triggers);
                            socket.SendMessageAsync("authenticated").GetAwaiter().GetResult();
                            router.Activate(channel, socket);
                            RespondJSON(ref resp, Encoding.UTF8.GetBytes("Connected!"));
                        }
                        catch (Exception e)
                        {
                            router.Unbind(socket);
                            socket.ReleaseClaim();
                            Console.WriteLine($"Could not bind {channel.Provider} channel {channel.Id}: {e.GetType().Name}");
                            RespondJSON(ref resp, GetJSON(new { code = "twitch-setup-failed", error = "Confira os escopos da Twitch e o log do servidor." }), HttpStatusCode.BadGateway);
                        }
                        finally { connecting.TryRemove(channel, out _); }
                        return;
                    }

                    RespondJSON(ref resp, NotFound(), HttpStatusCode.NotFound);
                    return;

                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"HTTP request failed: {ex.GetType().Name}");
                        try { resp.StatusCode = ex is OperationCanceledException ? 408 : 400; resp.Close(); }
                        catch (Exception closeError) when (closeError is ObjectDisposedException or HttpListenerException) { }
                    }
                }).Start();
            }

            return Task.CompletedTask;
        }

        public void Dispose()
        {
            if(listener != null)
            {
                listener.Close();
            }

            CancellationToken.Cancel();
            listener = null;
        }

        public static void Run(ITokenDecoder? tokenDecoder, WebSocketServer socketServer,
            IReadOnlyDictionary<string, ILiveProvider> adapters, LiveEventRouter router,
            Func<string, LiveGameBinding?>? findBinding,
            string twitchClientId, string twitchClientSecret, bool localTesting = false)
        {
            using (HttpServer server = new HttpServer(tokenDecoder, socketServer, adapters, router,
                findBinding, twitchClientId, twitchClientSecret, localTesting))
            {
                server.listener = new HttpListener();
                string listenUrl = localTesting ? "http://127.0.0.1:18000/" : url;
                server.listener.Prefixes.Add(listenUrl);
                server.listener.Start();

                var fileUpdateBroadcaster = new AtrapalhanciaFileUpdateBroadcaster();
                fileUpdateBroadcaster.Watch();

                if (!localTesting) SQLite.Initialize();

                Console.WriteLine("Listening for http connections on {0}", listenUrl);

                Task listenTask = server.HandleIncomingConnections();

                Console.WriteLine("🧙 Portal aberto! 🧙");

                listenTask.GetAwaiter().GetResult();

                server.listener.Close();
            }
        }
    }
}
