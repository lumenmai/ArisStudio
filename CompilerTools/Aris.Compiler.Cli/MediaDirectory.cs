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

    public void AddIndex(string root, ConfigurationReader reader)
    {
        IEnumerable<IndexEntry> Entries(string name)
        {
            var index = reader.Read(Path.Combine(root, name + "_index.json"), HostJson.Default.AssetIndex);
            var rows = name == "voice" ? index.voices : index.items;
            if (rows is null || rows.Values.Any(row => row is null))
                throw new InvalidDataException($"Missing entries in {name} index.");
            return rows.Values;
        }

        foreach (var item in Entries("characters_and_spr"))
        {
            if (item.skel_path is null && item.atlas_path is null)
                throw new InvalidDataException("Sprite has neither a skeleton nor an atlas.");
            if (item.skel_path != null) AddPrefixed(AssetFolder.Spr, item.skel_path);
            if (item.atlas_path != null) AddPrefixed(AssetFolder.Spr, item.atlas_path);
        }
        foreach (var item in Entries("bg_image"))
        {
            switch (item.folder)
            {
                case "Background": AddPrefixed(AssetFolder.Background, item.rel_path); break;
                case "Cover": AddPrefixed(AssetFolder.Cover, item.rel_path); break;
                case "Avatar" when IsRelativeKey(item.rel_path) && item.rel_path!.StartsWith("Image/Avatar/", StringComparison.Ordinal): break;
                default: throw new InvalidDataException($"Invalid image folder/path: {item.folder}/{item.rel_path}.");
            }
        }
        foreach (var item in Entries("bgm")) AddPrefixed(AssetFolder.Bgm, item.rel_path);
        foreach (var item in Entries("sfx")) AddPrefixed(AssetFolder.SoundEffect, item.rel_path);
        foreach (var item in Entries("voice")) AddPrefixed(AssetFolder.Voice, item.rel_path);
        foreach (var item in Entries("l2d")) AddPrefixed(AssetFolder.L2d, item.skel_path);
    }

    public static IReadOnlyDictionary<AssetFolder, IReadOnlyList<string>> Scan(string? root, string? indexDir)
    {
        var result = new MediaDirectory();
        if (root is null)
        {
            if (indexDir != null) result.ScanFolder(AssetPaths.ExtraRoot(indexDir, "AssetIndex"), true);
            return result.Freeze();
        }
        if (Uri.TryCreate(root, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme is "http" or "https") return result.Freeze();
            if (!uri.IsFile) throw new InvalidDataException($"Unsupported data root scheme '{uri.Scheme}'.");
            root = uri.LocalPath;
        }
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Missing data root '{root}'.");
        result.ScanFolder(root, false);
        result.ScanFolder(AssetPaths.ExtraRoot(root), true);
        return result.Freeze();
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
            var parent = subdir;
            while (parent != null && !parent.Attributes.HasFlag(FileAttributes.ReparsePoint)) parent = parent.Parent;
            if (parent != null) continue;
            foreach (var file in Directory.EnumerateFiles(subdir.FullName, "*", options))
                Add(folder, AssetPaths.CatalogKey(folder, Path.GetRelativePath(subdir.FullName, file).Replace('\\', '/'), extra));
        }
    }
}
