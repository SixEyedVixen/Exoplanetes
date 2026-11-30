using System.Globalization;

namespace Exoplanetes.Services;

/// <summary>
/// One line per Silent + close decision (owned? game running? shutdown sent?), so "Steam didn't close" can be
/// diagnosed afterwards. %LOCALAPPDATA%\Exoplanetes\steam-lifecycle.log; for the packaged Command Palette extension
/// Windows redirects it to %LOCALAPPDATA%\Packages\&lt;package&gt;\LocalCache\Local\Exoplanetes\steam-lifecycle.log.
/// Rolled over at 256 KB (one .old file kept).
/// </summary>
internal static class SteamLifecycleLog
{
    private const long MaxBytes = 256 * 1024;
    private static readonly Lock WriteLock = new();

    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Exoplanetes",
        "steam-lifecycle.log");

    public static void Write(string message)
    {
        try
        {
            var line = string.Create(
                CultureInfo.InvariantCulture,
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{Environment.ProcessId}] {message}{Environment.NewLine}");

            lock (WriteLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                var info = new FileInfo(LogPath);
                if (info.Exists && info.Length > MaxBytes)
                {
                    File.Move(LogPath, LogPath + ".old", overwrite: true);
                }

                File.AppendAllText(LogPath, line);
            }
        }
        catch
        {
            // Logging is diagnostic only.
        }
    }
}
