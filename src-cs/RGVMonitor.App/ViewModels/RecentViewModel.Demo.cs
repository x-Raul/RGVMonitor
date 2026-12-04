using System;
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
        HasSearched = true;
        try
        {
            if (_rankIcons.Count == 0)
                _rankIcons = (await DemoData.CatalogAsync()).RankIcons;
            await Task.Delay(350); // la búsqueda real consulta el rango en vivo de cada uno

            // Como la búsqueda real: solo nombres que contienen el texto (DemoData, si no
            // hay ninguno, devuelve los primeros; aquí se descartan para poder ver el
            // estado "sin resultados", p. ej. buscando "zzz").
            var found = DemoData.Search(q)
                .Where(p => p.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (found.Count == 0) { Status = $"Sin resultados para “{q}”."; return; }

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
