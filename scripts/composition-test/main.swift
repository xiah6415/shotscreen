import AppKit

@main struct CompositionTest {
    static func solid(_ width: Int, _ height: Int, _ color: NSColor) -> CGImage {
        let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
            space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
        context.setFillColor(color.cgColor)
        context.fill(CGRect(x: 0, y: 0, width: width, height: height))
        return context.makeImage()!
    }
    @MainActor static func main() throws {
        let base = solid(100, 80, .blue), pasted = solid(40, 20, .red)
        let state = AnnotationEditorState(pixelScale: 1)
        let baseRect = CGRect(x: 0, y: 0, width: 100, height: 80)
        let effects = AnnotationEffects(source: base)
        state.pasteImage(pasted, baseRect: baseRect)
        precondition(state.annotations.count == 1 && state.tool == .select)
        let id = state.selectedID!
        precondition(state.selected!.rect == CGRect(x: 30, y: 30, width: 40, height: 20))
        state.checkpoint()
        state.resizeImage(id, to: CGRect(x: -20, y: 20, width: 80, height: 40))
        state.finishImageTransform(baseRect: baseRect)
        precondition(state.canvasBounds == CGRect(x: -20, y: 0, width: 120, height: 80))
        let output = AnnotationRenderer.flatten(base, effects: effects, annotations: state.annotations,
            crop: nil, canvasBounds: state.canvasBounds)!
        precondition(output.width == 120 && output.height == 80)
        let bitmap = NSBitmapImageRep(cgImage: output)
        precondition(bitmap.colorAt(x: 10, y: 40)!.redComponent > 0.9)
        precondition(bitmap.colorAt(x: 110, y: 40)!.blueComponent > 0.9)
        precondition(bitmap.colorAt(x: 10, y: 5)!.alphaComponent == 0)
        let compositeEffects = AnnotationEffects(source: output, origin: state.canvasBounds!.origin)
        let mask = Annotation(kind: .blur, points: [CGPoint(x: -20, y: 20), CGPoint(x: 60, y: 60)],
            color: .black, lineWidth: 5, fontSize: 16)
        let redacted = AnnotationRenderer.flatten(base, effects: compositeEffects,
            annotations: state.annotations + [mask], crop: nil, canvasBounds: state.canvasBounds)!
        let maskPixel = NSBitmapImageRep(cgImage: redacted).colorAt(x: 40, y: 40)!
        precondition(maskPixel.redComponent > 0.8 && maskPixel.blueComponent < 0.2)
        state.undo()
        precondition(state.annotations.first!.rect == CGRect(x: 30, y: 30, width: 40, height: 20))
        precondition(state.canvasBounds == baseRect)
        state.redo()
        precondition(state.canvasBounds!.minX == -20)
        state.selectedID = id
        state.removeSelected()
        precondition(state.annotations.isEmpty)
        state.undo()
        precondition(state.annotations.count == 1)
        state.pasteImage(pasted, baseRect: baseRect, beside: true)
        precondition(state.annotations.count == 2 && state.canvasBounds!.maxX > 100)
        state.undo()
        precondition(state.annotations.count == 1)
        state.applyCrop(CGRect(x: -20, y: 20, width: 80, height: 40), imageSize: state.canvasBounds!.size, imageOrigin: state.canvasBounds!.origin)
        // Crop geometry uses document coordinates, including negative origins (tested by direct flatten).
        let crop = AnnotationRenderer.flatten(base, effects: effects, annotations: state.annotations,
            crop: CGRect(x: -20, y: 20, width: 80, height: 40), canvasBounds: state.canvasBounds)!
        precondition(crop.width == 80 && crop.height == 40)
        print("PASS: pasted layers, native flatten, transparency, resize, negative expansion, beside paste, crop, undo/redo/delete")
    }
}
