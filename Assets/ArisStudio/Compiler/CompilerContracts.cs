using System.Collections.Generic;
using System.Globalization;

namespace Aris.Compiler
{
    public enum AssetKind { Sprite, Background, Cover, Bgm, Effect, Voice, Ambience, L2d, SpineBackground, Video }

    public enum AssetFolder { Spr, Background, Cover, Bgm, SoundEffect, Voice, L2d, Video, Ambience }

    public enum TransitionStatus
    {
        Found, TableUnavailable, UnknownId, MissingPhaseResource, BackgroundOverlap, UnsupportedType
    }

    public enum TransitionPhase { None, Out, In }

    public interface IOfficialTransitionResult
    {
        TransitionStatus Status { get; }
        TransitionPhase FailedPhase { get; }
        string FailedType { get; }
        string CoverType { get; }
        string RevealType { get; }
        float CoverSeconds { get; }
        float RevealSeconds { get; }
    }

    public readonly struct OfficialBgmRow
    {
        public readonly int Id;
        public readonly string Path;
        public readonly float Volume, LoopStartTime, LoopEndTime, LoopTranstionTime, LoopOffsetTime;

        public OfficialBgmRow(int id, string path, float volume, float start, float end,
            float transitionTime, float offset)
        {
            Id = id;
            Path = path;
            Volume = volume;
            LoopStartTime = start;
            LoopEndTime = end;
            LoopTranstionTime = transitionTime;
            LoopOffsetTime = offset;
        }
    }

    public static class OfficialBgmKey
    {
        public const string Prefix = "@official-bgm:";

        public static string Format(int id) => Prefix + id.ToString(CultureInfo.InvariantCulture);
    }

    public interface IEngineCapabilities
    {
        string ProfileId { get; }
        bool SupportsStagedTransition(string type);
        IOfficialTransitionResult LookupOfficialTransition(string idToken);
    }

    public interface IAssetCatalog
    {
        string SnapshotId { get; }
        bool TryGetOfficialBgm(int id, out OfficialBgmRow row);
        IReadOnlyList<string> GetRelativeFiles(AssetFolder folder);
    }

    public interface IAssetResolver
    {
        bool TryResolveSprite(string candidate, bool trySprSuffixFirst, out string assetName);
        string ResolveFile(AssetKind kind, string requestedName, out bool exists);
    }
}
