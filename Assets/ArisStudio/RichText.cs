using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace RichText
{
    public static class StringExt
    {
        private static readonly char[] TagBrackets = new char[2] { '<', '>' };

        public static string RichTextSubString(this string text, int length)
        {
            var m = new RichTextSubStringMaker(text);
            for (int i = 0; i < length; i++)
            {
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
            this.originalText = original;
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
            Debug.Assert(IsConsumable());
            var peekedOriginChar = PeekNextOriginChar();
            // Only consume the start tag if a tag closing bracket (>) was found.
            var isStartTag = peekedOriginChar == '<' && IsNextTagBracketClosing(consumedLength + 1);
            var isEndTag = peekedOriginChar == '<' && PeekNextNextOriginChar() == '/';
            if (isStartTag || isEndTag)
            {
                if (isEndTag)
                {
                    ConsumeEndTag();
                }
                else if (isStartTag)
                {
                    ConsumeStartTag();
                }

                if (IsConsumable())
                {
                    return Consume();
                }
                else
                {
                    return false;
                }
            }
            else
            {
                ConsumeRawChar();
                return true;
            }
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
            Debug.Assert(PeekNextOriginChar() == '<');
            var startOffset = consumedLength;
            var tagName = "";
            bool tagNameComplete = false;

            ConsumeRawChar();

            while (true)
            {
                var consumedChar = ConsumeRawChar();
                if (consumedChar == null)
                {
                    Debug.LogError("Cannot close start tag");
                    return;
                }

                if (consumedChar == '>')
                {
                    if (tagName == "")
                    {
                        Debug.LogWarning("Empty tag name");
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
            Debug.Assert(PeekNextOriginChar() == '<');
            Debug.Assert(PeekNextNextOriginChar() == '/');
            var tagName = "";
            bool tagNameComplete = false;

            ConsumeRawChar();
            ConsumeRawChar();

            while (true)
            {
                var consumedChar = ConsumeRawChar();
                if (consumedChar == null)
                {
                    Debug.LogError("Cannot close start tag");
                    return;
                }

                if (consumedChar == '>')
                {
                    if (tagName == "")
                    {
                        Debug.LogWarning("Empty tag name");
                    }

                    if (tagStack.Count == 0)
                    {
                        Debug.LogError("Could not pop tag " + tagName);
                    }

                    if (tagStack.Peek().tagName != tagName)
                    {
                        Debug.LogError("Could not pop tag " + tagName + " expeted " + tagStack.Peek().tagName);
                    }

                    tagStack.Pop();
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
            if (consumedLength > originalText.Length)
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