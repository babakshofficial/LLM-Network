using System.Text.Json;

namespace LlmNetwork;

internal sealed class AppConfig
{
    public const int MinimumInterval = 5;
    public const int MaximumInterval = 3600;

    /// <summary>
    /// 2 adds this field and allows IANA time zone IDs next to Windows IDs. Files without it are version 1 and load
    /// unchanged; builds that predate it ignore the field, so a saved file still opens in them.
    /// </summary>
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string CountryCode { get; set; } = "US";
    public string Language { get; set; } = "en";
    public int CheckIntervalSeconds { get; set; } = 30;
    public bool ProtectionEnabled { get; set; } = true;
    public bool BlockFirewall { get; set; } = true;
    public bool BlockHosts { get; set; } = true;
    public bool BlockBrowserPolicy { get; set; } = true;
    public bool KillProcesses { get; set; } = true;
    public bool FailClosed { get; set; } = false;

    /// <summary>
    /// macOS only: also write Chrome and Edge policies to Managed Preferences. Off by default until that mechanism is
    /// verified on each supported macOS version; other platforms ignore it.
    /// </summary>
    public bool MacBrowserPolicy { get; set; } = false;
    public List<string> AllowedTimezones { get; set; } = new();

    public static IReadOnlyDictionary<string, string[]> Countries { get; } = new Dictionary<string, string[]>
    {
        ["US"] = [
            "Eastern Standard Time", "Central Standard Time", "Mountain Standard Time",
            "Pacific Standard Time", "Alaskan Standard Time", "Hawaiian Standard Time",
            "US Eastern Standard Time", "US Mountain Standard Time", "Aleutian Standard Time"],
        ["CA"] = [
            "Eastern Standard Time", "Central Standard Time", "Mountain Standard Time",
            "Pacific Standard Time", "Atlantic Standard Time", "Newfoundland Standard Time"],
        ["GB"] = ["GMT Standard Time"],
        ["DE"] = ["W. Europe Standard Time", "Central Europe Standard Time"],
        ["NL"] = ["W. Europe Standard Time"],
        ["FR"] = ["Romance Standard Time", "W. Europe Standard Time"],
        ["JP"] = ["Tokyo Standard Time"],
        ["SG"] = ["Singapore Standard Time"],
        ["AU"] = ["AUS Eastern Standard Time", "AUS Central Standard Time", "W. Australia Standard Time"],
        // European countries, each with the Windows zones of the IANA zones it uses (ICU's CLDR mapping). Kosovo has
        // no IANA zone of its own and uses Belgrade's; Ukraine lists Kyiv only.
        ["AD"] = ["W. Europe Standard Time"],
        ["AL"] = ["Central Europe Standard Time"],
        ["AT"] = ["W. Europe Standard Time"],
        ["BA"] = ["Central European Standard Time"],
        ["BE"] = ["Romance Standard Time"],
        ["BG"] = ["FLE Standard Time"],
        ["BY"] = ["Belarus Standard Time"],
        ["CH"] = ["W. Europe Standard Time"],
        ["CY"] = ["GTB Standard Time"],
        ["CZ"] = ["Central Europe Standard Time"],
        ["DK"] = ["Romance Standard Time"],
        ["EE"] = ["FLE Standard Time"],
        ["ES"] = ["Romance Standard Time", "GMT Standard Time"],
        ["FI"] = ["FLE Standard Time"],
        ["GR"] = ["GTB Standard Time"],
        ["HR"] = ["Central European Standard Time"],
        ["HU"] = ["Central Europe Standard Time"],
        ["IE"] = ["GMT Standard Time"],
        ["IS"] = ["Greenwich Standard Time"],
        ["IT"] = ["W. Europe Standard Time"],
        ["LI"] = ["W. Europe Standard Time"],
        ["LT"] = ["FLE Standard Time"],
        ["LU"] = ["W. Europe Standard Time"],
        ["LV"] = ["FLE Standard Time"],
        ["MC"] = ["W. Europe Standard Time"],
        ["MD"] = ["E. Europe Standard Time"],
        ["ME"] = ["Central Europe Standard Time"],
        ["MK"] = ["Central European Standard Time"],
        ["MT"] = ["W. Europe Standard Time"],
        ["NO"] = ["W. Europe Standard Time"],
        ["PL"] = ["Central European Standard Time"],
        ["PT"] = ["GMT Standard Time", "Azores Standard Time"],
        ["RO"] = ["GTB Standard Time"],
        ["RS"] = ["Central Europe Standard Time"],
        ["RU"] = [
            "Kaliningrad Standard Time", "Russian Standard Time", "Volgograd Standard Time",
            "Astrakhan Standard Time", "Saratov Standard Time", "Russia Time Zone 3",
            "Ekaterinburg Standard Time", "Omsk Standard Time", "N. Central Asia Standard Time",
            "Altai Standard Time", "Tomsk Standard Time", "North Asia Standard Time",
            "North Asia East Standard Time", "Transbaikal Standard Time", "Yakutsk Standard Time",
            "Vladivostok Standard Time", "Magadan Standard Time", "Sakhalin Standard Time",
            "Russia Time Zone 10", "Russia Time Zone 11"],
        ["SE"] = ["W. Europe Standard Time"],
        ["SI"] = ["Central Europe Standard Time"],
        ["SK"] = ["Central Europe Standard Time"],
        ["SM"] = ["W. Europe Standard Time"],
        ["UA"] = ["FLE Standard Time"],
        ["VA"] = ["W. Europe Standard Time"],
        ["XK"] = ["Central Europe Standard Time"],
    };

    public static List<string> ParseTimezones(IEnumerable<string?> lines) => lines
        .Select(line => line?.Trim() ?? "")
        .Where(line => line.Length != 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    public AppConfig Snapshot()
    {
        var copy = (AppConfig)MemberwiseClone();
        copy.AllowedTimezones = [.. AllowedTimezones];
        return copy;
    }

    /// <summary>
    /// IANA zones added to a country's defaults on Linux and macOS, where newer ICU data no longer counts them as one
    /// of the country's Windows zones. British Columbia has kept UTC−7 all year since November 2026, so newer data
    /// stops mapping America/Vancouver to Pacific Standard Time. Windows defaults are unchanged.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string[]> UnixAdditions = new Dictionary<string, string[]>
    {
        ["CA"] = ["America/Vancouver"],
    };

    /// <summary>Country codes sorted by their name in <paramref name="language"/>, for the country pickers.</summary>
    public static string[] CountryCodesByName(Localization language)
    {
        var order = StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo(language.Code), ignoreCase: true);
        return [.. Countries.Keys.OrderBy(code => language["Country" + code], order)];
    }

    /// <summary>The zones a country starts with: its Windows defaults, plus <see cref="UnixAdditions"/> off Windows.</summary>
    public static string[] DefaultTimeZones(string countryCode) => OperatingSystem.IsWindows()
        ? [.. Countries[countryCode]]
        : [.. Countries[countryCode], .. UnixAdditions.GetValueOrDefault(countryCode, [])];

    internal void Normalize()
    {
        // Keep a newer version so this build does not claim to understand a file written by a later one.
        SchemaVersion = Math.Max(SchemaVersion, CurrentSchemaVersion);
        CountryCode = CountryCode?.Trim().ToUpperInvariant() ?? "US";
        if (!Countries.ContainsKey(CountryCode))
            CountryCode = "US";

        Language = Localization.ForLanguage(Language).Code;
        CheckIntervalSeconds = Math.Clamp(CheckIntervalSeconds, MinimumInterval, MaximumInterval);
        AllowedTimezones = ParseTimezones(AllowedTimezones ?? []);
        if (AllowedTimezones.Count == 0)
            AllowedTimezones = [.. DefaultTimeZones(CountryCode)];
    }
}

internal sealed class ConfigStore(string path, string? previousPath = null)
{
    private static string ProgramData => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    public static string DefaultPath { get; } = Path.Combine(
        ProgramData, "LLM-Network", "config.json");
    public static string LegacyPath { get; } = Path.Combine(ProgramData, "ClaudeGuard", "config.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public AppConfig Load(out string? error)
    {
        var config = new AppConfig();
        error = null;
        try
        {
            config = JsonSerializer.Deserialize<AppConfig>(Read()) ?? config;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // First run.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            error = ex.Message;
        }

        config.Normalize();
        return config;
    }

    private string Read()
    {
        try { return File.ReadAllText(path); }
        catch (Exception ex) when (previousPath != null && (ex is FileNotFoundException or DirectoryNotFoundException))
        {
            return File.ReadAllText(previousPath);
        }
    }

    public void Save(AppConfig config)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(config, JsonOptions));
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }
}
