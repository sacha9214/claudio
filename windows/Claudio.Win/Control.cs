using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Claudio;

/// Souris + clavier via SendInput. Chaque événement porte `Magic` dans dwExtraInfo pour
/// distinguer nos actions de celles de l'utilisateur (reprise de la main), comme le tag CGEvent sur Mac.
static class Control
{
    public const ulong Magic = 0x0C1A0D10;
    /// Durée du glissement du curseur (0 = téléportation, le plus rapide).
    public static double Glide;
    /// Dernier envoi d'événement (pour ignorer nos propres frappes sur le raccourci global de Claudio).
    public static double LastSentAt = -10;

    static void Send(params Native.INPUT[] inputs)
    {
        if (inputs.Length == 0) return;
        LastSentAt = Clock.Now;
        if (Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Native.INPUT>()) == 0)
            throw new CError("SendInput refusé (fenêtre d'une app lancée en administrateur ? Windows bloque alors les clics de Claudio)");
    }

    static Native.INPUT Mouse(uint flags, int dx = 0, int dy = 0, int data = 0) => new()
    {
        type = Native.INPUT_MOUSE,
        U = new Native.InputUnion { mi = new Native.MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags, dwExtraInfo = (UIntPtr)Magic } },
    };

    static Native.INPUT Key(ushort vk, bool up, bool ext = false, ushort scan = 0, bool unicode = false)
    {
        uint f = (up ? Native.KEYEVENTF_KEYUP : 0) | (ext ? Native.KEYEVENTF_EXTENDEDKEY : 0) | (unicode ? Native.KEYEVENTF_UNICODE : 0);
        if (!unicode && scan == 0) scan = (ushort)Native.MapVirtualKey(vk, 0);
        return new()
        {
            type = Native.INPUT_KEYBOARD,
            U = new Native.InputUnion { ki = new Native.KEYBDINPUT { wVk = unicode ? (ushort)0 : vk, wScan = scan, dwFlags = f, dwExtraInfo = (UIntPtr)Magic } },
        };
    }

    public static Point MousePos { get { Native.GetCursorPos(out var p); return new Point(p.X, p.Y); } }

    static Native.INPUT AbsMove(Point p)
    {
        int vx = Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN), vy = Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN);
        int vw = Math.Max(2, Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN)), vh = Math.Max(2, Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN));
        int dx = (int)Math.Round((p.X - vx) * 65535.0 / (vw - 1)), dy = (int)Math.Round((p.Y - vy) * 65535.0 / (vh - 1));
        return Mouse(Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK, dx, dy);
    }

    public static void Move(Point p)
    {
        if (Glide > 0)
        {
            var a = MousePos;
            int steps = Math.Max(3, (int)(Glide * 120));
            for (int i = 1; i <= steps; i++)
            {
                double t = i / (double)steps;
                double e = t < 0.5 ? 2 * t * t : 1 - Math.Pow(-2 * t + 2, 2) / 2;
                Send(AbsMove(new Point((int)(a.X + (p.X - a.X) * e), (int)(a.Y + (p.Y - a.Y) * e))));
                Thread.Sleep(Math.Max(1, (int)(Glide * 1000 / steps)));
            }
        }
        Send(AbsMove(p));
        Native.SetCursorPos(p.X, p.Y);   // l'arrondi des coordonnées normalisées peut décaler d'un pixel
    }

    static void WithMods(List<KeyNames.Mod> mods, Action body)
    {
        foreach (var m in mods) Send(Key(KeyNames.ModVk[m], false, m == KeyNames.Mod.Win));
        try { body(); }
        finally { for (int i = mods.Count - 1; i >= 0; i--) Send(Key(KeyNames.ModVk[mods[i]], true, mods[i] == KeyNames.Mod.Win)); }
    }

    /// Renvoie l'instant (Clock.Now) où le clic est parti.
    public static double Click(Point? p, bool right = false, int count = 1, string? mods = null)
    {
        var pt = p ?? MousePos;
        if (p != null) { Move(pt); Thread.Sleep(8); }
        var m = KeyNames.ParseMods(mods);
        uint down = right ? Native.MOUSEEVENTF_RIGHTDOWN : Native.MOUSEEVENTF_LEFTDOWN;
        uint up = right ? Native.MOUSEEVENTF_RIGHTUP : Native.MOUSEEVENTF_LEFTUP;
        double t = Clock.Now;
        WithMods(m, () =>
        {
            for (int n = 1; n <= Math.Max(1, count); n++)
            {
                Send(Mouse(down), Mouse(up));
                if (n < count) Thread.Sleep(30);
            }
        });
        return t;
    }

    public static void Drag(Point a, Point b, string? mods = null)
    {
        var m = KeyNames.ParseMods(mods);
        Move(a);
        WithMods(m, () =>
        {
            Send(Mouse(Native.MOUSEEVENTF_LEFTDOWN));
            for (int i = 1; i <= 12; i++)
            {
                double t = i / 12.0;
                Send(AbsMove(new Point((int)(a.X + (b.X - a.X) * t), (int)(a.Y + (b.Y - a.Y) * t))));
                Thread.Sleep(10);
            }
            Native.SetCursorPos(b.X, b.Y);
            Send(Mouse(Native.MOUSEEVENTF_LEFTUP));
        });
    }

    /// Un cran Windows = 3 lignes, comme les 3 lignes par cran de la version Mac.
    public static void Scroll(string dir, int amount, Point? at, string? mods = null)
    {
        if (at is Point p) Move(p);
        var m = KeyNames.ParseMods(mods);
        int n = Math.Max(1, amount) * 120;
        WithMods(m, () =>
        {
            switch (dir)
            {
                case "up": Send(Mouse(Native.MOUSEEVENTF_WHEEL, data: n)); break;
                case "down": Send(Mouse(Native.MOUSEEVENTF_WHEEL, data: -n)); break;
                case "left": Send(Mouse(Native.MOUSEEVENTF_HWHEEL, data: -n)); break;
                case "right": Send(Mouse(Native.MOUSEEVENTF_HWHEEL, data: n)); break;
            }
        });
    }

    /// Texte en Unicode (indépendant de la disposition AZERTY/QWERTY). Retour à la ligne = vraie touche Entrée.
    public static void Type(string text)
    {
        var units = text.Replace("\r\n", "\n").ToCharArray();
        // texte court : un caractère à la fois (certaines apps, comme la Calculatrice, perdent des caractères en rafale) ;
        // texte long : paquets de 20, bien plus rapide
        int step = units.Length <= 80 ? 1 : 20;
        int i = 0;
        while (i < units.Length)
        {
            int end = Math.Min(i + step, units.Length);
            if (end < units.Length && char.IsHighSurrogate(units[end - 1])) end++;   // ne coupe pas un emoji
            var batch = new List<Native.INPUT>();
            for (int k = i; k < end; k++)
            {
                char c = units[k];
                if (c == '\n') { batch.Add(Key(0x0D, false)); batch.Add(Key(0x0D, true)); }
                else if (c == '\t') { batch.Add(Key(0x09, false)); batch.Add(Key(0x09, true)); }
                else { batch.Add(Key(0, false, scan: c, unicode: true)); batch.Add(Key(0, true, scan: c, unicode: true)); }
            }
            Send(batch.ToArray());
            Thread.Sleep(step == 1 ? 3 : 6);
            i = end;
        }
    }

    /// Disposition clavier de l'app au premier plan (pour trouver la touche d'un symbole).
    static IntPtr ForegroundLayout()
    {
        var tid = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out _);
        return Native.GetKeyboardLayout(tid);
    }

    public static void Press(string combo, int repeat = 1)
    {
        var c = KeyNames.Parse(combo);
        var mods = new List<KeyNames.Mod>(c.Mods);
        ushort vk; bool ext = c.Ext;
        if (c.Vk is ushort v) vk = v;
        else if (c.Symbol is char sym)
        {
            short r = Native.VkKeyScanEx(sym, ForegroundLayout());
            if (r == -1)
            {
                // symbole absent de la disposition : on le tape s'il n'y a pas de modificateur
                if (mods.Count == 0) { for (int i = 0; i < Math.Max(1, repeat); i++) Type(sym.ToString()); return; }
                throw new CError($"touche « {sym} » introuvable sur ce clavier");
            }
            vk = (ushort)(r & 0xFF);
            int shiftState = (r >> 8) & 0xFF;
            if ((shiftState & 1) != 0 && !mods.Contains(KeyNames.Mod.Shift)) mods.Add(KeyNames.Mod.Shift);
            if ((shiftState & 6) == 6) { if (!mods.Contains(KeyNames.Mod.Ctrl)) mods.Add(KeyNames.Mod.Ctrl); if (!mods.Contains(KeyNames.Mod.Alt)) mods.Add(KeyNames.Mod.Alt); }
        }
        else
        {
            // seulement des modificateurs (ex. « fn ») : rien à taper
            return;
        }
        // touche de modificateur seule (« win », « alt ») : on l'enlève des modificateurs pour la taper seule
        var self = KeyNames.ModVk.FirstOrDefault(kv => kv.Value == vk);
        if (KeyNames.ModVk.ContainsValue(vk)) mods.Remove(self.Key);
        WithMods(mods, () =>
        {
            for (int i = 0; i < Math.Max(1, Math.Min(repeat, 100)); i++)
            {
                Send(Key(vk, false, ext), Key(vk, true, ext));
                Thread.Sleep(10);
            }
        });
    }
}
