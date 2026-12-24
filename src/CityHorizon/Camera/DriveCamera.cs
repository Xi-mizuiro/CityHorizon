using System;
using System.Collections;
using ColossalFramework;
using ColossalFramework.UI;
using UnityEngine;
using UnityStandardAssets.ImageEffects;

namespace CityHorizon
{
    /// <summary>
    /// Takes over the game's main camera while driving. Supports four views:
    /// 0 cockpit (procedural dashboard), 1 hood, 2 bumper, 3 chase.
    /// The camera is positioned in LateUpdate directly from the freshest physics state
    /// so there is no extra frame of latency.
    /// </summary>
    public class DriveCamera
    {
        public const int ViewCockpit = 0;
        public const int ViewHood = 1;
        public const int ViewBumper = 2;
        public const int ViewChase = 3;
        public const int ViewCount = 4;

        public int ViewMode;

        /// <summary>
        /// Near clip plane used while driving. It must stay reasonably large: CS1's deferred
        /// lighting pass (light volumes) breaks down with a tiny near plane, so the old 0.04
        /// value made a large share of frames drop their local lights at night (flickering
        /// street lamps, dark roads). Measured on the night test scene: near 0.04 -> ~35-42 %
        /// dark frames, 0.20 -> ~27 %, 0.30 -> ~1-8 %, 0.35-0.45 -> occasional single-frame
        /// dips, 0.50 -> rare single-frame dips (~0.1-0.2 % of frames; 1.0 shows the same,
        /// so the residual is not a near-plane effect). All four camera views keep their
        /// geometry outside 0.56 m.
        /// </summary>
        public const float DriveNearClip = 0.5f;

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
        private Vector3 m_savedPos;
        private Quaternion m_savedRot;

        private bool m_savedNotif, m_savedBorders, m_savedDistrict, m_savedRoadNames;
        private bool m_savedTutorial, m_savedDisaster, m_savedProp;
        private bool m_savedUiCamEnabled;
        private bool m_savedCursorVisible;
        private CursorLockMode m_savedCursorLock;
        private bool m_savedCursorState;

        private CockpitVisual m_cockpit;

        // Look-around
        private float m_lookYaw;
        private float m_lookPitch;
        private float m_fovSmoothed = 60f;
        private Vector3 m_chasePos;
        private bool m_chaseInit;
        private float m_prevForwardSpeed;
        private bool m_havePrevSpeed;
        private float m_pitchSmoothed;
        private float m_rollSmoothed;

        public void ToggleView()
        {
            ViewMode = (ViewMode + 1) % ViewCount;
        }

        public string ViewName()
        {
            switch (ViewMode)
            {
                case ViewCockpit: return I18n.T("座舱", "Cockpit");
                case ViewHood: return I18n.T("引擎盖", "Hood");
                case ViewBumper: return I18n.T("保险杠", "Bumper");
                default: return I18n.T("追尾", "Chase");
            }
        }

        public void Enter(PlayerVehicle v, ModSettings s)
        {
            if (m_active) Exit();
            if (v == null || v.Root == null) return;
            try
            {
                m_gameCam = ToolsModifierControl.cameraController;
                if (m_gameCam == null) { CHLog.Warn("DriveCamera.Enter: no CameraController"); return; }
                m_cam = m_gameCam.m_camera != null ? m_gameCam.m_camera : Camera.main;
                if (m_cam == null) { CHLog.Warn("DriveCamera.Enter: no camera"); return; }

                m_savedPos = m_cam.transform.position;
                m_savedRot = m_cam.transform.rotation;
                m_savedFov = m_cam.fieldOfView;
                m_savedNear = m_cam.nearClipPlane;
                m_savedFar = m_cam.farClipPlane;
                m_savedRect = Camera.main != null ? Camera.main.rect : m_cam.rect;
                m_savedShadow = QualitySettings.shadowDistance;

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
                    if (Camera.main != null) Camera.main.rect = CameraController.kFullScreenRect;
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

                ViewMode = Mathf.Clamp(s.DefaultView, 0, ViewCount - 1);
                m_lookYaw = 0f;
                m_lookPitch = 0f;
                m_fovSmoothed = s.CockpitFov;
                m_chaseInit = false;
                m_havePrevSpeed = false;
                m_pitchSmoothed = 0f;
                m_rollSmoothed = 0f;
                m_active = true;
            }
            catch (Exception e)
            {
                CHLog.Error("DriveCamera.Enter failed", e);
                try { Exit(); } catch { }
            }
        }

        public void Exit()
        {
            if (!m_active) return;
            m_active = false;
            try
            {
                if (m_cockpit != null && m_cockpit.Root != null)
                    UnityEngine.Object.Destroy(m_cockpit.Root);
                m_cockpit = null;

                try { if (m_tilt != null) m_tilt.enabled = m_savedTiltEnabled; } catch { }
                try { if (m_dof != null) m_dof.enabled = m_savedDofEnabled; } catch { }

                if (m_cam != null)
                {
                    m_cam.fieldOfView = m_savedFov;
                    m_cam.nearClipPlane = m_savedNear;
                    m_cam.farClipPlane = m_savedFar;
                    m_cam.transform.position = m_savedPos;
                    m_cam.transform.rotation = m_savedRot;
                    try { m_cam.rect = m_savedRect; } catch { }
                }
                try { if (Camera.main != null) Camera.main.rect = m_savedRect; } catch { }
                try { QualitySettings.shadowDistance = m_savedShadow; } catch { }
                HideGameUi(false);
                try { if (m_gameCam != null) m_gameCam.enabled = true; } catch { }
                try { FPSCameraCompat.ResumeIfSuspended(); } catch { }

                if (m_savedCursorState)
                {
                    Cursor.visible = m_savedCursorVisible;
                    Cursor.lockState = m_savedCursorLock;
                }
            }
            catch (Exception e)
            {
                CHLog.Error("DriveCamera.Exit failed", e);
            }
            finally
            {
                m_cam = null;
                m_gameCam = null;
                m_tilt = null;
                m_dof = null;
            }
        }

        public static void SetCursorLocked(bool locked)
        {
            try
            {
                Cursor.visible = !locked;
                Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
            }
            catch { }
        }

        private void HideGameUi(bool hide)
        {
            try
            {
                UIView view = UIView.GetAView();
                if (view != null && view.uiCamera != null)
                {
                    if (hide) { m_savedUiCamEnabled = view.uiCamera.enabled; }
                    view.uiCamera.enabled = hide ? false : m_savedUiCamEnabled;
                }
                else
                {
                    UIView.Show(!hide);
                }
            }
            catch
            {
                try { UIView.Show(!hide); } catch { }
            }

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

        /// <summary>Called from LateUpdate while driving. dt is unscaled frame delta.</summary>
        public void Apply(PlayerVehicle v, DriveInput input, ModSettings s, float dt, bool uiPanelOpen)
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

                Vector3 rootPos = v.Position;
                Quaternion rot = v.Rotation;
                Vector3 fwd = rot * Vector3.forward;
                Vector3 fwdH = fwd; fwdH.y = 0f;
                if (fwdH.sqrMagnitude < 0.0001f) fwdH = Vector3.forward;
                fwdH.Normalize();
                float yaw = Mathf.Atan2(fwdH.x, fwdH.z) * Mathf.Rad2Deg;

                float maxSpeed = Mathf.Max(1f, v.MaxSpeedNow);
                float speedRatio = Mathf.Clamp01(v.SpeedKmh / (maxSpeed * 3.6f));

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

                // Shake: road surface + speed, stronger off-road
                float shakeAmp = 0f;
                if (s.CameraShake > 0.001f)
                {
                    float speedK = Mathf.Clamp01(v.SpeedKmh / 60f);
                    float roughness = v.OnRoad ? 1f : 2.6f;
                    shakeAmp = (0.0012f + 0.012f * speedK * roughness) * s.CameraShake * (0.4f + 0.6f * speedRatio);
                }
                float t = Time.unscaledTime;
                float shakeX = (Mathf.PerlinNoise(t * 27.3f, 1.7f) - 0.5f) * 2f * shakeAmp;
                float shakeY = (Mathf.PerlinNoise(t * 31.1f, 8.3f) - 0.5f) * 2f * shakeAmp;
                float shakeRoll = (Mathf.PerlinNoise(t * 23.7f, 4.1f) - 0.5f) * 2f * shakeAmp * 55f * s.CameraShake;

                float baseFov;
                switch (ViewMode)
                {
                    case ViewCockpit: baseFov = s.CockpitFov; break;
                    case ViewHood: baseFov = 68f; break;
                    case ViewBumper: baseFov = 74f; break;
                    default: baseFov = 62f; break;
                }
                float fovTarget = baseFov + s.SpeedFov * Mathf.Pow(speedRatio, 1.35f) * (ViewMode == ViewChase ? 0.75f : 1f);
                m_fovSmoothed = Mathf.Lerp(m_fovSmoothed, fovTarget, 1f - Mathf.Exp(-dt * 7f));

                Vector3 camPos;
                Quaternion camRot;

                if (ViewMode == ViewChase)
                {
                    float dist = Mathf.Max(4.6f, v.Spec.Length * 0.85f + 4.4f);
                    float height = Mathf.Max(1.8f, v.Spec.Height * 0.62f + 1.35f);
                    float orbitYaw = yaw + m_lookYaw;
                    float orbitPitch = Mathf.Clamp(m_lookPitch * 0.35f, -20f, 35f);
                    Vector3 target = rootPos + Vector3.up * (v.Spec.Height * 0.55f + v.BodyOffsetY);
                    Vector3 dir = Quaternion.Euler(-orbitPitch, orbitYaw, 0f) * Vector3.back;
                    Vector3 desired = target + dir * dist + Vector3.up * (height * 0.35f);
                    // Keep camera above the car's ground line
                    desired.y = Mathf.Max(desired.y, rootPos.y + 0.9f);
                    if (!m_chaseInit)
                    {
                        m_chasePos = desired;
                        m_chaseInit = true;
                    }
                    else
                    {
                        m_chasePos = Vector3.Lerp(m_chasePos, desired, 1f - Mathf.Exp(-dt * 9f));
                    }
                    camPos = m_chasePos + rot * new Vector3(shakeX, shakeY, 0f);
                    // Never let the chase camera sink into terrain/banks (the old code only
                    // clamped against the car's ground line, so reversing onto a slope pushed
                    // the lens underground).
                    float chaseTerrain = GameBridge.SampleTerrainY(camPos.x, camPos.z, camPos.y);
                    if (camPos.y < chaseTerrain + 0.45f)
                    {
                        camPos.y = chaseTerrain + 0.45f;
                        m_chasePos.y = Mathf.Max(m_chasePos.y, camPos.y);
                    }
                    Vector3 lookDir = (target - camPos);
                    if (lookDir.sqrMagnitude < 0.01f) lookDir = fwdH;
                    camRot = Quaternion.LookRotation(lookDir.normalized, Vector3.up) * Quaternion.Euler(0f, 0f, effectRollDeg * 0.35f + shakeRoll);
                }
                else
                {
                    Vector3 local;
                    if (ViewMode == ViewCockpit)
                    {
                        Vector3 eye = v.Spec.EyeLocal;
                        local = new Vector3(
                            eye.x + s.SeatOffsetX,
                            eye.y + v.BodyOffsetY + s.SeatOffsetY,
                            eye.z + s.SeatOffsetZ);
                        if (m_cockpit != null)
                        {
                            m_cockpit.UpdatePose(eye, v.BodyOffsetY, s.CockpitScale, s.SeatOffsetZ);
                            m_cockpit.MaxSpeedKmh = maxSpeed * 3.6f;
                            m_cockpit.UpdateGauges(v.SteerAngle, v.SpeedKmh, v.Rpm);
                        }
                    }
                    else if (ViewMode == ViewHood)
                    {
                        Vector3 hood = v.Spec.HoodLocal;
                        local = new Vector3(hood.x, hood.y + v.BodyOffsetY, hood.z);
                    }
                    else
                    {
                        Vector3 bumper = v.Spec.BumperLocal;
                        local = new Vector3(bumper.x, bumper.y + v.BodyOffsetY * 0.4f, bumper.z);
                    }
                    camPos = rootPos + rot * local;
                    camPos += rot * new Vector3(shakeX, shakeY, 0f);
                    float pitchUp = -m_lookPitch + effectPitchDeg;
                    camRot = rot * Quaternion.Euler(-pitchUp, m_lookYaw, effectRollDeg + shakeRoll);
                }

                if (ViewMode != ViewChase)
                {
                    float camTerrain = GameBridge.SampleTerrainY(camPos.x, camPos.z, camPos.y);
                    if (camPos.y < camTerrain + 0.25f) camPos.y = camTerrain + 0.25f;
                }

                m_cam.transform.position = camPos;
                m_cam.transform.rotation = camRot;
                m_cam.fieldOfView = m_fovSmoothed;
                m_cam.nearClipPlane = DriveNearClip;
                try
                {
                    m_cam.rect = CameraController.kFullScreenRect;
                    if (Camera.main != null && Camera.main != m_cam) Camera.main.rect = CameraController.kFullScreenRect;
                }
                catch { }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("DriveCamera.Apply", e);
            }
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
            }
            if (ViewMode == ViewCockpit || ViewMode == ViewHood)
            {
                m_lookYaw = Mathf.Clamp(m_lookYaw, -160f, 160f);
                m_lookPitch = Mathf.Clamp(m_lookPitch, -65f, 55f);
            }
            else
            {
                m_lookYaw = Mathf.Clamp(m_lookYaw, -180f, 180f);
                m_lookPitch = Mathf.Clamp(m_lookPitch, -35f, 50f);
            }

            if (!input.FreeLook || uiPanelOpen)
            {
                float k = 1f - Mathf.Exp(-dt / Mathf.Max(0.03f, s.LookRecenterTime));
                m_lookYaw = Mathf.Lerp(m_lookYaw, 0f, k);
                m_lookPitch = Mathf.Lerp(m_lookPitch, 0f, k);
            }
        }

        public void ResetLook()
        {
            m_lookYaw = 0f;
            m_lookPitch = 0f;
            m_chaseInit = false;
        }
    }
}