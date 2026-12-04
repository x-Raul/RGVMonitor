using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using RGVMonitor.App.ViewModels;

namespace RGVMonitor.App;

public sealed partial class SkinsPage : Page
{
    public SkinsViewModel ViewModel { get; private set; } = new(null);

    // Estado del tablero ya pintado (para no repetir la entrada al recibir cada fila).
    private bool? _showingBoard;
    // Onda del estado vacío: null = parada; si no, su periodo en ms.
    private int? _wavePeriod;

    public SkinsPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            UpdateBoard();
            if (EmptyState.Visibility == Visibility.Visible) Motion.Reveal(EmptyState, 60);
        };
        Unloaded += (_, _) => StopWave();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var main = e.Parameter as MainViewModel;
        // VM compartido y persistente: si ya se cargó en esta partida, no recarga.
        Detach();
        ViewModel = main?.SkinsVm ?? new SkinsViewModel(null);
        Bindings.Update();
        Attach();
        UpdateBoard();
        await ViewModel.EnsureLoadedAsync(main?.CurrentMatchSig ?? "");
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        // El VM vive más que la página: soltar sus eventos.
        Detach();
        StopWave();
    }

    private void Attach()
    {
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.AllyRows.CollectionChanged += OnRowsChanged;
        ViewModel.EnemyRows.CollectionChanged += OnRowsChanged;
    }

    private void Detach()
    {
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.AllyRows.CollectionChanged -= OnRowsChanged;
        ViewModel.EnemyRows.CollectionChanged -= OnRowsChanged;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SkinsViewModel.Status) or nameof(SkinsViewModel.IsLoading))
            UpdateBoard();
    }

    // Se aplaza al siguiente turno del hilo de UI (y se agrupan las 10 altas): cambiar el
    // tablero dentro de la propia notificación hace fallar al ItemsRepeater al vaciarse.
    private bool _updateQueued;

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_updateQueued) return;
        _updateQueued = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            _updateQueued = false;
            UpdateBoard();
        });
    }

    // Tablero, estado vacío o carga, según haya jugadores.
    private void UpdateBoard()
    {
        var allies = ViewModel.AllyRows.Count;
        var enemies = ViewModel.EnemyRows.Count;
        var any = allies + enemies > 0;
        var loading = ViewModel.IsLoading;

        PillRing.IsActive = loading;
        PillRing.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        StatusPill.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        Legend.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        Motion.SetCountUpText(AllyCountText, allies.ToString(CultureInfo.InvariantCulture));
        Motion.SetCountUpText(EnemyCountText, enemies.ToString(CultureInfo.InvariantCulture));
        EnemyPlaceholder.Visibility = allies > 0 && enemies == 0 ? Visibility.Visible : Visibility.Collapsed;

        EmptyTitle.Text = loading ? "Cargando skins…" : "Sin jugadores a la vista";
        EmptyBody.Text = loading
            ? "Vandal, Phantom y Sheriff de cada jugador de la partida."
            : ViewModel.Status;

        if (_showingBoard != any)
        {
            _showingBoard = any;
            Board.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            EmptyState.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            if (!any && IsLoaded) Motion.Reveal(EmptyState, 40);
        }

        if (any || !IsLoaded) StopWave();
        else StartWave(loading ? 1300 : 2600);
    }

    // Entrada escalonada de las tarjetas; la columna enemiga entra un poco después,
    // como una ola que cruza el tablero.
    private void OnCardPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        var column = sender == EnemyRepeater ? 90 : 0;
        Motion.Reveal(args.Element, 60 + column + args.Index * 55);
    }

    // Al pasar por una casilla, la skin se acerca y se desliza un poco.
    private void OnTilePointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Grid tile) return;
        tile.BorderBrush = (Brush)Application.Current.Resources["GlassStrokeStrongBrush"];
        if (!Motion.Enabled || SkinImage(tile) is not { } image) return;
        image.CenterPoint = new Vector3((float)(image.ActualWidth / 2), (float)(image.ActualHeight / 2), 0f);
        image.Scale = new Vector3(1.12f, 1.12f, 1f);
        image.Translation = new Vector3(4f, -1f, 0f);
    }

    private void OnTilePointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Grid tile) return;
        tile.BorderBrush = (Brush)Application.Current.Resources["HairlineBrush"];
        if (SkinImage(tile) is not { } image) return;
        image.Scale = Vector3.One;
        image.Translation = Vector3.Zero;
    }

    private static Image? SkinImage(Panel tile) => tile.Children.OfType<Image>().FirstOrDefault();

    // ───────────── Onda del estado vacío ─────────────
    // Un brillo recorre el avatar y las tres casillas de la tarjeta fantasma, en bucle
    // (más rápido mientras carga). Composición: no ocupa el hilo de UI.

    private UIElement[] GhostGlows => new UIElement[] { GhostGlow0, GhostGlow1, GhostGlow2, GhostGlow3 };

    private void StartWave(int periodMs)
    {
        if (_wavePeriod == periodMs) return;
        _wavePeriod = periodMs;

        var index = 0;
        foreach (var glow in GhostGlows)
        {
            var visual = ElementCompositionPreview.GetElementVisual(glow);
            visual.StopAnimation("Opacity");
            if (!Motion.Enabled)
            {
                visual.Opacity = 0.45f;
                continue;
            }

            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.37f, 0f), new Vector2(0.63f, 1f));
            var pulse = compositor.CreateScalarKeyFrameAnimation();
            pulse.InsertKeyFrame(0f, 0f);
            pulse.InsertKeyFrame(0.28f, 1f, ease);
            pulse.InsertKeyFrame(0.7f, 0f, ease);
            pulse.InsertKeyFrame(1f, 0f);
            pulse.Duration = TimeSpan.FromMilliseconds(periodMs);
            pulse.DelayTime = TimeSpan.FromMilliseconds(index++ * periodMs * 0.09);
            pulse.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            pulse.IterationBehavior = AnimationIterationBehavior.Forever;
            visual.StartAnimation("Opacity", pulse);
        }
    }

    private void StopWave()
    {
        _wavePeriod = null;
        foreach (var glow in GhostGlows)
        {
            var visual = ElementCompositionPreview.GetElementVisual(glow);
            visual.StopAnimation("Opacity");
            visual.Opacity = 0f;
        }
    }
}
