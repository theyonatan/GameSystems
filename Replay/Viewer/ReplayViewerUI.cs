using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;

namespace GameSystems.Replay
{
    public sealed partial class ReplayViewer
    {
        enum Collection { All, Manual, Automatic, Tag }
        enum Dialog { None, Tags, Delete }
        static readonly StringComparer TagComparer = StringComparer.OrdinalIgnoreCase;
        static readonly Color Back = new Color32(15, 23, 33, 255), Panel = new Color32(25, 37, 51, 255),
            Row = new Color32(34, 48, 65, 255), Hover = new Color32(51, 69, 88, 255),
            Line = new Color32(64, 82, 99, 255), Gold = new Color32(255, 204, 123, 255),
            Ink = new Color32(242, 246, 250, 255), Soft = new Color32(179, 197, 211, 255),
            Mint = new Color32(142, 222, 197, 255), Red = new Color32(255, 161, 150, 255);
        readonly SortedDictionary<string, int> tagCounts = new(TagComparer);
        readonly List<ReplayEntry> visible = new();
        Collection collection;
        Dialog dialog;
        string filterTag, editTags = "";
        ReplayEntry selected;
        int autoCount;
        Vector2 tagScroll, suggestionScroll;
        GUIStyle label, field;

        void RefreshFilters()
        {
            tagCounts.Clear();
            autoCount = 0;
            foreach (var entry in entries)
            {
                if (entry.automatic) autoCount++;
                foreach (var tag in entry.tags)
                {
                    tagCounts.TryGetValue(tag, out int count);
                    tagCounts[tag] = count + 1;
                }
            }
            if (collection == Collection.Tag && !tagCounts.ContainsKey(filterTag)) collection = Collection.All;
            Filter();
        }

        void Filter()
        {
            visible.Clear();
            foreach (var e in entries)
            {
                if (collection == Collection.Manual && e.automatic || collection == Collection.Automatic && !e.automatic ||
                    collection == Collection.Tag && !e.tags.Contains(filterTag, TagComparer)) continue;
                visible.Add(e);
            }
            string path = selected?.path;
            selected = visible.Find(e => e.path == path) ?? visible.FirstOrDefault();
        }

        static void Fill(Rect r, Color color, float radius = 0)
        {
            if (Event.current.type == EventType.Repaint && r.width > 0 && r.height > 0)
                GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0, color, 0, radius);
        }

        void Text(Rect r, string value, int size, Color color, bool bold = false, TextAnchor align = TextAnchor.MiddleLeft)
        {
            label ??= new GUIStyle { font = GUI.skin.font, clipping = TextClipping.Clip };
            label.fontSize = size;
            label.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            label.alignment = align;
            label.normal.textColor = color;
            GUI.Label(r, value, label);
        }

        bool Button(Rect r, string title, bool primary = false, bool danger = false)
        {
            bool over = r.Contains(Event.current.mousePosition) && GUI.enabled;
            var fill = primary ? (danger ? Red : Gold) : Row;
            if (over) fill = primary ? Color.Lerp(fill, Color.white, .18f) : Hover;
            Fill(r, GUI.enabled ? fill : Color.Lerp(fill, Panel, .65f), 6);
            Text(r, title, 14, GUI.enabled ? (primary ? Back : danger ? Red : Ink) : Soft * .65f, true, TextAnchor.MiddleCenter);
            return GUI.Button(r, GUIContent.none, GUIStyle.none);
        }

        void DrawBrowser(float width, float height)
        {
            Fill(new Rect(0, 0, width, height), Back);
            float w = Mathf.Min(width - 56, 1040), h = Mathf.Min(height - 48, 660);
            var frame = new Rect((width - w) / 2, (height - h) / 2, w, h);
            GUI.BeginGroup(frame);
            bool editable = !loading && dialog == Dialog.None;
            GUI.enabled = editable;
            Text(new Rect(0, 0, w - 240, 46), "Replay library", 34, Ink, true);
            if (Button(new Rect(w - 208, 5, 88, 36), "Refresh")) RefreshList();
            if (ReturnToMenu != null && Button(new Rect(w - 110, 5, 110, 36), "Main menu")) ReturnToMenu();
            Fill(new Rect(0, 59, w, 1), Line);
            float side = Mathf.Clamp(w * .23f, 162, 210), x = side + 24, content = w - x;
            Fill(new Rect(0, 77, side, h - 77), Panel, 10);
            Text(new Rect(16, 88, side - 32, 29), "COLLECTIONS", 11, Soft, true);
            DrawFilter(new Rect(8, 125, side - 16, 35), Collection.All, "All recordings", entries.Count);
            DrawFilter(new Rect(8, 164, side - 16, 35), Collection.Manual, "Manual", entries.Count - autoCount);
            DrawFilter(new Rect(8, 203, side - 16, 35), Collection.Automatic, "Automatic", autoCount);
            Fill(new Rect(16, 252, side - 32, 1), Line);
            Text(new Rect(16, 262, side - 32, 27), "TAGS", 11, Soft, true);
            var tagArea = new Rect(8, 295, side - 16, h - 311);
            tagScroll = GUI.BeginScrollView(tagArea, tagScroll, new Rect(0, 0, tagArea.width - 16, tagCounts.Count * 36));
            int tagIndex = 0;
            foreach (var pair in tagCounts)
                DrawFilter(new Rect(0, tagIndex++ * 36, tagArea.width - 16, 33), Collection.Tag, pair.Key, pair.Value);
            if (tagCounts.Count == 0) Text(new Rect(8, 0, side - 42, 26), "No tags yet", 13, Soft);
            GUI.EndScrollView();

            string title = collection switch { Collection.Manual => "Manual clips", Collection.Automatic => "Automatic runs",
                Collection.Tag => filterTag, _ => "All recordings" };
            Text(new Rect(x, 77, content - 85, 40), title, 23, Ink, true);
            Text(new Rect(w - 85, 77, 85, 40), visible.Count + (visible.Count == 1 ? " clip" : " clips"), 14, Soft, false, TextAnchor.MiddleRight);
            float bottom = h - 64;
            var list = new Rect(x, 128, content, bottom - 135);
            bool scrolls = visible.Count * 71 > list.height;
            float itemWidth = content - (scrolls ? 18 : 0);
            browserScroll = GUI.BeginScrollView(list, browserScroll, new Rect(0, 0, itemWidth, visible.Count * 71));
            int first = Mathf.Max(0, (int)(browserScroll.y / 71));
            int last = Mathf.Min(visible.Count, Mathf.CeilToInt((browserScroll.y + list.height) / 71) + 1);
            for (int i = first; i < last; i++) DrawClip(new Rect(0, i * 71, itemWidth, 63), visible[i]);
            GUI.EndScrollView();
            if (loading || visible.Count == 0)
                Text(new Rect(x, 140, content, 44), loading ? "Opening replay…" : "No recordings in this collection.", 17, Soft);
            Fill(new Rect(x, bottom, content, 1), Line);
            if (selected != null)
            {
                if (Button(new Rect(x, h - 47, 128, 42), "Open replay", true)) OpenTake(selected.path);
                if (Button(new Rect(x + 138, h - 47, 102, 42), "Edit tags"))
                {
                    editTags = string.Join(", ", selected.tags);
                    suggestionScroll = Vector2.zero;
                    dialog = Dialog.Tags;
                }
                if (Button(new Rect(w - 90, h - 47, 90, 42), "Delete", danger: true)) dialog = Dialog.Delete;
            }
            GUI.enabled = true;
            GUI.EndGroup();
            if (dialog != Dialog.None && selected != null) DrawDialog(width, height);
            if (!string.IsNullOrEmpty(message)) Toast(width, height, message);
        }

        void DrawFilter(Rect r, Collection value, string name, int count)
        {
            bool on = collection == value && (value != Collection.Tag || TagComparer.Equals(filterTag, name));
            if (on || r.Contains(Event.current.mousePosition)) Fill(r, on ? Hover : Row, 6);
            Text(new Rect(r.x + 8, r.y, r.width - 44, r.height), name, 14, on ? Gold : Ink, on);
            Text(new Rect(r.xMax - 34, r.y, 26, r.height), count.ToString(), 12, Soft, false, TextAnchor.MiddleRight);
            if (!GUI.Button(r, GUIContent.none, GUIStyle.none)) return;
            collection = value;
            filterTag = value == Collection.Tag ? name : null;
            browserScroll = Vector2.zero;
            Filter();
        }

        void DrawClip(Rect r, ReplayEntry e)
        {
            bool on = e == selected;
            Fill(r, on ? Hover : r.Contains(Event.current.mousePosition) ? Row : Panel, 8);
            if (on) Fill(new Rect(r.x + 1, r.y + 13, 3, r.height - 26), Gold, 2);
            string mode = e.automatic ? e.tags.Length > 0 ? "AUTO · KEPT" : "AUTO" : "MANUAL";
            Text(new Rect(16, r.y + 8, 88, 18), mode, 11, e.automatic ? Mint : Gold, true);
            Text(new Rect(16, r.y + 27, 88, 24), FormatTime(e.header.duration), 16, Ink, true);
            Fill(new Rect(109, r.y + 12, 1, 39), Line);
            Text(new Rect(124, r.y + 5, r.width - 134, 28), e.header.sceneId, 18, Ink, true);
            string tags = e.tags.Length > 0 ? "    •    " + string.Join("  /  ", e.tags) : "";
            Text(new Rect(124, r.y + 30, r.width - 136, 22), LocalDate(e.header.createdUtc) + tags, 13, Soft);
            var input = Event.current;
            if (GUI.enabled && input.type == EventType.MouseDown && input.button == 0 && input.clickCount == 2 && r.Contains(input.mousePosition))
            {
                selected = e;
                input.Use();
                OpenTake(e.path);
            }
            if (GUI.Button(r, GUIContent.none, GUIStyle.none)) selected = e;
        }

        void DrawDialog(float w, float h)
        {
            bool tags = dialog == Dialog.Tags;
            Fill(new Rect(0, 0, w, h), new Color(0, 0, 0, .68f));
            float dh = tags ? 324 : 212;
            GUI.BeginGroup(new Rect((w - 460) / 2, (h - dh) / 2, 460, dh));
            Fill(new Rect(0, 0, 460, dh), Panel, 12);
            Text(new Rect(24, 16, 412, 39), tags ? "Edit clip tags" : "Delete this clip?", 24, Ink, true);
            Text(new Rect(24, 57, 412, 26), selected.header.sceneId + "    •    " + LocalDate(selected.header.createdUtc), 14, Soft);
            if (tags)
            {
                Text(new Rect(24, 91, 412, 23), "Tags (separate with commas)", 14, Ink, true);
                var r = new Rect(24, 121, 412, 38);
                Fill(r, Back, 5);
                field ??= new GUIStyle { font = GUI.skin.font, alignment = TextAnchor.MiddleLeft,
                    padding = new RectOffset(9, 9, 0, 0), fontSize = 15, clipping = TextClipping.Clip };
                field.normal.textColor = field.focused.textColor = field.hover.textColor = field.active.textColor = Ink;
                GUI.SetNextControlName("clip tags");
                editTags = GUI.TextField(r, editTags, field);
                var suggestions = new Rect(24, 170, 412, 50);
                float total = tagCounts.Keys.Sum(t => TagWidth(t));
                suggestionScroll = GUI.BeginScrollView(suggestions, suggestionScroll, new Rect(0, 0, total, 29));
                float x = 0;
                foreach (string tag in tagCounts.Keys)
                {
                    float width = TagWidth(tag);
                    if (Button(new Rect(x, 0, width - 5, 28), tag))
                    {
                        var current = ParseTags();
                        if (!current.Contains(tag, TagComparer))
                            editTags = string.Join(", ", current.Concat(new[] { tag }));
                    }
                    x += width;
                }
                GUI.EndScrollView();
                if (selected.automatic) Text(new Rect(24, 224, 420, 30), "A tag keeps this run beyond the three automatic saves.", 14, Mint);
            }
            else Text(new Rect(24, 90, 414, 42), "The recording, saved cameras and tags will be deleted.", 15, Soft);
            bool cancel = Button(new Rect(218, dh - 58, 88, 37), "Cancel");
            bool confirm = Button(new Rect(315, dh - 58, 121, 37), tags ? "Save tags" : "Delete clip", true, !tags);
            var key = Event.current;
            if (key.type == EventType.KeyDown && (key.keyCode == KeyCode.Escape || (tags && key.keyCode == KeyCode.Return)))
            {
                cancel |= key.keyCode == KeyCode.Escape;
                confirm |= key.keyCode == KeyCode.Return;
                key.Use();
            }
            GUI.EndGroup();
            if (confirm)
            {
                try
                {
                    if (tags) ReplayStorage.SetTags(selected.path, ParseTags());
                    else ReplayStorage.Delete(selected.path);
                    dialog = Dialog.None;
                    RefreshList();
                }
                catch (Exception e) { ShowError(e); }
            }
            if (cancel) dialog = Dialog.None;
        }

        static float TagWidth(string tag) => Mathf.Clamp(tag.Length * 9 + 22, 62, 180);
        string[] ParseTags() => editTags.Split(',').Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(TagComparer).ToArray();

        void DrawTimeline(float width, float height, float scale)
        {
            float w = Mathf.Min(width - 36, 1040);
            float h = composing != null ? 66 : preview ? 150 : 220;
            var dock = new Rect((width - w) / 2, height - h - 14, w, h);
            var input = Event.current;
            Vector2 pointer = Mouse.current != null ? Mouse.current.position.ReadValue() :
                new Vector2(input.mousePosition.x * scale, (height - input.mousePosition.y) * scale);
            var point = new Vector2(pointer.x / scale, height - pointer.y / scale);
            if (!preview && actorMenu.IsOpen && input.type != EventType.Repaint)
            {
                int shot = actorMenu.Process(input, point, width, height, shots.shots);
                if (shot >= 0) { AssignLookAt(shot, actorMenu.ActorKey); GUIUtility.ExitGUI(); }
            }
            if (!preview && input.type == EventType.MouseDown && input.button == 0 && !dock.Contains(point) &&
                Cursor.lockState != CursorLockMode.Locked)
            {
                string actor = picker.Pick(view.ScreenPointToRay(pointer), targets);
                if (actor != null) actorMenu.Open(actor, targets[actor].displayName, point);
                input.Use();
            }

            GUI.BeginGroup(dock);
            Fill(new Rect(0, 0, w, h), Panel, 10);
            if (composing != null)
            {
                float progress = (float)composing.Written / composing.Frames;
                Text(new Rect(16, 7, w - 130, 29), progress < 1 ? $"Composing MP4   {progress:P0}" : "Finishing MP4…", 16, Ink, true);
                Fill(new Rect(16, 43, w - 145, 5), Line, 2);
                Fill(new Rect(16, 43, (w - 145) * progress, 5), Gold, 2);
                if (Button(new Rect(w - 104, 15, 92, 33), "Cancel")) FinishComposition(null);
                GUI.EndGroup();
                return;
            }
            if (Button(new Rect(12, 9, 91, 29), "‹  Library"))
            {
                GUI.EndGroup();
                CloseTake();
                RefreshList();
                GUIUtility.ExitGUI();
            }
            Text(new Rect(116, 7, w - 455, 32), take.Header.sceneId, 18, Ink, true);
            if (!preview && !string.IsNullOrEmpty(lookAtKey) && targets.TryGetValue(lookAtKey, out var tracked))
            {
                if (w > 865) Text(new Rect(w - 593, 8, 180, 30), "Tracking  " + tracked.displayName, 13, Mint, false, TextAnchor.MiddleRight);
                if (Button(new Rect(w - 404, 9, 108, 29), "Clear Look At")) AssignLookAt(shots.FindSlot(activeSlot), null);
            }
            if (Button(new Rect(w - 285, 9, 169, 29), preview ? "Edit  [Ctrl+Space]" : "Preview  [Ctrl+Space]")) TogglePreview();
            if (Button(new Rect(w - 106, 9, 94, 29), "Hide UI  [H]")) SetControls(false);
            Fill(new Rect(12, 45, w - 24, 1), Line);
            if (Button(new Rect(12, 61, 73, 34), playing ? "Pause" : "Play", true)) TogglePlayback();
            Text(new Rect(96, 61, 124, 34), FormatTime(playhead) + " / " + FormatTime(PlaybackEnd), 15, Ink, true);
            DrawScrubber(new Rect(222, 48, w - 247, 57));

            if (!preview)
            {
                if (Button(new Rect(12, 109, 109, 30), OnMark ? "Delete mark [B]" : "+ Mark  [B]")) ToggleWaypoint();
                GUI.enabled = OnMark;
                if (Button(new Rect(129, 109, 151, 30), "Assign Cam " + activeSlot + "  [V]")) AssignMarkCamera();
                GUI.enabled = OnMark && shots.CanSetBoundary(playhead, take.Header.duration, true);
                if (Button(new Rect(288, 109, 103, 30), shots.hasStart && shots.startMark == playhead ? "Clear start" : "Set start")) ToggleBoundary(true);
                GUI.enabled = OnMark && shots.CanSetBoundary(playhead, take.Header.duration, false);
                if (Button(new Rect(399, 109, 103, 30), shots.hasEnd && shots.endMark == playhead ? "Clear end" : "Set end")) ToggleBoundary(false);
                GUI.enabled = true;
                Text(new Rect(511, 109, w - 525, 30), RangeLabel(), 13, Mint, false, TextAnchor.MiddleRight);
                if (Button(new Rect(12, 149, 109, 28), "+ Camera")) SaveCamera();
                if (Button(new Rect(129, 149, 105, 28), "Cam 0 · Free", activeSlot == 0)) LoadSlot(0);
                var cameras = new Rect(244, 149, w - 256, 43);
                shotsScroll = GUI.BeginScrollView(cameras, shotsScroll, new Rect(0, 0, Mathf.Max(1, shots.shots.Count * 78), 28));
                for (int i = 0; i < shots.shots.Count; i++)
                    if (Button(new Rect(i * 78, 0, 72, 28), "Cam " + shots.shots[i].slot, activeSlot == shots.shots[i].slot)) RecallCamera(i);
                GUI.EndScrollView();
            }
            string footer = preview ? "Preview   ·   Cam " + previewSlot + "   ·   " + RangeLabel() :
                w > 900 ? "WASD + Q/E fly   ·   RMB look   ·   Shift+0–9 save cam   ·   0–9 recall   ·   K/L marks   ·   Click actor for Look At" :
                "Shift+0–9 save cam   ·   0–9 recall   ·   K/L marks";
            Text(new Rect(13, h - 38, w - 258, 30), footer, 12, Soft);
            if (Button(new Rect(w - 215, h - 40, 87, 30), "Exports")) ShowExports();
            if (Button(new Rect(w - 119, h - 41, 107, 32), "Compose", true)) Compose();
            GUI.EndGroup();
            if (!string.IsNullOrEmpty(message)) Toast(width, height, message);
            if (!preview && actorMenu.IsOpen && input.type == EventType.Repaint)
                actorMenu.Process(input, point, width, height, shots.shots);
        }

        string RangeLabel() => FormatTime(shots.Start) + "  –  " + FormatTime(shots.End(take.Header.duration));

        void DrawScrubber(Rect area)
        {
            var e = Event.current;
            int id = GUIUtility.GetControlID(FocusType.Passive, area);
            if (e.type == EventType.MouseDown && e.button == 0 && area.Contains(e.mousePosition)) GUIUtility.hotControl = id;
            float start = PlaybackStart, end = PlaybackEnd;
            if (GUIUtility.hotControl == id && (e.type == EventType.MouseDown || e.type == EventType.MouseDrag || e.type == EventType.MouseUp))
            {
                float target = Mathf.Lerp(start, end, Mathf.InverseLerp(area.x, area.xMax, e.mousePosition.x));
                Seek(shots.Snap(target, (end - start) * 8f / area.width));
                if (e.type == EventType.MouseUp) GUIUtility.hotControl = 0;
                e.Use();
                if (!Ready) GUIUtility.ExitGUI();
            }
            if (e.type != EventType.Repaint) return;
            float X(float t) => Mathf.Lerp(area.x, area.xMax, Mathf.InverseLerp(start, end, t));
            float y = area.y + 38, head = X(playhead);
            Fill(new Rect(area.x, y - 2, area.width, 4), Line, 2);
            float first = X(shots.Start), last = X(shots.End(take.Header.duration));
            Fill(new Rect(first, y - 2, last - first, 4), Hover, 2);
            Fill(new Rect(area.x, y - 2, head - area.x, 4), Gold, 2);
            for (int i = 0; i <= 20; i++)
                Fill(new Rect(area.x + i * area.width / 20, y + 5, 1, i % 5 == 0 ? 5 : 2), Line);
            float previousBadgeEnd = float.NegativeInfinity;
            foreach (float mark in shots.waypoints)
            {
                if (mark < start || mark > end) continue;
                float x = X(mark);
                Fill(new Rect(x - 1, y - 7, 2, 15), Mint);
                int index = shots.CutAtOrBefore(mark);
                bool cut = index >= 0 && shots.cuts[index].time == mark;
                string badge = shots.hasStart && shots.startMark == mark ? "IN" : shots.hasEnd && shots.endMark == mark ? "OUT" : "";
                if (cut) badge += (badge.Length > 0 ? " · " : "") + shots.cuts[index].slot;
                if (badge.Length == 0) { Fill(new Rect(x - 3, y - 10, 6, 6), Mint, 2); continue; }
                float bw = Mathf.Max(21, 9 + badge.Length * 6);
                float bx = Mathf.Clamp(x - bw / 2, area.x, area.xMax - bw);
                bool stagger = bx < previousBadgeEnd;
                float by = stagger ? y - 38 : y - 22;
                if (!stagger) previousBadgeEnd = bx + bw + 2;
                Fill(new Rect(x, by + 15, 1, y - by - 15), Mint);
                var r = new Rect(bx, by, bw, 15);
                Fill(r, cut ? Gold : Mint, 4);
                Text(r, badge, 10, Back, true, TextAnchor.MiddleCenter);
            }
            Fill(new Rect(head - 4, y - 4, 8, 12), Gold, 3);
        }

        void Toast(float w, float h, string value)
        {
            var rect = new Rect((w - Mathf.Min(720, w - 64)) / 2, 8, Mathf.Min(720, w - 64), 31);
            Fill(rect, Panel, 5);
            Text(rect, value, 14, Gold, false, TextAnchor.MiddleCenter);
        }
    }
}
