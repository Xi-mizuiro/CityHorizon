using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace CityHorizon
{
    /// <summary>
    /// First-person cockpit built from the baked Blender cockpit asset embedded in the DLL.
    /// The rig lives in "eye-local" space: origin is the driver's eye, +Z is forward, +Y is up.
    /// </summary>
    public class CockpitVisual
    {
        /// <summary>
        /// Extra forward offset applied to the high-detail cockpit so that the geometry inside the
        /// default 62 degree view stays clear of the camera's near clip plane. Sized against the
        /// old shared 0.5 m driving near plane; the cockpit now renders on its own overlay camera
        /// (DriveCamera.CockpitOverlayNearClip = 0.04 m) so the value is kept for the framing.
        /// </summary>
        public const float ModelClearance = 0.14f;

        /// <summary>
        /// Smallest allowed distance between the camera eye and any cockpit vertex when the rig
        /// is scaled down or the seat is slid forward. Kept at the value sized for the old 0.5 m
        /// shared near plane; the cockpit overlay camera now clips at 0.04 m
        /// (DriveCamera.CockpitOverlayNearClip), so this is no longer a clip guard.
        /// </summary>
        public const float EyeClearance = 0.56f;

        /// <summary>Model-space height of the carpet top (root-local Unity Y).</summary>
        public const float FloorLocalY = -0.79f;

        /// <summary>Vehicle root spawns this far above the sampled road surface (ModRuntime.EnterDrive).</summary>
        public const float SpawnGroundOffset = 0.12f;

        /// <summary>
        /// Lowest allowed gap between the carpet top and the road/terrain surface. Low eye anchors
        /// (the Sports-car has EyeLocal.y = 0.70 m) would otherwise put the -0.79 m floor almost at
        /// road height, so the world ground draws over the carpet inside the cabin.
        /// </summary>
        public const float MinFloorClearance = 0.24f;

        public GameObject Root;
        public Transform WheelSpin;
        /// <summary>Two/three-wheeler handlebar pivot; null for car cockpits.</summary>
        public Transform SteerPivot;
        /// <summary>Bicycle cycle-computer speed bar fill; null for other cockpits.</summary>
        public Transform SpeedBarFill;
        public float SpeedBarTrackWidth;
        /// <summary>True when this visual is a rider handlebar overlay instead of the car cabin.</summary>
        public bool IsRider;
        /// <summary>True when this visual is the simplified heavy-vehicle / rail cab overlay.</summary>
        public bool IsCab;
        /// <summary>Rotating steering-wheel transform on bus/truck cabs; null when the cab has no wheel.</summary>
        public Transform CabSteerWheel;
        public Transform SpeedNeedle;
        public Transform RpmNeedle;
        public float MaxSpeedKmh = 160f;
        public float IdleRpm = 800f;
        public float RedlineRpm = 6800f;
        public float BodyOffsetY;

        // Dial scales printed on the gauge faces (see make_textures.py in the cockpit project).
        public const float DialMaxSpeedKmh = 240f;
        public const float DialMaxRpm = 8000f;

        private ClusterLcdController m_lcd;

        // Mechanical needle response. The simulated speed/RPM stay exact (LCD and HUD unchanged);
        // only the two physical needles carry inertia, integrated once per rendered frame with a
        // closed-form critically damped spring (no allocations, frame-rate independent).
        private float m_speedNeedleAngle;
        private float m_speedNeedleVel;
        private float m_rpmNeedleAngle;
        private float m_rpmNeedleVel;
        private bool m_needlesReady;
        private const float SpeedNeedleSmoothTime = 0.06f;
        private const float TachRiseTime = 0.09f;
        private const float TachFallTime = 0.13f;
        private const float SpeedNeedleMaxRate = 600f;
        private const float TachNeedleMaxRate = 900f;

        internal void BindLcd(ClusterLcdController lcd)
        {
            m_lcd = lcd;
        }

        public void SetVisible(bool visible)
        {
            if (Root != null && Root.activeSelf != visible)
            {
                Root.SetActive(visible);
                // Re-entering the cockpit snaps the needles to the current readings instead of
                // sweeping across the dial from a stale angle.
                if (visible) m_needlesReady = false;
            }
        }

        public void UpdatePose(Vector3 eyeLocal, float bodyOffsetY, float cockpitScale, float seatOffsetX, float seatOffsetY, float seatOffsetZ, float cameraShakeX = 0f, float cameraShakeY = 0f)
        {
            BodyOffsetY = bodyOffsetY;
            if (Root == null) return;
            if (IsCab)
            {
                // Heavy-vehicle / rail cab overlay is authored around the driver eye and follows
                // the seat offsets directly (no near-plane scaling/lift).
                Root.transform.localPosition = new Vector3(
                    eyeLocal.x + seatOffsetX + cameraShakeX,
                    eyeLocal.y + bodyOffsetY + seatOffsetY + cameraShakeY,
                    eyeLocal.z + seatOffsetZ);
                Root.transform.localRotation = Quaternion.identity;
                Root.transform.localScale = Vector3.one;
                return;
            }
            if (IsRider)
            {
                // Rider cockpits stick to the handlebar physical position: never scaled toward the
                // near plane and never lifted like a car floor. Lateral/vertical seat offsets move
                // the camera within the tight cockpit, so the bars follow them exactly; a forward
                // seat offset carries the rig along to keep a constant distance from the eye, while
                // a backward offset leaves the rig ahead of the near plane.
                float followZ = Mathf.Max(0f, seatOffsetZ);
                Root.transform.localPosition = new Vector3(
                    eyeLocal.x + seatOffsetX + cameraShakeX,
                    eyeLocal.y + bodyOffsetY + seatOffsetY + cameraShakeY,
                    eyeLocal.z + followZ);
                Root.transform.localRotation = Quaternion.identity;
                Root.transform.localScale = Vector3.one;
                return;
            }
            // The cabin is authored around a fixed eye point: lateral / vertical / fore-aft seat
            // offset and camera shake move the whole rig with the eye instead of sliding the eye
            // through the dashboard, door trim or rear wall. Scaling down is allowed again
            // (0.65-1.4) and push below compensates by moving the rig forward.
            float sc = Mathf.Max(MinCockpitScale, cockpitScale);
            float push = ModelClearance + Mathf.Max(0f, EyeClearance * (1f - sc));
            float lift = CockpitLiftFor(eyeLocal, sc);
            Root.transform.localPosition = new Vector3(
                eyeLocal.x + seatOffsetX + cameraShakeX,
                eyeLocal.y + bodyOffsetY + lift + seatOffsetY + cameraShakeY,
                eyeLocal.z + seatOffsetZ + push);
            Root.transform.localRotation = Quaternion.identity;
            Root.transform.localScale = Vector3.one * sc;
        }

        /// <summary>
        /// Smallest cockpit scale offered in settings (1.0 is the authored original size).
        /// </summary>
        public const float MinCockpitScale = 0.65f;

        /// <summary>
        /// Vertical offset shared by the cockpit rig and the cockpit camera. Lifting both by the
        /// same amount leaves the view through the cabin unchanged while keeping the carpet above
        /// the road for low-slung vehicles (e.g. Sports-car, EyeLocal.y 0.70 m).
        /// </summary>
        public static float CockpitLiftFor(Vector3 eyeLocal, float cockpitScale)
        {
            float sc = Mathf.Max(MinCockpitScale, cockpitScale);
            float floorAboveGround = SpawnGroundOffset + eyeLocal.y + FloorLocalY * sc;
            return Mathf.Max(0f, MinFloorClearance - floorAboveGround);
        }

        public void UpdateGauges(float steerAngleRad, float speedKmh, float rpm)
        {
            UpdateGauges(steerAngleRad, speedKmh, rpm, "D1", Time.deltaTime);
        }

        public void UpdateGauges(float steerAngleRad, float speedKmh, float rpm, string gearText)
        {
            UpdateGauges(steerAngleRad, speedKmh, rpm, gearText, Time.deltaTime);
        }

        public void UpdateGauges(float steerAngleRad, float speedKmh, float rpm, string gearText, float dt)
        {
            if (!IsCab && !IsRider)
                CockpitBuilder.UpdateCenterScreen();
            if (IsCab)
            {
                if (m_lcd != null) m_lcd.Update(speedKmh, rpm, gearText);
                if (CabSteerWheel != null)
                {
                    // Bus/truck steering wheels turn through the same visual ratio as the car wheel
                    // and clamp only at extreme steering-angle settings to avoid an impossible spin.
                    float steerDeg = Mathf.Clamp(-steerAngleRad * Mathf.Rad2Deg * 10f, -480f, 480f);
                    CabSteerWheel.localRotation = Quaternion.Euler(0f, 0f, steerDeg);
                }
                return;
            }
            if (IsRider)
            {
                if (SteerPivot != null)
                {
                    // Handlebar turns around its steering column like the real front assembly;
                    // clamp only for visual sanity at extreme steering-angle settings.
                    float steerDeg = Mathf.Clamp(steerAngleRad * Mathf.Rad2Deg, -55f, 55f);
                    SteerPivot.localRotation = Quaternion.Euler(0f, steerDeg, 0f);
                }
                if (m_lcd != null) m_lcd.Update(speedKmh, rpm, gearText);
                if (SpeedBarFill != null && SpeedBarTrackWidth > 0.001f)
                {
                    float w = Mathf.Clamp01(Mathf.Abs(speedKmh) / Mathf.Max(10f, MaxSpeedKmh));
                    // The bar mesh is built centred on the track; scaling from the left edge makes
                    // the fill grow out of the track start while keeping its rounded tip corners.
                    Vector3 lp = SpeedBarFill.localPosition;
                    lp.x = -SpeedBarTrackWidth * 0.5f + SpeedBarTrackWidth * 0.5f * w;
                    SpeedBarFill.localPosition = lp;
                    Vector3 ls = SpeedBarFill.localScale;
                    ls.x = Mathf.Max(w, 0.0001f);
                    SpeedBarFill.localScale = ls;
                }
                return;
            }
            if (WheelSpin != null)
            {
                float steerDeg = -steerAngleRad * Mathf.Rad2Deg * 10f;
                WheelSpin.localEulerAngles = new Vector3(0f, 0f, steerDeg);
            }
            // Both needles sweep 270 degrees clockwise, starting at 225 deg (lower left) and
            // ending at -45 deg (lower right), matching the printed dial faces.
            float speedT = Mathf.Clamp01(Mathf.Abs(speedKmh) / DialMaxSpeedKmh);
            float rpmT = Mathf.Clamp01(rpm / DialMaxRpm);
            float speedTarget = 225f - 270f * speedT;
            float rpmTarget = 225f - 270f * rpmT;

            if (!m_needlesReady)
            {
                m_speedNeedleAngle = speedTarget;
                m_speedNeedleVel = 0f;
                m_rpmNeedleAngle = rpmTarget;
                m_rpmNeedleVel = 0f;
                m_needlesReady = true;
            }
            else if (dt > 0f)
            {
                StepNeedle(ref m_speedNeedleAngle, ref m_speedNeedleVel, speedTarget, dt,
                    SpeedNeedleSmoothTime, SpeedNeedleMaxRate);
                // Angle decreases as RPM rises: rising revs answer briskly, falling revs ease
                // back a little slower like a real engine hanging on the way down.
                float tachTime = rpmTarget < m_rpmNeedleAngle ? TachRiseTime : TachFallTime;
                StepNeedle(ref m_rpmNeedleAngle, ref m_rpmNeedleVel, rpmTarget, dt,
                    tachTime, TachNeedleMaxRate);
            }

            if (SpeedNeedle != null)
                SpeedNeedle.localEulerAngles = new Vector3(0f, 0f, m_speedNeedleAngle);
            if (RpmNeedle != null)
                RpmNeedle.localEulerAngles = new Vector3(0f, 0f, m_rpmNeedleAngle);
            if (m_lcd != null)
                m_lcd.Update(speedKmh, rpm, gearText);
        }

        // Exact step of a critically damped spring toward a (locally constant) target angle.
        // Closed form: no iteration, no per-frame allocation, identical motion at any frame rate.
        private static void StepNeedle(ref float angle, ref float velocity, float target, float dt,
            float smoothTime, float maxRateDegPerSec)
        {
            float omega = 2f / Mathf.Max(0.01f, smoothTime);
            float y = angle - target;
            float c2 = velocity + omega * y;
            float decay = Mathf.Exp(-omega * dt);
            float newY = (y + c2 * dt) * decay;
            float newV = (velocity - omega * c2 * dt) * decay;
            float newAngle = target + newY;

            // Rate cap protects against absurd kicks (e.g. teleporting targets); it never engages
            // for normal rev drops or braking sweeps.
            float maxDelta = maxRateDegPerSec * dt;
            float delta = newAngle - angle;
            if (delta > maxDelta)
            {
                newAngle = angle + maxDelta;
                newV = maxRateDegPerSec;
            }
            else if (delta < -maxDelta)
            {
                newAngle = angle - maxDelta;
                newV = -maxRateDegPerSec;
            }

            if (Mathf.Abs(target - newAngle) < 0.01f && Mathf.Abs(newV) < 0.05f)
            {
                newAngle = target;
                newV = 0f;
            }
            angle = newAngle;
            velocity = newV;
        }
    }

    internal static class CockpitBuilder
    {
        private const string ResourcePrefix = "CityHorizon.Cockpit.";

        // Studio-style lighting baked into per-vertex ramp coordinates so the cabin reads the
        // same at noon and midnight without depending on the game's outdoor lights/probes.
        private const float ShadeMin = 0.30f;
        private const float ShadeMax = 1.80f;
        private static readonly Vector3 KeyLightDir = new Vector3(-0.35f, 0.72f, -0.60f).normalized;
        private static readonly Vector3 FillLightDir = new Vector3(0.62f, 0.18f, -0.50f).normalized;

        private class MaterialDef
        {
            public string Name;
            public Color BaseColor;
            public float Metallic;
            public float Roughness;
            public Color Emission;
            public int TextureIndex;
            public Material UnityMaterial;
            public bool UseRamp;
            public bool FlatRamp;
            public float Gain = 1f;
            public float SpecStrength;
            public float SpecPower = 32f;
            public Texture2D RampTexture;
        }

        private class SubMeshDef
        {
            public int MaterialIndex;
            public Vector3[] Vertices;
            public Vector3[] Normals;
            public Vector2[] Uvs;
            public int[] Triangles;
        }

        private class GroupDef
        {
            public string Name;
            public Vector3 NodePosition;
            public Quaternion NodeRotation;
            public List<SubMeshDef> SubMeshes = new List<SubMeshDef>();
        }

        private static bool s_loaded;
        private static bool s_failed;
        private static MaterialDef[] s_materials;
        private static Texture2D[] s_textures;
        private static Dictionary<string, GroupDef> s_groups;
        private static ClusterLcdController s_lcd;
        private static CenterScreenClockController s_centerScreen;

        private struct TintEntry
        {
            public Material Mat;
            public string Property;
            public Color Base;
        }

        private static readonly List<TintEntry> s_tintedMaterials = new List<TintEntry>();
        // Bumped whenever a new lit cockpit material is registered so CockpitLighting can
        // apply the current lighting state to it immediately (including while its master
        // switch is off and the scale/tint values themselves are not changing).
        internal static int LightingRevision { get; private set; }

        /// <summary>
        /// Applies the shared cockpit lighting gain (exposure follow + sun-shadow dimming +
        /// baseline calibration + a subtle night street-lamp lift/tint, see CockpitLighting)
        /// to the lit car-cabin materials only. Textured displays and flat self-lit
        /// gauge/needle ramps are not registered here, so they keep their authored brightness
        /// at any exposure, in shadow and beside street lamps.
        /// </summary>
        public static void ApplyCockpitLighting(float scale, Color tint)
        {
            float s = Mathf.Clamp(scale, 0.05f, 4f);
            for (int i = 0; i < s_tintedMaterials.Count; i++)
            {
                TintEntry entry = s_tintedMaterials[i];
                if (entry.Mat == null || string.IsNullOrEmpty(entry.Property)) continue;
                try
                {
                    entry.Mat.SetColor(entry.Property, new Color(
                        entry.Base.r * s * tint.r,
                        entry.Base.g * s * tint.g,
                        entry.Base.b * s * tint.b,
                        entry.Base.a));
                }
                catch { }
            }
        }

        public static CockpitVisual Build(Transform vehicleRoot, VehicleSpec spec)
        {
            if (spec != null && spec.IsRail)
                return RiderCockpitBuilder.BuildRail(vehicleRoot, spec);
            if (spec != null && spec.Class == VehicleClass.Bus)
                return RiderCockpitBuilder.BuildBus(vehicleRoot, spec);
            if (spec != null && spec.IsHeavyVehicle)
                return RiderCockpitBuilder.BuildTruck(vehicleRoot, spec);
            if (spec != null && spec.IsRiderVehicle)
                return RiderCockpitBuilder.Build(vehicleRoot, spec);
            CockpitVisual vis = new CockpitVisual();
            GameObject root = new GameObject("CockpitOverlay");
            root.transform.SetParent(vehicleRoot, false);
            root.transform.localPosition = new Vector3(spec.EyeLocal.x,
                spec.EyeLocal.y + CockpitVisual.CockpitLiftFor(spec.EyeLocal, 1f), spec.EyeLocal.z);
            root.transform.localRotation = Quaternion.identity;
            vis.Root = root;
            vis.MaxSpeedKmh = spec.BaseMaxSpeed * 3.6f;
            vis.IdleRpm = spec.IdleRpm;
            vis.RedlineRpm = spec.RedlineRpm;

            EnsureAssets();
            if (s_groups == null)
                return vis;

            GroupDef staticGroup;
            if (s_groups.TryGetValue("root", out staticGroup))
                AttachSubMeshes(root.transform, "Cockpit", staticGroup.SubMeshes, Vector3.zero, Quaternion.identity);

            GroupDef wheelGroup;
            if (s_groups.TryGetValue("wheel", out wheelGroup))
            {
                GameObject pivot = new GameObject("WheelPivot");
                pivot.transform.SetParent(root.transform, false);
                pivot.transform.localPosition = wheelGroup.NodePosition;
                pivot.transform.localRotation = wheelGroup.NodeRotation;

                GameObject spin = new GameObject("WheelSpin");
                spin.transform.SetParent(pivot.transform, false);
                spin.transform.localPosition = Vector3.zero;
                spin.transform.localRotation = Quaternion.identity;
                AttachSubMeshes(spin.transform, "Wheel", wheelGroup.SubMeshes, wheelGroup.NodePosition, wheelGroup.NodeRotation);
                vis.WheelSpin = spin.transform;
            }

            GroupDef tachGroup;
            if (s_groups.TryGetValue("tach_needle", out tachGroup))
            {
                GameObject tach = new GameObject("TachNeedlePivot");
                tach.transform.SetParent(root.transform, false);
                tach.transform.localPosition = tachGroup.NodePosition;
                tach.transform.localRotation = tachGroup.NodeRotation;
                AttachSubMeshes(tach.transform, "TachNeedle", tachGroup.SubMeshes, Vector3.zero, Quaternion.identity);
                vis.RpmNeedle = tach.transform;
            }

            GroupDef speedGroup;
            if (s_groups.TryGetValue("speed_needle", out speedGroup))
            {
                GameObject speed = new GameObject("SpeedNeedlePivot");
                speed.transform.SetParent(root.transform, false);
                speed.transform.localPosition = speedGroup.NodePosition;
                speed.transform.localRotation = speedGroup.NodeRotation;
                AttachSubMeshes(speed.transform, "SpeedNeedle", speedGroup.SubMeshes, Vector3.zero, Quaternion.identity);
                vis.SpeedNeedle = speed.transform;
            }

            vis.BindLcd(s_lcd);
            if (s_lcd != null)
                s_lcd.UpdateFromCockpit(0f, spec.IdleRpm, "D1", true);
            UpdateCenterScreen(true);
            return vis;
        }

        private static void AttachSubMeshes(Transform parent, string prefix, List<SubMeshDef> list, Vector3 groupPos, Quaternion groupRot)
        {
            for (int i = 0; i < list.Count; i++)
            {
                SubMeshDef sm = list[i];
                MaterialDef md = s_materials[sm.MaterialIndex];
                GameObject go = new GameObject(prefix + "_" + md.Name);
                go.transform.SetParent(parent, false);
                go.transform.localPosition = Vector3.zero;
                go.transform.localRotation = Quaternion.identity;
                go.transform.localScale = Vector3.one;

                Mesh mesh = new Mesh();
                mesh.name = prefix + "_" + md.Name;
                mesh.vertices = sm.Vertices;
                mesh.normals = sm.Normals;
                if (md.UseRamp)
                    mesh.uv = BuildShadeUvs(sm, md, groupPos, groupRot);
                else
                    mesh.uv = sm.Uvs;
                mesh.triangles = sm.Triangles;
                mesh.RecalculateBounds();

                MeshFilter mf = go.AddComponent<MeshFilter>();
                mf.sharedMesh = mesh;
                MeshRenderer mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = md.UnityMaterial;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
                try { mr.lightProbeUsage = LightProbeUsage.Off; } catch { }
            }
        }

        private static Vector2[] BuildShadeUvs(SubMeshDef sm, MaterialDef md, Vector3 groupPos, Quaternion groupRot)
        {
            int n = sm.Vertices.Length;
            Vector2[] uvs = new Vector2[n];
            if (md.FlatRamp)
            {
                Vector2 mid = new Vector2(0.5f, 0.5f);
                for (int i = 0; i < n; i++) uvs[i] = mid;
                return uvs;
            }
            float range = ShadeMax - ShadeMin;
            for (int i = 0; i < n; i++)
            {
                Vector3 nr = groupRot * sm.Normals[i];
                float nl = nr.magnitude;
                if (nl > 1e-5f) nr /= nl;
                float key = Mathf.Max(0f, Vector3.Dot(nr, KeyLightDir));
                float fill = Mathf.Max(0f, Vector3.Dot(nr, FillLightDir));
                float shade = 0.56f + 0.70f * key + 0.32f * fill;
                if (md.SpecStrength > 0f)
                {
                    Vector3 pr = groupPos + groupRot * sm.Vertices[i];
                    Vector3 view = -pr;
                    float vl = view.magnitude;
                    if (vl > 1e-4f)
                    {
                        view /= vl;
                        Vector3 hv = KeyLightDir + view;
                        float hl = hv.magnitude;
                        if (hl > 1e-4f)
                        {
                            hv /= hl;
                            float s = Mathf.Pow(Mathf.Max(0f, Vector3.Dot(nr, hv)), md.SpecPower);
                            shade += md.SpecStrength * s;
                        }
                    }
                }
                float u = Mathf.Clamp01((shade - ShadeMin) / range);
                uvs[i] = new Vector2(u, 0.5f);
            }
            return uvs;
        }

        private static void EnsureAssets()
        {
            if (s_loaded || s_failed) return;
            try
            {
                s_lcd = new ClusterLcdController(512, 344);
                s_centerScreen = new CenterScreenClockController(512, 288);
                LoadEmbeddedCockpit();
                s_loaded = true;
                CHLog.Info("Cockpit asset loaded: " + s_materials.Length + " materials, " + s_groups.Count + " groups");
            }
            catch (Exception e)
            {
                s_failed = true;
                CHLog.Error("Cockpit asset load failed", e);
            }
        }

        internal static void UpdateCenterScreen(bool force = false)
        {
            if (s_centerScreen != null)
                s_centerScreen.Update(force);
        }

        /// <summary>Redraws the centre screen immediately after the time source is switched.</summary>
        internal static void RefreshCenterScreen()
        {
            if (s_centerScreen != null)
                s_centerScreen.Update(true);
        }

        private static void LoadEmbeddedCockpit()
        {
            System.Reflection.Assembly asm = typeof(CockpitBuilder).Assembly;
            using (Stream stream = asm.GetManifestResourceStream(ResourcePrefix + "cockpit.bin"))
            {
                if (stream == null)
                    throw new Exception("missing embedded cockpit.bin");

                using (BinaryReader br = new BinaryReader(stream, Encoding.UTF8))
                {
                    byte[] magic = br.ReadBytes(4);
                    if (magic.Length != 4 || magic[0] != (byte)'C' || magic[1] != (byte)'H' || magic[2] != (byte)'C' || magic[3] != (byte)'K')
                        throw new Exception("bad cockpit magic");
                    int version = br.ReadInt32();
                    if (version != 1)
                        throw new Exception("unsupported cockpit version " + version);

                    int matCount = br.ReadInt32();
                    MaterialDef[] mats = new MaterialDef[matCount];
                    for (int i = 0; i < matCount; i++)
                    {
                        MaterialDef m = new MaterialDef();
                        m.Name = ReadUtf8(br);
                        m.BaseColor = new Color(br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
                        m.Metallic = br.ReadSingle();
                        m.Roughness = br.ReadSingle();
                        m.Emission = new Color(br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), 1f);
                        m.TextureIndex = br.ReadInt32();
                        mats[i] = m;
                    }

                    int texCount = br.ReadInt32();
                    s_textures = new Texture2D[texCount];
                    for (int i = 0; i < texCount; i++)
                    {
                        string texName = ReadUtf8(br);
                        s_textures[i] = LoadEmbeddedTexture(asm, texName);
                    }

                    // Register the shared dynamic textures as the cluster LCD and centre screen.
                    int lcdTexIndex = -1;
                    int centerTexIndex = -1;
                    for (int i = 0; i < matCount; i++)
                    {
                        if (mats[i].Name == "CH_ClusterLCD")
                            lcdTexIndex = mats[i].TextureIndex;
                        else if (mats[i].Name == "CH_CenterScreen")
                            centerTexIndex = mats[i].TextureIndex;
                    }
                    if (lcdTexIndex >= 0 && lcdTexIndex < s_textures.Length)
                        s_textures[lcdTexIndex] = s_lcd.Texture;
                    if (centerTexIndex >= 0 && centerTexIndex < s_textures.Length && s_centerScreen != null)
                        s_textures[centerTexIndex] = s_centerScreen.Texture;

                    for (int i = 0; i < matCount; i++)
                        mats[i].UnityMaterial = BuildMaterial(mats[i]);

                    s_materials = mats;

                    s_groups = new Dictionary<string, GroupDef>();
                    int groupCount = br.ReadInt32();
                    for (int g = 0; g < groupCount; g++)
                    {
                        GroupDef gd = new GroupDef();
                        gd.Name = ReadUtf8(br);
                        gd.NodePosition = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
                        gd.NodeRotation = new Quaternion(br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
                        int subCount = br.ReadInt32();
                        for (int s = 0; s < subCount; s++)
                        {
                            SubMeshDef sm = new SubMeshDef();
                            sm.MaterialIndex = br.ReadInt32();
                            int vc = br.ReadInt32();
                            int tc = br.ReadInt32();
                            sm.Vertices = new Vector3[vc];
                            sm.Normals = new Vector3[vc];
                            sm.Uvs = new Vector2[vc];
                            const float invPos = 1f / 16000f;
                            const float invNorm = 1f / 127f;
                            const float invUv = 1f / 65535f;
                            for (int v = 0; v < vc; v++)
                            {
                                short qx = br.ReadInt16();
                                short qy = br.ReadInt16();
                                short qz = br.ReadInt16();
                                sbyte nx = br.ReadSByte();
                                sbyte ny = br.ReadSByte();
                                sbyte nz = br.ReadSByte();
                                ushort u = br.ReadUInt16();
                                ushort vv = br.ReadUInt16();
                                sm.Vertices[v] = new Vector3(qx * invPos, qy * invPos, qz * invPos);
                                sm.Normals[v] = new Vector3(nx * invNorm, ny * invNorm, nz * invNorm);
                                sm.Uvs[v] = new Vector2(u * invUv, vv * invUv);
                            }
                            int indexCount = tc * 3;
                            sm.Triangles = new int[indexCount];
                            for (int t = 0; t < indexCount; t++)
                                sm.Triangles[t] = br.ReadUInt16();
                            gd.SubMeshes.Add(sm);
                        }
                        s_groups[gd.Name] = gd;
                    }
                }
            }
        }

        private static string ReadUtf8(BinaryReader br)
        {
            int len = br.ReadInt32();
            byte[] bytes = br.ReadBytes(len);
            return Encoding.UTF8.GetString(bytes);
        }

        private static Texture2D LoadEmbeddedTexture(System.Reflection.Assembly asm, string filename)
        {
            using (Stream stream = asm.GetManifestResourceStream(ResourcePrefix + filename))
            {
                if (stream == null)
                    throw new Exception("missing embedded cockpit texture " + filename);
                byte[] data = new byte[stream.Length];
                int read = 0;
                while (read < data.Length)
                {
                    int n = stream.Read(data, read, data.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                tex.name = filename;
                if (!tex.LoadImage(data))
                    throw new Exception("failed to decode cockpit texture " + filename);
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Bilinear;
                tex.anisoLevel = 4;
                return tex;
            }
        }

        private static Shader FindShader(string name, string fallback)
        {
            Shader sh = null;
            try { sh = Shader.Find(name); } catch { }
            if (sh == null)
            {
                try { sh = Shader.Find(fallback); } catch { }
            }
            if (sh == null)
            {
                try { sh = Shader.Find("Diffuse"); } catch { }
            }
            return sh;
        }

        private static float LinearToSrgb(float c)
        {
            if (c <= 0f) return 0f;
            if (c >= 1f) return 1f;
            if (c <= 0.0031308f) return 12.92f * c;
            return 1.055f * Mathf.Pow(c, 1f / 2.4f) - 0.055f;
        }

        private static Color32 EncodeSrgb(Color linear)
        {
            return new Color32(
                (byte)Mathf.Clamp(Mathf.RoundToInt(LinearToSrgb(linear.r) * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(LinearToSrgb(linear.g) * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(LinearToSrgb(linear.b) * 255f), 0, 255),
                255);
        }

        private static void ConfigureRamp(MaterialDef m)
        {
            m.UseRamp = true;
            float emitMax = Mathf.Max(m.Emission.r, Mathf.Max(m.Emission.g, m.Emission.b));
            if (emitMax > 0.001f)
            {
                // LEDs and needles stay at their authored colour; no studio shading.
                m.FlatRamp = true;
                m.Gain = 1f;
                m.SpecStrength = 0f;
                return;
            }

            switch (m.Name)
            {
                // Gains are calibrated for the particle pass (Custom/Particles/Alpha Tested) at the
                // default theme exposure (DayNightProperties.m_Exposure = 1). CockpitLighting
                // applies a soft exposure follow, sun-shadow dimming and a small baseline
                // reduction to the material tint before the overlay renders.
                case "CH_RoofFabric": m.Gain = 3.6f; break;
                case "CH_Pillar": m.Gain = 2.8f; break;
                case "CH_Carpet": m.Gain = 2.4f; break;
                case "CH_DashUpper": m.Gain = 2.6f; break;
                case "CH_DashLower": m.Gain = 3.0f; break;
                case "CH_Leather": m.Gain = 3.8f; break;
                case "CH_Rubber": m.Gain = 2.8f; break;
                case "CH_SoftBlack": m.Gain = 3.1f; break;
                case "CH_PianoBlack": m.Gain = 3.2f; m.SpecStrength = 0.30f; m.SpecPower = 96f; break;
                case "CH_HubPad": m.Gain = 3.5f; m.SpecStrength = 0.05f; m.SpecPower = 40f; break;
                case "CH_KeyPad": m.Gain = 3.0f; break;
                case "CH_SpokeFascia": m.Gain = 3.0f; m.SpecStrength = 0.04f; m.SpecPower = 45f; break;
                case "CH_WheelArm": m.Gain = 3.2f; break;
                case "CH_PodBlack": m.Gain = 2.8f; break;
                case "CH_StalkSatin": m.Gain = 3.2f; m.SpecStrength = 0.10f; m.SpecPower = 64f; break;
                case "CH_SeamThread": m.Gain = 0.75f; break;
                case "CH_WheelSatin": m.Gain = 0.64f; m.SpecStrength = 0.22f; m.SpecPower = 22f; break;
                case "CH_SatinAlu": m.Gain = 0.44f; m.SpecStrength = 0.16f; m.SpecPower = 24f; break;
                case "CH_SatinBrushed": m.Gain = 0.78f; m.SpecStrength = 0.10f; m.SpecPower = 26f; break;
                case "CH_DarkMetal": m.Gain = 2.8f; m.SpecStrength = 0.16f; m.SpecPower = 24f; break;
                case "CH_VentSlat": m.Gain = 1.05f; m.SpecStrength = 0.03f; m.SpecPower = 32f; break;
                case "CH_RollerDark": m.Gain = 2.9f; m.SpecStrength = 0.22f; m.SpecPower = 24f; break;
                default: m.Gain = 2.8f; break;
            }
        }

        private static Texture2D BuildRampTexture(MaterialDef m)
        {
            const int w = 64;
            const int h = 2;
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.name = "CockpitRamp_" + m.Name;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.anisoLevel = 0;
            Color32[] px = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    Color32 c;
                    if (m.FlatRamp)
                    {
                        c = EncodeSrgb(m.BaseColor);
                    }
                    else
                    {
                        float t = x / (float)(w - 1);
                        float shade = ShadeMin + (ShadeMax - ShadeMin) * t;
                        float k = m.Gain * shade;
                        c = EncodeSrgb(new Color(m.BaseColor.r * k, m.BaseColor.g * k, m.BaseColor.b * k, 1f));
                    }
                    px[y * w + x] = c;
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, false);
            return tex;
        }

        private static Material BuildMaterial(MaterialDef m)
        {
            bool textured = m.TextureIndex >= 0 && m.TextureIndex < s_textures.Length && s_textures[m.TextureIndex] != null;
            Texture2D tex = textured ? s_textures[m.TextureIndex] : null;

            if (textured)
            {
                // Self-lit displays, gauges and mirror: the artwork is shown directly so it stays
                // crisp regardless of the city's time-of-day lighting.
                Shader unlit = FindShader("Unlit/Transparent", "Diffuse");
                Material um = unlit != null ? new Material(unlit) : new Material(Shader.Find("Diffuse"));
                um.name = m.Name;
                um.mainTexture = tex;
                if (um.HasProperty("_MainTex")) um.SetTexture("_MainTex", tex);
                return um;
            }

            // Body panels: an opaque, depth-writing pass. Unlit/Transparent lacks ZWrite and
            // sorts by object centre (which let dash panels paint over the gauges); the game's
            // alpha-tested particle pass writes depth and samples the baked ramp. Lighting factor
            // 0.62 keeps most of the scene lighting response while leaving a modest self-lit
            // fraction in the shader: direct sun/sky still brightens the cabin by day, but night
            // and deep shade stay readable instead of crushing to pure black.
            ConfigureRamp(m);
            m.RampTexture = BuildRampTexture(m);
            Shader matShader = FindShader("Custom/Particles/Alpha Tested", "Legacy Shaders/Diffuse");
            Material mat = matShader != null ? new Material(matShader) : new Material(Shader.Find("Diffuse"));
            mat.name = m.Name;
            mat.mainTexture = m.RampTexture;
            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", m.RampTexture);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
            if (mat.HasProperty("_TintColor")) mat.SetColor("_TintColor", Color.white);
            if (mat.HasProperty("_Lighting")) mat.SetFloat("_Lighting", 0.62f);
            string tintProp = mat.HasProperty("_TintColor") ? "_TintColor" : (mat.HasProperty("_Color") ? "_Color" : null);
            if (tintProp != null && !m.FlatRamp)
            {
                TintEntry entry = new TintEntry();
                entry.Mat = mat;
                entry.Property = tintProp;
                entry.Base = Color.white;
                s_tintedMaterials.Add(entry);
                LightingRevision++;
            }
            return mat;
        }
    }

    /// <summary>
    /// Renders the instrument cluster's centre digital display (speed + gear + clock).
    /// Shared across cockpit rebuilds; redraws only when the displayed values change.
    /// </summary>
    internal class ClusterLcdController
    {
        public Texture2D Texture { get; private set; }
        private readonly int m_w;
        private readonly int m_h;
        private readonly Color32[] m_bg;
        private readonly Color32[] m_pixels;
        private int m_lastSpeed = -1;
        private int m_lastMinute = -1;
        private string m_lastGear = "";
        private float m_lastDrawTime = -10f;
        private bool m_rider;
        private bool m_bicycle;
        private float m_riderMaxKmh = 240f;

        private static Dictionary<char, string[]> s_glyphs;

        public ClusterLcdController(int w, int h) : this(w, h, false, 240f, false) { }

        public ClusterLcdController(int w, int h, bool rider, float maxKmh, bool bicycle)
        {
            m_w = w;
            m_h = h;
            m_rider = rider;
            m_bicycle = bicycle;
            m_riderMaxKmh = Mathf.Max(10f, maxKmh);
            m_pixels = new Color32[w * h];
            m_bg = new Color32[w * h];
            EnsureGlyphs();
            BuildBackground();
            Texture = new Texture2D(w, h, TextureFormat.RGBA32, false);
            Texture.name = rider ? "CityHorizonRiderLCD" : "CityHorizonClusterLCD";
            Texture.wrapMode = TextureWrapMode.Clamp;
            Texture.filterMode = FilterMode.Bilinear;
            Texture.anisoLevel = 4;
            if (rider) Redraw(0, "", 0, 0f);
            else Redraw(0, "D1", 0, 0f);
        }

        /// <summary>Re-targets the shared rider cluster when switching between scooter and trike.</summary>
        public void SetRiderContext(float maxKmh, bool bicycle)
        {
            float kmh = Mathf.Max(10f, maxKmh);
            if (Mathf.Abs(kmh - m_riderMaxKmh) > 0.5f || bicycle != m_bicycle)
            {
                m_riderMaxKmh = kmh;
                m_bicycle = bicycle;
                m_lastSpeed = -1;
            }
        }

        public void Update(float speedKmh, float rpm, string gearText)
        {
            UpdateFromCockpit(speedKmh, rpm, gearText, false);
        }

        public void UpdateFromCockpit(float speedKmh, float rpm, string gearText, bool force)
        {
            int speed = Mathf.Clamp(Mathf.RoundToInt(Mathf.Abs(speedKmh)), 0, 999);
            string gear = string.IsNullOrEmpty(gearText) ? "D1" : gearText;
            int minute = CockpitClock.MinuteOfDay;
            if (!force && speed == m_lastSpeed && gear == m_lastGear && minute == m_lastMinute)
                return;
            float now = Time.realtimeSinceStartup;
            if (!force && now - m_lastDrawTime < 0.05f)
                return;
            Redraw(speed, gear, minute, rpm);
        }

        private void BuildBackground()
        {
            for (int y = 0; y < m_h; y++)
            {
                float t = y / (float)(m_h - 1);
                byte r = (byte)Mathf.RoundToInt(Mathf.Lerp(9f, 4f, t));
                byte g = (byte)Mathf.RoundToInt(Mathf.Lerp(15f, 7f, t));
                byte b = (byte)Mathf.RoundToInt(Mathf.Lerp(19f, 10f, t));
                Color32 c = new Color32(r, g, b, 255);
                int row = (m_h - 1 - y) * m_w;
                for (int x = 0; x < m_w; x++) m_bg[row + x] = c;
            }
        }

        private void Redraw(int speed, string gear, int minute, float rpm)
        {
            m_lastSpeed = speed;
            m_lastGear = gear;
            m_lastMinute = minute;
            m_lastDrawTime = Time.realtimeSinceStartup;

            Array.Copy(m_bg, m_pixels, m_bg.Length);
            if (m_rider)
            {
                DrawRiderCluster(speed, minute, rpm);
                Texture.SetPixels32(m_pixels);
                Texture.Apply(false);
                return;
            }

            Color32 cyan = new Color32(126, 222, 250, 255);
            Color32 white = new Color32(237, 243, 246, 255);
            Color32 soft = new Color32(168, 190, 201, 255);
            Color32 muted = new Color32(118, 142, 154, 255);
            Color32 dim = new Color32(58, 82, 94, 255);
            Color32 line = new Color32(42, 84, 98, 255);
            Color32 track = new Color32(28, 46, 55, 255);

            // The screen is only about 160 px wide on a 1440p display, so the layout is kept to
            // a few large elements: clock on top, huge gear on the left, huge speed on the right.
            const int left = 24;
            int right = m_w - 24;

            // Top row: brand + clock
            DrawText("CITY HORIZON", left, 18, 3, 1, new Color32(126, 158, 174, 255));
            string clock = (minute / 60).ToString("00") + ":" + (minute % 60).ToString("00");
            DrawTextRight(clock, right, 18, 3, 1, soft);
            FillRect(left, 50, m_w - 48, 3, line);
            FillRect(left, 50, 118, 3, cyan);

            // Left column: gear
            DrawText("GEAR", left, 78, 3, 1, muted);
            DrawText(gear, left - 2, 118, 15, 1, cyan);

            // Divider
            FillRect(214, 76, 3, 188, new Color32(30, 58, 70, 255));

            // Right column: speed (leading zeros are dimmed)
            DrawText("SPEED", 238, 78, 3, 1, muted);
            string sp = speed.ToString("000");
            int digits = speed >= 100 ? 3 : (speed >= 10 ? 2 : 1);
            const int scale = 16;
            const int adv = (5 + 1) * scale;
            int totalW = 3 * adv - scale;
            int sx = right - totalW;
            int sy = 110;
            for (int i = 0; i < 3; i++)
            {
                bool active = i >= 3 - digits;
                DrawGlyph(sp[i], sx + i * adv, sy, scale, 1, active ? white : dim);
            }
            DrawTextRight("km/h", right, 232, 3, 1, soft);

            // Bottom speed bar
            float ratio = Mathf.Clamp01(speed / 240f);
            FillRect(left, 296, m_w - 48, 10, track);
            int fillW = Mathf.RoundToInt((m_w - 48) * ratio);
            if (fillW > 0)
                FillRect(left, 296, fillW, 10, ratio > 0.82f ? new Color32(229, 165, 75, 255) : cyan);

            Texture.SetPixels32(m_pixels);
            Texture.Apply(false);
        }

        private void DrawRiderCluster(int speed, int minute, float rpm)
        {
            Color32 cyan = new Color32(126, 222, 250, 255);
            Color32 white = new Color32(237, 243, 246, 255);
            Color32 soft = new Color32(168, 190, 201, 255);
            Color32 muted = new Color32(118, 142, 154, 255);
            Color32 dim = new Color32(58, 82, 94, 255);
            Color32 line = new Color32(42, 84, 98, 255);
            Color32 track = new Color32(28, 46, 55, 255);

            const int left = 24;
            int right = m_w - 24;

            // Header: brand + clock, same typographic language as the car cluster.
            DrawText("CITY HORIZON", left, 18, 3, 1, new Color32(126, 158, 174, 255));
            string clock = (minute / 60).ToString("00") + ":" + (minute % 60).ToString("00");
            DrawTextRight(clock, right, 18, 3, 1, soft);
            FillRect(left, 50, m_w - 48, 3, line);
            FillRect(left, 50, 118, 3, cyan);

            // Secondary line: rider-appropriate telemetry instead of a meaningless gear for a
            // single-speed scooter/bicycle.
            string teleLabel = m_bicycle ? "CADENCE" : "MOTOR";
            int rpmInt = Mathf.Clamp(Mathf.RoundToInt(rpm), 0, 9999);
            string teleValue = rpmInt.ToString("0000");
            DrawText(teleLabel, left, 68, 3, 1, muted);
            DrawTextRight(teleValue, right, 68, 3, 1, rpmInt > 0 ? cyan : dim);

            // Large central speed readout.
            string sp = speed.ToString("000");
            int digits = speed >= 100 ? 3 : (speed >= 10 ? 2 : 1);
            const int scale = 20;
            int adv = (5 + 1) * scale;
            int totalW = 3 * adv - scale;
            int sx = (m_w - totalW) / 2;
            const int sy = 112;
            for (int i = 0; i < 3; i++)
            {
                bool active = i >= 3 - digits;
                DrawGlyph(sp[i], sx + i * adv, sy, scale, 1, active ? white : dim);
            }
            DrawText("KM/H", left, 252, 3, 1, soft);

            // Full-width speed bar scaled to this vehicle's real top speed.
            float ratio = Mathf.Clamp01(speed / Mathf.Max(10f, m_riderMaxKmh));
            FillRect(left, 296, m_w - 48, 10, track);
            int fillW = Mathf.RoundToInt((m_w - 48) * ratio);
            if (fillW > 0)
                FillRect(left, 296, fillW, 10, ratio > 0.82f ? new Color32(229, 165, 75, 255) : cyan);
        }

        private void FillRect(int x, int y, int w, int h, Color32 c)
        {
            int x0 = Mathf.Max(0, x);
            int y0 = Mathf.Max(0, y);
            int x1 = Mathf.Min(m_w, x + w);
            int y1 = Mathf.Min(m_h, y + h);
            for (int yy = y0; yy < y1; yy++)
            {
                int row = (m_h - 1 - yy) * m_w;
                for (int xx = x0; xx < x1; xx++)
                    m_pixels[row + xx] = c;
            }
        }

        private void DrawGlyph(char ch, int x, int y, int scale, int spacing, Color32 c)
        {
            string[] rows;
            if (!TryGetGlyph(ch, out rows))
                return;
            for (int gy = 0; gy < 7; gy++)
            {
                string row = rows[gy];
                for (int gx = 0; gx < 5; gx++)
                {
                    if (row[gx] == '1' || row[gx] == '#')
                        FillRect(x + gx * scale, y + gy * scale, scale, scale, c);
                }
            }
        }

        private int MeasureText(string text, int scale, int spacing)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return text.Length * (5 + spacing) * scale - spacing * scale;
        }

        private void DrawText(string text, int x, int y, int scale, int spacing, Color32 c)
        {
            int adv = (5 + spacing) * scale;
            for (int i = 0; i < text.Length; i++)
                DrawGlyph(char.ToUpperInvariant(text[i]), x + i * adv, y, scale, spacing, c);
        }

        private void DrawTextRight(string text, int rightX, int y, int scale, int spacing, Color32 c)
        {
            int w = MeasureText(text, scale, spacing);
            DrawText(text, rightX - w, y, scale, spacing, c);
        }

        internal static bool TryGetGlyph(char ch, out string[] rows)
        {
            EnsureGlyphs();
            return s_glyphs.TryGetValue(ch, out rows);
        }

        private static void EnsureGlyphs()
        {
            if (s_glyphs != null) return;
            s_glyphs = new Dictionary<char, string[]>();
            Add('0', "01110", "10001", "10011", "10101", "11001", "10001", "01110");
            Add('1', "00100", "01100", "00100", "00100", "00100", "00100", "01110");
            Add('2', "01110", "10001", "00001", "00010", "00100", "01000", "11111");
            Add('3', "11110", "00001", "00001", "01110", "00001", "00001", "11110");
            Add('4', "00010", "00110", "01010", "10010", "11111", "00010", "00010");
            Add('5', "11111", "10000", "10000", "11110", "00001", "00001", "11110");
            Add('6', "01110", "10000", "10000", "11110", "10001", "10001", "01110");
            Add('7', "11111", "00001", "00010", "00100", "01000", "01000", "01000");
            Add('8', "01110", "10001", "10001", "01110", "10001", "10001", "01110");
            Add('9', "01110", "10001", "10001", "01111", "00001", "00001", "01110");
            Add('A', "01110", "10001", "10001", "11111", "10001", "10001", "10001");
            Add('B', "11110", "10001", "10001", "11110", "10001", "10001", "11110");
            Add('C', "01110", "10001", "10000", "10000", "10000", "10001", "01110");
            Add('D', "11110", "10001", "10001", "10001", "10001", "10001", "11110");
            Add('E', "11111", "10000", "10000", "11110", "10000", "10000", "11111");
            Add('F', "11111", "10000", "10000", "11110", "10000", "10000", "10000");
            Add('G', "01110", "10001", "10000", "10111", "10001", "10001", "01111");
            Add('H', "10001", "10001", "10001", "11111", "10001", "10001", "10001");
            Add('I', "01110", "00100", "00100", "00100", "00100", "00100", "01110");
            Add('J', "00111", "00010", "00010", "00010", "00010", "10010", "01100");
            Add('K', "10001", "10010", "10100", "11000", "10100", "10010", "10001");
            Add('L', "10000", "10000", "10000", "10000", "10000", "10000", "11111");
            Add('M', "10001", "11011", "10101", "10101", "10001", "10001", "10001");
            Add('N', "10001", "11001", "10101", "10011", "10001", "10001", "10001");
            Add('O', "01110", "10001", "10001", "10001", "10001", "10001", "01110");
            Add('P', "11110", "10001", "10001", "11110", "10000", "10000", "10000");
            Add('Q', "01110", "10001", "10001", "10001", "10101", "10010", "01101");
            Add('R', "11110", "10001", "10001", "11110", "10100", "10010", "10001");
            Add('S', "01111", "10000", "10000", "01110", "00001", "00001", "11110");
            Add('T', "11111", "00100", "00100", "00100", "00100", "00100", "00100");
            Add('U', "10001", "10001", "10001", "10001", "10001", "10001", "01110");
            Add('V', "10001", "10001", "10001", "10001", "10001", "01010", "00100");
            Add('W', "10001", "10001", "10001", "10101", "10101", "11011", "10001");
            Add('X', "10001", "10001", "01010", "00100", "01010", "10001", "10001");
            Add('Y', "10001", "10001", "01010", "00100", "00100", "00100", "00100");
            Add('Z', "11111", "00001", "00010", "00100", "01000", "10000", "11111");
            Add('/', "00001", "00010", "00010", "00100", "01000", "01000", "10000");
            Add(':', "00000", "00100", "00100", "00000", "00100", "00100", "00000");
            Add('.', "00000", "00000", "00000", "00000", "00000", "01100", "01100");
            Add('-', "00000", "00000", "00000", "11111", "00000", "00000", "00000");
            Add(' ', "00000", "00000", "00000", "00000", "00000", "00000", "00000");
        }

        private static void Add(char c, string r0, string r1, string r2, string r3, string r4, string r5, string r6)
        {
            s_glyphs[c] = new string[] { r0, r1, r2, r3, r4, r5, r6 };
        }
    }
}