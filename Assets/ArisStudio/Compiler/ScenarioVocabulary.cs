using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace ArisStudio.Core
{
    /// <summary>
    /// Single-source-of-truth scenario command vocabulary, canonical emoticons,
    /// stage slot definitions, and coordinate conversion constants aligned with
    /// official_commands_schema.json and KeiEditor/src/script/constants.ts.
    /// </summary>
    public static class ScenarioVocabulary
    {
        // ---- Coordinate System Constants (Blue Archive 2960x1440 Constraint.Fit -> 2960x1665 16:9) ----
        public const int ReferenceNguiWidthPx = 2960;
        public const int ReferenceNguiHeightPx = 1440;
        public const int Reference16x9HeightPx = 1665;
        public const float CameraOrthoSize = 10.0f;
        public const float ViewportWorldHeight = 20.0f;
        public const float ViewportWorldWidth16x9 = 35.5556f;
        public const float WorldUnitsPerOfficialPx = ViewportWorldHeight / Reference16x9HeightPx; // 0.012012f
        public const float SlotPivotWorldY = 10.8f;

        // ---- Official 8-Slot Layout Constants (1440p NGUI px & world units) ----
        public const float SlotF1Px = -925f;
        public const float SlotF2Px = -435f;
        public const float SlotF3Px = 0f;
        public const float SlotF4Px = 435f;
        public const float SlotF5Px = 925f;
        public const float SlotB1Px = -535f;
        public const float SlotB2Px = 0f;
        public const float SlotB3Px = 535f;
        // Keep horizontal moves level: use DefaultPos.y even for the original 185-unit tween paths.
        public const float SlotBackYOffsetPx = 190f;
        // SetSpineAndShape applies DefaultScaleRatio, replacing the prefab's initial scale.
        public const float SlotFrontScale = 1f;
        public const float SlotBackScale = 0.8f;
        public const float SlotDefaultZ = 0.0f;

        public static readonly VocabularySet BuiltInCommandKeywords = new VocabularySet(new[]
        {
            "beat", "next", "touch", "question", "timeline", "timelinens",
            "choice", "load", "bg", "bgm", "se", "voice", "amb", "ambience", "l2d", "bgs", "spr", "s",
            "st", "stm", "str", "label", "banner", "banner2", "nextepisode", "button", "buttons", "text",
            "wait", "auto", "at", "delay", "target", "jump", "bookmark", "loop", "end", "ui",
            "cam", "camera", "zmc", "zmlt", "zmlb", "zmrt", "zmrb",
            "#zmc", "#zmlt", "#zmlb", "#zmrt", "#zmrb",
            "filter", "fx", "bgfx", "transition", "trans",
            "video", "screen", "curtain", "show", "hide", "char", "say", "sensei",
            "t", "th", "tc", "txt", "changetxt", "spinebg", "cover",
            "option", "skip", "user",
            "speedline", "smoke", "dust", "snow", "rain", "endchoice"
        });

        public static readonly VocabularySet ReservedColonKeywords = new VocabularySet(new[]
        {
            "beat", "next", "touch", "question", "timeline", "timelinens",
            "choice", "load", "bg", "bgm", "se", "voice", "amb", "ambience", "l2d", "bgs", "spr", "s",
            "st", "stm", "str", "label", "banner", "banner2", "nextepisode", "button", "buttons", "text",
            "wait", "auto", "at", "delay", "target", "jump", "bookmark", "loop", "end", "ui",
            "cam", "camera", "zmc", "zmlt", "zmlb", "zmrt", "zmrb",
            "#zmc", "#zmlt", "#zmlb", "#zmrt", "#zmrb",
            "filter", "fx", "bgfx", "transition", "trans",
            "video", "screen", "curtain", "show", "hide", "char", "say",
            "t", "th", "tc", "txt", "changetxt", "spinebg", "cover",
            "option", "skip", "user",
            "speedline", "smoke", "dust", "snow", "rain", "endchoice"
        });

        public static readonly VocabularySet KnownBgVerbs = new VocabularySet(new[]
        {
            "set", "change", "reveal", "crossfade", "fade", "show", "hide", "showD", "hideD",
            "shakeX", "shakeY", "spine", "scale", "scroll", "offset", "reset"
        });

        public static readonly VocabularySet KnownCoverVerbs = new VocabularySet(new[]
        {
            "set", "setD", "add", "addD", "show", "showD", "hide", "hideD",
            "pos", "move", "offset", "scale", "clear"
        });

        public static readonly VocabularySet KnownBgmVerbs = new VocabularySet(new[]
        {
            "set", "play", "stop", "pause", "v", "vol", "loop", "fade",
            "crossfade", "duck", "once", "down"
        });

        public static readonly VocabularySet KnownSeVerbs = new VocabularySet(new[]
        {
            "set", "play", "mode", "loop", "stop", "pause", "v", "vol", "once", "down"
        });

        public static readonly VocabularySet KnownVoiceVerbs = new VocabularySet(new[]
        {
            "set", "play", "stop", "pause", "v", "vol", "loop", "once"
        });

        public static readonly VocabularySet KnownAmbVerbs = new VocabularySet(new[]
        {
            "load", "set", "play", "crossfade", "fade", "stop", "pause", "resume", "vol", "v"
        });

        public static readonly VocabularySet KnownL2dVerbs = new VocabularySet(new[]
        {
            "show", "start", "hide", "clear", "talk", "act", "pat", "idle", "anim", "state",
            "trackclear", "cleartrack", "anims", "list", "skin",
            "move", "scale", "wait", "skip", "bind", "unbind",
            "autobgm", "nobgm", "bindvoice", "unbindvoice", "autovoice", "novoice",
            "bgm", "voice"
        });

        public static readonly VocabularySet KnownSprVerbs = new VocabularySet(new[]
        {
            "show", "showD", "hide", "hideD", "scale", "hl", "alpha", "skin", "state", "spine", "trackclear", "offset",
            "signal", "comm", "hologram", "silhouette", "black", "whitesilhouette", "white", "glitch", "filter",
            "emo", "emoInit",
            "empty", "idle", "jump", "hophop", "greeting",
            "pos", "slot", "x", "y", "z", "move", "moveX", "moveY", "moveXY", "close", "back", "closeD", "backD",
            "shake", "shakeX", "shakeY", "shakeRandom",
            "layout", "autolayout",
            "al", "ar", "dl", "dr",
            "falldownL", "falldownR", "falldownLeft", "falldownRight",
            "falldownLAuto", "falldownRAuto", "falldownLeftAuto", "falldownRightAuto",
            "falldownLKeep", "falldownRKeep", "falldownLeftKeep", "falldownRightKeep",
            "stiff"
        });

        public static readonly VocabularySet KnownActionVerbs = new VocabularySet(new[]
        {
            "empty", "idle", "jump", "hophop", "greeting",
            "shake", "shakeX", "shakeY", "stiff",
            "falldownL", "falldownR", "falldownLeft", "falldownRight",
            "falldownLAuto", "falldownRAuto", "falldownLeftAuto", "falldownRightAuto",
            "falldownLKeep", "falldownRKeep", "falldownLeftKeep", "falldownRightKeep",
            "close", "closeD", "back", "backD",
            "ar", "al", "dl", "dr"
        });

        public static readonly VocabularySet CanonicalEmoticons = new VocabularySet(new[]
        {
            "Heart", "Respond", "Music", "Twinkle", "Upset",
            "Sweat", "Dot", "Chat", "Exclaim", "Surprise",
            "Question", "Shy", "Angry", "Steam", "Sigh",
            "Sad", "Bulb", "Tear", "Think", "Zzz"
        });

        public static readonly IReadOnlyDictionary<string, string> EmoticonAliases =
            new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "Action", "Respond" },
                { "Anxiety", "Upset" },
                { "Aggro", "Angry" },
                { "Idea", "Dot" },
                { "E", "Exclaim" },
                { "Q", "Question" },
                { "EQ", "Surprise" }
            });

        public static readonly VocabularySet KnownEmotionNames = new VocabularySet(BuildKnownEmotionNames());

        public static readonly VocabularySet CanonicalSlots = new VocabularySet(new[]
        {
            "f1", "f2", "f3", "f4", "f5",
            "b1", "b2", "b3"
        });

        public static readonly IReadOnlyDictionary<string, string> SlotAliases =
            new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "f1", "f1" }, { "farleft", "f1" }, { "fl", "f1" }, { "1", "f1" },
                { "f2", "f2" }, { "left", "f2" }, { "l", "f2" }, { "2", "f2" },
                { "f3", "f3" }, { "center", "f3" }, { "mid", "f3" }, { "c", "f3" }, { "3", "f3" },
                { "f4", "f4" }, { "right", "f4" }, { "r", "f4" }, { "4", "f4" },
                { "f5", "f5" }, { "farright", "f5" }, { "fr", "f5" }, { "5", "f5" },
                { "b1", "b1" },
                { "b2", "b2" },
                { "b3", "b3" }
            });

        public static readonly VocabularySet KnownSlotNames = new VocabularySet(new[]
        {
            "f1", "farleft", "fl",
            "f2", "left", "l",
            "f3", "center", "mid", "c",
            "f4", "right", "r",
            "f5", "farright", "fr",
            "b1", "b2", "b3"
        });

        private static HashSet<string> BuildKnownEmotionNames()
        {
            var set = new HashSet<string>(CanonicalEmoticons, StringComparer.OrdinalIgnoreCase);
            foreach (var alias in EmoticonAliases.Keys)
            {
                set.Add(alias);
            }
            return set;
        }

        public static bool TryNormalizeSlotName(string token, out string canonicalSlot)
        {
            return TryNormalizeSlotName(token, true, out canonicalSlot);
        }

        public static bool TryNormalizeSlotName(string token, bool allowBareSlotNumber, out string canonicalSlot)
        {
            canonicalSlot = string.Empty;
            if (string.IsNullOrWhiteSpace(token)) return false;

            var trimmed = token.Trim();
            if (!allowBareSlotNumber && IsSingleDigitSlotNumber(trimmed))
            {
                return false;
            }

            return SlotAliases.TryGetValue(trimmed, out canonicalSlot);
        }

        public static bool IsKnownSlot(string token, bool allowBareSlotNumber = false)
        {
            if (string.IsNullOrWhiteSpace(token)) return false;
            var trimmed = token.Trim();
            return allowBareSlotNumber
                ? SlotAliases.ContainsKey(trimmed)
                : KnownSlotNames.Contains(trimmed);
        }

        public static bool TryNormalizeEmoticonName(string token, out string canonicalEmoticon)
        {
            canonicalEmoticon = string.Empty;
            if (string.IsNullOrWhiteSpace(token)) return false;

            var trimmed = token.Trim();
            if (EmoticonAliases.TryGetValue(trimmed, out canonicalEmoticon))
            {
                return true;
            }

            if (CanonicalEmoticons.Contains(trimmed))
            {
                foreach (var canonical in CanonicalEmoticons)
                {
                    if (string.Equals(canonical, trimmed, StringComparison.OrdinalIgnoreCase))
                    {
                        canonicalEmoticon = canonical;
                        return true;
                    }
                }
            }

            return false;
        }

        public static bool IsKnownEmotion(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return false;
            var trimmed = token.Trim();
            return KnownEmotionNames.Contains(trimmed)
                || trimmed.StartsWith("Motion_", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("SFX_Emoticon_Motion_", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSingleDigitSlotNumber(string value)
        {
            return value.Length == 1 && value[0] >= '1' && value[0] <= '5';
        }
    }

    public sealed class VocabularySet : IReadOnlyCollection<string>
    {
        private readonly HashSet<string> words;

        internal VocabularySet(IEnumerable<string> words)
        {
            this.words = new HashSet<string>(words, StringComparer.OrdinalIgnoreCase);
        }

        public int Count => words.Count;
        public bool Contains(string word) => words.Contains(word);
        public IEnumerator<string> GetEnumerator() => words.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
