using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;

namespace RGVMonitor.Core.Overlay;

/// Servidor local para las fuentes de navegador de OBS.
///   GET /            → configurador con vista previa y las URLs de cada widget
///   GET /overlay     → el overlay (?w=score|session|mvp|nemesis|all, &demo=1)
///   GET /state       → instantánea JSON actual
///   GET, POST /config → opciones guardadas (OverlayOptions)
///   GET /cover       → carátula de la canción que suena
///   GET /ws          → WebSocket que empuja la instantánea en cada cambio, y
///                      {"config":…} cuando cambian las opciones
/// Solo escucha en localhost y rechaza WebSockets abiertos desde otras webs, para que
/// una página cualquiera del navegador no pueda leer los datos de la partida.
public sealed class OverlayServer : IDisposable
{
    public const int DefaultPort = 7350;
    private const int MaxConfigBytes = 8 * 1024;
    private const string OptionsMark = "/*RGV_OPTIONS*/null";

    private readonly OverlayHub _hub;
    private readonly ConcurrentDictionary<Guid, Client> _clients = new();
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private readonly OverlaySettings _settings;
    private readonly object _optionsGate = new();
    private OverlayOptions _published;
    private string? _page, _setupPage;

    public OverlayServer(OverlayHub hub, int port = DefaultPort, OverlaySettings? settings = null)
    {
        _hub = hub;
        Port = port;
        _settings = settings ?? new OverlaySettings();
        _published = _settings.LoadOptions();
    }

    public int Port { get; }
    public string BaseUrl => $"http://localhost:{Port}/";
    public bool IsRunning => _listener?.IsListening == true;
    public int ClientCount => _clients.Count;

    /// Opciones cambiadas desde el configurador (llega desde un hilo del servidor).
    public event Action<OverlayOptions>? OptionsChanged;

    /// Avisa a los overlays abiertos si las opciones guardadas ya no son las que tienen.
    public void PublishOptions()
    {
        OverlayOptions options;
        lock (_optionsGate)
        {
            options = _settings.LoadOptions();
            if (options == _published) return;
            _published = options;
        }
        Broadcast($"{{\"config\":{options.ToJson()}}}");
    }

    /// Lanza si el puerto está ocupado; el llamador lo muestra al usuario.
    public void Start()
    {
        if (IsRunning) return;
        _page ??= LoadPage("overlay.html");
        _setupPage ??= LoadPage("setup.html");
        var listener = new HttpListener();
        listener.Prefixes.Add(BaseUrl);
        listener.Start();
        _listener = listener;
        _cts = new CancellationTokenSource();
        _hub.Changed += Broadcast;
        _hub.ViewerCount = () => _clients.Count;
        _ = AcceptLoopAsync(listener, _cts.Token);
    }

    public void Stop()
    {
        _hub.Changed -= Broadcast;
        _cts?.Cancel();
        foreach (var client in _clients.Values) client.Abort();
        _clients.Clear();
        try { _listener?.Close(); } catch { }
        _listener = null;
    }

    public void Dispose() => Stop();

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync(); }
            catch { break; } // listener cerrado
            _ = HandleAsync(context, ct);
        }
    }

    private async Task HandleAsync(HttpListenerContext context, CancellationToken ct)
    {
        try
        {
            var path = context.Request.Url?.AbsolutePath.TrimEnd('/') ?? "";
            switch (path)
            {
                case "/ws" when context.Request.IsWebSocketRequest:
                    if (!IsAllowedOrigin(context.Request.Headers["Origin"]))
                    {
                        context.Response.StatusCode = 403;
                        context.Response.Close();
                        return;
                    }
                    await ServeSocketAsync(context, ct);
                    return;
                case "/state":
                    await WriteAsync(context, _hub.Snapshot(), "application/json");
                    return;
                case "/cover":
                    if (_hub.MusicCover is { } cover)
                        await WriteAsync(context, cover, cover[0] == 0x89 ? "image/png" : "image/jpeg");
                    else Reject(context, 404);
                    return;
                case "/config" when context.Request.HttpMethod == "POST":
                    await SaveConfigAsync(context);
                    return;
                case "/config":
                    await WriteAsync(context, _settings.LoadOptions().ToJson(), "application/json");
                    return;
                case "":
                    await WriteAsync(context, WithOptions(_setupPage!), "text/html");
                    return;
                case "/overlay":
                    await WriteAsync(context, WithOptions(_page!), "text/html");
                    return;
                default:
                    context.Response.StatusCode = 404;
                    context.Response.Close();
                    return;
            }
        }
        catch
        {
            try { context.Response.Abort(); } catch { }
        }
    }

    private string WithOptions(string page) => page.Replace(OptionsMark, _settings.LoadOptions().ToJson());

    /// Aquí el Origin es obligatorio (el navegador siempre lo manda en un POST): otra web
    /// no puede cambiar los overlays.
    private async Task SaveConfigAsync(HttpListenerContext context)
    {
        var request = context.Request;
        var origin = request.Headers["Origin"];
        if (string.IsNullOrEmpty(origin) || !IsAllowedOrigin(origin))
        {
            Reject(context, 403);
            return;
        }
        if (request.ContentLength64 is < 0 or > MaxConfigBytes)
        {
            Reject(context, 413);
            return;
        }

        using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
        if (OverlayOptions.Parse(await reader.ReadToEndAsync()) is not { } options)
        {
            Reject(context, 400);
            return;
        }

        try { _settings.SaveOptions(options); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Reject(context, 500);
            return;
        }
        PublishOptions();
        OptionsChanged?.Invoke(options);
        await WriteAsync(context, options.ToJson(), "application/json");
    }

    private static void Reject(HttpListenerContext context, int status)
    {
        context.Response.StatusCode = status;
        context.Response.Close();
    }

    /// OBS carga la página desde este mismo servidor, así que su Origin es localhost.
    /// Sin Origin (clientes que no son navegador) también se permite.
    internal bool IsAllowedOrigin(string? origin) =>
        string.IsNullOrEmpty(origin) ||
        origin.Equals($"http://localhost:{Port}", StringComparison.OrdinalIgnoreCase) ||
        origin.Equals($"http://127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase);

    private async Task ServeSocketAsync(HttpListenerContext context, CancellationToken ct)
    {
        var wsContext = await context.AcceptWebSocketAsync(null);
        var client = new Client(wsContext.WebSocket);
        var id = Guid.NewGuid();
        _clients[id] = client;
        try
        {
            await client.SendAsync(_hub.Snapshot());
            // No esperamos mensajes: solo leemos para enterarnos de cuándo se cierra.
            var buffer = new byte[256];
            while (!ct.IsCancellationRequested && client.Socket.State == WebSocketState.Open)
            {
                var result = await client.Socket.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close) break;
            }
        }
        catch { /* desconexión: OBS recarga la fuente o se cierra */ }
        finally
        {
            _clients.TryRemove(id, out _);
            client.Abort();
        }
    }

    private void Broadcast(string json)
    {
        foreach (var (id, client) in _clients)
            _ = SendOrDropAsync(id, client, json);
    }

    private async Task SendOrDropAsync(Guid id, Client client, string json)
    {
        try { await client.SendAsync(json); }
        catch
        {
            _clients.TryRemove(id, out _);
            client.Abort();
        }
    }

    private static Task WriteAsync(HttpListenerContext context, string body, string type)
        => WriteAsync(context, Encoding.UTF8.GetBytes(body), $"{type}; charset=utf-8");

    private static async Task WriteAsync(HttpListenerContext context, byte[] bytes, string type)
    {
        context.Response.ContentType = type;
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
        context.Response.Close();
    }

    private static string LoadPage(string name)
    {
        using var stream = typeof(OverlayServer).Assembly
            .GetManifestResourceStream($"RGVMonitor.Core.Overlay.{name}")
            ?? throw new InvalidOperationException($"No se encontró {name} integrado.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// Un WebSocket no admite dos envíos a la vez: cada cliente serializa los suyos.
    private sealed class Client
    {
        private readonly SemaphoreSlim _sendLock = new(1, 1);

        public Client(WebSocket socket) => Socket = socket;

        public WebSocket Socket { get; }

        public async Task SendAsync(string json)
        {
            await _sendLock.WaitAsync();
            try
            {
                if (Socket.State != WebSocketState.Open) return;
                await Socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true,
                                       CancellationToken.None);
            }
            finally { _sendLock.Release(); }
        }

        public void Abort()
        {
            try { Socket.Abort(); } catch { }
        }
    }
}
