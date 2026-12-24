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
    }
}