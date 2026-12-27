// docs/sunrise.svg(맥판과 같은 해돋이 아이콘)로 Windows용 app.ico를 만든다. 맥에서만 실행한다: swift tools/make_icon.swift
import AppKit

let root = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
let source = NSImage(contentsOf: root.appendingPathComponent("docs/sunrise.svg"))!

func bitmap(_ size: Int) -> NSBitmapImageRep {
    let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: size, pixelsHigh: size, bitsPerSample: 8, samplesPerPixel: 4,
                               hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bitmapFormat: .alphaNonpremultiplied,
                               bytesPerRow: size * 4, bitsPerPixel: 32)
    // 그리기는 미리 곱한 알파만 지원하므로 따로 그린 뒤 옮긴다.
    let drawn = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: size, pixelsHigh: size, bitsPerSample: 8, samplesPerPixel: 4,
                                 hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: size * 4, bitsPerPixel: 32)!
    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: drawn)
    NSGraphicsContext.current!.imageInterpolation = .high
    source.draw(in: NSRect(x: 0, y: 0, width: size, height: size), from: .zero, operation: .copy, fraction: 1)
    NSGraphicsContext.restoreGraphicsState()
    let from = drawn.bitmapData!, to = rep!.bitmapData!
    for i in stride(from: 0, to: size * size * 4, by: 4) {
        let a = Int(from[i + 3])
        for c in 0..<3 { to[i + c] = a == 0 ? 0 : UInt8(min(255, (Int(from[i + c]) * 255 + a / 2) / a)) }
        to[i + 3] = UInt8(a)
    }
    return rep!
}

func little<T: FixedWidthInteger>(_ value: T) -> Data { withUnsafeBytes(of: value.littleEndian) { Data($0) } }

/// 작은 크기는 오래된 프로그램도 읽는 BMP로 넣는다.
func frame(_ size: Int) -> Data {
    let rep = bitmap(size)
    if size >= 256 { return rep.representation(using: .png, properties: [:])! }
    var data = little(UInt32(40)) + little(Int32(size)) + little(Int32(size * 2)) + little(UInt16(1)) + little(UInt16(32))
    data += little(UInt32(0)) + little(UInt32(size * size * 4)) + Data(count: 16)
    let pixels = rep.bitmapData!
    for y in stride(from: size - 1, through: 0, by: -1) {
        for x in 0..<size { let p = (y * size + x) * 4; data.append(contentsOf: [pixels[p + 2], pixels[p + 1], pixels[p], pixels[p + 3]]) }
    }
    return data + Data(count: ((size + 31) / 32) * 4 * size)
}

let sizes = [16, 20, 24, 32, 40, 48, 64, 256]
let frames = sizes.map(frame)
var file = little(UInt16(0)) + little(UInt16(1)) + little(UInt16(sizes.count))
var offset = 6 + 16 * sizes.count
for (size, data) in zip(sizes, frames) {
    file += Data([UInt8(size % 256), UInt8(size % 256), 0, 0]) + little(UInt16(1)) + little(UInt16(32)) + little(UInt32(data.count)) + little(UInt32(offset))
    offset += data.count
}
for data in frames { file += data }
try! file.write(to: root.appendingPathComponent("src/App/Assets/app.ico"))
print("app.ico \(file.count)바이트")
