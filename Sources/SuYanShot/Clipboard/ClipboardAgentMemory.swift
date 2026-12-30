import Foundation

/// The agent interface uses a private, separate projection, never the editable history store.
enum ClipboardAgentPaths {
    static var directory: URL {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? FileManager.default.temporaryDirectory
        return base.appendingPathComponent("SuYanShot/AgentClipboard", isDirectory: true)
    }
}

struct ClipboardAgentEntry: Codable {
    var id: UUID
    var kind: String
    var createdAt: Date
    var pinned: Bool
    var tags: [String]
    var sourceAppName: String?
    var preview: String
    var textLength: Int?
    var pixelWidth: Int?
    var pixelHeight: Int?
}

struct ClipboardAgentManifest: Codable {
    var schemaVersion = 1
    var updatedAt: Date
    var entries: [ClipboardAgentEntry]
}

/// Serial writes with revision cancellation. Disabling waits for cleanup so an older job cannot restore access.
final class ClipboardAgentExporter: @unchecked Sendable {
    let directory: URL
    private let queue = DispatchQueue(label: "SuYanShot.agent-memory", qos: .utility)
    private let lock = NSLock()
    private var revision = 0

    init(directory: URL) { self.directory = directory }

    func update(items: [ClipboardItem], tags: [ClipboardTag], sourceDirectory: URL,
                enabled: Bool, limit: Int, completion: @escaping @Sendable (String?) -> Void) {
        let target = directory.standardizedFileURL.path
        let source = sourceDirectory.standardizedFileURL.path
        guard source != target, !source.hasPrefix(target + "/") else {
            completion("AI 副本目錄不能覆蓋原始剪貼簿紀錄。")
            return
        }
        lock.lock()
        revision += 1
        let token = revision
        lock.unlock()
        guard enabled else {
            var failure: String?
            queue.sync {
                do {
                    if FileManager.default.fileExists(atPath: directory.path) { try FileManager.default.removeItem(at: directory) }
                } catch { failure = "無法移除 AI 剪貼記憶副本，請檢查本機檔案權限。" }
            }
            completion(failure)
            return
        }
        let selected = Array(items.filter { $0.kind != .file }.prefix(max(1, min(limit, 500))))
        queue.async { [self] in
            guard current(token) else { return }
            do {
                try privateDirectory(directory)
                let payloads = directory.appendingPathComponent("items", isDirectory: true)
                try privateDirectory(payloads)
                var entries: [ClipboardAgentEntry] = []
                var retained: Set<String> = []
                for item in selected {
                    guard current(token) else { return }
                    let isImage = item.kind == .image
                    let filename = item.id.uuidString + (isImage ? ".png" : ".txt")
                    let destination = payloads.appendingPathComponent(filename)
                    guard !isSymlink(destination) else { throw CocoaError(.fileWriteNoPermission) }
                    if isImage {
                        let source = sourceDirectory.appendingPathComponent(filename)
                        guard FileManager.default.fileExists(atPath: source.path) else { continue }
                        if !FileManager.default.fileExists(atPath: destination.path) {
                            try Data(contentsOf: source).write(to: destination, options: .atomic)
                        }
                    } else {
                        let text = item.text ?? ""
                        if !FileManager.default.fileExists(atPath: destination.path) {
                            try Data(text.utf8).write(to: destination, options: .atomic)
                        }
                    }
                    try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: destination.path)
                    retained.insert(filename)
                    entries.append(ClipboardAgentEntry(id: item.id, kind: isImage ? "image" : "text",
                        createdAt: item.createdAt, pinned: item.pinned,
                        tags: item.tags.compactMap { id in tags.first { $0.id == id }?.name },
                        sourceAppName: item.sourceAppName, preview: isImage ? "圖片" : String((item.text ?? "").prefix(240)),
                        textLength: isImage ? nil : (item.text ?? "").count,
                        pixelWidth: item.imagePixelSize.map { Int($0.width) },
                        pixelHeight: item.imagePixelSize.map { Int($0.height) }))
                }
                let encoder = JSONEncoder()
                encoder.dateEncodingStrategy = .iso8601
                encoder.outputFormatting = [.sortedKeys]
                let data = try encoder.encode(ClipboardAgentManifest(updatedAt: .now, entries: entries))
                // Hold the revision lock only for publication; disable cannot be followed by a stale manifest.
                lock.lock()
                do {
                    if revision != token { lock.unlock(); return }
                    let manifest = directory.appendingPathComponent("index.json")
                    guard !isSymlink(manifest) else { throw CocoaError(.fileWriteNoPermission) }
                    try data.write(to: manifest, options: .atomic)
                    try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: manifest.path)
                    lock.unlock()
                } catch { lock.unlock(); throw error }
                for file in try FileManager.default.contentsOfDirectory(at: payloads, includingPropertiesForKeys: nil)
                    where !retained.contains(file.lastPathComponent) {
                    try FileManager.default.removeItem(at: file)
                }
                if current(token) { completion(nil) }
            } catch {
                guard current(token) else { return }
                try? FileManager.default.removeItem(at: directory)
                completion("無法準備 AI 剪貼記憶，請檢查本機檔案權限後重新開啟。")
            }
        }
    }

    /// Used for deterministic tests and clean shutdown; no history/clipboard access.
    func waitUntilIdle() { queue.sync {} }

    private func current(_ token: Int) -> Bool {
        lock.lock(); defer { lock.unlock() }
        return token == revision
    }

    private func isSymlink(_ url: URL) -> Bool {
        (try? url.resourceValues(forKeys: [.isSymbolicLinkKey]).isSymbolicLink) == true
    }

    private func privateDirectory(_ url: URL) throws {
        guard !isSymlink(url) else { throw CocoaError(.fileWriteNoPermission) }
        try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: url.path)
    }
}

struct ClipboardAgentReader {
    let directory: URL

    func manifest() throws -> ClipboardAgentManifest {
        try checkedDirectory(directory)
        let path = directory.appendingPathComponent("index.json")
        guard FileManager.default.fileExists(atPath: path.path) else { throw ClipboardAgentError.disabled }
        try regularFile(path)
        let decoder = JSONDecoder(); decoder.dateDecodingStrategy = .iso8601
        let result = try decoder.decode(ClipboardAgentManifest.self, from: Data(contentsOf: path))
        guard result.schemaVersion == 1, result.entries.count <= 500,
              Set(result.entries.map(\.id)).count == result.entries.count,
              result.entries.allSatisfy({ $0.kind == "text" || $0.kind == "image" }) else { throw ClipboardAgentError.unavailable }
        return result
    }

    func payload(for entry: ClipboardAgentEntry) throws -> URL {
        let folder = directory.appendingPathComponent("items", isDirectory: true)
        try checkedDirectory(folder)
        let url = folder.appendingPathComponent(entry.id.uuidString + (entry.kind == "image" ? ".png" : ".txt"))
        try regularFile(url)
        return url
    }

    func text(for entry: ClipboardAgentEntry) throws -> String {
        let url = try payload(for: entry)
        let size = try url.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? 0
        guard size <= 8_000_000 else { throw ClipboardAgentError.unavailable }
        return try String(contentsOf: url, encoding: .utf8)
    }

    private func checkedDirectory(_ url: URL) throws {
        guard FileManager.default.fileExists(atPath: url.path) else { throw ClipboardAgentError.disabled }
        let info = try url.resourceValues(forKeys: [.isSymbolicLinkKey, .isDirectoryKey])
        guard info.isDirectory == true, info.isSymbolicLink != true else { throw ClipboardAgentError.unavailable }
    }

    private func regularFile(_ url: URL) throws {
        let info = try url.resourceValues(forKeys: [.isSymbolicLinkKey, .isRegularFileKey])
        guard info.isRegularFile == true, info.isSymbolicLink != true else { throw ClipboardAgentError.unavailable }
    }
}

enum ClipboardAgentError: LocalizedError {
    case disabled, unavailable, arguments, notFound
    var errorDescription: String? {
        switch self {
        case .disabled: "AI 剪貼記憶未開啟或尚未準備完成。請在拾光設定中開啟。"
        case .unavailable: "AI 剪貼記憶副本暫時無法讀取。"
        case .arguments: "指令格式不正確，請使用 --agent-clipboard help。"
        case .notFound: "找不到這筆可讀取紀錄，可能已刪除或超出分享範圍。"
        }
    }
}
