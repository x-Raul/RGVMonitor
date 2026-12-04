using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace RGVMonitor.App;

/// Estado de la partida que tiñe la luz del fondo.
public enum AmbientMood
{
    /// Menús / sin juego: acero frío muy tenue con un toque coral.
    Idle,
    /// Buscando partida: ámbar que respira.
    Queue,
    /// Selección de agente: domina el azul aliado.
    AgentSelect,
    /// En partida: azul aliado a la izquierda contra rojo enemigo a la derecha.
    InGame,
}

/// <summary>
/// Fondo de la ventana: tinta, tres halos de luz enormes y difusos que derivan muy
/// despacio, una retícula de puntos casi invisible y una viñeta. El color de los halos
/// cuenta el estado de la partida y cambia con un fundido de ~1,2 s.
///
/// Todo son visuales de composición: ni temporizadores ni trabajo en el hilo de UI. En
/// reposo el fondo está quieto y no cuesta nada; solo se mueve a ratos:
/// - al activar la ventana o cambiar de estado, cada halo se desliza un tramo de su
///   recorrido (~7 s) y se para;
/// - en cola, los halos respiran unas pocas veces (no en bucle infinito).
/// Motivo: la composición de WinUI 3 corre en el proceso de la app y mover halos del
/// tamaño de la ventana obliga a repintarla entera en cada fotograma (medido: ~19 % de un
/// núcleo con una deriva continua). Esta app convive con el juego, así que nada de bucles
/// eternos a pantalla completa. Con las animaciones de Windows desactivadas, todo quieto.
/// </summary>
public sealed partial class AmbientBackdrop : Grid
{
    // Caída de cada halo (posición del stop, fracción de la intensidad): una campana
    // suave para que nunca se vea el borde del círculo.
    private static readonly (float Offset, float Weight)[] Falloff =
    [
        (0f, 1f), (0.18f, 0.84f), (0.4f, 0.52f), (0.62f, 0.22f), (0.82f, 0.06f), (1f, 0f),
    ];

    private readonly record struct Tone(Color Color, float Intensity);

    // Halo 0: arriba a la izquierda (aliados); 1: a la derecha (enemigos); 2: abajo, acento.
    private static Tone[] Palette(AmbientMood mood) => mood switch
    {
        AmbientMood.Queue =>
            [new(Rgb(0xE3B341), 0.19f), new(Rgb(0xD98A2B), 0.14f), new(Rgb(0xE3B341), 0.10f)],
        AmbientMood.AgentSelect =>
            [new(Rgb(0x4C97ED), 0.26f), new(Rgb(0x2F66B3), 0.16f), new(Rgb(0x4C97ED), 0.08f)],
        AmbientMood.InGame =>
            [new(Rgb(0x4C97ED), 0.25f), new(Rgb(0xEE4D4D), 0.20f), new(Rgb(0x7D8AA3), 0.05f)],
        _ =>
            [new(Rgb(0x7088AD), 0.16f), new(Rgb(0x4A5A78), 0.19f), new(Rgb(0xFF4F68), 0.055f)],
    };

    private sealed record GlowLayout(Vector2 Anchor, Vector2 Size, Vector2[] Drift, int PeriodMs);

    // Posición (relativa a la ventana), tamaño (relativo) y recorrido de deriva (DIPs).
    private static readonly GlowLayout[] Layouts =
    [
        new(new(0.08f, 0.22f), new(0.95f, 1.30f), [new(0, 0), new(70, 36), new(24, 84), new(-46, 40)], 30000),
        new(new(0.95f, 0.70f), new(0.90f, 1.25f), [new(0, 0), new(-80, -24), new(-34, -70), new(44, -36)], 38000),
        new(new(0.52f, 1.08f), new(1.00f, 0.78f), [new(0, 0), new(90, -14), new(0, -38), new(-90, -14)], 46000),
    ];

    private sealed class Glow
    {
        public required ContainerVisual Anchor;
        public required SpriteVisual Sprite;
        public required CompositionColorGradientStop[] Stops;
        public required Color[] Current;
    }

    private const float DotTileDip = 160f;
    private const int DotStepDip = 20;

    private Compositor? _compositor;
    private ContainerVisual? _root;
    private ContainerVisual? _dotLayer;
    private CompositionSurfaceBrush? _dotBrush;
    private LoadedImageSurface? _dotSurface;
    private IRandomAccessStream? _dotStream;
    private double _dotScale;
    private Glow[]? _glows;
    private AmbientMood _mood = AmbientMood.Idle;
    private int _driftStep;
    private bool _breathing;
    private bool _active = true;

    public AmbientBackdrop()
    {
        Background = new SolidColorBrush(Rgb(0x07090D));
        IsHitTestVisible = false;
        Loaded += OnLoaded;
        SizeChanged += (_, _) => UpdateSizes();
    }

    /// Estado actual. Al cambiarlo, los halos funden a la nueva paleta y se desplazan.
    public AmbientMood Mood
    {
        get => _mood;
        set
        {
            if (_mood == value) return;
            _mood = value;
            ApplyMood(animate: true);
            Drift();
        }
    }

    /// Ventana en primer plano o no. Al volver al frente los halos dan un paseo corto (y
    /// en cola vuelven a respirar); en segundo plano, lo que se estuviera moviendo se congela.
    public void SetActive(bool active)
    {
        if (_active == active) return;
        _active = active;
        if (_glows is null) return;
        if (active)
        {
            foreach (var glow in _glows)
                SetPaused(glow.Sprite, "Offset", false);
            Drift();
            if (_breathing) StartBreathing();
            return;
        }
        foreach (var glow in _glows)
        {
            SetPaused(glow.Sprite, "Offset", true);
            SetPaused(glow.Sprite, "Opacity", true);
            SetPaused(glow.Sprite, "Scale", true);
        }
    }

    private static void SetPaused(CompositionObject target, string property, bool paused)
    {
        var controller = target.TryGetAnimationController(property);
        if (controller is null) return;
        if (paused) controller.Pause();
        else controller.Resume();
    }

    // ───────────────────────── Construcción ─────────────────────────

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_root is not null) return;

        _compositor = ElementCompositionPreview.GetElementVisual(this).Compositor;
        _root = _compositor.CreateContainerVisual();
        _root.RelativeSizeAdjustment = Vector2.One;

        _glows = new Glow[Layouts.Length];
        var tones = Palette(_mood);
        for (var i = 0; i < Layouts.Length; i++)
        {
            _glows[i] = CreateGlow(tones[i]);
            _root.Children.InsertAtTop(_glows[i].Anchor);
        }

        _dotLayer = _compositor.CreateContainerVisual();
        _dotLayer.RelativeSizeAdjustment = Vector2.One;
        _dotLayer.Opacity = 1f;
        _root.Children.InsertAtTop(_dotLayer);

        _root.Children.InsertAtTop(CreateVignette());
        ElementCompositionPreview.SetElementChildVisual(this, _root);

        UpdateSizes();
        Drift();
        UpdateBreathing();
        _ = BuildDotGridAsync();
        if (XamlRoot is not null) XamlRoot.Changed += (_, _) => _ = BuildDotGridAsync();
    }

    private Glow CreateGlow(Tone tone)
    {
        var compositor = _compositor!;
        var brush = compositor.CreateRadialGradientBrush();
        brush.MappingMode = CompositionMappingMode.Relative;
        brush.EllipseCenter = new Vector2(0.5f, 0.5f);
        brush.EllipseRadius = new Vector2(0.5f, 0.5f);
        brush.InterpolationSpace = CompositionColorSpace.Rgb;

        var stops = new CompositionColorGradientStop[Falloff.Length];
        var current = new Color[Falloff.Length];
        for (var i = 0; i < Falloff.Length; i++)
        {
            current[i] = WithAlpha(tone.Color, tone.Intensity * Falloff[i].Weight);
            stops[i] = compositor.CreateColorGradientStop(Falloff[i].Offset, current[i]);
            brush.ColorStops.Add(stops[i]);
        }

        var sprite = compositor.CreateSpriteVisual();
        sprite.Brush = brush;
        sprite.AnchorPoint = new Vector2(0.5f, 0.5f);

        var anchor = compositor.CreateContainerVisual();
        anchor.Children.InsertAtTop(sprite);
        return new Glow { Anchor = anchor, Sprite = sprite, Stops = stops, Current = current };
    }

    // Viñeta: oscurece bordes y esquinas para que la luz quede "dentro" de la ventana.
    private SpriteVisual CreateVignette()
    {
        var compositor = _compositor!;
        var ink = Rgb(0x07090D);
        var brush = compositor.CreateRadialGradientBrush();
        brush.MappingMode = CompositionMappingMode.Relative;
        brush.EllipseCenter = new Vector2(0.5f, 0.42f);
        brush.EllipseRadius = new Vector2(0.78f, 0.92f);
        brush.ColorStops.Add(compositor.CreateColorGradientStop(0f, WithAlpha(ink, 0f)));
        brush.ColorStops.Add(compositor.CreateColorGradientStop(0.5f, WithAlpha(ink, 0f)));
        brush.ColorStops.Add(compositor.CreateColorGradientStop(0.8f, WithAlpha(ink, 0.32f)));
        brush.ColorStops.Add(compositor.CreateColorGradientStop(1f, WithAlpha(ink, 0.68f)));

        var vignette = compositor.CreateSpriteVisual();
        vignette.Brush = brush;
        vignette.RelativeSizeAdjustment = Vector2.One;
        return vignette;
    }

    private void UpdateSizes()
    {
        if (_glows is null) return;
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        if (w <= 0 || h <= 0) return;

        for (var i = 0; i < _glows.Length; i++)
        {
            var layout = Layouts[i];
            var size = new Vector2(w * layout.Size.X, h * layout.Size.Y);
            _glows[i].Anchor.Offset = new Vector3(w * layout.Anchor.X, h * layout.Anchor.Y, 0f);
            _glows[i].Sprite.Size = size;
            _glows[i].Sprite.CenterPoint = new Vector3(size / 2f, 0f);
        }
        LayoutDotTiles();
    }

    // ───────────────────────── Deriva y respiración ─────────────────────────

    // Cada halo avanza al siguiente punto de su recorrido en un deslizamiento lento y se
    // queda ahí. Coste cero cuando termina.
    private void Drift()
    {
        if (_glows is null || !Motion.Enabled || !_active) return;
        var compositor = _compositor!;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0f), new Vector2(0.35f, 1f));
        _driftStep++;

        for (var i = 0; i < _glows.Length; i++)
        {
            var path = Layouts[i].Drift;
            var target = path[(_driftStep + i) % path.Length];
            var drift = compositor.CreateVector3KeyFrameAnimation();
            drift.InsertExpressionKeyFrame(0f, "this.StartingValue");
            drift.InsertKeyFrame(1f, new Vector3(target, 0f), ease);
            drift.Duration = TimeSpan.FromMilliseconds(6000 + i * 1200);
            _glows[i].Sprite.StartAnimation("Offset", drift);
        }
    }

    // En cola los halos principales "respiran" (intensidad y un pelo de tamaño) unas
    // cuantas veces al entrar en cola y cada vez que la ventana vuelve al frente.
    private const int Breaths = 4;

    private void UpdateBreathing()
    {
        if (_glows is null) return;
        var breathe = _mood == AmbientMood.Queue && Motion.Enabled;
        if (breathe == _breathing) return;
        _breathing = breathe;
        if (breathe) StartBreathing();
        else StopBreathing();
    }

    private void StartBreathing()
    {
        if (_glows is null || !_active) return;
        var compositor = _compositor!;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.37f, 0f), new Vector2(0.63f, 1f));
        foreach (var (index, period) in new[] { (0, 3600), (2, 4400) })
        {
            var sprite = _glows[index].Sprite;
            var opacity = compositor.CreateScalarKeyFrameAnimation();
            opacity.InsertKeyFrame(0f, 1f);
            opacity.InsertKeyFrame(0.5f, 0.55f, ease);
            opacity.InsertKeyFrame(1f, 1f, ease);
            opacity.Duration = TimeSpan.FromMilliseconds(period);
            opacity.IterationBehavior = AnimationIterationBehavior.Count;
            opacity.IterationCount = Breaths;
            sprite.StartAnimation("Opacity", opacity);

            var scale = compositor.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(0f, Vector3.One);
            scale.InsertKeyFrame(0.5f, new Vector3(1.06f, 1.06f, 1f), ease);
            scale.InsertKeyFrame(1f, Vector3.One, ease);
            scale.Duration = TimeSpan.FromMilliseconds(period);
            scale.IterationBehavior = AnimationIterationBehavior.Count;
            scale.IterationCount = Breaths;
            sprite.StartAnimation("Scale", scale);
        }
    }

    private void StopBreathing()
    {
        var compositor = _compositor!;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.37f, 0f), new Vector2(0.63f, 1f));
        foreach (var index in new[] { 0, 2 })
        {
            var sprite = _glows![index].Sprite;
            // Vuelve suave a reposo desde donde estuviera.
            var opacity = compositor.CreateScalarKeyFrameAnimation();
            opacity.InsertExpressionKeyFrame(0f, "this.StartingValue");
            opacity.InsertKeyFrame(1f, 1f, ease);
            opacity.Duration = TimeSpan.FromMilliseconds(700);
            sprite.StartAnimation("Opacity", opacity);

            var scale = compositor.CreateVector3KeyFrameAnimation();
            scale.InsertExpressionKeyFrame(0f, "this.StartingValue");
            scale.InsertKeyFrame(1f, Vector3.One, ease);
            scale.Duration = TimeSpan.FromMilliseconds(700);
            sprite.StartAnimation("Scale", scale);
        }
    }

    // ───────────────────────── Paleta ─────────────────────────

    private void ApplyMood(bool animate)
    {
        if (_glows is null) return; // se aplica al cargar
        animate &= Motion.Enabled;
        var compositor = _compositor!;
        var tones = Palette(_mood);
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0f), new Vector2(0.2f, 1f));

        for (var g = 0; g < _glows.Length; g++)
        {
            var glow = _glows[g];
            for (var s = 0; s < glow.Stops.Length; s++)
            {
                var from = glow.Current[s];
                var to = WithAlpha(tones[g].Color, tones[g].Intensity * Falloff[s].Weight);
                glow.Current[s] = to;

                if (!animate)
                {
                    glow.Stops[s].StopAnimation("Color");
                    glow.Stops[s].Color = to;
                    continue;
                }

                var fade = compositor.CreateColorKeyFrameAnimation();
                fade.InterpolationColorSpace = CompositionColorSpace.Rgb;
                // Entre tonos lejanos (azul → rojo) se pasa por casi transparente para no
                // dibujar un morado intermedio.
                if (HueDistance(from, to) > 90)
                    fade.InsertKeyFrame(0.45f, WithAlphaByte(Lerp(from, to, 0.5f), (byte)(Math.Min(from.A, to.A) * 0.25f)), ease);
                fade.InsertKeyFrame(1f, to, ease);
                fade.Duration = TimeSpan.FromMilliseconds(1200);
                glow.Stops[s].StartAnimation("Color", fade);
            }
        }
        UpdateBreathing();
    }

    // ───────────────────────── Retícula de puntos ─────────────────────────

    // Una baldosa de 160 DIP con una rejilla de puntos de 1 px y un ruido levísimo (que
    // además disimula el bandeado de los degradados), generada a la escala de la pantalla.
    private async Task BuildDotGridAsync()
    {
        if (_compositor is null || XamlRoot is null) return;
        var scale = XamlRoot.RasterizationScale;
        if (Math.Abs(scale - _dotScale) < 0.01) return;
        _dotScale = scale;

        var px = (int)Math.Round(DotTileDip * scale);
        var pixels = new byte[px * px * 4];
        var random = new Random(7);
        for (var i = 0; i < px * px; i++)
        {
            var a = (byte)random.Next(0, 4);
            pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = pixels[i * 4 + 3] = a;
        }

        var dot = Math.Max(1, (int)Math.Round(scale));
        var cells = (int)(DotTileDip / DotStepDip);
        for (var gy = 0; gy < cells; gy++)
        for (var gx = 0; gx < cells; gx++)
        {
            var cx = (int)Math.Round((gx * DotStepDip + DotStepDip / 2.0) * scale);
            var cy = (int)Math.Round((gy * DotStepDip + DotStepDip / 2.0) * scale);
            for (var dy = 0; dy < dot; dy++)
            for (var dx = 0; dx < dot; dx++)
            {
                var x = Math.Min(px - 1, cx + dx);
                var y = Math.Min(px - 1, cy + dy);
                var p = (y * px + x) * 4;
                pixels[p] = pixels[p + 1] = pixels[p + 2] = pixels[p + 3] = 22;
            }
        }

        var stream = new InMemoryRandomAccessStream();
        try
        {
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)px, (uint)px, 96, 96, pixels);
            await encoder.FlushAsync();
            stream.Seek(0);
        }
        catch
        {
            stream.Dispose();
            return; // sin textura: el fondo sigue funcionando
        }

        var previous = _dotStream;
        _dotStream = stream;
        _dotSurface = LoadedImageSurface.StartLoadFromStream(stream);
        _dotSurface.LoadCompleted += (_, _) =>
        {
            _dotStream?.Dispose();
            _dotStream = null;
        };
        previous?.Dispose();

        _dotBrush ??= _compositor.CreateSurfaceBrush();
        _dotBrush.Surface = _dotSurface;
        _dotBrush.Stretch = CompositionStretch.Fill;
        LayoutDotTiles();
    }

    private void LayoutDotTiles()
    {
        if (_dotLayer is null || _dotBrush is null || _compositor is null) return;
        var columns = (int)Math.Ceiling(ActualWidth / DotTileDip);
        var rows = (int)Math.Ceiling(ActualHeight / DotTileDip);
        var needed = Math.Max(0, columns * rows);

        while (_dotLayer.Children.Count < needed)
        {
            var tile = _compositor.CreateSpriteVisual();
            tile.Brush = _dotBrush;
            tile.Size = new Vector2(DotTileDip, DotTileDip);
            _dotLayer.Children.InsertAtTop(tile);
        }
        while (_dotLayer.Children.Count > needed)
        {
            var last = _dotLayer.Children.LastOrDefault();
            if (last is null) break;
            _dotLayer.Children.Remove(last);
            last.Dispose();
        }

        var index = 0;
        foreach (var tile in _dotLayer.Children)
        {
            tile.Offset = new Vector3(index % columns * DotTileDip, index / columns * DotTileDip, 0f);
            index++;
        }
    }

    // ───────────────────────── Color ─────────────────────────

    private static Color Rgb(uint rgb) =>
        Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static Color WithAlpha(Color color, float alpha) =>
        Color.FromArgb((byte)Math.Clamp(Math.Round(alpha * 255), 0, 255), color.R, color.G, color.B);

    private static Color WithAlphaByte(Color color, byte alpha) =>
        Color.FromArgb(alpha, color.R, color.G, color.B);

    private static Color Lerp(Color a, Color b, float t) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static double HueDistance(Color a, Color b)
    {
        var d = Math.Abs(Hue(a) - Hue(b));
        return Math.Min(d, 360 - d);
    }

    private static double Hue(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        if (delta < 1e-6) return 0;
        var hue = max == r ? (g - b) / delta % 6 : max == g ? (b - r) / delta + 2 : (r - g) / delta + 4;
        return (hue * 60 + 360) % 360;
    }
}
