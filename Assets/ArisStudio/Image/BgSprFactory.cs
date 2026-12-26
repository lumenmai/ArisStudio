using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using ArisStudio.Core;
using ArisStudio.ScreenEffect;
using Spine;
using Spine.Unity;
using UnityEngine;
using UnityEngine.Networking;

namespace ArisStudio.Image
{
    [Serializable]
    public class L2dTimelineData
    {
        public string lobby;
        public float duration;
        public float uiHideAt = -1f;
        public float uiShowAt = -1f;
        public List<L2dSpineClipData> spineClips = new List<L2dSpineClipData>();
        public List<L2dSfxClipData> sfxClips = new List<L2dSfxClipData>();
    }

    [Serializable]
    public class L2dSpineClipData
    {
        public string target;   // "scene" or "home"
        public string anim;     // e.g. "Start_Idle_01", "Idle_01"
        public float start;
        public float duration;
        public bool loop;
        public float clipIn;
        public float timeScale = 1f;
        public bool customDuration;
        public float mixDuration;
    }

    [Serializable]
    public class L2dSfxClipData
    {
        public string clip;     // e.g. "SE_Phone_01"
        public float start;
        public float volume = 1f;
        public float pitch = 1f;
    }

    public class BgSprFactory : MonoBehaviour, ISnappableStageModule
    {
        private const string BgSprAssetScope = "BgSpr";
        private const float CompanionBgZOffset = 0.1f;
        private const float CompanionSceneBaseZOffset = -0.1f;
        private const float CompanionSceneLayerZStep = 0.02f;

        private static readonly MethodInfo SkeletonDataAssetInitWithDataMethod =
            typeof(SkeletonDataAsset).GetMethod("InitializeWithData", BindingFlags.Instance | BindingFlags.NonPublic);

        public DebugConsole debugConsole;
        public Spr.SprFactory sprFactory;

        private string l2dDataPath;
        private string spineBgDataPath;
        private string sprDataPath;

        private GameObject bgSprBase;
        private GameObject bgSprTransformPivot;
        private GameObject l2dBackdropGo;
        private Material l2dBackdropMaterial;
        private Material bgSprTemplateMaterial;
        private Sound.SoundFactory soundFactory;
        private Action<bool> onL2dHideUiChanged;
        private int sessionVersion;
        private bool autoBgmEnabled = true;
        private bool autoVoiceEnabled = true;
        private int lastViewportWidth;
        private int lastViewportHeight;
        private Rect lastViewportSafeArea;
        private float lastCamAspect;
        private float lastCamOrthoSize;
        private Vector2 bgTransformOffset = Vector2.zero;
        private float bgTransformScaleMul = 1f;

        private const float DefaultMoveDuration = 0.5f;
        private const float DefaultScaleDuration = 0.5f;
        private const float TalkToIdleMixDuration = 0.8f;
        private const float ShortOverlayMaxDuration = 0.15f;
        private const float PatOverlayMixDuration = 0.2f;
        private const float PatMotionFrequencyHz = 0.35f;
        private const float PatEaseInDuration = 0.35f;
        private const float AutoFrameRefScale = 0.01f;
        private const float AutoFrameOverscan = 1.03f;
        private const float CamViewHeight = 20f;
        private const float CamViewWidth = 20f * 16f / 9f;

        private static readonly int FillPhaseProp = Shader.PropertyToID("_FillPhase");
        private static readonly Vector3 BgSprBasePosition = new Vector3(0f, 10.8f, 5.0f);
        private static readonly string[] DefaultIdleCandidates = { "Idle_01", "Start_Idle_01", "Idle", "00" };
        private static readonly string[] DefaultSpineBgIdleCandidates = { "Idle_01", "Idle_00", "Idle", "00" };

        private sealed class CompositeBgSprHandle : IDisposable
        {
            public readonly List<SpineAssetHandle> SkeletonHandles = new List<SpineAssetHandle>();
            public readonly List<UnityEngine.Object> ExtraObjects = new List<UnityEngine.Object>();
            public Action BeforeDispose;
            private bool disposed;

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;

                try
                {
                    BeforeDispose?.Invoke();
                }
                catch
                {
                    // Ignore teardown callback exceptions while releasing resources.
                }
                BeforeDispose = null;

                for (var i = 0; i < SkeletonHandles.Count; i++)
                {
                    SkeletonHandles[i]?.Dispose();
                }
                SkeletonHandles.Clear();

                for (var i = 0; i < ExtraObjects.Count; i++)
                {
                    RuntimeAssetRegistry.DestroyUnityObject(ExtraObjects[i]);
                }
                ExtraObjects.Clear();
            }
        }

        private sealed class CompanionSkeleton
        {
            public string stem;
            public GameObject gameObject;
            public SkeletonAnimation skeletonAnimation;
            public string defaultAnim;
            public string entryAnim;
            public float zOffset;
        }

        private sealed class CachedVoiceDirFiles
        {
            public readonly Dictionary<string, string> BestRelPathByStem =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, SortedDictionary<int, string>> MultiPartsByPrefix =
                new Dictionary<string, SortedDictionary<int, string>>(StringComparer.OrdinalIgnoreCase);
        }

        // Each row is the transform path from a scenario wrapper to one SkeletonAnimation.
        // The same skel can occur in different wrappers with different target bindings.
#pragma warning disable 0649
        [Serializable]
        private sealed class FramingTable { public PrefabFraming[] entries; }

        [Serializable]
        private sealed class PrefabFraming
        {
            public string skeleton, prefabName;
            public float mostWideScale, mostNarrowScale;
            public string[] scaleTransforms;
            public string asset;
            public bool ambiguous;
            public float wideScale;
            public float narrowScale;
            public int aspectNode;
            public FramingNode[] nodes;
        }

        [Serializable]
        private sealed class FramingNode
        {
            public string name;
            public Vector3 position;
            public Vector3 scale;
        }
#pragma warning restore 0649

        private static readonly OfficialTableLoader.Cache<Dictionary<string, PrefabFraming>> FramingByAsset =
            new OfficialTableLoader.Cache<Dictionary<string, PrefabFraming>>("spine_bg_framing_table.json",
                LoadFramingTable, new Dictionary<string, PrefabFraming>(StringComparer.OrdinalIgnoreCase));

        private static bool IsFiniteTransform(Vector3 value) =>
            float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);

        private static Dictionary<string, PrefabFraming> LoadFramingTable(string text)
        {
            var table = JsonUtility.FromJson<FramingTable>(text);
            if (table?.entries == null || table.entries.Length == 0)
                throw new InvalidDataException("No SpineBG framing rows.");

            var result = new Dictionary<string, PrefabFraming>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in table.entries)
            {
                if (row?.nodes == null || row.aspectNode < 0 || row.aspectNode >= row.nodes.Length)
                    throw new InvalidDataException("Invalid SpineBG transform path.");
                foreach (var node in row.nodes)
                    if (string.IsNullOrWhiteSpace(node?.name) || !IsFiniteTransform(node.position) ||
                        !IsFiniteTransform(node.scale) || node.scale.x == 0 || node.scale.y == 0)
                        throw new InvalidDataException("Invalid SpineBG transform.");

                // The worker resolves the target by Transform ID. Names may include off-path siblings.
                if (!string.IsNullOrEmpty(row.skeleton))
                {
                    if (row.prefabName != row.nodes[0].name || row.skeleton != row.nodes[row.nodes.Length - 1].name ||
                        row.scaleTransforms == null || Array.IndexOf(row.scaleTransforms, row.nodes[row.aspectNode].name) < 0)
                        throw new InvalidDataException("Invalid SpineBG aspect binding.");
                    row.asset = row.skeleton;
                    row.wideScale = row.mostWideScale;
                    row.narrowScale = row.mostNarrowScale;
                }
                if (string.IsNullOrWhiteSpace(row.asset) || !float.IsFinite(row.wideScale) ||
                    !float.IsFinite(row.narrowScale) || row.wideScale <= 0 || row.narrowScale <= 0)
                    throw new InvalidDataException("Invalid SpineBG framing.");

                // A partial install may contain just one of the two known wrappers.
                var ambiguous = row.ambiguous || result.ContainsKey(row.asset) ||
                    row.asset.Equals("CH0233_BG", StringComparison.OrdinalIgnoreCase) ||
                    row.asset.Equals("SC12000_01", StringComparison.OrdinalIgnoreCase);
                result[row.asset] = ambiguous ? null : row;
            }
            return result;
        }

        private sealed class BgSprEntry
        {
            public GameObject gameObject;
            public SkeletonAnimation skeletonAnimation;
            public GameObject introSceneGo;
            public SkeletonAnimation introSceneAnimation;
            public string introSceneAnim;
            public CompanionSkeleton bgLayer;
            public readonly List<CompanionSkeleton> sceneLayers = new List<CompanionSkeleton>();
            public CompositeBgSprHandle assetHandle;
            public Spine.AnimationState.TrackEntryEventDelegate spineEventHandler;
            public Vector3 baseLocalPosition;
            public Vector3 baseLocalScale;
            public Vector3 moveTargetLocalPos;
            public Vector3 scaleTargetLocalScale = Vector3.one;
            public bool autoFrame;
            public PrefabFraming framing;
            public Transform aspectRoot;
            public bool playSc11000IntroEffects;
            public Action reloadParticles;
            public Vector2 boundsSize;
            public Vector3 localCenterOffset;
            public Vector2 userOffset;
            public float userScale = 1f;
            public string defaultIdleAnim;
            public string entryAnim;
            public bool hasExplicitLoadAnim;
            public bool isSpineBg;
            public string assetKey;
            public string boundBgm;
            public string initialBoundBgm;
            public string initialSkinName;
            public L2dTimelineData timelineData;
            public bool allowSpineVoiceEvents;
            public int? activeVoicePartFilter;
            public bool timelinePlaying;
            public bool timelineHideUiPermanent;
            public string lastSpineVoiceToken;
            public float lastSpineVoiceTime = -10f;
            public readonly Dictionary<string, List<string>> boundVoices = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, bool> voiceEventTokenCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            public Coroutine moveCoroutine;
            public Coroutine scaleCoroutine;
            public Coroutine introCoroutine;
            public int animVersion;
            public bool patMotionActive;
            public float patMotionElapsed;
            public int patBodyTrack = -1;
            public int patFaceTrack = -1;
            // A TrackEntry can be pooled. Forget interaction overlays when Spine disposes them.
            public readonly HashSet<Spine.TrackEntry> interactionOverlays = new HashSet<Spine.TrackEntry>();

            public Spine.TrackEntry InteractionOverlay(Spine.TrackEntry track)
            {
                if (track != null && interactionOverlays.Add(track))
                    track.Dispose += ForgetOverlay;
                return track;
            }

            private void ForgetOverlay(Spine.TrackEntry track) => interactionOverlays.Remove(track);
        }

        private readonly Dictionary<string, BgSprEntry> bgSprList = new Dictionary<string, BgSprEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly InFlightAssetLoads bgSprLoadTokens = new InFlightAssetLoads();
        internal bool IsBgSprLoading(string id) => bgSprLoadTokens.Contains(id);
        private readonly Dictionary<string, string> bgmMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private string activeL2dId;

        private string cachedVoiceRoot;
        private Dictionary<string, string> cachedVoiceSubdirs;
        private Dictionary<string, string> cachedVocJpSubdirs;
        private readonly Dictionary<string, CachedVoiceDirFiles> cachedVoiceDirFiles =
            new Dictionary<string, CachedVoiceDirFiles>(StringComparer.OrdinalIgnoreCase);

        public bool HasActiveTransition
        {
            get
            {
                foreach (var kv in bgSprList)
                {
                    var entry = kv.Value;
                    if (entry == null) continue;
                    if (entry.moveCoroutine != null ||
                        entry.scaleCoroutine != null ||
                        entry.timelinePlaying ||
                        entry.introCoroutine != null)
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        public void SnapActiveTransitionsToEnd()
        {
            foreach (var kv in bgSprList)
            {
                var entry = kv.Value;
                if (entry == null) continue;

                if (entry.moveCoroutine != null)
                {
                    StopCoroutine(entry.moveCoroutine);
                    entry.moveCoroutine = null;
                    if (entry.gameObject != null)
                    {
                        ApplyEntryPosition(entry, entry.moveTargetLocalPos);
                    }
                }

                if (entry.scaleCoroutine != null)
                {
                    StopCoroutine(entry.scaleCoroutine);
                    entry.scaleCoroutine = null;
                    if (entry.gameObject != null)
                    {
                        ApplyEntryScale(entry, entry.scaleTargetLocalScale);
                    }
                }

                if (entry.timelinePlaying || entry.introCoroutine != null)
                {
                    SkipTimelineForEntry(entry);
                }
            }

            SyncBackdropVisibility();
        }

        public void Configure(DebugConsole console, Spr.SprFactory spr, Sound.SoundFactory sound = null)
        {
            debugConsole = console;
            sprFactory = spr;
            soundFactory = sound;
            EnsureBgSprBase();
        }

        public void SetUiHideCallback(Action<bool> callback)
        {
            onL2dHideUiChanged = callback;
        }

        public void SetDataPath(string rootPath)
        {
            SetParticleDataRoot(rootPath);
            l2dDataPath = BuildPath(rootPath, "L2D");
            spineBgDataPath = BuildPath(l2dDataPath, "SpineBG");
            sprDataPath = BuildPath(rootPath, "Spr");
            InvalidateVoiceDirectoryCache();
            LoadBgmMap();
        }

        private readonly Dictionary<int, int> activePreloadsBySession = new Dictionary<int, int>();
        public bool HasPendingPreloads =>
            activePreloadsBySession.TryGetValue(sessionVersion, out var count) && count > 0;

        public void Initialize()
        {
            sessionVersion++;
            autoBgmEnabled = true;
            autoVoiceEnabled = true;
            activeL2dId = null;

            foreach (var kv in bgSprList)
            {
                if (kv.Value != null)
                {
                    kv.Value.animVersion++;
                    kv.Value.allowSpineVoiceEvents = false;
                    kv.Value.activeVoicePartFilter = null;
                    kv.Value.timelinePlaying = false;
                    // Stop only playback/transform coroutines so in-flight asset loaders can resume
                    // and dispose temporary Texture2D/CompositeBgSprHandle cleanly on sessionVersion mismatch.
                    StopEntryCoroutines(kv.Value);
                    UnbindEntrySpineEvents(kv.Value);
                    if (kv.Value.assetHandle == null)
                    {
                        DestroyUnmanagedEntryObjects(kv.Value);
                    }
                }
            }

            bgSprLoadTokens.Clear();
            bgSprList.Clear();
            RuntimeAssetRegistry.Shared.ClearScope(BgSprAssetScope);
            SetBgTransformOffset(Vector2.zero, 1f);
            SyncBackdropVisibility();
        }

        public bool HasLoadedBgSpr(string id)
        {
            return !string.IsNullOrEmpty(id) && bgSprList.TryGetValue(id, out var entry) && entry != null && entry.gameObject != null;
        }

        public void InvalidateLoadedBgSpr(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            bgSprLoadTokens.Invalidate(id);
            if (bgSprList.TryGetValue(id, out var entry))
            {
                bgSprList.Remove(id);
                if (string.Equals(activeL2dId, id, StringComparison.OrdinalIgnoreCase))
                {
                    activeL2dId = null;
                }
                if (entry != null)
                {
                    entry.animVersion++;
                    entry.allowSpineVoiceEvents = false;
                    entry.activeVoicePartFilter = null;
                    entry.timelinePlaying = false;
                    StopPatMotion(entry);
                    StopEntryCoroutines(entry);
                    UnbindEntrySpineEvents(entry);
                    RuntimeAssetRegistry.Shared.ReleaseKey(BgSprAssetScope, id);
                    if (entry.assetHandle == null)
                    {
                        DestroyUnmanagedEntryObjects(entry);
                    }
                    return;
                }
            }
            RuntimeAssetRegistry.Shared.ReleaseKey(BgSprAssetScope, id);
        }

        public void HideAllForHotPreview()
        {
            autoBgmEnabled = true;
            autoVoiceEnabled = true;
            foreach (var kv in bgSprList)
            {
                var entry = kv.Value;
                if (entry == null) continue;

                entry.animVersion++;
                entry.allowSpineVoiceEvents = false;
                entry.activeVoicePartFilter = null;
                entry.timelinePlaying = false;
                entry.userOffset = Vector2.zero;
                entry.userScale = 1f;
                entry.boundBgm = entry.initialBoundBgm;
                entry.boundVoices.Clear();
                StopPatMotion(entry);
                StopEntryCoroutines(entry);

                var skeleton = entry.skeletonAnimation != null ? entry.skeletonAnimation.Skeleton : null;
                if (skeleton != null)
                {
                    if (!string.IsNullOrEmpty(entry.initialSkinName) && skeleton.Data.FindSkin(entry.initialSkinName) != null)
                    {
                        skeleton.SetSkin(entry.initialSkinName);
                    }
                    else
                    {
                        var defaultSkin = skeleton.Data.DefaultSkin ?? skeleton.Data.FindSkin("default");
                        if (defaultSkin != null) skeleton.SetSkin(defaultSkin);
                    }
                    skeleton.SetSlotsToSetupPose();
                }

                if (entry.gameObject != null)
                {
                    ApplyEntryPosition(entry, entry.baseLocalPosition);
                    ApplyEntryScale(entry, entry.baseLocalScale);
                    entry.gameObject.SetActive(false);
                }

                SetBgLayerActive(entry, false);
                SetAllSceneLayersActive(entry, false);
            }

            activeL2dId = null;
            SetBgTransformOffset(Vector2.zero, 1f);
            SyncBackdropVisibility();
            onL2dHideUiChanged?.Invoke(false);
            soundFactory?.KeepL2dBgm();
            soundFactory?.StopL2dVoice();
        }

        /// <summary>
        /// 响应 ImageFactory 传来的 bg shake / scale / scroll 变换，同步驱动激活的 L2D / SpineBG。
        /// </summary>
        public void SetBgTransformOffset(Vector2 worldOffset, float scaleMul)
        {
            bgTransformOffset = worldOffset;
            bgTransformScaleMul = scaleMul == 0f ? 0f : Mathf.Max(0.01f, scaleMul);
            ApplyBgTransformToPivot();
        }

        private void ApplyBgTransformToPivot()
        {
            if (bgSprTransformPivot == null) return;
            bgSprTransformPivot.transform.localPosition = new Vector3(bgTransformOffset.x, bgTransformOffset.y, 0f);
            bgSprTransformPivot.transform.localScale = new Vector3(bgTransformScaleMul, bgTransformScaleMul, 1f);
        }

        private IEnumerator TrackPreloadSession(int loadSession, string id, long token, IEnumerator routine)
        {
            activePreloadsBySession.TryGetValue(loadSession, out var count);
            activePreloadsBySession[loadSession] = count + 1;
            try
            {
                while (routine.MoveNext()) yield return routine.Current;
            }
            finally
            {
                bgSprLoadTokens.Finish(id, token);
                if (activePreloadsBySession.TryGetValue(loadSession, out var current))
                {
                    if (current <= 1) activePreloadsBySession.Remove(loadSession);
                    else activePreloadsBySession[loadSession] = current - 1;
                }
            }
        }

        public void LoadBgSpr(string id, string name, float scale = 0f, string anim = null, string boundBgm = null)
        {
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name)) return;
            var s = sessionVersion;
            var token = bgSprLoadTokens.Begin(id);
            StartCoroutine(TrackPreloadSession(s, id, token, LoadAndCreateBgSprCoroutine(id, name, scale, anim, boundBgm, s, token)));
        }

        public void LoadSpineBg(string id, string name, float scale = 0f, string anim = null)
        {
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name)) return;
            var s = sessionVersion;
            var token = bgSprLoadTokens.Begin(id);
            StartCoroutine(TrackPreloadSession(s, id, token, LoadAndCreateSpineBgCoroutine(id, name, scale, anim, s, token)));
        }

        private static float GetViewport(out int width, out int height, out Rect safe)
        {
            var cam = Camera.main;
            var target = cam != null ? cam.targetTexture : null;
            width = Mathf.Max(1, target != null ? target.width : Screen.width);
            height = Mathf.Max(1, target != null ? target.height : Screen.height);
            safe = target != null || VideoExportController.HasFrameClock ? default : Screen.safeArea;
            return target == null && cam != null && cam.aspect > 0.001f ? cam.aspect : (float)width / height;
        }

        private static void GetLiveCameraViewSize(out float viewW, out float viewH)
        {
            var aspect = GetViewport(out _, out _, out _);
            var fitOrtho = Spr.OfficialScenarioSpace.ComputeFitOrthoSize(aspect);
            if (fitOrtho > 0.001f && aspect > 0.001f)
            {
                viewH = fitOrtho * 2f;
                viewW = viewH * aspect;
                return;
            }

            viewW = CamViewWidth;
            viewH = CamViewHeight;
        }

        private static GameObject CreatePrefabRenderer(Transform stageRoot, PrefabFraming framing, out Transform aspectRoot)
        {
            // AS commands operate in world units. Convert once outside the prefab hierarchy.
            stageRoot.localScale = Vector3.one * Spr.OfficialScenarioSpace.WorldUnitsPerPixel;
            aspectRoot = null;
            var parent = stageRoot;
            for (var i = 0; i < framing.nodes.Length; i++)
            {
                var source = framing.nodes[i];
                var node = new GameObject(source.name).transform;
                node.SetParent(parent, false);
                node.localPosition = source.position;
                node.localScale = source.scale;
                if (i == framing.aspectNode) aspectRoot = node;
                parent = node;
            }
            return parent.gameObject;
        }

        // Share one runtime material per source within this factory. Never mutate the prefab.
        private sealed class ParticleTexture : IDisposable
        {
            private readonly EffectPng image;
            private readonly Material material;
            private readonly List<ParticleSystemRenderer> renderers = new List<ParticleSystemRenderer>();

            internal ParticleTexture(EffectPng.Asset asset, Material source)
            {
                image = new EffectPng(asset);
                material = new Material(source) { name = source.name };
            }

            internal void Bind(ParticleSystemRenderer renderer, Color color)
            {
                material.SetColor("_Color", color);
                renderer.sharedMaterial = material;
                renderer.enabled = image.Texture != null;
                if (!renderers.Contains(renderer)) renderers.Add(renderer);
            }

            internal void Load(string root)
            {
                renderers.RemoveAll(r => r == null);
                image.Load(root, Refresh);
            }

            private void Refresh()
            {
                material.SetTexture("_Texture", image.Texture);
                foreach (var renderer in renderers)
                    if (renderer != null) renderer.enabled = image.Texture != null;
            }

            public void Dispose()
            {
                image.Dispose();
                UnityEngine.Object.Destroy(material);
                renderers.Clear();
            }
        }

        private string particleDataRoot;
        private readonly Dictionary<EffectPng.Asset, ParticleTexture> particleTextures =
            new Dictionary<EffectPng.Asset, ParticleTexture>();

#pragma warning disable 0649
        [Serializable]
        private sealed class ParticleFile
        {
            public int version;
            public ParticleMaterial[] materials;
            public ParticleNode[] nodes;
        }

        [Serializable]
        private sealed class ParticleMaterial
        {
            public string name;
            public float[] color;
        }

        [Serializable]
        private sealed class ParticleRange
        {
            public int mode;
            public float constant, min, max;

            public ParticleSystem.MinMaxCurve Value => mode == 3
                ? new ParticleSystem.MinMaxCurve(min, max)
                : new ParticleSystem.MinMaxCurve(constant);
        }

        [Serializable]
        private sealed class ParticleBurst
        {
            public float time, repeatInterval, probability;
            public int count, cycleCount;
        }

        [Serializable] private sealed class RgbKey { public float t, r, g, b; }
        [Serializable] private sealed class AlphaKey { public float t, a; }
        [Serializable] private sealed class SizeKey { public float t, v, inT, outT; }

        [Serializable]
        private sealed class ParticleGradient
        {
            public RgbKey[] colorKeys;
            public AlphaKey[] alphaKeys;

            public Gradient Build()
            {
                if ((colorKeys != null && Array.Exists(colorKeys, k => k == null)) ||
                    (alphaKeys != null && Array.Exists(alphaKeys, k => k == null))) throw new InvalidDataException();
                var colors = Array.ConvertAll(colorKeys ?? Array.Empty<RgbKey>(),
                    k => new GradientColorKey(new Color(k.r, k.g, k.b), k.t));
                var alphas = Array.ConvertAll(alphaKeys ?? Array.Empty<AlphaKey>(),
                    k => new GradientAlphaKey(k.a, k.t));
                // Unity requires two to eight keys per channel, even for a flat color.
                var rgb = colors.Length == 0 ? Color.white : colors[0].color;
                var alpha = alphas.Length == 0 ? 1f : alphas[0].alpha;
                if (colors.Length < 2) colors = new[] { new GradientColorKey(rgb, 0), new GradientColorKey(rgb, 1) };
                if (alphas.Length < 2) alphas = new[] { new GradientAlphaKey(alpha, 0), new GradientAlphaKey(alpha, 1) };
                if (colors.Length > 8 || alphas.Length > 8) throw new InvalidDataException();
                var gradient = new Gradient();
                gradient.SetKeys(colors, alphas);
                return gradient;
            }
        }

        [Serializable]
        private sealed class ParticleNode
        {
            public string name, materialName;
            public int parentIndex, simulationSpace, scalingMode, maxParticles, shapeType, colorOverLifetimeMode, sortingOrder;
            public bool active, hasParticleSystem, looping, prewarm, playOnAwake, emissionEnabled, shapeEnabled;
            public bool velocityEnabled, velocityInWorldSpace, colorOverLifetimeEnabled, sizeOverLifetimeEnabled, rendererEnabled;
            public float[] localPosition, localRotation, localScale, startColor, shapePosition, shapeRotation, shapeScale;
            public float duration, rateOverTime, shapeRadius, shapeAngle, sizeCurveMultiplier;
            public float velocityX, velocityY, velocityZ, velocitySpeedModifier;
            public ParticleRange startDelay, startLifetime, startSpeed, startSize, startRotation, gravityModifier;
            public ParticleBurst[] bursts;
            public ParticleGradient colorGradMax, colorGradMin;
            public SizeKey[] sizeCurveKeys;

            public bool IsValid()
            {
                if (string.IsNullOrWhiteSpace(name) || localPosition?.Length != 3 ||
                    localRotation?.Length != 4 || localScale?.Length != 3) return false;
                if (!hasParticleSystem) return true;
                if (!(duration > 0) || maxParticles <= 0 || startDelay == null || startLifetime == null ||
                    startSpeed == null || startSize == null || startRotation == null || gravityModifier == null ||
                    startColor?.Length != 4) return false;
                if (bursts != null && Array.Exists(bursts, b => b == null || b.count < 0 || b.cycleCount < 0)) return false;
                if (shapeEnabled && (shapePosition?.Length != 3 || shapeRotation?.Length != 3 || shapeScale?.Length != 3))
                    return false;
                if (colorOverLifetimeEnabled && (colorGradMax == null ||
                    (colorOverLifetimeMode == (int)ParticleSystemGradientMode.TwoGradients && colorGradMin == null)))
                    return false;
                return !sizeOverLifetimeEnabled || (sizeCurveKeys != null && sizeCurveKeys.Length > 0 &&
                    !Array.Exists(sizeCurveKeys, k => k == null));
            }
        }
#pragma warning restore 0649

        private static Vector3 ParticleVector(float[] v) => new Vector3(v[0], v[1], v[2]);
        private static Color ParticleColor(float[] v) => new Color(v[0], v[1], v[2], v[3]);

        private void SetParticleDataRoot(string root)
        {
            particleDataRoot = root;
            foreach (var slot in particleTextures.Values) slot.Dispose();
            particleTextures.Clear();
            foreach (var entry in bgSprList.Values)
                if (entry?.skeletonAnimation != null) entry.reloadParticles?.Invoke();
        }

        private void BindParticleTextures(ParticleSystemRenderer renderer, string materialName, ParticleMaterial[] materials)
        {
            renderer.enabled = false;
            EffectPng.Asset key;
            switch (materialName)
            {
                case "Spine_boke_00Material": key = EffectPng.Asset.Spine_boke_00; break;
                case "Spine_boke_04Material": key = EffectPng.Asset.Spine_boke_04; break;
                case "Spine_TEX_Star_02Material": key = EffectPng.Asset.Spine_TEX_Star_02; break;
                default: return;
            }
            var source = Resources.Load<Material>("Sc11000/" + materialName);
            var spec = Array.Find(materials, m => m?.name == materialName);
            if (source == null || spec?.color?.Length != 4) return;
            if (!particleTextures.TryGetValue(key, out var slot))
            {
                slot = new ParticleTexture(key, source);
                particleTextures.Add(key, slot);
                slot.Load(particleDataRoot);
            }
            slot.Bind(renderer, ParticleColor(spec.color));
        }

        private void ConfigureParticle(ParticleSystem ps, ParticleNode n, ParticleMaterial[] materials)
        {
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.duration = n.duration;
            main.loop = n.looping;
            main.prewarm = n.looping && n.prewarm;
            main.playOnAwake = n.playOnAwake;
            main.simulationSpace = n.simulationSpace == 1 ? ParticleSystemSimulationSpace.World : ParticleSystemSimulationSpace.Local;
            main.scalingMode = n.scalingMode == 1 ? ParticleSystemScalingMode.Local : ParticleSystemScalingMode.Hierarchy;
            main.maxParticles = n.maxParticles;
            main.startDelay = n.startDelay.Value;
            main.startLifetime = n.startLifetime.Value;
            main.startSpeed = n.startSpeed.Value;
            main.startSize = n.startSize.Value;
            main.startRotation = n.startRotation.Value; // radians
            main.gravityModifier = n.gravityModifier.Value;
            main.startColor = ParticleColor(n.startColor);

            var emission = ps.emission;
            emission.enabled = n.emissionEnabled;
            emission.rateOverTime = n.rateOverTime;
            if (n.bursts != null)
                emission.SetBursts(Array.ConvertAll(n.bursts, b => new ParticleSystem.Burst(
                    b.time, new ParticleSystem.MinMaxCurve(b.count), b.cycleCount, Mathf.Max(0.01f, b.repeatInterval))
                    { probability = Mathf.Clamp01(b.probability) }));

            var shape = ps.shape;
            shape.enabled = n.shapeEnabled;
            if (n.shapeEnabled)
            {
                shape.shapeType = Enum.IsDefined(typeof(ParticleSystemShapeType), n.shapeType)
                    ? (ParticleSystemShapeType)n.shapeType : ParticleSystemShapeType.Box;
                shape.position = ParticleVector(n.shapePosition);
                shape.rotation = ParticleVector(n.shapeRotation); // degrees
                shape.scale = ParticleVector(n.shapeScale);
                shape.radius = n.shapeRadius;
                shape.angle = n.shapeAngle;
            }

            var velocity = ps.velocityOverLifetime;
            velocity.enabled = n.velocityEnabled;
            if (n.velocityEnabled)
            {
                velocity.space = n.velocityInWorldSpace ? ParticleSystemSimulationSpace.World : ParticleSystemSimulationSpace.Local;
                velocity.x = n.velocityX;
                velocity.y = n.velocityY;
                velocity.z = n.velocityZ;
                velocity.speedModifier = n.velocitySpeedModifier;
            }

            var color = ps.colorOverLifetime;
            color.enabled = n.colorOverLifetimeEnabled;
            if (n.colorOverLifetimeEnabled)
            {
                var max = n.colorGradMax.Build();
                color.color = n.colorOverLifetimeMode == (int)ParticleSystemGradientMode.TwoGradients
                    ? new ParticleSystem.MinMaxGradient(n.colorGradMin.Build(), max)
                    : new ParticleSystem.MinMaxGradient(max);
            }

            var size = ps.sizeOverLifetime;
            size.enabled = n.sizeOverLifetimeEnabled;
            if (n.sizeOverLifetimeEnabled)
            {
                var curve = new AnimationCurve(Array.ConvertAll(n.sizeCurveKeys, k => new Keyframe(k.t, k.v, k.inT, k.outT)));
                size.size = new ParticleSystem.MinMaxCurve(n.sizeCurveMultiplier, curve);
            }

            var renderer = ps.GetComponent<ParticleSystemRenderer>();
            if (renderer == null) return;
            renderer.enabled = false;
            renderer.sortingOrder = n.sortingOrder;
            if (n.rendererEnabled) BindParticleTextures(renderer, n.materialName, materials);
        }

        private GameObject BuildParticles(BgSprEntry entry, float skeletonScale, GameObject[] groups)
        {
            GameObject particles = null;
            try
            {
                if (string.IsNullOrWhiteSpace(particleDataRoot) || SafePathResolver.IsHttpRoot(particleDataRoot) ||
                    !SafePathResolver.TryResolveMedia(BuildPath(particleDataRoot, "Effect"), "SC11000_01_particles.json",
                        out _, out var path, out _) || !File.Exists(path)) return null;
                var file = JsonUtility.FromJson<ParticleFile>(File.ReadAllText(path));
                if (file?.version != 1 || file.nodes == null || file.nodes.Length == 0 || file.materials == null) return null;

                var nodes = file.nodes;
                var roots = new HashSet<string>();
                for (int i = 0; i < nodes.Length; i++)
                {
                    var n = nodes[i];
                    if (n == null || !n.IsValid()) return null;
                    if (n.parentIndex == -1) roots.Add(n.name);
                    // Allow forward references but reject cycles before parenting Unity objects.
                    var parent = n.parentIndex;
                    for (int depth = 0; parent != -1; depth++)
                    {
                        if (parent < 0 || parent >= nodes.Length || nodes[parent] == null || depth >= nodes.Length) return null;
                        parent = nodes[parent].parentIndex;
                    }
                }
                if (!roots.Contains("FX_All") || !roots.Contains("FX_intro1") ||
                    !roots.Contains("FX_intro2") || !roots.Contains("FX_intro3")) return null;

                var prefab = Resources.Load<GameObject>("Sc11000/Sc11000Particles");
                if (prefab == null) return null;
                particles = Instantiate(prefab, entry.skeletonAnimation.transform, false);
                particles.SetActive(false);
                var transforms = new Transform[nodes.Length];
                for (int i = 0; i < nodes.Length; i++)
                {
                    var child = new GameObject(nodes[i].name);
                    child.transform.SetParent(particles.transform, false);
                    child.SetActive(nodes[i].active);
                    transforms[i] = child.transform;
                }
                for (int i = 0; i < nodes.Length; i++)
                {
                    var n = nodes[i];
                    var tr = transforms[i];
                    if (n.parentIndex >= 0) tr.SetParent(transforms[n.parentIndex], false);
                    tr.localPosition = ParticleVector(n.localPosition);
                    var q = n.localRotation;
                    tr.localRotation = new Quaternion(q[0], q[1], q[2], q[3]);
                    tr.localScale = ParticleVector(n.localScale);
                    if (n.parentIndex == -1) tr.localScale *= skeletonScale / AutoFrameRefScale;
                    if (n.hasParticleSystem)
                        ConfigureParticle(tr.gameObject.AddComponent<ParticleSystem>(), n, file.materials);
                }

                var follow = particles.AddComponent<BoneFollower>();
                follow.skeletonRenderer = entry.skeletonAnimation;
                follow.boneName = "All_Layer";
                follow.followLocalScale = true;
                follow.followParentWorldScale = true;
                follow.Initialize();
                for (int i = 0; i < groups.Length; i++)
                    groups[i] = particles.transform.Find("FX_intro" + (i + 1))?.gameObject;
                particles.SetActive(true);
                foreach (var ps in particles.GetComponentsInChildren<ParticleSystem>())
                    if (ps.main.playOnAwake && ps.gameObject.activeInHierarchy) ps.Play(false);
                return particles;
            }
            catch (Exception)
            {
                // Optional external effects must never interrupt the skeleton or composite track.
                Array.Clear(groups, 0, groups.Length);
                if (particles != null)
                {
                    particles.SetActive(false);
                    Destroy(particles);
                }
                return null;
            }
        }

        private void BindSc11000Effects(BgSprEntry entry, float skeletonScale)
        {
            // The prefab's Glow uses a 4x4 solid-white Square at 4 pixels/unit and
            // Sprites-Default. Express its sibling transform relative to the skeleton.
            var glow = new GameObject("Glow").AddComponent<SpriteRenderer>();
            glow.transform.SetParent(entry.skeletonAnimation.transform, false);
            glow.transform.localPosition = Vector3.up * (962f * skeletonScale);
            glow.transform.localScale = new Vector3(4000f * skeletonScale, 3500f * skeletonScale, 1f);
            var white = Texture2D.whiteTexture;
            var sprite = Sprite.Create(white, new Rect(0, 0, white.width, white.height),
                new Vector2(0.5f, 0.5f), white.width);
            entry.assetHandle.ExtraObjects.Add(sprite);
            glow.sprite = sprite;
            glow.sortingOrder = 6;
            glow.enabled = false;
            var composite = new Material(Resources.Load<Shader>("Sc11000/Sc11000Composite"));
            entry.assetHandle.ExtraObjects.Add(composite);
            glow.sharedMaterial = composite;
            var glowAlphaId = Shader.PropertyToID("_GlowAlpha");
            var exposureId = Shader.PropertyToID("_PostExposure");

            // The source prefab attaches FX_All and the three Control Track groups to
            // the All_Layer bone, inheriting both its scale and its intro camera moves.
            var groups = new GameObject[3];
            var particles = BuildParticles(entry, skeletonScale, groups);
            var activeGroup = -1;
            var version = -1;
            entry.reloadParticles = () =>
            {
                if (particles != null)
                {
                    particles.SetActive(false);
                    Destroy(particles);
                }
                Array.Clear(groups, 0, groups.Length);
                activeGroup = -1;
                version = -1;
                particles = BuildParticles(entry, skeletonScale, groups);
            };

            // The official infinite clip on SC11000_01_BG animates Glow.m_Color.a.
            // All six keys have zero tangents. Read the skeleton clock so seeking,
            // replay and fixed-step video export sample the same animation frame.
            entry.skeletonAnimation.UpdateComplete += skeleton =>
            {
                var track = entry.skeletonAnimation.AnimationState.GetCurrent(0);
                var alpha = 0f;
                var exposureWeight = 0f;
                var nextGroup = -1;
                if (entry.playSc11000IntroEffects && track?.Animation?.Name == "Start_Idle_01")
                {
                    var t = track.TrackTime;
                    if (t < 2.7f) nextGroup = 0;
                    else if (t < 136f / 30f) nextGroup = 1;
                    else if (t < 269f / 30f) nextGroup = 2;
                    if (t < 1.3f)
                        alpha = Mathf.SmoothStep(1f, 0f, t / 1.3f);
                    else if (t >= 8f && t < 9f)
                        alpha = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(8f, 269f / 30f, t));
                    else if (t >= 9f)
                        alpha = Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(9f, 310f / 30f, t));
                    // The same clip controls the PPV_C weight. Its profile overrides
                    // ColorAdjustments.postExposure to +5.5 EV.
                    if (t < 22f / 30f)
                        exposureWeight = Mathf.SmoothStep(0.3f, 0f, t / (22f / 30f));
                    else if (t >= 265f / 30f && t < 269f / 30f)
                        exposureWeight = Mathf.SmoothStep(0f, 0.2f, Mathf.InverseLerp(265f / 30f, 269f / 30f, t));
                    else if (t >= 269f / 30f && t < 271f / 30f)
                        exposureWeight = Mathf.SmoothStep(0.2f, 0f, Mathf.InverseLerp(269f / 30f, 271f / 30f, t));
                }
                glow.enabled = alpha > 0f || exposureWeight > 0f;
                if (glow.enabled)
                {
                    composite.SetFloat(glowAlphaId, alpha);
                    composite.SetFloat(exposureId, exposureWeight * 5.5f);
                }
                if (activeGroup != nextGroup || version != entry.animVersion)
                {
                    if (activeGroup >= 0) groups[activeGroup]?.SetActive(false);
                    if (nextGroup >= 0) groups[nextGroup]?.SetActive(true);
                    activeGroup = nextGroup;
                    version = entry.animVersion;
                }
            };
        }

        private static void RefreshPrefabAspect(BgSprEntry entry)
        {
            GetViewport(out var width, out var height, out var safe);
            var aspect = (float)width / height;
            // ScreenService.txt:631-800,1509-1512. AS exposes Screen.safeArea and renders
            // the full viewport. Use the larger side inset twice, plus half the lost height.
            var safeFactor = 1f;
            if (safe.width > 0f && safe.height > 0f)
            {
                var sideInset = Mathf.Max(safe.xMin, width - safe.xMax);
                var insetFactor = 1f - 2f * sideInset / width + 0.5f * (1f - safe.height / height);
                safeFactor = Mathf.Min(insetFactor, Mathf.Min(1f, (19.5f / 9f) / aspect));
            }

            var effectiveAspect = aspect / (safeFactor > 0f ? safeFactor : 1f);
            var framing = entry.framing;
            var multiplier = PrefabAspectScale(effectiveAspect, framing.wideScale, framing.narrowScale);
            entry.aspectRoot.localScale = framing.nodes[framing.aspectNode].scale * multiplier;
        }

        private static float PrefabAspectScale(float aspect, float wideScale, float narrowScale)
        {
            const float standard = Spr.OfficialScenarioSpace.ReferenceDesignWidth / Spr.OfficialScenarioSpace.ReferenceDesignHeight;
            return aspect > standard
                ? Mathf.Lerp(1f, wideScale, Mathf.InverseLerp(standard, 19.5f / 9f, aspect))
                : Mathf.Lerp(1f, narrowScale, Mathf.InverseLerp(standard, 4f / 3f, aspect));
        }

        private static void ApplyAutoFrameLayout(BgSprEntry entry, float viewW, float viewH)
        {
            if (entry == null) return;

            if (entry.framing != null)
            {
                RefreshPrefabAspect(entry);
            }
            else if (entry.autoFrame && entry.boundsSize.x > 0.001f && entry.boundsSize.y > 0.001f)
            {
                var fitScale = Mathf.Clamp(
                    Mathf.Max(viewW / entry.boundsSize.x, viewH / entry.boundsSize.y) * AutoFrameOverscan,
                    0.05f,
                    10f);
                entry.baseLocalScale = new Vector3(fitScale, fitScale, 1f);
                entry.baseLocalPosition = new Vector3(
                    -entry.localCenterOffset.x * fitScale,
                    -entry.localCenterOffset.y * fitScale,
                    0f);
            }

            if (entry.moveCoroutine == null)
            {
                var targetPos = entry.baseLocalPosition + new Vector3(entry.userOffset.x, entry.userOffset.y, 0f);
                entry.moveTargetLocalPos = targetPos;
                ApplyEntryPosition(entry, targetPos);
            }

            if (entry.scaleCoroutine == null)
            {
                var targetScale = entry.baseLocalScale * entry.userScale;
                entry.scaleTargetLocalScale = targetScale;
                ApplyEntryScale(entry, targetScale);
            }
        }

        private static void ApplyEntryPosition(BgSprEntry entry, Vector3 mainLocalPos)
        {
            if (entry == null) return;
            if (entry.gameObject != null)
            {
                entry.gameObject.transform.localPosition = mainLocalPos;
            }
            if (entry.bgLayer != null && entry.bgLayer.gameObject != null)
            {
                entry.bgLayer.gameObject.transform.localPosition = mainLocalPos + new Vector3(0f, 0f, entry.bgLayer.zOffset);
            }
            for (var i = 0; i < entry.sceneLayers.Count; i++)
            {
                var scene = entry.sceneLayers[i];
                if (scene != null && scene.gameObject != null)
                {
                    scene.gameObject.transform.localPosition = mainLocalPos + new Vector3(0f, 0f, scene.zOffset);
                }
            }
        }

        private static void ApplyEntryScale(BgSprEntry entry, Vector3 mainLocalScale)
        {
            if (entry == null) return;
            if (entry.gameObject != null)
            {
                entry.gameObject.transform.localScale = mainLocalScale;
            }
            if (entry.bgLayer != null && entry.bgLayer.gameObject != null)
            {
                entry.bgLayer.gameObject.transform.localScale = mainLocalScale;
            }
            for (var i = 0; i < entry.sceneLayers.Count; i++)
            {
                var scene = entry.sceneLayers[i];
                if (scene != null && scene.gameObject != null)
                {
                    scene.gameObject.transform.localScale = mainLocalScale;
                }
            }
        }

        private static void SetBgLayerActive(BgSprEntry entry, bool active)
        {
            if (entry?.bgLayer?.gameObject != null && entry.bgLayer.gameObject.activeSelf != active)
            {
                entry.bgLayer.gameObject.SetActive(active);
            }
        }

        private static void ActivateBgLayerForEntry(BgSprEntry entry, bool playIntro)
        {
            var bg = entry?.bgLayer;
            if (bg == null || bg.gameObject == null || bg.skeletonAnimation == null) return;

            if (entry.gameObject != null)
            {
                bg.gameObject.transform.localPosition = entry.gameObject.transform.localPosition + new Vector3(0f, 0f, bg.zOffset);
                bg.gameObject.transform.localScale = entry.gameObject.transform.localScale;
            }

            var state = bg.skeletonAnimation.AnimationState;
            if (state != null)
            {
                state.ClearTracks();
                bg.skeletonAnimation.Skeleton?.SetToSetupPose();
                if (playIntro && !string.IsNullOrEmpty(bg.entryAnim))
                {
                    if (!string.IsNullOrEmpty(bg.defaultAnim) &&
                        !string.Equals(bg.entryAnim, bg.defaultAnim, StringComparison.OrdinalIgnoreCase))
                    {
                        state.SetAnimation(0, bg.entryAnim, false);
                        state.AddAnimation(0, bg.defaultAnim, true, 0f);
                    }
                    else
                    {
                        state.SetAnimation(0, bg.entryAnim, true);
                    }
                }
                else if (!string.IsNullOrEmpty(bg.defaultAnim))
                {
                    state.SetAnimation(0, bg.defaultAnim, true);
                }

                bg.skeletonAnimation.Update(0f);
                bg.skeletonAnimation.LateUpdate();
            }

            bg.gameObject.SetActive(true);
        }

        private static void SetAllSceneLayersActive(BgSprEntry entry, bool active)
        {
            if (entry == null) return;
            for (var i = 0; i < entry.sceneLayers.Count; i++)
            {
                var scene = entry.sceneLayers[i];
                if (scene != null && scene.gameObject != null && scene.gameObject.activeSelf != active)
                {
                    scene.gameObject.SetActive(active);
                }
            }
            if (entry.introSceneGo != null && entry.introSceneGo.activeSelf != active)
            {
                entry.introSceneGo.SetActive(active);
            }
        }

        private static bool IsAnySceneLayerActive(BgSprEntry entry)
        {
            if (entry == null) return false;
            for (var i = 0; i < entry.sceneLayers.Count; i++)
            {
                var scene = entry.sceneLayers[i];
                if (scene != null && scene.gameObject != null && scene.gameObject.activeSelf)
                {
                    return true;
                }
            }
            return entry.introSceneGo != null && entry.introSceneGo.activeSelf;
        }

        private static void UnbindEntrySpineEvents(BgSprEntry entry)
        {
            if (entry == null || entry.spineEventHandler == null) return;

            if (entry.skeletonAnimation != null && entry.skeletonAnimation.AnimationState != null)
            {
                entry.skeletonAnimation.AnimationState.Event -= entry.spineEventHandler;
            }
            if (entry.bgLayer != null && entry.bgLayer.skeletonAnimation != null && entry.bgLayer.skeletonAnimation.AnimationState != null)
            {
                entry.bgLayer.skeletonAnimation.AnimationState.Event -= entry.spineEventHandler;
            }
            for (var i = 0; i < entry.sceneLayers.Count; i++)
            {
                var scene = entry.sceneLayers[i];
                if (scene != null && scene.skeletonAnimation != null && scene.skeletonAnimation.AnimationState != null)
                {
                    scene.skeletonAnimation.AnimationState.Event -= entry.spineEventHandler;
                }
            }
            entry.spineEventHandler = null;
        }

        private static void DestroyUnmanagedEntryObjects(BgSprEntry entry)
        {
            if (entry == null) return;
            if (entry.gameObject != null)
            {
                RuntimeAssetRegistry.DestroyUnityObject(entry.gameObject);
                entry.gameObject = null;
            }
            if (entry.bgLayer != null && entry.bgLayer.gameObject != null)
            {
                RuntimeAssetRegistry.DestroyUnityObject(entry.bgLayer.gameObject);
                entry.bgLayer.gameObject = null;
            }
            for (var i = 0; i < entry.sceneLayers.Count; i++)
            {
                var scene = entry.sceneLayers[i];
                if (scene != null && scene.gameObject != null)
                {
                    RuntimeAssetRegistry.DestroyUnityObject(scene.gameObject);
                    scene.gameObject = null;
                }
            }
            if (entry.introSceneGo != null)
            {
                RuntimeAssetRegistry.DestroyUnityObject(entry.introSceneGo);
                entry.introSceneGo = null;
            }
        }

        private void RefreshAllEntriesForViewport()
        {
            GetLiveCameraViewSize(out var viewW, out var viewH);
            foreach (var kv in bgSprList)
            {
                var entry = kv.Value;
                if (entry != null)
                {
                    ApplyAutoFrameLayout(entry, viewW, viewH);
                }
            }
        }

        private void EnsureL2dBackdrop()
        {
            if (bgSprBase == null) return;

            if (l2dBackdropGo == null)
            {
                var existing = bgSprBase.transform.Find("L2dBackdrop");
                if (existing != null)
                {
                    l2dBackdropGo = existing.gameObject;
                }
                else
                {
                    l2dBackdropGo = GameObject.CreatePrimitive(PrimitiveType.Quad);
                    l2dBackdropGo.name = "L2dBackdrop";
                    l2dBackdropGo.transform.SetParent(bgSprBase.transform, false);
                    var col = l2dBackdropGo.GetComponent<Collider>();
                    if (col != null)
                    {
                        Destroy(col);
                    }
                    l2dBackdropGo.SetActive(HasAnyActiveBgOrL2d());
                }
            }

            l2dBackdropGo.transform.localPosition = new Vector3(0f, 0f, 0.5f);
            l2dBackdropGo.transform.localRotation = Quaternion.identity;

            var mr = l2dBackdropGo.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                if (l2dBackdropMaterial == null)
                {
                    var shader = Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default");
                    if (shader != null)
                    {
                        l2dBackdropMaterial = new Material(shader)
                        {
                            name = "L2dBackdropMaterial",
                            color = Color.black,
                            hideFlags = HideFlags.HideAndDontSave
                        };
                    }
                }

                if (l2dBackdropMaterial != null)
                {
                    mr.sharedMaterial = l2dBackdropMaterial;
                }
                mr.sortingOrder = 0;
            }

            UpdateBackdropScale();
        }

        private void UpdateBackdropScale()
        {
            if (l2dBackdropGo == null) return;
            GetLiveCameraViewSize(out var viewW, out var viewH);
            l2dBackdropGo.transform.localScale = new Vector3(viewW * 2.5f, viewH * 2.5f, 1f);
        }

        private bool HasAnyActiveBgOrL2d()
        {
            foreach (var kv in bgSprList)
            {
                var entry = kv.Value;
                if (entry == null) continue;
                if ((entry.gameObject != null && entry.gameObject.activeSelf) ||
                    (entry.bgLayer != null && entry.bgLayer.gameObject != null && entry.bgLayer.gameObject.activeSelf) ||
                    IsAnySceneLayerActive(entry) ||
                    entry.timelinePlaying)
                {
                    return true;
                }
            }

            return false;
        }

        private void SyncBackdropVisibility()
        {
            var shouldBeActive = HasAnyActiveBgOrL2d();
            if (shouldBeActive)
            {
                if (bgSprBase == null)
                {
                    EnsureBgSprBase();
                }
                else if (l2dBackdropGo == null)
                {
                    EnsureL2dBackdrop();
                }
            }

            if (l2dBackdropGo != null && l2dBackdropGo.activeSelf != shouldBeActive)
            {
                l2dBackdropGo.SetActive(shouldBeActive);
            }
        }

        private void CheckViewportChange()
        {
            var camAspect = GetViewport(out var w, out var h, out var safeArea);
            var fitOrtho = Spr.OfficialScenarioSpace.ComputeFitOrthoSize(camAspect);
            if (safeArea != lastViewportSafeArea || w != lastViewportWidth ||
                h != lastViewportHeight ||
                Mathf.Abs(camAspect - lastCamAspect) > 0.0001f ||
                Mathf.Abs(fitOrtho - lastCamOrthoSize) > 0.0001f)
            {
                lastViewportSafeArea = safeArea;
                lastViewportWidth = w;
                lastViewportHeight = h;
                lastCamAspect = camAspect;
                lastCamOrthoSize = fitOrtho;
                RefreshAllEntriesForViewport();
                UpdateBackdropScale();
                SyncBackdropVisibility();
            }
        }

        private void Update()
        {
            CheckViewportChange();

            if (bgSprList.Count == 0) return;

            var dt = VideoExportController.ScenarioScaledDelta;
            if (dt <= 0f) return;

            foreach (var kv in bgSprList)
            {
                var entry = kv.Value;
                if (entry == null || !entry.patMotionActive) continue;
                if (entry.gameObject == null || !entry.gameObject.activeInHierarchy || entry.skeletonAnimation == null)
                {
                    StopPatMotion(entry);
                    continue;
                }

                var state = entry.skeletonAnimation.AnimationState;
                if (state == null)
                {
                    StopPatMotion(entry);
                    continue;
                }

                entry.patMotionElapsed += dt;
                var anyApplied = false;

                if (entry.patBodyTrack >= 0)
                {
                    anyApplied |= ApplyPatMotionToTrack(state, entry.patBodyTrack, entry.patMotionElapsed);
                }

                if (entry.patFaceTrack >= 0)
                {
                    anyApplied |= ApplyPatMotionToTrack(state, entry.patFaceTrack, entry.patMotionElapsed);
                }

                if (!anyApplied)
                {
                    StopPatMotion(entry);
                }
            }
        }

        private static void StopPatMotion(BgSprEntry entry)
        {
            if (entry == null) return;
            entry.patMotionActive = false;
            entry.patMotionElapsed = 0f;
            entry.patBodyTrack = -1;
            entry.patFaceTrack = -1;
        }

        private static bool ApplyPatMotionToTrack(Spine.AnimationState state, int trackIndex, float elapsed)
        {
            var trackEntry = state.GetCurrent(trackIndex);
            if (trackEntry == null ||
                trackEntry.Animation == null ||
                string.Equals(trackEntry.Animation.Name, "<empty>", StringComparison.Ordinal))
            {
                return false;
            }

            var dur = trackEntry.Animation.Duration;
            if (dur > 0f && dur <= 0.5f)
            {
                trackEntry.TimeScale = 0f;
                if (elapsed < PatEaseInDuration)
                {
                    var u = Mathf.Clamp01(elapsed / PatEaseInDuration);
                    var eased = u * u * (3f - 2f * u);
                    trackEntry.TrackTime = Mathf.Lerp(0f, dur * 0.85f, eased);
                }
                else
                {
                    var swayElapsed = elapsed - PatEaseInDuration;
                    // Phase offset sin(phase) = -0.2 aligns sway start seamlessly with 0.85 * dur.
                    var phase = Mathf.Asin(-0.2f);
                    var wave = 0.5f + 0.5f * Mathf.Sin(swayElapsed * PatMotionFrequencyHz * Mathf.PI * 2f + phase);
                    trackEntry.TrackTime = Mathf.Lerp(dur * 0.75f, dur, wave);
                }
            }
            else if (dur <= 0f)
            {
                trackEntry.TimeScale = 0f;
                trackEntry.Alpha = 1f;
            }

            return true;
        }

        private static void EnsureDefaultIdleOnTrackZero(Spine.AnimationState state, BgSprEntry entry)
        {
            if (state == null || entry == null || string.IsNullOrEmpty(entry.defaultIdleAnim)) return;

            var current0 = state.GetCurrent(0);
            if (current0 == null ||
                current0.Animation == null ||
                !string.Equals(current0.Animation.Name, entry.defaultIdleAnim, StringComparison.OrdinalIgnoreCase) ||
                !current0.Loop)
            {
                var idleEntry = state.SetAnimation(0, entry.defaultIdleAnim, true);
                if (idleEntry != null)
                {
                    idleEntry.MixDuration = PatOverlayMixDuration;
                }
            }
        }

        private void OnDestroy()
        {
            foreach (var slot in particleTextures.Values) slot.Dispose();
            particleTextures.Clear();
            sessionVersion++;
            StopAllCoroutines();
            foreach (var kv in bgSprList)
            {
                if (kv.Value != null)
                {
                    UnbindEntrySpineEvents(kv.Value);
                }
            }
            bgSprLoadTokens.Clear();
            bgSprList.Clear();
            RuntimeAssetRegistry.Shared.ClearScope(BgSprAssetScope);

            if (bgSprTemplateMaterial != null)
            {
                Destroy(bgSprTemplateMaterial);
                bgSprTemplateMaterial = null;
            }
            if (l2dBackdropMaterial != null)
            {
                Destroy(l2dBackdropMaterial);
                l2dBackdropMaterial = null;
            }
        }

        private ScenarioColorFilter? scenarioColorFilter;

        internal void SetScenarioColorFilter(ScenarioColorFilter? filter)
        {
            scenarioColorFilter = filter;
            foreach (var entry in bgSprList.Values)
            {
                if (entry.isSpineBg) ApplyScenarioColorFilter(entry.assetHandle);
            }
        }

        private void ApplyScenarioColorFilter(CompositeBgSprHandle handle)
        {
            if (handle == null) return;
            foreach (var skeletonHandle in handle.SkeletonHandles)
            {
                foreach (var material in skeletonHandle.Materials)
                {
                    ScenarioColorFilter.Apply(material, scenarioColorFilter);
                }
            }
        }

        private Material GetBgSprMaterial()
        {
            if (bgSprTemplateMaterial == null && sprFactory != null && sprFactory.defMaterial != null)
            {
                // sprFactory.defMaterial (SFill.mat) defaults to _FillPhase = 1 with black _FillColor
                // so foreground SprState can fade sprites in from black; L2D backgrounds must start
                // un-filled (_FillPhase = 0).
                bgSprTemplateMaterial = new Material(sprFactory.defMaterial)
                {
                    name = "BgSprDefMaterial",
                    hideFlags = HideFlags.HideAndDontSave
                };
                if (bgSprTemplateMaterial.HasProperty(FillPhaseProp))
                {
                    bgSprTemplateMaterial.SetFloat(FillPhaseProp, 0f);
                }
            }

            return bgSprTemplateMaterial != null ? bgSprTemplateMaterial : sprFactory.defMaterial;
        }

        private static IEnumerator LoadManagedSkeletonAssetCoroutine(
            string baseDirOrUrl,
            string relativeAssetNoExt,
            string skeletonName,
            Material stateMaterial,
            float scale,
            Action<SkeletonDataAsset, SpineAssetHandle, TextAsset> onLoaded,
            DebugConsole console = null)
        {
            if (string.IsNullOrWhiteSpace(baseDirOrUrl) || string.IsNullOrWhiteSpace(relativeAssetNoExt))
            {
                yield break;
            }

            var normalizedRel = NormalizeRelativeAssetNoExt(relativeAssetNoExt);
            if (string.IsNullOrEmpty(normalizedRel))
            {
                yield break;
            }

            if (!SafePathResolver.TryResolveUnderRoot(baseDirOrUrl, normalizedRel + ".atlas", out var atlasUri, out _, out var atlasPathErr))
            {
                Debug.LogWarning($"[BgSprFactory] Rejected atlas path '{normalizedRel}.atlas': {atlasPathErr}");
                console?.PrintLog($"<color=red>Rejected atlas path: {normalizedRel}.atlas ({atlasPathErr})</color>");
                yield break;
            }

            if (!SafePathResolver.TryResolveUnderRoot(baseDirOrUrl, normalizedRel + ".skel", out var skelUri, out _, out var skelPathErr))
            {
                Debug.LogWarning($"[BgSprFactory] Rejected skel path '{normalizedRel}.skel': {skelPathErr}");
                console?.PrintLog($"<color=red>Rejected skel path: {normalizedRel}.skel ({skelPathErr})</color>");
                yield break;
            }

            string atlasTxt;
            using (var uwr = UnityWebRequest.Get(atlasUri))
            {
                yield return uwr.SendWebRequest();
                if (uwr.result != UnityWebRequest.Result.Success)
                {
                    var msg = $"Failed to load {normalizedRel}.atlas: {uwr.error}";
                    if (console != null)
                    {
                        Debug.LogError(msg);
                        console.PrintLog($"<color=red>{msg}</color>");
                    }
                    yield break;
                }
                atlasTxt = uwr.downloadHandler != null ? uwr.downloadHandler.text : null;
            }

            if (string.IsNullOrEmpty(atlasTxt))
            {
                yield break;
            }

            var pageFiles = Spr.SprFactory.ParseAtlasPageFiles(atlasTxt);
            if (pageFiles.Count == 0)
            {
                pageFiles.Add($"{Path.GetFileName(normalizedRel)}.png");
            }

            var relDir = GetRelativeDirectoryPrefix(normalizedRel);
            var handle = new SpineAssetHandle();
            var textures = new Texture2D[pageFiles.Count];

            for (var i = 0; i < pageFiles.Count; i++)
            {
                var pageFile = pageFiles[i];
                var pageRel = CombineRelativeAssetPath(relDir, pageFile);
                if (!SafePathResolver.TryResolveUnderRoot(baseDirOrUrl, pageRel, out var pageUri, out _, out var pagePathErr))
                {
                    Debug.LogWarning($"[BgSprFactory] Rejected atlas page path '{pageRel}': {pagePathErr}");
                    console?.PrintLog($"<color=red>Rejected atlas page path: {pageRel} ({pagePathErr})</color>");
                    handle.Dispose();
                    yield break;
                }

                byte[] imageData;
                using (var uwr = UnityWebRequest.Get(pageUri))
                {
                    yield return uwr.SendWebRequest();
                    if (uwr.result != UnityWebRequest.Result.Success)
                    {
                        var msg = $"Failed to load {pageRel}: {uwr.error}";
                        if (console != null)
                        {
                            Debug.LogError(msg);
                            console.PrintLog($"<color=red>{msg}</color>");
                        }
                        handle.Dispose();
                        yield break;
                    }
                    imageData = uwr.downloadHandler != null ? uwr.downloadHandler.data : null;
                }

                if (imageData == null || imageData.Length == 0)
                {
                    handle.Dispose();
                    yield break;
                }

                var texture = new Texture2D(1, 1);
                if (!texture.LoadImage(imageData))
                {
                    RuntimeAssetRegistry.DestroyUnityObject(texture);
                    handle.Dispose();
                    yield break;
                }
                texture.name = Path.GetFileNameWithoutExtension(pageFile);
                textures[i] = texture;
                handle.Textures.Add(texture);
            }

            byte[] skelData;
            using (var uwr = UnityWebRequest.Get(skelUri))
            {
                yield return uwr.SendWebRequest();
                if (uwr.result != UnityWebRequest.Result.Success)
                {
                    var msg = $"Failed to load {normalizedRel}.skel: {uwr.error}";
                    if (console != null)
                    {
                        Debug.LogError(msg);
                        console.PrintLog($"<color=red>{msg}</color>");
                    }
                    handle.Dispose();
                    yield break;
                }
                skelData = uwr.downloadHandler != null ? uwr.downloadHandler.data : null;
            }

            if (skelData == null || skelData.Length == 0)
            {
                handle.Dispose();
                yield break;
            }

            TextAsset atlasTextAsset = null;
            SkeletonDataAsset skeletonDataAsset = null;
            try
            {
                atlasTextAsset = new TextAsset(atlasTxt);
                var materials = new Material[textures.Length];
                for (var i = 0; i < textures.Length; i++)
                {
                    var mat = new Material(stateMaterial)
                    {
                        mainTexture = textures[i]
                    };
                    Spr.SprState.ConfigureStraightAlphaMode(mat, true);
                    materials[i] = mat;
                    handle.Materials.Add(mat);
                }

                var sprAtlasAsset = SpineAtlasAsset.CreateRuntimeInstance(atlasTextAsset, materials, true);
                handle.AtlasAsset = sprAtlasAsset;

                var atlas = sprAtlasAsset.GetAtlas();
                if (atlas != null && atlas.Pages != null)
                {
                    for (var i = 0; i < atlas.Pages.Count; i++)
                    {
                        var page = atlas.Pages[i];
                        if (page != null && page.rendererObject is Material pageMat)
                        {
                            Spr.SprState.ConfigureStraightAlphaMode(pageMat, !page.pma);
                        }
                    }
                }

                var attachmentLoader = new AtlasAttachmentLoader(atlas);
                var binary = new SkeletonBinary(attachmentLoader)
                {
                    Scale = scale
                };

                SkeletonData skeletonData;
                using (var stream = new MemoryStream(skelData))
                {
                    skeletonData = binary.ReadSkeletonData(stream);
                }

                skeletonData.Name = Path.GetFileNameWithoutExtension(skeletonName);

                skeletonDataAsset = ScriptableObject.CreateInstance<SkeletonDataAsset>();
                handle.SkeletonDataAsset = skeletonDataAsset;
                skeletonDataAsset.Clear();
                skeletonDataAsset.atlasAssets = new AtlasAssetBase[] { sprAtlasAsset };
                skeletonDataAsset.scale = scale;

                var placeholderSkelAsset = new TextAsset(string.Empty)
                {
                    name = skeletonName
                };
                handle.SkelTextAsset = placeholderSkelAsset;
                skeletonDataAsset.skeletonJSON = placeholderSkelAsset;

                if (SkeletonDataAssetInitWithDataMethod == null)
                {
                    throw new MissingMethodException(typeof(SkeletonDataAsset).FullName, "InitializeWithData");
                }
                SkeletonDataAssetInitWithDataMethod.Invoke(skeletonDataAsset, new object[] { skeletonData });
            }
            catch (Exception ex)
            {
                Debug.LogError($"[BgSprFactory] Failed to initialize Spine asset '{normalizedRel}': {ex.Message}");
                console?.PrintLog($"<color=red>Failed to initialize Spine asset '{normalizedRel}': {ex.Message}</color>");
                RuntimeAssetRegistry.DestroyUnityObject(atlasTextAsset);
                handle.Dispose();
                yield break;
            }

            onLoaded?.Invoke(skeletonDataAsset, handle, atlasTextAsset);
        }

        private bool IsLoadStillValid(string id, long token, int loadVersion, int capturedScopeVersion)
        {
            return loadVersion == sessionVersion &&
                   bgSprLoadTokens.IsCurrent(id, token) &&
                   RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(BgSprAssetScope, capturedScopeVersion);
        }

        private IEnumerator LoadAndCreateBgSprCoroutine(string id, string name, float requestedScale, string requestedAnim, string boundBgm, int loadVersion, long token)
        {
            if (sprFactory == null)
            {
                debugConsole?.PrintLog("<color=red>BgSprFactory missing SprFactory reference</color>");
                yield break;
            }

            var capturedScopeVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(BgSprAssetScope);
            var autoFrame = requestedScale <= 0f;
            var loadScale = autoFrame ? AutoFrameRefScale : requestedScale;
            var skeletonName = Path.GetFileName(name);
            var bgMaterial = GetBgSprMaterial();

            if (!TryResolveL2dAssetLocation(name, out var resolvedBaseDir, out var resolvedRelNoExt, out var resolvedLocalNoExt))
            {
                Debug.LogWarning($"[BgSprFactory] Rejected L2D path: {name}");
                debugConsole?.PrintLog($"<color=red>Rejected L2D path: {name}</color>");
                yield break;
            }

            var compositeHandle = new CompositeBgSprHandle();
            SkeletonDataAsset skeletonDataAsset = null;
            SpineAssetHandle mainHandle = null;

            yield return LoadManagedSkeletonAssetCoroutine(
                resolvedBaseDir,
                resolvedRelNoExt,
                skeletonName,
                bgMaterial,
                loadScale,
                (asset, h, atlasTxt) =>
                {
                    skeletonDataAsset = asset;
                    mainHandle = h;
                    if (h != null) compositeHandle.SkeletonHandles.Add(h);
                    if (atlasTxt != null) compositeHandle.ExtraObjects.Add(atlasTxt);
                },
                SafePathResolver.IsHttpRoot(resolvedBaseDir) ? null : debugConsole);

            if (!IsLoadStillValid(id, token, loadVersion, capturedScopeVersion))
            {
                compositeHandle.Dispose();
                yield break;
            }

            if (skeletonDataAsset == null && SafePathResolver.IsHttpRoot(l2dDataPath) && !string.IsNullOrEmpty(sprDataPath))
            {
                var fallbackRel = NormalizeRelativeAssetNoExt(name);
                if (!string.IsNullOrEmpty(fallbackRel))
                {
                    yield return LoadManagedSkeletonAssetCoroutine(
                        sprDataPath,
                        fallbackRel,
                        skeletonName,
                        bgMaterial,
                        loadScale,
                        (asset, h, atlasTxt) =>
                        {
                            skeletonDataAsset = asset;
                            mainHandle = h;
                            if (h != null) compositeHandle.SkeletonHandles.Add(h);
                            if (atlasTxt != null) compositeHandle.ExtraObjects.Add(atlasTxt);
                        },
                        debugConsole);

                    if (skeletonDataAsset != null)
                    {
                        resolvedBaseDir = sprDataPath;
                        resolvedRelNoExt = fallbackRel;
                        resolvedLocalNoExt = null;
                    }
                }
            }

            if (!IsLoadStillValid(id, token, loadVersion, capturedScopeVersion) || skeletonDataAsset == null || mainHandle == null)
            {
                compositeHandle.Dispose();
                yield break;
            }

            var assetStem = Path.GetFileNameWithoutExtension(skeletonName);
            var assetKey = string.IsNullOrEmpty(assetStem) ? skeletonName : assetStem;

            // 发现并加载伴随骨架：伴随背景 (*_bg / *_home_background) 以及过场骨架 (*_scene / *_Scene_0 / *_00 / *_01)。
            DiscoverCompanionSkeletons(
                resolvedBaseDir,
                resolvedRelNoExt,
                resolvedLocalNoExt,
                out var bgCompanionRel,
                out var sceneCompanionRels);

            SkeletonDataAsset bgCompanionAsset = null;
            SpineAssetHandle bgCompanionHandle = null;
            string bgCompanionStem = null;
            if (!string.IsNullOrEmpty(bgCompanionRel))
            {
                bgCompanionStem = Path.GetFileName(bgCompanionRel);
                yield return LoadManagedSkeletonAssetCoroutine(
                    resolvedBaseDir,
                    bgCompanionRel,
                    bgCompanionStem,
                    bgMaterial,
                    loadScale,
                    (asset, h, atlasTxt) =>
                    {
                        bgCompanionAsset = asset;
                        bgCompanionHandle = h;
                        if (h != null) compositeHandle.SkeletonHandles.Add(h);
                        if (atlasTxt != null) compositeHandle.ExtraObjects.Add(atlasTxt);
                    },
                    debugConsole);

                if (!IsLoadStillValid(id, token, loadVersion, capturedScopeVersion))
                {
                    compositeHandle.Dispose();
                    yield break;
                }
            }

            var loadedScenes = new List<(string stem, SkeletonDataAsset asset, SpineAssetHandle handle)>();
            for (var i = 0; i < sceneCompanionRels.Count; i++)
            {
                var sceneRel = sceneCompanionRels[i];
                var sceneStem = Path.GetFileName(sceneRel);
                SkeletonDataAsset loadedSceneAsset = null;
                SpineAssetHandle loadedSceneHandle = null;

                yield return LoadManagedSkeletonAssetCoroutine(
                    resolvedBaseDir,
                    sceneRel,
                    sceneStem,
                    bgMaterial,
                    loadScale,
                    (asset, h, atlasTxt) =>
                    {
                        loadedSceneAsset = asset;
                        loadedSceneHandle = h;
                        if (h != null) compositeHandle.SkeletonHandles.Add(h);
                        if (atlasTxt != null) compositeHandle.ExtraObjects.Add(atlasTxt);
                    },
                    debugConsole);

                if (!IsLoadStillValid(id, token, loadVersion, capturedScopeVersion))
                {
                    compositeHandle.Dispose();
                    yield break;
                }

                if (loadedSceneAsset != null && loadedSceneHandle != null)
                {
                    loadedScenes.Add((sceneStem, loadedSceneAsset, loadedSceneHandle));
                }
            }

            L2dTimelineData loadedTimeline = null;
            yield return LoadTimelineCoroutine(
                resolvedBaseDir,
                resolvedRelNoExt,
                resolvedLocalNoExt,
                id,
                tl => loadedTimeline = tl);

            if (!IsLoadStillValid(id, token, loadVersion, capturedScopeVersion))
            {
                compositeHandle.Dispose();
                yield break;
            }

            EnsureBgSprBase();

            if (bgSprList.TryGetValue(id, out var existing) && existing != null)
            {
                existing.animVersion++;
                existing.allowSpineVoiceEvents = false;
                existing.activeVoicePartFilter = null;
                StopEntryCoroutines(existing);
                UnbindEntrySpineEvents(existing);
                if (existing.assetHandle == null)
                {
                    DestroyUnmanagedEntryObjects(existing);
                }
                bgSprList.Remove(id);
            }

            var go = new GameObject(id);
            mainHandle.RootObject = go;
            go.transform.SetParent(bgSprBase.transform, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localScale = Vector3.one;

            var skeletonAnimation = SkeletonAnimation.AddToGameObject(go, skeletonDataAsset);
            skeletonAnimation.Initialize(false);
            if (skeletonAnimation.AnimationState?.Data != null)
            {
                skeletonAnimation.AnimationState.Data.DefaultMix = 0.2f;
            }
            skeletonAnimation.Skeleton.SetSlotsToSetupPose();

            var skeletonData = skeletonAnimation.Skeleton.Data;
            var hasExplicitLoadAnim = !string.IsNullOrEmpty(requestedAnim);
            var defaultIdleAnim = SelectAnimationName(skeletonData, requestedAnim);
            var entryAnim = skeletonData.FindAnimation("Start_Idle_01") != null ? "Start_Idle_01" : null;
            if (!string.IsNullOrEmpty(defaultIdleAnim))
            {
                skeletonAnimation.AnimationState.SetAnimation(0, defaultIdleAnim, true);
            }

            skeletonAnimation.Update(0f);
            skeletonAnimation.LateUpdate();

            var meshRenderer = go.GetComponent<MeshRenderer>();
            if (meshRenderer != null)
            {
                // Keep sortingOrder 0 to match BackSide (z=+10), SprBase (z=0), and FrontSide (z=-5)
                // so Unity sorts all transparent layers strictly by camera Z depth.
                meshRenderer.sortingOrder = 0;
            }

            Vector2 boundsSize;
            Vector3 boundsCenterWorld;

            if (meshRenderer != null && meshRenderer.bounds.size.x > 0.001f && meshRenderer.bounds.size.y > 0.001f)
            {
                boundsSize = new Vector2(meshRenderer.bounds.size.x, meshRenderer.bounds.size.y);
                boundsCenterWorld = meshRenderer.bounds.center;
            }
            else
            {
                boundsSize = new Vector2(
                    Mathf.Abs(skeletonData.Width) * loadScale,
                    Mathf.Abs(skeletonData.Height) * loadScale);
                if (boundsSize.x > 0.001f && boundsSize.y > 0.001f)
                {
                    boundsCenterWorld = bgSprBase.transform.position + new Vector3(
                        (skeletonData.X + skeletonData.Width * 0.5f) * loadScale,
                        (skeletonData.Y + skeletonData.Height * 0.5f) * loadScale,
                        0f);
                }
                else
                {
                    boundsCenterWorld = bgSprBase.transform.position;
                }
            }

            var localCenterOffset = boundsCenterWorld - bgSprBase.transform.position;

            GetLiveCameraViewSize(out var viewW, out var viewH);

            if (autoFrame)
            {
                var fitScale = 1f;
                if (boundsSize.x > 0.001f && boundsSize.y > 0.001f)
                {
                    fitScale = Mathf.Clamp(Mathf.Max(viewW / boundsSize.x, viewH / boundsSize.y) * AutoFrameOverscan, 0.05f, 10f);
                }

                go.transform.localScale = new Vector3(fitScale, fitScale, 1f);
                go.transform.localPosition = new Vector3(-localCenterOffset.x * fitScale, -localCenterOffset.y * fitScale, 0f);
            }
            else
            {
                go.transform.localScale = Vector3.one;
                go.transform.localPosition = new Vector3(-localCenterOffset.x, -localCenterOffset.y, 0f);
            }

            if (bgSprTransformPivot != null)
            {
                go.transform.SetParent(bgSprTransformPivot.transform, false);
            }

            var entry = new BgSprEntry
            {
                gameObject = go,
                skeletonAnimation = skeletonAnimation,
                assetHandle = compositeHandle,
                baseLocalPosition = go.transform.localPosition,
                baseLocalScale = go.transform.localScale,
                moveTargetLocalPos = go.transform.localPosition,
                scaleTargetLocalScale = go.transform.localScale,
                autoFrame = autoFrame,
                boundsSize = boundsSize,
                localCenterOffset = localCenterOffset,
                userOffset = Vector2.zero,
                userScale = 1f,
                defaultIdleAnim = defaultIdleAnim,
                entryAnim = entryAnim,
                hasExplicitLoadAnim = hasExplicitLoadAnim,
                assetKey = assetKey,
                boundBgm = boundBgm,
                initialBoundBgm = boundBgm,
                initialSkinName = skeletonAnimation.Skeleton?.Skin?.Name,
                timelineData = loadedTimeline
            };

            entry.spineEventHandler = (trackEntry, e) => OnSpineEvent(entry, trackEntry, e);
            compositeHandle.BeforeDispose = () => UnbindEntrySpineEvents(entry);

            if (skeletonAnimation.AnimationState != null)
            {
                skeletonAnimation.AnimationState.Event += entry.spineEventHandler;
            }

            var parentTransform = (bgSprTransformPivot != null ? bgSprTransformPivot : bgSprBase).transform;

            if (bgCompanionAsset != null && bgCompanionHandle != null)
            {
                var bgGo = new GameObject($"{id}_bg");
                bgCompanionHandle.RootObject = bgGo;
                bgGo.transform.SetParent(parentTransform, false);
                bgGo.transform.localPosition = entry.baseLocalPosition + new Vector3(0f, 0f, CompanionBgZOffset);
                bgGo.transform.localScale = entry.baseLocalScale;

                var bgAnimComp = SkeletonAnimation.AddToGameObject(bgGo, bgCompanionAsset);
                bgAnimComp.Initialize(false);
                if (bgAnimComp.AnimationState?.Data != null)
                {
                    bgAnimComp.AnimationState.Data.DefaultMix = 0.2f;
                }
                bgAnimComp.Skeleton.SetSlotsToSetupPose();

                var bgSkelData = bgAnimComp.Skeleton?.Data ?? bgCompanionAsset.GetSkeletonData(false);
                var bgDefaultAnim = SelectAnimationName(bgSkelData, null);
                var bgEntryAnim = FindAnimationExactIgnoreCase(bgSkelData, "Start_Idle_01");
                if (!string.IsNullOrEmpty(bgDefaultAnim))
                {
                    bgAnimComp.AnimationState.SetAnimation(0, bgDefaultAnim, true);
                }
                bgAnimComp.Update(0f);
                bgAnimComp.LateUpdate();

                if (bgAnimComp.AnimationState != null)
                {
                    bgAnimComp.AnimationState.Event += entry.spineEventHandler;
                }

                var bgMr = bgGo.GetComponent<MeshRenderer>();
                if (bgMr != null)
                {
                    bgMr.sortingOrder = 0;
                }

                bgGo.SetActive(false);
                entry.bgLayer = new CompanionSkeleton
                {
                    stem = bgCompanionStem,
                    gameObject = bgGo,
                    skeletonAnimation = bgAnimComp,
                    defaultAnim = bgDefaultAnim,
                    entryAnim = bgEntryAnim,
                    zOffset = CompanionBgZOffset
                };
            }

            for (var i = 0; i < loadedScenes.Count; i++)
            {
                var sceneItem = loadedScenes[i];
                // 多个连续过场骨架（如 Shigure_00 -> Shigure_01）按顺序排布深度：靠前者位于更前方，淡出时自然露出后段。
                var zOffset = CompanionSceneBaseZOffset - (loadedScenes.Count - 1 - i) * CompanionSceneLayerZStep;

                var sceneGo = new GameObject(loadedScenes.Count == 1 ? id + "_scene" : $"{id}_scene_{i}");
                sceneItem.handle.RootObject = sceneGo;
                sceneGo.transform.SetParent(parentTransform, false);
                sceneGo.transform.localPosition = entry.baseLocalPosition + new Vector3(0f, 0f, zOffset);
                sceneGo.transform.localScale = entry.baseLocalScale;

                var sceneAnimComp = SkeletonAnimation.AddToGameObject(sceneGo, sceneItem.asset);
                sceneAnimComp.Initialize(false);
                if (sceneAnimComp.AnimationState?.Data != null)
                {
                    sceneAnimComp.AnimationState.Data.DefaultMix = 0.2f;
                }
                sceneAnimComp.Skeleton.SetSlotsToSetupPose();

                var sceneSkeletonData = sceneAnimComp.Skeleton?.Data ?? sceneItem.asset.GetSkeletonData(false);
                var introSceneAnim = SelectSceneIntroAnimationName(sceneSkeletonData);
                if (!string.IsNullOrEmpty(introSceneAnim))
                {
                    sceneAnimComp.AnimationState.SetAnimation(0, introSceneAnim, false);
                }
                sceneAnimComp.Update(0f);
                sceneAnimComp.LateUpdate();

                if (sceneAnimComp.AnimationState != null)
                {
                    sceneAnimComp.AnimationState.Event += entry.spineEventHandler;
                }

                var sceneMeshRenderer = sceneGo.GetComponent<MeshRenderer>();
                if (sceneMeshRenderer != null)
                {
                    sceneMeshRenderer.sortingOrder = 0;
                }

                sceneGo.SetActive(false);
                var companion = new CompanionSkeleton
                {
                    stem = sceneItem.stem,
                    gameObject = sceneGo,
                    skeletonAnimation = sceneAnimComp,
                    defaultAnim = introSceneAnim,
                    entryAnim = introSceneAnim,
                    zOffset = zOffset
                };
                entry.sceneLayers.Add(companion);

                if (i == 0)
                {
                    entry.introSceneGo = sceneGo;
                    entry.introSceneAnimation = sceneAnimComp;
                    entry.introSceneAnim = introSceneAnim;
                }
            }

            if (!IsLoadStillValid(id, token, loadVersion, capturedScopeVersion))
            {
                compositeHandle.Dispose();
                yield break;
            }
            RuntimeAssetRegistry.Shared.RegisterOrReplaceHandle(BgSprAssetScope, id, compositeHandle);
            bgSprList[id] = entry;
            go.SetActive(false);

            debugConsole?.PrintLog($"Load BgSpr: <color=lime>{id}</color>");
        }

        private IEnumerator LoadAndCreateSpineBgCoroutine(string id, string name, float requestedScale, string requestedAnim, int loadVersion, long token)
        {
            if (sprFactory == null)
            {
                debugConsole?.PrintLog("<color=red>BgSprFactory missing SprFactory reference</color>");
                yield break;
            }

            var capturedScopeVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(BgSprAssetScope);
            var autoFrame = requestedScale <= 0f;
            var loadScale = autoFrame ? AutoFrameRefScale : requestedScale;
            var skeletonName = Path.GetFileName(name);
            var bgMaterial = GetBgSprMaterial();

            if (!TryResolveSpineBgAssetLocation(name, out var resolvedBaseDir, out var resolvedRelNoExt, out _))
            {
                Debug.LogWarning($"[BgSprFactory] Rejected SpineBG path: {name}");
                debugConsole?.PrintLog($"<color=red>Rejected SpineBG path: {name}</color>");
                yield break;
            }

            var compositeHandle = new CompositeBgSprHandle();
            SkeletonDataAsset skeletonDataAsset = null;
            SpineAssetHandle mainHandle = null;

            yield return LoadManagedSkeletonAssetCoroutine(
                resolvedBaseDir,
                resolvedRelNoExt,
                skeletonName,
                bgMaterial,
                loadScale,
                (asset, h, atlasTxt) =>
                {
                    skeletonDataAsset = asset;
                    mainHandle = h;
                    if (h != null) compositeHandle.SkeletonHandles.Add(h);
                    if (atlasTxt != null) compositeHandle.ExtraObjects.Add(atlasTxt);
                },
                SafePathResolver.IsHttpRoot(resolvedBaseDir) ? null : debugConsole);

            if (!IsLoadStillValid(id, token, loadVersion, capturedScopeVersion))
            {
                compositeHandle.Dispose();
                yield break;
            }

            if (skeletonDataAsset == null && SafePathResolver.IsHttpRoot(spineBgDataPath))
            {
                var fallbackRel = NormalizeRelativeAssetNoExt(name);
                if (!string.IsNullOrEmpty(fallbackRel) && !string.IsNullOrEmpty(l2dDataPath))
                {
                    resolvedBaseDir = l2dDataPath;
                    resolvedRelNoExt = fallbackRel;
                    yield return LoadManagedSkeletonAssetCoroutine(
                        resolvedBaseDir,
                        resolvedRelNoExt,
                        skeletonName,
                        bgMaterial,
                        loadScale,
                        (asset, h, atlasTxt) =>
                        {
                            skeletonDataAsset = asset;
                            mainHandle = h;
                            if (h != null) compositeHandle.SkeletonHandles.Add(h);
                            if (atlasTxt != null) compositeHandle.ExtraObjects.Add(atlasTxt);
                        },
                        SafePathResolver.IsHttpRoot(l2dDataPath) ? null : debugConsole);
                }

                if (!IsLoadStillValid(id, token, loadVersion, capturedScopeVersion))
                {
                    compositeHandle.Dispose();
                    yield break;
                }

                if (skeletonDataAsset == null && SafePathResolver.IsHttpRoot(l2dDataPath) &&
                    !string.IsNullOrEmpty(fallbackRel) && !string.IsNullOrEmpty(sprDataPath))
                {
                    resolvedBaseDir = sprDataPath;
                    resolvedRelNoExt = fallbackRel;
                    yield return LoadManagedSkeletonAssetCoroutine(
                        resolvedBaseDir,
                        resolvedRelNoExt,
                        skeletonName,
                        bgMaterial,
                        loadScale,
                        (asset, h, atlasTxt) =>
                        {
                            skeletonDataAsset = asset;
                            mainHandle = h;
                            if (h != null) compositeHandle.SkeletonHandles.Add(h);
                            if (atlasTxt != null) compositeHandle.ExtraObjects.Add(atlasTxt);
                        },
                        debugConsole);
                }
            }

            if (!IsLoadStillValid(id, token, loadVersion, capturedScopeVersion) || skeletonDataAsset == null || mainHandle == null)
            {
                compositeHandle.Dispose();
                yield break;
            }

            var assetStem = Path.GetFileNameWithoutExtension(skeletonName);
            var assetKey = string.IsNullOrEmpty(assetStem) ? skeletonName : assetStem;

            // Match the resolved SpineBG path, including L2D-relative aliases. A namesake
            // loaded from Spr or another L2D directory has no verified scenario wrapper.
            var resolvedPath = BuildPath(resolvedBaseDir, resolvedRelNoExt);
            var scenarioPrefix = spineBgDataPath.Replace('\\', '/').TrimEnd('/') + "/";
            var isScenarioAsset = resolvedPath.Replace('\\', '/').StartsWith(scenarioPrefix, StringComparison.OrdinalIgnoreCase);
            var isSc11000 = string.Equals(resolvedPath, BuildPath(spineBgDataPath, "SC11000_01"), StringComparison.OrdinalIgnoreCase);
            PrefabFraming framing = null;
            if (autoFrame)
            {
                bool matched = isScenarioAsset && FramingByAsset.Value.TryGetValue(assetKey, out framing);
                if (framing == null)
                    Debug.Log($"[SpineBG] {assetKey}: {(matched ? "ambiguous wrapper" : "no verified wrapper")}, using bounds.");
            }

            EnsureBgSprBase();

            if (bgSprList.TryGetValue(id, out var existing) && existing != null)
            {
                existing.animVersion++;
                existing.allowSpineVoiceEvents = false;
                existing.activeVoicePartFilter = null;
                StopEntryCoroutines(existing);
                UnbindEntrySpineEvents(existing);
                if (existing.assetHandle == null)
                {
                    DestroyUnmanagedEntryObjects(existing);
                }
                bgSprList.Remove(id);
            }

            var go = new GameObject(id);
            mainHandle.RootObject = go;
            go.transform.SetParent(bgSprBase.transform, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localScale = Vector3.one;

            Transform aspectRoot = null;
            var renderNode = framing != null ? CreatePrefabRenderer(go.transform, framing, out aspectRoot) : go;
            var skeletonAnimation = SkeletonAnimation.AddToGameObject(renderNode, skeletonDataAsset);
            skeletonAnimation.Initialize(false);
            if (skeletonAnimation.AnimationState?.Data != null)
            {
                skeletonAnimation.AnimationState.Data.DefaultMix = 0.2f;
            }
            skeletonAnimation.Skeleton.SetSlotsToSetupPose();

            var skeletonData = skeletonAnimation.Skeleton.Data;
            var hasExplicitLoadAnim = !string.IsNullOrEmpty(requestedAnim);
            var defaultIdleAnim = SelectDefaultSpineBgAnim(skeletonData, requestedAnim);
            var entryAnim = FindAnimationExactIgnoreCase(skeletonData, "Start_Idle_01")
                ?? FindAnimationExactIgnoreCase(skeletonData, "Start01_Idle_01");
            if (!string.IsNullOrEmpty(defaultIdleAnim))
            {
                skeletonAnimation.AnimationState.SetAnimation(0, defaultIdleAnim, true);
            }

            skeletonAnimation.Update(0f);
            skeletonAnimation.LateUpdate();

            var meshRenderer = renderNode.GetComponent<MeshRenderer>();
            if (meshRenderer != null)
            {
                meshRenderer.sortingOrder = 0;
            }

            var boundsSize = Vector2.zero;
            var localCenterOffset = Vector3.zero;
            if (framing == null)
            {
                // Unknown prefab framing: retain AS's legacy bounds-based default for other
                // assets, and the existing centered placement for an explicit load scale.
                if (meshRenderer != null && meshRenderer.bounds.size.x > 0.001f && meshRenderer.bounds.size.y > 0.001f)
                {
                    boundsSize = meshRenderer.bounds.size;
                    localCenterOffset = meshRenderer.bounds.center - bgSprBase.transform.position;
                }
                else
                {
                    boundsSize = new Vector2(Mathf.Abs(skeletonData.Width), Mathf.Abs(skeletonData.Height)) * loadScale;
                    if (boundsSize.x > 0.001f && boundsSize.y > 0.001f)
                    {
                        localCenterOffset = new Vector3(skeletonData.X + skeletonData.Width * 0.5f,
                            skeletonData.Y + skeletonData.Height * 0.5f, 0f) * loadScale;
                    }
                }
                go.transform.localPosition = new Vector3(-localCenterOffset.x, -localCenterOffset.y, 0f);
            }

            if (bgSprTransformPivot != null)
            {
                go.transform.SetParent(bgSprTransformPivot.transform, false);
            }

            var entry = new BgSprEntry
            {
                gameObject = go,
                skeletonAnimation = skeletonAnimation,
                assetHandle = compositeHandle,
                baseLocalPosition = go.transform.localPosition,
                baseLocalScale = go.transform.localScale,
                moveTargetLocalPos = go.transform.localPosition,
                scaleTargetLocalScale = go.transform.localScale,
                autoFrame = autoFrame,
                framing = framing,
                aspectRoot = aspectRoot,
                boundsSize = boundsSize,
                localCenterOffset = localCenterOffset,
                userOffset = Vector2.zero,
                userScale = 1f,
                defaultIdleAnim = defaultIdleAnim,
                entryAnim = entryAnim,
                hasExplicitLoadAnim = hasExplicitLoadAnim,
                isSpineBg = true,
                assetKey = assetKey,
                boundBgm = null,
                initialBoundBgm = null,
                initialSkinName = skeletonAnimation.Skeleton?.Skin?.Name,
                timelineData = null,
                allowSpineVoiceEvents = false
            };

            GetLiveCameraViewSize(out var viewW, out var viewH);
            ApplyAutoFrameLayout(entry, viewW, viewH);
            if (isSc11000) BindSc11000Effects(entry, loadScale);
            if (framing != null)
            {
                GetViewport(out var viewportWidth, out var viewportHeight, out _);
                Debug.Log($"[SpineBG] {assetKey} at {viewportWidth}x{viewportHeight}: {aspectRoot.name} scale {aspectRoot.localScale.x:F6}");
            }

            entry.spineEventHandler = (trackEntry, e) => OnSpineEvent(entry, trackEntry, e);
            compositeHandle.BeforeDispose = () => UnbindEntrySpineEvents(entry);
            if (skeletonAnimation.AnimationState != null)
            {
                skeletonAnimation.AnimationState.Event += entry.spineEventHandler;
            }

            if (!IsLoadStillValid(id, token, loadVersion, capturedScopeVersion))
            {
                compositeHandle.Dispose();
                yield break;
            }
            RuntimeAssetRegistry.Shared.RegisterOrReplaceHandle(BgSprAssetScope, id, compositeHandle);
            ApplyScenarioColorFilter(compositeHandle);
            bgSprList[id] = entry;
            go.SetActive(false);

            debugConsole?.PrintLog($"Load SpineBG: <color=lime>{id}</color>");
        }

        public void SpineBgCommand(string command)
        {
            var tokens = CommandTokenizer.SplitValues(command);
            if (tokens.Length == 0) return;

            var startIndex = 0;
            if (tokens.Length >= 2 &&
                tokens[0].Equals("bg", StringComparison.OrdinalIgnoreCase) &&
                tokens[1].Equals("spine", StringComparison.OrdinalIgnoreCase))
            {
                startIndex = 2;
            }
            else if (tokens[0].Equals("spinebg", StringComparison.OrdinalIgnoreCase))
            {
                startIndex = 1;
            }

            if (startIndex >= tokens.Length) return;

            var sub = tokens[startIndex].ToLowerInvariant();
            switch (sub)
            {
                case "hide":
                    if (tokens.Length > startIndex + 1)
                    {
                        var targetId = tokens[startIndex + 1];
                        if (TryGetEntry(targetId, out var hideEntry))
                        {
                            hideEntry.animVersion++;
                            hideEntry.allowSpineVoiceEvents = false;
                            hideEntry.activeVoicePartFilter = null;
                            StopEntryCoroutines(hideEntry);
                            hideEntry.gameObject.SetActive(false);
                        }
                        SyncBackdropVisibility();
                    }
                    else
                    {
                        HideActiveSpineBgs();
                    }
                    break;

                case "anim":
                    if (tokens.Length >= startIndex + 3)
                    {
                        HandleSpineBgAnim(tokens[startIndex + 1], tokens[startIndex + 2], tokens, startIndex + 3);
                    }
                    break;

                case "anims":
                    if (tokens.Length >= startIndex + 2)
                    {
                        HandleSpineBgAnims(tokens[startIndex + 1]);
                    }
                    break;

                case "show":
                    if (tokens.Length >= startIndex + 2)
                    {
                        HandleSpineBgShow(tokens[startIndex + 1], tokens, startIndex + 2);
                    }
                    break;

                default:
                    HandleSpineBgShow(tokens[startIndex], tokens, startIndex + 1);
                    break;
            }
        }

        public void HideActiveSpineBgs()
        {
            HideActiveSpineBgsExcept(null);
        }

        /// <summary>
        /// 一键隐藏所有激活的普通 L2D 和 SpineBG，供 bg set 切回普通背景时避免 L2D 遮挡。
        /// </summary>
        public void HideActiveAllL2d()
        {
            HideActiveAllL2d(null);
        }

        public void HideActiveAllL2d(string exceptSpineBgId)
        {
            var hadActiveL2d = false;
            foreach (var kv in bgSprList)
            {
                var entry = kv.Value;
                if (entry == null) continue;
                if (!string.IsNullOrEmpty(exceptSpineBgId) &&
                    entry.isSpineBg &&
                    string.Equals(kv.Key, exceptSpineBgId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var wasActive = (entry.gameObject != null && entry.gameObject.activeSelf) ||
                                (entry.bgLayer != null && entry.bgLayer.gameObject != null && entry.bgLayer.gameObject.activeSelf) ||
                                IsAnySceneLayerActive(entry) ||
                                entry.timelinePlaying;
                if (!wasActive) continue;

                if (!entry.isSpineBg)
                {
                    hadActiveL2d = true;
                }

                entry.animVersion++;
                entry.allowSpineVoiceEvents = false;
                entry.activeVoicePartFilter = null;
                entry.timelinePlaying = false;
                StopPatMotion(entry);
                StopEntryCoroutines(entry);
                if (entry.gameObject != null)
                {
                    entry.gameObject.SetActive(false);
                }
                SetBgLayerActive(entry, false);
                SetAllSceneLayersActive(entry, false);
            }

            activeL2dId = null;
            SyncBackdropVisibility();
            if (hadActiveL2d)
            {
                onL2dHideUiChanged?.Invoke(false);
                HandleL2dExitAudio(keepBgm: false, restoreBgm: false, stopBgm: false, keepVoice: false);
            }
        }

        /// <summary>同 <see cref="HideActiveAllL2d"/>。</summary>
        public void HideActiveL2dAndSpineBgs()
        {
            HideActiveAllL2d();
        }

        private void HideActiveSpineBgsExcept(string exceptId)
        {
            foreach (var kv in bgSprList)
            {
                if (!string.IsNullOrEmpty(exceptId) && kv.Key == exceptId) continue;
                var entry = kv.Value;
                if (entry != null && entry.isSpineBg && entry.gameObject != null && entry.gameObject.activeSelf)
                {
                    entry.animVersion++;
                    StopEntryCoroutines(entry);
                    entry.gameObject.SetActive(false);
                }
            }
            SyncBackdropVisibility();
        }

        private void HandleSpineBgShow(string id, string[] tokens, int argStartIndex)
        {
            if (string.IsNullOrEmpty(id)) return;
            if (!TryGetEntry(id, out var entry)) return;

            var playIntro = false;
            string requestedAnim = null;
            var loop = true;
            for (var i = argStartIndex; i < tokens.Length; i++)
            {
                var tok = tokens[i];
                if (tok.Equals("loop", StringComparison.OrdinalIgnoreCase) ||
                    tok.Equals("true", StringComparison.OrdinalIgnoreCase))
                {
                    loop = true;
                }
                else if (tok.Equals("once", StringComparison.OrdinalIgnoreCase) ||
                         tok.Equals("false", StringComparison.OrdinalIgnoreCase))
                {
                    loop = false;
                }
                else if (tok.Equals("intro", StringComparison.OrdinalIgnoreCase))
                {
                    playIntro = true;
                }
                else if (string.IsNullOrEmpty(requestedAnim))
                {
                    requestedAnim = tok;
                }
            }

            HideActiveAllL2d(exceptSpineBgId: id);
            HideActiveSpineBgsExcept(id);

            StopEntryCoroutines(entry);
            entry.animVersion++;
            entry.allowSpineVoiceEvents = autoVoiceEnabled;
            entry.activeVoicePartFilter = null;
            entry.timelinePlaying = false;
            SetBgLayerActive(entry, false);
            SetAllSceneLayersActive(entry, false);

            entry.userOffset = Vector2.zero;
            entry.userScale = 1f;
            GetLiveCameraViewSize(out var viewW, out var viewH);
            ApplyAutoFrameLayout(entry, viewW, viewH);

            var skeletonData = GetSkeletonData(entry);
            var state = entry.skeletonAnimation != null ? entry.skeletonAnimation.AnimationState : null;
            entry.playSc11000IntroEffects = playIntro;
            if (playIntro && string.Equals(entry.assetKey, "SC11000_01", StringComparison.OrdinalIgnoreCase))
                foreach (var slot in particleTextures.Values) slot.Load(particleDataRoot);
            if (state != null)
            {
                state.ClearTracks();
                entry.skeletonAnimation.Skeleton?.SetToSetupPose();

                if (playIntro && !string.IsNullOrEmpty(entry.entryAnim))
                {
                    state.SetAnimation(0, entry.entryAnim, false);
                    if (!string.IsNullOrEmpty(entry.defaultIdleAnim) &&
                        !string.Equals(entry.entryAnim, entry.defaultIdleAnim, StringComparison.OrdinalIgnoreCase))
                    {
                        var idleEntry = state.AddAnimation(0, entry.defaultIdleAnim, true, 0f);
                        if (string.Equals(entry.assetKey, "SC11000_01", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(entry.entryAnim, "Start_Idle_01", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(entry.defaultIdleAnim, "Idle_01", StringComparison.OrdinalIgnoreCase))
                        {
                            // The official Timeline slots are adjacent, with no blend at the join.
                            idleEntry.SetMixDuration(0f, 0f);
                        }
                    }
                }
                else
                {
                    var matchedAnim = !string.IsNullOrEmpty(requestedAnim)
                        ? FindAnimationExactIgnoreCase(skeletonData, requestedAnim)
                        : null;

                    if (!string.IsNullOrEmpty(matchedAnim))
                    {
                        state.SetAnimation(0, matchedAnim, loop);
                    }
                    else
                    {
                        if (!string.IsNullOrEmpty(requestedAnim))
                        {
                            debugConsole?.PrintLog($"<color=yellow>SpineBG animation not found: {id} -> {requestedAnim}</color>");
                        }
                        if (!string.IsNullOrEmpty(entry.defaultIdleAnim))
                        {
                            state.SetAnimation(0, entry.defaultIdleAnim, true);
                        }
                    }
                }

                entry.skeletonAnimation.Update(0f);
                entry.skeletonAnimation.LateUpdate();
            }

            entry.gameObject.SetActive(true);
            SyncBackdropVisibility();
        }

        private void HandleSpineBgAnim(string id, string animName, string[] tokens, int flagStartIndex)
        {
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(animName)) return;
            if (!TryGetEntry(id, out var entry)) return;

            var loop = true;
            for (var i = flagStartIndex; i < tokens.Length; i++)
            {
                var tok = tokens[i];
                if (tok.Equals("once", StringComparison.OrdinalIgnoreCase) ||
                    tok.Equals("false", StringComparison.OrdinalIgnoreCase))
                {
                    loop = false;
                }
                else if (tok.Equals("loop", StringComparison.OrdinalIgnoreCase) ||
                         tok.Equals("true", StringComparison.OrdinalIgnoreCase))
                {
                    loop = true;
                }
            }

            var skeletonData = GetSkeletonData(entry);
            var matchedAnim = FindAnimationExactIgnoreCase(skeletonData, animName);
            if (string.IsNullOrEmpty(matchedAnim))
            {
                debugConsole?.PrintLog($"<color=yellow>SpineBG animation not found: {id} -> {animName}</color>");
                return;
            }

            HideActiveAllL2d(exceptSpineBgId: id);
            HideActiveSpineBgsExcept(id);

            var wasActive = entry.gameObject.activeSelf;
            entry.playSc11000IntroEffects = false;
            StopEntryCoroutines(entry);
            entry.animVersion++;
            entry.allowSpineVoiceEvents = autoVoiceEnabled;
            entry.activeVoicePartFilter = null;
            entry.timelinePlaying = false;
            SetBgLayerActive(entry, false);
            SetAllSceneLayersActive(entry, false);

            var state = entry.skeletonAnimation != null ? entry.skeletonAnimation.AnimationState : null;
            if (state != null)
            {
                if (!wasActive)
                {
                    state.ClearTracks();
                    entry.skeletonAnimation.Skeleton?.SetToSetupPose();
                }
                state.SetAnimation(0, matchedAnim, loop);
                entry.skeletonAnimation.Update(0f);
                entry.skeletonAnimation.LateUpdate();
            }

            if (!wasActive)
            {
                entry.gameObject.SetActive(true);
            }
            SyncBackdropVisibility();
        }

        private void HandleSpineBgAnims(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            if (!TryGetEntry(id, out var entry)) return;

            var skeletonData = GetSkeletonData(entry);
            if (skeletonData == null)
            {
                debugConsole?.PrintLog($"<color=yellow>BgSpr has no SkeletonData: {id}</color>");
                return;
            }

            var animNames = new List<string>(skeletonData.Animations.Count);
            for (var i = 0; i < skeletonData.Animations.Count; i++)
            {
                var anim = skeletonData.Animations.Items[i];
                if (anim != null) animNames.Add(anim.Name);
            }

            var joined = animNames.Count > 0 ? string.Join(", ", animNames) : "(none)";
            debugConsole?.PrintLog($"BgSpr anims [{id}] ({animNames.Count}): <color=cyan>{joined}</color>");
            Debug.Log($"BgSpr anims [{id}] ({animNames.Count}): {joined}");
        }

        public void BgSprCommand(string commandText)
        {
            if (string.IsNullOrEmpty(commandText)) return;
            var tokens = commandText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) return;

            var verb = tokens[1].ToLowerInvariant();
            switch (verb)
            {
                case "show":
                    HandleShow(tokens);
                    break;
                case "start":
                    HandleStart(tokens);
                    break;
                case "skip":
                    HandleSkip(tokens);
                    break;
                case "hide":
                    HandleHide(tokens);
                    break;
                case "state":
                case "anim":
                    HandleState(InsertActiveL2dIdIfOmitted(tokens));
                    break;
                case "idle":
                    HandleIdle(tokens);
                    break;
                case "talk":
                case "act":
                case "pat":
                    HandleTalk(InsertActiveL2dIdIfOmitted(tokens), verb);
                    break;
                case "trackclear":
                case "cleartrack":
                    HandleTrackClear(tokens);
                    break;
                case "anims":
                case "list":
                    HandleAnims(tokens);
                    break;
                case "skin":
                    HandleSkin(tokens);
                    break;
                case "move":
                    HandleMove(tokens);
                    break;
                case "scale":
                    HandleScale(tokens);
                    break;
                case "bind":
                    HandleBind(tokens);
                    break;
                case "unbind":
                    HandleUnbind(tokens);
                    break;
                case "autobgm":
                    HandleAutoBgm(tokens);
                    break;
                case "autovoice":
                    HandleAutoVoice(tokens);
                    break;
                case "bindvoice":
                    HandleBindVoice(tokens);
                    break;
                case "unbindvoice":
                    HandleUnbindVoice(tokens);
                    break;
                case "clear":
                    HandleClear(tokens);
                    break;
            }
        }

        private static bool IsL2dEntryActive(BgSprEntry entry)
        {
            if (entry == null || entry.isSpineBg) return false;
            return (entry.gameObject != null && entry.gameObject.activeSelf)
                || (entry.bgLayer != null && entry.bgLayer.gameObject != null && entry.bgLayer.gameObject.activeSelf)
                || IsAnySceneLayerActive(entry)
                || entry.timelinePlaying;
        }

        private string FindAnyActiveL2dId(string excludeId = null)
        {
            foreach (var kv in bgSprList)
            {
                if (!string.IsNullOrEmpty(excludeId) &&
                    string.Equals(kv.Key, excludeId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (IsL2dEntryActive(kv.Value))
                {
                    return kv.Key;
                }
            }

            return null;
        }

        private string ResolveActiveL2dId()
        {
            if (!string.IsNullOrEmpty(activeL2dId) &&
                bgSprList.TryGetValue(activeL2dId, out var cur) &&
                IsL2dEntryActive(cur))
            {
                return activeL2dId;
            }

            var scanned = FindAnyActiveL2dId();
            if (!string.IsNullOrEmpty(scanned))
            {
                return scanned;
            }

            if (!string.IsNullOrEmpty(activeL2dId) &&
                bgSprList.TryGetValue(activeL2dId, out var fallback) &&
                fallback != null &&
                !fallback.isSpineBg &&
                fallback.gameObject != null)
            {
                return activeL2dId;
            }

            return null;
        }

        private string[] InsertActiveL2dIdIfOmitted(string[] tokens)
        {
            if (tokens == null || tokens.Length < 3) return tokens;
            if (bgSprList.ContainsKey(tokens[2])) return tokens;

            var fallbackId = ResolveActiveL2dId();
            if (string.IsNullOrEmpty(fallbackId)) return tokens;

            var shifted = new string[tokens.Length + 1];
            shifted[0] = tokens[0];
            shifted[1] = tokens[1];
            shifted[2] = fallbackId;
            Array.Copy(tokens, 2, shifted, 3, tokens.Length - 2);
            return shifted;
        }

        private void HandleShow(string[] tokens)
        {
            if (tokens.Length < 3) return;
            var id = tokens[2];
            if (!TryGetEntry(id, out var entry)) return;

            if (!entry.isSpineBg)
            {
                activeL2dId = id;
                HideActiveSpineBgsExcept(null);
            }
            else
            {
                HideActiveAllL2d(exceptSpineBgId: id);
            }

            foreach (var kv in bgSprList)
            {
                if (kv.Key != id && kv.Value != null && kv.Value.isSpineBg == entry.isSpineBg)
                {
                    StopPatMotion(kv.Value);
                    kv.Value.animVersion++;
                    kv.Value.allowSpineVoiceEvents = false;
                    kv.Value.activeVoicePartFilter = null;
                    kv.Value.timelinePlaying = false;
                    StopEntryCoroutines(kv.Value);
                    if (kv.Value.gameObject != null)
                    {
                        kv.Value.gameObject.SetActive(false);
                    }
                    SetBgLayerActive(kv.Value, false);
                    SetAllSceneLayersActive(kv.Value, false);
                }
            }

            StopPatMotion(entry);
            StopEntryCoroutines(entry);
            entry.animVersion++;
            entry.allowSpineVoiceEvents = false;
            entry.activeVoicePartFilter = null;
            entry.timelinePlaying = false;
            SetBgLayerActive(entry, false);
            SetAllSceneLayersActive(entry, false);

            var hideUi = false;
            var skipIntro = false;
            var forceIntro = false;
            var forceBgm = false;
            var skipBgm = false;
            string inlineBgm = null;
            var forceVoice = false;
            var skipVoice = false;
            List<string> inlineVoices = null;
            var numericArgs = new List<float>(3);
            for (var i = 3; i < tokens.Length; i++)
            {
                var tok = tokens[i];
                if (tok.Equals("hideui", StringComparison.OrdinalIgnoreCase) ||
                    tok.Equals("pure", StringComparison.OrdinalIgnoreCase))
                {
                    hideUi = true;
                }
                else if (tok.Equals("bg", StringComparison.OrdinalIgnoreCase))
                {
                    // Story background preset: skip intro cut, keep current BGM, suppress lobby voice.
                    skipIntro = true;
                    forceIntro = false;
                    skipBgm = true;
                    forceBgm = false;
                    skipVoice = true;
                    forceVoice = false;
                }
                else if (tok.Equals("nointro", StringComparison.OrdinalIgnoreCase) ||
                         tok.Equals("skipintro", StringComparison.OrdinalIgnoreCase))
                {
                    skipIntro = true;
                    forceIntro = false;
                }
                else if (tok.Equals("intro", StringComparison.OrdinalIgnoreCase) ||
                         tok.Equals("start", StringComparison.OrdinalIgnoreCase))
                {
                    forceIntro = true;
                    skipIntro = false;
                }
                else if (tok.Equals("withbgm", StringComparison.OrdinalIgnoreCase))
                {
                    forceBgm = true;
                    skipBgm = false;
                }
                else if (tok.Equals("nobgm", StringComparison.OrdinalIgnoreCase))
                {
                    skipBgm = true;
                    forceBgm = false;
                }
                else if (tok.StartsWith("bgm=", StringComparison.OrdinalIgnoreCase))
                {
                    inlineBgm = tok.Substring(4);
                }
                else if (tok.Equals("withvoice", StringComparison.OrdinalIgnoreCase))
                {
                    forceVoice = true;
                    skipVoice = false;
                }
                else if (tok.Equals("novoice", StringComparison.OrdinalIgnoreCase) ||
                         tok.Equals("mute", StringComparison.OrdinalIgnoreCase))
                {
                    skipVoice = true;
                    forceVoice = false;
                }
                else if (tok.StartsWith("voice=", StringComparison.OrdinalIgnoreCase))
                {
                    inlineVoices = ParseVoiceSpecList(tok.Substring(6));
                }
                else if (TryParseFloat(tok, out var val))
                {
                    numericArgs.Add(val);
                }
            }

            var x = numericArgs.Count >= 1 ? numericArgs[0] : 0f;
            var y = numericArgs.Count >= 2 ? numericArgs[1] : 0f;
            var scale = numericArgs.Count >= 3 ? numericArgs[2] : 1f;

            entry.userOffset = new Vector2(x, y);
            entry.userScale = scale;
            GetLiveCameraViewSize(out var viewW, out var viewH);
            ApplyAutoFrameLayout(entry, viewW, viewH);

            var shouldPlayIntro = !skipIntro
                && !string.IsNullOrEmpty(entry.entryAnim)
                && !string.IsNullOrEmpty(entry.defaultIdleAnim)
                && entry.entryAnim != entry.defaultIdleAnim
                && (forceIntro || !entry.hasExplicitLoadAnim);

            var hasIntroScene = shouldPlayIntro
                && entry.introSceneGo != null
                && !string.IsNullOrEmpty(entry.introSceneAnim);

            entry.timelineHideUiPermanent = hideUi;
            onL2dHideUiChanged?.Invoke(hideUi);

            if (!skipBgm)
            {
                var resolvedBgm = ResolveBgmForEntry(entry, inlineBgm, forceBgm);
                if (!string.IsNullOrEmpty(resolvedBgm))
                {
                    soundFactory?.PlayL2dBgm(resolvedBgm);
                }
            }

            if (shouldPlayIntro && entry.timelineData != null)
            {
                entry.timelinePlaying = true;
                ApplyEntryPosition(entry, entry.gameObject.transform.localPosition);
                ApplyEntryScale(entry, entry.gameObject.transform.localScale);
                SetBgLayerActive(entry, false);
                SetAllSceneLayersActive(entry, false);
                entry.gameObject.SetActive(false);
                SyncBackdropVisibility();
                soundFactory?.StopL2dVoice();
                entry.introCoroutine = StartCoroutine(
                    PlayTimelineCoroutine(entry, entry.animVersion, hideUi, skipVoice, inlineVoices, forceVoice));
                return;
            }

            if (hasIntroScene)
            {
                ApplyEntryPosition(entry, entry.gameObject.transform.localPosition);
                ApplyEntryScale(entry, entry.gameObject.transform.localScale);
                SetBgLayerActive(entry, false);
                SetAllSceneLayersActive(entry, false);
                entry.gameObject.SetActive(false);
                if (entry.introSceneAnimation != null)
                {
                    entry.introSceneAnimation.Update(0f);
                    entry.introSceneAnimation.LateUpdate();
                }
                entry.introSceneGo.SetActive(true);
                SyncBackdropVisibility();

                var homeData = GetSkeletonData(entry);
                var useSpineEventsForIntro = !skipVoice
                    && (inlineVoices == null || inlineVoices.Count == 0)
                    && !TryGetBoundVoice(entry, new[] { "0", "start", "start_idle_01" }, out _)
                    && (autoVoiceEnabled || forceVoice)
                    && AnimationHasVoiceEvent(entry, homeData, entry.entryAnim);

                var pendingEntryVoices = (!skipVoice && !useSpineEventsForIntro)
                    ? ResolveStartVoicesForEntry(entry, inlineVoices, forceVoice)
                    : null;
                if (skipVoice || (pendingEntryVoices != null && pendingEntryVoices.Count > 0))
                {
                    soundFactory?.StopL2dVoice();
                }

                entry.introCoroutine = StartCoroutine(
                    PlayIntroSceneThenHomeCoroutine(entry, pendingEntryVoices, entry.animVersion, useSpineEventsForIntro));
                return;
            }

            var state = entry.skeletonAnimation.AnimationState;
            state.ClearTracks();
            entry.skeletonAnimation.Skeleton.SetToSetupPose();

            if (shouldPlayIntro)
            {
                state.SetAnimation(0, entry.entryAnim, false);
                state.AddAnimation(0, entry.defaultIdleAnim, true, 0f);
            }
            else if (!string.IsNullOrEmpty(entry.defaultIdleAnim))
            {
                state.SetAnimation(0, entry.defaultIdleAnim, true);
            }

            entry.skeletonAnimation.Update(0f);
            entry.skeletonAnimation.LateUpdate();
            entry.gameObject.SetActive(true);
            ActivateBgLayerForEntry(entry, shouldPlayIntro);
            SyncBackdropVisibility();

            if (skipVoice)
            {
                DispatchStartVoice(entry, GetSkeletonData(entry), true, inlineVoices, forceVoice, false);
            }
            else if (shouldPlayIntro || forceVoice || (inlineVoices != null && inlineVoices.Count > 0))
            {
                DispatchStartVoice(entry, GetSkeletonData(entry), false, inlineVoices, forceVoice, shouldPlayIntro);
            }
        }

        private void HandleStart(string[] tokens)
        {
            if (tokens.Length < 3) return;
            var id = tokens[2];
            if (!TryGetEntry(id, out var entry)) return;

            if (!entry.isSpineBg)
            {
                activeL2dId = id;
                HideActiveSpineBgsExcept(null);
            }
            else
            {
                HideActiveAllL2d();
            }

            foreach (var kv in bgSprList)
            {
                if (kv.Key != id && kv.Value != null && kv.Value.isSpineBg == entry.isSpineBg)
                {
                    kv.Value.animVersion++;
                    kv.Value.allowSpineVoiceEvents = false;
                    kv.Value.activeVoicePartFilter = null;
                    kv.Value.timelinePlaying = false;
                    StopEntryCoroutines(kv.Value);
                    if (kv.Value.gameObject != null)
                    {
                        kv.Value.gameObject.SetActive(false);
                    }
                    SetBgLayerActive(kv.Value, false);
                    SetAllSceneLayersActive(kv.Value, false);
                }
            }

            var hideUi = false;
            var forceVoice = false;
            var skipVoice = false;
            List<string> inlineVoices = null;
            for (var i = 3; i < tokens.Length; i++)
            {
                var tok = tokens[i];
                if (tok.Equals("hideui", StringComparison.OrdinalIgnoreCase) ||
                    tok.Equals("pure", StringComparison.OrdinalIgnoreCase))
                {
                    hideUi = true;
                }
                else if (tok.Equals("withvoice", StringComparison.OrdinalIgnoreCase))
                {
                    forceVoice = true;
                    skipVoice = false;
                }
                else if (tok.Equals("novoice", StringComparison.OrdinalIgnoreCase) ||
                         tok.Equals("mute", StringComparison.OrdinalIgnoreCase))
                {
                    skipVoice = true;
                    forceVoice = false;
                }
                else if (tok.StartsWith("voice=", StringComparison.OrdinalIgnoreCase))
                {
                    inlineVoices = ParseVoiceSpecList(tok.Substring(6));
                }
            }

            InterruptIntroAndActivateMain(entry, false);
            entry.timelineHideUiPermanent = hideUi;
            if (hideUi)
            {
                onL2dHideUiChanged?.Invoke(true);
            }

            if (entry.timelineData != null)
            {
                entry.timelinePlaying = true;
                ApplyEntryPosition(entry, entry.gameObject.transform.localPosition);
                ApplyEntryScale(entry, entry.gameObject.transform.localScale);
                SetBgLayerActive(entry, false);
                SetAllSceneLayersActive(entry, false);
                entry.gameObject.SetActive(false);
                SyncBackdropVisibility();
                soundFactory?.StopL2dVoice();
                entry.introCoroutine = StartCoroutine(
                    PlayTimelineCoroutine(entry, entry.animVersion, hideUi, skipVoice, inlineVoices, forceVoice));
                return;
            }

            if (entry.introSceneGo != null && !string.IsNullOrEmpty(entry.introSceneAnim))
            {
                ApplyEntryPosition(entry, entry.gameObject.transform.localPosition);
                ApplyEntryScale(entry, entry.gameObject.transform.localScale);
                SetBgLayerActive(entry, false);
                SetAllSceneLayersActive(entry, false);
                entry.gameObject.SetActive(false);
                if (entry.introSceneAnimation != null)
                {
                    entry.introSceneAnimation.Update(0f);
                    entry.introSceneAnimation.LateUpdate();
                }
                entry.introSceneGo.SetActive(true);
                SyncBackdropVisibility();

                var homeData = GetSkeletonData(entry);
                var useSpineEventsForIntro = !skipVoice
                    && (inlineVoices == null || inlineVoices.Count == 0)
                    && !TryGetBoundVoice(entry, new[] { "0", "start", "start_idle_01" }, out _)
                    && (autoVoiceEnabled || forceVoice)
                    && AnimationHasVoiceEvent(entry, homeData, entry.entryAnim);

                var pendingEntryVoices = (!skipVoice && !useSpineEventsForIntro)
                    ? ResolveStartVoicesForEntry(entry, inlineVoices, forceVoice)
                    : null;
                if (skipVoice || (pendingEntryVoices != null && pendingEntryVoices.Count > 0))
                {
                    soundFactory?.StopL2dVoice();
                }

                entry.introCoroutine = StartCoroutine(
                    PlayIntroSceneThenHomeCoroutine(entry, pendingEntryVoices, entry.animVersion, useSpineEventsForIntro));
                return;
            }

            var state = entry.skeletonAnimation.AnimationState;
            state.ClearTracks();
            entry.skeletonAnimation.Skeleton.SetToSetupPose();

            var hasEntryAnim = !string.IsNullOrEmpty(entry.entryAnim);
            if (hasEntryAnim)
            {
                if (!string.IsNullOrEmpty(entry.defaultIdleAnim) && entry.entryAnim != entry.defaultIdleAnim)
                {
                    state.SetAnimation(0, entry.entryAnim, false);
                    state.AddAnimation(0, entry.defaultIdleAnim, true, 0f);
                }
                else
                {
                    state.SetAnimation(0, entry.entryAnim, true);
                }
            }
            else
            {
                debugConsole?.PrintLog($"<color=yellow>BgSpr entry animation 'Start_Idle_01' not found: {tokens[2]}</color>");
                if (!string.IsNullOrEmpty(entry.defaultIdleAnim))
                {
                    state.SetAnimation(0, entry.defaultIdleAnim, true);
                }
            }

            entry.skeletonAnimation.Update(0f);
            entry.skeletonAnimation.LateUpdate();
            if (entry.gameObject != null && !entry.gameObject.activeSelf)
            {
                entry.gameObject.SetActive(true);
            }
            ActivateBgLayerForEntry(entry, hasEntryAnim);
            SyncBackdropVisibility();

            DispatchStartVoice(entry, GetSkeletonData(entry), skipVoice, inlineVoices, forceVoice, hasEntryAnim);
        }

        private void HandleSkip(string[] tokens)
        {
            if (tokens.Length >= 3)
            {
                if (TryGetEntry(tokens[2], out var entry))
                {
                    SkipTimelineForEntry(entry);
                }
                return;
            }

            if (SkipActiveTimeline())
            {
                return;
            }

            var fallbackId = ResolveActiveL2dId();
            if (!string.IsNullOrEmpty(fallbackId) &&
                TryGetEntry(fallbackId, out var fallbackEntry))
            {
                SkipTimelineForEntry(fallbackEntry);
            }
        }

        public bool HasActiveL2d()
        {
            foreach (var kv in bgSprList)
            {
                var entry = kv.Value;
                if (entry != null && !entry.isSpineBg && IsL2dEntryActive(entry))
                {
                    return true;
                }
            }

            return false;
        }

        public bool IsAnyTimelinePlaying()
        {
            foreach (var kv in bgSprList)
            {
                if (kv.Value != null && kv.Value.timelinePlaying)
                {
                    return true;
                }
            }

            return false;
        }

        public bool IsAnyTalkVoicePending()
        {
            foreach (var entry in bgSprList.Values)
            {
                if (entry == null ||
                    entry.isSpineBg ||
                    entry.gameObject == null ||
                    !entry.gameObject.activeInHierarchy ||
                    !entry.allowSpineVoiceEvents ||
                    entry.skeletonAnimation == null ||
                    entry.skeletonAnimation.AnimationState == null)
                {
                    continue;
                }

                var state = entry.skeletonAnimation.AnimationState;
                if (HasPendingVoiceEventOnTrack(entry, state.GetCurrent(0)) ||
                    HasPendingVoiceEventOnTrack(entry, state.GetCurrent(1)))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Cancels any remaining Spine Talk_* voice events and smoothly closes active Talk tracks
        /// when the player advances to the next dialogue beat before the current L2D talk finishes.
        /// </summary>
        public void StopActiveTalkVoice()
        {
            foreach (var entry in bgSprList.Values)
            {
                if (entry == null ||
                    entry.isSpineBg ||
                    entry.timelinePlaying ||
                    entry.gameObject == null ||
                    !entry.gameObject.activeInHierarchy ||
                    entry.skeletonAnimation == null ||
                    entry.skeletonAnimation.AnimationState == null)
                {
                    continue;
                }

                var state = entry.skeletonAnimation.AnimationState;
                var t0 = state.GetCurrent(0);
                var t1 = state.GetCurrent(1);
                var t0IsTalk = t0 != null && t0.Animation != null &&
                               t0.Animation.Name.StartsWith("Talk_", StringComparison.OrdinalIgnoreCase);
                var t1IsTalk = t1 != null && t1.Animation != null &&
                               t1.Animation.Name.StartsWith("Talk_", StringComparison.OrdinalIgnoreCase);

                if (!t0IsTalk && !t1IsTalk)
                {
                    continue;
                }

                entry.allowSpineVoiceEvents = false;
                entry.activeVoicePartFilter = null;

                if (t1IsTalk)
                {
                    state.SetEmptyAnimation(1, 0.2f);
                }

                if (t0IsTalk && !string.IsNullOrEmpty(entry.defaultIdleAnim))
                {
                    var idleEntry = state.SetAnimation(0, entry.defaultIdleAnim, true);
                    if (idleEntry != null)
                    {
                        idleEntry.MixDuration = 0.25f;
                    }
                }
            }
        }

        private bool HasPendingVoiceEventOnTrack(BgSprEntry entry, TrackEntry track)
        {
            if (track == null || track.Loop || track.Animation == null) return false;
            if (track.TrackTime >= track.AnimationEnd) return false;

            var animName = track.Animation.Name;
            if (string.IsNullOrEmpty(animName) ||
                (!animName.StartsWith("Talk_", StringComparison.OrdinalIgnoreCase) &&
                 !animName.StartsWith("Start_Idle_", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            var timelines = track.Animation.Timelines;
            if (timelines == null) return false;

            var threshold = track.TrackTime + 0.01f;
            var timelineItems = timelines.Items;
            for (var i = 0; i < timelines.Count; i++)
            {
                var eventTimeline = timelineItems[i] as EventTimeline;
                if (eventTimeline == null || eventTimeline.Events == null) continue;

                var events = eventTimeline.Events;
                for (var j = 0; j < events.Length; j++)
                {
                    var evt = events[j];
                    if (evt == null || evt.Data == null) continue;
                    if (evt.Time <= threshold || evt.Time > track.AnimationEnd + 0.001f) continue;

                    var token = ExtractSpineEventToken(evt);
                    if (!IsSpineVoiceEventToken(entry, token)) continue;

                    if (entry.activeVoicePartFilter.HasValue &&
                        TryExtractMemorialLobbyPart(token, out var partNum) &&
                        partNum != entry.activeVoicePartFilter.Value)
                    {
                        continue;
                    }

                    return true;
                }
            }

            return false;
        }

        private bool IsSpineVoiceEventToken(BgSprEntry entry, string token)
        {
            if (string.IsNullOrEmpty(token)) return false;
            if (token.StartsWith("SE_", StringComparison.OrdinalIgnoreCase) ||
                token.StartsWith("SFX_", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (token.IndexOf("MemorialLobby", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            if (entry == null || soundFactory == null) return false;
            if (entry.voiceEventTokenCache.TryGetValue(token, out var cached))
            {
                return cached;
            }

            var resolved = !string.IsNullOrEmpty(ResolveVoiceClipPathByName(entry, token));
            entry.voiceEventTokenCache[token] = resolved;
            return resolved;
        }

        public bool SkipActiveTimeline()
        {
            var skipped = false;
            foreach (var kv in bgSprList)
            {
                var entry = kv.Value;
                if (entry != null && !entry.isSpineBg && (entry.timelinePlaying || entry.introCoroutine != null))
                {
                    SkipTimelineForEntry(entry);
                    skipped = true;
                }
            }

            return skipped;
        }

        private void SkipTimelineForEntry(BgSprEntry entry)
        {
            if (entry == null) return;

            entry.animVersion++;
            StopEntryCoroutines(entry);
            entry.allowSpineVoiceEvents = false;
            entry.activeVoicePartFilter = null;
            entry.timelinePlaying = false;

            SetAllSceneLayersActive(entry, false);

            if (entry.gameObject != null)
            {
                if (entry.skeletonAnimation != null && !string.IsNullOrEmpty(entry.defaultIdleAnim))
                {
                    var state = entry.skeletonAnimation.AnimationState;
                    if (state != null)
                    {
                        state.ClearTracks();
                        entry.skeletonAnimation.Skeleton.SetToSetupPose();
                        state.SetAnimation(0, entry.defaultIdleAnim, true);
                        entry.skeletonAnimation.Update(0f);
                        entry.skeletonAnimation.LateUpdate();
                    }
                }
                entry.gameObject.SetActive(true);
            }

            ActivateBgLayerForEntry(entry, playIntro: false);
            SyncBackdropVisibility();

            if (!entry.timelineHideUiPermanent)
            {
                onL2dHideUiChanged?.Invoke(false);
            }

            soundFactory?.StopL2dVoice();
            debugConsole?.PrintLog($"Skip L2D Timeline: <color=lime>{entry.assetKey}</color>");
        }

        private void HandleHide(string[] tokens)
        {
            var keepBgm = HasTokenIgnoreCase(tokens, 2, "keepbgm");
            var restoreBgm = HasTokenIgnoreCase(tokens, 2, "restorebgm");
            var stopBgm = HasTokenIgnoreCase(tokens, 2, "stopbgm");
            var keepVoice = HasTokenIgnoreCase(tokens, 2, "keepvoice");
            string targetId = null;
            for (var i = 2; i < tokens.Length; i++)
            {
                if (!tokens[i].Equals("keepbgm", StringComparison.OrdinalIgnoreCase) &&
                    !tokens[i].Equals("restorebgm", StringComparison.OrdinalIgnoreCase) &&
                    !tokens[i].Equals("stopbgm", StringComparison.OrdinalIgnoreCase) &&
                    !tokens[i].Equals("keepvoice", StringComparison.OrdinalIgnoreCase))
                {
                    targetId = tokens[i];
                    break;
                }
            }

            if (string.IsNullOrEmpty(targetId))
            {
                targetId = ResolveActiveL2dId();
                if (string.IsNullOrEmpty(targetId))
                {
                    return;
                }
            }

            if (TryGetEntry(targetId, out var entry))
            {
                entry.animVersion++;
                entry.allowSpineVoiceEvents = false;
                entry.activeVoicePartFilter = null;
                entry.timelinePlaying = false;
                StopPatMotion(entry);
                StopEntryCoroutines(entry);
                entry.gameObject.SetActive(false);
                SetBgLayerActive(entry, false);
                SetAllSceneLayersActive(entry, false);
                if (string.Equals(activeL2dId, targetId, StringComparison.OrdinalIgnoreCase))
                {
                    activeL2dId = FindAnyActiveL2dId(excludeId: targetId);
                }
            }
            SyncBackdropVisibility();
            if (!HasActiveBgSpr())
            {
                onL2dHideUiChanged?.Invoke(false);
                HandleL2dExitAudio(keepBgm, restoreBgm, stopBgm, keepVoice);
            }
        }

        private void HandleState(string[] tokens)
        {
            if (tokens.Length < 4) return;
            if (!TryGetEntry(tokens[2], out var entry)) return;

            var animName = tokens[3];
            var loop = true;
            var track = 0;
            var loopSpecified = false;
            var trackSpecified = false;

            for (var i = 4; i < tokens.Length; i++)
            {
                var tok = tokens[i];
                if (tok.Equals("false", StringComparison.OrdinalIgnoreCase) ||
                    tok.Equals("once", StringComparison.OrdinalIgnoreCase))
                {
                    loop = false;
                    loopSpecified = true;
                }
                else if (tok.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                         tok.Equals("loop", StringComparison.OrdinalIgnoreCase))
                {
                    loop = true;
                    loopSpecified = true;
                }
                else if (int.TryParse(tok, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedInt))
                {
                    if (tokens.Length == 5 && parsedInt == 0)
                    {
                        loop = false;
                        loopSpecified = true;
                        track = 0;
                        trackSpecified = true;
                    }
                    else if (!trackSpecified && parsedInt >= 0 && parsedInt <= 4)
                    {
                        track = parsedInt;
                        trackSpecified = true;
                    }
                    else if (!loopSpecified && (parsedInt == 0 || parsedInt == 1))
                    {
                        loop = parsedInt != 0;
                        loopSpecified = true;
                    }
                }
            }

            var skeletonData = GetSkeletonData(entry);
            var targetAnim = skeletonData != null ? skeletonData.FindAnimation(animName) : null;
            if (targetAnim == null)
            {
                debugConsole?.PrintLog($"<color=yellow>BgSpr animation not found: {tokens[2]} -> {animName}</color>");
                return;
            }

            InterruptIntroAndActivateMain(entry, true);
            entry.allowSpineVoiceEvents = false;
            entry.activeVoicePartFilter = null;

            var state = entry.skeletonAnimation.AnimationState;
            var isLookOverlay = animName.StartsWith("Look_", StringComparison.OrdinalIgnoreCase);
            var isPatOverlay = animName.StartsWith("Pat_", StringComparison.OrdinalIgnoreCase);
            var isEndTransition = animName.StartsWith("PatEnd_", StringComparison.OrdinalIgnoreCase) ||
                                  animName.StartsWith("LookEnd_", StringComparison.OrdinalIgnoreCase);

            var shouldPreserveIdleOnTrackZero =
                track == 0 &&
                loop &&
                !string.IsNullOrEmpty(entry.defaultIdleAnim) &&
                !string.Equals(animName, entry.defaultIdleAnim, StringComparison.OrdinalIgnoreCase) &&
                (isLookOverlay || isPatOverlay || targetAnim.Duration <= ShortOverlayMaxDuration);

            if (shouldPreserveIdleOnTrackZero)
            {
                EnsureDefaultIdleOnTrackZero(state, entry);
                var overlayTrack = entry.InteractionOverlay(state.SetAnimation(1, targetAnim, true));
                if (overlayTrack != null)
                {
                    overlayTrack.MixDuration = PatOverlayMixDuration;
                }
                if (isLookOverlay)
                {
                    state.SetEmptyAnimation(2, PatOverlayMixDuration);
                }
                return;
            }

            var playedTrack = state.SetAnimation(track, targetAnim, loop);
            // Explicit overlay tracks are interaction-owned even for arbitrary looping clips.
            // Idle sync entries installed by PlaySyncClips retain their own lifetimes.
            if (track > 0) entry.InteractionOverlay(playedTrack);
            if (!loop)
            {
                if (track == 0 && !string.IsNullOrEmpty(entry.defaultIdleAnim))
                {
                    state.AddAnimation(0, entry.defaultIdleAnim, true, 0f);
                }
                else if (track > 0)
                {
                    state.AddEmptyAnimation(track, 0.25f, 0f);
                }

                if (isEndTransition)
                {
                    if (track == 0)
                    {
                        state.SetEmptyAnimation(1, 0.25f);
                        state.SetEmptyAnimation(2, 0.25f);
                    }
                    else if (track == 1)
                    {
                        state.SetEmptyAnimation(2, 0.25f);
                    }
                }
            }
            else if (track > 0 && playedTrack != null && (isLookOverlay || isPatOverlay || targetAnim.Duration <= ShortOverlayMaxDuration))
            {
                playedTrack.MixDuration = PatOverlayMixDuration;
            }
        }

        private static void QueueIdleAfterTalk(Spine.AnimationState state, BgSprEntry entry)
        {
            if (state == null || entry == null || string.IsNullOrEmpty(entry.defaultIdleAnim)) return;
            var idleEntry = state.AddAnimation(0, entry.defaultIdleAnim, true, 0f);
            if (idleEntry != null)
            {
                idleEntry.MixDuration = TalkToIdleMixDuration;
            }
        }

        private static void SetIdleFromTalk(Spine.AnimationState state, BgSprEntry entry)
        {
            if (state == null || entry == null || string.IsNullOrEmpty(entry.defaultIdleAnim)) return;
            var current = state.GetCurrent(0);
            if (current?.Animation?.Name != entry.defaultIdleAnim || !current.Loop)
            {
                var idleEntry = state.SetAnimation(0, entry.defaultIdleAnim, true);
                if (idleEntry != null) idleEntry.MixDuration = TalkToIdleMixDuration;
            }
            // ReturnToIdle(keepIdleSyncClips: true). Only release masks installed by the interaction.
            for (var t = 1; t < state.Tracks.Count; t++)
            {
                if (entry.interactionOverlays.Contains(state.GetCurrent(t)))
                    state.SetEmptyAnimation(t, t == 1 ? TalkToIdleMixDuration : PatOverlayMixDuration);
            }
        }

        private void HandleIdle(string[] tokens)
        {
            var id = tokens.Length >= 3 ? tokens[2] : ResolveActiveL2dId();
            if (string.IsNullOrEmpty(id)) return;
            if (!TryGetEntry(id, out var entry)) return;

            InterruptIntroAndActivateMain(entry, true);
            entry.allowSpineVoiceEvents = false;
            entry.activeVoicePartFilter = null;

            var state = entry.skeletonAnimation.AnimationState;
            if (state == null) return;

            SetIdleFromTalk(state, entry);
        }

        private void HandleTalk(string[] tokens, string verb)
        {
            if (tokens.Length < 4) return;
            if (!TryGetEntry(tokens[2], out var entry)) return;

            var skeletonData = GetSkeletonData(entry);
            if (skeletonData == null)
            {
                debugConsole?.PrintLog($"<color=yellow>BgSpr has no SkeletonData: {tokens[2]}</color>");
                return;
            }

            var rawName = tokens[3];
            int? partNumber = null;
            var dashIdx = rawName.LastIndexOf('-');
            if (dashIdx > 0 && dashIdx < rawName.Length - 1)
            {
                var suffixPart = rawName.Substring(dashIdx + 1);
                if (int.TryParse(suffixPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedDashPart) &&
                    parsedDashPart > 0)
                {
                    partNumber = parsedDashPart;
                    rawName = rawName.Substring(0, dashIdx);
                }
            }

            var baseName = rawName;
            if (baseName.Length > 2 &&
                (baseName.EndsWith("_M", StringComparison.OrdinalIgnoreCase) ||
                 baseName.EndsWith("_A", StringComparison.OrdinalIgnoreCase)))
            {
                baseName = baseName.Substring(0, baseName.Length - 2);
            }

            if (IsDigitsOnly(baseName))
            {
                var padded = baseName.Length == 1 ? "0" + baseName : baseName;
                baseName = verb == "pat" ? $"Pat_{padded}" : $"Talk_{padded}";
            }

            var isPat = string.Equals(verb, "pat", StringComparison.OrdinalIgnoreCase) ||
                        baseName.StartsWith("Pat_", StringComparison.OrdinalIgnoreCase);

            bool? explicitLoop = null;
            var forceVoice = false;
            var skipVoice = false;
            List<string> inlineVoices = null;
            for (var i = 4; i < tokens.Length; i++)
            {
                var tok = tokens[i];
                if (tok.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                    tok.Equals("loop", StringComparison.OrdinalIgnoreCase) ||
                    tok.Equals("hold", StringComparison.OrdinalIgnoreCase) ||
                    tok == "1")
                {
                    explicitLoop = true;
                }
                else if (tok.Equals("false", StringComparison.OrdinalIgnoreCase) ||
                         tok.Equals("once", StringComparison.OrdinalIgnoreCase) ||
                         tok == "0")
                {
                    explicitLoop = false;
                }
                else if (tok.Equals("withvoice", StringComparison.OrdinalIgnoreCase))
                {
                    forceVoice = true;
                    skipVoice = false;
                }
                else if (tok.Equals("novoice", StringComparison.OrdinalIgnoreCase) ||
                         tok.Equals("mute", StringComparison.OrdinalIgnoreCase))
                {
                    skipVoice = true;
                    forceVoice = false;
                }
                else if (tok.StartsWith("voice=", StringComparison.OrdinalIgnoreCase))
                {
                    inlineVoices = ParseVoiceSpecList(tok.Substring(6));
                }
                else if (tok.StartsWith("part=", StringComparison.OrdinalIgnoreCase))
                {
                    var partRaw = tok.Substring(5).Trim();
                    if (int.TryParse(partRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedPart) &&
                        parsedPart > 0)
                    {
                        partNumber = parsedPart;
                    }
                    else
                    {
                        debugConsole?.PrintLog($"<color=yellow>Invalid L2D voice part: {tok}</color>");
                    }
                }
            }

            var bodyAnim = FindAnimationWithSuffix(skeletonData, baseName, "_M");
            var faceAnim = FindAnimationWithSuffix(skeletonData, baseName, "_A");
            var exactAnim = (bodyAnim == null && faceAnim == null)
                ? FindAnimationExactIgnoreCase(skeletonData, rawName)
                : null;

            if (bodyAnim == null && faceAnim == null && exactAnim == null)
            {
                debugConsole?.PrintLog($"<color=yellow>BgSpr animation not found: {tokens[2]} -> {rawName}</color>");
                return;
            }

            InterruptIntroAndActivateMain(entry, true);
            var myVersion = entry.animVersion;

            var hasBoundTalk = false;
            if (!isPat)
            {
                var boundCheckKeys = new List<string>(4) { rawName, baseName };
                if (TryExtractSlotIndexAfterPrefix(baseName, "Talk_", out var checkSlot))
                {
                    boundCheckKeys.Add(checkSlot.ToString(CultureInfo.InvariantCulture));
                    boundCheckKeys.Add(checkSlot.ToString("D2", CultureInfo.InvariantCulture));
                }
                hasBoundTalk = TryGetBoundVoice(entry, boundCheckKeys, out _);
            }

            var hasSpineEvents =
                (bodyAnim != null && AnimationHasVoiceEvent(entry, skeletonData, bodyAnim)) ||
                (faceAnim != null && AnimationHasVoiceEvent(entry, skeletonData, faceAnim)) ||
                (bodyAnim == null && faceAnim == null && exactAnim != null && AnimationHasVoiceEvent(entry, skeletonData, exactAnim));

            if (!skipVoice && !isPat &&
                (inlineVoices == null || inlineVoices.Count == 0) &&
                !partNumber.HasValue &&
                hasSpineEvents &&
                !explicitLoop.HasValue &&
                !hasBoundTalk &&
                (autoVoiceEnabled || forceVoice))
            {
                soundFactory?.StopL2dVoice();
                entry.allowSpineVoiceEvents = true;
                entry.activeVoicePartFilter = null;

                var evState = entry.skeletonAnimation.AnimationState;
                if (bodyAnim != null || faceAnim != null)
                {
                    if (bodyAnim != null)
                    {
                        evState.SetAnimation(0, bodyAnim, false);
                        QueueIdleAfterTalk(evState, entry);
                    }

                    if (faceAnim != null)
                    {
                        entry.InteractionOverlay(evState.SetAnimation(1, faceAnim, false));
                        evState.AddEmptyAnimation(1, TalkToIdleMixDuration, 0f);
                    }
                    else
                    {
                        evState.SetEmptyAnimation(1, PatOverlayMixDuration);
                    }
                }
                else
                {
                    evState.SetAnimation(0, exactAnim, false);
                    QueueIdleAfterTalk(evState, entry);
                    evState.SetEmptyAnimation(1, PatOverlayMixDuration);
                }
                evState.SetEmptyAnimation(2, PatOverlayMixDuration);
                return;
            }

            entry.allowSpineVoiceEvents = false;
            entry.activeVoicePartFilter = null;

            var resolvedVoices = skipVoice
                ? null
                : ResolveTalkVoicesForEntry(entry, rawName, baseName, verb, inlineVoices, forceVoice, partNumber);
            var hasVoice = resolvedVoices != null && resolvedVoices.Count > 0;

            bool loop;
            bool syncReturnToVoice;
            if (explicitLoop.HasValue)
            {
                loop = explicitLoop.Value;
                syncReturnToVoice = false;
            }
            else if (isPat)
            {
                loop = true;
                syncReturnToVoice = false;
            }
            else if (hasVoice)
            {
                loop = true;
                syncReturnToVoice = true;
            }
            else
            {
                loop = false;
                syncReturnToVoice = false;
            }

            var state = entry.skeletonAnimation.AnimationState;
            if (isPat)
            {
                EnsureDefaultIdleOnTrackZero(state, entry);

                if (bodyAnim != null || faceAnim != null)
                {
                    if (bodyAnim != null)
                    {
                        var bodyTrack = entry.InteractionOverlay(state.SetAnimation(1, bodyAnim, loop));
                        if (bodyTrack != null)
                        {
                            bodyTrack.MixDuration = PatOverlayMixDuration;
                        }
                        if (!loop)
                        {
                            state.AddEmptyAnimation(1, PatOverlayMixDuration, 0f);
                        }
                        else if (bodyTrack != null && bodyTrack.Animation != null)
                        {
                            var bodyDur = bodyTrack.Animation.Duration;
                            if (bodyDur > 0f && bodyDur <= 0.5f)
                            {
                                entry.patBodyTrack = 1;
                            }
                            else if (bodyDur <= 0f)
                            {
                                bodyTrack.TimeScale = 0f;
                                bodyTrack.Alpha = 1f;
                            }
                        }
                    }
                    else
                    {
                        state.SetEmptyAnimation(1, PatOverlayMixDuration);
                    }

                    if (faceAnim != null)
                    {
                        // Play faceAnim non-looping so it mixes into its final closed-eyes pose and holds cleanly.
                        var faceTrack = entry.InteractionOverlay(state.SetAnimation(2, faceAnim, false));
                        if (faceTrack != null)
                        {
                            faceTrack.MixDuration = PatOverlayMixDuration;
                        }
                        if (!loop)
                        {
                            state.AddEmptyAnimation(2, PatOverlayMixDuration, 0f);
                        }
                    }
                    else
                    {
                        state.SetEmptyAnimation(2, PatOverlayMixDuration);
                    }
                }
                else
                {
                    var exactTrack = entry.InteractionOverlay(state.SetAnimation(1, exactAnim, loop));
                    if (exactTrack != null)
                    {
                        exactTrack.MixDuration = PatOverlayMixDuration;
                    }
                    if (!loop)
                    {
                        state.AddEmptyAnimation(1, PatOverlayMixDuration, 0f);
                    }
                    else if (exactTrack != null && exactTrack.Animation != null)
                    {
                        var exactDur = exactTrack.Animation.Duration;
                        if (exactDur > 0f && exactDur <= 0.5f)
                        {
                            entry.patBodyTrack = 1;
                        }
                        else if (exactDur <= 0f)
                        {
                            exactTrack.TimeScale = 0f;
                            exactTrack.Alpha = 1f;
                        }
                    }
                    state.SetEmptyAnimation(2, PatOverlayMixDuration);
                }

                if (loop && entry.patBodyTrack >= 0)
                {
                    entry.patMotionActive = true;
                    entry.patMotionElapsed = 0f;
                    ApplyPatMotionToTrack(state, entry.patBodyTrack, 0f);
                }
            }
            else if (bodyAnim != null || faceAnim != null)
            {
                if (bodyAnim != null)
                {
                    state.SetAnimation(0, bodyAnim, loop);
                    if (!loop)
                    {
                        QueueIdleAfterTalk(state, entry);
                    }
                }

                if (faceAnim != null)
                {
                    entry.InteractionOverlay(state.SetAnimation(1, faceAnim, loop));
                    if (!loop)
                    {
                        state.AddEmptyAnimation(1, TalkToIdleMixDuration, 0f);
                    }
                }
                else
                {
                    state.SetEmptyAnimation(1, PatOverlayMixDuration);
                }

                state.SetEmptyAnimation(2, PatOverlayMixDuration);
            }
            else
            {
                state.SetAnimation(0, exactAnim, loop);
                if (!loop)
                {
                    QueueIdleAfterTalk(state, entry);
                }
                state.SetEmptyAnimation(1, PatOverlayMixDuration);
                state.SetEmptyAnimation(2, PatOverlayMixDuration);
            }

            if (hasVoice)
            {
                Action onComplete = syncReturnToVoice
                    ? (Action)(() => ReturnEntryToIdle(entry, myVersion))
                    : null;
                soundFactory.PlayL2dVoiceSequence(resolvedVoices, 0.15f, onComplete);
            }
            else if (skipVoice || !isPat)
            {
                // Starting a silent/muted talk line stops any lingering voice from the previous line.
                soundFactory?.StopL2dVoice();
            }
        }

        private void HandleTrackClear(string[] tokens)
        {
            if (tokens.Length < 3) return;
            if (!TryGetEntry(tokens[2], out var entry)) return;

            StopPatMotion(entry);

            var state = entry.skeletonAnimation.AnimationState;
            if (tokens.Length >= 4 &&
                int.TryParse(tokens[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var track) &&
                track >= 0)
            {
                state.SetEmptyAnimation(track, 0.2f);
                return;
            }

            for (var t = 1; t <= 4; t++)
            {
                state.SetEmptyAnimation(t, 0.2f);
            }
        }

        private void HandleAnims(string[] tokens)
        {
            var id = tokens.Length >= 3 ? tokens[2] : ResolveActiveL2dId();
            if (string.IsNullOrEmpty(id)) return;
            if (!TryGetEntry(id, out var entry)) return;

            var skeletonData = GetSkeletonData(entry);
            if (skeletonData == null)
            {
                debugConsole?.PrintLog($"<color=yellow>BgSpr has no SkeletonData: {id}</color>");
                return;
            }

            var animNames = new List<string>(skeletonData.Animations.Count);
            for (var i = 0; i < skeletonData.Animations.Count; i++)
            {
                var anim = skeletonData.Animations.Items[i];
                if (anim != null) animNames.Add(anim.Name);
            }

            var joined = animNames.Count > 0 ? string.Join(", ", animNames) : "(none)";
            debugConsole?.PrintLog($"BgSpr anims [{id}] ({animNames.Count}): <color=cyan>{joined}</color>");
            Debug.Log($"BgSpr anims [{id}] ({animNames.Count}): {joined}");
        }

        private void HandleSkin(string[] tokens)
        {
            if (tokens.Length < 4) return;
            if (!TryGetEntry(tokens[2], out var entry)) return;

            var skinName = tokens[3];
            var skeleton = entry.skeletonAnimation.Skeleton;
            if (skeleton == null || skeleton.Data.FindSkin(skinName) == null)
            {
                debugConsole?.PrintLog($"<color=yellow>BgSpr skin not found: {tokens[2]} -> {skinName}</color>");
                return;
            }

            skeleton.SetSkin(skinName);
            skeleton.SetSlotsToSetupPose();
        }

        private void HandleMove(string[] tokens)
        {
            if (tokens.Length < 5) return;
            if (!TryGetEntry(tokens[2], out var entry)) return;
            if (!TryParseFloat(tokens[3], out var x) || !TryParseFloat(tokens[4], out var y)) return;

            var dur = tokens.Length >= 6 && TryParseFloat(tokens[5], out var pd) ? pd : DefaultMoveDuration;

            if (entry.moveCoroutine != null)
            {
                StopCoroutine(entry.moveCoroutine);
                entry.moveCoroutine = null;
            }

            entry.userOffset = new Vector2(x, y);
            var targetPos = entry.baseLocalPosition + new Vector3(x, y, 0f);
            entry.moveTargetLocalPos = targetPos;
            if (dur <= 0f)
            {
                ApplyEntryPosition(entry, targetPos);
                return;
            }

            entry.moveCoroutine = StartCoroutine(MoveEntryCoroutine(entry, targetPos, dur));
        }

        private void HandleScale(string[] tokens)
        {
            if (tokens.Length < 4) return;
            if (!TryGetEntry(tokens[2], out var entry)) return;
            if (!TryParseFloat(tokens[3], out var scale)) return;

            var dur = tokens.Length >= 5 && TryParseFloat(tokens[4], out var pd) ? pd : DefaultScaleDuration;

            if (entry.scaleCoroutine != null)
            {
                StopCoroutine(entry.scaleCoroutine);
                entry.scaleCoroutine = null;
            }

            entry.userScale = scale;
            var targetScale = entry.baseLocalScale * scale;
            entry.scaleTargetLocalScale = targetScale;
            if (dur <= 0f)
            {
                ApplyEntryScale(entry, targetScale);
                return;
            }

            entry.scaleCoroutine = StartCoroutine(ScaleEntryCoroutine(entry, targetScale, dur));
        }

        private void HandleBind(string[] tokens)
        {
            if (tokens.Length < 4) return;
            if (!TryGetEntry(tokens[2], out var entry)) return;

            entry.boundBgm = tokens[3];
            debugConsole?.PrintLog($"Bind L2D BGM: <color=lime>{tokens[2]} -> {entry.boundBgm}</color>");

            if (entry.gameObject != null && entry.gameObject.activeSelf && !string.IsNullOrEmpty(entry.boundBgm))
            {
                soundFactory?.PlayL2dBgm(entry.boundBgm);
            }
        }

        private void HandleUnbind(string[] tokens)
        {
            if (tokens.Length < 3) return;
            if (!TryGetEntry(tokens[2], out var entry)) return;

            entry.boundBgm = null;
            debugConsole?.PrintLog($"Unbind L2D BGM: <color=lime>{tokens[2]}</color>");
        }

        private void HandleAutoBgm(string[] tokens)
        {
            if (tokens.Length < 3) return;
            var flag = tokens[2].ToLowerInvariant();
            if (flag == "on" || flag == "true" || flag == "1")
            {
                autoBgmEnabled = true;
            }
            else if (flag == "off" || flag == "false" || flag == "0")
            {
                autoBgmEnabled = false;
            }
            else
            {
                return;
            }

            debugConsole?.PrintLog($"L2D AutoBGM: <color=lime>{(autoBgmEnabled ? "On" : "Off")}</color>");
        }

        private void HandleAutoVoice(string[] tokens)
        {
            if (tokens.Length < 3) return;
            var flag = tokens[2].ToLowerInvariant();
            if (flag == "on" || flag == "true" || flag == "1")
            {
                autoVoiceEnabled = true;
            }
            else if (flag == "off" || flag == "false" || flag == "0")
            {
                autoVoiceEnabled = false;
            }
            else
            {
                return;
            }

            debugConsole?.PrintLog($"L2D AutoVoice: <color=lime>{(autoVoiceEnabled ? "On" : "Off")}</color>");
        }

        private void HandleBindVoice(string[] tokens)
        {
            if (tokens.Length < 5) return;
            if (!TryGetEntry(tokens[2], out var entry)) return;

            var rawSlot = tokens[3].Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(rawSlot)) return;

            var voiceSpec = string.Join(" ", tokens, 4, tokens.Length - 4);
            var voices = ParseVoiceSpecList(voiceSpec);
            if (voices == null || voices.Count == 0) return;

            entry.boundVoices[rawSlot] = new List<string>(voices);
            if (TryNormalizeVoiceSlotKey(rawSlot, out var normalizedSlot) && !string.IsNullOrEmpty(normalizedSlot))
            {
                entry.boundVoices[normalizedSlot] = new List<string>(voices);
            }

            debugConsole?.PrintLog($"Bind L2D Voice: <color=lime>{tokens[2]} [{rawSlot}] -> {string.Join("+", voices)}</color>");
        }

        private void HandleUnbindVoice(string[] tokens)
        {
            if (tokens.Length < 3) return;
            if (!TryGetEntry(tokens[2], out var entry)) return;

            if (tokens.Length < 4)
            {
                entry.boundVoices.Clear();
                debugConsole?.PrintLog($"Unbind L2D Voice: <color=lime>{tokens[2]} (all)</color>");
                return;
            }

            var rawSlot = tokens[3].Trim().ToLowerInvariant();
            entry.boundVoices.Remove(rawSlot);
            if (TryNormalizeVoiceSlotKey(rawSlot, out var targetNormalized) && !string.IsNullOrEmpty(targetNormalized))
            {
                entry.boundVoices.Remove(targetNormalized);
                var keysToRemove = new List<string>();
                foreach (var key in entry.boundVoices.Keys)
                {
                    if (TryNormalizeVoiceSlotKey(key, out var keyNormalized) &&
                        string.Equals(keyNormalized, targetNormalized, StringComparison.OrdinalIgnoreCase))
                    {
                        keysToRemove.Add(key);
                    }
                }
                for (var i = 0; i < keysToRemove.Count; i++)
                {
                    entry.boundVoices.Remove(keysToRemove[i]);
                }
            }

            debugConsole?.PrintLog($"Unbind L2D Voice: <color=lime>{tokens[2]} [{rawSlot}]</color>");
        }

        private void HandleClear(string[] tokens)
        {
            var keepBgm = HasTokenIgnoreCase(tokens, 2, "keepbgm");
            var restoreBgm = HasTokenIgnoreCase(tokens, 2, "restorebgm");
            var stopBgm = HasTokenIgnoreCase(tokens, 2, "stopbgm");
            var keepVoice = HasTokenIgnoreCase(tokens, 2, "keepvoice");

            foreach (var kv in bgSprList)
            {
                var entry = kv.Value;
                if (entry == null || entry.isSpineBg) continue;
                entry.animVersion++;
                entry.allowSpineVoiceEvents = false;
                entry.activeVoicePartFilter = null;
                entry.timelinePlaying = false;
                entry.userOffset = Vector2.zero;
                entry.userScale = 1f;
                StopPatMotion(entry);
                StopEntryCoroutines(entry);
                if (entry.gameObject != null)
                {
                    ApplyEntryPosition(entry, entry.baseLocalPosition);
                    ApplyEntryScale(entry, entry.baseLocalScale);
                    entry.gameObject.SetActive(false);
                }
                SetBgLayerActive(entry, false);
                SetAllSceneLayersActive(entry, false);
            }

            activeL2dId = null;
            SyncBackdropVisibility();

            onL2dHideUiChanged?.Invoke(false);
            HandleL2dExitAudio(keepBgm, restoreBgm, stopBgm, keepVoice);
        }

        private void HandleL2dExitAudio(bool keepBgm, bool restoreBgm, bool stopBgm, bool keepVoice)
        {
            if (!keepBgm && (restoreBgm || stopBgm))
            {
                soundFactory?.ExitL2dBgm(restorePrevious: restoreBgm, fadeDuration: 0.6f);
            }
            else
            {
                soundFactory?.KeepL2dBgm();
            }

            if (!keepVoice)
            {
                soundFactory?.StopL2dVoice();
            }
        }

        private List<string> ResolveStartVoicesForEntry(BgSprEntry entry, List<string> inlineVoices, bool forceVoice)
        {
            if (entry == null || soundFactory == null) return null;

            if (inlineVoices != null && inlineVoices.Count > 0)
            {
                return inlineVoices;
            }
            if (TryGetBoundVoice(entry, new[] { "0", "start", "start_idle_01" }, out var bound))
            {
                return bound;
            }
            if (autoVoiceEnabled || forceVoice)
            {
                return ResolveAutoVoiceSequence(entry, 0);
            }

            return null;
        }

        private void PlayStartVoiceForEntry(BgSprEntry entry, List<string> inlineVoices, bool forceVoice)
        {
            var voices = ResolveStartVoicesForEntry(entry, inlineVoices, forceVoice);
            if (voices != null && voices.Count > 0)
            {
                soundFactory.PlayL2dVoiceSequence(voices);
            }
        }

        private List<string> ResolveTalkVoicesForEntry(
            BgSprEntry entry,
            string rawName,
            string baseName,
            string verb,
            List<string> inlineVoices,
            bool forceVoice,
            int? partNumber = null)
        {
            if (entry == null || soundFactory == null) return null;

            var isPat = string.Equals(verb, "pat", StringComparison.OrdinalIgnoreCase) ||
                        baseName.StartsWith("Pat_", StringComparison.OrdinalIgnoreCase);

            if (inlineVoices != null && inlineVoices.Count > 0)
            {
                return inlineVoices;
            }
            if (isPat)
            {
                var candidates = new List<string>(4) { baseName };
                if (!IsDigitsOnly(rawName))
                {
                    candidates.Add(rawName);
                }
                if (TryExtractSlotIndexAfterPrefix(baseName, "Pat_", out var patSlot))
                {
                    candidates.Add($"pat_{patSlot.ToString(CultureInfo.InvariantCulture)}");
                    candidates.Add($"pat_{patSlot.ToString("D2", CultureInfo.InvariantCulture)}");
                }
                if (TryGetBoundVoice(entry, candidates, out var boundPat))
                {
                    return boundPat;
                }
                return null;
            }

            var hasTalkSlot = TryExtractSlotIndexAfterPrefix(baseName, "Talk_", out var talkSlot);
            var talkCandidates = new List<string>(4) { rawName, baseName };
            if (hasTalkSlot)
            {
                talkCandidates.Add(talkSlot.ToString(CultureInfo.InvariantCulture));
                talkCandidates.Add(talkSlot.ToString("D2", CultureInfo.InvariantCulture));
            }

            if (TryGetBoundVoice(entry, talkCandidates, out var boundTalk))
            {
                return boundTalk;
            }
            if (hasTalkSlot && (autoVoiceEnabled || forceVoice))
            {
                return ResolveAutoVoiceSequence(entry, talkSlot, partNumber);
            }

            return null;
        }

        private static bool TryGetBoundVoice(BgSprEntry entry, IList<string> keys, out List<string> voices)
        {
            if (entry != null && keys != null)
            {
                for (var i = 0; i < keys.Count; i++)
                {
                    var key = keys[i];
                    if (string.IsNullOrEmpty(key)) continue;
                    if (entry.boundVoices.TryGetValue(key, out voices) && voices != null && voices.Count > 0)
                    {
                        return true;
                    }
                }
            }

            voices = null;
            return false;
        }

        private static List<string> ParseVoiceSpecList(string specText)
        {
            if (string.IsNullOrEmpty(specText)) return null;
            var parts = specText.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return null;

            var list = new List<string>(parts.Length);
            for (var i = 0; i < parts.Length; i++)
            {
                var trimmed = parts[i].Trim();
                if (!string.IsNullOrEmpty(trimmed))
                {
                    list.Add(trimmed);
                }
            }

            return list.Count > 0 ? list : null;
        }

        private static bool TryExtractSlotIndexAfterPrefix(string value, string prefix, out int slotIndex)
        {
            slotIndex = -1;
            if (string.IsNullOrEmpty(value) || !value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var i = prefix.Length;
            var start = i;
            while (i < value.Length && value[i] >= '0' && value[i] <= '9')
            {
                i++;
            }

            if (i == start) return false;
            var digits = value.Substring(start, i - start);
            return int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out slotIndex) && slotIndex >= 0;
        }

        private static bool TryNormalizeVoiceSlotKey(string slot, out string normalizedSlot)
        {
            normalizedSlot = null;
            if (string.IsNullOrEmpty(slot)) return false;

            var lower = slot.Trim().ToLowerInvariant();
            if (lower.Length == 0) return false;

            if (lower.Length > 2 &&
                (lower.EndsWith("_m", StringComparison.Ordinal) || lower.EndsWith("_a", StringComparison.Ordinal)))
            {
                lower = lower.Substring(0, lower.Length - 2);
            }

            if (lower == "start" || lower == "start_idle_01" || lower == "0" || lower == "00")
            {
                normalizedSlot = "0";
                return true;
            }

            if (IsDigitsOnly(lower) && int.TryParse(lower, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numSlot))
            {
                normalizedSlot = numSlot.ToString(CultureInfo.InvariantCulture);
                return true;
            }

            if (TryExtractSlotIndexAfterPrefix(lower, "talk_", out var talkSlot))
            {
                normalizedSlot = talkSlot.ToString(CultureInfo.InvariantCulture);
                return true;
            }

            if (TryExtractSlotIndexAfterPrefix(lower, "pat_", out var patSlot))
            {
                normalizedSlot = $"pat_{patSlot.ToString(CultureInfo.InvariantCulture)}";
                return true;
            }

            normalizedSlot = lower;
            return false;
        }

        private void InvalidateVoiceDirectoryCache()
        {
            cachedVoiceRoot = null;
            cachedVoiceSubdirs = null;
            cachedVocJpSubdirs = null;
            cachedVoiceDirFiles.Clear();
        }

        private void EnsureVoiceSubdirCache(string voiceRoot)
        {
            if (string.Equals(cachedVoiceRoot, voiceRoot, StringComparison.OrdinalIgnoreCase) &&
                cachedVoiceSubdirs != null)
            {
                return;
            }

            cachedVoiceRoot = voiceRoot;
            cachedVoiceSubdirs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            cachedVocJpSubdirs = null;
            cachedVoiceDirFiles.Clear();

            if (string.IsNullOrEmpty(voiceRoot) || !Directory.Exists(voiceRoot))
            {
                return;
            }

            var dirs = Directory.GetDirectories(voiceRoot);
            for (var i = 0; i < dirs.Length; i++)
            {
                var name = Path.GetFileName(dirs[i]);
                if (!string.IsNullOrEmpty(name) && !cachedVoiceSubdirs.ContainsKey(name))
                {
                    cachedVoiceSubdirs[name] = dirs[i];
                }
            }
        }

        private string FindCachedVoiceSubdirectory(string voiceRoot, string targetName)
        {
            if (string.IsNullOrEmpty(voiceRoot) || string.IsNullOrEmpty(targetName)) return null;
            EnsureVoiceSubdirCache(voiceRoot);
            return cachedVoiceSubdirs != null && cachedVoiceSubdirs.TryGetValue(targetName, out var found) ? found : null;
        }

        private string FindCachedVocJpSubdirectory(string voiceRoot, string targetName)
        {
            if (string.IsNullOrEmpty(voiceRoot) || string.IsNullOrEmpty(targetName)) return null;
            EnsureVoiceSubdirCache(voiceRoot);
            if (cachedVocJpSubdirs == null)
            {
                cachedVocJpSubdirs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (cachedVoiceSubdirs != null &&
                    cachedVoiceSubdirs.TryGetValue("VOC_JP", out var vocJpDir) &&
                    Directory.Exists(vocJpDir))
                {
                    var dirs = Directory.GetDirectories(vocJpDir);
                    for (var i = 0; i < dirs.Length; i++)
                    {
                        var name = Path.GetFileName(dirs[i]);
                        if (!string.IsNullOrEmpty(name) && !cachedVocJpSubdirs.ContainsKey(name))
                        {
                            cachedVocJpSubdirs[name] = dirs[i];
                        }
                    }
                }
            }

            return cachedVocJpSubdirs.TryGetValue(targetName, out var found) ? found : null;
        }

        private CachedVoiceDirFiles GetOrBuildVoiceDirCache(string voiceRoot, string dir)
        {
            if (string.IsNullOrEmpty(dir)) return null;
            EnsureVoiceSubdirCache(voiceRoot);

            if (cachedVoiceDirFiles.TryGetValue(dir, out var cached))
            {
                return cached;
            }

            var entryCache = new CachedVoiceDirFiles();
            cachedVoiceDirFiles[dir] = entryCache;

            if (!Directory.Exists(dir))
            {
                return entryCache;
            }

            var files = Directory.GetFiles(dir);
            var stemBestRanks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var multiPartRanks = new Dictionary<string, Dictionary<int, int>>(StringComparer.OrdinalIgnoreCase);

            for (var f = 0; f < files.Length; f++)
            {
                var filePath = files[f];
                var extRank = GetAudioExtensionRank(Path.GetExtension(filePath));
                if (extRank < 0) continue;

                var fileStem = Path.GetFileNameWithoutExtension(filePath);
                if (string.IsNullOrEmpty(fileStem)) continue;

                var relUnix = MakeRelativeUnixPath(voiceRoot, filePath);
                if (!stemBestRanks.TryGetValue(fileStem, out var prevStemRank) || extRank < prevStemRank)
                {
                    stemBestRanks[fileStem] = extRank;
                    entryCache.BestRelPathByStem[fileStem] = relUnix;
                }

                // 为 <prefix>_<partNum>（如 Aris_MemorialLobby_1_2）建立 O(1) 多段语音索引。
                var lastUnderscore = fileStem.LastIndexOf('_');
                if (lastUnderscore > 0 && lastUnderscore < fileStem.Length - 1)
                {
                    var partStr = fileStem.Substring(lastUnderscore + 1);
                    if (IsDigitsOnly(partStr) &&
                        int.TryParse(partStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var partNum) &&
                        partNum > 0)
                    {
                        var prefix = fileStem.Substring(0, lastUnderscore);
                        if (!entryCache.MultiPartsByPrefix.TryGetValue(prefix, out var partsDict))
                        {
                            partsDict = new SortedDictionary<int, string>();
                            entryCache.MultiPartsByPrefix[prefix] = partsDict;
                            multiPartRanks[prefix] = new Dictionary<int, int>();
                        }

                        var partRankMap = multiPartRanks[prefix];
                        if (!partRankMap.TryGetValue(partNum, out var prevPartRank) || extRank < prevPartRank)
                        {
                            partRankMap[partNum] = extRank;
                            partsDict[partNum] = relUnix;
                        }
                    }
                }
            }

            return entryCache;
        }

        private List<string> ResolveAutoVoiceSequence(BgSprEntry entry, int slotIndex, int? partNumber = null)
        {
            if (soundFactory == null || entry == null || string.IsNullOrEmpty(entry.assetKey) || slotIndex < 0)
            {
                return null;
            }

            var rawVoicePath = soundFactory.VoiceDataPath;
            if (string.IsNullOrEmpty(rawVoicePath) || SafePathResolver.IsHttpRoot(rawVoicePath))
            {
                return null;
            }

            return ResolveAutoVoiceSequence(SafePathResolver.ExtraDirectory(rawVoicePath), entry, slotIndex, partNumber)
                ?? ResolveAutoVoiceSequence(ToLocalFilePath(rawVoicePath), entry, slotIndex, partNumber);
        }

        private List<string> ResolveAutoVoiceSequence(string voiceRoot, BgSprEntry entry, int slotIndex, int? partNumber)
        {
            if (string.IsNullOrEmpty(voiceRoot) || !Directory.Exists(voiceRoot))
            {
                return null;
            }

            var charStem = entry.assetKey;
            if (charStem.EndsWith("_home", StringComparison.OrdinalIgnoreCase) && charStem.Length > 5)
            {
                charStem = charStem.Substring(0, charStem.Length - 5);
            }

            string[] candidateDirs =
            {
                FindCachedVoiceSubdirectory(voiceRoot, $"JP_{charStem}"),
                FindCachedVoiceSubdirectory(voiceRoot, charStem),
                FindCachedVocJpSubdirectory(voiceRoot, $"JP_{charStem}"),
                voiceRoot
            };

            var targetPrefix = $"{charStem}_MemorialLobby_{slotIndex.ToString(CultureInfo.InvariantCulture)}";
            for (var d = 0; d < candidateDirs.Length; d++)
            {
                var dir = candidateDirs[d];
                if (string.IsNullOrEmpty(dir)) continue;

                var dirCache = GetOrBuildVoiceDirCache(voiceRoot, dir);
                if (dirCache == null) continue;

                dirCache.BestRelPathByStem.TryGetValue(targetPrefix, out var singleRelPath);
                dirCache.MultiPartsByPrefix.TryGetValue(targetPrefix, out var multiParts);

                if (partNumber.HasValue)
                {
                    if (multiParts != null && multiParts.Count > 0)
                    {
                        if (multiParts.TryGetValue(partNumber.Value, out var exactPartRel))
                        {
                            return new List<string> { exactPartRel };
                        }
                        debugConsole?.PrintLog($"<color=yellow>L2D voice part={partNumber.Value} not found for slot {slotIndex}</color>");
                        return null;
                    }

                    if (!string.IsNullOrEmpty(singleRelPath))
                    {
                        if (partNumber.Value == 1)
                        {
                            return new List<string> { singleRelPath };
                        }
                        debugConsole?.PrintLog($"<color=yellow>L2D voice part={partNumber.Value} not found for slot {slotIndex}</color>");
                        return null;
                    }

                    continue;
                }

                if (multiParts != null && multiParts.Count > 0)
                {
                    var result = new List<string>(multiParts.Count);
                    foreach (var kv in multiParts)
                    {
                        result.Add(kv.Value);
                    }
                    return result;
                }

                if (!string.IsNullOrEmpty(singleRelPath))
                {
                    return new List<string> { singleRelPath };
                }
            }

            return null;
        }

        private static int GetAudioExtensionRank(string ext)
        {
            if (string.IsNullOrEmpty(ext)) return -1;
            if (ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase)) return 0;
            if (ext.Equals(".wav", StringComparison.OrdinalIgnoreCase)) return 1;
            if (ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase)) return 2;
            return -1;
        }

        private static string MakeRelativeUnixPath(string rootDir, string fullFilePath)
        {
            var normalizedRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var normalizedFile = Path.GetFullPath(fullFilePath);
            if (normalizedFile.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                normalizedFile.StartsWith(normalizedRoot + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return normalizedFile.Substring(normalizedRoot.Length + 1).Replace('\\', '/');
            }

            return Path.GetFileName(fullFilePath);
        }

        private string ResolveBgmForEntry(BgSprEntry entry, string inlineBgm, bool forceBgm)
        {
            if (!string.IsNullOrEmpty(inlineBgm)) return inlineBgm;
            if (!string.IsNullOrEmpty(entry.boundBgm)) return entry.boundBgm;
            if (!forceBgm && !autoBgmEnabled) return null;
            if (string.IsNullOrEmpty(entry.assetKey)) return null;

            if (bgmMap.TryGetValue(entry.assetKey, out var mapped) && !string.IsNullOrEmpty(mapped))
            {
                return mapped;
            }

            var stem = Path.GetFileNameWithoutExtension(entry.assetKey);
            if (!string.IsNullOrEmpty(stem) && bgmMap.TryGetValue(stem, out mapped) && !string.IsNullOrEmpty(mapped))
            {
                return mapped;
            }

            return null;
        }

        private void LoadBgmMap()
        {
            bgmMap.Clear();
            if (string.IsNullOrEmpty(l2dDataPath) || SafePathResolver.IsHttpRoot(l2dDataPath)) return;

            if (!SafePathResolver.TryResolveMedia(l2dDataPath, "l2d_bgm_map.json", out _, out var mapPath, out _) ||
                !File.Exists(mapPath))
            {
                return;
            }

            try
            {
                var jsonText = File.ReadAllText(mapPath, Encoding.UTF8);
                ParseFlatJsonStringMap(jsonText, bgmMap);
                if (bgmMap.Count > 0)
                {
                    debugConsole?.PrintLog($"Loaded L2D BGM Map: <color=lime>{bgmMap.Count}</color>");
                }
            }
            catch (Exception ex)
            {
                debugConsole?.PrintLog($"<color=yellow>Failed to load l2d_bgm_map.json: {ex.Message}</color>");
            }
        }

        private static bool HasTokenIgnoreCase(string[] tokens, int startIndex, string target)
        {
            if (tokens == null) return false;
            for (var i = startIndex; i < tokens.Length; i++)
            {
                if (tokens[i].Equals(target, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static void ParseFlatJsonStringMap(string json, Dictionary<string, string> target)
        {
            if (string.IsNullOrEmpty(json)) return;

            var i = 0;
            var len = json.Length;
            if (len > 0 && json[0] == '\uFEFF') i = 1;

            SkipJsonWhitespace(json, ref i);
            if (i >= len || json[i] != '{') return;
            i++;

            while (i < len)
            {
                SkipJsonWhitespace(json, ref i);
                if (i >= len) break;
                if (json[i] == '}') break;
                if (json[i] == ',')
                {
                    i++;
                    continue;
                }

                if (json[i] != '"') break;
                var key = ReadJsonString(json, ref i);

                SkipJsonWhitespace(json, ref i);
                if (i >= len || json[i] != ':') break;
                i++;

                SkipJsonWhitespace(json, ref i);
                if (i < len && json[i] == '"')
                {
                    var val = ReadJsonString(json, ref i);
                    if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(val))
                    {
                        target[key] = val;
                    }
                }
                else
                {
                    // Skip non-string primitive token cleanly up to next ',' or '}'.
                    while (i < len && json[i] != ',' && json[i] != '}')
                    {
                        i++;
                    }
                }
            }
        }

        private static void SkipJsonWhitespace(string s, ref int index)
        {
            while (index < s.Length && char.IsWhiteSpace(s[index]))
            {
                index++;
            }
        }

        private static string ReadJsonString(string s, ref int index)
        {
            if (index >= s.Length || s[index] != '"') return string.Empty;
            index++;

            var sb = new StringBuilder();
            while (index < s.Length)
            {
                var c = s[index++];
                if (c == '"')
                {
                    return sb.ToString();
                }

                if (c == '\\' && index < s.Length)
                {
                    var esc = s[index++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (index + 4 <= s.Length &&
                                int.TryParse(s.Substring(index, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                            {
                                sb.Append((char)code);
                                index += 4;
                            }
                            break;
                        default:
                            sb.Append(esc);
                            break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }

        private bool HasActiveBgSpr()
        {
            foreach (var kv in bgSprList)
            {
                if (kv.Value != null &&
                    !kv.Value.isSpineBg &&
                    ((kv.Value.gameObject != null && kv.Value.gameObject.activeSelf) ||
                     (kv.Value.bgLayer != null && kv.Value.bgLayer.gameObject != null && kv.Value.bgLayer.gameObject.activeSelf) ||
                     IsAnySceneLayerActive(kv.Value)))
                {
                    return true;
                }
            }

            return false;
        }

        private enum TimelineClipTargetKind
        {
            Home,
            BgLayer,
            SceneLayer
        }

        private struct ResolvedTimelineClipTarget
        {
            public TimelineClipTargetKind Kind;
            public CompanionSkeleton Companion;
        }

        /// <summary>
        /// 将官方 AudioData.Pitch (序列化范围 [-3, 3]) 规整为 Unity AudioSource.pitch 播放倍率：
        /// - 0 视为未配置默认值，映射为原速 1.0；
        /// - 负值 [-3, 0)、极小正偏移 (0, 0.5) 与高偏移 (> 1.75) 按半音偏移 2^(pitch/12) 换算，
        ///   避免负值或 0 被 SoundEffect.Clamp(0.25, 3.0) 压成 0.25x 极慢失真怪声或 3x 尖刺声；
        /// - [0.5, 1.75] 区间（含 1.0 原速与 0.8/1.3 等常见倍率）保持直通。
        /// </summary>
        private static float NormalizeTimelineSfxPitch(float rawPitch)
        {
            if (float.IsNaN(rawPitch) || float.IsInfinity(rawPitch))
            {
                return 1f;
            }

            if (Mathf.Abs(rawPitch) < 0.001f)
            {
                return 1f;
            }

            if (rawPitch < 0f)
            {
                return Mathf.Clamp(Mathf.Pow(2f, Mathf.Clamp(rawPitch, -12f, 0f) / 12f), 0.5f, 2f);
            }

            if (rawPitch < 0.5f || rawPitch > 1.75f)
            {
                return Mathf.Clamp(Mathf.Pow(2f, Mathf.Clamp(rawPitch, 0f, 12f) / 12f), 0.5f, 2f);
            }

            return rawPitch;
        }

        private static SkeletonData GetCompanionSkeletonData(CompanionSkeleton companion)
        {
            if (companion == null || companion.skeletonAnimation == null) return null;
            return companion.skeletonAnimation.Skeleton?.Data
                ?? companion.skeletonAnimation.skeletonDataAsset?.GetSkeletonData(false);
        }

        private static float GetAnimationDurationOrNegative(SkeletonData data, string animName)
        {
            if (data == null || string.IsNullOrEmpty(animName)) return -1f;
            var matched = FindAnimationExactIgnoreCase(data, animName);
            if (string.IsNullOrEmpty(matched)) return -1f;
            var anim = data.FindAnimation(matched);
            return anim != null ? anim.Duration : -1f;
        }

        private static ResolvedTimelineClipTarget[] ResolveTimelineClipTargets(BgSprEntry entry, List<L2dSpineClipData> spineClips)
        {
            var result = new ResolvedTimelineClipTarget[spineClips.Count];
            var homeData = GetSkeletonData(entry);
            var bgData = GetCompanionSkeletonData(entry.bgLayer);
            var usedSceneLayers = new HashSet<CompanionSkeleton>();

            // 第一遍：分配显式 target="scene" 及主骨架不存在该动画但伴随过场骨架存在的 Clip（如 Shigure_00 的 Start_Idle_00）。
            for (var i = 0; i < spineClips.Count; i++)
            {
                var clip = spineClips[i];
                if (clip == null)
                {
                    result[i] = new ResolvedTimelineClipTarget { Kind = TimelineClipTargetKind.Home };
                    continue;
                }

                var explicitScene = string.Equals(clip.target, "scene", StringComparison.OrdinalIgnoreCase);
                if (explicitScene)
                {
                    var chosen = PickBestSceneLayerForClip(entry.sceneLayers, usedSceneLayers, clip, preferUnused: false);
                    if (chosen != null)
                    {
                        usedSceneLayers.Add(chosen);
                        result[i] = new ResolvedTimelineClipTarget { Kind = TimelineClipTargetKind.SceneLayer, Companion = chosen };
                    }
                    else
                    {
                        result[i] = new ResolvedTimelineClipTarget { Kind = TimelineClipTargetKind.Home };
                    }
                    continue;
                }

                var homeHasAnim = !string.IsNullOrEmpty(FindAnimationExactIgnoreCase(homeData, clip.anim));
                if (!homeHasAnim && entry.sceneLayers.Count > 0)
                {
                    var chosen = PickBestSceneLayerForClip(entry.sceneLayers, usedSceneLayers, clip, preferUnused: true);
                    if (chosen != null)
                    {
                        usedSceneLayers.Add(chosen);
                        result[i] = new ResolvedTimelineClipTarget { Kind = TimelineClipTargetKind.SceneLayer, Companion = chosen };
                        continue;
                    }
                }

                result[i] = new ResolvedTimelineClipTarget { Kind = TimelineClipTargetKind.Home };
            }

            // 第二遍：存在尚未分配的过场骨架（如 Shigure_01、CH0184_00）时，将与后续 Home 片段在时间上重叠的非循环前导 Clip 路由到该过场骨架，
            // 防止过场 Clip 错误打到主 _home 的 Track 0 上导致动画覆盖。
            if (entry.sceneLayers.Count > usedSceneLayers.Count)
            {
                for (var i = 0; i < spineClips.Count && entry.sceneLayers.Count > usedSceneLayers.Count; i++)
                {
                    if (result[i].Kind != TimelineClipTargetKind.Home) continue;
                    var clip = spineClips[i];
                    if (clip == null || clip.loop || clip.duration <= 0f) continue;

                    var overlapsLaterHome = false;
                    var clipEnd = clip.start + clip.duration;
                    for (var j = i + 1; j < spineClips.Count; j++)
                    {
                        if (result[j].Kind != TimelineClipTargetKind.Home) continue;
                        var later = spineClips[j];
                        if (later == null) continue;
                        // 同起点的并行 Clip 属于 bgLayer（下一遍处理），此处仅检测错峰交叠的接力过场（如 4.83..10.17 与 9.0、0..6.67 与 4.0）。
                        if (later.start > clip.start + 0.05f && later.start < clipEnd - 0.05f)
                        {
                            overlapsLaterHome = true;
                            break;
                        }
                    }

                    if (!overlapsLaterHome) continue;

                    var chosen = PickBestSceneLayerForClip(entry.sceneLayers, usedSceneLayers, clip, preferUnused: true);
                    if (chosen != null && !usedSceneLayers.Contains(chosen))
                    {
                        usedSceneLayers.Add(chosen);
                        result[i] = new ResolvedTimelineClipTarget { Kind = TimelineClipTargetKind.SceneLayer, Companion = chosen };
                    }
                }
            }

            // 第三遍：存在伴随背景骨架（如 akari_bg、yuzu_bg）时，将同起点、同动画名的双轨并行 Home Clip 拆分路由至 Home 与 BgLayer。
            if (entry.bgLayer != null && bgData != null)
            {
                for (var i = 0; i < spineClips.Count; i++)
                {
                    if (result[i].Kind != TimelineClipTargetKind.Home) continue;
                    var clipA = spineClips[i];
                    if (clipA == null) continue;

                    for (var j = i + 1; j < spineClips.Count; j++)
                    {
                        if (result[j].Kind != TimelineClipTargetKind.Home) continue;
                        var clipB = spineClips[j];
                        if (clipB == null) continue;

                        if (Mathf.Abs(clipA.start - clipB.start) <= 0.05f &&
                            string.Equals(clipA.anim, clipB.anim, StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrEmpty(FindAnimationExactIgnoreCase(bgData, clipA.anim)))
                        {
                            var bgAnimDur = GetAnimationDurationOrNegative(bgData, clipA.anim);
                            var homeAnimDur = GetAnimationDurationOrNegative(homeData, clipA.anim);
                            var aCloserToBg = bgAnimDur > 0f && homeAnimDur > 0f &&
                                              Mathf.Abs(clipA.duration - clipB.duration) > 0.1f &&
                                              Mathf.Abs(clipA.duration - bgAnimDur) < Mathf.Abs(clipB.duration - bgAnimDur);

                            if (aCloserToBg)
                            {
                                result[i] = new ResolvedTimelineClipTarget { Kind = TimelineClipTargetKind.BgLayer, Companion = entry.bgLayer };
                            }
                            else
                            {
                                result[j] = new ResolvedTimelineClipTarget { Kind = TimelineClipTargetKind.BgLayer, Companion = entry.bgLayer };
                            }
                            break;
                        }
                    }
                }
            }

            return result;
        }

        private static CompanionSkeleton PickBestSceneLayerForClip(
            List<CompanionSkeleton> sceneLayers,
            HashSet<CompanionSkeleton> usedSceneLayers,
            L2dSpineClipData clip,
            bool preferUnused)
        {
            if (sceneLayers == null || sceneLayers.Count == 0 || clip == null) return null;

            CompanionSkeleton best = null;
            var bestScore = float.MaxValue;

            for (var i = 0; i < sceneLayers.Count; i++)
            {
                var candidate = sceneLayers[i];
                if (candidate == null) continue;
                var isUsed = usedSceneLayers != null && usedSceneLayers.Contains(candidate);
                if (preferUnused && isUsed) continue;

                var data = GetCompanionSkeletonData(candidate);
                var animDur = GetAnimationDurationOrNegative(data, clip.anim);
                if (animDur < 0f) continue;

                var durDiff = clip.duration > 0f ? Mathf.Abs(animDur - clip.duration) : 0f;
                // 优先未占用且时长最匹配的过场骨架，同分时保持文件序号先后顺序。
                var score = durDiff + (isUsed ? 1000f : 0f) + i * 0.001f;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = candidate;
                }
            }

            if (best != null) return best;
            return preferUnused ? null : sceneLayers[0];
        }

        private static bool HasOtherActiveClipForScene(
            List<L2dSpineClipData> spineClips,
            ResolvedTimelineClipTarget[] clipTargets,
            bool[] spineStarted,
            bool[] spineEnded,
            CompanionSkeleton targetScene,
            int finishedIndex,
            float currentTime)
        {
            for (var j = 0; j < spineClips.Count; j++)
            {
                if (j == finishedIndex) continue;
                if (clipTargets[j].Kind != TimelineClipTargetKind.SceneLayer ||
                    !ReferenceEquals(clipTargets[j].Companion, targetScene))
                {
                    continue;
                }

                var other = spineClips[j];
                if (other == null) continue;
                if (spineStarted[j] && !spineEnded[j])
                {
                    if (other.duration <= 0f || currentTime < other.start + other.duration)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private IEnumerator PlayIntroSceneThenHomeCoroutine(
            BgSprEntry entry,
            List<string> pendingEntryVoices,
            int myVersion,
            bool enableSpineVoiceOnHome = false)
        {
            if (entry == null || entry.introSceneGo == null || entry.introSceneAnimation == null || string.IsNullOrEmpty(entry.introSceneAnim))
            {
                yield break;
            }

            var sceneState = entry.introSceneAnimation.AnimationState;
            sceneState.ClearTracks();
            entry.introSceneAnimation.Skeleton.SetToSetupPose();
            var tr = sceneState.SetAnimation(0, entry.introSceneAnim, false);
            entry.introSceneAnimation.Update(0f);
            entry.introSceneAnimation.LateUpdate();

            var maxWait = tr != null && tr.Animation != null
                ? Mathf.Max(0.1f, tr.Animation.Duration + 0.05f)
                : 0.1f;
            var elapsed = 0f;

            while (entry.animVersion == myVersion && tr != null && !tr.IsComplete && elapsed < maxWait)
            {
                yield return null;
                elapsed += VideoExportController.ScenarioScaledDelta;
            }

            if (entry.animVersion != myVersion)
            {
                SetAllSceneLayersActive(entry, false);
                SyncBackdropVisibility();
                yield break;
            }

            entry.introCoroutine = null;
            SetAllSceneLayersActive(entry, false);

            if (enableSpineVoiceOnHome)
            {
                entry.allowSpineVoiceEvents = true;
                entry.activeVoicePartFilter = null;
            }

            if (entry.skeletonAnimation != null)
            {
                var state = entry.skeletonAnimation.AnimationState;
                state.ClearTracks();
                entry.skeletonAnimation.Skeleton.SetToSetupPose();
                if (!string.IsNullOrEmpty(entry.entryAnim))
                {
                    if (!string.IsNullOrEmpty(entry.defaultIdleAnim) && entry.entryAnim != entry.defaultIdleAnim)
                    {
                        state.SetAnimation(0, entry.entryAnim, false);
                        state.AddAnimation(0, entry.defaultIdleAnim, true, 0f);
                    }
                    else
                    {
                        state.SetAnimation(0, entry.entryAnim, true);
                    }
                }
                else if (!string.IsNullOrEmpty(entry.defaultIdleAnim))
                {
                    state.SetAnimation(0, entry.defaultIdleAnim, true);
                }

                entry.skeletonAnimation.Update(0f);
                entry.skeletonAnimation.LateUpdate();
            }

            if (entry.gameObject != null)
            {
                entry.gameObject.SetActive(true);
            }
            ActivateBgLayerForEntry(entry, playIntro: !string.IsNullOrEmpty(entry.entryAnim));
            SyncBackdropVisibility();

            if (pendingEntryVoices != null && pendingEntryVoices.Count > 0)
            {
                soundFactory?.PlayL2dVoiceSequence(pendingEntryVoices);
            }
        }

        private IEnumerator PlayTimelineCoroutine(
            BgSprEntry entry,
            int myVersion,
            bool hideUi,
            bool skipVoice,
            List<string> inlineVoices,
            bool forceVoice)
        {
            var tl = entry?.timelineData;
            if (entry == null || tl == null)
            {
                if (entry != null) entry.timelinePlaying = false;
                SyncBackdropVisibility();
                yield break;
            }

            entry.timelinePlaying = true;
            entry.timelineHideUiPermanent = hideUi;

            var spineClips = tl.spineClips ?? new List<L2dSpineClipData>();
            var sfxClips = tl.sfxClips ?? new List<L2dSfxClipData>();
            var clipTargets = ResolveTimelineClipTargets(entry, spineClips);

            var spineStarted = new bool[spineClips.Count];
            var spineEnded = new bool[spineClips.Count];
            var sfxFired = new bool[sfxClips.Count];
            var uiHideFired = tl.uiHideAt < 0f;
            var uiShowFired = tl.uiShowAt < 0f;
            var initializedCompanions = new HashSet<CompanionSkeleton>();
            var homeInitialized = false;
            var homeVoiceDispatched = false;

            var maxNonLoopSpineEnd = 0f;
            var maxLoopSpineStart = 0f;
            var lastHomeClipIndex = -1;
            var lastBgClipIndex = -1;
            for (var i = 0; i < spineClips.Count; i++)
            {
                var c = spineClips[i];
                if (c == null) continue;
                var kind = clipTargets[i].Kind;
                if (kind == TimelineClipTargetKind.Home)
                {
                    lastHomeClipIndex = i;
                }
                else if (kind == TimelineClipTargetKind.BgLayer)
                {
                    lastBgClipIndex = i;
                }

                // 过场骨架即使 loop==true 也严格在 [start, start+duration] 区间结束，需计入时间轴结束时刻。
                if (kind == TimelineClipTargetKind.SceneLayer || !c.loop)
                {
                    var end = c.start + Mathf.Max(0f, c.duration);
                    if (end > maxNonLoopSpineEnd) maxNonLoopSpineEnd = end;
                }
                else
                {
                    if (c.start > maxLoopSpineStart) maxLoopSpineStart = c.start;
                }
            }

            var maxSfxStart = 0f;
            for (var i = 0; i < sfxClips.Count; i++)
            {
                if (sfxClips[i] != null && sfxClips[i].start > maxSfxStart)
                {
                    maxSfxStart = sfxClips[i].start;
                }
            }

            var endTime = Mathf.Max(
                tl.uiShowAt >= 0f ? tl.uiShowAt : 0f,
                Mathf.Max(maxNonLoopSpineEnd, Mathf.Max(maxLoopSpineStart, maxSfxStart)));
            if (endTime <= 0f)
            {
                endTime = Mathf.Max(0f, tl.duration);
            }

            var t = 0f;
            while (entry.animVersion == myVersion)
            {
                if (!uiHideFired && tl.uiHideAt >= 0f && t >= tl.uiHideAt)
                {
                    uiHideFired = true;
                    onL2dHideUiChanged?.Invoke(true);
                }

                for (var i = 0; i < spineClips.Count; i++)
                {
                    var clip = spineClips[i];
                    if (clip == null) continue;
                    var clipTarget = clipTargets[i];

                    if (!spineStarted[i] && t >= clip.start)
                    {
                        spineStarted[i] = true;
                        if (clipTarget.Kind == TimelineClipTargetKind.SceneLayer)
                        {
                            var scene = clipTarget.Companion;
                            if (scene != null && scene.gameObject != null && scene.skeletonAnimation != null)
                            {
                                if (entry.gameObject != null)
                                {
                                    scene.gameObject.transform.localPosition = entry.gameObject.transform.localPosition + new Vector3(0f, 0f, scene.zOffset);
                                    scene.gameObject.transform.localScale = entry.gameObject.transform.localScale;
                                }
                                var sceneState = scene.skeletonAnimation.AnimationState;
                                if (!initializedCompanions.Contains(scene))
                                {
                                    initializedCompanions.Add(scene);
                                    sceneState.ClearTracks();
                                    scene.skeletonAnimation.Skeleton.SetToSetupPose();
                                }
                                var sceneData = GetCompanionSkeletonData(scene);
                                var animName = FindAnimationExactIgnoreCase(sceneData, clip.anim) ?? scene.defaultAnim;
                                if (!string.IsNullOrEmpty(animName))
                                {
                                    StartTimelineClip(sceneState, animName, clip, t);
                                }
                                scene.skeletonAnimation.Update(0f);
                                scene.skeletonAnimation.LateUpdate();
                                scene.gameObject.SetActive(true);
                                SyncBackdropVisibility();
                            }
                        }
                        else if (clipTarget.Kind == TimelineClipTargetKind.BgLayer)
                        {
                            var bg = clipTarget.Companion;
                            if (bg != null && bg.gameObject != null && bg.skeletonAnimation != null)
                            {
                                if (entry.gameObject != null)
                                {
                                    bg.gameObject.transform.localPosition = entry.gameObject.transform.localPosition + new Vector3(0f, 0f, bg.zOffset);
                                    bg.gameObject.transform.localScale = entry.gameObject.transform.localScale;
                                }
                                var bgState = bg.skeletonAnimation.AnimationState;
                                if (!initializedCompanions.Contains(bg))
                                {
                                    initializedCompanions.Add(bg);
                                    bgState.ClearTracks();
                                    bg.skeletonAnimation.Skeleton.SetToSetupPose();
                                }
                                var bgData = GetCompanionSkeletonData(bg);
                                var animName = FindAnimationExactIgnoreCase(bgData, clip.anim) ?? bg.defaultAnim;
                                if (!string.IsNullOrEmpty(animName))
                                {
                                    StartTimelineClip(bgState, animName, clip, t);
                                    if (!clip.loop && i == lastBgClipIndex && !string.IsNullOrEmpty(bg.defaultAnim))
                                    {
                                        bgState.AddAnimation(0, bg.defaultAnim, true, 0f);
                                    }
                                }
                                bg.skeletonAnimation.Update(0f);
                                bg.skeletonAnimation.LateUpdate();
                                bg.gameObject.SetActive(true);
                                SyncBackdropVisibility();
                            }
                        }
                        else
                        {
                            if (entry.gameObject != null && entry.skeletonAnimation != null)
                            {
                                var homeState = entry.skeletonAnimation.AnimationState;
                                if (!homeInitialized)
                                {
                                    homeInitialized = true;
                                    homeState.ClearTracks();
                                    entry.skeletonAnimation.Skeleton.SetToSetupPose();
                                }
                                var homeData = GetSkeletonData(entry);
                                var animName = FindAnimationExactIgnoreCase(homeData, clip.anim);
                                if (string.IsNullOrEmpty(animName))
                                {
                                    animName = clip.loop ? entry.defaultIdleAnim : entry.entryAnim;
                                }
                                if (!string.IsNullOrEmpty(animName))
                                {
                                    StartTimelineClip(homeState, animName, clip, t);
                                    if (!clip.loop && i == lastHomeClipIndex && !string.IsNullOrEmpty(entry.defaultIdleAnim))
                                    {
                                        homeState.AddAnimation(0, entry.defaultIdleAnim, true, 0f);
                                    }
                                }
                                entry.skeletonAnimation.Update(0f);
                                entry.skeletonAnimation.LateUpdate();
                                entry.gameObject.SetActive(true);

                                // 对于无独立 bg 轨道的伴随背景（如 Hoshino_home_background），随主骨架首次激活同步显现并循环 Idle_01。
                                if (entry.bgLayer != null && lastBgClipIndex < 0 && !initializedCompanions.Contains(entry.bgLayer))
                                {
                                    initializedCompanions.Add(entry.bgLayer);
                                    ActivateBgLayerForEntry(entry, playIntro: false);
                                }

                                SyncBackdropVisibility();

                                if (!homeVoiceDispatched &&
                                    (string.IsNullOrEmpty(entry.entryAnim) ||
                                     string.Equals(animName, entry.entryAnim, StringComparison.OrdinalIgnoreCase)))
                                {
                                    homeVoiceDispatched = true;
                                    DispatchStartVoice(entry, homeData, skipVoice, inlineVoices, forceVoice, true);
                                }
                            }
                        }
                    }

                    // 官方 Unity Timeline 中 AnimationPlayableAsset.loop 仅代表在 Clip 时间窗 [start, start+duration] 内循环，
                    // 到达结束时间后（若无同一过场骨架的其他活跃 Clip）必须立即隐藏，修复 Fuuka_Scene 循环过场遮挡主骨架问题。
                    if (spineStarted[i] &&
                        !spineEnded[i] &&
                        clipTarget.Kind == TimelineClipTargetKind.SceneLayer &&
                        clip.duration > 0f &&
                        t >= clip.start + clip.duration)
                    {
                        spineEnded[i] = true;
                        var scene = clipTarget.Companion;
                        if (scene != null &&
                            scene.gameObject != null &&
                            !HasOtherActiveClipForScene(spineClips, clipTargets, spineStarted, spineEnded, scene, i, t))
                        {
                            scene.gameObject.SetActive(false);
                            SyncBackdropVisibility();
                        }
                    }
                }

                for (var i = 0; i < sfxClips.Count; i++)
                {
                    if (!sfxFired[i] && sfxClips[i] != null && t >= sfxClips[i].start)
                    {
                        sfxFired[i] = true;
                        var sfx = sfxClips[i];
                        if (!string.IsNullOrEmpty(sfx.clip))
                        {
                            var normalizedPitch = NormalizeTimelineSfxPitch(sfx.pitch);
                            soundFactory?.PlayL2dSfx(sfx.clip, sfx.volume, normalizedPitch);
                        }
                    }
                }

                if (!uiShowFired && tl.uiShowAt >= 0f && t >= tl.uiShowAt)
                {
                    uiShowFired = true;
                    if (!entry.timelineHideUiPermanent)
                    {
                        onL2dHideUiChanged?.Invoke(false);
                    }
                }

                if (t >= endTime)
                {
                    break;
                }

                yield return null;
                t += VideoExportController.ScenarioScaledDelta;
            }

            if (entry.animVersion != myVersion)
            {
                entry.timelinePlaying = false;
                SetAllSceneLayersActive(entry, false);
                SyncBackdropVisibility();
                yield break;
            }

            entry.timelinePlaying = false;
            entry.introCoroutine = null;

            SetAllSceneLayersActive(entry, false);

            if (entry.gameObject != null)
            {
                if (entry.skeletonAnimation != null && !string.IsNullOrEmpty(entry.defaultIdleAnim))
                {
                    var state = entry.skeletonAnimation.AnimationState;
                    if (state != null)
                    {
                        var cur = state.GetCurrent(0);
                        if (cur == null || cur.Animation == null ||
                            !string.Equals(cur.Animation.Name, entry.defaultIdleAnim, StringComparison.OrdinalIgnoreCase) ||
                            !cur.Loop)
                        {
                            state.SetAnimation(0, entry.defaultIdleAnim, true);
                            entry.skeletonAnimation.Update(0f);
                            entry.skeletonAnimation.LateUpdate();
                        }
                    }
                }
                entry.gameObject.SetActive(true);
            }

            if (entry.bgLayer != null && entry.bgLayer.gameObject != null)
            {
                if (!entry.bgLayer.gameObject.activeSelf)
                {
                    ActivateBgLayerForEntry(entry, playIntro: false);
                }
                else if (entry.bgLayer.skeletonAnimation != null && !string.IsNullOrEmpty(entry.bgLayer.defaultAnim))
                {
                    var bgState = entry.bgLayer.skeletonAnimation.AnimationState;
                    var curBg = bgState != null ? bgState.GetCurrent(0) : null;
                    if (bgState != null && (curBg == null || curBg.Animation == null ||
                        !string.Equals(curBg.Animation.Name, entry.bgLayer.defaultAnim, StringComparison.OrdinalIgnoreCase) ||
                        !curBg.Loop))
                    {
                        bgState.SetAnimation(0, entry.bgLayer.defaultAnim, true);
                        entry.bgLayer.skeletonAnimation.Update(0f);
                        entry.bgLayer.skeletonAnimation.LateUpdate();
                    }
                }
            }

            SyncBackdropVisibility();

            if (!uiShowFired && tl.uiShowAt >= 0f && !entry.timelineHideUiPermanent)
            {
                onL2dHideUiChanged?.Invoke(false);
            }
        }

        private void DispatchStartVoice(
            BgSprEntry entry,
            SkeletonData homeSkeletonData,
            bool skipVoice,
            List<string> inlineVoices,
            bool forceVoice,
            bool allowSpineEventsForEntryAnim)
        {
            if (entry == null) return;
            if (skipVoice)
            {
                entry.allowSpineVoiceEvents = false;
                entry.activeVoicePartFilter = null;
                soundFactory?.StopL2dVoice();
                return;
            }

            if (inlineVoices != null && inlineVoices.Count > 0)
            {
                entry.allowSpineVoiceEvents = false;
                entry.activeVoicePartFilter = null;
                soundFactory?.PlayL2dVoiceSequence(inlineVoices);
                return;
            }

            if (TryGetBoundVoice(entry, new[] { "0", "start", "start_idle_01" }, out var boundStart))
            {
                entry.allowSpineVoiceEvents = false;
                entry.activeVoicePartFilter = null;
                soundFactory?.PlayL2dVoiceSequence(boundStart);
                return;
            }

            if (allowSpineEventsForEntryAnim &&
                (autoVoiceEnabled || forceVoice) &&
                !string.IsNullOrEmpty(entry.entryAnim) &&
                AnimationHasVoiceEvent(entry, homeSkeletonData, entry.entryAnim))
            {
                entry.allowSpineVoiceEvents = true;
                entry.activeVoicePartFilter = null;
                return;
            }

            entry.allowSpineVoiceEvents = false;
            entry.activeVoicePartFilter = null;
            PlayStartVoiceForEntry(entry, inlineVoices, forceVoice);
        }

        private void OnSpineEvent(BgSprEntry entry, TrackEntry trackEntry, Spine.Event e)
        {
            if (entry == null || e == null || e.Data == null) return;

            var token = ExtractSpineEventToken(e);
            if (string.IsNullOrEmpty(token)) return;

            var isMemorialVoice = token.IndexOf("MemorialLobby", StringComparison.OrdinalIgnoreCase) >= 0;
            string resolvedVoiceRelPath = null;
            if (!isMemorialVoice)
            {
                resolvedVoiceRelPath = ResolveVoiceClipPathByName(entry, token);
            }

            if (isMemorialVoice || !string.IsNullOrEmpty(resolvedVoiceRelPath))
            {
                if (!entry.allowSpineVoiceEvents) return;

                if (entry.activeVoicePartFilter.HasValue &&
                    TryExtractMemorialLobbyPart(token, out var partNum) &&
                    partNum != entry.activeVoicePartFilter.Value)
                {
                    return;
                }

                if (string.IsNullOrEmpty(resolvedVoiceRelPath))
                {
                    resolvedVoiceRelPath = ResolveVoiceClipPathByName(entry, token);
                }

                if (!string.IsNullOrEmpty(resolvedVoiceRelPath))
                {
                    var now = VideoExportController.HasFrameClock
                        ? (float)VideoExportController.FrameTime
                        : Time.unscaledTime;
                    if (string.Equals(entry.lastSpineVoiceToken, token, StringComparison.OrdinalIgnoreCase) &&
                        now - entry.lastSpineVoiceTime < 0.08f)
                    {
                        return;
                    }
                    entry.lastSpineVoiceToken = token;
                    entry.lastSpineVoiceTime = now;

                    soundFactory?.PlayL2dVoiceSequence(new List<string> { resolvedVoiceRelPath }, 0f, null);
                    var trackTime = trackEntry != null ? trackEntry.TrackTime : 0f;
                    debugConsole?.PrintLog($"Spine Event Voice: <color=lime>{token}</color> @ {trackTime:F2}s");
                    Debug.Log($"Spine Event Voice: {token} @ {trackTime:F2}s");
                }
                return;
            }

            if (token.StartsWith("SE_", StringComparison.OrdinalIgnoreCase) ||
                token.StartsWith("SFX_", StringComparison.OrdinalIgnoreCase))
            {
                soundFactory?.PlayL2dSfx(token, 0.7f, 1f);
            }
        }

        private bool AnimationHasVoiceEvent(BgSprEntry entry, SkeletonData data, string animName)
        {
            if (data == null || string.IsNullOrEmpty(animName)) return false;
            var anim = data.FindAnimation(animName);
            if (anim == null || anim.Timelines == null) return false;

            var timelines = anim.Timelines.Items;
            for (var i = 0; i < anim.Timelines.Count; i++)
            {
                var eventTimeline = timelines[i] as EventTimeline;
                if (eventTimeline == null || eventTimeline.Events == null) continue;

                var events = eventTimeline.Events;
                for (var j = 0; j < events.Length; j++)
                {
                    var ev = events[j];
                    if (ev == null || ev.Data == null) continue;
                    var token = ExtractSpineEventToken(ev);
                    if (string.IsNullOrEmpty(token)) continue;
                    if (token.IndexOf("MemorialLobby", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                    if (entry != null && !string.IsNullOrEmpty(ResolveVoiceClipPathByName(entry, token)))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static string ExtractSpineEventToken(Spine.Event e)
        {
            if (e == null || e.Data == null) return null;

            var dataName = CleanEventToken(e.Data.Name);
            var strVal = CleanEventToken(e.String);
            var dataStrVal = CleanEventToken(e.Data.@String);
            var audioPath = CleanEventToken(e.Data.AudioPath);

            var isGenericName = string.IsNullOrEmpty(dataName) ||
                                dataName.Equals("Sound", StringComparison.OrdinalIgnoreCase) ||
                                dataName.Equals("Voice", StringComparison.OrdinalIgnoreCase) ||
                                dataName.Equals("Talk", StringComparison.OrdinalIgnoreCase) ||
                                dataName.Equals("SE", StringComparison.OrdinalIgnoreCase) ||
                                dataName.Equals("SFX", StringComparison.OrdinalIgnoreCase) ||
                                dataName.Equals("Audio", StringComparison.OrdinalIgnoreCase);

            if (!string.IsNullOrEmpty(strVal)) return strVal;
            if (!isGenericName && !string.IsNullOrEmpty(dataName)) return dataName;
            if (!string.IsNullOrEmpty(dataStrVal)) return dataStrVal;
            if (!string.IsNullOrEmpty(audioPath)) return audioPath;
            return dataName;
        }

        private static string CleanEventToken(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            var trimmed = raw.Trim();
            if (trimmed.Length == 0) return null;

            var slash = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
            if (slash >= 0 && slash < trimmed.Length - 1)
            {
                trimmed = trimmed.Substring(slash + 1);
            }

            var dot = trimmed.LastIndexOf('.');
            if (dot > 0)
            {
                trimmed = trimmed.Substring(0, dot);
            }

            return trimmed.Trim();
        }

        private static bool TryExtractMemorialLobbyPart(string token, out int partNum)
        {
            partNum = -1;
            if (string.IsNullOrEmpty(token)) return false;

            const string marker = "MemorialLobby_";
            var idx = token.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return false;

            var tail = token.Substring(idx + marker.Length);
            var parts = tail.Split(new[] { '_' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return false;

            var partSeg = parts[1];
            var digitLen = 0;
            while (digitLen < partSeg.Length && partSeg[digitLen] >= '0' && partSeg[digitLen] <= '9')
            {
                digitLen++;
            }

            if (digitLen == 0) return false;
            return int.TryParse(partSeg.Substring(0, digitLen), NumberStyles.Integer, CultureInfo.InvariantCulture, out partNum) &&
                   partNum > 0;
        }

        private string ResolveVoiceClipPathByName(BgSprEntry entry, string token)
        {
            if (soundFactory == null || string.IsNullOrEmpty(token)) return null;

            var rawVoicePath = soundFactory.VoiceDataPath;
            if (string.IsNullOrEmpty(rawVoicePath) || SafePathResolver.IsHttpRoot(rawVoicePath))
            {
                return null;
            }

            return ResolveVoiceClipPathByName(SafePathResolver.ExtraDirectory(rawVoicePath), entry, token)
                ?? ResolveVoiceClipPathByName(ToLocalFilePath(rawVoicePath), entry, token);
        }

        private string ResolveVoiceClipPathByName(string voiceRoot, BgSprEntry entry, string token)
        {
            if (string.IsNullOrEmpty(voiceRoot) || !Directory.Exists(voiceRoot))
            {
                return null;
            }

            var charStem = entry?.assetKey ?? string.Empty;
            if (charStem.EndsWith("_home", StringComparison.OrdinalIgnoreCase) && charStem.Length > 5)
            {
                charStem = charStem.Substring(0, charStem.Length - 5);
            }

            var candidateStems = new List<string>(2) { token };
            if (token.Length >= 2 &&
                char.IsLetter(token[token.Length - 1]) &&
                char.IsDigit(token[token.Length - 2]))
            {
                candidateStems.Add(token.Substring(0, token.Length - 1));
            }

            var candidateDirs = new List<string>(4);
            if (!string.IsNullOrEmpty(charStem))
            {
                candidateDirs.Add(FindCachedVoiceSubdirectory(voiceRoot, $"JP_{charStem}"));
                candidateDirs.Add(FindCachedVoiceSubdirectory(voiceRoot, charStem));
                candidateDirs.Add(FindCachedVocJpSubdirectory(voiceRoot, $"JP_{charStem}"));
            }
            candidateDirs.Add(voiceRoot);

            for (var s = 0; s < candidateStems.Count; s++)
            {
                var targetStem = candidateStems[s];
                for (var d = 0; d < candidateDirs.Count; d++)
                {
                    var dir = candidateDirs[d];
                    if (string.IsNullOrEmpty(dir)) continue;

                    var dirCache = GetOrBuildVoiceDirCache(voiceRoot, dir);
                    if (dirCache != null &&
                        dirCache.BestRelPathByStem.TryGetValue(targetStem, out var relUnix) &&
                        !string.IsNullOrEmpty(relUnix))
                    {
                        return relUnix;
                    }
                }
            }

            return null;
        }

        private IEnumerator LoadTimelineCoroutine(
            string baseDirOrUrl,
            string relMainAssetNoExt,
            string localMainAssetNoExt,
            string id,
            Action<L2dTimelineData> onLoaded)
        {
            if (string.IsNullOrEmpty(baseDirOrUrl) || string.IsNullOrEmpty(relMainAssetNoExt))
            {
                yield break;
            }

            var candidateRelPaths = new List<string>(2) { relMainAssetNoExt + "_timeline.json" };
            if (relMainAssetNoExt.EndsWith("_home", StringComparison.OrdinalIgnoreCase) && relMainAssetNoExt.Length > 5)
            {
                candidateRelPaths.Add(relMainAssetNoExt.Substring(0, relMainAssetNoExt.Length - 5) + "_timeline.json");
            }

            if (SafePathResolver.IsHttpRoot(baseDirOrUrl))
            {
                for (var i = 0; i < candidateRelPaths.Count; i++)
                {
                    if (!SafePathResolver.TryResolveUnderRoot(baseDirOrUrl, candidateRelPaths[i], out var uri, out _, out _))
                    {
                        continue;
                    }

                    using (var uwr = UnityWebRequest.Get(uri))
                    {
                        yield return uwr.SendWebRequest();
                        if (uwr.result != UnityWebRequest.Result.Success)
                        {
                            continue;
                        }

                        var json = uwr.downloadHandler != null ? uwr.downloadHandler.text : null;
                        if (string.IsNullOrEmpty(json)) continue;
                        var parsed = TryParseTimelineJson(json, id, uri);
                        if (parsed != null)
                        {
                            onLoaded?.Invoke(parsed);
                            yield break;
                        }
                    }
                }
                yield break;
            }

            string foundLocalPath = null;
            for (var i = 0; i < candidateRelPaths.Count; i++)
            {
                if (SafePathResolver.TryResolveLocalFileUnderRoot(baseDirOrUrl, candidateRelPaths[i], out var candidateLocal, out _) &&
                    File.Exists(candidateLocal))
                {
                    foundLocalPath = candidateLocal;
                    break;
                }
            }

            if (string.IsNullOrEmpty(foundLocalPath) && !string.IsNullOrEmpty(localMainAssetNoExt))
            {
                var dir = Path.GetDirectoryName(localMainAssetNoExt);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    var files = Directory.GetFiles(dir, "*_timeline.json");
                    for (var i = 0; i < candidateRelPaths.Count && string.IsNullOrEmpty(foundLocalPath); i++)
                    {
                        var targetFile = Path.GetFileName(candidateRelPaths[i]);
                        for (var f = 0; f < files.Length; f++)
                        {
                            if (string.Equals(Path.GetFileName(files[f]), targetFile, StringComparison.OrdinalIgnoreCase))
                            {
                                var relDir = GetRelativeDirectoryPrefix(relMainAssetNoExt);
                                var matchedRel = CombineRelativeAssetPath(relDir, Path.GetFileName(files[f]));
                                if (SafePathResolver.TryResolveLocalFileUnderRoot(baseDirOrUrl, matchedRel, out var validatedPath, out _))
                                {
                                    foundLocalPath = validatedPath;
                                }
                                break;
                            }
                        }
                    }
                }
            }

            if (string.IsNullOrEmpty(foundLocalPath)) yield break;

            try
            {
                var json = File.ReadAllText(foundLocalPath, Encoding.UTF8);
                if (!string.IsNullOrEmpty(json))
                {
                    var parsed = TryParseTimelineJson(json, id, foundLocalPath);
                    if (parsed != null)
                    {
                        onLoaded?.Invoke(parsed);
                    }
                }
            }
            catch (Exception ex)
            {
                debugConsole?.PrintLog($"<color=yellow>Failed to load L2D Timeline ({foundLocalPath}): {ex.Message}</color>");
            }
        }

        private static void StartTimelineClip(Spine.AnimationState state, string name, L2dSpineClipData clip, float time)
        {
            // SpineAnimationStateMixerBehaviour.ProcessFrame samples the playable before display.
            var speed = clip.timeScale > 0f ? clip.timeScale : 1f;
            var localTime = clip.clipIn + (time - clip.start) * speed;
            var mix = clip.customDuration ? clip.mixDuration / speed : 0f;
            Spine.TrackEntry track;
            if (mix > 0f && state.GetCurrent(0) == null)
            {
                state.SetEmptyAnimation(0, 0f);
                track = state.AddAnimation(0, name, clip.loop, 0f);
            }
            else track = state.SetAnimation(0, name, clip.loop);
            track.TrackTime = localTime;
            track.TimeScale = speed;
            if (clip.customDuration) track.SetMixDuration(mix, 0f);
        }

        private L2dTimelineData TryParseTimelineJson(string json, string id, string sourceLabel)
        {
            try
            {
                var data = JsonUtility.FromJson<L2dTimelineData>(json);
                if (data != null)
                {
                    debugConsole?.PrintLog($"Loaded L2D Timeline: <color=lime>{id}</color> ({data.duration:F2}s)");
                }
                return data;
            }
            catch (Exception ex)
            {
                debugConsole?.PrintLog($"<color=yellow>Failed to parse L2D Timeline ({sourceLabel}): {ex.Message}</color>");
                return null;
            }
        }

        private void ReturnEntryToIdle(BgSprEntry entry, int expectedVersion)
        {
            if (entry == null || entry.gameObject == null || !entry.gameObject.activeInHierarchy) return;
            if (entry.animVersion != expectedVersion) return;
            if (entry.skeletonAnimation == null) return;

            entry.allowSpineVoiceEvents = false;
            entry.activeVoicePartFilter = null;
            StopPatMotion(entry);

            var state = entry.skeletonAnimation.AnimationState;
            if (state == null) return;

            SetIdleFromTalk(state, entry);
        }

        private void InterruptIntroAndActivateMain(BgSprEntry entry, bool activateMain)
        {
            if (entry == null) return;
            entry.animVersion++;
            entry.allowSpineVoiceEvents = false;
            entry.activeVoicePartFilter = null;
            entry.timelinePlaying = false;
            StopPatMotion(entry);
            if (entry.introCoroutine != null)
            {
                StopCoroutine(entry.introCoroutine);
                entry.introCoroutine = null;
            }
            SetAllSceneLayersActive(entry, false);
            if (activateMain && entry.gameObject != null && !entry.gameObject.activeSelf)
            {
                if (entry.skeletonAnimation != null)
                {
                    entry.skeletonAnimation.Update(0f);
                    entry.skeletonAnimation.LateUpdate();
                }
                entry.gameObject.SetActive(true);
                if (entry.bgLayer != null && entry.bgLayer.gameObject != null && !entry.bgLayer.gameObject.activeSelf)
                {
                    ActivateBgLayerForEntry(entry, playIntro: false);
                }
            }
            SyncBackdropVisibility();
        }

        private IEnumerator MoveEntryCoroutine(BgSprEntry entry, Vector3 targetPos, float duration)
        {
            var tr = entry.gameObject.transform;
            var startPos = tr.localPosition;
            var elapsed = 0f;

            while (elapsed < duration)
            {
                if (tr == null) yield break;
                elapsed += VideoExportController.ScenarioScaledDelta;
                var t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
                var nextPos = Vector3.LerpUnclamped(startPos, targetPos, t);
                ApplyEntryPosition(entry, nextPos);
                yield return null;
            }

            if (tr != null)
            {
                ApplyEntryPosition(entry, targetPos);
            }
            entry.moveCoroutine = null;
        }

        private IEnumerator ScaleEntryCoroutine(BgSprEntry entry, Vector3 targetScale, float duration)
        {
            var tr = entry.gameObject.transform;
            var startScale = tr.localScale;
            var elapsed = 0f;

            while (elapsed < duration)
            {
                if (tr == null) yield break;
                elapsed += VideoExportController.ScenarioScaledDelta;
                var t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
                var nextScale = Vector3.LerpUnclamped(startScale, targetScale, t);
                ApplyEntryScale(entry, nextScale);
                yield return null;
            }

            if (tr != null)
            {
                ApplyEntryScale(entry, targetScale);
            }
            entry.scaleCoroutine = null;
        }

        private void StopEntryCoroutines(BgSprEntry entry)
        {
            if (entry.moveCoroutine != null)
            {
                StopCoroutine(entry.moveCoroutine);
                entry.moveCoroutine = null;
            }
            if (entry.scaleCoroutine != null)
            {
                StopCoroutine(entry.scaleCoroutine);
                entry.scaleCoroutine = null;
            }
            if (entry.introCoroutine != null)
            {
                StopCoroutine(entry.introCoroutine);
                entry.introCoroutine = null;
            }
            entry.timelinePlaying = false;
        }

        private bool TryGetEntry(string id, out BgSprEntry entry)
        {
            if (bgSprList.TryGetValue(id, out entry) && entry != null && entry.gameObject != null)
            {
                return true;
            }

            debugConsole?.PrintLog($"<color=red>BgSpr not found: {id}</color>");
            entry = null;
            return false;
        }

        private void EnsureBgSprBase()
        {
            if (bgSprBase == null)
            {
                bgSprBase = GameObject.Find("BgSprBase") ?? new GameObject("BgSprBase");
            }

            bgSprBase.transform.position = BgSprBasePosition;
            bgSprBase.transform.localScale = Vector3.one;

            if (bgSprTransformPivot == null)
            {
                var existingPivot = bgSprBase.transform.Find("BgSprTransformPivot");
                if (existingPivot != null)
                {
                    bgSprTransformPivot = existingPivot.gameObject;
                }
                else
                {
                    bgSprTransformPivot = new GameObject("BgSprTransformPivot");
                    bgSprTransformPivot.transform.SetParent(bgSprBase.transform, false);
                }
            }
            ApplyBgTransformToPivot();
            EnsureL2dBackdrop();
        }

        private static string NormalizeRelativeAssetNoExt(string rawRel)
        {
            if (string.IsNullOrWhiteSpace(rawRel)) return null;
            var cleaned = rawRel.Trim().Trim('"').Replace('\\', '/');
            if (cleaned.EndsWith(".skel", StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned.Substring(0, cleaned.Length - 5);
            }
            else if (cleaned.EndsWith(".atlas", StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned.Substring(0, cleaned.Length - 6);
            }
            return cleaned;
        }

        private static string GetRelativeDirectoryPrefix(string relPath)
        {
            if (string.IsNullOrEmpty(relPath)) return string.Empty;
            var normalized = relPath.Replace('\\', '/');
            var slash = normalized.LastIndexOf('/');
            return slash > 0 ? normalized.Substring(0, slash) : string.Empty;
        }

        private static string CombineRelativeAssetPath(string relDir, string fileName)
        {
            if (string.IsNullOrEmpty(relDir)) return fileName;
            return $"{relDir.TrimEnd('/')}/{fileName.TrimStart('/')}";
        }

        private static bool TryValidateAssetCandidate(
            string baseDirOrUrl,
            string relAssetNoExt,
            bool requireLocalExists,
            out string resolvedLocalNoExt)
        {
            resolvedLocalNoExt = null;
            if (string.IsNullOrWhiteSpace(baseDirOrUrl) || string.IsNullOrWhiteSpace(relAssetNoExt))
            {
                return false;
            }

            if (!SafePathResolver.TryResolveUnderRoot(baseDirOrUrl, relAssetNoExt + ".skel", out _, out var localSkelPath, out _))
            {
                return false;
            }

            if (SafePathResolver.IsHttpRoot(baseDirOrUrl))
            {
                return true;
            }

            if (string.IsNullOrEmpty(localSkelPath))
            {
                return false;
            }

            if (requireLocalExists && !File.Exists(localSkelPath))
            {
                return false;
            }

            resolvedLocalNoExt = localSkelPath.EndsWith(".skel", StringComparison.OrdinalIgnoreCase)
                ? localSkelPath.Substring(0, localSkelPath.Length - 5)
                : localSkelPath;
            return true;
        }

        private bool TryResolveSpineBgAssetLocation(string name, out string root, out string relative, out string local)
        {
            return TryResolveSkeleton(name, out root, out relative, out local, spineBgDataPath, l2dDataPath, sprDataPath);
        }

        private bool TryResolveL2dAssetLocation(string name, out string root, out string relative, out string local)
        {
            return TryResolveSkeleton(name, out root, out relative, out local, l2dDataPath, sprDataPath);
        }

        // Pin the skeleton, atlas, page textures and companion files to the same directory.
        private static bool TryResolveSkeleton(string name, out string root, out string relative, out string local,
            params string[] roots)
        {
            root = relative = local = null;
            var normalized = NormalizeRelativeAssetNoExt(name);
            foreach (var location in SafePathResolver.MediaLocations(normalized, roots))
            {
                var candidate = location.name;
                if (!TryValidateAssetCandidate(location.root, candidate, true, out local))
                {
                    if (candidate.IndexOf('/') >= 0) continue;
                    candidate += "/" + location.name;
                    if (!TryValidateAssetCandidate(location.root, candidate, true, out local)) continue;
                }
                root = location.root;
                relative = candidate;
                return true;
            }
            return false;
        }

        private static void DiscoverCompanionSkeletons(
            string baseDirOrUrl,
            string relMainAssetNoExt,
            string localMainAssetNoExt,
            out string bgRelAssetNoExt,
            out List<string> sceneRelAssetsNoExt)
        {
            bgRelAssetNoExt = null;
            sceneRelAssetsNoExt = new List<string>();

            if (string.IsNullOrEmpty(baseDirOrUrl) ||
                SafePathResolver.IsHttpRoot(baseDirOrUrl) ||
                string.IsNullOrEmpty(localMainAssetNoExt))
            {
                return;
            }

            var mainStem = Path.GetFileName(localMainAssetNoExt);
            if (string.IsNullOrEmpty(mainStem) ||
                !mainStem.EndsWith("_home", StringComparison.OrdinalIgnoreCase) ||
                mainStem.Length <= 5)
            {
                return;
            }

            var dir = Path.GetDirectoryName(localMainAssetNoExt);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                return;
            }

            var prefix = mainStem.Substring(0, mainStem.Length - 5);
            var relDir = GetRelativeDirectoryPrefix(relMainAssetNoExt);
            var files = Directory.GetFiles(dir, "*.skel");

            string bgExactBackground = null;
            string bgPrefixBg = null;
            string bgStemBg = null;
            var sceneCandidates = new List<(int order, string stem, string relPath)>();

            for (var i = 0; i < files.Length; i++)
            {
                var stem = Path.GetFileNameWithoutExtension(files[i]);
                if (string.IsNullOrEmpty(stem) || string.Equals(stem, mainStem, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var candidateRel = CombineRelativeAssetPath(relDir, stem);
                if (!SafePathResolver.TryResolveLocalFileUnderRoot(baseDirOrUrl, candidateRel + ".skel", out _, out _))
                {
                    continue;
                }

                // 1) 伴随背景骨架：*_home_background（如 Hoshino_home_background）、<prefix>_bg（如 akari_bg / yuzu_bg）、<stem>_bg。
                if (string.Equals(stem, mainStem + "_background", StringComparison.OrdinalIgnoreCase))
                {
                    bgExactBackground = candidateRel;
                    continue;
                }
                if (string.Equals(stem, prefix + "_bg", StringComparison.OrdinalIgnoreCase))
                {
                    bgPrefixBg = candidateRel;
                    continue;
                }
                if (string.Equals(stem, mainStem + "_bg", StringComparison.OrdinalIgnoreCase))
                {
                    bgStemBg = candidateRel;
                    continue;
                }

                // 2) 过场骨架：<prefix>_scene（如 Aru_scene / Fuuka_Scene / akari_scene）、
                //    <prefix>_scene_<digits>（如 Wakamo_Scene_0）、<prefix>_<digits>（如 Shigure_00 / Shigure_01 / CH0184_00）。
                if (string.Equals(stem, prefix + "_scene", StringComparison.OrdinalIgnoreCase))
                {
                    sceneCandidates.Add((-1, stem, candidateRel));
                    continue;
                }

                var scenePrefix = prefix + "_scene_";
                if (stem.Length > scenePrefix.Length &&
                    stem.StartsWith(scenePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    var tail = stem.Substring(scenePrefix.Length);
                    if (IsDigitsOnly(tail) &&
                        int.TryParse(tail, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sceneIdx))
                    {
                        sceneCandidates.Add((sceneIdx, stem, candidateRel));
                        continue;
                    }
                }

                var numericPrefix = prefix + "_";
                if (stem.Length > numericPrefix.Length &&
                    stem.StartsWith(numericPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    var tail = stem.Substring(numericPrefix.Length);
                    if (IsDigitsOnly(tail) &&
                        int.TryParse(tail, NumberStyles.Integer, CultureInfo.InvariantCulture, out var partIdx))
                    {
                        sceneCandidates.Add((partIdx, stem, candidateRel));
                    }
                }
            }

            bgRelAssetNoExt = bgExactBackground ?? bgPrefixBg ?? bgStemBg;

            if (sceneCandidates.Count > 0)
            {
                sceneCandidates.Sort((a, b) =>
                {
                    var cmp = a.order.CompareTo(b.order);
                    return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.stem, b.stem);
                });
                for (var i = 0; i < sceneCandidates.Count; i++)
                {
                    sceneRelAssetsNoExt.Add(sceneCandidates[i].relPath);
                }
            }
        }

        private static SkeletonData GetSkeletonData(BgSprEntry entry)
        {
            return entry.skeletonAnimation.Skeleton?.Data
                ?? entry.skeletonAnimation.skeletonDataAsset?.GetSkeletonData(false);
        }

        private static string FindAnimationWithSuffix(SkeletonData skeletonData, string baseName, string suffix)
        {
            if (skeletonData == null || string.IsNullOrEmpty(baseName)) return null;

            var target = baseName + suffix;
            if (skeletonData.FindAnimation(target) != null)
            {
                return target;
            }

            var exactIgnoreCase = FindAnimationExactIgnoreCase(skeletonData, target);
            if (exactIgnoreCase != null)
            {
                return exactIgnoreCase;
            }

            for (var i = 0; i < skeletonData.Animations.Count; i++)
            {
                var anim = skeletonData.Animations.Items[i];
                if (anim != null && anim.Name.StartsWith(target, StringComparison.OrdinalIgnoreCase))
                {
                    return anim.Name;
                }
            }

            return null;
        }

        private static string FindAnimationExactIgnoreCase(SkeletonData skeletonData, string animName)
        {
            if (skeletonData == null || string.IsNullOrEmpty(animName)) return null;
            if (skeletonData.FindAnimation(animName) != null) return animName;

            for (var i = 0; i < skeletonData.Animations.Count; i++)
            {
                var anim = skeletonData.Animations.Items[i];
                if (anim != null && anim.Name.Equals(animName, StringComparison.OrdinalIgnoreCase))
                {
                    return anim.Name;
                }
            }

            return null;
        }

        private static bool IsDigitsOnly(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] < '0' || value[i] > '9') return false;
            }
            return true;
        }

        private static string SelectDefaultSpineBgAnim(SkeletonData skeletonData, string requestedAnim = null)
        {
            if (skeletonData == null) return null;

            if (!string.IsNullOrEmpty(requestedAnim))
            {
                var matchedRequested = FindAnimationExactIgnoreCase(skeletonData, requestedAnim);
                if (!string.IsNullOrEmpty(matchedRequested))
                {
                    return matchedRequested;
                }
            }

            for (var i = 0; i < DefaultSpineBgIdleCandidates.Length; i++)
            {
                var matched = FindAnimationExactIgnoreCase(skeletonData, DefaultSpineBgIdleCandidates[i]);
                if (!string.IsNullOrEmpty(matched))
                {
                    return matched;
                }
            }

            for (var i = 0; i < skeletonData.Animations.Count; i++)
            {
                var anim = skeletonData.Animations.Items[i];
                if (anim == null || string.IsNullOrEmpty(anim.Name)) continue;
                if (anim.Name.Equals("Dummy", StringComparison.OrdinalIgnoreCase)) continue;
                if (anim.Name.StartsWith("DEV", StringComparison.OrdinalIgnoreCase)) continue;
                return anim.Name;
            }

            return skeletonData.Animations.Count > 0 && skeletonData.Animations.Items[0] != null
                ? skeletonData.Animations.Items[0].Name
                : null;
        }

        private static string SelectAnimationName(SkeletonData skeletonData, string requestedAnim)
        {
            if (skeletonData == null) return null;

            if (!string.IsNullOrEmpty(requestedAnim) && skeletonData.FindAnimation(requestedAnim) != null)
            {
                return requestedAnim;
            }

            foreach (var candidate in DefaultIdleCandidates)
            {
                if (skeletonData.FindAnimation(candidate) != null)
                {
                    return candidate;
                }
            }

            return skeletonData.Animations.Count > 0 ? skeletonData.Animations.Items[0].Name : null;
        }

        private static string SelectSceneIntroAnimationName(SkeletonData skeletonData)
        {
            if (skeletonData == null) return null;
            if (skeletonData.FindAnimation("Start_Idle_01") != null)
            {
                return "Start_Idle_01";
            }
            return skeletonData.Animations.Count > 0 ? skeletonData.Animations.Items[0].Name : null;
        }

        private static string ToLocalFilePath(string path)
        {
            return SafePathResolver.StripFileUriPrefix(path);
        }

        private static string BuildPath(string basePath, string relPath)
        {
            if (string.IsNullOrEmpty(basePath)) return relPath;

            if (basePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                basePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                basePath.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                var cleanBase = basePath.Replace('\\', '/').TrimEnd('/');
                var cleanRel = relPath.Replace('\\', '/').TrimStart('/');
                return $"{cleanBase}/{cleanRel}";
            }

            var normalizedRel = relPath.Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar)
                .TrimStart(Path.DirectorySeparatorChar);
            return Path.Combine(basePath, normalizedRel);
        }

        private static bool TryParseFloat(string s, out float value)
        {
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}
