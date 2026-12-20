using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Aris.Compiler.Cli;

internal sealed record Configuration(string? DataRoot, string? AssetIndexDir, string? TransitionTablePath, string? BgmTablePath)
{
    internal static Configuration Default => new(null, null, null, null);
    internal string ExecutableDirectory { get; init; } = AppContext.BaseDirectory;

    private IEnumerable<(string Extra, string Data)> TableRoots(string? scriptPath)
    {
        if (DataRoot is { } data && (!Uri.TryCreate(data, UriKind.Absolute, out var uri) || uri.IsFile))
        {
            data = uri?.LocalPath ?? data;
            if (AssetPaths.ExtraRoot(data) is { } sibling)
                yield return (sibling, data);
            else
                yield return (Path.Combine(data, "Extra"), Directory.Exists(Path.Combine(data, "Data")) ? Path.Combine(data, "Data") : data);
        }
        else if (AssetIndexDir != null && MediaDirectory.IndexExtraRoot(AssetIndexDir) is { } extra)
            yield return (extra, Path.Combine(Path.GetDirectoryName(extra)!, "Data"));

        if (scriptPath != null)
        {
            var script = new FileInfo(scriptPath).Directory!;
            for (var dir = script; dir != null; dir = dir.Parent)
                if (dir.Name.Equals("0Txt", StringComparison.OrdinalIgnoreCase) && dir.Parent != null)
                {
                    script = dir.Parent;
                    break;
                }
            yield return (Path.Combine(script.FullName, "Extra"), Path.Combine(script.FullName, "Data"));
        }
        if (DataRoot == null && AssetIndexDir == null && scriptPath == null)
            yield return (Path.Combine(ExecutableDirectory, "Extra"), Path.Combine(ExecutableDirectory, "Data"));
    }

    internal ((string? Path, string? LogicalRoot) Transition, (string? Path, string? LogicalRoot) Bgm) ResolveTablesWithRoots(string? scriptPath)
    {
        var roots = TableRoots(scriptPath).ToArray();
        var directories = roots
            .Select(r => (Dir: Path.Combine(r.Extra, "Tables"), Root: r.Extra))
            .Concat(roots.Select(r => (Dir: Path.Combine(r.Data, "Tables"), Root: r.Data)))
            .Append((Dir: ExecutableDirectory, Root: ExecutableDirectory))
            .ToArray();
        (string? Path, string? LogicalRoot) Find(string? path, string name)
        {
            if (!string.IsNullOrWhiteSpace(path))
                return File.Exists(path) ? (path, null) : throw new FileNotFoundException($"Table file not found: '{path}'.", path);
            foreach (var entry in directories)
            {
                var candidate = Path.Combine(entry.Dir, name);
                if (File.Exists(candidate)) return (candidate, entry.Root);
            }
            return (null, null);
        }
        return (Find(TransitionTablePath, "scenario_transition_table.json"), Find(BgmTablePath, "bgm_official_table.json"));
    }

    internal (string? Transition, string? Bgm) ResolveTables(string? scriptPath)
    {
        var resolved = ResolveTablesWithRoots(scriptPath);
        return (resolved.Transition.Path, resolved.Bgm.Path);
    }
}

// Record raw fingerprints as each input is consumed. Recheck them after the directory scan,
// including metadata ignored by the semantic IDs, to detect deployment during a reload.
internal sealed class ConfigurationReader
{
    private const long MaxConfigBytes = 64L * 1024 * 1024;
    private readonly Dictionary<string, byte[]> hashes = new();
    public T Read<T>(string path, JsonTypeInfo<T> type, string? logicalRoot = null) where T : class
    {
        try
        {
            var full = Path.GetFullPath(path);
            var info = new FileInfo(full);
            if (!info.Exists)
                throw new FileNotFoundException($"File not found: '{full}'.", full);
            Artifacts.EnsureNoReparsePointInPath(full, requireExistingLeaf: true, logicalRoot: logicalRoot);
            if (info.Length > MaxConfigBytes)
                throw new InvalidDataException($"Configuration file exceeds maximum size ({MaxConfigBytes} bytes): '{full}'.");
            var bytes = File.ReadAllBytes(full);
            hashes[full] = SHA256.HashData(bytes);
            ReadOnlySpan<byte> json = bytes;
            if (json.StartsWith(System.Text.Encoding.UTF8.Preamble)) json = json[3..];
            return JsonSerializer.Deserialize(json, type) ?? throw new JsonException("Unexpected null.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{path}: {ex.Message}", ex);
        }
    }

    public void Verify()
    {
        foreach (var (path, hash) in hashes)
        {
            using var stream = File.OpenRead(path);
            if (!hash.AsSpan().SequenceEqual(SHA256.HashData(stream)))
                throw new InvalidDataException($"Configuration changed while loading {path}.");
        }
    }
}

internal sealed class Generation(Configuration configuration, CliEngineCapabilities capabilities, CliAssetCatalog catalog, Diagnostic[] warnings)
{
    public Diagnostic[] IndexDiagnostics { get; } = warnings;
    public string[] Warnings { get; } = warnings.Select(w => w.Message).ToArray();
    public Configuration Configuration { get; } = configuration;
    public CliEngineCapabilities Capabilities { get; } = capabilities;
    public CliAssetCatalog Catalog { get; } = catalog;
    public AssetResolver Resolver { get; } = new(catalog);
    public GenerationIds Ids => new(Capabilities.ProfileId, Catalog.SnapshotId);

    public static Generation Load(Configuration configuration, string? scriptPath = null)
    {
        var reader = new ConfigurationReader();
        var paths = configuration.ResolveTablesWithRoots(scriptPath);
        var caps = new CliEngineCapabilities(paths.Transition.Path == null ? null : reader.Read(paths.Transition.Path, HostJson.Default.TransitionTable, paths.Transition.LogicalRoot));
        var music = paths.Bgm.Path == null ? null : reader.Read(paths.Bgm.Path, HostJson.Default.BgmTable, paths.Bgm.LogicalRoot);
        var files = new MediaDirectory();
        var disk = MediaDirectory.Scan(configuration.DataRoot, configuration.AssetIndexDir);
        foreach (var (folder, names) in disk)
            foreach (var name in names) files.Add(folder, name);
        bool local = configuration.DataRoot is { } root &&
            (!Uri.TryCreate(root, UriKind.Absolute, out var uri) || uri.IsFile);
        var warnings = files.MergeIndex(configuration.AssetIndexDir, reader, local);
        var catalog = new CliAssetCatalog(music, files.Freeze());
        var verify = MediaDirectory.Scan(configuration.DataRoot, configuration.AssetIndexDir);
        if (disk.Any(entry => !entry.Value.SequenceEqual(verify[entry.Key], StringComparer.Ordinal)))
            throw new InvalidDataException("Media directory changed during load.");
        if (paths != configuration.ResolveTablesWithRoots(scriptPath))
            throw new InvalidDataException("Official table paths changed during load.");
        reader.Verify();
        return new(configuration, caps, catalog, warnings);
    }
}
