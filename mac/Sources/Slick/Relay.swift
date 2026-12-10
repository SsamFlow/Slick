import Foundation

enum RelayState: Equatable {
    case disabled, connecting, connected, reconnecting, failed(String)

    var label: String {
        switch self {
        case .disabled: return "리모컨이 꺼져 있어요"
        case .connecting: return "중계 서버에 연결 중이에요"
        case .connected: return "중계 서버에 연결됐어요"
        case .reconnecting: return "다시 연결 중이에요"
        case .failed(let detail): return detail
        }
    }
}

struct RelayConfiguration: Equatable {
    let enabled: Bool
    let base: String
    let origin: String
    let room: String
    let clientID: String
    let hostKey: String

    init(_ settings: Settings) {
        enabled = settings.relayEnabled && settings.remotePaired
        base = settings.relayURL.trimmingCharacters(in: .whitespacesAndNewlines)
        origin = settings.remoteBaseURL.trimmingCharacters(in: .whitespacesAndNewlines)
        room = settings.room
        clientID = settings.clientID
        hostKey = settings.hostKey
    }

    var request: URLRequest? {
        guard var url = URLComponents(string: base), url.host != nil,
              let scheme = url.scheme?.lowercased(), ["https", "http"].contains(scheme) else { return nil }
        url.scheme = scheme == "https" ? "wss" : "ws"
        let path = url.path.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        url.path = (path.isEmpty ? "" : "/" + path) + "/socket.io/"
        url.queryItems = [.init(name: "EIO", value: "4"), .init(name: "transport", value: "websocket")]
        url.fragment = nil
        guard let endpoint = url.url else { return nil }
        var request = URLRequest(url: endpoint, timeoutInterval: 15)
        if var origin = URLComponents(string: origin), origin.host != nil {
            origin.path = ""
            origin.query = nil
            origin.fragment = nil
            request.setValue(origin.string, forHTTPHeaderField: "Origin")
        } else {
            request.setValue(Settings.remoteBaseURL, forHTTPHeaderField: "Origin")
        }
        return request
    }
}

@MainActor
final class Relay {
    private enum ConnectionError: Error { case disconnected, rejected(String) }

    var onState: (RelayState, Int) -> Void = { _, _ in }
    var onCommand: (SlideAction) -> Void = { _ in }
    private let session = URLSession(configuration: .ephemeral)
    private var configuration: RelayConfiguration?
    private var connection: Task<Void, Never>?
    private var writer: Task<Void, Never>?
    private var timeout: Task<Void, Never>?
    private var socket: URLSessionWebSocketTask?
    private var members: Set<String> = []
    private var state: RelayState = .disabled
    private var statusPacket: String?
    private var sentStatus: String?
    private var statusDirty = false
    private var outgoing: [String] = []

    func configure(_ settings: Settings, reconnect: Bool = false) {
        let next = RelayConfiguration(settings)
        guard next != configuration || reconnect else { return }
        connection?.cancel()
        resetSocket()
        configuration = next
        guard next.enabled else {
            update(.disabled)
            return
        }
        guard let request = next.request else {
            update(.failed("중계 서버 주소를 확인해 주세요"))
            return
        }
        update(.connecting)
        connection = Task { [weak self] in await self?.run(next, request: request) }
    }

    func publish(active: Bool, target: Target, status: SlideStatus) {
        guard state == .connected, let socket else { return }
        var label = status.page ?? "대기 중"
        if target == .keynote { label = "Keynote · " + label }
        if target == .other { label = status.name ?? status.detail }
        let mode: String
        switch target {
        case .other: mode = "other"
        case .powerpoint, .keynote: mode = "powerpoint"
        }
        let packet = json(["state:set", [
            "scope": "room",
            "key": "status",
            "value": [
                "active": active,
                "mode": mode,
                "targetReady": status.ready,
                "slide": label,
                "isBlack": status.black
            ] as [String: Any]
        ]] as [Any]).map { "42" + $0 }
        statusPacket = packet
        if packet != sentStatus {
            statusDirty = true
            pump(socket)
        }
    }

    /// 짧은 연결이 3번 이어지면 2초부터 두 배씩, 최대 60초(웹 앱의 공통 중계 클라이언트와 같은 규칙).
    static func shortLivedDelay(_ shortStreak: Int) -> Int {
        shortStreak < 3 ? 0 : min(60, 2 << min(shortStreak - 3, 5))
    }

    private func run(_ config: RelayConfiguration, request: URLRequest) async {
        var retries = 0
        var shortStreak = 0 // 붙자마자(5초 안에) 끊긴 횟수. 이어지면 다시 붙는 간격을 늘려 서버를 두드리지 않아요.
        while !Task.isCancelled {
            let startedAt = Date()
            var wasConnected = false
            let ws = session.webSocketTask(with: request)
            ws.maximumMessageSize = 1_048_576
            socket = ws
            ws.resume()
            watch(ws, seconds: 15)
            do {
                while !Task.isCancelled, socket === ws {
                    let message = try await ws.receive()
                    guard !Task.isCancelled, socket === ws else { return }
                    if case .string(let packet) = message {
                        try handle(packet, on: ws, config: config)
                        if state == .connected { retries = 0; wasConnected = true }
                    }
                }
            } catch ConnectionError.rejected(let detail) {
                guard !Task.isCancelled, socket === ws else { return }
                resetSocket()
                update(.failed(detail))
                return
            } catch {
                // 현재 연결만 정리하고 재시도해요.
            }
            guard !Task.isCancelled, socket === ws else { return }
            resetSocket()
            update(.reconnecting)
            if wasConnected { shortStreak = Date().timeIntervalSince(startedAt) < 5 ? shortStreak + 1 : 0 }
            let delay = max(min(15, 1 << min(retries, 4)), Relay.shortLivedDelay(shortStreak))
            retries += 1
            try? await Task.sleep(for: .seconds(delay))
        }
    }

    private var heartbeat: Double = 45

    private func handle(_ packet: String, on ws: URLSessionWebSocketTask, config: RelayConfiguration) throws {
        if packet.hasPrefix("0") {
            if let open = decode(packet.dropFirst()) as? [String: Any],
               let interval = open["pingInterval"] as? Double, let limit = open["pingTimeout"] as? Double {
                heartbeat = max(1, (interval + limit) / 1_000)
            }
            watch(ws, seconds: heartbeat)
            let auth = ["app": "slick", "room": config.room, "role": "host", "clientId": config.clientID,
                        "hostKey": config.hostKey, "name": "Slick Mac"]
            if let body = json(auth) { enqueue("40" + body, on: ws) }
        } else if packet == "2" {
            watch(ws, seconds: heartbeat)
            enqueue("3", on: ws)
        } else if packet.hasPrefix("44") {
            let data = decode(packet.dropFirst(2)) as? [String: Any]
            let code = (data?["data"] as? [String: Any])?["code"] as? String ?? data?["message"] as? String
            switch code {
            case "room_taken": throw ConnectionError.rejected("이미 사용 중인 방이에요. 새 QR을 만들어 주세요")
            case "bad_request": throw ConnectionError.rejected("연결 정보가 올바르지 않아요. 새 QR을 만들어 주세요")
            case "kicked", "room_closed": throw ConnectionError.rejected("방이 닫혔어요. 새 QR을 만들어 주세요")
            default: throw ConnectionError.disconnected
            }
        } else if packet == "1" || packet.hasPrefix("41") {
            throw ConnectionError.disconnected
        } else if packet.hasPrefix("42") {
            try receiveEvent(packet.dropFirst(2), on: ws)
        }
    }

    private func receiveEvent(_ packet: Substring, on ws: URLSessionWebSocketTask) throws {
        guard let start = packet.firstIndex(of: "["),
              let values = decode(packet[start...]) as? [Any],
              let name = values.first as? String else { return }
        let ack = packet[..<start]
        let payload = values.dropFirst().first as? [String: Any] ?? [:]
        switch name {
        case "welcome":
            let list = payload["members"] as? [[String: Any]] ?? []
            members = Set(list.filter { ($0["online"] as? Bool) != false }.compactMap { $0["clientId"] as? String })
            update(.connected)
        case "presence":
            guard let id = payload["clientId"] as? String else { return }
            if payload["online"] as? Bool == true { members.insert(id) } else { members.remove(id) }
            update(state)
        case "msg":
            if !ack.isEmpty, ack.utf8.allSatisfy({ (48...57).contains($0) }) {
                enqueue("43\(ack)[true]", on: ws)
            }
            if payload["type"] as? String == "cmd",
               let data = payload["data"] as? [String: Any],
               let command = data["action"] as? String,
               let action = SlideAction(rawValue: command) { onCommand(action) }
        case "kicked", "room:closed":
            throw ConnectionError.rejected("방이 닫혔어요. 새 QR을 만들어 주세요")
        default: break
        }
    }

    private func watch(_ ws: URLSessionWebSocketTask, seconds: Double) {
        timeout?.cancel()
        timeout = Task { [weak self] in
            try? await Task.sleep(for: .seconds(seconds))
            guard !Task.isCancelled, self?.socket === ws else { return }
            ws.cancel(with: .goingAway, reason: nil)
        }
    }

    private func enqueue(_ packet: String, on ws: URLSessionWebSocketTask) {
        outgoing.append(packet)
        pump(ws)
    }

    private func pump(_ ws: URLSessionWebSocketTask) {
        guard writer == nil else { return }
        writer = Task { [weak self] in
            guard let self else { return }
            defer { if self.socket === ws { self.writer = nil } }
            while !Task.isCancelled, self.socket === ws {
                let packet: String
                if !self.outgoing.isEmpty {
                    packet = self.outgoing.removeFirst()
                } else if self.statusDirty, let status = self.statusPacket {
                    self.statusDirty = false
                    self.sentStatus = status
                    packet = status
                } else {
                    return
                }
                do {
                    try await ws.send(.string(packet))
                } catch {
                    ws.cancel(with: .goingAway, reason: nil)
                    return
                }
            }
        }
    }

    private func resetSocket() {
        timeout?.cancel()
        writer?.cancel()
        socket?.cancel(with: .goingAway, reason: nil)
        socket = nil
        writer = nil
        members.removeAll()
        outgoing.removeAll()
        statusPacket = nil
        sentStatus = nil
        statusDirty = false
    }

    private func update(_ state: RelayState) {
        self.state = state
        onState(state, members.count)
    }

    private func json(_ value: Any) -> String? {
        guard let data = try? JSONSerialization.data(withJSONObject: value, options: [.sortedKeys]) else { return nil }
        return String(data: data, encoding: .utf8)
    }

    private func decode(_ text: Substring) -> Any? {
        try? JSONSerialization.jsonObject(with: Data(text.utf8))
    }
}
