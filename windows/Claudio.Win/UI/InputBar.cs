using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Screen = System.Windows.Forms.Screen;

namespace Claudio;

/// Barre de commande, au même endroit que celle de Skydive (et de la version Mac) :
/// capsule de 240 × 36, centrée en haut de l'écran, 12 sous le bord haut de la zone de travail
/// (donc sous la barre des tâches si elle est en haut) ; s'élargit à 480 quand on écrit ;
/// ancrable à gauche, au centre ou à droite (glisser puis lâcher).
sealed class InputBar
{
    public const double RestW = 240, OpenW = 480, H = 36, TopGap = 12, Side = 16, Pad = 6;
    public readonly Window Win;
    public readonly Orb Orb = new(22);
    readonly TextBox field;
    readonly TextBlock placeholder;
    readonly Button mic, stopB;
    readonly Border capsule;
    bool expanded;
    string? status;
    Screen? screen;
    IntPtr prevForeground;

    public bool Visible => expanded;
    public Action<string> OnSubmit = _ => { };
    public Action OnCancel = () => { }, OnActivate = () => { }, OnStop = () => { };

    bool busy;
    public bool Busy { get => busy; set { busy = value; Refresh(); } }

    /// gauche / centre / droite, comme ComposerPlacement.Anchor de Skydive
    string anchor = Settings.GetString("composerAnchor") ?? "center";
    public string Anchor
    {
        get => anchor;
        set { anchor = value; Settings.Set("composerAnchor", value); Place(true); }
    }

    public InputBar()
    {
        Win = WinUtil.NewFloating();
        Orb.Margin = new Thickness(9, 0, 7, 0);
        Orb.VerticalAlignment = VerticalAlignment.Center;
        field = new TextBox
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Brushes.White,
            CaretBrush = Brushes.White, FontSize = 15, FontWeight = FontWeights.Medium, VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0), FocusVisualStyle = null,
        };
        placeholder = new TextBlock
        {
            Foreground = Brushes.White, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 0, 0, 0),
        };
        mic = IconButton("\uE720");    // micro
        stopB = IconButton("\uE71A");  // stop
        mic.Click += (_, _) => OnActivate();
        stopB.Click += (_, _) => OnStop();
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var fieldHost = new Grid();
        fieldHost.Children.Add(placeholder); fieldHost.Children.Add(field);
        Grid.SetColumn(Orb, 0); Grid.SetColumn(fieldHost, 1); Grid.SetColumn(mic, 2); Grid.SetColumn(stopB, 2);
        grid.Children.Add(Orb); grid.Children.Add(fieldHost); grid.Children.Add(mic); grid.Children.Add(stopB);
        capsule = WinUtil.Glass(H / 2, grid);
        capsule.Height = H;
        Win.Content = capsule;

        field.TextChanged += (_, _) => Refresh();
        field.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                var t = field.Text.Trim();
                if (t.Length > 0) OnSubmit(t);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape) { OnCancel(); e.Handled = true; }
        };

        // au repos, un clic n'importe où sur la capsule l'ouvre ; un glissement la déplace puis la range sur l'ancre la plus proche
        int downX = 0, startLeft = 0; bool down = false, dragged = false;
        capsule.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (expanded || e.OriginalSource is DependencyObject d && IsInButton(d)) return;
            Native.GetCursorPos(out var p);
            downX = p.X; startLeft = WinUtil.RectPx(Win).X; down = true; dragged = false;
            capsule.CaptureMouse();
            e.Handled = true;
        };
        capsule.PreviewMouseMove += (_, e) =>
        {
            if (!down) return;
            Native.GetCursorPos(out var p);
            if (Math.Abs(p.X - downX) > 4) dragged = true;
            if (dragged) { var r = WinUtil.RectPx(Win); WinUtil.Place(Win, startLeft + p.X - downX, r.Y); }
        };
        capsule.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!down) return;
            down = false; capsule.ReleaseMouseCapture();
            if (dragged) Snap(); else OnActivate();
            e.Handled = true;
        };
        Win.Show();
        Refresh();
    }

    static bool IsInButton(DependencyObject d)
    {
        for (var x = d; x != null; x = VisualTreeHelper.GetParent(x) ?? LogicalTreeHelper.GetParent(x))
            if (x is Button or Claudio.Orb) return true;
        return false;
    }

    static Button IconButton(string glyph) => new()
    {
        Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 15, Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)) },
        Width = 28, Height = 28, Margin = new Thickness(0, 0, 6, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
        Cursor = Cursors.Hand, Focusable = false, VerticalAlignment = VerticalAlignment.Center,
    };

    void Refresh()
    {
        mic.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        stopB.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        field.IsReadOnly = !expanded;
        field.IsHitTestVisible = expanded;
        placeholder.Text = expanded ? "Demande à Claudio…" : (status ?? "Contrôler l'ordinateur");
        placeholder.Opacity = (!expanded && status != null) ? 0.92 : 0.5;
        placeholder.Visibility = field.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
    }

    /// Texte affiché dans la capsule au repos pendant le travail (« Travaille… », « En pause »).
    public void SetStatus(string? s) { status = s; Refresh(); }

    /// Écran de la barre : celui de la souris quand on l'ouvre, sinon l'écran principal.
    Screen CurrentScreen() => screen ?? Screen.PrimaryScreen ?? Screen.AllScreens[0];

    /// Cadre de la fenêtre en pixels physiques (capsule + marge pour l'ombre).
    System.Drawing.Rectangle FramePx(Screen s)
    {
        double k = WinUtil.Scale(s);
        double w = (expanded ? OpenW : RestW) * k, h = H * k, pad = Pad * k;
        var b = s.Bounds; var wa = s.WorkingArea;
        double top = wa.Top + TopGap * k;
        double x = anchor == "left" ? b.Left + Side * k : anchor == "right" ? b.Right - Side * k - w : b.Left + (b.Width - w) / 2;
        return new System.Drawing.Rectangle((int)Math.Round(x - pad), (int)Math.Round(top - pad), (int)Math.Round(w + 2 * pad), (int)Math.Round(h + 2 * pad));
    }

    DispatcherTimer? anim;

    public void Place(bool animated)
    {
        var to = FramePx(CurrentScreen());
        anim?.Stop();
        if (!animated) { WinUtil.Place(Win, to.X, to.Y, to.Width, to.Height); return; }
        var from = WinUtil.RectPx(Win);
        if (from.Width <= 20) { WinUtil.Place(Win, to.X, to.Y, to.Width, to.Height); return; }
        int step = 0; const int steps = 6;   // ~0,18 s comme sur Mac
        anim = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        anim.Tick += (_, _) =>
        {
            step++;
            double t = step / (double)steps, e = 1 - Math.Pow(1 - t, 3);
            int L(int a, int b) => (int)Math.Round(a + (b - a) * e);
            WinUtil.Place(Win, L(from.X, to.X), L(from.Y, to.Y), L(from.Width, to.Width), L(from.Height, to.Height));
            if (step >= steps) anim!.Stop();
        };
        anim.Start();
    }

    /// Après un glissement, se range sur l'ancre la plus proche (gauche, centre, droite).
    void Snap()
    {
        var b = CurrentScreen().Bounds;
        var r = WinUtil.RectPx(Win);
        double x = r.X + r.Width / 2.0;
        var spots = new[] { ("left", b.Left + b.Width / 6.0), ("center", b.Left + b.Width / 2.0), ("right", b.Right - b.Width / 6.0) };
        Anchor = spots.OrderBy(s => Math.Abs(s.Item2 - x)).First().Item1;
    }

    /// focus: false = on affiche seulement (ce que tu dis pendant que Claudio travaille) sans prendre
    /// le clavier, sinon ses frappes atterriraient dans la barre au lieu de l'app pilotée.
    public void Show(string text = "", bool focus = true)
    {
        if (!expanded)
        {
            screen = Screen.FromPoint(System.Windows.Forms.Cursor.Position);
            expanded = true;
            Refresh();
            Place(true);
        }
        field.Text = text;
        if (!focus) return;
        var fg = Native.GetForegroundWindow();
        if (fg != WinUtil.Hwnd(Win)) prevForeground = fg;
        WinUtil.SetActivatable(Win, true);
        Win.Activate();
        Native.SetForegroundWindow(WinUtil.Hwnd(Win));
        field.Focus();
        Keyboard.Focus(field);
        field.CaretIndex = field.Text.Length;
    }

    public bool HasKeyboard => Win.IsActive;

    /// Referme la capsule sans la cacher (elle reste en haut, comme celle de Skydive),
    /// et rend le clavier à l'app que tu utilisais.
    public void Hide()
    {
        if (!expanded) return;
        expanded = false;
        field.Text = "";
        if (Win.IsActive && prevForeground != IntPtr.Zero) Native.SetForegroundWindow(prevForeground);
        WinUtil.SetActivatable(Win, false);
        Refresh();
        Place(true);
    }
}
