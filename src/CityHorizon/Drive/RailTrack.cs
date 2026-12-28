using System;
using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Pure track-following model over the base game's NetManager lane graph. Rail vehicles are
    /// constrained to real rail/tram/metro/monorail/cable-car lanes, choose the straightest
    /// continuation at switches, stop at dead ends and never leave the track surface.
    /// </summary>
    public static class RailTrack
    {
        public struct PoseState
        {
            public ushort SegmentId;
            public uint LaneId;
            public float Offset;      // 0..1 along lane bezier
            public int ForwardSign;   // +1: facing bezier tangent, -1: facing opposite
        }

        private const int MaxHops = 24;
        private static readonly ushort[] s_segBuf = new ushort[256];

        public static VehicleInfo.VehicleType FlagOf(RailKind kind)
        {
            switch (kind)
            {
                case RailKind.Tram: return VehicleInfo.VehicleType.Tram;
                case RailKind.Metro: return VehicleInfo.VehicleType.Metro;
                case RailKind.Train: return VehicleInfo.VehicleType.Train;
                case RailKind.Monorail: return VehicleInfo.VehicleType.Monorail;
                case RailKind.CableCar: return VehicleInfo.VehicleType.CableCar;
                default: return VehicleInfo.VehicleType.None;
            }
        }

        private static bool LaneMatches(NetInfo.Lane lane, RailKind kind)
        {
            if (lane == null || kind == RailKind.None) return false;
            // Accept any lane whose vehicle mask carries this rail type (passenger or cargo tracks);
            // tram lanes are also shared with cars on tram roads, so no lane-type restriction here.
            return (lane.m_vehicleType & FlagOf(kind)) != 0;
        }

        private static bool SegmentUsable(NetSegment seg, out NetInfo info)
        {
            info = null;
            try
            {
                if ((seg.m_flags & NetSegment.Flags.Created) == 0) return false;
                if ((seg.m_flags & (NetSegment.Flags.Deleted | NetSegment.Flags.Collapsed)) != 0) return false;
                info = seg.Info;
                if (info == null || info.m_lanes == null || info.m_lanes.Length == 0) return false;
                if (seg.m_lanes == 0) return false;
                return true;
            }
            catch { return false; }
        }

        private static bool LaneAllowedSigns(NetSegment seg, NetInfo.Lane lane, out bool fwdOk, out bool backOk)
        {
            fwdOk = backOk = false;
            if (lane == null) return false;
            bool inverted = (seg.m_flags & NetSegment.Flags.Invert) != 0;
            NetInfo.Direction dir = lane.m_finalDirection;
            if (inverted) dir = NetInfo.InvertDirection(dir);
            fwdOk = (dir & NetInfo.Direction.Forward) != 0;
            backOk = (dir & NetInfo.Direction.Backward) != 0;
            // Avoid* variants keep both direction bits set; allow travelling both ways.
            return fwdOk || backOk;
        }

        private static bool IsSignAllowed(NetSegment seg, NetInfo.Lane lane, int sign)
        {
            bool fwd, back;
            if (!LaneAllowedSigns(seg, lane, out fwd, out back)) return false;
            return sign >= 0 ? fwd : back;
        }

        /// <summary>Walks the segment's lane linked list and returns the NetInfo.Lane descriptor
        /// matching laneId (the linked list order is identical to info.m_lanes order).</summary>
        private static bool TryGetLaneInfo(NetSegment seg, uint laneId, out NetInfo.Lane laneInfo)
        {
            laneInfo = null;
            NetInfo info;
            if (!SegmentUsable(seg, out info)) return false;
            uint id = seg.m_lanes;
            int i = 0;
            while (id != 0 && i < info.m_lanes.Length)
            {
                if (id == laneId) { laneInfo = info.m_lanes[i]; return laneInfo != null; }
                NetLane nl = Singleton<NetManager>.instance.m_lanes.m_buffer[id];
                id = nl.m_nextLane;
                i++;
            }
            return false;
        }

        private static Vector3 FlatDir(Vector3 d)
        {
            d.y = 0f;
            if (d.sqrMagnitude < 1e-6f) return Vector3.forward;
            return d.normalized;
        }

        private static float DistPointRay(Vector3 p, Ray ray, out float rayT)
        {
            Vector3 v = p - ray.origin;
            rayT = Mathf.Max(0f, Vector3.Dot(v, ray.direction));
            Vector3 q = ray.origin + ray.direction * rayT;
            return Vector3.Distance(p, q);
        }

        private static float ParamClosestToRay(NetLane lane, Ray ray, out float bestRayDist, out float bestHorizDist, Vector3 focus)
        {
            float bestT = 0f;
            float bestScore = float.MaxValue;
            bestRayDist = float.MaxValue;
            bestHorizDist = float.MaxValue;
            const int Samples = 16;
            for (int i = 0; i <= Samples; i++)
            {
                float t = i / (float)Samples;
                Vector3 p = lane.m_bezier.Position(t);
                float rt;
                float rd = DistPointRay(p, ray, out rt);
                float dx = p.x - focus.x, dz = p.z - focus.z;
                float hd = Mathf.Sqrt(dx * dx + dz * dz);
                float score = rd + 0.015f * hd;
                if (score < bestScore) { bestScore = score; bestT = t; bestRayDist = rd; bestHorizDist = hd; }
            }
            // Local refinement around the best coarse sample.
            float step = 1f / Samples;
            for (int iter = 0; iter < 3; iter++)
            {
                step *= 0.5f;
                float t0 = Mathf.Clamp01(bestT - step);
                float t1 = Mathf.Clamp01(bestT + step);
                for (int k = 0; k < 2; k++)
                {
                    float t = k == 0 ? t0 : t1;
                    Vector3 p = lane.m_bezier.Position(t);
                    float rt;
                    float rd = DistPointRay(p, ray, out rt);
                    float dx = p.x - focus.x, dz = p.z - focus.z;
                    float hd = Mathf.Sqrt(dx * dx + dz * dz);
                    float score = rd + 0.015f * hd;
                    if (score < bestScore) { bestScore = score; bestT = t; bestRayDist = rd; bestHorizDist = hd; }
                }
            }
            return bestT;
        }

        private static float ParamClosestToPoint(NetLane lane, Vector3 focus)
        {
            float bestT = 0f;
            float best = float.MaxValue;
            const int Samples = 20;
            for (int i = 0; i <= Samples; i++)
            {
                float t = i / (float)Samples;
                Vector3 p = lane.m_bezier.Position(t);
                float dx = p.x - focus.x, dy = p.y - focus.y, dz = p.z - focus.z;
                float d = dx * dx + dz * dz + 0.35f * dy * dy;
                if (d < best) { best = d; bestT = t; }
            }
            float step = 1f / Samples;
            for (int iter = 0; iter < 4; iter++)
            {
                step *= 0.5f;
                float[] cand = { Mathf.Clamp01(bestT - step), Mathf.Clamp01(bestT + step) };
                for (int k = 0; k < 2; k++)
                {
                    float t = cand[k];
                    Vector3 p = lane.m_bezier.Position(t);
                    float dx = p.x - focus.x, dy = p.y - focus.y, dz = p.z - focus.z;
                    float d = dx * dx + dz * dz + 0.35f * dy * dy;
                    if (d < best) { best = d; bestT = t; }
                }
            }
            return bestT;
        }

        /// <summary>Cursor query: finds the matching rail lane nearest to the pick ray (also works
        /// for underground/elevated tracks whose XZ lies under the terrain hit point).</summary>
        public static bool TryFindBestLane(Ray ray, Vector3 focus, Vector3 preferredForward, RailKind kind,
            out PoseState state, out Vector3 worldPos, out Vector3 worldDir)
        {
            state = new PoseState();
            worldPos = focus;
            worldDir = FlatDir(preferredForward);
            NetManager nm = Singleton<NetManager>.instance;
            if (nm == null || kind == RailKind.None) return false;
            Vector3 pref = FlatDir(preferredForward);
            float bestScore = float.MaxValue;
            float bestRayDist = float.MaxValue, bestHorizDist = float.MaxValue;
            bool found = false;
            try
            {
                int count;
                nm.GetClosestSegments(focus, s_segBuf, out count);
                if (count > s_segBuf.Length) count = s_segBuf.Length;
                for (int si = 0; si < count; si++)
                {
                    ushort sid = s_segBuf[si];
                    if (sid == 0) continue;
                    NetSegment seg = nm.m_segments.m_buffer[sid];
                    NetInfo info;
                    if (!SegmentUsable(seg, out info)) continue;
                    uint laneId = seg.m_lanes;
                    int li = 0;
                    while (laneId != 0 && li < info.m_lanes.Length)
                    {
                        NetLane nl = nm.m_lanes.m_buffer[laneId];
                        uint next = nl.m_nextLane;
                        NetInfo.Lane laneInfo = info.m_lanes[li];
                        if (LaneMatches(laneInfo, kind) && nl.m_length > 0.5f
                            && (nl.m_flags & (ushort)NetLane.Flags.Created) != 0
                            && (nl.m_flags & (ushort)NetLane.Flags.Deleted) == 0)
                        {
                            bool fwdOk, backOk;
                            if (LaneAllowedSigns(seg, laneInfo, out fwdOk, out backOk))
                            {
                                float rd, hd;
                                float t = ParamClosestToRay(nl, ray, out rd, out hd, focus);
                                Vector3 p = nl.m_bezier.Position(t);
                                Vector3 tan = nl.m_bezier.Tangent(t);
                                tan = tan.sqrMagnitude > 1e-6f ? tan.normalized : Vector3.forward;
                                float dotF = Vector3.Dot(FlatDir(tan), pref);
                                int sign;
                                if (dotF >= 0f)
                                    sign = fwdOk ? 1 : (backOk ? -1 : 1);
                                else
                                    sign = backOk ? -1 : (fwdOk ? 1 : -1);
                                bool aligned = dotF * sign >= 0f;
                                // Slight preference for lanes already pointing along the view.
                                float score = rd + 0.015f * hd + (aligned ? 0f : 1.5f);
                                if (score < bestScore)
                                {
                                    bestScore = score;
                                    bestRayDist = rd;
                                    bestHorizDist = hd;
                                    found = true;
                                    state.SegmentId = sid;
                                    state.LaneId = laneId;
                                    state.Offset = t;
                                    state.ForwardSign = sign;
                                    worldPos = p;
                                    worldDir = tan * sign;
                                }
                            }
                        }
                        laneId = next;
                        li++;
                    }
                }
            }
            catch (Exception e)
            {
                CHLog.WarnOnce("RailTrack.FindBestLane", "Rail lane search failed: " + e.Message);
            }
            if (!found) return false;
            // Accept tracks picked directly by the ray, or tracks whose horizontal footprint is close
            // to the cursor ground point (covers underground metro lines buried below the terrain).
            return bestRayDist <= 22f || bestHorizDist <= 80f;
        }

        /// <summary>Exact lane lookup used when the vehicle enters drive mode after placement.</summary>
        public static bool TryFindLaneAt(Vector3 pos, Vector3 forward, RailKind kind,
            out PoseState state, out Vector3 worldPos, out Vector3 worldDir)
        {
            state = new PoseState();
            worldPos = pos;
            worldDir = FlatDir(forward);
            NetManager nm = Singleton<NetManager>.instance;
            if (nm == null || kind == RailKind.None) return false;
            Vector3 pref = FlatDir(forward);
            float best = float.MaxValue;
            bool found = false;
            try
            {
                int count;
                nm.GetClosestSegments(pos, s_segBuf, out count);
                if (count > s_segBuf.Length) count = s_segBuf.Length;
                for (int si = 0; si < count; si++)
                {
                    ushort sid = s_segBuf[si];
                    if (sid == 0) continue;
                    NetSegment seg = nm.m_segments.m_buffer[sid];
                    NetInfo info;
                    if (!SegmentUsable(seg, out info)) continue;
                    uint laneId = seg.m_lanes;
                    int li = 0;
                    while (laneId != 0 && li < info.m_lanes.Length)
                    {
                        NetLane nl = nm.m_lanes.m_buffer[laneId];
                        uint next = nl.m_nextLane;
                        NetInfo.Lane laneInfo = info.m_lanes[li];
                        if (LaneMatches(laneInfo, kind) && nl.m_length > 0.5f
                            && (nl.m_flags & (ushort)NetLane.Flags.Created) != 0
                            && (nl.m_flags & (ushort)NetLane.Flags.Deleted) == 0)
                        {
                            bool fwdOk, backOk;
                            if (LaneAllowedSigns(seg, laneInfo, out fwdOk, out backOk))
                            {
                                float t = ParamClosestToPoint(nl, pos);
                                Vector3 p = nl.m_bezier.Position(t);
                                float dx = p.x - pos.x, dy = p.y - pos.y, dz = p.z - pos.z;
                                float d = dx * dx + dz * dz + 0.35f * dy * dy;
                                if (d < best)
                                {
                                    Vector3 tan = nl.m_bezier.Tangent(t);
                                    tan = tan.sqrMagnitude > 1e-6f ? tan.normalized : Vector3.forward;
                                    float dotF = Vector3.Dot(FlatDir(tan), pref);
                                    int sign;
                                    if (dotF >= 0f)
                                        sign = fwdOk ? 1 : (backOk ? -1 : 1);
                                    else
                                        sign = backOk ? -1 : (fwdOk ? 1 : -1);
                                    best = d;
                                    found = true;
                                    state.SegmentId = sid;
                                    state.LaneId = laneId;
                                    state.Offset = t;
                                    state.ForwardSign = sign;
                                    worldPos = p;
                                    worldDir = tan * sign;
                                }
                            }
                        }
                        laneId = next;
                        li++;
                    }
                }
            }
            catch (Exception e)
            {
                CHLog.WarnOnce("RailTrack.FindLaneAt", "Rail lane lookup failed: " + e.Message);
            }
            // Reject a teleport onto a line far below/above the requested point.
            if (found)
            {
                float dx = worldPos.x - pos.x, dz = worldPos.z - pos.z;
                if (dx * dx + dz * dz > 30f * 30f) return false;
            }
            return found;
        }

        /// <summary>Current world pose on the lane.</summary>
        public static bool TryGetPose(ref PoseState state, out Vector3 pos, out Quaternion rot)
        {
            pos = Vector3.zero;
            rot = Quaternion.identity;
            NetManager nm = Singleton<NetManager>.instance;
            if (nm == null || state.LaneId == 0) return false;
            try
            {
                NetLane nl = nm.m_lanes.m_buffer[state.LaneId];
                float t = Mathf.Clamp01(state.Offset);
                Vector3 p = nl.m_bezier.Position(t);
                Vector3 tan = nl.m_bezier.Tangent(t);
                if (tan.sqrMagnitude < 1e-8f) tan = Vector3.forward;
                Vector3 fwd = tan.normalized * (state.ForwardSign >= 0 ? 1f : -1f);
                pos = p;
                rot = Quaternion.LookRotation(fwd, Vector3.up);
                return true;
            }
            catch { return false; }
        }

        public static bool TryPickNextLane(ushort curSegId, Vector3 boundaryPoint, Vector3 facingDir, int moveSign,
            RailKind kind, out uint laneId, out ushort segId, out float entryOffset, out int forwardSign)
        {
            return TryPickNext(curSegId, boundaryPoint, facingDir, moveSign, kind, out laneId, out segId, out entryOffset, out forwardSign);
        }

        private static bool TryPickNext(ushort curSegId, Vector3 boundaryPoint, Vector3 facingDir, int moveSign,
            RailKind kind, out uint outLaneId, out ushort outSegId, out float outOffset, out int outForwardSign)
        {
            outLaneId = 0; outSegId = 0; outOffset = 0f; outForwardSign = 1;
            NetManager nm = Singleton<NetManager>.instance;
            if (nm == null) return false;
            NetSegment cur = nm.m_segments.m_buffer[curSegId];
            // Segment endpoint node closest to the lane boundary point.
            Vector3 n0 = nm.m_nodes.m_buffer[cur.m_startNode].m_position;
            Vector3 n1 = nm.m_nodes.m_buffer[cur.m_endNode].m_position;
            float d0 = (n0.x - boundaryPoint.x) * (n0.x - boundaryPoint.x) + (n0.z - boundaryPoint.z) * (n0.z - boundaryPoint.z);
            float d1 = (n1.x - boundaryPoint.x) * (n1.x - boundaryPoint.x) + (n1.z - boundaryPoint.z) * (n1.z - boundaryPoint.z);
            ushort nodeId = d0 <= d1 ? cur.m_startNode : cur.m_endNode;
            NetNode node = nm.m_nodes.m_buffer[nodeId];

            // Direction the vehicle is physically moving through this node (facing * moveSign).
            // A valid continuation must lead AWAY from the node in this direction: comparing the
            // raw |dot(tangent, facing)| would treat a segment heading straight back the way we
            // came as a perfect match, which is what made trains U-turn/jump at switches or bounce
            // until Advance ran out of hops and stopped dead at a junction.
            Vector3 dirMove = facingDir * (float)moveSign;
            dirMove.y = 0f;
            if (dirMove.sqrMagnitude < 1e-6f) dirMove = Vector3.forward;
            dirMove.Normalize();
            Vector3 facingFlat = facingDir;
            facingFlat.y = 0f;
            if (facingFlat.sqrMagnitude < 1e-6f) facingFlat = dirMove * (float)moveSign;
            facingFlat.Normalize();

            float bestScore = -2f, bestAlign = -1f, bestLat = float.MaxValue;
            float fbScore = -2f, fbAlign = -1f, fbLat = float.MaxValue;
            bool found = false, foundFb = false;
            uint bestLane = 0, fbLane = 0;
            ushort bestSeg = 0, fbSeg = 0;
            float bestOff = 0f, fbOff = 0f;
            int bestSign = 1, fbSign = 1;
            for (int k = 0; k < 8; k++)
            {
                ushort sid = node.GetSegment(k);
                if (sid == 0 || sid == curSegId) continue;
                NetSegment seg = nm.m_segments.m_buffer[sid];
                NetInfo info;
                if (!SegmentUsable(seg, out info)) continue;
                uint laneId = seg.m_lanes;
                int li = 0;
                while (laneId != 0 && li < info.m_lanes.Length)
                {
                    // Keep advancing the lane-list cursor at the very end of the loop; never
                    // use an early `continue` after reading `next` or the cursor stalls forever.
                    NetLane nl = nm.m_lanes.m_buffer[laneId];
                    uint next = nl.m_nextLane;
                    NetInfo.Lane laneInfo = info.m_lanes[li];
                    if (LaneMatches(laneInfo, kind) && nl.m_length > 0.5f
                        && (nl.m_flags & (ushort)NetLane.Flags.Created) != 0
                        && (nl.m_flags & (ushort)NetLane.Flags.Deleted) == 0)
                    {
                        Vector3 pa = nl.m_bezier.Position(0f);
                        Vector3 pb = nl.m_bezier.Position(1f);
                        float da = (pa.x - boundaryPoint.x) * (pa.x - boundaryPoint.x) + (pa.z - boundaryPoint.z) * (pa.z - boundaryPoint.z);
                        float db = (pb.x - boundaryPoint.x) * (pb.x - boundaryPoint.x) + (pb.z - boundaryPoint.z) * (pb.z - boundaryPoint.z);
                        float entry = da <= db ? 0f : 1f;
                        Vector3 entryP = entry == 0f ? pa : pb;
                        Vector3 tan = nl.m_bezier.Tangent(entry);
                        if (tan.sqrMagnitude < 1e-8f) tan = Vector3.forward;
                        tan = tan.normalized;
                        tan.y = 0f;
                        if (tan.sqrMagnitude >= 1e-8f)
                        {
                            tan.Normalize();
                            // Direction that actually enters the segment from this node.
                            Vector3 intoDir = entry == 0f ? tan : -tan;
                            float align = Vector3.Dot(intoDir, dirMove);
                            if (align > 0.02f)
                            {
                                float latDx = entryP.x - boundaryPoint.x, latDz = entryP.z - boundaryPoint.z;
                                float lat = Mathf.Sqrt(latDx * latDx + latDz * latDz);
                                int forwardSign = Vector3.Dot(tan, facingFlat) >= 0f ? 1 : -1;
                                // Directional flags describe which physical track carries a vehicle that
                                // sits on it facing this way. They must be evaluated against the
                                // consist's forward orientation, never against the stepping direction:
                                // walking backward behind a train is just placing a trailing car on the
                                // same track it will be pulled along, not driving that car in reverse.
                                // Using moveSign here sent trailing cars onto the opposite track of a
                                // double-track segment (4 m sideways) at every switch.
                                bool allowed = IsSignAllowed(seg, laneInfo, forwardSign);
                                float score = align - 0.05f * lat;
                                if (allowed)
                                {
                                    if (!found || score > bestScore + 1e-5f
                                        || (Mathf.Abs(score - bestScore) <= 1e-5f && lat < bestLat))
                                    {
                                        bestScore = score; bestAlign = align; bestLat = lat;
                                        found = true; bestLane = laneId; bestSeg = sid; bestOff = entry; bestSign = forwardSign;
                                    }
                                }
                                else
                                {
                                    if (!foundFb || score > fbScore + 1e-5f
                                        || (Mathf.Abs(score - fbScore) <= 1e-5f && lat < fbLat))
                                    {
                                        fbScore = score; fbAlign = align; fbLat = lat;
                                        foundFb = true; fbLane = laneId; fbSeg = sid; fbOff = entry; fbSign = forwardSign;
                                    }
                                }
                            }
                        }
                    }
                    laneId = next;
                    li++;
                }
            }
            if (found && bestAlign > 0.05f)
            {
                outLaneId = bestLane; outSegId = bestSeg; outOffset = bestOff; outForwardSign = bestSign;
                return true;
            }
            // Some rail prefabs only flag one travel direction on a lane even though the physical
            // track is usable both ways. Never dead-stop at a physically connected switch because
            // of that flag: fall back to the best geometric continuation heading away from the node.
            if (foundFb && fbAlign > 0.05f)
            {
                outLaneId = fbLane; outSegId = fbSeg; outOffset = fbOff; outForwardSign = fbSign;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Moves the pose along the rail by signedDistance (positive = forward along the vehicle's
        /// facing direction; negative = reverse). Returns false and clamps at the boundary when a
        /// dead end blocks further movement.
        /// </summary>
        public static bool Advance(ref PoseState state, RailKind kind, float signedDistance)
        {
            float moved;
            return Advance(ref state, kind, signedDistance, out moved);
        }

        /// <summary>
        /// Moves the pose along the rail by signedDistance (positive = forward along the vehicle's
        /// facing direction; negative = reverse). Returns false and clamps at the boundary when a
        /// dead end blocks further movement. movedDistance reports how much of the requested
        /// signed movement actually happened (useful for keeping trailing cars in step).
        /// </summary>
        public static bool Advance(ref PoseState state, RailKind kind, float signedDistance, out float movedDistance)
        {
            movedDistance = 0f;
            NetManager nm = Singleton<NetManager>.instance;
            if (nm == null || state.LaneId == 0) return false;
            float remaining = signedDistance;
            if (Mathf.Abs(remaining) < 1e-5f) return true;
            int moveSign = remaining > 0f ? 1 : -1;
            for (int hop = 0; hop < MaxHops; hop++)
            {
                NetLane nl = nm.m_lanes.m_buffer[state.LaneId];
                float len = Mathf.Max(0.05f, nl.m_length);
                float delta = remaining / len * state.ForwardSign;
                float target = state.Offset + delta;
                if (target >= 0f && target <= 1f)
                {
                    state.Offset = target;
                    movedDistance += remaining;
                    return true;
                }

                int boundary = target > 1f ? 1 : 0;
                float usedFrac = boundary - state.Offset;
                float usedDist = usedFrac * len / state.ForwardSign;
                remaining -= usedDist;
                movedDistance += usedDist;
                state.Offset = boundary;

                Vector3 boundaryP = nl.m_bezier.Position(boundary);
                Vector3 tan = nl.m_bezier.Tangent(boundary);
                if (tan.sqrMagnitude < 1e-8f) tan = Vector3.forward;
                Vector3 facingDir = tan.normalized * (state.ForwardSign >= 0 ? 1f : -1f);

                uint nextLane;
                ushort nextSeg;
                float nextOff;
                int nextSign;
                if (!TryPickNext(state.SegmentId, boundaryP, facingDir, moveSign, kind,
                        out nextLane, out nextSeg, out nextOff, out nextSign))
                {
                    return false;
                }
                state.LaneId = nextLane;
                state.SegmentId = nextSeg;
                state.Offset = nextOff;
                state.ForwardSign = nextSign;
            }
            return false;
        }
    }
}
