import AppKit
import Foundation

enum Target: String, CaseIterable, Identifiable, Codable {
    case powerpoint, keynote, other

    var id: Self { self }
    var title: String {
        switch self {
        case .powerpoint: return "PowerPoint"
        case .keynote: return "Keynote"
        case .other: return "다른 프로그램"
        }
    }
    var subtitle: String {
        switch self {
        case .powerpoint: return "슬라이드 쇼"
        case .keynote: return "프레젠테이션"
        case .other: return "PDF·브라우저·Canva 발표 등 발표 모니터에 띄운 창"
        }
    }
    var icon: String {
        switch self {
        case .powerpoint: return "p.square"
        case .keynote: return "play.rectangle"
        case .other: return "macwindow"
        }
    }
    var bundleID: String? {
        switch self {
        case .powerpoint: return "com.microsoft.Powerpoint"
        case .keynote: return "com.apple.iWork.Keynote"
        case .other: return nil
        }
    }
    /// AppleScript로 제어하는 앱(자동화 권한이 필요해요).
    var usesAutomation: Bool { bundleID != nil }
}

enum SlideAction: String, CaseIterable, Identifiable, Codable {
    case next, prev, black, first, last, toggle

    var id: Self { self }
    var label: String {
        switch self {
        case .next: return "다음 슬라이드"
        case .prev: return "이전 슬라이드"
        case .black: return "화면 가리기"
        case .first: return "첫 슬라이드"
        case .last: return "마지막 슬라이드"
        case .toggle: return "켜기 / 일시정지"
        }
    }
    var shortLabel: String {
        switch self {
        case .next: return "다음"
        case .prev: return "이전"
        case .first: return "처음"
        case .last: return "마지막"
        default: return label
        }
    }
    var icon: String {
        switch self {
        case .next: return "play.fill"
        case .prev: return "arrowtriangle.left.fill"
        case .first: return "backward.end.fill"
        case .last: return "forward.end.fill"
        case .black: return "eye.slash"
        case .toggle: return "power"
        }
    }
}

struct KeyMapping: Codable, Identifiable, Equatable {
    var code: UInt16
    var action: SlideAction
    var id: UInt16 { code }
}

struct Settings: Codable, Equatable {
    static let version = "1.1.0"
    static let relayURL = "https://relay.ssamflow.com"
    static let remoteBaseURL = "https://slick.ssamflow.com"

    var active = true
    var target: Target = .powerpoint
    var monitorID: UInt32?
    /// displayID가 바뀌어도(다시 꽂기 등) 같은 모니터를 찾도록 이름과 크기(포인트)를 함께 저장해요.
    var monitorName: String?
    var monitorWidth: Double?
    var monitorHeight: Double?
    var openOtherByAddress = false
    var usesWebViewer: Bool { target == .other && openOtherByAddress }
    var webURL = ""
    var webInteraction = false
    /// «다른 프로그램» 넘기는 방식: 조용히(기본) / 확실하게(잠깐 앞으로 가져왔다 돌아와요).
    var otherKeyMethod: OtherSendMode = .reliable
    var showOSD = true
    var startAtLogin = true
    var autoUpdate = true
    var debounceMS = 250
    var relayEnabled = true
    // 예전 설정에는 휴대폰 접속 이력을 저장하지 않았어요. 항목이 없으면 꺼진 상태로 읽어요.
    var remotePaired = false
    var relayURL = Self.relayURL
    var remoteBaseURL = Self.remoteBaseURL
    var room = token(16)
    var hostKey = token(32)
    var clientID = "pc-" + token(12)
    var keys: [KeyMapping] = [
        .init(code: 121, action: .next),
        .init(code: 116, action: .prev),
        .init(code: 11, action: .black)
    ]

    var mobileURL: URL? {
        guard var url = URLComponents(string: remoteBaseURL.trimmingCharacters(in: .whitespacesAndNewlines)),
              ["http", "https"].contains(url.scheme?.lowercased() ?? ""),
              url.host != nil else { return nil }
        url.path = url.path.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        url.path = (url.path.isEmpty ? "" : "/" + url.path) + "/remote"
        // 방 코드는 # 뒤에 둬서 서버 요청·접속 기록에 남지 않게 해요.
        url.queryItems = nil
        url.fragment = "r=" + room
        return url.url
    }

    mutating func renewRoom() {
        room = Self.token(16)
        hostKey = Self.token(32)
    }

    private static func token(_ length: Int) -> String {
        let alphabet = Array("ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789")
        return String((0..<length).compactMap { _ in alphabet.randomElement() })
    }
}

extension Settings {
    // 새 버전에서 칸이 늘거나 한 칸이 잘못돼도 나머지 설정(방 코드 등)은 그대로 읽어요.
    init(from decoder: Decoder) throws {
        self.init()
        let container = try decoder.container(keyedBy: CodingKeys.self)
        func read<T: Decodable>(_ key: CodingKeys, _ value: inout T) {
            if let decoded = (try? container.decodeIfPresent(T.self, forKey: key)) ?? nil { value = decoded }
        }
        read(.active, &active)
        read(.openOtherByAddress, &openOtherByAddress)
        if let rawTarget = try? container.decode(String.self, forKey: .target) {
            if rawTarget == "webslide" {
                target = .other
                openOtherByAddress = true
            } else if let savedTarget = Target(rawValue: rawTarget) {
                target = savedTarget
            }
        }
        read(.monitorID, &monitorID)
        read(.monitorName, &monitorName)
        read(.monitorWidth, &monitorWidth)
        read(.monitorHeight, &monitorHeight)
        read(.webURL, &webURL)
        // 직접 띄우기를 쓰던 주소는 창에서 확인하고 고칠 수 있게 남겨 둬요.
        if !openOtherByAddress, !WebPresentation.isUsableSlideURL(webURL) { webURL = "" }
        read(.webInteraction, &webInteraction)
        read(.otherKeyMethod, &otherKeyMethod)
        read(.showOSD, &showOSD)
        read(.startAtLogin, &startAtLogin)
        read(.autoUpdate, &autoUpdate)
        read(.debounceMS, &debounceMS)
        read(.relayEnabled, &relayEnabled)
        read(.remotePaired, &remotePaired)
        read(.relayURL, &relayURL)
        read(.remoteBaseURL, &remoteBaseURL)
        read(.room, &room)
        read(.hostKey, &hostKey)
        read(.clientID, &clientID)
        read(.keys, &keys)
    }
}

struct SettingsStore {
    var url: URL {
        FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Application Support/Slick/settings.json")
    }

    func load() throws -> Settings {
        do {
            return try JSONDecoder().decode(Settings.self, from: Data(contentsOf: url))
        } catch let error as CocoaError where error.code == .fileReadNoSuchFile {
            let settings = Settings()
            try save(settings)
            return settings
        }
    }

    func save(_ settings: Settings) throws {
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(),
                                                withIntermediateDirectories: true,
                                                attributes: [.posixPermissions: 0o700])
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        try encoder.encode(settings).write(to: url, options: .atomic)
    }
}

struct Monitor: Identifiable, Equatable {
    let id: UInt32
    /// 화면에 보이는 번호(NSScreen.screens 순서 + 1). 설정 그림·메뉴·«화면 번호 보기»가 모두 이 번호를 써요.
    let index: Int
    let name: String
    let primary: Bool
    /// NSScreen.frame(전역 좌표, y가 위로 커져요).
    let frame: CGRect

    var resolution: String { "\(Int(frame.width.rounded())) × \(Int(frame.height.rounded()))" }

    static func connected() -> [Monitor] {
        NSScreen.screens.enumerated().compactMap { index, screen in
            guard let id = screen.displayID else { return nil }
            return Monitor(id: id, index: index + 1, name: screen.localizedName, primary: index == 0, frame: screen.frame)
        }
    }
}

extension NSScreen {
    var displayID: UInt32? {
        (deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber)?.uint32Value
    }
}

struct SlideStatus {
    var ready = false
    var current: Int?
    var total: Int?
    var black = false
    /// «다른 프로그램» 모드에서 잡힌 창 이름(«Chrome · 문서.pdf»).
    var name: String?
    var detail = "발표를 시작해 주세요"

    var page: String? {
        guard let current, current > 0 else { return nil }
        if let total, total > 0 { return "\(current) / \(total)" }
        return "\(current)쪽"
    }
}

struct LogEntry: Identifiable {
    let id = UUID()
    var date = Date()
    let source: String
    let detail: String
    let success: Bool
}
