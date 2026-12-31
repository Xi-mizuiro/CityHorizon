using System;
using System.Globalization;
using ColossalFramework;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Owns the navigation state: cached city road snapshot, CPU-built map texture,
    /// destination, A* route, live guidance and automatic rerouting.
    /// All methods are main-thread only; nothing here writes to the game simulation.
    /// </summary>
    public class NavSystem
    {
        public const float ArriveRadius = 8f;
        public const float OffRouteThreshold = 32f;
        private const float OffRouteHold = 0.85f;
        private const float OffRouteCooldown = 1.1f;
        private const float RetryInterval = 2f;
        private const float StartSnapMax = 120f;
        private const float DestSnapMax = 28f;

        // ---- city map ----
        public NavMap Map { get; private set; }
        public Texture2D MapTexture { get; private set; }
        /// <summary>True when a complete CPU map snapshot exists for the minimap (independent of the GPU map texture).</summary>
        public bool MinimapReady { get { return m_builder != null && m_builder.HasPublished; } }
        /// <summary>Bumped whenever a complete map snapshot is published; used to invalidate the minimap crop.</summary>
        public int MinimapVersion { get { return m_builder != null ? m_builder.PublishRevision : 0; } }
        public bool MapReady { get; private set; }
        public float MapProgress { get; private set; }
        public int MapVersion { get; private set; }
        public float LastBuildMs { get; private set; }

        // ---- destination / route ----
        public bool HasDestination { get; private set; }
        public Vector2 Destination { get; private set; }
        public NavRoute Route { get; private set; }
        public bool RouteFailed { get; private set; }

        // ---- vehicle ----
        public bool HasVehicle { get; private set; }
        public Vector2 VehiclePos { get; private set; }
        public float VehicleYaw { get; private set; }
        public float VehicleSpeedKmh { get; private set; }
        public Vector2 VehicleDir { get; private set; }

        // ---- live guidance ----
        public bool HasGuidance { get; private set; }
        /// <summary>True while driving a track-constrained vehicle: the map and live position stay
        /// available, but road navigation, turn cards and the 3D route guide are disabled.</summary>
        public bool RailMapOnly { get; private set; }
        public float Progress { get; private set; }
        public float OffRoute { get; private set; }
        public NavTurnEvent NextTurn { get; private set; }
        public float NextTurnDistance { get; private set; }
        public float RemainingDistance { get; private set; }
        public float EtaSeconds { get; private set; }

        // ---- callbacks ----
        public Action<string, float> OnNotify;
        public Action OnMapRebuilt;

        private NavTextureBuilder m_builder;
        private NavMap.Builder m_mapBuilder;
        private bool m_dirty = true;
        private long m_sig;
        private int m_mask;
        private float m_sigTimer;
        private bool m_hasBuiltOnce;

        private bool m_routeDirty;
        private float m_retryTimer;
        private float m_offTimer;
        private float m_offCooldown;
        private bool m_progressValid;
        private bool m_announceRoute;
        private bool m_failToast;
        private bool m_offFailNotified;
        private float m_lastChangeTime = -10f;

        public static string FormatDist(float m)
        {
            if (m >= 1000f)
                return (m / 1000f).ToString("0.0", CultureInfo.InvariantCulture) + " km";
            return Mathf.Max(0, Mathf.RoundToInt(m / 10f) * 10) + " m";
        }

        private void Notify(string msg, float dur = 2.2f)
        {
            Action<string, float> cb = OnNotify;
            if (cb != null) cb(msg, dur);
        }

        // =================================================================== per-frame tick
        public void Tick(float dt, bool hasVehicle, bool railVehicle, Vector3 vehiclePos, float yawDeg, float speedKmh, ModSettings s, bool mapVisible)
        {
            if (dt < 0f) dt = 0f;
            if (dt > 0.1f) dt = 0.1f;
            HasVehicle = hasVehicle;
            // Derived from the vehicle actually being driven every frame: rail mode must never go stale
            // because of a transient hasVehicle=false tick around placement/spawn hand-off.
            RailMapOnly = hasVehicle && railVehicle;
            if (hasVehicle)
            {
                VehiclePos = new Vector2(vehiclePos.x, vehiclePos.z);
                VehicleYaw = yawDeg;
                VehicleSpeedKmh = speedKmh;
                float r = yawDeg * Mathf.Deg2Rad;
                VehicleDir = new Vector2(Mathf.Sin(r), Mathf.Cos(r));
            }
            UpdateCityData(dt, s, mapVisible);
            UpdateNavigation(dt);
        }

        // =================================================================== city data & texture
        private void UpdateCityData(float dt, ModSettings s, bool mapVisible)
        {
            if (Map == null && m_mapBuilder == null) m_dirty = true;

            m_sigTimer -= dt;
            if (m_sigTimer <= 0f)
            {
                m_sigTimer = mapVisible ? 0.75f : 1.6f;
                long sig; int mask;
                ComputeSignature(out sig, out mask);
                if (!m_hasBuiltOnce || sig != m_sig || mask != m_mask)
                {
                    m_sig = sig;
                    m_mask = mask;
                    m_dirty = true;
                    m_lastChangeTime = Time.unscaledTime;
                }
            }

            if (m_mapBuilder != null)
            {
                // Time-slice the road-graph scan so city/road edits never block a frame for ~100 ms.
                m_mapBuilder.Step(mapVisible ? 3.5f : (HasVehicle ? 1.8f : 2.8f));
                if (m_mapBuilder.IsDone)
                {
                    NavMap.Builder done = m_mapBuilder;
                    m_mapBuilder = null;
                    CompleteRebuild(done.Map, done.CpuMs);
                }
            }
            else
            {
                bool canStart = Map == null || !m_hasBuiltOnce || (Time.unscaledTime - m_lastChangeTime) >= 0.5f;
                bool startRoad = m_dirty && canStart;
                bool builderBusy = m_builder != null && !m_builder.IsDone;
                if (!builderBusy && startRoad)
                {
                    StartRebuild();
                    if (m_mapBuilder.IsDone)
                    {
                        NavMap.Builder done = m_mapBuilder;
                        m_mapBuilder = null;
                        CompleteRebuild(done.Map, done.CpuMs);
                    }
                }
            }

            if (m_builder != null && !m_builder.IsDone)
            {
                // Defer the final 4096 GPU upload (SetPixels32 + mipmaps) while driving without
                // the map open: the CPU snapshot is already published for the minimap, and the
                // full-screen map triggers the upload the moment it is opened. This removes the
                // large upload hitch from driving even on the very first map build.
                bool deferUpload = HasVehicle && !mapVisible;
                if (!(deferUpload && m_builder.AtFinalize))
                {
                    // Time-slice the CPU rasteriser: generous while the map is on screen,
                    // light while driving with the map hidden so background rebuilds never hitch.
                    float sliceMs = mapVisible ? 6f : (HasVehicle ? 2.2f : 4f);
                    m_builder.Step(sliceMs);
                    MapProgress = m_builder.Progress;
                    if (m_builder.IsDone)
                    {
                        // The builder stays alive as an idle buffer pool for the next rebuild.
                        Texture2D tex = m_builder.TakeTexture();
                        if (tex != null)
                        {
                            if (MapTexture != null) UnityEngine.Object.Destroy(MapTexture);
                            MapTexture = tex;
                            MapReady = true;
                            MapProgress = 1f;
                            Action cb = OnMapRebuilt;
                            if (cb != null) cb();
                        }
                        else
                        {
                            MapProgress = MapReady ? 1f : 0f;
                        }
                    }
                }
            }
        }

        private void ComputeSignature(out long sig, out int mask)
        {
            unchecked
            {
                sig = 1469598103934665603L;
                try
                {
                    NetManager nm = Singleton<NetManager>.instance;
                    if (nm != null)
                    {
                        NetSegment[] segs = nm.m_segments.m_buffer;
                        long sum = 0;
                        int cnt = 0;
                        // Geometry/topology flags only. Runtime traffic flags such as TrafficStart/
                        // TrafficEnd/CrossingStart/CrossingEnd (written by SetTrafficLightState on
                        // every light phase) or Stop*/Yield*/Flooded flip continuously during
                        // simulation and must not invalidate the full 4096 px map every 1.6 s.
                        const NetSegment.Flags Structural =
                            NetSegment.Flags.Created | NetSegment.Flags.Deleted
                            | NetSegment.Flags.Invert | NetSegment.Flags.Bend
                            | NetSegment.Flags.Collapsed;
                        for (int i = 1; i < segs.Length; i++)
                        {
                            NetSegment seg = segs[i];
                            NetSegment.Flags fl = seg.m_flags;
                            if ((fl & NetSegment.Flags.Created) == 0) continue;
                            if ((fl & NetSegment.Flags.Deleted) != 0) continue;
                            cnt++;
                            long h = (long)seg.m_modifiedIndex;
                            h = h * 31L + seg.m_startNode;
                            h = h * 31L + seg.m_endNode;
                            h = h * 31L + seg.m_infoIndex;
                            h = h * 31L + seg.m_lanes;
                            h = h * 31L + (long)((uint)fl & (uint)Structural);
                            sum += h;
                        }
                        sig = (sig ^ (long)cnt) * 1099511628211L;
                        sig = (sig ^ sum) * 1099511628211L;

                        // Nodes: catch node moves / elevation edits that do not bump a segment's
                        // modifiedIndex (e.g. Move It-style edits). Quantised to 25 cm.
                        NetNode[] nodes = nm.m_nodes.m_buffer;
                        long nsum = 0;
                        int ncnt = 0;
                        const NetNode.Flags NStructural =
                            NetNode.Flags.Created | NetNode.Flags.Deleted
                            | NetNode.Flags.Underground | NetNode.Flags.Transition
                            | NetNode.Flags.LevelCrossing | NetNode.Flags.OneWayOut
                            | NetNode.Flags.OneWayIn;
                        for (int i = 1; i < nodes.Length; i++)
                        {
                            NetNode.Flags nf = nodes[i].m_flags;
                            if ((nf & NetNode.Flags.Created) == 0) continue;
                            if ((nf & NetNode.Flags.Deleted) != 0) continue;
                            ncnt++;
                            Vector3 p = nodes[i].m_position;
                            long nh = (long)(p.x * 4f);
                            nh = nh * 31L + (long)(p.z * 4f);
                            nh = nh * 31L + (long)(nodes[i].m_elevation * 8f);
                            nh = nh * 31L + (long)((uint)nf & (uint)NStructural);
                            nsum += nh;
                        }
                        sig = (sig ^ (long)ncnt) * 1099511628211L;
                        sig = (sig ^ nsum) * 1099511628211L;
                    }
                }
                catch { }
            }
            mask = 0;
            try
            {
                GameAreaManager am = Singleton<GameAreaManager>.instance;
                if (am != null)
                {
                    for (int z = 0; z < 5; z++)
                        for (int x = 0; x < 5; x++)
                            if (am.IsUnlocked(x, z)) mask |= 1 << (z * 5 + x);
                }
            }
            catch { }
        }

        private void StartRebuild()
        {
            m_dirty = false;
            MapProgress = 0f;
            m_mapBuilder = new NavMap.Builder();
        }

        private void CompleteRebuild(NavMap built, float cpuMs)
        {
            LastBuildMs = cpuMs;
            Map = built;
            MapVersion++;
            MapProgress = 0f;
            m_hasBuiltOnce = true;
            if (m_builder == null) m_builder = new NavTextureBuilder();
            m_builder.Begin(Map);
            if (HasDestination) m_routeDirty = true;
            CHLog.Info("Nav map rebuilt: edges=" + (Map.Edges != null ? Map.Edges.Length : 0)
                + " arcs=" + (Map.Arcs != null ? Map.Arcs.Length : 0) + " nodes=" + (Map.Nodes != null ? Map.Nodes.Length : 0)
                + " in " + LastBuildMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms");
        }

        public bool SampleMinimap(Color32[] dst, int outSize, Vector2 center, float viewMeters, float yawDeg)
        {
            if (m_builder == null) return false;
            return m_builder.SampleMinimap(dst, outSize, center.x, center.y, viewMeters, yawDeg);
        }

        // =================================================================== navigation logic
        private void UpdateNavigation(float dt)
        {
            if (RailMapOnly)
            {
                HasGuidance = false;
                Route = null;
                RouteFailed = false;
                m_progressValid = false;
                m_offTimer = 0f;
                return;
            }
            if (!HasDestination)
            {
                HasGuidance = false;
                Route = null;
                RouteFailed = false;
                return;
            }

            if (!HasVehicle)
            {
                Route = null;
                RouteFailed = false;
                HasGuidance = false;
                m_progressValid = false;
                m_offTimer = 0f;
                return;
            }

            if (m_offCooldown > 0f) m_offCooldown -= dt;

            if (m_routeDirty)
            {
                m_routeDirty = false;
                m_retryTimer = 0f;
                m_progressValid = false;
                Route = null;
                RouteFailed = false;
            }
            if (Route != null && Route.MapVersion != MapVersion)
            {
                Route = null;
                RouteFailed = false;
                m_progressValid = false;
                m_retryTimer = 0f;
                m_offTimer = 0f;
            }

            if (Route == null)
            {
                HasGuidance = false;
                if (m_retryTimer > 0f) m_retryTimer -= dt;
                if (m_retryTimer <= 0f && Map != null && Map.Ready)
                {
                    bool ok = ComputeRoute();
                    if (ok)
                    {
                        if (m_announceRoute)
                        {
                            m_announceRoute = false;
                            Notify(I18n.T("开始导航 · ", "Navigation started · ") + FormatDist(Route.Length), 2.2f);
                        }
                        m_failToast = false;
                    }
                    else
                    {
                        m_announceRoute = false;
                        if (m_failToast)
                        {
                            m_failToast = false;
                            Notify(I18n.T("无法到达该目的地：道路不连通", "No route: destination is not connected"), 2.8f);
                        }
                    }
                }
                return;
            }

            m_failToast = false;
            // ---- live guidance ----
            float prog, dist;
            Vector2 nearest;
            Route.Project(VehiclePos, Progress, m_progressValid, out prog, out dist, out nearest);
            if (!m_progressValid || dist <= 60f)
                Progress = Mathf.Clamp(prog, 0f, Route.Length);
            OffRoute = dist;
            RemainingDistance = Mathf.Max(0f, Route.Length - Progress);
            float remainingAfter;
            NextTurn = Route.NextTurn(Progress, out remainingAfter);
            NextTurnDistance = Mathf.Max(0f, NextTurn.Cum - Progress);
            EtaSeconds = Route.EtaSeconds * (RemainingDistance / Mathf.Max(1f, Route.Length));
            HasGuidance = true;
            bool wasValid = m_progressValid;
            m_progressValid = true;

            // arrival: short hops need actual progress so setting a nearby destination does not instantly cancel
            float toDest = Vector2.Distance(VehiclePos, Route.DestPos);
            bool arrived;
            if (Route.Length > 35f)
                arrived = wasValid && Progress > 8f && (toDest <= ArriveRadius || RemainingDistance <= 4f);
            else if (Route.Length > 8f)
                arrived = wasValid && Progress >= Route.Length - 2.5f;
            else
                arrived = wasValid && (Progress >= Route.Length * 0.6f || toDest <= 6f);
            if (arrived)
            {
                ClearDestination(false);
                Notify(I18n.T("已到达目的地", "Destination reached"), 2.6f);
                return;
            }

            // deviation -> reroute
            if (dist > OffRouteThreshold)
            {
                m_offTimer += dt;
                if (m_offTimer >= OffRouteHold && m_offCooldown <= 0f)
                {
                    m_offTimer = 0f;
                    m_offCooldown = OffRouteCooldown;
                    m_progressValid = false;
                    if (!ComputeRoute())
                    {
                        Route = null;
                        RouteFailed = true;
                        HasGuidance = false;
                        m_progressValid = false;
                        if (!m_offFailNotified)
                        {
                            m_offFailNotified = true;
                            Notify(I18n.T("无法到达该目的地：道路不连通", "No route: destination is not connected"), 2.8f);
                        }
                    }
                }
            }
            else
            {
                m_offTimer = Mathf.Max(0f, m_offTimer - dt * 1.5f);
            }
        }

        private bool ComputeRoute()
        {
            if (Map == null || !Map.Ready) return false;
            NavRoute r = null;
            try
            {
                r = NavRouter.Compute(Map, VehiclePos, VehicleDir, StartSnapMax, Destination, DestSnapMax, MapVersion);
            }
            catch (Exception e)
            {
                CHLog.WarnOnce("nav_route", "Nav route failed: " + e.Message);
            }
            if (r == null)
            {
                Route = null;
                RouteFailed = true;
                m_progressValid = false;
                m_retryTimer = RetryInterval;
                HasGuidance = false;
                return false;
            }
            Route = r;
            RouteFailed = false;
            m_offFailNotified = false;
            m_retryTimer = 0f;
            m_progressValid = false;
            m_offTimer = 0f;
            Progress = 0f;
            OffRoute = 0f;
            RemainingDistance = r.Length;
            EtaSeconds = r.EtaSeconds;
            return true;
        }

        // =================================================================== public commands
        public bool TryPickRoad(Vector2 p, float maxDist, out NavRoadHit hit)
        {
            hit = new NavRoadHit();
            if (Map == null || !Map.Ready) return false;
            return Map.TryPick(p, maxDist, out hit);
        }

        public void SetDestination(NavRoadHit hit)
        {
            if (RailMapOnly)
            {
                Notify(I18n.T("轨道载具不支持道路导航", "Rail vehicles do not support road navigation"), 2.2f);
                return;
            }
            Destination = hit.Point;
            HasDestination = true;
            m_routeDirty = false;
            m_retryTimer = 0f;
            m_offTimer = 0f;
            m_offCooldown = 0f;
            m_progressValid = false;
            m_offFailNotified = false;
            Route = null;
            RouteFailed = false;
            HasGuidance = false;

            if (HasVehicle && Map != null && Map.Ready)
            {
                bool ok = ComputeRoute();
                if (ok)
                {
                    Notify(I18n.T("已设置目的地 · ", "Destination set · ") + FormatDist(Route.Length), 2.2f);
                }
                else
                {
                    Notify(I18n.T("无法到达该目的地：道路不连通", "No route: destination is not connected"), 2.8f);
                }
            }
            else
            {
                m_routeDirty = HasVehicle;
                Notify(I18n.T("已设置目的地 · 进入驾驶后开始导航", "Destination set · guidance starts when driving"), 2.4f);
            }
        }

        public void ClearDestination(bool notify)
        {
            HasDestination = false;
            Route = null;
            RouteFailed = false;
            m_routeDirty = false;
            m_retryTimer = 0f;
            m_offTimer = 0f;
            m_offFailNotified = false;
            m_progressValid = false;
            HasGuidance = false;
            Progress = 0f;
            OffRoute = 0f;
            RemainingDistance = 0f;
            EtaSeconds = 0f;
            NextTurnDistance = 0f;
            if (notify) Notify(I18n.T("已清除目的地", "Destination cleared"), 1.8f);
        }

        public void OnVehicleEntered(bool railMapOnly = false)
        {
            RailMapOnly = railMapOnly;
            if (railMapOnly)
            {
                HasDestination = false;
                Route = null;
                RouteFailed = false;
                HasGuidance = false;
                m_routeDirty = false;
                m_retryTimer = 0f;
                m_offTimer = 0f;
                m_offFailNotified = false;
                m_progressValid = false;
                m_announceRoute = false;
                m_failToast = false;
                return;
            }
            m_routeDirty = true;
            m_retryTimer = 0f;
            m_offTimer = 0f;
            m_offCooldown = 0f;
            m_progressValid = false;
            m_offFailNotified = false;
            Route = null;
            RouteFailed = false;
            if (HasDestination)
            {
                m_announceRoute = true;
                m_failToast = true;
            }
        }

        public void ResetCity()
        {
            if (MapTexture != null)
            {
                UnityEngine.Object.Destroy(MapTexture);
                MapTexture = null;
            }
            if (m_builder != null)
            {
                m_builder.Dispose();
                m_builder = null;
            }
            m_mapBuilder = null;
            Map = null;
            MapReady = false;
            MapProgress = 0f;
            MapVersion++;
            m_dirty = true;
            m_hasBuiltOnce = false;
            m_sig = 0;
            m_mask = 0;
            m_sigTimer = 0f;
            m_routeDirty = false;
            m_retryTimer = 0f;
            m_offTimer = 0f;
            m_offCooldown = 0f;
            m_progressValid = false;
            m_announceRoute = false;
            m_failToast = false;
            m_offFailNotified = false;
            m_lastChangeTime = -10f;
            RailMapOnly = false;
            HasVehicle = false;
            ClearDestination(false);
        }
    }
}