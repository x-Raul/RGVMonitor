using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using RGVMonitor.App.Demo;
using RGVMonitor.App.ViewModels;
using RGVMonitor.Core;
using RGVMonitor.Core.Overlay;

namespace RGVMonitor.App;

public sealed partial class MainWindow : Window
{
    private readonly InteractionSounds _sounds = InteractionSounds.Current;
    private readonly RailIcons _icons = new();

    public MainViewModel ViewModel { get; }

    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(ExtractWindowIcon());
        VersionText.Text = $"v{AppVersion.Number}";
        AutomationProperties.SetName(VersionBadge, $"Versión {AppVersion.Number}");
        Title = $"RG Valorant Monitor v{AppVersion.Number}";
        SizeToFitFullMatch();
        SetUpTitleBar();

        ViewModel = new MainViewModel(DispatcherQueue);
        Bindings.Update();
        ViewModel.TaggedAlliesDetected += OnTaggedAlliesDetected;
        ViewModel.MatchFound += OnMatchFound;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        _ = ViewModel.InitializeAsync();
        _ = _sounds.PrimeAsync();
        UpdateSoundItem(animate: false);
        Closed += (_, _) =>
        {
            ViewModel.TaggedAlliesDetected -= OnTaggedAlliesDetected;
            ViewModel.MatchFound -= OnMatchFound;
            ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _sounds.Dispose();
        };

        ContentFrame.Navigate(typeof(MatchPage), ViewModel, new EntranceNavigationTransitionInfo());
        SetUpTabs();
        SetUpShortcuts();
        // La pestaña inicial se marca ya cargada la ventana: antes, las animaciones de
        // color de la etiqueta y del icono no llegan a aplicarse.
        Root.Loaded += (_, _) =>
        {
            if (NavTabs.SelectedIndex < 0 && ContentFrame.CurrentSourcePageType == typeof(MatchPage))
                NavTabs.SelectedIndex = 0;
        };

        // Luz ambiental y piloto de estado según la partida. Con la ventana en segundo
        // plano (jugando) se congela todo lo que se mueve para no gastar GPU.
        UpdateGameState();
        Activated += OnWindowActivated;

        // Overlays: apagados salvo que el usuario los encendiera antes. Fijar IsOn
        // dispara Toggled, que es quien arranca el servidor.
        Closed += (_, _) => _overlayServer?.Dispose();
        TwitchChannelBox.Text = _overlaySettings.LoadTwitchChannel();
        OverlayToggle.IsOn = _overlaySettings.LoadEnabled();
        UpdateOverlayUi();
    }

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    // ───────────── Pestañas ─────────────

    // Orden de las pestañas (decide hacia dónde se desliza la página). Ajustes vive a la
    // derecha del todo, así que volver de Ajustes a cualquier pestaña desliza desde la izquierda.
    private const int SettingsOrder = 4;
    private int _currentOrder;

    private TabIndicator? _tabPill;
    private readonly Dictionary<ListViewItem, SolidColorBrush> _tabLabels = new();
    private readonly HashSet<ListViewItem> _hoveredTabs = new();

    private static (Canvas Icon, TextBlock Label)? TabParts(ListViewItem item) =>
        item.Content is StackPanel { Children: [Viewbox { Child: Canvas icon }, TextBlock label] }
            ? (icon, label)
            : null;

    private void SetUpTabs()
    {
        _tabPill = new TabIndicator(TabPillHost, RailIcons.HoverColor);
        foreach (var item in NavTabs.Items.OfType<ListViewItem>())
        {
            if (TabParts(item) is not { } parts) continue;
            var brush = new SolidColorBrush(RailIcons.IdleColor);
            parts.Label.Foreground = brush;
            _tabLabels[item] = brush;
            Motion.SetPressFeedback(item, true);

            item.PointerEntered += (_, _) => SetTabHover(item, true);
            item.PointerExited += (_, _) => SetTabHover(item, false);
            item.PointerCanceled += (_, _) => SetTabHover(item, false);
        }

        // Si cambia el tamaño de la tira (fuente cargada, DPI…) la píldora se recoloca sin animar.
        TabStrip.SizeChanged += (_, _) =>
        {
            if (_tabPill.IsShown) MoveTabPill(animate: false);
        };
    }

    private void SetTabHover(ListViewItem item, bool hover)
    {
        if (hover) _hoveredTabs.Add(item);
        else _hoveredTabs.Remove(item);
        if (item.IsSelected || TabParts(item) is not { } parts) return;
        RailIcons.AnimateBrush(_tabLabels[item], hover ? RailIcons.HoverColor : RailIcons.IdleColor, 0, hover ? 120 : 200);
        _icons.SetHover(parts.Icon, hover);
    }

    private void NavTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateTabs();

        var (page, order) = ((NavTabs.SelectedItem as ListViewItem)?.Tag as string) switch
        {
            "match" => (typeof(MatchPage), 0),
            "skins" => (typeof(SkinsPage), 1),
            "last" => (typeof(LastMatchPage), 2),
            "recent" => (typeof(RecentPage), 3),
            _ => ((Type?)null, -1)
        };

        if (page is null) return;
        if (ContentFrame.CurrentSourcePageType == page)
        {
            _currentOrder = order;
            return;
        }

        var transition = new SlideNavigationTransitionInfo
        {
            Effect = order > _currentOrder
                ? SlideNavigationTransitionEffect.FromRight
                : SlideNavigationTransitionEffect.FromLeft
        };
        _currentOrder = order;
        ContentFrame.Navigate(page, ViewModel, transition);
        SetSettingsActive(false);
        _sounds.Play(InteractionCue.Page, 0.72);
    }

    // La pestaña activa se pinta en tinta sobre la píldora (con un pelo de retraso, para
    // que el cambio coincida con la llegada de la píldora); el resto vuelve a gris.
    private void UpdateTabs()
    {
        foreach (var item in NavTabs.Items.OfType<ListViewItem>())
        {
            if (TabParts(item) is not { } parts) continue;
            var selected = item.IsSelected;
            var rest = _hoveredTabs.Contains(item) ? RailIcons.HoverColor : RailIcons.IdleColor;
            RailIcons.AnimateBrush(_tabLabels[item], selected ? RailIcons.SelectedColor : rest,
                selected ? 110 : 0, selected ? 200 : 160);
            _icons.SetSelected(parts.Icon, item.Tag as string, selected, delayMs: selected ? 110 : 0);
        }
        MoveTabPill(animate: true);
    }

    private void MoveTabPill(bool animate)
    {
        if (_tabPill is null) return;
        if (NavTabs.SelectedItem is not ListViewItem item)
        {
            _tabPill.Hide();
            return;
        }

        if (item.ActualWidth == 0)
        {
            // Aún sin layout (selección inicial): reintentar tras la primera pasada.
            void OnLayout(object? s, object e)
            {
                NavTabs.LayoutUpdated -= OnLayout;
                MoveTabPill(animate);
            }
            NavTabs.LayoutUpdated += OnLayout;
            return;
        }

        var bounds = item.TransformToVisual(TabPillHost)
            .TransformBounds(new Rect(0, 0, item.ActualWidth, item.ActualHeight));
        _tabPill.MoveTo(bounds.Left, bounds.Right, animate);
    }

    // Al encontrar partida (selección de agente o inicio) se vuelve a la pestaña
    // Partida desde cualquier otra, Ajustes incluido.
    private void OnMatchFound()
    {
        if (NavTabs.SelectedIndex != 0) NavTabs.SelectedIndex = 0;
    }

    // ───────────── Atajos de teclado ─────────────

    // Ctrl+1…4 cambian de pestaña y Ctrl+, abre Ajustes.
    private void SetUpShortcuts()
    {
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        for (var i = 0; i < 4; i++)
        {
            var index = i;
            AddShortcut(VirtualKey.Number1 + i, () => NavTabs.SelectedIndex = index);
            AddShortcut(VirtualKey.NumberPad1 + i, () => NavTabs.SelectedIndex = index);
        }
        AddShortcut((VirtualKey)188, OpenSettings); // 188 = tecla de la coma (VK_OEM_COMMA)

        // Modo demo (--demo / RGV_DEMO=1): Ctrl+Shift+D recorre reposo → cola →
        // selección de agente → partida en la pestaña Partida.
        if (DemoMode.IsEnabled)
        {
            Title += " · DEMO";
            AddShortcut(VirtualKey.D, ViewModel.CycleDemoState, VirtualKeyModifiers.Shift);
        }
    }

    private void AddShortcut(VirtualKey key, Action action, VirtualKeyModifiers extra = VirtualKeyModifiers.None)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = VirtualKeyModifiers.Control | extra };
        accelerator.Invoked += (_, args) =>
        {
            args.Handled = true;
            action();
        };
        Root.KeyboardAccelerators.Add(accelerator);
    }

    // ───────────── Ajustes ─────────────

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => OpenSettings();

    // Ajustes no es una pestaña: al abrirlo se deseleccionan las pestañas (la píldora se
    // recoge y se apaga), el engranaje se queda iluminado y da media vuelta.
    private void OpenSettings()
    {
        if (ContentFrame.CurrentSourcePageType == typeof(SettingsPage)) return;
        NavTabs.SelectedIndex = -1;
        _currentOrder = SettingsOrder;
        ContentFrame.Navigate(typeof(SettingsPage), this, new DrillInNavigationTransitionInfo());
        SetSettingsActive(true);
        _sounds.Play(InteractionCue.Page, 0.72);
    }

    private void SetSettingsActive(bool active)
    {
        if (active)
        {
            SettingsIcon.Foreground = Res("TextHiBrush");
            SettingsButton.Background = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
        }
        else
        {
            SettingsIcon.ClearValue(IconElement.ForegroundProperty);
            SettingsButton.ClearValue(Control.BackgroundProperty);
        }

        if (!active || !Motion.Enabled || SettingsIcon.RenderTransform is not RotateTransform rotate) return;
        var storyboard = new Storyboard();
        var spin = new DoubleAnimation
        {
            To = rotate.Angle + 180,
            Duration = TimeSpan.FromMilliseconds(520),
            EasingFunction = new BackEase { Amplitude = 0.25, EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(spin, rotate);
        Storyboard.SetTargetProperty(spin, "Angle");
        storyboard.Children.Add(spin);
        storyboard.Begin();
    }

    // ───────────── Estado de la partida (fondo + piloto) ─────────────

    private SolidColorBrush? _lampBrush;
    private AmbientMood? _lampMood;

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(MainViewModel.IsLive) or nameof(MainViewModel.IsQueueing)
            or nameof(MainViewModel.EnemySummary))) return;
        if (DispatcherQueue.HasThreadAccess) UpdateGameState();
        else DispatcherQueue.TryEnqueue(UpdateGameState);
    }

    private void UpdateGameState()
    {
        var mood = ViewModel.IsLive
            ? ViewModel.EnemySummary is null ? AmbientMood.AgentSelect : AmbientMood.InGame
            : ViewModel.IsQueueing ? AmbientMood.Queue : AmbientMood.Idle;
        Backdrop.Mood = mood;
        UpdateStatusLamp(mood);
    }

    // En segundo plano (jugando) se congela todo lo que late: la deriva del fondo y el
    // piloto. Al volver al frente, siguen.
    private void OnWindowActivated(object sender, WindowActivatedEventArgs e)
    {
        var active = e.WindowActivationState != WindowActivationState.Deactivated;
        Backdrop.SetActive(active);
        var lamp = ElementCompositionPreview.GetElementVisual(StatusDot);
        foreach (var property in new[] { "Opacity", "Scale" })
        {
            var controller = lamp.TryGetAnimationController(property);
            if (controller is null) continue;
            if (active) controller.Resume();
            else controller.Pause();
        }
    }

    // Piloto junto al logo: gris sin partida, ámbar buscando, rojo latiendo en directo.
    private void UpdateStatusLamp(AmbientMood mood)
    {
        var live = mood is AmbientMood.AgentSelect or AmbientMood.InGame;
        var key = live ? AmbientMood.InGame : mood;
        if (_lampMood == key) return;
        var first = _lampMood is null;
        _lampMood = key;

        var color = key switch
        {
            AmbientMood.Queue => (Color)Application.Current.Resources["QueueColor"],
            AmbientMood.InGame => (Color)Application.Current.Resources["EnemyColor"],
            _ => ((SolidColorBrush)Res("TextLoBrush")).Color,
        };
        if (_lampBrush is null)
        {
            _lampBrush = new SolidColorBrush(color);
            StatusDot.Fill = _lampBrush;
        }
        else if (!first)
        {
            RailIcons.AnimateBrush(_lampBrush, color, 0, 320);
        }

        AutomationProperties.SetName(StatusLamp, key switch
        {
            AmbientMood.Queue => "Buscando partida",
            AmbientMood.InGame => "En directo",
            _ => "Sin partida en curso",
        });

        if (!live)
        {
            // (Motion.StopComposition también para "Translation", que aquí no está activada.)
            var visual = ElementCompositionPreview.GetElementVisual(StatusDot);
            visual.StopAnimation("Opacity");
            visual.StopAnimation("Scale");
            visual.Opacity = 1f;
            visual.Scale = System.Numerics.Vector3.One;
            return;
        }
        if (StatusDot.IsLoaded) Motion.Breathe(StatusDot, 0.35f, 1.3f, 1500);
        else StatusDot.Loaded += BreatheWhenLoaded;
    }

    private void BreatheWhenLoaded(object sender, RoutedEventArgs e)
    {
        StatusDot.Loaded -= BreatheWhenLoaded;
        if (_lampMood == AmbientMood.InGame) Motion.Breathe(StatusDot, 0.35f, 1.3f, 1500);
    }

    // ───────────── Overlays de OBS ─────────────

    private readonly OverlaySettings _overlaySettings = new();
    private OverlayServer? _overlayServer;
    private NowPlayingReader? _musicReader;

    private static readonly (string Label, string Query)[] OverlayWidgets =
    {
        ("Todo (1920×1080)", "all"),
        ("Contador de cola", "queue"),
        ("Selección de agente", "pregame"),
        ("Marcador + momentum", "score"),
        ("Rango y sesión", "session"),
        ("Fin de partida", "mvp"),
        ("Reencuentros", "nemesis"),
        ("Avisos de evento", "toast"),
        ("Chat de Twitch", "chat"),
        ("Música", "music")
    };

    private void TwitchChannelBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _overlaySettings.SaveTwitchChannel(TwitchChannelBox.Text);

        // OBS se entera al dejar de escribir, no con cada letra.
        if (_twitchTimer is null)
        {
            _twitchTimer = DispatcherQueue.CreateTimer();
            _twitchTimer.Interval = TimeSpan.FromMilliseconds(800);
            _twitchTimer.IsRepeating = false;
            _twitchTimer.Tick += (_, _) => _overlayServer?.PublishOptions();
        }
        _twitchTimer.Stop();
        _twitchTimer.Start();
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _twitchTimer;

    // Canal cambiado desde el configurador del navegador: se refleja aquí.
    private void OnOverlayOptionsChanged(OverlayOptions options)
        => DispatcherQueue.TryEnqueue(() =>
        {
            if (_overlayServer?.IsRunning == true) _musicReader?.SetMode(options.Music);
            if (OverlaySettings.CleanChannel(TwitchChannelBox.Text) != options.Twitch)
                TwitchChannelBox.Text = options.Twitch;
        });

    private void OverlayToggle_Toggled(object sender, RoutedEventArgs e)
    {
        var on = OverlayToggle.IsOn;
        _overlaySettings.SaveEnabled(on);
        string? error = null;

        if (on)
        {
            if (_overlayServer is null)
            {
                _overlayServer = new OverlayServer(ViewModel.Overlay, settings: _overlaySettings);
                _overlayServer.OptionsChanged += OnOverlayOptionsChanged;
            }
            try { _overlayServer.Start(); }
            catch (Exception ex) { error = ex.Message; }
        }
        else
        {
            _overlayServer?.Stop();
        }

        var running = _overlayServer?.IsRunning == true;
        ViewModel.SetOverlayEnabled(running);
        // La música solo se escucha con los overlays encendidos.
        if (running) _musicReader ??= new NowPlayingReader(ViewModel.Overlay);
        _musicReader?.SetMode(running ? _overlaySettings.LoadOptions().Music : MusicFilter.Off);
        if (on && !running)
        {
            // Sin servidor no tiene sentido alimentar el hub: se vuelve a apagar.
            OverlayToggle.IsOn = false;
            OverlayStatus.Text = $"No se pudo abrir el puerto {OverlayServer.DefaultPort}: {error}";
            return;
        }
        UpdateOverlayUi();
    }

    private void UpdateOverlayUi()
    {
        var running = _overlayServer?.IsRunning == true;
        OverlayHelpButton.IsEnabled = running;
        OverlayLinksSection.Visibility = running ? Visibility.Visible : Visibility.Collapsed;

        // El icono de Stream se enciende en blanco con un punto "en el aire".
        StreamLiveDot.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        if (running) StreamIcon.Foreground = Res("TextHiBrush");
        else StreamIcon.ClearValue(IconElement.ForegroundProperty);
        ToolTipService.SetToolTip(StreamButton, running ? "Stream · overlays activos" : "Stream");

        OverlayStatus.Text = running
            ? "Copia una URL y pégala una vez en OBS → Fuente de navegador."
            : "Desactivado: la app no abre ningún puerto ni hace llamadas extra.";

        OverlayLinks.Children.Clear();
        if (!running) return;
        foreach (var (label, query) in OverlayWidgets)
        {
            // Canal y demás opciones las pone el servidor: la URL no cambia al tocarlas.
            OverlayLinks.Children.Add(CreateOverlayRow(label, $"{_overlayServer!.BaseUrl}overlay?w={query}"));
        }
    }

    // Fila de un widget: nombre, URL (sin "http://", entera en el tooltip) y copiar.
    private Grid CreateOverlayRow(string label, string url)
    {
        var copyIcon = new FontIcon { Glyph = "", FontSize = 13 };
        var copy = new Button
        {
            Style = (Style)Application.Current.Resources["IconButtonStyle"],
            Content = copyIcon,
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
        };
        Motion.SetPressFeedback(copy, true);
        AutomationProperties.SetName(copy, $"Copiar URL de {label}");
        ToolTipService.SetToolTip(copy, "Copiar URL");
        copy.Click += (_, _) =>
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(url);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            OverlayStatus.Text = $"Copiada: {url}";

            // Confirmación breve: el icono pasa a ✓ y vuelve.
            copyIcon.Glyph = "";
            copyIcon.Foreground = Res("StatGoodBrush");
            var timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(1400);
            timer.IsRepeating = false;
            timer.Tick += (t, _) =>
            {
                t.Stop();
                copyIcon.Glyph = "";
                copyIcon.ClearValue(IconElement.ForegroundProperty);
            };
            timer.Start();
        };

        var name = new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Res("TextHiBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var link = new TextBlock
        {
            // Lo que distingue cada widget es la ruta ("/overlay?w=…"); la URL entera va en el tooltip.
            Text = url.StartsWith(_overlayServer!.BaseUrl) ? "/" + url[_overlayServer.BaseUrl.Length..] : url,
            FontSize = 11.5,
            Foreground = Res("TextLoBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTipService.SetToolTip(link, url);

        var row = new Grid
        {
            ColumnSpacing = 10,
            Padding = new Thickness(12, 3, 4, 3),
            CornerRadius = new CornerRadius(10),
            Background = Res("GlassInsetBrush"),
            BorderBrush = Res("HairlineBrush"),
            BorderThickness = new Thickness(1),
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(146) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(link, 1);
        Grid.SetColumn(copy, 2);
        row.Children.Add(name);
        row.Children.Add(link);
        row.Children.Add(copy);
        return row;
    }

    private async void OverlayHelpButton_Click(object sender, RoutedEventArgs e)
    {
        if (_overlayServer?.IsRunning == true)
            await Launcher.LaunchUriAsync(new Uri(_overlayServer.BaseUrl));
    }

    // ───────────── Ventana ─────────────

    // Tamaño inicial pensado para ver las 10 filas de una partida sin hacer scroll,
    // limitado al área de trabajo de la pantalla y centrado en ella.
    private void SizeToFitFullMatch()
    {
        const int preferredWidth = 1440;
        const int preferredHeight = 840;

        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
            AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
        var scale = GetDpiForWindow(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id)) / 96.0;

        var width = Math.Min((int)(preferredWidth * scale), area.Width);
        var height = Math.Min((int)(preferredHeight * scale), area.Height);
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
            area.X + (area.Width - width) / 2,
            area.Y + (area.Height - height) / 2,
            width, height));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    private static string ExtractWindowIcon()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RGVMonitor");
        var iconPath = Path.Combine(directory, "icon.ico");
        Directory.CreateDirectory(directory);

        using var source = typeof(MainWindow).Assembly
            .GetManifestResourceStream("RGVMonitor.App.icon.ico")
            ?? throw new InvalidOperationException("No se encontró el icono integrado.");
        using var destination = File.Create(iconPath);
        source.CopyTo(destination);

        return iconPath;
    }

    // ───────────── Sonidos ─────────────

    private void SoundButton_Click(object sender, RoutedEventArgs e)
    {
        var enable = !_sounds.IsEnabled;
        if (enable)
        {
            _sounds.SetEnabled(true);
            _sounds.Play(InteractionCue.Toggle);
        }
        else
        {
            _sounds.Play(InteractionCue.Toggle);
            _sounds.SetEnabled(false);
        }

        UpdateSoundItem(animate: true);
    }

    private void OnTaggedAlliesDetected(int count) =>
        _sounds.Play(InteractionCue.Error, count > 1 ? 0.9 : 0.82);

    private void UpdateSoundItem(bool animate)
    {
        var enabled = _sounds.IsEnabled;
        ToolTipService.SetToolTip(SoundButton, enabled ? "Sonidos" : "Silencio");
        AutomationProperties.SetName(SoundButton,
            enabled ? "Desactivar sonidos de interacción" : "Activar sonidos de interacción");
        _icons.SetSound(SoundIcon, enabled, animate);
    }
}
