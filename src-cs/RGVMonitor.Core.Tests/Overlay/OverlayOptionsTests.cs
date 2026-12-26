using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using RGVMonitor.Core.Overlay;
using RGVMonitor.Core.Services;
using RGVMonitor.Core.Tests.Services;

namespace RGVMonitor.Core.Tests.Overlay;

public class OverlayOptionsTests : IDisposable
{
    private const int TestPort = 7398;
    private readonly string _dir = Directory.CreateTempSubdirectory("rgv-overlay").FullName;
    private OverlaySettings Settings() => new(Path.Combine(_dir, "overlays.txt"));

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void OutOfRangeValues_AreCleaned()
    {
        var o = OverlayOptions.Parse("""
        {"hide":"chat, nope,queue","scale":9,"nemrounds":-4,"names":"x","twitch":"@Mi_Canal ","chatmax":99,"goal":null}
        """)!;

        Assert.Equal("queue,chat", o.Hide);
        Assert.Equal(1.3, o.Scale);
        Assert.Equal(0, o.NemRounds);
        Assert.Equal("short", o.Names);
        Assert.Equal("mi_canal", o.Twitch);
        Assert.Equal(8, o.ChatMax);
        Assert.Equal("", o.Goal);
        Assert.Null(OverlayOptions.Parse("no es json"));
    }

    [Fact]
    public void Options_SurviveRestart_AndShareTheChannelWithTheApp()
    {
        Settings().SaveOptions(new OverlayOptions { NemRounds = 5, Twitch = "uno" });
        Assert.Equal(5, Settings().LoadOptions().NemRounds);
        Assert.Equal("uno", Settings().LoadTwitchChannel());

        Settings().SaveTwitchChannel("dos");
        Assert.Equal("dos", Settings().LoadOptions().Twitch);
    }

    [Fact]
    public async Task SavingConfig_ReachesOpenOverlays_ButNotFromOtherSites()
    {
        var hub = new OverlayHub();
        using var server = new OverlayServer(hub, TestPort, Settings());
        server.Start();
        Assert.False(hub.HasViewers);
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://localhost:{TestPort}/ws"), CancellationToken.None);
        await ReceiveAsync(ws);
        Assert.True(hub.HasViewers);

        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync("https://evil.example", """{"nemrounds":9}"""));
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync(null, """{"nemrounds":9}"""));
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync($"http://localhost:{TestPort}", "{"));
        Assert.Equal(3, Settings().LoadOptions().NemRounds);

        Assert.Equal(HttpStatusCode.OK, await PostAsync($"http://localhost:{TestPort}", """{"nemrounds":7,"goal":"</script>"}"""));
        Assert.Contains("\"nemrounds\":7", await ReceiveAsync(ws));

        using var http = new HttpClient();
        foreach (var path in new[] { "", "overlay?w=all" })
        {
            var page = await http.GetStringAsync(server.BaseUrl + path);
            Assert.Contains("\"nemrounds\":7", page);
            Assert.DoesNotContain("RGV_OPTIONS", page);
            Assert.DoesNotContain("\"goal\":\"</script>", page);
        }
    }

    [Theory]
    [InlineData("Alice", 1)] // con todos los nombres, los detalles se bajan una sola vez
    [InlineData("", 2)]      // si falta alguno, Riot puede publicarlo después
    public async Task MatchDetails_AreReusedOnlyWhenComplete(string gameName, int downloads)
    {
        var api = new FakeValorantApiClient()
            .When("competitiveupdates", """{"Matches":[{"MatchID":"m1"}]}""")
            .When("/match-details/v1/matches/m1",
                $$"""{"players":[{"subject":"p1","teamId":"Blue","gameName":"{{gameName}}","tagLine":"EUW"}]}""");
        var matches = new MatchNamesService(api);

        await matches.GetLastMatchResultAsync("p1");
        Assert.Single(await matches.GetMatchAsync("m1", "p1"));

        Assert.Equal(downloads, api.Calls.Count(c => c.Contains("/match-details/")));
    }

    [Theory]
    [InlineData("auto", "Brave", "Un álbum", false, true)]
    [InlineData("auto", "Brave", "", true, false)]                  // vídeo de YouTube
    [InlineData("auto", "msedgewebview2.exe", "", true, true)]      // RG Tools
    [InlineData("auto", "msedgewebview2.exe", "", false, false)]    // otra app con WebView2
    [InlineData("rgtools", "Brave", "Un álbum", true, false)]
    [InlineData("rgtools", "com.xraul.musicrg", "", false, true)]
    [InlineData("off", "com.xraul.musicrg", "Un álbum", true, false)]
    public void OnlyMusicReachesTheStream(string mode, string app, string album, bool rgTools, bool shown)
        => Assert.Equal(shown, MusicFilter.IsAllowed(mode, app, album, rgTools));

    [Fact]
    public async Task Music_IsSentWithItsCover_AndSmallDriftIsIgnored()
    {
        var hub = new OverlayHub();
        using var server = new OverlayServer(hub, TestPort, Settings());
        server.Start();
        using var http = new HttpClient();
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(server.BaseUrl + "cover")).StatusCode);

        var updates = 0;
        hub.Changed += _ => updates++;
        var cover = new byte[] { 0x89, 1, 2 };
        var song = new NowPlaying("Tema", "Artista", DateTimeOffset.UtcNow, TimeSpan.FromMinutes(3));
        hub.SetMusic(song, cover);
        hub.SetMusic(song with { StartedAt = song.StartedAt.AddMilliseconds(400) }, cover);
        Assert.Equal(1, updates);
        Assert.Equal(cover, await http.GetByteArrayAsync(server.BaseUrl + "cover"));

        hub.SetMusic(song with { StartedAt = song.StartedAt.AddSeconds(-30) }, cover); // salto en la canción
        hub.SetMusic(null, null);
        Assert.Equal(3, updates);
        Assert.Contains("\"music\":null", hub.Snapshot());
    }

    private static async Task<HttpStatusCode> PostAsync(string? origin, string json)
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://localhost:{TestPort}/config")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (origin is not null) request.Headers.Add("Origin", origin);
        using var response = await http.SendAsync(request);
        return response.StatusCode;
    }

    private static async Task<string> ReceiveAsync(ClientWebSocket ws)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[16 * 1024];
        var result = await ws.ReceiveAsync(buffer, cts.Token);
        return Encoding.UTF8.GetString(buffer, 0, result.Count);
    }
}
