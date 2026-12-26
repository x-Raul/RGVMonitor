using System;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using RGVMonitor.Core;
using RGVMonitor.Core.Content;
using RGVMonitor.Core.Models;
using Windows.UI;

namespace RGVMonitor.App.ViewModels;

/// Una fila de la tabla, lista para mostrar (valores ya formateados).
public partial class PlayerRowViewModel : ObservableObject
{
    /// Aviso si lleva la Vandal o la Phantom por defecto (se rellena al cargar las skins).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoSkinVisibility))]
    private string _noSkinWarning = "";

    public Visibility NoSkinVisibility => NoSkinWarning.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public PlayerRowViewModel(PlayerData data, bool isAlly, AgentInfo? agent,
                              string? rankIcon = null, bool isSelf = false, bool isParty = false,
                              string? peakSeason = null, RecentPlayer? seen = null,
                              PlayerNote? note = null, string? peakIcon = null,
                              string? rrToUp = null, string? knownName = null)
    {
        Puuid = data.Puuid;
        // En incógnito Riot NO da el nombre durante la partida (solo se conoce después,
        // vía match-details). Si ya lo vimos antes, tiramos del historial.
        // Al terminar la partida la API puede conservar Incognito=true pero ya devolver
        // el Riot ID real. Siempre preferimos ese nombre válido; el historial es fallback.
        var apiName = PlayerName.ForDisplay(data.Name);
        StoredName = apiName.Length > 0 ? apiName : PlayerName.ForDisplay(knownName);
        Name = StoredName;
        _incognito = data.Incognito;
        _hasApiName = apiName.Length > 0;
        IsHiddenName = data.Incognito && Name.Length > 0;
        Team = data.TeamId;
        IsAlly = isAlly;
        RankName = RankTiers.Name(data.Rank.Tier);
        PeakName = RankTiers.Name(data.Rank.PeakTier);
        PeakSeason = peakSeason ?? "";
        Rr = data.Rank.Rr > 0 ? $"{data.Rank.Rr} RR" : "—";
        RrToUp = rrToUp ?? "";
        RrToUpVisibility = string.IsNullOrEmpty(rrToUp) ? Visibility.Collapsed : Visibility.Visible;
        Kd = data.Stats.Kd?.ToString("0.00") ?? "—";
        Hs = data.Stats.HsPercent is int h ? $"{h}%" : "—";
        Wr = data.Rank.WinRatePercent is int w ? $"{w}%" : "—";
        GamesPlayed = data.Rank.GamesPlayed > 0 ? data.Rank.GamesPlayed.ToString() : "—";
        Level = data.AccountLevel > 0 ? data.AccountLevel.ToString() : "—";
        RrCaption = string.IsNullOrEmpty(rrToUp) ? Rr : $"{Rr} · {rrToUp}";
        var oneWinAway = RankProgress.IsOneWinAway(data.Rank.Tier, data.Rank.Rr);
        RankUpVisibility = oneWinAway ? Visibility.Visible : Visibility.Collapsed;
        RrCaptionBrush = Resource(oneWinAway ? "RankUpBrush" : "TextMidBrush");

        KdBrush = StatBrushes.Kd(data.Stats.Kd);
        HsBrush = StatBrushes.Hs(data.Stats.HsPercent);
        WrBrush = StatBrushes.Wr(data.Rank.WinRatePercent);

        AgentName = agent?.Name ?? "—";
        if (agent is not null && !string.IsNullOrEmpty(agent.Icon))
            AgentIcon = new BitmapImage(new System.Uri(agent.Icon));

        if (!string.IsNullOrEmpty(rankIcon))
            RankIcon = new BitmapImage(new System.Uri(rankIcon));

        if (!string.IsNullOrEmpty(peakIcon))
            PeakIcon = new BitmapImage(new System.Uri(peakIcon));

        IsSelf = isSelf;
        IsParty = isParty;
        TeamBrush = Resource(isAlly ? "AllyBrush" : "EnemyBrush");

        // Aro del avatar: el color de su equipo; el tuyo, en amarillo.
        AvatarRingBrush = isSelf ? Resource("SelfBrush") : TeamBrush;

        // Resaltado de fila: tú (amarillo), tu party (verde), resto transparente.
        RowBackground = new SolidColorBrush(
            isSelf ? Color.FromArgb(40, 235, 215, 60)
            : isParty ? Color.FromArgb(34, 70, 200, 110)
            : Color.FromArgb(0, 0, 0, 0));

        // Luz que entra por la izquierda en tu fila y en las de tu grupo.
        if (isSelf || isParty)
        {
            var glow = isSelf ? Color.FromArgb(255, 235, 215, 60) : Color.FromArgb(255, 70, 200, 110);
            RowGlowBrush = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0.5),
                EndPoint = new Windows.Foundation.Point(1, 0.5),
                GradientStops =
                {
                    new GradientStop { Color = WithAlpha(glow, isSelf ? (byte)70 : (byte)52), Offset = 0 },
                    new GradientStop { Color = WithAlpha(glow, isSelf ? (byte)18 : (byte)12), Offset = 0.22 },
                    new GradientStop { Color = WithAlpha(glow, 0), Offset = 0.5 },
                },
            };
            RowGlowVisibility = Visibility.Visible;
        }

        // Aviso "ya jugué con/contra este" (no para uno mismo).
        if (seen is not null && !isSelf)
        {
            var previousSide = seen.LastAlly ? "aliado" : "enemigo";
            SeenText = $"visto {seen.TimesSeen}× · {previousSide} · {Relative(seen.LastSeen)} · " +
                       $"llevaba {seen.LastAgent} ({RankTiers.Name(seen.Rank)})";
            SeenVisibility = Visibility.Visible;

            SeenCount = $"{seen.TimesSeen}×";
            SeenSide = previousSide;
            SeenSideBrush = Resource(seen.LastAlly ? "AllyBrush" : "EnemyBrush");
            SeenWhen = Relative(seen.LastSeen);
            SeenDetail = $"llevaba {seen.LastAgent} ({RankTiers.Name(seen.Rank)})";

            // Te tocó hace menos de 48 h: el chip de tiempo se pinta en naranja.
            var recent = seen.LastSeen != DateTimeOffset.MinValue
                         && DateTimeOffset.Now - seen.LastSeen < TimeSpan.FromHours(48);
            SeenWhenForeground = Resource(recent ? "RecentSeenBrush" : "TextMidBrush");
            SeenWhenBackground = Resource(recent ? "RecentSeenFillBrush" : "GlassInsetBrush");
            SeenWhenBorder = recent
                ? Resource("RecentSeenBrush")
                : Resource("GlassStrokeBrush");
        }

        ApplyNote(note);
    }

    private readonly bool _incognito;
    private readonly bool _hasApiName;

    /// Pone el nombre recién averiguado sin rehacer la fila. El que ya dio la API manda.
    public void ApplyKnownName(string name)
    {
        var value = PlayerName.ForDisplay(name);
        if (_hasApiName || value.Length == 0) return;
        StoredName = value;
        Name = value;
        IsHiddenName = _incognito;
    }

    private static Brush Resource(string key) => (Brush)Application.Current.Resources[key];

    private static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

    /// Refresca el chip de etiqueta + nota (se llama también tras editar en el diálogo).
    public void ApplyNote(PlayerNote? note)
    {
        NoteTag = note?.Tag ?? "";
        RawNote = note?.Note ?? "";

        var tag = PlayerTags.Find(NoteTag);
        NoteLabel = tag?.Label ?? "";
        NoteChipVisibility = tag is not null ? Visibility.Visible : Visibility.Collapsed;
        NoteBrush = new SolidColorBrush(tag?.Color ?? Colors.Transparent);

        NoteText = RawNote;
        NoteTextVisibility = RawNote.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoteVisibility = (tag is not null || RawNote.Length > 0)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Relative(DateTimeOffset when)
    {
        if (when == DateTimeOffset.MinValue) return "alguna vez";
        var span = DateTimeOffset.Now - when;
        if (span.TotalMinutes < 60) return $"hace {Math.Max(1, (int)span.TotalMinutes)} min";
        if (span.TotalHours < 24) return $"hace {(int)span.TotalHours} h";
        if (span.TotalDays < 30) return $"hace {(int)span.TotalDays} d";
        if (span.TotalDays < 365) return $"hace {(int)(span.TotalDays / 30)} meses";
        return $"hace {(int)(span.TotalDays / 365)} años";
    }

    public string Puuid { get; }
    public string StoredName { get; private set; }

    // Observables: el nombre de quien va en incógnito puede llegar con la fila ya dibujada.
    [ObservableProperty] private string _name = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NormalNameVisibility), nameof(HiddenNameVisibility))]
    private bool _isHiddenName;

    public Visibility NormalNameVisibility => IsHiddenName ? Visibility.Collapsed : Visibility.Visible;
    public Visibility HiddenNameVisibility => IsHiddenName ? Visibility.Visible : Visibility.Collapsed;
    public string Team { get; }
    public bool IsAlly { get; }
    public string RankName { get; }
    public string PeakName { get; }
    public string PeakSeason { get; }
    public string Rr { get; }
    public string RrToUp { get; }
    public Visibility RrToUpVisibility { get; }
    public string Kd { get; }
    public string Hs { get; }
    public string Wr { get; }
    public string GamesPlayed { get; }
    public string Level { get; }
    public string RrCaption { get; }
    /// A una victoria de subir: flecha azul junto al rango y RR en azul.
    public Visibility RankUpVisibility { get; }
    public Brush RrCaptionBrush { get; }
    public Brush KdBrush { get; }
    public Brush HsBrush { get; }
    public Brush WrBrush { get; }
    public string AgentName { get; }
    public ImageSource? AgentIcon { get; }
    public ImageSource? RankIcon { get; }
    public ImageSource? PeakIcon { get; }
    public Brush TeamBrush { get; }
    public Brush RowBackground { get; }
    public bool IsSelf { get; }
    public bool IsParty { get; }
    /// Aro fino alrededor del agente (color del equipo; amarillo si eres tú).
    public Brush AvatarRingBrush { get; }
    /// Degradado que entra por la izquierda en tu fila y en las de tu grupo.
    public Brush? RowGlowBrush { get; }
    public Visibility RowGlowVisibility { get; } = Visibility.Collapsed;

    /// Primer enemigo de la lista con aliados encima: su fila lleva el separador "VS".
    /// Lo marca MainViewModel al rellenar la tabla.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DividerVisibility))]
    private bool _isFirstEnemy;

    public Visibility DividerVisibility => IsFirstEnemy ? Visibility.Visible : Visibility.Collapsed;
    // Observables: al guardar una etiqueta se re-renderiza la fila y con enlaces
    // OneTime el aviso "ya jugué" se quedaba en blanco.
    [ObservableProperty] private string _seenText = "";
    [ObservableProperty] private Visibility _seenVisibility = Visibility.Collapsed;
    // Piezas del aviso "ya jugué" para pintarlo como chips.
    public string SeenCount { get; } = "";
    public string SeenSide { get; } = "";
    public Brush? SeenSideBrush { get; }
    public string SeenWhen { get; } = "";
    public string SeenDetail { get; } = "";
    public Brush? SeenWhenForeground { get; }
    public Brush? SeenWhenBackground { get; }
    public Brush? SeenWhenBorder { get; }

    // Marca/nota personal (mutable: se actualiza al editar sin recargar la partida).
    public string NoteTag { get; private set; } = "";
    public string RawNote { get; private set; } = "";

    [ObservableProperty] private string _noteLabel = "";
    [ObservableProperty] private string _noteText = "";
    [ObservableProperty] private Brush _noteBrush = new SolidColorBrush(Colors.Transparent);
    [ObservableProperty] private Visibility _noteVisibility = Visibility.Collapsed;
    [ObservableProperty] private Visibility _noteChipVisibility = Visibility.Collapsed;
    [ObservableProperty] private Visibility _noteTextVisibility = Visibility.Collapsed;
}
