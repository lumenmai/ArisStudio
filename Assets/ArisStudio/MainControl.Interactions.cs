using System;
using System.Collections.Generic;
using System.Globalization;
using Aris.Compiler;
using UnityEngine;
using UnityEngine.UI;
using UiImage = UnityEngine.UI.Image;

namespace ArisStudio
{
    public partial class MainControl
    {
        private readonly Dictionary<int, HashSet<long>> disabledSelections = new Dictionary<int, HashSet<long>>();
        private const float QuestionTweenDelay = 0.35f;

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

        private RectTransform OpenInteractionRoot(string name, ActiveScenarioLine line, Color backdrop)
        {
            var root = InteractionRect(name, selectButton.transform.parent);
            root.SetSiblingIndex(selectButton.transform.GetSiblingIndex() + 1);
            StretchInteraction(root);
            var block = InteractionRect("BackBlock", root);
            StretchInteraction(block);
            block.gameObject.AddComponent<UiImage>().color = backdrop;
            isSelecting = true;
            RegisterScenarioLineCleanup(line.Token, () =>
            {
                // Scene teardown can destroy this sibling before MainControl.OnDestroy runs.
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
        }

        private Text InteractionText(RectTransform parent, string value, int size, Color color)
        {
            var rect = InteractionRect("Label", parent);
            StretchInteraction(rect);
            rect.offsetMin = new Vector2(12, 2);
            rect.offsetMax = new Vector2(-12, -2);
            var label = rect.gameObject.AddComponent<Text>();
            label.font = textArea.UiFont;
            label.fontSize = size;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 12;
            label.resizeTextMaxSize = size;
            label.color = color;
            label.alignment = TextAnchor.MiddleCenter;
            label.raycastTarget = false;
            label.text = value;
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

            var root = OpenInteractionRoot("QuestionSelection", line, new Color(.03f, .06f, .10f, .68f));
            var panel = InteractionRect("Panel", root);
            panel.anchorMin = new Vector2(.22f, .20f);
            panel.anchorMax = new Vector2(.78f, .82f);
            panel.offsetMin = panel.offsetMax = Vector2.zero;
            var titleRect = InteractionRect("Title", panel);
            titleRect.anchorMin = new Vector2(0, .73f);
            titleRect.anchorMax = Vector2.one;
            titleRect.offsetMin = titleRect.offsetMax = Vector2.zero;
            string title = localized != null && localized.Length > 0 ? localized[0] : command.Substring(question.Title.Start, question.Title.Length);
            InteractionText(titleRect, title, 46, new Color32(255, 244, 149, 255));
            if (question.Character.Length > 0)
            {
                var speaker = InteractionRect("Character", panel);
                speaker.anchorMin = new Vector2(0, 1);
                speaker.anchorMax = Vector2.one;
                speaker.pivot = new Vector2(.5f, 0);
                speaker.sizeDelta = new Vector2(0, 38);
                InteractionText(speaker, question.Character, 30, Color.white);
            }

            var viewport = InteractionRect("Options", panel);
            StretchInteraction(viewport);
            viewport.anchorMax = new Vector2(1, .73f);
            viewport.gameObject.AddComponent<RectMask2D>();
            var scroll = viewport.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.viewport = viewport;
            var content = InteractionRect("Content", viewport);
            content.anchorMin = new Vector2(0, 1);
            content.anchorMax = Vector2.one;
            content.pivot = new Vector2(.5f, 1);
            scroll.content = content;
            const float rowHeight = 86f;
            content.sizeDelta = new Vector2(0, answers.Count * rowHeight);
            QuestionAnswer selected = null;
            double selectedAt = 0;
            var groupCanvas = panel.gameObject.AddComponent<CanvasGroup>();
            bool hasCharacter = question.Character.Length > 0;
            double openedAt = ScenarioClock;
            void AnimateOpening(float elapsed)
            {
                // Prefab SelectionBg keys at frames 0, 12 and 23 on the 60 Hz opening clip.
                float finalX = hasCharacter ? -440 : 16;
                float offset = elapsed < .2f ? Mathf.Lerp(-400, -40, elapsed / .2f) :
                    Mathf.Lerp(-40, 0, (elapsed - .2f) / (23f / 60f - .2f));
                float fit = Mathf.Min(root.rect.width / 2960f, root.rect.height / 1440f);
                panel.anchoredPosition = new Vector2((finalX + offset) * fit, 0);
                groupCanvas.alpha = hasCharacter ? Mathf.Lerp(.3f, 1, elapsed / .3f) :
                    elapsed < .2f ? Mathf.Lerp(.3f, .8185185f, elapsed / .2f) :
                    Mathf.Lerp(.8185185f, 1, (elapsed - .2f) / .1f);
            }
            AnimateOpening(0);
            groupCanvas.interactable = false;
            void Select(QuestionAnswer answer, bool automatic)
            {
                if (!groupCanvas.interactable || selected != null || !TryGetActiveScenarioLine(line.Token, out _) || line.PendingCause.HasValue) return;
                selected = answer;
                selectedAt = ScenarioClock;
                used.Add(answer.Group);
                groupCanvas.interactable = false;
                Debug.Log($"[QuestionSelection] id={id} selected={answer.Group} auto={automatic} tween={QuestionTweenDelay}");
            }
            for (int n = 0; n < answers.Count; n++)
            {
                var answer = answers[n];
                var row = InteractionRect("Option " + answer.Group.ToString(CultureInfo.InvariantCulture), content);
                answer.Row = row;
                row.anchorMin = new Vector2(.04f, 1);
                row.anchorMax = new Vector2(.96f, 1);
                row.pivot = new Vector2(.5f, 1);
                row.anchoredPosition = new Vector2(0, -rowHeight * n - 4);
                row.sizeDelta = new Vector2(0, rowHeight - 10);
                var face = row.gameObject.AddComponent<UiImage>();
                face.color = new Color(.92f, .95f, .98f, 1);
                row.gameObject.AddComponent<CanvasGroup>().alpha = used.Contains(answer.Group) ? .70f : 1f;
                var button = row.gameObject.AddComponent<Button>();
                button.targetGraphic = face;
                button.onClick.AddListener(() => Select(answer, false));
                InteractionText(row, answer.Text, 36, new Color(.10f, .19f, .27f, 1));
            }
            var timer = InteractionRect("AutoTimer", first.Row);
            timer.anchorMin = Vector2.zero;
            timer.anchorMax = Vector2.right;
            timer.pivot = Vector2.zero;
            timer.sizeDelta = new Vector2(0, 5);
            timer.gameObject.AddComponent<UiImage>().color = new Color(.16f, .68f, 1);
            timer.gameObject.SetActive(false);
            double? timerStart = null;
            double wait = available * 2.0;
            Debug.Log($"[QuestionSelection] id={id} available={available} first={first.Group} wait={wait} used={string.Join(",", used)}");
            line.TickInteraction = () =>
            {
                float openingTime = (float)(ScenarioClock - openedAt);
                AnimateOpening(openingTime);
                if (openingTime < 1f) return;
                if (selected != null)
                {
                    float progress = Mathf.Clamp01((float)(ScenarioClock - selectedAt) / QuestionTweenDelay);
                    selected.Row.localScale = Vector3.one * Mathf.Lerp(1, 1.12f, 1 - (1 - progress) * (1 - progress));
                    if (progress >= 1)
                        TryCompleteScenarioLine(line.Token, ScenarioAdvanceCause.QuestionSelected, selected.Target);
                    return;
                }
                groupCanvas.interactable = true;
                bool auto = isAuto || VideoExportController.HasFrameClock;
                timer.gameObject.SetActive(auto);
                if (!auto) { timerStart = null; return; }
                if (!timerStart.HasValue) timerStart = ScenarioClock;
                double elapsed = ScenarioClock - timerStart.Value;
                timer.anchorMax = new Vector2(Mathf.Clamp01((float)(1 - elapsed / wait)), 0);
                if (elapsed >= wait) Select(first, true);
            };
        }
    }
}
