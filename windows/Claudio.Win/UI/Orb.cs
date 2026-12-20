using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Claudio;

enum OrbState { Idle, Listening, Thinking, Acting }

/// Orbe orange : pulse quand il écoute, anneau qui tourne quand il réfléchit ou agit.
sealed class Orb : Grid
{
    readonly Ellipse core, ring;
    readonly ScaleTransform pulse = new(1, 1);
    readonly RotateTransform spin = new(0);

    public Orb(double size)
    {
        Width = size; Height = size;
        double k = size / 62.0;
        ring = new Ellipse
        {
            Margin = new Thickness(3 * k), StrokeThickness = Math.Max(1.5, 3 * k), Opacity = 0,
            Stroke = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromRgb(0xFF, 0x9F, 0x0A), 0), new(Color.FromRgb(0xFF, 0x37, 0x5F), 0.5), new(Color.FromRgb(0xFF, 0xD6, 0x0A), 1),
            }, 45),
            RenderTransform = spin, RenderTransformOrigin = new Point(0.5, 0.5),
        };
        core = new Ellipse
        {
            Margin = new Thickness(Math.Max(3, 8 * k)),
            Fill = new RadialGradientBrush(new GradientStopCollection
            {
                new(Color.FromRgb(0xFF, 0xC7, 0x8C), 0), new(Color.FromRgb(0xED, 0x6B, 0x33), 0.6), new(Color.FromRgb(0x8C, 0x2E, 0x1A), 1),
            }) { GradientOrigin = new Point(0.35, 0.3), Center = new Point(0.4, 0.35), RadiusX = 0.75, RadiusY = 0.75 },
            RenderTransform = pulse, RenderTransformOrigin = new Point(0.5, 0.5),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Color.FromRgb(0xFF, 0x9F, 0x0A), BlurRadius = 10 * k + 4, ShadowDepth = 0, Opacity = 0.6 },
        };
        Children.Add(ring); Children.Add(core);
        Set(OrbState.Idle);
    }

    public void Set(OrbState s)
    {
        pulse.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        pulse.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        spin.BeginAnimation(RotateTransform.AngleProperty, null);
        core.Opacity = s == OrbState.Idle ? 0.75 : 1;
        ring.Opacity = s is OrbState.Thinking or OrbState.Acting ? 1 : 0;
        if (s == OrbState.Listening)
        {
            var p = new DoubleAnimation(0.9, 1.08, TimeSpan.FromSeconds(0.55)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
            pulse.BeginAnimation(ScaleTransform.ScaleXProperty, p);
            pulse.BeginAnimation(ScaleTransform.ScaleYProperty, p);
        }
        if (s is OrbState.Thinking or OrbState.Acting)
        {
            var r = new DoubleAnimation(0, -360, TimeSpan.FromSeconds(s == OrbState.Acting ? 0.6 : 1.2)) { RepeatBehavior = RepeatBehavior.Forever };
            spin.BeginAnimation(RotateTransform.AngleProperty, r);
        }
    }
}
