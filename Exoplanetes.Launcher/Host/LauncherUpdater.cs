using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Exoplanetes.Services;

namespace Exoplanetes.Launcher.Host;

/// <summary>
/// "Update now" for a launcher installed with the Inno Setup installer: downloads that release's
/// ExoplanetesLauncher-Setup-&lt;arch&gt;.exe from GitHub and runs it silently; the installer closes this copy,
/// replaces the files and starts the new version. A portable (zip) copy only gets the release link.
/// </summary>
internal static class LauncherUpdater
{
    public static string Arch => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";

    public static string InstallerFileName => $"ExoplanetesLauncher-Setup-{Arch}.exe";

    /// <summary>True when this exe sits in a folder the installer manages (it leaves unins000.exe there).</summary>
    public static bool IsInstalledCopy
    {
        get
        {
            try
            {
                var dir = Path.GetDirectoryName(Environment.ProcessPath);
                return !string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, "unins000.exe"));
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public static bool CanInstall(UpdateInfo? info) =>
        info is not null && IsInstalledCopy && UpdateChecker.FindAsset(info, InstallerFileName) is not null;

    /// <summary>
    /// Downloads the installer for <paramref name="info"/> and starts it silently. Returns null when the installer
    /// is running (the caller then exits), otherwise an error message.
    /// </summary>
    public static async Task<string?> DownloadAndStartInstallerAsync(UpdateInfo info, CancellationToken cancellationToken = default)
    {
        var asset = UpdateChecker.FindAsset(info, InstallerFileName);
        if (asset is null)
        {
            return $"The release has no {InstallerFileName}. Download it from the release page instead.";
        }

        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "Exoplanetes-update");
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, $"ExoplanetesLauncher-Setup-{Arch}-{UpdateChecker.FormatVersion(info.Version)}.exe");
            var partial = target + ".download";

            using (var http = UpdateChecker.CreateHttpClient())
            {
                http.Timeout = TimeSpan.FromMinutes(10);
                using var response = await http.GetAsync(new Uri(asset.DownloadUrl), HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    return $"Download failed (GitHub answered {(int)response.StatusCode}).";
                }

                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using (var file = File.Create(partial))
                {
                    await source.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
                }
            }

            if (asset.Size > 0 && new FileInfo(partial).Length != asset.Size)
            {
                File.Delete(partial);
                return "The download was incomplete. Try again, or get the installer from the release page.";
            }

            File.Move(partial, target, overwrite: true);

            // /VERYSILENT: no wizard; /SUPPRESSMSGBOXES: no prompts; /NORESTART: never reboot. The installer stops
            // the running launcher itself and starts the new one when it is done (see installer\ExoplanetesLauncher.iss).
            using var process = Process.Start(new ProcessStartInfo(target, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART")
            {
                UseShellExecute = true,
            });
            return process is null ? "Could not start the installer." : null;
        }
        catch (OperationCanceledException)
        {
            return "The download was cancelled.";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return $"Update failed: {ex.Message}";
        }
    }
}
