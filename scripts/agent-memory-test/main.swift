import AppKit

@main struct AgentMemorySmoke {
    static func check(_ condition: @autoclosure () throws -> Bool) throws { let result = try condition(); precondition(result) }
    @MainActor static func main() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let source = root.appendingPathComponent("history")
        let shared = root.appendingPathComponent("agent")
        try FileManager.default.createDirectory(at: source, withIntermediateDirectories: true)
        let writer = ClipboardAgentExporter(directory: shared)
        let reader = ClipboardAgentReader(directory: shared)
        let text = ClipboardItem(id: UUID(), kind: .richText, createdAt: .now,
            text: String(repeating: "字", count: 300) + " HiddenNeedle 結尾", contentHash: "text")
        let tag = ClipboardTag(id: UUID(), name: "合成標籤", colorIndex: 0)
        var image = ClipboardItem(id: UUID(), kind: .image, createdAt: .now,
            imagePixelSize: CGSize(width: 2, height: 3), sourceAppName: "SyntheticPreview", contentHash: "image")
        image.tagIDs = [tag.id]
        let file = ClipboardItem(id: UUID(), kind: .file, createdAt: .now,
            fileURLs: [root.appendingPathComponent("private-document")], contentHash: "file")
        let bitmap = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 2, pixelsHigh: 3, bitsPerSample: 8,
            samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
        let png = bitmap.representation(using: .png, properties: [:])!
        let original = source.appendingPathComponent(image.id.uuidString + ".png")
        try png.write(to: original)
        let invalidWriter = ClipboardAgentExporter(directory: source)
        invalidWriter.update(items: [], tags: [], sourceDirectory: source, enabled: false, limit: 200) { _ in }
        try check(FileManager.default.fileExists(atPath: original.path))
        writer.update(items: [text,image,file], tags: [tag], sourceDirectory: source, enabled: false, limit: 200) { _ in }
        try check((try ClipboardAgentCLI.response(["status"], reader: reader))["enabled"] as? Bool == false)
        writer.update(items: [text,image,file], tags: [tag], sourceDirectory: source, enabled: true, limit: 200) { _ in }
        writer.waitUntilIdle()
        let manifest = try reader.manifest()
        try check(manifest.entries.count == 2 && manifest.entries[0].kind == "text")
        let search = try ClipboardAgentCLI.response(["search","hiddenneedle"], reader: reader)
        try check(search["count"] as? Int == 1) // Search beyond preview and case-insensitive.
        try check((try ClipboardAgentCLI.response(["search","合成標籤"], reader: reader))["count"] as? Int == 1)
        try check((try ClipboardAgentCLI.response(["search","syntheticpreview"], reader: reader))["count"] as? Int == 1)
        let page = try ClipboardAgentCLI.response(["get",text.id.uuidString,"--offset","300","--max-chars","7"], reader: reader)
        let pageEntry = page["entry"] as! [String: Any]
        try check(pageEntry["text"] as? String == " Hidden")
        try check(pageEntry["hasMore"] as? Bool == true)
        let picture = try ClipboardAgentCLI.response(["get",image.id.uuidString], reader: reader)["entry"] as! [String: Any]
        let exported = URL(fileURLWithPath: picture["imagePath"] as! String)
        try check(try Data(contentsOf: exported) == png)
        try check(NSBitmapImageRep(data: try Data(contentsOf: exported))?.pixelsHigh == 3)
        for (url,mode) in [(shared,0o700),(shared.appendingPathComponent("index.json"),0o600),(exported,0o600)] {
            let permissions = try FileManager.default.attributesOfItem(atPath: url.path)[.posixPermissions] as! NSNumber
            try check(permissions.intValue & 0o777 == mode)
        }
        for bad in [["delete",text.id.uuidString],["recent","--limit","51"],["get","../../history"],["get",file.id.uuidString]] {
            do { _ = try ClipboardAgentCLI.response(bad, reader: reader); fatalError("Should reject invalid/out-of-scope request") } catch { }
        }
        // No payload path supplied by clipboard content can escape the projection; reject a replaced symlink too.
        let textPath = shared.appendingPathComponent("items/" + text.id.uuidString + ".txt")
        try FileManager.default.removeItem(at: textPath)
        try FileManager.default.createSymbolicLink(at: textPath, withDestinationURL: original)
        do { _ = try reader.text(for: manifest.entries[0]); fatalError("Symlink should fail") } catch { }
        try FileManager.default.removeItem(at: textPath)
        writer.update(items: [image], tags: [tag], sourceDirectory: source, enabled: true, limit: 1) { _ in }
        writer.waitUntilIdle()
        try check(try reader.manifest().entries.count == 1)
        try check(!FileManager.default.fileExists(atPath: textPath.path))
        for _ in 0..<20 {
            writer.update(items: [text,image], tags: [tag], sourceDirectory: source, enabled: true, limit: 200) { _ in }
        }
        writer.update(items: [], tags: [], sourceDirectory: source, enabled: false, limit: 200) { _ in }
        writer.waitUntilIdle()
        try check(!FileManager.default.fileExists(atPath: shared.path))
        try check(try Data(contentsOf: original) == png)

        // Store integration: enabling includes already-stored history; later tags/deletion and opt-out propagate.
        let suiteName = "GleanAgentTest-" + UUID().uuidString
        let defaults = UserDefaults(suiteName: suiteName)!
        defer { defaults.removePersistentDomain(forName: suiteName) }
        let store = ClipboardStore(directory: source.appendingPathComponent("store"), userDefaults: defaults, agentDirectory: shared)
        store.add(ClipboardSnapshot(kind: .text, text: "existing synthetic record"))
        store.agentAccessEnabled = true
        for _ in 0..<50 {
            if (try? reader.manifest().entries.count) == 1 { break }
            try await Task.sleep(for: .milliseconds(50))
        }
        let existing = try reader.manifest().entries[0]
        try check(try reader.text(for: existing) == "existing synthetic record")
        store.createTag(named: "new tag", addingTo: existing.id)
        for _ in 0..<50 {
            if (try? reader.manifest().entries[0].tags.contains("new tag")) == true { break }
            try await Task.sleep(for: .milliseconds(50))
        }
        try check(try reader.manifest().entries[0].tags.contains("new tag"))
        store.delete(existing.id)
        for _ in 0..<50 {
            if (try? reader.manifest().entries.isEmpty) == true { break }
            try await Task.sleep(for: .milliseconds(50))
        }
        try check(try reader.manifest().entries.isEmpty)
        store.agentAccessEnabled = false
        try check(!FileManager.default.fileExists(atPath: shared.path))
        print("PASS: opt-in projection, text/image scope, full-text/tag/app search, Unicode pagination, image paths, private permissions, read-only arguments, symlink rejection, limit/deletion cleanup, disable race, and live store integration; synthetic history only")
    }
}
