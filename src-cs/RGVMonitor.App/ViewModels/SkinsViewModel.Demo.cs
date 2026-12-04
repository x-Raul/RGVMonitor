using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using RGVMonitor.App.Demo;
using RGVMonitor.Core.Models;

namespace RGVMonitor.App.ViewModels;

/// Modo demo de Skins: las skins de los jugadores de la partida de demo que esté en
/// pantalla (ninguno fuera de partida, los aliados en selección y los 10 en partida).
public partial class SkinsViewModel
{
    private async Task LoadDemoAsync(string matchSig)
    {
        await _loadLock.WaitAsync();
        try
        {
            if (matchSig.Length > 0 && matchSig == _loadedSig && Rows.Count > 0)
                return;

            var puuids = matchSig.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
            var list = new List<PlayerSkins>();
            if (puuids.Count > 0)
            {
                IsLoading = true;
                Status = "Cargando skins…";
                var catalog = await DemoData.CatalogAsync();
                var skins = await DemoData.SkinsByNameAsync();
                list = DemoData.Skins(puuids, catalog, skins);
            }

            Fill(list);
            _loadedSig = matchSig;
            Status = list.Count > 0
                ? $"{list.Count} jugadores · Vandal / Phantom / Sheriff"
                : "Entra a una partida o selección de agente para ver las skins.";
        }
        catch (Exception ex)
        {
            Status = $"Error cargando skins: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
            _loadLock.Release();
        }
    }
}
