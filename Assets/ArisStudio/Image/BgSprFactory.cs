using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
        private Action<bool> onL2dHideUiChanged;
        private int sessionVersion;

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
            public Vector3 baseLocalPosition;
            public Vector3 baseLocalScale;
            public Coroutine moveCoroutine;
            public Coroutine scaleCoroutine;
        }

        private readonly Dictionary<string, BgSprEntry> bgSprList = new Dictionary<string, BgSprEntry>();

        public void Configure(DebugConsole console, Spr.SprFactory spr)
        {
            debugConsole = console;
            sprFactory = spr;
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
        }

        public void Initialize()
        {
            sessionVersion++;
            StopAllCoroutines();

            foreach (var kv in bgSprList)
            {
                if (kv.Value != null && kv.Value.gameObject != null)
                {
                    Destroy(kv.Value.gameObject);
                }
            }

            bgSprList.Clear();
        }

        public void LoadBgSpr(string id, string name, float scale = 0f, string anim = null)
        {
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name)) return;
            StartCoroutine(LoadAndCreateBgSprCoroutine(id, name, scale, anim, sessionVersion));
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

        private IEnumerator LoadAndCreateBgSprCoroutine(string id, string name, float requestedScale, string requestedAnim, int loadVersion)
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

            EnsureBgSprBase();

            if (bgSprList.TryGetValue(id, out var existing) && existing != null)
            {
                StopEntryCoroutines(existing);
                if (existing.gameObject != null)
                {
                    Destroy(existing.gameObject);
                }
                bgSprList.Remove(id);
            }

            var go = new GameObject(id);
            go.transform.SetParent(bgSprBase.transform, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localScale = Vector3.one;

            var skeletonAnimation = SkeletonAnimation.AddToGameObject(go, skeletonDataAsset);
            skeletonAnimation.Initialize(false);
            skeletonAnimation.Skeleton.SetSlotsToSetupPose();

            var skeletonData = skeletonAnimation.Skeleton.Data;
            var selectedAnim = SelectAnimationName(skeletonData, requestedAnim);
            if (!string.IsNullOrEmpty(selectedAnim))
            {
                skeletonAnimation.AnimationState.SetAnimation(0, selectedAnim, true);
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
                baseLocalScale = go.transform.localScale
            };

            bgSprList[id] = entry;
            go.SetActive(false);

            debugConsole?.PrintLog($"Load BgSpr: <color=lime>{id}</color>");
        }

        public void BgSprCommand(string commandText)
        {
            if (string.IsNullOrEmpty(commandText)) return;
            var tokens = commandText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) return;

            switch (tokens[1])
            {
                case "show":
                    HandleShow(tokens);
                    break;
                case "hide":
                    HandleHide(tokens);
                    break;
                case "state":
                    HandleState(tokens);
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
                case "clear":
                    HandleClear();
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
                if (kv.Key != id && kv.Value != null && kv.Value.gameObject != null)
                {
                    kv.Value.gameObject.SetActive(false);
                }
            }

            StopEntryCoroutines(entry);

            var hideUi = false;
            var numericArgs = new List<float>(3);
            for (var i = 3; i < tokens.Length; i++)
            {
                if (tokens[i].Equals("hideui", StringComparison.OrdinalIgnoreCase))
                {
                    hideUi = true;
                }
                else if (TryParseFloat(tokens[i], out var val))
                {
                    numericArgs.Add(val);
                }
            }

            var x = numericArgs.Count >= 1 ? numericArgs[0] : 0f;
            var y = numericArgs.Count >= 2 ? numericArgs[1] : 0f;
            var scale = numericArgs.Count >= 3 ? numericArgs[2] : 1f;

            entry.gameObject.transform.localPosition = entry.baseLocalPosition + new Vector3(x, y, 0f);
            entry.gameObject.transform.localScale = entry.baseLocalScale * scale;
            entry.gameObject.SetActive(true);

            onL2dHideUiChanged?.Invoke(hideUi);
        }

        private void HandleHide(string[] tokens)
        {
            if (tokens.Length >= 3)
            {
                if (TryGetEntry(tokens[2], out var entry))
                {
                    entry.gameObject.SetActive(false);
                }
                if (!HasActiveBgSpr())
                {
                    onL2dHideUiChanged?.Invoke(false);
                }
                return;
            }

            foreach (var kv in bgSprList)
            {
                if (kv.Value != null && kv.Value.gameObject != null)
                {
                    kv.Value.gameObject.SetActive(false);
                }
            }

            onL2dHideUiChanged?.Invoke(false);
        }

        private void HandleState(string[] tokens)
        {
            if (tokens.Length < 4) return;
            if (!TryGetEntry(tokens[2], out var entry)) return;

            var animName = tokens[3];
            var loop = true;
            if (tokens.Length >= 5)
            {
                if (tokens[4].Equals("false", StringComparison.OrdinalIgnoreCase) ||
                    tokens[4] == "0" ||
                    tokens[4].Equals("once", StringComparison.OrdinalIgnoreCase))
                {
                    loop = false;
                }
            }

            var skeletonData = entry.skeletonAnimation.Skeleton?.Data ?? entry.skeletonAnimation.skeletonDataAsset?.GetSkeletonData(false);
            if (skeletonData == null || skeletonData.FindAnimation(animName) == null)
            {
                debugConsole?.PrintLog($"<color=yellow>BgSpr animation not found: {tokens[2]} -> {animName}</color>");
                return;
            }

            entry.skeletonAnimation.AnimationState.SetAnimation(0, animName, loop);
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

        private void HandleClear()
        {
            foreach (var kv in bgSprList)
            {
                var entry = kv.Value;
                if (entry == null) continue;
                StopEntryCoroutines(entry);
                if (entry.gameObject != null)
                {
                    entry.gameObject.transform.localPosition = entry.baseLocalPosition;
                    entry.gameObject.transform.localScale = entry.baseLocalScale;
                    entry.gameObject.SetActive(false);
                }
            }

            onL2dHideUiChanged?.Invoke(false);
        }

        private bool HasActiveBgSpr()
        {
            foreach (var kv in bgSprList)
            {
                if (kv.Value != null && kv.Value.gameObject != null && kv.Value.gameObject.activeSelf)
                {
                    return true;
                }
            }

            return false;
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
                yield return null;
            }

            if (tr != null) tr.localPosition = targetPos;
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
                yield return null;
            }

            if (tr != null) tr.localScale = targetScale;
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
