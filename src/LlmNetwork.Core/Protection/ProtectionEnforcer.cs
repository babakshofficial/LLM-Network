using System.Net;
using System.Net.Sockets;

namespace LlmNetwork;

/// <summary>
/// Applies or lifts every enabled protection layer in a fixed order and remembers which layers are known
/// to be in place. A layer whose last update failed is retried on the next reconcile.
/// </summary>
internal sealed class ProtectionEnforcer
{
    private readonly ProtectionPlatform _platform;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;
    private readonly string[] _networkDomains;
    private readonly string[] _browserDomains;
    private readonly Func<string, string, bool>[] _processMatchers;

    private bool? _firewall;
    private bool? _hosts;
    private bool? _browser;
    private bool _hostsNeedFlush;

    public ProtectionEnforcer(IReadOnlyList<ServiceProfile> profiles, ProtectionPlatform platform,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
    {
        _platform = platform;
        _resolve = resolve ?? Dns.GetHostAddressesAsync;
        _networkDomains = profiles.SelectMany(profile => profile.NetworkDomains)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _browserDomains = profiles.SelectMany(profile => profile.BrowserDomains)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _processMatchers = profiles.Select(profile => profile.MatchesProcess).OfType<Func<string, string, bool>>().ToArray();
    }

    public async Task<bool> ReconcileAsync(AppConfig config, bool block, Action<string, object[]> log)
    {
        var firewall = block && config.BlockFirewall && _networkDomains.Length > 0;
        var hosts = block && config.BlockHosts && _networkDomains.Length > 0;
        var browser = block && config.BlockBrowserPolicy && _browserDomains.Length > 0 &&
            (_platform.BrowserLayerAllowed?.Invoke(config) ?? true);

        // Remove a disabled hosts layer before resolving addresses for the firewall.
        if (!hosts)
            await UpdateAsync("LayerHosts", false, _hosts, UpdateHostsAsync, value => _hosts = value, log);
        await UpdateAsync("LayerFirewall", firewall, _firewall, UpdateFirewallAsync, value => _firewall = value, log);
        if (hosts)
            await UpdateAsync("LayerHosts", true, _hosts, UpdateHostsAsync, value => _hosts = value, log);
        await UpdateAsync("LayerBrowser", browser, _browser,
            value => _platform.Browser.UpdateAsync(value, _browserDomains), value => _browser = value, log);

        var processesOk = true;
        if (block && config.KillProcesses && _processMatchers.Length > 0)
        {
            try
            {
                var killed = CloseTargetProcesses();
                if (killed > 0)
                    log("ProcessesClosed", [killed]);
            }
            catch (Exception ex)
            {
                log("LayerError", ["LayerProcesses", ex.Message]);
                processesOk = false;
            }
        }

        return _firewall == firewall && _hosts == hosts && _browser == browser && processesOk;
    }

    internal bool IsTargetProcess(string name, string commandLine) =>
        _processMatchers.Any(matches => matches(name, commandLine));

    private static async Task UpdateAsync(string layer, bool desired, bool? current,
        Func<bool, Task> update, Action<bool?> setState, Action<string, object[]> log)
    {
        if (current == desired)
            return;

        try
        {
            await update(desired);
            setState(desired);
            if (desired || current == true)
                log(desired ? "LayerEnabled" : "LayerDisabled", [layer]);
        }
        catch (Exception ex)
        {
            // An operation may have changed part of the layer before failing.
            setState(null);
            log("LayerError", [layer, ex.Message]);
        }
    }

    private int CloseTargetProcesses()
    {
        int killed = 0;
        foreach (var process in _platform.Processes.Enumerate())
        {
            if (process.Pid == Environment.ProcessId || !IsTargetProcess(process.Name, process.CommandLine))
                continue;
            if (_platform.Terminator.TryTerminate(process.Pid))
                killed++;
        }
        return killed;
    }

    private async Task UpdateFirewallAsync(bool enabled)
    {
        var existing = await _platform.Firewall.QueryAsync();
        if (!enabled)
        {
            if (existing.Present)
                await _platform.Firewall.RemoveAsync();
            else if (existing.Failure is { } failure)
                throw failure;
            return;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var addresses = (await Task.WhenAll(_networkDomains.Select(domain => ResolveAsync(domain, timeout.Token))))
            .SelectMany(ip => ip)
            .Where(ip => !IPAddress.IsLoopback(ip) && !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any))
            .Distinct().ToArray();
        if (addresses.Length == 0)
        {
            if (existing.Present)
                return; // A previous hosts block can hide DNS records after restart.
            throw new InvalidOperationException("DNS");
        }

        await _platform.Firewall.ApplyAsync(addresses, replaceExisting: existing.Present);
    }

    private async Task<IPAddress[]> ResolveAsync(string domain, CancellationToken token)
    {
        try { return await _resolve(domain, token); }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException) { return []; }
    }

    private async Task UpdateHostsAsync(bool enabled)
    {
        var original = _platform.Hosts.ReadLines();
        var lines = HostsDocument.Render(original, enabled, _networkDomains, _platform.Hosts.Markers);
        if (!original.SequenceEqual(lines))
        {
            _platform.Hosts.ReplaceLines(lines);
            _hostsNeedFlush = true;
        }

        if (_hostsNeedFlush)
        {
            await _platform.Hosts.FlushDnsAsync();
            _hostsNeedFlush = false;
        }
    }
}
