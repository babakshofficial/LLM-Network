namespace AiFortress.Platform.Windows.Tests;

internal sealed class RecordingRunner(Func<string, CommandResult>? reply = null) : ICommandRunner
{
    public List<string> Commands { get; } = [];

    public Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, string? input = null)
    {
        var line = string.Join(" ", [executable, .. arguments]);
        Commands.Add(line);
        return Task.FromResult(reply?.Invoke(line) ?? new CommandResult(0, "Ok."));
    }
}
