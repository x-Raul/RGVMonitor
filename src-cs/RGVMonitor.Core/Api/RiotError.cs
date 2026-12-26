using System.Text.Json;

namespace RGVMonitor.Core.Api;

/// Riot responde los errores como un JSON con `errorCode`. Sin esta comprobación un error
/// parece un jugador sin rango o sin partidas.
internal static class RiotError
{
    public static void ThrowIfError(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("errorCode", out var code))
            throw new HttpRequestException($"Riot respondió con un error: {code}");
    }
}
