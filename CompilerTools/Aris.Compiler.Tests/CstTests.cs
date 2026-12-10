using Aris.Compiler.Cli;
using ArisStudio;

namespace Aris.Compiler.Tests;

internal static class CstTests
{
    internal static void Corpus(string text, string label, Generation generation)
    {
        var tree = ScriptCstDocument.Parse(text);
        Test.Equal(text, tree.ToOriginalText(), label + " CST round trip");
        int cursor = 0;
        foreach (var root in tree.Nodes)
        {
            Test.Equal(cursor, root.FullSpan.Start, label + " contiguous roots");
            Verify(root);
            cursor = root.FullSpan.End;
        }
        Test.Equal(text.Length, cursor, label + " full coverage");
        string formatted = ScriptFormatter.Format(text);
        Test.Equal(formatted, ScriptFormatter.Format(formatted), label + " formatter idempotence");
        foreach (var mode in new[] { "normal", "hotPreview" })
        {
            var before = Process(text);
            var after = Process(formatted);
            Test.Require(before.ImplicitPreloadCommands.SequenceEqual(after.ImplicitPreloadCommands), label + " preloads");
            // Blank lines have no runtime command. Comments and generated labels are
            // included, so removal of a comment or a change in branching also fails.
            Test.Require(before.ExpandedLines.Where(s => s.Length > 0).SequenceEqual(after.ExpandedLines.Where(s => s.Length > 0)),
                label + " executable lines and comments (" + mode + ")");
            ScriptPreprocessResult Process(string s) => ScriptPreprocessorCore.ProcessDetailed(CompilerService.Split(s, mode),
                generation.Capabilities, generation.Catalog, generation.Resolver);
        }

        void Verify(ScriptCstNode node)
        {
            var f = node.FullSpan;
            var c = node.ContentSpan;
            Test.Equal(text[f.Start..f.End], node.RawText, label + " raw");
            Test.Require(f.Start <= c.Start && c.End <= f.End, label + " contained content");
            int end = f.Start;
            foreach (var child in node.Children)
            {
                Test.Require(child.FullSpan.Start > f.Start && child.FullSpan.Start >= end && child.FullSpan.End <= f.End,
                    label + " child boundaries");
                Verify(child);
                end = child.FullSpan.End;
            }
        }
    }

    internal static void Edges()
    {
        const string dialogue = "アリス: \"中😀文[wa:20][ruby=よみ]字[/ruby]#n\"";
        const string body = "choice(highlight=1):\r\n- \"あ\"\nbeat:\r" + dialogue + " \t\r\nend beat\nendchoice";
        var tree = ScriptCstDocument.Parse(body);
        var choice = tree.Nodes.Single();
        var option = choice.Children[0];
        var beat = option.Children.Single();
        var speech = beat.Children[0];
        Test.Equal(CstNodeKind.ChoiceBlock, choice.Kind, "choice");
        Test.Equal(CstNodeKind.ChoiceOption, option.Kind, "choice option");
        Test.Equal(CstNodeKind.BeatBlock, beat.Kind, "beat");
        Test.Equal(CstNodeKind.Dialogue, speech.Kind, "speech");
        Test.Equal(CstNodeKind.EndMarker, beat.Children[1].Kind, "end beat");
        Test.Equal(3, beat.StartLine, "block start");
        Test.Equal(5, beat.EndLine, "block end");
        Test.Equal(6, choice.EndLine, "choice end");
        Test.Equal("Mixed", tree.LineEnding, "EOL summary");
        Test.Equal("choice(highlight=1):\r\n  - \"あ\"\n    beat:\r      " + dialogue +
            "\r\n    end beat\nendchoice", ScriptFormatter.Format(body), "nested formatter");

        string flank = string.Concat(Enumerable.Range(0, 100).Select(i => $"\t// 注釈😀 {i}\t\r\n\r\n"));
        string prefix = "\uFEFF" + flank + "beat:\r\n\t ";
        string suffix = " \t\rend beat\n" + flank;
        var text = prefix + dialogue + suffix;
        var span = new TextSpan(prefix.Length, dialogue.Length);
        string replacement = "アリス: \"一起行こう😀\"";
        var edit = ScriptNodeEditor.ComputeNodeEdit(text, span, CstNodeKind.Dialogue, replacement);
        Test.Equal(NodeEditStatus.Ok, edit.Status, "edit");
        Test.Equal(prefix + replacement + suffix, edit.UpdatedText, "surrounding trivia");
        Test.Equal(prefix.Length, edit.Edit!.Value.Start, "UTF-16 edit start");
        Test.Equal(dialogue.Length, edit.Edit.Value.Length, "UTF-16 edit length");
        Test.Equal(replacement, edit.Edit.Value.NewText, "edit value");
        Reject(text, new TextSpan(span.Start + 1, span.Length), CstNodeKind.Dialogue, replacement, NodeEditStatus.SpanMismatch);
        Reject(text, span, CstNodeKind.Comment, replacement, NodeEditStatus.KindMismatch);
        Reject(text, span, CstNodeKind.Dialogue, "wait 2", NodeEditStatus.InvalidReplacement);
        Reject(text, span, CstNodeKind.Dialogue, "アリス: \"未閉合", NodeEditStatus.InvalidReplacement);
        foreach (var newline in new[] { "\n", "\r", "\r\n" })
            Reject(text, span, CstNodeKind.Dialogue, dialogue + newline + "//", NodeEditStatus.InvalidReplacement);
        Reject(body, choice.ContentSpan, choice.Kind, body.Replace("end beat", "endchoice"), NodeEditStatus.InvalidReplacement);
        Reject("//😀\r\n", new TextSpan(3, 1), CstNodeKind.Comment, "x", NodeEditStatus.SpanMismatch);
        Reject("//😀\r\n", new TextSpan(5, 0), CstNodeKind.Blank, "x", NodeEditStatus.SpanMismatch);

        foreach (var source in new[] { "", "\uFEFF", "\n\n\r", "\r \n\n", "  \t", "\uFEFF\r\n\t// 中😀\r",
                     body, "beat:\r\n\t// 未閉合", "choice:\n- \"選択肢\"\nbeat:\r\nstm \"入力中", "bgm 00021", "\ud800" })
        {
            Test.Equal(source, ScriptCstDocument.Parse(source).ToOriginalText(), "edge round trip");
            var formatted = ScriptFormatter.Format(source);
            Test.Equal(formatted, ScriptFormatter.Format(formatted), "edge idempotence");
        }
        Test.Equal("\uFEFF// 音楽\r\n\r\nbgm 00021", ScriptFormatter.Format("\uFEFF// 音楽  \r\n\r\n \r\nbgm 00021\t"),
            "BOM, blank grouping, comment, leading zero and EOF");
        Test.Equal("beat:\n  stm \"入力中  ", ScriptFormatter.Format("beat:\n\tstm \"入力中  "), "unfinished literal text");
        var partial = ScriptCstDocument.Parse("choice:\r\n- \"次\"\nbeat:\r\n\tstm \"中").Nodes.Single();
        Test.Equal(4, partial.EndLine, "unfinished choice");
        Test.Equal(4, partial.Children.Single().Children.Single().EndLine, "unfinished beat");
        Console.WriteLine("CST edge cases, nested mixed EOL formatter and UTF-16 verified edits passed.");
    }

    private static void Reject(string text, TextSpan span, CstNodeKind kind, string replacement, NodeEditStatus expected)
    {
        var result = ScriptNodeEditor.ComputeNodeEdit(text, span, kind, replacement);
        Test.Equal(expected, result.Status, "edit rejection");
        Test.Require(result.Edit is null && result.UpdatedText is null, "conflict exposed an edit");
    }
}
