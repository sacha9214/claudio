using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Claudio;

/// Test de réaction façon Human Benchmark : une cible apparaît à un endroit au hasard,
/// on mesure apparition -> clic reçu (= « perception → clic »).
sealed class Bench
{
    static readonly Color TargetColor = Color.FromRgb(0xFF, 0x2D, 0x94);
    public readonly Window Window;
    readonly Canvas canvas = new() { Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14)) };
    readonly TextBlock header = new() { Foreground = Brushes.White, FontSize = 18, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Consolas") };
    readonly Grid target = new() { Width = 92, Height = 92, Visibility = Visibility.Hidden };
    readonly Random rnd = new();
    double shownAt, started;
    public readonly List<double> Hits = new();
    int misses;
    public int Goal;
    public Action<List<double>, double> OnDone = (_, _) => { };

    public Bench(int goal = 10)
    {
        Goal = goal;
        target.Children.Add(new Ellipse { Fill = new SolidColorBrush(TargetColor) });
        target.Children.Add(new TextBlock { Text = "CLIQUE", Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeights.Heavy, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        Canvas.SetLeft(header, 20); Canvas.SetTop(header, 12);
        canvas.Children.Add(header); canvas.Children.Add(target);
        Window = new Window
        {
            Title = "Claudio — test de réaction", Width = 900, Height = 600, Topmost = true, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = canvas,
        };
        canvas.MouseLeftButtonDown += (_, e) => Down(e.GetPosition(canvas));
        Update();
    }

    void Update() => header.Text = $"Test de réaction Claudio — cible {Math.Min(Hits.Count + 1, Goal)}/{Goal}  ·  ratés {misses}";

    public void Open() { Window.Show(); Window.UpdateLayout(); Next(); }

    void Next()
    {
        double r = 46, w = canvas.ActualWidth > 0 ? canvas.ActualWidth : 880, h = canvas.ActualHeight > 0 ? canvas.ActualHeight : 560;
        double x = r + 10 + rnd.NextDouble() * (w - 2 * (r + 10)), y = r + 60 + rnd.NextDouble() * (h - 2 * (r + 10) - 50);
        Canvas.SetLeft(target, x - r); Canvas.SetTop(target, y - r);
        target.Visibility = Visibility.Visible;
        Update();
        canvas.UpdateLayout();
        shownAt = Clock.Now;
        if (started == 0) started = shownAt;
    }

    void Down(Point p)
    {
        if (Hits.Count >= Goal || target.Visibility != Visibility.Visible) return;
        double cx = Canvas.GetLeft(target) + 46, cy = Canvas.GetTop(target) + 46;
        if (Math.Abs(p.X - cx) <= 52 && Math.Abs(p.Y - cy) <= 52)
        {
            Hits.Add((Clock.Now - shownAt) * 1000);
            if (Hits.Count == Goal) { target.Visibility = Visibility.Hidden; Update(); OnDone(Hits, Clock.Now - started); }
            else Next();
        }
        else { misses++; Update(); }
    }

    public static string Report(string label, List<double> hits, double total, Metrics? metrics)
    {
        var s = hits.OrderBy(x => x).ToList();
        double med = s.Count == 0 ? 0 : s[s.Count / 2];
        double p90 = s.Count == 0 ? 0 : s[Math.Min(s.Count - 1, (int)(s.Count * 0.9))];
        double cpm = total > 0 ? hits.Count / total * 60 : 0;
        var out_ = $"{label} : médiane {med:0} ms · p90 {p90:0} ms · {cpm:0} clics/min";
        out_ += "\nRepères : Skydive Fastest ≈ 300 clics/min (≈ 200 ms/clic, chiffre OpenAI) · humain ≈ 270 ms (Human Benchmark)";
        if (metrics != null) out_ += "\n" + metrics.Summary;
        var rec = new JsonObject
        {
            ["date"] = DateTime.Now.ToString("o"), ["label"] = label, ["os"] = "windows",
            ["hits_ms"] = J.NumArr(hits.ToArray()), ["median_ms"] = med, ["p90_ms"] = p90, ["clicks_per_min"] = cpm,
        };
        Paths.AppendLine(System.IO.Path.Combine(Paths.Data, "bench.jsonl"), J.Dump(rec));
        Log.I(out_.Replace("\n", " | "));
        return out_;
    }

    /// Plancher du client, sans IA : détecte la cible dans la capture et clique.
    /// Mesure ce que coûtent capture + détection + clic (tout sauf le modèle).
    public void RunLocal(Action<string> done)
    {
        OnDone = (hits, total) => done(Report("Plancher client (sans IA)", hits, total, null));
        Open();
        var th = new Thread(() =>
        {
            var lastClick = new System.Drawing.Point(-999, -999);
            var deadline = Clock.Now + 30;
            while (Clock.Now < deadline)
            {
                bool finished = Window.Dispatcher.Invoke(() => Hits.Count >= Goal);
                if (finished) return;
                if (Capture.Shared.Bgra() is not { } f) { Thread.Sleep(1); continue; }
                if (FindTarget(f.px, f.w, f.h) is not { } p) { Thread.Sleep(1); continue; }
                var pt = Capture.Shared.ToPoints(new double[] { p.x, p.y });
                if (Math.Abs(pt.X - lastClick.X) + Math.Abs(pt.Y - lastClick.Y) < 10) { Thread.Sleep(1); continue; }
                try { Control.Click(pt); } catch { }
                lastClick = pt;
            }
        }) { IsBackground = true };
        th.Start();
    }

    /// Centre des pixels de la couleur cible dans l'image (px image), ou null.
    public static (double x, double y)? FindTarget(byte[] px, int w, int h)
    {
        long sx = 0, sy = 0; int n = 0;
        for (int y = 0; y < h; y += 3)
        {
            int r0 = y * w * 4;
            for (int x = 0; x < w; x += 3)
            {
                int i = r0 + x * 4;   // BGRA
                byte b = px[i], g = px[i + 1], r = px[i + 2];
                if (r > 225 && g < 90 && b > 110 && b < 190) { sx += x; sy += y; n++; }
            }
        }
        return n >= 12 ? (sx / (double)n, sy / (double)n) : null;
    }
}
