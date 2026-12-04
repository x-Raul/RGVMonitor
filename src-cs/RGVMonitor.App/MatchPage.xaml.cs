using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using RGVMonitor.App.ViewModels;
using RGVMonitor.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.UI;

namespace RGVMonitor.App;

public sealed partial class MatchPage : Page
{
    private readonly DispatcherTimer _copyToastTimer = new()
    {
        Interval = System.TimeSpan.FromSeconds(3)
    };

    public MainViewModel? ViewModel { get; private set; }

    // Filas recién llegadas: solo esas entran escalonadas (no al hacer scroll).
    private System.DateTime _rowsArrivedAt = System.DateTime.MinValue;

    public MatchPage()
    {
        InitializeComponent();
        _copyToastTimer.Tick += (_, _) =>
        {
            _copyToastTimer.Stop();
            HideCopyToast();
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is MainViewModel vm)
        {
            ViewModel = vm;
            Bindings.Update();
            vm.PropertyChanged += OnViewModelPropertyChanged;
            vm.Players.CollectionChanged += OnPlayersChanged;
            _rowsArrivedAt = System.DateTime.UtcNow; // las filas ya cargadas también entran
            UpdateEmptyState();
            UpdateWinBar(animate: false); // refleja el estado actual al entrar
            UpdateScoreboardCentre(replay: false);
            UpdateRankCard(fromZero: true);
            UpdateRrDetail();
            UpdateBusySpin();
            StartLivePulse();
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (ViewModel is not null)
        {
            ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            ViewModel.Players.CollectionChanged -= OnPlayersChanged;
        }
        _copyToastTimer.Stop();
        HideCopyToast();
        StopRadar();
        StopBusySpin();
        _livePulse?.Stop();
        _livePulse = null;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.AllyPct):
                UpdateWinBar(animate: true);
                break;
            case nameof(MainViewModel.WinProbVisibility):
                UpdateScoreboardCentre(replay: true);
                break;
            case nameof(MainViewModel.EnemySummary):
                UpdateScoreboardCentre(replay: false);
                break;
            case nameof(MainViewModel.AllySummary):
                // El marcador entra de nuevo cada vez que llegan datos.
                if (ViewModel?.AllySummary is not null) Motion.Reveal(Scoreboard, 60, fromY: 14);
                break;
            case nameof(MainViewModel.SelfRankVisibility):
                if (ViewModel?.SelfRankVisibility == Visibility.Visible) Motion.Reveal(RankCard, 120, fromY: 10);
                UpdateRankCard(fromZero: true);
                break;
            case nameof(MainViewModel.SelfRrProgress):
            case nameof(MainViewModel.SelfIsOneWinAway):
                UpdateRankCard(fromZero: false);
                break;
            case nameof(MainViewModel.SelfRankDetail):
                UpdateRrDetail();
                break;
            case nameof(MainViewModel.IsBusy):
                UpdateBusySpin();
                break;
            case nameof(MainViewModel.IsQueueing):
                UpdateRadarMode();
                break;
            case nameof(MainViewModel.StateTitle):
                Motion.Reveal(StateTitleText, 0, fromY: 10, durationMs: 420);
                break;
        }
    }

    private void OnPlayersChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Reset)
            _rowsArrivedAt = System.DateTime.UtcNow;
        UpdateEmptyState();
    }

    private void UpdateEmptyState()
    {
        var empty = !(ViewModel?.Players.Count > 0);
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ColumnHeader.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (empty) StartRadar();
        else StopRadar();
    }

    // ───────────────────────── Disposición compacta ─────────────────────────

    // Por debajo de ~1240 px el marcador no cabe holgado: centro más estrecho, halos y
    // cifras algo más pequeños. Así sigue siendo legible hasta ~1100×700.
    private bool? _compact;

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var compact = e.NewSize.Width < 1240;
        if (_compact == compact) return;
        _compact = compact;

        CenterPanel.Width = compact ? 236 : 340;
        AllyTrayStack.Spacing = EnemyTrayStack.Spacing = compact ? 7 : 12;
        AllyRankName.FontSize = EnemyRankName.FontSize = compact ? 18 : 22;
        ScoreGrid.ColumnSpacing = compact ? 12 : 22;
        ScoreGrid.Padding = compact ? new Thickness(16, 12, 16, 12) : new Thickness(20, 12, 20, 12);
        var halo = compact ? 50 : 60;
        foreach (var h in new[] { AllyHalo, EnemyHalo, EnemyPlaceholderHalo })
        {
            h.Width = halo;
            h.Height = halo;
        }
        AllyPctText.FontSize = EnemyPctText.FontSize = compact ? 30 : 42;
        AllyPctText.LineHeight = EnemyPctText.LineHeight = compact ? 34 : 44;
        var tray = compact ? new Thickness(8, 7, 8, 7) : new Thickness(16, 8, 16, 8);
        AllyTray.Padding = EnemyTray.Padding = tray;
    }

    // ───────────────────────── Cabecera ─────────────────────────

    // Punto "en vivo": un halo que se expande y se desvanece en bucle. Corre siempre que
    // la página está activa; fuera de partida la insignia está oculta y no se ve.
    private Storyboard? _livePulse;

    private void StartLivePulse()
    {
        if (_livePulse is not null || !Motion.Enabled) return;

        const int pulseMs = 1600;
        var sb = new Storyboard();
        AddLoop(sb, LiveHalo, "(UIElement.RenderTransform).(ScaleTransform.ScaleX)", 0.6, 2.1, 0, pulseMs);
        AddLoop(sb, LiveHalo, "(UIElement.RenderTransform).(ScaleTransform.ScaleY)", 0.6, 2.1, 0, pulseMs);
        AddLoop(sb, LiveHalo, "Opacity", 0.65, 0, 0, pulseMs);
        _livePulse = sb;
        sb.Begin();
    }

    private void OnRefreshClicked(object sender, RoutedEventArgs e) =>
        InteractionSounds.Current.Play(InteractionCue.Loading, 0.72);

    // El icono de actualizar gira mientras se carga (composición, no bloquea la UI).
    private bool _spinning;

    private void UpdateBusySpin()
    {
        var busy = ViewModel?.IsBusy == true;
        if (busy == _spinning) return;
        if (!busy)
        {
            StopBusySpin();
            return;
        }
        if (!Motion.Enabled) return;

        var visual = ElementCompositionPreview.GetElementVisual(RefreshIcon);
        var compositor = visual.Compositor;
        visual.CenterPoint = new Vector3(8, 8, 0);
        var spin = compositor.CreateScalarKeyFrameAnimation();
        spin.InsertKeyFrame(0f, 0f);
        spin.InsertKeyFrame(1f, 360f, compositor.CreateLinearEasingFunction());
        spin.Duration = System.TimeSpan.FromMilliseconds(850);
        spin.IterationBehavior = AnimationIterationBehavior.Forever;
        visual.StartAnimation("RotationAngleInDegrees", spin);
        _spinning = true;
    }

    private void StopBusySpin()
    {
        if (!_spinning) return;
        var visual = ElementCompositionPreview.GetElementVisual(RefreshIcon);
        visual.StopAnimation("RotationAngleInDegrees");
        visual.RotationAngleInDegrees = 0;
        _spinning = false;
    }

    // Tarjeta de tu rango: el arco de RR se rellena hasta su valor (desde 0 al aparecer)
    // y se pinta en cian si estás a una victoria de subir.
    private const double RingDash = 45.03; // π·(46 − 3) / 3: circunferencia en grosores de trazo
    private double _ringShown = -1;

    private void UpdateRankCard(bool fromZero)
    {
        if (ViewModel is null) return;
        RankRing.Stroke = (Brush)Application.Current.Resources[
            ViewModel.SelfIsOneWinAway ? "RankUpBrush" : "TextHiBrush"];

        if (ViewModel.SelfRankVisibility != Visibility.Visible)
        {
            _ringShown = -1;
            return;
        }

        var target = System.Math.Clamp(ViewModel.SelfRrProgress / 100.0, 0, 1);
        var from = fromZero || _ringShown < 0 ? 0 : _ringShown;
        _ringShown = target;

        if (!Motion.Enabled)
        {
            RankRing.StrokeDashOffset = RingDash * (1 - target);
            return;
        }
        var anim = new DoubleAnimation
        {
            From = RingDash * (1 - from),
            To = RingDash * (1 - target),
            Duration = new Duration(System.TimeSpan.FromMilliseconds(1100)),
            BeginTime = System.TimeSpan.FromMilliseconds(fromZero ? 220 : 0),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(anim, RankRing);
        Storyboard.SetTargetProperty(anim, "StrokeDashOffset");
        new Storyboard { Children = { anim } }.Begin();
    }

    // "84 RR · faltan 16" → cifra que cuenta ("84 RR") + lo que falta debajo.
    private void UpdateRrDetail()
    {
        var detail = ViewModel?.SelfRankDetail ?? "";
        var parts = detail.Split(" · ", 2);
        Motion.SetCountUpText(SelfRrFigure, parts[0]);
        SelfRrToGo.Text = parts.Length > 1 ? parts[1] : "";
    }

    // ───────────────────────── Marcador ─────────────────────────

    // Centro del marcador: probabilidad si la hay; si no, el monograma VS. A la derecha,
    // los enemigos o (en selección de agente) un hueco que dice que aún no se ven.
    private void UpdateScoreboardCentre(bool replay)
    {
        if (ViewModel is null) return;
        var hasProb = ViewModel.WinProbVisibility == Visibility.Visible;
        VsMonogram.Visibility = hasProb ? Visibility.Collapsed : Visibility.Visible;
        EnemyPlaceholder.Visibility = ViewModel.EnemySummary is null ? Visibility.Visible : Visibility.Collapsed;

        if (!hasProb || !replay) return;
        // Al aparecer, los porcentajes cuentan desde 0 y la barra sale del 50 %.
        Motion.SetCountUpText(AllyPctText, "");
        Motion.SetCountUpText(AllyPctText, ViewModel.WinProbAlly);
        Motion.SetCountUpText(EnemyPctText, "");
        Motion.SetCountUpText(EnemyPctText, ViewModel.WinProbEnemy);
        UpdateWinBar(animate: true, from: 0.5);
    }

    // Barra enfrentada: la parte azul (aliados) crece o encoge hasta su % y el resto queda
    // en rojo; al cambiar, un destello la cruza una vez.
    private void UpdateWinBar(bool animate, double? from = null)
    {
        if (ViewModel is null) return;
        var target = System.Math.Clamp(ViewModel.AllyPct / 100.0, 0, 1);

        if (!animate || !Motion.Enabled)
        {
            WinBarScale.ScaleX = target;
            return;
        }

        var sb = new Storyboard();
        var grow = new DoubleAnimation
        {
            From = from,
            To = target,
            Duration = new Duration(System.TimeSpan.FromMilliseconds(900)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(grow, WinBarScale);
        Storyboard.SetTargetProperty(grow, "ScaleX");
        sb.Children.Add(grow);

        // Destello: cruza de izquierda a derecha con un fundido al entrar y al salir.
        var width = WinBarInner.ActualWidth > 0 ? WinBarInner.ActualWidth : 300;
        var shift = new DoubleAnimation
        {
            From = -WinBarSweep.Width,
            To = width,
            Duration = new Duration(System.TimeSpan.FromMilliseconds(1000)),
            BeginTime = System.TimeSpan.FromMilliseconds(250),
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(shift, WinBarSweepShift);
        Storyboard.SetTargetProperty(shift, "X");
        sb.Children.Add(shift);

        var glow = new DoubleAnimationUsingKeyFrames { BeginTime = System.TimeSpan.FromMilliseconds(250) };
        glow.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = System.TimeSpan.Zero, Value = 0 });
        glow.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = System.TimeSpan.FromMilliseconds(200), Value = 1 });
        glow.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = System.TimeSpan.FromMilliseconds(750), Value = 1 });
        glow.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = System.TimeSpan.FromMilliseconds(1000), Value = 0 });
        Storyboard.SetTarget(glow, WinBarSweep);
        Storyboard.SetTargetProperty(glow, "Opacity");
        sb.Children.Add(glow);

        sb.Begin();
    }

    // Recorta el destello a la barra (que no se salga por los extremos redondeados).
    private void OnWinBarSizeChanged(object sender, SizeChangedEventArgs e) =>
        WinBarInner.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };

    // ───────────────────────── Filas ─────────────────────────

    // Entrada escalonada de las filas cuando llegan datos (no al hacer scroll).
    private void OnRowContainerChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Phase != 0) return;
        if ((System.DateTime.UtcNow - _rowsArrivedAt).TotalMilliseconds > 1500) return;
        Motion.Reveal(args.ItemContainer, 40 + args.ItemIndex * 38, fromY: 14, durationMs: 480);
    }

    // Hover: la fila se eleva (sombra), hace un pequeño zoom centrado y se aclara.
    private void OnRowPointerEntered(object sender, PointerRoutedEventArgs e) => SetRowHover(sender, true);

    private void OnRowPointerExited(object sender, PointerRoutedEventArgs e) => SetRowHover(sender, false);

    private static void SetRowHover(object sender, bool on)
    {
        if (sender is not Grid row) return;
        foreach (var child in row.Children)
            if (child is FrameworkElement { Tag: "hover" } overlay)
                overlay.Opacity = on ? 1 : 0;

        if (on && Motion.Enabled)
        {
            row.CenterPoint = new Vector3((float)(row.ActualWidth / 2), (float)(row.ActualHeight / 2), 0f);
            row.Scale = new Vector3(1.008f, 1.008f, 1f);
            row.Translation = new Vector3(0f, -1f, 32f);
        }
        else
        {
            row.Scale = Vector3.One;
            row.Translation = Vector3.Zero;
        }
    }

    // Copia al portapapeles el nombre del jugador (sin el sufijo "(oculto)").
    private void OnCopyName(object sender, TappedRoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PlayerRowViewModel row) return;
        var name = row.StoredName.Length > 0 ? row.StoredName : row.Name;
        if (string.IsNullOrWhiteSpace(name)) return;
        var data = new DataPackage();
        data.SetText(name);
        Clipboard.SetContent(data);
        InteractionSounds.Current.Play(InteractionCue.Success, 0.78);
        ShowCopyToast($"Copiado: {name}");
        _copyToastTimer.Stop();
        _copyToastTimer.Start();
    }

    // Aviso de "copiado": sube y aparece; se va solo a los 3 s (o al tocarlo).
    private void ShowCopyToast(string message)
    {
        CopyToastText.Text = message;
        if (Motion.Enabled)
        {
            CopyToast.OpacityTransition ??= new ScalarTransition { Duration = System.TimeSpan.FromMilliseconds(180) };
            CopyToast.TranslationTransition ??= new Vector3Transition { Duration = System.TimeSpan.FromMilliseconds(220) };
        }
        CopyToast.IsHitTestVisible = true;
        CopyToast.Opacity = 1;
        CopyToast.Translation = new Vector3(0, 0, 32);

        // Lectores de pantalla: se anuncia como lo hacía el InfoBar.
        var peer = FrameworkElementAutomationPeer.FromElement(CopyToastText)
                   ?? FrameworkElementAutomationPeer.CreatePeerForElement(CopyToastText);
        peer?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted,
            AutomationNotificationProcessing.ImportantMostRecent, message, "rgv-copy-name");
    }

    private void HideCopyToast()
    {
        CopyToast.IsHitTestVisible = false;
        CopyToast.Opacity = 0;
        CopyToast.Translation = new Vector3(0, 10, 0);
    }

    private void OnCopyToastTapped(object sender, TappedRoutedEventArgs e)
    {
        _copyToastTimer.Stop();
        HideCopyToast();
    }

    // Abre el diálogo para marcar/anotar al jugador de la fila.
    private async void OnNotePlayer(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        if ((sender as FrameworkElement)?.DataContext is not PlayerRowViewModel row) return;

        // Selector de etiqueta en chips: índice 0 = sin etiqueta, luego el catálogo.
        var tags = PlayerTags.All;
        var current = tags.ToList().FindIndex(t => t.Key == row.NoteTag);
        var chips = new List<RadioButton>();
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        const int columns = 3;
        for (var c = 0; c < columns; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        for (var i = 0; i <= tags.Count; i++)
        {
            var tag = i == 0 ? null : tags[i - 1];
            var label = tag?.Label ?? "Sin etiqueta";
            var dot = new Ellipse { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center };
            if (tag is null)
            {
                dot.Stroke = (Brush)Application.Current.Resources["TextMidBrush"];
                dot.StrokeThickness = 1.2;
            }
            else
            {
                dot.Fill = new SolidColorBrush(tag.Color);
            }

            var chip = new RadioButton
            {
                Style = (Style)Resources["TagChipStyle"],
                GroupName = "rgv-player-tag",
                IsChecked = i == (current >= 0 ? current + 1 : 0),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 7,
                    Children = { dot, new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis } }
                }
            };
            AutomationProperties.SetName(chip, label);
            Grid.SetColumn(chip, i % columns);
            if (i / columns >= grid.RowDefinitions.Count)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(chip, i / columns);
            grid.Children.Add(chip);
            chips.Add(chip);
        }

        var noteBox = new TextBox
        {
            Header = "Nota",
            PlaceholderText = "Ej: AFK toda la partida, smurf evidente…",
            Text = row.RawNote,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 96,
            Margin = new Thickness(0, 18, 0, 0)
        };

        var content = new StackPanel
        {
            Width = 440,
            Children =
            {
                new TextBlock
                {
                    Text = "ETIQUETA",
                    Style = (Style)Application.Current.Resources["EyebrowTextStyle"],
                    Margin = new Thickness(0, 2, 0, 10)
                },
                grid,
                noteBox
            }
        };

        var dialog = new ContentDialog
        {
            Title = $"Marcar a {row.Name}",
            PrimaryButtonText = "Guardar",
            SecondaryButtonText = "Borrar marca",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
            Content = content
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            var selected = chips.FindIndex(c => c.IsChecked == true);
            var tag = selected > 0 ? tags[selected - 1].Key : "";
            ViewModel.SaveNote(row, tag, noteBox.Text);
            InteractionSounds.Current.Play(InteractionCue.Success, 0.78);
        }
        else if (result == ContentDialogResult.Secondary)
        {
            ViewModel.SaveNote(row, "", ""); // borra etiqueta y nota
            InteractionSounds.Current.Play(InteractionCue.Droplet, 0.72);
        }
    }

    // ───────────────────────── Estado vacío: radar ─────────────────────────

    private const float RadarCenter = 120f;      // lienzo de 240×240
    private const int IdleSweepMs = 4200;
    private const int QueueSweepMs = 1700;
    private static readonly Color IdleTint = Color.FromArgb(255, 184, 199, 219);  // acero frío
    private static readonly Color QueueTint = Color.FromArgb(255, 227, 179, 65);  // ámbar (QueueColor)

    // Ecos del radar: ángulo (grados, horario desde arriba) y distancia al centro (0–1).
    private static readonly (double Angle, double Radius)[] BlipSpots =
    {
        (38, 0.74), (118, 0.46), (204, 0.86), (292, 0.6)
    };

    private readonly List<SolidColorBrush> _sweepBrushes = new();
    private readonly List<Ellipse> _blips = new();
    private SolidColorBrush? _sweepEdgeBrush;
    private bool _radarBuilt;
    private bool _radarRunning;
    private bool? _radarQueueMode;
    private Storyboard? _radarDots;

    private void StartRadar()
    {
        BuildRadar();
        UpdateRadarMode();
        if (_radarRunning) return;
        _radarRunning = true;

        if (!Motion.Enabled)
        {
            // Sin animaciones: barrido quieto y ecos a media luz.
            foreach (var blip in _blips) blip.Opacity = 0.5;
            return;
        }

        StartSweep();
        Motion.Breathe(RadarCore, 0.85f, 1.05f, 2600);
        ElementCompositionPreview.GetElementVisual(RadarCore).CenterPoint = new Vector3(34, 34, 0);

        // Tres puntos que se encienden en secuencia junto al texto.
        var sb = new Storyboard();
        var dots = new[] { RadarDot1, RadarDot2, RadarDot3 };
        for (var i = 0; i < dots.Length; i++)
        {
            var anim = new DoubleAnimationUsingKeyFrames
            {
                RepeatBehavior = RepeatBehavior.Forever,
                BeginTime = System.TimeSpan.FromMilliseconds(i * 200)
            };
            anim.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = System.TimeSpan.Zero, Value = 0.25 });
            anim.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = System.TimeSpan.FromMilliseconds(300), Value = 1 });
            anim.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = System.TimeSpan.FromMilliseconds(700), Value = 0.25 });
            anim.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = System.TimeSpan.FromMilliseconds(1400), Value = 0.25 });
            Storyboard.SetTarget(anim, dots[i]);
            Storyboard.SetTargetProperty(anim, "Opacity");
            sb.Children.Add(anim);
        }
        _radarDots = sb;
        sb.Begin();
    }

    private void StopRadar()
    {
        if (!_radarRunning) return;
        _radarRunning = false;
        StopSweep();
        // Motion.StopComposition también para "Translation", que aquí no está activada
        // (lanzaría): se paran solo las dos animaciones de Breathe.
        var core = ElementCompositionPreview.GetElementVisual(RadarCore);
        core.StopAnimation("Opacity");
        core.StopAnimation("Scale");
        core.Opacity = 1f;
        core.Scale = Vector3.One;
        _radarDots?.Stop();
        _radarDots = null;
    }

    // Cola: barrido rápido y ámbar. Reposo: lento y acero.
    private void UpdateRadarMode()
    {
        if (!_radarBuilt) return;
        var queue = ViewModel?.IsQueueing == true;
        if (_radarQueueMode == queue) return;
        _radarQueueMode = queue;

        var tint = queue ? QueueTint : IdleTint;
        // Estela: cada cuña añade un poco de luz; donde se solapan todas (borde de ataque)
        // es más intensa, y se apaga hacia la cola.
        foreach (var brush in _sweepBrushes) brush.Color = WithAlpha(tint, queue ? (byte)12 : (byte)9);
        if (_sweepEdgeBrush is not null) _sweepEdgeBrush.Color = WithAlpha(tint, queue ? (byte)230 : (byte)170);
        foreach (var blip in _blips) blip.Fill = new SolidColorBrush(tint);
        RadarDiscInner.Color = WithAlpha(tint, queue ? (byte)46 : (byte)31);
        RadarDiscOuter.Color = WithAlpha(tint, (byte)5);
        RadarIcon.Foreground = queue
            ? new SolidColorBrush(tint)
            : (Brush)Application.Current.Resources["TextHiBrush"];

        if (_radarRunning && Motion.Enabled)
        {
            StopSweep();
            StartSweep();
        }
    }

    private void BuildRadar()
    {
        if (_radarBuilt) return;
        _radarBuilt = true;

        // Estela de 18 cuñas que arrancan todas en el borde de ataque (arriba) y se abren
        // 4° más cada una hacia atrás: sumadas imitan un degradado cónico sin costuras.
        const int slices = 18;
        const double step = 4;
        for (var i = 1; i <= slices; i++)
        {
            var brush = new SolidColorBrush(WithAlpha(IdleTint, 9));
            _sweepBrushes.Add(brush);
            RadarSweep.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = Wedge(i * step), Fill = brush });
        }

        _sweepEdgeBrush = new SolidColorBrush(WithAlpha(IdleTint, 170));
        RadarSweep.Children.Add(new Line
        {
            X1 = RadarCenter, Y1 = RadarCenter, X2 = RadarCenter, Y2 = 0,
            Stroke = _sweepEdgeBrush, StrokeThickness = 1.5
        });

        foreach (var (angle, radius) in BlipSpots)
        {
            var rad = angle * System.Math.PI / 180;
            var r = radius * RadarCenter;
            var blip = new Ellipse { Width = 7, Height = 7, Opacity = 0, Fill = new SolidColorBrush(IdleTint) };
            Canvas.SetLeft(blip, RadarCenter + r * System.Math.Sin(rad) - 3.5);
            Canvas.SetTop(blip, RadarCenter - r * System.Math.Cos(rad) - 3.5);
            RadarBlips.Children.Add(blip);
            _blips.Add(blip);
        }
    }

    // Cuña desde el centro: borde de ataque vertical hacia arriba y abierta `degrees`
    // hacia la izquierda (el barrido gira en sentido horario).
    private static Geometry Wedge(double degrees)
    {
        var rad = degrees * System.Math.PI / 180;
        var end = new Point(RadarCenter - RadarCenter * System.Math.Sin(rad),
                            RadarCenter - RadarCenter * System.Math.Cos(rad));
        var figure = new PathFigure { StartPoint = new Point(RadarCenter, RadarCenter), IsClosed = true };
        figure.Segments.Add(new LineSegment { Point = new Point(RadarCenter, 0) });
        figure.Segments.Add(new ArcSegment
        {
            Point = end,
            Size = new Size(RadarCenter, RadarCenter),
            SweepDirection = SweepDirection.Counterclockwise,
            IsLargeArc = degrees > 180
        });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }

    private void StartSweep()
    {
        var periodMs = _radarQueueMode == true ? QueueSweepMs : IdleSweepMs;
        var sweep = ElementCompositionPreview.GetElementVisual(RadarSweep);
        var compositor = sweep.Compositor;
        var linear = compositor.CreateLinearEasingFunction();
        var period = System.TimeSpan.FromMilliseconds(periodMs);

        sweep.CenterPoint = new Vector3(RadarCenter, RadarCenter, 0);
        var spin = compositor.CreateScalarKeyFrameAnimation();
        spin.InsertKeyFrame(0f, 0f);
        spin.InsertKeyFrame(1f, 360f, linear);
        spin.Duration = period;
        spin.IterationBehavior = AnimationIterationBehavior.Forever;
        sweep.StartAnimation("RotationAngleInDegrees", spin);

        // Cada eco se enciende justo cuando el borde de ataque pasa por su ángulo y se
        // apaga poco a poco (misma duración que una vuelta, así van sincronizados).
        for (var i = 0; i < _blips.Count; i++)
        {
            var visual = ElementCompositionPreview.GetElementVisual(_blips[i]);
            var fade = compositor.CreateScalarKeyFrameAnimation();
            foreach (var (t, v) in BlipKeyFrames(BlipSpots[i].Angle / 360.0))
                fade.InsertKeyFrame((float)t, (float)v, linear);
            fade.Duration = period;
            fade.IterationBehavior = AnimationIterationBehavior.Forever;
            visual.StartAnimation("Opacity", fade);
        }
    }

    private void StopSweep()
    {
        ElementCompositionPreview.GetElementVisual(RadarSweep).StopAnimation("RotationAngleInDegrees");
        foreach (var blip in _blips)
            ElementCompositionPreview.GetElementVisual(blip).StopAnimation("Opacity");
    }

    // Curva del eco a lo largo de una vuelta: sube en un 2 % de la vuelta y se apaga en un
    // 40 %. Se muestrea en sus puntos de quiebre (dando la vuelta por el final si hace falta).
    private static IEnumerable<(double T, double V)> BlipKeyFrames(double hit)
    {
        const double attack = 0.02, decay = 0.4;
        double Value(double t)
        {
            var d = ((t - hit) % 1 + 1) % 1;
            if (d < attack) return d / attack;
            if (d < attack + decay) return 1 - (d - attack) / decay;
            return 0;
        }

        var points = new SortedSet<double> { 0, 1, hit % 1, (hit + attack) % 1, (hit + attack + decay) % 1 };
        foreach (var t in points)
        {
            // Justo en un quiebre que da la vuelta, el valor del final de la vuelta (t = 1)
            // es el mismo que el del principio (t = 0).
            var v = t >= 1 ? Value(0.999999) : Value(t);
            yield return (t, v);
        }
    }

    // ───────────────────────── Utilidades ─────────────────────────

    private static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

    private static void AddLoop(Storyboard sb, DependencyObject target, string property,
        double from, double to, int beginMs, int durationMs)
    {
        var anim = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = new Duration(System.TimeSpan.FromMilliseconds(durationMs)),
            BeginTime = System.TimeSpan.FromMilliseconds(beginMs),
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, property);
        sb.Children.Add(anim);
    }
}
