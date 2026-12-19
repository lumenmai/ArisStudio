using System.Text;
using Aris.Compiler.Cli;
using ArisStudio;

namespace Aris.Compiler.Tests;

internal static class InteractionTests
{
    internal static void Run(Generation g)
    {
        ScriptPreprocessResult Compile(string source) => ScriptPreprocessorCore.ProcessDetailed(
            CompilerService.Split(source, "normal"), g.Capabilities, g.Catalog, g.Resolver);
        var hide = Compile("""
            load spr aris aris_spr
            load end
            s aris al f3
            beat:
              hide aris@f3
            end beat
            aris(pos=f2): "Back"
            """);
        Test.Require(hide.Diagnostics.Count == 0, string.Join("\n", hide.Diagnostics));
        Test.Require(hide.ExpandedLines.Contains("s aris hide"), "hide strips the slot inside a beat");
        Test.Require(hide.ExpandedLines.Contains("spr show aris f2"), "hidden sprite re-enters on positioned dialogue");

        const string source = """
            beat:
              text lang ja
              touch -361 203 300 300.9
            end beat
            touch 361 203 300 300
            target back
            question aris "What `now`?":
              [2] "Second" -> back
              [3] "Third":
                jump back
              [1] "First" -> back
            end question
            question "Again?":
              - "Default"
              [-9223372036854775808] "Minimum" -> back
              [9223372036854775807] "Maximum" -> back
            end question
            """;
        var result = Compile(source);
        Test.Require(result.Diagnostics.Count == 0, string.Join("\n", result.Diagnostics));
        Test.Equal(ScenarioAdvanceOwner.Touch, result.ScenarioLines[0].Owner, "touch beat");
        Test.Equal(2, result.ScenarioLines[0].End, "touch shares stage cues");
        var questions = result.ExpandedLines.Where(s => s.StartsWith("question ")).ToArray();
        Test.Require(CompiledQuestion.TryRead(questions[0], out var first) && first.Id == 7 && first.Character == "aris" &&
            first.Answers.Select(a => a.GroupId).SequenceEqual(new long[] { 2, 3, 1 }) &&
            first.Answers.Select(a => a.Target).SequenceEqual(new[] { "back", "__question_7_opt_9", "back" }), "ordered group targets");
        Test.Require(CompiledQuestion.TryRead(questions[1], out var second) && second.Id == 13 && second.Character.Length == 0 &&
            second.Answers.Select(a => a.GroupId).SequenceEqual(new[] { 1L, long.MinValue, long.MaxValue }), "signed groups");
        int q = result.ExpandedLines.IndexOf(questions[0]);
        Test.Equal("jump __question_7_end", result.ExpandedLines[q + 1], "ordinary successor bypasses inline body");
        Test.Equal(ScenarioAdvanceOwner.Question, result.ScenarioLines[q].Owner, "question owns revisit");
        var doc = AsbBinaryCodec.Read(AsbBinaryCodec.Write(Encoding.UTF8.GetBytes(source), g.Ids.ProfileId, g.Ids.SnapshotId, result));
        Test.Require(doc.Script.ScenarioLines.SequenceEqual(result.ScenarioLines) &&
            doc.Script.ExpandedLines.SequenceEqual(result.ExpandedLines), "compiled touch/question round trip");
        Test.Equal(8, doc.Strings.Count, "only titles and answers enter STRT");
        var pack = AsstStringTableCodec.Export(doc, "en");
        ulong Id(string s) => AsbText.Id(AsbText.Canonical(s));
        pack.Entries[Id("What `now`?")] = "New title";
        pack.Entries[Id("Second")] = "A `literal`";
        pack.Entries.Remove(Id("Third"));
        var translated = AsstStringTableCodec.Apply(doc, AsstStringTableCodec.Read(AsstStringTableCodec.Write(pack)));
        Test.Require(translated.Fields[q].SequenceEqual(new[] { "New title", "A `literal`", "Third", "First" }), "atomic title, options and fallback");
        Test.Equal(Id("Third"), translated.MissingIds.Single().Id, "missing option key");
        var mixed = "\uFEFF" + source.Replace("\r\n","\n").Replace("end beat\n","end beat\r\n") + "\r";
        var tree = ScriptCstDocument.Parse(mixed);
        Test.Equal(mixed, tree.ToOriginalText(), "BOM and mixed EOL roundtrip");
        Test.Equal(CstNodeKind.Touch, tree.Nodes[1].Kind, "touch CST");
        var block = tree.Nodes.First(n => n.Kind == CstNodeKind.QuestionBlock);
        Test.Require(block.Children.Take(3).Select(n => n.GroupId).SequenceEqual(new long?[] { 2, 3, 1 }), "ordered CST");
        var option = block.Children[0];
        var edit = ScriptNodeEditor.ComputeNodeEdit(mixed, option.ContentSpan, option.Kind, "[5] \"New\" -> back");
        Test.Equal(NodeEditStatus.Ok, edit.Status, "surgical option edit");
        Test.Equal(mixed.Replace("[2] \"Second\" -> back", "[5] \"New\" -> back"), edit.UpdatedText, "UTF-16 span");
        string formatted = ScriptFormatter.Format(mixed);
        Test.Equal(formatted, ScriptFormatter.Format(formatted), "question format idempotence");
        var empty = Compile("question \"Empty?\":\nend question");
        Test.Require(empty.Diagnostics.Count == 0 && CompiledQuestion.TryRead(empty.ExpandedLines.Single(), out var emptyQuestion) &&
            emptyQuestion.Answers.Count == 0, "empty question preserves the ordinary successor");
        var legacy = Compile("touch 0 0 1 1");
        legacy.ExpandedLines[0] = "touch 0 NaN 1 1";
        var malformed = AsbBinaryCodec.Write([], g.Ids.ProfileId, g.Ids.SnapshotId, legacy);
        try
        {
            AsbBinaryCodec.Read(malformed);
            throw new Exception("Legacy invalid touch would block the row.");
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("Source line 1")) { }
        foreach (string bad in new[] { "touch 1 2 3", "touch nan 0 2 2", "touch 0 0 Infinity 1", "touch 0 0 2 3 4" })
            Test.Require(Compile("beat:\n" + bad + "\nend beat").Diagnostics.Single().Contains("L2"), bad);
        foreach (var bad in new[] { "touch 0 0 1 1\nnext", "touch 0 0 1 1\nquestion \"Q\":\nend question" })
            Test.Require(Compile("beat:\n" + bad + "\nend beat").Diagnostics.Any(d => d.Contains("conflicts")), "single owner");
        foreach (var bad in new[] { "[9223372036854775808] \"X\"", "[2] \"X\"\n[2] \"Y\"", "[3] \"X\" ->", "bad" })
            Test.Require(Compile("question \"Q\":\n" + bad + "\nend question").Diagnostics.Count > 0, bad);
        var nested = Compile("beat:\ntext lang ja\nquestion \"Q\":\n- \"A\":\nchoice:\n- \"B\"\nwait 1\nend choice\nend question\nend beat");
        Test.Require(nested.Diagnostics.Count == 0 && nested.ScenarioLines[0].Owner == ScenarioAdvanceOwner.Question &&
            nested.ScenarioLines[0].End == 2 && nested.ExpandedLines.Any(s => s.StartsWith("button ")), "nested inline branch outside beat");

        // Regression tests for BOM first-line, amb load, end clear branch join, missing question/loop targets, reserved beat/delayed choice, and nesting depth guard.
        var bomChar = Compile("\uFEFFchar aris \"爱丽丝\" \"游戏开发部\" spr=aris_spr\nload end\nshow aris@f3\naris: \"hi\"");
        Test.Require(!bomChar.DiagnosticDetails.Any(d => d.Code == "UnknownCharacter"), "UTF-8 BOM first-line char should register");
        var bomBeat = Compile("\uFEFFbeat:\n  wait 1\nend beat");
        Test.Equal(0, bomBeat.Diagnostics.Count, "UTF-8 BOM first-line beat should parse cleanly");

        var ambLoad = Compile("amb load rain rain_loop.ogg\namb play rain");
        Test.Require(ambLoad.ExpandedLines.Contains("amb load rain rain_loop.ogg"), "amb load must stay intact");
        Test.Require(!ambLoad.ExpandedLines.Any(s => s.StartsWith("amb play load ", StringComparison.OrdinalIgnoreCase)), "amb load must not rewrite to amb play load");
        Test.Require(!ambLoad.ImplicitPreloadCommands.Any(s => s.Contains("load.ogg", StringComparison.OrdinalIgnoreCase)), "amb load must not emit bogus load.ogg");

        var endClearChoice = Compile("choice:\n- \"A\"\n  end clear\n- \"B\"\n  \"B text\"\nend choice");
        int endClearIdx = endClearChoice.ExpandedLines.IndexOf("end clear");
        Test.Require(endClearIdx >= 0 && endClearIdx + 1 < endClearChoice.ExpandedLines.Count &&
            endClearChoice.ExpandedLines[endClearIdx + 1].StartsWith("jump __choice_", StringComparison.OrdinalIgnoreCase),
            "choice branch ending with end clear must still emit join jump");

        var endClearQuestion = Compile("question \"Q\":\n- \"A\":\n  end clear\n- \"B\":\n  \"B text\"\nend question");
        int qEndClearIdx = endClearQuestion.ExpandedLines.IndexOf("end clear");
        Test.Require(qEndClearIdx >= 0 && qEndClearIdx + 1 < endClearQuestion.ExpandedLines.Count &&
            endClearQuestion.ExpandedLines[qEndClearIdx + 1].StartsWith("jump __question_", StringComparison.OrdinalIgnoreCase),
            "question branch ending with end clear must still emit join jump");

        var missingQ = Compile("question \"Q\":\n[1] \"A\" -> no_such_target\nend question");
        Test.Require(missingQ.DiagnosticDetails.Any(d => d.Code == "MissingTarget" && d.Key == "no_such_target" && d.SourceLine == 2),
            "question missing target warning should report exact option source line");
        var missingLoop = Compile("loop no_such_loop");
        Test.Require(missingLoop.DiagnosticDetails.Any(d => d.Code == "MissingTarget" && d.Key == "no_such_loop"), "loop missing target warning");
        var validBookmarkLoop = Compile("bookmark bm1\nloop bm1");
        Test.Require(!validBookmarkLoop.DiagnosticDetails.Any(d => d.Code == "MissingTarget"), "loop to bookmark must be valid");

        var beatChoiceHl = Compile("beat:\n  choice(highlight=1):\nend beat");
        Test.Require(beatChoiceHl.DiagnosticDetails.Any(d => d.Severity == "Error" && d.Code == "ReservedBeatCommand"), "beat choice(highlight=1) must error");
        var delayedChoice = Compile("at 0.5 choice:");
        Test.Require(delayedChoice.DiagnosticDetails.Any(d => d.Severity == "Error" && d.Code == "ForbiddenDelayedCommand"), "delayed choice must error");
        var beatAmbLoad = Compile("beat:\n  amb load rain rain.ogg\nend beat");
        Test.Require(beatAmbLoad.DiagnosticDetails.Any(d => d.Severity == "Error" && d.Code == "ReservedBeatCommand"), "beat amb load must error");
        var delayedAmbLoad = Compile("at 0.5 ambience load rain rain.ogg");
        Test.Require(delayedAmbLoad.DiagnosticDetails.Any(d => d.Severity == "Error" && d.Code == "ForbiddenDelayedCommand"), "delayed ambience load must error");

        var ambienceForward = Compile("amb play rain\nambience load rain rain_heavy.ogg");
        Test.Require(!ambienceForward.ImplicitPreloadCommands.Any(s => s.Contains("rain.ogg", StringComparison.OrdinalIgnoreCase)),
            "ambience load forward declaration must suppress implicit amb preload");

        var beatQuestionLoad = Compile("beat:\n  question \"Choose\":\n    - [1] \"Enter\"\n      load spr aris aris_spr\n      aris(01, Heart, pos=f3): \"Hello!\"\n      spr show aris f3\n  end question\nend beat");
        Test.Require(!beatQuestionLoad.DiagnosticDetails.Any(d => d.Code == "UnknownCharacter"),
            "explicit load inside beat > question branch must register");
        Test.Require(beatQuestionLoad.ExpandedLines.Any(s => s.StartsWith("th aris ", StringComparison.OrdinalIgnoreCase)),
            "dialogue inside beat > question branch with explicit load must preserve spr highlight");

        // ScriptFormatter: indent cap prevents O(N^2) blowup & BOM first line strips leading spaces on block openers.
        var bomFormatted = ScriptFormatter.Format("\uFEFF  beat:\n  wait 1\n  end beat\n");
        Test.Equal("\uFEFFbeat:\n  wait 1\nend beat\n", bomFormatted, "BOM first-line block opener formatting");
        var deepBeats = string.Concat(Enumerable.Repeat("beat:\n", 5000));
        var formattedDeep = ScriptFormatter.Format(deepBeats);
        Test.Require(formattedDeep.Length < 3_000_000, "deep unclosed beat formatting must stay bounded");

        // AsbText linear regex check (no quadratic backtracking on spaces after <br).
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _ = AsbText.Canonical("<br" + new string(' ', 25000) + "!");
        sw.Stop();
        Test.Require(sw.ElapsedMilliseconds < 200, $"AsbText <br regex took too long: {sw.ElapsedMilliseconds}ms");

        // Blank workspace without Data/ must scan cleanly (and still pick up Extra/).
        var blankWs = Directory.CreateTempSubdirectory("aris-blank-ws-");
        try
        {
            var extraBg = Directory.CreateDirectory(Path.Combine(blankWs.FullName, "Extra", "Image", "Background"));
            File.WriteAllBytes(Path.Combine(extraBg.FullName, "custom_room.jpg"), []);
            var scanned = MediaDirectory.Scan(Path.Combine(blankWs.FullName, "Data"), null);
            Test.Require(scanned[AssetFolder.Background].Contains("Extra/Image/Background/custom_room.jpg"),
                "blank workspace without Data/ should still scan Extra/");
        }
        finally { blankWs.Delete(true); }

        var deepSb = new System.Text.StringBuilder();
        for (int d = 0; d < 260; d++) deepSb.Append("choice:\n- \"x\"\n");
        deepSb.Append("\"leaf\"\n");
        for (int d = 0; d < 260; d++) deepSb.Append("end choice\n");
        var deepRes = Compile(deepSb.ToString());
        Test.Require(deepRes.DiagnosticDetails.Any(d => d.Severity == "Error" && d.Code == "NestingDepthExceeded"), "excessive choice nesting must fail gracefully");

        Console.WriteLine("Touch/question tests passed: finite geometry, arbitration, 2/3/1, Int64, revisit targets, nested branches, CST edits, ASB and translated fields.");
    }
}
