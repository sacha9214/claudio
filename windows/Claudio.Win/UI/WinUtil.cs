using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Screen = System.Windows.Forms.Screen;

namespace Claudio;

/// Fenêtres flottantes : ne prennent jamais le focus de l'app pilotée, restent au-dessus, invisibles pour la capture.
static class WinUtil
{
    /// --capturable : rend la barre et la bulle visibles dans les captures (vérification visuelle uniquement).
    public static bool Capturable;

    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr mon, int type, out uint x, out uint y);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Native.RECT r);

    public static IntPtr Hwnd(Window w) => new WindowInteropHelper(w).EnsureHandle();

    public static Window NewFloating(bool clickThrough = false)
    {
        var w = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            Topmost = true, ShowInTaskbar = false, ShowActivated = false, ResizeMode = ResizeMode.NoResize,
            Left = -10000, Top = -10000, Width = 10, Height = 10,
        };
        w.SourceInitialized += (_, _) => Float(w, clickThrough);
        return w;
    }

    public static void Float(Window w, bool clickThrough)
    {
        var h = Hwnd(w);
        long ex = (long)Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE);
        ex |= Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW;
        if (clickThrough) ex |= Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED;
        Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, (IntPtr)ex);
        if (!Capturable && !Native.SetWindowDisplayAffinity(h, Native.WDA_EXCLUDEFROMCAPTURE))
            Log.W("impossible d'exclure une fenêtre de Claudio de la capture (Windows 10 2004+ requis)");
    }

    /// Autorise (pour écrire dans la barre) ou interdit la prise du focus clavier.
    public static void SetActivatable(Window w, bool on)
    {
        var h = Hwnd(w);
        long ex = (long)Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE);
        ex = on ? ex & ~Native.WS_EX_NOACTIVATE : ex | Native.WS_EX_NOACTIVATE;
        Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, (IntPtr)ex);
    }

    public static double Scale(Screen s)
    {
        try
        {
            var mon = Native.MonitorFromPoint(new Native.POINT { X = s.Bounds.X + s.Bounds.Width / 2, Y = s.Bounds.Y + s.Bounds.Height / 2 }, Native.MONITOR_DEFAULTTONEAREST);
            if (GetDpiForMonitor(mon, 0, out var x, out _) == 0 && x > 0) return x / 96.0;
        }
        catch { }
        return 1;
    }

    public static System.Drawing.Rectangle RectPx(Window w)
    {
        GetWindowRect(Hwnd(w), out var r);
        return new System.Drawing.Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    public static Screen ScreenOf(Window w) => Screen.FromHandle(Hwnd(w));

    /// Place en pixels physiques, sans activer.
    public static void Place(Window w, int x, int y, int wPx = 0, int hPx = 0)
    {
        uint f = Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW | (wPx <= 0 ? Native.SWP_NOSIZE : 0);
        Native.SetWindowPos(Hwnd(w), Native.HWND_TOPMOST, x, y, wPx, hPx, f);
    }

    // MARK: style « verre » (boîte sombre arrondie, comme la version Mac avant macOS 26)
    public static readonly Brush GlassFill = Freeze(new SolidColorBrush(Color.FromArgb(0xE8, 0x16, 0x16, 0x19)));
    public static readonly Brush GlassStroke = Freeze(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)));
    public static readonly Brush White = Brushes.White;
    public static Brush Freeze(Brush b) { b.Freeze(); return b; }

    public static System.Windows.Controls.Border Glass(double radius, UIElement child) => new()
    {
        CornerRadius = new CornerRadius(radius), Background = GlassFill, BorderBrush = GlassStroke, BorderThickness = new Thickness(1),
        Child = child, Margin = new Thickness(6),
        Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.45, Color = Colors.Black },
    };
}
