using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Claudio;

/// Trouver une app par son nom (français ou anglais, approximatif). Windows traduit les noms d'apps
/// (« Calculatrice », « Bloc-notes »…) : chaque groupe rassemble les noms d'une même app.
public static class AppNames
{
    public static readonly string[][] Groups =
    {
        new[] { "calculatrice", "calculator", "calculette", "calc" },
        new[] { "paramètres", "settings", "réglages", "réglages système", "préférences système", "parametres", "system settings" },
        new[] { "bloc-notes", "notepad", "bloc notes", "éditeur de texte", "textedit" },
        new[] { "explorateur de fichiers", "file explorer", "explorateur", "explorer", "finder" },
        new[] { "google chrome", "chrome" },
        new[] { "microsoft edge", "edge" },
        new[] { "mozilla firefox", "firefox" },
        new[] { "outlook", "mail", "courrier" },
        new[] { "calendrier", "calendar", "agenda" },
        new[] { "horloge", "clock", "alarmes et horloge", "alarms & clock" },
        new[] { "météo", "weather", "meteo", "msn météo" },
        new[] { "photos", "aperçu", "apercu", "preview" },
        new[] { "lecteur multimédia", "media player", "lecteur", "quicktime player", "films et tv" },
        new[] { "musique", "music", "spotify" },
        new[] { "gestionnaire des tâches", "task manager", "moniteur d'activité", "activity monitor" },
        new[] { "outil capture d'écran", "snipping tool", "capture d'écran", "screenshot" },
        new[] { "microsoft store", "store", "boutique", "app store" },
        new[] { "terminal", "windows terminal", "invite de commandes", "command prompt", "powershell" },
        new[] { "paint" },
        new[] { "magnétophone", "sound recorder", "enregistreur vocal", "dictaphone", "mémos vocaux", "voice memos" },
        new[] { "contacts", "contacts" },
        new[] { "cartes", "maps", "plans" },
        new[] { "pense-bête", "sticky notes", "notes", "rappels" },
        new[] { "microsoft to do", "to do", "reminders", "rappels" },
        new[] { "word", "microsoft word" },
        new[] { "excel", "microsoft excel" },
        new[] { "powerpoint", "microsoft powerpoint" },
        new[] { "panneau de configuration", "control panel" },
        new[] { "whatsapp" }, new[] { "discord" }, new[] { "slack" }, new[] { "microsoft teams", "teams" },
    };

    /// Commandes intégrées qui marchent sans raccourci du menu Démarrer.
    public static readonly Dictionary<string, string> Builtin = new()
    {
        ["calculatrice"] = "calc.exe", ["paramètres"] = "ms-settings:", ["bloc-notes"] = "notepad.exe",
        ["explorateur de fichiers"] = "explorer.exe", ["gestionnaire des tâches"] = "taskmgr.exe", ["paint"] = "mspaint.exe",
        ["panneau de configuration"] = "control.exe", ["terminal"] = "wt.exe", ["outil capture d'écran"] = "ms-screenclip:",
        ["microsoft store"] = "ms-windows-store:", ["horloge"] = "ms-clock:", ["photos"] = "ms-photos:",
    };

    public static string Norm(string s)
    {
        var d = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in d) if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        var r = sb.ToString().Normalize(NormalizationForm.FormC).Replace('’', '\'');
        foreach (var ext in new[] { ".exe", ".lnk", ".app", ".url" }) if (r.EndsWith(ext)) r = r[..^ext.Length];
        return r.Trim();
    }

    /// Noms à essayer, du plus proche au plus large : le nom demandé, puis ses équivalents.
    public static List<string> Candidates(string name)
    {
        var w = Norm(name);
        var r = new List<string> { w };
        foreach (var g in Groups)
            if (g.Any(x => Norm(x) == w)) foreach (var x in g) { var n = Norm(x); if (!r.Contains(n)) r.Add(n); }
        return r;
    }

    /// Commande intégrée du groupe de ce nom (calc.exe, ms-settings:…), sinon null.
    public static string? BuiltinFor(string name)
    {
        var w = Norm(name);
        foreach (var g in Groups)
            if (g.Any(x => Norm(x) == w))
                foreach (var x in g) if (Builtin.TryGetValue(x, out var cmd)) return cmd;
        return null;
    }

    /// Meilleure entrée de `apps` (nom affiché) pour `name` : exact, puis préfixe, puis contient (4+ lettres).
    public static T? Find<T>(string name, IReadOnlyList<(string Name, T Item)> apps) where T : class
    {
        var normed = apps.Select(a => (n: Norm(a.Name), a.Item)).ToList();
        var cands = Candidates(name);
        foreach (var want in cands) { var e = normed.FirstOrDefault(a => a.n == want); if (e.Item != null) return e.Item; }
        foreach (var want in cands) { var e = normed.FirstOrDefault(a => a.n.StartsWith(want)); if (e.Item != null) return e.Item; }
        foreach (var want in cands.Where(w => w.Length >= 4)) { var e = normed.FirstOrDefault(a => a.n.Contains(want)); if (e.Item != null) return e.Item; }
        return null;
    }

    public static string Suggestions(string name, IEnumerable<string> names)
    {
        var w = Norm(name);
        w = w.Length > 3 ? w[..3] : w;
        var m = names.Where(n => Norm(n).Contains(w)).Distinct().Take(8).ToList();
        return m.Count == 0 ? "" : " Apps proches : " + string.Join(", ", m);
    }
}
