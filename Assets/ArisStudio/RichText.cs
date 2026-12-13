/*
 * Portions adapted from Unity3dRichTextHelper
 * https://github.com/majecty/Unity3dRichTextHelper
 *
 * MIT License
 *
 * Copyright (c) 2018 Park Juhyung
 *
 * Permission is hereby granted, free of charge, to any person obtaining a copy
 * of this software and associated documentation files (the "Software"), to deal
 * in the Software without restriction, including without limitation the rights
 * to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
 * copies of the Software, and to permit persons to whom the Software is
 * furnished to do so, subject to the following conditions:
 *
 * The above copyright notice and this permission notice shall be included in all
 * copies or substantial portions of the Software.
 *
 * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
 * IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
 * FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
 * AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
 * LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
 * OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
 * SOFTWARE.
 */

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace RichText
{
    public struct RubySpan
    {
        public int StartVisibleIndex;
        public int EndVisibleIndex;
        public string RubyText;
    }

    internal enum UguiTagKind
    {
        None = 0,
        Bold = 1,
        Italic = 2,
        Color = 3,
        Size = 4
    }

    /// <summary>
    /// Pre-parsed rich text representation that enables O(1) visible-character lookup,
    /// O(1) inline pause lookup, and single-pass StringBuilder reveal without per-character rescanning.
    /// </summary>
    public sealed class PreparsedRichText
    {
        private const string HiddenColorOpenTag = "<color=#00000000>";
        private const string ColorCloseTag = "</color>";

        private struct ActiveTagEntry
        {
            public UguiTagKind Kind;
            public string RawOpenTag;
            public string CloseTag;
        }

        public static readonly PreparsedRichText Empty = new PreparsedRichText(
            string.Empty,
            string.Empty,
            Array.Empty<int>(),
            new[] { 0 },
            new[] { 0 },
            new[] { string.Empty },
            new[] { string.Empty },
            string.Empty,
            new Dictionary<int, float>(),
            new List<RubySpan>(),
            -1);

        public string ProcessedText { get; }
        public int VisibleLength => visibleRawIndices.Length;
        public Dictionary<int, float> PauseMap { get; }
        public List<RubySpan> RubySpans { get; }
        public bool HasPauses => maxPauseVisibleIndex >= 0;

        private readonly string strippedColorText;
        private readonly int[] visibleRawIndices;
        private readonly int[] prefixRawEnd;
        private readonly int[] tailStrippedStart;
        private readonly string[] prefixCloseTags;
        private readonly string[] tailReopenNonColorTags;
        private readonly string finalCloseNonColorTags;
        private readonly int maxPauseVisibleIndex;

        private PreparsedRichText(
            string processedText,
            string strippedColorText,
            int[] visibleRawIndices,
            int[] prefixRawEnd,
            int[] tailStrippedStart,
            string[] prefixCloseTags,
            string[] tailReopenNonColorTags,
            string finalCloseNonColorTags,
            Dictionary<int, float> pauseMap,
            List<RubySpan> rubySpans,
            int maxPauseVisibleIndex)
        {
            ProcessedText = processedText;
            this.strippedColorText = strippedColorText;
            this.visibleRawIndices = visibleRawIndices;
            this.prefixRawEnd = prefixRawEnd;
            this.tailStrippedStart = tailStrippedStart;
            this.prefixCloseTags = prefixCloseTags;
            this.tailReopenNonColorTags = tailReopenNonColorTags;
            this.finalCloseNonColorTags = finalCloseNonColorTags;
            PauseMap = pauseMap;
            RubySpans = rubySpans;
            this.maxPauseVisibleIndex = maxPauseVisibleIndex;
        }

        public static PreparsedRichText Parse(string raw, bool skipPlaceholderSubstitution = false)
        {
            var processed = StringExt.PreprocessScenarioText(
                raw,
                out var pauseMap,
                out var rubySpans,
                skipPlaceholderSubstitution);
            return FromProcessed(processed, pauseMap, rubySpans);
        }

        public static PreparsedRichText FromProcessed(
            string processedRichText,
            Dictionary<int, float> pauseMap = null,
            List<RubySpan> rubySpans = null)
        {
            var safePauseMap = pauseMap ?? new Dictionary<int, float>();
            var safeRubySpans = rubySpans ?? new List<RubySpan>();

            var maxPauseIdx = -1;
            if (safePauseMap.Count > 0)
            {
                foreach (var kv in safePauseMap)
                {
                    if (kv.Value > 0f && kv.Key > maxPauseIdx)
                    {
                        maxPauseIdx = kv.Key;
                    }
                }
            }

            if (string.IsNullOrEmpty(processedRichText))
            {
                if (safePauseMap.Count == 0 && safeRubySpans.Count == 0)
                {
                    return Empty;
                }

                return new PreparsedRichText(
                    string.Empty,
                    string.Empty,
                    Array.Empty<int>(),
                    new[] { 0 },
                    new[] { 0 },
                    new[] { string.Empty },
                    new[] { string.Empty },
                    string.Empty,
                    safePauseMap,
                    safeRubySpans,
                    maxPauseIdx);
            }

            var len = processedRichText.Length;
            var visRawList = new List<int>(len);
            var prefixRawEndList = new List<int>(len + 1) { 0 };
            var tailStrippedStartList = new List<int>(len + 1) { 0 };
            var prefixCloseList = new List<string>(len + 1) { string.Empty };
            var tailReopenList = new List<string>(len + 1) { string.Empty };

            var strippedSb = new StringBuilder(len);
            var tagStack = new List<ActiveTagEntry>(4);
            var cachedClose = string.Empty;
            var cachedReopen = string.Empty;
            var stackDirty = false;

            var i = 0;
            while (i < len)
            {
                if (processedRichText[i] == '<' &&
                    StringExt.TryParseSupportedUguiTag(processedRichText, i, out var closeIdx, out var kind, out var isClosing))
                {
                    var tagLen = closeIdx - i + 1;
                    if (isClosing)
                    {
                        PopMatchingTag(tagStack, kind);
                    }
                    else
                    {
                        tagStack.Add(new ActiveTagEntry
                        {
                            Kind = kind,
                            RawOpenTag = processedRichText.Substring(i, tagLen),
                            CloseTag = GetCloseTagString(kind)
                        });
                    }

                    stackDirty = true;

                    if (kind != UguiTagKind.Color)
                    {
                        strippedSb.Append(processedRichText, i, tagLen);
                    }

                    i = closeIdx + 1;
                    continue;
                }

                visRawList.Add(i);
                strippedSb.Append(processedRichText[i]);
                i++;

                if (stackDirty)
                {
                    BuildStackTagStrings(tagStack, out cachedClose, out cachedReopen);
                    stackDirty = false;
                }

                prefixRawEndList.Add(i);
                tailStrippedStartList.Add(strippedSb.Length);
                prefixCloseList.Add(cachedClose);
                tailReopenList.Add(cachedReopen);
            }

            var finalCloseNonColor = BuildNonColorCloseTags(tagStack);

            return new PreparsedRichText(
                processedRichText,
                strippedSb.ToString(),
                visRawList.ToArray(),
                prefixRawEndList.ToArray(),
                tailStrippedStartList.ToArray(),
                prefixCloseList.ToArray(),
                tailReopenList.ToArray(),
                finalCloseNonColor,
                safePauseMap,
                safeRubySpans,
                maxPauseIdx);
        }

        public float GetInlinePauseAt(int visibleIndex)
        {
            if (PauseMap != null && PauseMap.TryGetValue(visibleIndex, out var sec) && sec > 0f)
            {
                return sec;
            }

            return 0f;
        }

        public bool HasPauseAtOrAfter(int visibleIndex)
        {
            return maxPauseVisibleIndex >= visibleIndex;
        }

        public char GetVisibleChar(int visibleIndex)
        {
            if (visibleIndex < 0 || visibleIndex >= visibleRawIndices.Length)
            {
                return '\0';
            }

            return ProcessedText[visibleRawIndices[visibleIndex]];
        }

        public int GetRawIndex(int visibleIndex)
        {
            if (visibleIndex < 0 || visibleIndex >= visibleRawIndices.Length)
            {
                return -1;
            }

            return visibleRawIndices[visibleIndex];
        }

        public bool HasRubyEndInRange(int prevVisibleCount, int currentVisibleCount)
        {
            if (RubySpans == null || RubySpans.Count == 0)
            {
                return false;
            }

            for (var i = 0; i < RubySpans.Count; i++)
            {
                var endIdx = RubySpans[i].EndVisibleIndex;
                if (endIdx > prevVisibleCount && endIdx <= currentVisibleCount)
                {
                    return true;
                }
            }

            return false;
        }

        public string SubString(int visibleCount, StringBuilder reusableBuilder = null)
        {
            if (string.IsNullOrEmpty(ProcessedText) || visibleCount <= 0)
            {
                return string.Empty;
            }

            if (visibleCount >= VisibleLength)
            {
                return ProcessedText;
            }

            var rawEnd = prefixRawEnd[visibleCount];
            var closeTags = prefixCloseTags[visibleCount];
            if (closeTags.Length == 0)
            {
                return ProcessedText.Substring(0, rawEnd);
            }

            var sb = reusableBuilder ?? new StringBuilder(rawEnd + closeTags.Length);
            sb.Clear();
            sb.Append(ProcessedText, 0, rawEnd);
            sb.Append(closeTags);
            return sb.ToString();
        }

        public string RevealWithHiddenTail(int visibleCount, StringBuilder reusableBuilder = null)
        {
            if (string.IsNullOrEmpty(ProcessedText))
            {
                return ProcessedText;
            }

            if (visibleCount >= VisibleLength)
            {
                return ProcessedText;
            }

            if (visibleCount < 0)
            {
                visibleCount = 0;
            }

            var rawEnd = prefixRawEnd[visibleCount];
            var closeTags = prefixCloseTags[visibleCount];
            var reopenTags = tailReopenNonColorTags[visibleCount];
            var tailStart = tailStrippedStart[visibleCount];
            var tailLen = strippedColorText.Length - tailStart;

            var needed = rawEnd + closeTags.Length + HiddenColorOpenTag.Length +
                         reopenTags.Length + tailLen + finalCloseNonColorTags.Length + ColorCloseTag.Length;
            var sb = reusableBuilder ?? new StringBuilder(needed);
            sb.Clear();
            if (sb.Capacity < needed)
            {
                sb.Capacity = needed;
            }

            if (rawEnd > 0)
            {
                sb.Append(ProcessedText, 0, rawEnd);
            }

            if (closeTags.Length > 0)
            {
                sb.Append(closeTags);
            }

            sb.Append(HiddenColorOpenTag);

            if (reopenTags.Length > 0)
            {
                sb.Append(reopenTags);
            }

            if (tailLen > 0)
            {
                sb.Append(strippedColorText, tailStart, tailLen);
            }

            if (finalCloseNonColorTags.Length > 0)
            {
                sb.Append(finalCloseNonColorTags);
            }

            sb.Append(ColorCloseTag);
            return sb.ToString();
        }

        private static void PopMatchingTag(List<ActiveTagEntry> stack, UguiTagKind kind)
        {
            for (var i = stack.Count - 1; i >= 0; i--)
            {
                if (stack[i].Kind == kind)
                {
                    stack.RemoveRange(i, stack.Count - i);
                    return;
                }
            }
        }

        private static string GetCloseTagString(UguiTagKind kind)
        {
            switch (kind)
            {
                case UguiTagKind.Bold: return "</b>";
                case UguiTagKind.Italic: return "</i>";
                case UguiTagKind.Color: return ColorCloseTag;
                case UguiTagKind.Size: return "</size>";
                default: return string.Empty;
            }
        }

        private static void BuildStackTagStrings(
            List<ActiveTagEntry> stack,
            out string closeTags,
            out string reopenNonColorTags)
        {
            if (stack.Count == 0)
            {
                closeTags = string.Empty;
                reopenNonColorTags = string.Empty;
                return;
            }

            var closeSb = new StringBuilder(stack.Count * 8);
            for (var i = stack.Count - 1; i >= 0; i--)
            {
                closeSb.Append(stack[i].CloseTag);
            }
            closeTags = closeSb.ToString();

            StringBuilder reopenSb = null;
            for (var i = 0; i < stack.Count; i++)
            {
                if (stack[i].Kind != UguiTagKind.Color)
                {
                    if (reopenSb == null)
                    {
                        reopenSb = new StringBuilder(16);
                    }
                    reopenSb.Append(stack[i].RawOpenTag);
                }
            }
            reopenNonColorTags = reopenSb != null ? reopenSb.ToString() : string.Empty;
        }

        private static string BuildNonColorCloseTags(List<ActiveTagEntry> stack)
        {
            if (stack.Count == 0)
            {
                return string.Empty;
            }

            StringBuilder sb = null;
            for (var i = stack.Count - 1; i >= 0; i--)
            {
                if (stack[i].Kind != UguiTagKind.Color)
                {
                    if (sb == null)
                    {
                        sb = new StringBuilder(16);
                    }
                    sb.Append(stack[i].CloseTag);
                }
            }

            return sb != null ? sb.ToString() : string.Empty;
        }
    }

    public static class StringExt
    {
        private struct RubyOpenEntry
        {
            public int StartVisibleIndex;
            public string RubyText;
        }

        public static string SubstitutePlaceholders(string raw)
        {
            if (string.IsNullOrEmpty(raw) || raw.IndexOf('[') < 0)
            {
                return raw ?? string.Empty;
            }

            var result = ReplaceCaseInsensitive(raw, "[USERNAME]", ArisStudio.MainControl.PlayerUserName);
            result = ReplaceCaseInsensitive(result, "[CALLNAME]", ArisStudio.MainControl.PlayerCallName);
            return result;
        }

        public static string PreprocessScenarioText(
            string raw,
            out Dictionary<int, float> pauseMap,
            out List<RubySpan> rubySpans)
        {
            return PreprocessScenarioText(raw, out pauseMap, out rubySpans, skipPlaceholderSubstitution: false);
        }

        public static string PreprocessScenarioText(
            string raw,
            out Dictionary<int, float> pauseMap,
            out List<RubySpan> rubySpans,
            bool skipPlaceholderSubstitution)
        {
            pauseMap = new Dictionary<int, float>();
            rubySpans = new List<RubySpan>();

            if (string.IsNullOrEmpty(raw))
            {
                return string.Empty;
            }

            var text = skipPlaceholderSubstitution ? raw : SubstitutePlaceholders(raw);
            if (text.IndexOf('[') < 0 &&
                text.IndexOf("#n", StringComparison.Ordinal) < 0 &&
                text.IndexOf("<br", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf('\r') < 0)
            {
                return text;
            }

            var sb = new StringBuilder(text.Length + 16);
            var visibleIndex = 0;

            // Track whether each open tag originated from NGUI BBCode (true) or HTML (false)
            // so mixing [RRGGBB] with </color> (or [b] with </b>, etc.) decrements BBCode depth accurately.
            var colorOriginStack = new Stack<bool>();
            var boldOriginStack = new Stack<bool>();
            var italicOriginStack = new Stack<bool>();
            var sizeOriginStack = new Stack<bool>();
            var openBbColorTags = 0;
            var openBbBoldTags = 0;
            var openBbItalicTags = 0;
            var openBbSizeTags = 0;
            var rubyStack = new Stack<RubyOpenEntry>();

            var len = text.Length;
            var i = 0;
            while (i < len)
            {
                var c = text[i];

                // Normalize CRLF / lone CR to LF.
                if (c == '\r')
                {
                    if (i + 1 < len && text[i + 1] == '\n')
                    {
                        i++;
                    }
                    sb.Append('\n');
                    visibleIndex++;
                    i++;
                    continue;
                }

                // Official Blue Archive scenario line-break escape: #n -> \n.
                if (c == '#' && i + 1 < len && text[i + 1] == 'n')
                {
                    sb.Append('\n');
                    visibleIndex++;
                    i += 2;
                    continue;
                }

                // Handle <br> / <br/> / <br /> and supported UGUI HTML rich-text tags.
                if (c == '<')
                {
                    if (TryParseBreakTag(text, i, out var brCloseIdx))
                    {
                        sb.Append('\n');
                        visibleIndex++;
                        i = brCloseIdx + 1;
                        continue;
                    }

                    if (TryParseSupportedUguiTag(text, i, out var closeIdx, out var kind, out var isClosing))
                    {
                        var tagLen = closeIdx - i + 1;
                        sb.Append(text, i, tagLen);
                        UpdateTagOriginStack(
                            kind,
                            isClosing,
                            fromBbCode: false,
                            colorOriginStack,
                            boldOriginStack,
                            italicOriginStack,
                            sizeOriginStack,
                            ref openBbColorTags,
                            ref openBbBoldTags,
                            ref openBbItalicTags,
                            ref openBbSizeTags);
                        i = closeIdx + 1;
                        continue;
                    }
                }

                // Parse NGUI BBCode / inline pause / ruby / stripped official tags: [...]
                if (c == '[')
                {
                    var closeBracket = text.IndexOf(']', i + 1);
                    if (closeBracket > i + 1)
                    {
                        var innerStart = i + 1;
                        var innerLen = closeBracket - innerStart;
                        var inner = text.Substring(innerStart, innerLen);

                        if (inner == "-")
                        {
                            if (colorOriginStack.Count > 0)
                            {
                                sb.Append("</color>");
                                if (colorOriginStack.Pop() && openBbColorTags > 0)
                                {
                                    openBbColorTags--;
                                }
                            }
                            i = closeBracket + 1;
                            continue;
                        }

                        if (string.Equals(inner, "b", StringComparison.OrdinalIgnoreCase))
                        {
                            sb.Append("<b>");
                            boldOriginStack.Push(true);
                            openBbBoldTags++;
                            i = closeBracket + 1;
                            continue;
                        }

                        if (string.Equals(inner, "/b", StringComparison.OrdinalIgnoreCase))
                        {
                            if (boldOriginStack.Count > 0)
                            {
                                sb.Append("</b>");
                                if (boldOriginStack.Pop() && openBbBoldTags > 0)
                                {
                                    openBbBoldTags--;
                                }
                            }
                            else
                            {
                                sb.Append("</b>");
                            }
                            i = closeBracket + 1;
                            continue;
                        }

                        if (string.Equals(inner, "i", StringComparison.OrdinalIgnoreCase))
                        {
                            sb.Append("<i>");
                            italicOriginStack.Push(true);
                            openBbItalicTags++;
                            i = closeBracket + 1;
                            continue;
                        }

                        if (string.Equals(inner, "/i", StringComparison.OrdinalIgnoreCase))
                        {
                            if (italicOriginStack.Count > 0)
                            {
                                sb.Append("</i>");
                                if (italicOriginStack.Pop() && openBbItalicTags > 0)
                                {
                                    openBbItalicTags--;
                                }
                            }
                            else
                            {
                                sb.Append("</i>");
                            }
                            i = closeBracket + 1;
                            continue;
                        }

                        if (TryParseBracketSizeTag(inner, out var parsedSize))
                        {
                            sb.Append("<size=");
                            sb.Append(parsedSize.ToString(CultureInfo.InvariantCulture));
                            sb.Append('>');
                            sizeOriginStack.Push(true);
                            openBbSizeTags++;
                            i = closeBracket + 1;
                            continue;
                        }

                        if (string.Equals(inner, "/size", StringComparison.OrdinalIgnoreCase))
                        {
                            if (sizeOriginStack.Count > 0)
                            {
                                sb.Append("</size>");
                                if (sizeOriginStack.Pop() && openBbSizeTags > 0)
                                {
                                    openBbSizeTags--;
                                }
                            }
                            i = closeBracket + 1;
                            continue;
                        }

                        if (IsHexColorCode(inner))
                        {
                            sb.Append("<color=#");
                            sb.Append(inner);
                            sb.Append('>');
                            colorOriginStack.Push(true);
                            openBbColorTags++;
                            i = closeBracket + 1;
                            continue;
                        }

                        if (inner.Length > 3 && inner.StartsWith("wa:", StringComparison.OrdinalIgnoreCase))
                        {
                            var msStr = inner.Substring(3).Trim();
                            if (float.TryParse(msStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms > 0f)
                            {
                                var sec = ms / 1000f;
                                if (pauseMap.TryGetValue(visibleIndex, out var existing))
                                {
                                    pauseMap[visibleIndex] = existing + sec;
                                }
                                else
                                {
                                    pauseMap[visibleIndex] = sec;
                                }
                            }
                            i = closeBracket + 1;
                            continue;
                        }

                        if (inner.Length > 5 && inner.StartsWith("ruby=", StringComparison.OrdinalIgnoreCase))
                        {
                            var rubyText = inner.Substring(5);
                            rubyStack.Push(new RubyOpenEntry
                            {
                                StartVisibleIndex = visibleIndex,
                                RubyText = rubyText
                            });
                            i = closeBracket + 1;
                            continue;
                        }

                        if (string.Equals(inner, "/ruby", StringComparison.OrdinalIgnoreCase))
                        {
                            if (rubyStack.Count > 0)
                            {
                                var open = rubyStack.Pop();
                                if (visibleIndex > open.StartVisibleIndex && !string.IsNullOrEmpty(open.RubyText))
                                {
                                    rubySpans.Add(new RubySpan
                                    {
                                        StartVisibleIndex = open.StartVisibleIndex,
                                        EndVisibleIndex = visibleIndex,
                                        RubyText = open.RubyText
                                    });
                                }
                            }
                            i = closeBracket + 1;
                            continue;
                        }

                        if (IsStrippedOfficialNguiTag(inner))
                        {
                            i = closeBracket + 1;
                            continue;
                        }
                    }
                }

                sb.Append(c);
                visibleIndex++;
                i++;
            }

            while (openBbSizeTags > 0)
            {
                sb.Append("</size>");
                openBbSizeTags--;
            }

            while (openBbItalicTags > 0)
            {
                sb.Append("</i>");
                openBbItalicTags--;
            }

            while (openBbBoldTags > 0)
            {
                sb.Append("</b>");
                openBbBoldTags--;
            }

            while (openBbColorTags > 0)
            {
                sb.Append("</color>");
                openBbColorTags--;
            }

            return sb.ToString();
        }

        public static bool IsSupportedRichTextTag(string text, int openAngleIndex, out int closeAngleIndex)
        {
            if (TryParseSupportedUguiTag(text, openAngleIndex, out closeAngleIndex, out _, out _))
            {
                return true;
            }

            closeAngleIndex = -1;
            return false;
        }

        internal static bool TryParseBreakTag(string text, int startIndex, out int endIndex)
        {
            endIndex = -1;
            if (string.IsNullOrEmpty(text) || startIndex < 0 || startIndex + 3 >= text.Length || text[startIndex] != '<')
            {
                return false;
            }

            var b = text[startIndex + 1];
            var r = text[startIndex + 2];
            if ((b != 'b' && b != 'B') || (r != 'r' && r != 'R'))
            {
                return false;
            }

            var p = startIndex + 3;
            while (p < text.Length && text[p] == ' ')
            {
                p++;
            }

            if (p < text.Length && text[p] == '/')
            {
                p++;
                while (p < text.Length && text[p] == ' ')
                {
                    p++;
                }
            }

            if (p < text.Length && text[p] == '>')
            {
                endIndex = p;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Recognizes only valid UGUI rich-text tags:
        /// &lt;b&gt;, &lt;/b&gt;, &lt;i&gt;, &lt;/i&gt;, &lt;color=...&gt;, &lt;/color&gt;, &lt;size=...&gt;, &lt;/size&gt;.
        /// Plain text containing '&lt;' (such as "a &lt; b" or "&lt;3") returns false and is treated as visible text.
        /// </summary>
        internal static bool TryParseSupportedUguiTag(
            string text,
            int startIndex,
            out int endIndex,
            out UguiTagKind kind,
            out bool isClosing)
        {
            endIndex = -1;
            kind = UguiTagKind.None;
            isClosing = false;

            if (string.IsNullOrEmpty(text) || startIndex < 0 || startIndex + 2 >= text.Length || text[startIndex] != '<')
            {
                return false;
            }

            // Find matching '>' before any nested '<' or line break.
            var closeIdx = -1;
            var maxSearch = Math.Min(text.Length, startIndex + 64);
            for (var p = startIndex + 1; p < maxSearch; p++)
            {
                var ch = text[p];
                if (ch == '>')
                {
                    closeIdx = p;
                    break;
                }
                if (ch == '<' || ch == '\n' || ch == '\r')
                {
                    return false;
                }
            }

            if (closeIdx <= startIndex + 1)
            {
                return false;
            }

            var contentStart = startIndex + 1;
            var contentEnd = closeIdx;

            // Disallow leading whitespace immediately after '<' so expressions like "1 < b > 0" are never misread.
            if (char.IsWhiteSpace(text[contentStart]))
            {
                return false;
            }

            if (text[contentStart] == '/')
            {
                isClosing = true;
                contentStart++;
                while (contentStart < contentEnd && char.IsWhiteSpace(text[contentStart]))
                {
                    contentStart++;
                }
                while (contentEnd > contentStart && char.IsWhiteSpace(text[contentEnd - 1]))
                {
                    contentEnd--;
                }

                var closeLen = contentEnd - contentStart;
                if (closeLen == 1)
                {
                    var ch = text[contentStart];
                    if (ch == 'b' || ch == 'B')
                    {
                        kind = UguiTagKind.Bold;
                        endIndex = closeIdx;
                        return true;
                    }
                    if (ch == 'i' || ch == 'I')
                    {
                        kind = UguiTagKind.Italic;
                        endIndex = closeIdx;
                        return true;
                    }
                }
                else if (closeLen == 5 && EqualsSliceIgnoreCase(text, contentStart, "color"))
                {
                    kind = UguiTagKind.Color;
                    endIndex = closeIdx;
                    return true;
                }
                else if (closeLen == 4 && EqualsSliceIgnoreCase(text, contentStart, "size"))
                {
                    kind = UguiTagKind.Size;
                    endIndex = closeIdx;
                    return true;
                }

                return false;
            }

            while (contentEnd > contentStart && char.IsWhiteSpace(text[contentEnd - 1]))
            {
                contentEnd--;
            }

            var openLen = contentEnd - contentStart;
            if (openLen == 1)
            {
                var ch = text[contentStart];
                if (ch == 'b' || ch == 'B')
                {
                    kind = UguiTagKind.Bold;
                    endIndex = closeIdx;
                    return true;
                }
                if (ch == 'i' || ch == 'I')
                {
                    kind = UguiTagKind.Italic;
                    endIndex = closeIdx;
                    return true;
                }
                return false;
            }

            if (openLen > 6 && EqualsSliceIgnoreCase(text, contentStart, "color") && text[contentStart + 5] == '=')
            {
                var valStart = contentStart + 6;
                while (valStart < contentEnd && char.IsWhiteSpace(text[valStart]))
                {
                    valStart++;
                }

                if (valStart < contentEnd && IsValidColorTagValue(text, valStart, contentEnd - valStart))
                {
                    kind = UguiTagKind.Color;
                    endIndex = closeIdx;
                    return true;
                }

                return false;
            }

            if (openLen > 5 && EqualsSliceIgnoreCase(text, contentStart, "size") && text[contentStart + 4] == '=')
            {
                var valStart = contentStart + 5;
                while (valStart < contentEnd && char.IsWhiteSpace(text[valStart]))
                {
                    valStart++;
                }

                if (valStart < contentEnd && IsPositiveIntegerSlice(text, valStart, contentEnd - valStart))
                {
                    kind = UguiTagKind.Size;
                    endIndex = closeIdx;
                    return true;
                }

                return false;
            }

            return false;
        }

        private static bool EqualsSliceIgnoreCase(string text, int start, string target)
        {
            if (start + target.Length > text.Length)
            {
                return false;
            }

            for (var i = 0; i < target.Length; i++)
            {
                var a = text[start + i];
                var b = target[i];
                if (a == b) continue;
                if (char.ToLowerInvariant(a) != char.ToLowerInvariant(b))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsValidColorTagValue(string text, int start, int length)
        {
            if (length <= 0)
            {
                return false;
            }

            // Optional quotes around color value (e.g. <color="#FF0000">).
            if (length >= 2 && (text[start] == '"' || text[start] == '\'') && text[start + length - 1] == text[start])
            {
                start++;
                length -= 2;
                if (length <= 0)
                {
                    return false;
                }
            }

            if (text[start] == '#')
            {
                var hexLen = length - 1;
                if (hexLen != 6 && hexLen != 8 && hexLen != 3 && hexLen != 4)
                {
                    return false;
                }

                for (var i = 1; i < length; i++)
                {
                    var ch = text[start + i];
                    var isHex = (ch >= '0' && ch <= '9') ||
                                (ch >= 'a' && ch <= 'f') ||
                                (ch >= 'A' && ch <= 'F');
                    if (!isHex)
                    {
                        return false;
                    }
                }

                return true;
            }

            // Named colors (e.g. red, lime, yellow, cyan, white, black, etc.): ASCII letters only.
            for (var i = 0; i < length; i++)
            {
                var ch = text[start + i];
                if (!((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z')))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsPositiveIntegerSlice(string text, int start, int length)
        {
            if (length <= 0 || length > 6)
            {
                return false;
            }

            var value = 0;
            for (var i = 0; i < length; i++)
            {
                var ch = text[start + i];
                if (ch < '0' || ch > '9')
                {
                    return false;
                }

                value = value * 10 + (ch - '0');
            }

            return value > 0;
        }

        private static bool TryParseBracketSizeTag(string inner, out int size)
        {
            size = 0;
            if (string.IsNullOrEmpty(inner) || inner.Length <= 5 || !inner.StartsWith("size=", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var val = inner.Substring(5).Trim();
            return int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out size) && size > 0;
        }

        private static bool IsStrippedOfficialNguiTag(string inner)
        {
            if (string.IsNullOrEmpty(inner))
            {
                return false;
            }

            if (string.Equals(inner, "c", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(inner, "/c", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(inner, "u", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(inner, "/u", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(inner, "s", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(inner, "/s", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(inner, "sub", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(inner, "/sub", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(inner, "sup", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(inner, "/sup", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(inner, "url", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(inner, "/url", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (inner.StartsWith("url=", StringComparison.OrdinalIgnoreCase) ||
                inner.StartsWith("SUF=", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        private static void UpdateTagOriginStack(
            UguiTagKind kind,
            bool isClosing,
            bool fromBbCode,
            Stack<bool> colorStack,
            Stack<bool> boldStack,
            Stack<bool> italicStack,
            Stack<bool> sizeStack,
            ref int openBbColorTags,
            ref int openBbBoldTags,
            ref int openBbItalicTags,
            ref int openBbSizeTags)
        {
            switch (kind)
            {
                case UguiTagKind.Color:
                    if (isClosing)
                    {
                        if (colorStack.Count > 0 && colorStack.Pop() && openBbColorTags > 0)
                        {
                            openBbColorTags--;
                        }
                    }
                    else
                    {
                        colorStack.Push(fromBbCode);
                        if (fromBbCode) openBbColorTags++;
                    }
                    break;

                case UguiTagKind.Bold:
                    if (isClosing)
                    {
                        if (boldStack.Count > 0 && boldStack.Pop() && openBbBoldTags > 0)
                        {
                            openBbBoldTags--;
                        }
                    }
                    else
                    {
                        boldStack.Push(fromBbCode);
                        if (fromBbCode) openBbBoldTags++;
                    }
                    break;

                case UguiTagKind.Italic:
                    if (isClosing)
                    {
                        if (italicStack.Count > 0 && italicStack.Pop() && openBbItalicTags > 0)
                        {
                            openBbItalicTags--;
                        }
                    }
                    else
                    {
                        italicStack.Push(fromBbCode);
                        if (fromBbCode) openBbItalicTags++;
                    }
                    break;

                case UguiTagKind.Size:
                    if (isClosing)
                    {
                        if (sizeStack.Count > 0 && sizeStack.Pop() && openBbSizeTags > 0)
                        {
                            openBbSizeTags--;
                        }
                    }
                    else
                    {
                        sizeStack.Push(fromBbCode);
                        if (fromBbCode) openBbSizeTags++;
                    }
                    break;
            }
        }

        public static int MapVisibleIndexToRawIndex(string richText, int targetVisibleIndex)
        {
            if (string.IsNullOrEmpty(richText) || targetVisibleIndex < 0)
            {
                return -1;
            }

            var len = richText.Length;
            var visible = 0;
            var i = 0;
            while (i < len)
            {
                if (richText[i] == '<' && TryParseSupportedUguiTag(richText, i, out var closeIdx, out _, out _))
                {
                    i = closeIdx + 1;
                    continue;
                }

                if (visible == targetVisibleIndex)
                {
                    return i;
                }

                visible++;
                i++;
            }

            return -1;
        }

        public static bool IsRecognizedBracketTag(string text, int openBracketIndex, out int closeBracketIndex)
        {
            closeBracketIndex = -1;
            if (string.IsNullOrEmpty(text) || openBracketIndex < 0 || openBracketIndex >= text.Length || text[openBracketIndex] != '[')
            {
                return false;
            }

            var closeIdx = text.IndexOf(']', openBracketIndex + 1);
            if (closeIdx <= openBracketIndex + 1)
            {
                return false;
            }

            var inner = text.Substring(openBracketIndex + 1, closeIdx - openBracketIndex - 1);
            var matched = inner == "-" ||
                          string.Equals(inner, "b", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(inner, "/b", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(inner, "i", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(inner, "/i", StringComparison.OrdinalIgnoreCase) ||
                          TryParseBracketSizeTag(inner, out _) ||
                          string.Equals(inner, "/size", StringComparison.OrdinalIgnoreCase) ||
                          IsHexColorCode(inner) ||
                          (inner.Length > 3 && inner.StartsWith("wa:", StringComparison.OrdinalIgnoreCase)) ||
                          (inner.Length > 5 && inner.StartsWith("ruby=", StringComparison.OrdinalIgnoreCase)) ||
                          string.Equals(inner, "/ruby", StringComparison.OrdinalIgnoreCase) ||
                          IsStrippedOfficialNguiTag(inner);
            if (matched)
            {
                closeBracketIndex = closeIdx;
            }

            return matched;
        }

        private static bool IsHexColorCode(string s)
        {
            if (s == null || (s.Length != 6 && s.Length != 8))
            {
                return false;
            }

            for (var i = 0; i < s.Length; i++)
            {
                var ch = s[i];
                var isHex = (ch >= '0' && ch <= '9') ||
                            (ch >= 'a' && ch <= 'f') ||
                            (ch >= 'A' && ch <= 'F');
                if (!isHex)
                {
                    return false;
                }
            }

            return true;
        }

        private static string ReplaceCaseInsensitive(string input, string token, string replacement)
        {
            if (string.IsNullOrEmpty(input) || string.IsNullOrEmpty(token))
            {
                return input ?? string.Empty;
            }

            var first = input.IndexOf(token, StringComparison.OrdinalIgnoreCase);
            if (first < 0)
            {
                return input;
            }

            var safeReplacement = replacement ?? string.Empty;
            var sb = new StringBuilder(input.Length + safeReplacement.Length);
            var cursor = 0;
            while (first >= 0)
            {
                sb.Append(input, cursor, first - cursor);
                sb.Append(safeReplacement);
                cursor = first + token.Length;
                first = input.IndexOf(token, cursor, StringComparison.OrdinalIgnoreCase);
            }

            sb.Append(input, cursor, input.Length - cursor);
            return sb.ToString();
        }

        public static string RichTextSubString(this string text, int length)
        {
            if (string.IsNullOrEmpty(text) || length <= 0)
            {
                return string.Empty;
            }

            return PreparsedRichText.FromProcessed(text).SubString(length);
        }

        public static string RichTextRevealWithHiddenTail(this string richText, int visibleCount)
        {
            if (string.IsNullOrEmpty(richText))
            {
                return richText;
            }

            return PreparsedRichText.FromProcessed(richText).RevealWithHiddenTail(visibleCount);
        }

        public static char? RichTextCharAt(this string text, int visibleIndex)
        {
            if (string.IsNullOrEmpty(text) || visibleIndex < 0)
            {
                return null;
            }

            var rawIndex = MapVisibleIndexToRawIndex(text, visibleIndex);
            return rawIndex >= 0 && rawIndex < text.Length ? text[rawIndex] : (char?)null;
        }

        public static int RichTextLength(this string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            var len = text.Length;
            var visible = 0;
            var i = 0;
            while (i < len)
            {
                if (text[i] == '<' && TryParseSupportedUguiTag(text, i, out var closeIdx, out _, out _))
                {
                    i = closeIdx + 1;
                    continue;
                }

                visible++;
                i++;
            }

            return visible;
        }
    }

    internal class RichTextTag
    {
        public UguiTagKind kind;
        public string tagName;
        public string rawOpenTag;

        public string endTag
        {
            get { return "</" + tagName + ">"; }
        }
    }

    public class RichTextSubStringMaker
    {
        private readonly string originalText;
        private readonly StringBuilder middleBuilder;
        private readonly Stack<RichTextTag> tagStack;
        private int consumedLength;

        public int ConsumedLength => consumedLength;

        public RichTextSubStringMaker(string original)
        {
            originalText = original ?? string.Empty;
            middleBuilder = new StringBuilder(originalText.Length);
            tagStack = new Stack<RichTextTag>();
            consumedLength = 0;
        }

        public string GetRichText()
        {
            if (tagStack.Count == 0)
            {
                return middleBuilder.ToString();
            }

            var sb = new StringBuilder(middleBuilder.Length + tagStack.Count * 8);
            sb.Append(middleBuilder);
            foreach (var entry in tagStack)
            {
                sb.Append(entry.endTag);
            }

            return sb.ToString();
        }

        public string GetOpenNonColorTags()
        {
            if (tagStack.Count == 0)
            {
                return string.Empty;
            }

            var tags = tagStack.ToArray();
            var sb = new StringBuilder();
            for (var i = tags.Length - 1; i >= 0; i--)
            {
                if (tags[i].kind != UguiTagKind.Color)
                {
                    sb.Append(tags[i].rawOpenTag);
                }
            }

            return sb.ToString();
        }

        public bool IsConsumable()
        {
            return consumedLength < originalText.Length;
        }

        public bool Consume()
        {
            while (IsConsumable())
            {
                if (originalText[consumedLength] == '<' &&
                    StringExt.TryParseSupportedUguiTag(originalText, consumedLength, out var closeIdx, out var kind, out var isClosing))
                {
                    var tagLen = closeIdx - consumedLength + 1;
                    middleBuilder.Append(originalText, consumedLength, tagLen);
                    if (isClosing)
                    {
                        PopMatchingTag(kind);
                    }
                    else
                    {
                        tagStack.Push(new RichTextTag
                        {
                            kind = kind,
                            tagName = GetTagName(kind),
                            rawOpenTag = originalText.Substring(consumedLength, tagLen)
                        });
                    }

                    consumedLength = closeIdx + 1;
                    continue;
                }

                middleBuilder.Append(originalText[consumedLength]);
                consumedLength++;
                return true;
            }

            return false;
        }

        private void PopMatchingTag(UguiTagKind kind)
        {
            if (tagStack.Count == 0)
            {
                return;
            }

            var found = false;
            foreach (var entry in tagStack)
            {
                if (entry.kind == kind)
                {
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return;
            }

            while (tagStack.Count > 0)
            {
                var popped = tagStack.Pop();
                if (popped.kind == kind)
                {
                    break;
                }
            }
        }

        private static string GetTagName(UguiTagKind kind)
        {
            switch (kind)
            {
                case UguiTagKind.Bold: return "b";
                case UguiTagKind.Italic: return "i";
                case UguiTagKind.Color: return "color";
                case UguiTagKind.Size: return "size";
                default: return string.Empty;
            }
        }
    }
}
