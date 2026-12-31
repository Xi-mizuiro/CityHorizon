using System;
using System.Collections.Generic;
using ColossalFramework;
using UnityEngine;
using UnityEngine.Rendering;

namespace CityHorizon
{
    /// <summary>
    /// Draws the player's vehicle. When the prefab uses the stock vehicle shader
    /// (Custom/Vehicles/Vehicle/Default or /Train), an isolated material copy of that shader is
    /// drawn through Graphics.DrawMesh + MaterialPropertyBlock so the original _ACIMap lamps,
    /// day/night response, brake/turn lights and emergency flashes work exactly like vanilla
    /// traffic. A Standard paint material remains as fallback (unusual/modded shaders) and for
    /// the exit fade. Road vehicles split the prefab mesh once (WheelRigBuilder) into a chassis
    /// mesh and up to four wheel meshes; because the wheels are animated on the CPU, the stock
    /// shader is fed a neutral tyre state so it does not deform them a second time. Rail
    /// vehicles draw the whole consist: the driven head plus every passenger/cargo car
    /// positioned along the track, each with its own prefab mesh, paint and light state.
    /// </summary>
    public class VehicleMeshRenderer : MonoBehaviour
    {
        private static readonly int IdColor = Shader.PropertyToID("_Color");
        private static readonly int IdColorV1 = Shader.PropertyToID("_ColorV1");
        private static readonly int IdColorV2 = Shader.PropertyToID("_ColorV2");
        private static readonly int IdColorV3 = Shader.PropertyToID("_ColorV3");
        private static readonly int IdLightState = Shader.PropertyToID("_LightState");
        private static readonly int IdTyreMatrix = Shader.PropertyToID("_TyreMatrix");
        private static readonly int IdTyrePosition = Shader.PropertyToID("_TyrePosition");
        private static readonly int IdTyreLocation = Shader.PropertyToID("_TyreLocation");
        private static readonly int IdSimulationTime = Shader.PropertyToID("_SimulationTime");
        // While the city simulation is paused the stock shader still reads the (frozen)
        // _SimulationTime global for emergency strobes, and vanilla turn signals advance on
        // m_currentFrameIndex. When PauseLightsActive is on, these trackers let both keep a
        // continuous real-time phase from the moment the pause began.
        private static bool s_pauseClockValid;
        private static bool s_simPaused;
        private static float s_pauseSimTimeAtStart;
        private static float s_pauseRealTimeAtStart;
        private static uint s_pauseFrameAtStart;
        private static float s_pausedTimeOffset;
        private static uint s_pausedFrameOffset;
        private static readonly Vector4[] kEmptyTyreArray = new Vector4[]
        {
            new Vector4(0f, 0f, 0f, 1f)
        };

        private VehicleInfo m_info;
        private IDriveVehicle m_vehicle;
        private RailVehicle m_railVehicle;
        private Material m_material;
        private Material m_stockMaterial;
        private Mesh m_mesh;
        private bool m_ready;
        private Color m_baseColor = Color.white;
        private readonly MaterialPropertyBlock m_block = new MaterialPropertyBlock();
        private int m_blinkDir;     // -1 left, +1 right, 0 none
        private float m_blinkHold;  // seconds the selected side stays latched after steering centres

        // Rail consist rendering
        private VehicleInfo[] m_carInfos;
        private Mesh[] m_carMeshes;
        private Material[] m_carMats;
        private Material[] m_carStockMats;
        private Vector4[][] m_carTyres;
        private Vector4[] m_tyres;
        private Color[] m_carColors;
        private Vector3[] m_carOffsets;
        private Mesh[] m_fadeCarMeshes;
        private Material[] m_fadeCarMats;
        private static Shader s_fadeShader;
        private Shader m_fadeShader;

        // Exit fade-out
        private bool m_fading;
        private float m_fadeT;
        private float m_fadeDuration = 0.55f;
        private Material m_fadeMaterial;
        private Mesh m_fadeWhole;
        private Mesh m_fadeBody;
        private readonly Mesh[] m_fadeWheels = new Mesh[4];

        private WheelMeshRig m_rig;
        private readonly float[] m_wheelRestDy = new float[4];

        public void Setup(VehicleInfo info, IDriveVehicle vehicle, int paintChannel = 0)
        {
            m_info = info;
            m_vehicle = vehicle;
            m_railVehicle = vehicle as RailVehicle;
            try
            {
                if (info == null || info.m_mesh == null) return;
                m_mesh = info.m_mesh;
                paintChannel = VehiclePaint.ClampChannel(info, paintChannel);
                m_material = CreatePaintMaterial(info, "CityHorizonVehiclePaint", paintChannel, out m_baseColor);
                if (m_material == null)
                {
                    Shader fallback = Shader.Find("Sprites/Default");
                    if (fallback == null) fallback = Shader.Find("Diffuse");
                    m_material = new Material(fallback);
                    m_material.name = "CityHorizonVehiclePaint";
                    m_baseColor = Color.white;
                }
                m_stockMaterial = CreateStockVehicleMaterial(info, "CityHorizonVehicleStock");
                m_tyres = GetTyreArray(info);
                m_blinkDir = 0;
                m_blinkHold = 0f;
                m_ready = true;

                if (m_railVehicle != null)
                {
                    SetupRailConsist(info, paintChannel);
                    int stockCars = 0;
                    if (m_carStockMats != null)
                        for (int i = 0; i < m_carStockMats.Length; i++)
                            if (m_carStockMats[i] != null) stockCars++;
                    CHLog.Info(string.Format("Rail renderer ready: cars={0}, sub={1}, readable={2}, stockShaders={3}/{0}",
                        m_carMeshes != null ? m_carMeshes.Length : 0, m_mesh.subMeshCount, m_mesh.isReadable, stockCars));
                    return;
                }

                // Wheel rig: chassis + wheels split from the single prefab mesh.
                m_rig = null;
                try
                {
                    if (vehicle != null && vehicle.Spec != null)
                    {
                        m_rig = WheelRigBuilder.Split(m_mesh, vehicle.Spec, true);
                        if (m_rig != null)
                        {
                            int wc = vehicle.WheelCount;
                            float restY = float.MinValue;
                            for (int i = 0; i < wc; i++)
                                restY = Mathf.Max(restY, vehicle.Spec.WheelLocal[i].y);
                            if (restY == float.MinValue) restY = 0f;
                            for (int i = 0; i < wc; i++)
                                m_wheelRestDy[i] = restY - vehicle.Spec.WheelLocal[i].y;
                            Texture hubTex = null;
                            try { if (m_material != null) hubTex = m_material.mainTexture; } catch { }
                            WheelHubAligner.Align(m_rig, wc, hubTex, true);
                        }
                    }
                }
                catch (Exception re)
                {
                    m_rig = null;
                    CHLog.Warn("Wheel rig setup failed: " + re.Message);
                }

                string tyres = "";
                try
                {
                    if (info.m_generatedInfo != null && info.m_generatedInfo.m_tyres != null)
                    {
                        for (int i = 0; i < info.m_generatedInfo.m_tyres.Length; i++)
                        {
                            Vector4 t = info.m_generatedInfo.m_tyres[i];
                            tyres += string.Format("({0:F2},{1:F2},{2:F2},r{3:F2})", t.x, t.y, t.z, t.w);
                        }
                    }
                }
                catch { }
                CHLog.Info(string.Format("Vehicle renderer ready: verts={0}, tris={1}, sub={2}, readable={3}, color={4}, tyres={5}, rig={6}, shader={7}",
                    m_mesh.vertexCount, m_mesh.triangles.Length / 3, m_mesh.subMeshCount, m_mesh.isReadable,
                    m_baseColor, tyres, m_rig != null ? "yes" : "no",
                    m_stockMaterial != null ? m_stockMaterial.shader.name : "Standard fallback"));
            }
            catch (Exception e)
            {
                CHLog.Error("VehicleMeshRenderer.Setup failed", e);
                m_ready = false;
            }
        }

        private static Vector4[] GetTyreArray(VehicleInfo info)
        {
            try
            {
                if (info != null && info.m_generatedInfo != null)
                {
                    Vector4[] tyres = info.m_generatedInfo.m_tyres;
                    if (tyres != null && tyres.Length > 0) return tyres;
                }
            }
            catch { }
            return kEmptyTyreArray;
        }

        private static Material CreateStockVehicleMaterial(VehicleInfo info, string name)
        {
            try
            {
                if (info == null || info.m_material == null || info.m_material.shader == null) return null;
                Shader srcShader = info.m_material.shader;
                string shaderName = srcShader.name;
                if (shaderName != "Custom/Vehicles/Vehicle/Default" && shaderName != "Custom/Vehicles/Vehicle/Train")
                    return null;
                if (!srcShader.isSupported) return null;
                Material mat = new Material(info.m_material);
                mat.name = name;
                // We always submit one draw per mesh through Graphics.DrawMesh, never the
                // batched instancing path; make sure a stray keyword cannot select it.
                mat.DisableKeyword("MULTI_INSTANCE");
                return mat;
            }
            catch (Exception e)
            {
                CHLog.Warn("Stock vehicle material clone failed: " + e.Message);
                return null;
            }
        }

        private static Material CreatePaintMaterial(VehicleInfo info, string name, int paintChannel, out Color paintColor)
        {
            Shader sh = Shader.Find("Standard");
            if (sh == null) sh = Shader.Find("Diffuse");
            if (sh == null) sh = Shader.Find("Sprites/Default");
            Material mat = new Material(sh);
            mat.name = name;
            Color c = Color.white;
            try
            {
                if (info != null) c = VehiclePaint.ColorForChannel(info, paintChannel);
                c.a = 1f;
            }
            catch { }
            Texture tex = null;
            try { if (info != null && info.m_material != null) tex = info.m_material.mainTexture; } catch { }
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", c);
            try { mat.color = c; } catch { }
            if (tex != null && mat.HasProperty("_MainTex")) mat.mainTexture = tex;
            if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.42f);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0.05f);
            paintColor = c;
            return mat;
        }

        private void SetupRailConsist(VehicleInfo head, int paintChannel)
        {
            List<VehicleInfo> infos = new List<VehicleInfo>();
            int n = m_railVehicle != null ? m_railVehicle.CarCount : 0;
            for (int i = 0; i < n; i++)
            {
                VehicleInfo ci = m_railVehicle.CarInfo(i);
                if (ci != null) infos.Add(ci);
            }
            if (infos.Count == 0) infos.Add(head);
            m_carInfos = infos.ToArray();
            m_carMeshes = new Mesh[m_carInfos.Length];
            m_carMats = new Material[m_carInfos.Length];
            m_carStockMats = new Material[m_carInfos.Length];
            m_carTyres = new Vector4[m_carInfos.Length][];
            m_carColors = new Color[m_carInfos.Length];
            m_carOffsets = new Vector3[m_carInfos.Length];
            for (int i = 0; i < m_carInfos.Length; i++)
            {
                VehicleInfo ci = m_carInfos[i];
                m_carMeshes[i] = (ci != null && ci.m_mesh != null) ? ci.m_mesh : m_mesh;
                m_carOffsets[i] = RailConsist.MeshOffset(ci);
                if (i == 0)
                {
                    m_carMats[i] = m_material;
                    m_carStockMats[i] = m_stockMaterial;
                    m_carTyres[i] = m_tyres ?? kEmptyTyreArray;
                    m_carColors[i] = m_baseColor;
                }
                else
                {
                    Color cc;
                    // Each car takes the same factory colour index from its own palette, so a
                    // multi-car livery keeps the differences between its cars (like vanilla).
                    m_carMats[i] = CreatePaintMaterial(ci, "CityHorizonRailCar" + i, paintChannel, out cc);
                    m_carStockMats[i] = CreateStockVehicleMaterial(ci, "CityHorizonRailCarStock" + i);
                    m_carTyres[i] = GetTyreArray(ci);
                    m_carColors[i] = cc;
                }
            }
        }

        /// <summary>
        /// Switches the vehicle to a dedicated alpha-blended material and starts a smooth fade-out.
        /// </summary>
        public void BeginFadeOut(float duration)
        {
            if (!m_ready || m_material == null) return;
            try
            {
                if (m_fadeMaterial == null)
                {
                    if (m_fadeShader == null) m_fadeShader = s_fadeShader;
                    if (m_fadeShader == null)
                    {
                        string[] candidates = new string[]
                        {
                            "Legacy Shaders/Transparent/Diffuse",
                            "Transparent/Diffuse",
                            "Legacy Shaders/Transparent/Specular",
                            "Legacy Shaders/Particles/Alpha Blended",
                            "Sprites/Default",
                            "UI/Default"
                        };
                        for (int i = 0; i < candidates.Length && m_fadeShader == null; i++)
                            m_fadeShader = Shader.Find(candidates[i]);
                        if (m_fadeShader != null) s_fadeShader = m_fadeShader;
                    }
                    if (m_fadeShader == null)
                    {
                        CHLog.Warn("Vehicle fade skipped: no transparent shader available.");
                        return;
                    }
                    m_fadeMaterial = new Material(m_fadeShader);
                    m_fadeMaterial.name = "CityHorizonVehicleFade";
                    Texture tex = null;
                    try { if (m_material.HasProperty("_MainTex")) tex = m_material.mainTexture; } catch { }
                    if (tex != null && m_fadeMaterial.HasProperty("_MainTex")) m_fadeMaterial.mainTexture = tex;
                    Color c = m_baseColor; c.a = 1f;
                    if (m_fadeMaterial.HasProperty("_Color")) m_fadeMaterial.SetColor("_Color", c);
                    try { m_fadeMaterial.color = c; } catch { }
                    m_fadeMaterial.renderQueue = 3000;
                    CHLog.Info("Vehicle fade material: " + m_fadeShader.name);
                    if (m_railVehicle != null && m_carMats != null)
                    {
                        m_fadeCarMats = new Material[m_carMats.Length];
                        for (int i = 0; i < m_carMats.Length; i++)
                        {
                            if (i == 0 || m_carMats[i] == m_material)
                            {
                                m_fadeCarMats[i] = m_fadeMaterial;
                                continue;
                            }
                            Material fm = new Material(m_fadeShader);
                            fm.name = "CityHorizonRailFade" + i;
                            Texture ct = null;
                            try { if (m_carMats[i] != null && m_carMats[i].HasProperty("_MainTex")) ct = m_carMats[i].mainTexture; } catch { }
                            if (ct != null && fm.HasProperty("_MainTex")) fm.mainTexture = ct;
                            Color cc = m_carColors != null && i < m_carColors.Length ? m_carColors[i] : Color.white;
                            cc.a = 1f;
                            if (fm.HasProperty("_Color")) fm.SetColor("_Color", cc);
                            try { fm.color = cc; } catch { }
                            fm.renderQueue = 3000;
                            m_fadeCarMats[i] = fm;
                        }
                    }
                }
                EnsureFadeMeshes();
                m_fading = true;
                m_fadeT = 0f;
                m_fadeDuration = Mathf.Max(0.05f, duration);
            }
            catch (Exception e) { CHLog.Warn("Vehicle fade setup failed: " + e.Message); }
        }

        /// <summary>
        /// The fallback transparent shader (Sprites/Default) multiplies vertex colours, which on
        /// CS vehicle meshes carry paint/tint data and turn the car dark blue. Build fade copies
        /// with neutral white vertex colours so the fade matches the normal paint colour.
        /// </summary>
        private void EnsureFadeMeshes()
        {
            if (m_railVehicle != null)
            {
                if (m_fadeCarMeshes == null) m_fadeCarMeshes = new Mesh[m_carMeshes.Length];
                for (int i = 0; i < m_carMeshes.Length; i++)
                    if (m_fadeCarMeshes[i] == null) m_fadeCarMeshes[i] = MakeFadeMesh(m_carMeshes[i]);
                return;
            }
            if (m_rig != null)
            {
                if (m_fadeBody == null && m_rig.Body != null) m_fadeBody = MakeFadeMesh(m_rig.Body);
                int wc = m_vehicle != null ? m_vehicle.WheelCount : 4;
                for (int i = 0; i < wc; i++)
                    if (m_fadeWheels[i] == null && m_rig.Wheels[i] != null) m_fadeWheels[i] = MakeFadeMesh(m_rig.Wheels[i]);
            }
            else if (m_fadeWhole == null && m_mesh != null)
            {
                m_fadeWhole = MakeFadeMesh(m_mesh);
            }
        }

        private static Mesh MakeFadeMesh(Mesh src)
        {
            try
            {
                Mesh copy = Instantiate(src);
                copy.name = src.name + "_fade";
                Color[] cols = src.colors;
                if (cols != null && cols.Length > 0)
                {
                    for (int i = 0; i < cols.Length; i++) cols[i] = Color.white;
                    copy.colors = cols;
                }
                return copy;
            }
            catch
            {
                return src;
            }
        }

        /// <summary>Advances the fade. Returns false once it has finished.</summary>
        public bool AdvanceFade(float dt)
        {
            if (!m_fading) return false;
            m_fadeT += Mathf.Clamp(dt, 0f, 0.1f) / m_fadeDuration;
            float t = Mathf.Clamp01(m_fadeT);
            float alpha = 1f - (t * t * (3f - 2f * t));
            try
            {
                if (m_fadeCarMats != null)
                {
                    for (int i = 0; i < m_fadeCarMats.Length; i++)
                    {
                        Material fm = m_fadeCarMats[i];
                        if (fm == null) continue;
                        Color cc = m_carColors != null && i < m_carColors.Length ? m_carColors[i] : m_baseColor;
                        cc.a = alpha;
                        if (fm.HasProperty("_Color")) fm.SetColor("_Color", cc);
                        try { fm.color = cc; } catch { }
                    }
                }
                else
                {
                    Material mat = m_fadeMaterial != null ? m_fadeMaterial : m_material;
                    if (mat != null)
                    {
                        Color c = m_baseColor; c.a = alpha;
                        if (mat.HasProperty("_Color")) mat.SetColor("_Color", c);
                        try { mat.color = c; } catch { }
                    }
                }
            }
            catch { }
            return m_fadeT < 1f;
        }

        /// <summary>
        /// Fills the shared property block for one stock-shader draw. The stock vehicle shader
        /// reads _Color (alpha = emergency blink state), _LightState (head / brake-tail / left /
        /// right indicators), and the _Tyre* inputs for its vertex tyre animation. Our CPU wheel
        /// rig already rolls, steers and suspends every wheel, so the tyre animation inputs are
        /// neutralised (identity matrix, zero travel/steer). The prefab's real _TyreLocation
        /// table MUST be passed: the split wheel meshes keep the original vertex wheel masks and
        /// the shader indexes this array to locate each wheel; an empty/dummy table collapses
        /// every wheel except the one index that happens to read a valid entry.
        /// </summary>
        private void ApplyStockBlock(VehicleInfo info, Vector4[] tyres, Color color, Vector4 lightState, bool emergencyFlash,
            bool overrideSimTime = false, float simTimeOverride = 0f)
        {
            m_block.Clear();
            color.a = emergencyFlash ? 10f : 0f;
            m_block.SetColor(IdColor, color);
            m_block.SetVector(IdLightState, lightState);
            if (overrideSimTime) m_block.SetVector(IdSimulationTime, BuildSimulationTimeVector(simTimeOverride));
            m_block.SetMatrix(IdTyreMatrix, Matrix4x4.identity);
            m_block.SetVector(IdTyrePosition, Vector4.zero);
            m_block.SetVectorArray(IdTyreLocation, (tyres != null && tyres.Length > 0) ? tyres : kEmptyTyreArray);
            if (info != null && info.m_hasFourColorChannels)
            {
                m_block.SetColor(IdColorV1, info.m_color1);
                m_block.SetColor(IdColorV2, info.m_color2);
                m_block.SetColor(IdColorV3, info.m_color3);
            }
        }

        private void EmitMesh(Mesh mesh, Matrix4x4 matrix, Material fallbackMat, Material stockMat)
        {
            if (mesh == null) return;
            if (stockMat != null)
                Graphics.DrawMesh(mesh, matrix, stockMat, 0, null, 0, m_block);
            else if (fallbackMat != null)
                Graphics.DrawMesh(mesh, matrix, fallbackMat, 0);
        }

        private static Vector4 BuildSimulationTimeVector(float t)
        {
            t = Mathf.Repeat(t, 60f);
            return new Vector4(t, t / 60f, t * (float)Math.PI * 2f, t * (float)Math.PI / 30f);
        }

        private void Update()
        {
            RefreshPauseClock();
        }

        private static float PauseElapsedSeconds()
        {
            return Mathf.Max(0f, Time.unscaledTime - s_pauseRealTimeAtStart);
        }

        private static uint PauseElapsedFrames()
        {
            float fixedStep = Mathf.Max(0.001f, Time.fixedDeltaTime);
            return (uint)(PauseElapsedSeconds() / fixedStep);
        }

        private static void RefreshPauseClock()
        {
            SimulationManager sim = null;
            try { sim = Singleton<SimulationManager>.instance; } catch { }
            bool paused = sim != null && (sim.SimulationPaused || sim.ForcedSimulationPaused);
            if (paused)
            {
                if (!s_pauseClockValid || !s_simPaused)
                {
                    s_pauseSimTimeAtStart = sim.m_simulationTimer;
                    s_pauseRealTimeAtStart = Time.unscaledTime;
                    s_pauseFrameAtStart = sim.m_currentFrameIndex;
                }
            }
            else if (s_pauseClockValid && s_simPaused)
            {
                // Just resumed: fold the paused span into offsets so real-time phases keep
                // running seamlessly instead of jumping back to the frozen simulation time.
                s_pausedTimeOffset += PauseElapsedSeconds();
                s_pausedFrameOffset += PauseElapsedFrames();
            }
            s_simPaused = paused;
            s_pauseClockValid = true;
        }

        private static float ContinuousSimulationTimer()
        {
            float t;
            if (s_simPaused && s_pauseClockValid)
            {
                t = s_pauseSimTimeAtStart + PauseElapsedSeconds();
            }
            else
            {
                SimulationManager sim = null;
                try { sim = Singleton<SimulationManager>.instance; } catch { }
                t = sim != null ? sim.m_simulationTimer : 0f;
            }
            return s_pausedTimeOffset + t;
        }

        private static bool BlinkPhaseOn(bool pauseLightsActive)
        {
            try
            {
                SimulationManager sim = Singleton<SimulationManager>.instance;
                if (sim != null)
                {
                    if (pauseLightsActive)
                    {
                        uint frame = s_simPaused
                            ? s_pauseFrameAtStart + s_pausedFrameOffset + PauseElapsedFrames()
                            : sim.m_currentFrameIndex + s_pausedFrameOffset;
                        return (frame & 0x10u) != 0u;
                    }
                    return (sim.m_currentFrameIndex & 0x10u) != 0u;
                }
            }
            catch { }
            return (Time.frameCount & 0x10) != 0;
        }

        /// <summary>
        /// Vanilla CarAI light state: x = headlights (5), y = tail lamps (0.5, or 5 while
        /// braking), z = left indicator, w = right indicator (5 while the blink phase is on).
        /// Turn indicators follow a deliberate steering input while rolling, hold briefly as the
        /// wheel returns to centre (prevents flicker), and use the game's simulation-frame blink
        /// phase so the cadence matches vanilla traffic. Positive steering input turns right.
        /// </summary>
        private Vector4 ComputeRoadLightState(bool pauseLightsActive)
        {
            Vector4 state = new Vector4(5f, 0.5f, 0f, 0f);
            PlayerVehicle car = m_vehicle as PlayerVehicle;
            if (car == null) return state;

            state.y = car.BrakeLightOn ? 5f : 0.5f;

            const float steerOn = 0.30f;
            const float steerOff = 0.12f;
            const float holdSeconds = 0.22f;
            const float movingThreshold = 0.35f;

            float dt = Mathf.Clamp(Time.deltaTime, 0f, 0.05f);
            bool moving = Mathf.Abs(car.ForwardSpeed) > movingThreshold;
            float steer = car.SteerInput;
            if (!moving)
            {
                m_blinkDir = 0;
                m_blinkHold = 0f;
            }
            else if (steer > steerOn)
            {
                m_blinkDir = 1;
                m_blinkHold = holdSeconds;
            }
            else if (steer < -steerOn)
            {
                m_blinkDir = -1;
                m_blinkHold = holdSeconds;
            }
            else if (m_blinkDir != 0)
            {
                // Steering past the release band in the OPPOSITE direction must cancel the old
                // side immediately; otherwise a shallow counter-steer (0.12..0.30) could keep
                // blinking the previous side until the hold timer runs out and resets.
                bool opposite = (m_blinkDir > 0 && steer < -steerOff) || (m_blinkDir < 0 && steer > steerOff);
                if (opposite)
                {
                    m_blinkDir = 0;
                    m_blinkHold = 0f;
                }
                else if (Mathf.Abs(steer) > steerOff)
                {
                    m_blinkHold = holdSeconds;
                }
                else
                {
                    m_blinkHold -= dt;
                    if (m_blinkHold <= 0f) m_blinkDir = 0;
                }
            }

            if (m_blinkDir != 0 && BlinkPhaseOn(pauseLightsActive))
            {
                if (m_blinkDir > 0) state.w = 5f;
                else state.z = 5f;
            }
            return state;
        }

        /// <summary>
        /// Collects the exact mesh + world matrices currently drawn for this vehicle (rig body
        /// and animated wheel parts for road cars, every consist car for rail). Used by the
        /// motion-blur car silhouette mask so its outline matches what is on screen, including
        /// wheel steering, spin and suspension offsets.
        /// </summary>
        public void CollectMaskDraws(List<Mesh> meshes, List<Matrix4x4> matrices)
        {
            if (!m_ready || meshes == null || matrices == null) return;
            if (m_railVehicle != null)
            {
                if (m_carMeshes == null) return;
                for (int i = 0; i < m_carMeshes.Length; i++)
                {
                    Mesh mesh = m_carMeshes[i];
                    if (mesh == null) continue;
                    Vector3 pos;
                    Quaternion rot;
                    if (!m_railVehicle.GetCarPose(i, out pos, out rot)) continue;
                    Matrix4x4 m = Matrix4x4.TRS(pos, rot, Vector3.one);
                    if (m_carOffsets != null && i < m_carOffsets.Length)
                        m = m * Matrix4x4.Translate(m_carOffsets[i]);
                    meshes.Add(mesh);
                    matrices.Add(m);
                }
                return;
            }

            if (m_mesh == null) return;
            Vector3 rpos = transform.position;
            Quaternion rrot = transform.rotation;
            float bodyY = m_vehicle != null ? m_vehicle.BodyOffsetY : 0f;
            Matrix4x4 rootM = Matrix4x4.TRS(rpos, rrot, Vector3.one);
            if (m_rig == null)
            {
                meshes.Add(m_mesh);
                matrices.Add(rootM * Matrix4x4.Translate(new Vector3(0f, bodyY, 0f)));
                return;
            }

            if (m_rig.Body != null)
            {
                meshes.Add(m_rig.Body);
                matrices.Add(rootM * Matrix4x4.Translate(new Vector3(0f, bodyY, 0f)));
            }
            int wc = m_vehicle != null ? m_vehicle.WheelCount : 4;
            for (int i = 0; i < wc; i++)
            {
                if (!m_rig.HasWheel[i] || m_rig.Wheels[i] == null) continue;
                float comp = m_vehicle != null ? m_vehicle.WheelCompression(i) : bodyY;
                float dy = comp + m_wheelRestDy[i];
                float spinDeg = m_vehicle != null ? m_vehicle.WheelSpinAngle(i) * Mathf.Rad2Deg : 0f;
                float steerDeg = 0f;
                if (m_vehicle != null && m_vehicle.Spec != null && m_vehicle.Spec.IsFront[i])
                    steerDeg = m_vehicle.SteerAngle * Mathf.Rad2Deg;
                Quaternion localRot = Quaternion.Euler(0f, steerDeg, 0f) * Quaternion.Euler(spinDeg, 0f, 0f);
                Vector3 pivot = m_rig.Pivot[i];
                Matrix4x4 localM = Matrix4x4.Translate(new Vector3(0f, dy, 0f))
                    * Matrix4x4.TRS(pivot, localRot, Vector3.one)
                    * Matrix4x4.Translate(-pivot);
                meshes.Add(m_rig.Wheels[i]);
                matrices.Add(rootM * localM);
            }
        }

        public void Draw(Camera cam)
        {
            if (!m_ready || m_mesh == null || m_material == null) return;
            try
            {
                if (m_railVehicle != null)
                {
                    DrawRail();
                    return;
                }
                RefreshPauseClock();
                Vector3 pos = transform.position;
                Quaternion rot = transform.rotation;
                float bodyY = m_vehicle != null ? m_vehicle.BodyOffsetY : 0f;
                Matrix4x4 rootM = Matrix4x4.TRS(pos, rot, Vector3.one);
                bool useFade = m_fading && m_fadeMaterial != null;
                ModSettings settings = m_vehicle != null ? m_vehicle.Settings : null;
                bool lightsOn = settings == null || settings.VehicleStockLights;
                bool pauseLightsActive = settings == null || settings.PauseLightsActive;
                bool useStock = !m_fading && m_stockMaterial != null;
                Material mat = useFade ? m_fadeMaterial : m_material;
                Material stockMat = null;
                if (useStock)
                {
                    bool emergency = lightsOn && m_vehicle != null && m_vehicle.Spec != null
                        && m_vehicle.Spec.EmergencyKind != EmergencyVehicleKind.None;
                    Vector4 lightState = lightsOn ? ComputeRoadLightState(pauseLightsActive) : Vector4.zero;
                    // Vanilla freezes _SimulationTime with the city; feed our continuous per-draw
                    // time so emergency strobes keep their exact shader cadence while paused and
                    // carry straight on after resuming.
                    bool overrideSimTime = emergency && pauseLightsActive;
                    ApplyStockBlock(m_info, m_tyres, m_baseColor, lightState, emergency,
                        overrideSimTime, overrideSimTime ? ContinuousSimulationTimer() : 0f);
                    stockMat = m_stockMaterial;
                }

                if (m_rig == null)
                {
                    Matrix4x4 whole = rootM * Matrix4x4.Translate(new Vector3(0f, bodyY, 0f));
                    Mesh mesh = (m_fading && m_fadeWhole != null) ? m_fadeWhole : m_mesh;
                    EmitMesh(mesh, whole, mat, stockMat);
                    return;
                }

                // Chassis rides on the averaged suspension sag.
                Matrix4x4 bodyM = rootM * Matrix4x4.Translate(new Vector3(0f, bodyY, 0f));
                Mesh bodyMesh = (m_fading && m_fadeBody != null) ? m_fadeBody : m_rig.Body;
                EmitMesh(bodyMesh, bodyM, mat, stockMat);

                // Wheels: each wheel follows its own spring travel, rolls with road speed and the
                // front axle follows the steering angle. The stock shader is told not to run its
                // own vertex tyre animation, so these CPU transforms are the only wheel motion.
                int wc = m_vehicle != null ? m_vehicle.WheelCount : 4;
                for (int i = 0; i < wc; i++)
                {
                    if (!m_rig.HasWheel[i] || m_rig.Wheels[i] == null) continue;
                    float comp = m_vehicle != null ? m_vehicle.WheelCompression(i) : bodyY;
                    float dy = comp + m_wheelRestDy[i];
                    float spinDeg = m_vehicle != null ? m_vehicle.WheelSpinAngle(i) * Mathf.Rad2Deg : 0f;
                    float steerDeg = 0f;
                    if (m_vehicle != null && m_vehicle.Spec != null && m_vehicle.Spec.IsFront[i])
                        steerDeg = m_vehicle.SteerAngle * Mathf.Rad2Deg;
                    Quaternion localRot = Quaternion.Euler(0f, steerDeg, 0f) * Quaternion.Euler(spinDeg, 0f, 0f);
                    Vector3 pivot = m_rig.Pivot[i];
                    Matrix4x4 localM = Matrix4x4.Translate(new Vector3(0f, dy, 0f))
                        * Matrix4x4.TRS(pivot, localRot, Vector3.one)
                        * Matrix4x4.Translate(-pivot);
                    Mesh wheelMesh = (m_fading && m_fadeWheels[i] != null) ? m_fadeWheels[i] : m_rig.Wheels[i];
                    EmitMesh(wheelMesh, rootM * localM, mat, stockMat);
                }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("VehicleMeshRenderer.Draw", e);
                m_ready = false;
            }
        }

        private void DrawRail()
        {
            if (m_carMeshes == null) return;
            int n = m_carMeshes.Length;
            bool fade = m_fading && m_fadeMaterial != null;
            bool lightsOn = m_vehicle == null || m_vehicle.Settings == null || m_vehicle.Settings.VehicleStockLights;
            // Vanilla TrainAI: x = forward headlights, y = rear tail lamps; a reversed train
            // swaps the two, and an inverted car (mounted facing backwards, e.g. a tail cab)
            // swaps them again so the white lamp always leads and the red lamp always trails.
            bool reversed = m_railVehicle != null && m_railVehicle.IsReversing;
            Vector4 railBase = new Vector4(reversed ? 0f : 5f, reversed ? 5f : 0f, 0f, 0f);
            for (int i = 0; i < n; i++)
            {
                Mesh mesh = fade && m_fadeCarMeshes != null && i < m_fadeCarMeshes.Length && m_fadeCarMeshes[i] != null
                    ? m_fadeCarMeshes[i] : m_carMeshes[i];
                if (mesh == null) continue;
                Vector3 pos;
                Quaternion rot;
                if (!m_railVehicle.GetCarPose(i, out pos, out rot)) continue;
                Material mat = fade
                    ? ((m_fadeCarMats != null && i < m_fadeCarMats.Length && m_fadeCarMats[i] != null)
                        ? m_fadeCarMats[i] : m_fadeMaterial)
                    : (m_carMats != null && i < m_carMats.Length ? m_carMats[i] : m_material);
                if (mat == null) mat = m_material;
                Material stockMat = (!fade && m_carStockMats != null && i < m_carStockMats.Length)
                    ? m_carStockMats[i] : null;
                if (stockMat != null)
                {
                    VehicleInfo ci = (m_carInfos != null && i < m_carInfos.Length) ? m_carInfos[i] : m_info;
                    Color cc = (m_carColors != null && i < m_carColors.Length) ? m_carColors[i] : m_baseColor;
                    Vector4 lightState = Vector4.zero;
                    if (lightsOn)
                    {
                        lightState = railBase;
                        if (m_railVehicle.CarInverted(i))
                        {
                            float tmp = lightState.x;
                            lightState.x = lightState.y;
                            lightState.y = tmp;
                        }
                    }
                    ApplyStockBlock(ci, (m_carTyres != null && i < m_carTyres.Length) ? m_carTyres[i] : null, cc, lightState, false);
                }
                Matrix4x4 m = Matrix4x4.TRS(pos, rot, Vector3.one);
                if (m_carOffsets != null && i < m_carOffsets.Length)
                    m = m * Matrix4x4.Translate(m_carOffsets[i]);
                EmitMesh(mesh, m, mat, stockMat);
            }
        }

        private void OnDestroy()
        {
            try
            {
                if (m_rig != null)
                {
                    if (m_rig.Body != null) Destroy(m_rig.Body);
                    for (int i = 0; i < 4; i++)
                        if (m_rig.Wheels[i] != null) Destroy(m_rig.Wheels[i]);
                    m_rig = null;
                }
                if (m_fadeWhole != null && m_fadeWhole != m_mesh) Destroy(m_fadeWhole);
                if (m_fadeBody != null && (m_rig == null || m_fadeBody != m_mesh)) Destroy(m_fadeBody);
                for (int i = 0; i < 4; i++)
                    if (m_fadeWheels[i] != null) Destroy(m_fadeWheels[i]);
                if (m_carMats != null)
                {
                    for (int i = 0; i < m_carMats.Length; i++)
                        if (m_carMats[i] != null && m_carMats[i] != m_material) Destroy(m_carMats[i]);
                }
                if (m_carStockMats != null)
                {
                    for (int i = 0; i < m_carStockMats.Length; i++)
                        if (m_carStockMats[i] != null && m_carStockMats[i] != m_stockMaterial) Destroy(m_carStockMats[i]);
                    m_carStockMats = null;
                }
                if (m_stockMaterial != null) Destroy(m_stockMaterial);
                if (m_fadeCarMeshes != null)
                {
                    for (int i = 0; i < m_fadeCarMeshes.Length; i++)
                        if (m_fadeCarMeshes[i] != null && (m_carMeshes == null || i >= m_carMeshes.Length || m_fadeCarMeshes[i] != m_carMeshes[i]))
                            Destroy(m_fadeCarMeshes[i]);
                }
                if (m_material != null) Destroy(m_material);
                if (m_fadeCarMats != null)
                {
                    for (int i = 0; i < m_fadeCarMats.Length; i++)
                        if (m_fadeCarMats[i] != null && m_fadeCarMats[i] != m_fadeMaterial)
                            Destroy(m_fadeCarMats[i]);
                    m_fadeCarMats = null;
                }
                if (m_fadeMaterial != null) Destroy(m_fadeMaterial);
            }
            catch { }
        }
    }
}