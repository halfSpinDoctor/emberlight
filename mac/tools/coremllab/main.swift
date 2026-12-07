// coremllab: tiles a still image through a Core ML Real-ESRGAN model, times it on each compute unit,
// and writes PNGs next to a conventional high-quality interpolation.
//
// usage: coremllab --model PATH.mlpackage [--scale N] [--fit WxH] [--units cpu,gpu,ane,all] [--out DIR] image...
// Model kinds are told apart by input name: "input" = MLMultiArray [1,3,256,256] float16 (x4plus, 4x),
// "image" = 512x512 BGRA image (RealESRGANx2, 2x). --scale is the final factor; a 4x model is shrunk to it.
import Foundation
import CoreML
import CoreGraphics
import CoreVideo
import ImageIO
import UniformTypeIdentifiers

setvbuf(stdout, nil, _IOLBF, 0)
let srgb = CGColorSpace(name: CGColorSpace.sRGB)!
let bmp = CGImageAlphaInfo.noneSkipLast.rawValue

struct Options {
    var model = ""
    var scale = 2
    var fit: (Int, Int)? = nil
    var units = ["cpu", "gpu", "ane", "all"]
    var out = "coremllab-out"
    var files: [String] = []
}
func parseArgs() -> Options {
    var o = Options(); var a = Array(CommandLine.arguments.dropFirst())
    while !a.isEmpty {
        let s = a.removeFirst()
        switch s {
        case "--model": o.model = a.removeFirst()
        case "--scale": o.scale = Int(a.removeFirst()) ?? 2
        case "--out": o.out = a.removeFirst()
        case "--units": o.units = a.removeFirst().split(separator: ",").map(String.init)
        case "--fit":
            let p = a.removeFirst().lowercased().split(separator: "x").compactMap { Int($0) }
            if p.count == 2 { o.fit = (p[0], p[1]) }
        default: o.files.append(s)
        }
    }
    return o
}
func ms(_ d: Duration) -> Double { Double(d.components.seconds) * 1000 + Double(d.components.attoseconds) / 1e15 }

func loadImage(_ path: String) -> CGImage? {
    guard let src = CGImageSourceCreateWithURL(URL(fileURLWithPath: path) as CFURL, nil) else { return nil }
    let opts: [CFString: Any] = [kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceCreateThumbnailWithTransform: true,
                                 kCGImageSourceThumbnailMaxPixelSize: 100_000]
    return CGImageSourceCreateThumbnailAtIndex(src, 0, opts as CFDictionary)
}
func draw(_ img: CGImage, width: Int, height: Int) -> CGImage? {
    guard let ctx = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0, space: srgb, bitmapInfo: bmp) else { return nil }
    ctx.interpolationQuality = .high
    ctx.draw(img, in: CGRect(x: 0, y: 0, width: width, height: height))
    return ctx.makeImage()
}
func savePNG(_ img: CGImage, _ path: String) {
    guard let d = CGImageDestinationCreateWithURL(URL(fileURLWithPath: path) as CFURL, UTType.png.identifier as CFString, 1, nil) else { return }
    CGImageDestinationAddImage(d, img, nil); CGImageDestinationFinalize(d)
}
/// RGBA bytes (alpha ignored), row-major.
func pixels(_ img: CGImage) -> [UInt8] {
    var buf = [UInt8](repeating: 0, count: img.width * img.height * 4)
    buf.withUnsafeMutableBytes { p in
        let ctx = CGContext(data: p.baseAddress, width: img.width, height: img.height, bitsPerComponent: 8, bytesPerRow: img.width * 4, space: srgb, bitmapInfo: bmp)!
        ctx.draw(img, in: CGRect(x: 0, y: 0, width: img.width, height: img.height))
    }
    return buf
}
func image(_ buf: [UInt8], width: Int, height: Int) -> CGImage? {
    var b = buf
    return b.withUnsafeMutableBytes { p in
        CGContext(data: p.baseAddress, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4, space: srgb, bitmapInfo: bmp)?.makeImage()
    }
}

enum Kind { case array256x4, image512x2 }

final class Upscaler {
    let model: MLModel
    let kind: Kind
    var tile: Int { kind == .array256x4 ? 256 : 512 }
    var factor: Int { kind == .array256x4 ? 4 : 2 }
    var overlap: Int { tile / 16 }
    init(url: URL, units: MLComputeUnits) throws {
        let cfg = MLModelConfiguration(); cfg.computeUnits = units
        model = try MLModel(contentsOf: url, configuration: cfg)
        kind = model.modelDescription.inputDescriptionsByName["input"] != nil ? .array256x4 : .image512x2
    }

    /// Runs one tile whose top-left is (x0,y0) in the source (coordinates may fall outside: edge pixels repeat).
    /// Returns tile*factor square RGBA bytes.
    func runTile(src: [UInt8], w: Int, h: Int, x0: Int, y0: Int) throws -> [UInt8] {
        let t = tile, f = factor
        @inline(__always) func at(_ x: Int, _ y: Int) -> Int { (min(max(y, 0), h - 1) * w + min(max(x, 0), w - 1)) * 4 }
        var out = [UInt8](repeating: 255, count: t * f * t * f * 4)
        switch kind {
        case .array256x4:
            let arr = try MLMultiArray(shape: [1, 3, NSNumber(value: t), NSNumber(value: t)], dataType: .float16)
            let p = arr.dataPointer.bindMemory(to: Float16.self, capacity: 3 * t * t)
            for y in 0..<t { for x in 0..<t {
                let i = at(x0 + x, y0 + y)
                for c in 0..<3 { p[c * t * t + y * t + x] = Float16(Float(src[i + c]) / 255) }
            } }
            let res = try model.prediction(from: MLDictionaryFeatureProvider(dictionary: ["input": MLFeatureValue(multiArray: arr)]))
            let o = res.featureValue(for: "output")!.multiArrayValue!
            let ot = t * f
            let strides = o.strides.map { $0.intValue }   // [1,3,H,W] strides
            func get(_ c: Int, _ y: Int, _ x: Int) -> Float {
                let idx = c * strides[1] + y * strides[2] + x * strides[3]
                return o.dataType == .float16 ? Float(o.dataPointer.bindMemory(to: Float16.self, capacity: o.count)[idx])
                                              : o.dataPointer.bindMemory(to: Float.self, capacity: o.count)[idx]
            }
            for y in 0..<ot { for x in 0..<ot { for c in 0..<3 {
                out[(y * ot + x) * 4 + c] = UInt8(max(0, min(255, (get(c, y, x) * 255).rounded())))
            } } }
        case .image512x2:
            var pb: CVPixelBuffer?
            CVPixelBufferCreate(nil, t, t, kCVPixelFormatType_32BGRA, [kCVPixelBufferIOSurfacePropertiesKey: [:]] as CFDictionary, &pb)
            let buf = pb!
            CVPixelBufferLockBaseAddress(buf, [])
            let base = CVPixelBufferGetBaseAddress(buf)!.assumingMemoryBound(to: UInt8.self), bpr = CVPixelBufferGetBytesPerRow(buf)
            for y in 0..<t { for x in 0..<t {
                let i = at(x0 + x, y0 + y), d = y * bpr + x * 4
                base[d] = src[i + 2]; base[d + 1] = src[i + 1]; base[d + 2] = src[i]; base[d + 3] = 255
            } }
            CVPixelBufferUnlockBaseAddress(buf, [])
            let res = try model.prediction(from: MLDictionaryFeatureProvider(dictionary: ["image": MLFeatureValue(pixelBuffer: buf)]))
            let ob = res.featureValue(for: "upscaled")!.imageBufferValue!
            CVPixelBufferLockBaseAddress(ob, .readOnly)
            let ot = t * f
            let ob0 = CVPixelBufferGetBaseAddress(ob)!.assumingMemoryBound(to: UInt8.self), obpr = CVPixelBufferGetBytesPerRow(ob)
            for y in 0..<ot { for x in 0..<ot {
                let s = y * obpr + x * 4, d = (y * ot + x) * 4
                out[d] = ob0[s + 2]; out[d + 1] = ob0[s + 1]; out[d + 2] = ob0[s]
            } }
            CVPixelBufferUnlockBaseAddress(ob, .readOnly)
        }
        return out
    }

    /// Whole image at the model's native factor; overlapping tiles, centres kept (no blending).
    func upscale(_ src: [UInt8], w: Int, h: Int, tileTimes: inout [Double]) throws -> [UInt8] {
        let t = tile, f = factor, o = overlap, stride = t - 2 * o
        let ow = w * f, oh = h * f
        var out = [UInt8](repeating: 255, count: ow * oh * 4)
        var ty = 0
        while ty < h {
            var tx = 0
            while tx < w {
                let clock = ContinuousClock.now
                let r = try runTile(src: src, w: w, h: h, x0: tx - o, y0: ty - o)
                tileTimes.append(ms(ContinuousClock.now - clock))
                let ot = t * f
                let cw = min(stride, w - tx) * f, ch = min(stride, h - ty) * f
                for y in 0..<ch { for x in 0..<cw {
                    let s = ((o * f + y) * ot + (o * f + x)) * 4, d = ((ty * f + y) * ow + (tx * f + x)) * 4
                    out[d] = r[s]; out[d + 1] = r[s + 1]; out[d + 2] = r[s + 2]
                } }
                tx += stride
            }
            ty += stride
        }
        return out
    }
}

let unitMap: [String: MLComputeUnits] = ["cpu": .cpuOnly, "gpu": .cpuAndGPU, "ane": .cpuAndNeuralEngine, "all": .all]
let opt = parseArgs()
guard !opt.model.isEmpty else { print("usage: coremllab --model X.mlpackage [--scale N] [--fit WxH] [--units cpu,gpu,ane,all] [--out DIR] image..."); exit(2) }
try? FileManager.default.createDirectory(atPath: opt.out, withIntermediateDirectories: true)
let compiled = try MLModel.compileModel(at: URL(fileURLWithPath: opt.model))
let modelName = URL(fileURLWithPath: opt.model).deletingPathExtension().lastPathComponent
print("model \(modelName), final scale x\(opt.scale)")

for path in opt.files {
    let name = URL(fileURLWithPath: path).deletingPathExtension().lastPathComponent
    guard var img = loadImage(path) else { print("\(path): cannot read"); continue }
    if let (fw, fh) = opt.fit {
        let f = min(Double(fw) / Double(img.width), Double(fh) / Double(img.height), 1)
        if f < 1, let s = draw(img, width: max(1, Int(Double(img.width) * f)), height: max(1, Int(Double(img.height) * f))) { img = s }
    }
    let w = img.width, h = img.height
    print("\n== \(name): source \(w)x\(h) -> \(w * opt.scale)x\(h * opt.scale)")
    savePNG(img, "\(opt.out)/\(name)-0-source.png")
    let t0 = ContinuousClock.now
    if let b = draw(img, width: w * opt.scale, height: h * opt.scale) {
        print(String(format: "  CoreGraphics .high: %.1f ms", ms(ContinuousClock.now - t0)))
        savePNG(b, "\(opt.out)/\(name)-1-interpolated.png")
    }
    let src = pixels(img)
    for u in opt.units {
        guard let units = unitMap[u] else { continue }
        do {
            let tl = ContinuousClock.now
            let up = try Upscaler(url: compiled, units: units)
            let load = ms(ContinuousClock.now - tl)
            var times: [Double] = []
            let full = up.factor * 1
            _ = full
            // warm-up tile (first prediction compiles/specialises for the unit), timed separately
            let tw = ContinuousClock.now
            _ = try up.runTile(src: src, w: w, h: h, x0: 0, y0: 0)
            let warm = ms(ContinuousClock.now - tw)
            if u == "cpu" {   // cpu-only is slow: time a few tiles, skip the whole image
                for _ in 0..<3 { let c = ContinuousClock.now; _ = try up.runTile(src: src, w: w, h: h, x0: 0, y0: 0); times.append(ms(ContinuousClock.now - c)) }
                let tiles = Int(ceil(Double(w) / Double(up.tile - 2 * up.overlap))) * Int(ceil(Double(h) / Double(up.tile - 2 * up.overlap)))
                let med = times.sorted()[1]
                print(String(format: "  [%@] load %.0f ms, first tile %.0f ms, steady tile %.0f ms x %d tiles = ~%.0f ms (estimated)", u, load, warm, med, tiles, med * Double(tiles)))
                continue
            }
            let t1 = ContinuousClock.now
            let res = try up.upscale(src, w: w, h: h, tileTimes: &times)
            let total = ms(ContinuousClock.now - t1)
            let s = times.sorted()
            print(String(format: "  [%@] load %.0f ms, first tile %.0f ms; whole image %.0f ms (%d tiles, median %.0f ms/tile)", u, load, warm, total, times.count, s[s.count / 2]))
            if u == "all" || units == .cpuAndNeuralEngine || units == .cpuAndGPU, var im = image(res, width: w * up.factor, height: h * up.factor) {
                if up.factor != opt.scale, let r = draw(im, width: w * opt.scale, height: h * opt.scale) { im = r }
                savePNG(im, "\(opt.out)/\(name)-2-\(modelName)-\(u).png")
            }
        } catch { print("  [\(u)] failed: \(error)") }
    }
}
