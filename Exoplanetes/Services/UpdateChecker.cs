using System.Globalization;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using Exoplanetes.Helpers;

namespace Exoplanetes.Services;

/// <summary>When Exoplanetes looks for a new release. Nothing runs in the background either way.</summary>
internal enum UpdateCheckMode
{
    /// <summary>Never; the "Check for updates" commands are hidden.</summary>
    Off,

    /// <summary>Only when you choose "Check for updates" (default).</summary>
    Manual,

    /// <summary>One check when the app starts, at most once a day, plus the manual command.</summary>
    OnceWhenOpened,
}

internal static class UpdateCheckModeExtensions
{
    public const string OffValue = "off";
    public const string ManualValue = "manual";
    public const string OnceWhenOpenedValue = "open";

    public static UpdateCheckMode Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        OffValue => UpdateCheckMode.Off,
        OnceWhenOpenedValue => UpdateCheckMode.OnceWhenOpened,
        _ => UpdateCheckMode.Manual,
    };

    public static string ToStorageValue(this UpdateCheckMode mode) => mode switch
    {
        UpdateCheckMode.Off => OffValue,
        UpdateCheckMode.OnceWhenOpened => OnceWhenOpenedValue,
        _ => ManualValue,
    };

    public static string ToDisplayLabel(this UpdateCheckMode mode) => mode switch
    {
        UpdateCheckMode.Off => "Off",
        UpdateCheckMode.OnceWhenOpened => "Once when opened",
        _ => "Manual",
    };

    public static UpdateCheckMode Next(this UpdateCheckMode mode) => mode switch
    {
        UpdateCheckMode.Manual => UpdateCheckMode.OnceWhenOpened,
        UpdateCheckMode.OnceWhenOpened => UpdateCheckMode.Off,
        _ => UpdateCheckMode.Manual,
    };
}

internal sealed record UpdateAsset(string Name, string DownloadUrl, long Size);

internal sealed record UpdateInfo(Version Version, string TagName, string ReleaseUrl, IReadOnlyList<UpdateAsset> Assets);

/// <summary>Result of one check. <see cref="Latest"/> is set when a newer release exists.</summary>
internal sealed record UpdateCheckResult(bool Ok, UpdateInfo? Latest, string Message);

/// <summary>
/// Looks for a newer Exoplanetes release with one request to the GitHub Releases API
/// (api.github.com/repos/SixEyedVixen/Exoplanetes/releases/latest). Only on request, or once when the app opens
/// (at most every 24 hours) when the user picked that. Nothing is sent except the request itself.
/// </summary>
internal static class UpdateChecker
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/SixEyedVixen/Exoplanetes/releases/latest";
    public const string ReleasesPageUrl = "https://github.com/SixEyedVixen/Exoplanetes/releases/latest";

    private static readonly TimeSpan OnOpenInterval = TimeSpan.FromHours(24);
    private static readonly Lock StateLock = new();
    private static int _checking;

    /// <summary>Set by the standalone launcher before it loads the pages, so only it does its own on-open check.</summary>
    public static bool HostedByLauncher { get; set; }

    /// <summary>The newer release found by the last check in this process, if any.</summary>
    public static UpdateInfo? LatestFound { get; private set; }

    /// <summary>Raised (on a background thread) when a check finds a newer release.</summary>
    public static event Action<UpdateInfo>? UpdateFound;

    /// <summary>This build's release version (the Version property, e.g. 0.9.0).</summary>
    public static Version CurrentVersion
    {
        get
        {
            var asm = typeof(UpdateChecker).Assembly;
            var informational = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return TryParseVersion(informational) ?? asm.GetName().Version ?? new Version(0, 0);
        }
    }

    private static string StatePath => DataPaths.Local("update-check.json");

    /// <summary>"v0.9.0", "0.9.0", "v1.2.3-beta+abc" -> 0.9.0 / 1.2.3. Null if there is no version number.</summary>
    public static Version? TryParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var s = text.Trim();
        if (s.StartsWith('v') || s.StartsWith('V'))
        {
            s = s[1..];
        }

        var cut = s.IndexOfAny(['-', '+', ' ']);
        if (cut >= 0)
        {
            s = s[..cut];
        }

        if (!Version.TryParse(s, out var v))
        {
            return int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var major) ? new Version(major, 0) : null;
        }

        // Compare 0.9 and 0.9.0 as equal.
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
    }

    public static bool IsNewer(Version latest, Version current)
    {
        static Version Norm(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
        return Norm(latest) > Norm(current);
    }

    /// <summary>Parses the GitHub "latest release" JSON. Null when it has no usable tag.</summary>
    public static UpdateInfo? ParseRelease(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("tag_name", out var tagEl)
            || tagEl.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var tag = tagEl.GetString() ?? string.Empty;
        var version = TryParseVersion(tag);
        if (version is null)
        {
            return null;
        }

        var url = root.TryGetProperty("html_url", out var urlEl) && urlEl.ValueKind == JsonValueKind.String
            ? urlEl.GetString() ?? ReleasesPageUrl
            : ReleasesPageUrl;
        if (!url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
        {
            url = ReleasesPageUrl;
        }

        var assets = new List<UpdateAsset>();
        if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assetsEl.EnumerateArray())
            {
                var name = a.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                var download = a.TryGetProperty("browser_download_url", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
                var size = a.TryGetProperty("size", out var z) && z.ValueKind == JsonValueKind.Number ? z.GetInt64() : 0;
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(download))
                {
                    assets.Add(new UpdateAsset(name, download, size));
                }
            }
        }

        return new UpdateInfo(version, tag, url, assets);
    }

    /// <summary>The asset named <paramref name="fileName"/> served from github.com, or null.</summary>
    public static UpdateAsset? FindAsset(UpdateInfo info, string fileName) =>
        info.Assets.FirstOrDefault(a =>
            a.Name.Equals(fileName, StringComparison.OrdinalIgnoreCase)
            && a.DownloadUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase));

    /// <summary>One request to the GitHub Releases API.</summary>
    public static async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var http = CreateHttpClient();
            using var response = await http.GetAsync(new Uri(LatestReleaseApiUrl), cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(false, null, $"Could not check for updates (GitHub answered {(int)response.StatusCode}).");
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var info = ParseRelease(json);
            if (info is null)
            {
                return new UpdateCheckResult(false, null, "Could not read the latest release from GitHub.");
            }

            var current = CurrentVersion;
            if (!IsNewer(info.Version, current))
            {
                return new UpdateCheckResult(true, null, $"Exoplanetes {FormatVersion(current)} is up to date.");
            }

            LatestFound = info;
            try
            {
                UpdateFound?.Invoke(info);
            }
            catch
            {
                // A UI listener failing must not hide the result.
            }

            return new UpdateCheckResult(true, info, $"Exoplanetes {FormatVersion(info.Version)} is available (you have {FormatVersion(current)}).");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new UpdateCheckResult(false, null, "Could not check for updates (GitHub did not answer in time).");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException)
        {
            return new UpdateCheckResult(false, null, $"Could not check for updates: {ex.Message}");
        }
    }

    /// <summary>
    /// "Once when opened": checks in the background if the mode asks for it and <paramref name="appKey"/> has not
    /// checked in the last 24 hours. Results arrive through <see cref="UpdateFound"/>.
    /// </summary>
    public static void CheckOnceWhenOpened(string appKey, UpdateCheckMode mode)
    {
        if (mode != UpdateCheckMode.OnceWhenOpened || !TryClaimDailyCheck(appKey, DateTimeOffset.UtcNow))
        {
            return;
        }

        if (Interlocked.Exchange(ref _checking, 1) == 1)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await CheckAsync().ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Exchange(ref _checking, 0);
            }
        });
    }

    public static string FormatVersion(Version v) =>
        v.Revision > 0 ? v.ToString(4) : v.ToString(3);

    /// <summary>True (and records now) when <paramref name="appKey"/> last checked 24+ hours ago or never.</summary>
    internal static bool TryClaimDailyCheck(string appKey, DateTimeOffset now)
    {
        lock (StateLock)
        {
            try
            {
                using var crossProcess = SharedFile.Lock(StatePath);
                var state = ReadState();
                if (state.TryGetValue(appKey, out var last)
                    && now - DateTimeOffset.FromUnixTimeSeconds(last) < OnOpenInterval
                    && last <= now.ToUnixTimeSeconds())
                {
                    return false;
                }

                state[appKey] = now.ToUnixTimeSeconds();
                using var buffer = new MemoryStream();
                using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
                {
                    writer.WriteStartObject();
                    foreach (var (key, unix) in state)
                    {
                        writer.WriteNumber(key, unix);
                    }

                    writer.WriteEndObject();
                }

                SharedFile.WriteAllTextAtomic(StatePath, System.Text.Encoding.UTF8.GetString(buffer.ToArray()));
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private static Dictionary<string, long> ReadState()
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(StatePath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(StatePath));
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt64(out var unix))
                    {
                        map[prop.Name] = unix;
                    }
                }
            }
        }
        catch
        {
            // Unreadable state: check again.
        }

        return map;
    }

    internal static HttpClient CreateHttpClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Exoplanetes", FormatVersion(CurrentVersion)));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return http;
    }
}
