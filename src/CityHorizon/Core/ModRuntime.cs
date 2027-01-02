using System;
using ColossalFramework;
using ICities;
using UnityEngine;

namespace CityHorizon
{
    public static class ModRuntime
    {
        private static GameObject s_root;

        public static void Ensure()
        {
            try
            {
                TunnelInterior.EnsureHooks();
                if (s_root != null) return;
                s_root = new GameObject("CityHorizon_Runtime");
                UnityEngine.Object.DontDestroyOnLoad(s_root);
                EarlyLateUpdate pump = s_root.AddComponent<EarlyLateUpdate>();
                RuntimeBehaviour rb = s_root.AddComponent<RuntimeBehaviour>();
                pump.Callback = rb.DriveLate;
                s_root.AddComponent<DebugPanelGuard>();
                CHLog.Info("Runtime created.");
            }
            catch (Exception e)
            {
                CHLog.Error("Ensure failed", e);
            }
        }

        public static void Shutdown()
        {
            try
            {
                TunnelInterior.Shutdown();
                VanillaKeyGuard.Shutdown();
                ThirdPartyKeyGuard.Shutdown();
                if (s_root != null)
                {
                    UnityEngine.Object.Destroy(s_root);
                    s_root = null;
                }
            }
            catch (Exception e)
            {
                CHLog.Error("Shutdown failed", e);
            }
        }
    }

    /// <summary>
    /// Runs the camera / vehicle-visual commit BEFORE every default-order LateUpdate, in
    /// particular before RenderManager.LateUpdate. RenderManager samples the main camera
    /// there to build its CameraInfo, the light/frustum culling tests and the global shader
    /// vectors (_ViewportRight/Up/Forward, _CameraRight/Up/Forward, _Shadow*). Moving the
    /// camera afterwards (as an execution-order-20000 LateUpdate does) makes all of those lag
    /// one frame behind the real camera while driving - night light volumes swim and lights /
    /// objects near the frustum edge toggle on and off. The base game's CameraController also
    /// moves the camera before RenderManager runs.
    /// </summary>
    [DefaultExecutionOrder(-20000)]
    public class EarlyLateUpdate : MonoBehaviour
    {
        public Action Callback;

        private void LateUpdate()
        {
            if (Callback == null) return;
            try { Callback(); }
            catch (Exception e) { CHLog.ErrorOnce("EarlyLateUpdate", e); }
        }
    }

    [DefaultExecutionOrder(20000)]
    public class RuntimeBehaviour : MonoBehaviour
    {
        private ModSettings S { get { return ModSettings.Current; } }

        private readonly InputState m_input = new InputState();
        private readonly DriveCamera m_camera = new DriveCamera();
        private readonly ModUi m_ui = new ModUi();
        private readonly LauncherButton m_launcher = new LauncherButton();
        private readonly GroundInfo m_ground = new GroundInfo();
        private readonly ObstacleScan m_scan = new ObstacleScan();
        private readonly HudData m_hud = new HudData();
        private readonly SpawnPlacer m_placer = new SpawnPlacer();
        private readonly NavSystem m_nav = new NavSystem();
        private readonly GuideRenderer m_guide = new GuideRenderer();
        private readonly TireEffects m_tireFx = new TireEffects();
        private readonly SpeedAssist m_speedAssist = new SpeedAssist();
        private const float FocusPauseDelay = 0.15f;
        private float m_focusLostTime;

        private IDriveVehicle m_vehicle;
        private VehicleMeshRenderer m_vehicleRenderer;
        private VehicleMeshRenderer m_fadeRenderer;
        private GameObject m_fadeRoot;
        private bool m_driving;
        private bool m_placeRmbDown;
        private Vector3 m_placeRmbPos;
        private float m_placeRmbTime;
        private float m_flipTimer;
        private bool m_wasEngineStalled;
        private bool m_hasSafePose;
        private Vector3 m_safePose;
        private Quaternion m_safeRot = Quaternion.identity;
        private float m_safePoseTimer;
        private float m_nextWaterSample;
        private float m_underwaterBlend;
        private float m_underwaterDepth;
        private float m_nextCameraWaterSample;
        private bool m_camWaterValid;
        private float m_camWaterY;
        private bool m_waterRuntimeActive;
        private float m_lastResetTapTime = -100f;
        private const float ResetDoubleTapWindow = 0.35f;
        private float m_lastDt;
        private DriveInput m_lastInput = new DriveInput();
        private readonly DriveInput m_holdInput = new DriveInput { PanelHold = true };
        private bool m_uiHooked;
        private bool m_shieldHeld;
        private bool m_panelPauseHeld;
        private bool m_panelPausePrevPaused;
        private int m_panelPausePrevSpeed = 1;

        private void Start()
        {
            HookUi();
        }

        private void HookUi()
        {
            if (m_uiHooked) return;
            m_uiHooked = true;
            m_ui.OnSpawn = HandleSpawn;
            m_ui.OnGarageClosed = delegate { ApplyCursorState(); };
            m_ui.OnSettingsClosed = delegate
            {
                S.Save();
                ApplyCursorState();
            };
            m_ui.OnDefaultsReset = delegate
            {
                S.Save();
                m_camera.ResetLook();
                m_launcher.ResetStandalonePosition();
            };
            m_ui.Nav = m_nav;
            m_nav.OnNotify = delegate(string msg, float dur)
            {
                m_ui.SetToast(msg, dur);
            };
        }

        private bool PanelOpen { get { return m_ui.GarageOpen || m_ui.SettingsOpen || m_ui.MapOpen; } }

        private DriveInput BuildPanelHoldInput()
        {
            m_holdInput.Throttle = 0f;
            m_holdInput.Steer = 0f;
            m_holdInput.Brake = S.MenuAutoBrake ? 1f : 0f;
            m_holdInput.Handbrake = S.MenuAutoBrake && S.MenuBrakeHandbrake;
            m_holdInput.PanelHold = true;
            return m_holdInput;
        }

        private void SyncPanelSimulationPause(bool wantPause)
        {
            SimulationManager sim = null;
            try { sim = Singleton<SimulationManager>.instance; } catch { }
            if (sim == null)
            {
                // City is tearing down; never let ownership leak into the next city.
                if (!wantPause) m_panelPauseHeld = false;
                return;
            }
            if (wantPause)
            {
                if (!m_panelPauseHeld)
                {
                    m_panelPausePrevPaused = sim.SimulationPaused;
                    m_panelPausePrevSpeed = sim.SelectedSimulationSpeed;
                    m_panelPauseHeld = true;
                }
                // Keep the city paused even if a vanilla speed control was clicked while the
                // panel was open; the original pause state and speed are restored on release.
                if (!sim.SimulationPaused) sim.SimulationPaused = true;
            }
            else if (m_panelPauseHeld)
            {
                m_panelPauseHeld = false;
                if (sim.SelectedSimulationSpeed != m_panelPausePrevSpeed)
                    sim.SelectedSimulationSpeed = m_panelPausePrevSpeed;
                sim.SimulationPaused = m_panelPausePrevPaused;
            }
        }

        private void TickNav(float dt, bool hasVehicle, Vector3 pos, float yawDeg, float speedKmh, bool mapVisible, bool railVehicle = false)
        {
            try
            {
                m_nav.Tick(dt, hasVehicle, railVehicle, pos, yawDeg, speedKmh, S, mapVisible);
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("TickNav", e);
            }
        }

        private void OpenMapPanel()
        {
            Vector2 center = Vector2.zero;
            if (m_nav.HasVehicle)
            {
                center = m_nav.VehiclePos;
            }
            else
            {
                try
                {
                    Camera cam = null;
                    Vector3 camPos = Vector3.zero, camFwd = Vector3.forward;
                    CameraController cc = ToolsModifierControl.cameraController;
                    if (cc != null)
                    {
                        camPos = cc.m_currentPosition;
                        if (cc.m_camera != null) { cam = cc.m_camera; camFwd = cam.transform.forward; }
                    }
                    if (cam == null)
                    {
                        cam = GameBridge.MainCamera;
                        if (cam != null)
                        {
                            camPos = cam.transform.position;
                            camFwd = cam.transform.forward;
                        }
                    }
                    if (cam != null)
                    {
                        if (camFwd.y < -0.08f)
                        {
                            float t = Mathf.Clamp(-camPos.y / camFwd.y, 0f, 20000f);
                            Vector3 hit = camPos + camFwd * t;
                            center = new Vector2(hit.x, hit.z);
                        }
                        else
                        {
                            center = new Vector2(camPos.x, camPos.z);
                        }
                    }
                }
                catch { center = Vector2.zero; }
            }
            m_ui.OpenMap(center);
            ApplyCursorState();
        }

        private void Update()
        {
            bool ready = false;
            try
            {
                ready = GameBridge.IsGameReady();
                UpdateCore(ready);
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("RuntimeBehaviour.Update", e);
            }
            finally
            {
                // Panel pause is driven here so every early return in UpdateCore (Esc closing a
                // panel, placement, not driving, cleanup) still restores the city's pause state.
                try
                {
                    SyncPanelSimulationPause(ready && PanelOpen && S.MenuPauseVehicle && S.MenuPauseSimulation);
                }
                catch (Exception e)
                {
                    CHLog.ErrorOnce("SyncPanelSimulationPause", e);
                }

                // Entry button: UUI-registered when Unified UI is enabled, otherwise a native
                // draggable button that stays visible whenever the player is not driving or
                // placing a vehicle. Our panels only dim the background, so the button must not
                // vanish while the garage / settings / map is open.
                try
                {
                    bool showLauncher = ready && !m_driving && !m_placer.Active;
                    m_launcher.Tick(S, m_ui, ready, showLauncher);
                }
                catch (Exception e)
                {
                    CHLog.ErrorOnce("LauncherTick", e);
                }

                // Update-phase write (execution order +20000 -> after ToolController.Update, before
                // any LateUpdate): while one of our panels is open the base-game camera must not
                // react to the mouse wheel, WASD/keyboard controls or middle-drag. Written here
                // (not only in DriveLate) so the guard does not depend on CameraController's
                // LateUpdate execution order.
                try
                {
                    UIPanelGuard.SuppressWorldInput(ready && PanelOpen);
                }
                catch { }

                // ---- Base-game key shield (Space pause, Alpha1-3 sim speed, Escape pause menu) ----
                // Kept installed for as long as the mod owns the keyboard: driving, one of our panels
                // open, or waiting for a new key. It must be a persistent state rather than a
                // per-keydown decision: an OS key event can reach IMGUI (OnGUI) in the same frame
                // BEFORE Input.GetKeyDown is visible to Update, so a frame-by-frame toggle leaks
                // Escape / Space to the base game. When the state ends we keep the shield for one
                // grace frame so the closing key press itself cannot reach UIInput either.
                try
                {
                    bool active = ready && (m_driving || PanelOpen || m_ui.CapturingKey || m_placer.Active);
                    if (active)
                    {
                        VanillaKeyGuard.SuppressFrame();
                        ThirdPartyKeyGuard.Acquire();
                        m_shieldHeld = true;
                    }
                    else if (m_shieldHeld)
                    {
                        m_shieldHeld = false; // restored at the end of the next frame
                    }
                    else
                    {
                        VanillaKeyGuard.Restore();
                        ThirdPartyKeyGuard.Release();
                    }
                }
                catch { }
            }
        }

        private void UpdateCore(bool ready)
        {
            try
            {
                float rawDt = Mathf.Clamp(Time.unscaledDeltaTime, 0f, 0.1f);
                float simDt = Mathf.Min(Time.deltaTime, 0.05f);
                m_lastDt = rawDt;

                if (!ready)
                {
                    if (m_driving || PanelOpen || m_placer.Active || m_fadeRenderer != null)
                        CleanupAll();
                    else if (m_tireFx.HasEffects)
                        m_tireFx.Clear();
                    try { m_ui.SyncSearchIme(); } catch { }
                    return;
                }

                // Keep the OS IME enabled only while the garage search field is truly focused
                // (also covers alt-tab / focus loss without waiting for another OnGUI event).
                try { m_ui.SyncSearchIme(); } catch { }

                // Focus-loss vehicle freeze uses a short debounce so transient focus flickers
                // (clicking the taskbar / another window's title bar) do not hitch the car.
                if (!m_driving || Application.isFocused)
                    m_focusLostTime = 0f;
                else
                    m_focusLostTime = Mathf.Min(m_focusLostTime + rawDt, 1f);

                bool capturing = m_ui.CapturingKey;
                                bool panelBefore = PanelOpen;

                bool inputEnabled = m_driving && !panelBefore;
                bool inputBlocked = capturing || m_ui.SwallowingKey;
                DriveInput inp = m_input.Sample(rawDt, m_driving, inputEnabled, inputBlocked, S);
                m_lastInput = inp;

                // ---- Esc layering: one press closes exactly one layer ----
                //   1) key capture  -> cancel capture (panel stays open)
                //   2) open panel   -> close that panel only
                //   3) driving      -> exit driving only (no vanilla pause menu)
                //   4) otherwise    -> untouched, base game pause menu works normally
                // Handled here (Input.GetKeyDown) for ALL layers, never in OnGUI, so a single press
                // can never fall through to a second layer in the same frame.
                if (Input.GetKeyDown(KeyCode.Escape) && !m_ui.SearchImeComposing)
                {
                    if (m_ui.CancelNumberEdit())
                    {
                        ApplyCursorState();
                        return;
                    }
                    if (capturing)
                    {
                        m_ui.CancelCapture();
                        return;
                    }
                    if (m_placer.Active)
                    {
                        CancelPlacement();
                        return;
                    }
                    if (m_ui.TryExitMapFullscreen())
                    {
                        ApplyCursorState();
                        return;
                    }
                    if (m_ui.MapOpen)
                    {
                        m_ui.CloseMap();
                        ApplyCursorState();
                        return;
                    }
                    if (m_ui.GarageOpen)
                    {
                        // IMGUI may already have consumed this Esc to leave the search field
                        // earlier in the same frame; never let that press also close the garage.
                        if (m_ui.SearchKeyHandledThisFrame) return;
                        // First Esc leaves the search field and clears its query (garage stays
                        // open); a second Esc then closes the garage.
                        if (m_ui.TryExitSearchFocus(true)) return;
                        m_ui.CloseGarage();
                        ApplyCursorState();
                        return;
                    }
                    if (m_ui.SettingsOpen)
                    {
                        m_ui.CloseSettings();
                        S.Save();
                        ApplyCursorState();
                        return;
                    }
                    if (m_driving)
                    {
                        ExitDrive(true);
                        ApplyCursorState();
                        return;
                    }
                }

                // Enter confirms the garage search: leave the field while keeping the query and
                // results. Ignore Enter while the IME is composing so it commits the candidate
                // instead of closing the search state.
                if (m_ui.GarageOpen && m_ui.SearchFocused && !m_ui.SearchImeComposing
                    && (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)))
                {
                    m_ui.TryExitSearchFocus(false);
                }

                // ---- Spawn placement mode: mouse picks the spot, LMB confirms, Esc / RMB-click cancels ----
                if (m_placer.Active)
                {
                    UpdatePlacement(rawDt);
                    // Confirming the spot enters drive inside UpdatePlacement; don't feed a stale
                    // hasVehicle=false tick afterwards or it would immediately wipe rail map mode.
                    if (!m_driving) TickNav(rawDt, false, Vector3.zero, 0f, 0f, false);
                    return;
                }

                bool searchBlocked = m_ui.GarageOpen && m_ui.SearchFocused;

                if (!m_driving)
                {
                    if (!searchBlocked && !m_ui.PanelSwapping && inp.ToggleMap)
                    {
                        if (m_ui.MapOpen) m_ui.CloseMap();
                        else OpenMapPanel();
                    }
                    else if (!searchBlocked && !m_ui.PanelSwapping && inp.ToggleGarage)
                    {
                        if (m_ui.GarageOpen) m_ui.CloseGarage();
                        else { m_ui.OpenGarage(); }
                    }
                    else if (!searchBlocked && !m_ui.PanelSwapping && inp.ToggleSettings)
                    {
                        if (m_ui.SettingsOpen) { m_ui.CloseSettings(); S.Save(); }
                        else { m_ui.OpenSettings(); }
                    }
                    TickNav(rawDt, false, Vector3.zero, 0f, 0f, m_ui.MapOpen);
                    ApplyCursorState();
                    return;
                }

                // ---- Driving ----
                if (!searchBlocked && !m_ui.PanelSwapping && inp.ToggleMap)
                {
                    if (m_ui.MapOpen) m_ui.CloseMap();
                    else OpenMapPanel();
                }
                else if (!searchBlocked && !m_ui.PanelSwapping && inp.ToggleSettings)
                {
                    if (m_ui.SettingsOpen) { m_ui.CloseSettings(); S.Save(); }
                    else { m_ui.OpenSettings(); }
                }
                else if (!searchBlocked && !m_ui.PanelSwapping && inp.ToggleGarage)
                {
                    if (m_ui.GarageOpen) m_ui.CloseGarage();
                    else m_ui.OpenGarage();
                }

                bool panelNow = PanelOpen;
                if (panelNow) m_lastResetTapTime = -100f;
                bool focusFreeze = S.PauseVehicleOnFocusLoss && m_focusLostTime >= FocusPauseDelay;
                if (panelNow)
                    m_speedAssist.Clear();
                else if (focusFreeze)
                    m_speedAssist.CancelCruise();
                if (!panelNow && !focusFreeze)
                {
                    if (inp.ExitVehicle)
                    {
                        ExitDrive(true);
                        ApplyCursorState();
                        return;
                    }
                    if (inp.ToggleCamera)
                    {
                        m_camera.ToggleView();
                        m_ui.SetToast(m_camera.ViewName(), 1.2f);
                    }
                    else if (inp.DirectView >= 0)
                    {
                        m_camera.SetView(inp.DirectView);
                        m_ui.SetToast(m_camera.ViewName(), 1.2f);
                    }
                    if (inp.ToggleCollision)
                    {
                        S.CollisionEnabled = !S.CollisionEnabled;
                        S.Dirty = true;
                        m_ui.SetToast(S.CollisionEnabled
                            ? I18n.T("碰撞：开启", "Collision: ON")
                            : I18n.T("碰撞：关闭（穿行模式）", "Collision: OFF"), 1.6f);
                    }
                    if (inp.ToggleClock)
                    {
                        CockpitClock.Toggle();
                        CockpitBuilder.RefreshCenterScreen();
                        m_ui.SetToast(S.ScreenClockGameTime
                            ? I18n.T("中控屏时间：游戏世界时间", "Screen clock: city time")
                            : I18n.T("中控屏时间：现实时间", "Screen clock: real time"), 1.6f);
                    }
                    if (inp.ToggleCruise)
                    {
                        string msg = m_speedAssist.ToggleCruise(m_vehicle);
                        if (!string.IsNullOrEmpty(msg)) m_ui.SetToast(msg, 1.8f);
                    }
                    if (inp.ToggleSpeedLimit)
                    {
                        string msg = m_speedAssist.ToggleLimit(m_vehicle);
                        if (!string.IsNullOrEmpty(msg)) m_ui.SetToast(msg, 1.8f);
                    }
                    if (inp.SpeedTargetDown)
                    {
                        string msg = m_speedAssist.AdjustTarget(-1);
                        if (!string.IsNullOrEmpty(msg)) m_ui.SetToast(msg, 1.6f);
                    }
                    if (inp.SpeedTargetUp)
                    {
                        string msg = m_speedAssist.AdjustTarget(1);
                        if (!string.IsNullOrEmpty(msg)) m_ui.SetToast(msg, 1.6f);
                    }
                    if (inp.ResetVehicle)
                    {
                        if (!(m_vehicle is PlayerVehicle))
                        {
                            m_lastResetTapTime = -100f;
                            ResetVehicle(I18n.T("车辆已复位", "Vehicle reset"));
                        }
                        else
                        {
                            float nowTap = Time.unscaledTime;
                            bool doubleTap = m_lastResetTapTime > 0f
                                && (nowTap - m_lastResetTapTime) <= ResetDoubleTapWindow;
                            if (doubleTap)
                            {
                                m_lastResetTapTime = -100f;
                                ResetVehicleToNearestRoad();
                            }
                            else
                            {
                                m_lastResetTapTime = nowTap;
                                KeyCode rk = GameKeys.Get(S, GameAction.ResetVehicle);
                                string resetToast = rk == KeyCode.None
                                    ? I18n.T("车辆已复位", "Vehicle reset")
                                    : string.Format(I18n.T("车辆已复位 · 连按两次 {0} 回到最近道路",
                                                          "Vehicle reset · double-tap {0} for nearest road"),
                                                    GameKeys.Display(rk));
                                ResetVehicle(resetToast, 2.2f);
                            }
                        }
                    }
                }

                if (m_vehicle == null)
                {
                    TickNav(rawDt, false, Vector3.zero, 0f, 0f, m_ui.MapOpen);
                    ApplyCursorState();
                    return;
                }

                bool freezeOwnVehicle = (panelNow && S.MenuPauseVehicle) || focusFreeze;
                bool waterOn = S.WaterPhysicsEnabled;
                PlayerVehicle waterRoad = m_vehicle as PlayerVehicle;
                if (waterOn)
                {
                    if (waterRoad != null) UpdateVehicleWater(waterRoad);
                }
                else if (m_waterRuntimeActive)
                {
                    // Turning the switch off mid-drive: drop all cached water state immediately
                    // so the car behaves exactly like the old version from this frame on.
                    if (waterRoad != null) waterRoad.SetWaterSurface(false, 0f);
                    m_wasEngineStalled = false;
                    m_hasSafePose = false;
                    m_nextWaterSample = 0f;
                    m_underwaterBlend = 0f;
                    m_underwaterDepth = 0f;
                    m_camWaterValid = false;
                    m_nextCameraWaterSample = 0f;
                }
                m_waterRuntimeActive = waterOn;
                if (simDt > 0.0001f && !freezeOwnVehicle)
                {
                    if (!panelNow)
                    {
                        if (waterRoad != null && waterRoad.EngineStalled)
                        {
                            m_speedAssist.Clear();
                        }
                        else
                        {
                            string assistMsg = m_speedAssist.Apply(m_vehicle, inp, simDt, m_vehicle is RailVehicle);
                            if (!string.IsNullOrEmpty(assistMsg)) m_ui.SetToast(assistMsg, 1.6f);
                        }
                    }
                    RailVehicle rail = m_vehicle as RailVehicle;
                    if (rail != null)
                    {
                        rail.Step(simDt, panelNow ? BuildPanelHoldInput() : inp);
                    }
                    else
                    {
                        PlayerVehicle road = waterRoad;
                        if (road != null)
                        {
                            if (panelNow)
                            {
                                // Hold or coast while a panel is open; simulation still runs so the car rolls to a stop.
                                DriveInput hold = BuildPanelHoldInput();
                                GameBridge.BuildGroundInfo(road, m_ground);
                                GameBridge.ScanObstacles(road, S, m_scan, simDt);
                                road.BeginFrame(m_ground, m_scan, simDt);
                                road.Step(simDt, hold);
                            }
                            else
                            {
                                DriveInput stepIn = inp;
                                GameBridge.BuildGroundInfo(road, m_ground);
                                GameBridge.ScanObstacles(road, S, m_scan, simDt);
                                road.BeginFrame(m_ground, m_scan, simDt);
                                road.Step(simDt, stepIn);
                                if (road.EngineStalled) m_speedAssist.Clear();
                            }

                            if (road.EngineStalled && !m_wasEngineStalled && !panelNow)
                            {
                                KeyCode rk = GameKeys.Get(S, GameAction.ResetVehicle);
                                string stallMsg = rk == KeyCode.None
                                    ? I18n.T("落水：发动机熄火", "In water: engine stalled")
                                    : string.Format(I18n.T("落水：发动机熄火 · 按 {0} 返回最近安全位置",
                                                           "In water: engine stalled · press {0} to recover"),
                                                      GameKeys.Display(rk));
                                m_ui.SetToast(stallMsg, 2.6f);
                            }
                            m_wasEngineStalled = road.EngineStalled;

                            if (waterOn && !panelNow && !road.EngineStalled
                                && road.WaterImmersion <= 0.05f && road.GroundedCount > 0)
                            {
                                Vector3 safeUp = road.Rotation * Vector3.up;
                                if (safeUp.y > 0.45f)
                                {
                                    m_safePoseTimer += rawDt;
                                    if (!m_hasSafePose || m_safePoseTimer >= 0.2f)
                                        RecordSafePose(road);
                                }
                            }

                            if (!panelNow)
                            {
                                // Auto-recover from rollover / extreme fall, but never while water
                                // physics are enabled and the car is in water (manual reset only).
                                bool inWater = waterOn && (road.WaterImmersion > 0.05f || road.EngineStalled);
                                Vector3 up = road.Rotation * Vector3.up;
                                if (!inWater && (up.y < 0.12f || road.Position.y < -50f))
                                    m_flipTimer += simDt;
                                else
                                    m_flipTimer = 0f;
                                if (m_flipTimer > 1.35f)
                                {
                                    m_flipTimer = 0f;
                                    m_lastResetTapTime = -100f;
                                    ResetVehicle(I18n.T("翻车检测：已自动复位", "Flipped: auto-reset"));
                                }
                            }
                        }
                    }
                }

                Vector3 vfwd = m_vehicle.Rotation * Vector3.forward;
                float vYaw = Mathf.Atan2(vfwd.x, vfwd.z) * Mathf.Rad2Deg;
                TickNav(rawDt, true, m_vehicle.Position, vYaw, m_vehicle.SpeedKmh * m_vehicle.WorldSpeedScale, m_ui.MapOpen, m_vehicle is RailVehicle);
                ApplyCursorState();
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("RuntimeBehaviour.Update", e);
            }
        }

        /// <summary>Camera + vehicle visual commit; invoked from EarlyLateUpdate (before RenderManager).</summary>
        public void DriveLate()
        {
            try
            {
                // Runs after every Update but before CameraController.LateUpdate: while one of
                // our panels is open the base-game camera must not react to the wheel or keys.
                UIPanelGuard.SuppressWorldInput(m_ui.GarageOpen || m_ui.SettingsOpen || m_ui.MapOpen);
                float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0f, 0.1f);

                // Smooth hand-back of the camera after leaving the vehicle (also runs while
                // m_driving is already false).
                m_camera.TickExitTransition(dt);

                if (m_driving && m_vehicle != null)
                {
                    bool panel = PanelOpen;
                    m_camera.Apply(m_vehicle, m_lastInput, S, dt, panel);
                    if (m_vehicleRenderer != null && m_camera.Cam != null && m_camera.ViewMode != DriveCamera.ViewCockpit)
                        m_vehicleRenderer.Draw(m_camera.Cam);
                    // 3D route guide (ribbon + flow markers + destination halo). Hidden while a panel/map is open.
                    m_guide.Draw(!panel && m_camera.Cam != null, S, m_nav, m_vehicle.Position, dt, m_vehicle.SpeedKmh);
                }

                // Tunnel interior visibility/traffic state must be decided after this frame's drive camera
                // has been committed, but before RenderManager.LateUpdate consumes the camera and renders.
                try { TunnelInterior.Tick(); }
                catch (Exception te) { CHLog.ErrorOnce("TunnelInterior.Tick", te); }

                if (S.WaterPhysicsEnabled)
                {
                    UpdateUnderwaterVisual(dt);
                }
                else if (m_underwaterBlend != 0f || m_underwaterDepth != 0f || m_camWaterValid)
                {
                    m_underwaterBlend = 0f;
                    m_underwaterDepth = 0f;
                    m_camWaterValid = false;
                    m_nextCameraWaterSample = 0f;
                }

                // Tire skid marks + light tire smoke. They keep fading and drawing after exiting the
                // vehicle (emitAllowed is false when not driving or while one of our panels is open).
                try
                {
                    Camera fxCam = m_camera.Cam;
                    if (fxCam == null) fxCam = GameBridge.MainCamera;
                    PlayerVehicle roadFx = m_vehicle as PlayerVehicle;
                    bool focusFrozen = S.PauseVehicleOnFocusLoss && m_focusLostTime >= FocusPauseDelay;
                    bool emitFx = m_driving && !PanelOpen && !focusFrozen && roadFx != null
                                  && roadFx.WaterImmersion < 0.15f;
                    m_tireFx.UpdateAndDraw(S, roadFx, fxCam, dt, emitFx);
                }
                catch (Exception fxEx)
                {
                    CHLog.ErrorOnce("TireEffects", fxEx);
                }

                if (m_placer.Active)
                {
                    // Refresh against the newest map camera without advancing the Q/E timer twice.
                    m_placer.Tick(0f);
                    m_placer.Draw();
                }

                if (m_fadeRenderer != null)
                {
                    bool alive = m_fadeRenderer.AdvanceFade(dt);
                    m_fadeRenderer.Draw(null);
                    if (!alive)
                    {
                        GameObject dead = m_fadeRoot;
                        m_fadeRoot = null;
                        m_fadeRenderer = null;
                        if (dead != null) UnityEngine.Object.Destroy(dead);
                    }
                }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("RuntimeBehaviour.DriveLate", e);
            }
        }

        private void OnGUI()
        {
            try
            {
                if (!GameBridge.IsGameReady() && !m_driving) return;
                if (!m_uiHooked) HookUi();
                m_hud.Driving = m_driving && m_vehicle != null;
                m_hud.Placing = m_placer.Active;
                if (m_placer.Active)
                {
                    m_hud.PlaceHasSpot = m_placer.HasSpot;
                    m_hud.PlaceValid = m_placer.Valid;
                    m_hud.PlaceOnRoad = m_placer.OnRoad;
                    m_hud.PlaceRail = m_placer.IsRail;
                    m_hud.PlaceReason = m_placer.Reason;
                    m_hud.PlaceYawOffset = m_placer.YawOffsetDeg;
                }
                if (m_hud.Driving)
                {
                    IDriveVehicle v = m_vehicle;
                    RailVehicle rail = v as RailVehicle;
                    m_hud.SpeedKmh = v.SpeedKmh;
                    m_hud.Rpm = v.Rpm;
                    m_hud.IdleRpm = v.Spec.IdleRpm;
                    m_hud.RedlineRpm = v.Spec.RedlineRpm;
                    m_hud.GearText = v.GearText;
                    m_hud.Handbrake = m_lastInput != null && m_lastInput.Handbrake;
                    m_hud.Rail = rail != null;
                    m_hud.OnRoad = v.OnRoad;
                    m_hud.CollisionEnabled = rail == null && S.CollisionEnabled
                                             && (S.CollideBuildings || S.CollideVehicles || S.CollidePedestrians);
                    m_hud.ViewName = m_camera.ViewName();
                    m_hud.UsingGamepad = m_lastInput != null && m_lastInput.UsingGamepad;
                    m_hud.AssistMode = (int)m_speedAssist.Mode;
                    m_hud.AssistTargetKmh = m_speedAssist.TargetKmh;
                    m_hud.AssistChangedAt = m_speedAssist.LastChangeTime;
                }
                m_placer.DrawOverlay();
                m_ui.UnderwaterBlend = m_underwaterBlend;
                m_ui.UnderwaterDepth = m_underwaterDepth;
                m_ui.Draw(S, m_hud);
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("RuntimeBehaviour.OnGUI", e);
            }
        }

        /// <summary>Throttled water-surface sampling for the driven road vehicle (10 Hz).</summary>
        private void UpdateVehicleWater(PlayerVehicle road)
        {
            if (road == null) return;
            float now = Time.unscaledTime;
            if (now < m_nextWaterSample) return;
            m_nextWaterSample = now + 0.1f;
            float wx, wz;
            road.GetCenterXZ(out wx, out wz);
            float wy;
            bool hasWater = GameBridge.TryGetWaterSurface(wx, wz, out wy);
            if (hasWater)
            {
                if (road.Position.y >= wy)
                {
                    hasWater = false; // above the surface (bridges, high roads, dry land)
                }
                else
                {
                    // A road tunnel / underground passage below a lake is not submerged just
                    // because its altitude is below the surface above: terrain above is a roof.
                    float terrainY = GameBridge.SampleTerrainY(wx, wz, road.Position.y);
                    if (terrainY > road.Position.y + 2f) hasWater = false;
                }
            }
            road.SetWaterSurface(hasWater, hasWater ? wy : 0f);
        }

        private void RecordSafePose(PlayerVehicle road)
        {
            if (road == null) return;
            Vector3 f = road.Rotation * Vector3.forward;
            f.y = 0f;
            if (f.sqrMagnitude < 0.0001f) f = Vector3.forward;
            f.Normalize();
            m_safePose = road.Position;
            m_safeRot = Quaternion.LookRotation(f, Vector3.up);
            m_hasSafePose = true;
            m_safePoseTimer = 0f;
        }

        /// <summary>
        /// Simple underwater screen effect: one smooth blend driven by the actual camera altitude
        /// vs. the local water surface (10 Hz sample). Fades in/out smoothly; all drawing is one
        /// pre-baked overlay plus two scrolling caustic quads.
        /// </summary>
        private void UpdateUnderwaterVisual(float dt)
        {
            bool underwater = false;
            float depth = 0f;
            if (m_driving && m_vehicle != null && m_camera.Cam != null)
            {
                Vector3 cp = m_camera.Cam.transform.position;
                float now = Time.unscaledTime;
                if (now >= m_nextCameraWaterSample)
                {
                    m_nextCameraWaterSample = now + 0.1f;
                    float wy;
                    bool hasWater = GameBridge.TryGetWaterSurface(cp.x, cp.z, out wy);
                    if (hasWater)
                    {
                        if (cp.y >= wy)
                        {
                            hasWater = false; // camera is above the water surface
                        }
                        else
                        {
                            float terrainY = GameBridge.SampleTerrainY(cp.x, cp.z, cp.y);
                            if (terrainY > cp.y + 2f) hasWater = false;
                        }
                    }
                    m_camWaterValid = hasWater;
                    m_camWaterY = hasWater ? wy : 0f;
                }
                if (m_camWaterValid)
                {
                    float d = m_camWaterY - cp.y;
                    if (d > 0f) { underwater = true; depth = d; }
                }
            }
            if (!underwater && m_underwaterBlend <= 0.0001f && m_underwaterDepth <= 0.0001f)
            {
                m_underwaterBlend = 0f;
                m_underwaterDepth = 0f;
                return;
            }
            float target = underwater
                ? Mathf.Clamp01(0.32f + Mathf.Clamp01(depth / 2.2f) * 0.68f)
                : 0f;
            float tau = underwater ? 0.10f : 0.20f;
            m_underwaterBlend = Mathf.Lerp(m_underwaterBlend, target,
                1f - Mathf.Exp(-Mathf.Max(0f, dt) / tau));
            if (!underwater && m_underwaterBlend < 0.002f) m_underwaterBlend = 0f;
            float depthTarget = underwater ? depth : 0f;
            m_underwaterDepth = Mathf.Lerp(m_underwaterDepth, depthTarget,
                1f - Mathf.Exp(-Mathf.Max(0f, dt) / 0.12f));
            if (!underwater && m_underwaterDepth < 0.01f) m_underwaterDepth = 0f;
        }

        /// <summary>
        /// Keeps the cursor state only in the states this mod owns:
        /// - driving: locked/hidden unless one of our panels is open;
        /// - outside driving: visible/unlocked only while one of our panels is open.
        /// In normal city view and spawn placement the base-game CameraController / tool owns
        /// the cursor (it hides and locks the pointer while the camera is rotated with MMB).
        /// Writing visible=true every frame there fights the vanilla logic and makes the
        /// pointer flicker, so idle states must not touch Cursor at all.
        /// </summary>
        private void ApplyCursorState()
        {
            if (m_driving)
            {
                bool panel = PanelOpen;
                DriveCamera.SetCursorLocked(!panel);
                return;
            }

            if (!PanelOpen) return;

            try
            {
                if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
                if (!Cursor.visible) Cursor.visible = true;
            }
            catch { }
        }

        private bool HandleSpawn(VehicleEntry entry)
        {
            if (entry == null || entry.Info == null)
            {
                m_ui.SetToast(I18n.T("无效的车型", "Invalid vehicle"));
                return false;
            }
            string err;
            VehicleSpec spec = VehicleSpec.FromInfo(entry.Info, out err);
            if (spec == null)
            {
                m_ui.SetToast(I18n.T("无法适配该车型：", "Cannot adapt vehicle: ") + err, 3.0f);
                return false;
            }
            if (m_driving) ExitDrive(false, false);
            if (m_placer.Active) m_placer.Dispose();
            if (!m_placer.Begin(entry, out err))
            {
                m_ui.SetToast(I18n.T("无法开始选点：", "Cannot start placement: ") + err, 3.0f);
                return false;
            }
            m_placeRmbDown = false;
            m_ui.CloseGarage();
            m_ui.SetToast(string.Format(
                I18n.T("选点召唤 {0}：在地图上移动鼠标 · 左键确认 · Esc/右键取消 · Q/E 旋转车头",
                       "Place {0}: move mouse on the map · LMB confirm · Esc/RMB cancel · Q/E rotate"),
                spec.LocalName), 4.0f);
            ApplyCursorState();
            return true;
        }

        private static bool PointerOverVanillaUi()
        {
            try
            {
                ToolManager tm = Singleton<ToolManager>.instance;
                if (tm != null && tm.m_properties != null && tm.m_properties.IsInsideUI) return true;
            }
            catch { }
            return false;
        }

        private void UpdatePlacement(float dt)
        {
            m_placer.Tick(dt);
            bool overUi = PointerOverVanillaUi();

            // RMB click (no drag) cancels; RMB drag is left alone so the map camera can rotate.
            if (Input.GetMouseButtonDown(1) && !overUi)
            {
                m_placeRmbDown = true;
                m_placeRmbPos = Input.mousePosition;
                m_placeRmbTime = Time.unscaledTime;
            }
            if (m_placeRmbDown)
            {
                if (Input.GetMouseButtonUp(1))
                {
                    m_placeRmbDown = false;
                    Vector3 dp = Input.mousePosition - m_placeRmbPos;
                    if (!overUi && dp.sqrMagnitude < 8f * 8f && Time.unscaledTime - m_placeRmbTime < 0.45f)
                    {
                        CancelPlacement();
                        return;
                    }
                }
                else if (!Input.GetMouseButton(1))
                {
                    m_placeRmbDown = false;
                }
            }

            if (Input.GetMouseButtonDown(0) && !overUi)
            {
                if (m_placer.Valid) ConfirmPlacement();
                else
                {
                    string msg = m_placer.Reason == 4 ? I18n.T("视角太远，请拉近视角后再放置", "View too far — zoom in to place")
                        : m_placer.Reason == 5 ? I18n.T("此处附近没有可用的轨道，请把鼠标移到轨道/轨道道路附近", "No matching track nearby — point at a rail line or tram road")
                        : m_placer.Reason == 1 ? I18n.T("此处无法召唤：水面", "Cannot spawn here: water")
                        : m_placer.Reason == 2 ? I18n.T("此处无法召唤：建筑物", "Cannot spawn here: building")
                        : I18n.T("请把鼠标移到道路或轨道上", "Point at a road or rail line");
                    m_ui.SetToast(msg, 1.4f);
                }
                return;
            }
            ApplyCursorState();
        }

        private void ConfirmPlacement()
        {
            if (!m_placer.Active || !m_placer.Valid) return;
            VehicleEntry entry = m_placer.Entry;
            Vector3 ground = m_placer.Pos;
            Quaternion rot = m_placer.Rot;
            bool spotOnRoad = m_placer.OnRoad;
            RailTrack.PoseState railPose = m_placer.RailPose;
            bool hasRailPose = m_placer.HasRailPose;
            m_placer.Dispose();
            m_placeRmbDown = false;
            bool ok = EnterDrive(entry, true, ground, rot, spotOnRoad, hasRailPose, railPose);
            if (!ok) m_ui.OpenGarage();
            ApplyCursorState();
        }

        private void CancelPlacement()
        {
            if (!m_placer.Active) return;
            m_placer.Dispose();
            m_placeRmbDown = false;
            m_ui.OpenGarage();
            m_ui.SetToast(I18n.T("已取消选点", "Placement cancelled"), 1.4f);
            ApplyCursorState();
        }

        private bool EnterDrive(VehicleEntry entry)
        {
            return EnterDrive(entry, false, Vector3.zero, Quaternion.identity, false, false, new RailTrack.PoseState());
        }

        private bool EnterDrive(VehicleEntry entry, bool hasSpot, Vector3 spotGround, Quaternion spotRot, bool spotOnRoad,
            bool hasRailPose, RailTrack.PoseState railPose)
        {
            string err;
            VehicleSpec spec = VehicleSpec.FromInfo(entry.Info, out err);
            if (spec == null)
            {
                m_ui.SetToast(I18n.T("无法适配该车型：", "Cannot adapt vehicle: ") + err, 3.0f);
                return false;
            }

            Vector3 spawnPos;
            Quaternion spawnRot;
            if (hasSpot)
            {
                spawnPos = new Vector3(spotGround.x, spotGround.y + (spec.IsRail ? 0f : 0.12f), spotGround.z);
                spawnRot = spotRot;
                CHLog.Info(string.Format("Spawn(place): pos={0} onRoad={1} heading={2} rail={3}",
                    spawnPos, spotOnRoad, spotRot * Vector3.forward, spec.IsRail));
            }
            else
            {
                Camera viewCam = null;
                Vector3 camPos = Vector3.zero;
                Vector3 camFwd = Vector3.forward;
                try
                {
                    CameraController cc = ToolsModifierControl.cameraController;
                    if (cc != null)
                    {
                        camPos = cc.m_currentPosition;
                        if (cc.m_camera != null)
                        {
                            viewCam = cc.m_camera;
                            camFwd = viewCam.transform.forward;
                        }
                    }
                    if (viewCam == null)
                    {
                        viewCam = GameBridge.MainCamera;
                        if (viewCam != null)
                        {
                            camPos = viewCam.transform.position;
                            camFwd = viewCam.transform.forward;
                        }
                    }
                }
                catch { }

                // Aim at what the camera is looking at (works both at street level and in the zoomed-out map view).
                Vector3 fwdH = camFwd; fwdH.y = 0f;
                if (fwdH.sqrMagnitude < 0.0001f)
                {
                    Vector3 aim = GameBridge.GetViewGroundPoint(viewCam, camPos.y);
                    fwdH = aim - camPos; fwdH.y = 0f;
                }
                if (fwdH.sqrMagnitude < 0.0001f) fwdH = Vector3.forward;
                fwdH.Normalize();

                bool onRoad;
                Vector3 roadForward;
                Vector3 ground = GameBridge.FindSpawnPoint(viewCam, camPos, fwdH, out onRoad, out roadForward);
                if (!onRoad && GameBridge.IsWaterAt(ground.x, ground.z, ground.y))
                {
                    m_ui.SetToast(I18n.T("此处无法召唤：水面", "Cannot spawn here: water"), 2f);
                    return false;
                }
                spawnPos = new Vector3(ground.x, ground.y + 0.12f, ground.z);
                CHLog.Info(string.Format("Spawn: pos={0} onRoad={1} heading={2}", spawnPos, onRoad, roadForward));
                spawnRot = Quaternion.LookRotation(roadForward, Vector3.up);
            }

            if (spec.IsRail)
            {
                Vector3 lanePos, laneDir;
                Quaternion laneRot;
                RailTrack.PoseState foundPose;
                if (hasRailPose && railPose.LaneId != 0 && RailTrack.TryGetPose(ref railPose, out lanePos, out laneRot))
                {
                    spawnPos = lanePos;
                    spawnRot = laneRot;
                }
                else if (RailTrack.TryFindLaneAt(spawnPos, spawnRot * Vector3.forward, spec.Rail, out foundPose, out lanePos, out laneDir))
                {
                    railPose = foundPose;
                    spawnPos = lanePos;
                    spawnRot = Quaternion.LookRotation(laneDir, Vector3.up);
                }
                else
                {
                    m_ui.SetToast(I18n.T("此处附近没有可用的轨道", "No matching track nearby"), 2.4f);
                    return false;
                }
                hasRailPose = true;
            }

            GameObject root = null;
            try
            {
                root = new GameObject("CityHorizon_PlayerVehicle");
                root.transform.position = spawnPos;
                root.transform.rotation = spawnRot;
                Transform body = GameBridge.CreateVehicleVisual(spec, root.transform);
                if (body == null)
                {
                    UnityEngine.Object.Destroy(root);
                    m_ui.SetToast(I18n.T("该车型缺少可用的车体模型", "Vehicle has no usable mesh"), 3f);
                    return false;
                }

                if (spec.IsRail)
                {
                    RailVehicle rv = new RailVehicle();
                    rv.Init(spec, S, spawnPos, spawnRot, root.transform, body, railPose);
                    m_vehicle = rv;
                }
                else
                {
                    PlayerVehicle pv = new PlayerVehicle();
                    pv.Init(spec, S, spawnPos, spawnRot, root.transform, body);
                    m_vehicle = pv;
                }
                m_vehicleRenderer = root.AddComponent<VehicleMeshRenderer>();
                VehiclePaint.Swatch[] paintPalette = entry.PaintPalette;
                if (paintPalette == null || paintPalette.Length == 0)
                    paintPalette = VehiclePaint.BuildPalette(entry.Info);
                int paintChannel = VehiclePaint.ResolvePaletteChannel(paintPalette, S.GetPaintChannel(entry.PrefabName));
                m_vehicleRenderer.Setup(entry.Info, m_vehicle, paintChannel);
                m_driving = true;
                m_flipTimer = 0f;
                m_lastResetTapTime = -100f;
                m_focusLostTime = 0f;
                m_speedAssist.Clear();
                m_lastInput = new DriveInput();
                GameBridge.ResetGroundTracking();
                m_wasEngineStalled = false;
                m_nextWaterSample = 0f;
                m_safePoseTimer = 0f;
                m_hasSafePose = false;
                m_underwaterBlend = 0f;
                m_underwaterDepth = 0f;
                m_nextCameraWaterSample = 0f;
                m_camWaterValid = false;
                m_waterRuntimeActive = S.WaterPhysicsEnabled;
                PlayerVehicle roadInit = m_vehicle as PlayerVehicle;
                if (roadInit != null && S.WaterPhysicsEnabled) RecordSafePose(roadInit);
                S.LastVehicle = entry.Index;
                S.Dirty = true;

                m_camera.Enter(m_vehicle, S);
                if (!m_camera.Active)
                {
                    CHLog.Warn("Camera takeover failed; aborting drive.");
                    m_driving = false;
                    m_vehicle = null;
                    UnityEngine.Object.Destroy(root);
                    m_ui.SetToast(I18n.T("相机接管失败", "Camera takeover failed"), 3f);
                    return false;
                }

                m_ui.CloseAll();
                m_nav.OnVehicleEntered(spec.IsRail);
                m_ui.SetToast(string.Format(
                    I18n.T("已召唤 {0} · {1} 退出 · {2} 切视角 · {3} 设置", "Driving {0} · {1} exit · {2} view · {3} settings"),
                    spec.LocalName,
                    GameKeys.Display(GameKeys.Get(S, GameAction.ExitVehicle)),
                    GameKeys.Display(GameKeys.Get(S, GameAction.CycleCamera)),
                    GameKeys.Display(GameKeys.Get(S, GameAction.Settings))), 2.8f);
                ApplyCursorState();
                return true;
            }
            catch (Exception e)
            {
                CHLog.Error("EnterDrive failed", e);
                try { if (root != null) UnityEngine.Object.Destroy(root); } catch { }
                m_driving = false;
                m_vehicle = null;
                try { m_camera.Exit(); } catch { }
                m_ui.SetToast(I18n.T("召唤失败：", "Spawn failed: ") + e.Message, 3f);
                return false;
            }
        }

        private void ResetVehicle(string toast, float toastSeconds = 1.5f)
        {
            if (m_vehicle == null) return;
            try
            {
                RailVehicle rail = m_vehicle as RailVehicle;
                if (rail != null)
                {
                    if (!rail.ResetOnTrack(rail.Position, rail.Rotation))
                    {
                        m_ui.SetToast(I18n.T("附近没有可用轨道，无法复位", "No track nearby to reset onto"), 1.8f);
                        return;
                    }
                    m_speedAssist.Clear();
                    m_camera.ResetLook();
                    if (!string.IsNullOrEmpty(toast)) m_ui.SetToast(toast, toastSeconds);
                    return;
                }
                PlayerVehicle road = m_vehicle as PlayerVehicle;
                if (road == null) return;
                if (S.WaterPhysicsEnabled && (road.WaterImmersion > 0.05f || road.EngineStalled))
                {
                    if (TryResetPlayerVehicleToLastSafe(toastSeconds)) return;
                    ResetVehicleToNearestRoad();
                    return;
                }
                Vector3 pos = road.Position;
                Vector3 f = road.Rotation * Vector3.forward;
                f.y = 0f;
                if (f.sqrMagnitude < 0.0001f) f = Vector3.forward;
                f.Normalize();
                bool roadOnSurface;
                float gy = GameBridge.SampleGroundY(pos.x, pos.z, pos.y, out roadOnSurface);
                Quaternion rot = Quaternion.LookRotation(f, Vector3.up);
                road.ResetOnGround(new Vector3(pos.x, gy + 0.12f, pos.z), rot);
                m_speedAssist.Clear();
                m_focusLostTime = 0f;
                m_flipTimer = 0f;
                m_wasEngineStalled = false;
                m_nextWaterSample = 0f;
                m_camera.ResetLook();
                RecordSafePose(road);
                if (!string.IsNullOrEmpty(toast)) m_ui.SetToast(toast, toastSeconds);
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("ResetVehicle", e);
            }
        }

        private bool TryResetPlayerVehicleToLastSafe(float toastSeconds)
        {
            PlayerVehicle road = m_vehicle as PlayerVehicle;
            if (road == null || !m_hasSafePose) return false;
            try
            {
                Vector3 p = m_safePose;
                bool onRoad;
                float gy = GameBridge.SampleGroundY(p.x, p.z, p.y, out onRoad);
                if (!GameBridge.IsPointDry(p.x, p.z, gy)) return false;
                road.ResetOnGround(new Vector3(p.x, gy + 0.12f, p.z), m_safeRot);
                GameBridge.ResetGroundTracking();
                m_speedAssist.Clear();
                m_focusLostTime = 0f;
                m_flipTimer = 0f;
                m_lastResetTapTime = -100f;
                m_wasEngineStalled = false;
                m_nextWaterSample = 0f;
                m_camera.ResetLook();
                RecordSafePose(road);
                m_ui.SetToast(I18n.T("落水：已返回最后安全道路", "In water: returned to last safe road"), toastSeconds);
                return true;
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("TryResetPlayerVehicleToLastSafe", e);
                return false;
            }
        }

        private void ResetVehicleToNearestRoad()
        {
            PlayerVehicle road = m_vehicle as PlayerVehicle;
            if (road == null) return;
            try
            {
                Vector3 from = road.Position;
                Vector3 f = road.Rotation * Vector3.forward;
                f.y = 0f;
                if (f.sqrMagnitude < 0.0001f) f = Vector3.forward;
                f.Normalize();

                Vector3 pos, dir;
                float dist;
                if (!GameBridge.TryFindNearestRoad(from, f, out pos, out dir, out dist, true))
                {
                    m_ui.SetToast(I18n.T("附近没有可用道路", "No usable road nearby"), 1.8f);
                    return;
                }
                Vector3 d = dir;
                d.y = 0f;
                if (d.sqrMagnitude < 0.0001f) d = f;
                d.Normalize();
                Quaternion rot = Quaternion.LookRotation(d, Vector3.up);
                road.ResetOnGround(new Vector3(pos.x, pos.y + 0.12f, pos.z), rot);
                GameBridge.ResetGroundTracking();
                m_speedAssist.Clear();
                m_focusLostTime = 0f;
                m_flipTimer = 0f;
                m_lastResetTapTime = -100f;
                m_wasEngineStalled = false;
                m_nextWaterSample = 0f;
                m_camera.ResetLook();
                RecordSafePose(road);
                m_ui.SetToast(string.Format(I18n.T("已复位到最近道路（{0:0} 米）", "Reset to nearest road ({0:0} m)"), dist), 1.9f);
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("ResetVehicleToNearestRoad", e);
            }
        }

        private void ClearFade()
        {
            if (m_fadeRoot != null)
            {
                try { UnityEngine.Object.Destroy(m_fadeRoot); } catch { }
            }
            m_fadeRoot = null;
            m_fadeRenderer = null;
        }

        private void ExitDrive(bool showToast, bool animated = true)
        {
            if (!m_driving) return;
            try { SyncPanelSimulationPause(false); } catch { }
            m_driving = false;
            m_speedAssist.Clear();
            m_focusLostTime = 0f;
            m_lastResetTapTime = -100f;
            m_wasEngineStalled = false;
            m_nextWaterSample = 0f;
            m_camWaterValid = false;
            m_nextCameraWaterSample = 0f;
            m_waterRuntimeActive = false;
            try
            {
                if (animated)
                {
                    Vector3 carEnd = m_vehicle != null ? m_vehicle.Position : Vector3.zero;
                    m_camera.BeginExit(S.ExitViewMode, carEnd, 0.45f);
                }
                else
                {
                    m_camera.Exit();
                }
            }
            catch (Exception e) { CHLog.Error("ExitDrive camera", e); }

            try
            {
                if (m_vehicle != null && m_vehicle.Root != null)
                {
                    if (animated && m_vehicleRenderer != null)
                    {
                        ClearFade();
                        m_fadeRoot = m_vehicle.Root.gameObject;
                        m_fadeRenderer = m_vehicleRenderer;
                        m_fadeRenderer.BeginFadeOut(0.6f);
                    }
                    else
                    {
                        UnityEngine.Object.Destroy(m_vehicle.Root.gameObject);
                    }
                }
            }
            catch (Exception e) { CHLog.ErrorOnce("ExitDrive fade", e); }

            m_vehicle = null;
            m_vehicleRenderer = null;
            m_input.ResetDriving();
            try { S.Save(); } catch { }
            m_ui.CloseAll();
            try
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
            catch { }
            if (showToast) m_ui.SetToast(I18n.T("已下车，城市交通照常运行", "Exited vehicle. City traffic is untouched."), 1.8f);
        }

        private void CleanupAll()
        {
            try
            {
                try { SyncPanelSimulationPause(false); } catch { }
                m_speedAssist.Clear();
                m_focusLostTime = 0f;
                m_wasEngineStalled = false;
                m_hasSafePose = false;
                m_underwaterBlend = 0f;
                m_underwaterDepth = 0f;
                m_camWaterValid = false;
                m_nextCameraWaterSample = 0f;
                m_waterRuntimeActive = false;
                if (m_placer.Active) m_placer.Dispose();
                if (m_driving) ExitDrive(false, false);
                try { m_camera.Exit(); } catch { }
                ClearFade();
                m_ui.CloseAll();
                m_guide.Dispose();
                try { m_tireFx.Clear(); } catch { }
                m_nav.ResetCity();
                try { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; } catch { }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("CleanupAll", e);
            }
        }

        private void OnDestroy()
        {
            try
            {
                try { SyncPanelSimulationPause(false); } catch { }
                m_speedAssist.Clear();
                m_focusLostTime = 0f;
                VanillaKeyGuard.Restore();
                ThirdPartyKeyGuard.Release();
                try { m_placer.Dispose(); } catch { }
                if (m_driving)
                {
                    try { m_camera.Exit(); } catch { }
                    if (m_vehicle != null && m_vehicle.Root != null)
                        UnityEngine.Object.Destroy(m_vehicle.Root.gameObject);
                    m_vehicle = null;
                    m_vehicleRenderer = null;
                    m_driving = false;
                }
                try { m_camera.Exit(); } catch { }
                ClearFade();
                try { m_launcher.Shutdown(); } catch { }
                m_ui.CloseAll();
                try { m_ui.Dispose(); } catch { }
                try { m_guide.Dispose(); } catch { }
                try { m_tireFx.Dispose(); } catch { }
                m_nav.ResetCity();
                try { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; } catch { }
            }
            catch { }
        }
    }

    public static class ModSettingsUI
    {
        public static void Build(UIHelperBase helper)
        {
            if (helper == null) return;
            ModSettings s = ModSettings.Current;

            // Native mod options are only a compact quick-start page; the full driving panel
            // and the garage/map panels live in-game, so list their current shortcuts right at
            // the top as the first header (bindings are rebindable in the F10 panel).
            string keySettings = GameKeys.Display(GameKeys.Get(s, GameAction.Settings));
            string keyGarage = GameKeys.Display(GameKeys.Get(s, GameAction.Garage));
            string keyMap = GameKeys.Display(GameKeys.Get(s, GameAction.Map));
            helper.AddGroup(string.Format(
                I18n.T("★ 载入城市后：{0} 完整设置 · {1} 打开车库 · {2} 打开地图",
                       "★ In-game: {0} full settings · {1} open garage · {2} open map"),
                keySettings, keyGarage, keyMap));

            UIHelperBase basics = helper.AddGroup(string.Format(
                I18n.T("City Horizon {0} · 基础设置", "City Horizon {0} · Basics"), CityHorizonMod.Version));
            if (basics == null) basics = helper;

            string[] langOptions = {
                I18n.T("自动（跟随系统）", "Auto (system)"),
                "中文",
                "English"
            };
            int langIndex = Mathf.Clamp(s.Language, 0, 2);
            basics.AddDropdown(I18n.T("界面语言 · 重开本页后生效", "Interface language · reopen to apply"), langOptions, langIndex, delegate(int v)
            {
                s.Language = Mathf.Clamp(v, 0, 2);
                s.Dirty = true;
                s.Save();
            });

            string[] viewOptions = new string[DriveCamera.ViewCount];
            for (int i = 0; i < DriveCamera.ViewCount; i++) viewOptions[i] = DriveCamera.ViewNameFor(i);
            int viewIndex = Mathf.Clamp(s.DefaultView, 0, DriveCamera.ViewCount - 1);
            basics.AddDropdown(I18n.T("默认驾驶视角", "Default driving view"), viewOptions, viewIndex, delegate(int v)
            {
                s.DefaultView = Mathf.Clamp(v, 0, DriveCamera.ViewCount - 1);
                s.Dirty = true;
                s.Save();
            });

            basics.AddCheckbox(I18n.T("匹配原版车流速度 · 世界速度 ×2.16", "Match vanilla traffic speed · world speed x2.16"),
                s.MatchVanillaTrafficSpeed, delegate(bool v)
            {
                s.MatchVanillaTrafficSpeed = v; s.Dirty = true; s.Save();
            });
            basics.AddCheckbox(I18n.T("隐藏驾驶 HUD", "Hide driving HUD"), s.HideHud, delegate(bool v)
            {
                s.HideHud = v; s.Dirty = true; s.Save();
            });
            basics.AddCheckbox(I18n.T("开启动态模糊", "Enable motion blur"), s.MotionBlurEnabled, delegate(bool v)
            {
                s.MotionBlurEnabled = v; s.Dirty = true; s.Save();
            });

            basics.AddButton(I18n.T("恢复默认设置 · 重开本页后刷新显示", "Reset all settings to defaults · reopen to refresh"), delegate
            {
                s.ResetToDefaults();
                s.Save();
                CHLog.Info("Settings reset from content manager UI.");
            });
        }
    }
}