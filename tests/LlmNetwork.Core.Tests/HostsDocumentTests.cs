namespace LlmNetwork.Core.Tests;

public sealed class HostsDocumentTests
{
    [Fact]
    public void CleanupPreservesOtherEntries()
    {
        string[] lines = ["# custom", "# >>> ClaudeGuard", "0.0.0.0 example.invalid", "# <<< ClaudeGuard", "127.0.0.1 local.test"];
        Assert.Equal([lines[0], lines[^1]], HostsDocument.WithoutOwnedEntries(lines));
    }

    [Fact]
    public void UnmatchedMarkerDoesNotEraseTrailingLines()
    {
        string[] lines = ["# >>> ClaudeGuard", "127.0.0.1 local.test"];
        Assert.Equal(lines, HostsDocument.WithoutOwnedEntries(lines));
    }

    [Fact]
    public void NestedBeginMarkerKeepsTheUnclosedBlock()
    {
        string[] lines = ["# >>> ClaudeGuard", "1.1.1.1 keep", "  # >>> ClaudeGuard  ", "0.0.0.0 drop", "# <<< ClaudeGuard", "tail"];
        Assert.Equal(["# >>> ClaudeGuard", "1.1.1.1 keep", "tail"], HostsDocument.WithoutOwnedEntries(lines));
    }

    [Fact]
    public void RenderReplacesAnExistingBlockAtTheEnd()
    {
        string[] lines = ["# >>> ClaudeGuard", "0.0.0.0 old.invalid", "# <<< ClaudeGuard", "127.0.0.1 local.test"];
        Assert.Equal(["127.0.0.1 local.test", "# >>> ClaudeGuard", "0.0.0.0 a.invalid", "0.0.0.0 b.invalid", "# <<< ClaudeGuard"],
            HostsDocument.Render(lines, enabled: true, ["a.invalid", "b.invalid"]));
        Assert.Equal(["127.0.0.1 local.test"], HostsDocument.Render(lines, enabled: false, ["a.invalid"]));
    }

    [Fact]
    public void LinuxAndMacOSUseTheirOwnMarkersAndLeaveWindowsOnesAlone()
    {
        string[] lines = ["# >>> ClaudeGuard", "0.0.0.0 old.invalid", "# <<< ClaudeGuard"];
        var rendered = HostsDocument.Render(lines, enabled: true, ["a.invalid"], HostsMarkers.Unix);
        Assert.Equal([.. lines, "# >>> LLM-Network", "0.0.0.0 a.invalid", "# <<< LLM-Network"], rendered);
        Assert.Equal(lines, HostsDocument.WithoutOwnedEntries([.. rendered], HostsMarkers.Unix));
    }
}
