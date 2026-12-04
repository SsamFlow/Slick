import AppKit
import SwiftUI

enum SettingsTab: String, CaseIterable, Identifiable {
    case display = "발표 화면"
    case keys = "프리젠터 키"
    case remote = "휴대폰 리모컨"
    case general = "일반"

    var id: Self { self }
    var icon: String {
        switch self {
        case .display: return "display"
        case .keys: return "keyboard"
        case .remote: return "iphone"
        case .general: return "gearshape"
        }
    }
}

struct SettingsView: View {
    static let size = CGSize(width: 760, height: 574)
    @ObservedObject var model: SlickModel
    @ViewState var tab: SettingsTab = .display
    var render = false
    var renderListening = false
    @ViewState var showLogs = false
    @ViewState var advanced = false
    @ViewState var copied = false
    var palette = Palette()
    private var t: Theme { palette.theme }

    var body: some View {
        VStack(spacing: 0) {
            if render { WindowStrip(title: "Slick") } else { Color.clear.frame(height: 34) }
            HStack(spacing: 0) {
                sidebar
                Rectangle().fill(t.line).frame(width: 1)
                VStack(spacing: 0) {
                    statusCard.padding(.bottom, 16)
                    if render {
                        GeometryReader { viewport in
                            tabContent.padding(3)
                                .fixedSize(horizontal: false, vertical: true)
                                .frame(width: viewport.size.width, height: viewport.size.height, alignment: .topLeading)
                                .clipped()
                        }
                    } else {
                        ScrollView {
                            tabContent.frame(maxWidth: .infinity, alignment: .topLeading)
                                .padding(3)
                        }
                        .id(tab)
                    }
                    if let note = model.saveNote {
                        HStack {
                            Spacer()
                            Label(note, systemImage: note == "자동 저장됨" ? "checkmark" : "info.circle")
                                .font(SlickFont.size(12, weight: .medium))
                                .foregroundStyle(note == "자동 저장됨" ? t.ok : t.ink2)
                                .padding(.horizontal, 10).padding(.vertical, 5)
                                .background(note == "자동 저장됨" ? t.okSoft : t.surface2, in: Capsule())
                        }
                    }
                }
                .padding(.horizontal, 24).padding(.top, 20).padding(.bottom, 15)
            }
        }
        .frame(width: Self.size.width, height: Self.size.height)
        .font(SlickFont.size(14))
        .foregroundStyle(t.ink)
        .background(t.bg)
        .sheet(isPresented: $showLogs) { logs }
        .onChange(of: tab) { _ in model.cancelListening() }
        .onAppear { openRequestedTab() }
        .onChange(of: model.requestedTab) { _ in openRequestedTab() }
        .onDisappear { model.cancelListening() }
    }

    private var sidebar: some View {
        VStack(alignment: .leading, spacing: 2) {
            ForEach(SettingsTab.allCases) { entry in
                Button { tab = entry } label: {
                    Label {
                        Text(entry.rawValue)
                    } icon: {
                        Image(systemName: entry.icon).frame(width: 18)
                    }
                    .font(SlickFont.size(14, weight: tab == entry ? .semibold : .regular))
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.horizontal, 12).padding(.vertical, 10)
                    .foregroundStyle(tab == entry ? t.brand : t.ink2)
                    .background(tab == entry ? t.brandSoft : .clear, in: RoundedRectangle(cornerRadius: 8))
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityAddTraits(tab == entry ? .isSelected : [])
            }
            Spacer()
            Button { showLogs = true } label: {
                Label("작동 기록 보기", systemImage: "clock.arrow.circlepath")
                    .font(SlickFont.size(13))
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(10).contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .foregroundStyle(t.ink2)
            Text(versionLine)
                .font(SlickFont.size(11))
                .foregroundStyle(model.updater.hasUpdate ? t.brand : t.ink3)
                .lineLimit(1).padding(.horizontal, 12)
        }
        .frame(width: 167)
        .padding(.horizontal, 10).padding(.vertical, 14)
        .frame(maxHeight: .infinity)
        .background(t.surface)
    }

    private var versionLine: String {
        let base = "v" + model.updater.current
        return model.updater.shortStatus.map { base + " · " + $0 } ?? base
    }

    private var statusCard: some View {
        HStack(spacing: 14) {
            StatusDot(active: model.settings.active, error: model.hasError)
            VStack(alignment: .leading, spacing: 4) {
                Text(model.statusTitle).font(SlickFont.size(17, weight: .bold))
                Text(statusSummary).font(SlickFont.size(12.5)).foregroundStyle(t.ink2)
                    .lineLimit(2)
            }
            Spacer(minLength: 4)
            Text("⌃⌥P").font(.system(size: 12, design: .monospaced))
                .padding(.horizontal, 6).padding(.vertical, 3)
                .foregroundStyle(t.ink3).background(t.surface2, in: RoundedRectangle(cornerRadius: 5))
                .overlay(RoundedRectangle(cornerRadius: 5).strokeBorder(t.strongLine))
                .help("전역 단축키")
            SlickSwitch(value: model.binding(\.active), label: "Slick 켜기", large: true)
        }
        .padding(.horizontal, 18).padding(.vertical, 16)
        .modifier(Card(theme: t, radius: 14))
    }

    private var statusSummary: String {
        if model.hasError {
            return model.inputReady ? model.slide.detail : "일반에서 손쉬운 사용 권한을 확인해 주세요"
        }
        var parts = [model.targetSummary, model.monitorLabel]
        if model.remoteCount > 0 { parts.append("휴대폰 \(model.remoteCount)대 연결") }
        return parts.joined(separator: " · ")
    }

    @ViewBuilder
    private var tabContent: some View {
        switch tab {
        case .display: display
        case .keys: keys
        case .remote: remote
        case .general: general
        }
    }

    private var display: some View {
        VStack(alignment: .leading, spacing: 16) {
            VStack(alignment: .leading, spacing: 8) {
                heading("무엇을 넘길까요?")
                HStack(spacing: 8) {
                    targetCard(.powerpoint)
                    targetCard(.keynote)
                }
                targetCard(.other)
            }
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    heading("발표 모니터")
                    Spacer()
                    Button("화면 번호 보기") { model.identifyMonitors() }
                        .buttonStyle(.plain).font(SlickFont.size(12, weight: .medium)).foregroundStyle(t.brand)
                        .disabled(model.monitors.isEmpty)
                }
                if model.monitors.isEmpty {
                    Text("연결된 모니터가 없어요").foregroundStyle(t.ink3)
                } else {
                    let missing = model.monitorMissing
                    MonitorMap(monitors: model.monitors,
                               selected: missing ? nil : model.monitor?.id,
                               substitute: missing ? model.monitor?.id : nil,
                               maxHeight: render ? 84 : 140) { model.selectMonitor($0) }
                }
                if model.monitorMissing { missingMonitor }
                if model.settings.target.usesAutomation {
                    Text("Keynote·PowerPoint의 발표 모니터 설정을 따라요")
                        .font(SlickFont.size(12)).foregroundStyle(t.ink3)
                }
            }
            if model.settings.target == .other { otherOptions }
            VStack(spacing: 0) {
                row("포커스 지키기", "발표 화면과 넘김 알림이 작업 창의 포커스를 유지해요") {
                    Image(systemName: "checkmark.shield").foregroundStyle(t.ok)
                }
                rule
                row("넘길 때 작은 알림", "작업 모니터 구석에 잠깐 보여요") {
                    SlickSwitch(value: model.binding(\.showOSD), label: "넘길 때 작은 알림")
                }
            }.modifier(Card(theme: t))
        }
    }

    private func targetCard(_ target: Target) -> some View {
        let chosen = target == model.settings.target
        return Button { model.select(target) } label: {
            HStack(spacing: 8) {
                Image(systemName: target.icon)
                    .font(.system(size: 17, weight: .medium))
                    .frame(width: 32, height: 34)
                    .foregroundStyle(chosen ? t.brand : t.ink2)
                    .background(chosen ? t.brandSoft : t.surface2, in: RoundedRectangle(cornerRadius: 8))
                VStack(alignment: .leading, spacing: 2) {
                    Text(target.title).font(SlickFont.size(14, weight: .semibold)).lineLimit(1)
                    Text(target.subtitle).font(SlickFont.size(10.5)).foregroundStyle(t.ink3)
                        .lineLimit(2).minimumScaleFactor(0.85)
                        .fixedSize(horizontal: false, vertical: true)
                }
                Spacer(minLength: 0)
            }
            .padding(.horizontal, 9).frame(maxWidth: .infinity).frame(height: 54)
            .background(t.surface, in: RoundedRectangle(cornerRadius: 12))
            .overlay(RoundedRectangle(cornerRadius: 12).strokeBorder(chosen ? t.brand : t.line, lineWidth: 1.5))
            .overlay(RoundedRectangle(cornerRadius: 14).stroke(t.brand.opacity(chosen ? 0.13 : 0), lineWidth: 3))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(chosen ? .isSelected : [])
    }

    private var otherOptions: some View {
        VStack(alignment: .leading, spacing: 6) {
            VStack(spacing: 0) {
                row("주소로 직접 띄우기", nil) {
                    SlickSwitch(value: model.binding(\.openOtherByAddress), label: "주소로 직접 띄우기")
                }
                rule
                if model.settings.usesWebViewer {
                    webOptions
                } else {
                    row("넘길 창", model.slide.name == nil ? model.slide.detail : nil) {
                        if let name = model.slide.name {
                            Text(name).font(SlickFont.size(13, weight: .semibold)).foregroundStyle(t.brand)
                                .lineLimit(1).truncationMode(.middle).frame(maxWidth: 250, alignment: .trailing)
                        }
                        Button("다시 찾기") { model.refresh() }
                            .buttonStyle(SettingsButtonStyle(theme: t))
                    }
                    rule
                    row("넘기는 방식", model.settings.otherKeyMethod == .quiet
                        ? "앞으로 가져오지 않아요 · 브라우저는 안 될 수 있어요"
                        : "잠깐 앞으로 가져왔다 돌아와요 · 대부분 앱에서 돼요") {
                        SegmentPicker(options: OtherSendMode.allCases, selection: model.binding(\.otherKeyMethod),
                                      title: \.title, theme: t)
                    }
                }
            }.modifier(Card(theme: t))
            if !model.settings.usesWebViewer {
                Text("같은 앱 창이 작업 모니터에도 있거나 조용히로 안 넘어가면 «확실하게»를 골라 주세요")
                    .font(SlickFont.size(12)).foregroundStyle(t.ink3)
            }
        }
    }

    /// 저장한 모니터가 연결돼 있지 않을 때 지도 밖에 따로 보여 주는 회색 카드.
    private var missingMonitor: some View {
        HStack(spacing: 10) {
            Image(systemName: "exclamationmark.triangle").foregroundStyle(t.ink3)
            VStack(alignment: .leading, spacing: 3) {
                Text(model.savedMonitorName + " · 연결 안 됨").font(SlickFont.size(13, weight: .semibold))
                Text(model.monitor.map { "다시 연결하면 이 모니터로 돌아가요. 그동안은 모니터 \($0.index)에 띄워요" }
                     ?? "다시 연결하면 이 모니터로 돌아가요")
                    .font(SlickFont.size(12)).lineLimit(2)
            }
            Spacer(minLength: 0)
        }
        .foregroundStyle(t.ink3)
        .padding(.horizontal, 12).padding(.vertical, 9)
        .background(t.surface2, in: RoundedRectangle(cornerRadius: 10))
        .overlay(RoundedRectangle(cornerRadius: 10).strokeBorder(t.strongLine, style: StrokeStyle(lineWidth: 1, dash: [4, 3])))
        .accessibilityElement(children: .combine)
    }

    private var webOptions: some View {
        VStack(alignment: .leading, spacing: 0) {
            row("발표 주소", nil) {
                AddressField(value: model.binding(\.webURL), placeholder: "https://", width: 265, emptyValue: "")
            }
            rule
            row("웹 발표 창", model.slide.detail) {
                Button(model.webOpen ? "창 닫기" : "창 열기") {
                    if model.webOpen { model.hideWeb() } else { model.showWeb() }
                }.buttonStyle(SettingsButtonStyle(theme: t))
            }
            rule
            row("직접 클릭 허용", "웹페이지에 로그인하거나 발표를 시작할 때 켜 주세요") {
                SlickSwitch(value: model.binding(\.webInteraction), label: "직접 클릭 허용")
            }
        }
    }

    private var keys: some View {
        VStack(alignment: .leading, spacing: 8) {
            heading("프리젠터 키")
            ForEach(model.settings.keys) { key in
                HStack(spacing: 10) {
                    Text(PresenterInput.label(key.code))
                        .font(SlickFont.size(12.5, weight: .medium))
                        .padding(.vertical, 4).frame(minWidth: 86)
                        .background(t.surface2, in: RoundedRectangle(cornerRadius: 6))
                        .overlay(RoundedRectangle(cornerRadius: 6).strokeBorder(t.strongLine))
                        .background(alignment: .bottom) {
                            RoundedRectangle(cornerRadius: 6).fill(t.strongLine).offset(y: 2)
                        }
                    Image(systemName: "arrow.right").font(.system(size: 11)).foregroundStyle(t.ink3)
                    if render {
                        keyActionLabel(key.action)
                    } else {
                        Menu {
                            ForEach(SlideAction.allCases) { action in
                                Button {
                                    model.assign(key.code, action: action)
                                } label: {
                                    if action == key.action { Label(action.label, systemImage: "checkmark") } else { Text(action.label) }
                                }
                            }
                        } label: {
                            keyActionLabel(key.action)
                        }
                        .menuStyle(.borderlessButton).menuIndicator(.hidden).fixedSize()
                    }
                    Spacer()
                    Button { model.remove(key.code) } label: {
                        Image(systemName: "xmark").font(.system(size: 11)).padding(4)
                    }
                    .buttonStyle(.plain).foregroundStyle(t.ink3)
                    .accessibilityLabel("\(PresenterInput.label(key.code)) 삭제")
                }
                .padding(.horizontal, 12).frame(height: 43)
                .modifier(Card(theme: t, radius: 10))
            }
            if model.listening || renderListening {
                VStack(spacing: 5) {
                    Text("프리젠터 버튼을 눌러 주세요…")
                    Button("Esc로 취소") { model.cancelListening() }
                        .buttonStyle(.plain).font(SlickFont.size(12)).foregroundStyle(t.ink2)
                }
                .frame(maxWidth: .infinity).padding(12)
                .foregroundStyle(t.brand).background(t.brandSoft, in: RoundedRectangle(cornerRadius: 10))
                .overlay(RoundedRectangle(cornerRadius: 10).strokeBorder(t.brand, lineWidth: 1.5))
            }
            Button { model.startListening() } label: {
                Label("키 추가", systemImage: "plus")
                    .font(SlickFont.size(14, weight: .semibold))
                    .frame(maxWidth: .infinity).padding(12)
                    .foregroundStyle(t.brand)
                    .background(t.surface, in: RoundedRectangle(cornerRadius: 10))
                    .overlay(RoundedRectangle(cornerRadius: 10).strokeBorder(t.strongLine, style: StrokeStyle(lineWidth: 1.5, dash: [5, 4])))
            }
            .buttonStyle(.plain)
            Text("⌘, ⌃, ⌥ 조합은 사용 중인 앱으로 전달해요")
                .font(SlickFont.size(12)).foregroundStyle(t.ink3).padding(.top, 4)
        }
    }

    private func keyActionLabel(_ action: SlideAction) -> some View {
        HStack(spacing: 6) {
            Text(action.label).font(SlickFont.size(14))
            Image(systemName: "chevron.down").font(.system(size: 8)).foregroundStyle(t.ink3)
        }
    }

    private var remote: some View {
        VStack(alignment: .leading, spacing: 12) {
            heading("휴대폰 리모컨")
            VStack(spacing: 0) {
                row("휴대폰으로 제어하기", model.relayState.label) {
                    SlickSwitch(value: model.binding(\.relayEnabled), label: "휴대폰으로 제어하기")
                }
                rule
                row("연결된 휴대폰", nil) {
                    ConnectionPill(model: model)
                }
            }.modifier(Card(theme: t))
            HStack(spacing: 8) {
                Button {
                    model.onShowQR()
                } label: { Label("QR 열기", systemImage: "qrcode") }
                    .buttonStyle(SlickButtonStyle(prominent: true, theme: t))
                    .disabled(!model.settings.relayEnabled || model.settings.mobileURL == nil)
                Button(copied ? "복사했어요" : "링크 복사") {
                    model.copyLink()
                    copied = true
                }
                .buttonStyle(SlickButtonStyle(theme: t))
                .disabled(!model.settings.relayEnabled || model.settings.mobileURL == nil)
            }
            if case .failed = model.relayState {
                Button("다시 연결") { model.reconnectRelay() }
            }
        }
        .onChange(of: model.settings.mobileURL) { _ in copied = false }
    }

    private var general: some View {
        VStack(alignment: .leading, spacing: 12) {
            heading("실행 및 권한")
            VStack(spacing: 0) {
                row("로그인 시 실행", model.loginNote) {
                    SlickSwitch(value: model.binding(\.startAtLogin), label: "로그인 시 실행")
                }
                rule
                row("손쉬운 사용", model.inputReady ? "프리젠터 키를 사용할 수 있어요" : "프리젠터 키를 받으려면 권한이 필요해요") {
                    Button("권한 확인") { model.onShowPermissions() }
                        .buttonStyle(SettingsButtonStyle(theme: t))
                }
                rule
                row("자동화", "PowerPoint와 Keynote의 발표를 제어해요") {
                    if model.settings.target.usesAutomation {
                        Button("권한 요청") { model.requestAutomation() }
                            .buttonStyle(SettingsButtonStyle(theme: t))
                    }
                    Button("시스템 설정") { SystemPane.automation.open() }
                        .buttonStyle(SettingsButtonStyle(theme: t))
                }
            }.modifier(Card(theme: t))
            if !model.hotKeyReady {
                Text("⌃⌥P를 등록하지 못했어요").foregroundStyle(t.danger)
            }
            updates
            DisclosureGroup(isExpanded: $advanced) {
                VStack(spacing: 0) {
                    row("연타 방지", "0~2,000ms 사이에서 조절해요") {
                        TextField("250", value: model.binding(\.debounceMS), format: .number)
                            .multilineTextAlignment(.trailing).frame(width: 64)
                        Text("ms").foregroundStyle(t.ink3)
                    }
                    rule
                    row("중계 서버 주소", nil) {
                        AddressField(value: model.binding(\.relayURL), placeholder: Settings.relayURL, width: 258)
                    }
                    rule
                    row("리모컨 웹 주소", nil) {
                        AddressField(value: model.binding(\.remoteBaseURL), placeholder: Settings.remoteBaseURL, width: 258)
                    }
                }.modifier(Card(theme: t)).padding(.top, 8)
            } label: {
                Text("고급").font(SlickFont.size(13, weight: .semibold))
            }
            .tint(t.brand)
            VStack(spacing: 0) {
                row("Slick 지우기", "설정까지 모두 지워요") {
                    Button("지우기") { model.uninstall() }
                        .buttonStyle(SettingsButtonStyle(theme: t, danger: true))
                        .accessibilityLabel("Slick 지우기")
                }
            }.modifier(Card(theme: t)).padding(.top, 8)
        }
    }

    private func openRequestedTab() {
        guard let requested = model.requestedTab else { return }
        tab = requested
        model.requestedTab = nil
    }

    private var updates: some View {
        let updater = model.updater
        let failed: Bool = { if case .failed = updater.phase { return true } else { return false } }()
        return VStack(alignment: .leading, spacing: 8) {
            HStack {
                heading("업데이트")
                Spacer()
                Button("바뀐 점 보기") { NSWorkspace.shared.open(updater.latest?.page ?? Updater.releasesURL) }
                    .buttonStyle(.plain).font(SlickFont.size(12, weight: .medium)).foregroundStyle(t.brand)
            }
            VStack(spacing: 0) {
                HStack(spacing: 8) {
                    VStack(alignment: .leading, spacing: 4) {
                        Text("현재 버전 " + updater.current).font(SlickFont.size(14))
                        HStack(spacing: 0) {
                            Text(updater.statusLine)
                                .foregroundStyle(failed ? t.danger : updater.hasUpdate ? t.brand : t.ink3)
                            if let checked = updater.lastChecked {
                                Text(" · 마지막 확인 " + checked.formatted(date: .omitted, time: .shortened))
                                    .foregroundStyle(t.ink3)
                            }
                        }
                        .font(SlickFont.size(12)).lineLimit(1)
                    }
                    Spacer(minLength: 4)
                    if case .manual = updater.phase {
                        Button("내려받은 파일 보기") { updater.revealDownload() }
                            .buttonStyle(SettingsButtonStyle(theme: t))
                    } else {
                        Button("업데이트 확인") { updater.check(manual: true) }
                            .buttonStyle(SettingsButtonStyle(theme: t))
                            .disabled(updater.busy)
                        if updater.canInstall {
                            Button("지금 업데이트") { updater.installNow() }
                                .buttonStyle(SettingsButtonStyle(theme: t, prominent: true))
                        }
                    }
                }
                .padding(.horizontal, 14).padding(.vertical, 11).frame(minHeight: 47)
                rule
                row("자동으로 업데이트", "발표 중이면 끝난 뒤에 바꿔요") {
                    SlickSwitch(value: model.binding(\.autoUpdate), label: "자동으로 업데이트")
                }
            }.modifier(Card(theme: t))
        }
    }

    private var logs: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack {
                Text("작동 기록").font(SlickFont.size(17, weight: .bold))
                Spacer()
                Button("닫기") { showLogs = false }.keyboardShortcut(.cancelAction)
            }
            if model.logs.isEmpty {
                Text("아직 기록이 없어요").foregroundStyle(t.ink3).padding(.vertical, 16)
            } else {
                ScrollView {
                    VStack(alignment: .leading, spacing: 12) {
                        ForEach(model.logs) { entry in
                            HStack(alignment: .top, spacing: 10) {
                                Image(systemName: entry.success ? "checkmark.circle" : "exclamationmark.circle")
                                    .foregroundStyle(entry.success ? t.ok : t.danger)
                                VStack(alignment: .leading, spacing: 4) {
                                    Text(entry.detail)
                                    Text(entry.source + " · " + entry.date.formatted(date: .omitted, time: .standard))
                                        .font(SlickFont.size(12)).foregroundStyle(t.ink3)
                                }
                            }
                        }
                    }.frame(maxWidth: .infinity, alignment: .leading)
                }.frame(maxHeight: 300)
            }
        }.padding(22).frame(width: 456).background(t.bg)
    }

    private var rule: some View { Rectangle().fill(t.line).frame(height: 1) }

    private func heading(_ title: String) -> some View {
        Text(title).font(SlickFont.size(12.5, weight: .semibold)).foregroundStyle(t.ink2)
    }

    private func row<Content: View>(_ title: String, _ subtitle: String?, @ViewBuilder trailing: () -> Content) -> some View {
        HStack(spacing: 8) {
            VStack(alignment: .leading, spacing: 4) {
                Text(title).font(SlickFont.size(14))
                if let subtitle {
                    Text(subtitle).font(SlickFont.size(12)).foregroundStyle(t.ink3)
                }
            }
            Spacer(minLength: 4)
            trailing()
        }
        .padding(.horizontal, 14).padding(.vertical, 11).frame(minHeight: 47)
    }
}

private struct SettingsButtonStyle: ButtonStyle {
    @Environment(\.isEnabled) private var enabled
    let theme: Theme
    var prominent = false
    var danger = false

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(SlickFont.size(12, weight: .medium))
            .foregroundStyle(prominent ? .white : danger ? theme.danger : theme.brand)
            .padding(.horizontal, 10).padding(.vertical, 6)
            .background(prominent ? theme.brandFill : configuration.isPressed ? theme.brandSoft : theme.surface,
                        in: RoundedRectangle(cornerRadius: 6))
            .overlay(RoundedRectangle(cornerRadius: 6).strokeBorder(prominent ? theme.brandFill : theme.strongLine))
            .opacity(!enabled ? 0.45 : configuration.isPressed && prominent ? 0.72 : 1)
    }
}

/// 두세 가지 중 하나를 고르는 작은 단추 묶음(화면 저장에서도 그대로 그려져요).
private struct SegmentPicker<Option: Hashable & Identifiable>: View {
    let options: [Option]
    @Binding var selection: Option
    let title: KeyPath<Option, String>
    let theme: Theme

    var body: some View {
        HStack(spacing: 2) {
            ForEach(options) { option in
                let chosen = option == selection
                Button { selection = option } label: {
                    Text(option[keyPath: title])
                        .font(SlickFont.size(12, weight: chosen ? .semibold : .medium))
                        .foregroundStyle(chosen ? .white : theme.ink2)
                        .padding(.horizontal, 10).frame(height: 26)
                        .background(chosen ? theme.brandFill : .clear, in: RoundedRectangle(cornerRadius: 5))
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityAddTraits(chosen ? .isSelected : [])
            }
        }
        .padding(2)
        .background(theme.surface2, in: RoundedRectangle(cornerRadius: 7))
        .overlay(RoundedRectangle(cornerRadius: 7).strokeBorder(theme.line))
    }
}

private struct AddressField: View {
    @Binding var value: String
    let placeholder: String
    let width: CGFloat
    var emptyValue: String? = nil
    @ViewState var draft = ""
    @FocusState private var focused: Bool

    var body: some View {
        TextField(placeholder, text: $draft)
            .textFieldStyle(.roundedBorder).frame(width: width)
            .focused($focused)
            .onAppear { draft = value }
            .onChange(of: value) { if !focused { draft = $0 } }
            .onChange(of: focused) { if !$0 { commit() } }
            .onSubmit { commit() }
            .onDisappear { commit() }
    }

    private func commit() {
        let text = draft.trimmingCharacters(in: .whitespacesAndNewlines)
        let next = text.isEmpty ? (emptyValue ?? placeholder) : text
        if next != value { value = next }
        draft = next
    }
}
