using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using RGVMonitor.App.Demo;
using RGVMonitor.Core.Models;
using RGVMonitor.Core.Services;

namespace RGVMonitor.App.ViewModels;

public partial class SkinsViewModel : ObservableObject
{
    private RGVMonitorServices? _services;
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private string _loadedSig = "";

    /// Partida ya cargada en la tabla (null en el menú): evita pedirla otra vez a Riot.
    public KnownMatch? KnownMatch { get; set; }

    [ObservableProperty]
    private string _status = "Cargando skins…";

    /// Hay una carga en curso (el tablero muestra el indicador de carga).
    [ObservableProperty]
    private bool _isLoading;

    /// Todos los jugadores (aliados primero). MainViewModel la lee para los avisos de "sin skin".
    public ObservableCollection<SkinRowViewModel> Rows { get; } = new();

    /// Las mismas filas separadas por equipo, para las dos columnas del tablero.
    public ObservableCollection<SkinRowViewModel> AllyRows { get; } = new();
    public ObservableCollection<SkinRowViewModel> EnemyRows { get; } = new();

    public SkinsViewModel(RGVMonitorServices? services) => _services = services;

    /// Cambia la sesión activa (tras conectar/reconectar). Invalida la caché.
    public void UpdateServices(RGVMonitorServices? services)
    {
        _services = services;
        _loadedSig = "";
        KnownMatch = null;
    }

    /// Carga las skins solo si la partida cambió respecto a la última carga;
    /// así, al volver a la pestaña dentro de la misma partida, no recarga.
    public async Task EnsureLoadedAsync(string matchSig)
    {
        if (DemoMode.IsEnabled) { await LoadDemoAsync(matchSig); return; }
        if (_services is null)
        {
            Status = "Aún no conectado a VALORANT.";
            return;
        }

        await _loadLock.WaitAsync();
        try
        {
            // Ya cargadas para esta misma partida: no repetir.
            if (matchSig.Length > 0 && matchSig == _loadedSig && Rows.Count > 0)
                return;

            IsLoading = true;
            Status = "Cargando skins…";
            var list = await _services.Skins.BuildAsync(_services.Auth.Puuid, KnownMatch);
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

    // Rellena Rows y, a la vez, las columnas de aliados y enemigos.
    private void Fill(IEnumerable<PlayerSkins> list)
    {
        Rows.Clear();
        AllyRows.Clear();
        EnemyRows.Clear();
        foreach (var r in list)
        {
            var row = new SkinRowViewModel(r);
            Rows.Add(row);
            (row.IsAlly ? AllyRows : EnemyRows).Add(row);
        }
    }
}
