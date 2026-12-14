namespace LlmNetwork;

/// <summary>
/// Compares time zone IDs from Windows ("Pacific Standard Time") and IANA ("America/Los_Angeles") systems.
/// Settings keep the Windows IDs they have always stored; Linux and macOS report IANA IDs. Both are reduced to the
/// Windows ID, so "America/Toronto" satisfies "Eastern Standard Time" exactly as the same clock setting does on
/// Windows. The mapping comes from ICU's CLDR data, which .NET uses on every platform.
/// </summary>
internal static class TimeZoneIds
{
    /// <summary>The Windows ID for an IANA ID; any other value, including a Windows ID, is returned trimmed.</summary>
    public static string Canonical(string id)
    {
        var trimmed = id.Trim();
        return TimeZoneInfo.TryConvertIanaIdToWindowsId(trimmed, out var windowsId) ? windowsId : trimmed;
    }

    public static bool Matches(string current, IEnumerable<string> allowed)
    {
        var key = Canonical(current);
        return allowed.Any(id => Canonical(id).Equals(key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The IANA ID a Windows ID stands for in a country, e.g. "Eastern Standard Time" is America/Toronto in CA and
    /// America/New_York in US. IANA IDs pass through unchanged, including ones ICU no longer maps to a Windows ID but
    /// this system has data for; null when there is no mapping.
    /// </summary>
    public static string? ToIana(string id, string countryCode)
    {
        var trimmed = id.Trim();
        if (TimeZoneInfo.TryConvertIanaIdToWindowsId(trimmed, out _))
            return trimmed;
        if (!OperatingSystem.IsWindows() && trimmed.Contains('/') &&
            TimeZoneInfo.TryFindSystemTimeZoneById(trimmed, out var zone) && zone.HasIanaId)
            return trimmed;
        return TimeZoneInfo.TryConvertWindowsIdToIanaId(trimmed, countryCode, out var iana) ? iana : null;
    }
}
