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

    public static class StringExt
    {
        private static readonly char[] TagBrackets = new char[2] { '<', '>' };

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
            pauseMap = new Dictionary<int, float>();
            rubySpans = new List<RubySpan>();

            if (string.IsNullOrEmpty(raw))
            {
                return string.Empty;
            }

            var text = SubstitutePlaceholders(raw);
            if (text.IndexOf('[') < 0)
            {
                return text;
            }

            var sb = new StringBuilder(text.Length + 16);
            var visibleIndex = 0;
            var openColorTags = 0;
            var openBbColorTags = 0;
            var openBbBoldTags = 0;
            var openBbItalicTags = 0;
            var rubyStack = new Stack<RubyOpenEntry>();

            var len = text.Length;
            var i = 0;
            while (i < len)
            {
                var c = text[i];

                // Pass existing Unity HTML rich-text tags through without advancing visibleIndex.
                if (c == '<')
                {
                    var closeIdx = text.IndexOfAny(TagBrackets, i + 1);
                    if (closeIdx != -1 && text[closeIdx] == '>')
                    {
                        var tagLen = closeIdx - i + 1;
                        sb.Append(text, i, tagLen);
                        UpdateHtmlColorDepth(text, i + 1, closeIdx - i - 1, ref openColorTags);
                        i = closeIdx + 1;
                        continue;
                    }
                }

                // Parse NGUI BBCode / inline pause / ruby tags: [...]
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
                            if (openColorTags > 0)
                            {
                                sb.Append("</color>");
                                openColorTags--;
                                if (openBbColorTags > 0) openBbColorTags--;
                            }
                            i = closeBracket + 1;
                            continue;
                        }

                        if (string.Equals(inner, "b", StringComparison.OrdinalIgnoreCase))
                        {
                            sb.Append("<b>");
                            openBbBoldTags++;
                            i = closeBracket + 1;
                            continue;
                        }

                        if (string.Equals(inner, "/b", StringComparison.OrdinalIgnoreCase))
                        {
                            if (openBbBoldTags > 0)
                            {
                                sb.Append("</b>");
                                openBbBoldTags--;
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
                            openBbItalicTags++;
                            i = closeBracket + 1;
                            continue;
                        }

                        if (string.Equals(inner, "/i", StringComparison.OrdinalIgnoreCase))
                        {
                            if (openBbItalicTags > 0)
                            {
                                sb.Append("</i>");
                                openBbItalicTags--;
                            }
                            else
                            {
                                sb.Append("</i>");
                            }
                            i = closeBracket + 1;
                            continue;
                        }

                        if (IsHexColorCode(inner))
                        {
                            sb.Append("<color=#");
                            sb.Append(inner);
                            sb.Append('>');
                            openColorTags++;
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
                    }
                }

                sb.Append(c);
                visibleIndex++;
                i++;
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
                if (richText[i] == '<')
                {
                    var closeIdx = richText.IndexOfAny(TagBrackets, i + 1);
                    if (closeIdx != -1 && richText[closeIdx] == '>')
                    {
                        i = closeIdx + 1;
                        continue;
                    }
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
                          IsHexColorCode(inner) ||
                          (inner.Length > 3 && inner.StartsWith("wa:", StringComparison.OrdinalIgnoreCase)) ||
                          (inner.Length > 5 && inner.StartsWith("ruby=", StringComparison.OrdinalIgnoreCase)) ||
                          string.Equals(inner, "/ruby", StringComparison.OrdinalIgnoreCase);
            if (matched)
            {
                closeBracketIndex = closeIdx;
            }

            return matched;
        }

        private struct RubyOpenEntry
        {
            public int StartVisibleIndex;
            public string RubyText;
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

        private static void UpdateHtmlColorDepth(string text, int start, int length, ref int openColorTags)
        {
            if (length <= 0) return;
            var inner = text.Substring(start, length).Trim();
            if (inner.StartsWith("/"))
            {
                var closeName = inner.Substring(1).Trim();
                if (string.Equals(closeName, "color", StringComparison.OrdinalIgnoreCase) && openColorTags > 0)
                {
                    openColorTags--;
                }
            }
            else if (inner.StartsWith("color", StringComparison.OrdinalIgnoreCase) &&
                     (inner.Length == 5 || inner[5] == '=' || char.IsWhiteSpace(inner[5])))
            {
                openColorTags++;
            }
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

            var m = new RichTextSubStringMaker(text);
            for (int i = 0; i < length; i++)
            {
                if (!m.IsConsumable())
                {
                    break;
                }
                m.Consume();
            }

            return m.GetRichText();
        }

        public static string RichTextRevealWithHiddenTail(this string richText, int visibleCount)
        {
            if (string.IsNullOrEmpty(richText))
            {
                return richText;
            }

            if (visibleCount >= richText.RichTextLength())
            {
                return richText;
            }

            var maker = new RichTextSubStringMaker(richText);
            for (var i = 0; i < visibleCount; i++)
            {
                if (!maker.IsConsumable())
                {
                    break;
                }

                maker.Consume();
            }

            var prefix = maker.GetRichText();
            var rawTail = richText.Substring(maker.ConsumedLength);
            var cleanTail = StripColorTags(rawTail);
            var reopenTags = maker.GetOpenNonColorTags();

            var sb = new StringBuilder(prefix.Length + reopenTags.Length + cleanTail.Length + 26);
            sb.Append(prefix);
            sb.Append("<color=#00000000>");
            sb.Append(reopenTags);
            sb.Append(cleanTail);
            sb.Append("</color>");
            return sb.ToString();
        }

        private static string StripColorTags(string tail)
        {
            if (string.IsNullOrEmpty(tail) || tail.IndexOf('<') < 0)
            {
                return tail;
            }

            var sb = new StringBuilder(tail.Length);
            for (var i = 0; i < tail.Length; i++)
            {
                if (tail[i] == '<')
                {
                    var bracketIndex = tail.IndexOfAny(TagBrackets, i + 1);
                    if (bracketIndex != -1 && tail[bracketIndex] == '>' &&
                        IsColorTagContent(tail, i + 1, bracketIndex - i - 1))
                    {
                        i = bracketIndex;
                        continue;
                    }
                }

                sb.Append(tail[i]);
            }

            return sb.ToString();
        }

        private static bool IsColorTagContent(string text, int start, int length)
        {
            if (length <= 0)
            {
                return false;
            }

            var inner = text.Substring(start, length).Trim();
            if (inner.StartsWith("/"))
            {
                var closeName = inner.Substring(1).Trim();
                return string.Equals(closeName, "color", StringComparison.OrdinalIgnoreCase);
            }

            if (!inner.StartsWith("color", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return inner.Length == 5 || inner[5] == '=' || char.IsWhiteSpace(inner[5]);
        }

        public static char? RichTextCharAt(this string text, int visibleIndex)
        {
            if (string.IsNullOrEmpty(text) || visibleIndex < 0)
            {
                return null;
            }

            var m = new RichTextSubStringMaker(text);
            var count = 0;
            while (m.IsConsumable())
            {
                if (m.Consume())
                {
                    if (count == visibleIndex)
                    {
                        var pos = m.ConsumedLength - 1;
                        return pos >= 0 && pos < text.Length ? text[pos] : (char?)null;
                    }
                    count += 1;
                }
            }

            return null;
        }

        public static int RichTextLength(this string text)
        {
            var m = new RichTextSubStringMaker(text);
            var length = 0;
            while (m.IsConsumable())
            {
                if (m.Consume())
                {
                    length += 1;
                }
            }

            return length;
        }
    }

    class RichTextTag
    {
        public string tagName;
        public string rawOpenTag;

        public string endTag
        {
            get { return "</" + tagName + ">"; }
        }
    }

    public class RichTextSubStringMaker
    {
        private string originalText;
        private string middleText;
        private Stack<RichTextTag> tagStack;
        private int consumedLength;

        private static readonly char[] tagBrackets = new char[2] { '<', '>' };

        public int ConsumedLength => consumedLength;

        public RichTextSubStringMaker(string original)
        {
            this.originalText = original ?? string.Empty;
            middleText = "";
            tagStack = new Stack<RichTextTag>();
            consumedLength = 0;
        }

        public string GetRichText()
        {
            if (tagStack.Count == 0)
            {
                return middleText;
            }

            var ret = middleText;
            // Caution! we iterate tags from the last item of the stack.
            // copiedQueue's first item is tagStack's last item.
            var copiedQueue = new Queue<RichTextTag>(tagStack);
            while (copiedQueue.Count != 0)
            {
                ret += copiedQueue.Dequeue().endTag;
            }

            return ret;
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
                if (!string.Equals(tags[i].tagName, "color", StringComparison.OrdinalIgnoreCase))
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

        // ReSharper disable Unity.PerformanceAnalysis
        // Return if real character is consumed
        // If line's last part is closing tag, this function return false when consumed last closing tag.
        public bool Consume()
        {
            if (!IsConsumable())
            {
                return false;
            }

            var peekedOriginChar = PeekNextOriginChar();
            // Only consume a tag if a closing bracket (>) was found before another '<'.
            var hasClosingBracket = peekedOriginChar == '<' && IsNextTagBracketClosing(consumedLength + 1);
            var isEndTag = hasClosingBracket && PeekNextNextOriginChar() == '/';
            var isStartTag = hasClosingBracket && !isEndTag;
            if (isStartTag || isEndTag)
            {
                if (isEndTag)
                {
                    ConsumeEndTag();
                }
                else
                {
                    ConsumeStartTag();
                }

                if (IsConsumable())
                {
                    return Consume();
                }

                return false;
            }

            ConsumeRawChar();
            return true;
        }

        private char? PeekNextNextOriginChar()
        {
            if (originalText.Length <= consumedLength + 1)
            {
                return null;
            }

            return originalText[consumedLength + 1];
        }

        private char PeekNextOriginChar()
        {
            return originalText[consumedLength];
        }

        // Returns if the first tag bracket found in the string is '>', as opposed to '<'
        private bool IsNextTagBracketClosing(int charIndexToStartSearch = 0)
        {
            int bracketIndex = originalText.IndexOfAny(tagBrackets, charIndexToStartSearch);

            return bracketIndex != -1 && originalText[bracketIndex] == '>';
        }

        private void ConsumeStartTag()
        {
            if (!IsConsumable() || PeekNextOriginChar() != '<')
            {
                return;
            }

            var startOffset = consumedLength;
            var tagName = "";
            bool tagNameComplete = false;

            ConsumeRawChar();

            while (true)
            {
                var consumedChar = ConsumeRawChar();
                if (consumedChar == null)
                {
                    Debug.LogWarning("Cannot close start tag");
                    return;
                }

                if (consumedChar == '>')
                {
                    if (string.IsNullOrEmpty(tagName))
                    {
                        Debug.LogWarning("Empty tag name");
                        return;
                    }

                    tagStack.Push(new RichTextTag
                    {
                        tagName = tagName,
                        rawOpenTag = originalText.Substring(startOffset, consumedLength - startOffset)
                    });
                    return;
                }

                if (!tagNameComplete)
                {
                    if (!char.IsLetterOrDigit(consumedChar.Value))
                    {
                        tagNameComplete = true;
                    }
                    else
                    {
                        tagName += consumedChar;
                    }
                }
            }
        }

        private void ConsumeEndTag()
        {
            if (!IsConsumable() || PeekNextOriginChar() != '<' || PeekNextNextOriginChar() != '/')
            {
                return;
            }

            var tagName = "";
            bool tagNameComplete = false;

            ConsumeRawChar();
            ConsumeRawChar();

            while (true)
            {
                var consumedChar = ConsumeRawChar();
                if (consumedChar == null)
                {
                    Debug.LogWarning("Cannot close end tag");
                    return;
                }

                if (consumedChar == '>')
                {
                    if (string.IsNullOrEmpty(tagName))
                    {
                        Debug.LogWarning("Empty end tag name");
                        return;
                    }

                    if (tagStack.Count == 0)
                    {
                        Debug.LogWarning("Could not pop tag " + tagName + " (tag stack is empty)");
                        return;
                    }

                    if (string.Equals(tagStack.Peek().tagName, tagName, StringComparison.OrdinalIgnoreCase))
                    {
                        tagStack.Pop();
                        return;
                    }

                    // Search deeper in the stack in case an inner tag was left unclosed.
                    var foundMatch = false;
                    foreach (var entry in tagStack)
                    {
                        if (string.Equals(entry.tagName, tagName, StringComparison.OrdinalIgnoreCase))
                        {
                            foundMatch = true;
                            break;
                        }
                    }

                    if (!foundMatch)
                    {
                        Debug.LogWarning("Could not pop tag " + tagName + " expected " + tagStack.Peek().tagName);
                        return;
                    }

                    while (tagStack.Count > 0)
                    {
                        var popped = tagStack.Pop();
                        if (string.Equals(popped.tagName, tagName, StringComparison.OrdinalIgnoreCase))
                        {
                            break;
                        }
                    }

                    return;
                }

                if (!tagNameComplete)
                {
                    if (!char.IsLetterOrDigit(consumedChar.Value))
                    {
                        tagNameComplete = true;
                    }
                    else
                    {
                        tagName += consumedChar;
                    }
                }
            }
        }

        private char? ConsumeRawChar()
        {
            if (consumedLength >= originalText.Length)
            {
                return null;
            }

            var peeked = PeekNextOriginChar();
            this.middleText += peeked;
            this.consumedLength += 1;
            return peeked;
        }
    }
}