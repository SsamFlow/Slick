import AppKit
import ServiceManagement
import WebKit

/// 응용 프로그램 폴더가 아닌 곳(다운로드·DMG·App Translocation)에서 실행하면 한 번 묻고 옮겨요.
/// 옮겨야 자동 업데이트가 앱을 바꿀 수 있고 손쉬운 사용 권한도 같은 위치에 남아요.
@MainActor
enum AppMover {
    private static let declinedKey = "moveToApplicationsDeclinedPath"

    /// 옮기고 다시 여는 중이면 true(지금 앱은 곧 끝나요).
    static func offerIfNeeded() -> Bool {
        let bundle = Bundle.main.bundleURL.resolvingSymlinksInPath()
        guard bundle.pathExtension == "app", Bundle.main.bundleIdentifier == Updater.bundleID,
              !isInstalled(bundle) else { return false }
        // «나중에»를 고른 같은 위치에서는 다시 묻지 않아요(DMG·임시 위치는 매번 경로가 달라서 다시 물어요).
        if UserDefaults.standard.string(forKey: declinedKey) == bundle.path { return false }

        NSApp.activate(ignoringOtherApps: true)
        let alert = NSAlert()
        alert.messageText = "응용 프로그램 폴더로 옮길까요?"
        alert.informativeText = "옮겨야 자동 업데이트와 권한이 유지돼요."
        alert.addButton(withTitle: "옮기기")
        alert.addButton(withTitle: "나중에")
        guard alert.runModal() == .alertFirstButtonReturn else {
            UserDefaults.standard.set(bundle.path, forKey: declinedKey)
            return false
        }

        do {
            let destination = try move(bundle)
            try relaunch(destination)
            NSApp.terminate(nil)
            return true
        } catch {
            let failure = NSAlert()
            failure.messageText = "옮기지 못했어요"
            failure.informativeText = "Finder에서 Slick을 응용 프로그램 폴더로 끌어다 놓아 주세요."
            failure.runModal()
            return false
        }
    }

    /// /Applications(하위 폴더 포함) 또는 ~/Applications 안이면 설치된 것으로 봐요.
    static func isInstalled(_ bundle: URL) -> Bool {
        let path = bundle.standardizedFileURL.path
        let home = FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Applications", isDirectory: true).standardizedFileURL.path
        return path.hasPrefix("/Applications/") || path.hasPrefix(home + "/")
    }

    private static func move(_ bundle: URL) throws -> URL {
        let manager = FileManager.default
        var folder = URL(fileURLWithPath: "/Applications", isDirectory: true)
        if !manager.isWritableFile(atPath: folder.path) {
            // 관리자가 아니면 내 응용 프로그램 폴더(~/Applications)에 둬요.
            folder = manager.homeDirectoryForCurrentUser.appendingPathComponent("Applications", isDirectory: true)
            try manager.createDirectory(at: folder, withIntermediateDirectories: true)
        }
        let destination = folder.appendingPathComponent("Slick.app", isDirectory: true)

        // 로그인 항목이 지금 위치를 가리키지 않게 먼저 풀어요. 새 위치에서 설정대로 다시 켜요.
        if SMAppService.mainApp.status == .enabled { try? SMAppService.mainApp.unregister() }

        if manager.fileExists(atPath: destination.path) {
            // 같은 Slick만 바꿔요(이름만 같은 다른 앱은 건드리지 않아요). 예전 것은 휴지통으로 보내요.
            let info = NSDictionary(contentsOf: destination.appendingPathComponent("Contents/Info.plist"))
            guard info?["CFBundleIdentifier"] as? String == Updater.bundleID else {
                throw UpdateError("응용 프로그램 폴더에 다른 Slick.app이 있어요")
            }
            for app in NSRunningApplication.runningApplications(withBundleIdentifier: Updater.bundleID)
            where app.processIdentifier != ProcessInfo.processInfo.processIdentifier {
                app.terminate()
            }
            try manager.trashItem(at: destination, resultingItemURL: nil)
        }

        try Tool.run("/usr/bin/ditto", [bundle.path, destination.path])
        // 복사본에 «인터넷에서 받음» 표시가 남으면 다시 임시 위치(App Translocation)에서 열려요.
        _ = try? Tool.run("/usr/bin/xattr", ["-dr", "com.apple.quarantine", destination.path])

        // 다운로드 폴더처럼 쓸 수 있는 곳에 있던 원본은 휴지통으로. DMG·임시 위치는 그대로 둬요.
        let parent = bundle.deletingLastPathComponent()
        if !bundle.path.contains("/AppTranslocation/"), !bundle.path.hasPrefix("/Volumes/"),
           manager.isWritableFile(atPath: parent.path) {
            try? manager.trashItem(at: bundle, resultingItemURL: nil)
        }
        UserDefaults.standard.removeObject(forKey: declinedKey)
        return destination
    }

    /// 이 프로세스가 끝난 뒤 새 위치의 앱을 열어요(같은 앱이 둘 뜨지 않게).
    private static func relaunch(_ app: URL) throws {
        try Tool.spawnAfterExit("""
        while /bin/kill -0 "$1" 2>/dev/null; do /bin/sleep 0.2; done
        /usr/bin/open "$2"
        """, [app.path])
    }
}

/// 설정 → 일반 «Slick 지우기». 지울 위치는 모두 plan() 한곳에 적어요.
@MainActor
enum Uninstaller {
    struct Result {
        let complete: Bool
        let message: String
    }

    static let bundleID = Updater.bundleID
    /// 손쉬운 사용·자동화와 키 입력 감시·보내기, 창 제목 읽기(화면 기록) 권한 기록.
    static let permissionServices = ["Accessibility", "AppleEvents", "ListenEvent", "PostEvent", "ScreenCapture"]

    static func confirm() -> Bool {
        NSApp.activate(ignoringOtherApps: true)
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = "Slick과 설정을 모두 지울까요?"
        alert.informativeText = "앱, 설정, 웹 슬라이드 로그인 정보, 권한 기록까지 지워요."
        let remove = alert.addButton(withTitle: "지우기")
        remove.hasDestructiveAction = true
        let cancel = alert.addButton(withTitle: "취소")
        // 실수로 Return을 눌러 지우지 않게 취소를 기본 단추로 둬요.
        remove.keyEquivalent = ""
        cancel.keyEquivalent = "\r"
        return alert.runModal() == .alertFirstButtonReturn
    }

    /// 지울 것 전부(사용자 Library 안의 Slick 것만).
    static func plan() -> [URL] {
        let home = FileManager.default.homeDirectoryForCurrentUser
        let library = home.appendingPathComponent("Library", isDirectory: true)
        var list: [URL] = [
            library.appendingPathComponent("Application Support/Slick"),          // 설정, 업데이트 임시 폴더(updates)
            library.appendingPathComponent("Application Support/\(bundleID)"),
            library.appendingPathComponent("Preferences/\(bundleID).plist"),
            library.appendingPathComponent("Caches/\(bundleID)"),
            library.appendingPathComponent("HTTPStorages/\(bundleID)"),
            library.appendingPathComponent("HTTPStorages/\(bundleID).binarycookies"),
            library.appendingPathComponent("WebKit/\(bundleID)"),
            library.appendingPathComponent("Cookies/\(bundleID).binarycookies"),
            library.appendingPathComponent("Saved Application State/\(bundleID).savedState")
        ]
        // 사용자 임시·캐시 폴더(/var/folders/…/T, …/C)의 Slick 것(WebKit·Metal 캐시 등)
        let temporary = URL(fileURLWithPath: NSTemporaryDirectory(), isDirectory: true)
        list.append(temporary.appendingPathComponent(bundleID))
        if let cache = darwinUserCacheDirectory { list.append(cache.appendingPathComponent(bundleID)) }
        // 업데이트가 남긴 이전 앱(Slick.app.old)
        let bundle = Bundle.main.bundleURL.resolvingSymlinksInPath()
        if bundle.pathExtension == "app" { list.append(bundle.appendingPathExtension("old")) }
        return list.filter(isSafe)
    }

    private static var darwinUserCacheDirectory: URL? {
        let length = confstr(_CS_DARWIN_USER_CACHE_DIR, nil, 0)
        guard length > 0 else { return nil }
        var buffer = [CChar](repeating: 0, count: length)
        guard confstr(_CS_DARWIN_USER_CACHE_DIR, &buffer, length) > 0 else { return nil }
        return URL(fileURLWithPath: String(cString: buffer), isDirectory: true)
    }

    /// 홈 Library·사용자 임시/캐시 폴더·앱 옆 .old 안이고, 이름에 Slick(또는 번들 ID)이 있을 때만 지워요.
    static func isSafe(_ url: URL) -> Bool {
        let path = url.standardizedFileURL.path
        let name = url.lastPathComponent.lowercased()
        guard name.contains("slick") else { return false }
        let home = FileManager.default.homeDirectoryForCurrentUser.standardizedFileURL.path
        var roots = [home + "/Library/", URL(fileURLWithPath: NSTemporaryDirectory()).standardizedFileURL.path + "/"]
        if let cache = darwinUserCacheDirectory { roots.append(cache.standardizedFileURL.path + "/") }
        if name == "slick.app.old" { roots.append(Bundle.main.bundleURL.resolvingSymlinksInPath().deletingLastPathComponent().path + "/") }
        return path.split(separator: "/").count >= 3 && roots.contains { path.hasPrefix($0) }
    }

    /// 지우기. 호출 전에 입력·웹 창·중계·업데이트를 멈춰 두세요.
    static func run() async -> Result {
        // 1) 로그인 항목
        unregisterLoginItem()
        // 2) 웹 데이터(쿠키·로컬 저장소·캐시)를 WebKit에 먼저 지우게 한 뒤 폴더를 지워요.
        await WKWebsiteDataStore.default().removeData(ofTypes: WKWebsiteDataStore.allWebsiteDataTypes(),
                                                      modifiedSince: .distantPast)
        HTTPCookieStorage.shared.removeCookies(since: .distantPast)
        URLCache.shared.removeAllCachedResponses()
        // 3) 설정 도메인(UserDefaults)
        UserDefaults.standard.removePersistentDomain(forName: bundleID)
        UserDefaults.standard.synchronize()
        // 4) 권한 기록. 자기 번들 ID는 관리자 없이 지울 수 있어요(안 되면 기록만 남겨요).
        for service in permissionServices {
            _ = try? Tool.run("/usr/bin/tccutil", ["reset", service, bundleID])
        }
        // 5) 파일
        let manager = FileManager.default
        let paths = plan()
        for url in paths where manager.fileExists(atPath: url.path) {
            try? manager.removeItem(at: url)
        }
        // 6) 앱이 끝날 때 AppKit이 다시 쓰는 설정·창 상태까지 끝난 뒤 한 번 더 지워요.
        let cleanup = """
        while /bin/kill -0 "$1" 2>/dev/null; do /bin/sleep 0.2; done
        /bin/sleep 0.5
        /usr/bin/defaults delete "$2" >/dev/null 2>&1
        shift 2
        for target in "$@"; do /bin/rm -rf -- "$target"; done
        """
        try? Tool.spawnAfterExit(cleanup, [bundleID] + paths.map(\.path))
        // 7) 앱 번들은 휴지통으로(swift run처럼 번들이 아니면 건너뛰어요).
        let bundle = Bundle.main.bundleURL.resolvingSymlinksInPath()
        guard bundle.pathExtension == "app", Bundle.main.bundleIdentifier == bundleID else {
            return Result(complete: true, message: "Slick 설정을 지웠어요")
        }
        do {
            _ = try await NSWorkspace.shared.recycle([bundle])
            return Result(complete: true, message: "Slick을 지웠어요")
        } catch {
            NSWorkspace.shared.activateFileViewerSelecting([bundle])
            return Result(complete: false, message: "설정은 지웠어요. 앱은 휴지통으로 옮겨 주세요")
        }
    }

    private static func unregisterLoginItem() {
        let service = SMAppService.mainApp
        if service.status == .enabled || service.status == .requiresApproval {
            try? service.unregister()
        }
    }
}

/// 짧은 도구 실행.
enum Tool {
    /// 끝날 때까지 기다리고, 0이 아니면 오류를 던져요.
    @discardableResult
    static func run(_ tool: String, _ arguments: [String]) throws -> Int32 {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: tool)
        process.arguments = arguments
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        try process.run()
        process.waitUntilExit()
        guard process.terminationStatus == 0 else { throw UpdateError("\(tool) 실패 (\(process.terminationStatus))") }
        return process.terminationStatus
    }

    /// 이 프로세스가 끝난 뒤에도 도는 bash 스크립트($1 = 이 프로세스 번호, 그다음 인자들). 파일을 남기지 않아요.
    static func spawnAfterExit(_ script: String, _ arguments: [String]) throws {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/nohup")
        process.arguments = ["/bin/bash", "-c", script, "slick",
                             String(ProcessInfo.processInfo.processIdentifier)] + arguments
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        process.standardInput = FileHandle.nullDevice
        try process.run()
    }
}
