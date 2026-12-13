namespace AiFortress;

/// <summary>
/// The system time zone on Linux and macOS, as IANA IDs. Allowed zones stored as Windows IDs are offered as the IANA
/// zone for the chosen country (Eastern Standard Time becomes America/Toronto in Canada). Setting a zone uses
/// timedatectl on Linux or systemsetup on macOS, and otherwise relinks /etc/localtime.
/// </summary>
internal sealed class UnixTimeZoneService(
    ICommandRunner commands,
    UnixRoot root,
    Func<string, bool> hasCommand,
    string zoneInfoDirectory = "/usr/share/zoneinfo",
    Func<string>? readSystemId = null,
    bool macOS = false) : ITimeZoneService
{
    // /usr/share/zoneinfo on macOS is a link to this; /etc/localtime points here directly.
    private const string MacZoneDatabase = "/var/db/timezone/zoneinfo";

    public string CurrentId() => readSystemId?.Invoke() ?? ReadSystemId();

    public IReadOnlyList<TimeZoneOption> Offer(IEnumerable<string> allowed, string countryCode) => allowed
        .Select(id => TimeZoneIds.ToIana(id, countryCode))
        .OfType<string>()
        .Where(HasZoneData)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Select(id => new TimeZoneOption(id, id))
        .ToArray();

    public bool IsKnown(string id) => TimeZoneIds.ToIana(id, "001") is { } iana && HasZoneData(iana);

    public async Task SetAsync(string id)
    {
        var iana = TimeZoneIds.ToIana(id, "001");
        if (iana is null || !HasZoneData(iana))
            throw new TimeZoneNotFoundException(id);

        if (root.IsSystem && macOS && hasCommand("systemsetup"))
        {
            UnixCommands.EnsureSuccess(await commands.RunAsync("systemsetup", ["-settimezone", iana]));
        }
        else if (root.IsSystem && !macOS && hasCommand("timedatectl"))
        {
            UnixCommands.EnsureSuccess(await commands.RunAsync("timedatectl", ["set-timezone", iana]));
        }
        else
        {
            var localtime = root.Map("/etc/localtime");
            Directory.CreateDirectory(Path.GetDirectoryName(localtime)!);
            var link = localtime + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.CreateSymbolicLink(link, Path.Combine(macOS ? MacZoneDatabase : zoneInfoDirectory, iana));
            File.Move(link, localtime, overwrite: true);
            if (!macOS)
                File.WriteAllText(root.Map("/etc/timezone"), iana + "\n");
        }

        var actual = CurrentId();
        if (!TimeZoneIds.Canonical(actual).Equals(TimeZoneIds.Canonical(iana), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(actual);
    }

    private bool HasZoneData(string iana) =>
        !iana.Contains("..", StringComparison.Ordinal) && File.Exists(Path.Combine(zoneInfoDirectory, iana));

    private string ReadSystemId()
    {
        if (!root.IsSystem)
            return ReadLinkedId(root.Map("/etc/localtime")) ?? "localtime";

        TimeZoneInfo.ClearCachedData();
        var id = TimeZoneInfo.Local.Id;
        if (IsIana(id))
            return id;

        // .NET reports "localtime" when /etc/localtime is a copy rather than a link into the zone database.
        if (macOS && hasCommand("systemsetup"))
        {
            // Prints "Time Zone: Europe/Berlin".
            var result = commands.RunAsync("systemsetup", ["-gettimezone"]).GetAwaiter().GetResult();
            var reported = result.Output.Split(':', 2) is [_, var value] ? value.Trim() : "";
            if (result.ExitCode == 0 && IsIana(reported))
                return reported;
        }
        if (!macOS && hasCommand("timedatectl"))
        {
            var result = commands.RunAsync("timedatectl", ["show", "--property=Timezone", "--value"]).GetAwaiter().GetResult();
            if (result.ExitCode == 0 && result.Output.Trim() is { } reported && IsIana(reported))
                return reported;
        }
        try
        {
            var configured = File.ReadLines(root.Map("/etc/timezone")).FirstOrDefault()?.Trim();
            if (configured is not null && IsIana(configured))
                return configured;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        return id;
    }

    private static bool IsIana(string id) => TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out _);

    /// <summary>The zone a /etc/localtime link points at, e.g. Europe/Berlin for .../zoneinfo/Europe/Berlin.</summary>
    private static string? ReadLinkedId(string localtime)
    {
        var target = new FileInfo(localtime).LinkTarget;
        var marker = target?.IndexOf("zoneinfo/", StringComparison.Ordinal) ?? -1;
        return marker < 0 ? null : target![(marker + "zoneinfo/".Length)..];
    }
}
