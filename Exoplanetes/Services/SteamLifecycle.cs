using System.Diagnostics;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using Microsoft.Win32;

namespace Exoplanetes.Services;

/// <summary>
/// Knows whether the Steam client is running, whether Exoplanetes started it (so it may close it again),
/// and reads Steam's per-app registry state (HKCU\Software\Valve\Steam\Apps\{appid}\Running / Updating).
/// Nothing here kills Steam: shutting it down always goes through "steam.exe -shutdown".
/// </summary>
internal static class SteamLifecycle
{
    /// <summary>Longest wait for Steam Cloud to finish writing after a game closes.</summary>
    public const int CloudSyncTimeoutSeconds = 20;

    private const string SteamKeyPath = @"Software\Valve\Steam";

    // Shared by the Command Palette extension and the standalone launcher. A named kernel object (not a file)
    // because the packaged extension's AppData writes are virtualized and the launcher would never see them.
    // It exists only while an Exoplanetes process holds a handle, so a crash or restart can only ever make
    // Exoplanetes forget ownership (Steam then stays open), never wrongly claim it.
    private const string OwnershipMapName = @"Local\Exoplanetes.SteamOwned";
    private const int OwnershipMapSize = 16;

    private static readonly Lock OwnershipLock = new();
    private static MemoryMappedFile? _ownershipMap;

    // Steam account ids are SteamID64 minus this base.
    private const ulong SteamId64Base = 76561197960265728UL;

    /// <summary>
    /// True when Steam's registry says it is running (ActiveProcess\pid) and that process is still steam.exe.
    /// </summary>
    public static bool IsSteamRunning() => GetSteamPid() > 0;

    /// <summary>The live Steam client pid, or 0 when Steam is not running.</summary>
    public static int GetSteamPid()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(SteamKeyPath + @"\ActiveProcess");
            var pid = ReadInt(key, "pid");
            if (pid <= 0)
            {
                return 0;
            }

            using var process = Process.GetProcessById(pid);
            return string.Equals(process.ProcessName, "steam", StringComparison.OrdinalIgnoreCase) && !process.HasExited
                ? pid
                : 0;
        }
        catch
        {
            // Pid no longer exists, or access denied.
            return 0;
        }
    }

    /// <summary>The app id Steam reports as running (0 when none).</summary>
    public static uint GetRunningAppId()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(SteamKeyPath);
            var value = ReadInt(key, "RunningAppID");
            return value > 0 ? (uint)value : 0;
        }
        catch
        {
            return 0;
        }
    }

    public static bool IsAppRunning(string appId) => ReadAppFlag(appId, "Running");

    public static bool IsAppUpdating(string appId) => ReadAppFlag(appId, "Updating");

    private static bool ReadAppFlag(string appId, string name)
    {
        if (!IsNumericAppId(appId))
        {
            return false;
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"{SteamKeyPath}\Apps\{appId}");
            return ReadInt(key, name) == 1;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// The first app Steam flags as running (Apps\{id}\Running = 1), or null. Unlike RunningAppID this is cleared per
    /// app when its processes exit, so a stale RunningAppID can't keep Steam open after the last game closed.
    /// </summary>
    public static string? FindRunningApp()
    {
        try
        {
            using var apps = Registry.CurrentUser.OpenSubKey(SteamKeyPath + @"\Apps");
            if (apps is null)
            {
                return null;
            }

            foreach (var name in apps.GetSubKeyNames())
            {
                using var app = apps.OpenSubKey(name);
                if (ReadInt(app, "Running") == 1)
                {
                    return name;
                }
            }
        }
        catch
        {
            // Treat as nothing running.
        }

        return null;
    }

    public static bool IsNumericAppId(string? appId) =>
        !string.IsNullOrWhiteSpace(appId) && appId.All(char.IsAsciiDigit);

    private static int ReadInt(RegistryKey? key, string name)
    {
        return key?.GetValue(name) switch
        {
            int i => i,
            long l => (int)l,
            string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => 0,
        };
    }

    // ---------------------------------------------------------------- ownership marker

    /// <summary>
    /// Records that Exoplanetes is cold-starting Steam. The Steam pid is filled in later by
    /// <see cref="ConfirmOwnership"/>, once Steam has come up (steam.exe may restart itself to update first).
    /// </summary>
    public static void MarkStartingSteam()
    {
        lock (OwnershipLock)
        {
            try
            {
                _ownershipMap ??= MemoryMappedFile.CreateOrOpen(OwnershipMapName, OwnershipMapSize);
                using var view = _ownershipMap.CreateViewAccessor(0, OwnershipMapSize);
                view.Write(0, 0); // pid: pending
                view.Write(8, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                SteamLifecycleLog.Write("Steam was closed: cold-starting it, ownership pending");
            }
            catch (Exception ex)
            {
                // Without the marker Steam is simply left running.
                SteamLifecycleLog.Write("Could not create the ownership marker: " + ex.Message);
            }
        }
    }

    /// <summary>
    /// Fills in the Steam pid of a pending marker (written by <see cref="MarkStartingSteam"/> in this or another
    /// Exoplanetes process). Call once the game is confirmed running, so Steam is fully up.
    /// </summary>
    public static void ConfirmOwnership()
    {
        lock (OwnershipLock)
        {
            if (!TryOpenMarkerLocked())
            {
                SteamLifecycleLog.Write("Game running; no ownership marker (Steam was already running, or Exoplanetes restarted)");
                return;
            }

            try
            {
                using var view = _ownershipMap!.CreateViewAccessor(0, OwnershipMapSize);
                var marked = view.ReadInt32(0);
                if (marked == 0)
                {
                    var pid = GetSteamPid();
                    if (pid > 0)
                    {
                        view.Write(0, pid);
                    }

                    SteamLifecycleLog.Write($"Game running; Steam pid {pid} recorded as started by Exoplanetes");
                }
                else
                {
                    SteamLifecycleLog.Write($"Game running; ownership marker already {marked} (Steam pid now {GetSteamPid()})");
                }
            }
            catch (Exception ex)
            {
                // Ignore; ownership just stays pending.
                SteamLifecycleLog.Write("Could not confirm ownership: " + ex.Message);
            }
        }
    }

    /// <summary>
    /// True when an Exoplanetes process started the Steam client that is running now.
    /// A Steam the user opened themselves (different pid) is never ours.
    /// </summary>
    public static bool OwnsRunningSteam()
    {
        var steamPid = GetSteamPid();
        if (steamPid <= 0)
        {
            return false;
        }

        lock (OwnershipLock)
        {
            if (!TryOpenMarkerLocked())
            {
                return false;
            }

            try
            {
                using var view = _ownershipMap!.CreateViewAccessor(0, OwnershipMapSize);
                return view.ReadInt32(0) == steamPid;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>Forgets ownership (Steam closed, or was shut down by us).</summary>
    public static void ReleaseOwnership()
    {
        lock (OwnershipLock)
        {
            if (!TryOpenMarkerLocked())
            {
                return;
            }

            try
            {
                using var view = _ownershipMap!.CreateViewAccessor(0, OwnershipMapSize);
                view.Write(0, -1); // released: never matches a real pid
            }
            catch
            {
                // Ignore.
            }
        }
    }

    private static bool TryOpenMarkerLocked()
    {
        if (_ownershipMap is not null)
        {
            return true;
        }

        try
        {
            // Hold the handle so the marker outlives the process that created it.
            _ownershipMap = MemoryMappedFile.OpenExisting(OwnershipMapName, MemoryMappedFileRights.ReadWrite);
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ---------------------------------------------------------------- launch / shutdown

    /// <summary>
    /// Builds "steam.exe -silent [-vrdisable] [-nojoy] -applaunch &lt;appid&gt; [args]". With <paramref name="coldStartFlags"/>
    /// the startup-only flags are added (they do nothing when Steam is already running). Null when steam.exe is missing.
    /// </summary>
    public static ProcessStartInfo? BuildSilentLaunch(string appId, string? args, bool coldStartFlags, bool noJoy)
    {
        if (!IsNumericAppId(appId))
        {
            return null;
        }

        var steamExe = FindSteamExe(out var steamRoot);
        if (steamExe is null)
        {
            return null;
        }

        var flags = "-silent";
        if (coldStartFlags)
        {
            flags += " -vrdisable";
            if (noJoy)
            {
                flags += " -nojoy";
            }
        }

        // Game arguments are passed through verbatim after the app id.
        var arguments = string.IsNullOrEmpty(args)
            ? $"{flags} -applaunch {appId}"
            : $"{flags} -applaunch {appId} {args}";

        var psi = new ProcessStartInfo
        {
            FileName = steamExe,
            Arguments = arguments,
            UseShellExecute = false,
            WorkingDirectory = steamRoot,
        };

        // If Steam starts here, it and every game or launcher it runs inherit this environment. With
        // NoDefaultCurrentDirectoryInExePath set (some shells and dev tools set it), launchers that start
        // "game.exe" from the game folder fail to find it: Paradox's launcher reports "spawn ck3.exe ENOENT".
        psi.Environment.Remove("NoDefaultCurrentDirectoryInExePath");
        return psi;
    }

    /// <summary>Asks Steam to exit cleanly ("steam.exe -shutdown"). Never kills it.</summary>
    public static bool RequestShutdown()
    {
        var steamExe = FindSteamExe(out var steamRoot);
        if (steamExe is null)
        {
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = steamExe,
                Arguments = "-shutdown",
                UseShellExecute = false,
                WorkingDirectory = steamRoot,
            };
            psi.Environment.Remove("NoDefaultCurrentDirectoryInExePath");
            using var process = Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            SteamLifecycleLog.Write("steam.exe -shutdown failed to start: " + ex.Message);
            return false;
        }
    }

    private static string? FindSteamExe(out string steamRoot)
    {
        steamRoot = GameUtilitiesService.FindSteamRoot() ?? string.Empty;
        if (string.IsNullOrEmpty(steamRoot))
        {
            return null;
        }

        var steamExe = Path.Combine(steamRoot, "steam.exe");
        return File.Exists(steamExe) ? steamExe : null;
    }

    // ---------------------------------------------------------------- session end

    /// <summary>
    /// Close-after mode, after a game session: if an Exoplanetes process started the running Steam client and no
    /// game is running any more, wait for the app to stop, give Steam Cloud a quiet period
    /// (remotecache.vdf unchanged for ~5 s, at most <see cref="CloudSyncTimeoutSeconds"/> s), then ask Steam to exit.
    /// </summary>
    public static async Task CloseOwnedSteamAfterSessionAsync(string appId)
    {
        try
        {
            SteamLifecycleLog.Write($"App {appId} session ended; checking whether to close Steam");
            if (!OwnsRunningSteam())
            {
                var steamPid = GetSteamPid();
                SteamLifecycleLog.Write(steamPid > 0
                    ? $"Leaving Steam open: running Steam (pid {steamPid}) was not started by Exoplanetes"
                    : "Steam is not running any more; nothing to close");
                if (steamPid <= 0)
                {
                    ReleaseOwnership();
                }

                return;
            }

            // The game's own process can exit a little before Steam clears Running.
            for (int i = 0; i < 60 && IsAppRunning(appId); i++)
            {
                await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }

            if (FindRunningApp() is { } stillRunning)
            {
                // Still playing this or another game: leave Steam alone.
                SteamLifecycleLog.Write($"Leaving Steam open: app {stillRunning} is still running (RunningAppID {GetRunningAppId()})");
                return;
            }

            await WaitForCloudQuietAsync(appId).ConfigureAwait(false);

            if (!OwnsRunningSteam())
            {
                SteamLifecycleLog.Write("Leaving Steam open: ownership changed while waiting for cloud sync");
                return;
            }

            if (FindRunningApp() is { } startedMeanwhile)
            {
                SteamLifecycleLog.Write($"Leaving Steam open: app {startedMeanwhile} started while waiting for cloud sync");
                return;
            }

            if (!RequestShutdown())
            {
                SteamLifecycleLog.Write("Leaving Steam open: steam.exe not found");
                return;
            }

            SteamLifecycleLog.Write($"Sent steam.exe -shutdown (Steam pid {GetSteamPid()})");
            for (int i = 0; i < 30; i++)
            {
                await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                if (!IsSteamRunning())
                {
                    SteamLifecycleLog.Write($"Steam exited {(i + 1) * 2} s after -shutdown");
                    ReleaseOwnership();
                    return;
                }
            }

            SteamLifecycleLog.Write("Steam still running 60 s after -shutdown (downloading or syncing?); left it");
            new Microsoft.CommandPalette.Extensions.Toolkit.ToastStatusMessage(
                "Steam is still open a minute after the game closed (it may be downloading or syncing). Exoplanetes left it running.").Show();
        }
        catch (Exception ex)
        {
            // Closing Steam is best effort and must never crash the extension host.
            SteamLifecycleLog.Write("Close-after failed: " + ex);
        }
    }

    private static async Task WaitForCloudQuietAsync(string appId)
    {
        var userData = GetUserDataDir();
        var remoteCache = userData is null ? null : Path.Combine(userData, appId, "remotecache.vdf");

        var started = DateTime.UtcNow;
        var quietSince = started;
        var lastWrite = ReadWriteTime(remoteCache);

        while ((DateTime.UtcNow - started).TotalSeconds < CloudSyncTimeoutSeconds)
        {
            await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            var current = ReadWriteTime(remoteCache);
            if (current != lastWrite)
            {
                lastWrite = current;
                quietSince = DateTime.UtcNow;
            }
            else if ((DateTime.UtcNow - quietSince).TotalSeconds >= 5)
            {
                return;
            }
        }
    }

    private static DateTime ReadWriteTime(string? path)
    {
        try
        {
            return path is not null && File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
        }
        catch
        {
            return DateTime.MinValue;
        }
    }

    // ---------------------------------------------------------------- account

    /// <summary>
    /// The signed-in Steam account from {SteamPath}\config\loginusers.vdf: the entry marked MostRecent "1", else the
    /// one matching the AutoLoginUser registry value, else the newest timestamp. Returns SteamID64, or null.
    /// </summary>
    public static ulong? GetCurrentSteamId64()
    {
        var steamRoot = GameUtilitiesService.FindSteamRoot();
        if (string.IsNullOrEmpty(steamRoot))
        {
            return null;
        }

        var path = Path.Combine(steamRoot, "config", "loginusers.vdf");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var root = VdfNode.Parse(File.ReadAllText(path));
            var users = root.GetNode("users") ?? root;

            string? autoLogin = null;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(SteamKeyPath);
                autoLogin = key?.GetValue("AutoLoginUser") as string;
            }
            catch
            {
                // Optional.
            }

            ulong? mostRecent = null;
            ulong? autoLoginMatch = null;
            ulong? newest = null;
            long newestTimestamp = long.MinValue;

            foreach (var (idText, user) in users.Children)
            {
                if (!user.IsObject
                    || !ulong.TryParse(idText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
                    || id <= SteamId64Base)
                {
                    continue;
                }

                if (user.GetString("MostRecent") == "1")
                {
                    mostRecent = id;
                }

                if (!string.IsNullOrEmpty(autoLogin)
                    && string.Equals(user.GetString("AccountName"), autoLogin, StringComparison.OrdinalIgnoreCase))
                {
                    autoLoginMatch = id;
                }

                _ = long.TryParse(user.GetString("timestamp"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ts);
                if (newest is null || ts > newestTimestamp)
                {
                    newest = id;
                    newestTimestamp = ts;
                }
            }

            return mostRecent ?? autoLoginMatch ?? newest;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The 32-bit account id used for userdata\{accountId} folders.</summary>
    public static uint? GetCurrentAccountId()
    {
        var id64 = GetCurrentSteamId64();
        return id64 is { } value && value > SteamId64Base ? (uint)(value - SteamId64Base) : null;
    }

    public static string? GetUserDataDir()
    {
        var steamRoot = GameUtilitiesService.FindSteamRoot();
        var accountId = GetCurrentAccountId();
        if (string.IsNullOrEmpty(steamRoot) || accountId is null)
        {
            return null;
        }

        var dir = Path.Combine(steamRoot, "userdata", accountId.Value.ToString(CultureInfo.InvariantCulture));
        return Directory.Exists(dir) ? dir : null;
    }
}
