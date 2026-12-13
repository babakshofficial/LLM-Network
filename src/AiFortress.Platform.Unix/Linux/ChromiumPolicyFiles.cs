using System.Text.Json;
using System.Text.Json.Nodes;

namespace AiFortress;

/// <summary>
/// Chrome, Chromium, Edge and Brave read every *.json file in their managed policy directory. The block lives in a
/// file of its own, so other policies are never edited. Chrome's behavior is undefined when two files set the same
/// policy, so URLBlocklist entries from other files are copied in and the result is the same whichever file wins.
/// Directories are created even for browsers that are not installed yet, so a later install is covered; the ones this
/// app created are recorded and removed again with the block.
/// </summary>
internal sealed class ChromiumPolicyFiles(UnixRoot root, IReadOnlyList<string>? directories = null) : IBrowserPolicyController
{
    internal const string FileName = "llm-network.json";
    internal const string CreatedRecordPath = "/var/lib/llm-network/browser-policy-directories.json";

    internal static readonly string[] LinuxDirectories =
    [
        "/etc/opt/chrome/policies/managed",
        "/etc/chromium/policies/managed",
        "/etc/chromium-browser/policies/managed",
        "/etc/opt/edge/policies/managed",
        "/etc/brave/policies/managed"
    ];

    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true
    };

    private const UnixFileMode DirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
        UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
    private const UnixFileMode FileMode644 = UnixFileMode.UserRead | UnixFileMode.UserWrite |
        UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    private readonly IReadOnlyList<string> _directories = directories ?? LinuxDirectories;

    public Task UpdateAsync(bool enabled, IReadOnlyList<string> entries)
    {
        var created = LoadCreated();
        foreach (var directory in _directories)
        {
            var path = root.Map(directory);
            var file = Path.Combine(path, FileName);
            if (!enabled)
            {
                if (File.Exists(file))
                    File.Delete(file);
                continue;
            }

            CreateDirectory(path, created);
            SaveCreated(created); // Record before writing, so an interrupted update can still be cleaned up.
            var blocklist = entries.Union(OtherEntries(path), StringComparer.OrdinalIgnoreCase).ToArray();
            var policy = new JsonObject { ["URLBlocklist"] = new JsonArray([.. blocklist.Select(entry => JsonValue.Create(entry))]) };
            WriteAtomically(file, policy.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        }

        if (!enabled)
        {
            // Deepest first, and only directories that are empty again.
            foreach (var directory in created.OrderByDescending(path => path.Length).ToArray())
            {
                if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                    Directory.Delete(directory);
                created.Remove(directory);
            }
            SaveCreated(created);
        }
        return Task.CompletedTask;
    }

    private static IEnumerable<string> OtherEntries(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
        {
            if (Path.GetFileName(file) == FileName)
                continue;
            JsonDocument document;
            try { document = JsonDocument.Parse(File.ReadAllText(file), ReadOptions); }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { continue; }
            using (document)
            {
                if (document.RootElement.ValueKind == JsonValueKind.Object &&
                    document.RootElement.TryGetProperty("URLBlocklist", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in list.EnumerateArray())
                        if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { Length: > 0 } value)
                            yield return value;
                }
            }
        }
    }

    private static void CreateDirectory(string path, HashSet<string> created)
    {
        var missing = new Stack<string>();
        for (var current = path; !Directory.Exists(current); current = Path.GetDirectoryName(current)!)
            missing.Push(current);
        while (missing.TryPop(out var directory))
        {
            Directory.CreateDirectory(directory, DirectoryMode);
            created.Add(directory);
        }
    }

    private static void WriteAtomically(string path, string content)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, content);
            File.SetUnixFileMode(temporary, FileMode644);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private HashSet<string> LoadCreated()
    {
        var record = root.Map(CreatedRecordPath);
        try { return JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(record)) ?? []; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException) { return []; }
    }

    private void SaveCreated(HashSet<string> created)
    {
        var record = root.Map(CreatedRecordPath);
        if (created.Count == 0)
        {
            if (File.Exists(record))
                File.Delete(record);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        WriteAtomically(record, JsonSerializer.Serialize(created.Order(StringComparer.Ordinal)));
    }
}
