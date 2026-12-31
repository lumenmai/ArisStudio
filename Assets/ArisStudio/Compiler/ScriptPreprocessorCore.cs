using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ArisStudio;
using ArisStudio.Core;

namespace Aris.Compiler
{
    public static partial class ScriptPreprocessorCore
    {
        private static readonly char[] PathSeparators = { '/', '\\' };
        private static readonly char[] WhitespaceSeparators = { ' ', '\t' };

        private static VocabularySet KnownBgVerbs => ScenarioVocabulary.KnownBgVerbs;
        private static VocabularySet KnownCoverVerbs => ScenarioVocabulary.KnownCoverVerbs;
        private static VocabularySet KnownBgmVerbs => ScenarioVocabulary.KnownBgmVerbs;
        private static VocabularySet KnownSeVerbs => ScenarioVocabulary.KnownSeVerbs;
        private static VocabularySet KnownVoiceVerbs => ScenarioVocabulary.KnownVoiceVerbs;
        private static VocabularySet KnownAmbVerbs => ScenarioVocabulary.KnownAmbVerbs;
        private static VocabularySet KnownL2dVerbs => ScenarioVocabulary.KnownL2dVerbs;
        private static VocabularySet KnownSprVerbs => ScenarioVocabulary.KnownSprVerbs;
        private static VocabularySet BuiltInCommandKeywords => ScenarioVocabulary.BuiltInCommandKeywords;
        private static VocabularySet ReservedColonKeywords => ScenarioVocabulary.ReservedColonKeywords;
        private static VocabularySet KnownActionVerbs => ScenarioVocabulary.KnownActionVerbs;
        private static VocabularySet KnownSlotNames => ScenarioVocabulary.KnownSlotNames;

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
            public int QuoteEnd;
            public int Start;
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
            public bool? ShowScript;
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
            public bool ContinueAfterTyping;
            public readonly List<string> Emotions = new List<string>();
            public readonly List<string> Actions = new List<string>();
        }

        // Keep each delayed sequence with the state that scheduled it. A move on
        // one branch must never be replayed against another branch's visibility.
        private sealed class PortraitStage
        {
            private readonly List<PortraitPath> paths;
            public PortraitStage() : this(new PortraitPath()) { }
            public PortraitStage(PortraitPath path) { paths = new List<PortraitPath> { path }; }
            private PortraitStage(List<PortraitPath> paths) { this.paths = paths; }
            public PortraitStage Clone() => new PortraitStage(paths.ConvertAll(path => path.Clone()));

            public void Merge(PortraitStage branch)
            {
                foreach (var path in branch.paths) AddPath(path.Clone());
            }

            private void AddPath(PortraitPath path, bool joinChoices = true)
            {
                foreach (var current in paths)
                {
                    if (!current.TryJoinQueue(path, joinChoices)) continue;
                    current.MergeVisibility(path);
                    return;
                }
                paths.Add(path);
            }

            public bool IsVisible(string id) => paths.TrueForAll(path => path.IsVisible(id));
            public bool RepeatsMotion(string id, string target) => paths.TrueForAll(path => path.RepeatsMotion(id, target));
            public void SetLayout(string token) { foreach (var path in paths) path.SetLayout(token); }
            public void ShowSprite(string id, string slot = null, bool preset = false, bool slide = false)
            {
                foreach (var path in paths) path.ShowSprite(id, slot, preset, slide);
            }
            public void Hide(string id) { foreach (var path in paths) path.Hide(id); }
            public void HideGroup(string group) { foreach (var path in paths) path.HideGroup(group); }
            public void MoveSprite(string id, string target, float? baseY = null)
            {
                foreach (var path in paths) path.MoveSprite(id, target, baseY);
            }
            public void OffsetSprite(string id, float dx, float dy) { foreach (var path in paths) path.OffsetSprite(id, dx, dy); }
            public void RememberMotion(string id, string target) { foreach (var path in paths) path.RememberMotion(id, target); }
            public void ClearMotionSlots() { foreach (var path in paths) path.ClearMotionSlots(); }

            private void StartSlotMove(string id, string slot)
            {
                foreach (var path in paths) path.StartSlotMove(id, slot);
            }

            public bool IsRowCommand(PreprocessContext ctx, string command)
            {
                if (TrySlotMove(command, out var move)) return !IsSpriteGroupOperand(ctx, move[2]);
                if (!ctx.RowCue && !paths.Exists(path => path.HasRowState)) return false;
                if (!TryTokenizeRespectingQuotes(command, out var words, out _) || words.Count < 2) return false;
                var second = words[1].Value;
                var third = words.Count > 2 ? words[2].Value : "";
                bool Visibility(string verb)
                {
                    switch (verb.ToLowerInvariant())
                    {
                        case "hide": case "hided": case "show": case "showd":
                        case "al": case "ar": case "slot": return true;
                        default: return false;
                    }
                }
                if (StartsWithKeyword(command, "spr")) return words.Count >= 3 && Visibility(second);
                if (StartsWithKeyword(command, "s")) return Visibility(third) ||
                    (!ctx.KnownSprIds.ContainsKey(second) && IsSpriteGroupOperand(ctx, third) &&
                     (second.Equals("hide", StringComparison.OrdinalIgnoreCase) || second.Equals("hideD", StringComparison.OrdinalIgnoreCase)));
                return ctx.KnownSprIds.ContainsKey(words[0].Value) && Visibility(second);
            }

            private static float RowDelay(PreprocessContext ctx, float seconds) =>
                ctx.FrameRate > 0 ? ScenarioAdvanceRules.ReplayDelayFrames(seconds, ctx.FrameRate) : seconds;

            private static float RowWait(PreprocessContext ctx, float seconds) =>
                ctx.FrameRate > 0 ? (float)Math.Round(ScenarioAdvanceRules.ReplayWaitSeconds(seconds, ctx.FrameRate)
                    * (double)ctx.FrameRate) : seconds;

            // Track dispatch order on paths leading to a slot move. Even cues
            // that finish before the move can straddle an immediate hide.
            // Keep unrelated legacy paths on their original visibility rules.
            public static void MarkRowCues(PreprocessContext ctx, List<SourceLineEntry> entries)
            {
                var joins = new Stack<bool>();
                bool moves = false;
                for (int i = entries.Count - 1; i >= 0; --i)
                {
                    var text = entries[i].Text;
                    if (text.Length == 0 || text.StartsWith("//", StringComparison.Ordinal)) continue;
                    if (IsEndChoiceLine(text) || IsEndQuestion(text))
                    {
                        joins.Push(moves);
                        continue;
                    }
                    if (IsQuestionOptionHeader(text))
                    {
                        moves = joins.Count > 0 && joins.Peek();
                        continue;
                    }
                    if (IsSelectionBlockOpener(text) && joins.Count > 0) joins.Pop();
                    if (IsSelectionBlockOpener(text) || TryParseColonDialogue(text, out _, out _))
                    {
                        moves = false;
                        continue;
                    }
                    if (TryReadWait(text, out _)) continue;
                    var leaf = text;
                    float delay = 0;
                    while (ScenarioAdvanceRules.IsDelayed(leaf) &&
                        ScenarioAdvanceRules.TryReadDelay(leaf, out var seconds, out var inner))
                    {
                        delay += RowDelay(ctx, seconds);
                        leaf = inner;
                    }
                    if (ScenarioAdvanceRules.GetOwner(text) != ScenarioAdvanceOwner.Immediate)
                        moves = false;
                    if (delay > 0 && moves) ctx.RowCueLines.Add(entries[i].SourceLine);
                    if (leaf.IndexOf('@') < 0 || !StartsWithKeyword(leaf, "spr")) continue;
                    if (TrySlotMove(leaf, out var move) && !IsSpriteGroupOperand(ctx, move[2]) ||
                        leaf.IndexOf('+') >= 0 && ExpandTargetList(ctx, leaf, entries[i].SourceLine, null))
                        moves = true;
                }
            }

            public bool TrackRowCommand(PreprocessContext ctx, string command)
            {
                if (!ScenarioAdvanceRules.IsDelayed(command))
                {
                    if (TrySlotMove(command, out var move) && !IsSpriteGroupOperand(ctx, move[2]))
                        StartSlotMove(move[2], move[3]);
                    return false;
                }
                float delay = 0;
                while (ScenarioAdvanceRules.IsDelayed(command))
                {
                    if (!ScenarioAdvanceRules.TryReadDelay(command, out var seconds, out command)) return false;
                    delay += RowDelay(ctx, seconds);
                }
                if (!IsRowCommand(ctx, command)) return false;
                if (delay <= 0f)
                {
                    ApplyRowCommand(ctx, command);
                    return true;
                }
                foreach (var path in paths) path.Enqueue(delay, command);
                if (paths.Count > 1 && TrySlotMove(command, out _))
                {
                    var candidates = paths.ToArray();
                    paths.Clear();
                    foreach (var path in candidates) AddPath(path, joinChoices: false);
                }
                return false;
            }

            public void AdvanceRowCommands(PreprocessContext ctx, float seconds)
            {
                if (!(seconds > 0f)) return;
                seconds = RowWait(ctx, seconds);
                if (paths.Count == 1)
                {
                    paths[0].Advance(ctx, seconds);
                    return;
                }
                var previous = paths.ToArray();
                paths.Clear();
                foreach (var path in previous)
                {
                    // Reuse normal visibility parsing, scoped to this branch.
                    ctx.Stage = new PortraitStage(path);
                    try { path.Advance(ctx, seconds); }
                    finally { ctx.Stage = this; }
                    AddPath(path);
                }
            }

            public void ApplyRowCommand(PreprocessContext ctx, string command)
            {
                if (TrySlotMove(command, out var move)) StartSlotMove(move[2], move[3]);
                else if (TryTokenizeRespectingQuotes(command, out var words, out _) && words.Count >= 2)
                {
                    var tokens = words.ConvertAll(t => t.Value).ToArray();
                    if (StartsWithKeyword(command, "spr")) ProcessSprCommand(ctx, command, tokens);
                    else if (StartsWithKeyword(command, "s")) ProcessSCommand(ctx, command, tokens);
                    else TrackSpriteVisibility(ctx, tokens[1], tokens[0], tokens, 2);
                }
            }

        }

        // A join can have both visible and hidden paths for one ID. Keep their
        // controller masks separate so a hidden preset never displaces a visible ID.
        private sealed class PortraitPath
        {
            private const int Free = 1 << 8;
            private const int BackFree = 1 << 9;
            private const int AllMask = (1 << 10) - 1;
            private readonly Dictionary<string, int> shown = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, int> hidden = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> movedAway = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private bool? autoLayout = false;

            // A dialogue's slot can repeat an in-flight destination. Keep this separate
            // from slot ownership, which stays at the source throughout a move.
            private readonly Dictionary<string, string> motionSlots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // Numeric X commands retain the base height. Keep this independent of local Y.
            private readonly HashSet<string> outsideSourceRow = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            private readonly Dictionary<string, (float x, float y)> endpoints =
                new Dictionary<string, (float x, float y)>(StringComparer.OrdinalIgnoreCase);

            // Row selectors change on dispatch. Ownership and drawing order stay at the source.
            private readonly Dictionary<string, int> movedRows = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            // Identical prefixes are shared by clones. Independent choices at a
            // single instant can fork and rejoin here, without multiplying paths.
            private sealed class RowCue
            {
                public readonly string Command;
                public readonly RowCue[] Left, Right;
                public RowCue(string command) { Command = command; }
                public RowCue(RowCue[] left, RowCue[] right) { Left = left; Right = right; }
            }

            private readonly List<(float delay, RowCue cue)> pendingRows = new List<(float, RowCue)>();
            public bool HasRowState => movedRows.Count != 0 || pendingRows.Count != 0;

            private static bool SameMap<T>(Dictionary<string, T> a, Dictionary<string, T> b)
            {
                if (a.Count != b.Count) return false;
                foreach (var pair in a)
                    if (!b.TryGetValue(pair.Key, out var value) ||
                        !EqualityComparer<T>.Default.Equals(pair.Value, value)) return false;
                return true;
            }

            private static bool SameCue((float delay, RowCue cue) a, (float delay, RowCue cue) b) =>
                a.delay == b.delay && (a.cue == b.cue ||
                    (a.cue.Command != null && a.cue.Command == b.cue.Command));

            public bool TryJoinQueue(PortraitPath other, bool joinChoices)
            {
                var right = other.pendingRows;
                int first = 0;
                while (first < pendingRows.Count && first < right.Count && SameCue(pendingRows[first], right[first]))
                    ++first;
                if (first == pendingRows.Count && first == right.Count) return true;

                if (!joinChoices) return false;

                // Different entry states or differences spanning multiple times
                // must stay correlated, including across a partial wait.
                if (autoLayout != other.autoLayout || !SameMap(shown, other.shown) ||
                    !SameMap(hidden, other.hidden) || !SameMap(movedRows, other.movedRows) ||
                    !SameMap(endpoints, other.endpoints) || !movedAway.SetEquals(other.movedAway) ||
                    !outsideSourceRow.SetEquals(other.outsideSourceRow)) return false;
                float time = Math.Min(first < pendingRows.Count ? pendingRows[first].delay : float.PositiveInfinity,
                    first < right.Count ? right[first].delay : float.PositiveInfinity);
                int i = first, j = first;
                while (i < pendingRows.Count && pendingRows[i].delay == time) i++;
                while (j < right.Count && right[j].delay == time) j++;
                if (pendingRows.Count - i != right.Count - j) return false;
                for (int k = 0; k < pendingRows.Count - i; ++k)
                    if (!SameCue(pendingRows[i + k], right[j + k])) return false;
                var leftCues = pendingRows.GetRange(first, i - first).ConvertAll(e => e.cue);
                var rightCues = right.GetRange(first, j - first).ConvertAll(e => e.cue);
                pendingRows.RemoveRange(first, i - first);
                pendingRows.Insert(first, (time, new RowCue(leftCues.ToArray(), rightCues.ToArray())));
                return true;
            }

            public void Enqueue(float delay, string command)
            {
                var index = pendingRows.FindIndex(item => item.delay > delay);
                if (index < 0) index = pendingRows.Count;
                // Moves for different actors do not observe each other. Until
                // a visibility change or fork, only the last destination per ID
                // affects the predicted state. Emit every original playback line.
                if (TrySlotMove(command, out var current))
                {
                    for (int i = index - 1; i >= 0 && pendingRows[i].delay == delay; --i)
                    {
                        if (!TrySlotMove(pendingRows[i].cue.Command, out var previous)) break;
                        if (!StringComparer.OrdinalIgnoreCase.Equals(current[2], previous[2])) continue;
                        pendingRows.RemoveAt(i);
                        --index;
                        break;
                    }
                }
                pendingRows.Insert(index, (delay, new RowCue(command)));
            }

            private void Apply(PreprocessContext ctx, RowCue cue)
            {
                if (cue.Command != null)
                {
                    ctx.Stage.ApplyRowCommand(ctx, cue.Command);
                    return;
                }
                var other = Clone(false);
                foreach (var item in cue.Left) Apply(ctx, item);
                var stage = ctx.Stage;
                ctx.Stage = new PortraitStage(other);
                try { foreach (var item in cue.Right) other.Apply(ctx, item); }
                finally { ctx.Stage = stage; }
                MergeVisibility(other);
            }

            public void Advance(PreprocessContext ctx, float seconds)
            {
                int consumed = 0;
                for (int i = 0; i < pendingRows.Count; i++)
                {
                    var item = pendingRows[i];
                    if (item.delay > seconds && item.delay - seconds > 1e-7f * item.delay)
                    {
                        pendingRows[i] = (item.delay - seconds, item.cue);
                        continue;
                    }
                    Apply(ctx, item.cue);
                    consumed++;
                }
                if (consumed > 0) pendingRows.RemoveRange(0, consumed);
            }

            public void StartSlotMove(string id, string slot)
            {
                MoveSprite(id, slot);
                RememberMotion(id, slot);
                movedRows[id] = ScenarioAdvanceRules.SlotMask(slot) >= 32 ? BackFree : Free;
            }

            private int PossibleRows(string id, int mask)
            {
                if (movedRows.TryGetValue(id, out var row)) return row;
                if (mask == 0) return Free;
                return ((mask & (31 | Free)) != 0 ? Free : 0) | ((mask & (224 | BackFree)) != 0 ? BackFree : 0);
            }

            public void ClearMotionSlots() => motionSlots.Clear();

            public void RememberMotion(string id, string target)
            {
                if (ScenarioVocabulary.TryNormalizeSlotName(target, false, out var slot))
                    motionSlots[id] = slot;
            }

            public bool RepeatsMotion(string id, string target) =>
                motionSlots.TryGetValue(id, out var slot) &&
                ScenarioVocabulary.TryNormalizeSlotName(target, false, out var destination) && slot == destination;

            public bool IsVisible(string id) => shown.ContainsKey(id) && !hidden.ContainsKey(id);
            private int Active(string id) => shown.TryGetValue(id, out var mask) ? mask : 0;
            private int Retained(string id) => hidden.TryGetValue(id, out var mask) ? mask : 0;

            public PortraitPath Clone(bool includePending = true)
            {
                var result = new PortraitPath { autoLayout = autoLayout };
                foreach (var pair in shown) result.shown.Add(pair.Key, pair.Value);
                foreach (var pair in hidden) result.hidden.Add(pair.Key, pair.Value);
                foreach (var id in movedAway) result.movedAway.Add(id);
                result.outsideSourceRow.UnionWith(outsideSourceRow);
                foreach (var row in movedRows) result.movedRows.Add(row.Key, row.Value);
                if (includePending) result.pendingRows.AddRange(pendingRows);
                foreach (var pair in endpoints) result.endpoints.Add(pair.Key, pair.Value);
                return result;
            }

            public void MergeVisibility(PortraitPath branch)
            {
                if (autoLayout != branch.autoLayout) autoLayout = null;
                var ids = new HashSet<string>(shown.Keys, StringComparer.OrdinalIgnoreCase);
                ids.UnionWith(hidden.Keys);
                ids.UnionWith(branch.shown.Keys);
                ids.UnionWith(branch.hidden.Keys);
                // Movement can precede the first entrance. Bare show retains
                // that row, even if neither branch has a visible actor yet.
                ids.UnionWith(movedRows.Keys);
                ids.UnionWith(branch.movedRows.Keys);
                var mergedMovedAway = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var id in ids)
                {
                    var aActive = Active(id);
                    var bActive = branch.Active(id);
                    var aHidden = Retained(id);
                    var bHidden = branch.Retained(id);
                    if (movedRows.ContainsKey(id) || branch.movedRows.ContainsKey(id))
                        movedRows[id] = PossibleRows(id, aActive | aHidden) | branch.PossibleRows(id, bActive | bHidden);
                    var visible = aActive | bActive;
                    var absent = aHidden | bHidden;
                    if ((aActive | aHidden) == 0 || (bActive | bHidden) == 0)
                        absent |= Free;
                    if (visible != 0) shown[id] = visible;
                    if (absent != 0) hidden[id] = absent;

                    var aSafe = (aActive & 255) == 0 || movedAway.Contains(id);
                    var bSafe = (bActive & 255) == 0 || branch.movedAway.Contains(id);
                    if (visible != 0 && absent == 0 && aActive != 0 && bActive != 0 && aSafe && bSafe && (visible & 255) != 0)
                        mergedMovedAway.Add(id);
                }
                foreach (var id in new List<string>(endpoints.Keys))
                    if (!branch.endpoints.TryGetValue(id, out var point) || !point.Equals(endpoints[id])) endpoints.Remove(id);
                outsideSourceRow.IntersectWith(branch.outsideSourceRow);
                movedAway.Clear();
                foreach (var id in mergedMovedAway) movedAway.Add(id);
            }

            public void SetLayout(string token)
            {
                switch (token.ToLowerInvariant())
                {
                    case "on": case "true": case "1": autoLayout = true; break;
                    case "off": case "false": case "0": autoLayout = false; break;
                }
            }

            private static float SlotY(int mask) =>
                mask >= 32 ? ScenarioVocabulary.SlotBackYOffsetPx * ScenarioAdvanceRules.WorldUnitsPerPixel : 0f;

            public void OffsetSprite(string id, float dx, float dy)
            {
                motionSlots.Remove(id);
                if (endpoints.TryGetValue(id, out var start))
                    MoveSprite(id, (start.x + dx).ToString("R", CultureInfo.InvariantCulture), start.y + dy);
            }

            public void MoveSprite(string id, string target, float? baseY = null)
            {
                motionSlots.Remove(id);
                if (string.IsNullOrEmpty(target) || !shown.TryGetValue(id, out var current)) return;
                var namedCurrent = current & 255;
                if (namedCurrent == 0 || (namedCurrent & (namedCurrent - 1)) != 0) return;

                var targetMask = ScenarioAdvanceRules.SlotMask(target);
                if (targetMask != 0)
                {
                    if (ScenarioAdvanceRules.TryGetSlotX(targetMask, out var x)) endpoints[id] = (x, SlotY(targetMask));
                    if ((targetMask >= 32) != (namedCurrent >= 32)) outsideSourceRow.Add(id);
                    else outsideSourceRow.Remove(id);
                    if (targetMask != namedCurrent) movedAway.Add(id);
                    else movedAway.Remove(id);
                    return;
                }

                if (float.TryParse(target, NumberStyles.Float, CultureInfo.InvariantCulture, out var targetX) &&
                    ScenarioAdvanceRules.TryGetSlotX(namedCurrent, out var slotX))
                {
                    if (baseY.HasValue || endpoints.ContainsKey(id))
                        endpoints[id] = (targetX, baseY ?? endpoints[id].y);
                    if (baseY.HasValue)
                    {
                        if (ScenarioAdvanceRules.AwayFromSlot(namedCurrent, slotX, baseY)) outsideSourceRow.Add(id);
                        else outsideSourceRow.Remove(id);
                    }
                    if (Math.Abs(targetX - slotX) > 0.01f || outsideSourceRow.Contains(id)) movedAway.Add(id);
                    else movedAway.Remove(id);
                }
            }

            public void ShowSprite(string id, string slot = null, bool preset = false, bool slide = false)
            {
                motionSlots.Remove(id);
                if (slot != null) outsideSourceRow.Remove(id);
                if (slot != null || autoLayout == true || (slide && ((Active(id) | Retained(id)) & 255) != 0)) movedRows.Remove(id);
                int mask = ScenarioAdvanceRules.SlotMask(slot);
                if (slot == null && autoLayout != true)
                    mask = Active(id) | Retained(id) | (autoLayout.HasValue ? 0 : Free);
                if (mask == 0) mask = Free;
                if (ScenarioAdvanceRules.TryGetSlotX(mask, out var x)) endpoints[id] = (x, SlotY(mask));
                else endpoints.Remove(id);
                if (preset && !IsVisible(id))
                {
                    hidden[id] = mask;
                    movedAway.Remove(id);
                    if (!shown.ContainsKey(id)) return;
                }
                if ((mask & 255) != 0)
                {
                    var definite = (!preset || IsVisible(id)) && (mask & (mask - 1)) == 0;
                    foreach (var other in new List<string>(shown.Keys))
                    {
                        if (StringComparer.OrdinalIgnoreCase.Equals(id, other) || (shown[other] & mask & 255) == 0) continue;
                        if (definite && movedAway.Contains(other) && !hidden.ContainsKey(other))
                        {
                            var overlap = shown[other] & mask & 255;
                            var rowBit = ((overlap & 31) != 0 ? Free : 0) | ((overlap & 224) != 0 ? BackFree : 0);
                            shown[other] = (shown[other] & ~overlap) | rowBit;
                            if ((shown[other] & 255) == 0) movedAway.Remove(other);
                        }
                        else
                        {
                            hidden[other] = Retained(other) | Free;
                            if (definite) RemoveActive(other, mask);
                        }
                    }
                }
                if (!preset)
                {
                    hidden.Remove(id);
                    movedAway.Remove(id);
                }
                shown[id] = mask;
            }

            private void RemoveActive(string id, int mask)
            {
                if ((shown[id] &= ~mask) == 0)
                {
                    shown.Remove(id);
                    movedAway.Remove(id);
                }
            }

            public void Hide(string id, int mask = AllMask)
            {
                var removed = Active(id) & mask;
                if (removed == 0) return;
                // Hidden free placements no longer own a displaced back-row controller.
                hidden[id] = Retained(id) | (removed & ~BackFree) | ((removed & BackFree) != 0 ? Free : 0);
                RemoveActive(id, removed);
                if ((Active(id) & 255) == 0)
                {
                    movedAway.Remove(id);
                    movedRows.Remove(id);
                }
            }

            public void HideGroup(string group)
            {
                var all = group.Equals("all", StringComparison.OrdinalIgnoreCase) ||
                          group.Equals("#all", StringComparison.OrdinalIgnoreCase);
                var back = group.Equals("back", StringComparison.OrdinalIgnoreCase) ||
                           group.Equals("all_back", StringComparison.OrdinalIgnoreCase);
                foreach (var id in new List<string>(shown.Keys))
                {
                    if (!all && movedRows.TryGetValue(id, out var rows))
                    {
                        // At a choice join only some paths may have been hidden.
                        if (rows == (Free | BackFree)) hidden[id] = Retained(id) | Active(id);
                        else if (rows == (back ? BackFree : Free)) Hide(id);
                    }
                    else Hide(id, all ? AllMask : back ? (224 | BackFree) : (31 | Free));
                }
            }
        }

        private sealed class PreprocessContext
        {
            public readonly IEngineCapabilities Capabilities;
            public readonly IAssetCatalog Catalog;
            public readonly IAssetResolver Resolver;
            public readonly ScriptPreprocessResult Result = new ScriptPreprocessResult();

            public readonly Dictionary<int, List<int>> QuestionOptionSourceLines =
                new Dictionary<int, List<int>>();
            public readonly HashSet<string> Pictures = new HashSet<string>(StringComparer.Ordinal);
            public readonly HashSet<string> DuplicatePictures = new HashSet<string>(StringComparer.Ordinal);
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

            public PortraitStage Stage = new PortraitStage();
            public readonly HashSet<int> RowCueLines = new HashSet<int>();
            public bool RowCue;
            public int FrameRate;

            public readonly HashSet<string> KnownTargetNames =
                new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public int SenseiCounter;
            public int ChoiceCounter;
            public ScenarioLineMarkers PendingLineMarkers;

            public PreprocessContext(IEngineCapabilities capabilities, IAssetCatalog catalog, IAssetResolver resolver)
            {
                Capabilities = capabilities ?? throw new ArgumentNullException(nameof(capabilities));
                Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
                Resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
            }

            public void EmitLine(string line, int sourceLine, ScenarioLineMarkers extraMarkers = ScenarioLineMarkers.None)
            {
                Result.ExpandedLines.Add(line ?? string.Empty);
                Result.ExpandedToSourceLine.Add(sourceLine);
                var index = Result.ExpandedLines.Count - 1;
                var seconds = TryReadWait(line, out var wait) ? wait : 0f;
                var immediateRow = Stage.TrackRowCommand(this, line);
                Stage.AdvanceRowCommands(this, seconds);
                var owner = ScenarioAdvanceRules.GetOwner(line);
                if (owner != ScenarioAdvanceOwner.Immediate || StartsWithKeyword(line, "wait") ||
                    StartsWithKeyword(line, "target") || (!immediateRow && ScenarioAdvanceRules.IsDelayed(line)))
                    Stage.ClearMotionSlots();
                var markers = GetLineMarkers(line);
                if (extraMarkers != ScenarioLineMarkers.None && owner == ScenarioAdvanceOwner.Text)
                    markers |= extraMarkers;
                Result.ScenarioLines.Add(new ScenarioLineInfo(index, index + 1, sourceLine, sourceLine, seconds,
                    markers, owner,
                    ScenarioAdvanceRules.ReleasesVideo(line) ? index : -1));
            }

            public void AddDiagnostic(int sourceLine, string severity, string code, string message, string key = null)
            {
                Result.AddDiagnostic(new ScriptPreprocessDiagnostic(sourceLine, severity, code, message, key));
            }
        }

        /// <summary>
        /// Preprocesses a raw script into runtime-ready expanded lines, implicit preload commands, source line mappings, and diagnostics.
        /// </summary>
        public static PreprocessedScript Process(string[] rawLines,
            IEngineCapabilities capabilities, IAssetCatalog catalog, IAssetResolver resolver, int frameRate = 0)
        {
            var detailed = ProcessDetailed(rawLines, capabilities, catalog, resolver, false, frameRate);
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
        public static ScriptPreprocessResult ProcessDetailed(string[] rawLines,
            IEngineCapabilities capabilities, IAssetCatalog catalog, IAssetResolver resolver) =>
            ProcessDetailed(rawLines, capabilities, catalog, resolver, validateReferences: false);

        public static ScriptPreprocessResult ProcessDetailed(string[] rawLines,
            IEngineCapabilities capabilities, IAssetCatalog catalog, IAssetResolver resolver, bool validateReferences, int frameRate = 0)
        {
            var ctx = new PreprocessContext(capabilities, catalog, resolver) { FrameRate = frameRate };
            if (rawLines == null || rawLines.Length == 0)
            {
                return ctx.Result;
            }

            // Normalize UTF-8 BOM on the first line so diagnostics, compile, and Unity runtime agree.
            var normalizedFirst = rawLines[0] != null && rawLines[0].Length > 0 && rawLines[0][0] == '\uFEFF'
                ? rawLines[0].Substring(1)
                : rawLines[0];
            string[] linesToProcess;
            if (!ReferenceEquals(normalizedFirst, rawLines[0]))
            {
                linesToProcess = (string[])rawLines.Clone();
                linesToProcess[0] = normalizedFirst;
            }
            else
            {
                linesToProcess = rawLines;
            }

            ScanExplicitDeclarations(ctx, linesToProcess);
            var entries = new List<SourceLineEntry>(linesToProcess.Length);
            for (var i = 0; i < linesToProcess.Length; i++)
            {
                entries.Add(new SourceLineEntry
                {
                    Text = NormalizeLine(linesToProcess[i]),
                    SourceLine = i + 1
                });
            }

            PortraitStage.MarkRowCues(ctx, entries);
            ProcessLineSequence(ctx, entries, 0);
            RunStaticDiagnostics(ctx, validateReferences);

            return ctx.Result;
        }

        private const int MaxBlockNestingDepth = 240;

        private static void ScanExplicitDeclarations(PreprocessContext ctx, string[] rawLines)
        {
            // Only standalone loads and targets (including inside inline question branches
            // that are emitted outside any enclosing beat) can declare resources or labels.
            var blockStack = new Stack<string>();
            var beatDepth = 0;
            for (var i = 0; i < rawLines.Length; i++)
            {
                var line = NormalizeLine(rawLines[i]);
                if (line.Equals("beat:", StringComparison.OrdinalIgnoreCase))
                {
                    blockStack.Push("beat");
                    beatDepth++;
                    continue;
                }
                if (IsQuestionOpener(line))
                {
                    blockStack.Push("question");
                    continue;
                }
                if (IsEndBeat(line))
                {
                    if (beatDepth > 0)
                    {
                        while (blockStack.Count > 0 && blockStack.Peek() != "beat")
                        {
                            blockStack.Pop();
                        }
                        if (blockStack.Count > 0 && blockStack.Peek() == "beat")
                        {
                            blockStack.Pop();
                        }
                        beatDepth--;
                    }
                    continue;
                }
                if (IsEndQuestion(line))
                {
                    if (blockStack.Count > 0 && blockStack.Peek() == "question")
                    {
                        blockStack.Pop();
                    }
                    continue;
                }
                var insideDirectBeat = beatDepth > 0 && (blockStack.Count == 0 || blockStack.Peek() == "beat");
                if (insideDirectBeat)
                {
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

                if (StartsWithKeyword(line, "amb") || StartsWithKeyword(line, "ambience"))
                {
                    if (TryTokenizeRespectingQuotes(line, out var ambTokens, out _) &&
                        ambTokens.Count >= 4 &&
                        !ambTokens[1].IsFullyQuoted &&
                        ambTokens[1].Value.Equals("load", StringComparison.OrdinalIgnoreCase))
                    {
                        RegisterExplicitLoad(ctx, "amb", ambTokens[2].Value);
                    }
                    continue;
                }

                if (!StartsWithKeyword(line, "load")) continue;

                if (!TryTokenizeRespectingQuotes(line, out var tokens, out _) || tokens.Count < 3) continue;
                if (tokens[1].Value.Equals("end", StringComparison.OrdinalIgnoreCase)) continue;

                if (tokens[1].Value.Equals("pic", StringComparison.OrdinalIgnoreCase))
                {
                    var id = tokens[2].Value;
                    if (ValidPictureLoad(line) && !ctx.Pictures.Add(id)) ctx.DuplicatePictures.Add(id);
                    continue;
                }
                RegisterExplicitLoad(ctx, tokens[1].Value, tokens[2].Value);
            }
        }

        private static void ProcessLineSequence(PreprocessContext ctx, List<SourceLineEntry> entries, int depth = 0)
        {
            if (depth > MaxBlockNestingDepth)
            {
                var srcLine = entries != null && entries.Count > 0 ? entries[0].SourceLine : 0;
                ctx.AddDiagnostic(srcLine, "Error", "NestingDepthExceeded",
                    $"Block nesting depth exceeds the maximum supported limit ({MaxBlockNestingDepth}).");
                return;
            }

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
                        if (IsSelectionBlockOpener(line))
                        {
                            activeChoice.NestedDepth++;
                        }
                        else if (IsEndChoiceLine(line) || IsEndQuestion(line))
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
                        CompileChoiceBlock(ctx, completed, depth);
                        continue;
                    }

                    if (IsSelectionBlockOpener(line))
                    {
                        if (activeChoice.Options.Count > 0)
                        {
                            activeChoice.NestedDepth++;
                            activeChoice.Options[activeChoice.Options.Count - 1].BodyLines.Add(entry);
                        }
                        else
                        {
                            ctx.AddDiagnostic(sourceLine, "Warning", "NestedChoiceBeforeOption", "Nested 'choice' block appeared before any option in outer 'choice'.");
                        }
                        continue;
                    }

                    if (IsChoiceOptionHeader(line))
                    {
                        var label = ParseChoiceOptionLabel(line, sourceLine, ctx);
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
                        ctx.AddDiagnostic(sourceLine, "Warning", "ChoiceContentBeforeOption", "Unexpected content inside 'choice' block before first option.");
                    }
                    continue;
                }

                if (IsQuestionOpener(line))
                {
                    var branches = CompileQuestion(ctx, entries, ref i, depth);
                    branches?.Invoke();
                    continue;
                }
                if (IsEndQuestion(line))
                {
                    ctx.AddDiagnostic(sourceLine, "Error", "UnexpectedEndQuestion", "Unexpected 'end question'.");
                    continue;
                }

                if (TryParseChoiceOpener(line, out var hasHighlight, out var highlightIdx, out var showScript))
                {
                    activeChoice = new ChoiceBlockState
                    {
                        OpenSourceLine = sourceLine,
                        HasHighlight = hasHighlight,
                        HighlightIndex = highlightIdx,
                        ShowScript = showScript
                    };
                    continue;
                }

                if (IsEndChoiceLine(line))
                {
                    ctx.AddDiagnostic(sourceLine, "Warning", "UnexpectedEndChoice", "Unexpected 'end choice' without matching 'choice'.");
                    continue;
                }

                if (line.Equals("beat:", StringComparison.OrdinalIgnoreCase))
                {
                    i = CompileBeat(ctx, entries, i, depth);
                    continue;
                }
                if (IsEndBeat(line))
                {
                    ctx.AddDiagnostic(sourceLine, "Error", "UnexpectedEndBeat", "Unexpected 'end beat' without matching 'beat:'.");
                    continue;
                }

                var start = ctx.Result.ExpandedLines.Count;
                if (IsStagedTransition(line))
                {
                    if (ReadStagedTransition(ctx, line, sourceLine).HasValue)
                        ctx.AddDiagnostic(sourceLine, "Error", "TransitionRequiresBeat", "A two-duration transition requires a beat block.");
                    ctx.EmitLine(string.Empty, sourceLine);
                    continue;
                }
                ExpandAndEmitLine(ctx, line, sourceLine);
                if (StartsWithKeyword(line, "wait") && !TryReadWait(line, out _))
                    ctx.AddDiagnostic(sourceLine, "Error", "InvalidWaitDuration", "Expected a finite, non-negative wait duration.");
                if (StartsWithKeyword(line, "next") && !line.Equals("next", StringComparison.OrdinalIgnoreCase))
                    ctx.AddDiagnostic(sourceLine, "Error", "UnexpectedNextArguments", "'next' takes no arguments.");
                if (ctx.Result.ExpandedLines.Count - start > 1)
                    SetScenarioLineRange(ctx, start, sourceLine, sourceLine, 0f);
            }

            if (activeChoice != null)
            {
                ctx.AddDiagnostic(activeChoice.OpenSourceLine, "Error", "UnclosedChoice", "Unclosed 'choice' block (missing 'end choice').");
                CompileChoiceBlock(ctx, activeChoice, depth);
            }
        }

        internal static bool IsEndBeat(string line)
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
            if (sourceStart != sourceEnd)
            {
                markers &= ~ScenarioLineMarkers.ContinueAfterTyping;
                for (int i = start; i < end; ++i)
                    if (SubtitleAdvance(ctx.Result.ExpandedLines[i]) == "done" &&
                        (markers & ScenarioLineMarkers.ExplicitInput) == 0)
                        markers |= ScenarioLineMarkers.ContinueAfterTyping;
            }
            if (transition.HasValue) owner = ScenarioAdvanceOwner.Transition;
            var info = new ScenarioLineInfo(start, end, sourceStart, sourceEnd, seconds, markers, owner,
                lastVideoRelease, transition);
            for (var i = start; i < end; i++) ctx.Result.ScenarioLines[i] = info;
        }

        public static string SubtitleAdvance(string command)
        {
            switch (ScenarioAdvanceRules.Keyword(command))
            {
                case "st": case "stm": case "str": break;
                default: return null;
            }
            var tokens = TokenizeRespectingQuotes(command);
            if (tokens.Count < 3 || (!tokens[1].IsFullyQuoted &&
                (tokens[1].Value.Equals("clear", StringComparison.OrdinalIgnoreCase) ||
                 tokens[1].Value.Equals("fadeout", StringComparison.OrdinalIgnoreCase)))) return null;
            foreach (var token in tokens)
            {
                if (token.IsFullyQuoted) continue;
                if (token.Value.Equals("next=now", StringComparison.OrdinalIgnoreCase)) return "now";
                if (token.Value.Equals("next=done", StringComparison.OrdinalIgnoreCase)) return "done";
            }
            return null;
        }

        private static ScenarioLineMarkers GetLineMarkers(string command)
        {
            if (command.StartsWith("=", StringComparison.Ordinal)) return ScenarioLineMarkers.AuthorBreak;
            switch (ScenarioAdvanceRules.Keyword(command))
            {
                case "next": return ScenarioLineMarkers.ExplicitInput;
                case "st": case "stm": case "str":
                    return SubtitleAdvance(command) == "done" ? ScenarioLineMarkers.ContinueAfterTyping : ScenarioLineMarkers.None;
                case "tc": return ScenarioLineMarkers.ContinueAfterTyping;
                default: return ScenarioLineMarkers.None;
            }
        }

        private static int CompileBeat(PreprocessContext ctx, List<SourceLineEntry> entries, int opener, int nestingDepth = 0)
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
            var maxBeatSource = sourceStart;
            Action questionBranches = null;
            var transitionIndex = FindStagedTransition(entries, opener);
            ScenarioTransitionTiming? transition = null;
            if (transitionIndex >= 0)
            {
                var entry = entries[transitionIndex];
                transition = ReadStagedTransition(ctx, entry.Text, entry.SourceLine);
                if (transition.HasValue)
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
                    ctx.AddDiagnostic(entry.SourceLine, "Error", "NestedBeat", "Nested 'beat:' blocks are not supported.");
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
                        ctx.AddDiagnostic(entry.SourceLine, "Error", "InvalidTransitionBeatCommand", "A transition beat accepts one transition and immediate stage commands only.");
                        continue;
                    }
                }
                if (StartsWithKeyword(line, "wait"))
                {
                    if (entry.SourceLine > maxBeatSource) maxBeatSource = entry.SourceLine;
                    if (hasWait)
                        ctx.AddDiagnostic(entry.SourceLine, "Error", "DuplicateBeatWait", "A beat can declare wait only once.");
                    else if (TryReadWait(line, out var parsed))
                        seconds = parsed;
                    else
                        ctx.AddDiagnostic(entry.SourceLine, "Error", "InvalidWaitDuration", "Expected a finite, non-negative wait duration.");
                    hasWait = true;
                    continue;
                }

                if (StartsWithKeyword(line, "next") && !line.Equals("next", StringComparison.OrdinalIgnoreCase))
                {
                    ctx.AddDiagnostic(entry.SourceLine, "Error", "UnexpectedNextArguments", "'next' takes no arguments.");
                    continue;
                }

                // Reject declarations before expansion, which may register characters or assets.
                var beatKw = ScenarioAdvanceRules.Keyword(line);
                if (ScenarioAdvanceRules.IsScriptSwitch(line) || beatKw.StartsWith("choice(", StringComparison.OrdinalIgnoreCase) || IsEndChoiceLine(line) ||
                    ((beatKw == "amb" || beatKw == "ambience") &&
                     ScenarioAdvanceRules.Keyword(line.TrimStart().Substring(beatKw.Length)).Trim('"', '`') == "load"))
                {
                    ctx.AddDiagnostic(entry.SourceLine, "Error", "ReservedBeatCommand", "Command is reserved for a separate scenario line.");
                    continue;
                }
                switch (beatKw)
                {
                    case "target":
                    case "bookmark":
                    case "choice":
                    case "choice:":
                    case "endchoice":
                    case "jump":
                    case "loop":
                    case "changetxt":
                    case "load":
                    case "char":
                    case "end":
                        ctx.AddDiagnostic(entry.SourceLine, "Error", "ReservedBeatCommand", "Command is reserved for a separate scenario line.");
                        continue;
                }

                var first = ctx.Result.ExpandedLines.Count;
                Action branches = null;
                if (IsQuestionOpener(line))
                    branches = CompileQuestion(ctx, entries, ref i, nestingDepth);
                else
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
                        keyword == "choice:" || ScenarioAdvanceRules.IsScriptSwitch(command) || keyword == "changetxt" || keyword == "load" ||
                        keyword == "char" || keyword == "end")
                        valid = false;
                }
                valid &= !(nextManual && nextInteraction);
                if (!valid)
                {
                    ctx.AddDiagnostic(entry.SourceLine, "Error", "ConflictingBeatCommand", "Command conflicts with another owner or is reserved for a separate scenario line.");
                    var count = ctx.Result.ExpandedLines.Count - first;
                    ctx.Result.ExpandedLines.RemoveRange(first, count);
                    ctx.Result.ExpandedToSourceLine.RemoveRange(first, count);
                    ctx.Result.ScenarioLines.RemoveRange(first, count);
                    continue;
                }
                if (branches != null) questionBranches = branches;
                hasManual = nextManual;
                hasText = nextText;
                hasInteraction = nextInteraction;
                hasMedia = nextMedia;
                hasTransition = nextTransition;
            }

            if (i == entries.Count)
                ctx.AddDiagnostic(sourceStart, "Error", "UnclosedBeat", "Unclosed 'beat:' block (missing 'end beat').");
            if (transition.HasValue) ctx.EmitLine("transition __reveal", entries[transitionIndex].SourceLine);
            if (ctx.Result.ExpandedLines.Count == start) ctx.EmitLine(string.Empty, sourceStart);
            var beatEndSource = entries[Math.Min(i, entries.Count - 1)].SourceLine;
            if (questionBranches != null)
            {
                // Keep outer beat SourceEnd tight to lines actually emitted in [start, end)
                // plus non-emitting direct beat directives (such as wait) so deferred question
                // branch lines remain directly addressable by targetLine.
                var maxEmittedSource = maxBeatSource;
                for (var emittedIdx = start; emittedIdx < ctx.Result.ExpandedToSourceLine.Count; emittedIdx++)
                {
                    if (ctx.Result.ExpandedToSourceLine[emittedIdx] > maxEmittedSource)
                    {
                        maxEmittedSource = ctx.Result.ExpandedToSourceLine[emittedIdx];
                    }
                }
                beatEndSource = maxEmittedSource;
            }
            SetScenarioLineRange(ctx, start, sourceStart, beatEndSource, seconds, transition);
            if (hasWait)
            {
                ctx.Stage.AdvanceRowCommands(ctx, seconds);
                ctx.Stage.ClearMotionSlots();
            }
            questionBranches?.Invoke();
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
            if (args[1].Equals("bgoverlap", StringComparison.OrdinalIgnoreCase) ||
                args[1].Equals("fade", StringComparison.OrdinalIgnoreCase) ||
                args[1].Equals("fade_white", StringComparison.OrdinalIgnoreCase)) return true;
            return args.Length >= 4 && IsTransitionNumber(args[2]) && IsTransitionNumber(args[3]);
        }

        internal static bool IsOfficialTransitionId(string value)
        {
            foreach (var digit in value)
                if (digit < '0' || digit > '9') return false;
            return value.Length != 0;
        }

        private static ScenarioTransitionTiming? ReadStagedTransition(PreprocessContext ctx, string line, int sourceLine)
        {
            var args = SplitTransition(line);
            var typeOrId = args[1];
            var capabilities = ctx.Capabilities;
            void Error(string code, string message) => ctx.AddDiagnostic(sourceLine, "Error", code, message, typeOrId);

            if (IsOfficialTransitionId(typeOrId))
            {
                if (args.Length != 2)
                    Error("UnexpectedTransitionArguments", "An official transition ID takes no additional arguments.");
                else
                {
                    var result = capabilities.LookupOfficialTransition(typeOrId);
                    var phase = result.FailedPhase;
                    var type = result.FailedType;
                    switch (result.Status)
                    {
                        case TransitionStatus.Found:
                            return new ScenarioTransitionTiming(result.CoverType, result.RevealType,
                                result.CoverSeconds, result.RevealSeconds);
                        case TransitionStatus.TableUnavailable:
                            Error("TableUnavailable", $"Official transition table unavailable (ID {typeOrId}).");
                            break;
                        case TransitionStatus.UnknownId:
                            Error("UnknownTransitionId", $"Unknown official transition ID '{typeOrId}'.");
                            break;
                        case TransitionStatus.MissingPhaseResource:
                            Error("MissingTransitionResource", $"Official transition ID '{typeOrId}' has numeric {phase} type '{type}' but is missing table field Transition{phase}Resource.");
                            break;
                        case TransitionStatus.BackgroundOverlap:
                            Error("TransitionBackgroundOverlap", $"Official transition ID '{typeOrId}' {phase} phase '{type}' requires background overlap rendering, which is unsupported in staged transitions.");
                            break;
                        case TransitionStatus.UnsupportedType:
                            Error("UnsupportedTransitionType", $"Official transition ID '{typeOrId}' {phase} phase '{type}' does not support two-stage transitions yet.");
                            break;
                        default:
                            throw new ArgumentOutOfRangeException(nameof(result.Status));
                    }
                }
            }
            else if (!capabilities.SupportsStagedTransition(typeOrId))
                Error("UnsupportedStagedTransition", $"Unsupported two-duration transition: '{typeOrId}'.");
            else if (args.Length != 4 || !TryReadTransitionSeconds(args[2], out var cover) ||
                     !TryReadTransitionSeconds(args[3], out var reveal))
                Error("InvalidTransitionDurations", "Expected two finite, non-negative transition durations.");
            else
                return new ScenarioTransitionTiming(typeOrId, typeOrId, cover, reveal);

            return null;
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
                else if (IsQuestionOpener(line))
                {
                    int nested = 1;
                    while (i + 1 < entries.Count && nested > 0)
                    {
                        var inner = entries[++i].Text;
                        if (IsQuestionOpener(inner)) nested++;
                        else if (IsEndQuestion(inner)) nested--;
                    }
                }
                else if (depth == 0 && IsStagedTransition(line)) return i;
            }
            return -1;
        }

        private static void ExpandAndEmitLine(PreprocessContext ctx, string line, int sourceLine)
        {
            if (StartsWithKeyword(line, "load") && TryTokenizeRespectingQuotes(line, out var load, out var unclosedLoad) &&
                load.Count > 1)
            {
                if (!ValidSpriteOptions(line, load, unclosedLoad, out _, out _))
                    ctx.AddDiagnostic(sourceLine, "Warning", "InvalidSpriteOptions",
                        "Expected scale=<positive number> and/or idle=<animation> after the sprite asset. Ignoring the options.");
                if (load[1].Value.Equals("pic", StringComparison.OrdinalIgnoreCase) &&
                    (!ValidPictureLoad(line) || ctx.DuplicatePictures.Contains(load[2].Value)))
                {
                    ctx.AddDiagnostic(sourceLine, "Error", "InvalidPictureLoad", "Expected unique load pic <ID> bg|cover <file> layer=bg|mg|fg or z=<number>.");
                    return;
                }
            }
            if (line.Length == 0 ||
                line.StartsWith("//", StringComparison.Ordinal) ||
                line.StartsWith("=", StringComparison.Ordinal) ||
                StartsWithKeyword(line, "load") ||
                StartsWithKeyword(line, "target"))
            {
                ctx.EmitLine(line, sourceLine);
                return;
            }

            if (StartsWithKeyword(line, "touch"))
            {
                if (TryReadTouch(line, out _, out _, out _, out _)) ctx.EmitLine(line, sourceLine);
                else ctx.AddDiagnostic(sourceLine, "Error", "InvalidTouch", "Expected touch <x> <y> <w> <h> with four finite numbers.");
                return;
            }
            if (StartsWithKeyword(line, "question"))
            {
                ctx.AddDiagnostic(sourceLine, "Error", "InvalidQuestionSyntax", "Expected a quoted question title and a trailing colon.");
                return;
            }
            var outLines = new List<string>(4);
            ctx.PendingLineMarkers = ScenarioLineMarkers.None;
            ctx.RowCue = ctx.RowCueLines.Contains(sourceLine);
            ExpandSingleLine(ctx, line, sourceLine, outLines);
            var extraMarkers = ctx.PendingLineMarkers;
            ctx.PendingLineMarkers = ScenarioLineMarkers.None;
            for (var i = 0; i < outLines.Count; i++)
            {
                ctx.EmitLine(outLines[i], sourceLine, extraMarkers);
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
                    ctx.AddDiagnostic(sourceLine, "Error", "InvalidDelay", "Expected a finite duration and a command in at/delay.");
                    return;
                }

                if (ScenarioAdvanceRules.IsForbiddenDelayedCommand(inner) ||
                    StartsWithKeyword(inner, "say") || StartsWithKeyword(inner, "sensei") ||
                    inner.StartsWith("\"", StringComparison.Ordinal) ||
                    TryParseColonDialogue(inner, out _, out _))
                {
                    ctx.AddDiagnostic(sourceLine, "Error", "ForbiddenDelayedCommand", "Delayed commands cannot hold scenario line advance.");
                    return;
                }

                var innerOut = new List<string>(4);
                var delayedStage = ctx.Stage;
                // Expand shorthand and multi-target lines before deciding
                // whether to defer their visibility effects.
                var before = delayedStage.Clone();
                ExpandSingleLine(ctx, inner, sourceLine, innerOut);
                if (innerOut.Exists(command => before.IsRowCommand(ctx, command))) ctx.Stage = before;
                if (innerOut.Exists(ScenarioAdvanceRules.IsForbiddenDelayedCommand))
                {
                    ctx.AddDiagnostic(sourceLine, "Error", "ForbiddenDelayedCommand", "Delayed commands cannot hold scenario line advance.");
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

            if (ExpandTargetList(ctx, line, sourceLine, outLines)) return;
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

                        if (!ctx.KnownSprIds.ContainsKey(id) &&
                            ctx.Resolver.TryResolveSprite(id, true, out var probedAsset) &&
                            ((!hasNameOverride && !hasClubOverride) || AssetPaths.IsExtra(probedAsset)))
                        {
                            profile.HasSprite = true;
                            EnsureImplicitSpr(ctx, id, probedAsset, isComm);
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
                        var treatAsSprAsset = ctx.Resolver.TryResolveSprite(firstPos.Value, false, out _) ||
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
                            else if (ctx.Resolver.TryResolveSprite(id, true, out var probedAsset))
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

        private static void HandleSayCommand(PreprocessContext ctx, string line, int sourceLine, List<string> outLines)
        {
            if (!TryTokenizeRespectingQuotes(line, out var tokens, out var hasUnclosedQuote))
            {
                outLines.Add(line);
                return;
            }

            if (hasUnclosedQuote)
            {
                ctx.AddDiagnostic(sourceLine, "Warning", "UnclosedQuote", "Unclosed quote in 'say' command.", "say");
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
            ParseSpeakerToken(speakerSpec, out var speakerId, out var senseiModifier);

            if (speakerId.Equals("sensei", StringComparison.OrdinalIgnoreCase))
            {
                var showScript = ParseShowScript(senseiModifier);
                if (!showScript.HasValue && senseiModifier.StartsWith("showscript=", StringComparison.OrdinalIgnoreCase))
                    ctx.AddDiagnostic(sourceLine, "Error", "InvalidShowScript", "Expected showscript=on or showscript=off.", "sensei");
                HandleSenseiCommand(ctx, rest, speakerSpec + ": " + rest, sourceLine, outLines, showScript);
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
                    ctx.AddDiagnostic(sourceLine, "Warning", "UnclosedQuote", "Unclosed quote in colon dialogue.", "dialogue");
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
                ctx.AddDiagnostic(sourceLine, "Warning", "UnclosedQuote", "Unclosed quote in narrator dialogue line.", "narrator");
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
                    if (TryParseTokenizedKeyValueParts(tok.Value, out var key, out var val))
                    {
                        ApplyKeyValueModifier(key, val, mods);
                    }
                }
            }

            var isAllChorus = (charId.Equals("all", StringComparison.OrdinalIgnoreCase) ||
                               charId.Equals("#all", StringComparison.OrdinalIgnoreCase)) &&
                              !ctx.KnownSprIds.ContainsKey(charId) &&
                              !ctx.CharProfiles.ContainsKey(charId);
            var isMultiChorus = !isAllChorus && !string.IsNullOrEmpty(charId) && charId.IndexOf('+') >= 0;

            if (isAllChorus || isMultiChorus)
            {
                var speakerSprIds = new List<string>();
                var names = new List<string>();
                var clubs = new List<string>();

                if (isMultiChorus)
                {
                    foreach (var rawPart in charId.Split('+'))
                    {
                        var part = rawPart.Trim();
                        if (part.Length == 0) continue;
                        var partHasSpr = ctx.KnownSprIds.TryGetValue(part, out var partResolved);
                        var partCanonical = partHasSpr ? partResolved : part;
                        if (partHasSpr && ctx.CharProfiles.TryGetValue(partCanonical, out var partSprProf) && !partSprProf.HasSprite)
                        {
                            partHasSpr = false;
                        }
                        if (partHasSpr && !speakerSprIds.Contains(partCanonical))
                        {
                            speakerSprIds.Add(partCanonical);
                        }
                        if (ctx.CharProfiles.TryGetValue(partCanonical, out var partProf))
                        {
                            names.Add(partProf.DisplayName ?? partCanonical);
                            if (!string.IsNullOrEmpty(partProf.Club)) clubs.Add(partProf.Club);
                        }
                        else
                        {
                            names.Add(partCanonical);
                        }
                    }
                }

                var chorusName = isAllChorus ? string.Empty : string.Join("&", names);
                var chorusClub = string.Empty;
                if (clubs.Count > 0)
                {
                    var allSame = true;
                    for (var ci = 1; ci < clubs.Count; ci++)
                    {
                        if (!string.Equals(clubs[ci], clubs[0], StringComparison.Ordinal))
                        {
                            allSame = false;
                            break;
                        }
                    }
                    chorusClub = allSame ? clubs[0] : clubs[0];
                }
                if (mods.HasNameOverride) chorusName = mods.NameOverride;
                if (mods.HasClubOverride) chorusClub = mods.ClubOverride;

                for (var si = 0; si < speakerSprIds.Count; si++)
                {
                    var sid = speakerSprIds[si];
                    if (!string.IsNullOrEmpty(mods.State)) outLines.Add("spr state " + sid + " " + mods.State);
                    for (var ei = 0; ei < mods.Emotions.Count; ei++) outLines.Add("spr emo " + sid + " " + mods.Emotions[ei]);
                    for (var ai = 0; ai < mods.Actions.Count; ai++) EmitSpriteActionCommand(ctx, sid, mods.Actions[ai], outLines);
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
                    outLines.Add("voice play " + voiceId + " once");
                }

                var chorusSafeName = SanitizeBackticks(chorusName);
                var chorusSafeClub = SanitizeBackticks(chorusClub);
                var chorusSafeText = SanitizeBackticks(dialogueText);
                var hlTarget = isAllChorus ? "all" : string.Join("+", speakerSprIds);
                if (mods.ContinueAfterTyping)
                {
                    ctx.PendingLineMarkers |= ScenarioLineMarkers.ContinueAfterTyping;
                }
                if (!string.IsNullOrEmpty(hlTarget))
                {
                    outLines.Add("th " + hlTarget + " `" + chorusSafeName + "` `" + chorusSafeClub + "` `" + chorusSafeText + "`");
                }
                else
                {
                    outLines.Add((mods.ContinueAfterTyping ? "tc `" : "t `") + chorusSafeName + "` `" + chorusSafeClub + "` `" + chorusSafeText + "`");
                }
                return;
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
                    if (ctx.Stage.IsVisible(canonicalCharId))
                    {
                        // An implicit pos would call SetX and cancel the slide or move.
                        if (!ctx.Stage.RepeatsMotion(canonicalCharId, normalizedSlot))
                        {
                            outLines.Add("s " + canonicalCharId + " pos " + normalizedSlot);
                            ctx.Stage.MoveSprite(canonicalCharId, normalizedSlot);
                        }
                    }
                    else
                    {
                        outLines.Add("spr show " + canonicalCharId + " " + normalizedSlot);
                        ctx.Stage.ShowSprite(canonicalCharId, normalizedSlot);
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
                outLines.Add("voice play " + voiceId + " once");
            }

            var safeName = SanitizeBackticks(displayName);
            var safeClub = SanitizeBackticks(club);
            var safeText = SanitizeBackticks(dialogueText);

            if (mods.ContinueAfterTyping)
            {
                ctx.PendingLineMarkers |= ScenarioLineMarkers.ContinueAfterTyping;
            }

            if (hasLoadedSpr)
            {
                outLines.Add("th " + canonicalCharId + " `" + safeName + "` `" + safeClub + "` `" + safeText + "`");
            }
            else
            {
                outLines.Add((mods.ContinueAfterTyping ? "tc `" : "t `") + safeName + "` `" + safeClub + "` `" + safeText + "`");
            }
        }

        private static void EmitSpriteActionCommand(PreprocessContext ctx, string canonicalCharId, string actionVerb, List<string> outLines)
        {
            if (string.IsNullOrEmpty(actionVerb)) return;

            var trimmed = actionVerb.Trim();
            if (trimmed.Equals("al", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("ar", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Stage.ShowSprite(canonicalCharId);
            }
            else if (IsDisappearingSpriteVerb(trimmed))
            {
                ctx.Stage.Hide(canonicalCharId);
            }

            outLines.Add("s " + canonicalCharId + " " + trimmed);
        }

        public static bool IsDisappearingSpriteVerb(string verb, string argument = null)
        {
            switch (verb.ToLowerInvariant())
            {
                case "hide": case "hided": case "dl": case "dr":
                case "falldownlauto": case "falldownrauto":
                case "falldownleftauto": case "falldownrightauto":
                    return true;
                case "falldownl": case "falldownr": case "falldownleft": case "falldownright":
                    switch (argument?.Trim().ToLowerInvariant())
                    {
                        case "auto": case "autohide": case "hide": case "true": case "1": return true;
                    }
                    break;
            }
            return false;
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
            else if (item.Equals("tc", StringComparison.OrdinalIgnoreCase))
            {
                mods.ContinueAfterTyping = true;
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
            List<string> outLines,
            bool? showScript = null)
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

            var options = ParseSenseiOptions(rest, sourceLine, ctx);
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

            outLines.Add(SelectionCommand(sb, showScript));
            outLines.Add("target " + targetName);
        }

        private static List<string> ParseSenseiOptions(string rest, int sourceLine, PreprocessContext ctx)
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
                        ctx.AddDiagnostic(sourceLine, "Warning", "UnclosedQuote", "Unclosed quote in 'sensei' command.", "sensei");
                    }
                    options.Add(text);
                }
                return options;
            }

            TryTokenizeRespectingQuotes(rest, out var tokens, out var hasUnclosedQuote);
            if (hasUnclosedQuote)
            {
                ctx.AddDiagnostic(sourceLine, "Warning", "UnclosedQuote", "Unclosed quote in 'sensei' command.", "sensei");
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
                ctx.Stage.ShowSprite(id, slot);
                return;
            }

            // Grouping entrances must not move the cast. Layout is an explicit command.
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
                    ctx.Stage.ShowSprite(id, slot);
                }
                else
                {
                    var id = ResolveCanonicalSprId(ctx, spec);
                    outLines.Add("spr show " + id);
                    ctx.Stage.ShowSprite(id);
                }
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
                ctx.Stage.HideGroup("all");
                return;
            }

            for (var i = 1; i < tokens.Length; i++)
            {
                var token = tokens[i];
                var at = token.IndexOf('@');
                if (at > 0) token = token.Substring(0, at);
                if (IsSpriteGroupOperand(ctx, token))
                {
                    outLines.Add("s " + token + " hide");
                    ctx.Stage.HideGroup(token);
                    continue;
                }
                var id = ResolveCanonicalSprId(ctx, token);
                outLines.Add("s " + id + " hide");
                ctx.Stage.Hide(id);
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

        private static bool? ParseShowScript(string modifier)
        {
            if (modifier.Equals("showscript=on", StringComparison.OrdinalIgnoreCase)) return true;
            if (modifier.Equals("showscript=off", StringComparison.OrdinalIgnoreCase)) return false;
            return null;
        }

        // Keep the flag after the pairs so it cannot shift label, target or localization indices.
        private static string SelectionCommand(StringBuilder command, bool? showScript)
        {
            if (showScript.HasValue) command.Append(showScript.Value ? " showscript=on" : " showscript=off");
            return command.ToString();
        }

        public static bool SelectionShowsScript(string command, bool fallback)
        {
            var lastQuote = command.LastIndexOf('`');
            return lastQuote < 0 || lastQuote == command.Length - 1 ? fallback
                : ParseShowScript(command.Substring(lastQuote + 1).Trim()) ?? fallback;
        }

        internal static bool TryParseChoiceOpener(string line, out bool hasHighlight, out int highlightIndex)
            => TryParseChoiceOpener(line, out hasHighlight, out highlightIndex, out _);

        private static bool TryParseChoiceOpener(string line, out bool hasHighlight, out int highlightIndex, out bool? showScript)
        {
            showScript = null;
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

            foreach (var part in rest.Split(','))
            {
                var value = part.Trim();
                var visibility = ParseShowScript(value);
                if (visibility.HasValue)
                {
                    if (showScript.HasValue) return false;
                    showScript = visibility;
                    continue;
                }
                if (TryParseKeyValue(value, "highlight", out var hlVal)) value = hlVal.Trim();
                if (hasHighlight || !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) || index <= 0)
                    return false;
                hasHighlight = true;
                highlightIndex = index;
            }
            return true;
        }

        internal static bool IsEndChoiceLine(string line)
        {
            if (string.IsNullOrEmpty(line)) return false;
            if (line.Equals("endchoice", StringComparison.OrdinalIgnoreCase)) return true;

            if (!StartsWithKeyword(line, "end")) return false;
            var rest = line.Substring(3).Trim();
            return rest.Equals("choice", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsChoiceOptionHeader(string line)
        {
            if (string.IsNullOrEmpty(line) || line.Length < 2) return false;
            return line[0] == '-' && char.IsWhiteSpace(line[1]);
        }

        private static string ParseChoiceOptionLabel(string line, int sourceLine, PreprocessContext ctx)
        {
            var afterDash = line.Substring(1).Trim();
            if (afterDash.Length == 0) return string.Empty;

            if (afterDash[0] == '"' || afterDash[0] == '`')
            {
                TryTokenizeRespectingQuotes(afterDash, out var tokens, out var hasUnclosedQuote);
                if (hasUnclosedQuote)
                {
                    ctx.AddDiagnostic(sourceLine, "Warning", "UnclosedQuote", "Unclosed quote in 'choice' option.", "choice");
                }
                return tokens.Count > 0 ? tokens[0].Value : string.Empty;
            }

            if (afterDash.EndsWith(":", StringComparison.Ordinal))
            {
                afterDash = afterDash.Substring(0, afterDash.Length - 1).TrimEnd();
            }

            return NormalizeUnquotedLineBreaks(afterDash);
        }

        private static void CompileChoiceBlock(PreprocessContext ctx, ChoiceBlockState block, int depth = 0)
        {
            if (block.Options.Count == 0)
            {
                ctx.AddDiagnostic(block.OpenSourceLine, "Warning", "EmptyChoice", "Empty 'choice' block has no options.");
                return;
            }

            if (block.Options.Count > 3)
            {
                ctx.AddDiagnostic(
                    block.OpenSourceLine,
                    "Warning",
                    "TooManyChoiceOptions",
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

            ctx.EmitLine(SelectionCommand(btnSb, block.ShowScript), block.OpenSourceLine);

            var entryStage = ctx.Stage;
            PortraitStage mergedStage = null;
            var lastEmittedLine = block.OpenSourceLine;
            for (var i = 0; i < block.Options.Count; i++)
            {
                var opt = block.Options[i];
                var optHeaderLine = opt.HeaderSourceLine > 0 ? opt.HeaderSourceLine : lastEmittedLine;
                if (optHeaderLine > lastEmittedLine) lastEmittedLine = optHeaderLine;

                if (!optHasBody[i])
                {
                    MergeStage(ref mergedStage, entryStage);
                    continue;
                }

                ctx.Stage = entryStage.Clone();

                ctx.EmitLine("target " + optTargets[i], optHeaderLine);
                var startIdx = ctx.Result.ExpandedLines.Count;
                ProcessLineSequence(ctx, opt.BodyLines, depth + 1);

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
                if (!IsTerminalBranchCommand(lastCmd))
                {
                    ctx.EmitLine("jump " + endTarget, optEndLine);
                    MergeStage(ref mergedStage, ctx.Stage);
                }
            }

            ctx.Stage = mergedStage ?? new PortraitStage();

            var endSourceLine = block.CloseSourceLine > 0 ? block.CloseSourceLine : lastEmittedLine;
            ctx.EmitLine("target " + endTarget, endSourceLine);
        }

        private static void MergeStage(ref PortraitStage merged, PortraitStage branch)
        {
            if (merged == null) merged = branch.Clone();
            else merged.Merge(branch);
        }

        private static bool IsTerminalBranchCommand(string cmd)
        {
            if (string.IsNullOrEmpty(cmd)) return false;
            if (ScenarioAdvanceRules.IsScriptSwitch(cmd)) return true;
            if (StartsWithKeyword(cmd, "jump") ||
                StartsWithKeyword(cmd, "loop") ||
                StartsWithKeyword(cmd, "changetxt"))
            {
                var parts = cmd.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                return parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[1]);
            }
            if (!StartsWithKeyword(cmd, "end")) return false;
            var rest = cmd.Length > 3 ? cmd.Substring(3).Trim() : string.Empty;
            return !StartsWithKeyword(rest, "clear");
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

        internal static bool TryParseColonDialogue(string line, out string speakerSpec, out string rest)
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

        // Normalize only the execution operands. The compiled line must retain the
        // author's ordering and speed keyword for replay and source-aware edits.
        public static string[] PlaybackAxisOperands(string[] words)
        {
            if (words.Length < 5 || !words[0].Equals("spr", StringComparison.OrdinalIgnoreCase)) return words;
            var verb = words[1].ToLowerInvariant();
            if (verb != "movex" && verb != "movey" && verb != "movexy") return words;
            int time = verb == "movexy" ? 5 : 4;
            if (words.Length <= time || !PictureNumber(words[3], out _) ||
                (time == 5 && !PictureNumber(words[4], out _))) return words;

            bool speed = words.Length == time + 2 && words[time] == "speed";
            int index = speed ? time + 1 : time;
            if (words.Length != index + 1 || !PictureNumber(words[index], out var value)) return words;
            // A negative bare value was only ever a legacy speed.
            if (!speed && value < 0) return words;
            var result = new string[time + 1];
            Array.Copy(words, result, time);
            result[time] = speed ? (value > 0 ? words[index] : "0.6s") : words[index] + "s";
            return result;
        }

        // A bare number keeps the legacy axis-specific speed rules. Only a suffix denotes seconds.
        public static bool TryReadMoveTiming(string token, out float? speed, out float? duration)
        {
            speed = duration = null;
            if (token == null) return true;
            bool seconds = token.EndsWith("s", StringComparison.OrdinalIgnoreCase);
            string number = seconds ? token.Substring(0, token.Length - 1) : token;
            if (!float.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
                float.IsNaN(value) || float.IsInfinity(value) || (seconds && value < 0f)) return false;
            if (seconds) duration = value;
            else speed = value;
            return true;
        }

        public static bool TryReadMoveX(string[] tokens, int start, out float? speed, out float? duration)
        {
            speed = duration = null;
            return tokens.Length > start &&
                (PictureNumber(tokens[start], out _) || ScenarioVocabulary.CanonicalSlots.Contains(tokens[start].ToLowerInvariant())) &&
                TryReadMoveTiming(tokens.Length > start + 1 ? tokens[start + 1] : null, out speed, out duration);
        }

        public static bool TryReadOffset(string[] tokens, int start, out float x, out float y, out float seconds)
        {
            x = y = seconds = 0;
            return (tokens.Length == start + 2 || tokens.Length == start + 3) &&
                PictureNumber(tokens[start], out x) && PictureNumber(tokens[start + 1], out y) &&
                (tokens.Length == start + 2 || PictureNumber(tokens[start + 2], out seconds) && seconds >= 0);
        }

        public static bool TryReadMoveXY(string[] tokens, int start, out float x, out float y,
            out float? speed, out float? duration)
        {
            x = y = 0f;
            speed = duration = null;
            return tokens.Length >= start + 2 && tokens.Length <= start + 3 &&
                float.TryParse(tokens[start], NumberStyles.Float, CultureInfo.InvariantCulture, out x) &&
                !float.IsNaN(x) && !float.IsInfinity(x) &&
                TryReadMoveY(tokens, start + 1, out y, out speed, out duration);
        }

        public static bool TryReadMoveY(string[] tokens, int start, out float y, out float? speed, out float? duration)
        {
            y = 0f;
            speed = duration = null;
            return tokens.Length > start &&
                float.TryParse(tokens[start], NumberStyles.Float, CultureInfo.InvariantCulture, out y) &&
                !float.IsNaN(y) && !float.IsInfinity(y) &&
                TryReadMoveTiming(tokens.Length > start + 1 ? tokens[start + 1] : null, out speed, out duration);
        }

        private static bool ValidPictureLoad(string line)
        {
            if (!TryTokenizeRespectingQuotes(line, out var t, out var unclosed) || unclosed || t.Count != 6 ||
                string.IsNullOrWhiteSpace(t[2].Value) || string.IsNullOrWhiteSpace(t[4].Value)) return false;
            var source = t[3].Value.ToLowerInvariant();
            return (source == "bg" || source == "cover") &&
                   TryPictureLayer(t[5].Value, out _);
        }

        // Only a complete named tail after an explicit asset has new semantics.
        // A three-word load, an asset named "scale=..." and old positional tails stay intact.
        public static bool TrySpriteOptions(string line, out float scale, out string idle)
        {
            TryTokenizeRespectingQuotes(line, out var tokens, out var unclosed);
            return ValidSpriteOptions(line, tokens, unclosed, out scale, out idle);
        }

        private static bool ValidSpriteOptions(string line, List<Token> tokens, bool unclosed,
            out float scale, out string idle)
        {
            scale = 1f;
            idle = null;
            if (tokens.Count <= 4 || !(tokens[1].Value.Equals("spr", StringComparison.OrdinalIgnoreCase) ||
                tokens[1].Value.Equals("sprC", StringComparison.OrdinalIgnoreCase))) return true;

            var factor = 1f;
            var hasScale = false;
            string preferred = null;
            var unknown = false;
            for (var i = 4; i < tokens.Count; ++i)
            {
                var token = tokens[i];
                var raw = line.Substring(token.Start, (i + 1 < tokens.Count ? tokens[i + 1].Start : line.Length) - token.Start).TrimEnd();
                if (raw.StartsWith("scale=", StringComparison.Ordinal))
                {
                    if (hasScale || !PictureNumber(raw.Substring(6), out factor) || factor <= 0) return false;
                    hasScale = true;
                }
                else if (raw.StartsWith("idle=", StringComparison.Ordinal))
                {
                    if (preferred != null || raw.Length == 5) return false;
                    var value = raw.Substring(5);
                    if (value[0] == '"' || value[0] == '`')
                    {
                        var pos = 1;
                        var text = new StringBuilder();
                        if (!ReadQuotedContent(value, ref pos, value[0], text, decodeLineBreaks: false) || pos != value.Length) return false;
                        preferred = text.ToString();
                    }
                    else
                    {
                        if (value.IndexOf('"') >= 0 || value.IndexOf('`') >= 0) return false;
                        preferred = value;
                    }
                    if (string.IsNullOrWhiteSpace(preferred)) return false;
                }
                else unknown = true;
            }
            if (!hasScale && preferred == null) return true;
            if (unclosed || unknown || string.IsNullOrWhiteSpace(tokens[3].Value)) return false;
            scale = factor;
            idle = preferred;
            return true;
        }

        public static bool TryPictureLayer(string option, out float z)
        {
            switch (option.ToLowerInvariant())
            {
                case "layer=bg": z = -10; return true;
                case "layer=mg": z = 10; return true;
                case "layer=fg": z = 20; return true;
                default:
                    z = 0;
                    return option.StartsWith("z=", StringComparison.OrdinalIgnoreCase) &&
                           PictureNumber(option.Substring(2), out z);
            }
        }

        // cam shake and the legacy explicit official form both use a multiplier.
        // Only the explicit form permits an omitted strength. Never infer the
        // units from the value or treat a zero duration as a stop request.
        public static bool TryCameraShake(string[] tokens, float defaultSeconds, out float strength, out float seconds)
        {
            strength = 1f;
            seconds = defaultSeconds;
            if (tokens.Length < 3) return false;
            var legacy = tokens[2].Equals("official", StringComparison.OrdinalIgnoreCase);
            int index = legacy ? 3 : 2;
            if (index < tokens.Length && PictureNumber(tokens[index], out var value))
                strength = value;
            else if (!legacy)
                return false;
            if (index + 1 < tokens.Length && PictureNumber(tokens[index + 1], out var duration) && duration > 0f)
                seconds = duration;
            return true;
        }

        public struct ShakeParameters
        {
            public float Strength, Seconds;
            public int Frequency;
        }

        public static bool TryShake(string[] args, int start, out ShakeParameters shake)
        {
            shake = new ShakeParameters { Seconds = 0.5f, Frequency = 6 };
            var count = args.Length - start;
            return count >= 1 && count <= 3 &&
                PictureNumber(args[start], out shake.Strength) && shake.Strength >= 0 &&
                (count < 2 || PictureNumber(args[start + 1], out shake.Seconds) && shake.Seconds >= 0) &&
                (count < 3 || int.TryParse(args[start + 2], NumberStyles.None, CultureInfo.InvariantCulture,
                    out shake.Frequency) && shake.Frequency > 0);
        }

        public struct PictureCommand
        {
            public string Id, Action;
            public float X, Y, Value, Seconds;
            public ShakeParameters Shake;
            public bool Positioned, ResetZ;
        }

        private static bool PictureNumber(string text, out float value) =>
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
            !float.IsNaN(value) && !float.IsInfinity(value);

        public static bool TryPicture(string line, out PictureCommand cmd)
        {
            cmd = default;
            if (!TryTokenizeRespectingQuotes(line, out var t, out var unclosed) || unclosed || t.Count < 3) return false;
            return TryPicture(t, true, out cmd) || TryPicture(t, false, out cmd);
        }

        // Choose the order by the entire syntax, before looking up the target.
        private static bool TryPicture(List<Token> t, bool standard, out PictureCommand cmd)
        {
            cmd = default;
            if (t.Count < 3 || (standard && t[1].IsFullyQuoted)) return false;
            cmd.Id = t[standard ? 2 : 1].Value;
            if (string.IsNullOrWhiteSpace(cmd.Id)) return false;
            cmd.Action = t[standard ? 1 : 2].Value.ToLowerInvariant();
            int i = 3;
            switch (cmd.Action)
            {
                case "z":
                    if (!standard || t.Count != 4 || t[3].IsFullyQuoted) return false;
                    cmd.ResetZ = t[3].Value.Equals("reset", StringComparison.OrdinalIgnoreCase);
                    return cmd.ResetZ || PictureNumber(t[3].Value, out cmd.Value);
                case "shakex": case "shakey": case "shakerandom":
                    for (var j = 3; j < t.Count; j++) if (t[j].IsFullyQuoted) return false;
                    return TryShake(t.ConvertAll(token => token.Value).ToArray(), 3, out cmd.Shake);
                case "show": case "showd":
                    if (i < t.Count && t[i].Value.StartsWith("[", StringComparison.Ordinal))
                    {
                        var pair = t[i++].Value;
                        if (!pair.EndsWith("]", StringComparison.Ordinal)) return false;
                        var xy = pair.Substring(1, pair.Length - 2).Split(',');
                        if (xy.Length != 2 || !PictureNumber(xy[0], out cmd.X) || !PictureNumber(xy[1], out cmd.Y)) return false;
                        cmd.Positioned = true;
                    }
                    break;
                case "hide": case "hided": break;
                case "move":
                case "offset":
                    if (t.Count < 5 || !PictureNumber(t[i++].Value, out cmd.X) || !PictureNumber(t[i++].Value, out cmd.Y)) return false;
                    break;
                case "hl": case "alpha": case "scale":
                    if (t.Count < 4 || !PictureNumber(t[i++].Value, out cmd.Value) ||
                        (cmd.Action != "scale" && (cmd.Value < 0 || !IsUnitValue(t[i - 1].Value)))) return false;
                    break;
                default: return false;
            }
            if (cmd.Action == "showd" || cmd.Action == "hided") return i == t.Count;
            cmd.Seconds = cmd.Action == "alpha" || cmd.Action == "hl" || cmd.Action == "offset" ? 0 : 0.5f;
            return i == t.Count || (i + 1 == t.Count && PictureNumber(t[i].Value, out cmd.Seconds) && cmd.Seconds >= 0);
        }

        // Only the third operand can be a list. Scan it before tokenization so
        // "+" inside a quoted ID, a signed coordinate and dialogue stay literal.
        private static bool ExpandTargetList(PreprocessContext ctx, string line, int sourceLine, List<string> output)
        {
            if (line.IndexOf('+') < 0 || (!StartsWithKeyword(line, "spr") && !StartsWithKeyword(line, "pic"))) return false;
            var picture = StartsWithKeyword(line, "pic");
            var i = 3;
            while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
            var start = i;
            while (i < line.Length && !char.IsWhiteSpace(line[i])) i++;
            var op = line.Substring(start, i - start).ToLowerInvariant();
            if (picture ? !IsPictureListVerb(op) : !KnownSprVerbs.Contains(op) || op == "layout" || op == "autolayout") return false;
            while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
            var prefix = line.Substring(0, i);
            var parts = new List<string>();
            start = i;
            var quote = '\0';
            for (; i < line.Length; i++)
            {
                var ch = line[i];
                if (quote != '\0')
                {
                    if (ch == '\\' && i + 1 < line.Length) i++;
                    else if (ch == quote) quote = '\0';
                }
                else if (ch == '"' || ch == '`') quote = ch;
                else if (char.IsWhiteSpace(ch)) break;
                else if (ch == '+')
                {
                    parts.Add(line.Substring(start, i - start));
                    start = i + 1;
                }
            }
            if (parts.Count == 0) return false;
            parts.Add(line.Substring(start, i - start));
            var tail = line.Substring(i);
            var list = string.Join("+", parts);
            bool Reject()
            {
                if (output == null) return false;
                ctx.AddDiagnostic(sourceLine, "Error", "InvalidTargetList",
                    "Invalid, missing or repeated target or invalid shared arguments. Quote a literal ID containing '+'.");
                return true;
            }
            if (output != null && (picture ? ctx.Pictures.Contains(list) : ctx.KnownSprIds.ContainsKey(list)))
                ctx.AddDiagnostic(sourceLine, "Warning", "LiteralPlusId", $"Multiple targets. Use \"{list}\" for a single ID.");
            var seen = new HashSet<string>(picture ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
            var commands = new List<string>();
            bool? bindsSlot = null;
            foreach (var part in parts)
            {
                if (!TryTokenizeRespectingQuotes(part, out var words, out var open) || open || words.Count == 0) return Reject();
                var first = words[0];
                var at = first.IsFullyQuoted ? first.QuoteEnd : part.IndexOf('@');
                if (at < 0) at = part.Length;
                var bound = at < part.Length;
                var id = first.IsFullyQuoted ? first.Value : part.Substring(0, at);
                if (id.Trim().Length == 0 || !seen.Add(id) ||
                    (!first.IsFullyQuoted && (part.Contains("\"") || part.Contains("`"))) ||
                    (bound && (picture || part[at] != '@' || !ScenarioVocabulary.CanonicalSlots.Contains(part.Substring(at + 1).ToLowerInvariant()))))
                    return Reject();
                var single = prefix + part + tail;
                if (!TryTokenizeRespectingQuotes(single, out var args, out open) || open) return Reject();
                if (picture)
                {
                    if (!ctx.Pictures.Contains(id) || ctx.DuplicatePictures.Contains(id) || !TryPicture(args, true, out _)) return Reject();
                }
                else
                {
                    if (IsSpriteGroupName(id) || !ctx.KnownSprIds.ContainsKey(id) ||
                        (ctx.CharProfiles.TryGetValue(id, out var profile) && !profile.HasSprite)) return Reject();
                    // A shared number cannot be a speed for one actor and X for another.
                    if ((op == "move" || op == "movex") && bindsSlot.HasValue && bindsSlot.Value != bound) return Reject();
                    bindsSlot = bound;
                    if (bound && op == "move" && TrySlotMove(single, out _))
                    {
                        commands.Add(single);
                        continue;
                    }
                    if (bound)
                    {
                        var lowered = single;
                        ExpandSpriteSlot(args, ref lowered);
                        if (lowered == single) return Reject();
                        single = lowered;
                    }
                    if (!ValidSharedSpriteArgs(op, args)) return Reject();
                }
                commands.Add(single);
            }
            // A null output probes a move list without expansion, state changes or diagnostics.
            if (output == null) return commands.TrueForAll(cmd => TrySlotMove(cmd, out _));
            // Do not touch stage state until every member of the record passed.
            foreach (var command in commands) output.Add(ProcessCommandLine(ctx, command, sourceLine));
            return true;
        }

        private static bool IsPictureListVerb(string op)
        {
            switch (op)
            {
                case "show": case "showd": case "hide": case "hided": case "move": case "offset":
                case "z": case "hl": case "alpha": case "scale": case "shakex": case "shakey": case "shakerandom": return true;
                default: return false;
            }
        }

        private static bool ValidSharedSpriteArgs(string op, List<Token> args)
        {
            int n = args.Count - 3;
            string Arg(int j) => j < n ? args[j + 3].Value : null;
            bool Number(int j) => j < n && !args[j + 3].IsFullyQuoted && PictureNumber(Arg(j), out _);
            bool Position() => Number(0) || (n > 0 && !args[3].IsFullyQuoted && ScenarioVocabulary.CanonicalSlots.Contains(Arg(0).ToLowerInvariant()));
            bool Timing(int j) => n == j || (n == j + 1 && !args[j + 3].IsFullyQuoted && TryReadMoveTiming(Arg(j), out _, out _));
            bool AxisTiming(int j) => Timing(j) ||
                (n == j + 2 && !args[j + 3].IsFullyQuoted && Arg(j) == "speed" && Number(j + 1));
            switch (op)
            {
                case "show": case "showd": case "al": case "ar": return n == 0 || (n == 1 && Position());
                case "move": return Position() && Timing(1);
                case "movex": return Number(0) ? AxisTiming(1) : Position() && Timing(1);
                case "movey": return Number(0) && AxisTiming(1);
                case "offset": return Number(0) && Number(1) && (n == 2 || n == 3 && Number(2) && PictureNumber(Arg(2), out var time) && time >= 0);
                case "movexy": return Number(0) && Number(1) && AxisTiming(2);
                case "slot": case "pos": return n == 1 && Position();
                case "x": case "y": return n == 1 && Number(0);
                case "z": return n == 1 && (Number(0) || !args[3].IsFullyQuoted && args[3].Value.Equals("reset", StringComparison.OrdinalIgnoreCase));
                case "hl": case "alpha": case "scale":
                    return Number(0) && PictureNumber(Arg(0), out var value) && (op == "scale" || (value >= 0 && IsUnitValue(Arg(0)))) &&
                        (n == 1 || (n == 2 && Number(1) && PictureNumber(Arg(1), out var seconds) && seconds >= 0));
                case "emo": case "state": case "skin": case "filter": return n == 1 && !string.IsNullOrWhiteSpace(Arg(0));
                case "shakerandom": return TryShake(args.ConvertAll(t => t.Value).ToArray(), 3, out _);
                case "shakex": case "shakey": return n == 3 && Number(0) && Number(1) && Number(2);
                default: return n == 0 && op != "spine" && op != "trackclear";
            }
        }

        // Only the adjacent @ form carries the new row and scale semantics.
        // Keep that spelling in ExpandedLines, including the ID's original quoting.
        public static bool TrySlotMove(string line, out string[] operands)
        {
            operands = null;
            if (string.IsNullOrEmpty(line) || line.IndexOf('@') < 0 || !StartsWithKeyword(line, "spr") ||
                !TryTokenizeRespectingQuotes(line, out var words, out var open) || open || words.Count < 3 ||
                words[1].IsFullyQuoted || !words[1].Value.Equals("move", StringComparison.OrdinalIgnoreCase)) return false;
            var target = words[2];
            int at = target.IsFullyQuoted ? target.QuoteEnd : line.IndexOf('@', target.Start);
            if (at <= target.Start || at >= line.Length || line[at] != '@') return false;
            var id = target.IsFullyQuoted ? target.Value : line.Substring(target.Start, at - target.Start);
            if (id.Trim().Length == 0 || (!target.IsFullyQuoted &&
                (id.IndexOfAny(new[] { '+', '"', '\x60' }) >= 0 || at >= target.Start + target.Value.Length))) return false;
            var tail = line.Substring(at + 1).Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (tail.Length < 1 || tail.Length > 3 || char.IsWhiteSpace(line[at + 1]) ||
                !ScenarioVocabulary.CanonicalSlots.Contains(tail[0].ToLowerInvariant()) ||
                (tail.Length == 3 && tail[2] != "keep")) return false;
            var seconds = tail.Length > 1 ? tail[1] : "0.6";
            if (!PictureNumber(seconds, out var value) || value < 0) return false;
            operands = tail.Length == 3
                ? new[] { "spr", "move", id, tail[0], seconds + "s", "keep" }
                : new[] { "spr", "move", id, tail[0], seconds + "s" };
            return true;
        }

        // Lower the slot once so playback, jumping and offline rendering share
        // the existing positional command. A quoted "a@f1" is one literal ID.
        private static void ExpandSpriteSlot(List<Token> args, ref string line)
        {
            if (args.Count < 3 || args[1].IsFullyQuoted) return;
            var verb = args[1].Value.ToLowerInvariant();
            var moving = verb == "move" || verb == "movex";
            if (!moving && verb != "show" && verb != "showd" && verb != "al" && verb != "ar" &&
                verb != "pos" && verb != "slot") return;
            var target = args[2];
            var token = target.Value;
            if (target.IsFullyQuoted)
            {
                if (target.QuoteEnd >= line.Length || line[target.QuoteEnd] != '@' ||
                    args.Count < 4 || args[3].IsFullyQuoted || !args[3].Value.StartsWith("@", StringComparison.Ordinal)) return;
                token += args[3].Value;
            }
            var at = token.LastIndexOf('@');
            if (at < 1 || (!target.IsFullyQuoted && (token.IndexOf('+') >= 0 || token.IndexOf('@') != at))) return;
            var slot = token.Substring(at + 1).ToLowerInvariant();
            if (!ScenarioVocabulary.CanonicalSlots.Contains(slot)) return;
            var end = target.IsFullyQuoted ? 4 : 3;
            if (args.Count != end && (!moving || args.Count != end + 1 || args[end].IsFullyQuoted ||
                !TryReadMoveTiming(args[end].Value, out _, out _))) return;
            target.Value = token.Substring(0, at);
            args[2] = target;
            var position = new Token { Value = slot };
            if (target.IsFullyQuoted) args[3] = position;
            else args.Insert(3, position);
            // Keep the quoted identifier exactly as written, including escapes and literal backticks.
            var prefix = target.IsFullyQuoted ? line.Substring(0, target.QuoteEnd) :
                "spr " + args[1].Value + " " + target.Value;
            line = prefix + " " + slot + (args.Count == 5 ? " " + args[4].Value : "");
        }

        private static string ProcessCommandLine(PreprocessContext ctx, string line, int sourceLine)
        {
            if (string.IsNullOrEmpty(line)) return line;

            if (!TryTokenizeRespectingQuotes(line, out var parsedTokens, out var unclosed) || parsedTokens.Count == 0)
            {
                return line;
            }

            var cmd = parsedTokens[0].Value.ToLowerInvariant();
            if (ScenarioAdvanceRules.IsScriptSwitch(line))
            {
                if (!ScenarioAdvanceRules.TrySwitchPath(line, out _))
                    ctx.AddDiagnostic(sourceLine, "Error", "InvalidScriptSwitch", "Expected one relative script path under 0Txt. Quote paths containing spaces.");
                return line;
            }
            if (cmd == "spr" && TrySlotMove(line, out var move) && !IsSpriteGroupOperand(ctx, move[2]))
            {
                if (!ctx.KnownSprIds.TryGetValue(move[2], out var canonical) || canonical == move[2]) return line;
                var target = parsedTokens[2];
                var end = target.IsFullyQuoted ? target.QuoteEnd : target.Start + move[2].Length;
                var spelling = target.IsFullyQuoted
                    ? "\"" + canonical.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"" : canonical;
                return line.Substring(0, target.Start) + spelling + line.Substring(end);
            }
            if (cmd == "spr" && !unclosed) ExpandSpriteSlot(parsedTokens, ref line);
            if (cmd == "pic" && parsedTokens.Count > 1)
            {
                var first = parsedTokens[1];
                var actor = !first.IsFullyQuoted && KnownSprVerbs.Contains(first.Value);
                var standard = TryPicture(parsedTokens, true, out var picture);
                if (!unclosed && (standard || TryPicture(parsedTokens, false, out picture)) &&
                    ctx.Pictures.Contains(picture.Id) && !ctx.DuplicatePictures.Contains(picture.Id))
                {
                    if (!standard && actor && ctx.KnownSprIds.ContainsKey("pic") && first.Value.Equals("state", StringComparison.OrdinalIgnoreCase))
                    {
                        ctx.AddDiagnostic(sourceLine, "Error", "AmbiguousPicture", "Use pic <action> state for the picture or spr state pic <expression> for the character.");
                        return string.Empty;
                    }
                    return line;
                }
                if (!standard && actor && (!ctx.Pictures.Contains(first.Value) || ctx.KnownSprIds.ContainsKey("pic")))
                    return ProcessCommandLine(ctx, "s " + parsedTokens[0].Value + line.Substring(parsedTokens[0].Value.Length), sourceLine);
                ctx.AddDiagnostic(sourceLine, "Error", "InvalidPicture", "Unknown picture ID or invalid picture arguments.");
                return string.Empty;
            }

            var tokens = new string[parsedTokens.Count];
            for (var t = 0; t < parsedTokens.Count; t++)
            {
                tokens[t] = parsedTokens[t].IsFullyQuoted
                    ? "`" + SanitizeBackticks(parsedTokens[t].Value) + "`"
                    : parsedTokens[t].Value;
            }

            int verbIndex = cmd == "spr" ? 1 : cmd == "s" ? 2 : !BuiltInCommandKeywords.Contains(cmd) && ctx.KnownSprIds.ContainsKey(parsedTokens[0].Value) ? 1 : -1;
            if (verbIndex >= 0 && verbIndex < parsedTokens.Count)
            {
                var verb = parsedTokens[verbIndex].Value.ToLowerInvariant();
                if (verb == "shakerandom" && !TryShake(tokens, cmd == "s" || cmd == "spr" ? 3 : 2, out _))
                {
                    ctx.AddDiagnostic(sourceLine, "Error", "InvalidShake", "Expected nonnegative strength, optional nonnegative seconds and positive integer frequency.");
                    return string.Empty;
                }
                if (verb == "spine" || verb == "trackclear")
                {
                    int offset = cmd == "s" || cmd == "spr" ? 3 : 2;
                    var args = AnimationTokens(line);
                    if (args.Length <= offset || string.IsNullOrWhiteSpace(args[offset]) ||
                        (verb == "spine" ? !AnimationOptions(args, offset + 1, false, out _, out _) :
                        args.Length != offset + 1 || !(args[offset].Equals("all", StringComparison.OrdinalIgnoreCase) ||
                        args[offset].StartsWith("track=", StringComparison.OrdinalIgnoreCase) && TryAnimationTrack(args[offset], out _))))
                    {
                        ctx.AddDiagnostic(sourceLine, "Error", "InvalidSpineTrack", "Expected an animation with loop/once and track=N, or trackclear track=N/all.");
                        return string.Empty;
                    }
                }
            }
            switch (cmd)
            {
                case "label":
                    return NormalizeSingleArgBacktickCommand(line, "label", sourceLine, ctx);
                case "banner":
                    return NormalizeSingleArgBacktickCommand(line, "banner", sourceLine, ctx);
                case "banner2":
                    return NormalizeBanner2Command(line, sourceLine, ctx);
                case "nextepisode":
                    return NormalizeNextEpisodeCommand(ctx, line, sourceLine);
                case "end":
                    return NormalizeEndCommand(line, sourceLine, ctx);
                case "button":
                    return NormalizeButtonCommand(line, false, sourceLine, ctx);
                case "buttons":
                    return NormalizeButtonCommand(line, true, sourceLine, ctx);
                case "st":
                case "stm":
                case "str":
                    return NormalizeSubtitleCommandLine(line, sourceLine, ctx);
                case "spr":
                    if (tokens.Length >= 3 && !ValidatePortraitTween(ctx, tokens, 1, sourceLine)) return string.Empty;
                    return tokens.Length >= 2 ? ProcessSprCommand(ctx, line, tokens) : line;
                case "s":
                    if (tokens.Length >= 3 && !ValidatePortraitTween(ctx, tokens, 2, sourceLine)) return string.Empty;
                    return tokens.Length >= 2 ? ProcessSCommand(ctx, line, tokens) : line;
                case "text" when tokens.Length >= 2 && tokens[1].Equals("bgAlpha", StringComparison.OrdinalIgnoreCase):
                    return ValidateVisualProperty(ctx, tokens, 2, sourceLine) ? line : string.Empty;
                case "bg":
                    if (tokens.Length >= 3 && IsImageProperty(tokens[1]) &&
                        !ValidateVisualProperty(ctx, tokens, 2, sourceLine)) return string.Empty;
                    if (!ValidateImageOffset(ctx, tokens, sourceLine, false)) return string.Empty;
                    return tokens.Length >= 2 ? ProcessBgCommand(ctx, line, tokens) : line;
                case "spinebg":
                    return tokens.Length >= 2 ? ProcessSpineBgTokens(ctx, line, tokens, 1) : line;
                case "cover":
                    if (tokens.Length >= 4 && IsImageProperty(tokens[1]) &&
                        !ValidateVisualProperty(ctx, tokens, 3, sourceLine)) return string.Empty;
                    if (!ValidateImageOffset(ctx, tokens, sourceLine, true)) return string.Empty;
                    return tokens.Length >= 2 ? ProcessCoverCommand(ctx, line, tokens, parsedTokens) : line;
                case "bgm":
                    return tokens.Length >= 2 ? ProcessBgmCommand(ctx, line, tokens, sourceLine) : line;
                case "se":
                    if (tokens.Length >= 4 && (tokens[1].Equals("v", StringComparison.OrdinalIgnoreCase) ||
                        tokens[1].Equals("vol", StringComparison.OrdinalIgnoreCase)) &&
                        !TryReadTween(tokens, true, out _, out _))
                    {
                        ctx.AddDiagnostic(sourceLine, "Warning", "InvalidSeVolume", "Expected volume 0..1 and optional non-negative seconds.", "se");
                        return string.Empty;
                    }
                    return tokens.Length >= 2 ? ProcessSeCommand(ctx, line, tokens, sourceLine) : line;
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
                        TrackSpriteVisibility(ctx, parsedTokens[1].Value, targetId, tokens, 2);
                        if (hasCanonical && !string.Equals(rawHead, canonicalSprId, StringComparison.Ordinal))
                        {
                            return ReplaceTokenIfChanged(line, tokens, 0, canonicalSprId);
                        }
                    }
                    return line;
            }
        }

        private static string NormalizeSingleArgBacktickCommand(string line, string keyword, int sourceLine, PreprocessContext ctx)
        {
            TryTokenizeRespectingQuotes(line, out var tokens, out var hasUnclosedQuote);
            if (hasUnclosedQuote)
            {
                ctx.AddDiagnostic(sourceLine, "Warning", "UnclosedQuote", "Unclosed quote in '" + keyword + "' command.", keyword);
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

        private static string NormalizeBanner2Command(string line, int sourceLine, PreprocessContext ctx)
        {
            TryTokenizeRespectingQuotes(line, out var tokens, out var hasUnclosedQuote);
            if (hasUnclosedQuote)
            {
                ctx.AddDiagnostic(sourceLine, "Warning", "UnclosedQuote", "Unclosed quote in 'banner2' command.", "banner2");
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
                ctx.AddDiagnostic(sourceLine, "Warning", "UnclosedQuote", "Unclosed quote in 'nextepisode' command.", "nextepisode");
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
                return string.IsNullOrEmpty(bgId) ? line : "nextepisode `` bg=" + FormatNextEpisodeBgArg(bgId);
            }

            var sb = new StringBuilder("nextepisode `");
            sb.Append(SanitizeBackticks(positional[0].Value)).Append('`');
            if (positional.Count >= 2)
            {
                sb.Append(" `").Append(SanitizeBackticks(positional[1].Value)).Append('`');
            }

            if (!string.IsNullOrEmpty(bgId))
            {
                sb.Append(" bg=").Append(FormatNextEpisodeBgArg(bgId));
            }

            return sb.ToString();
        }

        private static string FormatNextEpisodeBgArg(string bgId)
        {
            if (string.IsNullOrEmpty(bgId)) return string.Empty;
            if (bgId.IndexOfAny(WhitespaceSeparators) < 0 && bgId.IndexOf('"') < 0)
            {
                return bgId;
            }
            return "\"" + bgId.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        private static bool IsEndOptionFlag(string token)
        {
            return token.Equals("keepbgm", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("mute", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("official", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("extended", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("slow", StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeEndCommand(string line, int sourceLine, PreprocessContext ctx)
        {
            TryTokenizeRespectingQuotes(line, out var tokens, out var hasUnclosedQuote);
            if (hasUnclosedQuote)
            {
                ctx.AddDiagnostic(sourceLine, "Warning", "UnclosedQuote", "Unclosed quote in 'end' command.", "end");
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

        private static string NormalizeButtonCommand(string line, bool isTimedButtonS, int sourceLine, PreprocessContext ctx)
        {
            var cmdName = isTimedButtonS ? "buttonS" : "button";
            TryTokenizeRespectingQuotes(line, out var tokens, out var hasUnclosedQuote);
            if (hasUnclosedQuote)
            {
                ctx.AddDiagnostic(sourceLine, "Warning", "UnclosedQuote", "Unclosed quote in '" + cmdName + "' command.", cmdName);
            }

            var pairStart = isTimedButtonS ? 2 : 1;
            if (isTimedButtonS)
            {
                if (tokens.Count < 2 || !int.TryParse(tokens[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                {
                    ctx.AddDiagnostic(sourceLine, "Warning", "MissingButtonAutoIndex", "Malformed 'buttonS' command (expected auto-select index).", cmdName);
                    return line;
                }
            }

            var argCount = tokens.Count - pairStart;
            if (argCount <= 0 || argCount % 2 != 0)
            {
                ctx.AddDiagnostic(sourceLine, "Warning", "InvalidButtonPairs", "Malformed '" + cmdName + "' command (expected pairs of option and target).", cmdName);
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

        // Match the command header only. Brackets inside quoted dialogue belong to rich text.
        public static bool TrySubtitlePosition(string line, out bool paired, out float x, out float y)
        {
            paired = false;
            x = y = 0;
            if (line.IndexOfAny(new[] { '[', ']' }) < 0) return true;
            TryTokenizeRespectingQuotes(line, out var tokens, out var unclosed);
            if (!tokens.Exists(token => !token.IsFullyQuoted &&
                (token.Value.Contains("[") || token.Value.Contains("]")))) return true;
            if (unclosed || tokens.Count < 3 || tokens[1].IsFullyQuoted) return false;
            // Tokenization unescapes even embedded quotes, e.g. [1,"2"]. Check the raw prefix too.
            var start = line.IndexOf('[');
            var end = line.IndexOf(']');
            if (start < 0 || end < start || line.Substring(0, end).IndexOfAny(new[] { '"', (char)96 }) >= 0 ||
                char.IsWhiteSpace(line[start + 1]) || char.IsWhiteSpace(line[end - 1]) ||
                (end + 1 < line.Length && !char.IsWhiteSpace(line[end + 1]))) return false;
            var head = tokens[1].Value;
            var index = 2;
            while (!head.EndsWith("]", StringComparison.Ordinal) && index < tokens.Count &&
                !tokens[index].IsFullyQuoted && index < 4) head += " " + tokens[index++].Value;
            if (!head.StartsWith("[", StringComparison.Ordinal) || !head.EndsWith("]", StringComparison.Ordinal)) return false;
            var coords = head.Substring(1, head.Length - 2).Split(',');
            if (coords.Length != 2 ||
                !float.TryParse(coords[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x) ||
                !float.TryParse(coords[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y) ||
                float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(y) || float.IsInfinity(y)) return false;
            var body = false;
            var sized = false;
            for (; index < tokens.Count; index++)
            {
                var token = tokens[index];
                if (token.IsFullyQuoted)
                {
                    if (body) return false;
                    body = true;
                    continue;
                }
                var arg = token.Value.ToLowerInvariant();
                if (arg.Contains("[") || arg.Contains("]") || arg.StartsWith("x=") || arg.StartsWith("y=") ||
                    arg.StartsWith("anchor=") || float.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) return false;
                if (arg.StartsWith("size="))
                {
                    if (sized || !int.TryParse(arg.Substring(5), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size)
                        || size < 0 || size > 256) return false;
                    sized = true;
                }
            }
            paired = body;
            return body;
        }

        private static string NormalizeSubtitleCommandLine(string line, int sourceLine, PreprocessContext ctx)
        {
            TryTokenizeRespectingQuotes(line, out var tokens, out var hasUnclosedQuote);
            if (hasUnclosedQuote)
            {
                ctx.AddDiagnostic(sourceLine, "Warning", "UnclosedQuote", "Unclosed quote in subtitle command.", "subtitle");
            }

            if (!TrySubtitlePosition(line, out _, out _, out _))
            {
                ctx.AddDiagnostic(sourceLine, "Error", "InvalidSubtitlePosition",
                    "Expected one [x,y] immediately after st/str/stm, size=0..256 and no legacy coordinates.", "subtitle");
                return string.Empty;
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

        private static bool ValidatePortraitTween(PreprocessContext ctx, string[] tokens, int index, int sourceLine)
        {
            var verb = tokens[index].ToLowerInvariant();
            if (verb == "offset")
            {
                if (TryReadOffset(tokens, 3, out _, out _, out _)) return true;
                ctx.AddDiagnostic(sourceLine, "Warning", "InvalidPortraitMove", "Expected offset dx dy [seconds].", verb);
                return false;
            }
            if (verb != "hl" && verb != "alpha" && verb != "scale") return true;
            if (TryReadTween(tokens, verb != "scale", out _, out _)) return true;
            ctx.AddDiagnostic(sourceLine, "Warning", "InvalidPortraitTween",
                "Expected a finite scale or brightness/opacity 0..1 and optional non-negative seconds.", verb);
            return false;
        }

        public static bool TryReadTween(string[] args, bool unitRange, out float value, out float seconds)
        {
            value = seconds = 0;
            return (args.Length == 4 || args.Length == 5) &&
                float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                !float.IsNaN(value) && !float.IsInfinity(value) && (!unitRange || IsUnitValue(args[3])) &&
                (args.Length == 4 || (float.TryParse(args[4], NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) &&
                    seconds >= 0 && !float.IsInfinity(seconds)));
        }

        private static string ProcessSprCommand(PreprocessContext ctx, string line, string[] tokens)
        {
            var action = UnwrapBackticks(tokens[1]);
            if (action.Equals("layout", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("autolayout", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length > 2 && action.Equals("autolayout", StringComparison.OrdinalIgnoreCase))
                    ctx.Stage.SetLayout(UnwrapBackticks(tokens[2]));
                return line;
            }

            if (tokens.Length < 3) return line;

            var targetArg = UnwrapBackticks(tokens[2]);
            if ((action.Equals("hide", StringComparison.OrdinalIgnoreCase) ||
                 action.Equals("hideD", StringComparison.OrdinalIgnoreCase)) &&
                IsSpriteGroupOperand(ctx, targetArg))
            {
                ctx.Stage.HideGroup(targetArg);
                return line;
            }

            if (KnownSprVerbs.Contains(action))
            {
                var hasCanonical = ctx.KnownSprIds.TryGetValue(targetArg, out var canonicalId);
                var targetId = hasCanonical ? canonicalId : targetArg;
                TrackSpriteVisibility(ctx, action, targetId, PlaybackAxisOperands(tokens), 3);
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
                if (tokens.Length > 2 && second.Equals("autolayout", StringComparison.OrdinalIgnoreCase))
                    ctx.Stage.SetLayout(UnwrapBackticks(tokens[2]));
                return line;
            }

            if (tokens.Length < 3) return line;

            var third = UnwrapBackticks(tokens[2]);
            if ((second.Equals("hide", StringComparison.OrdinalIgnoreCase) ||
                 second.Equals("hideD", StringComparison.OrdinalIgnoreCase)) &&
                !ctx.KnownSprIds.ContainsKey(second) && IsSpriteGroupOperand(ctx, third))
            {
                ctx.Stage.HideGroup(third);
                return line;
            }

            if (KnownSprVerbs.Contains(third))
            {
                var hasCanonical = ctx.KnownSprIds.TryGetValue(second, out var canonicalId);
                var targetId = hasCanonical ? canonicalId : second;
                TrackSpriteVisibility(ctx, third, targetId, tokens, 3);
                if (hasCanonical)
                {
                    return ReplaceTokenIfChanged(line, tokens, 1, FormatPreloadPathArg(canonicalId));
                }
            }

            return line;
        }

        private static bool IsSpriteGroupOperand(PreprocessContext ctx, string id) =>
            !string.IsNullOrEmpty(id) && !ctx.KnownSprIds.ContainsKey(id) && IsSpriteGroupName(id);

        private static bool IsSpriteGroupName(string id)
        {
            return id.Equals("all", StringComparison.OrdinalIgnoreCase) ||
                   id.Equals("#all", StringComparison.OrdinalIgnoreCase) ||
                   id.Equals("front", StringComparison.OrdinalIgnoreCase) ||
                   id.Equals("all_front", StringComparison.OrdinalIgnoreCase) ||
                   id.Equals("back", StringComparison.OrdinalIgnoreCase) ||
                   id.Equals("all_back", StringComparison.OrdinalIgnoreCase);
        }

        private static void TrackSpriteVisibility(PreprocessContext ctx, string verb, string id, string[] tokens, int start)
        {
            var slot = tokens.Length > start ? UnwrapBackticks(tokens[start]) : null;
            if (verb.Equals("offset", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsSpriteGroupOperand(ctx, id) && TryReadOffset(tokens, start, out var dx, out var dy, out _))
                    ctx.Stage.OffsetSprite(id, dx, dy);
                return;
            }
            if (verb.Equals("movexy", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsSpriteGroupOperand(ctx, id) && TryReadMoveXY(tokens, start, out _, out var y, out _, out _))
                    ctx.Stage.MoveSprite(id, slot, y);
                return;
            }
            if (string.IsNullOrEmpty(verb) || string.IsNullOrEmpty(id)) return;

            if (verb.Equals("show", StringComparison.OrdinalIgnoreCase) ||
                verb.Equals("showD", StringComparison.OrdinalIgnoreCase) ||
                verb.Equals("al", StringComparison.OrdinalIgnoreCase) ||
                verb.Equals("ar", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsSpriteGroupOperand(ctx, id))
                {
                    var slide = verb.Equals("al", StringComparison.OrdinalIgnoreCase) || verb.Equals("ar", StringComparison.OrdinalIgnoreCase);
                    ctx.Stage.ShowSprite(id, slot, slide: slide);
                    if (slide) ctx.Stage.RememberMotion(id, slot);
                }
            }
            else if (verb.Equals("slot", StringComparison.OrdinalIgnoreCase) && slot != null && !IsSpriteGroupOperand(ctx, id))
            {
                ctx.Stage.ShowSprite(id, slot, preset: true);
            }
            else if (verb.Equals("move", StringComparison.OrdinalIgnoreCase) ||
                     verb.Equals("movex", StringComparison.OrdinalIgnoreCase) ||
                     verb.Equals("pos", StringComparison.OrdinalIgnoreCase) ||
                     verb.Equals("x", StringComparison.OrdinalIgnoreCase))
            {
                if (slot != null && !IsSpriteGroupOperand(ctx, id))
                {
                    var moving = verb.Equals("move", StringComparison.OrdinalIgnoreCase) || verb.Equals("movex", StringComparison.OrdinalIgnoreCase);
                    if (moving && !TryReadMoveX(tokens, start, out _, out _)) return;
                    ctx.Stage.MoveSprite(id, slot, verb.Equals("pos", StringComparison.OrdinalIgnoreCase) ? 0f : (float?)null);
                    if (moving)
                        ctx.Stage.RememberMotion(id, slot);
                }
            }
            else if (IsDisappearingSpriteVerb(verb, slot))
            {
                if (IsSpriteGroupOperand(ctx, id))
                {
                    ctx.Stage.HideGroup(id);
                }
                else
                {
                    ctx.Stage.Hide(id);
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

        public static bool IsImageProperty(string action) =>
            action.Equals("alpha", StringComparison.OrdinalIgnoreCase) || action.Equals("hl", StringComparison.OrdinalIgnoreCase);

        private static bool IsUnitValue(string token) =>
            double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
            value >= 0 && value <= 1;

        private static bool ValidateImageOffset(PreprocessContext ctx, string[] tokens, int sourceLine, bool cover)
        {
            if (tokens.Length < 4 || !tokens[1].Equals("offset", StringComparison.OrdinalIgnoreCase)) return true;
            var named = cover && !PictureNumber(tokens[2], out _);
            if ((!named || !PictureNumber(UnwrapBackticks(tokens[2]), out _)) &&
                TryReadOffset(tokens, named ? 3 : 2, out _, out _, out _)) return true;
            ctx.AddDiagnostic(sourceLine, "Error", "InvalidImageOffset",
                "Expected offset dx dy [seconds] with an optional non-numeric cover ID.");
            return false;
        }

        private static bool ValidateVisualProperty(PreprocessContext ctx, string[] tokens, int index, int sourceLine)
        {
            if (tokens.Length <= index || (index == 3 && string.IsNullOrWhiteSpace(UnwrapBackticks(tokens[2]))) ||
                tokens.Length > index + 2 || !IsUnitValue(tokens[index]) ||
                (tokens.Length == index + 2 && !TryReadTransitionSeconds(tokens[index + 1], out _)))
            {
                ctx.AddDiagnostic(sourceLine, "Error", tokens[1].Equals("hl", StringComparison.OrdinalIgnoreCase) ? "InvalidImageBrightness" : "InvalidImageAlpha",
                    "Expected a valid target, value 0..1 and non-negative seconds.");
                return false;
            }
            return true;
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

            // Quoted names and bare verbs still select the literal asset.
            if (IsImageProperty(tokens[1]) && tokens.Length >= 3)
                return "bg " + action.ToLowerInvariant() + " " + string.Join(" ", tokens, 2, tokens.Length - 2);

            // "bg reveal [seconds]" was a valid shorthand for a resource named reveal.
            // A numeric reveal target must be quoted to distinguish it from those seconds.
            var reveal = action.Equals("reveal", StringComparison.OrdinalIgnoreCase);
            if (reveal && tokens.Length == 3 &&
                !double.TryParse(tokens[2], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                var id = EnsureImplicitBg(ctx, UnwrapBackticks(tokens[2]));
                return "bg reveal " + FormatPreloadPathArg(id);
            }
            if (reveal || !KnownBgVerbs.Contains(action) ||
                (action.Equals("offset", StringComparison.OrdinalIgnoreCase) && (tokens.Length < 4 || tokens[1] != action)))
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

        private static bool IsZeroCoverSet(string line, List<Token> words)
        {
            if (words.Count != 4 || words[0].Value != "cover" || words[1].Value != "set" ||
                string.IsNullOrWhiteSpace(words[2].Value)) return false;

            // Token values lose embedded quotes. Only the entire ID may be quoted.
            var duration = words[3].Start;
            var plainEnd = words[2].IsFullyQuoted ? words[2].Start : duration;
            if (line.IndexOf('"', 0, plainEnd) >= 0 || line.IndexOf('`', 0, plainEnd) >= 0 ||
                !char.IsWhiteSpace(line[duration - 1])) return false;

            // Match the raw number so underflow (e.g. 1e-80) cannot turn into an explicit zero.
            return Regex.IsMatch(line.Substring(duration), @"\A[+-]?(?:0+(?:\.0*)?|\.0+)(?:[eE][+-]?[0-9]+)?\z");
        }

        private static string ProcessCoverCommand(PreprocessContext ctx, string line, string[] tokens, List<Token> words)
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
                    // Fold only the full source form. Shorthand and existing ASB retain their timed reset.
                    if (IsZeroCoverSet(line, words))
                    {
                        line = line.Substring(0, words[3].Start).TrimEnd();
                        Array.Resize(ref tokens, 3);
                    }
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

            if (IsImageProperty(tokens[1]) && tokens.Length >= 4)
            {
                var id = UnwrapBackticks(tokens[2]);
                if (ctx.KnownCoverIds.TryGetValue(id, out var known)) id = known;
                return "cover " + action.ToLowerInvariant() + " " + FormatPreloadPathArg(id) + " " + string.Join(" ", tokens, 3, tokens.Length - 3);
            }

            if (!KnownCoverVerbs.Contains(action) ||
                (action.Equals("offset", StringComparison.OrdinalIgnoreCase) && (tokens.Length < 4 || tokens[1] != action)))
            {
                tokens[1] = FormatPreloadPathArg(EnsureImplicitCover(ctx, action));
                return "cover set " + string.Join(" ", tokens, 1, tokens.Length - 1);
            }

            return line;
        }

        public static float BgmDownSeconds(string[] tokens) =>
            tokens.Length >= 3 && float.TryParse(tokens[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
                ? Math.Max(0f, seconds) : 0.5f;

        private static string ProcessBgmCommand(PreprocessContext ctx, string line, string[] tokens, int sourceLine)
        {
            var action = UnwrapBackticks(tokens[1]);
            var shorthand = !KnownBgmVerbs.Contains(action);
            var verb = shorthand ? "set" : action.ToLowerInvariant();
            var targetIndex = shorthand ? 1 : 2;
            // Partial quoting (e.g. fu"ll") is stripped from token values. Only the
            // literal lower-case final word may opt an old script into this policy.
            var fullLoop = verb == "loop" && tokens.Length == 4 && tokens[3] == "full";
            if (fullLoop && !HasLiteralFullSuffix(line)) return line;
            var namedLoop = verb == "loop" &&
                (fullLoop || tokens.Length >= 5 ||
                 (tokens.Length == 4 && (tokens[3].Equals("reset", StringComparison.OrdinalIgnoreCase) ||
                                         tokens[3].Equals("off", StringComparison.OrdinalIgnoreCase) ||
                                         tokens[3].Equals("default", StringComparison.OrdinalIgnoreCase))));
            if (tokens.Length <= targetIndex ||
                (verb != "set" && verb != "play" && verb != "crossfade" && !namedLoop))
                return line;

            var target = UnwrapBackticks(tokens[targetIndex]);
            var official = !ctx.KnownBgmIds.ContainsKey(target) && IsNumericBgmId(target);
            string canonicalId;
            if (official)
            {
                if (!int.TryParse(target, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id) ||
                    !ctx.Catalog.TryGetOfficialBgm(id, out var entry))
                {
                    ctx.AddDiagnostic(sourceLine, "Error", "UnknownBgmId", "Unknown official BGM ID '" + target + "'.", target);
                    return string.Empty;
                }

                canonicalId = EnsureImplicitBgm(ctx, OfficialBgmKey.Format(id), entry.Path.Substring(entry.Path.LastIndexOfAny(PathSeparators) + 1));
            }
            else if (namedLoop)
            {
                // A later play may register the implicit track. Keep its key without
                // adding a preload just for the loop setting.
                if (!ctx.KnownBgmIds.TryGetValue(target, out canonicalId) && fullLoop) canonicalId = target;
            }
            else
            {
                canonicalId = EnsureImplicitBgm(ctx, target);
            }

            var formattedId = FormatPreloadPathArg(canonicalId);
            if (shorthand || verb == "play" || official || fullLoop)
            {
                tokens[targetIndex] = formattedId;
                var playbackVerb = verb == "play" ? "set" : verb;
                return "bgm " + playbackVerb + " " + string.Join(" ", tokens, targetIndex, tokens.Length - targetIndex);
            }

            return ReplaceTokenIfChanged(line, tokens, targetIndex, formattedId);
        }

        public static bool HasLiteralFullSuffix(string line)
        {
            var trimmed = line.TrimEnd();
            return trimmed.Length > 4 && char.IsWhiteSpace(trimmed[trimmed.Length - 5]) &&
                   trimmed.EndsWith("full", StringComparison.Ordinal);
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
            var rawAction = tokens[1];
            var action = UnwrapBackticks(rawAction);
            if (!rawAction.StartsWith("`", StringComparison.Ordinal) &&
                action.Equals("load", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length >= 4)
                {
                    RegisterExplicitLoad(ctx, "amb", UnwrapBackticks(tokens[2]));
                }
                return line;
            }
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

        private static string ProcessSeCommand(PreprocessContext ctx, string line, string[] tokens, int sourceLine)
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

            // The old shorthand also accepts an asset literally named "mode".
            if (tokens[1].Equals("mode", StringComparison.OrdinalIgnoreCase) && tokens.Length == 4 &&
                (tokens[3].Equals("loop", StringComparison.OrdinalIgnoreCase) ||
                 tokens[3].Equals("once", StringComparison.OrdinalIgnoreCase)) &&
                !string.IsNullOrWhiteSpace(UnwrapBackticks(tokens[2])))
            {
                var id = UnwrapBackticks(tokens[2]);
                if (ctx.KnownSeIds.TryGetValue(id, out var canonical)) id = canonical;
                return "se mode " + FormatPreloadPathArg(id) + " " + tokens[3].ToLowerInvariant();
            }
            if (tokens[1].Equals("mode", StringComparison.OrdinalIgnoreCase) && tokens.Length >= 3 &&
                !(tokens.Length == 3 && (tokens[2].Equals("loop", StringComparison.OrdinalIgnoreCase) ||
                  tokens[2].Equals("once", StringComparison.OrdinalIgnoreCase))))
            {
                ctx.AddDiagnostic(sourceLine, "Error", "InvalidSeMode", "Expected se mode <id> once|loop. Use se play mode for the sound named mode.", "se");
                return string.Empty;
            }
            if (!KnownSeVerbs.Contains(action) || action.Equals("mode", StringComparison.OrdinalIgnoreCase))
            {
                tokens[1] = FormatPreloadPathArg(EnsureImplicitSe(ctx, action));
                return "se play " + string.Join(" ", tokens, 1, tokens.Length - 1) + (tokens.Length == 2 ? " once" : "");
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

        private static bool HasL2dBgPresetArg(string[] tokens, int startIndex)
        {
            if (tokens == null) return false;
            for (var i = startIndex; i < tokens.Length; i++)
            {
                var tok = UnwrapBackticks(tokens[i]);
                if (tok.Equals("bg", StringComparison.OrdinalIgnoreCase) ||
                    tok.Equals("preset=bg", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static string ProcessL2dCommand(PreprocessContext ctx, string line, string[] tokens)
        {
            var action = UnwrapBackticks(tokens[1]);
            if (action.Equals("show", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("start", StringComparison.OrdinalIgnoreCase))
            {
                if (!HasL2dBgPresetArg(tokens, 3))
                {
                    // Runtime hides all standing sprites when entering foreground L2D.
                    ctx.Stage.HideGroup("all");
                }
                if (tokens.Length >= 3)
                {
                    var canonicalId = EnsureImplicitL2d(ctx, UnwrapBackticks(tokens[2]));
                    return ReplaceTokenIfChanged(line, tokens, 2, FormatPreloadPathArg(canonicalId));
                }
                return line;
            }

            if (!KnownL2dVerbs.Contains(action))
            {
                if (!HasL2dBgPresetArg(tokens, 2))
                {
                    ctx.Stage.HideGroup("all");
                }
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

            if (!AssetPaths.IsExtra(sprAsset) && ctx.Resolver.TryResolveSprite(sprAsset, false, out var resolved) &&
                AssetPaths.IsExtra(resolved)) sprAsset = resolved;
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

            var resolved = ctx.Resolver.ResolveFile(AssetKind.Background, id, out _);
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

            var resolved = ctx.Resolver.ResolveFile(AssetKind.Cover, id, out _);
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

            var resolved = ctx.Resolver.ResolveFile(AssetKind.Bgm, fileName ?? id, out _);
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

            var resolved = ctx.Resolver.ResolveFile(AssetKind.Effect, id, out _);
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

            var resolved = ctx.Resolver.ResolveFile(AssetKind.Voice, voiceSpec, out _);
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

            var resolved = ctx.Resolver.ResolveFile(AssetKind.Ambience, id, out _);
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
            var resolved = ctx.Resolver.ResolveFile(AssetKind.L2d, id, out var found);
            var asset = found && AssetPaths.IsExtra(resolved) ? resolved : id;
            ctx.Result.ImplicitPreloadCommands.Add("load l2d " + FormatPreloadPathArg(id) + " " + FormatPreloadPathArg(asset));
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
            var resolved = ctx.Resolver.ResolveFile(AssetKind.SpineBackground, id, out var found);
            var asset = found && AssetPaths.IsExtra(resolved) ? resolved : id;
            ctx.Result.ImplicitPreloadCommands.Add("load spinebg " + FormatPreloadPathArg(id) + " " + FormatPreloadPathArg(asset));
            return id;
        }

        // Editor-only lint runs after expansion, when even forward sprite declarations are known.
        // Free-form dialogue speakers are valid without a sprite or a character profile.
        private static void CheckCommandReference(PreprocessContext ctx, string line, int sourceLine)
        {
            if (sourceLine == 1) line = line?.TrimStart('﻿');
            if (string.IsNullOrEmpty(line) || line[0] == '=' || line.StartsWith("//", StringComparison.Ordinal)) return;
            if (ScenarioAdvanceRules.IsScriptSwitch(line) || line.Trim().Equals("targets", StringComparison.OrdinalIgnoreCase)) return;
            var head = ScenarioAdvanceRules.Keyword(line);
            var separator = head.IndexOf(';');
            if (separator >= 0) head = head.Substring(0, separator); // e.g. #zmc;move;...
            var sprite = head == "spr" || head == "s";
            if (!sprite && BuiltInCommandKeywords.Contains(head)) return;
            if (!TryTokenizeRespectingQuotes(line, out var tokens, out _) || tokens.Count == 0) return;
            string id;
            if (sprite)
            {
                if (tokens.Count < 3) return;
                var verb = tokens[head == "spr" ? 1 : 2].Value;
                if (!KnownSprVerbs.Contains(verb) || verb.Equals("layout", StringComparison.OrdinalIgnoreCase) ||
                    verb.Equals("autolayout", StringComparison.OrdinalIgnoreCase)) return;
                id = TrySlotMove(line, out var move) ? move[2] : tokens[head == "spr" ? 2 : 1].Value;
                // SprFactory.ReadSpriteOperands accepts "s hide[D] <group>".
                // A loaded "hideD" can still perform the actual back action.
                if (head == "s" && (id.Equals("hide", StringComparison.OrdinalIgnoreCase) ||
                    id.Equals("hideD", StringComparison.OrdinalIgnoreCase)) && IsSpriteGroupName(verb)) return;
            }
            else
            {
                id = tokens[0].Value;
                if (tokens.Count < 2 || !KnownSprVerbs.Contains(tokens[1].Value))
                {
                    ctx.AddDiagnostic(sourceLine, "Warning", "UnknownCommand", $"Unknown command '{id}'.", id);
                    return;
                }
            }
            // These group operands are resolved by SprFactory.GroupMask at playback.
            if (IsSpriteGroupName(id)) return;
            if (!ctx.KnownSprIds.ContainsKey(id) && !ctx.CharProfiles.ContainsKey(id))
                ctx.AddDiagnostic(sourceLine, "Warning", "UnknownCharacter", $"Unknown character '{id}'.", id);
        }

        private static void CheckMovement(PreprocessContext ctx, string line, int sourceLine)
        {
            // Validate after expansion so dialogue actions and delayed commands follow SprFactory too.
            if (string.IsNullOrEmpty(line) || line.IndexOf("move", StringComparison.OrdinalIgnoreCase) < 0 ||
                line.StartsWith("//", StringComparison.Ordinal)) return;
            if (!TryTokenizeRespectingQuotes(line, out var operands, out _) || operands.Count == 0) return;
            var tokens = operands.ConvertAll(t => t.IsFullyQuoted ? "`" + t.Value + "`" : t.Value).ToArray();
            var cmd = tokens[0].ToLowerInvariant();
            var explicitSprite = cmd == "s" || cmd == "spr";
            if (cmd == "spr") tokens = TrySlotMove(line, out var move) ? move : PlaybackAxisOperands(tokens);
            var verbIndex = cmd == "s" ? 2 : 1;
            if (tokens.Length <= verbIndex || (!explicitSprite && BuiltInCommandKeywords.Contains(cmd))) return;
            var verb = tokens[verbIndex].ToLowerInvariant();
            var start = explicitSprite ? 3 : 2;
            if (verb == "movexy" && !TryReadMoveXY(tokens, start, out _, out _, out _, out _))
                ctx.AddDiagnostic(sourceLine, "Warning", "InvalidMoveXY",
                    "Expected movexy <X> <base Y> [seconds with s suffix, or speed]. Skipping this movement.");
            if (verb == "movey" && !TryReadMoveY(tokens, start, out _, out _, out _))
                ctx.AddDiagnostic(sourceLine, "Warning", "InvalidMoveY",
                    "Expected movey <Y> [seconds with s suffix, or legacy speed]. Skipping this movement.");
            if ((verb == "movex" || verb == "move") &&
                !TryReadMoveX(tokens, start, out _, out _))
                ctx.AddDiagnostic(sourceLine, "Warning", "InvalidMoveX",
                    "Expected movex <slot or X> [seconds with s suffix, or legacy speed]. Skipping this movement.");
        }

        // Generated choice/question/sensei labels also have source lines. Prove
        // the declaration against the original row rather than reserving prefixes.
        public static List<KeyValuePair<string, int>> AuthorTargets(IReadOnlyList<string> source,
            IReadOnlyList<string> expanded, IReadOnlyList<int> sourceMap, IEnumerable<int> destinations)
        {
            var result = new List<KeyValuePair<string, int>>();
            if (source == null || expanded == null || sourceMap == null) return result;
            foreach (var pc in destinations)
            {
                if (pc < 0 || pc >= expanded.Count || pc >= sourceMap.Count) continue;
                int row = sourceMap[pc];
                if (row < 1 || row > source.Count) continue;
                var original = NormalizeLine(source[row - 1]);
                if (row == 1) original = original.TrimStart('﻿').TrimStart();
                var command = NormalizeLine(expanded[pc]);
                if (!StartsWithKeyword(original, "target") || !StartsWithKeyword(command, "target")) continue;
                var name = original.Substring(6).Trim();
                if (name.Length > 0 && name.Equals(command.Substring(6).Trim(), StringComparison.OrdinalIgnoreCase))
                    result.Add(new KeyValuePair<string, int>(name, row));
            }
            result.Sort((a, b) => a.Value.CompareTo(b.Value));
            return result;
        }

        private static void RunStaticDiagnostics(PreprocessContext ctx, bool validateReferences)
        {
            var definedTargets = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var definedBookmarks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var lines = ctx.Result.ExpandedLines;
            var sourceMap = ctx.Result.ExpandedToSourceLine;

            for (var i = 0; i < lines.Count; i++)
            {
                var line = UnwrapDelayedCommand(lines[i]);
                if (StartsWithKeyword(line, "bookmark"))
                {
                    if (TryTokenizeRespectingQuotes(line, out var bmTokens, out _) && bmTokens.Count >= 2)
                    {
                        var bmName = bmTokens[1].Value.Equals("set", StringComparison.OrdinalIgnoreCase) && bmTokens.Count >= 3
                            ? bmTokens[2].Value
                            : bmTokens[1].Value;
                        if (!string.IsNullOrEmpty(bmName)) definedBookmarks.Add(bmName);
                    }
                    continue;
                }
                if (!StartsWithKeyword(line, "target")) continue;

                var targetName = line.Length > 6 ? line.Substring(6).Trim() : string.Empty;
                if (string.IsNullOrEmpty(targetName)) continue;

                var srcLine = sourceMap[i];
                if (definedTargets.ContainsKey(targetName))
                {
                    ctx.AddDiagnostic(srcLine, "Warning", "DuplicateTarget", "Duplicate target '" + targetName + "'.", targetName);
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

                if (StartsWithKeyword(line, "pic")) continue;
                if (validateReferences) CheckCommandReference(ctx, line, srcLine);
                CheckMovement(ctx, line, srcLine);
                if (StartsWithKeyword(line, "jump"))
                {
                    var rest = line.Length > 4 ? line.Substring(4).Trim() : string.Empty;
                    if (rest.Length == 0) continue;

                    var spaceIdx = rest.IndexOfAny(WhitespaceSeparators);
                    var targetName = spaceIdx >= 0 ? rest.Substring(0, spaceIdx) : rest;
                    if (!string.IsNullOrEmpty(targetName) && !definedTargets.ContainsKey(targetName))
                    {
                        ctx.AddDiagnostic(srcLine, "Warning", "MissingTarget", "Target '" + targetName + "' is not defined in this script.", targetName);
                    }
                    continue;
                }

                if (StartsWithKeyword(line, "loop"))
                {
                    var rest = line.Length > 4 ? line.Substring(4).Trim() : string.Empty;
                    if (rest.Length == 0) continue;

                    var spaceIdx = rest.IndexOfAny(WhitespaceSeparators);
                    var targetName = spaceIdx >= 0 ? rest.Substring(0, spaceIdx) : rest;
                    if (!string.IsNullOrEmpty(targetName) &&
                        !definedTargets.ContainsKey(targetName) &&
                        !definedBookmarks.Contains(targetName))
                    {
                        ctx.AddDiagnostic(srcLine, "Warning", "MissingTarget", "Target '" + targetName + "' is not defined in this script.", targetName);
                    }
                    continue;
                }

                if (StartsWithKeyword(line, "question"))
                {
                    if (CompiledQuestion.TryRead(line, out var compiledQuestion) && compiledQuestion.Answers != null)
                    {
                        ctx.QuestionOptionSourceLines.TryGetValue(i, out var optSources);
                        for (var a = 0; a < compiledQuestion.Answers.Count; a++)
                        {
                            var targetName = compiledQuestion.Answers[a].Target;
                            if (!string.IsNullOrEmpty(targetName) && !definedTargets.ContainsKey(targetName))
                            {
                                var optLine = optSources != null && a < optSources.Count && optSources[a] > 0
                                    ? optSources[a]
                                    : srcLine;
                                ctx.AddDiagnostic(optLine, "Warning", "MissingTarget", "Target '" + targetName + "' is not defined in this script.", targetName);
                            }
                        }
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
                            ctx.AddDiagnostic(srcLine, "Warning", "MissingTarget", "Target '" + targetName + "' is not defined in this script.", targetName);
                        }
                    }
                }
            }
        }

        private static string UnwrapDelayedCommand(string line)
        {
            return ScenarioAdvanceRules.TryGetDelayedLeaf(line, out var leaf) ? leaf : line;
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

        private static bool TryParseTokenizedKeyValueParts(string tokenValue, out string key, out string value)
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
            // Token value was already unquoted/unescaped by TryTokenizeRespectingQuotes.
            value = tokenValue.Substring(eqIdx + 1).Trim();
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

        public static string[] AnimationTokens(string line)
        {
            if (!TryTokenizeRespectingQuotes(line, out var tokens, out var broken) || broken) return Array.Empty<string>();
            return tokens.ConvertAll(token => token.Value).ToArray();
        }

        public static bool TryAnimationTrack(string token, out int track)
        {
            if (token.StartsWith("track=", StringComparison.OrdinalIgnoreCase)) token = token.Substring(6);
            return int.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out track) && track >= 0;
        }

        public static bool AnimationOptions(string[] args, int start, bool lobby, out int track, out bool loop)
        {
            track = lobby ? 0 : 1;
            loop = true;
            bool hasTrack = false, hasMode = false;
            for (var i = start; i < args.Length; i++)
            {
                var token = args[i].ToLowerInvariant();
                if (token == "loop" || token == "once" || lobby && (token == "false" || token == "true"))
                {
                    if (hasMode) return false;
                    hasMode = true;
                    loop = token == "loop" || token == "true";
                    continue;
                }
                bool named = token.StartsWith("track=", StringComparison.Ordinal);
                if ((!named && !lobby) || !TryAnimationTrack(token, out var number)) return false;
                // A lone bare zero is a legacy once flag. Named track=0 is always an index.
                if (!named && (hasTrack || number == 0 && args.Length == start + 1))
                {
                    if (hasMode || number > 1) return false;
                    loop = number != 0;
                    hasMode = true;
                }
                else
                {
                    if (hasTrack) return false;
                    track = number;
                    hasTrack = true;
                }
            }
            return true;
        }

        // Spine allocates up to the largest physical slot. Rank high IDs once per
        // script, before playback, so branches and out-of-order commands never
        // have to move or restart a live track. 0–4 include built-in overlays.
        public static Dictionary<int, int> AnimationTrackMap(IEnumerable<string> lines)
        {
            var keys = new SortedSet<int>();
            foreach (var line in lines)
            {
                if (line == null || line.IndexOf("track=", StringComparison.OrdinalIgnoreCase) < 0 &&
                    line.IndexOf("anim", StringComparison.OrdinalIgnoreCase) < 0 &&
                    line.IndexOf("state", StringComparison.OrdinalIgnoreCase) < 0 &&
                    line.IndexOf("track", StringComparison.OrdinalIgnoreCase) < 0) continue;
                var args = AnimationTokens(UnwrapDelayedCommand(line));
                if (args.Length < 3) continue;
                bool lobby = args[0].Equals("l2d", StringComparison.OrdinalIgnoreCase) ||
                    args[0].Equals("bgs", StringComparison.OrdinalIgnoreCase);
                for (int i = 2; i < args.Length; i++)
                    if ((lobby || args[i].StartsWith("track=", StringComparison.OrdinalIgnoreCase)) &&
                        TryAnimationTrack(args[i], out var logical) && logical > 4) keys.Add(logical);
            }
            var map = new Dictionary<int, int>();
            foreach (var key in keys) map.Add(key, map.Count + 5);
            return map;
        }

        public static int AnimationSlot(Dictionary<int, int> map, int track) =>
            track <= 4 ? track : map != null && map.TryGetValue(track, out var slot) ? slot : -1;

        private static List<Token> TokenizeRespectingQuotes(string line)
        {
            TryTokenizeRespectingQuotes(line, out var tokens, out _);
            return tokens;
        }

        internal static bool HasUnclosedQuote(string line)
        {
            TryTokenizeRespectingQuotes(line, out _, out var unclosed);
            return unclosed;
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
                var start = i;

                if (line[i] == '"' || line[i] == '`')
                {
                    var quote = line[i++];
                    var closed = ReadQuotedContent(line, ref i, quote, sb);
                    if (!closed) hasUnclosedQuote = true;

                    tokens.Add(new Token
                    {
                        Start = start,
                        Value = sb.ToString(),
                        IsFullyQuoted = true,
                        QuoteEnd = i,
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
                        Start = start,
                        Value = sb.ToString(),
                        IsFullyQuoted = false,
                        QuoteChar = '\0'
                    });
                }
            }

            return tokens.Count > 0;
        }

        private static bool ReadQuotedContent(string line, ref int i, char quote, StringBuilder sb, bool decodeLineBreaks = true)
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

                    if (decodeLineBreaks && next == 'n')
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
