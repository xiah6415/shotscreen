# Direct screenshot copy regression

Run on macOS with Command Line Tools (uses a unique private pasteboard, never the general clipboard):

```sh
swiftc -parse-as-library Sources/SuYanShot/Storage/ClipboardManager.swift Sources/SuYanShot/Storage/ImageExporter.swift scripts/screenshot-copy-test/main.swift -o /tmp/glean-direct-copy-check
/tmp/glean-direct-copy-check
```

Checks one pasteboard item with file URL plus PNG/TIFF, exact exported bytes, dimensions/alpha, distinct persistent copy exports, image-only compatibility, and unchanged clipboard on cache-write failure. This validates native pasteboard representations; it does not automate Finder or post paste keystrokes.
