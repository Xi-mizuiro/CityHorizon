using System;
using System.Collections.Generic;
using System.Diagnostics;
using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>One nearest-point result on the drivable road network.</summary>
    public struct NavRoadHit
    {
        public bool Valid;
        public int Edge;
        public Vector2 Point;   // world XZ
        public float U;         // 0..1 along Edge.Pts (start node -> end node)
        public float Dist;      // world metres from the queried point to the road centreline
    }

    /// <summary>A road segment's centreline and drivable directions (read-only snapshot of NetManager).</summary>
    public class NavEdge
    {
        public int Index;
        public ushort SegId;
        public ushort StartNode, EndNode;
        public Vector2[] Pts;      // oriented start node -> end node, world XZ
        public Vector3[] Pts3;     // centreline in 3D (x, road height, z), aligned with Pts
        public Bezier3 Bezier;     // exact centreline Bezier, used for smooth vector map rendering
        public bool HasBezier;
        public float[] PtsRel;     // road deck height above the terrain below it (m), aligned with Pts
        public Vector3[][] LanesF; // all forward car lanes, ordered rightmost -> leftmost; each aligned with Pts (start -> end)
        public Vector3[][] LanesB; // all backward car lanes, ordered rightmost -> leftmost for backward travel; each in travel order (end -> start)
        public float[] Cum;        // cumulative polyline length per point
        public float Length;
        public Vector2 Min, Max;   // world XZ bounding box
        public bool Drivable;      // has at least one car lane
        public bool AllowF;        // start -> end is drivable
        public bool AllowB;        // end -> start is drivable
        public float Speed;        // effective speed used for routing & ETA (m/s)
        public int Tier;           // 0 local road, 1 arterial, 2 highway, 3 pedestrian / path; controls width and draw order
        public int ColorTier;      // 0 secondary/local, 1 arterial, 2 highway, 3 path; controls map colour only
        public Vector2 StartPos, EndPos; // node centres; Pts[] starts/ends at the node boundary, so the map joins these to close junctions
        public NavRoadClass MapClass; // map draw category: tunnel below ground, raised road, or normal ground road
        public float MapHeight;    // representative height above terrain (m), used to order raised roads low -> high
        public int ArcF = -1;      // arc index travelling StartNode -> EndNode
        public int ArcB = -1;      // arc index travelling EndNode -> StartNode
    }

    /// <summary>Map draw category; Tunnel is always painted first, then Ground, then Elevated.</summary>
    public enum NavRoadClass : byte
    {
        Tunnel = 0,
        Elevated = 1,
        Ground = 2
    }

    public enum NavRoadDrawKind : byte
    {
        EdgeCasing = 0,
        EdgeFill = 1,
        PatchStub = 2,
        PatchFirst = 3,
        JoinFill = 4    // fill-only seam cover between two height-band pieces of one edge
    }

    public struct NavRoadDrawStep
    {
        public NavRoadDrawKind Kind;
        public int Edge;
        public bool AtStart; // patch arm orientation: true = StartNode end, false = EndNode end
        public int P0, P1;   // inclusive sample range within Edge.Pts; full edge is 0 .. Length-1
    }

    /// <summary>
    /// Ordered painter's-algorithm draw list shared by the baked map and the vector overlay.
    /// There is deliberately no per-pixel height buffer: every chain is painted as a complete
    /// shape (all casings, then all fills), so strokes are never clipped mid-road. Raised roads
    /// are first cut into height-band pieces whose own vertical span is bounded, merged again
    /// across degree-2 nodes when they fit one band, and painted low -> high; a steep ramp is
    /// therefore ordered correctly at every crossing along it. Fill-only patches close real
    /// junctions and the hidden joints between consecutive height-band pieces.
    /// </summary>
    public sealed class NavRoadRenderPlan
    {
        public static readonly NavRoadRenderPlan Empty = new NavRoadRenderPlan(new NavRoadDrawStep[0]);

        public readonly NavRoadDrawStep[] Steps;

        public NavRoadRenderPlan(NavRoadDrawStep[] steps)
        {
            Steps = steps ?? new NavRoadDrawStep[0];
        }
    }

    internal static class NavRoadRules
    {
        // Average height above terrain above which a segment belongs to the raised-road pass.
        // Low embankments and gentle ground transitions stay in the ground group.
        public const float ElevatedThreshold = 1.5f;

        // Maximum vertical span (metres) of one raised-road drawable chain. Crossing raised roads
        // that clear each other by more than this are guaranteed to be painted in the right order
        // from their chain average height, while flat elevated carriageways still merge into one
        // seamless chain. Sloped ramps are cut into bands of at most this height.
        public const float ElevatedBandSpan = 1.0f;

        public static int TierRank(int tier)
        {
            switch (tier)
            {
                case 3: return 0; // paths first, under road fills
                case 0: return 1;
                case 1: return 2;
                default: return 3; // highways last / most legible
            }
        }
    }

    /// <summary>One directed traversal of a NavEdge. A* states are arcs.</summary>
    public class NavArc
    {
        public int Edge;
        public bool Forward;
        public int FromNode;
        public int ToNode;
        public float Length;
        public float Time;
        public Vector2 DirStart;   // unit travel direction leaving FromNode
        public Vector2 DirEnd;     // unit travel direction arriving at ToNode
    }

    public class NavNode
    {
        public ushort NetId;
        public Vector2 Pos;
        public List<int> Out = new List<int>();
    }

    /// <summary>
    /// City road snapshot used for the map texture, mouse picking and A* routing.
    /// Built on the main thread from NetManager (read-only; never touches the simulation).
    /// </summary>
    public class NavMap
    {
        public const float WorldHalf = 5760f;   // map texture covers [-5760, 5760] in X and Z
        public const float WorldSize = WorldHalf * 2f;
        public const int MapTexSize = 4096;

        public NavEdge[] Edges;
        public int DrivableEdges;
        public NavArc[] Arcs;
        public NavNode[] Nodes;
        public NavRoadRenderPlan RoadPlan;
        public bool Ready;

        private static float SampleSpeed(NetInfo info, int carLanes, float laneSpeed)
        {
            float s = laneSpeed > 0.05f ? laneSpeed : info.m_averageVehicleLaneSpeed;
            if (s <= 0.05f) s = 0.5f;
            return Mathf.Clamp(22f * s, 9f, 29f);
        }

        private static int SampleCount(float length)
        {
            int n = Mathf.CeilToInt(length / 16f);
            return Mathf.Clamp(n, 2, 12);
        }

        private static bool IsNodeUnderground(NetNode n)
        {
            return (n.m_flags & NetNode.Flags.Underground) != 0
                || (n.Info != null && n.Info.m_netAI != null && n.Info.m_netAI.IsUnderground());
        }

        private static float NodeRelHeight(NetNode n)
        {
            float e = n.m_elevation;
            if (IsNodeUnderground(n)) return -Mathf.Max(e, 1f);
            return e;
        }

        private static void BuildCum(NavEdge e)
        {
            int n = e.Pts.Length;
            e.Cum = new float[n];
            float total = 0f;
            for (int i = 1; i < n; i++)
                total += Vector2.Distance(e.Pts[i - 1], e.Pts[i]);
            e.Length = Mathf.Max(0.01f, total);
            float acc = 0f;
            for (int i = 1; i < n; i++)
            {
                acc += Vector2.Distance(e.Pts[i - 1], e.Pts[i]);
                e.Cum[i] = acc;
            }
            Vector2 mn = e.Pts[0], mx = e.Pts[0];
            for (int i = 1; i < n; i++)
            {
                Vector2 p = e.Pts[i];
                if (p.x < mn.x) mn.x = p.x;
                if (p.y < mn.y) mn.y = p.y;
                if (p.x > mx.x) mx.x = p.x;
                if (p.y > mx.y) mx.y = p.y;
            }
            e.Min = mn;
            e.Max = mx;
        }

        public static NavMap Build()
        {
            Builder b = new Builder();
            while (!b.IsDone) b.Step(float.MaxValue);
            return b.Map;
        }

        /// <summary>
        /// Incremental main-thread builder: the full graph scan took ~100 ms on a medium city,
        /// which froze the frame whenever the road network changed. It now processes a small
        /// slice per frame and finalises the graph once all segments have been visited.
        /// </summary>
        public sealed class Builder
        {
            private readonly NavMap m_map = new NavMap();
            private readonly List<NavEdge> m_edges = new List<NavEdge>(4096);
            private readonly NetSegment[] m_segs;
            private readonly NetNode[] m_nodes;
            private readonly NetLane[] m_lanes;
            private readonly Stopwatch m_sw = new Stopwatch();
            private int m_cursor = 1;
            private bool m_done;

            public bool IsDone { get { return m_done; } }
            public NavMap Map { get { return m_map; } }
            public float CpuMs { get { return (float)m_sw.Elapsed.TotalMilliseconds; } }

            public Builder()
            {
                try
                {
                    NetManager nm = Singleton<NetManager>.instance;
                    if (nm != null)
                    {
                        m_segs = nm.m_segments.m_buffer;
                        m_nodes = nm.m_nodes.m_buffer;
                        m_lanes = nm.m_lanes.m_buffer;
                    }
                }
                catch { }
                if (m_segs == null || m_nodes == null || m_lanes == null)
                {
                    FinishEmpty();
                }
            }

            private void FinishEmpty()
            {
                m_map.Edges = new NavEdge[0];
                m_map.Arcs = new NavArc[0];
                m_map.Nodes = new NavNode[0];
                m_map.RoadPlan = NavRoadRenderPlan.Empty;
                m_map.Ready = true;
                m_done = true;
            }

            /// <summary>Processes segments for at most <paramref name="budgetMs"/> of CPU time.</summary>
            public void Step(float budgetMs)
            {
                if (m_done) return;
                double sliceStart = m_sw.Elapsed.TotalMilliseconds;
                m_sw.Start();
                try
                {
                    while (m_cursor < m_segs.Length)
                    {
                        ProcessSegment(m_cursor);
                        m_cursor++;
                        if (m_sw.Elapsed.TotalMilliseconds - sliceStart >= budgetMs) break;
                    }
                    if (m_cursor >= m_segs.Length) Finish();
                }
                catch (Exception e)
                {
                    CHLog.Warn("NavMap build: " + e.Message);
                    Finish();
                }
                finally
                {
                    m_sw.Stop();
                }
            }

            private void ProcessSegment(int id)
            {
                try
                {
                    NetSegment seg = m_segs[id];
                    if ((seg.m_flags & NetSegment.Flags.Created) == 0) return;
                    if ((seg.m_flags & (NetSegment.Flags.Deleted | NetSegment.Flags.Collapsed)) != 0) return;
                    NetInfo info = seg.Info;
                    if (info == null) return;
                    if (info.m_class == null || info.m_class.m_service != ItemClass.Service.Road) return;
                    if (!info.m_requireSegmentRenderers) return;
                    if (seg.m_startNode == 0 || seg.m_endNode == 0) return;
                    if (seg.m_startNode >= m_nodes.Length || seg.m_endNode >= m_nodes.Length) return;
                    if ((m_nodes[seg.m_startNode].m_flags & NetNode.Flags.Created) == 0) return;
                    if ((m_nodes[seg.m_endNode].m_flags & NetNode.Flags.Created) == 0) return;

                    // ---- centreline (3D: the Bezier carries the road deck height, including elevated roads) ----
                    Vector2[] pts;
                    Vector3[] pts3;
                    Bezier3 bz = default(Bezier3);
                    bool hasBz = false;
                    int n = 2;
                    try
                    {
                        bz = seg.GenerateBezier((ushort)id, seg.m_startNode);
                        n = SampleCount(seg.m_averageLength > 0.1f ? seg.m_averageLength : 12f);
                        pts = new Vector2[n + 1];
                        pts3 = new Vector3[n + 1];
                        for (int i = 0; i <= n; i++)
                        {
                            Vector3 p = bz.Position(i / (float)n);
                            pts[i] = new Vector2(p.x, p.z);
                            pts3[i] = p;
                        }
                        hasBz = true;
                    }
                    catch
                    {
                        Vector3 a = m_nodes[seg.m_startNode].m_position;
                        Vector3 b = m_nodes[seg.m_endNode].m_position;
                        n = 1;
                        pts = new Vector2[] { new Vector2(a.x, a.z), new Vector2(b.x, b.z) };
                        pts3 = new Vector3[] { a, b };
                    }

                    // Whole-segment height classification: map layering is a property of each
                    // continuous road, never of individual polyline samples.
                    NetNode startNd = m_nodes[seg.m_startNode];
                    NetNode endNd = m_nodes[seg.m_endNode];
                    bool startUnder = IsNodeUnderground(startNd);
                    bool endUnder = IsNodeUnderground(endNd);
                    float startRel = NodeRelHeight(startNd);
                    float endRel = NodeRelHeight(endNd);
                    float avgRel = (startRel + endRel) * 0.5f;

                    // ---- lane analysis: drivable directions, speed + every driving lane's geometry ----
                    NetInfo.Lane[] laneInfos = info.m_lanes;
                    int carLanes = 0;
                    bool allowF = false, allowB = false;
                    float maxSpeed = 0f;
                    bool inverted = (seg.m_flags & NetSegment.Flags.Invert) != 0;
                    // Candidate lanes keyed by how far they sit to the right of the travel direction
                    // (larger = further right). The guide picks among the whole ordered set per turn.
                    List<KeyValuePair<float, Bezier3>> fwdCands = null, backCands = null;

                    if (laneInfos != null && laneInfos.Length > 0)
                    {
                        // Right-hand side of the travel direction, used to order car lanes right -> left.
                        Vector3 midC = hasBz ? bz.Position(0.5f) : pts3[n / 2];
                        Vector2 tan = hasBz ? new Vector2(bz.Tangent(0.5f).x, bz.Tangent(0.5f).z)
                                            : (pts[pts.Length - 1] - pts[0]);
                        float tanLen = Mathf.Sqrt(tan.x * tan.x + tan.y * tan.y);
                        Vector2 rightF = tanLen > 0.0001f ? new Vector2(tan.y / tanLen, -tan.x / tanLen) : new Vector2(1f, 0f);

                        uint laneId = seg.m_lanes;
                        int li = 0;
                        while (laneId != 0 && laneId < m_lanes.Length && li < laneInfos.Length)
                        {
                            uint nextLane = m_lanes[laneId].m_nextLane;
                            NetInfo.Lane lane = laneInfos[li];
                            if (lane != null
                                && (lane.m_laneType & (NetInfo.LaneType.Vehicle | NetInfo.LaneType.TransportVehicle)) != 0
                                && (lane.m_vehicleType & VehicleInfo.VehicleType.Car) != 0)
                            {
                                carLanes++;
                                NetInfo.Direction dir = lane.m_finalDirection;
                                bool both = dir == NetInfo.Direction.Both || dir == NetInfo.Direction.AvoidBoth;
                                bool backward = ((dir & NetInfo.Direction.Both) == NetInfo.Direction.Backward)
                                                || ((dir & NetInfo.Direction.AvoidBoth) == NetInfo.Direction.AvoidForward);
                                // Same XOR the game uses when laying out lane props (NetLane.RefreshInstance).
                                bool fwdOk = both || backward == inverted;
                                bool backOk = both || backward != inverted;
                                if (fwdOk) allowF = true;
                                if (backOk) allowB = true;
                                if (lane.m_speedLimit > maxSpeed) maxSpeed = lane.m_speedLimit;

                                // Lane bezier = real 3D driving-lane centreline (start node -> end node).
                                Bezier3 lz = m_lanes[laneId].m_bezier;
                                Vector3 lm = lz.Position(0.5f);
                                if (!float.IsNaN(lm.x) && !float.IsNaN(lm.y) && !float.IsNaN(lm.z)
                                    && Mathf.Abs(lm.y - midC.y) < 6f)
                                {
                                    float ox = lm.x - midC.x, oz = lm.z - midC.z;
                                    if (ox * ox + oz * oz < 900f)
                                    {
                                        float scoreF = ox * rightF.x + oz * rightF.y;
                                        if (fwdOk)
                                        {
                                            if (fwdCands == null) fwdCands = new List<KeyValuePair<float, Bezier3>>(4);
                                            fwdCands.Add(new KeyValuePair<float, Bezier3>(scoreF, lz));
                                        }
                                        if (backOk)
                                        {
                                            if (backCands == null) backCands = new List<KeyValuePair<float, Bezier3>>(4);
                                            backCands.Add(new KeyValuePair<float, Bezier3>(-scoreF, lz));
                                        }
                                    }
                                }
                            }
                            laneId = nextLane;
                            li++;
                        }
                    }

                    Vector3[][] lanesF = null, lanesB = null;
                    try
                    {
                        lanesF = SampleLanes(fwdCands, n, false);
                        lanesB = SampleLanes(backCands, n, true);
                    }
                    catch
                    {
                        lanesF = null; lanesB = null;
                    }

                    NavEdge edge = new NavEdge();
                    edge.Index = m_edges.Count;
                    edge.SegId = (ushort)id;
                    edge.StartNode = seg.m_startNode;
                    edge.EndNode = seg.m_endNode;
                    Vector3 sn = m_nodes[seg.m_startNode].m_position;
                    Vector3 en = m_nodes[seg.m_endNode].m_position;
                    edge.StartPos = new Vector2(sn.x, sn.z);
                    edge.EndPos = new Vector2(en.x, en.z);
                    // Keep the Bezier samples clipped to the node boundary. On bend nodes the
                    // segment Bezier stops at the node boundary, well short of NetNode.m_position;
                    // replacing the first/last sample with m_position cuts across the bend and
                    // leaves a gap across the road. The map rasterisers bridge these clipped
                    // endpoints to StartPos/EndPos instead.
                    edge.Pts = pts;
                    edge.Pts3 = pts3;
                    edge.Bezier = bz;
                    edge.HasBezier = hasBz;
                    // Height used for map layering must be clearance above the local terrain, not
                    // absolute world Y: terrain varies by hundreds of metres across a city, so a
                    // long highway chain's average absolute Y says nothing about the deck height
                    // where it is actually crossed by another road.
                    float[] rel = new float[pts.Length];
                    float relSum = 0f;
                    for (int i = 0; i < pts.Length; i++)
                    {
                        float ground = GameBridge.SampleTerrainY(pts[i].x, pts[i].y, pts3[i].y);
                        float r = pts3[i].y - ground;
                        if (float.IsNaN(r) || float.IsInfinity(r)) r = 0f;
                        rel[i] = r;
                        relSum += r;
                    }
                    float sampledRel = pts.Length > 0 ? relSum / pts.Length : avgRel;
                    if (sampledRel > avgRel) avgRel = sampledRel;
                    edge.PtsRel = rel;
                    edge.LanesF = lanesF;
                    edge.LanesB = lanesB;
                    if (startUnder || endUnder)
                        edge.MapClass = NavRoadClass.Tunnel;
                    else if (avgRel > NavRoadRules.ElevatedThreshold)
                        edge.MapClass = NavRoadClass.Elevated;
                    else
                        edge.MapClass = NavRoadClass.Ground;
                    edge.MapHeight = avgRel;
                    BuildCum(edge);
                    edge.Drivable = carLanes > 0 && (allowF || allowB);
                    edge.AllowF = allowF && carLanes > 0;
                    edge.AllowB = allowB && carLanes > 0;

                    int tier;
                    int colorTier;
                    if (carLanes == 0)
                    {
                        tier = 3;
                        colorTier = 3;
                    }
                    else
                    {
                        bool highwayName = !string.IsNullOrEmpty(info.name)
                                           && info.name.IndexOf("highway", StringComparison.OrdinalIgnoreCase) >= 0;
                        float avgSpd = maxSpeed > 0.05f ? maxSpeed : info.m_averageVehicleLaneSpeed;
                        // Tier drives map stroke width and painter's-algorithm priority. Keep its
                        // historical rules so the existing road thickness / junction layering stays stable.
                        if (highwayName || avgSpd >= 0.9f || (carLanes >= 4 && info.m_halfWidth >= 14f && avgSpd >= 0.75f))
                            tier = 2;
                        else if (carLanes >= 4 || avgSpd >= 0.7f || info.m_halfWidth >= 14f)
                            tier = 1;
                        else
                            tier = 0;

                        // Colour hierarchy is intentionally independent from stroke width. In game
                        // units 1.0 = 50 km/h and 2.0 = 100 km/h, so only roads limited to 100 km/h
                        // or more (or explicitly named highway) keep the highway tone; 6+ equivalent
                        // lanes (or a wide, fast 4-lane arterial) read as arterial; ordinary
                        // 4-lane-or-narrower streets read as secondary/local. A one-way road counts
                        // its lanes twice so a 3-lane one-way avenue compares with a two-way 6-lane
                        // road instead of falling to local.
                        int effectiveLanes = carLanes * ((allowF != allowB) ? 2 : 1);
                        // NetInfo lane m_speedLimit is normalized so 1.0 = 50 km/h, 2.0 = 100 km/h.
                        const float GameKmhPerSpeedUnit = 50f;
                        const float HighwayMinSpeedKmh = 100f;
                        const float ArterialMinSpeedKmh = 50f;
                        float speedKmh = avgSpd * GameKmhPerSpeedUnit;
                        bool wideFastArterial = effectiveLanes >= 4 && info.m_halfWidth >= 14f
                                                && speedKmh >= ArterialMinSpeedKmh;
                        if (highwayName || speedKmh >= HighwayMinSpeedKmh)
                            colorTier = 2;
                        else if (effectiveLanes >= 6 || wideFastArterial)
                            colorTier = 1;
                        else
                            colorTier = 0;
                    }
                    edge.Tier = tier;
                    edge.ColorTier = colorTier;
                    edge.Speed = SampleSpeed(info, carLanes, maxSpeed);
                    m_edges.Add(edge);
                }
                catch (Exception e)
                {
                    CHLog.Warn("NavMap build: " + e.Message);
                }
            }

            private void Finish()
            {
                if (m_done) return;
                m_map.Edges = m_edges.ToArray();
                int drivable = 0;
                for (int i = 0; i < m_map.Edges.Length; i++) if (m_map.Edges[i].Drivable) drivable++;
                m_map.DrivableEdges = drivable;
                try
                {
                    m_map.RoadPlan = BuildRoadRenderPlan(m_map.Edges);
                }
                catch (Exception e)
                {
                    CHLog.Warn("NavMap render plan: " + e.Message);
                    m_map.RoadPlan = NavRoadRenderPlan.Empty;
                }
                m_map.BuildGraph();
                m_map.Ready = true;
                m_done = true;
            }

            private struct ArmRef
            {
                public int Edge;
                public bool AtStart;
            }

            private struct FragRef
            {
                public int Edge;
                public int P0, P1;          // inclusive sample range in Edge.Pts
                public NavRoadClass MapClass;
                public int Tier;
                public float MinY, MaxY, AvgY, Length;
            }

            private struct JoinRef
            {
                public int Edge;
                public int Point;
                public int FragA, FragB;
            }

            private sealed class DrawChain
            {
                public readonly List<int> Frags = new List<int>(4);
                public NavRoadClass MapClass;
                public int Tier;
                public float AvgY;
                public int KeyEdge;
                public int KeyPoint;
            }

            private static void AddArm(Dictionary<ushort, List<ArmRef>> map, ushort node, int edge, bool atStart)
            {
                if (node == 0) return;
                List<ArmRef> list;
                if (!map.TryGetValue(node, out list))
                {
                    list = new List<ArmRef>(4);
                    map[node] = list;
                }
                ArmRef arm;
                arm.Edge = edge;
                arm.AtStart = atStart;
                list.Add(arm);
            }

            private static int DrawGroup(NavRoadClass cls)
            {
                switch (cls)
                {
                    case NavRoadClass.Tunnel: return 0;
                    case NavRoadClass.Ground: return 1;
                    default: return 2; // elevated above everything else
                }
            }

            private static void AddChainLink(int[] linkA, int[] linkB, int a, int b)
            {
                if (linkA[a] < 0) linkA[a] = b;
                else if (linkB[a] < 0) linkB[a] = b;
                if (linkA[b] < 0) linkA[b] = a;
                else if (linkB[b] < 0) linkB[b] = a;
            }

            private static float EdgeRelY(NavEdge e, int i)
            {
                float[] r = e.PtsRel;
                if (r == null || r.Length == 0) return e.MapHeight;
                if (i < 0) i = 0; else if (i >= r.Length) i = r.Length - 1;
                return r[i];
            }

            private static int AddFragment(List<FragRef> frags, NavEdge e, int edgeIndex, int p0, int p1)
            {
                FragRef f = new FragRef();
                f.Edge = edgeIndex;
                f.P0 = p0;
                f.P1 = p1;
                f.MapClass = e.MapClass;
                f.Tier = e.Tier;
                float y0 = EdgeRelY(e, p0);
                f.MinY = y0;
                f.MaxY = y0;
                float len = 0f, weightedY = 0f;
                Vector2 prev = e.Pts[p0];
                float prevY = y0;
                for (int k = p0 + 1; k <= p1; k++)
                {
                    Vector2 cur = e.Pts[k];
                    float y = EdgeRelY(e, k);
                    float dx = cur.x - prev.x, dy = cur.y - prev.y;
                    float sl = Mathf.Sqrt(dx * dx + dy * dy);
                    len += sl;
                    weightedY += (prevY + y) * 0.5f * sl;
                    if (y < f.MinY) f.MinY = y;
                    if (y > f.MaxY) f.MaxY = y;
                    prev = cur;
                    prevY = y;
                }
                f.Length = len;
                f.AvgY = len > 0.0001f ? weightedY / len : (f.MinY + f.MaxY) * 0.5f;
                frags.Add(f);
                return frags.Count - 1;
            }

            private static int ComparePatchArms(ArmRef a, ArmRef b, NavEdge[] edges)
            {
                NavEdge ea = edges[a.Edge], eb = edges[b.Edge];
                int cmp = ((int)ea.MapClass).CompareTo((int)eb.MapClass);
                if (cmp != 0) return cmp;
                if (ea.MapClass == NavRoadClass.Elevated)
                {
                    cmp = ea.MapHeight.CompareTo(eb.MapHeight);
                    if (cmp != 0) return cmp;
                }
                cmp = NavRoadRules.TierRank(ea.Tier).CompareTo(NavRoadRules.TierRank(eb.Tier));
                if (cmp != 0) return cmp;
                cmp = a.Edge.CompareTo(b.Edge);
                if (cmp != 0) return cmp;
                if (a.AtStart == b.AtStart) return 0;
                return a.AtStart ? -1 : 1;
            }

            private static void AddPatchSteps(List<NavRoadDrawStep> steps, List<ArmRef> arms, NavEdge[] edges)
            {
                if (arms == null || arms.Count < 2) return;
                List<ArmRef> valid = new List<ArmRef>(arms.Count);
                for (int i = 0; i < arms.Count; i++)
                {
                    ArmRef arm = arms[i];
                    NavEdge e = edges[arm.Edge];
                    if (e == null || e.Pts == null || e.Pts.Length < 2) continue;
                    if (e.Tier >= 3) continue; // paths have no casing to patch over
                    valid.Add(arm);
                }
                if (valid.Count < 2) return;
                valid.Sort(delegate(ArmRef a, ArmRef b) { return ComparePatchArms(a, b, edges); });
                for (int i = 0; i < valid.Count; i++)
                {
                    ArmRef arm = valid[i];
                    NavEdge e = edges[arm.Edge];
                    int last = e.Pts.Length - 1;
                    Vector2 node = arm.AtStart ? e.StartPos : e.EndPos;
                    Vector2 boundary = arm.AtStart ? e.Pts[0] : e.Pts[last];
                    NavRoadDrawStep s = default(NavRoadDrawStep);
                    s.P0 = 0;
                    s.P1 = 0;
                    if ((node - boundary).sqrMagnitude >= 0.04f)
                    {
                        s.Kind = NavRoadDrawKind.PatchStub;
                        s.Edge = arm.Edge;
                        s.AtStart = arm.AtStart;
                        steps.Add(s);
                    }
                    s.Kind = NavRoadDrawKind.PatchFirst;
                    s.Edge = arm.Edge;
                    s.AtStart = arm.AtStart;
                    steps.Add(s);
                }
            }

            private static List<int> OrderChainFragments(List<int> comp, int[] linkA, int[] linkB)
            {
                int start = comp[0];
                for (int i = 0; i < comp.Count; i++)
                {
                    int f = comp[i];
                    int deg = (linkA[f] >= 0 ? 1 : 0) + (linkB[f] >= 0 ? 1 : 0);
                    if (deg <= 1) { start = f; break; }
                }
                List<int> ordered = new List<int>(comp.Count);
                HashSet<int> seen = new HashSet<int>();
                int prev = -1, cur = start;
                while (cur >= 0 && seen.Add(cur))
                {
                    ordered.Add(cur);
                    int next = -1;
                    int a = linkA[cur], b = linkB[cur];
                    if (a >= 0 && a != prev) next = a;
                    else if (b >= 0 && b != prev) next = b;
                    prev = cur;
                    cur = next;
                }
                if (ordered.Count < comp.Count)
                {
                    for (int i = 0; i < comp.Count; i++)
                    {
                        if (seen.Add(comp[i])) ordered.Add(comp[i]);
                    }
                }
                return ordered;
            }

            private static void AppendSplitChains(List<DrawChain> chains, List<int> ordered,
                List<FragRef> frags, NavEdge[] edges)
            {
                int n = ordered.Count;
                if (n == 0) return;
                FragRef seed = frags[ordered[0]];
                int tier = Mathf.Clamp(seed.Tier, 0, NavTextureBuilder.TierWidth.Length - 1);
                // TierWidth is expressed in map texels, not metres: baked road radius in world
                // space is half the width times the world size of one map texel.
                float texelWorld = WorldSize / (float)MapTexSize;
                float roadR = NavTextureBuilder.TierWidth[tier] * 0.5f * texelWorld;
                // Two non-adjacent parts of the same continuous chain only lose their casing when
                // their fills actually overlap. Keep such parts in separate draw passes so the
                // later pass paints its casing ring on top, exactly like two separate roads.
                float conflictDist = roadR * 2f + 0.15f;
                float arcSkip = roadR * 2f + 4f;
                bool elevated = seed.MapClass == NavRoadClass.Elevated;

                float[] startArc = new float[n];
                float[] endArc = new float[n];
                float[] bx0 = new float[n];
                float[] bx1 = new float[n];
                float[] by0 = new float[n];
                float[] by1 = new float[n];
                float acc = 0f;
                for (int i = 0; i < n; i++)
                {
                    FragRef f = frags[ordered[i]];
                    startArc[i] = acc;
                    acc += Mathf.Max(0.01f, f.Length);
                    endArc[i] = acc;
                    NavEdge e = edges[f.Edge];
                    Vector2 p0 = e.Pts[f.P0];
                    float minX = p0.x, maxX = p0.x, minY = p0.y, maxY = p0.y;
                    for (int k = f.P0 + 1; k <= f.P1; k++)
                    {
                        Vector2 p = e.Pts[k];
                        if (p.x < minX) minX = p.x;
                        if (p.x > maxX) maxX = p.x;
                        if (p.y < minY) minY = p.y;
                        if (p.y > maxY) maxY = p.y;
                    }
                    bx0[i] = minX; bx1[i] = maxX; by0[i] = minY; by1[i] = maxY;
                }

                int groupStart = 0;
                float gMinY = frags[ordered[0]].MinY;
                float gMaxY = frags[ordered[0]].MaxY;
                for (int j = 1; j < n; j++)
                {
                    FragRef fj = frags[ordered[j]];
                    bool cut = false;
                    if (elevated && (Mathf.Max(gMaxY, fj.MaxY) - Mathf.Min(gMinY, fj.MinY) > NavRoadRules.ElevatedBandSpan))
                    {
                        cut = true;
                    }
                    if (!cut)
                    {
                        for (int k = groupStart; k < j; k++)
                        {
                            if (startArc[j] - endArc[k] <= arcSkip) continue;
                            if (bx1[k] + conflictDist < bx0[j] || bx1[j] + conflictDist < bx0[k] ||
                                by1[k] + conflictDist < by0[j] || by1[j] + conflictDist < by0[k]) continue;
                            FragRef fk = frags[ordered[k]];
                            if (FragmentsWithin(edges[fk.Edge], fk.P0, fk.P1,
                                    edges[fj.Edge], fj.P0, fj.P1, conflictDist))
                            {
                                cut = true;
                                break;
                            }
                        }
                    }
                    if (cut && j > groupStart)
                    {
                        AppendChainGroup(chains, ordered, groupStart, j, frags);
                        groupStart = j;
                        gMinY = fj.MinY;
                        gMaxY = fj.MaxY;
                        continue;
                    }
                    if (fj.MinY < gMinY) gMinY = fj.MinY;
                    if (fj.MaxY > gMaxY) gMaxY = fj.MaxY;
                }
                AppendChainGroup(chains, ordered, groupStart, n, frags);
            }

            private static void AppendChainGroup(List<DrawChain> chains, List<int> ordered,
                int from, int toExclusive, List<FragRef> frags)
            {
                if (toExclusive <= from) return;
                FragRef seed = frags[ordered[from]];
                DrawChain chain = new DrawChain();
                chain.MapClass = seed.MapClass;
                chain.Tier = seed.Tier;
                chain.KeyEdge = seed.Edge;
                chain.KeyPoint = seed.P0;
                float sumLen = 0f, sumY = 0f;
                for (int i = from; i < toExclusive; i++)
                {
                    FragRef f = frags[ordered[i]];
                    if (f.Edge < chain.KeyEdge || (f.Edge == chain.KeyEdge && f.P0 < chain.KeyPoint))
                    {
                        chain.KeyEdge = f.Edge;
                        chain.KeyPoint = f.P0;
                    }
                    chain.Frags.Add(ordered[i]);
                    float len = Mathf.Max(0.01f, f.Length);
                    sumLen += len;
                    sumY += f.AvgY * len;
                }
                chain.AvgY = sumLen > 0f ? sumY / sumLen : seed.AvgY;
                chains.Add(chain);
            }

            private static float PointSegDistSq(Vector2 p, Vector2 a, Vector2 b)
            {
                float vx = b.x - a.x, vy = b.y - a.y;
                float l2 = vx * vx + vy * vy;
                float t = l2 > 1e-8f ? ((p.x - a.x) * vx + (p.y - a.y) * vy) / l2 : 0f;
                if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
                float qx = a.x + vx * t - p.x;
                float qy = a.y + vy * t - p.y;
                return qx * qx + qy * qy;
            }

            private static float Cross2(Vector2 a, Vector2 b, Vector2 c)
            {
                return (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
            }

            private static bool SegmentsWithin(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float limitSq)
            {
                float c1 = Cross2(a, b, c), c2 = Cross2(a, b, d);
                float c3 = Cross2(c, d, a), c4 = Cross2(c, d, b);
                if (((c1 > 0f && c2 < 0f) || (c1 < 0f && c2 > 0f)) &&
                    ((c3 > 0f && c4 < 0f) || (c3 < 0f && c4 > 0f)))
                    return true;
                if (PointSegDistSq(a, c, d) <= limitSq) return true;
                if (PointSegDistSq(b, c, d) <= limitSq) return true;
                if (PointSegDistSq(c, a, b) <= limitSq) return true;
                if (PointSegDistSq(d, a, b) <= limitSq) return true;
                return false;
            }

            private static bool FragmentsWithin(NavEdge ea, int a0, int a1, NavEdge eb, int b0, int b1, float limit)
            {
                float lim2 = limit * limit;
                for (int i = a0; i < a1; i++)
                {
                    Vector2 a = ea.Pts[i], b = ea.Pts[i + 1];
                    for (int j = b0; j < b1; j++)
                    {
                        if (SegmentsWithin(a, b, eb.Pts[j], eb.Pts[j + 1], lim2)) return true;
                    }
                }
                return false;
            }

            private static NavRoadRenderPlan BuildRoadRenderPlan(NavEdge[] edges)
            {
                if (edges == null || edges.Length == 0) return NavRoadRenderPlan.Empty;

                Dictionary<ushort, List<ArmRef>> adjacency =
                    new Dictionary<ushort, List<ArmRef>>(Mathf.Max(64, edges.Length));
                for (int i = 0; i < edges.Length; i++)
                {
                    NavEdge e = edges[i];
                    if (e == null || e.Pts == null || e.Pts.Length < 2) continue;
                    AddArm(adjacency, e.StartNode, i, true);
                    AddArm(adjacency, e.EndNode, i, false);
                }

                // ---- cut raised roads into height-band fragments -------------------------------
                // Flat/fixed-elevation segments stay whole; only a steep ramp whose own vertical
                // span exceeds one band is split. Every fragment carries its actual average deck
                // height, so painter order follows the real crossing height all along a ramp.
                List<FragRef> frags = new List<FragRef>(edges.Length + 32);
                List<JoinRef> joinRefs = new List<JoinRef>();
                int[] fragFirst = new int[edges.Length];
                int[] fragLast = new int[edges.Length];
                for (int i = 0; i < edges.Length; i++) fragFirst[i] = fragLast[i] = -1;
                for (int ei = 0; ei < edges.Length; ei++)
                {
                    NavEdge e = edges[ei];
                    if (e == null || e.Pts == null || e.Pts.Length < 2) continue;
                    int last = e.Pts.Length - 1;
                    if (e.MapClass != NavRoadClass.Elevated || last < 2)
                    {
                        int fi = AddFragment(frags, e, ei, 0, last);
                        fragFirst[ei] = fragLast[ei] = fi;
                        continue;
                    }
                    int s = 0;
                    float curMin = EdgeRelY(e, 0), curMax = curMin;
                    int prevFrag = -1;
                    for (int k = 1; k <= last; k++)
                    {
                        float y = EdgeRelY(e, k);
                        float nmn = Mathf.Min(curMin, y), nmx = Mathf.Max(curMax, y);
                        if (nmx - nmn > NavRoadRules.ElevatedBandSpan && k - 1 > s)
                        {
                            int fi = AddFragment(frags, e, ei, s, k - 1);
                            if (fragFirst[ei] < 0) fragFirst[ei] = fi;
                            if (prevFrag >= 0)
                            {
                                JoinRef jr = new JoinRef();
                                jr.Edge = ei; jr.Point = s; jr.FragA = prevFrag; jr.FragB = fi;
                                joinRefs.Add(jr);
                            }
                            prevFrag = fi;
                            s = k - 1;
                            curMin = curMax = EdgeRelY(e, s);
                            nmn = Mathf.Min(curMin, y);
                            nmx = Mathf.Max(curMax, y);
                        }
                        curMin = nmn;
                        curMax = nmx;
                    }
                    int lastFi = AddFragment(frags, e, ei, s, last);
                    if (fragFirst[ei] < 0) fragFirst[ei] = lastFi;
                    if (prevFrag >= 0)
                    {
                        JoinRef jr = new JoinRef();
                        jr.Edge = ei; jr.Point = s; jr.FragA = prevFrag; jr.FragB = lastFi;
                        joinRefs.Add(jr);
                    }
                    fragLast[ei] = lastFi;
                }

                // Link height-band fragments across degree-2 nodes only when the combined chain
                // stays inside one band. Same-class/tier roads broken into separate bands stay
                // separate chains and get a fill-only seam patch at that node instead.
                Dictionary<ushort, List<int>> nodeFrags =
                    new Dictionary<ushort, List<int>>(Mathf.Max(64, edges.Length));
                for (int fi = 0; fi < frags.Count; fi++)
                {
                    FragRef f = frags[fi];
                    NavEdge e = edges[f.Edge];
                    int last = e.Pts.Length - 1;
                    if (f.P0 == 0 && e.StartNode != 0) AddFragArm(nodeFrags, e.StartNode, fi);
                    if (f.P1 == last && e.EndNode != 0) AddFragArm(nodeFrags, e.EndNode, fi);
                }
                int[] linkA = new int[frags.Count];
                int[] linkB = new int[frags.Count];
                for (int i = 0; i < frags.Count; i++) linkA[i] = linkB[i] = -1;
                foreach (KeyValuePair<ushort, List<int>> pair in nodeFrags)
                {
                    List<int> arms = pair.Value;
                    if (arms.Count != 2) continue;
                    int fa = arms[0], fb = arms[1];
                    if (fa == fb) continue;
                    FragRef a = frags[fa], b = frags[fb];
                    if (a.Edge == b.Edge) continue; // self-loop
                    if (a.Tier >= 3 || b.Tier >= 3) continue;
                    if (a.MapClass != b.MapClass || a.Tier != b.Tier) continue;
                    if (a.MapClass == NavRoadClass.Elevated)
                    {
                        float span = Mathf.Max(a.MaxY, b.MaxY) - Mathf.Min(a.MinY, b.MinY);
                        if (span > NavRoadRules.ElevatedBandSpan) continue;
                    }
                    AddChainLink(linkA, linkB, fa, fb);
                }

                List<DrawChain> chains = new List<DrawChain>();
                bool[] visited = new bool[frags.Count];
                List<int> pending = new List<int>(64);
                for (int i = 0; i < frags.Count; i++)
                {
                    if (visited[i]) continue;
                    pending.Clear();
                    pending.Add(i);
                    visited[i] = true;
                    for (int q = 0; q < pending.Count; q++)
                    {
                        int fi = pending[q];
                        int la = linkA[fi], lb = linkB[fi];
                        if (la >= 0 && !visited[la]) { visited[la] = true; pending.Add(la); }
                        if (lb >= 0 && !visited[lb]) { visited[lb] = true; pending.Add(lb); }
                    }
                    List<int> ordered = OrderChainFragments(pending, linkA, linkB);
                    AppendSplitChains(chains, ordered, frags, edges);
                }
                int chainCount = chains.Count;
                List<int> baseOrder = new List<int>(chainCount);
                for (int c = 0; c < chainCount; c++) baseOrder.Add(c);
                baseOrder.Sort(delegate(int ia, int ib)
                {
                    DrawChain a = chains[ia], b = chains[ib];
                    int cmp = DrawGroup(a.MapClass).CompareTo(DrawGroup(b.MapClass));
                    if (cmp != 0) return cmp;
                    if (a.MapClass == NavRoadClass.Elevated)
                    {
                        cmp = a.AvgY.CompareTo(b.AvgY);
                        if (cmp != 0) return cmp;
                    }
                    cmp = NavRoadRules.TierRank(a.Tier).CompareTo(NavRoadRules.TierRank(b.Tier));
                    if (cmp != 0) return cmp;
                    cmp = a.KeyEdge.CompareTo(b.KeyEdge);
                    if (cmp != 0) return cmp;
                    return a.KeyPoint.CompareTo(b.KeyPoint);
                });

                int[] chainPos = new int[frags.Count];
                for (int i = 0; i < chainPos.Length; i++) chainPos[i] = -1;
                for (int p = 0; p < baseOrder.Count; p++)
                    for (int i = 0; i < chains[baseOrder[p]].Frags.Count; i++)
                        chainPos[chains[baseOrder[p]].Frags[i]] = p;

                List<JoinRef>[] joinAt = new List<JoinRef>[chainCount];
                for (int i = 0; i < joinRefs.Count; i++)
                {
                    JoinRef jr = joinRefs[i];
                    int p = Mathf.Max(chainPos[jr.FragA], chainPos[jr.FragB]);
                    if (p < 0) continue;
                    if (joinAt[p] == null) joinAt[p] = new List<JoinRef>(2);
                    joinAt[p].Add(jr);
                }

                // Junction patches at real junctions and at degree-2 nodes whose fragments were
                // split into different chains (height band or self-approach split).
                List<ushort>[] triggerAt = new List<ushort>[chainCount];
                foreach (KeyValuePair<ushort, List<ArmRef>> pair in adjacency)
                {
                    List<ArmRef> arms = pair.Value;
                    if (arms.Count < 2) continue;
                    int cased = 0;
                    int maxPos = -1;
                    int firstEdge = -1;
                    int firstFrag = -1;
                    bool sameChain = true;
                    for (int i = 0; i < arms.Count; i++)
                    {
                        int ei = arms[i].Edge;
                        NavEdge e = edges[ei];
                        if (e.Tier >= 3) continue; // paths have no casing and are never patched
                        cased++;
                        int fi = arms[i].AtStart ? fragFirst[ei] : fragLast[ei];
                        if (firstEdge < 0) { firstEdge = ei; firstFrag = fi; }
                        else if (chainPos[fi] != chainPos[firstFrag]) sameChain = false;
                        int p = chainPos[fi];
                        if (p > maxPos) maxPos = p;
                    }
                    bool absorbed = arms.Count == 2 && cased == 2 && firstEdge >= 0
                                    && arms[0].Edge != arms[1].Edge
                                    && edges[arms[0].Edge].Tier < 3 && edges[arms[1].Edge].Tier < 3
                                    && edges[arms[0].Edge].MapClass == edges[arms[1].Edge].MapClass
                                    && edges[arms[0].Edge].Tier == edges[arms[1].Edge].Tier
                                    && sameChain;
                    if (absorbed || cased < 2 || maxPos < 0) continue;
                    if (triggerAt[maxPos] == null) triggerAt[maxPos] = new List<ushort>(2);
                    triggerAt[maxPos].Add(pair.Key);
                }

                List<NavRoadDrawStep> steps = new List<NavRoadDrawStep>(edges.Length * 2 + 64);
                for (int p = 0; p < baseOrder.Count; p++)
                {
                    DrawChain chain = chains[baseOrder[p]];
                    if (chain.Tier < 3)
                    {
                        for (int i = 0; i < chain.Frags.Count; i++)
                        {
                            FragRef f = frags[chain.Frags[i]];
                            NavRoadDrawStep c = default(NavRoadDrawStep);
                            c.Kind = NavRoadDrawKind.EdgeCasing;
                            c.Edge = f.Edge;
                            c.P0 = f.P0;
                            c.P1 = f.P1;
                            steps.Add(c);
                        }
                    }
                    for (int i = 0; i < chain.Frags.Count; i++)
                    {
                        FragRef f = frags[chain.Frags[i]];
                        NavRoadDrawStep s = default(NavRoadDrawStep);
                        s.Kind = NavRoadDrawKind.EdgeFill;
                        s.Edge = f.Edge;
                        s.P0 = f.P0;
                        s.P1 = f.P1;
                        steps.Add(s);
                    }

                    List<JoinRef> joins = joinAt[p];
                    if (joins != null)
                    {
                        for (int i = 0; i < joins.Count; i++)
                        {
                            JoinRef jr = joins[i];
                            NavRoadDrawStep js = default(NavRoadDrawStep);
                            js.Kind = NavRoadDrawKind.JoinFill;
                            js.Edge = jr.Edge;
                            js.P0 = jr.Point;
                            steps.Add(js);
                        }
                    }

                    List<ushort> nodes = triggerAt[p];
                    if (nodes == null) continue;
                    nodes.Sort();
                    for (int i = 0; i < nodes.Count; i++)
                        AddPatchSteps(steps, adjacency[nodes[i]], edges);
                }
                return new NavRoadRenderPlan(steps.ToArray());
            }

            private static void AddFragArm(Dictionary<ushort, List<int>> map, ushort node, int frag)
            {
                List<int> list;
                if (!map.TryGetValue(node, out list))
                {
                    list = new List<int>(4);
                    map[node] = list;
                }
                list.Add(frag);
            }
        }

        /// <summary>
        /// Samples every candidate lane of one travel direction into arrays aligned with the edge
        /// samples. Ordered rightmost -> leftmost (candidates are keyed by right-hand offset, so a
        /// plain descending sort does it). Backward-travel lanes are stored in travel order
        /// (end node -> start node) just like the old single LaneB.
        /// </summary>
        private static Vector3[][] SampleLanes(List<KeyValuePair<float, Bezier3>> cands, int n, bool reverseTravel)
        {
            if (cands == null || cands.Count == 0) return null;
            cands.Sort(delegate(KeyValuePair<float, Bezier3> a, KeyValuePair<float, Bezier3> b)
            {
                return b.Key.CompareTo(a.Key);
            });
            Vector3[][] result = new Vector3[cands.Count][];
            for (int k = 0; k < cands.Count; k++)
            {
                Bezier3 bz = cands[k].Value;
                Vector3[] arr = new Vector3[n + 1];
                for (int i = 0; i <= n; i++) arr[i] = bz.Position(i / (float)n);
                if (reverseTravel)
                {
                    Vector3[] rev = new Vector3[n + 1];
                    for (int j = 0; j <= n; j++) rev[j] = arr[n - j];
                    arr = rev;
                }
                result[k] = arr;
            }
            return result;
        }

        private void BuildGraph()
        {
            List<NavNode> nodes = new List<NavNode>(1024);
            List<NavArc> arcs = new List<NavArc>(4096);
            int maxNetNodes = 32768;
            try { maxNetNodes = Mathf.Max(maxNetNodes, Singleton<NetManager>.instance.m_nodes.m_buffer.Length); } catch { }
            int[] nodeMap = new int[maxNetNodes];
            for (int i = 0; i < nodeMap.Length; i++) nodeMap[i] = -1;

            NetManager nm = null;
            try { nm = Singleton<NetManager>.instance; } catch { }
            if (nm == null)
            {
                Nodes = nodes.ToArray();
                Arcs = arcs.ToArray();
                return;
            }
            NetNode[] netNodes = nm.m_nodes.m_buffer;

            for (int ei2 = 0; ei2 < Edges.Length; ei2++)
            {
                NavEdge e = Edges[ei2];
                if (!e.Drivable) continue;
                ushort sNode = e.StartNode, eNode = e.EndNode;
                if (sNode >= nodeMap.Length || eNode >= nodeMap.Length) continue;
                if ((netNodes[sNode].m_flags & NetNode.Flags.Created) == 0) continue;
                if ((netNodes[eNode].m_flags & NetNode.Flags.Created) == 0) continue;
                int si = nodeMap[sNode];
                if (si < 0)
                {
                    si = nodes.Count;
                    nodeMap[sNode] = si;
                    NavNode nn = new NavNode();
                    nn.NetId = sNode;
                    Vector3 p = netNodes[sNode].m_position;
                    nn.Pos = new Vector2(p.x, p.z);
                    nodes.Add(nn);
                }
                int ei = nodeMap[eNode];
                if (ei < 0)
                {
                    ei = nodes.Count;
                    nodeMap[eNode] = ei;
                    NavNode nn = new NavNode();
                    nn.NetId = eNode;
                    Vector3 p = netNodes[eNode].m_position;
                    nn.Pos = new Vector2(p.x, p.z);
                    nodes.Add(nn);
                }

                Vector2 dirStart = TangentFwd(e, true);
                Vector2 dirEnd = TangentFwd(e, false);
                if (e.AllowF)
                {
                    NavArc a = new NavArc();
                    a.Edge = e.Index;
                    a.Forward = true;
                    a.FromNode = si;
                    a.ToNode = ei;
                    a.Length = e.Length;
                    a.Time = e.Length / Mathf.Max(1f, e.Speed);
                    a.DirStart = dirStart;
                    a.DirEnd = dirEnd;
                    e.ArcF = arcs.Count;
                    nodes[si].Out.Add(arcs.Count);
                    arcs.Add(a);
                }
                if (e.AllowB)
                {
                    NavArc a = new NavArc();
                    a.Edge = e.Index;
                    a.Forward = false;
                    a.FromNode = ei;
                    a.ToNode = si;
                    a.Length = e.Length;
                    a.Time = e.Length / Mathf.Max(1f, e.Speed);
                    a.DirStart = -dirEnd;
                    a.DirEnd = -dirStart;
                    e.ArcB = arcs.Count;
                    nodes[ei].Out.Add(arcs.Count);
                    arcs.Add(a);
                }
            }

            Nodes = nodes.ToArray();
            Arcs = arcs.ToArray();
        }

        private static Vector2 TangentFwd(NavEdge e, bool atStart)
        {
            Vector2[] p = e.Pts;
            if (p.Length < 2) return new Vector2(0f, 1f);
            Vector2 d;
            if (atStart)
            {
                int k = 1;
                while (k < p.Length - 1 && Vector2.Distance(p[0], p[k]) < 0.05f) k++;
                d = p[k] - p[0];
            }
            else
            {
                int k = p.Length - 2;
                while (k > 0 && Vector2.Distance(p[p.Length - 1], p[k]) < 0.05f) k--;
                d = p[p.Length - 1] - p[k];
            }
            float m = d.magnitude;
            return m > 0.0001f ? d / m : new Vector2(0f, 1f);
        }

        /// <summary>Nearest point on any drivable road centreline within maxDist.</summary>
        public bool TryPick(Vector2 p, float maxDist, out NavRoadHit hit)
        {
            hit = new NavRoadHit();
            if (Edges == null || Edges.Length == 0) return false;
            float best = maxDist > 0f ? maxDist : float.MaxValue;
            bool found = false;
            for (int i = 0; i < Edges.Length; i++)
            {
                NavEdge e = Edges[i];
                if (!e.Drivable) continue;
                if (p.x < e.Min.x - best || p.x > e.Max.x + best || p.y < e.Min.y - best || p.y > e.Max.y + best) continue;
                Vector2[] pts = e.Pts;
                for (int k = 1; k < pts.Length; k++)
                {
                    Vector2 a = pts[k - 1], b = pts[k];
                    Vector2 ab = b - a;
                    float len2 = ab.x * ab.x + ab.y * ab.y;
                    float t = len2 > 0.00001f ? Mathf.Clamp01(((p.x - a.x) * ab.x + (p.y - a.y) * ab.y) / len2) : 0f;
                    Vector2 q = a + ab * t;
                    float dx = p.x - q.x, dy = p.y - q.y;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    if (d < best)
                    {
                        best = d;
                        found = true;
                        hit.Valid = true;
                        hit.Edge = i;
                        hit.Point = q;
                        hit.U = Mathf.Clamp01((e.Cum[k - 1] + Mathf.Sqrt(len2) * t) / e.Length);
                        hit.Dist = d;
                    }
                }
            }
            return found;
        }

        /// <summary>Point on edge e at fraction u along the polyline (0 = start node, 1 = end node).</summary>
        public static Vector2 PointAt(NavEdge e, float u)
        {
            u = Mathf.Clamp01(u);
            float d = u * e.Length;
            Vector2[] pts = e.Pts;
            if (pts.Length == 1) return pts[0];
            for (int k = 1; k < pts.Length; k++)
            {
                if (e.Cum[k] >= d || k == pts.Length - 1)
                {
                    float segLen = e.Cum[k] - e.Cum[k - 1];
                    float t = segLen > 0.00001f ? Mathf.Clamp01((d - e.Cum[k - 1]) / segLen) : 0f;
                    return Vector2.Lerp(pts[k - 1], pts[k], t);
                }
            }
            return pts[pts.Length - 1];
        }
    }
}