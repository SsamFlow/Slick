import AppKit
import SwiftUI

/// 모니터 실제 배치(NSScreen.frame)를 줄여 그린 지도. 모니터끼리는 겹치지 않으니 같은 비율로 줄이고
/// 사이를 조금 띄우면 3·4대, 위아래 배치도 겹치지 않아요.
struct MonitorMap: View {
    let monitors: [Monitor]
    /// 발표 화면으로 고른 모니터(저장한 모니터가 연결돼 있을 때만).
    let selected: UInt32?
    /// 저장한 모니터가 없어 대신 쓰는 모니터.
    let substitute: UInt32?
    var width: CGFloat = 512
    var maxHeight: CGFloat = 140
    let choose: (Monitor) -> Void
    private var palette = Palette()

    init(monitors: [Monitor], selected: UInt32?, substitute: UInt32?, width: CGFloat = 512, maxHeight: CGFloat = 140,
         choose: @escaping (Monitor) -> Void) {
        self.monitors = monitors
        self.selected = selected
        self.substitute = substitute
        self.width = width
        self.maxHeight = maxHeight
        self.choose = choose
    }

    private static let gap: CGFloat = 6
    private static let minCardHeight: CGFloat = 44

    /// y가 위로 커지는 NSScreen 좌표를 위에서 아래로 그리는 좌표로 뒤집어 줄여요.
    static func layout(_ monitors: [Monitor], width: CGFloat, maxHeight: CGFloat) -> (rects: [UInt32: CGRect], size: CGSize) {
        guard let first = monitors.first else { return ([:], .zero) }
        let union = monitors.dropFirst().reduce(first.frame) { $0.union($1.frame) }
        guard union.width > 0, union.height > 0 else { return ([:], .zero) }
        let fit = width / union.width
        var scale = min(fit, maxHeight / union.height)
        let smallest = monitors.map(\.frame.height).min() ?? union.height
        if smallest * scale < minCardHeight { scale = min(fit, minCardHeight / smallest) }
        var rects: [UInt32: CGRect] = [:]
        for monitor in monitors {
            let frame = monitor.frame
            rects[monitor.id] = CGRect(x: (frame.minX - union.minX) * scale + gap / 2,
                                       y: (union.maxY - frame.maxY) * scale + gap / 2,
                                       width: max(0, frame.width * scale - gap),
                                       height: max(0, frame.height * scale - gap))
        }
        return (rects, CGSize(width: union.width * scale, height: union.height * scale))
    }

    var body: some View {
        let layout = Self.layout(monitors, width: width, maxHeight: maxHeight)
        ZStack(alignment: .topLeading) {
            ForEach(monitors) { monitor in
                if let rect = layout.rects[monitor.id] {
                    card(monitor, compact: rect.height < 62)
                        .frame(width: rect.width, height: rect.height)
                        .offset(x: rect.minX, y: rect.minY)
                }
            }
        }
        .frame(width: layout.size.width, height: layout.size.height, alignment: .topLeading)
        .frame(maxWidth: .infinity)
    }

    private func card(_ monitor: Monitor, compact: Bool) -> some View {
        let t = palette.theme
        let chosen = monitor.id == selected
        let inUse = monitor.id == substitute
        var badges: [String] = []
        if chosen { badges.append("발표 화면 ✓") } else if inUse { badges.append("임시 발표 화면") }
        if monitor.primary { badges.append("주 모니터") }
        let status = badges.joined(separator: " · ")
        let detail = "모니터 \(monitor.index) · \(monitor.name) · \(monitor.resolution)" + (monitor.primary ? " · 주 모니터" : "")
        return Button { choose(monitor) } label: {
            VStack(spacing: 1) {
                Text("\(monitor.index)").font(SlickFont.size(compact ? 15 : 18, weight: .bold))
                Text(monitor.name).font(SlickFont.size(12, weight: .medium))
                if !compact {
                    Text(monitor.resolution).font(SlickFont.size(10.5)).foregroundStyle(t.ink3)
                    if !status.isEmpty {
                        Text(status).font(SlickFont.size(10.5, weight: chosen ? .semibold : .regular))
                            .foregroundStyle(chosen ? t.brand : inUse ? t.danger : t.ink3)
                    }
                }
            }
            .lineLimit(1).minimumScaleFactor(0.5)
            .padding(4)
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .foregroundStyle(chosen ? t.brand : t.ink2)
            .background(chosen ? t.brandSoft : t.surface, in: RoundedRectangle(cornerRadius: 8))
            .overlay(RoundedRectangle(cornerRadius: 8).strokeBorder(chosen ? t.brand : inUse ? t.strongLine : t.line,
                                                                     lineWidth: chosen ? 2 : 1))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .help(detail)
        .accessibilityLabel(chosen ? detail + " · 발표 화면" : detail)
        .accessibilityAddTraits(chosen ? .isSelected : [])
    }
}

/// «화면 번호 보기»에서 각 모니터 가운데에 띄우는 큰 번호.
struct MonitorBadge: View {
    let monitor: Monitor
    let presenting: Bool

    var body: some View {
        VStack(spacing: 4) {
            Text("\(monitor.index)").font(SlickFont.size(150, weight: .bold))
            Text(monitor.name).font(SlickFont.size(22, weight: .semibold)).lineLimit(1)
            Text(presenting ? monitor.resolution + " · 발표 화면" : monitor.resolution)
                .font(SlickFont.size(15, weight: .medium)).foregroundStyle(Theme.osdPage)
        }
        .foregroundStyle(.white)
        .padding(.horizontal, 48).padding(.top, 12).padding(.bottom, 28)
        .frame(maxWidth: 520)
        .background(Theme.osd, in: RoundedRectangle(cornerRadius: 28))
        .overlay(RoundedRectangle(cornerRadius: 28).strokeBorder(Theme.osdPage, lineWidth: presenting ? 4 : 0))
        .fixedSize()
    }
}

/// 모든 모니터 가운데에 번호를 2초 동안 띄워요. 포커스를 가져가지 않고 마우스도 통과해요.
@MainActor
final class MonitorIdentifier {
    private var panels: [ClickThroughPanel] = []
    private var dismissal: Task<Void, Never>?

    func show(_ monitors: [Monitor], presenting: UInt32?) {
        dismissal?.cancel()
        panels.forEach { $0.orderOut(nil) }
        panels.removeAll()
        let reduceMotion = NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
        for monitor in monitors {
            guard let screen = NSScreen.screens.first(where: { $0.displayID == monitor.id }) else { continue }
            let panel = ClickThroughPanel()
            panel.isOpaque = false
            panel.backgroundColor = .clear
            panel.hasShadow = false
            panel.level = NSWindow.Level(rawValue: Int(CGShieldingWindowLevel()) + 2)
            let host = NSHostingView(rootView: MonitorBadge(monitor: monitor, presenting: monitor.id == presenting))
            let size = host.fittingSize
            panel.contentView = host
            panel.setFrame(NSRect(x: screen.frame.midX - size.width / 2, y: screen.frame.midY - size.height / 2,
                                  width: size.width, height: size.height), display: true)
            panel.alphaValue = reduceMotion ? 1 : 0
            panel.orderFrontRegardless()
            panels.append(panel)
        }
        if !reduceMotion { fade(to: 1) }
        dismissal = Task { [weak self] in
            try? await Task.sleep(for: .seconds(2))
            guard !Task.isCancelled, let self else { return }
            if !reduceMotion {
                self.fade(to: 0)
                try? await Task.sleep(for: .seconds(0.2))
            }
            guard !Task.isCancelled else { return }
            self.panels.forEach { $0.orderOut(nil) }
            self.panels.removeAll()
        }
    }

    private func fade(to opacity: CGFloat) {
        let targets = panels
        NSAnimationContext.runAnimationGroup { context in
            context.duration = 0.2
            for panel in targets { panel.animator().alphaValue = opacity }
        }
    }
}
