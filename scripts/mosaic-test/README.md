From repo root:

```sh
swiftc -O Sources/SuYanShot/Capture/ScrollStitcher.swift Sources/SuYanShot/Capture/MosaicStitcher.swift scripts/mosaic-test/main.swift -o /tmp/glean-mosaic-test
/tmp/glean-mosaic-test 42
```

Synthetic images only, no screen capture or scroll events. Checks native pixels across four-way/diagonal pans, backtracking, duplicate coverage, text-like content, unrelated content rejection, transparent holes, fixed header exclusion and limits. Additional seeds: 7, 1234, 99.
