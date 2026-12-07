using System.Collections.Specialized;
using System.ComponentModel;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using RGVMonitor.App.ViewModels;
using RGVMonitor.Core;
using Windows.System;

namespace RGVMonitor.App;

public sealed partial class RecentPage : Page
{
    public RecentViewModel ViewModel { get; private set; } = new(() => null);

    private Storyboard? _orbit;
    private string _shownState = "";

    public RecentPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            UpdateState();
            SearchBox.Focus(FocusState.Programmatic);
        };
        Unloaded += (_, _) => StopOrbit();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        // La conexión se consulta en cada búsqueda: así funciona aunque la pestaña se
        // abra antes de conectar con VALORANT (p.ej. justo al arrancar la app).
        var main = e.Parameter as MainViewModel;
        Detach();
        ViewModel = new RecentViewModel(() => main?.Services);
        Attach();
        Bindings.Update();
        UpdateState();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        Detach();
        StopOrbit();
    }

    private void Attach()
    {
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.Matches.CollectionChanged += OnMatchesChanged;
    }

    private void Detach()
    {
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.Matches.CollectionChanged -= OnMatchesChanged;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RecentViewModel.IsBusy) or nameof(RecentViewModel.HasSearched))
            UpdateState();
    }

    private void OnMatchesChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateState();

    // Resultados, "aún no has buscado", "sin resultados" o nada (buscando).
    private void UpdateState()
    {
        var state = ViewModel.Matches.Count > 0 ? "results"
            : ViewModel.IsBusy ? "busy"
            : ViewModel.HasSearched ? "none"
            : "intro";

        ResultsScroll.Visibility = state == "results" ? Visibility.Visible : Visibility.Collapsed;
        IntroState.Visibility = state == "intro" ? Visibility.Visible : Visibility.Collapsed;
        NoResultsState.Visibility = state == "none" ? Visibility.Visible : Visibility.Collapsed;

        if (state != _shownState && IsLoaded)
        {
            if (state == "intro") Motion.Reveal(IntroState, 40);
            else if (state == "none") Motion.Reveal(NoResultsState, 40);
        }
        _shownState = state;

        if (state == "intro" && IsLoaded) StartOrbit();
        else StopOrbit();
    }

    private void OnSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && ViewModel.SearchCommand.CanExecute(null))
        {
            PlaySearchCue();
            ViewModel.SearchCommand.Execute(null);
        }
    }

    private void OnSearchClicked(object sender, RoutedEventArgs e) => PlaySearchCue();

    private void PlaySearchCue() => InteractionSounds.Current.Play(
        string.IsNullOrWhiteSpace(ViewModel.Query) ? InteractionCue.Error : InteractionCue.Loading,
        0.72);

    // La barra se ilumina mientras el cuadro de texto tiene el foco.
    private void OnSearchFocusChanged(object sender, RoutedEventArgs e)
    {
        var focused = SearchBox.FocusState != FocusState.Unfocused;
        SearchShell.BorderBrush = (Brush)Application.Current.Resources[
            focused ? "GlassStrokeStrongBrush" : "GlassStrokeBrush"];
        SearchGlyph.Foreground = (Brush)Application.Current.Resources[
            focused ? "TextHiBrush" : "TextLoBrush"];
    }

    // ───────────── Desplegar un resultado ─────────────

    private void OnResultToggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton toggle || toggle.Parent is not Grid card) return;
        var expanded = toggle.IsChecked == true;

        if (FindTagged(toggle, "Chevron") is { } chevron)
        {
            chevron.CenterPoint = new Vector3((float)(chevron.ActualWidth / 2), (float)(chevron.ActualHeight / 2), 0f);
            if (!Motion.Enabled) chevron.RotationTransition = null;
            chevron.Rotation = expanded ? 180f : 0f;
        }
        toggle.CornerRadius = expanded ? new CornerRadius(16, 16, 0, 0) : new CornerRadius(16);

        var body = card.Children.OfType<FrameworkElement>().FirstOrDefault(c => "Body".Equals(c.Tag));
        if (body is null) return;
        body.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        InteractionSounds.Current.Play(InteractionCue.Toggle, 0.45);
        if (!expanded) return;

        // Entrada del panel y de cada encuentro, escalonada de arriba abajo.
        Motion.Reveal(body, 0, 10, 380);
        body.UpdateLayout();
        if (FindTagged(body, "Timeline") is ItemsControl timeline)
        {
            for (var i = 0; i < timeline.Items.Count; i++)
                if (timeline.ContainerFromIndex(i) is UIElement row)
                    Motion.Reveal(row, 70 + i * 45, 8, 420);
        }
    }

    private static FrameworkElement? FindTagged(DependencyObject root, string tag)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe && tag.Equals(fe.Tag)) return fe;
            if (FindTagged(child, tag) is { } found) return found;
        }
        return null;
    }

    // ───────────── Órbita del estado inicial ─────────────

    private void StartOrbit()
    {
        if (_orbit is not null || !Motion.Enabled) return;
        var spin = new DoubleAnimation
        {
            From = 0,
            To = 360,
            Duration = TimeSpan.FromSeconds(9),
            RepeatBehavior = RepeatBehavior.Forever,
        };
        Storyboard.SetTarget(spin, OrbitRotation);
        Storyboard.SetTargetProperty(spin, "Angle");
        _orbit = new Storyboard();
        _orbit.Children.Add(spin);
        _orbit.Begin();
        Motion.Breathe(IntroHalo, 0.45f, 1.05f, 3600);
    }

    private void StopOrbit()
    {
        if (_orbit is null) return;
        _orbit.Stop();
        _orbit = null;
        // StopComposition también para "Translation", que falla si nunca se activó.
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(IntroHalo, true);
        Motion.StopComposition(IntroHalo);
    }
}
