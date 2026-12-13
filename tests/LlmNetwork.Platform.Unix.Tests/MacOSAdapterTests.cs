using System.Net;
using System.Xml.Linq;

namespace LlmNetwork.Platform.Unix.Tests;

public sealed class PfAnchorFirewallTests : IDisposable
{
    private const string Runtime = "/var/run/llm-network";
    private const string EnableOutput = "No ALTQ support in kernel\nALTQ related functions disabled\npf enabled\nToken : 1234567890";

    private readonly ScratchRoot _scratch = new();
    private readonly DryRunCommandRunner _commands = new((line, _) =>
        line == "pfctl -E" ? new CommandResult(0, EnableOutput) : null);

    public void Dispose() => _scratch.Dispose();

    private PfAnchorFirewall Firewall(DryRunCommandRunner? commands = null) => new(commands ?? _commands, _scratch.Root, Runtime);
    private string TokenPath => _scratch.Path($"{Runtime}/pf-token");

    [Theory]
    [InlineData(0, "block return out quick from any to <llm_network>\n", true, false)]
    [InlineData(0, "", false, false)]
    [InlineData(1, "", false, true)]
    public async Task QueryReadsTheAnchorRules(int exitCode, string rules, bool present, bool failed)
    {
        var commands = new DryRunCommandRunner((_, _) => new CommandResult(exitCode, "No ALTQ support in kernel", rules));
        var query = await Firewall(commands).QueryAsync();
        Assert.Equal(["pfctl -a com.apple/llm-network -s rules"], commands.Commands);
        Assert.Equal(present, query.Present);
        Assert.Equal(failed, query.Failure is not null);
    }

    [Fact]
    public async Task AHeldPfReferenceCountsAsPresentSoItIsReleased()
    {
        Directory.CreateDirectory(_scratch.Path(Runtime));
        File.WriteAllText(TokenPath, "5");
        Assert.True((await Firewall().QueryAsync()).Present);
    }

    [Fact]
    public async Task ApplyLoadsTheAnchorAndEnablesPfOnceWithAToken()
    {
        var firewall = Firewall();
        await firewall.ApplyAsync([IPAddress.Parse("192.0.2.1"), IPAddress.Parse("2001:db8::1")], false);
        Assert.Equal(["pfctl -a com.apple/llm-network -f -", "pfctl -E"], _commands.Commands);
        Assert.Equal("table <llm_network> const { 192.0.2.1, 2001:db8::1 }\nblock return out quick from any to <llm_network>\n",
            _commands.Inputs[0]);
        Assert.Equal("1234567890", File.ReadAllText(TokenPath));

        await firewall.ApplyAsync([IPAddress.Parse("203.0.113.9")], true);
        Assert.Equal(["pfctl -a com.apple/llm-network -f -", "pfctl -E", "pfctl -a com.apple/llm-network -f -"], _commands.Commands);
    }

    [Fact]
    public async Task RemoveFlushesTheAnchorAndReleasesTheToken()
    {
        var firewall = Firewall();
        await firewall.ApplyAsync([IPAddress.Parse("192.0.2.1")], false);
        await firewall.RemoveAsync();
        Assert.Equal(["pfctl -a com.apple/llm-network -F all", "pfctl -X 1234567890"], _commands.Commands.Skip(2));
        Assert.False(File.Exists(TokenPath));
    }

    [Fact]
    public async Task AReleaseFailureStillCompletesTheRemoval()
    {
        Directory.CreateDirectory(_scratch.Path(Runtime));
        File.WriteAllText(TokenPath, "99");
        var commands = new DryRunCommandRunner((line, _) => line.StartsWith("pfctl -X") ? new CommandResult(1, "pfctl: Invalid argument") : null);
        await Firewall(commands).RemoveAsync();
        Assert.False(File.Exists(TokenPath));
    }

    [Fact]
    public async Task AFailedEnableIsReported()
    {
        var commands = new DryRunCommandRunner((line, _) => line == "pfctl -E" ? new CommandResult(0, "pf already enabled") : null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Firewall(commands).ApplyAsync([IPAddress.Parse("192.0.2.1")], false));
        Assert.False(File.Exists(TokenPath));
    }
}

public sealed class ManagedPreferencesPolicyTests : IDisposable
{
    private const string State = "/Library/Application Support/LLM-Network";
    private const string Chrome = "/Library/Managed Preferences/com.google.Chrome.plist";
    private const string Edge = "/Library/Managed Preferences/com.microsoft.Edge.plist";

    private readonly ScratchRoot _scratch = new();
    private readonly DryRunCommandRunner _commands = new();

    public void Dispose() => _scratch.Dispose();

    private ManagedPreferencesPolicy Policy => new(_commands, _scratch.Root, State);

    private XDocument Read(string path) => XDocument.Load(_scratch.Path(path), LoadOptions.None);

    private string[] Blocklist(string path) => Read(path).Root!.Element("dict")!.Elements("key")
        .Single(key => key.Value == "URLBlocklist").ElementsAfterSelf().First().Elements("string").Select(e => e.Value).ToArray();

    private static string Plist(string body) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0"><dict>{body}</dict></plist>
        """;

    [Fact]
    public async Task EnablingCreatesAPlistForEachBrowser()
    {
        await Policy.UpdateAsync(true, ["a.invalid", "b.invalid"]);
        foreach (var path in new[] { Chrome, Edge })
        {
            Assert.Equal(["a.invalid", "b.invalid"], Blocklist(path));
            var text = File.ReadAllText(_scratch.Path(path));
            Assert.Contains("<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\"", text);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
                File.GetUnixFileMode(_scratch.Path(path)));
        }
    }

    [Fact]
    public async Task APlistItCreatedIsDeletedWithTheBlock()
    {
        await Policy.UpdateAsync(true, ["a.invalid"]);
        await Policy.UpdateAsync(false, ["a.invalid"]);
        Assert.False(File.Exists(_scratch.Path(Chrome)));
        Assert.False(File.Exists(_scratch.Path(Edge)));
        Assert.False(File.Exists(_scratch.Path($"{State}/browser-ownership.json")));
    }

    [Fact]
    public async Task AnExistingPlistKeepsItsOtherKeysAndEntries()
    {
        _scratch.Write(Chrome, Plist("""
            <key>HomepageLocation</key><string>https://intranet.example</string>
            <key>URLBlocklist</key><array><string>social.example</string><string>A.INVALID</string></array>
            """));
        await Policy.UpdateAsync(true, ["a.invalid", "b.invalid"]);
        Assert.Equal(["social.example", "A.INVALID", "b.invalid"], Blocklist(Chrome));

        await Policy.UpdateAsync(false, ["a.invalid", "b.invalid"]);
        Assert.Equal(["social.example", "A.INVALID"], Blocklist(Chrome));
        Assert.Contains("https://intranet.example", File.ReadAllText(_scratch.Path(Chrome)));
    }

    [Fact]
    public async Task EntriesNoLongerRequestedAreRemovedWhileEnabled()
    {
        await Policy.UpdateAsync(true, ["a.invalid", "b.invalid"]);
        await Policy.UpdateAsync(true, ["b.invalid"]);
        Assert.Equal(["b.invalid"], Blocklist(Edge));
    }

    [Fact]
    public async Task AKeyAddedLaterByAnAdministratorKeepsTheFile()
    {
        await Policy.UpdateAsync(true, ["a.invalid"]);
        var path = _scratch.Path(Chrome);
        File.WriteAllText(path, File.ReadAllText(path).Replace("<dict>", "<dict>\n\t<key>IncognitoModeAvailability</key>\n\t<integer>1</integer>"));
        await Policy.UpdateAsync(false, ["a.invalid"]);
        Assert.True(File.Exists(path));
        Assert.Empty(Blocklist(Chrome));
        Assert.Contains("IncognitoModeAvailability", File.ReadAllText(path));
    }

    [Fact]
    public async Task DisablingWithNothingAppliedChangesNothing()
    {
        await Policy.UpdateAsync(false, ["a.invalid"]);
        Assert.False(Directory.Exists(_scratch.Path("/Library")));
    }

    [Fact]
    public async Task BinaryPlistsAreReadThroughPlutil()
    {
        _scratch.Write(Chrome, "bplist00 binary content");
        var commands = new DryRunCommandRunner((line, _) => line.StartsWith("plutil")
            ? new CommandResult(0, "", Plist("<key>URLBlocklist</key><array><string>social.example</string></array>"))
            : null);
        await new ManagedPreferencesPolicy(commands, _scratch.Root, State).UpdateAsync(true, ["a.invalid"]);
        Assert.Equal([$"plutil -convert xml1 -o - {_scratch.Path(Chrome)}"], commands.Commands);
        Assert.Equal(["social.example", "a.invalid"], Blocklist(Chrome));
    }
}

public sealed class PsProcessSourceTests
{
    [Fact]
    public void JoinsExecutablePathsAndCommandLinesByProcessId()
    {
        var commands = new DryRunCommandRunner((line, _) => new CommandResult(0, "", line.EndsWith("comm=")
            ? "    1 /sbin/launchd\n  501 /Applications/Claude.app/Contents/MacOS/Claude\n  502 /Applications/Claude.app/Contents/Frameworks/Claude Helper (Renderer).app/Contents/MacOS/Claude Helper (Renderer)\n 7001 claude\n"
            : "    1 /sbin/launchd\n  501 /Applications/Claude.app/Contents/MacOS/Claude\n  502 /Applications/Claude.app/Contents/Frameworks/Claude Helper (Renderer).app/Contents/MacOS/Claude Helper (Renderer) --type=renderer\n 7001 claude --continue\n"));

        var processes = new PsProcessSource(commands).Enumerate().ToArray();

        Assert.Equal(["ps -axww -o pid= -o comm=", "ps -axww -o pid= -o args="], commands.Commands);
        Assert.Equal(["launchd", "Claude", "Claude Helper (Renderer)", "claude"], processes.Select(process => process.Name));
        Assert.Equal("/Applications/Claude.app/Contents/MacOS/Claude", processes[1].ExecutablePath);
        Assert.EndsWith("--type=renderer", processes[2].CommandLine);
        Assert.Equal([false, true, true, true],
            processes.Select(process => ServiceCatalog.Claude.MatchesProcess!(process.Name, process.CommandLine)));
    }
}

public sealed class MacOSPlatformTests : IDisposable
{
    private readonly ScratchRoot _scratch = new();

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task HostsChangesFlushTheMacResolverCaches()
    {
        var commands = new DryRunCommandRunner();
        await new EtcHostsFile(commands, _scratch.Root, _ => true, "/Library/Application Support/LLM-Network", EtcHostsFile.MacFlush)
            .FlushDnsAsync();
        Assert.Equal(["dscacheutil -flushcache", "killall -HUP mDNSResponder"], commands.Commands);
    }

    [Fact]
    public async Task TheTimeZoneIsSetWithSystemsetup()
    {
        if (!File.Exists("/usr/share/zoneinfo/America/Los_Angeles"))
            return;
        var current = "Europe/Stockholm";
        var commands = new DryRunCommandRunner((line, _) =>
        {
            if (line.StartsWith("systemsetup -settimezone "))
                current = line["systemsetup -settimezone ".Length..];
            return null;
        });
        var service = new UnixTimeZoneService(commands, UnixRoot.System, name => name is "systemsetup" or "timedatectl",
            readSystemId: () => current, macOS: true);
        await service.SetAsync("Pacific Standard Time");
        Assert.Equal(["systemsetup -settimezone America/Los_Angeles"], commands.Commands);
    }

    [Fact]
    public async Task WithoutSystemsetupLocaltimeLinksIntoTheMacZoneDatabase()
    {
        if (!File.Exists("/usr/share/zoneinfo/Asia/Tokyo"))
            return;
        var service = new UnixTimeZoneService(new DryRunCommandRunner(), _scratch.Root, _ => false, macOS: true);
        await service.SetAsync("Asia/Tokyo");
        Assert.Equal("/var/db/timezone/zoneinfo/Asia/Tokyo", new FileInfo(_scratch.Path("/etc/localtime")).LinkTarget);
        Assert.False(File.Exists(_scratch.Path("/etc/timezone")));
        Assert.Equal("Asia/Tokyo", service.CurrentId());
    }

    [Fact]
    public void BrowserPolicyStaysOffUntilTheSettingAllowsIt()
    {
        var (platform, _, layout) = UnixProtection.Create(true, _scratch.Root, new DryRunCommandRunner(), new DryRunTerminator());
        Assert.IsType<PfAnchorFirewall>(platform.Firewall);
        Assert.IsType<ManagedPreferencesPolicy>(platform.Browser);
        Assert.IsType<PsProcessSource>(platform.Processes);
        Assert.Equal(UnixLayout.MacOS, layout);
        Assert.False(platform.BrowserLayerAllowed!(new AppConfig()));
        Assert.True(platform.BrowserLayerAllowed!(new AppConfig { MacBrowserPolicy = true }));
        Assert.Null(UnixProtection.Create(false, _scratch.Root, new DryRunCommandRunner(), new DryRunTerminator()).Platform.BrowserLayerAllowed);
    }

    [Fact]
    public async Task ADryRunAppliesAndLiftsTheMacLayers()
    {
        _scratch.Write("/etc/hosts", "127.0.0.1 localhost\n");
        var commands = new DryRunCommandRunner((line, _) => line == "pfctl -E" ? new CommandResult(0, "Token : 7") : null);
        var (platform, _, _) = UnixProtection.Create(true, _scratch.Root, commands, new DryRunTerminator(), _ => true);
        var enforcer = new ProtectionEnforcer(ServiceCatalog.Supported, platform,
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("192.0.2.1") }));
        var config = new AppConfig { KillProcesses = false };

        Assert.True(await enforcer.ReconcileAsync(config, true, (_, _) => { }));
        Assert.Contains("0.0.0.0 claude.ai", File.ReadAllLines(_scratch.Path("/etc/hosts")));
        Assert.Contains("pfctl -a com.apple/llm-network -f -", commands.Commands);
        Assert.Contains("killall -HUP mDNSResponder", commands.Commands);
        Assert.False(File.Exists(_scratch.Path("/Library/Managed Preferences/com.google.Chrome.plist")));

        config.MacBrowserPolicy = true;
        Assert.True(await enforcer.ReconcileAsync(config, true, (_, _) => { }));
        Assert.True(File.Exists(_scratch.Path("/Library/Managed Preferences/com.google.Chrome.plist")));

        Assert.True(await enforcer.ReconcileAsync(config, false, (_, _) => { }));
        Assert.Equal(["127.0.0.1 localhost"], File.ReadAllLines(_scratch.Path("/etc/hosts")));
        Assert.False(File.Exists(_scratch.Path("/Library/Managed Preferences/com.google.Chrome.plist")));
        Assert.Contains("pfctl -X 7", commands.Commands);
    }
}
