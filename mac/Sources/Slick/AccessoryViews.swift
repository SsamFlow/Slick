import AppKit
import CoreImage.CIFilterBuiltins
import ImageIO
import SwiftUI

struct StatusDot: View {
    let active: Bool
    let error: Bool
    var ring = true
    var palette = Palette()

    var body: some View {
        let theme = palette.theme
        let color = error ? theme.danger : active ? theme.live : theme.paused
        Circle().fill(color).frame(width: 11, height: 11)
            .background {
                if ring { Circle().fill(color.opacity(0.17)).frame(width: 21, height: 21) }
            }
            .frame(width: ring ? 22 : 12, height: ring ? 22 : 12)
            .accessibilityHidden(true)
    }
}

struct WindowStrip: View {
    let title: String
    var palette = Palette()

    var body: some View {
        let t = palette.theme
        ZStack {
            HStack(spacing: 8) {
                ForEach([Color(red: 1, green: 0.37, blue: 0.34),
                         Color(red: 1, green: 0.74, blue: 0.18),
                         Color(red: 0.16, green: 0.8, blue: 0.26)], id: \.self) { color in
                    Circle().fill(color).frame(width: 12, height: 12)
                }
                Spacer()
            }.padding(.leading, 14).accessibilityHidden(true)
            Text(title).font(SlickFont.size(12, weight: .semibold)).foregroundStyle(t.ink2)
        }
        .frame(height: 34).background(t.surface)
        .overlay(alignment: .bottom) { Rectangle().fill(t.line).frame(height: 1) }
    }
}

struct ConnectionPill: View {
    @ObservedObject var model: SlickModel
    var palette = Palette()

    var body: some View {
        let t = palette.theme
        let connected = model.relayState == .connected
        return HStack(spacing: 6) {
            Circle().fill(connected ? t.ok : t.paused).frame(width: 7, height: 7)
            Text(model.connectionLabel).lineLimit(2)
        }
        .font(SlickFont.size(12.5, weight: .semibold))
        .padding(.horizontal, 10).padding(.vertical, 5)
        .foregroundStyle(connected ? t.ok : t.ink2)
        .background(connected ? t.okSoft : t.surface2, in: Capsule())
    }
}

struct QRView: View {
    static let size = CGSize(width: 340, height: 402)
    @ObservedObject var model: SlickModel
    var render = false
    @ViewState var copied = false
    @ViewState var confirm = false
    var palette = Palette()

    var body: some View {
        let t = palette.theme
        VStack(spacing: 0) {
            if render { WindowStrip(title: "휴대폰 리모컨") } else { Color.clear.frame(height: 34) }
            VStack(spacing: 12) {
                ZStack {
                    RoundedRectangle(cornerRadius: 14).fill(.white)
                    RoundedRectangle(cornerRadius: 14).strokeBorder(t.line)
                    if let qr = qrImage {
                        Image(decorative: qr, scale: 1).resizable().interpolation(.none)
                            .scaledToFit().frame(width: 180, height: 180)
                            .accessibilityLabel("휴대폰 리모컨 QR 코드")
                    } else {
                        Text(qrUnavailable)
                            .font(SlickFont.size(12.5)).foregroundStyle(Theme(dark: false).ink2)
                    }
                }.frame(width: 220, height: 220)
                ConnectionPill(model: model)
                Text("카메라로 찍으면 바로 열려요")
                    .font(SlickFont.size(12)).foregroundStyle(t.ink3)
                HStack(spacing: 8) {
                    Button(copied ? "복사했어요" : "링크 복사") { copied = model.copyLink() }
                    Button("새 QR 만들기") {
                        if model.remoteCount > 0 { confirm = true } else { model.renewQR() }
                    }
                }
                .buttonStyle(SlickButtonStyle(theme: t))
                .disabled(!model.settings.relayEnabled || model.settings.mobileURL == nil)
            }
            .padding(.horizontal, 22).padding(.vertical, 16)
            .frame(maxHeight: .infinity)
        }
        .frame(width: Self.size.width, height: Self.size.height)
        .background(t.bg).foregroundStyle(t.ink)
        .onChange(of: model.settings.mobileURL) { _ in copied = false }
        .confirmationDialog("새 QR을 만들까요?", isPresented: $confirm) {
            Button("새 QR 만들기") { model.renewQR() }
            Button("취소", role: .cancel) {}
        } message: {
            Text("연결된 휴대폰에서 새 QR을 찍어 주세요")
        }
    }

    private var qrImage: CGImage? {
        guard model.settings.relayEnabled, let url = model.settings.mobileURL else { return nil }
        return render ? QRImage.example : QRImage.make(url.absoluteString)
    }

    private var qrUnavailable: String {
        if !model.settings.relayEnabled { return "설정에서 리모컨을 켜 주세요" }
        return model.settings.mobileURL == nil ? "리모컨 주소를 확인해 주세요" : "QR을 만들지 못했어요"
    }
}

enum QRImage {
    // 화면 예시는 그래픽 세션 없이도 같은 QR을 그려요.
    static let example: CGImage? = {
        guard let url = SlickResources.bundle.url(forResource: "QRExample", withExtension: "png"),
              let source = CGImageSourceCreateWithURL(url as CFURL, nil) else { return nil }
        return CGImageSourceCreateImageAtIndex(source, 0, nil)
    }()

    private static let context = CIContext()
    private static var cached: (String, CGImage)?

    static func make(_ link: String) -> CGImage? {
        if let cached, cached.0 == link { return cached.1 }
        let filter = CIFilter.qrCodeGenerator()
        filter.message = Data(link.utf8)
        filter.correctionLevel = "M"
        guard let output = filter.outputImage else { return nil }
        let enlarged = output.transformed(by: CGAffineTransform(scaleX: 8, y: 8))
        guard let image = context.createCGImage(enlarged, from: enlarged.extent) else { return nil }
        cached = (link, image)
        return image
    }
}

struct TrayView: View {
    @ObservedObject var model: SlickModel
    var render = false
    var dismiss: () -> Void = {}
    var quit: () -> Void = {}
    @ViewState var hover: String?
    var palette = Palette()
    private var t: Theme { palette.theme }

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 9) {
                StatusDot(active: model.settings.active, error: model.hasError)
                VStack(alignment: .leading, spacing: 3) {
                    Text(model.trayTitle).font(SlickFont.size(14, weight: .bold))
                    Text(model.targetSummary + " · " + model.monitorLabel)
                        .font(SlickFont.size(12)).foregroundStyle(t.ink3)
                        .lineLimit(1).truncationMode(.middle)
                }
                Spacer()
            }.padding(10)
            separator
            item(model.settings.active ? "일시정지" : "다시 켜기", shortcut: "⌃⌥P", highlight: render) {
                model.toggle()
            }
            separator
            ForEach(Target.allCases) { target in
                item(target.title, mode: true, checked: model.settings.target == target) { model.select(target) }
            }
            if model.settings.usesWebViewer {
                item(model.webOpen ? "웹 발표 창 닫기" : "웹 발표 창 열기") {
                    if model.webOpen { model.hideWeb() } else { model.showWeb() }
                }
            }
            separator
            monitorSection
            separator
            item("휴대폰 리모컨…", hint: model.connectionLabel) { model.onShowQR() }
            item("설정…") { model.onShowSettings() }
            item("업데이트 확인…") { model.showUpdates() }
            if model.updater.canInstall, let version = model.updater.latest?.version {
                item("새 버전 \(version)으로 업데이트", accent: true) { model.updater.installNow() }
            }
            separator
            item("종료", action: quit)
        }
        .padding(6).frame(width: 270)
        .font(SlickFont.size(13.5)).foregroundStyle(t.ink)
        .modifier(Card(theme: t, radius: 10))
    }

    /// 메뉴 막대 창은 SwiftUI 팝오버라 하위 메뉴 대신 «발표 모니터» 목록을 바로 보여 줘요.
    private var monitorSection: some View {
        VStack(spacing: 0) {
            HStack {
                Text("발표 모니터").font(SlickFont.size(12, weight: .semibold)).foregroundStyle(t.ink3)
                Spacer()
            }
            .padding(.horizontal, 10).padding(.top, 2).padding(.bottom, 1)
            ForEach(model.monitors) { monitor in
                item("\(monitor.index) · \(monitor.name)", hint: monitor.primary ? "주 모니터" : monitor.resolution,
                     mode: true, checked: !model.monitorMissing && monitor.id == model.monitor?.id) {
                    model.selectMonitor(monitor)
                }
            }
            if model.monitorMissing {
                HStack(spacing: 4) {
                    Image(systemName: "checkmark").font(.system(size: 11, weight: .semibold))
                        .foregroundStyle(t.ink3).frame(width: 16)
                    Text(model.savedMonitorName).lineLimit(1)
                    Spacer()
                    Text("연결 안 됨").font(SlickFont.size(12))
                }
                .foregroundStyle(t.ink3)
                .padding(.horizontal, 10).frame(height: 29)
                .accessibilityElement(children: .combine)
            }
            item("화면 번호 보기", mode: true) { model.identifyMonitors() }
        }
    }

    private var separator: some View {
        Rectangle().fill(t.line).frame(height: 1).padding(.vertical, 4).padding(.horizontal, 4)
    }

    private func item(_ label: String, shortcut: String? = nil, hint: String? = nil, mode: Bool = false,
                      checked: Bool = false, highlight: Bool = false, accent: Bool = false,
                      action: @escaping () -> Void) -> some View {
        Button {
            dismiss()
            action()
        } label: {
            HStack(spacing: 4) {
                if mode {
                    Image(systemName: "checkmark").font(.system(size: 11, weight: .semibold))
                        .foregroundStyle(t.brand).opacity(checked ? 1 : 0).frame(width: 16)
                }
                Text(label)
                    .foregroundStyle(accent ? t.brand : t.ink)
                    .font(SlickFont.size(13.5, weight: accent ? .semibold : .regular))
                    .lineLimit(1)
                Spacer()
                if let hint {
                    Text(hint).font(SlickFont.size(12)).foregroundStyle(t.ink3).lineLimit(1)
                }
                if let shortcut {
                    Text(shortcut).font(.system(size: 12, design: .monospaced)).foregroundStyle(t.ink3)
                }
            }
            .padding(.horizontal, 10).frame(height: 29)
            .background(highlight || hover == label ? t.brandSoft : .clear, in: RoundedRectangle(cornerRadius: 6))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(checked ? .isSelected : [])
        .onHover { inside in
            if inside { hover = label } else if hover == label { hover = nil }
        }
    }
}

struct OSDView: View {
    let action: SlideAction
    let label: String
    let page: String?
    /// 넘김이 아닌 알림(예: «Slick을 지웠어요»)에 쓰는 아이콘. 없으면 동작 아이콘을 써요.
    var symbol: String? = nil

    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: symbol ?? action.icon).font(.system(size: 12, weight: .semibold))
            Text(label).font(SlickFont.size(14, weight: .semibold))
            if let page {
                Text(page).font(SlickFont.size(13, weight: .medium)).foregroundStyle(Theme.osdPage)
            }
        }
        .foregroundStyle(.white).padding(.vertical, 10).padding(.horizontal, 14)
        .background(Theme.osd, in: RoundedRectangle(cornerRadius: 14))
        .fixedSize()
    }
}

struct OSDStage: View {
    var body: some View {
        RoundedRectangle(cornerRadius: 12).fill(
            LinearGradient(colors: [Theme.stageStart, Theme.stageEnd], startPoint: .topLeading, endPoint: .bottomTrailing)
        )
        .overlay {
            RoundedRectangle(cornerRadius: 6).fill(Theme.stageSlide.opacity(0.9))
                .padding(.horizontal, 60).padding(.vertical, 26)
        }
        .overlay(alignment: .bottomTrailing) {
            OSDView(action: .next, label: "다음", page: "12 / 30").padding(16)
        }
        .frame(width: 520, height: 200)
    }
}

@MainActor
final class OSDWindow {
    private let panel = ClickThroughPanel()
    private var dismissal: Task<Void, Never>?

    init() {
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.level = NSWindow.Level(rawValue: Int(CGShieldingWindowLevel()) + 2)
        panel.hasShadow = false
    }

    func show(action: SlideAction, label: String, page: String?, on screen: NSScreen?, symbol: String? = nil) {
        guard let screen else { return }
        dismissal?.cancel()
        let host = NSHostingView(rootView: OSDView(action: action, label: label, page: page, symbol: symbol))
        let size = host.fittingSize
        panel.contentView = host
        panel.setFrame(NSRect(x: screen.visibleFrame.maxX - size.width - 16,
                              y: screen.visibleFrame.minY + 16, width: size.width, height: size.height), display: true)
        let reduceMotion = NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
        panel.alphaValue = reduceMotion ? 1 : 0
        panel.orderFrontRegardless()
        if !reduceMotion { fade(to: 1) }
        dismissal = Task { [weak self] in
            try? await Task.sleep(for: .seconds(reduceMotion ? 1 : 1.2))
            guard !Task.isCancelled, let self else { return }
            if !reduceMotion {
                self.fade(to: 0)
                try? await Task.sleep(for: .seconds(0.2))
            }
            if !Task.isCancelled { self.panel.orderOut(nil) }
        }
    }

    private func fade(to opacity: CGFloat) {
        NSAnimationContext.runAnimationGroup { context in
            context.duration = 0.2
            panel.animator().alphaValue = opacity
        }
    }
}

enum SystemPane: String {
    case accessibility = "Privacy_Accessibility"
    case automation = "Privacy_Automation"

    func open() {
        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?" + rawValue) {
            NSWorkspace.shared.open(url)
        }
    }
}

struct PermissionView: View {
    @ObservedObject var model: SlickModel
    var close: () -> Void
    var palette = Palette()

    var body: some View {
        let t = palette.theme
        VStack(alignment: .leading, spacing: 14) {
            Label("프리젠터 키 권한", systemImage: "keyboard")
                .font(SlickFont.size(18, weight: .bold))
            Text(model.inputReady
                 ? "손쉬운 사용에서 Slick을 허용했어요."
                 : "시스템 설정 → 개인정보 보호 및 보안 → 손쉬운 사용에서 Slick을 추가하고 켜 주세요.")
                .foregroundStyle(t.ink2)
            Text("PowerPoint와 Keynote를 처음 제어할 때는 자동화 권한을 허용해 주세요.")
                .foregroundStyle(t.ink3)
            HStack(spacing: 8) {
                Button("닫기", action: close).buttonStyle(SlickButtonStyle(theme: t))
                Button("시스템 설정 열기") { SystemPane.accessibility.open() }
                    .buttonStyle(SlickButtonStyle(prominent: true, theme: t))
            }.padding(.top, 4)
        }
        .font(SlickFont.size(14)).foregroundStyle(t.ink)
        .padding(24).frame(width: 392)
        .background(t.bg)
    }
}
