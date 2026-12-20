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

        var index = config with { DataRoot = null, AssetIndexDir = Path.Combine(root, "AssetIndex") };
        // The reference vector describes the shipped index alone, independent of user files.
        var indexed = Generation.Load(index with { DataRoot = "https://media.invalid/Data" });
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

    internal static void CheckExtra(Configuration config)
    {
        var temp = Directory.CreateTempSubdirectory("aris-extra-");
        try
        {
            void Add(string relative)
            {
                var file = Path.Combine(temp.FullName, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, []);
            }

            Add("Data/Spr/oc_spr.skel");
            Add("Data/Bgm/song.ogg");
            Add("Data/Image/Background/city.jpg");
            Add("Data/Image/Background/old.png");
            Add("Data/L2D/SpineBG/data_scene.skel");
            Add("Data/L2D/sub/home/home.skel");
            Add("Data/L2D/SpineBG/sub/scene/scene.skel");
            Add("Data/L2D/SpineBG/plain/plain.skel");
            var host = config with { DataRoot = Path.Combine(temp.FullName, "Data"), AssetIndexDir = null };
            var original = Generation.Load(host);
            foreach (var path in new[] { "Spr/oc/02.png", "Spr/oc/01.png", "Spr/rig/other.skel", "Spr/rig/other.atlas",
                "Spr/rig/skin.png", "Image/Background/city.png", "Image/Cover/card.png", "Bgm/song.wav",
                "Voice/JP_Actor/line.ogg", "SoundEffect/tick.mp3", "L2D/home/home.skel",
                "L2D/SpineBG/scene.skel", "Video/clip.mp4" }) Add("Extra/" + path);
            var g = Generation.Load(host);
            Test.Require(original.Ids != g.Ids, "overlay missing from snapshot");
            Test.Equal(g.Ids, Generation.Load(host with { DataRoot = new Uri(host.DataRoot!).AbsoluteUri }).Ids, "overlay file URI");

            void Check(AssetKind kind, string request, string expected)
            {
                var actual = g.Resolver.ResolveFile(kind, request, out var exists);
                Test.Require(exists, request);
                Test.Equal(expected, actual, request);
            }
            Check(AssetKind.Background, "city", "Extra/Image/Background/city.png");
            Check(AssetKind.Background, "old", "old.png");
            Check(AssetKind.Cover, @"Extra\Image\Cover\card", "Extra/Image/Cover/card.png");
            Check(AssetKind.Bgm, "song", "Extra/Bgm/song.wav");
            Check(AssetKind.Effect, "tick", "Extra/SoundEffect/tick.mp3");
            Check(AssetKind.Voice, "JP_Actor/line", "Extra/Voice/JP_Actor/line.ogg");
            Check(AssetKind.Ambience, "song", "Extra/Bgm/song.wav");
            Check(AssetKind.L2d, "home", "Extra/L2D/home/home.skel");
            Check(AssetKind.SpineBackground, "scene", "Extra/L2D/SpineBG/scene.skel");
            Check(AssetKind.SpineBackground, @"SpineBG\data_scene", "SpineBG/data_scene.skel");
            Check(AssetKind.SpineBackground, "plain", "SpineBG/plain/plain.skel");
            foreach (var (kind, key) in new[] { (AssetKind.L2d, "sub/home"), (AssetKind.SpineBackground, "sub/scene"),
                         (AssetKind.SpineBackground, "SpineBG/sub/scene") })
            {
                g.Resolver.ResolveFile(kind, key, out var found);
                Test.Require(!found, $"unexpected nested skeleton fallback for {key}");
            }
            Check(AssetKind.Video, "clip", "Extra/Video/clip.mp4");
            Check(AssetKind.Sprite, "oc/02.png", "Extra/Spr/oc/02.png");
            Check(AssetKind.Sprite, "rig", "Extra/Spr/rig/other");
            foreach (var invalid in new[] { "Extra/Image/Background/old", "Extra/../old", "/old", "file:///old" })
            {
                g.Resolver.ResolveFile(AssetKind.Background, invalid, out var exists);
                Test.Require(!exists, invalid);
            }

            // AS-P2-13: trailing slash on --data-root when only Extra/ exists must still resolve sibling Extra/.
            var extraOnly = Directory.CreateTempSubdirectory("aris-extra-only-");
            try
            {
                var extraBg = Path.Combine(extraOnly.FullName, "Extra", "Image", "Background", "only.png");
                Directory.CreateDirectory(Path.GetDirectoryName(extraBg)!);
                File.WriteAllBytes(extraBg, []);
                var trailingRoot = Path.Combine(extraOnly.FullName, "Data") + Path.DirectorySeparatorChar;
                var extraGen = Generation.Load(config with { DataRoot = trailingRoot, AssetIndexDir = null });
                var resolvedOnly = extraGen.Resolver.ResolveFile(AssetKind.Background, "only", out var onlyExists);
                Test.Require(onlyExists && resolvedOnly == "Extra/Image/Background/only.png",
                    "trailing slash DataRoot with sibling Extra/ must succeed");
            }
            finally { extraOnly.Delete(true); }

            // AS-P2-13: explicit missing table path must fail instead of falling back silently.
            var missingTable = Path.Combine(temp.FullName, "nonexistent_table.json");
            try
            {
                Generation.Load(host with { BgmTablePath = missingTable });
                throw new Exception("Missing explicit BgmTablePath was silently accepted.");
            }
            catch (FileNotFoundException) { }
            try
            {
                Generation.Load(host with { TransitionTablePath = missingTable });
                throw new Exception("Missing explicit TransitionTablePath was silently accepted.");
            }
            catch (FileNotFoundException) { }
            Test.Require(g.Resolver.TryResolveSprite("oc", true, out var asset) && asset == "Extra/Spr/oc", "Extra beats Data suffix");
            var portraits = new PortraitIndex(g.Catalog.GetRelativeFiles(AssetFolder.Spr));
            Test.Require(portraits.TryFind("Extra/Spr/oc", false, out _, out var images) &&
                images.SequenceEqual(new[] { "01.png", "02.png" }), "static expression order");
            Test.Require(portraits.TryFind("rig", false, out var rig, out var pages) &&
                rig == "Extra/Spr/rig/other" && pages == null, "nested skeleton");
            Test.Require(!portraits.TryFind("Extra/Spr/../oc", false, out _, out _), "invalid portrait");
            var script = ScriptPreprocessorCore.ProcessDetailed(["char oc", "char custom spr=rig", "bg set city 0", "bgm set song"],
                g.Capabilities, g.Catalog, g.Resolver);
            Test.Require(script.Diagnostics.Count == 0 && script.ImplicitPreloadCommands.SequenceEqual(new[]
            {
                "load spr oc Extra/Spr/oc", "load spr custom Extra/Spr/rig/other",
                "load bg city Extra/Image/Background/city.png", "load bgm song Extra/Bgm/song.wav"
            }), string.Join("\n", script.ImplicitPreloadCommands.Concat(script.Diagnostics)));
            Console.WriteLine("Extra overlay, explicit paths, portraits, media priorities and Data fallback passed.");
        }
        finally { temp.Delete(true); }
    }
}
