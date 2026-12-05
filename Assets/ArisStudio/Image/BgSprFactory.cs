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
    public class BgSprFactory : MonoBehaviour
    {
        public DebugConsole debugConsole;
        public Spr.SprFactory sprFactory;

        private string l2dDataPath;
        private string sprDataPath;

        private GameObject bgSprBase;
        private Material bgSprTemplateMaterial;
        private Sound.SoundFactory soundFactory;
        private Action<bool> onL2dHideUiChanged;
        private int sessionVersion;
        private bool autoBgmEnabled = true;
        private bool autoVoiceEnabled = true;

        private const float DefaultMoveDuration = 0.5f;
        private const float DefaultScaleDuration = 0.5f;
        private const float AutoFrameRefScale = 0.01f;
        private const float AutoFrameOverscan = 1.03f;
        private const float CamViewHeight = 20f;
        private const float CamViewWidth = 20f * 16f / 9f;

        private static readonly int FillPhaseProp = Shader.PropertyToID("_FillPhase");
        private static readonly Vector3 BgSprBasePosition = new Vector3(0f, 10.8f, 5.0f);
        private static readonly string[] DefaultIdleCandidates = { "Idle_01", "Start_Idle_01", "Idle", "00" };

        private sealed class BgSprEntry
        {
            public GameObject gameObject;
            public SkeletonAnimation skeletonAnimation;
            public GameObject introSceneGo;
            public SkeletonAnimation introSceneAnimation;
            public string introSceneAnim;
            public Vector3 baseLocalPosition;
            public Vector3 baseLocalScale;
            public string defaultIdleAnim;
            public string entryAnim;
            public bool hasExplicitLoadAnim;
            public string assetKey;
            public string boundBgm;
            public readonly Dictionary<string, List<string>> boundVoices = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            public Coroutine moveCoroutine;
            public Coroutine scaleCoroutine;
            public Coroutine introCoroutine;
            public int animVersion;
        }

        private readonly Dictionary<string, BgSprEntry> bgSprList = new Dictionary<string, BgSprEntry>();
        private readonly Dictionary<string, string> bgmMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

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
            sprDataPath = BuildPath(rootPath, "Spr");
            LoadBgmMap();
        }

        public void Initialize()
        {
            sessionVersion++;
            autoBgmEnabled = true;
            autoVoiceEnabled = true;
            StopAllCoroutines();

            foreach (var kv in bgSprList)
            {
                if (kv.Value != null)
                {
                    kv.Value.animVersion++;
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
        }

        public void LoadBgSpr(string id, string name, float scale = 0f, string anim = null, string boundBgm = null)
        {
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name)) return;
            StartCoroutine(LoadAndCreateBgSprCoroutine(id, name, scale, anim, boundBgm, sessionVersion));
        }

        private void OnDestroy()
        {
            if (bgSprTemplateMaterial != null)
            {
                Destroy(bgSprTemplateMaterial);
                bgSprTemplateMaterial = null;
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

            if (autoFrame)
            {
                var fitScale = 1f;
                if (boundsSize.x > 0.001f && boundsSize.y > 0.001f)
                {
                    fitScale = Mathf.Clamp(Mathf.Max(CamViewWidth / boundsSize.x, CamViewHeight / boundsSize.y) * AutoFrameOverscan, 0.05f, 10f);
                }

                go.transform.localScale = new Vector3(fitScale, fitScale, 1f);
                go.transform.localPosition = new Vector3(-localCenterOffset.x * fitScale, -localCenterOffset.y * fitScale, 0f);
            }
            else
            {
                go.transform.localScale = Vector3.one;
                go.transform.localPosition = new Vector3(-localCenterOffset.x, -localCenterOffset.y, 0f);
            }

            var entry = new BgSprEntry
            {
                gameObject = go,
                skeletonAnimation = skeletonAnimation,
                baseLocalPosition = go.transform.localPosition,
                baseLocalScale = go.transform.localScale,
                defaultIdleAnim = defaultIdleAnim,
                entryAnim = entryAnim,
                hasExplicitLoadAnim = hasExplicitLoadAnim,
                assetKey = assetKey,
                boundBgm = boundBgm
            };

            if (sceneSkeletonDataAsset != null)
            {
                var sceneGo = new GameObject(id + "_scene");
                sceneGo.transform.SetParent(bgSprBase.transform, false);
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
                case "hide":
                    HandleHide(tokens);
                    break;
                case "state":
                    HandleState(tokens);
                    break;
                case "idle":
                    HandleIdle(tokens);
                    break;
                case "talk":
                case "act":
                case "pat":
                    HandleTalk(tokens, verb);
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

        private void HandleShow(string[] tokens)
        {
            if (tokens.Length < 3) return;
            var id = tokens[2];
            if (!TryGetEntry(id, out var entry)) return;

            foreach (var kv in bgSprList)
            {
                if (kv.Key != id && kv.Value != null)
                {
                    kv.Value.animVersion++;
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

            entry.gameObject.transform.localPosition = entry.baseLocalPosition + new Vector3(x, y, 0f);
            entry.gameObject.transform.localScale = entry.baseLocalScale * scale;

            var shouldPlayIntro = !skipIntro
                && !string.IsNullOrEmpty(entry.entryAnim)
                && !string.IsNullOrEmpty(entry.defaultIdleAnim)
                && entry.entryAnim != entry.defaultIdleAnim
                && (forceIntro || !entry.hasExplicitLoadAnim);

            var hasIntroScene = shouldPlayIntro
                && entry.introSceneGo != null
                && !string.IsNullOrEmpty(entry.introSceneAnim);

            onL2dHideUiChanged?.Invoke(hideUi);

            if (!skipBgm)
            {
                var resolvedBgm = ResolveBgmForEntry(entry, inlineBgm, forceBgm);
                if (!string.IsNullOrEmpty(resolvedBgm))
                {
                    soundFactory?.PlayL2dBgm(resolvedBgm);
                }
            }

            if (hasIntroScene)
            {
                entry.introSceneGo.transform.localPosition = entry.gameObject.transform.localPosition;
                entry.introSceneGo.transform.localScale = entry.gameObject.transform.localScale;
                entry.gameObject.SetActive(false);
                entry.introSceneGo.SetActive(true);

                var pendingEntryVoices = !skipVoice
                    ? ResolveStartVoicesForEntry(entry, inlineVoices, forceVoice)
                    : null;
                if (pendingEntryVoices != null && pendingEntryVoices.Count > 0)
                {
                    soundFactory?.StopL2dVoice();
                }

                entry.introCoroutine = StartCoroutine(
                    PlayIntroSceneThenHomeCoroutine(entry, pendingEntryVoices, entry.animVersion));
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

            if (!skipVoice && (shouldPlayIntro || forceVoice || (inlineVoices != null && inlineVoices.Count > 0)))
            {
                PlayStartVoiceForEntry(entry, inlineVoices, forceVoice);
            }
            else if (skipVoice)
            {
                soundFactory?.StopL2dVoice();
            }
        }

        private void HandleStart(string[] tokens)
        {
            if (tokens.Length < 3) return;
            if (!TryGetEntry(tokens[2], out var entry)) return;

            var forceVoice = false;
            var skipVoice = false;
            List<string> inlineVoices = null;
            for (var i = 3; i < tokens.Length; i++)
            {
                var tok = tokens[i];
                if (tok.Equals("withvoice", StringComparison.OrdinalIgnoreCase))
                {
                    forceVoice = true;
                    skipVoice = false;
                }
                else if (tok.Equals("novoice", StringComparison.OrdinalIgnoreCase))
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

            if (entry.introSceneGo != null && !string.IsNullOrEmpty(entry.introSceneAnim))
            {
                entry.introSceneGo.transform.localPosition = entry.gameObject.transform.localPosition;
                entry.introSceneGo.transform.localScale = entry.gameObject.transform.localScale;
                entry.gameObject.SetActive(false);
                entry.introSceneGo.SetActive(true);

                var pendingEntryVoices = !skipVoice
                    ? ResolveStartVoicesForEntry(entry, inlineVoices, forceVoice)
                    : null;
                if (pendingEntryVoices != null && pendingEntryVoices.Count > 0)
                {
                    soundFactory?.StopL2dVoice();
                }

                entry.introCoroutine = StartCoroutine(
                    PlayIntroSceneThenHomeCoroutine(entry, pendingEntryVoices, entry.animVersion));
                return;
            }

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
            else
            {
                debugConsole?.PrintLog($"<color=yellow>BgSpr entry animation 'Start_Idle_01' not found: {tokens[2]}</color>");
                if (!string.IsNullOrEmpty(entry.defaultIdleAnim))
                {
                    state.SetAnimation(0, entry.defaultIdleAnim, true);
                }
            }

            entry.skeletonAnimation.Update(0f);

            if (!skipVoice)
            {
                PlayStartVoiceForEntry(entry, inlineVoices, forceVoice);
            }
        }

        private void HandleHide(string[] tokens)
        {
            var keepBgm = HasTokenIgnoreCase(tokens, 2, "keepbgm");
            var keepVoice = HasTokenIgnoreCase(tokens, 2, "keepvoice");
            string targetId = null;
            for (var i = 2; i < tokens.Length; i++)
            {
                if (!tokens[i].Equals("keepbgm", StringComparison.OrdinalIgnoreCase) &&
                    !tokens[i].Equals("keepvoice", StringComparison.OrdinalIgnoreCase))
                {
                    targetId = tokens[i];
                    break;
                }
            }

            if (!string.IsNullOrEmpty(targetId))
            {
                if (TryGetEntry(targetId, out var entry))
                {
                    entry.animVersion++;
                    StopEntryCoroutines(entry);
                    entry.gameObject.SetActive(false);
                    if (entry.introSceneGo != null)
                    {
                        entry.introSceneGo.SetActive(false);
                    }
                }
                if (!HasActiveBgSpr())
                {
                    onL2dHideUiChanged?.Invoke(false);
                    if (!keepBgm)
                    {
                        soundFactory?.RestorePreL2dBgm();
                    }
                    if (!keepVoice)
                    {
                        soundFactory?.StopL2dVoice();
                    }
                }
                return;
            }

            foreach (var kv in bgSprList)
            {
                if (kv.Value != null)
                {
                    kv.Value.animVersion++;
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

            onL2dHideUiChanged?.Invoke(false);
            if (!keepBgm)
            {
                soundFactory?.RestorePreL2dBgm();
            }
            if (!keepVoice)
            {
                soundFactory?.StopL2dVoice();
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
            if (skeletonData == null || skeletonData.FindAnimation(animName) == null)
            {
                debugConsole?.PrintLog($"<color=yellow>BgSpr animation not found: {tokens[2]} -> {animName}</color>");
                return;
            }

            InterruptIntroAndActivateMain(entry, true);

            var state = entry.skeletonAnimation.AnimationState;
            state.SetAnimation(track, animName, loop);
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
            }
        }

        private void HandleIdle(string[] tokens)
        {
            if (tokens.Length < 3) return;
            if (!TryGetEntry(tokens[2], out var entry)) return;

            InterruptIntroAndActivateMain(entry, true);

            var state = entry.skeletonAnimation.AnimationState;
            if (state == null) return;

            if (!string.IsNullOrEmpty(entry.defaultIdleAnim))
            {
                state.SetAnimation(0, entry.defaultIdleAnim, true);
            }

            for (var t = 1; t <= 4; t++)
            {
                state.SetEmptyAnimation(t, 0.2f);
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
            if (bodyAnim != null || faceAnim != null)
            {
                if (bodyAnim != null)
                {
                    state.SetAnimation(0, bodyAnim, loop);
                    if (!loop && !string.IsNullOrEmpty(entry.defaultIdleAnim))
                    {
                        state.AddAnimation(0, entry.defaultIdleAnim, true, 0f);
                    }
                }

                if (faceAnim != null)
                {
                    state.SetAnimation(1, faceAnim, loop);
                    if (!loop)
                    {
                        state.AddEmptyAnimation(1, 0.25f, 0f);
                    }
                }
            }
            else
            {
                state.SetAnimation(0, exactAnim, loop);
                if (!loop && !string.IsNullOrEmpty(entry.defaultIdleAnim))
                {
                    state.AddAnimation(0, entry.defaultIdleAnim, true, 0f);
                }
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
            if (tokens.Length < 3) return;
            if (!TryGetEntry(tokens[2], out var entry)) return;

            var skeletonData = GetSkeletonData(entry);
            if (skeletonData == null)
            {
                debugConsole?.PrintLog($"<color=yellow>BgSpr has no SkeletonData: {tokens[2]}</color>");
                return;
            }

            var animNames = new List<string>(skeletonData.Animations.Count);
            for (var i = 0; i < skeletonData.Animations.Count; i++)
            {
                var anim = skeletonData.Animations.Items[i];
                if (anim != null) animNames.Add(anim.Name);
            }

            var joined = animNames.Count > 0 ? string.Join(", ", animNames) : "(none)";
            debugConsole?.PrintLog($"BgSpr anims [{tokens[2]}] ({animNames.Count}): <color=cyan>{joined}</color>");
            Debug.Log($"BgSpr anims [{tokens[2]}] ({animNames.Count}): {joined}");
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

            var targetPos = entry.baseLocalPosition + new Vector3(x, y, 0f);
            if (dur <= 0f)
            {
                entry.gameObject.transform.localPosition = targetPos;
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

            var targetScale = entry.baseLocalScale * scale;
            if (dur <= 0f)
            {
                entry.gameObject.transform.localScale = targetScale;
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
            var keepVoice = HasTokenIgnoreCase(tokens, 2, "keepvoice");

            foreach (var kv in bgSprList)
            {
                var entry = kv.Value;
                if (entry == null) continue;
                entry.animVersion++;
                StopEntryCoroutines(entry);
                if (entry.gameObject != null)
                {
                    entry.gameObject.transform.localPosition = entry.baseLocalPosition;
                    entry.gameObject.transform.localScale = entry.baseLocalScale;
                    entry.gameObject.SetActive(false);
                }
                if (entry.introSceneGo != null)
                {
                    entry.introSceneGo.transform.localPosition = entry.baseLocalPosition;
                    entry.introSceneGo.transform.localScale = entry.baseLocalScale;
                    entry.introSceneGo.SetActive(false);
                }
            }

            onL2dHideUiChanged?.Invoke(false);
            if (!keepBgm)
            {
                soundFactory?.RestorePreL2dBgm();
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
                    ((kv.Value.gameObject != null && kv.Value.gameObject.activeSelf) ||
                     (kv.Value.introSceneGo != null && kv.Value.introSceneGo.activeSelf)))
                {
                    return true;
                }
            }

            return false;
        }

        private IEnumerator PlayIntroSceneThenHomeCoroutine(BgSprEntry entry, List<string> pendingEntryVoices, int myVersion)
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

        private void ReturnEntryToIdle(BgSprEntry entry, int expectedVersion)
        {
            if (entry == null || entry.gameObject == null || !entry.gameObject.activeInHierarchy) return;
            if (entry.animVersion != expectedVersion) return;
            if (entry.skeletonAnimation == null) return;

            var state = entry.skeletonAnimation.AnimationState;
            if (state == null) return;

            if (!string.IsNullOrEmpty(entry.defaultIdleAnim))
            {
                state.SetAnimation(0, entry.defaultIdleAnim, true);
            }
            state.SetEmptyAnimation(1, 0.25f);
        }

        private void InterruptIntroAndActivateMain(BgSprEntry entry, bool activateMain)
        {
            if (entry == null) return;
            entry.animVersion++;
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
                    entry.introSceneGo.transform.localPosition = tr.localPosition;
                }
                yield return null;
            }

            if (tr != null)
            {
                tr.localPosition = targetPos;
                if (entry.introSceneGo != null && entry.introSceneGo.activeSelf)
                {
                    entry.introSceneGo.transform.localPosition = targetPos;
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
