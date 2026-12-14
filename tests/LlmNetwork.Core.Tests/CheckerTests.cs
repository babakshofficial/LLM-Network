using System.Net;

namespace LlmNetwork.Core.Tests;

public sealed class CheckerTests
{
    private const string Zone = "Pacific Standard Time";

    [Fact]
    public async Task UsesTheFallbackProviderWhenThePrimaryReturnsInvalidData()
    {
        using var http = new HttpClient(new FakeHttp(request => request.RequestUri!.Host == "api.country.is"
            ? Reply("""{"ip":17,"country":"?"}""") : Reply("""{"ip":"192.0.2.14","country":"us"}""")));
        var config = new AppConfig { AllowedTimezones = [Zone] };
        var result = await new Checker(http, () => Zone).RunAsync(config, CancellationToken.None);

        Assert.Equal("192.0.2.14", result.Ip);
        Assert.Equal("US", result.Country);
        Assert.Equal(CheckState.Ok, result.IpState);
        Assert.Equal(CheckState.Ok, result.TimeZoneState);
        Assert.False(result.ShouldBlock(config));
    }

    [Fact]
    public async Task CountryMismatchBlocks()
    {
        using var http = new HttpClient(new FakeHttp(_ => Reply("""{"ip":"192.0.2.14","country":"DE"}""")));
        var config = new AppConfig { AllowedTimezones = [Zone] };
        var result = await new Checker(http, () => Zone).RunAsync(config, CancellationToken.None);

        Assert.Equal(CheckState.Violation, result.IpState);
        Assert.True(result.ShouldBlock(config));
    }

    [Fact]
    public async Task TimeZoneMismatchBlocksUnlessProtectionIsPaused()
    {
        using var http = new HttpClient(new FakeHttp(_ => Reply("""{"ip":"192.0.2.14","country":"US"}""")));
        var config = new AppConfig { AllowedTimezones = ["Eastern Standard Time"] };
        var result = await new Checker(http, () => Zone).RunAsync(config, CancellationToken.None);

        Assert.Equal(CheckState.Violation, result.TimeZoneState);
        Assert.True(result.ShouldBlock(config));
        config.ProtectionEnabled = false;
        Assert.False(result.ShouldBlock(config));
    }

    [Fact]
    public async Task TimeZoneComparisonIgnoresCase()
    {
        using var http = new HttpClient(new FakeHttp(_ => Reply("""{"ip":"192.0.2.14","country":"US"}""")));
        var config = new AppConfig { AllowedTimezones = [Zone.ToUpperInvariant()] };
        var result = await new Checker(http, () => Zone).RunAsync(config, CancellationToken.None);
        Assert.Equal(CheckState.Ok, result.TimeZoneState);
    }

    [Fact]
    public async Task AnIanaTimeZoneSatisfiesItsWindowsEquivalent()
    {
        using var http = new HttpClient(new FakeHttp(_ => Reply("""{"ip":"192.0.2.14","country":"CA"}""")));
        var config = new AppConfig { CountryCode = "CA", AllowedTimezones = [.. AppConfig.Countries["CA"]] };
        var result = await new Checker(http, () => "America/Toronto").RunAsync(config, CancellationToken.None);
        Assert.Equal(CheckState.Ok, result.TimeZoneState);
        Assert.Equal("America/Toronto", result.TimeZone);

        result = await new Checker(http, () => "Europe/Paris").RunAsync(config, CancellationToken.None);
        Assert.Equal(CheckState.Violation, result.TimeZoneState);
    }

    [Fact]
    public async Task OfflineStaysUnknownAndOnlyBlocksWhenFailClosed()
    {
        using var http = new HttpClient(new FakeHttp(_ => throw new HttpRequestException()));
        var config = new AppConfig { AllowedTimezones = [Zone] };
        var result = await new Checker(http, () => Zone).RunAsync(config, CancellationToken.None);

        Assert.Equal(CheckState.Unknown, result.IpState);
        Assert.Equal(Zone, result.TimeZone);
        Assert.False(result.ShouldBlock(config));
        config.FailClosed = true;
        Assert.True(result.ShouldBlock(config));
    }

    [Fact]
    public async Task CancellationIsNotSwallowed()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        using var http = new HttpClient(new FakeHttp(_ => Reply("{}")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new Checker(http, () => Zone).RunAsync(new AppConfig(), cancel.Token));
    }

    [Fact]
    public async Task FallsBackThroughEveryServiceUpToCloudflare()
    {
        using var http = new HttpClient(new FakeHttp(request => request.RequestUri!.Host == "www.cloudflare.com"
            ? Reply("fl=1\nip=192.0.2.14\nloc=GB\nwarp=off\n") : throw new HttpRequestException()));
        var result = await new Checker(http, () => Zone).RunAsync(new AppConfig { CountryCode = "GB", AllowedTimezones = [Zone] },
            CancellationToken.None);
        Assert.Equal(("192.0.2.14", "GB", CheckState.Ok), (result.Ip, result.Country, result.IpState));
        Assert.Equal("", result.LookupFailure);
    }

    [Fact]
    public async Task ReadsTheCountryCodeRatherThanTheCountryName()
    {
        using var http = new HttpClient(new FakeHttp(request => request.RequestUri!.Host == "ipwho.is"
            ? Reply("""{"ip":"192.0.2.14","country":"United Kingdom","country_code":"GB","success":true}""")
            : throw new HttpRequestException()));
        var result = await new Checker(http, () => Zone).RunAsync(new AppConfig { AllowedTimezones = [Zone] }, CancellationToken.None);
        Assert.Equal("GB", result.Country);
    }

    [Fact]
    public async Task StartsWithTheServiceThatAnsweredLast()
    {
        var hosts = new List<string>();
        using var http = new HttpClient(new FakeHttp(request =>
        {
            hosts.Add(request.RequestUri!.Host);
            return request.RequestUri.Host == "get.geojs.io"
                ? Reply("""{"ip":"192.0.2.14","country":"US"}""") : new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        }));
        var checker = new Checker(http, () => Zone);
        await checker.RunAsync(new AppConfig { AllowedTimezones = [Zone] }, CancellationToken.None);
        Assert.Equal(["api.country.is", "ipinfo.io", "get.geojs.io"], hosts);

        hosts.Clear();
        var result = await checker.RunAsync(new AppConfig { AllowedTimezones = [Zone] }, CancellationToken.None);
        Assert.Equal(["get.geojs.io"], hosts);
        Assert.Equal("US", result.Country);
    }

    [Fact]
    public async Task SaysWhyEveryServiceFailed()
    {
        using var http = new HttpClient(new FakeHttp(request => request.RequestUri!.Host switch
        {
            "api.country.is" => throw new HttpRequestException("The SSL connection could not be established"),
            "ipinfo.io" => new HttpResponseMessage(HttpStatusCode.TooManyRequests),
            "get.geojs.io" => Reply("<html>blocked</html>"),
            "ipwho.is" => Reply("""{"success":false}"""),
            _ => throw new TaskCanceledException(),
        }));
        var result = await new Checker(http, () => Zone).RunAsync(new AppConfig { AllowedTimezones = [Zone] }, CancellationToken.None);

        Assert.Equal(CheckState.Unknown, result.IpState);
        var reasons = result.LookupFailure.Split(" · ");
        Assert.Equal(Checker.Providers.Count, reasons.Length);
        Assert.Equal("api.country.is: no connection", reasons[0]);
        Assert.Equal("ipinfo.io: HTTP 429", reasons[1]);
        Assert.Equal("get.geojs.io: unexpected reply", reasons[2]);
        Assert.Equal("ipwho.is: unexpected reply", reasons[3]);
        Assert.Equal("www.cloudflare.com: timed out", reasons[^1]);
    }

    private static HttpResponseMessage Reply(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private sealed class FakeHttp(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }
}
