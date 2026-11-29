using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Exoplanetes.Services;

internal sealed class LiveAlertAchievementPayload
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "achievement";

    [JsonPropertyName("source")]
    public string Source { get; set; } = "exoplanetes";

    [JsonPropertyName("appId")]
    public string AppId { get; set; } = string.Empty;

    [JsonPropertyName("game")]
    public string Game { get; set; } = string.Empty;

    [JsonPropertyName("achievementId")]
    public string AchievementId { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("iconPath")]
    public string IconPath { get; set; } = string.Empty;

    [JsonPropertyName("unlocked")]
    public bool Unlocked { get; set; }

    [JsonPropertyName("progress")]
    public int Progress { get; set; }

    [JsonPropertyName("maxProgress")]
    public int MaxProgress { get; set; }

    [JsonPropertyName("unlockTime")]
    public long UnlockTime { get; set; }

    /// <summary>Optional game cover; live-alerts uses it for the blurred card backdrop and accent tint.</summary>
    [JsonPropertyName("coverPath")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CoverPath { get; set; }

    /// <summary>Optional explicit tier (bronze/silver/gold/platinum). Left out so live-alerts derives it from rarity.</summary>
    [JsonPropertyName("tier")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Tier { get; set; }

    /// <summary>Optional global unlock percentage (0-100). Left out when unknown, since 0 would read as ultra-rare.</summary>
    [JsonPropertyName("rarity")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Rarity { get; set; }
}

/// <summary>
/// Game launched / closed, so live-alerts shows its Achievements tab only while a game runs.
/// </summary>
internal sealed class LiveAlertGamePayload
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "game";

    [JsonPropertyName("source")]
    public string Source { get; set; } = "exoplanetes";

    [JsonPropertyName("state")]
    public string State { get; set; } = "start";

    [JsonPropertyName("appId")]
    public string AppId { get; set; } = string.Empty;

    [JsonPropertyName("game")]
    public string Game { get; set; } = string.Empty;

    [JsonPropertyName("installDir")]
    public string InstallDir { get; set; } = string.Empty;

    [JsonPropertyName("pid")]
    public int Pid { get; set; }
}

[JsonSerializable(typeof(LiveAlertAchievementPayload))]
[JsonSerializable(typeof(LiveAlertGamePayload))]
internal sealed partial class LiveAlertsJsonContext : JsonSerializerContext;

/// <summary>
/// Emits achievement alerts to live-alerts via Win32 WM_COPYDATA (wakes Deep Sleep cleanly),
/// with localhost HTTP POST fallback to the live-alerts Bridge server.
/// </summary>
internal static partial class LiveAlertsIpcClient
{
    private const string LiveAlertsWindowClass = "Windhawk.LiveAlerts";
    private const uint WmCopyData = 0x004A;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint SendTimeoutMs = 1000;
    private static readonly IntPtr LiveAlertsMagic = new(0x4C414556); // 'LAEV'

    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(2),
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct CopyDataStruct
    {
        public IntPtr dwData;
        public int cbData;
        public IntPtr lpData;
    }

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial IntPtr SendMessageTimeoutW(
        IntPtr hWnd,
        uint msg,
        IntPtr wParam,
        ref CopyDataStruct lParam,
        uint fuFlags,
        uint uTimeout,
        out IntPtr lpdwResult);

    public static async Task<bool> SendAchievementAlertAsync(
        LiveAlertAchievementPayload payload,
        bool allowHttpFallback,
        int bridgePort,
        CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(payload, LiveAlertsJsonContext.Default.LiveAlertAchievementPayload);
        var utf8Bytes = Encoding.UTF8.GetBytes(json);

        if (TrySendViaCopyData(utf8Bytes))
        {
            return true;
        }

        if (!allowHttpFallback)
        {
            return false;
        }

        return await TrySendViaHttpBridgeAsync(utf8Bytes, bridgePort, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<bool> SendGameEventAsync(
        LiveAlertGamePayload payload,
        bool allowHttpFallback,
        int bridgePort,
        CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(payload, LiveAlertsJsonContext.Default.LiveAlertGamePayload);
        var utf8Bytes = Encoding.UTF8.GetBytes(json);

        if (TrySendViaCopyData(utf8Bytes))
        {
            return true;
        }

        if (!allowHttpFallback)
        {
            return false;
        }

        return await TrySendViaHttpBridgeAsync(utf8Bytes, bridgePort, cancellationToken).ConfigureAwait(false);
    }

    private static bool TrySendViaCopyData(byte[] utf8Bytes)
    {
        try
        {
            var hwnd = FindWindowW(LiveAlertsWindowClass, null);
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }

            var handle = GCHandle.Alloc(utf8Bytes, GCHandleType.Pinned);
            try
            {
                var cds = new CopyDataStruct
                {
                    dwData = LiveAlertsMagic,
                    cbData = utf8Bytes.Length,
                    lpData = handle.AddrOfPinnedObject(),
                };

                var result = SendMessageTimeoutW(
                    hwnd,
                    WmCopyData,
                    IntPtr.Zero,
                    ref cds,
                    SmtoAbortIfHung,
                    SendTimeoutMs,
                    out _);

                return result != IntPtr.Zero;
            }
            finally
            {
                handle.Free();
            }
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> TrySendViaHttpBridgeAsync(
        byte[] utf8Bytes,
        int bridgePort,
        CancellationToken cancellationToken)
    {
        try
        {
            int port = bridgePort is >= 1024 and <= 65535 ? bridgePort : 6469;
            using var content = new ByteArrayContent(utf8Bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json")
            {
                CharSet = "utf-8",
            };

            using var response = await SharedHttp
                .PostAsync($"http://127.0.0.1:{port}/event", content, cancellationToken)
                .ConfigureAwait(false);

            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }
}
