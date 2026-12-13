using System.Globalization;
using Microsoft.Win32;

namespace LlmNetwork;

/// <summary>
/// Chrome and Edge URLBlocklist machine policies. Entries this app adds are recorded under its own key first,
/// so cleanup removes only those entries and an interrupted update is safe to retry.
/// </summary>
internal sealed class BrowserPolicy(Func<IPolicyHive> openMachine) : IBrowserPolicyController
{
    private const string OwnershipRoot = @"SOFTWARE\ClaudeGuard\BrowserPolicy";
    private static readonly (string Name, string Path)[] Browsers =
    [
        ("Chrome", @"SOFTWARE\Policies\Google\Chrome\URLBlocklist"),
        ("Edge", @"SOFTWARE\Policies\Microsoft\Edge\URLBlocklist")
    ];

    public BrowserPolicy() : this(() => new RegistryPolicyHive()) { }

    public Task UpdateAsync(bool enabled, IReadOnlyList<string> entries)
    {
        Update(enabled, entries);
        return Task.CompletedTask;
    }

    public void Update(bool enabled, IReadOnlyList<string> entries)
    {
        using var machine = openMachine();
        foreach (var (name, path) in Browsers)
        {
            var ownedPath = $@"{OwnershipRoot}\{name}";
            using var owned = machine.OpenKey(ownedPath, create: enabled);
            if (owned == null)
                continue;

            using var policy = machine.OpenKey(path, create: enabled);
            foreach (var slot in owned.GetValueNames())
            {
                var entry = owned.GetValue(slot) as string;
                var stillOwned = entry != null && Equals(policy?.GetValue(slot), entry);
                if (enabled && stillOwned && entries.Contains(entry!, StringComparer.OrdinalIgnoreCase))
                    continue;
                if (stillOwned)
                    policy!.DeleteValue(slot);
                owned.DeleteValue(slot);
            }

            if (!enabled)
                continue;

            var occupied = policy!.GetValueNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var existing = occupied.Select(slot => policy.GetValue(slot)).OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var next = 1;
            foreach (var entry in entries.Where(entry => !existing.Contains(entry)))
            {
                string slot;
                do { slot = (next++).ToString(CultureInfo.InvariantCulture); } while (!occupied.Add(slot));
                // Record ownership first so an interrupted update is safe to retry.
                owned.SetString(slot, entry);
                policy.SetString(slot, entry);
            }
        }
    }
}

/// <summary>The registry operations the browser policy layer needs, so the algorithm can be tested without HKLM.</summary>
internal interface IPolicyHive : IDisposable
{
    /// <summary>Creates the key when <paramref name="create"/> is set; otherwise opens it writable or returns null.</summary>
    IPolicyKey? OpenKey(string path, bool create);
}

internal interface IPolicyKey : IDisposable
{
    string[] GetValueNames();
    object? GetValue(string name);
    void SetString(string name, string value);

    /// <summary>Deletes the value if it exists.</summary>
    void DeleteValue(string name);
}

/// <summary>HKEY_LOCAL_MACHINE in its 64-bit view.</summary>
internal sealed class RegistryPolicyHive : IPolicyHive
{
    private readonly RegistryKey _machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

    public IPolicyKey? OpenKey(string path, bool create)
    {
        var key = create ? _machine.CreateSubKey(path) : _machine.OpenSubKey(path, writable: true);
        return key == null ? null : new RegistryPolicyKey(key);
    }

    public void Dispose() => _machine.Dispose();

    private sealed class RegistryPolicyKey(RegistryKey key) : IPolicyKey
    {
        public string[] GetValueNames() => key.GetValueNames();
        public object? GetValue(string name) => key.GetValue(name);
        public void SetString(string name, string value) => key.SetValue(name, value, RegistryValueKind.String);
        public void DeleteValue(string name) => key.DeleteValue(name, throwOnMissingValue: false);
        public void Dispose() => key.Dispose();
    }
}
