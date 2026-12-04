using System;
using UnityEngine;

namespace GameSystems.Replay
{
    [Serializable]
    public sealed class ReplayHeader
    {
        public string gameId;
        public string sceneId;
        public string worldData;
        public string createdUtc;
        public float duration;
    }

    public sealed class ReplayEntry
    {
        public string path;
        public ReplayHeader header;
        public bool automatic;
        public string[] tags = Array.Empty<string>();
    }

    public sealed class ReplayEvent
    {
        public float time;
        public string key, payload;
    }

    // The adapter owns stable bindings for one incarnation of one visual.
    public sealed class ReplayActorSource
    {
        public readonly string key, kind, appearance;
        public readonly Transform root;
        public readonly Transform[] nodes;
        public readonly Renderer[] renderers;

        public ReplayActorSource(string key, string kind, string appearance, Transform root,
            Transform[] nodes, Renderer[] renderers)
        {
            this.key = key;
            this.kind = kind;
            this.appearance = appearance;
            this.root = root;
            this.nodes = nodes ?? Array.Empty<Transform>();
            this.renderers = renderers ?? Array.Empty<Renderer>();
        }
    }

    [Serializable]
    public sealed class ReplayActorDefinition
    {
        public string key, kind, appearance;
        // Empty path is the root; slash-separated sibling indices are relative to it.
        public string[] nodePaths;
        public string[] rendererPaths;
    }

    public sealed class ReplayActorTarget
    {
        public readonly Transform root;
        public readonly Transform[] nodes;
        public readonly Renderer[] renderers;
        public readonly Transform aimPoint;
        public readonly bool selectable;
        public readonly string displayName;

        public ReplayActorTarget(Transform root, Transform[] nodes, Renderer[] renderers,
            Transform aimPoint = null, bool selectable = true, string displayName = null)
        {
            this.root = root;
            this.nodes = nodes ?? Array.Empty<Transform>();
            this.renderers = renderers ?? Array.Empty<Renderer>();
            this.aimPoint = aimPoint ? aimPoint : root;
            this.selectable = selectable;
            this.displayName = displayName ?? (root ? root.name : "");
        }
    }

    internal struct ReplayPose
    {
        public Vector3 position;
        public Quaternion rotation;
        public Vector3 scale;

        public static ReplayPose Local(Transform t)
        {
            return new ReplayPose { position = t.localPosition, rotation = t.localRotation, scale = t.localScale };
        }

        public static ReplayPose World(Transform t)
        {
            return new ReplayPose { position = t.position, rotation = t.rotation, scale = t.lossyScale };
        }

        public static ReplayPose Blend(ReplayPose a, ReplayPose b, float t)
        {
            return new ReplayPose
            {
                position = Vector3.LerpUnclamped(a.position, b.position, t),
                rotation = Quaternion.SlerpUnclamped(a.rotation, b.rotation, t),
                scale = Vector3.LerpUnclamped(a.scale, b.scale, t)
            };
        }
    }
}
