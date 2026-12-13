using System.ComponentModel;
using System.Diagnostics;

namespace LlmNetwork;

internal static class WindowsCommand
{
    internal sealed record Result(int ExitCode, string Message);

    public static async Task<Result> RunAsync(string executable, string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, executable))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException(executable);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await Task.WhenAll(output, error, process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(); }
            catch (InvalidOperationException) { }
            throw new TimeoutException(executable);
        }

        var message = error.Result.Trim();
        if (message.Length == 0)
            message = output.Result.Trim();
        return new Result(process.ExitCode, message.Length != 0 ? message : $"{executable} ({process.ExitCode})");
    }

    public static void EnsureSuccess(CommandResult result)
    {
        if (result.ExitCode != 0)
            throw Failure(result);
    }

    public static Win32Exception Failure(CommandResult result) => new(result.ExitCode, result.Message);
}

/// <summary>Runs System32 tools for the protection layers.</summary>
internal sealed class WindowsCommandRunner : ICommandRunner
{
    public async Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, string? input = null)
    {
        if (input is not null)
            throw new NotSupportedException("Windows protection commands take no input.");
        var result = await WindowsCommand.RunAsync(executable, [.. arguments]);
        return new CommandResult(result.ExitCode, result.Message);
    }
}
