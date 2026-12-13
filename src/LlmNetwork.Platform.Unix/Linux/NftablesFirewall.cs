using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LlmNetwork;

/// <summary>
/// Blocks outbound traffic in a table of its own ("inet llm_network"; nft names cannot contain hyphens), so firewalld, ufw and other rules are never
/// touched. A reject in any output chain is final, so the block holds whatever other tables accept. Every protocol is
/// blocked, which also covers QUIC.
/// </summary>
internal sealed class NftablesFirewall(ICommandRunner commands) : IFirewallController
{
    internal const string Table = "llm_network";

    public async Task<FirewallQuery> QueryAsync()
    {
        var result = await commands.RunAsync("nft", ["list", "table", "inet", Table]);
        if (result.ExitCode == 0)
            return new FirewallQuery(true);
        // nft reports a missing table as ENOENT; anything else (no permission, no kernel support) is a failure.
        return result.Message.Contains("No such file or directory", StringComparison.Ordinal)
            ? new FirewallQuery(false)
            : new FirewallQuery(false, new CommandFailedException(result));
    }

    /// <summary>Replaces the whole table in one transaction, whether or not it existed.</summary>
    public async Task ApplyAsync(IReadOnlyList<IPAddress> addresses, bool replaceExisting) =>
        UnixCommands.EnsureSuccess(await commands.RunAsync("nft", ["-f", "-"], BuildScript(addresses)));

    public async Task RemoveAsync() =>
        UnixCommands.EnsureSuccess(await commands.RunAsync("nft", ["delete", "table", "inet", Table]));

    internal static string BuildScript(IReadOnlyList<IPAddress> addresses)
    {
        var script = new StringBuilder();
        // Declaring then deleting the table makes the replacement atomic even on the first run.
        script.Append("add table inet ").Append(Table).Append('\n');
        script.Append("delete table inet ").Append(Table).Append('\n');
        script.Append("table inet ").Append(Table).Append(" {\n");
        AppendSet(script, "v4", "ipv4_addr", addresses.Where(ip => ip.AddressFamily == AddressFamily.InterNetwork));
        AppendSet(script, "v6", "ipv6_addr", addresses.Where(ip => ip.AddressFamily == AddressFamily.InterNetworkV6));
        script.Append("\tchain output {\n");
        script.Append("\t\ttype filter hook output priority 0; policy accept;\n");
        script.Append("\t\tip daddr @v4 reject\n");
        script.Append("\t\tip6 daddr @v6 reject\n");
        script.Append("\t}\n");
        script.Append("}\n");
        return script.ToString();
    }

    private static void AppendSet(StringBuilder script, string name, string type, IEnumerable<IPAddress> addresses)
    {
        var elements = addresses.Select(ip => ip.ToString()).ToArray();
        script.Append("\tset ").Append(name).Append(" {\n");
        script.Append("\t\ttype ").Append(type).Append('\n');
        if (elements.Length > 0)
            script.Append("\t\telements = { ").Append(string.Join(", ", elements)).Append(" }\n");
        script.Append("\t}\n");
    }
}
