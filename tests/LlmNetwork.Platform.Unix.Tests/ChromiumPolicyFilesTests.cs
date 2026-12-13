using System.Text.Json;

namespace LlmNetwork.Platform.Unix.Tests;

public sealed class ChromiumPolicyFilesTests : IDisposable
{
    private const string Chrome = "/etc/opt/chrome/policies/managed";
    private const string Edge = "/etc/opt/edge/policies/managed";

    private readonly ScratchRoot _scratch = new();
    private ChromiumPolicyFiles Policy => new(_scratch.Root, [Chrome, Edge]);

    public void Dispose() => _scratch.Dispose();

    private string[] Blocklist(string directory) => JsonDocument.Parse(File.ReadAllText(_scratch.Path($"{directory}/llm-network.json")))
        .RootElement.GetProperty("URLBlocklist").EnumerateArray().Select(entry => entry.GetString()!).ToArray();

    [Fact]
    public async Task EnablingWritesAWorldReadablePolicyFileForEveryBrowser()
    {
        await Policy.UpdateAsync(true, ["a.invalid", "b.invalid"]);
        foreach (var directory in new[] { Chrome, Edge })
        {
            Assert.Equal(["a.invalid", "b.invalid"], Blocklist(directory));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
                File.GetUnixFileMode(_scratch.Path($"{directory}/llm-network.json")));
        }
    }

    [Fact]
    public async Task EntriesFromOtherPolicyFilesAreKept()
    {
        _scratch.Write($"{Chrome}/corporate.json", """
            // Managed by IT
            { "URLBlocklist": ["social.example", "A.INVALID"], "HomepageLocation": "https://intranet.example", }
            """);
        _scratch.Write($"{Chrome}/broken.json", "{ not json");
        await Policy.UpdateAsync(true, ["a.invalid"]);

        Assert.Equal(["a.invalid", "social.example"], Blocklist(Chrome));
        Assert.Contains("social.example", File.ReadAllText(_scratch.Path($"{Chrome}/corporate.json")));
    }

    [Fact]
    public async Task DisablingRemovesTheFileAndOnlyTheDirectoriesItCreated()
    {
        _scratch.Write($"{Chrome}/corporate.json", """{ "URLBlocklist": ["social.example"] }""");
        Directory.CreateDirectory(_scratch.Path("/etc/opt"));
        await Policy.UpdateAsync(true, ["a.invalid"]);
        Assert.True(File.Exists(_scratch.Path(ChromiumPolicyFiles.CreatedRecordPath)));

        await Policy.UpdateAsync(false, ["a.invalid"]);

        Assert.False(File.Exists(_scratch.Path($"{Chrome}/llm-network.json")));
        Assert.True(File.Exists(_scratch.Path($"{Chrome}/corporate.json")));
        Assert.False(Directory.Exists(_scratch.Path("/etc/opt/edge")));
        Assert.True(Directory.Exists(_scratch.Path("/etc/opt")));
        Assert.False(File.Exists(_scratch.Path(ChromiumPolicyFiles.CreatedRecordPath)));
    }

    [Fact]
    public async Task DisablingWithNothingAppliedChangesNothing()
    {
        await Policy.UpdateAsync(false, ["a.invalid"]);
        Assert.False(Directory.Exists(_scratch.Path("/etc")));
        Assert.False(Directory.Exists(_scratch.Path("/var")));
    }

    [Fact]
    public async Task ReEnablingReplacesTheEntries()
    {
        await Policy.UpdateAsync(true, ["a.invalid", "b.invalid"]);
        await Policy.UpdateAsync(true, ["b.invalid"]);
        Assert.Equal(["b.invalid"], Blocklist(Edge));
    }

    [Fact]
    public void TheDefaultListCoversEveryChromiumFamilyBrowser() =>
        Assert.Equal(["/etc/opt/chrome/policies/managed", "/etc/chromium/policies/managed",
            "/etc/chromium-browser/policies/managed", "/etc/opt/edge/policies/managed", "/etc/brave/policies/managed"],
            ChromiumPolicyFiles.LinuxDirectories);
}
