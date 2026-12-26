using System.Collections.Concurrent;
using RGVMonitor.Core.Models;
using RGVMonitor.Core.Services;

namespace RGVMonitor.Core;

public class MatchOrchestrator
{
    private readonly CoregameService _coregame;
    private readonly PregameService _pregame;
    private readonly NamesService _names;
    private readonly RankService _rank;
    private readonly StatsService _stats;
    private readonly string _seasonId;
    private readonly PartyService? _party;

    // Rango y estadísticas de los jugadores de la partida en curso. No cambian entre la
    // selección de agente y el final, así que se piden una vez por jugador. Se vacían al
    // volver al menú (ahí el rango sí puede haber cambiado). Los fallos no se guardan:
    // el siguiente refresco los reintenta.
    private readonly ConcurrentDictionary<string, RankInfo> _rankCache = new();
    private readonly ConcurrentDictionary<string, PlayerStatsInfo> _statsCache = new();

    public MatchOrchestrator(
        CoregameService coregame, PregameService pregame, NamesService names,
        RankService rank, StatsService stats, string seasonId, PartyService? party = null)
    {
        _coregame = coregame;
        _pregame = pregame;
        _names = names;
        _rank = rank;
        _stats = stats;
        _seasonId = seasonId;
        _party = party;
    }

    /// IsRanked: true si la partida actual es ranked (solo relevante en INGAME).
    /// MatchId: id de la partida o de la selección en curso (null en el menú); en INGAME
    /// identifica el encuentro de forma exacta al guardarlo en el historial.
    public async Task<(List<PlayerData> Players, bool IsRanked, string? MatchId)> BuildAsync(
        string gameState, string selfPuuid, IProgress<PlayerData>? progress = null)
    {
        var useCache = gameState is "PREGAME" or "INGAME";
        if (!useCache)
        {
            _rankCache.Clear();
            _statsCache.Clear();
        }

        List<MatchPlayer>? players = null;
        var isRanked = false;
        string? matchId = null;
        if (gameState == "INGAME")
        {
            var (p, r, id) = await _coregame.GetPlayersWithModeAsync(selfPuuid);
            players = p;
            isRanked = r;
            matchId = id;
        }
        else if (gameState == "PREGAME")
            (matchId, players) = await _pregame.GetMatchAsync(selfPuuid);
        else if (gameState == "MENUS" && _party is not null)
            players = await _party.GetPlayersAsync(selfPuuid);
        if (players is null || players.Count == 0)
            return (new List<PlayerData>(), isRanked, matchId);

        var names = await _names.GetNamesAsync(players.Select(p => p.Puuid));

        var tasks = players.Select(async p =>
        {
            var rank = await SafeRank(p.Puuid, useCache);
            var stats = await SafeStats(p.Puuid, useCache);
            var name = names.TryGetValue(p.Puuid, out var n) ? n : "—";
            var data = new PlayerData(
                p.Puuid, name, p.TeamId, p.AgentId, p.AccountLevel, p.Incognito, rank, stats);
            progress?.Report(data);
            return data;
        });

        var results = (await Task.WhenAll(tasks)).ToList();

        if (progress is not null)
            await Task.Yield();

        return (results, isRanked, matchId);
    }

    private async Task<RankInfo> SafeRank(string puuid, bool useCache)
    {
        if (useCache && _rankCache.TryGetValue(puuid, out var cached)) return cached;
        try
        {
            var rank = await _rank.GetRankAsync(puuid, _seasonId);
            if (useCache) _rankCache[puuid] = rank;
            return rank;
        }
        catch { return new RankInfo(0, 0, 0, null, 0); }
    }

    private async Task<PlayerStatsInfo> SafeStats(string puuid, bool useCache)
    {
        if (useCache && _statsCache.TryGetValue(puuid, out var cached)) return cached;
        try
        {
            var stats = await _stats.GetStatsAsync(puuid);
            if (useCache) _statsCache[puuid] = stats;
            return stats;
        }
        catch { return new PlayerStatsInfo(null, null); }
    }
}
