using System.Net;

namespace AiFortress;

/// <summary>The OS-specific operations behind the protection layers. Each platform project supplies one.</summary>
/// <param name="BrowserLayerAllowed">
/// Lets a platform keep the browser layer off unless a setting allows it, as macOS does until its policy mechanism is
/// verified. Null means the browser layer follows <see cref="AppConfig.BlockBrowserPolicy"/> alone.
/// </param>
internal sealed record ProtectionPlatform(
    IFirewallController Firewall,
    IHostsFileController Hosts,
    IBrowserPolicyController Browser,
    IProcessSource Processes,
    IProcessTerminator Terminator,
    Func<AppConfig, bool>? BrowserLayerAllowed = null);

/// <summary>Whether the outbound block rule exists; <see cref="Failure"/> is set when the query itself failed.</summary>
internal sealed record FirewallQuery(bool Present, Exception? Failure = null);

internal interface IFirewallController
{
    Task<FirewallQuery> QueryAsync();

    /// <summary>Blocks outbound traffic to <paramref name="addresses"/>, updating the existing rule when there is one.</summary>
    Task ApplyAsync(IReadOnlyList<IPAddress> addresses, bool replaceExisting);

    Task RemoveAsync();
}

internal interface IHostsFileController
{
    /// <summary>The comment lines that mark this app's entries.</summary>
    HostsMarkers Markers { get; }

    string[] ReadLines();

    /// <summary>Atomically replaces the hosts file contents.</summary>
    void ReplaceLines(IReadOnlyList<string> lines);

    Task FlushDnsAsync();
}

internal interface IBrowserPolicyController
{
    /// <summary>Adds the entries to the managed URL blocklists, or removes only the entries this app added.</summary>
    Task UpdateAsync(bool enabled, IReadOnlyList<string> entries);
}

internal sealed record ProcessInfo(int Pid, string Name, string CommandLine, string? ExecutablePath = null);

internal interface IProcessSource
{
    IEnumerable<ProcessInfo> Enumerate();
}

internal interface IProcessTerminator
{
    /// <summary>Returns false when the process exited before it could be stopped.</summary>
    bool TryTerminate(int pid);
}

/// <summary>
/// <see cref="Message"/> is standard error, or standard output when there was none, or a fallback naming the tool.
/// <see cref="Output"/> is the raw standard output where the runner captures it.
/// </summary>
internal sealed record CommandResult(int ExitCode, string Message, string Output = "");

internal interface ICommandRunner
{
    /// <param name="input">Text written to the command's standard input, if any.</param>
    Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, string? input = null);
}
