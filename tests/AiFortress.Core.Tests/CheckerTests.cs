using System.Net;

namespace AiFortress.Core.Tests;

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
