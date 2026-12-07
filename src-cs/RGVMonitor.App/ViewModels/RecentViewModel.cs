using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RGVMonitor.App.Demo;
using RGVMonitor.Core;
using RGVMonitor.Core.Content;
using RGVMonitor.Core.Models;

namespace RGVMonitor.App.ViewModels;

public partial class RecentViewModel : ObservableObject
{
    // Se lee en cada búsqueda: la página puede abrirse antes de conectar con VALORANT.
    private readonly Func<RGVMonitorServices?> _services;
    private RecentPlayersStore? _localStore;
    private Dictionary<int, string> _rankIcons = new();

    [ObservableProperty]
    private string _query = "";

    [ObservableProperty]
    private string _status = "Busca un jugador por su nombre.";

    [ObservableProperty]
    private bool _isBusy;

    /// Ya se hizo una búsqueda con texto (para distinguir "aún no has buscado" de "sin resultados").
    [ObservableProperty]
    private bool _hasSearched;

    public ObservableCollection<RecentMatchViewModel> Matches { get; } = new();

    public RecentViewModel(Func<RGVMonitorServices?> services) => _services = services;

    [RelayCommand]
    private async Task Search()
    {
        Matches.Clear();
        HasSearched = false;
        if (DemoMode.IsEnabled) { await SearchDemoAsync(); return; }

        var q = Query?.Trim();
        if (string.IsNullOrEmpty(q)) { Status = "Busca un jugador por su nombre."; return; }

        IsBusy = true;
        HasSearched = true;
        try
        {
            // El historial es local: se puede buscar aunque VALORANT no esté conectado.
            // Solo el rango ACTUAL necesita la conexión.
            var services = _services();
            StartupTrace.Mark($"búsqueda: inicio (conectado={services is not null})");
            if (_rankIcons.Count == 0)
                try { _rankIcons = await ValApiContent.Shared.GetRankIconsAsync(); } catch { }

            var store = services?.Recent ?? (_localStore ??= new RecentPlayersStore());
            var found = await Task.Run(() => store.Search(q));
            if (found.Count == 0) { Status = $"Sin resultados para “{q}”."; return; }

            // Rangos actuales en paralelo (antes, uno detrás de otro por jugador), como
            // mucho 4 a la vez para no chocar con el límite de peticiones de Riot.
            using var gate = new System.Threading.SemaphoreSlim(4);
            var tiers = services is null
                ? new int[found.Count]
                : await Task.WhenAll(found.Select(async m =>
                {
                    await gate.WaitAsync();
                    try { return (await services.Rank.GetRankAsync(m.Puuid, services.SeasonId)).Tier; }
                    catch { return 0; } // sin rango actual si falla
                    finally { gate.Release(); }
                }));

            for (var i = 0; i < found.Count; i++)
            {
                var m = found[i];
                var encs = m.Encounters
                    .Select(e => new EncounterRowViewModel(e, _rankIcons.GetValueOrDefault(e.Rank)))
                    .ToList();

                Matches.Add(new RecentMatchViewModel(
                    m.LatestName, tiers[i], _rankIcons.GetValueOrDefault(tiers[i]), encs));
            }

            StartupTrace.Mark($"búsqueda: {found.Count} resultados listos");
            Status = $"{found.Count} jugador(es) para “{q}”."
                   + (services is null ? " · rango actual al conectar con VALORANT" : "");
        }
        finally
        {
            IsBusy = false;
        }
    }
}
