namespace Exoplanetes.Services;

/// <summary>
/// The follow-on part of session tracking, kept free of real processes so it can be unit tested: wait for one
/// process to exit, then look (every few seconds, for a short window) for the next one from the same folder
/// (launcher -> anti-cheat wrapper -> game client), and so on. Returns when the last one exited.
/// </summary>
internal static class ProcessChainWaiter
{
    /// <param name="waitForFirst">Waits for the first process to exit (and releases it).</param>
    /// <param name="findNext">Looks once for another running process; returns a "wait for its exit" step, or null.</param>
    /// <param name="clock">Current time in Unix seconds.</param>
    /// <param name="delay">Delay used between looks (Task.Delay in production).</param>
    /// <param name="window">How long to keep looking after a process exited.</param>
    /// <param name="poll">Time between two looks.</param>
    /// <returns>Unix seconds at which the last process of the chain exited.</returns>
    public static async Task<long> WaitForChainAsync(
        Func<Task> waitForFirst,
        Func<Func<Task>?> findNext,
        Func<long> clock,
        Func<TimeSpan, Task> delay,
        TimeSpan window,
        TimeSpan poll)
    {
        ArgumentNullException.ThrowIfNull(waitForFirst);
        ArgumentNullException.ThrowIfNull(findNext);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(delay);

        var waitCurrent = waitForFirst;
        while (true)
        {
            try
            {
                await waitCurrent().ConfigureAwait(false);
            }
            catch
            {
                // Exit wait errors (access denied, already gone) count as "exited".
            }

            var endedUnix = clock();
            var next = await FindFollowOnAsync(findNext, delay, window, poll).ConfigureAwait(false);
            if (next is null)
            {
                return endedUnix;
            }

            waitCurrent = next;
        }
    }

    /// <summary>Looks for a follow-on process right away, then every <paramref name="poll"/> until <paramref name="window"/> is used up.</summary>
    public static async Task<Func<Task>?> FindFollowOnAsync(
        Func<Func<Task>?> findNext,
        Func<TimeSpan, Task> delay,
        TimeSpan window,
        TimeSpan poll)
    {
        ArgumentNullException.ThrowIfNull(findNext);
        ArgumentNullException.ThrowIfNull(delay);

        var waited = TimeSpan.Zero;
        while (true)
        {
            var next = findNext();
            if (next is not null)
            {
                return next;
            }

            if (waited >= window)
            {
                return null;
            }

            await delay(poll).ConfigureAwait(false);
            waited += poll;
        }
    }

    /// <summary>
    /// End of a Steam session: the later of "last game process exited" and "Steam cleared the app's Running flag".
    /// Either may be unknown (no process found / flag already clear when checked).
    /// </summary>
    public static long SessionEnd(long? processesEndedUnix, long? steamStoppedUnix, long nowUnix)
    {
        if (processesEndedUnix is null && steamStoppedUnix is null)
        {
            return nowUnix;
        }

        return Math.Max(processesEndedUnix ?? long.MinValue, steamStoppedUnix ?? long.MinValue);
    }
}
