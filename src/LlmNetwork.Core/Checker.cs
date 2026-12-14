using System.Net;
using System.Text.Json;

namespace LlmNetwork;

internal enum CheckState { Unknown, Ok, Violation }

internal sealed record CheckResult(
    CheckState IpState = CheckState.Unknown,
    CheckState TimeZoneState = CheckState.Unknown,
    string Ip = "",
    string Country = "",
    string TimeZone = "",
    string LookupFailure = "")
{
    public bool ShouldBlock(AppConfig config) => config.ProtectionEnabled &&
        (IpState == CheckState.Violation || TimeZoneState == CheckState.Violation ||
         (config.FailClosed && IpState == CheckState.Unknown));
}

internal sealed class Checker(HttpClient http, Func<string> readTimeZone)
{
    /// <summary>A service that reports the caller's public IP address and its country code.</summary>
    internal sealed record Provider(string Url, Func<string, (string? Ip, string? Country)> Parse)
    {
        public string Host => new Uri(Url).Host;

        public static Provider Json(string url, string countryField) =>
            new(url, body => ReadJson(body, countryField));
    }

    /// <summary>
    /// Tried in order until one answers; each check starts with the one that answered last. Several are listed because
    /// networks block or rate-limit individual services: one failing must not leave the country unknown.
    /// </summary>
    internal static readonly IReadOnlyList<Provider> Providers =
    [
        Provider.Json("https://api.country.is/", "country"),
        Provider.Json("https://ipinfo.io/json", "country"),
        Provider.Json("https://get.geojs.io/v1/ip/country.json", "country"),
        Provider.Json("https://ipwho.is/", "country_code"),
        Provider.Json("https://api.ip.sb/geoip", "country_code"),
        Provider.Json("https://ifconfig.co/json", "country_iso"),
        new("https://www.cloudflare.com/cdn-cgi/trace", ReadTrace),
    ];

    private int _first;

    public async Task<CheckResult> RunAsync(AppConfig config, CancellationToken cancellationToken)
    {
        var (location, failure) = await LookupAsync(cancellationToken).ConfigureAwait(false);
        var timeZone = readTimeZone();
        var timeZoneState = TimeZoneIds.Matches(timeZone, config.AllowedTimezones)
            ? CheckState.Ok : CheckState.Violation;
        if (location is not { } found)
            return new CheckResult(TimeZoneState: timeZoneState, TimeZone: timeZone, LookupFailure: failure);

        var ipState = config.CountryCode.Equals(found.Country, StringComparison.OrdinalIgnoreCase)
            ? CheckState.Ok : CheckState.Violation;
        return new CheckResult(ipState, timeZoneState, found.Ip, found.Country, timeZone);
    }

    private async Task<((string Ip, string Country)? Location, string Failure)> LookupAsync(CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        for (var attempt = 0; attempt < Providers.Count; attempt++)
        {
            var index = (_first + attempt) % Providers.Count;
            var provider = Providers[index];
            string reason;
            try
            {
                var body = await http.GetStringAsync(provider.Url, cancellationToken).ConfigureAwait(false);
                var (ip, country) = provider.Parse(body);
                if (IPAddress.TryParse(ip, out _) && country is { Length: 2 } && country.All(char.IsAsciiLetter))
                {
                    _first = index;
                    return ((ip!, country.ToUpperInvariant()), "");
                }
                reason = "unexpected reply";
            }
            catch (HttpRequestException ex)
            {
                reason = ex.StatusCode is { } status ? $"HTTP {(int)status}" : "no connection";
            }
            catch (JsonException)
            {
                reason = "unexpected reply";
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                reason = "timed out";
            }
            failures.Add($"{provider.Host}: {reason}");
        }

        return (null, string.Join(" · ", failures));
    }

    private static (string?, string?) ReadJson(string body, string countryField)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        return root.ValueKind == JsonValueKind.Object ? (GetString(root, "ip"), GetString(root, countryField)) : (null, null);
    }

    /// <summary>Cloudflare's trace: one "key=value" per line, with the address in "ip" and the country in "loc".</summary>
    private static (string?, string?) ReadTrace(string body)
    {
        var values = body.Split('\n')
            .Select(line => line.Trim().Split('=', 2))
            .Where(pair => pair.Length == 2)
            .GroupBy(pair => pair[0])
            .ToDictionary(group => group.Key, group => group.First()[1]);
        return (values.GetValueOrDefault("ip"), values.GetValueOrDefault("loc"));
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
}
