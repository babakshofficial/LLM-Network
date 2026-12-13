namespace AiFortress.Platform.Windows.Tests;

public sealed class BrowserPolicyTests
{
    private const string Chrome = @"SOFTWARE\Policies\Google\Chrome\URLBlocklist";
    private const string Edge = @"SOFTWARE\Policies\Microsoft\Edge\URLBlocklist";
    private const string ChromeOwned = @"SOFTWARE\ClaudeGuard\BrowserPolicy\Chrome";
    private const string EdgeOwned = @"SOFTWARE\ClaudeGuard\BrowserPolicy\Edge";

    private readonly FakeHive _registry = new();
    private BrowserPolicy Policy => new(() => _registry);

    [Fact]
    public void EnablingFillsFreeSlotsInBothBrowsersAndRecordsOwnership()
    {
        _registry.Set(Chrome, "1", "example.com");
        Policy.Update(true, ["a.invalid", "b.invalid"]);

        Assert.Equal(new Dictionary<string, object> { ["1"] = "example.com", ["2"] = "a.invalid", ["3"] = "b.invalid" }, _registry.Values(Chrome));
        Assert.Equal(new Dictionary<string, object> { ["2"] = "a.invalid", ["3"] = "b.invalid" }, _registry.Values(ChromeOwned));
        Assert.Equal(new Dictionary<string, object> { ["1"] = "a.invalid", ["2"] = "b.invalid" }, _registry.Values(Edge));
        Assert.Equal(_registry.Values(Edge), _registry.Values(EdgeOwned));
    }

    [Fact]
    public void EnablingTwiceChangesNothing()
    {
        Policy.Update(true, ["a.invalid"]);
        var before = _registry.Snapshot();
        Policy.Update(true, ["a.invalid"]);
        Assert.Equal(before, _registry.Snapshot());
    }

    [Fact]
    public void EntriesAlreadyBlockedByAnAdministratorAreNotDuplicatedOrOwned()
    {
        _registry.Set(Edge, "7", "A.INVALID");
        Policy.Update(true, ["a.invalid"]);
        Assert.Equal(new Dictionary<string, object> { ["7"] = "A.INVALID" }, _registry.Values(Edge));
        Assert.Empty(_registry.Values(EdgeOwned));
    }

    [Fact]
    public void DisablingRemovesOnlyOwnedEntries()
    {
        _registry.Set(Chrome, "1", "example.com");
        Policy.Update(true, ["a.invalid"]);
        Policy.Update(false, ["a.invalid"]);

        Assert.Equal(new Dictionary<string, object> { ["1"] = "example.com" }, _registry.Values(Chrome));
        Assert.Empty(_registry.Values(ChromeOwned));
        Assert.Empty(_registry.Values(Edge));
    }

    [Fact]
    public void AnOwnedSlotChangedBySomeoneElseIsLeftAlone()
    {
        Policy.Update(true, ["a.invalid"]);
        _registry.Set(Chrome, "1", "replaced.example");
        Policy.Update(false, ["a.invalid"]);

        Assert.Equal(new Dictionary<string, object> { ["1"] = "replaced.example" }, _registry.Values(Chrome));
        Assert.Empty(_registry.Values(ChromeOwned));
    }

    [Fact]
    public void EntriesNoLongerRequestedAreRemovedWhileEnabled()
    {
        Policy.Update(true, ["a.invalid", "b.invalid"]);
        Policy.Update(true, ["b.invalid"]);
        Assert.Equal(new Dictionary<string, object> { ["2"] = "b.invalid" }, _registry.Values(Chrome));
    }

    [Fact]
    public void DisablingWithoutOwnershipCreatesNothing()
    {
        Policy.Update(false, ["a.invalid"]);
        Assert.Empty(_registry.Snapshot());
    }

    private sealed class FakeHive : IPolicyHive
    {
        private readonly Dictionary<string, Dictionary<string, object>> _keys = new(StringComparer.OrdinalIgnoreCase);

        public void Set(string path, string name, object value) => Key(path)[name] = value;

        public Dictionary<string, object> Values(string path) => _keys.TryGetValue(path, out var key) ? key : [];

        public Dictionary<string, Dictionary<string, object>> Snapshot() =>
            _keys.ToDictionary(pair => pair.Key, pair => new Dictionary<string, object>(pair.Value));

        public IPolicyKey? OpenKey(string path, bool create) =>
            create || _keys.ContainsKey(path) ? new FakeKey(Key(path)) : null;

        private Dictionary<string, object> Key(string path)
        {
            if (!_keys.TryGetValue(path, out var key))
                _keys[path] = key = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            return key;
        }

        public void Dispose() { }

        private sealed class FakeKey(Dictionary<string, object> values) : IPolicyKey
        {
            public string[] GetValueNames() => [.. values.Keys];
            public object? GetValue(string name) => values.GetValueOrDefault(name);
            public void SetString(string name, string value) => values[name] = value;
            public void DeleteValue(string name) => values.Remove(name);
            public void Dispose() { }
        }
    }
}
