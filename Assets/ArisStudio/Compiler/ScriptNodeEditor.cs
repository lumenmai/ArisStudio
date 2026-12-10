using System;

namespace Aris.Compiler
{
    public readonly struct TextEdit
    {
        public int Start { get; }
        public int Length { get; }
        public string NewText { get; }

        public TextEdit(TextSpan span, string newText)
        {
            Start = span.Start;
            Length = span.Length;
            NewText = newText ?? throw new ArgumentNullException(nameof(newText));
        }
    }

    public enum NodeEditStatus { Ok, SpanMismatch, KindMismatch, InvalidReplacement }

    public sealed class NodeEditResult
    {
        public NodeEditStatus Status { get; }
        public TextEdit? Edit { get; }
        public string UpdatedText { get; }

        internal NodeEditResult(NodeEditStatus status, TextEdit? edit = null, string updatedText = null)
        {
            Status = status;
            Edit = edit;
            UpdatedText = updatedText;
        }
    }

    public static class ScriptNodeEditor
    {
        public static NodeEditResult ComputeNodeEdit(string sourceText, TextSpan expectedSpan,
            CstNodeKind expectedKind, string newContentText)
        {
            var before = ScriptCstDocument.Parse(sourceText);
            ScriptCstNode target = null;
            foreach (var node in before.Lines)
            {
                if (node.ContentSpan.Start == expectedSpan.Start && node.ContentSpan.Length == expectedSpan.Length)
                {
                    target = node;
                    break;
                }
            }
            if (target == null) return new NodeEditResult(NodeEditStatus.SpanMismatch);
            if (target.Kind != expectedKind) return new NodeEditResult(NodeEditStatus.KindMismatch);
            if (newContentText == null || (target.StartLine == target.EndLine &&
                (newContentText.IndexOf('\r') >= 0 || newContentText.IndexOf('\n') >= 0)))
                return new NodeEditResult(NodeEditStatus.InvalidReplacement);

            string updated = sourceText.Substring(0, expectedSpan.Start) + newContentText +
                sourceText.Substring(expectedSpan.End);
            var after = ScriptCstDocument.Parse(updated);
            if (after.HasBom != before.HasBom || after.Lines.Count != before.Lines.Count)
                return new NodeEditResult(NodeEditStatus.InvalidReplacement);
            var candidate = after.Lines[target.StartLine - 1];
            if (candidate.ContentSpan.Start != expectedSpan.Start || candidate.ContentSpan.Length != newContentText.Length)
                return new NodeEditResult(NodeEditStatus.InvalidReplacement);
            // Each node starts on a distinct physical line. Its subtree's last line
            // determines parentage and sibling boundaries, including unfinished blocks.
            for (int i = 0; i < before.Lines.Count; i++)
            {
                var oldNode = before.Lines[i];
                var newNode = after.Lines[i];
                if (oldNode.Kind != newNode.Kind || oldNode.EndLine != newNode.EndLine ||
                    oldNode.Children.Count != newNode.Children.Count || (!oldNode.HasUnclosedQuote && newNode.HasUnclosedQuote))
                    return new NodeEditResult(NodeEditStatus.InvalidReplacement);
            }
            return new NodeEditResult(NodeEditStatus.Ok, new TextEdit(expectedSpan, newContentText), updated);
        }
    }
}
