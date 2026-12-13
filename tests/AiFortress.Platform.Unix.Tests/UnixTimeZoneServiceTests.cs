namespace AiFortress.Platform.Unix.Tests;

public sealed class UnixTimeZoneServiceTests : IDisposable
{
    private const string ZoneInfo = "/usr/share/zoneinfo";
    private readonly ScratchRoot _scratch = new();
    private readonly DryRunCommandRunner _commands = new();

    public void Dispose() => _scratch.Dispose();

    private static bool HasZoneInfo => File.Exists($"{ZoneInfo}/America/Toronto");

    [Fact]
    public void OfferShowsTheCountrysOwnIanaZones()
    {
        if (!HasZoneInfo)
            return;
        var service = new UnixTimeZoneService(_commands, UnixRoot.System, _ => false);
        // Each allowed Windows zone is offered as the country's IANA zone, whatever the installed ICU data says that is.
        var expected = AppConfig.Countries["CA"].Select(id => TimeZoneIds.ToIana(id, "CA")).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(expected, service.Offer(AppConfig.Countries["CA"], "CA").Select(option => option.Id));
        Assert.Equal("America/Toronto", expected[0]);
        Assert.Equal(["Europe/Paris", "Europe/Berlin"], service.Offer(["Romance Standard Time", "Europe/Berlin", "Nowhere/City"], "FR")
            .Select(option => option.Id));
    }

    [Theory]
    [InlineData("Pacific Standard Time", true)]
    [InlineData("Asia/Tokyo", true)]
    [InlineData("Not A Zone", false)]
    [InlineData("../../etc/passwd", false)]
    public void IsKnownAcceptsWindowsAndIanaIds(string id, bool known)
    {
        if (!HasZoneInfo)
            return;
        Assert.Equal(known, new UnixTimeZoneService(_commands, UnixRoot.System, _ => false).IsKnown(id));
    }

    [Fact]
    public async Task SetUsesTimedatectlAndVerifiesTheResult()
    {
        if (!HasZoneInfo)
            return;
        var current = "Europe/Stockholm";
        var commands = new DryRunCommandRunner((line, _) =>
        {
            if (line.StartsWith("timedatectl set-timezone "))
                current = line["timedatectl set-timezone ".Length..];
            return null;
        });
        var service = new UnixTimeZoneService(commands, UnixRoot.System, name => name == "timedatectl", readSystemId: () => current);

        await service.SetAsync("Pacific Standard Time");
        Assert.Equal(["timedatectl set-timezone America/Los_Angeles"], commands.Commands);
        Assert.Equal("America/Los_Angeles", current);
    }

    [Fact]
    public async Task SetReportsAZoneThatDidNotTakeEffect()
    {
        if (!HasZoneInfo)
            return;
        var service = new UnixTimeZoneService(_commands, UnixRoot.System, name => name == "timedatectl",
            readSystemId: () => "Europe/Stockholm");
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetAsync("Asia/Tokyo"));
        Assert.Equal("Europe/Stockholm", failure.Message);
    }

    [Fact]
    public async Task WithoutTimedatectlTheLocaltimeLinkIsReplaced()
    {
        if (!HasZoneInfo)
            return;
        _scratch.Write("/etc/localtime", "copied zone data");
        var service = new UnixTimeZoneService(_commands, _scratch.Root, _ => false);

        await service.SetAsync("Asia/Tokyo");

        Assert.Equal($"{ZoneInfo}/Asia/Tokyo", new FileInfo(_scratch.Path("/etc/localtime")).LinkTarget);
        Assert.Equal("Asia/Tokyo\n", File.ReadAllText(_scratch.Path("/etc/timezone")));
        Assert.Equal("Asia/Tokyo", service.CurrentId());
        Assert.Empty(_commands.Commands);
    }

    [Fact]
    public async Task UnknownZonesAreRejectedBeforeAnythingChanges()
    {
        var service = new UnixTimeZoneService(_commands, _scratch.Root, _ => true);
        await Assert.ThrowsAsync<TimeZoneNotFoundException>(() => service.SetAsync("Not A Zone"));
        Assert.Empty(_commands.Commands);
    }

    [Fact]
    public void TheRealSystemZoneIsAnIanaId()
    {
        if (!OperatingSystem.IsLinux() || !HasZoneInfo)
            return;
        var id = new UnixTimeZoneService(new UnixCommandRunner(), UnixRoot.System, UnixCommands.Exists).CurrentId();
        Assert.True(TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out _), id);
    }
}
