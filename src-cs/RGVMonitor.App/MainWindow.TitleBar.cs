using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI;

namespace RGVMonitor.App;

/// <summary>
/// Barra superior = barra de título de Windows. Toda la barra sirve para arrastrar la
/// ventana salvo las zonas interactivas (pestañas, contador de cola y botones), que se
/// declaran como "passthrough" en píxeles físicos y se recalculan cuando algo cambia de
/// tamaño o de sitio. También pinta los botones de ventana a juego y, si falta ancho,
/// oculta el nombre de la app (el logo y la versión se quedan).
/// </summary>
public sealed partial class MainWindow
{
    private double _wordmarkWidth;

    private void SetUpTitleBar()
    {
        var titleBar = AppWindow.TitleBar;
        titleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = Color.FromArgb(0xFF, 0xD9, 0xDE, 0xE6);
        titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0xFF, 0x6A, 0x73, 0x85);
        titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF);
        titleBar.ButtonHoverForegroundColor = Colors.White;
        titleBar.ButtonPressedBackgroundColor = Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF);
        titleBar.ButtonPressedForegroundColor = Colors.White;

        AppTitleBar.Loaded += (_, _) =>
        {
            UpdateTitleBarRegions();
            if (AppTitleBar.XamlRoot is { } root) root.Changed += (_, _) => UpdateTitleBarRegions();
        };
        AppTitleBar.SizeChanged += (_, _) => UpdateTitleBarRegions();
        BrandPanel.SizeChanged += (_, _) => UpdateTitleBarRegions();
        TabStrip.SizeChanged += (_, _) => UpdateTitleBarRegions();
        ActionsPanel.SizeChanged += (_, _) => UpdateTitleBarRegions();
        QueuePill.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => UpdateTitleBarRegions());
        AppWindow.Changed += (_, args) =>
        {
            if (args.DidSizeChange || args.DidPresenterChange) UpdateTitleBarRegions();
        };
    }

    private void UpdateTitleBarRegions()
    {
        if (AppTitleBar.XamlRoot is not { } xamlRoot) return;
        var scale = xamlRoot.RasterizationScale;

        // Hueco reservado para minimizar/maximizar/cerrar (cambia con el DPI).
        var inset = AppWindow.TitleBar.RightInset / scale;
        if (inset > 0 && Math.Abs(CaptionColumn.Width.Value - inset) > 0.5)
            CaptionColumn.Width = new GridLength(inset);

        UpdateCompactBrand();

        var rects = new List<RectInt32>();
        foreach (var element in new FrameworkElement[] { NavTabs, QueuePill, StreamButton, SoundButton, SettingsButton })
        {
            if (element.Visibility != Visibility.Visible || element.ActualWidth <= 0) continue;
            var bounds = element.TransformToVisual(null)
                .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            rects.Add(new RectInt32(
                (int)Math.Round(bounds.X * scale),
                (int)Math.Round(bounds.Y * scale),
                (int)Math.Round(bounds.Width * scale),
                (int)Math.Round(bounds.Height * scale)));
        }

        InputNonClientPointerSource.GetForWindowId(AppWindow.Id)
            .SetRegionRects(NonClientRegionKind.Passthrough, rects.ToArray());
    }

    // Con la ventana estrecha (o con el contador de cola visible) el nombre de la app se
    // oculta antes de que las pestañas y los botones lleguen a pisarse.
    private void UpdateCompactBrand()
    {
        var shown = Wordmark.Visibility == Visibility.Visible;
        if (shown && Wordmark.ActualWidth > 0)
            _wordmarkWidth = Wordmark.ActualWidth + BrandPanel.Spacing;
        if (_wordmarkWidth <= 0) return;

        const double dividerWidth = 35; // separador + márgenes
        const double minDragWidth = 40; // siempre queda algo de barra para arrastrar
        var brandWithoutName = BrandPanel.ActualWidth - (shown ? _wordmarkWidth : 0);
        var needed = BrandPanel.Margin.Left + brandWithoutName + _wordmarkWidth + dividerWidth
                     + TabStrip.ActualWidth + minDragWidth
                     + ActionsPanel.ActualWidth + ActionsPanel.Margin.Right + CaptionColumn.Width.Value;

        var show = AppTitleBar.ActualWidth >= needed;
        if (show != shown) Wordmark.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }
}
