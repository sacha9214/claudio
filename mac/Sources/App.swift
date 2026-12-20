import AppKit
import AVFoundation
import Carbon.HIToolbox
import ServiceManagement

@main
struct Main {
    static func main() {
        let args = CommandLine.arguments
        if args.contains("--selftest") { exit(SelfTest.run() ? 0 : 1) }
        let app = NSApplication.shared
        let d = AppDelegate()
        app.delegate = d
        app.setActivationPolicy(.accessory)
        app.run()
    }
}

// MARK: - Raccourci global ⌥Espace (Carbon : pas besoin d'autorisation)

enum HotKey {
    static var handler: () -> Void = {}
    static var stopHandler: () -> Void = {}
    private static var ref: EventHotKeyRef?
    private static var stopRef: EventHotKeyRef?
    static func register() {
        var spec = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
        InstallEventHandler(GetApplicationEventTarget(), { _, ev, _ in
            var id = EventHotKeyID()
            GetEventParameter(ev, EventParamName(kEventParamDirectObject), EventParamType(typeEventHotKeyID), nil,
                              MemoryLayout<EventHotKeyID>.size, nil, &id)
            if id.id == 2 { HotKey.stopHandler() } else { HotKey.handler() }
            return noErr
        }, 1, &spec, nil, nil)
        RegisterEventHotKey(UInt32(kVK_Space), UInt32(optionKey), EventHotKeyID(signature: OSType(0x434C_4449), id: 1),
                            GetApplicationEventTarget(), 0, &ref)
    }
    /// ⌘⇧. arrête, comme dans Skydive — réservé seulement pendant le travail (le Finder s'en sert sinon).
    static func stopShortcut(_ on: Bool) {
        if on, stopRef == nil {
            RegisterEventHotKey(UInt32(kVK_ANSI_Period), UInt32(cmdKey | shiftKey), EventHotKeyID(signature: OSType(0x434C_4449), id: 2),
                                GetApplicationEventTarget(), 0, &stopRef)
        } else if !on, let r = stopRef { UnregisterEventHotKey(r); stopRef = nil }
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    let agent = Agent()
    let voice = Voice()
    let bubble = Bubble()
    let input = InputBar()
    let annotations = Annotations()
    var orbPanel: FloatPanel!
    var orb: OrbView!
    var statusItem: NSStatusItem!
    var session = false            // écoute continue (comme Skydive, jusqu'à ce que tu arrêtes)
    var speak = UserDefaults.standard.bool(forKey: "speak")
    var lastEsc = 0.0
    var takeoverDist: CGFloat = 0
    var takeoverLast: NSPoint?
    var currentTask: Task<Void, Never>?
    let synth = AVSpeechSynthesizer()
    var bench: Bench?
    var simulatedVoice = false   // test --say : pas de vrai micro

    func applicationDidFinishLaunching(_ n: Notification) {
        agent.mode = Mode(rawValue: UserDefaults.standard.string(forKey: "mode") ?? "") ?? .eclairPlus
        Apps.watchBrowsers()
        WebAX.watch()
        Control.glide = UserDefaults.standard.object(forKey: "glide") as? Double ?? 0
        buildOrb()
        buildMenu()
        wire()
        HotKey.handler = { [weak self] in DispatchQueue.main.async { self?.hotkey() } }
        HotKey.stopHandler = { [weak self] in DispatchQueue.main.async { self?.stopAgent(); self?.endSession() } }
        HotKey.register()
        monitors()

        // Fenêtres de Claudio exclues de ce que voit le modèle
        let cap = Capture.shared
        cap.excludedWindowIDs = Set([orbPanel, bubble.panel, input.panel, annotations.overlay]
            .map { CGWindowID($0.windowNumber) })
        cap.maxEdge = agent.mode.maxEdge
        input.place(animated: false)
        // --capturable : rend la barre et la bulle visibles dans les captures (vérification visuelle uniquement)
        if CommandLine.arguments.contains("--capturable") { input.panel.sharingType = .readOnly; bubble.panel.sharingType = .readOnly }

        // On ne demande une autorisation que si elle manque vraiment (sinon : aucune fenêtre au lancement)
        let trusted = AXIsProcessTrusted()
        if !trusted { _ = AXIsProcessTrustedWithOptions([kAXTrustedCheckOptionPrompt.takeUnretainedValue(): true] as CFDictionary) }
        let screenOK = CGPreflightScreenCaptureAccess()
        if !screenOK { CGRequestScreenCaptureAccess() }
        Task {
            var captureOK = true
            do { try await cap.start() } catch { captureOK = false; Log.w("capture : \(error)") }
            Log.i("lancement : accessibilité=\(trusted) écran=\(screenOK) capture=\(captureOK)")
            // Bug corrigé : on testait « a-t-on déjà reçu une image ? » juste après le démarrage. macOS n'envoie
            // une image que quand l'écran change : sur un écran immobile, ça affichait à tort « autorise… ».
            var msg: String? = nil
            if !trusted { msg = "Autorise Claudio dans Réglages › Confidentialité › Accessibilité, puis relance-le." }
            else if !screenOK && !captureOK { msg = "Autorise Claudio dans « Enregistrement de l'écran », puis relance-le." }
            else if !Auth.available { msg = "Ajoute tes identifiants Claude API (voir le menu ✦ › Identifiants)." }
            if let msg { await MainActor.run { self.bubble.show(msg, near: self.orbPanel, hideAfter: 8) } }
            if Auth.available { agent.prewarm() }
            let args = CommandLine.arguments
            if args.contains("--bench-local") { await MainActor.run { self.benchLocal() } }
            if args.contains("--bench") { await MainActor.run { self.benchClaude() } }
            if let i = args.firstIndex(of: "--press"), i + 1 < args.count {
                try? await Task.sleep(nanoseconds: 1_000_000_000)
                let r = await Task.detached { do { return try AXAct.press(args[i + 1]) } catch { return "échec : \(error)" } }.value
                Log.i("test press « \(args[i + 1]) » : \(r)")
            }
            if args.contains("--dump-ui") {
                try? await Task.sleep(nanoseconds: 1_000_000_000)
                let t0 = CFAbsoluteTimeGetCurrent(); let d = AXTree.dump()
                Log.i(String(format: "read_ui %.0f ms (image %dx%d, échelle %.3f)\n", (CFAbsoluteTimeGetCurrent() - t0) * 1000,
                             Capture.shared.imgW, Capture.shared.imgH, Capture.shared.scale) + d)
            }
            // --simulate-user S : à S s, simule l'utilisateur qui bouge la souris pendant 1,5 s (test de la pause)
            if let i = args.firstIndex(of: "--simulate-user"), i + 1 < args.count, let at = Double(args[i + 1]) {
                Task.detached { [agent = self.agent] in
                    try? await Task.sleep(nanoseconds: UInt64(at * 1e9))
                    Log.i("test : simulation d'une reprise en main")
                    for _ in 0..<15 { agent.userActivity(); try? await Task.sleep(nanoseconds: 100_000_000) }
                }
            }
            // --say "texte@secondes" : simule ce que tu dirais au micro, à ce moment-là (test de la parole en continu)
            let says = args.indices.filter { args[$0] == "--say" && $0 + 1 < args.count }.map { args[$0 + 1] }
            if !says.isEmpty {
                await MainActor.run { self.session = true; self.simulatedVoice = true; self.annotations.clear() }
                let t0 = CFAbsoluteTimeGetCurrent()
                for s in says {
                    let parts = s.components(separatedBy: "@")
                    let at = Double(parts.last ?? "") ?? 0
                    let text = parts.dropLast().joined(separator: "@")
                    let wait = at - (CFAbsoluteTimeGetCurrent() - t0)
                    if wait > 0 { try? await Task.sleep(nanoseconds: UInt64(wait * 1e9)) }
                    // les mots arrivent un par un comme avec la vraie dictée
                    var acc = ""
                    for w in text.split(separator: " ") {
                        acc += (acc.isEmpty ? "" : " ") + w
                        let a = acc
                        await MainActor.run { self.voice.simulate(a) }
                        try? await Task.sleep(nanoseconds: 180_000_000)
                    }
                    Log.i("test : dit « \(text) »")
                }
            }
            // --task "A" --task "B" … : demandes enchaînées (la 2e fait suite à la 1re)
            let tasks = args.indices.filter { args[$0] == "--task" && $0 + 1 < args.count }.map { args[$0 + 1] }
            for t in tasks {
                try? await Task.sleep(nanoseconds: 1_500_000_000)
                await MainActor.run { self.submit(t, speechStart: nil) }
                try? await Task.sleep(nanoseconds: 500_000_000)
                while self.agent.busy { try? await Task.sleep(nanoseconds: 100_000_000) }
            }
        }
    }

    // MARK: UI

    /// Plus d'orbe en bas à droite : comme Skydive, tout passe par la barre en haut au centre.
    func buildOrb() {
        orbPanel = input.panel
        orb = input.orb
        orb.onClick = { [weak self] in self?.orbClicked() }
        input.onActivate = { [weak self] in self?.hotkey() }
        input.onStop = { [weak self] in self?.stopAgent(); self?.endSession() }
    }

    func buildMenu() {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        statusItem.button?.title = "✦"
        let m = NSMenu()
        m.addItem(item("Parler à Claudio  (⌥Espace)", #selector(menuTalk)))
        m.addItem(item("Arrêter  (⌘⇧. ou Échap ×2)", #selector(menuStop)))
        let pos = NSMenu()
        for (t, v) in [("À gauche", "left"), ("Au centre", "center"), ("À droite", "right")] {
            let it = item(t, #selector(pickAnchor(_:))); it.representedObject = v
            it.state = v == input.anchor ? .on : .off; pos.addItem(it)
        }
        let pi = NSMenuItem(title: "Position de la barre", action: nil, keyEquivalent: ""); pi.submenu = pos; m.addItem(pi)
        m.addItem(.separator())
        let modes = NSMenu()
        for md in Mode.allCases {
            let it = item(md.title, #selector(pickMode(_:))); it.representedObject = md.rawValue
            it.state = md == agent.mode ? .on : .off; modes.addItem(it)
        }
        let mi = NSMenuItem(title: "Mode", action: nil, keyEquivalent: ""); mi.submenu = modes; m.addItem(mi)
        let cur = NSMenu()
        for (t, v) in [("Instantané (le plus rapide)", 0.0), ("Rapide", 0.08), ("Facile à suivre", 0.3)] {
            let it = item(t, #selector(pickGlide(_:))); it.representedObject = v
            it.state = v == Control.glide ? .on : .off; cur.addItem(it)
        }
        let ci = NSMenuItem(title: "Vitesse du curseur", action: nil, keyEquivalent: ""); ci.submenu = cur; m.addItem(ci)
        let sp = item("Lire les réponses à voix haute", #selector(toggleSpeak(_:))); sp.state = speak ? .on : .off; m.addItem(sp)
        m.addItem(item("Nouvelle conversation", #selector(newConvo)))
        m.addItem(item("Voir la mémoire…", #selector(openMemory)))
        m.addItem(item("Effacer la mémoire", #selector(clearMemory)))
        let li = item("Lancer au démarrage du Mac", #selector(toggleLogin(_:)))
        li.state = SMAppService.mainApp.status == .enabled ? .on : .off; m.addItem(li)
        m.addItem(.separator())
        m.addItem(item("Benchmark de réaction (Claude)", #selector(benchClaude)))
        m.addItem(item("Benchmark plancher (sans IA)", #selector(benchLocal)))
        m.addItem(item("Ouvrir le journal", #selector(openLog)))
        m.addItem(item("Identifiants Claude API…", #selector(openCreds)))
        m.addItem(.separator())
        m.addItem(item("Quitter Claudio", #selector(NSApplication.terminate(_:))))
        statusItem.menu = m
    }

    func item(_ t: String, _ s: Selector) -> NSMenuItem {
        let i = NSMenuItem(title: t, action: s, keyEquivalent: ""); i.target = self; return i
    }

    func wire() {
        agent.onStatus = { [weak self] s in
            DispatchQueue.main.async {
                guard let self else { return }
                // comme Skydive : pas de commentaire action par action, juste l'orbe qui travaille
                self.orb.set(s == "réfléchit…" ? .thinking : .acting)
                if !self.input.busy { self.input.busy = true; HotKey.stopShortcut(true) }
                if !self.agent.paused { self.input.setStatus("Travaille…") }
                self.bubble.hide()
            }
        }
        agent.onPause = { [weak self] on in
            DispatchQueue.main.async {
                guard let self else { return }
                if on {
                    Log.i("pause : l'utilisateur utilise la souris ou le clavier")
                    self.orb.set(.listening)
                    self.input.setStatus("En pause")
                    self.bubble.show("En pause — je reprends dès que tu lâches la souris (Échap ×2 pour arrêter).", near: self.orbPanel)
                } else { self.bubble.hide(); self.orb.set(.acting); self.input.setStatus("Travaille…") }
            }
        }
        agent.confirm = { [weak self] summary in
            guard let self else { return false }
            return await self.bubble.ask(summary, near: self.orbPanel)
        }
        agent.annotate = { [weak self] a in
            guard let self else { return }
            let cap = Capture.shared
            func pt(_ k: String) -> CGPoint? {
                guard let v = (a[k] as? [Any])?.compactMap({ ($0 as? NSNumber)?.doubleValue }), v.count >= 2 else { return nil }
                return cap.toPoints(v)
            }
            let kind = a["shape"] as? String ?? "text"
            var p1 = pt("coordinate") ?? .zero, p2 = p1
            if kind == "circle", let r = (a["region"] as? [Any])?.compactMap({ ($0 as? NSNumber)?.doubleValue }), r.count == 4 {
                p1 = cap.toPoints([r[0], r[1]]); p2 = cap.toPoints([r[2], r[3]])
            }
            if kind == "arrow" { p1 = pt("start") ?? p1 }
            self.annotations.add(kind: kind, a: p1, b: p2, text: a["text"] as? String ?? "", color: Annotations.color(a["color"] as? String))
        }
        voice.onPartial = { [weak self] t in
            guard let self else { return }
            // Comme Skydive : Claudio continue d'agir pendant que tu parles. Il ne se met en attente
            // que si tu le corriges (« non », « attends »…), le temps de finir ta phrase.
            if self.agent.busy, Self.isCorrection(t) { self.agent.hold = true }
            self.input.show(text: t, focus: self.input.panel.isKeyWindow)
        }
        voice.onSpeechBegan = { [weak self] in if Auth.available, self?.agent.busy == false { self?.agent.prewarm() } }
        voice.onFinal = { [weak self] t, start in self?.submit(t, speechStart: start) }
        input.onSubmit = { [weak self] t in self?.voice.stop(); self?.submit(t, speechStart: nil) }
        input.onCancel = { [weak self] in self?.endSession() }
    }

    // MARK: flux

    func hotkey() {
        if session || input.visible { endSession(); return }
        startSession()
    }

    func orbClicked() {
        if agent.busy { stopAgent(); return }
        hotkey()
    }

    static func isCorrection(_ t: String) -> Bool {
        let l = t.lowercased().trimmingCharacters(in: .whitespacesAndNewlines.union(.punctuationCharacters))
        return ["non", "attends", "attend", "stop", "arrête", "pas ça", "plutôt", "en fait", "annule"].contains { l.hasPrefix($0) }
    }
    static func norm(_ t: String) -> String {
        t.lowercased().replacingOccurrences(of: "’", with: "'")
            .components(separatedBy: CharacterSet(charactersIn: ",.!?;:…")).joined()
            .split(separator: " ").joined(separator: " ")
    }
    static func isBye(_ t: String) -> Bool {
        let l = norm(t)
        return ["ciao", "allez ciao", "au revoir", "à plus", "a plus", "bye", "salut", "c'est tout", "merci c'est tout",
                "merci c'est bon", "c'est bon merci", "bonne nuit", "tchao"].contains(l)
    }
    static func isStop(_ t: String) -> Bool {
        let l = norm(t)
        return ["stop", "arrête", "arrête-toi", "arrête tout", "stoppe", "annule", "annule tout"].contains(l)
    }

    func startSession() {
        session = true
        annotations.clear()
        if Auth.available, !agent.busy { agent.prewarm() }   // cache chaud pendant que tu parles ou tapes
        input.show(focus: !agent.busy)
        listen()
    }

    func listen() {
        guard session, !voice.listening, !simulatedVoice else { return }
        Voice.authorize { [weak self] ok in
            guard let self, self.session, !self.voice.listening else { return }
            if !ok { self.bubble.show("Micro ou dictée refusés : écris ta demande.", near: self.orbPanel, hideAfter: 4); return }
            do { try self.voice.start(); if !self.agent.busy { self.orb.set(.listening) } }
            catch { self.bubble.show("Micro indisponible : \(error)", near: self.orbPanel, hideAfter: 4) }
        }
    }

    func endSession() {
        session = false
        voice.stop()
        input.hide()
        if !agent.busy { orb.set(.idle) }
    }

    /// Le micro n'est plus coupé : tu peux continuer à parler pendant que Claudio agit.
    func submit(_ text: String, speechStart: Double?) {
        input.hide()
        if Self.isStop(text) { if agent.busy { stopAgent() }; return }
        if Self.isBye(text) { if agent.busy { stopAgent() }; endSession(); bubble.show("À plus !", near: orbPanel, hideAfter: 2); return }
        if agent.busy, !agent.stop {
            // comme Skydive : la suite de ce que tu dis s'ajoute à la tâche en cours, sans repartir de zéro
            Log.i("dit pendant le travail : \(text)")
            agent.steer(text)
            return
        }
        let prev = currentTask
        currentTask = Task { [weak self] in
            guard let self else { return }
            await prev?.value
            let msg = await self.agent.run(text, speechStart: speechStart)
            Log.i("« \(text) » → \(msg)")
            // ce que tu as dit juste au moment où il finissait : on l'enchaîne aussitôt (même conversation)
            let left = self.agent.stop ? [] : self.agent.takeSteering()
            if !left.isEmpty {
                await MainActor.run {
                    Log.i("enchaîne : \(left.joined(separator: " / "))")
                    self.submit(left.joined(separator: ". "), speechStart: nil)
                }
                return
            }
            await MainActor.run {
                self.input.busy = false
                self.input.setStatus(nil)
                HotKey.stopShortcut(false)
                self.orb.set(self.session ? .listening : .idle)
                self.bubble.show(msg, near: self.orbPanel, hideAfter: max(4, Double(msg.count) / 18))
                if self.speak { self.synth.speak(AVSpeechUtterance(string: msg)) }
                if self.session { self.listen() }   // ne relance l'écoute que si elle s'était arrêtée
            }
        }
    }

    func stopAgent() {
        Log.i("arrêt demandé (Échap ou menu)")
        agent.stop = true
        bubble.show("Arrêt…", near: orbPanel, hideAfter: 1.5)
    }

    // MARK: surveillance clavier/souris (Échap ×2, reprise de la main)

    func monitors() {
        NSEvent.addGlobalMonitorForEvents(matching: [.keyDown]) { [weak self] e in self?.key(e) }
        NSEvent.addLocalMonitorForEvents(matching: [.keyDown]) { [weak self] e in self?.key(e); return e }
        NSEvent.addGlobalMonitorForEvents(matching: [.mouseMoved, .leftMouseDown, .rightMouseDown, .leftMouseDragged, .scrollWheel]) { [weak self] e in
            guard let self, self.agent.busy else { return }
            if e.cgEvent?.getIntegerValueField(.eventSourceUserData) == Control.magic { return }
            if self.agent.paused { self.agent.userActivity(); return }   // tant que tu bouges, la pause continue
            if e.type != .mouseMoved { self.takeover(); return }
            let m = NSEvent.mouseLocation
            if let l = self.takeoverLast { self.takeoverDist += hypot(m.x - l.x, m.y - l.y) }
            self.takeoverLast = m
            if self.takeoverDist > 60 { self.takeover() }
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.4) { self.takeoverDist = 0; self.takeoverLast = nil }
        }
    }

    func key(_ e: NSEvent) {
        if e.cgEvent?.getIntegerValueField(.eventSourceUserData) == Control.magic { return }
        guard e.keyCode == UInt16(kVK_Escape) else {
            if agent.busy, !input.visible, bench == nil { takeover() }
            return
        }
        let now = CFAbsoluteTimeGetCurrent()
        if now - lastEsc < 1.0, agent.busy || session { stopAgent(); endSession() }
        lastEsc = now
    }

    /// Comme Skydive : on ne s'arrête pas, on se met en pause et on reprend quand tu lâches la souris.
    /// (Échap deux fois arrête pour de bon.)
    func takeover() {
        guard agent.busy, !agent.stop else { return }
        agent.userActivity()
    }

    // MARK: menu

    @objc func menuTalk() { startSession() }
    @objc func pickAnchor(_ s: NSMenuItem) {
        guard let v = s.representedObject as? String else { return }
        input.anchor = v
        s.menu?.items.forEach { $0.state = ($0.representedObject as? String) == v ? .on : .off }
    }
    @objc func menuStop() { stopAgent(); endSession() }
    @objc func pickMode(_ s: NSMenuItem) {
        guard let raw = s.representedObject as? String, let md = Mode(rawValue: raw) else { return }
        agent.mode = md; UserDefaults.standard.set(raw, forKey: "mode")
        s.menu?.items.forEach { $0.state = $0 == s ? .on : .off }
        Task { Capture.shared.maxEdge = md.maxEdge; try? await Capture.shared.start(); if Auth.available { agent.prewarm() } }
    }
    @objc func pickGlide(_ s: NSMenuItem) {
        Control.glide = s.representedObject as? Double ?? 0; UserDefaults.standard.set(Control.glide, forKey: "glide")
        s.menu?.items.forEach { $0.state = $0 == s ? .on : .off }
    }
    @objc func toggleSpeak(_ s: NSMenuItem) { speak.toggle(); s.state = speak ? .on : .off; UserDefaults.standard.set(speak, forKey: "speak") }
    @objc func newConvo() { agent.forget() }
    @objc func openMemory() {
        if !FileManager.default.fileExists(atPath: Memory.url.path) { try? "".write(to: Memory.url, atomically: true, encoding: .utf8) }
        NSWorkspace.shared.open(Memory.url)
    }
    @objc func clearMemory() {
        let a = NSAlert(); a.messageText = "Effacer la mémoire de Claudio ?"
        a.informativeText = "Tous les faits retenus seront supprimés."
        a.addButton(withTitle: "Effacer"); a.addButton(withTitle: "Annuler")
        if a.runModal() == .alertFirstButtonReturn { Memory.clear(); agent.forget() }
    }
    @objc func toggleLogin(_ s: NSMenuItem) {
        do {
            if SMAppService.mainApp.status == .enabled { try SMAppService.mainApp.unregister() }
            else { try SMAppService.mainApp.register() }
        } catch { Log.i("démarrage auto : \(error)") }
        s.state = SMAppService.mainApp.status == .enabled ? .on : .off
    }
    @objc func openLog() { NSWorkspace.shared.open(Log.url) }
    @objc func openCreds() {
        let dir = Auth.keyFile.deletingLastPathComponent()
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        NSWorkspace.shared.open(dir)
        bubble.show("Option 1 : « ant auth login » dans le Terminal.\nOption 2 : crée le fichier api_key dans ce dossier avec ta clé.",
                    near: orbPanel, hideAfter: 10)
    }

    @objc func benchLocal() {
        let b = Bench(goal: 15); bench = b
        b.runLocal { [weak self] r in DispatchQueue.main.async { self?.benchDone(r) } }
    }

    @objc func benchClaude() {
        guard Auth.available else { bubble.show("Il faut d'abord des identifiants Claude API.", near: orbPanel, hideAfter: 4); return }
        let b = Bench(goal: 10); bench = b
        b.view.onDone = { [weak self] hits, total in
            guard let self else { return }
            self.agent.stop = true
            let r = Bench.report(label: "Claudio \(self.agent.mode.title)", hits: hits, total: total, metrics: self.agent.metrics)
            DispatchQueue.main.async { self.benchDone(r) }
        }
        b.open()
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { [weak self] in self?.submit("Dans la fenêtre « Claudio — test de réaction », clique au centre de la cible rose « CLIQUE » dès qu'elle apparaît. Elle se déplace après chaque clic : recommence jusqu'à 10/10, le plus vite possible, sans rien dire.",
               speechStart: nil) }
    }

    func benchDone(_ r: String) {
        bubble.show(r, near: orbPanel, hideAfter: 25)
        print(r)
        if CommandLine.arguments.contains("--bench-local") || CommandLine.arguments.contains("--bench") {
            DispatchQueue.main.asyncAfter(deadline: .now() + 1) { self.bench?.window.close() }
        }
    }
}
