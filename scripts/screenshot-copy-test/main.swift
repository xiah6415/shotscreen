import AppKit

@main struct ScreenshotCopySmoke {
    @MainActor static func main() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 37, pixelsHigh: 21,
            bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
            colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
        rep.setColor(NSColor(calibratedRed: 1, green: 0, blue: 0, alpha: 0.5), atX: 0, y: 0)
        let image = rep.cgImage!
        precondition(ClipboardManager.copy(image, format: .adaptive, to: board, exportDirectory: root))
        precondition(board.pasteboardItems?.count == 1)
        let urls = board.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as! [URL]
        precondition(urls.count == 1 && urls[0].pathExtension == "png")
        let exported = urls[0]
        let fileData = try Data(contentsOf: exported)
        precondition(fileData == board.data(forType: .png))
        precondition(board.types!.contains(ClipboardManager.adaptiveImageType))
        for type in [NSPasteboard.PasteboardType.png, .tiff] {
            let decoded = NSBitmapImageRep(data: board.data(forType: type)!)!
            precondition(decoded.pixelsWide == 37 && decoded.pixelsHigh == 21)
            precondition(abs(decoded.colorAt(x: 0, y: 0)!.alphaComponent - 0.5) < 0.02)
        }
        precondition(ClipboardManager.copy(image, format: .adaptive, to: board, exportDirectory: root))
        let next = (board.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as! [URL])[0]
        precondition(next != exported && FileManager.default.fileExists(atPath: exported.path))
        precondition(ClipboardManager.copy(image, format: .image, to: board))
        precondition(board.string(forType: .fileURL) == nil)
        precondition(board.canReadObject(forClasses: [NSImage.self], options: nil))
        // Failed cache preparation must not erase the current clipboard.
        let notDirectory = root.appendingPathComponent("not-a-directory")
        try Data([1]).write(to: notDirectory)
        board.clearContents(); board.setString("keep me", forType: .string)
        let count = board.changeCount
        precondition(!ClipboardManager.copy(image, format: .adaptive, to: board, exportDirectory: notDirectory))
        precondition(board.changeCount == count && board.string(forType: .string) == "keep me")
        print("PASS: direct adaptive copy offers one image/file item; PNG/TIFF dimensions/alpha; persistent unique files; image-only mode; failure preserves private clipboard")
    }
}
