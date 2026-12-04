import AppKit
import Carbon
import WebKit

struct PresentationError: LocalizedError {
    let message: String
    var errorDescription: String? { message }
}

@MainActor
final class OfficePresentation {
    private var scripts: [String: NSAppleScript] = [:]

    func status(for target: Target, action: SlideAction? = nil) throws -> SlideStatus {
        guard let id = target.bundleID,
              let app = NSRunningApplication.runningApplications(withBundleIdentifier: id).first,
              let url = app.bundleURL else {
            return SlideStatus(detail: "\(target.title) 앱을 열고 발표를 시작해 주세요")
        }
        if action == nil {
            let address = NSAppleEventDescriptor(bundleIdentifier: id)
            let permission = AEDeterminePermissionToAutomateTarget(address.aeDesc, typeWildCard, typeWildCard, false)
            if permission != noErr {
                return SlideStatus(detail: "일반에서 \(target.title) 자동화 권한을 확인해 주세요")
            }
        }
        return try execute(target, appURL: url, action: action)
    }

    func requestPermission(for target: Target) throws -> SlideStatus {
        guard let id = target.bundleID,
              let app = NSRunningApplication.runningApplications(withBundleIdentifier: id).first,
              let url = app.bundleURL else {
            return SlideStatus(detail: "\(target.title) 앱을 열고 다시 시도해 주세요")
        }
        return try execute(target, appURL: url, action: nil)
    }

    private func execute(_ target: Target, appURL: URL, action: SlideAction?) throws -> SlideStatus {
        let path = appURL.path
        let cacheKey = path + ":" + (action?.rawValue ?? "")
        let escapedPath = path.replacingOccurrences(of: "\\", with: "\\\\")
            .replacingOccurrences(of: "\"", with: "\\\"")
        let source = target == .keynote ? keynote(action, path: escapedPath) : powerpoint(action, path: escapedPath)
        guard let script = scripts[cacheKey] ?? NSAppleScript(source: source) else {
            throw PresentationError(message: "\(target.title) 제어 명령을 준비하지 못했어요")
        }
        var error: NSDictionary?
        let result = script.executeAndReturnError(&error)
        if let error {
            let code = (error[NSAppleScript.errorNumber] as? NSNumber)?.intValue
            if code == -1743 || code == -1744 {
                throw PresentationError(message: "시스템 설정에서 Slick의 \(target.title) 자동화를 허용해 주세요")
            }
            let detail = error[NSAppleScript.errorMessage] as? String ?? "오류 \(code ?? 0)"
            throw PresentationError(message: "\(target.title) 제어에 실패했어요. \(detail)")
        }
        scripts[cacheKey] = script
        let ready = result.atIndex(1)?.booleanValue ?? false
        return SlideStatus(ready: ready, current: result.atIndex(2).map { Int($0.int32Value) },
                           total: result.atIndex(3).map { Int($0.int32Value) },
                           black: result.atIndex(4)?.booleanValue ?? false,
                           detail: ready ? "발표 중이에요" : "슬라이드 쇼를 시작해 주세요")
    }

    private func powerpoint(_ action: SlideAction?, path: String) -> String {
        let command: String
        switch action {
        case .next: command = "go to next slide showView"
        case .prev: command = "go to previous slide showView"
        case .first: command = "go to first slide showView"
        case .last: command = "go to last slide showView"
        case .black:
            command = """
            if slide state of showView is slide show state black screen then
                set slide state of showView to slide show state running
            else
                set slide state of showView to slide show state black screen
            end if
            """
        default: command = ""
        }
        return """
        with timeout of 3 seconds
            tell application "\(path)"
                if (count of slide show windows) is 0 then return {false, 0, 0, false}
                set showView to slide show view of slide show window 1
                \(command)
                set pageNumber to 0
                set totalPages to 0
                try
                    set pageNumber to current show position of showView
                end try
                try
                    set totalPages to count of slides of presentation of slide show window 1
                on error
                    try
                        set totalPages to count of slides of active presentation
                    end try
                end try
                return {true, pageNumber, totalPages, slide state of showView is slide show state black screen}
            end tell
        end timeout
        """
    }

    private func keynote(_ action: SlideAction?, path: String) -> String {
        let command: String
        switch action {
        case .next: command = "show next"
        case .prev: command = "show previous"
        case .first: command = "show (first slide of deck whose skipped is false)"
        case .last: command = "show (last slide of deck whose skipped is false)"
        default: command = ""
        }
        return """
        with timeout of 3 seconds
            tell application "\(path)"
                if not playing or (count of documents) is 0 then return {false, 0, 0, false}
                set deck to front document
                \(command)
                return {true, slide number of current slide of deck, count of slides of deck, false}
            end tell
        end timeout
        """
    }
}

final class ClickThroughPanel: NSPanel {
    var interactive = false {
        didSet {
            ignoresMouseEvents = !interactive
            if !interactive, isKeyWindow { resignKey() }
        }
    }
    override var canBecomeKey: Bool { interactive }
    override var canBecomeMain: Bool { false }

    init() {
        super.init(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        isReleasedWhenClosed = false
        hidesOnDeactivate = false
        ignoresMouseEvents = true
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
    }
}

@MainActor
final class WebPresentation: NSObject, WKNavigationDelegate, WKUIDelegate {
    private let panel = ClickThroughPanel()
    private let web = WKWebView()
    private let cover = NSView()
    private var requestedURL: URL?
    private var loaded = false
    var onChange: () -> Void = {}
    private(set) var detail = "웹 발표 창을 열어 주세요"

    override init() {
        super.init()
        panel.level = .floating
        panel.backgroundColor = .black
        let content = NSView()
        panel.contentView = content
        cover.wantsLayer = true
        cover.layer?.backgroundColor = NSColor.black.cgColor
        cover.isHidden = true
        for view in [web, cover] {
            view.translatesAutoresizingMaskIntoConstraints = false
            content.addSubview(view)
            NSLayoutConstraint.activate([
                view.leadingAnchor.constraint(equalTo: content.leadingAnchor),
                view.trailingAnchor.constraint(equalTo: content.trailingAnchor),
                view.topAnchor.constraint(equalTo: content.topAnchor),
                view.bottomAnchor.constraint(equalTo: content.bottomAnchor)
            ])
        }
        web.navigationDelegate = self
        web.uiDelegate = self
    }

    var isOpen: Bool { panel.isVisible }
    var isEditing: Bool { panel.interactive && panel.isKeyWindow }
    var status: SlideStatus {
        SlideStatus(ready: isOpen && loaded, black: isOpen && !cover.isHidden, detail: detail)
    }

    func show(on screen: NSScreen?, url: String, interactive: Bool) {
        guard let screen else { return }
        panel.setFrame(screen.frame, display: true)
        panel.interactive = interactive
        let address = url.trimmingCharacters(in: .whitespacesAndNewlines)
        let withScheme = Self.normalizeSlideURL(address.contains("://") ? address : "https://" + address)
        guard Self.isUsableSlideURL(address),
              let target = URL(string: withScheme), ["https", "http"].contains(target.scheme ?? ""),
              target.host != nil else {
            hide()
            detail = "웹 슬라이드 주소를 먼저 넣어 주세요(구글 슬라이드는 발표 파일의 링크)"
            onChange()
            return
        }
        panel.orderFrontRegardless()
        if requestedURL != target {
            requestedURL = target
            cover.isHidden = true
            loaded = false
            detail = "웹 슬라이드를 여는 중이에요"
            web.load(URLRequest(url: target))
        }
        onChange()
    }

    func setInteraction(_ enabled: Bool) { panel.interactive = enabled }
    func hide() {
        panel.orderOut(nil)
        cover.isHidden = true
        if requestedURL == nil { detail = "웹 발표 창을 열어 주세요" }
    }

    func execute(_ action: SlideAction) async throws -> SlideStatus {
        guard isOpen else { throw PresentationError(message: detail) }
        if action == .black {
            cover.isHidden.toggle()
        } else {
            guard loaded else { throw PresentationError(message: detail) }
            // 1) Reveal.js는 API로 넘겨요. 2) 그 밖에는 진짜 키 이벤트를 웹뷰에 보내요(Canva 등은 스크립트로 만든 키를 무시해요).
            // 3) 진짜 키를 보낼 수 없을 때만 예전 스크립트 키로 대신해요. 한 번 넘길 때 한 길만 써요.
            let reveal = try? await web.evaluateJavaScript(Self.revealScript(action)) as? String
            try Task.checkCancellation()
            if reveal != "reveal", !sendNativeKey(action) {
                let result = try await web.evaluateJavaScript(Self.navigationScript(action)) as? String
                if result == "unavailable" {
                    throw PresentationError(message: "발표 화면을 연 뒤 다시 시도해 주세요")
                }
            }
        }
        return status
    }

    /// 웹뷰를 패널의 첫 응답자로 두고 PageDown 등 키를 패널에 바로 보내요. 패널을 키 창으로 만들지 않아서
    /// 앱이 앞으로 나오거나 작업 창의 포커스를 뺏지 않아요. 보낼 수 없으면 false.
    private func sendNativeKey(_ action: SlideAction) -> Bool {
        let keys: [SlideAction: (code: Int, character: Int)] = [
            .next: (kVK_PageDown, NSPageDownFunctionKey), .prev: (kVK_PageUp, NSPageUpFunctionKey),
            .first: (kVK_Home, NSHomeFunctionKey), .last: (kVK_End, NSEndFunctionKey)
        ]
        guard panel.isVisible, let key = keys[action],
              let scalar = UnicodeScalar(key.character) else { return false }
        if panel.firstResponder !== web, !panel.makeFirstResponder(web) { return false }
        let characters = String(Character(scalar))
        let events = [NSEvent.EventType.keyDown, .keyUp].compactMap { type in
            NSEvent.keyEvent(with: type, location: .zero, modifierFlags: [.function],
                             timestamp: ProcessInfo.processInfo.systemUptime, windowNumber: panel.windowNumber,
                             context: nil, characters: characters, charactersIgnoringModifiers: characters,
                             isARepeat: false, keyCode: UInt16(key.code))
        }
        guard events.count == 2 else { return false }
        events.forEach { panel.sendEvent($0) }
        return true
    }

    func webView(_ webView: WKWebView, didStartProvisionalNavigation navigation: WKNavigation!) {
        loaded = false
        detail = "웹 슬라이드를 여는 중이에요"
        onChange()
    }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
        loaded = true
        detail = "웹 발표 창이 열려 있어요"
        onChange()
    }

    func webView(_ webView: WKWebView, didFail navigation: WKNavigation!, withError error: Error) {
        navigationFailed(error)
    }

    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: Error) {
        navigationFailed(error)
    }

    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) {
        requestedURL = nil
        loaded = false
        detail = "웹 발표 창을 다시 열어 주세요"
        onChange()
    }

    private func navigationFailed(_ error: Error) {
        guard (error as NSError).code != NSURLErrorCancelled else { return }
        requestedURL = nil
        loaded = false
        detail = "웹 슬라이드를 불러오지 못했어요"
        onChange()
    }

    /// 열어도 되는 발표 주소인지 봐요. 비었거나, 특정 발표가 아닌 구글 슬라이드 첫 화면(로그인 필요)이면 열지 않아요.
    nonisolated static func isUsableSlideURL(_ url: String) -> Bool {
        let trimmed = url.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty,
              let parsed = URL(string: trimmed.contains("://") ? trimmed : "https://" + trimmed),
              let host = parsed.host?.lowercased() else { return false }
        if host == "docs.google.com", parsed.path.lowercased().hasPrefix("/presentation"),
           !parsed.path.contains("/d/") { return false }
        return true
    }

    /// 구글 슬라이드 편집·발표 주소를 로그인 없이 보는 «임베드» 보기로 바꿔요.
    static func normalizeSlideURL(_ url: String) -> String {
        let pattern = #"^https?://docs\.google\.com/presentation/d/(e/)?([A-Za-z0-9_-]+)"#
        guard let regex = try? NSRegularExpression(pattern: pattern, options: [.caseInsensitive]),
              let match = regex.firstMatch(in: url, range: NSRange(url.startIndex..., in: url)),
              let idRange = Range(match.range(at: 2), in: url) else { return url }
        let kind = match.range(at: 1).location != NSNotFound ? "e/" : ""
        return "https://docs.google.com/presentation/d/\(kind)\(url[idRange])/embed?start=false&loop=false&rm=minimal"
    }

    /// 로그인 화면으로 넘어가지 않게 해요. 로그인용 직접 클릭을 켰을 때만 열어요.
    func webView(_ webView: WKWebView, decidePolicyFor navigationAction: WKNavigationAction,
                 decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        let url = navigationAction.request.url
        let signIn = url?.host?.lowercased() == "accounts.google.com" || (url?.path.hasPrefix("/ServiceLogin") ?? false)
        if signIn, !panel.interactive {
            detail = "로그인 화면은 막았어요. 링크 공유를 «링크가 있는 모든 사용자»로 바꿔 주세요"
            onChange()
            decisionHandler(.cancel)
            return
        }
        decisionHandler(.allow)
    }

    func webView(_ webView: WKWebView, createWebViewWith configuration: WKWebViewConfiguration,
                 for navigationAction: WKNavigationAction, windowFeatures: WKWindowFeatures) -> WKWebView? {
        if navigationAction.targetFrame == nil, panel.interactive {
            webView.load(navigationAction.request)
        }
        return nil
    }

    /// Reveal.js 발표면 API로 넘기고 'reveal'을 돌려줘요. 아니면 아무것도 하지 않고 'none'.
    private static func revealScript(_ action: SlideAction) -> String {
        """
        (() => {
          const action = "\(action.rawValue)";
          const reveal = window.Reveal;
          if (!reveal?.isReady?.()) return 'none';
          if (action === 'next') reveal.next();
          if (action === 'prev') reveal.prev();
          if (action === 'first') reveal.slide(0);
          if (action === 'last') {
            const last = reveal.getSlides().at(-1);
            if (last) {
              const index = reveal.getIndices(last);
              reveal.slide(index.h, index.v);
            }
          }
          return 'reveal';
        })()
        """
    }

    /// 진짜 키를 보낼 수 없을 때만 쓰는 예전 방식(스크립트로 만든 키라 무시하는 사이트가 있어요).
    private static func navigationScript(_ action: SlideAction) -> String {
        """
        (() => {
          const action = "\(action.rawValue)";
          const reveal = window.Reveal;
          if (reveal?.isReady?.()) {
            if (action === 'next') reveal.next();
            if (action === 'prev') reveal.prev();
            if (action === 'first') reveal.slide(0);
            if (action === 'last') {
              const last = reveal.getSlides().at(-1);
              if (last) {
                const index = reveal.getIndices(last);
                reveal.slide(index.h, index.v);
              }
            }
            return 'reveal';
          }
          const keys = {
            next: ['ArrowRight', 39], prev: ['ArrowLeft', 37],
            first: ['Home', 36], last: ['End', 35]
          };
          const entry = keys[action];
          if (!entry || !document.body) return 'unavailable';
          const [key, keyCode] = entry;
          const target = document.querySelector('.punch-viewer-content')
            || (document.activeElement instanceof HTMLIFrameElement ? null : document.activeElement)
            || document.body;
          const options = { key, code: key, keyCode, which: keyCode, bubbles: true, cancelable: true };
          target.dispatchEvent(new KeyboardEvent('keydown', options));
          target.dispatchEvent(new KeyboardEvent('keyup', options));
          return 'keyboard';
        })()
        """
    }
}
