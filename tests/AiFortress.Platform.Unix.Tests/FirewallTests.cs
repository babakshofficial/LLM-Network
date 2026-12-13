using System.Net;

namespace AiFortress.Platform.Unix.Tests;

public sealed class NftablesFirewallTests
{
    private static readonly IPAddress[] Addresses =
        [IPAddress.Parse("192.0.2.1"), IPAddress.Parse("2001:db8::1"), IPAddress.Parse("198.51.100.7")];

    [Theory]
    [InlineData(0, "", true, false)]
    [InlineData(1, "Error: No such file or directory\nlist table inet llm_network", false, false)]
    [InlineData(1, "Operation not permitted (you must be root)", false, true)]
    public async Task QueryListsTheOwnTable(int exitCode, string message, bool present, bool failed)
    {
        var commands = new DryRunCommandRunner((_, _) => new CommandResult(exitCode, message));
        var query = await new NftablesFirewall(commands).QueryAsync();
        Assert.Equal(["nft list table inet llm_network"], commands.Commands);
        Assert.Equal(present, query.Present);
        Assert.Equal(failed, query.Failure is CommandFailedException);
    }

    [Fact]
    public async Task ApplyReplacesTheTableInOneTransaction()
    {
        var commands = new DryRunCommandRunner();
        await new NftablesFirewall(commands).ApplyAsync(Addresses, replaceExisting: false);
        Assert.Equal(["nft -f -"], commands.Commands);
        Assert.Equal("""
            add table inet llm_network
            delete table inet llm_network
            table inet llm_network {
            	set v4 {
            		type ipv4_addr
            		elements = { 192.0.2.1, 198.51.100.7 }
            	}
            	set v6 {
            		type ipv6_addr
            		elements = { 2001:db8::1 }
            	}
            	chain output {
            		type filter hook output priority 0; policy accept;
            		ip daddr @v4 reject
            		ip6 daddr @v6 reject
            	}
            }

            """.ReplaceLineEndings("\n"), commands.Inputs[0]);
    }

    [Fact]
    public void AnEmptyAddressFamilyLeavesItsSetEmpty()
    {
        var script = NftablesFirewall.BuildScript([IPAddress.Parse("192.0.2.1")]);
        Assert.Contains("\tset v6 {\n\t\ttype ipv6_addr\n\t}\n", script);
    }

    [Fact]
    public async Task RemoveDeletesTheTableAndReportsFailures()
    {
        var commands = new DryRunCommandRunner((_, _) => new CommandResult(1, "Operation not permitted"));
        var failure = await Assert.ThrowsAsync<CommandFailedException>(() => new NftablesFirewall(commands).RemoveAsync());
        Assert.Equal(["nft delete table inet llm_network"], commands.Commands);
        Assert.Equal("Operation not permitted", failure.Message);
    }

    [Fact]
    public async Task TheScriptPassesNftSyntaxCheck()
    {
        if (!UnixCommands.Exists("nft"))
            return;
        // Unprivileged, nft parses and type-checks the whole script, then fails only when it tries to reach the kernel.
        var result = await new UnixCommandRunner().RunAsync("nft", ["--check", "-f", "-"], NftablesFirewall.BuildScript(Addresses));
        if (result.ExitCode == 0)
            return;
        Assert.All(result.Message.Split('\n').Where(line => line.Contains("Error", StringComparison.Ordinal)),
            line => Assert.Contains("Operation not permitted", line));
    }

    [Fact]
    public async Task TheSyntaxCheckRejectsABrokenScript()
    {
        if (!UnixCommands.Exists("nft"))
            return;
        var broken = NftablesFirewall.BuildScript(Addresses).Replace("ipv4_addr", "ipv4_adr");
        var result = await new UnixCommandRunner().RunAsync("nft", ["--check", "-f", "-"], broken);
        Assert.Contains(result.Message.Split('\n'), line => line.Contains("Error", StringComparison.Ordinal) &&
            !line.Contains("Operation not permitted", StringComparison.Ordinal));
    }

    /// <summary>
    /// Applies and removes the real table. Runs only as root with LLM_NETWORK_REAL_NFT=1, inside a private network
    /// namespace (CI: sudo unshare --net), so the host firewall is never touched.
    /// </summary>
    [Fact]
    public async Task RealNftablesAppliesAndRemovesTheTable()
    {
        if (Environment.GetEnvironmentVariable("LLM_NETWORK_REAL_NFT") != "1")
            return;
        Assert.Equal("root", Environment.UserName); // Requested but not privileged: fail rather than pass silently.
        var commands = new UnixCommandRunner();
        var firewall = new NftablesFirewall(commands);
        Assert.False((await firewall.QueryAsync()).Present);

        await firewall.ApplyAsync(Addresses, replaceExisting: false);
        Assert.True((await firewall.QueryAsync()).Present);
        var listing = await commands.RunAsync("nft", ["list", "table", "inet", NftablesFirewall.Table]);
        Assert.Contains("192.0.2.1", listing.Output);
        Assert.Contains("2001:db8::1", listing.Output);

        await firewall.ApplyAsync([IPAddress.Parse("203.0.113.9")], replaceExisting: true);
        listing = await commands.RunAsync("nft", ["list", "table", "inet", NftablesFirewall.Table]);
        Assert.Contains("203.0.113.9", listing.Output);
        Assert.DoesNotContain("192.0.2.1", listing.Output);

        await firewall.RemoveAsync();
        var after = await firewall.QueryAsync();
        Assert.False(after.Present);
        Assert.Null(after.Failure);
    }
}

public sealed class IptablesFirewallTests
{
    private const string Missing = "iptables: No chain/target/match by that name.";

    [Fact]
    public async Task ApplyCreatesTheChainForEachFamilyAndJumpsToItOnce()
    {
        var commands = new DryRunCommandRunner((line, _) =>
            line.EndsWith("-S LLM-NETWORK") || line.Contains("-C OUTPUT") ? new CommandResult(1, Missing) : null);
        await new IptablesFirewall(commands, _ => true)
            .ApplyAsync([IPAddress.Parse("192.0.2.1"), IPAddress.Parse("2001:db8::1")], replaceExisting: false);

        Assert.Equal([
            "iptables -w -S LLM-NETWORK", "iptables -w -N LLM-NETWORK", "iptables -w -F LLM-NETWORK",
            "iptables -w -A LLM-NETWORK -d 192.0.2.1 -j REJECT",
            "iptables -w -C OUTPUT -j LLM-NETWORK", "iptables -w -I OUTPUT -j LLM-NETWORK",
            "ip6tables -w -S LLM-NETWORK", "ip6tables -w -N LLM-NETWORK", "ip6tables -w -F LLM-NETWORK",
            "ip6tables -w -A LLM-NETWORK -d 2001:db8::1 -j REJECT",
            "ip6tables -w -C OUTPUT -j LLM-NETWORK", "ip6tables -w -I OUTPUT -j LLM-NETWORK"], commands.Commands);
    }

    [Fact]
    public async Task ReapplyingFlushesTheExistingChainAndKeepsOneJump()
    {
        var commands = new DryRunCommandRunner();
        await new IptablesFirewall(commands, _ => false).ApplyAsync([IPAddress.Parse("192.0.2.1")], replaceExisting: true);
        Assert.Equal(["iptables -w -S LLM-NETWORK", "iptables -w -F LLM-NETWORK",
            "iptables -w -A LLM-NETWORK -d 192.0.2.1 -j REJECT", "iptables -w -C OUTPUT -j LLM-NETWORK"], commands.Commands);
    }

    [Fact]
    public async Task RemoveUnhooksFlushesAndDeletesTheChain()
    {
        var jumps = 2;
        var commands = new DryRunCommandRunner((line, _) =>
            line.Contains("-C OUTPUT") ? new CommandResult(jumps-- > 0 ? 0 : 1, "") : null);
        await new IptablesFirewall(commands, _ => false).RemoveAsync();
        Assert.Equal(["iptables -w -S LLM-NETWORK",
            "iptables -w -C OUTPUT -j LLM-NETWORK", "iptables -w -D OUTPUT -j LLM-NETWORK",
            "iptables -w -C OUTPUT -j LLM-NETWORK", "iptables -w -D OUTPUT -j LLM-NETWORK",
            "iptables -w -C OUTPUT -j LLM-NETWORK",
            "iptables -w -F LLM-NETWORK", "iptables -w -X LLM-NETWORK"], commands.Commands);
    }

    [Theory]
    [InlineData(Missing, false)]
    [InlineData("iptables v1.8.10 (nf_tables): chain `LLM-NETWORK' in table `filter' does not exist", false)]
    [InlineData("iptables v1.8.10 (nf_tables): Could not fetch rule set generation id: Permission denied (you must be root)", true)]
    public async Task QueryTellsAMissingChainFromAFailure(string message, bool failed)
    {
        var commands = new DryRunCommandRunner((_, _) => new CommandResult(1, message));
        var query = await new IptablesFirewall(commands, _ => true).QueryAsync();
        Assert.False(query.Present);
        Assert.Equal(failed, query.Failure is not null);
    }

    [Fact]
    public async Task WithoutAnyFirewallToolBlockingExplainsWhy()
    {
        var firewall = new MissingFirewall();
        Assert.False((await firewall.QueryAsync()).Present);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => firewall.ApplyAsync([], false));
        Assert.Contains("nft or iptables", failure.Message);
    }
}
