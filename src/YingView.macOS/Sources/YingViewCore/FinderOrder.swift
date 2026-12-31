import Foundation

/// The order in which Finder lists a folder. It is only read, never changed, and reading it needs no permission.
public struct FinderOrder: Equatable {
    public enum Key: Equatable { case name, kind, lastOpened, added, modified, created, size, tags }
    public var key: Key
    public var ascending: Bool
    /// Groups that split pictures: by date or by size. All pictures share one group when Finder groups by kind.
    public var group: Key?

    public static let byName = FinderOrder(key: .name, ascending: true)

    public init(key: Key, ascending: Bool? = nil, group: Key? = nil) {
        self.key = key; self.group = group
        self.ascending = ascending ?? [.name, .kind, .tags].contains(key)
    }

    // MARK: Reading Finder settings

    /// Finder keeps the settings of a folder in the .DS_Store file next to it, and the settings shared by all folders in its preferences.
    public static func current(for folder: URL) -> FinderOrder {
        let folder = folder.standardizedFileURL.resolvingSymlinksInPath(), finder = "com.apple.finder" as CFString
        CFPreferencesAppSynchronize(finder)
        var preferences: [String: Any] = [:]
        for key in ["FXPreferredViewStyle", "FXPreferredGroupBy", "StandardViewSettings", "StandardViewOptions"] {
            preferences[key] = CFPreferencesCopyAppValue(key as CFString, finder)
        }
        let isVolume = (try? folder.resourceValues(forKeys: [.isVolumeKey]).isVolume) == true
        let store = (isVolume ? folder : folder.deletingLastPathComponent()).appendingPathComponent(".DS_Store")
        let settings = FinderSettingsFile.settings(for: isVolume ? "." : folder.lastPathComponent, in: store) ?? [:]
        return FinderOrder(folder: settings, preferences: preferences)
    }

    init(folder: [String: Any], preferences: [String: Any]) {
        let standard = preferences["StandardViewSettings"] as? [String: Any] ?? [:]
        func arrangement(_ code: String, _ name: String) -> Any? {
            (folder[code] as? [String: Any] ?? standard[name] as? [String: Any])?["arrangeBy"]
        }
        let sort: (key: Key, ascending: Bool?)?
        let view = folder["vstl"] as? String ?? preferences["FXPreferredViewStyle"] as? String, isGallery = view == "glyv" || view == "Flwv"
        switch view {
        case "Nlsv": sort = Self.listSort(folder, standard)
        case "clmv":
            let options = (preferences["StandardViewOptions"] as? [String: Any])?["ColumnViewOptions"] as? [String: Any]
            sort = (options?["ArrangeBy"] as? String).flatMap { Self.columnKeys[$0] }.map { ($0, nil) }
        case _ where isGallery:
            let value = arrangement("glvp", "GalleryViewSettings")
            sort = ((value as? Int).flatMap { Self.galleryKeys.indices.contains($0) ? Self.galleryKeys[$0] : nil } ?? (value as? String).flatMap { Self.keys[$0] }).map { ($0, nil) }
        default: sort = (arrangement("icvp", "IconViewSettings") as? String).flatMap { Self.keys[$0] }.map { ($0, nil) }
        }
        // Finder keeps the group setting in gallery view but shows no groups there.
        let group = isGallery ? nil : (folder["GRP0"] as? String ?? preferences["FXPreferredGroupBy"] as? String).flatMap { Self.groups[$0] }
        self.init(key: sort?.key ?? .name, ascending: sort?.ascending, group: group)
    }

    /// Finder writes two list records. The older one cannot hold every column and then says "name".
    private static func listSort(_ folder: [String: Any], _ standard: [String: Any]) -> (Key, Bool?)? {
        let older = (folder["lsvp"] ?? folder["lsvP"]) as? [String: Any], newer = folder["lsvC"] as? [String: Any]
        var record = older ?? newer ?? (standard["ExtendedListViewSettingsV2"] ?? standard["ListViewSettings"]) as? [String: Any]
        if let older, let newer, older["sortColumn"] as? String == "name", let column = newer["sortColumn"] as? String,
           (older["columns"] as? [String: Any])?[column] == nil { record = newer }
        guard let column = record?["sortColumn"] as? String, let key = keys[column] else { return nil }
        let details = (record?["columns"] as? [String: Any])?[column] as? [String: Any]
            ?? (record?["columns"] as? [[String: Any]])?.first { $0["identifier"] as? String == column }
        return (key, details?["ascending"] as? Bool)
    }

    private static let keys: [String: Key] = ["name": .name, "kind": .kind, "dateLastOpened": .lastOpened, "dateAdded": .added,
                                              "dateModified": .modified, "dateCreated": .created, "size": .size, "label": .tags]
    private static let columnKeys: [String: Key] = ["dnam": .name, "kipl": .kind, "ludt": .lastOpened, "pAdd": .added,
                                                    "modd": .modified, "ascd": .created, "logs": .size, "ftat": .tags]
    private static let galleryKeys: [Key] = [.name, .modified, .created, .lastOpened, .added, .size, .kind, .tags]
    private static let groups: [String: Key] = ["Date Modified": .modified, "Date Created": .created, "Date Added": .added, "Size": .size]

    // MARK: Sorting

    /// File attributes to load together with the folder contents.
    public var resourceKeys: [URLResourceKey] { [key, group].compactMap { $0 }.flatMap(Self.resourceKeys) }

    private static func resourceKeys(_ key: Key) -> [URLResourceKey] {
        switch key {
        case .name, .lastOpened, .kind: return []
        case .added: return [.addedToDirectoryDateKey]
        case .modified: return [.contentModificationDateKey]
        case .created: return [.creationDateKey]
        case .size: return [.fileSizeKey]
        case .tags: return [.tagNamesKey]
        }
    }

    public func sort(_ urls: [URL], now: Date = Date(), calendar: Calendar = .current) -> [URL] {
        guard key != .name || group != nil else {
            let sorted = ViewerLogic.naturalSort(urls)
            return ascending ? sorted : sorted.reversed()
        }
        let keys = Set(resourceKeys)
        var kinds: [String: String] = [:]
        let items = urls.map { url -> (url: URL, rank: Int, number: Double?, text: String?) in
            let values = keys.isEmpty ? nil : try? url.resourceValues(forKeys: keys)
            var text: String?
            if key == .kind {
                let type = url.pathExtension.lowercased()
                text = kinds[type] ?? (try? url.resourceValues(forKeys: [.localizedTypeDescriptionKey]).localizedTypeDescription) ?? type
                kinds[type] = text
            } else if key == .tags, let tags = values?.tagNames, !tags.isEmpty { text = tags.joined(separator: ", ") }
            let rank = group.map { group -> Int in
                group == .size ? Self.sizeRank(values?.fileSize ?? 0) : Self.dateRank(Self.date(group, values, url), now: now, calendar: calendar)
            }
            return (url, rank ?? 0, key == .size ? values?.fileSize.map(Double.init) : Self.date(key, values, url)?.timeIntervalSinceReferenceDate, text)
        }
        return items.sorted { left, right in
            if left.rank != right.rank { return left.rank < right.rank }
            let order = compare(left.number, right.number) ?? compare(left.text, right.text)
            if let order { return order }
            let names = left.url.lastPathComponent.localizedStandardCompare(right.url.lastPathComponent)
            return names == (key == .name && !ascending ? .orderedDescending : .orderedAscending)
        }.map(\.url)
    }

    /// Returns nil for equal values: Finder then lists them by ascending name in both directions. Items without a value come last.
    private func compare(_ left: Double?, _ right: Double?) -> Bool? {
        guard left != right else { return nil }
        guard let left, let right else { return left != nil }
        return (left < right) == ascending
    }
    private func compare(_ left: String?, _ right: String?) -> Bool? {
        guard left != right else { return nil }
        guard let left, let right else { return left != nil }
        let order = left.localizedStandardCompare(right)
        return order == .orderedSame ? nil : (order == .orderedAscending) == ascending
    }

    private static func date(_ key: Key, _ values: URLResourceValues?, _ url: URL) -> Date? {
        switch key {
        case .added: return values?.addedToDirectoryDate
        case .modified: return values?.contentModificationDate
        case .created: return values?.creationDate
        case .lastOpened:
            var time = timespec()
            guard getxattr(url.path, "com.apple.lastuseddate#PS", &time, MemoryLayout<timespec>.size, 0, 0) == MemoryLayout<timespec>.size else { return nil }
            return Date(timeIntervalSince1970: Double(time.tv_sec) + Double(time.tv_nsec) / 1e9)
        case .name, .kind, .size, .tags: return nil
        }
    }

    /// 1 GB and more, 100 MB to 1 GB, and so on down to 100 bytes, in decimal units.
    static func sizeRank(_ size: Int) -> Int {
        var limit = 1_000_000_000, rank = 0
        while size < limit && limit >= 100 { limit /= 10; rank += 1 }
        return rank
    }

    /// Today, yesterday, the 7 days before, the 30 days before those, the months of this year, then whole years.
    static func dateRank(_ date: Date?, now: Date, calendar: Calendar) -> Int {
        guard let date else { return .max }
        let days = calendar.dateComponents([.day], from: calendar.startOfDay(for: date), to: calendar.startOfDay(for: now)).day ?? 0
        if days <= 1 { return max(days, 0) }
        if days <= 8 { return 2 }
        if days <= 38 { return 3 }
        let then = calendar.dateComponents([.year, .month], from: date), today = calendar.dateComponents([.year], from: now)
        let years = (today.year ?? 0) - (then.year ?? 0)
        return years == 0 ? 20 - (then.month ?? 0) : 20 + years
    }
}
