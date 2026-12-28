using System.Collections.Generic;
using ColossalFramework;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// One piece of a rail consist's recorded path. Lane pieces follow a NetLane's bezier; bridge
    /// pieces span the gap between two consecutive lanes' (junction-trimmed) bezier endpoints, so
    /// sampling along the trail stays spatially continuous across nodes instead of jumping across
    /// the untracked gap when a piece boundary is crossed. All piece lengths are true curve arc
    /// lengths and sampling maps path distance to the curve parameter by arc length, so a constant
    /// head speed produces constant world speed with no slow/fast ripple inside a bezier.
    /// </summary>
    internal struct TrailPiece
    {
        public uint LaneId;
        public ushort SegmentId;
        public int ForwardSign;
        public float StartS;   // path coordinate of this piece's entry end (vehicle forward = +S)
        public float Length;   // true arc length of the piece
        public bool IsBridge;
        // Bridge cubic bezier, always oriented in +S travel direction (B0 entry -> B3 exit).
        public Vector3 B0, B1, B2, B3;
        // Lane state at the bridge's exit (bookkeeping state reported while the head samples it).
        public RailTrack.PoseState NextState;
    }

    /// <summary>
    /// Shared trail operations used by both the live rail consist and the spawn preview, so both
    /// always share one identical layout implementation (including node-gap bridges).
    /// </summary>
    internal static class RailTrailUtil
    {
        private const float BridgeMinGap = 0.03f;
        // 4-point Gauss-Legendre on [0,1] (nodes/weights already scaled to the unit interval).
        private static readonly float[] s_gaussX = { 0.0694318442f, 0.3300094782f, 0.6699905218f, 0.9305681558f };
        private static readonly float[] s_gaussW = { 0.1739274226f, 0.3260725774f, 0.3260725774f, 0.1739274226f };

        // ------------------------------------------------------------------ arc length helpers

        private static float BridgeSpeed(TrailPiece b, float t)
        {
            return BezTan(b, t).magnitude;
        }

        private static float LaneSpeed(NetLane nl, float t)
        {
            return nl.m_bezier.Tangent(t).magnitude;
        }

        /// <summary>Arc length between two bezier parameters of a lane.</summary>
        public static float LaneArcBetween(NetLane nl, float tA, float tB)
        {
            float a = Mathf.Clamp01(Mathf.Min(tA, tB));
            float b = Mathf.Clamp01(Mathf.Max(tA, tB));
            if (b - a < 1e-6f) return 0f;
            float len = 0f;
            for (int i = 0; i < 4; i++)
                len += s_gaussW[i] * LaneSpeed(nl, Mathf.LerpUnclamped(a, b, s_gaussX[i]));
            return len * (b - a);
        }

        public static float LaneArcLength(NetLane nl)
        {
            return LaneArcBetween(nl, 0f, 1f);
        }

        private static float BridgeArcBetween(TrailPiece b, float tA, float tB)
        {
            float a = Mathf.Clamp01(Mathf.Min(tA, tB));
            float d = Mathf.Clamp01(Mathf.Max(tA, tB));
            float len = 0f;
            for (int i = 0; i < 4; i++)
            {
                Vector3 tan = BezTan(b, Mathf.LerpUnclamped(a, d, s_gaussX[i]));
                len += s_gaussW[i] * tan.magnitude;
            }
            return len * (d - a);
        }

        private static float SolveLaneT(NetLane nl, float len, float targetArc, float guess)
        {
            len = Mathf.Max(1e-5f, len);
            if (targetArc <= 1e-5f) return 0f;
            if (targetArc >= len - 1e-5f) return 1f;
            float t = Mathf.Clamp01(guess);
            for (int it = 0; it < 5; it++)
            {
                float f = LaneArcBetween(nl, 0f, t) - targetArc;
                float sp = LaneSpeed(nl, t);
                if (sp < 1e-5f) break;
                float nt = Mathf.Clamp01(t - f / sp);
                if (Mathf.Abs(nt - t) < 1e-5f) { t = nt; break; }
                t = nt;
            }
            return t;
        }

        private static float SolveBridgeT(TrailPiece b, float targetArc, float guess)
        {
            float len = Mathf.Max(1e-5f, b.Length);
            if (targetArc <= 1e-5f) return 0f;
            if (targetArc >= len - 1e-5f) return 1f;
            float t = Mathf.Clamp01(guess);
            for (int it = 0; it < 5; it++)
            {
                float f = BridgeArcBetween(b, 0f, t) - targetArc;
                float sp = BridgeSpeed(b, t);
                if (sp < 1e-5f) break;
                float nt = Mathf.Clamp01(t - f / sp);
                if (Mathf.Abs(nt - t) < 1e-5f) { t = nt; break; }
                t = nt;
            }
            return t;
        }

        // ------------------------------------------------------------------ piece construction

        public static TrailPiece MakeLanePiece(RailTrack.PoseState st, float startS)
        {
            NetManager nm = Singleton<NetManager>.instance;
            float arc = 0.05f;
            if (nm != null && st.LaneId != 0)
                arc = Mathf.Max(0.05f, LaneArcLength(nm.m_lanes.m_buffer[st.LaneId]));
            return new TrailPiece
            {
                LaneId = st.LaneId,
                SegmentId = st.SegmentId,
                ForwardSign = st.ForwardSign,
                StartS = startS,
                Length = arc,
                IsBridge = false
            };
        }

        private static Vector3 BezPos(TrailPiece b, float t)
        {
            float u = 1f - t;
            float uu = u * u, tt = t * t;
            return b.B0 * (uu * u) + b.B1 * (3f * uu * t) + b.B2 * (3f * u * tt) + b.B3 * (tt * t);
        }

        private static Vector3 BezTan(TrailPiece b, float t)
        {
            float u = 1f - t;
            return (b.B1 - b.B0) * (3f * u * u)
                   + (b.B2 - b.B1) * (6f * u * t)
                   + (b.B3 - b.B2) * (3f * t * t);
        }

        private static TrailPiece MakeBridge(Vector3 from, Vector3 fromFwd, Vector3 to, Vector3 toFwd,
            float startS, RailTrack.PoseState nextState)
        {
            float gap = Vector3.Distance(from, to);
            float handle = gap * 0.36f;
            TrailPiece b = new TrailPiece
            {
                IsBridge = true,
                StartS = startS,
                B0 = from,
                B1 = from + fromFwd.normalized * handle,
                B2 = to - toFwd.normalized * handle,
                B3 = to,
                NextState = nextState
            };
            b.Length = Mathf.Max(BridgeMinGap, BridgeArcBetween(b, 0f, 1f));
            b.ForwardSign = 1;
            return b;
        }

        private static void LaneEnd(TrailPiece pc, bool exit, out Vector3 pos, out Vector3 fwd)
        {
            NetLane nl = Singleton<NetManager>.instance.m_lanes.m_buffer[pc.LaneId];
            float t = exit ? (pc.ForwardSign >= 0 ? 1f : 0f) : (pc.ForwardSign >= 0 ? 0f : 1f);
            pos = nl.m_bezier.Position(t);
            Vector3 tan = nl.m_bezier.Tangent(t);
            if (tan.sqrMagnitude < 1e-8f) tan = Vector3.forward;
            fwd = tan.normalized * (pc.ForwardSign >= 0 ? 1f : -1f);
        }

        // ------------------------------------------------------------------ extend

        /// <summary>Appends the next lane (and, if needed, a bridge across the node gap) at the
        /// trail's tail (increasing S / ahead of the head).</summary>
        public static bool TryAppend(List<TrailPiece> trail, RailKind kind)
        {
            NetManager nm = Singleton<NetManager>.instance;
            if (nm == null || trail == null || trail.Count == 0) return false;
            TrailPiece last = trail[trail.Count - 1];
            if (last.IsBridge) return false;
            Vector3 exitP, facing;
            LaneEnd(last, true, out exitP, out facing);
            uint laneId; ushort segId; float entryOff; int sign;
            if (!RailTrack.TryPickNextLane(last.SegmentId, exitP, facing, 1, kind,
                    out laneId, out segId, out entryOff, out sign))
                return false;
            RailTrack.PoseState nextState = new RailTrack.PoseState
            {
                SegmentId = segId,
                LaneId = laneId,
                Offset = entryOff,
                ForwardSign = sign
            };
            TrailPiece added = MakeLanePiece(nextState, 0f);
            Vector3 entryP, entryFwd;
            LaneEnd(added, false, out entryP, out entryFwd);
            float curEnd = last.StartS + last.Length;
            float gap = Vector3.Distance(exitP, entryP);
            if (gap > BridgeMinGap)
            {
                TrailPiece br = MakeBridge(exitP, facing, entryP, entryFwd, curEnd, nextState);
                trail.Add(br);
                curEnd += br.Length;
            }
            added.StartS = curEnd;
            trail.Add(added);
            return true;
        }

        /// <summary>Prepends the preceding lane (and, if needed, a bridge across the node gap) at
        /// the trail's head (decreasing S / behind the head).</summary>
        public static bool TryPrepend(List<TrailPiece> trail, RailKind kind)
        {
            NetManager nm = Singleton<NetManager>.instance;
            if (nm == null || trail == null || trail.Count == 0) return false;
            TrailPiece first = trail[0];
            if (first.IsBridge) return false;
            Vector3 entryP, facing;
            LaneEnd(first, false, out entryP, out facing);
            uint laneId; ushort segId; float entryOff; int sign;
            if (!RailTrack.TryPickNextLane(first.SegmentId, entryP, facing, -1, kind,
                    out laneId, out segId, out entryOff, out sign))
                return false;
            TrailPiece added = MakeLanePiece(new RailTrack.PoseState
            {
                SegmentId = segId,
                LaneId = laneId,
                Offset = entryOff,
                ForwardSign = sign
            }, 0f);
            Vector3 exitP, exitFwd;
            LaneEnd(added, true, out exitP, out exitFwd);
            float chainStart = first.StartS;
            float boundaryS = chainStart;
            float gap = Vector3.Distance(exitP, entryP);
            if (gap > BridgeMinGap)
            {
                RailTrack.PoseState firstState = new RailTrack.PoseState
                {
                    SegmentId = first.SegmentId,
                    LaneId = first.LaneId,
                    Offset = first.ForwardSign >= 0 ? 0f : 1f,
                    ForwardSign = first.ForwardSign
                };
                TrailPiece br = MakeBridge(exitP, exitFwd, entryP, facing, 0f, firstState);
                br.StartS = chainStart - br.Length;
                trail.Insert(0, br);
                boundaryS = br.StartS;
            }
            added.StartS = boundaryS - added.Length;
            trail.Insert(0, added);
            return true;
        }

        // ------------------------------------------------------------------ sample

        public static bool TrySample(List<TrailPiece> trail, float s, out Vector3 pos, out Quaternion rot,
            out RailTrack.PoseState state)
        {
            pos = Vector3.zero;
            rot = Quaternion.identity;
            state = default(RailTrack.PoseState);
            NetManager nm = Singleton<NetManager>.instance;
            if (nm == null || trail == null || trail.Count == 0) return false;
            int idx = 0;
            int lastIdx = trail.Count - 1;
            while (idx < lastIdx)
            {
                TrailPiece pc = trail[idx];
                if (s <= pc.StartS + pc.Length + 1e-4f) break;
                idx++;
            }
            TrailPiece piece = trail[idx];
            float frac = piece.Length > 1e-5f ? Mathf.Clamp01((s - piece.StartS) / piece.Length) : 0f;
            if (piece.IsBridge)
            {
                float bt = SolveBridgeT(piece, frac * piece.Length, frac);
                Vector3 p = BezPos(piece, bt);
                Vector3 tan = BezTan(piece, bt);
                if (tan.sqrMagnitude < 1e-8f) tan = piece.B3 - piece.B0;
                if (tan.sqrMagnitude < 1e-8f) tan = Vector3.forward;
                pos = p;
                rot = Quaternion.LookRotation(tan.normalized, Vector3.up);
                state = piece.NextState;
                return true;
            }
            NetLane nl = nm.m_lanes.m_buffer[piece.LaneId];
            // Arc-length fraction measured in travel direction -> bezier parameter.
            bool rev = piece.ForwardSign < 0;
            float bezFrac = rev ? 1f - frac : frac;
            float t = SolveLaneT(nl, piece.Length, bezFrac * piece.Length, bezFrac);
            Vector3 lp = nl.m_bezier.Position(t);
            Vector3 ltan = nl.m_bezier.Tangent(t);
            if (ltan.sqrMagnitude < 1e-8f) ltan = Vector3.forward;
            Vector3 fwd = ltan.normalized * (piece.ForwardSign >= 0 ? 1f : -1f);
            pos = lp;
            rot = Quaternion.LookRotation(fwd, Vector3.up);
            state = new RailTrack.PoseState
            {
                SegmentId = piece.SegmentId,
                LaneId = piece.LaneId,
                Offset = t,
                ForwardSign = piece.ForwardSign
            };
            return true;
        }
    }
}