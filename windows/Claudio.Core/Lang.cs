using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Claudio;

/// Détection légère de la langue d'une demande (l'équivalent de NLLanguageRecognizer sur Mac) :
/// mots-outils et verbes d'ordre fréquents en anglais, français, espagnol, allemand, italien, portugais
/// et néerlandais. Anglais si la demande est trop courte ou ambiguë.
public static class Lang
{
    static HashSet<string> W(string s) => new(s.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    static readonly (string code, string name, string voice, HashSet<string> words)[] Langs =
    {
        ("en", "English", "en-US", W("the a an and or to of in on for with my your this that these is are was what which who how where when why please " +
            "open go close find show search look click play me it can you then compute calculate times turn mute unmute tell check send write type new tab " +
            "into from at by up down next all every until do does don i want need " +
            "opened closed done shown found sent muted unmuted result results here now there no yes")),
        ("fr", "French", "fr-FR", W("le la les un une des du de et ou à au aux en pour avec mon ma mes ton ta tes ce cet cette ces est sont quel quelle quels " +
            "qui comment où quand pourquoi ouvre ouvrir va vas ferme trouve montre cherche clique mets coupe joue moi stp plaît fois calcule dis puis " +
            "sur dans nouvel onglet écris envoie je tu il nous vous l d qu c j n s y lance tape affiche lis passe remets jusqu chaque tous toutes " +
            "ouvert ouverte ouverts fermé fermée fait faite terminé lancé lancée affiché affichée coupé coupée remis trouvé trouvée envoyé voici voilà résultat calculatrice déjà aucun rien")),
        ("es", "Spanish", "es-ES", W("el la los las un una unos unas y o de del al en para con mi mis tu tus este esta estos es son qué cuál quién cómo dónde cuándo " +
            "por porque abre ve cierra busca muestra haz pon reproduce calcula veces dime nueva pestaña envía escribe yo me lo hasta cada todos " +
            "abierta abierto hecho listo resultado calculadora silenciada ya")),
        ("de", "German", "de-DE", W("der die das den dem des ein eine einen und oder zu von im mit für mein meine dein deine dies diese ist sind was welche wer wie wo wann " +
            "warum öffne geh schließe finde zeige suche klicke spiele bitte mal berechne sag neuen neue schreibe sende auf ich mir es nicht bis jedes alle " +
            "geöffnet fertig ergebnis rechner stumm erledigt")),
        ("it", "Italian", "it-IT", W("il lo la gli le un una uno e o di del della dei in per con mio mia tuo tua questo questa è sono cosa quale chi come dove quando " +
            "perché apri vai chiudi trova mostra cerca clicca metti riproduci calcola volte dimmi nuova scheda scrivi invia io mi fino ogni tutti " +
            "aperta aperto fatto risultato calcolatrice già")),
        ("pt", "Portuguese", "pt-BR", W("o a os as um uma e ou de do da dos das em no na para com meu minha teu tua este esta isso é são que qual quem como onde quando " +
            "por porque abra abre vá feche encontre mostre procure clique toque calcule vezes diga nova aba escreva envie eu me até cada todos " +
            "aberta aberto feito pronto resultado calculadora já")),
        ("nl", "Dutch", "nl-NL", W("de het een en of van in op voor met mijn jouw dit dat deze is zijn wat welke wie hoe waar wanneer waarom open ga sluit zoek toon " +
            "klik speel bereken keer zeg nieuw nieuwe tabblad schrijf stuur ik me tot elke alle niet " +
            "geopend klaar resultaat rekenmachine gedempt al")),
    };

    /// Lettres qui ne trompent pas.
    static readonly (string code, string chars)[] Marks =
        { ("fr", "çèêùûœî"), ("es", "ñ¿¡"), ("de", "äöüß"), ("pt", "ãõ"), ("it", "ìò") };

    /// Mots en minuscules ; tout ce qui n'est pas une lettre (apostrophe comprise) sépare : « l'onglet » → l, onglet.
    static IEnumerable<string> Words(string t)
    {
        var sb = new StringBuilder();
        foreach (var c in t.ToLowerInvariant())
        {
            if (char.IsLetter(c)) { sb.Append(c); continue; }
            if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    /// Code de la langue (en, fr, es, de, it, pt, nl) ; « en » si rien de clair.
    public static string Detect(string text)
    {
        var words = Words(text).ToList();
        var scores = Langs.ToDictionary(l => l.code, _ => 0.0);
        foreach (var w in words)
            foreach (var l in Langs)
                if (l.words.Contains(w)) scores[l.code] += 1;
        var low = text.ToLowerInvariant();
        foreach (var (code, chars) in Marks)
            if (low.IndexOfAny(chars.ToCharArray()) >= 0) scores[code] += 1.5;
        var ranked = scores.OrderByDescending(kv => kv.Value).ToList();
        var best = ranked[0];
        if (best.Value < 1) return "en";
        // égalité avec l'anglais ou entre deux autres langues : pas clair → anglais
        if (ranked[1].Value >= best.Value) return "en";
        return best.Key;
    }

    /// Nom anglais de la langue de la demande (« English », « French »…), comme la ligne envoyée au modèle sur Mac.
    public static string ReplyLanguage(string text) => Name(Detect(text));

    /// Ligne ajoutée à l'intro de chaque demande, juste après « Demande : … » (comme sur Mac).
    public static string ReplyLine(string task) =>
        $"\nLangue de la réponse (done, ask) : {ReplyLanguage(task)} — écris le message de done dans cette langue, même pour les noms d'apps.";

    public static string Name(string code) => Langs.FirstOrDefault(l => l.code == code).name ?? "English";

    /// Langue de la voix de lecture (BCP 47) pour un texte : « fr-FR », « en-US »…
    public static string VoiceFor(string text)
    {
        var c = Detect(text);
        return Langs.FirstOrDefault(l => l.code == c).voice ?? "en-US";
    }

    /// Langues proposées dans le menu ✦ › Voice Language.
    public static readonly (string title, string tag)[] VoiceLanguages =
    {
        ("English (US)", "en-US"), ("English (UK)", "en-GB"), ("Français", "fr-FR"), ("Español", "es-ES"),
        ("Deutsch", "de-DE"), ("Italiano", "it-IT"), ("Português", "pt-BR"), ("Nederlands", "nl-NL"),
    };

    /// Langue de la reconnaissance : le choix du menu, sinon la langue de Windows si elle est prise en charge, sinon en-US.
    /// `supported` = langues de reconnaissance installées (null = inconnu).
    public static string DefaultVoiceLanguage(string? saved, string uiCulture, ICollection<string>? supported)
    {
        if (!string.IsNullOrEmpty(saved)) return saved;
        bool ok(string tag) => supported == null || supported.Any(s => s.Equals(tag, StringComparison.OrdinalIgnoreCase));
        if (VoiceLanguages.Any(v => v.tag.Equals(uiCulture, StringComparison.OrdinalIgnoreCase)) && ok(uiCulture)) return uiCulture;
        // fr-BE, es-MX… : la variante de la liste qui partage la langue, si elle est installée
        var two = uiCulture.Split('-')[0];
        var near = VoiceLanguages.Select(v => v.tag).FirstOrDefault(t => t.StartsWith(two + "-", StringComparison.OrdinalIgnoreCase) && ok(t))
                   ?? supported?.FirstOrDefault(s => s.StartsWith(two + "-", StringComparison.OrdinalIgnoreCase));
        return near ?? "en-US";
    }
}
