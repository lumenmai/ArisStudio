using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aris.Compiler.Cli;
using ArisStudio;

namespace Aris.Compiler.Tests;

internal static class GoldenTests
{
    internal const string RelativeDirectory = "tools/_official_dump/compiler/golden";

    // Recreate the isolated missing-Resources host used by GoldenCollectorEditor.
    // The production service must reject the same configuration at startup.
    private sealed class MissingTransitions(CliEngineCapabilities validated) : IEngineCapabilities
    {
        public string ProfileId => "unavailable";
        public bool SupportsStagedTransition(string type) => validated.SupportsStagedTransition(type);
        public IOfficialTransitionResult LookupOfficialTransition(string token) =>
            OfficialTransitionResult.Failure(TransitionStatus.TableUnavailable);
    }
    private sealed class MissingMusic(CliAssetCatalog media) : IAssetCatalog
    {
        public string SnapshotId => "unavailable";
        public IReadOnlyList<string> GetRelativeFiles(AssetFolder folder) => media.GetRelativeFiles(folder);
        public bool TryGetOfficialBgm(int id, out OfficialBgmRow row) { row = default; return false; }
    }

    public static void Run(string workspace, Generation generation)
    {
        var dir = Path.Combine(workspace, RelativeDirectory);
        var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir, "manifest.json"))).RootElement;
        var inputs = manifest.GetProperty("Inputs").EnumerateArray().ToDictionary(
            x => x.GetProperty("Path").GetString()!, x => x.GetProperty("Sha256").GetString()!);
        Test.Equal(20, inputs.Count, "manifest inputs");
        foreach (bool missing in new[] { false, true })
        {
            string filename = missing ? "missing_tables_output.json" : "golden_output.json";
            var bytes = File.ReadAllBytes(Path.Combine(dir, filename));
            string hash = manifest.GetProperty(missing ? "MissingTablesProbe" : "Determinism").GetProperty("Sha256").GetString()!;
            Test.Equal(hash, Convert.ToHexStringLower(SHA256.HashData(bytes)), filename);
            using var expected = JsonDocument.Parse(bytes);
            IEngineCapabilities caps = missing ? new MissingTransitions(generation.Capabilities) : generation.Capabilities;
            IAssetCatalog catalog = missing ? new MissingMusic(generation.Catalog) : generation.Catalog;
            var resolver = new AssetResolver(catalog);
            using var corpusHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var seen = new HashSet<string>();
            var captures = new List<object>();
            foreach (var input in expected.RootElement.GetProperty("Inputs").EnumerateArray())
            {
                var path = input.GetProperty("Path").GetString()!;
                Test.Require(seen.Add(path), $"Duplicate golden input {path}.");
                // Preserve the recorded path as the snapshot key, mapping only the file read.
                const string legacyPrefix = "repos/Tools/";
                var sourcePath = path.StartsWith(legacyPrefix, StringComparison.Ordinal)
                    ? Path.Combine("tools", path[legacyPrefix.Length..]) : path;
                var source = File.ReadAllBytes(Path.Combine(workspace, sourcePath));
                Test.Equal(inputs[path], Convert.ToHexStringLower(SHA256.HashData(source)), path);
                var text = CompilerService.Utf8.GetString(source);
                if (!missing)
                {
                    CstTests.Corpus(text, path, generation);
                    corpusHash.AppendData(AsbTests.Corpus(source, text, path, generation));
                }
                captures.Add(new
                {
                    Path = path,
                    NormalLoad = Mode(CompilerService.Split(text, "normal"), caps, catalog, resolver),
                    HotPreview = Mode(CompilerService.Split(text, "hotPreview"), caps, catalog, resolver)
                });
            }
            Test.Equal(missing ? 2 : 20, captures.Count, filename);
            var actual = JsonSerializer.SerializeToElement(new
            {
                SchemaVersion = 1, UnityVersion = manifest.GetProperty("UnityVersion"), Mode = missing ? "missing-tables" : "baseline",
                Resources = new { OfficialBgmTable = !missing, OfficialTransitionTable = !missing }, Inputs = captures
            });
            Compare(expected.RootElement, actual, filename);
            if (!missing) Console.WriteLine($"{captures.Count} Phase 0 inputs: lossless CST, formatter idempotence, deterministic ASB bytes and all playback fields passed. ASB corpus SHA-256 {Convert.ToHexStringLower(corpusHash.GetHashAndReset())}");
            Console.WriteLine($"{filename}: {captures.Count} inputs x 4 = {captures.Count * 4} snapshots; 0 differences.");
        }
    }

    private static object Mode(string[] lines, IEngineCapabilities caps, IAssetCatalog catalog, AssetResolver resolver)
    {
        var d = ScriptPreprocessorCore.ProcessDetailed(lines, caps, catalog, resolver);
        var p = ScriptPreprocessorCore.Process(lines, caps, catalog, resolver);
        return new
        {
            RawLineCount = lines.Length, CrTerminatedLines = lines.Count(line => line.EndsWith('\r')),
            StartsWithBom = lines[0].StartsWith('\uFEFF'),
            TrailingEmptyLines = lines.Reverse().TakeWhile(line => line is "" or "\r").Count(),
            ProcessDetailed = Result(d.ImplicitPreloadCommands, d.ExpandedLines, d.ExpandedToSourceLine, d.ScenarioLines, d.Diagnostics),
            Process = Result(p.ImplicitPreloadCommands, p.ExpandedLines, p.ExpandedToSourceLine, p.ScenarioLines, p.Diagnostics)
        };
    }

    private static object Result(IEnumerable<string> preloads, IEnumerable<string> expanded, IEnumerable<int> map,
        IEnumerable<ScenarioLineInfo> lines, IEnumerable<string> diagnostics) => new
    {
        ImplicitPreloadCommands = preloads, ExpandedLines = expanded, ExpandedToSourceLine = map,
        ScenarioLines = lines.Select(line => new
        {
            line.Start, line.End, line.SourceStart, line.SourceEnd, WaitSeconds = Number(line.WaitSeconds),
            WaitSecondsBits = Bits(line.WaitSeconds), Markers = (int)line.Markers, Owner = line.Owner.ToString(),
            line.LastVideoRelease, Transition = line.Transition is {} t ? new
            {
                t.CoverType, t.RevealType, CoverSeconds = Number(t.CoverSeconds), CoverSecondsBits = Bits(t.CoverSeconds),
                RevealSeconds = Number(t.RevealSeconds), RevealSecondsBits = Bits(t.RevealSeconds)
            } : null
        }),
        Diagnostics = diagnostics.Select(text =>
        {
            var m = Regex.Match(text, @"\A\[Script(?: L(\d+))?\] ([A-Za-z]+): ([\s\S]*)\z", RegexOptions.CultureInvariant);
            Test.Require(m.Success, text);
            return new { Severity = m.Groups[2].Value, SourceLine = m.Groups[1].Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0,
                Message = m.Groups[3].Value };
        })
    };

    private static JsonElement Number(float x) =>
        JsonElement.Parse(x.ToString("G9", CultureInfo.InvariantCulture));
    private static string Bits(float x) => $"0x{BitConverter.SingleToUInt32Bits(x):x8}";

    private static void Compare(JsonElement expected, JsonElement actual, string path)
    {
        if (JsonElement.DeepEquals(expected, actual)) return;
        if (actual.ValueKind == expected.ValueKind)
        {
            if (expected.ValueKind == JsonValueKind.Object)
            {
                foreach (var member in expected.EnumerateObject())
                {
                    Test.Require(actual.TryGetProperty(member.Name, out var value), path + "." + member.Name);
                    Compare(member.Value, value, path + "." + member.Name);
                }
            }
            if (expected.ValueKind == JsonValueKind.Array)
            {
                Test.Equal(expected.GetArrayLength(), actual.GetArrayLength(), path + ".length");
                for (int i = 0; i < expected.GetArrayLength(); i++) Compare(expected[i], actual[i], $"{path}[{i}]");
            }
        }
        static string Brief(JsonElement e) { var s = e.ToString(); return s[..Math.Min(s.Length, 240)]; }
        throw new Exception($"{path}: expected {Brief(expected)}, got {Brief(actual)}.");
    }
}
