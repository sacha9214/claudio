using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;

namespace Claudio;

/// Raccourcis système réels de ce PC (l'équivalent des « symbolicHotKeys » lus sur Mac) :
/// les raccourcis Windows par défaut, moins ceux que le registre désactive ici.
static class SystemHotKeys
{
    static readonly (string name, string keys)[] Defaults =
    {
        ("Menu Démarrer", "win"), ("Recherche", "win+s"), ("Changer de fenêtre", "alt+tab"), ("Vue des tâches", "win+tab"),
        ("Afficher le bureau", "win+d"), ("Explorateur", "win+e"), ("Paramètres", "win+i"), ("Exécuter", "win+r"),
        ("Menu avancé", "win+x"), ("Historique du presse-papiers", "win+v"), ("Emojis", "win+."),
        ("Capture d'une zone", "win+shift+s"), ("Gestionnaire des tâches", "ctrl+shift+escape"),
        ("Paramètres rapides", "win+a"), ("Notifications", "win+n"), ("Verrouiller", "win+l"),
        ("Agrandir la fenêtre", "win+up"), ("Ancrer à gauche / à droite", "win+left / win+right"),
        ("Fenêtre vers l'autre écran", "win+shift+left / win+shift+right"), ("Tout réduire", "win+m"),
        ("Nouveau bureau", "win+ctrl+d"), ("Bureau précédent / suivant", "win+ctrl+left / win+ctrl+right"),
        ("Dispositions d'ancrage", "win+z"), ("Changer de langue de saisie", "win+space"),
    };

    static object? Reg(string path, string name)
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(path); return k?.GetValue(name); } catch { return null; }
    }

    static int? RegInt(string path, string name)
    {
        var v = Reg(path, name);
        if (v is int i) return i;
        if (v is string s && int.TryParse(s, out var j)) return j;
        return null;
    }

    /// Raccourci global pris par Claudio (pour que le modèle ne l'utilise pas).
    public static string? ClaudioHotkey;

    public static string Summary
    {
        get
        {
            bool noWin = RegInt(@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoWinKeys") == 1;
            var disabledLetters = (Reg(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "DisabledHotkeys") as string ?? "").ToLowerInvariant();
            bool snapOff = (Reg(@"Control Panel\Desktop", "WindowArrangementActive") as string) == "0";
            bool clipHistory = RegInt(@"Software\Microsoft\Clipboard", "EnableClipboardHistory") == 1;
            bool prtScSnip = RegInt(@"Control Panel\Keyboard", "PrintScreenKeyForSnippingEnabled") != 0;   // activé par défaut sur Windows 11

            var on = new List<string>();
            var off = new List<string>();
            foreach (var (name, keys) in Defaults)
            {
                bool enabled = true;
                if (keys.StartsWith("win") && noWin) enabled = false;
                if (keys.StartsWith("win+") && keys.Length == 5 && disabledLetters.Contains(keys[4])) enabled = false;
                if (snapOff && (keys.Contains("win+left") || keys == "win+z")) enabled = false;
                if (keys == "win+v" && !clipHistory) { off.Add($"{name} ({keys} : historique désactivé ici)"); continue; }
                if (keys == ClaudioHotkey) enabled = false;
                if (enabled) on.Add($"{name} : {keys}"); else off.Add($"{name} ({keys})");
            }
            on.Add(prtScSnip ? "Impr. écran : printscreen ouvre l'outil Capture" : "Impr. écran : printscreen copie l'écran");
            var s = "Raccourcis système réels de ce PC : " + string.Join(" · ", on);
            if (off.Count > 0) s += "\nDésactivés ici (ne les utilise pas) : " + string.Join(" · ", off);
            if (ClaudioHotkey != null) s += $"\n{ClaudioHotkey} est réservé à Claudio : ne l'utilise pas.";
            return s;
        }
    }
}
