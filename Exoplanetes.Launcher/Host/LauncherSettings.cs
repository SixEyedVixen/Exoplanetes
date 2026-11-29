using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace Exoplanetes.Launcher.Host;

/// <summary>
/// Launcher-only preferences, stored next to the unpackaged Exoplanetes data in
/// %LOCALAPPDATA%\Exoplanetes\launcher.json. Game settings stay in Exoplanetes' own Settings page.
/// </summary>
internal sealed class LauncherSettings
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "ExoplanetesLauncher";

    public string Hotkey { get; set; } = "Ctrl+Alt+Space";

    public bool HideWhenFocusLost { get; set; } = true;

    [JsonIgnore]
    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Exoplanetes",
        "launcher.json");

    public static LauncherSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize(File.ReadAllText(FilePath), LauncherSettingsJsonContext.Default.LauncherSettings);
                if (loaded is not null)
                {
                    return loaded;
                }
            }
        }
        catch (IOException)
        {
        }
        catch (JsonException)
        {
        }

        var defaults = new LauncherSettings();
        defaults.Save();
        return defaults;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, LauncherSettingsJsonContext.Default.LauncherSettings));
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public static bool StartsWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(RunValueName) is string;
        }

        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (value && Environment.ProcessPath is { } exe)
            {
                key.SetValue(RunValueName, $"\"{exe}\" --hidden");
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(LauncherSettings))]
internal sealed partial class LauncherSettingsJsonContext : JsonSerializerContext
{
}
