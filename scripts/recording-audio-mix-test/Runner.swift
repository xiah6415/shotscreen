import Foundation

@main struct Runner {
    static func main() async throws {
        try await RecordingAudioMix.flatten(at: URL(fileURLWithPath: CommandLine.arguments[1]))
    }
}
