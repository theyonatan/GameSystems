using System.Collections.Generic;
using UnityEngine;

namespace GameSystems.Replay
{
    internal sealed class ReplayActorMenu
    {
        const float Margin = 6f;
        const float Header = 28f;
        const float Row = 30f;
        static readonly Color Panel = new Color32(22, 32, 46, 255);
        static readonly Color Edge = new Color32(80, 99, 117, 255);
        static readonly Color Highlight = new Color32(48, 66, 85, 255);
        static readonly Color Accent = new Color32(255, 205, 123, 255);
        static readonly Color Ink = new Color32(242, 247, 252, 255);
        static readonly Color Muted = new Color32(184, 202, 218, 255);

        public string ActorKey { get; private set; }
        public bool IsOpen => ActorKey != null;
        string actorName;
        Vector2 anchor;
        bool expanded;
        int firstRow;
        int pressedCamera = -1;
        GUIStyle heading, label;

        public void Open(string key, string name, Vector2 point)
        {
            ActorKey = key;
            actorName = name;
            anchor = point;
            expanded = false;
            firstRow = 0;
            pressedCamera = -1;
        }

        public void Close() => ActorKey = null;

        // Returns the index in the saved shot list only on a completed camera click.
        public int Process(Event input, Vector2 pointer, float width, float height, List<ReplayCameraShots.Shot> shots)
        {
            float available = Mathf.Max(2, width - 2 * Margin);
            float parentWidth = Mathf.Min(190, available * 0.55f);
            float childWidth = Mathf.Min(165, available - parentWidth);
            float parentHeight = Header + Row + 2 * Margin;
            var parent = new Rect(Mathf.Clamp(anchor.x, Margin, width - Margin - parentWidth),
                Mathf.Clamp(anchor.y, Margin, height - Margin - parentHeight), parentWidth, parentHeight);
            // Keep both panels on screen, including in a narrow Game view.
            bool opensLeft = parent.xMax + childWidth > width - Margin;
            if (opensLeft) parent.x = Mathf.Max(parent.x, Margin + childWidth);
            var action = new Rect(parent.x + Margin, parent.y + Header + Margin, parent.width - 2 * Margin, Row);
            bool hoverAction = action.Contains(pointer);
            if (hoverAction) expanded = true;

            int capacity = Mathf.Max(1, Mathf.FloorToInt((height - Header - 4 * Margin) / Row));
            int rows = Mathf.Clamp(shots.Count, 1, capacity);
            firstRow = Mathf.Clamp(firstRow, 0, Mathf.Max(0, shots.Count - rows));
            float childHeight = Header + rows * Row + 2 * Margin;
            var child = new Rect(opensLeft ? parent.x - childWidth : parent.xMax,
                Mathf.Clamp(action.y - Header - Margin, Margin, height - Margin - childHeight),
                childWidth, childHeight);
            bool overChild = expanded && child.Contains(pointer);
            var list = new Rect(child.x + Margin, child.y + Header + Margin,
                child.width - 2 * Margin, rows * Row);
            int hovered = -1;
            if (overChild && list.Contains(pointer) && shots.Count > 0)
                hovered = firstRow + Mathf.FloorToInt((pointer.y - list.y) / Row);

            if (input.type == EventType.Repaint)
            {
                Draw(parent, action, child, list, opensLeft, hoverAction, hovered, rows, shots);
                return -1;
            }
            if (input.type == EventType.ScrollWheel && (parent.Contains(pointer) || overChild))
            {
                if (overChild && input.delta.y != 0)
                    firstRow = Mathf.Clamp(firstRow + (input.delta.y > 0 ? 1 : -1), 0, Mathf.Max(0, shots.Count - rows));
                input.Use();
            }
            else if (input.type == EventType.MouseDown && input.button == 0)
            {
                if (!parent.Contains(pointer) && !overChild) Close();
                pressedCamera = hovered;
                input.Use();
            }
            else if (input.type == EventType.MouseUp && input.button == 0)
            {
                int chosen = hovered == pressedCamera ? hovered : -1;
                pressedCamera = -1;
                input.Use();
                return chosen;
            }
            return -1;
        }

        void Draw(Rect parent, Rect action, Rect child, Rect list, bool opensLeft, bool hoverAction,
            int hovered, int rows, List<ReplayCameraShots.Shot> shots)
        {
            if (label == null)
            {
                label = new GUIStyle { font = GUI.skin.font, fontSize = 14, alignment = TextAnchor.MiddleLeft,
                    clipping = TextClipping.Clip };
                heading = new GUIStyle(label) { fontSize = 12, fontStyle = FontStyle.Bold };
            }
            Card(parent);
            var title = new Rect(parent.x + 14, parent.y + 5, parent.width - 28, Header);
            Text(title, actorName, heading, Accent);
            Fill(new Rect(parent.x + 12, action.y - 3, parent.width - 24, 1), Highlight);
            if (hoverAction || expanded) Fill(action, Highlight, 4);
            Text(new Rect(action.x + 8, action.y, action.width - 30, Row), "Assign Look At...", label, Ink);
            // The chevron points towards the side where the camera list opens.
            float tip = action.xMax - 11;
            for (int i = 0; i < 4; i++)
            {
                float x = tip + (opensLeft ? i : -i);
                Fill(new Rect(x, action.center.y - i, 1.5f, 1.5f), Accent);
                Fill(new Rect(x, action.center.y + i, 1.5f, 1.5f), Accent);
            }
            if (!expanded) return;
            Card(child);
            Text(new Rect(child.x + 14, child.y + 5, child.width - 28, Header), "Saved cameras", heading, Muted);
            Fill(new Rect(child.x + 12, list.y - 3, child.width - 24, 1), Highlight);
            if (shots.Count == 0)
            {
                Text(new Rect(list.x + 8, list.y, list.width - 12, Row), "No saved cameras", label, Muted);
                return;
            }
            for (int i = 0; i < rows; i++)
            {
                int index = firstRow + i;
                var shot = shots[index];
                var row = new Rect(list.x, list.y + i * Row, list.width, Row);
                bool assigned = shot.lookAtKey == ActorKey;
                if (index == hovered) Fill(row, Highlight, 4);
                var icon = new Rect(row.x + 9, row.center.y - 5, 15, 10);
                Color tint = assigned || hovered == index ? Accent : Muted;
                Fill(icon, tint, 2);
                Fill(new Rect(icon.x + 5, icon.y + 2, 6, 6), Panel, 3);
                Fill(new Rect(icon.x + 4, icon.y - 2, 6, 2), tint, 1);
                Text(new Rect(row.x + 34, row.y, row.width - 50, Row), "Cam " + shot.slot, label, Ink);
                if (assigned) Fill(new Rect(row.xMax - 13, row.center.y - 3, 6, 6), Accent, 3);
            }
            if (rows < shots.Count)
            {
                float step = list.height / shots.Count;
                Fill(new Rect(child.xMax - 4, list.y + firstRow * step, 2, rows * step), Muted, 1);
            }
        }

        static void Card(Rect rect)
        {
            Fill(new Rect(rect.x + 1, rect.y + 3, rect.width, rect.height), new Color(0, 0, 0, .32f), 7);
            Fill(rect, Edge, 6);
            Fill(new Rect(rect.x + 1, rect.y + 1, rect.width - 2, rect.height - 2), Panel, 5);
        }

        static void Fill(Rect rect, Color tint, float radius = 0) =>
            GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0, tint, 0, radius);

        static void Text(Rect rect, string value, GUIStyle style, Color color)
        {
            style.normal.textColor = color;
            GUI.Label(rect, value, style);
        }
    }
}
