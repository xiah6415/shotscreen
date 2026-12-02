import AppKit
import Carbon.HIToolbox
import UniformTypeIdentifiers

enum ClipboardPasteMode {
    case original, plainText, image, file, adaptive
}

/// Puts a history entry back on the pasteboard and, when allowed, presses ⌘V in the frontmost app.
@MainActor
enum Paster {
    /// Returns the pasteboard change count of the write, so the monitor can ignore it.
    @discardableResult
    static func write(_ item: ClipboardItem, from store: ClipboardStore, plainText: Bool = false, to pasteboard: NSPasteboard = .general) -> Int {
        pasteboard.clearContents()
        switch item.kind {
        case .text:
            pasteboard.setString(item.text ?? "", forType: .string)
        case .richText:
            pasteboard.setString(item.text ?? "", forType: .string)
            if !plainText {
                if item.hasRTF, let rtf = store.payload(item.id, ext: "rtf") { pasteboard.setData(rtf, forType: .rtf) }
                if item.hasHTML, let html = store.payload(item.id, ext: "html") { pasteboard.setData(html, forType: .html) }
            }
        case .image:
            if let png = store.payload(item.id, ext: "png") {
                pasteboard.setData(png, forType: .png)
                // Some apps only read TIFF.
                if let tiff = NSBitmapImageRep(data: png)?.tiffRepresentation { pasteboard.setData(tiff, forType: .tiff) }
            }
        case .file:
            pasteboard.writeObjects((item.fileURLs ?? []) as [NSURL])
        }
        return pasteboard.changeCount
    }

    /// Prepare conversion before touching the clipboard; a missing file must not erase a user's copy.
    @discardableResult
    static func writeConverted(_ item: ClipboardItem, from store: ClipboardStore,
                               mode: ClipboardPasteMode, to pasteboard: NSPasteboard = .general,
                               exportDirectory: URL? = nil) throws -> Int {
        let object = NSPasteboardItem()
        let conversion = mode == .adaptive ? (item.kind == .image ? ClipboardPasteMode.file : .image) : mode
        switch conversion {
        case .file:
            guard item.kind == .image, let png = store.payload(item.id, ext: "png"),
                  ClipboardImage.decode(png) != nil else { throw ConversionError.unavailable }
            // Keep exported files separate from history payloads: trimming history must not break a pending paste.
            let base = FileManager.default.urls(for: .cachesDirectory, in: .userDomainMask).first
                ?? FileManager.default.temporaryDirectory
            let directory = (exportDirectory ?? base.appendingPathComponent("SuYanShot/ClipboardExports", isDirectory: true))
                .appendingPathComponent(item.id.uuidString, isDirectory: true)
            let url = directory.appendingPathComponent(ImageExporter().defaultFilename(at: item.createdAt))
            if !FileManager.default.fileExists(atPath: url.path) {
                try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
                try png.write(to: url, options: .atomic)
            }
            object.setString(url.absoluteString, forType: .fileURL)
            if mode == .adaptive { addImage(png, to: object) }
        case .image:
            guard item.kind == .file, let urls = item.fileURLs, urls.count == 1,
                  let url = urls.first, url.isFileURL,
                  UTType(filenameExtension: url.pathExtension)?.conforms(to: .image) == true,
                  let source = CGImageSourceCreateWithURL(url as CFURL, nil),
                  CGImageSourceGetCount(source) == 1,
                  let data = try? Data(contentsOf: url), let image = ClipboardImage.decode(data, fullResolution: true),
                  let png = NSBitmapImageRep(cgImage: image).representation(using: .png, properties: [:])
            else { throw ConversionError.unavailable }
            addImage(png, to: object)
            if mode == .adaptive { object.setString(url.absoluteString, forType: .fileURL) }
        case .adaptive:
            throw ConversionError.unavailable
        case .original, .plainText:
            return write(item, from: store, plainText: mode == .plainText, to: pasteboard)
        }
        pasteboard.clearContents()
        guard pasteboard.writeObjects([object]) else { throw ConversionError.writeFailed }
        return pasteboard.changeCount
    }

    /// One item with alternate representations: recipients choose without seeing two attachments.
    private static func addImage(_ png: Data, to object: NSPasteboardItem) {
        object.setData(png, forType: .png)
        if let tiff = NSBitmapImageRep(data: png)?.tiffRepresentation { object.setData(tiff, forType: .tiff) }
    }

    static func canPasteAsImage(_ item: ClipboardItem) -> Bool {
        guard item.kind == .file, let urls = item.fileURLs, urls.count == 1, let url = urls.first else { return false }
        return url.isFileURL && UTType(filenameExtension: url.pathExtension)?.conforms(to: .image) == true
    }

    enum ConversionError: LocalizedError {
        case unavailable, writeFailed
        var errorDescription: String? {
            switch self {
            case .unavailable: "無法轉換，請確認原始圖片仍存在且可讀取。貼上為圖片一次支援一個靜態圖片檔。"
            case .writeFailed: "無法寫入剪貼簿，請再試一次。"
            }
        }
    }

    /// Synthesizes ⌘V. Needs Accessibility permission.
    static func pressPaste() {
        let source = CGEventSource(stateID: .combinedSessionState)
        let keyCode = CGKeyCode(kVK_ANSI_V)
        for keyDown in [true, false] {
            guard let event = CGEvent(keyboardEventSource: source, virtualKey: keyCode, keyDown: keyDown) else { continue }
            event.flags = .maskCommand
            event.post(tap: .cghidEventTap)
        }
    }
}
