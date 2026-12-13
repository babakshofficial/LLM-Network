using System.Diagnostics;
using System.Management;

namespace LlmNetwork;

/// <summary>Lists processes with their command lines through WMI.</summary>
internal sealed class WmiProcessSource : IProcessSource
{
    public IEnumerable<ProcessInfo> Enumerate()
    {
        using var searcher = new ManagementObjectSearcher(
            new ManagementScope(@"root\cimv2"),
            new ObjectQuery("SELECT ProcessId, Name, CommandLine FROM Win32_Process"),
            new System.Management.EnumerationOptions { ReturnImmediately = true, Timeout = TimeSpan.FromSeconds(5) });
        using var results = searcher.Get();
        foreach (ManagementObject entry in results)
        {
            using (entry)
            {
                yield return new ProcessInfo(Convert.ToInt32(entry["ProcessId"]),
                    entry["Name"] as string ?? "", entry["CommandLine"] as string ?? "");
            }
        }
    }
}

internal sealed class WindowsProcessTerminator : IProcessTerminator
{
    public bool TryTerminate(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            process.Kill();
            return true;
        }
        catch (ArgumentException) { return false; } // The process exited before it could be opened.
        catch (InvalidOperationException) { return false; }
    }
}
