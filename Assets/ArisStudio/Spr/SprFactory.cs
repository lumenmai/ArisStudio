using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using ArisStudio.Core;
using Aris.Compiler;
using ArisStudio.ScreenEffect;
using Spine;
using Spine.Unity;
using UnityEngine;
using UnityEngine.Networking;

namespace ArisStudio.Spr
{
    public class SprFactory : MonoBehaviour, ISnappableStageModule
    {
        private const string AssetRegistryScope = "Spr";

        public DebugConsole debugConsole;
        public Material defMaterial, commMaterial;

        private GameObject sprBaseGo;

        private string sprDataPath, charDataPath;
        private PortraitIndex portraitIndex;
        private readonly Dictionary<string, string> extraCharacterFolders = new Dictionary<string, string>();
        private readonly CharacterOffsets characterOffsets = new CharacterOffsets();

        // 官方 Spine 缩放：0.01 * 111 * WorldUnitsPerPixel = 1 / 75 = 0.013333333f
        private const float SprScale = 0.01f * 111f * OfficialScenarioSpace.WorldUnitsPerPixel;

        // UIScenarioNew/Spine UIPanel: _audit/uiscenarionew_full_audit.json:15440,15464 = 3080.
        // UIScenarioNew.txt:3808 sets addedRenderQueue = 0Ah; Start:179-184 adds it to startingRenderQueue.
        private const int SpinePanelQueue = 3080 + 10;
        private const int FrontSideMinSortingOrder = 2000;

        Dictionary<string, GameObject> ssList = new Dictionary<string, GameObject>();
        private readonly Dictionary<string, string> idToAssetName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // AS addresses an instance by ID. A named entrance can rebind that ID to a new
        // controller; showing one asset in two slots therefore requires two instance IDs.
        private readonly Dictionary<string, int> controllerTargets = new Dictionary<string, int>();
        // AS layers affect portraits only. Keep the official queue independent from
        // the material queue used to resolve overrides and exact ties.
        private readonly Dictionary<string, float> portraitLayers = new Dictionary<string, float>();
        private readonly Dictionary<string, (int queue, int first)> portraitOrder = new Dictionary<string, (int, int)>();
        private int nextEntrance;
        private readonly List<(SprState state, float z, int queue, int first)> drawList =
            new List<(SprState, float, int, int)>();
        // Characters that moved off their bound source slot via move/movex/pos/x.
        // If another character later enters that vacated slot, ownership transfers without evicting them.
        private readonly HashSet<string> movedAwayFromSlot = new HashSet<string>();
        // Preserves logical row (1 = front, 32 = back) after a vacated slot's ownership transfers,
        // so group hides (`hideD front`/`hideD back`) and same-beat planning keep matching the original row.
        private readonly Dictionary<string, int> displacedRows = new Dictionary<string, int>();
        // Explicit slot moves change selector membership independently of ownership, Q and visual scale.
        private readonly Dictionary<string, int> movedRows = new Dictionary<string, int>();
        private int SelectorRow(string id, int source) => movedRows.TryGetValue(id, out var row) ? row : source;
        // A hidden preset is not a claim on the live controller.
        private readonly Dictionary<string, string> presetSlots = new Dictionary<string, string>();
        private static readonly bool TraceQueues = Array.IndexOf(Environment.GetCommandLineArgs(), "--trace-portrait-queues") >= 0;
        private sealed class PortraitLoad
        {
            internal bool Showing;
            internal float? BaseX, BaseY;
            internal void Cancel()
            {
                Showing = false;
                BaseX = BaseY = null;
                Commands.Clear();
            }
            internal readonly List<Action<GameObject>> Commands = new List<Action<GameObject>>();
        }

        private readonly Dictionary<string, PortraitLoad> loading = new Dictionary<string, PortraitLoad>();
        private bool frontSideSortingEnsured;
        // Dictionary<string, GameObject> charList = new Dictionary<string, GameObject>();

        List<string> showList = new List<string>();
        // 已被显式定位（槽位/坐标/移动/滑入目标/排位结果）的角色；未定位者在 ApplyLayout 中排到最后
        private readonly HashSet<string> positionedSprites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool autoLayoutEnabled = false;
        private float autoLayoutSpeed = 0f;

        // 官方 UIScenarioNew 槽位坐标 (2960x1440 Constraint.Fit -> 16:9 1665px * WorldUnitsPerPixel = 20/1665)
        private const float SlotF1X = -925f * OfficialScenarioSpace.WorldUnitsPerPixel;
        private const float SlotF2X = -435f * OfficialScenarioSpace.WorldUnitsPerPixel;
        private const float SlotF3X = 0f;
        private const float SlotF4X = 435f * OfficialScenarioSpace.WorldUnitsPerPixel;
        private const float SlotF5X = 925f * OfficialScenarioSpace.WorldUnitsPerPixel;
        private const float SlotB1X = -535f * OfficialScenarioSpace.WorldUnitsPerPixel;
        private const float SlotB2X = 0f;
        private const float SlotB3X = 535f * OfficialScenarioSpace.WorldUnitsPerPixel;
        private const float SlotFrontScale = ScenarioVocabulary.SlotFrontScale;
        private const float SlotBackScale = ScenarioVocabulary.SlotBackScale;
        private const float NonSpeakerBrightness = 0.41f;

        // Automatic layout changes only horizontal positioning.
        private static readonly float[] Layout1X = { SlotF3X };
        private static readonly float[] Layout2X = { SlotF2X, SlotF4X };
        private static readonly float[] Layout3X = { SlotF1X, SlotF3X, SlotF5X };
        private static readonly float[] Layout4X = { SlotF1X, SlotF2X, SlotF4X, SlotF5X };
        private static readonly float[] Layout5X = { SlotF1X, SlotF2X, SlotF3X, SlotF4X, SlotF5X };

        private void Start()
        {
            sprBaseGo = GameObject.Find("SprBase").gameObject;
            EnsureFrontSideCanvasAboveCharacters();
        }

        private void OnDestroy()
        {
            StopAllCoroutines();
            RuntimeAssetRegistry.Shared.ClearScope(AssetRegistryScope);
        }

        public bool HasActiveTransition
        {
            get
            {
                foreach (var kv in ssList)
                {
                    var sprGo = kv.Value;
                    if (sprGo == null) continue;

                    var sprState = sprGo.GetComponent<SprState>();
                    if (sprState != null && sprState.HasActiveTransition) return true;

                    var sprMove = sprGo.GetComponent<SprMove>();
                    if (sprMove != null && sprMove.HasActiveTransition) return true;

                    var sprAnim = sprGo.GetComponent<SprAnimation>();
                    if (sprAnim != null && sprAnim.HasActiveTransition) return true;
                }

                return false;
            }
        }

        internal void SnapPreviewMove(string id) => VisitPreviewMove(id, move => move.SnapTransitionsToEnd());

        internal void ReplayDeparture(string id)
        {
            VisitPreviewMove(id, move => move.HoldDeparturePosition());
            SprCommand($"spr hideD {CommandTokenizer.TargetToken(id)}");
        }

        internal void AdvancePreviewShakes(float seconds)
        {
            void Advance(GameObject go)
            {
                var move = go.GetComponent<SprMove>();
                if (move == null) return;
                if (float.IsInfinity(seconds)) move.StopShakes();
                else
                {
                    move.AdvanceRandomShake(seconds);
                    move.AdvanceAxes(seconds);
                }
            }
            foreach (var go in ssList.Values) if (go != null) Advance(go);
            foreach (var request in loading.Values) request.Commands.Add(Advance);
        }

        internal void AdvancePreviewMoves(float seconds)
        {
            foreach (var go in ssList.Values)
                if (go != null) go.GetComponent<SprMove>()?.AdvanceMovement(seconds);
            foreach (var request in loading.Values)
                request.Commands.Add(go => go.GetComponent<SprMove>()?.AdvanceMovement(seconds));
        }

        private void VisitPreviewMove(string id, Action<SprMove> visit)
        {
            void Apply(GameObject sprite)
            {
                var move = sprite.GetComponent<SprMove>();
                if (move != null) visit(move);
            }

            if (TryResolveBatchTargets(id, out var group, out _))
            {
                foreach (var member in group) VisitPreviewMove(member, visit);
                return;
            }
            if (ssList.TryGetValue(id, out var go) && go != null)
                Apply(go);
            else if (loading.TryGetValue(id, out var request))
                request.Commands.Add(Apply);
        }

        // Visual replay settles a hide immediately. The Spine controller,
        // however, keeps ticking up to (but not including) the fade's last
        // frame. These clocks only exist while rebuilding explicit waits.
        private readonly Dictionary<GameObject, float> replayFades = new Dictionary<GameObject, float>();
        private readonly HashSet<GameObject> replayActivations = new HashSet<GameObject>();

        internal bool ReplayingKnownTime { get; set; }
        internal bool ReplayLayoutMoving { get; private set; }
        internal bool AutoLayoutMoves => autoLayoutEnabled && autoLayoutSpeed > 0f;

        internal void EndAnimationReplay()
        {
            var fps = VideoExportController.ExportFrameRate;
            if (fps > 0)
                foreach (var go in replayActivations)
                    if (go != null && go.activeInHierarchy)
                        go.GetComponent<SprState>()?.CompensateActivationTick(1f / fps);
            if (ReplayingKnownTime)
                foreach (var go in ssList.Values)
                    if (go != null) go.GetComponent<SprState>()?.EndBaseReplay();
            ReplayingKnownTime = false;
            ReplayLayoutMoving = false;
            replayActivations.Clear();
            replayFades.Clear();
        }

        internal void ReplayVisibility(string id, bool show, bool afterUpdate)
        {
            void Mark(string key)
            {
                if (!ssList.TryGetValue(key, out var go) || go == null) return;
                bool fading = replayFades.Remove(go);
                if (!show) replayActivations.Remove(go);
                else if (!go.activeInHierarchy && !fading && !afterUpdate) replayActivations.Add(go);
            }
            if (TryResolveBatchTargets(id, out var targets, out var all))
            {
                // A fading free-position actor has already left showList.
                // A real actor named "all" still takes precedence.
                IEnumerable<string> members = all && !show ? ssList.Keys : targets;
                foreach (var member in members) Mark(member);
            }
            else Mark(id);
        }

        internal void ReplayHide(string id, bool knownTime)
        {
            // Capture group membership before hide removes it from the visible list.
            // Finish only this fade. Scale and lighting have their own timers.
            IEnumerable<string> members = new[] { id };
            if (TryResolveBatchTargets(id, out var targets, out var all))
                members = all ? ssList.Keys : targets;
            SprCommand($"spr hide {CommandTokenizer.TargetToken(id)}");
            foreach (var member in members)
            {
                if (ssList.TryGetValue(member, out var go) && go != null &&
                    (go.activeSelf || replayFades.ContainsKey(go)))
                {
                    if (knownTime)
                    {
                        var rate = VideoExportController.ExportFrameRate;
                        replayFades[go] = rate <= 0 ? PortraitFade.Duration :
                            (ScenarioAdvanceRules.ReplayDelayFrames(PortraitFade.Duration, rate) - 1f) / rate;
                    }
                    go.GetComponent<SprState>()?.SnapTransitionToEnd();
                }
            }
        }

        public void SnapActiveTransitionsToEnd()
        {
            var snapshot = new List<GameObject>(ssList.Count);
            foreach (var kv in ssList)
            {
                if (kv.Value != null)
                {
                    snapshot.Add(kv.Value);
                }
            }

            for (var i = 0; i < snapshot.Count; i++)
            {
                var sprGo = snapshot[i];
                if (sprGo == null) continue;

                // 先收口动作（含 falldown 自动隐藏结算），再收口移动/侧滑/特写，最后收口淡入淡出
                var sprAnim = sprGo.GetComponent<SprAnimation>();
                if (sprAnim != null && sprAnim.HasActiveTransition)
                {
                    sprAnim.SnapAnimationToEnd();
                }

                var sprMove = sprGo.GetComponent<SprMove>();
                if (sprMove != null && sprMove.HasActiveTransition)
                {
                    sprMove.SnapTransitionsToEnd();
                }

                var sprState = sprGo.GetComponent<SprState>();
                if (sprState != null && sprState.HasActiveTransition)
                {
                    sprState.SnapTransitionToEnd();
                }
            }
        }

        public void SetSprDataPath(string rootPath)
        {
            if (SafePathResolver.IsHttpRoot(rootPath))
            {
                var trimmed = rootPath.Trim().TrimEnd('/');
                sprDataPath = $"{trimmed}/Spr";
                charDataPath = $"{trimmed}/Character";
            }
            else
            {
                var localRoot = SafePathResolver.StripFileUriPrefix(rootPath);
                sprDataPath = Path.Combine(localRoot, "Spr");
                charDataPath = Path.Combine(localRoot, "Character");
            }

            portraitIndex = null;
            ScenarioAnimationLibrary.SetDataRoot(rootPath);
            OldEmoticonScript.SetEmoticonDataPath(rootPath);
        }

        // ReSharper disable Unity.PerformanceAnalysis
        public void Initialize()
        {
            // Do not StopAllCoroutines() here: active portrait loaders check IsScopeVersionCurrent
            // on resume and cleanly dispose temporary Texture2D/UnityWebRequest handles.
            RuntimeAssetRegistry.Shared.ClearScope(AssetRegistryScope);

            foreach (var sprName in ssList)
            {
                if (sprName.Value == null) continue;
                var root = sprName.Value.transform.parent != null
                    ? sprName.Value.transform.parent.gameObject
                    : sprName.Value;
                RuntimeAssetRegistry.DestroyUnityObject(root);
            }

            portraitIndex = null;
            ssList.Clear();
            idToAssetName.Clear();
            extraCharacterFolders.Clear();
            controllerTargets.Clear();
            portraitLayers.Clear();
            portraitOrder.Clear();
            nextEntrance = 0;
            movedAwayFromSlot.Clear();
            displacedRows.Clear();
            movedRows.Clear();
            presetSlots.Clear();
            loading.Clear();
            showList.Clear();
            positionedSprites.Clear();
            autoLayoutEnabled = false;
            autoLayoutSpeed = 0f;
        }

        private void EnsureFrontSideCanvasAboveCharacters()
        {
            if (frontSideSortingEnsured) return;
            var frontSideGo = GameObject.Find("FrontSide");
            if (frontSideGo == null) return;

            var frontCanvas = frontSideGo.GetComponent<Canvas>();
            if (frontCanvas != null && frontCanvas.sortingOrder < FrontSideMinSortingOrder)
            {
                frontCanvas.sortingOrder = FrontSideMinSortingOrder;
            }
            frontSideSortingEnsured = true;
        }

        internal sealed class PortraitEntry
        {
            internal readonly int Mask;
            internal readonly int Order;
            internal readonly int Line;
            // A group and a single-slot entry may both address the same instance. Keep
            // their first-key order even if a repeated declaration appears later in the beat.
            internal readonly Dictionary<string, (int target, int order)> Applied;
            internal PortraitEntry(int mask, int order, int line, Dictionary<string, (int, int)> applied)
            {
                Mask = mask;
                Order = order;
                Line = line;
                Applied = applied;
            }
        }

        private static int GroupMask(string token)
        {
            switch (token.ToLowerInvariant())
            {
                case "all": case "#all": return 255;
                case "front": case "all_front": return 31;
                case "back": case "all_back": return 224;
                default: return 0;
            }
        }

        internal static bool IsEntrance(string verb) =>
            verb == "show" || verb == "showd" || verb == "al" || verb == "ar";

        // Reserve all valid target keys before dispatch (including actions skipped by seek,
        // group hide on empty slots, and delayed cues). Never enumerate the dictionary for order.
        internal PortraitEntry[] PlanPortraitEntries(string[] commands, ScenarioLineInfo line, out int[] order)
        {
            List<(int index, string id, string verb, int mask, bool group)> immediate = null;
            List<(int index, string id, int group, int slot, bool entrance)> targets = null;
            Dictionary<string, int> firstSlots = null;
            Dictionary<string, int> plannedSlots = null;
            for (var i = line.Start; i < line.End; i++)
            {
                var command = commands[i].Trim();
                if (!ScenarioAdvanceRules.TryGetDelayedLeaf(command, out var leaf) ||
                    (leaf != command && ScenarioAdvanceRules.IsForbiddenDelayedCommand(leaf))) continue;
                bool slotMove = ScriptPreprocessorCore.TrySlotMove(leaf, out var t);
                if (!slotMove) t = CommandTokenizer.SplitValues(leaf);
                if (t.Length < 2) continue;
                var head = t[0].ToLowerInvariant();
                if (head == "pic") continue;
                var id = t[0];
                var verb = t[1];
                var arg = 2;
                if (head == "th") { id = t[1]; verb = "hl"; }
                else if (head == "s" || head == "spr")
                {
                    if (t.Length < 3 || IsLayoutCommand(t, head == "spr")) continue;
                    ReadSpriteOperands(t, head == "spr", out id, out verb);
                    arg = 3;
                }
                else if (ScenarioVocabulary.BuiltInCommandKeywords.Contains(head)) continue;

                // Registration starts before asynchronous asset IO. A staged or delayed
                // command must keep its ordinal if the instance arrives before dispatch.
                var knownId = HasLoadedSpr(id) || loading.ContainsKey(id);
                var group = knownId ? 0 : GroupMask(id);
                if (!knownId && group == 0) continue;
                var normalized = verb.ToLowerInvariant();
                var entrance = IsEntrance(normalized) || normalized == "slot";
                var slot = group == 0 && entrance && t.Length > arg ? ScenarioAdvanceRules.SlotMask(t[arg]) : 0;
                if (group == 0 && entrance && t.Length == arg && !autoLayoutEnabled &&
                    presetSlots.TryGetValue(id, out var preset)) slot = ScenarioAdvanceRules.SlotMask(preset);
                var immediateCommand = command;
                while (ScenarioAdvanceRules.IsDelayed(immediateCommand) &&
                    ScenarioAdvanceRules.TryReadDelay(immediateCommand, out var seconds, out var inner) && seconds == 0f)
                    immediateCommand = inner;
                if (leaf == immediateCommand && head != "th")
                {
                    immediate ??= new List<(int, string, string, int, bool)>();
                    // Account for a binding changed earlier in this beat, including a
                    // front -> back change across a group hide. Free positions are front.
                    const int movedFront = 512, movedBack = 1024;
                    int scope = group | ((group & 31) != 0 ? 256 | movedFront : 0) | ((group & 224) != 0 ? movedBack : 0);
                    if (group == 0)
                    {
                        if (plannedSlots == null || !plannedSlots.TryGetValue(id, out var source))
                        {
                            controllerTargets.TryGetValue(id, out source);
                            if (source == 0 && showList.Contains(id))
                                source = displacedRows.TryGetValue(id, out var row) && row == 32 ? 32 : 256;
                            // Keep source barriers as well as selector barriers. A move never rebinds a controller.
                            if (movedRows.TryGetValue(id, out var moved)) source |= moved == 32 ? movedBack : movedFront;
                        }
                        var destination = slot != 0 ? slot :
                            t.Length > arg || autoLayoutEnabled ? 256 : source;
                        if (slotMove) destination = (source & 511) |
                            (ScenarioAdvanceRules.SlotMask(t[3]) >= 32 ? movedBack : movedFront);
                        scope = source | (entrance || slotMove ? destination : 0);
                        if (normalized == "hide" || normalized == "hided")
                            destination = source & 511;
                        if (entrance || slotMove || normalized == "hide" || normalized == "hided")
                        {
                            plannedSlots ??= new Dictionary<string, int>();
                            plannedSlots[id] = destination;
                        }
                    }
                    immediate.Add((i, id, normalized, scope == 0 ? 256 : scope, group != 0));
                }
                targets ??= new List<(int, string, int, int, bool)>();
                targets.Add((i, id, group, slot, entrance));
                if (!entrance || group != 0) continue;
                firstSlots ??= new Dictionary<string, int>();
                if (!firstSlots.ContainsKey(id)) firstSlots.Add(id, slot);
            }
            order = ScenarioAdvanceRules.PortraitOrder(line.Start, line.End, immediate);
            if (targets == null) return null;

            var result = new PortraitEntry[line.End - line.Start];
            var entries = new Dictionary<(int mask, string freeId), PortraitEntry>();
            var applied = new Dictionary<string, (int target, int order)>();
            var bindings = new Dictionary<string, int>();
            foreach (var target in targets)
            {
                var mask = target.group;
                if (mask == 0)
                {
                    if (target.slot != 0) mask = target.slot;
                    else if (!bindings.TryGetValue(target.id, out mask))
                    {
                        if (target.entrance && autoLayoutEnabled)
                        {
                            mask = 0;
                        }
                        else if (!controllerTargets.TryGetValue(target.id, out mask) &&
                                 !target.entrance && firstSlots != null)
                        {
                            firstSlots.TryGetValue(target.id, out mask); // An action may precede its first named declaration.
                        }
                    }
                    bindings[target.id] = mask;
                }
                // Free coordinates/auto-layout have no official controller. Keep each unbound
                // ID independent in the front band, preserving arbitrary X and multi-ID layouts.
                var key = (mask, mask == 0 ? target.id : null);
                if (!entries.TryGetValue(key, out var entry))
                {
                    entry = new PortraitEntry(mask, entries.Count, line.SourceStart, applied);
                    entries.Add(key, entry);
                }
                result[target.index - line.Start] = entry;
            }
            return result;
        }

        private static string SlotName(int mask)
        {
            for (int index = 0; index < 8; index++)
                if (mask == (1 << index)) return index < 5 ? "f" + (index + 1) : "b" + (index - 4);
            return null;
        }

        private void UpdateMovedAwayState(string id, float targetX, int targetSlotMask, float? baseY = null)
        {
            if (!controllerTargets.TryGetValue(id, out var sourceSlot) || sourceSlot == 0) return;
            if (targetSlotMask != 0)
            {
                if (targetSlotMask != sourceSlot) movedAwayFromSlot.Add(id);
                else movedAwayFromSlot.Remove(id);
                return;
            }
            if (ScenarioAdvanceRules.AwayFromSlot(sourceSlot, targetX, baseY))
                movedAwayFromSlot.Add(id);
            else
                movedAwayFromSlot.Remove(id);
        }

        private void BindControllerTarget(string id, int target)
        {
            if (target == 0) return;
            // A named controller owns one active prefab. Keep displaced assets cached.
            string previous = null;
            foreach (var pair in controllerTargets)
            {
                if (pair.Value != target || pair.Key == id) continue;
                previous = pair.Key;
                break;
            }
            if (previous != null)
            {
                if (movedAwayFromSlot.Contains(previous))
                {
                    var isLive = showList.Contains(previous) ||
                                 (loading.TryGetValue(previous, out var pendingLoad) && pendingLoad.Showing);
                    if (isLive)
                        displacedRows[previous] = target < 32 ? 1 : 32;
                    else
                        presetSlots[previous] = SlotName(target);
                    movedAwayFromSlot.Remove(previous);
                    controllerTargets.Remove(previous);
                }
                else
                {
                    if (!showList.Contains(previous) && (!loading.TryGetValue(previous, out var load) || !load.Showing))
                        presetSlots[previous] = SlotName(target);
                    controllerTargets.Remove(previous);
                    if (ssList.TryGetValue(previous, out var old) && old != null)
                    {
                        replayFades.Remove(old);
                        replayActivations.Remove(old);
                        if (old.activeSelf) SetSpriteVisibilityDirect(old, false);
                    }
                    if (loading.TryGetValue(previous, out var pending)) pending.Cancel();
                    RemoveFromShowList(previous);
                }
            }
            movedAwayFromSlot.Remove(id);
            displacedRows.Remove(id);
            controllerTargets[id] = target;
        }

        // Claim once, in command order. Replaying queued transforms after IO must
        // never claim an earlier slot that another portrait has since occupied.
        private int ResolvePortraitTarget(string id, string[] tokens, bool group)
        {
            if (!group)
            {
                var target = tokens.Length >= 4 ? ScenarioAdvanceRules.SlotMask(tokens[3]) : 0;
                if (target != 0) BindControllerTarget(id, target);
                else if (tokens.Length >= 4 ? TryParseFloat(tokens[3], out _) : autoLayoutEnabled)
                {
                    controllerTargets.Remove(id);
                    movedAwayFromSlot.Remove(id);
                    displacedRows.Remove(id);
                }
            }
            controllerTargets.TryGetValue(id, out var source);
            return source;
        }

        private void ApplyPortraitQueue(string id, GameObject go, int target, PortraitEntry entry)
        {
            var order = entry?.Order ?? 0; // Console commands are independent records.
            if (entry != null)
            {
                if (entry.Applied.TryGetValue(id, out var previous) && previous.target == target && previous.order >= order)
                {
                    RefreshPortraitQueues(go);
                    return;
                }
                entry.Applied[id] = (target, order);
            }
            var queue = SpinePanelQueue + (target < 32 ? 10 : 0) + order + 1;
            var first = portraitOrder.TryGetValue(id, out var prior) ? prior.first : nextEntrance++;
            portraitOrder[id] = (queue, first);
            EnsureFrontSideCanvasAboveCharacters();
            RefreshPortraitQueues(go);
            if (TraceQueues)
                Debug.Log($"[PortraitWrite] line={entry?.Line} id={id} mask={entry?.Mask} controller={target} order={order} base={SpinePanelQueue} Q={queue} first={first}");
        }

        private readonly List<SpriteRenderer> emotionRenderers = new List<SpriteRenderer>();

        internal void CollectEmotions(List<StageLayer> layers)
        {
            foreach (var pair in portraitOrder)
            {
                if (!ssList.TryGetValue(pair.Key, out var go) || go == null || !go.activeInHierarchy) continue;
                var emotion = go.transform.parent?.Find("Emotion") ?? go.transform.Find("Emotion");
                if (emotion == null || !emotion.gameObject.activeInHierarchy) continue;
                emotion.GetComponentsInChildren(false, emotionRenderers);
                foreach (var icon in emotionRenderers)
                    if (icon.enabled && !icon.forceRenderingOff) layers.Add(StageLayer.Overlay(icon));
            }
            emotionRenderers.Clear();
        }

        internal void CollectStagePortraits(List<StageLayer> layers)
        {
            foreach (var pair in portraitOrder)
            {
                if (!ssList.TryGetValue(pair.Key, out var go) || go == null || !go.activeInHierarchy) continue;
                var renderer = go.GetComponent<Renderer>();
                if (renderer == null || !renderer.enabled || renderer.forceRenderingOff) continue;
                portraitLayers.TryGetValue(pair.Key, out var z);
                layers.Add(StageLayer.Portrait(renderer, z, pair.Value.queue, pair.Value.first));
            }
        }

        private void SetPortraitLayer(string id, string[] args)
        {
            if (args.Length < 4) return;
            var z = 0f;
            if (!(args.Length == 4 && args[3].Equals("reset", StringComparison.OrdinalIgnoreCase)) &&
                (!TryParseFloat(args[3], out z) || !float.IsFinite(z))) return;
            if (z == 0f) portraitLayers.Remove(id);
            else portraitLayers[id] = z;
            if (ssList.TryGetValue(id, out var go) && go != null && go.activeSelf)
                RefreshPortraitQueues();
        }

        private void RefreshPortraitQueues(GameObject entering = null)
        {
            // A fading/sliding portrait already left showList but still draws until deactivation.
            drawList.Clear();
            foreach (var pair in portraitOrder)
            {
                if (!ssList.TryGetValue(pair.Key, out var go) || go == null ||
                    (go != entering && !go.activeSelf)) continue;
                portraitLayers.TryGetValue(pair.Key, out var z);
                drawList.Add((go.GetComponent<SprState>(), z, pair.Value.queue, pair.Value.first));
            }
            drawList.Sort((a, b) =>
            {
                var cmp = a.z.CompareTo(b.z);
                if (cmp != 0) return cmp;
                cmp = a.queue.CompareTo(b.queue);
                return cmp != 0 ? cmp : a.first.CompareTo(b.first);
            });

            // Preserve unambiguous default queues. Only lift a material when the
            // previous portrait would otherwise tie or cover it. Never add Z to Q.
            var last = SpinePanelQueue;
            foreach (var item in drawList)
            {
                last = Math.Max(last + 1, item.queue);
                item.state.SetPortraitQueue(last);
                if (TraceQueues)
                    Debug.Log($"[PortraitLayer] id={item.state.transform.parent.name} z={item.z} Q={item.queue} first={item.first} materialQ={last}");
            }
            drawList.Clear();
        }

        internal void ResetPreviewBindings()
        {
            portraitTweens.Clear();
            portraitIndex = null;
            controllerTargets.Clear();
            portraitLayers.Clear();
            portraitOrder.Clear();
            nextEntrance = 0;
            movedAwayFromSlot.Clear();
            displacedRows.Clear();
            movedRows.Clear();
            presetSlots.Clear();
            foreach (var request in loading.Values) request.Cancel();

            // Reset per-character visual/transform modifiers on reused instances so jumping backwards
            // in hot preview never leaks silhouettes, glitch, close-up, slot scaling, or filters.
            foreach (var pair in ssList)
            {
                var go = pair.Value;
                if (go == null) continue;
                go.GetComponent<SprAnimation>()?.ResetProceduralPose();
                go.GetComponent<SprMove>()?.ResetPreviewTransform();
                go.GetComponent<SprState>()?.ResetPreviewVisualState();
            }

            // Incremental previews reuse loaded sprites after metadata-only edits.
            if (extraCharacterFolders.Count == 0) return;
            characterOffsets.Refresh(SafePathResolver.ExtraDirectory(sprDataPath));
            foreach (var pair in extraCharacterFolders)
                if (ssList.TryGetValue(pair.Key, out var go) && go != null)
                    characterOffsets.Apply(go.transform, pair.Value);
        }

        internal void TracePreviewQueues(int sourceLine)
        {
            if (TraceQueues) StartCoroutine(ReadQueuesAfterRender(sourceLine));
        }

        private IEnumerator ReadQueuesAfterRender(int sourceLine)
        {
            yield return new WaitForEndOfFrame();
            foreach (var pair in ssList)
            {
                var go = pair.Value;
                if (go == null) continue;
                var renderer = (Renderer)go.GetComponent<SpriteRenderer>() ?? go.GetComponent<MeshRenderer>();
                if (renderer == null) continue;
                foreach (var material in renderer.sharedMaterials)
                    if (material != null)
                        Debug.Log($"[PortraitFrame] line={sourceLine} id={pair.Key} Q={material.renderQueue} visible={go.activeInHierarchy} material={material.name}");
            }
        }

        public bool HasLoadedSpr(string id)
        {
            return !string.IsNullOrEmpty(id) && ssList.TryGetValue(id, out var go) && go != null;
        }

        public void InvalidateLoadedSpr(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            loading.Remove(id);
            portraitLayers.Remove(id);
            portraitOrder.Remove(id);
            showList.Remove(id);
            positionedSprites.Remove(id);
            controllerTargets.Remove(id);
            movedAwayFromSlot.Remove(id);
            displacedRows.Remove(id);
            movedRows.Remove(id);
            presetSlots.Remove(id);
            idToAssetName.Remove(id);
            extraCharacterFolders.Remove(id);
            if (ssList.TryGetValue(id, out var existingGo))
            {
                ssList.Remove(id);
                RuntimeAssetRegistry.Shared.ReleaseKey(AssetRegistryScope, id);
                if (existingGo != null)
                {
                    var root = existingGo.transform.parent != null && existingGo.transform.parent.gameObject != sprBaseGo
                        ? existingGo.transform.parent.gameObject
                        : existingGo;
                    RuntimeAssetRegistry.DestroyUnityObject(root);
                }
            }
            else
            {
                RuntimeAssetRegistry.Shared.ReleaseKey(AssetRegistryScope, id);
            }
        }

        private ScenarioColorFilter? scenarioColorFilter;

        internal void SetScenarioColorFilter(ScenarioColorFilter? filter)
        {
            scenarioColorFilter = filter;
            foreach (var sprite in ssList.Values)
            {
                if (sprite != null) sprite.GetComponent<SprState>()?.SetScenarioColorFilter(filter);
            }
        }

        private void RegisterLoadedSpr(string nameId, GameObject sprGo, IDisposable assetHandle, PortraitLoad request,
            string extraFolder = null)
        {
            if (!loading.TryGetValue(nameId, out var current) || current != request)
            {
                assetHandle.Dispose();
                return;
            }
            sprGo.SetActive(false);
            if (ssList.TryGetValue(nameId, out var existingGo) && existingGo != null && existingGo != sprGo)
            {
                showList.Remove(nameId);
                positionedSprites.Remove(nameId);
                controllerTargets.Remove(nameId);
                movedAwayFromSlot.Remove(nameId);
                displacedRows.Remove(nameId);
                movedRows.Remove(nameId);
            }

            RuntimeAssetRegistry.Shared.RegisterOrReplaceHandle(AssetRegistryScope, nameId, assetHandle);

            ssList[nameId] = sprGo;
            if (extraFolder == null) extraCharacterFolders.Remove(nameId);
            else extraCharacterFolders[nameId] = extraFolder;
            if (scenarioColorFilter.HasValue)
            {
                sprGo.GetComponent<SprState>()?.SetScenarioColorFilter(scenarioColorFilter);
            }
            loading.Remove(nameId);
            foreach (var command in request.Commands) command(sprGo);
        }

        private static Spine.Animation ResolveInitialIdleAnimation(SkeletonData skeletonData, string preferredIdle = null)
        {
            if (skeletonData == null) return null;

            if (!string.IsNullOrEmpty(preferredIdle))
            {
                var preferred = skeletonData.FindAnimation(preferredIdle);
                if (preferred != null) return preferred;
            }

            return skeletonData.FindAnimation("Idle_01")
                ?? skeletonData.FindAnimation("00")
                ?? (skeletonData.Animations != null && skeletonData.Animations.Count > 0
                    ? skeletonData.Animations.Items[0]
                    : null);
        }

        private static bool TryResolveAssetUri(
            string baseDirOrUrl,
            string relativeSubPath,
            out string requestUri,
            DebugConsole console)
        {
            if (SafePathResolver.TryResolveUnderRoot(baseDirOrUrl, relativeSubPath, out requestUri, out _, out var pathError))
            {
                return true;
            }

            var msg = $"Blocked unsafe asset path '{relativeSubPath}': {pathError}";
            Debug.LogError(msg);
            console?.PrintLog($"<color=red>{msg}</color>");
            return false;
        }

        private static void DestroyTemporaryTextures(IList<Texture2D> textures)
        {
            if (textures == null) return;
            for (var i = 0; i < textures.Count; i++)
            {
                RuntimeAssetRegistry.DestroyUnityObject(textures[i]);
                textures[i] = null;
            }
        }

        private static void DestroyTemporarySpritesAndTextures(List<Sprite> sprites, List<Texture2D> textures)
        {
            if (sprites != null)
            {
                for (var i = 0; i < sprites.Count; i++)
                {
                    RuntimeAssetRegistry.DestroyUnityObject(sprites[i]);
                }
                sprites.Clear();
            }

            if (textures != null)
            {
                for (var i = 0; i < textures.Count; i++)
                {
                    RuntimeAssetRegistry.DestroyUnityObject(textures[i]);
                }
                textures.Clear();
            }
        }

        public bool TryGetCharacterAssetName(string id, out string assetName)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                assetName = null;
                return false;
            }

            return idToAssetName.TryGetValue(id.Trim(), out assetName);
        }

        public bool HasPendingPreloads => loading.Count > 0;
        internal bool IsSprLoading(string id) => loading.ContainsKey(id);

        private void StartPortraitLoad(string id, string assetName, Func<PortraitLoad, IEnumerator> create)
        {
            if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(assetName))
                idToAssetName[id.Trim()] = assetName.Trim();
            var request = new PortraitLoad();
            loading[id] = request;
            StartCoroutine(FinishPortraitLoad(id, request, create(request)));
        }

        private IEnumerator FinishPortraitLoad(string id, PortraitLoad request, IEnumerator create)
        {
            try
            {
                while (create.MoveNext()) yield return create.Current;
            }
            finally
            {
                // Failure or a superseded request must not receive future stage commands.
                if (loading.TryGetValue(id, out var current) && current == request)
                {
                    loading.Remove(id);
                    if (!HasLoadedSpr(id))
                    {
                        controllerTargets.Remove(id);
                        movedAwayFromSlot.Remove(id);
                        displacedRows.Remove(id);
                        movedRows.Remove(id);
                    }
                }
            }
        }

        public void CreateSprGameObjectWithDef(string nameId, string sprName)
        {
            CreatePortrait(nameId, sprName, false);
        }

        public void CreateSprGameObjectWithComm(string nameId, string sprName)
        {
            CreatePortrait(nameId, sprName, true);
        }

        private string ResolvePortrait(string name, out string root, out string[] images)
        {
            root = sprDataPath;
            images = null;
            if (SafePathResolver.IsHttpRoot(root) || !SafePathResolver.IsSafeRelativeSubpath(name)) return name;

            portraitIndex ??= new PortraitIndex(UnityAssetCatalog.ReadMedia(Path.GetDirectoryName(root), AssetFolder.Spr));
            if (portraitIndex.TryFind(name, false, out var matched, out images)) name = matched;
            name = name.Replace('\\', '/');
            if (AssetPaths.IsExtra(name))
            {
                root = SafePathResolver.ExtraDirectory(root);
                name = AssetPaths.Relative(name, "Spr");
            }
            return name;
        }

        public void CreatePortrait(string nameId, string sprName, bool comm, float scale = 1f,
            float spineScale = 1f, string preferredIdle = null)
        {
            var name = ResolvePortrait(sprName, out var root, out var images);
            var material = comm ? commMaterial : defMaterial;
            if (images != null)
            {
                StartPortraitLoad(nameId, sprName, request =>
                    LoadAndCreateCharacterGameObject(nameId, scale, name, images, material, request, root));
                return;
            }
            StartPortraitLoad(nameId, sprName, request => LoadAndCreateSprGameObject(nameId, root, name, material, request, spineScale, preferredIdle));
        }

        private IEnumerator LoadAndCreateSprGameObject(string nameId, string root, string sprName, Material stateMaterial, PortraitLoad request,
            float spineScale, string preferredIdle)
        {
            var expectedVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(AssetRegistryScope);
            var trimmedSprName = (sprName ?? string.Empty).Trim();
            if (!TryResolveAssetUri(root, $"{trimmedSprName}.atlas", out var atlasUri, debugConsole) ||
                !TryResolveAssetUri(root, $"{trimmedSprName}.skel", out var skelUri, debugConsole))
            {
                yield break;
            }

            string atlasTxt;
            using (var uwr = UnityWebRequest.Get(atlasUri))
            {
                yield return uwr.SendWebRequest();
                if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion)) yield break;
                if (!CheckWebRequestSuccess(uwr, atlasUri, debugConsole)) yield break;
                atlasTxt = uwr.downloadHandler.text;
            }

            var normalizedSprName = trimmedSprName.Replace('\\', '/');
            var lastSlash = normalizedSprName.LastIndexOf('/');
            var relDir = lastSlash >= 0 ? normalizedSprName.Substring(0, lastSlash) : string.Empty;
            var defaultPngFile = (lastSlash >= 0 ? normalizedSprName.Substring(lastSlash + 1) : normalizedSprName) + ".png";

            var pageFiles = PortraitPages(atlasTxt);
            if (pageFiles.Count == 0)
            {
                pageFiles.Add(defaultPngFile);
            }

            var textures = new Texture2D[pageFiles.Count];
            for (var i = 0; i < pageFiles.Count; i++)
            {
                var pageFile = pageFiles[i];
                var pageRelPath = string.IsNullOrEmpty(relDir) ? pageFile : $"{relDir}/{pageFile}";
                if (!TryResolveAssetUri(root, pageRelPath, out var imgUri, debugConsole))
                {
                    DestroyTemporaryTextures(textures);
                    yield break;
                }

                byte[] imageData;
                using (var uwr = UnityWebRequest.Get(imgUri))
                {
                    yield return uwr.SendWebRequest();
                    if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion))
                    {
                        DestroyTemporaryTextures(textures);
                        yield break;
                    }
                    if (!CheckWebRequestSuccess(uwr, $"portrait {nameId}, {trimmedSprName}.atlas, page {pageFile} ({imgUri})", debugConsole))
                    {
                        DestroyTemporaryTextures(textures);
                        yield break;
                    }
                    imageData = uwr.downloadHandler.data;
                }

                // Never infer the sampler from a character name or apply it to an Extra override.
                var wrap = root == sprDataPath ? PortraitSampling.SingleLevel(imageData) : null;
                var texture = wrap.HasValue
                    ? new Texture2D(1, 1, TextureFormat.RGBA32, false) { wrapMode = wrap.Value }
                    : new Texture2D(1, 1);
                if (!texture.LoadImage(imageData))
                {
                    RuntimeAssetRegistry.DestroyUnityObject(texture);
                    DestroyTemporaryTextures(textures);
                    var msg = $"Failed to decode texture image: {imgUri}";
                    Debug.LogError(msg);
                    debugConsole?.PrintLog($"<color=red>{msg}</color>");
                    yield break;
                }
                texture.name = Path.GetFileNameWithoutExtension(pageFile);
                textures[i] = texture;
            }

            byte[] skelData;
            using (var uwr = UnityWebRequest.Get(skelUri))
            {
                yield return uwr.SendWebRequest();
                if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion))
                {
                    DestroyTemporaryTextures(textures);
                    yield break;
                }
                if (!CheckWebRequestSuccess(uwr, skelUri, debugConsole))
                {
                    DestroyTemporaryTextures(textures);
                    yield break;
                }
                skelData = uwr.downloadHandler.data;
            }

            SkeletonDataAsset sprSkeletonDataAsset;
            SpineAssetHandle assetHandle = null;
            TextAsset atlasTextAsset = null;
            try
            {
                sprSkeletonDataAsset = CreateRuntimeSkeletonDataAsset(
                    trimmedSprName,
                    atlasTxt,
                    textures,
                    skelData,
                    stateMaterial,
                    SprScale * spineScale,
                    out assetHandle,
                    out atlasTextAsset);
            }
            catch (Exception ex)
            {
                if (assetHandle != null)
                {
                    assetHandle.Dispose();
                }
                else
                {
                    DestroyTemporaryTextures(textures);
                }
                RuntimeAssetRegistry.DestroyUnityObject(atlasTextAsset);
                var msg = $"Failed to parse Spine skeleton '{trimmedSprName}': {ex.Message}";
                Debug.LogError(msg);
                debugConsole?.PrintLog($"<color=red>{msg}</color>");
                yield break;
            }

            if (sprSkeletonDataAsset == null ||
                !RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion))
            {
                assetHandle?.Dispose();
                RuntimeAssetRegistry.DestroyUnityObject(atlasTextAsset);
                yield break;
            }

            if (atlasTextAsset != null)
            {
                assetHandle.AtlasTextAsset = atlasTextAsset;
            }

            var sprBaseClone = Instantiate(sprBaseGo);
            sprBaseClone.name = nameId;
            assetHandle.RootObject = sprBaseClone;
            var sprGo = sprBaseClone.transform.Find("SprObject").gameObject;

            var skeletonAnimation = SkeletonAnimation.AddToGameObject(sprGo, sprSkeletonDataAsset);
            skeletonAnimation.Initialize(false);
            skeletonAnimation.Skeleton.SetSlotsToSetupPose();

            var defaultIdle = ResolveInitialIdleAnimation(skeletonAnimation.Skeleton?.Data, preferredIdle);
            if (defaultIdle != null)
            {
                skeletonAnimation.AnimationState.SetAnimation(0, defaultIdle, true);
            }

            ApplyCharacterVerticalCalibration(sprGo);

            sprGo.GetComponent<SprState>().SprInit(defMaterial, commMaterial, assetHandle.Materials.ToArray());
            sprGo.GetComponent<OldSprEmotion>().InitEmoticon();

            RegisterLoadedSpr(nameId, sprGo, assetHandle, request);

            debugConsole?.PrintLog($"Load Spr: <color=lime>{nameId}</color>");
        }

        public void CreateCustomGameObjectWithDef(string nameId, float scale, string idle, string customName, string[] imgList)
        {
            StartPortraitLoad(nameId, customName, request => LoadAndCreateCustomGameObject(nameId, scale, idle, customName, imgList, defMaterial, request));
        }

        public void CreateCustomGameObjectWithComm(string nameId, float scale, string idle, string customName, string[] imgList)
        {
            StartPortraitLoad(nameId, customName, request => LoadAndCreateCustomGameObject(nameId, scale, idle, customName, imgList, commMaterial, request));
        }

        // ReSharper disable Unity.PerformanceAnalysis
        private IEnumerator LoadAndCreateCustomGameObject(string nameId, float scale, string idle, string customName, string[] imgList,
            Material stateMaterial, PortraitLoad request)
        {
            var expectedVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(AssetRegistryScope);
            var trimmedCustomName = ResolvePortrait((customName ?? string.Empty).Trim(), out var root, out _);
            if (!TryResolveAssetUri(root, $"{trimmedCustomName}.atlas", out var atlasUri, debugConsole) ||
                !TryResolveAssetUri(root, $"{trimmedCustomName}.skel", out var skelUri, debugConsole))
            {
                yield break;
            }

            string atlasTxt;
            using (var uwr = UnityWebRequest.Get(atlasUri))
            {
                yield return uwr.SendWebRequest();
                if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion)) yield break;
                if (!CheckWebRequestSuccess(uwr, atlasUri, debugConsole)) yield break;
                atlasTxt = uwr.downloadHandler.text;
            }

            var textureList = new List<Texture2D>();
            if (imgList != null)
            {
                for (var i = 0; i < imgList.Length; i++)
                {
                    var imgRel = imgList[i]?.Trim();
                    if (string.IsNullOrEmpty(imgRel)) continue;

                    imgRel = AssetPaths.Relative(imgRel.Replace('\\', '/'), "Spr");
                    if (imgRel.IndexOf('/') < 0 && trimmedCustomName.LastIndexOf('/') >= 0)
                    {
                        var nested = trimmedCustomName.Substring(0, trimmedCustomName.LastIndexOf('/') + 1) + imgRel;
                        if (SafePathResolver.TryResolveUnderRoot(root, nested, out var local) && File.Exists(local))
                            imgRel = nested;
                    }
                    if (!TryResolveAssetUri(root, imgRel, out var imgUri, debugConsole))
                    {
                        DestroyTemporaryTextures(textureList);
                        yield break;
                    }

                    byte[] imageData;
                    using (var uwr = UnityWebRequest.Get(imgUri))
                    {
                        yield return uwr.SendWebRequest();
                        if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion))
                        {
                            DestroyTemporaryTextures(textureList);
                            yield break;
                        }
                        if (!CheckWebRequestSuccess(uwr, imgUri, debugConsole))
                        {
                            DestroyTemporaryTextures(textureList);
                            yield break;
                        }
                        imageData = uwr.downloadHandler.data;
                    }

                    var texture = new Texture2D(1, 1);
                    if (!texture.LoadImage(imageData))
                    {
                        RuntimeAssetRegistry.DestroyUnityObject(texture);
                        DestroyTemporaryTextures(textureList);
                        var msg = $"Failed to decode custom texture image: {imgUri}";
                        Debug.LogError(msg);
                        debugConsole?.PrintLog($"<color=red>{msg}</color>");
                        yield break;
                    }
                    texture.name = Path.GetFileNameWithoutExtension(imgRel);
                    textureList.Add(texture);
                }
            }

            if (textureList.Count == 0)
            {
                var msg = $"Custom Spine '{nameId}' has no valid texture images.";
                Debug.LogError(msg);
                debugConsole?.PrintLog($"<color=red>{msg}</color>");
                yield break;
            }

            var textures = textureList.ToArray();

            byte[] skelData;
            using (var uwr = UnityWebRequest.Get(skelUri))
            {
                yield return uwr.SendWebRequest();
                if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion))
                {
                    DestroyTemporaryTextures(textures);
                    yield break;
                }
                if (!CheckWebRequestSuccess(uwr, skelUri, debugConsole))
                {
                    DestroyTemporaryTextures(textures);
                    yield break;
                }
                skelData = uwr.downloadHandler.data;
            }

            var appliedScale = SprScale * scale;
            SkeletonDataAsset sprSkeletonDataAsset;
            SpineAssetHandle assetHandle = null;
            TextAsset atlasTextAsset = null;
            try
            {
                sprSkeletonDataAsset = CreateRuntimeSkeletonDataAsset(
                    trimmedCustomName,
                    atlasTxt,
                    textures,
                    skelData,
                    stateMaterial,
                    appliedScale,
                    out assetHandle,
                    out atlasTextAsset);
            }
            catch (Exception ex)
            {
                if (assetHandle != null)
                {
                    assetHandle.Dispose();
                }
                else
                {
                    DestroyTemporaryTextures(textures);
                }
                RuntimeAssetRegistry.DestroyUnityObject(atlasTextAsset);
                var msg = $"Failed to parse custom Spine skeleton '{trimmedCustomName}': {ex.Message}";
                Debug.LogError(msg);
                debugConsole?.PrintLog($"<color=red>{msg}</color>");
                yield break;
            }

            if (sprSkeletonDataAsset == null ||
                !RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion))
            {
                assetHandle?.Dispose();
                RuntimeAssetRegistry.DestroyUnityObject(atlasTextAsset);
                yield break;
            }

            if (atlasTextAsset != null)
            {
                assetHandle.AtlasTextAsset = atlasTextAsset;
            }

            var sprBaseClone = Instantiate(sprBaseGo);
            sprBaseClone.name = nameId;
            assetHandle.RootObject = sprBaseClone;
            var sprGo = sprBaseClone.transform.Find("SprObject").gameObject;

            var skeletonAnimation = SkeletonAnimation.AddToGameObject(sprGo, sprSkeletonDataAsset);
            skeletonAnimation.Initialize(false);
            skeletonAnimation.Skeleton.SetSlotsToSetupPose();

            var idleAnim = ResolveInitialIdleAnimation(skeletonAnimation.Skeleton?.Data, idle);
            if (idleAnim != null)
            {
                skeletonAnimation.AnimationState.SetAnimation(0, idleAnim, true);
            }

            ApplyCharacterVerticalCalibration(sprGo);

            sprGo.GetComponent<SprState>().SprInit(defMaterial, commMaterial, assetHandle.Materials.ToArray());
            sprGo.GetComponent<OldSprEmotion>().InitEmoticon();

            RegisterLoadedSpr(nameId, sprGo, assetHandle, request);

            debugConsole?.PrintLog($"Load Spr: <color=lime>{nameId}</color>");
        }

        private static void ApplyCharacterVerticalCalibration(GameObject sprGo)
        {
            // 官方固定 Char_Pos = (-33, -880) px 相对 Slot_*/TweenController 原点 (SlotPivotWorldY)，不再随骨架高度浮动
            const float officialCharPosX = -33f;
            const float officialCharPosY = -880f;
            var wuPerPx = OfficialScenarioSpace.WorldUnitsPerPixel;
            sprGo.transform.localPosition = new Vector3(
                officialCharPosX * wuPerPx,
                OfficialScenarioSpace.SlotPivotWorldY + officialCharPosY * wuPerPx,
                0f);
        }

        public static IEnumerator LoadRuntimeSkeletonDataAsset(
            string sprPath,
            string skeletonName,
            Material stateMaterial,
            float scale,
            Action<SkeletonDataAsset> onLoaded,
            DebugConsole console = null)
        {
            var atlasPath = $"{sprPath}.atlas";
            var skelPath = $"{sprPath}.skel";

            string atlasTxt;
            using (var uwr = UnityWebRequest.Get(atlasPath))
            {
                yield return uwr.SendWebRequest();
                if (!CheckWebRequestSuccess(uwr, atlasPath, console)) yield break;
                atlasTxt = uwr.downloadHandler.text;
            }

            var pageFiles = ParseAtlasPageFiles(atlasTxt);
            if (pageFiles.Count == 0)
            {
                pageFiles.Add($"{Path.GetFileName(sprPath)}.png");
            }

            var textures = new Texture2D[pageFiles.Count];
            for (var i = 0; i < pageFiles.Count; i++)
            {
                var pageFile = pageFiles[i];
                var imgPath = ResolveAtlasPagePath(sprPath, pageFile);
                byte[] imageData;
                using (var uwr = UnityWebRequest.Get(imgPath))
                {
                    yield return uwr.SendWebRequest();
                    if (!CheckWebRequestSuccess(uwr, imgPath, console))
                    {
                        DestroyTemporaryTextures(textures);
                        yield break;
                    }
                    imageData = uwr.downloadHandler.data;
                }

                var texture = new Texture2D(1, 1);
                if (!texture.LoadImage(imageData))
                {
                    RuntimeAssetRegistry.DestroyUnityObject(texture);
                    DestroyTemporaryTextures(textures);
                    var msg = $"Failed to decode texture image: {imgPath}";
                    Debug.LogError(msg);
                    console?.PrintLog($"<color=red>{msg}</color>");
                    yield break;
                }
                texture.name = Path.GetFileNameWithoutExtension(pageFile);
                textures[i] = texture;
            }

            byte[] skelData;
            using (var uwr = UnityWebRequest.Get(skelPath))
            {
                yield return uwr.SendWebRequest();
                if (!CheckWebRequestSuccess(uwr, skelPath, console))
                {
                    DestroyTemporaryTextures(textures);
                    yield break;
                }
                skelData = uwr.downloadHandler.data;
            }

            onLoaded(CreateRuntimeSkeletonDataAsset(
                skeletonName,
                atlasTxt,
                textures,
                skelData,
                stateMaterial,
                scale));
        }

        public static SkeletonDataAsset CreateRuntimeSkeletonDataAsset(
            string skeletonName,
            string atlasText,
            Texture2D[] textures,
            byte[] skelData,
            Material stateMaterial,
            float scale)
        {
            return CreateRuntimeSkeletonDataAsset(
                skeletonName,
                atlasText,
                textures,
                skelData,
                stateMaterial,
                scale,
                out _,
                out _);
        }

        private static SkeletonDataAsset CreateRuntimeSkeletonDataAsset(
            string skeletonName,
            string atlasText,
            Texture2D[] textures,
            byte[] skelData,
            Material stateMaterial,
            float scale,
            out SpineAssetHandle assetHandle,
            out TextAsset atlasTextAsset)
        {
            assetHandle = new SpineAssetHandle();
            if (textures != null)
            {
                for (var i = 0; i < textures.Length; i++)
                {
                    if (textures[i] != null) assetHandle.Textures.Add(textures[i]);
                }
            }

            atlasTextAsset = new TextAsset(atlasText);
            var materials = new Material[textures.Length];
            for (var i = 0; i < textures.Length; i++)
            {
                var mat = new Material(stateMaterial)
                {
                    mainTexture = textures[i]
                };
                SprState.ConfigureStraightAlphaMode(mat, true);
                materials[i] = mat;
                assetHandle.Materials.Add(mat);
            }

            var sprAtlasAsset = SpineAtlasAsset.CreateRuntimeInstance(atlasTextAsset, materials, true);
            assetHandle.AtlasAsset = sprAtlasAsset;

            var atlas = sprAtlasAsset.GetAtlas();
            if (atlas != null && atlas.Pages != null)
            {
                for (var i = 0; i < atlas.Pages.Count; i++)
                {
                    var page = atlas.Pages[i];
                    if (page != null && page.rendererObject is Material pageMat)
                    {
                        SprState.ConfigureStraightAlphaMode(pageMat, !page.pma);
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

            var sprSkeletonDataAsset = ScriptableObject.CreateInstance<SkeletonDataAsset>();
            assetHandle.SkeletonDataAsset = sprSkeletonDataAsset;
            sprSkeletonDataAsset.Clear();
            sprSkeletonDataAsset.atlasAssets = new AtlasAssetBase[] { sprAtlasAsset };
            sprSkeletonDataAsset.scale = scale;
            // SkeletonDataAsset.GetSkeletonData() rejects null skeletonJSON even when skeletonData is populated.
            var skelTextAsset = new TextAsset(string.Empty)
            {
                name = skeletonName
            };
            sprSkeletonDataAsset.skeletonJSON = skelTextAsset;
            assetHandle.SkelTextAsset = skelTextAsset;

            var initMethod = typeof(SkeletonDataAsset).GetMethod(
                "InitializeWithData",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (initMethod == null)
            {
                throw new MissingMethodException(typeof(SkeletonDataAsset).FullName, "InitializeWithData");
            }
            initMethod.Invoke(sprSkeletonDataAsset, new object[] { skeletonData });

            return sprSkeletonDataAsset;
        }

        // Spine starts a page at the start of the atlas or after a blank line.
        // Region names such as "eye.png" are not additional texture files.
        private static List<string> PortraitPages(string text)
        {
            var pages = new List<string>();
            var pageStart = true;
            using var reader = new StringReader(text.TrimStart('\uFEFF'));
            while (reader.ReadLine() is string raw)
            {
                var line = raw.Trim();
                if (line.Length == 0) pageStart = true;
                else if (pageStart && !line.Contains(":"))
                {
                    if (!pages.Contains(line)) pages.Add(line);
                    pageStart = false;
                }
            }
            return pages;
        }

        public static List<string> ParseAtlasPageFiles(string atlasText)
        {
            var pages = new List<string>();
            if (string.IsNullOrEmpty(atlasText)) return pages;

            var lines = atlasText.Replace("\r", string.Empty).Split('\n');
            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.Contains(":")) continue;
                if (line.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && !pages.Contains(line))
                {
                    pages.Add(line);
                }
            }

            return pages;
        }

        private static string ResolveAtlasPagePath(string sprPath, string pageFile)
        {
            var dirEnd = sprPath.LastIndexOfAny(new[] { '/', '\\' });
            if (dirEnd < 0) return pageFile;

            var baseDir = sprPath.Substring(0, dirEnd);
            if (sprPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                sprPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                sprPath.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                return $"{baseDir}/{pageFile.TrimStart('/', '\\')}";
            }

            return Path.Combine(baseDir, pageFile);
        }

        private static bool CheckWebRequestSuccess(UnityWebRequest uwr, string resourcePath, DebugConsole console)
        {
            if (uwr.result == UnityWebRequest.Result.Success) return true;
            var msg = $"Failed to load {resourcePath}: {uwr.error}";
            Debug.LogError(msg);
            if (console != null) console.PrintLog($"<color=red>{msg}</color>");
            return false;
        }

        public void CreateCharGameObjectWithDef(string nameId, float scale, string charFolder, string[] charImgList)
        {
            StartPortraitLoad(nameId, charFolder, request => LoadAndCreateCharacterGameObject(nameId, scale, charFolder, charImgList, defMaterial, request));
        }

        public void CreateCharGameObjectWithComm(string nameId, float scale, string charFolder, string[] charImgList)
        {
            StartPortraitLoad(nameId, charFolder, request => LoadAndCreateCharacterGameObject(nameId, scale, charFolder, charImgList, commMaterial, request));
        }

        private sealed class CharacterOffsets
        {
            [DataContract]
            private sealed class Metadata
            {
                [DataMember] public Dictionary<string, Character> characters { get; set; }
            }

            [DataContract]
            private sealed class Character
            {
                [DataMember] public string kind { get; set; }
                [DataMember] public string assetName { get; set; }
                [DataMember] public object offsetY { get; set; }
            }

            private readonly Dictionary<string, float> offsets = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            private string cachedPath;
            private DateTime modified;
            private long size;

            public void Refresh(string extraSpr)
            {
                try
                {
                    var file = Path.Combine(Path.GetDirectoryName(extraSpr), "custom_meta.json");
                    var info = new FileInfo(file);
                    if (info.Exists && cachedPath == file && modified == info.LastWriteTimeUtc && size == info.Length) return;

                    cachedPath = null;
                    offsets.Clear();
                    if (!info.Exists) return;

                    var reader = new DataContractJsonSerializer(typeof(Metadata),
                        new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
                    using (var stream = File.OpenRead(file))
                    {
                        // Unity Mono's JSON reader does not consume a UTF-8 BOM.
                        if (stream.ReadByte() != 0xef || stream.ReadByte() != 0xbb || stream.ReadByte() != 0xbf)
                            stream.Position = 0;
                        var meta = (Metadata)reader.ReadObject(stream);
                        if (meta?.characters == null) return;
                        foreach (var entry in meta.characters.Values)
                        {
                            if (entry?.kind != "char" || string.IsNullOrEmpty(entry.assetName)) continue;
                            var value = entry.offsetY;
                            if (!(value is int || value is long || value is decimal || value is double)) continue;
                            var pixels = Convert.ToDouble(value);
                            if (double.IsFinite(pixels))
                                offsets[entry.assetName] = (float)Math.Max(-1080d, Math.Min(1080d, pixels));
                        }
                    }
                    modified = info.LastWriteTimeUtc;
                    size = info.Length;
                    cachedPath = file;
                }
                catch (Exception)
                {
                    // An optional file may be mid-save. Retry without stale values.
                    cachedPath = null;
                    offsets.Clear();
                }
            }

            public void Apply(Transform sprite, string folder)
            {
                offsets.TryGetValue(folder, out var offsetY);
                // KeiEditor uses 1080p pixels, independent of the official 1665px slot space.
                const float baseLocalY = OfficialScenarioSpace.SlotPivotWorldY - OfficialScenarioSpace.ReferenceOrthographicSize;
                var position = sprite.localPosition;
                position.y = baseLocalY + offsetY * (2f * OfficialScenarioSpace.ReferenceOrthographicSize / 1080f);
                sprite.localPosition = position;
            }
        }

        private bool TryResolveCharacterImage(string root, string relative, out string uri, out bool extra)
        {
            var extraSpr = SafePathResolver.ExtraDirectory(sprDataPath);
            extra = root != null && root == extraSpr;
            if (root != null) return TryResolveAssetUri(root, relative, out uri, debugConsole);
            // Legacy lists must still prefer Data/Character over Data/Spr.
            foreach (var location in SafePathResolver.MediaLocations(relative, sprDataPath, charDataPath))
            {
                if (location.root == sprDataPath) continue;
                if (!SafePathResolver.TryResolveUnderRoot(location.root, location.name, out uri, out var local, out _)
                    || (local != null && !File.Exists(local))) continue;
                extra = location.root == extraSpr;
                return true;
            }
            return SafePathResolver.TryResolveMedia(sprDataPath, relative, out uri, out _, out _);
        }

        private IEnumerator LoadAndCreateCharacterGameObject(string nameId, float scale, string charFolder, string[] charImgList,
            Material stateMaterial, PortraitLoad request, string root = null)
        {
            var expectedVersion = RuntimeAssetRegistry.Shared.GetScopeVersion(AssetRegistryScope);
            var charSpriteDic = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);
            var createdTextures = new List<Texture2D>();
            var createdSprites = new List<Sprite>();
            Sprite firstSprite = null;
            string extraFolder = null;
            var trimmedFolder = (charFolder ?? string.Empty).Trim();

            if (charImgList != null)
            {
                foreach (var i in charImgList)
                {
                    var sImg = i?.Trim();
                    if (string.IsNullOrEmpty(sImg)) continue;

                    var relSubPath = string.IsNullOrEmpty(trimmedFolder) ? sImg : $"{trimmedFolder}/{sImg}";
                    if (!TryResolveCharacterImage(root, relSubPath, out var imgUri, out var extra))
                    {
                        DestroyTemporarySpritesAndTextures(createdSprites, createdTextures);
                        yield break;
                    }

                    byte[] imageData;
                    using (var uwr = UnityWebRequest.Get(imgUri))
                    {
                        yield return uwr.SendWebRequest();
                        if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion))
                        {
                            DestroyTemporarySpritesAndTextures(createdSprites, createdTextures);
                            yield break;
                        }
                        if (!CheckWebRequestSuccess(uwr, imgUri, debugConsole))
                        {
                            DestroyTemporarySpritesAndTextures(createdSprites, createdTextures);
                            yield break;
                        }
                        imageData = uwr.downloadHandler.data;
                    }

                    var texture = new Texture2D(1, 1);
                    if (!texture.LoadImage(imageData))
                    {
                        RuntimeAssetRegistry.DestroyUnityObject(texture);
                        DestroyTemporarySpritesAndTextures(createdSprites, createdTextures);
                        var msg = $"Failed to decode character image: {imgUri}";
                        Debug.LogError(msg);
                        debugConsole?.PrintLog($"<color=red>{msg}</color>");
                        yield break;
                    }

                    var spriteKey = Path.GetFileNameWithoutExtension(sImg);
                    texture.name = spriteKey;
                    createdTextures.Add(texture);

                    // Anchor all expressions at the same baseline. Preserve the legacy Character pivot.
                    if (firstSprite == null && extra)
                        extraFolder = Path.GetFileName(Path.GetDirectoryName(relSubPath)) ?? string.Empty;
                    var pivot = new Vector2(0.5f, extraFolder != null ? 0f : 0.4f);
                    var sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), pivot);
                    sprite.name = spriteKey;
                    createdSprites.Add(sprite);

                    // KeiEditor writes the full filename. Legacy scripts use its stem.
                    charSpriteDic[Path.GetFileName(sImg)] = sprite;
                    charSpriteDic[spriteKey] = sprite;
                    if (firstSprite == null)
                    {
                        firstSprite = sprite;
                    }
                }
            }

            if (charSpriteDic.Count == 0 || firstSprite == null)
            {
                DestroyTemporarySpritesAndTextures(createdSprites, createdTextures);
                var msg = $"Failed to load character '{nameId}': no valid sprites loaded from '{trimmedFolder}'.";
                Debug.LogError(msg);
                debugConsole?.PrintLog($"<color=red>{msg}</color>");
                yield break;
            }

            if (!RuntimeAssetRegistry.Shared.IsScopeVersionCurrent(AssetRegistryScope, expectedVersion))
            {
                DestroyTemporarySpritesAndTextures(createdSprites, createdTextures);
                yield break;
            }

            var charBaseClone = Instantiate(sprBaseGo);
            charBaseClone.name = nameId;
            var charGo = charBaseClone.transform.Find("SprObject").gameObject;
            if (extraFolder != null)
            {
                characterOffsets.Refresh(SafePathResolver.ExtraDirectory(sprDataPath));
                characterOffsets.Apply(charGo.transform, extraFolder);
            }
            charGo.transform.localScale = new Vector3(scale, scale, 1);

            var handle = new SpriteSetHandle
            {
                RootObject = charBaseClone
            };
            handle.Sprites.AddRange(createdSprites);
            handle.Textures.AddRange(createdTextures);

            Material initialMat = null;
            if (stateMaterial != null)
            {
                initialMat = new Material(stateMaterial)
                {
                    name = stateMaterial.name + " (Instance)",
                    hideFlags = HideFlags.HideAndDontSave
                };
                SprState.ConfigureStraightAlphaMode(initialMat, true);
                handle.Materials.Add(initialMat);
            }

            var charSprite = charGo.AddComponent(typeof(SpriteRenderer)) as SpriteRenderer;
            if (charSprite != null)
            {
                charSprite.sprite = firstSprite;
                if (initialMat != null)
                {
                    charSprite.sharedMaterial = initialMat;
                }
            }

            charGo.GetComponent<SprState>().CharInit(charSpriteDic, defMaterial, commMaterial);
            charGo.GetComponent<OldSprEmotion>().InitEmoticon(scale);

            RegisterLoadedSpr(nameId, charGo, handle, request, extraFolder);
        }

        public void DimAllActiveCharacters()
        {
            for (var i = 0; i < showList.Count; i++)
            {
                var s = showList[i];
                if (!ssList.TryGetValue(s, out var sprGo) || sprGo == null) continue;
                var sprState = sprGo.GetComponent<SprState>();
                if (sprState == null) continue;
                SetLighting(sprState, NonSpeakerBrightness);
            }
        }

        public void TextWithHl(string nameId)
        {
            var isAll = string.Equals(nameId, "all", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(nameId, "#all", StringComparison.OrdinalIgnoreCase);
            HashSet<string> multiSpeakers = null;
            if (!isAll && !string.IsNullOrEmpty(nameId) && nameId.IndexOf('+') >= 0)
            {
                multiSpeakers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var part in nameId.Split('+'))
                {
                    var trimmed = part.Trim();
                    if (trimmed.Length > 0) multiSpeakers.Add(trimmed);
                }
            }

            foreach (var s in showList)
            {
                if (!ssList.TryGetValue(s, out var sprGo) || sprGo == null) continue;
                var isSpeaker = isAll
                    || (multiSpeakers != null ? multiSpeakers.Contains(s) : s == nameId);

                var sprState = sprGo.GetComponent<SprState>();
                if (sprState == null) continue;
                if (isSpeaker)
                {
                    SetLighting(sprState, 1f);
                }
                else
                {
                    SetLighting(sprState, NonSpeakerBrightness);
                }
            }
        }

        public static bool TryResolveSlotAlias(string token, bool allowBareSlotNumber, out float x, out float defaultZ)
        {
            return TryResolveSlotAlias(token, allowBareSlotNumber, out x, out _, out defaultZ, out _);
        }

        public static bool TryResolveSlotAlias(
            string token,
            bool allowBareSlotNumber,
            out float x,
            out float y,
            out float defaultZ,
            out float slotScale)
        {
            x = 0f;
            y = 0f;
            defaultZ = 0f;
            slotScale = 1f;
            if (string.IsNullOrWhiteSpace(token)) return false;

            switch (token.Trim().ToLowerInvariant())
            {
                case "f1":
                    x = SlotF1X;
                    slotScale = SlotFrontScale;
                    defaultZ = 0f;
                    return true;
                case "f2":
                    x = SlotF2X;
                    slotScale = SlotFrontScale;
                    defaultZ = 0f;
                    return true;
                case "f3":
                    x = SlotF3X;
                    slotScale = SlotFrontScale;
                    defaultZ = 0f;
                    return true;
                case "f4":
                    x = SlotF4X;
                    slotScale = SlotFrontScale;
                    defaultZ = 0f;
                    return true;
                case "f5":
                    x = SlotF5X;
                    slotScale = SlotFrontScale;
                    defaultZ = 0f;
                    return true;
                case "b1":
                    x = SlotB1X;
                    y = SprMove.BackSlotY;
                    defaultZ = 0f;
                    slotScale = SlotBackScale;
                    return true;
                case "b2":
                    x = SlotB2X;
                    y = SprMove.BackSlotY;
                    defaultZ = 0f;
                    slotScale = SlotBackScale;
                    return true;
                case "b3":
                    x = SlotB3X;
                    y = SprMove.BackSlotY;
                    defaultZ = 0f;
                    slotScale = SlotBackScale;
                    return true;
                default:
                    return false;
            }
        }

        public static bool TryParseTargetX(
            string token,
            bool allowBareSlotNumber,
            out float x,
            out bool hasDefaultZ,
            out float defaultZ)
        {
            return TryParseTargetX(token, allowBareSlotNumber, out x, out _, out hasDefaultZ, out defaultZ, out _);
        }

        public static bool TryParseTargetX(
            string token,
            bool allowBareSlotNumber,
            out float x,
            out float y,
            out bool hasDefaultZ,
            out float defaultZ,
            out float slotScale)
        {
            x = 0f;
            y = 0f;
            hasDefaultZ = false;
            defaultZ = 0f;
            slotScale = 1f;
            if (string.IsNullOrWhiteSpace(token)) return false;

            if (allowBareSlotNumber)
            {
                if (TryResolveSlotAlias(token, true, out x, out y, out defaultZ, out slotScale))
                {
                    hasDefaultZ = true;
                    return true;
                }

                return TryParseFloat(token, out x);
            }

            if (TryParseFloat(token, out x))
            {
                return true;
            }

            if (TryResolveSlotAlias(token, false, out x, out y, out defaultZ, out slotScale))
            {
                hasDefaultZ = true;
                return true;
            }

            return false;
        }

        private static bool TryParseFloat(string token, out float value)
        {
            return float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryParseAutoLayoutToggle(string token, out bool enabled)
        {
            enabled = false;
            if (string.IsNullOrWhiteSpace(token)) return false;

            switch (token.Trim().ToLowerInvariant())
            {
                case "on":
                case "true":
                case "1":
                    enabled = true;
                    return true;
                case "off":
                case "false":
                case "0":
                    enabled = false;
                    return true;
                default:
                    return false;
            }
        }

        private void ApplySlotPosition(
            string id,
            GameObject sprGo,
            float targetX,
            float slotY,
            float slotScale)
        {
            var sprMove = sprGo.GetComponent<SprMove>();
            if (sprMove == null) return;

            sprMove.SetX(targetX);
            sprMove.ApplySlotTransform(slotY, slotScale);
            positionedSprites.Add(id);
        }

        private void RemoveFromShowList(string id)
        {
            showList.Remove(id);
            positionedSprites.Remove(id);
            movedAwayFromSlot.Remove(id);
            displacedRows.Remove(id);
            movedRows.Remove(id);
            if (controllerTargets.TryGetValue(id, out var slot))
            {
                for (var i = 0; i < showList.Count; i++)
                {
                    var other = showList[i];
                    if (other != id && controllerTargets.TryGetValue(other, out var otherSlot) && otherSlot == slot)
                    {
                        controllerTargets.Remove(id);
                        break;
                    }
                }
            }
        }

        private void SlideSpriteIn(string id, GameObject sprGo, bool fromRight, string[] l, PortraitEntry entry, bool group, int source)
        {
            var sprMove = sprGo.GetComponent<SprMove>();
            if (sprMove == null) return;

            sprGo.GetComponent<SprAnimation>()?.BeginEntrance(entry?.Applied);

            var targetX = sprMove.GetX();
            var hasExplicitPos = false;
            if (l.Length >= 4 &&
                TryParseTargetX(l[3], true, out var parsedX, out var slotY, out _, out _, out var slotScale))
            {
                targetX = parsedX;
                sprMove.ApplySlotTransform(slotY, slotScale);
                positionedSprites.Add(id);
                hasExplicitPos = true;
            }
            else if (!group && autoLayoutEnabled)
            {
                sprMove.ApplySlotTransform(0f, 1f);
            }

            AddToShowList(id);
            ApplyPortraitQueue(id, sprGo, source, entry);
            if (!group && !hasExplicitPos && autoLayoutEnabled)
            {
                ApplyLayout(autoLayoutSpeed);
                targetX = sprMove.GetEffectiveX();
            }
            SetSpriteVisibilityDirect(sprGo, true);
            sprMove.SlideInFromSide(fromRight, targetX, source: source,
                restoreSourceScale: !hasExplicitPos && controllerTargets.TryGetValue(id, out var bound) && bound == source);
        }

        private void SlideSpriteOut(string id, GameObject sprGo, bool toRight)
        {
            var sprMove = sprGo.GetComponent<SprMove>();
            if (sprMove == null) return;

            // Remove from showList immediately so concurrent ApplyLayout calls cannot
            // interrupt the slide-out coroutine and pull the exiting sprite back on stage.
            RemoveFromShowList(id);
            if (autoLayoutEnabled && showList.Count > 0) ApplyLayout(autoLayoutSpeed);

            controllerTargets.TryGetValue(id, out var source);
            sprMove.SlideOutToSide(toRight, () => SetSpriteVisibilityDirect(sprGo, false), source: source);
        }

        private void FallDownSprite(string id, GameObject sprGo, bool toRight, bool autoHide, PortraitEntry entry)
        {
            var sprAnim = sprGo.GetComponent<SprAnimation>();
            if (sprAnim == null) return;

            if (autoHide)
            {
                sprGo.GetComponent<SprMove>()?.HoldDeparturePosition();
                sprAnim.FallDown(toRight, () =>
                {
                    SetSpriteVisibilityDirect(sprGo, false);
                    RemoveFromShowList(id);
                    if (autoLayoutEnabled && showList.Count > 0) ApplyLayout(autoLayoutSpeed);
                }, restoreBaselineOnComplete: true, record: entry?.Applied);
            }
            else
            {
                sprAnim.FallDown(toRight, null, restoreBaselineOnComplete: false, record: entry?.Applied);
            }
        }

        private void AddToShowList(string id)
        {
            if (!showList.Contains(id))
            {
                showList.Add(id);
            }
        }

        public void ApplyLayout(float speed = 0f)
        {
            // 收集有效条目 (id, sprGo, orderIndex)，orderIndex 为在 showList 中的先后顺序
            var entries = new List<(string id, GameObject sprGo, int orderIndex, float sortX)>(showList.Count);
            for (var orderIndex = 0; orderIndex < showList.Count; orderIndex++)
            {
                var id = showList[orderIndex];
                if (!ssList.TryGetValue(id, out var sprGo) || sprGo == null) continue;

                var sprMove = sprGo.GetComponent<SprMove>();
                // keep can put a full-size portrait in the back row, or vice versa.
                if (SelectorRow(id, sprMove != null && sprMove.IsBackRow ? 32 : 1) == 32) continue;

                var sortX = sprMove != null && positionedSprites.Contains(id)
                    ? sprMove.GetEffectiveX()
                    : float.PositiveInfinity;
                entries.Add((id, sprGo, orderIndex, sortX));
            }

            var count = entries.Count;
            if (count == 0) return;

            // 稳定排序：已定位者按有效 X 升序，未定位者 (+Inf) 排在最后；相等时按 orderIndex 升序
            entries.Sort((a, b) =>
            {
                var cmp = a.sortX.CompareTo(b.sortX);
                return cmp != 0 ? cmp : a.orderIndex.CompareTo(b.orderIndex);
            });

            for (var i = 0; i < count; i++)
            {
                var sprGo = entries[i].sprGo;
                var sprMove = sprGo.GetComponent<SprMove>();
                if (sprMove == null) continue;

                float targetX;
                switch (count)
                {
                    case 1:
                        targetX = Layout1X[i];
                        break;
                    case 2:
                        targetX = Layout2X[i];
                        break;
                    case 3:
                        targetX = Layout3X[i];
                        break;
                    case 4:
                        targetX = Layout4X[i];
                        break;
                    case 5:
                        targetX = Layout5X[i];
                        break;
                    default:
                        var t = (float)i / (count - 1);
                        targetX = Mathf.Lerp(SlotF1X, SlotF5X, t);
                        break;
                }

                if (speed > 0f)
                {
                    if (ReplayingKnownTime) ReplayLayoutMoving = true;
                    sprMove.Move2X(targetX, speed);
                }
                else
                {
                    sprMove.SetX(targetX);
                }

                positionedSprites.Add(entries[i].id);
            }
        }

        internal Dictionary<int, int> AnimationTracks;
        internal void InterruptReplayFall(string id)
        {
            void Cancel(string member)
            {
                if (ssList.TryGetValue(member, out var go) && go != null && go.activeInHierarchy)
                    go.GetComponent<SprAnimation>()?.InterruptReplayFall();
            }
            if (TryResolveBatchTargets(id, out var targets, out _))
                foreach (var member in targets) Cancel(member);
            else Cancel(id);
        }

        internal float NextLayoutDeparture(int fps)
        {
            var next = float.PositiveInfinity;
            if (!AutoLayoutMoves) return next;
            foreach (var go in ssList.Values)
                if (go != null && go.activeInHierarchy && go.TryGetComponent<SprAnimation>(out var anim))
                    next = Mathf.Min(next, anim.TimeToReplayDeparture(fps));
            return next;
        }

        internal void AdvanceReplayFalls(float seconds, bool beforeUpdate = false)
        {
            foreach (var go in ssList.Values)
                if (go != null && go.activeInHierarchy)
                    go.GetComponent<SprAnimation>()?.AdvanceReplayFall(seconds, VideoExportController.ExportFrameRate, beforeUpdate);
        }

        internal void ReplayAnimationWait(float seconds)
        {
            var rate = VideoExportController.ExportFrameRate;
            foreach (var go in ssList.Values)
            {
                if (go == null) continue;
                var active = seconds;
                if (!go.activeInHierarchy)
                {
                    if (!replayFades.TryGetValue(go, out var left)) continue;
                    active = Mathf.Min(seconds, left);
                    // At equality this is the last active frame. A second
                    // hide can still restart the fade before deactivation.
                    if (seconds > left + 1e-7f) replayFades.Remove(go);
                    else replayFades[go] = Mathf.Max(0, left - seconds);
                }
                if (replayActivations.Remove(go) && rate > 0) active -= 1f / rate;
                if (active > 0) go.GetComponent<SprState>()?.ReplayAnimationWait(active);
            }
        }

        // Only the explicit target may span words. Keep the original spelling of
        // numeric arguments, including quotes which make a speed invalid.
        internal static string[] SplitSpriteOperands(string line) =>
            ScriptPreprocessorCore.TrySlotMove(line, out var move) ? move :
                ScriptPreprocessorCore.PlaybackAxisOperands(RawSpriteOperands(line));

        private static string[] RawSpriteOperands(string line)
        {
            var separators = new[] { ' ', '\t' };
            var parts = line.Split(separators, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) return parts;
            int target = parts[0].Equals("spr", StringComparison.OrdinalIgnoreCase) ? 2 :
                parts[0].Equals("s", StringComparison.OrdinalIgnoreCase) ? 1 : -1;
            if (target < 0 || (parts[target][0] != '"' && parts[target][0] != '`')) return parts;
            int start = 0;
            for (int i = 0; i <= target; ++i)
            {
                while (start < line.Length && (line[start] == ' ' || line[start] == '\t')) start++;
                if (i < target) start += parts[i].Length;
            }
            char quote = line[start];
            for (int i = start + 1; i < line.Length; ++i)
            {
                if (quote == '"' && line[i] == '\\') { i++; continue; }
                if (line[i] != quote) continue;
                if (i + 1 < line.Length && line[i + 1] != ' ' && line[i + 1] != '\t') return parts;
                string id = CommandTokenizer.SplitValues(line.Substring(start, i - start + 1))[0];
                var tail = line.Substring(i + 1).Split(separators, StringSplitOptions.RemoveEmptyEntries);
                Array.Resize(ref parts, target + 1 + tail.Length);
                parts[target] = id;
                Array.Copy(tail, 0, parts, target + 1, tail.Length);
                return parts;
            }
            return parts;
        }

        public void SprCommand(string sprCommand) => SprCommand(sprCommand, null);

        internal void SprCommand(string sprCommand, PortraitEntry entry)
        {
            if (string.IsNullOrWhiteSpace(sprCommand)) return;

            var trimmed = sprCommand.TrimStart();
            if (trimmed.StartsWith("//", StringComparison.Ordinal)) return;

            bool slotMove = ScriptPreprocessorCore.TrySlotMove(trimmed, out var tokens);
            if (!slotMove) tokens = ScriptPreprocessorCore.PlaybackAxisOperands(RawSpriteOperands(trimmed));
            if (tokens.Length < 2) return;
            var legacy = tokens[0].Equals("spr", StringComparison.OrdinalIgnoreCase);
            if (!legacy && !tokens[0].Equals("s", StringComparison.OrdinalIgnoreCase)) return;
            if (IsLayoutCommand(tokens, legacy) && TryHandleLayoutCommand(tokens)) return;
            if (tokens.Length < 3)
            {
                if (!tokens[1].StartsWith("//", StringComparison.Ordinal)) LogUnknownSprOrCommand(tokens[1], trimmed);
                return;
            }
            ReadSpriteOperands(tokens, legacy, out var id, out var verb);
            ExecuteSpriteCommand(id, verb, tokens, trimmed, entry, slotMove);
        }

        private static void SetSpriteVisibilityDirect(GameObject sprGo, bool visible)
        {
            var sprState = sprGo.GetComponent<SprState>();
            if (sprState != null) sprState.CancelTransitionState(visible);
            else sprGo.SetActive(visible);
        }

        // Hidden portraits cannot run Update. Keep their independent curves on
        // the factory so time advances while hidden and even at scale zero.
        private sealed class PortraitTween
        {
            internal Component Owner;
            internal Action<float> Apply;
            internal float From, To, Seconds, Elapsed;
        }

        private readonly List<PortraitTween> portraitTweens = new List<PortraitTween>();

        private void SetLighting(SprState state, float value, float seconds = 0f) =>
            TweenPortrait(state, state.HighlightValue, value, seconds, state.HighLight);

        private void TweenPortrait(Component owner, float from, float to, float seconds, Action<float> apply)
        {
            for (int i = portraitTweens.Count - 1; i >= 0; --i)
                if (portraitTweens[i].Owner == owner && portraitTweens[i].Apply == apply) portraitTweens.RemoveAt(i);
            if (seconds <= 0f || from == to) { apply(to); return; }
            portraitTweens.Add(new PortraitTween { Owner = owner, From = from, To = to, Seconds = seconds, Apply = apply });
        }

        private void Update() => AdvancePortraitTweens(VideoExportController.ScenarioRenderDelta);

        internal void AdvancePortraitTweens(float delta)
        {
            for (int i = portraitTweens.Count - 1; i >= 0; --i)
            {
                var tween = portraitTweens[i];
                tween.Elapsed += delta;
                bool done = tween.Elapsed >= tween.Seconds;
                if (done || !tween.Owner) portraitTweens.RemoveAt(i);
                if (tween.Owner) tween.Apply(done ? tween.To : Mathf.Lerp(tween.From, tween.To,
                    OfficialScenarioSpace.EaseOutQuad(tween.Elapsed / tween.Seconds)));
            }
        }

        private void HideAllSprites(bool direct)
        {
            foreach (var kv in ssList)
            {
                if (kv.Value == null || !kv.Value.activeSelf) continue;

                if (direct)
                {
                    SetSpriteVisibilityDirect(kv.Value, false);
                }
                else
                {
                    var sprState = kv.Value.GetComponent<SprState>();
                    if (sprState != null) sprState.Hide();
                }
            }

            foreach (var request in loading.Values) request.Cancel();
            showList.Clear();
            positionedSprites.Clear();
            movedAwayFromSlot.Clear();
            displacedRows.Clear();
            movedRows.Clear();
        }

        private bool TryHandleLayoutCommand(string[] l)
        {
            if (l.Length < 2) return false;

            if (l[1].Equals("layout", StringComparison.OrdinalIgnoreCase))
            {
                var speed = 0f;
                if (l.Length >= 3 && !TryParseFloat(l[2], out speed))
                {
                    return true;
                }

                ApplyLayout(speed);
                return true;
            }

            if (l[1].Equals("autolayout", StringComparison.OrdinalIgnoreCase))
            {
                if (l.Length < 3 || !TryParseAutoLayoutToggle(l[2], out var enabled))
                {
                    return true;
                }

                var speed = 0f;
                if (l.Length >= 4 && !TryParseFloat(l[3], out speed))
                {
                    return true;
                }

                autoLayoutEnabled = enabled;
                autoLayoutSpeed = enabled ? speed : 0f;
                if (autoLayoutEnabled && showList.Count > 0)
                {
                    ApplyLayout(autoLayoutSpeed);
                }

                return true;
            }

            return false;
        }

        internal bool IsTimedLayout(string line)
        {
            var tokens = SplitSpriteOperands(line);
            if (tokens.Length < 2) return false;
            var head = tokens[0].ToLowerInvariant();
            if ((head != "spr" && head != "s") || !IsLayoutCommand(tokens, head == "spr")) return false;
            var automatic = tokens[1].Equals("autolayout", StringComparison.OrdinalIgnoreCase);
            if (automatic && (tokens.Length < 3 || !TryParseAutoLayoutToggle(tokens[2], out _))) return false;
            int speed = automatic ? 3 : 2;
            return tokens.Length == speed || tokens.Length == speed + 1 &&
                TryParseFloat(tokens[speed], out var value) && float.IsFinite(value);
        }

        internal bool IsLayoutCommand(string[] tokens, bool legacy) =>
            (legacy || tokens.Length == 2 || !ssList.ContainsKey(tokens[1])) &&
            (tokens[1].Equals("layout", StringComparison.OrdinalIgnoreCase) ||
             tokens[1].Equals("autolayout", StringComparison.OrdinalIgnoreCase));

        internal void ReadSpriteOperands(string[] tokens, bool legacy, out string id, out string verb)
        {
            var reversed = legacy || (!HasLoadedSpr(tokens[1]) && !loading.ContainsKey(tokens[1]) && GroupMask(tokens[2]) != 0 &&
                (tokens[1].Equals("hide", StringComparison.OrdinalIgnoreCase) ||
                 tokens[1].Equals("hideD", StringComparison.OrdinalIgnoreCase)));
            id = tokens[reversed ? 2 : 1];
            verb = tokens[reversed ? 1 : 2];
        }

        private void LogUnknownSprOrCommand(string id, string sprCommand)
        {
            var msg = $"[ArisStudio] Unknown command or unloaded character '{id}': {sprCommand}";
            Debug.LogWarning(msg);
            if (debugConsole != null)
            {
                debugConsole.PrintLog($"<color=yellow>{msg}</color>");
            }
        }

        private bool TryResolveBatchTargets(string id, out List<string> targets, out bool isAllSelector)
        {
            targets = null;
            isAllSelector = false;
            if (string.IsNullOrWhiteSpace(id) || ssList.ContainsKey(id) || loading.ContainsKey(id)) return false;

            var mask = GroupMask(id);
            if (mask == 0) return false;
            isAllSelector = mask == 255;
            // Preserve AS layout order for visible IDs, and include occupied hidden controllers.
            targets = new List<string>(showList.Count);
            foreach (var visible in showList)
            {
                var target = controllerTargets.TryGetValue(visible, out var bound)
                    ? bound
                    : (displacedRows.TryGetValue(visible, out var row) ? row : 1);
                if ((mask & SelectorRow(visible, target)) != 0) targets.Add(visible);
            }
            foreach (var pair in controllerTargets)
            {
                if ((mask & SelectorRow(pair.Key, pair.Value)) != 0 && !showList.Contains(pair.Key)) targets.Add(pair.Key);
            }
            foreach (var pair in displacedRows)
            {
                if ((mask & SelectorRow(pair.Key, pair.Value)) != 0 && !showList.Contains(pair.Key) &&
                    loading.ContainsKey(pair.Key) && !targets.Contains(pair.Key))
                {
                    targets.Add(pair.Key);
                }
            }

            // A free-position entrance can still be loading, without a controller or displacement.
            foreach (var pair in loading)
                if (pair.Value.Showing && movedRows.TryGetValue(pair.Key, out var moved) &&
                    (mask & moved) != 0 && !targets.Contains(pair.Key)) targets.Add(pair.Key);

            return true;
        }

        private void ExecuteSpriteCommand(string id, string verb, string[] l, string sprCommand, PortraitEntry entry, bool slotMove)
        {
            var normalizedVerb = (verb ?? string.Empty).Trim().ToLowerInvariant();
            if (TryResolveBatchTargets(id, out var batchTargets, out var isAllSelector))
            {
                // Group moves without keep have already been lowered to legacy operands.
                // Do not grant the new form to a selector that isn't an individual ID.
                if (slotMove) return;
                if (isAllSelector && (normalizedVerb == "hide" || normalizedVerb == "hided"))
                {
                    HideAllSprites(normalizedVerb == "hided");
                    return;
                }

                for (var i = 0; i < batchTargets.Count; i++)
                {
                    var targetId = batchTargets[i];
                    if (ssList.TryGetValue(targetId, out var targetGo) && targetGo != null)
                    {
                        ExecuteSingleSpriteCommand(targetId, targetGo, normalizedVerb, l, entry, group: true);
                    }
                    else DeferPortraitCommand(targetId, normalizedVerb, l, entry, group: true);
                }

                if ((normalizedVerb == "hide" || normalizedVerb == "hided") &&
                    autoLayoutEnabled && showList.Count > 0)
                {
                    ApplyLayout(autoLayoutSpeed);
                }
                return;
            }

            // Commit selector membership once in dispatch order, before asynchronous asset IO.
            if (HasLoadedSpr(id) || loading.ContainsKey(id))
            {
                if (slotMove) movedRows[id] = ScenarioAdvanceRules.SlotMask(l[3]) >= 32 ? 32 : 1;
                else if ((IsEntrance(normalizedVerb) || normalizedVerb == "slot") &&
                    (l.Length >= 4 ? TryParseTargetX(l[3], true, out _, out _, out _) :
                        autoLayoutEnabled || ((normalizedVerb == "al" || normalizedVerb == "ar") && controllerTargets.ContainsKey(id))))
                {
                    movedRows.Remove(id);
                    if (l.Length < 4 && (normalizedVerb == "al" || normalizedVerb == "ar"))
                        movedAwayFromSlot.Remove(id);
                }
            }

            // Resolve before queueing IO so the controller is claimed in script order.
            if (normalizedVerb == "slot" && l.Length >= 4 && !showList.Contains(id) &&
                (!loading.TryGetValue(id, out var pending) || !pending.Showing))
            {
                if ((HasLoadedSpr(id) || loading.ContainsKey(id)) &&
                    TryParseTargetX(l[3], true, out _, out _, out _))
                {
                    controllerTargets.Remove(id);
                    movedAwayFromSlot.Remove(id);
                    displacedRows.Remove(id);
                    presetSlots[id] = l[3];
                    return;
                }
            }
            if (IsEntrance(normalizedVerb) && presetSlots.TryGetValue(id, out var preset))
            {
                if (l.Length == 3 && !autoLayoutEnabled) l = new[] { l[0], l[1], l[2], preset };
                presetSlots.Remove(id);
            }

            if (!ssList.TryGetValue(id, out var sprGo) || sprGo == null)
            {
                if (DeferPortraitCommand(id, normalizedVerb, l, entry, group: false, slotMove: slotMove)) return;
                if (!string.IsNullOrWhiteSpace(id) && !id.StartsWith("//", StringComparison.Ordinal))
                {
                    LogUnknownSprOrCommand(id, sprCommand);
                }
                return;
            }

            ExecuteSingleSpriteCommand(id, sprGo, normalizedVerb, l, entry, group: false, slotMove: slotMove);
        }

        // Playback can outlast the preload wait. Capture the entry now; a callback must
        // not read the current line's order, or revive a declaration cancelled by hide.
        private bool DeferPortraitCommand(string id, string verb, string[] args, PortraitEntry entry, bool group, bool slotMove = false)
        {
            if (!loading.TryGetValue(id, out var request)) return false;
            if (verb == "z")
            {
                SetPortraitLayer(id, args);
                return true;
            }
            if (verb == "hide" || verb == "hided")
            {
                request.Cancel();
                movedAwayFromSlot.Remove(id);
                displacedRows.Remove(id);
                movedRows.Remove(id);
            }
            else
            {
                if (IsEntrance(verb)) { request.Showing = true; request.BaseX = request.BaseY = null; }
                int? target = IsEntrance(verb) || (verb == "slot" && request.Showing)
                    ? ResolvePortraitTarget(id, args, group) : (int?)null;
                if (target.HasValue && ScenarioAdvanceRules.TryGetSlotX(target.Value, out var sourceX))
                {
                    request.BaseX = sourceX;
                    request.BaseY = target.Value >= 32 ? ScenarioVocabulary.SlotBackYOffsetPx * ScenarioAdvanceRules.WorldUnitsPerPixel : 0f;
                }
                if (!group && request.Showing && request.BaseX.HasValue && verb == "offset" &&
                    ScriptPreprocessorCore.TryReadOffset(args, 3, out var dx, out var dy, out _))
                {
                    request.BaseX += dx;
                    request.BaseY = (request.BaseY ?? 0f) + dy;
                    UpdateMovedAwayState(id, request.BaseX.Value, 0, request.BaseY);
                }
                if (!group && request.Showing && args.Length >= 4 &&
                    (verb == "pos" || verb == "x" ||
                    ((verb == "move" || verb == "movex") && ScriptPreprocessorCore.TryReadMoveX(args, 3, out _, out _))))
                {
                    if (TryParseTargetX(args[3], verb == "pos", out var targetX, out var slotY, out var isNamedSlot, out _, out _))
                    {
                        request.BaseX = targetX;
                        if (isNamedSlot || verb == "pos") request.BaseY = slotY;
                        UpdateMovedAwayState(id, targetX, isNamedSlot ? ScenarioAdvanceRules.SlotMask(args[3]) : 0, request.BaseY);
                    }
                }
                if (!group && request.Showing && verb == "movexy" &&
                    ScriptPreprocessorCore.TryReadMoveXY(args, 3, out var xyX, out var xyY, out _, out _))
                {
                    request.BaseX = xyX;
                    request.BaseY = xyY;
                    UpdateMovedAwayState(id, xyX, 0, xyY);
                }
                // Reserve in script order, commit only when a non-cancelled entrance runs.
                var first = IsEntrance(verb) ? nextEntrance++ : -1;
                request.Commands.Add(go =>
                {
                    if (first >= 0 && !portraitOrder.ContainsKey(id)) portraitOrder[id] = (0, first);
                    ExecuteSingleSpriteCommand(id, go, verb, args, entry, group, target, slotMove);
                });
            }
            return true;
        }

        private void ExecuteSingleSpriteCommand(
            string id,
            GameObject sprGo,
            string normalizedVerb,
            string[] l,
            PortraitEntry entry,
            bool group,
            int? deferredTarget = null, bool slotMove = false)
        {
            switch (normalizedVerb)
            {
                // SprState
                case "show":
                case "showd":
                {
                    sprGo.GetComponent<SprAnimation>()?.BeginEntrance(entry?.Applied);

                    var hasExplicitPos = false;
                    if (l.Length >= 4 &&
                        TryParseTargetX(l[3], true, out var targetX, out var slotY, out _, out _, out var slotScale))
                    {
                        ApplySlotPosition(id, sprGo, targetX, slotY, slotScale);
                        hasExplicitPos = true;
                    }

                    var sprMove = sprGo.GetComponent<SprMove>();
                    if (sprMove != null && !hasExplicitPos)
                    {
                        sprMove.RestoreSlideOutPosition();
                        if (!group && autoLayoutEnabled)
                        {
                            // Unpositioned entrance under autolayout brings a previously back-row sprite
                            // back into the front-row auto-layout pool.
                            sprMove.ApplySlotTransform(0f, 1f);
                        }
                        sprMove.SetX(sprMove.GetX());
                    }

                    ApplyPortraitQueue(id, sprGo, deferredTarget ?? ResolvePortraitTarget(id, l, group), entry);

                    if (normalizedVerb == "showd")
                    {
                        SetSpriteVisibilityDirect(sprGo, true);
                    }
                    else
                    {
                        sprGo.GetComponent<SprState>().Show();
                    }

                    AddToShowList(id);
                    if (!group && !hasExplicitPos && autoLayoutEnabled)
                    {
                        ApplyLayout(autoLayoutSpeed);
                    }

                    break;
                }
                case "hide":
                {
                    sprGo.GetComponent<SprState>().Hide();
                    RemoveFromShowList(id);
                    if (!group && autoLayoutEnabled && showList.Count > 0) ApplyLayout(autoLayoutSpeed);
                    break;
                }
                case "hided":
                {
                    SetSpriteVisibilityDirect(sprGo, false);
                    RemoveFromShowList(id);
                    if (!group && autoLayoutEnabled && showList.Count > 0) ApplyLayout(autoLayoutSpeed);
                    break;
                }
                case "scale":
                case "hl":
                case "alpha":
                {
                    if (!ScriptPreprocessorCore.TryReadTween(l, normalizedVerb != "scale", out var value, out var duration)) break;
                    if (normalizedVerb == "hl") SetLighting(sprGo.GetComponent<SprState>(), value, duration);
                    else if (normalizedVerb == "alpha")
                    {
                        var state = sprGo.GetComponent<SprState>();
                        TweenPortrait(state, state.AuthorOpacity, value, duration, state.SetAuthorOpacity);
                    }
                    else
                    {
                        var move = sprGo.GetComponent<SprMove>();
                        TweenPortrait(move, move.CustomScale, value, duration, move.SetCustomScale);
                    }
                    break;
                }
                case "skin":
                {
                    if (l.Length >= 4) sprGo.GetComponent<SprState>().SetSkin(l[3]);
                    break;
                }
                case "spine":
                case "trackclear":
                {
                    // The actor is already decoded. Retokenize only the animation
                    // arguments so a space in its ID cannot shift the track.
                    if (l.Length < 4) break;
                    var args = ScriptPreprocessorCore.AnimationTokens(string.Join(" ", l, 3, l.Length - 3));
                    if (args.Length == 0) break;
                    var actor = sprGo.GetComponent<SprState>();
                    if (normalizedVerb == "trackclear")
                    {
                        if (args.Length != 1) break;
                        if (args[0].Equals("all", StringComparison.OrdinalIgnoreCase)) actor.RestoreAnimationTracks(null, ReplayingKnownTime);
                        else if (ScriptPreprocessorCore.TryAnimationTrack(args[0], out var logical))
                            actor.RestoreAnimationTracks(ScriptPreprocessorCore.AnimationSlot(AnimationTracks, logical), ReplayingKnownTime);
                    }
                    else if (ScriptPreprocessorCore.AnimationOptions(args, 1, false, out var track, out var loop))
                        actor.PlayAnimationTrack(args[0], ScriptPreprocessorCore.AnimationSlot(AnimationTracks, track), loop);
                    break;
                }

                case "state":
                {
                    if (l.Length >= 4) sprGo.GetComponent<SprState>().SetState(l[3], ReplayingKnownTime);
                    break;
                }

                // SprEmotion
                case "emo":
                {
                    if (l.Length >= 4) sprGo.GetComponent<OldSprEmotion>().PlayEmoticon(l[3]);
                    break;
                }
                case "emoinit":
                {
                    sprGo.GetComponent<OldSprEmotion>().InitEmoticon();
                    break;
                }

                // SprAnimation
                case "empty":
                case "idle":
                {
                    sprGo.GetComponent<SprAnimation>().Empty();
                    break;
                }
                case "jump":
                {
                    sprGo.GetComponent<SprAnimation>().Jump(entry?.Applied);
                    break;
                }
                case "hophop":
                {
                    sprGo.GetComponent<SprAnimation>().HopHop(entry?.Applied);
                    break;
                }
                case "greeting":
                {
                    sprGo.GetComponent<SprAnimation>().Greeting(entry?.Applied);
                    break;
                }

                // SprMove
                case "pos":
                case "slot":
                {
                    if (l.Length >= 4 &&
                        TryParseTargetX(l[3], true, out var targetX, out var slotY, out var hasDefaultZ, out _, out var slotScale))
                    {
                        sprGo.GetComponent<SprAnimation>()?.ReleaseHeldPose();
                        if (!group && normalizedVerb == "slot")
                            ApplyPortraitQueue(id, sprGo, deferredTarget ?? ResolvePortraitTarget(id, l, false), entry);
                        else if (!group)
                            UpdateMovedAwayState(id, targetX, hasDefaultZ ? ScenarioAdvanceRules.SlotMask(l[3]) : 0, slotY);
                        ApplySlotPosition(id, sprGo, targetX, slotY, slotScale);
                    }
                    break;
                }
                case "x":
                {
                    if (l.Length >= 4 &&
                        TryParseTargetX(l[3], false, out var targetX, out var slotY, out var isNamedSlot, out _, out var slotScale))
                    {
                        var sprMove = sprGo.GetComponent<SprMove>();
                        if (sprMove != null)
                        {
                            sprMove.SetX(targetX);
                            if (isNamedSlot) sprMove.ApplySlotTransform(slotY, slotScale);
                        }
                        if (!group)
                            UpdateMovedAwayState(id, targetX, isNamedSlot ? ScenarioAdvanceRules.SlotMask(l[3]) : 0, sprMove?.EffectiveBaseY);
                        positionedSprites.Add(id);
                    }
                    break;
                }
                case "y":
                {
                    if (l.Length >= 4 && TryParseFloat(l[3], out var yVal))
                    {
                        sprGo.GetComponent<SprMove>().SetY(yVal);
                    }
                    break;
                }
                case "z":
                    SetPortraitLayer(id, l);
                    break;
                case "move":
                case "movex":
                {
                    if (l.Length >= 4 &&
                        TryParseTargetX(l[3], false, out var targetX, out var slotY, out var isNamedSlot, out _, out var slotScale))
                    {
                        if (!ScriptPreprocessorCore.TryReadMoveX(l, 3, out var speed, out var duration))
                        {
                            break;
                        }

                        var targetSlot = isNamedSlot ? ScenarioAdvanceRules.SlotMask(l[3]) : 0;
                        var sprMove = sprGo.GetComponent<SprMove>();
                        sprMove?.Move2X(targetX, speed ?? 0f, isNamedSlot ? slotY : (float?)null, duration,
                            namedSlot: isNamedSlot, targetScale: slotMove && l.Length == 5 ? slotScale : (float?)null);
                        if (!group) UpdateMovedAwayState(id, targetX, targetSlot, sprMove?.EffectiveBaseY);
                        positionedSprites.Add(id);
                    }
                    break;
                }
                case "movexy":
                {
                    if (ScriptPreprocessorCore.TryReadMoveXY(l, 3, out var x, out var baseY, out var speed, out var duration))
                    {
                        // Base Y is the slot plane. Leave the independent local Y tween untouched.
                        sprGo.GetComponent<SprMove>()?.Move2X(x, speed ?? 0f, baseY, duration);
                        if (!group) UpdateMovedAwayState(id, x, 0, baseY);
                        positionedSprites.Add(id);
                    }
                    break;
                }
                case "movey":
                {
                    if (ScriptPreprocessorCore.TryReadMoveY(l, 3, out var yVal, out var speed, out var duration))
                    {
                        sprGo.GetComponent<SprMove>().Move2Y(yVal, speed, duration);
                    }
                    break;
                }
                case "offset":
                {
                    if (ScriptPreprocessorCore.TryReadOffset(l, 3, out var dx, out var dy, out var seconds))
                    {
                        var move = sprGo.GetComponent<SprMove>();
                        move?.Offset(dx, dy, seconds);
                        if (!group && move != null) UpdateMovedAwayState(id, move.GetEffectiveX(), 0, move.EffectiveBaseY);
                        positionedSprites.Add(id);
                    }
                    break;
                }
                case "close":
                {
                    sprGo.GetComponent<SprMove>().Close();
                    break;
                }
                case "back":
                {
                    sprGo.GetComponent<SprMove>().Back();
                    break;
                }
                case "shakerandom":
                    if (showList.Contains(id) && ScriptPreprocessorCore.TryShake(l, 3, out var shake))
                        sprGo.GetComponent<SprMove>()?.SetRandomShake(new StageShake(id.ToLowerInvariant(), shake));
                    break;
                case "shakex":
                {
                    if (l.Length >= 6 &&
                        TryParseFloat(l[3], out var xa) &&
                        TryParseFloat(l[4], out var xh) &&
                        TryParseFloat(l[5], out var xt))
                    {
                        sprGo.GetComponent<SprMove>().ShakeX(xa, xh, xt);
                    }
                    break;
                }
                case "shakey":
                {
                    if (l.Length >= 6 &&
                        TryParseFloat(l[3], out var ya) &&
                        TryParseFloat(l[4], out var yh) &&
                        TryParseFloat(l[5], out var yt))
                    {
                        sprGo.GetComponent<SprMove>().ShakeY(ya, yh, yt);
                    }
                    break;
                }
                default:
                {
                    switch (normalizedVerb)
                    {
                        case "al":
                            SlideSpriteIn(id, sprGo, true, l, entry, group, deferredTarget ?? ResolvePortraitTarget(id, l, group));
                            break;
                        case "ar":
                            SlideSpriteIn(id, sprGo, false, l, entry, group, deferredTarget ?? ResolvePortraitTarget(id, l, group));
                            break;
                        case "dl":
                            SlideSpriteOut(id, sprGo, false);
                            break;
                        case "dr":
                            SlideSpriteOut(id, sprGo, true);
                            break;
                        case "falldownl":
                        case "falldownleft":
                        {
                            var autoHide = Aris.Compiler.ScriptPreprocessorCore.IsDisappearingSpriteVerb(normalizedVerb, l.Length >= 4 ? l[3] : null);
                            FallDownSprite(id, sprGo, false, autoHide, entry);
                            break;
                        }
                        case "falldownr":
                        case "falldownright":
                        {
                            var autoHide = Aris.Compiler.ScriptPreprocessorCore.IsDisappearingSpriteVerb(normalizedVerb, l.Length >= 4 ? l[3] : null);
                            FallDownSprite(id, sprGo, true, autoHide, entry);
                            break;
                        }
                        case "falldownlauto":
                        case "falldownleftauto":
                            FallDownSprite(id, sprGo, false, true, entry);
                            break;
                        case "falldownrauto":
                        case "falldownrightauto":
                            FallDownSprite(id, sprGo, true, true, entry);
                            break;
                        case "falldownlkeep":
                        case "falldownleftkeep":
                            FallDownSprite(id, sprGo, false, false, entry);
                            break;
                        case "falldownrkeep":
                        case "falldownrightkeep":
                            FallDownSprite(id, sprGo, true, false, entry);
                            break;
                        case "stiff":
                            sprGo.GetComponent<SprAnimation>()?.Stiff(entry?.Applied);
                            break;
                        case "shake":
                            sprGo.GetComponent<SprAnimation>()?.Shake(entry?.Applied);
                            break;
                        case "signal":
                        case "comm":
                        case "hologram":
                        {
                            var enabled = l.Length < 4 || !TryParseAutoLayoutToggle(l[3], out var parsedToggle) || parsedToggle;
                            sprGo.GetComponent<SprState>()?.SetSignal(enabled);
                            break;
                        }
                        case "silhouette":
                        case "black":
                        {
                            var enabled = l.Length < 4 || !TryParseAutoLayoutToggle(l[3], out var parsedToggle) || parsedToggle;
                            sprGo.GetComponent<SprState>()?.SetSilhouette(enabled);
                            break;
                        }
                        case "whitesilhouette":
                        case "white":
                        {
                            var enabled = l.Length < 4 || !TryParseAutoLayoutToggle(l[3], out var parsedToggle) || parsedToggle;
                            sprGo.GetComponent<SprState>()?.SetWhiteSilhouette(enabled);
                            break;
                        }
                        case "glitch":
                        {
                            var enabled = l.Length < 4 || !TryParseAutoLayoutToggle(l[3], out var parsedToggle) || parsedToggle;
                            sprGo.GetComponent<SprState>()?.SetGlitch(enabled);
                            break;
                        }
                        case "filter":
                        {
                            var mode = l.Length >= 4 ? l[3] : "none";
                            var amount = 1f;
                            if (l.Length >= 5 && TryParseFloat(l[4], out var parsedAmount))
                            {
                                amount = Mathf.Clamp01(parsedAmount);
                            }
                            sprGo.GetComponent<SprState>()?.SetColorFilter(mode, amount);
                            break;
                        }
                        case "closed":
                            sprGo.GetComponent<SprMove>()?.Close();
                            break;
                        case "backd":
                            sprGo.GetComponent<SprMove>()?.Back();
                            break;
                    }
                    break;
                }
            }
        }
    }
}
