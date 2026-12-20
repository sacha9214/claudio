using System;
using System.Linq;
using Claudio;

/// Interface en anglais, réponses dans la langue de la demande : détection de langue et gardes en anglais.
static class LangTests
{
    public static void Run(Action<bool, string> check)
    {
        // détection de la langue de la demande (anglais par défaut)
        foreach (var (t, want) in new[]
        {
            ("open Calculator and compute 12 times 7", "English"),
            ("what's the weather in Paris?", "English"),
            ("mute this tab", "English"),
            ("ouvre la calculatrice et calcule 12 fois 7", "French"),
            ("Ouvre Gmail", "French"),
            ("coupe le son de l'onglet", "French"),
            ("quel temps fait-il à Paris ?", "French"),
            ("abre la calculadora y calcula 12 por 7", "Spanish"),
            ("öffne den Rechner und berechne 12 mal 7", "German"),
            ("apri la calcolatrice e calcola 12 per 7", "Italian"),
            ("abra a calculadora e calcule 12 vezes 7", "Portuguese"),
            ("open de rekenmachine en bereken 12 keer 7", "Dutch"),
            ("Gmail", "English"),
            ("", "English"),
            ("12*7", "English"),
        })
            check(Lang.ReplyLanguage(t) == want, $"langue : « {t} » → {want} (obtenu {Lang.ReplyLanguage(t)})");
        // réponses courtes (message de done) : sert à choisir la voix de lecture et à vérifier l'api-check
        foreach (var (t, want) in new[]
        {
            ("Calculatrice ouverte : 12 × 7 = 84.", "French"), ("Son de l'onglet coupé.", "French"), ("Onglet déjà silencieux.", "French"),
            ("The result of 12 × 7 is 84, shown in Calculator.", "English"), ("Calculator opened: 12 × 7 = 84.", "English"), ("Tab muted.", "English"),
            ("Calculadora abierta: 12 × 7 = 84.", "Spanish"), ("Rechner geöffnet: 12 × 7 = 84.", "German"),
        })
            check(Lang.ReplyLanguage(t) == want, $"langue d'une réponse : « {t} » → {want} (obtenu {Lang.ReplyLanguage(t)})");
        check(Lang.VoiceFor("C'est fait, la calculatrice affiche 84.") == "fr-FR" && Lang.VoiceFor("Done, the calculator shows 84.") == "en-US", "voix de lecture : langue de la réponse");

        // langue de la voix : choix enregistré, sinon langue de Windows prise en charge, sinon en-US
        check(Lang.DefaultVoiceLanguage("de-DE", "fr-FR", null) == "de-DE", "voix : le choix du menu gagne");
        check(Lang.DefaultVoiceLanguage(null, "fr-FR", new[] { "fr-FR", "en-US" }) == "fr-FR", "voix : langue de Windows si prise en charge");
        check(Lang.DefaultVoiceLanguage(null, "fr-FR", new[] { "en-US" }) == "en-US", "voix : langue de Windows absente → en-US");
        check(Lang.DefaultVoiceLanguage(null, "fr-CA", new[] { "fr-FR", "en-US" }) == "fr-FR", "voix : fr-CA → fr-FR installé");
        check(Lang.DefaultVoiceLanguage(null, "ja-JP", new[] { "en-US" }) == "en-US", "voix : langue hors liste → en-US");
        check(Lang.VoiceLanguages.Length == 8, "voix : 8 langues dans le menu");

        // consignes
        check(Prompts.System.Contains("dans la langue de la demande de l'utilisateur (anglais si elle n'est pas claire)") && Prompts.System.Contains("(anglais par défaut)")
              && !Prompts.System.Contains("phrase courte en français"), "consigne normale : réponses dans la langue de la demande");
        check(Eclair.FullPrompt.Contains("Langue : les messages de `done` et `ask`") && Eclair.FullPrompt.Contains("le résultat seulement, dans la langue de la demande")
              && Eclair.FullPrompt.Contains("« show me where », « where is »"), "consigne Éclair : langue + « show me where »");
        check(ModeExt.All.All(m => !m.Title().Contains("Skydive")) && Mode.eclair.Title().Contains("when stuck"), "modes : titres en anglais, sans Skydive");

        // gardes en anglais
        check(Guards.ShowOnly("show me where the settings button is") && Guards.ShowOnly("where is the download link?") && Guards.ShowOnly("point to the search box")
              && Guards.ShowOnly("find the login button without clicking") && Guards.ShowOnly("don't click, just show me"), "showOnly : anglais");
        check(!Guards.ShowOnly("show me where settings are and click Wi-Fi") && !Guards.ShowOnly("where is the file? then open it") && !Guards.ShowOnly("show me my emails"),
              "showOnly : « and click », « then open », « show me » seul → non");
        check(Guards.WantsInfo("repeat until the end") && Guards.WantsInfo("like every video") && Guards.WantsInfo("turn on dark mode") && Guards.WantsInfo("unmute YouTube")
              && Guards.WantsInfo("find the price of a Pixel 9") && Guards.WantsInfo("check my unread emails") && Guards.WantsInfo("tell me the time in Tokyo"), "wantsInfo : anglais");
        check(!Guards.WantsInfo("open Calculator") && !Guards.WantsInfo("go to Gmail") && !Guards.WantsInfo("close this tab"), "wantsInfo : action simple en anglais → non");
        foreach (var ph in new[] { "I couldn't find it", "Unable to open the app", "I can't see the button", "Search failed", "No results found", "I didn't find any match",
                                   "I don't see a Send button", "That isn't the right account", "wrong one" })
            check(Intent.IsFailure(ph), $"isFailure : « {ph} »");
        check(!Intent.IsFailure("Done, the calculator shows 84."), "isFailure : succès en anglais → non");
        check(Intent.IsCorrection("no, use Firefox instead") && Intent.IsCorrection("actually open Edge") && Intent.IsCorrection("I meant the other one")
              && !Intent.IsCorrection("open Notepad"), "isCorrection : anglais");
        check(Intent.IsSpokenCorrection("Wait,") && Intent.IsSpokenCorrection("no, not that") && Intent.IsSpokenCorrection("Actually") && !Intent.IsSpokenCorrection("Notepad"),
              "correction vocale : anglais");
        check(Intent.IsBye("Goodbye!") && Intent.IsBye("that's all") && Intent.IsBye("see you") && !Intent.IsBye("goodbye message to Sam"), "au revoir : anglais");
        check(Intent.IsStop("Cancel") && Intent.IsStop("stop everything") && Intent.IsStop("cancel that") && !Intent.IsStop("cancel my order"), "stop : anglais");
        check(Guards.LiteralWait("wait for 5 seconds then refresh") && Guards.LiteralWait("wait 2 second") && !Guards.LiteralWait("open YouTube"), "wait exact : anglais");
        check(Intent.Pause("open the", 0.65) > Intent.Pause("open the calculator now please", 0.65) && Intent.Pause("search for", 0.65) > 1.0, "pause vocale : mots ouverts anglais");
    }
}
