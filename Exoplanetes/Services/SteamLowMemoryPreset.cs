using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Exoplanetes.Services;

/// <summary>
/// Optional, manual: turns off a few Steam friends-list features that cost memory, by editing the
/// FriendStoreLocalPrefs_{accountId} JSON string in userdata\{accountId}\config\localconfig.vdf.
/// Only keys that already exist are changed (Steam writes them once the setting was touched in its UI),
/// Steam must be closed (it rewrites the file on exit), and the file is backed up first.
/// </summary>
internal static partial class SteamLowMemoryPreset
{
    private const string BackupSuffix = ".exoplanetes.bak";

    // Key -> value that saves memory. SignIntoFriends is a number in some Steam builds and a bool in others.
    private static readonly (string Key, bool Value)[] Preset =
    [
        ("SignIntoFriends", false),
        ("bSignIntoFriends", false),
        ("bAnimatedAvatars", false),
        ("bDisableRoomEffects", true),
    ];

    // Steam writes compact JSON with characters such as + and < unescaped.
    private static readonly System.Text.Json.JsonSerializerOptions CompactJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [GeneratedRegex("^(?<lead>\\s*\"FriendStoreLocalPrefs_\\d+\"\\s+\")(?<json>(?:[^\"\\\\]|\\\\.)*)(?<tail>\"\\s*)$")]
    private static partial Regex PrefsLineRegex();

    public static string? LocalConfigPath()
    {
        var userData = SteamLifecycle.GetUserDataDir();
        if (userData is null)
        {
            return null;
        }

        var path = Path.Combine(userData, "config", "localconfig.vdf");
        return File.Exists(path) ? path : null;
    }

    public static bool HasBackup() => LocalConfigPath() is { } path && File.Exists(path + BackupSuffix);

    public static (bool Ok, string Message) Apply()
    {
        if (SteamLifecycle.IsSteamRunning())
        {
            return (false, "Close Steam first (Steam > Exit). Steam rewrites its settings when it exits, so changes made while it runs are lost.");
        }

        var path = LocalConfigPath();
        if (path is null)
        {
            return (false, "Could not find your Steam localconfig.vdf (is Steam installed and signed in at least once?).");
        }

        try
        {
            var text = File.ReadAllText(path);
            var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var lines = text.Split(newline);
            var changed = new SortedSet<string>(StringComparer.Ordinal);
            bool foundPrefs = false;

            for (int i = 0; i < lines.Length; i++)
            {
                var match = PrefsLineRegex().Match(lines[i]);
                if (!match.Success)
                {
                    continue;
                }

                foundPrefs = true;
                var json = UnescapeVdf(match.Groups["json"].Value);
                if (JsonNode.Parse(json) is not JsonObject prefs)
                {
                    continue;
                }

                bool lineChanged = false;
                foreach (var (key, value) in Preset)
                {
                    if (!prefs.TryGetPropertyValue(key, out var current) || current is not JsonValue currentValue)
                    {
                        continue;
                    }

                    JsonNode next;
                    if (currentValue.TryGetValue<bool>(out var b))
                    {
                        if (b == value)
                        {
                            continue;
                        }

                        next = JsonValue.Create(value);
                    }
                    else if (currentValue.TryGetValue<int>(out var n))
                    {
                        var target = value ? 1 : 0;
                        if (n == target)
                        {
                            continue;
                        }

                        next = JsonValue.Create(target);
                    }
                    else
                    {
                        continue;
                    }

                    prefs[key] = next;
                    changed.Add(key);
                    lineChanged = true;
                }

                if (lineChanged)
                {
                    lines[i] = match.Groups["lead"].Value + EscapeVdf(prefs.ToJsonString(CompactJson)) + match.Groups["tail"].Value;
                }
            }

            if (changed.Count == 0)
            {
                return (true, foundPrefs
                    ? "Nothing to change: Steam has not saved these friends settings on this PC yet (they appear after you change them once in Steam > Friends > Settings), or they are already set."
                    : "Nothing to change: no friends settings found in localconfig.vdf.");
            }

            File.Copy(path, path + BackupSuffix, overwrite: true);
            var tmp = path + ".exoplanetes.tmp";
            File.WriteAllText(tmp, string.Join(newline, lines), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tmp, path, overwrite: true);

            return (true, $"Steam low-memory preset applied ({string.Join(", ", changed)}). Backup saved next to localconfig.vdf.");
        }
        catch (Exception ex)
        {
            return (false, $"Could not apply the preset: {ex.Message}");
        }
    }

    public static (bool Ok, string Message) RestoreBackup()
    {
        if (SteamLifecycle.IsSteamRunning())
        {
            return (false, "Close Steam first (Steam > Exit), then restore.");
        }

        var path = LocalConfigPath();
        if (path is null || !File.Exists(path + BackupSuffix))
        {
            return (false, "No Steam settings backup from Exoplanetes was found.");
        }

        try
        {
            File.Copy(path + BackupSuffix, path, overwrite: true);
            return (true, "Restored your Steam settings from the backup made before the low-memory preset.");
        }
        catch (Exception ex)
        {
            return (false, $"Could not restore: {ex.Message}");
        }
    }

    private static string UnescapeVdf(string value)
    {
        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
            {
                sb.Append(value[++i] switch
                {
                    'n' => '\n',
                    't' => '\t',
                    _ => value[i],
                });
            }
            else
            {
                sb.Append(value[i]);
            }
        }

        return sb.ToString();
    }

    private static string EscapeVdf(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
}
