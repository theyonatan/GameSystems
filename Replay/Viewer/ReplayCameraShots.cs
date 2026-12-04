using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace GameSystems.Replay
{
    [Serializable]
    internal sealed class ReplayCameraShots
    {
        [Serializable]
        internal struct Shot
        {
            public int slot;
            public Vector3 position;
            public Quaternion rotation;
            public float fieldOfView;
            public string lookAtKey;

            public static Shot Pose(int slot, Camera camera) => new Shot
            {
                slot = slot, position = camera.transform.position,
                rotation = camera.transform.rotation, fieldOfView = camera.fieldOfView
            };

            public void Apply(Camera camera)
            {
                camera.transform.SetPositionAndRotation(position, rotation);
                camera.fieldOfView = fieldOfView;
            }
        }

        [Serializable]
        public struct Cut { public float time; public int slot; }
        public List<Cut> cuts = new();
        public bool hasStart, hasEnd;
        public float startMark, endMark;

        public List<Shot> shots = new();
        public List<float> waypoints = new();
        public Shot freeCamera;
        public bool hasFreeCamera;

        public static ReplayCameraShots Load(ReplayTake take, string takePath)
        {
            string json = take.EditData;
            if (json == null)
            {
                string path = takePath + ".cameras.json";
                if (!File.Exists(path)) return new ReplayCameraShots();
                json = File.ReadAllText(path);
            }
            var saved = JsonUtility.FromJson<ReplayCameraShots>(json);
            if (saved?.shots == null) throw new InvalidDataException("Unable to read the saved cameras.");
            saved.waypoints ??= new List<float>();
            saved.waypoints.RemoveAll(t => !(t >= 0 && t <= take.Header.duration));
            saved.waypoints.Sort();
            // Original camera sidecars numbered shots by their order in the list.
            for (int i = 0; i < saved.shots.Count; i++)
            {
                var shot = saved.shots[i];
                if (shot.slot != 0) continue;
                shot.slot = i + 1;
                saved.shots[i] = shot;
            }
            saved.shots.Sort((a, b) => a.slot.CompareTo(b.slot));
            saved.cuts ??= new List<Cut>();
            saved.cuts.RemoveAll(c => saved.waypoints.BinarySearch(c.time) < 0 || (c.slot != 0 && saved.FindSlot(c.slot) < 0));
            saved.cuts.Sort((a, b) => a.time.CompareTo(b.time));
            saved.hasStart &= saved.waypoints.BinarySearch(saved.startMark) >= 0 && saved.startMark < take.Header.duration;
            saved.hasEnd &= saved.waypoints.BinarySearch(saved.endMark) >= 0 && saved.endMark > saved.Start;
            return saved;
        }

        public float Start => hasStart ? startMark : 0f;
        public float End(float duration) => hasEnd ? endMark : duration;

        public bool CanSetBoundary(float mark, float duration, bool start) =>
            waypoints.BinarySearch(mark) >= 0 && (start ? mark < End(duration) : mark > Start);

        public void ToggleBoundary(ReplayTake take, float mark, bool start)
        {
            if (!CanSetBoundary(mark, take.Header.duration, start)) return;
            var updated = Copy();
            if (start)
            {
                updated.hasStart = !hasStart || startMark != mark;
                updated.startMark = mark;
            }
            else
            {
                updated.hasEnd = !hasEnd || endMark != mark;
                updated.endMark = mark;
            }
            Commit(take, updated);
        }

        // The cut at the playhead wins, including when the trim starts partway through a shot.
        public int CutAtOrBefore(float time)
        {
            int lo = 0, hi = cuts.Count;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (cuts[mid].time <= time) lo = mid + 1;
                else hi = mid;
            }
            return lo - 1;
        }

        public Shot Resolve(float time, Shot fallback)
        {
            int cut = CutAtOrBefore(time);
            int slot = cut >= 0 ? cuts[cut].slot : 0;
            int shot = slot == 0 ? -1 : FindSlot(slot);
            return shot >= 0 ? shots[shot] : hasFreeCamera ? freeCamera : fallback;
        }

        public void AssignCut(ReplayTake take, float mark, int slot, Camera camera)
        {
            if (waypoints.BinarySearch(mark) < 0 || (slot != 0 && FindSlot(slot) < 0)) return;
            var updated = Copy();
            if (slot == 0)
            {
                updated.hasFreeCamera = true;
                updated.freeCamera = Shot.Pose(0, camera);
            }
            int index = CutAtOrBefore(mark);
            var cut = new Cut { time = mark, slot = slot };
            if (index >= 0 && cuts[index].time == mark) updated.cuts[index] = cut;
            else updated.cuts.Insert(index + 1, cut);
            Commit(take, updated);
        }

        public int FindSlot(int slot) => shots.FindIndex(s => s.slot == slot);

        public int FirstEmptySlot()
        {
            int slot = 1;
            foreach (var shot in shots)
            {
                if (shot.slot != slot) break;
                slot++;
            }
            return slot;
        }

        public void SavePose(ReplayTake take, int slot, Camera camera)
        {
            var pose = Shot.Pose(slot, camera);
            var updated = Copy();
            if (slot == 0)
            {
                updated.hasFreeCamera = true;
                updated.freeCamera = pose;
            }
            else
            {
                int index = FindSlot(slot);
                if (index >= 0)
                {
                    pose.lookAtKey = shots[index].lookAtKey;
                    updated.shots[index] = pose;
                }
                else
                {
                    updated.shots.Add(pose);
                    updated.shots.Sort((a, b) => a.slot.CompareTo(b.slot));
                }
            }
            Commit(take, updated);
        }

        public void SetLookAt(ReplayTake take, int index, string actorKey)
        {
            if (index < 0 || index >= shots.Count || shots[index].slot == 0) return;
            var updated = Copy();
            var shot = shots[index];
            shot.lookAtKey = actorKey;
            updated.shots[index] = shot;
            Commit(take, updated);
        }

        public void ToggleWaypoint(ReplayTake take, float time, bool allowRemoval)
        {
            int index = waypoints.BinarySearch(time);
            if (index >= 0 && !allowRemoval) return;
            var updated = Copy();
            if (index < 0)
            {
                updated.waypoints.Insert(~index, time);
            }
            else
            {
                updated.waypoints.RemoveAt(index);
                updated.cuts.RemoveAll(cut => cut.time == time);
                if (updated.startMark == time) updated.hasStart = false;
                if (updated.endMark == time) updated.hasEnd = false;
            }
            Commit(take, updated);
        }

        public float Adjacent(float time, bool forward, float start, float end)
        {
            int first = waypoints.BinarySearch(start);
            if (first < 0) first = ~first;
            int last = waypoints.BinarySearch(end);
            if (last < 0) last = ~last - 1;
            if (first > last) return time;

            int index = waypoints.BinarySearch(time);
            if (index < 0) index = forward ? ~index : ~index - 1;
            else index += forward ? 1 : -1;
            if (index > last) index = first;
            if (index < first) index = last;
            return waypoints[index];
        }

        public float Snap(float time, float tolerance)
        {
            int i = waypoints.BinarySearch(time);
            if (i >= 0) return time;
            i = ~i;
            float nearest = i < waypoints.Count ? waypoints[i] : float.PositiveInfinity;
            if (i > 0 && time - waypoints[i - 1] <= nearest - time) nearest = waypoints[i - 1];
            return Mathf.Abs(nearest - time) <= tolerance ? nearest : time;
        }

        ReplayCameraShots Copy() => new ReplayCameraShots
        {
            shots = new List<Shot>(shots), waypoints = new List<float>(waypoints),
            hasFreeCamera = hasFreeCamera, freeCamera = freeCamera, cuts = new List<Cut>(cuts),
            hasStart = hasStart, hasEnd = hasEnd, startMark = startMark, endMark = endMark
        };

        void Commit(ReplayTake take, ReplayCameraShots updated)
        {
            take.SaveEditData(JsonUtility.ToJson(updated));
            shots = updated.shots;
            waypoints = updated.waypoints;
            hasFreeCamera = updated.hasFreeCamera;
            freeCamera = updated.freeCamera;
            cuts = updated.cuts;
            hasStart = updated.hasStart;
            hasEnd = updated.hasEnd;
            startMark = updated.startMark;
            endMark = updated.endMark;
        }
    }
}
