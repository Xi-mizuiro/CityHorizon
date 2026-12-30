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
        // Render-only polyline: same road centrelines as Points, but the straight chord that
        // Points makes between two clipped edge ends at a junction is replaced by a smooth
        // tangent-continuous curve sampled into DisplayPoints. Points/Cum stay untouched for
        // projection, turn distances, progress and all navigation logic.
        public Vector2[] DisplayPoints;
        public float[] DisplayCum;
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

        // ---- 3D guide lane planning ----
        // Each arc gets one lane role: right turns use the rightmost lane, left turns / U-turns
        // the leftmost, straight driving the middle lane (even lane counts lean toward the road
        // centre). A lane change is made on the first arc after the previous turn that already
        // belongs to the new lane, but never right at the junction: the drift sits in the front
        // half of the block - a short straight run to settle after leaving the junction, a long
        // gentle S-curve, then a stretch of cruising in the new lane before the next junction.
        // The S-curve is sized by its actual sideways travel, not a fixed clock: one lane takes
        // about 6 s (sideways speed stays under ~0.8 m/s), crossing two lanes takes twice as long.
        // Roomy blocks stretch the change further - it may use about half the free straight after
        // the two buffers (up to LaneBlendStretchMax times its base length) instead of sitting
        // briefly in a long empty block. Short blocks squeeze the whole rhythm down.
        private const float LaneBlendPeakLatSpeed = 0.8f; // m/s, peak sideways speed of the S-curve
        private const float LaneBlendMinTime = 5.6f;      // seconds, lower bound for a single-lane shift
        private const float LaneBlendStretch = 0.55f;     // share of the free straight a roomy block may use
        private const float LaneBlendStretchMax = 2.2f;   // the stretch never exceeds base length * this
        private const float LaneBlendMaxLen = 240f;       // hard cap in metres (keeps curves readable)
        private const float LaneBlendFallbackWidth = 2.6f; // metres per lane when lane geometry is unavailable
        private const float LaneLeadFrac = 0.20f;         // settle run after the junction (share of the range)
        private const float LaneLeadMin = 10f;            // ... clamped to these metres
        private const float LaneLeadMax = 30f;
        private const float LaneTrailFrac = 0.15f;        // cruise in the new lane before the next junction
        private const float LaneTrailMin = 10f;
        private const float LaneTrailMax = 20f;
        private const float LaneBufferMaxShare = 0.40f;   // both buffers together never eat more than this share
        private const float LaneBlendStep = 3.5f;         // extra lane samples inside the blend zone

        private enum LaneRole
        {
            Right = 0,
            Center = 1,
            Left = 2
        }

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
                    // No turn involved: stay in the lane the car is already in.
                    int subLane = NearestLaneIndex(sEdge, startF, fStart * sEdge.Length, startPos);
                    NavRoute direct = BuildEdgeSubRoute(sEdge, startF, fStart, fDest, sh.Point, dh.Point, mapVersion, dh, subLane);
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

            // ---- lane plan: one lane role per arc, decided backwards from the route's end ----
            // Only a real turn adopts a turn lane (right turn -> rightmost lane, left turn / U-turn
            // -> leftmost, straight -> middle). A straight arc takes the role of the next manoeuvre
            // that follows it, so the lane change is made as early as possible: right after the
            // previous turn instead of waiting for the last block before the next one. Consecutive
            // turns on the same side keep the same role and never force a lane change.
            float lenStart = sa.Length;
            float startMeters = fStart * lenStart;
            int startLaneCount = LaneCount(sEdge, startF);
            int startLaneIn = NearestLaneIndex(sEdge, startF, startMeters, startPos);
            int cn = chain.Count;
            LaneRole[] roles = new LaneRole[cn];
            roles[cn - 1] = LaneRole.Center;
            for (int i = cn - 2; i >= 0; i--)
            {
                NavArc ai = map.Arcs[chain[i]];
                NavArc an = map.Arcs[chain[i + 1]];
                LaneRole r = DesiredLaneRole(ClassifyTurn(ai.DirEnd, an.DirStart));
                if (r == LaneRole.Center && roles[i + 1] != LaneRole.Center) r = roles[i + 1];
                roles[i] = r;
                if (i == cn - 2) roles[cn - 1] = r; // arrival keeps the lane of the last manoeuvre
            }

            // ---- build polyline + display polyline + 3D lane path + turn events ----
            List<Vector2> pts = new List<Vector2>(128);
            List<Vector2> drawPts = new List<Vector2>(192);
            List<NavTurnEvent> turns = new List<NavTurnEvent>(12);
            List<float> turnCumCheck = new List<float>();
            List<Vector3> lanePts = new List<Vector3>(192);
            List<float> laneS = new List<float>(192);
            List<ushort> laneSeg = new List<ushort>(192);
            float cum = 0f;
            pts.Add(sh.Point);
            drawPts.Add(sh.Point);
            float eta = 0f;

            // remainder of start arc (starts in the lane nearest to the car, ends in the planned lane)
            int startLaneOut = RoleLaneIndex(roles[0], startLaneCount);
            int startBefore = pts.Count;
            AppendEdgeRange(pts, lanePts, laneS, laneSeg, ref cum, sEdge, startF, startMeters, lenStart, startLaneIn, startLaneOut);
            for (int j = startBefore; j < pts.Count; j++) AddDisplayPoint(drawPts, pts[j]);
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

                int laneCnt = LaneCount(e, a.Forward);
                int laneIn = RoleLaneIndex(roles[i - 1], laneCnt);
                int laneOut = RoleLaneIndex(roles[i], laneCnt);
                float endMeters = last ? fGoal * a.Length : a.Length;
                int before = pts.Count;
                AppendEdgeRange(pts, lanePts, laneS, laneSeg, ref cum, e, a.Forward, 0f, endMeters, laneIn, laneOut);
                if (last)
                {
                    eta += fGoal * a.Time;
                    plannedLen += endMeters;
                }
                else
                {
                    eta += a.Time;
                    plannedLen += a.Length;
                }
                if (pts.Count > before)
                {
                    // Replace the raw edge-end -> next-edge-start chord with a tangent curve
                    // running inside the junction, so the map route rounds corners instead of
                    // cutting across the node with a huge diagonal.
                    AddDisplayJunction(drawPts, pts[before], prev.DirEnd, a.DirStart,
                                       map.Nodes[prev.ToNode].Pos);
                    for (int j = before + 1; j < pts.Count; j++) AddDisplayPoint(drawPts, pts[j]);
                }
                prev = a;
                prevEndCum = cum;
            }

            // arrival event
            NavEdge destEdge = map.Edges[dh.Edge];
            int destLane = RoleLaneIndex(roles[cn - 1], LaneCount(destEdge, prev.Forward));
            Vector3 dest3 = LanePointAtEdgeDistance(destEdge, dh.U * destEdge.Length, prev.Forward, destLane);
            int destBefore = pts.Count;
            AddPoint2D(pts, dh.Point, ref cum);
            for (int j = destBefore; j < pts.Count; j++) AddDisplayPoint(drawPts, pts[j]);
            // recompute cum strictly from final points
            float[] cumArr = new float[pts.Count];
            float totalLen = 0f;
            for (int i = 1; i < pts.Count; i++)
            {
                totalLen += Vector2.Distance(pts[i - 1], pts[i]);
                cumArr[i] = totalLen;
            }
            Vector2[] displayArr = drawPts.ToArray();
            float[] displayCum = new float[displayArr.Length];
            float displayLen = 0f;
            for (int i = 1; i < displayArr.Length; i++)
            {
                displayLen += Vector2.Distance(displayArr[i - 1], displayArr[i]);
                displayCum[i] = displayLen;
            }
            if (displayLen > 0.01f && totalLen > 0.01f)
            {
                float cumScale = totalLen / displayLen;
                for (int i = 1; i < displayCum.Length; i++) displayCum[i] *= cumScale;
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
            route.DisplayPoints = displayArr;
            route.DisplayCum = displayCum;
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

        private NavRoute BuildEdgeSubRoute(NavEdge e, bool forward, float fStart, float fDest, Vector2 a, Vector2 b, int mapVersion, NavRoadHit dh, int laneIdx)
        {
            List<Vector2> pts = new List<Vector2>(8);
            List<Vector3> lanePts = new List<Vector3>(16);
            List<float> laneS = new List<float>(16);
            List<ushort> laneSeg = new List<ushort>(16);
            float cum = 0f;
            float len = e.Length;
            float startEdgeDist = forward ? fStart * len : len - fStart * len;
            Vector3 a3 = LanePointAtEdgeDistance(e, startEdgeDist, forward, laneIdx);
            Vector3 b3 = LanePointAtEdgeDistance(e, dh.U * len, forward, laneIdx);
            pts.Add(a);
            AppendEdgeRange(pts, lanePts, laneS, laneSeg, ref cum, e, forward, fStart * len, fDest * len, laneIdx, laneIdx);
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
            route.DisplayPoints = route.Points;
            route.DisplayCum = route.Cum;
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

        private static void AddDisplayPoint(List<Vector2> pts, Vector2 p)
        {
            if (float.IsNaN(p.x) || float.IsNaN(p.y) || float.IsInfinity(p.x) || float.IsInfinity(p.y)) return;
            if (pts.Count > 0)
            {
                Vector2 last = pts[pts.Count - 1];
                float dx = p.x - last.x, dy = p.y - last.y;
                if (dx * dx + dy * dy < 0.0016f) return; // < 4 cm
            }
            pts.Add(p);
        }

        /// <summary>
        /// Appends a smooth 2D quadratic connector from the last display point to <paramref name="q"/>
        /// using the incoming/outgoing travel directions. The control point is the intersection of
        /// the two tangent lines (falling back to the junction node), mirroring the 3D lane
        /// connector so the map polyline rounds the turn instead of cutting across the node.
        /// </summary>
        private static void AddDisplayJunction(List<Vector2> draw, Vector2 q, Vector2 d0, Vector2 d1, Vector2 node)
        {
            if (draw.Count == 0) { AddDisplayPoint(draw, q); return; }
            Vector2 p = draw[draw.Count - 1];
            float gap = Vector2.Distance(p, q);
            if (gap < 0.05f) return;
            float m0 = d0.x * d0.x + d0.y * d0.y;
            float m1 = d1.x * d1.x + d1.y * d1.y;
            if (gap < 1.2f || m0 < 0.0001f || m1 < 0.0001f)
            {
                AddDisplayPoint(draw, q);
                return;
            }
            float inv0 = 1f / Mathf.Sqrt(m0);
            float inv1 = 1f / Mathf.Sqrt(m1);
            d0.x *= inv0; d0.y *= inv0;
            d1.x *= inv1; d1.y *= inv1;

            Vector2 r = q - p;
            float cross = d0.x * d1.y - d0.y * d1.x;
            Vector2 ctrl = Vector2.zero;
            bool hasCtrl = false;
            if (Mathf.Abs(cross) > 0.10f)
            {
                float t = (r.x * d1.y - r.y * d1.x) / cross;
                if (t > 0.02f && t < 90f)
                {
                    Vector2 c = p + d0 * t;
                    float cq = Vector2.Distance(c, q);
                    if (cq > 0.02f && cq < 90f)
                    {
                        ctrl = c;
                        hasCtrl = true;
                    }
                }
            }
            if (!hasCtrl)
            {
                float np = Vector2.Distance(node, p);
                float nq = Vector2.Distance(node, q);
                if (np > 0.05f && nq > 0.05f && np < gap * 2.5f && nq < gap * 2.5f)
                {
                    ctrl = node;
                    hasCtrl = true;
                }
            }
            if (!hasCtrl)
            {
                AddDisplayPoint(draw, q);
                return;
            }

            float arc = Vector2.Distance(p, ctrl) + Vector2.Distance(ctrl, q);
            int steps = Mathf.Clamp(Mathf.CeilToInt(arc / 2.2f), 4, 18);
            for (int k = 1; k <= steps; k++)
            {
                float t = k / (float)steps;
                float u = 1f - t;
                Vector2 pt = p * (u * u) + ctrl * (2f * u * t) + q * (t * t);
                AddDisplayPoint(draw, pt);
            }
            AddDisplayPoint(draw, q);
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
            Vector3 nextStart, Vector3 nextAfter, float sFrom, float sTo)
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
                AddLanePoint(lane, laneS, laneSeg, q, sFrom + (sTo - sFrom) * t, 0);
            }
        }

        /// <summary>
        /// Append centreline points for the route polyline and lane points for the 3D guide.
        /// Every lane point's route station is taken from the same 2D polyline advance (cum), so
        /// Path3/Cum3 stay in lock-step with Points/Cum for both travel directions. Getting this
        /// wrong collapses a whole reversed edge onto one station and makes the guide skip it.
        /// The 3D path travels on laneIn and, when that differs from laneOut, eases across to
        /// laneOut over the final metres before the junction (extra samples keep the drift smooth).
        /// </summary>
        private static void AppendEdgeRange(List<Vector2> pts, List<Vector3> lanePts, List<float> laneS, List<ushort> laneSeg,
            ref float cum, NavEdge e, bool forward, float fromM, float toM, int laneIn, int laneOut)
        {
            if (fromM < 0f) fromM = 0f;
            if (toM > e.Length) toM = e.Length;
            if (toM < fromM) toM = fromM;
            Vector2[] p = e.Pts;
            float[] c = e.Cum;
            int n = p.Length;
            float span = toM - fromM;
            float startEdge = forward ? fromM : e.Length - fromM;

            // ---- pass 1: centreline points for this range, with (travel station, route station) pairs ----
            List<float> qs = new List<float>(n + 2);
            List<float> ss = new List<float>(n + 2);
            AddPoint2D(pts, PointAtDistance(e, startEdge), ref cum);
            qs.Add(fromM); ss.Add(cum);
            if (forward)
            {
                for (int i = 0; i < n; i++)
                {
                    if (c[i] > fromM + 0.05f && c[i] < toM - 0.05f)
                    {
                        AddPoint2D(pts, p[i], ref cum);
                        qs.Add(c[i]); ss.Add(cum);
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
                        AddPoint2D(pts, p[i], ref cum);
                        qs.Add(d); ss.Add(cum);
                    }
                }
            }
            AddPoint2D(pts, PointAtDistance(e, forward ? toM : e.Length - toM), ref cum);
            qs.Add(toM); ss.Add(cum);

            // Lane change window: sits in the front half of the range, with a settle run after the
            // junction we left (so the drift never starts at the junction) and a cruise stretch in
            // the new lane before the next one. The drift itself is a long S-curve whose length
            // follows the sideways distance it has to cover (one lane ≈ 6 s, two lanes ≈ 12 s), and
            // a roomy block stretches it to use more of the free straight; on short blocks both
            // buffers shrink proportionally (together never more than LaneBufferMaxShare) so the
            // change is compressed evenly instead of snapping across.
            float blendStart = toM, blendEnd = toM;
            if (laneIn != laneOut && span > 0.001f)
            {
                float lead = Mathf.Clamp(span * LaneLeadFrac, LaneLeadMin, LaneLeadMax);
                float trail = Mathf.Clamp(span * LaneTrailFrac, LaneTrailMin, LaneTrailMax);
                float bufCap = span * LaneBufferMaxShare;
                if (lead + trail > bufCap)
                {
                    float k = bufCap / Mathf.Max(0.001f, lead + trail);
                    lead *= k;
                    trail *= k;
                }
                float avail = Mathf.Max(0f, span - lead - trail);

                // Sideways distance actually travelled between the two lane centrelines.
                float midQ = fromM + span * 0.5f;
                float midD = forward ? midQ : e.Length - midQ;
                Vector3 pa = LaneRaw(e, forward, laneIn, midD);
                Vector3 pb = LaneRaw(e, forward, laneOut, midD);
                float lat = Vector2.Distance(new Vector2(pa.x, pa.z), new Vector2(pb.x, pb.z));
                float lanes = Mathf.Abs(laneIn - laneOut);
                float minLat = lanes * LaneBlendFallbackWidth;
                if (lat < minLat) lat = minLat;
                if (lat < 0.5f) lat = 0.5f;

                // smoothstep's peak sideways speed is 1.5 * lat / T, so pick T from the peak speed.
                float tBase = 1.5f * lat / LaneBlendPeakLatSpeed;
                if (tBase < LaneBlendMinTime) tBase = LaneBlendMinTime;
                float baseLen = e.Speed * tBase;
                float want = Mathf.Max(baseLen, avail * LaneBlendStretch);
                want = Mathf.Min(want, baseLen * LaneBlendStretchMax);
                want = Mathf.Min(want, LaneBlendMaxLen);

                float w = Mathf.Min(want, avail);
                if (w < 0.3f) w = avail;
                blendStart = fromM + lead;
                blendEnd = Mathf.Min(toM, blendStart + w);
                if (blendStart > blendEnd) blendStart = blendEnd;
            }

            // Edge start: lane point plus the junction link from the previous edge's lane end.
            float sStart = ss[0];
            Vector3 laneStart = RoadPoint(e, LaneBlendRaw(e, forward, fromM, laneIn, laneOut, blendStart, blendEnd));
            float tangStep = Mathf.Min(3f, span * 0.5f);
            Vector3 laneAfter = span > 0.6f
                ? RoadPoint(e, LaneBlendRaw(e, forward, Mathf.Min(toM, fromM + tangStep), laneIn, laneOut, blendStart, blendEnd))
                : RoadPoint(e, LaneBlendRaw(e, forward, toM, laneIn, laneOut, blendStart, blendEnd));
            if (lanePts.Count > 0)
                AddJunctionConnector(lanePts, laneS, laneSeg, laneStart, laneAfter, laneS[laneS.Count - 1], sStart);
            AddLanePoint(lanePts, laneS, laneSeg, laneStart, sStart, e.SegId);

            // ---- pass 2: lane points in travel order (centreline samples + extra blend samples) ----
            int cnt = qs.Count;
            int extraCount = 0;
            if (laneIn != laneOut && blendEnd - blendStart > 0.3f)
                extraCount = Mathf.Max(2, Mathf.CeilToInt((blendEnd - blendStart) / LaneBlendStep));
            int extraJ = 0;
            for (int k = 1; k < cnt; k++)
            {
                float qPrev = qs[k - 1], qCur = qs[k];
                float sPrev = ss[k - 1], sCur = ss[k];
                if (extraCount > 0)
                {
                    while (extraJ < extraCount)
                    {
                        float qe = blendStart + (blendEnd - blendStart) * (extraJ / (float)extraCount);
                        if (qe <= qPrev + 0.6f) { extraJ++; continue; } // already covered by a centreline sample
                        if (qe >= qCur - 0.6f) break;                    // belongs after this interval
                        float frac = (qCur - qPrev) > 0.0001f ? (qe - qPrev) / (qCur - qPrev) : 0f;
                        float se = sPrev + (sCur - sPrev) * frac;
                        Vector3 pe = RoadPoint(e, LaneBlendRaw(e, forward, qe, laneIn, laneOut, blendStart, blendEnd));
                        AddLanePoint(lanePts, laneS, laneSeg, pe, se, e.SegId);
                        extraJ++;
                    }
                }
                Vector3 pk = RoadPoint(e, LaneBlendRaw(e, forward, qCur, laneIn, laneOut, blendStart, blendEnd));
                AddLanePoint(lanePts, laneS, laneSeg, pk, sCur, e.SegId);
            }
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

        private static float SmoothStep01(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        private static float BlendWeight(float qTravel, float blendStart, float blendEnd)
        {
            if (qTravel <= blendStart) return 0f;
            if (qTravel >= blendEnd) return 1f;
            float d = blendEnd - blendStart;
            return d > 0.0001f ? SmoothStep01((qTravel - blendStart) / d) : 1f;
        }

        // =================================================================== lane geometry helpers

        private static int LaneCount(NavEdge e, bool forwardTravel)
        {
            Vector3[][] sets = forwardTravel ? e.LanesF : e.LanesB;
            return sets != null && sets.Length > 0 ? sets.Length : 1;
        }

        /// <summary>Lane index for a turn role. Lane 0 is the rightmost lane of the travel direction.</summary>
        private static int RoleLaneIndex(LaneRole role, int count)
        {
            if (count <= 1) return 0;
            switch (role)
            {
                case LaneRole.Right: return 0;
                case LaneRole.Left: return count - 1;
                default: return count >> 1; // 2->1 (inner), 3->1 (middle), 4->2 (inner of the middle pair), 5->2
            }
        }

        private static LaneRole DesiredLaneRole(TurnKind kind)
        {
            switch (kind)
            {
                case TurnKind.Right:
                case TurnKind.SharpRight:
                case TurnKind.SlightRight:
                    return LaneRole.Right;
                case TurnKind.Left:
                case TurnKind.SharpLeft:
                case TurnKind.SlightLeft:
                case TurnKind.Uturn:
                    return LaneRole.Left;
                default:
                    return LaneRole.Center;
            }
        }

        private static Vector3[] LaneArray(NavEdge e, bool forwardTravel, int laneIdx)
        {
            int n = e.Pts.Length - 1;
            Vector3[][] sets = forwardTravel ? e.LanesF : e.LanesB;
            if (sets == null || sets.Length == 0) return null;
            if (laneIdx < 0) laneIdx = 0;
            if (laneIdx >= sets.Length) laneIdx = sets.Length - 1;
            Vector3[] lane = sets[laneIdx];
            if (lane == null || lane.Length != n + 1) return null;
            return lane;
        }

        /// <summary>Un-snapped 3D point on a lane at an edge distance (from StartNode). Falls back to the centreline.</summary>
        private static Vector3 LaneRaw(NavEdge e, bool forwardTravel, int laneIdx, float edgeDist)
        {
            int n = e.Pts.Length - 1;
            if (n < 1)
            {
                Vector2 p0 = e.Pts[0];
                return new Vector3(p0.x, 0f, p0.y);
            }
            Vector3[] lane = LaneArray(e, forwardTravel, laneIdx);
            if (lane != null) return InterpEdgeAligned(lane, e, n, edgeDist, !forwardTravel);
            Vector3[] center = e.Pts3;
            if (center != null && center.Length == n + 1) return InterpEdgeAligned(center, e, n, edgeDist, false);
            Vector2 pp = PointAtDistance(e, edgeDist);
            return new Vector3(pp.x, 0f, pp.y);
        }

        /// <summary>Blended lane point at a travel station (distance from the travel start).</summary>
        private static Vector3 LaneBlendRaw(NavEdge e, bool forward, float qTravel, int laneIn, int laneOut, float blendStart, float blendEnd)
        {
            float d = forward ? qTravel : e.Length - qTravel;
            if (laneIn == laneOut || qTravel <= blendStart) return LaneRaw(e, forward, laneIn, d);
            if (qTravel >= blendEnd) return LaneRaw(e, forward, laneOut, d);
            float w = BlendWeight(qTravel, blendStart, blendEnd);
            Vector3 a = LaneRaw(e, forward, laneIn, d);
            Vector3 b = LaneRaw(e, forward, laneOut, d);
            return Vector3.Lerp(a, b, w);
        }

        /// <summary>Lane whose centre sits closest to pos at travel station qTravel (used on the first edge).</summary>
        private static int NearestLaneIndex(NavEdge e, bool forwardTravel, float qTravel, Vector2 pos)
        {
            int count = LaneCount(e, forwardTravel);
            if (count <= 1) return 0;
            float d = forwardTravel ? qTravel : e.Length - qTravel;
            int best = 0;
            float bestD2 = float.MaxValue;
            for (int k = 0; k < count; k++)
            {
                Vector3 p = LaneRaw(e, forwardTravel, k, d);
                float dx = p.x - pos.x, dz = p.z - pos.y;
                float d2 = dx * dx + dz * dz;
                if (d2 < bestD2) { bestD2 = d2; best = k; }
            }
            return best;
        }

        /// <summary>3D driving-lane point at an edge distance (from StartNode) on the given lane of the travel direction.</summary>
        private static Vector3 LanePointAtEdgeDistance(NavEdge e, float d, bool forwardTravel, int laneIdx)
        {
            return RoadPoint(e, LaneRaw(e, forwardTravel, laneIdx, d));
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