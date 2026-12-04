using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using RGVMonitor.App.Demo;

namespace RGVMonitor.App.ViewModels;

/// Modo demo de "Partida anterior": una competitiva inventada en vez de match-details.
public partial class LastMatchViewModel
{
    private int _demoLoads;

    /// Cada carga (Recargar o volver a la pestaña) alterna victoria y derrota, para
    /// revisar los dos colores del marcador y el MVP en cada equipo.
    private async Task LoadDemoAsync()
    {
        var catalog = await DemoData.CatalogAsync();
        _rankIcons = catalog.RankIcons;
        _agents = catalog.Agents;
        _maps = catalog.Maps;
        await Task.Delay(400); // la carga real tarda: deja ver el estado ocupado

        var won = _demoLoads++ % 2 == 0;
        var result = DemoData.LastMatch(won, catalog);
        var rows = new List<LastMatchRowViewModel>(result.Players.Count);
        foreach (var p in result.Players)
        {
            var agent = _agents.GetValueOrDefault(p.AgentId);
            rows.Add(new LastMatchRowViewModel(
                p.Puuid, p.Name, agent?.Name ?? "—", p.Tier, p.Ally,
                _rankIcons.GetValueOrDefault(p.Tier), agent?.Icon, DemoData.GetNote(p.Puuid),
                isSelf: p.Puuid == DemoData.SelfPuuid, stats: p));
        }

        MarkMvps(rows);
        ReplacePlayers(rows);
        ApplySummary(result, result.Players.FirstOrDefault(p => p.Puuid == DemoData.SelfPuuid));
        Status = $"{rows.Count} jugadores · última competitiva";
    }

    /// Guarda la marca solo en memoria (compartida con la pestaña Partida).
    private void SaveDemoNote(LastMatchRowViewModel row, string tag, string note)
        => row.ApplyNote(DemoData.SetNote(row.Puuid, tag, note, row.StoredName));
}
