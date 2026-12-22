import Foundation

/// Compatibility entry point for callers that save GIF next to the original recording.
enum GIFExporter {
    static let maxFrames = AnimatedRecordingExporter.maxFrames

    static func export(_ video: URL, frameRate: Double = 12, maxWidth: CGFloat = 800) async throws -> URL {
        try await AnimatedRecordingExporter.export(video,
            to: video.deletingPathExtension().appendingPathExtension("gif"), format: .gif,
            frameRate: frameRate, maxDimension: maxWidth)
    }
}
