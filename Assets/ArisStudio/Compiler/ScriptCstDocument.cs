using System;
using System.Collections.Generic;
using System.Text;
using ArisStudio;

namespace Aris.Compiler
{
    /// <summary>A zero-based, half-open interval in UTF-16 code units.</summary>
    public readonly struct TextSpan
    {
        public int Start { get; }
        public int Length { get; }
        public int End => Start + Length;

        public TextSpan(int start, int length)
        {
            if (start < 0 || length < 0 || length > int.MaxValue - start)
                throw new ArgumentOutOfRangeException();
            Start = start;
            Length = length;
        }

        internal static TextSpan Between(int start, int end) => new TextSpan(start, end - start);
    }

    public enum CstNodeKind
    {
        Blank, Comment, Load, CharDecl, Dialogue, Narrator, Subtitle, Audio, Transition,
        TextSetting, Flow, BeatBlock, ChoiceBlock, ChoiceOption, EndMarker, Command, Touch, QuestionBlock, QuestionOption
    }

    public sealed class ScriptCstNode
    {
        private readonly string source;
        private List<ScriptCstNode> children;
        public CstNodeKind Kind { get; }
        public long? GroupId { get; internal set; }
        internal int OptionCount { get; set; }
        public TextSpan FullSpan { get; private set; }
        public TextSpan ContentSpan { get; private set; }
        public int StartLine { get; }
        public int EndLine { get; private set; }
        // Columns refer to ContentSpan, are one-based and end-exclusive.
        public int StartColumn { get; }
        public int EndColumn { get; private set; }
        public string RawText => source.Substring(FullSpan.Start, FullSpan.Length);
        public IReadOnlyList<ScriptCstNode> Children { get; private set; } = Array.Empty<ScriptCstNode>();

        // A container owns its opening line. Subsequent physical lines are its descendants.
        internal TextSpan LineBody { get; }
        internal TextSpan LineEnding { get; }
        internal int IndentLevel { get; }
        internal bool HasUnclosedQuote { get; }
        internal ScriptCstNode(CstNodeKind kind, string source, int line, int depth, TextSpan full,
            TextSpan content, TextSpan ending, bool hasUnclosedQuote)
        {
            this.source = source;
            Kind = kind;
            FullSpan = full;
            LineBody = ContentSpan = content;
            LineEnding = ending;
            StartLine = EndLine = line;
            StartColumn = content.Start - full.Start + 1;
            EndColumn = content.End - full.Start + 1;
            IndentLevel = depth;
            HasUnclosedQuote = hasUnclosedQuote;
        }

        internal void Add(ScriptCstNode child)
        {
            if (children == null)
            {
                children = new List<ScriptCstNode>();
                Children = children.AsReadOnly();
            }
            children.Add(child);
        }

        internal void Finish()
        {
            if (children == null) return;
            var last = children[children.Count - 1];
            FullSpan = TextSpan.Between(FullSpan.Start, last.FullSpan.End);
            ContentSpan = TextSpan.Between(ContentSpan.Start, last.ContentSpan.End);
            EndLine = last.EndLine;
            EndColumn = last.EndColumn;
        }
    }

    public sealed class ScriptCstDocument
    {
        public IReadOnlyList<ScriptCstNode> Nodes { get; }
        public bool HasBom { get; }
        public string LineEnding { get; }
        internal IReadOnlyList<ScriptCstNode> Lines { get; }

        private ScriptCstDocument(string source)
        {
            var roots = new List<ScriptCstNode>();
            var lines = new List<ScriptCstNode>();
            var parents = new Stack<ScriptCstNode>();
            string endings = "None";
            HasBom = source.Length > 0 && source[0] == '\uFEFF';

            for (int start = 0; start < source.Length;)
            {
                int eol = start;
                while (eol < source.Length && source[eol] != '\r' && source[eol] != '\n') eol++;
                int end = eol;
                if (end < source.Length)
                {
                    char first = source[end++];
                    if (first == '\r' && end < source.Length && source[end] == '\n') end++;
                    string style = end - eol == 2 ? "CRLF" : first == '\r' ? "CR" : "LF";
                    endings = endings == "None" || endings == style ? style : "Mixed";
                }

                int left = start == 0 && HasBom ? 1 : start;
                int right = eol;
                while (left < right && char.IsWhiteSpace(source[left])) left++;
                while (right > left && char.IsWhiteSpace(source[right - 1])) right--;
                string body = source.Substring(left, right - left);
                var kind = Classify(body);
                bool unclosed = kind != CstNodeKind.Comment && (body.IndexOf('"') >= 0 || body.IndexOf('`') >= 0) &&
                    ScriptPreprocessorCore.HasUnclosedQuote(body);
                if (unclosed) right = eol; // Spaces at the end of an unfinished literal are still text.
                bool option = ScriptPreprocessorCore.IsChoiceOptionHeader(body);
                bool endChoice = ScriptPreprocessorCore.IsEndChoiceLine(body);
                if ((option || endChoice) && parents.Count > 0 && parents.Peek().Kind == CstNodeKind.ChoiceOption)
                    parents.Pop().Finish();
                bool questionOption = ScriptPreprocessorCore.IsQuestionOptionHeader(body);
                bool endQuestion = ScriptPreprocessorCore.IsEndQuestion(body);
                if ((questionOption || endQuestion) && parents.Count > 0 && parents.Peek().Kind == CstNodeKind.QuestionOption)
                    parents.Pop().Finish();
                var parent = parents.Count == 0 ? null : parents.Peek();
                if (option && parent?.Kind == CstNodeKind.ChoiceBlock) kind = CstNodeKind.ChoiceOption;
                if (questionOption && parent?.Kind == CstNodeKind.QuestionBlock) kind = CstNodeKind.QuestionOption;
                bool close = (endQuestion && parent?.Kind == CstNodeKind.QuestionBlock) || (endChoice && parent?.Kind == CstNodeKind.ChoiceBlock) ||
                    (ScriptPreprocessorCore.IsEndBeat(body) && parent?.Kind == CstNodeKind.BeatBlock);

                var node = new ScriptCstNode(kind, source, lines.Count + 1, parents.Count - (close ? 1 : 0),
                    TextSpan.Between(start, end), TextSpan.Between(left, right), TextSpan.Between(eol, end), unclosed);
                if (kind == CstNodeKind.QuestionOption)
                    node.GroupId = ScriptPreprocessorCore.QuestionGroup(body, ++parent.OptionCount);
                if (parent == null) roots.Add(node);
                else parent.Add(node);
                lines.Add(node);
                if (close) parents.Pop().Finish();
                else if (kind == CstNodeKind.QuestionBlock || kind == CstNodeKind.QuestionOption || kind == CstNodeKind.BeatBlock || kind == CstNodeKind.ChoiceBlock || kind == CstNodeKind.ChoiceOption)
                    parents.Push(node);
                start = end;
            }
            while (parents.Count > 0) parents.Pop().Finish();
            Nodes = roots.AsReadOnly();
            Lines = lines.AsReadOnly();
            LineEnding = endings;
        }

        public static ScriptCstDocument Parse(string sourceText) =>
            new ScriptCstDocument(sourceText ?? throw new ArgumentNullException(nameof(sourceText)));

        public string ToOriginalText()
        {
            var text = new StringBuilder();
            foreach (var node in Nodes) text.Append(node.RawText);
            return text.ToString();
        }

        private static CstNodeKind Classify(string body)
        {
            if (body.Length == 0) return CstNodeKind.Blank;
            if (body.StartsWith("//", StringComparison.Ordinal)) return CstNodeKind.Comment;
            if (body.Equals("beat:", StringComparison.OrdinalIgnoreCase)) return CstNodeKind.BeatBlock;
            if (ScriptPreprocessorCore.IsQuestionOpener(body)) return CstNodeKind.QuestionBlock;
            if (ScriptPreprocessorCore.IsEndQuestion(body)) return CstNodeKind.EndMarker;
            if (ScriptPreprocessorCore.TryParseChoiceOpener(body, out _, out _)) return CstNodeKind.ChoiceBlock;
            if (ScriptPreprocessorCore.IsEndBeat(body) || ScriptPreprocessorCore.IsEndChoiceLine(body))
                return CstNodeKind.EndMarker;
            if (body[0] == '"') return CstNodeKind.Narrator;
            if (ScriptPreprocessorCore.TryParseColonDialogue(body, out var speaker, out _))
                return speaker == "_" || speaker == "-" || speaker.Equals("narrator", StringComparison.OrdinalIgnoreCase)
                    ? CstNodeKind.Narrator : CstNodeKind.Dialogue;
            if (ScenarioAdvanceRules.IsScriptSwitch(body)) return CstNodeKind.Flow;
            switch (ScenarioAdvanceRules.Keyword(body))
            {
                case "touch": return CstNodeKind.Touch;
                case "load": return CstNodeKind.Load;
                case "char": return CstNodeKind.CharDecl;
                case "say": case "sensei": case "t": case "txt": case "tc": case "th": return CstNodeKind.Dialogue;
                case "st": case "stm": case "str": return CstNodeKind.Subtitle;
                case "bgm": case "se": case "voice": case "amb": case "ambience": return CstNodeKind.Audio;
                case "trans": case "transition": return CstNodeKind.Transition;
                case "text": return CstNodeKind.TextSetting;
                case "jump": case "loop": case "bookmark": case "target": case "changetxt": case "next":
                case "wait": case "end": case "button": case "buttons": return CstNodeKind.Flow;
                default: return CstNodeKind.Command;
            }
        }
    }
}
