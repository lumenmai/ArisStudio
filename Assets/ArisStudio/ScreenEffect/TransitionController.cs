using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using ArisStudio.Core;
using ArisStudio.Image;
using ArisStudio.Spr;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Networking;

namespace ArisStudio.ScreenEffect
{
    /// <summary>
    /// Evaluates full-screen transition timing and passes the mask parameters to the material.
    ///
    /// Every official tween / animation key ships with zero tangents, so each segment between
    /// two keys is a cubic Hermite ease-in-out (smoothstep); the HorSwipe animator's baked cubic
    /// -16t^3 + 12t^2 over 0.5 s is the same curve. The timelines below reproduce those keys
    /// and hand the evaluated value to ArisStudioTransition.shader through _Progress / _Phase /
    /// _Opacity / _Offset.
    /// </summary>
    public class TransitionController : MonoBehaviour, ISnappableStageModule
    {
        public DebugConsole debugConsole;

        private static float DeltaTime => VideoExportController.ScenarioRenderDelta;

        private static readonly int ColorProp = Shader.PropertyToID("_Color");
        private static readonly int ProgressProp = Shader.PropertyToID("_Progress");
        private static readonly int ModeProp = Shader.PropertyToID("_Mode");
        private static readonly int AspectProp = Shader.PropertyToID("_Aspect");
        private static readonly int PhaseProp = Shader.PropertyToID("_Phase");
        private static readonly int OpacityProp = Shader.PropertyToID("_Opacity");
        private static readonly int OffsetProp = Shader.PropertyToID("_Offset");
        private static readonly int RefHeightProp = Shader.PropertyToID("_RefHeight");

        private static readonly int CircleTexProp = Shader.PropertyToID("_CircleTex");
        private static readonly int SwipeTexProp = Shader.PropertyToID("_SwipeTex");
        private static readonly int NoiseTexProp = Shader.PropertyToID("_NoiseTex");
        private static readonly int TimePassTexProp = Shader.PropertyToID("_TimePassTex");
        private static readonly int HasCircleTexProp = Shader.PropertyToID("_HasCircleTex");
        private static readonly int HasSwipeTexProp = Shader.PropertyToID("_HasSwipeTex");
        private static readonly int HasNoiseTexProp = Shader.PropertyToID("_HasNoiseTex");
        private static readonly int HasTimePassTexProp = Shader.PropertyToID("_HasTimePassTex");

        private readonly EffectPng circle = new EffectPng(EffectPng.Asset.FX_TEX_Transition_Ball_Alp);
        private readonly EffectPng swipe = new EffectPng(EffectPng.Asset.FX_TEX_Transition_G);
        private readonly EffectPng noise = new EffectPng(EffectPng.Asset.FX_TEX_Transition_Noise);
        private readonly EffectPng timePass = new EffectPng(EffectPng.Asset.FX_TEX_Gra_L_02h);

        private GameObject transitionOverlay;
        private RawImage overlayRawImage;
        private Material transitionMaterial;
        private ImageFactory imageFactory;
        private RawImage stagedOverlay;
        private Material stagedMaterial;
        private Coroutine activeCoroutine;
        private Family activeFamily;
        private float activeMode;
        private string activeDirection;
        private bool activeHideOnEnd;
        private bool activeOwnedByBridge;

        private Transform frontSideTransform;
        private Transform menuTransform;

        public enum Result { Completed, Unavailable, Cancelled }

        private Action<Result> onCompleted;

        public void DetachCompletion() => onCompleted = null;

        public bool HasActiveTransition => activeCoroutine != null;

        public void SnapActiveTransitionsToEnd()
        {
            if (activeCoroutine == null) return;

            var callback = onCompleted;
            DetachCompletion();
            var ownedByBridge = activeOwnedByBridge;
            StopActiveTransition();
            activeOwnedByBridge = ownedByBridge;
            EnsureOverlayAndMaterial();
            if (transitionMaterial != null)
            {
                UpdateAspect();
                ApplyTimeline(activeFamily, activeMode, activeDirection, 1f);
            }
            if (transitionOverlay != null)
            {
                transitionOverlay.SetActive(!activeHideOnEnd);
            }
            callback?.Invoke(Result.Completed);
        }

        public void Configure(DebugConsole console)
        {
            debugConsole = console;
            imageFactory = GetComponent<ImageFactory>();
            EnsureOverlayAndMaterial();
        }

        private void Awake()
        {
            EnsureOverlayAndMaterial();
        }

        private void OnDestroy()
        {
            circle.Dispose();
            swipe.Dispose();
            noise.Dispose();
            timePass.Dispose();
            StopActiveTransition();
            if (stagedOverlay != null) Destroy(stagedOverlay.gameObject);
            if (stagedMaterial != null) Destroy(stagedMaterial);
            if (transitionMaterial != null)
            {
                Destroy(transitionMaterial);
                transitionMaterial = null;
            }
        }

        /// <summary>
        /// Resolves a staged-transition effect name to its shader mode. <paramref name="half"/>
        /// is the official resource half ("in" / "out") when the name carries one, and null when
        /// the name is bare — in that case the play phase decides, which is what the manual
        /// two-duration form and the bare aliases rely on.
        /// </summary>
        private static bool TryGetStagedMode(string type, out float mode, out string half)
        {
            half = null;
            if (type.Equals("TimePass", StringComparison.OrdinalIgnoreCase) ||
                type.Equals("UI_FX_TimePass", StringComparison.OrdinalIgnoreCase))
            {
                mode = 102f;
                return true;
            }
            if (!TryParseOfficialTransition(type.ToLowerInvariant(), out mode, out var parsed)) return false;
            if (parsed != "full" && type.EndsWith("_" + parsed, StringComparison.OrdinalIgnoreCase))
                half = parsed;
            return true;
        }

        internal static bool IsBackgroundOverlap(string type) =>
            string.Equals(type, "bgoverlap", StringComparison.OrdinalIgnoreCase);

        internal static bool SupportsStagedTransition(string type) =>
            !string.IsNullOrEmpty(type) && (IsBackgroundOverlap(type) ||
            type.Equals("fade", StringComparison.OrdinalIgnoreCase) ||
            type.Equals("fade_white", StringComparison.OrdinalIgnoreCase) ||
            TryGetStagedMode(type, out _, out _));

        internal bool DrawStagedTransition(string type, bool revealing, float progress, float? particleAge, Texture2D target)
        {
            if (IsBackgroundOverlap(type))
            {
                if (stagedOverlay != null) stagedOverlay.gameObject.SetActive(false);
                if (imageFactory == null) return false;
                imageFactory.DrawStagedOverlap(target, revealing ? 1f - progress : progress);
                return true;
            }
            EnsureOverlayAndMaterial();
            if (frontSideTransform == null) return false;
            if (stagedOverlay == null)
            {
                var overlay = new GameObject("ScenarioTransitionOverlay", typeof(RectTransform),
                    typeof(CanvasRenderer), typeof(RawImage));
                overlay.transform.SetParent(frontSideTransform, false);
                var rect = (RectTransform)overlay.transform;
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.one;
                rect.offsetMin = Vector2.zero;
                rect.offsetMax = Vector2.zero;
                stagedOverlay = overlay.GetComponent<RawImage>();
                stagedOverlay.raycastTarget = false;
                PositionBeforeMenu(overlay);
            }

            var coverage = revealing ? 1f - progress : progress;
            var color = type.Equals("fade_white", StringComparison.OrdinalIgnoreCase) ? Color.white : Color.black;
            // Use an opaque quad at the handover, including on aspect ratios wider than
            // the original masks. The tween on either side still uses its own resource.
            if (coverage <= 0f || coverage >= 1f || !TryGetStagedMode(type, out var mode, out var half))
            {
                stagedOverlay.material = null;
                color.a = coverage;
                stagedOverlay.color = color;
            }
            else
            {
                if (transitionMaterial == null) return false;
                var family = FamilyOf(mode);
                var direction = half ?? (family == Family.SwipeM
                    ? (revealing ? "in" : "out")
                    : (revealing ? "out" : "in"));
                if (family == Family.SwipeM) mode = direction == "out" ? 101f : 100f;
                if (stagedMaterial == null)
                    stagedMaterial = new Material(transitionMaterial) { hideFlags = HideFlags.HideAndDontSave };
                stagedMaterial.SetFloat(ModeProp, mode);
                stagedMaterial.SetColor(ColorProp, color);
                stagedMaterial.SetFloat(AspectProp, ResolveCurrentAspect());
                // The table clocks the covered frame. The swipe prefab clocks its own particles.
                float sample = family == Family.SwipeM && particleAge.HasValue
                    ? Mathf.Clamp01(particleAge.Value / SwipeMLifetime) : progress;
                ApplyTimeline(family, mode, direction, sample, stagedMaterial);
                stagedOverlay.material = stagedMaterial;
                stagedOverlay.color = Color.white;
            }
            stagedOverlay.gameObject.SetActive(true);
            return true;
        }

        internal void ClearStagedTransition()
        {
            if (imageFactory != null) imageFactory.ClearStagedOverlap();
            if (stagedOverlay != null) stagedOverlay.gameObject.SetActive(false);
        }

        public void Initialize()
        {
            ClearStagedTransition();
            StopActiveTransition();
            if (transitionMaterial != null)
            {
                transitionMaterial.SetFloat(ProgressProp, 0f);
            }
            if (transitionOverlay != null)
            {
                transitionOverlay.SetActive(false);
            }
        }

        public void TransitionCommand(string commandText, Action<Result> completed = null, string sourceLinePrefix = null)
        {
            var tokens = (commandText ?? string.Empty).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2)
            {
                completed?.Invoke(Result.Unavailable);
                return;
            }

            var first = tokens[1].ToLowerInvariant();
            if (first == "clear" || first == "reset")
            {
                Initialize();
                return;
            }

            if (!TryParseOfficialTransition(first, out var mode, out var direction))
            {
                debugConsole?.PrintLog($"<color=yellow>Unknown transition type: {tokens[1]}</color>");
                completed?.Invoke(Result.Unavailable);
                return;
            }

            var argIndex = 2;
            if (tokens.Length >= 3)
            {
                var dirCandidate = tokens[2].ToLowerInvariant();
                if (dirCandidate == "in" || dirCandidate == "out")
                {
                    direction = dirCandidate;
                    argIndex = 3;
                }
            }

            var duration = -1f;
            var color = Color.black;

            for (var i = argIndex; i < tokens.Length; i++)
            {
                var arg = tokens[i];
                if (DurationArgument.IsMatch(arg))
                {
                    if (!TryParseFloat(arg, out var parsedDur) || float.IsNaN(parsedDur) || float.IsInfinity(parsedDur))
                    {
                        var message = $"{sourceLinePrefix}Transition duration must be finite: '{arg}'.";
                        Debug.LogWarning(message);
                        debugConsole?.PrintLog($"<color=yellow>{message}</color>");
                        completed?.Invoke(Result.Unavailable);
                        return;
                    }
                    duration = Mathf.Max(0f, parsedDur);
                }
                else if (TryParseColor(arg, out var parsedColor))
                {
                    color = parsedColor;
                }
            }

            Play(mode, direction, duration, color, completed);
        }

        /// <summary>
        /// Drives the overlay directly from a raw shader mode. Used by the BgFxFactory bridge so
        /// `fx show timepass_in` and `transition timepass in` end up on the same material.
        /// direction is "in" / "out" / "full"; the official default duration of the matching
        /// prefab is used.
        /// </summary>
        public void ApplyMode(float mode, string direction)
        {
            Play(mode, string.IsNullOrEmpty(direction) ? "in" : direction.ToLowerInvariant(), -1f, Color.black, ownedByBridge: true);
        }

        /// <summary>Hides the overlay when an `fx hide` removed a transition-bridged effect.</summary>
        public void ClearBridge()
        {
            if (!activeOwnedByBridge) return;
            StopActiveTransition();
            if (transitionMaterial != null)
            {
                transitionMaterial.SetFloat(ProgressProp, 0f);
            }
            if (transitionOverlay != null)
            {
                transitionOverlay.SetActive(false);
            }
        }

        // ------------------------------------------------------------------ playback

        /// <param name="duration">Negative = the official default for this mode/direction.</param>
        private void Play(float mode, string direction, float duration, Color color, Action<Result> completed = null,
            bool ownedByBridge = false)
        {
            EnsureOverlayAndMaterial();
            if (transitionOverlay == null || transitionMaterial == null)
            {
                completed?.Invoke(Result.Unavailable);
                return;
            }

            if (direction != "in" && direction != "out") direction = "full";

            var family = FamilyOf(mode);

            // HorSwipe_M: the "_Out" half has its own particle motion. `transition swipem out`
            // and `transition swipem_out` both mean UI_FX_HorSwipe_M_Out.
            if (family == Family.SwipeM)
            {
                var useOut = direction == "out" || (direction == "full" && mode > 100.5f);
                mode = useOut ? 101f : 100f;
            }

            if (duration < 0f)
            {
                duration = DefaultDuration(family, direction);
            }

            StopActiveTransition();
            activeOwnedByBridge = ownedByBridge;
            PositionBeforeMenu(transitionOverlay);

            transitionMaterial.SetFloat(ModeProp, mode);
            transitionMaterial.SetColor(ColorProp, color);
            UpdateAspect();

            var hideOnEnd = HidesOnEnd(family, direction);

            if (duration <= 0f)
            {
                // Jump straight to the end state.
                ApplyTimeline(family, mode, direction, 1f);
                transitionOverlay.SetActive(!hideOnEnd);
                completed?.Invoke(Result.Completed);
                return;
            }

            onCompleted = completed;
            activeFamily = family;
            activeMode = mode;
            activeDirection = direction;
            activeHideOnEnd = hideOnEnd;

            ApplyTimeline(family, mode, direction, 0f);
            transitionOverlay.SetActive(true);
            activeCoroutine = StartCoroutine(RunTimeline(family, mode, direction, duration, hideOnEnd));
        }

        private IEnumerator RunTimeline(Family family, float mode, string direction, float duration, bool hideOnEnd)
        {
            var elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += DeltaTime;
                UpdateAspect();
                ApplyTimeline(family, mode, direction, Mathf.Clamp01(elapsed / duration));
                yield return null;
            }

            ApplyTimeline(family, mode, direction, 1f);
            if (hideOnEnd && transitionOverlay != null)
            {
                transitionOverlay.SetActive(false);
            }
            activeCoroutine = null;
            FinishTransition(Result.Completed);
        }

        // ------------------------------------------------------------------ official timelines

        private enum Family
        {
            Circle,         // _Mode 0
            HorSwipe,       // _Mode 1 / 2
            VerSwipeTtoB,   // _Mode 3
            VerSwipeBtoT,   // _Mode 4
            Noise,          // _Mode 5
            SwipeM,         // _Mode 100 / 101
            TimePass        // _Mode 102 / 103
        }

        private static Family FamilyOf(float mode)
        {
            if (mode < 0.5f) return Family.Circle;
            if (mode < 2.5f) return Family.HorSwipe;
            if (mode < 3.5f) return Family.VerSwipeTtoB;
            if (mode < 4.5f) return Family.VerSwipeBtoT;
            if (mode < 5.5f) return Family.Noise;
            if (mode < 101.5f) return Family.SwipeM;
            return Family.TimePass;
        }

        /// <summary>
        /// Official prefab lengths: every _In / _Out is 1.0 s, CircleTransition full is 3.0 s
        /// (TweenScale 2.0 s + TweenColor 3.0 s), other full (in + out) prefabs are 2.0 s,
        /// HorSwipe_M_In / _Out live 1.5 s (particle lifetime).
        /// </summary>
        private static float DefaultDuration(Family family, string direction)
        {
            switch (family)
            {
                case Family.Circle:
                    return direction == "full" ? 3.0f : 1.0f;
                case Family.SwipeM:
                    return 1.5f;
                default:
                    return direction == "full" ? 2.0f : 1.0f;
            }
        }

        private static bool HidesOnEnd(Family family, string direction)
        {
            // HorSwipe_M_Out closes the bands and holds them over the view.
            if (family == Family.SwipeM) return direction == "in";
            return direction != "in";
        }

        private void ApplyTimeline(Family family, float mode, string direction, float t, Material material = null)
        {
            var progress = 0f;
            var phase = 0f;
            var opacity = 1f;
            var offset = 0f;
            var full = direction == "full";
            var isOut = direction == "out";

            switch (family)
            {
                case Family.Circle:
                    // TweenScale (0 -> 1 in, 1 -> 0 out) + TweenColor alpha.
                    if (full)
                    {
                        // UI_FX_CircleTransition (3.0 s total): TweenScale 2.0 s (0:0, 1s:1, 2s:0)
                        // + TweenColor 3.0 s (0:0, 0.3s:1, 2.7s:1, 3.0s:0).
                        progress = Curve(t, 0f, 0f, 1f / 3f, 1f, 2f / 3f, 0f);
                        opacity = Curve(t, 0f, 0f, 0.1f, 1f, 0.9f, 1f, 1f, 0f);
                    }
                    else if (isOut)
                    {
                        progress = Curve(t, 0f, 1f, 1f, 0f);
                        opacity = Curve(t, 0f, 1f, 0.8f, 1f, 1f, 0f);
                    }
                    else
                    {
                        progress = Curve(t, 0f, 0f, 1f, 1f);
                        opacity = Curve(t, 0f, 0f, 0.2f, 1f, 1f, 1f);
                    }
                    break;

                case Family.HorSwipe:
                    // Animator _Texture_ST.w: in (0:-1, .5:0, 1:0), out (0:0, .5:0, 1:+1),
                    // full 2.0 s (0:-1, .5:0, 1.5:0, 2:+1).
                    if (full)
                    {
                        progress = Curve(t, 0f, 0f, 0.25f, 1f, 0.75f, 1f, 1f, 0f);
                        phase = t < 0.5f ? 0f : 1f;
                    }
                    else if (isOut)
                    {
                        progress = Curve(t, 0f, 1f, 0.5f, 1f, 1f, 0f);
                        phase = 1f;
                    }
                    else
                    {
                        progress = Curve(t, 0f, 0f, 0.5f, 1f, 1f, 1f);
                    }
                    break;

                case Family.VerSwipeTtoB:
                    // TweenColor 0.43529 -> 0.83922: in (0:0, .4:.6, .8:.6), out (.2:.6, .6:.6, 1:1),
                    // full 2.0 s (0:0, .2:.6, .8:.6, 1:1). The shader maps 0..1 onto 0..0.6 / 0.6..1.
                    if (full)
                    {
                        progress = Curve(t, 0f, 0f, 0.2f, 1f, 0.8f, 1f, 1f, 0f);
                        phase = t < 0.5f ? 0f : 1f;
                    }
                    else if (isOut)
                    {
                        progress = Curve(t, 0.2f, 1f, 0.6f, 1f, 1f, 0f);
                        phase = 1f;
                    }
                    else
                    {
                        progress = Curve(t, 0f, 0f, 0.4f, 1f, 0.8f, 1f);
                    }
                    break;

                case Family.VerSwipeBtoT:
                    // TweenColor 0.83922 -> 0.43529: in (0:0, .4:.4, 1:.4), out (0:.4, .6:.4, 1:1),
                    // full 2.0 s (0:0, .2:.4, .8:.4, 1:1). The shader maps 0..1 onto 0..0.4 / 0.4..1.
                    if (full)
                    {
                        progress = Curve(t, 0f, 0f, 0.2f, 1f, 0.8f, 1f, 1f, 0f);
                        phase = t < 0.5f ? 0f : 1f;
                    }
                    else if (isOut)
                    {
                        progress = Curve(t, 0f, 1f, 0.6f, 1f, 1f, 0f);
                        phase = 1f;
                    }
                    else
                    {
                        progress = Curve(t, 0f, 0f, 0.4f, 1f, 1f, 1f);
                    }
                    break;

                case Family.Noise:
                    // TweenColor alpha 0.78431 -> 0.50196 (shader side), curve in (0:0, .5:1, 1:1),
                    // out (0:1, .5:1, 1:0). The full prefab tweens 1.0 -> 0.50196 with (0, .5:1, 1:0);
                    // re-expressed on the 0.78431 -> 0.50196 scale (values < 0 stay fully clear).
                    if (full)
                    {
                        var f = Curve(t, 0f, 0f, 0.5f, 1f, 1f, 0f);
                        var alpha = Mathf.Lerp(1f, NoiseAlphaCovered, f);
                        progress = (NoiseAlphaClear - alpha) / (NoiseAlphaClear - NoiseAlphaCovered);
                    }
                    else if (isOut)
                    {
                        progress = Curve(t, 0f, 1f, 0.5f, 1f, 1f, 0f);
                    }
                    else
                    {
                        progress = Curve(t, 0f, 0f, 0.5f, 1f, 1f, 1f);
                    }
                    break;

                case Family.SwipeM:
                    // The Out billboards close toward the centre; the In billboards move apart.
                    offset = SwipeMDisplacement(mode > 100.5f, t);
                    progress = 0.5f;
                    break;

                case Family.TimePass:
                    // CustomDataModule vector0_1: in (0:0, 1:1), out (0:1, 1:0); no official full
                    // prefab, so "full" plays in then out.
                    if (full)
                    {
                        progress = Curve(t, 0f, 0f, 0.5f, 1f, 1f, 0f);
                    }
                    else if (isOut)
                    {
                        progress = Curve(t, 0f, 1f, 1f, 0f);
                    }
                    else
                    {
                        progress = Curve(t, 0f, 0f, 1f, 1f);
                    }
                    break;
            }

            material = material ?? transitionMaterial;
            material.SetFloat(ProgressProp, progress);
            material.SetFloat(PhaseProp, phase);
            material.SetFloat(OpacityProp, opacity);
            material.SetFloat(OffsetProp, offset);
        }

        private const float NoiseAlphaClear = 0.78431f;
        private const float NoiseAlphaCovered = 0.50196f;

        /// <summary>
        /// Zero-allocation evaluation of a Unity AnimationCurve whose keys all have zero tangents
        /// (what every official transition tween ships with): constant before the first / after the
        /// last key, cubic Hermite ease-in-out (smoothstep) between keys.
        /// </summary>
        private static float SmoothSegment(float t, float t0, float v0, float t1, float v1)
        {
            var span = t1 - t0;
            var s = span > 1e-6f ? (t - t0) / span : 1f;
            return Mathf.Lerp(v0, v1, s * s * (3f - 2f * s));
        }

        private static float Curve(float t, float t0, float v0, float t1, float v1)
        {
            if (t <= t0) return v0;
            if (t >= t1) return v1;
            return SmoothSegment(t, t0, v0, t1, v1);
        }

        private static float Curve(float t, float t0, float v0, float t1, float v1, float t2, float v2)
        {
            if (t <= t0) return v0;
            if (t <= t1) return SmoothSegment(t, t0, v0, t1, v1);
            if (t <= t2) return SmoothSegment(t, t1, v1, t2, v2);
            return v2;
        }

        private static float Curve(float t, float t0, float v0, float t1, float v1, float t2, float v2, float t3, float v3)
        {
            if (t <= t0) return v0;
            if (t <= t1) return SmoothSegment(t, t0, v0, t1, v1);
            if (t <= t2) return SmoothSegment(t, t1, v1, t2, v2);
            if (t <= t3) return SmoothSegment(t, t2, v2, t3, v3);
            return v3;
        }

        // ------------------------------------------------------------------ HorSwipe_M motion

        // Official particle data (UI_FX_HorSwipe_M_In / _Out, Pos scale 100, lifetime 1.5 s):
        //   In : velocity x = +/-40 (x100 = 4000 units/s), speedModifier keys
        //        (0.0089, 0), (0.1087, 1, inTangent = inf -> stepped), (1.0, 0.0900); tangents
        //        -0.1663 / -0.2118 / 0.
        //   Out: velocity x = -/+40, speedModifier x1.3, keys (0.0516, 1, -0.4865), (0.4179, 0, -4.6433).
        // Integrate completed particle substeps using the speedModifier at each step's left endpoint.
        // ParticleSystem.Simulate(1/240, false, false, false) gave an Out rest distance of 795.58
        // logical units (795.58061 by left-endpoint integration, 806.41394 by trapezoidal integration).
        private const float SwipeMLifetime = 1.5f;
        private const float SwipeMSpeedUnits = 4000f;
        private const float SwipeMMaxStep = 0.030f;
        private const int SwipeMTableSize = 129;

        private static readonly Dictionary<int, (float[] In, float[] Out)> SwipeMTables =
            new Dictionary<int, (float[], float[])>();

        private static (float[] In, float[] Out) SwipeMTablesForRate(int fps)
        {
            // Live frames can jitter. Use the calibrated 60 Hz clock throughout live playback
            // so a late frame cannot retroactively change a half-transition's travel.
            float delta = fps > 0 ? 1f / fps : 1f / 60f;
            float step = delta <= SwipeMMaxStep ? delta : delta / Mathf.Ceil(delta / SwipeMMaxStep);
            int key = BitConverter.SingleToInt32Bits(step);
            if (!SwipeMTables.TryGetValue(key, out var tables))
            {
                tables = (BuildDisplacementTable(SpeedModifierIn, 1f, step),
                    BuildDisplacementTable(SpeedModifierOut, 1.3f, step));
                SwipeMTables.Add(key, tables);
            }
            return tables;
        }

        /// <summary>Band-centre distance from the screen centre, in screen heights.</summary>
        private static float SwipeMDisplacement(bool outHalf, float t)
        {
            var tables = SwipeMTablesForRate(VideoExportController.ExportFrameRate);
            var table = outHalf ? tables.Out : tables.In;
            var x = Mathf.Clamp01(t) * (SwipeMTableSize - 1);
            var i = Mathf.Min((int)x, SwipeMTableSize - 2);
            var travel = Mathf.Lerp(table[i], table[i + 1], x - i);
            var height = OfficialScenarioSpace.Reference16x9LogicalHeight;
            // Initial band centres come from the particle prefab's m_Pivot.y × 2500.
            return outHalf ? 3000f / height - travel : 750f / height + travel;
        }

        private static float[] BuildDisplacementTable(Func<float, float> speedModifier, float scalar, float particleStep)
        {
            float stepNorm = particleStep / SwipeMLifetime;
            var table = new float[SwipeMTableSize];
            var unitsPerScreenHeight = OfficialScenarioSpace.Reference16x9LogicalHeight;
            var perStep = SwipeMSpeedUnits * scalar * particleStep / unitsPerScreenHeight;
            var sum = 0f;
            var step = 0;
            for (var cell = 1; cell < SwipeMTableSize; cell++)
            {
                var s = (float)cell / (SwipeMTableSize - 1);
                var completedSteps = Mathf.FloorToInt(s / stepNorm);
                for (; step < completedSteps; step++)
                    sum += speedModifier(step * stepNorm);
                table[cell] = sum * perStep;
            }
            return table;
        }

        private static float SpeedModifierIn(float s)
        {
            const float k1 = 0.10869172f;
            if (s < k1) return 0f; // first key 0, then a stepped (inTangent = inf) jump to 1
            return Hermite(s, k1, 1f, -0.21182440f, 1f, 0.08995628f, 0f);
        }

        private static float SpeedModifierOut(float s)
        {
            const float k0 = 0.05162441f;
            const float k1 = 0.41789055f;
            if (s <= k0) return 1f;
            if (s >= k1) return 0f;
            return Hermite(s, k0, 1f, -0.48648521f, k1, 0f, -4.64331722f);
        }

        /// <summary>Unity's keyframe Hermite between (t0, v0, outTangent m0) and (t1, v1, inTangent m1).</summary>
        private static float Hermite(float t, float t0, float v0, float m0, float t1, float v1, float m1)
        {
            var dt = t1 - t0;
            if (dt <= 1e-6f) return v1;
            var s = Mathf.Clamp01((t - t0) / dt);
            var s2 = s * s;
            var s3 = s2 * s;
            var h00 = 2f * s3 - 3f * s2 + 1f;
            var h10 = s3 - 2f * s2 + s;
            var h01 = -2f * s3 + 3f * s2;
            var h11 = s3 - s2;
            return h00 * v0 + h10 * dt * m0 + h01 * v1 + h11 * dt * m1;
        }

        // ------------------------------------------------------------------ overlay / material

        private void EnsureOverlayAndMaterial()
        {
            circle.Retry();
            swipe.Retry();
            noise.Retry();
            timePass.Retry();
            if (transitionMaterial == null)
            {
                var shader = Resources.Load<Shader>("ArisStudioTransition")
                    ?? Shader.Find("Hidden/ArisStudio/Transition");
                if (shader != null)
                {
                    transitionMaterial = new Material(shader)
                    {
                        name = "ArisStudioTransitionMaterial",
                        hideFlags = HideFlags.HideAndDontSave
                    };
                    transitionMaterial.SetFloat(ProgressProp, 0f);
                    transitionMaterial.SetColor(ColorProp, Color.black);
                    transitionMaterial.SetFloat(PhaseProp, 0f);
                    transitionMaterial.SetFloat(OpacityProp, 1f);
                    transitionMaterial.SetFloat(OffsetProp, 0f);
                    transitionMaterial.SetFloat(RefHeightProp, OfficialScenarioSpace.Reference16x9LogicalHeight);
                    BindOfficialTextures(transitionMaterial);
                    UpdateAspect();
                }
            }

            if (transitionOverlay == null)
            {
                var frontSideGo = GameObject.Find("FrontSide");
                if (frontSideGo == null) return;

                frontSideTransform = frontSideGo.transform;
                menuTransform = frontSideTransform.Find("Menu");

                var existing = frontSideTransform.Find("TransitionOverlay");
                if (existing != null)
                {
                    transitionOverlay = existing.gameObject;
                    overlayRawImage = transitionOverlay.GetComponent<RawImage>() ?? transitionOverlay.AddComponent<RawImage>();
                }
                else
                {
                    transitionOverlay = new GameObject(
                        "TransitionOverlay",
                        typeof(RectTransform),
                        typeof(CanvasRenderer),
                        typeof(RawImage));
                    transitionOverlay.transform.SetParent(frontSideTransform, false);

                    var rt = transitionOverlay.GetComponent<RectTransform>();
                    rt.anchorMin = Vector2.zero;
                    rt.anchorMax = Vector2.one;
                    rt.offsetMin = Vector2.zero;
                    rt.offsetMax = Vector2.zero;

                    overlayRawImage = transitionOverlay.GetComponent<RawImage>();
                }

                overlayRawImage.color = Color.white;
                overlayRawImage.raycastTarget = false;
                overlayRawImage.uvRect = new Rect(0f, 0f, 1f, 1f);
                if (transitionMaterial != null)
                {
                    overlayRawImage.material = transitionMaterial;
                }

                PositionBeforeMenu(transitionOverlay);
                transitionOverlay.SetActive(false);
            }
            else if (overlayRawImage != null && transitionMaterial != null && overlayRawImage.material != transitionMaterial)
            {
                overlayRawImage.material = transitionMaterial;
            }
        }

        internal void SetDataPath(string root)
        {
            circle.Load(root, RefreshTextures);
            swipe.Load(root, RefreshTextures);
            noise.Load(root, RefreshTextures);
            timePass.Load(root, RefreshTextures);
        }

        private void RefreshTextures()
        {
            BindOfficialTextures(transitionMaterial);
            BindOfficialTextures(stagedMaterial);
        }

        private void BindOfficialTextures(Material material)
        {
            if (material == null) return;
            BindTexture(material, CircleTexProp, HasCircleTexProp, circle.Texture);
            BindTexture(material, SwipeTexProp, HasSwipeTexProp, swipe.Texture);
            BindTexture(material, NoiseTexProp, HasNoiseTexProp, noise.Texture);
            BindTexture(material, TimePassTexProp, HasTimePassTexProp, timePass.Texture);
        }

        private static void BindTexture(Material material, int texProp, int hasProp, Texture2D texture)
        {
            material.SetTexture(texProp, texture);
            material.SetFloat(hasProp, texture != null ? 1f : 0f);
        }

        private void PositionBeforeMenu(GameObject overlay)
        {
            if (overlay == null || frontSideTransform == null) return;
            if (menuTransform == null)
            {
                menuTransform = frontSideTransform.Find("Menu");
            }
            if (menuTransform == null) return;

            var targetIdx = overlay.transform.GetSiblingIndex();
            var menuIdx = menuTransform.GetSiblingIndex();
            overlay.transform.SetSiblingIndex(targetIdx < menuIdx ? menuIdx - 1 : menuIdx);
        }

        private static float ResolveCurrentAspect()
        {
            var cam = Camera.main;
            if (cam != null && cam.aspect > 0.001f)
            {
                return cam.aspect;
            }
            return Screen.height > 0 ? (float)Screen.width / Screen.height : 16f / 9f;
        }

        private void UpdateAspect()
        {
            if (transitionMaterial == null) return;
            transitionMaterial.SetFloat(AspectProp, ResolveCurrentAspect());
        }

        private void StopActiveTransition()
        {
            activeOwnedByBridge = false;
            if (activeCoroutine != null)
            {
                StopCoroutine(activeCoroutine);
                activeCoroutine = null;
            }
            FinishTransition(Result.Cancelled);
        }

        private void FinishTransition(Result result)
        {
            var callback = onCompleted;
            DetachCompletion();
            callback?.Invoke(result);
        }

        private static bool TryParseOfficialTransition(string token, out float mode, out string defaultDirection)
        {
            mode = 0f;
            defaultDirection = "full";
            if (string.IsNullOrEmpty(token)) return false;

            var key = token;
            if (key.StartsWith("ui_fx_", StringComparison.Ordinal))
            {
                key = key.Substring("ui_fx_".Length);
            }

            switch (key)
            {
                case "circletransition":
                    mode = 0f;
                    defaultDirection = "full";
                    return true;
                case "circletransition_in":
                    mode = 0f;
                    defaultDirection = "in";
                    return true;
                case "circletransition_out":
                    mode = 0f;
                    defaultDirection = "out";
                    return true;
                case "horswipe_ltor":
                    mode = 1f;
                    defaultDirection = "full";
                    return true;
                case "horswipe_ltor_in":
                    mode = 1f;
                    defaultDirection = "in";
                    return true;
                case "horswipe_ltor_out":
                    mode = 1f;
                    defaultDirection = "out";
                    return true;
                case "horswipe_rtol":
                    mode = 2f;
                    defaultDirection = "full";
                    return true;
                case "horswipe_rtol_in":
                    mode = 2f;
                    defaultDirection = "in";
                    return true;
                case "horswipe_rtol_out":
                    mode = 2f;
                    defaultDirection = "out";
                    return true;
                case "horswipe_m":
                case "horswipe_m_in":
                case "swipem":
                case "swipem_in":
                    mode = 100f;
                    defaultDirection = "in";
                    return true;
                case "horswipe_m_out":
                case "swipem_out":
                    mode = 101f;
                    defaultDirection = "out";
                    return true;
                // _Mode 4: covers bottom -> top (UI_FX_VerSwipe_BtoT)
                case "verswipe_btot":
                    mode = 4f;
                    defaultDirection = "full";
                    return true;
                case "verswipe_btot_in":
                    mode = 4f;
                    defaultDirection = "in";
                    return true;
                case "verswipe_btot_out":
                    mode = 4f;
                    defaultDirection = "out";
                    return true;
                // _Mode 3: covers top -> bottom (UI_FX_VerSwipe_TtoB)
                case "verswipe_ttob":
                    mode = 3f;
                    defaultDirection = "full";
                    return true;
                case "verswipe_ttob_in":
                    mode = 3f;
                    defaultDirection = "in";
                    return true;
                case "verswipe_ttob_out":
                    mode = 3f;
                    defaultDirection = "out";
                    return true;
                case "noisetransition":
                    mode = 5f;
                    defaultDirection = "full";
                    return true;
                case "noisetransition_in":
                    mode = 5f;
                    defaultDirection = "in";
                    return true;
                case "noisetransition_out":
                    mode = 5f;
                    defaultDirection = "out";
                    return true;
                case "timepass_in":
                    mode = 102f;
                    defaultDirection = "in";
                    return true;
                case "timepass_out":
                    mode = 103f;
                    defaultDirection = "out";
                    return true;
                default:
                    return false;
            }
        }

        private static bool TryParseColor(string token, out Color color)
        {
            if (string.IsNullOrEmpty(token))
            {
                color = Color.black;
                return false;
            }

            switch (token.ToLowerInvariant())
            {
                case "black":
                    color = Color.black;
                    return true;
                case "white":
                    color = Color.white;
                    return true;
                case "red":
                    color = Color.red;
                    return true;
                case "blue":
                    color = Color.blue;
                    return true;
                case "green":
                    color = Color.green;
                    return true;
                case "yellow":
                    color = Color.yellow;
                    return true;
                default:
                    return ColorUtility.TryParseHtmlString(token, out color);
            }
        }

        private static readonly Regex DurationArgument = new Regex(
            @"^[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:e[+-]?[0-9]+)?$|^[+-]?(?:infinity|nan)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static bool TryParseFloat(string s, out float value)
        {
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }

    // One owned texture per slot. Only the fixed filenames below are reachable.
    internal sealed class EffectPng : IDisposable
    {
        internal enum Asset
        {
            FX_TEX_Gra_L_01_clamp, FX_TEX_Gra_L_02h, FX_TEX_Transition_Ball_Alp,
            FX_TEX_Transition_G, FX_TEX_Transition_Noise, Spine_boke_00, Spine_boke_04, Spine_TEX_Star_02,
            Scenario_Complete,
            Scenario_Title_Frame, Scenario_Title_Deco, Scenario_Frame_Black, FX_TEX_Gra_W_Line_01, FX_TEX_Triangle_02,
            Common_AutoBg, Common_AutoTimer, Common_AutoTimerBg, Common_Bg_Raius10px,
            Common_Bg_Raius20px, Common_Bg_Raius5px_Shadow, Common_Btn_BG, Common_Btn_Circle_W,
            Common_Btn_Normal_Y_S_Pt, Common_FrameBg, Common_Gradient, Common_Graph_Tail,
            Common_Icon_Close, Common_Line_Dot, Common_List_Inbox, Common_Log_Icon,
            Common_MailBox_NormalBg, Common_Option_Sound_Full, Common_Popup_Bg, Common_Skip_Icon,
            Common_Top_Option_Btn, Common_UIHide_Icon, FX_TEX_Gra_W_06b, Scenario_SelectionGroup_Deco
        }

        // Official NGUI border in Unity order (left, bottom, right, top).
        private static readonly Vector4 TitleBorder = new Vector4(84f, 86f, 84f, 82f);
        private readonly Asset asset;
        private string root;
        private Action refresh;
        private UnityWebRequest pending;
        private float retryAt;
        internal Texture2D Texture { get; private set; }
        internal bool NeedsRetry => Texture == null || fromPublic;
        private bool fromPublic;

        internal EffectPng(Asset asset) => this.asset = asset;

        internal void Load(string dataRoot, Action changed)
        {
            if (root != dataRoot)
            {
                Dispose();
                root = dataRoot;
                changed();
            }
            refresh = changed;
            retryAt = 0;
            Retry();
        }

        internal void Retry()
        {
            if (!NeedsRetry || pending != null || string.IsNullOrWhiteSpace(root) ||
                Time.realtimeSinceStartup < retryAt) return;
            // Staged rendering can enter here every frame. Never cache a failure permanently.
            retryAt = Time.realtimeSinceStartup + 3f;
            try
            {
                if (!SafePathResolver.IsHttpRoot(root) &&
                    !System.IO.Path.IsPathRooted(SafePathResolver.StripFileUriPrefix(root))) return;
                var effectDir = root.Trim().TrimEnd('/', '\\') + "/Effect";
                if (!SafePathResolver.TryResolveMedia(effectDir, $"{asset}.png",
                        out var uri, out var local, out _, out var fallback)) return;
                if (local != null)
                {
                    // An installed pack can supersede a visible Public sprite on retry.
                    if (fallback && fromPublic) return;
                    if (System.IO.File.Exists(local)) Decode(System.IO.File.ReadAllBytes(local), fallback);
                    return;
                }

                var request = UnityWebRequest.Get(uri);
                pending = request;
                request.redirectLimit = 0;
                request.timeout = 15;
                request.SendWebRequest().completed += _ => Complete(request);
            }
            catch (Exception)
            {
                CancelRequest();
            }
        }

        private void Complete(UnityWebRequest request)
        {
            // Identity also distinguishes A -> B -> A while the first A is in flight.
            if (!ReferenceEquals(request, pending)) return;
            pending = null;
            using (request)
            {
                if (request.result == UnityWebRequest.Result.Success)
                    Decode(request.downloadHandler.data);
            }
        }

        private static readonly byte[] PngHeader = { 137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82 };
        private static readonly byte[] PngEnd = { 0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130 };

        private void Decode(byte[] bytes, bool fallback = false)
        {
            // Reject HTML responses and truncated PNGs before invoking the native decoder.
            if (bytes == null || bytes.Length < 45 ||
                !bytes.AsSpan().StartsWith(PngHeader) || !bytes.AsSpan().EndsWith(PngEnd)) return;
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, false);
            try
            {
                // TextArea samples just the centre row to rotate the horizontal gradient.
                if (!texture.LoadImage(bytes, asset != Asset.Common_Gradient)) return;
                if (asset == Asset.Common_Gradient && texture.width < 2) return;
                // A sliced title needs a positive center. Leave the slot empty so a replacement can be retried.
                if (asset == Asset.Scenario_Title_Frame &&
                    (texture.width <= TitleBorder.x + TitleBorder.z || texture.height <= TitleBorder.y + TitleBorder.w))
                    return;
                texture.name = asset.ToString();
                texture.filterMode = FilterMode.Bilinear;
                texture.wrapMode = asset == Asset.FX_TEX_Transition_Noise
                    ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
                if (Texture != null) UnityEngine.Object.Destroy(Texture);
                Texture = texture;
                fromPublic = fallback;
            }
            catch (Exception) { return; }
            finally
            {
                if (Texture != texture) UnityEngine.Object.Destroy(texture);
            }
            refresh();
        }

        // The caller owns the sprite and drops it on the root-change notification.
        internal Sprite GetOrCreateSprite(ref Sprite cached)
        {
            Retry();
            if (cached != null || Texture == null) return cached;
            var rect = new Rect(0f, 0f, Texture.width, Texture.height);
            var pivot = new Vector2(0.5f, 0.5f);
            cached = asset == Asset.Scenario_Title_Frame
                ? Sprite.Create(Texture, rect, pivot, 100f, 0, SpriteMeshType.FullRect, TitleBorder)
                : Sprite.Create(Texture, rect, pivot, 100f);
            return cached;
        }

        private void CancelRequest()
        {
            var request = pending;
            pending = null;
            if (request == null) return;
            request.Abort();
            request.Dispose();
        }

        public void Dispose()
        {
            CancelRequest();
            if (Texture != null) UnityEngine.Object.Destroy(Texture);
            Texture = null;
            fromPublic = false;
            root = null;
            refresh = null;
        }
    }
}
