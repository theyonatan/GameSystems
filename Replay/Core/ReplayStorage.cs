using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace GameSystems.Replay
{
    public static class ReplayStorage
    {
        public static string DirectoryPath
        {
            get
            {
#if UNITY_EDITOR
                // Isolate disposable capture checks from the player's rolling history.
                string scratch = UnityEditor.SessionState.GetString("GameSystems.Replay.ScratchPath", "");
                if (!string.IsNullOrEmpty(scratch)) return scratch;
#endif
                return Path.Combine(Application.persistentDataPath, "Replays");
            }
        }
        internal static string AutomaticDirectory => Path.Combine(DirectoryPath, "Automatic");
        private static readonly object retentionLock = new();

        public static IReadOnlyList<ReplayEntry> List(string gameId)
        {
            var entries = new List<ReplayEntry>();
            lock (retentionLock)
            {
                ReadEntries(DirectoryPath, gameId, false, entries);
                ReadEntries(AutomaticDirectory, gameId, true, entries);
            }
            entries.Sort(NewestFirst);
            return entries;
        }

        private static int NewestFirst(ReplayEntry a, ReplayEntry b)
        {
            int time = string.CompareOrdinal(b.header.createdUtc, a.header.createdUtc);
            return time != 0 ? time : string.CompareOrdinal(b.path, a.path);
        }

        private static void ReadEntries(string directory, string gameId, bool automatic, List<ReplayEntry> entries)
        {
            if (!Directory.Exists(directory)) return;
            foreach (string path in Directory.EnumerateFiles(directory, "*.replay"))
            {
                try
                {
                    using var reader = new BinaryReader(File.OpenRead(path));
                    ReplayFormat.SeekFooter(reader);
                    var header = ReplayFormat.ReadHeader(reader);
                    if (header.gameId == gameId)
                        entries.Add(new ReplayEntry { path = path, header = header, automatic = automatic, tags = ReadTags(path) });
                }
                catch (Exception ex) when (ex is IOException || ex is ArgumentException ||
                    ex is InvalidDataException || ex is UnauthorizedAccessException)
                {
                    Debug.LogWarning($"Skipping unreadable replay '{Path.GetFileName(path)}': {ex.Message}");
                }
            }
        }

        [Serializable] private sealed class TagFile { public string[] tags; }

        private static string[] ReadTags(string path)
        {
            string sidecar = path + ".tags.json";
            if (!File.Exists(sidecar)) return Array.Empty<string>();
            var data = JsonUtility.FromJson<TagFile>(File.ReadAllText(sidecar));
            if (data?.tags == null) throw new InvalidDataException("Unreadable replay tags.");
            return data.tags;
        }

        private static string LibraryPath(string path)
        {
            string full = Path.GetFullPath(path);
            string parent = Path.GetDirectoryName(full);
            if ((!string.Equals(parent, Path.GetFullPath(DirectoryPath), StringComparison.Ordinal) &&
                 !string.Equals(parent, Path.GetFullPath(AutomaticDirectory), StringComparison.Ordinal)) ||
                !string.Equals(Path.GetExtension(full), ".replay", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Select a clip in the replay library.");
            return full;
        }

        public static void SetTags(string path, IEnumerable<string> values)
        {
            var names = values.Select(value => value?.Trim()).Where(value => !string.IsNullOrEmpty(value))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray();
            lock (retentionLock)
            {
                path = LibraryPath(path);
                if (!File.Exists(path)) throw new FileNotFoundException("This take is no longer available.", path);
                string sidecar = path + ".tags.json";
                if (names.Length == 0) { File.Delete(sidecar); return; }
                string temp = sidecar + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temp, JsonUtility.ToJson(new TagFile { tags = names }));
                    if (File.Exists(sidecar)) File.Replace(temp, sidecar, null);
                    else File.Move(temp, sidecar);
                }
                finally { File.Delete(temp); }
            }
        }

        public static void Delete(string path)
        {
            lock (retentionLock)
            {
                path = LibraryPath(path);
                File.Delete(path);
                File.Delete(path + ".cameras.json");
                File.Delete(path + ".tags.json");
            }
        }

        internal static void TrimAutomatic(string gameId, int keep)
        {
            lock (retentionLock)
            {
                var automatic = new List<ReplayEntry>();
                ReadEntries(AutomaticDirectory, gameId, true, automatic);
                automatic.RemoveAll(entry => entry.tags.Length > 0);
                automatic.Sort(NewestFirst);
                for (int i = keep; i < automatic.Count; i++)
                    Delete(automatic[i].path);
            }
        }
    }

    internal static class ReplayFormat
    {
        internal const int Magic = 0x50525347; // GSRP
        internal const int Version = 1;
        internal const int PrefixSize = sizeof(int) * 2 + sizeof(long);
        internal const int MaxActors = 100000;
        internal const int MaxBindings = 65536;
        internal const int MaxSamples = 4000000;
        const int MaxStringBytes = 32 * 1024 * 1024;

        internal static long SeekFooter(BinaryReader r)
        {
            if (r.ReadInt32() != Magic || r.ReadInt32() != Version)
                throw new InvalidDataException("Unsupported replay format.");
            long footer = r.ReadInt64();
            if (footer < PrefixSize || footer >= r.BaseStream.Length)
                throw new InvalidDataException("Missing replay index.");
            r.BaseStream.Position = footer;
            return footer;
        }

        internal static int ReadCount(BinaryReader r, int max)
        {
            int count = r.ReadInt32();
            if (count < 0 || count > max) throw new InvalidDataException("Invalid replay count.");
            return count;
        }

        internal static void WriteText(BinaryWriter w, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
            if (bytes.Length > MaxStringBytes) throw new InvalidDataException("Replay metadata is too large.");
            w.Write(bytes.Length);
            w.Write(bytes);
        }

        internal static string ReadText(BinaryReader r)
        {
            int length = ReadCount(r, MaxStringBytes);
            if (length > r.BaseStream.Length - r.BaseStream.Position) throw new EndOfStreamException();
            byte[] bytes = r.ReadBytes(length);
            if (bytes.Length != length) throw new EndOfStreamException();
            return Encoding.UTF8.GetString(bytes);
        }

        internal static ReplayHeader ReadHeader(BinaryReader r)
        {
            ReplayHeader header = JsonUtility.FromJson<ReplayHeader>(ReadText(r));
            if (header == null || string.IsNullOrEmpty(header.gameId) || !ValidTime(header.duration))
                throw new InvalidDataException("Invalid replay header.");
            return header;
        }

        internal static bool ValidTime(float t) => t >= 0 && !float.IsInfinity(t);

        internal static void WriteVector(BinaryWriter w, Vector3 v)
        {
            w.Write(v.x);
            w.Write(v.y);
            w.Write(v.z);
        }

        internal static Vector3 ReadVector(BinaryReader r) => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        internal static void WriteRotation(BinaryWriter w, Quaternion q)
        {
            w.Write(q.x);
            w.Write(q.y);
            w.Write(q.z);
            w.Write(q.w);
        }

        internal static Quaternion ReadRotation(BinaryReader r) =>
            new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        internal static void WritePose(BinaryWriter w, ReplayPose pose)
        {
            WriteVector(w, pose.position);
            WriteRotation(w, pose.rotation);
            WriteVector(w, pose.scale);
        }

        internal static ReplayPose ReadPose(BinaryReader r)
        {
            return new ReplayPose { position = ReadVector(r), rotation = ReadRotation(r), scale = ReadVector(r) };
        }

        // All frames refer to a fixed per-actor reference pose, so a seek requires just two samples.
        internal static void WriteRelativePose(BinaryWriter w, ReplayPose current, ReplayPose reference)
        {
            byte changed = 0;
            if (current.position != reference.position) changed |= 1;
            if (!current.rotation.Equals(reference.rotation)) changed |= 2;
            if (current.scale != reference.scale) changed |= 4;
            w.Write(changed);
            if ((changed & 1) != 0) WriteVector(w, current.position);
            if ((changed & 2) != 0) WriteRotation(w, current.rotation);
            if ((changed & 4) != 0) WriteVector(w, current.scale);
        }

        internal static ReplayPose ReadRelativePose(BinaryReader r, ReplayPose reference)
        {
            byte changed = r.ReadByte();
            if (changed > 7) throw new InvalidDataException("Invalid replay pose.");
            if ((changed & 1) != 0) reference.position = ReadVector(r);
            if ((changed & 2) != 0) reference.rotation = ReadRotation(r);
            if ((changed & 4) != 0) reference.scale = ReadVector(r);
            return reference;
        }
    }
}
