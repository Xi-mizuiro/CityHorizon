using System;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Controls the speed-gated driving motion blur. Speed ratio uses the vehicle's stock top
    /// speed (same basis as Speed FOV), so raising the global top-speed scale does not dilute the
    /// blur curve. Low speeds are completely clean; blur fades in smoothly only at high speed.
    /// </summary>
    internal sealed class DriveMotionBlur
    {
        private const float GateStart = 0.42f;   // no blur below 42% of stock top speed
        private const float GateEnd = 0.95f;     // full gate near stock top speed
        private const float GateAttack = 0.18f;  // time constant when speeding up
        private const float GateRelease = 0.30f; // slightly slower fade when slowing down
        // Sample offsets at 100% strength, gate 1, view multiplier 1:
        // forward speed zooms around screen centre by up to 2.2% (≈ 10 px at 1080p edge for default 50%),
        // lateral speed shifts samples by up to 1.3% of the screen dimension.
        private const float BaseRadial = 0.022f;
        private const float BaseLateral = 0.013f;
        private const float BlendSmooth = 0.12f; // smooths direction/amount changes when looking around or switching views

        private DriveSpeedBlurEffect m_effect;
        private float m_gate;
        private float m_radialSmoothed;
        private Vector2 m_shiftSmoothed;

        /// <summary>Per-view strength ceiling. Keeps third-person self-car smear controlled.</summary>
        public static float ViewMultiplier(int view)
        {
            switch (view)
            {
                case DriveCamera.ViewCockpit: return 1.00f;
                case DriveCamera.ViewHood: return 0.90f;
                case DriveCamera.ViewBumper: return 0.88f;
                case DriveCamera.ViewChase: return 0.80f;
                case DriveCamera.ViewRoof: return 0.78f;
                case DriveCamera.ViewCloseChase: return 0.78f;
                case DriveCamera.ViewDrone: return 0.65f;
                case DriveCamera.ViewSide: return 0.65f;
                case DriveCamera.ViewWheel: return 0.40f;
                default: return 0.60f; // orbit
            }
        }

        public void Reset()
        {
            m_gate = 0f;
            m_radialSmoothed = 0f;
            m_shiftSmoothed = Vector2.zero;
            if (m_effect != null)
            {
                try { m_effect.SetBlur(0f, Vector2.zero); } catch { }
                try { UnityEngine.Object.Destroy(m_effect); } catch { }
                m_effect = null;
            }
        }

        /// <summary>
        /// Updates the blur for this camera frame. localVelocity is the vehicle's world velocity
        /// converted into the camera's local space (x right, y up, z forward).
        /// </summary>
        public void Update(Camera cam, Vector3 localVelocity, float speedRatio,
            float strengthPercent, int view, bool enabled, bool uiPanelOpen, float dt)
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
            float invSpeed = 1f / speed;
            float forwardFrac = Mathf.Abs(localVelocity.z) * invSpeed;
            float lateralX = localVelocity.x * invSpeed;
            float lateralY = localVelocity.y * invSpeed;

            float strength = Mathf.Clamp01(strengthPercent / 100f) * m_gate * ViewMultiplier(view);
            float radialTarget = BaseRadial * strength * forwardFrac;
            Vector2 shiftTarget = new Vector2(lateralX, lateralY) * (BaseLateral * strength);

            float blendK = 1f - Mathf.Exp(-dt / BlendSmooth);
            m_radialSmoothed = Mathf.Lerp(m_radialSmoothed, radialTarget, blendK);
            m_shiftSmoothed = Vector2.Lerp(m_shiftSmoothed, shiftTarget, blendK);
            float radial = m_radialSmoothed;
            Vector2 shift = m_shiftSmoothed;
            if (radial < 0.00015f && shift.sqrMagnitude < 0.00000004f)
            {
                if (m_effect != null) m_effect.SetBlur(0f, Vector2.zero);
                return;
            }

            if (m_effect == null)
            {
                m_effect = cam.gameObject.AddComponent<DriveSpeedBlurEffect>();
            }
            if (m_effect != null) m_effect.SetBlur(radial, shift);
        }

        private void Disable()
        {
            m_gate = 0f;
            m_radialSmoothed = 0f;
            m_shiftSmoothed = Vector2.zero;
            if (m_effect != null) m_effect.SetBlur(0f, Vector2.zero);
        }
    }
}