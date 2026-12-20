using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Claudio;

/// Crochets clavier/souris bas niveau sur un fil dédié (sa propre boucle de messages : jamais bloquée
/// par l'interface). Sert à Échap ×2 et à la pause quand l'utilisateur reprend la main.
/// Nos propres événements portent Control.Magic dans dwExtraInfo.
sealed class Hooks
{
    public enum MouseKind { Move, Button, Wheel }
    /// (vk, envoyé par Claudio)
    public Action<int, bool> OnKey = (_, _) => { };
    /// (genre, x, y) — seulement les événements de l'utilisateur, et seulement si `WantMouse`
    public Action<MouseKind, int, int> OnMouse = (_, _, _) => { };
    public volatile bool WantMouse;

    Native.HookProc? kbProc, msProc;
    uint threadId;

    public void Start()
    {
        var ready = new ManualResetEventSlim();
        var th = new Thread(() =>
        {
            threadId = Native.GetCurrentThreadId();
            kbProc = KeyProc; msProc = MouseProc;
            var mod = Native.GetModuleHandle(null);
            var kb = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, kbProc, mod, 0);
            var ms = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, msProc, mod, 0);
            if (kb == IntPtr.Zero || ms == IntPtr.Zero) Log.W("crochets clavier/souris : " + Marshal.GetLastWin32Error());
            ready.Set();
            while (Native.GetMessage(out var m, IntPtr.Zero, 0, 0) > 0) { Native.TranslateMessage(ref m); Native.DispatchMessage(ref m); }
            if (kb != IntPtr.Zero) Native.UnhookWindowsHookEx(kb);
            if (ms != IntPtr.Zero) Native.UnhookWindowsHookEx(ms);
        }) { IsBackground = true, Name = "Claudio hooks" };
        th.Start();
        ready.Wait(2000);
    }

    public void Stop() { if (threadId != 0) Native.PostThreadMessage(threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero); }

    IntPtr KeyProc(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0 && ((int)w == Native.WM_KEYDOWN || (int)w == Native.WM_SYSKEYDOWN))
        {
            var k = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(l);
            try { OnKey((int)k.vkCode, (ulong)k.dwExtraInfo == Control.Magic); } catch { }
        }
        return Native.CallNextHookEx(IntPtr.Zero, code, w, l);
    }

    IntPtr MouseProc(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0 && WantMouse)
        {
            var m = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(l);
            if ((ulong)m.dwExtraInfo != Control.Magic)
            {
                int msg = (int)w;
                var kind = msg == Native.WM_MOUSEMOVE ? MouseKind.Move
                    : msg is Native.WM_MOUSEWHEEL or Native.WM_MOUSEHWHEEL ? MouseKind.Wheel
                    : msg is Native.WM_LBUTTONDOWN or Native.WM_RBUTTONDOWN ? MouseKind.Button : (MouseKind?)null;
                if (kind is MouseKind kd) try { OnMouse(kd, m.pt.X, m.pt.Y); } catch { }
            }
        }
        return Native.CallNextHookEx(IntPtr.Zero, code, w, l);
    }
}
