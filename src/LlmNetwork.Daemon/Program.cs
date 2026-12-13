using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace LlmNetwork;

internal sealed record DaemonOptions(bool RemoveProtection, bool DryRun, string? Root, string? Socket)
{
    public const string Usage = """
        Usage: llm-networkd [--dry-run [--root DIR]] [--socket PATH]
               llm-networkd --remove-protection [--dry-run --root DIR]

          --remove-protection  Lift every protection layer and exit (0 removed, 1 failed, 2 service running).
          --dry-run            Record system commands instead of running them and edit files under --root.
          --root DIR           Directory standing in for / in a dry run (default: a new temporary directory).
          --socket PATH        Control socket (default: /run/llm-network/ctl.sock, or under --root in a dry run).
        """;

    /// <summary>Null when the arguments are not valid.</summary>
    public static DaemonOptions? Parse(IReadOnlyList<string> args)
    {
        var options = new DaemonOptions(false, false, null, null);
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--remove-protection": options = options with { RemoveProtection = true }; break;
                case "--dry-run": options = options with { DryRun = true }; break;
                case "--root" when i + 1 < args.Count: options = options with { Root = args[++i] }; break;
                case "--socket" when i + 1 < args.Count: options = options with { Socket = args[++i] }; break;
                default: return null;
            }
        }
        return options.Root is not null && !options.DryRun ? null : options;
    }
}

internal static class Program
{
    private const string ConfigPath = "/etc/llm-network/config.json";

    private static async Task<int> Main(string[] args)
    {
        if (DaemonOptions.Parse(args) is not { } options)
        {
            Console.Error.WriteLine(DaemonOptions.Usage);
            return 64;
        }
        if (!OperatingSystem.IsLinux())
        {
            Console.Error.WriteLine("This service currently supports Linux only.");
            return 1;
        }
        if (!options.DryRun && Environment.UserName != "root")
        {
            Console.Error.WriteLine("llm-networkd must run as root. Use --dry-run to try it without changing the system.");
            return 1;
        }

        var root = options.DryRun
            ? new UnixRoot(options.Root ?? Directory.CreateTempSubdirectory("llm-networkd-").FullName)
            : UnixRoot.System;
        var socketPath = options.Socket ?? (options.DryRun ? root.Map("/run/llm-network/ctl.sock") : DaemonProtocol.DefaultSocketPath);
        ICommandRunner commands;
        IProcessTerminator terminator;
        if (options.DryRun)
        {
            PrepareDryRunRoot(root);
            var recorder = new DryRunCommandRunner();
            recorder.CommandRecorded += line => Console.WriteLine($"[dry run] {line}");
            commands = recorder;
            var stopper = new DryRunTerminator();
            stopper.Recorded += pid => Console.WriteLine($"[dry run] would stop process {pid}");
            terminator = stopper;
            Console.WriteLine($"[dry run] Using {root.Path} as /; nothing outside it is changed.");
        }
        else
        {
            commands = new UnixCommandRunner();
            terminator = new SignalTerminator();
        }

        var profiles = ServiceCatalog.Supported;
        var (platform, timeZone) = LinuxProtection.Create(root, commands, terminator);
        var enforcer = new ProtectionEnforcer(profiles, platform);

        if (options.RemoveProtection)
        {
            if (await IsServiceRunningAsync(socketPath))
                return 2;
            var clean = await enforcer.ReconcileAsync(new AppConfig(), false, (key, values) =>
                Console.Error.WriteLine(new ActivityEntry(DateTimeOffset.Now, key, values).Text(Localization.ForLanguage("en"))));
            return clean ? 0 : 1;
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        var store = new ConfigStore(root.Map(ConfigPath));
        using var host = new DaemonHost(store, new Checker(http, timeZone.CurrentId), enforcer, timeZone, profiles, Console.WriteLine);
        var policy = new AdministratorPolicy(new UnixCommandRunner());
        await using var server = new DaemonServer(host, socketPath, policy.CanModifyAsync);

        var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => { context.Cancel = true; stop.TrySetResult(); });
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, context => { context.Cancel = true; stop.TrySetResult(); });

        server.Start();
        await host.StartAsync();
        await stop.Task;

        Console.WriteLine("Stopping: lifting protection.");
        var lifted = await host.StopAsync();
        return lifted ? 0 : 1;
    }

    /// <summary>Copies what a dry run reads from the real system: the hosts file and the time zone link.</summary>
    internal static void PrepareDryRunRoot(UnixRoot root)
    {
        Directory.CreateDirectory(root.Map("/etc"));
        var hosts = root.Map("/etc/hosts");
        if (!File.Exists(hosts))
            File.Copy("/etc/hosts", hosts);

        var localtime = root.Map("/etc/localtime");
        if (!File.Exists(localtime) && new FileInfo("/etc/localtime").LinkTarget is { } zone)
            File.CreateSymbolicLink(localtime, zone);
    }

    private static async Task<bool> IsServiceRunningAsync(string socketPath)
    {
        if (!File.Exists(socketPath))
            return false;
        try
        {
            await using var client = await DaemonClient.ConnectAsync(socketPath);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
