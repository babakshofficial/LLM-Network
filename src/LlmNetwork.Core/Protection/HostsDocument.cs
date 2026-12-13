namespace LlmNetwork;

/// <summary>Adds and strips the block of hosts entries this app owns, leaving every other line untouched.</summary>
internal static class HostsDocument
{
    // Keep the existing markers so upgrades can clean up entries written by ClaudeGuard.
    public const string Begin = "# >>> ClaudeGuard";
    public const string End = "# <<< ClaudeGuard";

    public static List<string> Render(string[] lines, bool enabled, IEnumerable<string> domains)
    {
        var result = WithoutOwnedEntries(lines);
        if (enabled)
        {
            result.Add(Begin);
            result.AddRange(domains.Select(domain => $"0.0.0.0 {domain}"));
            result.Add(End);
        }
        return result;
    }

    public static List<string> WithoutOwnedEntries(string[] lines)
    {
        var result = new List<string>();
        for (var index = 0; index < lines.Length; index++)
        {
            if (lines[index].Trim() == Begin)
            {
                var end = Array.FindIndex(lines, index + 1, line => line.Trim() == End || line.Trim() == Begin);
                if (end >= 0 && lines[end].Trim() == End)
                {
                    index = end;
                    continue;
                }
            }
            result.Add(lines[index]);
        }
        return result;
    }
}
