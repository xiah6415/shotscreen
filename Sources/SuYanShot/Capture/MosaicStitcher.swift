import CoreGraphics
import Foundation

/// Translation-only, two-dimensional capture. Screen pixels stay at 1:1; revisiting an area never appends it twice.
/// A pan needs overlapping content. Zooms, unrelated frames and ambiguous/repeating matches are rejected.
final class MosaicStitcher: @unchecked Sendable { // one capture task uses it serially
    typealias FrameResult = ScrollStitcher.FrameResult
    private struct Gray {
        let width: Int, height: Int
        let bytes: [UInt8]
    }
    private struct Frame {
        let image: CGImage
        let levels: [Gray]
    }
    private struct Tile {
        let image: CGImage
        let origin: CGPoint
    }
    private typealias Edges = (top: Int, bottom: Int, left: Int, right: Int)
    private struct Match {
        let x: Int, y: Int
        let score: Double
    }
    private var last: Frame?
    private var position = CGPoint.zero
    private var tiles: [Tile] = []
    private var storedPixels = 0
    private var insetTop = 0, insetBottom = 0, insetLeft = 0, insetRight = 0
    private(set) var bounds = CGRect.zero
    private(set) var hasGaps = false
    var hasExpanded: Bool { tiles.count > 1 }
    var width: Int { Int(bounds.width) }
    var height: Int { Int(bounds.height) }
    private let maxDimension: Int
    private let maxPixels: Int

    init(maxDimension: Int = 40_000, maxPixels: Int = 64_000_000) {
        self.maxDimension = maxDimension
        self.maxPixels = maxPixels
    }

    func add(_ image: CGImage) -> FrameResult {
        guard image.width >= 32, image.height >= 32 else { return .rejected }
        let frame = Frame(image: image, levels: [64, 128, 256].compactMap { Self.gray(image, size: $0) })
        guard frame.levels.count == 3 else { return .rejected }
        guard let last else {
            guard image.width <= maxDimension, image.height <= maxDimension,
                  image.width * image.height <= maxPixels else { return .limitReached }
            tiles = [Tile(image: image, origin: .zero)]
            storedPixels = image.width * image.height
            self.last = frame
            bounds = CGRect(x: 0, y: 0, width: image.width, height: image.height)
            return .first
        }
        guard image.width == last.image.width, image.height == last.image.height else { return .rejected }
        let still = zip(last.levels[2].bytes, frame.levels[2].bytes).reduce(0) { $0 + abs(Int($1.0) - Int($1.1)) }
        let stillDifference = Double(still) / Double(frame.levels[2].bytes.count)
        if stillDifference < 0.6 { return .unchanged }
        guard let delta = Self.match(last, frame), delta.x != 0 || delta.y != 0 else { return .rejected }

        let origin = CGPoint(x: position.x + CGFloat(delta.x), y: position.y + CGFloat(delta.y))
        let rectangle = CGRect(origin: origin, size: CGSize(width: image.width, height: image.height))
        let expanded = bounds.union(rectangle)
        guard expanded.width <= CGFloat(maxDimension), expanded.height <= CGFloat(maxDimension),
              expanded.width * expanded.height <= CGFloat(maxPixels) else { return .limitReached }
        let uncovered = Self.uncovered(rectangle, by: tiles.map { CGRect(origin: $0.origin, size: CGSize(width: $0.image.width, height: $0.image.height)) })
        let newArea = uncovered.reduce(CGFloat.zero) { $0 + $1.width * $1.height }
        if newArea > 0, (storedPixels + image.width * image.height > maxPixels || tiles.count >= 256) { return .limitReached }

        // Strip pinned edge UI out of every tile, rather than repeat it inside a two-dimensional mosaic.
        let edges = Self.staticEdges(last.levels[2], frame.levels[2])
        let top = Int(CGFloat(edges.top) * CGFloat(image.height) / CGFloat(frame.levels[2].height))
        let bottom = Int(CGFloat(edges.bottom) * CGFloat(image.height) / CGFloat(frame.levels[2].height))
        let left = Int(CGFloat(edges.left) * CGFloat(image.width) / CGFloat(frame.levels[2].width))
        let right = Int(CGFloat(edges.right) * CGFloat(image.width) / CGFloat(frame.levels[2].width))
        if delta.y != 0 {
            if top >= max(16, image.height / 20) { insetTop = max(insetTop, top) }
            if bottom >= max(16, image.height / 20) { insetBottom = max(insetBottom, bottom) }
        }
        if delta.x != 0 {
            if left >= max(16, image.width / 20) { insetLeft = max(insetLeft, left) }
            if right >= max(16, image.width / 20) { insetRight = max(insetRight, right) }
        }
        position = origin
        self.last = frame
        if newArea > 0 {
            tiles.append(Tile(image: image, origin: origin))
            storedPixels += image.width * image.height
        }
        updateBounds()
        return .appended(rows: newArea > 0 ? max(abs(delta.x), abs(delta.y)) : 0)
    }

    private func contentRect(_ tile: Tile) -> CGRect {
        CGRect(x: tile.origin.x + CGFloat(insetLeft), y: tile.origin.y + CGFloat(insetTop),
               width: CGFloat(tile.image.width - insetLeft - insetRight),
               height: CGFloat(tile.image.height - insetTop - insetBottom))
    }

    private func updateBounds() {
        bounds = tiles.map(contentRect).reduce(CGRect.null) { $0.union($1) }
        var covered: [CGRect] = []
        var area: CGFloat = 0
        for tile in tiles {
            let rect = contentRect(tile)
            let added = Self.uncovered(rect, by: covered)
            area += added.reduce(0) { $0 + $1.width * $1.height }
            covered.append(rect)
        }
        hasGaps = area < bounds.width * bounds.height
    }

    func makeImage() -> CGImage? { compose(scale: 1) }
    func makePreview() -> CGImage? {
        compose(scale: min(1, 220 / max(bounds.width, bounds.height)))
    }

    private func compose(scale: CGFloat) -> CGImage? {
        guard !tiles.isEmpty, bounds.width > 0, bounds.height > 0 else { return nil }
        let w = max(1, Int((bounds.width * scale).rounded())), h = max(1, Int((bounds.height * scale).rounded()))
        guard let context = CGContext(data: nil, width: w, height: h, bitsPerComponent: 8, bytesPerRow: 0,
            space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
        context.interpolationQuality = scale == 1 ? .none : .medium
        var covered: [CGRect] = []
        for tile in tiles {
            let rect = contentRect(tile)
            let fragments = Self.uncovered(rect, by: covered)
            for fragment in fragments {
                context.saveGState()
                context.clip(to: CGRect(x: (fragment.minX - bounds.minX) * scale,
                    y: CGFloat(h) - (fragment.maxY - bounds.minY) * scale,
                    width: fragment.width * scale, height: fragment.height * scale))
                context.draw(tile.image, in: CGRect(x: (tile.origin.x - bounds.minX) * scale,
                    y: CGFloat(h) - (tile.origin.y - bounds.minY + CGFloat(tile.image.height)) * scale,
                    width: CGFloat(tile.image.width) * scale, height: CGFloat(tile.image.height) * scale))
                context.restoreGState()
            }
            covered.append(rect)
        }
        return context.makeImage()
    }

    /// Non-overlapping pieces of rect which were not captured before. Also used to detect unexplored holes.
    private static func uncovered(_ rect: CGRect, by covered: [CGRect]) -> [CGRect] {
        var pieces = [rect]
        for existing in covered {
            pieces = pieces.flatMap { piece -> [CGRect] in
                let intersection = piece.intersection(existing)
                guard !intersection.isNull, !intersection.isEmpty else { return [piece] }
                return [
                    CGRect(x: piece.minX, y: piece.minY, width: piece.width, height: intersection.minY - piece.minY),
                    CGRect(x: piece.minX, y: intersection.maxY, width: piece.width, height: piece.maxY - intersection.maxY),
                    CGRect(x: piece.minX, y: intersection.minY, width: intersection.minX - piece.minX, height: intersection.height),
                    CGRect(x: intersection.maxX, y: intersection.minY, width: piece.maxX - intersection.maxX, height: intersection.height)
                ].filter { $0.width > 0 && $0.height > 0 }
            }
        }
        return pieces
    }

    private static func gray(_ image: CGImage, size: Int) -> Gray? {
        let w = min(size, image.width), h = min(size, image.height)
        var bytes = [UInt8](repeating: 0, count: w * h)
        let success = bytes.withUnsafeMutableBytes { raw -> Bool in
            guard let context = CGContext(data: raw.baseAddress, width: w, height: h, bitsPerComponent: 8,
                bytesPerRow: w, space: CGColorSpaceCreateDeviceGray(), bitmapInfo: CGImageAlphaInfo.none.rawValue) else { return false }
            context.interpolationQuality = .high
            context.draw(image, in: CGRect(x: 0, y: 0, width: w, height: h))
            return true
        }
        return success ? Gray(width: w, height: h, bytes: bytes) : nil
    }

    private static func score(_ old: Gray, _ new: Gray, x: Int, y: Int, stride: Int = 1, edges suppliedEdges: Edges? = nil) -> Double {
        let edges = suppliedEdges ?? staticEdges(old, new)
        let left = max(edges.left + 2, edges.left - x + 2)
        let right = min(old.width - edges.right - 2, old.width - edges.right - x - 2)
        let top = max(edges.top + 2, edges.top - y + 2)
        let bottom = min(old.height - edges.bottom - 2, old.height - edges.bottom - y - 2)
        guard right - left >= max(8, old.width / 5), bottom - top >= max(8, old.height / 5) else { return .infinity }
        var sum = 0, count = 0
        var row = top
        while row < bottom {
            var col = left
            while col < right {
                let a = Int(old.bytes[(row + y) * old.width + col + x]), b = Int(new.bytes[row * new.width + col])
                // Empty white background must not make an incorrect offset look like a good match.
                if a < 246 || b < 246 { sum += abs(a - b); count += 1 }
                col += stride
            }
            row += stride
        }
        return count < 16 ? .infinity : Double(sum) / Double(count)
    }

    private static func staticEdges(_ a: Gray, _ b: Gray) -> (top: Int, bottom: Int, left: Int, right: Int) {
        func sameRow(_ y: Int) -> Bool {
            var sum = 0
            for x in Swift.stride(from: 0, to: a.width, by: 2) { sum += abs(Int(a.bytes[y * a.width + x]) - Int(b.bytes[y * a.width + x])) }
            return Double(sum) / Double((a.width + 1) / 2) < 1
        }
        func sameColumn(_ x: Int) -> Bool {
            var sum = 0
            for y in Swift.stride(from: 0, to: a.height, by: 2) { sum += abs(Int(a.bytes[y * a.width + x]) - Int(b.bytes[y * a.width + x])) }
            return Double(sum) / Double((a.height + 1) / 2) < 1
        }
        var t = 0, btm = 0, l = 0, r = 0
        while t < a.height / 4 && sameRow(t) { t += 1 }
        while btm < a.height / 4 && sameRow(a.height - 1 - btm) { btm += 1 }
        while l < a.width / 4 && sameColumn(l) { l += 1 }
        while r < a.width / 4 && sameColumn(a.width - 1 - r) { r += 1 }
        return (t, btm, l, r)
    }

    private static func match(_ old: Frame, _ new: Frame) -> (x: Int, y: Int)? {
        var candidates: [Match] = []
        let a = old.levels[0], b = new.levels[0]
        let coarseEdges = staticEdges(a, b)
        for y in -(a.height * 3 / 4)...(a.height * 3 / 4) {
            for x in -(a.width * 3 / 4)...(a.width * 3 / 4) {
                let value = score(a, b, x: x, y: y, stride: 2, edges: coarseEdges)
                if value.isFinite { candidates.append(Match(x: x, y: y, score: value)) }
            }
        }
        func bestDistinct(_ matches: [Match], count: Int, separation: Int) -> [Match] {
            var best: [Match] = []
            for entry in matches.sorted(by: { $0.score < $1.score }) {
                if best.allSatisfy({ max(abs($0.x - entry.x), abs($0.y - entry.y)) > separation }) { best.append(entry) }
                if best.count == count { break }
            }
            return best
        }
        candidates = bestDistinct(candidates, count: 12, separation: 2)
        for level in 1...2 {
            let previous = old.levels[level - 1], current = old.levels[level]
            let levelEdges = staticEdges(current, new.levels[level])
            var refined: [Match] = []
            var seen = Set<String>()
            for candidate in candidates {
                let cx = Int((Double(candidate.x) * Double(current.width) / Double(previous.width)).rounded())
                let cy = Int((Double(candidate.y) * Double(current.height) / Double(previous.height)).rounded())
                for y in (cy - 3)...(cy + 3) {
                    for x in (cx - 3)...(cx + 3) where seen.insert("\(x),\(y)").inserted {
                        let value = score(current, new.levels[level], x: x, y: y, stride: 2, edges: levelEdges)
                        if value.isFinite { refined.append(Match(x: x, y: y, score: value)) }
                    }
                }
            }
            candidates = bestDistinct(refined, count: 8, separation: 2)
        }
        // Refine to native pixels. Using a full-resolution signature avoids cumulative sub-pixel drift.
        guard let nativeOld = gray(old.image, size: max(old.image.width, old.image.height)),
              let nativeNew = gray(new.image, size: max(new.image.width, new.image.height)) else { return nil }
        let grid = old.levels[2]
        let rx = max(2, Int(ceil(Double(nativeOld.width) / Double(grid.width))))
        let ry = max(2, Int(ceil(Double(nativeOld.height) / Double(grid.height))))
        let nativeEdges = staticEdges(nativeOld, nativeNew)
        var final: [Match] = []
        for candidate in candidates {
            let cx = Int((Double(candidate.x) * Double(nativeOld.width) / Double(grid.width)).rounded())
            let cy = Int((Double(candidate.y) * Double(nativeOld.height) / Double(grid.height)).rounded())
            for y in (cy - ry)...(cy + ry) {
                for x in (cx - rx)...(cx + rx) {
                    let value = score(nativeOld, nativeNew, x: x, y: y, stride: max(1, min(nativeOld.width, nativeOld.height) / 80), edges: nativeEdges)
                    if value.isFinite { final.append(Match(x: x, y: y, score: value)) }
                }
            }
        }
        let ranked = bestDistinct(final, count: 2, separation: 3)
        guard let best = ranked.first, best.score < 7,
              best.score < score(nativeOld, nativeNew, x: 0, y: 0, stride: 4) * 0.65 else { return nil }
        if ranked.count > 1, ranked[1].score <= best.score + 1 { return nil } // repeated/blank content is ambiguous
        return (best.x, best.y)
    }
}
