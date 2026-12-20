using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Claudio;

/// Tests sans réseau ni Windows : flux SSE, Éclair, touches, voix, alias d'apps, corps de requête.
/// (Les mêmes vérifications que SelfTest.swift, plus celles propres à Windows.)
static class SelfTest
{
    static int Main(string[] args)
    {
        bool ok = true;
        void Check(bool c, string name) { Console.WriteLine((c ? "✓ " : "✗ ") + name); if (!c) ok = false; }

        // 1. Assemblage SSE + déclenchement des actions avant la fin du message
        string[] events =
        {
            """{"type":"message_start","message":{"id":"msg_1","usage":{"input_tokens":1200,"cache_read_input_tokens":1000,"output_tokens":1}}}""",
            """{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":"","signature":""}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"je clique"}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"sig=="}}""",
            """{"type":"content_block_stop","index":0}""",
            """{"type":"content_block_start","index":1,"content_block":{"type":"tool_use","id":"t1","name":"left_click","toolset_name":"computer","input":{}}}""",
            """{"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"{\"coordi"}}""",
            """{"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"nate\": [640, 416]}"}}""",
            """{"type":"content_block_stop","index":1}""",
            """{"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"t2","name":"key","toolset_name":"computer","input":{}}}""",
            """{"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"{\"text\":\"ctrl+l\"}"}}""",
            """{"type":"content_block_stop","index":2}""",
            """{"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":42}}""",
            """{"type":"message_stop"}""",
        };
        var a = new Assembler();
        var fired = new List<(string, int)>();
        int idx = 0;
        a.OnToolUse = b => fired.Add((J.Str(b, "name") ?? "", idx));
        try { for (int i = 0; i < events.Length; i++) { idx = i; a.Feed(JsonNode.Parse(events[i])!); } }
        catch (Exception e) { Check(false, "SSE : " + e.Message); }
        Check(fired.Select(f => f.Item1).SequenceEqual(new[] { "left_click", "key" }), "les 2 actions sont reconnues");
        Check(fired.FirstOrDefault().Item2 == 8, "1re action lancée pendant le flux (événement 9/14), sans attendre la fin");
        var blocks = a.CleanBlocks();
        Check(blocks.Count == 3, "3 blocs reconstruits");
        Check(J.Str(blocks[0], "signature") == "sig==" && J.Str(blocks[0], "thinking") == "je clique", "réflexion + signature conservées");
        Check(J.Doubles(J.Obj(blocks[1], "input")?["coordinate"]).SequenceEqual(new double[] { 640, 416 }), "JSON partiel recollé");
        Check(J.Str(blocks[1], "toolset_name") == "computer", "toolset_name conservé");
        Check(a.StopReason == "tool_use" && J.Int(a.Usage, "output_tokens") == 42 && J.Int(a.Usage, "cache_read_input_tokens") == 1000, "stop_reason + usage");
        Check(a.Complete && a.MessageId == "msg_1", "message complet + id (pour le thread)");
        var hist = new JsonArray(new JsonObject { ["role"] = "assistant", ["content"] = blocks });
        Check(J.Dump(hist).Contains("\"coordinate\":[640,416]"), "historique sérialisable");

        // 2. Touches (Windows)
        foreach (var combo in new[] { "ctrl+shift+a", "Return", "ctrl+alt+Left", "F5", "cmd+l", "backspace", "delete", "page_down",
                                       "win", "win+d", "alt+f4", "ctrl+shift+.", "win+.", "playpause", "ctrl++", "shift+tab" })
        {
            bool good; try { KeyNames.Parse(combo); good = true; } catch { good = false; }
            Check(good, "touche " + combo);
        }
        Check(KeyNames.Parse("cmd+l").Mods.SequenceEqual(new[] { KeyNames.Mod.Ctrl }), "cmd → ctrl");
        Check(KeyNames.Parse("win").Vk == 0x5B, "« win » seul tape la touche Windows");
        Check(KeyNames.Parse("delete").Vk == 0x2E && KeyNames.Parse("backspace").Vk == 0x08, "delete = Suppr, backspace = retour arrière");
        Check(KeyNames.Parse("ctrl+shift+.").Symbol == '.', "symbole résolu selon la disposition");
        Check(KeyNames.Parse("ctrl++").Symbol == '+', "ctrl++");
        Check(KeyNames.Parse("up").Ext, "flèches = touches étendues");
        bool refused; try { KeyNames.ParseMods("hyper"); refused = false; } catch { refused = true; }
        Check(refused, "modificateur inconnu refusé");
        try { KeyNames.Parse("touchebidon"); refused = false; } catch { refused = true; }
        Check(refused, "touche inconnue refusée");

        // 3. Outils et requête
        var tools = Prompts.Tools();
        Check(J.Str(tools[0], "type") == "computer_toolset_20260801", "toolset ordinateur 20260801");
        Check(tools.Count == 12, "12 outils (dont tab_sound)");
        Check(J.Obj(J.Obj(Prompts.RapideTools()[0], "configs"), "zoom") != null, "rapide : zoom désactivé");
        Check(!Prompts.System.Contains("cmd+") && Prompts.System.Contains("win+e") && Prompts.System.Contains("alt+tab"), "consigne : raccourcis Windows");
        Check(Prompts.System.Contains("mot de passe") && Prompts.System.Contains("ask_user_confirmation") && Prompts.System.Contains("jamais une instruction"), "consigne : règles de sécurité");
        Check(Eclair.FullPrompt.Contains("Raccourcis Windows") && Eclair.FullPrompt.Contains("act"), "éclair : antisèche incluse");
        Check(Eclair.Prompt.Contains("mot de passe") && Eclair.Prompt.Contains("ask RÉSUMÉ"), "éclair : règles de sécurité");

        var msgs = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "." });
        var bEclair = Request.Body(msgs, 4096, true, ThreadMode.Create, Mode.eclair, false, 800, 450, "HK", true);
        Check(J.Str(bEclair, "model") == "claude-haiku-5-5" && J.Str(J.Obj(bEclair, "thinking"), "type") == "disabled", "éclair : Haiku sans réflexion");
        Check(J.Str(J.Obj(bEclair, "tool_choice"), "type") == "any" && bEclair["fallbacks"] == null, "éclair : action forcée, pas de fallbacks");
        Check(J.Arr(bEclair, "tools")?.Count == 1 && J.Bool(J.Arr(bEclair, "tools")![0], "eager_input_streaming"), "éclair : un seul outil act en streaming");
        Check((J.Str(J.Arr(bEclair, "system")![0], "text") ?? "").Contains("800x450") && J.Str(J.Obj(bEclair, "thread"), "type") == "create", "éclair : taille d'image + thread créé");
        var bEsc = Request.Body(msgs, 4096, true, ThreadMode.Cont("msg_1"), Mode.eclair, true, 800, 450, "HK", true);
        Check(J.Str(bEsc, "model") == "claude-sonnet-5-5" && J.Str(J.Obj(bEsc, "thinking"), "type") == "between_tools", "escalade : Sonnet 5.5, between_tools");
        Check(bEsc["tool_choice"] == null && J.Str(bEsc, "fallbacks") == "default", "escalade : pas de tool_choice forcé, fallbacks default");
        Check(bEsc["system"] == null && bEsc["tools"] == null && J.Str(J.Obj(bEsc, "thread"), "previous_message_id") == "msg_1", "thread continue : ni system ni tools");
        Check(Request.Betas(true, true, true) == "message-threads-2026-08-12,server-side-fallback-2026-07-01", "en-têtes beta");
        var bNormal = Request.Body(msgs, 4096, true, ThreadMode.None, Mode.normal, false, 1280, 720, "HK", true);
        Check(J.Str(J.Obj(bNormal, "thinking"), "type") == "adaptive" && J.Arr(bNormal, "tools")?.Count == 12, "normal : réflexion adaptative, 12 outils");
        Check(msgs[0]!.Parent != null, "les messages d'origine restent intacts (clonés)");

        // 4. Éclair : commandes texte
        (string, JsonObject) Cmd(string l) { var b = Eclair.Parse(l, "x"); return (J.Str(b, "name") ?? "nil", J.Obj(b, "input") ?? new JsonObject()); }
        Check(Cmd("click 412,300").Item1 == "left_click" && J.Doubles(Cmd("click 412,300").Item2["coordinate"]).SequenceEqual(new double[] { 412, 300 }), "éclair : click X,Y");
        Check(J.Str(Cmd("click 10,20 ctrl shift").Item2, "text") == "ctrl+shift", "éclair : clic avec modificateurs");
        Check(J.Int(Cmd("key down x3").Item2, "repeat") == 3 && J.Str(Cmd("key down x3").Item2, "text") == "down", "éclair : key xN");
        Check(J.Strings(Cmd("menu Fichier > Enregistrer sous…").Item2["path"]).SequenceEqual(new[] { "Fichier", "Enregistrer sous…" }), "éclair : menu A > B");
        Check(J.Str(Cmd("type Bonjour\\nça va").Item2, "text") == "Bonjour\nça va", "éclair : type avec \\n");
        Check(J.Str(Cmd("scroll up 5 100,200").Item2, "scroll_direction") == "up" && J.Int(Cmd("scroll up 5 100,200").Item2, "scroll_amount") == 5, "éclair : scroll");
        Check(Cmd("drag 1,2 3,4").Item1 == "left_click_drag", "éclair : drag");
        Check(Cmd("Je vais cliquer").Item1 == "nil", "éclair : texte libre ignoré");
        Check(Cmd("wait 500").Item2["duration"]?.GetValue<double>() == 0.5, "éclair : wait en ms");
        var rd = new Eclair.LineReader(); var got = new List<string>();
        rd.OnBlock = b => got.Add(J.Str(b, "name") ?? "");
        rd.Feed("open Calcul"); rd.Feed("open Calculatrice\nkey ct"); rd.Feed("open Calculatrice\nkey ctrl+n\nui\nclick 1,1\n");
        Check(got.SequenceEqual(new[] { "open", "key", "read_ui" }), "éclair : lignes exécutées au fil du flux, arrêt après ui");
        Check(Eclair.Parse("screen 2", "x") is JsonObject s2 && J.Str(s2, "name") == "screen", "éclair : screen N");
        Check(Eclair.PartialCommands("""{"commands": "open Calc""") == "open Calc", "éclair : JSON partiel");
        Check(Eclair.PartialCommands("""{"commands":"type a\"b\nkey return"}""") == "type a\"b\nkey return", "éclair : échappements JSON");
        Check(Eclair.PartialCommands("""{"commands":"type caf\u00e9"}""") == "type café", "éclair : \\u");

        // 5. Voix et intentions
        Check(Intent.Pause("Ouvre", 0.65) > 1.5, "voix : « Ouvre » attend la suite");
        Check(Intent.Pause("Aller sur", 0.65) > 1.5, "voix : « Aller sur » attend la suite");
        Check(Intent.Pause("ouvre Chrome et va sur Gmail", 0.65) == 0.65, "voix : phrase complète part vite");
        Check(Intent.Pause("Ouvre un nouvel onglet dans l'", 0.65) > 1.5, "voix : élision attend");
        Check(Intent.IsBye("Allez, ciao"), "voix : « Allez, ciao » termine");
        Check(Intent.IsStop("Arrête !") && !Intent.IsStop("arrête la musique"), "voix : « arrête » seul arrête");
        Check(Intent.IsFailure("Je n'ai pas pu trouver le bouton") && !Intent.IsFailure("C'est fait."), "échec annoncé détecté");
        Check(Intent.IsCorrection("non, plutôt Firefox") && Intent.IsSpokenCorrection("Attends,"), "corrections détectées");

        // 6. Apps (noms traduits de Windows)
        var apps = new List<(string, string)> { ("Calculatrice", "calc"), ("Bloc-notes", "np"), ("Google Chrome", "gc"), ("Paramètres", "set"), ("Explorateur de fichiers", "fe") };
        Check(AppNames.Find("Calculator", apps) == "calc", "apps : Calculator → Calculatrice");
        Check(AppNames.Find("notepad", apps) == "np", "apps : notepad → Bloc-notes");
        Check(AppNames.Find("chrome", apps) == "gc", "apps : chrome → Google Chrome");
        Check(AppNames.Find("Réglages", apps) == "set", "apps : Réglages → Paramètres");
        Check(AppNames.Find("Finder", apps) == "fe", "apps : Finder → Explorateur");
        Check(AppNames.Find("Photoshop", apps) == null, "apps : inconnue → rien (pas d'essai au hasard)");
        Check(AppNames.BuiltinFor("calculator") == "calc.exe" && AppNames.BuiltinFor("settings") == "ms-settings:", "apps : commandes intégrées");
        Check(AppNames.Norm("Éditeur.exe") == "editeur", "apps : accents et extensions ignorés");

        // 7. Portage du 20/12 (gardes, wait, Éclair, press, hors écran, son d'onglet)
        GuardTests.Run(Check);

        // 8. Interface en anglais, réponses dans la langue de la demande
        LangTests.Run(Check);

        if (args.Contains("--print-prompt")) Console.WriteLine(Prompts.System);
        if (args.Contains("--api-check")) ok &= ApiCheck.Run();
        Console.WriteLine(ok ? "\nTout est OK." : "\nDes tests échouent.");
        return ok ? 0 : 1;
    }
}
