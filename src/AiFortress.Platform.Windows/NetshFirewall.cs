using System.Net;

namespace AiFortress;

/// <summary>One outbound Windows Firewall rule managed through netsh.</summary>
internal sealed class NetshFirewall(ICommandRunner commands) : IFirewallController
{
    // Keep the existing identifier so upgrades can clean up rules written by ClaudeGuard.
    internal const string RuleName = "ClaudeGuard-Block";
    private const string NameArgument = "name=" + RuleName;

    public async Task<FirewallQuery> QueryAsync()
    {
        var result = await Run("show", "rule", NameArgument, "dir=out");
        // netsh exits with 1 when no rule matches; anything else is a failed query.
        return new FirewallQuery(result.ExitCode == 0,
            result.ExitCode is 0 or 1 ? null : WindowsCommand.Failure(result));
    }

    public async Task ApplyAsync(IReadOnlyList<IPAddress> addresses, bool replaceExisting)
    {
        var parameters = new[] { "action=block", $"remoteip={string.Join<IPAddress>(",", addresses)}", "enable=yes" };
        var result = replaceExisting
            ? await Run(["set", "rule", NameArgument, "dir=out", "new", .. parameters])
            : await Run(["add", "rule", NameArgument, "dir=out", "protocol=TCP", .. parameters]);
        WindowsCommand.EnsureSuccess(result);
    }

    public async Task RemoveAsync() =>
        WindowsCommand.EnsureSuccess(await Run("delete", "rule", NameArgument, "dir=out"));

    private Task<CommandResult> Run(params string[] arguments) =>
        commands.RunAsync("netsh.exe", ["advfirewall", "firewall", .. arguments]);
}
