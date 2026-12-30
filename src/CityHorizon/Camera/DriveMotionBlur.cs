using System;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Controls the speed-gated driving motion blur. Speed ratio uses the vehicle's stock top
    /// speed (same basis as Speed FOV), so raising the global top-speed scale does not dilute the
    /// blur curve. Low speeds stay completely clean; the effect fades in as speed builds.
    ///
    /// The effect is driven as a camera-space translation flow rather than a screen-centred zoom:
    /// the vehicle's real velocity direction in camera space defines where the focus of expansion
    /// is. Looking forward produces a radial flow around the road's vanishing point, while
    /// looking sideways automatically becomes a directional lateral streak. The render layer
    /// masks the flow to the outer part of the screen and protects the player's own vehicle, so
    /// the centre/road stays crisp and the car does not smear.
    /// </summary>
    internal sealed class DriveMotionBlur
    {
        private const float GateStart = 0.38f;   // no blur below 38% of stock top speed
        private const float GateEnd = 0.90f;     // full gate near stock top speed
        private const float GateAttack = 0.18f;  // time constant when speeding up
        private const float GateRelease = 0.30f; // slightly slower fade when slowing down
        // Trail length in normalized-device units at 100% strength, gate 1, view multiplier 1.
        // For forward driving, the far edge of the screen shifts by 5.5% of the half-width on the
        // furthest shutter sample (about 53 px at 1080p before the edge mask), while the centre
        // remains sharp. The edge mask keeps the perceived amount controlled by the slider.
        private const float BaseTrail = 0.055f;
        private const float BlendSmooth = 0.12f; // smooths direction/amount changes when looking around or switching views

        private DriveSpeedBlurEffect m_effect;
        private float m_gate;
        private Vector3 m_flowSmoothed;

        /// <summary>Per-view strength ceiling. Keeps third-person self-car smear controlled.</summary>
        public static float ViewMultiplier(int view)
        {
            switch (view)
            {
                case DriveCamera.ViewCockpit: return 1.00f;
                case DriveCamera.ViewHood: return 0.85f;
                case DriveCamera.ViewBumper: return 0.95f;
                case DriveCamera.ViewChase: return 0.92f;
                case DriveCamera.ViewRoof: return 0.85f;
                case DriveCamera.ViewCloseChase: return 0.95f;
                case DriveCamera.ViewDrone: return 0.72f;
                case DriveCamera.ViewSide: return 0.85f;
                case DriveCamera.ViewWheel: return 0.55f;
                default: return 0.60f; // orbit
            }
        }

        public void Reset()
        {
            m_gate = 0f;
            m_flowSmoothed = Vector3.zero;
            if (m_effect != null)
            {
                try { m_effect.SetFlow(Vector3.zero, false, new Rect(), 0f); } catch { }
                try { UnityEngine.Object.Destroy(m_effect); } catch { }
                m_effect = null;
            }
        }

        /// <summary>
        /// Updates the blur for this camera frame. localVelocity is the vehicle's world velocity
        /// converted into the camera's local space (x right, y up, z forward).
        /// hasCarMask/carMask describe a normalized-viewport rectangle around the player's own
        /// vehicle that must stay sharp in exterior views.
        /// </summary>
        public void Update(Camera cam, Vector3 localVelocity, float speedRatio,
            float strengthPercent, int view, bool enabled, bool uiPanelOpen, float dt,
            bool hasCarMask, Rect carMask, float carFeather)
        {
            if (cam == null || !enabled || uiPanelOpen || strengthPercent <= 0.01f)
            {
                Disable();
                return;
            }
            if (dt <= 0f) dt = 0.016f;
            if (dt > 0.1f) dt = 0.1f;

            float t = Mathf.Clamp01((speedRatio - GateStart) / (GateEnd - GateStart));
            float targetGate = t * t * (3f - 2f * t);
            float tau = targetGate > m_gate ? GateAttack : GateRelease;
            m_gate = Mathf.Lerp(m_gate, targetGate, 1f - Mathf.Exp(-dt / tau));
            if (m_gate < 0.0005f) m_gate = 0f;

            if (m_gate <= 0f)
            {
                Disable();
                return;
            }

            float speed = localVelocity.magnitude;
            if (speed < 0.05f)
            {
                Disable();
                return;
            }

            float strength = Mathf.Clamp01(strengthPercent / 100f) * m_gate * ViewMultiplier(view);
            Vector3 flowTarget = (localVelocity / speed) * (BaseTrail * strength);

            float blendK = 1f - Mathf.Exp(-dt / BlendSmooth);
            m_flowSmoothed = Vector3.Lerp(m_flowSmoothed, flowTarget, blendK);
            if (m_flowSmoothed.sqrMagnitude < 0.00000004f)
            {
                m_flowSmoothed = Vector3.zero;
                if (m_effect != null) m_effect.SetFlow(Vector3.zero, false, new Rect(), 0f);
                return;
            }

            if (m_effect == null)
            {
                m_effect = cam.gameObject.AddComponent<DriveSpeedBlurEffect>();
            }
            if (m_effect != null) m_effect.SetFlow(m_flowSmoothed, hasCarMask, carMask, carFeather);
        }

        private void Disable()
        {
            m_gate = 0f;
            m_flowSmoothed = Vector3.zero;
            if (m_effect != null) m_effect.SetFlow(Vector3.zero, false, new Rect(), 0f);
        }
    }
}