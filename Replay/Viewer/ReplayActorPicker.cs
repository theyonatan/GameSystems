using System;
using System.Collections.Generic;
using UnityEngine;

namespace GameSystems.Replay
{
    // Replay actors have visual rigs and no physics. Only inspect meshes on a click.
    internal sealed class ReplayActorPicker : IDisposable
    {
        readonly List<Vector3> vertices = new List<Vector3>();
        readonly List<int> triangles = new List<int>();
        Mesh baked;

        public string Pick(Ray ray, IReadOnlyDictionary<string, ReplayActorTarget> targets)
        {
            string hit = null;
            float nearest = float.PositiveInfinity;
            foreach (var pair in targets)
            {
                var actor = pair.Value;
                if (!actor.selectable || !actor.root || !actor.root.gameObject.activeInHierarchy) continue;
                foreach (var renderer in actor.renderers)
                {
                    if (!renderer || !renderer.enabled || renderer.forceRenderingOff ||
                        !renderer.gameObject.activeInHierarchy || !renderer.bounds.IntersectRay(ray, out float entry) ||
                        entry >= nearest) continue;
                    var mesh = GetMesh(renderer);
                    if (!mesh) continue;
                    float distance = mesh.isReadable ? HitDistance(mesh, renderer.transform, ray) : entry;
                    if (distance >= nearest) continue;
                    nearest = distance;
                    hit = pair.Key;
                }
            }
            return hit;
        }

        Mesh GetMesh(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer skin && skin.sharedMesh)
            {
                if (!baked) baked = new Mesh { name = "Replay pick mesh" };
                skin.BakeMesh(baked);
                return baked;
            }
            return renderer.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
        }

        float HitDistance(Mesh mesh, Transform transform, Ray ray)
        {
            // Leave direction unnormalized so distances remain comparable across scaled rigs.
            Matrix4x4 toLocal = transform.worldToLocalMatrix;
            Vector3 origin = toLocal.MultiplyPoint3x4(ray.origin);
            Vector3 direction = toLocal.MultiplyVector(ray.direction);
            float nearest = float.PositiveInfinity;
            mesh.GetVertices(vertices);
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                if (mesh.GetTopology(sub) != MeshTopology.Triangles) continue;
                mesh.GetTriangles(triangles, sub);
                for (int i = 0; i < triangles.Count; i += 3)
                {
                    Vector3 a = vertices[triangles[i]];
                    Vector3 ab = vertices[triangles[i + 1]] - a;
                    Vector3 ac = vertices[triangles[i + 2]] - a;
                    Vector3 p = Vector3.Cross(direction, ac);
                    float det = Vector3.Dot(ab, p);
                    if (Mathf.Abs(det) < 1e-9f) continue;
                    Vector3 offset = origin - a;
                    float u = Vector3.Dot(offset, p) / det;
                    if (u < 0 || u > 1) continue;
                    Vector3 q = Vector3.Cross(offset, ab);
                    float v = Vector3.Dot(direction, q) / det;
                    if (v < 0 || u + v > 1) continue;
                    float distance = Vector3.Dot(ac, q) / det;
                    if (distance >= 0 && distance < nearest) nearest = distance;
                }
            }
            return nearest;
        }

        public void Dispose()
        {
            if (baked) UnityEngine.Object.Destroy(baked);
        }
    }
}
