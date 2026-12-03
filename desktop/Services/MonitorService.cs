using System.Runtime.InteropServices;
using Microsoft.Win32;
using Slick.Models;
using Slick.Native;
using Rectangle = System.Drawing.Rectangle;

namespace Slick.Services;

/// <summary>연결된 모니터 하나. Number는 Screen.AllScreens 순서 + 1이고, 모든 화면(설정 그림·트레이·번호 보기)이 같은 번호를 써요.</summary>
public sealed record MonitorInfo(
    int Index,
    string DeviceName,
    string? DevicePath,
    string? FriendlyName,
    Rectangle Bounds,
    Rectangle WorkingArea,
    bool Primary)
{
    public int Number => Index + 1;
    public string Name => string.IsNullOrWhiteSpace(FriendlyName) ? $"모니터 {Number}" : FriendlyName!;
    public string Resolution => $"{Bounds.Width} × {Bounds.Height}";

    public MonitorIdentity ToIdentity() => new(DeviceName, DevicePath, FriendlyName,
        Bounds.Left, Bounds.Top, Bounds.Width, Bounds.Height);
}

/// <summary>
/// 설정에서 찾은 발표 모니터. Missing이면 저장한 모니터가 연결돼 있지 않아 Monitor(대신 쓰는 모니터)로 띄우는 중이에요.
/// </summary>
public sealed record MonitorTarget(IReadOnlyList<MonitorInfo> All, MonitorInfo? Monitor, bool Missing, MonitorIdentity? Saved)
{
    public string SavedName => Saved?.Name is { Length: > 0 } name ? name : "고른 모니터";
}

public static class MonitorService
{
    private static readonly object Gate = new();
    private static Dictionary<string, (string? Name, string? Path)>? _names;

    static MonitorService()
    {
        // 화면 구성이 바뀌면 친숙한 이름을 다시 읽어요.
        SystemEvents.DisplaySettingsChanged += (_, _) => Invalidate();
    }

    public static void Invalidate()
    {
        lock (Gate) _names = null;
    }

    /// <summary>렌더 모드 예시: 가운데 주 모니터, 왼쪽 프로젝터, 오른쪽 세로형.</summary>
    public static IReadOnlyList<MonitorInfo> Sample { get; } =
    [
        new(0, @"\\.\DISPLAY1", null, "DELL U2720Q", new Rectangle(0, 0, 2560, 1440), new Rectangle(0, 0, 2560, 1392), true),
        new(1, @"\\.\DISPLAY2", null, "EPSON PJ", new Rectangle(-1920, 240, 1920, 1080), new Rectangle(-1920, 240, 1920, 1032), false),
        new(2, @"\\.\DISPLAY3", null, "BenQ GW2480", new Rectangle(2560, -240, 1080, 1920), new Rectangle(2560, -240, 1080, 1872), false),
    ];

    public static IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        var names = GetNames();
        var result = new List<MonitorInfo>(screens.Length);
        for (int i = 0; i < screens.Length; i++)
        {
            var screen = screens[i];
            names.TryGetValue(screen.DeviceName, out var info);
            result.Add(new MonitorInfo(i, screen.DeviceName, info.Path, info.Name, screen.Bounds, screen.WorkingArea, screen.Primary));
        }
        return result;
    }

    /// <summary>
    /// 저장한 모니터 → (이전 설정 파일이면) 번호 → 주 모니터가 아닌 첫 모니터 → 주 모니터 순서로 찾아요.
    /// 대신 쓰는 모니터를 찾아도 설정은 바꾸지 않아요. 원래 모니터를 다시 꽂으면 그쪽으로 돌아가요.
    /// </summary>
    public static MonitorTarget Resolve(AppSettings settings, IReadOnlyList<MonitorInfo>? monitors = null)
    {
        var all = monitors ?? GetMonitors();
        MonitorIdentity? saved = settings.TargetMonitor;
        if (all.Count == 0)
            return new MonitorTarget(all, null, saved is not null, saved);

        if (saved is not null)
        {
            MonitorInfo? found = Match(saved, all);
            if (found is not null)
                return new MonitorTarget(all, found, false, saved);
        }

        MonitorInfo fallback = FallbackByIndex(settings.TargetMonitorIndex, all)
            ?? all.FirstOrDefault(monitor => !monitor.Primary)
            ?? all.FirstOrDefault(monitor => monitor.Primary)
            ?? all[0];
        return new MonitorTarget(all, fallback, saved is not null, saved);
    }

    private static MonitorInfo? Match(MonitorIdentity saved, IReadOnlyList<MonitorInfo> all)
    {
        // 1) 모니터 고유 경로: 케이블을 다른 단자에 꽂아도 같은 모니터를 찾아요.
        if (!string.IsNullOrEmpty(saved.DevicePath))
        {
            var byPath = all.FirstOrDefault(monitor =>
                string.Equals(monitor.DevicePath, saved.DevicePath, StringComparison.OrdinalIgnoreCase));
            if (byPath is not null) return byPath;
        }

        // 같은 이름·해상도가 하나뿐인 모니터(이름을 알 때만).
        MonitorInfo? byName = null;
        if (!string.IsNullOrEmpty(saved.Name))
        {
            var named = all.Where(monitor => monitor.FriendlyName == saved.Name &&
                monitor.Bounds.Width == saved.Width && monitor.Bounds.Height == saved.Height).ToArray();
            if (named.Length == 1) byName = named[0];
        }

        // 2) 같은 출력 단자(\\.\DISPLAYn). 교실마다 프로젝터가 달라도 같은 단자면 같은 자리로 봐요.
        //    다만 DISPLAYn 번호는 다시 꽂거나 절전 뒤 바뀔 수 있어서, 저장한 이름의 모니터가 다른 곳에
        //    따로 있으면 이름을 따라가요.
        var byDevice = all.FirstOrDefault(monitor =>
            string.Equals(monitor.DeviceName, saved.DeviceName, StringComparison.OrdinalIgnoreCase));
        if (byDevice is not null)
        {
            bool namesAgree = string.IsNullOrEmpty(saved.Name) || string.IsNullOrEmpty(byDevice.FriendlyName) ||
                byDevice.FriendlyName == saved.Name;
            if (namesAgree || byName is null) return byDevice;
        }

        // 3) 같은 이름·해상도가 하나뿐이면 그 모니터.
        if (byName is not null) return byName;

        // 4) 같은 위치·크기.
        return all.FirstOrDefault(monitor => monitor.Bounds.Left == saved.Left && monitor.Bounds.Top == saved.Top &&
            monitor.Bounds.Width == saved.Width && monitor.Bounds.Height == saved.Height);
    }

    private static MonitorInfo? FallbackByIndex(int index, IReadOnlyList<MonitorInfo> all) =>
        index >= 0 && index < all.Count ? all[index] : null;

    /// <summary>
    /// 넘김 알림을 띄울 작업 모니터: 마우스가 있는 모니터 → 주 모니터 → 다른 모니터 순서로 고르되,
    /// 발표 모니터는 모니터가 하나뿐일 때만 써요(청중에게 알림이 보이지 않게).
    /// </summary>
    public static MonitorInfo? FindWorkMonitor(MonitorTarget target)
    {
        var all = target.All;
        string? presenting = target.Monitor?.DeviceName;
        bool IsFree(MonitorInfo monitor) => !string.Equals(monitor.DeviceName, presenting, StringComparison.OrdinalIgnoreCase);

        var cursor = System.Windows.Forms.Cursor.Position;
        var underCursor = all.FirstOrDefault(monitor => monitor.Bounds.Contains(cursor));
        if (underCursor is not null && IsFree(underCursor)) return underCursor;
        return all.FirstOrDefault(monitor => monitor.Primary && IsFree(monitor))
            ?? all.FirstOrDefault(IsFree)
            ?? target.Monitor;
    }

    /// <summary>
    /// 다른 프로세스 창(PowerPoint 쇼)을 옮길 때 쓰는 실제 픽셀 좌표. 호출하는 동안만 스레드를 Per-Monitor V2로 바꿔요.
    /// </summary>
    public static T WithPhysicalPixels<T>(Func<T> action)
    {
        IntPtr previous = IntPtr.Zero;
        try
        {
            previous = NativeMethods.SetThreadDpiAwarenessContext(NativeMethods.DpiContextPerMonitorV2);
        }
        catch (EntryPointNotFoundException)
        {
            // Windows 10 1607 이전: 지금 좌표계 그대로 써요.
        }

        try
        {
            return action();
        }
        finally
        {
            if (previous != IntPtr.Zero)
                NativeMethods.SetThreadDpiAwarenessContext(previous);
        }
    }

    /// <summary>WithPhysicalPixels 안에서 부르면 실제 픽셀 단위의 모니터 영역을 돌려줘요.</summary>
    public static Rectangle? GetMonitorRect(string deviceName)
    {
        Rectangle? found = null;
        NativeMethods.MonitorEnumProc callback = (IntPtr handle, IntPtr hdc, ref NativeMethods.RECT clip, IntPtr data) =>
        {
            var info = new NativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>(), szDevice = "" };
            if (NativeMethods.GetMonitorInfo(handle, ref info) &&
                string.Equals(info.szDevice, deviceName, StringComparison.OrdinalIgnoreCase))
            {
                var r = info.rcMonitor;
                found = new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                return false;
            }
            return true;
        };
        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return found;
    }

    /// <summary>창이 가장 많이 걸친 모니터의 장치 이름(\\.\DISPLAYn).</summary>
    public static string? GetWindowMonitorName(IntPtr hwnd)
    {
        IntPtr monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return null;
        var info = new NativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>(), szDevice = "" };
        return NativeMethods.GetMonitorInfo(monitor, ref info) ? info.szDevice : null;
    }

    private static Dictionary<string, (string? Name, string? Path)> GetNames()
    {
        lock (Gate)
        {
            if (_names is not null) return _names;
        }

        var names = ReadDisplayConfigNames();
        lock (Gate) _names = names;
        return names;
    }

    /// <summary>
    /// QueryDisplayConfig로 \\.\DISPLAYn(원본) → 모니터 친숙한 이름·고유 경로(대상)를 읽어요.
    /// 구조체 크기가 다르거나 실패하면 빈 목록을 돌려주고, 화면에는 «모니터 N»으로 보여요.
    /// </summary>
    private static Dictionary<string, (string? Name, string? Path)> ReadDisplayConfigNames()
    {
        var result = new Dictionary<string, (string? Name, string? Path)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (Marshal.SizeOf<NativeMethods.DISPLAYCONFIG_PATH_INFO>() != 72 ||
                Marshal.SizeOf<NativeMethods.DISPLAYCONFIG_MODE_INFO>() != 64 ||
                Marshal.SizeOf<NativeMethods.DISPLAYCONFIG_SOURCE_DEVICE_NAME>() != 84 ||
                Marshal.SizeOf<NativeMethods.DISPLAYCONFIG_TARGET_DEVICE_NAME>() != 420)
            {
                return result;
            }

            NativeMethods.DISPLAYCONFIG_PATH_INFO[] paths;
            NativeMethods.DISPLAYCONFIG_MODE_INFO[] modes;
            uint pathCount, modeCount;
            int status;
            int attempts = 0;
            do
            {
                if (NativeMethods.GetDisplayConfigBufferSizes(NativeMethods.QDC_ONLY_ACTIVE_PATHS, out pathCount, out modeCount)
                    != NativeMethods.ERROR_SUCCESS)
                {
                    return result;
                }
                paths = new NativeMethods.DISPLAYCONFIG_PATH_INFO[pathCount];
                modes = new NativeMethods.DISPLAYCONFIG_MODE_INFO[modeCount];
                status = NativeMethods.QueryDisplayConfig(NativeMethods.QDC_ONLY_ACTIVE_PATHS,
                    ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            } while (status == NativeMethods.ERROR_INSUFFICIENT_BUFFER && ++attempts < 3);

            if (status != NativeMethods.ERROR_SUCCESS) return result;

            for (int i = 0; i < pathCount; i++)
            {
                var path = paths[i];
                var source = new NativeMethods.DISPLAYCONFIG_SOURCE_DEVICE_NAME
                {
                    header = new NativeMethods.DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = NativeMethods.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                        size = (uint)Marshal.SizeOf<NativeMethods.DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                        adapterId = path.sourceAdapterId,
                        id = path.sourceId
                    },
                    viewGdiDeviceName = ""
                };
                if (NativeMethods.DisplayConfigGetDeviceInfo(ref source) != NativeMethods.ERROR_SUCCESS ||
                    string.IsNullOrEmpty(source.viewGdiDeviceName) || result.ContainsKey(source.viewGdiDeviceName))
                {
                    continue; // 복제 화면이면 첫 대상 이름만 써요.
                }

                var target = new NativeMethods.DISPLAYCONFIG_TARGET_DEVICE_NAME
                {
                    header = new NativeMethods.DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = NativeMethods.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                        size = (uint)Marshal.SizeOf<NativeMethods.DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                        adapterId = path.targetAdapterId,
                        id = path.targetId
                    },
                    monitorFriendlyDeviceName = "",
                    monitorDevicePath = ""
                };
                if (NativeMethods.DisplayConfigGetDeviceInfo(ref target) != NativeMethods.ERROR_SUCCESS)
                    continue;

                string? name = string.IsNullOrWhiteSpace(target.monitorFriendlyDeviceName) ? null : target.monitorFriendlyDeviceName.Trim();
                string? devicePath = string.IsNullOrWhiteSpace(target.monitorDevicePath) ? null : target.monitorDevicePath;
                result[source.viewGdiDeviceName] = (name, devicePath);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException
                                       or ArgumentException or OverflowException)
        {
            result.Clear();
        }
        return result;
    }
}
