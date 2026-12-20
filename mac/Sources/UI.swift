import AppKit
import QuartzCore

// MARK: - Fenêtres flottantes (ne prennent jamais le focus de l'app pilotée)

class FloatPanel: NSPanel {
    var allowKey = false
    override var canBecomeKey: Bool { allowKey }
    override var canBecomeMain: Bool { false }

    init(_ rect: NSRect) {
        super.init(contentRect: rect, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        level = .statusBar
        isOpaque = false
        backgroundColor = .clear
        hasShadow = true
        hidesOnDeactivate = false
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
        sharingType = .none
    }
}

func roundedBox(_ v: NSView, radius: CGFloat, alpha: CGFloat = 0.9) {
    v.wantsLayer = true
    v.layer?.cornerRadius = radius
    v.layer?.backgroundColor = NSColor(calibratedWhite: 0.07, alpha: alpha).cgColor
    v.layer?.borderColor = NSColor(calibratedWhite: 1, alpha: 0.12).cgColor
    v.layer?.borderWidth = 1
}

/// Fond en verre comme Skydive (NSGlassEffectView sur macOS 26+), sinon boîte sombre.
func glass(_ content: NSView, radius: CGFloat) -> NSView {
    content.autoresizingMask = [.width, .height]
    if #available(macOS 26.0, *) {
        let g = NSGlassEffectView(frame: content.frame)
        g.cornerRadius = radius
        g.contentView = content
        g.autoresizingMask = [.width, .height]
        return g
    }
    roundedBox(content, radius: radius)
    return content
}

/// Même niveau de fenêtre que la barre de Skydive (couche 104, mesurée).
let skydiveLevel = NSWindow.Level(rawValue: 104)

// MARK: - Orbe

enum OrbState { case idle, listening, thinking, acting }

final class OrbView: NSView {
    private let core = CAGradientLayer()
    private let ring = CAGradientLayer()
    private let ringMask = CAShapeLayer()
    var onClick: () -> Void = {}
    private var downAt: NSPoint?
    private var dragged = false
    var draggable = true

    override init(frame: NSRect) {
        super.init(frame: frame)
        wantsLayer = true
        let k = bounds.width / 62
        let b = bounds.insetBy(dx: 8 * k, dy: 8 * k)
        ring.frame = bounds.insetBy(dx: 3 * k, dy: 3 * k)
        ring.type = .conic
        ring.startPoint = CGPoint(x: 0.5, y: 0.5); ring.endPoint = CGPoint(x: 0.5, y: 0)
        ring.colors = [NSColor.systemOrange.cgColor, NSColor.systemPink.cgColor, NSColor.systemYellow.cgColor, NSColor.systemOrange.cgColor]
        ringMask.path = CGPath(ellipseIn: ring.bounds.insetBy(dx: 1.5, dy: 1.5), transform: nil)
        ringMask.fillColor = nil; ringMask.strokeColor = NSColor.black.cgColor; ringMask.lineWidth = max(1.5, 3 * k)
        ring.mask = ringMask
        ring.opacity = 0
        core.frame = b
        core.type = .radial
        core.startPoint = CGPoint(x: 0.35, y: 0.65); core.endPoint = CGPoint(x: 1.1, y: -0.1)
        core.colors = [NSColor(calibratedRed: 1, green: 0.78, blue: 0.55, alpha: 1).cgColor,
                       NSColor(calibratedRed: 0.93, green: 0.42, blue: 0.2, alpha: 1).cgColor,
                       NSColor(calibratedRed: 0.55, green: 0.18, blue: 0.1, alpha: 1).cgColor]
        core.cornerRadius = b.width / 2
        core.shadowColor = NSColor.systemOrange.cgColor; core.shadowRadius = 10 * k; core.shadowOpacity = 0.6; core.shadowOffset = .zero
        layer?.addSublayer(ring); layer?.addSublayer(core)
        set(.idle)
    }
    required init?(coder: NSCoder) { fatalError() }

    func set(_ s: OrbState) {
        core.removeAllAnimations(); ring.removeAllAnimations()
        core.opacity = s == .idle ? 0.75 : 1
        ring.opacity = (s == .thinking || s == .acting) ? 1 : 0
        if s == .listening {
            let p = CABasicAnimation(keyPath: "transform.scale")
            p.fromValue = 0.9; p.toValue = 1.08; p.duration = 0.55; p.autoreverses = true; p.repeatCount = .infinity
            core.add(p, forKey: "pulse")
        }
        if s == .thinking || s == .acting {
            let r = CABasicAnimation(keyPath: "transform.rotation.z")
            r.fromValue = 0; r.toValue = -Double.pi * 2; r.duration = s == .acting ? 0.6 : 1.2; r.repeatCount = .infinity
            ring.add(r, forKey: "spin")
        }
    }

    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    override func mouseDown(with e: NSEvent) { downAt = NSEvent.mouseLocation; dragged = false }
    override func mouseDragged(with e: NSEvent) {
        guard draggable, let d = downAt, let w = window else { return }
        let m = NSEvent.mouseLocation
        if abs(m.x - d.x) + abs(m.y - d.y) > 3 { dragged = true }
        if dragged { w.setFrameOrigin(NSPoint(x: w.frame.origin.x + m.x - d.x, y: w.frame.origin.y + m.y - d.y)); downAt = m }
    }
    override func mouseUp(with e: NSEvent) { if !dragged { onClick() }; downAt = nil }
}

// MARK: - Bulle (réponses, statut, confirmations)

final class Bubble {
    let panel = FloatPanel(NSRect(x: 0, y: 0, width: 380, height: 60))
    private let label = NSTextField(wrappingLabelWithString: "")
    private let ok = NSButton(title: "Valider", target: nil, action: nil)
    private let no = NSButton(title: "Annuler", target: nil, action: nil)
    private var hideWork: DispatchWorkItem?
    private var answer: ((Bool) -> Void)?

    init() {
        let v = NSView(frame: panel.contentRect(forFrameRect: panel.frame))
        panel.contentView = glass(v, radius: 18)
        panel.level = skydiveLevel
        panel.appearance = NSAppearance(named: .darkAqua)
        label.textColor = .white
        label.font = .systemFont(ofSize: 13.5)
        label.maximumNumberOfLines = 8
        v.addSubview(label)
        for (b, sel) in [(ok, #selector(Target.yes)), (no, #selector(Target.no))] {
            b.bezelStyle = .rounded; b.target = Target.shared; b.action = sel; b.isHidden = true
            v.addSubview(b)
        }
        ok.keyEquivalent = "\r"
        Target.shared.cb = { [weak self] v in self?.answer?(v); self?.answer = nil; self?.layoutButtons(false); self?.hide(after: 0.4) }
    }

    final class Target: NSObject {
        static let shared = Target()
        var cb: (Bool) -> Void = { _ in }
        @objc func yes() { cb(true) }
        @objc func no() { cb(false) }
    }

    private func layoutButtons(_ show: Bool) { ok.isHidden = !show; no.isHidden = !show }

    func show(_ text: String, near orb: NSWindow, hideAfter: Double? = nil, buttons: Bool = false) {
        hideWork?.cancel()
        label.stringValue = text
        let w: CGFloat = 420
        let size = label.sizeThatFits(NSSize(width: w - 36, height: 400))
        let h = size.height + 24 + (buttons ? 38 : 0)
        // juste sous la barre, centrée sur elle (comme les notices de Skydive)
        let o = orb.frame
        let sf = orb.screen?.frame ?? NSScreen.main?.frame ?? .zero
        let x = min(max(o.midX - w / 2, sf.minX + 8), sf.maxX - w - 8)
        panel.setFrame(NSRect(x: x, y: o.minY - 8 - h, width: w, height: h), display: true)
        label.frame = NSRect(x: 18, y: buttons ? 48 : 12, width: w - 36, height: size.height)
        layoutButtons(buttons)
        if buttons {
            no.frame = NSRect(x: w - 196, y: 10, width: 88, height: 28)
            ok.frame = NSRect(x: w - 102, y: 10, width: 88, height: 28)
        }
        panel.orderFrontRegardless()
        if let s = hideAfter { hide(after: s) }
    }

    func hide(after s: Double = 0) {
        hideWork?.cancel()
        let w = DispatchWorkItem { [weak self] in self?.panel.orderOut(nil) }
        hideWork = w
        DispatchQueue.main.asyncAfter(deadline: .now() + s, execute: w)
    }

    /// Pause comme Skydive avant une action sensible : boutons Valider / Annuler (60 s max).
    func ask(_ summary: String, near orb: NSWindow) async -> Bool {
        await withCheckedContinuation { (c: CheckedContinuation<Bool, Never>) in
            DispatchQueue.main.async {
                var done = false
                self.answer = { v in if !done { done = true; c.resume(returning: v) } }
                self.show("⚠️ \(summary)\nJe continue ?", near: orb, buttons: true)
                DispatchQueue.main.asyncAfter(deadline: .now() + 60) {
                    if !done { done = true; self.answer = nil; self.layoutButtons(false); self.hide(); c.resume(returning: false) }
                }
            }
        }
    }
}

// MARK: - Barre de commande, au même endroit que celle de Skydive
// Mesuré sur Skydive : capsule de verre de 240 × 36 pt, centrée en haut, 12 pt sous la barre des menus
// (ou sous l'encoche), micro à droite ; s'élargit quand on écrit ; ancrable à gauche, au centre ou à droite.

final class ComposerView: NSView {
    var expanded = false
    var onClick: () -> Void = {}
    var onDragEnd: () -> Void = {}
    private var downAt: NSPoint?
    private var startX: CGFloat = 0
    private var dragged = false

    // au repos, un clic n'importe où sur la capsule l'ouvre (sauf sur les boutons)
    override func hitTest(_ p: NSPoint) -> NSView? {
        let v = super.hitTest(p)
        if expanded || v == nil || v is NSButton || v is OrbView { return v }
        return self
    }
    override func acceptsFirstMouse(for e: NSEvent?) -> Bool { true }
    override func mouseDown(with e: NSEvent) { downAt = NSEvent.mouseLocation; startX = window?.frame.minX ?? 0; dragged = false }
    override func mouseDragged(with e: NSEvent) {
        guard let d = downAt, let w = window else { return }
        let m = NSEvent.mouseLocation
        if abs(m.x - d.x) > 4 { dragged = true }
        if dragged { w.setFrameOrigin(NSPoint(x: startX + m.x - d.x, y: w.frame.minY)) }
    }
    override func mouseUp(with e: NSEvent) {
        if dragged { onDragEnd() } else { onClick() }
        downAt = nil
    }
}

final class InputBar: NSObject, NSTextFieldDelegate {
    static let restW: CGFloat = 240, openW: CGFloat = 480, h: CGFloat = 36, topGap: CGFloat = 12, side: CGFloat = 16
    let panel = FloatPanel(NSRect(x: 0, y: 0, width: restW, height: h))
    let field = NSTextField()
    let orb = OrbView(frame: NSRect(x: 9, y: 7, width: 22, height: 22))
    private let mic = NSButton()
    private let stopB = NSButton()
    private let view = ComposerView(frame: NSRect(x: 0, y: 0, width: restW, height: h))
    private(set) var expanded = false
    private var status: String?
    private var screen: NSScreen?
    var visible: Bool { expanded }
    var onSubmit: (String) -> Void = { _ in }
    var onCancel: () -> Void = {}
    var onActivate: () -> Void = {}
    var onStop: () -> Void = {}
    var busy = false { didSet { refresh() } }
    /// gauche / centre / droite, comme ComposerPlacement.Anchor de Skydive
    var anchor = UserDefaults.standard.string(forKey: "composerAnchor") ?? "center" {
        didSet { UserDefaults.standard.set(anchor, forKey: "composerAnchor"); place(animated: true) }
    }

    override init() {
        super.init()
        panel.level = skydiveLevel
        panel.hasShadow = true
        panel.appearance = NSAppearance(named: .darkAqua)
        panel.contentView = glass(view, radius: Self.h / 2)
        orb.draggable = false
        view.addSubview(orb)
        field.frame = NSRect(x: 38, y: 7, width: Self.restW - 76, height: 22)
        field.autoresizingMask = [.width]
        field.isBezeled = false; field.drawsBackground = false; field.focusRingType = .none
        field.textColor = .white; field.font = .systemFont(ofSize: 15, weight: .medium)
        field.cell?.usesSingleLineMode = true
        field.lineBreakMode = .byTruncatingTail
        field.delegate = self
        view.addSubview(field)
        for (b, sym, sel) in [(mic, "mic", #selector(micTap)), (stopB, "stop.circle.fill", #selector(stopTap))] {
            b.frame = NSRect(x: Self.restW - 34, y: 4, width: 28, height: 28)
            b.autoresizingMask = [.minXMargin]
            b.isBordered = false; b.bezelStyle = .regularSquare
            b.image = NSImage(systemSymbolName: sym, accessibilityDescription: nil)?
                .withSymbolConfiguration(.init(pointSize: 15, weight: .medium))
            b.contentTintColor = NSColor(white: 1, alpha: 0.8)
            b.target = self; b.action = sel
            view.addSubview(b)
        }
        view.onClick = { [weak self] in self?.onActivate() }
        view.onDragEnd = { [weak self] in self?.snap() }
        NotificationCenter.default.addObserver(forName: NSApplication.didChangeScreenParametersNotification, object: nil, queue: .main) { [weak self] _ in
            self?.place(animated: false)
        }
        refresh()
    }

    @objc private func micTap() { onActivate() }
    @objc private func stopTap() { onStop() }

    private func refresh() {
        mic.isHidden = busy
        stopB.isHidden = !busy
        view.expanded = expanded
        field.isEditable = expanded; field.isSelectable = expanded
        let ph = expanded ? "Demande à Claudio…" : (status ?? "Contrôler l'ordinateur")
        let color = (!expanded && status != nil) ? NSColor(white: 1, alpha: 0.92) : NSColor(white: 1, alpha: 0.5)
        field.placeholderAttributedString = NSAttributedString(string: ph, attributes: [
            .foregroundColor: color, .font: NSFont.systemFont(ofSize: 15, weight: .semibold)])
    }

    /// Texte affiché dans la capsule au repos pendant le travail (« Travaille… », « En pause »).
    func setStatus(_ s: String?) { status = s; refresh() }

    /// Écran de la barre : celui de la souris quand on l'ouvre, sinon l'écran principal (celui de la barre des menus).
    private func currentScreen() -> NSScreen {
        screen ?? NSScreen.screens.first ?? NSScreen.main!
    }

    func frame(on s: NSScreen) -> NSRect {
        let w = expanded ? Self.openW : Self.restW
        let sf = s.frame
        let top = max(sf.maxY - s.visibleFrame.maxY, s.safeAreaInsets.top) + Self.topGap
        let x: CGFloat = anchor == "left" ? sf.minX + Self.side
            : anchor == "right" ? sf.maxX - Self.side - w : sf.midX - w / 2
        return NSRect(x: x.rounded(), y: (sf.maxY - top - Self.h).rounded(), width: w, height: Self.h)
    }

    func place(animated: Bool) {
        let f = frame(on: currentScreen())
        if animated {
            NSAnimationContext.runAnimationGroup { c in c.duration = 0.18; panel.animator().setFrame(f, display: true) }
        } else { panel.setFrame(f, display: true) }
        panel.orderFrontRegardless()
    }

    /// Après un glissement, se range sur l'ancre la plus proche (gauche, centre, droite).
    private func snap() {
        let sf = currentScreen().frame, x = panel.frame.midX
        let spots = ["left": sf.minX + sf.width / 6, "center": sf.midX, "right": sf.maxX - sf.width / 6]
        anchor = spots.min { abs($0.value - x) < abs($1.value - x) }!.key
    }

    /// focus: false = on affiche seulement (ce que tu dis pendant que Claudio travaille) sans prendre
    /// le clavier, sinon ses frappes atterriraient dans la barre au lieu de l'app pilotée.
    func show(text: String = "", focus: Bool = true) {
        if !expanded {
            let m = NSEvent.mouseLocation
            screen = NSScreen.screens.first { NSMouseInRect(m, $0.frame, false) } ?? screen
            expanded = true
            refresh()
            place(animated: true)
        }
        field.stringValue = text
        guard focus else { return }
        panel.allowKey = true
        panel.makeKeyAndOrderFront(nil)
        panel.makeFirstResponder(field)
        field.currentEditor()?.selectedRange = NSRange(location: text.utf16.count, length: 0)
    }

    /// Referme la capsule sans la cacher (elle reste en haut, comme celle de Skydive),
    /// et rend le clavier à l'app que tu utilisais.
    func hide() {
        guard expanded else { return }
        expanded = false
        field.stringValue = ""
        if panel.isKeyWindow {
            panel.makeFirstResponder(nil)
            panel.orderOut(nil)   // rend le clavier à l'app que tu utilisais
        }
        panel.allowKey = false
        refresh()
        place(animated: true)
    }

    func control(_ control: NSControl, textView: NSTextView, doCommandBy sel: Selector) -> Bool {
        if sel == #selector(NSResponder.insertNewline(_:)) {
            let t = field.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
            if !t.isEmpty { onSubmit(t) }
            return true
        }
        if sel == #selector(NSResponder.cancelOperation(_:)) { onCancel(); return true }
        return false
    }
}

// MARK: - Annotations à l'écran (cercles, flèches, texte)

final class Annotations: NSView {
    struct Shape { var kind: String; var a: CGPoint; var b: CGPoint; var text: String; var color: NSColor }
    var shapes: [Shape] = []
    let overlay: NSWindow

    init() {
        let f = NSScreen.main?.frame ?? .zero
        overlay = NSWindow(contentRect: f, styleMask: .borderless, backing: .buffered, defer: false)
        super.init(frame: NSRect(origin: .zero, size: f.size))
        overlay.level = .statusBar
        overlay.isOpaque = false; overlay.backgroundColor = .clear
        overlay.ignoresMouseEvents = true
        overlay.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
        overlay.sharingType = .none
        overlay.contentView = self
    }
    required init?(coder: NSCoder) { fatalError() }

    static func color(_ s: String?) -> NSColor {
        ["red": .systemRed, "orange": .systemOrange, "yellow": .systemYellow, "green": .systemGreen,
         "blue": .systemBlue, "white": .white][s ?? ""] ?? .systemOrange
    }

    /// Coordonnées reçues en points écran (origine en haut à gauche).
    func add(kind: String, a: CGPoint, b: CGPoint, text: String, color: NSColor) {
        if kind == "clear" { clear(); return }
        let h = bounds.height
        shapes.append(Shape(kind: kind, a: CGPoint(x: a.x, y: h - a.y), b: CGPoint(x: b.x, y: h - b.y), text: text, color: color))
        overlay.orderFrontRegardless()
        needsDisplay = true
    }
    func clear() { shapes = []; needsDisplay = true; overlay.orderOut(nil) }

    override func draw(_ r: NSRect) {
        for s in shapes {
            s.color.setStroke(); s.color.setFill()
            switch s.kind {
            case "circle":
                let rect = NSRect(x: min(s.a.x, s.b.x) - 8, y: min(s.a.y, s.b.y) - 8,
                                  width: abs(s.b.x - s.a.x) + 16, height: abs(s.b.y - s.a.y) + 16)
                let p = NSBezierPath(ovalIn: rect); p.lineWidth = 4; p.stroke()
            case "arrow":
                let p = NSBezierPath(); p.lineWidth = 4; p.lineCapStyle = .round
                p.move(to: s.a); p.line(to: s.b)
                let ang = atan2(s.b.y - s.a.y, s.b.x - s.a.x)
                for d in [CGFloat.pi * 0.82, -CGFloat.pi * 0.82] {
                    p.move(to: s.b); p.line(to: CGPoint(x: s.b.x + 18 * cos(ang + d), y: s.b.y + 18 * sin(ang + d)))
                }
                p.stroke()
            default: break
            }
            if !s.text.isEmpty {
                let at: [NSAttributedString.Key: Any] = [.font: NSFont.systemFont(ofSize: 17, weight: .semibold), .foregroundColor: NSColor.white]
                let str = NSAttributedString(string: s.text, attributes: at)
                let sz = str.size()
                let anchor = s.kind == "circle" ? CGPoint(x: max(s.a.x, s.b.x) + 14, y: max(s.a.y, s.b.y)) :
                             s.kind == "arrow" ? s.a : s.b
                let box = NSRect(x: anchor.x, y: anchor.y - sz.height / 2 - 4, width: sz.width + 16, height: sz.height + 8)
                s.color.withAlphaComponent(0.92).setFill()
                NSBezierPath(roundedRect: box, xRadius: 7, yRadius: 7).fill()
                str.draw(at: CGPoint(x: box.minX + 8, y: box.minY + 4))
            }
        }
    }
}
