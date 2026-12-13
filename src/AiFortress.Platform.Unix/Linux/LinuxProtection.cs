namespace AiFortress;

/// <summary>Builds the Linux protection layers and time zone service.</summary>
internal static class LinuxProtection
{
    /// <param name="root">The real root, or a scratch directory for a dry run.</param>
    /// <param name="commands">Runs system tools; a <see cref="DryRunCommandRunner"/> only records them.</param>
    /// <param name="terminator">Stops processes; a <see cref="DryRunTerminator"/> only records them.</param>
    /// <param name="hasCommand">Whether a tool is installed; defaults to looking in the standard directories.</param>
    public static (ProtectionPlatform Platform, ITimeZoneService TimeZone) Create(UnixRoot root, ICommandRunner commands,
        IProcessTerminator terminator, Func<string, bool>? hasCommand = null)
    {
        hasCommand ??= UnixCommands.Exists;
        IFirewallController firewall = hasCommand("nft") ? new NftablesFirewall(commands)
            : hasCommand("iptables") ? new IptablesFirewall(commands, hasCommand)
            : new MissingFirewall();
        var platform = new ProtectionPlatform(firewall, new EtcHostsFile(commands, root, hasCommand),
            new ChromiumPolicyFiles(root), new ProcFsProcessSource(UnixRoot.System), terminator);
        return (platform, new LinuxTimeZoneService(commands, root, hasCommand));
    }
}
