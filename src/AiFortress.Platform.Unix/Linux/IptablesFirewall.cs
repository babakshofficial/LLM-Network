using System.Net;
using System.Net.Sockets;

namespace AiFortress;

/// <summary>
/// Fallback for systems without nft: a chain of its own ("LLM-NETWORK") jumped to from OUTPUT, in both iptables and,
/// when installed, ip6tables. Unlike the nftables table, an update is not atomic.
/// </summary>
internal sealed class IptablesFirewall(ICommandRunner commands, Func<string, bool> hasCommand) : IFirewallController
{
    internal const string Chain = "LLM-NETWORK";

    private IEnumerable<(string Tool, AddressFamily Family)> Tools()
    {
        yield return ("iptables", AddressFamily.InterNetwork);
        if (hasCommand("ip6tables"))
            yield return ("ip6tables", AddressFamily.InterNetworkV6);
    }

    public async Task<FirewallQuery> QueryAsync()
    {
        var result = await Run("iptables", "-S", Chain);
        if (result.ExitCode == 0)
            return new FirewallQuery(true);
        return IsMissingChain(result) ? new FirewallQuery(false) : new FirewallQuery(false, new CommandFailedException(result));
    }

    public async Task ApplyAsync(IReadOnlyList<IPAddress> addresses, bool replaceExisting)
    {
        foreach (var (tool, family) in Tools())
        {
            var existing = await Run(tool, "-S", Chain);
            if (existing.ExitCode != 0)
            {
                if (!IsMissingChain(existing))
                    throw new CommandFailedException(existing);
                UnixCommands.EnsureSuccess(await Run(tool, "-N", Chain));
            }
            UnixCommands.EnsureSuccess(await Run(tool, "-F", Chain));
            foreach (var address in addresses.Where(ip => ip.AddressFamily == family))
                UnixCommands.EnsureSuccess(await Run(tool, "-A", Chain, "-d", address.ToString(), "-j", "REJECT"));
            if ((await Run(tool, "-C", "OUTPUT", "-j", Chain)).ExitCode != 0)
                UnixCommands.EnsureSuccess(await Run(tool, "-I", "OUTPUT", "-j", Chain));
        }
    }

    public async Task RemoveAsync()
    {
        foreach (var (tool, _) in Tools())
        {
            var existing = await Run(tool, "-S", Chain);
            if (existing.ExitCode != 0)
            {
                if (IsMissingChain(existing))
                    continue;
                throw new CommandFailedException(existing);
            }
            while ((await Run(tool, "-C", "OUTPUT", "-j", Chain)).ExitCode == 0)
                UnixCommands.EnsureSuccess(await Run(tool, "-D", "OUTPUT", "-j", Chain));
            UnixCommands.EnsureSuccess(await Run(tool, "-F", Chain));
            UnixCommands.EnsureSuccess(await Run(tool, "-X", Chain));
        }
    }

    // iptables-legacy and iptables-nft word a missing chain differently.
    private static bool IsMissingChain(CommandResult result) =>
        result.Message.Contains("No chain/target/match by that name", StringComparison.Ordinal) ||
        result.Message.Contains("does not exist", StringComparison.Ordinal);

    // -w waits for the xtables lock instead of failing when another tool holds it.
    private Task<CommandResult> Run(string tool, params string[] arguments) =>
        commands.RunAsync(tool, ["-w", .. arguments]);
}

/// <summary>Used when neither nft nor iptables is installed: nothing to remove, and blocking reports why it cannot.</summary>
internal sealed class MissingFirewall : IFirewallController
{
    public Task<FirewallQuery> QueryAsync() => Task.FromResult(new FirewallQuery(false));

    public Task ApplyAsync(IReadOnlyList<IPAddress> addresses, bool replaceExisting) =>
        throw new InvalidOperationException("No supported firewall tool (nft or iptables) is installed.");

    public Task RemoveAsync() => Task.CompletedTask;
}
