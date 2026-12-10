using System;

namespace Aris.Compiler
{
    public sealed class OfficialTransitionResult : IOfficialTransitionResult
    {
        public TransitionStatus Status { get; private set; }
        public TransitionPhase FailedPhase { get; private set; }
        public string FailedType { get; private set; }
        public string CoverType { get; private set; }
        public string RevealType { get; private set; }
        public float CoverSeconds { get; private set; }
        public float RevealSeconds { get; private set; }

        private OfficialTransitionResult() { }

        public static OfficialTransitionResult Failure(TransitionStatus status,
            TransitionPhase phase = TransitionPhase.None, string type = null) =>
            new OfficialTransitionResult { Status = status, FailedPhase = phase, FailedType = type };

        public static OfficialTransitionResult Resolve(IEngineCapabilities capabilities,
            string outType, string outResource, int outMilliseconds,
            string inType, string inResource, int inMilliseconds)
        {
            var error = ResolvePhase(capabilities, TransitionPhase.Out, outType, outResource, out var cover);
            if (error != null) return error;
            error = ResolvePhase(capabilities, TransitionPhase.In, inType, inResource, out var reveal);
            if (error != null) return error;
            return new OfficialTransitionResult
            {
                Status = TransitionStatus.Found, CoverType = cover, RevealType = reveal,
                CoverSeconds = outMilliseconds / 1000f, RevealSeconds = inMilliseconds / 1000f
            };
        }

        private static OfficialTransitionResult ResolvePhase(IEngineCapabilities capabilities,
            TransitionPhase phase, string type, string resource, out string effect)
        {
            effect = type;
            if (ScriptPreprocessorCore.IsOfficialTransitionId(type))
            {
                if (string.IsNullOrWhiteSpace(resource))
                    return Failure(TransitionStatus.MissingPhaseResource, phase, type);
                effect = resource.Substring(Math.Max(resource.LastIndexOf('/'), resource.LastIndexOf('\\')) + 1);
                if (effect.StartsWith("UI_FX_", StringComparison.OrdinalIgnoreCase))
                    effect = effect.Substring("UI_FX_".Length);
            }
            if (effect.StartsWith("bgoverlap", StringComparison.OrdinalIgnoreCase))
                return Failure(TransitionStatus.BackgroundOverlap, phase, effect);
            if (!capabilities.SupportsStagedTransition(effect))
                return Failure(TransitionStatus.UnsupportedType, phase, effect);
            return null;
        }
    }
}
