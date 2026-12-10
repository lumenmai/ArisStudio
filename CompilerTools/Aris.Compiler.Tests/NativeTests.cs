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
        foreach (var arg in new[] { "--server", "--data-root", config.DataRoot!, "--transition-table",
                     config.TransitionTablePath, "--bgm-table", config.BgmTablePath }) info.ArgumentList.Add(arg);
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
        }
        finally { temp.Delete(true); }
        Console.WriteLine("Native RPC passed: split UTF-8 and merged frames, diagnostics, table lookups, reload, rollback, notifications and shutdown.");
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
        Test.Equal("P2", Str(init, "phase"), "sidecar phase");
        Test.Equal(76, Int(init, "transitionCount"), "transition count");
        Test.Equal(427, Int(init, "bgmCount"), "BGM count");
        var profile = Str(init, "profileId");
        var snapshot = Str(init, "snapshotId");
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
        var fail = Call("t", "lookupOfficialTransition", new { idToken = "375948222" });
        Test.Equal("BackgroundOverlap", Str(fail, "status"), "transition failure");
        Test.Equal("Out", Str(fail, "failedPhase"), "first failed phase");
        Test.Equal("bgoverlap", Str(fail, "failedType"), "failed type");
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
        Test.Equal(-32601, Int(Call("x", "parse", new {}, "error"), "code"), "future method");
        Test.Equal(-32602, Int(Call("x", "lookupTransition", new { idToken = "３" }, "error"), "code"), "invalid token");
        input.Write([.. Frame("{"), .. Frame("""{"jsonrpc":"2.0","method":"initialize"}"""),
            .. Request("doc", "diagnostics", new { document = new { docId = "scene", revision = 8, text = source } })]);
        input.Flush();
        Test.Equal(-32700, Int(Next().GetProperty("error"), "code"), "recoverable JSON parse error");
        var doc = Reply("doc");
        Test.Equal("scene", Str(doc, "docId"), "document identity");
        Test.Equal(8, Int(doc, "revision"), "document revision");

        var bgm = JsonNode.Parse(File.ReadAllBytes(c.BgmTablePath))!;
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
        var tr = JsonNode.Parse(File.ReadAllBytes(c.TransitionTablePath))!;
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
        Test.Equal(JsonValueKind.Null, Call("bye", "shutdown", new {}).ValueKind, "shutdown");
        Test.Equal(-1, output.ReadByte(), "trailing protocol bytes");
    }
}
