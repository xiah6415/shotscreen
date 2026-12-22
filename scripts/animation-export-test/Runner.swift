import AVFoundation
import Foundation
import ImageIO

enum RecordingError: Error {
    case noFrames
    case writerFailed(String)
}

@main struct Runner {
    static func main() async throws {
        let input = URL(fileURLWithPath: CommandLine.arguments[1])
        let output = URL(fileURLWithPath: CommandLine.arguments[2])
        let format: RecordingAnimationFormat = CommandLine.arguments[3] == "webp" ? .webp : .gif
        _ = try await AnimatedRecordingExporter.export(input, to: output, format: format)
        guard let source = CGImageSourceCreateWithURL(output as CFURL, nil) else { fatalError("Unreadable animation") }
        let count = CGImageSourceGetCount(source)
        precondition(count > 1, "Must contain multiple frames")
        let first = CGImageSourceCreateImageAtIndex(source, 0, nil)!
        let last = CGImageSourceCreateImageAtIndex(source, count - 1, nil)!
        precondition(first.width <= 800 && first.height <= 800)
        precondition(first.dataProvider!.data! as Data != last.dataProvider!.data! as Data, "Animation must change")
        var totalDelay = 0.0
        for index in 0..<count {
            let values = CGImageSourceCopyPropertiesAtIndex(source, index, nil)! as NSDictionary
            let animation = values[format == .gif ? kCGImagePropertyGIFDictionary : kCGImagePropertyWebPDictionary] as! NSDictionary
            totalDelay += animation[format == .gif ? kCGImagePropertyGIFUnclampedDelayTime : kCGImagePropertyWebPUnclampedDelayTime] as! Double
        }
        precondition(abs(totalDelay - 2) < 0.02, "Animation duration changed")
        let generator = AVAssetImageGenerator(asset: AVURLAsset(url: input))
        generator.maximumSize = CGSize(width: 800, height: 800)
        generator.appliesPreferredTrackTransform = true
        let reference = try await generator.image(at: .zero).image
        func rgba(_ image: CGImage) -> [UInt8] {
            var bytes = [UInt8](repeating: 0, count: image.width * image.height * 4)
            bytes.withUnsafeMutableBytes { buffer in
                let context = CGContext(data: buffer.baseAddress, width: image.width, height: image.height,
                    bitsPerComponent: 8, bytesPerRow: image.width * 4,
                    space: CGColorSpace(name: CGColorSpace.sRGB)!,
                    bitmapInfo: CGBitmapInfo.byteOrder32Big.rawValue | CGImageAlphaInfo.premultipliedLast.rawValue)!
                context.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
            }
            return bytes
        }
        let expected = rgba(reference), actual = rgba(first)
        precondition(expected.count == actual.count)
        let error = zip(expected, actual).map { abs(Int($0) - Int($1)) }.reduce(0, +) / expected.count
        precondition(error < 18, "Unexpected color/orientation change: \(error)")
        let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil)!
        print("PASS \(format.rawValue): \(count) frames, \(first.width)x\(first.height), \(properties)")
    }
}
