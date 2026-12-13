namespace LlmNetwork;

/// <summary>
/// Where the service keeps its files on each OS. Linux and macOS use the LLM-Network name; Windows keeps its existing
/// %ProgramData%\LLM-Network folder.
/// </summary>
internal sealed record UnixLayout(string ConfigPath, string StateDirectory, string SocketPath)
{
    public static UnixLayout Linux { get; } = new(
        "/etc/llm-network/config.json", "/var/lib/llm-network", "/run/llm-network/ctl.sock");

    // macOS has no /var/lib; machine-wide app data lives in /Library/Application Support.
    public static UnixLayout MacOS { get; } = new(
        "/Library/Application Support/LLM-Network/config.json", "/Library/Application Support/LLM-Network",
        "/var/run/llm-network/ctl.sock");

    public static UnixLayout Current => OperatingSystem.IsMacOS() ? MacOS : Linux;
}
