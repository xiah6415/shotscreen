import AppKit
import CryptoKit

/// Clipboard history on disk: `index.json` plus one payload file per image/RTF/HTML entry,
/// in ~/Library/Application Support/SuYanShot/Clipboard. Nothing leaves the Mac.
@MainActor
final class ClipboardStore: ObservableObject {
    static let limitOptions = [50, 100, 200, 500]

    @Published private(set) var items: [ClipboardItem] = []
    @Published private(set) var tags: [ClipboardTag] = []
    @Published var isEnabled: Bool { didSet { userDefaults.set(isEnabled, forKey: Keys.enabled) } }
    /// Entries kept, not counting favourites and tagged ones, which are never trimmed.
    @Published var limit: Int {
        didSet {
            userDefaults.set(limit, forKey: Keys.limit)
            trim()
            save()
        }
    }

    @Published var agentAccessEnabled: Bool {
        didSet { userDefaults.set(agentAccessEnabled, forKey: Keys.agentEnabled); refreshAgentMemory() }
    }
    @Published var agentLimit: Int {
        didSet { userDefaults.set(agentLimit, forKey: Keys.agentLimit); refreshAgentMemory() }
    }
    @Published private(set) var agentMemoryError: String?
    let agentDirectory: URL
    private let agentExporter: ClipboardAgentExporter
    private var agentRevision = 0

    let directory: URL
    private let userDefaults: UserDefaults
    private let thumbnails = NSCache<NSUUID, NSImage>()
    private enum Keys {
        static let enabled = "clipboardEnabled"
        static let limit = "clipboardLimit"
        static let agentEnabled = "clipboardAgentEnabled"
        static let agentLimit = "clipboardAgentLimit"
    }

    init(directory: URL? = nil, userDefaults: UserDefaults = .standard, agentDirectory: URL? = nil) {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first ?? FileManager.default.temporaryDirectory
        self.directory = directory ?? base.appendingPathComponent("SuYanShot/Clipboard", isDirectory: true)
        self.userDefaults = userDefaults
        // Injected test stores must never write the real user's agent projection.
        self.agentDirectory = agentDirectory ?? (directory == nil ? ClipboardAgentPaths.directory : self.directory.appendingPathComponent("AgentClipboard", isDirectory: true))
        agentExporter = ClipboardAgentExporter(directory: self.agentDirectory)
        agentAccessEnabled = userDefaults.bool(forKey: Keys.agentEnabled)
        agentLimit = userDefaults.object(forKey: Keys.agentLimit) as? Int ?? 200
        isEnabled = false
        limit = userDefaults.object(forKey: Keys.limit) as? Int ?? 200
        try? FileManager.default.createDirectory(at: self.directory, withIntermediateDirectories: true)
        load()
        // New users decide in the welcome window; people who already have history keep recording.
        isEnabled = userDefaults.object(forKey: Keys.enabled) as? Bool ?? !items.isEmpty
        refreshAgentMemory()
    }

    private func refreshAgentMemory() {
        agentRevision += 1
        let token = agentRevision
        agentMemoryError = nil
        agentExporter.update(items: items, tags: tags, sourceDirectory: directory,
                             enabled: agentAccessEnabled, limit: agentLimit) { [weak self] error in
            Task { @MainActor in
                guard let self, self.agentRevision == token else { return }
                self.agentMemoryError = error
            }
        }
    }

    // MARK: - Adding

    func add(_ snapshot: ClipboardSnapshot) {
        let hash = Self.hash(of: snapshot)
        if let index = items.firstIndex(where: { $0.contentHash == hash }) {
            // Same content copied again: move it to the top, keep pin state and payload.
            var existing = items.remove(at: index)
            existing.createdAt = .now
            existing.sourceAppName = snapshot.sourceAppName ?? existing.sourceAppName
            existing.sourceBundleID = snapshot.sourceBundleID ?? existing.sourceBundleID
            items.insert(existing, at: 0)
            save()
            return
        }
        let item = ClipboardItem(
            id: UUID(), kind: snapshot.kind, createdAt: .now, text: snapshot.text, fileURLs: snapshot.fileURLs,
            hasRTF: snapshot.rtf != nil, hasHTML: snapshot.html != nil, imagePixelSize: snapshot.imagePixelSize,
            sourceAppName: snapshot.sourceAppName, sourceBundleID: snapshot.sourceBundleID, contentHash: hash)
        write(snapshot.rtf, for: item.id, ext: "rtf")
        write(snapshot.html, for: item.id, ext: "html")
        write(snapshot.png, for: item.id, ext: "png")
        items.insert(item, at: 0)
        trim()
        save()
    }

    /// Pasting an entry makes it the most recent one.
    func bump(_ id: UUID) {
        guard let index = items.firstIndex(where: { $0.id == id }) else { return }
        var item = items.remove(at: index)
        item.createdAt = .now
        items.insert(item, at: 0)
        save()
    }

    func togglePin(_ id: UUID) {
        guard let index = items.firstIndex(where: { $0.id == id }) else { return }
        items[index].pinned.toggle()
        trim()
        save()
    }

    func delete(_ id: UUID) {
        guard let index = items.firstIndex(where: { $0.id == id }) else { return }
        removePayloads(for: items.remove(at: index))
        save()
    }

    /// Keeps favourites and tagged entries.
    func clearUnkept() {
        items.filter { !$0.isKept }.forEach(removePayloads)
        items.removeAll { !$0.isKept }
        save()
    }

    // MARK: - Tags

    func tag(_ id: UUID) -> ClipboardTag? { tags.first { $0.id == id } }

    /// Creates a tag (or returns the existing one with the same name), optionally adding it to an entry.
    @discardableResult
    func createTag(named rawName: String, addingTo itemID: UUID? = nil) -> ClipboardTag? {
        let name = rawName.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty else { return nil }
        let tag = tags.first { $0.name.caseInsensitiveCompare(name) == .orderedSame }
            ?? ClipboardTag(id: UUID(), name: name, colorIndex: tags.count)
        if !tags.contains(where: { $0.id == tag.id }) {
            tags.append(tag)
            saveTags()
        }
        if let itemID, let index = items.firstIndex(where: { $0.id == itemID }), !items[index].tags.contains(tag.id) {
            items[index].tagIDs = items[index].tags + [tag.id]
            save()
        }
        return tag
    }

    func renameTag(_ id: UUID, to rawName: String) {
        let name = rawName.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty, let index = tags.firstIndex(where: { $0.id == id }) else { return }
        tags[index].name = name
        saveTags()
    }

    /// Removes the tag from every entry; the entries themselves stay.
    func deleteTag(_ id: UUID) {
        tags.removeAll { $0.id == id }
        for index in items.indices where items[index].tags.contains(id) {
            let remaining = items[index].tags.filter { $0 != id }
            items[index].tagIDs = remaining.isEmpty ? nil : remaining
        }
        saveTags()
        trim()
        save()
    }

    func toggleTag(_ tagID: UUID, on itemID: UUID) {
        guard let index = items.firstIndex(where: { $0.id == itemID }) else { return }
        let current = items[index].tags
        let updated = current.contains(tagID) ? current.filter { $0 != tagID } : current + [tagID]
        items[index].tagIDs = updated.isEmpty ? nil : updated
        trim()
        save()
    }

    // MARK: - Payloads

    func payload(_ id: UUID, ext: String) -> Data? { try? Data(contentsOf: payloadURL(id, ext: ext)) }

    func thumbnail(for item: ClipboardItem) -> NSImage? {
        if let cached = thumbnails.object(forKey: item.id as NSUUID) { return cached }
        guard item.kind == .image, let data = payload(item.id, ext: "png"),
              let source = CGImageSourceCreateWithData(data as CFData, nil),
              let thumb = CGImageSourceCreateThumbnailAtIndex(source, 0, [
                  kCGImageSourceCreateThumbnailFromImageAlways: true,
                  kCGImageSourceThumbnailMaxPixelSize: 480
              ] as CFDictionary) else { return nil }
        let image = NSImage(cgImage: thumb, size: NSSize(width: thumb.width, height: thumb.height))
        thumbnails.setObject(image, forKey: item.id as NSUUID)
        return image
    }

    private func payloadURL(_ id: UUID, ext: String) -> URL { directory.appendingPathComponent("\(id.uuidString).\(ext)") }

    private func write(_ data: Data?, for id: UUID, ext: String) {
        guard let data else { return }
        try? data.write(to: payloadURL(id, ext: ext), options: .atomic)
    }

    private func removePayloads(for item: ClipboardItem) {
        for ext in ["rtf", "html", "png"] { try? FileManager.default.removeItem(at: payloadURL(item.id, ext: ext)) }
        thumbnails.removeObject(forKey: item.id as NSUUID)
    }

    // MARK: - Persistence

    private var indexURL: URL { directory.appendingPathComponent("index.json") }
    private var tagsURL: URL { directory.appendingPathComponent("tags.json") }

    private func load() {
        if let data = try? Data(contentsOf: tagsURL), let decoded = try? JSONDecoder().decode([ClipboardTag].self, from: data) {
            tags = decoded
        }
        guard let data = try? Data(contentsOf: indexURL),
              let decoded = try? JSONDecoder().decode([ClipboardItem].self, from: data) else { return }
        items = decoded
    }

    private func saveTags() {
        guard let data = try? JSONEncoder().encode(tags) else { return }
        try? data.write(to: tagsURL, options: .atomic)
        refreshAgentMemory()
    }

    private func save() {
        guard let data = try? JSONEncoder().encode(items) else { return }
        try? data.write(to: indexURL, options: .atomic)
        refreshAgentMemory()
    }

    private func trim() {
        var unpinned = 0
        var kept: [ClipboardItem] = []
        for item in items {
            if item.isKept { kept.append(item); continue }
            unpinned += 1
            if unpinned <= limit { kept.append(item) } else { removePayloads(for: item) }
        }
        items = kept
    }

    static func hash(of snapshot: ClipboardSnapshot) -> String {
        var hasher = SHA256()
        hasher.update(data: Data(snapshot.kind.rawValue.utf8))
        switch snapshot.kind {
        case .text, .richText: hasher.update(data: Data((snapshot.text ?? "").utf8))
        case .image: hasher.update(data: snapshot.png ?? Data())
        case .file: hasher.update(data: Data((snapshot.fileURLs ?? []).map(\.path).joined(separator: "\n").utf8))
        }
        return hasher.finalize().map { String(format: "%02x", $0) }.joined()
    }
}
