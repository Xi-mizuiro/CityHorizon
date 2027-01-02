using System;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Ground sample for one frame. All five samples (four wheels + center) are reduced to one
    /// coherent local plane so the four wheels can never snap to different surfaces independently.
    /// Physics substeps evaluate this plane at the wheels' real (moved) XZ positions.
    /// </summary>
    public class GroundInfo
    {
        public float[] WheelY = new float[4];
        public bool[] WheelOnRoad = new bool[4];
        public float CenterY;
        public bool CenterOnRoad;
        public Vector3 Normal = Vector3.up;

        // Local tangent plane: y = PlanePoint.y + PlaneSlopeX * (x - PlanePoint.x) + PlaneSlopeZ * (z - PlanePoint.z)
        public bool HasPlane;
        public Vector3 PlanePoint;
        public float PlaneSlopeX;
        public float PlaneSlopeZ;

        public void SetPlane(float cx, float cy, float cz, float slopeX, float slopeZ)
        {
            HasPlane = true;
            PlanePoint = new Vector3(cx, cy, cz);
            PlaneSlopeX = slopeX;
            PlaneSlopeZ = slopeZ;
            Vector3 n = new Vector3(-slopeX, 1f, -slopeZ);
            if (n.sqrMagnitude < 0.01f) n = Vector3.up;
            n.Normalize();
            Normal = n;
        }

        public float SampleY(float x, float z)
        {
            if (!HasPlane) return CenterY;
            return PlanePoint.y + PlaneSlopeX * (x - PlanePoint.x) + PlaneSlopeZ * (z - PlanePoint.z);
        }
    }

    /// <summary>
    /// Multi-point sweep probes around the vehicle's footprint. Twelve horizontal rays
    /// (three per face) are cast from the hull surface outward along the car's axes.
    /// </summary>
    public class ObstacleScan
    {
        public bool Enabled;
        public const int MaxProbes = 12;
        public int Count;
        public bool[] Hit = new bool[MaxProbes];
        public float[] Distance = new float[MaxProbes];
        public float[] Allowed = new float[MaxProbes];
        public Vector3[] Origins = new Vector3[MaxProbes];
        public Vector3[] LocalOrigins = new Vector3[MaxProbes];
        public Vector3[] Dirs = new Vector3[MaxProbes];
        public Vector3[] LocalDirs = new Vector3[MaxProbes];
        public Vector3[] HitNormals = new Vector3[MaxProbes]; // world-space obstacle normal (points toward the car)
        public byte[] Faces = new byte[MaxProbes]; // 0 front, 1 rear, 2 right, 3 left
        public Vector3 CenterPoint;
        public float ProbeHeight;
        public int Generation;
    }

    public class PlayerVehicle : IDriveVehicle
    {
        public VehicleSpec Spec;
        public ModSettings Settings;
        ModSettings IDriveVehicle.Settings { get { return Settings; } }
        public Transform Root;
        public Transform VisualChild;

        // Rigid-body state. ComPosition is the center of mass; Velocity is COM velocity.
        public Vector3 ComPosition;
        public Quaternion Rotation = Quaternion.identity;
        public Vector3 Velocity;
        public Vector3 OmegaLocal;
        public Vector3 OmegaWorld { get { return Rot(Rotation, OmegaLocal); } }

        // Root origin (ground-center reference used by visuals / cameras / probes)
        public Vector3 Position { get { return ComPosition - Rot(Rotation, m_comLocal); } }
        // Local COM offset currently applied to ComPosition; refreshed live when the heavy-CG
        // height slider changes so the body keeps its pose while the physical COM moves.
        private Vector3 m_comLocal;

        // Stats
        public float SpeedKmh;
        public float ForwardSpeed;
        /// <summary>World displacement multiplier. Dashboard SpeedKmh/ForwardSpeed and all internal
        /// physics stay in the existing displayed scale; only world position advance is scaled.</summary>
        public float WorldSpeedScale
        {
            get
            {
                return Settings != null && Settings.MatchVanillaTrafficSpeed
                    ? ModSettings.VanillaTrafficSpeedScale
                    : 1f;
            }
        }
        public Vector3 WorldVelocity { get { return Velocity * WorldSpeedScale; } }
        public float Rpm;
        public int Gear;
        public int DriveDir = 1;
        public float SteerAngle;
        public float SteerInput; // raw -1..1 steering axis after the last Step (for turn signals)
        public float ThrottleInput;
        public float BrakeInput;
        public bool HandbrakeInput;
        public bool BrakeLightOn; // driver's service brake pedal, plus handbrake/panel hold when HandbrakeBrakeLight is enabled
        public int GroundedCount;
        public bool OnRoad = true;
        public float WaterImmersion { get; private set; }
        public float WaterSubmergedFraction { get; private set; }
        public bool EngineStalled { get; private set; }
        public float AvgCompression;
        public float ForwardAccelSmoothed;
        public float LateralAccelSmoothed;
        public float BodyOffsetY; // visual body rise from static sag (for camera/cockpit alignment)

        public int WheelCount { get { return Spec != null ? Mathf.Clamp(Spec.WheelCount, 2, 4) : 4; } }
        public bool IsRailVehicle { get { return false; } }

        // Explicit IDriveVehicle property implementations (the road model keeps its public fields).
        VehicleSpec IDriveVehicle.Spec { get { return Spec; } }
        Transform IDriveVehicle.Root { get { return Root; } }
        Quaternion IDriveVehicle.Rotation { get { return Rotation; } }
        float IDriveVehicle.SpeedKmh { get { return SpeedKmh; } }
        float IDriveVehicle.ForwardSpeed { get { return ForwardSpeed; } }
        float IDriveVehicle.LateralAccelSmoothed { get { return LateralAccelSmoothed; } }
        bool IDriveVehicle.OnRoad { get { return OnRoad; } }
        bool IDriveVehicle.IsAirborne { get { return GroundedCount <= 0; } }
        float IDriveVehicle.WaterImmersion { get { return WaterImmersion; } }
        float IDriveVehicle.BodyOffsetY { get { return BodyOffsetY; } }
        float IDriveVehicle.SteerAngle { get { return SteerAngle; } }
        float IDriveVehicle.Rpm { get { return Rpm; } }

        /// <summary>Smoothed suspension travel of wheel i (metres, + = compressed / wheel up).</summary>
        public float WheelCompression(int i) { return (i >= 0 && i < WheelCount) ? m_visComp[i] : 0f; }

        /// <summary>Accumulated rolling angle of wheel i in radians.</summary>
        public float WheelSpinAngle(int i) { return (i >= 0 && i < WheelCount) ? m_wheelSpin[i] : 0f; }

        /// <summary>
        /// Tire-effect telemetry for wheel i after the last physics sub-step: whether the tire is
        /// touching the ground, the ground contact point (at the tire centre XZ, on the sampled
        /// ground plane), the ground normal, and a 0..1 slip intensity (lateral slide or locked
        /// handbrake rear wheel). Used for skid marks and tire smoke; does not alter physics.
        /// </summary>
        public bool GetWheelEffectState(int index, out Vector3 point, out Vector3 normal, out float slip, out bool onRoad)
        {
            point = Vector3.zero;
            normal = Vector3.up;
            slip = 0f;
            onRoad = true;
            if (Spec == null || index < 0 || index >= WheelCount) return false;
            if (!m_wheelGrounded[index]) return false;
            onRoad = m_groundRoad[index];
            normal = m_groundNormal;
            if (normal.sqrMagnitude < 0.01f || normal.y < 0.35f) normal = Vector3.up;
            normal.Normalize();
            Vector3 anchorLocal = new Vector3(Spec.WheelLocal[index].x, Spec.AnchorHeight, Spec.WheelLocal[index].z);
            Vector3 aw = Position + Rot(Rotation, anchorLocal);
            float gy = GroundPlaneY(aw.x, aw.z);
            point = new Vector3(aw.x, gy, aw.z);
            slip = Mathf.Clamp01(m_wheelSlip[index]);
            return true;
        }

        // Longitudinal slip ratio currently carried by wheel i (relaxed tire state, signed:
        // positive = wheel spinning faster than the road along travel, negative = braking slip).
        public float WheelSlipRatio(int i) { return (i >= 0 && i < WheelCount) ? m_wheelKappa[i] : 0f; }
        /// <summary>Actual angular velocity of wheel i (rad/s, + = rolling forward).</summary>
        public float WheelOmega(int i) { return (i >= 0 && i < WheelCount) ? m_wheelOmega[i] : 0f; }

        // Internal
        private int m_frontCount = 2;
        private int m_rearCount = 2;
        private readonly int[] m_axleMate = new int[4] { -1, -1, -1, -1 };
        private bool m_isTwoWheeler;
        private float[] m_groundY = new float[4];
        private bool[] m_groundRoad = new bool[4];
        private bool[] m_wheelGrounded = new bool[4];
        private float[] m_wheelSlip = new float[4];
        private float[] m_wheelComp = new float[4];
        private float[] m_visComp = new float[4]; // frame-smoothed compression for the wheel rig
        private float[] m_wheelSpin = new float[4]; // accumulated wheel roll angle (radians)
        // Per-wheel rotational state for the longitudinal tire model. m_wheelOmega is the real
        // wheel angular velocity (rad/s, + = rolling forward); m_wheelKappa is the relaxed
        // longitudinal slip ratio used by the combined-slip tire force.
        private float[] m_wheelOmega = new float[4];
        private float[] m_wheelKappa = new float[4];
        private Vector3 m_groundNormal = Vector3.up;
        private float m_centerGroundY;
        private bool m_centerOnRoad = true;
        private bool m_hasWaterSurface;
        private float m_waterSurfaceY;
        // Simplified water: weak buoyancy + exponential drag give a slow sink instead of the
        // car behaving like a boat or driving freely on the lakebed. Values tuned in-game.
        private const float WaterBuoyancyFactor = 0.22f;
        private const float WaterHorizontalDrag = 3.4f;
        private const float WaterVerticalDrag = 6.0f;
        private const float WaterAngularDrag = 3.2f;
        private bool m_hasGroundPlane;
        private Vector3 m_planePoint;
        private float m_planeSlopeX;
        private float m_planeSlopeZ;
        // Ground-plane continuity: removes sampling steps/noise between frames without lagging
        // real slopes (the previous plane is evaluated at the new sample XZ before comparing).
        private bool m_hasPrevPlane;
        private Vector3 m_prevPlanePoint;
        private float m_prevPlaneSlopeX;
        private float m_prevPlaneSlopeZ;
        // Total positional bump-stop correction budget per frame (metres): a bad sample can
        // never turn into a multi-metre upward teleport.
        private float m_liftBudget;
        private float m_steerAngle;
        private int m_gear = 1;
        private int m_gearTextGear = -1;
        private string m_gearTextCache = "D1";
        private float m_shiftTimer;
        private float m_rpm;
        private float m_reverseTimer;
        private float m_forwardTimer;
        private ObstacleScan m_scan;
        private bool m_hasScan;
        private float m_lastForwardSpeed;
        private float m_lastLateralSpeed;
        private bool m_hasLastSpeeds;
        private float m_bodyOffset;

        private float m_lastBrakePedal;
        private bool m_brakeLightPedalOn;

        // Reused scratch buffers (SubStep / ResolveObstacles run on the main thread only).
        private readonly Vector3[] m_tmpAnchors = new Vector3[4];
        private readonly float[] m_tmpGy = new float[4];
        private readonly float[] m_tmpComp = new float[4];
        private readonly Vector3[] m_contactNormal = new Vector3[ObstacleScan.MaxProbes];
        private readonly float[] m_contactPen = new float[ObstacleScan.MaxProbes];
        private readonly Vector3[] m_contactPoint = new Vector3[ObstacleScan.MaxProbes];

        public const int ProbeFront = 0;
        public const int ProbeBack = 1;
        public const int ProbeRight = 2;
        public const int ProbeLeft = 3;
        public const int ProbeCount = 12;
        public const float ProbeSkin = 0.045f;

        public float MaxSpeedNow
        {
            get { return Mathf.Max(5f, Spec.BaseMaxSpeed * TopSpeedScale); }
        }

        /// <summary>
        /// Global SpeedScale plus the stock-top-speed ratio for emergency vehicles (fire truck /
        /// ambulance / police car sliders). At stock settings every factor is exactly 1.0, so
        /// all existing vehicles keep their original top speed and gearing.
        /// </summary>
        private float TopSpeedScale
        {
            get
            {
                float speedSetting = Settings != null ? Settings.SpeedScale : 1f;
                float scale = Mathf.Clamp(speedSetting, 0.4f, 4f);
                if (Settings != null && Spec != null
                    && Spec.EmergencyKind != EmergencyVehicleKind.None && Spec.EmergencyBaseSpeedKmh > 0.01f)
                {
                    float targetKmh;
                    switch (Spec.EmergencyKind)
                    {
                        case EmergencyVehicleKind.FireTruck: targetKmh = Settings.FireTruckTopSpeedKmh; break;
                        case EmergencyVehicleKind.Ambulance: targetKmh = Settings.AmbulanceTopSpeedKmh; break;
                        case EmergencyVehicleKind.PoliceCar: targetKmh = Settings.PoliceCarTopSpeedKmh; break;
                        default: targetKmh = Spec.EmergencyBaseSpeedKmh; break;
                    }
                    if (targetKmh > 0.01f && !float.IsNaN(targetKmh) && !float.IsInfinity(targetKmh))
                        scale *= targetKmh / Spec.EmergencyBaseSpeedKmh;
                }
                return scale;
            }
        }

        public string GearText
        {
            get
            {
                if (DriveDir < 0) return "R";
                int g = Mathf.Clamp(m_gear, 1, Spec.GearRatios.Length);
                if (g != m_gearTextGear)
                {
                    m_gearTextGear = g;
                    m_gearTextCache = "D" + g;
                }
                return m_gearTextCache;
            }
        }

        public string ViewNameStub { get { return ""; } }

        public void Init(VehicleSpec spec, ModSettings settings, Vector3 rootPosition, Quaternion rotation, Transform root, Transform visualChild)
        {
            Spec = spec;
            Settings = settings;
            InitWheelLayout();
            Root = root;
            VisualChild = visualChild;
            SetRootPose(rootPosition, rotation);
            Velocity = Vector3.zero;
            OmegaLocal = Vector3.zero;
            m_steerAngle = 0f;
            SteerInput = 0f;
            BrakeLightOn = false;
            m_lastBrakePedal = 0f;
            m_brakeLightPedalOn = false;
            m_gear = 1;
            DriveDir = 1;
            m_shiftTimer = 0f;
            m_reverseTimer = 0f;
            m_forwardTimer = 0f;
            m_rpm = spec.IdleRpm;
            m_hasLastSpeeds = false;
            m_hasScan = false;
            m_groundNormal = Vector3.up;
            m_hasGroundPlane = false;
            m_hasPrevPlane = false;
            m_liftBudget = 0f;
            m_bodyOffset = 0f;
            BodyOffsetY = 0f;
            m_hasWaterSurface = false;
            m_waterSurfaceY = 0f;
            WaterImmersion = 0f;
            WaterSubmergedFraction = 0f;
            EngineStalled = false;
            for (int i = 0; i < 4; i++)
            {
                m_wheelComp[i] = 0f; m_visComp[i] = 0f; m_wheelSpin[i] = 0f;
                m_wheelGrounded[i] = false; m_wheelSlip[i] = 0f;
                m_wheelOmega[i] = 0f; m_wheelKappa[i] = 0f;
            }
            SyncVisual();
        }

        private void InitWheelLayout()
        {
            m_frontCount = 2;
            m_rearCount = 2;
            m_isTwoWheeler = false;
            for (int i = 0; i < 4; i++) m_axleMate[i] = -1;
            if (Spec == null) return;
            int wc = WheelCount;
            m_frontCount = 0;
            m_rearCount = 0;
            for (int i = 0; i < wc; i++)
            {
                if (Spec.IsFront[i]) m_frontCount++;
                else m_rearCount++;
            }
            if (m_frontCount < 1) m_frontCount = 1;
            if (m_rearCount < 1) m_rearCount = 1;
            // Pair wheels that share an axle (used by the anti-roll bar). Two-wheelers have one
            // wheel per axle and therefore no anti-roll bar; trikes only pair their two-wheel axle.
            for (int i = 0; i < wc; i++)
            {
                for (int j = i + 1; j < wc; j++)
                {
                    if (Spec.IsFront[i] == Spec.IsFront[j])
                    {
                        m_axleMate[i] = j;
                        m_axleMate[j] = i;
                        break;
                    }
                }
            }
            m_isTwoWheeler = wc == 2;
        }

        /// <summary>Live CG-height multiplier for heavy trucks / tall vans (stock = 1.0).</summary>
        private float HeavyCgScale
        {
            get
            {
                float percent = Settings != null ? Settings.HeavyCgHeightPercent : 100f;
                if (float.IsNaN(percent) || float.IsInfinity(percent)) percent = 100f;
                return Mathf.Clamp(percent, 80f, 120f) / 100f;
            }
        }

        /// <summary>Live lateral-cap fraction of the static rollover threshold. Trucks / tall vans
        /// default to 80%; buses use their own default 85% so the assist intervenes slightly less.</summary>
        private float HeavyLatCapScale
        {
            get
            {
                bool bus = Spec != null && Spec.Class == VehicleClass.Bus;
                float stockPercent = bus ? 85f : 80f;
                float percent = Settings != null
                    ? (bus ? Settings.BusLateralCapPercent : Settings.HeavyLateralCapPercent)
                    : stockPercent;
                if (float.IsNaN(percent) || float.IsInfinity(percent)) percent = stockPercent;
                return Mathf.Clamp(percent, 50f, 90f) / 100f;
            }
        }

        private Vector3 ComputeComLocal()
        {
            Vector3 c = Spec.ComLocal;
            if (Spec.WheelCount == 4 && Spec.UsesHeavyRollStability)
                c.y = Spec.BoundsMin.y + Spec.Height * Spec.ComFrac * HeavyCgScale;
            return c;
        }

        private void RefreshComLocal()
        {
            if (Spec == null) return;
            Vector3 target = ComputeComLocal();
            if ((target - m_comLocal).sqrMagnitude > 1e-10f)
            {
                // Keep the visible body/root pose fixed while the effective center of mass moves.
                ComPosition += Rot(Rotation, target - m_comLocal);
                m_comLocal = target;
            }
        }

        public void SetRootPose(Vector3 rootPosition, Quaternion rotation)
        {
            Rotation = rotation;
            m_comLocal = ComputeComLocal();
            ComPosition = rootPosition + Rot(rotation, m_comLocal);
        }

        public void ResetOnGround(Vector3 rootPosition, Quaternion rotation)
        {
            SetRootPose(rootPosition, rotation);
            Velocity = Vector3.zero;
            OmegaLocal = Vector3.zero;
            m_steerAngle = 0f;
            SteerInput = 0f;
            BrakeLightOn = false;
            m_lastBrakePedal = 0f;
            m_brakeLightPedalOn = false;
            m_gear = 1;
            DriveDir = 1;
            m_shiftTimer = 0f;
            m_reverseTimer = 0f;
            m_forwardTimer = 0f;
            m_rpm = Spec.IdleRpm;
            m_hasLastSpeeds = false;
            m_hasScan = false;
            ForwardSpeed = 0f;
            SpeedKmh = 0f;
            ForwardAccelSmoothed = 0f;
            LateralAccelSmoothed = 0f;
            m_hasPrevPlane = false;
            m_liftBudget = 0f;
            m_hasWaterSurface = false;
            m_waterSurfaceY = 0f;
            WaterImmersion = 0f;
            WaterSubmergedFraction = 0f;
            EngineStalled = false;
            for (int i = 0; i < 4; i++)
            {
                m_wheelComp[i] = 0f; m_visComp[i] = 0f; m_wheelSpin[i] = 0f;
                m_wheelGrounded[i] = false; m_wheelSlip[i] = 0f;
                m_wheelOmega[i] = 0f; m_wheelKappa[i] = 0f;
            }
            SyncVisual();
        }

        public float ProbeHeight
        {
            get { return Mathf.Clamp(Spec.BoundsMin.y + Spec.Height * 0.40f, 0.35f, 1.9f); }
        }

        /// <summary>
        /// Hull probe layout: three probes on each face (front, rear, right, left) at bumper height.
        /// Probes sit on the visual bounding box and are cast straight outward along the car's axes.
        /// </summary>
        public void GetProbeLocal(int index, out Vector3 localPos, out Vector3 localDir, out byte face)
        {
            float l = Spec.BoundsMin.x, r = Spec.BoundsMax.x;
            float b = Spec.BoundsMin.z, f = Spec.BoundsMax.z;
            float cx = Mathf.Clamp(Spec.BoundsCenter.x, l, r);
            float cz = Mathf.Clamp(Spec.BoundsCenter.z, b, f);
            float y = ProbeHeight;
            float inX = Mathf.Min(0.40f, (r - l) * 0.22f);
            float inZ = Mathf.Min(0.55f, (f - b) * 0.16f);
            switch (index)
            {
                case 0: localPos = new Vector3(l + inX, y, f); localDir = Vector3.forward; face = 0; break;
                case 1: localPos = new Vector3(cx, y, f); localDir = Vector3.forward; face = 0; break;
                case 2: localPos = new Vector3(r - inX, y, f); localDir = Vector3.forward; face = 0; break;
                case 3: localPos = new Vector3(r - inX, y, b); localDir = Vector3.back; face = 1; break;
                case 4: localPos = new Vector3(cx, y, b); localDir = Vector3.back; face = 1; break;
                case 5: localPos = new Vector3(l + inX, y, b); localDir = Vector3.back; face = 1; break;
                case 6: localPos = new Vector3(r, y, f - inZ); localDir = Vector3.right; face = 2; break;
                case 7: localPos = new Vector3(r, y, cz); localDir = Vector3.right; face = 2; break;
                case 8: localPos = new Vector3(r, y, b + inZ); localDir = Vector3.right; face = 2; break;
                case 9: localPos = new Vector3(l, y, b + inZ); localDir = Vector3.left; face = 3; break;
                case 10: localPos = new Vector3(l, y, cz); localDir = Vector3.left; face = 3; break;
                default: localPos = new Vector3(l, y, f - inZ); localDir = Vector3.left; face = 3; break;
            }
        }

        private static Vector3 FaceOutwardLocal(int face)
        {
            switch (face)
            {
                case 0: return Vector3.forward;
                case 1: return Vector3.back;
                case 2: return Vector3.right;
                default: return Vector3.left;
            }
        }

        public void GetWheelXZ(int index, out float x, out float z)
        {
            Vector3 p = Position + Rot(Rotation, Spec.WheelLocal[index]);
            x = p.x;
            z = p.z;
        }

        public void GetCenterXZ(out float x, out float z)
        {
            Vector3 p = Position;
            x = p.x;
            z = p.z;
        }

        public void BeginFrame(GroundInfo ground, ObstacleScan scan, float frameDt = 0.016f)
        {
            if (ground != null)
            {
                for (int i = 0; i < 4; i++)
                {
                    m_groundY[i] = ground.WheelY[i];
                    m_groundRoad[i] = ground.WheelOnRoad[i];
                }
                m_centerGroundY = ground.CenterY;
                m_centerOnRoad = ground.CenterOnRoad;

                Vector3 n = ground.Normal;
                if (float.IsNaN(n.x) || float.IsNaN(n.y) || float.IsNaN(n.z) || n.sqrMagnitude < 0.25f) n = Vector3.up;
                n.Normalize();

                if (ground.HasPlane &&
                    !float.IsNaN(ground.PlanePoint.x) && !float.IsNaN(ground.PlanePoint.y) && !float.IsNaN(ground.PlanePoint.z) &&
                    !float.IsNaN(ground.PlaneSlopeX) && !float.IsNaN(ground.PlaneSlopeZ))
                {
                    float sx = Mathf.Clamp(ground.PlaneSlopeX, -1.25f, 1.25f);
                    float sz = Mathf.Clamp(ground.PlaneSlopeZ, -1.25f, 1.25f);
                    float cx = ground.PlanePoint.x, cy = ground.PlanePoint.y, cz = ground.PlanePoint.z;
                    float dt = Mathf.Clamp(frameDt, 0.0005f, 0.05f);
                    if (m_hasPrevPlane && ground.CenterOnRoad)
                    {
                        float prevAt = m_prevPlanePoint.y
                            + m_prevPlaneSlopeX * (cx - m_prevPlanePoint.x)
                            + m_prevPlaneSlopeZ * (cz - m_prevPlanePoint.z);
                        float dY = cy - prevAt;
                        if (!float.IsNaN(dY) && Mathf.Abs(dY) < 2.5f)
                        {
                            // Constant slopes need no smoothing (prevAt already predicts the new
                            // centre height); only sampling steps and noise are absorbed here.
                            // Even at 130 km/h on a 15% ramp the residual after extrapolating the
                            // previous plane is < 0.1 m per frame, so anything larger is a seam
                            // between two sampled surfaces: bleed it in gently instead of letting
                            // the suspension take a step impulse (which bounced the car).
                            dY = Mathf.Clamp(dY, -0.15f, 0.15f);
                            float dSx = Mathf.Clamp(sx - m_prevPlaneSlopeX, -0.10f, 0.10f);
                            float dSz = Mathf.Clamp(sz - m_prevPlaneSlopeZ, -0.10f, 0.10f);
                            float aY = 1f - Mathf.Exp(-dt / 0.022f);
                            float aS = 1f - Mathf.Exp(-dt / 0.045f);
                            cy = prevAt + dY * aY;
                            sx = m_prevPlaneSlopeX + dSx * aS;
                            sz = m_prevPlaneSlopeZ + dSz * aS;
                        }
                    }
                    m_hasPrevPlane = true;
                    m_prevPlanePoint = new Vector3(cx, cy, cz);
                    m_prevPlaneSlopeX = sx;
                    m_prevPlaneSlopeZ = sz;

                    m_hasGroundPlane = true;
                    m_planePoint = m_prevPlanePoint;
                    // Must match GameBridge's terrain plane limit (~50 deg). A tighter clamp here
                    // (was 0.75 = 37 deg) made the physics plane shallower than the real bank, so
                    // the car floated above / sank into steep CS1 embankments.
                    m_planeSlopeX = sx;
                    m_planeSlopeZ = sz;
                    Vector3 pn = new Vector3(-m_planeSlopeX, 1f, -m_planeSlopeZ);
                    if (pn.sqrMagnitude < 0.01f) pn = Vector3.up;
                    pn.Normalize();
                    if (pn.y < 0.35f) pn = Vector3.up;
                    n = pn;
                }
                else
                {
                    m_hasGroundPlane = false;
                    m_hasPrevPlane = false;
                    m_planePoint = new Vector3(0f, m_centerGroundY, 0f);
                    m_planeSlopeX = 0f;
                    m_planeSlopeZ = 0f;
                }

                if (n.y < 0.25f) n = Vector3.up;
                m_groundNormal = n;
            }

            if (scan != null && scan.Enabled)
            {
                m_scan = scan;
                m_hasScan = true;
            }
            else
            {
                m_hasScan = false;
            }
        }

        private float GroundPlaneY(float x, float z)
        {
            if (!m_hasGroundPlane) return m_centerGroundY;
            return m_planePoint.y + m_planeSlopeX * (x - m_planePoint.x) + m_planeSlopeZ * (z - m_planePoint.z);
        }

        public void Step(float frameDt, DriveInput input)
        {
            if (Spec == null || Settings == null) return;
            RefreshComLocal();
            if (float.IsNaN(ComPosition.x) || float.IsNaN(ComPosition.y) || float.IsNaN(ComPosition.z) ||
                float.IsNaN(Rotation.x) || float.IsNaN(Rotation.y) || float.IsNaN(Rotation.z) || float.IsNaN(Rotation.w) ||
                float.IsNaN(Velocity.x) || float.IsNaN(Velocity.y) || float.IsNaN(Velocity.z))
            {
                CHLog.Warn("Physics state became NaN; resetting vehicle");
                Vector3 rf = Rot(Rotation, Vector3.forward);
                ResetOnGround(new Vector3(Position.x, m_centerGroundY + 0.05f, Position.z), YawQuat(Mathf.Atan2(rf.x, rf.z)));
                return;
            }

            frameDt = Mathf.Clamp(frameDt, 0.0005f, 0.05f);

            ThrottleInput = input != null ? input.Throttle : 0f;
            BrakeInput = input != null ? input.Brake : 0f;
            HandbrakeInput = input != null && input.Handbrake;
            float inSteer = input != null ? Mathf.Clamp(input.Steer, -1f, 1f) : 0f;
            SteerInput = inSteer;

            int steps = Mathf.Clamp(Mathf.CeilToInt(frameDt / 0.0045f), 1, 12);
            float h = frameDt / steps;
            bool panelHold = input != null && input.PanelHold;
            m_liftBudget = 0.45f;
            for (int i = 0; i < steps; i++)
            {
                SubStep(h, inSteer, ThrottleInput, BrakeInput, HandbrakeInput, panelHold);
            }

            // Post-step: obstacle resolution (horizontal only, never adds vertical velocity)
            if (m_hasScan) ResolveObstacles(m_scan, frameDt);

            // Frame-rate smoothed wheel travel for the visual rig (raw per-substep compression can
            // carry sub-millimetre road-sampling jitter; a short low-pass keeps the animation silky).
            float compSmooth = 1f - Mathf.Exp(-frameDt * 28f);
            int visualWheels = WheelCount;
            for (int w = 0; w < visualWheels; w++)
                m_visComp[w] = Mathf.Lerp(m_visComp[w], m_wheelComp[w], compSmooth);

            // Hard floor safety: never let the root sink far below the sampled ground plane
            float gNow = GroundPlaneY(Position.x, Position.z);
            if (Position.y < gNow - 1.2f)
            {
                Vector3 rp = new Vector3(Position.x, gNow + 0.05f, Position.z);
                SetRootPose(rp, Rotation);
                if (Velocity.y < 0f) Velocity.y = 0f;
                OmegaLocal *= 0.25f;
            }

            // Stats
            Vector3 fwdH = Rot(Rotation, Vector3.forward);
            fwdH.y = 0f;
            if (fwdH.sqrMagnitude < 0.001f) fwdH = Vector3.forward;
            fwdH.Normalize();
            Vector3 rightH = Vector3.Cross(Vector3.up, fwdH);
            ForwardSpeed = Vector3.Dot(Velocity, fwdH);
            float lateral = Vector3.Dot(Velocity, rightH);
            SpeedKmh = Mathf.Abs(ForwardSpeed) * 3.6f;
            Rpm = m_rpm;
            Gear = m_gear;
            SteerAngle = m_steerAngle;
            AvgCompression = m_bodyOffset;
            float yawRate = Vector3.Dot(OmegaWorld, Vector3.up);
            if (m_hasLastSpeeds && frameDt > 0.0001f)
            {
                float acc = (ForwardSpeed - m_lastForwardSpeed) / frameDt;
                ForwardAccelSmoothed = Mathf.Lerp(ForwardAccelSmoothed, Mathf.Clamp(acc, -20f, 20f), 0.25f);
                float latAcc = ForwardSpeed * yawRate;
                LateralAccelSmoothed = Mathf.Lerp(LateralAccelSmoothed, Mathf.Clamp(latAcc, -25f, 25f), 0.25f);
            }
            // Brake lamps are a control-state signal, never derived from deceleration: ABS, TCS,
            // ESC, collisions, slopes and engine braking must not switch them on. Only the
            // driver's service brake pedal lights them (with a small release hysteresis);
            // handbrake / panel auto-hold follow an optional, default-off setting.
            float brakeOnThreshold = m_brakeLightPedalOn ? 0.04f : 0.08f;
            m_brakeLightPedalOn = m_lastBrakePedal > brakeOnThreshold;
            bool activeBrake = m_brakeLightPedalOn
                || (Settings.HandbrakeBrakeLight && (HandbrakeInput || (panelHold && BrakeInput > 0.01f)));
            BrakeLightOn = activeBrake;
            m_lastForwardSpeed = ForwardSpeed;
            m_lastLateralSpeed = lateral;
            m_hasLastSpeeds = true;

            // Water surface cached once per ~0.1 s by RuntimeBehaviour; all forces below only use
            // the cached height and cheap float math inside each physics sub-step.
            if (m_hasWaterSurface) RefreshWaterState();
            SyncVisual();
        }

        public void SetWaterSurface(bool hasWater, float surfaceY)
        {
            m_hasWaterSurface = hasWater;
            m_waterSurfaceY = hasWater ? surfaceY : 0f;
            RefreshWaterState();
        }

        private void RefreshWaterState()
        {
            if (!m_hasWaterSurface || Spec == null)
            {
                WaterImmersion = 0f;
                WaterSubmergedFraction = 0f;
                EngineStalled = false;
                return;
            }
            float depth = m_waterSurfaceY - Position.y;
            if (depth <= 0f)
            {
                WaterImmersion = 0f;
                WaterSubmergedFraction = 0f;
                EngineStalled = false;
                return;
            }
            WaterImmersion = depth;
            float refH = Mathf.Clamp(Spec.Height, 0.9f, 1.8f);
            WaterSubmergedFraction = Mathf.Clamp01(depth / refH);
            float stallDepth = Mathf.Clamp(Spec.Height * 0.28f, 0.35f, 0.65f);
            EngineStalled = depth > stallDepth;
        }

        private static Quaternion Inv(Quaternion q)
        {
            float m = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
            if (m < 1e-8f) return Quaternion.identity;
            return new Quaternion(-q.x / m, -q.y / m, -q.z / m, q.w / m);
        }

        private void SyncVisual()
        {
            if (Root != null)
            {
                Root.position = Position;
                Root.rotation = Rotation;
            }
            if (VisualChild != null)
            {
                Vector3 lp = VisualChild.localPosition;
                lp.y = m_bodyOffset;
                VisualChild.localPosition = lp;
            }
            BodyOffsetY = m_bodyOffset;
        }

        private void SubStep(float h, float steerInput, float throttle, float brake, bool handbrake, bool panelHold = false)
        {
            float mass = Spec.Mass;
            float g = 9.81f;
            Vector3 up = Rot(Rotation, Vector3.up);
            Vector3 fwd = Rot(Rotation, Vector3.forward);
            Vector3 right = Rot(Rotation, Vector3.right);
            Vector3 com = ComPosition;

            Vector3 force = new Vector3(0f, -mass * g, 0f);
            Vector3 torque = Vector3.zero;
            float waterSub = 0f;
            bool waterStalled = false;
            float waterDrag = 0f;
            if (m_hasWaterSurface)
            {
                RefreshWaterState();
                waterSub = WaterSubmergedFraction;
                waterStalled = EngineStalled;
                if (WaterImmersion > 0f)
                {
                    float dragRef = Mathf.Clamp(Spec.Height * 0.5f, 0.55f, 0.95f);
                    waterDrag = Mathf.Clamp01(WaterImmersion / dragRef);
                }
            }

            Vector3 fwdH = fwd; fwdH.y = 0f;
            if (fwdH.sqrMagnitude < 0.001f) fwdH = Vector3.forward;
            fwdH.Normalize();
            Vector3 rightH = Vector3.Cross(Vector3.up, fwdH);

            float forwardSpeed = Vector3.Dot(Velocity, fwdH);
            float lateralSpeed = Vector3.Dot(Velocity, rightH);
            float speed = Velocity.magnitude;
            float v2 = speed * speed;

            float speedScale = TopSpeedScale;
            float maxSpeed = Mathf.Max(5f, Spec.BaseMaxSpeed * speedScale);
            float worldDisplacementScale = WorldSpeedScale;

            // ---------------- Steering ----------------
            float steerLockScale = Mathf.Clamp(Settings.SteeringMaxAngle / 35f, 0.3f, 2f);
            float maxSteerAngle = Spec.BaseMaxSteerRad * steerLockScale;
            float absFwd = Mathf.Abs(forwardSpeed);
            // Progressive speed-sensitive lock: nimble at city speeds, calm and composed on fast roads.
            // Single-track and three-wheel vehicles need a much stronger speed term than a wide,
            // low car: their lateral grip / rollover margin is far smaller, so letting 17 degrees
            // of lock remain at 60 km/h produced 4 g cornering demands, body roll and wheel lift.
            // These curves target roughly 0.5-0.8 g at the handlebar angle where the rider
            // leans or the trike body rolls, keeping steering natural at low speed and stable
            // at the top of each class's speed range.
            float speedTerm = 0.045f * absFwd + 0.0015f * absFwd * absFwd;
            if (m_isTwoWheeler)
                speedTerm = 0.30f * absFwd + 0.050f * absFwd * absFwd;
            else if (Spec.WheelCount == 3)
                speedTerm = 0.25f * absFwd + 0.045f * absFwd * absFwd;
            float speedAtt = 1f + Settings.SteeringSpeedFactor * speedTerm;
            float steerLimit = maxSteerAngle / Mathf.Max(0.35f, speedAtt);
            float steerTarget = steerInput * steerLimit * Settings.SteeringSensitivity;
            float hardMax = maxSteerAngle * 1.05f;
            steerTarget = Mathf.Clamp(steerTarget, -hardMax, hardMax);
            float maxLatAccel = Spec.MaxLatAccel;
            if (maxLatAccel > 0.1f && Spec.WheelCount == 4
                && Spec.UsesHeavyRollStability)
            {
                // Live heavy-vehicle tuning: Spec.MaxLatAccel is the full static rollover threshold;
                // apply the class-specific percentage cap (truck/van 80%, bus 85%) and adjust for
                // the live CG-height slider.
                maxLatAccel = maxLatAccel * HeavyLatCapScale / HeavyCgScale;
            }
            if (maxLatAccel > 0.1f && absFwd > 0.5f)
            {
                // Non-leaning trikes and heavy trucks: cap steady-state curvature so full lock at
                // speed cannot ask for more lateral acceleration than the rollover margin supports.
                float latCap = Mathf.Atan(maxLatAccel * Mathf.Max(0.4f, Spec.WheelBase) / (absFwd * absFwd));
                latCap = Mathf.Min(latCap, hardMax);
                steerTarget = Mathf.Clamp(steerTarget, -latCap, latCap);
            }
            float steerRate = Mathf.Lerp(5.6f, 1.9f, Mathf.Clamp01(absFwd / 32f));
            m_steerAngle = Mathf.MoveTowards(m_steerAngle, steerTarget, steerRate * h);

            // ---------------- Drivetrain ----------------
            float drivePedal, brakePedal;
            if (panelHold)
            {
                // Modal panel hold: never feed a drive pedal (a held service brake must not
                // trigger the stationary auto-reverse switch or flare launch RPM). Whether
                // the panel actually brakes and whether it also pulls the handbrake come
                // from the caller's hold input, so coasting is possible when braking is off.
                throttle = 0f;
                brake = 0f;
                drivePedal = 0f;
                brakePedal = Mathf.Clamp01(BrakeInput);
            }
            else
            {
                if (DriveDir > 0) { drivePedal = throttle; brakePedal = brake; }
                else { drivePedal = brake; brakePedal = throttle; }

                // Auto reverse / drive direction switching
                if (DriveDir > 0)
                {
                    m_forwardTimer = 0f;
                    if (brake > 0.35f && throttle < 0.08f && forwardSpeed < 0.75f)
                    {
                        m_reverseTimer += h;
                        if (m_reverseTimer > 0.30f)
                        {
                            DriveDir = -1;
                            m_gear = 1;
                            m_shiftTimer = 0f;
                            m_reverseTimer = 0f;
                            drivePedal = brake;
                            brakePedal = throttle;
                        }
                    }
                    else m_reverseTimer = 0f;
                }
                else
                {
                    m_reverseTimer = 0f;
                    if (throttle > 0.35f && brake < 0.08f && forwardSpeed > -0.75f)
                    {
                        m_forwardTimer += h;
                        if (m_forwardTimer > 0.30f)
                        {
                            DriveDir = 1;
                            m_gear = 1;
                            m_shiftTimer = 0f;
                            m_forwardTimer = 0f;
                            drivePedal = throttle;
                            brakePedal = brake;
                        }
                    }
                    else m_forwardTimer = 0f;
                }
            }

            // Brake overrides throttle while both pressed
            if (brakePedal > 0.15f) drivePedal = 0f;
            // Deep water drowns the engine: no drive torque until the car is back on dry ground.
            if (waterStalled) drivePedal = 0f;
            // Panel auto-hold is not a driver pedal press: keep it out of the pedal-based brake
            // lamp signal; it lights the lamps only when the optional handbrake switch is on.
            m_lastBrakePedal = panelHold ? 0f : brakePedal;

            // Top speed scale is a real re-gearing: taller final drive (so redline lands at
            // BaseMaxSpeed * SpeedScale), torque multiplied by the same factor so wheel force and
            // low-speed acceleration are unchanged, and aero loads scaled by 1/scale^2 so the
            // scaled top speed is physically reachable instead of just moving a soft cap.
            float effFinalDrive = Spec.FinalDrive / speedScale;
            float aeroScale = 1f / (speedScale * speedScale);
            float radiusAvg = Mathf.Max(0.1f, Spec.AvgRadius);

            // Driven-wheel speed drives gearbox / clutch RPM. Shift scheduling still follows
            // vehicle speed so wheelspin cannot cause a bogging upshift cascade.
            float drivenOmegaSum = 0f, drivenShareSum = 0f;
            int wc = WheelCount;
            for (int i = 0; i < wc; i++)
            {
                float share = Spec.IsFront[i] ? Spec.DriveBiasFront / m_frontCount : (1f - Spec.DriveBiasFront) / m_rearCount;
                if (share <= 0.001f) continue;
                drivenOmegaSum += m_wheelOmega[i] * share;
                drivenShareSum += share;
            }
            float drivenOmega = drivenShareSum > 0.001f ? drivenOmegaSum / drivenShareSum : forwardSpeed / radiusAvg;
            float drivenWheelRpm = Mathf.Abs(drivenOmega) / (2f * Mathf.PI) * 60f;

            float wheelRpm = absFwd / (2f * Mathf.PI * radiusAvg) * 60f;
            int gearCount = Spec.GearRatios.Length;
            float ratio;
            if (DriveDir > 0)
            {
                if (m_gear < 1) m_gear = 1;
                if (m_gear > gearCount) m_gear = gearCount;
                if (m_shiftTimer > 0f) m_shiftTimer -= h;
                float rpmNow = Mathf.Max(Spec.IdleRpm, wheelRpm * Spec.GearRatios[m_gear - 1] * effFinalDrive);
                if (m_shiftTimer <= 0f)
                {
                    if (rpmNow > Spec.ShiftUpRpm && m_gear < gearCount && drivePedal > 0.15f)
                    {
                        m_gear++;
                        m_shiftTimer = 0.16f;
                    }
                    else if (rpmNow < Spec.ShiftDownRpm && m_gear > 1)
                    {
                        m_gear--;
                        m_shiftTimer = 0.10f;
                    }
                    else if (drivePedal > 0.85f && rpmNow < Spec.PeakTorqueRpm * 0.60f && m_gear > 1)
                    {
                        m_gear--;
                        m_shiftTimer = 0.12f;
                    }
                }
                ratio = Spec.GearRatios[m_gear - 1];
                m_rpm = Mathf.Max(Spec.IdleRpm, drivenWheelRpm * ratio * effFinalDrive);
            }
            else
            {
                ratio = Spec.ReverseRatio;
                m_rpm = Mathf.Max(Spec.IdleRpm, drivenWheelRpm * ratio * effFinalDrive);
            }

            // Clutch-slip launch RPM for feel / torque curve
            float launch = Mathf.Clamp01(1f - absFwd / 6f);
            if (drivePedal > 0.05f && ((DriveDir > 0 && m_gear == 1) || DriveDir < 0))
            {
                float slipRpm = Spec.IdleRpm + drivePedal * (Spec.PeakTorqueRpm - Spec.IdleRpm) * 0.45f * launch;
                if (slipRpm > m_rpm) m_rpm = slipRpm;
            }
            m_rpm = Mathf.Min(m_rpm, Spec.RedlineRpm * 1.02f);

            float t = Mathf.InverseLerp(Spec.IdleRpm, Spec.RedlineRpm, m_rpm);
            float torqueFactor = 0.72f + 0.28f * Mathf.Sin(Mathf.PI * Mathf.Clamp01(t * 0.82f + 0.09f));
            if (m_shiftTimer > 0f) torqueFactor *= 0.22f;

            // Acceleration scale multiplies engine torque (0.3x .. 3.0x). Speed scale multiplies
            // torque too, cancelling the taller final drive, so the two sliders stay independent.
            // Per-class power sliders are relative to the stock classPowerScale (Truck/Bus).
            float classPowerMul = 1f;
            if (Spec.Class == VehicleClass.Truck) classPowerMul = Settings.TruckPowerPercent / 100f;
            else if (Spec.Class == VehicleClass.Bus) classPowerMul = Settings.BusPowerPercent / 100f;
            if (float.IsNaN(classPowerMul) || float.IsInfinity(classPowerMul) || classPowerMul <= 0f) classPowerMul = 1f;
            float engineTorque = Spec.PeakTorque * speedScale * torqueFactor * Mathf.Clamp01(drivePedal)
                * Settings.AccelerationScale * classPowerMul;
            float axleDriveTorque = engineTorque * ratio * effFinalDrive * 0.90f * DriveDir;
            float speedLimit = DriveDir > 0 ? maxSpeed : maxSpeed * Spec.ReverseSpeedFactor;
            if (forwardSpeed * DriveDir > speedLimit) axleDriveTorque = 0f;
            if (absFwd > speedLimit + 0.5f && drivePedal > 0.01f) axleDriveTorque = 0f;

            // ---------------- Aerodynamics ----------------
            float downforceN = Settings.Downforce * Spec.DownforceCoeff * aeroScale * v2;
            force += -up * downforceN;
            float extraDownPerWheel = downforceN / wc;

            if (speed > 1e-5f)
            {
                float dragF = Spec.DragCoeff * aeroScale * v2;
                float rollF = Spec.RollingCoeff * mass * g * (m_centerOnRoad ? 1f : 2.2f);
                // Rolling resistance is constant while rolling, but fade it out smoothly near rest:
                // a hard cutoff at a fixed speed left the car creeping forever at ~0.05 m/s when
                // coasting. Below the transition speed it acts as viscous drag instead, so the force
                // goes to zero at rest and can never overshoot or push the car backwards.
                float rollK = rollF / Mathf.Max(speed, 0.25f);
                force += -Velocity * (dragF / speed + rollK);
            }

            // ---------------- Simplified water physics ----------------
            // Weak buoyancy (0.22 g at full immersion) + exponential drag = a slow sink that
            // settles on the lakebed without behaving like a boat or driving freely underwater.
            if (waterSub > 0.001f)
            {
                float buoyancy = waterSub * WaterBuoyancyFactor * mass * g;
                force.y += buoyancy;
                // Small righting torque so a slowly sinking car does not stay upside down forever.
                Vector3 upCurWater = Rot(Rotation, Vector3.up);
                torque += Vector3.Cross(upCurWater, Vector3.up) * (buoyancy * 0.18f);
            }

            // ---------------- Suspension geometry (coherent ground plane) ----------------
            float springK = Spec.SpringK * Settings.SuspensionStiffness;
            float springC = Spec.SpringC * Settings.SuspensionDamping;
            float travel = Mathf.Max(0.05f, Spec.Travel);
            // Per-wheel force ceiling. Four-wheelers keep the historical 0.80 mg cap; lighter
            // multi-wheel layouts need a slightly larger cap because there are fewer contact springs.
            float maxSpringF = mass * g * (wc == 4 ? 0.80f : (wc == 3 ? 1.00f : 1.15f));
            bool stiffRoll = Spec.UsesHeavyRollStability;
            float arbK = springK * (stiffRoll ? Settings.HeavyAntiRollStiffness : 0.45f);
            float muSurface = m_centerOnRoad ? 1.0f : 0.78f;
            Vector3 n = m_groundNormal;
            if (n.y < 0.35f) n = Vector3.up;
            float nYsafe = Mathf.Max(0.35f, n.y);

            Vector3[] anchors = m_tmpAnchors;
            float[] gyArr = m_tmpGy;
            float[] comps = m_tmpComp;

            // Evaluate compression at the wheel's actual substep position (ground plane, not stale XZ).
            // If a wheel bottoms out, lift the body by a bounded share of the excess (position
            // constraint, zero bounce energy). The per-frame lift budget (0.30 m) guarantees a
            // bad sample can never turn into a multi-metre upward teleport.
            for (int pass = 0; pass < 2; pass++)
            {
                com = ComPosition;
                float hardOver = 0f;
                for (int i = 0; i < wc; i++)
                {
                    Vector3 anchorLocal = new Vector3(Spec.WheelLocal[i].x, Spec.AnchorHeight, Spec.WheelLocal[i].z);
                    // Keep the suspension arm relative to the centre of mass (small local
                    // numbers). Building it from world Position and subtracting ComPosition
                    // quantises the left/right arms differently at large world coordinates
                    // and injects a spurious yaw torque, which becomes a pull under lockup.
                    Vector3 anchorRel = Rot(Rotation, anchorLocal - m_comLocal);
                    anchors[i] = anchorRel;
                    Vector3 aw = com + anchorRel;
                    float gy = GroundPlaneY(aw.x, aw.z);
                    gyArr[i] = gy;
                    // Distance from anchor to the plane along the plane normal
                    float heightAlongN = ((com.y - gy) + anchorRel.y) * n.y;
                    float springLen = heightAlongN - Spec.WheelRadius[i];
                    float comp = travel - springLen;
                    comps[i] = comp;
                    float over = comp - travel;
                    if (over > 0f) hardOver = Mathf.Max(hardOver, over);
                }
                if (hardOver <= 0.003f || pass == 1 || m_liftBudget <= 0.0005f) break;
                float lift = Mathf.Min(hardOver, 0.08f);
                lift = Mathf.Min(lift, m_liftBudget);
                m_liftBudget -= lift;
                ComPosition += Vector3.up * (lift / nYsafe);
                float vDown = Vector3.Dot(Velocity, n);
                if (vDown < 0f)
                {
                    Velocity -= n * (vDown * 0.85f);
                    OmegaLocal.x *= 0.86f;
                    OmegaLocal.z *= 0.86f;
                }
            }
            com = ComPosition;

            int grounded = 0;
            float compSum = 0f;
            int compCount = 0;
            bool wheelLocked = false;

            // Tire-effect telemetry is refreshed by each sub-step; the last sub-step of the frame
            // therefore leaves the current grounded/slip state for the renderer.
            for (int i = 0; i < 4; i++) { m_wheelGrounded[i] = false; m_wheelSlip[i] = 0f; }

            for (int i = 0; i < wc; i++)
            {
                bool front = Spec.IsFront[i];
                float radius = Mathf.Max(0.12f, Spec.WheelRadius[i]);
                // Visual wheel angle follows the real wheel angular velocity (wheelspin / lockup included).
                {
                    float ang = m_wheelSpin[i] + m_wheelOmega[i] * (h * worldDisplacementScale);
                    if (ang > 6283.185f || ang < -6283.185f) ang = ang % 6.2831853f;
                    m_wheelSpin[i] = ang;
                }
                Vector3 anchorRel = anchors[i];
                float comp = comps[i];
                m_wheelComp[i] = Mathf.Clamp(comp, -0.1f, travel);

                if (comp <= 0f)
                {
                    // Airborne: let the wheel settle toward road speed instead of spinning up
                    // unbounded on the throttle and producing a huge slip spike on landing.
                    float airK = h / (h + 0.10f);
                    m_wheelOmega[i] += (forwardSpeed / radius - m_wheelOmega[i]) * airK;
                    m_wheelKappa[i] += (0f - m_wheelKappa[i]) * airK;
                    continue;
                }

                m_wheelGrounded[i] = true;
                compSum += Mathf.Min(comp, travel);
                compCount++;

                // Spring-damper force along the contact normal
                Vector3 anchorVel = Velocity + Vector3.Cross(OmegaWorld, anchorRel);
                float compRate = -Vector3.Dot(anchorVel, n);
                compRate = Mathf.Clamp(compRate, -6f, 6f);

                // Anti-roll bar: only across a real wheel pair sharing an axle. Two-wheelers have no
                // pair (mate = -1); a trike pairs just its two-wheel axle (e.g. the twin rear tyres).
                float arb = 0f;
                int mate = m_axleMate[i];
                if (mate >= 0 && mate < wc && comps[mate] > 0f)
                    arb = arbK * (comps[i] - comps[mate]);

                float cUse = Mathf.Min(comp, travel);
                float Fspring = springK * cUse + springC * compRate + arb;
                if (comp > travel)
                {
                    // Remainder of the bump-stop travel: position correction normally absorbs it,
                    // the spring only sees the capped soft force so a hard hit cannot launch the car.
                    Fspring += (comp - travel) * springK * 0.20f;
                }
                if (Fspring < 0f) Fspring = 0f;
                if (Fspring > maxSpringF) Fspring = maxSpringF;

                float springLen = travel - cUse;
                Vector3 contactRel = anchorRel - n * (springLen + radius);

                Vector3 Fs = n * Fspring;
                force += Fs;
                torque += Vector3.Cross(contactRel, Fs);
                grounded++;

                float Fz = Fspring + extraDownPerWheel;
                if (Fz <= 1f)
                {
                    float airK = h / (h + 0.10f);
                    m_wheelOmega[i] += (forwardSpeed / radius - m_wheelOmega[i]) * airK;
                    m_wheelKappa[i] += (0f - m_wheelKappa[i]) * airK;
                    continue;
                }

                // Tire local frame on the ground plane
                Vector3 fp = fwd, rp = right;
                if (n.y > 0.3f)
                {
                    Vector3 projF = Vector3.ProjectOnPlane(fwd, n);
                    if (projF.sqrMagnitude > 0.01f)
                    {
                        fp = projF.normalized;
                        rp = Vector3.Cross(n, fp);
                        if (rp.sqrMagnitude > 0.001f) rp.Normalize(); else rp = right;
                    }
                }

                float steerAng = front ? m_steerAngle : 0f;
                float cs = Mathf.Cos(steerAng), sn = Mathf.Sin(steerAng);
                Vector3 wheelFwd = fp * cs + rp * sn;
                Vector3 wheelRight = rp * cs - fp * sn;

                Vector3 vPoint = Velocity + Vector3.Cross(OmegaWorld, contactRel);
                float vLong = Vector3.Dot(vPoint, wheelFwd);
                float vLat = Vector3.Dot(vPoint, wheelRight);

                float mu = muSurface * Settings.Grip * (front ? Spec.GripFront : Spec.GripRear);
                float peak = front ? Spec.SlipPeakFront : Spec.SlipPeakRear;

                // ---- Tire-effect intensity: lateral slide (drifting) or locked rear wheels under handbrake ----
                // Straight-line braking and standing burnouts intentionally do not trigger marks/smoke.
                // Realistic gates: visible rubber marks need a proper drift angle at speed, or a
                // handbrake-locked rear axle while the car is still moving at a meaningful speed.
                float alpha = Mathf.Atan2(vLat, Mathf.Abs(vLong) + 0.6f);
                float slideK = 0f;
                float absLat = Mathf.Abs(vLat);
                float absAng = Mathf.Abs(alpha);
                if (speed > 5.5f && absLat > 1.9f && absAng > 0.21f)
                {
                    float latK = Mathf.Clamp01((absLat - 1.9f) / 3.4f);
                    float angK = Mathf.Clamp01((absAng - 0.21f) / 0.28f);
                    slideK = latK * (0.55f + 0.45f * angK);
                }
                float lockK = 0f;
                if (handbrake && !front)
                    lockK = Mathf.Clamp01((speed - 3.0f) / 5.0f);
                m_wheelSlip[i] = Mathf.Clamp01(Mathf.Max(slideK, lockK));

                float FzCap = mu * Fz;
                float kappaPeak = KappaPeak;
                float vRef = Mathf.Max(Mathf.Abs(vLong), 2.0f);
                float omega = m_wheelOmega[i];
                float kappa = m_wheelKappa[i];

                // Combined-slip tire force at the current relaxed slip state. dfxdk is the
                // longitudinal stiffness on the rising side of the curve, used to integrate the
                // wheel speed implicitly so stiff low-speed tire forces cannot oscillate.
                float fx0, fy0, dfxdk;
                TireSlipForces(kappa, alpha, kappaPeak, peak, FzCap, out fx0, out fy0, out dfxdk);

                // ---- Wheel torques ----
                // Axle bias is shared evenly across the wheels actually on that axle: a trike's
                // single steering wheel receives the whole front share, not half of it.
                float driveShare = front ? Spec.DriveBiasFront / m_frontCount : (1f - Spec.DriveBiasFront) / m_rearCount;
                float wheelDriveTorque = axleDriveTorque * driveShare;

                // Traction control: trim drive torque when a driven wheel spins faster than the road.
                if (Settings.TcStrength > 0.01f && driveShare > 0.001f && drivePedal > 0.05f && wheelDriveTorque != 0f)
                {
                    float driveDirSign = wheelDriveTorque >= 0f ? 1f : -1f;
                    float driveSlip = Mathf.Max(0f, kappa * driveDirSign);
                    float over = Mathf.Clamp01((driveSlip - 0.55f * kappaPeak) / (0.85f * kappaPeak));
                    if (over > 0f)
                        wheelDriveTorque *= Mathf.Clamp01(1f - 3.0f * Settings.TcStrength * over);
                }

                // Service brake torque. Grip is no longer baked in here: the tire model itself
                // limits how much brake torque the road can accept, which is what allows lockup.
                float brakeShare = front ? Spec.BrakeBiasFront / m_frontCount : (1f - Spec.BrakeBiasFront) / m_rearCount;
                float serviceBrakeTorque = brakePedal * Spec.BaseBrakeDecel * mass * brakeShare * radius;
                if (Settings.AbsStrength > 0.01f && brakePedal > 0.02f && Mathf.Abs(vLong) > 1.0f)
                {
                    float travelSign = vLong >= 0f ? 1f : -1f;
                    float brakeSlip = Mathf.Max(0f, -kappa * travelSign);
                    float cut = Mathf.Clamp01((brakeSlip - 0.45f * kappaPeak) / (0.85f * kappaPeak));
                    if (cut > 0f)
                        serviceBrakeTorque *= Mathf.Max(0.04f, 1f - 0.94f * Settings.AbsStrength * cut);
                }
                float engineBrakeTorque = 0f;
                if (drivePedal < 0.05f && absFwd > 0.3f && driveShare > 0.001f)
                    engineBrakeTorque = 0.35f * mass * driveShare * 2f * radius; // same coast drag as before
                // Handbrake: strong enough per rear wheel to hold a locked wheel against peak grip
            // (a weaker torque let the tire torque break lockup and chatter around the threshold).
            float hbTorque = (handbrake && !front) ? Spec.BaseBrakeDecel * mass * 0.75f * radius : 0f;
                float brakeTorque = serviceBrakeTorque + engineBrakeTorque + hbTorque;

                // ---- Wheel rotational dynamics ----
                // Semi-implicit 2-state step (wheel omega + relaxed slip). Solving the tire
                // stiffness inside the matrix keeps the stiff low-speed/lockup contact stable at
                // the existing 4.5 ms sub-step without extra CPU.
                float wheelMass = Mathf.Clamp(mass * 0.022f, 20f, 90f);
                float wheelInertia = Mathf.Clamp(0.55f * wheelMass * radius * radius, 0.9f, 16f);
                float relaxTau = Mathf.Clamp(0.30f / Mathf.Max(Mathf.Abs(vLong), 3.0f), 0.014f, 0.08f);
                float relaxK = h / (h + relaxTau);
                float K = Mathf.Max(0f, dfxdk);
                float C = K * relaxK * radius / vRef;
                float denom = 1f + h * radius * C / wheelInertia;
                float rhs = omega + (h / wheelInertia) * (wheelDriveTorque - radius * fx0
                             + radius * K * relaxK * (vLong / vRef + kappa));
                float omegaTrial = rhs / denom;

                float omegaFinal = omegaTrial;
                if (brakeTorque > 0.0001f)
                {
                    float brakeImpulse = brakeTorque / wheelInertia * h;
                    if (Mathf.Abs(omega) < 1e-4f)
                    {
                        if (Mathf.Abs(omegaTrial) <= brakeImpulse) omegaFinal = 0f;
                        else omegaFinal = Mathf.Sign(omegaTrial) * (Mathf.Abs(omegaTrial) - brakeImpulse);
                    }
                    else if (Mathf.Abs(omegaTrial) <= brakeImpulse)
                    {
                        omegaFinal = 0f;
                    }
                    else
                    {
                        float dir = Mathf.Sign(omega);
                        omegaFinal = omegaTrial - dir * brakeImpulse;
                        if (omegaFinal * dir < 0f) omegaFinal = 0f;
                    }
                }

                float kappaNew = (1f - relaxK) * kappa
                                 + relaxK * Mathf.Clamp((radius * omegaFinal - vLong) / vRef, -3f, 3f);
                float fxNew, fyNew, derivNew;
                TireSlipForces(kappaNew, alpha, kappaPeak, peak, FzCap, out fxNew, out fyNew, out derivNew);

                // Low-speed lateral damping (blend in when almost stopped)
                if (absFwd < 1.5f)
                {
                    float lowBlend = 1f - Mathf.Clamp01(absFwd / 1.5f);
                    float dampLat = Mathf.Clamp(-vLat * Fz * 0.30f, -FzCap, FzCap);
                    fyNew = Mathf.Lerp(fyNew, dampLat, lowBlend * 0.7f);
                }

                // Combined friction circle: the tire force vector never exceeds mu * Fz.
                float frictionRoom = Mathf.Sqrt(Mathf.Max(0f, FzCap * FzCap - fyNew * fyNew));
                if (fxNew > frictionRoom) fxNew = frictionRoom;
                else if (fxNew < -frictionRoom) fxNew = -frictionRoom;

                // Static hold: with the brake or handbrake held at walking pace, a locked wheel
                // must not keep pushing the car with stale slip (that used to creep it backwards).
                // Replace the slip curve with symmetric viscous hold clamped by tire grip.
                bool frictionBrake = serviceBrakeTorque > 0.001f || hbTorque > 0.001f;
                if (frictionBrake && Mathf.Abs(vLong) < 0.5f && Mathf.Abs(omegaFinal) < 0.8f)
                {
                    omegaFinal = 0f;
                    kappaNew = 0f;
                    fxNew = Mathf.Clamp(-vLong * mass * 25f, -frictionRoom, frictionRoom);
                }

                m_wheelOmega[i] = Mathf.Clamp(omegaFinal, -400f, 400f);
                m_wheelKappa[i] = kappaNew;
                if (Mathf.Abs(kappaNew) > 0.75f && Mathf.Abs(omegaFinal) < 1.0f && speed > 2.5f)
                    wheelLocked = true;

                Vector3 Ft = wheelFwd * fxNew + wheelRight * fyNew;
                force += Ft;
                torque += Vector3.Cross(contactRel, Ft);
            }

            GroundedCount = grounded;
            OnRoad = m_centerOnRoad;
            if (compCount > 0)
            {
                float target = Mathf.Clamp(compSum / compCount, 0f, travel);
                m_bodyOffset = Mathf.Lerp(m_bodyOffset, target, 1f - Mathf.Exp(-h * 32f));
            }
            else
            {
                m_bodyOffset = Mathf.Lerp(m_bodyOffset, 0f, 1f - Mathf.Exp(-h * 14f));
            }

            // ---------------- ESC (yaw stabilization) ----------------
            if (grounded >= 2 && Mathf.Abs(forwardSpeed) > 3f && Settings.EscStrength > 0.001f)
            {
                float yawRate = Vector3.Dot(OmegaWorld, Vector3.up);
                float rDes = forwardSpeed * Mathf.Tan(m_steerAngle) / Mathf.Max(0.5f, Spec.WheelBase);
                float maxLat = 9.81f * Settings.Grip * (m_centerOnRoad ? 0.95f : 0.72f);
                float maxYaw = maxLat / Mathf.Max(3f, Mathf.Abs(forwardSpeed));
                rDes = Mathf.Clamp(rDes, -Mathf.Min(2.0f, maxYaw), Mathf.Min(2.0f, maxYaw));
                float err = yawRate - rDes;
                float escGain = Settings.EscStrength * 4.5f;
                torque += -Vector3.up * (err * Spec.InertiaY * escGain);
            }

            // Two-/three-wheelers have a single steering axle and very little yaw inertia.
// Under braking the rear tyre unloads (and under handbrake it locks), leaving the
// front tyre to dominate lateral grip; straight-line yaw then becomes unstable and
// a tiny road crown or lockup perturbation grows into a one-sided spin. A real rider
// damps this with tiny handlebar corrections. Apply extra yaw damping only while
// braking or a wheel is locked and the rider is not steering, so deliberate
// handbrake turns stay responsive.
if (Spec.IsRiderVehicle && (wheelLocked || brakePedal > 0.05f) && grounded >= 1
    && Mathf.Abs(forwardSpeed) > 2.5f
    && Mathf.Abs(steerInput) < 0.05f && Mathf.Abs(m_steerAngle) < 0.05f
    && Settings.EscStrength > 0.001f)
{
    float yawRate = Vector3.Dot(OmegaWorld, Vector3.up);
    torque += -Vector3.up * (yawRate * Spec.InertiaY * Settings.EscStrength * 60f);
}

            // ---------------- Integrate ----------------
            Velocity += force * (Spec.InvMass * h);
            if (waterDrag > 0.001f)
            {
                float hDrag = Mathf.Exp(-WaterHorizontalDrag * waterDrag * h);
                float vDrag = Mathf.Exp(-WaterVerticalDrag * waterDrag * h);
                Velocity.x *= hDrag;
                Velocity.z *= hDrag;
                Velocity.y *= vDrag;
            }

            // Clamp horizontal speed to a sane ceiling
            float hardSpeedCap = maxSpeed * 1.05f + 3f;
            float hSpeed = Mathf.Sqrt(Velocity.x * Velocity.x + Velocity.z * Velocity.z);
            if (hSpeed > hardSpeedCap)
            {
                float k = hardSpeedCap / hSpeed;
                Velocity.x *= k;
                Velocity.z *= k;
            }

            Vector3 torqueLocal = Rot(Inv(Rotation), torque);
            Vector3 angAcc = new Vector3(
                torqueLocal.x * Spec.InvInertiaX,
                torqueLocal.y * Spec.InvInertiaY,
                torqueLocal.z * Spec.InvInertiaZ);
            OmegaLocal += angAcc * h;
            // Body damping: pitch/roll settle quickly when the wheels are loaded; yaw stays free enough to steer.
            float rpDamp = grounded > 0 ? 1.35f : 0.2f;
            float rollDamp = grounded > 0 ? (stiffRoll ? Settings.HeavyRollDamping : 1.35f) : 0.2f;
            OmegaLocal.x *= Mathf.Clamp01(1f - rpDamp * h);
            OmegaLocal.z *= Mathf.Clamp01(1f - rollDamp * h);
            OmegaLocal.y *= Mathf.Clamp01(1f - 0.35f * h);
            if (waterDrag > 0.001f)
                OmegaLocal *= Mathf.Exp(-WaterAngularDrag * waterDrag * h);
            float om = OmegaLocal.magnitude;
            if (om > 12f) OmegaLocal *= 12f / om;

            // ---------------- Two-wheeler balance / cornering lean ----------------
            // A single-track vehicle has no roll stiffness of its own and would fall as soon as
            // the first sub-step integrates. Keep the rider's balance as an explicit lean law:
            // for a given forward speed and handlebar angle the steady-state lean is
            // atan(v^2 * tan(delta) / (g * wheelbase)), applied relative to the sampled road
            // plane so slopes still align naturally. The PD rate tracks that target smoothly;
            // at standstill the target is upright and steering alone does not tip the bike over.
            if (m_isTwoWheeler && grounded > 0 && Spec.MaxLeanRad > 0.001f)
            {
                Vector3 upCur = Rot(Rotation, Vector3.up);
                Vector3 fwdCur = Rot(Rotation, Vector3.forward);
                Vector3 fProj = Vector3.ProjectOnPlane(fwdCur, n);
                if (fProj.sqrMagnitude < 1e-4f) fProj = Vector3.ProjectOnPlane(fwd, n);
                if (fProj.sqrMagnitude > 1e-4f)
                {
                    fProj.Normalize();
                    Vector3 rGround = Vector3.Cross(n, fProj);
                    if (rGround.sqrMagnitude > 1e-4f)
                    {
                        rGround.Normalize();
                        float rollRight = Mathf.Asin(Mathf.Clamp(Vector3.Dot(upCur, rGround), -0.95f, 0.95f));
                        float aLat = forwardSpeed * forwardSpeed * Mathf.Tan(m_steerAngle) / Mathf.Max(0.6f, Spec.WheelBase);
                        float targetRight = Mathf.Clamp(Mathf.Atan2(aLat, g), -Spec.MaxLeanRad, Spec.MaxLeanRad);
                        float err = targetRight - rollRight;
                        // Unity +Z local roll tilts the top to the left; negative Z leans right.
                        float desiredOmegaZ = -err * 8.5f;
                        float assistBlend = 1f - Mathf.Exp(-h * 16f);
                        OmegaLocal.z = Mathf.Lerp(OmegaLocal.z, Mathf.Clamp(desiredOmegaZ, -4.5f, 4.5f), assistBlend);
                    }
                }
            }

            ComPosition += Velocity * (h * worldDisplacementScale);

            Rotation = RotateLocal(Rotation, OmegaLocal, h);

            // Static stop: kill tiny residual rolling when the brake or handbrake is held.
            if ((brakePedal > 0.2f || handbrake) && Mathf.Abs(forwardSpeed) < 0.25f && Mathf.Abs(lateralSpeed) < 0.5f)
            {
                Velocity -= fwdH * Vector3.Dot(Velocity, fwdH);
                if (handbrake) Velocity -= rightH * Vector3.Dot(Velocity, rightH);
            }
        }

        private const float KappaPeak = 0.12f;

        /// <summary>
        /// Combined-slip tire force (Pacejka-lite) for a given longitudinal slip ratio and slip
        /// angle. At zero slip ratio this reproduces the original lateral force curve exactly;
        /// with longitudinal slip it forms a friction ellipse-like total force limit and returns
        /// dFx/dkappa on the rising side for the implicit wheel-speed update.
        /// </summary>
        private static void TireSlipForces(float kappa, float alpha, float kappaPeak, float alphaPeak, float fzCap,
                                           out float fx, out float fy, out float dfxdk)
        {
            float kp = Mathf.Max(0.02f, kappaPeak);
            float ap = Mathf.Max(0.02f, alphaPeak);
            float sx = kappa / kp;
            float sy = alpha / ap;
            float s = Mathf.Sqrt(sx * sx + sy * sy);
            if (s < 1e-5f)
            {
                fx = 0f;
                fy = 0f;
                dfxdk = 2f * fzCap / kp;
                return;
            }
            if (s <= 1f)
            {
                float scale = 2f - s;
                fx = sx * scale * fzCap;
                fy = -sy * scale * fzCap;
                // dFx/dkappa = fzCap/kp * ((2 - s) - sx^2 / s)
                dfxdk = fzCap * Mathf.Max(0f, scale - (sx * sx) / s) / kp;
            }
            else
            {
                float f = 1f - 0.16f * (1f - Mathf.Exp(-(s - 1f) * 0.9f));
                float scale = f / s;
                fx = sx * scale * fzCap;
                fy = -sy * scale * fzCap;
                // Post-peak slope is negative; the implicit wheel solve uses explicit coupling
                // there (the wheel is already past grip and is caught by TC / brake / rev cap).
                dfxdk = 0f;
            }
        }

        /// <summary>
        /// Resolves contacts found by the hull sweep probes. Position correction and velocity removal
        /// are strictly horizontal, never touch Velocity.y, and never convert linear momentum into spin.
        /// </summary>
        private void ResolveObstacles(ObstacleScan scan, float frameDt)
        {
            if (scan == null || !scan.Enabled || scan.Count <= 0) return;

            Vector3 pos = Position;
            Quaternion rot = Rotation;
            float worldScale = WorldSpeedScale;
            float maxPen = 0.45f;
            if (worldScale > 1.001f)
            {
                // With vanilla-traffic matching enabled the car advances up to 2.16x farther per
                // frame; cap only at the physically possible frame travel (with a little margin)
                // so a fast hit is pushed fully back out of the wall instead of leaving the nose
                // buried inside a building.
                float worldFrameTravel = Mathf.Clamp(frameDt, 0f, 0.05f)
                    * (Velocity.magnitude + OmegaWorld.magnitude * Mathf.Max(0.5f, Spec.Length * 0.5f))
                    * worldScale;
                maxPen = Mathf.Max(0.45f, worldFrameTravel + 0.5f);
            }

            // Contacts pointing the same way collapse into one cluster (max penetration),
            // so three probes on the same wall never triple-push the car.
            Vector3[] cn = m_contactNormal;
            float[] cpen = m_contactPen;
            Vector3[] cpt = m_contactPoint;
            int cc = 0;

            for (int i = 0; i < scan.Count && i < ObstacleScan.MaxProbes; i++)
            {
                if (!scan.Hit[i]) continue;
                float dist = scan.Distance[i];
                if (float.IsNaN(dist)) continue;

                Vector3 dir = Rot(rot, scan.LocalDirs[i]);
                Vector3 originNow = pos + Rot(rot, scan.LocalOrigins[i]);
                float delta = Vector3.Dot(originNow - scan.Origins[i], dir);
                float remaining = dist - delta;
                if (remaining > ProbeSkin) continue;

                Vector3 n = scan.HitNormals[i];
                n.y = 0f;
                if (n.sqrMagnitude < 0.01f) n = -dir;
                n.Normalize();
                float cosA = -Vector3.Dot(dir, n);
                if (cosA < 0.25f) { n = -dir; cosA = 1f; }

                // Convert the penetration measured along the probe ray to distance along the wall normal
                float pen = (ProbeSkin - remaining) * cosA;
                if (pen <= 0.004f) continue;
                if (pen > maxPen) pen = maxPen;

                int merge = -1;
                for (int c = 0; c < cc; c++)
                {
                    if (Vector3.Dot(cn[c], n) > 0.86f) { merge = c; break; }
                }
                if (merge >= 0)
                {
                    if (pen > cpen[merge])
                    {
                        Vector3 blended = cn[merge] + n;
                        if (blended.sqrMagnitude > 0.01f)
                        {
                            blended.Normalize();
                            cn[merge] = blended;
                        }
                        cpen[merge] = pen;
                        cpt[merge] = originNow;
                    }
                }
                else if (cc < cn.Length)
                {
                    cn[cc] = n;
                    cpen[cc] = pen;
                    cpt[cc] = originNow;
                    cc++;
                }
            }

            // Apply deepest first so the dominant contact wins at corners
            for (int pass = 0; pass < cc; pass++)
            {
                int best = pass;
                for (int k = pass + 1; k < cc; k++)
                    if (cpen[k] > cpen[best]) best = k;
                if (best != pass)
                {
                    float tp = cpen[pass]; cpen[pass] = cpen[best]; cpen[best] = tp;
                    Vector3 tn = cn[pass]; cn[pass] = cn[best]; cn[best] = tn;
                    Vector3 tt = cpt[pass]; cpt[pass] = cpt[best]; cpt[best] = tt;
                }

                Vector3 n = cn[pass];
                float pen = cpen[pass];

                // Position correction along the wall normal (horizontal only)
                Vector3 r = cpt[pass] - ComPosition;
                r.y = 0f;
                ComPosition += n * pen;
                pos = Position;

                // Stop motion into the wall; preserve sliding motion along the wall
                float vn = Vector3.Dot(Velocity, n);
                if (vn < 0f) Velocity -= n * vn;

                // Light scrape friction: a speed-proportional loss would stop the car dead, so bleed a small
                // bounded amount of tangential speed per second instead (lets glancing hits slide).
                Vector3 vT = Velocity - n * Vector3.Dot(Velocity, n);
                float vtLen = vT.magnitude;
                if (vtLen > 0.01f)
                {
                    float dtc = Mathf.Clamp(frameDt, 0f, 0.05f);
                    float scrub = Mathf.Min(vtLen, (0.6f + 3.5f * pen) * dtc);
                    Velocity -= vT * (scrub / vtLen);
                }

                // Cancel only the yaw-rate component that drives this contact point into the wall
                Vector3 yawLever = Vector3.Cross(Vector3.up, r);
                float leverN = Vector3.Dot(yawLever, n);
                if (Mathf.Abs(leverN) > 0.05f)
                {
                    float yawVn = leverN * OmegaLocal.y;
                    if (yawVn < 0f) OmegaLocal.y *= 0.15f;
                }
            }
        }

        private static Vector3 Rot(Quaternion q, Vector3 v)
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

        private static Quaternion Mul(Quaternion a, Quaternion b)
        {
            return new Quaternion(
                a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
                a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
                a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w,
                a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);
        }

        private static Quaternion NormalizeQ(Quaternion q)
        {
            float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            if (m < 1e-6f) return Quaternion.identity;
            return new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m);
        }

        private static Quaternion YawQuat(float rad)
        {
            float h = rad * 0.5f;
            return new Quaternion(0f, Mathf.Sin(h), 0f, Mathf.Cos(h));
        }

        private static Quaternion RotateLocal(Quaternion q, Vector3 omegaLocal, float h)
        {
            float ox = omegaLocal.x * h, oy = omegaLocal.y * h, oz = omegaLocal.z * h;
            float angle = Mathf.Sqrt(ox * ox + oy * oy + oz * oz);
            if (angle < 1e-8f) return q;
            float s = Mathf.Sin(angle * 0.5f) / angle;
            Quaternion dq = new Quaternion(ox * s, oy * s, oz * s, Mathf.Cos(angle * 0.5f));
            return NormalizeQ(Mul(q, dq));
        }
    }
}