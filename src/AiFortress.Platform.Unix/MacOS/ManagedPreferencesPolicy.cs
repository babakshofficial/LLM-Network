using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace AiFortress;

/// <summary>
/// Chrome and Edge on macOS read mandatory policies from /Library/Managed Preferences/&lt;bundle id&gt;.plist.
/// Entries are merged into the URLBlocklist array there, leaving every other key and entry alone, and the entries
/// this app added are recorded first (as the Windows registry layer does) so cleanup removes only those. A plist this
/// app created is deleted again once nothing else is in it.
/// Unverified: whether browsers pick up a file written this way on every supported macOS version, and whether MDM
/// overwrites it; the layer is therefore off unless <see cref="AppConfig.MacBrowserPolicy"/> is set.
/// </summary>
internal sealed class ManagedPreferencesPolicy(ICommandRunner commands, UnixRoot root, string stateDirectory) : IBrowserPolicyController
{
    internal const string Directory = "/Library/Managed Preferences";
    internal const string OwnershipFileName = "browser-ownership.json";
    internal static readonly string[] Domains = ["com.google.Chrome", "com.microsoft.Edge"];

    private const UnixFileMode DirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
        UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
    private const UnixFileMode FileMode644 = UnixFileMode.UserRead | UnixFileMode.UserWrite |
        UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    private string OwnershipPath => root.Map(Path.Combine(stateDirectory, OwnershipFileName));

    public async Task UpdateAsync(bool enabled, IReadOnlyList<string> entries)
    {
        var ownership = LoadOwnership();
        foreach (var domain in Domains)
        {
            var path = root.Map($"{Directory}/{domain}.plist");
            var exists = File.Exists(path);
            var owned = ownership.GetValueOrDefault(domain) ?? new OwnedEntries(false, []);
            if (!exists && owned.Entries.Count == 0 && !enabled)
                continue;

            var document = exists ? await LoadAsync(path) : NewPlist();
            var list = BlocklistOf(document, create: enabled);
            var original = list?.Elements("string").Select(element => element.Value).ToList() ?? [];
            var current = new List<string>(original);

            var stillOwned = new List<string>();
            foreach (var entry in owned.Entries)
            {
                var present = current.FindIndex(value => value.Equals(entry, StringComparison.OrdinalIgnoreCase));
                if (present < 0)
                    continue; // Someone else removed it.
                if (enabled && entries.Contains(entry, StringComparer.OrdinalIgnoreCase))
                {
                    stillOwned.Add(entry);
                    continue;
                }
                current.RemoveAt(present);
            }

            var added = enabled
                ? entries.Where(entry => !current.Contains(entry, StringComparer.OrdinalIgnoreCase)).ToList()
                : [];
            current.AddRange(added);
            var created = owned.Created || (!exists && enabled);

            // Record ownership before writing, so an interrupted update can still be cleaned up.
            ownership[domain] = new OwnedEntries(created, [.. stillOwned, .. added]);
            SaveOwnership(ownership);

            var onlyBlocklist = document.Root!.Element("dict")!.Elements("key").All(key => key.Value == "URLBlocklist");
            if (!enabled && created && current.Count == 0 && onlyBlocklist)
            {
                if (exists)
                    File.Delete(path);
                ownership.Remove(domain);
            }
            else
            {
                if (list is not null && (!exists || !current.SequenceEqual(original)))
                {
                    list.ReplaceNodes(current.Select(entry => new XElement("string", entry)));
                    Write(path, document);
                }
                if (!created && ownership[domain].Entries.Count == 0)
                    ownership.Remove(domain);
            }
            SaveOwnership(ownership);
        }
    }

    private async Task<XDocument> LoadAsync(string path)
    {
        var bytes = await File.ReadAllBytesAsync(path);
        string xml;
        if (bytes.AsSpan().StartsWith("bplist"u8))
        {
            // Binary plists come from tools such as defaults; plutil turns them into XML on stdout.
            var converted = await commands.RunAsync("plutil", ["-convert", "xml1", "-o", "-", path]);
            UnixCommands.EnsureSuccess(converted);
            xml = converted.Output;
        }
        else
        {
            xml = System.Text.Encoding.UTF8.GetString(bytes);
        }
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore, XmlResolver = null
        });
        var document = XDocument.Load(reader);
        if (document.Root?.Name != "plist" || document.Root.Element("dict") is null)
            throw new InvalidDataException($"{path} is not a property list dictionary.");
        return document;
    }

    /// <summary>The &lt;array&gt; that follows &lt;key&gt;URLBlocklist&lt;/key&gt;, added when asked to.</summary>
    private static XElement? BlocklistOf(XDocument document, bool create)
    {
        var dict = document.Root!.Element("dict")!;
        var key = dict.Elements("key").FirstOrDefault(element => element.Value == "URLBlocklist");
        if (key?.ElementsAfterSelf().FirstOrDefault() is { Name.LocalName: "array" } array)
            return array;
        if (key is not null)
            throw new InvalidDataException("URLBlocklist is not an array.");
        if (!create)
            return null;
        array = new XElement("array");
        dict.Add(new XElement("key", "URLBlocklist"), array);
        return array;
    }

    private static XDocument NewPlist() => new(
        new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
        new XElement("plist", new XAttribute("version", "1.0"), new XElement("dict")));

    private static void Write(string path, XDocument document)
    {
        var directory = Path.GetDirectoryName(path)!;
        if (!System.IO.Directory.Exists(directory))
            System.IO.Directory.CreateDirectory(directory, DirectoryMode);
        if (document.DocumentType is null)
            document.AddFirst(new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN",
                "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null));
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var writer = XmlWriter.Create(temporary, new XmlWriterSettings
                   {
                       Indent = true, IndentChars = "\t", Encoding = new System.Text.UTF8Encoding(false), NewLineChars = "\n"
                   }))
                document.Save(writer);
            File.SetUnixFileMode(temporary, FileMode644);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private Dictionary<string, OwnedEntries> LoadOwnership()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, OwnedEntries>>(File.ReadAllText(OwnershipPath)) ?? []; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException) { return []; }
    }

    private void SaveOwnership(Dictionary<string, OwnedEntries> ownership)
    {
        if (ownership.Count == 0)
        {
            if (File.Exists(OwnershipPath))
                File.Delete(OwnershipPath);
            return;
        }
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(OwnershipPath)!);
        File.WriteAllText(OwnershipPath, JsonSerializer.Serialize(ownership));
    }

    private sealed record OwnedEntries(bool Created, List<string> Entries);
}
