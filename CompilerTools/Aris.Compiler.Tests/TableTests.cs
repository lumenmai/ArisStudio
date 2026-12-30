using System.Diagnostics;
using System.Text.Json;
using Aris.Compiler.Cli;

namespace Aris.Compiler.Tests;

internal static class TableTests
{
    private const string Music = "bgm_official_table.json";
    private const string Transitions = "scenario_transition_table.json";
    private static readonly TransitionRow Fade = new(42, "fade", "fade", 500, 1000, "", "");
    private static readonly BgmRow Song = new(21, "Audio/BGM/song", 1, 0, 0, .2f, 0);

    public static void Reference(string transitions, string bgms)
    {
        Test.Require(File.Exists(transitions) && File.Exists(bgms), $"Missing reference tables: {transitions}, {bgms}");
        var g = Generation.Load(new(null, null, transitions, bgms));
        Test.Equal(76, g.Capabilities.Rows.Count, "reference transitions");
        Test.Equal(427, g.Catalog.Rows.Count, "reference BGM");
        Test.Equal(CatalogTests.Profile, g.Ids.ProfileId, "reference profile");
        Test.Equal(CatalogTests.Empty, g.Ids.SnapshotId, "reference snapshot without media");
        Console.WriteLine($"Reference tables passed (76/427). Profile {g.Ids.ProfileId}, snapshot {g.Ids.SnapshotId}");
    }

    private static void CheckJunctions(string temp)
    {
        if (!OperatingSystem.IsWindows()) return;

        static void Junction(string link, string target)
        {
            var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            start.Environment["ARIS_TEST_LINK"] = link;
            start.Environment["ARIS_TEST_TARGET"] = target;
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add("New-Item -ItemType Junction -Path $env:ARIS_TEST_LINK -Target $env:ARIS_TEST_TARGET -ErrorAction Stop | Out-Null");
            using var process = Process.Start(start)!;
            process.WaitForExit();
            Test.Equal(0, process.ExitCode, "create fixture junction");
            Test.Require(new DirectoryInfo(link).LinkTarget != null, "expected a real junction");
        }

        var host = Directory.CreateDirectory(Path.Combine(temp, "physical")).FullName;
        var tables = Directory.CreateDirectory(Path.Combine(host, "Data", "Tables")).FullName;
        File.WriteAllText(Path.Combine(tables, Music), JsonSerializer.Serialize(new BgmTable(1, [Song])));
        File.WriteAllText(Path.Combine(tables, Transitions), JsonSerializer.Serialize(new TransitionTable([Fade])));
        var alias = Path.Combine(temp, "alias");
        var extra = Directory.CreateDirectory(Path.Combine(host, "Extra")).FullName;
        var inner = Path.Combine(extra, "Tables");
        try
        {
            Junction(alias, host);
            var config = Configuration.Default with { DataRoot = Path.Combine(alias, "Data") };
            var generation = Generation.Load(config);
            Test.Equal(Song.Id, generation.Catalog.Rows.Single().Id, "BGM below a host junction");
            Test.Equal(Fade.Name, generation.Capabilities.Rows.Single().Name, "transition below a host junction");
            var reader = new ConfigurationReader();
            reader.Read(Path.Combine(alias, "Data", "Tables", Music), HostJson.Default.BgmTable);
            reader.Verify();

            Junction(inner, tables);
            try
            {
                Generation.Load(config);
                throw new Exception("Accepted a junction inside Extra.");
            }
            catch (UnauthorizedAccessException ex) when (ex.Message.Contains("junction")) { }
        }
        finally
        {
            // Unlink the junctions before the fixture's recursive cleanup.
            if (new DirectoryInfo(inner).LinkTarget != null) Directory.Delete(inner);
            if (new DirectoryInfo(alias).LinkTarget != null) Directory.Delete(alias);
        }
        Console.WriteLine("Host junction reads and nested junction rejection passed.");
    }

    public static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("aris-tables-");
        try
        {
            CheckJunctions(temp.FullName);
            string Dir(string path) => Directory.CreateDirectory(Path.Combine(temp.FullName, path)).FullName;
            var config = Configuration.Default with { ExecutableDirectory = Dir("bin"), DataRoot = Dir("Data") };
            var data = Dir("Data/Tables");
            var extra = Dir("Extra/Tables");
            var script = Path.Combine(Dir("0Txt/sub"), "scene.txt");
            File.WriteAllBytes(Path.Combine(Dir("Data/Bgm"), "song.ogg"), []);
            var service = new CompilerService(Generation.Load(config));
            JsonElement Call(string method, object args) =>
                service.Call(method, JsonSerializer.SerializeToElement(args))!.Value;

            var init = Call("initialize", new {});
            Test.Equal(0, init.GetProperty("transitionCount").GetInt32(), "no transitions");
            Test.Equal(0, init.GetProperty("bgmCount").GetInt32(), "no music");
            var tables = Call("listTables", new {});
            foreach (var key in new[] { "transitions", "bgms" })
                Test.Equal(0, tables.GetProperty(key).GetArrayLength(), key);
            Test.Equal("TableUnavailable", Call("lookupBgm", new { id = 21 }).GetProperty("status").GetString(), "BGM lookup");
            Test.Equal("TableUnavailable", Call("lookupTransition", new { idToken = "42" }).GetProperty("status").GetString(), "transition lookup");
            var story = new { text = "bgm song\nbeat:\ntransition fade 1 1\nend beat\nstm \"hello\"", docVersion = 1 };
            var numeric = new { text = "bgm play +00021\nbeat:\ntransition 42\nend beat", docVersion = 2 };
            foreach (string method in new[] { "diagnostics", "compile" })
            {
                var ok = Call(method, story);
                Test.Equal(0, ok.GetProperty("diagnostics").GetArrayLength(), method);
                if (method == "compile") Test.Require(ok.TryGetProperty("artifactBase64", out _), "missing ASB");
                var failed = Call(method, numeric);
                Test.Require(!failed.TryGetProperty("artifactBase64", out _), "invalid ASB emitted");
                var errors = failed.GetProperty("diagnostics");
                Test.Equal(2, errors.GetArrayLength(), method);
                foreach (var (line, token) in new[] { (1, "+00021"), (3, "42") })
                {
                    var error = errors.EnumerateArray().Single(d => d.GetProperty("sourceLine").GetInt32() == line);
                    Test.Equal("TableUnavailable", error.GetProperty("code").GetString(), method);
                    Test.Equal(line == 1 ? "Bgm" : "Transition", error.GetProperty("category").GetString(), method);
                    Test.Equal(token, error.GetProperty("key").GetString(), method);
                    Test.Equal("error", error.GetProperty("severity").GetString(), method);
                    Test.Require(error.GetProperty("message").GetString()!.Contains(token), token);
                }
            }
            var alias = service.Diagnostics(new("load bgm 21 song.ogg\nbgm 21", 3));
            Test.Equal(0, alias.Diagnostics.Length, "numeric alias mistaken for official ID");

            string Write(string dir, string name, object table)
            {
                var path = Path.Combine(dir, name);
                File.WriteAllText(path, JsonSerializer.Serialize(table));
                return path;
            }
            var legacy = Write(config.ExecutableDirectory, Music, new BgmTable(1, [Song with { Id = 1 }]));
            var musicOnly = Generation.Load(config);
            Test.Equal(1, musicOnly.Catalog.Rows.Single().Id, "legacy executable directory");
            Test.Equal(0, musicOnly.Capabilities.Rows.Count, "independent transition absence");
            File.Delete(legacy);
            var tr = Write(data, Transitions, new TransitionTable([Fade]));
            var transitionOnly = Generation.Load(config);
            Test.Equal(0, transitionOnly.Catalog.Rows.Count, "independent music absence");
            Test.Equal(TransitionStatus.Found, transitionOnly.Capabilities.LookupOfficialTransition("42").Status, "small transition table");
            var music = Write(data, Music, new BgmTable(1, [Song]));
            var both = Generation.Load(config);
            var viaScript = Generation.Load(config with { DataRoot = null }, script);
            Test.Equal(both.Ids.ProfileId, viaScript.Ids.ProfileId, "script transition discovery");
            Test.Equal(both.Catalog.TableDigest, viaScript.Catalog.TableDigest, "script BGM discovery");
            Test.Equal(both.Ids, Generation.Load(config with { DataRoot = new Uri(config.DataRoot!).AbsoluteUri }).Ids, "file URI");
            Write(extra, Music, new BgmTable(1, [Song with { Id = 2 }]));
            Test.Equal(2, Generation.Load(config).Catalog.Rows.Single().Id, "Extra overrides Data");
            Test.Equal(both.Ids, Generation.Load(config with { BgmTablePath = music }).Ids, "explicit overrides Extra");
            var reload = Call("reload", new { bgmTablePath = music });
            Test.Equal(both.Ids, service.TakeChange(), "reload discovers tables");
            Test.Equal(both.Ids.SnapshotId, reload.GetProperty("newSnapshotId").GetString(), "reload overrides Extra");
            Test.Equal("UnknownId", Call("lookupBgm", new { id = 999 }).GetProperty("status").GetString(), "unknown BGM");
            Test.Equal("UnknownId", Call("lookupTransition", new { idToken = "999" }).GetProperty("status").GetString(), "unknown transition");
            Test.Require(service.Diagnostics(new("load end\nbgm loop 999 full", 4))
                .Diagnostics.Any(d => d.Code == "UnknownBgmId"), "full resolves a numeric target");
            foreach (var command in new[] { "bgm loop 999 FULL", "bgm loop 999 Full", "bgm loop 999 \"full\"",
                "bgm loop 999 `full`", "bgm loop 999 fu\"ll\"", "bgm loop song full extra",
                "bgm loop full", "bgm loop full full", "bgm loop full off", "bgm loop 999 f\\ull" })
                Test.Require(!service.Diagnostics(new("load end\n" + command, 4))
                    .Diagnostics.Any(d => d.Code == "UnknownBgmId"), command);
            Test.Require(!service.Diagnostics(new("load bgm 999 Theme_01.ogg\nload end\nbgm loop 999 full", 4))
                .Diagnostics.Any(d => d.Code == "UnknownBgmId"), "numeric alias wins for full");
            foreach (var id in new[] { "Theme_67", "full" })
            {
                var compiled = ScriptPreprocessorCore.ProcessDetailed(
                    ["load end", $"bgm loop {id} full", $"bgm set {id}"], both.Capabilities, both.Catalog, both.Resolver);
                Test.Require(compiled.ExpandedLines.Contains($"bgm loop {id} full"), "retain a later implicit key " + id);
            }
            var loopDefault = service.Diagnostics(new("load end\nbgm loop 999 default", 4));
            Test.Require(loopDefault.Diagnostics.Any(d => d.Code == "UnknownBgmId" && d.Key == "999"),
                "default loop resolves its numeric target");
            Test.Require(!service.Diagnostics(new("load bgm 999 Theme_01.ogg\nload end\nbgm loop 999 default", 4))
                .Diagnostics.Any(d => d.Code == "UnknownBgmId"), "numeric loop alias precedes official ID");
            var unknown = service.Diagnostics(new("bgm 999\ntransition 999", 4));
            Test.Require(unknown.Diagnostics.Select(d => d.Code).SequenceEqual(["UnknownBgmId", "UnknownTransitionId"]) &&
                unknown.Diagnostics.All(d => d.Key == "999" && d.Category == null &&
                    d.Message.StartsWith("Unknown official ", StringComparison.Ordinal)), "unknown official IDs");

            var mixed = new
            {
                text = "target anchor\ntarget anchor\nbutton \"A\" \"a'b\" \"B\" \"另一个\"\n" +
                       "label \"unclosed\nwait -1\nshow ghost@f2\nbadcommand 1\nend beat",
                docVersion = 5
            };
            var details = Call("diagnostics", mixed).GetProperty("diagnostics");
            Test.Require(JsonElement.DeepEquals(details, Call("compile", mixed).GetProperty("diagnostics")), "diagnostic parity");
            (int Line, string Code, string? Key)[] expected = [
                (4, "UnclosedQuote", "label"), (5, "InvalidWaitDuration", null), (8, "UnexpectedEndBeat", null),
                (2, "DuplicateTarget", "anchor"), (3, "MissingTarget", "a'b"), (3, "MissingTarget", "另一个"),
                (6, "UnknownCharacter", "ghost"), (7, "UnknownCommand", "badcommand")
            ];
            Test.Require(details.EnumerateArray().Select(d => (
                d.GetProperty("sourceLine").GetInt32(), d.GetProperty("code").GetString()!,
                d.TryGetProperty("key", out var key) ? key.GetString() : null)).SequenceEqual(expected),
                "structured warning order, keys and locations: " + details);
            Test.Require(details.EnumerateArray().All(d => !d.TryGetProperty("category", out _)), "unexpected category");
            var valid = service.Diagnostics(new("\uFEFF// comment\n#zmc;move;0,0;1;1\ns all hl 1\ns back hide\n" +
                "spr hide all_front\nhide all\nload spr hero hero_spr\nhero jump\nGuest: \"ok\"", 6));
            Test.Equal(0, valid.Diagnostics.Length, string.Join(", ", valid.Diagnostics.Select(d => d.Message)));
            var batch = service.Diagnostics(new("s hide back\ns hideD back\ns HIDED FRONT\ns hide all\n" +
                "s back hideD\nspr hideD all_back\ns ghost back\nspr back missing", 7));
            Test.Require(batch.Diagnostics.Select(d => (d.Code, d.Key)).SequenceEqual([
                ("UnknownCharacter", "ghost"), ("UnknownCharacter", "missing")
            ]), "Group hides must not be diagnosed as character IDs: " + string.Join(", ", batch.Diagnostics.Select(d => d.Message)));
            var namedBack = service.Diagnostics(new("load spr back hero_spr\ns hideD back\ns hideD close", 8));
            Test.Require(namedBack.Diagnostics.Select(d => (d.SourceLine, d.Code, d.Key)).SequenceEqual([
                (3, "UnknownCharacter", "hideD")
            ]), "A loaded back alias is a valid hide target, but close is not a group");

            void Reject(object request)
            {
                try { Call("reload", request); throw new Exception("Bad reload succeeded."); }
                catch (RpcFault fault) { Test.Equal(-32003, fault.Error.Code, "reload fault"); }
                Test.Require(service.TakeChange() == null, "failed reload notified clients");
                var retained = Call("lookupBgm", new { id = 21 });
                Test.Equal(both.Ids.ProfileId, retained.GetProperty("profileId").GetString(), "retained profile");
                Test.Equal(both.Ids.SnapshotId, retained.GetProperty("snapshotId").GetString(), "retained snapshot");
                Test.Require(retained.GetProperty("found").GetBoolean(), "retained music");
            }
            Reject(new { bgmTablePath = Path.Combine(data, "missing.json") });
            Write(data, Transitions, new TransitionTable([Fade with { Name = 43 }]));
            File.Delete(music);
            Reject(new {});
            File.WriteAllText(music, "{");
            Reject(new {});
            foreach (var bad in new BgmTable[] { new(1, []), new(2, [Song]), new(1, [Song, Song]),
                         new(1, [Song with { Id = 0 }]), new(1, [Song with { LoopStartTime = -1 }]) })
            {
                Write(data, Music, bad);
                Reject(new {});
            }
            Write(data, Music, new BgmTable(1, [Song]));
            File.Delete(tr);
            Reject(new {});
            foreach (var bad in new TransitionTable[] { new([]), new([Fade, Fade]), new([Fade with { Name = 0 }]),
                         new([Fade with { TransitionInDuration = -1 }]) })
            {
                Write(data, Transitions, bad);
                Reject(new {});
            }
            Write(data, Transitions, new TransitionTable([Fade]));
            Test.Require(!Call("reload", new {}).GetProperty("changed").GetBoolean(), "recovery changed IDs");
            Console.WriteLine("Optional tables, diagnostics, compilation, path precedence, validation and reload rollback passed.");
        }
        finally { temp.Delete(true); }
    }
}
