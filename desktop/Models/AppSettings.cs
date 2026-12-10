using System.Security.Cryptography;

namespace Slick.Models;

/// <summary>
/// 발표 모니터를 알아보는 값. DeviceName은 Screen.DeviceName(예: \\.\DISPLAY2),
/// DevicePath는 모니터 고유 경로(EDID 기반, 없을 수 있음), Name은 친숙한 이름이에요.
/// </summary>
public sealed record MonitorIdentity(
    string DeviceName,
    string? DevicePath,
    string? Name,
    int Left,
    int Top,
    int Width,
    int Height);

public sealed class AppSettings
{
    public bool IsActive { get; set; } = true;
    public TargetMode TargetMode { get; set; } = TargetMode.PowerPoint;
    public int TargetMonitorIndex { get; set; } = 1;
    /// <summary>고른 모니터를 다시 찾는 정보. 이전 설정 파일에는 없으니 그때는 번호(TargetMonitorIndex)로 찾아요.</summary>
    public MonitorIdentity? TargetMonitor { get; set; }
    public bool MovePowerPointShow { get; set; } = true;
    public bool OpenOtherAppByAddress { get; set; }
    internal bool UsesWebViewer => TargetMode == TargetMode.OtherApp && OpenOtherAppByAddress;
    public string WebSlideUrl { get; set; } = "";
    public bool WebInteractionAllowed { get; set; } = false;
    /// <summary>다른 프로그램 모드에서 키를 보내는 방식. 예전 설정 파일에는 없어서 기본값(조용히)을 써요.</summary>
    // 1.2.0의 «조용히» 기본값은 브라우저에서 잘 안 먹어서, 이름을 바꿔 모두 «확실하게»로 다시 시작해요.
    public OtherAppSendMethod OtherAppKeyMethod { get; set; } = OtherAppSendMethod.Sure;
    public string? BoundDeviceName { get; set; }
    public string? BoundDeviceLabel { get; set; }
    public bool InterceptAllDevicesWhenUnbound { get; set; } = true;
    public int DebounceMs { get; set; } = 250;
    public bool FocusGuard { get; set; } = true;
    public bool ShowOsd { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    public bool AutoUpdate { get; set; } = true;
    public bool RelayEnabled { get; set; } = true;
    // 예전 설정에는 휴대폰 접속 이력을 저장하지 않았어요. 항목이 없으면 꺼진 상태로 읽어요.
    public bool RemotePaired { get; set; }
    public string RelayUrl { get; set; } = "https://relay.ssamflow.com";
    public string RemoteWebBaseUrl { get; set; } = "https://slick.ssamflow.com";
    public string RoomCode { get; set; } = GenerateToken(16);
    public string HostKey { get; set; } = GenerateToken(32);
    public string ClientId { get; set; } = $"pc-{GenerateToken(12)}";

    public Dictionary<int, SlideAction> KeyMappings { get; set; } = CreateDefaultMappings();

    internal AppSettings Copy() => (AppSettings)MemberwiseClone();

    public static Dictionary<int, SlideAction> CreateDefaultMappings() => new()
    {
        [0x22] = SlideAction.Next,        // PageDown
        [0x21] = SlideAction.Prev,        // PageUp
        [0x27] = SlideAction.Next,        // Right Arrow
        [0x25] = SlideAction.Prev,        // Left Arrow
        [0x42] = SlideAction.BlackScreen, // B
        [0xBE] = SlideAction.BlackScreen, // '.' (Logitech R400/R800/Spotlight blank key)
        [0x74] = SlideAction.FirstSlide,  // F5
    };

    public static string GenerateToken(int length)
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";
        Span<byte> bytes = stackalloc byte[length];
        RandomNumberGenerator.Fill(bytes);
        var result = new char[length];
        for (int i = 0; i < length; i++)
        {
            result[i] = chars[bytes[i] % chars.Length];
        }
        return new string(result);
    }
}
