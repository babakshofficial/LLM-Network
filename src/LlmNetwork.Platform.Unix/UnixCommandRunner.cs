using System.Diagnostics;

namespace LlmNetwork;

/// <summary>Runs system tools with a time limit, in the C locale so their messages can be recognized.</summary>
internal sealed class UnixCommandRunner : ICommandRunner
{
    public async Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, string? input = null)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardInput = input is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment["LC_ALL"] = "C";

        using var process = Process.Start(start) ?? throw new InvalidOperationException(executable);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            if (input is not null)
            {
                await process.StandardInput.WriteAsync(input.AsMemory(), timeout.Token).ConfigureAwait(false);
                process.StandardInput.Close();
            }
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
        return new CommandResult(process.ExitCode, message.Length != 0 ? message : $"{executable} ({process.ExitCode})",
            output.Result);
    }
}

/// <summary>
/// Records commands instead of running them, for dry runs and tests. Every command succeeds unless
/// <paramref name="reply"/> says otherwise.
/// </summary>
internal sealed class DryRunCommandRunner(Func<string, string?, CommandResult?>? reply = null) : ICommandRunner
{
    private readonly List<string> _commands = [];

    /// <summary>Each command as "tool arg1 arg2", in order.</summary>
    public IReadOnlyList<string> Commands
    {
        get { lock (_commands) return [.. _commands]; }
    }

    /// <summary>Standard input passed to each command, keyed by its position in <see cref="Commands"/>.</summary>
    public Dictionary<int, string> Inputs { get; } = [];

    public event Action<string>? CommandRecorded;

    public Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, string? input = null)
    {
        var line = string.Join(" ", [executable, .. arguments]);
        lock (_commands)
        {
            if (input is not null)
                Inputs[_commands.Count] = input;
            _commands.Add(line);
        }
        CommandRecorded?.Invoke(line);
        return Task.FromResult(reply?.Invoke(line, input) ?? new CommandResult(0, "", ""));
    }
}
