using System.ComponentModel;

namespace AiFortress.Platform.Windows.Tests;

public sealed class WindowsHostsFileTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("AiFortress.Hosts-");

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public void ReplaceRewritesTheFileAndLeavesNoTemporaryFiles()
    {
        var path = Path.Combine(_directory.FullName, "hosts");
        File.WriteAllLines(path, ["127.0.0.1 local.test"]);
        var hosts = new WindowsHostsFile(new RecordingRunner(), path);

        hosts.ReplaceLines(["127.0.0.1 local.test", "0.0.0.0 example.invalid"]);
        Assert.Equal(["127.0.0.1 local.test", "0.0.0.0 example.invalid"], hosts.ReadLines());
        Assert.Equal(["hosts"], _directory.GetFiles().Select(file => file.Name));
    }

    [Fact]
    public async Task FlushRunsIpconfigAndReportsFailures()
    {
        var runner = new RecordingRunner(_ => new CommandResult(1, "The requested operation requires elevation."));
        var hosts = new WindowsHostsFile(runner, Path.Combine(_directory.FullName, "hosts"));
        var failure = await Assert.ThrowsAsync<Win32Exception>(hosts.FlushDnsAsync);
        Assert.Equal(["ipconfig.exe /flushdns"], runner.Commands);
        Assert.Equal("The requested operation requires elevation.", failure.Message);
    }
}
