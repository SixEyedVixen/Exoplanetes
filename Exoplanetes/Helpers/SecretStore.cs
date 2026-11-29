using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Exoplanetes.Helpers;

/// <summary>
/// Keeps API keys and client secrets out of plain-text settings.json.
/// Values are encrypted with Windows DPAPI (current user scope), so only this Windows
/// account on this PC can read them, and stored as base64 in secrets.json next to settings.json.
/// </summary>
internal static class SecretStore
{
    // Fixed app-specific entropy so other DPAPI consumers running as the same user
    // cannot trivially decrypt these blobs by accident.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Exoplanetes.SecretStore.v1");

    private static readonly Lock FileLock = new();
    private static Dictionary<string, string>? _cache;

    private static string SecretsPath => Path.Combine(
        Path.GetDirectoryName(SettingsManager.SettingsJsonPath()) ?? string.Empty,
        "secrets.json");

    public static string Get(string name)
    {
        lock (FileLock)
        {
            var map = LoadLocked();
            if (!map.TryGetValue(name, out var blob) || string.IsNullOrEmpty(blob))
            {
                return string.Empty;
            }

            try
            {
                var plain = ProtectedData.Unprotect(Convert.FromBase64String(blob), Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain);
            }
            catch
            {
                // Blob from another user/PC, or corrupted: treat as not set.
                return string.Empty;
            }
        }
    }

    public static void Set(string name, string? value)
    {
        lock (FileLock)
        {
            var map = LoadLocked();
            if (string.IsNullOrEmpty(value))
            {
                if (!map.Remove(name))
                {
                    return;
                }
            }
            else
            {
                var cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser);
                map[name] = Convert.ToBase64String(cipher);
            }

            SaveLocked(map);
        }
    }

    private static Dictionary<string, string> LoadLocked()
    {
        if (_cache is not null)
        {
            return _cache;
        }

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var path = SecretsPath;
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.String)
                        {
                            map[prop.Name] = prop.Value.GetString() ?? string.Empty;
                        }
                    }
                }
            }
        }
        catch
        {
            // Unreadable secrets file: start empty rather than crash the extension.
        }

        _cache = map;
        return map;
    }

    private static void SaveLocked(Dictionary<string, string> map)
    {
        var path = SecretsPath;
        var tmp = path + ".tmp";
        using (var stream = File.Create(tmp))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            foreach (var (key, blob) in map)
            {
                writer.WriteString(key, blob);
            }

            writer.WriteEndObject();
        }

        File.Move(tmp, path, overwrite: true);
    }
}
