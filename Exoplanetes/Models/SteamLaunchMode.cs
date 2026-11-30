namespace Exoplanetes.Models;

/// <summary>How Steam games are started.</summary>
internal enum SteamLaunchMode
{
    /// <summary>steam://rungameid/ URI. Can bring the Steam window forward.</summary>
    Normal = 0,

    /// <summary>steam.exe -silent -applaunch. Steam stays in the tray.</summary>
    Silent = 1,

    /// <summary>
    /// Like <see cref="Silent"/>, and when Exoplanetes had to start Steam for the game,
    /// Steam is shut down again once the game has closed and cloud saves have synced.
    /// </summary>
    SilentCloseAfter = 2,
}

internal static class SteamLaunchModeExtensions
{
    public const string NormalValue = "normal";
    public const string SilentValue = "silent";
    public const string SilentCloseAfterValue = "silent-close";

    public static string ToStorageValue(this SteamLaunchMode mode) => mode switch
    {
        SteamLaunchMode.Normal => NormalValue,
        SteamLaunchMode.SilentCloseAfter => SilentCloseAfterValue,
        _ => SilentValue,
    };

    public static SteamLaunchMode Parse(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        NormalValue => SteamLaunchMode.Normal,
        SilentCloseAfterValue => SteamLaunchMode.SilentCloseAfter,
        _ => SteamLaunchMode.Silent,
    };

    public static string ToDisplayLabel(this SteamLaunchMode mode) => mode switch
    {
        SteamLaunchMode.Normal => "Normal (steam:// link)",
        SteamLaunchMode.SilentCloseAfter => "Silent, close Steam after playing",
        _ => "Silent (skip Steam window)",
    };

    public static bool IsSilent(this SteamLaunchMode mode) => mode != SteamLaunchMode.Normal;

    public static SteamLaunchMode Next(this SteamLaunchMode mode) => mode switch
    {
        SteamLaunchMode.Normal => SteamLaunchMode.Silent,
        SteamLaunchMode.Silent => SteamLaunchMode.SilentCloseAfter,
        _ => SteamLaunchMode.Normal,
    };
}
