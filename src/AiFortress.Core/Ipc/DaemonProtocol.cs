using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AiFortress;

/// <summary>
/// The background service's control protocol: one JSON object per line over a Unix domain socket. Each request gets
/// a response with the same <see cref="DaemonRequest.Id"/>; a subscribed connection also receives unsolicited
/// responses with Id 0 whenever the state changes.
/// </summary>
internal static class DaemonProtocol
{
    public const string GetState = "state";
    public const string Subscribe = "subscribe";
    public const string CheckNow = "check";
    public const string SaveSettings = "save";
    public const string SetTimeZone = "set-time-zone";
    public const string Shutdown = "shutdown";
    public const string Resume = "resume";

    public const string NotAuthorized = "NotAuthorized";

    /// <summary>Commands that change settings, the system or the service, so they need an administrator.</summary>
    public static readonly IReadOnlySet<string> Privileged = new HashSet<string>(StringComparer.Ordinal)
    {
        CheckNow, SaveSettings, SetTimeZone, Shutdown, Resume
    };

    public static string DefaultSocketPath =>
        OperatingSystem.IsMacOS() ? "/var/run/llm-network/ctl.sock" : "/run/llm-network/ctl.sock";

    public static JsonSerializerOptions Json { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);
}

internal sealed record DaemonRequest(int Id, string Command, AppConfig? Config = null, string? TimeZone = null);

internal sealed record DaemonResponse(int Id, bool Ok, string? Error = null, bool Result = false, DaemonState? State = null);

/// <summary>Everything a tray app shows. <see cref="Running"/> is false after Exit until the tray resumes protection.</summary>
internal sealed record DaemonState(
    bool Running,
    bool Checking,
    bool CanModify,
    string StatusKey,
    StatusTone Tone,
    AppConfig Config,
    CheckResult? Last,
    IReadOnlyList<ActivityRecord> Activity,
    IReadOnlyList<TimeZoneOption> TimeZones,
    IReadOnlyList<string> Services);

/// <summary>An activity entry with its arguments already turned into text, so it survives serialization.</summary>
internal sealed record ActivityRecord(DateTimeOffset Time, string Key, string[] Arguments)
{
    public static ActivityRecord From(ActivityEntry entry) => new(entry.Time, entry.Key,
        entry.Arguments.Select(argument => Convert.ToString(argument, CultureInfo.InvariantCulture) ?? "").ToArray());

    public ActivityEntry ToEntry() => new(Time, Key, [.. Arguments]);
}
