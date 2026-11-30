namespace Exoplanetes.Models;

/// <summary>
/// How Epic Games Store games are started. Both go through the com.epicgames.launcher:// link, so the
/// launcher still handles sign-in, updates, cloud saves and anti-cheat; never the game's exe directly.
/// </summary>
/// <remarks>
/// There is no "close Epic after playing" mode: the Epic Games Launcher has no supported way to be asked
/// to quit from outside (no command-line switch or link action; closing its window only hides it to the
/// tray), and Exoplanetes never kills it, because it uploads cloud saves after a game exits.
/// </remarks>
internal enum EpicLaunchMode
{
    /// <summary>Plain launch link. The launcher may show its window.</summary>
    Normal = 0,

    /// <summary>Launch link with silent=true: the launcher stays in the tray unless it needs to show something.</summary>
    Silent = 1,
}

internal static class EpicLaunchModeExtensions
{
    public const string NormalValue = "normal";
    public const string SilentValue = "silent";

    private const string SilentQuery = "silent=true";

    public static string ToStorageValue(this EpicLaunchMode mode) =>
        mode == EpicLaunchMode.Normal ? NormalValue : SilentValue;

    public static EpicLaunchMode Parse(string? raw) =>
        string.Equals(raw?.Trim(), NormalValue, StringComparison.OrdinalIgnoreCase)
            ? EpicLaunchMode.Normal
            : EpicLaunchMode.Silent;

    public static string ToDisplayLabel(this EpicLaunchMode mode) =>
        mode == EpicLaunchMode.Normal ? "Normal (may show the Epic window)" : "Silent (Epic stays in the tray)";

    public static EpicLaunchMode Toggle(this EpicLaunchMode mode) =>
        mode == EpicLaunchMode.Normal ? EpicLaunchMode.Silent : EpicLaunchMode.Normal;

    /// <summary>
    /// The launch link for <paramref name="mode"/>: com.epicgames.launcher://apps/{namespace}%3A{catalogItemId}%3A{appName}?action=launch,
    /// with &amp;silent=true added for <see cref="EpicLaunchMode.Silent"/>. Accepts links cached with or without the silent flag.
    /// </summary>
    public static string ApplyTo(this EpicLaunchMode mode, string launchUri)
    {
        if (string.IsNullOrEmpty(launchUri)
            || !launchUri.StartsWith("com.epicgames.launcher:", StringComparison.OrdinalIgnoreCase))
        {
            return launchUri;
        }

        var queryStart = launchUri.IndexOf('?', StringComparison.Ordinal);
        var path = queryStart < 0 ? launchUri : launchUri[..queryStart];
        var query = queryStart < 0 ? [] : launchUri[(queryStart + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries);

        var parts = query
            .Where(p => !p.StartsWith("silent=", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (!parts.Any(p => p.StartsWith("action=", StringComparison.OrdinalIgnoreCase)))
        {
            parts.Insert(0, "action=launch");
        }

        if (mode == EpicLaunchMode.Silent)
        {
            parts.Add(SilentQuery);
        }

        return path + "?" + string.Join('&', parts);
    }
}
