using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace RGVMonitor.App;

/// <summary>
/// Movimiento reutilizable del rediseño, como propiedades adjuntas para usarlas desde XAML.
///
///   local:Motion.CountUpText="{x:Bind Kd}"   cifra que "cuenta" hasta su valor (en vez de Text)
///   local:Motion.Reveal="120"                aparece con fundido + subida tras N ms al cargarse
///   local:Motion.HoverLift="True"            se eleva y crece un poco al pasar el ratón
///   local:Motion.PressFeedback="True"        se encoge al pulsar y rebota al soltar
///
/// Todo respeta "Efectos de animación" de Windows: si están desactivados, los valores se
/// ponen sin animar. No combines Reveal con HoverLift en el mismo elemento (los dos usan
/// Translation): envuelve uno en otro.
/// </summary>
public static class Motion
{
    private static readonly Windows.UI.ViewManagement.UISettings UiSettings = new();

    /// Animaciones del sistema activadas (Configuración > Accesibilidad > Efectos visuales).
    public static bool Enabled
    {
        get
        {
            try { return UiSettings.AnimationsEnabled; }
            catch { return true; }
        }
    }

    // ───────────────────────── CountUpText ─────────────────────────

    public static readonly DependencyProperty CountUpTextProperty = DependencyProperty.RegisterAttached(
        "CountUpText", typeof(string), typeof(Motion), new PropertyMetadata(null, OnCountUpTextChanged));

    public static string GetCountUpText(DependencyObject element) => (string)element.GetValue(CountUpTextProperty);
    public static void SetCountUpText(DependencyObject element, string value) => element.SetValue(CountUpTextProperty, value);

    /// Duración de la cuenta (ms). Opcional, por defecto 650.
    public static readonly DependencyProperty CountUpDurationProperty = DependencyProperty.RegisterAttached(
        "CountUpDuration", typeof(int), typeof(Motion), new PropertyMetadata(650));

    public static int GetCountUpDuration(DependencyObject element) => (int)element.GetValue(CountUpDurationProperty);
    public static void SetCountUpDuration(DependencyObject element, int value) => element.SetValue(CountUpDurationProperty, value);

    // Un solo número con prefijo/sufijo sin dígitos: "54%", "+18 RR", "1,23", "-8". No anima
    // "12 / 4 / 7" ni "2:34" (varios números) ni "—": esos se ponen tal cual.
    private static readonly Regex SingleNumber = new(
        @"^(?<p>[^\d\-]*?)(?<n>-?\d+)(?:(?<sep>[.,])(?<d>\d+))?(?<s>[^\d]*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private sealed class CountUpState
    {
        public int Version;
        public EventHandler<object>? Handler;
    }

    private static readonly ConditionalWeakTable<TextBlock, CountUpState> CountUps = new();

    private static void OnCountUpTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock text) return;
        var target = e.NewValue as string ?? "";
        var state = CountUps.GetOrCreateValue(text);
        state.Version++;
        Detach(state);

        if (!Enabled || !TryParse(target, out var to))
        {
            text.Text = target;
            return;
        }

        // Desde el valor anterior si tiene la misma forma (mismo prefijo/sufijo/decimales);
        // si no, desde cero.
        var from = e.OldValue is string old && TryParse(old, out var prev)
                   && prev.Prefix == to.Prefix && prev.Suffix == to.Suffix && prev.Decimals == to.Decimals
            ? prev.Value
            : 0;

        if (Math.Abs(from - to.Value) < double.Epsilon)
        {
            text.Text = target;
            return;
        }

        var duration = Math.Max(1, GetCountUpDuration(text));
        var version = state.Version;
        var clock = Stopwatch.StartNew();
        text.Text = to.Format(from);

        state.Handler = (_, _) =>
        {
            if (state.Version != version) return;
            var t = Math.Min(1, clock.Elapsed.TotalMilliseconds / duration);
            var eased = 1 - Math.Pow(1 - t, 3); // ease-out cúbico
            if (t >= 1)
            {
                text.Text = target; // el texto exacto, con su formato original
                Detach(state);
                return;
            }
            text.Text = to.Format(from + (to.Value - from) * eased);
        };
        CompositionTarget.Rendering += state.Handler;
    }

    private static void Detach(CountUpState state)
    {
        if (state.Handler is null) return;
        CompositionTarget.Rendering -= state.Handler;
        state.Handler = null;
    }

    private readonly record struct ParsedNumber(string Prefix, double Value, int Decimals, string Separator, string Suffix)
    {
        public string Format(double value)
        {
            var rounded = Math.Round(value, Decimals);
            var number = rounded.ToString("F" + Decimals, CultureInfo.InvariantCulture);
            if (Decimals > 0 && Separator != ".") number = number.Replace(".", Separator);
            return Prefix + number + Suffix;
        }
    }

    private static bool TryParse(string? text, out ParsedNumber parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var m = SingleNumber.Match(text);
        if (!m.Success) return false;

        var decimals = m.Groups["d"].Success ? m.Groups["d"].Value.Length : 0;
        var raw = m.Groups["n"].Value + (decimals > 0 ? "." + m.Groups["d"].Value : "");
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return false;

        parsed = new ParsedNumber(m.Groups["p"].Value, value, decimals,
            m.Groups["sep"].Success ? m.Groups["sep"].Value : ".", m.Groups["s"].Value);
        return true;
    }

    // ───────────────────────── Reveal ─────────────────────────

    /// Retraso (ms) de la entrada: fundido + subida de 18 px con desaceleración suave.
    /// -1 (por defecto) = sin efecto.
    public static readonly DependencyProperty RevealProperty = DependencyProperty.RegisterAttached(
        "Reveal", typeof(int), typeof(Motion), new PropertyMetadata(-1, OnRevealChanged));

    public static int GetReveal(DependencyObject element) => (int)element.GetValue(RevealProperty);
    public static void SetReveal(DependencyObject element, int value) => element.SetValue(RevealProperty, value);

    private static void OnRevealChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe) return;
        fe.Loaded -= OnRevealLoaded;
        if ((int)e.NewValue >= 0) fe.Loaded += OnRevealLoaded;
    }

    private static void OnRevealLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        fe.Loaded -= OnRevealLoaded; // solo la primera vez que aparece
        Reveal(fe, GetReveal(fe));
    }

    /// Lanza la entrada de un elemento desde código (útil al mostrar algo que estaba oculto).
    public static void Reveal(UIElement element, int delayMs = 0, float fromY = 18, int durationMs = 560)
    {
        if (!Enabled) return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);

        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));
        var delay = TimeSpan.FromMilliseconds(Math.Max(0, delayMs));
        var duration = TimeSpan.FromMilliseconds(durationMs);

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 0f);
        fade.InsertKeyFrame(1f, (float)element.Opacity, ease);
        fade.Duration = duration;
        fade.DelayTime = delay;
        fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0f, new Vector3(0, fromY, 0));
        slide.InsertKeyFrame(1f, Vector3.Zero, ease);
        slide.Duration = duration;
        slide.DelayTime = delay;
        slide.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

        visual.StartAnimation("Opacity", fade);
        visual.StartAnimation("Translation", slide);
    }

    // ───────────────────────── HoverLift ─────────────────────────

    public static readonly DependencyProperty HoverLiftProperty = DependencyProperty.RegisterAttached(
        "HoverLift", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnHoverLiftChanged));

    public static bool GetHoverLift(DependencyObject element) => (bool)element.GetValue(HoverLiftProperty);
    public static void SetHoverLift(DependencyObject element, bool value) => element.SetValue(HoverLiftProperty, value);

    private static void OnHoverLiftChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe) return;
        fe.PointerEntered -= OnLiftEnter;
        fe.PointerExited -= OnLiftExit;
        fe.PointerCanceled -= OnLiftExit;
        fe.PointerCaptureLost -= OnLiftExit;
        if (e.NewValue is not true) return;

        fe.ScaleTransition ??= new Vector3Transition { Duration = TimeSpan.FromMilliseconds(180) };
        fe.TranslationTransition ??= new Vector3Transition { Duration = TimeSpan.FromMilliseconds(180) };
        fe.PointerEntered += OnLiftEnter;
        fe.PointerExited += OnLiftExit;
        fe.PointerCanceled += OnLiftExit;
        fe.PointerCaptureLost += OnLiftExit;
    }

    private static void OnLiftEnter(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || !Enabled) return;
        fe.CenterPoint = new Vector3((float)(fe.ActualWidth / 2), (float)(fe.ActualHeight / 2), 0f);
        // Cuanto más ancho el elemento, menos escala (una fila de tabla no debe "saltar").
        var scale = fe.ActualWidth > 600 ? 1.008f : 1.025f;
        fe.Scale = new Vector3(scale, scale, 1f);
        fe.Translation = new Vector3(0f, -2f, 24f);
    }

    private static void OnLiftExit(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        fe.Scale = Vector3.One;
        fe.Translation = Vector3.Zero;
    }

    // ───────────────────────── PressFeedback ─────────────────────────

    public static readonly DependencyProperty PressFeedbackProperty = DependencyProperty.RegisterAttached(
        "PressFeedback", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnPressFeedbackChanged));

    public static bool GetPressFeedback(DependencyObject element) => (bool)element.GetValue(PressFeedbackProperty);
    public static void SetPressFeedback(DependencyObject element, bool value) => element.SetValue(PressFeedbackProperty, value);

    private static readonly PointerEventHandler PressDown = (s, _) => Press(s as FrameworkElement, 0.94f);
    private static readonly PointerEventHandler PressUp = (s, _) => Press(s as FrameworkElement, 1f);

    private static void OnPressFeedbackChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe) return;
        fe.RemoveHandler(UIElement.PointerPressedEvent, PressDown);
        fe.RemoveHandler(UIElement.PointerReleasedEvent, PressUp);
        fe.RemoveHandler(UIElement.PointerCaptureLostEvent, PressUp);
        fe.RemoveHandler(UIElement.PointerExitedEvent, PressUp);
        if (e.NewValue is not true) return;

        fe.ScaleTransition ??= new Vector3Transition { Duration = TimeSpan.FromMilliseconds(140) };
        // handledEventsToo: los botones marcan el puntero como gestionado.
        fe.AddHandler(UIElement.PointerPressedEvent, PressDown, true);
        fe.AddHandler(UIElement.PointerReleasedEvent, PressUp, true);
        fe.AddHandler(UIElement.PointerCaptureLostEvent, PressUp, true);
        fe.AddHandler(UIElement.PointerExitedEvent, PressUp, true);
    }

    private static void Press(FrameworkElement? fe, float scale)
    {
        if (fe is null || !Enabled) return;
        fe.CenterPoint = new Vector3((float)(fe.ActualWidth / 2), (float)(fe.ActualHeight / 2), 0f);
        fe.Scale = new Vector3(scale, scale, 1f);
    }

    // ───────────────────────── Utilidades para code-behind ─────────────────────────

    /// Bucle "respirar": opacidad/escala que va y viene (composición, no bloquea la UI).
    /// Se para con <see cref="StopComposition"/>.
    public static void Breathe(UIElement element, float minOpacity = 0.55f, float maxScale = 1.04f, int periodMs = 2400)
    {
        if (!Enabled) return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        var fe = element as FrameworkElement;
        if (fe is not null)
            visual.CenterPoint = new Vector3((float)(fe.ActualWidth / 2), (float)(fe.ActualHeight / 2), 0f);

        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.37f, 0f), new Vector2(0.63f, 1f));
        var opacity = compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(0f, 1f);
        opacity.InsertKeyFrame(0.5f, minOpacity, ease);
        opacity.InsertKeyFrame(1f, 1f, ease);
        opacity.Duration = TimeSpan.FromMilliseconds(periodMs);
        opacity.IterationBehavior = AnimationIterationBehavior.Forever;
        visual.StartAnimation("Opacity", opacity);

        if (Math.Abs(maxScale - 1f) > 0.001f)
        {
            var scale = compositor.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(0f, Vector3.One);
            scale.InsertKeyFrame(0.5f, new Vector3(maxScale, maxScale, 1f), ease);
            scale.InsertKeyFrame(1f, Vector3.One, ease);
            scale.Duration = TimeSpan.FromMilliseconds(periodMs);
            scale.IterationBehavior = AnimationIterationBehavior.Forever;
            visual.StartAnimation("Scale", scale);
        }
    }

    /// Para Breathe/Reveal u otras animaciones de composición sobre el elemento.
    public static void StopComposition(UIElement element)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation("Opacity");
        visual.StopAnimation("Scale");
        // "Translation" solo existe si se activó antes (Reveal); si no, StopAnimation lanza.
        try { visual.StopAnimation("Translation"); } catch { }
        visual.Opacity = 1f;
        visual.Scale = Vector3.One;
    }
}
