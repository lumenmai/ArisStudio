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
        Console.WriteLine("Touch/question tests passed: finite geometry, arbitration, 2/3/1, Int64, revisit targets, nested branches, CST edits, ASB and translated fields.");
    }
}
