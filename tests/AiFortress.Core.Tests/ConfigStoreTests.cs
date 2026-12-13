namespace AiFortress.Core.Tests;

public sealed class ConfigStoreTests : IDisposable
{
    private const string Zone = "Pacific Standard Time";
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("AiFortress.Core.Tests-");

    public void Dispose() => _directory.Delete(recursive: true);

    private string PathFor(string name) => Path.Combine(_directory.FullName, name);

    [Fact]
    public void LegacySettingsAreNormalized()
    {
        var path = PathFor("legacy.json");
        File.WriteAllText(path, """{"CountryCode":"ca","CheckIntervalSeconds":-2,"AllowedTimezones":[" Pacific Standard Time "]}""");
        var config = new ConfigStore(path).Load(out var error);

        Assert.Null(error);
        Assert.Equal("CA", config.CountryCode);
        Assert.Equal("en", config.Language);
        Assert.Equal([Zone], config.AllowedTimezones);
        Assert.Equal(AppConfig.MinimumInterval, config.CheckIntervalSeconds);
    }

    [Fact]
    public void FallsBackToThePreviousPathUntilANewFileIsSaved()
    {
        var legacy = PathFor("legacy.json");
        new ConfigStore(legacy).Save(new AppConfig { CountryCode = "CA" });
        var upgraded = new ConfigStore(PathFor("AiFortress.json"), legacy);

        Assert.Equal("CA", upgraded.Load(out _).CountryCode);
        upgraded.Save(new AppConfig { CountryCode = "FR" });
        Assert.Equal("FR", upgraded.Load(out _).CountryCode);
        Assert.Equal("CA", new ConfigStore(legacy).Load(out _).CountryCode);
    }

    [Fact]
    public void InvalidValuesAreClampedOrDefaulted()
    {
        var path = PathFor("invalid.json");
        File.WriteAllText(path, """{"CountryCode":null,"CheckIntervalSeconds":2147483647,"AllowedTimezones":null,"Language":"xx"}""");
        var config = new ConfigStore(path).Load(out var error);

        Assert.Null(error);
        Assert.Equal("US", config.CountryCode);
        Assert.Equal(AppConfig.MaximumInterval, config.CheckIntervalSeconds);
        Assert.Equal(AppConfig.Countries["US"], config.AllowedTimezones);
        Assert.Equal("en", config.Language);
    }

    [Fact]
    public void UnknownCountryFallsBackToUnitedStates()
    {
        var path = PathFor("country.json");
        File.WriteAllText(path, """{"CountryCode":"zz"}""");
        Assert.Equal("US", new ConfigStore(path).Load(out _).CountryCode);
    }

    [Fact]
    public void MalformedJsonReportsAnErrorAndUsesDefaults()
    {
        var path = PathFor("broken.json");
        File.WriteAllText(path, "{");
        var config = new ConfigStore(path).Load(out var error);

        Assert.NotNull(error);
        Assert.NotEmpty(config.AllowedTimezones);
    }

    [Fact]
    public void MissingFileIsAFirstRunWithoutError()
    {
        var config = new ConfigStore(PathFor(Path.Combine("missing", "config.json"))).Load(out var error);
        Assert.Null(error);
        Assert.Equal("US", config.CountryCode);
    }

    [Fact]
    public void SaveRoundTripsEveryPropertyAndLeavesNoTemporaryFile()
    {
        var path = PathFor(Path.Combine("nested", "config.json"));
        var store = new ConfigStore(path);
        var saved = new AppConfig
        {
            CountryCode = "JP", Language = "fa", CheckIntervalSeconds = 120, ProtectionEnabled = false,
            BlockFirewall = false, BlockHosts = false, BlockBrowserPolicy = false, KillProcesses = false,
            FailClosed = true, AllowedTimezones = ["Tokyo Standard Time"]
        };
        store.Save(saved);
        var loaded = store.Load(out _);

        Assert.Equivalent(saved, loaded);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void UnknownPropertiesAreIgnored()
    {
        // Lets a newer build add fields (e.g. a schema version) without breaking this one.
        var path = PathFor("future.json");
        File.WriteAllText(path, """{"SchemaVersion":2,"CountryCode":"GB","Future":{"x":1}}""");
        var config = new ConfigStore(path).Load(out var error);
        Assert.Null(error);
        Assert.Equal("GB", config.CountryCode);
    }

    [Fact]
    public void SnapshotCopiesTheTimeZoneList()
    {
        var config = new AppConfig { AllowedTimezones = [Zone] };
        var copy = config.Snapshot();
        copy.AllowedTimezones.Add("UTC");
        Assert.Equal([Zone], config.AllowedTimezones);
    }

    [Fact]
    public void ParseTimezonesTrimsSkipsBlanksAndDeduplicatesIgnoringCase()
    {
        Assert.Equal([Zone, "UTC"], AppConfig.ParseTimezones([" Pacific Standard Time ", "", null, "pacific standard time", "UTC"]));
    }

    [Fact]
    public void FilesWithoutASchemaVersionLoadAsTheCurrentVersion()
    {
        var path = PathFor("v1.json");
        File.WriteAllText(path, """{"CountryCode":"CA","AllowedTimezones":["Eastern Standard Time"]}""");
        var config = new ConfigStore(path).Load(out _);
        Assert.Equal(AppConfig.CurrentSchemaVersion, config.SchemaVersion);
        Assert.Equal(["Eastern Standard Time"], config.AllowedTimezones);
    }

    [Fact]
    public void SavedFilesRecordTheSchemaVersionAndKeepIanaIds()
    {
        var path = PathFor("v2.json");
        new ConfigStore(path).Save(new AppConfig { CountryCode = "CA", AllowedTimezones = ["America/Toronto", "Atlantic Standard Time"] });
        Assert.Contains("\"SchemaVersion\": 2", File.ReadAllText(path));
        Assert.Equal(["America/Toronto", "Atlantic Standard Time"], new ConfigStore(path).Load(out _).AllowedTimezones);
    }

    [Fact]
    public void ANewerSchemaVersionIsNotDowngraded()
    {
        var path = PathFor("v9.json");
        File.WriteAllText(path, """{"SchemaVersion":9,"CountryCode":"GB"}""");
        Assert.Equal(9, new ConfigStore(path).Load(out _).SchemaVersion);
    }
}
