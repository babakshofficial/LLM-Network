using System.Text.Json;

namespace AiFortress.Core.Tests;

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
        var english = Keys("en");
        Assert.All(AppConfig.Countries.Keys, code => Assert.Contains("Country" + code, english));
    }

    [Fact]
    public void ActivityTextLocalizesLayerNames()
    {
        var entry = new ActivityEntry(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), "LayerError", ["LayerHosts", "denied"]);
        Assert.Equal("[03:04:05]  Hosts file could not be updated. denied", entry.Text(Localization.ForLanguage("en")));
    }

    private static HashSet<string> Keys(string code)
    {
        using var stream = typeof(Localization).Assembly.GetManifestResourceStream($"AiFortress.Localization.{code}.json")!;
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.GetProperty("Messages").EnumerateObject().Select(property => property.Name).ToHashSet();
    }
}
