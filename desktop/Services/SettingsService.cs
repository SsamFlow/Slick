using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Slick.Models;

namespace Slick.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _settingsPath;

    public AppSettings Current { get; private set; }

    public SettingsService()
    {
        // 설치본은 %APPDATA%\Slick, 포터블은 exe 옆 Slick-data(쓸 수 없으면 임시 폴더). InstallPaths 한곳에서 정해요.
        string dir = InstallPaths.SettingsDirectory
            ?? Path.Combine(AppContext.BaseDirectory, InstallPaths.PortableDataName);
        _settingsPath = Path.Combine(dir, "settings.json");
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 폴더를 못 만들어도 기본 설정으로 실행해요(저장할 때 다시 시도해요).
        }
        Current = Load();
    }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                string json = File.ReadAllText(_settingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.RoomCode))
                        loaded.RoomCode = AppSettings.GenerateToken(16);
                    if (string.IsNullOrWhiteSpace(loaded.HostKey))
                        loaded.HostKey = AppSettings.GenerateToken(32);
                    if (string.IsNullOrWhiteSpace(loaded.ClientId))
                        loaded.ClientId = $"pc-{AppSettings.GenerateToken(12)}";
                    loaded.KeyMappings ??= AppSettings.CreateDefaultMappings();
                    if (loaded.TargetMode == TargetMode.WebSlide)
                    {
                        loaded.TargetMode = TargetMode.OtherApp;
                        loaded.OpenOtherAppByAddress = true;
                    }
                    // 직접 띄우기를 쓰던 주소는 창에서 확인하고 고칠 수 있게 남겨 둬요.
                    if (!loaded.OpenOtherAppByAddress &&
                        !Slick.Windows.WebSlideWindow.IsUsableSlideUrl(loaded.WebSlideUrl))
                        loaded.WebSlideUrl = "";
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults on corrupted config.
        }

        var defaults = CreateSmartDefaults();
        try
        {
            Save(defaults);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 쓸 수 없는 폴더여도 시작은 해요. 바꾼 설정을 저장하지 못하면 설정 창이 알려요.
        }
        return defaults;
    }

    private static AppSettings CreateSmartDefaults()
    {
        // 모니터를 고르기 전에는 «주 모니터가 아닌 첫 모니터»를 써요. 지금 모니터가 하나뿐이어도
        // 나중에 프로젝터를 꽂으면 그쪽으로 가도록 번호는 두 번째(1)로 둬요.
        return new AppSettings
        {
            TargetMonitorIndex = 1,
            StartWithWindows = !InstallPaths.IsPortable && InstallService.IsInstalledCopy(Environment.ProcessPath),
            KeyMappings = new Dictionary<int, SlideAction>
            {
                [0x22] = SlideAction.Next, // PageDown
                [0x21] = SlideAction.Prev, // PageUp
                [0x74] = SlideAction.FirstSlide // F5
            }
        };
    }

    public void Save(AppSettings settings)
    {
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        string temporaryPath = _settingsPath + ".tmp";
        File.WriteAllText(temporaryPath, json);
        File.Move(temporaryPath, _settingsPath, overwrite: true);
        Current = settings;
    }
}
