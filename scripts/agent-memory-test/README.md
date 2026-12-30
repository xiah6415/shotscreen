# AI clipboard memory regression

```sh
swiftc -parse-as-library Sources/SuYanShot/Clipboard/ClipboardItem.swift Sources/SuYanShot/Clipboard/ClipboardStore.swift Sources/SuYanShot/Clipboard/ClipboardAgentMemory.swift Sources/SuYanShot/Clipboard/ClipboardAgentCLI.swift scripts/agent-memory-test/main.swift -o /tmp/glean-agent-memory-check
/tmp/glean-agent-memory-check
```

Uses only synthetic history, a temporary export directory and isolated UserDefaults. Checks opt-in and synchronous disable/revocation, stale-write races, full-text/tag/app search, Unicode paging, image files, read-only commands and scope, symlink rejection, owner-only permissions, cleanup, prevention of overlapping history/export paths and Store enable/tag/delete integration. Never reads or writes the system clipboard or real history.
