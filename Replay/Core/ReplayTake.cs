using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace GameSystems.Replay
{
    // A loaded take keeps only the two samples around the playhead decoded.
    public sealed class ReplayTake : IDisposable
    {
        sealed class ActorFrame
        {
            public int index = -1;
            public ReplayPose root;
            public readonly ReplayPose[] nodes;
            public readonly byte[] visibility;

            public ActorFrame(ReplayActorDefinition actor)
            {
                nodes = new ReplayPose[actor.nodePaths.Length];
                visibility = new byte[(actor.rendererPaths.Length + 7) / 8];
            }
        }

        sealed class Frame
        {
            public int index = -1;
            public readonly ActorFrame[] actors;
            public Frame(int count) { actors = new ActorFrame[count]; }
        }

        public ReplayHeader Header { get; }
        public IReadOnlyList<ReplayActorDefinition> Actors => actors;
        public IReadOnlyList<ReplayEvent> Events { get; }
        readonly ReplayActorDefinition[] actors;
        readonly ReplayPose[][] references;
        readonly float[] times;
        readonly long[] offsets;
        readonly long footer;
        readonly BinaryReader reader;
        Frame left, right;

        // Edit snapshots follow the immutable frame index. The final marker commits a snapshot.
        // A truncated last write leaves both the footage and the preceding edits readable.
        const int EditMagic = 0x31544445, EditCommit = 0x444E4545;
        const int MaxEditBytes = 8 * 1024 * 1024;
        long committedEnd;
        public string EditData { get; private set; }

        public static ReplayTake Load(string path)
        {
            var reader = new BinaryReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            try { return new ReplayTake(reader); }
            catch { reader.Dispose(); throw; }
        }

        ReplayTake(BinaryReader reader)
        {
            this.reader = reader;
            footer = ReplayFormat.SeekFooter(reader);
            Header = ReplayFormat.ReadHeader(reader);
            int count = ReplayFormat.ReadCount(reader, ReplayFormat.MaxActors);
            actors = new ReplayActorDefinition[count];
            references = new ReplayPose[count][];
            var keys = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                var actor = JsonUtility.FromJson<ReplayActorDefinition>(ReplayFormat.ReadText(reader));
                if (actor == null || string.IsNullOrEmpty(actor.key) || string.IsNullOrEmpty(actor.kind) ||
                    !keys.Add(actor.key) || actor.nodePaths == null || actor.rendererPaths == null ||
                    actor.nodePaths.Length > ReplayFormat.MaxBindings || actor.rendererPaths.Length > ReplayFormat.MaxBindings)
                    throw new InvalidDataException("Invalid actor definition.");
                actors[i] = actor;
                var poses = new ReplayPose[actor.nodePaths.Length];
                for (int n = 0; n < poses.Length; n++) poses[n] = ReplayFormat.ReadPose(reader);
                references[i] = poses;
            }

            int samples = ReplayFormat.ReadCount(reader, ReplayFormat.MaxSamples);
            if (samples == 0 || samples > (reader.BaseStream.Length - reader.BaseStream.Position) / 12)
                throw new InvalidDataException("Missing replay samples.");
            times = new float[samples];
            offsets = new long[samples];
            for (int i = 0; i < samples; i++)
            {
                float time = reader.ReadSingle();
                long offset = reader.ReadInt64();
                bool ascending = i == 0 ? time == 0 && offset == ReplayFormat.PrefixSize :
                    time > times[i - 1] && offset > offsets[i - 1];
                if (!ascending || offset >= footer || time > Header.duration)
                    throw new InvalidDataException("Invalid replay sample index.");
                times[i] = time;
                offsets[i] = offset;
            }
            int eventCount = ReplayFormat.ReadCount(reader, ReplayFormat.MaxSamples);
            if (eventCount > (reader.BaseStream.Length - reader.BaseStream.Position) / 12)
                throw new InvalidDataException("Invalid replay event count.");
            var events = new List<ReplayEvent>(eventCount);
            for (int i = 0; i < eventCount; i++)
            {
                var cue = new ReplayEvent {time = reader.ReadSingle(), key = ReplayFormat.ReadText(reader),
                    payload = ReplayFormat.ReadText(reader)};
                if (!ReplayFormat.ValidTime(cue.time)) throw new InvalidDataException("Invalid event time.");
                events.Add(cue);
            }
            committedEnd = FindLastEdit(reader, out long dataOffset, out int dataSize);
            if (dataOffset >= 0)
            {
                reader.BaseStream.Position = dataOffset;
                EditData = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(dataSize));
            }
            // Sampling and cue callbacks can come from different phases of a frame.
            // Preserve callback order at equal timestamps.
            Events = events.OrderBy(e => e.time).ToArray();
            left = new Frame(count);
            right = new Frame(count);
        }

        static long FindLastEdit(BinaryReader source, out long offset, out int length)
        {
            var stream = source.BaseStream;
            long end = stream.Position;
            offset = -1;
            length = 0;
            while (stream.Length - stream.Position >= 12 && source.ReadInt32() == EditMagic)
            {
                int size = source.ReadInt32();
                if (size < 0 || size > MaxEditBytes || size + 4L > stream.Length - stream.Position) break;
                long start = stream.Position;
                stream.Position += size;
                if (source.ReadInt32() != EditCommit) break;
                offset = start;
                length = size;
                end = stream.Position;
            }
            return end;
        }

        public void SaveEditData(string json)
        {
            var data = System.Text.Encoding.UTF8.GetBytes(json);
            if (data.Length > MaxEditBytes) throw new IOException("This recording has too many edits.");
            var path = ((FileStream)reader.BaseStream).Name;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            stream.Position = committedEnd;
            if (stream.Length != committedEnd)
            {
                using var tail = new BinaryReader(stream, System.Text.Encoding.UTF8, true);
                if (stream.Length < committedEnd || FindLastEdit(tail, out _, out _) != committedEnd)
                    throw new IOException("The clip was edited elsewhere. Reopen it to continue editing.");
                stream.SetLength(committedEnd);
                stream.Position = committedEnd;
            }
            using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true);
            writer.Write(EditMagic);
            writer.Write(data.Length);
            writer.Write(data);
            writer.Write(EditCommit);
            stream.Flush(true);
            committedEnd = stream.Position;
            EditData = json;
        }

        public void Apply(float seconds, IReadOnlyDictionary<string, ReplayActorTarget> targets)
        {
            if (targets == null) throw new ArgumentNullException(nameof(targets));
            if (float.IsNaN(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
            float t = Mathf.Clamp(seconds, 0, Header.duration);
            int index = Array.BinarySearch(times, t);
            if (index < 0) index = ~index - 1;
            int next = Math.Min(index + 1, times.Length - 1);
            if (right.index == index) (left, right) = (right, left);
            ReadFrame(left, index);
            ReadFrame(right, next);
            float blend = index == next ? 0 : (t - times[index]) / (times[next] - times[index]);
            for (int id = 0; id < actors.Length; id++)
            {
                if (!targets.TryGetValue(actors[id].key, out var target) || target == null || !target.root) continue;
                var a = left.actors[id];
                bool present = a != null && a.index == index;
                if (target.root.gameObject.activeSelf != present) target.root.gameObject.SetActive(present);
                if (!present) continue;
                var b = right.actors[id];
                if (b == null || b.index != next) b = a;
                var pose = ReplayPose.Blend(a.root, b.root, blend);
                target.root.SetPositionAndRotation(pose.position, pose.rotation);
                // Playback visual roots should be unparented or have a unit-scale parent.
                target.root.localScale = pose.scale;
                ApplyNodes(target, a, b, blend);
                for (int n = 0; n < Math.Min(actors[id].rendererPaths.Length, target.renderers.Length); n++)
                {
                    var renderer = target.renderers[n];
                    if (!renderer) continue;
                    bool enabled = (a.visibility[n >> 3] & (1 << (n & 7))) != 0;
                    if (renderer.enabled != enabled) renderer.enabled = enabled;
                }
            }
        }

        static void ApplyNodes(ReplayActorTarget target, ActorFrame a, ActorFrame b, float t)
        {
            int count = Math.Min(target.nodes.Length, a.nodes.Length);
            for (int n = 0; n < count; n++)
            {
                Transform node = target.nodes[n];
                if (!node || node == target.root) continue;
                var pose = ReplayPose.Blend(a.nodes[n], b.nodes[n], t);
                node.SetLocalPositionAndRotation(pose.position, pose.rotation);
                node.localScale = pose.scale;
            }
        }

        void ReadFrame(Frame frame, int index)
        {
            if (frame.index == index) return;
            reader.BaseStream.Position = offsets[index];
            int count = ReplayFormat.ReadCount(reader, actors.Length);
            // Clear presence markers; a rewind can visit a previously decoded index again.
            foreach (var actor in frame.actors)
                if (actor != null) actor.index = -1;
            for (int i = 0; i < count; i++)
            {
                int id = reader.ReadInt32();
                if ((uint)id >= actors.Length) throw new InvalidDataException("Unknown replay actor.");
                var actor = frame.actors[id] ??= new ActorFrame(actors[id]);
                if (actor.index == index) throw new InvalidDataException("Duplicate actor sample.");
                actor.index = index;
                actor.root = ReplayFormat.ReadPose(reader);
                for (int n = 0; n < actor.nodes.Length; n++)
                    actor.nodes[n] = ReplayFormat.ReadRelativePose(reader, references[id][n]);
                for (int n = 0; n < actor.visibility.Length; n++) actor.visibility[n] = reader.ReadByte();
            }
            long end = index + 1 == offsets.Length ? footer : offsets[index + 1];
            if (reader.BaseStream.Position != end) throw new InvalidDataException("Invalid replay sample length.");
            frame.index = index;
        }

        public void Dispose() => reader.Dispose();
    }
}
