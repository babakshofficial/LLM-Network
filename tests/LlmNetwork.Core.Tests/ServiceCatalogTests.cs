namespace LlmNetwork.Core.Tests;

public sealed class ServiceCatalogTests
{
    [Theory]
    [InlineData("claude.exe", "", true)]
    [InlineData("Claude.EXE", "", true)]
    [InlineData("claude-code.exe", "", true)]
    [InlineData("node.exe", @"node C:\packages\@anthropic-ai\claude-code\cli.js", true)]
    [InlineData("node.exe", "node /usr/lib/node_modules/@anthropic-ai/claude-code/cli.js", true)]
    [InlineData("node.exe", "node server.js", false)]
    [InlineData("pwsh.exe", @"cd C:\packages\@anthropic-ai\claude-code", false)]
    [InlineData("LLM-Network.exe", "", false)]
    public void ClaudeProcessMatchingIsScoped(string name, string commandLine, bool expected) =>
        Assert.Equal(expected, ServiceCatalog.Claude.MatchesProcess!(name, commandLine));

    [Fact]
    public void ClaudeProfileCoversWebAndApiDomains()
    {
        Assert.Contains("claude.ai", ServiceCatalog.Claude.NetworkDomains);
        Assert.Contains("api.anthropic.com", ServiceCatalog.Claude.NetworkDomains);
        Assert.All(ServiceCatalog.Claude.BrowserDomains, domain =>
            Assert.Contains(ServiceCatalog.Claude.NetworkDomains, network => network == domain));
        Assert.Equal([ServiceCatalog.Claude], ServiceCatalog.Supported);
    }
}
