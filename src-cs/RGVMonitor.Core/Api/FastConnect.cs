using System.Net;
using System.Net.Sockets;

namespace RGVMonitor.Core.Api;

/// Conexión TCP para HttpClient que no se queda colgada con un IPv6 roto.
///
/// .NET prueba las direcciones del DNS en orden y espera ~21 s a que falle cada una.
/// valorant-api.com publica dos IPv6 además de las IPv4: en una red con IPv6 roto eso
/// eran ~42 s antes de llegar a la IPv4 (medido: los iconos tardaban 42 s en cargar).
/// Aquí se prueba IPv4 primero y cada dirección tiene un tiempo máximo corto.
public static class FastConnect
{
    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(3);

    public static SocketsHttpHandler CreateHandler() => new()
    {
        ConnectCallback = ConnectAsync,
        // El catálogo de skins baja de 3,6 MB a 0,4 MB.
        AutomaticDecompression = DecompressionMethods.All,
        // Renueva conexiones de vez en cuando por si cambian las IPs del DNS.
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    };

    public static async ValueTask<Stream> ConnectAsync(
        SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var endpoint = context.DnsEndPoint;
        var addresses = IPAddress.TryParse(endpoint.Host, out var literal)
            ? new[] { literal }
            : await Dns.GetHostAddressesAsync(endpoint.Host, ct).ConfigureAwait(false);

        Exception? last = null;
        foreach (var address in Order(addresses))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempt.CancelAfter(AttemptTimeout);
            try
            {
                await socket.ConnectAsync(address, endpoint.Port, attempt.Token).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Esta dirección no responde (o tardó demasiado): probamos la siguiente.
                socket.Dispose();
                last = ex;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw new HttpRequestException(
            $"No se pudo conectar a {endpoint.Host}:{endpoint.Port}.", last);
    }

    /// IPv4 antes que IPv6, conservando el orden del DNS dentro de cada familia.
    public static IEnumerable<IPAddress> Order(IEnumerable<IPAddress> addresses)
        => addresses.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1);
}
