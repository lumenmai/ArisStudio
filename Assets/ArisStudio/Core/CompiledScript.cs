using System;
using System.Collections.Generic;
using System.Text;

namespace ArisStudio.Core
{
    public enum ExecutionMode
    {
        Live = 0,
        InstantReplay = 1
    }

    public readonly struct ScriptToken
    {
        public readonly string Value;
        public readonly bool IsQuoted;
        public readonly char QuoteChar;

        public ScriptToken(string value, bool isQuoted, char quoteChar)
        {
            Value = value ?? string.Empty;
            IsQuoted = isQuoted;
            QuoteChar = quoteChar;
        }
    }

    /// <summary>
    /// Shared quote-aware tokenizer used across preprocessing, command compilation, and runtime dispatch.
    /// Preserves spaces inside double-quoted ("...") or backtick-quoted (`...`) arguments without allocation churn.
    /// </summary>
    public static class CommandTokenizer
    {
        public static List<ScriptToken> Tokenize(string line)
        {
            var result = new List<ScriptToken>(8);
            TokenizeInto(line, result);
            return result;
        }

        internal static string TargetToken(string id) => id.IndexOfAny(new[] { ' ', '\t', '"', '`' }) < 0 ? id :
                "\"" + id.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        public static string[] SplitValues(string line)
        {
            var tokens = Tokenize(line);
            if (tokens.Count == 0)
            {
                return Array.Empty<string>();
            }

            var arr = new string[tokens.Count];
            for (var i = 0; i < tokens.Count; i++)
            {
                arr[i] = tokens[i].Value;
            }
            return arr;
        }

        public static void TokenizeInto(string line, List<ScriptToken> output)
        {
            output.Clear();
            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }

            var len = line.Length;
            var i = 0;
            var sb = new StringBuilder(64);

            while (i < len)
            {
                while (i < len && char.IsWhiteSpace(line[i]))
                {
                    i++;
                }

                if (i >= len)
                {
                    break;
                }

                var ch = line[i];
                if (ch == '"' || ch == '`')
                {
                    var quote = ch;
                    i++;
                    sb.Clear();
                    while (i < len)
                    {
                        var c = line[i];
                        if (c == '\\' && quote == '"' && i + 1 < len)
                        {
                            var next = line[i + 1];
                            if (next == '"' || next == '\\')
                            {
                                sb.Append(next);
                                i += 2;
                                continue;
                            }
                            if (next == 'n')
                            {
                                sb.Append('\n');
                                i += 2;
                                continue;
                            }
                        }

                        if (c == quote)
                        {
                            i++;
                            break;
                        }

                        sb.Append(c);
                        i++;
                    }

                    output.Add(new ScriptToken(sb.ToString(), true, quote));
                }
                else
                {
                    sb.Clear();
                    while (i < len && !char.IsWhiteSpace(line[i]))
                    {
                        sb.Append(line[i]);
                        i++;
                    }
                    output.Add(new ScriptToken(sb.ToString(), false, '\0'));
                }
            }
        }
    }

    /// <summary>
    /// Structured IR instruction produced by ScriptPreprocessor / ScriptCompiler.
    /// Eliminates lossy string re-splitting while retaining RawExpandedText for backward compatibility.
    /// </summary>
    public sealed class ScriptInstruction
    {
        public int Index { get; internal set; }
        public int SourceLine { get; }
        public string Opcode { get; }
        public string[] Args { get; }
        public bool[] ArgQuoted { get; }
        public string RawExpandedText { get; }

        public ScriptInstruction(
            int index,
            int sourceLine,
            string opcode,
            string[] args,
            bool[] argQuoted,
            string rawExpandedText)
        {
            Index = index;
            SourceLine = sourceLine;
            Opcode = opcode ?? string.Empty;
            Args = args ?? Array.Empty<string>();
            ArgQuoted = argQuoted ?? Array.Empty<bool>();
            RawExpandedText = rawExpandedText ?? string.Empty;
        }

        public static ScriptInstruction FromExpandedLine(int index, int sourceLine, string rawLine)
        {
            var trimmed = (rawLine ?? string.Empty).Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                return new ScriptInstruction(index, sourceLine, string.Empty, Array.Empty<string>(), Array.Empty<bool>(), trimmed);
            }

            var tokens = CommandTokenizer.Tokenize(trimmed);
            if (tokens.Count == 0)
            {
                return new ScriptInstruction(index, sourceLine, string.Empty, Array.Empty<string>(), Array.Empty<bool>(), trimmed);
            }

            if (ScenarioAdvanceRules.TrySwitchPath(trimmed, out var path))
                return new ScriptInstruction(index, sourceLine, "changetxt", new[] { path }, new[] { tokens[2].IsQuoted }, trimmed);
            var head = tokens[0].Value;
            string opcode;
            string[] args;
            bool[] quoted;

            // Handle official semicolon ZMC lines such as "#zmc;0,0;2560;1000" or "zmlt;..."
            var semiIdx = head.IndexOf(';');
            if (semiIdx > 0)
            {
                opcode = head.Substring(0, semiIdx).TrimStart('#').ToLowerInvariant();
                args = new[] { trimmed };
                quoted = new[] { false };
                return new ScriptInstruction(index, sourceLine, opcode, args, quoted, trimmed);
            }

            opcode = head.StartsWith("#", StringComparison.Ordinal) && head.Length > 1
                ? head.Substring(1).ToLowerInvariant()
                : head.ToLowerInvariant();

            if (tokens.Count == 1)
            {
                args = Array.Empty<string>();
                quoted = Array.Empty<bool>();
            }
            else
            {
                args = new string[tokens.Count - 1];
                quoted = new bool[tokens.Count - 1];
                for (var i = 1; i < tokens.Count; i++)
                {
                    args[i - 1] = tokens[i].Value;
                    quoted[i - 1] = tokens[i].IsQuoted;
                }
            }

            return new ScriptInstruction(index, sourceLine, opcode, args, quoted, trimmed);
        }
    }

    /// <summary>
    /// Compiled representation of a scenario script with branch-aware control-flow graph (CFG)
    /// path resolution for hot-preview state replay.
    /// </summary>
    public sealed class CompiledScript
    {
        public IReadOnlyList<ScriptInstruction> Instructions { get; }
        public IReadOnlyDictionary<string, int> Targets { get; }
        public IReadOnlyDictionary<string, int> Bookmarks { get; }

        public CompiledScript(IReadOnlyList<ScriptInstruction> instructions)
        {
            Instructions = instructions ?? Array.Empty<ScriptInstruction>();
            var targetMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var bookmarkMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < Instructions.Count; i++)
            {
                var inst = Instructions[i];
                if (inst == null || string.IsNullOrEmpty(inst.Opcode))
                {
                    continue;
                }

                if (inst.Opcode == "target" && inst.Args.Length >= 1 && !string.IsNullOrEmpty(inst.Args[0]))
                {
                    // Match MainControl.Preload runtime semantics: last duplicate target wins.
                    targetMap[inst.Args[0]] = i;
                }
                else if (inst.Opcode == "bookmark" && inst.Args.Length >= 1 && !string.IsNullOrEmpty(inst.Args[0]))
                {
                    var bmId = string.Equals(inst.Args[0], "set", StringComparison.OrdinalIgnoreCase) && inst.Args.Length >= 2
                        ? inst.Args[1]
                        : inst.Args[0];
                    if (!string.IsNullOrEmpty(bmId))
                    {
                        bookmarkMap[bmId] = i;
                    }
                }
            }

            Targets = targetMap;
            Bookmarks = bookmarkMap;
        }

        public static CompiledScript CompileFromExpanded(string[] expandedLines, int[] expandedToSourceLine)
        {
            if (expandedLines == null || expandedLines.Length == 0)
            {
                return new CompiledScript(Array.Empty<ScriptInstruction>());
            }

            var list = new ScriptInstruction[expandedLines.Length];
            var lastValidSourceLine = 1;
            for (var i = 0; i < expandedLines.Length; i++)
            {
                var src = (expandedToSourceLine != null && i < expandedToSourceLine.Length && expandedToSourceLine[i] > 0)
                    ? expandedToSourceLine[i]
                    : lastValidSourceLine;
                if (src > 0)
                {
                    lastValidSourceLine = src;
                }
                list[i] = ScriptInstruction.FromExpandedLine(i, src, expandedLines[i]);
            }

            return new CompiledScript(list);
        }

        // An expanded jump or target is a branch boundary, even if the next
        // reachable statement happens to clear the ending.
        public bool IsTerminalEnding(int index)
        {
            if (index < 0 || index >= Instructions.Count) return false;
            var current = Instructions[index];
            if (current.Opcode != "end") return false;
            if (current.Args.Length == 0) return true;
            var mode = current.Args[0];
            if (mode.Equals("clear", StringComparison.OrdinalIgnoreCase)) return false;
            if (!mode.Equals("finish", StringComparison.OrdinalIgnoreCase) &&
                !mode.Equals("continue", StringComparison.OrdinalIgnoreCase)) return true;
            for (int i = index + 1; i < Instructions.Count; i++)
            {
                var next = Instructions[i];
                if (next.Opcode.Length == 0) continue;
                return next.Opcode != "end" || next.Args.Length == 0 ||
                       !next.Args[0].Equals("clear", StringComparison.OrdinalIgnoreCase);
            }
            return true;
        }

        /// <summary>
        /// Computes the ordered list of instruction indices in [0 .. targetIndex - 1] along the valid
        /// forward control-flow path reaching <paramref name="targetIndex"/>.
        /// Prevents sibling choice branches from polluting hot-preview stage state!
        /// </summary>
        public List<int> ComputeReplayPathBefore(int targetIndex)
        {
            var count = Instructions.Count;
            var clampedTarget = Math.Min(targetIndex, count);
            if (clampedTarget <= 0)
            {
                return new List<int>(0);
            }

            // Forward BFS from instruction 0 to clampedTarget over valid forward CFG edges.
            var parent = new int[clampedTarget + 1];
            for (var i = 0; i <= clampedTarget; i++)
            {
                parent[i] = -2; // unvisited
            }

            var queue = new Queue<int>(clampedTarget + 1);
            parent[0] = -1;
            queue.Enqueue(0);

            while (queue.Count > 0)
            {
                var u = queue.Dequeue();
                if (u == clampedTarget)
                {
                    break;
                }

                if (u < 0 || u >= clampedTarget)
                {
                    continue;
                }

                var inst = Instructions[u];
                if (inst == null || string.IsNullOrEmpty(inst.Opcode))
                {
                    TryVisit(u + 1, u, clampedTarget, parent, queue);
                    continue;
                }

                if (inst.Opcode == "jump" && inst.Args.Length >= 1)
                {
                    if (Targets.TryGetValue(inst.Args[0], out var jumpDst) && jumpDst > u && jumpDst <= clampedTarget)
                    {
                        TryVisit(jumpDst, u, clampedTarget, parent, queue);
                        continue;
                    }
                    // Backward loop jump or jump past clampedTarget cannot reach clampedTarget cleanly via that jump;
                    // do not fall through across an unconditional jump into a sibling choice option!
                    continue;
                }

                if (inst.Opcode == "loop" && inst.Args.Length >= 1)
                {
                    var foundLoopDst = Bookmarks.TryGetValue(inst.Args[0], out var loopDst) ||
                                       Targets.TryGetValue(inst.Args[0], out loopDst);
                    if (foundLoopDst)
                    {
                        if (loopDst > u && loopDst <= clampedTarget)
                        {
                            TryVisit(loopDst, u, clampedTarget, parent, queue);
                        }
                        // Unconditional backward or out-of-range loop must not fall through into sibling branches.
                        continue;
                    }
                }

                if (inst.Opcode == "button" || inst.Opcode == "buttons")
                {
                    var startArg = inst.Opcode == "buttons" ? 1 : 0;
                    var anyBranchAdded = false;
                    for (var a = startArg + 1; a < inst.Args.Length; a += 2)
                    {
                        var targetLabel = inst.Args[a];
                        if (!string.IsNullOrEmpty(targetLabel) &&
                            Targets.TryGetValue(targetLabel, out var optDst) &&
                            optDst > u &&
                            optDst <= clampedTarget)
                        {
                            TryVisit(optDst, u, clampedTarget, parent, queue);
                            anyBranchAdded = true;
                        }
                    }

                    if (!anyBranchAdded)
                    {
                        TryVisit(u + 1, u, clampedTarget, parent, queue);
                    }
                    continue;
                }

                if (inst.Opcode == "question")
                {
                    if (Aris.Compiler.CompiledQuestion.TryRead(inst.RawExpandedText, out var compiledQuestion) &&
                        compiledQuestion.Answers != null)
                    {
                        for (var a = 0; a < compiledQuestion.Answers.Count; a++)
                        {
                            var targetLabel = compiledQuestion.Answers[a].Target;
                            if (!string.IsNullOrEmpty(targetLabel) &&
                                Targets.TryGetValue(targetLabel, out var optDst) &&
                                optDst > u &&
                                optDst <= clampedTarget)
                            {
                                TryVisit(optDst, u, clampedTarget, parent, queue);
                            }
                        }
                    }

                    // An exhausted revisit or empty-target answer always falls through to u + 1.
                    TryVisit(u + 1, u, clampedTarget, parent, queue);
                    continue;
                }

                if (inst.Opcode == "changetxt" || IsTerminalEnding(u))
                {
                    // Terminal instruction; do not fall through into dead/disconnected blocks if another branch reaches target.
                    continue;
                }

                TryVisit(u + 1, u, clampedTarget, parent, queue);
            }

            if (parent[clampedTarget] != -2)
            {
                var path = new List<int>(clampedTarget);
                var cur = parent[clampedTarget];
                while (cur >= 0)
                {
                    path.Add(cur);
                    cur = parent[cur];
                }
                path.Reverse();
                return path;
            }

            // Fallback when targetIndex lies inside an unreachable/unreferenced target block:
            // walk linearly while skipping synthetic __choice_N_opt_K blocks that do not enclose clampedTarget.
            return ComputeFallbackReplayIndices(clampedTarget);
        }

        private static void TryVisit(int next, int from, int maxIdx, int[] parent, Queue<int> queue)
        {
            if (next >= 0 && next <= maxIdx && parent[next] == -2)
            {
                parent[next] = from;
                queue.Enqueue(next);
            }
        }

        private List<int> ComputeFallbackReplayIndices(int clampedTarget)
        {
            var fallback = new List<int>(clampedTarget);
            var i = 0;
            while (i < clampedTarget)
            {
                var inst = Instructions[i];
                if (inst != null &&
                    inst.Opcode == "target" &&
                    inst.Args.Length >= 1 &&
                    TryGetSyntheticOptionPrefix(inst.Args[0], out var blockPrefix, out var isFirstOption))
                {
                    // Find where this synthetic choice/question option ends (`jump <prefix>_end`,
                    // next sibling option, end target, or terminal instruction).
                    var endOfOpt = -1;
                    var endPrefix = blockPrefix + "_end";
                    var siblingOptPrefix = blockPrefix + "_opt_";
                    for (var k = i + 1; k < Instructions.Count; k++)
                    {
                        var ki = Instructions[k];
                        if (ki == null) continue;
                        if (ki.Opcode == "jump" &&
                            ki.Args.Length >= 1 &&
                            ki.Args[0].StartsWith(endPrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            endOfOpt = k;
                            break;
                        }
                        if (ki.Opcode == "target" &&
                            ki.Args.Length >= 1 &&
                            (ki.Args[0].StartsWith(siblingOptPrefix, StringComparison.OrdinalIgnoreCase) ||
                             ki.Args[0].StartsWith(endPrefix, StringComparison.OrdinalIgnoreCase)))
                        {
                            endOfOpt = k - 1;
                            break;
                        }
                    }

                    // If clampedTarget is NOT inside [i .. endOfOpt], skip sibling options (keep first choice opt for backwards compat)
                    if (endOfOpt >= i &&
                        clampedTarget > endOfOpt &&
                        !isFirstOption)
                    {
                        i = endOfOpt + 1;
                        continue;
                    }
                }

                fallback.Add(i);
                i++;
            }

            return fallback;
        }

        private static bool TryGetSyntheticOptionPrefix(string label, out string blockPrefix, out bool isFirstChoiceOption)
        {
            blockPrefix = null;
            isFirstChoiceOption = false;
            if (string.IsNullOrEmpty(label)) return false;

            var isChoice = label.StartsWith("__choice_", StringComparison.OrdinalIgnoreCase);
            var isQuestion = !isChoice && label.StartsWith("__question_", StringComparison.OrdinalIgnoreCase);
            if (!isChoice && !isQuestion) return false;

            var optIdx = label.IndexOf("_opt_", StringComparison.OrdinalIgnoreCase);
            if (optIdx <= 0) return false;

            blockPrefix = label.Substring(0, optIdx);
            isFirstChoiceOption = isChoice && label.EndsWith("_opt_1", StringComparison.OrdinalIgnoreCase);
            return true;
        }
    }
}
