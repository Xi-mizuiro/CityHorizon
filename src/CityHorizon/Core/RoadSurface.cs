using System;
using System.Collections.Generic;
using ColossalFramework;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// CPU reconstruction of a road segment's *rendered* surface.
    ///
    /// The game stores no per-segment road mesh: every segment renders a shared template
    /// mesh (NetInfo.Segment.m_segmentMesh) that the "Custom/Net/Road" shader warps along
    /// the segment's bezier on the GPU, adding the template's own cross-section height
    /// (road crown, curbs, sidewalks, shoulders). Lane beziers (NetLane.m_bezier) give
    /// vehicle positions, but their height does not always match the rendered cross-section
    /// on every prefab (elevated decks, custom/workshop roads, bridges), which is how a car
    /// can end up floating a constant 0.1-0.3 m above the visible asphalt for a whole segment.
    ///
    /// This class rebuilds the basic warp (decoded by DriveIt's RoadColliders, MIT) for the
    /// segments the car is actually driving on, and answers "what is the rendered surface
    /// height at this XZ?" with a vertical ray against the warped triangles. It is a pure
    /// read-only cache (no GameObjects, no colliders, no physics, no effect on the simulation).
    /// </summary>
    internal static class RoadSurface
    {
        private sealed class Patch
        {
            public ushort segId;
            public Vector3[] verts;
            public int[] tris;
            // Per-triangle AABB: [minX,maxX,minZ,maxZ,minY,maxY] x triCount (rejects fast)
            public float[] triBounds;
            public float minX, maxX, minZ, maxZ;
            // Geometry signature - rebuilt when the segment or its endpoints change.
            public Vector3 c1, c2, c3, c4;
            public bool smooth1, smooth2;
            public NetSegment.Flags flags;
            public NetSegment.Flags2 flags2;
            public byte hs, he;
            public bool valid;
            public int frame = -1;
        }

        private const int MaxCache = 8;
        private static readonly Dictionary<ushort, Patch> s_cache = new Dictionary<ushort, Patch>();
        private static readonly List<ushort> s_order = new List<ushort>();
        private static int s_roadLayer = -2;
        private static int s_netBuildingsLayer = -2;

        public static void ClearCache()
        {
            s_cache.Clear();
            s_order.Clear();
        }

        private static int LayerOf(string name)
        {
            try { return LayerMask.NameToLayer(name); }
            catch { return -1; }
        }

        internal static bool ValidLayer(int layer)
        {
            if (s_roadLayer == -2) s_roadLayer = LayerOf("Road");
            if (s_netBuildingsLayer == -2) s_netBuildingsLayer = LayerOf("NetBuildings");
            if (s_roadLayer < 0 && s_netBuildingsLayer < 0) return true; // not initialised: accept all
            return layer == s_roadLayer || layer == s_netBuildingsLayer;
        }

        internal static Vector3 Bezier4(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float v)
        {
            float vm = 1f - v;
            return (vm * vm * vm) * p0 + (3f * v * vm * vm) * p1 + (3f * v * v * vm) * p2 + (v * v * v) * p3;
        }

        /// <summary>
        /// Vertical ray against the rendered surface of <paramref name="segId"/> at (x, z).
        /// Returns the triangle hit inside [minY, topY] whose height is CLOSEST to
        /// <paramref name="refY"/> (the lane / raycast reference). "Closest" instead of "highest"
        /// keeps raised template geometry (kerbs, sidewalks, barriers on elevated decks) from
        /// overriding the asphalt the wheels are actually on.
        /// </summary>
        public static bool TrySampleY(ushort segId, float x, float z, float refY, float topY, float minY, out float y)
        {
            y = float.NaN;
            if (segId == 0) return false;
            try
            {
                Patch p = GetPatch(segId);
                if (p == null || !p.valid || p.tris == null || p.tris.Length < 3 || p.triBounds == null) return false;
                if (x < p.minX || x > p.maxX || z < p.minZ || z > p.maxZ) return false;

                Vector3[] v = p.verts;
                int[] tr = p.tris;
                float[] tb = p.triBounds;
                float limTop = topY + 0.0005f;
                float limMin = minY - 0.0005f;
                float best = float.NaN;
                float bestDelta = float.MaxValue;
                if (float.IsNaN(refY)) refY = 0.5f * (topY + minY);
                int triCount = tr.Length / 3;
                for (int t = 0; t < triCount; t++)
                {
                    int b = t * 6;
                    if (x < tb[b] || x > tb[b + 1] || z < tb[b + 2] || z > tb[b + 3]) continue;
                    if (tb[b + 5] < minY || tb[b + 4] > topY) continue;

                    Vector3 a = v[tr[t * 3]];
                    Vector3 bb = v[tr[t * 3 + 1]];
                    Vector3 c = v[tr[t * 3 + 2]];
                    // 2D barycentric test in XZ
                    float d = (bb.z - c.z) * (a.x - c.x) + (c.x - bb.x) * (a.z - c.z);
                    if (d > -1e-6f && d < 1e-6f) continue;
                    float inv = 1f / d;
                    float w0 = ((bb.z - c.z) * (x - c.x) + (c.x - bb.x) * (z - c.z)) * inv;
                    if (w0 < -0.001f || w0 > 1.001f) continue;
                    float w1 = ((c.z - a.z) * (x - c.x) + (a.x - c.x) * (z - c.z)) * inv;
                    if (w1 < -0.001f || w1 > 1.001f) continue;
                    float w2 = 1f - w0 - w1;
                    if (w2 < -0.001f || w2 > 1.001f) continue;
                    float hy = w0 * a.y + w1 * bb.y + w2 * c.y;
                    if (hy > limTop || hy < limMin) continue;
                    float delta = Mathf.Abs(hy - refY);
                    if (delta < bestDelta)
                    {
                        bestDelta = delta;
                        best = hy;
                    }
                }
                if (float.IsNaN(best)) return false;
                y = best;
                return true;
            }
            catch (Exception e)
            {
                CHLog.WarnOnce("RoadSurface.TrySampleY", "Road surface mesh sampling failed: " + e.Message);
                return false;
            }
        }

        /// <summary>Diagnostic only (called from throttled log lines): why did sampling miss?</summary>
        public static string DescribeMiss(ushort segId, float x, float z, float refY, float topY, float minY)
        {
            try
            {
                Patch p = GetPatch(segId);
                if (p == null) return "noPatch";
                if (!p.valid || p.tris == null || p.tris.Length < 3) return "invalidPatch(verts=" + (p.verts != null ? p.verts.Length : 0) + ",tris=" + (p.tris != null ? p.tris.Length : 0) + ")";
                if (x < p.minX || x > p.maxX || z < p.minZ || z > p.maxZ)
                    return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "outOfBounds(probe={0:F1},{1:F1} boundsX=[{2:F1},{3:F1}] boundsZ=[{4:F1},{5:F1}] tris={6})",
                        x, z, p.minX, p.maxX, p.minZ, p.maxZ, p.tris.Length / 3);
                // xz is inside the mesh bounds: look for the triangle nearest to refY ignoring the
                // Y window (tells whether the window or a geometry hole is the reason).
                float best = float.NaN;
                float bestDelta = float.MaxValue;
                Vector3[] v = p.verts; int[] tr = p.tris;
                for (int t = 0; t < tr.Length / 3; t++)
                {
                    Vector3 a = v[tr[t * 3]], b = v[tr[t * 3 + 1]], c = v[tr[t * 3 + 2]];
                    float d = (b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z);
                    if (d > -1e-6f && d < 1e-6f) continue;
                    float inv = 1f / d;
                    float w0 = ((b.z - c.z) * (x - c.x) + (c.x - b.x) * (z - c.z)) * inv;
                    if (w0 < -0.001f || w0 > 1.001f) continue;
                    float w1 = ((c.z - a.z) * (x - c.x) + (a.x - c.x) * (z - c.z)) * inv;
                    if (w1 < -0.001f || w1 > 1.001f) continue;
                    float w2 = 1f - w0 - w1;
                    if (w2 < -0.001f || w2 > 1.001f) continue;
                    float hy = w0 * a.y + w1 * b.y + w2 * c.y;
                    float delta = Mathf.Abs(hy - refY);
                    if (delta < bestDelta) { bestDelta = delta; best = hy; }
                }
                if (float.IsNaN(best)) return "noTriangleAtXZ";
                return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "yOutOfWindow(meshY={0:F3} refY={1:F3} window=[{2:F3},{3:F3}])", best, refY, minY, topY);
            }
            catch (Exception e) { return "err:" + e.Message; }
        }

        private static Patch GetPatch(ushort segId)
        {
            NetManager nm = Singleton<NetManager>.instance;
            if (nm == null) return null;
            NetSegment seg = nm.m_segments.m_buffer[segId];
            if ((seg.m_flags & NetSegment.Flags.Created) == 0) return null;
            if ((seg.m_flags & (NetSegment.Flags.Deleted | NetSegment.Flags.Collapsed)) != 0) return null;
            NetInfo info = seg.Info;
            if (info == null || info.m_segments == null || info.m_segments.Length == 0) return null;
            if (info.m_halfWidth <= 0.01f || info.m_segmentLength <= 0.01f) return null;

            // Same segment queried several times per frame (center + 4 wheels): validate once.
            Patch cached;
            if (s_cache.TryGetValue(segId, out cached) && cached != null && cached.valid && cached.frame == Time.frameCount)
                return cached;

            Vector3 c1, c2, c3, c4, d1, d2, d3, d4;
            bool sm1, sm2;
            seg.CalculateCorner(segId, true, true, true, out c1, out d1, out sm1);
            seg.CalculateCorner(segId, true, false, true, out c2, out d2, out sm2);
            seg.CalculateCorner(segId, true, true, false, out c3, out d3, out sm1);
            seg.CalculateCorner(segId, true, false, false, out c4, out d4, out sm2);
            if (!Finite(c1) || !Finite(c2) || !Finite(c3) || !Finite(c4)) return null;

            byte hs = nm.m_nodes.m_buffer[seg.m_startNode].m_heightOffset;
            byte he = nm.m_nodes.m_buffer[seg.m_endNode].m_heightOffset;

            Patch p;
            if (s_cache.TryGetValue(segId, out p))
            {
                if (p != null && p.valid && p.c1 == c1 && p.c2 == c2 && p.c3 == c3 && p.c4 == c4
                    && p.smooth1 == sm1 && p.smooth2 == sm2
                    && p.flags == seg.m_flags && p.flags2 == seg.m_flags2 && p.hs == hs && p.he == he)
                {
                    p.frame = Time.frameCount;
                    return p;
                }
            }
            else
            {
                p = new Patch { segId = segId };
                s_cache[segId] = p;
                s_order.Add(segId);
                while (s_order.Count > MaxCache)
                {
                    s_cache.Remove(s_order[0]);
                    s_order.RemoveAt(0);
                }
            }

            p.c1 = c1; p.c2 = c2; p.c3 = c3; p.c4 = c4;
            p.smooth1 = sm1; p.smooth2 = sm2;
            p.flags = seg.m_flags; p.flags2 = seg.m_flags2;
            p.hs = hs; p.he = he;
            p.valid = false;
            p.verts = null;
            p.tris = null;
            p.triBounds = null;
            p.frame = Time.frameCount;
            BuildPatch(ref seg, segId, info, c1, c2, c3, c4, d1, d2, d3, d4, sm1, sm2, p);
            return p;
        }

        private static bool Finite(Vector3 v)
        {
            return !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsNaN(v.z)
                && !float.IsInfinity(v.x) && !float.IsInfinity(v.y) && !float.IsInfinity(v.z);
        }

        private static void BuildPatch(ref NetSegment seg, ushort segId, NetInfo info,
            Vector3 c1, Vector3 c2, Vector3 c3, Vector3 c4,
            Vector3 d1, Vector3 d2, Vector3 d3, Vector3 d4,
            bool sm1, bool sm2, Patch p)
        {
            try
            {
                // Same corner/middle-point construction as NetSegment.RenderInstance:
                // left edge  = corner1 -> corner4, right edge = corner3 -> corner2.
                Vector3 lm1, lm2, rm1, rm2;
                NetSegment.CalculateMiddlePoints(c1, d1, c4, d4, sm1, sm2, out lm1, out lm2);
                NetSegment.CalculateMiddlePoints(c3, d3, c2, d2, sm1, sm2, out rm1, out rm2);
                if (!Finite(lm1) || !Finite(lm2) || !Finite(rm1) || !Finite(rm2)) return;

                float scaleX = 0.5f / info.m_halfWidth;
                float scaleY = 1f / info.m_segmentLength;

                var verts = new List<Vector3>(1024);
                var tris = new List<int>(2048);
                int layerPass = 0, flagPass = 0, readableCount = 0;
                TerrainManager tm = Singleton<TerrainManager>.instance;
                bool useHeightMap = tm != null && info.m_requireHeightMap;
                for (int e = 0; e < info.m_segments.Length; e++)
                {
                    NetInfo.Segment entry = info.m_segments[e];
                    if (!ValidLayer(entry.m_layer)) continue;
                    layerPass++;
                    bool turnAround;
                    if (!entry.CheckFlags(seg.m_flags, seg.m_flags2, out turnAround)) continue;
                    flagPass++;
                    Mesh template = entry.m_segmentMesh != null ? entry.m_segmentMesh : entry.m_mesh;
                    if (TunnelInterior.IsGeneratedMesh(template)) continue; // runtime tunnel shell, not road deck
                    if (template == null) continue;
                    bool readable;
                    try { readable = template.isReadable; } catch { readable = false; }
                    if (!readable) continue;
                    readableCount++;
                    Vector3[] tv;
                    int[] tt;
                    try
                    {
                        tv = template.vertices;
                        tt = template.triangles;
                    }
                    catch { continue; }
                    if (tv == null || tt == null || tv.Length == 0 || tt.Length < 3) continue;

                    int baseIndex = verts.Count;
                    // Terrain-conforming prefabs (NetInfo.m_requireHeightMap, e.g. dirt/gravel
                    // roads that hug the ground): vanilla overrides the warped vertex height with
                    // the terrain detail height before adding the template cross-section. Do the
                    // same so those roads don't float/sink on slopes.
                    if (useHeightMap)
                    {
                        for (int i = 0; i < tv.Length; i++)
                        {
                            Vector3 tp = tv[i];
                            float u = tp.x * scaleX + 0.5f;
                            float v = tp.z * scaleY + 0.5f;
                            if (turnAround) { u = 1f - u; v = 1f - v; }
                            Vector3 left = Bezier4(c1, lm1, lm2, c4, v);
                            Vector3 right = Bezier4(c3, rm1, rm2, c2, v);
                            Vector3 w = left + u * (right - left);
                            float th = tm.SampleDetailHeight(new Vector3(w.x, 0f, w.z));
                            if (!float.IsNaN(th) && !float.IsInfinity(th)) w.y = th;
                            w.y += tp.y;
                            verts.Add(w);
                        }
                    }
                    else
                    {
                        for (int i = 0; i < tv.Length; i++)
                        {
                            Vector3 tp = tv[i];
                            float u = tp.x * scaleX + 0.5f;
                            float v = tp.z * scaleY + 0.5f;
                            if (turnAround) { u = 1f - u; v = 1f - v; }
                            Vector3 left = Bezier4(c1, lm1, lm2, c4, v);
                            Vector3 right = Bezier4(c3, rm1, rm2, c2, v);
                            Vector3 w = left + u * (right - left);
                            w.y += tp.y; // template cross-section height (crown / curb / shoulder)
                            verts.Add(w);
                        }
                    }
                    int vc = tv.Length;
                    for (int i = 0; i + 2 < tt.Length; i += 3)
                    {
                        int a = tt[i], b = tt[i + 1], c = tt[i + 2];
                        if (a < 0 || b < 0 || c < 0 || a >= vc || b >= vc || c >= vc) continue;
                        tris.Add(baseIndex + a);
                        tris.Add(baseIndex + b);
                        tris.Add(baseIndex + c);
                    }
                }

                if (verts.Count == 0 || tris.Count < 3)
                {
                    if (readableCount == 0)
                    {
                        CHLog.WarnOnce("RoadSurface.none:" + (info != null ? info.name : "?"),
                            "Road surface mesh unavailable for prefab '" + (info != null ? info.name : "?")
                            + "' (layerPass=" + layerPass + ", flagPass=" + flagPass + ", readable=" + readableCount
                            + ", roadLayer=" + s_roadLayer + ", netBuildingsLayer=" + s_netBuildingsLayer + ")");
                    }
                    return;
                }
                Vector3[] vArr = verts.ToArray();
                int[] tArr = tris.ToArray();
                int triCount = tArr.Length / 3;
                float[] tb = new float[triCount * 6];
                float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
                for (int i = 0; i < vArr.Length; i++)
                {
                    Vector3 q = vArr[i];
                    if (q.x < minX) minX = q.x;
                    if (q.x > maxX) maxX = q.x;
                    if (q.z < minZ) minZ = q.z;
                    if (q.z > maxZ) maxZ = q.z;
                }
                for (int t = 0; t < triCount; t++)
                {
                    Vector3 a = vArr[tArr[t * 3]];
                    Vector3 b = vArr[tArr[t * 3 + 1]];
                    Vector3 c = vArr[tArr[t * 3 + 2]];
                    int o = t * 6;
                    tb[o] = Mathf.Min(a.x, Mathf.Min(b.x, c.x));
                    tb[o + 1] = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
                    tb[o + 2] = Mathf.Min(a.z, Mathf.Min(b.z, c.z));
                    tb[o + 3] = Mathf.Max(a.z, Mathf.Max(b.z, c.z));
                    tb[o + 4] = Mathf.Min(a.y, Mathf.Min(b.y, c.y));
                    tb[o + 5] = Mathf.Max(a.y, Mathf.Max(b.y, c.y));
                }
                p.verts = vArr;
                p.tris = tArr;
                p.triBounds = tb;
                p.minX = minX; p.maxX = maxX; p.minZ = minZ; p.maxZ = maxZ;
                p.valid = true;
            }
            catch (Exception e)
            {
                CHLog.WarnOnce("RoadSurface.BuildPatch", "Road surface mesh build failed: " + e.Message);
                p.valid = false;
            }
        }
    }
}