using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace LlmNetwork;

/// <summary>
/// Blocks outbound traffic with pf, in an anchor below "com.apple/" that the stock /etc/pf.conf already evaluates,
/// so pf.conf is never edited. pf is switched on with a reference-counted token (pfctl -E) that is released again on
/// removal, so pf stays on if something else enabled it too. Every protocol is blocked, which also covers QUIC.
/// </summary>
/// <param name="runtimeDirectory">
/// Holds the token. It must be cleared at boot, like /var/run: pf starts disabled after a restart and the old token
/// is gone, so a token surviving a reboot would stop pf from being enabled again.
/// </param>
internal sealed partial class PfAnchorFirewall(ICommandRunner commands, UnixRoot root, string runtimeDirectory) : IFirewallController
{
    internal const string Anchor = "com.apple/llm-network";
    internal const string TableName = "llm_network";
    internal const string TokenFileName = "pf-token";

    private string TokenPath => root.Map(Path.Combine(runtimeDirectory, TokenFileName));

    public async Task<FirewallQuery> QueryAsync()
    {
        var result = await commands.RunAsync("pfctl", ["-a", Anchor, "-s", "rules"]);
        if (result.ExitCode != 0)
            return new FirewallQuery(false, new CommandFailedException(result));
        // pfctl writes warnings such as "No ALTQ support in kernel" to stderr; the rules are on stdout. A held pf
        // reference is part of the layer too, so it counts as present until removal releases it.
        var rules = result.Output.Split('\n').Any(line => line.TrimStart().StartsWith("block", StringComparison.Ordinal));
        return new FirewallQuery(rules || File.Exists(TokenPath));
    }

    public async Task ApplyAsync(IReadOnlyList<IPAddress> addresses, bool replaceExisting)
    {
        // Loading a ruleset into the anchor replaces its rules and tables in one step.
        UnixCommands.EnsureSuccess(await commands.RunAsync("pfctl", ["-a", Anchor, "-f", "-"], BuildRules(addresses)));
        if (File.Exists(TokenPath))
            return;
        var enabled = await commands.RunAsync("pfctl", ["-E"]);
        UnixCommands.EnsureSuccess(enabled);
        // "Token : 1234" is printed to stderr, so it may be in either stream.
        var token = TokenPattern().Match(enabled.Message + "\n" + enabled.Output);
        if (!token.Success)
            throw new InvalidOperationException("pfctl -E did not return a reference token.");
        Directory.CreateDirectory(Path.GetDirectoryName(TokenPath)!);
        File.WriteAllText(TokenPath, token.Groups[1].Value);
    }

    public async Task RemoveAsync()
    {
        UnixCommands.EnsureSuccess(await commands.RunAsync("pfctl", ["-a", Anchor, "-F", "all"]));
        if (!File.Exists(TokenPath))
            return;
        // The rules are already gone; failing to release the reference only leaves pf itself enabled.
        await commands.RunAsync("pfctl", ["-X", File.ReadAllText(TokenPath).Trim()]);
        File.Delete(TokenPath);
    }

    internal static string BuildRules(IReadOnlyList<IPAddress> addresses)
    {
        var rules = new StringBuilder();
        rules.Append("table <").Append(TableName).Append("> const { ")
            .Append(string.Join(", ", addresses.Select(ip => ip.ToString()))).Append(" }\n");
        rules.Append("block return out quick from any to <").Append(TableName).Append(">\n");
        return rules.ToString();
    }

    [GeneratedRegex(@"Token\s*:\s*(\d+)")]
    private static partial Regex TokenPattern();
}
