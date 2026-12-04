using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;
using Slick.Native;

namespace Slick.Services;

/// <summary>
/// Slick 지우기. 설정 창 «Slick 지우기»와 «Slick.exe --uninstall»이 같은 코드를 써요.
/// 지울 것은 모두 <see cref="BuildPlan"/> 한곳에 적어요. 새로 무언가를 쓰게 되면 여기에도 더해 주세요.
/// </summary>
internal static class UninstallService
{
    /// <summary>지울 목록. 레지스트리 값·키, 파일, 폴더, 그리고 Explorer 흔적을 찾을 때 쓰는 exe 경로.</summary>
    public sealed record Plan(
        IReadOnlyList<(string Key, string Value)> RegistryValues,
        IReadOnlyList<string> RegistryKeys,
        IReadOnlyList<string> Files,
        IReadOnlyList<string> Directories,
        IReadOnlyList<string> KnownExePaths);

    private const string MuiCacheKey = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";
    private const string CompatibilityStoreKey = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store";
    private const string NotifyIconSettingsKey = @"Control Panel\NotifyIconSettings";
    private const string FeatureUsageKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FeatureUsage";
    private static readonly string[] FeatureUsageGroups =
        ["AppSwitched", "ShowJumpView", "AppBadgeUpdated", "AppLaunch", "TrayButtonClicked"];

    /// <summary>
    /// 지울 것 전부.
    ///  1) HKCU Run의 Slick 값  2) HKCU Uninstall\Slick 키  3) 시작 메뉴 Slick.lnk, Slick을 가리키는 바탕화면 Slick.lnk
    ///  4) %APPDATA%\Slick  5) %LOCALAPPDATA%\Slick  6) %LOCALAPPDATA%\Programs\Slick
    ///  7) 단일 파일 압축 해제 폴더(%TEMP%\.net\Slick 등)  8) Slick exe 옆 «exe이름.WebView2»(1.1.0)
    ///  9) 이 exe 옆 업데이트 임시 파일(Slick.exe.old, Slick.exe.*.tmp)
    /// 10) Explorer가 Slick exe 경로로 남긴 값(MuiCache, 호환성 도우미, 알림 영역 아이콘 설정, 기능 사용 기록)
    /// </summary>
    public static Plan BuildPlan()
    {
        var exes = KnownExePaths();
        var files = new List<string>();
        var directories = new List<string>();

        // 3) 바로가기
        if (InstallPaths.StartMenuShortcut is { } startMenu) files.Add(startMenu);
        if (InstallPaths.DesktopShortcut is { } desktop && File.Exists(desktop))
        {
            string? target = ShellLink.ReadTarget(desktop);
            if (target is not null && (exes.Any(e => InstallPaths.SamePath(e, target)) ||
                                       string.Equals(Path.GetFileName(target), InstallPaths.ExeName, StringComparison.OrdinalIgnoreCase)))
                files.Add(desktop);
        }

        // 4) 5) 6) 설정, 데이터(WebView2·updates·install-source.txt), 프로그램 폴더
        if (InstallPaths.SettingsDirectory is { } settings) directories.Add(settings);
        if (InstallPaths.DataDirectory is { } data) directories.Add(data);
        if (InstallPaths.InstallDirectory is { } install) directories.Add(install);

        // 7) 압축 해제 폴더
        directories.AddRange(InstallPaths.BundleExtractDirectories());

        // 8) 1.1.0이 exe 옆에 만든 WebView2 폴더(로그인 쿠키가 들어 있어요)
        // 9) 설치하지 않고 쓰던 exe 옆 업데이트 파일: 이전 버전(.old), 바꾸던 임시 파일(.<32자>.tmp)
        //    exe 자체는 사용자가 내려받은 파일이라 두어요.
        foreach (string exe in exes)
        {
            string webView = exe + InstallPaths.WebView2Suffix;
            if (Directory.Exists(Path.Combine(webView, "EBWebView"))) directories.Add(webView);
            if (InstallService.IsInstalledCopy(exe) || Path.GetDirectoryName(exe) is not { } folder ||
                !Directory.Exists(folder)) continue;
            string backup = exe + ".old";
            if (InstallPaths.IsSlickExecutable(backup)) files.Add(backup);
            string name = Path.GetFileName(exe);
            try
            {
                foreach (string temporary in Directory.EnumerateFiles(folder, name + ".*.tmp"))
                    if (Path.GetFileName(temporary).Length == name.Length + 1 + 32 + 4) files.Add(temporary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        return new Plan(
            RegistryValues: [(InstallPaths.RunKeyPath, InstallPaths.RunValueName)],
            RegistryKeys: [InstallPaths.UninstallKeyPath],
            Files: files.Where(InstallPaths.IsSafeToDelete).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            Directories: directories.Where(InstallPaths.IsSafeToDelete).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            KnownExePaths: exes);
    }

    /// <summary>지금 exe, 설치본, 기억해 둔 원본, Run 값이 가리키던 exe(제품 정보가 Slick인 것만).</summary>
    private static List<string> KnownExePaths()
    {
        var list = new List<string>();
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
                !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return;
            if (!list.Any(p => InstallPaths.SamePath(p, path))) list.Add(path);
        }
        Add(Environment.ProcessPath);
        Add(InstallPaths.InstalledExe);
        Add(InstallService.RecordedSource());
        try
        {
            using RegistryKey? run = Registry.CurrentUser.OpenSubKey(InstallPaths.RunKeyPath, writable: false);
            if (run?.GetValue(InstallPaths.RunValueName) is string command && InstallPaths.ExePathFromCommand(command) is { } runExe &&
                (InstallPaths.IsSlickExecutable(runExe) || !File.Exists(runExe)))
                Add(runExe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return list;
    }

    /// <summary>
    /// 지우기 전체 흐름. 호출하기 전에 이 프로세스의 트레이·창·WebView2를 먼저 닫아 두세요(설정 파일을 다시 쓰지 않게).
    /// 지울 수 있는 것은 바로 지우고, 실행 중이라 못 지우는 것은 이 프로세스가 끝난 뒤 숨은 스크립트가 지워요.
    /// </summary>
    public static async Task<bool> ExecuteAsync()
    {
        // 포터블은 «폴더를 지우면 깨끗이 지워져요» 안내만 해요. 여기 목록은 설치본 위치(%APPDATA% 등)라
        // 같은 PC에 설치한 Slick까지 지울 수 있어요.
        if (InstallPaths.IsPortable) return false;
        Plan plan = BuildPlan(); // 원본 경로 기록 등을 지우기 전에 목록을 만들어요.
        await Task.Run(StopEverything);
        RemoveRegistry(plan);
        foreach (string file in plan.Files) DeleteFile(file);
        // 압축 해제 폴더와 지금 exe가 있는 폴더는 이 프로세스가 아직 쓰고 있어요(아직 안 불러온 DLL이 지워지면
        // 남은 1~2초 동안 문제가 생길 수 있어요). 이 둘은 끝난 뒤 스크립트만 지워요.
        var deferred = new HashSet<string>(InstallPaths.BundleExtractDirectories(), StringComparer.OrdinalIgnoreCase);
        if (Path.GetDirectoryName(Environment.ProcessPath ?? "") is { Length: > 0 } running) deferred.Add(running);
        foreach (string directory in plan.Directories)
            if (!deferred.Contains(directory)) DeleteDirectory(directory);
        // 실행 중인 exe·불러온 DLL·남은 것은 이 프로세스가 끝난 뒤 지워요. 목록 전체를 넘겨도 이미 지운 것은 건너뛰어요.
        return StartCleanup(plan);
    }

    /// <summary>다른 Slick과 그 WebView2 하위 프로세스를 끝내요(우리 것만).</summary>
    private static void StopEverything()
    {
        List<Process> others = SingleInstance.OtherSlickProcesses();
        var roots = others.Select(p => p.Id).Append(Environment.ProcessId).ToList();
        foreach (Process process in others) process.Dispose();
        List<int> webViews = ProcessTree.Descendants(roots, "msedgewebview2.exe");

        SingleInstance.StopOthers(TimeSpan.FromSeconds(5));

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        foreach (int id in webViews)
        {
            try
            {
                using Process process = Process.GetProcessById(id);
                if (!string.Equals(process.ProcessName, "msedgewebview2", StringComparison.OrdinalIgnoreCase)) continue;
                int left = (int)Math.Max(0, (deadline - DateTime.UtcNow).TotalMilliseconds);
                if (!process.WaitForExit(left))
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(3000);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException
                                           or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                // 이미 끝났어요.
            }
        }
    }

    private static void RemoveRegistry(Plan plan)
    {
        foreach (var (keyPath, valueName) in plan.RegistryValues)
            Try(() =>
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
                key?.DeleteValue(valueName, throwOnMissingValue: false);
            });
        foreach (string keyPath in plan.RegistryKeys)
            Try(() => Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false));

        // 10) Explorer가 exe 경로로 남긴 값. 경로가 정확히 Slick exe와 같은 것만 지워요.
        var exes = plan.KnownExePaths;
        bool IsOurs(string? value) =>
            value is not null && exes.Any(e => InstallPaths.SamePath(e, ExpandKnownFolder(value)));

        Try(() =>
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(MuiCacheKey, writable: true);
            if (key is null) return;
            foreach (string name in key.GetValueNames())
            {
                int dot = name.LastIndexOf('.');
                if (dot > 0 && IsOurs(name[..dot])) key.DeleteValue(name, throwOnMissingValue: false);
            }
        });
        Try(() =>
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(CompatibilityStoreKey, writable: true);
            if (key is null) return;
            foreach (string name in key.GetValueNames())
                if (IsOurs(name)) key.DeleteValue(name, throwOnMissingValue: false);
        });
        Try(() =>
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(NotifyIconSettingsKey, writable: true);
            if (key is null) return;
            foreach (string sub in key.GetSubKeyNames())
            {
                string? path;
                using (RegistryKey? icon = key.OpenSubKey(sub, writable: false))
                    path = icon?.GetValue("ExecutablePath") as string;
                if (IsOurs(path)) key.DeleteSubKeyTree(sub, throwOnMissingSubKey: false);
            }
        });
        foreach (string group in FeatureUsageGroups)
            Try(() =>
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey($@"{FeatureUsageKey}\{group}", writable: true);
                if (key is null) return;
                foreach (string name in key.GetValueNames())
                    if (string.Equals(name, InstallPaths.AppUserModelId, StringComparison.OrdinalIgnoreCase) || IsOurs(name))
                        key.DeleteValue(name, throwOnMissingValue: false);
            });
    }

    /// <summary>Explorer가 쓰는 «{알려진 폴더 GUID}\나머지» 경로를 실제 경로로 바꿔요.</summary>
    private static string ExpandKnownFolder(string value)
    {
        if (value.Length <= 38 || value[0] != '{' || value[37] != '}') return value;
        string? root = value.Substring(1, 36).ToUpperInvariant() switch
        {
            "F1B32785-6FBA-4FCF-9D55-7B8E7F157091" => InstallPaths.LocalAppData,
            "3EB685DB-65F9-4CF6-A03A-E3EF65729F3D" => InstallPaths.RoamingAppData,
            "B4BFCC3A-DB2C-424C-B029-7FE99A87C641" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "374DE290-123F-4565-9164-39C4925E467B" => Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            _ => null
        };
        return string.IsNullOrEmpty(root) ? value : root + value[38..];
    }

    private static void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                       or ArgumentException or InvalidOperationException)
        {
            // 하나를 못 지워도 나머지는 계속 지워요.
        }
    }

    private static void DeleteFile(string path)
    {
        if (!InstallPaths.IsSafeToDelete(path)) return;
        Try(() =>
        {
            if (!File.Exists(path)) return;
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        });
    }

    /// <summary>읽기 전용 표시를 풀고 폴더를 지워요. 링크(정션 등)는 따라가지 않아요. 다 지웠으면 true.</summary>
    public static bool DeleteDirectory(string path)
    {
        if (!InstallPaths.IsSafeToDelete(path)) return false;
        Try(() =>
        {
            if (!Directory.Exists(path)) return;
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            foreach (string file in Directory.EnumerateFiles(path, "*", options))
            {
                try
                {
                    if ((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(file, FileAttributes.Normal);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            Directory.Delete(path, recursive: true);
        });
        return !Directory.Exists(path);
    }

    /// <summary>
    /// 이 프로세스가 끝난 뒤 남은 것을 지우는 숨은 PowerShell 스크립트를 %TEMP%에 쓰고 실행해요.
    /// 경로는 환경 변수로 넘겨요(스크립트 파일은 ASCII만 써서 한글 사용자 이름에서도 깨지지 않게).
    /// 스크립트는 마지막에 자신을 지우고, 창을 띄우지 않아요.
    /// </summary>
    private static bool StartCleanup(Plan plan)
    {
        string systemRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        string temp = InstallPaths.TempDirectory;
        if (!Path.IsPathFullyQualified(temp) || !File.Exists(powershell)) return StartCmdCleanup(plan);

        string script = Path.Combine(temp, $"slick-uninstall-{Guid.NewGuid():N}.ps1");
        try
        {
            Directory.CreateDirectory(temp);
            File.WriteAllText(script, CleanupScript, Encoding.ASCII);
            var info = new ProcessStartInfo(powershell) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = systemRoot };
            foreach (string argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden",
                         "-ExecutionPolicy", "Bypass", "-File", script })
                info.ArgumentList.Add(argument);
            SetCleanupEnvironment(info, plan);
            using Process? process = Process.Start(info);
            if (process is not null) return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
                                       or InvalidOperationException)
        {
            // PowerShell을 쓸 수 없으면 cmd로 해요.
        }
        Try(() => File.Delete(script));
        return StartCmdCleanup(plan);
    }

    private static void SetCleanupEnvironment(ProcessStartInfo info, Plan plan)
    {
        info.Environment["SLICK_UNINSTALL_PID"] = Environment.ProcessId.ToString();
        info.Environment["SLICK_UNINSTALL_FILES"] = string.Join('|', plan.Files);
        info.Environment["SLICK_UNINSTALL_DIRS"] = string.Join('|', plan.Directories);
        for (int i = 0; i < plan.Files.Count; i++) info.Environment[$"SLICK_F{i}"] = plan.Files[i];
        for (int i = 0; i < plan.Directories.Count; i++) info.Environment[$"SLICK_D{i}"] = plan.Directories[i];
    }

    /// <summary>PowerShell이 막힌 PC용: 몇 초 기다린 뒤 rd/del을 두 번 해요. 파일을 남기지 않아요.</summary>
    private static bool StartCmdCleanup(Plan plan)
    {
        string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var steps = new StringBuilder("ping -n 6 127.0.0.1 >nul");
        for (int round = 0; round < 2; round++)
        {
            if (round > 0) steps.Append(" & ping -n 4 127.0.0.1 >nul");
            for (int i = 0; i < plan.Files.Count; i++) steps.Append($" & del /f /q \"%SLICK_F{i}%\" 2>nul");
            for (int i = 0; i < plan.Directories.Count; i++) steps.Append($" & rd /s /q \"%SLICK_D{i}%\" 2>nul");
        }
        try
        {
            var info = new ProcessStartInfo(cmd)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Environment.SystemDirectory,
                Arguments = $"/d /c \"{steps}\""
            };
            SetCleanupEnvironment(info, plan);
            using Process? process = Process.Start(info);
            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    // ASCII만 써요. 폴더는 rd로 지워요(링크를 따라가지 않아요).
    private const string CleanupScript = """
        $ErrorActionPreference = 'SilentlyContinue'
        $id = 0
        if ($env:SLICK_UNINSTALL_PID -match '^\d+$') { $id = [int]$env:SLICK_UNINSTALL_PID }
        if ($id -gt 0) { Wait-Process -Id $id -Timeout 60 }
        $files = @($env:SLICK_UNINSTALL_FILES -split '\|' | Where-Object { $_ })
        $dirs = @($env:SLICK_UNINSTALL_DIRS -split '\|' | Where-Object { $_ })
        $cmd = Join-Path $env:SystemRoot 'System32\cmd.exe'
        for ($try = 0; $try -lt 20; $try++) {
            foreach ($f in $files) {
                if (Test-Path -LiteralPath $f -PathType Leaf) { Remove-Item -LiteralPath $f -Force }
            }
            foreach ($d in $dirs) {
                if (Test-Path -LiteralPath $d -PathType Container) { & $cmd /d /c rd /s /q "$d" 2>$null }
            }
            $left = @($files | Where-Object { Test-Path -LiteralPath $_ }) + @($dirs | Where-Object { Test-Path -LiteralPath $_ })
            if ($left.Count -eq 0) { break }
            Start-Sleep -Milliseconds 500
        }
        Remove-Item -LiteralPath $PSCommandPath -Force
        """;
}
