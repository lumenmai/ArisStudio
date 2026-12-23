using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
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
        // Official UIScenarioQuestionSelection / InclinedScrollViewElement constants (2960×1440 NGUI units).
        private const float QuestionBgWidthNgui = 2200f;
        private const float QuestionBgHeightNgui = 3000f;
        private const float QuestionCharFinalXNgui = -440f;
        private const float QuestionNoneCharFinalXNgui = 16f;
        private static readonly Vector2 QuestionTitlePosNgui = new Vector2(46f, 355f);
        private static readonly Vector2 QuestionTitleBoxNgui = new Vector2(1292f, 300f);
        private const float QuestionTitleSpacingYNgui = 26f;
        private const float QuestionTitleOutlineNgui = 3f;
        private static readonly Vector2 QuestionAnswerPosNgui = new Vector2(0f, -4f);
        private static readonly Vector2 QuestionAnswerBoxNgui = new Vector2(1292f, 146f);
        private const float QuestionAnswerSpacingYNgui = 20f;
        private const int QuestionBaseFontSizeNgui = 68;
        private const float QuestionViewportCenterXNgui = -46f;
        private const float QuestionViewportCenterYNgui = -180f;
        private const float QuestionViewportMaskCenterYNgui = -160f;
        private static readonly Vector2 QuestionViewportMaskSizeNgui = new Vector2(2000f, 740f);
        private const float QuestionRowPitchNgui = 206f;
        private const float QuestionRowWidthNgui = 1500f;
        private const float QuestionRowHeightNgui = 164f;
        private const float QuestionRow0CenterYNgui = 57f;
        private const float QuestionRevisitShiftYNgui = 28f;
        private const float QuestionInclineTan = 0.17632698f; // tan(10 deg)
        private const float QuestionKeycapSizeNgui = 61f;
        private const float QuestionKeycapXNgui = -673f;
        private const int QuestionKeycapFontSizeNgui = 43;
        private static readonly Regex QuestionHighlightTagRegex =
            new Regex(@"\[c\](.*?)\[/c\]", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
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
            internal PreparsedRichText Preparsed;
            internal RectTransform RubyContainer;
            internal readonly List<Text> RubyPool = new List<Text>();
            internal Text KeycapLabel;

            internal void SetUsed(bool used)
            {
                // Separate face, lettering and keycap colors measured on the same revisit frame.
                // The imported sliced sprite's flat texel is (244,246,247) in the player.
                Face.color = used ? new Color32(180, 180, 183, 255) : new Color32(255, 254, 254, 255);
                var textColor = used ? UsedAnswerTextColor : AnswerTextColor;
                Label.color = textColor;
                for (int i = 0; i < RubyPool.Count; i++)
                {
                    if (RubyPool[i] != null) RubyPool[i].color = textColor;
                }
                foreach (var image in Face.GetComponentsInChildren<UiImage>())
                    if (image != Face) image.canvasRenderer.SetColor(used ? new Color(.70f, .70f, .70f) : Color.white);
            }
        }

        private static string ReplaceQuestionHighlightTags(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            return QuestionHighlightTagRegex.Replace(raw, "[FFF495]$1[-]");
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

        private static Text CreateQuestionLabel(RectTransform parent, string name, Vector2 anchoredPos, Vector2 boxSize, Color color)
        {
            var rect = InteractionRect(name, parent);
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = anchoredPos;
            rect.sizeDelta = boxSize;
            var label = rect.gameObject.AddComponent<Text>();
            label.fontSize = QuestionBaseFontSizeNgui;
            label.resizeTextForBestFit = false;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.supportRichText = true;
            label.color = color;
            label.alignment = TextAnchor.MiddleCenter;
            label.raycastTarget = false;
            return label;
        }

        private void FitQuestionLabel(
            Text label,
            PreparsedRichText parsed,
            Vector2 box,
            Vector2 basePos,
            float spacingYNgui,
            Outline8Effect outline,
            ref RectTransform rubyContainer,
            List<Text> rubyPool)
        {
            if (label == null || parsed == null) return;
            bool jp = textArea != null && textArea.IsJapaneseReferenceFontActive;
            float languageScale = jp ? 0.95f : 1f;

            label.fontSize = QuestionBaseFontSizeNgui;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.text = TextArea.WrapCjkSpaces(label, parsed.ProcessedText);

            int largestSpan = 0;
            foreach (Match tag in Regex.Matches(label.text, @"(?i)<size=(\d+)>"))
            {
                if (int.TryParse(tag.Groups[1].Value, out int spanSize))
                    largestSpan = Mathf.Max(largestSpan, spanSize);
            }
            bool sized = largestSpan > 0;
            var generator = label.cachedTextGeneratorForLayout;
            float ppu = label.pixelsPerUnit > 0f ? label.pixelsPerUnit : 1f;

            float scale = 1f;
            int chosenSize = QuestionBaseFontSizeNgui;
            for (int size = QuestionBaseFontSizeNgui; size >= 2; size -= 2)
            {
                chosenSize = size;
                scale = sized ? (float)size / QuestionBaseFontSizeNgui : TextArea.SetLabelEm(label, size * languageScale);
                if (sized)
                {
                    label.fontSize = Mathf.RoundToInt(QuestionBaseFontSizeNgui * languageScale);
                    label.rectTransform.localScale = Vector3.one * scale;
                }

                // Calibrate UGUI lineSpacing to official (size + spacingY) * languageScale in local units.
                label.lineSpacing = 1f;
                var probeSettings = label.GetGenerationSettings(Vector2.zero);
                float h1 = generator.GetPreferredHeight("あ", probeSettings) / ppu;
                float h2 = generator.GetPreferredHeight("あ\nあ", probeSettings) / ppu;
                float baseStep = Mathf.Max(1f, h2 - h1);
                float targetStepLocal = ((size + spacingYNgui) * languageScale) / scale;
                label.lineSpacing = Mathf.Clamp(targetStepLocal / baseStep, 0.5f, 3f);

                var localBox = box / scale;
                label.rectTransform.sizeDelta = localBox;
                float tracking = languageScale / scale;
                float gaps = Mathf.Max(0, parsed.VisibleLength - 1);
                float prefW = generator.GetPreferredWidth(label.text, label.GetGenerationSettings(Vector2.zero)) / ppu;
                if (prefW - gaps * tracking <= localBox.x && label.text.IndexOf('\n') < 0)
                {
                    label.horizontalOverflow = HorizontalWrapMode.Overflow;
                    if (largestSpan <= localBox.y) break;
                    continue;
                }

                label.horizontalOverflow = HorizontalWrapMode.Wrap;
                var wrapSettings = label.GetGenerationSettings(localBox);
                generator.Populate(label.text, wrapSettings);
                int wrappedLines = Mathf.Max(1, generator.lineCount);
                if (wrappedLines * targetStepLocal <= localBox.y + 0.5f &&
                    generator.GetPreferredHeight(label.text, wrapSettings) / ppu <= localBox.y + 0.5f)
                {
                    break;
                }
            }

            QuestionTrackingEffect.Apply(label, -languageScale / scale);
            if (outline != null)
            {
                float d = QuestionTitleOutlineNgui / Mathf.Max(0.05f, scale);
                outline.effectDistance = new Vector2(d, d);
            }

            bool fullStop = jp && parsed.VisibleLength > 0 && parsed.GetVisibleChar(parsed.VisibleLength - 1) == '。'
                && label.horizontalOverflow == HorizontalWrapMode.Overflow;
            float em = label.fontSize * scale;
            label.rectTransform.anchoredPosition = new Vector2(
                basePos.x + (fullStop ? em / 6f : 0f),
                basePos.y + (jp ? 0.04f * em : 0f));

            UpdateQuestionRubyOverlays(label, parsed, chosenSize, languageScale, scale, outline != null, ref rubyContainer, rubyPool);
        }

        private void UpdateQuestionRubyOverlays(
            Text label,
            PreparsedRichText parsed,
            int chosenSizeNgui,
            float languageScale,
            float labelScale,
            bool withOutline,
            ref RectTransform container,
            List<Text> pool)
        {
            var rubySpans = parsed?.RubySpans;
            if (rubySpans == null || rubySpans.Count == 0 || string.IsNullOrEmpty(label.text))
            {
                for (int i = 0; i < pool.Count; i++)
                {
                    if (pool[i] != null && pool[i].gameObject.activeSelf) pool[i].gameObject.SetActive(false);
                }
                return;
            }

            if (container == null)
            {
                container = InteractionRect("QuestionRubyContainer", label.rectTransform);
                StretchInteraction(container);
            }

            var extents = label.rectTransform.sizeDelta;
            if (extents.x <= 1f || extents.y <= 1f) return;

            var gen = label.cachedTextGeneratorForLayout;
            gen.Populate(label.text, label.GetGenerationSettings(extents));
            var chars = gen.characters;
            var charCount = gen.characterCount;
            if (chars == null || charCount <= 0) return;

            float ppu = label.pixelsPerUnit > 0f ? label.pixelsPerUnit : 1f;
            int effectiveBodySize = label.fontSize;
            float rubyUnit = languageScale / Mathf.Max(0.05f, labelScale);
            var lines = gen.lines;
            int lineCount = gen.lineCount;
            float trackingLocal = -languageScale / labelScale;

            int activeIdx = 0;
            for (int i = 0; i < rubySpans.Count; i++)
            {
                var span = rubySpans[i];
                int startRaw = parsed.GetRawIndex(span.StartVisibleIndex);
                int endRaw = parsed.GetRawIndex(span.EndVisibleIndex - 1);
                if (startRaw < 0 || endRaw < 0 || startRaw >= charCount || endRaw >= charCount) continue;

                var startInfo = chars[startRaw];
                var endInfo = chars[endRaw];
                float leftX = startInfo.cursorPos.x / ppu;
                float rightX = (endInfo.cursorPos.x + endInfo.charWidth) / ppu;
                float spanWidth = Mathf.Max(effectiveBodySize * 0.5f, rightX - leftX);
                float centerX = Mathf.Abs(startInfo.cursorPos.y - endInfo.cursorPos.y) > effectiveBodySize * 0.5f
                    ? (startInfo.cursorPos.x + startInfo.charWidth * 0.5f) / ppu
                    : (leftX + rightX) * 0.5f;

                float topY = startInfo.cursorPos.y / ppu;
                if (lines != null && lineCount > 0)
                {
                    for (int li = lineCount - 1; li >= 0; li--)
                    {
                        if (startRaw >= lines[li].startCharIdx)
                        {
                            topY = lines[li].topY / ppu;
                            int first = lines[li].startCharIdx;
                            int last = li + 1 < lineCount ? lines[li + 1].startCharIdx : gen.characterCountVisible;
                            float middle = (startRaw + Mathf.Min(endRaw, last - 1)) * 0.5f;
                            centerX += (middle - (first + last - 1) * 0.5f) * trackingLocal;
                            break;
                        }
                    }
                }

                while (pool.Count <= activeIdx)
                {
                    var rt = InteractionRect($"QuestionRuby_{pool.Count}", container);
                    rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
                    rt.pivot = new Vector2(0.5f, 0f);
                    rt.sizeDelta = new Vector2(240f, 32f);
                    rt.localScale = Vector3.one;
                    var txt = rt.gameObject.AddComponent<Text>();
                    txt.alignment = TextAnchor.LowerCenter;
                    txt.horizontalOverflow = HorizontalWrapMode.Wrap;
                    txt.verticalOverflow = VerticalWrapMode.Overflow;
                    txt.supportRichText = false;
                    txt.raycastTarget = false;
                    rt.gameObject.SetActive(false);
                    pool.Add(txt);
                }

                var rubyText = pool[activeIdx++];
                rubyText.text = span.RubyText;
                TextArea.ApplyFont(rubyText, label.font, FontStyle.Normal);
                rubyText.color = label.color;
                var rubyOutline = rubyText.GetComponent<Outline8Effect>();
                if (withOutline)
                {
                    if (rubyOutline == null) rubyOutline = rubyText.gameObject.AddComponent<Outline8Effect>();
                    rubyOutline.enabled = true;
                    rubyOutline.effectColor = AnswerTextColor;
                    float rd = 1.2f / Mathf.Max(0.05f, languageScale);
                    rubyOutline.effectDistance = new Vector2(rd, rd);
                }
                else if (rubyOutline != null)
                {
                    rubyOutline.enabled = false;
                }
                TextArea.FitPhoneticLabel(rubyText, chosenSizeNgui, QuestionBaseFontSizeNgui, rubyUnit, spanWidth, languageScale);
                float rubyY = TextArea.ResolveRubyY(rubyText, label, gen, startInfo, endInfo, effectiveBodySize, topY + 1f, true);
                rubyText.rectTransform.localPosition = new Vector3(centerX, rubyY, 0f);
                if (!rubyText.gameObject.activeSelf) rubyText.gameObject.SetActive(true);
            }

            for (int i = activeIdx; i < pool.Count; i++)
            {
                if (pool[i] != null && pool[i].gameObject.activeSelf) pool[i].gameObject.SetActive(false);
            }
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
            panel.sizeDelta = new Vector2(QuestionBgWidthNgui, QuestionBgHeightNgui);
            var backdrop = panel.gameObject.AddComponent<RawImage>();
            backdrop.raycastTarget = false;
            UiImages.BindQuestionBackdrop(backdrop);
            RegisterScenarioLineCleanup(line.Token, UiImages.ReleaseQuestionBackdrop);

            string titleRaw = localized != null && localized.Length > 0 ? localized[0] : command.Substring(question.Title.Start, question.Title.Length);
            var titleParsed = PreparsedRichText.Parse(ReplaceQuestionHighlightTags(titleRaw));
            var titleLabel = CreateQuestionLabel(panel, "Title", QuestionTitlePosNgui, QuestionTitleBoxNgui, Color.white);
            // Register tracking before Outline8Effect so tracking runs on the 1x character mesh prior to 9x outline expansion.
            titleLabel.gameObject.AddComponent<QuestionTrackingEffect>();
            var outline = titleLabel.gameObject.AddComponent<Outline8Effect>();
            outline.effectColor = AnswerTextColor;
            outline.effectDistance = new Vector2(QuestionTitleOutlineNgui, QuestionTitleOutlineNgui);
            RectTransform titleRubyContainer = null;
            var titleRubyPool = new List<Text>();

            var viewport = InteractionRect("Options", panel);
            viewport.sizeDelta = QuestionViewportMaskSizeNgui;
            viewport.anchoredPosition = new Vector2(QuestionViewportCenterXNgui, QuestionViewportMaskCenterYNgui);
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
            float maskTopInPanel = QuestionViewportMaskCenterYNgui + QuestionViewportMaskSizeNgui.y * 0.5f;
            float row0YInContent = (QuestionRow0CenterYNgui + (used.Count > 0 ? QuestionRevisitShiftYNgui : 0f)) - maskTopInPanel;
            float contentHeight = Mathf.Max(
                QuestionViewportMaskSizeNgui.y,
                Mathf.Abs(row0YInContent) + Mathf.Max(0, answers.Count - 1) * QuestionRowPitchNgui + QuestionRowHeightNgui * 0.5f + 24f);
            content.sizeDelta = new Vector2(0, contentHeight);
            if (answers.Count > 3)
            {
                float maxScroll = Mathf.Max(0f, contentHeight - QuestionViewportMaskSizeNgui.y);
                content.anchoredPosition = Vector2.up * Mathf.Clamp(Mathf.Max(0, answers.IndexOf(first) - 2) * QuestionRowPitchNgui, 0f, maxScroll);
            }

            var groupCanvas = panel.gameObject.AddComponent<CanvasGroup>();
            bool hasCharacter = question.Character.Length > 0;
            double openedAt = ScenarioClock;
            void AnimateOpening(float elapsed)
            {
                // SelectionBg has position keys at frames 0, 12 and 23 and alpha ends at .30 s.
                float finalX = hasCharacter ? QuestionCharFinalXNgui : QuestionNoneCharFinalXNgui;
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
                if (selected != null ||
                    !TryGetActiveScenarioLine(line.Token, out _) || line.PendingCause.HasValue) return;
                selected = answer;
                selectedAt = ScenarioClock;
                timer.SetActive(false);
                used.Add(answer.Group);
                answer.SetUsed(false);
                Debug.Log($"[QuestionSelection] id={id} selected={answer.Group} auto={automatic} frame={ScenarioFrame} elapsed={selectedAt - openedAt:F6}");
            }

            // Official InclinedScrollViewElement.AdjustPosition:
            // x = (itemCenterY - viewportCenterY) * tan(10 deg)
            void UpdateInclinedRowPositions()
            {
                float scrollOffsetY = content.anchoredPosition.y;
                for (int i = 0; i < answers.Count; i++)
                {
                    var rowRect = answers[i].Row;
                    if (rowRect == null) continue;
                    float yInContent = row0YInContent - QuestionRowPitchNgui * i;
                    float itemCenterYInPanel = maskTopInPanel + scrollOffsetY + yInContent;
                    float inclinedX = (itemCenterYInPanel - QuestionViewportCenterYNgui) * QuestionInclineTan;
                    rowRect.anchoredPosition = new Vector2(inclinedX, yInContent);
                }
            }

            for (int n = 0; n < answers.Count; n++)
            {
                var answer = answers[n];
                var row = InteractionRect("Option " + answer.Group.ToString(CultureInfo.InvariantCulture), content);
                answer.Row = row;
                row.anchorMin = row.anchorMax = new Vector2(.5f, 1);
                row.sizeDelta = new Vector2(QuestionRowWidthNgui, QuestionRowHeightNgui);

                var faceRect = InteractionRect("Face", row);
                StretchInteraction(faceRect);
                answer.FaceGroup = faceRect.gameObject.AddComponent<CanvasGroup>();
                answer.Face = faceRect.gameObject.AddComponent<UiImage>();
                var button = faceRect.gameObject.AddComponent<QuestionButton>();
                button.targetGraphic = answer.Face;
                button.transition = Selectable.Transition.None;
                button.navigation = new Navigation { mode = Navigation.Mode.None };
                button.onClick.AddListener(() => Select(answer, false));
                answer.Preparsed = PreparsedRichText.Parse(ReplaceQuestionHighlightTags(answer.Text));
                answer.Label = CreateQuestionLabel(faceRect, "Label", QuestionAnswerPosNgui, QuestionAnswerBoxNgui, AnswerTextColor);
                selectButton.ApplyButtonSkin(button, answer.Label);
                answer.SetUsed(used.Contains(answer.Group));

                var badge = InteractionRect("Keycap", row);
                badge.sizeDelta = new Vector2(QuestionKeycapSizeNgui, QuestionKeycapSizeNgui);
                badge.anchoredPosition = new Vector2(QuestionKeycapXNgui, 0);
                var keycap = badge.gameObject.AddComponent<UiImage>();
                keycap.color = new Color32(44, 69, 99, 255);
                keycap.raycastTarget = false;
                answer.KeycapLabel = InteractionText(badge, (n + 1).ToString(CultureInfo.InvariantCulture), QuestionKeycapFontSizeNgui, Color.white);
                answer.KeycapLabel.rectTransform.offsetMin = answer.KeycapLabel.rectTransform.offsetMax = Vector2.zero;
            }
            UpdateInclinedRowPositions();
            scroll.onValueChanged.AddListener(_ => UpdateInclinedRowPositions());

            timer = selectButton.BuildAutoTimer(first.Row, out var fill, out var autoLabel, out _, out _);
            void ApplyQuestionFont(Font font)
            {
                TextArea.ApplyFont(titleLabel, font, FontStyle.Normal);
                FitQuestionLabel(titleLabel, titleParsed, QuestionTitleBoxNgui, QuestionTitlePosNgui, QuestionTitleSpacingYNgui, outline, ref titleRubyContainer, titleRubyPool);
                foreach (var answer in answers)
                {
                    TextArea.ApplyFont(answer.Label, font, FontStyle.Normal);
                    FitQuestionLabel(answer.Label, answer.Preparsed, QuestionAnswerBoxNgui, QuestionAnswerPosNgui, QuestionAnswerSpacingYNgui, null, ref answer.RubyContainer, answer.RubyPool);
                    answer.SetUsed(used.Contains(answer.Group));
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
            bool AutoActive() => (isAuto && autoSelectEnabled) || VideoExportController.HasFrameClock;
            double? timerStart = AutoActive() ? openedAt : (double?)null;
            timer.SetActive(timerStart.HasValue);
            AnimateOpening(0);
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

        // Rich-text-aware horizontal tracking for question titles and answers (skips zero-width tag/newline quads).
        private sealed class QuestionTrackingEffect : BaseMeshEffect
        {
            private float spacing;

            internal static void Apply(Text text, float spacing)
            {
                var effect = text.GetComponent<QuestionTrackingEffect>() ?? text.gameObject.AddComponent<QuestionTrackingEffect>();
                effect.spacing = spacing;
                text.SetAllDirty();
            }

            public override void ModifyMesh(VertexHelper mesh)
            {
                if (!IsActive() || Mathf.Approximately(spacing, 0f) || mesh.currentVertCount == 0) return;
                var text = graphic as Text;
                if (text == null) return;
                var gen = text.cachedTextGenerator;
                var lines = gen.lines;
                var chars = gen.characters;
                if (lines == null || lines.Count == 0 || chars == null || chars.Count == 0) return;
                int quadCount = mesh.currentVertCount / 4;
                if (quadCount > chars.Count) return;

                float alignment = ((int)text.alignment % 3) * 0.5f;
                var vertex = default(UIVertex);
                for (int li = 0; li < lines.Count; li++)
                {
                    int start = lines[li].startCharIdx;
                    int end = li + 1 < lines.Count ? lines[li + 1].startCharIdx : quadCount;
                    end = Mathf.Min(end, quadCount);
                    if (end <= start) continue;

                    int visibleCount = 0;
                    for (int g = start; g < end; g++)
                    {
                        if (chars[g].charWidth > 0f) visibleCount++;
                    }
                    if (visibleCount <= 1) continue;

                    float anchor = alignment * (visibleCount - 1);
                    int visibleIdx = 0;
                    for (int g = start; g < end; g++)
                    {
                        if (chars[g].charWidth <= 0f) continue;
                        float offset = (visibleIdx - anchor) * spacing;
                        visibleIdx++;
                        for (int v = g * 4; v < g * 4 + 4; v++)
                        {
                            mesh.PopulateUIVertex(ref vertex, v);
                            vertex.position.x += offset;
                            mesh.SetUIVertex(vertex, v);
                        }
                    }
                }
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
