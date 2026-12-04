import AppKit
import ApplicationServices
import Carbon.HIToolbox

final class PresenterInput {
    var active = true
    var debounceMS = 250
    var mappings: [KeyMapping] = []
    var listening = false
    var passThrough: () -> Bool = { false }
    var onCapture: (UInt16?) -> Void = { _ in }
    var onAction: (SlideAction, UInt16) -> Void = { _, _ in }
    var onToggle: () -> Void = {}

    private var tap: CFMachPort?
    private var source: CFRunLoopSource?
    private var hotKey: EventHotKeyRef?
    private var hotKeyHandler: EventHandlerRef?
    private var lastAction: TimeInterval = -.infinity
    private var swallowed: Set<UInt16> = []
    private var capturePending = false

    func registerHotKey() -> Bool {
        guard hotKey == nil else { return true }
        var type = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
        let result = InstallEventHandler(GetApplicationEventTarget(), { _, _, context in
            guard let context else { return OSStatus(eventNotHandledErr) }
            let input = Unmanaged<PresenterInput>.fromOpaque(context).takeUnretainedValue()
            DispatchQueue.main.async { input.onToggle() }
            return noErr
        }, 1, &type, Unmanaged.passUnretained(self).toOpaque(), &hotKeyHandler)
        guard result == noErr else { return false }
        let id = EventHotKeyID(signature: 0x534C494B, id: 1)
        let registered = RegisterEventHotKey(UInt32(kVK_ANSI_P), UInt32(controlKey | optionKey),
                                              id, GetApplicationEventTarget(), 0, &hotKey) == noErr
        if !registered, let hotKeyHandler {
            RemoveEventHandler(hotKeyHandler)
            self.hotKeyHandler = nil
        }
        return registered
    }

    func startTap() -> Bool {
        guard AXIsProcessTrusted() else {
            stopTap()
            return false
        }
        if let tap {
            if !CGEvent.tapIsEnabled(tap: tap) { CGEvent.tapEnable(tap: tap, enable: true) }
            return true
        }
        let mask = (1 << CGEventType.keyDown.rawValue) | (1 << CGEventType.keyUp.rawValue)
        guard let tap = CGEvent.tapCreate(tap: .cgSessionEventTap, place: .headInsertEventTap,
                                          options: .defaultTap, eventsOfInterest: CGEventMask(mask),
                                          callback: { _, type, event, context in
            guard let context else { return Unmanaged.passUnretained(event) }
            return Unmanaged<PresenterInput>.fromOpaque(context).takeUnretainedValue()
                .handle(type, event)
        }, userInfo: Unmanaged.passUnretained(self).toOpaque()),
              let source = CFMachPortCreateRunLoopSource(nil, tap, 0) else { return false }
        self.tap = tap
        self.source = source
        CFRunLoopAddSource(CFRunLoopGetMain(), source, .commonModes)
        CGEvent.tapEnable(tap: tap, enable: true)
        return true
    }

    private func handle(_ type: CGEventType, _ event: CGEvent) -> Unmanaged<CGEvent>? {
        let pass = Unmanaged.passUnretained(event)
        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            swallowed.removeAll()
            if let tap { CGEvent.tapEnable(tap: tap, enable: true) }
            return pass
        }
        // Slick이 다른 프로그램에 보낸 키는 다시 가로채지 않아요(눌린 키 목록도 건드리지 않아요).
        if event.getIntegerValueField(.eventSourceUserData) == SlickEventMark.value { return pass }
        let key = UInt16(truncatingIfNeeded: event.getIntegerValueField(.keyboardEventKeycode))
        if type == .keyUp { return swallowed.remove(key) == nil ? pass : nil }
        guard type == .keyDown else { return pass }
        if event.getIntegerValueField(.keyboardEventAutorepeat) != 0 {
            return swallowed.contains(key) ? nil : pass
        }
        let protected: CGEventFlags = [.maskCommand, .maskControl, .maskAlternate]
        guard event.flags.intersection(protected).isEmpty else { return pass }

        if listening {
            swallowed.insert(key)
            guard !capturePending else { return nil }
            capturePending = true
            DispatchQueue.main.async { [weak self] in
                guard let self else { return }
                self.capturePending = false
                if self.listening { self.onCapture(key == kVK_Escape ? nil : key) }
            }
            return nil
        }
        guard active, !passThrough(), let mapping = mappings.first(where: { $0.code == key }) else { return pass }
        swallowed.insert(key)
        let now = ProcessInfo.processInfo.systemUptime
        if now - lastAction >= Double(debounceMS) / 1_000 {
            lastAction = now
            DispatchQueue.main.async { [weak self] in self?.onAction(mapping.action, key) }
        }
        return nil
    }

    private func stopTap() {
        if let tap { CFMachPortInvalidate(tap) }
        if let source { CFRunLoopRemoveSource(CFRunLoopGetMain(), source, .commonModes) }
        tap = nil
        source = nil
        swallowed.removeAll()
    }

    deinit {
        stopTap()
        if let hotKey { UnregisterEventHotKey(hotKey) }
        if let hotKeyHandler { RemoveEventHandler(hotKeyHandler) }
    }

    static func label(_ key: UInt16) -> String {
        let special: [UInt16: String] = [
            121: "PageDown", 116: "PageUp", 123: "←", 124: "→", 125: "↓", 126: "↑",
            36: "Return", 49: "Space", 117: "Delete", 51: "⌫", 48: "Tab", 115: "Home", 119: "End",
            122: "F1", 120: "F2", 99: "F3", 118: "F4", 96: "F5", 97: "F6", 98: "F7", 100: "F8",
            101: "F9", 109: "F10", 103: "F11", 111: "F12", 76: "Enter"
        ]
        if let name = special[key] { return name }
        guard let input = TISCopyCurrentKeyboardLayoutInputSource()?.takeRetainedValue(),
              let data = TISGetInputSourceProperty(input, kTISPropertyUnicodeKeyLayoutData) else { return "키 \(key)" }
        let layout = Unmanaged<CFData>.fromOpaque(data).takeUnretainedValue()
        guard let bytes = CFDataGetBytePtr(layout) else { return "키 \(key)" }
        var state: UInt32 = 0
        var length = 0
        var buffer = [UniChar](repeating: 0, count: 8)
        let result = bytes.withMemoryRebound(to: UCKeyboardLayout.self, capacity: 1) {
            UCKeyTranslate($0, key, UInt16(kUCKeyActionDisplay), 0, UInt32(LMGetKbdType()),
                           OptionBits(kUCKeyTranslateNoDeadKeysMask), &state, buffer.count, &length, &buffer)
        }
        guard result == noErr, length > 0 else { return "키 \(key)" }
        return String(utf16CodeUnits: buffer, count: length).uppercased()
    }
}
