using System;
using System.Collections.Generic;
using System.Linq;

namespace Claudio;

/// Noms de touches → codes de touche virtuels Windows (VK_*). Données pures, testables partout.
public static class KeyNames
{
    public enum Mod { Ctrl, Alt, Shift, Win }

    public static readonly Dictionary<string, Mod?> Mods = new()
    {
        // « cmd » vient des habitudes Mac du modèle : sur Windows c'est Ctrl.
        ["ctrl"] = Mod.Ctrl, ["control"] = Mod.Ctrl, ["ctl"] = Mod.Ctrl, ["cmd"] = Mod.Ctrl, ["command"] = Mod.Ctrl,
        ["alt"] = Mod.Alt, ["option"] = Mod.Alt, ["opt"] = Mod.Alt, ["altgr"] = Mod.Alt,
        ["shift"] = Mod.Shift, ["maj"] = Mod.Shift,
        ["win"] = Mod.Win, ["windows"] = Mod.Win, ["super"] = Mod.Win, ["meta"] = Mod.Win, ["start"] = Mod.Win,
        ["fn"] = null,   // n'existe pas pour Windows : ignoré
    };

    public static readonly Dictionary<Mod, ushort> ModVk = new()
    {
        [Mod.Ctrl] = 0x11, [Mod.Alt] = 0x12, [Mod.Shift] = 0x10, [Mod.Win] = 0x5B,
    };

    /// nom -> (VK, touche étendue)
    public static readonly Dictionary<string, (ushort vk, bool ext)> Keys = Build();

    static Dictionary<string, (ushort, bool)> Build()
    {
        var m = new Dictionary<string, (ushort, bool)>();
        for (char c = 'a'; c <= 'z'; c++) m[c.ToString()] = ((ushort)char.ToUpperInvariant(c), false);
        for (char c = '0'; c <= '9'; c++) m[c.ToString()] = (c, false);
        for (int i = 1; i <= 24; i++) m["f" + i] = ((ushort)(0x6F + i), false);
        void A(ushort vk, bool ext, params string[] names) { foreach (var n in names) m[n] = (vk, ext); }
        A(0x0D, false, "return", "enter");
        A(0x0D, true, "kp_enter");
        A(0x09, false, "tab");
        A(0x20, false, "space");
        A(0x08, false, "backspace", "back_space");
        A(0x2E, true, "delete", "del", "forward_delete", "forwarddelete", "suppr");
        A(0x2D, true, "insert", "ins");
        A(0x1B, false, "escape", "esc");
        A(0x24, true, "home");
        A(0x23, true, "end");
        A(0x21, true, "page_up", "pageup", "prior");
        A(0x22, true, "page_down", "pagedown", "next");
        A(0x25, true, "left");
        A(0x26, true, "up");
        A(0x27, true, "right");
        A(0x28, true, "down");
        A(0x2C, true, "printscreen", "print", "prtsc", "snapshot", "print_screen");
        A(0x5D, true, "apps", "menu", "contextmenu", "context_menu");
        A(0x14, false, "capslock", "caps_lock");
        A(0x90, true, "numlock", "num_lock");
        A(0x13, false, "pause");
        A(0xAF, true, "volumeup", "volume_up", "audiovolumeup");
        A(0xAE, true, "volumedown", "volume_down", "audiovolumedown");
        A(0xAD, true, "volumemute", "volume_mute", "mute", "audiomute");
        A(0xB3, true, "playpause", "play_pause", "media_play_pause", "audioplay");
        A(0xB0, true, "nexttrack", "next_track", "media_next", "audionext");
        A(0xB1, true, "prevtrack", "prev_track", "media_prev", "audioprev");
        A(0xB2, true, "mediastop", "media_stop", "audiostop");
        A(0xA6, true, "browser_back");
        A(0xA7, true, "browser_forward");
        return m;
    }

    /// Symboles (« . », « / », « ` »…) : leur touche dépend de la disposition (AZERTY, QWERTY) ;
    /// la version Windows les résout au moment d'appuyer (VkKeyScanEx).
    public static readonly Dictionary<string, char> Symbols = new()
    {
        ["period"] = '.', ["comma"] = ',', ["slash"] = '/', ["backslash"] = '\\', ["minus"] = '-', ["plus"] = '+',
        ["equal"] = '=', ["semicolon"] = ';', ["apostrophe"] = '\'', ["grave"] = '`', ["bracketleft"] = '[', ["bracketright"] = ']',
    };

    public sealed record Combo(List<Mod> Mods, string? Key, ushort? Vk, bool Ext, char? Symbol);

    /// « ctrl+shift+t » → modificateurs + touche. Une touche seule de modificateur (« win », « alt ») est tapée seule.
    /// Lance CError si un nom est inconnu.
    public static Combo Parse(string combo)
    {
        var s = combo.Replace(" ", "");
        // « ctrl++ » ou « + » seul : la touche est le signe plus
        var parts = s == "+" ? new List<string> { "+" } : s.EndsWith("++") ? s[..^2].Split('+').Append("+").ToList() : s.Split('+').ToList();
        parts = parts.Where(p => p.Length > 0).ToList();
        if (parts.Count == 0) throw new CError("touche vide");
        var mods = new List<Mod>();
        foreach (var p in parts.Take(parts.Count - 1))
        {
            if (!Mods.TryGetValue(p.ToLowerInvariant(), out var md)) throw new CError("modificateur inconnu : " + p);
            if (md is Mod mm && !mods.Contains(mm)) mods.Add(mm);
        }
        var last = parts[^1];
        var key = last.ToLowerInvariant();
        if (Mods.TryGetValue(key, out var lm))
        {
            // touche de modificateur seule (ex. « win » ouvre Démarrer, « alt » affiche les lettres du ruban)
            if (lm is Mod l2) return new Combo(mods, key, ModVk[l2], l2 == Mod.Win, null);
            return new Combo(mods, null, null, false, null);
        }
        if (Keys.TryGetValue(key, out var k)) return new Combo(mods, key, k.vk, k.ext, null);
        if (Symbols.TryGetValue(key, out var sym)) return new Combo(mods, key, null, false, sym);
        if (last.Length == 1) return new Combo(mods, last, null, false, last[0]);
        throw new CError("touche inconnue : " + last);
    }

    public static List<Mod> ParseMods(string? s)
    {
        var r = new List<Mod>();
        foreach (var p in (s ?? "").Replace(" ", "").Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Mods.TryGetValue(p.ToLowerInvariant(), out var m)) throw new CError("modificateur inconnu : " + p);
            if (m is Mod mm && !r.Contains(mm)) r.Add(mm);
        }
        return r;
    }
}
