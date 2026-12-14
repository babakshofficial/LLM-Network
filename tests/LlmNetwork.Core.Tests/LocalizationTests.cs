using System.Text.Json;

namespace LlmNetwork.Core.Tests;

public sealed class LocalizationTests
{
    [Fact]
    public void EmbeddedCatalogsLoadWithEnglishFirst()
    {
        Assert.Equal(["en", "fa"], Localization.Available.Select(language => language.Code));
        Assert.False(Localization.ForLanguage("en").RightToLeft);
        Assert.True(Localization.ForLanguage("fa").RightToLeft);
    }

    [Fact]
    public void UnknownLanguageAndMissingKeysFallBack()
    {
        Assert.Equal("en", Localization.ForLanguage("xx").Code);
        Assert.Equal("en", Localization.ForLanguage(null).Code);
        Assert.Equal("NoSuchKey", Localization.ForLanguage("fa")["NoSuchKey"]);
    }

    [Fact]
    public void EveryCatalogTranslatesEveryEnglishKey()
    {
        var english = Keys("en");
        foreach (var language in Localization.Available)
            Assert.Empty(english.Except(Keys(language.Code)));
    }

    [Theory]
    [InlineData(new string[0], "Block via Windows Firewall", "Windows time zone")]
    [InlineData(new[] { "@linux", "@unix" }, "Block via the firewall (nftables)", "System time zone")]
    [InlineData(new[] { "@macos", "@unix" }, "Block via the firewall (pf)", "System time zone")]
    public void PlatformWordingReplacesWindowsWordingOnlyOffWindows(string[] suffixes, string firewall, string zone)
    {
        var previous = Localization.PlatformSuffixes;
        try
        {
            Localization.PlatformSuffixes = suffixes;
            var english = Localization.ForLanguage("en");
            Assert.Equal(firewall, english["Firewall"]);
            Assert.Equal(zone, english["WindowsTimeZone"]);
            Assert.Equal("Hosts file", english["LayerHosts"]);
            if (suffixes.Length > 0)
                Assert.DoesNotContain("ویندوز", Localization.ForLanguage("fa")["SetTimeZone"] + Localization.ForLanguage("fa")["WindowsTimeZone"]);
        }
        finally
        {
            Localization.PlatformSuffixes = previous;
        }
    }

    [Fact]
    public void EveryCountryHasALabel()
    {
        foreach (var language in new[] { "en", "fa" })
        {
            var keys = Keys(language);
            Assert.All(AppConfig.Countries.Keys, code => Assert.Contains("Country" + code, keys));
        }
    }

    [Theory]
    [InlineData("en", "Albania", "Andorra", "Australia")]
    [InlineData("fa", "آلبانی", "آلمان", "آمریکا")]
    public void CountryPickersListCountriesByName(string language, string first, string second, string third)
    {
        var catalog = Localization.ForLanguage(language);
        var names = AppConfig.CountryCodesByName(catalog).Select(code => catalog["Country" + code]).ToArray();
        Assert.Equal(AppConfig.Countries.Count, names.Length);
        Assert.Equal([first, second, third], names[..3]);
    }

    [Fact]
    public void EuropeanCountriesAreListedWithTheirOwnZones()
    {
        string[] europe = ["AD", "AL", "AT", "BA", "BE", "BG", "BY", "CH", "CY", "CZ", "DE", "DK", "EE", "ES", "FI", "FR", "GB",
            "GR", "HR", "HU", "IE", "IS", "IT", "LI", "LT", "LU", "LV", "MC", "MD", "ME", "MK", "MT", "NL", "NO", "PL", "PT",
            "RO", "RS", "RU", "SE", "SI", "SK", "SM", "UA", "VA", "XK"];
        Assert.All(europe, code => Assert.True(AppConfig.Countries.ContainsKey(code), code));
        Assert.Equal(["Romance Standard Time", "GMT Standard Time"], AppConfig.Countries["ES"]);
        Assert.True(TimeZoneIds.Matches("Europe/Rome", AppConfig.Countries["IT"]));
        Assert.True(TimeZoneIds.Matches("Europe/Warsaw", AppConfig.Countries["PL"]));
        Assert.True(TimeZoneIds.Matches("Europe/Kyiv", AppConfig.Countries["UA"]));
        Assert.False(TimeZoneIds.Matches("Europe/Lisbon", AppConfig.Countries["IT"]));
    }

    [Fact]
    public void EveryDefaultZoneIsAZoneThisSystemKnows()
    {
        foreach (var (code, zones) in AppConfig.Countries)
            Assert.All(zones, zone => Assert.True(TimeZoneInfo.TryConvertWindowsIdToIanaId(zone, out _), $"{code}: {zone}"));
    }

    [Fact]
    public void AMessageMissingItsValuesStillShows()
    {
        var english = Localization.ForLanguage("en");
        Assert.Equal("IP country lookup did not return a usable result.", english.Format("NetworkUnknown"));
        Assert.Equal("IP country lookup did not return a usable result. ipinfo.io: HTTP 429",
            english.Format("NetworkUnknown", "ipinfo.io: HTTP 429"));
    }

    [Fact]
    public void ActivityTextLocalizesLayerNames()
    {
        var entry = new ActivityEntry(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), "LayerError", ["LayerHosts", "denied"]);
        Assert.Equal("[03:04:05]  Hosts file could not be updated. denied", entry.Text(Localization.ForLanguage("en")));
    }

    private static HashSet<string> Keys(string code)
    {
        using var stream = typeof(Localization).Assembly.GetManifestResourceStream($"LlmNetwork.Localization.{code}.json")!;
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.GetProperty("Messages").EnumerateObject().Select(property => property.Name).ToHashSet();
    }
}
