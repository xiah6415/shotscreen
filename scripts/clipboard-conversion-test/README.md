Run from the repository root (Command Line Tools are sufficient):

```sh
swiftc -parse-as-library Sources/SuYanShot/Clipboard/ClipboardItem.swift Sources/SuYanShot/Clipboard/ClipboardStore.swift Sources/SuYanShot/Clipboard/ClipboardAgentMemory.swift Sources/SuYanShot/Clipboard/ClipboardImage.swift Sources/SuYanShot/Clipboard/Paster.swift Sources/SuYanShot/Storage/ImageExporter.swift scripts/clipboard-conversion-test/main.swift -o /tmp/glean-conversion-test
/tmp/glean-conversion-test
```

Uses a unique private pasteboard and temporary history/export directories. Does not access the user's clipboard or history. Verifies file URL/PNG/TIFF formats, exact exported PNG bytes, alpha, dimensions, EXIF orientation, full-resolution images above 16384 pixels, export lifetime after history deletion, and unchanged clipboard for missing/corrupt/multiple-file input. Includes a plain-text regression check.

Adaptive coverage: image and file inputs each publish exactly one pasteboard item with PNG, TIFF and a readable file URL. File input keeps its original URL. A missing adaptive source leaves the private clipboard unchanged.
