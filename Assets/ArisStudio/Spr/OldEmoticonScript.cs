using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using ArisStudio.Core;
using UnityEngine;
using UnityEngine.Networking;
using Object = UnityEngine.Object;
using static ArisStudio.Spr.ScenarioAnimationLibrary;

namespace ArisStudio.Spr
{
    /// <summary>
    /// Scenario emoticon player. External clips and procedural poses share the same renderer.
    ///
    /// Parent Emotion sits on SprBase at (-257, 10.8 + 388 * WuPerPx, -1) with localScale = 100 * WuPerPx
    /// (WuPerPx = 20 / 1665 for official 2960x1665 FitWidth), so 1 NGUI pixel == 0.01 local unit here.
    /// </summary>
    public class OldEmoticonScript : MonoBehaviour
    {
        private struct EmotionAlias
        {
            public readonly string ClipKey;
            public readonly string AudioResourceName;

            public EmotionAlias(string clipKey, string audioResourceName)
            {
                ClipKey = clipKey;
                AudioResourceName = audioResourceName;
            }
        }

        /// <summary>
        /// Official keys are 60fps samples of a legacy auto-tangent curve, so rebuilding them with
        /// neighbour-derived tangents reproduces the original sampler.
        /// </summary>
        private static AnimationCurve BuildCurve(float[] flatKeys)
        {
            var count = flatKeys.Length / 2;
            var frames = new Keyframe[count];
            for (var i = 0; i < count; i++)
            {
                frames[i] = new Keyframe(flatKeys[i * 2], flatKeys[i * 2 + 1]);
            }

            for (var i = 0; i < count; i++)
            {
                var slope = 0f;
                if (i > 0 && i < count - 1)
                {
                    var dt = frames[i + 1].time - frames[i - 1].time;
                    if (dt > 0.0001f)
                    {
                        slope = (frames[i + 1].value - frames[i - 1].value) / dt;
                    }
                }
                frames[i].inTangent = slope;
                frames[i].outTangent = slope;
            }

            var curve = new AnimationCurve(frames);
            curve.preWrapMode = WrapMode.ClampForever;
            curve.postWrapMode = WrapMode.ClampForever;
            return curve;
        }

        private const string RuntimeZzzKey = "RuntimeZzz";
        private const string RuntimeDotKey = "RuntimeDot";
        private const string RuntimeThinkKey = "RuntimeThink";

        /// <summary>Sprites are authored at 100 PPU, so 1 NGUI pixel == 0.01 local unit under Emotion.</summary>
        private const float PixelsPerUnit = 100f;
        private const float PxToWorld = 1f / PixelsPerUnit;

        /// <summary>Sorting order guaranteed above all front/back/top-sorted character sprites.</summary>
        private const int EmoticonBaseSortingOrder = 1200;

        private const string SeVolumePrefKey = "ArisStudio.SeVolume";

        private static string extraSpriteDir;
        private static string emoticonDataDir;
        private static string legacySpriteDir;
        private static string emoticonSoundDir;
        private const string SoundCacheScope = "EmoticonAudio";
        private static ArisStudio.Sound.SoundEffect cachedSoundEffect;

        public static void SetEmoticonDataPath(string rootPath)
        {
            var localRoot = SafePathResolver.IsHttpRoot(rootPath)
                ? null : SafePathResolver.StripFileUriPrefix(rootPath);
            var hasRoot = !string.IsNullOrEmpty(localRoot);
            var soundDir = hasRoot ? Path.Combine(localRoot, "SoundEffect") : null;
            if (!string.Equals(emoticonSoundDir, soundDir, StringComparison.Ordinal))
            {
                RuntimeAssetRegistry.Shared.ClearScope(SoundCacheScope);
                CachedClips.Clear();
                emoticonSoundDir = soundDir;
            }

            var spriteDir = hasRoot ? Path.Combine(localRoot, "Effect", "Emoticon") : null;
            if (string.Equals(emoticonDataDir, spriteDir, StringComparison.Ordinal)) return;

            ReleaseRuntimeRoots();
            RuntimeAssetRegistry.Shared.ClearScope(SpriteCacheScope);
            CachedDiskSprites.Clear();
            extraSpriteDir = SafePathResolver.ExtraDirectory(spriteDir);
            emoticonDataDir = spriteDir;
            legacySpriteDir = hasRoot ? Path.Combine(localRoot, "Spr", "Emoticon", "OldEmoticon", "Img") : null;
        }

        private static readonly Dictionary<string, EmotionAlias> AliasMap = BuildAliasMap();

        private static Dictionary<string, EmotionAlias> BuildAliasMap()
        {
            var names = new Dictionary<string, EmotionAlias>(StringComparer.OrdinalIgnoreCase)
            {
                { "Heart", new EmotionAlias("Heart", "SFX_Emoticon_Motion_Heart") },
                { "Respond", new EmotionAlias("Action", "SFX_Emoticon_Motion_Respond") },
                { "Music", new EmotionAlias("Note", "SFX_Emoticon_Motion_Music") },
                { "Twinkle", new EmotionAlias("Twinkle", "SFX_Emoticon_Motion_Twinkle") },
                // Official BA Emoticon_Upset uses Emoji_Balloon_N + Emoji_Anxiety.
                { "Upset", new EmotionAlias("Anxiety", "SFX_Emoticon_Motion_Upset") },
                { "Sweat", new EmotionAlias("Sweat", "SFX_Emoticon_Motion_Sweat") },
                { "Dot", new EmotionAlias(RuntimeDotKey, "SFX_Emoticon_Motion_Dot") },
                { "Chat", new EmotionAlias("Chat", "SFX_Emoticon_Motion_Chat") },
                { "Exclaim", new EmotionAlias("E", "SFX_Emoticon_Motion_Exclaim") },
                { "Surprise", new EmotionAlias("EQ", "SFX_Emoticon_Motion_Surprise") },
                { "Question", new EmotionAlias("Q", "SFX_Emoticon_Motion_Question") },
                { "Shy", new EmotionAlias("Shy", "SFX_Emoticon_Motion_Shy") },
                { "Angry", new EmotionAlias("Aggro", "SFX_Emoticon_Motion_Angry") },
                { "Steam", new EmotionAlias("Steam", "SFX_Emoticon_Motion_Steam") },
                { "Sigh", new EmotionAlias("Sigh", "SFX_Emoticon_Motion_Sigh") },
                { "Sad", new EmotionAlias("Sad", "SFX_Emoticon_Motion_Sad") },
                { "Bulb", new EmotionAlias("Bulb", "SFX_Emoticon_Motion_Bulb") },
                { "Tear", new EmotionAlias("Tear", "SFX_Emoticon_Motion_Tear") },
                { "Think", new EmotionAlias(RuntimeThinkKey, "SFX_Emoticon_Motion_Think") },
                { "Zzz", new EmotionAlias(RuntimeZzzKey, "SFX_Emoticon_Motion_Zzz") },
            };
            // Script aliases select the same animation and sound as the canonical name.
            foreach (var alias in ScenarioVocabulary.EmoticonAliases)
                names.Add(alias.Key, names[alias.Value]);
            return names;
        }

        private static readonly Dictionary<string, AudioClip> CachedClips = new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);
        private const string SpriteCacheScope = "EmoticonSprites";
        private static readonly Dictionary<string, DiskSprite> CachedDiskSprites =
            new Dictionary<string, DiskSprite>(StringComparer.OrdinalIgnoreCase);

        private bool playing;
        private AudioSource overrideAudioSource;
        private int audioVersion;
        private float activeAudioVolScale = 1f;
        private Coroutine audioCoroutine;
        private object activeOggLoadToken;
        private UnityWebRequest activeOggRequest;

        private EmoPlayback activePlayback;
        private readonly Dictionary<string, EmoPlayback> runtimeRoots =
            new Dictionary<string, EmoPlayback>(StringComparer.OrdinalIgnoreCase);

        public void EmoPlay(string emoticon)
        {
            if (string.IsNullOrEmpty(emoticon)) return;

            StopCurrentEmotion();
            if (!gameObject.activeInHierarchy) return;

            if (!AliasMap.TryGetValue(emoticon.Trim(), out var alias))
            {
                Debug.LogWarning($"[OldEmoticonScript] Emoticon not found: {emoticon}");
                return;
            }

            var clip = GetEmoticon(alias.ClipKey) ?? ProceduralScenarioAnimation.Emoticon(alias.ClipKey);
            audioCoroutine = StartCoroutine(PlayEmotionAudio(alias.ClipKey, alias.AudioResourceName, GetEmotionVolumeScale(alias.ClipKey)));
            if (clip == null) return;
            var playback = EnsurePlayback(clip);
            if (playback == null) return;

            var root = playback.Root;
            root.transform.localPosition = Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = Vector3.one;
            EnsureEmoticonRenderOrder(root.transform);

            root.SetActive(true);
            activePlayback = playback;
            playback.Begin();
            playing = true;
        }

        public void StopAndHide()
        {
            StopCurrentEmotion();
        }

        /// <summary>
        /// Ensures emoticon sprites always draw above all character layers (sortingOrder >= 1200)
        /// and inner icons always draw strictly in front of Balloon_N / Balloon_T.
        /// </summary>
        private static void EnsureEmoticonRenderOrder(Transform targetTf)
        {
            if (targetTf == null) return;

            var renderers = targetTf.GetComponentsInChildren<SpriteRenderer>(true);
            if (renderers == null || renderers.Length == 0) return;

            var hasBalloon = false;
            for (var i = 0; i < renderers.Length; i++)
            {
                if (IsBalloonRenderer(renderers[i]))
                {
                    hasBalloon = true;
                    break;
                }
            }

            var iconIndex = 0;
            for (var i = 0; i < renderers.Length; i++)
            {
                var sr = renderers[i];
                if (sr == null) continue;

                var isBalloon = IsBalloonRenderer(sr);
                if (hasBalloon && isBalloon)
                {
                    sr.sortingOrder = EmoticonBaseSortingOrder;
                    var lp = sr.transform.localPosition;
                    if (Mathf.Abs(lp.z) > 1e-4f)
                    {
                        sr.transform.localPosition = new Vector3(lp.x, lp.y, 0f);
                    }
                }
                else
                {
                    sr.sortingOrder = EmoticonBaseSortingOrder + (hasBalloon ? 1 : 0) + iconIndex;
                    iconIndex++;
                    if (hasBalloon)
                    {
                        var lp = sr.transform.localPosition;
                        if (lp.z > -0.05f)
                        {
                            sr.transform.localPosition = new Vector3(lp.x, lp.y, -0.05f);
                        }
                    }
                }
            }
        }

        private static bool IsBalloonRenderer(SpriteRenderer sr)
        {
            if (sr == null) return false;
            if (sr.gameObject.name.IndexOf("Balloon", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return sr.sprite != null && sr.sprite.name.IndexOf("Balloon", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool CanPlayAudioSource(AudioSource audioSource)
        {
            return audioSource != null && audioSource.enabled && audioSource.gameObject.activeInHierarchy;
        }

        private static float ResolveSeGlobalVolume()
        {
            if (cachedSoundEffect == null)
            {
                cachedSoundEffect = Object.FindObjectOfType<ArisStudio.Sound.SoundEffect>(true);
            }

            if (cachedSoundEffect != null)
            {
                return Mathf.Clamp01(cachedSoundEffect.GlobalVolume);
            }

            return PlayerPrefs.HasKey(SeVolumePrefKey)
                ? Mathf.Clamp01(PlayerPrefs.GetFloat(SeVolumePrefKey))
                : 1f;
        }

        private static float ComputeEffectiveEmoticonGain(float volScale)
        {
            if (ArisStudio.Sound.SoundFactory.MasterMuted || ArisStudio.Sound.SoundFactory.SeMuted)
            {
                return 0f;
            }

            var seGlobalVolume = ResolveSeGlobalVolume();
            return ArisStudio.Sound.SoundFactory.ComputeEffectiveSeGain(seGlobalVolume * volScale);
        }

        private void Update()
        {
            if (overrideAudioSource != null && overrideAudioSource.isPlaying)
            {
                var muted = ArisStudio.Sound.SoundFactory.MasterMuted || ArisStudio.Sound.SoundFactory.SeMuted;
                overrideAudioSource.mute = muted;
                overrideAudioSource.volume = muted ? 0f : ComputeEffectiveEmoticonGain(activeAudioVolScale);
            }

            if (!playing) return;

            if (activePlayback != null)
            {
                activePlayback.Tick(VideoExportController.ScenarioScaledDelta);
                if (activePlayback.Finished)
                {
                    FinishPlayback();
                }
            }
        }

        private void FinishPlayback()
        {
            if (activePlayback != null)
            {
                activePlayback.End();
                activePlayback = null;
            }

            HideRuntimeRoots();
            playing = false;
        }

        private void ReleaseActiveOggLoad()
        {
            if (activeOggLoadToken != null)
            {
                ArisStudio.Sound.SoundFactory.EndGlobalDynamicAudioLoad(activeOggLoadToken);
                activeOggLoadToken = null;
            }
            if (activeOggRequest != null)
            {
                var req = activeOggRequest;
                activeOggRequest = null;
                try { req.Abort(); } catch { }
                try { req.Dispose(); } catch { }
            }
        }

        private void OnDisable()
        {
            StopCurrentEmotion();
        }

        private void OnDestroy()
        {
            ReleaseActiveOggLoad();
        }

        private void StopCurrentEmotion()
        {
            audioVersion++;
            ReleaseActiveOggLoad();
            if (audioCoroutine != null)
            {
                StopCoroutine(audioCoroutine);
                audioCoroutine = null;
            }
            if (activePlayback != null)
            {
                activePlayback.End();
                activePlayback = null;
            }

            HideRuntimeRoots();
            HideLegacySceneChildren();

            if (overrideAudioSource != null && overrideAudioSource.isPlaying)
            {
                overrideAudioSource.Stop();
            }

            playing = false;
        }

        private void HideRuntimeRoots()
        {
            foreach (var pair in runtimeRoots)
            {
                if (pair.Value.Root != null && pair.Value.Root.activeSelf)
                {
                    pair.Value.Root.SetActive(false);
                }
            }
        }

        private void HideLegacySceneChildren()
        {
            for (var i = 0; i < transform.childCount; i++)
            {
                var child = transform.GetChild(i);
                if (child == null) continue;
                if (IsRuntimeRoot(child.gameObject)) continue;
                if (child.gameObject.activeSelf)
                {
                    child.gameObject.SetActive(false);
                }
            }
        }

        private bool IsRuntimeRoot(GameObject go)
        {
            foreach (var pair in runtimeRoots)
            {
                if (pair.Value.Root == go) return true;
            }
            return false;
        }

        private void EnsureOverrideAudioSource()
        {
            if (overrideAudioSource != null) return;

            overrideAudioSource = GetComponent<AudioSource>();
            if (overrideAudioSource == null)
            {
                overrideAudioSource = gameObject.AddComponent<AudioSource>();
            }
            overrideAudioSource.playOnAwake = false;
            overrideAudioSource.loop = false;
            overrideAudioSource.spatialBlend = 0f;
        }

        private static AudioClip TryLoadWav(string path, string resourceName)
        {
            try
            {
                using var reader = new BinaryReader(File.OpenRead(path));
                return ReadEmoticonWav(reader, resourceName);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        // AssetWorker emits short PCM16 WAVs. RIFF may also contain padded metadata chunks.
        private static AudioClip ReadEmoticonWav(BinaryReader reader, string name)
        {
            var stream = reader.BaseStream;
            if (stream.Length < 44 || stream.Length > 2 * 1024 * 1024 ||
                reader.ReadUInt32() != 0x46464952 || reader.ReadUInt32() != stream.Length - 8 ||
                reader.ReadUInt32() != 0x45564157) return null; // RIFF ... WAVE

            int channels = 0, rate = 0;
            while (stream.Position + 8 <= stream.Length)
            {
                var id = reader.ReadUInt32();
                var size = reader.ReadUInt32();
                var next = stream.Position + size + (size & 1);
                if (next > stream.Length) return null;
                if (id == 0x20746d66) // fmt
                {
                    if (size < 16 || channels != 0 || reader.ReadUInt16() != 1) return null;
                    channels = reader.ReadUInt16();
                    rate = reader.ReadInt32();
                    if ((channels != 1 && channels != 2) || rate < 8000 || rate > 192000 ||
                        reader.ReadInt32() != rate * channels * 2 || reader.ReadUInt16() != channels * 2 ||
                        reader.ReadUInt16() != 16) return null;
                }
                else if (id == 0x61746164) // data
                {
                    if (channels == 0 || size == 0 || size % (channels * 2) != 0) return null;
                    var samples = new float[size / 2];
                    for (int i = 0; i < samples.Length; i++)
                        samples[i] = reader.ReadInt16() / 32768f;
                    var clip = AudioClip.Create(name, samples.Length / channels, channels, rate, false);
                    if (clip != null && clip.SetData(samples, 0)) return clip;
                    RuntimeAssetRegistry.DestroyUnityObject(clip);
                    return null;
                }
                stream.Position = next;
            }
            return null;
        }

        private static float GetEmotionVolumeScale(string targetChildName)
        {
            if (string.IsNullOrEmpty(targetChildName)) return 1f;
            if (targetChildName.Equals("Aggro", StringComparison.OrdinalIgnoreCase) ||
                targetChildName.Equals("Angry", StringComparison.OrdinalIgnoreCase) ||
                targetChildName.Equals("SFX_Emoticon_Motion_Angry", StringComparison.OrdinalIgnoreCase))
            {
                return 0.65f;
            }
            return 1f;
        }

        private IEnumerator PlayEmotionAudio(string clipKey, string audioResourceName, float volumeScale)
        {
            if (string.IsNullOrEmpty(emoticonSoundDir) || string.IsNullOrEmpty(audioResourceName)) yield break;
            if (!CachedClips.TryGetValue(audioResourceName, out var clip) || clip == null)
            {
                // Resolve both extensions in Extra before considering even a WAV in Data.
                foreach (var location in SafePathResolver.MediaLocations(audioResourceName, emoticonSoundDir))
                {
                    // PCM stays synchronous so live playback and export start on the triggering frame.
                    if (SafePathResolver.TryResolveUnderRoot(location.root, location.name + ".wav", out var path) &&
                        File.Exists(path))
                        clip = TryLoadWav(path, audioResourceName);
                    if (clip != null) break;

                    if (!SafePathResolver.TryResolveUnderRoot(location.root, location.name + ".ogg",
                            out var uri, out var oggPath, out _) || !File.Exists(oggPath)) continue;

                    var version = audioVersion;
                    var scope = RuntimeAssetRegistry.Shared.GetScopeVersion(SoundCacheScope);
                    var loadToken = ArisStudio.Sound.SoundFactory.BeginGlobalDynamicAudioLoad();
                    activeOggLoadToken = loadToken;
                    try
                    {
                        using var request = UnityWebRequestMultimedia.GetAudioClip(uri, AudioType.OGGVORBIS);
                        activeOggRequest = request;
                        try
                        {
                            yield return request.SendWebRequest();
                        }
                        finally
                        {
                            if (ReferenceEquals(activeOggRequest, request)) activeOggRequest = null;
                        }
                        if (request.result == UnityWebRequest.Result.Success)
                            clip = DownloadHandlerAudioClip.GetContent(request);
                        if (version != audioVersion || !RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(SoundCacheScope, scope))
                        {
                            RuntimeAssetRegistry.DestroyUnityObject(clip);
                            yield break;
                        }
                        if (clip != null) break;
                    }
                    finally
                    {
                        if (ReferenceEquals(activeOggLoadToken, loadToken)) activeOggLoadToken = null;
                        ArisStudio.Sound.SoundFactory.EndGlobalDynamicAudioLoad(loadToken);
                    }
                }
                if (clip == null) yield break;

                // Other characters may have finished decoding the same OGG while we waited.
                if (CachedClips.TryGetValue(audioResourceName, out var existing) && existing != null)
                {
                    RuntimeAssetRegistry.DestroyUnityObject(clip);
                    clip = existing;
                }
                else
                {
                    RuntimeAssetRegistry.Shared.RegisterOrReplaceObject(SoundCacheScope, audioResourceName, clip);
                    CachedClips[audioResourceName] = clip;
                }
            }

            EnsureOverrideAudioSource();
            if (!CanPlayAudioSource(overrideAudioSource)) yield break;

            var volScale = Mathf.Approximately(volumeScale, 1f)
                ? GetEmotionVolumeScale(audioResourceName)
                : volumeScale;
            activeAudioVolScale = volScale;

            var effectiveGain = ComputeEffectiveEmoticonGain(volScale);
            var muted = ArisStudio.Sound.SoundFactory.MasterMuted || ArisStudio.Sound.SoundFactory.SeMuted;
            overrideAudioSource.mute = muted;
            overrideAudioSource.volume = effectiveGain;

            if (!muted && effectiveGain > 0f)
            {
                overrideAudioSource.PlayOneShot(clip, 1f);
            }

            if (effectiveGain > 0f)
            {
                ArisStudio.Sound.OfflineAudioMixer.PlayOneShotDirect(
                    "emo:" + clipKey,
                    clip,
                    effectiveGain,
                    overrideAudioSource.pitch);
            }
        }

        // A disabled character may still own roots. Hide them before releasing shared sprites,
        // since Destroy is deferred until the end of the frame in the player.
        private static void ReleaseRuntimeRoots(string spriteName = null)
        {
            foreach (var player in Object.FindObjectsOfType<OldEmoticonScript>(true))
            {
                foreach (var playback in new List<EmoPlayback>(player.runtimeRoots.Values))
                {
                    if (spriteName != null && !Array.Exists(playback.Clip.nodes, n => n.spriteName == spriteName))
                        continue;

                    if (playback == player.activePlayback) player.FinishPlayback();
                    player.runtimeRoots.Remove(playback.Clip.key);
                    RuntimeAssetRegistry.DestroyUnityObject(playback.Root);
                }
            }
        }

        private sealed class DiskSprite
        {
            public readonly string Path;
            public readonly byte[] Bytes;
            public readonly Sprite Sprite;

            public DiskSprite(string path, byte[] bytes, Sprite sprite)
            {
                Path = path;
                Bytes = bytes;
                Sprite = sprite;
            }
        }

        private static readonly byte[] PngHeader = { 137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82 };
        private static readonly byte[] PngEnd = { 0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130 };

        private static DiskSprite LoadSpriteFromDirectory(string directory, string[] names, DiskSprite cached,
            bool publicFallback = false)
        {
            if (string.IsNullOrEmpty(directory)) return null;
            foreach (var name in names)
            {
                string path;
                if (publicFallback)
                {
                    if (!SafePathResolver.TryPublicEffect(directory, name, out path)) continue;
                }
                else
                {
                    path = Path.Combine(directory, name);
                    if (!File.Exists(path)) continue;
                }

                Texture2D texture = null;
                Sprite sprite = null;
                try
                {
                    var bytes = File.ReadAllBytes(path);
                    if (cached != null && cached.Sprite != null && cached.Sprite.texture != null &&
                        cached.Path == path && bytes.AsSpan().SequenceEqual(cached.Bytes))
                        return cached;

                    // Reject incomplete installs before invoking the native decoder.
                    if (bytes.Length < 45 || !bytes.AsSpan().StartsWith(PngHeader) ||
                        !bytes.AsSpan().EndsWith(PngEnd)) continue;

                    texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    if (!texture.LoadImage(bytes)) continue;
                    texture.name = Path.GetFileNameWithoutExtension(path);
                    texture.wrapMode = TextureWrapMode.Clamp;
                    texture.filterMode = FilterMode.Bilinear;
                    sprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height),
                        new Vector2(0.5f, 0.5f), PixelsPerUnit);
                    if (sprite != null) return new DiskSprite(path, bytes, sprite);
                }
                catch (Exception)
                {
                    // Unreadable or damaged PNGs can be replaced while the session is running.
                }
                finally
                {
                    if (sprite == null) RuntimeAssetRegistry.DestroyUnityObject(texture);
                }
            }
            return null;
        }

        private static Sprite ResolveSprite(string spriteName)
        {
            // Workers may use the PNG stem (Emoticon_*) or its original Emoji_* alias.
            var canonical = spriteName.StartsWith("Emoticon_", StringComparison.Ordinal)
                ? "Emoji_" + spriteName.Substring("Emoticon_".Length) : spriteName;
            if (!SpritePngMap.TryGetValue(canonical, out var mapped)) return null;
            var stem = spriteName.Substring(spriteName.IndexOf('_') + 1);
            var alternate = mapped == canonical + ".png" ? "Emoticon_" + stem + ".png" : canonical + ".png";
            var names = new[] { mapped, stem + ".png", alternate };

            CachedDiskSprites.TryGetValue(spriteName, out var cached);
            var loaded = LoadSpriteFromDirectory(extraSpriteDir, names, cached) ??
                         LoadSpriteFromDirectory(emoticonDataDir, names, cached) ??
                         LoadSpriteFromDirectory(legacySpriteDir, names, cached) ??
                         LoadSpriteFromDirectory(emoticonDataDir, names, cached, publicFallback: true);
            if (loaded == cached) return cached?.Sprite;

            if (cached != null) ReleaseRuntimeRoots(spriteName);
            var registry = RuntimeAssetRegistry.Shared;
            registry.RegisterOrReplaceObject(SpriteCacheScope, spriteName, loaded?.Sprite);
            registry.RegisterOrReplaceObject(SpriteCacheScope, spriteName + ".png", loaded?.Sprite.texture);
            if (loaded == null) CachedDiskSprites.Remove(spriteName);
            else CachedDiskSprites[spriteName] = loaded;
            return loaded?.Sprite;
        }

        private EmoPlayback EnsurePlayback(EmoClip clip)
        {
            // Recheck each distinct PNG once per trigger, even when the hierarchy is cached.
            var sprites = new Dictionary<string, Sprite>(StringComparer.Ordinal);
            foreach (var node in clip.nodes)
            {
                if (sprites.ContainsKey(node.spriteName)) continue;
                var sprite = ResolveSprite(node.spriteName);
                if (sprite == null) return null;
                sprites.Add(node.spriteName, sprite);
            }

            if (runtimeRoots.TryGetValue(clip.key, out var existing))
            {
                if (existing.Clip == clip && existing.Root != null) return existing;
                // A late install can change the layout even if all PNGs are identical.
                RuntimeAssetRegistry.DestroyUnityObject(existing.Root);
            }

            var playback = new EmoPlayback(clip, transform, sprites);
            runtimeRoots[clip.key] = playback;
            return playback;
        }

        private static readonly Dictionary<string, string> SpritePngMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Emoji_Action", "Emoticon_Action.png" },
            { "Emoji_Aggro", "Emoticon_Aggro.png" },
            { "Emoji_Anxiety", "Emoticon_Anxiety.png" },
            { "Emoji_Balloon_N", "Emoticon_Balloon_N.png" },
            { "Emoji_Balloon_T", "Emoticon_Balloon_T.png" },
            { "Emoji_Bulb_1", "Emoji_Bulb_1.png" },
            { "Emoji_Bulb_2", "Emoji_Bulb_2.png" },
            { "Emoji_Chat", "Emoticon_Chat.png" },
            { "Emoji_Exclamation", "Emoticon_Exclamation.png" },
            { "Emoji_ExclamationMark", "Emoticon_ExclamationMark.png" },
            { "Emoji_Heart", "Emoticon_Heart.png" },
            { "Emoji_Ice_M", "Emoticon_Ice_M.png" },
            { "Emoji_Idea", "Emoticon_Idea.png" },
            { "Emoji_Note", "Emoticon_Note.png" },
            { "Emoji_Question", "Emoticon_Question.png" },
            { "Emoji_QuestionMark", "Emoticon_QuestionMark.png" },
            { "Emoji_Sad", "Emoji_Sad.png" },
            { "Emoji_Shy", "Emoticon_Shy.png" },
            { "Emoji_Sigh", "Emoji_Sigh.png" },
            { "Emoji_Steam", "Emoji_Steam.png" },
            { "Emoji_Sweat_1", "Emoticon_Sweat_1.png" },
            { "Emoji_Sweat_2", "Emoticon_Sweat_2.png" },
            { "Emoji_Tear_1", "Emoji_Tear_1.png" },
            { "Emoji_Tear_2", "Emoji_Tear_2.png" },
            { "Emoji_Twinkle", "Emoticon_Twinkle.png" },
            { "Emoji_Zzz", "Emoji_Zzz.png" },
        };

        private sealed class EmoPlayback
        {
            private sealed class Binding
            {
                public int Index;
                public Transform Node;
                public SpriteRenderer Renderer;
                public Binding Parent;
                public AnimationCurve PosX, PosY, ScaleX, ScaleY, EulerZ, Alpha;
                public float CurrentAlpha;
                public bool Hidden;

                public void Bind(Track track)
                {
                    // Older exports flagged entire tracks as stepped for a single infinite tangent.
                    var curve = BuildCurve(track.keys);
                    switch (track.prop)
                    {
                        case "LocalPosX": PosX = curve; break;
                        case "LocalPosY": PosY = curve; break;
                        case "LocalScaleX": ScaleX = curve; break;
                        case "LocalScaleY": ScaleY = curve; break;
                        case "LocalEulerZ": EulerZ = curve; break;
                        case "Alpha": Alpha = curve; break;
                    }
                }
            }

            public readonly GameObject Root;
            public readonly EmoClip Clip;
            private readonly List<Binding> bindings = new List<Binding>();
            private float elapsed;
            public bool Finished { get; private set; }

            public EmoPlayback(EmoClip clip, Transform owner, Dictionary<string, Sprite> sprites)
            {
                Clip = clip;
                Root = new GameObject("OfficialEmo_" + clip.key);
                Root.SetActive(false);
                Root.transform.SetParent(owner, false);

                // The library validates the hierarchy. Bind parents first for single-pass alpha and hide.
                var byIndex = new Binding[clip.nodes.Length];
                while (bindings.Count < byIndex.Length)
                {
                    for (var i = 0; i < byIndex.Length; i++)
                    {
                        if (byIndex[i] != null) continue;
                        var node = clip.nodes[i];
                        var parent = node.parentIndex < 0 ? null : byIndex[node.parentIndex];
                        if (node.parentIndex >= 0 && parent == null) continue;

                        var pivot = new GameObject("n_" + i).transform;
                        pivot.SetParent(parent?.Node ?? Root.transform, false);
                        var image = new GameObject(node.spriteName + "_" + i).transform;
                        image.SetParent(pivot, false);
                        image.localPosition = new Vector3(node.pivotX * PxToWorld, node.pivotY * PxToWorld, 0f);
                        var renderer = image.gameObject.AddComponent<SpriteRenderer>();
                        var sprite = renderer.sprite = sprites[node.spriteName];
                        if (node.width > 0 && node.height > 0)
                        {
                            var spriteW = sprite.rect.width / sprite.pixelsPerUnit;
                            var spriteH = sprite.rect.height / sprite.pixelsPerUnit;
                            if (spriteW > 1e-4f && spriteH > 1e-4f)
                                image.localScale = new Vector3(node.width * PxToWorld / spriteW,
                                    node.height * PxToWorld / spriteH, 1f);
                        }

                        var binding = new Binding { Index = i, Node = pivot, Renderer = renderer, Parent = parent };
                        if (node.tracks != null)
                            foreach (var track in node.tracks) binding.Bind(track);
                        bindings.Add(binding);
                        byIndex[i] = binding;
                    }
                }
            }

            public void Begin()
            {
                elapsed = 0f;
                Finished = false;
                Sample(0f);
            }

            public void Tick(float deltaTime)
            {
                if (Finished) return;
                elapsed += deltaTime;
                Sample(Mathf.Min(elapsed, Clip.duration));
                Finished = elapsed >= Clip.duration;
            }

            public void End()
            {
                foreach (var b in bindings)
                {
                    if (b.Node == null) continue;
                    var data = Clip.nodes[b.Index];
                    b.Node.localPosition = new Vector3(data.initX * PxToWorld, data.initY * PxToWorld, 0f);
                    b.Node.localScale = new Vector3(data.initScaleX, data.initScaleY, 1f);
                    b.Node.localRotation = Quaternion.Euler(0f, 0f, data.initRotZ);
                    if (b.Renderer != null)
                    {
                        b.Renderer.color = Color.white;
                        b.Renderer.enabled = true;
                    }
                    b.Hidden = false;
                }
                Finished = true;
            }

            private void Sample(float time)
            {
                foreach (var b in bindings)
                {
                    if (b.Node == null) continue;
                    var data = Clip.nodes[b.Index];
                    float x, y, sx, sy, angle, alpha;
                    if (Clip.procedural)
                    {
                        ProceduralScenarioAnimation.SampleEmoticon(Clip, b.Index, time,
                            out x, out y, out sx, out sy, out angle, out alpha);
                    }
                    else
                    {
                        x = b.PosX?.Evaluate(time) ?? data.initX;
                        y = b.PosY?.Evaluate(time) ?? data.initY;
                        sx = b.ScaleX?.Evaluate(time) ?? data.initScaleX;
                        sy = b.ScaleY?.Evaluate(time) ?? data.initScaleY;
                        angle = b.EulerZ?.Evaluate(time) ?? data.initRotZ;
                        alpha = b.Alpha?.Evaluate(time) ?? data.initAlpha;
                    }

                    b.Node.localPosition = new Vector3(x * PxToWorld, y * PxToWorld, 0f);
                    b.Node.localScale = new Vector3(sx, sy, 1f);
                    b.Node.localRotation = Quaternion.Euler(0f, 0f, angle);
                    b.CurrentAlpha = Mathf.Clamp01(alpha) * (b.Parent?.CurrentAlpha ?? 1f);
                    if (b.Renderer == null) continue;
                    b.Renderer.color = new Color(1f, 1f, 1f, b.CurrentAlpha);
                    // Both zero (legacy) and -1 mean no early hide.
                    var hidden = (b.Parent != null && b.Parent.Hidden) ||
                                 (data.hideAt > 0f && time >= data.hideAt - 0.0001f);
                    if (hidden != b.Hidden)
                    {
                        b.Hidden = hidden;
                        b.Renderer.enabled = !hidden;
                    }
                }
            }
        }
    }
}
