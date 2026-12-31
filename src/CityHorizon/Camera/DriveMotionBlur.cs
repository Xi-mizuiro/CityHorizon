using System;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Controls the speed-gated camera motion blur. Speed ratio uses the vehicle's stock top
    /// speed (same basis as Speed FOV), so raising the global top-speed scale does not dilute the
    /// blur curve. Low speeds stay completely clean; the effect fades in as speed builds.
    ///
    /// The flow is a real camera-space shutter displacement (metres = velocity * shutter time).
    /// DriveSpeedBlurEffect turns it (plus the camera's per-frame rotation) into a velocity buffer,
    /// dilates it through tile/neighbour max so foreground silhouettes smear, and reconstructs the
    /// final blur with a jittered multi-tap gather and soft depth occlusion weighting. Exterior
    /// views protect the player's own vehicle with an exact rasterised mesh silhouette texture
    /// (falling back to a depth-gated box only when a custom mesh is not readable).
    /// </summary>
    internal sealed class DriveMotionBlur
    {
        private const float GateStart = 0.38f;   // no blur below 38% of stock top speed
        private const float GateEnd = 0.90f;     // full gate near stock top speed
        private const float GateAttack = 0.18f;  // time constant when speeding up
        private const float GateRelease = 0.30f; // slightly slower fade when slowing down
        // Shutter duration in seconds. Camera-space displacement = velocity * ShutterSeconds * strength.
        // At 130 km/h and 100% strength the shutter travel is about 0.8 m, which gives a clear
        // speed streak on nearby roadside geometry while leaving 50 m+ scenery crisp.
        internal const float ShutterSeconds = 0.022f;
        private const float BlendSmooth = 0.12f; // smooths amount/direction changes when looking around or switching views

        private DriveSpeedBlurEffect m_effect;
        private float m_gate;
        private Vector3 m_flowSmoothed;
        private float m_scaleSmoothed;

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
            m_scaleSmoothed = 0f;
            if (m_effect != null)
            {
                try { m_effect.SetMotion(Vector3.zero, 0f, false, new Rect(), 0f, DriveCarMask.ModeRect, null, Vector4.zero); } catch { }
                try { UnityEngine.Object.Destroy(m_effect); } catch { }
                m_effect = null;
            }
        }

        /// <summary>True while the blur gate is live or about to open, so building the car mask is worthwhile.</summary>
        public bool NeedsMask(float speedRatio)
        {
            return m_gate > 0.0005f || speedRatio > GateStart;
        }

        /// <summary>
        /// Updates the blur for this camera frame. localVelocity is the vehicle's world velocity
        /// converted into the camera's local space (x right, y up, z forward), in metres/second.
        /// hasCarMask/carMask describe a normalized-viewport region around the player's own
        /// vehicle that must stay sharp in exterior views; carMaskMode selects plain rect (0),
        /// depth-gated AABB (1) or silhouette texture (2, with carMaskTexture). depthWindow is
        /// protectNear, protectFar, fadeNear, fadeFar (linear eye depth) for mode 1.
        /// </summary>
        public void Update(Camera cam, Vector3 localVelocity, float speedRatio,
            float strengthPercent, int view, bool enabled, bool uiPanelOpen, float dt,
            bool hasCarMask, Rect carMask, float carFeather, int carMaskMode, Texture carMaskTexture, Vector4 depthWindow)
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
            Vector3 flowTarget = localVelocity * (ShutterSeconds * strength);

            float blendK = 1f - Mathf.Exp(-dt / BlendSmooth);
            m_flowSmoothed = Vector3.Lerp(m_flowSmoothed, flowTarget, blendK);
            m_scaleSmoothed = Mathf.Lerp(m_scaleSmoothed, strength, blendK);
            if (m_flowSmoothed.sqrMagnitude < 0.00000001f)
            {
                m_flowSmoothed = Vector3.zero;
                m_scaleSmoothed = 0f;
                if (m_effect != null) m_effect.SetMotion(Vector3.zero, 0f, false, new Rect(), 0f, DriveCarMask.ModeRect, null, Vector4.zero);
                return;
            }

            if (m_effect == null)
            {
                m_effect = cam.gameObject.AddComponent<DriveSpeedBlurEffect>();
            }
            if (m_effect != null)
                m_effect.SetMotion(m_flowSmoothed, m_scaleSmoothed, hasCarMask, carMask, carFeather,
                    carMaskMode, carMaskTexture, depthWindow);
        }

        private void Disable()
        {
            m_gate = 0f;
            m_flowSmoothed = Vector3.zero;
            m_scaleSmoothed = 0f;
            if (m_effect != null) m_effect.SetMotion(Vector3.zero, 0f, false, new Rect(), 0f, DriveCarMask.ModeRect, null, Vector4.zero);
        }
    }
}
