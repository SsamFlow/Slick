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
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Slick");
        Directory.CreateDirectory(dir);
        _settingsPath = Path.Combine(dir, "settings.json");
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
                    if (loaded.KeyMappings.Count == 0)
                        loaded.KeyMappings = AppSettings.CreateDefaultMappings();
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults on corrupted config.
        }

        var defaults = CreateSmartDefaults();
        Save(defaults);
        return defaults;
    }

    private static AppSettings CreateSmartDefaults()
    {
        int screenCount = System.Windows.Forms.Screen.AllScreens.Length;
        return new AppSettings
        {
            TargetMonitorIndex = screenCount >= 2 ? 1 : 0,
            KeyMappings = new Dictionary<int, SlideAction>
            {
                [0x22] = SlideAction.Next, // PageDown
                [0x21] = SlideAction.Prev, // PageUp
                [0x74] = SlideAction.FirstSlide // F5
            }
        };
    }

    public void Save(AppSettings? updated = null)
    {
        if (updated is not null)
            Current = updated;

        string json = JsonSerializer.Serialize(Current, JsonOptions);
        File.WriteAllText(_settingsPath, json);
    }
}
