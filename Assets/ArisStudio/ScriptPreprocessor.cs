using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using ArisStudio.Core;
using ArisStudio.Sound;
using UnityEngine;

namespace ArisStudio
{
    [Flags]
    public enum ScenarioLineMarkers
    {
        None = 0,
        ExplicitInput = 1,
        AuthorBreak = 2,
        ContinueAfterTyping = 4
    }

    public readonly struct ScenarioLineInfo
    {
        public readonly int Start;
        public readonly int End;
        public readonly int SourceStart;
        public readonly int SourceEnd;
        public readonly float WaitSeconds;
        public readonly ScenarioLineMarkers Markers;
        internal readonly ScenarioAdvanceOwner Owner;
        internal readonly int LastVideoRelease;
        // Start and End - 1 are the compiled cover and reveal instructions when set.
        internal readonly ScenarioTransitionTiming? Transition;

        public ScenarioLineInfo(int start, int end, int sourceStart, int sourceEnd, float waitSeconds = 0f,
            ScenarioLineMarkers markers = ScenarioLineMarkers.None)
            : this(start, end, sourceStart, sourceEnd, waitSeconds, markers, ScenarioAdvanceOwner.Immediate, -1)
        {
        }

        internal ScenarioLineInfo(int start, int end, int sourceStart, int sourceEnd, float waitSeconds,
            ScenarioLineMarkers markers, ScenarioAdvanceOwner owner, int lastVideoRelease,
            ScenarioTransitionTiming? transition = null)
        {
            Start = start;
            End = end;
            SourceStart = sourceStart;
            SourceEnd = sourceEnd;
            WaitSeconds = waitSeconds;
            Markers = markers;
            Owner = waitSeconds > 0f && owner < ScenarioAdvanceOwner.Wait ? ScenarioAdvanceOwner.Wait : owner;
            LastVideoRelease = lastVideoRelease;
            Transition = transition;
        }
    }

    internal readonly struct ScenarioTransitionTiming
    {
        internal readonly string CoverType;
        internal readonly string RevealType;
        internal readonly float CoverSeconds;
        internal readonly float RevealSeconds;

        internal ScenarioTransitionTiming(string coverType, string revealType, float coverSeconds, float revealSeconds)
        {
            CoverType = coverType;
            RevealType = revealType;
            CoverSeconds = coverSeconds;
            RevealSeconds = revealSeconds;
        }
    }

    public sealed class PreprocessedScript
    {
        public List<string> ImplicitPreloadCommands = new List<string>();
        public string[] ExpandedLines = Array.Empty<string>();
        public ScenarioLineInfo[] ScenarioLines = Array.Empty<ScenarioLineInfo>();
        public int[] ExpandedToSourceLine = Array.Empty<int>();
        public List<string> Diagnostics = new List<string>();
    }

    public sealed class ScriptPreprocessResult
    {
        public readonly List<string> ImplicitPreloadCommands = new List<string>();
        public readonly List<string> ExpandedLines = new List<string>();
        public readonly List<ScenarioLineInfo> ScenarioLines = new List<ScenarioLineInfo>();
        public readonly List<int> ExpandedToSourceLine = new List<int>();
        public readonly List<string> Diagnostics = new List<string>();
    }

    public static class ScriptPreprocessor
    {
        private static readonly char[] WhitespaceSeparators = { ' ', '\t' };

        private static readonly string[] BgExtensions = { ".jpg", ".png", ".jpeg" };
        private static readonly string[] CoverExtensions = { ".png", ".jpg", ".jpeg" };
        private static readonly string[] BgmExtensions = { ".ogg", ".wav", ".mp3" };
        private static readonly string[] SeExtensions = { ".wav", ".ogg", ".mp3" };
        private static readonly string[] VoiceExtensions = { ".ogg", ".wav", ".mp3" };
        private static readonly string[] AmbExtensions = { ".ogg", ".wav", ".mp3" };
        private static readonly string[] SprExtensions = { ".skel", ".atlas" };

        private static HashSet<string> KnownBgVerbs => ScenarioVocabulary.KnownBgVerbs;
        private static HashSet<string> KnownCoverVerbs => ScenarioVocabulary.KnownCoverVerbs;
        private static HashSet<string> KnownBgmVerbs => ScenarioVocabulary.KnownBgmVerbs;
        private static HashSet<string> KnownSeVerbs => ScenarioVocabulary.KnownSeVerbs;
        private static HashSet<string> KnownVoiceVerbs => ScenarioVocabulary.KnownVoiceVerbs;
        private static HashSet<string> KnownAmbVerbs => ScenarioVocabulary.KnownAmbVerbs;
        private static HashSet<string> KnownL2dVerbs => ScenarioVocabulary.KnownL2dVerbs;
        private static HashSet<string> KnownSprVerbs => ScenarioVocabulary.KnownSprVerbs;
        private static HashSet<string> BuiltInCommandKeywords => ScenarioVocabulary.BuiltInCommandKeywords;
        private static HashSet<string> ReservedColonKeywords => ScenarioVocabulary.ReservedColonKeywords;
        private static HashSet<string> KnownActionVerbs => ScenarioVocabulary.KnownActionVerbs;
        private static HashSet<string> KnownSlotNames => ScenarioVocabulary.KnownSlotNames;

        private struct CharProfile
        {
            public string DisplayName;
            public string Club;
            public bool HasSprite;
        }

        private struct Token
        {
            public string Value;
            public bool IsFullyQuoted;
            public char QuoteChar;
        }

        private struct SourceLineEntry
        {
            public string Text;
            public int SourceLine;
        }

        private sealed class ChoiceOptionState
        {
            public string Label;
            public int HeaderSourceLine;
            public readonly List<SourceLineEntry> BodyLines = new List<SourceLineEntry>();
        }

        private sealed class ChoiceBlockState
        {
            public int OpenSourceLine;
            public int CloseSourceLine;
            public bool HasHighlight;
            public int HighlightIndex;
            public readonly List<ChoiceOptionState> Options = new List<ChoiceOptionState>();
            public int NestedDepth;
        }

        private sealed class DialogueModifiers
        {
            public string State = string.Empty;
            public string Pos = string.Empty;
            public string Talk = string.Empty;
            public string Voice = string.Empty;
            public bool HasNameOverride;
            public string NameOverride = string.Empty;
            public bool HasClubOverride;
            public string ClubOverride = string.Empty;
            public readonly List<string> Emotions = new List<string>();
            public readonly List<string> Actions = new List<string>();
        }

        private sealed class PreprocessContext
        {
            public readonly string LocalDataRoot;
            public readonly ScriptPreprocessResult Result = new ScriptPreprocessResult();

            public readonly Dictionary<string, string> KnownSprIds =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> KnownBgIds =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> KnownCoverIds =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> KnownBgmIds =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> KnownSeIds =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> KnownVoiceIds =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> KnownAmbIds =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> KnownL2dIds =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> KnownSpineBgIds =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> KnownVideoIds =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public readonly HashSet<string> ImplicitSprIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> ImplicitBgIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> ImplicitCoverIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> ImplicitBgmIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> ImplicitSeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> ImplicitVoiceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> ImplicitAmbIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> ImplicitL2dIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> ImplicitSpineBgIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public readonly Dictionary<string, CharProfile> CharProfiles =
                new Dictionary<string, CharProfile>(StringComparer.OrdinalIgnoreCase);

            public readonly HashSet<string> ShownSprIds =
                new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public readonly HashSet<string> KnownTargetNames =
                new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public int SenseiCounter;
            public int ChoiceCounter;

            public PreprocessContext(string localDataRoot)
            {
                LocalDataRoot = localDataRoot ?? string.Empty;
            }

            public void EmitLine(string line, int sourceLine)
            {
                Result.ExpandedLines.Add(line ?? string.Empty);
                Result.ExpandedToSourceLine.Add(sourceLine);
                var index = Result.ExpandedLines.Count - 1;
                var seconds = TryReadWait(line, out var wait) ? wait : 0f;
                Result.ScenarioLines.Add(new ScenarioLineInfo(index, index + 1, sourceLine, sourceLine, seconds,
                    GetLineMarkers(line), ScenarioAdvanceRules.GetOwner(line),
                    ScenarioAdvanceRules.ReleasesVideo(line) ? index : -1));
            }

            public void AddDiagnostic(int sourceLine, string severity, string message)
            {
                var prefix = sourceLine > 0 ? "[Script L" + sourceLine + "] " : "[Script] ";
                Result.Diagnostics.Add(prefix + severity + ": " + message);
            }
        }

        /// <summary>
        /// Preprocesses a raw script into runtime-ready expanded lines, implicit preload commands, source line mappings, and diagnostics.
        /// </summary>
        public static PreprocessedScript Process(string[] rawLines, string localDataRoot)
        {
            var detailed = ProcessDetailed(rawLines, localDataRoot);
            return new PreprocessedScript
            {
                ImplicitPreloadCommands = new List<string>(detailed.ImplicitPreloadCommands),
                ExpandedLines = detailed.ExpandedLines.ToArray(),
                ScenarioLines = detailed.ScenarioLines.ToArray(),
                ExpandedToSourceLine = detailed.ExpandedToSourceLine.ToArray(),
                Diagnostics = new List<string>(detailed.Diagnostics)
            };
        }

        /// <summary>
        /// Preprocesses a raw script and returns the detailed <see cref="ScriptPreprocessResult"/> with line mapping and diagnostics.
        /// </summary>
        public static ScriptPreprocessResult ProcessDetailed(string[] rawLines, string localDataRoot)
        {
            var ctx = new PreprocessContext(localDataRoot);
            if (rawLines == null || rawLines.Length == 0)
            {
                return ctx.Result;
            }

            ScanExplicitDeclarations(ctx, rawLines);

            var entries = new List<SourceLineEntry>(rawLines.Length);
            for (var i = 0; i < rawLines.Length; i++)
            {
                entries.Add(new SourceLineEntry
                {
                    Text = NormalizeLine(rawLines[i]),
                    SourceLine = i + 1
                });
            }

            ProcessLineSequence(ctx, entries);
            RunStaticDiagnostics(ctx);

            return ctx.Result;
        }

        private static void ScanExplicitDeclarations(PreprocessContext ctx, string[] rawLines)
        {
            // Only standalone loads and targets can declare resources or labels.
            var beatDepth = 0;
            for (var i = 0; i < rawLines.Length; i++)
            {
                var line = NormalizeLine(rawLines[i]);
                if (line.Equals("beat:", StringComparison.OrdinalIgnoreCase))
                {
                    beatDepth++;
                    continue;
                }
                if (beatDepth > 0)
                {
                    if (IsEndBeat(line)) beatDepth--;
                    continue;
                }
                if (StartsWithKeyword(line, "target"))
                {
                    var targetName = line.Length > 6 ? line.Substring(6).Trim() : string.Empty;
                    if (!string.IsNullOrEmpty(targetName))
                    {
                        ctx.KnownTargetNames.Add(targetName);
                    }
                    continue;
                }

                if (!StartsWithKeyword(line, "load")) continue;

                if (!TryTokenizeRespectingQuotes(line, out var tokens, out _) || tokens.Count < 3) continue;
                if (tokens[1].Value.Equals("end", StringComparison.OrdinalIgnoreCase)) continue;

                RegisterExplicitLoad(ctx, tokens[1].Value, tokens[2].Value);
            }
        }

        private static void ProcessLineSequence(PreprocessContext ctx, List<SourceLineEntry> entries)
        {
            ChoiceBlockState activeChoice = null;

            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var line = entry.Text;
                var sourceLine = entry.SourceLine;

                if (activeChoice != null)
                {
                    if (activeChoice.NestedDepth > 0)
                    {
                        if (TryParseChoiceOpener(line, out _, out _))
                        {
                            activeChoice.NestedDepth++;
                        }
                        else if (IsEndChoiceLine(line))
                        {
                            activeChoice.NestedDepth--;
                        }

                        if (activeChoice.Options.Count > 0)
                        {
                            activeChoice.Options[activeChoice.Options.Count - 1].BodyLines.Add(entry);
                        }
                        continue;
                    }

                    if (IsEndChoiceLine(line))
                    {
                        var completed = activeChoice;
                        completed.CloseSourceLine = sourceLine;
                        activeChoice = null;
                        CompileChoiceBlock(ctx, completed);
                        continue;
                    }

                    if (TryParseChoiceOpener(line, out _, out _))
                    {
                        if (activeChoice.Options.Count > 0)
                        {
                            activeChoice.NestedDepth++;
                            activeChoice.Options[activeChoice.Options.Count - 1].BodyLines.Add(entry);
                        }
                        else
                        {
                            ctx.AddDiagnostic(sourceLine, "Warning", "Nested 'choice' block appeared before any option in outer 'choice'.");
                        }
                        continue;
                    }

                    if (IsChoiceOptionHeader(line))
                    {
                        var label = ParseChoiceOptionLabel(line, sourceLine, ctx.Result.Diagnostics);
                        activeChoice.Options.Add(new ChoiceOptionState
                        {
                            Label = label,
                            HeaderSourceLine = sourceLine
                        });
                        continue;
                    }

                    if (activeChoice.Options.Count > 0)
                    {
                        activeChoice.Options[activeChoice.Options.Count - 1].BodyLines.Add(entry);
                    }
                    else if (line.Length > 0 && !line.StartsWith("//", StringComparison.Ordinal))
                    {
                        ctx.AddDiagnostic(sourceLine, "Warning", "Unexpected content inside 'choice' block before first option.");
                    }
                    continue;
                }

                if (TryParseChoiceOpener(line, out var hasHighlight, out var highlightIdx))
                {
                    activeChoice = new ChoiceBlockState
                    {
                        OpenSourceLine = sourceLine,
                        HasHighlight = hasHighlight,
                        HighlightIndex = highlightIdx
                    };
                    continue;
                }

                if (IsEndChoiceLine(line))
                {
                    ctx.AddDiagnostic(sourceLine, "Warning", "Unexpected 'end choice' without matching 'choice'.");
                    continue;
                }

                if (line.Equals("beat:", StringComparison.OrdinalIgnoreCase))
                {
                    i = CompileBeat(ctx, entries, i);
                    continue;
                }
                if (IsEndBeat(line))
                {
                    ctx.AddDiagnostic(sourceLine, "Error", "Unexpected 'end beat' without matching 'beat:'.");
                    continue;
                }

                var start = ctx.Result.ExpandedLines.Count;
                if (IsStagedTransition(line))
                {
                    ReadStagedTransition(line, out var error);
                    ctx.AddDiagnostic(sourceLine, "Error", error ?? "A two-duration transition requires a beat block.");
                    ctx.EmitLine(string.Empty, sourceLine);
                    continue;
                }
                ExpandAndEmitLine(ctx, line, sourceLine);
                if (StartsWithKeyword(line, "wait") && !TryReadWait(line, out _))
                    ctx.AddDiagnostic(sourceLine, "Error", "Expected a finite, non-negative wait duration.");
                if (StartsWithKeyword(line, "next") && !line.Equals("next", StringComparison.OrdinalIgnoreCase))
                    ctx.AddDiagnostic(sourceLine, "Error", "'next' takes no arguments.");
                if (ctx.Result.ExpandedLines.Count - start > 1)
                    SetScenarioLineRange(ctx, start, sourceLine, sourceLine, 0f);
            }

            if (activeChoice != null)
            {
                ctx.AddDiagnostic(activeChoice.OpenSourceLine, "Error", "Unclosed 'choice' block (missing 'end choice').");
                CompileChoiceBlock(ctx, activeChoice);
            }
        }

        private static bool IsEndBeat(string line)
        {
            return StartsWithKeyword(line, "end") &&
                   line.Substring(3).Trim().Equals("beat", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryReadWait(string line, out float seconds)
        {
            seconds = 0f;
            if (!StartsWithKeyword(line, "wait")) return false;
            var value = line.Substring(4).Trim();
            return float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) &&
                   !float.IsNaN(seconds) && !float.IsInfinity(seconds) && seconds >= 0f;
        }

        private static void SetScenarioLineRange(PreprocessContext ctx, int start, int sourceStart, int sourceEnd,
            float seconds, ScenarioTransitionTiming? transition = null)
        {
            var end = ctx.Result.ExpandedLines.Count;
            var markers = ScenarioLineMarkers.None;
            var owner = ScenarioAdvanceOwner.Immediate;
            var lastVideoRelease = -1;
            for (var i = start; i < end; i++)
            {
                var command = ctx.Result.ScenarioLines[i];
                markers |= command.Markers;
                if (command.Owner > owner) owner = command.Owner;
                if (command.LastVideoRelease >= 0) lastVideoRelease = i;
            }
            if (sourceStart != sourceEnd) markers &= ~ScenarioLineMarkers.ContinueAfterTyping;
            if (transition.HasValue) owner = ScenarioAdvanceOwner.Transition;
            var info = new ScenarioLineInfo(start, end, sourceStart, sourceEnd, seconds, markers, owner,
                lastVideoRelease, transition);
            for (var i = start; i < end; i++) ctx.Result.ScenarioLines[i] = info;
        }

        private static ScenarioLineMarkers GetLineMarkers(string command)
        {
            if (command.StartsWith("=", StringComparison.Ordinal)) return ScenarioLineMarkers.AuthorBreak;
            switch (ScenarioAdvanceRules.Keyword(command))
            {
                case "next": return ScenarioLineMarkers.ExplicitInput;
                case "tc": return ScenarioLineMarkers.ContinueAfterTyping;
                default: return ScenarioLineMarkers.None;
            }
        }

        private static int CompileBeat(PreprocessContext ctx, List<SourceLineEntry> entries, int opener)
        {
            var sourceStart = entries[opener].SourceLine;
            var start = ctx.Result.ExpandedLines.Count;
            var hasWait = false;
            var hasManual = false;
            var hasText = false;
            var hasInteraction = false;
            var hasMedia = false;
            var hasTransition = false;
            var seconds = 0f;
            var transitionIndex = FindStagedTransition(entries, opener);
            ScenarioTransitionTiming? transition = null;
            if (transitionIndex >= 0)
            {
                var entry = entries[transitionIndex];
                transition = ReadStagedTransition(entry.Text, out var error);
                if (error != null)
                    ctx.AddDiagnostic(entry.SourceLine, "Error", error);
                else
                    ctx.EmitLine("transition __cover", entry.SourceLine);
            }
            var depth = 0;
            var i = opener + 1;
            for (; i < entries.Count; i++)
            {
                var entry = entries[i];
                var line = entry.Text;
                if (line.Equals("beat:", StringComparison.OrdinalIgnoreCase))
                {
                    depth++;
                    ctx.AddDiagnostic(entry.SourceLine, "Error", "Nested 'beat:' blocks are not supported.");
                    continue;
                }
                if (IsEndBeat(line))
                {
                    if (depth == 0) break;
                    depth--;
                    continue;
                }
                if (depth > 0 || line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal)) continue;
                if (transitionIndex >= 0)
                {
                    if (i == transitionIndex || !transition.HasValue) continue;
                    if (StartsWithKeyword(line, "wait") || ScenarioAdvanceRules.IsDelayed(line) ||
                        StartsWithKeyword(line, "transition") || StartsWithKeyword(line, "trans"))
                    {
                        ctx.AddDiagnostic(entry.SourceLine, "Error", "A transition beat accepts one transition and immediate stage commands only.");
                        continue;
                    }
                }
                if (StartsWithKeyword(line, "wait"))
                {
                    if (hasWait)
                        ctx.AddDiagnostic(entry.SourceLine, "Error", "A beat can declare wait only once.");
                    else if (TryReadWait(line, out var parsed))
                        seconds = parsed;
                    else
                        ctx.AddDiagnostic(entry.SourceLine, "Error", "Expected a finite, non-negative wait duration.");
                    hasWait = true;
                    continue;
                }

                if (StartsWithKeyword(line, "next") && !line.Equals("next", StringComparison.OrdinalIgnoreCase))
                {
                    ctx.AddDiagnostic(entry.SourceLine, "Error", "'next' takes no arguments.");
                    continue;
                }

                // Reject declarations before expansion, which may register characters or assets.
                switch (ScenarioAdvanceRules.Keyword(line))
                {
                    case "target":
                    case "bookmark":
                    case "choice":
                    case "choice:":
                    case "jump":
                    case "loop":
                    case "changetxt":
                    case "load":
                    case "char":
                    case "end":
                        ctx.AddDiagnostic(entry.SourceLine, "Error", "Command is reserved for a separate scenario line.");
                        continue;
                }

                var first = ctx.Result.ExpandedLines.Count;
                ExpandAndEmitLine(ctx, line, entry.SourceLine);
                var valid = true;
                var nextManual = hasManual;
                var nextText = hasText;
                var nextInteraction = hasInteraction;
                var nextMedia = hasMedia;
                var nextTransition = hasTransition;
                for (var j = first; j < ctx.Result.ExpandedLines.Count; j++)
                {
                    var command = ctx.Result.ExpandedLines[j];
                    var role = ctx.Result.ScenarioLines[j].Owner;
                    var keyword = ScenarioAdvanceRules.Keyword(command);
                    if (transition.HasValue && role != ScenarioAdvanceOwner.Immediate) valid = false;
                    switch (role)
                    {
                        case ScenarioAdvanceOwner.Text:
                            valid &= !nextText;
                            nextText = true;
                            break;
                        case ScenarioAdvanceOwner.Manual:
                            valid &= !nextManual;
                            nextManual = true;
                            break;
                        case ScenarioAdvanceOwner.Title:
                        case ScenarioAdvanceOwner.Selection:
                        case ScenarioAdvanceOwner.Touch:
                        case ScenarioAdvanceOwner.Question:
                            valid &= !nextInteraction;
                            nextInteraction = true;
                            break;
                        case ScenarioAdvanceOwner.Transition:
                            valid &= !nextTransition;
                            nextTransition = true;
                            break;
                        case ScenarioAdvanceOwner.Video:
                        case ScenarioAdvanceOwner.Timeline:
                        case ScenarioAdvanceOwner.L2d:
                            valid &= !nextMedia;
                            nextMedia = true;
                            break;
                        case ScenarioAdvanceOwner.End:
                        case ScenarioAdvanceOwner.Loop:
                            valid = false;
                            break;
                    }
                    var generatedSenseiTarget = keyword == "target" &&
                        !StartsWithKeyword(line, "target") &&
                        command.StartsWith("target __sensei_", StringComparison.OrdinalIgnoreCase);
                    if ((keyword == "target" && !generatedSenseiTarget) || keyword == "bookmark" || keyword == "choice" ||
                        keyword == "choice:" || keyword == "changetxt" || keyword == "load" ||
                        keyword == "char" || keyword == "end")
                        valid = false;
                }
                valid &= !(nextManual && nextInteraction);
                if (!valid)
                {
                    ctx.AddDiagnostic(entry.SourceLine, "Error", "Command conflicts with another owner or is reserved for a separate scenario line.");
                    var count = ctx.Result.ExpandedLines.Count - first;
                    ctx.Result.ExpandedLines.RemoveRange(first, count);
                    ctx.Result.ExpandedToSourceLine.RemoveRange(first, count);
                    ctx.Result.ScenarioLines.RemoveRange(first, count);
                    continue;
                }
                hasManual = nextManual;
                hasText = nextText;
                hasInteraction = nextInteraction;
                hasMedia = nextMedia;
                hasTransition = nextTransition;
            }

            if (i == entries.Count)
                ctx.AddDiagnostic(sourceStart, "Error", "Unclosed 'beat:' block (missing 'end beat').");
            if (transition.HasValue) ctx.EmitLine("transition __reveal", entries[transitionIndex].SourceLine);
            if (ctx.Result.ExpandedLines.Count == start) ctx.EmitLine(string.Empty, sourceStart);
            SetScenarioLineRange(ctx, start, sourceStart, entries[Math.Min(i, entries.Count - 1)].SourceLine, seconds, transition);
            return i;
        }

        private static string[] SplitTransition(string line) =>
            line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

        private static bool IsStagedTransition(string line)
        {
            var keyword = ScenarioAdvanceRules.Keyword(line);
            if (keyword != "transition" && keyword != "trans") return false;
            var args = SplitTransition(line);
            if (args.Length < 2) return false;
            if (IsOfficialTransitionId(args[1])) return true;
            if (args[1].Equals("fade", StringComparison.OrdinalIgnoreCase) ||
                args[1].Equals("fade_white", StringComparison.OrdinalIgnoreCase)) return true;
            return args.Length >= 4 && IsTransitionNumber(args[2]) && IsTransitionNumber(args[3]);
        }

        private static bool IsOfficialTransitionId(string value)
        {
            foreach (var digit in value)
                if (digit < '0' || digit > '9') return false;
            return value.Length != 0;
        }

        private static ScenarioTransitionTiming? ReadStagedTransition(string line, out string error)
        {
            var args = SplitTransition(line);
            var typeOrId = args[1];
            error = null;
            if (IsOfficialTransitionId(typeOrId))
            {
                if (args.Length != 2)
                    error = "An official transition ID takes no additional arguments.";
                else if (OfficialTransitions.Value == null)
                    error = $"Official transition table unavailable (ID {typeOrId}).";
                else if (!OfficialTransitions.Value.TryGetValue(typeOrId, out var row))
                    error = $"Unknown official transition ID '{typeOrId}'.";
                else if (TryResolveOfficialTransitionPhase(typeOrId, "Out", row.TransitionOut,
                             row.TransitionOutResource, out var coverType, out error) &&
                         TryResolveOfficialTransitionPhase(typeOrId, "In", row.TransitionIn,
                             row.TransitionInResource, out var revealType, out error))
                    return new ScenarioTransitionTiming(coverType, revealType,
                        row.TransitionOutDuration / 1000f, row.TransitionInDuration / 1000f);
            }
            else if (!ScreenEffect.TransitionController.SupportsStagedTransition(typeOrId))
                error = $"Unsupported two-duration transition: '{typeOrId}'.";
            else if (args.Length != 4 || !TryReadTransitionSeconds(args[2], out var cover) ||
                     !TryReadTransitionSeconds(args[3], out var reveal))
                error = "Expected two finite, non-negative transition durations.";
            else
                return new ScenarioTransitionTiming(typeOrId, typeOrId, cover, reveal);

            return null;
        }

        private static bool TryResolveOfficialTransitionPhase(string id, string phase, string type,
            string resource, out string effect, out string error)
        {
            effect = type;
            error = null;
            if (IsOfficialTransitionId(type))
            {
                if (string.IsNullOrWhiteSpace(resource))
                {
                    error = $"Official transition ID '{id}' has numeric {phase} type '{type}' but is missing table field Transition{phase}Resource.";
                    return false;
                }

                effect = Path.GetFileName(resource);
                if (effect.StartsWith("UI_FX_", StringComparison.OrdinalIgnoreCase))
                    effect = effect.Substring("UI_FX_".Length);
                if (effect.EndsWith("_In", StringComparison.OrdinalIgnoreCase))
                    effect = effect.Substring(0, effect.Length - "_In".Length);
                else if (effect.EndsWith("_Out", StringComparison.OrdinalIgnoreCase))
                    effect = effect.Substring(0, effect.Length - "_Out".Length);
            }

            if (effect.StartsWith("bgoverlap", StringComparison.OrdinalIgnoreCase))
                error = $"Official transition ID '{id}' {phase} phase '{effect}' requires background overlap rendering, which is unsupported in staged transitions.";
            else if (!ScreenEffect.TransitionController.SupportsStagedTransition(effect))
                error = $"Official transition ID '{id}' {phase} phase '{effect}' does not support two-stage transitions yet.";

            return error == null;
        }

        [Serializable]
        private sealed class OfficialTransitionRow
        {
            public long Name;
            public string TransitionOut;
            public string TransitionIn;
            public int TransitionOutDuration;
            public int TransitionInDuration;
            public string TransitionOutResource;
            public string TransitionInResource;
        }

        [Serializable]
        private sealed class OfficialTransitionTable
        {
            public OfficialTransitionRow[] Entries;
        }

        private static readonly Lazy<Dictionary<string, OfficialTransitionRow>> OfficialTransitions =
            new Lazy<Dictionary<string, OfficialTransitionRow>>(LoadOfficialTransitionTable);

        private static Dictionary<string, OfficialTransitionRow> LoadOfficialTransitionTable()
        {
            const string resource = "scenario_transition_table";
            try
            {
                var asset = Resources.Load<TextAsset>(resource);
                if (asset == null)
                    throw new InvalidDataException("Resource missing.");
                var table = JsonUtility.FromJson<OfficialTransitionTable>(asset.text);
                if (table?.Entries == null || table.Entries.Length == 0)
                    throw new InvalidDataException("No transition rows.");
                var rows = new Dictionary<string, OfficialTransitionRow>(table.Entries.Length, StringComparer.Ordinal);
                foreach (var row in table.Entries)
                {
                    if (row == null || row.Name <= 0 || string.IsNullOrWhiteSpace(row.TransitionOut) ||
                        string.IsNullOrWhiteSpace(row.TransitionIn) ||
                        row.TransitionOutDuration <= 0 || row.TransitionInDuration <= 0)
                        throw new InvalidDataException($"Invalid transition row (ID {row?.Name}).");
                    rows.Add(row.Name.ToString(CultureInfo.InvariantCulture), row);
                }
                return rows;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ScriptPreprocessor] Could not load {resource}.json: {ex.Message}");
                return null;
            }
        }

        private static bool IsTransitionNumber(string value) =>
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ||
            value.Equals("nan", StringComparison.OrdinalIgnoreCase) ||
            value.EndsWith("infinity", StringComparison.OrdinalIgnoreCase);

        private static bool TryReadTransitionSeconds(string value, out float seconds) =>
            float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) &&
            !float.IsNaN(seconds) && !float.IsInfinity(seconds) && seconds >= 0f;

        private static int FindStagedTransition(List<SourceLineEntry> entries, int opener)
        {
            var depth = 0;
            for (var i = opener + 1; i < entries.Count; i++)
            {
                var line = entries[i].Text;
                if (line.Equals("beat:", StringComparison.OrdinalIgnoreCase)) depth++;
                else if (IsEndBeat(line))
                {
                    if (depth == 0) break;
                    depth--;
                }
                else if (depth == 0 && IsStagedTransition(line)) return i;
            }
            return -1;
        }

        private static void ExpandAndEmitLine(PreprocessContext ctx, string line, int sourceLine)
        {
            if (line.Length == 0 ||
                line.StartsWith("//", StringComparison.Ordinal) ||
                line.StartsWith("=", StringComparison.Ordinal) ||
                StartsWithKeyword(line, "load") ||
                StartsWithKeyword(line, "target"))
            {
                ctx.EmitLine(line, sourceLine);
                return;
            }

            var outLines = new List<string>(4);
            ExpandSingleLine(ctx, line, sourceLine, outLines);
            for (var i = 0; i < outLines.Count; i++)
            {
                ctx.EmitLine(outLines[i], sourceLine);
            }
        }

        private static void ExpandSingleLine(PreprocessContext ctx, string line, int sourceLine, List<string> outLines)
        {
            if (string.IsNullOrEmpty(line))
            {
                outLines.Add(line ?? string.Empty);
                return;
            }

            if (line.StartsWith("//", StringComparison.Ordinal) ||
                line.StartsWith("=", StringComparison.Ordinal) ||
                StartsWithKeyword(line, "load") ||
                StartsWithKeyword(line, "target"))
            {
                outLines.Add(line);
                return;
            }

            // Handle delayed cue wrapper: `at <sec> <inner>` / `delay <sec> <inner>`
            if (ScenarioAdvanceRules.IsDelayed(line))
            {
                if (!ScenarioAdvanceRules.TryGetDelayedLeaf(line, out var inner))
                {
                    ctx.AddDiagnostic(sourceLine, "Error", "Expected a finite duration and a command in at/delay.");
                    return;
                }

                if (ScenarioAdvanceRules.IsForbiddenDelayedCommand(inner) ||
                    StartsWithKeyword(inner, "say") || StartsWithKeyword(inner, "sensei") ||
                    inner.StartsWith("\"", StringComparison.Ordinal) ||
                    TryParseColonDialogue(inner, out _, out _))
                {
                    ctx.AddDiagnostic(sourceLine, "Error", "Delayed commands cannot hold scenario line advance.");
                    return;
                }

                var innerOut = new List<string>(4);
                ExpandSingleLine(ctx, inner, sourceLine, innerOut);
                if (innerOut.Exists(ScenarioAdvanceRules.IsForbiddenDelayedCommand))
                {
                    ctx.AddDiagnostic(sourceLine, "Error", "Delayed commands cannot hold scenario line advance.");
                    return;
                }
                var delayPrefix = line.Substring(0, line.Length - inner.Length);
                foreach (var command in innerOut)
                    if (!string.IsNullOrEmpty(command)) outLines.Add(delayPrefix + command);
                return;
            }

            if (StartsWithKeyword(line, "char"))
            {
                HandleCharCommand(ctx, line, outLines);
                return;
            }

            if (StartsWithKeyword(line, "say"))
            {
                HandleSayCommand(ctx, line, sourceLine, outLines);
                return;
            }

            if (StartsWithKeyword(line, "sensei"))
            {
                var rest = line.Length > 6 ? line.Substring(6).Trim() : string.Empty;
                HandleSenseiCommand(ctx, rest, line, sourceLine, outLines);
                return;
            }

            if (StartsWithKeyword(line, "show"))
            {
                HandleShowCommand(ctx, line, outLines);
                return;
            }

            if (StartsWithKeyword(line, "hide"))
            {
                HandleHideCommand(ctx, line, outLines);
                return;
            }

            if (TryParseColonDialogue(line, out var speakerSpec, out var colonRest))
            {
                HandleColonDialogue(ctx, speakerSpec, colonRest, sourceLine, outLines);
                return;
            }

            if (TryHandleBareNarratorLine(ctx, line, sourceLine, outLines))
            {
                return;
            }

            var rewritten = ProcessCommandLine(ctx, line, sourceLine);
            outLines.Add(rewritten);
        }

        private static string NormalizeLine(string rawLine)
        {
            if (string.IsNullOrEmpty(rawLine)) return string.Empty;
            return rawLine.Replace("\r", string.Empty).Trim();
        }

        private static bool StartsWithKeyword(string line, string keyword)
        {
            if (string.IsNullOrEmpty(line) || line.Length < keyword.Length) return false;
            if (!line.StartsWith(keyword, StringComparison.OrdinalIgnoreCase)) return false;
            return line.Length == keyword.Length || char.IsWhiteSpace(line[keyword.Length]);
        }

        private static void RegisterCanonicalId(Dictionary<string, string> knownIds, string id)
        {
            if (!knownIds.ContainsKey(id))
            {
                knownIds[id] = id;
            }
        }

        private static void RegisterExplicitLoad(PreprocessContext ctx, string resourceType, string id)
        {
            if (string.IsNullOrEmpty(id)) return;

            switch (resourceType.ToLowerInvariant())
            {
                case "spr":
                case "sprc":
                case "custom":
                case "customc":
                case "char":
                case "charc":
                    RegisterCanonicalId(ctx.KnownSprIds, id);
                    break;
                case "bg":
                    RegisterCanonicalId(ctx.KnownBgIds, id);
                    break;
                case "cover":
                    RegisterCanonicalId(ctx.KnownCoverIds, id);
                    break;
                case "bgm":
                    RegisterCanonicalId(ctx.KnownBgmIds, id);
                    break;
                case "se":
                    RegisterCanonicalId(ctx.KnownSeIds, id);
                    break;
                case "voice":
                    RegisterCanonicalId(ctx.KnownVoiceIds, id);
                    break;
                case "amb":
                case "ambience":
                    RegisterCanonicalId(ctx.KnownAmbIds, id);
                    break;
                case "l2d":
                case "bgs":
                    RegisterCanonicalId(ctx.KnownL2dIds, id);
                    break;
                case "spinebg":
                    RegisterCanonicalId(ctx.KnownSpineBgIds, id);
                    break;
                case "video":
                    RegisterCanonicalId(ctx.KnownVideoIds, id);
                    break;
            }
        }

        private static void HandleCharCommand(PreprocessContext ctx, string line, List<string> outLines)
        {
            var tokens = TokenizeRespectingQuotes(line);
            if (tokens.Count >= 2)
            {
                var id = tokens[1].Value;
                if (!string.IsNullOrEmpty(id))
                {
                    if (ctx.KnownSprIds.TryGetValue(id, out var canonicalId))
                    {
                        id = canonicalId;
                    }

                    var hasNameOverride = false;
                    var nameOverride = string.Empty;
                    var hasClubOverride = false;
                    var clubOverride = string.Empty;
                    var hasSprOverride = false;
                    var sprOverride = string.Empty;
                    var isComm = false;
                    var positional = new List<Token>();

                    for (var i = 2; i < tokens.Count; i++)
                    {
                        var tok = tokens[i];
                        if (!tok.IsFullyQuoted && IsCommFlag(tok.Value))
                        {
                            isComm = true;
                        }
                        else if (!tok.IsFullyQuoted && TryParseKeyValue(tok.Value, "name", out var parsedName))
                        {
                            hasNameOverride = true;
                            nameOverride = parsedName;
                        }
                        else if (!tok.IsFullyQuoted && TryParseKeyValue(tok.Value, "club", out var parsedClub))
                        {
                            hasClubOverride = true;
                            clubOverride = parsedClub;
                        }
                        else if (!tok.IsFullyQuoted && TryParseKeyValue(tok.Value, "spr", out var parsedSpr))
                        {
                            hasSprOverride = true;
                            sprOverride = parsedSpr.Trim();
                        }
                        else
                        {
                            positional.Add(tok);
                        }
                    }

                    CharProfile profile;
                    if (!ctx.CharProfiles.TryGetValue(id, out profile))
                    {
                        profile = new CharProfile
                        {
                            DisplayName = id,
                            Club = string.Empty,
                            HasSprite = ctx.KnownSprIds.ContainsKey(id)
                        };
                    }

                    if (hasSprOverride)
                    {
                        if (positional.Count >= 1) profile.DisplayName = positional[0].Value;
                        if (positional.Count >= 2) profile.Club = positional[1].Value;
                        if (hasNameOverride) profile.DisplayName = nameOverride;
                        if (hasClubOverride) profile.Club = clubOverride;

                        if (sprOverride.Equals("none", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(sprOverride))
                        {
                            profile.HasSprite = ctx.KnownSprIds.ContainsKey(id) &&
                                                !sprOverride.Equals("none", StringComparison.OrdinalIgnoreCase);
                        }
                        else
                        {
                            profile.HasSprite = true;
                            EnsureImplicitSpr(ctx, id, sprOverride, isComm);
                        }

                        ctx.CharProfiles[id] = profile;
                    }
                    else if (positional.Count == 0)
                    {
                        if (hasNameOverride) profile.DisplayName = nameOverride;
                        if (hasClubOverride) profile.Club = clubOverride;

                        if (!hasNameOverride && !hasClubOverride && !ctx.KnownSprIds.ContainsKey(id))
                        {
                            if (TryAutoProbeSprAsset(ctx.LocalDataRoot, id, out var probedAsset))
                            {
                                profile.HasSprite = true;
                                EnsureImplicitSpr(ctx, id, probedAsset, isComm);
                            }
                        }

                        ctx.CharProfiles[id] = profile;
                    }
                    else if (positional.Count >= 3)
                    {
                        // Legacy 4-arg form: char <id> <sprAsset> <displayName> <club> [comm]
                        var sprAsset = positional[0].Value;
                        profile.DisplayName = positional[1].Value;
                        profile.Club = positional[2].Value;
                        if (hasNameOverride) profile.DisplayName = nameOverride;
                        if (hasClubOverride) profile.Club = clubOverride;

                        if (!string.IsNullOrEmpty(sprAsset) &&
                            !sprAsset.Equals("none", StringComparison.OrdinalIgnoreCase))
                        {
                            profile.HasSprite = true;
                            EnsureImplicitSpr(ctx, id, sprAsset, isComm);
                        }
                        else if (sprAsset.Equals("none", StringComparison.OrdinalIgnoreCase))
                        {
                            profile.HasSprite = false;
                        }

                        ctx.CharProfiles[id] = profile;
                    }
                    else
                    {
                        // positional.Count is 1 or 2: disambiguate legacy <sprAsset> [name] vs smart <displayName> [club]
                        var firstPos = positional[0];
                        var treatAsSprAsset = HasSprAsset(ctx.LocalDataRoot, firstPos.Value) ||
                                              (!firstPos.IsFullyQuoted && IsUnquotedAsciiSprAsset(firstPos.Value));

                        if (treatAsSprAsset)
                        {
                            var sprAsset = firstPos.Value;
                            if (positional.Count >= 2)
                            {
                                profile.DisplayName = positional[1].Value;
                            }
                            if (hasNameOverride) profile.DisplayName = nameOverride;
                            if (hasClubOverride) profile.Club = clubOverride;

                            profile.HasSprite = true;
                            ctx.CharProfiles[id] = profile;
                            EnsureImplicitSpr(ctx, id, sprAsset, isComm);
                        }
                        else
                        {
                            profile.DisplayName = firstPos.Value;
                            if (positional.Count >= 2)
                            {
                                profile.Club = positional[1].Value;
                            }
                            if (hasNameOverride) profile.DisplayName = nameOverride;
                            if (hasClubOverride) profile.Club = clubOverride;

                            if (ctx.KnownSprIds.ContainsKey(id))
                            {
                                profile.HasSprite = true;
                            }
                            else if (TryAutoProbeSprAsset(ctx.LocalDataRoot, id, out var probedAsset))
                            {
                                profile.HasSprite = true;
                                EnsureImplicitSpr(ctx, id, probedAsset, isComm);
                            }
                            else
                            {
                                profile.HasSprite = false;
                            }

                            ctx.CharProfiles[id] = profile;
                        }
                    }
                }
            }

            // Preserve original char line (MainControl treats `case "char": break;` as no-op)
            outLines.Add(line);
        }

        private static bool IsCommFlag(string value)
        {
            return value.Equals("comm", StringComparison.OrdinalIgnoreCase) ||
                   value.Equals("hologram", StringComparison.OrdinalIgnoreCase) ||
                   value.Equals("sprC", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsUnquotedAsciiSprAsset(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= 4) return false;
            if (!value.EndsWith("_spr", StringComparison.OrdinalIgnoreCase)) return false;

            for (var i = 0; i < value.Length; i++)
            {
                var c = value[i];
                if (c >= 128 || char.IsWhiteSpace(c)) return false;
            }
            return true;
        }

        private static bool TryAutoProbeSprAsset(string dataRootPath, string id, out string matchedAsset)
        {
            matchedAsset = null;
            if (string.IsNullOrEmpty(id)) return false;

            if (TryFindSprAssetName(dataRootPath, id + "_spr", out matchedAsset))
            {
                return true;
            }

            if (TryFindSprAssetName(dataRootPath, id, out matchedAsset))
            {
                return true;
            }

            return false;
        }

        private static bool HasSprAsset(string dataRootPath, string candidate)
        {
            return TryFindSprAssetName(dataRootPath, candidate, out _);
        }

        private static bool TryFindSprAssetName(string dataRootPath, string candidate, out string matchedName)
        {
            matchedName = null;
            if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(dataRootPath) || IsHttpUrl(dataRootPath))
            {
                return false;
            }

            for (var i = 0; i < candidate.Length; i++)
            {
                if (char.IsWhiteSpace(candidate[i])) return false;
            }

            var fsRoot = NormalizeLocalRoot(dataRootPath);
            if (string.IsNullOrEmpty(fsRoot)) return false;

            try
            {
                if (!SafePathResolver.TryResolveUnderRoot(fsRoot, "Spr", out var sprDir) || !Directory.Exists(sprDir))
                {
                    return false;
                }

                for (var e = 0; e < SprExtensions.Length; e++)
                {
                    if (SafePathResolver.TryResolveUnderRoot(sprDir, candidate + SprExtensions[e], out var candidatePath) &&
                        File.Exists(candidatePath))
                    {
                        matchedName = candidate;
                        return true;
                    }
                }

                var matchedFile = FindFileCaseInsensitive(sprDir, candidate, SprExtensions);
                if (!string.IsNullOrEmpty(matchedFile))
                {
                    var extIdx = matchedFile.LastIndexOf('.');
                    matchedName = extIdx > 0 ? matchedFile.Substring(0, extIdx) : matchedFile;
                    return true;
                }
            }
            catch
            {
                return false;
            }

            return false;
        }

        private static void HandleSayCommand(PreprocessContext ctx, string line, int sourceLine, List<string> outLines)
        {
            if (!TryTokenizeRespectingQuotes(line, out var tokens, out var hasUnclosedQuote))
            {
                outLines.Add(line);
                return;
            }

            if (hasUnclosedQuote)
            {
                ctx.AddDiagnostic(sourceLine, "Warning", "Unclosed quote in 'say' command.");
            }

            if (tokens.Count < 2)
            {
                outLines.Add(line);
                return;
            }

            string speakerToken;
            string dialogueText;
            int optionStartIndex;

            if (tokens[1].IsFullyQuoted)
            {
                speakerToken = string.Empty;
                dialogueText = tokens[1].Value;
                optionStartIndex = 2;
            }
            else if (tokens.Count >= 3)
            {
                speakerToken = tokens[1].Value;
                dialogueText = tokens[2].Value;
                optionStartIndex = 3;
            }
            else
            {
                speakerToken = string.Empty;
                dialogueText = tokens[1].Value;
                optionStartIndex = 2;
            }

            EmitDialogueSequence(ctx, speakerToken, dialogueText, tokens, optionStartIndex, sourceLine, outLines);
        }

        private static void HandleColonDialogue(
            PreprocessContext ctx,
            string speakerSpec,
            string rest,
            int sourceLine,
            List<string> outLines)
        {
            ParseSpeakerToken(speakerSpec, out var speakerId, out _);

            if (speakerId.Equals("sensei", StringComparison.OrdinalIgnoreCase))
            {
                HandleSenseiCommand(ctx, rest, speakerSpec + ": " + rest, sourceLine, outLines);
                return;
            }

            string dialogueText;
            List<Token> trailingTokens = null;
            var trailingStart = 0;

            if (string.IsNullOrEmpty(rest))
            {
                dialogueText = string.Empty;
            }
            else if (rest[0] == '"' || rest[0] == '`')
            {
                TryTokenizeRespectingQuotes(rest, out trailingTokens, out var hasUnclosedQuote);
                if (hasUnclosedQuote)
                {
                    ctx.AddDiagnostic(sourceLine, "Warning", "Unclosed quote in colon dialogue.");
                }

                dialogueText = trailingTokens.Count > 0 ? trailingTokens[0].Value : string.Empty;
                trailingStart = 1;
            }
            else
            {
                dialogueText = NormalizeUnquotedLineBreaks(rest);
            }

            EmitDialogueSequence(ctx, speakerSpec, dialogueText, trailingTokens, trailingStart, sourceLine, outLines);
        }

        private static bool TryHandleBareNarratorLine(PreprocessContext ctx, string line, int sourceLine, List<string> outLines)
        {
            if (string.IsNullOrEmpty(line) || line[0] != '"')
            {
                return false;
            }

            TryTokenizeRespectingQuotes(line, out var tokens, out var hasUnclosedQuote);
            if (tokens.Count != 1 || !tokens[0].IsFullyQuoted || tokens[0].QuoteChar != '"')
            {
                return false;
            }

            if (hasUnclosedQuote)
            {
                ctx.AddDiagnostic(sourceLine, "Warning", "Unclosed quote in narrator dialogue line.");
            }

            var safeText = SanitizeBackticks(tokens[0].Value);
            outLines.Add("t `` `` `" + safeText + "`");
            return true;
        }

        private static void EmitDialogueSequence(
            PreprocessContext ctx,
            string speakerSpec,
            string dialogueText,
            List<Token> trailingTokens,
            int trailingStartIndex,
            int sourceLine,
            List<string> outLines)
        {
            ParseSpeakerToken(speakerSpec, out var charId, out var modifierSpec);

            var mods = new DialogueModifiers();
            if (!string.IsNullOrEmpty(modifierSpec))
            {
                ParseModifiersFromList(modifierSpec, mods);
            }

            if (trailingTokens != null)
            {
                for (var i = trailingStartIndex; i < trailingTokens.Count; i++)
                {
                    var tok = trailingTokens[i];
                    if (tok.IsFullyQuoted) continue;
                    if (TryParseKeyValueParts(tok.Value, out var key, out var val))
                    {
                        ApplyKeyValueModifier(key, val, mods);
                    }
                }
            }

            var isExplicitNarrator = string.IsNullOrEmpty(charId) || charId == "_" || charId == "-";
            var isNamedNarrator = !isExplicitNarrator &&
                                  charId.Equals("narrator", StringComparison.OrdinalIgnoreCase) &&
                                  !ctx.KnownSprIds.ContainsKey(charId) &&
                                  !ctx.CharProfiles.ContainsKey(charId);
            var isNarrator = isExplicitNarrator || isNamedNarrator;

            string resolvedCharId = null;
            var hasLoadedSpr = !isNarrator && ctx.KnownSprIds.TryGetValue(charId, out resolvedCharId);
            var canonicalCharId = hasLoadedSpr ? resolvedCharId : charId;

            if (!isNarrator && hasLoadedSpr && ctx.CharProfiles.TryGetValue(canonicalCharId, out var sprProfile) && !sprProfile.HasSprite)
            {
                // Profile explicitly marked as spr=none (no active sprite)
                hasLoadedSpr = false;
            }

            string displayName;
            string club;

            if (isNarrator)
            {
                displayName = string.Empty;
                club = string.Empty;
            }
            else if (ctx.CharProfiles.TryGetValue(canonicalCharId, out var profile))
            {
                displayName = profile.DisplayName ?? canonicalCharId;
                club = profile.Club ?? string.Empty;
            }
            else
            {
                displayName = canonicalCharId;
                club = string.Empty;
            }

            if (mods.HasNameOverride) displayName = mods.NameOverride;
            if (mods.HasClubOverride) club = mods.ClubOverride;

            if (hasLoadedSpr)
            {
                if (!string.IsNullOrEmpty(mods.Pos))
                {
                    var normalizedSlot = NormalizeSlotName(mods.Pos);
                    if (ctx.ShownSprIds.Contains(canonicalCharId))
                    {
                        outLines.Add("s " + canonicalCharId + " pos " + normalizedSlot);
                    }
                    else
                    {
                        outLines.Add("spr show " + canonicalCharId + " " + normalizedSlot);
                        ctx.ShownSprIds.Add(canonicalCharId);
                    }
                }

                if (!string.IsNullOrEmpty(mods.State))
                {
                    outLines.Add("spr state " + canonicalCharId + " " + mods.State);
                }

                for (var i = 0; i < mods.Emotions.Count; i++)
                {
                    outLines.Add("spr emo " + canonicalCharId + " " + mods.Emotions[i]);
                }

                for (var i = 0; i < mods.Actions.Count; i++)
                {
                    EmitSpriteActionCommand(ctx, canonicalCharId, mods.Actions[i], outLines);
                }
            }

            if (!string.IsNullOrEmpty(mods.Talk))
            {
                if (!string.IsNullOrEmpty(mods.Voice))
                {
                    var inlineVoiceSpec = FormatInlineL2dVoiceSpec(mods.Voice);
                    outLines.Add(string.IsNullOrEmpty(inlineVoiceSpec)
                        ? "l2d talk " + mods.Talk
                        : "l2d talk " + mods.Talk + " voice=" + inlineVoiceSpec);
                }
                else
                {
                    outLines.Add("l2d talk " + mods.Talk);
                }
            }
            else if (!string.IsNullOrEmpty(mods.Voice))
            {
                var voiceId = RegisterImplicitVoice(ctx, mods.Voice);
                outLines.Add("voice play " + voiceId);
            }

            var safeName = SanitizeBackticks(displayName);
            var safeClub = SanitizeBackticks(club);
            var safeText = SanitizeBackticks(dialogueText);

            if (hasLoadedSpr)
            {
                outLines.Add("th " + canonicalCharId + " `" + safeName + "` `" + safeClub + "` `" + safeText + "`");
            }
            else
            {
                outLines.Add("t `" + safeName + "` `" + safeClub + "` `" + safeText + "`");
            }
        }

        private static void EmitSpriteActionCommand(PreprocessContext ctx, string canonicalCharId, string actionVerb, List<string> outLines)
        {
            if (string.IsNullOrEmpty(actionVerb)) return;

            var trimmed = actionVerb.Trim();
            if (trimmed.Equals("al", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("ar", StringComparison.OrdinalIgnoreCase))
            {
                ctx.ShownSprIds.Add(canonicalCharId);
            }
            else if (IsDisappearingSpriteVerb(trimmed))
            {
                ctx.ShownSprIds.Remove(canonicalCharId);
            }

            outLines.Add("s " + canonicalCharId + " " + trimmed);
        }

        private static bool IsDisappearingSpriteVerb(string verb)
        {
            return verb.Equals("hide", StringComparison.OrdinalIgnoreCase) ||
                   verb.Equals("hideD", StringComparison.OrdinalIgnoreCase) ||
                   verb.Equals("dl", StringComparison.OrdinalIgnoreCase) ||
                   verb.Equals("dr", StringComparison.OrdinalIgnoreCase) ||
                   verb.Equals("falldownl", StringComparison.OrdinalIgnoreCase) ||
                   verb.Equals("falldownr", StringComparison.OrdinalIgnoreCase) ||
                   verb.Equals("falldownleft", StringComparison.OrdinalIgnoreCase) ||
                   verb.Equals("falldownright", StringComparison.OrdinalIgnoreCase) ||
                   verb.Equals("falldownlauto", StringComparison.OrdinalIgnoreCase) ||
                   verb.Equals("falldownrauto", StringComparison.OrdinalIgnoreCase) ||
                   verb.Equals("falldownleftauto", StringComparison.OrdinalIgnoreCase) ||
                   verb.Equals("falldownrightauto", StringComparison.OrdinalIgnoreCase);
        }

        private static void ParseModifiersFromList(string spec, DialogueModifiers mods)
        {
            var items = SplitUnquoted(spec, ',');
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i].Trim();
                if (item.Length == 0) continue;

                if (TryParseKeyValueParts(item, out var key, out var value))
                {
                    ApplyKeyValueModifier(key, value, mods);
                }
                else
                {
                    var unquoted = UnquoteSingleSegment(item, out _);
                    ApplyPositionalModifier(unquoted, mods);
                }
            }
        }

        private static void ApplyKeyValueModifier(string key, string value, DialogueModifiers mods)
        {
            if (string.IsNullOrEmpty(key)) return;

            switch (key.Trim().ToLowerInvariant())
            {
                case "emo":
                    if (!string.IsNullOrEmpty(value)) mods.Emotions.Add(value.Trim());
                    break;
                case "act":
                    if (!string.IsNullOrEmpty(value)) mods.Actions.Add(value.Trim());
                    break;
                case "pos":
                    mods.Pos = value.Trim();
                    break;
                case "state":
                    mods.State = value.Trim();
                    break;
                case "talk":
                    mods.Talk = value.Trim();
                    break;
                case "voice":
                    mods.Voice = value.Trim();
                    break;
                case "name":
                    mods.HasNameOverride = true;
                    mods.NameOverride = value;
                    break;
                case "club":
                    mods.HasClubOverride = true;
                    mods.ClubOverride = value;
                    break;
            }
        }

        private static void ApplyPositionalModifier(string item, DialogueModifiers mods)
        {
            if (string.IsNullOrEmpty(item)) return;

            if (IsKnownEmotionName(item))
            {
                mods.Emotions.Add(item);
            }
            else if (KnownActionVerbs.Contains(item))
            {
                mods.Actions.Add(item);
            }
            else if (KnownSlotNames.Contains(item))
            {
                mods.Pos = item;
            }
            else
            {
                mods.State = item;
            }
        }

        private static bool IsKnownEmotionName(string item)
        {
            return ScenarioVocabulary.IsKnownEmotion(item);
        }

        private static void HandleSenseiCommand(
            PreprocessContext ctx,
            string rest,
            string rawLine,
            int sourceLine,
            List<string> outLines)
        {
            if (string.IsNullOrEmpty(rest))
            {
                outLines.Add(rawLine);
                return;
            }

            // Support optional colon right after `sensei` (e.g. `sensei: "..."`)
            if (rest[0] == ':')
            {
                rest = rest.Substring(1).Trim();
                if (string.IsNullOrEmpty(rest))
                {
                    outLines.Add(rawLine);
                    return;
                }
            }

            var options = ParseSenseiOptions(rest, sourceLine, ctx.Result.Diagnostics);
            if (options.Count == 0)
            {
                outLines.Add(rawLine);
                return;
            }

            string targetName;
            do
            {
                ctx.SenseiCounter++;
                targetName = "__sensei_" + ctx.SenseiCounter;
            } while (!ctx.KnownTargetNames.Add(targetName));

            var sb = new StringBuilder("button");
            var safeTarget = SanitizeBackticks(targetName);
            for (var i = 0; i < options.Count; i++)
            {
                sb.Append(" `").Append(SanitizeBackticks(options[i])).Append("` `").Append(safeTarget).Append('`');
            }

            outLines.Add(sb.ToString());
            outLines.Add("target " + targetName);
        }

        private static List<string> ParseSenseiOptions(string rest, int sourceLine, List<string> diagnostics)
        {
            var options = new List<string>();
            var pipeParts = SplitUnquoted(rest, '|');

            if (pipeParts.Count > 1)
            {
                for (var i = 0; i < pipeParts.Count; i++)
                {
                    var seg = pipeParts[i].Trim();
                    if (seg.Length == 0) continue;

                    var text = UnquoteSingleSegment(seg, out var unclosed);
                    if (unclosed)
                    {
                        diagnostics.Add("[Script L" + sourceLine + "] Warning: Unclosed quote in 'sensei' command.");
                    }
                    options.Add(text);
                }
                return options;
            }

            TryTokenizeRespectingQuotes(rest, out var tokens, out var hasUnclosedQuote);
            if (hasUnclosedQuote)
            {
                diagnostics.Add("[Script L" + sourceLine + "] Warning: Unclosed quote in 'sensei' command.");
            }

            if (tokens.Count == 0)
            {
                return options;
            }

            var allQuoted = true;
            for (var i = 0; i < tokens.Count; i++)
            {
                if (!tokens[i].IsFullyQuoted)
                {
                    allQuoted = false;
                    break;
                }
            }

            if (allQuoted && tokens.Count >= 2)
            {
                for (var i = 0; i < tokens.Count; i++)
                {
                    options.Add(tokens[i].Value);
                }
                return options;
            }

            if (tokens.Count == 1)
            {
                var val = tokens[0].IsFullyQuoted
                    ? tokens[0].Value
                    : NormalizeUnquotedLineBreaks(tokens[0].Value);
                options.Add(val);
                return options;
            }

            var joined = new StringBuilder();
            for (var i = 0; i < tokens.Count; i++)
            {
                if (i > 0) joined.Append(' ');
                joined.Append(tokens[i].Value);
            }
            options.Add(NormalizeUnquotedLineBreaks(joined.ToString()));
            return options;
        }

        private static void HandleShowCommand(PreprocessContext ctx, string line, List<string> outLines)
        {
            var tokens = line.Split(WhitespaceSeparators, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2)
            {
                outLines.Add(line);
                return;
            }

            // Support 2-arg form `show aru left` or `show aru -3.5`
            if (tokens.Length == 3 &&
                tokens[1].IndexOf('@') < 0 &&
                !ctx.KnownSprIds.ContainsKey(tokens[2]) &&
                IsSlotOrNumericX(tokens[2]))
            {
                var id = ResolveCanonicalSprId(ctx, tokens[1]);
                var slot = NormalizeSlotName(tokens[2]);
                outLines.Add("spr show " + id + " " + slot);
                ctx.ShownSprIds.Add(id);
                return;
            }

            var withoutSlotCount = 0;
            for (var i = 1; i < tokens.Length; i++)
            {
                var spec = tokens[i];
                var atIdx = spec.IndexOf('@');
                if (atIdx > 0 && atIdx < spec.Length - 1)
                {
                    var rawId = spec.Substring(0, atIdx);
                    var slot = NormalizeSlotName(spec.Substring(atIdx + 1));
                    var id = ResolveCanonicalSprId(ctx, rawId);
                    outLines.Add("spr show " + id + " " + slot);
                    ctx.ShownSprIds.Add(id);
                }
                else
                {
                    var id = ResolveCanonicalSprId(ctx, spec);
                    outLines.Add("spr show " + id);
                    ctx.ShownSprIds.Add(id);
                    withoutSlotCount++;
                }
            }

            if (withoutSlotCount >= 2)
            {
                outLines.Add("spr layout");
            }
        }

        private static void HandleHideCommand(PreprocessContext ctx, string line, List<string> outLines)
        {
            var tokens = line.Split(WhitespaceSeparators, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2)
            {
                outLines.Add(line);
                return;
            }

            if (tokens.Length == 2 && tokens[1].Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                outLines.Add("s hide all");
                ctx.ShownSprIds.Clear();
                return;
            }

            for (var i = 1; i < tokens.Length; i++)
            {
                var id = ResolveCanonicalSprId(ctx, tokens[i]);
                outLines.Add("s " + id + " hide");
                ctx.ShownSprIds.Remove(id);
            }
        }

        private static string ResolveCanonicalSprId(PreprocessContext ctx, string rawId)
        {
            return ctx.KnownSprIds.TryGetValue(rawId, out var canonicalId) ? canonicalId : rawId;
        }

        private static bool IsSlotOrNumericX(string token)
        {
            if (string.IsNullOrEmpty(token)) return false;
            if (KnownSlotNames.Contains(token)) return true;
            return float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
        }

        private static string NormalizeSlotName(string slot)
        {
            return slot;
        }

        private static bool TryParseChoiceOpener(string line, out bool hasHighlight, out int highlightIndex)
        {
            hasHighlight = false;
            highlightIndex = 0;

            if (string.IsNullOrEmpty(line)) return false;
            if (!line.StartsWith("choice", StringComparison.OrdinalIgnoreCase)) return false;

            if (line.Length == 6)
            {
                return true;
            }

            var next = line[6];
            if (next != ':' && next != '(' && !char.IsWhiteSpace(next))
            {
                return false;
            }

            var rest = line.Substring(6).Trim();
            if (rest.EndsWith(":", StringComparison.Ordinal))
            {
                rest = rest.Substring(0, rest.Length - 1).Trim();
            }

            if (rest.Length == 0)
            {
                return true;
            }

            if (rest.StartsWith("(", StringComparison.Ordinal) && rest.EndsWith(")", StringComparison.Ordinal))
            {
                rest = rest.Substring(1, rest.Length - 2).Trim();
            }

            if (TryParseKeyValue(rest, "highlight", out var hlVal))
            {
                rest = hlVal.Trim();
            }

            if (int.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
            {
                hasHighlight = true;
                highlightIndex = parsed;
                return true;
            }

            return false;
        }

        private static bool IsEndChoiceLine(string line)
        {
            if (string.IsNullOrEmpty(line)) return false;
            if (line.Equals("endchoice", StringComparison.OrdinalIgnoreCase)) return true;

            if (!StartsWithKeyword(line, "end")) return false;
            var rest = line.Substring(3).Trim();
            return rest.Equals("choice", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsChoiceOptionHeader(string line)
        {
            if (string.IsNullOrEmpty(line) || line.Length < 2) return false;
            return line[0] == '-' && char.IsWhiteSpace(line[1]);
        }

        private static string ParseChoiceOptionLabel(string line, int sourceLine, List<string> diagnostics)
        {
            var afterDash = line.Substring(1).Trim();
            if (afterDash.Length == 0) return string.Empty;

            if (afterDash[0] == '"' || afterDash[0] == '`')
            {
                TryTokenizeRespectingQuotes(afterDash, out var tokens, out var hasUnclosedQuote);
                if (hasUnclosedQuote)
                {
                    diagnostics.Add("[Script L" + sourceLine + "] Warning: Unclosed quote in 'choice' option.");
                }
                return tokens.Count > 0 ? tokens[0].Value : string.Empty;
            }

            if (afterDash.EndsWith(":", StringComparison.Ordinal))
            {
                afterDash = afterDash.Substring(0, afterDash.Length - 1).TrimEnd();
            }

            return NormalizeUnquotedLineBreaks(afterDash);
        }

        private static void CompileChoiceBlock(PreprocessContext ctx, ChoiceBlockState block)
        {
            if (block.Options.Count == 0)
            {
                ctx.AddDiagnostic(block.OpenSourceLine, "Warning", "Empty 'choice' block has no options.");
                return;
            }

            if (block.Options.Count > 3)
            {
                ctx.AddDiagnostic(
                    block.OpenSourceLine,
                    "Warning",
                    "'choice' has " + block.Options.Count + " options (UI supports up to 3 buttons).");
            }

            int blockId;
            string endTarget;
            do
            {
                ctx.ChoiceCounter++;
                blockId = ctx.ChoiceCounter;
                endTarget = "__choice_" + blockId + "_end";
            } while (!ctx.KnownTargetNames.Add(endTarget));

            var optTargets = new string[block.Options.Count];
            var optHasBody = new bool[block.Options.Count];

            for (var i = 0; i < block.Options.Count; i++)
            {
                var opt = block.Options[i];
                if (HasExecutableBodyLines(opt.BodyLines))
                {
                    optHasBody[i] = true;
                    var optTarget = "__choice_" + blockId + "_opt_" + (i + 1);
                    while (!ctx.KnownTargetNames.Add(optTarget))
                    {
                        optTarget += "_";
                    }
                    optTargets[i] = optTarget;
                }
                else
                {
                    optHasBody[i] = false;
                    optTargets[i] = endTarget;
                }
            }

            var btnSb = new StringBuilder();
            if (block.HasHighlight)
            {
                btnSb.Append("buttonS ").Append(block.HighlightIndex);
            }
            else
            {
                btnSb.Append("button");
            }

            for (var i = 0; i < block.Options.Count; i++)
            {
                btnSb.Append(" `")
                    .Append(SanitizeBackticks(block.Options[i].Label))
                    .Append("` `")
                    .Append(SanitizeBackticks(optTargets[i]))
                    .Append('`');
            }

            ctx.EmitLine(btnSb.ToString(), block.OpenSourceLine);

            var lastEmittedLine = block.OpenSourceLine;
            for (var i = 0; i < block.Options.Count; i++)
            {
                var opt = block.Options[i];
                var optHeaderLine = opt.HeaderSourceLine > 0 ? opt.HeaderSourceLine : lastEmittedLine;
                if (optHeaderLine > lastEmittedLine) lastEmittedLine = optHeaderLine;

                if (!optHasBody[i]) continue;

                ctx.EmitLine("target " + optTargets[i], optHeaderLine);
                var startIdx = ctx.Result.ExpandedLines.Count;
                ProcessLineSequence(ctx, opt.BodyLines);

                var optEndLine = optHeaderLine;
                for (var b = opt.BodyLines.Count - 1; b >= 0; b--)
                {
                    if (opt.BodyLines[b].SourceLine > optEndLine)
                    {
                        optEndLine = opt.BodyLines[b].SourceLine;
                        break;
                    }
                }
                if (optEndLine > lastEmittedLine) lastEmittedLine = optEndLine;

                var lastCmd = FindLastNonEmptyCommand(ctx.Result.ExpandedLines, startIdx);
                if (!StartsWithKeyword(lastCmd, "jump") && !StartsWithKeyword(lastCmd, "end"))
                {
                    ctx.EmitLine("jump " + endTarget, optEndLine);
                }
            }

            var endSourceLine = block.CloseSourceLine > 0 ? block.CloseSourceLine : lastEmittedLine;
            ctx.EmitLine("target " + endTarget, endSourceLine);
        }

        private static bool HasExecutableBodyLines(List<SourceLineEntry> bodyLines)
        {
            for (var i = 0; i < bodyLines.Count; i++)
            {
                var text = bodyLines[i].Text;
                if (text.Length > 0 && !text.StartsWith("//", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static string FindLastNonEmptyCommand(List<string> lines, int startIndex)
        {
            for (var i = lines.Count - 1; i >= startIndex; i--)
            {
                var line = lines[i];
                if (!string.IsNullOrEmpty(line) && !line.StartsWith("//", StringComparison.Ordinal))
                {
                    return line;
                }
            }
            return string.Empty;
        }

        private static bool TryParseColonDialogue(string line, out string speakerSpec, out string rest)
        {
            speakerSpec = string.Empty;
            rest = string.Empty;
            if (string.IsNullOrEmpty(line)) return false;

            var first = line[0];
            if (first == '"' || first == '`' || first == '=') return false;
            if (first == '-' && line.Length > 1 && char.IsWhiteSpace(line[1])) return false;

            var i = 0;
            var len = line.Length;
            while (i < len && !char.IsWhiteSpace(line[i]) && line[i] != '(' && line[i] != ':' && line[i] != '"' && line[i] != '`')
            {
                i++;
            }

            if (i == 0 || i >= len) return false;

            var id = line.Substring(0, i);
            if (ReservedColonKeywords.Contains(id)) return false;

            if (line[i] == '(')
            {
                i++;
                var quote = '\0';
                var foundClose = false;
                while (i < len)
                {
                    var c = line[i];
                    if (quote != '\0')
                    {
                        if (quote == '"' && c == '\\' && i + 1 < len && (line[i + 1] == '"' || line[i + 1] == '\\'))
                        {
                            i += 2;
                            continue;
                        }
                        if (c == quote)
                        {
                            quote = '\0';
                        }
                        i++;
                        continue;
                    }

                    if (c == '"' || c == '`')
                    {
                        quote = c;
                        i++;
                        continue;
                    }

                    if (c == ')')
                    {
                        foundClose = true;
                        i++;
                        break;
                    }
                    i++;
                }

                if (!foundClose) return false;
            }

            var specEnd = i;
            while (i < len && char.IsWhiteSpace(line[i])) i++;
            if (i >= len || line[i] != ':') return false;

            // Avoid matching URL schemes such as http://
            if (i + 2 < len && line[i + 1] == '/' && line[i + 2] == '/') return false;

            speakerSpec = line.Substring(0, specEnd).Trim();
            rest = line.Substring(i + 1).Trim();
            return speakerSpec.Length > 0;
        }

        private static string ProcessCommandLine(PreprocessContext ctx, string line, int sourceLine)
        {
            if (string.IsNullOrEmpty(line)) return line;

            if (!TryTokenizeRespectingQuotes(line, out var parsedTokens, out _) || parsedTokens.Count == 0)
            {
                return line;
            }

            var tokens = new string[parsedTokens.Count];
            for (var t = 0; t < parsedTokens.Count; t++)
            {
                tokens[t] = parsedTokens[t].IsFullyQuoted
                    ? "`" + SanitizeBackticks(parsedTokens[t].Value) + "`"
                    : parsedTokens[t].Value;
            }

            var cmd = parsedTokens[0].Value.ToLowerInvariant();
            switch (cmd)
            {
                case "label":
                    return NormalizeSingleArgBacktickCommand(line, "label", sourceLine, ctx.Result.Diagnostics);
                case "banner":
                    return NormalizeSingleArgBacktickCommand(line, "banner", sourceLine, ctx.Result.Diagnostics);
                case "banner2":
                    return NormalizeBanner2Command(line, sourceLine, ctx.Result.Diagnostics);
                case "nextepisode":
                    return NormalizeNextEpisodeCommand(ctx, line, sourceLine);
                case "end":
                    return NormalizeEndCommand(line, sourceLine, ctx.Result.Diagnostics);
                case "button":
                    return NormalizeButtonCommand(line, false, sourceLine, ctx.Result.Diagnostics);
                case "buttons":
                    return NormalizeButtonCommand(line, true, sourceLine, ctx.Result.Diagnostics);
                case "st":
                case "stm":
                case "str":
                    return NormalizeSubtitleCommandLine(line, sourceLine, ctx.Result.Diagnostics);
                case "spr":
                    return tokens.Length >= 2 ? ProcessSprCommand(ctx, line, tokens) : line;
                case "s":
                    return tokens.Length >= 2 ? ProcessSCommand(ctx, line, tokens) : line;
                case "bg":
                    return tokens.Length >= 2 ? ProcessBgCommand(ctx, line, tokens) : line;
                case "spinebg":
                    return tokens.Length >= 2 ? ProcessSpineBgTokens(ctx, line, tokens, 1) : line;
                case "cover":
                    return tokens.Length >= 2 ? ProcessCoverCommand(ctx, line, tokens) : line;
                case "bgm":
                    return tokens.Length >= 2 ? ProcessBgmCommand(ctx, line, tokens, sourceLine) : line;
                case "se":
                    return tokens.Length >= 2 ? ProcessSeCommand(ctx, line, tokens) : line;
                case "voice":
                    return tokens.Length >= 2 ? ProcessVoiceCommand(ctx, line, tokens) : line;
                case "amb":
                case "ambience":
                    return tokens.Length >= 2 ? ProcessAmbCommand(ctx, line, tokens) : line;
                case "l2d":
                case "bgs":
                    return tokens.Length >= 2 ? ProcessL2dCommand(ctx, line, tokens) : line;
                default:
                    if (tokens.Length >= 2 &&
                        !BuiltInCommandKeywords.Contains(parsedTokens[0].Value) &&
                        KnownSprVerbs.Contains(parsedTokens[1].Value))
                    {
                        var rawHead = parsedTokens[0].Value;
                        var hasCanonical = ctx.KnownSprIds.TryGetValue(rawHead, out var canonicalSprId);
                        var targetId = hasCanonical ? canonicalSprId : rawHead;
                        TrackSpriteVisibility(ctx, parsedTokens[1].Value, targetId);
                        if (hasCanonical && !string.Equals(rawHead, canonicalSprId, StringComparison.Ordinal))
                        {
                            return ReplaceTokenIfChanged(line, tokens, 0, canonicalSprId);
                        }
                    }
                    return line;
            }
        }

        private static string NormalizeSingleArgBacktickCommand(string line, string keyword, int sourceLine, List<string> diagnostics)
        {
            TryTokenizeRespectingQuotes(line, out var tokens, out var hasUnclosedQuote);
            if (hasUnclosedQuote)
            {
                diagnostics.Add("[Script L" + sourceLine + "] Warning: Unclosed quote in '" + keyword + "' command.");
            }

            if (tokens.Count < 2) return line;

            string text;
            if (tokens.Count == 2)
            {
                text = tokens[1].Value;
            }
            else
            {
                var sb = new StringBuilder(tokens[1].Value);
                for (var i = 2; i < tokens.Count; i++)
                {
                    sb.Append(' ').Append(tokens[i].Value);
                }
                text = sb.ToString();
            }

            return keyword + " `" + SanitizeBackticks(text) + "`";
        }

        private static string NormalizeBanner2Command(string line, int sourceLine, List<string> diagnostics)
        {
            TryTokenizeRespectingQuotes(line, out var tokens, out var hasUnclosedQuote);
            if (hasUnclosedQuote)
            {
                diagnostics.Add("[Script L" + sourceLine + "] Warning: Unclosed quote in 'banner2' command.");
            }

            if (tokens.Count < 2) return line;
            if (tokens.Count == 2)
            {
                return "banner2 `" + SanitizeBackticks(tokens[1].Value) + "`";
            }

            return "banner2 `" + SanitizeBackticks(tokens[1].Value) + "` `" + SanitizeBackticks(tokens[2].Value) + "`";
        }

        private static string NormalizeNextEpisodeCommand(PreprocessContext ctx, string line, int sourceLine)
        {
            TryTokenizeRespectingQuotes(line, out var tokens, out var hasUnclosedQuote);
            if (hasUnclosedQuote)
            {
                ctx.Result.Diagnostics.Add("[Script L" + sourceLine + "] Warning: Unclosed quote in 'nextepisode' command.");
            }

            if (tokens.Count < 2) return line;

            string bgId = null;
            var positional = new List<Token>(2);
            for (var i = 1; i < tokens.Count; i++)
            {
                var tok = tokens[i];
                if (!tok.IsFullyQuoted && TryParseKeyValue(tok.Value, "bg", out var parsedBg))
                {
                    var trimmedBg = parsedBg.Trim().Trim('"', '`');
                    if (!string.IsNullOrEmpty(trimmedBg))
                    {
                        bgId = EnsureImplicitBg(ctx, trimmedBg);
                    }
                }
                else
                {
                    positional.Add(tok);
                }
            }

            if (positional.Count == 0)
            {
                return string.IsNullOrEmpty(bgId) ? line : "nextepisode `` bg=" + bgId;
            }

            var sb = new StringBuilder("nextepisode `");
            sb.Append(SanitizeBackticks(positional[0].Value)).Append('`');
            if (positional.Count >= 2)
            {
                sb.Append(" `").Append(SanitizeBackticks(positional[1].Value)).Append('`');
            }

            if (!string.IsNullOrEmpty(bgId))
            {
                sb.Append(" bg=").Append(bgId);
            }

            return sb.ToString();
        }

        private static bool IsEndOptionFlag(string token)
        {
            return token.Equals("keepbgm", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("mute", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("official", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("extended", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("slow", StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeEndCommand(string line, int sourceLine, List<string> diagnostics)
        {
            TryTokenizeRespectingQuotes(line, out var tokens, out var hasUnclosedQuote);
            if (hasUnclosedQuote)
            {
                diagnostics.Add("[Script L" + sourceLine + "] Warning: Unclosed quote in 'end' command.");
            }

            if (tokens.Count < 3 || !tokens[1].Value.Equals("finish", StringComparison.OrdinalIgnoreCase))
            {
                return line;
            }

            var titleIdx = -1;
            for (var i = 2; i < tokens.Count; i++)
            {
                if (tokens[i].IsFullyQuoted || !IsEndOptionFlag(tokens[i].Value))
                {
                    titleIdx = i;
                    break;
                }
            }

            if (titleIdx < 0)
            {
                return line;
            }

            var sb = new StringBuilder("end finish");
            for (var i = 2; i < tokens.Count; i++)
            {
                if (i == titleIdx)
                {
                    sb.Append(" `").Append(SanitizeBackticks(tokens[i].Value)).Append('`');
                }
                else
                {
                    sb.Append(' ').Append(tokens[i].Value);
                }
            }

            return sb.ToString();
        }

        private static string NormalizeButtonCommand(string line, bool isTimedButtonS, int sourceLine, List<string> diagnostics)
        {
            var cmdName = isTimedButtonS ? "buttonS" : "button";
            TryTokenizeRespectingQuotes(line, out var tokens, out var hasUnclosedQuote);
            if (hasUnclosedQuote)
            {
                diagnostics.Add("[Script L" + sourceLine + "] Warning: Unclosed quote in '" + cmdName + "' command.");
            }

            var pairStart = isTimedButtonS ? 2 : 1;
            if (isTimedButtonS)
            {
                if (tokens.Count < 2 || !int.TryParse(tokens[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                {
                    diagnostics.Add("[Script L" + sourceLine + "] Warning: Malformed 'buttonS' command (expected auto-select index).");
                    return line;
                }
            }

            var argCount = tokens.Count - pairStart;
            if (argCount <= 0 || argCount % 2 != 0)
            {
                diagnostics.Add("[Script L" + sourceLine + "] Warning: Malformed '" + cmdName + "' command (expected pairs of option and target).");
                return line;
            }

            var sb = new StringBuilder(cmdName);
            if (isTimedButtonS)
            {
                sb.Append(' ').Append(tokens[1].Value);
            }

            for (var i = pairStart; i < tokens.Count; i += 2)
            {
                sb.Append(" `")
                    .Append(SanitizeBackticks(tokens[i].Value))
                    .Append("` `")
                    .Append(SanitizeBackticks(tokens[i + 1].Value))
                    .Append('`');
            }

            return sb.ToString();
        }

        private static string NormalizeSubtitleCommandLine(string line, int sourceLine, List<string> diagnostics)
        {
            TryTokenizeRespectingQuotes(line, out var tokens, out var hasUnclosedQuote);
            if (hasUnclosedQuote)
            {
                diagnostics.Add("[Script L" + sourceLine + "] Warning: Unclosed quote in subtitle command.");
            }

            if (tokens.Count < 2) return line;
            if (tokens.Count >= 2 && tokens[1].Value.Equals("clear", StringComparison.OrdinalIgnoreCase))
            {
                return line;
            }

            var quotedIdx = -1;
            for (var i = 1; i < tokens.Count; i++)
            {
                if (tokens[i].IsFullyQuoted)
                {
                    quotedIdx = i;
                    break;
                }
            }

            if (quotedIdx < 0)
            {
                return line;
            }

            var sb = new StringBuilder(tokens[0].Value);
            for (var i = 1; i < quotedIdx; i++)
            {
                sb.Append(' ').Append(tokens[i].Value);
            }

            sb.Append(" `").Append(SanitizeBackticks(tokens[quotedIdx].Value)).Append('`');

            for (var i = quotedIdx + 1; i < tokens.Count; i++)
            {
                sb.Append(' ').Append(tokens[i].Value);
            }

            return sb.ToString();
        }

        private static string ProcessSprCommand(PreprocessContext ctx, string line, string[] tokens)
        {
            var action = UnwrapBackticks(tokens[1]);
            if (action.Equals("layout", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("autolayout", StringComparison.OrdinalIgnoreCase))
            {
                return line;
            }

            if (tokens.Length < 3) return line;

            var targetArg = UnwrapBackticks(tokens[2]);
            if ((action.Equals("hide", StringComparison.OrdinalIgnoreCase) ||
                 action.Equals("hideD", StringComparison.OrdinalIgnoreCase)) &&
                targetArg.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                if (ctx.KnownSprIds.TryGetValue(targetArg, out var allCanonicalId))
                {
                    ctx.ShownSprIds.Remove(allCanonicalId);
                    return ReplaceTokenIfChanged(line, tokens, 2, FormatPreloadPathArg(allCanonicalId));
                }

                ctx.ShownSprIds.Clear();
                return line;
            }

            if (KnownSprVerbs.Contains(action))
            {
                var hasCanonical = ctx.KnownSprIds.TryGetValue(targetArg, out var canonicalId);
                var targetId = hasCanonical ? canonicalId : targetArg;
                TrackSpriteVisibility(ctx, action, targetId);
                if (hasCanonical)
                {
                    return ReplaceTokenIfChanged(line, tokens, 2, FormatPreloadPathArg(canonicalId));
                }
            }

            return line;
        }

        private static string ProcessSCommand(PreprocessContext ctx, string line, string[] tokens)
        {
            var second = UnwrapBackticks(tokens[1]);
            if (second.Equals("layout", StringComparison.OrdinalIgnoreCase) ||
                second.Equals("autolayout", StringComparison.OrdinalIgnoreCase))
            {
                return line;
            }

            if (tokens.Length < 3) return line;

            var third = UnwrapBackticks(tokens[2]);
            if ((second.Equals("hide", StringComparison.OrdinalIgnoreCase) ||
                 second.Equals("hideD", StringComparison.OrdinalIgnoreCase)) &&
                third.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                if (ctx.KnownSprIds.TryGetValue(third, out var allCanonicalId))
                {
                    ctx.ShownSprIds.Remove(allCanonicalId);
                    return ReplaceTokenIfChanged(line, tokens, 2, FormatPreloadPathArg(allCanonicalId));
                }

                ctx.ShownSprIds.Clear();
                return line;
            }

            if (KnownSprVerbs.Contains(third))
            {
                var hasCanonical = ctx.KnownSprIds.TryGetValue(second, out var canonicalId);
                var targetId = hasCanonical ? canonicalId : second;
                TrackSpriteVisibility(ctx, third, targetId);
                if (hasCanonical)
                {
                    return ReplaceTokenIfChanged(line, tokens, 1, FormatPreloadPathArg(canonicalId));
                }
            }

            return line;
        }

        private static void TrackSpriteVisibility(PreprocessContext ctx, string verb, string id)
        {
            if (string.IsNullOrEmpty(verb) || string.IsNullOrEmpty(id)) return;

            if (verb.Equals("show", StringComparison.OrdinalIgnoreCase) ||
                verb.Equals("showD", StringComparison.OrdinalIgnoreCase) ||
                verb.Equals("al", StringComparison.OrdinalIgnoreCase) ||
                verb.Equals("ar", StringComparison.OrdinalIgnoreCase))
            {
                ctx.ShownSprIds.Add(id);
            }
            else if (IsDisappearingSpriteVerb(verb))
            {
                if (id.Equals("all", StringComparison.OrdinalIgnoreCase) && !ctx.KnownSprIds.ContainsKey("all"))
                {
                    ctx.ShownSprIds.Clear();
                }
                else
                {
                    ctx.ShownSprIds.Remove(id);
                }
            }
        }

        private static string ReplaceTokenIfChanged(string line, string[] tokens, int index, string canonicalId)
        {
            if (string.IsNullOrEmpty(canonicalId) || string.Equals(canonicalId, tokens[index], StringComparison.Ordinal))
            {
                return line;
            }

            tokens[index] = canonicalId;
            return string.Join(" ", tokens);
        }

        private static string UnwrapBackticks(string token)
        {
            if (!string.IsNullOrEmpty(token) && token.Length >= 2 && token[0] == '`' && token[token.Length - 1] == '`')
            {
                return token.Substring(1, token.Length - 2);
            }
            return token;
        }

        private static string FormatPreloadPathArg(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            for (var i = 0; i < value.Length; i++)
            {
                if (char.IsWhiteSpace(value[i]))
                {
                    return "`" + SanitizeBackticks(value) + "`";
                }
            }
            return value;
        }

        private static string ProcessBgCommand(PreprocessContext ctx, string line, string[] tokens)
        {
            var action = UnwrapBackticks(tokens[1]);
            if (action.Equals("spine", StringComparison.OrdinalIgnoreCase))
            {
                return ProcessSpineBgTokens(ctx, line, tokens, 2);
            }

            if (action.Equals("set", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("change", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("crossfade", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("fade", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length >= 3)
                {
                    var canonicalId = EnsureImplicitBg(ctx, UnwrapBackticks(tokens[2]));
                    return ReplaceTokenIfChanged(line, tokens, 2, FormatPreloadPathArg(canonicalId));
                }
                return line;
            }

            if (!KnownBgVerbs.Contains(action))
            {
                tokens[1] = FormatPreloadPathArg(EnsureImplicitBg(ctx, action));
                return "bg set " + string.Join(" ", tokens, 1, tokens.Length - 1);
            }

            return line;
        }

        private static string ProcessSpineBgTokens(PreprocessContext ctx, string line, string[] tokens, int startIndex)
        {
            if (tokens.Length <= startIndex) return line;

            var sub = UnwrapBackticks(tokens[startIndex]);
            if (sub.Equals("show", StringComparison.OrdinalIgnoreCase) ||
                sub.Equals("anim", StringComparison.OrdinalIgnoreCase) ||
                sub.Equals("anims", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length > startIndex + 1)
                {
                    var canonicalId = EnsureImplicitSpineBg(ctx, UnwrapBackticks(tokens[startIndex + 1]));
                    return ReplaceTokenIfChanged(line, tokens, startIndex + 1, FormatPreloadPathArg(canonicalId));
                }
                return line;
            }

            if (sub.Equals("hide", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length > startIndex + 1 &&
                    ctx.KnownSpineBgIds.TryGetValue(UnwrapBackticks(tokens[startIndex + 1]), out var hideCanonicalId))
                {
                    return ReplaceTokenIfChanged(line, tokens, startIndex + 1, FormatPreloadPathArg(hideCanonicalId));
                }
                return line;
            }

            var canonicalShorthandId = EnsureImplicitSpineBg(ctx, sub);
            return ReplaceTokenIfChanged(line, tokens, startIndex, FormatPreloadPathArg(canonicalShorthandId));
        }

        private static string ProcessCoverCommand(PreprocessContext ctx, string line, string[] tokens)
        {
            var action = UnwrapBackticks(tokens[1]);
            if (action.Equals("set", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("setD", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("add", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("addD", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("show", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("showD", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length >= 3)
                {
                    var canonicalId = EnsureImplicitCover(ctx, UnwrapBackticks(tokens[2]));
                    return ReplaceTokenIfChanged(line, tokens, 2, FormatPreloadPathArg(canonicalId));
                }
                return line;
            }

            if ((action.Equals("hide", StringComparison.OrdinalIgnoreCase) ||
                 action.Equals("hideD", StringComparison.OrdinalIgnoreCase)) &&
                tokens.Length >= 3 &&
                ctx.KnownCoverIds.TryGetValue(UnwrapBackticks(tokens[2]), out var hideCanonicalId))
            {
                return ReplaceTokenIfChanged(line, tokens, 2, FormatPreloadPathArg(hideCanonicalId));
            }

            if (!KnownCoverVerbs.Contains(action))
            {
                tokens[1] = FormatPreloadPathArg(EnsureImplicitCover(ctx, action));
                return "cover set " + string.Join(" ", tokens, 1, tokens.Length - 1);
            }

            return line;
        }

        private static string ProcessBgmCommand(PreprocessContext ctx, string line, string[] tokens, int sourceLine)
        {
            var action = UnwrapBackticks(tokens[1]);
            var shorthand = !KnownBgmVerbs.Contains(action);
            var verb = shorthand ? "set" : action.ToLowerInvariant();
            var targetIndex = shorthand ? 1 : 2;
            var namedLoop = verb == "loop" &&
                (tokens.Length >= 5 ||
                 (tokens.Length == 4 && (tokens[3].Equals("reset", StringComparison.OrdinalIgnoreCase) ||
                                         tokens[3].Equals("off", StringComparison.OrdinalIgnoreCase))));
            if (tokens.Length <= targetIndex ||
                (verb != "set" && verb != "play" && verb != "crossfade" && !namedLoop))
                return line;

            var target = UnwrapBackticks(tokens[targetIndex]);
            var official = !ctx.KnownBgmIds.ContainsKey(target) && IsNumericBgmId(target);
            string canonicalId;
            if (official)
            {
                if (!int.TryParse(target, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id) ||
                    !SoundFactory.TryGetOfficialBgm(id, out var entry))
                {
                    ctx.AddDiagnostic(sourceLine, "Error", "Unknown official BGM ID '" + target + "'.");
                    return string.Empty;
                }

                canonicalId = EnsureImplicitBgm(ctx, SoundFactory.GetOfficialBgmKey(id), Path.GetFileName(entry.Path));
            }
            else if (namedLoop)
            {
                ctx.KnownBgmIds.TryGetValue(target, out canonicalId);
            }
            else
            {
                canonicalId = EnsureImplicitBgm(ctx, target);
            }

            var formattedId = FormatPreloadPathArg(canonicalId);
            if (shorthand || verb == "play" || official)
            {
                tokens[targetIndex] = formattedId;
                var playbackVerb = verb == "play" ? "set" : verb;
                return "bgm " + playbackVerb + " " + string.Join(" ", tokens, targetIndex, tokens.Length - targetIndex);
            }

            return ReplaceTokenIfChanged(line, tokens, targetIndex, formattedId);
        }

        private static bool IsNumericBgmId(string token)
        {
            if (string.IsNullOrEmpty(token)) return false;
            var firstDigit = token[0] == '+' || token[0] == '-' ? 1 : 0;
            if (firstDigit == token.Length) return false;
            for (var i = firstDigit; i < token.Length; i++)
            {
                if (token[i] < '0' || token[i] > '9') return false;
            }
            return true;
        }

        private static string ProcessAmbCommand(PreprocessContext ctx, string line, string[] tokens)
        {
            var action = UnwrapBackticks(tokens[1]);
            if (action.Equals("set", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("play", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("crossfade", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length >= 3)
                {
                    var canonicalId = EnsureImplicitAmb(ctx, UnwrapBackticks(tokens[2]));
                    return ReplaceTokenIfChanged(line, tokens, 2, FormatPreloadPathArg(canonicalId));
                }
                return line;
            }

            if (!KnownAmbVerbs.Contains(action))
            {
                tokens[1] = FormatPreloadPathArg(EnsureImplicitAmb(ctx, action));
                return "amb play " + string.Join(" ", tokens, 1, tokens.Length - 1);
            }

            return line;
        }

        private static string ProcessSeCommand(PreprocessContext ctx, string line, string[] tokens)
        {
            var action = UnwrapBackticks(tokens[1]);
            if (action.Equals("set", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("play", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("loop", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length >= 3)
                {
                    var canonicalId = EnsureImplicitSe(ctx, UnwrapBackticks(tokens[2]));
                    return ReplaceTokenIfChanged(line, tokens, 2, FormatPreloadPathArg(canonicalId));
                }
                return line;
            }

            if (((action.Equals("stop", StringComparison.OrdinalIgnoreCase) ||
                  action.Equals("pause", StringComparison.OrdinalIgnoreCase) ||
                  action.Equals("once", StringComparison.OrdinalIgnoreCase)) && tokens.Length >= 3) ||
                ((action.Equals("v", StringComparison.OrdinalIgnoreCase) ||
                  action.Equals("vol", StringComparison.OrdinalIgnoreCase)) && tokens.Length >= 4))
            {
                if (ctx.KnownSeIds.TryGetValue(UnwrapBackticks(tokens[2]), out var canonicalSeId))
                {
                    return ReplaceTokenIfChanged(line, tokens, 2, FormatPreloadPathArg(canonicalSeId));
                }
                return line;
            }

            if (!KnownSeVerbs.Contains(action))
            {
                tokens[1] = FormatPreloadPathArg(EnsureImplicitSe(ctx, action));
                return "se play " + string.Join(" ", tokens, 1, tokens.Length - 1);
            }

            return line;
        }

        private static string ProcessVoiceCommand(PreprocessContext ctx, string line, string[] tokens)
        {
            var action = UnwrapBackticks(tokens[1]);
            if (action.Equals("set", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("play", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length >= 3)
                {
                    var canonicalId = RegisterImplicitVoice(ctx, UnwrapBackticks(tokens[2]));
                    return ReplaceTokenIfChanged(line, tokens, 2, FormatPreloadPathArg(canonicalId));
                }
                return line;
            }

            if (!KnownVoiceVerbs.Contains(action))
            {
                tokens[1] = FormatPreloadPathArg(RegisterImplicitVoice(ctx, action));
                return "voice play " + string.Join(" ", tokens, 1, tokens.Length - 1);
            }

            return line;
        }

        private static string ProcessL2dCommand(PreprocessContext ctx, string line, string[] tokens)
        {
            var action = UnwrapBackticks(tokens[1]);
            if (action.Equals("show", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("start", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length >= 3)
                {
                    var canonicalId = EnsureImplicitL2d(ctx, UnwrapBackticks(tokens[2]));
                    return ReplaceTokenIfChanged(line, tokens, 2, FormatPreloadPathArg(canonicalId));
                }
                return line;
            }

            if (!KnownL2dVerbs.Contains(action))
            {
                tokens[1] = FormatPreloadPathArg(EnsureImplicitL2d(ctx, action));
                return "l2d show " + string.Join(" ", tokens, 1, tokens.Length - 1);
            }

            if (tokens.Length >= 3 &&
                !action.Equals("autobgm", StringComparison.OrdinalIgnoreCase) &&
                !action.Equals("nobgm", StringComparison.OrdinalIgnoreCase) &&
                !action.Equals("autovoice", StringComparison.OrdinalIgnoreCase) &&
                !action.Equals("novoice", StringComparison.OrdinalIgnoreCase) &&
                !action.Equals("wait", StringComparison.OrdinalIgnoreCase) &&
                !action.Equals("clear", StringComparison.OrdinalIgnoreCase) &&
                !action.Equals("bgm", StringComparison.OrdinalIgnoreCase) &&
                !action.Equals("voice", StringComparison.OrdinalIgnoreCase) &&
                ctx.KnownL2dIds.TryGetValue(UnwrapBackticks(tokens[2]), out var canonicalL2dId))
            {
                return ReplaceTokenIfChanged(line, tokens, 2, FormatPreloadPathArg(canonicalL2dId));
            }

            return line;
        }

        private static string EnsureImplicitSpr(PreprocessContext ctx, string id, string sprAsset, bool isComm)
        {
            if (string.IsNullOrEmpty(id)) return string.Empty;
            if (ctx.KnownSprIds.TryGetValue(id, out var canonicalId))
            {
                return canonicalId;
            }
            if (string.IsNullOrEmpty(sprAsset)) return id;

            ctx.KnownSprIds[id] = id;
            ctx.ImplicitSprIds.Add(id);
            ctx.Result.ImplicitPreloadCommands.Add((isComm ? "load sprC " : "load spr ") + FormatPreloadPathArg(id) + " " + FormatPreloadPathArg(sprAsset));
            return id;
        }

        private static string EnsureImplicitBg(PreprocessContext ctx, string id)
        {
            if (string.IsNullOrEmpty(id)) return string.Empty;
            if (ctx.KnownBgIds.TryGetValue(id, out var canonicalId))
            {
                return canonicalId;
            }

            var resolved = ResolveLocalFile(ctx.LocalDataRoot, Path.Combine("Image", "Background"), id, BgExtensions);
            ctx.KnownBgIds[id] = id;
            ctx.ImplicitBgIds.Add(id);
            ctx.Result.ImplicitPreloadCommands.Add("load bg " + FormatPreloadPathArg(id) + " " + FormatPreloadPathArg(resolved));
            return id;
        }

        private static string EnsureImplicitCover(PreprocessContext ctx, string id)
        {
            if (string.IsNullOrEmpty(id)) return string.Empty;
            if (ctx.KnownCoverIds.TryGetValue(id, out var canonicalId))
            {
                return canonicalId;
            }

            var resolved = ResolveLocalFile(ctx.LocalDataRoot, Path.Combine("Image", "Cover"), id, CoverExtensions);
            ctx.KnownCoverIds[id] = id;
            ctx.ImplicitCoverIds.Add(id);
            ctx.Result.ImplicitPreloadCommands.Add("load cover " + FormatPreloadPathArg(id) + " " + FormatPreloadPathArg(resolved));
            return id;
        }

        private static string EnsureImplicitBgm(PreprocessContext ctx, string id, string fileName = null)
        {
            if (string.IsNullOrEmpty(id)) return string.Empty;
            if (ctx.KnownBgmIds.TryGetValue(id, out var canonicalId))
            {
                return canonicalId;
            }

            var resolved = ResolveLocalFile(ctx.LocalDataRoot, "Bgm", fileName ?? id, BgmExtensions);
            ctx.KnownBgmIds[id] = id;
            ctx.ImplicitBgmIds.Add(id);
            ctx.Result.ImplicitPreloadCommands.Add("load bgm " + FormatPreloadPathArg(id) + " " + FormatPreloadPathArg(resolved));
            return id;
        }

        private static string EnsureImplicitSe(PreprocessContext ctx, string id)
        {
            if (string.IsNullOrEmpty(id)) return string.Empty;
            if (ctx.KnownSeIds.TryGetValue(id, out var canonicalId))
            {
                return canonicalId;
            }

            var resolved = ResolveLocalFile(ctx.LocalDataRoot, "SoundEffect", id, SeExtensions);
            ctx.KnownSeIds[id] = id;
            ctx.ImplicitSeIds.Add(id);
            ctx.Result.ImplicitPreloadCommands.Add("load se " + FormatPreloadPathArg(id) + " " + FormatPreloadPathArg(resolved));
            return id;
        }

        private static string RegisterImplicitVoice(PreprocessContext ctx, string voiceSpec)
        {
            if (string.IsNullOrEmpty(voiceSpec)) return string.Empty;

            var voiceId = SanitizeTokenId(voiceSpec);
            if (ctx.KnownVoiceIds.TryGetValue(voiceId, out var canonicalId))
            {
                return canonicalId;
            }

            var resolved = ResolveLocalFile(ctx.LocalDataRoot, "Voice", voiceSpec, VoiceExtensions);
            ctx.KnownVoiceIds[voiceId] = voiceId;
            ctx.ImplicitVoiceIds.Add(voiceId);
            ctx.Result.ImplicitPreloadCommands.Add("load voice " + FormatPreloadPathArg(voiceId) + " " + FormatPreloadPathArg(resolved));
            return voiceId;
        }

        private static string EnsureImplicitAmb(PreprocessContext ctx, string id)
        {
            if (string.IsNullOrEmpty(id)) return string.Empty;
            if (ctx.KnownAmbIds.TryGetValue(id, out var canonicalId))
            {
                return canonicalId;
            }

            // Probe SoundEffect first, then Bgm (matching SoundFactory.LoadAmbience search order)
            var resolved = ResolveExistingLocalFileOrNull(ctx.LocalDataRoot, "SoundEffect", id, AmbExtensions)
                           ?? ResolveExistingLocalFileOrNull(ctx.LocalDataRoot, "Bgm", id, AmbExtensions)
                           ?? ResolveLocalFile(ctx.LocalDataRoot, "SoundEffect", id, AmbExtensions);
            ctx.KnownAmbIds[id] = id;
            ctx.ImplicitAmbIds.Add(id);
            ctx.Result.ImplicitPreloadCommands.Add("load amb " + FormatPreloadPathArg(id) + " " + FormatPreloadPathArg(resolved));
            return id;
        }

        private static string EnsureImplicitL2d(PreprocessContext ctx, string id)
        {
            if (string.IsNullOrEmpty(id)) return string.Empty;
            if (ctx.KnownL2dIds.TryGetValue(id, out var canonicalId))
            {
                return canonicalId;
            }

            ctx.KnownL2dIds[id] = id;
            ctx.ImplicitL2dIds.Add(id);
            ctx.Result.ImplicitPreloadCommands.Add("load l2d " + id + " " + id);
            return id;
        }

        private static string EnsureImplicitSpineBg(PreprocessContext ctx, string id)
        {
            if (string.IsNullOrEmpty(id)) return string.Empty;
            if (ctx.KnownSpineBgIds.TryGetValue(id, out var canonicalId))
            {
                return canonicalId;
            }

            ctx.KnownSpineBgIds[id] = id;
            ctx.ImplicitSpineBgIds.Add(id);
            ctx.Result.ImplicitPreloadCommands.Add("load spinebg " + id + " " + id);
            return id;
        }

        private static void RunStaticDiagnostics(PreprocessContext ctx)
        {
            var definedTargets = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var lines = ctx.Result.ExpandedLines;
            var sourceMap = ctx.Result.ExpandedToSourceLine;

            for (var i = 0; i < lines.Count; i++)
            {
                var line = UnwrapDelayedCommand(lines[i]);
                if (!StartsWithKeyword(line, "target")) continue;

                var targetName = line.Length > 6 ? line.Substring(6).Trim() : string.Empty;
                if (string.IsNullOrEmpty(targetName)) continue;

                var srcLine = sourceMap[i];
                if (definedTargets.ContainsKey(targetName))
                {
                    ctx.AddDiagnostic(srcLine, "Warning", "Duplicate target '" + targetName + "'.");
                }
                else
                {
                    definedTargets[targetName] = srcLine;
                }
            }

            for (var i = 0; i < lines.Count; i++)
            {
                var line = UnwrapDelayedCommand(lines[i]);
                var srcLine = sourceMap[i];

                if (StartsWithKeyword(line, "jump"))
                {
                    var rest = line.Length > 4 ? line.Substring(4).Trim() : string.Empty;
                    if (rest.Length == 0) continue;

                    var spaceIdx = rest.IndexOfAny(WhitespaceSeparators);
                    var targetName = spaceIdx >= 0 ? rest.Substring(0, spaceIdx) : rest;
                    if (!string.IsNullOrEmpty(targetName) && !definedTargets.ContainsKey(targetName))
                    {
                        ctx.AddDiagnostic(srcLine, "Warning", "Target '" + targetName + "' is not defined in this script.");
                    }
                    continue;
                }

                if (StartsWithKeyword(line, "button") || StartsWithKeyword(line, "buttonS"))
                {
                    var parts = line.Split('`');
                    for (var p = 3; p < parts.Length; p += 4)
                    {
                        var targetName = parts[p];
                        if (!string.IsNullOrEmpty(targetName) && !definedTargets.ContainsKey(targetName))
                        {
                            ctx.AddDiagnostic(srcLine, "Warning", "Target '" + targetName + "' is not defined in this script.");
                        }
                    }
                }
            }
        }

        private static string UnwrapDelayedCommand(string line)
        {
            return ScenarioAdvanceRules.TryGetDelayedLeaf(line, out var leaf) ? leaf : line;
        }

        private static string ResolveExistingLocalFileOrNull(string localDataRoot, string subDir, string name, string[] extensions)
        {
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(localDataRoot) || IsHttpUrl(localDataRoot))
            {
                return null;
            }

            if (!SafePathResolver.IsSafeRelativeSubpath(name))
            {
                return null;
            }

            var fsRoot = NormalizeLocalRoot(localDataRoot);
            if (string.IsNullOrEmpty(fsRoot)) return null;

            try
            {
                string baseDir;
                if (string.IsNullOrEmpty(subDir))
                {
                    baseDir = Path.GetFullPath(fsRoot);
                }
                else if (!SafePathResolver.TryResolveUnderRoot(fsRoot, subDir, out baseDir))
                {
                    return null;
                }

                if (!Directory.Exists(baseDir)) return null;

                if (SafePathResolver.TryResolveUnderRoot(baseDir, name, out var exactPath) && File.Exists(exactPath))
                {
                    return name;
                }

                if (extensions != null)
                {
                    for (var i = 0; i < extensions.Length; i++)
                    {
                        var candidate = name + extensions[i];
                        if (SafePathResolver.TryResolveUnderRoot(baseDir, candidate, out var candPath) && File.Exists(candPath))
                        {
                            return candidate;
                        }
                    }
                }

                return FindFileCaseInsensitive(baseDir, name, extensions);
            }
            catch
            {
                return null;
            }
        }

        private static string ResolveLocalFile(string localDataRoot, string subDir, string name, string[] extensions)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;

            var existing = ResolveExistingLocalFileOrNull(localDataRoot, subDir, name, extensions);
            if (!string.IsNullOrEmpty(existing))
            {
                return existing;
            }

            if (HasFileExtension(name))
            {
                return name;
            }

            if (extensions != null && extensions.Length > 0)
            {
                return name + extensions[0];
            }

            return name;
        }

        private static string FindFileCaseInsensitive(string baseDir, string name, string[] extensions)
        {
            if (!SafePathResolver.IsSafeRelativeSubpath(name)) return null;

            var lastSlash = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
            var relDirPrefix = lastSlash >= 0 ? name.Substring(0, lastSlash + 1) : string.Empty;
            var relDir = lastSlash >= 0 ? name.Substring(0, lastSlash) : string.Empty;
            var filePart = lastSlash >= 0 ? name.Substring(lastSlash + 1) : name;

            if (string.IsNullOrEmpty(filePart)) return null;

            string searchDir;
            if (string.IsNullOrEmpty(relDir))
            {
                searchDir = baseDir;
            }
            else if (!SafePathResolver.TryResolveUnderRoot(baseDir, relDir, out searchDir))
            {
                return null;
            }

            if (!Directory.Exists(searchDir)) return null;

            var files = Directory.GetFiles(searchDir);
            for (var i = 0; i < files.Length; i++)
            {
                var fileName = Path.GetFileName(files[i]);
                if (fileName.Equals(filePart, StringComparison.OrdinalIgnoreCase))
                {
                    return relDirPrefix + fileName;
                }
            }

            if (extensions != null)
            {
                for (var e = 0; e < extensions.Length; e++)
                {
                    var target = filePart + extensions[e];
                    for (var i = 0; i < files.Length; i++)
                    {
                        var fileName = Path.GetFileName(files[i]);
                        if (fileName.Equals(target, StringComparison.OrdinalIgnoreCase))
                        {
                            return relDirPrefix + fileName;
                        }
                    }
                }
            }

            return null;
        }

        private static bool IsHttpUrl(string path)
        {
            return path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                   path.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeLocalRoot(string localDataRoot)
        {
            if (localDataRoot.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    if (Uri.TryCreate(localDataRoot, UriKind.Absolute, out var uri) && uri.IsFile)
                    {
                        return uri.LocalPath;
                    }
                }
                catch
                {
                    return string.Empty;
                }
            }

            return localDataRoot;
        }

        private static bool HasFileExtension(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            var lastSlash = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
            var lastDot = name.LastIndexOf('.');
            return lastDot > lastSlash + 1 && lastDot < name.Length - 1;
        }

        private static string SanitizeTokenId(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            var needsReplace = false;
            for (var i = 0; i < raw.Length; i++)
            {
                if (char.IsWhiteSpace(raw[i]))
                {
                    needsReplace = true;
                    break;
                }
            }

            if (!needsReplace) return raw;

            var sb = new StringBuilder(raw.Length);
            for (var i = 0; i < raw.Length; i++)
            {
                sb.Append(char.IsWhiteSpace(raw[i]) ? '_' : raw[i]);
            }
            return sb.ToString();
        }

        private static string FormatInlineL2dVoiceSpec(string voiceSpec)
        {
            if (string.IsNullOrEmpty(voiceSpec)) return string.Empty;

            var parts = voiceSpec.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return string.Empty;

            var normalized = new List<string>(parts.Length);
            for (var i = 0; i < parts.Length; i++)
            {
                var trimmed = parts[i].Trim();
                if (trimmed.Length == 0) continue;
                normalized.Add(SanitizeTokenId(trimmed));
            }

            return normalized.Count > 0 ? string.Join("+", normalized) : string.Empty;
        }

        private static string SanitizeBackticks(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.IndexOf('`') >= 0 ? text.Replace('`', '\'') : text;
        }

        private static string NormalizeUnquotedLineBreaks(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('\\') < 0)
            {
                return text ?? string.Empty;
            }

            var sb = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\\' && i + 2 < text.Length && text[i + 1] == '\\' && text[i + 2] == 'n')
                {
                    sb.Append("\\n");
                    i += 2;
                    continue;
                }

                if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] == 'n')
                {
                    sb.Append("<br>");
                    i++;
                    continue;
                }

                sb.Append(text[i]);
            }

            return sb.ToString();
        }

        private static void ParseSpeakerToken(string speakerToken, out string charId, out string state)
        {
            charId = string.Empty;
            state = string.Empty;
            if (string.IsNullOrEmpty(speakerToken)) return;

            var openIdx = speakerToken.IndexOf('(');
            if (openIdx > 0 && speakerToken[speakerToken.Length - 1] == ')')
            {
                charId = speakerToken.Substring(0, openIdx).Trim();
                state = speakerToken.Substring(openIdx + 1, speakerToken.Length - openIdx - 2).Trim();
            }
            else
            {
                charId = speakerToken.Trim();
            }
        }

        private static bool TryParseKeyValue(string tokenValue, string key, out string value)
        {
            value = string.Empty;
            if (string.IsNullOrEmpty(tokenValue) || tokenValue.Length <= key.Length) return false;
            if (!tokenValue.StartsWith(key, StringComparison.OrdinalIgnoreCase)) return false;
            if (tokenValue[key.Length] != '=') return false;

            value = tokenValue.Substring(key.Length + 1);
            return true;
        }

        private static bool TryParseKeyValueParts(string tokenValue, out string key, out string value)
        {
            key = string.Empty;
            value = string.Empty;
            if (string.IsNullOrEmpty(tokenValue)) return false;

            var eqIdx = tokenValue.IndexOf('=');
            if (eqIdx <= 0) return false;

            for (var i = 0; i < eqIdx; i++)
            {
                var c = tokenValue[i];
                if (char.IsWhiteSpace(c) || c == '"' || c == '`') return false;
            }

            key = tokenValue.Substring(0, eqIdx).Trim();
            var rawVal = tokenValue.Substring(eqIdx + 1).Trim();
            value = UnquoteSingleSegment(rawVal, out _);
            return true;
        }

        private static string UnquoteSingleSegment(string segment, out bool hasUnclosedQuote)
        {
            hasUnclosedQuote = false;
            if (string.IsNullOrEmpty(segment)) return string.Empty;

            if (segment[0] == '"' || segment[0] == '`')
            {
                var quote = segment[0];
                var sb = new StringBuilder(segment.Length);
                var closed = false;
                for (var i = 1; i < segment.Length; i++)
                {
                    if (quote == '"' && segment[i] == '\\' && i + 1 < segment.Length)
                    {
                        var next = segment[i + 1];
                        if (next == '"' || next == '\\')
                        {
                            sb.Append(next);
                            i++;
                            continue;
                        }
                        if (next == 'n')
                        {
                            sb.Append("<br>");
                            i++;
                            continue;
                        }
                    }

                    if (segment[i] == quote)
                    {
                        closed = true;
                        break;
                    }

                    sb.Append(segment[i]);
                }

                if (!closed) hasUnclosedQuote = true;
                return sb.ToString();
            }

            return NormalizeUnquotedLineBreaks(segment);
        }

        private static List<string> SplitUnquoted(string text, char separator)
        {
            var parts = new List<string>();
            if (string.IsNullOrEmpty(text)) return parts;

            var start = 0;
            var quote = '\0';
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (quote != '\0')
                {
                    if (quote == '"' && c == '\\' && i + 1 < text.Length && (text[i + 1] == '"' || text[i + 1] == '\\'))
                    {
                        i++;
                        continue;
                    }

                    if (c == quote)
                    {
                        quote = '\0';
                    }
                    continue;
                }

                if (c == '"' || c == '`')
                {
                    quote = c;
                    continue;
                }

                if (c == separator)
                {
                    parts.Add(text.Substring(start, i - start));
                    start = i + 1;
                }
            }

            parts.Add(text.Substring(start));
            return parts;
        }

        internal static bool TrySplitDelayedCommand(string line, out string keyword, out string secStr, out string inner)
        {
            keyword = string.Empty;
            secStr = string.Empty;
            inner = string.Empty;

            var i = 0;
            while (i < line.Length && !char.IsWhiteSpace(line[i])) i++;
            keyword = line.Substring(0, i);
            while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
            if (i >= line.Length) return false;

            var secStart = i;
            while (i < line.Length && !char.IsWhiteSpace(line[i])) i++;
            secStr = line.Substring(secStart, i - secStart);

            while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
            if (i >= line.Length) return false;

            inner = line.Substring(i).Trim();
            return inner.Length > 0;
        }

        private static List<Token> TokenizeRespectingQuotes(string line)
        {
            TryTokenizeRespectingQuotes(line, out var tokens, out _);
            return tokens;
        }

        private static bool TryTokenizeRespectingQuotes(string line, out List<Token> tokens, out bool hasUnclosedQuote)
        {
            tokens = new List<Token>();
            hasUnclosedQuote = false;
            if (string.IsNullOrEmpty(line)) return false;

            var i = 0;
            var len = line.Length;
            var sb = new StringBuilder();

            while (i < len)
            {
                while (i < len && char.IsWhiteSpace(line[i])) i++;
                if (i >= len) break;

                sb.Length = 0;

                if (line[i] == '"' || line[i] == '`')
                {
                    var quote = line[i++];
                    var closed = ReadQuotedContent(line, ref i, quote, sb);
                    if (!closed) hasUnclosedQuote = true;

                    tokens.Add(new Token
                    {
                        Value = sb.ToString(),
                        IsFullyQuoted = true,
                        QuoteChar = quote
                    });
                }
                else
                {
                    while (i < len && !char.IsWhiteSpace(line[i]))
                    {
                        if (line[i] == '"' || line[i] == '`')
                        {
                            var quote = line[i++];
                            var closed = ReadQuotedContent(line, ref i, quote, sb);
                            if (!closed) hasUnclosedQuote = true;
                        }
                        else
                        {
                            sb.Append(line[i++]);
                        }
                    }

                    tokens.Add(new Token
                    {
                        Value = sb.ToString(),
                        IsFullyQuoted = false,
                        QuoteChar = '\0'
                    });
                }
            }

            return tokens.Count > 0;
        }

        private static bool ReadQuotedContent(string line, ref int i, char quote, StringBuilder sb)
        {
            var len = line.Length;
            while (i < len)
            {
                if (quote == '"' && line[i] == '\\' && i + 1 < len)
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
                        sb.Append("<br>");
                        i += 2;
                        continue;
                    }
                }

                if (line[i] == quote)
                {
                    i++;
                    return true;
                }

                sb.Append(line[i++]);
            }

            return false;
        }
    }
}
