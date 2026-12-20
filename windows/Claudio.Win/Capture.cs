using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation.Metadata;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;
using Screen = System.Windows.Forms.Screen;

namespace Claudio;

[ComImport, System.Runtime.InteropServices.Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IGraphicsCaptureItemInterop
{
    [PreserveSig] int CreateForWindow(IntPtr window, ref Guid iid, out IntPtr result);
    [PreserveSig] int CreateForMonitor(IntPtr monitor, ref Guid iid, out IntPtr result);
}

/// Écran vu par le modèle. Comme Skydive / la version Mac :
/// - un flux continu Windows.Graphics.Capture dit à quel instant l'écran a changé pour la dernière fois
///   (il n'envoie une image que quand quelque chose bouge) : c'est ce qui permet d'attendre juste ce qu'il faut
///   après une action (WaitSettled) ;
/// - l'image elle-même est prise au moment voulu par GDI, déjà réduite (bord max 800 px en mode rapide),
///   puis encodée en JPEG. Les fenêtres de Claudio sont exclues (WDA_EXCLUDEFROMCAPTURE).
sealed class Capture
{
    public static readonly Capture Shared = new();

    readonly object gate = new();
    public int MaxEdge = 1280;
    public int ImgW { get; private set; } = 1280;
    public int ImgH { get; private set; } = 720;
    /// Écran filmé, en pixels physiques du bureau virtuel.
    public Rectangle Bounds { get; private set; }
    /// Nom de l'écran filmé (plusieurs écrans : on suit celui où l'on travaille, comme Skydive).
    public string DisplayId { get; private set; } = Screen.PrimaryScreen?.DeviceName ?? "";

    double latestTime;
    public double LatestTime { get { lock (gate) return latestTime; } }
    public bool Streaming { get; private set; }
    bool started;

    GraphicsCaptureSession? session;
    Direct3D11CaptureFramePool? pool;
    IDirect3DDevice? device;

    public static List<Screen> ActiveDisplays() =>
        Screen.AllScreens.OrderBy(s => s.Primary ? 0 : 1).ThenBy(s => s.Bounds.X).ToList();

    /// Écran qui contient ce point (souris, fenêtre…).
    public static Screen? DisplayAt(Point p) => ActiveDisplays().FirstOrDefault(s => s.Bounds.Contains(p));

    public double Scale => Bounds.Width / (double)ImgW;   // px image -> px écran

    public Point ToPoints(double[] xy) => new(
        Bounds.X + (int)Math.Round(Math.Min(Math.Max(0, xy[0]) * Scale, Bounds.Width - 1)),
        Bounds.Y + (int)Math.Round(Math.Min(Math.Max(0, xy[1]) * Scale, Bounds.Height - 1)));

    public (int x, int y) ToImage(Point p) => ((int)((p.X - Bounds.X) / Scale), (int)((p.Y - Bounds.Y) / Scale));

    public bool HasFrame => started && Bounds.Width > 0;

    public void Select(string id)
    {
        if (id == DisplayId && started) return;
        DisplayId = id;
        Start();
    }

    /// Demande (Windows 11) le droit de filmer sans le cadre jaune. Sans effet sur Windows 10.
    public static async Task RequestBorderlessAsync()
    {
        try
        {
            if (ApiInformation.IsTypePresent("Windows.Graphics.Capture.GraphicsCaptureAccess"))
                await GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless);
        }
        catch (Exception e) { Log.W("capture sans bordure refusée : " + e.Message); }
    }

    public void Start()
    {
        var s = ActiveDisplays().FirstOrDefault(x => x.DeviceName == DisplayId) ?? Screen.PrimaryScreen ?? ActiveDisplays()[0];
        DisplayId = s.DeviceName;
        Bounds = s.Bounds;
        double k = Math.Min(1, MaxEdge / (double)Math.Max(Bounds.Width, Bounds.Height));
        ImgW = (int)Math.Round(Bounds.Width * k);
        ImgH = (int)Math.Round(Bounds.Height * k);
        started = true;
        StopStream();
        try { StartStream(s); }
        catch (Exception e) { Streaming = false; Log.W("flux Windows.Graphics.Capture indisponible (attente fixe à la place) : " + e.Message); }
    }

    void StartStream(Screen s)
    {
        if (!GraphicsCaptureSession.IsSupported()) throw new CError("Windows.Graphics.Capture non pris en charge");
        var hmon = Native.MonitorFromPoint(new Native.POINT { X = s.Bounds.X + s.Bounds.Width / 2, Y = s.Bounds.Y + s.Bounds.Height / 2 }, Native.MONITOR_DEFAULTTONEAREST);
        var item = ItemForMonitor(hmon);
        device ??= CreateDevice();
        // une image ne sert qu'à dater le dernier changement : 2 tampons suffisent
        var p = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
        p.FrameArrived += (fp, _) =>
        {
            using var f = fp.TryGetNextFrame();
            if (f != null) lock (gate) latestTime = Clock.Now;
        };
        var sess = p.CreateCaptureSession(item);
        try { sess.IsCursorCaptureEnabled = true; } catch { }
        if (ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsBorderRequired"))
            try { sess.IsBorderRequired = false; } catch { }
        sess.StartCapture();
        pool = p; session = sess; Streaming = true;
    }

    void StopStream()
    {
        try { session?.Dispose(); } catch { }
        try { pool?.Dispose(); } catch { }
        session = null; pool = null; Streaming = false;
    }

    static IDirect3DDevice CreateDevice()
    {
        int hr = Native.D3D11CreateDevice(IntPtr.Zero, 1 /* matériel */, IntPtr.Zero, 0x20 /* BGRA */, IntPtr.Zero, 0, 7,
                                          out var d3d, out _, out var ctx);
        Marshal.ThrowExceptionForHR(hr);
        try
        {
            var iid = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");   // IDXGIDevice
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d3d, ref iid, out var dxgi));
            try
            {
                Marshal.ThrowExceptionForHR(Native.CreateDirect3D11DeviceFromDXGIDevice(dxgi, out var insp));
                try { return MarshalInterface<IDirect3DDevice>.FromAbi(insp); }
                finally { Marshal.Release(insp); }
            }
            finally { Marshal.Release(dxgi); }
        }
        finally
        {
            Marshal.Release(d3d);
            if (ctx != IntPtr.Zero) Marshal.Release(ctx);
        }
    }

    static GraphicsCaptureItem ItemForMonitor(IntPtr hmon)
    {
        var factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem");
        var iid = typeof(IGraphicsCaptureItemInterop).GUID;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(factory.ThisPtr, ref iid, out var p));
        try
        {
            var interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(p);
            var itemIid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");   // IGraphicsCaptureItem
            Marshal.ThrowExceptionForHR(interop.CreateForMonitor(hmon, ref itemIid, out var itemPtr));
            try { return GraphicsCaptureItem.FromAbi(itemPtr); }
            finally { Marshal.Release(itemPtr); }
        }
        finally { Marshal.Release(p); }
    }

    /// Attend que l'écran se stabilise après une action : 1re image capturée au moins `delay` après l'action
    /// (l'app a eu le temps de se redessiner), ou rien de neuf en 150 ms = écran inchangé.
    /// Pas d'attente « écran immobile » : une vidéo en fond ne s'arrête jamais et coûterait le maximum à chaque tour.
    public void WaitSettled(double after, double delay = 0.08, double max = 0.3)
    {
        var start = Clock.Now;
        if (!Streaming)
        {
            // sans flux : on laisse juste à l'app le temps de se redessiner
            while (Clock.Now < after + 0.12 && Clock.Now - start < max) Thread.Sleep(3);
            return;
        }
        while (Clock.Now - start < max)
        {
            double now = Clock.Now, lt = LatestTime;
            if (lt >= after + delay) return;
            if (lt <= after && now - after > 0.15) return;   // rien n'a bougé à l'écran
            Thread.Sleep(3);
        }
    }

    /// Capture GDI d'une zone de l'écran (px physiques), réduite à w×h, curseur dessiné.
    /// `use` reçoit un Bitmap posé directement sur les pixels (aucune copie), valable pendant l'appel.
    T Grab<T>(Rectangle src, int w, int h, bool cursor, Func<Bitmap, T> use)
    {
        var screenDc = Native.GetDC(IntPtr.Zero);
        var mem = Native.CreateCompatibleDC(screenDc);
        var bmi = new Native.BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        var hbmp = Native.CreateDIBSection(screenDc, ref bmi, 0, out var bits, IntPtr.Zero, 0);
        var old = Native.SelectObject(mem, hbmp);
        try
        {
            if (w == src.Width && h == src.Height)
                Native.BitBlt(mem, 0, 0, w, h, screenDc, src.X, src.Y, Native.SRCCOPY);
            else
            {
                Native.SetStretchBltMode(mem, Native.HALFTONE);
                Native.SetBrushOrgEx(mem, 0, 0, IntPtr.Zero);
                Native.StretchBlt(mem, 0, 0, w, h, screenDc, src.X, src.Y, src.Width, src.Height, Native.SRCCOPY);
            }
            if (cursor) DrawCursor(mem, src, w / (double)src.Width);
            using var bmp = new Bitmap(w, h, w * 4, PixelFormat.Format32bppRgb, bits);
            return use(bmp);
        }
        finally
        {
            Native.SelectObject(mem, old);
            Native.DeleteObject(hbmp);
            Native.DeleteDC(mem);
            Native.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    static void DrawCursor(IntPtr dc, Rectangle src, double k)
    {
        var ci = new Native.CURSORINFO { cbSize = Marshal.SizeOf<Native.CURSORINFO>() };
        if (!Native.GetCursorInfo(ref ci) || (ci.flags & Native.CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero) return;
        if (!src.Contains(ci.pt.X, ci.pt.Y)) return;
        int hx = 0, hy = 0;
        if (Native.GetIconInfo(ci.hCursor, out var ii))
        {
            hx = ii.xHotspot; hy = ii.yHotspot;
            if (ii.hbmMask != IntPtr.Zero) Native.DeleteObject(ii.hbmMask);
            if (ii.hbmColor != IntPtr.Zero) Native.DeleteObject(ii.hbmColor);
        }
        int size = Math.Max(14, (int)Math.Round(32 * k));
        double ks = size / 32.0;
        int x = (int)Math.Round((ci.pt.X - src.X) * k - hx * ks), y = (int)Math.Round((ci.pt.Y - src.Y) * k - hy * ks);
        Native.DrawIconEx(dc, x, y, ci.hCursor, size, size, 0, IntPtr.Zero, Native.DI_NORMAL);
    }

    static readonly ImageCodecInfo JpegCodec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    static string ToJpegBase64(Bitmap bmp, long quality)
    {
        using var ms = new MemoryStream();
        using var ps = new EncoderParameters(1);
        ps.Param[0] = new EncoderParameter(Encoder.Quality, quality);
        bmp.Save(ms, JpegCodec, ps);
        return Convert.ToBase64String(ms.GetBuffer(), 0, (int)ms.Length);
    }

    /// JPEG base64 de l'écran maintenant + l'instant où il a été vu.
    public (string b64, double seenAt)? Jpeg(long quality = 60)
    {
        if (!HasFrame) return null;
        try
        {
            var t = Clock.Now;
            return (Grab(Bounds, ImgW, ImgH, true, b => ToJpegBase64(b, quality)), t);
        }
        catch (Exception e) { Log.W("capture : " + e.Message); return null; }
    }

    /// Pixels BGRA de l'image envoyée au modèle (pour le banc d'essai local).
    public (byte[] px, int w, int h, double t)? Bgra()
    {
        if (!HasFrame) return null;
        var t = Clock.Now;
        int w = ImgW, h = ImgH;
        var px = Grab(Bounds, w, h, false, b =>
        {
            var data = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try { var a = new byte[w * h * 4]; for (int y = 0; y < h; y++) Marshal.Copy(data.Scan0 + y * data.Stride, a, y * w * 4, w * 4); return a; }
            finally { b.UnlockBits(data); }
        });
        return (px, w, h, t);
    }

    /// Zoom : capture en pleine résolution d'une zone (en px image), agrandie à la taille de l'image.
    public string Zoom(double[] r)
    {
        double s = Scale;
        var rect = new Rectangle(Bounds.X + (int)(r[0] * s), Bounds.Y + (int)(r[1] * s),
                                 Math.Max(1, (int)((r[2] - r[0]) * s)), Math.Max(1, (int)((r[3] - r[1]) * s)));
        double k = Math.Min(ImgW / (double)rect.Width, ImgH / (double)rect.Height);
        return Grab(rect, Math.Max(1, (int)(rect.Width * k)), Math.Max(1, (int)(rect.Height * k)), true, b => ToJpegBase64(b, 70));
    }
}
