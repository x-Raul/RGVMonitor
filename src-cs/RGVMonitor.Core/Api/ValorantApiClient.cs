using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using RGVMonitor.Core.Auth;

namespace RGVMonitor.Core.Api;

public class ValorantApiClient : IValorantApiClient
{
    private readonly HttpClient _http;
    private AuthContext _auth;
    private readonly TimeSpan _retryDelay;
    private const int MaxRetries = 3;

    /// Peticiones a la vez. Una partida pide unas 30 de golpe y Riot limita las ráfagas.
    private const int MaxConcurrent = 8;
    private readonly SemaphoreSlim _gate = new(MaxConcurrent, MaxConcurrent);

    /// Espera máxima ante un 429. Si Riot pide más, se falla ya en vez de dejar la app cargando.
    private static readonly TimeSpan MaxRateLimitWait = TimeSpan.FromSeconds(30);

    // Hasta cuándo no se debe pedir nada (Environment.TickCount64). Es común a todas las
    // peticiones: si una recibe un 429, las demás también esperan.
    private long _pausedUntil;

    /// Callback opcional para refrescar la auth ante BAD_CLAIMS (lo provee Fase 2).
    /// Es async para no bloquear nunca el hilo de UI (evita deadlocks sync-over-async).
    public Func<Task<AuthContext>>? RefreshAuth { get; set; }

    public ValorantApiClient(HttpClient http, AuthContext auth, TimeSpan? retryDelay = null)
    {
        _http = http;
        _auth = auth;
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(5);
    }

    public Task<string> FetchPdAsync(string endpoint, HttpMethod? method = null, string? jsonBody = null)
        => FetchAsync(_auth.Region.PdUrl + endpoint, method ?? HttpMethod.Get, jsonBody);

    public Task<string> FetchGlzAsync(string endpoint, HttpMethod? method = null)
        => FetchAsync(_auth.Region.GlzUrl + endpoint, method ?? HttpMethod.Get, null);

    public Task<string> FetchCustomAsync(string url, HttpMethod? method = null)
        => FetchAsync(url, method ?? HttpMethod.Get, null);

    private async Task<string> FetchAsync(string url, HttpMethod method, string? jsonBody)
    {
        for (var attempt = 0; attempt < MaxRetries; attempt++)
        {
            await EnterAsync(url).ConfigureAwait(false);
            string body;
            int status;
            try
            {
                (status, body) = await SendAsync(url, method, jsonBody).ConfigureAwait(false);
            }
            finally { _gate.Release(); }

            if (status == 429) continue; // EnterAsync espera lo que haya pedido Riot

            if (HasBadClaims(body) && RefreshAuth is not null)
            {
                _auth = await RefreshAuth().ConfigureAwait(false);
                continue;
            }

            return body;
        }

        throw new HttpRequestException($"Agotados los reintentos para {url}");
    }

    /// Espera a que acabe la pausa por 429 y ocupa un hueco de `_gate`.
    private async Task EnterAsync(string url)
    {
        while (true)
        {
            var wait = Interlocked.Read(ref _pausedUntil) - Environment.TickCount64;
            if (wait > MaxRateLimitWait.TotalMilliseconds)
                throw new HttpRequestException($"Riot limita las peticiones durante {wait / 1000} s ({url})");
            if (wait > 0)
            {
                await Task.Delay((int)wait).ConfigureAwait(false);
                continue;
            }

            await _gate.WaitAsync().ConfigureAwait(false);
            // Mientras esperaba el hueco, otra petición pudo recibir un 429.
            if (Interlocked.Read(ref _pausedUntil) <= Environment.TickCount64) return;
            _gate.Release();
        }
    }

    private void PauseFor(TimeSpan delay)
    {
        var until = Environment.TickCount64 + (long)Math.Ceiling(delay.TotalMilliseconds);
        long current;
        while ((current = Interlocked.Read(ref _pausedUntil)) < until &&
               Interlocked.CompareExchange(ref _pausedUntil, until, current) != current) { }
    }

    /// Lo que pide esperar la cabecera Retry-After (segundos o fecha); null si no viene.
    private static TimeSpan? RetryAfter(HttpResponseMessage resp)
    {
        var header = resp.Headers.RetryAfter;
        var delay = header?.Delta ?? header?.Date - DateTimeOffset.UtcNow;
        return delay > TimeSpan.Zero ? delay : null;
    }

    private async Task<(int Status, string Body)> SendAsync(string url, HttpMethod method, string? jsonBody)
    {
        var req = new HttpRequestMessage(method, url);
        if (jsonBody is not null)
            req.Content = new StringContent(jsonBody, System.Text.Encoding.UTF8, "application/json");
        foreach (var (k, v) in _auth.BuildHeaders())
        {
            if (k == "Authorization")
                req.Headers.Authorization = AuthenticationHeaderValue.Parse(v);
            else if (k == "User-Agent")
                req.Headers.UserAgent.ParseAdd(v);
            else
                req.Headers.TryAddWithoutValidation(k, v);
        }

        var t = StartupTrace.Start();
        using var resp = await _http.SendAsync(req).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        StartupTrace.End(t, $"riot {(int)resp.StatusCode} {StartupTrace.Short(url)}");

        if ((int)resp.StatusCode == 429)
            PauseFor(RetryAfter(resp) ?? _retryDelay);
        return ((int)resp.StatusCode, body);
    }

    private static bool HasBadClaims(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("errorCode", out var ec)
                   && ec.GetString() == "BAD_CLAIMS";
        }
        catch (JsonException) { return false; }
    }
}
