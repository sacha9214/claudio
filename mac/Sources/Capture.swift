import AppKit
import CoreImage
import ScreenCaptureKit

/// Flux vidéo continu de l'écran (comme Skydive) : la dernière image est toujours
/// prête, donc « prendre une capture » ne coûte que l'encodage JPEG (~10 ms).
final class Capture: NSObject, SCStreamOutput, SCStreamDelegate {
    static let shared = Capture()

    private var stream: SCStream?
    private var display: SCDisplay?
    private var filter: SCContentFilter?
    private let lock = NSLock()
    private var latest: CVPixelBuffer?
    private(set) var latestTime: Double = 0      // arrivée de la dernière image (CFAbsoluteTime)
    private var frameCount = 0
    private let ci = CIContext(options: [.cacheIntermediates: false])
    private let queue = DispatchQueue(label: "claudio.capture", qos: .userInteractive)

    var maxEdge = 1280
    var fps: Int32 = 30
    /// Numéros des fenêtres de Claudio à cacher au modèle (orbe, bulles, annotations).
    var excludedWindowIDs: Set<CGWindowID> = []
    private(set) var imgW = 1280, imgH = 832
    private(set) var ptW: CGFloat = 0, ptH: CGFloat = 0
    /// Écran filmé (plusieurs écrans : on suit celui où l'on travaille, comme Skydive).
    var displayID: CGDirectDisplayID = CGMainDisplayID()
    /// Coin haut-gauche de cet écran dans l'espace global (points).
    private(set) var origin: CGPoint = .zero

    static func activeDisplays() -> [CGDirectDisplayID] {
        var n: UInt32 = 0
        CGGetActiveDisplayList(0, nil, &n)
        var ids = [CGDirectDisplayID](repeating: 0, count: Int(n))
        CGGetActiveDisplayList(n, &ids, &n)
        // principal d'abord, puis de gauche à droite
        return ids.sorted { a, b in
            if CGDisplayIsMain(a) != 0 { return true }
            if CGDisplayIsMain(b) != 0 { return false }
            return CGDisplayBounds(a).minX < CGDisplayBounds(b).minX
        }
    }

    /// Écran qui contient ce point global (souris, fenêtre…).
    static func display(at p: CGPoint) -> CGDirectDisplayID? {
        activeDisplays().first { CGDisplayBounds($0).contains(p) }
    }

    func select(_ id: CGDirectDisplayID) async throws {
        guard id != displayID || stream == nil else { return }
        displayID = id
        lock.withLock { latest = nil }
        try await start()
    }

    var scale: CGFloat { ptW / CGFloat(imgW) }  // px image -> points écran

    func toPoints(_ xy: [Double]) -> CGPoint {
        CGPoint(x: origin.x + min(CGFloat(xy[0]) * scale, ptW - 1), y: origin.y + min(CGFloat(xy[1]) * scale, ptH - 1))
    }

    func toImage(_ p: CGPoint) -> CGPoint { CGPoint(x: (p.x - origin.x) / scale, y: (p.y - origin.y) / scale) }

    func start() async throws {
        let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
        if !Capture.activeDisplays().contains(displayID) { displayID = CGMainDisplayID() }
        guard let d = content.displays.first(where: { $0.displayID == displayID }) ?? content.displays.first
        else { throw CError.msg("aucun écran") }
        display = d
        let ex = content.windows.filter { excludedWindowIDs.contains($0.windowID) }
        let f = SCContentFilter(display: d, excludingWindows: ex)
        filter = f
        let b = CGDisplayBounds(d.displayID)
        origin = b.origin
        ptW = b.width; ptH = b.height
        let s = min(1, CGFloat(maxEdge) / max(ptW, ptH))
        imgW = Int((ptW * s).rounded()); imgH = Int((ptH * s).rounded())
        let cfg = SCStreamConfiguration()
        cfg.width = imgW
        cfg.height = imgH
        cfg.minimumFrameInterval = CMTime(value: 1, timescale: fps)
        cfg.showsCursor = true
        cfg.pixelFormat = kCVPixelFormatType_32BGRA
        cfg.queueDepth = 5
        if let s = stream {
            try await s.updateConfiguration(cfg)
            try await s.updateContentFilter(f)
            return
        }
        let st = SCStream(filter: f, configuration: cfg, delegate: self)
        try st.addStreamOutput(self, type: .screen, sampleHandlerQueue: queue)
        try await st.startCapture()
        stream = st
    }

    func stream(_ s: SCStream, didOutputSampleBuffer sb: CMSampleBuffer, of type: SCStreamOutputType) {
        guard type == .screen, let pb = sb.imageBuffer,
              let atts = CMSampleBufferGetSampleAttachmentsArray(sb, createIfNecessary: false) as? [[SCStreamFrameInfo: Any]],
              let raw = atts.first?[.status] as? Int, SCFrameStatus(rawValue: raw) == .complete
        else { return }
        lock.lock(); latest = pb; latestTime = CFAbsoluteTimeGetCurrent(); frameCount += 1; lock.unlock()
    }

    func stream(_ stream: SCStream, didStopWithError error: Error) {
        Log.w("capture arrêtée : \(error)")
        self.stream = nil
    }

    var hasFrame: Bool { lock.lock(); defer { lock.unlock() }; return latest != nil }

    func latestBuffer() -> (CVPixelBuffer, Double)? {
        lock.lock(); defer { lock.unlock() }
        guard let l = latest else { return nil }
        return (l, latestTime)
    }

    /// Attend que l'écran se stabilise après une action : une image plus récente que `t`
    /// puis `quiet` s sans nouvelle image (ou rien de neuf du tout en 150 ms = écran inchangé).
    /// Pas d'attente « écran immobile » : une vidéo en fond (Discord, YouTube…) ne s'arrête jamais
    /// et coûtait le délai maximum à chaque tour. On prend la 1re image après l'action + `extra`.
    func waitSettled(after t: Double, delay: Double = 0.08, max: Double = 0.3) {
        // 1re image capturée au moins `delay` après l'action : l'app a eu le temps de se redessiner
        let start = CFAbsoluteTimeGetCurrent()
        while CFAbsoluteTimeGetCurrent() - start < max {
            let now = CFAbsoluteTimeGetCurrent(), lt = latestTime
            if lt >= t + delay { return }
            if lt <= t, now - t > 0.15 { return }   // rien n'a bougé à l'écran
            usleep(3000)
        }
    }

    /// JPEG base64 de la dernière image + l'instant où elle a été vue.
    func jpeg(quality: CGFloat = 0.6) -> (String, Double)? {
        guard let (pb, t) = latestBuffer() else { return nil }
        let img = CIImage(cvPixelBuffer: pb)
        guard let data = ci.jpegRepresentation(of: img, colorSpace: CGColorSpace(name: CGColorSpace.sRGB)!,
                                               options: [kCGImageDestinationLossyCompressionQualityKey(): quality])
        else { return nil }
        return (data.base64EncodedString(), t)
    }

    /// Zoom : capture ponctuelle en pleine résolution d'une zone (en px image).
    func zoom(_ r: [Double]) async throws -> String {
        guard let f = filter else { throw CError.msg("capture non démarrée") }
        let s = scale
        let rect = CGRect(x: r[0] * s, y: r[1] * s, width: max(1, (r[2] - r[0]) * s), height: max(1, (r[3] - r[1]) * s))
        let cfg = SCStreamConfiguration()
        cfg.sourceRect = rect
        let k = min(CGFloat(imgW) / rect.width, CGFloat(imgH) / rect.height)
        cfg.width = Int(rect.width * k); cfg.height = Int(rect.height * k)
        cfg.showsCursor = true
        let cg = try await SCScreenshotManager.captureImage(contentFilter: f, configuration: cfg)
        guard let data = ci.jpegRepresentation(of: CIImage(cgImage: cg), colorSpace: CGColorSpace(name: CGColorSpace.sRGB)!,
                                               options: [kCGImageDestinationLossyCompressionQualityKey(): 0.7])
        else { throw CError.msg("encodage zoom") }
        return data.base64EncodedString()
    }
}

@inline(__always) func kCGImageDestinationLossyCompressionQualityKey() -> CIImageRepresentationOption {
    CIImageRepresentationOption(rawValue: kCGImageDestinationLossyCompressionQuality as String)
}
