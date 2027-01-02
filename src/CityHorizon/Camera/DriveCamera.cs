using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using ColossalFramework;
using ColossalFramework.UI;
using UnityEngine;
using UnityStandardAssets.ImageEffects;

namespace CityHorizon
{
    /// <summary>
    /// Takes over the game's main camera while driving. Ten views:
    /// 0 cockpit, 1 hood, 2 bumper, 3 chase, 4 roof, 5 close chase,
    /// 6 drone, 7 side tracking, 8 wheel, 9 orbit showcase.
    /// The camera is positioned from the freshest physics state in LateUpdate (submitted from
    /// EarlyLateUpdate, before RenderManager) so there is no extra frame of latency.
    /// Every view is kept above the rendered surface (road deck or terrain) and the boom of the
    /// external views is swept against crests between the car and the lens, so the camera can
    /// no longer sink through the ground when driving over hills, ramps, bridges or kerbs.
    /// Ground queries are anchored to the vehicle's own road level: an overpass, bridge or
    /// elevated ramp ABOVE the car is a ceiling, never a floor, so passing under interchanges
    /// no longer lifts the camera, and in tunnels the hill roof is ignored in favour of the
    /// tunnel road.
    /// </summary>
    public class DriveCamera
    {
        public const int ViewCockpit = 0;
        public const int ViewHood = 1;
        public const int ViewBumper = 2;
        public const int ViewChase = 3;
        public const int ViewRoof = 4;
        public const int ViewCloseChase = 5;
        public const int ViewDrone = 6;
        public const int ViewSide = 7;
        public const int ViewWheel = 8;
        public const int ViewOrbit = 9;
        public const int ViewCount = 10;

        public int ViewMode;

        /// <summary>
        /// Near clip plane used while driving. It must stay reasonably large: CS1's deferred
        /// lighting pass (light volumes) breaks down with a tiny near plane, so the old 0.04
        /// value made a large share of frames drop their local lights at night (flickering
        /// street lamps, dark roads). The old measurements suggested 0.5 and 1.0 were
        /// equivalent, but under the current VolumetricClouds light-material replacement
        /// 0.5 still leaves road-specific single-frame light drops; 1.0 (the same value
        /// FPS Camera / IOperateIt uses) removes them completely.
        /// </summary>
        public const float DriveNearClip = 1.0f;

        // Camera height above the rendered ground. Ground-facing rigid views are kept clear of
        // the near plane by their own anchors (the bumper view derives a minimum height from
        // its widest FOV below); this minimum keeps the remaining views above the road surface.
        private const float RigidClearance = 0.45f;   // cockpit / hood / bumper / roof / wheel
        private const float BoomClearance = 0.68f;    // camera end of external boom views
        private const float BoomLineClearance = 0.38f; // look-target -> camera line (crest sweep)
        // Default chase elevation is the old maximum upward free-look limit in chase view
        // (-35 deg look pitch * 0.35 orbit factor): a more top-down view for easier observation.
        private const float ChaseBaseOrbitPitch = -12.25f;

        public bool Active { get { return m_active; } }
        public Camera Cam { get { return m_cam; } }
        public CockpitVisual Cockpit { get { return m_cockpit; } }

        private bool m_active;
        private Camera m_cam;
        private CameraController m_gameCam;
        private TiltShiftEffect m_tilt;
        private DepthOfField m_dof;
        private bool m_savedTiltEnabled, m_savedDofEnabled;

        private Rect m_savedRect = CameraController.kFullScreenWithoutMenuBarRect;
        private float m_savedFov = 60f;
        private float m_savedNear = 0.3f;
        private float m_savedFar = 1000f;
        private float m_savedShadow = 200f;
        private bool m_shadowRestored = true;
        private Vector3 m_savedPos;
        private Quaternion m_savedRot;

        // Smooth hand-back to the vanilla map camera (exit animation).
        private bool m_transitioning;
        private float m_exitT;
        private float m_exitDuration = 0.45f;
        private Vector3 m_exitFromPos, m_exitToPos;
        private Quaternion m_exitFromRot, m_exitToRot;
        private float m_exitFromFov, m_exitToFov;
        private float m_exitFromNear, m_exitToNear;
        private float m_exitFromFar, m_exitToFar;

        private bool m_savedNotif, m_savedBorders, m_savedDistrict, m_savedRoadNames;
        private bool m_savedTutorial, m_savedDisaster, m_savedProp;
        private bool m_uiHidden;
        // Lightweight UI hiding state. We deliberately avoid UIView.Show(false/true): disabling
        // UIView calls OnDisable (cheap) but re-enabling it runs OnEnable -> OnResolutionChanged,
        // which walks every UIComponent in the tree, sorts them and calls PerformLayout on each.
        // With a heavily modded UI that single call froze the main thread for ~0.3 s right as
        // driving ended. Instead UIView stays enabled; we only suspend its renderer / UI camera /
        // UIInput while driving, so restoring the UI is a handful of cheap toggles with no layout.
        private sealed class HiddenUiView
        {
            public UIView View;
            public Camera UiCamera;
            public bool CameraWasEnabled;
            public MeshRenderer Renderer;
            public bool RendererWasEnabled;
            public UIInput[] Inputs;
            public bool[] InputWasEnabled;
            public bool Suspended;
        }
        private readonly List<HiddenUiView> m_hiddenUiViews = new List<HiddenUiView>();
        private bool m_uiHiddenViaLegacyToggle;
        private bool m_savedCursorVisible;
        private CursorLockMode m_savedCursorLock;
        private bool m_savedCursorState;

        private CockpitVisual m_cockpit;
        private bool m_rider;
        private bool m_cab;
        private bool m_rail;

        // The cockpit is drawn by a dedicated forward overlay camera with a tiny near clip plane,
        // on a layer excluded from the main world camera. The world camera keeps DriveNearClip
        // (1.0 m) so CS1's deferred lighting stays stable at night, while free-look can rotate the
        // eye inside the cabin without the near plane slicing open the door, side walls, rear
        // bulkhead or roof. Cockpit materials are isolated under m_cockpit.Root (with Theme Mixer
        // exposure compensation applied before rendering). Both
        // car and heavy/rider/rail cockpits live under m_cockpit.Root, so one overlay camera
        // covers every cockpit type. Layer 31 is unused in CS1's layer table.
        private const int CockpitLayer = 31;
        private const float CockpitOverlayNearClip = 0.04f;
        private const float CockpitOverlayFarClip = 50f;
        private Camera m_cockpitCam;
        private int m_savedMainMask;
        private bool m_cockpitMaskCleared;
        // CS1's normal post chain ends with a 3D LUT colour grade (it is what turns the cockpit's
        // baked self-lit ramp into the dark cabin look). An overlay camera renders after the main
        // camera's post chain, so the LUT is moved onto the overlay camera while the cockpit is
        // visible: the main camera skips it, the overlay applies it once to the whole composited
        // frame (world + cockpit), keeping both the cabin and the world colour grading identical.
        private ColorCorrectionLut m_mainLut;
        private ColorCorrectionLut m_overlayLut;
        private bool m_savedMainLutEnabled;
        private bool m_mainLutSuspended;

        // Look-around
        private float m_lookYaw;
        private float m_lookPitch;
        private float m_lookIdleTime;
        private float m_fovSmoothed = 60f;
        private Vector3 m_smoothPos;
        private bool m_smoothInit;
        private Vector3 m_lastRootPos;
        private bool m_hasLastRootPos;
        private float m_turnYaw;          // look-into-turn yaw offset (degrees)
        private float m_orbitAngle;       // showcase orbit angle (degrees)
        private float m_prevForwardSpeed;
        private bool m_havePrevSpeed;
        private float m_pitchSmoothed;
        private float m_rollSmoothed;
        private readonly DriveMotionBlur m_motionBlur = new DriveMotionBlur();
        private readonly DriveCarMask m_carMask = new DriveCarMask();

        public static string ViewNameFor(int view)
        {
            switch (view)
            {
                case ViewCockpit: return I18n.T("座舱", "Cockpit");
                case ViewHood: return I18n.T("引擎盖", "Hood");
                case ViewBumper: return I18n.T("保险杠", "Bumper");
                case ViewChase: return I18n.T("追尾", "Chase");
                case ViewRoof: return I18n.T("车顶", "Roof");
                case ViewCloseChase: return I18n.T("贴近追尾", "Close Chase");
                case ViewDrone: return I18n.T("航拍", "Drone");
                case ViewSide: return I18n.T("侧拍", "Side");
                case ViewWheel: return I18n.T("车轮", "Wheel");
                default: return I18n.T("环绕", "Orbit");
            }
        }

        public void SetView(int view)
        {
            int nv = ((view % ViewCount) + ViewCount) % ViewCount;
            if (m_rail && nv == ViewWheel) nv = (nv + 1) % ViewCount;
            if (nv == ViewMode) return;
            ViewMode = nv;
            m_smoothInit = false;
            m_turnYaw = 0f;
        }

        public void ToggleView()
        {
            SetView((ViewMode + 1) % ViewCount);
        }

        public string ViewName()
        {
            if (m_rider)
            {
                switch (ViewMode)
                {
                    case ViewCockpit: return I18n.T("第一人称", "First Person");
                    case ViewHood: return I18n.T("车头", "Front");
                    case ViewBumper: return I18n.T("前轮", "Front Wheel");
                    case ViewRoof: return I18n.T("头顶", "Overhead");
                }
            }
            return ViewNameFor(ViewMode);
        }

        // ------------------------------------------------------------------------------------
        // Ground clearance helpers
        // ------------------------------------------------------------------------------------
        //
        // The camera must never sink into the surface the car is driving on, but it must also
        // never be pushed up by a road deck ABOVE it: an overpass, a bridge crossing the road,
        // an elevated ramp. The old query asked "is there a road within ~2.5 m above the sample
        // point?" - under an interchange the deck above the car passed that test, the camera was
        // lifted onto the bridge, and ClampBoom then amplified the lift by 1/t (a 1 m crest at
        // t = 0.22 became a 4.5 m jump). That is why every view - even cockpit/hood/bumper,
        // which can never clip the ground - suddenly rose under bridges.
        //
        // Every query is now anchored to the vehicle's OWN road level (refY = v.Position.y), so
        // only the surface layer the car belongs to can clamp the camera:
        //   * overpasses / higher ramps are far outside the +-RoadLevelSpan window -> ignored;
        //   * on a bridge the camera is still held above its deck;
        //   * a near-level road deck always wins over the terrain heightmap (a road cut into a
        //     hillside has terrain slightly above the deck; that cut bank must not lift the camera);
        //   * in a tunnel the terrain above (the hill roof) is ignored and, if no road samples at
        //     the camera spot, the clamp falls back to the car's own road level instead of
        //     pushing the camera out to the hill top.
        private const float RoadLevelSpan = 2.6f;   // a road this far below the car can still be "our" road layer
        private const float RoadFloorUp = 0.6f;     // a road more than this ABOVE the car is a deck overhead, never our floor
        private const float TunnelRoofMin = 2.0f;   // terrain this far above the car = tunnel roof

        private static bool IsInTunnel(float rootX, float rootY, float rootZ)
        {
            float terrain = GameBridge.SampleTerrainY(rootX, rootZ, rootY);
            return terrain > rootY + TunnelRoofMin;
        }

        /// <summary>
        /// Height of the surface the camera has to respect at (x,z): the road deck at the car's
        /// own level (kerbs/sidewalks, a bridge we are driving on, the floor of a tunnel) when
        /// there is one, otherwise the terrain. A road deck ABOVE the car's level is an overpass
        /// / bridge we pass under and is never treated as ground (TrySampleRoadY only probes a
        /// +-1.3 m window around refY, so it cannot return the deck overhead).
        /// The near-level road wins even when the terrain heightmap at the same spot sits a bit
        /// higher (roads cut into a hillside): the terrain there is the cut bank, not our floor.
        /// Only a deck at (or barely above, kerb height) our own level counts: TrySampleRoadY
        /// probes a window up to 1.3 m above refY, and in a stacked interchange a flyover deck
        /// can sit just inside that window when the car is off-road on the embankment under it -
        /// such a deck is overhead, not a floor, so anything above RoadFloorUp is rejected.
        /// </summary>
        private static float GroundSurfaceY(float x, float z, float refY, bool tunnel)
        {
            float roadY;
            if (GameBridge.TrySampleRoadY(x, z, refY, out roadY)
                && roadY >= refY - RoadLevelSpan && roadY <= refY + RoadFloorUp)
                return roadY;
            if (tunnel) return refY;    // the hill above a tunnel is a roof, not a floor
            return GameBridge.SampleTerrainY(x, z, refY);
        }

        private static Vector3 ClampAboveGround(Vector3 p, float refY, float clearance, bool tunnel)
        {
            float g = GroundSurfaceY(p.x, p.z, refY, tunnel) + clearance;
            if (p.y < g) p.y = g;
            return p;
        }

        /// <summary>
        /// Raises the camera so it stays above the surface at its own position AND the straight
        /// line from the look target to the camera stays above any crest in between (the boom
        /// samples catch hills / ramp crests that would otherwise poke through the frame).
        /// </summary>
        private static Vector3 ClampBoom(Vector3 target, Vector3 camPos, float refY, bool tunnel,
            float camClearance, float lineClearance)
        {
            float camY = camPos.y;
            float gCam = GroundSurfaceY(camPos.x, camPos.z, refY, tunnel) + camClearance;
            if (camY < gCam) camY = gCam;

            for (int i = 1; i <= 4; i++)
            {
                float t = i * 0.22f; // 0.22, 0.44, 0.66, 0.88 of the way from target to camera
                Vector3 p = Vector3.Lerp(target, camPos, t);
                float g = GroundSurfaceY(p.x, p.z, refY, tunnel) + lineClearance;
                if (p.y < g)
                {
                    // y(t) = target.y + (camY - target.y) * t >= g
                    float need = target.y + (g - target.y) / t;
                    if (need > camY) camY = need;
                }
            }
            camPos.y = camY;
            return camPos;
        }

        // ------------------------------------------------------------------------------------
        // Lifecycle
        // ------------------------------------------------------------------------------------

        public void Enter(IDriveVehicle v, ModSettings s)
        {
            if (m_transitioning)
            {
                // A new drive started while the exit blend was still running: finish it instantly.
                try { Exit(); } catch { }
            }
            if (m_active || m_uiHidden) Exit();
            if (v == null || v.Root == null) return;
            try
            {
                m_gameCam = ToolsModifierControl.cameraController;
                if (m_gameCam == null) { CHLog.Warn("DriveCamera.Enter: no CameraController"); return; }
                m_cam = m_gameCam.m_camera != null ? m_gameCam.m_camera : GameBridge.MainCamera;
                if (m_cam == null) { CHLog.Warn("DriveCamera.Enter: no camera"); return; }

                m_savedPos = m_cam.transform.position;
                m_savedRot = m_cam.transform.rotation;
                m_savedFov = m_cam.fieldOfView;
                m_savedNear = m_cam.nearClipPlane;
                m_savedFar = m_cam.farClipPlane;
                Camera initialMain = GameBridge.MainCamera;
                m_savedRect = initialMain != null ? initialMain.rect : m_cam.rect;
                m_savedShadow = QualitySettings.shadowDistance;
                m_shadowRestored = false;

                try
                {
                    CinematicCameraController cine = UnityEngine.Object.FindObjectOfType<CinematicCameraController>();
                    if (cine != null && cine.enabled)
                    {
                        try { cine.AbortScript(); } catch { }
                        cine.enabled = false;
                    }
                }
                catch { }

                // Avoid stacking with FPSCamera if the user has it installed
                try
                {
                    FPSCameraCompat.SuspendIfActive();
                }
                catch { }

                m_gameCam.enabled = false;
                try { ToolsModifierControl.SetTool<DefaultTool>(); } catch { }

                // Switch the camera to a full-screen viewport and hide the game UI
                try
                {
                    Camera enterMain = GameBridge.MainCamera;
                    if (enterMain != null) enterMain.rect = CameraController.kFullScreenRect;
                    m_cam.rect = CameraController.kFullScreenRect;
                }
                catch { }
                HideGameUi(true);

                m_tilt = m_gameCam.GetComponent<TiltShiftEffect>();
                m_dof = m_gameCam.GetComponent<DepthOfField>();
                m_savedTiltEnabled = m_tilt != null && m_tilt.enabled;
                m_savedDofEnabled = m_dof != null && m_dof.enabled;
                try { if (m_tilt != null) m_tilt.enabled = false; } catch { }
                try { if (m_dof != null) m_dof.enabled = false; } catch { }

                m_cam.nearClipPlane = DriveNearClip;
                try { QualitySettings.shadowDistance = 260f; } catch { }

                m_savedCursorVisible = Cursor.visible;
                m_savedCursorLock = Cursor.lockState;
                m_savedCursorState = true;
                SetCursorLocked(true);

                m_cockpit = CockpitBuilder.Build(v.Root, v.Spec);
                m_cockpit.SetVisible(false);
                SetupCockpitOverlay(m_cockpit);
                m_rider = v.Spec != null && v.Spec.IsRiderVehicle;
                m_cab = v.Spec != null && v.Spec.IsHeavyVehicle;
                m_rail = v.IsRailVehicle;

                // Two- and three-wheelers enter in their rider first-person view. Other camera
                // views stay available when cycling, but the saved car default does not hide
                // the handlebar cockpit by surprise.
                ViewMode = m_rider ? ViewCockpit : Mathf.Clamp(s.DefaultView, 0, ViewCount - 1);
                if (m_rail && ViewMode == ViewWheel) ViewMode = ViewChase;
                m_lookYaw = 0f;
                m_lookPitch = 0f;
                m_lookIdleTime = 0f;
                m_fovSmoothed = s.CockpitFov;
                m_smoothInit = false;
                m_hasLastRootPos = false;
                m_turnYaw = 0f;
                m_orbitAngle = 0f;
                m_havePrevSpeed = false;
                m_pitchSmoothed = 0f;
                m_rollSmoothed = 0f;
                m_motionBlur.Reset();
                m_carMask.Dispose();
                m_active = true;
            }
            catch (Exception e)
            {
                CHLog.Error("DriveCamera.Enter failed", e);
                try { Exit(); } catch { }
            }
        }

        /// <summary>
        /// Starts the smooth hand-back to the vanilla map camera. The actual per-frame blend is
        /// driven by <see cref="TickExitTransition"/> from EarlyLateUpdate until it finishes.
        /// exitMode: 0 restore pre-drive map camera, 1 stay at car end (map angle/zoom),
        /// 2 stay at car end (heading/pitch close to the last driving frame).
        /// </summary>
        public void BeginExit(int exitMode, Vector3 carEndPos, float duration)
        {
            if (!m_active || m_cam == null) { Exit(); return; }
            m_active = false;
            try
            {
                DestroyCockpit();
                m_motionBlur.Reset();
                m_carMask.Dispose();

                m_exitFromPos = m_cam.transform.position;
                m_exitFromRot = m_cam.transform.rotation;
                m_exitFromFov = m_cam.fieldOfView;
                m_exitFromNear = m_cam.nearClipPlane;
                m_exitFromFar = m_cam.farClipPlane;
                // Mode 2 zooms the vanilla map camera in close to the car; the saved near plane
                // belongs to the old (usually far) map view and would clip the road during the blend.
                m_exitToNear = exitMode == 2 ? DriveNearClip : m_savedNear;
                m_exitToFar = m_savedFar;
                m_exitToFov = m_savedFov;

                if (exitMode == 1 || exitMode == 2)
                    ConfigureGameCameraForEnd(exitMode, carEndPos, out m_exitToPos, out m_exitToRot);
                else
                {
                    m_exitToPos = m_savedPos;
                    m_exitToRot = m_savedRot;
                }

                // Restore the map shadow range at the start of the hand-back rather than in the
                // final frame. The exit blend is already changing the view quickly, so the one-off
                // shadow-culling update is hidden by the motion and the final frame stays light.
                RestoreShadowDistance();

                // Freeze the vanilla controller while we blend the lens ourselves.
                try { if (m_gameCam != null) m_gameCam.enabled = false; } catch { }

                m_exitT = 0f;
                m_exitDuration = Mathf.Max(0.05f, duration);
                m_transitioning = true;
            }
            catch (Exception e)
            {
                CHLog.Error("DriveCamera.BeginExit failed", e);
                m_transitioning = false;
                Exit();
            }
        }

        /// <summary>Advances the exit blend. Returns true while the transition is still running.</summary>
        public bool TickExitTransition(float dt)
        {
            if (!m_transitioning) return false;
            if (m_cam == null)
            {
                m_transitioning = false;
                try { FinishExitRestore(); } catch { }
                ClearExitRefs();
                return false;
            }
            if (dt <= 0f) dt = 0.016f;
            if (dt > 0.1f) dt = 0.1f;
            try
            {
                m_exitT += dt / m_exitDuration;
                float t = Mathf.Clamp01(m_exitT);
                float e = t * t * (3f - 2f * t); // smoothstep ease-in-out
                m_cam.transform.position = Vector3.Lerp(m_exitFromPos, m_exitToPos, e);
                m_cam.transform.rotation = Quaternion.Slerp(m_exitFromRot, m_exitToRot, e);
                m_cam.fieldOfView = Mathf.Lerp(m_exitFromFov, m_exitToFov, e);
                m_cam.nearClipPlane = Mathf.Lerp(m_exitFromNear, m_exitToNear, e);
                m_cam.farClipPlane = Mathf.Lerp(m_exitFromFar, m_exitToFar, e);

                if (m_exitT >= 1f)
                {
                    m_cam.transform.position = m_exitToPos;
                    m_cam.transform.rotation = m_exitToRot;
                    m_cam.fieldOfView = m_exitToFov;
                    m_cam.nearClipPlane = m_exitToNear;
                    m_cam.farClipPlane = m_exitToFar;
                    m_transitioning = false;
                    FinishExitRestore();
                    ClearExitRefs();
                    return false;
                }
                return true;
            }
            catch (Exception e)
            {
                CHLog.Error("DriveCamera.TickExitTransition failed", e);
                m_transitioning = false;
                try { FinishExitRestore(); } catch { }
                ClearExitRefs();
                return false;
            }
        }

        public void Exit()
        {
            if (!m_active && !m_transitioning && !m_uiHidden) return;
            m_active = false;
            try
            {
                DestroyCockpit();
                m_motionBlur.Reset();
                m_carMask.Dispose();
                if (m_transitioning)
                {
                    if (m_cam != null)
                    {
                        m_cam.fieldOfView = m_exitToFov;
                        m_cam.nearClipPlane = m_exitToNear;
                        m_cam.farClipPlane = m_exitToFar;
                        m_cam.transform.position = m_exitToPos;
                        m_cam.transform.rotation = m_exitToRot;
                    }
                    m_transitioning = false;
                    FinishExitRestore();
                }
                else
                {
                    if (m_cam != null)
                    {
                        m_cam.fieldOfView = m_savedFov;
                        m_cam.nearClipPlane = m_savedNear;
                        m_cam.farClipPlane = m_savedFar;
                        m_cam.transform.position = m_savedPos;
                        m_cam.transform.rotation = m_savedRot;
                    }
                    FinishExitRestore();
                }
            }
            catch (Exception e)
            {
                CHLog.Error("DriveCamera.Exit failed", e);
            }
            finally
            {
                ClearExitRefs();
            }
        }

        private void DestroyCockpit()
        {
            DestroyCockpitOverlay();
            try
            {
                if (m_cockpit != null && m_cockpit.Root != null)
                    UnityEngine.Object.Destroy(m_cockpit.Root);
            }
            catch { }
            m_cockpit = null;
            m_rider = false;
        }

        /// <summary>
        /// Moves the cockpit onto its dedicated layer, hides that layer from the main world camera
        /// and creates the small-near overlay camera that draws only the cockpit on top.
        /// </summary>
        private void SetupCockpitOverlay(CockpitVisual cockpit)
        {
            DestroyCockpitOverlay();
            if (cockpit == null || cockpit.Root == null || m_cam == null) return;
            try
            {
                SetLayerRecursively(cockpit.Root, CockpitLayer);
                m_savedMainMask = m_cam.cullingMask;
                m_cam.cullingMask = m_savedMainMask & ~(1 << CockpitLayer);
                m_cockpitMaskCleared = true;

                GameObject go = new GameObject("CityHorizonCockpitCamera");
                Camera cam = go.AddComponent<Camera>();
                cam.enabled = false;
                cam.clearFlags = CameraClearFlags.Depth;   // keep the world color, reset only depth
                cam.backgroundColor = Color.black;
                cam.cullingMask = 1 << CockpitLayer;
                cam.renderingPath = RenderingPath.Forward;  // self-lit cockpit materials, no G-buffer
                cam.orthographic = false;
                cam.nearClipPlane = CockpitOverlayNearClip;
                cam.farClipPlane = CockpitOverlayFarClip;
                cam.depth = m_cam.depth + 100f;
                try { cam.allowHDR = m_cam.allowHDR; } catch { }
                try { cam.allowMSAA = m_cam.allowMSAA; } catch { }
                try { cam.useOcclusionCulling = false; } catch { }
                cam.transform.position = m_cam.transform.position;
                cam.transform.rotation = m_cam.transform.rotation;
                cam.fieldOfView = m_cam.fieldOfView;
                cam.rect = m_cam.rect;

                // Mirror CS1's main LUT so the overlay camera can do the colour grading in its
                // place while the cockpit is on screen (see fields comment above).
                try
                {
                    ColorCorrectionLut mainLut = m_cam.GetComponent<ColorCorrectionLut>();
                    if (mainLut != null)
                    {
                        ColorCorrectionLut copy = go.AddComponent<ColorCorrectionLut>();
                        copy.m_Shader = mainLut.m_Shader;
                        copy.m_LUT = mainLut.m_LUT;
                        copy.enabled = mainLut.enabled;
                        m_mainLut = mainLut;
                        m_overlayLut = copy;
                        m_savedMainLutEnabled = mainLut.enabled;
                        m_mainLutSuspended = false;
                    }
                }
                catch (Exception e)
                {
                    CHLog.Warn("DriveCamera overlay LUT setup failed: " + e.Message);
                    m_mainLut = null;
                    m_overlayLut = null;
                    m_mainLutSuspended = false;
                }
                m_cockpitCam = cam;
                CockpitLighting.Reset();
            }
            catch (Exception e)
            {
                CHLog.Error("DriveCamera.SetupCockpitOverlay failed", e);
                DestroyCockpitOverlay();
            }
        }

        private void UpdateCockpitOverlay(bool visible, float dt)
        {
            if (m_cockpitCam == null || m_cam == null) return;
            try
            {
                if (!visible)
                {
                    if (m_cockpitCam.enabled) m_cockpitCam.enabled = false;
                    if (m_mainLutSuspended && m_mainLut != null)
                    {
                        try { m_mainLut.enabled = m_savedMainLutEnabled; } catch { }
                        m_mainLutSuspended = false;
                    }
                    return;
                }
                Transform src = m_cam.transform;
                Transform dst = m_cockpitCam.transform;
                dst.position = src.position;
                dst.rotation = src.rotation;
                m_cockpitCam.fieldOfView = m_cam.fieldOfView;
                Rect r = m_cam.rect;
                if (m_cockpitCam.rect != r) m_cockpitCam.rect = r;
                float d = m_cam.depth + 100f;
                if (m_cockpitCam.depth != d) m_cockpitCam.depth = d;
                CockpitLighting.Update(dst.position, dt);
                if (m_overlayLut != null && m_mainLut != null)
                {
                    m_overlayLut.m_Shader = m_mainLut.m_Shader;
                    m_overlayLut.m_LUT = m_mainLut.m_LUT;
                    if (m_mainLut.enabled)
                    {
                        m_mainLut.enabled = false;
                        m_mainLutSuspended = true;
                    }
                }
                if (!m_cockpitCam.enabled) m_cockpitCam.enabled = true;
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("DriveCamera.UpdateCockpitOverlay", e);
            }
        }

        private void DestroyCockpitOverlay()
        {
            if (m_cockpitCam != null)
            {
                try { m_cockpitCam.enabled = false; } catch { }
                try { UnityEngine.Object.Destroy(m_cockpitCam.gameObject); } catch { }
                m_cockpitCam = null;
            }
            if (m_mainLutSuspended && m_mainLut != null)
            {
                try { m_mainLut.enabled = m_savedMainLutEnabled; } catch { }
            }
            m_mainLutSuspended = false;
            m_mainLut = null;
            m_overlayLut = null;
            if (m_cockpitMaskCleared && m_cam != null)
            {
                try { m_cam.cullingMask = m_savedMainMask; } catch { }
            }
            m_cockpitMaskCleared = false;
        }

        private static void SetLayerRecursively(GameObject go, int layer)
        {
            if (go == null) return;
            go.layer = layer;
            Transform t = go.transform;
            for (int i = 0; i < t.childCount; i++)
                SetLayerRecursively(t.GetChild(i).gameObject, layer);
        }

        private void RestoreShadowDistance()
        {
            if (m_shadowRestored) return;
            m_shadowRestored = true;
            try { QualitySettings.shadowDistance = m_savedShadow; } catch { }
        }

        private void FinishExitRestore()
        {
            try { if (m_tilt != null) m_tilt.enabled = m_savedTiltEnabled; } catch { }
            try { if (m_dof != null) m_dof.enabled = m_savedDofEnabled; } catch { }
            try { if (m_cam != null) m_cam.rect = m_savedRect; } catch { }
            Camera mainNow = GameBridge.MainCamera;
            try { if (mainNow != null) mainNow.rect = m_savedRect; } catch { }
            RestoreShadowDistance();
            // Driving always starts/ends on DefaultTool (Enter already switches to it). Re-assert it
            // before re-enabling the camera: if the vanilla Free Camera tool somehow became active
            // while the UI was hidden, its OnDisable clears CameraController.m_freeCamera, otherwise
            // CameraController.UpdateFreeCamera would immediately call UIView.Show(false) again.
            try { ToolsModifierControl.SetTool<DefaultTool>(); } catch { }
            HideGameUi(false);
            try { if (m_gameCam != null) m_gameCam.enabled = true; } catch { }
            try { FPSCameraCompat.ResumeIfSuspended(); } catch { }
            if (m_savedCursorState)
            {
                try { Cursor.visible = m_savedCursorVisible; Cursor.lockState = m_savedCursorLock; } catch { }
                m_savedCursorState = false;
            }
        }

        private void ClearExitRefs()
        {
            m_cam = null;
            m_gameCam = null;
            m_tilt = null;
            m_dof = null;
        }

        /// <summary>
        /// Repositions / reorients the frozen vanilla CameraController state so that when it is
        /// re-enabled it continues from the car's end position. Mode 1 keeps the pre-drive map
        /// angle &amp; zoom; mode 2 uses the last driving camera heading and a close zoom.
        /// </summary>
        private void ConfigureGameCameraForEnd(int exitMode, Vector3 carPos, out Vector3 outPos, out Quaternion outRot)
        {
            outPos = m_savedPos;
            outRot = m_savedRot;
            CameraController cc = m_gameCam;
            if (cc == null) return;
            try
            {
                cc.ClearTarget();

                Vector2 angle;
                float size;
                if (exitMode == 1)
                {
                    angle = cc.m_targetAngle;
                    size = cc.m_targetSize;
                }
                else
                {
                    Vector3 f = m_exitFromRot * Vector3.forward;
                    float yaw = Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
                    float pitch = -Mathf.Asin(Mathf.Clamp(f.y, -1f, 1f)) * Mathf.Rad2Deg;
                    pitch = Mathf.Clamp(pitch, 12f, 72f);
                    angle = new Vector2(yaw, pitch);
                    float fovRad = Mathf.Clamp(m_savedFov, 20f, 110f) * Mathf.Deg2Rad;
                    float dist = Vector3.Distance(m_exitFromPos, carPos + Vector3.up * 1.2f);
                    // Vanilla projects the camera at distance = size / tan(fovDeg) (see UpdateTransform).
                    size = Mathf.Clamp(dist * Mathf.Tan(fovRad), cc.m_minDistance, cc.m_maxDistance);
                }
                size = Mathf.Clamp(size, cc.m_minDistance, cc.m_maxDistance);

                TerrainManager tm = null;
                try { tm = Singleton<TerrainManager>.instance; } catch { }

                Vector3 tp = new Vector3(carPos.x, 0f, carPos.z);
                float th = carPos.y;
                float fov = Mathf.Clamp(m_savedFov, 10f, 130f);

                bool freeCam = false;
                try
                {
                    FieldInfo ff = typeof(CameraController).GetField("m_cachedFreeCamera", BindingFlags.Instance | BindingFlags.NonPublic);
                    if (ff != null) freeCam = (bool)ff.GetValue(cc);
                }
                catch { }
                bool themeEditor = false;
                try
                {
                    ToolManager tman = Singleton<ToolManager>.instance;
                    if (tman != null && tman.m_properties != null)
                        themeEditor = tman.m_properties.m_mode.IsFlagSet(ItemClass.Availability.ThemeEditor);
                }
                catch { }
                float effAngleY = (!freeCam && !themeEditor)
                    ? 90f - (90f - angle.y) * (cc.m_maxTiltDistance * 0.5f / (cc.m_maxTiltDistance * 0.5f + size))
                    : angle.y;

                // Reproduce CameraController.UpdateTargetPosition's iterative terrain height + clamp pass.
                Vector3 clampedCam = Vector3.zero;
                float num = 0f;
                for (int i = 0; i < 3; i++)
                {
                    if (tm != null)
                    {
                        try { th = tm.SampleRawHeightSmoothWithWater(tp, true, 2f); } catch { }
                    }
                    if (float.IsNaN(th) || float.IsInfinity(th)) th = carPos.y;
                    tp.y = th + size * 0.05f + cc.m_minDistance / 4f;
                    num = size * Mathf.Max(0f, 1f - th / Mathf.Max(1f, cc.m_maxDistance)) / Mathf.Tan(fov * Mathf.Deg2Rad);
                    Quaternion q = Quaternion.AngleAxis(angle.x, Vector3.up) * Quaternion.AngleAxis(effAngleY, Vector3.right);
                    Vector3 rawCam = tp + q * new Vector3(0f, 0f, -num);
                    clampedCam = CameraController.ClampCameraPosition(rawCam);
                    Vector3 shift = clampedCam - rawCam;
                    tp += shift;
                    if (shift.sqrMagnitude < 0.0001f) break;
                }
                try { tp.y += CameraController.CalculateCameraHeightOffset(clampedCam, num); } catch { }
                tp = CameraController.ClampCameraPosition(tp);

                cc.m_targetAngle = angle;
                cc.m_currentAngle = new Vector2(angle.x, effAngleY);
                cc.m_targetSize = size;
                cc.m_currentSize = size;
                cc.m_targetHeight = th;
                cc.m_currentHeight = th;
                cc.m_targetPosition = tp;
                cc.m_currentPosition = tp;
                ZeroCameraVelocities(cc);

                outPos = ComputeVanillaCameraPosition(cc, fov, tp, cc.m_currentAngle, size, th);
                outRot = Quaternion.AngleAxis(cc.m_currentAngle.x, Vector3.up) * Quaternion.AngleAxis(cc.m_currentAngle.y, Vector3.right);
            }
            catch (Exception e)
            {
                CHLog.Warn("DriveCamera.ConfigureGameCameraForEnd failed: " + e.Message);
            }
        }

        /// <summary>Same projection the vanilla CameraController.UpdateTransform performs.</summary>
        private static Vector3 ComputeVanillaCameraPosition(CameraController cc, float fov, Vector3 pos, Vector2 angle, float size, float height)
        {
            float f = Mathf.Clamp(fov, 10f, 130f);
            // Note: the vanilla controller uses tan(fov) (not tan(fov/2)); match it exactly.
            float num = size * Mathf.Max(0f, 1f - height / Mathf.Max(1f, cc.m_maxDistance))
                / Mathf.Tan(f * Mathf.Deg2Rad);
            Quaternion q = Quaternion.AngleAxis(angle.x, Vector3.up) * Quaternion.AngleAxis(angle.y, Vector3.right);
            Vector3 camPos = pos + q * new Vector3(0f, 0f, -num);
            try { camPos.y += CameraController.CalculateCameraHeightOffset(camPos, num); } catch { }
            return CameraController.ClampCameraPosition(camPos);
        }

        private static void ZeroCameraVelocities(CameraController cc)
        {
            try
            {
                BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                FieldInfo fv = typeof(CameraController).GetField("m_velocity", flags);
                if (fv != null) fv.SetValue(cc, Vector3.zero);
                FieldInfo fa = typeof(CameraController).GetField("m_angleVelocity", flags);
                if (fa != null) fa.SetValue(cc, Vector2.zero);
                FieldInfo fz = typeof(CameraController).GetField("m_zoomVelocity", flags);
                if (fz != null) fz.SetValue(cc, 0f);
            }
            catch { }
        }

        public static void SetCursorLocked(bool locked)
        {
            try
            {
                bool wantVisible = !locked;
                if (Cursor.visible != wantVisible) Cursor.visible = wantVisible;
                CursorLockMode wantLock = locked ? CursorLockMode.Locked : CursorLockMode.None;
                if (Cursor.lockState != wantLock) Cursor.lockState = wantLock;
            }
            catch { }
        }

        private void SuspendGameUi()
        {
            m_hiddenUiViews.Clear();
            m_uiHiddenViaLegacyToggle = false;

            UIView[] views = null;
            try { views = UnityEngine.Object.FindObjectsOfType<UIView>(); } catch { }
            bool any = false;
            if (views != null)
            {
                for (int i = 0; i < views.Length; i++)
                {
                    UIView view = views[i];
                    if (view == null || !view.gameObject.activeInHierarchy) continue;

                    HiddenUiView st = new HiddenUiView();
                    st.View = view;
                    try { st.UiCamera = view.uiCamera; } catch { }
                    if (st.UiCamera != null) st.CameraWasEnabled = st.UiCamera.enabled;
                    try { st.Renderer = view.GetComponent<MeshRenderer>(); } catch { }
                    if (st.Renderer != null) st.RendererWasEnabled = st.Renderer.enabled;
                    // UIInput lives on the same GameObject as UIView (its view getter uses GetComponent<UIView>).
                    // Using GetComponents avoids walking the entire UI hierarchy on every entry.
                    try { st.Inputs = view.GetComponents<UIInput>(); } catch { }
                    if (st.Inputs != null && st.Inputs.Length > 0)
                    {
                        st.InputWasEnabled = new bool[st.Inputs.Length];
                        for (int j = 0; j < st.Inputs.Length; j++)
                        {
                            UIInput inp = st.Inputs[j];
                            st.InputWasEnabled[j] = inp != null && inp.enabled;
                        }
                    }

                    // Suspend rendering before touching the renderer: while suspended UIView's
                    // LateUpdate cannot call Render(), which would otherwise turn the renderer
                    // back on. The view component itself stays enabled, so neither OnDisable nor
                    // the expensive OnEnable layout pass ever runs.
                    try { view.SuspendRendering(); st.Suspended = true; } catch { }
                    if (st.UiCamera != null) { try { st.UiCamera.enabled = false; } catch { } }
                    if (st.Renderer != null) { try { st.Renderer.enabled = false; } catch { } }
                    if (st.Inputs != null)
                    {
                        for (int j = 0; j < st.Inputs.Length; j++)
                        {
                            UIInput inp = st.Inputs[j];
                            if (inp != null) { try { inp.enabled = false; } catch { } }
                        }
                    }

                    m_hiddenUiViews.Add(st);
                    any = true;
                }
            }

            // Clear any focused text field/dropdown once, exactly like UIView.ShowView does.
            try { UIView.SetFocus(null); } catch { }

            if (!any)
            {
                // Unusual setup (no active UIView found): preserve the old official toggle path.
                try
                {
                    UIView.Show(false);
                    m_uiHiddenViaLegacyToggle = true;
                }
                catch { }
            }
        }

        private void ResumeGameUi()
        {
            if (m_uiHiddenViaLegacyToggle)
            {
                m_uiHiddenViaLegacyToggle = false;
                try { UIView.Show(true); } catch { }
                m_hiddenUiViews.Clear();
                return;
            }

            if (m_hiddenUiViews.Count == 0)
            {
                // Defensive: never leave the vanilla UI hidden if the saved state was lost.
                try { UIView.Show(true); } catch { }
                return;
            }

            for (int i = 0; i < m_hiddenUiViews.Count; i++)
            {
                HiddenUiView st = m_hiddenUiViews[i];
                if (st.View == null) continue;

                // Normally View.enabled stayed true the whole time, so this branch is skipped and
                // no OnEnable / OnResolutionChanged / PerformLayout runs. It only repairs the UI
                // if some other mod explicitly disabled UIView while we were driving.
                try { if (!st.View.enabled) st.View.enabled = true; } catch { }

                if (st.Renderer != null)
                {
                    try { st.Renderer.enabled = st.RendererWasEnabled; } catch { }
                }
                if (st.UiCamera != null)
                {
                    try { st.UiCamera.enabled = st.CameraWasEnabled; } catch { }
                }
                if (st.Inputs != null)
                {
                    for (int j = 0; j < st.Inputs.Length; j++)
                    {
                        UIInput inp = st.Inputs[j];
                        if (inp == null) continue;
                        bool wasEnabled = st.InputWasEnabled != null
                            && j < st.InputWasEnabled.Length
                            && st.InputWasEnabled[j];
                        try { inp.enabled = wasEnabled; } catch { }
                    }
                }
                if (st.Suspended)
                {
                    st.Suspended = false;
                    try { st.View.ResumeRendering(); } catch { }
                }
                // Make sure the next LateUpdate rebuilds the UI mesh from current component state
                // even if another mod still holds a SuspendRendering count.
                try { st.View.Invalidate(); } catch { }
            }

            m_hiddenUiViews.Clear();
            try { UIView.SetFocus(null); } catch { }
        }

        private void HideGameUi(bool hide)
        {
            if (hide == m_uiHidden) return;

            if (hide) SuspendGameUi();
            else ResumeGameUi();
            m_uiHidden = hide;

            try
            {
                if (hide)
                {
                    m_savedNotif = NotificationManager.instance.NotificationsVisible;
                    m_savedBorders = GameAreaManager.instance.BordersVisible;
                    m_savedDistrict = DistrictManager.instance.NamesVisible;
                    m_savedRoadNames = NetManager.instance.RoadNamesVisible;
                    m_savedTutorial = GuideManager.instance.TutorialDisabled;
                    m_savedDisaster = DisasterManager.instance.MarkersVisible;
                    m_savedProp = PropManager.instance.MarkersVisible;
                    NotificationManager.instance.NotificationsVisible = false;
                    GameAreaManager.instance.BordersVisible = false;
                    DistrictManager.instance.NamesVisible = false;
                    NetManager.instance.RoadNamesVisible = false;
                    GuideManager.instance.TutorialDisabled = true;
                    DisasterManager.instance.MarkersVisible = false;
                    PropManager.instance.MarkersVisible = false;
                }
                else
                {
                    NotificationManager.instance.NotificationsVisible = m_savedNotif;
                    GameAreaManager.instance.BordersVisible = m_savedBorders;
                    DistrictManager.instance.NamesVisible = m_savedDistrict;
                    NetManager.instance.RoadNamesVisible = m_savedRoadNames;
                    GuideManager.instance.TutorialDisabled = m_savedTutorial;
                    DisasterManager.instance.MarkersVisible = m_savedDisaster;
                    PropManager.instance.MarkersVisible = m_savedProp;
                }
            }
            catch (Exception e)
            {
                if (hide) CHLog.Warn("HideGameUi partial failure: " + e.Message);
            }
        }

        // ------------------------------------------------------------------------------------
        // Per-frame camera update
        // ------------------------------------------------------------------------------------

        /// <summary>Called from LateUpdate while driving. dt is unscaled frame delta.</summary>
        public void Apply(IDriveVehicle v, DriveInput input, ModSettings s, float dt, bool uiPanelOpen)
        {
            if (!m_active || v == null || m_cam == null) return;
            try
            {
                if (m_gameCam.enabled) m_gameCam.enabled = false;
                if (dt <= 0f) dt = 0.016f;
                if (dt > 0.1f) dt = 0.1f;
                bool cockpitVisible = ViewMode == ViewCockpit;
                if (m_cockpit != null) m_cockpit.SetVisible(cockpitVisible);

                UpdateLook(input, s, dt, uiPanelOpen);

                VehicleSpec spec = v.Spec;
                Vector3 rootPos = v.Position;
                bool inTunnel = IsInTunnel(rootPos.x, rootPos.y, rootPos.z);
                Quaternion rot = v.Rotation;
                Vector3 fwd = rot * Vector3.forward;
                Vector3 fwdH = fwd; fwdH.y = 0f;
                if (fwdH.sqrMagnitude < 0.0001f) fwdH = Vector3.forward;
                fwdH.Normalize();
                Vector3 rightH = Vector3.Cross(Vector3.up, fwdH);
                float yaw = Mathf.Atan2(fwdH.x, fwdH.z) * Mathf.Rad2Deg;

                // Speed effects (FOV boost, shake, look-ahead) follow absolute road speed against the
                // vehicle's stock top speed, so raising Top Speed Scale no longer dilutes them.
                float worldScale = Mathf.Max(0.01f, v.WorldSpeedScale);
                float worldSpeedKmh = v.SpeedKmh * worldScale;
                float baseTopKmh = Mathf.Max(1f, spec.BaseMaxSpeed * 3.6f);
                // Chase/drone/side follow springs keep their original rotational response (mouse
                // look, yaw lag) and only feed forward the extra world translation from the speed
                // match option, so framing stays tight without making the camera feel twitchier.
                Vector3 carFollowFeedForward = Vector3.zero;
                if (m_hasLastRootPos && worldScale > 1.001f)
                {
                    Vector3 carDelta = rootPos - m_lastRootPos;
                    if (carDelta.sqrMagnitude < 400f)
                        carFollowFeedForward = carDelta * (1f - 1f / worldScale);
                }
                m_lastRootPos = rootPos;
                m_hasLastRootPos = true;
                float speedRatio = Mathf.Clamp01(worldSpeedKmh / baseTopKmh);
                float speedMs = Mathf.Abs(v.ForwardSpeed) * worldScale;
                float vehL = spec.Length, vehH = spec.Height, vehW = spec.Width;

                // Smoothed body motion feedback (values in m/s^2)
                if (m_havePrevSpeed && dt > 0.0001f)
                {
                    float acc = (v.ForwardSpeed - m_prevForwardSpeed) / dt;
                    m_pitchSmoothed = Mathf.Lerp(m_pitchSmoothed, Mathf.Clamp(acc, -20f, 20f), 0.25f);
                }
                m_prevForwardSpeed = v.ForwardSpeed;
                m_havePrevSpeed = true;
                m_rollSmoothed = Mathf.Lerp(m_rollSmoothed, Mathf.Clamp(v.LateralAccelSmoothed, -20f, 20f), 0.25f);

                float effectPitchDeg = Mathf.Clamp(m_pitchSmoothed * 0.20f, -3.0f, 3.0f) * s.CameraPitchEffect;
                float effectRollDeg = Mathf.Clamp(m_rollSmoothed * 0.28f, -4.0f, 4.0f) * s.CameraRollEffect;

                // Shake: road surface + speed, stronger off-road.
                // Scale: new 1.0 == old 0.5 feel; the settings value is doubled and the
                // internal amplitude is halved so the slider reads 1.0 for the old 0.5 shake.
                // While the own vehicle is frozen by a panel, keep the camera still too.
                bool freezeVehicle = uiPanelOpen && s.MenuPauseVehicle;
                bool airborneShakeOff = v.IsAirborne && !s.CameraShakeInAir;
                bool waterShakeOff = s.WaterPhysicsEnabled && v.WaterImmersion > 0.05f;
                float shakeScale = (s.CameraShakeEnabled && !freezeVehicle && !airborneShakeOff && !waterShakeOff) ? s.CameraShake * 0.5f : 0f;
                float shakeAmp = 0f;
                if (shakeScale > 0.0005f)
                {
                    float speedK = Mathf.Clamp01(worldSpeedKmh / 60f);
                    float roughness = v.OnRoad ? 1f : 2.6f;
                    shakeAmp = (0.0012f + 0.012f * speedK * roughness) * shakeScale * (0.4f + 0.6f * speedRatio);
                }
                float t = Time.unscaledTime;
                float shakeX = (Mathf.PerlinNoise(t * 27.3f, 1.7f) - 0.5f) * 2f * shakeAmp;
                float shakeY = (Mathf.PerlinNoise(t * 31.1f, 8.3f) - 0.5f) * 2f * shakeAmp;
                float shakeRoll = (Mathf.PerlinNoise(t * 23.7f, 4.1f) - 0.5f) * 2f * shakeAmp * 55f * shakeScale;

                // Look-into-turn (mainstream racing-game chase camera behaviour): the chase-family
                // cameras lean toward the corner the front wheels are pointing into.
                float steerNorm = 0f;
                if (spec != null && spec.BaseMaxSteerRad > 0.05f)
                    steerNorm = Mathf.Clamp(v.SteerAngle / spec.BaseMaxSteerRad, -1f, 1f);
                float turnTarget = s.LookIntoTurn ? steerNorm * 12f : 0f;
                m_turnYaw = Mathf.Lerp(m_turnYaw, turnTarget, 1f - Mathf.Exp(-dt * 5f));

                float extFov = Mathf.Clamp(s.ExternalFov, 40f, 105f);

                // Aim point used by third-person views: slightly ahead of the car so fast driving
                // looks down the road instead of at the boot, and shifted toward the corner.
                Vector3 lookAt = rootPos + Vector3.up * (vehH * 0.55f + v.BodyOffsetY);
                lookAt += fwdH * (0.25f + speedRatio * 1.15f);
                lookAt += rightH * ((m_turnYaw / 12f) * 0.75f);

                Vector3 camPos;
                Quaternion camRot;
                float baseFov;
                float speedFovMul = 1f;

                switch (ViewMode)
                {
                    case ViewCockpit:
                    {
                        Vector3 eye = spec.EyeLocal;
                        float cockpitLift = (m_rider || m_cab) ? 0f : CockpitVisual.CockpitLiftFor(eye, s.CockpitScale);
                        Vector3 local = new Vector3(
                            eye.x + s.SeatOffsetX,
                            eye.y + v.BodyOffsetY + s.SeatOffsetY + cockpitLift,
                            eye.z + s.SeatOffsetZ);
                        if (m_cockpit != null)
                        {
                            m_cockpit.UpdatePose(eye, v.BodyOffsetY, s.CockpitScale, s.SeatOffsetX, s.SeatOffsetY, s.SeatOffsetZ, shakeX, shakeY);
                            m_cockpit.MaxSpeedKmh = v.MaxSpeedNow * 3.6f;
                            m_cockpit.UpdateGauges(v.SteerAngle, v.SpeedKmh, v.Rpm, v.GearText, dt);
                        }
                        camPos = rootPos + rot * local;
                        camPos += rot * new Vector3(shakeX, shakeY, 0f);
                        float pitchUp = -m_lookPitch + effectPitchDeg;
                        camRot = rot * Quaternion.Euler(-pitchUp, m_lookYaw, effectRollDeg + shakeRoll);
                        Vector3 beforeGroundClamp = camPos;
                        camPos = ClampAboveGround(camPos, rootPos.y, RigidClearance, inTunnel);
                        Vector3 groundLift = camPos - beforeGroundClamp;
                        if (m_cockpit != null && m_cockpit.Root != null && groundLift.sqrMagnitude > 1e-10f)
                            m_cockpit.Root.transform.position += groundLift;
                        baseFov = s.CockpitFov;
                        speedFovMul = 1f;
                        break;
                    }
                    case ViewHood:
                    {
                        Vector3 hood = spec.HoodLocal;
                        Vector3 local = new Vector3(hood.x, hood.y + v.BodyOffsetY, hood.z);
                        camPos = rootPos + rot * local;
                        camPos += rot * new Vector3(shakeX, shakeY, 0f);
                        float pitchUp = -m_lookPitch + effectPitchDeg;
                        camRot = rot * Quaternion.Euler(-pitchUp, m_lookYaw, effectRollDeg + shakeRoll);
                        camPos = ClampAboveGround(camPos, rootPos.y, RigidClearance, inTunnel);
                        baseFov = extFov + 6f;
                        speedFovMul = 0.85f;
                        break;
                    }
                    case ViewBumper:
                    {
                        Vector3 bumper = spec.BumperLocal;
                        // With the 1.0 m near plane the old low bumper anchor puts the near
                        // plane above the road in front of the lens, clipping the pavement and
                        // exposing the terrain underneath. To keep the view low without losing the
                        // speed-FOV rush, the bumper uses its own narrower base FOV (exterior
                        // FOV - 10 deg) and keeps the full speed-FOV boost; clearance follows the
                        // exact smoothed FOV rendered this frame, so the camera sits near the
                        // bumper at rest and rises smoothly only as the speed FOV opens up.
                        //
                        // The required height is derived in world space from the final camera
                        // rotation and checked against the actual road surface under the lens.
                        // This automatically accounts for chassis pitch/roll (suspension dive,
                        // body lean, road grade), look pitch, camera roll, aspect ratio, downward
                        // camera shake and the 5% camber/crest margin; a local-height formula alone
                        // misses chassis tilt and leaves a thin clipped strip at low speed.
                        float bumperBaseFov = Mathf.Max(30f, extFov - 10f);
                        float bumperTargetFov = Mathf.Clamp(
                            bumperBaseFov + s.SpeedFov * Mathf.Pow(speedRatio, 1.35f), 30f, 120f);
                        float bumperFov = Mathf.Clamp(
                            Mathf.Lerp(m_fovSmoothed, bumperTargetFov, 1f - Mathf.Exp(-dt * 7f)), 30f, 120f);
                        float bumperHalfFov = bumperFov * 0.5f * Mathf.Deg2Rad;
                        float aspect = m_cam != null && m_cam.aspect > 0.01f ? m_cam.aspect : (16f / 9f);
                        Vector3 local = new Vector3(bumper.x, bumper.y + v.BodyOffsetY * 0.4f, bumper.z);
                        camPos = rootPos + rot * local;
                        camPos += rot * new Vector3(shakeX, shakeY, 0f);
                        float pitchUp = -m_lookPitch + effectPitchDeg;
                        camRot = rot * Quaternion.Euler(-pitchUp, m_lookYaw, effectRollDeg + shakeRoll);

                        // World-Y drop of the lowest near-plane corner below the lens.
                        Vector3 camFwd = camRot * Vector3.forward;
                        Vector3 camUp = camRot * Vector3.up;
                        Vector3 camRight = camRot * Vector3.right;
                        float halfH = DriveNearClip * Mathf.Tan(bumperHalfFov);
                        float halfW = halfH * aspect;
                        float cornerDrop = -(DriveNearClip * camFwd.y - halfH * camUp.y - halfW * Mathf.Abs(camRight.y));
                        float bumperClearance = Mathf.Max(RigidClearance, Mathf.Max(0f, cornerDrop) * 1.05f);
                        float groundY = GroundSurfaceY(camPos.x, camPos.z, rootPos.y, inTunnel);
                        if (camPos.y < groundY + bumperClearance) camPos.y = groundY + bumperClearance;
                        baseFov = bumperBaseFov;
                        speedFovMul = 1f;
                        break;
                    }
                    case ViewRoof:
                    {
                        // Roof / top-of-windshield camera (Gran Turismo style): rigid, slightly
                        // above the roof skin, looking forward over the bonnet.
                        Vector3 p = new Vector3(spec.BoundsCenter.x, spec.BoundsMax.y + 0.14f, spec.BoundsMax.z - vehL * 0.34f);
                        camPos = rootPos + rot * new Vector3(p.x, p.y + v.BodyOffsetY, p.z);
                        camPos += rot * new Vector3(shakeX, shakeY, 0f);
                        float pitchUp = -m_lookPitch + effectPitchDeg;
                        camRot = rot * Quaternion.Euler(-pitchUp, m_lookYaw, effectRollDeg + shakeRoll);
                        camPos = ClampAboveGround(camPos, rootPos.y, RigidClearance, inTunnel);
                        baseFov = extFov;
                        speedFovMul = 0.9f;
                        break;
                    }
                    case ViewChase:
                    case ViewCloseChase:
                    {
                        float dist, height, followXZ, followY, fovAdd, fovMul;
                        if (ViewMode == ViewChase)
                        {
                            // Classic chase: the original 0.1.x framing.
                            dist = Mathf.Max(4.6f, vehL * 0.85f + 4.4f) * s.ChaseDistance;
                            height = Mathf.Max(1.8f, vehH * 0.62f + 1.35f) * s.ChaseHeight;
                            followXZ = 9f; followY = 15f; fovAdd = 0f; fovMul = 0.75f;
                        }
                        else
                        {
                            // Close chase (Forza "Chase Near"): tighter, lower, snappier —
                            // more sense of speed and easier to place the car on the road.
                            dist = Mathf.Max(3.2f, vehL * 0.55f + 2.6f) * s.ChaseDistance;
                            height = Mathf.Max(1.25f, vehH * 0.45f + 0.85f) * s.ChaseHeight;
                            followXZ = 14f; followY = 19f; fovAdd = 3f; fovMul = 0.9f;
                        }
                        float orbitYaw = yaw + m_lookYaw + m_turnYaw;
                        float baseOrbitPitch = ViewMode == ViewChase ? ChaseBaseOrbitPitch : 0f;
                        float orbitPitch = Mathf.Clamp(baseOrbitPitch + m_lookPitch * 0.35f,
                            baseOrbitPitch - 20f, baseOrbitPitch + 35f);
                        Vector3 dir = Quaternion.Euler(-orbitPitch, orbitYaw, 0f) * Vector3.back;
                        Vector3 desired = lookAt + dir * dist + Vector3.up * (height * 0.35f);

                        if (!m_smoothInit)
                        {
                            m_smoothPos = desired;
                            m_smoothInit = true;
                        }
                        else
                        {
                            // Keep the same spatial follow lag when world displacement is scaled up
                            // (matching vanilla traffic speed), without changing look-around response.
                            m_smoothPos += carFollowFeedForward;
                            float kxz = 1f - Mathf.Exp(-dt * followXZ);
                            float ky = 1f - Mathf.Exp(-dt * followY);
                            m_smoothPos.x = Mathf.Lerp(m_smoothPos.x, desired.x, kxz);
                            m_smoothPos.z = Mathf.Lerp(m_smoothPos.z, desired.z, kxz);
                            m_smoothPos.y = Mathf.Lerp(m_smoothPos.y, desired.y, ky);
                        }
                        camPos = ClampBoom(lookAt, m_smoothPos, rootPos.y, inTunnel, BoomClearance, BoomLineClearance);
                        m_smoothPos = camPos; // keep the spring state above ground too

                        Vector3 lookDir = lookAt - camPos;
                        if (lookDir.sqrMagnitude < 0.01f) lookDir = fwdH;
                        camRot = Quaternion.LookRotation(lookDir.normalized, Vector3.up)
                            * Quaternion.Euler(0f, 0f, effectRollDeg * 0.35f + shakeRoll);
                        camPos += rot * new Vector3(shakeX, shakeY, 0f);
                        baseFov = extFov + fovAdd;
                        speedFovMul = fovMul;
                        break;
                    }
                    case ViewDrone:
                    {
                        // Aerial follow camera: high behind the car, horizon level, slow drift.
                        float radius = Mathf.Max(10.5f, vehL * 1.9f + 5.0f) * s.ChaseDistance;
                        float elev = Mathf.Clamp(34f - m_lookPitch * 0.35f, 12f, 68f);
                        float orbitYaw = yaw + m_lookYaw * 0.6f + m_turnYaw * 0.5f;
                        Vector3 dir = Quaternion.Euler(elev, orbitYaw, 0f) * Vector3.back;
                        Vector3 desired = lookAt + dir * radius;
                        desired.y = lookAt.y + (desired.y - lookAt.y) * s.ChaseHeight;

                        if (!m_smoothInit)
                        {
                            m_smoothPos = desired;
                            m_smoothInit = true;
                        }
                        else
                        {
                            m_smoothPos += carFollowFeedForward;
                            float kxz = 1f - Mathf.Exp(-dt * 4.5f);
                            float ky = 1f - Mathf.Exp(-dt * 6f);
                            m_smoothPos.x = Mathf.Lerp(m_smoothPos.x, desired.x, kxz);
                            m_smoothPos.z = Mathf.Lerp(m_smoothPos.z, desired.z, kxz);
                            m_smoothPos.y = Mathf.Lerp(m_smoothPos.y, desired.y, ky);
                        }
                        camPos = ClampBoom(lookAt, m_smoothPos, rootPos.y, inTunnel, BoomClearance, BoomLineClearance);
                        m_smoothPos = camPos;

                        Vector3 lookDir = lookAt - camPos;
                        if (lookDir.sqrMagnitude < 0.01f) lookDir = fwdH;
                        camRot = Quaternion.LookRotation(lookDir.normalized, Vector3.up)
                            * Quaternion.Euler(0f, 0f, effectRollDeg * 0.12f + shakeRoll * 0.4f);
                        camPos += rot * new Vector3(shakeX, shakeY, 0f) * 0.5f;
                        baseFov = extFov - 4f;
                        speedFovMul = 0.5f;
                        break;
                    }
                    case ViewSide:
                    {
                        // Tracking "camera car" alongside the vehicle (left side), like the
                        // cinematic side shots in NFS / Forza Horizon.
                        float sideDist = Mathf.Max(5.4f, vehL * 0.95f + 2.2f) * s.ChaseDistance;
                        float ahead = vehL * 0.35f + 0.8f;
                        float height = Mathf.Max(1.15f, vehH * 0.5f + 0.55f) * s.ChaseHeight;
                        Vector3 baseTarget = rootPos + Vector3.up * (vehH * 0.45f + v.BodyOffsetY);
                        Quaternion lr = Quaternion.Euler(0f, m_lookYaw, 0f);
                        Vector3 offset = lr * (-rightH * sideDist + fwdH * ahead)
                            + Vector3.up * (height - m_lookPitch * 0.03f);
                        Vector3 desired = baseTarget + offset;

                        if (!m_smoothInit)
                        {
                            m_smoothPos = desired;
                            m_smoothInit = true;
                        }
                        else
                        {
                            m_smoothPos += carFollowFeedForward;
                            float kxz = 1f - Mathf.Exp(-dt * 6.5f);
                            float ky = 1f - Mathf.Exp(-dt * 10f);
                            m_smoothPos.x = Mathf.Lerp(m_smoothPos.x, desired.x, kxz);
                            m_smoothPos.z = Mathf.Lerp(m_smoothPos.z, desired.z, kxz);
                            m_smoothPos.y = Mathf.Lerp(m_smoothPos.y, desired.y, ky);
                        }
                        camPos = ClampBoom(lookAt, m_smoothPos, rootPos.y, inTunnel, BoomClearance, BoomLineClearance);
                        m_smoothPos = camPos;

                        Vector3 aim = baseTarget + fwdH * (speedMs * 0.06f + 0.4f);
                        Vector3 lookDir = aim - camPos;
                        if (lookDir.sqrMagnitude < 0.01f) lookDir = fwdH;
                        camRot = Quaternion.LookRotation(lookDir.normalized, Vector3.up)
                            * Quaternion.Euler(0f, 0f, effectRollDeg * 0.2f + shakeRoll * 0.5f);
                        camPos += rot * new Vector3(shakeX, shakeY, 0f) * 0.5f;
                        baseFov = extFov - 2f;
                        speedFovMul = 0.4f;
                        break;
                    }
                    case ViewWheel:
                    {
                        // Close-up on the front-left wheel so tyre spin, steering and suspension
                        // travel are all visible while driving.
                        int wi = 0;
                        Vector3 wl = spec.WheelLocal[wi];
                        float wr = Mathf.Max(0.18f, spec.WheelRadius[wi]);
                        float comp = v.WheelCompression(wi);
                        Vector3 aimLocal = new Vector3(wl.x + 0.10f, wl.y + comp * 0.5f, wl.z + wr * 0.35f);
                        Vector3 mountLocal = new Vector3(wl.x - 1.15f, wl.y + 0.62f, wl.z + wr * 2.2f + 0.85f);
                        Vector3 aim = rootPos + rot * aimLocal;
                        Quaternion lr = Quaternion.Euler(m_lookPitch * 0.5f, m_lookYaw, 0f);
                        camPos = aim + rot * (lr * (mountLocal - aimLocal));
                        camPos += rot * new Vector3(shakeX, shakeY, 0f);
                        Vector3 lookDir = aim - camPos;
                        if (lookDir.sqrMagnitude < 0.01f) lookDir = fwdH;
                        camRot = Quaternion.LookRotation(lookDir.normalized, Vector3.up);
                        camPos = ClampAboveGround(camPos, rootPos.y, RigidClearance, inTunnel);
                        baseFov = Mathf.Max(42f, extFov - 8f);
                        speedFovMul = 0f;
                        break;
                    }
                    default: // ViewOrbit
                    {
                        // Showroom-style slow orbit around the car; starts behind the car so it
                        // is a smooth continuation of the chase view.
                        if (!m_smoothInit)
                        {
                            m_smoothInit = true;
                            m_orbitAngle = yaw + 180f;
                        }
                        m_orbitAngle += dt * 20f;
                        if (m_orbitAngle > 360f) m_orbitAngle -= 360f;
                        float radius = Mathf.Max(5.6f, vehL * 1.15f + 2.2f) * s.ChaseDistance;
                        float height = Mathf.Max(1.35f, vehH * 0.55f + 0.75f) * s.ChaseHeight;
                        float a = m_orbitAngle + m_lookYaw;
                        float ar = a * Mathf.Deg2Rad;
                        float elev = Mathf.Clamp(-m_lookPitch * 0.3f, -25f, 40f);
                        Vector3 baseTarget = rootPos + Vector3.up * (vehH * 0.45f + v.BodyOffsetY);
                        Vector3 desired = baseTarget
                            + new Vector3(Mathf.Sin(ar) * radius, height + Mathf.Tan(elev * Mathf.Deg2Rad) * radius, Mathf.Cos(ar) * radius);
                        camPos = ClampBoom(baseTarget, desired, rootPos.y, inTunnel, BoomClearance, BoomLineClearance);

                        Vector3 lookDir = baseTarget - camPos;
                        if (lookDir.sqrMagnitude < 0.01f) lookDir = fwdH;
                        camRot = Quaternion.LookRotation(lookDir.normalized, Vector3.up);
                        baseFov = extFov - 2f;
                        speedFovMul = 0.3f;
                        break;
                    }
                }

                float fovTarget = baseFov + s.SpeedFov * Mathf.Pow(speedRatio, 1.35f) * speedFovMul;
                fovTarget = Mathf.Clamp(fovTarget, 30f, 120f);
                m_fovSmoothed = Mathf.Lerp(m_fovSmoothed, fovTarget, 1f - Mathf.Exp(-dt * 7f));

                m_cam.transform.position = camPos;
                m_cam.transform.rotation = camRot;
                m_cam.fieldOfView = m_fovSmoothed;
                m_cam.nearClipPlane = DriveNearClip;
                try
                {
                    // Only touch the viewport when it actually differs; assigning Camera.rect every
                    // frame forces redundant native viewport/matrix work.
                    Rect fullRect = CameraController.kFullScreenRect;
                    if (m_cam.rect != fullRect) m_cam.rect = fullRect;
                    Camera mainCam = GameBridge.MainCamera;
                    if (mainCam != null && mainCam != m_cam && mainCam.rect != fullRect) mainCam.rect = fullRect;
                }
                catch { }
                UpdateCockpitOverlay(cockpitVisible, dt);
                bool hasCarMask;
                Rect carMask;
                float carFeather;
                int carMaskMode;
                Texture carMaskTex;
                Vector4 carDepthWindow;
                bool allowMask = s.MotionBlurEnabled && !uiPanelOpen && s.MotionBlurStrength > 0.01f
                    && m_motionBlur.NeedsMask(speedRatio);
                ComputeMotionBlurCarMask(v, rootPos, rot, v.BodyOffsetY, spec, camPos, camRot, allowMask,
                    out hasCarMask, out carMask, out carFeather, out carMaskMode, out carMaskTex, out carDepthWindow);
                Vector3 camSpaceVelocity = Quaternion.Inverse(camRot) * (fwd * (v.ForwardSpeed * worldScale));
                m_motionBlur.Update(m_cam, camSpaceVelocity, speedRatio, s.MotionBlurStrength,
                    ViewMode, s.MotionBlurEnabled, uiPanelOpen, dt,
                    hasCarMask, carMask, carFeather, carMaskMode, carMaskTex, carDepthWindow);
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("DriveCamera.Apply", e);
            }
        }

        /// <summary>
        /// Screen-space protection region for the player's own vehicle. Exterior views rasterise
        /// the real vehicle mesh into a silhouette texture so only the body stays sharp (no
        /// rectangular patch of unblurred road around it). Hood/roof/wheel close-ups keep their
        /// simple screen-space regions; non-readable custom meshes fall back to the old projected
        /// AABB + view-depth slab.
        /// </summary>
        private void ComputeMotionBlurCarMask(IDriveVehicle vehicle, Vector3 rootPos, Quaternion rot, float bodyOffsetY,
            VehicleSpec spec, Vector3 camPos, Quaternion camRot, bool allowMask,
            out bool hasMask, out Rect maskRect, out float feather,
            out int maskMode, out Texture maskTex, out Vector4 depthWindow)
        {
            hasMask = false;
            maskRect = new Rect();
            feather = 0.06f;
            maskMode = DriveCarMask.ModeRect;
            maskTex = null;
            depthWindow = Vector4.zero;
            if (spec == null || !allowMask) return;

            switch (ViewMode)
            {
                case ViewCockpit:
                case ViewBumper:
                    // Cockpit is a separate overlay camera rendered after the main camera; the
                    // bumper camera sits in front of the body, so there is no visible self-car.
                    return;
                case ViewHood:
                case ViewRoof:
                    // Bonnet visible along the bottom of the frame.
                    hasMask = true;
                    maskRect = Rect.MinMaxRect(-0.25f, -0.25f, 1.25f, 0.30f);
                    feather = 0.065f;
                    return;
                case ViewWheel:
                    // Close-up of the front wheel: protect the wheel/body mass in the middle and
                    // let only the outer background streak.
                    hasMask = true;
                    maskRect = Rect.MinMaxRect(0.10f, 0.02f, 0.90f, 0.96f);
                    feather = 0.075f;
                    return;
            }

            Rect bounds;
            bool meshFailed;
            if (m_carMask.Build(m_cam, vehicle, rootPos, rot, bodyOffsetY, spec, out bounds, out meshFailed))
            {
                hasMask = true;
                maskRect = bounds;
                feather = 0.008f;
                maskMode = DriveCarMask.ModeTexture;
                maskTex = m_carMask.Texture;
                return;
            }
            if (!meshFailed) return; // vehicle is completely off-screen / behind the camera

            // Fallback for non-readable custom meshes: project the vehicle bounds into a tight
            // rounded box and gate it with the view-space depth slab.
            float fov = Mathf.Clamp(m_cam != null ? m_cam.fieldOfView : m_fovSmoothed, 1f, 170f);
            float tanHalf = Mathf.Max(0.05f, Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad));
            float aspect = (m_cam != null && m_cam.aspect > 0.05f) ? m_cam.aspect : (16f / 9f);
            Quaternion invCam = Quaternion.Inverse(camRot);
            Vector3 bmin = spec.BoundsMin;
            Vector3 bmax = spec.BoundsMax;
            float minU = float.MaxValue, maxU = float.MinValue;
            float minV = float.MaxValue, maxV = float.MinValue;
            float minZ = float.MaxValue, maxZ = float.MinValue;
            bool ok = true;
            for (int c = 0; c < 8; c++)
            {
                float x = (c & 1) == 0 ? bmin.x : bmax.x;
                float y = (c & 2) == 0 ? bmin.y : bmax.y;
                float z = (c & 4) == 0 ? bmin.z : bmax.z;
                Vector3 world = rootPos + rot * new Vector3(x, y + bodyOffsetY, z);
                Vector3 lc = invCam * (world - camPos);
                if (lc.z <= 0.12f)
                {
                    ok = false;
                    break;
                }
                if (lc.z < minZ) minZ = lc.z;
                if (lc.z > maxZ) maxZ = lc.z;
                float ndcX = lc.x / (lc.z * tanHalf * aspect);
                float ndcY = lc.y / (lc.z * tanHalf);
                float u = 0.5f + 0.5f * ndcX;
                float v = 0.5f + 0.5f * ndcY;
                if (u < minU) minU = u;
                if (u > maxU) maxU = u;
                if (v < minV) minV = v;
                if (v > maxV) maxV = v;
            }

            if (ok && maxU > minU && maxV > minV)
            {
                float w = maxU - minU;
                float h = maxV - minV;
                float padU = w * 0.015f + 0.004f;
                float padV = h * 0.015f + 0.004f;
                minU -= padU; maxU += padU;
                minV -= padV; maxV += padV;
                // Clamp huge projections (camera very close to the body) instead of falling
                // back to a smaller box that would let the car edges smear.
                minU = Mathf.Clamp(minU, -0.35f, 1.35f);
                maxU = Mathf.Clamp(maxU, -0.35f, 1.35f);
                minV = Mathf.Clamp(minV, -0.35f, 1.35f);
                maxV = Mathf.Clamp(maxV, -0.35f, 1.35f);
                if (maxU > minU && maxV > minV)
                {
                    hasMask = true;
                    maskRect = Rect.MinMaxRect(minU, minV, maxU, maxV);
                    feather = 0.008f;
                    maskMode = DriveCarMask.ModeDepthBox;
                    float span = Mathf.Max(0.01f, maxZ - minZ);
                    float depthMargin = Mathf.Clamp(span * 0.06f + 0.08f, 0.12f, 0.60f);
                    float depthFade = Mathf.Clamp(span * 0.04f + 0.06f, 0.10f, 0.45f);
                    float protectNear = Mathf.Max(0.05f, minZ - depthMargin);
                    float protectFar = maxZ + depthMargin;
                    depthWindow = new Vector4(
                        protectNear,
                        protectFar,
                        Mathf.Max(0.02f, protectNear - depthFade),
                        protectFar + depthFade);
                    return;
                }
            }

            // Last resort if the body cannot be projected cleanly (e.g. camera almost inside it).
            hasMask = true;
            maskRect = Rect.MinMaxRect(0.26f, 0.12f, 0.74f, 0.56f);
            feather = 0.06f;
        }

        private void UpdateLook(DriveInput input, ModSettings s, float dt, bool uiPanelOpen)
        {
            if (!uiPanelOpen)
            {
                if (Mathf.Abs(input.LookMouseX) > 0.0001f || Mathf.Abs(input.LookMouseY) > 0.0001f)
                {
                    m_lookYaw += input.LookMouseX * s.MouseSensitivity;
                    m_lookPitch -= input.LookMouseY * s.MouseSensitivity;
                }
                if (Mathf.Abs(input.LookStickX) > 0.001f || Mathf.Abs(input.LookStickY) > 0.001f)
                {
                    m_lookYaw += input.LookStickX * s.GamepadLookSensitivity * dt;
                    m_lookPitch -= input.LookStickY * s.GamepadLookSensitivity * dt;
                }
                if (Mathf.Abs(input.LookKeyX) > 0.001f || Mathf.Abs(input.LookKeyY) > 0.001f)
                {
                    float keySpeed = s.ArrowLookSensitivity * dt;
                    m_lookYaw += input.LookKeyX * keySpeed;
                    m_lookPitch -= input.LookKeyY * keySpeed;
                }
            }
            if (ViewMode == ViewCockpit || ViewMode == ViewHood || ViewMode == ViewRoof || ViewMode == ViewWheel)
            {
                m_lookYaw = Mathf.Clamp(m_lookYaw, -160f, 160f);
                m_lookPitch = Mathf.Clamp(m_lookPitch, -65f, 55f);
            }
            else
            {
                m_lookYaw = Mathf.Clamp(m_lookYaw, -180f, 180f);
                m_lookPitch = Mathf.Clamp(m_lookPitch, -35f, 50f);
            }

            bool looking = !uiPanelOpen && input.FreeLook;
            if (looking)
            {
                m_lookIdleTime = 0f;
            }
            else
            {
                // Cap the idle timer so it stays accurate and can still react if the delay
                // slider changes live; 5 s is the setting's maximum.
                m_lookIdleTime = Mathf.Min(m_lookIdleTime + dt, 6f);
                float delay = Mathf.Max(0f, s.LookRecenterDelay);
                if (m_lookIdleTime >= delay)
                {
                    // Start recentering only after the full hold delay; use the leftover
                    // slice of this frame so the transition in is frame-rate independent.
                    float recenterDt = Mathf.Min(dt, m_lookIdleTime - delay);
                    if (recenterDt > 0f)
                    {
                        float k = 1f - Mathf.Exp(-recenterDt / Mathf.Max(0.03f, s.LookRecenterTime));
                        m_lookYaw = Mathf.Lerp(m_lookYaw, 0f, k);
                        m_lookPitch = Mathf.Lerp(m_lookPitch, 0f, k);
                    }
                }
            }
        }

        public void ResetLook()
        {
            m_lookYaw = 0f;
            m_lookPitch = 0f;
            m_lookIdleTime = 0f;
            m_turnYaw = 0f;
            m_smoothInit = false;
        }
    }
}