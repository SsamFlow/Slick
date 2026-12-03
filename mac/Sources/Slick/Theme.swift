import AppKit
import CoreText
import SwiftUI

// CLT에서도 SwiftUI의 상태 프로퍼티 래퍼를 사용해요.
typealias ViewState<Value> = State<Value>

struct Theme {
    let dark: Bool
    var bg: Color { tone(0xF5F7FA, 0x141923) }
    var surface: Color { tone(0xFFFFFF, 0x1C2330) }
    var surface2: Color { tone(0xF1F4F8, 0x252E3E) }
    var line: Color { tone(0xE5EAF0, 0x303A4D) }
    var strongLine: Color { tone(0xCBD3DD, 0x47556B) }
    var ink: Color { tone(0x0F1B2D, 0xEEF2FA) }
    var ink2: Color { tone(0x51606F, 0xB9C4D5) }
    var ink3: Color { tone(0x6B7886, 0xA1AEC2) }
    var brand: Color { tone(0x3F55DE, 0xA1AFFF) }
    var brandFill: Color { tone(0x3F55DE, 0x4F65E6) }
    var brandSoft: Color { tone(0xEEF0FD, 0x2B3559) }
    var ok: Color { tone(0x1F7A58, 0x74D9AA) }
    var okSoft: Color { tone(0xE7F5EF, 0x173B34) }
    var live: Color { tone(0x22C55E, 0x45D483) }
    var paused: Color { tone(0x94A3B8, 0x8E9DB3) }
    var danger: Color { tone(0xC2383E, 0xFF8D92) }
    static let osd = Color(hex: 0x0F1B2D).opacity(0.92)
    static let osdPage = Color(hex: 0x9FB0FF)
    static let stageStart = Color(hex: 0x1D2A44)
    static let stageEnd = Color(hex: 0x33476E)
    static let stageSlide = Color(hex: 0xF4F6FB)

    private func tone(_ light: UInt32, _ dark: UInt32) -> Color { Color(hex: self.dark ? dark : light) }
}

extension Color {
    fileprivate init(hex: UInt32) {
        self.init(red: Double((hex >> 16) & 255) / 255, green: Double((hex >> 8) & 255) / 255,
                  blue: Double(hex & 255) / 255)
    }
}

struct Palette: DynamicProperty {
    @Environment(\.colorScheme) private var scheme
    var theme: Theme { Theme(dark: scheme == .dark) }
}

enum SlickResources {
    static var bundle: Bundle {
        Bundle.main.url(forResource: "Slick_Slick", withExtension: "bundle")
            .flatMap(Bundle.init(url:)) ?? .module
    }
}

enum SlickFont {
    static let name = "PretendardVariable"

    static func register() {
        if let file = SlickResources.bundle.url(forResource: name, withExtension: "ttf", subdirectory: "Fonts") {
            CTFontManagerRegisterFontsForURL(file as CFURL, .process, nil)
        }
    }

    static func size(_ size: CGFloat, weight: Font.Weight = .regular) -> Font {
        let font = CTFontCreateWithName(name as CFString, size, nil)
        let value: CGFloat
        switch weight {
        case .medium: value = 500
        case .semibold: value = 600
        case .bold: value = 700
        default: value = 400
        }
        let weightAxis = NSNumber(value: 0x77676874) // OpenType wght
        let descriptor = CTFontDescriptorCreateCopyWithVariation(CTFontCopyFontDescriptor(font), weightAxis, value)
        return Font(CTFontCreateWithFontDescriptor(descriptor, size, nil))
    }
}

struct Card: ViewModifier {
    let theme: Theme
    var radius: CGFloat = 12

    func body(content: Content) -> some View {
        content.background(theme.surface, in: RoundedRectangle(cornerRadius: radius))
            .overlay(RoundedRectangle(cornerRadius: radius).strokeBorder(theme.line))
    }
}

struct SlickButtonStyle: ButtonStyle {
    @Environment(\.isEnabled) private var enabled
    var prominent = false
    var theme: Theme

    func makeBody(configuration: Configuration) -> some View {
        configuration.label.font(SlickFont.size(14, weight: .semibold))
            .padding(.horizontal, 12).padding(.vertical, 10)
            .frame(maxWidth: .infinity)
            .foregroundStyle(prominent ? .white : theme.ink)
            .background(prominent ? theme.brandFill : theme.surface, in: RoundedRectangle(cornerRadius: 9))
            .overlay(RoundedRectangle(cornerRadius: 9).strokeBorder(prominent ? theme.brandFill : theme.strongLine))
            .opacity(!enabled ? 0.45 : configuration.isPressed ? 0.72 : 1)
    }
}

struct SlickSwitch: View {
    @Binding var value: Bool
    let label: String
    var large = false
    private var palette = Palette()

    var body: some View {
        Toggle(isOn: $value) { Text(label) }
            .toggleStyle(SlickSwitchStyle(large: large, theme: palette.theme, label: label))
    }
}

private struct SlickSwitchStyle: ToggleStyle {
    var large: Bool
    let theme: Theme
    let label: String

    func makeBody(configuration: Configuration) -> some View {
        Button {
            configuration.isOn.toggle()
        } label: {
            ZStack(alignment: configuration.isOn ? .trailing : .leading) {
                Capsule().fill(configuration.isOn ? theme.brandFill : theme.strongLine)
                Circle().fill(.white).frame(width: large ? 24 : 18).padding(3)
            }
            .frame(width: large ? 52 : 40, height: large ? 30 : 24)
        }
        .buttonStyle(.plain)
        .accessibilityLabel(label)
        .accessibilityValue(configuration.isOn ? "켬" : "끔")
    }
}
