namespace LlmNetwork;

/// <summary>The comment lines around the hosts entries this app owns.</summary>
internal sealed record HostsMarkers(string Begin, string End)
{
    /// <summary>Windows keeps the identifiers its earlier releases wrote, so upgrades still clean them up.</summary>
    public static HostsMarkers Windows { get; } = new("# >>> ClaudeGuard", "# <<< ClaudeGuard");

    public static HostsMarkers Unix { get; } = new("# >>> LLM-Network", "# <<< LLM-Network");
}

/// <summary>Adds and strips the block of hosts entries this app owns, leaving every other line untouched.</summary>
internal static class HostsDocument
{
    public static List<string> Render(string[] lines, bool enabled, IEnumerable<string> domains, HostsMarkers? markers = null)
    {
        markers ??= HostsMarkers.Windows;
        var result = WithoutOwnedEntries(lines, markers);
        if (enabled)
        {
            result.Add(markers.Begin);
            result.AddRange(domains.Select(domain => $"0.0.0.0 {domain}"));
            result.Add(markers.End);
        }
        return result;
    }

    public static List<string> WithoutOwnedEntries(string[] lines, HostsMarkers? markers = null)
    {
        var (begin, end) = markers ?? HostsMarkers.Windows;
        var result = new List<string>();
        for (var index = 0; index < lines.Length; index++)
        {
            if (lines[index].Trim() == begin)
            {
                var close = Array.FindIndex(lines, index + 1, line => line.Trim() == end || line.Trim() == begin);
                if (close >= 0 && lines[close].Trim() == end)
                {
                    index = close;
                    continue;
                }
            }
            result.Add(lines[index]);
        }
        return result;
    }
}
