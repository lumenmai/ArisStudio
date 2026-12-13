using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Aris.Compiler.Cli;

internal sealed class CompilerService(Generation generation)
{
    internal static readonly UTF8Encoding Utf8 = new(false, true);
    internal const long MaxSafeInteger = 9007199254740991;
    internal static string[] Split(string text, string mode) => mode switch
    {
        "normal" => text.Split('\n'),
        "hotPreview" => text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'),
        _ => throw RpcFault.Invalid("entryMode must be normal or hotPreview.")
    };

    // Some legacy warnings are emitted as formatted strings only. Preserve their position
    // relative to the structured diagnostics, just as the player's Process entry point does.
    internal static Diagnostic ParseDiagnostic(string formatted, Generation g)
    {
        int prefixEnd = formatted.IndexOf("] ", StringComparison.Ordinal);
        int separator = formatted.IndexOf(": ", prefixEnd + 2, StringComparison.Ordinal);
        int? line = formatted.StartsWith("[Script L", StringComparison.Ordinal)
            ? int.Parse(formatted.AsSpan(9, prefixEnd - 9), CultureInfo.InvariantCulture) : null;
        var severity = formatted[(prefixEnd + 2)..separator].ToLowerInvariant();
        var message = formatted[(separator + 2)..];
        // The shared BGM lookup returns only a bool. Translate its diagnostic here so
        // numeric aliases resolved by the preprocessor never trigger a missing-table error.
        const string unknownBgm = "Unknown official BGM ID ";
        if (g.Catalog.Rows.Count == 0 && message.StartsWith(unknownBgm, StringComparison.Ordinal))
            return new(severity, line, $"Official BGM table unavailable for ID {message[unknownBgm.Length..]}", "TableUnavailable");
        if (message.StartsWith("Official transition table unavailable (ID ", StringComparison.Ordinal))
            return new(severity, line, message, "TableUnavailable");
        return new(severity, line, message);
    }

    private static void ValidateVersion(long version)
    {
        if (version is < 0 or > MaxSafeInteger) throw RpcFault.Invalid("Invalid document version.");
    }

    private static string SourceHash(string text) => Convert.ToHexStringLower(SHA256.HashData(Utf8.GetBytes(text)));

    private static (string Text, long Version) ReadDocument(DiagnosticParams p)
    {
        var text = p.Document?.Text ?? p.Text ?? throw RpcFault.Invalid("Missing text.");
        var version = p.Document?.Revision ?? p.DocVersion ?? p.Revision ?? throw RpcFault.Invalid("Missing docVersion.");
        ValidateVersion(version);
        return (text, version);
    }

    internal DiagnosticsResult Diagnostics(DiagnosticParams p)
    {
        var (text, version) = ReadDocument(p);
        var g = generation;
        var sourceHash = SourceHash(text);
        var result = ScriptPreprocessorCore.ProcessDetailed(Split(text, p.EntryMode), g.Capabilities, g.Catalog, g.Resolver);
        return new(p.Document?.DocId ?? p.DocId, version, version, sourceHash, g.Ids.ProfileId, g.Ids.SnapshotId,
            result.Diagnostics.Select(d => ParseDiagnostic(d, g)).ToArray(), result.ImplicitPreloadCommands, result.ExpandedLines.Count,
            result.ScenarioLines.Where((line, pc) => line.Start == pc).Count());
    }

    private static T Read<T>(JsonElement value, JsonTypeInfo<T> type) =>
        value.Deserialize(type) ?? throw RpcFault.Invalid("Expected a parameter object.");

    internal bool Stopped { get; private set; }
    internal GenerationIds? Changed { get; private set; }

    public JsonElement? Call(string method, JsonElement p)
    {
        var g = generation;
        var ids = g.Ids;
        var wire = WireJson.Default;
        switch (method)
        {
            case "initialize":
                return JsonSerializer.SerializeToElement(new InitializeResult(1, AsbBinaryCodec.CompilerVersion, "P4",
                    ["diagnostics", "lookupOfficialTransition", "lookupOfficialBgm", "lookupTransition", "lookupBgm", "listTables", "reload",
                     "parse", "format", "applyNodeEdit", "compile", "i18nDiff"],
                    ids.ProfileId, ids.SnapshotId, g.Capabilities.Rows.Count, g.Catalog.Rows.Count, g.Warnings), wire.InitializeResult);
            case "diagnostics":
                return JsonSerializer.SerializeToElement(Diagnostics(Read(p, wire.DiagnosticParams)), wire.DiagnosticsResult);
            case "compile":
            {
                var request = Read(p, wire.DiagnosticParams);
                var (text, version) = ReadDocument(request);
                string? output = null;
                if (p.TryGetProperty("outputPath", out var path))
                    output = path.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(path.GetString())
                        ? path.GetString() : throw RpcFault.Invalid("Invalid outputPath.");
                return JsonSerializer.SerializeToElement(Artifacts.Compile(g, text, request.Document?.DocId ?? request.DocId,
                    version, output), wire.CompileReport);
            }
            case "i18nDiff":
                try { return JsonSerializer.SerializeToElement(Artifacts.Diff(Read(p, wire.DiffParams)), wire.DiffReport); }
                catch (Exception ex) when (ex is InvalidDataException or IOException)
                { throw RpcFault.Invalid(ex.Message); }
            case "parse":
            {
                var (text, version) = ReadDocument(Read(p, wire.DiagnosticParams));
                var tree = ScriptCstDocument.Parse(text);
                return JsonSerializer.SerializeToElement(new ParseResult(version, SourceHash(text), ids.ProfileId,
                    ids.SnapshotId, tree.HasBom, tree.LineEnding, tree.Nodes.Select(n => NodeDto.From(n)).ToArray()), wire.ParseResult);
            }
            case "format":
            {
                var (text, version) = ReadDocument(Read(p, wire.DiagnosticParams));
                string formatted = ScriptFormatter.Format(text);
                bool changed = formatted != text;
                return JsonSerializer.SerializeToElement(new FormatResult(version, SourceHash(text), ids.ProfileId,
                    ids.SnapshotId, formatted, changed, changed ? [new TextEdit(new TextSpan(0, text.Length), formatted)] : []),
                    wire.FormatResult);
            }
            case "applyNodeEdit":
            {
                var edit = Read(p, wire.EditParams);
                ValidateVersion(edit.DocVersion);
                var hash = SourceHash(edit.Text);
                if (edit.BaseHash != null && edit.BaseHash != hash)
                    throw new RpcFault(-32001, "Base source hash is stale.", ids);
                if (!Enum.TryParse<CstNodeKind>(edit.ExpectedKind, out var kind) || !Enum.IsDefined(kind) ||
                    kind.ToString() != edit.ExpectedKind)
                    throw RpcFault.Invalid("Unknown expectedKind.");
                var span = edit.Span;
                if (span.Start < 0 || span.Length < 0 || span.Length > int.MaxValue - span.Start)
                    throw RpcFault.Invalid("Invalid UTF-16 span.");
                var result = ScriptNodeEditor.ComputeNodeEdit(edit.Text, new TextSpan(span.Start, span.Length), kind, edit.NewContent);
                return JsonSerializer.SerializeToElement(new EditResult(edit.DocVersion, hash, ids.ProfileId, ids.SnapshotId,
                    result.Status.ToString(), result.Edit, result.UpdatedText,
                    result.UpdatedText == null ? null : SourceHash(result.UpdatedText)), wire.EditResult);
            }
            case "lookupOfficialTransition":
            case "lookupTransition":
                var transition = Read(p, wire.TransitionParams);
                if (method == "lookupTransition" && transition.IdToken is null && transition.Type is {} type && type.Length > 0)
                    return JsonSerializer.SerializeToElement(new TypeSupport(ids.ProfileId, ids.SnapshotId, type,
                        g.Capabilities.SupportsStagedTransition(type)), wire.TypeSupport);
                if (transition.Type != null || string.IsNullOrEmpty(transition.IdToken) || !transition.IdToken.All(char.IsAsciiDigit))
                    throw RpcFault.Invalid("Expected a nonempty ASCII decimal idToken.");
                var t = g.Capabilities.LookupOfficialTransition(transition.IdToken);
                return JsonSerializer.SerializeToElement(new TransitionResult(ids.ProfileId, ids.SnapshotId, transition.IdToken,
                    t.Status.ToString(), t.FailedPhase.ToString(), t.FailedType, t.CoverType, t.RevealType,
                    t.CoverSeconds, t.RevealSeconds), wire.TransitionResult);
            case "lookupOfficialBgm":
            case "lookupBgm":
                var row = g.Catalog.Find(Read(p, wire.BgmParams).Id);
                return JsonSerializer.SerializeToElement(new BgmResult(ids.ProfileId, ids.SnapshotId, row != null,
                    row != null ? "Found" : g.Catalog.Rows.Count == 0 ? "TableUnavailable" : "UnknownId",
                    row == null ? null : JsonSerializer.SerializeToElement(row, HostJson.Default.BgmRow)), wire.BgmResult);
            case "listTables":
                return JsonSerializer.SerializeToElement(new TablesResult(ids.ProfileId, ids.SnapshotId,
                    JsonSerializer.SerializeToElement(g.Capabilities.Rows.ToArray(), HostJson.Default.TransitionRowArray),
                    JsonSerializer.SerializeToElement(g.Catalog.Rows.ToArray(), HostJson.Default.BgmRowArray)), wire.TablesResult);
            case "reload":
                return JsonSerializer.SerializeToElement(Reload(p), wire.ReloadResult);
            case "shutdown":
                Stopped = true;
                return null;
            default:
                throw new RpcFault(-32601, $"Unknown method '{method}'.");
        }
    }

    private ReloadResult Reload(JsonElement p)
    {
        var old = generation.Ids;
        if (p.TryGetProperty("expected", out var expected))
        {
            var ids = Read(expected, WireJson.Default.GenerationIds);
            if (old != ids) throw new RpcFault(-32001, "Expected generation is stale.", old);
        }
        string? PathOption(string name, string? fallback, bool optional = false)
        {
            if (!p.TryGetProperty(name, out var value)) return fallback;
            if (optional && value.ValueKind == JsonValueKind.Null) return null;
            if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
                throw RpcFault.Invalid($"Invalid {name}.");
            return value.GetString();
        }
        var c = generation.Configuration;
        var config = c with
        {
            DataRoot = PathOption("dataRoot", c.DataRoot, true),
            AssetIndexDir = PathOption("assetIndexDir", c.AssetIndexDir, true),
            TransitionTablePath = PathOption("transitionTablePath", c.TransitionTablePath),
            BgmTablePath = PathOption("bgmTablePath", c.BgmTablePath)
        };
        Generation candidate;
        try
        {
            // A missing explicit reload input must not silently select a lower-priority file.
            if (config.TransitionTablePath is { } transition && !File.Exists(transition) &&
                (generation.Capabilities.Rows.Count != 0 || p.TryGetProperty("transitionTablePath", out _)))
                throw new InvalidDataException("Explicit transition table missing during reload.");
            if (config.BgmTablePath is { } music && !File.Exists(music) &&
                (generation.Catalog.Rows.Count != 0 || p.TryGetProperty("bgmTablePath", out _)))
                throw new InvalidDataException("Explicit BGM table missing during reload.");
            candidate = Generation.Load(config);
            if ((generation.Capabilities.Rows.Count != 0 && candidate.Capabilities.Rows.Count == 0) ||
                (generation.Catalog.Rows.Count != 0 && candidate.Catalog.Rows.Count == 0))
                throw new InvalidDataException("Official table missing during reload.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            throw new RpcFault(-32003, ex.Message, old);
        }
        generation = candidate;
        var next = candidate.Ids;
        if (old != next) Changed = next;
        return new(old, next, old.ProfileId, next.ProfileId, old.SnapshotId, next.SnapshotId, old != next, candidate.Warnings);
    }

    public GenerationIds? TakeChange()
    {
        var ids = Changed;
        Changed = null;
        return ids;
    }
}
