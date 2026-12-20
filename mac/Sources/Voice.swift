import AVFoundation
import Speech

/// Reconnaissance vocale sur l'appareil (gratuite, pas de réseau), en continu, comme Skydive :
/// le micro reste ouvert pendant que Claudio travaille, et chaque bout de phrase part dès une
/// courte pause (`silence`), sans attendre que tu aies fini de tout dire.
final class Voice {
    private var recognizer: SFSpeechRecognizer?

    /// Langues proposées dans le menu ✦ › Voice Language.
    static let languages: [(String, String)] = [("English (US)", "en-US"), ("English (UK)", "en-GB"), ("Français", "fr-FR"),
        ("Español", "es-ES"), ("Deutsch", "de-DE"), ("Italiano", "it-IT"), ("Português", "pt-BR"), ("Nederlands", "nl-NL")]
    /// Langue de la reconnaissance : le choix du menu, sinon la langue du Mac si elle est reconnue, sinon l'anglais.
    static var language: String {
        get {
            if let l = UserDefaults.standard.string(forKey: "voiceLang") { return l }
            let ok = Set(SFSpeechRecognizer.supportedLocales().map { $0.identifier.replacingOccurrences(of: "_", with: "-") })
            return Locale.preferredLanguages.first { ok.contains($0) } ?? "en-US"
        }
        set { UserDefaults.standard.set(newValue, forKey: "voiceLang") }
    }
    private let engine = AVAudioEngine()
    private let reqLock = NSLock()
    private var request: SFSpeechAudioBufferRecognitionRequest?
    private var task: SFSpeechRecognitionTask?
    private var gen = 0
    private var endTimer: Timer?
    private var lastText = ""
    var silence: TimeInterval = 0.65
    private(set) var listening = false
    private(set) var speechStart: Double?

    var onPartial: (String) -> Void = { _ in }
    /// Un bout de consigne terminé (après une courte pause). L'écoute continue.
    var onFinal: (String, Double?) -> Void = { _, _ in }
    var onSpeechBegan: () -> Void = {}

    static func authorize(_ done: @escaping (Bool) -> Void) {
        SFSpeechRecognizer.requestAuthorization { s in
            AVCaptureDevice.requestAccess(for: .audio) { mic in
                DispatchQueue.main.async { done(s == .authorized && mic) }
            }
        }
    }

    func start() throws {
        stop()
        if recognizer?.locale.identifier.replacingOccurrences(of: "_", with: "-") != Voice.language {
            recognizer = SFSpeechRecognizer(locale: Locale(identifier: Voice.language))
        }
        guard let recognizer, recognizer.isAvailable else { throw CError.msg("speech recognition unavailable for \(Voice.language)") }
        let input = engine.inputNode
        let fmt = input.outputFormat(forBus: 0)
        input.removeTap(onBus: 0)
        input.installTap(onBus: 0, bufferSize: 1024, format: fmt) { [weak self] buf, _ in
            guard let self else { return }
            self.reqLock.withLock { self.request }?.append(buf)
        }
        engine.prepare()
        try engine.start()
        listening = true
        newRequest()
    }

    /// Nouvelle requête de reconnaissance sans couper le micro : le texte repart de zéro
    /// (le bout déjà envoyé n'est pas renvoyé) et on contourne la limite d'une minute par requête.
    private func newRequest() {
        guard let recognizer else { return }
        let old = reqLock.withLock { request }, oldTask = task
        let r = SFSpeechAudioBufferRecognitionRequest()
        r.shouldReportPartialResults = true
        r.addsPunctuation = true
        if recognizer.supportsOnDeviceRecognition { r.requiresOnDeviceRecognition = true }
        reqLock.withLock { request = r }
        lastText = ""; speechStart = nil
        gen += 1
        let g = gen
        task = recognizer.recognitionTask(with: r) { [weak self] res, err in
            let t = res?.bestTranscription.formattedString
            let final = res?.isFinal ?? false
            DispatchQueue.main.async {
                guard let self, g == self.gen, self.listening else { return }
                if let t { self.got(t, final: final) }
                else if err != nil {   // silence trop long, erreur passagère : on relance l'écoute
                    DispatchQueue.main.asyncAfter(deadline: .now() + 0.3) { if g == self.gen, self.listening { self.newRequest() } }
                }
            }
        }
        old?.endAudio(); oldTask?.cancel()
    }

    private func got(_ t: String, final: Bool) {
        if speechStart == nil, !t.isEmpty { speechStart = CFAbsoluteTimeGetCurrent(); onSpeechBegan() }
        lastText = t
        onPartial(t)
        endTimer?.invalidate()
        if final { segment(); return }
        endTimer = Timer.scheduledTimer(withTimeInterval: Voice.pause(after: t, base: silence), repeats: false) { [weak self] _ in self?.segment() }
    }

    /// Envoie le bout de phrase terminé et continue d'écouter.
    private func segment() {
        endTimer?.invalidate(); endTimer = nil
        let t = lastText.trimmingCharacters(in: .whitespacesAndNewlines)
        let s = speechStart
        if listening { newRequest() }
        if !t.isEmpty { onFinal(t, s) }
    }

    func finish() { segment() }

    /// Comme la détection « sémantique » de fin de phrase : une phrase qui finit sur un verbe sans complément,
    /// un article ou une préposition (« Ouvre », « va sur », « un… ») n'est pas finie → on attend plus longtemps.
    static let openEnds: Set<String> = ["ouvre", "ouvrir", "va", "vas", "aller", "allez", "sur", "dans", "de", "du", "des", "le", "la", "les",
        "l", "un", "une", "et", "puis", "ou", "à", "au", "aux", "en", "pour", "avec", "sans", "par", "clique", "cliquer", "tape", "taper",
        "écris", "écrire", "cherche", "chercher", "mets", "mettre", "lance", "lancer", "fais", "faire", "appuie", "sélectionne", "ferme",
        "fermer", "envoie", "envoyer", "mon", "ma", "mes", "ton", "ta", "tes", "son", "sa", "ses", "ce", "cette", "ces", "qui", "que",
        "quoi", "je", "tu", "il", "elle", "on", "veux", "voudrais", "peux", "dis", "montre", "regarde", "joue", "mais", "alors", "euh",
        "genre", "après", "ensuite", "d", "j", "qu", "the", "a", "an", "to", "open", "go", "type", "click", "and", "then", "of", "in", "on",
        "for", "with", "my", "your", "this", "that", "search", "find", "show", "put", "write", "send", "play", "um", "uh", "so", "but", "i", "want"]
    static func pause(after t: String, base: TimeInterval) -> TimeInterval {
        let words = t.lowercased().split { !$0.isLetter && $0 != "'" && $0 != "’" }.map(String.init)
        guard let last = words.last else { return base }
        let tail = last.split { $0 == "'" || $0 == "’" }.last.map(String.init) ?? last
        if openEnds.contains(last) || openEnds.contains(tail) { return 1.6 }
        if words.count <= 2 { return 1.1 }
        return base
    }

    /// Pour les tests : fait comme si cette phrase venait d'être dite.
    func simulate(_ t: String) { got(t, final: false) }

    func stop() {
        endTimer?.invalidate(); endTimer = nil
        gen += 1
        if engine.isRunning { engine.stop() }
        engine.inputNode.removeTap(onBus: 0)
        reqLock.withLock { request }?.endAudio()
        reqLock.withLock { request = nil }
        task?.cancel(); task = nil
        listening = false
    }
}
