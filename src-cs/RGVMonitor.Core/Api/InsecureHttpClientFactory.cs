namespace RGVMonitor.Core.Api;

public static class InsecureHttpClientFactory
{
    public static SocketsHttpHandler CreateHandler()
    {
        var handler = FastConnect.CreateHandler();
        // VALORANT expone un certificado local autofirmado; equivalente a verify=False.
        handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        return handler;
    }

    // Timeout corto: si el juego se cerró y el puerto local está muerto, queremos
    // fallar rápido (no colgar 100s, el default de HttpClient) para poder reconectar.
    public static HttpClient Create() => new(CreateHandler())
    {
        Timeout = TimeSpan.FromSeconds(10)
    };
}
