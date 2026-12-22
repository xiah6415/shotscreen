import AVFoundation
import CWebPEncoder
import ImageIO
import UniformTypeIdentifiers

enum RecordingAnimationFormat: String, CaseIterable, Sendable {
    case gif = "GIF"
    case webp = "WebP"
    var fileExtension: String { rawValue.lowercased() }
    var contentType: UTType { self == .gif ? .gif : .webP }
}

/// Streams sampled frames to the encoder, retaining only one decoded frame at a time.
enum AnimatedRecordingExporter {
    static let maxFrames = 900

    static func export(_ video: URL, to output: URL, format: RecordingAnimationFormat,
                       frameRate: Double = 12, maxDimension: CGFloat = 800) async throws -> URL {
        guard video.standardizedFileURL != output.standardizedFileURL,
              frameRate.isFinite, frameRate > 0, maxDimension.isFinite, maxDimension >= 1 else {
            throw RecordingError.writerFailed("匯出設定不正確")
        }
        let asset = AVURLAsset(url: video)
        let duration = try await asset.load(.duration).seconds
        guard duration.isFinite, duration > 0, duration * 1000 < Double(Int32.max) else { throw RecordingError.noFrames }
        let count = max(1, Int(min(Double(maxFrames), ceil(duration * min(frameRate, format == .gif ? 50 : 100)))))
        let delay = duration / Double(count)
        let times = (0..<count).map { CMTime(seconds: Double($0) * delay, preferredTimescale: 60_000) }
        let generator = AVAssetImageGenerator(asset: asset)
        generator.appliesPreferredTrackTransform = true
        generator.maximumSize = CGSize(width: maxDimension, height: maxDimension)
        generator.requestedTimeToleranceBefore = CMTime(seconds: delay / 2, preferredTimescale: 60_000)
        generator.requestedTimeToleranceAfter = generator.requestedTimeToleranceBefore

        // Never remove an existing export until the replacement has fully encoded.
        let temporary = output.deletingLastPathComponent().appendingPathComponent(".\(UUID().uuidString).\(format.fileExtension)")
        defer { try? FileManager.default.removeItem(at: temporary) }
        var gif: CGImageDestination?
        var webp: UnsafeMutableRawPointer?
        defer { GleanWebPDelete(webp) }
        if format == .gif {
            gif = CGImageDestinationCreateWithURL(temporary as CFURL, UTType.gif.identifier as CFString, count, nil)
            guard let gif else { throw RecordingError.writerFailed("無法建立 GIF") }
            CGImageDestinationSetProperties(gif, [kCGImagePropertyGIFDictionary: [kCGImagePropertyGIFLoopCount: 0]] as CFDictionary)
        }
        var index = 0
        var previous: CGImage?
        for await result in generator.images(for: times) {
            try Task.checkCancellation()
            let image: CGImage
            do { image = try result.image }
            catch {
                guard let previous else { throw error }
                image = previous // Keep elapsed time when a still recording has no new frame.
            }
            previous = image
            if let gif {
                // GIF stores centiseconds: distribute rounding so total duration stays correct.
                let start = (Double(index) * delay * 100).rounded()
                let end = (Double(index + 1) * delay * 100).rounded()
                let frameDelay = max(0.02, (end - start) / 100)
                let properties = [kCGImagePropertyGIFDictionary: [kCGImagePropertyGIFDelayTime: frameDelay,
                                                                 kCGImagePropertyGIFUnclampedDelayTime: frameDelay]] as CFDictionary
                CGImageDestinationAddImage(gif, image, properties)
            } else {
                if webp == nil { webp = GleanWebPCreate(Int32(image.width), Int32(image.height)) }
                guard let webp else { throw RecordingError.writerFailed("無法建立 WebP") }
                var rgba = [UInt8](repeating: 0, count: image.width * image.height * 4)
                let ok = rgba.withUnsafeMutableBytes { bytes -> Bool in
                    guard let context = CGContext(data: bytes.baseAddress, width: image.width, height: image.height,
                                                  bitsPerComponent: 8, bytesPerRow: image.width * 4,
                                                  space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                                  bitmapInfo: CGBitmapInfo.byteOrder32Big.rawValue | CGImageAlphaInfo.premultipliedLast.rawValue) else { return false }
                    // Screen recordings are opaque; composite any alpha before importing RGBA.
                    context.setFillColor(CGColor(gray: 0, alpha: 1))
                    context.fill(CGRect(x: 0, y: 0, width: image.width, height: image.height))
                    context.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
                    return GleanWebPAdd(webp, bytes.baseAddress!.assumingMemoryBound(to: UInt8.self),
                                       Int32(image.width), Int32(image.height), Int32(image.width * 4),
                                       Int32((Double(index) * delay * 1000).rounded())) != 0
                }
                guard ok else { throw RecordingError.writerFailed("WebP 畫面編碼失敗") }
            }
            index += 1
        }
        guard index == count else { throw RecordingError.writerFailed("未能讀取完整錄影") }
        if let gif {
            guard CGImageDestinationFinalize(gif) else { throw RecordingError.writerFailed("GIF 轉檔失敗") }
        } else if let webp {
            guard GleanWebPFinish(webp, Int32((duration * 1000).rounded()), temporary.path) != 0 else {
                throw RecordingError.writerFailed("WebP 轉檔失敗")
            }
        }
        if FileManager.default.fileExists(atPath: output.path) {
            _ = try FileManager.default.replaceItemAt(output, withItemAt: temporary)
        } else {
            try FileManager.default.moveItem(at: temporary, to: output)
        }
        return output
    }
}
