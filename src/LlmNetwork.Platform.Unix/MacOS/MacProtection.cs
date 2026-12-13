namespace LlmNetwork;

/// <summary>Builds the macOS protection layers and time zone service.</summary>
internal static class MacProtection
{
    public static (ProtectionPlatform Platform, ITimeZoneService TimeZone) Create(UnixRoot root, ICommandRunner commands,
        IProcessTerminator terminator, Func<string, bool>? hasCommand = null)
    {
        hasCommand ??= UnixCommands.Exists;
        var layout = UnixLayout.MacOS;
        var platform = new ProtectionPlatform(
            new PfAnchorFirewall(commands, root, Path.GetDirectoryName(layout.SocketPath)!),
            new EtcHostsFile(commands, root, hasCommand, layout.StateDirectory, EtcHostsFile.MacFlush),
            new ManagedPreferencesPolicy(commands, root, layout.StateDirectory),
            new PsProcessSource(commands),
            terminator,
            BrowserLayerAllowed: config => config.MacBrowserPolicy);
        return (platform, new UnixTimeZoneService(commands, root, hasCommand, macOS: true));
    }
}

/// <summary>Picks the Linux or macOS layers.</summary>
internal static class UnixProtection
{
    public static (ProtectionPlatform Platform, ITimeZoneService TimeZone, UnixLayout Layout) Create(bool macOS,
        UnixRoot root, ICommandRunner commands, IProcessTerminator terminator, Func<string, bool>? hasCommand = null)
    {
        if (macOS)
        {
            var (platform, timeZone) = MacProtection.Create(root, commands, terminator, hasCommand);
            return (platform, timeZone, UnixLayout.MacOS);
        }
        var (linux, linuxTimeZone) = LinuxProtection.Create(root, commands, terminator, hasCommand);
        return (linux, linuxTimeZone, UnixLayout.Linux);
    }
}
