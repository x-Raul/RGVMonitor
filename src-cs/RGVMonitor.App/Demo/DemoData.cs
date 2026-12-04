using RGVMonitor.Core;
using RGVMonitor.Core.Content;
using RGVMonitor.Core.Models;
using RGVMonitor.Core.Services;

namespace RGVMonitor.App.Demo;

/// Catálogos de valorant-api.com para el modo demo (agentes, iconos de rango, actos y
/// mapas). Si alguno no se pudo descargar queda vacío y las búsquedas por nombre
/// devuelven entradas sin imagen: la interfaz ya tolera iconos nulos.
public sealed class DemoCatalog
{
    private readonly List<string> _acts;

    public DemoCatalog(Dictionary<string, AgentInfo> agents, Dictionary<int, string> rankIcons,
                       Dictionary<string, string> seasons, Dictionary<string, MapInfo> maps)
    {
        Agents = agents;
        RankIcons = rankIcons;
        Seasons = seasons;
        Maps = maps;
        _acts = seasons.Values.ToList();
        IsComplete = agents.Count > 0 && rankIcons.Count > 0 && seasons.Count > 0 && maps.Count > 0;
    }

    /// agentUuid (minúsculas) → agente, como en la app real.
    public Dictionary<string, AgentInfo> Agents { get; }
    public Dictionary<int, string> RankIcons { get; }
    public Dictionary<string, string> Seasons { get; }
    /// mapUrl (minúsculas) → mapa, como en la app real.
    public Dictionary<string, MapInfo> Maps { get; }

    /// Se descargaron los cuatro catálogos (si no, se reintenta en la siguiente carga).
    public bool IsComplete { get; }

    /// Id del agente con ese nombre ("" si no hay agente). Sin catálogo se crea una
    /// entrada sin icono, para que al menos se vea el nombre.
    public string AgentId(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        foreach (var (id, info) in Agents)
            if (string.Equals(info.Name, name, StringComparison.OrdinalIgnoreCase)) return id;
        var fallback = $"demo-agent-{name.ToLowerInvariant()}";
        Agents[fallback] = new AgentInfo(name, "");
        return fallback;
    }

    /// mapUrl del mapa con ese nombre. Sin catálogo, una entrada sin imagen.
    public string MapId(string name)
    {
        foreach (var (id, info) in Maps)
            if (string.Equals(info.Name, name, StringComparison.OrdinalIgnoreCase)) return id;
        var fallback = $"demo-map-{name.ToLowerInvariant()}";
        Maps[fallback] = new MapInfo(name, "");
        return fallback;
    }

    /// Nombre del acto de hace `actsAgo` actos (p. ej. "V26 · ACT V"), o null.
    public string? Act(int actsAgo)
        => actsAgo >= 0 && actsAgo < _acts.Count ? _acts[_acts.Count - 1 - actsAgo] : null;
}

/// Un jugador de la partida en vivo inventada, con todo lo que pinta su fila.
public sealed record DemoLivePlayer(
    string Puuid, string Name, bool Ally, string Agent,
    int Tier, int Rr, int PeakTier, int? WinRate, int Games, double? Kd, int? Hs, int Level,
    string Vandal, string Phantom, string Sheriff)
{
    public bool IsSelf { get; init; }
    public bool IsParty { get; init; }
    /// En incógnito Riot no da el nombre: la fila muestra el último conocido, en gris.
    public bool Incognito { get; init; }
    public int PeakActsAgo { get; init; } = -1;
    /// Aviso "ya jugué con/contra este".
    public RecentPlayer? Seen { get; init; }

    public PlayerData ToPlayerData(DemoCatalog catalog) => new(
        Puuid, Incognito ? "" : Name, Ally ? DemoData.AllyTeam : DemoData.EnemyTeam,
        catalog.AgentId(Agent), Level, Incognito,
        new RankInfo(Tier, Rr, PeakTier, WinRate, Games), new PlayerStatsInfo(Kd, Hs));
}

/// Un jugador del historial para la búsqueda de Recientes.
public sealed record DemoRecentPlayer(string Name, int CurrentTier, IReadOnlyList<RecentEncounter> Encounters);

/// Datos inventados del modo demo. Los nombres de agentes, mapas y skins son reales y
/// sus imágenes se resuelven con los catálogos públicos de valorant-api.com (nada de
/// URLs fijas). Todo vive en memoria: no se lee ni se escribe en %APPDATA%.
public static class DemoData
{
    public const string SelfPuuid = "demo-nebula";
    public const string AllyTeam = "Blue";
    public const string EnemyTeam = "Red";

    private static readonly ValApiContent Api = new();
    private static Task<DemoCatalog>? _catalog;
    private static Task<Dictionary<string, SkinInfo>>? _skins;

    // ───────────── Catálogos (valorant-api.com) ─────────────

    /// Se descargan una vez; si alguno falló, la siguiente llamada lo reintenta.
    /// Se llama siempre desde el hilo de UI.
    public static Task<DemoCatalog> CatalogAsync()
    {
        if (_catalog is null || _catalog.IsFaulted ||
            (_catalog.IsCompletedSuccessfully && !_catalog.Result.IsComplete))
            _catalog = LoadCatalogAsync();
        return _catalog;
    }

    /// Skins indexadas por nombre ("Reaver Vandal"). El catálogo pesa varios MB: solo
    /// se pide al abrir Skins o al marcar quién va sin skin.
    public static Task<Dictionary<string, SkinInfo>> SkinsByNameAsync()
    {
        if (_skins is null || _skins.IsFaulted ||
            (_skins.IsCompletedSuccessfully && _skins.Result.Count == 0))
            _skins = LoadSkinsAsync();
        return _skins;
    }

    private static async Task<DemoCatalog> LoadCatalogAsync()
    {
        var timeout = TimeSpan.FromSeconds(12);
        var agents = Fetch(Api.GetAgentsAsync, timeout);
        var ranks = Fetch(Api.GetRankIconsAsync, timeout);
        var seasons = Fetch(Api.GetSeasonsAsync, timeout);
        var maps = Fetch(Api.GetMapsAsync, timeout);
        await Task.WhenAll(agents, ranks, seasons, maps);
        return new DemoCatalog(agents.Result, ranks.Result, seasons.Result, maps.Result);
    }

    private static async Task<Dictionary<string, SkinInfo>> LoadSkinsAsync()
    {
        var byName = new Dictionary<string, SkinInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var skin in (await Fetch(Api.GetSkinsAsync, TimeSpan.FromSeconds(25))).Values)
            byName.TryAdd(skin.Name, skin);
        return byName;
    }

    /// Copia del catálogo (para poder añadirle entradas de respaldo sin tocar la caché),
    /// o vacío si la descarga falla o tarda demasiado. El JSON se procesa fuera del
    /// hilo de UI.
    private static async Task<Dictionary<TKey, TValue>> Fetch<TKey, TValue>(
        Func<Task<Dictionary<TKey, TValue>>> load, TimeSpan timeout) where TKey : notnull
    {
        try { return new Dictionary<TKey, TValue>(await Task.Run(load).WaitAsync(timeout)); }
        catch { return new Dictionary<TKey, TValue>(); }
    }

    // ───────────── Pestaña Partida ─────────────

    /// Jugadores del estado pedido: ninguno en reposo/cola, los 5 aliados en selección
    /// y los 10 en partida (aliados primero). `lap` = vueltas completas al ciclo de
    /// Ctrl+Shift+D: en las pares estás a una victoria de subir; en las impares se ve la
    /// tarjeta de rango normal.
    public static List<DemoLivePlayer> LivePlayers(DemoState state, int lap)
    {
        if (state is not (DemoState.Pregame or DemoState.Ingame)) return new();

        var now = DateTimeOffset.Now;
        var players = new List<DemoLivePlayer>
        {
            // ── Aliados ──
            // Tú: Diamond 3 a 16 RR de subir (o a 53 en las vueltas impares).
            new(SelfPuuid, "Nébula#EUW", true, "Jett", 20, lap % 2 == 0 ? 84 : 47, 21, 56, 87, 1.18, 24, 214,
                "Reaver Vandal", "Oni Phantom", "Reaver Sheriff") { IsSelf = true, PeakActsAgo = 2 },
            // Tu party (2).
            new("demo-kovu", "Kovu#1337", true, "Omen", 19, 32, 20, 52, 64, 1.04, 21, 156,
                "Prime Vandal", "Glitchpop Phantom", "Ion Sheriff") { IsParty = true, PeakActsAgo = 1 },
            new("demo-lulu", "lulú#mid", true, "Killjoy", 17, 61, 18, 47, 41, 0.91, 18, 98,
                "Elderflame Vandal", "Standard Phantom", "Sakura Sheriff") { IsParty = true, PeakActsAgo = 4 },
            // Solo nota (sin etiqueta) y estadísticas buenas.
            new("demo-zarpazo", "Zarpazo#ESP", true, "Sova", 18, 12, 19, 58, 120, 1.31, 27, 302,
                "Kuronami Vandal", "Spectrum Phantom", "Protocol 781-A Sheriff") { PeakActsAgo = 3 },
            // Incógnito, conocido del historial: visto como aliado hace semanas.
            new("demo-sombra", "Sombra#TTV", true, "Skye", 15, 40, 17, 44, 33, 0.82, 14, 77,
                "Glitchpop Vandal", "Ion Phantom", "Standard Sheriff")
            {
                Incognito = true,
                PeakActsAgo = 5,
                Seen = new RecentPlayer("demo-sombra", "Sombra#TTV", 16, 2, now.AddDays(-23), true, "Fade"),
            },

            // ── Enemigos ──
            // A una victoria de subir (faltan 12).
            new("demo-flash", "Fl4sh#666", false, "Reyna", 22, 88, 23, 61, 140, 1.52, 33, 410,
                "RGX 11z Pro Vandal", "Prime//2.0 Phantom", "RGX 11z Pro Sheriff") { PeakActsAgo = 1 },
            new("demo-pandora", "Pandora#VIP", false, "Viper", 24, 45, 25, 54, 210, 1.22, 26, 512,
                "Champions 2023 Vandal", "Reaver Phantom", "Mystbloom Sheriff") { PeakActsAgo = 2 },
            // Etiquetado como tóxico, visto ayer como enemigo, sin skins y estadísticas malas.
            new("demo-ragequit", "ragequit#RAZE", false, "Raze", 13, 55, 15, 42, 58, 0.78, 13, 61,
                "Standard Vandal", "Standard Phantom", "Standard Sheriff")
            {
                PeakActsAgo = 6,
                Seen = new RecentPlayer("demo-ragequit", "ragequit#RAZE", 13, 2, now.AddHours(-19), false, "Raze"),
            },
            // Sin rango este acto: HS, WR y partidas en "—".
            new("demo-mochi", "mochi#uwu", false, "Cypher", 0, 0, 19, null, 0, 0.95, null, 45,
                "Ion Vandal", "Kuronami Phantom", "Kuronami Sheriff") { PeakActsAgo = 8 },
            // Smurf en Iron.
            new("demo-smurfito", "Smurfito#ez", false, "Breach", 5, 70, 5, 71, 9, 2.10, 38, 21,
                "Reaver Vandal", "Singularity Phantom", "Ion Sheriff") { PeakActsAgo = 0 },
        };

        if (state == DemoState.Ingame) return players;

        // Selección de agente: solo se ve tu equipo y uno aún no ha elegido.
        return players
            .Where(p => p.Ally)
            .Select(p => p.Puuid == "demo-sombra" ? p with { Agent = "" } : p)
            .ToList();
    }

    /// Tiempo ya buscando al entrar en "Cola". La primera vez (vuelta 1) pasa de 5 min
    /// (dorado) a los pocos segundos; la siguiente, de 10 min (rojo), y así alternando.
    public static TimeSpan QueueElapsed(int lap)
        => lap % 2 == 1 ? new TimeSpan(0, 4, 52) : new TimeSpan(0, 9, 52);

    /// Probabilidad de victoria aliada: normal en las vueltas pares y por debajo del
    /// 25 % (tarjeta roja) en las impares.
    public static double WinProbability(int lap) => lap % 2 == 0 ? 58 : 22;

    // ───────────── Pestaña Skins ─────────────

    /// Skins de los jugadores indicados (aliados primero), como SkinsService.
    public static List<PlayerSkins> Skins(IReadOnlySet<string> puuids, DemoCatalog catalog,
                                          IReadOnlyDictionary<string, SkinInfo> skins)
        => LivePlayers(DemoState.Ingame, 0)
            .Where(p => puuids.Contains(p.Puuid))
            .Select(p =>
            {
                var agent = catalog.Agents.GetValueOrDefault(catalog.AgentId(p.Agent));
                return new PlayerSkins(p.Puuid, p.Name,
                    Weapon(p.Vandal, skins), Weapon(p.Phantom, skins), Weapon(p.Sheriff, skins),
                    p.Ally, agent?.Name ?? "—", agent?.Icon ?? "");
            })
            .OrderByDescending(s => s.IsAlly)
            .ToList();

    private static WeaponSkin Weapon(string name, IReadOnlyDictionary<string, SkinInfo> skins)
        => skins.TryGetValue(name, out var skin)
            ? new WeaponSkin(skin.Name, skin.Icon, skin.IsStandard)
            : new WeaponSkin(name, "", name.StartsWith("Standard ", StringComparison.Ordinal));

    // ───────────── Pestaña Partida anterior ─────────────

    /// Última competitiva inventada: victoria 13–9 en Ascent o derrota 9–13 en Lotus.
    /// En la derrota el MVP pasa al equipo rival.
    public static LastMatchResult LastMatch(bool won, DemoCatalog catalog)
    {
        const int rounds = 22;
        // Puuid, nombre, agente, tier, aliado, ACS, K, D, A, ADR, HS %, primeras bajas.
        var lines = new (string Puuid, string Name, string Agent, int Tier, bool Ally,
                         int Acs, int K, int D, int A, int Adr, int Hs, int Fk)[]
        {
            (SelfPuuid, "Nébula#EUW", "Jett", 20, true, 292, 24, 14, 5, 171, 27, 5),
            ("demo-kovu", "Kovu#1337", "Omen", 19, true, 201, 16, 15, 9, 132, 22, 2),
            ("demo-lulu", "lulú#mid", "Killjoy", 17, true, 176, 14, 16, 4, 118, 19, 1),
            ("demo-bruma", "Bruma#4421", "Sova", 18, true, 158, 11, 15, 12, 104, 16, 1),
            ("demo-tano", "Tano#ARG", "Breach", 16, true, 139, 9, 11, 10, 92, 12, 0),
            ("demo-nyx", "Nyx#0w0 (oculto)", "Reyna", 21, false, 271, 21, 16, 2, 165, 34, 6),
            ("demo-vespera", "Vespera#MAD", "Viper", 20, false, 214, 17, 15, 6, 140, 25, 2),
            ("demo-chispa", "chispa#777", "Neon", 19, false, 188, 15, 15, 3, 121, 20, 3),
            ("demo-odin", "Odín#ESP", "Brimstone", 18, false, 152, 10, 14, 7, 99, 14, 0),
            ("demo-kiwi", "kiwi#kiwi", "Cypher", 17, false, 121, 8, 14, 4, 80, 23, 0),
        };

        var players = lines.Select(l =>
        {
            var (acs, kills, deaths, adr) = won ? (l.Acs, l.K, l.D, l.Adr)
                : l.Ally ? ((int)(l.Acs * 0.85), Math.Max(0, l.K - 3), l.D + 3, (int)(l.Adr * 0.85))
                : ((int)(l.Acs * 1.12), l.K + 3, Math.Max(0, l.D - 3), (int)(l.Adr * 1.12));
            // 100 impactos repartidos para que el HS % salga exacto.
            return new LastMatchPlayer(l.Puuid, l.Name, catalog.AgentId(l.Agent), l.Tier, l.Ally,
                kills, deaths, l.A, Score: acs * rounds, RoundsPlayed: rounds, Damage: adr * rounds,
                Headshots: l.Hs, Bodyshots: 94 - l.Hs, Legshots: 6, FirstKills: l.Fk);
        }).ToList();

        var info = new LastMatchInfo(catalog.MapId(won ? "Ascent" : "Lotus"),
            DateTimeOffset.UtcNow.AddMinutes(-25), TimeSpan.FromMinutes(38),
            won ? 13 : 9, won ? 9 : 13, won);
        return new LastMatchResult("demo-last-match", info, players,
            RrEarned: won ? 18 : -15, RrAfter: won ? 84 : 51, TierAfter: 20);
    }

    // ───────────── Pestaña Recientes ─────────────

    /// Hasta 3 jugadores cuyo nombre contiene `query`; si ninguno coincide, los 3 primeros.
    public static List<DemoRecentPlayer> Search(string query)
    {
        var now = DateTimeOffset.Now;
        RecentEncounter Seen(string name, string agent, int tier, int rr, TimeSpan ago, bool ally)
            => new(name, agent, tier, rr, now - ago, ally);

        var pool = new List<DemoRecentPlayer>
        {
            new("Kovu#1337", 19, new[]
            {
                Seen("Kovu#1337", "Omen", 19, 14, TimeSpan.FromMinutes(25), true),
                Seen("Kovu#1337", "Omen", 18, 92, TimeSpan.FromHours(3), true),
                Seen("Kovu#1337", "Brimstone", 18, 71, TimeSpan.FromDays(1.2), true),
                Seen("Kovu#1337", "Omen", 18, 55, TimeSpan.FromDays(2.5), true),
                Seen("Kovu#1337", "Astra", 18, 30, TimeSpan.FromDays(6), true),
                Seen("Kovu#1337", "Omen", 17, 88, TimeSpan.FromDays(9), true),
            }),
            new("ragequit#RAZE", 13, new[]
            {
                Seen("ragequit#RAZE", "Raze", 13, 55, TimeSpan.FromHours(19), false),
                Seen("ragequit#RAZE", "Raze", 12, 70, TimeSpan.FromDays(6), true),
            }),
            new("Sombra#TTV (oculto)", 15, new[]
            {
                Seen("Sombra#TTV", "Fade", 16, 22, TimeSpan.FromDays(23), true),
                Seen("Sombra#TTV", "Skye", 15, 80, TimeSpan.FromDays(41), false),
            }),
            new("Zarpazo#ESP", 18, new[]
            {
                Seen("Zarpazo#ESP", "Sova", 18, 3, TimeSpan.FromDays(9), true),
                Seen("Zarpazo#ESP", "Fade", 17, 76, TimeSpan.FromDays(15), false),
                Seen("Zarpazo#ESP", "Sova", 17, 40, TimeSpan.FromDays(30), true),
            }),
            new("lulú#mid", 17, new[]
            {
                Seen("lulú#mid", "Killjoy", 17, 47, TimeSpan.FromMinutes(25), true),
                Seen("lulú#mid", "Killjoy", 17, 30, TimeSpan.FromHours(3), true),
                Seen("lulú#mid", "Cypher", 16, 85, TimeSpan.FromDays(2.5), true),
                Seen("lulú#mid", "Killjoy", 16, 60, TimeSpan.FromDays(9), true),
            }),
            new("Vespera#MAD", 20, new[]
            {
                Seen("Vespera#MAD", "Viper", 20, 35, TimeSpan.FromMinutes(25), false),
                Seen("Vespera#MAD", "Viper", 19, 90, TimeSpan.FromDays(12), false),
            }),
        };

        var q = query.Trim();
        var found = pool.Where(p => p.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(3).ToList();
        return found.Count > 0 ? found : pool.Take(3).ToList();
    }

    // ───────────── Marcas y notas (solo en memoria) ─────────────

    private static readonly Dictionary<string, PlayerNote> Notes = new()
    {
        ["demo-ragequit"] = new("demo-ragequit", "toxic", "Flamea en el chat y rushea solo",
                                "ragequit#RAZE", DateTimeOffset.UtcNow.AddHours(-19)),
        ["demo-zarpazo"] = new("demo-zarpazo", "", "Buen IGL, hace calls claras",
                               "Zarpazo#ESP", DateTimeOffset.UtcNow.AddDays(-9)),
        ["demo-bruma"] = new("demo-bruma", "good", "", "Bruma#4421", DateTimeOffset.UtcNow.AddMinutes(-20)),
        ["demo-vespera"] = new("demo-vespera", "cheater", "Prefire sospechoso en B",
                               "Vespera#MAD", DateTimeOffset.UtcNow.AddMinutes(-20)),
    };

    public static PlayerNote? GetNote(string puuid) => Notes.GetValueOrDefault(puuid);

    /// Igual que PlayerNotesStore.Set pero sin tocar disco. Devuelve la marca guardada
    /// (null si se borró) para aplicarla a la fila.
    public static PlayerNote? SetNote(string puuid, string tag, string note, string name)
    {
        tag = (tag ?? "").Trim();
        note = (note ?? "").Trim();
        if (tag.Length == 0 && note.Length == 0)
        {
            Notes.Remove(puuid);
            return null;
        }
        if (string.IsNullOrWhiteSpace(name)) name = GetNote(puuid)?.Name ?? "";
        return Notes[puuid] = new PlayerNote(puuid, tag, note, name, DateTimeOffset.UtcNow);
    }
}
