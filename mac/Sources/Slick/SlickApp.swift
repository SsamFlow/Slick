import AppKit
import SwiftUI

@main
struct SlickApp {
    @MainActor
    static func main() {
        let arguments = CommandLine.arguments
        if let flag = arguments.firstIndex(of: "--render-screens") {
            guard arguments.indices.contains(flag + 1), !arguments[flag + 1].hasPrefix("--") else {
                FileHandle.standardError.write(Data("사용법 Slick --render-screens <폴더>\n".utf8))
                exit(2)
            }
            SlickFont.register()
            do {
                try ScreenRenderer.run(at: URL(fileURLWithPath: arguments[flag + 1], isDirectory: true))
            } catch {
                FileHandle.standardError.write(Data("화면 저장 실패 · \(error.localizedDescription)\n".utf8))
                exit(1)
            }
            return
        }
        let application = NSApplication.shared
        application.setActivationPolicy(.accessory)
        SlickFont.register()
        let delegate = SlickDelegate()
        application.delegate = delegate
        withExtendedLifetime(delegate) { application.run() }
    }
}

@MainActor
private enum ScreenRenderer {
    static func run(at output: URL) throws {
        try FileManager.default.createDirectory(at: output, withIntermediateDirectories: true)
        let model = SlickModel(sample: true)
        for scheme in [ColorScheme.light, .dark] {
            let suffix = scheme == .dark ? "-dark" : ""
            let tabs: [(SettingsTab, String)] = [
                (.display, "display"), (.keys, "keys"), (.remote, "remote"), (.general, "general")
            ]
            for (tab, name) in tabs {
                try write(SettingsView(model: model, tab: tab, render: true),
                          name: "settings-" + name + suffix, scheme: scheme, output: output)
            }
            try write(SettingsView(model: model, tab: .keys, render: true, renderListening: true),
                      name: "settings-keys-listening" + suffix, scheme: scheme, output: output)
            try write(QRView(model: model, render: true), name: "qr" + suffix, scheme: scheme, output: output)
            try write(OSDStage(), name: "osd" + suffix, scheme: scheme, output: output)
            try write(TrayView(model: model, render: true), name: "tray-menu" + suffix, scheme: scheme, output: output)
        }
    }

    private static func write<V: View>(_ view: V, name: String, scheme: ColorScheme, output: URL) throws {
        let appearance = NSAppearance(named: scheme == .dark ? .darkAqua : .aqua)
        var image: CGImage?
        let content = view.environment(\.colorScheme, scheme)
            .environment(\.locale, Locale(identifier: "ko_KR"))
        let renderer = ImageRenderer(content: content)
        renderer.scale = 2
        if let appearance {
            appearance.performAsCurrentDrawingAppearance { image = renderer.cgImage }
        } else {
            image = renderer.cgImage
        }
        guard let image,
              let png = NSBitmapImageRep(cgImage: image).representation(using: .png, properties: [:]) else {
            throw PresentationError(message: name + ".png")
        }
        try png.write(to: output.appendingPathComponent(name + ".png"), options: .atomic)
    }
}

@MainActor
final class SlickDelegate: NSObject, NSApplicationDelegate {
    private let model = SlickModel()
    private let popover = NSPopover()
    private var item: NSStatusItem?
    private var settingsWindow: NSWindow?
    private var qrWindow: NSWindow?
    private var permissionWindow: NSWindow?

    func applicationDidFinishLaunching(_ notification: Notification) {
        // 응용 프로그램 폴더 밖이면 옮길지 한 번 묻고, 옮겼으면 새 위치에서 다시 열어요.
        if AppMover.offerIfNeeded() { return }
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        self.item = item
        item.button?.target = self
        item.button?.action = #selector(toggleMenu(_:))
        item.button?.sendAction(on: [.leftMouseUp])
        popover.behavior = .transient
        popover.animates = false
        popover.contentViewController = NSHostingController(rootView: TrayView(model: model, dismiss: { [weak self] in
            self?.popover.performClose(nil)
        }, quit: { NSApp.terminate(nil) }))
        model.onShowSettings = { [weak self] in self?.openSettings() }
        model.onShowQR = { [weak self] in self?.openQR() }
        model.onShowPermissions = { [weak self] in self?.openPermissions() }
        model.onStatusChange = { [weak self] in self?.refreshIcon() }
        model.onUninstalled = { [weak self] in
            guard let self else { return }
            self.popover.performClose(nil)
            for window in [self.settingsWindow, self.qrWindow, self.permissionWindow] { window?.close() }
            if let item = self.item { NSStatusBar.system.removeStatusItem(item) }
            self.item = nil
        }
        NotificationCenter.default.addObserver(self, selector: #selector(screensChanged),
                                               name: NSApplication.didChangeScreenParametersNotification, object: nil)
        NotificationCenter.default.addObserver(self, selector: #selector(appearanceChanged),
                                               name: NSApplication.didBecomeActiveNotification, object: nil)
        model.start()
    }

    @objc private func screensChanged() { model.displayChanged() }
    @objc private func appearanceChanged() { model.refresh() }

    @objc private func toggleMenu(_ sender: NSStatusBarButton) {
        if popover.isShown {
            popover.performClose(nil)
        } else {
            popover.show(relativeTo: sender.bounds, of: sender, preferredEdge: .minY)
        }
    }

    private func refreshIcon() {
        guard let button = item?.button else { return }
        let badge: NSColor = !model.settings.active ? .systemGray : model.hasError ? .systemRed : .systemGreen
        let image = NSImage(size: NSSize(width: 22, height: 19), flipped: false) { _ in
            let tint = NSColor.labelColor
            tint.setStroke()
            let screen = NSBezierPath(roundedRect: NSRect(x: 2.5, y: 5.5, width: 15.5, height: 11), xRadius: 2, yRadius: 2)
            screen.lineWidth = 1.5
            screen.stroke()
            let stand = NSBezierPath()
            stand.move(to: NSPoint(x: 10.25, y: 5.5))
            stand.line(to: NSPoint(x: 10.25, y: 2.5))
            stand.move(to: NSPoint(x: 7, y: 2.5))
            stand.line(to: NSPoint(x: 13.5, y: 2.5))
            stand.lineWidth = 1.5
            stand.stroke()
            NSColor.windowBackgroundColor.setFill()
            NSBezierPath(ovalIn: NSRect(x: 13, y: 1, width: 9, height: 9)).fill()
            badge.setFill()
            NSBezierPath(ovalIn: NSRect(x: 14, y: 2, width: 7, height: 7)).fill()
            return true
        }
        image.accessibilityDescription = model.trayTitle
        button.image = image
        button.toolTip = model.trayTitle + " · " + model.targetSummary
        button.setAccessibilityLabel(model.trayTitle)
    }

    private func openSettings() {
        if settingsWindow == nil {
            settingsWindow = makeWindow("Slick", size: SettingsView.size, content: SettingsView(model: model))
            settingsWindow?.identifier = NSUserInterfaceItemIdentifier("slick-settings")
        }
        show(settingsWindow)
    }

    private func openQR() {
        if qrWindow == nil {
            qrWindow = makeWindow("휴대폰 리모컨", size: QRView.size, content: QRView(model: model))
        }
        show(qrWindow)
    }

    private func openPermissions() {
        if permissionWindow == nil {
            let host = NSHostingView(rootView: PermissionView(model: model) { [weak self] in
                self?.permissionWindow?.close()
            })
            permissionWindow = makeWindow("손쉬운 사용", size: host.fittingSize, contentView: host, fullSize: false)
        }
        show(permissionWindow)
    }

    private func makeWindow<V: View>(_ title: String, size: CGSize, content: V) -> NSWindow {
        makeWindow(title, size: size, contentView: NSHostingView(rootView: content), fullSize: true)
    }

    private func makeWindow(_ title: String, size: CGSize, contentView: NSView, fullSize: Bool) -> NSWindow {
        var style: NSWindow.StyleMask = [.titled, .closable, .miniaturizable]
        if fullSize { style.insert(.fullSizeContentView) }
        let window = NSWindow(contentRect: NSRect(origin: .zero, size: size),
                              styleMask: style, backing: .buffered, defer: false)
        window.title = title
        window.isReleasedWhenClosed = false
        window.level = .modalPanel
        window.titlebarAppearsTransparent = fullSize
        window.isMovableByWindowBackground = true
        window.contentView = contentView
        window.delegate = self
        window.center()
        return window
    }

    private func show(_ window: NSWindow?) {
        NSApp.activate(ignoringOtherApps: true)
        window?.makeKeyAndOrderFront(nil)
    }
}

extension SlickDelegate: NSWindowDelegate {
    func windowWillClose(_ notification: Notification) {
        if (notification.object as? NSWindow) === settingsWindow { model.cancelListening() }
    }
}
