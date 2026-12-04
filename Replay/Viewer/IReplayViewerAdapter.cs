using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace GameSystems.Replay
{
    public interface IReplayCameraFocus
    {
        Transform PreferredFocus { get; }
    }

    public interface IReplayViewerAdapter
    {
        string GameId { get; }

        // Parent playback visuals to stageRoot. Throw to surface an incompatibility in the browser.
        IEnumerator Open(ReplayTake take, Transform stageRoot, IDictionary<string, ReplayActorTarget> targets);
        void Close();
    }
}
