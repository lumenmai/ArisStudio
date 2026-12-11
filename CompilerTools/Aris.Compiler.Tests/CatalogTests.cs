using Aris.Compiler.Cli;

namespace Aris.Compiler.Tests;

internal static class CatalogTests
{
    internal const string Profile = "cb543ff9a26b6e79d71dacf18a7abd2258fb5470912509365d61492a553759db";
    internal const string Empty = "d8e0b4fb6f2cce8af597f26cbbcd496aec0d1dddb0ebaa9b0037dc0e3db73fc7";

    public static void Run(string root, Generation disk)
    {
        Test.Equal("e1949716e25261ea0fa31c14ef9c47176b6b99b23dd6f009693bf01bb6a4f38b", disk.Capabilities.TableDigest, "transition digest");
        Test.Equal("4677c4a461df8c1b1037d0b1948030f3ea329f4ced001afc1d3a69e79188995e", disk.Catalog.TableDigest, "BGM digest");
        Test.Equal(Profile, disk.Ids.ProfileId, "profile vector");
        var config = disk.Configuration;
        Test.Equal(Empty, Generation.Load(config with { DataRoot = "https://media.invalid/Data", AssetIndexDir = null }).Ids.SnapshotId, "empty media vector");

        var index = config with { DataRoot = null, AssetIndexDir = Path.Combine(root, "runtime/ArisStudio/AssetIndex") };
        var indexed = Generation.Load(index);
        Test.Equal("d4e78806c818ae6a460e13af195cf65f6a2a87d1a96a6c9b391ebfa596a3118c", indexed.Ids.SnapshotId, "index vector");
        var temp = Directory.CreateTempSubdirectory("aris-catalog-");
        try
        {
            string sprites = Directory.CreateDirectory(Path.Combine(temp.FullName, "Spr")).FullName;
            File.WriteAllBytes(Path.Combine(sprites, "custom_spr.atlas"), []);
            var overlay = Generation.Load(index with { DataRoot = temp.FullName });
            var uri = new Uri(config.DataRoot ?? temp.FullName).AbsoluteUri;
            Test.Equal(config.DataRoot == null ? overlay.Ids : disk.Ids,
                Generation.Load(config with { DataRoot = uri }).Ids, "file URI");
            Test.Require(overlay.Catalog.GetRelativeFiles(AssetFolder.Spr).Contains("custom_spr.atlas"), "custom overlay");
            Test.Require(!overlay.Catalog.GetRelativeFiles(AssetFolder.Spr).Contains("custom_spr.skel"), "invented skeleton");
            Test.Require(overlay.Ids.SnapshotId != indexed.Ids.SnapshotId, "overlay snapshot ID");
            File.WriteAllBytes(Path.Combine(sprites, "ARIUS_GL1_SPR.skel"), []);
            try { Generation.Load(index with { DataRoot = temp.FullName }); throw new Exception("Ambiguous paths accepted."); }
            catch (InvalidDataException ex) when (ex.Message.Contains("Ambiguous", StringComparison.Ordinal)) { }
        }
        finally { temp.Delete(true); }

        foreach (var family in new[] { "TimePass", "circletransition", "horswipe_ltor", "horswipe_rtol", "horswipe_m",
                     "SwipeM", "verswipe_btot", "verswipe_ttob", "noisetransition" })
            foreach (var prefix in new[] { "", "UI_FX_" })
                foreach (var suffix in new[] { "", "_iN", "_oUt" })
                    Test.Require(disk.Capabilities.SupportsStagedTransition(prefix + family + suffix), prefix + family + suffix);
        foreach (var invalid in new[] { "UI_FX_fade", "fade_white_in", "timepass_in_out", "unknown", "bgoverlap_out", "UI_FX_bgoverlap" })
            Test.Require(!disk.Capabilities.SupportsStagedTransition(invalid), invalid);
        Test.Require(disk.Capabilities.SupportsStagedTransition("FADE") && disk.Capabilities.SupportsStagedTransition("Fade_White"), "fades");
        Test.Require(disk.Capabilities.SupportsStagedTransition("BgOverlap"), "bare bgoverlap");
        var overlaps = disk.Capabilities.Rows.Where(row => row.TransitionOut == "bgoverlap").ToArray();
        Test.Equal(15, overlaps.Length, "official overlap rows");
        foreach (var row in overlaps)
        {
            var id = row.Name.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var match = disk.Capabilities.LookupOfficialTransition(id);
            Test.Equal(TransitionStatus.Found, match.Status, id);
            Test.Equal(TransitionPhase.None, match.FailedPhase, id);
            Test.Equal("bgoverlap", match.CoverType, id);
            Test.Equal("bgoverlap", match.RevealType, id);
            Test.Equal(row.TransitionOutDuration / 1000f, match.CoverSeconds, id);
            Test.Equal(0.001f, match.RevealSeconds, id);
        }
        Console.WriteLine("All 15 official background overlaps passed.");
        Console.WriteLine($"Catalog vectors, aliases, file URI, HTTP, index and custom overlay passed. Snapshot {disk.Ids.SnapshotId}");
    }
}
