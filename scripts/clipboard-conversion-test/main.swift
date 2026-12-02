import AppKit

// Uses a private pasteboard and a temporary store, never the user's clipboard/history.
@main struct ConversionSmoke {
    @MainActor static func main() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let defaults = UserDefaults(suiteName: "GleanConversionTest-\(UUID())")!
        let store = ClipboardStore(directory: root.appendingPathComponent("history"), userDefaults: defaults)
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 37, pixelsHigh: 21,
            bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
            colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
        rep.setColor(NSColor(calibratedRed: 1, green: 0, blue: 0, alpha: 0.5), atX: 0, y: 0)
        let png = rep.representation(using: .png, properties: [:])!
        store.add(ClipboardSnapshot(kind: .image, png: png, imagePixelSize: CGSize(width: 37, height: 21)))
        let image = store.items[0]
        let exports = root.appendingPathComponent("exports")
        try Paster.writeConverted(image, from: store, mode: .file, to: board, exportDirectory: exports)
        let urls = board.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as! [URL]
        precondition(urls.count == 1 && urls[0].pathExtension == "png")
        let saved = try Data(contentsOf: urls[0])
        precondition(saved == png)
        precondition(board.data(forType: .png) == nil)
        let exported = urls[0]
        store.add(ClipboardSnapshot(kind: .file, fileURLs: [exported]))
        let file = store.items[0]
        precondition(Paster.canPasteAsImage(file))
        try Paster.writeConverted(file, from: store, mode: .image, to: board)
        for type in [NSPasteboard.PasteboardType.png, .tiff] {
            let decoded = NSBitmapImageRep(data: board.data(forType: type)!)!
            precondition(decoded.pixelsWide == 37 && decoded.pixelsHigh == 21)
            precondition(abs(decoded.colorAt(x: 0, y: 0)!.alphaComponent - 0.5) < 0.02)
        }
        precondition(board.string(forType: .fileURL) == nil)
        // Adaptive supplies alternate formats on ONE item, in both source directions.
        for entry in [image, file] {
            try Paster.writeConverted(entry, from: store, mode: .adaptive, to: board, exportDirectory: exports)
            precondition(board.pasteboardItems?.count == 1)
            let adaptiveURLs = board.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as! [URL]
            precondition(adaptiveURLs.count == 1 && FileManager.default.fileExists(atPath: adaptiveURLs[0].path))
            if entry.kind == .file { precondition(adaptiveURLs[0] == exported) }
            for type in [NSPasteboard.PasteboardType.png, .tiff] {
                let decoded = NSBitmapImageRep(data: board.data(forType: type)!)!
                precondition(decoded.pixelsWide == 37 && decoded.pixelsHigh == 21)
                precondition(abs(decoded.colorAt(x: 0, y: 0)!.alphaComponent - 0.5) < 0.02)
            }
        }
        store.delete(image.id)
        precondition(FileManager.default.fileExists(atPath: exported.path))
        try FileManager.default.removeItem(at: exported)
        board.clearContents(); board.setString("keep me", forType: .string)
        let count = board.changeCount
        do {
            try Paster.writeConverted(file, from: store, mode: .image, to: board)
            fatalError("Missing file should fail")
        } catch {
            precondition(board.changeCount == count && board.string(forType: .string) == "keep me")
        }
        do {
            try Paster.writeConverted(file, from: store, mode: .adaptive, to: board)
            fatalError("Missing adaptive source should fail")
        } catch { precondition(board.changeCount == count) }
        store.add(ClipboardSnapshot(kind: .file, fileURLs: [exported, exported]))
        precondition(!Paster.canPasteAsImage(store.items[0]))
        do {
            try Paster.writeConverted(store.items[0], from: store, mode: .image, to: board)
            fatalError("Multiple files should fail")
        } catch { precondition(board.changeCount == count) }
        // Invalid image bytes must preserve the previous clipboard too.
        let corrupt = root.appendingPathComponent("corrupt.png")
        try Data("not an image".utf8).write(to: corrupt)
        store.add(ClipboardSnapshot(kind: .file, fileURLs: [corrupt]))
        do {
            try Paster.writeConverted(store.items[0], from: store, mode: .image, to: board)
            fatalError("Corrupt image should fail")
        } catch { precondition(board.changeCount == count) }
        // Full-resolution conversion must not inherit the annotation reader's 16384-pixel cap.
        let wide = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 17000, pixelsHigh: 2,
            bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
            colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
        let wideURL = root.appendingPathComponent("wide.png")
        try wide.representation(using: .png, properties: [:])!.write(to: wideURL)
        store.add(ClipboardSnapshot(kind: .file, fileURLs: [wideURL]))
        try Paster.writeConverted(store.items[0], from: store, mode: .image, to: board)
        precondition(NSBitmapImageRep(data: board.data(forType: .png)!)!.pixelsWide == 17000)
        // A JPEG carrying camera orientation must be upright after conversion.
        let jpegURL = root.appendingPathComponent("photo.jpg")
        let destination = CGImageDestinationCreateWithURL(jpegURL as CFURL, "public.jpeg" as CFString, 1, nil)!
        CGImageDestinationAddImage(destination, rep.cgImage!, [kCGImagePropertyOrientation: 6] as CFDictionary)
        precondition(CGImageDestinationFinalize(destination))
        store.add(ClipboardSnapshot(kind: .file, fileURLs: [jpegURL]))
        try Paster.writeConverted(store.items[0], from: store, mode: .image, to: board)
        let oriented = NSBitmapImageRep(data: board.data(forType: .png)!)!
        precondition(oriented.pixelsWide == 21 && oriented.pixelsHigh == 37)
        store.add(ClipboardSnapshot(kind: .richText, text: "hello", rtf: Data("rtf".utf8)))
        try Paster.writeConverted(store.items[0], from: store, mode: .plainText, to: board)
        precondition(board.string(forType: .string) == "hello" && board.data(forType: .rtf) == nil)
        print("PASS: adaptive single-item image/file representations; image → file → image, PNG/TIFF, size/alpha, export lifetime, missing/multiple/corrupt files, full resolution, JPEG orientation, plain text; private clipboard only")
    }
}
