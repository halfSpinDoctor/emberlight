// bench: steady-state time of one prediction for image-in models of any fixed input size.
// usage: bench [--units ane|gpu|cpu|all] [--runs N] MODEL.mlpackage|.mlmodelc ...
import Foundation
import CoreML
import CoreVideo

setvbuf(stdout, nil, _IOLBF, 0)
var units = MLComputeUnits.cpuAndNeuralEngine, runs = 20
var paths: [String] = []
var sizes: [(Int, Int)] = []
var a = Array(CommandLine.arguments.dropFirst())
while !a.isEmpty {
    let s = a.removeFirst()
    if s == "--units" { units = ["cpu": .cpuOnly, "gpu": .cpuAndGPU, "all": .all][a.removeFirst()] ?? .cpuAndNeuralEngine }
    else if s == "--size" { let p = a.removeFirst().split(separator: "x").compactMap { Int($0) }; if p.count == 2 { sizes.append((p[0], p[1])) } }
    else if s == "--runs" { runs = Int(a.removeFirst()) ?? 20 }
    else { paths.append(s) }
}
for p in paths {
    var url = URL(fileURLWithPath: p)
    if url.pathExtension == "mlpackage" { url = try MLModel.compileModel(at: url) }
    let cfg = MLModelConfiguration(); cfg.computeUnits = units
    let model = try MLModel(contentsOf: url, configuration: cfg)
    guard let inName = model.modelDescription.inputDescriptionsByName.first(where: { $0.value.imageConstraint != nil })?.key, let c = model.modelDescription.inputDescriptionsByName[inName]?.imageConstraint else { print("\(p): no image input"); continue }
  for (w, h) in (sizes.isEmpty ? [(c.pixelsWide, c.pixelsHigh)] : sizes) {
    var pb: CVPixelBuffer?
    CVPixelBufferCreate(nil, w, h, kCVPixelFormatType_32BGRA, [kCVPixelBufferIOSurfacePropertiesKey: [:]] as CFDictionary, &pb)
    CVPixelBufferLockBaseAddress(pb!, [])
    let base = CVPixelBufferGetBaseAddress(pb!)!.assumingMemoryBound(to: UInt8.self)
    for i in 0..<(CVPixelBufferGetBytesPerRow(pb!) * h) { base[i] = UInt8((i * 7 + i / 301) & 255) }
    CVPixelBufferUnlockBaseAddress(pb!, [])
    let input = try MLDictionaryFeatureProvider(dictionary: [inName: MLFeatureValue(pixelBuffer: pb!)])
    var t = [Double]()
    for i in 0..<(runs + 3) {
        let t0 = ContinuousClock.now
        _ = try model.prediction(from: input)
        let d = ContinuousClock.now - t0
        let ms = Double(d.components.seconds) * 1000 + Double(d.components.attoseconds) / 1e15
        if i == 0 { print("  first \(Int(ms)) ms") } else if i >= 3 { t.append(ms) }
    }
    t.sort()
    let med = t[t.count / 2], mp = Double(w * h) / 1e6
    print(String(format: "%@ %dx%d: median %.1f ms (min %.1f), %.0f ms per input megapixel", url.deletingPathExtension().lastPathComponent, w, h, med, t[0], med / mp))
  }
}
