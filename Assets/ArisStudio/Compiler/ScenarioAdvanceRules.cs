using System;
using System.Globalization;
using System.Collections.Generic;
using ArisStudio.Core;

namespace ArisStudio
{
    // Later entries take precedence within a row. The interactive owners precede positive
    // waits in the official predicate. The visual owners below Wait have a local tie-break.
    public enum ScenarioAdvanceOwner
    {
        Immediate,
        Text,
        Transition,
        L2d,
        Video,
        Timeline,
        Wait,
        Manual,
        Title,
        Selection,
        Touch,
        Question,
        End,
        Loop
    }

    public static class ScenarioAdvanceRules
    {
        public const float WorldUnitsPerPixel = 20f / 1665f;

        public static int SlotMask(string token)
        {
            if (token == null || token.Length != 2) return 0;
            int slot = token[1] - '1';
            switch (char.ToLowerInvariant(token[0]))
            {
                case 'f' when slot >= 0 && slot < 5: return 1 << slot;
                case 'b' when slot >= 0 && slot < 3: return 32 << slot;
                default: return 0;
            }
        }

        public static bool TryGetSlotX(int mask, out float x)
        {
            switch (mask)
            {
                case 1: x = -925f * WorldUnitsPerPixel; return true;
                case 2: x = -435f * WorldUnitsPerPixel; return true;
                case 4: x = 0f; return true;
                case 8: x = 435f * WorldUnitsPerPixel; return true;
                case 16: x = 925f * WorldUnitsPerPixel; return true;
                case 32: x = -535f * WorldUnitsPerPixel; return true;
                case 64: x = 0f; return true;
                case 128: x = 535f * WorldUnitsPerPixel; return true;
                default: x = 0f; return false;
            }
        }

        public static bool AwayFromSlot(int source, float x, float? baseY = null)
        {
            if (!TryGetSlotX(source, out var slotX)) return false;
            var slotY = source >= 32 ? ScenarioVocabulary.SlotBackYOffsetPx * WorldUnitsPerPixel : 0f;
            return Math.Abs(x - slotX) > 0.01f || (baseY.HasValue && Math.Abs(baseY.Value - slotY) > 0.01f);
        }

        // ControlInfo initializes the slot before applying its action and expression.
        // Permute only this actor's command indices. Keep source mappings and Q ordinals intact.
        public static int[] PortraitOrder(int start, int end,
            List<(int index, string id, string verb, int mask, bool group)> commands)
        {
            if (commands == null || commands.Count < 2) return null;
            int[] order = null;
            for (int i = 1; i < commands.Count; i++)
            {
                var entrance = commands[i];
                if (entrance.group || !IsBinding(entrance.verb)) continue;
                int insert = entrance.index;
                for (int j = i - 1; j >= 0; j--)
                {
                    var prior = commands[j];
                    bool same = prior.id == entrance.id;
                    if (IsBinding(prior.verb) || IsPositioning(prior.verb) || prior.verb == "hide" || prior.verb == "hided" ||
                        prior.verb == "dl" || prior.verb == "dr")
                    {
                        // Crossing an affected group or slot changes which prefab survives.
                        if (same || (prior.mask & entrance.mask) != 0) break;
                        continue;
                    }
                    if (!same || !IsPortraitControl(prior.verb)) continue;
                    if (order == null)
                    {
                        order = new int[end - start];
                        for (int k = start; k < end; ++k) order[k - start] = k;
                    }
                    order[insert - start] = prior.index;
                    insert = prior.index;
                    order[insert - start] = entrance.index;
                }
            }
            return order;
        }

        private static bool IsBinding(string verb) =>
            verb == "show" || verb == "showd" || verb == "ar" || verb == "al" || verb == "slot";

        private static bool IsPositioning(string verb) =>
            verb == "move" || verb == "movex" || verb == "movexy" || verb == "pos" || verb == "x";

        private static bool IsPortraitControl(string verb) =>
            ScenarioVocabulary.KnownActionVerbs.Contains(verb) ||
            verb == "emo" || verb == "emoinit" || verb == "state" || verb == "skin" ||
            verb == "signal" || verb == "comm" || verb == "hologram" || verb == "silhouette" ||
            verb == "black" || verb == "white" || verb == "whitesilhouette" || verb == "glitch" ||
            verb == "filter" || verb == "hl" || verb == "scale";

        // Match CheckScenarioLineCompletion: the first frame whose elapsed time,
        // compared as a float, reaches this individual wait. Live seeks have no frame clock.
        public static float ReplayWaitSeconds(float seconds, int fps)
        {
            if (fps <= 0 || seconds <= 0f) return seconds;
            var frames = Math.Floor((double)seconds * fps);
            var elapsed = (float)(frames / fps);
            return elapsed >= seconds ? elapsed : (float)((frames + 1) / fps);
        }

        public static float NormalizeZmcDuration(float duration, bool semicolon) =>
            duration <= 0f ? 0f : semicolon ? duration / 1000f : duration;

        public static string Keyword(string command)
        {
            var words = (command ?? string.Empty).TrimStart();
            var end = words.IndexOfAny(new[] { ' ', '\t' });
            return (end < 0 ? words : words.Substring(0, end)).ToLowerInvariant();
        }

        public static ScenarioAdvanceOwner GetOwner(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return ScenarioAdvanceOwner.Immediate;
            if (command.StartsWith("=", StringComparison.Ordinal)) return ScenarioAdvanceOwner.Manual;
            var keyword = Keyword(command);
            var verb = Keyword(command.TrimStart().Substring(keyword.Length));
            switch (keyword)
            {
                case "next": return ScenarioAdvanceOwner.Manual;
                case "txt":
                case "t":
                case "tc":
                case "th": return ScenarioAdvanceOwner.Text;
                case "st":
                case "stm":
                case "str": return verb == "clear" || Aris.Compiler.ScriptPreprocessorCore.SubtitleAdvance(command) == "now" ? ScenarioAdvanceOwner.Immediate : ScenarioAdvanceOwner.Text;
                case "trans":
                case "transition":
                    return verb == "clear" || verb == "reset" ? ScenarioAdvanceOwner.Immediate : ScenarioAdvanceOwner.Transition;
                case "banner":
                case "banner2":
                case "nextepisode": return ScenarioAdvanceOwner.Title;
                case "button":
                case "buttons": return ScenarioAdvanceOwner.Selection;
                case "touch": return ScenarioAdvanceOwner.Touch;
                case "question": return ScenarioAdvanceOwner.Question;
                case "timeline":
                case "timelinens": return ScenarioAdvanceOwner.Timeline;
                case "video": return verb == "play" ? ScenarioAdvanceOwner.Video : ScenarioAdvanceOwner.Immediate;
                case "bgs":
                case "l2d": return verb == "wait" ? ScenarioAdvanceOwner.L2d : ScenarioAdvanceOwner.Immediate;
                case "end": return verb == "finish" || verb == "continue" ? ScenarioAdvanceOwner.End : ScenarioAdvanceOwner.Immediate;
                case "jump":
                case "loop": return ScenarioAdvanceOwner.Loop;
                default: return ScenarioAdvanceOwner.Immediate;
            }
        }

        public static bool IsDelayed(string command)
        {
            var keyword = Keyword(command);
            return keyword == "at" || keyword == "delay";
        }

        public static bool TryReadDelay(string command, out float seconds, out string inner)
        {
            seconds = 0f;
            return Aris.Compiler.ScriptPreprocessorCore.TrySplitDelayedCommand(command, out _, out var duration, out inner) &&
                   float.TryParse(duration, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) &&
                   !float.IsNaN(seconds) && !float.IsInfinity(seconds) && seconds >= 0f;
        }

        public static bool TryGetDelayedLeaf(string command, out string leaf)
        {
            leaf = command;
            while (IsDelayed(leaf))
                if (!TryReadDelay(leaf, out _, out leaf)) return false;
            return true;
        }

        public static bool ReleasesVideo(string command)
        {
            if (!TryGetDelayedLeaf(command, out var leaf) || Keyword(leaf) != "video") return false;
            var verb = Keyword(leaf.TrimStart().Substring("video".Length));
            return verb == "resume" || verb == "stop" || verb == "hide";
        }

        public static bool IsForbiddenDelayedCommand(string command)
        {
            if (!TryGetDelayedLeaf(command, out command)) return true;
            if (GetOwner(command) != ScenarioAdvanceOwner.Immediate) return true;
            var kw = Keyword(command);
            if (kw.StartsWith("choice(", StringComparison.OrdinalIgnoreCase)) return true;
            if ((kw == "amb" || kw == "ambience") &&
                Keyword(command.TrimStart().Substring(kw.Length)).Trim('"', '`') == "load")
                return true;
            switch (kw)
            {
                case "beat:":
                case "choice":
                case "choice:":
                case "endchoice":
                case "question":
                case "endquestion":
                case "wait":
                case "target":
                case "bookmark":
                case "changetxt":
                case "load":
                case "char":
                case "end":
                    return true;
                default:
                    return false;
            }
        }
    }
}
