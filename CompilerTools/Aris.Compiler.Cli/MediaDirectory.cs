using System.Text.Json.Serialization;

namespace Aris.Compiler.Cli;

internal sealed class AssetIndex
{
    public Dictionary<string, IndexEntry>? items { get; init; }
    public Dictionary<string, IndexEntry>? voices { get; init; }
}

internal sealed class IndexEntry
{
    public string? folder { get; init; }
    public string? rel_path { get; init; }
    public string? skel_path { get; init; }
    public string? atlas_path { get; init; }
}

[JsonSourceGenerationOptions(RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
    AllowDuplicateProperties = false)]
[JsonSerializable(typeof(AssetIndex))]
[JsonSerializable(typeof(BgmTable))]
[JsonSerializable(typeof(TransitionTable))]
internal partial class HostJson : JsonSerializerContext;

internal sealed class MediaDirectory
{
    private readonly Dictionary<AssetFolder, Dictionary<string, string>> names =
        Enum.GetValues<AssetFolder>().ToDictionary(f => f, _ => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

    internal static bool IsRelativeKey(string? path) =>
        !string.IsNullOrWhiteSpace(path) && path.IndexOfAny([':', '\0', '\\']) < 0 &&
        path.Split('/').All(segment => segment is not ("" or "." or ".."));

    internal void Add(AssetFolder folder, string key)
    {
        if (!IsRelativeKey(key)) throw new InvalidDataException($"Invalid relative {folder} path '{key}'.");
        if (names[folder].TryGetValue(key, out var previous) && previous != key)
            throw new InvalidDataException($"Ambiguous {folder} paths '{previous}' and '{key}'.");
        names[folder][key] = key;
    }

    private void AddPrefixed(AssetFolder folder, string? path)
    {
        string prefix = AssetPaths.Folder(folder) + "/";
        if (path is null || !path.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException($"Expected {prefix} path, got '{path}'.");
        Add(folder, path[prefix.Length..]);
    }

    public IReadOnlyDictionary<AssetFolder, IReadOnlyList<string>> Freeze() =>
        names.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)Array.AsReadOnly(
            kv.Value.Keys.Order(StringComparer.Ordinal).ToArray()));

    // A configured AI directory overrides individual files, never the entire base catalog.
    private static string? BaseIndex(string root)
    {
        var dir = new DirectoryInfo(root);
        return dir.Name.Equals("AssetIndex", StringComparison.OrdinalIgnoreCase) &&
               dir.Parent?.Name.Equals("AI", StringComparison.OrdinalIgnoreCase) == true &&
               dir.Parent.Parent is { } home ? Path.Combine(home.FullName, "AssetIndex") : null;
    }

    internal static string? IndexExtraRoot(string indexDir) => AssetPaths.ExtraRoot(BaseIndex(indexDir) ?? indexDir, "AssetIndex");

    public Diagnostic[] MergeIndex(string? root, ConfigurationReader reader, bool local)
    {
        if (root == null) return local ? [new("warning", null, "No asset index configured. Using installed files.", "AssetIndexNotConfigured")] : [];
        var warnings = new List<Diagnostic>();
        string fallback = local ? "Using installed files." : "No local Data. Skipping category.";
        var secondary = BaseIndex(root);
        foreach (var name in new[] { "characters_and_spr", "bg_image", "bgm", "sfx", "voice", "l2d" })
        {
            string file = name + "_index.json";
            MediaDirectory? category = null;
            string problem = "missing";
            foreach (var dir in new[] { root, secondary })
            {
                if (dir == null) continue;
                string path = Path.Combine(dir, file);
                if (!File.Exists(path)) continue;
                try
                {
                    var candidate = new MediaDirectory();
                    candidate.ReadCategory(name, reader.Read(path, HostJson.Default.AssetIndex));
                    category = candidate;
                    if (dir != root) warnings.Add(new("warning", null, $"{file}: {problem} in AI/AssetIndex. Using AssetIndex.", "AssetIndexFallback", file));
                    break;
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    problem = "invalid or unreadable";
                }
            }
            if (category == null)
            {
                warnings.Add(new("warning", null, $"{file}: {problem}. {fallback}", "AssetIndexUnavailable", file));
                continue;
            }

            // Disk was scanned first, including custom files. Never install a name from metadata.
            int absent = 0;
            foreach (var (folder, entries) in category.names)
                foreach (var key in entries.Keys)
                    if (local && !names[folder].ContainsKey(key)) absent++;
                    else Add(folder, key); // Reject ambiguous case even on case-insensitive volumes.
            if (absent > 0) warnings.Add(new("warning", null, $"{file}: ignored {absent} uninstalled paths. Using installed files.", "AssetIndexUninstalledPaths", file));
        }
        return warnings.ToArray();
    }

    private void ReadCategory(string name, AssetIndex index)
    {
        var rows = name == "voice" ? index.voices : index.items;
        if (rows == null || rows.Count == 0) throw new InvalidDataException();
        foreach (var item in rows.Values)
        {
            if (item == null) throw new InvalidDataException();
            switch (name)
            {
                case "characters_and_spr":
                    if (item.skel_path == null && item.atlas_path == null) throw new InvalidDataException();
                    if (item.skel_path != null) AddPrefixed(AssetFolder.Spr, item.skel_path);
                    if (item.atlas_path != null) AddPrefixed(AssetFolder.Spr, item.atlas_path);
                    break;
                case "bg_image":
                    switch (item.folder)
                    {
                        case "Background": AddPrefixed(AssetFolder.Background, item.rel_path); break;
                        case "Cover": AddPrefixed(AssetFolder.Cover, item.rel_path); break;
                        case "Avatar" when IsRelativeKey(item.rel_path) &&
                            item.rel_path!.StartsWith("Image/Avatar/", StringComparison.Ordinal): break;
                        default: throw new InvalidDataException();
                    }
                    break;
                case "bgm": AddPrefixed(AssetFolder.Bgm, item.rel_path); break;
                case "sfx": AddPrefixed(AssetFolder.SoundEffect, item.rel_path); break;
                case "voice": AddPrefixed(AssetFolder.Voice, item.rel_path); break;
                case "l2d": AddPrefixed(AssetFolder.L2d, item.skel_path); break;
                default: throw new InvalidDataException();
            }
        }
    }

    public static IReadOnlyDictionary<AssetFolder, IReadOnlyList<string>> Scan(string? root, string? indexDir)
    {
        var result = new MediaDirectory();
        if (root is null)
        {
            if (indexDir != null) result.ScanFolder(IndexExtraRoot(indexDir), true);
            return result.Freeze();
        }
        if (Uri.TryCreate(root, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme is "http" or "https") return result.Freeze();
            if (!uri.IsFile) throw new InvalidDataException($"Unsupported data root scheme '{uri.Scheme}'.");
            root = uri.LocalPath;
        }
        if (!Directory.Exists(root))
        {
            // Allow an empty or custom-only workspace whose parent directory exists
            // even when Data/ has not been created yet.
            var extraRoot = AssetPaths.ExtraRoot(root);
            var workspaceParent = extraRoot != null ? new DirectoryInfo(root).Parent : null;
            if (workspaceParent != null && workspaceParent.Exists)
            {
                result.ScanFolder(extraRoot, true);
                return result.Freeze();
            }
            throw new DirectoryNotFoundException($"Missing data root '{root}'.");
        }
        result.ScanFolder(root, false);
        result.ScanFolder(AssetPaths.ExtraRoot(root), true);
        return result.Freeze();
    }

    private static bool HasReparsePointWithinRoot(DirectoryInfo subdir, string logicalRoot)
    {
        var normalizedRoot = Path.GetFullPath(logicalRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (var current = subdir; current != null; current = current.Parent)
        {
            if (current.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return true;
            var currentFull = current.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(currentFull, normalizedRoot, StringComparison.OrdinalIgnoreCase))
                break;
        }
        return false;
    }

    private void ScanFolder(string? root, bool extra)
    {
        if (root is null || !Directory.Exists(root)) return;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint
        };
        foreach (var folder in Enum.GetValues<AssetFolder>())
        {
            var subdir = new DirectoryInfo(Path.Combine(root, AssetPaths.Folder(folder)));
            if (!subdir.Exists) continue;
            if (HasReparsePointWithinRoot(subdir, root)) continue;
            foreach (var file in Directory.EnumerateFiles(subdir.FullName, "*", options))
                Add(folder, AssetPaths.CatalogKey(folder, Path.GetRelativePath(subdir.FullName, file).Replace('\\', '/'), extra));
        }
    }
}
