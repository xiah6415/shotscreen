import Foundation
import CoreGraphics

func pixels(_ image: CGImage) -> [UInt8] {
    var result = [UInt8](repeating: 0, count: image.width * image.height * 4)
    result.withUnsafeMutableBytes { raw in
        let ctx = CGContext(data: raw.baseAddress, width: image.width, height: image.height, bitsPerComponent: 8,
            bytesPerRow: image.width * 4, space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
        ctx.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
    }
    return result
}
func document(seed: Int) -> CGImage {
    let w = 1000, h = 900
    var bytes = [UInt8](repeating: 255, count: w * h * 4)
    for y in 0..<h { for x in 0..<w {
        var hash = UInt64(x / 13 + y / 11 * 113 + seed * 331)
        hash = (hash ^ (hash >> 16)) &* 0x45d9f3b
        hash = (hash ^ (hash >> 16)) &* 0x45d9f3b
        let block = Int((hash ^ (hash >> 16)) % 251)
        let value = UInt8((block + x % 13 * 3 + y % 11 * 5) % 256)
        let i = (y * w + x) * 4
        bytes[i] = value; bytes[i + 1] = value; bytes[i + 2] = value
    } }
    let data = Data(bytes) as CFData
    return CGImage(width: w, height: h, bitsPerComponent: 8, bitsPerPixel: 32, bytesPerRow: w * 4,
        space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.premultipliedLast.rawValue),
        provider: CGDataProvider(data: data)!, decode: nil, shouldInterpolate: false, intent: .defaultIntent)!
}
let source = document(seed: Int(CommandLine.arguments.dropFirst().first ?? "42") ?? 42)
let stitcher = MosaicStitcher()
let points = [(350, 300), (430, 300), (430, 360), (350, 360), (350, 300), (270, 300), (270, 240), (350, 240), (430, 240), (430, 300), (350, 360), (270, 360)]
let began = Date()
for (index, p) in points.enumerated() {
    let frame = source.cropping(to: CGRect(x: p.0, y: p.1, width: 300, height: 220))!
    let result = stitcher.add(frame)
    print(index, p, result, stitcher.width, stitcher.height)
    if index == 0 { precondition(result == .first) }
    else { if case .appended = result {} else { fatalError("Pan rejected: \(p)") } }
}
precondition(stitcher.width == 460 && stitcher.height == 340)
let output = stitcher.makeImage()!
let expected = source.cropping(to: CGRect(x: 270, y: 240, width: 460, height: 340))!
let actualPixels = pixels(output), expectedPixels = pixels(expected)
var changed = 0
for i in actualPixels.indices where actualPixels[i] != expectedPixels[i] { changed += 1 }
print("different bytes", changed, "seconds", Date().timeIntervalSince(began))
precondition(changed == 0)
precondition(stitcher.add(source.cropping(to: CGRect(x: 270, y: 360, width: 300, height: 220))!) == .unchanged)
let blank = document(seed: 99)
precondition(stitcher.add(blank.cropping(to: CGRect(x: 0, y: 0, width: 300, height: 220))!) == .rejected)
print("PASS: free horizontal/vertical motion, backtracking, exact native mosaic, duplicates, unrelated image")

// A document-like surface: independent text blocks, whitespace, coloured cards, and diagonal pans.
func page() -> CGImage {
    let ctx = CGContext(data: nil, width: 1800, height: 1400, bitsPerComponent: 8, bytesPerRow: 0,
        space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    ctx.setFillColor(CGColor(gray: 1, alpha: 1)); ctx.fill(CGRect(x: 0, y: 0, width: 1800, height: 1400))
    var rng: UInt64 = 773
    func random(_ upper: Int) -> Int { rng = rng &* 6364136223846793005 &+ 1; return Int((rng >> 32) % UInt64(upper)) }
    for y in stride(from: 10, to: 1390, by: 31) {
        var x = 10
        while x < 1750 {
            let width = 10 + random(60)
            ctx.setFillColor(CGColor(gray: Double(random(100)) / 250, alpha: 1))
            ctx.fill(CGRect(x: x, y: y, width: width, height: 12 + random(4)))
            x += width + 12 + random(12)
        }
    }
    return ctx.makeImage()!
}
let textPage = page()
let textMosaic = MosaicStitcher()
let textPoints = [(400, 400), (553, 400), (553, 517), (421, 605), (275, 605), (275, 440), (400, 400)]
for (i, p) in textPoints.enumerated() {
    let result = textMosaic.add(textPage.cropping(to: CGRect(x: p.0, y: p.1, width: 700, height: 500))!)
    print("text", i, result, textMosaic.bounds)
    if i > 0 { if case .appended = result {} else { fatalError("Text pan rejected") } }
}
let sparse = MosaicStitcher()
precondition(sparse.add(source.cropping(to: CGRect(x: 100, y: 100, width: 300, height: 220))!) == .first)
_ = sparse.add(source.cropping(to: CGRect(x: 180, y: 160, width: 300, height: 220))!)
precondition(sparse.hasGaps)
let limited = MosaicStitcher(maxDimension: 350)
_ = limited.add(source.cropping(to: CGRect(x: 100, y: 100, width: 300, height: 220))!)
precondition(limited.add(source.cropping(to: CGRect(x: 180, y: 100, width: 300, height: 220))!) == .limitReached)
let before = limited.width
precondition(before == 300)
print("PASS: text-like document/diagonal pans, unexplored transparent areas, and canvas limit")

let gaps = pixels(sparse.makeImage()!)
precondition(gaps[(250 * sparse.width + 20) * 4 + 3] == 0)
let pinned = MosaicStitcher()
for offset in [100, 160, 220, 160] {
    let captured = source.cropping(to: CGRect(x: 100, y: offset, width: 300, height: 220))!
    let ctx = CGContext(data: nil, width: 300, height: 220, bitsPerComponent: 8, bytesPerRow: 0,
        space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    ctx.draw(captured, in: CGRect(x: 0, y: 0, width: 300, height: 220))
    ctx.setFillColor(CGColor(red: 0.1, green: 0.2, blue: 0.7, alpha: 1))
    ctx.fill(CGRect(x: 0, y: 196, width: 300, height: 24))
    let result = pinned.add(ctx.makeImage()!)
    print("pinned", offset, result, pinned.bounds)
    if offset != 100 { if case .appended = result {} else { fatalError("Pinned header pan failed") } }
}
let expectedPinned = source.cropping(to: pinned.bounds.offsetBy(dx: 100, dy: 100))!
precondition(pixels(pinned.makeImage()!) == pixels(expectedPinned))
print("PASS: transparent holes and pinned UI without repeated content")
