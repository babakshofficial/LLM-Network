namespace LlmNetwork;

/// <summary>
/// Where system files live. The real root is "/"; tests and dry runs use a scratch directory so the same code edits
/// e.g. &lt;scratch&gt;/etc/hosts instead of /etc/hosts.
/// </summary>
internal sealed class UnixRoot
{
    public static UnixRoot System { get; } = new("/");

    public UnixRoot(string path) => Path = global::System.IO.Path.GetFullPath(path);

    public string Path { get; }

    public bool IsSystem => Path == "/";

    /// <summary>Maps an absolute system path such as /etc/hosts into this root.</summary>
    public string Map(string absolutePath) =>
        IsSystem ? absolutePath : global::System.IO.Path.Combine(Path, absolutePath.TrimStart('/'));
}

internal static class UnixCommands
{
    private static readonly string[] SearchDirectories =
        ["/usr/local/sbin", "/usr/local/bin", "/usr/sbin", "/usr/bin", "/sbin", "/bin"];

    /// <summary>Whether a tool is installed in a standard location, whatever PATH the service was started with.</summary>
    public static bool Exists(string name) =>
        SearchDirectories.Any(directory => File.Exists(System.IO.Path.Combine(directory, name)));

    public static void EnsureSuccess(CommandResult result)
    {
        if (result.ExitCode != 0)
            throw new CommandFailedException(result);
    }
}

/// <summary>A system tool exited with an error; the message is what the tool printed.</summary>
internal sealed class CommandFailedException(CommandResult result) : Exception(result.Message)
{
    public int ExitCode { get; } = result.ExitCode;
}
