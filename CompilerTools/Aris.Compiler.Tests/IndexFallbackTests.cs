using System.Text.Json;
using Aris.Compiler.Cli;

namespace Aris.Compiler.Tests;

internal static class IndexFallbackTests
{
    public static void Run(Configuration config)
    {
        var temp = Directory.CreateTempSubdirectory("aris-index-");
        try
        {
            string Dir(string path) => Directory.CreateDirectory(Path.Combine(temp.FullName, path)).FullName;
            string data = Dir("Data"), ai = Dir("AI/AssetIndex"), index = Dir("AssetIndex");
            File.WriteAllBytes(Path.Combine(Dir("Data/Bgm"), "local.ogg"), []);
            File.WriteAllBytes(Path.Combine(Dir("Extra/Bgm"), "custom.ogg"), []);
            var local = config with { DataRoot = data, AssetIndexDir = ai };
            var plain = Generation.Load(local with { AssetIndexDir = null });
            var empty = Generation.Load(local);
            Test.Equal(plain.Ids, empty.Ids, "empty index");
            Test.Equal(6, empty.Warnings.Length, "missing categories");
            Test.Equal("AssetIndexNotConfigured", plain.IndexDiagnostics.Single().Code, "index not configured");
            Test.Require(empty.IndexDiagnostics.All(d => d.Code == "AssetIndexUnavailable" && d.Key != null), "index missing");
            const string music = """{"items":{"1":{"rel_path":"Bgm/stale.ogg"}}}""";
            File.WriteAllText(Path.Combine(index, "bgm_index.json"), music);
            File.WriteAllText(Path.Combine(index, "voice_index.json"), """{"voices":{"1":{"rel_path":"Voice/base.wav"}}}""");
            File.WriteAllText(Path.Combine(ai, "voice_index.json"), """{"voices":{"1":{"rel_path":"Voice/ai.wav"}}}""");
            File.WriteAllText(Path.Combine(ai, "sfx_index.json"), """{"items":{"1":{"rel_path":"SoundEffect/leak.wav"},"2":{"rel_path":"SoundEffect/../bad"}}}""");
            File.WriteAllText(Path.Combine(ai, "l2d_index.json"), "{");
            var offline = Generation.Load(local with { DataRoot = null });
            Test.Require(offline.Catalog.GetRelativeFiles(AssetFolder.Bgm).Contains("stale.ogg") &&
                offline.Catalog.GetRelativeFiles(AssetFolder.Bgm).Contains("Extra/Bgm/custom.ogg"), "base and Extra");
            Test.Require(offline.Catalog.GetRelativeFiles(AssetFolder.Voice).SequenceEqual(["ai.wav"]), "AI priority");
            Test.Require(!offline.Catalog.GetRelativeFiles(AssetFolder.SoundEffect).Any(), "atomic rejection");
            File.WriteAllText(Path.Combine(ai, "voice_index.json"), "{");
            var recovered = Generation.Load(local with { DataRoot = null });
            Test.Require(recovered.Catalog.GetRelativeFiles(AssetFolder.Voice).SequenceEqual(["base.wav"]),
                "corrupt priority index falls back to ordinary index");
            var partial = Generation.Load(local);
            Test.Require(partial.IndexDiagnostics.Any(d => d.Code == "AssetIndexFallback" && d.Key == "voice_index.json") &&
                partial.IndexDiagnostics.Any(d => d.Code == "AssetIndexUninstalledPaths" && d.Key == "bgm_index.json"), "index keys");
            Test.Equal(plain.Ids, partial.Ids, "disk authoritative");
            Test.Require(partial.Warnings.All(w => !w.Contains(temp.FullName)) &&
                partial.Warnings.Any(w => w.Contains("uninstalled")), "portable warnings");
            var service = new CompilerService(partial);
            var request = JsonSerializer.SerializeToElement(new { });
            var same = service.Call("reload", request)!.Value;
            Test.Require(!same.GetProperty("changed").GetBoolean() &&
                same.GetProperty("warnings").GetArrayLength() > 0, "unchanged reload warnings");
            File.WriteAllBytes(Path.Combine(data, "Bgm/stale.ogg"), []);
            var changed = service.Call("reload", request)!.Value;
            Test.Require(changed.GetProperty("changed").GetBoolean(), "new installation");
            Console.WriteLine("Index fallback, offline, Extra and reload passed.");
        }
        finally { temp.Delete(true); }
    }
}
