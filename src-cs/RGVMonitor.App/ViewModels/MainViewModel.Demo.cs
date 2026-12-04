using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using RGVMonitor.App.Demo;
using RGVMonitor.Core.Content;
using RGVMonitor.Core.Models;
using RGVMonitor.Core.Realtime;

namespace RGVMonitor.App.ViewModels;

/// Modo demo de la pestaña Partida (ver DemoMode): no se conecta con VALORANT ni guarda
/// nada; la tabla se rellena con DemoData y Ctrl+Shift+D recorre
/// reposo → cola → selección de agente → partida.
public partial class MainViewModel
{
    private DemoCatalog? _demoCatalog;
    private DemoState _demoState = DemoState.Ingame;

    // Vueltas completas al ciclo (suma al volver a reposo). Cada vuelta alterna las
    // variantes de DemoData: tarjeta de rango normal o a una victoria, probabilidad de
    // victoria normal o baja, y cola que cruza los 5 o los 10 minutos.
    private int _demoLap;

    private async Task StartDemoAsync()
    {
        IsBusy = true;
        Status = "Modo demo · cargando catálogos…";
        try
        {
            _demoCatalog = await DemoData.CatalogAsync();
            _agents = _demoCatalog.Agents;
            _rankIcons = _demoCatalog.RankIcons;
            _seasons = _demoCatalog.Seasons;
            ApplyDemoState(DemoState.Ingame, announce: false);
        }
        catch (Exception ex)
        {
            IsBusy = false;
            Status = $"Modo demo: no se pudieron preparar los datos ({ex.Message})";
        }
    }

    /// Pasa al siguiente estado de demo (Ctrl+Shift+D). Fuera del modo demo no hace nada.
    public void CycleDemoState()
    {
        if (!DemoMode.IsEnabled || _demoCatalog is null) return;

        var next = _demoState switch
        {
            DemoState.Idle => DemoState.Queue,
            DemoState.Queue => DemoState.Pregame,
            DemoState.Pregame => DemoState.Ingame,
            _ => DemoState.Idle,
        };
        if (next == DemoState.Idle) _demoLap++;
        ApplyDemoState(next, announce: true);
    }

    /// Botón refrescar en demo: el mismo estado de carga y se vuelve a pintar el estado actual.
    private async Task RefreshDemoAsync()
    {
        if (_demoCatalog is null) return;

        IsBusy = true;
        Players.Clear();
        TeamSummaries.Clear();
        AllySummary = EnemySummary = null;
        Status = $"Cargando {Label(DemoGameState(_demoState))}…";
        await Task.Delay(600);
        ApplyDemoState(_demoState, announce: false);
    }

    private void ApplyDemoState(DemoState state, bool announce)
    {
        var catalog = _demoCatalog!;
        var gameState = DemoGameState(state);
        var lap = _demoLap;
        _demoState = state;

        // Como en la app real: al entrar en selección o en partida se salta a Partida.
        if (announce && gameState != _loadedState && gameState is ("PREGAME" or "INGAME"))
            MatchFound?.Invoke();

        _lastQueue = state == DemoState.Queue
            ? new QueueStatus(DateTimeOffset.UtcNow - DemoData.QueueElapsed(lap), "competitive")
            : null;
        UpdateQueueUi();

        Players.Clear();
        TeamSummaries.Clear();
        AllySummary = EnemySummary = null;

        var demo = DemoData.LivePlayers(state, lap);
        var list = demo.Select(d => d.ToPlayerData(catalog)).ToList();
        for (var i = 0; i < demo.Count; i++)
            Players.Add(DemoRow(demo[i], list[i]));

        AddTeamSummary(list.Where(p => p.TeamId == DemoData.AllyTeam), isAlly: true);
        AddTeamSummary(list.Where(p => p.TeamId != DemoData.AllyTeam), isAlly: false);
        WarnAboutTaggedAllies(gameState, DemoData.SelfPuuid);

        Status = list.Count > 0
            ? $"{list.Count} jugadores · {Label(gameState)}"
            : $"Esperando… ({Label(gameState)})";
        IsLive = list.Count > 0 && gameState is ("PREGAME" or "INGAME");

        if (state == DemoState.Ingame)
        {
            var ally = DemoData.WinProbability(lap);
            AllyPct = ally;
            WinProbAlly = $"{ally:0}%";
            WinProbEnemy = $"{100 - ally:0}%";
            WinProbLow = ally < 25;
            WinProbVisibility = Visibility.Visible;
        }
        else
        {
            WinProbVisibility = Visibility.Collapsed;
        }

        UpdateSelfRank(list, DemoData.SelfPuuid);

        // Igual que la app real: deja listas las skins y marca a quien va sin skin.
        CurrentMatchSig = string.Join(",", list.Select(p => p.Puuid).OrderBy(x => x));
        if (list.Count > 0)
            _ = ApplySkinWarningsAsync(CurrentMatchSig);

        _loadedState = gameState;
        IsBusy = false;
    }

    private PlayerRowViewModel DemoRow(DemoLivePlayer demo, PlayerData p)
    {
        var agent = _agents.GetValueOrDefault(p.AgentId);
        string? rrToUp = RankProgress.RrToRankUp(p.Rank.Tier, p.Rank.Rr) is int missing
            ? $"faltan {missing}"
            : null;

        return new PlayerRowViewModel(p, demo.Ally, agent, _rankIcons.GetValueOrDefault(p.Rank.Tier),
            demo.IsSelf, demo.IsParty, _demoCatalog?.Act(demo.PeakActsAgo), demo.Seen,
            DemoData.GetNote(p.Puuid), _rankIcons.GetValueOrDefault(p.Rank.PeakTier), rrToUp,
            demo.Incognito ? demo.Name : null);
    }

    /// Guarda la marca solo en memoria y la aplica a la fila.
    private void SaveDemoNote(PlayerRowViewModel row, string tag, string note)
    {
        row.ApplyNote(DemoData.SetNote(row.Puuid, tag, note, row.StoredName));
        if (row.IsAlly && PlayerTags.Find(tag) is not null)
            _warnedTaggedAllies.Add(row.Puuid);
    }

    private static string DemoGameState(DemoState state) => state switch
    {
        DemoState.Pregame => "PREGAME",
        DemoState.Ingame => "INGAME",
        _ => "MENUS",
    };
}
