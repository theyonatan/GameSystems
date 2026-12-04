using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace GameSystems.Replay
{
    public sealed class ReplayWriter : IDisposable
    {
        sealed class Actor
        {
            public ReplayActorDefinition definition;
            public ReplayPose[] reference;
        }

        readonly ReplayHeader header;
        readonly string path;
        readonly string partial;
        readonly int automaticHistory;
        readonly Dictionary<string, int> ids = new(StringComparer.Ordinal);
        readonly List<Actor> actors = new();
        readonly HashSet<int> seen = new();
        readonly List<(float time, long offset)> samples = new();
        readonly List<ReplayEvent> events = new();
        BinaryWriter writer;

        public ReplayWriter(string gameId, string sceneId, string worldData, int automaticHistory = 0)
        {
            if (string.IsNullOrEmpty(gameId)) throw new ArgumentException("A game ID is required.", nameof(gameId));
            if (automaticHistory < 0) throw new ArgumentOutOfRangeException(nameof(automaticHistory));
            this.automaticHistory = automaticHistory;
            DateTime utc = DateTime.UtcNow;
            header = new ReplayHeader
            {
                gameId = gameId, sceneId = sceneId, worldData = worldData,
                createdUtc = utc.ToString("O", CultureInfo.InvariantCulture)
            };
            string directory = automaticHistory > 0 ? ReplayStorage.AutomaticDirectory : ReplayStorage.DirectoryPath;
            Directory.CreateDirectory(directory);
            path = Path.Combine(directory, $"{utc:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.replay");
            partial = path + ".partial";
            writer = new BinaryWriter(new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536));
            try
            {
                writer.Write(ReplayFormat.Magic);
                writer.Write(ReplayFormat.Version);
                writer.Write(0L);
            }
            catch { Dispose(); throw; }
        }

        public void Event(float seconds, string key, string payload)
        {
            if (writer == null) throw new ObjectDisposedException(nameof(ReplayWriter));
            if (!ReplayFormat.ValidTime(seconds) || string.IsNullOrEmpty(key))
                throw new ArgumentException("A replay event needs a valid timestamp and key.");
            if (events.Count >= ReplayFormat.MaxSamples) throw new InvalidOperationException("Recording cue capacity exceeded.");
            events.Add(new ReplayEvent { time = seconds, key = key, payload = payload });
        }

        public void Sample(float seconds, IReadOnlyList<ReplayActorSource> sources)
        {
            if (writer == null) throw new ObjectDisposedException(nameof(ReplayWriter));
            if (!ReplayFormat.ValidTime(seconds) || (samples.Count == 0 && seconds != 0) ||
                (samples.Count > 0 && seconds < samples[samples.Count - 1].time))
                throw new ArgumentOutOfRangeException(nameof(seconds), "Samples must start at zero and advance monotonically.");
            if (samples.Count > 0 && seconds == samples[samples.Count - 1].time) return;
            if (samples.Count == ReplayFormat.MaxSamples) throw new InvalidOperationException("Recording capacity exceeded.");

            try
            {
                // The count is the number of actors present in this particular sample.
                int count = 0;
                for (int i = 0; i < sources.Count; i++)
                    if (IsPresent(sources[i])) count++;
                samples.Add((seconds, writer.BaseStream.Position));
                writer.Write(count);
                seen.Clear();
                for (int i = 0; i < sources.Count; i++)
                {
                    var source = sources[i];
                    if (!IsPresent(source)) continue;
                    if (!ids.TryGetValue(source.key, out int id)) id = Register(source);
                    if (!seen.Add(id)) throw new InvalidOperationException($"Duplicate replay actor '{source.key}'.");
                    WriteActor(id, source);
                }
            }
            catch { Dispose(); throw; }
        }

        static bool IsPresent(ReplayActorSource source) =>
            source != null && source.root && source.root.gameObject.activeInHierarchy;

        int Register(ReplayActorSource source)
        {
            if (string.IsNullOrEmpty(source.key) || string.IsNullOrEmpty(source.kind))
                throw new ArgumentException("Replay actor key and kind are required.");
            if (actors.Count == ReplayFormat.MaxActors || source.nodes.Length > ReplayFormat.MaxBindings ||
                source.renderers.Length > ReplayFormat.MaxBindings)
                throw new InvalidOperationException("Replay actor capacity exceeded.");
            var def = new ReplayActorDefinition
            {
                key = source.key, kind = source.kind, appearance = source.appearance,
                nodePaths = new string[source.nodes.Length], rendererPaths = new string[source.renderers.Length]
            };
            var actor = new Actor { definition = def, reference = new ReplayPose[source.nodes.Length] };
            for (int i = 0; i < source.nodes.Length; i++)
            {
                var node = source.nodes[i];
                def.nodePaths[i] = RelativePath(source.root, node);
                actor.reference[i] = node ? ReplayPose.Local(node) :
                    new ReplayPose { rotation = Quaternion.identity, scale = Vector3.one };
            }
            for (int i = 0; i < source.renderers.Length; i++)
            {
                var renderer = source.renderers[i];
                def.rendererPaths[i] = RelativePath(source.root, renderer ? renderer.transform : null);
            }
            int id = actors.Count;
            actors.Add(actor);
            ids.Add(source.key, id);
            return id;
        }

        static string RelativePath(Transform root, Transform node)
        {
            if (!node) return null;
            var parts = new Stack<int>();
            while (node && node != root)
            {
                parts.Push(node.GetSiblingIndex());
                node = node.parent;
            }
            return node ? string.Join("/", parts) : null;
        }

        void WriteActor(int id, ReplayActorSource source)
        {
            Actor actor = actors[id];
            if (source.nodes.Length != actor.reference.Length || source.renderers.Length != actor.definition.rendererPaths.Length)
                throw new InvalidOperationException($"The rig for '{source.key}' changed. Register a new actor lifetime.");
            writer.Write(id);
            ReplayFormat.WritePose(writer, ReplayPose.World(source.root));
            for (int i = 0; i < source.nodes.Length; i++)
            {
                var node = source.nodes[i];
                ReplayPose pose = node ? ReplayPose.Local(node) : actor.reference[i];
                ReplayFormat.WriteRelativePose(writer, pose, actor.reference[i]);
            }
            for (int first = 0; first < source.renderers.Length; first += 8)
            {
                byte bits = 0;
                for (int i = first; i < Math.Min(first + 8, source.renderers.Length); i++)
                {
                    var renderer = source.renderers[i];
                    if (renderer && renderer.enabled && renderer.gameObject.activeInHierarchy && !renderer.forceRenderingOff)
                        bits |= (byte)(1 << (i - first));
                }
                writer.Write(bits);
            }
        }

        public string Complete(float seconds)
        {
            if (writer == null) throw new ObjectDisposedException(nameof(ReplayWriter));
            if (samples.Count == 0 || !ReplayFormat.ValidTime(seconds) || seconds < samples[samples.Count - 1].time)
                throw new ArgumentException("Recording duration must include all samples.", nameof(seconds));
            try
            {
                long footer = writer.BaseStream.Position;
                header.duration = seconds;
                ReplayFormat.WriteText(writer, JsonUtility.ToJson(header));
                writer.Write(actors.Count);
                foreach (var actor in actors)
                {
                    ReplayFormat.WriteText(writer, JsonUtility.ToJson(actor.definition));
                    foreach (var pose in actor.reference) ReplayFormat.WritePose(writer, pose);
                }
                writer.Write(samples.Count);
                foreach (var sample in samples)
                {
                    writer.Write(sample.time);
                    writer.Write(sample.offset);
                }
                writer.Write(events.Count);
                foreach (var cue in events)
                {
                    writer.Write(cue.time);
                    ReplayFormat.WriteText(writer, cue.key);
                    ReplayFormat.WriteText(writer, cue.payload);
                }
                writer.BaseStream.Position = sizeof(int) * 2;
                writer.Write(footer);
                writer.Dispose();
                writer = null;
                File.Move(partial, path);
                if (automaticHistory > 0)
                {
                    try { ReplayStorage.TrimAutomatic(header.gameId, automaticHistory); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        Debug.LogWarning("Saved automatic replay. Could not trim older runs: " + ex.Message);
                    }
                }
                return path;
            }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            writer?.Dispose();
            writer = null;
            if (File.Exists(partial)) File.Delete(partial);
        }
    }
}
