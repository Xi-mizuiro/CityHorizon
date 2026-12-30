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
        public Vector3[][] LanesF; // all forward car lanes, ordered rightmost -> leftmost; each aligned with Pts (start -> end)
        public Vector3[][] LanesB; // all backward car lanes, ordered rightmost -> leftmost for backward travel; each in travel order (end -> start)
        public float[] Cum;        // cumulative polyline length per point
        public float Length;
        public Vector2 Min, Max;   // world XZ bounding box
        public bool Drivable;      // has at least one car lane
        public bool AllowF;        // start -> end is drivable
        public bool AllowB;        // end -> start is drivable
        public float Speed;        // effective speed used for routing & ETA (m/s)
        public int Tier;           // 0 local road, 1 arterial, 2 highway, 3 pedestrian / path
        public Vector2 StartPos, EndPos; // node centres; Pts[] starts/ends at the node boundary, so the map joins these to close junctions
        public NavRoadClass MapClass; // map draw category: tunnel below ground, raised road, or normal ground road
        public float MapHeight;    // representative height above terrain (m), used to order raised roads low -> high
        public int ArcF = -1;      // arc index travelling StartNode -> EndNode
        public int ArcB = -1;      // arc index travelling EndNode -> StartNode
    }

    /// <summary>Map draw category. The numeric order is also the junction patch order (ground fills last).</summary>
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
        PatchFirst = 3
    }

    public struct NavRoadDrawStep
    {
        public NavRoadDrawKind Kind;
        public int Edge;
        public bool AtStart; // patch arm orientation: true = StartNode end, false = EndNode end
    }

    /// <summary>
    /// Ordered road draw list shared by the baked map and the vector overlay. Continuous
    /// same-class/same-tier road runs are merged across degree-2 nodes and drawn as one unit
    /// (all casings, then all fills), so internal joints never need junction patches. Separate
    /// roads are drawn tunnel -> ground -> raised, minor -> major, raised low -> high; only real
    /// multi-arm junctions receive fill-only patches once all their cased arms are drawn. This
    /// keeps true junctions seamless while nearby unrelated roads retain their separating casing.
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
                    if (carLanes == 0)
                    {
                        tier = 3;
                    }
                    else
                    {
                        bool highwayName = !string.IsNullOrEmpty(info.name)
                                           && info.name.IndexOf("highway", StringComparison.OrdinalIgnoreCase) >= 0;
                        float avgSpd = maxSpeed > 0.05f ? maxSpeed : info.m_averageVehicleLaneSpeed;
                        if (highwayName || avgSpd >= 0.9f || (carLanes >= 4 && info.m_halfWidth >= 14f && avgSpd >= 0.75f))
                            tier = 2;
                        else if (carLanes >= 4 || avgSpd >= 0.7f || info.m_halfWidth >= 14f)
                            tier = 1;
                        else
                            tier = 0;
                    }
                    edge.Tier = tier;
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

            private sealed class DrawChain
            {
                public readonly List<int> Edges = new List<int>(4);
                public NavRoadClass MapClass;
                public int Tier;
                public float Height;
                public int Key;
            }

            private static void AddChainLink(int[] linkA, int[] linkB, int a, int b)
            {
                if (linkA[a] < 0) linkA[a] = b;
                else if (linkB[a] < 0) linkB[a] = b;
                if (linkA[b] < 0) linkA[b] = a;
                else if (linkB[b] < 0) linkB[b] = a;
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
                    NavRoadDrawStep s;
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

                // Chain continuous same-class/same-tier road runs across degree-2 nodes first.
                // Drawing a whole run's casings then its fills removes every internal seam
                // without needing junction fills there, so a nearby road's separating casing
                // never gets erased along the middle of a continuous road.
                int[] linkA = new int[edges.Length];
                int[] linkB = new int[edges.Length];
                for (int i = 0; i < edges.Length; i++) linkA[i] = linkB[i] = -1;
                foreach (KeyValuePair<ushort, List<ArmRef>> pair in adjacency)
                {
                    List<ArmRef> arms = pair.Value;
                    if (arms.Count != 2) continue;
                    int ea = arms[0].Edge, eb = arms[1].Edge;
                    if (ea == eb) continue; // self-loop
                    NavEdge a = edges[ea], b = edges[eb];
                    if (a.Tier >= 3 || b.Tier >= 3) continue;
                    if (a.MapClass != b.MapClass || a.Tier != b.Tier) continue;
                    AddChainLink(linkA, linkB, ea, eb);
                }

                List<DrawChain> chains = new List<DrawChain>();
                bool[] visited = new bool[edges.Length];
                List<int> pending = new List<int>(64);
                for (int i = 0; i < edges.Length; i++)
                {
                    NavEdge seed = edges[i];
                    if (visited[i] || seed == null || seed.Pts == null || seed.Pts.Length < 2) continue;
                    DrawChain chain = new DrawChain();
                    chain.MapClass = seed.MapClass;
                    chain.Tier = seed.Tier;
                    chain.Key = i;
                    pending.Clear();
                    pending.Add(i);
                    visited[i] = true;
                    float sumLen = 0f, sumH = 0f;
                    for (int q = 0; q < pending.Count; q++)
                    {
                        int ei = pending[q];
                        NavEdge e = edges[ei];
                        if (ei < chain.Key) chain.Key = ei;
                        chain.Edges.Add(ei);
                        float len = Mathf.Max(1f, e.Length);
                        sumLen += len;
                        sumH += e.MapHeight * len;
                        int la = linkA[ei], lb = linkB[ei];
                        if (la >= 0 && !visited[la]) { visited[la] = true; pending.Add(la); }
                        if (lb >= 0 && !visited[lb]) { visited[lb] = true; pending.Add(lb); }
                    }
                    chain.Height = sumLen > 0f ? sumH / sumLen : seed.MapHeight;
                    chains.Add(chain);
                }
                int chainCount = chains.Count;
                List<int> baseOrder = new List<int>(chainCount);
                for (int c = 0; c < chainCount; c++) baseOrder.Add(c);
                baseOrder.Sort(delegate(int ia, int ib)
                {
                    DrawChain a = chains[ia], b = chains[ib];
                    int cmp = DrawGroup(a.MapClass).CompareTo(DrawGroup(b.MapClass));
                    if (cmp != 0) return cmp;
                    if (a.MapClass == NavRoadClass.Elevated || a.MapClass == NavRoadClass.Tunnel)
                    {
                        cmp = a.Height.CompareTo(b.Height);
                        if (cmp != 0) return cmp;
                    }
                    cmp = NavRoadRules.TierRank(a.Tier).CompareTo(NavRoadRules.TierRank(b.Tier));
                    if (cmp != 0) return cmp;
                    return a.Key.CompareTo(b.Key);
                });

                // A chain is one continuous casing+fill pass; the rasterisers resolve real
                // over/under crossings per pixel from the road deck height, so no global
                // chain order can ever be trapped by weaving interchanges.
                int[] chainPos = new int[edges.Length];
                for (int i = 0; i < chainPos.Length; i++) chainPos[i] = -1;
                for (int p = 0; p < baseOrder.Count; p++)
                    for (int i = 0; i < chains[baseOrder[p]].Edges.Count; i++)
                        chainPos[chains[baseOrder[p]].Edges[i]] = p;

                // Junction patches only at real junctions. Degree-2 nodes absorbed into a
                // chain are already seamless from the chain's casing pass + fill pass.
                List<ushort>[] triggerAt = new List<ushort>[chainCount];
                foreach (KeyValuePair<ushort, List<ArmRef>> pair in adjacency)
                {
                    List<ArmRef> arms = pair.Value;
                    if (arms.Count < 2) continue;
                    int cased = 0;
                    int maxPos = -1;
                    int firstEdge = -1;
                    bool sameEdgeShape = true;
                    for (int i = 0; i < arms.Count; i++)
                    {
                        int ei = arms[i].Edge;
                        NavEdge e = edges[ei];
                        if (e.Tier >= 3) continue; // paths have no casing and are never patched
                        cased++;
                        if (firstEdge < 0) firstEdge = ei;
                        else if (chainPos[ei] != chainPos[firstEdge]) sameEdgeShape = false;
                        int p = chainPos[ei];
                        if (p > maxPos) maxPos = p;
                    }
                    // Internal node of one merged chain (exactly two same-tier arms in the
                    // same chain): no junction fill, it would only erase a neighbour's casing.
                    bool absorbed = arms.Count == 2 && cased == 2 && firstEdge >= 0
                                    && arms[0].Edge != arms[1].Edge
                                    && edges[arms[0].Edge].Tier < 3 && edges[arms[1].Edge].Tier < 3
                                    && edges[arms[0].Edge].MapClass == edges[arms[1].Edge].MapClass
                                    && edges[arms[0].Edge].Tier == edges[arms[1].Edge].Tier
                                    && sameEdgeShape;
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
                        for (int i = 0; i < chain.Edges.Count; i++)
                        {
                            NavRoadDrawStep c;
                            c.Kind = NavRoadDrawKind.EdgeCasing;
                            c.Edge = chain.Edges[i];
                            c.AtStart = false;
                            steps.Add(c);
                        }
                    }
                    for (int i = 0; i < chain.Edges.Count; i++)
                    {
                        NavRoadDrawStep f;
                        f.Kind = NavRoadDrawKind.EdgeFill;
                        f.Edge = chain.Edges[i];
                        f.AtStart = false;
                        steps.Add(f);
                    }

                    List<ushort> nodes = triggerAt[p];
                    if (nodes == null) continue;
                    nodes.Sort();
                    for (int i = 0; i < nodes.Count; i++)
                        AddPatchSteps(steps, adjacency[nodes[i]], edges);
                }
                return new NavRoadRenderPlan(steps.ToArray());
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