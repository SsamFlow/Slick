import AppKit
import CryptoKit
import Foundation

/// GitHub 릴리스에서 새 버전을 찾아 받고, 확인한 뒤 앱을 바꿔요.
@MainActor
final class Updater: ObservableObject {
    struct Release: Equatable {
        let version: String
        let page: URL
        let archive: URL
        let checksums: URL?
        let signature: URL?
    }

    enum Phase: Equatable {
        case idle
        case checking
        case upToDate
        case available
        case downloading(Int)
        case waiting
        case installing
        case manual(URL)
        case failed(String)
    }

    static let latestURL = URL(string: "https://api.github.com/repos/SsamFlow/Slick/releases/latest")!
    static let releasesURL = URL(string: "https://github.com/SsamFlow/Slick/releases")!
    static let archiveName = "Slick-mac.zip"
    static let checksumName = "SHA256SUMS.txt"
    private static let signatureName = checksumName + ".sig"
    private static let publicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEd94zNnQMPQNhRspU6CpLBjkooZnvgwoya0lwwGjCAk4iHTHwicWdu9p6BmlTmnHTJHbg10xAHwYGvN8qpkVqig=="
    private static let signatureError = UpdateError("업데이트 파일 서명을 확인하지 못했어요 · 릴리스 페이지에서 직접 받아 주세요")
    static let bundleID = "com.ssamflow.slick"
    private static let agent = "Slick-Updater"
    private static let interval: TimeInterval = 6 * 60 * 60

    @Published private(set) var phase: Phase = .idle
    @Published private(set) var latest: Release?
    @Published private(set) var lastChecked: Date?

    let current: String
    /// 발표 중이면 앱을 바꾸지 않아요.
    var isPresenting: () -> Bool = { false }
    var autoUpdate: () -> Bool = { true }
    var onLog: (String, Bool) -> Void = { _, _ in }

    private var firstCheck: Task<Void, Never>?
    private var repeating: Timer?
    private var waitTimer: Timer?
    private var work: Task<Void, Never>?
    private var preparedApp: URL?

    init(sample: Bool = false) {
        current = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? Settings.version
        if sample {
            latest = Release(version: "1.2.0", page: Self.releasesURL, archive: Self.releasesURL,
                             checksums: nil, signature: nil)
            lastChecked = Calendar.current.date(bySettingHour: 9, minute: 30, second: 0, of: Date())
            phase = .available
        }
    }

    // MARK: 표시

    var hasUpdate: Bool {
        guard let latest else { return false }
        return Self.compare(latest.version, current) == .orderedDescending
    }

    var statusLine: String {
        switch phase {
        case .idle: return "아직 확인하지 않았어요"
        case .checking: return "확인하는 중이에요"
        case .upToDate: return "최신 버전이에요"
        case .available: return "\(latest?.version ?? "") 새 버전이 있어요"
        case .downloading(let percent): return "받는 중 \(percent)%"
        case .waiting: return "발표가 끝나면 바꿀게요"
        case .installing: return "새 버전으로 바꾸는 중이에요"
        case .manual: return "받은 파일로 직접 바꿔 주세요"
        case .failed(let message): return message
        }
    }

    /// 왼쪽 아래 버전 옆에 붙는 짧은 상태
    var shortStatus: String? {
        switch phase {
        case .upToDate: return "최신 버전"
        case .available: return latest.map { "새 버전 \($0.version)" }
        case .downloading(let percent): return "받는 중 \(percent)%"
        case .waiting: return "발표 뒤 업데이트"
        case .installing: return "바꾸는 중"
        case .manual: return "직접 업데이트"
        default: return nil
        }
    }

    var busy: Bool {
        switch phase {
        case .checking, .downloading, .waiting, .installing: return true
        default: return false
        }
    }

    var canInstall: Bool {
        guard hasUpdate else { return false }
        switch phase {
        case .available, .failed: return true
        default: return false
        }
    }

    // MARK: 확인 시점

    func start() {
        cleanUp()
        firstCheck = Task { [weak self] in
            try? await Task.sleep(for: .seconds(30))
            guard !Task.isCancelled else { return }
            self?.check(manual: false)
        }
        repeating = Timer.scheduledTimer(withTimeInterval: Self.interval, repeats: true) { [weak self] _ in
            Task { @MainActor in self?.check(manual: false) }
        }
    }

    /// 지우기 전에 확인·받기·바꾸기를 모두 멈춰요(받던 파일을 다시 쓰지 않게).
    func stop() {
        firstCheck?.cancel()
        firstCheck = nil
        repeating?.invalidate()
        repeating = nil
        waitTimer?.invalidate()
        waitTimer = nil
        work?.cancel()
        preparedApp = nil
    }

    func check(manual: Bool) {
        guard work == nil else { return }
        switch phase {
        case .waiting, .installing, .manual: return
        default: break
        }
        let previous = phase
        if manual { phase = .checking }
        work = Task { [weak self] in
            guard let self else { return }
            defer { self.work = nil }
            do {
                let release = try await Self.fetchLatest()
                self.lastChecked = Date()
                if self.latest != release { self.preparedApp = nil }
                self.latest = release
                guard let release, Self.compare(release.version, self.current) == .orderedDescending else {
                    self.phase = .upToDate
                    return
                }
                self.phase = .available
                if !manual && self.autoUpdate() {
                    try await self.prepare(release)
                    self.applyWhenIdle()
                }
            } catch {
                self.onLog(error.localizedDescription, false)
                if case .downloading = self.phase {
                    self.phase = .failed((error as? UpdateError)?.message ?? "새 버전을 받지 못했어요")
                } else if manual {
                    self.phase = .failed("확인하지 못했어요")
                } else if self.phase == .checking {
                    self.phase = previous
                }
            }
        }
    }

    /// «지금 업데이트»: 받아서 바로 바꿔요.
    func installNow() {
        guard work == nil, let release = latest, hasUpdate else { return }
        work = Task { [weak self] in
            guard let self else { return }
            defer { self.work = nil }
            do {
                try await self.prepare(release)
                self.apply()
            } catch {
                self.onLog(error.localizedDescription, false)
                self.phase = .failed((error as? UpdateError)?.message ?? "새 버전을 받지 못했어요")
            }
        }
    }

    func revealDownload() {
        if case .manual(let app) = phase {
            NSWorkspace.shared.activateFileViewerSelecting([app])
        }
    }

    // MARK: 받기·확인

    private static func fetchLatest() async throws -> Release? {
        var request = URLRequest(url: latestURL, timeoutInterval: 20)
        request.setValue(agent, forHTTPHeaderField: "User-Agent")
        request.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        let (data, response) = try await URLSession.shared.data(for: request)
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        if status == 404 { return nil }
        guard status == 200 else { throw UpdateError("릴리스 정보를 받지 못했어요 (HTTP \(status))") }
        let info = try JSONDecoder().decode(GitHubRelease.self, from: data)
        guard !info.draft, !info.prerelease else { return nil }
        let version = info.tag_name.hasPrefix("v") ? String(info.tag_name.dropFirst()) : info.tag_name
        let downloads = releasesURL.appendingPathComponent("download").appending(component: info.tag_name)
        func assetURL(_ name: String) -> URL? {
            let expected = downloads.appendingPathComponent(name)
            guard let url = info.assets.first(where: { $0.name == name })?.browser_download_url,
                  url.absoluteString.caseInsensitiveCompare(expected.absoluteString) == .orderedSame else { return nil }
            return expected
        }
        guard !version.isEmpty,
              let archive = assetURL(archiveName) else { return nil }
        return Release(version: version, page: info.html_url ?? releasesURL, archive: archive,
                       checksums: assetURL(checksumName), signature: assetURL(signatureName))
    }

    private static func readVerifiedChecksums(_ release: Release, in folder: URL) async throws -> Data {
        guard let checksumsURL = release.checksums, let signatureURL = release.signature,
              let keyData = Data(base64Encoded: publicKey) else { throw signatureError }
        do {
            let key = try P256.Signing.PublicKey(derRepresentation: keyData)
            let sumsFile = try await download(checksumsURL, to: folder.appendingPathComponent(checksumName)) { _ in }
            let signatureFile = try await download(signatureURL, to: folder.appendingPathComponent(signatureName)) { _ in }
            let sums = try Data(contentsOf: sumsFile)
            let signature = try P256.Signing.ECDSASignature(derRepresentation: Data(contentsOf: signatureFile))
            if key.isValidSignature(signature, for: sums) { return sums }
        } catch {
            throw signatureError
        }
        throw signatureError
    }

    private func prepare(_ release: Release) async throws {
        if let preparedApp, FileManager.default.fileExists(atPath: preparedApp.path),
           Self.bundleVersion(preparedApp) == release.version { return }
        phase = .downloading(0)
        let folder = Self.updatesFolder
        let manager = FileManager.default
        try? manager.removeItem(at: folder)
        try manager.createDirectory(at: folder, withIntermediateDirectories: true,
                                    attributes: [.posixPermissions: 0o700])

        let sums = try await Self.readVerifiedChecksums(release, in: folder)
        guard let text = String(data: sums, encoding: .utf8),
              let expected = Self.checksum(in: text, for: Self.archiveName) else {
            throw UpdateError("무결성 목록에 맥 파일이 없어요")
        }
        let zip = try await Self.download(release.archive, to: folder.appendingPathComponent(Self.archiveName)) { [weak self] percent in
            Task { @MainActor in
                guard let self, case .downloading(let old) = self.phase, percent > old else { return }
                self.phase = .downloading(percent)
            }
        }
        let actual = try await Task.detached { try Self.sha256(of: zip) }.value
        guard actual == expected else {
            try? manager.removeItem(at: folder)
            throw UpdateError("받은 파일이 올바르지 않아요")
        }

        let unpacked = folder.appendingPathComponent("unpacked", isDirectory: true)
        try await Self.run("/usr/bin/ditto", ["-x", "-k", zip.path, unpacked.path])
        let app = unpacked.appendingPathComponent("Slick.app", isDirectory: true)
        guard Self.info(app)?["CFBundleIdentifier"] as? String == Self.bundleID,
              let version = Self.bundleVersion(app),
              Self.compare(version, current) == .orderedDescending else {
            // 태그만 올리고 앱 버전을 안 올린 릴리스로 무한히 다시 설치하지 않게 막아요.
            throw UpdateError("새 버전 파일의 정보가 맞지 않아요")
        }
        try await Self.run("/usr/bin/codesign", ["--verify", "--deep", "--strict", app.path])
        try? manager.removeItem(at: zip)
        preparedApp = app
        onLog("\(version) 새 버전을 받았어요", true)
    }

    // MARK: 바꾸기

    private func applyWhenIdle() {
        guard preparedApp != nil else { return }
        if !isPresenting() {
            apply()
            return
        }
        phase = .waiting
        waitTimer?.invalidate()
        waitTimer = Timer.scheduledTimer(withTimeInterval: 5, repeats: true) { [weak self] _ in
            Task { @MainActor in
                guard let self, self.phase == .waiting, !self.isPresenting() else { return }
                self.waitTimer?.invalidate()
                self.waitTimer = nil
                self.apply()
            }
        }
    }

    private func apply() {
        guard let app = preparedApp else { return }
        waitTimer?.invalidate()
        waitTimer = nil
        guard let target = Self.replaceableBundle else {
            phase = .manual(app)
            onLog("이 위치에서는 자동으로 바꿀 수 없어요", false)
            return
        }
        phase = .installing
        do {
            let script = Self.updatesFolder.appendingPathComponent("apply.sh")
            try Self.applyScript.write(to: script, atomically: true, encoding: .utf8)
            try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: script.path)
            let log = Self.updatesFolder.appendingPathComponent("apply.log")
            FileManager.default.createFile(atPath: log.path, contents: nil)
            let process = Process()
            process.executableURL = URL(fileURLWithPath: "/usr/bin/nohup")
            process.arguments = ["/bin/bash", script.path,
                                 String(ProcessInfo.processInfo.processIdentifier), target.path, app.path]
            let handle = try FileHandle(forWritingTo: log)
            process.standardOutput = handle
            process.standardError = handle
            process.standardInput = FileHandle.nullDevice
            try process.run()
            onLog("새 버전으로 바꾸려고 Slick을 다시 시작해요", true)
            NSApp.terminate(nil)
        } catch {
            phase = .manual(app)
            onLog(error.localizedDescription, false)
        }
    }

    /// 지금 실행 중인 번들을 바꿀 수 있을 때만 경로를 돌려줘요.
    private static var replaceableBundle: URL? {
        let bundle = Bundle.main.bundleURL.resolvingSymlinksInPath()
        let parent = bundle.deletingLastPathComponent()
        guard bundle.pathExtension == "app",
              Bundle.main.bundleIdentifier == bundleID,
              !bundle.path.contains("/AppTranslocation/"),
              FileManager.default.isWritableFile(atPath: parent.path) else { return nil }
        return bundle
    }

    static var isRelaunch: Bool {
        if CommandLine.arguments.contains("--updated") { return true }
        // 예전 도우미는 인자를 넘기지 않아요. 새 번들과 설치 중 만든 백업이 함께 있으면 재실행으로 봐요.
        guard let bundle = replaceableBundle else { return false }
        let manager = FileManager.default
        return manager.fileExists(atPath: bundle.appendingPathExtension("old").path) &&
            manager.fileExists(atPath: updatesFolder.appendingPathComponent("apply.sh").path)
    }

    private func cleanUp() {
        let manager = FileManager.default
        if let bundle = Self.replaceableBundle {
            try? manager.removeItem(at: bundle.appendingPathExtension("old"))
        }
        try? manager.removeItem(at: Self.updatesFolder)
    }

    // 경로는 모두 인자로 넘겨요(Application Support에 띄어쓰기가 있어요).
    private static let applyScript = """
    #!/bin/bash
    pid="$1"; app="$2"; new="$3"; old="$2.old"
    for _ in $(seq 1 120); do
        /bin/kill -0 "$pid" 2>/dev/null || break
        /bin/sleep 0.5
    done
    if /bin/kill -0 "$pid" 2>/dev/null; then
        echo "Slick이 끝나지 않아 바꾸지 않았어요"
        exit 1
    fi
    /bin/rm -rf "$old"
    if ! /bin/mv "$app" "$old"; then
        /usr/bin/open -g "$app" --args --updated
        exit 1
    fi
    if /bin/mv "$new" "$app"; then
        /usr/bin/xattr -dr com.apple.quarantine "$app" 2>/dev/null
        if /usr/bin/open -g "$app" --args --updated; then
            exit 0
        fi
    fi
    echo "새 버전을 열지 못해 이전 버전으로 되돌려요"
    /bin/rm -rf "$app"
    /bin/mv "$old" "$app"
    /usr/bin/open -g "$app" --args --updated
    exit 1
    """

    // MARK: 도구

    static var updatesFolder: URL {
        FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Application Support/Slick/updates", isDirectory: true)
    }

    static func compare(_ lhs: String, _ rhs: String) -> ComparisonResult {
        func parts(_ value: String) -> [Int] {
            value.split(separator: ".").map { Int($0.prefix(while: \.isNumber)) ?? 0 }
        }
        let a = parts(lhs), b = parts(rhs)
        for index in 0..<max(a.count, b.count) {
            let x = index < a.count ? a[index] : 0
            let y = index < b.count ? b[index] : 0
            if x != y { return x < y ? .orderedAscending : .orderedDescending }
        }
        return .orderedSame
    }

    static func checksum(in text: String, for name: String) -> String? {
        for line in text.split(whereSeparator: \.isNewline) {
            let fields = line.split(maxSplits: 1, whereSeparator: \.isWhitespace)
            guard fields.count == 2 else { continue }
            var file = fields[1].trimmingCharacters(in: .whitespaces)
            if file.hasPrefix("*") { file.removeFirst() }
            let hex = fields[0].lowercased()
            if file == name, hex.count == 64, hex.allSatisfy(\.isHexDigit) { return hex }
        }
        return nil
    }

    nonisolated static func sha256(of file: URL) throws -> String {
        let handle = try FileHandle(forReadingFrom: file)
        defer { try? handle.close() }
        var hasher = SHA256()
        while let chunk = try handle.read(upToCount: 1 << 20), !chunk.isEmpty {
            hasher.update(data: chunk)
        }
        return hasher.finalize().map { String(format: "%02x", $0) }.joined()
    }

    // Bundle(url:)은 같은 경로의 정보를 붙잡아 두므로 Info.plist를 바로 읽어요.
    private static func info(_ app: URL) -> NSDictionary? {
        NSDictionary(contentsOf: app.appendingPathComponent("Contents/Info.plist"))
    }

    private static func bundleVersion(_ app: URL) -> String? {
        info(app)?["CFBundleShortVersionString"] as? String
    }

    private static func run(_ tool: String, _ arguments: [String]) async throws {
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            let process = Process()
            process.executableURL = URL(fileURLWithPath: tool)
            process.arguments = arguments
            process.standardOutput = FileHandle.nullDevice
            process.standardError = FileHandle.nullDevice
            process.terminationHandler = { finished in
                if finished.terminationStatus == 0 {
                    continuation.resume()
                } else {
                    continuation.resume(throwing: UpdateError("새 버전 파일을 확인하지 못했어요"))
                }
            }
            do { try process.run() } catch { continuation.resume(throwing: error) }
        }
    }

    private static func download(_ url: URL, to destination: URL,
                                 progress: @escaping @Sendable (Int) -> Void) async throws -> URL {
        let loader = DownloadLoader(destination: destination, progress: progress)
        return try await loader.start(url, agent: agent)
    }
}

struct UpdateError: LocalizedError {
    let message: String
    init(_ message: String) { self.message = message }
    var errorDescription: String? { message }
}

private struct GitHubRelease: Decodable {
    struct Asset: Decodable {
        let name: String
        let browser_download_url: URL
    }
    let tag_name: String
    let draft: Bool
    let prerelease: Bool
    let html_url: URL?
    let assets: [Asset]
}

/// 진행률을 알려 주며 파일을 받아요. 임시 파일은 콜백 안에서 바로 옮겨요.
private final class DownloadLoader: NSObject, URLSessionDownloadDelegate, @unchecked Sendable {
    private let destination: URL
    private let progress: @Sendable (Int) -> Void
    private var continuation: CheckedContinuation<URL, Error>?
    private var lastPercent = -1
    private var moveError: Error?
    private var session: URLSession?

    init(destination: URL, progress: @escaping @Sendable (Int) -> Void) {
        self.destination = destination
        self.progress = progress
    }

    func start(_ url: URL, agent: String) async throws -> URL {
        try await withCheckedThrowingContinuation { continuation in
            self.continuation = continuation
            let configuration = URLSessionConfiguration.ephemeral
            configuration.timeoutIntervalForRequest = 30
            configuration.timeoutIntervalForResource = 15 * 60
            let session = URLSession(configuration: configuration, delegate: self, delegateQueue: nil)
            self.session = session
            var request = URLRequest(url: url)
            request.setValue(agent, forHTTPHeaderField: "User-Agent")
            request.setValue("application/octet-stream", forHTTPHeaderField: "Accept")
            session.downloadTask(with: request).resume()
        }
    }

    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didWriteData bytesWritten: Int64,
                    totalBytesWritten: Int64, totalBytesExpectedToWrite: Int64) {
        guard totalBytesExpectedToWrite > 0 else { return }
        let percent = Int(min(100, totalBytesWritten * 100 / totalBytesExpectedToWrite))
        if percent != lastPercent {
            lastPercent = percent
            progress(percent)
        }
    }

    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didFinishDownloadingTo location: URL) {
        let status = (downloadTask.response as? HTTPURLResponse)?.statusCode ?? 0
        guard status == 200 else {
            moveError = UpdateError("새 버전을 받지 못했어요 (HTTP \(status))")
            return
        }
        do {
            try? FileManager.default.removeItem(at: destination)
            try FileManager.default.moveItem(at: location, to: destination)
        } catch {
            moveError = error
        }
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
        session.finishTasksAndInvalidate()
        self.session = nil
        guard let continuation else { return }
        self.continuation = nil
        if let error = error ?? moveError {
            continuation.resume(throwing: error)
        } else {
            continuation.resume(returning: destination)
        }
    }
}
