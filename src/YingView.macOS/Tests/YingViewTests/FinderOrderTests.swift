import XCTest
@testable import YingViewCore

final class FinderOrderTests: XCTestCase {
    private func order(_ folder: [String: Any] = [:], view: String, group: String? = nil, standard: [String: Any] = [:], column: String? = nil) -> FinderOrder {
        var preferences: [String: Any] = ["FXPreferredViewStyle": view, "StandardViewSettings": standard]
        preferences["FXPreferredGroupBy"] = group
        if let column { preferences["StandardViewOptions"] = ["ColumnViewOptions": ["ArrangeBy": column]] }
        return FinderOrder(folder: folder, preferences: preferences)
    }
    private func older(_ column: String, _ ascending: Bool) -> [String: Any] {
        var columns = ["name": ["ascending": true], "size": ["ascending": false]]
        columns[column] = ["ascending": ascending]
        return ["sortColumn": column, "columns": columns]
    }
    private func newer(_ column: String, _ ascending: Bool) -> [String: Any] {
        ["sortColumn": column, "columns": [["identifier": "name", "ascending": true], ["identifier": column, "ascending": ascending]]]
    }

    func testEachViewUsesItsOwnSetting() {
        let folder: [String: Any] = ["icvp": ["arrangeBy": "size"], "glvp": ["arrangeBy": 1], "lsvp": older("kind", false)]
        XCTAssertEqual(order(folder, view: "icnv", column: "ascd"), FinderOrder(key: .size, ascending: false))
        XCTAssertEqual(order(folder, view: "glyv", column: "ascd"), FinderOrder(key: .modified, ascending: false))
        XCTAssertEqual(order(folder, view: "Nlsv", column: "ascd"), FinderOrder(key: .kind, ascending: false))
        XCTAssertEqual(order(folder, view: "clmv", column: "ascd"), FinderOrder(key: .created, ascending: false))
    }
    func testAllSavedNamesOfSortKeys() {
        let keys: [(String, String, FinderOrder.Key)] = [("name", "dnam", .name), ("dateModified", "modd", .modified), ("dateCreated", "ascd", .created), ("dateLastOpened", "ludt", .lastOpened),
                                                         ("dateAdded", "pAdd", .added), ("size", "logs", .size), ("kind", "kipl", .kind), ("label", "ftat", .tags)]
        for (number, (name, column, key)) in keys.enumerated() {
            XCTAssertEqual(order(["icvp": ["arrangeBy": name]], view: "icnv").key, key)
            XCTAssertEqual(order(["glvp": ["arrangeBy": number]], view: "glyv").key, key)
            XCTAssertEqual(order(view: "clmv", column: column).key, key)
            for ascending in [true, false] { XCTAssertEqual(order(["lsvp": older(name, ascending)], view: "Nlsv"), FinderOrder(key: key, ascending: ascending)) }
        }
    }
    func testListUsesTheNewerRecordOnlyForColumnsTheOlderOneCannotHold() {
        XCTAssertEqual(order(["lsvp": older("name", true), "lsvC": newer("dateAdded", false)], view: "Nlsv"), FinderOrder(key: .added, ascending: false))
        XCTAssertEqual(order(["lsvp": older("size", true), "lsvC": newer("name", true)], view: "Nlsv"), FinderOrder(key: .size, ascending: true))
        XCTAssertEqual(order(["lsvp": older("name", true), "lsvC": newer("size", false)], view: "Nlsv"), .byName)
    }
    func testUnknownOrMissingSettingsFallBackToNames() {
        XCTAssertEqual(FinderOrder(folder: [:], preferences: [:]), .byName)
        XCTAssertEqual(order(["icvp": ["arrangeBy": "none"]], view: "icnv"), .byName)
        XCTAssertEqual(order(["glvp": ["arrangeBy": 99], "lsvp": "damaged"], view: "glyv"), .byName)
        XCTAssertEqual(order(["lsvp": older("comments", true)], view: "Nlsv"), .byName)
        XCTAssertEqual(order(view: "glyv", standard: ["GalleryViewSettings": ["arrangeBy": "size"]]).key, .size)
        XCTAssertEqual(order(view: "icnv", standard: ["IconViewSettings": ["arrangeBy": "dateAdded"]]).key, .added)
    }
    func testFolderSettingsWinOverSharedSettings() {
        XCTAssertEqual(order(["vstl": "icnv", "icvp": ["arrangeBy": "size"], "GRP0": "None"], view: "clmv", group: "Size", column: "modd"), FinderOrder(key: .size))
        XCTAssertEqual(order(["GRP0": "Date Added"], view: "icnv", group: "Kind").group, .added)
        XCTAssertEqual(order(view: "icnv", group: "Size").group, .size)
        XCTAssertNil(order(["GRP0": "Size"], view: "glyv", group: "Date Added").group)
        XCTAssertNil(order(view: "icnv", group: "Kind").group)
        XCTAssertNil(order(view: "icnv", group: "Finder Tags").group)
    }

    private func withFiles(_ files: [(String, Int, Double)], _ body: ([URL]) throws -> Void) throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("YingViewOrder-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        try body(try files.map { name, size, days in
            let url = folder.appendingPathComponent(name)
            try Data(count: size).write(to: url)
            let date = now.addingTimeInterval(-86_400 * days)
            try FileManager.default.setAttributes([.creationDate: date, .modificationDate: date], ofItemAtPath: url.path)
            return URL(fileURLWithPath: url.path)
        })
    }
    private let calendar: Calendar = { var value = Calendar(identifier: .gregorian); value.timeZone = TimeZone(identifier: "UTC")!; return value }()
    private var now: Date { calendar.date(from: DateComponents(year: 2026, month: 12, day: 31, hour: 20))! }
    private func names(_ order: FinderOrder, _ urls: [URL]) -> [String] { order.sort(urls, now: now, calendar: calendar).map(\.lastPathComponent) }

    func testSortsBothWaysAndKeepsNamesAscendingForEqualValues() throws {
        try withFiles([("p10.png", 10, 1), ("p2.png", 10, 3), ("b.gif", 30, 2), ("a.tiff", 20, 4)]) { urls in
            XCTAssertEqual(names(FinderOrder(key: .name, ascending: true), urls), ["a.tiff", "b.gif", "p2.png", "p10.png"])
            XCTAssertEqual(names(FinderOrder(key: .name, ascending: false), urls), ["p10.png", "p2.png", "b.gif", "a.tiff"])
            XCTAssertEqual(names(FinderOrder(key: .size, ascending: false), urls), ["b.gif", "a.tiff", "p2.png", "p10.png"])
            XCTAssertEqual(names(FinderOrder(key: .size, ascending: true), urls), ["p2.png", "p10.png", "a.tiff", "b.gif"])
            for key in [FinderOrder.Key.modified, .created] {
                XCTAssertEqual(names(FinderOrder(key: key, ascending: false), urls), ["p10.png", "b.gif", "p2.png", "a.tiff"])
                XCTAssertEqual(names(FinderOrder(key: key, ascending: true), urls), ["a.tiff", "p2.png", "b.gif", "p10.png"])
            }
            let kinds = names(FinderOrder(key: .kind, ascending: true), urls), reversed = names(FinderOrder(key: .kind, ascending: false), urls)
            XCTAssertLessThan(kinds.firstIndex(of: "p2.png")!, kinds.firstIndex(of: "p10.png")!)
            XCTAssertLessThan(reversed.firstIndex(of: "p2.png")!, reversed.firstIndex(of: "p10.png")!)
            XCTAssertEqual(kinds.filter { !$0.hasPrefix("p") }, reversed.filter { !$0.hasPrefix("p") }.reversed())
        }
    }
    func testGroupsComeBeforeTheSortKey() throws {
        try withFiles([("a.png", 500, 400), ("b.png", 20_000, 0), ("c.png", 15_000, 5), ("d.png", 2_000, 6), ("e.png", 90_000, 1)]) { urls in
            XCTAssertEqual(names(FinderOrder(key: .name, group: .size), urls), ["b.png", "c.png", "e.png", "d.png", "a.png"])
            XCTAssertEqual(names(FinderOrder(key: .name, group: .modified), urls), ["b.png", "e.png", "c.png", "d.png", "a.png"])
            XCTAssertEqual(names(FinderOrder(key: .size, group: .modified), urls), ["b.png", "e.png", "c.png", "d.png", "a.png"])
            XCTAssertEqual(names(FinderOrder(key: .size, ascending: true, group: .created), urls), ["b.png", "e.png", "d.png", "c.png", "a.png"])
        }
    }
    func testDateAndSizeGroupBoundaries() {
        func rank(_ days: Double) -> Int { FinderOrder.dateRank(now.addingTimeInterval(-86_400 * days), now: now, calendar: calendar) }
        XCTAssertEqual([0, 1, 2, 8, 20, 32].map(rank), [0, 1, 2, 2, 3, 3])
        XCTAssertEqual([60, 120, 300, 364, 366, 800].map(rank), [60, 120, 300, 364, 366, 800].map(rank).sorted())
        XCTAssertEqual(Set([32, 60, 120, 300, 364, 366, 800].map(rank)).count, 7)
        XCTAssertEqual([1_100_000_000, 1_000_000_000, 900_000_000, 110_000_000, 90_000_000, 1_000, 999, 200, 40].map(FinderOrder.sizeRank), [0, 0, 1, 1, 2, 6, 7, 7, 8])
    }

    // MARK: .DS_Store

    private func store(_ records: [(String, String, Data)]) -> Data {
        func number(_ value: Int) -> Data { withUnsafeBytes(of: UInt32(value).bigEndian) { Data($0) } }
        var leaf = number(0) + number(records.count)
        for (name, code, value) in records { leaf += number(name.utf16.count) + name.data(using: .utf16BigEndian)! + Data(code.utf8) + value }
        // Block 0 is the index itself, block 1 the tree header, block 2 its only page.
        let addresses = [2048 | 11, 32 | 5, 4096 | 12]
        var index = number(3) + number(0)
        for position in 0..<256 { index += number(position < 3 ? addresses[position] : 0) }
        index += number(1) + Data([4]) + Data("DSDB".utf8) + number(1)
        var file = Data(count: 8200)
        func put(_ data: Data, _ offset: Int) { file.replaceSubrange(offset..<offset + data.count, with: data) }
        put(number(1) + Data("Bud1".utf8) + number(2048) + number(2048) + number(2048), 0)
        put(number(2) + number(0) + number(records.count) + number(1) + number(4096), 36)
        put(index, 2052); put(leaf, 4100)
        return file
    }
    private func blob(_ value: Any) throws -> Data {
        let data = try PropertyListSerialization.data(fromPropertyList: value, format: .binary, options: 0)
        return Data("blob".utf8) + withUnsafeBytes(of: UInt32(data.count).bigEndian) { Data($0) } + data
    }
    func testReadsTheRecordOfOneFolder() throws {
        let file = store([("Photos", "icvp", try blob(["arrangeBy": "size"])), ("Photos", "vstl", Data("typeicnv".utf8)), ("Photos", "vSrn", Data("long".utf8) + Data([0, 0, 0, 1])), ("照片é", "icvp", try blob(["arrangeBy": "kind"]))])
        let photos = try XCTUnwrap(FinderSettingsFile.settings(for: "Photos", in: file))
        XCTAssertEqual(photos["vstl"] as? String, "icnv"); XCTAssertEqual(photos["vSrn"] as? Int, 1)
        XCTAssertEqual(FinderOrder(folder: photos, preferences: [:]).key, .size)
        XCTAssertEqual((FinderSettingsFile.settings(for: "照片e\u{301}", in: file)?["icvp"] as? [String: Any])?["arrangeBy"] as? String, "kind")
        XCTAssertEqual(FinderSettingsFile.settings(for: "Other", in: file)?.count, 0)
    }
    func testDamagedFilesNeverCrash() throws {
        let file = store([("Photos", "icvp", try blob(["arrangeBy": "size"]))])
        XCTAssertNil(FinderSettingsFile.settings(for: "Photos", in: Data()))
        for length in stride(from: 0, to: file.count, by: 7) { _ = FinderSettingsFile.settings(for: "Photos", in: file.prefix(length)) }
        var generator = SystemRandomNumberGenerator()
        for _ in 0..<4000 {
            var damaged = file
            for _ in 0..<3 {
                let offset = [Int.random(in: 0..<72, using: &generator), Int.random(in: 2052..<2080, using: &generator), Int.random(in: 3084..<3100, using: &generator), Int.random(in: 4100..<4200, using: &generator)].randomElement()!
                damaged[offset] = UInt8.random(in: 0...255, using: &generator)
            }
            _ = FinderSettingsFile.settings(for: "Photos", in: damaged)
        }
    }
}
