using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Aris.Compiler.Cli;

internal sealed record Configuration(string? DataRoot, string? AssetIndexDir, string TransitionTablePath, string BgmTablePath)
{
    internal static Configuration Default => new(null, null,
        Path.Combine(AppContext.BaseDirectory, "scenario_transition_table.json"),
        Path.Combine(AppContext.BaseDirectory, "bgm_official_table.json"));
}

// Record raw fingerprints as each input is consumed. Recheck them after the directory scan,
// including metadata ignored by the semantic IDs, to detect deployment during a reload.
internal sealed class ConfigurationReader
{
    private readonly Dictionary<string, byte[]> hashes = new();
    public T Read<T>(string path, JsonTypeInfo<T> type) where T : class
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            hashes[path] = SHA256.HashData(bytes);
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

internal sealed class Generation(Configuration configuration, CliEngineCapabilities capabilities, CliAssetCatalog catalog, string[] warnings)
{
    public string[] Warnings { get; } = warnings;
    public Configuration Configuration { get; } = configuration;
    public CliEngineCapabilities Capabilities { get; } = capabilities;
    public CliAssetCatalog Catalog { get; } = catalog;
    public AssetResolver Resolver { get; } = new(catalog);
    public GenerationIds Ids => new(Capabilities.ProfileId, Catalog.SnapshotId);

    public static Generation Load(Configuration configuration)
    {
        var reader = new ConfigurationReader();
        var caps = new CliEngineCapabilities(reader.Read(configuration.TransitionTablePath, HostJson.Default.TransitionTable));
        var music = reader.Read(configuration.BgmTablePath, HostJson.Default.BgmTable);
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
        reader.Verify();
        return new(configuration, caps, catalog, warnings);
    }
}
