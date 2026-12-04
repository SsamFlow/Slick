import AppKit
import Combine
import ServiceManagement
import SwiftUI

@MainActor
final class SlickModel: ObservableObject {
    @Published private(set) var settings: Settings
    @Published private(set) var monitors: [Monitor]
    @Published private(set) var slide = SlideStatus()
    @Published private(set) var relayState: RelayState = .disabled
    @Published private(set) var remoteCount = 0
    @Published private(set) var inputReady = false
    @Published private(set) var hotKeyReady = true
    @Published private(set) var listening = false
    @Published private(set) var logs: [LogEntry] = []
    @Published private(set) var saveNote: String?
    @Published private(set) var webOpen = false
    @Published private(set) var loginNote: String?
    @Published var requestedTab: SettingsTab?
    let updater: Updater

    private let sample: Bool
    private let store = SettingsStore()
    private lazy var relay = Relay()
    private lazy var input = PresenterInput()
    private lazy var office = OfficePresentation()
    private lazy var web = WebPresentation()
    private lazy var blackPanel = ClickThroughPanel()
    private lazy var osd = OSDWindow()
    private lazy var identifier = MonitorIdentifier()
    private var timer: Timer?
    private var saveNoteTask: Task<Void, Never>?
    private var listeningTask: Task<Void, Never>?
    private var automationError: String?
    /// 웹 슬라이드·다른 프로그램 명령은 순서대로 하나씩 처리해요(확실하게 보내기는 잠깐 기다려요).
    private var commandTask: Task<Void, Never>?
    private var pendingCommands: [(action: SlideAction, source: String)] = []
    private var commandGeneration = 0
    private var updaterChange: AnyCancellable?

    var onShowQR: () -> Void = {}
    var onShowSettings: () -> Void = {}
    var onShowPermissions: () -> Void = {}
    var onStatusChange: () -> Void = {}

    init(sample: Bool = false, sampleTarget: Target = .powerpoint) {
        self.sample = sample
        updater = Updater(sample: sample)
        if sample {
            var example = Settings()
            example.target = sampleTarget
            example.room = "SlickDemo2026abc"
            example.remotePaired = true
            // 예시 모니터 3대: 가운데 주 모니터, 왼쪽 프로젝터(발표), 오른쪽 세로형. NSScreen처럼 y가 위로 커져요.
            example.monitorID = 2
            example.monitorName = "EPSON PJ"
            example.monitorWidth = 1920
            example.monitorHeight = 1080
            settings = example
            monitors = [
                .init(id: 1, index: 1, name: "DELL U2720Q", primary: true, frame: CGRect(x: 0, y: 0, width: 2560, height: 1440)),
                .init(id: 2, index: 2, name: "EPSON PJ", primary: false, frame: CGRect(x: -1920, y: 120, width: 1920, height: 1080)),
                .init(id: 3, index: 3, name: "BenQ GW2480", primary: false, frame: CGRect(x: 2560, y: -240, width: 1080, height: 1920))
            ]
            slide = sampleTarget == .other
                ? SlideStatus(ready: true, name: "Chrome · 수업 자료.pdf", detail: "발표 모니터에서 맨 앞에 있는 창을 넘겨요")
                : SlideStatus(ready: true, current: 12, total: 30)
            relayState = .connected
            remoteCount = 1
            inputReady = true
            if sampleTarget != .other { saveNote = "자동 저장됨" }
        } else {
            monitors = Monitor.connected()
            do {
                settings = try store.load()
            } catch {
                settings = Settings()
                saveNote = "설정 파일을 읽지 못했어요"
                logs = [.init(source: "설정", detail: error.localizedDescription, success: false)]
            }
        }
        // 업데이트 상태가 바뀌면 메뉴와 설정 화면도 다시 그려요.
        updaterChange = updater.objectWillChange.sink { [weak self] _ in self?.objectWillChange.send() }
    }

    /// 저장한 모니터를 displayID → 이름·크기 → 이름 순서로 찾아요. 없으면 주 모니터가 아닌 첫 모니터로 띄우고
    /// missing을 켜요. 대신 쓰는 모니터는 저장하지 않아서 원래 모니터를 다시 꽂으면 그쪽으로 돌아가요.
    var monitorMatch: (monitor: Monitor?, missing: Bool) {
        let fallback = monitors.first { !$0.primary } ?? monitors.first
        guard let id = settings.monitorID else { return (fallback, false) }
        if let exact = monitors.first(where: { $0.id == id }) { return (exact, false) }
        if let name = settings.monitorName {
            let named = monitors.filter { $0.name == name }
            let sized = named.filter { candidate in
                guard let width = settings.monitorWidth, let height = settings.monitorHeight else { return false }
                return abs(Double(candidate.frame.width) - width) < 1 && abs(Double(candidate.frame.height) - height) < 1
            }
            if sized.count == 1 { return (sized[0], false) }
            if named.count == 1 { return (named[0], false) }
        }
        return (fallback, true)
    }
    var monitor: Monitor? { monitorMatch.monitor }
    var monitorMissing: Bool { monitorMatch.missing }
    var savedMonitorName: String { settings.monitorName ?? "고른 모니터" }
    private var screen: NSScreen? {
        NSScreen.screens.first { $0.displayID == monitor?.id } ?? NSScreen.screens.first
    }
    /// 넘김 알림을 띄울 작업 모니터: 마우스가 있는 모니터 → 주 모니터 → 다른 모니터 순서로 고르되,
    /// 청중이 보는 발표 모니터는 모니터가 하나뿐일 때만 써요.
    private var workScreen: NSScreen? {
        let presenting = screen?.displayID
        let screens = NSScreen.screens
        let mouse = NSEvent.mouseLocation
        if let under = screens.first(where: { NSMouseInRect(mouse, $0.frame, false) }), under.displayID != presenting {
            return under
        }
        return screens.first { $0.displayID != presenting } ?? screen
    }
    var monitorLabel: String {
        if monitorMissing { return "발표 모니터 연결 안 됨" }
        return monitor.map { "모니터 \($0.index)" } ?? "모니터 연결 대기"
    }

    /// 설정 그림과 메뉴 막대가 함께 쓰는 발표 모니터 지정.
    func selectMonitor(_ monitor: Monitor) {
        var updated = settings
        updated.monitorID = monitor.id
        updated.monitorName = monitor.name
        updated.monitorWidth = Double(monitor.frame.width)
        updated.monitorHeight = Double(monitor.frame.height)
        guard updated != settings else { return }
        apply(updated)
    }

    /// 모든 모니터 가운데에 번호와 이름을 2초 동안 띄워요.
    func identifyMonitors() {
        guard !sample else { return }
        identifier.show(monitors, presenting: monitorMissing ? nil : monitor?.id)
    }
    var hasError: Bool { settings.active && (!slide.ready || !inputReady) }
    var statusTitle: String {
        if !settings.active { return "일시정지 중이에요" }
        if !inputReady { return "키 제어 권한이 필요해요" }
        return slide.ready ? "켜져 있어요" : "발표를 기다리고 있어요"
    }
    var trayTitle: String {
        if !settings.active { return "Slick 일시정지" }
        return hasError ? "Slick 확인 필요" : "Slick 켜짐"
    }
    /// 상태 요약·메뉴 막대에 쓰는 대상 이름. 다른 프로그램은 잡힌 창(«Chrome · 문서.pdf»)을 보여 줘요.
    var targetSummary: String {
        if settings.target == .other, let name = slide.name { return name }
        return settings.target.title
    }
    var connectionLabel: String {
        guard settings.relayEnabled else { return RelayState.disabled.label }
        guard settings.remotePaired else { return "QR 창을 열면 연결돼요" }
        guard relayState == .connected else { return relayState.label }
        return remoteCount == 0 ? "휴대폰 연결을 기다려요" : "휴대폰 \(remoteCount)대가 연결됐어요"
    }

    func start(quietLaunch: Bool) {
        guard !sample else { return }
        input.onToggle = { [weak self] in self?.toggle() }
        input.onAction = { [weak self] action, key in
            self?.execute(action, source: "프리젠터 (\(PresenterInput.label(key)))")
        }
        input.onCapture = { [weak self] key in self?.finishListening(key) }
        input.passThrough = { [weak self] in
            (NSApp.isActive && NSApp.keyWindow != nil) || (self?.webOpen == true && self?.web.isEditing == true)
        }
        hotKeyReady = input.registerHotKey()
        if !hotKeyReady { log("단축키", "⌃⌥P를 등록하지 못했어요", false) }
        relay.onState = { [weak self] state, count in
            guard let self else { return }
            self.relayState = state
            self.remoteCount = count
            self.publish()
        }
        relay.onCommand = { [weak self] action in
            // 전달 확인을 먼저 내보낼 수 있도록 AppleScript 실행을 다음 작업으로 넘겨요.
            DispatchQueue.main.async { self?.execute(action, source: "휴대폰 리모컨") }
        }
        relay.configure(settings)
        applyInput()
        syncLoginStatus()
        if !quietLaunch, settings.usesWebViewer { showWeb() }
        refresh()
        updater.isPresenting = { [weak self] in self?.isPresenting ?? false }
        updater.autoUpdate = { [weak self] in self?.settings.autoUpdate ?? false }
        updater.onLog = { [weak self] detail, success in self?.log("업데이트", detail, success) }
        updater.start()
        timer = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [weak self] _ in
            Task { @MainActor in self?.refresh() }
        }
    }

    func set<Value: Equatable>(_ field: WritableKeyPath<Settings, Value>, _ value: Value) {
        guard settings[keyPath: field] != value else { return }
        var updated = settings
        updated[keyPath: field] = value
        apply(updated)
    }

    func binding<Value: Equatable>(_ field: WritableKeyPath<Settings, Value>) -> Binding<Value> {
        Binding(get: { self.settings[keyPath: field] }, set: { self.set(field, $0) })
    }

    func toggle() { set(\.active, !settings.active) }

    /// 메뉴의 «업데이트 확인…»: 일반 탭을 열고 바로 확인해요.
    func showUpdates() {
        requestedTab = .general
        onShowSettings()
        updater.check(manual: true)
    }

    /// PowerPoint·Keynote 슬라이드 쇼가 재생 중이거나, 웹 발표 창이 열려 있거나,
    /// 다른 프로그램 모드에서 발표 모니터에 넘길 창이 있으면 발표 중으로 봐요.
    var isPresenting: Bool {
        if webOpen { return true }
        if settings.target == .other, otherWindow != nil { return true }
        if !settings.usesWebViewer, slide.ready { return true }
        return [Target.powerpoint, .keynote].contains { target in
            (try? office.status(for: target).ready) == true
        }
    }
    func select(_ target: Target) {
        if settings.target != target {
            set(\.target, target)
        } else if settings.usesWebViewer, !webOpen {
            showWeb()
        }
    }

    private func apply(_ updated: Settings) {
        guard !sample else { return }
        let previous = settings
        settings = updated
        if previous.target != updated.target || previous.usesWebViewer != updated.usesWebViewer {
            automationError = nil
            blackPanel.orderOut(nil)
            commandTask?.cancel()
            commandTask = nil
            commandGeneration += 1
            pendingCommands.removeAll()
        }
        if !updated.usesWebViewer {
            hideWeb()
        } else if !previous.usesWebViewer || previous.webURL != updated.webURL ||
                    (webOpen && previous.monitorID != updated.monitorID) {
            showWeb()
        } else if webOpen && previous.webInteraction != updated.webInteraction {
            web.setInteraction(updated.webInteraction)
        }
        if previous.monitorID != updated.monitorID, blackPanel.isVisible, let screen {
            blackPanel.setFrame(screen.frame, display: true)
        }
        if previous.startAtLogin != updated.startAtLogin { updateLogin() }
        applyInput()
        relay.configure(settings)
        save()
        refresh()
    }

    private func save() {
        saveNoteTask?.cancel()
        do {
            try store.save(settings)
            saveNote = "자동 저장됨"
            saveNoteTask = Task { [weak self] in
                try? await Task.sleep(for: .seconds(2))
                if !Task.isCancelled { self?.saveNote = nil }
            }
        } catch {
            saveNote = "설정을 저장하지 못했어요"
            log("설정", error.localizedDescription, false)
        }
    }

    private func applyInput() {
        input.active = settings.active
        input.debounceMS = min(2_000, max(0, settings.debounceMS))
        input.mappings = settings.keys
    }

    func startListening() {
        inputReady = input.startTap()
        guard inputReady else {
            onShowPermissions()
            return
        }
        listeningTask?.cancel()
        listening = true
        input.listening = true
        listeningTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(20))
            if !Task.isCancelled { self?.cancelListening() }
        }
    }

    func cancelListening() {
        guard listening else { return }
        listeningTask?.cancel()
        listening = false
        input.listening = false
    }

    private func finishListening(_ key: UInt16?) {
        cancelListening()
        guard let key else { return }
        var keys = settings.keys
        guard !keys.contains(where: { $0.code == key }) else {
            saveNoteTask?.cancel()
            saveNote = "이미 등록된 키예요"
            return
        }
        keys.append(.init(code: key, action: .next))
        set(\.keys, keys)
    }

    func assign(_ key: UInt16, action: SlideAction) {
        set(\.keys, settings.keys.map { $0.code == key ? KeyMapping(code: key, action: action) : $0 })
    }

    func remove(_ key: UInt16) { set(\.keys, settings.keys.filter { $0.code != key }) }

    func showWeb() {
        guard settings.usesWebViewer else { return }
        web.onChange = { [weak self] in
            guard let self else { return }
            self.webOpen = self.web.isOpen
            self.refresh()
        }
        web.show(on: screen, url: settings.webURL, interactive: settings.webInteraction)
        webOpen = web.isOpen
        refresh()
    }

    func hideWeb() {
        guard webOpen else { return }
        web.hide()
        webOpen = false
        refresh()
    }

    func displayChanged() {
        monitors = Monitor.connected()
        if webOpen {
            if screen == nil { hideWeb() } else { showWeb() }
        }
        if blackPanel.isVisible {
            // 다른 프로그램 모드는 대신 쓰는 모니터(작업 모니터일 수 있어요)를 가리지 않아요.
            if let screen, !(settings.target == .other && monitorMissing) {
                blackPanel.setFrame(screen.frame, display: true)
            } else {
                blackPanel.orderOut(nil)
            }
        }
        refresh()
    }

    /// «다른 프로그램» 모드에서 넘길 창. 저장한 발표 모니터가 빠져 있으면 대신 쓰는 모니터의 작업 창에
    /// 키를 보내지 않도록 찾지 않아요.
    var otherWindow: OtherWindow? {
        guard !sample, !settings.usesWebViewer, !monitorMissing, let id = monitor?.id else { return nil }
        return OtherProgram.find(on: id)
    }

    private func otherStatus(_ window: OtherWindow?) -> SlideStatus {
        let black = blackPanel.isVisible
        if monitorMissing { return SlideStatus(black: black, detail: "발표 모니터가 연결돼 있지 않아요") }
        guard let window else { return SlideStatus(black: black, detail: "발표 모니터에 넘길 창을 띄워 주세요") }
        return SlideStatus(ready: true, black: black, name: window.label, detail: "넘길 창 · " + window.label)
    }

    func pairRemote() { set(\.remotePaired, true) }

    func renewQR() {
        var updated = settings
        updated.renewRoom()
        apply(updated)
    }

    func reconnectRelay() { relay.configure(settings, reconnect: true) }

    func copyLink() -> Bool {
        guard settings.relayEnabled, let url = settings.mobileURL else { return false }
        pairRemote()
        NSPasteboard.general.clearContents()
        return NSPasteboard.general.setString(url.absoluteString, forType: .string)
    }

    func refresh() {
        guard !sample else { return }
        let permission = input.startTap()
        if permission != inputReady { inputReady = permission }
        if !permission { cancelListening() }
        switch settings.target {
        case .other:
            slide = settings.usesWebViewer ? web.status : otherStatus(otherWindow)
        case .powerpoint, .keynote:
            do {
                slide = try office.status(for: settings.target)
                if slide.ready { automationError = nil }
            } catch {
                slide = SlideStatus(detail: error.localizedDescription)
            }
            if let automationError, !slide.ready { slide.detail = automationError }
            if settings.target == .keynote {
                if !slide.ready { blackPanel.orderOut(nil) }
                slide.black = blackPanel.isVisible
            }
        }
        publish()
    }

    func requestAutomation() {
        guard settings.target.usesAutomation else { return }
        do {
            slide = try office.requestPermission(for: settings.target)
            automationError = nil
            log("자동화", slide.detail, slide.ready)
        } catch {
            automationError = error.localizedDescription
            log("자동화", error.localizedDescription, false)
        }
        refresh()
    }

    private func publish() {
        if settings.relayEnabled, settings.remotePaired, relayState == .connected {
            relay.publish(active: settings.active, target: settings.target, status: slide)
        }
        onStatusChange()
    }

    func execute(_ action: SlideAction, source: String) {
        if action == .toggle {
            toggle()
            log(source, statusTitle, true)
            return
        }
        guard settings.active else {
            log(source, "일시정지 상태예요", false)
            return
        }
        if settings.target == .other {
            queueCommand(action, source: source)
            return
        }
        do {
            let keynoteBlack = settings.target == .keynote && action == .black
            slide = try office.status(for: settings.target, action: action)
            automationError = nil
            guard slide.ready else { throw PresentationError(message: slide.detail) }
            if settings.target == .keynote {
                if keynoteBlack { try toggleCover() }
                slide.black = blackPanel.isVisible
            }
            didExecute(action, source: source)
        } catch {
            automationError = error.localizedDescription
            log(source, error.localizedDescription, false)
            refresh()
        }
    }

    private func queueCommand(_ action: SlideAction, source: String) {
        pendingCommands.append((action, source))
        guard commandTask == nil else { return }
        let generation = commandGeneration
        commandTask = Task { [weak self] in
            guard let self else { return }
            defer { if self.commandGeneration == generation { self.commandTask = nil } }
            while !self.pendingCommands.isEmpty {
                guard !Task.isCancelled, self.commandGeneration == generation, self.settings.active else {
                    if self.commandGeneration == generation { self.pendingCommands.removeAll() }
                    return
                }
                let (action, source) = self.pendingCommands.removeFirst()
                do {
                    let result = self.settings.usesWebViewer
                        ? try await self.web.execute(action)
                        : try await self.executeOther(action)
                    guard !Task.isCancelled, self.commandGeneration == generation else { return }
                    self.slide = result
                    self.didExecute(action, source: source)
                } catch {
                    if !Task.isCancelled { self.log(source, error.localizedDescription, false) }
                }
            }
        }
    }

    /// 다른 프로그램: 발표 모니터 맨 앞 창에 PageDown·PageUp·Home·End를 보내고, 화면 가리기는 Slick 덮개로 해요.
    private func executeOther(_ action: SlideAction) async throws -> SlideStatus {
        if action == .black {
            if !blackPanel.isVisible, monitorMissing {
                throw PresentationError(message: "발표 모니터가 연결돼 있지 않아요")
            }
            try toggleCover()
            return otherStatus(otherWindow)
        }
        if monitorMissing { throw PresentationError(message: "발표 모니터가 연결돼 있지 않아요") }
        guard let window = otherWindow else { throw PresentationError(message: "발표 모니터에 넘길 창이 없어요") }
        guard let key = OtherProgram.keyCode(for: action) else { return otherStatus(window) }
        guard OtherProgram.canPost else {
            onShowPermissions()
            throw PresentationError(message: "손쉬운 사용 권한이 있어야 다른 프로그램에 키를 보낼 수 있어요")
        }
        switch settings.otherKeyMethod {
        case .quiet: try OtherProgram.sendQuietly(key, to: window)
        case .reliable: try await OtherProgram.sendReliably(key, to: window)
        }
        return otherStatus(window)
    }

    /// 발표 모니터 전체를 Slick 검은 덮개로 가렸다 걷어요(Keynote·다른 프로그램).
    private func toggleCover() throws {
        if blackPanel.isVisible {
            blackPanel.orderOut(nil)
        } else {
            guard let screen else { throw PresentationError(message: "발표 모니터를 찾지 못했어요") }
            blackPanel.backgroundColor = .black
            blackPanel.level = NSWindow.Level(rawValue: Int(CGShieldingWindowLevel()) + 1)
            blackPanel.setFrame(screen.frame, display: true)
            blackPanel.orderFrontRegardless()
        }
    }

    private func didExecute(_ action: SlideAction, source: String) {
        let label = action == .black && !slide.black ? "화면 가리기 해제" : action.label
        if settings.target == .other, action != .black, let name = slide.name {
            log(source, label + " · " + name, true)
        } else {
            log(source, label, true)
        }
        if settings.showOSD {
            osd.show(action: action, label: action == .black ? label : action.shortLabel,
                     page: slide.page, on: workScreen)
        }
        publish()
    }

    private func log(_ source: String, _ detail: String, _ success: Bool) {
        logs.insert(.init(source: source, detail: detail, success: success), at: 0)
        if logs.count > 25 { logs.removeLast() }
    }

    private func syncLoginStatus() {
        let service = SMAppService.mainApp
        if service.status == .requiresApproval { loginNote = "시스템 설정의 로그인 항목에서 Slick을 허용해 주세요" }
        if (service.status == .enabled || service.status == .requiresApproval) != settings.startAtLogin {
            updateLogin(silently: true)
        }
    }

    private func updateLogin(silently: Bool = false) {
        let service = SMAppService.mainApp
        do {
            if settings.startAtLogin {
                try service.register()
            } else {
                try service.unregister()
            }
            loginNote = service.status == .requiresApproval ? "시스템 설정의 로그인 항목에서 Slick을 허용해 주세요" : nil
        } catch {
            guard !silently else { return }
            let status = service.status
            settings.startAtLogin = status == .enabled || status == .requiresApproval
            loginNote = "로그인 항목을 변경하지 못했어요"
            log("로그인 항목", error.localizedDescription, false)
        }
    }

    // MARK: 지우기

    /// 설정 → 일반 «Slick 지우기». 확인 창 → 멈춤 → 목록대로 지우기 → 앱을 휴지통으로 → 끝내기.
    func uninstall() {
        guard !sample, Uninstaller.confirm() else { return }
        prepareForUninstall()
        Task { @MainActor in
            let result = await Uninstaller.run()
            osd.show(action: .next, label: result.message, page: nil, on: workScreen,
                     symbol: result.complete ? "checkmark" : "exclamationmark")
            onUninstalled()
            try? await Task.sleep(for: .seconds(1.6))
            NSApp.terminate(nil)
        }
    }

    /// 메뉴 막대 아이콘을 걷어요(SlickDelegate가 채워요).
    var onUninstalled: () -> Void = {}

    /// 지우는 동안 설정·웹 데이터를 다시 쓰지 않게 모두 멈춰요.
    private func prepareForUninstall() {
        timer?.invalidate()
        timer = nil
        updater.stop()
        input.active = false
        input.stopTap()
        commandTask?.cancel()
        pendingCommands.removeAll()
        blackPanel.orderOut(nil)
        if webOpen { hideWeb() }
        var offline = settings
        offline.relayEnabled = false
        relay.configure(offline)
    }
}
