using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ArisStudio
{
    public sealed class PreprocessedScript
    {
        public List<string> ImplicitPreloadCommands = new List<string>();
        public string[] ExpandedLines = Array.Empty<string>();
    }

    public static class ScriptPreprocessor
    {
        private static readonly char[] WhitespaceSeparators = { ' ', '\t' };

        private static readonly string[] BgExtensions = { ".jpg", ".png", ".jpeg" };
        private static readonly string[] CoverExtensions = { ".png", ".jpg", ".jpeg" };
        private static readonly string[] BgmExtensions = { ".ogg", ".wav", ".mp3" };
        private static readonly string[] SeExtensions = { ".wav", ".ogg", ".mp3" };
        private static readonly string[] VoiceExtensions = { ".ogg", ".wav", ".mp3" };

        private static readonly HashSet<string> KnownBgVerbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "set", "change", "crossfade", "fade", "show", "hide", "showD", "hideD", "shakeX", "shakeY", "spine"
        };

        private static readonly HashSet<string> KnownCoverVerbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "set", "add", "show", "hide", "clear", "scale", "pos", "move"
        };

        private static readonly HashSet<string> KnownBgmVerbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "set", "play", "stop", "pause", "v", "vol", "loop", "fade", "once", "down"
        };

        private static readonly HashSet<string> KnownSeVerbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "set", "play", "loop", "stop", "pause", "v", "vol", "once", "down"
        };

        private static readonly HashSet<string> KnownVoiceVerbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "set", "play", "stop", "pause", "v", "vol", "loop", "once"
        };

        private static readonly HashSet<string> KnownL2dVerbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "show", "start", "hide", "clear", "talk", "act", "pat", "idle", "anim", "state",
            "trackclear", "cleartrack", "anims", "list", "skin",
            "move", "scale", "wait", "skip", "bind", "unbind",
            "autobgm", "nobgm", "bindvoice", "unbindvoice", "autovoice", "novoice",
            "bgm", "voice"
        };

        private static readonly HashSet<string> BuiltInCommandKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "t", "th", "tc", "txt", "text",
            "button", "buttonS", "label", "banner", "banner2",
            "wait", "auto", "jump", "end",
            "cam", "camera", "filter", "fx", "bgfx", "transition", "trans",
            "video", "ui", "screen", "curtain",
            "speedline", "smoke", "dust", "snow", "rain",
            "ChangeTxt", "load", "char", "say", "sensei", "target", "at", "delay", "bgS"
        };

        private struct CharProfile
        {
            public string DisplayName;
            public string Club;
        }

        private struct Token
        {
            public string Value;
            public bool IsFullyQuoted;
        }

        private sealed class PreprocessContext
        {
            public readonly string LocalDataRoot;
            public readonly List<string> ImplicitPreloadCommands = new List<string>();
            public readonly List<string> ExpandedLines = new List<string>();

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
            public readonly HashSet<string> ImplicitL2dIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> ImplicitSpineBgIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public readonly Dictionary<string, CharProfile> CharProfiles =
                new Dictionary<string, CharProfile>(StringComparer.OrdinalIgnoreCase);

            public readonly HashSet<string> KnownTargetNames =
                new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public int SenseiCounter;

            public PreprocessContext(string localDataRoot)
            {
                LocalDataRoot = localDataRoot ?? string.Empty;
            }
        }

        public static PreprocessedScript Process(string[] rawLines, string localDataRoot)
        {
            var result = new PreprocessedScript();
            if (rawLines == null || rawLines.Length == 0)
            {
                return result;
            }

            var ctx = new PreprocessContext(localDataRoot);

            // Pass 1: scan all explicit `load ...` commands (excluding `load end`) and explicit `target ...` labels
            for (var i = 0; i < rawLines.Length; i++)
            {
                var line = NormalizeLine(rawLines[i]);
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

                var tokens = line.Split(WhitespaceSeparators, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length < 3) continue;
                if (tokens[1].Equals("end", StringComparison.OrdinalIgnoreCase)) continue;

                RegisterExplicitLoad(ctx, tokens[1], tokens[2]);
            }

            // Pass 2: line-by-line transform and implicit preload discovery
            for (var i = 0; i < rawLines.Length; i++)
            {
                var line = NormalizeLine(rawLines[i]);

                if (line.Length == 0 ||
                    line.StartsWith("//", StringComparison.Ordinal) ||
                    line.StartsWith("=", StringComparison.Ordinal) ||
                    StartsWithKeyword(line, "load") ||
                    StartsWithKeyword(line, "target"))
                {
                    ctx.ExpandedLines.Add(line);
                    continue;
                }

                if (StartsWithKeyword(line, "char"))
                {
                    HandleCharCommand(ctx, line);
                    continue;
                }

                if (StartsWithKeyword(line, "say"))
                {
                    HandleSayCommand(ctx, line);
                    continue;
                }

                if (StartsWithKeyword(line, "sensei"))
                {
                    HandleSenseiCommand(ctx, line);
                    continue;
                }

                var rewritten = ProcessCommandLine(ctx, line, 0);
                ctx.ExpandedLines.Add(rewritten);
            }

            result.ImplicitPreloadCommands = ctx.ImplicitPreloadCommands;
            result.ExpandedLines = ctx.ExpandedLines.ToArray();
            return result;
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

        private static void HandleCharCommand(PreprocessContext ctx, string line)
        {
            var tokens = TokenizeRespectingQuotes(line);
            if (tokens.Count >= 3)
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
                    var positional = new List<string>();

                    for (var i = 2; i < tokens.Count; i++)
                    {
                        var tok = tokens[i];
                        if (!tok.IsFullyQuoted && TryParseKeyValue(tok.Value, "name", out var parsedName))
                        {
                            hasNameOverride = true;
                            nameOverride = parsedName;
                        }
                        else if (!tok.IsFullyQuoted && TryParseKeyValue(tok.Value, "club", out var parsedClub))
                        {
                            hasClubOverride = true;
                            clubOverride = parsedClub;
                        }
                        else
                        {
                            positional.Add(tok.Value);
                        }
                    }

                    CharProfile profile;
                    if (!ctx.CharProfiles.TryGetValue(id, out profile))
                    {
                        profile = new CharProfile
                        {
                            DisplayName = id,
                            Club = string.Empty
                        };
                    }

                    if (positional.Count == 0)
                    {
                        // Mid-script override form: char <id> name="..." [club="..."]
                        if (hasNameOverride) profile.DisplayName = nameOverride;
                        if (hasClubOverride) profile.Club = clubOverride;
                        ctx.CharProfiles[id] = profile;
                    }
                    else
                    {
                        // Declaration form: char <id> <sprAsset> [displayName] [club] [name=...] [club=...]
                        var sprAsset = positional[0];
                        if (positional.Count >= 2)
                        {
                            profile.DisplayName = positional[1];
                        }
                        if (positional.Count >= 3)
                        {
                            profile.Club = positional[2];
                        }
                        if (hasNameOverride) profile.DisplayName = nameOverride;
                        if (hasClubOverride) profile.Club = clubOverride;

                        ctx.CharProfiles[id] = profile;

                        if (!string.IsNullOrEmpty(sprAsset))
                        {
                            EnsureImplicitSpr(ctx, id, sprAsset);
                        }
                    }
                }
            }

            // Preserve original char line (MainControl treats `case "char": break;` as no-op)
            ctx.ExpandedLines.Add(line);
        }

        private static void HandleSayCommand(PreprocessContext ctx, string line)
        {
            var tokens = TokenizeRespectingQuotes(line);
            if (tokens.Count < 2)
            {
                ctx.ExpandedLines.Add(line);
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

            ParseSpeakerToken(speakerToken, out var charId, out var state);

            var hasNameOverride = false;
            var nameOverride = string.Empty;
            var hasClubOverride = false;
            var clubOverride = string.Empty;
            var voiceSpec = string.Empty;

            for (var i = optionStartIndex; i < tokens.Count; i++)
            {
                var tok = tokens[i];
                if (tok.IsFullyQuoted) continue;

                if (TryParseKeyValue(tok.Value, "name", out var parsedName))
                {
                    hasNameOverride = true;
                    nameOverride = parsedName;
                }
                else if (TryParseKeyValue(tok.Value, "club", out var parsedClub))
                {
                    hasClubOverride = true;
                    clubOverride = parsedClub;
                }
                else if (TryParseKeyValue(tok.Value, "voice", out var parsedVoice))
                {
                    voiceSpec = parsedVoice.Trim();
                }
            }

            var isNarrator = string.IsNullOrEmpty(charId) || charId == "_" || charId == "-";
            string resolvedCharId = null;
            var hasLoadedSpr = !isNarrator && ctx.KnownSprIds.TryGetValue(charId, out resolvedCharId);
            var canonicalCharId = hasLoadedSpr ? resolvedCharId : charId;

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

            // Apply single-line overrides without mutating stored CharProfile
            if (hasNameOverride) displayName = nameOverride;
            if (hasClubOverride) club = clubOverride;

            if (hasLoadedSpr && !string.IsNullOrEmpty(state))
            {
                ctx.ExpandedLines.Add("spr state " + canonicalCharId + " " + state);
            }

            if (!string.IsNullOrEmpty(voiceSpec))
            {
                var voiceId = RegisterImplicitVoice(ctx, voiceSpec);
                ctx.ExpandedLines.Add("voice play " + voiceId);
            }

            var safeName = SanitizeBackticks(displayName);
            var safeClub = SanitizeBackticks(club);
            var safeText = SanitizeBackticks(dialogueText);

            if (hasLoadedSpr)
            {
                ctx.ExpandedLines.Add("th " + canonicalCharId + " `" + safeName + "` `" + safeClub + "` `" + safeText + "`");
            }
            else
            {
                ctx.ExpandedLines.Add("t `" + safeName + "` `" + safeClub + "` `" + safeText + "`");
            }
        }

        private static void HandleSenseiCommand(PreprocessContext ctx, string line)
        {
            var tokens = TokenizeRespectingQuotes(line);
            if (tokens.Count < 2)
            {
                ctx.ExpandedLines.Add(line);
                return;
            }

            string promptText;
            if (tokens.Count == 2)
            {
                promptText = tokens[1].Value;
            }
            else
            {
                var sb = new StringBuilder(tokens[1].Value);
                for (var i = 2; i < tokens.Count; i++)
                {
                    sb.Append(' ').Append(tokens[i].Value);
                }

                promptText = sb.ToString();
            }

            string targetName;
            do
            {
                ctx.SenseiCounter++;
                targetName = "__sensei_" + ctx.SenseiCounter;
            } while (!ctx.KnownTargetNames.Add(targetName));

            var safeText = SanitizeBackticks(promptText);
            ctx.ExpandedLines.Add("button `" + safeText + "` `" + targetName + "`");
            ctx.ExpandedLines.Add("target " + targetName);
        }

        private static string ProcessCommandLine(PreprocessContext ctx, string line, int depth)
        {
            if (string.IsNullOrEmpty(line)) return line;

            // Handle delayed cue wrapper: `at <sec> <inner>` / `delay <sec> <inner>`
            if (depth < 4 && (StartsWithKeyword(line, "at") || StartsWithKeyword(line, "delay")))
            {
                if (TrySplitDelayedCommand(line, out var secStr, out var inner))
                {
                    var rewrittenInner = ProcessCommandLine(ctx, inner, depth + 1);
                    if (!string.Equals(rewrittenInner, inner, StringComparison.Ordinal))
                    {
                        return "at " + secStr + " " + rewrittenInner;
                    }
                    return line;
                }
                return line;
            }

            var tokens = line.Split(WhitespaceSeparators, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) return line;

            var cmd = tokens[0].ToLowerInvariant();
            switch (cmd)
            {
                case "spr":
                    return ProcessSprCommand(ctx, line, tokens);
                case "s":
                    return ProcessSCommand(ctx, line, tokens);
                case "bg":
                    return ProcessBgCommand(ctx, line, tokens);
                case "spinebg":
                    return ProcessSpineBgTokens(ctx, line, tokens, 1);
                case "cover":
                    return ProcessCoverCommand(ctx, line, tokens);
                case "bgm":
                    return ProcessBgmCommand(ctx, line, tokens);
                case "se":
                    return ProcessSeCommand(ctx, line, tokens);
                case "voice":
                    return ProcessVoiceCommand(ctx, line, tokens);
                case "l2d":
                case "bgs":
                    return ProcessL2dCommand(ctx, line, tokens);
                default:
                    if (!BuiltInCommandKeywords.Contains(tokens[0]) &&
                        ctx.KnownSprIds.TryGetValue(tokens[0], out var canonicalSprId) &&
                        !string.Equals(tokens[0], canonicalSprId, StringComparison.Ordinal))
                    {
                        return ReplaceTokenIfChanged(line, tokens, 0, canonicalSprId);
                    }
                    return line;
            }
        }

        private static string ProcessSprCommand(PreprocessContext ctx, string line, string[] tokens)
        {
            var action = tokens[1];
            if (action.Equals("layout", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("autolayout", StringComparison.OrdinalIgnoreCase))
            {
                return line;
            }

            if (tokens.Length < 3) return line;

            if ((action.Equals("hide", StringComparison.OrdinalIgnoreCase) ||
                 action.Equals("hideD", StringComparison.OrdinalIgnoreCase)) &&
                tokens[2].Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                if (ctx.KnownSprIds.TryGetValue(tokens[2], out var allCanonicalId))
                {
                    return ReplaceTokenIfChanged(line, tokens, 2, allCanonicalId);
                }
                return line;
            }

            if (ctx.KnownSprIds.TryGetValue(tokens[2], out var canonicalId))
            {
                return ReplaceTokenIfChanged(line, tokens, 2, canonicalId);
            }

            return line;
        }

        private static string ProcessSCommand(PreprocessContext ctx, string line, string[] tokens)
        {
            var second = tokens[1];
            if (second.Equals("layout", StringComparison.OrdinalIgnoreCase) ||
                second.Equals("autolayout", StringComparison.OrdinalIgnoreCase))
            {
                return line;
            }

            if (tokens.Length < 3) return line;

            if ((second.Equals("hide", StringComparison.OrdinalIgnoreCase) ||
                 second.Equals("hideD", StringComparison.OrdinalIgnoreCase)) &&
                tokens[2].Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                if (ctx.KnownSprIds.TryGetValue(tokens[2], out var allCanonicalId))
                {
                    return ReplaceTokenIfChanged(line, tokens, 2, allCanonicalId);
                }
                return line;
            }

            if (ctx.KnownSprIds.TryGetValue(second, out var canonicalId))
            {
                return ReplaceTokenIfChanged(line, tokens, 1, canonicalId);
            }

            return line;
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

        private static string ProcessBgCommand(PreprocessContext ctx, string line, string[] tokens)
        {
            var action = tokens[1];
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
                    var canonicalId = EnsureImplicitBg(ctx, tokens[2]);
                    return ReplaceTokenIfChanged(line, tokens, 2, canonicalId);
                }
                return line;
            }

            if (!KnownBgVerbs.Contains(action))
            {
                tokens[1] = EnsureImplicitBg(ctx, action);
                return "bg set " + string.Join(" ", tokens, 1, tokens.Length - 1);
            }

            return line;
        }

        private static string ProcessSpineBgTokens(PreprocessContext ctx, string line, string[] tokens, int startIndex)
        {
            if (tokens.Length <= startIndex) return line;

            var sub = tokens[startIndex];
            if (sub.Equals("show", StringComparison.OrdinalIgnoreCase) ||
                sub.Equals("anim", StringComparison.OrdinalIgnoreCase) ||
                sub.Equals("anims", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length > startIndex + 1)
                {
                    var canonicalId = EnsureImplicitSpineBg(ctx, tokens[startIndex + 1]);
                    return ReplaceTokenIfChanged(line, tokens, startIndex + 1, canonicalId);
                }
                return line;
            }

            if (sub.Equals("hide", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length > startIndex + 1 &&
                    ctx.KnownSpineBgIds.TryGetValue(tokens[startIndex + 1], out var hideCanonicalId))
                {
                    return ReplaceTokenIfChanged(line, tokens, startIndex + 1, hideCanonicalId);
                }
                return line;
            }

            var canonicalShorthandId = EnsureImplicitSpineBg(ctx, sub);
            return ReplaceTokenIfChanged(line, tokens, startIndex, canonicalShorthandId);
        }

        private static string ProcessCoverCommand(PreprocessContext ctx, string line, string[] tokens)
        {
            var action = tokens[1];
            if (action.Equals("set", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("add", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("show", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length >= 3)
                {
                    var canonicalId = EnsureImplicitCover(ctx, tokens[2]);
                    return ReplaceTokenIfChanged(line, tokens, 2, canonicalId);
                }
                return line;
            }

            if (action.Equals("hide", StringComparison.OrdinalIgnoreCase) &&
                tokens.Length >= 3 &&
                ctx.KnownCoverIds.TryGetValue(tokens[2], out var hideCanonicalId))
            {
                return ReplaceTokenIfChanged(line, tokens, 2, hideCanonicalId);
            }

            if (!KnownCoverVerbs.Contains(action))
            {
                tokens[1] = EnsureImplicitCover(ctx, action);
                return "cover set " + string.Join(" ", tokens, 1, tokens.Length - 1);
            }

            return line;
        }

        private static string ProcessBgmCommand(PreprocessContext ctx, string line, string[] tokens)
        {
            var action = tokens[1];
            if (action.Equals("set", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length >= 3)
                {
                    var canonicalId = EnsureImplicitBgm(ctx, tokens[2]);
                    return ReplaceTokenIfChanged(line, tokens, 2, canonicalId);
                }
                return line;
            }

            if (action.Equals("play", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length >= 3)
                {
                    tokens[2] = EnsureImplicitBgm(ctx, tokens[2]);
                    return "bgm set " + string.Join(" ", tokens, 2, tokens.Length - 2);
                }
                return line;
            }

            if (action.Equals("loop", StringComparison.OrdinalIgnoreCase) &&
                ((tokens.Length == 4 && (tokens[3].Equals("reset", StringComparison.OrdinalIgnoreCase) ||
                                        tokens[3].Equals("off", StringComparison.OrdinalIgnoreCase))) ||
                 tokens.Length >= 5) &&
                ctx.KnownBgmIds.TryGetValue(tokens[2], out var loopCanonicalId))
            {
                return ReplaceTokenIfChanged(line, tokens, 2, loopCanonicalId);
            }

            if (!KnownBgmVerbs.Contains(action))
            {
                tokens[1] = EnsureImplicitBgm(ctx, action);
                return "bgm set " + string.Join(" ", tokens, 1, tokens.Length - 1);
            }

            return line;
        }

        private static string ProcessSeCommand(PreprocessContext ctx, string line, string[] tokens)
        {
            var action = tokens[1];
            if (action.Equals("set", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("play", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("loop", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length >= 3)
                {
                    var canonicalId = EnsureImplicitSe(ctx, tokens[2]);
                    return ReplaceTokenIfChanged(line, tokens, 2, canonicalId);
                }
                return line;
            }

            if (((action.Equals("stop", StringComparison.OrdinalIgnoreCase) ||
                  action.Equals("pause", StringComparison.OrdinalIgnoreCase) ||
                  action.Equals("once", StringComparison.OrdinalIgnoreCase)) && tokens.Length >= 3) ||
                ((action.Equals("v", StringComparison.OrdinalIgnoreCase) ||
                  action.Equals("vol", StringComparison.OrdinalIgnoreCase)) && tokens.Length >= 4))
            {
                if (ctx.KnownSeIds.TryGetValue(tokens[2], out var canonicalSeId))
                {
                    return ReplaceTokenIfChanged(line, tokens, 2, canonicalSeId);
                }
                return line;
            }

            if (!KnownSeVerbs.Contains(action))
            {
                tokens[1] = EnsureImplicitSe(ctx, action);
                return "se play " + string.Join(" ", tokens, 1, tokens.Length - 1);
            }

            return line;
        }

        private static string ProcessVoiceCommand(PreprocessContext ctx, string line, string[] tokens)
        {
            var action = tokens[1];
            if (action.Equals("set", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("play", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length >= 3)
                {
                    var canonicalId = RegisterImplicitVoice(ctx, tokens[2]);
                    return ReplaceTokenIfChanged(line, tokens, 2, canonicalId);
                }
                return line;
            }

            if (!KnownVoiceVerbs.Contains(action))
            {
                tokens[1] = RegisterImplicitVoice(ctx, action);
                return "voice play " + string.Join(" ", tokens, 1, tokens.Length - 1);
            }

            return line;
        }

        private static string ProcessL2dCommand(PreprocessContext ctx, string line, string[] tokens)
        {
            var action = tokens[1];
            if (action.Equals("show", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("start", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length >= 3)
                {
                    var canonicalId = EnsureImplicitL2d(ctx, tokens[2]);
                    return ReplaceTokenIfChanged(line, tokens, 2, canonicalId);
                }
                return line;
            }

            if (!KnownL2dVerbs.Contains(action))
            {
                tokens[1] = EnsureImplicitL2d(ctx, action);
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
                ctx.KnownL2dIds.TryGetValue(tokens[2], out var canonicalL2dId))
            {
                return ReplaceTokenIfChanged(line, tokens, 2, canonicalL2dId);
            }

            return line;
        }

        private static string EnsureImplicitSpr(PreprocessContext ctx, string id, string sprAsset)
        {
            if (string.IsNullOrEmpty(id)) return string.Empty;
            if (ctx.KnownSprIds.TryGetValue(id, out var canonicalId))
            {
                return canonicalId;
            }
            if (string.IsNullOrEmpty(sprAsset)) return id;

            ctx.KnownSprIds[id] = id;
            ctx.ImplicitSprIds.Add(id);
            ctx.ImplicitPreloadCommands.Add("load spr " + id + " " + sprAsset);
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
            ctx.ImplicitPreloadCommands.Add("load bg " + id + " " + resolved);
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
            ctx.ImplicitPreloadCommands.Add("load cover " + id + " " + resolved);
            return id;
        }

        private static string EnsureImplicitBgm(PreprocessContext ctx, string id)
        {
            if (string.IsNullOrEmpty(id)) return string.Empty;
            if (ctx.KnownBgmIds.TryGetValue(id, out var canonicalId))
            {
                return canonicalId;
            }

            var resolved = ResolveLocalFile(ctx.LocalDataRoot, "Bgm", id, BgmExtensions);
            ctx.KnownBgmIds[id] = id;
            ctx.ImplicitBgmIds.Add(id);
            ctx.ImplicitPreloadCommands.Add("load bgm " + id + " " + resolved);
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
            ctx.ImplicitPreloadCommands.Add("load se " + id + " " + resolved);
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
            ctx.ImplicitPreloadCommands.Add("load voice " + voiceId + " " + resolved);
            return voiceId;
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
            ctx.ImplicitPreloadCommands.Add("load l2d " + id + " " + id);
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
            ctx.ImplicitPreloadCommands.Add("load spinebg " + id + " " + id);
            return id;
        }

        private static string ResolveLocalFile(string localDataRoot, string subDir, string name, string[] extensions)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;

            if (!string.IsNullOrEmpty(localDataRoot) && !IsHttpUrl(localDataRoot))
            {
                var fsRoot = NormalizeLocalRoot(localDataRoot);
                if (!string.IsNullOrEmpty(fsRoot))
                {
                    try
                    {
                        var baseDir = string.IsNullOrEmpty(subDir) ? fsRoot : Path.Combine(fsRoot, subDir);
                        if (Directory.Exists(baseDir))
                        {
                            var exactPath = Path.Combine(baseDir, name);
                            if (File.Exists(exactPath))
                            {
                                return name;
                            }

                            if (extensions != null)
                            {
                                for (var i = 0; i < extensions.Length; i++)
                                {
                                    var candidate = name + extensions[i];
                                    if (File.Exists(Path.Combine(baseDir, candidate)))
                                    {
                                        return candidate;
                                    }
                                }
                            }

                            // Case-insensitive directory scan for case-sensitive filesystems or mixed-case extensions
                            var matched = FindFileCaseInsensitive(baseDir, name, extensions);
                            if (!string.IsNullOrEmpty(matched))
                            {
                                return matched;
                            }
                        }
                    }
                    catch
                    {
                        // Fall through to deterministic extension fallback
                    }
                }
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
            var lastSlash = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
            var relDirPrefix = lastSlash >= 0 ? name.Substring(0, lastSlash + 1) : string.Empty;
            var relDir = lastSlash >= 0 ? name.Substring(0, lastSlash) : string.Empty;
            var filePart = lastSlash >= 0 ? name.Substring(lastSlash + 1) : name;

            if (string.IsNullOrEmpty(filePart)) return null;

            var searchDir = string.IsNullOrEmpty(relDir) ? baseDir : Path.Combine(baseDir, relDir);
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

        private static string SanitizeBackticks(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.IndexOf('`') >= 0 ? text.Replace('`', '\'') : text;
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

        private static bool TrySplitDelayedCommand(string line, out string secStr, out string inner)
        {
            secStr = string.Empty;
            inner = string.Empty;

            var i = 0;
            while (i < line.Length && !char.IsWhiteSpace(line[i])) i++;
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
            var tokens = new List<Token>();
            if (string.IsNullOrEmpty(line)) return tokens;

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
                    while (i < len)
                    {
                        if (quote == '"' && line[i] == '\\' && i + 1 < len && (line[i + 1] == '"' || line[i + 1] == '\\'))
                        {
                            sb.Append(line[i + 1]);
                            i += 2;
                            continue;
                        }

                        if (line[i] == quote)
                        {
                            i++;
                            break;
                        }

                        sb.Append(line[i++]);
                    }

                    tokens.Add(new Token
                    {
                        Value = sb.ToString(),
                        IsFullyQuoted = true
                    });
                }
                else
                {
                    while (i < len && !char.IsWhiteSpace(line[i]))
                    {
                        if (line[i] == '"' || line[i] == '`')
                        {
                            var quote = line[i++];
                            while (i < len)
                            {
                                if (quote == '"' && line[i] == '\\' && i + 1 < len && (line[i + 1] == '"' || line[i + 1] == '\\'))
                                {
                                    sb.Append(line[i + 1]);
                                    i += 2;
                                    continue;
                                }

                                if (line[i] == quote)
                                {
                                    i++;
                                    break;
                                }

                                sb.Append(line[i++]);
                            }
                        }
                        else
                        {
                            sb.Append(line[i++]);
                        }
                    }

                    tokens.Add(new Token
                    {
                        Value = sb.ToString(),
                        IsFullyQuoted = false
                    });
                }
            }

            return tokens;
        }
    }
}
