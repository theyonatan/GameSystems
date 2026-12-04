namespace GameSystems.Replay
{
    // Visuals can be sampled at any time, including while paused or seeking backward.
    public interface IReplayViewerVisuals
    {
        void SampleVisuals(float seconds);
    }

    public interface IReplayViewerAudioSeek
    {
        // Restore audible tails when playback starts inside a sound.
        void BeginAudioAt(float seconds);
    }

    /// Optional presentation of timed one-shots. Seeking and pausing silence active effects.
    public interface IReplayViewerEffects
    {
        void Advance(float from, float to);
        void ResetEffects();
    }
}
