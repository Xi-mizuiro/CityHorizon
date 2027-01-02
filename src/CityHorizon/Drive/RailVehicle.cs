using System;
using System.Collections.Generic;
using ColossalFramework;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Track-constrained player vehicle for trams, metros, trains, monorails and cable cars.
    /// Longitudinal traction/braking follows the same AccelerationScale/SpeedScale settings as road
    /// vehicles, while steering is replaced by the real lane graph (RailTrack). The full consist is
    /// laid out behind the driven head car along the track.
    /// </summary>
    public class RailVehicle : IDriveVehicle
    {
        public VehicleSpec Spec { get; private set; }
        public ModSettings Settings;
        ModSettings IDriveVehicle.Settings { get { return Settings; } }
        public Transform Root { get; private set; }
        public Transform VisualChild;
        public Vector3 Position { get; private set; }
        public Quaternion Rotation { get; private set; }

        public float SpeedKmh { get; private set; }
        public float ForwardSpeed { get; private set; }
        /// <summary>World displacement multiplier. Dashboard SpeedKmh/ForwardSpeed and traction/
        /// braking integration stay in displayed units; only world trail advance is scaled.</summary>
        public float WorldSpeedScale
        {
            get
            {
                return Settings != null && Settings.MatchVanillaTrafficSpeed
                    ? ModSettings.VanillaTrafficSpeedScale
                    : 1f;
            }
        }
        public float ForwardAccelSmoothed { get; private set; }
        public float LateralAccelSmoothed { get; private set; }
        public bool OnRoad { get { return true; } }
        public bool IsAirborne { get { return false; } }
        public float WaterImmersion { get { return 0f; } }
        public float BodyOffsetY { get { return 0f; } }
        public float SteerAngle { get { return 0f; } }
        public float Rpm { get; private set; }
        public string GearText { get; private set; }
        public float MaxSpeedNow
        {
            get
            {
                float scale = 1f;
                if (Settings != null)
                    scale = Settings.SpeedScale * (Settings.RailSpeedPercent / 100f);
                return Mathf.Max(2f, (Spec != null ? Spec.BaseMaxSpeed : 10f) * Mathf.Max(0.1f, scale));
            }
        }
        public int WheelCount { get { return 4; } }
        public bool IsRailVehicle { get { return true; } }

        public RailTrack.PoseState Pose;
        public int CarCount { get { return m_cars.Count; } }
        public bool IsReversing { get { return m_reversed; } }
        public bool CarInverted(int index)
        {
            return m_carInverted != null && index >= 0 && index < m_carInverted.Count && m_carInverted[index];
        }
        public VehicleInfo CarInfo(int index)
        {
            return (index >= 0 && index < m_cars.Count) ? m_cars[index] : null;
        }

        private List<VehicleInfo> m_cars = new List<VehicleInfo>();
        private List<bool> m_carInverted = new List<bool>();
        // The consist follows a single recorded trail of the route the head has actually taken.
        // Trail pieces form one continuous chain (lane pieces plus bridge pieces across the node
        // gaps between trimmed lane endpoints): trailing cars are placed at fixed path distances
        // behind the head on that chain, so they can never re-derive a different branch at a
        // switch, get stuck at a node, or snap to a re-seated layout.
        private readonly List<TrailPiece> m_trail = new List<TrailPiece>(32);
        private float[] m_carDist = new float[1];
        private float m_headS;
        private bool m_trailReady;
        private Vector3[] m_carPos = new Vector3[1];
        private Quaternion[] m_carRot = new Quaternion[1];
        private bool[] m_carValid = new bool[1];
        private float m_speed;             // m/s signed (+ forward along facing)
        private bool m_reversed;           // travelling opposite the initial forward direction
        private float m_rpm;
        private float m_reverseHold;
        private string m_gearText = "N";
        private float m_wheelSpin;
        private float m_lastForwardSpeed;
        private bool m_hasLastSpeeds;
        private float m_lastYaw;
        private bool m_hasLastYaw;
        
        public float WheelCompression(int index) { return 0f; }
        public float WheelSpinAngle(int index) { return m_wheelSpin; }

        public bool GetCarPose(int index, out Vector3 pos, out Quaternion rot)
        {
            if (index >= 0 && index < m_carPos.Length && index < m_carValid.Length)
            {
                pos = m_carPos[index];
                rot = m_carRot[index];
                return m_carValid[index];
            }
            pos = Position;
            rot = Rotation;
            return false;
        }

        public void Init(VehicleSpec spec, ModSettings settings, Vector3 rootPosition, Quaternion rotation,
            Transform root, Transform visualChild, RailTrack.PoseState pose)
        {
            Spec = spec;
            Settings = settings;
            Root = root;
            VisualChild = visualChild;
            m_cars = new List<VehicleInfo>();
            m_carInverted = new List<bool>();
            RailConsist.Build(spec != null ? spec.Info : null, m_cars, m_carInverted);
            if (m_cars.Count == 0 && spec != null && spec.Info != null)
            {
                m_cars.Add(spec.Info);
                m_carInverted.Add(false);
            }
            m_carPos = new Vector3[m_cars.Count];
            m_carRot = new Quaternion[m_cars.Count];
            m_carValid = new bool[m_cars.Count];
            ComputeCarDistances();
            m_trail.Clear();
            m_trailReady = false;
            m_headS = 0f;

            Pose = pose;
            if (Pose.LaneId == 0)
            {
                Vector3 wp, wd;
                RailTrack.PoseState found;
                if (spec != null && RailTrack.TryFindLaneAt(rootPosition, rotation * Vector3.forward, spec.Rail, out found, out wp, out wd))
                    Pose = found;
            }
            m_speed = 0f;
            m_reversed = false;
            m_rpm = spec != null ? spec.IdleRpm : 600f;
            m_reverseHold = 0f;
            m_gearText = "N";
            m_wheelSpin = 0f;
            m_lastForwardSpeed = 0f;
            m_hasLastSpeeds = false;
            m_hasLastYaw = false;
            Rpm = m_rpm;
            GearText = m_gearText;
            SpeedKmh = 0f;
            ForwardSpeed = 0f;
            ForwardAccelSmoothed = 0f;
            LateralAccelSmoothed = 0f;
            RefreshPose(true);
        }

        public bool ResetOnTrack(Vector3 pos, Quaternion rot)
        {
            if (Spec == null) return false;
            RailTrack.PoseState found;
            Vector3 wp, wd;
            if (!RailTrack.TryFindLaneAt(pos, rot * Vector3.forward, Spec.Rail, out found, out wp, out wd))
                return false;
            Pose = found;
            m_speed = 0f;
            m_reversed = false;
            m_reverseHold = 0f;
            m_gearText = "N";
            GearText = m_gearText;
            ForwardSpeed = 0f;
            SpeedKmh = 0f;
            ForwardAccelSmoothed = 0f;
            LateralAccelSmoothed = 0f;
            m_hasLastSpeeds = false;
            RefreshPose(true);
            return true;
        }

        public void Step(float frameDt, DriveInput input)
        {
            if (Spec == null || Settings == null || Pose.LaneId == 0)
            {
                if (Spec == null || Settings == null) return;
                // Try to reacquire a lane if the initial lookup failed.
                if (frameDt > 0f && Pose.LaneId == 0)
                {
                    Vector3 wp, wd;
                    RailTrack.PoseState found;
                    if (RailTrack.TryFindLaneAt(Position, Rotation * Vector3.forward, Spec.Rail, out found, out wp, out wd))
                        Pose = found;
                }
                return;
            }
            float dt = Mathf.Clamp(frameDt, 0.0005f, 0.05f);
            float throttle = input != null ? Mathf.Clamp01(input.Throttle) : 0f;
            float brake = input != null ? Mathf.Clamp01(input.Brake) : 0f;
            bool hand = input != null && input.Handbrake;
            bool panelBrake = input != null && input.PanelHold && brake > 0.01f;

            float maxSpeed = MaxSpeedNow;
            float accel = Spec.BaseAccel * Settings.AccelerationScale;
            float brakeDecel = Spec.BaseBrakeDecel;
            float dragAccel = Spec.RollingCoeff * 9.81f;

            int steps = Mathf.Clamp(Mathf.CeilToInt(dt / 0.008f), 1, 8);
            float h = dt / steps;
            for (int si = 0; si < steps; si++)
            {
                float v = m_speed;
                float absV = Mathf.Abs(v);
                float power = Mathf.Clamp01((maxSpeed - absV) / Mathf.Max(0.8f, maxSpeed * 0.06f));
                float drag = dragAccel + (Spec.DragCoeff * v * v / Mathf.Max(1f, Spec.Mass));
                float dv = 0f;

                if (hand)
                {
                    // Emergency / holding brake: clearly stronger than service braking and does not reverse.
                    // dv is an acceleration (m/s^2); the substep integration below multiplies by h.
                    dv = -Mathf.Sign(v) * brakeDecel * Settings.RailEmergencyBrake;
                    if (Mathf.Abs(v) < 0.05f) { m_speed = 0f; m_reverseHold = 0f; continue; }
                }
                else if (panelBrake)
                {
                    // Panel service brake: stop and hold in either direction, never reverse.
                    if (Mathf.Abs(v) < 0.05f) { m_speed = 0f; m_reverseHold = 0f; continue; }
                    dv = -Mathf.Sign(v) * brakeDecel;
                }
                else if (v > 0.12f)
                {
                    if (throttle > 0.01f) dv += throttle * accel * power;
                    if (brake > 0.01f) dv -= brake * brakeDecel;
                    dv -= Mathf.Sign(v) * drag;
                }
                else if (v < -0.12f)
                {
                    // Reversing: forward pedal brakes first, reverse pedal adds reverse power.
                    if (brake > 0.01f) dv -= brake * accel * power;
                    if (throttle > 0.01f) dv += throttle * brakeDecel;
                    dv -= Mathf.Sign(v) * drag;
                }
                else
                {
                    // Holding the brake at a standstill keeps the train stationary (no creep).
                    if (hand)
                    {
                        m_speed = 0f;
                        m_reverseHold = 0f;
                        continue;
                    }
                    m_speed = Mathf.MoveTowards(v, 0f, (drag + 0.5f) * h);
                    if (throttle > 0.01f)
                    {
                        m_reverseHold = 0f;
                        m_speed = Mathf.Min(0.15f, m_speed + throttle * accel * h);
                    }
                    else if (brake > 0.01f)
                    {
                        m_reverseHold += h;
                        if (m_reverseHold >= 0.35f)
                        {
                            float reverseMax = Mathf.Min(maxSpeed * 0.30f, 12f);
                            if (absV < reverseMax)
                                m_speed = Mathf.Max(-0.15f, m_speed - brake * accel * h);
                        }
                    }
                    else
                    {
                        m_reverseHold = 0f;
                    }
                    continue;
                }

                float next = v + dv * h;
                // Never flip direction inside one substep from braking alone; stop at zero instead.
                if (v > 0f && next < 0f) next = 0f;
                if (v < 0f && next > 0f) next = 0f;
                if (next > maxSpeed) next = Mathf.MoveTowards(next, maxSpeed, Mathf.Abs(dv) * h + 0.5f * h);
                if (next < -Mathf.Min(maxSpeed * 0.30f, 12f)) next = -Mathf.Min(maxSpeed * 0.30f, 12f);
                m_speed = next;
            }

            // Move the head along the recorded consist trail; every trailing car is sampled at a fixed
            // path distance behind it. The trail is one continuous chain of the lanes the head has
            // actually travelled, so trailing cars always take the same branch the head took and
            // can never get stuck at a switch or snap to a re-seated layout.
            float moveDist = m_speed * dt * WorldSpeedScale;
            if (!m_trailReady) InitTrail();
            if (Mathf.Abs(moveDist) > 1e-6f && m_trailReady)
            {
                float targetS = m_headS + moveDist;
                bool ok = moveDist > 0f ? ExtendTrailAhead(ref targetS) : ExtendTrailBehind(ref targetS);
                m_headS = targetS;
                if (!ok)
                {
                    m_speed = 0f;
                    m_reverseHold = 0f;
                }
                RebaseTrailIfNeeded();
                TrimTrail();
                SyncHeadPoseFromTrail();
                UpdateConsistFromTrail();
            }

            // Telemetry
            if (m_speed < -0.05f) m_reversed = true;
            else if (m_speed > 0.05f) m_reversed = false;
            ForwardSpeed = m_speed;
            SpeedKmh = Mathf.Abs(m_speed) * 3.6f;
            float dtSafe = Mathf.Max(0.0005f, dt);
            if (m_hasLastSpeeds)
            {
                float a = (m_speed - m_lastForwardSpeed) / dtSafe;
                ForwardAccelSmoothed = Mathf.Lerp(ForwardAccelSmoothed, Mathf.Clamp(a, -15f, 15f), 0.25f);
            }
            float yaw = Rotation.eulerAngles.y;
            if (m_hasLastYaw)
            {
                float yawRate = Mathf.DeltaAngle(m_lastYaw, yaw) * Mathf.Deg2Rad / dtSafe;
                float lat = m_speed * yawRate;
                LateralAccelSmoothed = Mathf.Lerp(LateralAccelSmoothed, Mathf.Clamp(lat, -20f, 20f), 0.20f);
            }
            m_lastYaw = yaw;
            m_hasLastYaw = true;
            m_lastForwardSpeed = m_speed;
            m_hasLastSpeeds = true;

            // Driver display: traction-unit style power/coast/reverse indicator + smoothed RPM.
            if (m_gearText == null) m_gearText = "N";
            if (m_speed > 0.15f) m_gearText = "D";
            else if (m_speed < -0.15f) m_gearText = "R";
            else if (throttle > 0.05f) m_gearText = "D";
            else if (brake > 0.05f) m_gearText = "R";
            else m_gearText = "N";
            GearText = m_gearText;

            float targetRpm = Spec.IdleRpm + (Spec.RedlineRpm - Spec.IdleRpm)
                              * Mathf.Clamp01(Mathf.Abs(m_speed) / Mathf.Max(1f, maxSpeed))
                              + throttle * 0.10f * (Spec.RedlineRpm - Spec.IdleRpm);
            m_rpm = Mathf.Lerp(m_rpm, targetRpm, 1f - Mathf.Exp(-dt * 5.5f));
            Rpm = m_rpm;
            m_wheelSpin += m_speed / Mathf.Max(0.2f, Spec.AvgRadius) * dt * WorldSpeedScale;
        }

        private void RefreshPose(bool forceLayout)
        {
            if (forceLayout || !m_trailReady)
            {
                InitTrail();
                return;
            }
            Vector3 p;
            Quaternion r;
            if (RailTrack.TryGetPose(ref Pose, out p, out r))
            {
                Position = p;
                Rotation = r;
            }
            if (Root != null)
            {
                Root.position = Position;
                Root.rotation = Rotation;
            }
        }

        private RailKind RailKindNow { get { return Spec != null ? Spec.Rail : RailKind.None; } }

        private void ComputeCarDistances()
        {
            int n = m_cars != null ? m_cars.Count : 0;
            if (n <= 0) { m_carDist = new float[0]; return; }
            if (m_carDist == null || m_carDist.Length != n) m_carDist = new float[n];
            RailKind kind = RailKindNow;
            m_carDist[0] = 0f;
            for (int i = 1; i < n; i++)
            {
                bool pinv = m_carInverted != null && i - 1 < m_carInverted.Count && m_carInverted[i - 1];
                bool ninv = m_carInverted != null && i < m_carInverted.Count && m_carInverted[i];
                m_carDist[i] = m_carDist[i - 1]
                               + RailConsist.HalfLength(m_cars[i - 1])
                               + RailConsist.GapFor(kind, m_cars[i - 1], pinv, m_cars[i], ninv)
                               + RailConsist.HalfLength(m_cars[i]);
            }
        }

        /// <summary>Builds the consist trail at spawn / reset: starts with the head's lane piece
        /// and walks backward through the lane graph so the full consist fits behind the head.</summary>
        private void InitTrail()
        {
            m_trail.Clear();
            m_headS = 0f;
            m_trailReady = false;
            NetManager nm = Singleton<NetManager>.instance;
            if (nm == null || Pose.LaneId == 0 || m_cars == null || m_cars.Count == 0) return;
            if (m_carDist == null || m_carDist.Length != m_cars.Count) ComputeCarDistances();
            NetLane nl = nm.m_lanes.m_buffer[Pose.LaneId];
            float entryT = Pose.ForwardSign > 0 ? 0f : 1f;
            float entryDist = RailTrailUtil.LaneArcBetween(nl, entryT, Mathf.Clamp01(Pose.Offset));
            m_trail.Add(RailTrailUtil.MakeLanePiece(Pose, -entryDist));
            float cover = (m_carDist.Length > 0 ? m_carDist[m_carDist.Length - 1] : 0f) + 40f;
            int guard = 0;
            while (m_trail[0].StartS > -cover && guard++ < 160)
            {
                if (!TryPrependTrailPiece()) break;
            }
            m_trailReady = true;
            SyncHeadPoseFromTrail();
            UpdateConsistFromTrail();
        }

        private bool TryPrependTrailPiece()
        {
            return RailTrailUtil.TryPrepend(m_trail, RailKindNow);
        }

        private bool TryAppendTrailPiece()
        {
            return RailTrailUtil.TryAppend(m_trail, RailKindNow);
        }

        /// <summary>Appends trail pieces ahead of the head until targetS is covered; clamps
        /// targetS to the trail end and returns false when a dead end blocks the way.</summary>
        private bool ExtendTrailAhead(ref float targetS)
        {
            int guard = 0;
            while (m_trail.Count > 0)
            {
                TrailPiece last = m_trail[m_trail.Count - 1];
                float endS = last.StartS + last.Length;
                if (targetS <= endS + 1e-4f) return true;
                if (guard++ >= 96 || !TryAppendTrailPiece())
                {
                    targetS = endS;
                    return false;
                }
            }
            targetS = m_headS;
            return false;
        }

        /// <summary>Prepends trail pieces behind the head while reversing; clamps targetS to the
        /// trail start and returns false when a dead end blocks further reverse movement.</summary>
        private bool ExtendTrailBehind(ref float targetS)
        {
            int guard = 0;
            while (m_trail.Count > 0)
            {
                float startS = m_trail[0].StartS;
                if (targetS >= startS - 1e-4f) return true;
                if (guard++ >= 96 || !TryPrependTrailPiece())
                {
                    targetS = startS;
                    return false;
                }
            }
            targetS = m_headS;
            return false;
        }

        private void RebaseTrailIfNeeded()
        {
            if (Mathf.Abs(m_headS) < 100000f) return;
            float shift = m_headS;
            for (int i = 0; i < m_trail.Count; i++)
            {
                TrailPiece p = m_trail[i];
                p.StartS -= shift;
                m_trail[i] = p;
            }
            m_headS = 0f;
        }

        private void TrimTrail()
        {
            if (m_trail.Count <= 4 || m_carDist == null || m_carDist.Length == 0) return;
            float tailS = m_headS - m_carDist[m_carDist.Length - 1];
            float keepFrom = tailS - 30f;
            int drop = 0;
            while (drop < m_trail.Count - 4 && m_trail[drop].StartS + m_trail[drop].Length < keepFrom)
                drop++;
            if (drop > 0) m_trail.RemoveRange(0, drop);
        }

        private bool TrySampleTrail(float s, out Vector3 pos, out Quaternion rot, out RailTrack.PoseState state)
        {
            if (RailTrailUtil.TrySample(m_trail, s, out pos, out rot, out state)) return true;
            pos = Position;
            rot = Rotation;
            state = Pose;
            return false;
        }

        private void SyncHeadPoseFromTrail()
        {
            Vector3 p;
            Quaternion r;
            RailTrack.PoseState st;
            if (!TrySampleTrail(m_headS, out p, out r, out st)) return;
            Position = p;
            Rotation = r;
            Pose = st;
            if (Root != null)
            {
                Root.position = Position;
                Root.rotation = Rotation;
            }
        }

        private void UpdateConsistFromTrail()
        {
            int n = m_cars != null ? m_cars.Count : 0;
            if (n <= 0 || m_carDist == null) return;
            n = Mathf.Min(n, m_carDist.Length);
            for (int i = 0; i < n; i++)
            {
                Vector3 cp;
                Quaternion cr;
                RailTrack.PoseState st;
                bool ok = TrySampleTrail(m_headS - m_carDist[i], out cp, out cr, out st);
                if (m_carInverted != null && i < m_carInverted.Count && m_carInverted[i])
                    cr = cr * Quaternion.Euler(0f, 180f, 0f);
                if (i < m_carPos.Length) m_carPos[i] = cp;
                if (i < m_carRot.Length) m_carRot[i] = cr;
                if (i < m_carValid.Length) m_carValid[i] = ok;
            }
        }

        public static bool TryGetConsistPreview(RailTrack.PoseState head, RailKind kind, List<VehicleInfo> cars,
            List<bool> inverted, Vector3[] outPos, Quaternion[] outRot, bool[] outValid)
        {
            int n = RailConsistLayout.Compute(head, kind, cars, inverted, outPos, outRot, outValid);
            return n > 0;
        }
    }
}
