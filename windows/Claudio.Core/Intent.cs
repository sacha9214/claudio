using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Claudio;

/// Ce que veut dire une phrase de l'utilisateur ou du modèle (mêmes listes que la version Mac).
public static class Intent
{
    /// Haiku annonce un échec : on passe sur Sonnet 5.5.
    public static bool IsFailure(string m)
    {
        var l = m.ToLowerInvariant();
        return new[] { "n'ai pas pu", "pas réussi", "impossible", "je ne peux pas", "bloqu", "échou", "je n'arrive pas",
            "n'a pas abouti", "sans succès", "pas trouvé", "introuvable", "n'ai trouvé aucun", "je n'ai trouvé", "aucun résultat",
            "n'est pas celui", "pas le bon", "je ne vois aucun", "je ne vois pas", "il faudrait peut-être" }.Any(l.Replace('’', '\'').Contains);
    }

    /// L'utilisateur corrige pendant le travail (agent : escalade vers Sonnet).
    public static bool IsCorrection(string t)
    {
        var l = t.ToLowerInvariant();
        return new[] { "non", "pas ça", "plutôt", "en fait", "attends", "c'est pas", "mais non", "je t'ai dit", "je veux dire", "pas comme ça", "tu t'es trompé" }
            .Any(x => l.StartsWith(x) || l.Contains(" " + x + " "));
    }

    /// Début de correction pendant qu'il parle : Claudio se met en attente le temps de la phrase.
    public static bool IsSpokenCorrection(string t)
    {
        var l = t.ToLowerInvariant().Trim().Trim(PunctAndSpace);
        return new[] { "non", "attends", "attend", "stop", "arrête", "pas ça", "plutôt", "en fait", "annule" }.Any(l.StartsWith);
    }

    static readonly char[] PunctAndSpace = " \t\r\n,.!?;:…'\"«»-".ToCharArray();

    public static string Norm(string t)
    {
        var l = t.ToLowerInvariant().Replace('’', '\'');
        var sb = new StringBuilder();
        foreach (var c in l) if (",.!?;:…".IndexOf(c) < 0) sb.Append(c);
        return string.Join(" ", sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    public static bool IsBye(string t) => new[] { "ciao", "allez ciao", "au revoir", "à plus", "a plus", "bye", "salut", "c'est tout",
        "merci c'est tout", "merci c'est bon", "c'est bon merci", "bonne nuit", "tchao" }.Contains(Norm(t));

    public static bool IsStop(string t) => new[] { "stop", "arrête", "arrête-toi", "arrête tout", "stoppe", "annule", "annule tout" }.Contains(Norm(t));

    /// Comme la détection « sémantique » de fin de phrase : une phrase qui finit sur un verbe sans complément,
    /// un article ou une préposition (« Ouvre », « va sur », « un… ») n'est pas finie → on attend plus longtemps.
    public static readonly HashSet<string> OpenEnds = new()
    {
        "ouvre", "ouvrir", "va", "vas", "aller", "allez", "sur", "dans", "de", "du", "des", "le", "la", "les",
        "l", "un", "une", "et", "puis", "ou", "à", "au", "aux", "en", "pour", "avec", "sans", "par", "clique", "cliquer", "tape", "taper",
        "écris", "écrire", "cherche", "chercher", "mets", "mettre", "lance", "lancer", "fais", "faire", "appuie", "sélectionne", "ferme",
        "fermer", "envoie", "envoyer", "mon", "ma", "mes", "ton", "ta", "tes", "son", "sa", "ses", "ce", "cette", "ces", "qui", "que",
        "quoi", "je", "tu", "il", "elle", "on", "veux", "voudrais", "peux", "dis", "montre", "regarde", "joue", "mais", "alors", "euh",
        "genre", "après", "ensuite", "d", "j", "qu", "the", "a", "to", "open", "go", "type", "click",
    };

    public static double Pause(string t, double @base)
    {
        var words = new List<string>();
        var cur = new StringBuilder();
        foreach (var c in t.ToLowerInvariant())
        {
            if (char.IsLetter(c) || c == '\'' || c == '’') cur.Append(c);
            else if (cur.Length > 0) { words.Add(cur.ToString()); cur.Clear(); }
        }
        if (cur.Length > 0) words.Add(cur.ToString());
        if (words.Count == 0) return @base;
        var last = words[^1];
        var tail = last.Split('\'', '’', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? last;
        if (OpenEnds.Contains(last) || OpenEnds.Contains(tail)) return 1.6;
        if (words.Count <= 2) return 1.1;
        return @base;
    }
}
