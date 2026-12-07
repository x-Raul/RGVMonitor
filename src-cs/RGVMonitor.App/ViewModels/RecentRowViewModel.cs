using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using RGVMonitor.Core;
using RGVMonitor.Core.Content;

namespace RGVMonitor.App.ViewModels;

/// Un encuentro pasado: cuándo y qué llevaba.
public class EncounterRowViewModel
{
    public EncounterRowViewModel(RecentEncounter e, string? rankIcon)
    {
        When = e.When == System.DateTimeOffset.MinValue
            ? "—" : e.When.LocalDateTime.ToString("dd/MM/yyyy HH:mm");
        RankName = RankTiers.Name(e.Rank);
        Agent = e.Agent;
        AllyText = e.Ally ? "Aliado" : "Enemigo";
        if (!string.IsNullOrEmpty(rankIcon))
            RankIcon = new BitmapImage(new System.Uri(rankIcon));

        // Presentación de la línea de tiempo.
        IsAlly = e.Ally;
        WhenTime = e.When;
        Ago = RecentMatchViewModel.Ago(e.When);
        SideBrush = (Brush)Application.Current.Resources[e.Ally ? "AllyBrush" : "EnemyBrush"];
        SideTintBrush = (Brush)Application.Current.Resources[e.Ally ? "AllyTintBrush" : "EnemyTintBrush"];
        SideStrokeBrush = (Brush)Application.Current.Resources[e.Ally ? "AllyStrokeBrush" : "EnemyStrokeBrush"];
    }

    public string When { get; }
    public string RankName { get; }
    public string Agent { get; }
    public string AllyText { get; }
    public ImageSource? RankIcon { get; }

    public bool IsAlly { get; }
    public System.DateTimeOffset WhenTime { get; }
    /// "hace 3 h", "ayer"… ("" si no hay fecha).
    public string Ago { get; }
    /// Azul aliado / rojo enemigo, y su tinte para el fondo del chip.
    public Brush SideBrush { get; }
    public Brush SideTintBrush { get; }
    public Brush SideStrokeBrush { get; }
    /// Tramos de la línea de tiempo por encima y por debajo del punto (el primero
    /// no tiene tramo de arriba y el último no tiene el de abajo).
    public Visibility RailTopVisibility { get; internal set; } = Visibility.Visible;
    public Visibility RailBottomVisibility { get; internal set; } = Visibility.Visible;
}

/// Un jugador buscado: nombre, rango ACTUAL (en vivo) y su historial.
public class RecentMatchViewModel
{
    public RecentMatchViewModel(string name, int currentRank, string? currentRankIcon,
                                List<EncounterRowViewModel> encounters)
    {
        Name = PlayerName.ForDisplay(name);
        IsHiddenName = PlayerName.HasHiddenSuffix(name) && Name.Length > 0;
        NormalNameVisibility = IsHiddenName ? Visibility.Collapsed : Visibility.Visible;
        HiddenNameVisibility = IsHiddenName ? Visibility.Visible : Visibility.Collapsed;
        CurrentRankName = currentRank > 0 ? RankTiers.Name(currentRank) : "—";
        if (!string.IsNullOrEmpty(currentRankIcon))
            CurrentRankIcon = new BitmapImage(new System.Uri(currentRankIcon));
        Encounters = encounters;
        TimesSeen = $"{encounters.Count} encuentros";

        // Presentación de la tarjeta: recuento, reparto por lado y última vez.
        EncounterCount = encounters.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        AllyCount = encounters.Count(e => e.IsAlly);
        EnemyCount = encounters.Count - AllyCount;
        AllySummary = $"{AllyCount}× aliado";
        EnemySummary = $"{EnemyCount}× enemigo";
        AllySummaryVisibility = AllyCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        EnemySummaryVisibility = EnemyCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        SummarySeparatorVisibility = AllyCount > 0 && EnemyCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        SideSummary = string.Join(" · ", new[]
        {
            AllyCount > 0 ? AllySummary : null,
            EnemyCount > 0 ? EnemySummary : null,
        }.Where(s => s is not null));

        var last = encounters.Select(e => e.WhenTime)
            .Where(w => w != System.DateTimeOffset.MinValue)
            .DefaultIfEmpty(System.DateTimeOffset.MinValue)
            .Max();
        var ago = Ago(last);
        LastSeenText = ago.Length > 0 ? $"última vez {ago}" : "";
        LastSeenVisibility = LastSeenText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (encounters.Count > 0)
        {
            encounters[0].RailTopVisibility = Visibility.Collapsed;
            encounters[^1].RailBottomVisibility = Visibility.Collapsed;
        }
    }

    public string Name { get; }
    public bool IsHiddenName { get; }
    public Visibility NormalNameVisibility { get; }
    public Visibility HiddenNameVisibility { get; }
    public string CurrentRankName { get; }
    public ImageSource? CurrentRankIcon { get; }
    public string TimesSeen { get; }
    public List<EncounterRowViewModel> Encounters { get; }

    /// Número de encuentros como texto ("6"), para la cifra que cuenta.
    public string EncounterCount { get; }
    public int AllyCount { get; }
    public int EnemyCount { get; }
    /// "3× aliado", "2× enemigo" y los dos juntos ("3× aliado · 2× enemigo").
    public string AllySummary { get; }
    public string EnemySummary { get; }
    public string SideSummary { get; }
    public Visibility AllySummaryVisibility { get; }
    public Visibility EnemySummaryVisibility { get; }
    public Visibility SummarySeparatorVisibility { get; }
    /// "última vez hace 3 h" ("" si no hay fechas).
    public string LastSeenText { get; }
    public Visibility LastSeenVisibility { get; }

    /// Tiempo relativo en español: "hace 25 min", "hace 3 h", "ayer", "hace 9 días"…
    public static string Ago(System.DateTimeOffset when)
    {
        if (when == System.DateTimeOffset.MinValue) return "";
        var span = System.DateTimeOffset.Now - when;
        if (span.TotalMinutes < 1) return "hace un momento";
        if (span.TotalMinutes < 60) return $"hace {(int)span.TotalMinutes} min";
        if (span.TotalHours < 24) return $"hace {(int)span.TotalHours} h";
        if (span.TotalDays < 2) return "ayer";
        if (span.TotalDays < 30) return $"hace {(int)span.TotalDays} días";
        if (span.TotalDays < 365)
        {
            var months = (int)(span.TotalDays / 30);
            return months == 1 ? "hace 1 mes" : $"hace {months} meses";
        }
        var years = (int)(span.TotalDays / 365);
        return years == 1 ? "hace 1 año" : $"hace {years} años";
    }
}
