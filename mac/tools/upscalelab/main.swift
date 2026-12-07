// upscalelab: times and saves Apple's two ML super-resolution scalers (VideoToolbox VTFrameProcessor)
// next to a conventional high-quality interpolation, for still images.
// Needs macOS 26 to run the ML parts; on older systems it only reports that.
//
// usage: upscalelab [--scale N] [--fit WxH] [--runs N] [--out DIR] image...
//   --scale N   upscale factor (default 2)
//   --fit WxH   first shrink each image to fit inside WxH, so a big photo can stand in for a small one
//   --runs N    timed runs after the first (default 5)
//   --out DIR   where the PNGs go (default ./upscalelab-out)
import Foundation
import CoreGraphics
import CoreVideo
import CoreMedia
import ImageIO
import UniformTypeIdentifiers
import VideoToolbox

setvbuf(stdout, nil, _IOLBF, 0)

struct Options {
    var scale = 2
    var fit: (Int, Int)? = nil
    var runs = 5
    var out = "upscalelab-out"
    var files: [String] = []
}

func parseArgs() -> Options {
    var o = Options()
    var a = Array(CommandLine.arguments.dropFirst())
    while !a.isEmpty {
        let s = a.removeFirst()
        switch s {
        case "--scale": o.scale = Int(a.removeFirst()) ?? 2
        case "--runs": o.runs = Int(a.removeFirst()) ?? 5
        case "--out": o.out = a.removeFirst()
        case "--fit":
            let p = a.removeFirst().lowercased().split(separator: "x").compactMap { Int($0) }
            if p.count == 2 { o.fit = (p[0], p[1]) }
        default: o.files.append(s)
        }
    }
    return o
}

func ms(_ d: Duration) -> Double {
    Double(d.components.seconds) * 1000 + Double(d.components.attoseconds) / 1e15
}

func loadImage(_ path: String) -> CGImage? {
    guard let src = CGImageSourceCreateWithURL(URL(fileURLWithPath: path) as CFURL, nil) else { return nil }
    // apply EXIF orientation by letting ImageIO make an upright thumbnail at full size
    let opts: [CFString: Any] = [kCGImageSourceCreateThumbnailFromImageAlways: true,
                                 kCGImageSourceCreateThumbnailWithTransform: true,
                                 kCGImageSourceThumbnailMaxPixelSize: 100_000]
    return CGImageSourceCreateThumbnailAtIndex(src, 0, opts as CFDictionary)
}

let srgb = CGColorSpace(name: CGColorSpace.sRGB)!

func draw(_ img: CGImage, width: Int, height: Int) -> CGImage? {
    guard let ctx = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
                              space: srgb, bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue)
    else { return nil }
    ctx.interpolationQuality = .high
    ctx.draw(img, in: CGRect(x: 0, y: 0, width: width, height: height))
    return ctx.makeImage()
}

func savePNG(_ img: CGImage, _ path: String) {
    guard let d = CGImageDestinationCreateWithURL(URL(fileURLWithPath: path) as CFURL, UTType.png.identifier as CFString, 1, nil) else { return }
    CGImageDestinationAddImage(d, img, nil)
    CGImageDestinationFinalize(d)
}

func makeBuffer(width: Int, height: Int, attributes: [String: Any]) -> CVPixelBuffer? {
    var attrs = attributes
    attrs[kCVPixelBufferWidthKey as String] = width
    attrs[kCVPixelBufferHeightKey as String] = height
    if attrs[kCVPixelBufferPixelFormatTypeKey as String] == nil {
        attrs[kCVPixelBufferPixelFormatTypeKey as String] = kCVPixelFormatType_32BGRA
    }
    var pb: CVPixelBuffer?
    let r = CVPixelBufferCreate(kCFAllocatorDefault, width, height, kCVPixelFormatType_32BGRA, attrs as CFDictionary, &pb)
    if r != kCVReturnSuccess { print("    CVPixelBufferCreate failed: \(r)") }
    return pb
}

func fill(_ pb: CVPixelBuffer, from img: CGImage) {
    CVPixelBufferLockBaseAddress(pb, [])
    defer { CVPixelBufferUnlockBaseAddress(pb, []) }
    guard let ctx = CGContext(data: CVPixelBufferGetBaseAddress(pb), width: CVPixelBufferGetWidth(pb), height: CVPixelBufferGetHeight(pb),
                              bitsPerComponent: 8, bytesPerRow: CVPixelBufferGetBytesPerRow(pb), space: srgb,
                              bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue) else { return }
    ctx.draw(img, in: CGRect(x: 0, y: 0, width: img.width, height: img.height))
}

func toImage(_ pb: CVPixelBuffer) -> CGImage? {
    CVPixelBufferLockBaseAddress(pb, .readOnly)
    defer { CVPixelBufferUnlockBaseAddress(pb, .readOnly) }
    guard let ctx = CGContext(data: CVPixelBufferGetBaseAddress(pb), width: CVPixelBufferGetWidth(pb), height: CVPixelBufferGetHeight(pb),
                              bitsPerComponent: 8, bytesPerRow: CVPixelBufferGetBytesPerRow(pb), space: srgb,
                              bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue) else { return nil }
    return ctx.makeImage()
}

/// One ML scaler, behind a closure so both kinds are timed the same way.
struct Scaler {
    let name: String
    /// Creates the session (model load). Throws or returns an explanation if unusable.
    let start: () async throws -> Void
    let run: (CVPixelBuffer, CVPixelBuffer, Int) async throws -> Void
    let sourceAttrs: [String: Any]
    let destAttrs: [String: Any]
    let end: () -> Void
}

@available(macOS 26.0, *)
func makeStandard(w: Int, h: Int, scale: Int) async -> (Scaler?, String) {
    guard VTSuperResolutionScalerConfiguration.isSupported else { return (nil, "not supported on this Mac") }
    let factors = VTSuperResolutionScalerConfiguration.supportedScaleFactors
    guard factors.contains(scale) else { return (nil, "scale \(scale) not supported; supported: \(factors)") }
    guard let cfg = VTSuperResolutionScalerConfiguration(
        frameWidth: w, frameHeight: h, scaleFactor: scale, inputType: .image, usePrecomputedFlow: false,
        qualityPrioritization: .normal, revision: VTSuperResolutionScalerConfiguration.defaultRevision)
    else { return (nil, "configuration refused \(w)x\(h) (image input max is 1920 wide, 1920 high on macOS)") }
    if cfg.configurationModelStatus != .ready {
        print("    model status: \(cfg.configurationModelStatus) - downloading...")
        let t = ContinuousClock.now
        let err: Error? = await withCheckedContinuation { c in cfg.downloadConfigurationModel { c.resume(returning: $0) } }
        if let err { return (nil, "model download failed: \(err)") }
        print("    model downloaded in \(String(format: "%.0f", ms(ContinuousClock.now - t))) ms")
    }
    let proc = VTFrameProcessor()
    return (Scaler(name: "VTSuperResolutionScaler",
        start: { try proc.startSession(configuration: cfg) },
        run: { src, dst, i in
            guard let sf = VTFrameProcessorFrame(buffer: src, presentationTimeStamp: CMTime(value: CMTimeValue(i), timescale: 30)),
                  let df = VTFrameProcessorFrame(buffer: dst, presentationTimeStamp: CMTime(value: CMTimeValue(i), timescale: 30)),
                  let p = VTSuperResolutionScalerParameters(sourceFrame: sf, previousFrame: nil, previousOutputFrame: nil,
                                                            opticalFlow: nil, submissionMode: .random, destinationFrame: df)
            else { throw NSError(domain: "upscalelab", code: 1, userInfo: [NSLocalizedDescriptionKey: "could not build parameters"]) }
            try await proc.process(parameters: p)
        },
        sourceAttrs: cfg.sourcePixelBufferAttributes, destAttrs: cfg.destinationPixelBufferAttributes,
        end: { proc.endSession() }), "")
}

@available(macOS 26.0, *)
func makeLowLatency(w: Int, h: Int, scale: Int) async -> (Scaler?, String) {
    guard VTLowLatencySuperResolutionScalerConfiguration.isSupported else { return (nil, "not supported on this Mac") }
    let lo = VTLowLatencySuperResolutionScalerConfiguration.minimumDimensions
    let hi = VTLowLatencySuperResolutionScalerConfiguration.maximumDimensions
    if let lo, let hi { print("    low-latency source size limits: \(lo.width)x\(lo.height) ... \(hi.width)x\(hi.height)") }
    let factors = VTLowLatencySuperResolutionScalerConfiguration.supportedScaleFactors(frameWidth: w, frameHeight: h)
    print("    supported scale factors for \(w)x\(h): \(factors)")
    guard factors.contains(Float(scale)) else { return (nil, "scale \(scale) not supported for this size") }
    let cfg = VTLowLatencySuperResolutionScalerConfiguration(frameWidth: w, frameHeight: h, scaleFactor: Float(scale))
    let proc = VTFrameProcessor()
    return (Scaler(name: "VTLowLatencySuperResolutionScaler",
        start: { try proc.startSession(configuration: cfg) },
        run: { src, dst, i in
            guard let sf = VTFrameProcessorFrame(buffer: src, presentationTimeStamp: CMTime(value: CMTimeValue(i), timescale: 30)),
                  let df = VTFrameProcessorFrame(buffer: dst, presentationTimeStamp: CMTime(value: CMTimeValue(i), timescale: 30))
            else { throw NSError(domain: "upscalelab", code: 1, userInfo: [NSLocalizedDescriptionKey: "could not build frames"]) }
            try await proc.process(parameters: VTLowLatencySuperResolutionScalerParameters(sourceFrame: sf, destinationFrame: df))
        },
        sourceAttrs: cfg.sourcePixelBufferAttributes, destAttrs: cfg.destinationPixelBufferAttributes,
        end: { proc.endSession() }), "")
}

func time(_ scaler: Scaler, source: CGImage, scale: Int, runs: Int, outPath: String) async {
    let w = source.width, h = source.height
    guard let src = makeBuffer(width: w, height: h, attributes: scaler.sourceAttrs),
          let dst = makeBuffer(width: w * scale, height: h * scale, attributes: scaler.destAttrs) else { return }
    fill(src, from: source)
    let t0 = ContinuousClock.now
    do { try await scaler.start() } catch { print("    startSession failed: \(error)"); return }
    print(String(format: "    session start (model load): %.0f ms", ms(ContinuousClock.now - t0)))
    var times: [Double] = []
    for i in 0...runs {
        let t = ContinuousClock.now
        do { try await scaler.run(src, dst, i) } catch { print("    process failed: \(error)"); scaler.end(); return }
        let d = ms(ContinuousClock.now - t)
        if i == 0 { print(String(format: "    first frame: %.0f ms", d)) } else { times.append(d) }
    }
    if !times.isEmpty {
        let s = times.sorted()
        print(String(format: "    steady state over %d runs: median %.0f ms, min %.0f, max %.0f", times.count, s[s.count / 2], s[0], s[s.count - 1]))
    }
    if let img = toImage(dst) { savePNG(img, outPath); print("    wrote \(outPath)") }
    scaler.end()
}

func runAll(_ o: Options) async {
    let v = ProcessInfo.processInfo.operatingSystemVersion
    print("macOS \(v.majorVersion).\(v.minorVersion).\(v.patchVersion)")
    guard #available(macOS 26.0, *) else {
        print("VTSuperResolutionScaler and VTLowLatencySuperResolutionScaler both need macOS 26.0; only the baseline will be written.")
        return await baselineOnly(o)
    }
    try? FileManager.default.createDirectory(atPath: o.out, withIntermediateDirectories: true)
    for path in o.files {
        let name = URL(fileURLWithPath: path).deletingPathExtension().lastPathComponent
        guard var img = loadImage(path) else { print("\(path): cannot read"); continue }
        print("\n== \(path): \(img.width)x\(img.height)")
        if let (fw, fh) = o.fit {
            let f = min(Double(fw) / Double(img.width), Double(fh) / Double(img.height), 1)
            if f < 1, let s = draw(img, width: max(1, Int(Double(img.width) * f)), height: max(1, Int(Double(img.height) * f))) {
                img = s; print("   shrunk to \(img.width)x\(img.height) as the test source")
            }
        }
        savePNG(img, "\(o.out)/\(name)-0-source.png")
        let ow = img.width * o.scale, oh = img.height * o.scale
        let t = ContinuousClock.now
        if let b = draw(img, width: ow, height: oh) {
            print(String(format: "  CoreGraphics .high interpolation: %.1f ms", ms(ContinuousClock.now - t)))
            savePNG(b, "\(o.out)/\(name)-1-interpolated.png")
        }
        print("  VTSuperResolutionScaler (image input, x\(o.scale)):")
        let (std, why1) = await makeStandard(w: img.width, h: img.height, scale: o.scale)
        if let std { await time(std, source: img, scale: o.scale, runs: o.runs, outPath: "\(o.out)/\(name)-2-standard.png") } else { print("    skipped: \(why1)") }
        print("  VTLowLatencySuperResolutionScaler (x\(o.scale)):")
        let (ll, why2) = await makeLowLatency(w: img.width, h: img.height, scale: o.scale)
        if let ll { await time(ll, source: img, scale: o.scale, runs: o.runs, outPath: "\(o.out)/\(name)-3-lowlatency.png") } else { print("    skipped: \(why2)") }
    }
    print("\nOutputs in \(o.out)/ - compare the -1-, -2- and -3- files at 100%.")
}

func baselineOnly(_ o: Options) async {
    try? FileManager.default.createDirectory(atPath: o.out, withIntermediateDirectories: true)
    for path in o.files {
        guard let img = loadImage(path) else { print("\(path): cannot read"); continue }
        print("\(path): \(img.width)x\(img.height) (ok)")
    }
}

await runAll(parseArgs())
