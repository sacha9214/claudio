import AppKit
import CoreGraphics

/// Souris + clavier via CGEvent. Chaque événement est marqué (`magic`) pour
/// distinguer nos actions de celles de l'utilisateur (reprise de la main).
enum Control {
    static let magic: Int64 = 0x0C1A_0D10
    static let src = CGEventSource(stateID: .hidSystemState)
    /// Durée du glissement du curseur (0 = téléportation, le plus rapide).
    static var glide: Double = 0

    static func post(_ e: CGEvent) {
        e.setIntegerValueField(.eventSourceUserData, value: magic)
        e.post(tap: .cghidEventTap)
    }

    static var mouse: CGPoint { CGEvent(source: nil)?.location ?? .zero }

    static func mouseEv(_ t: CGEventType, _ p: CGPoint, _ b: CGMouseButton = .left,
                        clicks: Int64 = 1, flags: CGEventFlags = []) {
        guard let e = CGEvent(mouseEventSource: src, mouseType: t, mouseCursorPosition: p, mouseButton: b) else { return }
        e.setIntegerValueField(.mouseEventClickState, value: clicks)
        // toujours explicites : sinon le clic hérite des touches que macOS croit enfoncées
        // (un ⌃ resté « collé » transforme un clic gauche en clic droit → menu « Inspecter »)
        e.flags = flags
        post(e)
    }

    static func move(_ p: CGPoint) {
        if glide > 0 {
            let a = mouse
            let steps = max(3, Int(glide * 120))
            for i in 1...steps {
                let t = Double(i) / Double(steps)
                let e = t < 0.5 ? 2 * t * t : 1 - pow(-2 * t + 2, 2) / 2
                mouseEv(.mouseMoved, CGPoint(x: a.x + (p.x - a.x) * e, y: a.y + (p.y - a.y) * e))
                usleep(UInt32(glide * 1_000_000 / Double(steps)))
            }
        }
        mouseEv(.mouseMoved, p)
    }

    /// Renvoie l'instant (CFAbsoluteTime) où le clic est parti.
    @discardableResult
    static func click(_ p: CGPoint?, right: Bool = false, count: Int = 1, mods: String? = nil) throws -> Double {
        let pt = p ?? mouse
        if p != nil { move(pt); usleep(8000) }
        let f = try flags(mods)
        let (down, up, btn): (CGEventType, CGEventType, CGMouseButton) =
            right ? (.rightMouseDown, .rightMouseUp, .right) : (.leftMouseDown, .leftMouseUp, .left)
        let t = CFAbsoluteTimeGetCurrent()
        for n in 1...max(1, count) {
            mouseEv(down, pt, btn, clicks: Int64(n), flags: f)
            mouseEv(up, pt, btn, clicks: Int64(n), flags: f)
            if n < count { usleep(30000) }
        }
        return t
    }

    static func drag(_ a: CGPoint, _ b: CGPoint, mods: String? = nil) throws {
        let f = try flags(mods)
        move(a)
        mouseEv(.leftMouseDown, a, flags: f)
        for i in 1...12 {
            let t = Double(i) / 12
            mouseEv(.leftMouseDragged, CGPoint(x: a.x + (b.x - a.x) * t, y: a.y + (b.y - a.y) * t), flags: f)
            usleep(10000)
        }
        mouseEv(.leftMouseUp, b, flags: f)
    }

    static func scroll(_ dir: String, _ amount: Int, at p: CGPoint?, mods: String? = nil) throws {
        if let p { move(p) }
        let n = Int32(max(1, amount) * 3)
        let dy: Int32 = dir == "up" ? n : dir == "down" ? -n : 0
        let dx: Int32 = dir == "left" ? n : dir == "right" ? -n : 0
        guard let e = CGEvent(scrollWheelEvent2Source: src, units: .line, wheelCount: 2,
                              wheel1: dy, wheel2: dx, wheel3: 0) else { return }
        e.flags = try flags(mods)
        post(e)
    }

    static func type(_ text: String) {
        let units = Array(text.utf16)
        // texte court : un caractère par événement (certaines apps, comme la Calculatrice, ne lisent que le 1er
        // caractère d'un paquet) ; texte long : paquets de 20, bien plus rapide
        let step = units.count <= 80 ? 1 : 20
        var i = 0
        while i < units.count {
            var end = min(i + step, units.count)
            if end < units.count, UTF16.isLeadSurrogate(units[end - 1]) { end += 1 }   // ne coupe pas un emoji
            let chunk = Array(units[i..<end])
            for down in [true, false] {
                guard let e = CGEvent(keyboardEventSource: src, virtualKey: 0, keyDown: down) else { continue }
                chunk.withUnsafeBufferPointer { e.keyboardSetUnicodeString(stringLength: chunk.count, unicodeString: $0.baseAddress) }
                e.flags = []
                post(e)
            }
            usleep(step == 1 ? 2500 : 6000)
            i = end
        }
    }

    static func press(_ combo: String, repeat r: Int = 1) throws {
        var parts = combo.replacingOccurrences(of: " ", with: "").split(separator: "+").map(String.init)
        guard let last = parts.popLast() else { return }
        var key = last.lowercased()
        if modMap[key] != nil { parts.append(key); key = "" }
        var f = try flags(parts.joined(separator: "+"))
        if key.isEmpty { return }
        guard let code = keyCodes[key] else { throw CError.msg("touche inconnue : \(last)") }
        // les flèches et touches de navigation portent ces drapeaux sur un vrai clavier
        // (sans eux, ctrl+flèche pour changer de bureau ou cmd+flèche dans certaines apps ne marchent pas)
        if (123...126).contains(code) { f.insert(.maskSecondaryFn); f.insert(.maskNumericPad) }
        if [115, 116, 117, 119, 121].contains(code) { f.insert(.maskSecondaryFn) }
        // comme un vrai clavier : on appuie les modificateurs, la touche, puis on RELÂCHE les modificateurs.
        // Sans ce relâchement, macOS garde ⌃/⌘ « enfoncés » et les clics suivants deviennent des ⌃-clics.
        let mods = modKeys.filter { f.contains($0.0) }
        var cur = f.subtracting([.maskCommand, .maskControl, .maskAlternate, .maskShift])
        for (fl, mc) in mods { cur.insert(fl); keyEv(mc, down: true, flags: cur) }
        for _ in 0..<max(1, min(r, 100)) {
            keyEv(code, down: true, flags: f)
            keyEv(code, down: false, flags: f)
            usleep(10000)
        }
        for (fl, mc) in mods.reversed() { cur.remove(fl); keyEv(mc, down: false, flags: cur) }
    }

    private static func keyEv(_ code: CGKeyCode, down: Bool, flags: CGEventFlags) {
        guard let e = CGEvent(keyboardEventSource: src, virtualKey: code, keyDown: down) else { return }
        e.flags = flags
        post(e)
    }

    static let modKeys: [(CGEventFlags, CGKeyCode)] = [(.maskCommand, 55), (.maskControl, 59), (.maskAlternate, 58), (.maskShift, 56)]

    /// Filet de sécurité : relâche tout modificateur que macOS croirait encore enfoncé.
    static func releaseModifiers() {
        let stuck = CGEventSource.flagsState(.combinedSessionState).intersection([.maskCommand, .maskControl, .maskAlternate, .maskShift])
        guard !stuck.isEmpty else { return }
        for (_, mc) in modKeys { keyEv(mc, down: false, flags: []) }
        for mc: CGKeyCode in [54, 62, 61, 60] { keyEv(mc, down: false, flags: []) }   // versions droites
    }

    static func flags(_ s: String?) throws -> CGEventFlags {
        var f: CGEventFlags = []
        for m in (s ?? "").lowercased().replacingOccurrences(of: " ", with: "").split(separator: "+") {
            guard let v = modMap[String(m)] else { throw CError.msg("modificateur inconnu : \(m)") }
            f.insert(v)
        }
        return f
    }

    static let modMap: [String: CGEventFlags] = [
        "cmd": .maskCommand, "command": .maskCommand, "super": .maskCommand, "meta": .maskCommand,
        "ctrl": .maskControl, "control": .maskControl,
        "alt": .maskAlternate, "option": .maskAlternate, "opt": .maskAlternate,
        "shift": .maskShift, "fn": .maskSecondaryFn,
    ]

    static let keyCodes: [String: CGKeyCode] = {
        var m: [String: CGKeyCode] = [
            "f13": 105, "f14": 107, "f15": 113, "f16": 106, "f17": 64, "f18": 79, "f19": 80, "f20": 90,
            "a": 0, "s": 1, "d": 2, "f": 3, "h": 4, "g": 5, "z": 6, "x": 7, "c": 8, "v": 9,
            "b": 11, "q": 12, "w": 13, "e": 14, "r": 15, "y": 16, "t": 17, "1": 18, "2": 19,
            "3": 20, "4": 21, "6": 22, "5": 23, "=": 24, "9": 25, "7": 26, "-": 27, "8": 28,
            "0": 29, "]": 30, "o": 31, "u": 32, "[": 33, "i": 34, "p": 35, "l": 37, "j": 38,
            "'": 39, "k": 40, ";": 41, "\\": 42, ",": 43, "/": 44, "n": 45, "m": 46, ".": 47,
            "`": 50,
            "return": 36, "enter": 36, "kp_enter": 76, "tab": 48, "space": 49,
            "backspace": 51, "delete": 51, "forward_delete": 117, "forwarddelete": 117,
            "escape": 53, "esc": 53, "home": 115, "end": 119,
            "page_up": 116, "pageup": 116, "prior": 116, "page_down": 121, "pagedown": 121, "next": 121,
            "left": 123, "right": 124, "down": 125, "up": 126,
        ]
        let f: [CGKeyCode] = [122, 120, 99, 118, 96, 97, 98, 100, 101, 109, 103, 111]
        for (i, c) in f.enumerated() { m["f\(i + 1)"] = c }
        return m
    }()
}

enum CError: Error, CustomStringConvertible {
    case msg(String)
    var description: String { if case .msg(let s) = self { return s }; return "erreur" }
}
