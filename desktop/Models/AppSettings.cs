using System.Security.Cryptography;

namespace Slick.Models;

public sealed class AppSettings
{
    public bool IsActive { get; set; } = true;
    public TargetMode TargetMode { get; set; } = TargetMode.PowerPoint;
    public int TargetMonitorIndex { get; set; } = 1;
    public string WebSlideUrl { get; set; } = "https://docs.google.com/presentation/";
    public string? BoundDeviceName { get; set; }
    public string? BoundDeviceLabel { get; set; }
    public bool InterceptAllDevicesWhenUnbound { get; set; } = true;
    public int DebounceMs { get; set; } = 250;
    public bool FocusGuard { get; set; } = true;
    public bool ShowOsd { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    public bool RelayEnabled { get; set; } = true;
    public string RelayUrl { get; set; } = "https://relay.ssamflow.com";
    public string RemoteWebBaseUrl { get; set; } = "https://slick.ssamflow.com";
    public string RoomCode { get; set; } = GenerateToken(16);
    public string HostKey { get; set; } = GenerateToken(32);
    public string ClientId { get; set; } = $"pc-{GenerateToken(12)}";

    public Dictionary<int, SlideAction> KeyMappings { get; set; } = CreateDefaultMappings();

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
