using System;
using System.Collections.Generic;
using System.Text;
using ColossalFramework;
using UnityEngine;

namespace CityHorizon
{
    public static class GameBridge
    {
        // Helper subclass just to reach ToolBase's protected static RayCast without instantiating anything.
        private class RayHelper : ToolBase
        {
            public static bool Cast(ToolBase.RaycastInput input, out ToolBase.RaycastOutput output)
            {
                return RayCast(input, out output);
            }
        }

        public struct SpawnSpot
        {
            public bool valid;
            public bool onRoad;
            public int reason;      // 0 ok, 1 water, 2 building, 3 no hit
            public Vector3 pos;     // valid spawn point (ground/lane height)
            public Vector3 dir;     // horizontal vehicle forward
            public bool hasRaw;     // a hit position exists even when invalid (for the red ghost)
            public Vector3 rawPos;
        }

        private struct SurfaceHit
        {
            public bool onRoad;
            public float y;
            public Vector3 hitPos;
            public ushort segment;
            public ushort node;
            public float lateral;
            public float laneY;      // analytic lane-bezier height (or raycast height if no lane)
            public float meshY;      // rendered segment-mesh height, NaN if not sampled
            public bool meshUsed;
            public float nodeY;      // rendered node-mesh height, NaN if not sampled
            public bool nodeUsed;
            public bool laneClamped; // lane height came from a node-corner (clamped) lane endpoint
            public ushort rawSeg;    // raycast seeds (diagnostics only)
            public ushort rawNode;
            public float rawY;
            public bool rawHit;
        }

        private static ToolBase.RaycastService RoadService()
        {
            return new ToolBase.RaycastService(ItemClass.Service.Road, ItemClass.SubService.None, ItemClass.Layer.Default);
        }

        private static ToolBase.RaycastService NoneService()
        {
            return new ToolBase.RaycastService(ItemClass.Service.None, ItemClass.SubService.None, ItemClass.Layer.Default);
        }

        private static ToolBase.RaycastService AllLayersService()
        {
            return new ToolBase.RaycastService(ItemClass.Service.None, ItemClass.SubService.None, ItemClass.Layer.None);
        }

        private static ToolBase.RaycastService GroundRoadService()
        {
            // Ground-level road networks only (no elevated/underground decks)
            return new ToolBase.RaycastService(ItemClass.Service.Road, ItemClass.SubService.None, ItemClass.Layer.Default);
        }

        private static Camera s_mainCam;

        /// <summary>
        /// Cached main camera. Camera.main performs a tag search (and allocates in Unity 5.6) on
        /// every call, so per-frame code paths must use this instead. The game's CameraController
        /// already owns the active map camera; Camera.main is only a fallback.
        /// </summary>
        public static Camera MainCamera
        {
            get
            {
                try
                {
                    CameraController cc = ToolsModifierControl.cameraController;
                    if (cc != null && cc.m_camera != null)
                    {
                        s_mainCam = cc.m_camera;
                        return s_mainCam;
                    }
                }
                catch { }
                if (s_mainCam != null) return s_mainCam;
                try { s_mainCam = Camera.main; } catch { s_mainCam = null; }
                return s_mainCam;
            }
        }

        // ------------------------------------------------------------------------------------
        // Terrain / road surface queries
        // ------------------------------------------------------------------------------------

        private static float s_lastGoodTerrainY = float.NaN;

        public static float SampleTerrainY(float x, float z, float fallback)
        {
            try
            {
                TerrainManager tm = Singleton<TerrainManager>.instance;
                if (tm != null)
                {
                    // The Vector3 overload converts world XZ into the terrain's internal 4x grid + offset;
                    // the float overload expects internal detail coordinates and would return garbage for world XZ.
                    // SampleDetailHeight (bilinear on the 4 m detail grid) is what the terrain mesh itself
                    // renders. The *Smooth (Catmull-Rom) variant overshoots on convex slopes/banks and made
                    // wheels sink into grassy hills, so contact uses the exact rendered surface.
                    float h = tm.SampleDetailHeight(new Vector3(x, 0f, z));
                    if (!float.IsNaN(h) && !float.IsInfinity(h))
                    {
                        s_lastGoodTerrainY = h;
                        return h;
                    }
                    // Detail sampling failed for some reason: fall back to the coarse 16 m grid
                    // (always valid), NEVER to the caller's current height -- returning the car's
                    // own altitude as "ground" creates a self-locking hover.
                    float h2 = tm.SampleRawHeightSmooth(new Vector3(x, 0f, z));
                    if (!float.IsNaN(h2) && !float.IsInfinity(h2))
                    {
                        s_lastGoodTerrainY = h2;
                        return h2;
                    }
                }
            }
            catch { }
            if (!float.IsNaN(s_lastGoodTerrainY)) return s_lastGoodTerrainY;
            return fallback;
        }

        /// <summary>
        /// Finds the nearest lane centerline on a road segment, skipping LaneType.None lanes
        /// (dummy/decorative) and the end points of pedestrian lanes (node caps). Lane choice is
        /// by horizontal (XZ) distance so a probe slightly above/below the road cannot be pulled
        /// onto a neighbouring lane. The returned lane carries its own half-width so callers can
        /// tell whether a point is actually on that lane or metres away over grass.
        /// </summary>
        private static bool TryLaneSurface(ushort segmentId, float x, float z, float refY,
            out float laneY, out float lateral, out float laneHalfW, out float laneOffset)
        {
            laneY = refY;
            lateral = float.MaxValue;
            laneHalfW = 1.75f;
            laneOffset = 0.5f;
            if (segmentId == 0) return false;
            try
            {
                NetManager nm = Singleton<NetManager>.instance;
                if (nm == null) return false;
                NetSegment seg = nm.m_segments.m_buffer[segmentId];
                if ((seg.m_flags & (NetSegment.Flags.Deleted | NetSegment.Flags.Collapsed)) != 0) return false;
                if ((seg.m_flags & NetSegment.Flags.Created) == 0) return false;
                NetInfo segInfo = seg.Info;
                if (segInfo == null) return false;
                // invisible net (no segment renderer) is not a drivable surface
                if (!segInfo.m_requireSegmentRenderers) return false;
                NetInfo.Lane[] lanes = segInfo.m_lanes;
                if (lanes == null || lanes.Length == 0) return false;

                uint laneId = seg.m_lanes;
                int index = 0;
                bool found = false;
                float bestScore = float.MaxValue;
                float bestLat = float.MaxValue;
                Vector3 probe = new Vector3(x, refY, z);

                while (laneId != 0 && index < lanes.Length)
                {
                    NetInfo.Lane lane = lanes[index];
                    if (lane != null && lane.m_laneType != NetInfo.LaneType.None)
                    {
                        Vector3 lp;
                        float lo;
                        nm.m_lanes.m_buffer[laneId].GetClosestPosition(probe, out lp, out lo);
                        bool pedestrian = (lane.m_laneType & NetInfo.LaneType.Pedestrian) != 0;
                        bool atEnd = lo <= 0.0005f || lo >= 0.9995f;
                        if (!(pedestrian && atEnd))
                        {
                            float dx = lp.x - x, dz = lp.z - z;
                            float d = Mathf.Sqrt(dx * dx + dz * dz);
                            // Prefer real driving lanes; pedestrian/parking-only lanes are a fallback.
                            float penalty = (lane.m_laneType & NetInfo.LaneType.Vehicle) != 0 ? 0f : 1.5f;
                            float score = d + penalty;
                            if (score < bestScore)
                            {
                                bestScore = score;
                                bestLat = d;
                                laneY = lp.y;
                                laneHalfW = Mathf.Max(0.5f, lane.m_width * 0.5f);
                                laneOffset = lo;
                                found = true;
                            }
                        }
                    }
                    laneId = nm.m_lanes.m_buffer[laneId].m_nextLane;
                    index++;
                }
                if (!found || float.IsNaN(laneY)) return false;
                lateral = bestLat;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static ushort FindNearestNodeSegment(ushort nodeId, Vector3 pos)
        {
            if (nodeId == 0) return 0;
            try
            {
                NetManager nm = Singleton<NetManager>.instance;
                if (nm == null) return 0;
                float best = float.MaxValue;
                ushort bestSeg = 0;
                for (int i = 0; i < 8; i++)
                {
                    ushort s = nm.m_nodes.m_buffer[nodeId].GetSegment(i);
                    if (s == 0) continue;
                    float laneY, lateral, laneHalfW, laneOffset;
                    if (!TryLaneSurface(s, pos.x, pos.z, pos.y, out laneY, out lateral, out laneHalfW, out laneOffset)) continue;
                    if (lateral > laneHalfW + 1.2f) continue;
                    float score = lateral + Mathf.Abs(laneY - pos.y) * 0.5f;
                    if (score < best)
                    {
                        best = score;
                        bestSeg = s;
                    }
                }
                return bestSeg;
            }
            catch { return 0; }
        }

        private static bool SegmentsAdjacent(ushort a, ushort b)
        {
            if (a == 0 || b == 0) return false;
            try
            {
                NetManager nm = Singleton<NetManager>.instance;
                if (nm == null) return false;
                NetSegment sa = nm.m_segments.m_buffer[a];
                NetSegment sb = nm.m_segments.m_buffer[b];
                return sa.m_startNode == sb.m_startNode || sa.m_startNode == sb.m_endNode
                    || sa.m_endNode == sb.m_startNode || sa.m_endNode == sb.m_endNode;
            }
            catch { return false; }
        }

        /// <summary>
        /// Samples rendered node surfaces (junction / bend / end patches) near the probe.
        /// Candidates: the node the raycast actually hit, plus the start/end nodes of the hit
        /// segment when they are close enough for their patch to cover the probe.
        /// </summary>
        // Vertical window (relative to the lane / raycast reference) used when sampling rendered
        // road meshes. The rendered asphalt normally sits within a few centimetres of the lane
        // bezier (proven by centre samples: |meshY - laneY| <= 0.03 m on every prefab), but the
        // raw raycast hit ("hy") is the analytic centreline WITHOUT NetNode.m_heightOffset and
        // can sit up to 1 m below the rendered surface. Keeping enough headroom here lets the
        // real mesh win even when the lane reference is missing or clamped at a junction corner.
        private const float MeshWindowUp = 1.20f;
        private const float MeshWindowDown = 1.10f;
        // Junction / bend node patches tilt between the (clipped) corner heights, so their centre
        // can sit up to ~1.5 m away from the corner-clamped lane reference on steep interchanges.
        private const float NodeWindowUp = 1.80f;
        private const float NodeWindowDown = 1.50f;

        private static bool TryNodeSurface(ushort hitNode, ushort segId, float x, float z, float baseY, out float nodeY)
        {
            return TryNodeSurface(hitNode, segId, x, z, baseY, NodeWindowUp, NodeWindowDown, out nodeY);
        }

        private static bool TryNodeSurface(ushort hitNode, ushort segId, float x, float z, float baseY,
            float winUp, float winDown, out float nodeY)
        {
            nodeY = float.NaN;
            try
            {
                NetManager nm = Singleton<NetManager>.instance;
                if (nm == null) return false;
                // Pick the candidate node whose rendered surface is CLOSEST to the lane reference
                // (never "highest": elevated node templates also contain barrier/kerb geometry).
                float best = float.NaN;
                float bestDelta = float.MaxValue;
                ushort n1 = 0, n2 = 0;
                if (segId != 0)
                {
                    NetSegment seg = nm.m_segments.m_buffer[segId];
                    n1 = seg.m_startNode;
                    n2 = seg.m_endNode;
                }
                for (int c = 0; c < 3; c++)
                {
                    ushort nid = c == 0 ? hitNode : (c == 1 ? n1 : n2);
                    if (nid == 0) continue;
                    if (c > 0 && nid == hitNode) continue;
                    Vector3 np = nm.m_nodes.m_buffer[nid].m_position;
                    float dx = np.x - x, dz = np.z - z;
                    if (c > 0 && dx * dx + dz * dz > 70f * 70f) continue;
                    float ny;
                    if (NodeSurface.TrySampleY(nid, x, z, baseY, baseY + winUp, baseY - winDown, out ny))
                    {
                        float delta = Mathf.Abs(ny - baseY);
                        if (delta < bestDelta) { bestDelta = delta; best = ny; }
                    }
                }
                if (float.IsNaN(best)) return false;
                nodeY = best;
                return true;
            }
            catch { return false; }
        }

        // ---- Local surface sampling (rendered mesh / node patch → local lane → terrain) ---------
        // Ground heights are sampled around the CAR's own height (refY ≈ wheel contact + 0.3-0.5 m)
        // instead of anchoring on a lane corner near the raycast hit. That anchor was the source of
        // the remaining hops:
        //   * "hy" from ToolBase.RayCast is a coarse centreline (no NetNode.m_heightOffset, plus the
        //     prefab raycast height) -> 0.4-1.0 m off at height-offset nodes (ho=64);
        //   * the nearest lane point of a segment can be CLAMPED at a far junction corner metres
        //     away and at a totally different deck height (long curved ramps / interchanges);
        //   * a parallel carriageway / ramp can be hit by the raycast while the car is actually on
        //     the neighbouring segment.
        // RoadSurface / NodeSurface coverage tests are exact footprint tests of the RENDERED
        // geometry, so we explore the raycast hit's local neighbourhood and collect what really
        // covers the probe (closest to refY): this is continuous across segment seams.
        private const float SurfWinUp = 1.30f;      // surface may sit this far above the car root
        private const float SurfWinDown = 3.00f;    // ... or this far below (landing / droop)
        private const float NodeWin2Up = 1.90f;
        private const float NodeWin2Down = 3.20f;
        private const float LaneHeightGate = 1.25f; // a local lane reference must agree with car height
        private const float LaneLatSlack = 2.5f;    // ... and be near its road corridor

        private static readonly List<ushort> s_candSegs = new List<ushort>(16);
        private static readonly List<ushort> s_candNodes = new List<ushort>(8);

        private static SurfaceHit NewHit(float x, float y, float z)
        {
            SurfaceHit r = new SurfaceHit();
            r.onRoad = false;
            r.y = float.NaN;
            r.segment = 0;
            r.node = 0;
            r.hitPos = new Vector3(x, y, z);
            r.lateral = float.MaxValue;
            r.laneY = float.NaN;
            r.meshY = float.NaN;
            r.meshUsed = false;
            r.nodeY = float.NaN;
            r.nodeUsed = false;
            r.laneClamped = false;
            r.rawSeg = 0;
            r.rawNode = 0;
            r.rawY = float.NaN;
            r.rawHit = false;
            return r;
        }

        private static void AddCandSeg(NetManager nm, ushort segId, float px, float pz, bool force)
        {
            if (segId == 0) return;
            for (int i = 0; i < s_candSegs.Count; i++)
                if (s_candSegs[i] == segId) return;
            NetSegment seg = nm.m_segments.m_buffer[segId];
            if ((seg.m_flags & (NetSegment.Flags.Created | NetSegment.Flags.Deleted | NetSegment.Flags.Collapsed)) != NetSegment.Flags.Created) return;
            NetInfo info = seg.Info;
            if (info == null || !info.m_requireSegmentRenderers) return;
            if (!force)
            {
                // cheap AABB prune: the rendered segment template cannot cover far-away probes
                Vector3 mn = seg.m_bounds.min, mx = seg.m_bounds.max;
                if (px < mn.x - 4f || px > mx.x + 4f || pz < mn.z - 4f || pz > mx.z + 4f) return;
            }
            if (s_candSegs.Count < 20) s_candSegs.Add(segId);
        }

        private static void AddCandNode(NetManager nm, ushort nodeId, float px, float pz, bool force)
        {
            if (nodeId == 0) return;
            for (int i = 0; i < s_candNodes.Count; i++)
                if (s_candNodes[i] == nodeId) return;
            NetNode nd = nm.m_nodes.m_buffer[nodeId];
            if ((nd.m_flags & (NetNode.Flags.Created | NetNode.Flags.Deleted | NetNode.Flags.Collapsed)) != NetNode.Flags.Created) return;
            if (!force)
            {
                float dx = nd.m_position.x - px, dz = nd.m_position.z - pz;
                if (dx * dx + dz * dz > 55f * 55f) return;
            }
            if (s_candNodes.Count < 8) s_candNodes.Add(nodeId);
        }

        /// <summary>Collects the local road neighbourhood of a seed segment/node around (px,pz).</summary>
        private static void CollectCandidates(ushort seedSeg, ushort seedNode, float px, float pz)
        {
            s_candSegs.Clear();
            s_candNodes.Clear();
            NetManager nm = Singleton<NetManager>.instance;
            if (nm == null) return;
            AddCandSeg(nm, seedSeg, px, pz, true);
            AddCandNode(nm, seedNode, px, pz, true);
            // Expand seed -> sibling segments -> their nodes -> their segments ... until nothing
            // new is added. The expansion must be identical whether the raycast seeded a segment
            // (seedNode == 0) or a node: a highway 'Middle' node has NO node template, and a probe
            // several metres before it is covered only by the PRECEDING segment's template. The old
            // single pass snapshotted the node list before the seed node was added, so a
            // segment-only seed missed that preceding segment and fell through to the clamped-lane
            // fallback, which returns the node height up the slope ahead (0.05-0.1 m on a gentle
            // grade, 0.5-0.8 m on ramps) -> the car hopped at every highway node.
            for (int pass = 0; pass < 3; pass++)
            {
                int n0 = s_candNodes.Count;
                for (int i = 0; i < n0; i++)
                {
                    NetNode nd = nm.m_nodes.m_buffer[s_candNodes[i]];
                    for (int k = 0; k < 8; k++) AddCandSeg(nm, nd.GetSegment(k), px, pz, false);
                }
                int s0 = s_candSegs.Count;
                for (int i = 0; i < s0; i++)
                {
                    NetSegment sg = nm.m_segments.m_buffer[s_candSegs[i]];
                    AddCandNode(nm, sg.m_startNode, px, pz, false);
                    AddCandNode(nm, sg.m_endNode, px, pz, false);
                }
                if (s_candSegs.Count == s0 && s_candNodes.Count == n0) break;
            }
        }

        /// <summary>Diagnostic only: dumps the current candidate set and why sampling missed.</summary>
        private static string DescribeCandidates(float x, float z, float refY)
        {
            var sb = new StringBuilder(256);
            NetManager nm = Singleton<NetManager>.instance;
            if (nm == null) return "noNet";
            float topM = refY + SurfWinUp, minM = refY - SurfWinDown;
            float topN = refY + NodeWin2Up, minN = refY - NodeWin2Down;
            for (int i = 0; i < s_candSegs.Count; i++)
            {
                ushort id = s_candSegs[i];
                NetSegment sg = nm.m_segments.m_buffer[id];
                string nmStr = sg.Info != null ? sg.Info.name : "?";
                string mesh = RoadSurface.DescribeMiss(id, x, z, refY, topM, minM);
                float ly = float.NaN, lat = 0f, half = 0f, off = 0f;
                TryLaneSurface(id, x, z, refY, out ly, out lat, out half, out off);
                sb.Append(" seg").Append(id).Append(" '").Append(nmStr).Append("' mesh=").Append(mesh);
                sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, " laneY={0:F2} lat={1:F1} half={2:F1} off={3:F2};", ly, lat, half, off);
            }
            for (int i = 0; i < s_candNodes.Count; i++)
            {
                sb.Append(' ').Append(NodeSurface.Describe(s_candNodes[i], x, z, refY, topN, minN)).Append(';');
            }
            return sb.ToString();
        }

        private static char SurfaceChar(SurfaceHit h)
        {
            if (h.meshUsed) return 'M';
            if (h.nodeUsed) return 'N';
            if (h.laneClamped) return 'K';
            return 'L';
        }

        private static void FillLaneDiag(ref SurfaceHit r, float x, float z, float refY)
        {
            r.laneY = r.y;
            if (r.segment == 0) return;
            float ly, lat, half, off;
            if (TryLaneSurface(r.segment, x, z, refY, out ly, out lat, out half, out off))
            {
                r.laneY = ly;
                r.lateral = lat;
            }
        }

        /// <summary>
        /// Samples the best road surface covering (x,z) among the candidates already collected by
        /// CollectCandidates: rendered segment mesh / rendered node patch (whichever is closest to
        /// refY), otherwise a genuinely LOCAL lane bezier (near the probe AND at the car's height).
        /// </summary>
        private static bool SampleRoadCandidates(float x, float z, float refY, out SurfaceHit r)
        {
            r = NewHit(x, refY, z);
            float meshBest = float.NaN, nodeBest = float.NaN;
            float meshDelta = float.MaxValue, nodeDelta = float.MaxValue;
            ushort meshSeg = 0, nodeId = 0;
            float topM = refY + SurfWinUp, minM = refY - SurfWinDown;
            float topN = refY + NodeWin2Up, minN = refY - NodeWin2Down;
            for (int i = 0; i < s_candSegs.Count; i++)
            {
                float my;
                if (RoadSurface.TrySampleY(s_candSegs[i], x, z, refY, topM, minM, out my))
                {
                    float d = Mathf.Abs(my - refY);
                    if (d < meshDelta) { meshDelta = d; meshBest = my; meshSeg = s_candSegs[i]; }
                }
            }
            for (int i = 0; i < s_candNodes.Count; i++)
            {
                float ny;
                if (NodeSurface.TrySampleY(s_candNodes[i], x, z, refY, topN, minN, out ny))
                {
                    float d = Mathf.Abs(ny - refY);
                    if (d < nodeDelta) { nodeDelta = d; nodeBest = ny; nodeId = s_candNodes[i]; }
                }
            }
            bool hasMesh = !float.IsNaN(meshBest);
            bool hasNode = !float.IsNaN(nodeBest);
            if (hasMesh || hasNode)
            {
                r.onRoad = true;
                if (hasMesh && (!hasNode || meshDelta <= nodeDelta + 0.03f))
                {
                    r.meshUsed = true; r.meshY = meshBest; r.y = meshBest; r.segment = meshSeg;
                }
                else
                {
                    r.nodeUsed = true; r.nodeY = nodeBest; r.y = nodeBest; r.node = nodeId;
                    NetManager nm2 = Singleton<NetManager>.instance;
                    if (nm2 != null)
                    {
                        for (int i = 0; i < s_candSegs.Count; i++)
                        {
                            NetSegment sg = nm2.m_segments.m_buffer[s_candSegs[i]];
                            if (sg.m_startNode == nodeId || sg.m_endNode == nodeId) { r.segment = s_candSegs[i]; break; }
                        }
                    }
                }
                FillLaneDiag(ref r, x, z, refY);
                return true;
            }

            // Lane bezier: only a lane that agrees with the car's height.
            //  a) LOCAL lane: the closest lane point is within this road corridor;
            //  b) NODE-CORNER lane: at a clipped junction/bend node the segment templates stop
            //     ~10 m before the node, so the closest lane point is CLAMPED at the lane's node
            //     endpoint (offset 0/1). Lane beziers are built from the same clipped corners
            //     (incl. node height offset), so the endpoint height IS the junction deck height
            //     at that node. Blend the two closest clamped endpoints by distance (continuous)
            //     and require the car's height to agree (rejects ramps at another deck height).
            float bestLat = float.MaxValue;
            ushort laneSeg = 0;
            float laneY = float.NaN, latB = 0f;
            float clampW = 0f, clampY = 0f, clampLat = float.MaxValue;
            ushort clampSeg = 0;
            for (int i = 0; i < s_candSegs.Count; i++)
            {
                float ly, lat, half, off;
                if (!TryLaneSurface(s_candSegs[i], x, z, refY, out ly, out lat, out half, out off)) continue;
                if (Mathf.Abs(ly - refY) > LaneHeightGate) continue;
                if (lat <= half + LaneLatSlack)
                {
                    if (lat < bestLat) { bestLat = lat; laneSeg = s_candSegs[i]; laneY = ly; latB = lat; }
                }
                else if ((off <= 0.0025f || off >= 0.9975f) && lat <= 14f && Mathf.Abs(ly - refY) <= 0.90f)
                {
                    float w = 1f / (lat * lat + 0.25f);
                    clampW += w;
                    clampY += ly * w;
                    if (lat < clampLat) { clampLat = lat; clampSeg = s_candSegs[i]; }
                }
            }
            if (laneSeg != 0)
            {
                r.onRoad = true; r.y = laneY; r.laneY = laneY; r.segment = laneSeg; r.lateral = latB;
                return true;
            }
            if (clampSeg != 0 && clampW > 0f)
            {
                float cy = clampY / clampW;
                r.onRoad = true; r.laneClamped = true; r.y = cy; r.laneY = cy; r.segment = clampSeg; r.lateral = clampLat;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Downward probe for a road surface within a vertical window. The raycast only DISCOVERS
        /// the local road (its segment/node ids are seeds; its raw hit height hy is a last-resort
        /// fallback): the actual height comes from the rendered-surface reconstruction sampled
        /// around the car's own height (refY).
        /// </summary>
        private static SurfaceHit CastRoadDown(float x, float z, float topY, float length, float minY, float maxY)
        {
            return CastRoadDownAt(x, z, topY - 1.25f, topY, length, minY, maxY);
        }

        private static SurfaceHit CastRoadDownAt(float x, float z, float refY, float topY, float length, float minY, float maxY)
        {
            SurfaceHit r = NewHit(x, z, topY);
            try
            {
                ToolBase.RaycastInput input = new ToolBase.RaycastInput(new Ray(new Vector3(x, topY, z), Vector3.down), length);
                input.m_ignoreTerrain = true;
                input.m_netService = RoadService();
                input.m_netService2 = NoneService();
                input.m_ignoreNodeFlags = NetNode.Flags.Deleted | NetNode.Flags.Collapsed;
                input.m_ignoreSegmentFlags = NetSegment.Flags.Deleted | NetSegment.Flags.Collapsed | NetSegment.Flags.Flooded;

                ToolBase.RaycastOutput output;
                if (!RayHelper.Cast(input, out output)) return r;
                if (output.m_netSegment == 0 && output.m_netNode == 0) return r;

                float hy = output.m_hitPos.y;
                if (float.IsNaN(hy) || hy < minY || hy > maxY) return r;

                ushort seg0 = output.m_netSegment;
                ushort node0 = output.m_netNode;
                if (seg0 != 0)
                {
                    NetInfo hitInfo = Singleton<NetManager>.instance.m_segments.m_buffer[seg0].Info;
                    if (hitInfo != null && !hitInfo.m_requireSegmentRenderers)
                        return r; // invisible net: ignore it entirely
                }

                // 1) Rendered-surface coverage around the raycast seed (exact, height-consistent).
                CollectCandidates(seg0, node0, x, z);
                SurfaceHit loc;
                if (SampleRoadCandidates(x, z, refY, out loc))
                {
                    loc.hitPos = new Vector3(x, loc.y, z);
                    loc.rawSeg = seg0; loc.rawNode = node0; loc.rawY = hy; loc.rawHit = true;
                    return loc;
                }

                // 2) Last resort: the raw raycast height, but only when it agrees with the car's
                //    height (a coarse centreline hit far below an airborne car is not ground).
                if (Mathf.Abs(hy - refY) <= 2.0f)
                {
                    r.onRoad = true;
                    r.y = hy;
                    r.segment = seg0;
                    r.node = node0;
                    r.rawSeg = seg0; r.rawNode = node0; r.rawY = hy; r.rawHit = true;
                    FillLaneDiag(ref r, x, z, refY);
                    r.y = hy;
                    return r;
                }
                return r;
            }
            catch (Exception e)
            {
                CHLog.WarnOnce("CastRoadDown", "Road raycast failed: " + e.Message);
                return r;
            }
        }

        /// <summary>Legacy-compatible single-point ground query (used for reset / respawn).</summary>
        public static bool TrySampleRoadY(float x, float z, float referenceY, out float roadY)
        {
            SurfaceHit hit = CastRoadDownAt(x, z, referenceY, referenceY + 1.25f, 12f, referenceY - 11.5f, referenceY + 2.2f);
            if (hit.onRoad)
            {
                roadY = hit.y;
                return true;
            }
            roadY = referenceY;
            return false;
        }

        public static float SampleGroundY(float x, float z, float referenceY, out bool onRoad)
        {
            float roadY;
            if (TrySampleRoadY(x, z, referenceY, out roadY))
            {
                onRoad = true;
                return roadY;
            }
            onRoad = false;
            return SampleTerrainY(x, z, referenceY);
        }

        /// <summary>
        /// Samples the ground under the car as ONE coherent local surface:
        ///  - the center probe identifies the road segment the car is on;
        ///  - every wheel then uses that same segment: the *rendered* segment-mesh surface when
        ///    available (exact cross-section), otherwise the lane bezier, otherwise terrain;
        ///  - the four wheel contact heights are fitted to a slope-limited plane (the center
        ///    sample never biases the plane, which is what used to bury wheels on convex hills).
        /// </summary>
        // Scratch buffers reused by the once-per-frame ground fit (main thread only). Allocating
        // these arrays per call produced ~10 short-lived heap objects every driving frame.
        private static readonly float[] s_gpx = new float[5];
        private static readonly float[] s_gpz = new float[5];
        private static readonly float[] s_gpy = new float[5];
        private static readonly bool[] s_gOnRoad = new bool[5];
        private static readonly char[] s_gSrc = new char[5];
        private static readonly bool[] s_gUse = new bool[5];
        private static readonly float[] s_gMedian = new float[4];
        private static readonly int[] s_gFitIdx = new int[5];
        private static readonly float[] s_groundRoadRadii = { 3f, 6f, 10f, 14f, 20f, 27f, 35f, 45f, 56f };

        public static void BuildGroundInfo(PlayerVehicle v, GroundInfo info)
        {
            if (v == null || info == null) return;
            float refY = v.Position.y;
            float cx, cz;
            v.GetCenterXZ(out cx, out cz);

            float[] px = s_gpx;
            float[] pz = s_gpz;
            float[] py = s_gpy;
            bool[] onRoad = s_gOnRoad;
            char[] src = s_gSrc;
            int wc = v.WheelCount;
            for (int i = 0; i < wc; i++) v.GetWheelXZ(i, out px[i], out pz[i]);
            px[4] = cx;
            pz[4] = cz;
            for (int i = 0; i < 5; i++) src[i] = '?';
            for (int i = wc; i < 4; i++) { py[i] = float.NaN; onRoad[i] = false; }

            // Center sample first: identifies the surface the car is actually on.
            float now = Time.realtimeSinceStartup;
            SurfaceHit center = CastRoadDownAt(cx, cz, refY, refY + 1.25f, 12f, refY - 11.5f, refY + 2.2f);
            bool centerReal = center.onRoad;
            if (centerReal && (center.segment != 0 || center.node != 0))
            {
                // Only a REAL hit may extend the "last road" memory. (The held fallback below must
                // never refresh it: a self-renewing hold pinned the car to the last road's height
                // forever after leaving it -> hovered in mid-air.)
                s_lastRoadSeg = center.segment;
                s_lastRoadNode = center.node;
                s_lastRoadTime = now;
                s_lastRoadX = cx;
                s_lastRoadZ = cz;
            }
            // Hold the last known road for a FEW FRAMES if the centre probe momentarily misses
            // (e.g. a RayCast hole): flipping to terrain metres below an elevated deck for one
            // frame and back is a classic source of sudden launches. Bounded strictly: short
            // window, only right above the last real hit, and the sampled surface must agree
            // with the car's current height.
            else if ((s_lastRoadSeg != 0 || s_lastRoadNode != 0) && now - s_lastRoadTime < 0.25f)
            {
                float hdx = cx - s_lastRoadX, hdz = cz - s_lastRoadZ;
                if (hdx * hdx + hdz * hdz <= 16f)
                {
                    CollectCandidates(s_lastRoadSeg, s_lastRoadNode, cx, cz);
                    SurfaceHit h;
                    if (SampleRoadCandidates(cx, cz, refY, out h) && Mathf.Abs(h.y - refY) <= 1.25f)
                    {
                        h.hitPos = new Vector3(cx, h.y, cz);
                        center = h;
                    }
                }
            }
            ushort anchorSeg = center.onRoad ? center.segment : (ushort)0;
            ushort anchorNode = center.onRoad ? center.node : (ushort)0;
            float anchorY = center.onRoad ? center.y : 0f;
            bool centerOnRoad = center.onRoad;
            // Wheels sample the same local road neighbourhood as the centre.
            if (anchorSeg != 0 || anchorNode != 0) CollectCandidates(anchorSeg, anchorNode, cx, cz);

            for (int i = 0; i < 5; i++)
            {
                if (i != 4 && i >= wc)
                {
                    py[i] = float.NaN;
                    onRoad[i] = false;
                    src[i] = '-';
                    continue;
                }
                float y = refY;
                bool road = false;
                char s = '?';

                if (i == 4)
                {
                    if (center.onRoad)
                    {
                        y = center.y;
                        road = true;
                        s = SurfaceChar(center);
                    }
                    else
                    {
                        y = SampleTerrainY(cx, cz, refY);
                        road = false;
                        s = 'T';
                    }
                }
                else
                {
                    bool ok = false;
                    // While the car centre is on a road: sample the same local road neighbourhood
                    // (rendered mesh / node patches around the car height) first.
                    if (centerOnRoad && (anchorSeg != 0 || anchorNode != 0))
                    {
                        SurfaceHit loc;
                        if (SampleRoadCandidates(px[i], pz[i], refY, out loc))
                        {
                            y = loc.y; road = true; ok = true;
                            s = SurfaceChar(loc);
                        }
                        if (!ok)
                        {
                            // This wheel is outside every road surface footprint (kerb / verge):
                            // stay on terrain only when it is essentially level with the current
                            // road plane, otherwise hold the current road plane. Never drop a
                            // wheel metres below an elevated deck: that skews/launches the car.
                            float terrain = SampleTerrainY(px[i], pz[i], anchorY);
                            if (Mathf.Abs(terrain - anchorY) <= 0.30f)
                            {
                                y = terrain; road = false; ok = true; s = 'T';
                            }
                            else
                            {
                                float laneY = 0f, lateral = float.MaxValue, laneHalfW = 0f, laneOffset = 0f;
                                bool laneOk = anchorSeg != 0
                                    && TryLaneSurface(anchorSeg, px[i], pz[i], refY, out laneY, out lateral, out laneHalfW, out laneOffset)
                                    && lateral <= laneHalfW + LaneLatSlack
                                    && Mathf.Abs(laneY - anchorY) < 1.5f;
                                if (laneOk)
                                {
                                    y = Mathf.Clamp(laneY, anchorY - 1.2f, anchorY + 1.2f);
                                    road = true; ok = true; s = 'l';
                                }
                                else
                                {
                                    y = anchorY; road = true; ok = true; s = 'C';
                                }
                            }
                        }
                    }

                    if (!ok)
                    {
                        SurfaceHit hit = CastRoadDownAt(px[i], pz[i], refY, refY + 1.25f, 12f, refY - 11.5f, refY + 2.2f);
                        if (hit.onRoad)
                        {
                            y = hit.y; road = true; ok = true;
                            s = SurfaceChar(hit);
                        }
                    }

                    if (!ok)
                    {
                        y = SampleTerrainY(px[i], pz[i], refY);
                        road = false;
                        s = 'T';
                    }
                }

                py[i] = y;
                onRoad[i] = road;
                src[i] = s;
            }

            // Plane fit on the FOUR WHEEL CONTACT POINTS ONLY. The center sample must not bias the
            // plane: on a convex hill/bank it sits higher than the wheel average and would lift
            // the fitted plane, letting the wheels sink into the terrain. FitGroundPlane itself is
            // a consensus (RANSAC-style) fit, so one bad sample can neither tilt nor lift the plane.
            bool[] use = s_gUse;
            use[4] = false;
            int wheelCount = 0;
            for (int i = 0; i < wc; i++)
            {
                bool good = !float.IsNaN(py[i]) && !float.IsInfinity(py[i]);
                use[i] = good;
                if (good) wheelCount++;
            }
            for (int i = wc; i < 4; i++) use[i] = false;
            bool centerOk = !float.IsNaN(py[4]) && !float.IsInfinity(py[4]);
            if (wheelCount == 0)
            {
                use[4] = centerOk;
            }
            else if (wheelCount < 3 && centerOk)
            {
                // fewer than three wheels (kerb / bridge edge): add the center so the plane is
                // not under-constrained
                use[4] = true;
            }

            float baseY = center.onRoad ? center.y : MedianOfValidWheels(py, refY, wc);
            float planeCenterY = baseY, slopeX = 0f, slopeZ = 0f;
            if (wc == 2 && use[0] && use[1])
            {
                // A two-wheeler's front/rear contact points are collinear along the bike.
                // Adding the centre sample to fit a full 3D plane is ill-conditioned: even a
                // tiny body roll shifts the axle line sideways, and road-height noise then
                // becomes a large fake cross slope that destabilises straight-line braking.
                // Fit the longitudinal gradient along the wheel line only and keep the
                // cross-bike slope level.
                float dx = px[1] - px[0], dz = pz[1] - pz[0];
                float lenSq = dx * dx + dz * dz;
                if (lenSq > 1e-4f)
                {
                    float len = Mathf.Sqrt(lenSq);
                    float grad = Mathf.Clamp((py[1] - py[0]) / len, -1.25f, 1.25f);
                    slopeX = grad * (dx / len);
                    slopeZ = grad * (dz / len);
                    planeCenterY = py[0] + slopeX * (cx - px[0]) + slopeZ * (cz - pz[0]);
                }
            }
            else
            {
                for (int iter = 0; iter < 3; iter++)
                {
                    FitGroundPlane(px, pz, py, use, cx, cz, baseY, out planeCenterY, out slopeX, out slopeZ);
                    int fitCnt = 0;
                    for (int i = 0; i < 5; i++) if (use[i]) fitCnt++;
                    if (fitCnt <= 3) break; // 3 points define the plane exactly
                    int worst = -1;
                    float worstRes = 0f;
                    for (int i = 0; i < wc; i++)
                    {
                        if (!use[i]) continue;
                        float pred = planeCenterY + slopeX * (px[i] - cx) + slopeZ * (pz[i] - cz);
                        float res = Mathf.Abs(py[i] - pred);
                        if (res > worstRes) { worstRes = res; worst = i; }
                    }
                    if (worst >= 0 && worstRes > 0.45f)
                    {
                        use[worst] = false;
                        if (!use[4] && centerOk)
                        {
                            int remain = 0;
                            for (int i = 0; i < wc; i++) if (use[i]) remain++;
                            if (remain < 3) use[4] = true;
                        }
                    }
                    else break;
                }
            }

            info.SetPlane(cx, planeCenterY, cz, slopeX, slopeZ);
            info.CenterY = planeCenterY;
            int roadCount = 0;
            for (int i = 0; i < wc; i++)
                if (onRoad[i]) roadCount++;
            info.CenterOnRoad = onRoad[4] || anchorSeg != 0 || roadCount >= Mathf.Min(3, wc);
            for (int i = 0; i < wc; i++)
            {
                info.WheelY[i] = info.PlanePoint.y + slopeX * (px[i] - cx) + slopeZ * (pz[i] - cz);
                info.WheelOnRoad[i] = onRoad[i];
            }
            for (int i = wc; i < 4; i++) { info.WheelY[i] = info.PlanePoint.y; info.WheelOnRoad[i] = false; }

            }

        private static ushort s_lastRoadSeg = 0;
        private static ushort s_lastRoadNode = 0;
        private static float s_lastRoadTime = -100f;
        private static float s_lastRoadX;
        private static float s_lastRoadZ;

        /// <summary>Clears cross-session ground tracking so a new drive never inherits stale hits.</summary>
        public static void ResetGroundTracking()
        {
            s_lastRoadSeg = 0;
            s_lastRoadNode = 0;
            s_lastRoadTime = -100f;
            s_lastRoadX = 0f;
            s_lastRoadZ = 0f;
        }

        private static float MedianOfValidWheels(float[] py, float fallback, int wc)
        {
            float[] s = s_gMedian;
            int n = 0;
            for (int i = 0; i < wc; i++)
            {
                float v = py[i];
                if (!float.IsNaN(v) && !float.IsInfinity(v)) s[n++] = v;
            }
            if (n == 0) return fallback;
            Array.Sort(s, 0, n);
            if ((n & 1) == 1) return s[n / 2];
            return (s[n / 2 - 1] + s[n / 2]) * 0.5f;
        }

        /// <summary>
        /// Exact plane through three samples: h = c + sx*(x-cx) + sz*(z-cz), c absolute.
        /// </summary>
        private static bool PlaneFrom3(float[] px, float[] pz, float[] py, int i0, int i1, int i2,
            float cx, float cz, float y0, out float sx, out float sz, out float c)
        {
            sx = 0f; sz = 0f; c = y0;
            float x0 = px[i0] - cx, z0 = pz[i0] - cz, h0 = py[i0] - y0;
            float x1 = px[i1] - cx, z1 = pz[i1] - cz, h1 = py[i1] - y0;
            float x2 = px[i2] - cx, z2 = pz[i2] - cz, h2 = py[i2] - y0;
            float det = (x1 - x0) * (z2 - z0) - (x2 - x0) * (z1 - z0);
            if (det > -1e-5f && det < 1e-5f) return false;
            float inv = 1f / det;
            sx = ((h1 - h0) * (z2 - z0) - (h2 - h0) * (z1 - z0)) * inv;
            sz = ((x1 - x0) * (h2 - h0) - (x2 - x0) * (h1 - h0)) * inv;
            c = y0 + h0 - sx * x0 - sz * z0;
            return !float.IsNaN(sx) && !float.IsNaN(sz) && !float.IsNaN(c)
                && !float.IsInfinity(sx) && !float.IsInfinity(sz) && !float.IsInfinity(c);
        }

        private static void FitGroundPlane(float[] px, float[] pz, float[] py, bool[] use,
            float cx, float cz, float y0, out float centerY, out float slopeX, out float slopeZ)
        {
            centerY = y0; slopeX = 0f; slopeZ = 0f;
            int[] idx = s_gFitIdx;
            int n = 0;
            for (int i = 0; i < 5; i++)
            {
                if (!use[i]) continue;
                float v = py[i];
                if (float.IsNaN(v) || float.IsInfinity(v)) continue;
                idx[n++] = i;
            }
            if (n == 0) return;

            // Consensus fit over all 3-point subsets: the plane agreeing with the most samples
            // wins; ties go to the smaller inlier RMS, then the gentler slope, then the smaller
            // overall RMS. A plain LSQ over 4 wheels with one gross outlier (e.g. terrain metres
            // below an elevated deck) is skewed so heavily that the outlier does not even own the
            // largest residual, and dropping the "worst" wheel then picked a GOOD wheel -> wild
            // plane -> catapult.
            const float inlierTol = 0.22f;
            const float maxPlaneSlope = 1.25f;
            bool found = false;
            int bestCnt = -1;
            float bestInRms = float.MaxValue, bestSlopeMag = float.MaxValue, bestAllRms = float.MaxValue;
            float bestSx = 0f, bestSz = 0f, bestC = y0;
            for (int a = 0; a < n; a++)
            {
                for (int b = a + 1; b < n; b++)
                {
                    for (int c = b + 1; c < n; c++)
                    {
                        float psx, psz, pc;
                        if (!PlaneFrom3(px, pz, py, idx[a], idx[b], idx[c], cx, cz, y0, out psx, out psz, out pc)) continue;
                        if (Mathf.Abs(psx) > maxPlaneSlope || Mathf.Abs(psz) > maxPlaneSlope || Mathf.Abs(pc - y0) > 8f) continue;
                        int cnt = 0;
                        float inSum = 0f, allSum = 0f;
                        for (int k = 0; k < n; k++)
                        {
                            int i = idx[k];
                            float pred = pc + psx * (px[i] - cx) + psz * (pz[i] - cz);
                            float r = py[i] - pred;
                            allSum += r * r;
                            if (Mathf.Abs(r) <= inlierTol) { cnt++; inSum += r * r; }
                        }
                        float inRms = cnt > 0 ? Mathf.Sqrt(inSum / cnt) : float.MaxValue;
                        float allRms = Mathf.Sqrt(allSum / n);
                        float slopeMag = Mathf.Abs(psx) + Mathf.Abs(psz);
                        bool better = !found
                            || cnt > bestCnt
                            || (cnt == bestCnt && inRms < bestInRms - 1e-6f)
                            || (cnt == bestCnt && Mathf.Abs(inRms - bestInRms) <= 1e-6f && slopeMag < bestSlopeMag - 1e-5f)
                            || (cnt == bestCnt && Mathf.Abs(inRms - bestInRms) <= 1e-6f && Mathf.Abs(slopeMag - bestSlopeMag) <= 1e-5f && allRms < bestAllRms);
                        if (better)
                        {
                            found = true;
                            bestCnt = cnt; bestInRms = inRms; bestSlopeMag = slopeMag; bestAllRms = allRms;
                            bestSx = psx; bestSz = psz; bestC = pc;
                        }
                    }
                }
            }

            if (!found)
            {
                // Fewer than 3 non-collinear samples: fall back to the plain LSQ over all points.
                float mx0 = 0f, mz0 = 0f, my0 = 0f;
                for (int k = 0; k < n; k++)
                {
                    int i = idx[k];
                    mx0 += px[i] - cx; mz0 += pz[i] - cz; my0 += py[i] - y0;
                }
                mx0 /= n; mz0 /= n; my0 /= n;
                float cxx = 0f, czz = 0f, cxz = 0f, cxy = 0f, czy = 0f;
                for (int k = 0; k < n; k++)
                {
                    int i = idx[k];
                    float dx = px[i] - cx - mx0, dz = pz[i] - cz - mz0, dy = py[i] - y0 - my0;
                    cxx += dx * dx; czz += dz * dz; cxz += dx * dz; cxy += dx * dy; czy += dz * dy;
                }
                float det = cxx * czz - cxz * cxz;
                float a = 0f, b = 0f;
                if (Mathf.Abs(det) > 1e-4f)
                {
                    a = Mathf.Clamp((cxy * czz - czy * cxz) / det, -1.2f, 1.2f);
                    b = Mathf.Clamp((czy * cxx - cxy * cxz) / det, -1.2f, 1.2f);
                }
                centerY = y0 + my0 - a * mx0 - b * mz0;
                slopeX = a; slopeZ = b;
                return;
            }

            // Refit by least squares over the consensus inliers (smooths 4-point noise).
            int ic = 0;
            float mx = 0f, mz = 0f, my = 0f;
            for (int k = 0; k < n; k++)
            {
                int i = idx[k];
                float pred = bestC + bestSx * (px[i] - cx) + bestSz * (pz[i] - cz);
                if (Mathf.Abs(py[i] - pred) > inlierTol) continue;
                ic++; mx += px[i] - cx; mz += pz[i] - cz; my += py[i] - y0;
            }
            if (ic < 3)
            {
                centerY = bestC; slopeX = bestSx; slopeZ = bestSz;
                return;
            }
            mx /= ic; mz /= ic; my /= ic;
            float sxx = 0f, szz = 0f, sxz = 0f, sxy = 0f, szy = 0f;
            for (int k = 0; k < n; k++)
            {
                int i = idx[k];
                float pred = bestC + bestSx * (px[i] - cx) + bestSz * (pz[i] - cz);
                if (Mathf.Abs(py[i] - pred) > inlierTol) continue;
                float dx = px[i] - cx - mx, dz = pz[i] - cz - mz, dy = py[i] - y0 - my;
                sxx += dx * dx; szz += dz * dz; sxz += dx * dz; sxy += dx * dy; szy += dz * dy;
            }
            float det2 = sxx * szz - sxz * sxz;
            float fa = bestSx, fb = bestSz, fc = bestC;
            if (Mathf.Abs(det2) > 1e-4f)
            {
                fa = Mathf.Clamp((sxy * szz - szy * sxz) / det2, -1.25f, 1.25f);
                fb = Mathf.Clamp((szy * sxx - sxy * sxz) / det2, -1.25f, 1.25f);
                fc = y0 + my - fa * mx - fb * mz;
            }
            if (float.IsNaN(fa) || float.IsNaN(fb) || float.IsNaN(fc))
            {
                centerY = bestC; slopeX = bestSx; slopeZ = bestSz;
                return;
            }
            centerY = fc; slopeX = fa; slopeZ = fb;
        }

        // ------------------------------------------------------------------------------------
        // Spawn placement: accurate visual target + nearest lane snap
        // ------------------------------------------------------------------------------------

        /// <summary>
        /// Picks where to summon the vehicle:
        ///  1) cast the camera's actual view ray against road network + terrain together, so the
        ///     surface the player is pointing at (street or elevated road) wins;
        ///  2) snap the hit to the nearest driving-lane center (never the grass median);
        ///  3) if the player aimed at open terrain, find the closest ground-level street (elevated
        ///     decks above the terrain are ignored).
        /// </summary>
        public static Vector3 FindSpawnPoint(Camera cam, Vector3 camFallbackPos, Vector3 preferredForward, out bool onRoad, out Vector3 roadForward)
        {
            Vector3 pref = preferredForward;
            pref.y = 0f;
            if (pref.sqrMagnitude < 0.0001f) pref = Vector3.forward;
            pref.Normalize();
            onRoad = false;
            roadForward = pref;

            if (cam == null) return camFallbackPos;

            Vector3 o = cam.transform.position;
            Vector3 d = cam.transform.forward;
            if (d.y < -0.02f)
            {
                try
                {
                    ToolBase.RaycastInput input = new ToolBase.RaycastInput(new Ray(o, d), 8000f);
                    input.m_ignoreTerrain = false;
                    input.m_netService = GroundRoadService();
                    input.m_netService2 = NoneService();
                    input.m_ignoreNodeFlags = NetNode.Flags.Deleted | NetNode.Flags.Collapsed;
                    input.m_ignoreSegmentFlags = NetSegment.Flags.Deleted | NetSegment.Flags.Collapsed | NetSegment.Flags.Flooded;

                    ToolBase.RaycastOutput output;
                    if (RayHelper.Cast(input, out output))
                    {
                        if (output.m_netSegment != 0 || output.m_netNode != 0)
                        {
                            Vector3 pos, dir;
                            if (TrySnapSpawnToLane(output.m_netSegment, output.m_netNode, output.m_hitPos, pref, out pos, out dir))
                            {
                                onRoad = true;
                                if (dir.sqrMagnitude > 0.01f) roadForward = dir;
                                return pos;
                            }
                            onRoad = true;
                            if (output.m_netSegment != 0) roadForward = SegmentForward(output.m_netSegment, pref);
                            return output.m_hitPos;
                        }

                        // Terrain hit: prefer a ground-level road nearby, but never snap up to a bridge.
                        return FindGroundRoadNear(output.m_hitPos, pref, out onRoad, out roadForward);
                    }
                }
                catch (Exception e)
                {
                    CHLog.WarnOnce("FindSpawnPoint", "Spawn raycast failed: " + e.Message);
                }
            }

            // Looking at the sky or ray failed: fall back to terrain under the view center.
            Vector3 aim = GetViewGroundPoint(cam, camFallbackPos.y);
            return FindGroundRoadNear(aim, pref, out onRoad, out roadForward);
        }

        /// <summary>
        /// True when the world point lies in/on a body of water (any depth, at any elevation).
        /// The game's WaterLevel/HasWater helpers ignore water shallower than 8/64 m (0.125 m)
        /// and the global sea level misses lakes/rivers held above sea level, so we also inspect
        /// the local water simulation cell directly.
        /// </summary>
        public static bool IsWaterAt(float x, float z, float terrainY)
        {
            try
            {
                TerrainManager tm = Singleton<TerrainManager>.instance;
                if (tm == null) return false;
                Vector2 v2 = new Vector2(x, z);

                // Local water surface (works for elevated lakes / rivers and normal sea).
                try
                {
                    if (tm.HasWater(v2))
                    {
                        float wl = tm.WaterLevel(v2);
                        if (wl > 0.01f && terrainY < wl + 0.02f) return true;
                    }
                }
                catch { }

                // Direct water-cell read: catches shallow water below HasWater's 0.125 m cutoff.
                try
                {
                    WaterSimulation ws = tm.WaterSimulation;
                    if (ws != null)
                    {
                        int num = Mathf.FloorToInt((x + 8640f) * 16f);
                        int num2 = Mathf.FloorToInt((z + 8640f) * 16f);
                        int ix = Mathf.Clamp(num >> 8, 0, 1080);
                        int iz = Mathf.Clamp(num2 >> 8, 0, 1080);
                        int idx = iz * 1081 + ix;
                        int h = 0;
                        WaterSimulation.Cell[] cells = ws.BeginRead();
                        try { h = cells[idx].m_height; }
                        finally { ws.EndRead(); }
                        if (h != 0)
                        {
                            ushort[] bh = tm.BlockHeights;
                            if (bh != null && idx < bh.Length)
                            {
                                float surf = (bh[idx] + h) * (1f / 64f);
                                if (terrainY < surf - 0.005f) return true;
                            }
                        }
                    }
                }
                catch { }

                // Global sea-level fallback (terrain below sea level is always submerged).
                try
                {
                    if (tm.WaterSimulation != null && terrainY <= tm.WaterSimulation.m_currentSeaLevel + 0.05f)
                        return true;
                }
                catch { }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Returns the water surface height at (x,z) when a body of water exists there, without
        /// comparing against the terrain height (bridges/tunnels over water are handled by the
        /// caller comparing the vehicle/camera altitude against this surface).
        /// </summary>
        public static bool TryGetWaterSurface(float x, float z, out float surfaceY)
        {
            surfaceY = 0f;
            try
            {
                TerrainManager tm = Singleton<TerrainManager>.instance;
                if (tm == null) return false;
                Vector2 v2 = new Vector2(x, z);

                // Local water surface (works for elevated lakes / rivers and normal sea).
                try
                {
                    if (tm.HasWater(v2))
                    {
                        float wl = tm.WaterLevel(v2);
                        if (wl > 0.01f)
                        {
                            surfaceY = wl;
                            return true;
                        }
                    }
                }
                catch { }

                // Global sea-level fallback (the caller still compares its altitude with this height).
                try
                {
                    WaterSimulation ws2 = tm.WaterSimulation;
                    if (ws2 != null)
                    {
                        surfaceY = ws2.m_currentSeaLevel;
                        return true;
                    }
                }
                catch { }
            }
            catch { }
            return false;
        }

        /// <summary>True when the point is not below a water surface (used to reject flooded reset roads).</summary>
        public static bool IsPointDry(float x, float z, float y)
        {
            float wy;
            if (!TryGetWaterSurface(x, z, out wy)) return true;
            return y > wy + 0.05f;
        }

        /// <summary>Checks the vehicle's placement footprint (center + 8 perimeter samples) for water.</summary>
        private static bool FootprintHasWater(float x, float z, float terrainY, Vector3 forward,
            float halfLength, float halfWidth, float yawOffsetDeg)
        {
            if (IsWaterAt(x, z, terrainY)) return true;
            if (halfLength <= 0.01f && halfWidth <= 0.01f) return false;

            Vector3 f = forward; f.y = 0f;
            if (f.sqrMagnitude < 0.0001f) f = Vector3.forward;
            f.Normalize();
            if (Mathf.Abs(yawOffsetDeg) > 0.01f)
                f = Quaternion.AngleAxis(yawOffsetDeg, Vector3.up) * f;
            Vector3 r = new Vector3(f.z, 0f, -f.x);
            float lz = Mathf.Max(0.2f, halfLength * 0.88f);
            float lx = Mathf.Max(0.15f, halfWidth * 0.88f);
            for (int sz = -1; sz <= 1; sz++)
            {
                for (int sx = -1; sx <= 1; sx++)
                {
                    if (sx == 0 && sz == 0) continue;
                    float px = x + f.x * (sz * lz) + r.x * (sx * lx);
                    float pz = z + f.z * (sz * lz) + r.z * (sx * lx);
                    float py = SampleTerrainY(px, pz, terrainY);
                    if (IsWaterAt(px, pz, py)) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Mouse-picked spawn query used by the placement mode:
        ///  * road surface under the cursor -> snapped to the nearest driving-lane centre, heading along the lane;
        ///  * terrain under the cursor -> exact terrain point (no nearby-road magnetic pull);
        ///  * closer building, or terrain under water -> invalid (red ghost, confirmation refused);
        ///  * nothing hit (sky / outside map) -> invalid.
        /// </summary>
        public static SpawnSpot QuerySpawnSpot(Ray ray, Vector3 preferredForward,
            float halfLength = 0f, float halfWidth = 0f, float yawOffsetDeg = 0f, float maxRayLength = 8000f)
        {
            SpawnSpot spot = new SpawnSpot();
            spot.reason = 3;
            spot.dir = preferredForward;
            spot.dir.y = 0f;
            if (spot.dir.sqrMagnitude < 0.0001f) spot.dir = Vector3.forward;
            spot.dir.Normalize();

            try
            {
                ToolBase.RaycastOutput output;
                ToolBase.RaycastInput input = new ToolBase.RaycastInput(ray, maxRayLength);
                input.m_ignoreTerrain = false;
                input.m_netService = GroundRoadService();
                input.m_netService2 = NoneService();
                input.m_ignoreNodeFlags = NetNode.Flags.Deleted | NetNode.Flags.Collapsed;
                input.m_ignoreSegmentFlags = NetSegment.Flags.Deleted | NetSegment.Flags.Collapsed | NetSegment.Flags.Flooded;

                bool surfaceHit = RayHelper.Cast(input, out output);
                float surfaceDist = surfaceHit ? Vector3.Distance(ray.origin, output.m_hitPos) : float.MaxValue;

                // Buildings are cast separately: ToolBase biases terrain hits by +100 m, which
                // would let a building behind a slope win over the ground the cursor is on.
                try
                {
                    ToolBase.RaycastOutput bOut;
                    ToolBase.RaycastInput bIn = new ToolBase.RaycastInput(ray, maxRayLength);
                    bIn.m_ignoreTerrain = true;
                    bIn.m_netService = NoneService();
                    bIn.m_netService2 = NoneService();
                    bIn.m_buildingService = AllLayersService();
                    bIn.m_ignoreBuildingFlags = Building.Flags.Deleted;
                    if (RayHelper.Cast(bIn, out bOut) && bOut.m_building != 0)
                    {
                        float bDist = Vector3.Distance(ray.origin, bOut.m_hitPos);
                        if (!surfaceHit || bDist < surfaceDist - 0.05f)
                        {
                            spot.valid = false;
                            spot.reason = 2;
                            spot.hasRaw = true;
                            spot.rawPos = bOut.m_hitPos;
                            return spot;
                        }
                    }
                }
                catch { }

                if (!surfaceHit)
                {
                    spot.reason = 3;
                    return spot;
                }

                if (output.m_netSegment != 0 || output.m_netNode != 0)
                {
                    Vector3 pos, dir;
                    if (TrySnapSpawnToLane(output.m_netSegment, output.m_netNode, output.m_hitPos, spot.dir, out pos, out dir))
                    {
                        spot.valid = true;
                        spot.onRoad = true;
                        spot.reason = 0;
                        spot.pos = pos;
                        spot.rawPos = pos;
                        spot.hasRaw = true;
                        dir.y = 0f;
                        if (dir.sqrMagnitude > 0.01f) spot.dir = dir.normalized;
                        return spot;
                    }
                    spot.valid = true;
                    spot.onRoad = true;
                    spot.reason = 0;
                    spot.pos = output.m_hitPos;
                    spot.rawPos = output.m_hitPos;
                    spot.hasRaw = true;
                    if (output.m_netSegment != 0) spot.dir = SegmentForward(output.m_netSegment, spot.dir);
                    return spot;
                }

                // Terrain hit
                Vector3 hp = output.m_hitPos;
                float ty = SampleTerrainY(hp.x, hp.z, hp.y);
                if (FootprintHasWater(hp.x, hp.z, ty, spot.dir, halfLength, halfWidth, yawOffsetDeg))
                {
                    spot.valid = false;
                    spot.reason = 1;
                    spot.hasRaw = true;
                    float surfY = ty;
                    try
                    {
                        TerrainManager twm = Singleton<TerrainManager>.instance;
                        if (twm != null && twm.WaterSimulation != null)
                        {
                            float wl = twm.HasWater(new Vector2(hp.x, hp.z)) ? twm.WaterLevel(new Vector2(hp.x, hp.z)) : 0f;
                            surfY = Mathf.Max(ty, Mathf.Max(wl, twm.WaterSimulation.m_currentSeaLevel));
                        }
                    }
                    catch { }
                    spot.pos = new Vector3(hp.x, surfY, hp.z);
                    spot.rawPos = spot.pos;
                    return spot;
                }
                spot.valid = true;
                spot.onRoad = false;
                spot.reason = 0;
                spot.pos = new Vector3(hp.x, ty, hp.z);
                spot.rawPos = spot.pos;
                spot.hasRaw = true;
                return spot;
            }
            catch (Exception e)
            {
                CHLog.WarnOnce("QuerySpawnSpot", "Spawn query failed: " + e.Message);
                return spot;
            }
        }

        private static Vector3 FindGroundRoadNear(Vector3 groundPoint, Vector3 pref, out bool onRoad, out Vector3 roadForward)
        {
            onRoad = false;
            roadForward = pref;

            // Exact point first
            Vector3 exactPos, exactDir;
            float terrainY = SampleTerrainY(groundPoint.x, groundPoint.z, groundPoint.y);
            if (TryGroundRoadAt(groundPoint.x, groundPoint.z, terrainY, pref, out exactPos, out exactDir))
            {
                onRoad = true;
                roadForward = exactDir.sqrMagnitude > 0.01f ? exactDir : pref;
                return exactPos;
            }

            float[] radii = s_groundRoadRadii;
            for (int ri = 0; ri < radii.Length; ri++)
            {
                float r = radii[ri];
                int n = Mathf.Min(48, Mathf.Max(8, Mathf.RoundToInt(r * 1.4f)));
                for (int i = 0; i < n; i++)
                {
                    float ang = (i / (float)n) * Mathf.PI * 2f;
                    float wx = groundPoint.x + Mathf.Cos(ang) * r;
                    float wz = groundPoint.z + Mathf.Sin(ang) * r;
                    float ty = SampleTerrainY(wx, wz, terrainY);
                    Vector3 pos, dir;
                    if (TryGroundRoadAt(wx, wz, ty, pref, out pos, out dir))
                    {
                        onRoad = true;
                        roadForward = dir.sqrMagnitude > 0.01f ? dir : pref;
                        return pos;
                    }
                }
            }
            return new Vector3(groundPoint.x, terrainY, groundPoint.z);
        }

        private static bool TryGroundRoadAt(float x, float z, float terrainY, Vector3 pref, out Vector3 lanePos, out Vector3 laneDir)
        {
            lanePos = new Vector3(x, terrainY, z);
            laneDir = Vector3.zero;
            // Only accept road surfaces within a narrow band around the terrain height at this spot.
            SurfaceHit hit = CastRoadDown(x, z, terrainY + 2.6f, 5.6f, terrainY - 2.5f, terrainY + 2.6f);
            if (!hit.onRoad) return false;
            if (Mathf.Abs(hit.y - terrainY) > 3.0f) return false;
            if (TrySnapSpawnToLane(hit.segment, hit.node, hit.hitPos, pref, out lanePos, out laneDir))
            {
                float ty = SampleTerrainY(lanePos.x, lanePos.z, terrainY);
                if (Mathf.Abs(lanePos.y - ty) > 3.2f) return false;
                return true;
            }
            lanePos = hit.hitPos;
            laneDir = hit.segment != 0 ? SegmentForward(hit.segment, pref) : Vector3.zero;
            return true;
        }

        private static bool TrySnapSpawnToLane(ushort segId, ushort nodeId, Vector3 hitPos, Vector3 pref, out Vector3 pos, out Vector3 dir)
        {
            pos = hitPos;
            dir = Vector3.zero;
            try
            {
                NetManager nm = Singleton<NetManager>.instance;
                if (nm == null) return false;
                if (segId != 0 && SnapOnSegment(nm, segId, hitPos, pref, out pos, out dir)) return true;
                if (nodeId != 0)
                {
                    float best = float.MaxValue;
                    Vector3 bestPos = hitPos, bestDir = Vector3.zero;
                    bool found = false;
                    for (int i = 0; i < 8; i++)
                    {
                        ushort s = nm.m_nodes.m_buffer[nodeId].GetSegment(i);
                        if (s == 0) continue;
                        Vector3 p, d;
                        if (!SnapOnSegment(nm, s, hitPos, pref, out p, out d)) continue;
                        if ((p - hitPos).sqrMagnitude > 80f * 80f) continue;
                        float dx = p.x - hitPos.x, dz = p.z - hitPos.z;
                        float dist = dx * dx + dz * dz;
                        if (dist < best)
                        {
                            best = dist;
                            bestPos = p;
                            bestDir = d;
                            found = true;
                        }
                    }
                    if (found)
                    {
                        pos = bestPos;
                        dir = bestDir;
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool SnapOnSegment(NetManager nm, ushort segId, Vector3 near, Vector3 pref, out Vector3 pos, out Vector3 dir)
        {
            return SnapOnSegment(nm, segId, near, pref, true, out pos, out dir);
        }

        private static bool SnapOnSegment(NetManager nm, ushort segId, Vector3 near, Vector3 pref, bool allowAnyLane, out Vector3 pos, out Vector3 dir)
        {
            pos = near;
            dir = Vector3.zero;
            try
            {
                NetSegment seg = nm.m_segments.m_buffer[segId];
                if ((seg.m_flags & (NetSegment.Flags.Deleted | NetSegment.Flags.Collapsed)) != 0) return false;
                if ((seg.m_flags & NetSegment.Flags.Created) == 0) return false;

                Vector3 lp;
                uint laneID;
                int laneIdx;
                float laneOff;
                bool ok = seg.GetClosestLanePosition(near, NetInfo.LaneType.Vehicle, VehicleInfo.VehicleType.Car, VehicleInfo.VehicleCategory.None,
                    out lp, out laneID, out laneIdx, out laneOff);
                if (!ok)
                    ok = seg.GetClosestLanePosition(near, NetInfo.LaneType.Vehicle, VehicleInfo.VehicleType.None, VehicleInfo.VehicleCategory.None,
                        out lp, out laneID, out laneIdx, out laneOff);
                if (!ok && allowAnyLane)
                    ok = seg.GetClosestLanePosition(near, NetInfo.LaneType.None, VehicleInfo.VehicleType.None, VehicleInfo.VehicleCategory.None,
                        out lp, out laneID, out laneIdx, out laneOff);
                if (!ok) return false;

                pos = lp;

                // Heading = the snapped lane's legal travel direction (start node -> end node or the
                // reverse, from the lane's direction flags). NetLane.CalculateDirection only returns
                // the lane bezier's parameter tangent: backward/one-way lanes share the start -> end
                // parameterisation, so using it dropped the car in facing against traffic (wrong side
                // of the road, route and guide then started on the other carriageway).
                Vector3 axis = Vector3.zero;
                try
                {
                    Vector3 a = nm.m_nodes.m_buffer[seg.m_startNode].m_position;
                    Vector3 b = nm.m_nodes.m_buffer[seg.m_endNode].m_position;
                    axis = b - a;
                    axis.y = 0f;
                }
                catch { }
                if (axis.sqrMagnitude > 0.01f)
                {
                    axis.Normalize();
                    bool travelForward = true; // relative to start -> end, same flags as NavMap uses
                    try
                    {
                        NetInfo info = seg.Info;
                        NetInfo.Lane[] lanes = info != null ? info.m_lanes : null;
                        if (lanes != null && laneIdx >= 0 && laneIdx < lanes.Length && lanes[laneIdx] != null)
                        {
                            NetInfo.Direction ld = lanes[laneIdx].m_finalDirection;
                            bool bothDirs = ld == NetInfo.Direction.Both || ld == NetInfo.Direction.AvoidBoth;
                            bool backward = ((ld & NetInfo.Direction.Both) == NetInfo.Direction.Backward)
                                            || ((ld & NetInfo.Direction.AvoidBoth) == NetInfo.Direction.AvoidForward);
                            bool inverted = (seg.m_flags & NetSegment.Flags.Invert) != 0;
                            if (bothDirs) travelForward = Vector3.Dot(axis, pref) >= 0f;
                            else travelForward = backward == inverted;
                        }
                    }
                    catch { }
                    dir = travelForward ? axis : -axis;
                    return true;
                }

                Vector3 t = Vector3.zero;
                try
                {
                    if (laneID != 0) t = nm.m_lanes.m_buffer[laneID].CalculateDirection(laneOff);
                }
                catch { }
                t.y = 0f;
                if (t.sqrMagnitude < 0.0001f)
                {
                    dir = SegmentForward(segId, pref);
                }
                else
                {
                    // No usable lane flags: keep the bezier tangent so the preview still has a heading.
                    t.Normalize();
                    dir = t;
                }
                return true;
            }
            catch { return false; }
        }

        private static readonly ushort[] s_resetRoadSegs = new ushort[96];
        private static readonly float[] s_resetRoadScores = new float[96];
        private const float ResetRoadVerticalWeight = 2.5f;

        private static bool InfoHasVehicleLane(NetInfo info)
        {
            if (info == null || info.m_lanes == null) return false;
            for (int i = 0; i < info.m_lanes.Length; i++)
            {
                NetInfo.Lane lane = info.m_lanes[i];
                if (lane != null && (lane.m_laneType & NetInfo.LaneType.Vehicle) != NetInfo.LaneType.None)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Finds the nearest usable driving lane to <paramref name="from"/> over the whole road
        /// network. Surface/level similarity is preferred via a weighted vertical penalty so a
        /// nearby ground street beats an overpass above or a tunnel below (and vice versa when
        /// no road exists at the car's level). The lane-snap uses the same legal-direction rules
        /// as spawn placement.
        /// </summary>
        public static bool TryFindNearestRoad(Vector3 from, Vector3 preferredForward,
            out Vector3 pos, out Vector3 dir, out float distance, bool requireDry = false)
        {
            pos = from;
            dir = preferredForward;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.0001f) dir = Vector3.forward;
            dir.Normalize();
            distance = 0f;

            try
            {
                NetManager nm = Singleton<NetManager>.instance;
                if (nm == null) return false;
                NetSegment[] segments = nm.m_segments.m_buffer;
                if (segments == null) return false;

                const int cap = 96;
                float vw2 = ResetRoadVerticalWeight * ResetRoadVerticalWeight;
                int count = 0;
                NetInfo lastInfo = null;
                bool lastUsable = false;

                // Broad phase: fast AABB lower-bound score, keeping only the closest candidates so
                // the lane query (GetClosestLanePosition) runs on a small set.
                for (int i = 1; i < segments.Length; i++)
                {
                    NetSegment seg = segments[i];
                    if ((seg.m_flags & (NetSegment.Flags.Created | NetSegment.Flags.Deleted
                        | NetSegment.Flags.Collapsed | NetSegment.Flags.Flooded)) != NetSegment.Flags.Created)
                        continue;
                    NetInfo info = seg.Info;
                    if (info == null) continue;
                    if (!ReferenceEquals(info, lastInfo))
                    {
                        lastInfo = info;
                        lastUsable = info.m_class != null
                            && info.m_class.m_service == ItemClass.Service.Road
                            && info.m_requireSegmentRenderers
                            && InfoHasVehicleLane(info);
                    }
                    if (!lastUsable) continue;

                    Vector3 mn = seg.m_bounds.min;
                    Vector3 mx = seg.m_bounds.max;
                    float bx = from.x < mn.x ? mn.x - from.x : (from.x > mx.x ? from.x - mx.x : 0f);
                    float bz = from.z < mn.z ? mn.z - from.z : (from.z > mx.z ? from.z - mx.z : 0f);
                    float by = from.y < mn.y ? mn.y - from.y : (from.y > mx.y ? from.y - mx.y : 0f);
                    float coarse = bx * bx + bz * bz + vw2 * by * by;

                    if (count >= cap && coarse >= s_resetRoadScores[count - 1]) continue;
                    int ins = count < cap ? count : count - 1;
                    if (count < cap) count++;
                    while (ins > 0 && coarse < s_resetRoadScores[ins - 1])
                    {
                        s_resetRoadScores[ins] = s_resetRoadScores[ins - 1];
                        s_resetRoadSegs[ins] = s_resetRoadSegs[ins - 1];
                        ins--;
                    }
                    s_resetRoadScores[ins] = coarse;
                    s_resetRoadSegs[ins] = (ushort)i;
                }
                if (count == 0) return false;

                // Narrow phase: exact lane centre + legal travel direction.
                bool found = false;
                float best = float.MaxValue;
                Vector3 bestPos = from;
                Vector3 bestDir = dir;
                for (int i = 0; i < count; i++)
                {
                    ushort sid = s_resetRoadSegs[i];
                    Vector3 lp, ld;
                    if (!SnapOnSegment(nm, sid, from, dir, false, out lp, out ld)) continue;
                    if (requireDry && !IsPointDry(lp.x, lp.z, lp.y)) continue;
                    float dx = lp.x - from.x;
                    float dy = lp.y - from.y;
                    float dz = lp.z - from.z;
                    float score = dx * dx + dz * dz + vw2 * dy * dy;
                    if (score < best)
                    {
                        best = score;
                        bestPos = lp;
                        bestDir = ld;
                        found = true;
                    }
                }
                if (!found) return false;

                bestDir.y = 0f;
                if (bestDir.sqrMagnitude < 0.0001f) bestDir = dir;
                bestDir.Normalize();
                pos = bestPos;
                dir = bestDir;
                distance = Vector3.Distance(from, bestPos);
                return true;
            }
            catch (Exception e)
            {
                CHLog.WarnOnce("TryFindNearestRoad", "Nearest-road search failed: " + e.Message);
                return false;
            }
        }

        private static Vector3 SegmentForward(ushort segId, Vector3 pref)
        {
            try
            {
                NetManager nm = Singleton<NetManager>.instance;
                if (nm != null && segId != 0)
                {
                    NetSegment seg = nm.m_segments.m_buffer[segId];
                    Vector3 a = nm.m_nodes.m_buffer[seg.m_startNode].m_position;
                    Vector3 b = nm.m_nodes.m_buffer[seg.m_endNode].m_position;
                    Vector3 d = b - a;
                    d.y = 0f;
                    if (d.sqrMagnitude > 0.01f)
                    {
                        d.Normalize();
                        if (Vector3.Dot(d, pref) < 0f) d = -d;
                        return d;
                    }
                }
            }
            catch { }
            return pref;
        }

        // ------------------------------------------------------------------------------------
        // Obstacle probes (multi-point hull sweep)
        // ------------------------------------------------------------------------------------

        public static void ScanObstacles(PlayerVehicle v, ModSettings s, ObstacleScan scan, float dt)
        {
            if (v == null || s == null || scan == null) return;
            scan.Enabled = s.CollisionEnabled && (s.CollideBuildings || s.CollideVehicles || s.CollidePedestrians);
            scan.Generation++;
            if (!scan.Enabled)
            {
                scan.Count = 0;
                for (int i = 0; i < ObstacleScan.MaxProbes; i++) scan.Hit[i] = false;
                return;
            }

            int count = PlayerVehicle.ProbeCount;
            scan.Count = count;
            float dtc = Mathf.Clamp(dt, 0.004f, 0.06f);
            Vector3 pos = v.Position;
            Quaternion rot = v.Rotation;
            Vector3 vel = v.WorldVelocity;
            Vector3 omegaW = v.OmegaWorld;
            float probeH = v.ProbeHeight;
            scan.ProbeHeight = probeH;
            scan.CenterPoint = pos + Vector3.up * probeH;

            for (int i = 0; i < count; i++)
            {
                Vector3 lp, ld;
                byte face;
                v.GetProbeLocal(i, out lp, out ld, out face);
                Vector3 origin = pos + RotVec(rot, lp);
                Vector3 dir = RotVec(rot, ld);
                dir.y = 0f;
                if (dir.sqrMagnitude < 0.0001f) dir = RotVec(rot, Vector3.forward);
                dir.Normalize();

                Vector3 r = origin - v.ComPosition;
                Vector3 vp = vel + Vector3.Cross(omegaW, r);
                float along = Vector3.Dot(vp, dir);
                float reach = PlayerVehicle.ProbeSkin + Mathf.Max(0f, along) * dtc + 0.01f;

                scan.Origins[i] = origin;
                scan.LocalOrigins[i] = lp;
                scan.Dirs[i] = dir;
                scan.LocalDirs[i] = ld;
                scan.Faces[i] = face;
                scan.Allowed[i] = reach;
                scan.Hit[i] = false;
                scan.Distance[i] = 0f;
                scan.HitNormals[i] = -dir;

                try
                {
                    ToolBase.RaycastOutput output;
                    if (CastObstacleRay(new Ray(origin, dir), reach, s, out output))
                    {
                        float d = Vector3.Dot(output.m_hitPos - origin, dir);
                        if (d >= 0f && d <= reach + 0.05f)
                        {
                            scan.Hit[i] = true;
                            scan.Distance[i] = Mathf.Max(0f, d);
                            scan.HitNormals[i] = EstimateHitNormal(origin, dir, reach, s);
                        }
                    }
                }
                catch (Exception e)
                {
                    CHLog.ErrorOnce("ObstacleRaycast", e);
                }
            }
        }

        private static bool CastObstacleRay(Ray ray, float length, ModSettings s, out ToolBase.RaycastOutput output)
        {
            output = default(ToolBase.RaycastOutput);
            ToolBase.RaycastInput input = new ToolBase.RaycastInput(ray, length);
            input.m_ignoreTerrain = true;
            input.m_netService = NoneService();
            input.m_netService2 = NoneService();

            // Buildings (optional, default ON): all services / layers
            if (s.CollideBuildings)
            {
                input.m_buildingService = AllLayersService();
                input.m_ignoreBuildingFlags = Building.Flags.Deleted;
            }
            else
            {
                // ToolBase skips BuildingManager.RayCast entirely when every flag is ignored.
                input.m_ignoreBuildingFlags = Building.Flags.All;
            }

            // Vehicles + parked vehicles (optional, default OFF)
            if (s.CollideVehicles)
            {
                input.m_ignoreVehicleFlags = Vehicle.Flags.Deleted | Vehicle.Flags.Underground | Vehicle.Flags.InsideBuilding;
                input.m_ignoreParkedVehicleFlags = VehicleParked.Flags.Deleted;
            }
            else
            {
                // These exact "ignore everything" values make ToolBase skip VehicleManager.RayCast.
                input.m_ignoreVehicleFlags = Vehicle.AllFlags;
                input.m_ignoreParkedVehicleFlags = VehicleParked.Flags.All;
            }

            // Pedestrians (optional, default OFF)
            if (s.CollidePedestrians)
            {
                input.m_ignoreCitizenFlags = CitizenInstance.Flags.Deleted | CitizenInstance.Flags.Underground | CitizenInstance.Flags.InsideBuilding;
            }
            else
            {
                input.m_ignoreCitizenFlags = CitizenInstance.Flags.All;
            }
            return RayHelper.Cast(input, out output);
        }

        /// <summary>
        /// Estimates the horizontal surface normal at a probe hit by casting two parallel rays
        /// offset to either side. For a flat wall the offset hits land at the same distance
        /// (normal = -dir); for a wall at an angle the difference gives its tangent direction,
        /// which lets the car glance and slide along angled walls instead of stopping dead.
        /// </summary>
        private static Vector3 EstimateHitNormal(Vector3 origin, Vector3 dir, float reach, ModSettings s)
        {
            Vector3 fallback = -dir;
            try
            {
                Vector3 p = Vector3.Cross(Vector3.up, dir);
                p.y = 0f;
                if (p.sqrMagnitude < 0.01f) return fallback;
                p.Normalize();
                float half = 0.30f;
                float len = reach + 1.2f;
                ToolBase.RaycastOutput oPlus, oMinus;
                Vector3 originPlus = origin + p * half;
                Vector3 originMinus = origin - p * half;
                if (!CastObstacleRay(new Ray(originPlus, dir), len, s, out oPlus)) return fallback;
                if (!CastObstacleRay(new Ray(originMinus, dir), len, s, out oMinus)) return fallback;

                float tPlus = Vector3.Dot(oPlus.m_hitPos - originPlus, dir);
                float tMinus = Vector3.Dot(oMinus.m_hitPos - originMinus, dir);
                if (float.IsNaN(tPlus) || float.IsNaN(tMinus)) return fallback;

                float slope = (tPlus - tMinus) / (2f * half);
                if (float.IsNaN(slope) || slope > 2.0f || slope < -2.0f) return fallback;

                Vector3 n = p * slope - dir;
                n.y = 0f;
                if (n.sqrMagnitude < 0.01f) return fallback;
                n.Normalize();
                if (Vector3.Dot(n, dir) > -0.25f) return fallback; // wall not facing this probe
                return n;
            }
            catch
            {
                return fallback;
            }
        }

        private static Vector3 RotVec(Quaternion q, Vector3 v)
        {
            float qx = q.x, qy = q.y, qz = q.z, qw = q.w;
            float tx = 2f * (qy * v.z - qz * v.y);
            float ty = 2f * (qz * v.x - qx * v.z);
            float tz = 2f * (qx * v.y - qy * v.x);
            return new Vector3(
                v.x + qw * tx + (qy * tz - qz * ty),
                v.y + qw * ty + (qz * tx - qx * tz),
                v.z + qw * tz + (qx * ty - qy * tx));
        }

        public static Transform CreateVehicleVisual(VehicleSpec spec, Transform root)
        {
            if (spec == null || root == null || spec.Info == null || spec.Info.m_mesh == null)
                return null;
            try
            {
                // The actual drawing is done by VehicleMeshRenderer with the game's vehicle shader parameters.
                GameObject body = new GameObject("Body");
                body.transform.SetParent(root, false);
                body.layer = root.gameObject.layer;
                return body.transform;
            }
            catch (Exception e)
            {
                CHLog.Error("CreateVehicleVisual failed", e);
                return null;
            }
        }

        // ------------------------------------------------------------------------------------
        // Misc helpers
        // ------------------------------------------------------------------------------------

        /// <summary>
        /// Finds where the view-center ray hits the terrain (ignores roads).
        /// Works at street level and in the zoomed-out map view.
        /// </summary>
        public static Vector3 GetViewGroundPoint(Camera cam, float fallbackY)
        {
            if (cam == null) return new Vector3(0f, fallbackY, 0f);
            Vector3 o = cam.transform.position;
            Vector3 d = cam.transform.forward;
            if (d.y > -0.02f) d = Vector3.down;
            TerrainManager tm = null;
            try { tm = Singleton<TerrainManager>.instance; } catch { }
            if (tm == null) return new Vector3(o.x, fallbackY, o.z);

            float tPrev = 0f;
            float t = 10f;
            bool found = false;
            for (int i = 0; i < 160 && t < 8000f; i++)
            {
                Vector3 p = o + d * t;
                float gy;
                try { gy = tm.SampleDetailHeightSmooth(new Vector3(p.x, 0f, p.z)); } catch { gy = fallbackY; }
                if (p.y <= gy) { found = true; break; }
                tPrev = t;
                float dy = p.y - gy;
                t += Mathf.Clamp(dy * 0.75f, 4f, 250f);
            }
            if (!found) return new Vector3(o.x + d.x * t, fallbackY, o.z + d.z * t);

            float lo = tPrev, hi = t;
            for (int i = 0; i < 12; i++)
            {
                float mid = (lo + hi) * 0.5f;
                Vector3 p = o + d * mid;
                float gy;
                try { gy = tm.SampleDetailHeightSmooth(new Vector3(p.x, 0f, p.z)); } catch { gy = fallbackY; }
                if (p.y <= gy) hi = mid; else lo = mid;
            }
            return o + d * hi;
        }

        public static bool IsGameReady()
        {
            try
            {
                if (!Singleton<LoadingManager>.exists || !Singleton<LoadingManager>.instance.m_loadingComplete) return false;
                if (Singleton<LoadingManager>.instance.m_currentlyLoading) return false;
                if (ToolsModifierControl.cameraController == null) return false;
                if (MainCamera == null) return false;
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
