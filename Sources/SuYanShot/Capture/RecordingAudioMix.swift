import AVFoundation

/// Mix after capture, so export work cannot interfere with meeting playback.
/// Only audio is re-encoded; the recorded video is copied without quality loss.
enum RecordingAudioMix {
    static func flatten(at url: URL) async throws {
        let asset = AVURLAsset(url: url)
        let sources = try await asset.loadTracks(withMediaType: .audio)
        guard sources.count > 1 else { return }
        let folder = url.deletingLastPathComponent()
        let token = UUID().uuidString
        let audioURL = folder.appendingPathComponent(".\(token)-audio.m4a")
        let movieURL = folder.appendingPathComponent(".\(token)-mixed.mp4")
        defer {
            try? FileManager.default.removeItem(at: audioURL)
            try? FileManager.default.removeItem(at: movieURL)
        }

        let audio = AVMutableComposition()
        var levels: [AVAudioMixInputParameters] = []
        for source in sources {
            let range = try await source.load(.timeRange)
            guard let track = audio.addMutableTrack(withMediaType: .audio, preferredTrackID: kCMPersistentTrackID_Invalid) else {
                throw MixError.failed("無法建立混音音軌")
            }
            try track.insertTimeRange(range, of: source, at: range.start)
            let level = AVMutableAudioMixInputParameters(track: track)
            // Reserve headroom when both sources peak together.
            level.setVolume(1 / Float(sources.count), at: .zero)
            levels.append(level)
        }
        let mix = AVMutableAudioMix()
        mix.inputParameters = levels
        try await export(audio, preset: AVAssetExportPresetAppleM4A, to: audioURL, type: .m4a, mix: mix)

        let movie = AVMutableComposition()
        for source in try await asset.loadTracks(withMediaType: .video) {
            let range = try await source.load(.timeRange)
            guard let track = movie.addMutableTrack(withMediaType: .video, preferredTrackID: kCMPersistentTrackID_Invalid) else {
                throw MixError.failed("無法保留錄影畫面")
            }
            try track.insertTimeRange(range, of: source, at: range.start)
            track.preferredTransform = try await source.load(.preferredTransform)
        }
        let mixedAsset = AVURLAsset(url: audioURL)
        let mixedTracks = try await mixedAsset.loadTracks(withMediaType: .audio)
        guard mixedTracks.count == 1, let source = mixedTracks.first,
              let track = movie.addMutableTrack(withMediaType: .audio, preferredTrackID: kCMPersistentTrackID_Invalid) else {
            throw MixError.failed("未能產生單一音軌")
        }
        let range = try await source.load(.timeRange)
        try track.insertTimeRange(range, of: source, at: range.start)
        try await export(movie, preset: AVAssetExportPresetPassthrough, to: movieURL, type: .mp4)
        let result = AVURLAsset(url: movieURL)
        guard try await result.loadTracks(withMediaType: .audio).count == 1 else {
            throw MixError.failed("輸出音軌數量不正確")
        }
        // Keep the original intact until both export passes succeed.
        _ = try FileManager.default.replaceItemAt(url, withItemAt: movieURL)
    }

    private static func export(_ asset: AVAsset, preset: String, to url: URL, type: AVFileType,
                               mix: AVAudioMix? = nil) async throws {
        guard let session = AVAssetExportSession(asset: asset, presetName: preset) else {
            throw MixError.failed("無法建立音訊匯出工作")
        }
        session.outputURL = url
        session.outputFileType = type
        session.audioMix = mix
        await session.export()
        guard session.status == .completed else {
            throw session.error ?? MixError.failed("音訊合併未完成")
        }
    }

    private enum MixError: LocalizedError {
        case failed(String)
        var errorDescription: String? {
            switch self { case let .failed(message): "錄影音訊合併失敗：\(message)" }
        }
    }
}
