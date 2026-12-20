using System;
using System.Globalization;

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
                case "str": return verb == "clear" ? ScenarioAdvanceOwner.Immediate : ScenarioAdvanceOwner.Text;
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
