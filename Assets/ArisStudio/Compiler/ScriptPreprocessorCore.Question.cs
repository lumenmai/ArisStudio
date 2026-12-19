using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Aris.Compiler
{
    public static partial class ScriptPreprocessorCore
    {
        public static bool TryReadTouch(string command, out float x, out float y, out float width, out float height)
        {
            x = y = width = height = 0;
            var args = command.Split(WhitespaceSeparators, StringSplitOptions.RemoveEmptyEntries);
            return args.Length == 5 && args[0].Equals("touch", StringComparison.OrdinalIgnoreCase) &&
                Finite(args[1], out x) && Finite(args[2], out y) && Finite(args[3], out width) && Finite(args[4], out height);
        }

        private static bool Finite(string value, out float number) =>
            float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) &&
            !float.IsNaN(number) && !float.IsInfinity(number);

        internal static bool IsQuestionOpener(string line) =>
            StartsWithKeyword(line, "question") && line.EndsWith(":", StringComparison.Ordinal);

        internal static bool IsEndQuestion(string line) => StartsWithKeyword(line, "end") &&
            line.Substring(3).Trim().Equals("question", StringComparison.OrdinalIgnoreCase);

        private static bool IsSelectionBlockOpener(string line) =>
            IsQuestionOpener(line) || TryParseChoiceOpener(line, out _, out _);

        internal static bool IsQuestionOptionHeader(string line)
        {
            if (IsChoiceOptionHeader(line)) return true;
            if (line.StartsWith("[", StringComparison.Ordinal))
            {
                int close = line.IndexOf(']');
                if (close <= 0) return false;
                int next = close + 1;
                while (next < line.Length && char.IsWhiteSpace(line[next])) next++;
                // Distinguish `[group] "option"` (including invalid group IDs) from `[speaker]: "dialogue"`.
                return next < line.Length && (line[next] == '"' || line[next] == '`');
            }
            if (line.Length == 0 || (line[0] != '"' && line[0] != '`')) return false;
            TryTokenizeRespectingQuotes(line, out var tokens, out _);
            return tokens.Count > 1 && (tokens[1].Value == ":" || tokens[1].Value == "->");
        }

        private sealed class QuestionOption
        {
            public long Group;
            public string Text;
            public string Target;
            public int Source;
            public readonly List<SourceLineEntry> Body = new List<SourceLineEntry>();
        }

        internal static long? QuestionGroup(string line, int ordinal) => ReadQuestionOption(line, 0, ordinal)?.Group;

        private static QuestionOption ReadQuestionOption(string line, int source, int ordinal)
        {
            if (IsChoiceOptionHeader(line)) line = line.Substring(1).TrimStart();
            long group = ordinal;
            if (line.StartsWith("[", StringComparison.Ordinal))
            {
                int end = line.IndexOf(']');
                if (end < 0 || !long.TryParse(line.Substring(1, end - 1), NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out group)) return null;
                line = line.Substring(end + 1).TrimStart();
            }
            TryTokenizeRespectingQuotes(line, out var tokens, out bool unclosed);
            if (unclosed || tokens.Count == 0 || !tokens[0].IsFullyQuoted) return null;
            string target = null;
            if (tokens.Count == 3 && tokens[1].Value == "->" && !tokens[2].IsFullyQuoted &&
                tokens[2].Value.Length > 0)
                target = tokens[2].Value;
            else if (tokens.Count != 1 && !(tokens.Count == 2 && tokens[1].Value == ":"))
                return null;
            return new QuestionOption { Group = group, Text = tokens[0].Value, Source = source, Target = target };
        }

        private static string ReserveQuestionTarget(PreprocessContext ctx, string name)
        {
            while (!ctx.KnownTargetNames.Add(name)) name += "_";
            return name;
        }

        // Emit only the interaction inside its beat. Branch bodies are separate executable lines,
        // and the ordinary successor jumps around them on an exhausted revisit.
        private static Action CompileQuestion(PreprocessContext ctx, List<SourceLineEntry> entries, ref int index, int nestingDepth = 0)
        {
            var opener = entries[index];
            TryTokenizeRespectingQuotes(opener.Text.Substring(0, opener.Text.Length - 1), out var header, out bool unclosed);
            bool valid = !unclosed && (header.Count == 2 || (header.Count == 3 && !header[1].IsFullyQuoted)) &&
                header[header.Count - 1].IsFullyQuoted;
            if (!valid) ctx.AddDiagnostic(opener.SourceLine, "Error", "InvalidQuestionHeader", "Expected question [character] \"title\":.");
            var options = new List<QuestionOption>();
            var groups = new HashSet<long>();
            QuestionOption option = null;
            int depth = 0, ordinal = 0;
            bool closed = false;
            while (index + 1 < entries.Count)
            {
                var entry = entries[++index];
                string line = entry.Text;
                if (depth == 0)
                {
                    if (IsEndQuestion(line)) { closed = true; break; }
                    if (IsQuestionOptionHeader(line))
                    {
                        option = ReadQuestionOption(line, entry.SourceLine, ++ordinal);
                        if (option == null || !groups.Add(option.Group))
                        {
                            ctx.AddDiagnostic(entry.SourceLine, "Error", "InvalidQuestionOption", "Expected a unique Int64 group, quoted option and optional -> target.");
                            option = null;
                        }
                        else options.Add(option);
                        continue;
                    }
                    if (IsEndBeat(line) || IsEndChoiceLine(line)) { index--; break; }
                }
                if (IsSelectionBlockOpener(line) || line.Equals("beat:", StringComparison.OrdinalIgnoreCase)) depth++;
                else if (depth > 0 && (IsEndChoiceLine(line) || IsEndQuestion(line) || IsEndBeat(line))) depth--;
                if (option != null && option.Target == null) option.Body.Add(entry);
                else if (line.Length > 0 && !line.StartsWith("//", StringComparison.Ordinal))
                    ctx.AddDiagnostic(entry.SourceLine, "Error", "QuestionBranchWithoutOption", "A question branch body requires an inline option.");
            }
            if (!closed) ctx.AddDiagnostic(opener.SourceLine, "Error", "UnclosedQuestion", "Missing 'end question'.");
            if (!valid) return null;
            string id = opener.SourceLine.ToString(CultureInfo.InvariantCulture);
            string prefix = "__question_" + id;
            string endTarget = ReserveQuestionTarget(ctx, prefix + "_end");
            var command = new StringBuilder("question ").Append(id);
            AppendQuestionField(command, header.Count == 3 ? header[1].Value : string.Empty);
            AppendQuestionField(command, header[header.Count - 1].Value);
            var branches = new List<QuestionOption>();
            foreach (var item in options)
            {
                if (item.Target == null && HasExecutableBodyLines(item.Body))
                {
                    item.Target = ReserveQuestionTarget(ctx, prefix + "_opt_" + item.Source.ToString(CultureInfo.InvariantCulture));
                    branches.Add(item);
                }
                command.Append(' ').Append(item.Group.ToString(CultureInfo.InvariantCulture));
                AppendQuestionField(command, item.Text);
                AppendQuestionField(command, item.Target ?? string.Empty);
            }
            var emittedIndex = ctx.Result.ExpandedLines.Count;
            ctx.EmitLine(command.ToString(), opener.SourceLine);
            if (options.Count > 0)
            {
                var optionSources = new List<int>(options.Count);
                for (var oi = 0; oi < options.Count; oi++) optionSources.Add(options[oi].Source);
                ctx.QuestionOptionSourceLines[emittedIndex] = optionSources;
            }
            if (branches.Count == 0) return null;
            int endSource = entries[index].SourceLine;
            return () =>
            {
                var entryShown = new HashSet<string>(ctx.ShownSprIds, StringComparer.OrdinalIgnoreCase);
                // Revisit fallthrough bypasses inline branches via `jump endTarget`, preserving entryShown.
                var mergedShown = new HashSet<string>(entryShown, StringComparer.OrdinalIgnoreCase);
                ctx.EmitLine("jump " + endTarget, opener.SourceLine);
                foreach (var branch in branches)
                {
                    ctx.ShownSprIds.Clear();
                    ctx.ShownSprIds.UnionWith(entryShown);
                    ctx.EmitLine("target " + branch.Target, branch.Source);
                    int start = ctx.Result.ExpandedLines.Count;
                    ProcessLineSequence(ctx, branch.Body, nestingDepth + 1);
                    var last = FindLastNonEmptyCommand(ctx.Result.ExpandedLines, start);
                    if (!IsTerminalBranchCommand(last))
                    {
                        ctx.EmitLine("jump " + endTarget, branch.Body[branch.Body.Count - 1].SourceLine);
                        mergedShown.IntersectWith(ctx.ShownSprIds);
                    }
                }
                ctx.ShownSprIds.Clear();
                ctx.ShownSprIds.UnionWith(mergedShown);
                ctx.EmitLine("target " + endTarget, endSource);
            };
        }

        // Length-delimited operands keep literal quotes, backticks and branch-like text intact.
        private static void AppendQuestionField(StringBuilder command, string value) =>
            command.Append(' ').Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value).Append(';');
    }

    public sealed class CompiledQuestion
    {
        public readonly struct Answer
        {
            public long GroupId { get; }
            public TextSpan Text { get; }
            public string Target { get; }
            internal Answer(long group, TextSpan text, string target) { GroupId = group; Text = text; Target = target; }
        }

        public int Id { get; private set; }
        public string Character { get; private set; }
        public TextSpan Title { get; private set; }
        public IReadOnlyList<Answer> Answers { get; private set; }

        public static bool TryRead(string command, out CompiledQuestion question)
        {
            question = null;
            if (!command.StartsWith("question ", StringComparison.Ordinal)) return false;
            int cursor = 9;
            bool Number(out long number)
            {
                int end = command.IndexOf(' ', cursor);
                number = 0;
                if (end < 0 || !long.TryParse(command.Substring(cursor, end - cursor), NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out number)) return false;
                cursor = end + 1;
                return true;
            }
            bool Field(out TextSpan span)
            {
                span = default;
                int colon = command.IndexOf(':', cursor);
                if (colon < 0 || !int.TryParse(command.Substring(cursor, colon - cursor), NumberStyles.None,
                    CultureInfo.InvariantCulture, out int length) || length >= command.Length - colon - 1) return false;
                span = new TextSpan(colon + 1, length);
                if (command[span.End] != ';') return false;
                cursor = span.End + 1;
                return true;
            }
            bool Space() => cursor < command.Length && command[cursor++] == ' ';
            if (!Number(out long id) || id <= 0 || id > int.MaxValue ||
                !Field(out var character) || !Space() || !Field(out var title)) return false;
            var answers = new List<Answer>();
            while (cursor < command.Length)
            {
                if (!Space() || !Number(out long group) || !Field(out var text) || !Space() || !Field(out var target))
                    return false;
                answers.Add(new Answer(group, text, command.Substring(target.Start, target.Length)));
            }
            question = new CompiledQuestion { Id = (int)id, Character = command.Substring(character.Start, character.Length),
                Title = title, Answers = answers.AsReadOnly() };
            return true;
        }
    }
}
