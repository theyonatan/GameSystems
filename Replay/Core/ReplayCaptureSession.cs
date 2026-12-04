using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameSystems.Replay
{
    /// <summary>One take, sampled from the game's visual state on its rendering clock.</summary>
    public sealed class ReplayCaptureSession : IDisposable
    {
        private readonly Action<List<ReplayActorSource>> collect;
        private readonly List<ReplayActorSource> actors = new List<ReplayActorSource>();
        private readonly ReplayWriter writer;
        private readonly double started;
        private readonly double interval;
        private double nextSample;
        private double lastSample;
        private double lastElapsed;

        public float Elapsed => (float)ReadClock();
        public ReplayWriter Writer => writer;

        public ReplayCaptureSession(string gameId, string sceneId, string worldData,
            Action<List<ReplayActorSource>> collect, int samplesPerSecond = 30, int automaticHistory = 0)
        {
            if (samplesPerSecond < 1) throw new ArgumentOutOfRangeException(nameof(samplesPerSecond));
            this.collect = collect ?? throw new ArgumentNullException(nameof(collect));
            interval = 1d / samplesPerSecond;
            started = Time.unscaledTimeAsDouble;
            writer = new ReplayWriter(gameId, sceneId, worldData, automaticHistory);
            try
            {
                Sample(0);
                nextSample = interval;
            }
            catch
            {
                writer.Dispose();
                throw;
            }
        }

        public void Tick()
        {
            double elapsed = ReadClock();
            if (elapsed < nextSample) return;
            Sample(elapsed);
            // Stay on the original cadence. A slow frame supplies one real pose.
            nextSample = (Math.Floor(elapsed / interval) + 1) * interval;
        }

        private void Sample(double time)
        {
            actors.Clear();
            collect(actors);
            writer.Sample((float)time, actors);
            lastSample = time;
        }

        private double ReadClock()
        {
            // Unity can reset its frame clock before OnDisable when exiting Editor Play Mode.
            lastElapsed = Math.Max(lastElapsed, Time.unscaledTimeAsDouble - started);
            return lastElapsed;
        }

        public string Finish(bool captureFinalFrame = true)
        {
            double elapsed = ReadClock();
            if (captureFinalFrame && (float)elapsed > (float)lastSample)
                Sample(elapsed);
            return writer.Complete((float)elapsed);
        }

        public void Dispose() => writer.Dispose();
    }
}
