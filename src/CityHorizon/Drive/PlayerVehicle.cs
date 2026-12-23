using System;
using UnityEngine;

namespace CityHorizon
{
    public class GroundInfo
    {
        public float[] WheelY = new float[4];
        public bool[] WheelOnRoad = new bool[4];
        public float CenterY;
        public bool CenterOnRoad;
        public Vector3 Normal = Vector3.up;
    }

    public class ObstacleScan
    {
        public bool Enabled;
        public bool[] Hit = new bool[4];
        public float[] Distance = new float[4];
        public Vector3 Origin;
        public Vector3[] Dirs = new Vector3[4];
        public float[] Reaches = new float[4];
        public int Generation;
    }

    public class PlayerVehicle
    {
        public VehicleSpec Spec;
        public ModSettings Settings;
        public Transform Root;
        public Transform VisualChild;

        // Rigid-body state. ComPosition is the center of mass; Velocity is COM velocity.
        public Vector3 ComPosition;
        public Quaternion Rotation = Quaternion.identity;
        public Vector3 Velocity;
        public Vector3 OmegaLocal;
        public Vector3 OmegaWorld { get { return Rot(Rotation, OmegaLocal); } }

        // Root origin (ground-center reference used by visuals / cameras / probes)
        public Vector3 Position { get { return ComPosition - Rot(Rotation, Spec.ComLocal); } }

        // Stats
        public float SpeedKmh;
        public float ForwardSpeed;
        public float Rpm;
        public int Gear;
        public int DriveDir = 1;
        public float SteerAngle;
        public float ThrottleInput;
        public float BrakeInput;
        public bool HandbrakeInput;
        public int GroundedCount;
        public bool OnRoad = true;
        public float AvgCompression;
        public float ForwardAccelSmoothed;
        public float LateralAccelSmoothed;
        public float BodyOffsetY; // visual body rise from static sag (for camera/cockpit alignment)

        // Internal
        private float[] m_groundY = new float[4];
        private bool[] m_groundRoad = new bool[4];
        private float[] m_wheelComp = new float[4];
        private Vector3 m_groundNormal = Vector3.up;
        private float m_centerGroundY;
        private bool m_centerOnRoad = true;
        private float m_steerAngle;
        private int m_gear = 1;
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

        public const int ProbeFront = 0;
        public const int ProbeBack = 1;
        public const int ProbeRight = 2;
        public const int ProbeLeft = 3;

        public float MaxSpeedNow
        {
            get { return Mathf.Max(5f, Spec.BaseMaxSpeed * Settings.SpeedScale); }
        }

        public string GearText
        {
            get
            {
                if (DriveDir < 0) return "R";
                return "D" + Mathf.Clamp(m_gear, 1, Spec.GearRatios.Length);
            }
        }

        public string ViewNameStub { get { return ""; } }

        public void Init(VehicleSpec spec, ModSettings settings, Vector3 rootPosition, Quaternion rotation, Transform root, Transform visualChild)
        {
            Spec = spec;
            Settings = settings;
            Root = root;
            VisualChild = visualChild;
            SetRootPose(rootPosition, rotation);
            Velocity = Vector3.zero;
            OmegaLocal = Vector3.zero;
            m_steerAngle = 0f;
            m_gear = 1;
            DriveDir = 1;
            m_shiftTimer = 0f;
            m_reverseTimer = 0f;
            m_forwardTimer = 0f;
            m_rpm = spec.IdleRpm;
            m_hasLastSpeeds = false;
            m_hasScan = false;
            m_groundNormal = Vector3.up;
            BodyOffsetY = 0f;
            SyncVisual();
        }

        public void SetRootPose(Vector3 rootPosition, Quaternion rotation)
        {
            Rotation = rotation;
            ComPosition = rootPosition + Rot(rotation, Spec.ComLocal);
        }

        public void ResetOnGround(Vector3 rootPosition, Quaternion rotation)
        {
            SetRootPose(rootPosition, rotation);
            Velocity = Vector3.zero;
            OmegaLocal = Vector3.zero;
            m_steerAngle = 0f;
            m_gear = 1;
            DriveDir = 1;
            m_shiftTimer = 0f;
            m_reverseTimer = 0f;
            m_forwardTimer = 0f;
            m_rpm = Spec.IdleRpm;
            m_hasLastSpeeds = false;
            ForwardSpeed = 0f;
            SpeedKmh = 0f;
            ForwardAccelSmoothed = 0f;
            LateralAccelSmoothed = 0f;
            SyncVisual();
        }

        public float ProbeHeight
        {
            get { return Mathf.Clamp(Spec.BoundsMin.y + Spec.Height * 0.42f, 0.35f, 2.2f); }
        }

        public float ProbeRadius
        {
            get { return Mathf.Clamp(0.25f + Spec.Width * 0.03f, 0.25f, 0.55f); }
        }

        public void GetProbeRay(int index, out Vector3 origin, out Vector3 dir, out float reach)
        {
            origin = Position + Rot(Rotation, new Vector3(0f, ProbeHeight, 0f));
            Vector3 f = Rot(Rotation, Vector3.forward);
            f.y = 0f;
            if (f.sqrMagnitude < 0.0001f) f = Vector3.forward;
            f.Normalize();
            Vector3 r = Vector3.Cross(Vector3.up, f);

            float pr = ProbeRadius;
            switch (index)
            {
                case ProbeFront:
                    dir = f;
                    reach = Mathf.Max(0.3f, Spec.BoundsMax.z) + pr;
                    break;
                case ProbeBack:
                    dir = -f;
                    reach = Mathf.Max(0.3f, -Spec.BoundsMin.z) + pr;
                    break;
                case ProbeRight:
                    dir = r;
                    reach = Mathf.Max(0.25f, Spec.BoundsMax.x) + pr;
                    break;
                default:
                    dir = -r;
                    reach = Mathf.Max(0.25f, -Spec.BoundsMin.x) + pr;
                    break;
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

        public void BeginFrame(GroundInfo ground, ObstacleScan scan)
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
                if (n.sqrMagnitude < 0.5f || float.IsNaN(n.x) || float.IsNaN(n.y) || float.IsNaN(n.z)) n = Vector3.up;
                n.Normalize();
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

        public void Step(float frameDt, DriveInput input)
        {
            if (Spec == null || Settings == null) return;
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

            int steps = Mathf.Clamp(Mathf.CeilToInt(frameDt / 0.0045f), 1, 12);
            float h = frameDt / steps;
            for (int i = 0; i < steps; i++)
            {
                SubStep(h, inSteer, ThrottleInput, BrakeInput, HandbrakeInput);
            }

            // Post-step: hard floor safety + obstacle resolution
            if (m_hasScan) ResolveObstacles(m_scan);

            // Hard floor safety: never let the root sink far below sampled ground
            if (Position.y < m_centerGroundY - 1.5f)
            {
                Vector3 rp = new Vector3(Position.x, m_centerGroundY + 0.05f, Position.z);
                Vector3 v = Velocity;
                SetRootPose(rp, Rotation);
                Velocity = v;
                if (Velocity.y < 0f) Velocity.y = 0f;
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
            m_lastForwardSpeed = ForwardSpeed;
            m_lastLateralSpeed = lateral;
            m_hasLastSpeeds = true;

            SyncVisual();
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

        private void SubStep(float h, float steerInput, float throttle, float brake, bool handbrake)
        {
            float mass = Spec.Mass;
            float g = 9.81f;
            Vector3 rootPos = Position;
            Vector3 up = Rot(Rotation, Vector3.up);
            Vector3 fwd = Rot(Rotation, Vector3.forward);
            Vector3 right = Rot(Rotation, Vector3.right);
            Vector3 com = ComPosition;

            Vector3 force = new Vector3(0f, -mass * g, 0f);
            Vector3 torque = Vector3.zero;

            Vector3 fwdH = fwd; fwdH.y = 0f;
            if (fwdH.sqrMagnitude < 0.001f) fwdH = Vector3.forward;
            fwdH.Normalize();
            Vector3 rightH = Vector3.Cross(Vector3.up, fwdH);

            float forwardSpeed = Vector3.Dot(Velocity, fwdH);
            float lateralSpeed = Vector3.Dot(Velocity, rightH);
            float speed = Velocity.magnitude;
            float v2 = speed * speed;

            float maxSpeed = Mathf.Max(5f, Spec.BaseMaxSpeed * Settings.SpeedScale);
            float baseAccel = Spec.BaseAccel * Settings.AccelerationScale;

            // ---------------- Steering ----------------
            float steerLockScale = Mathf.Clamp(Settings.SteeringMaxAngle / 35f, 0.3f, 2f);
            float maxSteerAngle = Spec.BaseMaxSteerRad * steerLockScale;
            float speedAtt = 1f + 0.055f * Settings.SteeringSpeedFactor * Mathf.Abs(forwardSpeed);
            float steerLimit = maxSteerAngle / Mathf.Max(0.35f, speedAtt);
            float steerTarget = steerInput * steerLimit * Settings.SteeringSensitivity;
            float hardMax = maxSteerAngle * 1.05f;
            steerTarget = Mathf.Clamp(steerTarget, -hardMax, hardMax);
            float steerRate = Mathf.Lerp(6.0f, 2.8f, Mathf.Clamp01(Mathf.Abs(forwardSpeed) / 30f));
            m_steerAngle = Mathf.MoveTowards(m_steerAngle, steerTarget, steerRate * h);

            // ---------------- Drivetrain ----------------
            float drivePedal, brakePedal;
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

            // Brake overrides throttle while both pressed
            if (brakePedal > 0.15f) drivePedal = 0f;

            float absFwd = Mathf.Abs(forwardSpeed);
            float wheelRpm = absFwd / (2f * Mathf.PI * Mathf.Max(0.1f, Spec.AvgRadius)) * 60f;
            int gearCount = Spec.GearRatios.Length;
            float ratio;
            if (DriveDir > 0)
            {
                if (m_gear < 1) m_gear = 1;
                if (m_gear > gearCount) m_gear = gearCount;
                if (m_shiftTimer > 0f) m_shiftTimer -= h;
                float rpmNow = Mathf.Max(Spec.IdleRpm, wheelRpm * Spec.GearRatios[m_gear - 1] * Spec.FinalDrive);
                if (m_shiftTimer <= 0f)
                {
                    if (rpmNow > Spec.ShiftUpRpm && m_gear < gearCount && drivePedal > 0.15f)
                    {
                        m_gear++;
                        m_shiftTimer = 0.17f;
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
                m_rpm = Mathf.Max(Spec.IdleRpm, wheelRpm * ratio * Spec.FinalDrive);
            }
            else
            {
                ratio = Spec.ReverseRatio;
                m_rpm = Mathf.Max(Spec.IdleRpm, wheelRpm * ratio * Spec.FinalDrive);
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
            if (m_shiftTimer > 0f) torqueFactor *= 0.12f;

            float engineTorque = Spec.PeakTorque * torqueFactor * Mathf.Clamp01(drivePedal);
            float totalDriveForce = engineTorque * ratio * Spec.FinalDrive * 0.90f / Mathf.Max(0.1f, Spec.AvgRadius);
            if (handbrake) totalDriveForce *= 0.25f;
            float speedLimit = DriveDir > 0 ? maxSpeed : maxSpeed * Spec.ReverseSpeedFactor;
            if (forwardSpeed * DriveDir > speedLimit) totalDriveForce = 0f;
            if (absFwd > speedLimit + 0.5f && drivePedal > 0.01f) totalDriveForce = 0f;

            // ---------------- Aerodynamics ----------------
            float downforceN = Settings.Downforce * Spec.DownforceCoeff * v2;
            force += -up * downforceN;
            float extraDownPerWheel = downforceN * 0.25f;

            if (speed > 0.05f)
            {
                float dragF = Spec.DragCoeff * v2;
                float rollF = Spec.RollingCoeff * mass * g * (m_centerOnRoad ? 1f : 2.2f);
                force += -Velocity * ((dragF + rollF) / speed);
            }

            float springK = Spec.SpringK * Settings.SuspensionStiffness;
            float springC = Spec.SpringC * Settings.SuspensionDamping;
            float travel = Spec.Travel;
            float maxCompAllowed = travel * 0.95f;
            float maxSpringF = mass * g * 3.2f;
            float muSurface = m_centerOnRoad ? 1.0f : 0.78f;

            int grounded = 0;
            float compSum = 0f;
            int compCount = 0;

            for (int i = 0; i < 4; i++)
            {
                bool front = Spec.IsFront[i];
                float radius = Spec.WheelRadius[i];
                Vector3 anchorLocal = new Vector3(Spec.WheelLocal[i].x, Spec.AnchorHeight, Spec.WheelLocal[i].z);
                Vector3 anchorWorld = rootPos + Rot(Rotation, anchorLocal);
                float groundY = m_groundY[i];
                float upY = Mathf.Max(0.25f, up.y);
                float springLen = (anchorWorld.y - groundY) / upY - radius;
                float comp = travel - springLen;
                m_wheelComp[i] = Mathf.Clamp(comp, -0.05f, travel);
                if (comp > -0.05f) { compSum += Mathf.Max(0f, comp); compCount++; }

                if (comp <= 0f)
                    continue;

                // Spring-damper force
                float cUse = comp;
                float bumpExtra = 0f;
                if (cUse > maxCompAllowed)
                {
                    bumpExtra = (cUse - maxCompAllowed) * springK * 6f;
                    cUse = maxCompAllowed;
                }

                Vector3 anchorVel = Velocity + Vector3.Cross(OmegaWorld, anchorWorld - com);
                float compRate = -anchorVel.y / upY;
                float Fspring = springK * cUse + springC * compRate + bumpExtra;
                if (Fspring < 0f) Fspring = 0f;
                if (Fspring > maxSpringF) Fspring = maxSpringF;

                Vector3 normal = m_groundNormal;
                Vector3 wheelCenter = anchorWorld - up * springLen;
                Vector3 contactPoint = wheelCenter - normal * radius;

                Vector3 Fs = normal * Fspring;
                force += Fs;
                torque += Vector3.Cross(contactPoint - com, Fs);
                grounded++;

                float Fz = Fspring + extraDownPerWheel;
                if (Fz <= 1f) continue;

                // Tire local frame on the ground plane
                Vector3 fp = fwd, rp = right;
                if (normal.y > 0.3f)
                {
                    Vector3 projF = Vector3.ProjectOnPlane(fwd, normal);
                    if (projF.sqrMagnitude > 0.01f)
                    {
                        fp = projF.normalized;
                        rp = Vector3.Cross(normal, fp);
                        if (rp.sqrMagnitude > 0.001f) rp.Normalize(); else rp = right;
                    }
                }

                float steerAng = front ? m_steerAngle : 0f;
                float cs = Mathf.Cos(steerAng), sn = Mathf.Sin(steerAng);
                Vector3 wheelFwd = fp * cs + rp * sn;
                Vector3 wheelRight = rp * cs - fp * sn;

                Vector3 vPoint = Velocity + Vector3.Cross(OmegaWorld, contactPoint - com);
                float vLong = Vector3.Dot(vPoint, wheelFwd);
                float vLat = Vector3.Dot(vPoint, wheelRight);

                float mu = muSurface * Settings.Grip * (front ? Spec.GripFront : Spec.GripRear);
                if (!front && handbrake) mu *= 0.55f;
                float peak = front ? Spec.SlipPeakFront : Spec.SlipPeakRear;

                // Lateral force (Pacejka-lite)
                float alpha = Mathf.Atan2(vLat, Mathf.Abs(vLong) + 0.6f);
                float ax = Mathf.Abs(alpha) / Mathf.Max(0.02f, peak);
                float latCurve;
                if (ax <= 1f) latCurve = ax * (2f - ax);
                else latCurve = 1f - 0.16f * (1f - Mathf.Exp(-(ax - 1f) * 0.9f));

                float FzCap = mu * Fz;
                float Fy = -Mathf.Sign(alpha) * FzCap * Mathf.Clamp01(latCurve);

                // Low-speed lateral damping (blend in when almost stopped)
                if (absFwd < 1.5f)
                {
                    float lowBlend = 1f - Mathf.Clamp01(absFwd / 1.5f);
                    float dampLat = Mathf.Clamp(-vLat * Fz * 0.30f, -FzCap, FzCap);
                    Fy = Mathf.Lerp(Fy, dampLat, lowBlend * 0.7f);
                }

                // Longitudinal request
                float driveShare = front ? Spec.DriveBiasFront * 0.5f : (1f - Spec.DriveBiasFront) * 0.5f;
                float driveF = totalDriveForce * driveShare;

                float brakeShare = front ? Spec.BrakeBiasFront * 0.5f : (1f - Spec.BrakeBiasFront) * 0.5f;
                float brakeF = brakePedal * Spec.BaseBrakeDecel * mass * brakeShare * (0.6f + 0.4f * Settings.Grip);
                if (!front && handbrake)
                    brakeF += Spec.BaseBrakeDecel * mass * 0.50f * (0.6f + 0.4f * Settings.Grip);
                if (drivePedal < 0.05f && absFwd > 0.3f)
                {
                    // Engine braking / coast drag
                    brakeF += 0.35f * mass * driveShare * 2f;
                }

                float brakeCap = FzCap * 0.98f;
                if (Settings.AbsStrength > 0.01f)
                    brakeCap *= 1f - 0.20f * Settings.AbsStrength * Mathf.Clamp01(Mathf.Abs(alpha) * 2.2f);
                if (brakeF > brakeCap) brakeF = brakeCap;

                float Fx = driveF;
                if (driveF != 0f && Settings.TcStrength > 0.01f)
                {
                    float slide = Mathf.Clamp01(Mathf.Abs(alpha) / Mathf.Max(0.05f, peak) - 0.6f);
                    float tcCap = FzCap * (1f - 0.35f * Settings.TcStrength * slide);
                    if (Fx > tcCap) Fx = tcCap;
                    else if (Fx < -tcCap) Fx = -tcCap;
                }

                if (brakeF > 0f)
                {
                    if (Mathf.Abs(vLong) > 0.15f)
                    {
                        Fx -= Mathf.Sign(vLong) * brakeF;
                    }
                    else
                    {
                        Fx -= vLong * mass * 6f;
                        if (Fx > brakeF) Fx = brakeF;
                        else if (Fx < -brakeF) Fx = -brakeF;
                    }
                }

                // Friction circle
                float frictionRoom = Mathf.Sqrt(Mathf.Max(0f, FzCap * FzCap - Fy * Fy));
                if (Fx > frictionRoom) Fx = frictionRoom;
                else if (Fx < -frictionRoom) Fx = -frictionRoom;

                Vector3 Ft = wheelFwd * Fx + wheelRight * Fy;
                force += Ft;
                torque += Vector3.Cross(contactPoint - com, Ft);
            }

            GroundedCount = grounded;
            OnRoad = m_centerOnRoad;
            if (compCount > 0) m_bodyOffset = Mathf.Lerp(m_bodyOffset, Mathf.Clamp(compSum / compCount, 0f, travel), 0.45f);

            // Handbrake: additional longitudinal deceleration at the chassis level
            if (handbrake && grounded >= 1)
            {
                float hbDecel = Spec.BaseBrakeDecel * 0.55f * (0.6f + 0.4f * Settings.Grip) * mass;
                if (Mathf.Abs(forwardSpeed) > 0.15f)
                    force -= fwdH * (Mathf.Sign(forwardSpeed) * hbDecel);
                else
                    force -= fwdH * (forwardSpeed * mass * 12f);
            }

            // ---------------- ESC (yaw stabilization) ----------------
            if (grounded >= 2 && Mathf.Abs(forwardSpeed) > 3f && Settings.EscStrength > 0.001f)
            {
                float yawRate = Vector3.Dot(OmegaWorld, Vector3.up);
                float rDes = forwardSpeed * Mathf.Tan(m_steerAngle) / Mathf.Max(0.5f, Spec.WheelBase);
                float maxLat = 9.81f * Settings.Grip * 0.95f;
                float maxYaw = maxLat / Mathf.Max(3f, Mathf.Abs(forwardSpeed));
                rDes = Mathf.Clamp(rDes, -Mathf.Min(2.0f, maxYaw), Mathf.Min(2.0f, maxYaw));
                float err = yawRate - rDes;
                float escGain = Settings.EscStrength * 4.5f;
                torque += -Vector3.up * (err * Spec.InertiaY * escGain);
            }

            // ---------------- Integrate ----------------
            Velocity += force * (Spec.InvMass * h);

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
            OmegaLocal *= Mathf.Clamp01(1f - 0.35f * h);
            float om = OmegaLocal.magnitude;
            if (om > 12f) OmegaLocal *= 12f / om;

            ComPosition += Velocity * h;

            Rotation = RotateLocal(Rotation, OmegaLocal, h);

            // Static stop: kill tiny residual rolling when brake is held
            if (brakePedal > 0.2f && !handbrake && Mathf.Abs(forwardSpeed) < 0.12f && Mathf.Abs(lateralSpeed) < 0.5f)
            {
                Velocity -= fwdH * Vector3.Dot(Velocity, fwdH);
            }
        }

        private void ResolveObstacles(ObstacleScan scan)
        {
            if (scan == null || !scan.Enabled) return;

            for (int i = 0; i < 4; i++)
            {
                if (!scan.Hit[i]) continue;
                float hitDist = scan.Distance[i];
                if (float.IsNaN(hitDist)) continue;
                Vector3 dir = scan.Dirs[i];
                float reach = scan.Reaches[i];

                Vector3 probeNow = Position + Rot(Rotation, new Vector3(0f, ProbeHeight, 0f));
                float delta = Vector3.Dot(probeNow - scan.Origin, dir);
                float remaining = hitDist - delta;
                float penetration = reach - remaining;
                if (penetration <= 0.005f) continue;

                // Positional correction (push the COM/root away from the obstacle)
                float push = penetration * 0.92f;
                ComPosition -= dir * push;

                // Impulse at contact point (never touches the other object)
                Vector3 contact = scan.Origin + dir * hitDist;
                Vector3 r = contact - ComPosition;
                Vector3 n = -dir;
                Vector3 vP = Velocity + Vector3.Cross(OmegaWorld, r);
                float vn = Vector3.Dot(vP, dir);
                if (vn > 0f)
                {
                    float e = 0.12f;
                    Vector3 rn = Vector3.Cross(r, n);
                    Vector3 rnLocal = Rot(Inv(Rotation), rn);
                    float denom = Spec.InvMass + Vector3.Dot(rnLocal, new Vector3(
                        rnLocal.x * Spec.InvInertiaX,
                        rnLocal.y * Spec.InvInertiaY,
                        rnLocal.z * Spec.InvInertiaZ));
                    if (denom > 1e-5f)
                    {
                        float j = (1f + e) * vn / denom;
                        if (j > 0f && j < Spec.Mass * 60f)
                        {
                            Velocity += n * (j * Spec.InvMass);
                            Vector3 dw = Rot(Inv(Rotation), Vector3.Cross(r, n * j));
                            OmegaLocal += new Vector3(
                                dw.x * Spec.InvInertiaX,
                                dw.y * Spec.InvInertiaY,
                                dw.z * Spec.InvInertiaZ);
                        }
                    }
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
