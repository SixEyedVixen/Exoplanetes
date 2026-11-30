using System.Text.Json;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

/// <summary>
/// Installed games from the newer Epic Games Launcher (data in %LOCALAPPDATA%\com.epicgames.eglv2), which no longer
/// writes ProgramData\Epic\...\Manifests\*.item files.
/// installations.jsonl is a journal: a header line, then one JSON record per change of an installation
/// (installationId, complete, dir, namespace, itemId, artifactId = app name, launchExecutable, version, ...); the last
/// record of each installationId is its current state. Titles, categories and art come from the launcher's catalog cache
/// (cache\prod\catalog-cache.json), then its per-account library cache, then the install folder's name.
/// </summary>
internal static class EpicV2Scanner
{
    private sealed record Install(string Namespace, string ItemId, string AppName, string Dir, string LaunchExecutable);

    private sealed record CatalogInfo(string? Title, bool? IsGame, string? HeroUrl);

    public static void Scan(List<GameEntry> games, HashSet<string> seenIds) =>
        ScanFrom(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "com.epicgames.eglv2"),
            games,
            seenIds);

    /// <summary>Scan with an explicit eglv2 data folder (tests use a temporary one).</summary>
    internal static void ScanFrom(string root, List<GameEntry> games, HashSet<string> seenIds)
    {
        var journal = Path.Combine(root, "installations.jsonl");
        if (!File.Exists(journal))
        {
            return;
        }

        var installs = ReadInstallations(journal);
        if (installs.Count == 0)
        {
            return;
        }

        var catalog = ReadCatalog(Path.Combine(root, "cache", "prod", "catalog-cache.json"));
        var libraryTitles = ReadLibraryTitles(Path.Combine(root, "cache", "prod", "account"));

        foreach (var install in installs)
        {
            try
            {
                catalog.TryGetValue(install.ItemId, out var info);
                if (info?.IsGame == false || (info is null && install.Namespace == "ue"))
                {
                    continue; // Unreal Engine, tools and other non-game items.
                }

                if (!Path.IsPathRooted(install.Dir) || !Directory.Exists(install.Dir) || !seenIds.Add(install.AppName))
                {
                    continue;
                }

                var title = info?.Title;
                if (string.IsNullOrWhiteSpace(title))
                {
                    libraryTitles.TryGetValue(install.ItemId, out title);
                }

                if (string.IsNullOrWhiteSpace(title))
                {
                    title = Path.GetFileName(install.Dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                }

                if (string.IsNullOrWhiteSpace(title))
                {
                    title = install.AppName;
                }

                var exePath = Path.GetFullPath(Path.Combine(install.Dir, install.LaunchExecutable));
                games.Add(new GameEntry(
                    Store: StoreKind.Epic,
                    SourceId: install.AppName,
                    Title: title.Trim(),
                    InstallDir: install.Dir,
                    LaunchTarget: EpicScanner.BuildLaunchUri(install.Namespace, install.ItemId, install.AppName),
                    WorkingDir: install.Dir,
                    IconPath: File.Exists(exePath) ? exePath : null,
                    HeroUrl: info?.HeroUrl));
            }
            catch
            {
                // Skip an unreadable installation.
            }
        }
    }

    private static List<Install> ReadInstallations(string journal)
    {
        // Last record per installationId wins; null marks one that is not (or no longer) playable.
        var latest = new Dictionary<string, Install?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var line in File.ReadLines(journal))
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var record = doc.RootElement;
                    var id = GetString(record, "installationId");
                    if (record.ValueKind != JsonValueKind.Object || string.IsNullOrEmpty(id))
                    {
                        continue; // Header line.
                    }

                    latest[id] = ParseInstall(record);
                }
                catch (JsonException)
                {
                    // A torn last line while the launcher writes; skip it.
                }
            }
        }
        catch
        {
            // Journal unreadable (locked mid-write): no games from it this scan.
        }

        return latest.Values.OfType<Install>().ToList();
    }

    private static Install? ParseInstall(JsonElement record)
    {
        if (GetBool(record, "removed") == true || GetBool(record, "deleted") == true || GetBool(record, "uninstalled") == true)
        {
            return null;
        }

        var platform = GetString(record, "platform");
        if (!string.IsNullOrEmpty(platform) && !platform.Equals("Windows", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // complete=false without a version is a first install still downloading; with a version it is an
        // installed game with an update pending, which the launcher applies when the game is launched.
        if (GetBool(record, "complete") != true && string.IsNullOrEmpty(GetString(record, "version")))
        {
            return null;
        }

        var ns = GetString(record, "namespace");
        var itemId = GetString(record, "itemId");
        var appName = GetString(record, "artifactId");
        var dir = GetString(record, "dir");
        var exe = GetString(record, "launchExecutable");
        if (string.IsNullOrWhiteSpace(ns) || string.IsNullOrWhiteSpace(itemId) || string.IsNullOrWhiteSpace(appName)
            || string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(exe))
        {
            return null;
        }

        return new Install(ns, itemId, appName, dir, exe);
    }

    /// <summary>catalog-cache.json: { "items": { "&lt;catalogItemId&gt;": { "item": { "title", "categories": [{ "path" }], "keyImages": [{ "type", "url" }] } } } }</summary>
    private static Dictionary<string, CatalogInfo> ReadCatalog(string path)
    {
        var result = new Dictionary<string, CatalogInfo>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(path))
            {
                return result;
            }

            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Object)
            {
                return result;
            }

            foreach (var entry in items.EnumerateObject())
            {
                if (!entry.Value.TryGetProperty("item", out var item) || item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                bool? isGame = null;
                if (item.TryGetProperty("categories", out var categories) && categories.ValueKind == JsonValueKind.Array)
                {
                    isGame = categories.EnumerateArray().Any(c =>
                    {
                        var p = GetString(c, "path");
                        return p is not null && (p == "games" || p.StartsWith("games/", StringComparison.OrdinalIgnoreCase));
                    });
                }

                string? hero = null;
                if (item.TryGetProperty("keyImages", out var images) && images.ValueKind == JsonValueKind.Array)
                {
                    foreach (var type in new[] { "DieselGameBox", "OfferImageWide" })
                    {
                        hero = images.EnumerateArray()
                            .Where(i => string.Equals(GetString(i, "type"), type, StringComparison.OrdinalIgnoreCase))
                            .Select(i => GetString(i, "url"))
                            .FirstOrDefault(EpicScanner.IsTrustedEpicUrl);
                        if (hero is not null)
                        {
                            break;
                        }
                    }
                }

                result[entry.Name] = new CatalogInfo(GetString(item, "title"), isGame, hero);
            }
        }
        catch
        {
            // Catalog cache is optional.
        }

        return result;
    }

    /// <summary>account\&lt;id&gt;\library-cache.json: { "items": [{ "appId": { "itemId" }, "title" }] }, every signed-in account.</summary>
    private static Dictionary<string, string> ReadLibraryTitles(string accountsDir)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!Directory.Exists(accountsDir))
            {
                return result;
            }

            foreach (var file in Directory.EnumerateFiles(accountsDir, "library-cache.json", SearchOption.AllDirectories))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
                    if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    foreach (var item in items.EnumerateArray())
                    {
                        var title = GetString(item, "title");
                        var itemId = item.TryGetProperty("appId", out var appId) ? GetString(appId, "itemId") : null;
                        if (!string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(itemId))
                        {
                            result.TryAdd(itemId, title);
                        }
                    }
                }
                catch
                {
                    // Skip an unreadable account cache.
                }
            }
        }
        catch
        {
            // Library cache is optional.
        }

        return result;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool? GetBool(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            }
            : null;
}
