using System;
using System.Text;

namespace Aris.Compiler
{
    public static class ScriptFormatter
    {
        private const int MaxIndentLevel = 240;

        public static string Format(string sourceText)
        {
            var document = ScriptCstDocument.Parse(sourceText);
            var output = new StringBuilder(sourceText.Length);
            if (document.HasBom) output.Append('\uFEFF');
            bool previousBlank = false;
            foreach (var line in document.Lines)
            {
                bool blank = line.Kind == CstNodeKind.Blank;
                if (blank && previousBlank) continue;
                previousBlank = blank;
                var body = line.LineBody;
                if (!blank)
                {
                    if (line.IndentLevel > 0)
                        output.Append(' ', 2 * Math.Min(line.IndentLevel, MaxIndentLevel));
                    else if (line.Kind != CstNodeKind.EndMarker &&
                        line.Kind != CstNodeKind.QuestionBlock && line.Kind != CstNodeKind.ChoiceBlock && line.Kind != CstNodeKind.BeatBlock)
                    {
                        int start = line.FullSpan.Start;
                        if (start == 0 && document.HasBom) start++;
                        output.Append(sourceText, start, body.Start - start);
                    }
                    output.Append(sourceText, body.Start, body.Length);
                }

                // Removing all indentation on a blank LF line following CR must not fuse
                // the two original physical line endings into a single CRLF.
                var ending = line.LineEnding;
                if (blank && ending.Length == 1 && sourceText[ending.Start] == '\n' &&
                    output.Length > 0 && output[output.Length - 1] == '\r')
                    output.Append('\r');
                output.Append(sourceText, ending.Start, ending.Length);
            }
            return output.ToString();
        }
    }
}
