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
