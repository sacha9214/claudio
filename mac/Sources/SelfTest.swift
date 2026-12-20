import CoreGraphics
import Foundation

/// Tests sans réseau ni autorisation : flux SSE, touches, conversions.
enum SelfTest {
    static func run() -> Bool {
        var ok = true
        func check(_ c: Bool, _ name: String) { print(c ? "✓" : "✗", name); if !c { ok = false } }

        // 1. Assemblage SSE + déclenchement des actions avant la fin du message
        let events: [String] = [
            #"{"type":"message_start","message":{"usage":{"input_tokens":1200,"cache_read_input_tokens":1000,"output_tokens":1}}}"#,
            #"{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":"","signature":""}}"#,
            #"{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"je clique"}}"#,
            #"{"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"sig=="}}"#,
            #"{"type":"content_block_stop","index":0}"#,
            #"{"type":"content_block_start","index":1,"content_block":{"type":"tool_use","id":"t1","name":"left_click","toolset_name":"computer","input":{}}}"#,
            #"{"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"{\"coordi"}}"#,
            #"{"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"nate\": [640, 416]}"}}"#,
            #"{"type":"content_block_stop","index":1}"#,
            #"{"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"t2","name":"key","toolset_name":"computer","input":{}}}"#,
            #"{"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"{\"text\":\"cmd+l\"}"}}"#,
            #"{"type":"content_block_stop","index":2}"#,
            #"{"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":42}}"#,
            #"{"type":"message_stop"}"#,
        ]
        let a = Assembler()
        var fired: [(String, Int)] = []
        var idx = 0
        a.onToolUse = { b in fired.append((b["name"] as? String ?? "", idx)) }
        do {
            for (i, e) in events.enumerated() {
                idx = i
                try a.feed(try JSONSerialization.jsonObject(with: Data(e.utf8)) as! JSON)
            }
        } catch { check(false, "SSE : \(error)") }
        check(fired.map(\.0) == ["left_click", "key"], "les 2 actions sont reconnues")
        check(fired.first?.1 == 8, "1re action lancée pendant le flux (événement 9/14), sans attendre la fin")
        let blocks = a.cleanBlocks
        check(blocks.count == 3, "3 blocs reconstruits")
        check(blocks[0]["signature"] as? String == "sig==" && blocks[0]["thinking"] as? String == "je clique", "réflexion + signature conservées")
        check((blocks[1]["input"] as? JSON)?["coordinate"] as? [Int] == [640, 416], "JSON partiel recollé")
        check(blocks[1]["toolset_name"] as? String == "computer", "toolset_name conservé")
        check(a.stopReason == "tool_use" && a.usage["output_tokens"] as? Int == 42, "stop_reason + usage")
        check(JSONSerialization.isValidJSONObject(["content": blocks]), "historique sérialisable")

        // 2. Touches
        for combo in ["cmd+shift+a", "Return", "ctrl+alt+Left", "F5", "cmd+l", "delete", "page_down"] {
            let parts = combo.split(separator: "+").map { $0.lowercased() }
            let key = parts.last!
            let mods = parts.dropLast().joined(separator: "+")
            check((Control.keyCodes[key] != nil || Control.modMap[key] != nil) && (try? Control.flags(mods)) != nil, "touche \(combo)")
        }
        check((try? Control.flags("hyper")) == nil, "modificateur inconnu refusé")

        // 3. Outils et requête
        check(JSONSerialization.isValidJSONObject(["tools": Agent.tools]), "définitions d'outils valides")
        check(Agent.tools.first?["type"] as? String == "computer_toolset_20260801", "toolset ordinateur 20260801")
        // --- mode Éclair : commandes texte
        func cmd(_ l: String) -> (String, JSON) { let b = Eclair.parse(l, id: "x"); return (b?["name"] as? String ?? "nil", b?["input"] as? JSON ?? [:]) }
        check(cmd("click 412,300").0 == "left_click" && (cmd("click 412,300").1["coordinate"] as? [Double]) == [412, 300], "éclair : click X,Y")
        check(cmd("click 10,20 cmd shift").1["text"] as? String == "cmd+shift", "éclair : clic avec modificateurs")
        check(cmd("key down x3").1["repeat"] as? Int == 3 && cmd("key down x3").1["text"] as? String == "down", "éclair : key xN")
        check((cmd("menu File > Export as PDF…").1["path"] as? [String]) == ["File", "Export as PDF…"], "éclair : menu A > B")
        check(cmd("type Bonjour\\nça va").1["text"] as? String == "Bonjour\nça va", "éclair : type avec \\n")
        check(cmd("scroll up 5 100,200").1["scroll_direction"] as? String == "up" && cmd("scroll up 5 100,200").1["scroll_amount"] as? Int == 5, "éclair : scroll")
        check(cmd("drag 1,2 3,4").0 == "left_click_drag", "éclair : drag")
        check(cmd("Je vais cliquer").0 == "nil", "éclair : texte libre ignoré")
        let rd = Eclair.LineReader(); var got: [String] = []
        rd.onBlock = { got.append($0["name"] as? String ?? "") }
        rd.feed("open Calcul"); rd.feed("open Calculator\nkey cm"); rd.feed("open Calculator\nkey cmd+n\nui\nclick 1,1\n")
        check(got == ["open", "key", "read_ui"], "éclair : lignes exécutées au fil du flux, arrêt après ui")
        check(Voice.pause(after: "Ouvre", base: 0.65) > 1.5, "voix : « Ouvre » attend la suite")
        check(Voice.pause(after: "Aller sur", base: 0.65) > 1.5, "voix : « Aller sur » attend la suite")
        check(Voice.pause(after: "ouvre Chrome et va sur Gmail", base: 0.65) == 0.65, "voix : phrase complète part vite")
        check(Voice.pause(after: "Ouvre un nouvel onglet dans l'", base: 0.65) > 1.5, "voix : élision attend")
        check(AppDelegate.isBye("Allez, ciao"), "voix : « Allez, ciao » termine")
        if CommandLine.arguments.contains("--keys") {
            do { try Control.press("ctrl+cmd+f19") } catch { check(false, "clavier : f19 inconnue (\(error))") }   // F19 : aucune action
            usleep(100_000)
            let st = CGEventSource.flagsState(.combinedSessionState)
            check(!st.contains(.maskControl) && !st.contains(.maskCommand), "clavier : ⌃⌘ relâchés après un raccourci")
            let m = CGEvent(mouseEventSource: Control.src, mouseType: .leftMouseDown, mouseCursorPosition: .zero, mouseButton: .left)!
            m.flags = []
            check(!m.flags.contains(.maskControl), "souris : clic gauche sans ⌃")
        }
        let hk = SystemHotKeys.summary
        check(hk.contains("Recherche Spotlight : cmd+space"), "raccourcis : Spotlight lu")
        check(hk.contains("Désactivés ici") && hk.contains("Source de saisie précédente (ctrl+space)"), "raccourcis : désactivés de ce Mac repérés")
        if CommandLine.arguments.contains("--hotkeys") { print(hk) }
        check(Eclair.parse("screen 2", id: "x")?["name"] as? String == "screen", "éclair : screen N")
        check(Eclair.partialCommands(#"{"commands": "open Calc"#) == "open Calc", "éclair : JSON partiel")
        check(Eclair.partialCommands(#"{"commands":"type a\"b\nkey return"}"#) == "type a\"b\nkey return", "éclair : échappements JSON")
        print(ok ? "\nTout est OK." : "\nDes tests échouent.")
        return ok
    }
}
