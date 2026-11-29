namespace Exoplanetes.Models;

internal sealed class ManualGameEntry
{
    public string TargetPath { get; set; } = string.Empty;
    public string? WorkingDir { get; set; }
    public string? DefaultTitle { get; set; }
    public long AddedUnix { get; set; }
}
