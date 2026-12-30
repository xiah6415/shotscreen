import AppKit

enum ScreenshotCopyFormat: String, CaseIterable {
    case image, adaptive
    static let preferenceKey = "screenshotCopyFormat"
    var title: String { self == .image ? "僅圖片" : "自適應（圖片與檔案）" }
}

enum ClipboardManager {
    enum CopyError: LocalizedError {
        case failed
        var errorDescription: String? { "無法複製圖片。請從預覽儲存後再試一次。" }
    }

    // Preserve image history for our own mixed-format copies; generic file copies remain file entries.
    static let adaptiveImageType = NSPasteboard.PasteboardType("local.suyanshot.adaptive-image")

    @discardableResult
    static func copy(text: String) -> Bool {
        let pasteboard = NSPasteboard.general
        pasteboard.clearContents()
        return pasteboard.setString(text, forType: .string)
    }

    /// Prepare the file before changing the clipboard. Finder receives a file URL, image apps receive PNG/TIFF.
    @discardableResult
    static func copy(_ image: CGImage, format: ScreenshotCopyFormat? = nil,
                     to pasteboard: NSPasteboard = .general, exportDirectory: URL? = nil) -> Bool {
        let selected = format ?? ScreenshotCopyFormat(rawValue: UserDefaults.standard.string(forKey: ScreenshotCopyFormat.preferenceKey) ?? "") ?? .image
        let object: NSPasteboardWriting
        if selected == .adaptive {
            let base = exportDirectory ?? (FileManager.default.urls(for: .cachesDirectory, in: .userDomainMask).first
                ?? FileManager.default.temporaryDirectory).appendingPathComponent("SuYanShot/ClipboardExports/Copies", isDirectory: true)
            let directory = base.appendingPathComponent(UUID().uuidString, isDirectory: true)
            do {
                let url = try ImageExporter().exportPNG(image, to: directory)
                let png = try Data(contentsOf: url)
                let item = NSPasteboardItem()
                item.setString(url.absoluteString, forType: .fileURL)
                item.setData(png, forType: .png)
                if let tiff = NSBitmapImageRep(cgImage: image).tiffRepresentation { item.setData(tiff, forType: .tiff) }
                item.setString("1", forType: adaptiveImageType)
                object = item
            } catch {
                try? FileManager.default.removeItem(at: directory)
                return false
            }
        } else {
            object = NSImage(cgImage: image, size: .zero)
        }
        pasteboard.clearContents()
        return pasteboard.writeObjects([object])
    }
}
