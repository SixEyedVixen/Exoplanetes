using System.Security.Cryptography;
using System.Text;

namespace Exoplanetes.Helpers;

/// <summary>
/// Safe writes for files the extension and the launcher both use, possibly at the same time:
/// <list type="bullet">
/// <item><see cref="WriteAllTextAtomic"/>: write a uniquely named temp file, then replace the target in one step,
/// so a reader never sees half a file. Retries briefly while the other process has the target open.</item>
/// <item><see cref="Lock"/>: a per-file named mutex (same Windows session) held around read-modify-write, so two
/// processes never overwrite each other's changes. The stores reload the file when its write time changed.</item>
/// </list>
/// </summary>
internal static partial class SharedFile
{
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(5);

    public static void WriteAllTextAtomic(string path, string contents)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmpPath = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tmpPath, contents);
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(tmpPath, path, overwrite: true);
                    return;
                }
                catch (Exception ex) when (attempt < 10 && ex is IOException or UnauthorizedAccessException)
                {
                    // The other app is reading the file right now; it only holds it for a moment.
                    Thread.Sleep(50);
                }
            }
        }
        finally
        {
            try
            {
                if (File.Exists(tmpPath))
                {
                    File.Delete(tmpPath);
                }
            }
            catch
            {
                // Leftover temp file is harmless.
            }
        }
    }

    /// <summary>
    /// Cross-process lock for one data file. Never throws: if the lock can't be taken in 5 seconds the caller
    /// carries on unlocked (a stuck other process must not block launching a game).
    /// </summary>
    public static IDisposable Lock(string path)
    {
        Mutex? mutex = null;
        try
        {
            mutex = new Mutex(false, MutexName(path));
            bool acquired;
            try
            {
                acquired = mutex.WaitOne(LockTimeout);
            }
            catch (AbandonedMutexException)
            {
                // The other process exited while holding it; the file itself is replaced atomically, so it is intact.
                acquired = true;
            }

            if (acquired)
            {
                return new Releaser(mutex);
            }
        }
        catch
        {
            // Named objects unavailable: continue without the cross-process lock.
        }

        mutex?.Dispose();
        return new Releaser(null);
    }

    internal static string MutexName(string path)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch
        {
            full = path;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(full.ToUpperInvariant()));
        return $"Local\\Exoplanetes.Data.{Convert.ToHexString(hash, 0, 12)}";
    }

    private sealed partial class Releaser(Mutex? mutex) : IDisposable
    {
        private Mutex? _mutex = mutex;

        public void Dispose()
        {
            var m = Interlocked.Exchange(ref _mutex, null);
            if (m is null)
            {
                return;
            }

            try
            {
                m.ReleaseMutex();
            }
            catch
            {
                // Not owned (timeout path) or already released.
            }

            m.Dispose();
        }
    }
}
