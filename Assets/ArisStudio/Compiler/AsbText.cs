using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ArisStudio;

namespace Aris.Compiler
{
    public static class AsbText
    {
        internal static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly Regex Tokens = new Regex(
            @"\r\n?|\n|(?-i:\\n|#n)|<br *(?:/ *)?>|" +
            @"\[wa:(?<pause>[^\]]*)\]|</\s*(?:b|i|color|size)\s*>|<(?:b|i)\s*>|" +
            @"<color=\s*(?<quote>[""']?)(?:\#[a-f0-9]{3,4}|\#[a-f0-9]{6}|\#[a-f0-9]{8}|[a-z]+)\k<quote>\s*>|" +
            @"<size=\s*(?=[0-9]{0,5}[1-9])\d{1,6}\s*>|\[size=(?<size>[^\]]*)\]|" +
            @"\[(?:/?(?:b|i|c|u|s|sub|sup|url)|ruby=[^\]]+|(?:SUF|url)=[^\]]*|/(?:ruby|size)|-|[0-9a-f]{6}(?:[0-9a-f]{2})?)\]",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Context = new Regex(@"#tr:[A-Za-z0-9_.-]+\z", RegexOptions.CultureInvariant);
        internal static string Display(string value) => Context.Replace(value, "");

        internal static byte[] Digest(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return sha.ComputeHash(bytes);
        }

        public static ulong Id(byte[] canonical)
        {
            var hash = Digest(canonical);
            ulong id = 0;
            for (int i = 0; i < 8; i++) id = (id << 8) | hash[i];
            return id;
        }

        public static byte[] Canonical(string value)
        {
            using (var stream = new MemoryStream())
            {
                int offset = 0;
                foreach (Match m in Tokens.Matches(value))
                {
                    WriteText(stream, value.Substring(offset, m.Index - offset));
                    if (m.Groups["pause"].Success)
                    {
                        if (!float.TryParse(m.Groups["pause"].Value, NumberStyles.Float, CultureInfo.InvariantCulture,
                            out var ms) || ms < 0 || float.IsNaN(ms) || float.IsInfinity(ms))
                            throw new InvalidDataException("Invalid pause duration at field offset " + m.Index + ": " + m.Value);
                        stream.WriteByte(255);
                        stream.WriteByte(0);
                    }
                    else if (m.Value[0] == '\r' || m.Value[0] == '\n' || m.Value == "\\n" || m.Value == "#n" ||
                             m.Value.StartsWith("<br", StringComparison.OrdinalIgnoreCase))
                        stream.WriteByte(10);
                    else if ((m.Groups["size"].Success && (!int.TryParse(m.Groups["size"].Value, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out int size) || size <= 0)) ||
                        (m.Value[0] == '<' && (m.Length > 64 || m.Value.IndexOfAny(new[] { '\n', '\r' }) >= 0)))
                        WriteText(stream, m.Value);
                    offset = m.Index + m.Length;
                }
                WriteText(stream, value.Substring(offset));
                return stream.ToArray();
            }
        }

        private static void WriteText(Stream stream, string text)
        {
            var bytes = Utf8.GetBytes(text);
            stream.Write(bytes, 0, bytes.Length);
        }

        internal static string Printable(byte[] bytes)
        {
            var text = new StringBuilder();
            int start = 0;
            for (int i = 0; i < bytes.Length; i++)
            {
                if (bytes[i] != 255) continue;
                if (i + 1 >= bytes.Length || bytes[i + 1] != 0) throw new InvalidDataException("Invalid STRT token.");
                text.Append(Utf8.GetString(bytes, start, i - start)).Append("[wa]");
                start = ++i + 1;
            }
            return text.Append(Utf8.GetString(bytes, start, bytes.Length - start)).ToString();
        }

        internal static List<string> Pauses(string text)
        {
            var result = new List<string>();
            foreach (Match m in Tokens.Matches(text))
                if (m.Groups["pause"].Success) result.Add(m.Value);
            return result;
        }

        internal static string Template(string source)
        {
            source = Display(source);
            var result = new StringBuilder();
            int offset = 0;
            foreach (Match m in Tokens.Matches(source))
            {
                if (!m.Groups["pause"].Success) continue;
                result.Append(Escape(source.Substring(offset, m.Index - offset))).Append("[wa]");
                offset = m.Index + m.Length;
            }
            return result.Append(Escape(source.Substring(offset))).ToString();
        }

        private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("[", "\\[");

        // Only registered display operands of the expanded grammar can be translated.
        internal static List<AsbPart> Parts(string line)
        {
            var parts = new List<AsbPart>();
            string verb = ScenarioAdvanceRules.TryGetDelayedLeaf(line, out var leaf)
                ? ScenarioAdvanceRules.Keyword(leaf) : string.Empty;
            if (verb == "question" && CompiledQuestion.TryRead(line, out var question))
            {
                int offset = 0;
                void Visible(TextSpan span)
                {
                    parts.Add(new AsbPart(line.Substring(offset, span.Start - offset), false));
                    parts.Add(new AsbPart(line.Substring(span.Start, span.Length), true));
                    offset = span.End;
                }
                Visible(question.Title);
                foreach (var answer in question.Answers) Visible(answer.Text);
                parts.Add(new AsbPart(line.Substring(offset), false));
                return parts;
            }
            int limit;
            switch (verb)
            {
                case "txt": case "t": case "tc": case "th": limit = 3; break;
                case "banner2": case "nextepisode": limit = 2; break;
                case "st": case "stm": case "str": case "banner": case "label": limit = 1; break;
                case "button": case "buttons": case "question": limit = int.MaxValue; break;
                default: limit = 0; break;
            }
            int cursor = 0, end = 0;
            for (int field = 0; field < limit; field++)
            {
                int open = line.IndexOf((char)96, cursor);
                int close = open < 0 ? -1 : line.IndexOf((char)96, open + 1);
                if (close < 0) break;
                cursor = close + 1;
                if ((verb == "button" || verb == "buttons") && field % 2 != 0) continue;
                parts.Add(new AsbPart(line.Substring(end, open + 1 - end), false));
                parts.Add(new AsbPart(line.Substring(open + 1, close - open - 1), true));
                end = close;
            }
            if (end < line.Length) parts.Add(new AsbPart(line.Substring(end), false));
            return parts;
        }
    }

    internal sealed class AsbPart
    {
        internal readonly string Text;
        internal readonly bool Visible;
        internal ulong Id;
        internal AsbPart(string text, bool visible) { Text = text; Visible = visible; }
    }
}
