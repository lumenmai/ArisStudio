using System;
using System.Collections.Generic;
using System.Globalization;
using Aris.Compiler;
using ArisStudio.Core;
using ArisStudio.ScreenEffect;
using UnityEngine;
using UiAsset = ArisStudio.ScreenEffect.EffectPng.Asset;
using UnityEngine.UI;
using RichText;
using UiImage = UnityEngine.UI.Image;

namespace ArisStudio
{
    public partial class MainControl
    {
        private readonly Dictionary<int, HashSet<long>> disabledSelections = new Dictionary<int, HashSet<long>>();
        private const float QuestionScaleDuration = .35f;
        private const double QuestionCommitDelay = 35.0 / 60.0;
        private static readonly Color32 AnswerTextColor = new Color32(41, 65, 90, 255);
        private static readonly Color32 UsedAnswerTextColor = new Color32(134, 138, 145, 255);

        private static RectTransform InteractionRect(string name, Transform parent)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            return rect;
        }

        private static void StretchInteraction(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }

        private GameObject activeInteractionRoot;
        internal GameObject ActiveInteractionRoot => activeInteractionRoot;

        private RectTransform OpenInteractionRoot(string name, ActiveScenarioLine line, Color backdrop)
        {
            var root = InteractionRect(name, selectButton.transform.parent);
            root.SetSiblingIndex(selectButton.transform.GetSiblingIndex() + 1);
            StretchInteraction(root);
            var block = InteractionRect("BackBlock", root);
            StretchInteraction(block);
            block.gameObject.AddComponent<UiImage>().color = backdrop;
            activeInteractionRoot = root.gameObject;
            isSelecting = true;
            RegisterScenarioLineCleanup(line.Token, () =>
            {
                // Scene teardown can destroy this sibling before MainControl.OnDestroy runs.
                if (activeInteractionRoot == (root != null ? root.gameObject : null))
                {
                    activeInteractionRoot = null;
                }
                if (root == null) return;
                root.gameObject.SetActive(false);
                Destroy(root.gameObject);
            });
            return root;
        }

        private void ShowTouchZone(string command)
        {
            var line = activeScenarioLine;
            if (line == null || line.Owner != ScenarioAdvanceOwner.Touch ||
                !ScriptPreprocessorCore.TryReadTouch(command, out float x, out float y, out float w, out float h)) return;
            var root = OpenInteractionRoot("TouchZone", line, Color.clear);
            var hit = InteractionRect("Hotspot", root);
            hit.gameObject.AddComponent<UiImage>().color = Color.clear;
            var button = hit.gameObject.AddComponent<Button>();
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            Vector2 lastSize = Vector2.zero;
            void Layout()
            {
                var size = root.rect.size;
                if (size == lastSize) return;
                lastSize = size;
                float k = Mathf.Min(size.x / 2960f, size.y / 1440f);
                hit.anchoredPosition = new Vector2(x, y) * k;
                hit.sizeDelta = new Vector2(Mathf.Max(2f, (float)Math.Truncate(w)),
                    Mathf.Max(2f, (float)Math.Truncate(h))) * k;
            }
            void Complete(ScenarioAdvanceCause cause)
            {
                if (TryCompleteScenarioLine(line.Token, cause)) root.gameObject.SetActive(false);
            }
            Layout();
            button.onClick.AddListener(() => Complete(ScenarioAdvanceCause.TouchHit));
            line.TickInteraction = () =>
            {
                Layout();
                if (VideoExportController.HasFrameClock && ScenarioClock - line.ReadyAt >= 1.0)
                    Complete(ScenarioAdvanceCause.ExportTouch);
            };
            Debug.Log($"[TouchZone] L{line.Token.SourceLine} center=({x},{y}) size=({w},{h})");
        }

        private sealed class QuestionAnswer
        {
            internal long Group;
            internal string Text;
            internal int? Target;
            internal RectTransform Row;
            internal CanvasGroup FaceGroup;
            internal UiImage Face;
            internal Text Label;
            internal Text KeycapLabel;

            internal void SetUsed(bool used)
            {
                // Separate face, lettering and keycap colors measured on the same revisit frame.
                // The imported sliced sprite's flat texel is (244,246,247) in the player.
                Face.color = used ? new Color32(180, 180, 183, 255) : new Color32(255, 254, 254, 255);
                Label.color = used ? UsedAnswerTextColor : AnswerTextColor;
                foreach (var image in Face.GetComponentsInChildren<UiImage>())
                    if (image != Face) image.canvasRenderer.SetColor(used ? new Color(.70f, .70f, .70f) : Color.white);
            }
        }

        private static Text InteractionText(RectTransform parent, string value, int size, Color color)
        {
            var rect = InteractionRect("Label", parent);
            StretchInteraction(rect);
            rect.offsetMin = new Vector2(12, 2);
            rect.offsetMax = new Vector2(-12, -2);
            var label = rect.gameObject.AddComponent<Text>();
            label.fontSize = size;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 12;
            label.resizeTextMaxSize = size;
            label.color = color;
            label.alignment = TextAnchor.MiddleCenter;
            label.raycastTarget = false;
            label.text = StringExt.PreprocessScenarioText(value, out _, out _);
            return label;
        }

        private void ShowQuestion(string command, string[] localized)
        {
            var line = activeScenarioLine;
            if (line == null || line.Owner != ScenarioAdvanceOwner.Question) return;
            if (!CompiledQuestion.TryRead(command, out var question))
            {
                TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.QuestionExhausted);
                return;
            }
            int id = question.Id;
            if (!disabledSelections.TryGetValue(id, out var used))
                disabledSelections.Add(id, used = new HashSet<long>());
            var answers = new List<QuestionAnswer>();
            var unique = new HashSet<long>();
            QuestionAnswer first = null;
            int available = 0;
            for (int i = 0; i < question.Answers.Count; i++)
            {
                var item = question.Answers[i];
                long group = item.GroupId;
                if (!unique.Add(group)) continue;
                int field = i + 1;
                var answer = new QuestionAnswer
                {
                    Group = group,
                    Text = localized != null && field < localized.Length ? localized[field] : command.Substring(item.Text.Start, item.Text.Length),
                    Target = targetList.TryGetValue(item.Target, out int index) && IsScenarioLineDestination(index)
                        ? index : (int?)null
                };
                answers.Add(answer);
                if (!used.Contains(group))
                {
                    available++;
                    if (first == null) first = answer;
                }
            }
            if (first == null)
            {
                TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.QuestionExhausted);
                return;
            }

            var root = OpenInteractionRoot("QuestionSelection", line, Color.clear);
            var panel = InteractionRect("SelectionBg", root);
            panel.sizeDelta = new Vector2(2200, 3000);
            var backdrop = panel.gameObject.AddComponent<RawImage>();
            backdrop.raycastTarget = false;
            UiImages.BindQuestionBackdrop(backdrop);
            RegisterScenarioLineCleanup(line.Token, UiImages.ReleaseQuestionBackdrop);

            var titleRect = InteractionRect("Title", panel);
            titleRect.anchoredPosition = new Vector2(46, 370);
            titleRect.sizeDelta = new Vector2(1316, 300);
            string title = localized != null && localized.Length > 0 ? localized[0] : command.Substring(question.Title.Start, question.Title.Length);
            var titleLabel = InteractionText(titleRect, title, 65, Color.white);
            var outline = titleLabel.gameObject.AddComponent<Outline8Effect>();
            outline.effectColor = AnswerTextColor;
            outline.effectDistance = new Vector2(2, 2);

            const float pitch = 206f;
            var viewport = InteractionRect("Options", panel);
            viewport.sizeDelta = new Vector2(1950, 710);
            viewport.anchoredPosition = new Vector2(-42, -148);
            viewport.gameObject.AddComponent<RectMask2D>();
            var scroll = viewport.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.vertical = answers.Count > 3;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.viewport = viewport;
            var content = InteractionRect("Content", viewport);
            content.anchorMin = new Vector2(0, 1);
            content.anchorMax = Vector2.one;
            content.pivot = new Vector2(.5f, 1);
            scroll.content = content;
            content.sizeDelta = new Vector2(0, 92 + answers.Count * pitch);
            if (answers.Count > 3)
                content.anchoredPosition = Vector2.up * (Mathf.Max(0, answers.IndexOf(first) - 2) * pitch);

            var groupCanvas = panel.gameObject.AddComponent<CanvasGroup>();
            bool hasCharacter = question.Character.Length > 0;
            double openedAt = ScenarioClock;
            void AnimateOpening(float elapsed)
            {
                // SelectionBg has position keys at frames 0, 12 and 23 and alpha ends at .30 s.
                float finalX = hasCharacter ? -440 : 16;
                float offset = elapsed < .2f ? Mathf.Lerp(-400, -40, elapsed / .2f) :
                    Mathf.Lerp(-40, 0, (elapsed - .2f) / (23f / 60f - .2f));
                float fit = Mathf.Min(root.rect.width / 2960f, root.rect.height / 1440f);
                panel.localScale = Vector3.one * fit;
                panel.anchoredPosition = new Vector2((finalX + offset) * fit, 0);
                groupCanvas.alpha = hasCharacter ? Mathf.Lerp(.3f, 1, elapsed / .3f) :
                    elapsed < .2f ? Mathf.Lerp(.3f, .8185185f, elapsed / .2f) :
                    Mathf.Lerp(.8185185f, 1, (elapsed - .2f) / .1f);
            }

            QuestionAnswer selected = null;
            double selectedAt = 0;
            GameObject timer = null;
            void Select(QuestionAnswer answer, bool automatic)
            {
                if ((!automatic && !groupCanvas.interactable) || selected != null ||
                    !TryGetActiveScenarioLine(line.Token, out _) || line.PendingCause.HasValue) return;
                selected = answer;
                selectedAt = ScenarioClock;
                timer.SetActive(false);
                used.Add(answer.Group);
                answer.SetUsed(false);
                groupCanvas.interactable = false;
                Debug.Log($"[QuestionSelection] id={id} selected={answer.Group} auto={automatic} frame={ScenarioFrame} elapsed={selectedAt - openedAt:F6}");
            }

            // The viewport fits three rows. Keep the inclined stack inside it for longer, scrollable lists.
            for (int n = 0; n < answers.Count; n++)
            {
                var answer = answers[n];
                var row = InteractionRect("Option " + answer.Group.ToString(CultureInfo.InvariantCulture), content);
                answer.Row = row;
                row.anchorMin = row.anchorMax = new Vector2(.5f, 1);
                float y = -145 - pitch * n + (used.Count > 0 ? 28 : 0);
                row.anchoredPosition = new Vector2(37 - Mathf.Min(n, 2) * 36, y);
                row.sizeDelta = new Vector2(1500, 164);

                var faceRect = InteractionRect("Face", row);
                StretchInteraction(faceRect);
                answer.FaceGroup = faceRect.gameObject.AddComponent<CanvasGroup>();
                answer.Face = faceRect.gameObject.AddComponent<UiImage>();
                var button = faceRect.gameObject.AddComponent<QuestionButton>();
                button.targetGraphic = answer.Face;
                button.transition = Selectable.Transition.None;
                button.navigation = new Navigation { mode = Navigation.Mode.None };
                button.onClick.AddListener(() => Select(answer, false));
                answer.Label = InteractionText(faceRect, answer.Text, 61, AnswerTextColor);
                answer.Label.rectTransform.offsetMin = new Vector2(135, 2);
                answer.Label.rectTransform.offsetMax = new Vector2(-100, -2);
                selectButton.ApplyButtonSkin(button, answer.Label);
                answer.SetUsed(used.Contains(answer.Group));

                var badge = InteractionRect("Keycap", row);
                badge.sizeDelta = new Vector2(61, 61);
                badge.anchoredPosition = new Vector2(-673, 0);
                var keycap = badge.gameObject.AddComponent<UiImage>();
                keycap.color = new Color32(44, 69, 99, 255);
                keycap.raycastTarget = false;
                answer.KeycapLabel = InteractionText(badge, (n + 1).ToString(CultureInfo.InvariantCulture), 43, Color.white);
                answer.KeycapLabel.rectTransform.offsetMin = answer.KeycapLabel.rectTransform.offsetMax = Vector2.zero;
            }

            timer = selectButton.BuildAutoTimer(first.Row, out var fill, out var autoLabel, out _, out _);
            void ApplyQuestionFont(Font font)
            {
                TextArea.ApplyFont(titleLabel, font, FontStyle.Normal);
                foreach (var answer in answers)
                {
                    TextArea.ApplyFont(answer.Label, font, FontStyle.Normal);
                    TextArea.ApplyFont(answer.KeycapLabel, font, FontStyle.Normal);
                }
                var boldFace = textArea.ActiveJapaneseBoldFace;
                TextArea.ApplyFont(autoLabel, boldFace != null ? boldFace : font,
                    boldFace != null ? FontStyle.Italic : FontStyle.BoldAndItalic);
                Debug.Log($"[QuestionFont] id={id} title={titleLabel.font?.name} answer={first.Label.font?.name} keycap={first.KeycapLabel.font?.name} auto={autoLabel.font?.name}");
            }
            ApplyQuestionFont(textArea.ActiveFont);
            textArea.OnFontChanged += ApplyQuestionFont;
            RegisterScenarioLineCleanup(line.Token, () => textArea.OnFontChanged -= ApplyQuestionFont);

            var timerRect = (RectTransform)timer.transform;
            timerRect.localScale = Vector3.one * 1.12f;
            timerRect.anchoredPosition = new Vector2(12, -2);
            double wait = available * 2.0;
            bool AutoActive() => isAuto || VideoExportController.HasFrameClock;
            double? timerStart = AutoActive() ? openedAt : (double?)null;
            timer.SetActive(timerStart.HasValue);
            AnimateOpening(0);
            groupCanvas.interactable = false;
            Debug.Log($"[QuestionSelection] id={id} available={available} first={first.Group} wait={wait} used={string.Join(",", used)} frame={ScenarioFrame}");
            line.TickInteraction = () =>
            {
                float openingTime = (float)(ScenarioClock - openedAt);
                AnimateOpening(openingTime);
                if (selected != null)
                {
                    float age = (float)(ScenarioClock - selectedAt);
                    float scale = Mathf.Clamp01(age / QuestionScaleDuration);
                    selected.Row.localScale = Vector3.one * Mathf.Lerp(1, 1.12f, 1 - (1 - scale) * (1 - scale));
                    selected.FaceGroup.alpha = age < .55f ? 1 - Mathf.Clamp01(ScenarioUiDataLibrary.SelectBlinkCurve.Evaluate(age / .55f)) : 1;
                    if (age >= (float)QuestionCommitDelay)
                        TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.QuestionSelected, selected.Target);
                    return;
                }

                groupCanvas.interactable = openingTime >= 1f;
                bool auto = AutoActive();
                timer.SetActive(auto);
                if (!auto) { timerStart = null; return; }
                if (!timerStart.HasValue) timerStart = ScenarioClock;
                double elapsed = ScenarioClock - timerStart.Value;
                fill.fillAmount = Mathf.Clamp01((float)(1 - elapsed / wait));
                if ((float)elapsed >= (float)wait) Select(first, true);
            };
        }

        private sealed class QuestionButton : Button
        {
            protected override void DoStateTransition(SelectionState state, bool instant)
            {
                base.DoStateTransition(state, instant);
                transform.parent.localScale = Vector3.one * (state == SelectionState.Pressed ? .97f : 1);
            }
        }
    }

    // Shared by one MainControl. The same texture and sliced sprite serve all panels.
    // Keep bindings alive for inactive objects too. A late web response must only swap
    // the image, never rebuild a button, reset a timer or reopen a panel.
    internal sealed class UiEffectImages : IDisposable
    {
        private sealed class Slot
        {
            internal readonly UiAsset Asset;
            internal readonly EffectPng Png;
            internal bool Visible;
            internal Sprite Loaded;
            internal Sprite Fallback;

            internal Slot(UiAsset asset)
            {
                Asset = asset;
                Png = new EffectPng(asset);
            }
        }

        private readonly Dictionary<UiAsset, Slot> slots = new Dictionary<UiAsset, Slot>();
        private readonly Dictionary<UiImage, (Slot slot, Text caption)> bindings =
            new Dictionary<UiImage, (Slot, Text)>();
        private readonly List<UiImage> expired = new List<UiImage>();
        private string root;
        private float nextTick;
        private readonly EffectPng question = new EffectPng(UiAsset.Scenario_SelectionGroup_Deco);
        private RawImage backdrop;

        internal void SetDataPath(string dataRoot)
        {
            root = dataRoot;
            if (backdrop != null) question.Load(root, RefreshBackdrop);
            foreach (var slot in slots.Values)
                slot.Png.Load(root, () => Refresh(slot));
        }

        // The 2048px backdrop is only needed for the lifetime of a question.
        internal void BindQuestionBackdrop(RawImage image)
        {
            backdrop = image;
            backdrop.enabled = false;
            question.Load(root, RefreshBackdrop);
        }

        private void RefreshBackdrop()
        {
            if (backdrop == null) return;
            backdrop.texture = question.Texture;
            backdrop.enabled = question.Texture != null;
        }

        internal void ReleaseQuestionBackdrop()
        {
            backdrop = null;
            question.Dispose();
        }

        internal void Bind(UiImage image, UiAsset asset, Text caption = null)
        {
            if (!slots.TryGetValue(asset, out var slot))
            {
                slot = new Slot(asset);
                slots.Add(asset, slot);
                slot.Png.Load(root, () => Refresh(slot));
            }
            bindings[image] = (slot, caption);
            Apply(image, slot, caption);
        }

        internal void Tick()
        {
            if (Time.realtimeSinceStartup < nextTick) return;
            nextTick = Time.realtimeSinceStartup + 3f;
            if (backdrop != null) question.Retry();
            // Avoid polling a web root for hidden panels or destroyed question rows.
            foreach (var slot in slots.Values) slot.Visible = false;
            foreach (var pair in bindings)
            {
                if (pair.Key == null) expired.Add(pair.Key);
                else if (pair.Value.slot.Png.NeedsRetry && pair.Key.gameObject.activeInHierarchy)
                    pair.Value.slot.Visible = true;
            }
            foreach (var image in expired) bindings.Remove(image);
            expired.Clear();
            foreach (var slot in slots.Values)
                if (slot.Visible) slot.Png.Retry();
        }

        private void Refresh(Slot slot)
        {
            if (slot.Loaded != null) UnityEngine.Object.Destroy(slot.Loaded);
            var texture = slot.Png.Texture;
            slot.Loaded = texture != null ? CreateSprite(texture, Border(slot.Asset)) : null;
            foreach (var pair in bindings)
                if (pair.Key != null && pair.Value.slot == slot)
                    Apply(pair.Key, slot, pair.Value.caption);
            if (slot.Loaded != null) ReleaseFallback(slot);
        }

        private static void ReleaseFallback(Slot slot)
        {
            if (slot.Fallback == null) return;
            UnityEngine.Object.Destroy(slot.Fallback.texture);
            UnityEngine.Object.Destroy(slot.Fallback);
            slot.Fallback = null;
        }

        private static void Apply(UiImage image, Slot slot, Text caption)
        {
            var sprite = slot.Loaded;
            if (caption != null) caption.enabled = sprite == null;
            // Hide text-backed icons and the mail background when no sprite is available.
            if (caption != null || slot.Asset == UiAsset.Common_MailBox_NormalBg)
            {
                image.enabled = sprite != null;
            }
            else if (sprite == null)
            {
                if (slot.Fallback == null) slot.Fallback = CreateFallback(slot.Asset);
                sprite = slot.Fallback;
            }
            image.sprite = sprite;
        }

        private static Vector4 Border(UiAsset asset)
        {
            // Unity order is left, bottom, right, top. Each consumer retains its own slice scale.
            switch (asset)
            {
                case UiAsset.Common_Bg_Raius20px: return new Vector4(22, 22, 22, 22);
                case UiAsset.Common_Bg_Raius10px: return new Vector4(11, 11, 11, 11);
                case UiAsset.Common_Bg_Raius5px_Shadow: return new Vector4(20, 30, 20, 15);
                case UiAsset.Common_Btn_BG: return new Vector4(30, 35, 30, 30);
                case UiAsset.Common_Popup_Bg: return new Vector4(48, 65, 48, 145);
                case UiAsset.Common_List_Inbox: return new Vector4(35, 30, 35, 8);
                case UiAsset.Common_Line_Dot: return new Vector4(2, 2, 2, 2);
                case UiAsset.Common_AutoBg: return new Vector4(36, 0, 40, 0);
                default: return Vector4.zero;
            }
        }

        private static Sprite CreateSprite(Texture2D texture, Vector4 border)
        {
            if (border.x + border.z >= texture.width) border.x = border.z = 0;
            if (border.y + border.w >= texture.height) border.y = border.w = 0;
            return Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height),
                new Vector2(.5f, .5f), 100f, 0, SpriteMeshType.FullRect, border);
        }

        // Signed distance to a rounded rectangle, in texture pixels.
        private static float RoundedDistance(float x, float y, float halfWidth, float halfHeight, float radius)
        {
            float dx = Mathf.Abs(x) - halfWidth + radius;
            float dy = Mathf.Abs(y) - halfHeight + radius;
            float inside = Mathf.Min(Mathf.Max(dx, dy), 0f);
            dx = Mathf.Max(dx, 0f);
            dy = Mathf.Max(dy, 0f);
            return Mathf.Sqrt(dx * dx + dy * dy) + inside - radius;
        }

        private static Color CardPixel(float x, float y, bool shadow)
        {
            if (!shadow)
                return new Color(1f, 1f, 1f, Mathf.Clamp01(.5f - RoundedDistance(x, y, 12f, 12f, 10f)));

            // The 48px slice has a 36x33 face flush with the top, leaving 15px below.
            float face = Mathf.Clamp01(.5f - RoundedDistance(x, y - 7.5f, 18f, 16.5f, 10f));
            float distance = RoundedDistance(x, y, 16f, 16.5f, 10f);
            float shade = .30f * Mathf.SmoothStep(1f, 0f, (distance + 6f) / 14f);
            // Composite in straight alpha so partially covered edge pixels keep their colour.
            float alpha = face + (1f - face) * shade;
            Color pixel = Color.Lerp(new Color32(11, 24, 46, 255), new Color32(244, 245, 246, 255),
                face / Mathf.Max(alpha, .0001f));
            pixel.a = alpha;
            return pixel;
        }

        private static Color PatternPixel(float u, float v)
        {
            // Three translucent facets meet near the lower right, clear of the label.
            float diagonal = u - .37f * v;
            float edge = Mathf.SmoothStep(0f, 1f, (diagonal - .47f) * 100f);
            float warm = Mathf.SmoothStep(0f, 1f, (u + .37f * v - .72f) * 100f);
            float lower = Mathf.SmoothStep(0f, 1f, (.35f - v) * 60f);
            Color pixel = Color.Lerp(new Color(1f, .97f, .47f), new Color(1f, .56f, .02f), warm);
            pixel.a = edge * (.12f + .17f * lower + .12f * (1f - v));
            return pixel;
        }

        private static Sprite CreateCardFallback(UiAsset asset)
        {
            bool pattern = asset == UiAsset.Common_Btn_Normal_Y_S_Pt;
            bool shadow = asset == UiAsset.Common_Bg_Raius5px_Shadow;
            int width = pattern ? 251 : shadow ? 48 : 24;
            int height = pattern ? 140 : width;
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                name = "Fallback_" + asset,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            var pixels = new Color32[width * height];
            for (int y = 0; y < height; ++y)
            for (int x = 0; x < width; ++x)
            {
                pixels[y * width + x] = pattern
                    ? PatternPixel((x + .5f) / width, (y + .5f) / height)
                    : CardPixel(x + .5f - width * .5f, y + .5f - height * .5f, shadow);
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return CreateSprite(texture, Border(asset));
        }

        // Small neutral primitives preserve contrast, hit areas and radial fill without a data pack.
        private static Sprite CreateFallback(UiAsset asset)
        {
            if (asset == UiAsset.Common_Bg_Raius5px_Shadow || asset == UiAsset.Common_Bg_Raius10px ||
                asset == UiAsset.Common_Btn_Normal_Y_S_Pt)
                return CreateCardFallback(asset);

            const int size = 32;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "Fallback_" + asset,
                wrapMode = TextureWrapMode.Clamp
            };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; ++y)
            for (int x = 0; x < size; ++x)
            {
                float dx = x - 15.5f, dy = y - 15.5f;
                float ax = Mathf.Abs(dx), ay = Mathf.Abs(dy);
                bool inside;
                Color32 color = Color.white;
                switch (asset)
                {
                    case UiAsset.Common_Icon_Close:
                        inside = Mathf.Abs(ax - ay) <= 2 && Mathf.Max(ax, ay) <= 13;
                        break;
                    case UiAsset.Common_Option_Sound_Full:
                        inside = dx >= -9 && ay <= (14 - dx) * .55f;
                        break;
                    case UiAsset.Common_Graph_Tail:
                        inside = ax <= (dy + 14) * .55f;
                        break;
                    case UiAsset.Common_AutoTimer:
                    case UiAsset.Common_AutoTimerBg:
                    case UiAsset.Common_Btn_Circle_W:
                        inside = dx * dx + dy * dy <= 225;
                        break;
                    default:
                        float px = Mathf.Max(0, ax - 8), py = Mathf.Max(0, ay - 8);
                        inside = px * px + py * py <= 64;
                        if (asset == UiAsset.Common_List_Inbox) color = new Color32(234, 240, 247, 255);
                        if (asset == UiAsset.Common_AutoBg) color = new Color32(255, 232, 99, 255);
                        break;
                }
                if (inside) pixels[y * size + x] = color;
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return CreateSprite(texture, new Vector4(8, 8, 8, 8));
        }

        public void Dispose()
        {
            ReleaseQuestionBackdrop();
            bindings.Clear();
            foreach (var slot in slots.Values)
            {
                if (slot.Loaded != null) UnityEngine.Object.Destroy(slot.Loaded);
                ReleaseFallback(slot);
                slot.Png.Dispose();
            }
            slots.Clear();
        }
    }
}
