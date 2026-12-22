From repo root:

```sh
swiftc -parse-as-library Sources/SuYanShot/Annotation/AnnotationModel.swift Sources/SuYanShot/Annotation/AnnotationEditorState.swift Sources/SuYanShot/Annotation/AnnotationRenderer.swift Sources/SuYanShot/OCR/TextRecognitionService.swift scripts/composition-test/main.swift -o /tmp/glean-composition-test
/tmp/glean-composition-test
```

Synthetic images; no real clipboard or screen data. Checks image-layer geometry, composition pixels, transparency, aspect resize geometry, expansion into negative coordinates, paste beside, crop coordinates and undo/redo/delete.
