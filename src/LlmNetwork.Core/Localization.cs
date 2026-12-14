using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace LlmNetwork;

internal sealed class Localization(string code, string name, bool rightToLeft, Dictionary<string, string> messages)
{
    private const string ResourcePrefix = "LlmNetwork.Localization.";
    private static readonly IReadOnlyList<Localization> Catalogs = LoadCatalogs();

    public static IReadOnlyList<Localization> Available => Catalogs;
    public string Code { get; } = code;
    public string Name { get; } = name;
    public bool RightToLeft { get; } = rightToLeft;

    public static Localization ForLanguage(string? code) =>
        Catalogs.FirstOrDefault(language => language.Code.Equals(code, StringComparison.OrdinalIgnoreCase))
        ?? Catalogs[0];

    /// <summary>
    /// Suffixes tried before a plain key, so "Firewall@linux" or "Firewall@unix" can replace "Firewall" where the
    /// wording differs. Windows has none, so it always uses the plain keys.
    /// </summary>
    internal static IReadOnlyList<string> PlatformSuffixes { get; set; } =
        OperatingSystem.IsLinux() ? ["@linux", "@unix"] : OperatingSystem.IsMacOS() ? ["@macos", "@unix"] : [];

    public string this[string key] => Lookup(key) ?? Catalogs[0].Lookup(key) ?? key;

    public string Format(string key, params object[] values)
    {
        try
        {
            return string.Format(CultureInfo.InvariantCulture, this[key], values).TrimEnd();
        }
        catch (FormatException)
        {
            // An entry from a build whose message took fewer values: show the text without the placeholders.
            return System.Text.RegularExpressions.Regex.Replace(this[key], @"\s*\{\d+\}", "").Trim();
        }
    }

    private string? Lookup(string key)
    {
        foreach (var suffix in PlatformSuffixes)
            if (messages.TryGetValue(key + suffix, out var message))
                return message;
        return messages.GetValueOrDefault(key);
    }

    private static IReadOnlyList<Localization> LoadCatalogs()
    {
        var assembly = Assembly.GetExecutingAssembly();
        return assembly.GetManifestResourceNames()
            .Where(resource => resource.StartsWith(ResourcePrefix, StringComparison.Ordinal) && resource.EndsWith(".json"))
            .Select(resource =>
            {
                using var stream = assembly.GetManifestResourceStream(resource)!;
                var content = JsonSerializer.Deserialize<Catalog>(stream)!;
                var code = resource[ResourcePrefix.Length..^5];
                return new Localization(code, content.Name, content.RightToLeft, content.Messages);
            })
            .OrderBy(language => language.Code != "en")
            .ThenBy(language => language.Name, StringComparer.Ordinal)
            .ToArray();
    }

    private sealed record Catalog(string Name, bool RightToLeft, Dictionary<string, string> Messages);
}
