using System;
using System.Collections.Generic;

namespace ArisStudio
{
    [Flags]
    public enum ScenarioLineMarkers
    {
        None = 0,
        ExplicitInput = 1,
        AuthorBreak = 2,
        ContinueAfterTyping = 4
    }

    public readonly struct ScenarioLineInfo
    {
        public readonly int Start;
        public readonly int End;
        public readonly int SourceStart;
        public readonly int SourceEnd;
        public readonly float WaitSeconds;
        public readonly ScenarioLineMarkers Markers;
        public readonly ScenarioAdvanceOwner Owner;
        public readonly int LastVideoRelease;
        // Start and End - 1 are the compiled cover and reveal instructions when set.
        public readonly ScenarioTransitionTiming? Transition;

        public ScenarioLineInfo(int start, int end, int sourceStart, int sourceEnd, float waitSeconds = 0f,
            ScenarioLineMarkers markers = ScenarioLineMarkers.None)
            : this(start, end, sourceStart, sourceEnd, waitSeconds, markers, ScenarioAdvanceOwner.Immediate, -1)
        {
        }

        public ScenarioLineInfo(int start, int end, int sourceStart, int sourceEnd, float waitSeconds,
            ScenarioLineMarkers markers, ScenarioAdvanceOwner owner, int lastVideoRelease,
            ScenarioTransitionTiming? transition = null)
        {
            Start = start;
            End = end;
            SourceStart = sourceStart;
            SourceEnd = sourceEnd;
            WaitSeconds = waitSeconds;
            Markers = markers;
            Owner = waitSeconds > 0f && owner < ScenarioAdvanceOwner.Wait ? ScenarioAdvanceOwner.Wait : owner;
            LastVideoRelease = lastVideoRelease;
            Transition = transition;
        }
    }

    public readonly struct ScenarioTransitionTiming
    {
        public readonly string CoverType;
        public readonly string RevealType;
        public readonly float CoverSeconds;
        public readonly float RevealSeconds;

        internal ScenarioTransitionTiming(string coverType, string revealType, float coverSeconds, float revealSeconds)
        {
            CoverType = coverType;
            RevealType = revealType;
            CoverSeconds = coverSeconds;
            RevealSeconds = revealSeconds;
        }
    }

    public sealed class PreprocessedScript
    {
        public List<string> ImplicitPreloadCommands = new List<string>();
        public string[] ExpandedLines = Array.Empty<string>();
        public ScenarioLineInfo[] ScenarioLines = Array.Empty<ScenarioLineInfo>();
        public int[] ExpandedToSourceLine = Array.Empty<int>();
        public List<string> Diagnostics = new List<string>();
    }

    public readonly struct ScriptPreprocessDiagnostic
    {
        public readonly int SourceLine;
        public readonly string Severity;
        public readonly string Message;
        public readonly string Code;
        public readonly string Key;

        internal ScriptPreprocessDiagnostic(int sourceLine, string severity, string code, string message, string key)
        {
            SourceLine = sourceLine;
            Severity = severity;
            Message = message;
            Code = code;
            Key = key;
        }

        public override string ToString()
        {
            var prefix = SourceLine > 0 ? "[Script L" + SourceLine + "] " : "[Script] ";
            return prefix + Severity + ": " + Message;
        }
    }

    public sealed class ScriptPreprocessResult
    {
        public readonly List<string> ImplicitPreloadCommands = new List<string>();
        public readonly List<string> ExpandedLines = new List<string>();
        public readonly List<ScenarioLineInfo> ScenarioLines = new List<ScenarioLineInfo>();
        public readonly List<int> ExpandedToSourceLine = new List<int>();
        private readonly List<ScriptPreprocessDiagnostic> diagnosticDetails = new List<ScriptPreprocessDiagnostic>();
        public IReadOnlyList<ScriptPreprocessDiagnostic> DiagnosticDetails { get; }

        public ScriptPreprocessResult()
        {
            DiagnosticDetails = diagnosticDetails.AsReadOnly();
        }

        internal void AddDiagnostic(ScriptPreprocessDiagnostic diagnostic)
        {
            diagnosticDetails.Add(diagnostic);
            Diagnostics.Add(diagnostic.ToString());
        }

        public readonly List<string> Diagnostics = new List<string>();
    }
}
