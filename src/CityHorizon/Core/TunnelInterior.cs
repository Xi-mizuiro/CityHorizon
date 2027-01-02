using System;
using System.Collections.Generic;
using System.Reflection;
using ColossalFramework;
using ColossalFramework.Math;
using ICities;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Runtime tunnel interior renderer for Cities: Skylines 1.
    ///
    /// Adapted from Tunnel View by wayne0926 (MIT, https://github.com/wayne0926/cities-skylines-mods):
    /// the shell/floor mesh generation, lining texture and tunnel lamp code originate there. This
    /// version is integrated into City Horizon without Harmony:
    ///   * the vanilla tunnel prefabs get an inside shell + floor (generated in memory),
    ///   * a tunnel family is revealed when the camera is underground (as Tunnel View does) OR
    ///     when one of that family's portals is actually in the camera view near the camera, so
    ///     an approaching player sees the lit tunnel instead of the closed black mouth cap,
    ///   * only revealed families pay for rendering; the visibility toggle is per family (slope
    ///     prefab) instead of global,
    ///   * when seen from outside the lining materials are tinted down so the interior does not
    ///     glow at daylight brightness, and lamps are drawn from IRenderableManager.EndRendering
    ///     (the same point in the render loop where Tunnel View's Harmony prefix ran),
    ///   * underground vehicles are shown with their normal material while revealed (the game's
    ///     ghost material is swapped out temporarily rather than Harmony-patching RenderInstance).
    ///
    /// The generated segments/meshes are deliberately named "* inside*" / "* floor*" so
    /// Strip() can recover from a crashed session and City Horizon's CPU road-surface sampling
    /// can ignore them (see IsGeneratedMesh).
    /// </summary>
    internal static class TunnelInterior
    {
        // ---- tuning ---------------------------------------------------------------
        private const float Deep = -32f;                 // tunnel segment mesh runs z = -32..32
        private const float Far = 700f;                  // LOD distance of revealed shells (Tunnel View's value)
        private const float Street = -0.5f;              // camera below terrain by this much = underground
        private const float LampEvery = 18f;
        private const float LampPower = 2.2f;
        private const float LampRange = 17f;
        private const float LampReach = 220f;
        private const float LampGlow = 1f;
        private const float DarkTo = .9f;                // ambient multiplier when inside (1 - .9 = 10 %)

        private const float PortalRange = 320f;          // reveal a portal when this close and in view
        private const float PortalHold = 0.35f;          // keep a revealed family open after it leaves view
        private const float PortalScanInterval = 0.1f;   // portal scan throttling
        private const float InsideHold = 0.5f;           // keep all shells after leaving a tunnel
        private const float PortalTint = 0.3f;           // diffuse tint while viewed from outside (day)

        private static bool s_hooksRegistered;
        private static bool s_built;
        private static bool s_levelLoaded;
        private static bool s_anyVisible;
        private static bool s_inside;
        private static float s_insideHoldUntil = -1f;
        private static float s_nextPortalScan;
        private static float s_tintK = -1f;
        private static float s_nextLodRetry;
        private static int s_roadLayer = -1;
        private static int s_underLayer = -1;
        private static int s_idColor;
        private static int s_idIndex;
        private static int s_idDay;

        private sealed class Family
        {
            public NetInfo Tunnel;
            public NetInfo Slope;
            public NetInfo.Segment[] Seg0;
            public NetInfo.Node[] Node0;
            public bool Direct0;
            public NetInfo.ConnectGroup Groups0;
            public float Half;
            public float Height;
            public bool Road;
            public bool Visible;
            public float PortalSeen = -999f;
            public readonly List<NetInfo.Segment> AddedSegs = new List<NetInfo.Segment>();
            public readonly List<NetInfo.Node> AddedNodes = new List<NetInfo.Node>();
            public readonly List<Mouth> Mouths = new List<Mouth>();
        }

        private sealed class Mouth
        {
            public NetInfo.Segment S;
            public Mesh Closed;
            public Mesh Open;
            public bool IsOpen;
            public readonly List<Family> Owners = new List<Family>();
        }

        private static readonly List<Family> s_families = new List<Family>();
        private static readonly List<Mouth> s_mouths = new List<Mouth>();
        private static readonly Dictionary<NetInfo, Mouth> s_mouthBySlope = new Dictionary<NetInfo, Mouth>();
        private static readonly Dictionary<int, List<Family>> s_slopeFamilies = new Dictionary<int, List<Family>>();
        private static readonly Dictionary<int, Family> s_byTunnelIndex = new Dictionary<int, Family>();
        private static readonly List<KeyValuePair<NetInfo, NetInfo.Node[]>> s_slopes = new List<KeyValuePair<NetInfo, NetInfo.Node[]>>();
        private static readonly List<UnityEngine.Object> s_made = new List<UnityEngine.Object>();
        private static readonly List<Material> s_tintMats = new List<Material>();
        private static readonly List<Color> s_tintBase = new List<Color>();

        // Vehicle "ghost material" swap state (underground traffic shown with the normal material).
        private static bool s_trafficSwapped;
        private static readonly List<VehicleInfoBase> s_ugInfos = new List<VehicleInfoBase>();
        private static readonly List<Material> s_ugOrig = new List<Material>();
        private static readonly Dictionary<VehicleInfoBase, Material> s_ugLodOrig = new Dictionary<VehicleInfoBase, Material>();

        // Camera layer-mask bookkeeping.
        private static Camera s_layerCam;
        private static bool s_layerCamHadBit;
        private static bool s_layerCamTouched;

        // Lamp rendering.
        private static Mesh s_lampMesh;
        private static Material s_lampMat;
        private static MaterialPropertyBlock s_block;

        // Ambient dimming state.
        private static bool s_dimmed;
        private static Camera s_dimCam;
        private static UnityEngine.Rendering.SphericalHarmonicsL2 s_probe;
        private static Color s_sky, s_equator, s_ground, s_flat;
        private static float s_dayLight, s_sunS, s_moonS;
        private static Light s_sun, s_moon;

        private static TunnelRenderBridge s_bridge;

        // ------------------------------------------------------------------------------------
        // Public lifecycle
        // ------------------------------------------------------------------------------------

        /// <summary>Called from ModRuntime.Ensure (mod enabled). Registers the render callback once.</summary>
        public static void EnsureHooks()
        {
            if (!s_hooksRegistered)
            {
                s_hooksRegistered = true;
                try
                {
                    Camera.onPreCull += OnPreCull;
                    Camera.onPostRender += OnPostRender;
                }
                catch (Exception e) { CHLog.WarnOnce("tunnel-hooks", "Tunnel interior camera hooks failed: " + e.Message); }
                try
                {
                    if (s_bridge == null)
                    {
                        s_bridge = new TunnelRenderBridge();
                        RenderManager.RegisterRenderableManager(s_bridge);
                    }
                }
                catch (Exception e) { CHLog.WarnOnce("tunnel-renderable", "Tunnel interior render callback failed: " + e.Message); }
            }
            if (s_levelLoaded && !s_built)
                TryBuild();
        }

        /// <summary>Called from ModRuntime.Shutdown (mod disabled or destroyed).</summary>
        public static void Shutdown()
        {
            try
            {
                if (s_hooksRegistered)
                {
                    Camera.onPreCull -= OnPreCull;
                    Camera.onPostRender -= OnPostRender;
                    s_hooksRegistered = false;
                }
            }
            catch { }
            Unbuild();
        }

        public static void OnLevelLoaded()
        {
            s_levelLoaded = true;
            // The loading extension is discovered by the game independently of ModRuntime.Ensure.
            // If EnsureHooks ran first, build now; if not, EnsureHooks will build from s_levelLoaded.
            if (s_hooksRegistered) TryBuild();
        }

        public static void OnLevelUnloading()
        {
            s_levelLoaded = false;
            Unbuild();
        }

        private static void TryBuild()
        {
            if (s_built) return;
            try
            {
                string info = Build();
                CHLog.Info("Tunnel interior: " + info);
                try
                {
                    SimulationManager sim = Singleton<SimulationManager>.instance;
                    if (sim != null) sim.AddAction(delegate { RefreshRails(); });
                }
                catch { }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("TunnelInterior.Build", e);
                try { Unbuild(); } catch { }
            }
        }

        /// <summary>Per-frame state update, called from RuntimeBehaviour.DriveLate before RenderManager runs.</summary>
        public static void Tick()
        {
            if (!s_built) return;
            Camera cam = null;
            try { cam = GameBridge.MainCamera; } catch { }
            if (cam == null) return;

            Vector3 p = cam.transform.position;
            bool inside = false;
            try
            {
                TerrainManager tm = Singleton<TerrainManager>.instance;
                if (tm != null) inside = p.y < tm.SampleRawHeightSmooth(p) + Street;
            }
            catch { }
            if (!inside && s_anyVisible)
            {
                // If terrain was terraformed away around an existing tunnel the height test alone
                // would drop the interior while still driving inside it; fall back to the actual
                // tunnel prefab cross-section while a tunnel view is already on.
                try { inside = InsideVolume(p); } catch { }
            }
            if (inside)
            {
                s_insideHoldUntil = Time.time + InsideHold;
                s_inside = true;
            }
            else
            {
                s_inside = false;
            }

            if (!s_inside && Time.time >= s_nextPortalScan)
            {
                s_nextPortalScan = Time.time + PortalScanInterval;
                try { ScanPortals(cam, p); } catch (Exception e) { CHLog.ErrorOnce("TunnelInterior.Scan", e); }
            }

            bool all = s_inside || Time.time < s_insideHoldUntil;
            float now = Time.time;
            bool any = false;
            for (int i = 0; i < s_families.Count; i++)
            {
                Family f = s_families[i];
                bool vis = all || (now - f.PortalSeen <= PortalHold);
                if (vis != f.Visible)
                {
                    f.Visible = vis;
                    SetFamilyLod(f, vis ? Far : 0f);
                }
                if (vis) any = true;
            }
            RefreshMouths();

            if (any != s_anyVisible)
            {
                s_anyVisible = any;
                ApplyTrafficLook(any);
            }
            UpdateCameraLayer(any, cam);

            float wantK = s_inside ? 1f : Mathf.Lerp(1f, PortalTint, DayFactor());
            if (Mathf.Abs(wantK - s_tintK) > 0.01f)
                ApplyTint(wantK);

            if (s_trafficSwapped && Time.time >= s_nextLodRetry)
            {
                s_nextLodRetry = Time.time + 1f;
                RetryUndergroundLodSwap();
            }
        }

        // ------------------------------------------------------------------------------------
        // Portal visibility
        // ------------------------------------------------------------------------------------

        private static void ScanPortals(Camera cam, Vector3 camPos)
        {
            if (cam == null) return;
            NetManager nm = Singleton<NetManager>.instance;
            if (nm == null) return;
            NetSegment[] S = nm.m_segments.m_buffer;
            NetNode[] N = nm.m_nodes.m_buffer;
            if (S == null || N == null) return;

            int R = Mathf.CeilToInt(PortalRange / 64f);
            int cx = Mathf.Clamp((int)(camPos.x / 64f + 135f), 0, 269);
            int cz = Mathf.Clamp((int)(camPos.z / 64f + 135f), 0, 269);
            int x0 = Mathf.Max(0, cx - R), x1 = Mathf.Min(269, cx + R);
            int z0 = Mathf.Max(0, cz - R), z1 = Mathf.Min(269, cz + R);
            float r2 = PortalRange * PortalRange;
            float now = Time.time;

            for (int z = z0; z <= z1; z++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    ushort s = nm.m_segmentGrid[z * 270 + x];
                    int guard = 0;
                    while (s != 0 && guard++ < 36864)
                    {
                        if ((S[s].m_flags & (NetSegment.Flags.Created | NetSegment.Flags.Deleted)) == NetSegment.Flags.Created)
                        {
                            List<Family> fams;
                            if (s_slopeFamilies.TryGetValue(S[s].m_infoIndex, out fams))
                            {
                                ushort sn = S[s].m_startNode;
                                ushort en = S[s].m_endNode;
                                if (sn != 0 && en != 0)
                                {
                                    Vector3 a = N[sn].m_position;
                                    Vector3 b = N[en].m_position;
                                    Vector3 low = a.y < b.y ? a : b;
                                    Vector3 q = low + Vector3.up * 1.6f;
                                    float dx = q.x - camPos.x, dy = q.y - camPos.y, dz = q.z - camPos.z;
                                    if (dx * dx + dy * dy + dz * dz <= r2)
                                    {
                                        Vector3 vp = cam.WorldToViewportPoint(q);
                                        if (vp.z > 0f && vp.x > -0.02f && vp.x < 1.02f && vp.y > -0.02f && vp.y < 1.02f)
                                        {
                                            for (int k = 0; k < fams.Count; k++)
                                                fams[k].PortalSeen = now;
                                        }
                                    }
                                }
                            }
                        }
                        s = S[s].m_nextGridSegment;
                    }
                }
            }
        }

        private static void SetFamilyLod(Family f, float d)
        {
            for (int i = 0; i < f.AddedSegs.Count; i++)
                if (f.AddedSegs[i] != null) f.AddedSegs[i].m_lodRenderDistance = d;
            for (int i = 0; i < f.AddedNodes.Count; i++)
                if (f.AddedNodes[i] != null) f.AddedNodes[i].m_lodRenderDistance = d;
        }

        // Cross-section test used as a fallback for "camera is inside a tunnel" (Tunnel View's In()).
        private static readonly List<ushort> s_around = new List<ushort>();

        private static void Around(Vector3 p)
        {
            s_around.Clear();
            NetManager nm = Singleton<NetManager>.instance;
            if (nm == null) return;
            NetSegment[] S = nm.m_segments.m_buffer;
            int cx = Mathf.Clamp((int)(p.x / 64f + 135f), 0, 269);
            int cz = Mathf.Clamp((int)(p.z / 64f + 135f), 0, 269);
            for (int z = Mathf.Max(0, cz - 2); z <= Mathf.Min(269, cz + 2); z++)
            {
                for (int x = Mathf.Max(0, cx - 2); x <= Mathf.Min(269, cx + 2); x++)
                {
                    ushort s = nm.m_segmentGrid[z * 270 + x];
                    int guard = 0;
                    while (s != 0 && guard++ < 36864)
                    {
                        if ((s_byTunnelIndex.ContainsKey(S[s].m_infoIndex) || s_slopeFamilies.ContainsKey(S[s].m_infoIndex))
                            && Mathf.Abs(S[s].m_middlePosition.y - p.y) < 40f
                            && (S[s].m_middlePosition - p).sqrMagnitude < 160f * 160f)
                            s_around.Add(s);
                        s = S[s].m_nextGridSegment;
                    }
                }
            }
        }

        private static bool InTunnelVolume(Vector3 p, float gap, bool includeMouth, out Vector3 dir)
        {
            dir = Vector3.forward;
            NetManager nm = Singleton<NetManager>.instance;
            if (nm == null) return false;
            NetSegment[] S = nm.m_segments.m_buffer;
            float best = 1e9f;
            for (int i = 0; i < s_around.Count; i++)
            {
                ushort s = s_around[i];
                Family f;
                float half = 3.5f, h = 6f;
                if (s_byTunnelIndex.TryGetValue(S[s].m_infoIndex, out f))
                {
                    half = f.Half;
                    h = f.Height;
                }
                else if (!includeMouth) continue;
                else half = S[s].Info.m_halfWidth - 2f;
                Vector3 q, d;
                S[s].GetClosestPositionAndDirection(p, out q, out d);
                float up = p.y - q.y;
                q.y = p.y;
                float side = (q - p).magnitude;
                if (up < -1.5f + gap || up > h - gap || side > half - gap || side >= best) continue;
                best = side;
                dir = d;
            }
            return best < 1e8f;
        }

        private static bool InsideVolume(Vector3 p)
        {
            Around(p);
            if (s_around.Count == 0) return false;
            Vector3 dir;
            return InTunnelVolume(p, 0f, false, out dir);
        }

        private static void RefreshMouths()
        {
            for (int i = 0; i < s_mouths.Count; i++)
            {
                Mouth m = s_mouths[i];
                if (m.S == null) continue;
                bool open = false;
                for (int j = 0; j < m.Owners.Count; j++)
                {
                    if (m.Owners[j].Visible) { open = true; break; }
                }
                if (open != m.IsOpen)
                {
                    m.IsOpen = open;
                    m.S.m_segmentMesh = open ? m.Open : m.Closed;
                }
            }
        }

        // ------------------------------------------------------------------------------------
        // Render callbacks (no Harmony)
        // ------------------------------------------------------------------------------------

        private sealed class TunnelRenderBridge : IRenderableManager
        {
            public string GetName() { return "CityHorizonTunnelInterior"; }
            public DrawCallData GetDrawCallData() { return default(DrawCallData); }
            public void BeginRendering(RenderManager.CameraInfo cameraInfo) { TunnelInterior.OnBeginRendering(cameraInfo); }
            public void EndRendering(RenderManager.CameraInfo cameraInfo) { TunnelInterior.OnEndRendering(cameraInfo); }
            public void BeginOverlay(RenderManager.CameraInfo cameraInfo) { }
            public void EndOverlay(RenderManager.CameraInfo cameraInfo) { }
            public void UndergroundOverlay(RenderManager.CameraInfo cameraInfo) { }
            public void CheckReferences() { }
            public void InitRenderData() { }
            public bool CalculateGroupData(int groupX, int groupZ, int layer, ref int vertexCount, ref int triangleCount, ref int objectCount, ref RenderGroup.VertexArrays vertexArrays) { return false; }
            public void PopulateGroupData(int groupX, int groupZ, int layer, ref int vertexIndex, ref int triangleIndex, Vector3 groupPosition, RenderGroup.MeshData data, ref Vector3 min, ref Vector3 max, ref float maxRenderDistance, ref float maxInstanceDistance, ref bool requireSurfaceMaps) { }
        }

        private static void OnBeginRendering(RenderManager.CameraInfo cameraInfo)
        {
            if (!s_built || !s_anyVisible || cameraInfo == null) return;
            if (s_underLayer >= 0)
                cameraInfo.m_layerMask |= 1 << s_underLayer;
        }

        private static void OnEndRendering(RenderManager.CameraInfo cameraInfo)
        {
            if (!s_built || !s_anyVisible || cameraInfo == null) return;
            try { DrawLamps(cameraInfo); }
            catch (Exception e) { CHLog.ErrorOnce("TunnelInterior.Lamps", e); }
        }

        private static void DrawLamps(RenderManager.CameraInfo cameraInfo)
        {
            NetManager nm = Singleton<NetManager>.instance;
            if (nm == null) return;
            NetSegment[] S = nm.m_segments.m_buffer;
            NetNode[] N = nm.m_nodes.m_buffer;
            if (S == null || N == null) return;
            LightSystem ls = Singleton<RenderManager>.instance.lightSystem;
            if (ls == null) return;

            Vector3 cam = cameraInfo.m_position;
            const float R = 400f;
            int x0 = Mathf.Clamp((int)((cam.x - R) / 64f + 135f), 0, 269);
            int x1 = Mathf.Clamp((int)((cam.x + R) / 64f + 135f), 0, 269);
            int z0 = Mathf.Clamp((int)((cam.z - R) / 64f + 135f), 0, 269);
            int z1 = Mathf.Clamp((int)((cam.z + R) / 64f + 135f), 0, 269);
            Color col = new Color(1f, .86f, .66f);
            s_block.Clear();
            s_block.SetColor(s_idColor, Color.white);
            s_block.SetVector(s_idIndex, new Vector4(0f, 0f, LampGlow, 0f));
            for (int z = z0; z <= z1; z++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    ushort s = nm.m_segmentGrid[z * 270 + x];
                    int guard = 0;
                    while (s != 0 && guard++ < 36864)
                    {
                        Family f;
                        if ((S[s].m_flags & (NetSegment.Flags.Created | NetSegment.Flags.Deleted)) == NetSegment.Flags.Created
                            && s_byTunnelIndex.TryGetValue(S[s].m_infoIndex, out f)
                            && f.Visible)
                        {
                            Bezier3 b;
                            b.a = N[S[s].m_startNode].m_position;
                            b.d = N[S[s].m_endNode].m_position;
                            NetSegment.CalculateMiddlePoints(
                                b.a, S[s].m_startDirection,
                                b.d, S[s].m_endDirection,
                                true, true,
                                out b.b, out b.c);
                            int k = Mathf.Max(1, Mathf.RoundToInt(S[s].m_averageLength / LampEvery));
                            for (int i = 0; i < k; i++)
                            {
                                float t = (i + .5f) / k;
                                Vector3 mid = b.Position(t);
                                Vector3 tg = b.Tangent(t);
                                Vector3 side = new Vector3(tg.z, 0f, -tg.x).normalized;
                                mid.y += f.Height - .1f;
                                int rows = f.Half > 7f ? 2 : 1;
                                for (int row = 0; row < rows; row++)
                                {
                                    Vector3 lp = rows == 1 ? mid : mid + side * (f.Half * (row == 0 ? -.45f : .45f));
                                    float d = (lp - cam).sqrMagnitude;
                                    if (d > R * R || !cameraInfo.Intersect(lp, LampRange)) continue;
                                    if (s_lampMesh != null && d < 300f * 300f)
                                        Graphics.DrawMesh(s_lampMesh, lp, Quaternion.LookRotation(tg), s_lampMat, s_roadLayer, null, 0, s_block);
                                    if (d < LampReach * LampReach)
                                    {
                                        float fade = Mathf.Clamp01((LampReach - Mathf.Sqrt(d)) / 60f);
                                        ls.DrawLight(
                                            LightType.Point,
                                            lp + Vector3.down * .7f,
                                            Vector3.down,
                                            Vector3.zero,
                                            col,
                                            LampPower * fade,
                                            LampRange,
                                            0f,
                                            0f,
                                            false);
                                    }
                                }
                            }
                        }
                        s = S[s].m_nextGridSegment;
                    }
                }
            }
        }

        // ------------------------------------------------------------------------------------
        // Ambient dimming while actually inside a tunnel
        // ------------------------------------------------------------------------------------

        private static float DayFactor()
        {
            try
            {
                RenderManager rm = Singleton<RenderManager>.instance;
                if (rm != null && rm.lightSystem != null)
                    return Mathf.Clamp01(rm.lightSystem.DayLightIntensity / 3f);
            }
            catch { }
            return 1f;
        }

        private static void OnPreCull(Camera c)
        {
            if (!s_built || s_dimmed || c == null) return;
            try
            {
                Camera main = GameBridge.MainCamera;
                if (c != main && !c.CompareTag("MainCamera")) return;
                if (!s_inside) return;
                Vector3 p = c.transform.position;
                float cover = Cover(p);
                if (cover <= 0.001f) return;

                float dark = cover * DarkTo;
                float k = 1f - dark;
                s_probe = RenderSettings.ambientProbe;
                s_sky = RenderSettings.ambientSkyColor;
                s_equator = RenderSettings.ambientEquatorColor;
                s_ground = RenderSettings.ambientGroundColor;
                s_flat = RenderSettings.ambientLight;
                s_dayLight = Shader.GetGlobalFloat(s_idDay);
                RenderSettings.ambientLight = s_flat * k;
                RenderSettings.ambientSkyColor = s_sky * k;
                RenderSettings.ambientEquatorColor = s_equator * k;
                RenderSettings.ambientGroundColor = s_ground * k;
                RenderSettings.ambientProbe = s_probe * k;
                Shader.SetGlobalFloat(s_idDay, s_dayLight * k);
                DayNightProperties dn = DayNightProperties.instance;
                s_sun = dn == null ? null : dn.sunLightSource;
                s_moon = dn == null ? null : dn.moonLightSource;
                if (s_sun != null)
                {
                    s_sunS = s_sun.shadowStrength;
                    s_sun.shadowStrength = Mathf.Lerp(s_sunS, 1f, dark / DarkTo);
                }
                if (s_moon != null)
                {
                    s_moonS = s_moon.shadowStrength;
                    s_moon.shadowStrength = Mathf.Lerp(s_moonS, 1f, dark / DarkTo);
                }
                s_dimmed = true;
                s_dimCam = c;
            }
            catch (Exception e) { CHLog.ErrorOnce("TunnelInterior.PreCull", e); }
        }

        private static void OnPostRender(Camera c)
        {
            if (!s_dimmed || c != s_dimCam) return;
            RestoreDim();
        }

        private static void RestoreDim()
        {
            try
            {
                RenderSettings.ambientLight = s_flat;
                RenderSettings.ambientSkyColor = s_sky;
                RenderSettings.ambientEquatorColor = s_equator;
                RenderSettings.ambientGroundColor = s_ground;
                RenderSettings.ambientProbe = s_probe;
                Shader.SetGlobalFloat(s_idDay, s_dayLight);
                if (s_sun != null) s_sun.shadowStrength = s_sunS;
                if (s_moon != null) s_moon.shadowStrength = s_moonS;
            }
            catch { }
            s_dimmed = false;
            s_dimCam = null;
        }

        // 0 outside, 1 well inside (same heuristic as Tunnel View).
        private static float Cover(Vector3 p)
        {
            TerrainManager tm = Singleton<TerrainManager>.instance;
            float s = 0f;
            for (int i = 0; i < 9; i++)
            {
                float a = i * Mathf.PI / 4f;
                float r = i == 8 ? 0f : 30f;
                s += Mathf.Clamp01((tm.SampleRawHeightSmooth(p + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r)) - p.y - 1f) / 4f);
            }
            return Mathf.Clamp01((s / 9f - .55f) / .4f);
        }

        // ------------------------------------------------------------------------------------
        // Material tint (keeps the interior dark when seen from outside without dimming the world)
        // ------------------------------------------------------------------------------------

        private static void RegisterTint(Material m)
        {
            if (m == null) return;
            try
            {
                if (!m.HasProperty("_Color")) return;
                s_tintMats.Add(m);
                s_tintBase.Add(m.GetColor("_Color"));
            }
            catch { }
        }

        private static void ApplyTint(float k)
        {
            try
            {
                for (int i = 0; i < s_tintMats.Count; i++)
                {
                    Material m = s_tintMats[i];
                    if (m == null) continue;
                    Color c = s_tintBase[i];
                    m.SetColor("_Color", new Color(c.r * k, c.g * k, c.b * k, c.a));
                }
            }
            catch { }
            s_tintK = k;
        }

        // ------------------------------------------------------------------------------------
        // Underground traffic shown with the normal material
        // ------------------------------------------------------------------------------------

        private static void UpdateCameraLayer(bool on, Camera cam)
        {
            if (s_underLayer < 0) return;
            int bit = 1 << s_underLayer;
            try
            {
                if (cam != null && cam != s_layerCam)
                {
                    s_layerCam = cam;
                    s_layerCamHadBit = (cam.cullingMask & bit) != 0;
                    s_layerCamTouched = false;
                }
                if (s_layerCam == null) return;
                if (on)
                {
                    if (!s_layerCamHadBit && (s_layerCam.cullingMask & bit) == 0)
                    {
                        s_layerCam.cullingMask |= bit;
                        s_layerCamTouched = true;
                    }
                }
                else if (s_layerCamTouched && !s_layerCamHadBit && (s_layerCam.cullingMask & bit) != 0)
                {
                    // DriveCamera restores its own saved culling mask when a cockpit overlay is torn
                    // down; keep clearing our bit whenever it reappears while no tunnel is visible.
                    s_layerCam.cullingMask &= ~bit;
                }
            }
            catch { }
        }

        private static void ApplyTrafficLook(bool on)
        {
            if (on == s_trafficSwapped) return;
            if (on)
            {
                s_ugInfos.Clear();
                s_ugOrig.Clear();
                s_ugLodOrig.Clear();
                try
                {
                    uint count = (uint)PrefabCollection<VehicleInfo>.LoadedCount();
                    for (uint i = 0; i < count; i++)
                    {
                        VehicleInfo info = PrefabCollection<VehicleInfo>.GetLoaded(i);
                        if (info == null) continue;
                        SwapVehicleMaterial(info);
                        if (info.m_subMeshes != null)
                        {
                            for (int j = 0; j < info.m_subMeshes.Length; j++)
                            {
                                VehicleInfo.MeshInfo sub = info.m_subMeshes[j];
                                if (sub != null && sub.m_subInfo != null) SwapVehicleMaterial(sub.m_subInfo);
                            }
                        }
                    }
                }
                catch (Exception e) { CHLog.WarnOnce("TunnelTrafficSwap", "Tunnel interior traffic material swap failed: " + e.Message); }
                s_trafficSwapped = true;
            }
            else
            {
                RestoreTrafficLook();
            }
        }

        private static void SwapVehicleMaterial(VehicleInfoBase info)
        {
            if (info == null || info.m_material == null) return;
            if (info.m_undergroundMaterial != info.m_material)
            {
                s_ugInfos.Add(info);
                s_ugOrig.Add(info.m_undergroundMaterial);
                info.m_undergroundMaterial = info.m_material;
            }
            // Far LOD vehicles use a combined material; swap the underground variant too when possible.
            Material combined = info.m_lodMaterialCombined;
            if (combined != null && info.m_undergroundLodMaterial != combined)
            {
                if (!s_ugLodOrig.ContainsKey(info))
                    s_ugLodOrig[info] = info.m_undergroundLodMaterial;
                info.m_undergroundLodMaterial = combined;
            }
        }

        private static void RetryUndergroundLodSwap()
        {
            if (!s_trafficSwapped) return;
            try
            {
                uint count = (uint)PrefabCollection<VehicleInfo>.LoadedCount();
                for (uint i = 0; i < count; i++)
                {
                    VehicleInfo info = PrefabCollection<VehicleInfo>.GetLoaded(i);
                    if (info == null) continue;
                    RetryOneLod(info);
                    if (info.m_subMeshes != null)
                    {
                        for (int j = 0; j < info.m_subMeshes.Length; j++)
                        {
                            VehicleInfo.MeshInfo sub = info.m_subMeshes[j];
                            if (sub != null && sub.m_subInfo != null) RetryOneLod(sub.m_subInfo);
                        }
                    }
                }
            }
            catch { }
        }

        private static void RetryOneLod(VehicleInfoBase info)
        {
            if (info == null) return;
            Material combined = info.m_lodMaterialCombined;
            if (combined == null || info.m_undergroundLodMaterial == combined) return;
            if (!s_ugLodOrig.ContainsKey(info))
                s_ugLodOrig[info] = info.m_undergroundLodMaterial;
            info.m_undergroundLodMaterial = combined;
        }

        private static void RestoreTrafficLook()
        {
            try
            {
                for (int i = 0; i < s_ugInfos.Count; i++)
                    if (s_ugInfos[i] != null) s_ugInfos[i].m_undergroundMaterial = s_ugOrig[i];
            }
            catch { }
            s_ugInfos.Clear();
            s_ugOrig.Clear();
            try
            {
                foreach (KeyValuePair<VehicleInfoBase, Material> kv in s_ugLodOrig)
                    if (kv.Key != null) kv.Key.m_undergroundLodMaterial = kv.Value;
            }
            catch { }
            s_ugLodOrig.Clear();
            s_trafficSwapped = false;
        }

        // ------------------------------------------------------------------------------------
        // Mesh generation (from Tunnel View, MIT wayne0926)
        // ------------------------------------------------------------------------------------

        private struct Edge
        {
            public Vector2 A, B;
            public float Ua, Ub, Va, Vb;
        }

        private static Mesh Extrude(List<Edge> edges, int slices, string name, float w = 0f, float rim = 0f, float h = 0f)
        {
            List<Vector3> v = new List<Vector3>();
            List<Vector3> n = new List<Vector3>();
            List<Vector2> uv = new List<Vector2>();
            List<Vector4> tan = new List<Vector4>();
            List<int> t = new List<int>();
            foreach (Edge e in edges)
            {
                Vector2 d = e.B - e.A;
                if (d.sqrMagnitude < 1e-6f) continue;
                Vector3 no = new Vector3(-d.y, d.x, 0f).normalized;
                int b = v.Count;
                for (int i = 0; i <= slices; i++)
                {
                    float z = -32f + 64f * i / slices;
                    float k = (32f - z) / 64f;
                    float tile = Mathf.PingPong(k * 4f, 1f);
                    v.Add(new Vector3(e.A.x, e.A.y, z));
                    v.Add(new Vector3(e.B.x, e.B.y, z));
                    n.Add(no);
                    n.Add(no);
                    Vector4 ta = new Vector4(d.normalized.x, d.normalized.y, 0f, -1f);
                    tan.Add(ta);
                    tan.Add(ta);
                    float vv;
                    if (e.Vb < 0f) vv = k;
                    else if (e.Vb > 1f) vv = k * e.Vb;
                    else vv = Mathf.Lerp(e.Va, e.Vb, tile);
                    uv.Add(new Vector2(e.Ua, vv));
                    uv.Add(new Vector2(e.Ub, vv));
                    if (i == slices) break;
                    int q = b + i * 2;
                    Vector3 c = Vector3.Cross(v[q + 1] - v[q], new Vector3(0f, 0f, 1f));
                    if (Vector3.Dot(c, no) > 0f)
                    {
                        t.Add(q); t.Add(q + 1); t.Add(q + 2);
                        t.Add(q + 1); t.Add(q + 3); t.Add(q + 2);
                    }
                    else
                    {
                        t.Add(q); t.Add(q + 2); t.Add(q + 1);
                        t.Add(q + 1); t.Add(q + 2); t.Add(q + 3);
                    }
                }
            }
            if (rim > w)
            {
                for (int end = -1; end <= 1; end += 2)
                {
                    for (int side = -1; side <= 1; side += 2)
                    {
                        int b = v.Count;
                        Vector3 no = new Vector3(0f, 0f, end);
                        foreach (Vector2 c in new[] { new Vector2(w, 0f), new Vector2(rim, 0f), new Vector2(rim, h + .3f), new Vector2(w, h + .3f) })
                        {
                            v.Add(new Vector3(c.x * side, c.y, 31.99f * end));
                            n.Add(no);
                            uv.Add(new Vector2(.675f + .06f * c.y / h, .74f + .1f * c.x / rim));
                            tan.Add(new Vector4(1f, 0f, 0f, -1f));
                        }
                        if (Vector3.Dot(Vector3.Cross(v[b + 1] - v[b], v[b + 2] - v[b]), no) > 0f)
                            t.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
                        else
                            t.AddRange(new[] { b, b + 2, b + 1, b, b + 3, b + 2 });
                    }
                }
                for (int end = -1; end <= 1; end += 2)
                {
                    for (int side = -1; side <= 1; side += 2)
                    {
                        float bevel = Mathf.Min(.7f, w * .2f);
                        int b = v.Count;
                        Vector3 no = new Vector3(0f, 0f, end);
                        foreach (Vector2 c in new[]
                                 {
                                     new Vector2(w, h - bevel),
                                     new Vector2(w, h + .3f),
                                     new Vector2(w - bevel, h + .3f),
                                     new Vector2(w - bevel, h),
                                 })
                        {
                            v.Add(new Vector3(c.x * side, c.y, 31.99f * end));
                            n.Add(no);
                            uv.Add(new Vector2(.52f + .05f * c.y / h, .1f));
                            tan.Add(new Vector4(1f, 0f, 0f, -1f));
                        }
                        if (Vector3.Dot(Vector3.Cross(v[b + 1] - v[b], v[b + 2] - v[b]), no) > 0f)
                            t.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
                        else
                            t.AddRange(new[] { b, b + 2, b + 1, b, b + 3, b + 2 });
                    }
                }
            }
            Mesh m = new Mesh
            {
                name = name,
                vertices = v.ToArray(),
                normals = n.ToArray(),
                uv = uv.ToArray(),
                tangents = tan.ToArray(),
                triangles = t.ToArray(),
            };
            m.bounds = new Bounds(new Vector3(0f, 2f, 0f), new Vector3(128f, 58f, 128f));
            s_made.Add(m);
            return m;
        }

        private static Edge Clip(Edge e, float w)
        {
            if (Mathf.Abs(e.A.x - e.B.x) < .01f) return e;
            Edge r = e;
            float a = Mathf.InverseLerp(e.A.x, e.B.x, Mathf.Clamp(e.A.x, -w, w));
            float b = Mathf.InverseLerp(e.A.x, e.B.x, Mathf.Clamp(e.B.x, -w, w));
            r.A = Vector2.Lerp(e.A, e.B, a);
            r.B = Vector2.Lerp(e.A, e.B, b);
            r.Ua = Mathf.Lerp(e.Ua, e.Ub, a);
            r.Ub = Mathf.Lerp(e.Ua, e.Ub, b);
            return r;
        }

        // floor strips and their UVs
        private static List<Edge> Floor(Mesh m, float half, bool plain)
        {
            List<Edge> r = new List<Edge>();
            Vector3[] v = m.vertices;
            Vector3[] n = m.normals;
            Vector2[] uv = m.uv;
            int[] t = m.triangles;
            for (int i = 0; i < t.Length; i += 3)
            {
                int a = -1, b = -1;
                float far = Deep;
                for (int k = 0; k < 3; k++)
                {
                    int p = t[i + k];
                    if (Mathf.Abs(v[p].z - Deep) < .3f)
                    {
                        if (a < 0) a = p;
                        else b = p;
                    }
                    else far = Mathf.Max(far, v[p].z);
                }
                if (a < 0 || b < 0 || far < Deep + 1.9f) continue;
                if (Mathf.Min(v[a].x, v[b].x) > half - .02f
                    || Mathf.Max(v[a].x, v[b].x) < .02f - half
                    || (Mathf.Abs(v[a].x - v[b].x) < .05f && Mathf.Abs(v[a].x) > half + .02f)
                    || v[a].y > 1.3f || v[b].y > 1.3f
                    || v[a].y < -.6f || v[b].y < -.6f)
                    continue;
                Vector3 no = Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]).normalized;
                if (no.y < -.3f || Mathf.Abs(no.z) > .5f) continue;
                if (plain && Mathf.Abs(no.x) > .5f && no.x * v[a].x > 0f) continue;
                Vector2 A = v[a], B = v[b];
                bool swap = -(B.y - A.y) * no.x + (B.x - A.x) * no.y < 0f;
                int s = swap ? b : a, e = swap ? a : b;
                Edge ed = new Edge
                {
                    A = v[s],
                    B = v[e],
                    Ua = plain ? .55f : uv[s].x,
                    Ub = plain ? .55f + Mathf.Min(.4f, (v[a] - v[b]).magnitude / 10f) : uv[e].x,
                    Vb = plain ? 8f : -1f,
                };
                r.Add(Clip(ed, half));
            }
            return r;
        }

        private delegate void Strip6(float x0, float y0, float x1, float y1, float a, float b);

        private static void Shell(List<Edge> e, float w, float h)
        {
            float c = Mathf.Min(.7f, w * .2f);
            float r = Mathf.Min(1f, w / 10f);
            const float V = 8f; // wall is the left half of the texture, ceiling the right
            Strip6 add = delegate(float x0, float y0, float x1, float y1, float a, float b)
            {
                e.Add(new Edge { A = new Vector2(x0, y0), B = new Vector2(x1, y1), Ua = a, Ub = b, Vb = V });
            };
            add(w, -.4f, w, h - c, .004f, .496f);
            add(w, h - c, w - c, h, .504f, .54f);
            add(w - c, h, 0f, h, .54f, .54f + .44f * r);
            add(0f, h, c - w, h, .54f + .44f * r, .54f);
            add(c - w, h, -w, h - c, .54f, .504f);
            add(-w, h - c, -w, -.4f, .496f, .004f);
            add(-w, -.36f, 0f, -.36f, .55f, .55f + .4f * r);
            add(0f, -.36f, w, -.36f, .55f + .4f * r, .55f); // bed
            float o = .3f;
            add(-w - o, h + o, w + o, h + o, .55f, .95f);
            add(w + o, h + o, w + o, -.4f, .55f, .8f);
            add(-w - o, -.4f, -w - o, h + o, .8f, .55f); // keeps the sun out
        }

        private static readonly Dictionary<bool, Texture2D> s_lining = new Dictionary<bool, Texture2D>();

        private static Material Lining(Material mouth, bool rail, bool node)
        {
            Texture2D t;
            if (!s_lining.TryGetValue(rail, out t) || t == null)
            {
                const int W = 512, H = 512, SW = 128, SH = 256;
                RenderTexture rt = RenderTexture.GetTemporary(SW, SH, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                Texture src = mouth.GetTexture("_MainTex");
                Material blit = new Material(Shader.Find("Unlit/Texture") ?? Shader.Find("Hidden/BlitCopy"));
                blit.mainTexture = src;
                blit.mainTextureOffset = new Vector2(.675f, .74f);
                blit.mainTextureScale = new Vector2(.06f, .23f);
                RenderTexture old = RenderTexture.active;
                RenderTexture.active = rt;
                GL.Clear(true, true, Color.gray);
                GL.PushMatrix();
                GL.LoadOrtho();
                blit.SetPass(0);
                GL.Begin(GL.QUADS);
                GL.TexCoord2(.675f, .74f); GL.Vertex3(0, 0, 0);
                GL.TexCoord2(.735f, .74f); GL.Vertex3(1, 0, 0);
                GL.TexCoord2(.735f, .97f); GL.Vertex3(1, 1, 0);
                GL.TexCoord2(.675f, .97f); GL.Vertex3(0, 1, 0);
                GL.End();
                GL.PopMatrix();
                Texture2D g = new Texture2D(SW, SH, TextureFormat.RGB24, false);
                g.ReadPixels(new Rect(0, 0, SW, SH), 0, 0);
                g.Apply();
                RenderTexture.active = old;
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.Destroy(blit);
                Color[] s = g.GetPixels();
                UnityEngine.Object.Destroy(g);
                Color mean = Color.black;
                foreach (Color q in s) mean += q;
                mean /= s.Length;
                if (mean.grayscale < .05f || mean.grayscale > .9f)
                    mean = new Color(.36f, .32f, .30f);
                Color[] p = new Color[W * H];
                for (int y = 0; y < H; y++)
                {
                    for (int x = 0; x < W; x++)
                    {
                        bool wall = x < W / 2;
                        float along = 8f * y / H;
                        float up = wall ? 5.3f * x / (W / 2) : 0f;
                        int sy = y < SH ? y : H - 1 - y;
                        int sx = wall ? x / 2 : (W - 1 - x) / 2;
                        Color c = s[Mathf.Clamp(sy, 0, SH - 1) * SW + Mathf.Clamp(sx, 0, SW - 1)];
                        c = Color.Lerp(mean, c, .75f);
                        float k = 1f;
                        float joint = Mathf.Min(along, 8f - along);
                        if (joint < .035f) k *= .55f;
                        if (wall && !rail)
                        {
                            if (up < 3.1f)
                            {
                                float g0 = c.grayscale;
                                c = Color.Lerp(c, new Color(g0, g0 * .99f, g0 * .95f), .6f) * 1.75f;
                                float pj = Mathf.Abs(Mathf.Repeat(along + 1f, 2f) - 1f);
                                if (pj < .02f) k *= .7f;
                                if (Mathf.Abs(up - 1.55f) < .02f) k *= .8f;
                            }
                            else if (up < 3.2f) k *= .45f;
                            if (up < .7f) k *= Mathf.Lerp(.55f, 1f, up / .7f);
                        }
                        if (wall && rail)
                        {
                            foreach (float q in new[] { 1.9f, 2.05f, 2.2f, 3.6f })
                            {
                                if (Mathf.Abs(up - q) < .035f) k *= .35f;
                                else if (up < q && up > q - .1f) k *= .8f; // cables
                            }
                            if (Mathf.Abs(Mathf.Repeat(along + 1f, 2f) - 1f) < .04f && up > 1.8f && up < 2.3f)
                                k *= .5f;
                            if (up < 1f) k *= Mathf.Lerp(.5f, 1f, up);
                        }
                        if (!wall) k *= .9f;
                        c *= k;
                        c.a = 1f;
                        p[y * W + x] = c;
                    }
                }
                t = new Texture2D(W, H, TextureFormat.RGB24, true)
                {
                    name = "tunnel lining",
                    wrapMode = TextureWrapMode.Repeat,
                    anisoLevel = 8,
                };
                t.SetPixels(p);
                t.Apply(true);
                s_made.Add(t);
                s_lining[rail] = t;
            }
            Material m = new Material(mouth);
            s_made.Add(m);
            RegisterTint(m);
            m.SetTexture("_MainTex", t);
            if (m.HasProperty("_APRMap"))
                m.SetTexture("_APRMap", Flat(new Color(0f, 1f, 0f)));
            if (m.HasProperty("_XYSMap"))
                m.SetTexture("_XYSMap", Flat(new Color(.5f, .5f, 1f)));
            if (node)
            {
                m.DisableKeyword("NET_SEGMENT");
                m.EnableKeyword("NET_NODE");
            }
            return m;
        }

        private static bool FindInside(Mesh m, out float half, out float height)
        {
            half = height = 0f;
            if (m == null || !m.isReadable) return false;
            Vector3[] v = m.vertices;
            Vector3[] n = m.normals;
            for (int i = 0; i < v.Length; i++)
            {
                if (Mathf.Abs(v[i].z - Deep) < .3f && n[i].y < -.9f && v[i].y > 4f)
                {
                    half = Mathf.Max(half, Mathf.Abs(v[i].x));
                    height = v[i].y;
                }
            }
            return half > 1f;
        }

        private static float UAt(List<Edge> f, float x)
        {
            foreach (Edge e in f)
            {
                if (Mathf.Abs(e.A.y - e.B.y) < .05f && Mathf.Min(e.A.x, e.B.x) <= x && Mathf.Max(e.A.x, e.B.x) >= x)
                    return Mathf.Lerp(e.Ua, e.Ub, Mathf.InverseLerp(e.A.x, e.B.x, x));
            }
            return .7f;
        }

        private static Mesh OpenMouth(Mesh m)
        {
            Mesh o = UnityEngine.Object.Instantiate(m);
            o.name = m.name + " open";
            Vector3[] v = m.vertices;
            int[] t = m.triangles;
            List<int> k = new List<int>();
            for (int i = 0; i < t.Length; i += 3)
            {
                Vector3 a = v[t[i]], b = v[t[i + 1]], c = v[t[i + 2]];
                if (a.z < Deep + .3f && b.z < Deep + .3f && c.z < Deep + .3f && (b - a).magnitude > 3f)
                    continue;
                k.Add(t[i]); k.Add(t[i + 1]); k.Add(t[i + 2]);
            }
            o.triangles = k.ToArray();
            o.bounds = m.bounds;
            s_made.Add(o);
            return o;
        }

        private static NetInfo.Segment Seg(Family f, Mesh m, Material mat)
        {
            NetInfo.Segment s = new NetInfo.Segment
            {
                m_mesh = m,
                m_segmentMesh = m,
                m_material = mat,
                m_segmentMaterial = mat,
                m_layer = s_roadLayer,
                m_lodRenderDistance = 0f,
            };
            f.AddedSegs.Add(s);
            return s;
        }

        private static NetInfo.Node Nod(Family f, Mesh m, Material mat, NetInfo.Node like)
        {
            NetInfo.Node s = new NetInfo.Node
            {
                m_mesh = m,
                m_nodeMesh = m,
                m_material = mat,
                m_nodeMaterial = mat,
                m_layer = s_roadLayer,
                m_lodRenderDistance = 0f,
            };
            if (like != null)
            {
                s.m_directConnect = like.m_directConnect;
                s.m_connectGroup = like.m_connectGroup;
                s.m_flagsRequired = like.m_flagsRequired;
                s.m_flagsRequired2 = like.m_flagsRequired2;
                s.m_flagsForbidden = like.m_flagsForbidden;
                s.m_flagsForbidden2 = like.m_flagsForbidden2;
                s.m_requireSurfaceMaps = like.m_requireSurfaceMaps;
            }
            f.AddedNodes.Add(s);
            return s;
        }

        private static T[] Join<T>(T[] a, List<T> b)
        {
            List<T> l = new List<T>(a ?? new T[0]);
            l.AddRange(b);
            return l.ToArray();
        }

        private static string FieldName(string n, NetInfo i)
        {
            FieldInfo f = i.m_netAI.GetType().GetField(n);
            object v = f == null ? null : f.GetValue(i.m_netAI);
            NetInfo t = v as NetInfo;
            return t == null ? null : t.name;
        }

        private static void Strip()
        {
            for (uint i = 0; i < PrefabCollection<NetInfo>.LoadedCount(); i++)
            {
                NetInfo g = PrefabCollection<NetInfo>.GetLoaded(i);
                if (g == null || g.m_segments == null || g.m_nodes == null) continue;
                int a = -1, b = -1;
                for (int k = 0; k < g.m_segments.Length && a < 0; k++)
                {
                    Mesh m = g.m_segments[k].m_segmentMesh;
                    if (m == null || m.name.EndsWith(" inside")) a = k;
                }
                for (int k = 0; k < g.m_nodes.Length && b < 0; k++)
                {
                    Mesh m = g.m_nodes[k].m_nodeMesh;
                    if (m == null || m.name.EndsWith(" inside node")) b = k;
                }
                if (a < 0 && b >= 0)
                {
                    Array.Resize(ref g.m_nodes, b);
                    continue;
                }
                if (a < 0 || b < 0 || g.m_netAI == null || !g.m_netAI.IsUnderground()) continue;
                Array.Resize(ref g.m_segments, a);
                Array.Resize(ref g.m_nodes, b);
                g.m_requireDirectRenderers = false;
                g.m_nodeConnectGroups = NetInfo.ConnectGroup.None;
                foreach (NetInfo.Node n in g.m_nodes)
                {
                    if (n.m_directConnect)
                    {
                        g.m_requireDirectRenderers = true;
                        g.m_nodeConnectGroups |= n.m_connectGroup & NetInfo.ConnectGroup.AllGroups;
                    }
                }
            }
        }

        // For workshop roads that already ship a rendered tunnel (NE2/cylis style), adding another
        // shell would z-fight / double the walls. A rendered tunnel prefab carries a road-layer
        // mesh whose local bounds rise well above the road deck; a vanilla tunnel has none.
        private static bool HasOwnInterior(NetInfo tun)
        {
            try
            {
                NetInfo.Segment[] segs = tun.m_segments;
                if (segs == null) return false;
                for (int i = 0; i < segs.Length; i++)
                {
                    NetInfo.Segment s = segs[i];
                    if (s == null || s.m_layer != s_roadLayer) continue;
                    Mesh m = s.m_segmentMesh != null ? s.m_segmentMesh : s.m_mesh;
                    if (m == null) continue;
                    Bounds b = m.bounds;
                    if (b.max.y > 2.5f && b.size.y > 2f) return true;
                    try
                    {
                        if (m.isReadable)
                        {
                            Vector3[] v = m.vertices;
                            for (int k = 0; k < v.Length; k++)
                                if (v[k].y > 2.5f) return true;
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return false;
        }

        internal static bool IsGeneratedMesh(Mesh m)
        {
            if (m == null) return false;
            string n = m.name;
            if (string.IsNullOrEmpty(n)) return false;
            return n.EndsWith(" inside") || n.EndsWith(" inside node") || n.EndsWith(" floor") || n.EndsWith(" floor node");
        }

        private static string Build()
        {
            Unbuild();
            s_roadLayer = LayerMask.NameToLayer("Road");
            s_underLayer = LayerMask.NameToLayer("MetroTunnels");
            s_idColor = Shader.PropertyToID("_Color");
            s_idIndex = Shader.PropertyToID("_ObjectIndex");
            s_idDay = Shader.PropertyToID("_GiantMarshmallow");
            s_block = new MaterialPropertyBlock();
            Strip();

            Dictionary<NetInfo, NetInfo> pair = new Dictionary<NetInfo, NetInfo>();
            NetInfo metroSlope = null;
            int count = PrefabCollection<NetInfo>.LoadedCount();
            for (uint i = 0; i < count; i++)
            {
                NetInfo g = PrefabCollection<NetInfo>.GetLoaded(i);
                if (g == null || g.m_netAI == null || g.m_netAI is PedestrianPathAI || g.m_netAI is PedestrianWayAI) continue;
                string t = FieldName("m_tunnelInfo", g);
                string s = FieldName("m_slopeInfo", g);
                if (t == null) continue;
                NetInfo ti = SafeNet(t);
                NetInfo si = s == null ? null : SafeNet(s);
                if (ti == null || pair.ContainsKey(ti) && pair[ti] != null) continue;
                pair[ti] = si;
                if (si != null
                    && g.m_netAI is MetroTrackAI
                    && (metroSlope == null || (ti.m_connectGroup & NetInfo.ConnectGroup.DoubleMetro) != 0))
                    metroSlope = si;
            }
            for (uint i = 0; i < count; i++)
            {
                NetInfo g = PrefabCollection<NetInfo>.GetLoaded(i);
                if (g == null || pair.ContainsKey(g) || !(g.m_netAI is MetroTrackTunnelAI) || g == metroSlope || g.m_segments == null) continue;
                bool real = false;
                foreach (NetInfo.Segment s in g.m_segments)
                    if (s.m_layer == s_roadLayer) real = true;
                if (!real && metroSlope != null) pair[g] = metroSlope;
            }

            int made = 0, bad = 0, native = 0;
            List<string> nativeNames = new List<string>();
            foreach (KeyValuePair<NetInfo, NetInfo> kv in pair)
            {
                try
                {
                    NetInfo tun = kv.Key;
                    NetInfo slope = kv.Value;
                    if (slope == null || tun.m_segments == null || tun.m_segments.Length == 0) { bad++; continue; }
                    NetInfo.Segment mouth = null;
                    float w = 0f, h = 6f;
                    foreach (NetInfo.Segment sgm in slope.m_segments)
                    {
                        if (sgm.m_layer == s_roadLayer && FindInside(sgm.m_segmentMesh, out w, out h))
                        {
                            mouth = sgm;
                            break;
                        }
                    }
                    if (mouth == null) { bad++; continue; }
                    if (HasOwnInterior(tun))
                    {
                        native++;
                        if (nativeNames.Count < 12) nativeNames.Add(tun.name);
                        continue;
                    }

                    bool own = FieldName("m_tunnelInfo", tun) == null && !tun.name.Contains("Station");
                    List<Edge> floor = own ? Floor(mouth.m_segmentMesh, w, false) : null;
                    if (floor == null || floor.Count == 0)
                    {
                        w = tun.m_halfWidth;
                        Mesh fm = tun.m_segments[0].m_segmentMesh != null ? tun.m_segments[0].m_segmentMesh : tun.m_segments[0].m_mesh;
                        floor = fm != null ? Floor(fm, w, true) : null;
                        if (floor == null) { bad++; continue; }
                        own = false;
                    }
                    Family F = new Family
                    {
                        Tunnel = tun,
                        Slope = slope,
                        Seg0 = tun.m_segments,
                        Node0 = tun.m_nodes,
                        Direct0 = tun.m_requireDirectRenderers,
                        Groups0 = tun.m_nodeConnectGroups,
                        Half = w,
                        Height = h,
                        Road = tun.m_netAI is RoadTunnelAI,
                    };
                    bool rail = !F.Road;
                    List<Edge> es = new List<Edge>();
                    Shell(es, w, h);
                    if (!own) es.AddRange(floor);
                    List<NetInfo.Segment> add = new List<NetInfo.Segment>();
                    add.Add(Seg(F, Extrude(es, 16, tun.name + " inside", w, tun.m_halfWidth, h), Lining(mouth.m_segmentMaterial, rail, false)));
                    if (own)
                        add.Add(Seg(F, Extrude(floor, 16, tun.name + " floor"), OwnMaterial(mouth.m_segmentMaterial)));
                    foreach (NetInfo.Segment sgm in slope.m_segments)
                    {
                        if (sgm != mouth && sgm.m_layer == s_roadLayer)
                            add.Add(Seg(F, sgm.m_segmentMesh, OwnMaterial(sgm.m_segmentMaterial)));
                    }
                    float ua = own ? UAt(floor, w * .30f) : .55f;
                    float ub = own ? UAt(floor, w * .41f) : .95f;
                    float lv = own ? .9f : 8f;
                    float fw = tun.m_halfWidth; // node shader bends both halves, so split the floor
                    Edge f0 = new Edge { A = new Vector2(-fw, 0f), B = new Vector2(0f, 0f), Ua = ua, Ub = ub, Va = .1f, Vb = lv };
                    Edge f1 = new Edge { A = new Vector2(0f, 0f), B = new Vector2(fw, 0f), Ua = ub, Ub = ua, Va = .1f, Vb = lv };
                    List<Edge> en = new List<Edge>();
                    Shell(en, w, h);
                    if (!own)
                    {
                        en.Add(f0);
                        en.Add(f1);
                    }
                    NetInfo.ConnectGroup groups = NetInfo.ConnectGroup.None;
                    List<NetInfo.Node> addn = new List<NetInfo.Node>();
                    addn.Add(Nod(F, Extrude(en, 8, tun.name + " inside node", w, tun.m_halfWidth, h), Lining(mouth.m_segmentMaterial, rail, true), null));
                    if (own)
                        addn.Add(Nod(F, Extrude(new List<Edge> { f0, f1 }, 8, tun.name + " floor node"), NodeMaterial(mouth.m_segmentMaterial), null));
                    foreach (NetInfo.Node sgm in slope.m_nodes)
                    {
                        if (sgm.m_directConnect && sgm.m_layer == s_roadLayer)
                        {
                            addn.Add(Nod(F, sgm.m_nodeMesh, sgm.m_nodeMaterial, sgm));
                            groups |= sgm.m_connectGroup & NetInfo.ConnectGroup.AllGroups;
                        }
                    }
                    tun.m_segments = Join(tun.m_segments, add);
                    tun.m_nodes = Join(tun.m_nodes, addn);
                    if (groups != NetInfo.ConnectGroup.None && tun.m_connectGroup != NetInfo.ConnectGroup.None)
                    {
                        tun.m_requireDirectRenderers = true;
                        tun.m_nodeConnectGroups |= groups;
                    }
                    s_families.Add(F);
                    s_byTunnelIndex[tun.m_prefabDataIndex] = F;
                    List<Family> sl;
                    if (!s_slopeFamilies.TryGetValue(slope.m_prefabDataIndex, out sl))
                    {
                        sl = new List<Family>();
                        s_slopeFamilies[slope.m_prefabDataIndex] = sl;
                    }
                    sl.Add(F);

                    Mouth mo;
                    bool newMouth = false;
                    if (!s_mouthBySlope.TryGetValue(slope, out mo))
                    {
                        mo = new Mouth { S = mouth, Closed = mouth.m_segmentMesh, Open = OpenMouth(mouth.m_segmentMesh) };
                        s_mouthBySlope[slope] = mo;
                        s_mouths.Add(mo);
                        newMouth = true;
                    }
                    mo.Owners.Add(F);
                    F.Mouths.Add(mo);
                    if (newMouth)
                    {
                        List<NetInfo.Node> at = new List<NetInfo.Node>();
                        foreach (NetInfo.Node q in addn)
                        {
                            if (!q.m_directConnect)
                            {
                                NetInfo.Node z = Nod(F, q.m_nodeMesh, q.m_nodeMaterial, null);
                                z.m_flagsRequired = NetNode.Flags.Underground;
                                at.Add(z);
                            }
                        }
                        s_slopes.Add(new KeyValuePair<NetInfo, NetInfo.Node[]>(slope, slope.m_nodes));
                        slope.m_nodes = Join(slope.m_nodes, at);
                    }
                    made++;
                }
                catch (Exception e)
                {
                    bad++;
                    CHLog.WarnOnce("TunnelBuild:" + kv.Key.name, "Tunnel interior build skipped " + kv.Key.name + ": " + e.Message);
                }
            }
            Lamp();
            s_built = true;
            s_anyVisible = false;
            s_inside = false;
            s_insideHoldUntil = -1f;
            s_nextPortalScan = 0f;
            s_tintK = 1f;
            ApplyTint(PortalTint);
            return made + " tunnel types, " + native + " already rendered"
                + (native > 0 ? " [" + string.Join(", ", nativeNames.ToArray()) + "]" : "")
                + ", " + bad + " skipped";
        }

        private static NetInfo SafeNet(string name)
        {
            // FindLoaded crashes with Loading Screen Mod if the name is missing.
            for (uint i = 0; i < PrefabCollection<NetInfo>.LoadedCount(); i++)
            {
                NetInfo p = PrefabCollection<NetInfo>.GetLoaded(i);
                if (p != null && p.name == name) return p;
            }
            return null;
        }

        private static Material OwnMaterial(Material src)
        {
            Material m = new Material(src);
            s_made.Add(m);
            RegisterTint(m);
            return m;
        }

        private static Material NodeMaterial(Material m)
        {
            Material r = new Material(m);
            r.DisableKeyword("NET_SEGMENT");
            r.EnableKeyword("NET_NODE");
            s_made.Add(r);
            RegisterTint(r);
            return r;
        }

        private static Texture2D Flat(Color c)
        {
            Texture2D t = new Texture2D(4, 4, TextureFormat.ARGB32, false, true);
            Color[] p = new Color[16];
            for (int i = 0; i < 16; i++) p[i] = c;
            t.SetPixels(p);
            t.Apply();
            s_made.Add(t);
            return t;
        }

        private static void Lamp()
        {
            Shader sh = Shader.Find("Custom/Props/Prop/Default");
            if (sh == null) return;
            s_lampMat = new Material(sh);
            s_made.Add(s_lampMat);
            s_lampMat.SetTexture("_MainTex", Flat(new Color(1f, .93f, .80f)));
            s_lampMat.SetTexture("_XYSMap", Flat(new Color(.5f, .5f, 1f)));
            s_lampMat.SetTexture("_ACIMap", Flat(new Color(0f, 0f, 1f)));
            float x = .16f, y = .07f, z = .75f;
            Vector3[] c =
            {
                new Vector3(-x, -y, -z),
                new Vector3(x, -y, -z),
                new Vector3(x, -y, z),
                new Vector3(-x, -y, z),
                new Vector3(-x, y, -z),
                new Vector3(x, y, -z),
                new Vector3(x, y, z),
                new Vector3(-x, y, z),
            };
            int[][] f =
            {
                new[] { 0, 1, 2, 3 }, new[] { 0, 4, 5, 1 }, new[] { 1, 5, 6, 2 },
                new[] { 2, 6, 7, 3 }, new[] { 3, 7, 4, 0 },
            };
            List<Vector3> v = new List<Vector3>();
            List<Vector3> n = new List<Vector3>();
            List<Vector2> uv = new List<Vector2>();
            List<Vector4> tg = new List<Vector4>();
            List<int> t = new List<int>();
            foreach (int[] q in f)
            {
                int b = v.Count;
                Vector3 no = Vector3.Cross(c[q[1]] - c[q[0]], c[q[2]] - c[q[0]]).normalized;
                Vector3 mid = (c[q[0]] + c[q[2]]) * .5f;
                bool ok = Vector3.Dot(no, mid) > 0f;
                if (!ok) no = -no;
                foreach (int k in q)
                {
                    v.Add(c[k]);
                    n.Add(no);
                    uv.Add(new Vector2(.5f, .5f));
                    tg.Add(new Vector4(1f, 0f, 0f, -1f));
                }
                if (ok)
                {
                    t.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
                }
                else
                {
                    t.AddRange(new[] { b, b + 2, b + 1, b, b + 3, b + 2 });
                }
            }
            s_lampMesh = new Mesh
            {
                name = "tunnel lamp",
                vertices = v.ToArray(),
                normals = n.ToArray(),
                uv = uv.ToArray(),
                tangents = tg.ToArray(),
                triangles = t.ToArray(),
            };
            s_lampMesh.RecalculateBounds();
            s_made.Add(s_lampMesh);
        }

        private static void Unbuild()
        {
            try
            {
                if (s_dimmed) RestoreDim();
                for (int i = 0; i < s_families.Count; i++)
                {
                    Family f = s_families[i];
                    if (f.Visible)
                    {
                        f.Visible = false;
                        SetFamilyLod(f, 0f);
                    }
                    if (f.Tunnel != null)
                    {
                        f.Tunnel.m_segments = f.Seg0;
                        f.Tunnel.m_nodes = f.Node0;
                        f.Tunnel.m_requireDirectRenderers = f.Direct0;
                        f.Tunnel.m_nodeConnectGroups = f.Groups0;
                    }
                }
                for (int i = 0; i < s_mouths.Count; i++)
                {
                    Mouth m = s_mouths[i];
                    if (m.S != null) m.S.m_segmentMesh = m.Closed;
                    m.IsOpen = false;
                }
                for (int i = 0; i < s_slopes.Count; i++)
                {
                    if (s_slopes[i].Key != null) s_slopes[i].Key.m_nodes = s_slopes[i].Value;
                }
                RestoreTrafficLook();
                UpdateCameraLayer(false, null);

                s_families.Clear();
                s_mouths.Clear();
                s_mouthBySlope.Clear();
                s_slopeFamilies.Clear();
                s_byTunnelIndex.Clear();
                s_slopes.Clear();
                s_built = false;
                s_anyVisible = false;
                s_inside = false;
                s_insideHoldUntil = -1f;
                s_tintK = -1f;
                s_dimmed = false;
                s_dimCam = null;
                foreach (UnityEngine.Object o in s_made)
                    if (o != null) UnityEngine.Object.Destroy(o);
                s_made.Clear();
                s_tintMats.Clear();
                s_tintBase.Clear();
                s_lining.Clear();
                s_lampMesh = null;
                s_lampMat = null;
                s_block = null;
                s_layerCam = null;
                s_layerCamTouched = false;
            }
            catch (Exception e) { CHLog.ErrorOnce("TunnelInterior.Unbuild", e); }
        }

        // Sim thread. Counts joined rail pairs at tunnel nodes (same as Tunnel View).
        private static void RefreshRails()
        {
            try
            {
                NetManager nm = Singleton<NetManager>.instance;
                if (nm == null) return;
                NetNode[] N = nm.m_nodes.m_buffer;
                NetSegment[] S = nm.m_segments.m_buffer;
                for (int n = 1; n < N.Length; n++)
                {
                    if ((N[n].m_flags & (NetNode.Flags.Created | NetNode.Flags.Deleted)) != NetNode.Flags.Created
                        || (N[n].m_flags & NetNode.Flags.Junction) == 0)
                        continue;
                    bool mine = false;
                    int c = 0;
                    for (int j = 0; j < 8; j++)
                    {
                        ushort a = N[n].GetSegment(j);
                        if (a == 0) continue;
                        NetInfo ia = S[a].Info;
                        if (ia == null) continue;
                        if (s_byTunnelIndex.ContainsKey(ia.m_prefabDataIndex)
                            || ia.m_netAI is TrainTrackTunnelAI
                            || ia.m_netAI is MetroTrackTunnelAI)
                            mine = true;
                        ItemClass ca = ia.GetConnectionClass();
                        Vector3 da = S[a].m_startNode == n ? S[a].m_startDirection : S[a].m_endDirection;
                        for (int k = j + 1; k < 8; k++)
                        {
                            ushort b = N[n].GetSegment(k);
                            if (b == 0) continue;
                            NetInfo ib = S[b].Info;
                            if (ib == null) continue;
                            ItemClass cb = ib.GetConnectionClass();
                            if (!(
                                    (cb.m_service == ca.m_service
                                     && ((!ib.m_onlySameConnectionGroup && !ia.m_onlySameConnectionGroup)
                                         || (ib.m_connectGroup & ia.m_connectGroup) != 0))
                                    || (ib.m_nodeConnectGroups & ia.m_connectGroup) != 0
                                    || (ia.m_nodeConnectGroups & ib.m_connectGroup) != 0))
                                continue;
                            Vector3 db = S[b].m_startNode == n ? S[b].m_startDirection : S[b].m_endDirection;
                            if (da.x * db.x + da.z * db.z >= .01f - Mathf.Min(ia.m_maxTurnAngleCos, ib.m_maxTurnAngleCos))
                                continue;
                            if ((ia.m_requireDirectRenderers
                                 && (ia.m_nodeConnectGroups == NetInfo.ConnectGroup.None || (ia.m_nodeConnectGroups & ib.m_connectGroup) != 0))
                                || (ib.m_requireDirectRenderers
                                    && (ib.m_nodeConnectGroups == NetInfo.ConnectGroup.None || (ib.m_nodeConnectGroups & ia.m_connectGroup) != 0)))
                                c++;
                        }
                    }
                    if (!mine || N[n].m_connectCount == c) continue;
                    N[n].m_connectCount = (byte)c;
                    nm.UpdateNodeRenderer((ushort)n, false);
                }
            }
            catch (Exception e) { CHLog.ErrorOnce("TunnelInterior.RefreshRails", e); }
        }
    }

    /// <summary>Level hooks for the tunnel interior renderer (discovered automatically by the game).</summary>
    public class TunnelInteriorLoading : LoadingExtensionBase
    {
        public override void OnLevelLoaded(LoadMode mode)
        {
            if (mode == LoadMode.LoadGame
                || mode == LoadMode.NewGame
                || mode == LoadMode.LoadScenario
                || mode == LoadMode.NewGameFromScenario)
                TunnelInterior.OnLevelLoaded();
        }

        public override void OnLevelUnloading()
        {
            TunnelInterior.OnLevelUnloading();
        }
    }
}
