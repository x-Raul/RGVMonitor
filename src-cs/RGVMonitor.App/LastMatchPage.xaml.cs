using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using RGVMonitor.App.ViewModels;
using RGVMonitor.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;

namespace RGVMonitor.App;

public sealed partial class LastMatchPage : Page
{
    private readonly DispatcherTimer _copyToastTimer = new()
    {
        Interval = System.TimeSpan.FromSeconds(3)
    };

    private LastMatchViewModel? _observed;
    private bool _kenBurnsRunning;
    private bool _spinning;
    private int _toastVersion;
    private EventHandler<object>? _trackingHandler;

    public LastMatchViewModel ViewModel { get; private set; } = new(new RGVMonitor.Core.PlayerNotesStore());

    public LastMatchPage()
    {
        InitializeComponent();
        _copyToastTimer.Tick += (_, _) =>
        {
            _copyToastTimer.Stop();
            HideCopyToast(animate: true);
        };
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is MainViewModel main)
        {
            ViewModel = main.LastMatchVm;
            ViewModel.UpdateServices(main.Services);
            Bindings.Update();
        }
        Observe(ViewModel);
        await ViewModel.EnsureLoadedAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _copyToastTimer.Stop();
        HideCopyToast(animate: false);
        Observe(null);
        StopLoops();
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        UpdateSpin();
        UpdateKenBurns();
        // Volver a la pestaña sin recarga en curso: el banner entra igualmente.
        if (!ViewModel.IsBusy) PlayBannerIntro();
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e) => StopLoops();

    private void StopLoops()
    {
        if (_kenBurnsRunning) { KenBurns.Stop(); _kenBurnsRunning = false; }
        if (_spinning) { ReloadSpin.Stop(); _spinning = false; }
        StopTracking();
    }

    // ───────────────────────── Estado del ViewModel ─────────────────────────

    private void Observe(LastMatchViewModel? vm)
    {
        if (_observed is not null) _observed.PropertyChanged -= OnViewModelPropertyChanged;
        _observed = vm;
        if (vm is not null) vm.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(LastMatchViewModel.IsBusy):
                UpdateSpin();
                // Al terminar de cargar, el banner hace su entrada (tras el siguiente layout).
                if (!ViewModel.IsBusy)
                    DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, PlayBannerIntro);
                break;
            case nameof(LastMatchViewModel.SummaryVisibility):
                UpdateKenBurns();
                break;
        }
    }

    /// Icono de Recargar girando mientras hay una carga en curso.
    private void UpdateSpin()
    {
        var spin = ViewModel.IsBusy && IsLoaded && Motion.Enabled;
        if (spin == _spinning) return;
        _spinning = spin;
        if (spin) ReloadSpin.Begin();
        else ReloadSpin.Stop();
    }

    /// Deriva lenta del mapa: solo con el banner visible y la página en pantalla.
    private void UpdateKenBurns()
    {
        var run = IsLoaded && ViewModel.SummaryVisibility == Visibility.Visible && Motion.Enabled;
        if (run == _kenBurnsRunning) return;
        _kenBurnsRunning = run;
        if (run) KenBurns.Begin();
        else KenBurns.Stop();
    }

    // ───────────────────────── Entrada del banner ─────────────────────────

    private void PlayBannerIntro()
    {
        if (!IsLoaded || ViewModel.SummaryVisibility != Visibility.Visible || !Motion.Enabled) return;

        // Las cifras vuelven a contar desde cero en cada carga (aunque no cambien).
        ReplayCount(AllyScoreText);
        ReplayCount(EnemyScoreText);
        ReplayCount(RrText);
        ReplayCount(SelfAcsText);
        ReplayCount(SelfAdrText);
        ReplayCount(SelfHsText);
        ReplayCount(SelfFirstKillsText);

        Motion.Reveal(BannerMeta, 0, 12, 520);
        Motion.Reveal(ResultWordHost, 40, 14, 640);
        TightenResultWord();
        Motion.Reveal(ScoreBlock, 150, 14, 600);
        Motion.Reveal(RankRow, 200, 12, 560);
        Motion.Reveal(StatTray, 280, 12, 560);
        WipeIn(ResultRule, 120, 1100);
    }

    private static void ReplayCount(TextBlock text)
    {
        var value = Motion.GetCountUpText(text);
        if (string.IsNullOrEmpty(value)) return;
        Motion.SetCountUpText(text, "");
        Motion.SetCountUpText(text, value);
    }

    /// La palabra del resultado entra muy espaciada y se "aprieta" hasta su tracking final.
    /// El contenedor se fija al ancho final para que el marcador de al lado no se mueva.
    private void TightenResultWord()
    {
        StopTracking();
        const int to = -10, from = 380;
        const double durationMs = 820;
        var word = ResultWord;

        word.CharacterSpacing = to;
        word.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        ResultWordHost.Width = Math.Ceiling(word.DesiredSize.Width);
        word.CharacterSpacing = from;

        var clock = Stopwatch.StartNew();
        _trackingHandler = (_, _) =>
        {
            var t = Math.Min(1, clock.Elapsed.TotalMilliseconds / durationMs);
            var eased = 1 - Math.Pow(1 - t, 4);
            word.CharacterSpacing = (int)Math.Round(from + (to - from) * eased);
            if (t >= 1) StopTracking();
        };
        CompositionTarget.Rendering += _trackingHandler;
    }

    private void StopTracking()
    {
        if (_trackingHandler is not null)
        {
            CompositionTarget.Rendering -= _trackingHandler;
            _trackingHandler = null;
        }
        ResultWord.CharacterSpacing = -10;
        ResultWordHost.Width = double.NaN;
    }

    /// Barrido horizontal de izquierda a derecha (escala X de 0 a 1).
    private static void WipeIn(UIElement element, int delayMs, int durationMs)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        visual.CenterPoint = Vector3.Zero;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));
        var wipe = compositor.CreateVector3KeyFrameAnimation();
        wipe.InsertKeyFrame(0f, new Vector3(0f, 1f, 1f));
        wipe.InsertKeyFrame(1f, Vector3.One, ease);
        wipe.Duration = TimeSpan.FromMilliseconds(durationMs);
        wipe.DelayTime = TimeSpan.FromMilliseconds(delayMs);
        wipe.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        visual.StartAnimation("Scale", wipe);
    }

    /// Al cambiar de mapa, la imagen nueva aparece con un fundido en vez de un corte.
    private void OnMapImageOpened(object sender, RoutedEventArgs e)
    {
        if (!Motion.Enabled) return;
        var visual = ElementCompositionPreview.GetElementVisual(MapImage);
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 0f);
        fade.InsertKeyFrame(1f, 1f);
        fade.Duration = TimeSpan.FromMilliseconds(700);
        visual.StartAnimation("Opacity", fade);
    }

    // ───────────────────────── Filas ─────────────────────────

    /// Posición de la fila en la tabla completa (aliados y luego rivales), para escalonar.
    private int RowIndex(LastMatchRowViewModel row)
    {
        var ally = ViewModel.AllyPlayers.IndexOf(row);
        if (ally >= 0) return ally;
        return ViewModel.AllyPlayers.Count + Math.Max(0, ViewModel.EnemyPlayers.IndexOf(row));
    }

    private int RowDelay(LastMatchRowViewModel row) => 160 + RowIndex(row) * 45;

    private void OnRowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not LastMatchRowViewModel row) return;
        Motion.Reveal(fe, RowDelay(row), 16, 520);
    }

    /// La barrita de ACS crece desde la izquierda hasta su proporción.
    private void OnAcsBarLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement bar || bar.DataContext is not LastMatchRowViewModel row) return;
        var ratio = (float)Math.Clamp(row.AcsRatio, 0, 1);
        var visual = ElementCompositionPreview.GetElementVisual(bar);
        visual.CenterPoint = Vector3.Zero;
        var target = new Vector3(ratio, 1f, 1f);
        if (!Motion.Enabled)
        {
            visual.Scale = target;
            return;
        }

        var compositor = visual.Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));
        var grow = compositor.CreateVector3KeyFrameAnimation();
        grow.InsertKeyFrame(0f, new Vector3(0f, 1f, 1f));
        grow.InsertKeyFrame(1f, target, ease);
        grow.Duration = TimeSpan.FromMilliseconds(900);
        grow.DelayTime = TimeSpan.FromMilliseconds(RowDelay(row) + 180);
        grow.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        visual.StartAnimation("Scale", grow);
    }

    private void OnRowPointerEntered(object sender, PointerRoutedEventArgs e) => SetRowHover(sender, 1);
    private void OnRowPointerExited(object sender, PointerRoutedEventArgs e) => SetRowHover(sender, 0);

    private static void SetRowHover(object sender, double opacity)
    {
        if (sender is Panel { Children.Count: > 0 } panel)
            panel.Children[0].Opacity = opacity;
    }

    // ───────────────────────── Funciones para x:Bind ─────────────────────────

    public static string Upper(string? text) => (text ?? "").ToUpper(CultureInfo.CurrentCulture);

    public static Color TintStrong(Color c) => Color.FromArgb(0x5C, c.R, c.G, c.B);
    public static Color TintSoft(Color c) => Color.FromArgb(0x24, c.R, c.G, c.B);
    public static Color TintClear(Color c) => Color.FromArgb(0x00, c.R, c.G, c.B);

    /// Respaldo sin conexión: hay jugadores (del historial) pero no hay marcador.
    public static Visibility OfflineVisibility(Visibility table, Visibility summary)
        => table == Visibility.Visible && summary != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;

    /// Ninguna partida registrada (y no se está cargando).
    public static Visibility EmptyVisibility(Visibility table, bool busy)
        => table != Visibility.Visible && !busy ? Visibility.Visible : Visibility.Collapsed;

    /// Primera carga, todavía sin nada que enseñar.
    public static Visibility LoadingVisibility(Visibility table, bool busy)
        => table != Visibility.Visible && busy ? Visibility.Visible : Visibility.Collapsed;

    // ───────────────────────── Acciones ─────────────────────────

    private void OnReloadClicked(object sender, RoutedEventArgs e) =>
        InteractionSounds.Current.Play(InteractionCue.Loading, 0.72);

    private void OnCopyName(object sender, TappedRoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not LastMatchRowViewModel row) return;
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

    private void ShowCopyToast(string message)
    {
        _toastVersion++;
        CopyToastText.Text = message;
        var wasHidden = CopyToast.Visibility != Visibility.Visible;
        CopyToast.Visibility = Visibility.Visible;
        if (wasHidden || Motion.Enabled) Motion.Reveal(CopyToast, 0, 16, 420);
    }

    private void HideCopyToast(bool animate)
    {
        var version = ++_toastVersion;
        if (CopyToast.Visibility != Visibility.Visible) return;
        if (!animate || !Motion.Enabled)
        {
            CopyToast.Visibility = Visibility.Collapsed;
            return;
        }

        var visual = ElementCompositionPreview.GetElementVisual(CopyToast);
        var compositor = visual.Compositor;
        ElementCompositionPreview.SetIsTranslationEnabled(CopyToast, true);
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1f, 0f);
        fade.Duration = TimeSpan.FromMilliseconds(220);
        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(1f, new Vector3(0f, 10f, 0f));
        slide.Duration = TimeSpan.FromMilliseconds(220);
        visual.StartAnimation("Opacity", fade);
        visual.StartAnimation("Translation", slide);
        batch.End();
        batch.Completed += (_, _) =>
        {
            if (version != _toastVersion) return; // se volvió a mostrar mientras se iba
            CopyToast.Visibility = Visibility.Collapsed;
            visual.Opacity = 1f;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
        };
    }

    // Mismo diálogo que en Partida, para marcar a quien se te pasó etiquetar.
    private async void OnNotePlayer(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not LastMatchRowViewModel row) return;

        var tags = PlayerTags.All;
        var radios = new RadioButtons { Header = "Etiqueta", MaxColumns = 2 };
        radios.Items.Add(TagOption("Sin etiqueta", null));
        foreach (var t in tags) radios.Items.Add(TagOption(t.Label, t.Color));
        var current = tags.ToList().FindIndex(t => t.Key == row.NoteTag);
        radios.SelectedIndex = current >= 0 ? current + 1 : 0;

        var noteBox = new TextBox
        {
            Header = "Nota",
            PlaceholderText = "Ej: AFK toda la partida, smurf evidente…",
            Text = row.RawNote,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 90
        };

        var dialog = new ContentDialog
        {
            Title = $"Marcar a {row.Name}",
            PrimaryButtonText = "Guardar",
            SecondaryButtonText = "Borrar marca",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
            Content = new StackPanel
            {
                Spacing = 16,
                MinWidth = 360,
                Children = { PlayerCard(row), radios, noteBox }
            }
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            ViewModel.SaveNote(row, radios.SelectedIndex > 0 ? tags[radios.SelectedIndex - 1].Key : "", noteBox.Text);
            InteractionSounds.Current.Play(InteractionCue.Success, 0.78);
        }
        else if (result == ContentDialogResult.Secondary)
        {
            ViewModel.SaveNote(row, "", "");
            InteractionSounds.Current.Play(InteractionCue.Droplet, 0.72);
        }
    }

    /// Opción del selector de etiqueta: punto de su color + nombre.
    private static FrameworkElement TagOption(string label, Color? color)
    {
        var dot = new Ellipse { Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center };
        if (color is Color c) dot.Fill = new SolidColorBrush(c);
        else
        {
            dot.Stroke = (Brush)Application.Current.Resources["TextLoBrush"];
            dot.StrokeThickness = 1.5;
        }
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { dot, new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center } }
        };
    }

    /// Cabecera del diálogo: el jugador que se va a marcar (agente, nombre, rango).
    private static FrameworkElement PlayerCard(LastMatchRowViewModel row)
    {
        var res = Application.Current.Resources;
        var avatar = new Border
        {
            Style = (Style)res["AvatarBorderStyle"],
            Child = new Image { Source = row.AgentIcon, Stretch = Stretch.UniformToFill }
        };
        var name = new TextBlock
        {
            Text = row.Name,
            Style = (Style)res[row.IsHiddenName ? "HiddenPlayerNameTextStyle" : "PlayerNameTextStyle"]
        };
        var caption = new TextBlock
        {
            Text = $"{row.Agent} · {row.RankName}",
            Style = (Style)res["CaptionTextStyle"]
        };
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { name, caption } };
        var stripe = new Rectangle
        {
            Style = (Style)res["TeamStripeStyle"],
            Fill = row.TeamBrush,
            Margin = new Thickness(0, 4, 0, 4)
        };

        var grid = new Grid { ColumnSpacing = 12, Padding = new Thickness(12, 10, 14, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(avatar, 1);
        Grid.SetColumn(text, 2);
        grid.Children.Add(stripe);
        grid.Children.Add(avatar);
        grid.Children.Add(text);

        return new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = (Brush)res["GlassInsetBrush"],
            BorderBrush = (Brush)res["HairlineBrush"],
            BorderThickness = new Thickness(1),
            Child = grid
        };
    }
}
