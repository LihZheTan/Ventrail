using System;
using System.IO;
using System.Text.Json;
using Ventrail.Models;
using Ventrail.Services.Contracts;

namespace Ventrail.Services.Implementations;

/// <summary>
/// Saves the Settings page choices to %AppData%\Ventrail\preferences.json (local to this computer).
/// Never throws: a missing or damaged file simply means the defaults.
/// </summary>
public class JsonAppSettingsStore : IAppSettingsStore
{
    private readonly string _file;

    public JsonAppSettingsStore(string? filePath = null)
    {
        _file = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Ventrail", "preferences.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_file))
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_file));
                if (settings != null)
                {
                    settings.NotificationSeconds = Math.Clamp(settings.NotificationSeconds, 2, 30);
                    settings.SeenTips ??= new();   // "SeenTips": null in a hand-edited file
                    return settings;
                }
            }
        }
        catch (Exception) { }   // unreadable: defaults
        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception)
        {
            // Not being able to save a preference must never stop the user working.
        }
    }
}
