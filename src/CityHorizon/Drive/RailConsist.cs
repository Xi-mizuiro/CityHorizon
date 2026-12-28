using System.Collections.Generic;
using ColossalFramework;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Resolves a rail vehicle's full consist from the head prefab's m_trailers chain. The game
    /// already encodes the exact passenger/cargo car order (including a possible rear driving
    /// cab, which references the same prefab) on every train/tram/metro/monorail head prefab.
    /// </summary>
    public static class RailConsist
    {
        private const int MaxCars = 24;

        public static List<VehicleInfo> BuildInfos(VehicleInfo head)
        {
            List<VehicleInfo> infos = new List<VehicleInfo>();
            List<bool> inverted = new List<bool>();
            Build(head, infos, inverted);
            return infos;
        }

        /// <summary>Builds the car list and per-car "inverted" flags (a tail driving cab that
        /// references the head prefab is mounted turned 180°).</summary>
        public static void Build(VehicleInfo head, List<VehicleInfo> infos, List<bool> inverted)
        {
            if (infos == null) return;
            infos.Clear();
            if (inverted != null) inverted.Clear();
            if (head == null) return;
            infos.Add(head);
            if (inverted != null) inverted.Add(false);
            try
            {
                VehicleInfo.VehicleTrailer[] trailers = head.m_trailers;
                if (trailers == null) return;
                int selfCount = 0;
                for (int i = 0; i < trailers.Length && infos.Count < MaxCars; i++)
                {
                    VehicleInfo info = trailers[i].m_info;
                    if (info == null || trailers[i].m_probability <= 0) continue;
                    if (info.m_mesh == null) continue;
                    bool inv = trailers[i].m_invertProbability >= 100;
                    if (info == head)
                    {
                        // A self-reference is the tail driving cab (one is expected); ignore any
                        // malformed duplicate beyond that to prevent runaway consists.
                        if (selfCount >= 1) continue;
                        selfCount++;
                        inv = true;
                    }
                    infos.Add(info);
                    if (inverted != null) inverted.Add(inv);
                }
            }
            catch { }
        }

        public static float GapFor(RailKind kind, VehicleInfo prev, bool prevInverted, VehicleInfo next, bool nextInverted)
        {
            try
            {
                float prevRear = prevInverted ? prev.m_attachOffsetFront : prev.m_attachOffsetBack;
                float nextFront = nextInverted ? next.m_attachOffsetBack : next.m_attachOffsetFront;
                if (prevRear > 0.01f && nextFront > 0.01f && prevRear < 20f && nextFront < 20f)
                {
                    float sum = prevRear + nextFront;
                    // Some prefabs store the coupler distance from the pivot, others store the
                    // raw gap. Accept either form and clamp to a sane visual range.
                    if (sum < 3f) return Mathf.Clamp(sum, 0.05f, 2.5f);
                    float gap = sum - HalfLength(prev) - HalfLength(next);
                    if (gap > -0.5f && gap < 3f) return Mathf.Clamp(gap, 0.02f, 2.5f);
                }
            }
            catch { }
            switch (kind)
            {
                case RailKind.Tram: return 0.12f;
                case RailKind.Metro: return 0.18f;
                case RailKind.Train: return 0.25f;
                case RailKind.Monorail: return 0.12f;
                default: return 0.05f;
            }
        }

        public static float HalfLength(VehicleInfo info)
        {
            try
            {
                if (info != null && info.m_mesh != null)
                    return Mathf.Max(0.5f, info.m_mesh.bounds.size.z * 0.5f);
            }
            catch { }
            return 2f;
        }

        /// <summary>Translation from the track pivot (bottom-centre of the vehicle's bounds) to the
        /// raw prefab mesh origin. Rail specs are built in a centred local frame, so the prefab
        /// mesh must be shifted by this offset whenever it is drawn or previewed.</summary>
        public static Vector3 MeshOffset(VehicleInfo info)
        {
            try
            {
                if (info != null && info.m_mesh != null)
                {
                    Bounds b = info.m_mesh.bounds;
                    return new Vector3(-b.center.x, -b.min.y, -b.center.z);
                }
            }
            catch { }
            return Vector3.zero;
        }

        /// <summary>Center-to-center distance from the head car to car i for a consist layout.</summary>
        public static float CenterOffset(int index, List<VehicleInfo> cars, List<bool> inverted, RailKind kind)
        {
            float dist = 0f;
            for (int i = 1; i <= index && i < cars.Count; i++)
            {
                bool pinv = inverted != null && i - 1 < inverted.Count && inverted[i - 1];
                bool ninv = inverted != null && i < inverted.Count && inverted[i];
                dist += HalfLength(cars[i - 1]) + GapFor(kind, cars[i - 1], pinv, cars[i], ninv)
                        + HalfLength(cars[i]);
            }
            return dist;
        }
    }

    /// <summary>Positions a rail consist along the track. Uses the exact same track stepping as the
    /// driven head car, so previews and live trains share one layout implementation.</summary>
    public static class RailConsistLayout
    {
        private static readonly List<TrailPiece> s_previewTrail = new List<TrailPiece>(32);

        public static int Compute(RailTrack.PoseState head, RailKind kind, List<VehicleInfo> cars,
            List<bool> inverted, Vector3[] outPos, Quaternion[] outRot, bool[] outValid)
        {
            if (cars == null || cars.Count == 0) return 0;
            int n = cars.Count;
            Vector3 hp;
            Quaternion hr;
            bool headOk = RailTrack.TryGetPose(ref head, out hp, out hr);
            s_previewTrail.Clear();
            NetManager nm = Singleton<NetManager>.instance;
            if (!headOk || nm == null || head.LaneId == 0)
            {
                for (int i = 0; i < n; i++)
                {
                    bool inv0 = inverted != null && i < inverted.Count && inverted[i];
                    if (i < outPos.Length) outPos[i] = hp;
                    if (i < outRot.Length) outRot[i] = inv0 ? hr * Quaternion.Euler(0f, 180f, 0f) : hr;
                    if (i < outValid.Length) outValid[i] = false;
                }
                return n;
            }

            // Build the exact same trail the live consist uses (lane pieces + bridges across the
            // untracked gaps between trimmed lane endpoints) so previews and live trains agree
            // spatially everywhere, including while sitting across a junction/switch.
            NetLane headNL = nm.m_lanes.m_buffer[head.LaneId];
            float headOff = Mathf.Clamp01(head.Offset);
            float headEntryT = head.ForwardSign > 0 ? 0f : 1f;
            float headEntryDist = RailTrailUtil.LaneArcBetween(headNL, headEntryT, headOff);
            s_previewTrail.Add(RailTrailUtil.MakeLanePiece(head, -headEntryDist));

            float totalBack = 0f;
            for (int i = 1; i < n; i++)
            {
                bool pinv = inverted != null && i - 1 < inverted.Count && inverted[i - 1];
                bool ninv = inverted != null && i < inverted.Count && inverted[i];
                totalBack += RailConsist.HalfLength(cars[i - 1])
                             + RailConsist.GapFor(kind, cars[i - 1], pinv, cars[i], ninv)
                             + RailConsist.HalfLength(cars[i]);
            }
            int guard = 0;
            while (s_previewTrail[0].StartS > -(totalBack + 2f) && guard++ < 160)
            {
                if (!RailTrailUtil.TryPrepend(s_previewTrail, kind)) break;
            }
            float trailStart = s_previewTrail[0].StartS;
            float dist = 0f;
            for (int i = 0; i < n; i++)
            {
                if (i > 0)
                {
                    bool pinv = inverted != null && i - 1 < inverted.Count && inverted[i - 1];
                    bool ninv = inverted != null && i < inverted.Count && inverted[i];
                    dist += RailConsist.HalfLength(cars[i - 1])
                            + RailConsist.GapFor(kind, cars[i - 1], pinv, cars[i], ninv)
                            + RailConsist.HalfLength(cars[i]);
                }
                float s = -dist;
                Vector3 p = hp;
                Quaternion r = hr;
                RailTrack.PoseState st;
                bool ok = s >= trailStart - 1e-3f
                          && RailTrailUtil.TrySample(s_previewTrail, s, out p, out r, out st);
                bool inv = inverted != null && i < inverted.Count && inverted[i];
                if (inv) r = r * Quaternion.Euler(0f, 180f, 0f);
                if (i < outPos.Length) outPos[i] = p;
                if (i < outRot.Length) outRot[i] = r;
                if (i < outValid.Length) outValid[i] = ok;
            }
            return n;
        }
    }
}