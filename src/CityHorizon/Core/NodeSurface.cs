using System;
using System.Collections.Generic;
using ColossalFramework;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// CPU reconstruction of *node* road surfaces (junctions, bends, dead-end caps).
    ///
    /// Segment templates only cover a segment up to its corner cuts; the asphalt between
    /// those corners (intersections, highway interchanges, ramps) is drawn by node templates
    /// warped with a different shader variant ("NET_NODE": four edge beziers blended across
    /// the template + a pavement-driven lateral remap + center pull-in). Without this, the
    /// ground query fell back to lane-corner heights inside every junction, which caused
    /// the car to hover / drop / bounce by 0.2-0.8 m on highway interchanges.
    ///
    /// The warp math is adapted from DriveIt's RoadColliders (MIT, bradleyq/IOperateItRevamped),
    /// decoded from the game shader / NetNode render paths. Pure read-only sampling cache:
    /// no colliders, no GameObjects, nothing touches the simulation.
    /// </summary>
    internal static class NodeSurface
    {
        private sealed class Patch
        {
            public ushort nodeId;
            public Vector3[] verts;
            public int[] tris;
            public float[] triBounds; // [minX,maxX,minZ,maxZ,minY,maxY] per triangle
            public float minX, maxX, minZ, maxZ;
            public NetInfo info;
            public uint signature;
            public int frame = -1;
            public bool valid;
            public bool built;
        }

        private const int MaxCache = 6;
        private static readonly Dictionary<ushort, Patch> s_cache = new Dictionary<ushort, Patch>();
        private static readonly List<ushort> s_order = new List<ushort>();

        public static void ClearCache()
        {
            s_cache.Clear();
            s_order.Clear();
        }

        /// <summary>
        /// Vertical ray against the rendered node surface of <paramref name="nodeId"/> at (x, z).
        /// Returns the triangle hit inside [minY, topY] whose height is closest to
        /// <paramref name="refY"/> (lane / raycast reference): barriers, kerbs and raised junction
        /// pavement triangles inside the same window must not win over the asphalt surface.
        /// </summary>
        public static bool TrySampleY(ushort nodeId, float x, float z, float refY, float topY, float minY, out float y)
        {
            y = float.NaN;
            if (nodeId == 0) return false;
            try
            {
                Patch p = GetPatch(nodeId);
                if (p == null || !p.valid || p.tris == null || p.tris.Length < 3 || p.triBounds == null) return false;
                if (x < p.minX || x > p.maxX || z < p.minZ || z > p.maxZ) return false;

                Vector3[] v = p.verts;
                int[] tr = p.tris;
                float[] tb = p.triBounds;
                float limTop = topY + 0.0005f;
                float limMin = minY - 0.0005f;
                if (float.IsNaN(refY)) refY = 0.5f * (topY + minY);
                float best = float.NaN;
                float bestDelta = float.MaxValue;
                int triCount = tr.Length / 3;
                for (int t = 0; t < triCount; t++)
                {
                    int b = t * 6;
                    if (x < tb[b] || x > tb[b + 1] || z < tb[b + 2] || z > tb[b + 3]) continue;
                    if (tb[b + 5] < minY || tb[b + 4] > topY) continue;
                    Vector3 a = v[tr[t * 3]];
                    Vector3 bb = v[tr[t * 3 + 1]];
                    Vector3 c = v[tr[t * 3 + 2]];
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
                CHLog.WarnOnce("NodeSurface.TrySampleY", "Node surface sampling failed: " + e.Message);
                return false;
            }
        }

        /// <summary>Diagnostic only: describes a node patch and why sampling missed at (x,z).</summary>
        public static string Describe(ushort nodeId, float x, float z, float refY, float topY, float minY)
        {
            try
            {
                NetManager nm = Singleton<NetManager>.instance;
                if (nm == null) return "noNet";
                NetNode nd = nm.m_nodes.m_buffer[nodeId];
                NetNode.FlagsLong fl = NetNode.GetFlags(nd.m_flags, nd.m_flags2);
                string fs = "";
                if ((fl & NetNode.FlagsLong.Junction) != 0) fs += "J";
                if ((fl & NetNode.FlagsLong.Bend) != 0) fs += "B";
                if ((fl & NetNode.FlagsLong.Middle) != 0) fs += "M";
                if ((fl & NetNode.FlagsLong.End) != 0) fs += "E";
                if (fs.Length == 0) fs = "None";
                string head = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "n{0}[f={1} ho={2} pos={3:F0},{4:F0}]", nodeId, fs, nd.m_heightOffset, nd.m_position.x, nd.m_position.z);
                Patch p = GetPatch(nodeId);
                if (p == null) return head + " noPatch";
                if (!p.valid || p.tris == null || p.verts == null) return head + " invalid(v=" + (p.verts != null ? p.verts.Length : 0) + ")";
                string body = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    " v={0} t={1} bx={2:F0}..{3:F0} bz={4:F0}..{5:F0}", p.verts.Length, p.tris.Length / 3, p.minX, p.maxX, p.minZ, p.maxZ);
                float y;
                if (TrySampleY(nodeId, x, z, refY, topY, minY, out y))
                    return head + body + " hit=" + y.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
                bool inside = x >= p.minX && x <= p.maxX && z >= p.minZ && z <= p.maxZ;
                // nearest surface ignoring the Y window
                float best = float.NaN, bestDelta = float.MaxValue;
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
                string any = float.IsNaN(best) ? "noTri" : best.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
                return head + body + " in=" + (inside ? "1" : "0") + " anyY=" + any;
            }
            catch (Exception e) { return "err:" + e.Message; }
        }

        private static Patch GetPatch(ushort nodeId)
        {
            NetManager nm = Singleton<NetManager>.instance;
            if (nm == null) return null;
            ref NetNode node = ref nm.m_nodes.m_buffer[nodeId];
            if ((node.m_flags & NetNode.Flags.Created) == 0) return null;
            if ((node.m_flags & (NetNode.Flags.Deleted | NetNode.Flags.Collapsed)) != 0) return null;
            NetInfo info = node.Info;
            if (info == null) return null;

            uint sig = ComputeSignature(nodeId, ref node);

            Patch p;
            if (s_cache.TryGetValue(nodeId, out p) && p != null)
            {
                if (p.frame == Time.frameCount && p.built) return p;
                if (p.built && p.info == info && p.signature == sig)
                {
                    p.frame = Time.frameCount;
                    return p;
                }
            }
            else
            {
                p = new Patch { nodeId = nodeId };
                s_cache[nodeId] = p;
                s_order.Add(nodeId);
                while (s_order.Count > MaxCache)
                {
                    s_cache.Remove(s_order[0]);
                    s_order.RemoveAt(0);
                }
            }

            p.info = info;
            p.signature = sig;
            p.valid = false;
            p.built = true;
            p.verts = null;
            p.tris = null;
            p.triBounds = null;
            p.frame = Time.frameCount;
            BuildNode(nodeId, ref node, info, p);
            return p;
        }

        private static void Mix(ref uint h, int v)
        {
            h = (h ^ (uint)v) * 16777619u;
        }

        private static uint ComputeSignature(ushort nodeId, ref NetNode node)
        {
            uint h = 2166136261u;
            Mix(ref h, (int)node.m_flags);
            Mix(ref h, (int)node.m_flags2);
            Mix(ref h, node.m_heightOffset);
            Mix(ref h, node.m_connectCount);
            Mix(ref h, node.m_position.x.GetHashCode());
            Mix(ref h, node.m_position.y.GetHashCode());
            Mix(ref h, node.m_position.z.GetHashCode());
            NetManager nm = Singleton<NetManager>.instance;
            for (int i = 0; i < 8; i++)
            {
                ushort s = node.GetSegment(i);
                Mix(ref h, s);
                if (s == 0) continue;
                NetSegment seg = nm.m_segments.m_buffer[s];
                Mix(ref h, (int)seg.m_flags);
                Mix(ref h, (int)seg.m_buildIndex);
                Mix(ref h, (int)seg.m_modifiedIndex);
                Mix(ref h, seg.m_startNode);
                Mix(ref h, seg.m_endNode);
                NetNode sn = nm.m_nodes.m_buffer[seg.m_startNode];
                Mix(ref h, sn.m_position.x.GetHashCode());
                Mix(ref h, sn.m_position.y.GetHashCode());
                Mix(ref h, sn.m_position.z.GetHashCode());
                NetNode en = nm.m_nodes.m_buffer[seg.m_endNode];
                Mix(ref h, en.m_position.x.GetHashCode());
                Mix(ref h, en.m_position.y.GetHashCode());
                Mix(ref h, en.m_position.z.GetHashCode());
            }
            return h;
        }

        private static bool Finite(Vector3 v)
        {
            return !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsNaN(v.z)
                && !float.IsInfinity(v.x) && !float.IsInfinity(v.y) && !float.IsInfinity(v.z);
        }

        private struct WarpPatch
        {
            public Vector3 left0, left1, left2, left3;
            public Vector3 right0, right1, right2, right3;
            public float scaleX, scaleY;
        }

        private struct FullWarpPatch
        {
            public Vector3 la0, la1, la2, la3;
            public Vector3 ra0, ra1, ra2, ra3;
            public Vector3 lb0, lb1, lb2, lb3;
            public Vector3 rb0, rb1, rb2, rb3;
            public Vector4 meshScale;
            public Vector4 sideScale;
            public Vector3 centerPos;
        }

        private static bool PatchIsFinite(WarpPatch p)
        {
            return Finite(p.left0) && Finite(p.left1) && Finite(p.left2) && Finite(p.left3)
                && Finite(p.right0) && Finite(p.right1) && Finite(p.right2) && Finite(p.right3);
        }

        private static bool FullPatchIsFinite(FullWarpPatch p)
        {
            return Finite(p.la0) && Finite(p.la1) && Finite(p.la2) && Finite(p.la3)
                && Finite(p.ra0) && Finite(p.ra1) && Finite(p.ra2) && Finite(p.ra3)
                && Finite(p.lb0) && Finite(p.lb1) && Finite(p.lb2) && Finite(p.lb3)
                && Finite(p.rb0) && Finite(p.rb1) && Finite(p.rb2) && Finite(p.rb3)
                && Finite(p.centerPos);
        }

        private static bool ReadTemplate(Mesh template, out Vector3[] tv, out int[] tt)
        {
            tv = null; tt = null;
            if (template == null) return false;
            try
            {
                if (!template.isReadable) return false;
                tv = template.vertices;
                tt = template.triangles;
            }
            catch { return false; }
            return tv != null && tt != null && tv.Length > 0 && tt.Length >= 3;
        }

        private static bool AppendWarpedTemplate(List<Vector3> vertices, List<int> triangles, Mesh template, WarpPatch p, bool mirror)
        {
            Vector3[] tv; int[] tt;
            if (!ReadTemplate(template, out tv, out tt)) return false;
            int off = vertices.Count;
            for (int i = 0; i < tv.Length; i++)
            {
                Vector3 tp = tv[i];
                float u = tp.x * p.scaleX + 0.5f;
                float v = tp.z * p.scaleY + 0.5f;
                if (mirror) { u = 1f - u; v = 1f - v; }
                Vector3 left = RoadSurface.Bezier4(p.left0, p.left1, p.left2, p.left3, v);
                Vector3 right = RoadSurface.Bezier4(p.right0, p.right1, p.right2, p.right3, v);
                Vector3 w = left + u * (right - left);
                w.y += tp.y;
                vertices.Add(w);
            }
            for (int i = 0; i < tt.Length; i++) triangles.Add(off + tt[i]);
            return true;
        }

        private static bool AppendWarpedFullTemplate(List<Vector3> vertices, List<int> triangles, Mesh template, FullWarpPatch p)
        {
            Vector3[] tv; int[] tt;
            if (!ReadTemplate(template, out tv, out tt)) return false;
            float msx = p.meshScale.x, msy = p.meshScale.y, msz = p.meshScale.z, msw = p.meshScale.w;
            float ssx = p.sideScale.x, ssy = p.sideScale.y, ssz = p.sideScale.z, ssw = p.sideScale.w;
            Vector3 centerPos = p.centerPos;
            int off = vertices.Count;
            for (int i = 0; i < tv.Length; i++)
            {
                Vector3 tp = tv[i];
                float x = tp.x, y = tp.y;
                float v = tp.z * msy + 0.5f;
                float w = v * 0.5f;
                Vector3 leftA = RoadSurface.Bezier4(p.la0, p.la1, p.la2, p.la3, w);
                Vector3 rightA = RoadSurface.Bezier4(p.ra0, p.ra1, p.ra2, p.ra3, w);
                Vector3 leftB = RoadSurface.Bezier4(p.lb0, p.lb1, p.lb2, p.lb3, w);
                Vector3 rightB = RoadSurface.Bezier4(p.rb0, p.rb1, p.rb2, p.rb3, w);
                float t = Mathf.Clamp((x + 1f) * 0.5f, 0f, 1f);
                float s = t * t * (3f - 2f * t);
                Vector3 right = rightA + s * (rightB - rightA);
                Vector3 left = leftA + s * (leftB - leftA);
                float xs = x * msx;
                float absXs = Mathf.Abs(xs);
                float c1 = Mathf.Clamp(absXs / Mathf.Max(msz, 1e-6f), 0f, 1f);
                float c2 = Mathf.Clamp((absXs - msz) / Mathf.Max(msw, 1e-6f), 0f, 1f);
                float c3 = Mathf.Clamp(absXs - 0.5f, 0f, 1f);
                float sideY = ssx + (x >= 0f ? ssz - ssx : 0f);
                float sideZ = ssy + (y >= -0.31f ? ssw - ssy : 0f);
                float blend = c1 * (0.5f - sideY) + c2 * sideY + c3 * sideZ - absXs;
                float signed = x > 0f ? 1f : (x < 0f ? -1f : 0f);
                float u = signed * (v * v * blend + absXs) + 0.5f;
                Vector3 warped = left + u * (right - left);
                float k = Mathf.Clamp(5f * (w - Mathf.Abs(s - 0.5f) - 0.3f), 0f, 1f);
                float kf = k * k * (3f - 2f * k);
                warped = warped + kf * (centerPos - warped);
                warped.y += y;
                vertices.Add(warped);
            }
            for (int i = 0; i < tt.Length; i++) triangles.Add(off + tt[i]);
            return true;
        }

        private static void BuildNode(ushort nodeId, ref NetNode node, NetInfo info, Patch p)
        {
            try
            {
                NetNode.FlagsLong longFlags = NetNode.GetFlags(node.m_flags, node.m_flags2);
                var verts = new List<Vector3>(512);
                var tris = new List<int>(1024);
                bool built;
                if ((longFlags & NetNode.FlagsLong.Junction) != NetNode.FlagsLong.None)
                    built = BuildJunction(nodeId, ref node, info, verts, tris);
                else if ((longFlags & NetNode.FlagsLong.Bend) != NetNode.FlagsLong.None)
                    built = BuildBend(nodeId, ref node, info, verts, tris);
                else if ((longFlags & NetNode.FlagsLong.End) != NetNode.FlagsLong.None)
                    built = BuildEnd(nodeId, ref node, info, verts, tris);
                else
                    return;
                if (!built || verts.Count == 0 || tris.Count < 3) return;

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
                CHLog.WarnOnce("NodeSurface.Build", "Node surface mesh build failed: " + e.Message);
                p.valid = false;
            }
        }

        // ------------------------------------------------------------------------------
        // Junction: pair patches (directConnect variants) + center patches (full warp)
        // ------------------------------------------------------------------------------

        private static bool BuildJunction(ushort nodeId, ref NetNode node, NetInfo nodeInfo, List<Vector3> vertices, List<int> triangles)
        {
            NetSegment[] segmentBuffer = Singleton<NetManager>.instance.m_segments.m_buffer;
            NetNode.FlagsLong nodeFlags = NetNode.GetFlags(node.m_flags, node.m_flags2);
            int patches = 0;
            Vector3[] deltaDirs = new Vector3[8];

            for (int index1 = 0; index1 < 8; index1++)
            {
                ushort segmentId1 = node.GetSegment(index1);
                if (segmentId1 == 0) continue;
                ref NetSegment segment1 = ref segmentBuffer[segmentId1];
                NetInfo info1 = segment1.Info;
                if (info1 == null) continue;

                Vector3 dir1 = (int)nodeId != (int)segment1.m_startNode ? segment1.m_endDirection : segment1.m_startDirection;
                float maxDot = -1f;

                for (int index2 = 0; index2 < 8; index2++)
                {
                    ushort segmentId2 = node.GetSegment(index2);
                    if (segmentId2 == 0 || segmentId2 == segmentId1) continue;
                    ref NetSegment segment2 = ref segmentBuffer[segmentId2];
                    NetInfo info2 = segment2.Info;
                    if (info2 == null) continue;

                    ItemClass connectionClass1 = info1.GetConnectionClass();
                    ItemClass connectionClass2 = info2.GetConnectionClass();
                    bool compatible =
                        (connectionClass1.m_service == connectionClass2.m_service
                            && (!info1.m_onlySameConnectionGroup && !info2.m_onlySameConnectionGroup
                                || (info1.m_connectGroup & info2.m_connectGroup) != NetInfo.ConnectGroup.None))
                        || (info1.m_nodeConnectGroups & info2.m_connectGroup) != NetInfo.ConnectGroup.None
                        || (info2.m_nodeConnectGroups & info1.m_connectGroup) != NetInfo.ConnectGroup.None;
                    if (!compatible) continue;

                    Vector3 dir2 = (int)nodeId != (int)segment2.m_startNode ? segment2.m_endDirection : segment2.m_startDirection;
                    float dot = dir1.x * dir2.x + dir1.z * dir2.z;
                    if (connectionClass1.m_service == connectionClass2.m_service)
                        maxDot = Mathf.Max(maxDot, dot);

                    if (index2 <= index1) continue;

                    bool direct1 = info1.m_requireDirectRenderers
                        && (info1.m_nodeConnectGroups == NetInfo.ConnectGroup.None
                            || (info1.m_nodeConnectGroups & info2.m_connectGroup) != NetInfo.ConnectGroup.None);
                    bool direct2 = info2.m_requireDirectRenderers
                        && (info2.m_nodeConnectGroups == NetInfo.ConnectGroup.None
                            || (info2.m_nodeConnectGroups & info1.m_connectGroup) != NetInfo.ConnectGroup.None);
                    if (!direct1 && !direct2) continue;

                    float threshold = 0.01f - Mathf.Min(info1.m_maxTurnAngleCos, info2.m_maxTurnAngleCos);
                    if ((double)dot >= (double)threshold) continue;

                    float priority1 = direct1 ? info1.m_netAI.GetNodeInfoPriority(segmentId1, ref segment1) : -100000000f;
                    float priority2 = direct2 ? info2.m_netAI.GetNodeInfoPriority(segmentId2, ref segment2) : -100000000f;
                    bool appended;
                    if (priority1 >= priority2)
                        appended = AppendJunctionPairPatch(nodeId, nodeFlags, ref node, ref segment1, info1, segmentId1, ref segment2, info2, segmentId2, vertices, triangles);
                    else
                        appended = AppendJunctionPairPatch(nodeId, nodeFlags, ref node, ref segment2, info2, segmentId2, ref segment1, info1, segmentId1, vertices, triangles);
                    if (appended) patches++;
                }

                if (node.m_connectCount > 0)
                    deltaDirs[index1] = dir1 * Mathf.Max(2f + maxDot * 2f, info1.m_minCornerOffset * 0.4f);
            }

            Vector3[] centerPositions = new Vector3[8];
            for (int index1 = 0; index1 < 8; index1++)
            {
                ushort segmentId1 = node.GetSegment(index1);
                if (segmentId1 == 0) continue;
                ref NetSegment segment1 = ref segmentBuffer[segmentId1];
                NetInfo info1 = segment1.Info;
                if (info1 == null || !info1.m_requireSegmentRenderers) continue;

                Vector3 centerPos = node.m_position + deltaDirs[index1];
                int partnerCount = 1;
                ushort secondId = 0;
                for (int index2 = 0; index2 < 8; index2++)
                {
                    ushort segmentId2 = node.GetSegment(index2);
                    if (segmentId2 == 0 || segmentId2 == segmentId1) continue;
                    ref NetSegment segment2 = ref segmentBuffer[segmentId2];
                    NetInfo info2 = segment2.Info;
                    if (info2 == null || !info2.m_requireSegmentRenderers) continue;
                    ItemClass connectionClass1 = info1.GetConnectionClass();
                    ItemClass connectionClass2 = info2.GetConnectionClass();
                    bool compatible =
                        (connectionClass1.m_service == connectionClass2.m_service
                            && (!info1.m_onlySameConnectionGroup && !info2.m_onlySameConnectionGroup
                                || (info1.m_connectGroup & info2.m_connectGroup) != NetInfo.ConnectGroup.None))
                        || (info1.m_nodeConnectGroups & info2.m_connectGroup) != NetInfo.ConnectGroup.None
                        || (info2.m_nodeConnectGroups & info1.m_connectGroup) != NetInfo.ConnectGroup.None;
                    if (!compatible) continue;
                    centerPos += deltaDirs[index2];
                    partnerCount++;
                    if (partnerCount == 2) secondId = segmentId2;
                }

                if (partnerCount == 2 && secondId != 0)
                {
                    ref NetSegment segment2 = ref segmentBuffer[secondId];
                    bool start1 = (int)segment1.m_startNode == (int)nodeId;
                    bool start2 = (int)segment2.m_startNode == (int)nodeId;
                    Vector3 pos1, pos2, pos3, pos4;
                    Vector3 dirA, dirB, dirC, dirD;
                    bool smooth;
                    segment1.CalculateCorner(segmentId1, true, start1, false, out pos1, out dirA, out smooth);
                    segment2.CalculateCorner(secondId, true, start2, true, out pos2, out dirB, out smooth);
                    segment1.CalculateCorner(segmentId1, true, start1, true, out pos3, out dirC, out smooth);
                    segment2.CalculateCorner(secondId, true, start2, false, out pos4, out dirD, out smooth);
                    Vector3 mid1, mid2, mid3, mid4;
                    NetSegment.CalculateMiddlePoints(pos1, -dirA, pos2, -dirB, true, true, out mid1, out mid2);
                    NetSegment.CalculateMiddlePoints(pos3, -dirC, pos4, -dirD, true, true, out mid3, out mid4);
                    centerPos = ((pos1 + 3f * mid1 + 3f * mid2 + pos2) * 0.125f + (pos3 + 3f * mid3 + 3f * mid4 + pos4) * 0.125f) * 0.5f;
                }

                centerPos.y = node.m_position.y + node.m_heightOffset * (1f / 64f);
                centerPositions[index1] = centerPos;
            }

            if (nodeInfo.m_requireSegmentRenderers)
            {
                for (int index = 0; index < 8; index++)
                {
                    ushort segmentId = node.GetSegment(index);
                    if (segmentId == 0) continue;
                    NetInfo segmentInfo = segmentBuffer[segmentId].Info;
                    if (segmentInfo == null || !segmentInfo.m_requireSegmentRenderers) continue;
                    if (AppendJunctionCenterPatch(nodeId, nodeFlags, ref node, index, segmentId, centerPositions[index], vertices, triangles))
                        patches++;
                }
            }
            return patches > 0;
        }

        private static bool AppendJunctionPairPatch(ushort nodeId, NetNode.FlagsLong nodeFlags, ref NetNode node,
            ref NetSegment segment1, NetInfo info1, ushort segmentId1,
            ref NetSegment segment2, NetInfo info2, ushort segmentId2,
            List<Vector3> vertices, List<int> triangles)
        {
            if (info1.m_halfWidth <= 0f || info1.m_segmentLength <= 0f) return false;
            if (info2.m_halfWidth <= 0f) return false;

            bool start1 = (int)segment1.m_startNode == (int)nodeId;
            Vector3 cornerPos1, cornerPos2, cornerPos3, cornerPos4;
            Vector3 cornerDir1, cornerDir2, cornerDir3, cornerDir4;
            bool smooth1, smooth2, smooth3, smooth4;
            segment1.CalculateCorner(segmentId1, true, start1, false, out cornerPos1, out cornerDir1, out smooth1);
            segment1.CalculateCorner(segmentId1, true, start1, true, out cornerPos2, out cornerDir2, out smooth2);
            bool start2 = (int)segment2.m_startNode == (int)nodeId;
            segment2.CalculateCorner(segmentId2, true, start2, true, out cornerPos3, out cornerDir3, out smooth3);
            segment2.CalculateCorner(segmentId2, true, start2, false, out cornerPos4, out cornerDir4, out smooth4);
            if (!Finite(cornerPos1) || !Finite(cornerPos2) || !Finite(cornerPos3) || !Finite(cornerPos4)) return false;

            Vector3 widthAdjust = (cornerPos4 - cornerPos3) * (info1.m_halfWidth / info2.m_halfWidth * 0.5f - 0.5f);
            Vector3 leftEnd = cornerPos3 - widthAdjust;
            Vector3 rightEnd = cornerPos4 + widthAdjust;
            Vector3 leftMid1, leftMid2, rightMid1, rightMid2;
            NetSegment.CalculateMiddlePoints(cornerPos1, -cornerDir1, leftEnd, -cornerDir3, true, true, out leftMid1, out leftMid2);
            NetSegment.CalculateMiddlePoints(cornerPos2, -cornerDir2, rightEnd, -cornerDir4, true, true, out rightMid1, out rightMid2);

            WarpPatch patch;
            patch.left0 = cornerPos1; patch.left1 = leftMid1; patch.left2 = leftMid2; patch.left3 = leftEnd;
            patch.right0 = cornerPos2; patch.right1 = rightMid1; patch.right2 = rightMid2; patch.right3 = rightEnd;
            patch.scaleX = 0.5f / info1.m_halfWidth;
            patch.scaleY = 1f / info1.m_segmentLength;
            if (!PatchIsFinite(patch)) return false;

            NetNode.FlagsLong variantFlags = nodeFlags;
            if (((segment1.m_flags | segment2.m_flags) & NetSegment.Flags.Collapsed) != NetSegment.Flags.None)
                variantFlags |= NetNode.FlagsLong.Collapsed;
            if ((int)segment1.m_startNode == (int)nodeId)
                variantFlags |= (segment1.m_flags & NetSegment.Flags.Invert) != NetSegment.Flags.None ? NetNode.FlagsLong.OnSegmentStart : NetNode.FlagsLong.OnSegmentEnd;
            else if ((int)segment1.m_endNode == (int)nodeId)
                variantFlags |= (segment1.m_flags & NetSegment.Flags.Invert) != NetSegment.Flags.None ? NetNode.FlagsLong.OnSegmentEnd : NetNode.FlagsLong.OnSegmentStart;

            NetInfo.Node[] variants = info1.m_nodes;
            if (variants == null || variants.Length == 0) return false;
            bool appended = false;
            for (int i = 0; i < variants.Length; i++)
            {
                NetInfo.Node variant = variants[i];
                if (variant == null || !variant.m_directConnect) continue;
                if (!RoadSurface.ValidLayer(variant.m_layer)) continue;
                if (variant.m_connectGroup != NetInfo.ConnectGroup.None
                    && (variant.m_connectGroup & info2.m_connectGroup & NetInfo.ConnectGroup.AllGroups) == NetInfo.ConnectGroup.None)
                    continue;
                if (!variant.CheckFlags(variantFlags)) continue;
                if (!variant.CheckTags(nodeId, ref node, info2)) continue;
                if (TunnelInterior.IsGeneratedMesh(variant.m_nodeMesh)) continue;
                if (AppendWarpedTemplate(vertices, triangles, variant.m_nodeMesh, patch, false)) appended = true;
            }
            return appended;
        }

        private static bool AppendJunctionCenterPatch(ushort nodeId, NetNode.FlagsLong nodeFlags, ref NetNode node,
            int segmentIndex, ushort segmentId, Vector3 centerPos, List<Vector3> vertices, List<int> triangles)
        {
            NetSegment[] segmentBuffer = Singleton<NetManager>.instance.m_segments.m_buffer;
            ref NetSegment nodeSegment = ref segmentBuffer[segmentId];
            NetInfo info1 = nodeSegment.Info;
            if (info1 == null) return false;
            if (info1.m_halfWidth <= 0f || info1.m_segmentLength <= 0f) return false;

            ItemClass connectionClass1 = info1.GetConnectionClass();
            Vector3 dir1 = (int)nodeId != (int)nodeSegment.m_startNode ? nodeSegment.m_endDirection : nodeSegment.m_startDirection;
            float bestDot1 = -4f, bestDot2 = -4f;
            ushort segmentID1 = 0, segmentID2 = 0;
            for (int index = 0; index < 8; index++)
            {
                ushort other = node.GetSegment(index);
                if (other == 0 || other == segmentId) continue;
                ref NetSegment otherSegment = ref segmentBuffer[other];
                NetInfo info2 = otherSegment.Info;
                if (info2 == null) continue;
                ItemClass connectionClass2 = info2.GetConnectionClass();
                if (!(connectionClass1.m_service == connectionClass2.m_service
                    && (!info1.m_onlySameConnectionGroup && !info2.m_onlySameConnectionGroup
                        || (info1.m_connectGroup & info2.m_connectGroup) != NetInfo.ConnectGroup.None)))
                    continue;
                Vector3 dir2 = (int)nodeId != (int)otherSegment.m_startNode ? otherSegment.m_endDirection : otherSegment.m_startDirection;
                float dot = dir1.x * dir2.x + dir1.z * dir2.z;
                float cross = dir2.z * dir1.x - dir2.x * dir1.z;
                if (cross < 0f)
                {
                    if (dot > bestDot1) { bestDot1 = dot; segmentID1 = other; }
                    float opposed = -2f - dot;
                    if (opposed > bestDot2) { bestDot2 = opposed; segmentID2 = other; }
                }
                else
                {
                    if (dot > bestDot2) { bestDot2 = dot; segmentID2 = other; }
                    float opposed = -2f - dot;
                    if (opposed > bestDot1) { bestDot1 = opposed; segmentID1 = other; }
                }
            }

            bool start1 = (int)nodeSegment.m_startNode == (int)nodeId;
            Vector3 cornerPos1, cornerPos2, cornerDir1, cornerDir2;
            bool smooth;
            nodeSegment.CalculateCorner(segmentId, true, start1, false, out cornerPos1, out cornerDir1, out smooth);
            nodeSegment.CalculateCorner(segmentId, true, start1, true, out cornerPos2, out cornerDir2, out smooth);
            if (!Finite(cornerPos1) || !Finite(cornerPos2)) return false;

            FullWarpPatch patch;
            float pavement = info1.m_pavementWidth / info1.m_halfWidth * 0.5f;
            if (segmentID1 != 0 && segmentID2 != 0)
            {
                float x = pavement, y = 1f;
                float startRatio1 = 0.3f, endRatio1 = 0.3f;
                ref NetSegment segment3 = ref segmentBuffer[segmentID1];
                NetInfo info3 = segment3.Info;
                if (info3 == null) return false;
                bool start2 = (int)segment3.m_startNode == (int)nodeId;
                Vector3 cornerPos3, cornerPos4, cornerDir3, cornerDir4;
                segment3.CalculateCorner(segmentID1, true, start2, true, out cornerPos3, out cornerDir3, out smooth);
                segment3.CalculateCorner(segmentID1, true, start2, false, out cornerPos4, out cornerDir4, out smooth);
                float num6 = info3.m_pavementWidth / info3.m_halfWidth * 0.5f;
                if (bestDot1 > -0.5f && info1.m_pavementWidth > 0f)
                {
                    startRatio1 = Mathf.Clamp(startRatio1 * (2f * num6 / (x + num6)), 0.05f, 0.7f);
                    endRatio1 = Mathf.Clamp(endRatio1 * (2f * x / (x + num6)), 0.05f, 0.7f);
                }
                x = (x + num6) * 0.5f;
                y = 2f * info1.m_halfWidth / (info1.m_halfWidth + info3.m_halfWidth);

                float z = pavement, w = 1f;
                float startRatio2 = 0.3f, endRatio2 = 0.3f;
                ref NetSegment segment4 = ref segmentBuffer[segmentID2];
                NetInfo info4 = segment4.Info;
                if (info4 == null) return false;
                bool start3 = (int)segment4.m_startNode == (int)nodeId;
                Vector3 cornerPos5, cornerPos6, cornerDir5, cornerDir6;
                segment4.CalculateCorner(segmentID2, true, start3, true, out cornerPos5, out cornerDir5, out smooth);
                segment4.CalculateCorner(segmentID2, true, start3, false, out cornerPos6, out cornerDir6, out smooth);
                float num9 = info4.m_pavementWidth / info4.m_halfWidth * 0.5f;
                if (bestDot2 > -0.5f && info1.m_pavementWidth > 0f)
                {
                    startRatio2 = Mathf.Clamp(startRatio2 * (2f * num9 / (z + num9)), 0.05f, 0.7f);
                    endRatio2 = Mathf.Clamp(endRatio2 * (2f * z / (z + num9)), 0.05f, 0.7f);
                }
                z = (z + num9) * 0.5f;
                w = 2f * info1.m_halfWidth / (info1.m_halfWidth + info4.m_halfWidth);

                Vector3 mid1_1, mid2_1, mid1_2, mid2_2, mid1_3, mid2_3, mid1_4, mid2_4;
                NetSegment.CalculateMiddlePoints(cornerPos1, -cornerDir1, cornerPos3, -cornerDir3, true, true, startRatio1, endRatio1, out mid1_1, out mid2_1);
                NetSegment.CalculateMiddlePoints(cornerPos2, -cornerDir2, cornerPos4, -cornerDir4, true, true, startRatio1, endRatio1, out mid1_2, out mid2_2);
                NetSegment.CalculateMiddlePoints(cornerPos1, -cornerDir1, cornerPos5, -cornerDir5, true, true, startRatio2, endRatio2, out mid1_3, out mid2_3);
                NetSegment.CalculateMiddlePoints(cornerPos2, -cornerDir2, cornerPos6, -cornerDir6, true, true, startRatio2, endRatio2, out mid1_4, out mid2_4);

                patch.la0 = cornerPos1; patch.la1 = mid1_1; patch.la2 = mid2_1; patch.la3 = cornerPos3;
                patch.ra0 = cornerPos2; patch.ra1 = mid1_2; patch.ra2 = mid2_2; patch.ra3 = cornerPos4;
                patch.lb0 = cornerPos1; patch.lb1 = mid1_3; patch.lb2 = mid2_3; patch.lb3 = cornerPos5;
                patch.rb0 = cornerPos2; patch.rb1 = mid1_4; patch.rb2 = mid2_4; patch.rb3 = cornerPos6;
                patch.meshScale = new Vector4(0.5f / info1.m_halfWidth, 1f / info1.m_segmentLength, 0.5f - pavement, pavement);
                patch.sideScale = new Vector4(x, y, z, w);
                patch.centerPos = centerPos;
            }
            else
            {
                float radius = info1.m_netAI.GetEndRadius() * 1.33333337f;
                patch.la0 = cornerPos1; patch.la1 = cornerPos1 - cornerDir1 * radius; patch.la2 = cornerPos2 - cornerDir2 * radius; patch.la3 = cornerPos2;
                patch.ra0 = cornerPos2; patch.ra1 = cornerPos2 + cornerDir2 * radius; patch.ra2 = cornerPos1 + cornerDir1 * radius; patch.ra3 = cornerPos1;
                patch.lb0 = cornerPos1; patch.lb1 = cornerPos1 + cornerDir1 * radius; patch.lb2 = cornerPos2 + cornerDir2 * radius; patch.lb3 = cornerPos2;
                patch.rb0 = cornerPos2; patch.rb1 = cornerPos2 - cornerDir2 * radius; patch.rb2 = cornerPos1 - cornerDir1 * radius; patch.rb3 = cornerPos1;
                patch.meshScale = new Vector4(0.5f / info1.m_halfWidth, 1f / info1.m_segmentLength, 0.5f - pavement, pavement);
                patch.sideScale = new Vector4(pavement, 1f, pavement, 1f);
                centerPos.x = (cornerPos1.x + cornerPos2.x) * 0.5f;
                centerPos.z = (cornerPos1.z + cornerPos2.z) * 0.5f;
                patch.centerPos = centerPos;
            }
            if (!FullPatchIsFinite(patch)) return false;

            NetNode.FlagsLong flags2 = nodeFlags;
            if ((nodeSegment.m_flags & NetSegment.Flags.Collapsed) != NetSegment.Flags.None)
            {
                flags2 |= NetNode.FlagsLong.Collapsed;
            }
            else
            {
                int connectedCount = 0;
                for (int index = 0; index < 8; index++) if (node.GetSegment(index) != 0) connectedCount++;
                bool allOthersCollapsed = true;
                for (int index = 0; index < connectedCount; index++)
                {
                    if (index == segmentIndex) continue;
                    if ((segmentBuffer[node.GetSegment(index)].m_flags & NetSegment.Flags.Collapsed) == NetSegment.Flags.None)
                    {
                        allOthersCollapsed = false;
                        break;
                    }
                }
                if (allOthersCollapsed)
                    flags2 = (flags2 & ~NetNode.FlagsLong.Junction) | NetNode.FlagsLong.End | NetNode.FlagsLong.Collapsed;
            }
            if ((int)nodeSegment.m_startNode == (int)nodeId)
                flags2 |= (nodeSegment.m_flags & NetSegment.Flags.Invert) != NetSegment.Flags.None ? NetNode.FlagsLong.OnSegmentEnd : NetNode.FlagsLong.OnSegmentStart;
            else if ((int)nodeSegment.m_endNode == (int)nodeId)
                flags2 |= (nodeSegment.m_flags & NetSegment.Flags.Invert) != NetSegment.Flags.None ? NetNode.FlagsLong.OnSegmentStart : NetNode.FlagsLong.OnSegmentEnd;

            NetInfo.Node[] variants = info1.m_nodes;
            if (variants == null) return false;
            bool appended = false;
            for (int i = 0; i < variants.Length; i++)
            {
                NetInfo.Node variant = variants[i];
                if (variant == null || variant.m_directConnect) continue;
                if (!RoadSurface.ValidLayer(variant.m_layer)) continue;
                if (!variant.CheckFlags(flags2)) continue;
                if (!variant.CheckTags(nodeId, ref node)) continue;
                if (TunnelInterior.IsGeneratedMesh(variant.m_nodeMesh)) continue;
                if (AppendWarpedFullTemplate(vertices, triangles, variant.m_nodeMesh, patch)) appended = true;
            }
            return appended;
        }

        // ------------------------------------------------------------------------------
        // Bend (curve) node: segment templates + directConnect overlays
        // ------------------------------------------------------------------------------

        private static bool BuildBend(ushort nodeId, ref NetNode node, NetInfo info, List<Vector3> vertices, List<int> triangles)
        {
            if (info.m_halfWidth <= 0f || info.m_segmentLength <= 0f) return false;
            NetSegment[] segmentBuffer = Singleton<NetManager>.instance.m_segments.m_buffer;
            NetNode.FlagsLong nodeFlags = NetNode.GetFlags(node.m_flags, node.m_flags2);
            Vector3 cornerPos1 = Vector3.zero, cornerPos2 = Vector3.zero, cornerPos3 = Vector3.zero, cornerPos4 = Vector3.zero;
            Vector3 cornerDir1 = Vector3.zero, cornerDir2 = Vector3.zero, cornerDir3 = Vector3.zero, cornerDir4 = Vector3.zero;
            bool smooth;
            bool firstClaimed = false;
            int segmentCount = 0;
            ushort firstSegmentId = 0, secondSegmentId = 0;

            for (int index = 0; index < 8; index++)
            {
                ushort segmentId = node.GetSegment(index);
                if (segmentId == 0) continue;
                ref NetSegment segment = ref segmentBuffer[segmentId];
                bool isFirst = ++segmentCount == 1;
                bool start = (int)segment.m_startNode == (int)nodeId;
                bool inverted = (segment.m_flags & NetSegment.Flags.Invert) != NetSegment.Flags.None;
                if ((!isFirst && !firstClaimed) || (isFirst && start == inverted))
                {
                    segment.CalculateCorner(segmentId, true, start, false, out cornerPos1, out cornerDir1, out smooth);
                    segment.CalculateCorner(segmentId, true, start, true, out cornerPos2, out cornerDir2, out smooth);
                    firstClaimed = true;
                    firstSegmentId = segmentId;
                }
                else
                {
                    segment.CalculateCorner(segmentId, true, start, true, out cornerPos3, out cornerDir3, out smooth);
                    segment.CalculateCorner(segmentId, true, start, false, out cornerPos4, out cornerDir4, out smooth);
                    secondSegmentId = segmentId;
                }
            }
            if (firstSegmentId == 0 || secondSegmentId == 0) return false;
            if (!Finite(cornerPos1) || !Finite(cornerPos2) || !Finite(cornerPos3) || !Finite(cornerPos4)) return false;

            Vector3 leftMid1, leftMid2, rightMid1, rightMid2;
            NetSegment.CalculateMiddlePoints(cornerPos1, -cornerDir1, cornerPos3, -cornerDir3, true, true, out leftMid1, out leftMid2);
            NetSegment.CalculateMiddlePoints(cornerPos2, -cornerDir2, cornerPos4, -cornerDir4, true, true, out rightMid1, out rightMid2);

            WarpPatch patch;
            patch.left0 = cornerPos1; patch.left1 = leftMid1; patch.left2 = leftMid2; patch.left3 = cornerPos3;
            patch.right0 = cornerPos2; patch.right1 = rightMid1; patch.right2 = rightMid2; patch.right3 = cornerPos4;
            patch.scaleX = 0.5f / info.m_halfWidth;
            patch.scaleY = 1f / info.m_segmentLength;
            if (!PatchIsFinite(patch)) return false;

            bool appended = false;
            NetSegment.Flags bendFlags = info.m_netAI.GetBendFlags(nodeId, ref node);
            NetSegment.Flags2 eventFlags = info.m_netAI.GetEventFlags(nodeId, ref node);
            for (int i = 0; i < 8; i++)
            {
                ushort connectedId = node.GetSegment(i);
                if (connectedId != 0) bendFlags |= segmentBuffer[connectedId].m_flags & NetSegment.Flags.Collapsed;
            }
            if (info.m_segments != null)
            {
                for (int e = 0; e < info.m_segments.Length; e++)
                {
                    NetInfo.Segment entry = info.m_segments[e];
                    bool turnAround;
                    if (!entry.CheckFlags(bendFlags, eventFlags, out turnAround)) continue;
                    if (entry.m_disableBendNodes) continue;
                    if (!RoadSurface.ValidLayer(entry.m_layer)) continue;
                    Mesh template = entry.m_segmentMesh != null ? entry.m_segmentMesh : entry.m_mesh;
                    if (TunnelInterior.IsGeneratedMesh(template)) continue;
                    if (AppendWarpedTemplate(vertices, triangles, template, patch, turnAround)) appended = true;
                }
            }

            ref NetSegment firstSegment = ref segmentBuffer[firstSegmentId];
            ref NetSegment secondSegment = ref segmentBuffer[secondSegmentId];
            NetNode.FlagsLong variantFlags = nodeFlags;
            if (((firstSegment.m_flags | secondSegment.m_flags) & NetSegment.Flags.Collapsed) != NetSegment.Flags.None)
                variantFlags |= NetNode.FlagsLong.Collapsed;
            if ((int)firstSegment.m_startNode == (int)nodeId)
                variantFlags |= (firstSegment.m_flags & NetSegment.Flags.Invert) != NetSegment.Flags.None ? NetNode.FlagsLong.OnSegmentStart : NetNode.FlagsLong.OnSegmentEnd;
            else if ((int)firstSegment.m_endNode == (int)nodeId)
                variantFlags |= (firstSegment.m_flags & NetSegment.Flags.Invert) != NetSegment.Flags.None ? NetNode.FlagsLong.OnSegmentEnd : NetNode.FlagsLong.OnSegmentStart;

            NetInfo.Node[] variants = info.m_nodes;
            if (variants != null)
            {
                for (int i = 0; i < variants.Length; i++)
                {
                    NetInfo.Node variant = variants[i];
                    if (variant == null || !variant.m_directConnect) continue;
                    if (!RoadSurface.ValidLayer(variant.m_layer)) continue;
                    if (variant.m_connectGroup != NetInfo.ConnectGroup.None
                        && (variant.m_connectGroup & info.m_connectGroup & NetInfo.ConnectGroup.AllGroups) == NetInfo.ConnectGroup.None)
                        continue;
                    if (!variant.CheckFlags(variantFlags)) continue;
                    if (TunnelInterior.IsGeneratedMesh(variant.m_nodeMesh)) continue;
                    if (AppendWarpedTemplate(vertices, triangles, variant.m_nodeMesh, patch, false)) appended = true;
                }
            }
            return appended;
        }

        // ------------------------------------------------------------------------------
        // Dead-end (End) node: end-cap fans
        // ------------------------------------------------------------------------------

        private static bool BuildEnd(ushort nodeId, ref NetNode node, NetInfo info, List<Vector3> vertices, List<int> triangles)
        {
            if (info.m_halfWidth <= 0f || info.m_segmentLength <= 0f) return false;
            ushort segmentId = 0;
            for (int index = 0; index < 8; index++)
            {
                ushort connected = node.GetSegment(index);
                if (connected != 0) segmentId = connected;
            }
            if (segmentId == 0) return false;

            ref NetSegment segment = ref Singleton<NetManager>.instance.m_segments.m_buffer[segmentId];
            bool start = (int)segment.m_startNode == (int)nodeId;
            Vector3 cornerPos1, cornerPos2, cornerDir1, cornerDir2;
            bool smooth1, smooth2;
            segment.CalculateCorner(segmentId, true, start, false, out cornerPos1, out cornerDir1, out smooth1);
            segment.CalculateCorner(segmentId, true, start, true, out cornerPos2, out cornerDir2, out smooth2);
            if (!Finite(cornerPos1) || !Finite(cornerPos2)) return false;

            float radius = info.m_netAI.GetEndRadius() * 1.33333337f;
            float pavement = info.m_pavementWidth / info.m_halfWidth * 0.5f;
            NetNode.FlagsLong nodeFlags = NetNode.GetFlags(node.m_flags, node.m_flags2);
            NetInfo.Node[] variants = info.m_nodes;
            if (variants == null) return false;

            if (info.m_requireSegmentRenderers)
            {
                FullWarpPatch patch;
                patch.la0 = cornerPos1; patch.la1 = cornerPos1 - cornerDir1 * radius; patch.la2 = cornerPos2 - cornerDir2 * radius; patch.la3 = cornerPos2;
                patch.ra0 = cornerPos2; patch.ra1 = cornerPos2 + cornerDir2 * radius; patch.ra2 = cornerPos1 + cornerDir1 * radius; patch.ra3 = cornerPos1;
                patch.lb0 = cornerPos1; patch.lb1 = cornerPos1 + cornerDir1 * radius; patch.lb2 = cornerPos2 + cornerDir2 * radius; patch.lb3 = cornerPos2;
                patch.rb0 = cornerPos2; patch.rb1 = cornerPos2 - cornerDir2 * radius; patch.rb2 = cornerPos1 - cornerDir1 * radius; patch.rb3 = cornerPos1;
                patch.meshScale = new Vector4(0.5f / info.m_halfWidth, 1f / info.m_segmentLength, 0.5f - pavement, pavement);
                patch.sideScale = new Vector4(pavement, 1f, pavement, 1f);
                patch.centerPos = node.m_position + new Vector3(0f, node.m_heightOffset * (1f / 64f), 0f);
                if (!FullPatchIsFinite(patch)) return false;
                bool appended = false;
                for (int i = 0; i < variants.Length; i++)
                {
                    NetInfo.Node variant = variants[i];
                    if (variant == null || variant.m_directConnect) continue;
                    if (!RoadSurface.ValidLayer(variant.m_layer)) continue;
                    if (!variant.CheckFlags(nodeFlags)) continue;
                    if (TunnelInterior.IsGeneratedMesh(variant.m_nodeMesh)) continue;
                    if (AppendWarpedFullTemplate(vertices, triangles, variant.m_nodeMesh, patch)) appended = true;
                }
                return appended;
            }

            WarpPatch basic;
            basic.left0 = cornerPos1; basic.left1 = cornerPos1 - cornerDir1 * radius; basic.left2 = cornerPos2 - cornerDir2 * radius; basic.left3 = cornerPos2;
            basic.right0 = cornerPos2; basic.right1 = cornerPos2 + cornerDir2 * radius; basic.right2 = cornerPos1 + cornerDir1 * radius; basic.right3 = cornerPos1;
            basic.scaleX = 0.5f / info.m_halfWidth;
            basic.scaleY = 1f / info.m_segmentLength;
            if (!PatchIsFinite(basic)) return false;
            bool appendedBasic = false;
            for (int i = 0; i < variants.Length; i++)
            {
                NetInfo.Node variant = variants[i];
                if (variant == null || variant.m_directConnect) continue;
                if (!variant.CheckFlags(nodeFlags)) continue;
                if (TunnelInterior.IsGeneratedMesh(variant.m_nodeMesh)) continue;
                if (AppendWarpedTemplate(vertices, triangles, variant.m_nodeMesh, basic, false)) appendedBasic = true;
            }
            return appendedBasic;
        }
    }
}