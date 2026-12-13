namespace LlmNetwork.Platform.Unix.Tests;

/// <summary>A temporary directory standing in for "/".</summary>
public sealed class ScratchRoot : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("LlmNetwork.Root-");

    internal UnixRoot Root => new(_directory.FullName);

    public string Path(string absolute) => System.IO.Path.Combine(_directory.FullName, absolute.TrimStart('/'));

    public string Write(string absolute, string content)
    {
        var path = Path(absolute);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
