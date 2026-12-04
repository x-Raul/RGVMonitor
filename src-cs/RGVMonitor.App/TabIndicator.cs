using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI;

namespace RGVMonitor.App;

/// <summary>
/// Píldora blanca que marca la pestaña activa de la barra superior y se desliza entre
/// pestañas. Es una forma de composición (rectángulo redondeado) cuyos bordes izquierdo
/// y derecho se animan por separado: el borde que va delante sale primero y el de atrás
/// le sigue con retraso, así la píldora se estira en el viaje y se recoge al llegar
/// (con un pequeño aplastamiento vertical). Todo en el hilo de composición.
/// </summary>
internal sealed class TabIndicator
{
    private const float FullHeight = 34f;

    private readonly Compositor _compositor;
    private readonly ShapeVisual _visual;
    private readonly CompositionPropertySet _props;
    private float _left;
    private float _right;
    private bool _shown;

    public TabIndicator(FrameworkElement host, Color color)
    {
        _compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;

        _props = _compositor.CreatePropertySet();
        _props.InsertScalar("Left", 0f);
        _props.InsertScalar("Right", 0f);
        _props.InsertScalar("Height", FullHeight);
        _props.InsertScalar("CenterY", FullHeight / 2f);

        var geometry = _compositor.CreateRoundedRectangleGeometry();
        Bind(geometry, "Offset", "Vector2(p.Left, p.CenterY - p.Height * 0.5)");
        Bind(geometry, "Size", "Vector2(Max(p.Right - p.Left, 0), p.Height)");
        Bind(geometry, "CornerRadius", "Vector2(p.Height * 0.5, p.Height * 0.5)");

        var shape = _compositor.CreateSpriteShape(geometry);
        shape.FillBrush = _compositor.CreateColorBrush(color);

        _visual = _compositor.CreateShapeVisual();
        _visual.RelativeSizeAdjustment = Vector2.One;
        _visual.Shapes.Add(shape);
        _visual.Opacity = 0f;
        ElementCompositionPreview.SetElementChildVisual(host, _visual);

        host.SizeChanged += (_, e) => _props.InsertScalar("CenterY", (float)e.NewSize.Height / 2f);
        _props.InsertScalar("CenterY", (float)Math.Max(host.ActualHeight, FullHeight) / 2f);
    }

    public bool IsShown => _shown;

    private void Bind(CompositionObject target, string property, string expression)
    {
        var animation = _compositor.CreateExpressionAnimation(expression);
        animation.SetReferenceParameter("p", _props);
        target.StartAnimation(property, animation);
    }

    /// Lleva la píldora a [left, right] (en DIPs del anfitrión).
    public void MoveTo(double left, double right, bool animate)
    {
        var l = (float)left;
        var r = (float)right;
        var wasShown = _shown;
        var previousLeft = _left;
        _left = l;
        _right = r;
        _shown = true;

        if (!animate || !Motion.Enabled)
        {
            Set("Left", l);
            Set("Right", r);
            Set("Height", FullHeight);
            _visual.StopAnimation("Opacity");
            _visual.Opacity = 1f;
            return;
        }

        if (!wasShown)
        {
            // Aparece: nace estrecha en el centro del destino y se abre con un rebote.
            var center = (l + r) / 2f;
            Set("Left", center - 10f);
            Set("Right", center + 10f);
            Set("Height", 20f);
            var pop = _compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.9f), new Vector2(0.3f, 1f));
            Animate("Left", l, 0, 380, pop, overshoot: -2f);
            Animate("Right", r, 0, 380, pop, overshoot: 2f);
            Animate("Height", FullHeight, 0, 380, pop, overshoot: 2f);
            FadeTo(1f, 160);
            return;
        }

        if (Math.Abs(l - previousLeft) < 0.5f)
        {
            Animate("Left", l, 0, 200, Smooth());
            Animate("Right", r, 0, 200, Smooth());
            return;
        }

        // Viaje: el borde delantero arranca ya y se pasa un pelo; el trasero sale con
        // retraso y llega más tarde. La altura se aplasta a mitad de camino.
        var forward = l > previousLeft;
        var lead = _compositor.CreateCubicBezierEasingFunction(new Vector2(0.25f, 0.8f), new Vector2(0.3f, 1f));
        var trail = _compositor.CreateCubicBezierEasingFunction(new Vector2(0.6f, 0f), new Vector2(0.2f, 1f));
        if (forward)
        {
            Animate("Right", r, 0, 320, lead, overshoot: 4f);
            Animate("Left", l, 70, 360, trail);
        }
        else
        {
            Animate("Left", l, 0, 320, lead, overshoot: -4f);
            Animate("Right", r, 70, 360, trail);
        }

        var squash = _compositor.CreateScalarKeyFrameAnimation();
        squash.InsertExpressionKeyFrame(0f, "this.StartingValue");
        squash.InsertKeyFrame(0.35f, FullHeight - 7f, Smooth());
        squash.InsertKeyFrame(1f, FullHeight, Smooth());
        squash.Duration = TimeSpan.FromMilliseconds(440);
        _props.StartAnimation("Height", squash);
        FadeTo(1f, 120);
    }

    /// Ajustes abierto: ninguna pestaña activa. La píldora se encoge hacia su centro y se apaga.
    public void Hide()
    {
        if (!_shown) return;
        _shown = false;
        if (!Motion.Enabled)
        {
            _visual.StopAnimation("Opacity");
            _visual.Opacity = 0f;
            return;
        }

        var center = (_left + _right) / 2f;
        var ease = _compositor.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0f), new Vector2(1f, 1f));
        Animate("Left", center - 12f, 0, 220, ease);
        Animate("Right", center + 12f, 0, 220, ease);
        Animate("Height", 18f, 0, 220, ease);
        FadeTo(0f, 200);
    }

    private CompositionEasingFunction Smooth() =>
        _compositor.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0f), new Vector2(0.25f, 1f));

    private void Set(string property, float value)
    {
        _props.StopAnimation(property);
        _props.InsertScalar(property, value);
    }

    private void Animate(string property, float to, int delayMs, int durationMs,
        CompositionEasingFunction ease, float overshoot = 0f)
    {
        var animation = _compositor.CreateScalarKeyFrameAnimation();
        animation.InsertExpressionKeyFrame(0f, "this.StartingValue");
        if (Math.Abs(overshoot) > 0.01f)
        {
            animation.InsertKeyFrame(0.62f, to + overshoot, ease);
            animation.InsertKeyFrame(1f, to, Smooth());
        }
        else
        {
            animation.InsertKeyFrame(1f, to, ease);
        }
        animation.Duration = TimeSpan.FromMilliseconds(durationMs);
        if (delayMs > 0)
        {
            animation.DelayTime = TimeSpan.FromMilliseconds(delayMs);
            animation.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        }
        _props.StartAnimation(property, animation);
    }

    private void FadeTo(float opacity, int durationMs)
    {
        var fade = _compositor.CreateScalarKeyFrameAnimation();
        fade.InsertExpressionKeyFrame(0f, "this.StartingValue");
        fade.InsertKeyFrame(1f, opacity);
        fade.Duration = TimeSpan.FromMilliseconds(durationMs);
        _visual.StartAnimation("Opacity", fade);
    }
}
