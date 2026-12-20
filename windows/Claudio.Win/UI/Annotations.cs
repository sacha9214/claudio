using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Claudio;

/// Annotations à l'écran (cercles, flèches, texte), par-dessus l'écran filmé, sans capter la souris.
sealed class Annotations
{
    public readonly Window Win;
    readonly Canvas canvas = new();

    public Annotations()
    {
        Win = WinUtil.NewFloating(clickThrough: true);
        Win.Content = canvas;
    }

    public static Color ColorOf(string? s) => s switch
    {
        "red" => Color.FromRgb(0xFF, 0x3B, 0x30), "yellow" => Color.FromRgb(0xFF, 0xCC, 0x00), "green" => Color.FromRgb(0x34, 0xC7, 0x59),
        "blue" => Color.FromRgb(0x0A, 0x84, 0xFF), "white" => Colors.White, _ => Color.FromRgb(0xFF, 0x9F, 0x0A),
    };

    /// Coordonnées reçues en pixels physiques de l'écran (bureau virtuel).
    public void Add(string kind, System.Drawing.Point a, System.Drawing.Point b, string text, Color color)
    {
        if (kind == "clear") { Clear(); return; }
        var bounds = Capture.Shared.Bounds;
        var scr = System.Windows.Forms.Screen.FromRectangle(bounds);
        double k = WinUtil.Scale(scr);
        if (!Win.IsVisible) Win.Show();
        WinUtil.Place(Win, bounds.X, bounds.Y, bounds.Width, bounds.Height);
        Point P(System.Drawing.Point p) => new((p.X - bounds.X) / k, (p.Y - bounds.Y) / k);
        var pa = P(a); var pb = P(b);
        var brush = new SolidColorBrush(color);
        Point labelAt = pb;
        switch (kind)
        {
            case "circle":
            {
                double x = Math.Min(pa.X, pb.X) - 8, y = Math.Min(pa.Y, pb.Y) - 8;
                var e = new Ellipse { Width = Math.Abs(pb.X - pa.X) + 16, Height = Math.Abs(pb.Y - pa.Y) + 16, Stroke = brush, StrokeThickness = 4 };
                Canvas.SetLeft(e, x); Canvas.SetTop(e, y);
                canvas.Children.Add(e);
                labelAt = new Point(Math.Max(pa.X, pb.X) + 14, Math.Min(pa.Y, pb.Y));
                break;
            }
            case "arrow":
            {
                double ang = Math.Atan2(pb.Y - pa.Y, pb.X - pa.X);
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    c.BeginFigure(pa, false, false); c.LineTo(pb, true, true);
                    foreach (var d in new[] { Math.PI * 0.82, -Math.PI * 0.82 })
                    {
                        c.BeginFigure(pb, false, false);
                        c.LineTo(new Point(pb.X + 18 * Math.Cos(ang + d), pb.Y + 18 * Math.Sin(ang + d)), true, true);
                    }
                }
                canvas.Children.Add(new Path { Data = g, Stroke = brush, StrokeThickness = 4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
                labelAt = pa;
                break;
            }
        }
        if (!string.IsNullOrEmpty(text))
        {
            var box = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xEB, color.R, color.G, color.B)), CornerRadius = new CornerRadius(7),
                Padding = new Thickness(8, 4, 8, 4),
                Child = new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 17, FontWeight = FontWeights.SemiBold },
            };
            box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(box, labelAt.X); Canvas.SetTop(box, labelAt.Y - box.DesiredSize.Height / 2);
            canvas.Children.Add(box);
        }
    }

    public void Clear() { canvas.Children.Clear(); Win.Hide(); }
}
