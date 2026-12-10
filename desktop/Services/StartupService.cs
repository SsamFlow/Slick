using Microsoft.Win32;

namespace Slick.Services;

public static class StartupService
{
    internal const string AutostartArgument = "--autostart";
    private const string RunKeyPath = InstallPaths.RunKeyPath;
    private const string AppName = InstallPaths.RunValueName;

    /// <summary>
    /// 켜면 지금 실행 중인 exe(설치본) 경로로 적어요. 예전에 내려받은 폴더 경로가 적혀 있었으면
    /// 시작할 때마다 이 함수가 불려서 설치본 경로로 바뀌어요.
    /// 포터블이면 레지스트리에 쓰지 않고, Run 값이 이 exe를 가리키면 지우기만 해요(설정 파일 값은 무시).
    /// </summary>
    public static void SetEnabled(bool enabled)
    {
        if (InstallPaths.IsPortable)
        {
            RemoveIfThisExe();
            return;
        }

        using RegistryKey? key = enabled
            ? Registry.CurrentUser.CreateSubKey(RunKeyPath)
            : Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        if (key is null) return;

        if (enabled)
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return;
            string command = $"\"{exePath}\" {AutostartArgument}";
            if (!string.Equals(key.GetValue(AppName) as string, command, StringComparison.OrdinalIgnoreCase))
                key.SetValue(AppName, command);
        }
        else
        {
            key.DeleteValue(AppName, throwOnMissingValue: false);
        }
    }

    /// <summary>포터블: 예전에 이 exe로 «Windows 시작 시 실행»을 켜 둔 Run 값만 지워요(다른 Slick 것은 두어요).</summary>
    private static void RemoveIfThisExe()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            if (key?.GetValue(AppName) is not string command ||
                !InstallPaths.SamePath(InstallPaths.ExePathFromCommand(command), Environment.ProcessPath))
                return;
            using RegistryKey? writable = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            writable?.DeleteValue(AppName, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // 못 지워도 앱은 그대로 써요.
        }
    }

    public static bool IsEnabled()
    {
        if (InstallPaths.IsPortable) return false;
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(AppName) is not null;
    }
}
