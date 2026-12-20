import AppKit
import ApplicationServices
import Carbon

// MARK: - Lecture de l'interface via l'Accessibilité (comme les « LMReadableElement » de Skydive)

enum AXTree {
    static let roles: [String: String] = [
        "AXButton": "bouton", "AXTextField": "champ", "AXTextArea": "zone de texte", "AXSearchField": "recherche",
        "AXCheckBox": "case", "AXRadioButton": "option", "AXPopUpButton": "menu", "AXMenuButton": "menu",
        "AXComboBox": "liste", "AXLink": "lien", "AXMenuItem": "élément de menu", "AXMenuBarItem": "menu barre",
        "AXSlider": "curseur", "AXTab": "onglet", "AXCell": "cellule", "AXRow": "ligne",
        "AXStaticText": "texte", "AXHeading": "titre", "AXImage": "image", "AXDisclosureTriangle": "triangle",
        "AXIncrementor": "compteur", "AXColorWell": "couleur", "AXSegmentedControl": "segments",
    ]

    private static func attr(_ e: AXUIElement, _ a: String) -> CFTypeRef? {
        var v: CFTypeRef?
        return AXUIElementCopyAttributeValue(e, a as CFString, &v) == .success ? v : nil
    }

    private static func str(_ e: AXUIElement, _ a: String) -> String? {
        guard let v = attr(e, a) else { return nil }
        if let s = v as? String { return s.isEmpty ? nil : s }
        if let n = v as? NSNumber { return n.stringValue }
        return nil
    }

    private static func frame(_ e: AXUIElement) -> CGRect? {
        guard let p = attr(e, kAXPositionAttribute), let s = attr(e, kAXSizeAttribute),
              CFGetTypeID(p) == AXValueGetTypeID(), CFGetTypeID(s) == AXValueGetTypeID() else { return nil }
        var pt = CGPoint.zero, sz = CGSize.zero
        AXValueGetValue(p as! AXValue, .cgPoint, &pt)
        AXValueGetValue(s as! AXValue, .cgSize, &sz)
        return CGRect(origin: pt, size: sz)
    }

    private static func clip(_ s: String, _ n: Int) -> String {
        let t = s.replacingOccurrences(of: "\n", with: " ")
        return t.count > n ? String(t.prefix(n)) + "…" : t
    }

    /// Libellé du bouton / lien sous un point de l'écran (en points), via l'Accessibilité. Vide si ce n'est pas un contrôle.
    static func labelAt(_ p: CGPoint) -> String {
        let sys = AXUIElementCreateSystemWide()
        AXUIElementSetMessagingTimeout(sys, 0.15)
        var el: AXUIElement?
        guard AXUIElementCopyElementAtPosition(sys, Float(p.x), Float(p.y), &el) == .success, var e = el else { return "" }
        let controls: Set<String> = ["AXButton", "AXLink", "AXMenuItem", "AXMenuButton", "AXPopUpButton", "AXCell", "AXRow"]
        for _ in 0..<4 {
            let role = str(e, kAXRoleAttribute) ?? ""
            if controls.contains(role) {
                return str(e, kAXTitleAttribute) ?? str(e, kAXDescriptionAttribute) ?? str(e, kAXHelpAttribute) ?? ""
            }
            guard let par = attr(e, kAXParentAttribute), CFGetTypeID(par) == AXUIElementGetTypeID() else { break }
            e = par as! AXUIElement
        }
        return ""
    }

    /// Le focus clavier est-il dans un champ mot de passe ? (sous-rôle AXSecureTextField, ou saisie sécurisée active)
    static func secureFocus() -> Bool {
        // apps natives : l'élément focalisé lui-même
        let sys = AXUIElementCreateSystemWide()
        AXUIElementSetMessagingTimeout(sys, 0.15)
        if let f = attr(sys, kAXFocusedUIElementAttribute), CFGetTypeID(f) == AXUIElementGetTypeID() {
            let fe = f as! AXUIElement
            if str(fe, kAXSubroleAttribute) == "AXSecureTextField" || str(fe, kAXRoleAttribute) == "AXSecureTextField" { return true }
            if str(fe, kAXRoleAttribute) != "AXWebArea" { return false }
        }
        // pages web (Chrome…) : le focus reste sur la page, on cherche un champ mot de passe marqué AXFocused
        guard let app = NSWorkspace.shared.frontmostApplication else { return false }
        let ax = AXUIElementCreateApplication(app.processIdentifier)
        AXUIElementSetMessagingTimeout(ax, 0.2)
        guard let w = attr(ax, kAXFocusedWindowAttribute), CFGetTypeID(w) == AXUIElementGetTypeID() else { return false }
        let start = CFAbsoluteTimeGetCurrent()
        var found = false
        func walk(_ e: AXUIElement, _ d: Int) {
            if found || d > 40 || CFAbsoluteTimeGetCurrent() - start > 0.3 { return }
            if str(e, kAXSubroleAttribute) == "AXSecureTextField" {
                if (attr(e, kAXFocusedAttribute) as? NSNumber)?.boolValue == true { found = true }
                return
            }
            for k in (attr(e, kAXChildrenAttribute) as? [AXUIElement]) ?? [] { walk(k, d + 1) }
        }
        walk(w as! AXUIElement, 0)
        return found
    }

    /// Éléments visibles de la fenêtre active, avec leur centre en px de l'image envoyée au modèle.
    static func dump(maxItems: Int = 200, budget: Double = 0.5) -> String {
        guard let app = NSWorkspace.shared.frontmostApplication else { return "Aucune app au premier plan." }
        WebAX.enable(app)
        let axApp = AXUIElementCreateApplication(app.processIdentifier)
        AXUIElementSetMessagingTimeout(axApp, 0.2)
        let o = Capture.shared.origin
        let screen = CGRect(x: o.x, y: o.y, width: Capture.shared.ptW, height: Capture.shared.ptH)
        let k = Capture.shared.scale
        var lines = ["App : \(app.localizedName ?? "?")"]
        if let w = attr(axApp, kAXFocusedWindowAttribute), CFGetTypeID(w) == AXUIElementGetTypeID() {
            lines.append("Fenêtre : \(str(w as! AXUIElement, kAXTitleAttribute) ?? "sans titre")")
        }
        if let f = attr(axApp, kAXFocusedUIElementAttribute), CFGetTypeID(f) == AXUIElementGetTypeID() {
            let fe = f as! AXUIElement
            var l = "Focus : \(roles[str(fe, kAXRoleAttribute) ?? ""] ?? str(fe, kAXRoleAttribute) ?? "?")"
            if let v = str(fe, kAXValueAttribute) { l += " valeur « \(clip(v, 300)) »" }
            if let s = str(fe, kAXSelectedTextAttribute) { l += " sélection « \(clip(s, 300)) »" }
            lines.append(l)
        }
        let start = CFAbsoluteTimeGetCurrent()
        var count = 0
        var seen = Set<String>()
        var offscreen: [String] = []
        var webFrame: CGRect?
        let actionable: Set<String> = ["AXButton", "AXLink", "AXTextField", "AXTextArea", "AXSearchField", "AXCheckBox", "AXRadioButton", "AXPopUpButton", "AXSlider", "AXHeading"]
        func walk(_ e: AXUIElement, _ depth: Int) {
            if count >= maxItems || depth > 30 || CFAbsoluteTimeGetCurrent() - start > budget { return }
            let role = str(e, kAXRoleAttribute) ?? ""
            if role == "AXWebArea", let fr = frame(e) { webFrame = fr }
            // élément de la fenêtre mais hors de l'écran (page à faire défiler) : juste son nom et le sens.
            // Chrome « écrase » les éléments hors de la vue contre son bord (hauteur ~0) : on les reconnaît à ça.
            if offscreen.count < 25, actionable.contains(role), let fr = frame(e),
               !screen.intersects(fr) || (webFrame.map { w in (fr.height < 2 || fr.width < 2) && (abs(fr.midY - w.minY) < 3 || abs(fr.midY - w.maxY) < 3) } ?? false) {
                let label = str(e, kAXTitleAttribute) ?? str(e, kAXDescriptionAttribute) ?? (role == "AXHeading" ? str(e, kAXValueAttribute) : nil) ?? ""
                if !label.isEmpty {
                    let ref = webFrame ?? screen
                    let dir = fr.midY <= ref.minY + 2 || fr.maxY <= screen.minY ? "au-dessus de la vue → scroll up" : fr.minY >= ref.maxY - 2 || fr.minY >= screen.maxY ? "en dessous de la vue → scroll down"
                            : fr.maxX <= screen.minX ? "à gauche → scroll left" : "à droite → scroll right"
                    let l = "[\(roles[role] ?? role)] « \(clip(label, 60)) » \(dir)"
                    if !offscreen.contains(l) { offscreen.append(l) }
                }
            }
            if let name = roles[role], let fr = frame(e), fr.width >= 4, fr.height >= 4, screen.intersects(fr) {
                var label = str(e, kAXTitleAttribute) ?? str(e, kAXDescriptionAttribute) ?? ""
                let value = str(e, kAXValueAttribute)
                if label.isEmpty, role == "AXStaticText" || role == "AXHeading" { label = value ?? "" }
                let keep = !label.isEmpty || ["AXTextField", "AXTextArea", "AXSearchField", "AXCheckBox"].contains(role)
                if keep {
                    let c = CGPoint(x: Int((fr.midX - o.x) / k), y: Int((fr.midY - o.y) / k))
                    var l = "[\(name)] « \(clip(label, 80)) » @ (\(Int(c.x)),\(Int(c.y)))"
                    if let v = value, v != label { l += " = « \(clip(v, 200)) »" }
                    if str(e, kAXEnabledAttribute) == "0" { l += " (inactif)" }
                    if seen.insert(l).inserted { lines.append(l); count += 1 }
                }
            }
            guard let kids = attr(e, kAXChildrenAttribute) as? [AXUIElement] else { return }
            for kid in kids { walk(kid, depth + 1) }
        }
        if let w = attr(axApp, kAXFocusedWindowAttribute), CFGetTypeID(w) == AXUIElementGetTypeID() {
            walk(w as! AXUIElement, 0)
        }
        if let mb = attr(axApp, kAXMenuBarAttribute), CFGetTypeID(mb) == AXUIElementGetTypeID() {
            walk(mb as! AXUIElement, 0)
        }
        if count >= maxItems { lines.append("… (liste coupée à \(maxItems) éléments)") }
        if !offscreen.isEmpty { lines.append("Hors écran (fais défiler pour y accéder) :"); lines += offscreen }
        return lines.joined(separator: "\n")
    }
}

// MARK: - Presse-papiers

enum Clipboard {
    static func read() -> String { NSPasteboard.general.string(forType: .string) ?? "" }
    static func write(_ s: String) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(s, forType: .string)
    }
}

// MARK: - Mémoire permanente (comme memory.md / preferences.md de Skydive)

enum Memory {
    static let url: URL = {
        let d = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Application Support/Claudio")
        try? FileManager.default.createDirectory(at: d, withIntermediateDirectories: true)
        return d.appendingPathComponent("memory.md")
    }()
    static let maxWords = 1500

    static func load() -> String {
        guard let s = try? String(contentsOf: url, encoding: .utf8) else { return "" }
        let words = s.split(whereSeparator: \.isWhitespace)
        if words.count <= maxWords { return s.trimmingCharacters(in: .whitespacesAndNewlines) }
        return words.suffix(maxWords).joined(separator: " ")
    }

    static func add(_ fact: String) {
        let line = "- \(fact.trimmingCharacters(in: .whitespacesAndNewlines))\n"
        if let h = try? FileHandle(forWritingTo: url) { h.seekToEndOfFile(); h.write(Data(line.utf8)); try? h.close() }
        else { try? line.write(to: url, atomically: true, encoding: .utf8) }
    }

    static func clear() { try? FileManager.default.removeItem(at: url) }
}

// MARK: - Trouver une app par son nom (français ou anglais, approximatif)

enum Apps {
    static let aliases: [String: String] = [
        "calculatrice": "Calculator", "calculette": "Calculator", "réglages": "System Settings",
        "reglages": "System Settings", "réglages système": "System Settings", "préférences système": "System Settings",
        "plans": "Maps", "rappels": "Reminders", "calendrier": "Calendar", "musique": "Music",
        "aperçu": "Preview", "apercu": "Preview", "horloge": "Clock", "météo": "Weather", "meteo": "Weather",
        "livres": "Books", "dictionnaire": "Dictionary", "éditeur de texte": "TextEdit", "editeur de texte": "TextEdit",
        "moniteur d'activité": "Activity Monitor", "capture d'écran": "Screenshot", "boutique": "App Store",
        "lecteur": "QuickTime Player", "contacts": "Contacts", "localiser": "Find My", "raccourcis": "Shortcuts",
        "dictaphone": "Voice Memos", "mémos vocaux": "Voice Memos", "bourse": "Stocks", "chrome": "Google Chrome",
    ]

    static var installed: [URL] {
        let fm = FileManager.default
        var out: [URL] = []
        for d in ["/Applications", "/System/Applications", "/System/Applications/Utilities", "/Applications/Utilities",
                  NSHomeDirectory() + "/Applications"] {
            for n in (try? fm.contentsOfDirectory(atPath: d)) ?? [] where n.hasSuffix(".app") {
                out.append(URL(fileURLWithPath: d).appendingPathComponent(n))
            }
        }
        return out
    }

    private static func norm(_ s: String) -> String {
        s.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil)
            .replacingOccurrences(of: ".app", with: "").trimmingCharacters(in: .whitespaces)
    }

    /// URL de l'app la plus proche du nom demandé, sinon nil.
    static func find(_ name: String) -> URL? {
        let want = norm(aliases[name.lowercased()] ?? name)
        let apps = installed
        let names = apps.map { (url: $0, n: norm($0.deletingPathExtension().lastPathComponent),
                                d: norm(FileManager.default.displayName(atPath: $0.path))) }
        if let e = names.first(where: { $0.n == want || $0.d == want }) { return e.url }
        if let e = names.first(where: { $0.n.hasPrefix(want) || $0.d.hasPrefix(want) }) { return e.url }
        if want.count >= 4, let e = names.first(where: { $0.n.contains(want) || $0.d.contains(want) }) { return e.url }
        return nil
    }

    static func suggestions(_ name: String) -> String {
        let w = norm(name).prefix(3)
        let m = installed.map { $0.deletingPathExtension().lastPathComponent }.filter { norm($0).contains(w) }
        return m.isEmpty ? "" : " Apps proches : " + m.prefix(8).joined(separator: ", ")
    }
}

// MARK: - Actions directes via l'Accessibilité (sans viser : instantané et exact)

enum AXAct {
    private static func attr(_ e: AXUIElement, _ a: String) -> CFTypeRef? {
        var v: CFTypeRef?
        return AXUIElementCopyAttributeValue(e, a as CFString, &v) == .success ? v : nil
    }
    private static func kids(_ e: AXUIElement) -> [AXUIElement] { attr(e, kAXChildrenAttribute) as? [AXUIElement] ?? [] }
    private static func title(_ e: AXUIElement) -> String {
        for a in [kAXTitleAttribute, kAXDescriptionAttribute, kAXValueAttribute] {
            if let s = attr(e, a) as? String, !s.isEmpty { return s }
        }
        return ""
    }
    private static func norm(_ s: String) -> String {
        s.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil)
            .replacingOccurrences(of: "…", with: "").replacingOccurrences(of: "...", with: "")
            .trimmingCharacters(in: .whitespaces)
    }
    private static func front() throws -> AXUIElement {
        guard let app = NSWorkspace.shared.frontmostApplication else { throw CError.msg("aucune app au premier plan") }
        let e = AXUIElementCreateApplication(app.processIdentifier)
        AXUIElementSetMessagingTimeout(e, 0.5)
        return e
    }

    /// Déclenche un élément de menu par son chemin, ex. ["File", "Export As…"] (insensible à la casse et aux accents).
    static func menu(_ path: [String]) throws -> String {
        guard !path.isEmpty, let bar = attr(try front(), kAXMenuBarAttribute) else { throw CError.msg("pas de barre de menus") }
        var cur = bar as! AXUIElement
        var trail: [String] = []
        for (i, want) in path.enumerated() {
            var items = kids(cur)
            // un élément de menu contient un AXMenu, qui contient les entrées
            if items.count == 1, (attr(items[0], kAXRoleAttribute) as? String) == "AXMenu" { items = kids(items[0]) }
            let w = norm(want)
            guard let hit = items.first(where: { norm(title($0)) == w }) ?? items.first(where: { norm(title($0)).hasPrefix(w) })
                    ?? items.first(where: { w.count >= 3 && norm(title($0)).contains(w) }) else {
                let avail = items.map(title).filter { !$0.isEmpty }.prefix(40).joined(separator: " | ")
                throw CError.msg("« \(want) » introuvable dans \(trail.isEmpty ? "la barre de menus" : trail.joined(separator: " › ")). Choix : \(avail)")
            }
            trail.append(title(hit))
            if i == path.count - 1 {
                if (attr(hit, kAXEnabledAttribute) as? Bool) == false { throw CError.msg("\(trail.joined(separator: " › ")) est grisé") }
                let r = AXUIElementPerformAction(hit, kAXPressAction as CFString)
                if r != .success { throw CError.msg("impossible d'activer \(trail.joined(separator: " › ")) (\(r.rawValue))") }
            }
            cur = hit
        }
        return "OK : " + trail.joined(separator: " › ")
    }

    static func visible(_ e: AXUIElement) -> Bool {
        var p: CFTypeRef?, z: CFTypeRef?
        guard AXUIElementCopyAttributeValue(e, kAXPositionAttribute as CFString, &p) == .success,
              AXUIElementCopyAttributeValue(e, kAXSizeAttribute as CFString, &z) == .success else { return true }
        var pt = CGPoint.zero, sz = CGSize.zero
        AXValueGetValue(p as! AXValue, .cgPoint, &pt); AXValueGetValue(z as! AXValue, .cgSize, &sz)
        guard sz.width >= 2, sz.height >= 2 else { return false }
        let r = CGRect(origin: pt, size: sz)
        return NSScreen.screens.contains { s in
            let f = s.frame, top = NSScreen.screens.first?.frame.maxY ?? f.maxY
            return r.intersects(CGRect(x: f.minX, y: top - f.maxY, width: f.width, height: f.height))
        }
    }

    /// Appuie sur l'élément visible dont le libellé correspond (bouton, lien, onglet, case…), même dans une page web.
    /// Rapide sur les grosses pages (Gmail ≈ 3 000 éléments) : un seul aller-retour par élément, on ignore ce qui
    /// est hors écran, et les grands tableaux sont fouillés en dernier.
    static func press(_ label: String, role: String? = nil) throws -> String {
        if let f = NSWorkspace.shared.frontmostApplication { WebAX.enable(f) }
        let app = try front()
        AXUIElementSetMessagingTimeout(app, 0.25)
        guard let w = attr(app, kAXFocusedWindowAttribute) else { throw CError.msg("pas de fenêtre active") }
        let want = norm(label)
        let start = CFAbsoluteTimeGetCurrent()
        var exact: AXFast.Node?, loose: AXFast.Node?
        // parcours en profondeur (les menus et onglets sont trouvés vite), les grandes listes et tableaux
        // (liste des mails, résultats…) sont gardés pour la fin
        var stack: [AXUIElement] = [w as! AXUIElement], later: [AXUIElement] = [], visited = 0
        while exact == nil, CFAbsoluteTimeGetCurrent() - start < 1.5 {
            let e: AXUIElement
            if let x = stack.popLast() { e = x } else if !later.isEmpty { e = later.removeFirst() } else { break }
            guard let n = AXFast.node(e) else { continue }
            visited += 1
            if let fr = n.frame, fr.width > 0, fr.height > 0, !AXFast.onScreen(fr) { continue }   // hors écran : on élague
            if role == nil || AXTree.roles[n.role] == role || n.role == role, AXFast.clickable.contains(n.role) {
                for cand in [n.title, n.desc, n.value ?? ""] where !cand.isEmpty {
                    let t = norm(cand)
                    if t == want { exact = n; break }
                    if loose == nil, t.hasPrefix(want + ",") || t.hasPrefix(want + " ") || (want.count >= 4 && t.hasPrefix(want)) { loose = n }
                }
            }
            if ["AXTable", "AXOutline", "AXList"].contains(n.role), n.kids.count > 8, !later.contains(where: { CFEqual($0, e) }) {
                later.append(contentsOf: n.kids)   // contenu du tableau : après le reste
            } else {
                stack.append(contentsOf: n.kids.reversed())
            }
        }
        guard let hit = exact ?? loose else {
            throw CError.msg("aucun élément « \(label) » visible dans la fenêtre active (\(visited) éléments vus). Regarde l'image ou utilise ui.")
        }
        // appuie sur l'élément, ou sur son parent cliquable (texte dans un lien…)
        var target: AXUIElement? = hit.e
        for _ in 0..<3 {
            guard let t = target else { break }
            if AXUIElementPerformAction(t, kAXPressAction as CFString) == .success {
                return String(format: "OK : « %@ » activé (%.0f ms)", hit.title.isEmpty ? (hit.desc.isEmpty ? label : hit.desc) : hit.title,
                              (CFAbsoluteTimeGetCurrent() - start) * 1000)
            }
            target = attr(t, kAXParentAttribute).map { $0 as! AXUIElement }
        }
        // dernier recours : vrai clic au centre de l'élément
        if let fr = hit.frame {
            try Control.click(CGPoint(x: fr.midX, y: fr.midY))
            return "OK : clic sur « \(label) »"
        }
        throw CError.msg("échec de l'appui sur « \(label) »")
    }
}

// MARK: - Raccourcis système réels du Mac (comme les « symbolicHotKeys » de la consigne de Skydive)

enum SystemHotKeys {
    /// id -> (nom, raccourci par défaut, actif par défaut)
    static let defaults: [Int: (String, String, Bool)] = [
        12: ("Activer/désactiver l'accès clavier", "ctrl+f1", true),
        7: ("Focus sur la barre de menus", "ctrl+f2", true),
        8: ("Focus sur le Dock", "ctrl+f3", true),
        9: ("Focus sur la fenêtre active ou suivante", "ctrl+f4", true),
        10: ("Focus sur la barre d'outils de la fenêtre", "ctrl+f5", true),
        11: ("Focus sur la fenêtre flottante", "ctrl+f6", true),
        13: ("Changer la façon dont Tab déplace le focus", "ctrl+f7", true),
        57: ("Focus sur les menus d'état", "ctrl+f8", true),
        27: ("Fenêtre suivante de l'app", "cmd+`", true),
        28: ("Capture de l'écran (fichier)", "cmd+shift+3", true),
        29: ("Capture de l'écran (presse-papiers)", "cmd+ctrl+shift+3", true),
        30: ("Capture d'une zone (fichier)", "cmd+shift+4", true),
        31: ("Capture d'une zone (presse-papiers)", "cmd+ctrl+shift+4", true),
        184: ("Options de capture et d'enregistrement", "cmd+shift+5", true),
        32: ("Mission Control", "ctrl+up", true),
        33: ("Fenêtres de l'application", "ctrl+down", true),
        36: ("Afficher le bureau", "f11", true),
        52: ("Masquer/afficher le Dock", "cmd+alt+d", true),
        60: ("Source de saisie précédente", "ctrl+space", true),
        61: ("Source de saisie suivante", "ctrl+alt+space", true),
        64: ("Recherche Spotlight", "cmd+space", true),
        65: ("Fenêtre de recherche du Finder", "cmd+alt+space", true),
        79: ("Bureau à gauche", "ctrl+left", true),
        81: ("Bureau à droite", "ctrl+right", true),
        98: ("Menu Aide", "cmd+shift+/", true),
        118: ("Aller au bureau 1", "ctrl+1", false), 119: ("Aller au bureau 2", "ctrl+2", false),
        120: ("Aller au bureau 3", "ctrl+3", false), 121: ("Aller au bureau 4", "ctrl+4", false),
        162: ("VoiceOver", "cmd+f5", true),
    ]

    static func combo(keyCode: Int, mods: Int) -> String? {
        let names = Dictionary(Control.keyCodes.map { ($0.value, $0.key) }, uniquingKeysWith: { a, b in a.count <= b.count ? a : b })
        guard let k = names[CGKeyCode(keyCode)] else { return nil }
        var m: [String] = []
        if mods & 0x100000 != 0 { m.append("cmd") }
        if mods & 0x40000 != 0 { m.append("ctrl") }
        if mods & 0x80000 != 0 { m.append("alt") }
        if mods & 0x20000 != 0 { m.append("shift") }
        return (m + [k]).joined(separator: "+")
    }

    /// Texte pour la consigne : raccourcis actifs et désactivés sur CE Mac.
    static let summary: String = {
        let ud = UserDefaults(suiteName: "com.apple.symbolichotkeys")
        let raw = ud?.dictionary(forKey: "AppleSymbolicHotKeys") ?? [:]
        var on: [String] = [], off: [String] = []
        for (id, (name, def, defOn)) in defaults.sorted(by: { $0.key < $1.key }) {
            var enabled = defOn, keys = def
            if let e = raw[String(id)] as? [String: Any] {
                if let en = e["enabled"] as? Bool { enabled = en }
                if let p = (e["value"] as? [String: Any])?["parameters"] as? [Int], p.count == 3, p[1] != 65535,
                   let c = combo(keyCode: p[1], mods: p[2]) { keys = c }
            }
            if enabled { on.append("\(name) : \(keys)") } else { off.append("\(name) (\(keys))") }
        }
        var s = "Raccourcis système réels de ce Mac : " + on.joined(separator: " · ")
        if !off.isEmpty { s += "\nDésactivés ici (ne les utilise pas) : " + off.joined(separator: " · ") }
        return s
    }()
}

// MARK: - Texte sélectionné par l'utilisateur (comme Skydive)

extension AXTree {
    static func selectedText() -> String? {
        let sys = AXUIElementCreateSystemWide()
        AXUIElementSetMessagingTimeout(sys, 0.15)
        var f: CFTypeRef?
        guard AXUIElementCopyAttributeValue(sys, kAXFocusedUIElementAttribute as CFString, &f) == .success,
              let fe = f, CFGetTypeID(fe) == AXUIElementGetTypeID() else { return nil }
        var v: CFTypeRef?
        guard AXUIElementCopyAttributeValue(fe as! AXUIElement, kAXSelectedTextAttribute as CFString, &v) == .success,
              let s = v as? String else { return nil }
        let t = s.trimmingCharacters(in: .whitespacesAndNewlines)
        return t.isEmpty ? nil : String(t.prefix(3000))
    }
}


// MARK: - Navigateur utilisé (les liens s'ouvrent dedans, pas dans le navigateur par défaut)

extension Apps {
    static let browserIDs: Set<String> = ["com.google.Chrome", "com.apple.Safari", "company.thebrowser.Browser", "org.mozilla.firefox",
        "com.microsoft.edgemac", "com.brave.Browser", "com.operasoftware.Opera", "com.vivaldi.Vivaldi", "com.google.Chrome.beta"]
    private static var lastBrowser: URL?
    private static var watching = false

    static func watchBrowsers() {
        guard !watching else { return }
        watching = true
        NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.didActivateApplicationNotification, object: nil, queue: .main) { n in
            if let a = n.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication,
               let id = a.bundleIdentifier, browserIDs.contains(id) { lastBrowser = a.bundleURL }
        }
    }

    /// Navigateur au premier plan, sinon le dernier utilisé, sinon Chrome s'il est ouvert ; nil = navigateur par défaut.
    static func currentBrowser() -> URL? {
        if let f = NSWorkspace.shared.frontmostApplication, let id = f.bundleIdentifier, browserIDs.contains(id) { return f.bundleURL }
        if let l = lastBrowser { return l }
        return NSWorkspace.shared.runningApplications.first { $0.bundleIdentifier == "com.google.Chrome" }?.bundleURL
    }
}


// MARK: - Contenu web lisible (Chrome, Edge, Brave, Arc, apps Electron comme Discord)
// Chromium ne publie le contenu des pages à l'Accessibilité que si on le lui demande (AXManualAccessibility).
// Sans ça, Claudio ne « voit » que la barre d'outils et doit viser les liens à l'œil.

enum WebAX {
    static let chromium: Set<String> = ["com.google.Chrome", "com.google.Chrome.beta", "com.microsoft.edgemac", "com.brave.Browser",
        "company.thebrowser.Browser", "com.operasoftware.Opera", "com.vivaldi.Vivaldi", "org.chromium.Chromium"]
    private static var done = Set<pid_t>()
    private static let lock = NSLock()

    static func isChromiumLike(_ app: NSRunningApplication) -> Bool {
        if let id = app.bundleIdentifier, chromium.contains(id) { return true }
        guard let u = app.bundleURL else { return false }
        return FileManager.default.fileExists(atPath: u.appendingPathComponent("Contents/Frameworks/Electron Framework.framework").path)
    }

    static func enable(_ app: NSRunningApplication) {
        let pid = app.processIdentifier
        guard lock.withLock({ !done.contains(pid) }), isChromiumLike(app) else { return }
        let ax = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(ax, 0.3)
        var cur: CFTypeRef?
        if AXUIElementCopyAttributeValue(ax, "AXEnhancedUserInterface" as CFString, &cur) == .success, (cur as? Bool) == true {
            lock.withLock { _ = done.insert(pid) }; return   // déjà actif : le remettre ferait reconstruire l'arbre
        }
        // Electron : AXManualAccessibility ; Chrome & co : AXEnhancedUserInterface (ce que font les lecteurs d'écran)
        var r = AXUIElementSetAttributeValue(ax, "AXManualAccessibility" as CFString, kCFBooleanTrue)
        if r != .success { r = AXUIElementSetAttributeValue(ax, "AXEnhancedUserInterface" as CFString, kCFBooleanTrue) }
        lock.withLock { _ = done.insert(pid) }
        Log.i("contenu web lisible pour \(app.localizedName ?? "?") (\(r == .success ? "ok" : "code \(r.rawValue)"))")
    }

    /// À l'activation d'un navigateur : on active tout de suite, l'arbre est prêt quand Claudio en a besoin.
    static func watch() {
        NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.didActivateApplicationNotification, object: nil, queue: .main) { n in
            if let a = n.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication { DispatchQueue.global().async { enable(a) } }
        }
        if let f = NSWorkspace.shared.frontmostApplication { DispatchQueue.global().async { enable(f) } }
    }

    /// Adresse affichée dans la barre d'adresse du navigateur au premier plan (via l'Accessibilité).
    static func currentURL() -> String? {
        guard let app = NSWorkspace.shared.frontmostApplication else { return nil }
        let ax = AXUIElementCreateApplication(app.processIdentifier)
        AXUIElementSetMessagingTimeout(ax, 0.15)
        var w: CFTypeRef?
        guard AXUIElementCopyAttributeValue(ax, kAXFocusedWindowAttribute as CFString, &w) == .success, let win = w else { return nil }
        let start = CFAbsoluteTimeGetCurrent()
        var found: String?
        func walk(_ e: AXUIElement, _ d: Int) {
            if found != nil || d > 12 || CFAbsoluteTimeGetCurrent() - start > 0.15 { return }
            var r: CFTypeRef?
            AXUIElementCopyAttributeValue(e, kAXRoleAttribute as CFString, &r)
            if (r as? String) == "AXTextField" {
                var t: CFTypeRef?, dsc: CFTypeRef?, v: CFTypeRef?
                AXUIElementCopyAttributeValue(e, kAXTitleAttribute as CFString, &t)
                AXUIElementCopyAttributeValue(e, kAXDescriptionAttribute as CFString, &dsc)
                let name = ((t as? String) ?? "") + ((dsc as? String) ?? "")
                if name.lowercased().contains("address") || name.lowercased().contains("adresse") {
                    AXUIElementCopyAttributeValue(e, kAXValueAttribute as CFString, &v)
                    found = v as? String; return
                }
            }
            if (r as? String) == "AXWebArea" { return }   // pas besoin de descendre dans la page
            var k: CFTypeRef?
            AXUIElementCopyAttributeValue(e, kAXChildrenAttribute as CFString, &k)
            for c in (k as? [AXUIElement]) ?? [] { walk(c, d + 1) }
        }
        walk(win as! AXUIElement, 0)
        return found
    }

    /// Coupe / remet le son de l'onglet actif via son bouton audio (« Mute tab » / « Unmute tab »), état vérifié.
    static func tabSound(mute: Bool) throws -> String {
        guard let app = NSWorkspace.shared.frontmostApplication, isChromiumLike(app) else {
            throw CError.msg("le navigateur au premier plan n'est pas Chrome/Edge/Brave/Arc : utilise le bouton son de la page")
        }
        let ax = AXUIElementCreateApplication(app.processIdentifier)
        AXUIElementSetMessagingTimeout(ax, 0.3)
        var w: CFTypeRef?
        guard AXUIElementCopyAttributeValue(ax, kAXFocusedWindowAttribute as CFString, &w) == .success, let win = w else {
            throw CError.msg("pas de fenêtre de navigateur active")
        }
        func g(_ e: AXUIElement, _ k: String) -> String {
            var v: CFTypeRef?; AXUIElementCopyAttributeValue(e, k as CFString, &v)
            return (v as? String) ?? (v as? NSNumber)?.stringValue ?? ""
        }
        func kids(_ e: AXUIElement) -> [AXUIElement] {
            var k: CFTypeRef?; AXUIElementCopyAttributeValue(e, kAXChildrenAttribute as CFString, &k); return (k as? [AXUIElement]) ?? []
        }
        // l'onglet actif : élément de la barre d'onglets sélectionné (valeur 1), on ne descend pas dans la page
        var active: AXUIElement?
        var start = CFAbsoluteTimeGetCurrent()
        func find(_ e: AXUIElement, _ d: Int) {
            if active != nil || d > 14 || CFAbsoluteTimeGetCurrent() - start > 1.0 { return }
            let r = g(e, kAXRoleAttribute)
            if r == "AXWebArea" { return }
            if (r == "AXRadioButton" || r == "AXTab"), g(e, kAXValueAttribute) == "1" { active = e; return }
            for k in kids(e) { find(k, d + 1) }
        }
        find(win as! AXUIElement, 0)
        for _ in 0..<3 where active == nil { usleep(300_000); start = CFAbsoluteTimeGetCurrent(); find(win as! AXUIElement, 0) }   // arbre en cours de construction
        guard let tab = active else { throw CError.msg("onglet actif introuvable") }
        let name = g(tab, kAXTitleAttribute)
        // son bouton audio est un enfant de l'onglet, ou son voisin juste après dans la barre
        var cands = kids(tab)
        var p: CFTypeRef?
        if AXUIElementCopyAttributeValue(tab, kAXParentAttribute as CFString, &p) == .success, let par = p {
            let sib = kids(par as! AXUIElement)
            if let i = sib.firstIndex(where: { CFEqual($0, tab) }) { cands += sib[(i + 1)..<min(sib.count, i + 3)].flatMap { [$0] + kids($0) } }
        }
        func label(_ e: AXUIElement) -> String { (g(e, kAXDescriptionAttribute) + " " + g(e, kAXTitleAttribute)).lowercased() }
        let isUnmute: (String) -> Bool = { $0.contains("unmute") || $0.contains("réactiver") || $0.contains("rétablir") }
        let isMute: (String) -> Bool = { !isUnmute($0) && ($0.contains("mute") || $0.contains("couper le son")) }
        guard let btn = cands.first(where: { g($0, kAXRoleAttribute) == "AXButton" && (isMute(label($0)) || isUnmute(label($0))) }) else {
            if mute { return "OK : l'onglet « \(name.prefix(50)) » est déjà silencieux (Chrome n'y détecte aucun son). Ne clique pas le bouton son de la page : ce serait le rallumer. Termine par done." }
            throw CError.msg("Pas encore fini : l'onglet « \(name.prefix(50)) » n'émet aucun son côté navigateur. Regarde l'écran ci-joint : si la page a son propre bouton son coupé (icône barrée), clique-le ; sinon le son est déjà actif.")
        }
        let muted = isUnmute(label(btn))
        if muted == mute { return "Déjà \(mute ? "coupé" : "actif") : l'onglet « \(name.prefix(50)) »." }
        guard AXUIElementPerformAction(btn, kAXPressAction as CFString) == .success else { throw CError.msg("échec de l'appui sur le bouton son") }
        usleep(150_000)
        let now = isUnmute(label(btn))
        return now == mute ? "OK : son \(mute ? "coupé" : "remis") sur l'onglet « \(name.prefix(50)) » (vérifié)."
                           : "Le bouton a été appuyé mais l'état n'a pas changé."
    }

    static func host(_ s: String) -> String? {
        let u = URL(string: s.contains("://") ? s : "https://" + s)
        return u?.host?.lowercased().replacingOccurrences(of: "www.", with: "")
    }
}


// MARK: - Lecture rapide de l'arbre d'Accessibilité

enum AXFast {
    static let keys = [kAXRoleAttribute, kAXTitleAttribute, kAXDescriptionAttribute, kAXValueAttribute,
                       kAXPositionAttribute, kAXSizeAttribute, kAXChildrenAttribute] as CFArray
    static let clickable: Set<String> = ["AXButton", "AXLink", "AXRadioButton", "AXTab", "AXCheckBox", "AXMenuItem", "AXMenuBarItem",
        "AXPopUpButton", "AXMenuButton", "AXCell", "AXRow", "AXStaticText", "AXImage", "AXDisclosureTriangle", "AXTextField",
        "AXSearchField", "AXComboBox", "AXSegmentedControl", "AXGroup"]
    struct Node { let e: AXUIElement; let role: String; let title: String; let desc: String; let value: String?; let frame: CGRect?; let kids: [AXUIElement] }

    static func node(_ e: AXUIElement) -> Node? {
        var out: CFArray?
        guard AXUIElementCopyMultipleAttributeValues(e, keys, AXCopyMultipleAttributeOptions(rawValue: 0), &out) == .success,
              let a = out as? [AnyObject], a.count == 7 else { return nil }
        func s(_ i: Int) -> String { (a[i] as? String) ?? "" }
        var fr: CGRect?
        let pv = a[4] as CFTypeRef, sv = a[5] as CFTypeRef
        if CFGetTypeID(pv) == AXValueGetTypeID(), CFGetTypeID(sv) == AXValueGetTypeID() {
            var p = CGPoint.zero, z = CGSize.zero
            if AXValueGetValue(pv as! AXValue, .cgPoint, &p), AXValueGetValue(sv as! AXValue, .cgSize, &z) { fr = CGRect(origin: p, size: z) }
        }
        let v = (a[3] as? String) ?? (a[3] as? NSNumber)?.stringValue
        return Node(e: e, role: s(0), title: s(1), desc: s(2), value: v, frame: fr, kids: (a[6] as? [AXUIElement]) ?? [])
    }

    private static var screens: [CGRect] = []
    private static var screensAt = 0.0
    static func onScreen(_ r: CGRect) -> Bool {
        if CFAbsoluteTimeGetCurrent() - screensAt > 5 { screens = Capture.activeDisplays().map { CGDisplayBounds($0) }; screensAt = CFAbsoluteTimeGetCurrent() }
        return screens.contains { $0.intersects(r) }
    }
}
