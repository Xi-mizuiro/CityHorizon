using System;
using System.Collections.Generic;
using UnityEngine;

namespace CityHorizon
{
    public enum TurnKind
    {
        Continue = 0,
        SlightLeft = 1,
        Left = 2,
        SharpLeft = 3,
        SlightRight = 4,
        Right = 5,
        SharpRight = 6,
        Uturn = 7,
        Arrive = 8
    }

    /// <summary>A turn event along the route (cumulative distance from route start).</summary>
    public struct NavTurnEvent
    {
        public float Cum;
        public TurnKind Kind;
        public Vector2 Pos;      // world XZ
    }

    /// <summary>Planned polyline route with turn events, ETA and guidance helpers.</summary>
    public class NavRoute
    {
        public Vector2[] Points;
        public Vector3[] Path3;   // driving-lane centreline in 3D (x, road height, z)
        public float[] Cum3;      // route distance (same units as Cum) for each Path3 point
        public ushort[] SegIds;   // road segment id that owns each Path3 point (0 at junctions)
        public float[] Cum;
        public float Length;
        public NavTurnEvent[] Turns;
        public Vector2 DestPos;
        public Vector3 DestPos3;  // destination on its driving lane in 3D
        public float EtaSeconds;
        public int MapVersion;
        public int DestEdge;
        public float DestU;

        /// <summary>Closest point on the route (optionally windowed around a progress hint).</summary>
        public void Project(Vector2 p, float hintProgress, bool useWindow, out float progress, out float dist, out Vector2 nearest)
        {
            progress = 0f; dist = float.MaxValue; nearest = Points != null && Points.Length > 0 ? Points[0] : p;
            if (Points == null || Points.Length < 2) return;
            int bestSeg = 0;
            float bestT = 0f, bestD2 = float.MaxValue;
            int first = 1, last = Points.Length - 1;
            if (useWindow && hintProgress > 0f)
            {
                // search a window ahead of the hint (never jump back to an already passed part)
                first = 1; last = Points.Length - 1;
                int lo = -1, hi = -1;
                for (int k = 1; k < Points.Length; k++)
                {
                    if (Cum[k] >= hintProgress - 25f && lo < 0) lo = k;
                    if (Cum[k - 1] <= hintProgress + 120f) hi = k;
                }
                if (lo < 0) lo = 1;
                if (hi < lo) hi = Mathf.Min(Points.Length - 1, lo);
                first = lo; last = hi;
            }
            else
            {
                first = 1; last = Points.Length - 1;
            }
            for (int k = first; k <= last; k++)
            {
                Vector2 a = Points[k - 1], b = Points[k];
                Vector2 ab = b - a;
                float len2 = ab.x * ab.x + ab.y * ab.y;
                float t = len2 > 0.00001f ? Mathf.Clamp01(((p.x - a.x) * ab.x + (p.y - a.y) * ab.y) / len2) : 0f;
                Vector2 q = a + ab * t;
                float dx = p.x - q.x, dy = p.y - q.y;
                float d2 = dx * dx + dy * dy;
                if (d2 < bestD2)
                {
                    bestD2 = d2; bestSeg = k; bestT = t;
                }
            }
            progress = Cum[bestSeg - 1] + (Cum[bestSeg] - Cum[bestSeg - 1]) * bestT;
            dist = Mathf.Sqrt(bestD2);
            nearest = Vector2.Lerp(Points[bestSeg - 1], Points[bestSeg], bestT);
        }

        public NavTurnEvent NextTurn(float progress, out float remaining)
        {
            remaining = Mathf.Max(0f, Length - progress);
            float bestDist = float.MaxValue;
            NavTurnEvent best = new NavTurnEvent();
            best.Kind = TurnKind.Arrive;
            best.Cum = Length;
            best.Pos = DestPos;
            bestDist = Mathf.Max(0f, Length - progress);
            if (Turns != null)
            {
                for (int i = 0; i < Turns.Length; i++)
                {
                    float d = Turns[i].Cum - progress;
                    if (d > -2f)
                    {
                        if (d < bestDist) { bestDist = d; best = Turns[i]; }
                        break;
                    }
                }
            }
            return best;
        }
    }

    /// <summary>A* over directed road arcs with turn penalties. Allocation-light, runs only on
    /// destination change / deviation / city rebuild - never per frame.</summary>
    public class NavRouter
    {
        private const float ReversePenalty = 8f;

        private NavMap m_map;
        private float[] m_g;
        private int[] m_parent;
        private bool[] m_closed;
        private int[] m_heap;
        private float[] m_heapF;
        private int m_heapCount;

        public static NavRoute Compute(NavMap map, Vector2 startPos, Vector2 startDir, float startSnapMax,
                                       Vector2 destPos, float destSnapMax, int mapVersion)
        {
            NavRouter r = new NavRouter();
            return r.Run(map, startPos, startDir, startSnapMax, destPos, destSnapMax, mapVersion);
        }

        private void HeapPush(int state, float f)
        {
            if (m_heapCount >= m_heap.Length)
            {
                int cap = Mathf.Max(16, m_heap.Length * 2);
                int[] nh = new int[cap]; float[] nf = new float[cap];
                Array.Copy(m_heap, nh, m_heapCount);
                Array.Copy(m_heapF, nf, m_heapCount);
                m_heap = nh; m_heapF = nf;
            }
            int i = m_heapCount++;
            while (i > 0)
            {
                int p = (i - 1) >> 1;
                if (m_heapF[p] <= f) break;
                m_heap[i] = m_heap[p]; m_heapF[i] = m_heapF[p];
                i = p;
            }
            m_heap[i] = state; m_heapF[i] = f;
        }

        private int HeapPop(out float f)
        {
            int top = m_heap[0];
            f = m_heapF[0];
            m_heapCount--;
            if (m_heapCount > 0)
            {
                int last = m_heap[m_heapCount];
                float lastF = m_heapF[m_heapCount];
                int i = 0;
                while (true)
                {
                    int l = i * 2 + 1, r = l + 1;
                    if (l >= m_heapCount) break;
                    int c = (r < m_heapCount && m_heapF[r] < m_heapF[l]) ? r : l;
                    if (m_heapF[c] >= lastF) break;
                    m_heap[i] = m_heap[c]; m_heapF[i] = m_heapF[c];
                    i = c;
                }
                m_heap[i] = last; m_heapF[i] = lastF;
            }
            return top;
        }

        private static float Heuristic(Vector2 pos, Vector2 dest)
        {
            return Vector2.Distance(pos, dest) / 32f;
        }

        private static float TurnPenalty(Vector2 d1, Vector2 d2)
        {
            float dot = Mathf.Clamp(d1.x * d2.x + d1.y * d2.y, -1f, 1f);
            float ang = Mathf.Acos(dot) * Mathf.Rad2Deg;
            if (ang < 20f) return 0.15f;
            if (ang < 50f) return 0.6f;
            if (ang < 100f) return 1.8f;
            if (ang < 150f) return 3.5f;
            return 6f;
        }

        private static TurnKind ClassifyTurn(Vector2 d1, Vector2 d2)
        {
            float dot = Mathf.Clamp(d1.x * d2.x + d1.y * d2.y, -1f, 1f);
            float ang = Mathf.Acos(dot) * Mathf.Rad2Deg;
            if (ang < 18f) return TurnKind.Continue;
            float cross = d1.x * d2.y - d1.y * d2.x; // > 0 = left turn (X east, Y north)
            if (ang >= 158f) return TurnKind.Uturn;
            if (cross >= 0f)
            {
                if (ang < 45f) return TurnKind.SlightLeft;
                if (ang < 125f) return TurnKind.Left;
                return TurnKind.SharpLeft;
            }
            if (ang < 45f) return TurnKind.SlightRight;
            if (ang < 125f) return TurnKind.Right;
            return TurnKind.SharpRight;
        }

        private int ReverseArc(int arc)
        {
            NavArc a = m_map.Arcs[arc];
            NavEdge e = m_map.Edges[a.Edge];
            return a.Forward ? e.ArcB : e.ArcF;
        }

        private static int DirArcOnEdge(NavEdge e, bool forward)
        {
            return forward ? e.ArcF : e.ArcB;
        }

        private NavRoute Run(NavMap map, Vector2 startPos, Vector2 startDir, float startSnapMax,
                             Vector2 destPos, float destSnapMax, int mapVersion)
        {
            m_map = map;
            if (map == null || map.Arcs == null || map.Arcs.Length == 0) return null;
            NavRoadHit sh, dh;
            if (!map.TryPick(startPos, startSnapMax, out sh)) return null;
            if (!map.TryPick(destPos, destSnapMax, out dh)) return null;
            NavEdge sEdge = map.Edges[sh.Edge];
            NavEdge dEdge = map.Edges[dh.Edge];

            // choose travel direction on the start edge closest to the vehicle heading
            bool startF = sEdge.AllowF;
            if (sEdge.AllowF && sEdge.AllowB)
            {
                NavArc af = map.Arcs[sEdge.ArcF], ab = map.Arcs[sEdge.ArcB];
                float dotF = af.DirStart.x * startDir.x + af.DirStart.y * startDir.y;
                float dotB = ab.DirStart.x * startDir.x + ab.DirStart.y * startDir.y;
                startF = dotF >= dotB;
            }
            int startArc = DirArcOnEdge(sEdge, startF);
            if (startArc < 0) return null;
            NavArc sa = map.Arcs[startArc];
            float fStart = startF ? sh.U : 1f - sh.U;

            int n = map.Arcs.Length;
            m_g = new float[n];
            m_parent = new int[n];
            m_closed = new bool[n];
            m_heap = new int[256];
            m_heapF = new float[256];
            m_heapCount = 0;
            for (int i = 0; i < n; i++) { m_g[i] = float.MaxValue; m_parent[i] = -1; }

            // ---- direct arrival on the same arc (destination ahead of us) ----
            if (sh.Edge == dh.Edge)
            {
                float fDest = startF ? dh.U : 1f - dh.U;
                if (fDest >= fStart - 0.0005f)
                {
                    NavRoute direct = BuildEdgeSubRoute(sEdge, startF, fStart, fDest, sh.Point, dh.Point, mapVersion, dh);
                    if (direct != null) return direct;
                }
            }

            // ---- seed arcs leaving startArc.ToNode ----
            NavNode exitNode = map.Nodes[sa.ToNode];
            float remStart = (1f - fStart) * sa.Time;
            int rev = ReverseArc(startArc);
            for (int k = 0; k < exitNode.Out.Count; k++)
            {
                int b = exitNode.Out[k];
                if (b == rev && exitNode.Out.Count > 1) continue;
                NavArc ba = map.Arcs[b];
                float cost = remStart + (b == rev ? ReversePenalty : TurnPenalty(sa.DirEnd, ba.DirStart));
                if (cost < m_g[b])
                {
                    m_g[b] = cost;
                    m_parent[b] = -2; // seeded directly from start arc
                    HeapPush(b, cost + Heuristic(map.Nodes[ba.ToNode].Pos, dh.Point));
                }
            }

            // ---- A* ----
            int goalArc = -1;
            float goalTotal = float.MaxValue;
            float fGoal = 0f;
            while (m_heapCount > 0)
            {
                float f;
                int a = HeapPop(out f);
                if (m_closed[a]) continue;
                m_closed[a] = true;
                if (f > goalTotal + 0.0001f) break;
                NavArc aa = map.Arcs[a];
                if (aa.Edge == dh.Edge)
                {
                    float fDestOnA = aa.Forward ? dh.U : 1f - dh.U;
                    float total = m_g[a] + fDestOnA * aa.Time;
                    if (total < goalTotal)
                    {
                        goalTotal = total; goalArc = a; fGoal = fDestOnA;
                    }
                }
                // expand
                NavNode node = map.Nodes[aa.ToNode];
                int revA = ReverseArc(a);
                for (int k = 0; k < node.Out.Count; k++)
                {
                    int b = node.Out[k];
                    if (m_closed[b]) continue;
                    if (b == revA && node.Out.Count > 1) continue;
                    NavArc ba = map.Arcs[b];
                    float step = aa.Time + (b == revA ? ReversePenalty : TurnPenalty(aa.DirEnd, ba.DirStart));
                    float ng = m_g[a] + step;
                    if (ng < m_g[b])
                    {
                        m_g[b] = ng;
                        m_parent[b] = a;
                        HeapPush(b, ng + Heuristic(map.Nodes[ba.ToNode].Pos, dh.Point));
                    }
                }
            }
            if (goalArc < 0) return null;

            // ---- reconstruct arc chain: startArc -> [seeded arcs ...] -> goalArc ----
            // Parent links always end at a seeded arc (parent == -2). Never stop early at startArc:
            // a one-way loop (or a cul-de-sac round trip) may legitimately re-enter the starting
            // arc after going around the block, and that loop must stay in the polyline.
            List<int> chain = new List<int>(16);
            int cur = goalArc;
            int guard = 0;
            while (cur >= 0 && guard++ < 100000)
            {
                chain.Add(cur);
                int par = m_parent[cur];
                if (par == -2) break;
                if (par < 0) { chain.Clear(); break; }
                cur = par;
            }
            if (chain.Count == 0) return null;
            chain.Reverse();
            chain.Insert(0, startArc);

            // ---- build polyline + 3D lane path + turn events ----
            List<Vector2> pts = new List<Vector2>(128);
            List<NavTurnEvent> turns = new List<NavTurnEvent>(12);
            List<float> turnCumCheck = new List<float>();
            List<Vector3> lanePts = new List<Vector3>(192);
            List<float> laneS = new List<float>(192);
            List<ushort> laneSeg = new List<ushort>(192);
            float cum = 0f;
            float startEdgeDist = startF ? fStart * sEdge.Length : sEdge.Length - fStart * sEdge.Length;
            pts.Add(sh.Point);
            lanePts.Add(LanePointAtEdgeDistance(sEdge, startEdgeDist, startF));
            laneS.Add(0f);
            laneSeg.Add(sEdge.SegId);
            float eta = 0f;

            // remainder of start arc
            float lenStart = sa.Length;
            float startMeters = fStart * lenStart;
            AppendEdgeRange(pts, lanePts, laneS, laneSeg, ref cum, sEdge, startF, startMeters, lenStart);
            eta += (1f - fStart) * sa.Time;
            float plannedLen = (1f - fStart) * lenStart;

            // subsequent arcs
            NavArc prev = sa;
            float prevEndCum = cum;
            for (int i = 1; i < chain.Count; i++)
            {
                int ai = chain[i];
                NavArc a = map.Arcs[ai];
                NavEdge e = map.Edges[a.Edge];
                bool last = i == chain.Count - 1;

                // turn event at the junction before this arc
                TurnKind kind = ClassifyTurn(prev.DirEnd, a.DirStart);
                if (kind != TurnKind.Continue)
                {
                    NavTurnEvent ev = new NavTurnEvent();
                    ev.Cum = cum;
                    ev.Kind = kind;
                    ev.Pos = pts.Count > 0 ? pts[pts.Count - 1] : Vector2.zero;
                    turns.Add(ev);
                }

                if (last)
                {
                    float endMeters = fGoal * a.Length;
                    AppendEdgeRange(pts, lanePts, laneS, laneSeg, ref cum, e, a.Forward, 0f, endMeters);
                    eta += fGoal * a.Time;
                    plannedLen += endMeters;
                }
                else
                {
                    AppendEdgeRange(pts, lanePts, laneS, laneSeg, ref cum, e, a.Forward, 0f, a.Length);
                    eta += a.Time;
                    plannedLen += a.Length;
                }
                prev = a;
                prevEndCum = cum;
            }

            // arrival event
            NavEdge destEdge = map.Edges[dh.Edge];
            Vector3 dest3 = LanePointAtEdgeDistance(destEdge, dh.U * destEdge.Length, prev.Forward);
            AddPoint2D(pts, dh.Point, ref cum);
            // recompute cum strictly from final points
            float[] cumArr = new float[pts.Count];
            float totalLen = 0f;
            for (int i = 1; i < pts.Count; i++)
            {
                totalLen += Vector2.Distance(pts[i - 1], pts[i]);
                cumArr[i] = totalLen;
            }
            // drop degenerate tail turns beyond destination
            for (int i = turns.Count - 1; i >= 0; i--)
            {
                if (turns[i].Cum > totalLen + 1.5f) turns.RemoveAt(i);
            }
            NavTurnEvent arrive = new NavTurnEvent();
            arrive.Cum = totalLen;
            arrive.Kind = TurnKind.Arrive;
            arrive.Pos = dh.Point;
            turns.Add(arrive);

            // Ensure the 3D lane path finishes exactly on the destination lane point.
            if (lanePts.Count == 0)
            {
                lanePts.Add(dest3); laneS.Add(totalLen); laneSeg.Add(destEdge.SegId);
            }
            else
            {
                Vector3 tail = lanePts[lanePts.Count - 1];
                float ddx = tail.x - dest3.x, ddz = tail.z - dest3.z;
                if (ddx * ddx + ddz * ddz > 0.04f)
                {
                    lanePts.Add(dest3); laneS.Add(totalLen); laneSeg.Add(destEdge.SegId);
                }
                else
                {
                    lanePts[lanePts.Count - 1] = dest3;
                    laneS[laneS.Count - 1] = totalLen;
                    laneSeg[laneSeg.Count - 1] = destEdge.SegId;
                }
            }

            NavRoute route = new NavRoute();
            route.Points = pts.ToArray();
            route.Cum = cumArr;
            route.Path3 = SanitizeLane(lanePts, dest3);
            route.Cum3 = NormalizeCum3(laneS, route.Path3.Length, totalLen);
            route.SegIds = PadSegIds(laneSeg, route.Path3.Length);
            route.Length = totalLen;
            route.Turns = turns.ToArray();
            route.DestPos = dh.Point;
            route.DestPos3 = dest3;
            route.EtaSeconds = Mathf.Max(1f, eta * (totalLen / Mathf.Max(0.1f, plannedLen)));
            route.MapVersion = mapVersion;
            route.DestEdge = dh.Edge;
            route.DestU = dh.U;
            return route;
        }

        private NavRoute BuildEdgeSubRoute(NavEdge e, bool forward, float fStart, float fDest, Vector2 a, Vector2 b, int mapVersion, NavRoadHit dh)
        {
            List<Vector2> pts = new List<Vector2>(8);
            List<Vector3> lanePts = new List<Vector3>(16);
            List<float> laneS = new List<float>(16);
            List<ushort> laneSeg = new List<ushort>(16);
            float cum = 0f;
            float len = e.Length;
            float startEdgeDist = forward ? fStart * len : len - fStart * len;
            Vector3 a3 = LanePointAtEdgeDistance(e, startEdgeDist, forward);
            Vector3 b3 = LanePointAtEdgeDistance(e, dh.U * len, forward);
            pts.Add(a);
            lanePts.Add(a3);
            laneS.Add(0f);
            laneSeg.Add(e.SegId);
            AppendEdgeRange(pts, lanePts, laneS, laneSeg, ref cum, e, forward, fStart * len, fDest * len);
            float[] cumArr = new float[pts.Count];
            float total = 0f;
            for (int i = 1; i < pts.Count; i++)
            {
                total += Vector2.Distance(pts[i - 1], pts[i]);
                cumArr[i] = total;
            }
            if (total < 0.2f)
            {
                // Degenerate same-spot route (destination click right under the car): build a tiny
                // synthetic 0.2 m segment so Points and Cum always stay the same length and
                // Project()/route rendering never index past the cumulative array.
                Vector2 d = b - a;
                float m = Mathf.Sqrt(d.x * d.x + d.y * d.y);
                Vector2 b2 = m > 0.0001f ? a + d * (0.2f / m) : a + new Vector2(0f, 0.2f);
                pts.Clear();
                lanePts.Clear();
                laneS.Clear();
                laneSeg.Clear();
                pts.Add(a); pts.Add(b2);
                lanePts.Add(a3); lanePts.Add(b3);
                laneS.Add(0f); laneS.Add(0.2f);
                laneSeg.Add(e.SegId); laneSeg.Add(e.SegId);
                cumArr = new float[] { 0f, 0.2f };
                total = 0.2f;
            }
            else if (lanePts.Count > 0)
            {
                Vector3 tail = lanePts[lanePts.Count - 1];
                float ddx = tail.x - b3.x, ddz = tail.z - b3.z;
                if (ddx * ddx + ddz * ddz > 0.04f)
                {
                    lanePts.Add(b3); laneS.Add(total); laneSeg.Add(e.SegId);
                }
                else
                {
                    lanePts[lanePts.Count - 1] = b3;
                    laneS[laneS.Count - 1] = total;
                    laneSeg[laneSeg.Count - 1] = e.SegId;
                }
            }
            NavRoute route = new NavRoute();
            route.Points = pts.ToArray();
            route.Cum = cumArr;
            route.Path3 = SanitizeLane(lanePts, b3);
            route.Cum3 = NormalizeCum3(laneS, route.Path3.Length, total);
            route.SegIds = PadSegIds(laneSeg, route.Path3.Length);
            route.Length = total;
            NavTurnEvent arrive = new NavTurnEvent();
            arrive.Cum = total; arrive.Kind = TurnKind.Arrive; arrive.Pos = b;
            route.Turns = new NavTurnEvent[] { arrive };
            route.DestPos = b;
            route.DestPos3 = b3;
            route.EtaSeconds = total / Mathf.Max(1f, e.Speed);
            route.MapVersion = mapVersion;
            route.DestEdge = dh.Edge;
            route.DestU = dh.U;
            return route;
        }

        /// <summary>Guarantees every 3D lane point is finite.</summary>
        private static Vector3[] SanitizeLane(List<Vector3> lane, Vector3 fallback)
        {
            int count = lane.Count;
            Vector3[] arr = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                Vector3 p = i < lane.Count ? lane[i] : fallback;
                if (float.IsNaN(p.x) || float.IsNaN(p.y) || float.IsNaN(p.z) || float.IsInfinity(p.y))
                    p = i > 0 ? arr[i - 1] : fallback;
                arr[i] = p;
            }
            return arr;
        }

        /// <summary>Pads/truncates the per-point segment id list to match the sanitized 3D path.</summary>
        private static ushort[] PadSegIds(List<ushort> seg, int count)
        {
            ushort[] arr = new ushort[count];
            int n = Mathf.Min(count, seg.Count);
            for (int i = 0; i < n; i++) arr[i] = seg[i];
            return arr;
        }

        /// <summary>Clamps the 3D-path route distances so binary search always sees a sorted table.</summary>
        private static float[] NormalizeCum3(List<float> s, int count, float totalLen)
        {
            float[] arr = new float[count];
            float prev = 0f;
            for (int i = 0; i < count; i++)
            {
                float v = i < s.Count ? s[i] : prev;
                if (float.IsNaN(v) || float.IsInfinity(v)) v = prev;
                if (v < prev) v = prev;
                if (v > totalLen) v = totalLen;
                arr[i] = v;
                prev = v;
            }
            if (count > 0) arr[count - 1] = totalLen;
            return arr;
        }

        private static void AddPoint2D(List<Vector2> pts, Vector2 p, ref float cum)
        {
            if (pts.Count == 0)
            {
                pts.Add(p);
                return;
            }
            Vector2 last = pts[pts.Count - 1];
            float dx = p.x - last.x, dy = p.y - last.y;
            float d2 = dx * dx + dy * dy;
            if (d2 < 0.0036f) return; // < 6 cm
            cum += Mathf.Sqrt(d2);
            pts.Add(p);
        }

        private static void AddLanePoint(List<Vector3> lane, List<float> laneS, List<ushort> laneSeg, Vector3 p, float s, ushort segId)
        {
            if (lane.Count > 0)
            {
                Vector3 last = lane[lane.Count - 1];
                float dx = p.x - last.x, dy = p.y - last.y, dz = p.z - last.z;
                if (dx * dx + dy * dy + dz * dz < 0.0025f) return; // < 5 cm
            }
            lane.Add(p);
            laneS.Add(s);
            laneSeg.Add(segId);
        }

        /// <summary>
        /// Connects the previous edge's lane end to the next edge's lane start with a small
        /// quadratic arc inside the junction. Without this the lane path jumped straight from one
        /// corner of the intersection to a sample metres down the next road, making the 3D guide
        /// fold over itself / swing wildly at turns.
        /// </summary>
        private static void AddJunctionConnector(List<Vector3> lane, List<float> laneS, List<ushort> laneSeg,
            Vector3 nextStart, Vector3 nextAfter, float sNode)
        {
            if (lane.Count < 2) return;
            Vector3 p0 = lane[lane.Count - 1];
            float gx = nextStart.x - p0.x, gz = nextStart.z - p0.z;
            float gap = Mathf.Sqrt(gx * gx + gz * gz);
            if (gap < 0.35f || gap > 55f) return;

            Vector3 t0 = p0 - lane[lane.Count - 2];
            t0.y = 0f;
            Vector3 t2 = nextAfter - nextStart;
            t2.y = 0f;
            float m0 = t0.x * t0.x + t0.z * t0.z;
            float m2 = t2.x * t2.x + t2.z * t2.z;
            if (m0 < 0.0001f) return;
            float inv0 = 1f / Mathf.Sqrt(m0);
            t0.x *= inv0; t0.z *= inv0;

            float midX = (p0.x + nextStart.x) * 0.5f;
            float midZ = (p0.z + nextStart.z) * 0.5f;
            float cx = midX, cz = midZ;
            if (m2 > 0.0001f)
            {
                float inv2 = 1f / Mathf.Sqrt(m2);
                t2.x *= inv2; t2.z *= inv2;
                float cross = t0.x * t2.z - t0.z * t2.x;
                if (Mathf.Abs(cross) > 0.18f)
                {
                    float dx = nextStart.x - p0.x, dz = nextStart.z - p0.z;
                    float s = (dx * t2.z - dz * t2.x) / cross;
                    if (s > 0.4f && s < 34f)
                    {
                        float ix = p0.x + t0.x * s, iz = p0.z + t0.z * s;
                        float ex = ix - midX, ez = iz - midZ;
                        if (ex * ex + ez * ez < gap * gap * 3.4f)
                        {
                            cx = ix; cz = iz;
                        }
                    }
                }
            }
            float cy = (p0.y + nextStart.y) * 0.5f;
            Vector3 ctrl = new Vector3(cx, cy, cz);
            for (int j = 1; j <= 3; j++)
            {
                float t = j * 0.25f, u = 1f - t;
                Vector3 q = p0 * (u * u) + ctrl * (2f * u * t) + nextStart * (t * t);
                AddLanePoint(lane, laneS, laneSeg, q, sNode, 0);
            }
        }

        /// <summary>Append centreline points for the route polyline and lane points for the 3D guide.</summary>
        private static void AppendEdgeRange(List<Vector2> pts, List<Vector3> lanePts, List<float> laneS, List<ushort> laneSeg,
            ref float cum, NavEdge e, bool forward, float fromM, float toM)
        {
            if (toM < fromM) toM = fromM;
            Vector2[] p = e.Pts;
            float[] c = e.Cum;
            int n = p.Length;
            float s0 = cum;
            float span = toM - fromM;
            float startEdge = forward ? fromM : e.Length - fromM;
            float endEdge = forward ? toM : e.Length - toM;

            AddPoint2D(pts, PointAtDistance(e, startEdge), ref cum);
            Vector3 laneStart = LanePointAtEdgeDistance(e, startEdge, forward);
            float tangStep = Mathf.Min(3f, span * 0.5f);
            Vector3 laneAfter = span > 0.6f
                ? LanePointAtEdgeDistance(e, forward ? startEdge + tangStep : startEdge - tangStep, forward)
                : LanePointAtEdgeDistance(e, endEdge, forward);
            if (lanePts.Count > 0) AddJunctionConnector(lanePts, laneS, laneSeg, laneStart, laneAfter, s0);
            AddLanePoint(lanePts, laneS, laneSeg, laneStart, s0, e.SegId);

            if (forward)
            {
                for (int i = 0; i < n; i++)
                {
                    if (c[i] > fromM + 0.05f && c[i] < toM - 0.05f)
                    {
                        float traveled = Mathf.Clamp(c[i] - fromM, 0f, span);
                        AddPoint2D(pts, p[i], ref cum);
                        AddLanePoint(lanePts, laneS, laneSeg, SampleLaneSample(e, forward, i), s0 + traveled, e.SegId);
                    }
                }
            }
            else
            {
                for (int i = n - 1; i >= 0; i--)
                {
                    float d = e.Length - c[i];
                    if (d > fromM + 0.05f && d < toM - 0.05f)
                    {
                        float traveled = Mathf.Clamp(fromM - d, 0f, span);
                        AddPoint2D(pts, p[i], ref cum);
                        AddLanePoint(lanePts, laneS, laneSeg, SampleLaneSample(e, forward, i), s0 + traveled, e.SegId);
                    }
                }
            }
            AddPoint2D(pts, PointAtDistance(e, endEdge), ref cum);
            AddLanePoint(lanePts, laneS, laneSeg, LanePointAtEdgeDistance(e, endEdge, forward), s0 + span, e.SegId);
        }

        /// <summary>Snaps a lane point's height onto the rendered road surface (crown, kerbs, custom road templates).</summary>
        private static Vector3 RoadPoint(NavEdge e, Vector3 p)
        {
            if (e == null) return p;
            try
            {
                float sy;
                if (RoadSurface.TrySampleY(e.SegId, p.x, p.z, p.y, p.y + 3f, p.y - 3f, out sy))
                    p.y = sy;
            }
            catch { }
            return p;
        }

        /// <summary>Lane 3D point aligned with centreline sample index i (edge order start -> end).</summary>
        private static Vector3 SampleLaneSample(NavEdge e, bool forward, int edgeIndex)
        {
            int n = e.Pts.Length - 1;
            Vector3[] lane = forward ? e.LaneF : e.LaneB;
            if (lane != null && lane.Length == n + 1)
            {
                int idx = forward ? edgeIndex : n - edgeIndex;
                return RoadPoint(e, lane[Mathf.Clamp(idx, 0, n)]);
            }
            Vector3[] center = e.Pts3;
            if (center != null && center.Length == n + 1) return RoadPoint(e, center[Mathf.Clamp(edgeIndex, 0, n)]);
            Vector2 p = e.Pts[Mathf.Clamp(edgeIndex, 0, n)];
            return RoadPoint(e, new Vector3(p.x, 0f, p.y));
        }

        /// <summary>3D driving-lane point at an edge distance (from StartNode), using the lane for the travel direction.</summary>
        private static Vector3 LanePointAtEdgeDistance(NavEdge e, float d, bool forwardTravel)
        {
            int n = e.Pts.Length - 1;
            if (n < 1) return RoadPoint(e, new Vector3(e.Pts[0].x, 0f, e.Pts[0].y));
            Vector3[] lane = forwardTravel ? e.LaneF : e.LaneB;
            bool useLane = lane != null && lane.Length == n + 1;
            if (!useLane)
            {
                Vector3[] center = e.Pts3;
                if (center != null && center.Length == n + 1)
                    return RoadPoint(e, InterpEdgeAligned(center, e, n, d, false));
                Vector2 pp = PointAtDistance(e, d);
                return RoadPoint(e, new Vector3(pp.x, 0f, pp.y));
            }
            return RoadPoint(e, InterpEdgeAligned(lane, e, n, d, !forwardTravel));
        }

        /// <summary>
        /// Interpolates a 3D array aligned with the centreline samples at edge distance d.
        /// reversedTravel=true means the array is stored in travel order (end -> start), as LaneB is.
        /// </summary>
        private static Vector3 InterpEdgeAligned(Vector3[] arr, NavEdge e, int n, float d, bool reversedTravel)
        {
            if (d <= 0f)
            {
                Vector3 a = reversedTravel ? arr[n] : arr[0];
                return a;
            }
            if (d >= e.Length)
            {
                Vector3 b = reversedTravel ? arr[0] : arr[n];
                return b;
            }
            for (int k = 1; k <= n; k++)
            {
                if (e.Cum[k] >= d || k == n)
                {
                    float seg = e.Cum[k] - e.Cum[k - 1];
                    float t = seg > 0.00001f ? Mathf.Clamp01((d - e.Cum[k - 1]) / seg) : 0f;
                    Vector3 A = reversedTravel ? arr[n - (k - 1)] : arr[k - 1];
                    Vector3 B = reversedTravel ? arr[n - k] : arr[k];
                    return Vector3.Lerp(A, B, t);
                }
            }
            return reversedTravel ? arr[0] : arr[n];
        }

        private static Vector2 PointAtDistance(NavEdge e, float d)
        {
            if (d <= 0f) return e.Pts[0];
            if (d >= e.Length) return e.Pts[e.Pts.Length - 1];
            for (int k = 1; k < e.Pts.Length; k++)
            {
                if (e.Cum[k] >= d)
                {
                    float seg = e.Cum[k] - e.Cum[k - 1];
                    float t = seg > 0.00001f ? (d - e.Cum[k - 1]) / seg : 0f;
                    return Vector2.Lerp(e.Pts[k - 1], e.Pts[k], Mathf.Clamp01(t));
                }
            }
            return e.Pts[e.Pts.Length - 1];
        }
    }
}