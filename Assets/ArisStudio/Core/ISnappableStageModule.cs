namespace ArisStudio.Core
{
    /// <summary>
    /// Implemented by stage, camera, UI, and transition controllers that support snapping
    /// in-flight procedural animations/tweens immediately to their target end state on click or fast-forward.
    /// </summary>
    public interface ISnappableStageModule
    {
        bool HasActiveTransition { get; }
        void SnapActiveTransitionsToEnd();
    }
}
