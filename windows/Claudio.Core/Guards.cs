using System;
using System.Collections.Generic;
using System.Linq;

namespace Claudio;

/// Gardes de l'agent (mêmes règles que Agent.swift, raccourcis traduits pour Windows).
/// Logique pure, testée par Claudio.Tests ; Agent.cs les applique.
public static class Guards
{
    // MARK: A1 — wait adaptatif

    /// « attends 3 secondes » : l'utilisateur veut une durée exacte (sinon wait rend la main dès que l'écran est stable).
    public static bool LiteralWait(string task)
    {
        var l = task.ToLowerInvariant();
        return new[] { "attends", "attendre", "attente", "seconde", "patiente", "second", "wait for", "wait " }.Any(l.Contains);
    }

    /// Fin d'un wait adaptatif : au moins 150 ms d'attente, puis 250 ms sans nouvelle image.
    public static bool WaitSettled(double elapsed, double sinceLastFrame) => elapsed >= 0.15 && sinceLastFrame >= 0.25;

    // MARK: A2 — pas de done sans avoir vu l'écran

    /// La demande attend une information, une vérification d'état ou se répète : il faut voir l'écran avant de finir.
    public static bool WantsInfo(string t)
    {
        var l = " " + t.ToLowerInvariant().Replace('’', '\'') + " ";
        if (l.Contains('?')) return true;
        // tâches répétées ou qui dépendent de ce qui apparaît
        if (new[] { " recommence", " répète", " jusqu'à", " dès qu", " à chaque", " chaque fois", " tant que", " toutes les", " tous les",
                    " repeat", " until", " every time", " each time", " whenever", " as long as", " all the ", " every " }.Any(l.Contains)) return true;
        // bascules (son, Wi-Fi, mode…) : l'état après le clic doit être vérifié sur l'image
        if (new[] { " coupe", " couper", " remets le son", " mets le son", " active", " activer", " désactive", " désactiver", " allume", " éteins",
                    " éteindre", " sourdine", " mute", " plein écran", " mode sombre", " mode clair",
                    " unmute", " turn on", " turn off", " switch on", " switch off", " enable", " disable", " full screen", " fullscreen", " dark mode", " light mode", " toggle" }.Any(l.Contains)) return true;
        return new[] { " trouve", " calcule", " calculer", " convertis", " traduis", " cherche", " vérifie", " relève", " regarde si", " dis-moi", " dis moi", " dire ", " lis ", " lire ",
                       " résume", " combien", " quel", " quelle", " qui ", " quand ", " où ", " pourquoi", " comment ", " liste",
                       " explique", " compare", " identifie", " analyse", " est-ce que", " c'est quoi", " recherche",
                       " what", " which", " who ", " when ", " where", " why", " how ", " find", " search", " look up", " check", " tell me", " read ", " summar", " list",
                       " explain", " calculate", " convert", " translate", " is there", " are there" }.Any(l.Contains);
    }

    /// Outils après lesquels un done immédiat reste permis (leur résultat est déjà vérifié).
    public static readonly HashSet<string> SelfChecked = new() { "tab_sound", "annotate" };

    // MARK: A3 — escalade

    /// Une erreur « de garde » (pas une vraie erreur d'action) ne fait pas passer sur Sonnet.
    public static bool IsRealError(string content) =>
        !(content.StartsWith("Interrompu") || content.StartsWith("Pause") || content.StartsWith("Not executed") || content.Contains("Pas encore fini"));

    // MARK: A5 — montrer sans agir

    public static bool ShowOnly(string t)
    {
        var l = t.ToLowerInvariant().Replace('’', '\'');
        return new[] { "sans cliquer", "ne clique pas", "sans appuyer", "montre-moi", "montre moi", "indique-moi où", "où se trouve", "où est le", "où est la",
                       "without clicking", "don't click", "do not click", "without pressing", "show me where", "where is", "where's", "point to" }.Any(l.Contains)
            && !new[] { "puis clique", "et clique", "puis appuie", "et appuie", "et ouvre", "puis ouvre", "and click", "then click", "and press", "then press", "and open", "then open" }.Any(l.Contains);
    }

    public static readonly HashSet<string> Acting = new()
        { "left_click", "double_click", "triple_click", "right_click", "press", "type", "key", "menu", "left_click_drag" };

    // MARK: A4 / A6 — raccourcis : forme canonique (cmd → ctrl, ordre des modificateurs fixe)

    static readonly Dictionary<string, string> ModAlias = new()
    {
        ["cmd"] = "ctrl", ["command"] = "ctrl", ["control"] = "ctrl", ["ctl"] = "ctrl", ["ctrl"] = "ctrl",
        ["alt"] = "alt", ["option"] = "alt", ["opt"] = "alt", ["altgr"] = "altgr",
        ["shift"] = "shift", ["maj"] = "shift", ["win"] = "win", ["super"] = "win", ["meta"] = "win",
    };
    static readonly Dictionary<string, string> KeyAlias = new()
    {
        ["return"] = "enter", ["entrée"] = "enter", ["entree"] = "enter", ["del"] = "delete", ["suppr"] = "delete",
        ["backspace"] = "backspace", ["retour"] = "backspace", ["esc"] = "escape", ["échap"] = "escape",
    };
    static readonly string[] ModOrder = { "ctrl", "alt", "altgr", "shift", "win" };

    /// « Cmd + Return » → « ctrl+enter » ; « shift+ctrl+del » → « ctrl+shift+delete ».
    public static string NormCombo(string combo)
    {
        var c = combo.ToLowerInvariant().Replace(" ", "");
        if (c.Length == 0) return "";
        var parts = new List<string>();
        // « ctrl++ » : la touche + elle-même
        if (c.EndsWith("++")) { parts.AddRange(c[..^2].Split('+', StringSplitOptions.RemoveEmptyEntries)); parts.Add("+"); }
        else parts.AddRange(c.Split('+', StringSplitOptions.RemoveEmptyEntries));
        var mods = new HashSet<string>();
        string key = "";
        foreach (var p in parts)
        {
            if (ModAlias.TryGetValue(p, out var m)) mods.Add(m);
            else key = KeyAlias.TryGetValue(p, out var k) ? k : p;
        }
        var outp = ModOrder.Where(mods.Contains).ToList();
        if (key.Length > 0) outp.Add(key);
        return string.Join("+", outp);
    }

    /// Fermetures : une confirmation (« Quitter le site ? », « Enregistrer ? ») peut s'ouvrir juste après.
    public static readonly HashSet<string> CloseKeys = new() { "ctrl+w", "ctrl+q", "ctrl+shift+w", "alt+f4", "ctrl+f4", "ctrl+shift+q" };
    public static bool IsClose(string combo) => CloseKeys.Contains(NormCombo(combo));

    // MARK: A6 — actions sensibles (validation obligatoire)

    public static readonly string[] SensitiveWords =
    {
        "envoyer", "send", "supprimer", "delete", "effacer", "erase", "publier", "publish", "poster", "post",
        "tweeter", "acheter", "buy", "payer", "pay ", "commander", "place order", "passer la commande", "checkout", "valider la commande",
        "mettre à la corbeille", "move to trash", "corbeille", "trash", "vider", "empty", "ne pas enregistrer", "don't save",
        "désinstaller", "uninstall", "réinitialiser", "reset", "transférer", "virement", "transfer", "s'abonner", "subscribe", "confirmer l'achat",
        // Windows
        "recycle bin", "supprimer définitivement", "delete permanently",
    };

    /// Raccourcis sensibles partout : supprimer définitivement (Maj+Suppr), envoyer (Ctrl+Entrée dans Outlook / Gmail,
    /// Alt+S dans Outlook), effacer les données de navigation (Ctrl+Maj+Suppr).
    public static readonly HashSet<string> SensitiveKeys = new() { "shift+delete", "ctrl+enter", "alt+s", "ctrl+shift+delete" };
    /// Sensibles seulement dans l'Explorateur (fichier à la corbeille) : Suppr et Ctrl+D.
    public static readonly HashSet<string> ExplorerSensitiveKeys = new() { "delete", "ctrl+d" };

    public static bool IsSensitiveKey(string combo, bool inExplorer)
    {
        var c = NormCombo(combo);
        return SensitiveKeys.Contains(c) || (inExplorer && ExplorerSensitiveKeys.Contains(c));
    }

    /// Libellé d'un bouton / lien / menu qui envoie, supprime, publie, achète… (comparaison sur le début, comme sur Mac).
    public static bool IsSensitiveLabel(string label)
    {
        var l = label.ToLowerInvariant().Replace('’', '\'').Replace("&", "").Trim();
        if (l.Length == 0) return false;
        return SensitiveWords.Any(w => l.StartsWith(w) || l == w.Trim());
    }

    // MARK: A10 — même site

    /// Hôte d'une adresse, sans « www. » (« youtube.com/watch?v=… » → « youtube.com »).
    public static string? Host(string s)
    {
        var t = s.Trim();
        if (t.Length == 0) return null;
        if (!t.Contains("://")) t = "https://" + t;
        if (!Uri.TryCreate(t, UriKind.Absolute, out var u) || string.IsNullOrEmpty(u.Host)) return null;
        var h = u.Host.ToLowerInvariant();
        return h.StartsWith("www.") ? h[4..] : h;
    }

    // MARK: C2 — press : comparaison des libellés

    /// « &Enregistrer\tCtrl+S… » → « enregistrer » (accents, accélérateurs et raccourcis retirés).
    public static string LabelNorm(string s)
    {
        var t = s;
        int tab = t.IndexOf('\t');
        if (tab >= 0) t = t[..tab];
        t = t.Replace("&", "").Replace("…", "").Replace("...", "");
        return AppNames.Norm(t);
    }

    /// 2 = exact, 1 = préfixe (« Envoyer, … », « Envoyer maintenant », ou ≥ 4 lettres), 0 = non. `want` déjà normalisé.
    public static int MatchScore(string candidate, string want)
    {
        var t = LabelNorm(candidate);
        if (t.Length == 0 || want.Length == 0) return 0;
        if (t == want) return 2;
        if (t.StartsWith(want + ",") || t.StartsWith(want + " ") || (want.Length >= 4 && t.StartsWith(want))) return 1;
        return 0;
    }

    // MARK: C3 — éléments hors écran

    /// « [bouton] « Valider » en dessous de la vue → scroll down » ; null si l'élément n'a pas de position.
    /// `view` = cadre de la page web (sinon l'écran), `screen` = écran affiché.
    public static string? OffscreenLine(string role, string label, System.Drawing.Rectangle fr, System.Drawing.Rectangle view, System.Drawing.Rectangle screen)
    {
        if (fr.Width <= 0 && fr.Height <= 0 && fr.X == 0 && fr.Y == 0) return null;   // pas de position connue
        int midY = fr.Y + fr.Height / 2;
        string dir = midY <= view.Top + 2 || fr.Bottom <= screen.Top ? "au-dessus de la vue → scroll up"
                   : fr.Top >= view.Bottom - 2 || fr.Top >= screen.Bottom ? "en dessous de la vue → scroll down"
                   : fr.Right <= screen.Left || fr.Right <= view.Left ? "à gauche → scroll left" : "à droite → scroll right";
        return $"[{role}] « {label} » {dir}";
    }

    // MARK: B1 — son de l'onglet

    public static bool IsUnmuteLabel(string l)
    {
        l = l.ToLowerInvariant();
        return l.Contains("unmute") || l.Contains("réactiver") || l.Contains("rétablir") || l.Contains("remettre le son");
    }
    public static bool IsMuteLabel(string l)
    {
        l = l.ToLowerInvariant();
        return !IsUnmuteLabel(l) && (l.Contains("mute") || l.Contains("couper le son"));
    }

    /// État lu dans le nom de l'onglet (« … - Audio playing », « … - Son coupé ») : true = coupé, false = joue, null = inconnu.
    public static bool? AudioStateFromTabName(string name)
    {
        var l = name.ToLowerInvariant();
        if (l.Contains("audio muted") || l.Contains("son coupé") || l.Contains("- muted") || l.Contains("muet")) return true;
        if (l.Contains("audio playing") || l.Contains("playing audio") || l.Contains("lecture audio") || l.Contains("émet du son") || l.Contains("son en cours")) return false;
        return null;
    }

    // MARK: A9 — journal

    public static readonly HashSet<string> LoggedTools = new() { "tab_sound", "press", "open", "done" };
}
