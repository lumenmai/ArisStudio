using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Spine;
using Spine.Unity;
using UnityEngine;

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
    }

    [Serializable]
    public class L2dSfxClipData
    {
        public string clip;     // e.g. "SE_Phone_01"
        public float start;
        public float volume = 1f;
        public float pitch = 1f;
    }

    public class BgSprFactory : MonoBehaviour
    {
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

        private sealed class BgSprEntry
        {
            public GameObject gameObject;
            public SkeletonAnimation skeletonAnimation;
            public GameObject introSceneGo;
            public SkeletonAnimation introSceneAnimation;
            public string introSceneAnim;
            public Vector3 baseLocalPosition;
            public Vector3 baseLocalScale;
            public bool autoFrame;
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
        }

        private readonly Dictionary<string, BgSprEntry> bgSprList = new Dictionary<string, BgSprEntry>();
        private readonly Dictionary<string, string> bgmMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private string activeL2dId;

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
            l2dDataPath = BuildPath(rootPath, "L2D");
            spineBgDataPath = BuildPath(l2dDataPath, "SpineBG");
            sprDataPath = BuildPath(rootPath, "Spr");
            LoadBgmMap();
        }

        public void Initialize()
        {
            sessionVersion++;
            autoBgmEnabled = true;
            autoVoiceEnabled = true;
            activeL2dId = null;
            StopAllCoroutines();

            foreach (var kv in bgSprList)
            {
                if (kv.Value != null)
                {
                    kv.Value.animVersion++;
                    kv.Value.allowSpineVoiceEvents = false;
                    kv.Value.activeVoicePartFilter = null;
                    kv.Value.timelinePlaying = false;
                    if (kv.Value.gameObject != null)
                    {
                        Destroy(kv.Value.gameObject);
                    }
                    if (kv.Value.introSceneGo != null)
                    {
                        Destroy(kv.Value.introSceneGo);
                    }
                }
            }

            bgSprList.Clear();
            SetBgTransformOffset(Vector2.zero, 1f);
            SyncBackdropVisibility();
        }

        public bool HasLoadedBgSpr(string id)
        {
            return !string.IsNullOrEmpty(id) && bgSprList.TryGetValue(id, out var entry) && entry != null && entry.gameObject != null;
        }

        public void HideAllForHotPreview()
        {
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
                StopPatMotion(entry);
                StopEntryCoroutines(entry);

                if (entry.gameObject != null)
                {
                    entry.gameObject.transform.localPosition = entry.baseLocalPosition;
                    entry.gameObject.transform.localScale = entry.baseLocalScale;
                    entry.gameObject.SetActive(false);
                }

                if (entry.introSceneGo != null)
                {
                    entry.introSceneGo.transform.localPosition = entry.baseLocalPosition + new Vector3(0f, 0f, -0.1f);
                    entry.introSceneGo.transform.localScale = entry.baseLocalScale;
                    entry.introSceneGo.SetActive(false);
                }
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
            bgTransformScaleMul = Mathf.Max(0.01f, scaleMul);
            ApplyBgTransformToPivot();
        }

        private void ApplyBgTransformToPivot()
        {
            if (bgSprTransformPivot == null) return;
            bgSprTransformPivot.transform.localPosition = new Vector3(bgTransformOffset.x, bgTransformOffset.y, 0f);
            bgSprTransformPivot.transform.localScale = new Vector3(bgTransformScaleMul, bgTransformScaleMul, 1f);
        }

        public void LoadBgSpr(string id, string name, float scale = 0f, string anim = null, string boundBgm = null)
        {
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name)) return;
            StartCoroutine(LoadAndCreateBgSprCoroutine(id, name, scale, anim, boundBgm, sessionVersion));
        }

        public void LoadSpineBg(string id, string name, float scale = 0f, string anim = null)
        {
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name)) return;
            StartCoroutine(LoadAndCreateSpineBgCoroutine(id, name, scale, anim, sessionVersion));
        }

        private static void GetLiveCameraViewSize(out float viewW, out float viewH)
        {
            var cam = Camera.main;
            var aspect = cam != null && cam.aspect > 0.001f
                ? cam.aspect
                : (Screen.height > 0 ? (float)Screen.width / Screen.height : 16f / 9f);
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

        private static void ApplyAutoFrameLayout(BgSprEntry entry, float viewW, float viewH)
        {
            if (entry == null) return;

            if (entry.autoFrame && entry.boundsSize.x > 0.001f && entry.boundsSize.y > 0.001f)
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
                if (entry.gameObject != null)
                {
                    entry.gameObject.transform.localPosition = targetPos;
                }
                if (entry.introSceneGo != null)
                {
                    entry.introSceneGo.transform.localPosition = targetPos + new Vector3(0f, 0f, -0.1f);
                }
            }

            if (entry.scaleCoroutine == null)
            {
                var targetScale = entry.baseLocalScale * entry.userScale;
                if (entry.gameObject != null)
                {
                    entry.gameObject.transform.localScale = targetScale;
                }
                if (entry.introSceneGo != null)
                {
                    entry.introSceneGo.transform.localScale = targetScale;
                }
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
                    (entry.introSceneGo != null && entry.introSceneGo.activeSelf) ||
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
            var cam = Camera.main;
            var camAspect = cam != null && cam.aspect > 0.001f
                ? cam.aspect
                : (Screen.height > 0 ? (float)Screen.width / Screen.height : 16f / 9f);
            var fitOrtho = Spr.OfficialScenarioSpace.ComputeFitOrthoSize(camAspect);
            var w = Screen.width;
            var h = Screen.height;

            if (w != lastViewportWidth ||
                h != lastViewportHeight ||
                Mathf.Abs(camAspect - lastCamAspect) > 0.0001f ||
                Mathf.Abs(fitOrtho - lastCamOrthoSize) > 0.0001f)
            {
                lastViewportWidth = w;
                lastViewportHeight = h;
                lastCamAspect = camAspect;
                lastCamOrthoSize = fitOrtho;
                RefreshAllEntriesForViewport();
                UpdateBackdropScale();
            }
        }

        private void Update()
        {
            CheckViewportChange();
            SyncBackdropVisibility();

            if (bgSprList.Count == 0) return;

            var dt = Time.deltaTime;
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

        private IEnumerator LoadAndCreateBgSprCoroutine(string id, string name, float requestedScale, string requestedAnim, string boundBgm, int loadVersion)
        {
            if (sprFactory == null)
            {
                debugConsole?.PrintLog("<color=red>BgSprFactory missing SprFactory reference</color>");
                yield break;
            }

            var autoFrame = requestedScale <= 0f;
            var loadScale = autoFrame ? AutoFrameRefScale : requestedScale;
            var skeletonName = Path.GetFileName(name);
            var bgMaterial = GetBgSprMaterial();

            SkeletonDataAsset skeletonDataAsset = null;
            var resolvedPath = ResolveAssetPath(name);

            yield return Spr.SprFactory.LoadRuntimeSkeletonDataAsset(
                resolvedPath,
                skeletonName,
                bgMaterial,
                loadScale,
                asset => skeletonDataAsset = asset,
                IsHttpUrl(l2dDataPath) ? null : debugConsole);

            if (skeletonDataAsset == null && IsHttpUrl(l2dDataPath))
            {
                var fallbackPath = BuildPath(sprDataPath, name);
                yield return Spr.SprFactory.LoadRuntimeSkeletonDataAsset(
                    fallbackPath,
                    skeletonName,
                    bgMaterial,
                    loadScale,
                    asset => skeletonDataAsset = asset,
                    debugConsole);
            }

            if (loadVersion != sessionVersion || skeletonDataAsset == null) yield break;

            var assetStem = Path.GetFileNameWithoutExtension(skeletonName);
            var assetKey = string.IsNullOrEmpty(assetStem) ? skeletonName : assetStem;

            SkeletonDataAsset sceneSkeletonDataAsset = null;
            if (assetKey.EndsWith("_home", StringComparison.OrdinalIgnoreCase) && !IsHttpUrl(resolvedPath))
            {
                var scenePath = ResolveSiblingScenePath(resolvedPath);
                if (!string.IsNullOrEmpty(scenePath))
                {
                    yield return Spr.SprFactory.LoadRuntimeSkeletonDataAsset(
                        scenePath,
                        Path.GetFileName(scenePath),
                        bgMaterial,
                        loadScale,
                        asset => sceneSkeletonDataAsset = asset,
                        debugConsole);

                    if (loadVersion != sessionVersion) yield break;
                }
            }

            EnsureBgSprBase();

            if (bgSprList.TryGetValue(id, out var existing) && existing != null)
            {
                existing.animVersion++;
                StopEntryCoroutines(existing);
                if (existing.gameObject != null)
                {
                    Destroy(existing.gameObject);
                }
                if (existing.introSceneGo != null)
                {
                    Destroy(existing.introSceneGo);
                }
                bgSprList.Remove(id);
            }

            var go = new GameObject(id);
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
                baseLocalPosition = go.transform.localPosition,
                baseLocalScale = go.transform.localScale,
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
                timelineData = LoadTimelineForEntry(resolvedPath, assetKey, id)
            };

            if (skeletonAnimation.AnimationState != null)
            {
                skeletonAnimation.AnimationState.Event += (trackEntry, e) => OnSpineEvent(entry, trackEntry, e);
            }

            if (sceneSkeletonDataAsset != null)
            {
                var sceneGo = new GameObject(id + "_scene");
                sceneGo.transform.SetParent((bgSprTransformPivot != null ? bgSprTransformPivot : bgSprBase).transform, false);
                sceneGo.transform.localPosition = entry.baseLocalPosition;
                sceneGo.transform.localScale = entry.baseLocalScale;

                var sceneAnimComp = SkeletonAnimation.AddToGameObject(sceneGo, sceneSkeletonDataAsset);
                sceneAnimComp.Initialize(false);
                if (sceneAnimComp.AnimationState?.Data != null)
                {
                    sceneAnimComp.AnimationState.Data.DefaultMix = 0.2f;
                }
                sceneAnimComp.Skeleton.SetSlotsToSetupPose();

                var sceneSkeletonData = sceneAnimComp.Skeleton?.Data ?? sceneSkeletonDataAsset.GetSkeletonData(false);
                var introSceneAnim = SelectSceneIntroAnimationName(sceneSkeletonData);
                if (!string.IsNullOrEmpty(introSceneAnim))
                {
                    sceneAnimComp.AnimationState.SetAnimation(0, introSceneAnim, false);
                }
                sceneAnimComp.Update(0f);
                sceneAnimComp.LateUpdate();

                if (sceneAnimComp.AnimationState != null)
                {
                    sceneAnimComp.AnimationState.Event += (trackEntry, e) => OnSpineEvent(entry, trackEntry, e);
                }

                var sceneMeshRenderer = sceneGo.GetComponent<MeshRenderer>();
                if (sceneMeshRenderer != null)
                {
                    sceneMeshRenderer.sortingOrder = 0;
                }

                sceneGo.SetActive(false);
                entry.introSceneGo = sceneGo;
                entry.introSceneAnimation = sceneAnimComp;
                entry.introSceneAnim = introSceneAnim;
            }

            bgSprList[id] = entry;
            go.SetActive(false);

            debugConsole?.PrintLog($"Load BgSpr: <color=lime>{id}</color>");
        }

        private IEnumerator LoadAndCreateSpineBgCoroutine(string id, string name, float requestedScale, string requestedAnim, int loadVersion)
        {
            if (sprFactory == null)
            {
                debugConsole?.PrintLog("<color=red>BgSprFactory missing SprFactory reference</color>");
                yield break;
            }

            var autoFrame = requestedScale <= 0f;
            var loadScale = autoFrame ? AutoFrameRefScale : requestedScale;
            var skeletonName = Path.GetFileName(name);
            var bgMaterial = GetBgSprMaterial();

            SkeletonDataAsset skeletonDataAsset = null;
            var resolvedPath = ResolveSpineBgAssetPath(name);

            yield return Spr.SprFactory.LoadRuntimeSkeletonDataAsset(
                resolvedPath,
                skeletonName,
                bgMaterial,
                loadScale,
                asset => skeletonDataAsset = asset,
                IsHttpUrl(spineBgDataPath) ? null : debugConsole);

            if (skeletonDataAsset == null && IsHttpUrl(spineBgDataPath))
            {
                var l2dFallbackPath = ResolveAssetPath(name);
                yield return Spr.SprFactory.LoadRuntimeSkeletonDataAsset(
                    l2dFallbackPath,
                    skeletonName,
                    bgMaterial,
                    loadScale,
                    asset => skeletonDataAsset = asset,
                    IsHttpUrl(l2dDataPath) ? null : debugConsole);

                if (skeletonDataAsset == null && IsHttpUrl(l2dDataPath))
                {
                    var sprFallbackPath = BuildPath(sprDataPath, name);
                    yield return Spr.SprFactory.LoadRuntimeSkeletonDataAsset(
                        sprFallbackPath,
                        skeletonName,
                        bgMaterial,
                        loadScale,
                        asset => skeletonDataAsset = asset,
                        debugConsole);
                }
            }

            if (loadVersion != sessionVersion || skeletonDataAsset == null) yield break;

            var assetStem = Path.GetFileNameWithoutExtension(skeletonName);
            var assetKey = string.IsNullOrEmpty(assetStem) ? skeletonName : assetStem;

            EnsureBgSprBase();

            if (bgSprList.TryGetValue(id, out var existing) && existing != null)
            {
                existing.animVersion++;
                existing.allowSpineVoiceEvents = false;
                existing.activeVoicePartFilter = null;
                StopEntryCoroutines(existing);
                if (existing.gameObject != null)
                {
                    Destroy(existing.gameObject);
                }
                if (existing.introSceneGo != null)
                {
                    Destroy(existing.introSceneGo);
                }
                bgSprList.Remove(id);
            }

            var go = new GameObject(id);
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
            var defaultIdleAnim = SelectDefaultSpineBgAnim(skeletonData, requestedAnim);
            var entryAnim = FindAnimationExactIgnoreCase(skeletonData, "Start_Idle_01")
                ?? FindAnimationExactIgnoreCase(skeletonData, "Start01_Idle_01");
            if (!string.IsNullOrEmpty(defaultIdleAnim))
            {
                skeletonAnimation.AnimationState.SetAnimation(0, defaultIdleAnim, true);
            }

            skeletonAnimation.Update(0f);
            skeletonAnimation.LateUpdate();

            var meshRenderer = go.GetComponent<MeshRenderer>();
            if (meshRenderer != null)
            {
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
                baseLocalPosition = go.transform.localPosition,
                baseLocalScale = go.transform.localScale,
                autoFrame = autoFrame,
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
                timelineData = null,
                allowSpineVoiceEvents = false
            };

            bgSprList[id] = entry;
            go.SetActive(false);

            debugConsole?.PrintLog($"Load SpineBG: <color=lime>{id}</color>");
        }

        public void SpineBgCommand(string command)
        {
            if (string.IsNullOrEmpty(command)) return;
            var tokens = command.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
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
            var hadActiveL2d = false;
            foreach (var kv in bgSprList)
            {
                var entry = kv.Value;
                if (entry == null) continue;

                var wasActive = (entry.gameObject != null && entry.gameObject.activeSelf) ||
                                (entry.introSceneGo != null && entry.introSceneGo.activeSelf) ||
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
                if (entry.introSceneGo != null)
                {
                    entry.introSceneGo.SetActive(false);
                }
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

            HideActiveSpineBgsExcept(id);

            StopEntryCoroutines(entry);
            entry.animVersion++;
            entry.allowSpineVoiceEvents = false;
            entry.activeVoicePartFilter = null;
            entry.timelinePlaying = false;
            if (entry.introSceneGo != null)
            {
                entry.introSceneGo.SetActive(false);
            }

            entry.userOffset = Vector2.zero;
            entry.userScale = 1f;
            GetLiveCameraViewSize(out var viewW, out var viewH);
            ApplyAutoFrameLayout(entry, viewW, viewH);

            var skeletonData = GetSkeletonData(entry);
            var state = entry.skeletonAnimation != null ? entry.skeletonAnimation.AnimationState : null;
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
                        state.AddAnimation(0, entry.defaultIdleAnim, true, 0f);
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

            HideActiveSpineBgsExcept(id);

            var wasActive = entry.gameObject.activeSelf;
            StopEntryCoroutines(entry);
            entry.animVersion++;
            entry.allowSpineVoiceEvents = false;
            entry.activeVoicePartFilter = null;
            entry.timelinePlaying = false;
            if (entry.introSceneGo != null)
            {
                entry.introSceneGo.SetActive(false);
            }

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
                || (entry.introSceneGo != null && entry.introSceneGo.activeSelf)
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
                    if (kv.Value.introSceneGo != null)
                    {
                        kv.Value.introSceneGo.SetActive(false);
                    }
                }
            }

            StopEntryCoroutines(entry);
            entry.animVersion++;
            entry.allowSpineVoiceEvents = false;
            entry.activeVoicePartFilter = null;
            entry.timelinePlaying = false;
            if (entry.introSceneGo != null)
            {
                entry.introSceneGo.SetActive(false);
            }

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
                if (entry.introSceneGo != null)
                {
                    entry.introSceneGo.transform.localPosition = entry.gameObject.transform.localPosition + new Vector3(0f, 0f, -0.1f);
                    entry.introSceneGo.transform.localScale = entry.gameObject.transform.localScale;
                    entry.introSceneGo.SetActive(false);
                }
                entry.gameObject.SetActive(false);
                SyncBackdropVisibility();
                soundFactory?.StopL2dVoice();
                entry.introCoroutine = StartCoroutine(
                    PlayTimelineCoroutine(entry, entry.animVersion, hideUi, skipVoice, inlineVoices, forceVoice));
                return;
            }

            if (hasIntroScene)
            {
                entry.introSceneGo.transform.localPosition = entry.gameObject.transform.localPosition + new Vector3(0f, 0f, -0.1f);
                entry.introSceneGo.transform.localScale = entry.gameObject.transform.localScale;
                entry.gameObject.SetActive(false);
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
            entry.gameObject.SetActive(true);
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
            if (!TryGetEntry(tokens[2], out var entry)) return;

            if (!entry.isSpineBg)
            {
                activeL2dId = tokens[2];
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
                if (entry.introSceneGo != null)
                {
                    entry.introSceneGo.transform.localPosition = entry.gameObject.transform.localPosition + new Vector3(0f, 0f, -0.1f);
                    entry.introSceneGo.transform.localScale = entry.gameObject.transform.localScale;
                    entry.introSceneGo.SetActive(false);
                }
                entry.gameObject.SetActive(false);
                SyncBackdropVisibility();
                soundFactory?.StopL2dVoice();
                entry.introCoroutine = StartCoroutine(
                    PlayTimelineCoroutine(entry, entry.animVersion, hideUi, skipVoice, inlineVoices, forceVoice));
                return;
            }

            if (entry.introSceneGo != null && !string.IsNullOrEmpty(entry.introSceneAnim))
            {
                entry.introSceneGo.transform.localPosition = entry.gameObject.transform.localPosition + new Vector3(0f, 0f, -0.1f);
                entry.introSceneGo.transform.localScale = entry.gameObject.transform.localScale;
                entry.gameObject.SetActive(false);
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

            if (entry.gameObject != null && !entry.gameObject.activeSelf)
            {
                entry.gameObject.SetActive(true);
            }
            SyncBackdropVisibility();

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

            if (entry.introSceneGo != null)
            {
                entry.introSceneGo.SetActive(false);
            }

            if (entry.gameObject != null)
            {
                entry.gameObject.SetActive(true);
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
            }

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
                if (entry.introSceneGo != null)
                {
                    entry.introSceneGo.SetActive(false);
                }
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
                var overlayTrack = state.SetAnimation(1, targetAnim, true);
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
            var idleEntry = state.SetAnimation(0, entry.defaultIdleAnim, true);
            if (idleEntry != null)
            {
                idleEntry.MixDuration = TalkToIdleMixDuration;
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

            for (var t = 1; t <= 4; t++)
            {
                state.SetEmptyAnimation(t, t == 1 ? TalkToIdleMixDuration : 0.2f);
            }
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
                        evState.SetAnimation(1, faceAnim, false);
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
                        var bodyTrack = state.SetAnimation(1, bodyAnim, loop);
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
                        var faceTrack = state.SetAnimation(2, faceAnim, false);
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
                    var exactTrack = state.SetAnimation(1, exactAnim, loop);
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
                    state.SetAnimation(1, faceAnim, loop);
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
            if (dur <= 0f)
            {
                entry.gameObject.transform.localPosition = targetPos;
                if (entry.introSceneGo != null)
                {
                    entry.introSceneGo.transform.localPosition = targetPos + new Vector3(0f, 0f, -0.1f);
                }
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
            if (dur <= 0f)
            {
                entry.gameObject.transform.localScale = targetScale;
                if (entry.introSceneGo != null)
                {
                    entry.introSceneGo.transform.localScale = targetScale;
                }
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
                    entry.gameObject.transform.localPosition = entry.baseLocalPosition;
                    entry.gameObject.transform.localScale = entry.baseLocalScale;
                    entry.gameObject.SetActive(false);
                }
                if (entry.introSceneGo != null)
                {
                    entry.introSceneGo.transform.localPosition = entry.baseLocalPosition + new Vector3(0f, 0f, -0.1f);
                    entry.introSceneGo.transform.localScale = entry.baseLocalScale;
                    entry.introSceneGo.SetActive(false);
                }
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

        private List<string> ResolveAutoVoiceSequence(BgSprEntry entry, int slotIndex, int? partNumber = null)
        {
            if (soundFactory == null || entry == null || string.IsNullOrEmpty(entry.assetKey) || slotIndex < 0)
            {
                return null;
            }

            var rawVoicePath = soundFactory.VoiceDataPath;
            if (string.IsNullOrEmpty(rawVoicePath) || IsHttpUrl(rawVoicePath))
            {
                return null;
            }

            var voiceRoot = ToLocalFilePath(rawVoicePath);
            if (string.IsNullOrEmpty(voiceRoot) || !Directory.Exists(voiceRoot))
            {
                return null;
            }

            var charStem = entry.assetKey;
            if (charStem.EndsWith("_home", StringComparison.OrdinalIgnoreCase) && charStem.Length > 5)
            {
                charStem = charStem.Substring(0, charStem.Length - 5);
            }

            var vocJpDir = FindSubdirectoryIgnoreCase(voiceRoot, "VOC_JP");
            string[] candidateDirs =
            {
                FindSubdirectoryIgnoreCase(voiceRoot, $"JP_{charStem}"),
                FindSubdirectoryIgnoreCase(voiceRoot, charStem),
                FindSubdirectoryIgnoreCase(vocJpDir, $"JP_{charStem}"),
                voiceRoot
            };

            var targetPrefix = $"{charStem}_MemorialLobby_{slotIndex.ToString(CultureInfo.InvariantCulture)}";
            for (var d = 0; d < candidateDirs.Length; d++)
            {
                var dir = candidateDirs[d];
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;

                var files = Directory.GetFiles(dir);
                string singleFile = null;
                var singleRank = int.MaxValue;
                var multiParts = new SortedDictionary<int, string>();
                var multiPartRanks = new Dictionary<int, int>();

                for (var f = 0; f < files.Length; f++)
                {
                    var filePath = files[f];
                    var extRank = GetAudioExtensionRank(Path.GetExtension(filePath));
                    if (extRank < 0) continue;

                    var fileStem = Path.GetFileNameWithoutExtension(filePath);
                    if (string.Equals(fileStem, targetPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        if (extRank < singleRank)
                        {
                            singleRank = extRank;
                            singleFile = filePath;
                        }
                        continue;
                    }

                    if (fileStem.Length > targetPrefix.Length + 1 &&
                        fileStem.StartsWith(targetPrefix + "_", StringComparison.OrdinalIgnoreCase))
                    {
                        var partStr = fileStem.Substring(targetPrefix.Length + 1);
                        if (IsDigitsOnly(partStr) &&
                            int.TryParse(partStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var partNum) &&
                            partNum > 0)
                        {
                            if (!multiPartRanks.TryGetValue(partNum, out var prevRank) || extRank < prevRank)
                            {
                                multiPartRanks[partNum] = extRank;
                                multiParts[partNum] = filePath;
                            }
                        }
                    }
                }

                if (partNumber.HasValue)
                {
                    if (multiParts.Count > 0)
                    {
                        if (multiParts.TryGetValue(partNumber.Value, out var exactPartPath))
                        {
                            return new List<string> { MakeRelativeUnixPath(voiceRoot, exactPartPath) };
                        }
                        debugConsole?.PrintLog($"<color=yellow>L2D voice part={partNumber.Value} not found for slot {slotIndex}</color>");
                        return null;
                    }

                    if (!string.IsNullOrEmpty(singleFile))
                    {
                        if (partNumber.Value == 1)
                        {
                            return new List<string> { MakeRelativeUnixPath(voiceRoot, singleFile) };
                        }
                        debugConsole?.PrintLog($"<color=yellow>L2D voice part={partNumber.Value} not found for slot {slotIndex}</color>");
                        return null;
                    }

                    continue;
                }

                if (multiParts.Count > 0)
                {
                    var result = new List<string>(multiParts.Count);
                    foreach (var kv in multiParts)
                    {
                        result.Add(MakeRelativeUnixPath(voiceRoot, kv.Value));
                    }
                    return result;
                }

                if (!string.IsNullOrEmpty(singleFile))
                {
                    return new List<string> { MakeRelativeUnixPath(voiceRoot, singleFile) };
                }
            }

            return null;
        }

        private static string FindSubdirectoryIgnoreCase(string parentDir, string targetName)
        {
            if (string.IsNullOrEmpty(parentDir) || string.IsNullOrEmpty(targetName) || !Directory.Exists(parentDir))
            {
                return null;
            }

            var dirs = Directory.GetDirectories(parentDir);
            for (var i = 0; i < dirs.Length; i++)
            {
                if (string.Equals(Path.GetFileName(dirs[i]), targetName, StringComparison.OrdinalIgnoreCase))
                {
                    return dirs[i];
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
            if (string.IsNullOrEmpty(l2dDataPath) || IsHttpUrl(l2dDataPath)) return;

            var mapPath = Path.Combine(ToLocalFilePath(l2dDataPath), "l2d_bgm_map.json");
            if (!File.Exists(mapPath)) return;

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
                     (kv.Value.introSceneGo != null && kv.Value.introSceneGo.activeSelf)))
                {
                    return true;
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
                elapsed += Time.deltaTime;
            }

            if (entry.animVersion != myVersion)
            {
                if (entry.introSceneGo != null)
                {
                    entry.introSceneGo.SetActive(false);
                }
                yield break;
            }

            entry.introCoroutine = null;
            if (entry.introSceneGo != null)
            {
                entry.introSceneGo.SetActive(false);
            }
            if (entry.gameObject != null)
            {
                entry.gameObject.SetActive(true);
            }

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
                yield break;
            }

            entry.timelinePlaying = true;
            entry.timelineHideUiPermanent = hideUi;

            var spineClips = tl.spineClips ?? new List<L2dSpineClipData>();
            var sfxClips = tl.sfxClips ?? new List<L2dSfxClipData>();

            var spineStarted = new bool[spineClips.Count];
            var spineEnded = new bool[spineClips.Count];
            var sfxFired = new bool[sfxClips.Count];
            var uiHideFired = tl.uiHideAt < 0f;
            var uiShowFired = tl.uiShowAt < 0f;
            var sceneInitialized = false;
            var homeInitialized = false;
            var homeVoiceDispatched = false;

            var maxNonLoopSpineEnd = 0f;
            var maxLoopSpineStart = 0f;
            var lastHomeClipIndex = -1;
            for (var i = 0; i < spineClips.Count; i++)
            {
                var c = spineClips[i];
                if (c == null) continue;
                var isScene = string.Equals(c.target, "scene", StringComparison.OrdinalIgnoreCase);
                if (!isScene)
                {
                    lastHomeClipIndex = i;
                }
                if (c.loop)
                {
                    if (c.start > maxLoopSpineStart) maxLoopSpineStart = c.start;
                }
                else
                {
                    var end = c.start + Mathf.Max(0f, c.duration);
                    if (end > maxNonLoopSpineEnd) maxNonLoopSpineEnd = end;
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
                    var isScene = string.Equals(clip.target, "scene", StringComparison.OrdinalIgnoreCase);

                    if (!spineStarted[i] && t >= clip.start)
                    {
                        spineStarted[i] = true;
                        if (isScene)
                        {
                            if (entry.introSceneGo != null && entry.introSceneAnimation != null)
                            {
                                entry.introSceneGo.transform.localPosition = entry.gameObject.transform.localPosition + new Vector3(0f, 0f, -0.1f);
                                entry.introSceneGo.transform.localScale = entry.gameObject.transform.localScale;
                                entry.introSceneGo.SetActive(true);
                                var sceneState = entry.introSceneAnimation.AnimationState;
                                if (!sceneInitialized)
                                {
                                    sceneInitialized = true;
                                    sceneState.ClearTracks();
                                    entry.introSceneAnimation.Skeleton.SetToSetupPose();
                                }
                                var sceneData = entry.introSceneAnimation.Skeleton?.Data ?? entry.introSceneAnimation.skeletonDataAsset?.GetSkeletonData(false);
                                var animName = FindAnimationExactIgnoreCase(sceneData, clip.anim) ?? entry.introSceneAnim;
                                if (!string.IsNullOrEmpty(animName))
                                {
                                    sceneState.SetAnimation(0, animName, clip.loop);
                                }
                                entry.introSceneAnimation.Update(0f);
                                entry.introSceneAnimation.LateUpdate();
                            }
                        }
                        else
                        {
                            if (entry.gameObject != null && entry.skeletonAnimation != null)
                            {
                                entry.gameObject.SetActive(true);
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
                                    homeState.SetAnimation(0, animName, clip.loop);
                                    if (!clip.loop && i == lastHomeClipIndex && !string.IsNullOrEmpty(entry.defaultIdleAnim))
                                    {
                                        homeState.AddAnimation(0, entry.defaultIdleAnim, true, 0f);
                                    }
                                }
                                entry.skeletonAnimation.Update(0f);
                                entry.skeletonAnimation.LateUpdate();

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

                    if (spineStarted[i] && !spineEnded[i] && !clip.loop && isScene && clip.duration > 0f && t >= clip.start + clip.duration)
                    {
                        spineEnded[i] = true;
                        if (entry.introSceneGo != null)
                        {
                            entry.introSceneGo.SetActive(false);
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
                            soundFactory?.PlayL2dSfx(sfx.clip, sfx.volume, sfx.pitch);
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
                t += Time.deltaTime;
            }

            if (entry.animVersion != myVersion)
            {
                entry.timelinePlaying = false;
                if (entry.introSceneGo != null)
                {
                    entry.introSceneGo.SetActive(false);
                }
                yield break;
            }

            entry.timelinePlaying = false;
            entry.introCoroutine = null;

            if (entry.introSceneGo != null)
            {
                entry.introSceneGo.SetActive(false);
            }

            if (entry.gameObject != null)
            {
                entry.gameObject.SetActive(true);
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
                        }
                    }
                }
            }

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
                    var now = Time.unscaledTime;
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
            if (string.IsNullOrEmpty(rawVoicePath) || IsHttpUrl(rawVoicePath))
            {
                return null;
            }

            var voiceRoot = ToLocalFilePath(rawVoicePath);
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

            var vocJpDir = FindSubdirectoryIgnoreCase(voiceRoot, "VOC_JP");
            var candidateDirs = new List<string>(4);
            if (!string.IsNullOrEmpty(charStem))
            {
                candidateDirs.Add(FindSubdirectoryIgnoreCase(voiceRoot, $"JP_{charStem}"));
                candidateDirs.Add(FindSubdirectoryIgnoreCase(voiceRoot, charStem));
                candidateDirs.Add(FindSubdirectoryIgnoreCase(vocJpDir, $"JP_{charStem}"));
            }
            candidateDirs.Add(voiceRoot);

            for (var s = 0; s < candidateStems.Count; s++)
            {
                var targetStem = candidateStems[s];
                for (var d = 0; d < candidateDirs.Count; d++)
                {
                    var dir = candidateDirs[d];
                    if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;

                    var files = Directory.GetFiles(dir);
                    string bestFile = null;
                    var bestRank = int.MaxValue;
                    for (var f = 0; f < files.Length; f++)
                    {
                        var filePath = files[f];
                        var extRank = GetAudioExtensionRank(Path.GetExtension(filePath));
                        if (extRank < 0) continue;

                        var fileStem = Path.GetFileNameWithoutExtension(filePath);
                        if (string.Equals(fileStem, targetStem, StringComparison.OrdinalIgnoreCase) && extRank < bestRank)
                        {
                            bestRank = extRank;
                            bestFile = filePath;
                        }
                    }

                    if (!string.IsNullOrEmpty(bestFile))
                    {
                        return MakeRelativeUnixPath(voiceRoot, bestFile);
                    }
                }
            }

            return null;
        }

        private L2dTimelineData LoadTimelineForEntry(string resolvedPath, string assetKey, string id)
        {
            if (string.IsNullOrEmpty(resolvedPath) || IsHttpUrl(resolvedPath))
            {
                return null;
            }

            var localBase = ToLocalFilePath(resolvedPath);
            var candidates = new List<string>(2) { localBase + "_timeline.json" };
            if (localBase.EndsWith("_home", StringComparison.OrdinalIgnoreCase) && localBase.Length > 5)
            {
                candidates.Add(localBase.Substring(0, localBase.Length - 5) + "_timeline.json");
            }

            string foundPath = null;
            for (var i = 0; i < candidates.Count; i++)
            {
                if (File.Exists(candidates[i]))
                {
                    foundPath = candidates[i];
                    break;
                }
            }

            if (string.IsNullOrEmpty(foundPath))
            {
                var dir = Path.GetDirectoryName(localBase);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    var files = Directory.GetFiles(dir, "*_timeline.json");
                    for (var i = 0; i < candidates.Count && string.IsNullOrEmpty(foundPath); i++)
                    {
                        var targetFile = Path.GetFileName(candidates[i]);
                        for (var f = 0; f < files.Length; f++)
                        {
                            if (string.Equals(Path.GetFileName(files[f]), targetFile, StringComparison.OrdinalIgnoreCase))
                            {
                                foundPath = files[f];
                                break;
                            }
                        }
                    }
                }
            }

            if (string.IsNullOrEmpty(foundPath)) return null;

            try
            {
                var json = File.ReadAllText(foundPath, Encoding.UTF8);
                if (string.IsNullOrEmpty(json)) return null;
                var data = JsonUtility.FromJson<L2dTimelineData>(json);
                if (data != null)
                {
                    debugConsole?.PrintLog($"Loaded L2D Timeline: <color=lime>{id}</color> ({data.duration:F2}s)");
                }
                return data;
            }
            catch (Exception ex)
            {
                debugConsole?.PrintLog($"<color=yellow>Failed to load L2D Timeline ({foundPath}): {ex.Message}</color>");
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
            state.SetEmptyAnimation(1, TalkToIdleMixDuration);
            state.SetEmptyAnimation(2, PatOverlayMixDuration);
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
            if (entry.introSceneGo != null)
            {
                entry.introSceneGo.SetActive(false);
            }
            if (activateMain && entry.gameObject != null && !entry.gameObject.activeSelf)
            {
                entry.gameObject.SetActive(true);
            }
        }

        private IEnumerator MoveEntryCoroutine(BgSprEntry entry, Vector3 targetPos, float duration)
        {
            var tr = entry.gameObject.transform;
            var startPos = tr.localPosition;
            var elapsed = 0f;

            while (elapsed < duration)
            {
                if (tr == null) yield break;
                elapsed += Time.deltaTime;
                var t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
                tr.localPosition = Vector3.LerpUnclamped(startPos, targetPos, t);
                if (entry.introSceneGo != null && entry.introSceneGo.activeSelf)
                {
                    entry.introSceneGo.transform.localPosition = tr.localPosition + new Vector3(0f, 0f, -0.1f);
                }
                yield return null;
            }

            if (tr != null)
            {
                tr.localPosition = targetPos;
                if (entry.introSceneGo != null && entry.introSceneGo.activeSelf)
                {
                    entry.introSceneGo.transform.localPosition = targetPos + new Vector3(0f, 0f, -0.1f);
                }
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
                elapsed += Time.deltaTime;
                var t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
                tr.localScale = Vector3.LerpUnclamped(startScale, targetScale, t);
                if (entry.introSceneGo != null && entry.introSceneGo.activeSelf)
                {
                    entry.introSceneGo.transform.localScale = tr.localScale;
                }
                yield return null;
            }

            if (tr != null)
            {
                tr.localScale = targetScale;
                if (entry.introSceneGo != null && entry.introSceneGo.activeSelf)
                {
                    entry.introSceneGo.transform.localScale = targetScale;
                }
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

        private string ResolveSpineBgAssetPath(string name)
        {
            if (!string.IsNullOrEmpty(spineBgDataPath))
            {
                var spineBgCandidate = BuildPath(spineBgDataPath, name);
                if (IsHttpUrl(spineBgDataPath)) return spineBgCandidate;

                if (File.Exists(ToLocalFilePath(spineBgCandidate) + ".skel"))
                {
                    return spineBgCandidate;
                }

                if (!name.Contains("/") && !name.Contains("\\"))
                {
                    var spineBgNested = BuildPath(spineBgDataPath, $"{name}/{name}");
                    if (File.Exists(ToLocalFilePath(spineBgNested) + ".skel"))
                    {
                        return spineBgNested;
                    }
                }
            }

            return ResolveAssetPath(name);
        }

        private string ResolveAssetPath(string name)
        {
            var l2dCandidate = BuildPath(l2dDataPath, name);
            if (IsHttpUrl(l2dDataPath)) return l2dCandidate;

            if (File.Exists(ToLocalFilePath(l2dCandidate) + ".skel"))
            {
                return l2dCandidate;
            }

            if (!name.Contains("/") && !name.Contains("\\"))
            {
                var l2dNested = BuildPath(l2dDataPath, $"{name}/{name}");
                if (File.Exists(ToLocalFilePath(l2dNested) + ".skel"))
                {
                    return l2dNested;
                }
            }

            var sprCandidate = BuildPath(sprDataPath, name);
            if (File.Exists(ToLocalFilePath(sprCandidate) + ".skel"))
            {
                return sprCandidate;
            }

            if (!name.Contains("/") && !name.Contains("\\"))
            {
                var sprNested = BuildPath(sprDataPath, $"{name}/{name}");
                if (File.Exists(ToLocalFilePath(sprNested) + ".skel"))
                {
                    return sprNested;
                }
            }

            return l2dCandidate;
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

        private static string ResolveSiblingScenePath(string resolvedPath)
        {
            var localResolved = ToLocalFilePath(resolvedPath);
            if (string.IsNullOrEmpty(localResolved)) return null;

            var dir = Path.GetDirectoryName(localResolved);
            var fileStem = Path.GetFileName(localResolved);
            if (string.IsNullOrEmpty(fileStem) ||
                !fileStem.EndsWith("_home", StringComparison.OrdinalIgnoreCase) ||
                fileStem.Length <= 5)
            {
                return null;
            }

            var sceneStem = fileStem.Substring(0, fileStem.Length - 5) + "_scene";
            var directCandidate = string.IsNullOrEmpty(dir) ? sceneStem : Path.Combine(dir, sceneStem);
            if (File.Exists(directCandidate + ".skel"))
            {
                return directCandidate;
            }

            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                var files = Directory.GetFiles(dir, "*.skel");
                for (var i = 0; i < files.Length; i++)
                {
                    var stem = Path.GetFileNameWithoutExtension(files[i]);
                    if (string.Equals(stem, sceneStem, StringComparison.OrdinalIgnoreCase))
                    {
                        return Path.Combine(dir, stem);
                    }
                }
            }

            return null;
        }

        private static bool IsHttpUrl(string path)
        {
            return !string.IsNullOrEmpty(path) &&
                   (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
        }

        private static string ToLocalFilePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            if (path.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                return Uri.TryCreate(path, UriKind.Absolute, out var uri) ? uri.LocalPath : path.Substring(7);
            }
            return path;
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
