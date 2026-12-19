using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aris.Compiler.Cli;

namespace Aris.Compiler.Tests;

// This client implements framing independently of the server. Non-ASCII characters are
// written as actual UTF-8 and adjacent requests share one pipe write.
internal static class NativeTests
{
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static void Run(string exe, Configuration config)
    {
        var info = new ProcessStartInfo(Path.GetFullPath(exe))
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        foreach (var arg in new[] { "--server", config.DataRoot == null ? "--asset-index" : "--data-root",
                     config.DataRoot ?? config.AssetIndexDir!, "--transition-table",
                     config.TransitionTablePath!, "--bgm-table", config.BgmTablePath! }) info.ArgumentList.Add(arg);
        var temp = Directory.CreateTempSubdirectory("aris-rpc-");
        try
        {
            using var proc = Process.Start(info)!;
            var stderr = proc.StandardError.ReadToEndAsync();
            try
            {
                Task.Run(() => Exchange(proc, config, temp.FullName)).WaitAsync(TimeSpan.FromSeconds(90)).GetAwaiter().GetResult();
                Test.Require(proc.WaitForExit(10000), "shutdown timed out");
                Test.Equal(0, proc.ExitCode, "server exit");
                Test.Equal("", stderr.GetAwaiter().GetResult(), "stderr");
            }
            finally { if (!proc.HasExited) proc.Kill(true); }
            // A fresh process reconstructs the release generation. EOF between frames is clean.
            using var restarted = Process.Start(info)!;
            var handshake = Frame("""{"jsonrpc":"2.0","id":9,"method":"initialize"}""");
            restarted.StandardInput.BaseStream.Write(handshake);
            restarted.StandardInput.Close();
            var restartedReply = restarted.StandardOutput.ReadToEndAsync();
            Test.Require(restarted.WaitForExit(15000), "restart/EOF timed out");
            Test.Equal(0, restarted.ExitCode, "restart/EOF exit");
            var frame = restartedReply.GetAwaiter().GetResult();
            using var hello = JsonDocument.Parse(frame[(frame.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..]);
            Test.Equal(9, hello.RootElement.GetProperty("id").GetInt32(), "integer ID");
            Test.Equal(CatalogTests.Profile, hello.RootElement.GetProperty("result").GetProperty("profileId").GetString(), "restart generation");
            CheckFormatCommand(exe, temp.FullName);
        }
        finally { temp.Delete(true); }
        Console.WriteLine("Native RPC passed: initialize, diagnostics, table lookups, parse, format, verified/rejected edits, compile, i18nDiff, reload, rollback, shutdown. Native format CLI passed.");
    }

    private static void CheckFormatCommand(string exe, string dir)
    {
        const string raw = "\uFEFFbeat:\r\n wait 1 \nend beat";
        const string formatted = "\uFEFFbeat:\r\n  wait 1\nend beat";
        var path = Path.Combine(dir, "story 物語.txt");
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes(raw));
        Run(0, formatted, "format", path);
        Run(1, "", "format", path, "--check");
        Run(1, formatted, "--format", path, "--check", "--stdout");
        Test.Equal(raw, Encoding.UTF8.GetString(File.ReadAllBytes(path)), "format preserved input");
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes(formatted));
        Run(0, "", "format", path, "--check");

        void Run(int expectedCode, string expectedText, params string[] args)
        {
            var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            using var proc = Process.Start(info)!;
            using var bytes = new MemoryStream();
            proc.StandardOutput.BaseStream.CopyTo(bytes);
            Test.Require(proc.WaitForExit(10000), "format timed out");
            Test.Equal(expectedCode, proc.ExitCode, "format status");
            Test.Equal(expectedText, Encoding.UTF8.GetString(bytes.ToArray()), "byte-exact format stdout");
        }
    }

    private static byte[] Frame(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        return [.. Encoding.ASCII.GetBytes(FormattableString.Invariant($"Content-Length: {bytes.Length}\r\n\r\n")), .. bytes];
    }

    private static void Exchange(Process proc, Configuration c, string temp)
    {
        var input = proc.StandardInput.BaseStream;
        using var output = new BufferedStream(proc.StandardOutput.BaseStream);
        byte[] Request(string id, string method, object p) =>
            Frame(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = p }, Json));
        JsonElement Next()
        {
            var header = new StringBuilder();
            while (header.Length < 256)
            {
                var b = output.ReadByte();
                if (b < 0) throw new EndOfStreamException("Native server closed stdout.");
                header.Append((char)b);
                if (header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal)) break;
            }
            const string prefix = "Content-Length: ";
            var s = header.ToString();
            Test.Require(s.StartsWith(prefix, StringComparison.Ordinal) && s.EndsWith("\r\n\r\n", StringComparison.Ordinal), s);
            int n = int.Parse(s[prefix.Length..^4], CultureInfo.InvariantCulture);
            var body = new byte[n];
            output.ReadExactly(body);
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.Clone();
        }
        JsonElement Reply(string id, string field = "result")
        {
            var envelope = Next();
            Test.Equal("2.0", envelope.GetProperty("jsonrpc").GetString(), "protocol");
            Test.Equal(id, envelope.GetProperty("id").GetString(), "echoed ID");
            Test.Require(envelope.TryGetProperty(field, out var result), envelope.ToString());
            return result;
        }
        JsonElement Call(string id, string method, object p, string field = "result")
        {
            input.Write(Request(id, method, p)); input.Flush();
            return Reply(id, field);
        }
        static string Str(JsonElement x, string name) => x.GetProperty(name).GetString()!;
        static int Int(JsonElement x, string name) => x.GetProperty(name).GetInt32();
        void Change(string profile, string snapshot)
        {
            var push = Next();
            Test.Equal("catalogChanged", Str(push, "method"), "notification");
            Test.Equal(profile, Str(push.GetProperty("params"), "profileId"), "notification profile");
            Test.Equal(snapshot, Str(push.GetProperty("params"), "snapshotId"), "notification snapshot");
        }

        var init = Call("init", "initialize", new {});
        Test.Equal("P4", Str(init, "phase"), "sidecar phase");
        Test.Equal(76, Int(init, "transitionCount"), "transition count");
        Test.Equal(427, Int(init, "bgmCount"), "BGM count");
        var profile = Str(init, "profileId");
        var snapshot = Str(init, "snapshotId");
        var capabilities = init.GetProperty("capabilities").EnumerateArray().Select(x => x.GetString()).ToArray();
        foreach (string method in new[] { "parse", "format", "applyNodeEdit", "compile", "i18nDiff" })
            Test.Require(capabilities.Contains(method), "missing capability " + method);
        const string story = "\uFEFF//😀\r\nbeat:\n\tbgm 00021 \r\nend beat";
        const string formattedStory = "\uFEFF//😀\r\nbeat:\n  bgm 00021\r\nend beat";
        var request = new { text = story, docVersion = 12 };
        var artifact = Call("c", "compile", new { document = new { docId = "doc", revision = 9, text = "stm \"你好\"" } });
        var data = Str(artifact, "artifactBase64");
        Test.Equal(1, Int(artifact, "stringCount"), "compile STRT");
        Test.Equal("doc", Str(artifact, "docId"), "compile document");
        var failed = Call("bad-compile", "compile", new { text = "stm \"[wa:-1]\"", docVersion = 0 });
        Test.Require(!failed.TryGetProperty("artifactBase64", out _) && !failed.TryGetProperty("artifactSha256", out _)
            && failed.GetProperty("diagnostics")[0].GetProperty("severity").GetString() == "error", "failed compile excludes artifact");
        var delta = Call("diff", "i18nDiff", new { oldBase64 = data, newBase64 = data });
        Test.Equal(1, Int(delta, "unchangedCount"), "native diff");
        var questionTree = Call("q", "parse", new { text = "question \"Q\":\n[9223372036854775807] \"A\" -> back\nend question", docVersion = 1 });
        var answer = questionTree.GetProperty("nodes")[0].GetProperty("children")[0];
        Test.Equal("QuestionOption", Str(answer, "kind"), "question CST");
        Test.Equal("9223372036854775807", Str(answer, "groupId"), "lossless JS group ID");
        var tree = Call("p", "parse", request);
        Test.Equal(12, Int(tree, "docVersion"), "CST version");
        Test.Equal(profile, Str(tree, "profileId"), "CST profile");
        Test.Equal(snapshot, Str(tree, "snapshotId"), "CST snapshot");
        string Hash(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
        Test.Equal(Hash(story), Str(tree, "sourceSha256"), "CST hash");
        Test.Require(tree.GetProperty("hasBom").GetBoolean(), "CST BOM");
        Test.Equal("Mixed", Str(tree, "lineEnding"), "CST endings");
        var block = tree.GetProperty("nodes")[1];
        Test.Equal("BeatBlock", Str(block, "kind"), "block kind");
        var audio = block.GetProperty("children")[0];
        var span = audio.GetProperty("contentSpan");
        Test.Equal(story.IndexOf("bgm", StringComparison.Ordinal), Int(span, "start"), "CST UTF-16 offset");
        Test.Equal(9, Int(span, "length"), "CST content length");
        Test.Equal(3, Int(audio, "startLine"), "CST line");
        Test.Equal(2, Int(audio, "startColumn"), "CST column");
        Test.Equal(11, Int(audio, "endColumn"), "CST exclusive column");
        Test.Equal("\tbgm 00021 \r\n", Str(audio, "rawText"), "CST raw");
        var formatted = Call("f", "format", request);
        Test.Require(formatted.GetProperty("changed").GetBoolean(), "format changed");
        Test.Equal(formattedStory, Str(formatted, "formattedText"), "format output");
        var whole = formatted.GetProperty("edits")[0];
        Test.Equal(0, Int(whole, "start"), "format edit start");
        Test.Equal(story.Length, Int(whole, "length"), "format edit length");
        Test.Equal(formattedStory, Str(whole, "newText"), "format edit text");
        var unchanged = Call("f", "format", new { text = formattedStory, docVersion = 13 });
        Test.Require(!unchanged.GetProperty("changed").GetBoolean() && unchanged.GetProperty("edits").GetArrayLength() == 0,
            "idempotent RPC format");
        JsonElement Edit(object location, string kind, string value) => Call("e", "applyNodeEdit",
            new { text = story, docVersion = 12, span = location, expectedKind = kind, newContent = value });
        var success = Edit(span, "Audio", "bgm 00022");
        Test.Equal("Ok", Str(success, "status"), "edit success");
        var updated = story.Replace("00021", "00022", StringComparison.Ordinal);
        Test.Equal(updated, Str(success, "updatedText"), "verified preview");
        Test.Equal(Hash(updated), Str(success, "updatedSourceSha256"), "verified hash");
        Test.Equal(Int(span, "start"), Int(success.GetProperty("edit"), "start"), "local edit");
        foreach (var (conflict, status) in new[] {
            (Edit(new { start = Int(span, "start") + 1, length = 9 }, "Audio", "bgm 2"), "SpanMismatch"),
            (Edit(span, "Comment", "// x"), "KindMismatch"), (Edit(span, "Audio", "bgm 2\nnext"), "InvalidReplacement"),
            (Edit(span, "Audio", "// x"), "InvalidReplacement") })
        {
            Test.Equal(status, Str(conflict, "status"), "conflict reason");
            foreach (var field in new[] { "edit", "updatedText", "updatedSourceSha256" })
                Test.Equal(JsonValueKind.Null, conflict.GetProperty(field).ValueKind, "no partial result");
        }
        Test.Equal(-32001, Int(Call("e", "applyNodeEdit", new { request.text, request.docVersion, span,
            expectedKind = "Audio", newContent = "bgm 2", baseHash = Hash(updated) }, "error"), "code"), "stale hash");
        Test.Equal(CatalogTests.Profile, profile, "initial profile");
        const string source = "\uFEFF// 中文・日本語\r\nbgm 999999\r\n";
        var d = Request("診断", "diagnostics", new { docVersion = 4, text = source, entryMode = "hotPreview" });
        int split = d.AsSpan().IndexOf(Encoding.UTF8.GetBytes("中")) + 1;
        Test.Require(split > 1, "Request lacks literal multibyte text.");
        input.Write(d.AsSpan(0, 4)); input.Flush();
        input.Write(d.AsSpan(4, split - 4)); input.Flush();
        input.Write([.. d.AsSpan(split), .. Request("table", "listTables", new {})]); input.Flush();
        var diagnostics = Reply("診断");
        Test.Equal(4, Int(diagnostics, "docVersion"), "document version");
        Test.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source))), Str(diagnostics, "sourceSha256"), "source hash");
        var diagnostic = diagnostics.GetProperty("diagnostics")[0];
        Test.Equal(2, Int(diagnostic, "sourceLine"), "diagnostic location");
        Test.Equal("UnknownBgmId", Str(diagnostic, "code"), "native diagnostic code");
        Test.Equal("999999", Str(diagnostic, "key"), "native diagnostic key");
        Test.Equal("error", Str(diagnostic, "severity"), "diagnostic severity");
        Test.Equal(snapshot, Str(diagnostics, "snapshotId"), "diagnostic snapshot");
        var tables = Reply("table");
        Test.Equal(427, tables.GetProperty("bgms").GetArrayLength(), "bulk BGM");
        Test.Equal(76, tables.GetProperty("transitions").GetArrayLength(), "bulk transitions");
        var t = Call("t", "lookupTransition", new { idToken = "350225828" });
        Test.Equal("Found", Str(t, "status"), "transition");
        Test.Equal("HorSwipe_M_Out", Str(t, "coverType"), "cover");
        Test.Equal("HorSwipe_M_In", Str(t, "revealType"), "reveal");
        Test.Equal(1f, t.GetProperty("coverSeconds").GetSingle(), "cover timing");
        Test.Equal(1f, t.GetProperty("revealSeconds").GetSingle(), "reveal timing");
        var overlap = Call("t", "lookupOfficialTransition", new { idToken = "375948222" });
        Test.Equal("Found", Str(overlap, "status"), "overlap lookup");
        Test.Equal("None", Str(overlap, "failedPhase"), "overlap phase");
        Test.Equal("bgoverlap", Str(overlap, "coverType"), "overlap cover");
        Test.Equal("bgoverlap", Str(overlap, "revealType"), "overlap reveal");
        Test.Equal(.2f, overlap.GetProperty("coverSeconds").GetSingle(), "overlap cover seconds");
        Test.Equal(.001f, overlap.GetProperty("revealSeconds").GetSingle(), "overlap reveal seconds");
        Test.Equal("UnknownId", Str(Call("t", "lookupTransition", new { idToken = "0350225828" }), "status"), "leading zero");
        Test.Require(Call("t", "lookupTransition", new { type = "UI_FX_swipem_out" }).GetProperty("supported").GetBoolean(), "alias");
        foreach (var id in new[] { 21, 10001, 999999 })
        {
            var music = Call("b", "lookupOfficialBgm", new { id });
            Test.Equal(id != 999999, music.GetProperty("found").GetBoolean(), "BGM found");
            if (id == 999999) continue;
            var row = music.GetProperty("row");
            Test.Equal(id, Int(row, "Id"), "BGM ID");
            Test.Equal(7, row.EnumerateObject().Count(), "BGM fields");
            Test.Equal("Audio/BGM/Theme_21", Str(row, "Path"), "shared BGM path");
            Test.Require(row.TryGetProperty("LoopTranstionTime", out _), "official spelling");
        }
        Test.Equal(-32601, Int(Call("x", "unknown", new {}, "error"), "code"), "unknown method");
        Test.Equal(-32602, Int(Call("x", "lookupTransition", new { idToken = "３" }, "error"), "code"), "invalid token");
        input.Write([.. Frame("{"), .. Frame("""{"jsonrpc":"2.0","method":"initialize"}"""),
            .. Request("doc", "diagnostics", new { document = new { docId = "scene", revision = 8, text = source } })]);
        input.Flush();
        Test.Equal(-32700, Int(Next().GetProperty("error"), "code"), "recoverable JSON parse error");
        var doc = Reply("doc");
        Test.Equal("scene", Str(doc, "docId"), "document identity");
        Test.Equal(8, Int(doc, "revision"), "document revision");

        var bgm = JsonNode.Parse(File.ReadAllBytes(c.BgmTablePath!))!;
        var rows = bgm["entries"]!.AsArray();
        var first = rows[0]!.DeepClone(); rows.RemoveAt(0); rows.Add(first);
        var bgmPath = Path.Combine(temp, "bgm.json");
        File.WriteAllText(bgmPath, bgm.ToJsonString());
        var same = Call("r", "reload", new { bgmTablePath = bgmPath });
        Test.Require(!same.GetProperty("changed").GetBoolean(), "row order changed ID");
        first["Volume"] = 0.375f;
        File.WriteAllText(bgmPath, bgm.ToJsonString());
        var changed = Call("r", "reload", new { expected = new { profileId = profile, snapshotId = snapshot } });
        var next = Str(changed, "newSnapshotId");
        Test.Require(next != snapshot, "BGM edit did not change ID");
        Test.Equal(profile, Str(changed, "newProfileId"), "BGM-only profile");
        Change(profile, next);
        var tr = JsonNode.Parse(File.ReadAllBytes(c.TransitionTablePath!))!;
        tr["Entries"]![0]!["TransitionOutResource"] = "Effect/UI/BGFX/UI_FX_HorSwipe_M_Out";
        var trPath = Path.Combine(temp, "transitions.json");
        File.WriteAllText(trPath, tr.ToJsonString());
        var newer = Call("r", "reload", new { transitionTablePath = trPath });
        var newProfile = Str(newer, "newProfileId");
        Test.Require(newProfile != profile, "transition edit did not change ID");
        Test.Equal(next, Str(newer, "newSnapshotId"), "transition-only snapshot");
        Change(newProfile, next);

        first.AsObject().Remove("LoopTranstionTime");
        File.WriteAllText(bgmPath, bgm.ToJsonString());
        var error = Call("r", "reload", new { transitionTablePath = c.TransitionTablePath }, "error");
        Test.Equal(-32003, Int(error, "code"), "bad reload");
        Test.Equal(newProfile, Str(error.GetProperty("data"), "profileId"), "rollback profile");
        Test.Equal(next, Str(error.GetProperty("data"), "snapshotId"), "rollback snapshot");
        var retained = Call("b", "lookupBgm", new { id = 1 });
        Test.Equal(0.375f, retained.GetProperty("row").GetProperty("Volume").GetSingle(), "retained row");
        Test.Equal(newProfile, Str(retained, "profileId"), "retained generation");
        Test.Equal(-32001, Int(Call("r", "reload", new { expected = new { profileId = profile, snapshotId = snapshot } }, "error"), "code"), "stale reload");
        var restored = Call("r", "reload", new { bgmTablePath = c.BgmTablePath, transitionTablePath = c.TransitionTablePath });
        Test.Equal(snapshot, Str(restored, "newSnapshotId"), "restored snapshot");
        Change(profile, snapshot);

        // AS-P3-03: truncated ASB passed to i18nDiff must map to -32602 Invalid Params.
        var truncatedB64 = Convert.ToBase64String([0x41, 0x53, 0x42, 0x00, 0x01]);
        Test.Equal(-32602, Int(Call("d", "i18nDiff", new { oldBase64 = truncatedB64, newBase64 = truncatedB64 }, "error"), "code"),
            "truncated ASB i18nDiff code");

        // AS-P3-03: batch requests after shutdown must not execute and must return -32600.
        input.Write(Frame("""[{"jsonrpc":"2.0","id":"bye","method":"shutdown","params":{}},{"jsonrpc":"2.0","id":"after","method":"listTables","params":{}}]"""));
        input.Flush();
        var batchReply = Next();
        Test.Equal(JsonValueKind.Array, batchReply.ValueKind, "shutdown batch array");
        Test.Equal(2, batchReply.GetArrayLength(), "shutdown batch length");
        Test.Equal(JsonValueKind.Null, batchReply[0].GetProperty("result").ValueKind, "shutdown");
        Test.Equal(-32600, Int(batchReply[1].GetProperty("error"), "code"), "post-shutdown batch rejected");
        Test.Equal(-1, output.ReadByte(), "trailing protocol bytes");
    }
}
