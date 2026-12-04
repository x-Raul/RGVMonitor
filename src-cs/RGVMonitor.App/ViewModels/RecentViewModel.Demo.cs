using System.Linq;
using System.Threading.Tasks;
using RGVMonitor.App.Demo;

namespace RGVMonitor.App.ViewModels;

/// Modo demo de Recientes: busca en un historial inventado en vez de stats.json.
public partial class RecentViewModel
{
    private async Task SearchDemoAsync()
    {
        var q = Query?.Trim();
        if (string.IsNullOrEmpty(q)) { Status = "Busca un jugador por su nombre."; return; }

        IsBusy = true;
        try
        {
            if (_rankIcons.Count == 0)
                _rankIcons = (await DemoData.CatalogAsync()).RankIcons;
            await Task.Delay(350); // la búsqueda real consulta el rango en vivo de cada uno

            var found = DemoData.Search(q);
            foreach (var m in found)
            {
                var encs = m.Encounters
                    .Select(e => new EncounterRowViewModel(e, _rankIcons.GetValueOrDefault(e.Rank)))
                    .ToList();
                Matches.Add(new RecentMatchViewModel(
                    m.Name, m.CurrentTier, _rankIcons.GetValueOrDefault(m.CurrentTier), encs));
            }

            Status = $"{found.Count} jugador(es) para “{q}”.";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
