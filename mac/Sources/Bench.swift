import AppKit

/// Test de réaction façon Human Benchmark : une cible apparaît à un endroit au hasard,
/// on mesure apparition -> clic reçu (= « perception → clic », la métrique des 17x/26x de Skydive).
final class BenchView: NSView {
    static let targetColor = NSColor(srgbRed: 1, green: 0.18, blue: 0.58, alpha: 1)   // #FF2D94
    var target = NSRect.zero
    var shownAt: CFTimeInterval = 0
    var hits: [Double] = []
    var misses = 0
    var goal = 10
    var started: CFTimeInterval = 0
    var onDone: ([Double], Double) -> Void = { _, _ in }

    override var isFlipped: Bool { false }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    func next() {
        let r: CGFloat = 46
        let b = bounds.insetBy(dx: r + 10, dy: r + 10)
        let pad: CGFloat = 50
        let x = CGFloat.random(in: b.minX...b.maxX), y = CGFloat.random(in: b.minY...(b.maxY - pad))
        target = NSRect(x: x - r, y: y - r, width: r * 2, height: r * 2)
        needsDisplay = true
        displayIfNeeded()
        shownAt = CACurrentMediaTime()
        if started == 0 { started = shownAt }
    }

    override func mouseDown(with e: NSEvent) {
        let p = convert(e.locationInWindow, from: nil)
        guard hits.count < goal else { return }
        if target.insetBy(dx: -6, dy: -6).contains(p) {
            hits.append((CACurrentMediaTime() - shownAt) * 1000)
            if hits.count == goal {
                target = .zero; needsDisplay = true
                onDone(hits, CACurrentMediaTime() - started)
            } else { next() }
        } else { misses += 1; needsDisplay = true }
    }

    override func draw(_ r: NSRect) {
        NSColor(calibratedWhite: 0.08, alpha: 1).setFill(); bounds.fill()
        let at: [NSAttributedString.Key: Any] = [.font: NSFont.monospacedDigitSystemFont(ofSize: 18, weight: .semibold),
                                                 .foregroundColor: NSColor.white]
        NSAttributedString(string: "Test de réaction Claudio — cible \(min(hits.count + 1, goal))/\(goal)  ·  ratés \(misses)",
                           attributes: at).draw(at: CGPoint(x: 20, y: bounds.maxY - 34))
        guard target != .zero else { return }
        BenchView.targetColor.setFill()
        NSBezierPath(ovalIn: target).fill()
        let t = NSAttributedString(string: "CLIQUE", attributes: [.font: NSFont.systemFont(ofSize: 14, weight: .heavy),
                                                                   .foregroundColor: NSColor.white])
        t.draw(at: CGPoint(x: target.midX - t.size().width / 2, y: target.midY - t.size().height / 2))
    }
}

final class Bench {
    let window: NSWindow
    let view: BenchView

    init(goal: Int = 10) {
        let sf = NSScreen.main?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1400, height: 900)
        let rect = NSRect(x: sf.midX - 450, y: sf.midY - 300, width: 900, height: 600)
        window = NSWindow(contentRect: rect, styleMask: [.titled, .closable], backing: .buffered, defer: false)
        window.title = "Claudio — test de réaction"
        window.level = .floating
        window.isReleasedWhenClosed = false
        view = BenchView(frame: NSRect(origin: .zero, size: rect.size))
        view.goal = goal
        window.contentView = view
    }

    func open() { window.orderFrontRegardless(); view.next() }

    static func report(label: String, hits: [Double], total: Double, metrics: Metrics?) -> String {
        let s = hits.sorted()
        let med = s.isEmpty ? 0 : s[s.count / 2]
        let p90 = s.isEmpty ? 0 : s[min(s.count - 1, Int(Double(s.count) * 0.9))]
        let cpm = total > 0 ? Double(hits.count) / total * 60 : 0
        var out = String(format: "%@ : médiane %.0f ms · p90 %.0f ms · %.0f clics/min", label, med, p90, cpm)
        out += "\nRepères : Skydive Fastest ≈ 300 clics/min (≈ 200 ms/clic, chiffre OpenAI) · humain ≈ 270 ms (Human Benchmark)"
        if let m = metrics { out += "\n" + m.summary }
        let dir = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Application Support/Claudio")
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let rec: JSON = ["date": ISO8601DateFormatter().string(from: Date()), "label": label, "hits_ms": hits,
                         "median_ms": med, "p90_ms": p90, "clicks_per_min": cpm]
        if let d = try? JSONSerialization.data(withJSONObject: rec), let line = String(data: d, encoding: .utf8) {
            let f = dir.appendingPathComponent("bench.jsonl")
            if let h = try? FileHandle(forWritingTo: f) { h.seekToEndOfFile(); h.write(Data((line + "\n").utf8)); try? h.close() }
            else { try? (line + "\n").write(to: f, atomically: true, encoding: .utf8) }
        }
        Log.i(out.replacingOccurrences(of: "\n", with: " | "))
        return out
    }

    /// Plancher du client, sans IA : détecte la cible dans le flux vidéo et clique.
    /// Mesure ce que coûtent capture + détection + clic (tout sauf le modèle).
    func runLocal(done: @escaping (String) -> Void) {
        view.onDone = { hits, total in done(Bench.report(label: "Plancher client (sans IA)", hits: hits, total: total, metrics: nil)) }
        open()
        DispatchQueue.global(qos: .userInteractive).async {
            var lastClick = CGPoint(x: -999, y: -999)
            var lastAt = 0.0
            let deadline = CFAbsoluteTimeGetCurrent() + 30
            while CFAbsoluteTimeGetCurrent() < deadline {
                let finished = DispatchQueue.main.sync { self.view.hits.count >= self.view.goal }
                if finished { return }
                guard let (pb, t) = Capture.shared.latestBuffer(), t > lastAt else { usleep(1000); continue }
                guard let p = Bench.findTarget(pb) else { usleep(1000); continue }
                let pt = Capture.shared.toPoints([Double(p.x), Double(p.y)])
                if hypot(pt.x - lastClick.x, pt.y - lastClick.y) < 10 { usleep(1000); continue }
                _ = try? Control.click(pt)
                lastClick = pt; lastAt = CFAbsoluteTimeGetCurrent()
            }
        }
    }

    /// Centre des pixels de la couleur cible dans l'image (px image), ou nil.
    static func findTarget(_ pb: CVPixelBuffer) -> CGPoint? {
        CVPixelBufferLockBaseAddress(pb, .readOnly); defer { CVPixelBufferUnlockBaseAddress(pb, .readOnly) }
        guard let base = CVPixelBufferGetBaseAddress(pb) else { return nil }
        let w = CVPixelBufferGetWidth(pb), h = CVPixelBufferGetHeight(pb), row = CVPixelBufferGetBytesPerRow(pb)
        let px = base.assumingMemoryBound(to: UInt8.self)
        var sx = 0, sy = 0, n = 0
        for y in stride(from: 0, to: h, by: 3) {
            let r0 = y * row
            for x in stride(from: 0, to: w, by: 3) {
                let i = r0 + x * 4           // BGRA
                let b = px[i], g = px[i + 1], r = px[i + 2]
                if r > 225, g < 90, b > 110, b < 190 { sx += x; sy += y; n += 1 }
            }
        }
        return n >= 12 ? CGPoint(x: sx / n, y: sy / n) : nil
    }
}
