using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Slick.Services;

/// <summary>
/// 설치·제거가 쓰는 고정 위치와 이름. 지울 위치는 모두 여기서 만든 경로만 써요.
/// 폴더를 못 찾으면(빈 문자열) null을 돌려줘서 현재 폴더 기준 경로가 만들어지지 않게 해요.
/// </summary>
internal static class InstallPaths
{
    public const string AppName = "Slick";
    public const string ExeName = "Slick.exe";
    public const string Publisher = "SsamFlow";
    public const string AppUserModelId = "SsamFlow.Slick";
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string RunValueName = "Slick";
    public const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Slick";
    public const string WebView2Suffix = ".WebView2";
    public const string PortableArgument = "--portable";
    public const string PortableMarkerName = "portable.txt";
    public const string PortableDataName = "Slick-data";

    private static string? Folder(Environment.SpecialFolder folder)
    {
        string path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
        return IsUsableBase(path) ? path : null;
    }

    private static bool IsUsableBase(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path);

    public static string? LocalAppData => Folder(Environment.SpecialFolder.LocalApplicationData);
    public static string? RoamingAppData => Folder(Environment.SpecialFolder.ApplicationData);

    // ── 포터블 ───────────────────────────────────────────────────────────────
    // 포터블 판별과 데이터 위치는 여기 한곳에서만 정해요. 설정·WebView2·업데이트·임시 파일은 모두
    // 아래 속성을 거쳐요(다른 코드에서 %APPDATA%·%LOCALAPPDATA%·%TEMP%를 직접 쓰지 않아요).

    private static readonly Lazy<bool> PortableValue = new(DetectPortable);
    private static readonly Lazy<(string Root, bool Fallback)> PortableRootValue = new(ResolvePortableRoot);

    /// <summary>
    /// 포터블로 실행 중인지: exe 옆 portable.txt, --portable 인자, 또는 포터블 빌드(네이티브 DLL이 exe 옆에 있어야 해서
    /// 설치 위치로 exe 하나만 옮기면 실행되지 않아요). 포터블이면 설치·레지스트리·시작 메뉴를 쓰지 않아요.
    /// </summary>
    public static bool IsPortable => PortableValue.Value;

    /// <summary>--portable 인자로 실행됐는지(업데이트 뒤 다시 실행할 때도 넘겨요).</summary>
    public static bool PortableByArgument =>
        Environment.GetCommandLineArgs().Skip(1).Any(a => a.Equals(PortableArgument, StringComparison.OrdinalIgnoreCase));

    /// <summary>워크플로가 포터블로 publish할 때(-p:SlickPortable=true) 넣는 표시.</summary>
    public static bool IsPortableBuild { get; } = typeof(InstallPaths).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Any(a => a.Key == "SlickPortableBuild" && a.Value == "true");

    private static bool DetectPortable()
    {
        if (PortableByArgument || IsPortableBuild) return true;
        return ExeDirectory is { } directory && File.Exists(Path.Combine(directory, PortableMarkerName));
    }

    /// <summary>지금 실행 중인 exe가 있는 폴더(포터블 폴더).</summary>
    public static string? ExeDirectory =>
        Environment.ProcessPath is { } exe && Path.GetDirectoryName(exe) is { } directory && IsUsableBase(directory)
            ? directory : null;

    /// <summary>
    /// 포터블 데이터 폴더: exe 옆 Slick-data. 그 폴더에 쓸 수 없으면(읽기 전용 USB·Program Files 등)
    /// 임시 폴더 아래 exe 위치별 폴더를 대신 써요(<see cref="PortableDataFallback"/>).
    /// </summary>
    public static string PortableDataDirectory => PortableRootValue.Value.Root;

    /// <summary>exe 옆 Slick-data에 쓸 수 없어 임시 폴더를 쓰는 중이면 true.</summary>
    public static bool PortableDataFallback => IsPortable && PortableRootValue.Value.Fallback;

    private static (string Root, bool Fallback) ResolvePortableRoot()
    {
        string? directory = ExeDirectory;
        if (directory is not null)
        {
            string candidate = Path.Combine(directory, PortableDataName);
            if (CanWriteDirectory(candidate)) return (candidate, false);
        }
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((directory ?? "").ToUpperInvariant())))[..16];
        return (Path.Combine(Path.GetTempPath(), "Slick-portable", key), true);
    }

    private static bool CanWriteDirectory(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            string probe = Path.Combine(directory, $".slick-{Guid.NewGuid():N}.tmp");
            using var file = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>%LOCALAPPDATA%\Programs\Slick</summary>
    public static string? InstallDirectory => LocalAppData is { } local ? Path.Combine(local, "Programs", AppName) : null;
    /// <summary>%LOCALAPPDATA%\Programs\Slick\Slick.exe</summary>
    public static string? InstalledExe => InstallDirectory is { } dir ? Path.Combine(dir, ExeName) : null;
    /// <summary>%APPDATA%\Slick (settings.json). 포터블이면 Slick-data.</summary>
    public static string? SettingsDirectory => IsPortable ? PortableDataDirectory
        : RoamingAppData is { } roaming ? Path.Combine(roaming, AppName) : null;
    /// <summary>%LOCALAPPDATA%\Slick (WebView2, updates, install-source.txt). 포터블이면 Slick-data.</summary>
    public static string? DataDirectory => IsPortable ? PortableDataDirectory
        : LocalAppData is { } local ? Path.Combine(local, AppName) : null;
    /// <summary>웹 슬라이드 창의 WebView2 데이터(로그인 정보).</summary>
    public static string? WebView2Directory => DataDirectory is { } data ? Path.Combine(data, "WebView2") : null;

    /// <summary>
    /// 업데이트 작업 폴더. 설치본·내려받은 exe는 %LOCALAPPDATA%\Slick\updates\&lt;exe 경로 해시&gt;,
    /// 포터블은 Slick-data\updates(USB 드라이브 문자가 바뀌어도 같은 폴더).
    /// </summary>
    public static string? UpdatesDirectory(string exePath)
    {
        if (DataDirectory is not { } data) return null;
        if (IsPortable) return Path.Combine(data, "updates");
        string pathKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(exePath.ToUpperInvariant())));
        return Path.Combine(data, "updates", pathKey);
    }

    /// <summary>
    /// 임시 파일 위치(지우기 스크립트). 지우기 스크립트는 자신이 지우는 폴더 밖에 있어야 해서 설치본은 %TEMP%를 써요.
    /// 포터블은 지우기를 하지 않지만 혹시 쓰더라도 Slick-data\temp에 둬요.
    /// </summary>
    public static string TempDirectory => IsPortable ? Path.Combine(PortableDataDirectory, "temp") : Path.GetTempPath();
    /// <summary>설치본이 처음 실행될 때 받은 «내려받은 원본» 경로를 적어 두는 파일.</summary>
    public static string? InstallRecord => DataDirectory is { } data ? Path.Combine(data, "install-source.txt") : null;
    /// <summary>%APPDATA%\Microsoft\Windows\Start Menu\Programs\Slick.lnk</summary>
    public static string? StartMenuShortcut =>
        Folder(Environment.SpecialFolder.Programs) is { } programs ? Path.Combine(programs, AppName + ".lnk") : null;
    /// <summary>바탕화면\Slick.lnk (Slick이 만들지는 않지만 Slick을 가리키면 지워요)</summary>
    public static string? DesktopShortcut =>
        Folder(Environment.SpecialFolder.DesktopDirectory) is { } desktop ? Path.Combine(desktop, AppName + ".lnk") : null;

    /// <summary>
    /// 단일 파일 exe가 네이티브 DLL을 풀어 두는 폴더(앱 이름 폴더 전체, 안에 버전별 해시 폴더가 있어요).
    /// 기본은 %TEMP%\.net\Slick, DOTNET_BUNDLE_EXTRACT_BASE_DIR가 있으면 그 아래예요.
    /// 실제로 불러온 DLL 위치도 확인해서 같은 규칙에 맞으면 더해요.
    /// </summary>
    public static IReadOnlyList<string> BundleExtractDirectories()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AppName };
        if (Environment.ProcessPath is { } exe &&
            Path.GetFileNameWithoutExtension(exe) is { } name &&
            name.StartsWith(AppName, StringComparison.OrdinalIgnoreCase))
            names.Add(name);

        var bases = new List<string>();
        string? custom = Environment.GetEnvironmentVariable("DOTNET_BUNDLE_EXTRACT_BASE_DIR");
        if (IsUsableBase(custom)) bases.Add(Path.GetFullPath(custom!));
        // .NET 런타임이 정하는 위치라 TempDirectory(Slick이 쓰는 임시 위치)가 아니라 진짜 %TEMP%를 봐요.
        // 포터블 빌드는 네이티브 DLL을 exe 옆에 두어 여기에 풀지 않아요.
        string temp = Path.GetTempPath();
        if (IsUsableBase(temp)) bases.Add(Path.Combine(temp, ".net"));

        var result = new List<string>();
        foreach (string root in bases)
            foreach (string appName in names)
                AddUnique(result, Path.Combine(root, appName));

        // 실제로 불러온 네이티브 DLL: <base>\<앱 이름>\<해시>\wpfgfx_cor3.dll
        try
        {
            string exeDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            using var self = Process.GetCurrentProcess();
            foreach (ProcessModule module in self.Modules)
            {
                string? file = module.FileName;
                if (string.IsNullOrEmpty(file) || !NativeBundleFiles.Contains(Path.GetFileName(file))) continue;
                string? hashDirectory = Path.GetDirectoryName(file);
                string? appDirectory = hashDirectory is null ? null : Path.GetDirectoryName(hashDirectory);
                string? baseDirectory = appDirectory is null ? null : Path.GetDirectoryName(appDirectory);
                if (hashDirectory is null || appDirectory is null || baseDirectory is null) continue;
                if (string.Equals(hashDirectory, exeDirectory, StringComparison.OrdinalIgnoreCase)) continue;
                bool knownBase = bases.Any(b => string.Equals(Path.TrimEndingDirectorySeparator(b), baseDirectory,
                    StringComparison.OrdinalIgnoreCase));
                if (knownBase && names.Contains(Path.GetFileName(appDirectory)))
                    AddUnique(result, appDirectory);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // 모듈 목록을 못 읽으면 기본 규칙 경로만 써요.
        }
        return result;
    }

    private static readonly HashSet<string> NativeBundleFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "wpfgfx_cor3.dll", "PresentationNative_cor3.dll", "D3DCompiler_47_cor3.dll",
        "PenImc_cor3.dll", "vcruntime140_cor3.dll", "WebView2Loader.dll"
    };

    private static void AddUnique(List<string> list, string path)
    {
        if (!list.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)))
            list.Add(path);
    }

    /// <summary>Run 값 같은 명령줄에서 exe 경로만 꺼내요(따옴표로 감싼 경로 또는 첫 칸).</summary>
    public static string? ExePathFromCommand(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"'))
        {
            int end = command.IndexOf('"', 1);
            return end > 1 ? command[1..end] : null;
        }
        int space = command.IndexOf(' ');
        return space > 0 ? command[..space] : command;
    }

    public static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// 지워도 되는 경로인지 봐요: 완전한 경로, 드라이브·루트·네트워크 장치 경로가 아님, 깊이 3 이상,
    /// 마지막 이름이 Slick으로 시작(또는 Slick exe 옆 WebView2 폴더). 하나라도 아니면 거부해요.
    /// </summary>
    public static bool IsSafeToDelete(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
        string full;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.StartsWith(@"\\.\", StringComparison.Ordinal))
            return false;
        string? root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root) || full.Length <= Path.TrimEndingDirectorySeparator(root).Length) return false;
        int depth = full[root.Length..].Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries).Length;
        if (depth < 3) return false;

        string name = Path.GetFileName(full);
        if (name.StartsWith(AppName, StringComparison.OrdinalIgnoreCase)) return true;
        // 이름을 바꾼 exe 옆 WebView2 폴더(예: «슬릭.exe.WebView2»): WebView2가 만든 폴더일 때만.
        return name.EndsWith(".exe" + WebView2Suffix, StringComparison.OrdinalIgnoreCase) &&
               Directory.Exists(Path.Combine(full, "EBWebView"));
    }

    /// <summary>제품 정보가 Slick(SsamFlow)인 exe인지 봐요. 다른 프로그램을 멈추거나 지우지 않게 해요.</summary>
    public static bool IsSlickExecutable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            // 1.1.0까지는 csproj에 Company가 없어 SDK 기본값(Authors = SsamFlow)이 들어가요.
            // 기본값 규칙이 다를 때를 대비해 어셈블리 이름(Slick)도 받아요.
            return string.Equals(info.ProductName, AppName, StringComparison.Ordinal) &&
                   (string.Equals(info.CompanyName, Publisher, StringComparison.Ordinal) ||
                    string.Equals(info.CompanyName, AppName, StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is FileNotFoundException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static Version? ReadFileVersion(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var info = FileVersionInfo.GetVersionInfo(path);
            return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
        }
        catch (Exception ex) when (ex is FileNotFoundException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>
/// 한 번에 하나만 실행하는 잠금과 실행 중인 Slick에 보내는 신호(설정 열기·끝내기).
/// </summary>
internal static class SingleInstance
{
    public const string MutexName = "SsamFlow_Slick_SingleInstance";
    public const string ShowEventName = "SsamFlow_Slick_Show";
    public const string QuitEventName = "SsamFlow_Slick_Quit";

    public static bool IsRunning()
    {
        if (!Mutex.TryOpenExisting(MutexName, out Mutex? mutex)) return false;
        mutex.Dispose();
        return true;
    }

    /// <summary>실행 중인 Slick이 신호를 받을 수 있으면(1.2 이상) 보내고 true.</summary>
    public static bool Signal(string name)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name, out EventWaitHandle? handle)) return false;
            using (handle) handle.Set();
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            return false;
        }
    }

    /// <summary>
    /// 이 프로세스가 아닌 Slick 프로세스(이름이 Slick으로 시작하고 제품 정보가 Slick인 것)를 모두 찾아요.
    /// 경로가 달라도(내려받은 폴더·USB) 찾아요.
    /// </summary>
    public static List<Process> OtherSlickProcesses()
    {
        int self = Environment.ProcessId;
        var found = new List<Process>();
        foreach (Process process in Process.GetProcesses())
        {
            bool keep = false;
            try
            {
                if (process.Id != self && process.ProcessName.StartsWith(InstallPaths.AppName, StringComparison.OrdinalIgnoreCase))
                    keep = InstallPaths.IsSlickExecutable(process.MainModule?.FileName);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
            {
                keep = false;
            }
            if (keep) found.Add(process);
            else process.Dispose();
        }
        return found;
    }

    /// <summary>
    /// 실행 중인 다른 Slick을 끝내요: 끝내기 신호 → 기다림 → 그래도 남으면 강제 종료(하위 프로세스 포함).
    /// 모두 끝났으면 true.
    /// </summary>
    public static bool StopOthers(TimeSpan grace)
    {
        List<Process> others = OtherSlickProcesses();
        try
        {
            if (others.Count == 0 && !IsRunning()) return true;
            Signal(QuitEventName);
            var deadline = DateTime.UtcNow + grace;
            foreach (Process process in others)
            {
                int left = (int)Math.Max(0, (deadline - DateTime.UtcNow).TotalMilliseconds);
                try
                {
                    if (!process.WaitForExit(left))
                    {
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit(5000);
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    // 이미 끝났거나 접근할 수 없어요.
                }
            }
            // 프로세스 정보를 못 읽은 Slick이 있어도 잠금이 풀릴 때까지 조금 더 기다려요.
            var last = deadline + TimeSpan.FromSeconds(2);
            while (IsRunning() && DateTime.UtcNow < last)
                Thread.Sleep(100);
            return !IsRunning();
        }
        finally
        {
            foreach (Process process in others) process.Dispose();
        }
    }
}
