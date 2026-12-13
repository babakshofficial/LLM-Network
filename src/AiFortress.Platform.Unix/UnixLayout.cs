namespace AiFortress;

/// <summary>Where the service keeps its files on each OS. Windows keeps everything under %ProgramData%\AiFortress.</summary>
internal sealed record UnixLayout(string ConfigPath, string StateDirectory, string SocketPath)
{
    public static UnixLayout Linux { get; } = new(
        "/etc/aifortress/config.json", "/var/lib/aifortress", "/run/aifortress/ctl.sock");

    // macOS has no /var/lib; machine-wide app data lives in /Library/Application Support.
    public static UnixLayout MacOS { get; } = new(
        "/Library/Application Support/AiFortress/config.json", "/Library/Application Support/AiFortress",
        "/var/run/aifortress/ctl.sock");

    public static UnixLayout Current => OperatingSystem.IsMacOS() ? MacOS : Linux;
}
