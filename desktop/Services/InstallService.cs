using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using Slick.Native;

namespace Slick.Services;

/// <summary>
/// 관리자 권한 없이 사용자 폴더에 설치해요(%LOCALAPPDATA%\Programs\Slick).
/// 내려받은 exe를 실행하면 설치 위치로 복사하고 설치본을 실행한 뒤 스스로 끝나요.
/// </summary>
internal static class InstallService
{
    public const string InstalledFromArgument = "--installed-from";
    public const string MinimizedArgument = "--minimized";

    public static bool HasArgument(IEnumerable<string> args, string name) =>
        args.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));

    public static bool IsQuietLaunch(IEnumerable<string> args) =>
        HasArgument(args, MinimizedArgument) || HasArgument(args, StartupService.AutostartArgument);

    public static string? ArgumentValue(IReadOnlyList<string> args, string name)
    {
        for (int i = 0; i < args.Count - 1; i++)
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }

    public static bool IsInstalledCopy(string? exePath) => InstallPaths.SamePath(exePath, InstallPaths.InstalledExe);

    /// <summary>포터블 폴더(지금 exe가 있는 폴더)를 파일 탐색기로 열어요. 열었으면 true.</summary>
    public static bool OpenPortableFolder()
    {
        if (InstallPaths.ExeDirectory is not { } folder) return false;
        try
        {
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            var info = new ProcessStartInfo(explorer) { UseShellExecute = false };
            info.ArgumentList.Add(folder);
            using Process? process = Process.Start(info);
            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// 설치 위치 밖에서 실행됐으면 설치본으로 넘겨요. 넘겼으면 true(이 프로세스는 끝내야 해요).
    /// 설치하지 못하면 false를 돌려주고 지금 위치에서 그대로 실행해요.
    /// </summary>
    public static bool TryHandOff(IReadOnlyList<string> args)
    {
        string? exe = Environment.ProcessPath;
        string? target = InstallPaths.InstalledExe;
        string? directory = InstallPaths.InstallDirectory;
        if (exe is null || target is null || directory is null) return false;
        // 포터블(exe 옆 portable.txt·--portable·포터블 빌드)은 설치하지 않고 이 폴더에서 실행해요.
        if (IsInstalledCopy(exe) || InstallPaths.IsPortable) return false;

        try
        {
            bool quiet = IsQuietLaunch(args);
            Version current = UpdateService.CurrentVersion;
            Version? installed = File.Exists(target) ? InstallPaths.ReadFileVersion(target) : null;
            bool copy = installed is null || current > installed ||
                        (current == installed && new FileInfo(target).Length != new FileInfo(exe).Length);

            if (!copy && SingleInstance.IsRunning())
            {
                // 같은 버전(또는 더 새 버전)이 이미 실행 중이면 그 Slick의 설정 창을 열어요.
                if (!quiet && !SingleInstance.Signal(SingleInstance.ShowEventName))
                    return false; // 신호를 못 받는 예전 버전: 지금처럼 «이미 실행 중» 안내로 가요.
                return true;
            }

            if (copy)
            {
                // 실행 중인 Slick(설치본이나 예전 버전)을 끝내야 파일을 바꿀 수 있어요.
                if (!SingleInstance.StopOthers(TimeSpan.FromSeconds(5))) return false;
                CopyWithoutZone(exe, directory, target);
            }

            // 원본 경로는 늘 넘겨요(제거할 때 그 옆 WebView2·.old를 지우려고). 알림 창은 --minimized면 띄우지 않아요.
            var info = new ProcessStartInfo(target) { UseShellExecute = false, WorkingDirectory = directory };
            info.ArgumentList.Add(InstalledFromArgument);
            info.ArgumentList.Add(exe);
            if (HasArgument(args, MinimizedArgument)) info.ArgumentList.Add(MinimizedArgument);
            if (HasArgument(args, StartupService.AutostartArgument)) info.ArgumentList.Add(StartupService.AutostartArgument);
            // 예전 업데이트 스크립트가 넘긴 값은 설치본에 물려주지 않아요.
            info.Environment.Remove("SLICK_UPDATE_PID");
            info.Environment.Remove("SLICK_UPDATE_EXE");
            info.Environment.Remove("SLICK_UPDATE_HASH");
            info.Environment.Remove("SLICK_UPDATE_VERSION");
            using Process? started = Process.Start(info);
            if (started is null) return false;
            WaitForUpdaterCheck(exe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
                                       or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// 설치하지 않고 쓰던 Slick(1.1.0 포함)의 자동 업데이트 스크립트는 새 exe를 띄운 뒤 3초 안에 끝나면
    /// «실패»로 보고 이전 버전으로 되돌려요(replace.ps1). 그 스크립트가 띄운 경우(SLICK_UPDATE_* 환경 변수)에는
    /// 시작한 지 5초가 될 때까지 기다렸다 끝나고, 업데이트가 남긴 이전 exe(.old)를 지워요.
    /// </summary>
    private static void WaitForUpdaterCheck(string exe)
    {
        if (Environment.GetEnvironmentVariable("SLICK_UPDATE_PID") is null &&
            Environment.GetEnvironmentVariable("SLICK_UPDATE_EXE") is null) return;
        try
        {
            using Process self = Process.GetCurrentProcess();
            TimeSpan age = DateTime.Now - self.StartTime;
            TimeSpan wait = TimeSpan.FromSeconds(5) - age;
            if (wait > TimeSpan.Zero) Thread.Sleep(wait);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            Thread.Sleep(TimeSpan.FromSeconds(5));
        }

        string backup = exe + ".old";
        if (!InstallPaths.IsSlickExecutable(backup)) return;
        for (int attempt = 0; attempt < 10 && File.Exists(backup); attempt++)
        {
            try
            {
                File.SetAttributes(backup, FileAttributes.Normal);
                File.Delete(backup);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(300);
            }
        }
    }

    /// <summary>
    /// 스트림으로 복사해요. File.Copy는 «인터넷에서 받은 파일» 표시(Zone.Identifier)까지 옮겨서
    /// 시작 메뉴로 열 때마다 보안 경고가 뜰 수 있어요.
    /// </summary>
    private static void CopyWithoutZone(string source, string directory, string target)
    {
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $"{InstallPaths.ExeName}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
            }
            // 막 끝난 프로세스나 백신 검사가 잠깐 파일을 잡고 있을 수 있어 몇 번 다시 시도해요.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(temporary, target, overwrite: true);
                    break;
                }
                catch (Exception ex) when (attempt < 10 && ex is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(200);
                }
            }
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// 설치본이 시작할 때 불러요(한 번에 하나만 실행 중일 때). 제거 등록이 없거나 버전이 바뀌었으면 고쳐 쓰고,
    /// 처음 설치면 시작 메뉴 바로가기를 만들어요.
    /// </summary>
    public static void RefreshRegistration(bool freshInstall)
    {
        string? exe = Environment.ProcessPath;
        string? directory = InstallPaths.InstallDirectory;
        if (InstallPaths.IsPortable || !IsInstalledCopy(exe) || exe is null || directory is null) return;

        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(InstallPaths.UninstallKeyPath, writable: true);
            string version = UpdateService.CurrentVersion.ToString();
            bool registered = key.GetValue("DisplayVersion") is string;
            bool sameVersion = key.GetValue("DisplayVersion") as string == version;
            if (registered && sameVersion && !freshInstall) return;

            key.SetValue("DisplayName", InstallPaths.AppName, RegistryValueKind.String);
            key.SetValue("DisplayVersion", version, RegistryValueKind.String);
            key.SetValue("Publisher", InstallPaths.Publisher, RegistryValueKind.String);
            key.SetValue("DisplayIcon", $"{exe},0", RegistryValueKind.String);
            key.SetValue("InstallLocation", directory, RegistryValueKind.String);
            if (key.GetValue("InstallDate") is not string)
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"), RegistryValueKind.String);
            key.SetValue("EstimatedSize", EstimatedSizeKb(directory), RegistryValueKind.DWord);
            key.SetValue("UninstallString", $"\"{exe}\" --uninstall", RegistryValueKind.String);
            key.SetValue("QuietUninstallString", $"\"{exe}\" --uninstall --quiet", RegistryValueKind.String);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            key.SetValue("URLInfoAbout", "https://slick.ssamflow.com", RegistryValueKind.String);
            key.SetValue("HelpLink", "https://github.com/SsamFlow/Slick", RegistryValueKind.String);

            if ((!registered || freshInstall) && InstallPaths.StartMenuShortcut is { } shortcut)
                ShellLink.Create(shortcut, exe, "", "프리젠터 키로 발표 화면을 넘겨요", InstallPaths.AppUserModelId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                       or System.Runtime.InteropServices.COMException)
        {
            // 등록하지 못해도 앱은 그대로 써요. 다음 실행 때 다시 시도해요.
        }
    }

    private static int EstimatedSizeKb(string directory)
    {
        try
        {
            long bytes = new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
            return (int)Math.Min(int.MaxValue, (bytes + 1023) / 1024);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>설치본에 넘겨준 «내려받은 원본» 경로를 적어 둬요(제거할 때 그 옆 WebView2 폴더도 지우려고).</summary>
    /// 파일 형식: 첫 줄 원본 경로, 둘째 줄 «shown»(설치 알림 창을 띄웠음).
    /// 같은 원본이면 알림을 띄웠는지는 그대로 둬요.
    public static void RememberSource(string? source)
    {
        if (InstallPaths.InstallRecord is not { } record || string.IsNullOrWhiteSpace(source) ||
            !Path.IsPathFullyQualified(source) || IsInstalledCopy(source)) return;
        if (InstallPaths.SamePath(RecordedSource(), source)) return;
        WriteRecord(record, source, shown: false);
    }

    private static void WriteRecord(string record, string source, bool shown)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(record)!);
            File.WriteAllLines(record, shown ? new[] { source, "shown" } : new[] { source });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string[] ReadRecord()
    {
        try
        {
            if (InstallPaths.InstallRecord is { } record && File.Exists(record))
                return File.ReadAllLines(record);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return [];
    }

    public static string? RecordedSource()
    {
        string[] lines = ReadRecord();
        string value = lines.Length > 0 ? lines[0].Trim() : "";
        return value.Length > 0 && Path.IsPathFullyQualified(value) ? value : null;
    }

    /// <summary>
    /// 아직 설치 알림을 띄우지 않았고 원본 파일이 남아 있으면 그 경로. 자동 업데이트·로그인 시작으로
    /// 설치됐을 때(--minimized)는 다음에 직접 열 때 알려 줘요.
    /// </summary>
    public static string? PendingNoticeSource()
    {
        string[] lines = ReadRecord();
        string? source = RecordedSource();
        bool shown = lines.Length > 1 && lines[1].Trim() == "shown";
        return !shown && source is not null && File.Exists(source) ? source : null;
    }

    public static void MarkNoticeShown()
    {
        if (InstallPaths.InstallRecord is { } record && RecordedSource() is { } source)
            WriteRecord(record, source, shown: true);
    }

    /// <summary>
    /// 내려받은 원본 Slick.exe와 그 옆 WebView2 폴더(1.1.0이 만든 것)를 지워요.
    /// 원본 프로세스가 끝날 때까지 몇 번 다시 시도해요. Slick exe가 아니면 지우지 않아요.
    /// </summary>
    public static async Task<bool> DeleteOriginalAsync(string source)
    {
        if (!Path.IsPathFullyQualified(source) || IsInstalledCopy(source) ||
            !string.Equals(Path.GetExtension(source), ".exe", StringComparison.OrdinalIgnoreCase))
            return false;
        if (File.Exists(source) && !InstallPaths.IsSlickExecutable(source)) return false;

        for (int attempt = 0; attempt < 20 && File.Exists(source); attempt++)
        {
            try
            {
                File.SetAttributes(source, FileAttributes.Normal);
                File.Delete(source);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(250);
            }
        }

        string webView = source + InstallPaths.WebView2Suffix;
        if (Directory.Exists(webView) && InstallPaths.IsSafeToDelete(webView) &&
            Directory.Exists(Path.Combine(webView, "EBWebView")))
        {
            for (int attempt = 0; attempt < 10 && Directory.Exists(webView); attempt++)
            {
                if (!UninstallService.DeleteDirectory(webView)) await Task.Delay(300);
            }
        }
        return !File.Exists(source);
    }
}
