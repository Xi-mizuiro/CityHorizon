using System;
using System.Collections.Generic;
using UnityEngine;

namespace CityHorizon
{
    public enum VehicleClass
    {
        Car = 0,
        Van = 1,
        Bus = 2,
        Truck = 3,
        Other = 4
    }

    public class VehicleEntry
    {
        public int Index;
        public VehicleInfo Info;
        public string DisplayName;      // English prefab display name
        public string DisplayNameZh;    // Chinese display name
        public string PrefabName;
        public VehicleClass Class;

        public string LocalName
        {
            get { return I18n.IsChinese && !string.IsNullOrEmpty(DisplayNameZh) ? DisplayNameZh : DisplayName; }
        }
    }

    public class VehicleSpec
    {
        public VehicleInfo Info;
        public string DisplayName;
        public string DisplayNameZh;
        public VehicleClass Class;

        public string LocalName
        {
            get { return I18n.IsChinese && !string.IsNullOrEmpty(DisplayNameZh) ? DisplayNameZh : DisplayName; }
        }

        // Geometry (local space, +Z forward, +Y up, origin at ground center)
        public Vector3 BoundsMin;
        public Vector3 BoundsMax;
        public Vector3 BoundsCenter;
        public float Length;
        public float Width;
        public float Height;
        public float HalfLength;
        public float HalfWidth;

        // Wheels: 0 front-left, 1 front-right, 2 rear-left, 3 rear-right
        public Vector3[] WheelLocal = new Vector3[4];
        public float[] WheelRadius = new float[4];
        public bool[] IsFront = new bool[4];
        public float WheelBase;
        public float Track;
        public float AvgRadius;

        // Inertia / mass
        public float Mass;
        public float InvMass;
        public float InertiaX; // pitch
        public float InertiaY; // yaw
        public float InertiaZ; // roll
        public float InvInertiaX;
        public float InvInertiaY;
        public float InvInertiaZ;
        public Vector3 ComLocal;

        // Suspension
        public float SpringK;
        public float SpringC;
        public float Travel;
        public float AnchorHeight; // local y of the top mount

        // Vehicle-class base performance (live multipliers in ModSettings apply on top)
        public float BaseMaxSpeed;    // m/s
        public float BaseAccel;       // m/s^2
        public float BaseBrakeDecel;  // m/s^2
        public float BaseMaxSteerRad; // rad at standstill
        public float GripFront;
        public float GripRear;
        public float DriveBiasFront;  // 0..1 torque share to front axle
        public float BrakeBiasFront;  // 0..1
        public float SlipPeakFront;   // rad
        public float SlipPeakRear;    // rad
        public float DragCoeff;       // F = DragCoeff * v^2
        public float DownforceCoeff;  // F = DownforceCoeff * v^2
        public float RollingCoeff;    // F = RollingCoeff * Fz

        // Drivetrain
        public float IdleRpm;
        public float RedlineRpm;
        public float ShiftUpRpm;
        public float ShiftDownRpm;
        public float PeakTorqueRpm;
        public float[] GearRatios;
        public float FinalDrive;
        public float ReverseRatio;
        public float PeakTorque;
        public float ReverseSpeedFactor = 0.20f;

        // Camera anchors
        public Vector3 EyeLocal;
        public Vector3 HoodLocal;
        public Vector3 BumperLocal;

        public static VehicleSpec FromInfo(VehicleInfo info, out string error)
        {
            error = null;
            if (info == null) { error = "null info"; return null; }
            if (info.m_mesh == null) { error = "no mesh"; return null; }
            if (info.m_material == null) { error = "no material"; return null; }

            Bounds b = info.m_mesh.bounds;
            Vector3 size = b.size;
            if (size.x < 0.8f || size.y < 0.6f || size.z < 1.5f || size.x > 6f || size.y > 7f || size.z > 30f)
            {
                error = "suspicious bounds " + size;
                return null;
            }

            VehicleSpec s = new VehicleSpec();
            s.Info = info;
            s.BoundsMin = b.min;
            s.BoundsMax = b.max;
            s.BoundsCenter = b.center;
            s.Length = size.z;
            s.Width = size.x;
            s.Height = size.y;
            s.HalfLength = size.z * 0.5f;
            s.HalfWidth = size.x * 0.5f;

            s.Class = Classify(info, s.Length, s.Height);
            s.DisplayName = PrettyName(info);
            s.DisplayNameZh = VehicleNames.ToZh(s.DisplayName);

            BuildWheels(s, info);

            ApplyClassPreset(s);
            ComputeDrivetrain(s);

            // Camera anchors
            float minY = b.min.y;
            float maxZ = b.max.z;
            float cx = b.center.x;
            switch (s.Class)
            {
                case VehicleClass.Bus:
                    s.EyeLocal = new Vector3(cx - s.Width * 0.26f, minY + s.Height * 0.70f, maxZ - s.Length * 0.24f);
                    break;
                case VehicleClass.Truck:
                    s.EyeLocal = new Vector3(cx - s.Width * 0.24f, minY + s.Height * 0.69f, maxZ - s.Length * 0.25f);
                    break;
                case VehicleClass.Van:
                    s.EyeLocal = new Vector3(cx - s.Width * 0.20f, minY + s.Height * 0.68f, maxZ - s.Length * 0.30f);
                    break;
                default:
                    s.EyeLocal = new Vector3(cx - s.Width * 0.17f, minY + s.Height * 0.66f, maxZ - s.Length * 0.44f);
                    break;
            }

            s.HoodLocal = new Vector3(cx, minY + s.Height * 0.90f, maxZ - s.Length * 0.26f);
            s.BumperLocal = new Vector3(cx, minY + s.Height * 0.30f, maxZ + 0.06f);

            return s;
        }

        private static VehicleClass Classify(VehicleInfo info, float length, float height)
        {
            bool catBus = false;
            bool catTruck = false;
            try
            {
                VehicleInfo.VehicleCategory cat = info.vehicleCategory;
                catBus = (cat & (VehicleInfo.VehicleCategory.Bus | VehicleInfo.VehicleCategory.Trolleybus)) != 0;
                catTruck = (cat & VehicleInfo.VehicleCategory.CargoTruck) != 0;
            }
            catch { }

            if (catBus || length >= 8.5f) return VehicleClass.Bus;
            if (catTruck || length >= 6.4f) return VehicleClass.Truck;
            if (length >= 4.75f || height >= 1.95f) return VehicleClass.Van;
            return VehicleClass.Car;
        }

        public static string PrettyName(VehicleInfo info)
        {
            string n = null;
            try
            {
                n = PrefabCollection<VehicleInfo>.PrefabName((uint)info.m_prefabDataIndex);
            }
            catch { }
            if (string.IsNullOrEmpty(n)) n = info.name;
            if (string.IsNullOrEmpty(n)) n = "Vehicle";
            n = n.Replace('_', ' ').Trim();
            return n;
        }

        private static void BuildWheels(VehicleSpec s, VehicleInfo info)
        {
            Vector4[] tyres = null;
            try
            {
                if (info.m_generatedInfo != null)
                    tyres = info.m_generatedInfo.m_tyres;
            }
            catch { }

            List<Vector4> valid = new List<Vector4>();
            if (tyres != null)
            {
                for (int i = 0; i < tyres.Length; i++)
                {
                    Vector4 t = tyres[i];
                    if (float.IsNaN(t.x) || float.IsNaN(t.y) || float.IsNaN(t.z) || float.IsNaN(t.w)) continue;
                    if (t.w < 0.05f || t.w > 1.5f) continue;
                    valid.Add(t);
                }
            }

            bool built = false;
            if (valid.Count >= 4)
            {
                // Pick the two frontmost and two rearmost tyres.
                List<Vector4> sorted = new List<Vector4>(valid);
                sorted.Sort(delegate(Vector4 a, Vector4 b) { return b.z.CompareTo(a.z); });
                Vector4 f1 = sorted[0];
                Vector4 f2 = sorted[1];
                Vector4 r1 = sorted[sorted.Count - 1];
                Vector4 r2 = sorted[sorted.Count - 2];

                // Order each pair by x.
                Vector4 fl = f1.x <= f2.x ? f1 : f2;
                Vector4 fr = f1.x <= f2.x ? f2 : f1;
                Vector4 rl = r1.x <= r2.x ? r1 : r2;
                Vector4 rr = r1.x <= r2.x ? r2 : r1;

                if (Mathf.Abs(fl.x - fr.x) > 0.2f && Mathf.Abs(rl.x - rr.x) > 0.2f &&
                    Mathf.Abs((fl.z + fr.z) * 0.5f - (rl.z + rr.z) * 0.5f) > 0.6f)
                {
                    SetWheel(s, 0, fl, true);
                    SetWheel(s, 1, fr, true);
                    SetWheel(s, 2, rl, false);
                    SetWheel(s, 3, rr, false);
                    built = true;
                }
            }

            if (!built)
            {
                float radius = 0.32f;
                float y = radius;
                if (valid.Count > 0)
                {
                    float sum = 0f, sumY = 0f;
                    for (int i = 0; i < valid.Count; i++) { sum += valid[i].w; sumY += valid[i].y; }
                    radius = Mathf.Clamp(sum / valid.Count, 0.18f, 0.7f);
                    y = Mathf.Max(radius, sumY / valid.Count);
                }
                else
                {
                    radius = Mathf.Clamp(s.Height * 0.16f, 0.22f, 0.55f);
                    y = radius;
                }

                float halfTrack = Mathf.Max(0.35f, s.Width * 0.40f);
                float halfBase = Mathf.Max(0.8f, s.Length * 0.30f);
                float cz = s.BoundsCenter.z;
                float cx = s.BoundsCenter.x;

                Vector4 fl = new Vector4(cx - halfTrack, y, cz + halfBase, radius);
                Vector4 fr = new Vector4(cx + halfTrack, y, cz + halfBase, radius);
                Vector4 rl = new Vector4(cx - halfTrack, y, cz - halfBase, radius);
                Vector4 rr = new Vector4(cx + halfTrack, y, cz - halfBase, radius);
                SetWheel(s, 0, fl, true);
                SetWheel(s, 1, fr, true);
                SetWheel(s, 2, rl, false);
                SetWheel(s, 3, rr, false);
            }

            float frontZ = (s.WheelLocal[0].z + s.WheelLocal[1].z) * 0.5f;
            float rearZ = (s.WheelLocal[2].z + s.WheelLocal[3].z) * 0.5f;
            s.WheelBase = Mathf.Max(0.6f, frontZ - rearZ);
            float trackL = Mathf.Abs(s.WheelLocal[1].x - s.WheelLocal[0].x);
            float trackR = Mathf.Abs(s.WheelLocal[3].x - s.WheelLocal[2].x);
            s.Track = Mathf.Max(0.4f, (trackL + trackR) * 0.5f);
            s.AvgRadius = (s.WheelRadius[0] + s.WheelRadius[1] + s.WheelRadius[2] + s.WheelRadius[3]) * 0.25f;
        }

        private static void SetWheel(VehicleSpec s, int i, Vector4 v, bool front)
        {
            s.WheelLocal[i] = new Vector3(v.x, Mathf.Max(v.y, v.w), v.z);
            s.WheelRadius[i] = v.w;
            s.IsFront[i] = front;
        }

        private static void ApplyClassPreset(VehicleSpec s)
        {
            float length = s.Length, width = s.Width, height = s.Height;
            float vol = length * width * height;

            float freq, travel, comFrac;
            float vmaxKmh, accel, brake, steerDeg;
            float gripF, gripR, driveBias, brakeBias;
            float idle, redline, shiftUp, shiftDown, peakRpm;
            float[] gears;
            float mass;

            switch (s.Class)
            {
                case VehicleClass.Bus:
                    mass = Mathf.Clamp(vol * 150f, 6500f, 24000f);
                    freq = 1.35f; travel = 0.25f; comFrac = 0.42f;
                    vmaxKmh = 90f; accel = 1.65f; brake = 5.8f; steerDeg = 39f;
                    gripF = 0.95f; gripR = 1.00f; driveBias = 0.08f; brakeBias = 0.62f;
                    idle = 650f; redline = 2900f; shiftUp = 2600f; shiftDown = 1150f; peakRpm = 1600f;
                    gears = new float[] { 3.00f, 1.85f, 1.25f, 0.95f, 0.74f };
                    break;

                case VehicleClass.Truck:
                    mass = Mathf.Clamp(vol * 140f, 2500f, 24000f);
                    freq = 1.35f; travel = 0.25f; comFrac = 0.38f;
                    vmaxKmh = 85f; accel = 1.50f; brake = 5.2f; steerDeg = 36f;
                    gripF = 0.95f; gripR = 1.02f; driveBias = 0.08f; brakeBias = 0.62f;
                    idle = 650f; redline = 2800f; shiftUp = 2500f; shiftDown = 1100f; peakRpm = 1500f;
                    gears = new float[] { 3.40f, 2.10f, 1.45f, 1.05f, 0.82f };
                    break;

                case VehicleClass.Van:
                    mass = Mathf.Clamp(vol * 115f, 1200f, 3800f);
                    freq = 1.55f; travel = 0.22f; comFrac = 0.40f;
                    vmaxKmh = 125f; accel = 3.10f; brake = 8.2f; steerDeg = 33f;
                    gripF = 1.00f; gripR = 1.05f; driveBias = 0.85f; brakeBias = 0.64f;
                    idle = 750f; redline = 5200f; shiftUp = 4800f; shiftDown = 1800f; peakRpm = 3200f;
                    gears = new float[] { 3.20f, 2.00f, 1.40f, 1.00f, 0.78f };
                    break;

                default: // Car / Other
                    mass = Mathf.Clamp(vol * 115f, 800f, 2800f);
                    freq = 1.75f; travel = 0.20f; comFrac = 0.36f;
                    vmaxKmh = 160f; accel = 4.6f; brake = 9.5f; steerDeg = 34f;
                    gripF = 1.08f; gripR = 1.10f; driveBias = 0.35f; brakeBias = 0.64f;
                    idle = 800f; redline = 6800f; shiftUp = 6300f; shiftDown = 2500f; peakRpm = 4600f;
                    gears = new float[] { 3.40f, 2.15f, 1.55f, 1.18f, 0.93f, 0.76f };
                    break;
            }

            s.Mass = mass;
            s.InvMass = 1f / mass;

            // Center of mass: above the ground, laterally centered between the actual wheel contact
            // patches. Model origins are not guaranteed to sit on the wheel centerline (e.g. the
            // Sports-car prefab has its wheels at x = -0.85 / +0.81, so a hardcoded x = 0 leaves the
            // COM 2 cm to the right, creating a steady right-hand pull under drive torque and an
            // unstable right-hand spin once the rear wheels lock). Using the wheel midpoint keeps
            // the static left/right loads and drive-force moments balanced for every vehicle model.
            float wheelCenterX = (s.WheelLocal[0].x + s.WheelLocal[1].x + s.WheelLocal[2].x + s.WheelLocal[3].x) * 0.25f;
            if (float.IsNaN(wheelCenterX) || float.IsInfinity(wheelCenterX)) wheelCenterX = 0f;
            float minY = s.BoundsMin.y;
            s.ComLocal = new Vector3(wheelCenterX, minY + height * comFrac, 0f);

            float ix = mass / 12f * (height * height + length * length) * 0.90f;
            float iy = mass / 12f * (width * width + length * length) * 0.95f;
            float iz = mass / 12f * (width * width + height * height) * 0.95f;
            s.InertiaX = Mathf.Max(ix, mass * 0.25f);
            s.InertiaY = Mathf.Max(iy, mass * 0.25f);
            s.InertiaZ = Mathf.Max(iz, mass * 0.25f);
            s.InvInertiaX = 1f / s.InertiaX;
            s.InvInertiaY = 1f / s.InertiaY;
            s.InvInertiaZ = 1f / s.InertiaZ;

            float omega = 2f * Mathf.PI * freq;
            s.SpringK = (mass * 0.25f) * omega * omega;
            s.SpringC = 2f * 0.55f * Mathf.Sqrt(s.SpringK * mass * 0.25f);
            s.Travel = travel;

            float maxWheelY = 0f;
            for (int i = 0; i < 4; i++)
                maxWheelY = Mathf.Max(maxWheelY, s.WheelLocal[i].y);
            s.AnchorHeight = maxWheelY + travel; // local y of spring top mount

            s.BaseMaxSpeed = vmaxKmh / 3.6f;
            s.BaseAccel = accel;
            s.BaseBrakeDecel = brake;
            s.BaseMaxSteerRad = steerDeg * Mathf.Deg2Rad;
            s.GripFront = gripF;
            s.GripRear = gripR;
            s.DriveBiasFront = driveBias;
            s.BrakeBiasFront = brakeBias;
            s.SlipPeakFront = 0.14f;
            s.SlipPeakRear = 0.135f;
            s.DragCoeff = 0.42f * width * height * 0.85f * 1.2f * 0.5f; // ~0.21*Cd*A
            s.DownforceCoeff = 0.00045f * mass;
            s.RollingCoeff = 0.014f;

            s.IdleRpm = idle;
            s.RedlineRpm = redline;
            s.ShiftUpRpm = shiftUp;
            s.ShiftDownRpm = shiftDown;
            s.PeakTorqueRpm = peakRpm;
            s.GearRatios = gears;
        }

        private static void ComputeDrivetrain(VehicleSpec s)
        {
            float r = Mathf.Max(0.1f, s.AvgRadius);
            float topGear = s.GearRatios[s.GearRatios.Length - 1];
            float redlineRad = s.RedlineRpm * 2f * Mathf.PI / 60f;
            s.FinalDrive = (redlineRad * r) / (s.BaseMaxSpeed * topGear * 0.98f);
            if (float.IsNaN(s.FinalDrive) || s.FinalDrive <= 0f) s.FinalDrive = 4f;
            s.ReverseRatio = 3.1f;

            // Peak torque is sized so both launch acceleration and top-speed drag are satisfiable.
            float vmax = s.BaseMaxSpeed;
            float dragAtMax = s.DragCoeff * vmax * vmax;
            float rollAtMax = s.RollingCoeff * s.Mass * 9.81f;
            float wheelPower = (dragAtMax + rollAtMax) * vmax;
            float peakRpmRad = s.PeakTorqueRpm * 2f * Mathf.PI / 60f;
            float powerTorque = (wheelPower / 0.85f) / Mathf.Max(1f, peakRpmRad);
            float accelTorque = s.BaseAccel * s.Mass * r / Mathf.Max(0.1f, s.GearRatios[0] * s.FinalDrive * 0.90f * 0.95f);
            // Default (1.0x) drivetrain calibration: scale power per vehicle class so the stock
            // feel is responsive without maxing the acceleration slider. The AccelerationScale
            // setting still multiplies on top of this at runtime (0.3x .. 3.0x).
            float classPowerScale;
            switch (s.Class)
            {
                case VehicleClass.Bus: classPowerScale = 1.30f; break;
                case VehicleClass.Truck: classPowerScale = 1.30f; break;
                case VehicleClass.Van: classPowerScale = 1.60f; break;
                default: classPowerScale = 1.80f; break; // Car / Other
            }
            s.PeakTorque = Mathf.Max(accelTorque, powerTorque * 1.02f) * classPowerScale;
            if (float.IsNaN(s.PeakTorque) || s.PeakTorque <= 0f) s.PeakTorque = 300f;
        }
    }

    public static class VehicleCatalog
    {
        public static List<VehicleEntry> Build()
        {
            List<VehicleEntry> list = new List<VehicleEntry>();
            try
            {
                int count = PrefabCollection<VehicleInfo>.LoadedCount();
                for (uint i = 0; i < count; i++)
                {
                    VehicleInfo info = PrefabCollection<VehicleInfo>.GetLoaded(i);
                    if (info == null) continue;
                    if (!IsRoadCandidate(info)) continue;

                    string err;
                    VehicleSpec spec = VehicleSpec.FromInfo(info, out err);
                    if (spec == null)
                    {
                        CHLog.Warn("Skipped vehicle '" + info.name + "': " + err);
                        continue;
                    }

                    if (spec.DisplayName.IndexOf("trailer", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                    VehicleEntry e = new VehicleEntry();
                    e.Index = (int)i;
                    e.Info = info;
                    e.DisplayName = spec.DisplayName;
                    e.DisplayNameZh = spec.DisplayNameZh;
                    e.PrefabName = spec.DisplayName;
                    e.Class = spec.Class;
                    list.Add(e);
                }
            }
            catch (Exception e)
            {
                CHLog.Error("Vehicle catalog scan failed", e);
            }

            list.Sort(delegate(VehicleEntry a, VehicleEntry b)
            {
                int c = ((int)a.Class).CompareTo((int)b.Class);
                if (c != 0) return c;
                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        public static bool IsRoadCandidate(VehicleInfo info)
        {
            try
            {
                if (info == null) return false;
                if (info.m_mesh == null || info.m_material == null) return false;
                if (info.m_generatedInfo == null) return false;
                VehicleInfo.VehicleType t = info.m_vehicleType;
                if ((t & VehicleInfo.VehicleType.Car) == 0) return false;
                if ((t & VehicleInfo.VehicleType.Bicycle) != 0) return false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static string ClassName(VehicleClass c)
        {
            switch (c)
            {
                case VehicleClass.Car: return I18n.T("轿车", "Car");
                case VehicleClass.Van: return I18n.T("厢式/轻型", "Van");
                case VehicleClass.Bus: return I18n.T("公交/大巴", "Bus");
                case VehicleClass.Truck: return I18n.T("货车/卡车", "Truck");
                default: return I18n.T("其他", "Other");
            }
        }
    }
}