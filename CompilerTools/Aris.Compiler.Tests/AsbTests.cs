using System.Security.Cryptography;
using System.Text;
using Aris.Compiler.Cli;

namespace Aris.Compiler.Tests;

internal static class AsbTests
{
    internal static byte[] Corpus(byte[] source, string text, string path, Generation g)
    {
        var result = ScriptPreprocessorCore.ProcessDetailed(CompilerService.Split(text, "normal"),
            g.Capabilities, g.Catalog, g.Resolver);
        var bytes = AsbBinaryCodec.Write(source, g.Ids.ProfileId, g.Ids.SnapshotId, result);
        var result2 = ScriptPreprocessorCore.ProcessDetailed(CompilerService.Split(text, "normal"),
            g.Capabilities, g.Catalog, g.Resolver);
        var second = AsbBinaryCodec.Write(source, g.Ids.ProfileId, g.Ids.SnapshotId, result2);
        Test.Require(bytes.SequenceEqual(second), "ASB determinism: " + path);
        var doc = AsbBinaryCodec.Read(bytes);
        Test.Require(doc.SourceSha256.SequenceEqual(SHA256.HashData(source)), path + " source hash");
        Test.Equal(g.Ids.ProfileId, doc.ProfileId, path);
        Test.Equal(g.Ids.SnapshotId, doc.SnapshotId, path);
        Test.Require(doc.Script.ExpandedLines.SequenceEqual(result.ExpandedLines) &&
            doc.Script.ExpandedToSourceLine.SequenceEqual(result.ExpandedToSourceLine) &&
            doc.Script.ScenarioLines.SequenceEqual(result.ScenarioLines) &&
            doc.Script.ImplicitPreloadCommands.SequenceEqual(result.ImplicitPreloadCommands), "ASB roundtrip: " + path);
        if (path.Contains("B_transition_numeric"))
            Test.Require(doc.Script.ScenarioLines.Any(r => r.Transition is { CoverType: "HorSwipe_M_Out",
                RevealType: "HorSwipe_M_In", CoverSeconds: 1f, RevealSeconds: 1f }), "official ASB transition");
        return SHA256.HashData(bytes);
    }

    private static void Reject(Action action, string label)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or DecoderFallbackException) { return; }
        throw new Exception("Accepted invalid " + label);
    }

    internal static void Edges(Generation g)
    {
        var temp = Directory.CreateTempSubdirectory("aris-export-str-");
        try
        {
            var source = Path.Combine(temp.FullName, "oversize.asb");
            var output = Path.Combine(temp.FullName, "strings.str");
            using (var file = File.Create(source)) file.SetLength(128L * 1024 * 1024 + 1);
            try
            {
                Artifacts.Run(["export-str", source, "-o", output]);
                throw new Exception("export-str accepted an oversized ASB.");
            }
            catch (InvalidDataException ex) when (ex.Message.Contains("Artifact file exceeds maximum size")) { }
            Test.Require(!File.Exists(output), "oversized ASB must fail before export");
            Console.WriteLine("Bounded export-str input passed.");
        }
        finally { temp.Delete(true); }

        ulong Id(string s) => AsbText.Id(AsbText.Canonical(s));
        foreach (var s in new[] { "<b>A</b>", "[ruby=えー]A[/ruby]" })
            Test.Equal(0x559AEAD08264D579UL, Id(s), "gold vector A");
        foreach (var s in new[] { "你……[wa:300]真的要走吗？", "[b]你……[/b][wa:700]真的要走吗？" })
            Test.Equal(0xB3DAF64B8990C396UL, Id(s), "gold pause vector");
        Test.Require(AsbText.Canonical("[wa:5]X[wa:2][wa:0]").SequenceEqual(new byte[] {255,0,88,255,0,255,0}),
            "edge and adjacent pause tokens");
        Test.Require(Id("A[wa]") != Id("A[wa:0]") && Id("A#tr:a") != Id("A#tr:b"), "distinct literal/context");
        foreach (var literal in new[] { "<color=#wrong>", "[size=no]", "<size=0>", "[ruby=]", "<nonsense>" })
            Test.Require(AsbText.Canonical(literal).SequenceEqual(Encoding.UTF8.GetBytes(literal)), "unknown literal " + literal);
        Test.Require(Id(@"A\nB") == Id("A<br/>B") && Id("A#nB") == Id("A\r\nB"), "line break normalization");
        foreach (var bad in new[] { "[wa:NaN]", "[wa:-1]", "[wa:Infinity]", "[wa:no]" })
            Reject(() => Id(bad), "pause " + bad);

        byte[] Emit(string text) => AsbBinaryCodec.Write(Encoding.UTF8.GetBytes(text), g.Ids.ProfileId,
            g.Ids.SnapshotId, ScriptPreprocessorCore.ProcessDetailed(text.Split('\n'), g.Capabilities, g.Catalog, g.Resolver));
        foreach (var transition in new[] { "375948222", "bgoverlap 0.2 0.001" })
        {
            var beat = AsbBinaryCodec.Read(Emit($"beat:\ntransition {transition}\nbg set B 0\nend beat")).Script;
            Test.Require(beat.ExpandedLines.Take(3).SequenceEqual(new[] { "transition __cover", "bg set B 0", "transition __reveal" })
                && beat.ScenarioLines[0].Transition is { CoverType: "bgoverlap", RevealType: "bgoverlap",
                    CoverSeconds: .2f, RevealSeconds: .001f }, "overlap ASB " + transition);
        }
        var bytes = Emit("text lang zh\nstm 100 smooth 64 \"你[wa:300]好\"\nstm 120 instant 46 \"你[wa:700]好\"\nbanner \"A#tr:a\"\nbutton \"走\" \"target_1\"");
        var doc = AsbBinaryCodec.Read(bytes);
        Test.Equal(3, doc.Strings.Count, "only visible operands enter STRT");
        var pack = AsstStringTableCodec.Export(doc, "en");
        var pause = Id("你[wa:9]好");
        pack.Entries[pause] = @"Hello[wa] \[wa] " + (char)96 + " jump " + (char)96;
        pack.Entries.Remove(Id("走"));
        pack.Entries[Id("A#tr:a")] = "";
        pack.Entries[1] = "old key";
        var overlay = AsstStringTableCodec.Apply(doc, AsstStringTableCodec.Read(AsstStringTableCodec.Write(pack)));
        Test.Require(overlay.Fields.SelectMany(x => x).Contains("Hello[wa:700] [wa] " + (char)96 + " jump " + (char)96)
            && overlay.Fields.SelectMany(x => x).Contains("") && overlay.Fields.SelectMany(x => x).Contains("走"),
            "atomic localized operands and source fallback");
        Test.Equal(Id("走"), overlay.MissingIds.Single().Id, "missing ID");
        Test.Equal(1UL, overlay.StaleIds.Single(), "stale ID");
        Test.Require(AsstStringTableCodec.Apply(doc).Fields.SelectMany(x => x).Contains("A"), "strip context at display");
        pack.Entries[pause] = "[USERNAME][wa]";
        Reject(() => AsstStringTableCodec.Apply(doc, pack), "placeholder");
        pack.Entries[pause] = "";
        Reject(() => AsstStringTableCodec.Apply(doc, pack), "missing pause");

        var two = ScriptPreprocessorCore.ProcessDetailed(new[] { "banner \"A\"", "banner \"B\"" },
            g.Capabilities, g.Catalog, g.Resolver);
        Reject(() => AsbBinaryCodec.Write([], "", "", two, canonical => 1UL), "compiler collision");

        var future = bytes.ToArray(); future[4] = 2;
        Reject(() => AsbBinaryCodec.Read(future), "future version");
        future[0] = 0;
        Reject(() => AsbBinaryCodec.Read(future), "magic");
        for (int n = 0; n < bytes.Length; n++) Reject(() => AsbBinaryCodec.Read(bytes[..n]), "truncation");
        var badRow = bytes.ToArray(); badRow[^1] = 2;
        Reject(() => AsbBinaryCodec.Read(badRow), "transition flag");

        var newer = AsbBinaryCodec.Read(Emit("banner \"A#tr:a\"\nstm \"New\""));
        var diff = AsbI18nDiff.Compare(doc, newer);
        Test.Require(diff.Added.Count == 1 && diff.Removed.Count == 2 && diff.Unchanged.Count == 1, "diff merge");
        // Inject a different full canonical payload behind the same registered 64-bit key.
        newer.Find(Id("A#tr:a")).Canonical[0] ^= 1;
        Reject(() => AsbI18nDiff.Compare(doc, newer), "STRT collision");

        Console.WriteLine("ASB vectors, visibility, edge pauses, slots, context, locale fallback, collisions, diff, future versions and malformed inputs passed.");
    }
}
