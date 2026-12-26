using System.Net;
using System.Net.Sockets;
using RGVMonitor.Core.Api;
using Xunit;

namespace RGVMonitor.Core.Tests.Api;

public class InsecureHttpClientFactoryTests
{
    [Fact]
    public void CreateHandler_AcceptsAnyServerCertificate()
    {
        var handler = InsecureHttpClientFactory.CreateHandler();

        Assert.NotNull(handler.SslOptions.RemoteCertificateValidationCallback);
        var result = handler.SslOptions.RemoteCertificateValidationCallback!(
            null!, null, null, System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors);
        Assert.True(result);
    }

    [Fact]
    public void CreateHandler_UsesFastConnect()
    {
        var handler = InsecureHttpClientFactory.CreateHandler();
        Assert.NotNull(handler.ConnectCallback);
    }

    [Fact]
    public void CreateHandler_AcceptsCompressedResponses()
        => Assert.Equal(DecompressionMethods.All, InsecureHttpClientFactory.CreateHandler().AutomaticDecompression);
}

public class FastConnectTests
{
    [Fact]
    public void Order_PutsIpv4BeforeIpv6_KeepingDnsOrderWithinFamily()
    {
        var v6a = IPAddress.Parse("2606:4700:3035::ac43:8df5");
        var v6b = IPAddress.Parse("2606:4700:3031::6815:3932");
        var v4a = IPAddress.Parse("104.21.57.50");
        var v4b = IPAddress.Parse("172.67.141.245");

        var ordered = FastConnect.Order(new[] { v6a, v6b, v4a, v4b }).ToList();

        Assert.Equal(new[] { v4a, v4b, v6a, v6b }, ordered);
    }

    [Fact]
    public async Task Client_ReachesLocalServer()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            var buffer = new byte[4096];
            _ = await stream.ReadAsync(buffer);
            var body = "ok";
            var response = $"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(response));
        });

        using var http = new HttpClient(FastConnect.CreateHandler());
        var text = await http.GetStringAsync($"http://127.0.0.1:{port}/");

        Assert.Equal("ok", text);
        await server;
        listener.Stop();
    }
}
