using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Claudio;

/// Bulle sous la barre : réponses, statut, confirmations (Valider / Annuler).
sealed class Bubble
{
    const double W = 420;
    public readonly Window Win;
    readonly TextBlock label;
    readonly StackPanel buttons;
    readonly DispatcherTimer hideTimer;
    Action<bool>? answer;

    public Bubble()
    {
        Win = WinUtil.NewFloating();
        Win.SizeToContent = SizeToContent.Height;
        Win.Width = W + 2 * InputBar.Pad;
        label = new TextBlock
        {
            Foreground = Brushes.White, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.WordEllipsis,
            MaxHeight = 8 * 19, Margin = new Thickness(18, 12, 18, 12),
        };
        var ok = new Button { Content = "Valider", Width = 88, Height = 28, Margin = new Thickness(8, 0, 0, 0), IsDefault = true };
        var no = new Button { Content = "Annuler", Width = 88, Height = 28 };
        ok.Click += (_, _) => Answer(true);
        no.Click += (_, _) => Answer(false);
        buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 14, 10), Visibility = Visibility.Collapsed };
        buttons.Children.Add(no); buttons.Children.Add(ok);
        var stack = new StackPanel();
        stack.Children.Add(label); stack.Children.Add(buttons);
        Win.Content = WinUtil.Glass(18, stack);
        hideTimer = new DispatcherTimer();
        hideTimer.Tick += (_, _) => { hideTimer.Stop(); Win.Hide(); };
    }

    void Answer(bool v)
    {
        var a = answer; answer = null;
        a?.Invoke(v);
        buttons.Visibility = Visibility.Collapsed;
        Hide(0.4);
    }

    /// Juste sous la barre, centrée sur elle (comme les notices de Skydive).
    public void Show(string text, Window bar, double? hideAfter = null, bool withButtons = false)
    {
        hideTimer.Stop();
        label.Text = text;
        buttons.Visibility = withButtons ? Visibility.Visible : Visibility.Collapsed;
        if (!Win.IsVisible) Win.Show();
        Win.UpdateLayout();
        var b = WinUtil.RectPx(bar);
        var s = WinUtil.ScreenOf(bar);
        double k = WinUtil.Scale(s);
        int w = (int)Math.Round(Win.Width * k);
        int x = (int)Math.Min(Math.Max(b.X + b.Width / 2.0 - w / 2.0, s.Bounds.Left + 8 * k), s.Bounds.Right - w - 8 * k);
        int y = b.Bottom - (int)Math.Round(InputBar.Pad * k) + (int)Math.Round(8 * k) - (int)Math.Round(InputBar.Pad * k);
        WinUtil.Place(Win, x, y);
        if (hideAfter is double h) Hide(h);
    }

    public void Hide(double after = 0)
    {
        hideTimer.Stop();
        if (after <= 0) { Win.Hide(); return; }
        hideTimer.Interval = TimeSpan.FromSeconds(after);
        hideTimer.Start();
    }

    /// Pause comme Skydive avant une action sensible : boutons Valider / Annuler (60 s max, sinon annulé).
    public Task<bool> Ask(string summary, Window bar)
    {
        var tcs = new TaskCompletionSource<bool>();
        Win.Dispatcher.BeginInvoke(() =>
        {
            answer = v => tcs.TrySetResult(v);
            Show($"⚠️ {summary}\nJe continue ?", bar, withButtons: true);
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                if (tcs.TrySetResult(false)) { answer = null; buttons.Visibility = Visibility.Collapsed; Hide(); }
            };
            t.Start();
        });
        return tcs.Task;
    }
}
