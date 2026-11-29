using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Exoplanetes.Helpers;
using Exoplanetes.Models;

namespace Exoplanetes.Services;

/// <summary>
/// On-demand hybrid save backup service with 0 MB idle RAM:
/// 1) Built-in .NET ZipArchive backup when a game has a configured SaveFolderPath.
/// 2) Out-of-process Ludusavi CLI integration for automatic save discovery across 20,000+ titles.
/// </summary>
internal static class SaveBackupService
{
    private const int DefaultRetentionCount = 5;

    public static string ResolveBackupRoot(SettingsManager settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.SaveBackupFolder))
        {
            return Environment.ExpandEnvironmentVariables(settings.SaveBackupFolder.Trim().Trim('"'));
        }

        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Path.Combine(
            string.IsNullOrEmpty(docs) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : docs,
            "Exoplanetes Backups");
    }

    public static (bool Ok, string Message) BackupGame(GameEntry game, SettingsManager settings)
    {
        var backupRoot = ResolveBackupRoot(settings);

        // Tier 1: Custom per-game SaveFolderPath -> Built-in ZIP backup (zero external dependencies)
        if (!string.IsNullOrWhiteSpace(game.SaveFolderPath))
        {
            var expandedSaveDir = Environment.ExpandEnvironmentVariables(game.SaveFolderPath.Trim().Trim('"'));
            if (!Directory.Exists(expandedSaveDir))
            {
                return (false, $"Configured save folder not found: {expandedSaveDir}");
            }

            return BackupFolderToZip(game.Title, expandedSaveDir, backupRoot);
        }

        // Tier 2: Out-of-process Ludusavi CLI automatic save discovery
        var ludusaviExe = ResolveLudusaviPath(settings.LudusaviPath);
        if (!string.IsNullOrEmpty(ludusaviExe))
        {
            return BackupWithLudusavi(ludusaviExe, game.Title, backupRoot);
        }

        return (false, "Set a Save Folder in Edit Game (Ctrl+E) or configure Ludusavi CLI in Settings to back up saves.");
    }

    public static (bool Ok, string Message) BackupAllWithLudusavi(SettingsManager settings)
    {
        var ludusaviExe = ResolveLudusaviPath(settings.LudusaviPath);
        if (string.IsNullOrEmpty(ludusaviExe))
        {
            return (false, "Ludusavi CLI not found. Install Ludusavi or set its path in Configure Folders & Sources.");
        }

        var backupRoot = ResolveBackupRoot(settings);
        return BackupWithLudusavi(ludusaviExe, gameTitle: null, backupRoot);
    }

    public static void OpenBackupsFolder(SettingsManager settings)
    {
        try
        {
            var root = ResolveBackupRoot(settings);
            Directory.CreateDirectory(root);
            Process.Start(new ProcessStartInfo
            {
                FileName = root,
                UseShellExecute = true,
            });
        }
        catch
        {
            // Ignore shell failures.
        }
    }

    private static (bool Ok, string Message) BackupFolderToZip(string gameTitle, string saveDir, string backupRoot)
    {
        try
        {
            var safeName = SanitizeFileName(gameTitle);
            var gameBackupDir = Path.Combine(backupRoot, safeName);
            Directory.CreateDirectory(gameBackupDir);

            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            var zipPath = Path.Combine(gameBackupDir, $"{safeName}_{stamp}.zip");
            var tmpZipPath = zipPath + ".tmp";

            int fileCount = 0;
            long totalBytes = 0;

            using (var outStream = new FileStream(tmpZipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(outStream, ZipArchiveMode.Create))
            {
                foreach (var filePath in Directory.EnumerateFiles(saveDir, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        var relative = Path.GetRelativePath(saveDir, filePath).Replace('\\', '/');
                        var entry = archive.CreateEntry(relative, CompressionLevel.Optimal);
                        using var src = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        using var dst = entry.Open();
                        src.CopyTo(dst);
                        fileCount++;
                        totalBytes += src.Length;
                    }
                    catch
                    {
                        // Skip exclusively locked temp files without aborting the backup.
                    }
                }
            }

            if (fileCount == 0)
            {
                try
                {
                    File.Delete(tmpZipPath);
                }
                catch
                {
                    // Ignore cleanup errors.
                }
                return (false, $"No readable save files found in {saveDir}.");
            }

            File.Move(tmpZipPath, zipPath, overwrite: true);
            PruneOldZips(gameBackupDir, safeName, DefaultRetentionCount);

            return (true, string.Format(
                CultureInfo.InvariantCulture,
                "Backed up \"{0}\" ({1} file(s), {2}) to {3}.",
                gameTitle,
                fileCount,
                FormatBytes(totalBytes),
                Path.GetFileName(zipPath)));
        }
        catch (Exception ex)
        {
            return (false, $"ZIP backup failed: {ex.Message}");
        }
    }

    private static void PruneOldZips(string gameBackupDir, string safePrefix, int keepCount)
    {
        try
        {
            var zips = Directory.EnumerateFiles(gameBackupDir, $"{safePrefix}_*.zip", SearchOption.TopDirectoryOnly)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Skip(keepCount)
                .ToList();

            foreach (var oldZip in zips)
            {
                try
                {
                    File.Delete(oldZip);
                }
                catch
                {
                    // Best-effort pruning.
                }
            }
        }
        catch
        {
            // Best-effort pruning.
        }
    }

    private static (bool Ok, string Message) BackupWithLudusavi(string ludusaviExe, string? gameTitle, string backupRoot)
    {
        try
        {
            Directory.CreateDirectory(backupRoot);

            var psi = new ProcessStartInfo
            {
                FileName = ludusaviExe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            psi.ArgumentList.Add("backup");
            psi.ArgumentList.Add("--path");
            psi.ArgumentList.Add(backupRoot);
            psi.ArgumentList.Add("--force");
            psi.ArgumentList.Add("--api");
            if (!string.IsNullOrWhiteSpace(gameTitle))
            {
                psi.ArgumentList.Add(gameTitle);
            }

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return (false, "Could not launch Ludusavi CLI.");
            }

            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();

            if (!proc.WaitForExit(60_000))
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Ignore kill failure.
                }
                return (false, "Ludusavi backup timed out after 60 seconds.");
            }

            var stdout = stdoutTask.GetAwaiter().GetResult();
            var stderr = stderrTask.GetAwaiter().GetResult();

            if (TryParseLudusaviSummary(stdout, out int gamesFound, out int totalFiles, out long totalBytes))
            {
                if (gamesFound == 0 || totalFiles == 0)
                {
                    var label = string.IsNullOrWhiteSpace(gameTitle) ? "any installed games" : $"\"{gameTitle}\"";
                    return (false, $"Ludusavi found no local saves for {label}. You can set a custom Save Folder in Edit Game (Ctrl+E).");
                }

                var targetLabel = string.IsNullOrWhiteSpace(gameTitle)
                    ? string.Format(CultureInfo.InvariantCulture, "{0} game(s)", gamesFound)
                    : string.Format(CultureInfo.InvariantCulture, "\"{0}\"", gameTitle);

                return (true, string.Format(
                    CultureInfo.InvariantCulture,
                    "Ludusavi backed up {0} ({1} file(s), {2}).",
                    targetLabel,
                    totalFiles,
                    FormatBytes(totalBytes)));
            }

            if (proc.ExitCode == 0)
            {
                return (true, string.IsNullOrWhiteSpace(gameTitle)
                    ? "Ludusavi backup completed."
                    : $"Ludusavi backed up \"{gameTitle}\".");
            }

            var errorDetail = !string.IsNullOrWhiteSpace(stderr) ? stderr.Trim() : $"exit code {proc.ExitCode}";
            return (false, $"Ludusavi error: {errorDetail}");
        }
        catch (Exception ex)
        {
            return (false, $"Ludusavi backup failed: {ex.Message}");
        }
    }

    private static bool TryParseLudusaviSummary(string json, out int gamesCount, out int filesCount, out long bytesCount)
    {
        gamesCount = 0;
        filesCount = 0;
        bytesCount = 0;

        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            var utf8 = Encoding.UTF8.GetBytes(json);
            var reader = new Utf8JsonReader(utf8);
            bool foundOverall = false;

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("overall"u8))
                {
                    if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                    {
                        break;
                    }

                    foundOverall = true;
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                    {
                        if (reader.TokenType != JsonTokenType.PropertyName)
                        {
                            continue;
                        }

                        if (reader.ValueTextEquals("totalGames"u8) && reader.Read() && reader.TryGetInt32(out int g))
                        {
                            gamesCount = g;
                        }
                        else if (reader.ValueTextEquals("processedGames"u8) && reader.Read() && reader.TryGetInt32(out int pg))
                        {
                            gamesCount = pg;
                        }
                        else if (reader.ValueTextEquals("processedBytes"u8) && reader.Read() && reader.TryGetInt64(out long pb))
                        {
                            bytesCount = pb;
                        }
                        else if (reader.ValueTextEquals("totalBytes"u8) && reader.Read() && reader.TryGetInt64(out long tb) && bytesCount == 0)
                        {
                            bytesCount = tb;
                        }
                        else if (reader.ValueTextEquals("changedGames"u8))
                        {
                            reader.Read();
                            reader.Skip();
                        }
                        else
                        {
                            reader.Read();
                            reader.Skip();
                        }
                    }
                    break;
                }
            }

            if (foundOverall && gamesCount > 0 && filesCount == 0)
            {
                // Ludusavi --api reports processedGames and processedBytes in overall; infer >= 1 file if bytes > 0.
                filesCount = bytesCount > 0 ? Math.Max(1, gamesCount) : 0;
            }

            return foundOverall;
        }
        catch
        {
            return false;
        }
    }

    public static string? ResolveLudusaviPath(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var expanded = Environment.ExpandEnvironmentVariables(configuredPath.Trim().Trim('"'));
            if (File.Exists(expanded))
            {
                return expanded;
            }
        }

        // Check PATH environment variable
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    var candidate = Path.Combine(segment.Trim('"'), "ludusavi.exe");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                    // Skip malformed PATH entries.
                }
            }
        }

        // Common winget / scoop / user install paths
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] common =
        [
            Path.Combine(localAppData, "Microsoft", "WinGet", "Links", "ludusavi.exe"),
            Path.Combine(userProfile, "scoop", "shims", "ludusavi.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Ludusavi", "ludusavi.exe"),
        ];

        foreach (var path in common)
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    private static string SanitizeFileName(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(title.Length);
        foreach (char c in title)
        {
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }

        var cleaned = sb.ToString().Trim().Trim('.');
        return string.IsNullOrWhiteSpace(cleaned) ? "GameSave" : cleaned;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024 * 1024)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:0.1} MB", bytes / (1024.0 * 1024.0));
        }

        if (bytes >= 1024)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:0.0} KB", bytes / 1024.0);
        }

        return string.Format(CultureInfo.InvariantCulture, "{0} B", bytes);
    }
}
