namespace AiFortress;

/// <summary>The Windows protection layers: the shared enforcer wired to netsh, the hosts file, HKLM policies and WMI.</summary>
internal sealed class Enforcer(IReadOnlyList<ServiceProfile> profiles)
{
    private readonly ProtectionEnforcer _enforcer = new(profiles, CreatePlatform());

    public Task<bool> ReconcileAsync(AppConfig config, bool block, Action<string, object[]> log) =>
        _enforcer.ReconcileAsync(config, block, log);

    internal bool IsTargetProcess(string name, string commandLine) => _enforcer.IsTargetProcess(name, commandLine);

    internal static List<string> WithoutOwnedHostsEntries(string[] lines) => HostsDocument.WithoutOwnedEntries(lines);

    internal static ProtectionPlatform CreatePlatform()
    {
        var commands = new WindowsCommandRunner();
        return new ProtectionPlatform(new NetshFirewall(commands), new WindowsHostsFile(commands), new BrowserPolicy(),
            new WmiProcessSource(), new WindowsProcessTerminator());
    }
}
