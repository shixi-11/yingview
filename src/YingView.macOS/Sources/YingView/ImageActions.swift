import AppKit

/// Copy and file actions shared by every place that shows an image.
@MainActor enum ImageActions {
    static func copy(_ image: CGImage, to pasteboard: NSPasteboard = .general) {
        let bitmap = NSBitmapImageRep(cgImage: image)
        let item = NSPasteboardItem()
        if let png = bitmap.representation(using: .png, properties: [:]) { item.setData(png, forType: .png) }
        if let tiff = bitmap.tiffRepresentation { item.setData(tiff, forType: .tiff) }
        pasteboard.clearContents(); pasteboard.writeObjects([item])
    }
    /// One photo is copied as an image; several are copied as files.
    static func copy(_ urls: [URL], to pasteboard: NSPasteboard = .general) async {
        if urls.count == 1, let image = try? await ImageDecoder.load(urls[0]).frames.first { copy(image, to: pasteboard) }
        else if urls.count > 1 { pasteboard.clearContents(); pasteboard.writeObjects(urls.map { $0 as NSURL }) }
        else { NSSound.beep() }
    }
    static func copyPaths(_ urls: [URL], to pasteboard: NSPasteboard = .general) {
        pasteboard.clearContents(); pasteboard.setString(urls.map(\.path).joined(separator: "\n"), forType: .string)
    }
    static func reveal(_ urls: [URL]) { NSWorkspace.shared.activateFileViewerSelecting(urls) }

    static func menu(image: CGImage?, url: URL?, trash: (() -> Void)?) -> NSMenu? {
        guard image != nil || url != nil else { return nil }
        let menu = NSMenu()
        if let image { menu.addItem(ActionItem(Copy.t("复制图片", "Copy image")) { copy(image) }) }
        if let url {
            menu.addItem(ActionItem(Copy.t("复制路径", "Copy file path")) { copyPaths([url]) })
            menu.addItem(ActionItem(Copy.t("在访达中显示", "Show in Finder")) { reveal([url]) })
            if let trash {
                menu.addItem(.separator())
                menu.addItem(ActionItem(Copy.t("移到废纸篓", "Move to Trash"), trash))
            }
        }
        return menu
    }
}

private final class ActionItem: NSMenuItem {
    private let run: () -> Void
    init(_ title: String, _ run: @escaping () -> Void) {
        self.run = run
        super.init(title: title, action: #selector(fire), keyEquivalent: "")
        target = self
    }
    required init(coder: NSCoder) { fatalError("init(coder:) has not been implemented") }
    @objc private func fire() { run() }
}
