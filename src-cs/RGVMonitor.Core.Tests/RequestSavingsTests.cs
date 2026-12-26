using System.Net;
using RGVMonitor.Core;
using RGVMonitor.Core.Api;
using RGVMonitor.Core.Auth;
using RGVMonitor.Core.Content;
using RGVMonitor.Core.Models;
using RGVMonitor.Core.Services;
using RGVMonitor.Core.Tests.Api;
using RGVMonitor.Core.Tests.Services;
using Xunit;

namespace RGVMonitor.Core.Tests;

/// Que no se vuelva a pedir a Riot lo que ya se tiene.
public class RequestSavingsTests
{
    private const string Mmr = """
    {"QueueSkills":{"competitive":{"SeasonalInfoBySeasonID":{
      "s1":{"CompetitiveTier":18,"RankedRating":45,"NumberOfGames":40}}}}}
    """;
    private const string Details = """{"players":[{"subject":"p1","teamId":"Blue","stats":{"kills":20,"deaths":10}}]}""";
    private const string RiotDown = """{"httpStatus":500,"errorCode":"INTERNAL_ERROR","message":"x"}""";

    private static FakeValorantApiClient Api(string mmr = Mmr) => new FakeValorantApiClient()
        .When("/pregame/v1/players/", """{"MatchID":"m1"}""")
        .When("/pregame/v1/matches/m1", """{"AllyTeam":{"TeamID":"Blue","Players":[{"Subject":"p1","CharacterID":"a","PlayerIdentity":{"AccountLevel":1,"Incognito":false}}]}}""")
        .When("/core-game/v1/players/", """{"MatchID":"m1"}""")
        .When("/core-game/v1/matches/m1/loadouts", """{"Loadouts":[{"Subject":"p1","Loadout":{"Items":{}}}]}""")
        .When("/core-game/v1/matches/m1", """{"Players":[{"Subject":"p1","TeamID":"Blue","CharacterID":"a","PlayerIdentity":{"AccountLevel":1,"Incognito":false}}]}""")
        .When("/name-service/v2/players", """[{"Subject":"p1","GameName":"Alice","TagLine":"EUW"}]""")
        .When("competitiveupdates", """{"Matches":[{"MatchID":"old"}]}""")
        .When("/match-details/v1/matches/", Details)
        .When("/mmr/v1/players/", mmr);

    private static MatchOrchestrator Orch(FakeValorantApiClient api) => new(
        new CoregameService(api), new PregameService(api), new NamesService(api),
        new RankService(api, Array.Empty<string>()), new StatsService(api), seasonId: "s1");

    private static int PerPlayerCalls(FakeValorantApiClient api)
        => api.Calls.Count(c => c.Contains("/mmr/") || c.Contains("/match-details/"));

    [Fact]
    public async Task FromPregameToIngame_PlayersAreFetchedOnce()
    {
        var api = Api();
        var orch = Orch(api);

        var (_, _, pregameId) = await orch.BuildAsync("PREGAME", "p1");
        Assert.Equal(3, PerPlayerCalls(api));
        await orch.BuildAsync("INGAME", "p1");
        var (players, _, _) = await orch.BuildAsync("INGAME", "p1");

        Assert.Equal(3, PerPlayerCalls(api));
        Assert.Equal("m1", pregameId);
        Assert.Equal(18, players[0].Rank.Tier);
        Assert.Equal(2.0, players[0].Stats.Kd);
    }

    [Fact]
    public async Task BackInMenus_CacheIsDropped()
    {
        var api = Api();
        var orch = Orch(api);

        await orch.BuildAsync("INGAME", "p1");
        await orch.BuildAsync("MENUS", "p1");
        await orch.BuildAsync("INGAME", "p1");

        Assert.Equal(6, PerPlayerCalls(api));
    }

    [Fact]
    public async Task FailedRank_IsNotCached_AndIsAskedAgain()
    {
        var api = Api(mmr: RiotDown);
        var orch = Orch(api);

        var (players, _, _) = await orch.BuildAsync("INGAME", "p1");
        await orch.BuildAsync("INGAME", "p1");

        Assert.Equal(0, players[0].Rank.Tier); // se ve igual que antes: sin rango
        Assert.Equal(2, api.Calls.Count(c => c == "/mmr/v1/players/p1"));
        Assert.Equal(1, api.Calls.Count(c => c.Contains("competitiveupdates")));
    }

    [Fact]
    public async Task LastMatch_DetailsAreDownloadedOnce()
    {
        var api = Api();
        var svc = new MatchNamesService(api);

        await svc.GetLastMatchResultAsync("p1");
        var second = await svc.GetLastMatchResultAsync("p1");

        Assert.Equal("old", second!.MatchId);
        Assert.Equal(20, second.Players[0].Kills);
        Assert.Equal(1, api.Calls.Count(c => c.Contains("/match-details/")));
        Assert.Equal(2, api.Calls.Count(c => c.Contains("competitiveupdates"))); // sigue viendo si hay otra más nueva
    }

    [Fact]
    public async Task Loadouts_AreTheOnlyRequest_WhenTheMatchIsKnown()
    {
        var api = Api();
        var (players, _, id) = await Orch(api).BuildAsync("INGAME", "p1");
        api.Calls.Clear();

        var skins = new SkinsService(new CoregameService(api), new PregameService(api), new NamesService(api),
                                     new LoadoutService(api), ContentWithoutNetwork());
        var rows = await skins.BuildAsync("p1", new KnownMatch(id!, false, players));

        Assert.Equal(new[] { "/core-game/v1/matches/m1/loadouts" }, api.Calls);
        Assert.Equal("Alice#EUW", rows.Single().Name);
        Assert.True(rows.Single().IsAlly);
    }

    // Catálogos vacíos ya cargados, para que la prueba no salga a internet.
    private static ValApiContent ContentWithoutNetwork()
    {
        var content = new ValApiContent();
        const System.Reflection.BindingFlags field =
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        typeof(ValApiContent).GetField("_skins", field)!.SetValue(content, new Dictionary<string, SkinInfo>());
        typeof(ValApiContent).GetField("_agents", field)!.SetValue(content, new Dictionary<string, AgentInfo>());
        return content;
    }
}

public class RateLimitTests
{
    private static AuthContext Ctx() => new("p", "a", "e", "v", new RegionInfo("eu", "eu-1", "eu"));

    private static HttpResponseMessage Limited(int seconds)
    {
        var resp = StubHttpMessageHandler.Json((HttpStatusCode)429, "rate limited");
        resp.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        return resp;
    }

    [Fact]
    public async Task RetryAfter_IsRespected()
    {
        var stub = new StubHttpMessageHandler(Limited(1), StubHttpMessageHandler.Json(HttpStatusCode.OK, "{}"));
        var client = new ValorantApiClient(new HttpClient(stub), Ctx(), retryDelay: TimeSpan.Zero);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        await client.FetchPdAsync("/x");

        Assert.True(clock.ElapsedMilliseconds >= 900, $"esperó {clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task LongRetryAfter_FailsWithoutInsisting()
    {
        var stub = new StubHttpMessageHandler(Limited(120));
        var client = new ValorantApiClient(new HttpClient(stub), Ctx(), retryDelay: TimeSpan.Zero);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.FetchPdAsync("/x"));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.FetchPdAsync("/y"));

        Assert.Single(stub.RequestedUrls);
    }

    [Fact]
    public async Task Burst_IsLimitedToEightAtOnce()
    {
        var handler = new SlowHandler();
        var client = new ValorantApiClient(new HttpClient(handler), Ctx());

        await Task.WhenAll(Enumerable.Range(0, 30).Select(i => client.FetchPdAsync($"/{i}")));

        Assert.Equal(30, handler.Total);
        Assert.Equal(8, handler.Peak);
    }

    private sealed class SlowHandler : HttpMessageHandler
    {
        private readonly object _gate = new();
        private int _now;
        public int Peak { get; private set; }
        public int Total { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (_gate) { Total++; Peak = Math.Max(Peak, ++_now); }
            await Task.Delay(40, ct);
            lock (_gate) _now--;
            return StubHttpMessageHandler.Json(HttpStatusCode.OK, "{}");
        }
    }
}

public class SessionLogTests
{
    [Fact]
    public void ParseSession_ReadsBothAndStopsEarly()
    {
        var reader = new StringReader("""
            LogShooter: CI server version: release-11.0
            [info] https://pd.eu.a.pvp.net/account-xp/v1/players/abc
            [info] https://glz-eu-1.eu.a.pvp.net/x
            resto del log
            """);

        var (region, version) = LogParser.ParseSession(reader);

        Assert.Equal("release-11.0", version);
        Assert.Equal(new RegionInfo("eu", "eu-1", "eu"), region);
        Assert.Equal("resto del log", reader.ReadLine()); // no siguió leyendo
    }

    [Fact]
    public void ParseSession_IncompleteLog_Throws()
        => Assert.Throws<InvalidOperationException>(() => LogParser.ParseSession(new StringReader("nada")));
}

public class HistoryConcurrencyTests
{
    [Fact]
    public async Task ParallelRecords_FromSeveralInstances_LoseNothing()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "stats.json");
            await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() =>
                new RecentPlayersStore(path).Record(new[] { ("p1", "Alice#EUW", 18, 45, true, "Jett") }, $"m{i}"))));

            Assert.Equal(20, new RecentPlayersStore(path).Load().Single().TimesSeen);
        }
        finally { dir.Delete(recursive: true); }
    }
}
