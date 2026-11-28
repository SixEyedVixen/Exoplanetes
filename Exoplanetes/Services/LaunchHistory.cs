using System.Text.Json;
using System.Text.Json.Serialization;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

[JsonSerializable(typeof(Dictionary<string, long>))]
internal sealed partial class HistoryJsonContext : JsonSerializerContext;

/// <summary>
/// Persists last-launched timestamps locally in %APPDATA%\Exoplanetes\history.json.
/// </summary>
internal static class LaunchHistory
{
    private static string HistoryFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Exoplanetes",
        "history.json");

    public static Dictionary<string, long> Read()
    {
        try
        {
            if (!File.Exists(HistoryFilePath))
            {
                return [];
            }

            var json = File.ReadAllText(HistoryFilePath);
            return JsonSerializer.Deserialize(json, HistoryJsonContext.Default.DictionaryStringInt64) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public static void Record(GameEntry game)
    {
        try
        {
            var history = Read();
            history[game.HistoryKey] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var dir = Path.GetDirectoryName(HistoryFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            var json = JsonSerializer.Serialize(history, HistoryJsonContext.Default.DictionaryStringInt64);
            File.WriteAllText(HistoryFilePath, json);
        }
        catch
        {
            // Recording history is best-effort and must never block launching.
        }
    }
}
