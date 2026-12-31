using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using ArisStudio.Core;
using ArisStudio.Image;
using ArisStudio.Sound;
using ArisStudio.Spr;
using UnityEngine;

namespace ArisStudio
{
    public partial class MainControl : MonoBehaviour
    {
        // ReSharper disable Unity.PerformanceAnalysis
        public void PreLoad(string text)
        {
            PreLoad(text, -1, false);
        }

        private static string BuildPreloadSignatureKey(string loadType, string assetId)
        {
            if (string.IsNullOrEmpty(loadType) || string.IsNullOrEmpty(assetId)) return null;
            switch (loadType)
            {
                case "spr":
                case "sprc":
                case "custom":
                case "customc":
                case "char":
                case "charc":
                    return $"spr:{assetId}";
                case "bg":
                    return $"bg:{assetId}";
                case "cover":
                    return $"cover:{assetId}";
                case "bgm":
                    return $"bgm:{assetId}";
                case "se":
                    return $"se:{assetId}";
                case "voice":
                    return $"voice:{assetId}";
                case "amb":
                case "ambience":
                    return $"amb:{assetId}";
                case "bgs":
                case "l2d":
                case "spinebg":
                    return $"bgspr:{assetId}";
                case "video":
                    return $"video:{assetId}";
                default:
                    return null;
            }
        }

        private IEnumerator WaitForPreloadedAssetsRoutine(int expectedSessionVersion, float maxWaitSec)
        {
            // Give newly spawned load coroutines at least 2 frames to start.
            yield return null;
            yield return null;

            var deadline = Time.realtimeSinceStartup + Mathf.Max(0.5f, maxWaitSec);
            while (Time.realtimeSinceStartup < deadline)
            {
                if (expectedSessionVersion != scheduleSessionVersion)
                {
                    yield break;
                }

                if (AreAllPreloadedAssetsReady())
                {
                    RecordFailedPreloadSignatures();
                    // One extra settle frame so instantiated Unity objects finish OnEnable/Start.
                    yield return null;
                    yield break;
                }

                yield return null;
            }
            RecordFailedPreloadSignatures();
        }

        private readonly HashSet<string> currentScriptPreloadKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private void RecordFailedPreloadSignatures()
        {
            foreach (var sigKey in currentScriptPreloadKeys)
            {
                if (string.IsNullOrEmpty(sigKey)) continue;
                var sep = sigKey.IndexOf(':');
                if (sep <= 0 || sep >= sigKey.Length - 1) continue;
                var typeKey = sigKey.Substring(0, sep);
                var assetId = sigKey.Substring(sep + 1);
                if (IsPreloadAssetAlreadyLoaded(typeKey, assetId))
                {
                    failedPreloadSignatures.Remove(sigKey);
                }
                else if (loadedAssetSignatures.TryGetValue(sigKey, out var sig))
                {
                    failedPreloadSignatures[sigKey] = sig;
                }
            }
        }

        public bool AreAllPreloadedAssetsReady()
        {
            if (currentScriptPreloadKeys.Count == 0) return true;
            if (!(sprFactory != null && sprFactory.HasPendingPreloads) &&
                !(imageFactory != null && imageFactory.HasPendingPreloads) &&
                !(soundFactory != null && soundFactory.HasPendingPreloads) &&
                !(bgSprFactory != null && bgSprFactory.HasPendingPreloads)) return true;

            foreach (var key in currentScriptPreloadKeys)
            {
                var sep = key.IndexOf(':');
                if (sep > 0 && IsPreloadPending(key.Substring(0, sep), key.Substring(sep + 1))) return false;
            }
            return true;
        }

        // A factory owns its request until completion, failure or invalidation. Keep only
        // the asset signature here so a cancelled preview cannot leave a pending copy.
        private bool IsPreloadPending(string type, string id)
        {
            switch (type)
            {
                case "spr":
                case "sprc":
                case "custom":
                case "customc":
                case "char":
                case "charc":
                    return sprFactory != null && sprFactory.IsSprLoading(id);
                case "bg":
                    return imageFactory != null && imageFactory.IsBackgroundLoading(id);
                case "cover":
                    return imageFactory != null && imageFactory.IsCoverLoading(id);
                case "bgs":
                case "bgspr":
                case "l2d":
                case "spinebg":
                    return bgSprFactory != null && bgSprFactory.IsBgSprLoading(id);
                default:
                    return soundFactory != null && soundFactory.IsSoundLoading(type, id);
            }
        }

        private bool IsPreloadAssetAlreadyLoaded(string loadType, string assetId)
        {
            switch (loadType)
            {
                case "spr":
                case "sprc":
                case "custom":
                case "customc":
                case "char":
                case "charc":
                    return sprFactory != null && sprFactory.HasLoadedSpr(assetId);
                case "bg":
                    return imageFactory != null && imageFactory.HasLoadedBg(assetId);
                case "cover":
                    return imageFactory != null && imageFactory.HasLoadedCover(assetId);
                case "bgm":
                    return soundFactory != null && soundFactory.HasLoadedBgm(assetId);
                case "se":
                    return soundFactory != null && soundFactory.HasLoadedSe(assetId);
                case "voice":
                    return soundFactory != null && soundFactory.HasLoadedVoice(assetId);
                case "amb":
                case "ambience":
                    return soundFactory != null && soundFactory.HasLoadedAmbience(assetId);
                case "bgs":
                case "bgspr":
                case "l2d":
                case "spinebg":
                    return bgSprFactory != null && bgSprFactory.HasLoadedBgSpr(assetId);
                case "video":
                    return videoFactory != null && videoFactory.HasLoadedVideo(assetId);
                default:
                    return false;
            }
        }

        private void InvalidateLoadedAsset(string loadType, string assetId)
        {
            if (string.IsNullOrEmpty(loadType) || string.IsNullOrEmpty(assetId)) return;
            switch (loadType)
            {
                case "spr":
                case "sprc":
                case "custom":
                case "customc":
                case "char":
                case "charc":
                    sprFactory?.InvalidateLoadedSpr(assetId);
                    break;
                case "bg":
                    imageFactory?.InvalidateLoadedBg(assetId);
                    break;
                case "cover":
                    imageFactory?.InvalidateLoadedCover(assetId);
                    break;
                case "bgm":
                    soundFactory?.InvalidateLoadedBgm(assetId);
                    break;
                case "se":
                    soundFactory?.InvalidateLoadedSe(assetId);
                    break;
                case "voice":
                    soundFactory?.InvalidateLoadedVoice(assetId);
                    break;
                case "amb":
                case "ambience":
                    soundFactory?.InvalidateLoadedAmbience(assetId);
                    break;
                case "bgs":
                case "bgspr":
                case "l2d":
                case "spinebg":
                    bgSprFactory?.InvalidateLoadedBgSpr(assetId);
                    break;
                case "video":
                    videoFactory?.InvalidateLoadedVideo(assetId);
                    break;
            }
        }

        private static bool TryExtractBracketList(string rawText, out string[] items)
        {
            items = Array.Empty<string>();
            if (string.IsNullOrEmpty(rawText)) return false;
            var openIdx = rawText.IndexOf('[');
            if (openIdx < 0) return false;
            var closeIdx = rawText.IndexOf(']', openIdx + 1);
            if (closeIdx <= openIdx) return false;

            var inner = rawText.Substring(openIdx + 1, closeIdx - openIdx - 1);
            items = inner.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < items.Length; i++)
            {
                items[i] = items[i].Trim();
            }
            return items.Length > 0;
        }

        private bool PreLoad(string text, int expandedLineIndex, bool skipIfLoaded)
        {
            try
            {
                var textSplit = CommandTokenizer.SplitValues(text ?? string.Empty);
                if (textSplit.Length < 3) return false;
                if (textSplit.Length == 3)
                {
                    var kind = textSplit[1].ToLowerInvariant();
                    if (kind != "spr" && kind != "sprc" && kind != "char" && kind != "charc") return false;
                    textSplit = new[] { textSplit[0], textSplit[1], textSplit[2], textSplit[2] };
                }

                var loadType = textSplit[1].ToLowerInvariant();
                if (loadType == "pic" && textSplit.Length == 6)
                {
                    if (!Aris.Compiler.ScriptPreprocessorCore.TryPictureLayer(textSplit[5], out var initialZ)) return false;
                    imageFactory.LoadPicture(textSplit[2], textSplit[3].ToLowerInvariant(), textSplit[4], initialZ);
                    return true;
                }
                var assetId = textSplit[2];
                // Quoting a spr option makes it a legacy tail. Token values alone
                // cannot distinguish it from a live option during hot preview.
                var normalizedSignature = loadType == "spr" || loadType == "sprc"
                    ? text
                    : string.Join(" ", textSplit);
                var sigKey = BuildPreloadSignatureKey(loadType, assetId);

                if (skipIfLoaded && !string.IsNullOrEmpty(sigKey))
                {
                    var pending = IsPreloadPending(loadType, assetId);
                    var alreadyLoaded = IsPreloadAssetAlreadyLoaded(loadType, assetId);
                    if ((pending || alreadyLoaded) &&
                        loadedAssetSignatures.TryGetValue(sigKey, out var existingSignature) &&
                        string.Equals(existingSignature, normalizedSignature, StringComparison.Ordinal))
                    {
                        failedPreloadSignatures.Remove(sigKey);
                        currentScriptPreloadKeys.Add(sigKey);
                        return false;
                    }

                    if (!pending && !alreadyLoaded &&
                        failedPreloadSignatures.TryGetValue(sigKey, out var failedSignature) &&
                        string.Equals(failedSignature, normalizedSignature, StringComparison.Ordinal))
                    {
                        // Do not re-trigger an identical missing asset on every hot-preview line change.
                        currentScriptPreloadKeys.Add(sigKey);
                        return false;
                    }

                    // Signature changed or previous entry stale: remove old asset immediately so
                    // WaitForPreloadedAssetsRoutine actually waits for the replacement load and
                    // a failed replacement cannot silently fall back to the stale asset.
                    failedPreloadSignatures.Remove(sigKey);
                    loadedAssetSignatures.Remove(sigKey);
                    if (pending || alreadyLoaded)
                    {
                        InvalidateLoadedAsset(loadType, assetId);
                    }
                }

                var startedAsyncLoad = false;
                switch (loadType)
                {
                    case "spr":
                    case "sprc":
                    {
                        Aris.Compiler.ScriptPreprocessorCore.TrySpriteOptions(text, out var factor, out var idle);
                        sprFactory.CreatePortrait(assetId, textSplit[3], loadType == "sprc",
                            spineScale: factor, preferredIdle: idle);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "custom":
                    {
                        if (!TryExtractBracketList(text, out var customImgList) || textSplit.Length < 6) break;
                        sprFactory.CreateCustomGameObjectWithDef(assetId, float.Parse(textSplit[3], CultureInfo.InvariantCulture), textSplit[4], textSplit[5],
                            customImgList);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "customc":
                    {
                        if (!TryExtractBracketList(text, out var customImgList) || textSplit.Length < 6) break;
                        sprFactory.CreateCustomGameObjectWithComm(assetId, float.Parse(textSplit[3], CultureInfo.InvariantCulture), textSplit[4], textSplit[5],
                            customImgList);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "char":
                    case "charc":
                    {
                        var comm = loadType == "charc";
                        var scale = 1f;
                        var folder = textSplit[3];
                        if (textSplit.Length >= 5 && !textSplit[4].StartsWith("[", StringComparison.Ordinal))
                        {
                            scale = float.Parse(textSplit[3], CultureInfo.InvariantCulture);
                            folder = textSplit[4];
                        }
                        if (!TryExtractBracketList(text, out var charImgList))
                            sprFactory.CreatePortrait(assetId, folder, comm, scale);
                        else if (comm)
                            sprFactory.CreateCharGameObjectWithComm(assetId, scale, folder, charImgList);
                        else
                            sprFactory.CreateCharGameObjectWithDef(assetId, scale, folder, charImgList);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "bg":
                    {
                        imageFactory.LoadBackground(assetId, textSplit[3]);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "cover":
                    {
                        imageFactory.LoadCover(assetId, textSplit[3]);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "bgm":
                    {
                        soundFactory.LoadBgm(assetId, textSplit[3]);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "se":
                    {
                        soundFactory.LoadSoundEffect(assetId, textSplit[3]);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "voice":
                    {
                        var voiceRelPath = string.Join(" ", textSplit, 3, textSplit.Length - 3);
                        soundFactory.LoadVoice(assetId, voiceRelPath);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "amb":
                    case "ambience":
                    {
                        var ambRelPath = string.Join(" ", textSplit, 3, textSplit.Length - 3);
                        soundFactory.LoadAmbience(assetId, ambRelPath);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "bgs":
                    case "l2d":
                    {
                        var bgScale = 0f;
                        string bgAnim = null;
                        string boundBgm = null;
                        var positional = new List<string>(2);
                        for (var i = 4; i < textSplit.Length; i++)
                        {
                            var tok = textSplit[i];
                            if (tok.StartsWith("bgm=", StringComparison.OrdinalIgnoreCase))
                            {
                                boundBgm = tok.Substring(4);
                            }
                            else
                            {
                                positional.Add(tok);
                            }
                        }

                        if (positional.Count >= 1)
                        {
                            if (float.TryParse(positional[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedScale))
                            {
                                bgScale = parsedScale;
                                if (positional.Count >= 2)
                                {
                                    bgAnim = positional[1];
                                }
                            }
                            else
                            {
                                bgAnim = positional[0];
                            }
                        }

                        bgSprFactory.LoadBgSpr(assetId, textSplit[3], bgScale, bgAnim, boundBgm);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "spinebg":
                    {
                        var sbScale = 0f;
                        string sbAnim = null;
                        if (textSplit.Length >= 5)
                        {
                            if (float.TryParse(textSplit[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedScale))
                            {
                                sbScale = parsedScale;
                                if (textSplit.Length >= 6)
                                {
                                    sbAnim = textSplit[5];
                                }
                            }
                            else
                            {
                                sbAnim = textSplit[4];
                            }
                        }

                        bgSprFactory.LoadSpineBg(assetId, textSplit[3], sbScale, sbAnim);
                        startedAsyncLoad = true;
                        break;
                    }
                    case "video":
                    {
                        var videoRelPath = string.Join(" ", textSplit, 3, textSplit.Length - 3);
                        videoFactory.LoadVideo(assetId, videoRelPath);
                        break;
                    }
                }

                if (!string.IsNullOrEmpty(sigKey) && (startedAsyncLoad || IsPreloadAssetAlreadyLoaded(loadType, assetId)))
                {
                    loadedAssetSignatures[sigKey] = normalizedSignature;
                    currentScriptPreloadKeys.Add(sigKey);
                }

                return startedAsyncLoad;
            }
            catch (Exception e)
            {
                var prefix = FormatSourceLinePrefix(expandedLineIndex);
                debugConsole?.PrintLog($"{prefix}{e.Message}");
                if (!string.IsNullOrEmpty(prefix))
                {
                    Debug.LogError($"{prefix}PreLoad error for '{text}': {e}");
                }
                else
                {
                    Debug.LogException(e);
                }
                return false;
            }
        }

        private List<KeyValuePair<string, int>> authorTargets = new List<KeyValuePair<string, int>>();

        private void ShowAuthorTargets()
        {
            foreach (var target in authorTargets)
                debugConsole?.PrintLog($"Target: <color=lime>{target.Key}</color> Line: <color=lime>{target.Value}</color>");
        }

        private int PreLoadIncremental(string[] texts, List<string> implicitPreloadCommands, string[] source)
        {
            targetList.Clear();
            bookmarkList.Clear();
            currentScriptPreloadKeys.Clear();
            var started = ScanTargetsAndPreload(texts, implicitPreloadCommands, source, skipIfLoaded: true, handleLoadEnd: false);
            PruneStaleFailedPreloadSignatures();
            return started;
        }

        private void PruneStaleFailedPreloadSignatures()
        {
            if (loadedAssetSignatures != null && loadedAssetSignatures.Count > 0)
            {
                List<string> staleLoaded = null;
                foreach (var sigKey in loadedAssetSignatures.Keys)
                {
                    if (currentScriptPreloadKeys.Contains(sigKey)) continue;
                    var sep = sigKey.IndexOf(':');
                    if (sep <= 0 || sep >= sigKey.Length - 1) continue;
                    var typeKey = sigKey.Substring(0, sep);
                    var assetId = sigKey.Substring(sep + 1);
                    if (!IsPreloadAssetAlreadyLoaded(typeKey, assetId))
                    {
                        if (IsPreloadPending(typeKey, assetId)) InvalidateLoadedAsset(typeKey, assetId);
                        staleLoaded ??= new List<string>(4);
                        staleLoaded.Add(sigKey);
                    }
                }
                if (staleLoaded != null)
                {
                    for (var i = 0; i < staleLoaded.Count; i++)
                    {
                        loadedAssetSignatures.Remove(staleLoaded[i]);
                    }
                }
            }

            if (failedPreloadSignatures != null && failedPreloadSignatures.Count > 0)
            {
                List<string> staleFailed = null;
                foreach (var sigKey in failedPreloadSignatures.Keys)
                {
                    if (!currentScriptPreloadKeys.Contains(sigKey))
                    {
                        staleFailed ??= new List<string>(4);
                        staleFailed.Add(sigKey);
                    }
                }
                if (staleFailed != null)
                {
                    for (var i = 0; i < staleFailed.Count; i++) failedPreloadSignatures.Remove(staleFailed[i]);
                }
            }
        }

        private void PreLoad(string[] texts, List<string> implicitPreloadCommands, int[] sourceLineMap, string[] source)
        {
            Initialize();
            expandedToSourceLine = sourceLineMap ?? Array.Empty<int>();
            ScanTargetsAndPreload(texts, implicitPreloadCommands, source, skipIfLoaded: true, handleLoadEnd: true);
        }

        private int ScanTargetsAndPreload(
            string[] texts,
            List<string> implicitPreloadCommands,
            string[] source,
            bool skipIfLoaded,
            bool handleLoadEnd)
        {
            var newLoadsStarted = 0;
            imageFactory?.ClearPictures();

            if (implicitPreloadCommands != null)
            {
                foreach (var cmd in implicitPreloadCommands)
                {
                    if (!string.IsNullOrWhiteSpace(cmd))
                    {
                        if (PreLoad(cmd.Trim(), -1, skipIfLoaded))
                        {
                            newLoadsStarted++;
                        }
                    }
                }
            }

            if (texts != null)
            {
                for (var lineIndex = 0; lineIndex < texts.Length; lineIndex++)
                {
                    var text = texts[lineIndex].Trim();
                    if (text.StartsWith("target ", StringComparison.OrdinalIgnoreCase) ||
                        text.StartsWith("target\t", StringComparison.OrdinalIgnoreCase))
                    {
                        var targetName = text.Substring(7).Trim();
                        if (string.IsNullOrEmpty(targetName))
                        {
                            var emptyMsg = $"{FormatSourceLinePrefix(lineIndex)}Empty target name.";
                            Debug.LogWarning(emptyMsg);
                            debugConsole?.PrintLog($"<color=yellow>{emptyMsg}</color>");
                        }
                        else
                        {
                            if (targetList.TryGetValue(targetName, out var existingLine))
                            {
                                var dupMsg = $"{FormatSourceLinePrefix(lineIndex)}Duplicate target '{targetName}' (overwriting line {existingLine} with {lineIndex}).";
                                Debug.LogWarning(dupMsg);
                                debugConsole?.PrintLog($"<color=yellow>{dupMsg}</color>");
                            }

                            targetList[targetName] = lineIndex;
                        }
                    }
                    else if (text.StartsWith("bookmark ", StringComparison.OrdinalIgnoreCase) ||
                             text.StartsWith("bookmark\t", StringComparison.OrdinalIgnoreCase))
                    {
                        var bmTokens = text.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        var bookmarkId = bmTokens.Length >= 3 && bmTokens[1].Equals("set", StringComparison.OrdinalIgnoreCase)
                            ? bmTokens[2]
                            : (bmTokens.Length >= 2 ? bmTokens[1] : string.Empty);
                        if (string.IsNullOrEmpty(bookmarkId))
                        {
                            var emptyMsg = $"{FormatSourceLinePrefix(lineIndex)}Empty bookmark id.";
                            Debug.LogWarning(emptyMsg);
                            debugConsole?.PrintLog($"<color=yellow>{emptyMsg}</color>");
                        }
                        else
                        {
                            if (bookmarkList.TryGetValue(bookmarkId, out var existingBookmarkLine))
                            {
                                var dupMsg = $"{FormatSourceLinePrefix(lineIndex)}Duplicate bookmark '{bookmarkId}' (overwriting line {existingBookmarkLine} with {lineIndex}).";
                                Debug.LogWarning(dupMsg);
                                debugConsole?.PrintLog($"<color=yellow>{dupMsg}</color>");
                            }

                            bookmarkList[bookmarkId] = lineIndex;
                        }
                    }
                    else if (text.StartsWith("skip ", StringComparison.OrdinalIgnoreCase) ||
                             text.StartsWith("skip\t", StringComparison.OrdinalIgnoreCase))
                    {
                        HandleSkipMetadataCommand(text, logToConsole: false);
                    }
                    else if (text.Equals("load end", StringComparison.OrdinalIgnoreCase) ||
                             text.StartsWith("load end ", StringComparison.OrdinalIgnoreCase) ||
                             text.StartsWith("load end\t", StringComparison.OrdinalIgnoreCase))
                    {
                        if (handleLoadEnd)
                        {
                            runLineNumber = lineIndex;
                            isPlaying = false;
                            debugConsole.PrintLog($"PreLoad End at {runLineNumber}");
                        }
                    }
                    else if (text.StartsWith("load ", StringComparison.OrdinalIgnoreCase) ||
                             text.StartsWith("load\t", StringComparison.OrdinalIgnoreCase))
                    {
                        if (PreLoad(text, lineIndex, skipIfLoaded))
                        {
                            newLoadsStarted++;
                        }
                    }
                    else if (text.StartsWith("amb ", StringComparison.OrdinalIgnoreCase) ||
                             text.StartsWith("amb\t", StringComparison.OrdinalIgnoreCase) ||
                             text.StartsWith("ambience ", StringComparison.OrdinalIgnoreCase) ||
                             text.StartsWith("ambience\t", StringComparison.OrdinalIgnoreCase))
                    {
                        var ambTokens = text.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (ambTokens.Length >= 4 && ambTokens[1].Equals("load", StringComparison.OrdinalIgnoreCase))
                        {
                            var normalizedLoad = $"load amb {ambTokens[2]} {string.Join(" ", ambTokens, 3, ambTokens.Length - 3)}";
                            if (PreLoad(normalizedLoad, lineIndex, skipIfLoaded))
                            {
                                newLoadsStarted++;
                            }
                        }
                    }
                }
            }

            authorTargets = Aris.Compiler.ScriptPreprocessorCore.AuthorTargets(
                source, texts, expandedToSourceLine, targetList.Values);
            ShowAuthorTargets();

            compiledScript = CompiledScript.CompileFromExpanded(texts, expandedToSourceLine);

            return newLoadsStarted;
        }
    }
}
