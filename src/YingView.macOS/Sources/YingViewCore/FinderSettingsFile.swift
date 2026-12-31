import Foundation

/// Reads the view settings Finder saves in a .DS_Store file. The file can come from anywhere, so every offset is checked.
struct FinderSettingsFile {
    private let data: Data
    private var blocks: [UInt32] = []
    private var records: [String: Any] = [:]
    private var visited = Set<Int>()

    /// Values Finder saved for one item, keyed by their four-letter code. Returns nil for a missing or damaged file.
    static func settings(for name: String, in file: URL) -> [String: Any]? {
        guard let data = try? Data(contentsOf: file), data.count < 64 << 20 else { return nil }
        return settings(for: name, in: data)
    }

    static func settings(for name: String, in data: Data) -> [String: Any]? {
        guard var file = FinderSettingsFile(data) else { return nil }
        do { try file.readTree(name.precomposedStringWithCanonicalMapping) } catch { return nil }
        return file.records
    }

    private struct Damaged: Error {}
    private struct Cursor { var position: Int; let end: Int }

    private init?(_ data: Data) {
        self.data = Data(data)
        guard let root = try? number(at: 8), (try? bytes(at: 4, count: 4)) == Data("Bud1".utf8),
              let count = try? number(at: Int(root) + 4), count < 1 << 16,
              let blocks = try? (0..<Int(count)).map({ try number(at: Int(root) + 12 + 4 * $0) }) else { return nil }
        self.blocks = blocks
    }

    private func bytes(at position: Int, count: Int) throws -> Data {
        guard position >= 0, count >= 0, position <= data.count, count <= data.count - position else { throw Damaged() }
        return data.subdata(in: position..<position + count)
    }
    private func number(at position: Int) throws -> UInt32 {
        try bytes(at: position, count: 4).reduce(0) { $0 << 8 | UInt32($1) }
    }
    private func block(_ index: UInt32) throws -> Cursor {
        guard blocks.indices.contains(Int(index)) else { throw Damaged() }
        let address = blocks[Int(index)], start = Int(address & ~0x1f) + 4
        return Cursor(position: start, end: min(data.count, start + 1 << Int(address & 0x1f)))
    }
    private func take(_ count: Int, from cursor: inout Cursor) throws -> Data {
        guard count >= 0, count <= cursor.end - cursor.position else { throw Damaged() }
        defer { cursor.position += count }
        return try bytes(at: cursor.position, count: count)
    }
    private func takeNumber(from cursor: inout Cursor) throws -> UInt32 {
        try take(4, from: &cursor).reduce(0) { $0 << 8 | UInt32($1) }
    }
    private func takeText(from cursor: inout Cursor) throws -> String {
        let length = Int(try takeNumber(from: &cursor))
        guard let text = String(data: try take(2 * length, from: &cursor), encoding: .utf16BigEndian) else { throw Damaged() }
        return text
    }

    private mutating func readTree(_ name: String) throws {
        // The directory follows the block addresses, which fill whole groups of 256.
        var directory = Cursor(position: Int(try number(at: 8)) + 12 + 4 * ((blocks.count + 255) / 256 * 256), end: data.count)
        for _ in 0..<min(try takeNumber(from: &directory), 64) {
            let length = Int(try take(1, from: &directory)[0])
            let title = try take(length, from: &directory), index = try takeNumber(from: &directory)
            if title == Data("DSDB".utf8) {
                var header = try block(index)
                return try readNode(try takeNumber(from: &header), name)
            }
        }
        throw Damaged()
    }

    private mutating func readNode(_ index: UInt32, _ name: String) throws {
        guard visited.insert(Int(index)).inserted else { throw Damaged() }
        var cursor = try block(index)
        let last = try takeNumber(from: &cursor)
        for _ in 0..<(try takeNumber(from: &cursor)) {
            if last != 0 { try readNode(try takeNumber(from: &cursor), name) }
            try readRecord(from: &cursor, name)
        }
        if last != 0 { try readNode(last, name) }
    }

    private mutating func readRecord(from cursor: inout Cursor, _ name: String) throws {
        let owner = try takeText(from: &cursor)
        let code = String(decoding: try take(4, from: &cursor), as: UTF8.self)
        let value: Any
        switch String(decoding: try take(4, from: &cursor), as: UTF8.self) {
        case "bool": value = try take(1, from: &cursor)[0] != 0
        case "long", "shor": value = Int(try takeNumber(from: &cursor))
        case "type": value = String(decoding: try take(4, from: &cursor), as: UTF8.self)
        case "comp", "dutc": value = try take(8, from: &cursor)
        case "ustr": value = try takeText(from: &cursor)
        case "blob":
            let blob = try take(Int(try takeNumber(from: &cursor)), from: &cursor)
            value = (try? PropertyListSerialization.propertyList(from: blob, format: nil)) ?? blob
        default: throw Damaged()
        }
        if owner.precomposedStringWithCanonicalMapping == name { records[code] = value }
    }
}
