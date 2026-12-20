using System;
using System.Windows.Interop;

namespace Claudio;

/// Raccourcis globaux (RegisterHotKey) : Alt+Espace pour parler à Claudio (ou une variante libre),
/// Ctrl+Maj+. pour arrêter — réservé seulement pendant le travail, comme ⌘⇧. sur Mac.
sealed class HotKeys
{
    const int TalkId = 1, StopId = 2;
    HwndSource? src;
    public Action OnTalk = () => { }, OnStop = () => { };
    public string TalkLabel { get; private set; } = "Alt+Espace";
    public string TalkCombo { get; private set; } = "alt+space";
    bool stopOn;

    public void Register()
    {
        var p = new HwndSourceParameters("ClaudioHotKeys") { ParentWindow = new IntPtr(-3) /* HWND_MESSAGE */, Width = 0, Height = 0 };
        src = new HwndSource(p);
        src.AddHook(WndProc);
        // Alt+Espace peut être pris (PowerToys Run, Copilot…) : on essaie des variantes libres
        var tries = new (uint mods, uint vk, string label, string combo)[]
        {
            (Native.MOD_ALT, 0x20, "Alt+Espace", "alt+space"),
            (Native.MOD_CONTROL | Native.MOD_ALT, 0x20, "Ctrl+Alt+Espace", "ctrl+alt+space"),
            (Native.MOD_CONTROL | Native.MOD_SHIFT, 0x20, "Ctrl+Maj+Espace", "ctrl+shift+space"),
        };
        foreach (var t in tries)
        {
            if (Native.RegisterHotKey(src.Handle, TalkId, t.mods | Native.MOD_NOREPEAT, t.vk))
            {
                TalkLabel = t.label; TalkCombo = t.combo;
                SystemHotKeys.ClaudioHotkey = t.combo;
                Log.I("raccourci : " + t.label);
                return;
            }
        }
        TalkLabel = "aucun (tous pris)";
        Log.W("aucun raccourci global libre pour parler à Claudio");
    }

    /// Ctrl+Maj+. arrête — enregistré seulement pendant le travail (les apps s'en servent sinon).
    public void StopShortcut(bool on)
    {
        if (src == null || on == stopOn) return;
        if (on)
        {
            // la touche « . » dépend de la disposition (AZERTY : Maj + touche ;)
            short r = Native.VkKeyScanEx('.', Native.GetKeyboardLayout(0));
            uint vk = r == -1 ? 0xBE : (uint)(r & 0xFF);
            stopOn = Native.RegisterHotKey(src.Handle, StopId, Native.MOD_CONTROL | Native.MOD_SHIFT | Native.MOD_NOREPEAT, vk);
        }
        else { Native.UnregisterHotKey(src.Handle, StopId); stopOn = false; }
    }

    IntPtr WndProc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY)
        {
            handled = true;
            if ((int)w == StopId) OnStop(); else if ((int)w == TalkId) OnTalk();
        }
        return IntPtr.Zero;
    }
}
