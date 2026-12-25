using System;
using System.Reflection;
using ColossalFramework;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Keeps the base-game camera from reacting to the mouse wheel while one of our IMGUI
    /// panels (garage / settings) is open. CameraController.HandleScrollWheelEvent reads
    /// Input.GetAxis("Mouse ScrollWheel") directly, so IMGUI's Event.Use() does not stop it
    /// and the map/cockpit FOV kept zooming behind the panel.
    ///
    /// CameraController.UpdateTargetPosition only polls the wheel when
    /// ToolManager.instance.m_properties.IsInsideUI is false. ToolController recomputes
    /// IsInsideUI from the cursor position every Update, so we set its backing field to true:
    ///   - right after UpdateCore in RuntimeBehaviour.Update (execution order +20000, i.e.
    ///     after ToolController.Update but before ANY LateUpdate), and
    ///   - again in EarlyLateUpdate (-20000).
    /// The Update-phase write is the one that matters: it does not rely on LateUpdate
    /// execution order relative to CameraController. When the panel closes we simply stop
    /// writing; the next ToolController.Update restores the real value. The cursor is already
    /// unlocked while a panel is open, so marking the frame as "inside UI" is also the
    /// semantically correct state.
    /// </summary>
    public static class UIPanelGuard
    {
        private static FieldInfo s_insideUiField;
        private static bool s_reflectionFailed;
        private static bool s_errorLogged;

        // The base game binds camera rotation to the middle mouse button and polls it in
        // CameraController.HandleMouseEvents, which ignores IsInsideUI and IMGUI event consumption.
        // While our map panel is open that makes middle-drag both pan the panel and rotate / lock
        // the vanilla camera behind it. Swap out just that binding for the panel's lifetime.
        private static FieldInfo s_cameraMouseRotateField;
        private static bool s_rotateReflectionFailed;
        private static bool s_rotateErrorLogged;
        private static CameraController s_blockedCamera;
        private static SavedInputKey s_savedMouseRotate;
        private static SavedInputKey s_blockedMouseRotate;

        public static void SuppressWorldInput(bool panelOpen)
        {
            SuppressWorldScroll(panelOpen);
            SuppressWorldMouseRotate(panelOpen);
        }

        public static void SuppressWorldScroll(bool panelOpen)
        {
            if (!panelOpen || s_reflectionFailed) return;
            try
            {
                ToolManager tm = Singleton<ToolManager>.instance;
                if (tm == null) { WarnOnce("ToolManager.instance is null"); return; }
                ToolController tc = tm.m_properties;
                if (tc == null) { WarnOnce("ToolManager.m_properties is null"); return; }
                if (s_insideUiField == null)
                {
                    s_insideUiField = typeof(ToolController).GetField("m_isInsideUI", BindingFlags.Instance | BindingFlags.NonPublic);
                    if (s_insideUiField == null)
                    {
                        s_reflectionFailed = true;
                        CHLog.Warn("UIPanelGuard: ToolController.m_isInsideUI not found; world scroll stays active under panels");
                        return;
                    }
                }
                if (s_insideUiField.FieldType != typeof(bool)) { WarnOnce("m_isInsideUI has unexpected type " + s_insideUiField.FieldType); return; }
                s_insideUiField.SetValue(tc, true);
            }
            catch (Exception e)
            {
                WarnOnce("SuppressWorldScroll failed: " + e);
            }
        }

        private static void WarnOnce(string msg)
        {
            if (s_errorLogged) return;
            s_errorLogged = true;
            CHLog.Warn("UIPanelGuard: " + msg);
        }

        private static void SuppressWorldMouseRotate(bool panelOpen)
        {
            if (!panelOpen)
            {
                RestoreWorldMouseRotate();
                return;
            }
            if (s_rotateReflectionFailed) return;
            try
            {
                CameraController cc = ToolsModifierControl.cameraController;
                if (cc == null) return;
                if (s_cameraMouseRotateField == null)
                {
                    s_cameraMouseRotateField = typeof(CameraController).GetField("m_cameraMouseRotate",
                        BindingFlags.Instance | BindingFlags.NonPublic);
                    if (s_cameraMouseRotateField == null)
                    {
                        s_rotateReflectionFailed = true;
                        WarnRotateOnce("CameraController.m_cameraMouseRotate not found; middle-drag can rotate the world behind panels");
                        return;
                    }
                }
                if (s_blockedCamera == cc) return;
                RestoreWorldMouseRotate();
                if (s_blockedMouseRotate == null)
                {
                    s_blockedMouseRotate = new SavedInputKey(
                        "CityHorizon_CameraRotateBlocked", Settings.gameSettingsFile, SavedInputKey.Empty, false);
                }
                s_savedMouseRotate = s_cameraMouseRotateField.GetValue(cc) as SavedInputKey;
                if (s_savedMouseRotate == null)
                {
                    s_rotateReflectionFailed = true;
                    WarnRotateOnce("CameraController.m_cameraMouseRotate is not a SavedInputKey");
                    return;
                }
                s_cameraMouseRotateField.SetValue(cc, s_blockedMouseRotate);
                s_blockedCamera = cc;
            }
            catch (Exception e)
            {
                WarnRotateOnce("SuppressWorldMouseRotate failed: " + e);
            }
        }

        private static void RestoreWorldMouseRotate()
        {
            if (s_blockedCamera == null) return;
            try
            {
                if (s_cameraMouseRotateField != null && s_savedMouseRotate != null)
                    s_cameraMouseRotateField.SetValue(s_blockedCamera, s_savedMouseRotate);
            }
            catch (Exception e)
            {
                WarnRotateOnce("RestoreWorldMouseRotate failed: " + e);
            }
            s_blockedCamera = null;
            s_savedMouseRotate = null;
        }

        private static void WarnRotateOnce(string msg)
        {
            if (s_rotateErrorLogged) return;
            s_rotateErrorLogged = true;
            CHLog.Warn("UIPanelGuard: " + msg);
        }
    }
}