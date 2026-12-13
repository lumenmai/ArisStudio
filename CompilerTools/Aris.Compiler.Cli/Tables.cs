using System.Globalization;
using System.Text.Json.Serialization;
using ArisStudio;
using static ArisStudio.CompilerFingerprint;

namespace Aris.Compiler.Cli;

internal sealed record TransitionRow(ulong Name, string TransitionOut, string TransitionIn,
    int TransitionOutDuration, int TransitionInDuration, string TransitionOutResource, string TransitionInResource);

internal sealed record BgmRow(int Id, string Path, float Volume, float LoopStartTime, float LoopEndTime,
    float LoopTranstionTime, float LoopOffsetTime)
{
    public OfficialBgmRow ToOfficial() =>
        new(Id, Path, Volume, LoopStartTime, LoopEndTime, LoopTranstionTime, LoopOffsetTime);
}

internal sealed record TransitionTable(TransitionRow[] Entries);
internal sealed record BgmTable([property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("entries")] BgmRow[] Entries);

internal sealed class CliEngineCapabilities : IEngineCapabilities
{
    private readonly Dictionary<string, TransitionRow> byId;
    public IReadOnlyList<TransitionRow> Rows { get; }
    public string ProfileId { get; }
    public string TableDigest { get; }

    internal CliEngineCapabilities(TransitionTable? table)
    {
        if (table is { Entries.Length: 0 }) throw new InvalidDataException("Empty transition table.");
        byId = new(StringComparer.Ordinal);
        foreach (var row in table?.Entries ?? [])
        {
            if (row is null || row.Name == 0 || string.IsNullOrWhiteSpace(row.TransitionOut) ||
                string.IsNullOrWhiteSpace(row.TransitionIn) || row.TransitionOutDuration <= 0 ||
                row.TransitionInDuration <= 0 || !byId.TryAdd(row.Name.ToString(CultureInfo.InvariantCulture), row))
                throw new InvalidDataException($"Invalid or duplicate transition ID {row?.Name}.");
        }
        Rows = Array.AsReadOnly(byId.Values.OrderBy(row => row.Name).ToArray());
        var digest = Hash(writer =>
        {
            writer.Write(Rows.Count);
            foreach (var row in Rows)
            {
                writer.Write(row.Name);
                WriteString(writer, row.TransitionOut);
                WriteString(writer, row.TransitionIn);
                writer.Write(row.TransitionOutDuration);
                writer.Write(row.TransitionInDuration);
                WriteString(writer, row.TransitionOutResource);
                WriteString(writer, row.TransitionInResource);
            }
        });
        TableDigest = Hex(digest);
        ProfileId = Hex(Hash(writer =>
        {
            WriteString(writer, StagedTransitionVersion);
            writer.Write(digest.Length);
            writer.Write(digest);
        }));
    }

    public IOfficialTransitionResult LookupOfficialTransition(string idToken) =>
        byId.TryGetValue(idToken, out var row)
            ? OfficialTransitionResult.Resolve(this, row.TransitionOut, row.TransitionOutResource,
                row.TransitionOutDuration, row.TransitionIn, row.TransitionInResource, row.TransitionInDuration)
            : OfficialTransitionResult.Failure(byId.Count == 0 ? TransitionStatus.TableUnavailable : TransitionStatus.UnknownId);

    public bool SupportsStagedTransition(string type)
    {
        if (string.Equals(type, "bgoverlap", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(type, "fade", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(type, "fade_white", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.IsNullOrEmpty(type)) return false;
        var key = type.ToLowerInvariant();
        if (key.StartsWith("ui_fx_", StringComparison.Ordinal)) key = key[6..];
        if (key.EndsWith("_out", StringComparison.Ordinal)) key = key[..^4];
        else if (key.EndsWith("_in", StringComparison.Ordinal)) key = key[..^3];
        return key is "circletransition" or "horswipe_ltor" or "horswipe_rtol" or "horswipe_m" or
            "swipem" or "verswipe_btot" or "verswipe_ttob" or "noisetransition" or "timepass";
    }
}

internal sealed class CliAssetCatalog : IAssetCatalog
{
    private readonly Dictionary<int, BgmRow> byId = new();
    private readonly IReadOnlyDictionary<AssetFolder, IReadOnlyList<string>> folders;
    public IReadOnlyList<BgmRow> Rows { get; }
    public string SnapshotId { get; }
    public string TableDigest { get; }

    internal CliAssetCatalog(BgmTable? table, IReadOnlyDictionary<AssetFolder, IReadOnlyList<string>> folders)
    {
        if (table != null && (table.Version != 1 || table.Entries.Length == 0))
            throw new InvalidDataException("Expected a nonempty BGM table with version 1.");
        static bool ValidTime(float value) => float.IsFinite(value) && value >= 0;
        foreach (var row in table?.Entries ?? [])
        {
            if (row is null || row.Id <= 0 || !MediaDirectory.IsRelativeKey(row.Path) ||
                !float.IsFinite(row.Volume) || !ValidTime(row.LoopStartTime) ||
                !ValidTime(row.LoopEndTime) || !ValidTime(row.LoopTranstionTime) ||
                !ValidTime(row.LoopOffsetTime) || !byId.TryAdd(row.Id, row))
                throw new InvalidDataException($"Invalid or duplicate BGM ID {row?.Id}.");
        }
        this.folders = folders;
        Rows = Array.AsReadOnly(byId.Values.OrderBy(row => row.Id).ToArray());
        var digest = Hash(writer =>
        {
            writer.Write(Rows.Count);
            foreach (var row in Rows)
            {
                writer.Write(row.Id);
                WriteString(writer, row.Path);
                WriteFloat(writer, row.Volume);
                WriteFloat(writer, row.LoopStartTime);
                WriteFloat(writer, row.LoopEndTime);
                WriteFloat(writer, row.LoopTranstionTime);
                WriteFloat(writer, row.LoopOffsetTime);
            }
        });
        TableDigest = Hex(digest);
        SnapshotId = Hex(Hash(writer =>
        {
            WriteString(writer, "aris.asset-catalog/windows-v1");
            foreach (var folder in Enum.GetValues<AssetFolder>())
            {
                if (!AssetPaths.IncludeInSnapshot(folder, folders[folder].Count)) continue;
                WriteString(writer, folder.ToString());
                writer.Write(folders[folder].Count);
                foreach (var name in folders[folder]) WriteString(writer, name);
            }
            writer.Write(digest.Length);
            writer.Write(digest);
        }));
    }

    public IReadOnlyList<string> GetRelativeFiles(AssetFolder folder) => folders[folder];
    public BgmRow? Find(int id) => byId.GetValueOrDefault(id);

    public bool TryGetOfficialBgm(int id, out OfficialBgmRow row)
    {
        row = Find(id)?.ToOfficial() ?? default;
        return row.Id != 0;
    }
}
