import AppKit
import ApplicationServices
import Carbon.HIToolbox

/// «다른 프로그램» 모드에서 넘길 창: 발표 모니터에서 가장 앞에 있는 일반 창.
struct OtherWindow: Equatable {
    let pid: pid_t
    let windowID: CGWindowID
    let app: String
    let title: String?
    /// CG 전역 좌표(주 모니터 왼쪽 위가 원점, y가 아래로 커져요).
    let bounds: CGRect

    /// 상태·작동 기록에 보이는 이름: «Chrome · 문서.pdf».
    var label: String {
        guard let title, !title.isEmpty else { return app }
        return app + " · " + title
    }
}

/// Slick이 직접 만든 키 이벤트 표시. 프리젠터 키 가로채기가 이 표시가 있는 키는 그대로 보내서
/// PageDown을 다시 가로채 끝없이 넘기는 일이 없어요.
enum SlickEventMark {
    static let value: Int64 = 0x534C_494B // "SLIK"
}

enum OtherSendMode: String, CaseIterable, Identifiable, Codable {
    case quiet, reliable

    var id: Self { self }
    var title: String {
        switch self {
        case .quiet: return "조용히"
        case .reliable: return "확실하게"
        }
    }
}

@MainActor
enum OtherProgram {
    private static let minWidth: CGFloat = 320
    private static let minHeight: CGFloat = 200
    /// 창 넓이의 이 비율 이상이 발표 모니터 안에 있어야 그 모니터의 창으로 봐요.
    private static let insideRatio: CGFloat = 0.6
    /// 화면 기록 권한이 없을 때 AX로 읽은 마지막 창 제목(창 번호 기준).
    private static var titleCache: (id: CGWindowID, title: String?)?

    /// 발표 모니터(displayID)에서 앞쪽부터 첫 일반 창을 찾아요.
    static func find(on displayID: UInt32?) -> OtherWindow? {
        guard let displayID else { return nil }
        let display = CGDisplayBounds(displayID)
        guard display.width > 0, display.height > 0,
              let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID)
                as? [[String: Any]] else { return nil }
        let own = ProcessInfo.processInfo.processIdentifier
        for info in list {
            guard (info[kCGWindowLayer as String] as? Int) == 0,
                  ((info[kCGWindowAlpha as String] as? Double) ?? 1) > 0,
                  let pid = (info[kCGWindowOwnerPID as String] as? NSNumber)?.int32Value, pid != own,
                  let boundsInfo = info[kCGWindowBounds as String] as? NSDictionary,
                  let bounds = CGRect(dictionaryRepresentation: boundsInfo as CFDictionary),
                  bounds.width >= minWidth, bounds.height >= minHeight else { continue }
            let inside = bounds.intersection(display)
            guard !inside.isNull, inside.width * inside.height >= bounds.width * bounds.height * insideRatio else { continue }
            let running = NSRunningApplication(processIdentifier: pid)
            let app = running?.localizedName ?? (info[kCGWindowOwnerName as String] as? String) ?? "알 수 없는 앱"
            // 창 제목은 화면 기록 권한이 있어야 CG에서 받아요. 없으면 손쉬운 사용(AX)으로 읽어요.
            // AX 묻기는 메인 스레드(프리젠터 키 가로채기와 같은 곳)에서 돌아서, 창이 바뀔 때만 한 번 물어요.
            let windowID = (info[kCGWindowNumber as String] as? NSNumber)?.uint32Value ?? 0
            var title = (info[kCGWindowName as String] as? String).flatMap { $0.isEmpty ? nil : $0 }
            if title == nil {
                if let cached = titleCache, cached.id == windowID {
                    title = cached.title
                } else {
                    title = axWindow(pid: pid, matching: bounds).flatMap { axString($0, kAXTitleAttribute) }
                    titleCache = (windowID, title)
                }
            }
            return OtherWindow(pid: pid, windowID: windowID, app: app, title: title, bounds: bounds)
        }
        return nil
    }

    /// 넘기기에 쓰는 키(PageDown·PageUp·Home·End).
    static func keyCode(for action: SlideAction) -> CGKeyCode? {
        switch action {
        case .next: return CGKeyCode(kVK_PageDown)
        case .prev: return CGKeyCode(kVK_PageUp)
        case .first: return CGKeyCode(kVK_Home)
        case .last: return CGKeyCode(kVK_End)
        default: return nil
        }
    }

    static var canPost: Bool { AXIsProcessTrusted() }

    /// 조용히: 앱을 앞으로 가져오지 않고 그 앱(pid)에만 키를 보내요. 앱 안에서는 그 앱의 키 창이 받아요.
    static func sendQuietly(_ key: CGKeyCode, to window: OtherWindow) throws {
        guard canPost else { throw PresentationError(message: "손쉬운 사용 권한이 필요해요") }
        let events = try keyEvents(key)
        for event in events { event.postToPid(window.pid) }
    }

    /// 확실하게: 그 창을 잠깐 앞으로 가져와 키를 보내고, 원래 앞에 있던 앱으로 돌아가요.
    static func sendReliably(_ key: CGKeyCode, to window: OtherWindow) async throws {
        guard canPost else { throw PresentationError(message: "손쉬운 사용 권한이 필요해요") }
        guard let target = NSRunningApplication(processIdentifier: window.pid) else {
            throw PresentationError(message: "\(window.app) 앱을 찾지 못했어요")
        }
        let previous = NSWorkspace.shared.frontmostApplication
        let element = AXUIElementCreateApplication(window.pid)
        let axWindow = axWindow(pid: window.pid, matching: window.bounds)
        // 같은 앱 창이 작업 모니터에도 있으면(예: Chrome 두 창) 원래 쓰던 창으로 돌려놓을 수 있게 기억해요.
        var focusedValue: CFTypeRef?
        let focused: AXUIElement? = AXUIElementCopyAttributeValue(element, kAXFocusedWindowAttribute as CFString,
                                                                   &focusedValue) == .success
            && focusedValue.map({ CFGetTypeID($0) == AXUIElementGetTypeID() }) == true
            ? (focusedValue as! AXUIElement) : nil
        if let axWindow {
            AXUIElementSetAttributeValue(axWindow, kAXMainAttribute as CFString, kCFBooleanTrue)
            AXUIElementPerformAction(axWindow, kAXRaiseAction as CFString)
        }
        if previous?.processIdentifier != window.pid {
            bringFront(target, element: element)
            if !(await waitFront(window.pid)) {
                // 시스템이 앞으로 가져오기를 막으면 조용히 보내기로 대신해요.
                try sendQuietly(key, to: window)
                return
            }
        }
        let events = try keyEvents(key)
        for event in events { event.post(tap: .cghidEventTap) }
        // 키가 처리될 시간을 조금 준 뒤 원래 앱으로 돌아가요.
        try? await Task.sleep(for: .milliseconds(120))
        if let focused, let axWindow, !CFEqual(focused, axWindow) {
            AXUIElementSetAttributeValue(focused, kAXMainAttribute as CFString, kCFBooleanTrue)
            AXUIElementPerformAction(focused, kAXRaiseAction as CFString)
        }
        if let previous, previous.processIdentifier != window.pid, !previous.isTerminated {
            bringFront(previous, element: AXUIElementCreateApplication(previous.processIdentifier))
        }
    }

    private static func keyEvents(_ key: CGKeyCode) throws -> [CGEvent] {
        let source = CGEventSource(stateID: .privateState)
        guard let down = CGEvent(keyboardEventSource: source, virtualKey: key, keyDown: true),
              let up = CGEvent(keyboardEventSource: source, virtualKey: key, keyDown: false) else {
            throw PresentationError(message: "키를 만들지 못했어요")
        }
        for event in [down, up] {
            // 실제 키보드의 PageDown·Home 등은 fn 표시가 붙어 와요. ⌘·⌥ 같은 조합은 붙이지 않아요.
            event.flags = .maskSecondaryFn
            event.setIntegerValueField(.eventSourceUserData, value: SlickEventMark.value)
        }
        return [down, up]
    }

    private static func bringFront(_ app: NSRunningApplication, element: AXUIElement) {
        let result = AXUIElementSetAttributeValue(element, kAXFrontmostAttribute as CFString, kCFBooleanTrue)
        if result != .success { app.activate(options: [.activateIgnoringOtherApps]) }
    }

    private static func waitFront(_ pid: pid_t) async -> Bool {
        for _ in 0..<25 {
            if NSWorkspace.shared.frontmostApplication?.processIdentifier == pid { return true }
            try? await Task.sleep(for: .milliseconds(20))
        }
        return NSWorkspace.shared.frontmostApplication?.processIdentifier == pid
    }

    /// CG 창 사각형과 위치·크기가 같은 AX 창(둘 다 왼쪽 위 원점 전역 좌표).
    private static func axWindow(pid: pid_t, matching bounds: CGRect) -> AXUIElement? {
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.25)
        var value: CFTypeRef?
        guard AXUIElementCopyAttributeValue(app, kAXWindowsAttribute as CFString, &value) == .success,
              let windows = value as? [AXUIElement] else { return nil }
        return windows.first { window in
            AXUIElementSetMessagingTimeout(window, 0.25)
            guard let frame = axFrame(window) else { return false }
            return abs(frame.minX - bounds.minX) < 3 && abs(frame.minY - bounds.minY) < 3
                && abs(frame.width - bounds.width) < 3 && abs(frame.height - bounds.height) < 3
        }
    }

    private static func axFrame(_ window: AXUIElement) -> CGRect? {
        var positionValue: CFTypeRef?
        var sizeValue: CFTypeRef?
        guard AXUIElementCopyAttributeValue(window, kAXPositionAttribute as CFString, &positionValue) == .success,
              AXUIElementCopyAttributeValue(window, kAXSizeAttribute as CFString, &sizeValue) == .success,
              let positionValue, let sizeValue,
              CFGetTypeID(positionValue) == AXValueGetTypeID(), CFGetTypeID(sizeValue) == AXValueGetTypeID() else { return nil }
        var position = CGPoint.zero
        var size = CGSize.zero
        guard AXValueGetValue(positionValue as! AXValue, .cgPoint, &position),
              AXValueGetValue(sizeValue as! AXValue, .cgSize, &size) else { return nil }
        return CGRect(origin: position, size: size)
    }

    private static func axString(_ element: AXUIElement, _ attribute: String) -> String? {
        var value: CFTypeRef?
        guard AXUIElementCopyAttributeValue(element, attribute as CFString, &value) == .success,
              let text = value as? String, !text.isEmpty else { return nil }
        return text
    }
}
