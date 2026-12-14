namespace LlmNetwork.Core.Tests;

public sealed class TimeZoneIdsTests
{
    public static TheoryData<string, string> CountryDefaults()
    {
        var data = new TheoryData<string, string>();
        foreach (var (country, zones) in AppConfig.Countries)
            foreach (var zone in zones)
                data.Add(country, zone);
        return data;
    }

    [Theory]
    [MemberData(nameof(CountryDefaults))]
    public void EveryDefaultZoneHasAnIanaEquivalentThatMatchesIt(string country, string windowsId)
    {
        var iana = TimeZoneIds.ToIana(windowsId, country);
        Assert.NotNull(iana);
        Assert.Contains('/', iana);
        Assert.Equal(windowsId, TimeZoneIds.Canonical(iana));
        Assert.True(TimeZoneIds.Matches(iana, AppConfig.Countries[country]));
    }

    [Theory]
    [InlineData("Eastern Standard Time", "CA", "America/Toronto")]
    [InlineData("Eastern Standard Time", "US", "America/New_York")]
    [InlineData("W. Europe Standard Time", "NL", "Europe/Amsterdam")]
    [InlineData("America/Toronto", "US", "America/Toronto")]
    [InlineData("Not A Zone", "US", null)]
    public void ToIanaPrefersTheCountrysOwnZone(string id, string country, string? expected) =>
        Assert.Equal(expected, TimeZoneIds.ToIana(id, country));

    [Theory]
    [InlineData("America/Los_Angeles", "Pacific Standard Time")]
    [InlineData("Europe/London", "GMT Standard Time")]
    [InlineData("Etc/UTC", "UTC")]
    [InlineData("UTC", "UTC")]
    [InlineData("Pacific Standard Time", "Pacific Standard Time")]
    [InlineData("  Tokyo Standard Time ", "Tokyo Standard Time")]
    [InlineData("localtime", "localtime")]
    public void CanonicalReducesIanaIdsToWindowsIds(string id, string expected) =>
        Assert.Equal(expected, TimeZoneIds.Canonical(id));

    [Theory]
    [InlineData("Pacific Standard Time", "Pacific Standard Time", true)]
    [InlineData("pacific standard time", "Pacific Standard Time", true)]
    // Avoid zones whose mapping recently changed: British Columbia left Pacific time in late 2026, and newer ICU data
    // (macOS) no longer maps America/Vancouver to Pacific Standard Time while older data (Ubuntu 24.04) still does.
    [InlineData("America/Los_Angeles", "Pacific Standard Time", true)]
    [InlineData("Pacific Standard Time", "America/Los_Angeles", true)]
    [InlineData("Europe/Berlin", "Europe/Amsterdam", true)]
    [InlineData("America/Chicago", "Eastern Standard Time", false)]
    [InlineData("Europe/London", "Europe/Paris", false)]
    [InlineData("localtime", "Pacific Standard Time", false)]
    public void MatchesComparesTheClockSettingRatherThanTheSpelling(string current, string allowed, bool expected) =>
        Assert.Equal(expected, TimeZoneIds.Matches(current, [allowed]));

    [Fact]
    public void CanadaAllowsBritishColumbiaOffWindowsWhateverTheIcuData()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(AppConfig.Countries["CA"], AppConfig.DefaultTimeZones("CA"));
            return;
        }
        Assert.Equal([.. AppConfig.Countries["CA"], "America/Vancouver"], AppConfig.DefaultTimeZones("CA"));
        Assert.True(TimeZoneIds.Matches("America/Vancouver", AppConfig.DefaultTimeZones("CA")));
        // Usable in the picker and the editor even where ICU no longer maps it to a Windows ID.
        Assert.Equal("America/Vancouver", TimeZoneIds.ToIana("America/Vancouver", "CA"));
    }

    [Fact]
    public void OtherCountriesKeepTheirWindowsDefaults()
    {
        foreach (var (country, zones) in AppConfig.Countries.Where(entry => entry.Key != "CA"))
            Assert.Equal(zones, AppConfig.DefaultTimeZones(country));
    }

    [Fact]
    public void UnknownIanaIdsStayUnknown() => Assert.Null(TimeZoneIds.ToIana("Mars/Olympus_Mons", "US"));
}
