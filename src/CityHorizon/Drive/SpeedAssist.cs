using UnityEngine;

namespace CityHorizon
{
    public enum SpeedAssistMode
    {
        Off = 0,
        Cruise = 1,
        Limit = 2
    }

    /// <summary>
    /// Session-only speed helpers for the driven vehicle:
    /// - Cruise control holds a target speed (start at >= 20 km/h); holding throttle temporarily
    ///   overrides it and releasing throttle resumes the target; brake / handbrake / panels / reset
    ///   / exiting disengage it.
    /// - Speed limiter caps forward speed at a target (starts at the current speed as-is,
    ///   or reuses the last target when stationary). The driver can still use throttle below the
    ///   target; over-speed coasts down and gets a gentle automatic service brake.
    /// Both are mutually exclusive and only inject pedals after the driver's raw input is sampled,
    /// so steering, HUD and handling stay untouched.
    /// </summary>
    public class SpeedAssist
    {
        public const float TargetStepKmh = 5f;
        public const float MinCruiseKmh = 20f;
        public const float MinLimitKmh = 10f;
        public const float MaxTargetKmh = 1000f;
        public const float DefaultLimitKmh = 50f;

        public SpeedAssistMode Mode { get; private set; }
        public float TargetKmh { get; private set; }
        /// <summary>Unscaled time of the last mode/target change; used for the HUD pill pulse.</summary>
        public float LastChangeTime { get; private set; } = -10f;
        public bool ManualThrottleOverride { get; private set; }

        private float m_lastLimitKmh = DefaultLimitKmh;
        private float m_underspeedTime;
        private float m_throttleOut;
        private float m_brakeOut;
        private float m_limitBrakeOut;
        private float m_lastCruiseSpeedKmh;
        private bool m_hasCruiseSpeed;

        public void Clear()
        {
            Mode = SpeedAssistMode.Off;
            TargetKmh = 0f;
            ResetController();
        }

        public bool CancelCruise()
        {
            if (Mode != SpeedAssistMode.Cruise) return false;
            Mode = SpeedAssistMode.Off;
            TargetKmh = 0f;
            ResetController();
            LastChangeTime = Time.unscaledTime;
            return true;
        }

        private void ResetController()
        {
            m_throttleOut = 0f;
            m_brakeOut = 0f;
            m_limitBrakeOut = 0f;
            m_underspeedTime = 0f;
            m_lastCruiseSpeedKmh = 0f;
            m_hasCruiseSpeed = false;
            ManualThrottleOverride = false;
        }

        private static bool IsForward(IDriveVehicle v)
        {
            if (v == null) return false;
            if (v.ForwardSpeed < -0.25f) return false;
            return !string.Equals(v.GearText, "R");
        }

        /// <summary>Toggle cruise control. Returns a toast message, or null when nothing to announce.</summary>
        public string ToggleCruise(IDriveVehicle v)
        {
            if (Mode == SpeedAssistMode.Cruise)
            {
                CancelCruise();
                return I18n.T("定速巡航：关闭", "Cruise: OFF");
            }
            float speed = v != null ? v.SpeedKmh : 0f;
            if (!IsForward(v) || speed < MinCruiseKmh - 0.05f)
            {
                return string.Format(
                    I18n.T("定速巡航需向前行驶且车速达到 {0:0} km/h", "Cruise needs forward motion at {0:0} km/h or above"),
                    MinCruiseKmh);
            }
            Mode = SpeedAssistMode.Cruise;
            TargetKmh = Mathf.Clamp(speed, MinCruiseKmh, MaxTargetKmh);
            ResetController();
            LastChangeTime = Time.unscaledTime;
            return string.Format(
                I18n.T("定速巡航：{0:0} km/h · 按住油门临时加速 · 踩刹车退出",
                       "Cruise: {0:0} km/h · hold throttle to override · brake cancels"),
                TargetKmh);
        }

        /// <summary>Toggle the speed limiter. Returns a toast message, or null.</summary>
        public string ToggleLimit(IDriveVehicle v)
        {
            if (Mode == SpeedAssistMode.Limit)
            {
                Mode = SpeedAssistMode.Off;
                TargetKmh = 0f;
                ResetController();
                LastChangeTime = Time.unscaledTime;
                return I18n.T("速度上限：关闭", "Speed limiter: OFF");
            }
            float speed = v != null ? v.SpeedKmh : 0f;
            float target;
            if (IsForward(v) && speed >= MinLimitKmh - 0.05f)
                target = speed;
            else
                target = m_lastLimitKmh;
            target = Mathf.Clamp(target, MinLimitKmh, MaxTargetKmh);
            Mode = SpeedAssistMode.Limit;
            TargetKmh = target;
            m_lastLimitKmh = target;
            ResetController();
            LastChangeTime = Time.unscaledTime;
            return string.Format(
                I18n.T("速度上限：{0:0} km/h · 踩油门不会超过此速度",
                       "Speed limiter: {0:0} km/h · throttle will not exceed this"),
                TargetKmh);
        }

        /// <summary>Adjust the active target by ±5 km/h. Returns a toast message only on error.</summary>
        public string AdjustTarget(int direction)
        {
            if (Mode == SpeedAssistMode.Off)
                return I18n.T("请先开启定速巡航或速度上限", "Enable cruise or the speed limiter first");
            float min = Mode == SpeedAssistMode.Cruise ? MinCruiseKmh : MinLimitKmh;
            float next = Mathf.Clamp(TargetKmh + direction * TargetStepKmh, min, MaxTargetKmh);
            if (Mathf.Abs(next - TargetKmh) < 0.01f) return null;
            TargetKmh = next;
            if (Mode == SpeedAssistMode.Limit) m_lastLimitKmh = next;
            m_underspeedTime = 0f;
            LastChangeTime = Time.unscaledTime;
            return null;
        }

        /// <summary>
        /// Injects automatic throttle/brake into <paramref name="inp"/> after the driver's raw input
        /// has been sampled. Returns a toast message when cruise auto-disengages, otherwise null.
        /// Call only while driving, with panels closed and the vehicle not focus-frozen.
        /// </summary>
        public string Apply(IDriveVehicle v, DriveInput inp, float dt, bool rail)
        {
            if (Mode == SpeedAssistMode.Off) return null;
            if (v == null || inp == null)
            {
                Clear();
                return null;
            }
            dt = Mathf.Clamp(dt, 0.0005f, 0.05f);
            float manualThrottle = Mathf.Clamp01(inp.Throttle);
            float manualBrake = Mathf.Clamp01(inp.Brake);
            bool manualHand = inp.Handbrake;
            float speed = v.SpeedKmh;

            if (Mode == SpeedAssistMode.Cruise)
            {
                if (!IsForward(v))
                {
                    CancelCruise();
                    return I18n.T("定速巡航已退出：倒车", "Cruise disengaged: reversing");
                }
                if (manualHand || manualBrake > 0.08f)
                {
                    CancelCruise();
                    return I18n.T("定速巡航已退出", "Cruise disengaged");
                }
                // A sharp, unexpected speed drop (collision / hard obstacle) should disengage at
                // once instead of pushing the throttle for the full grace period. Normal braking
                // and climbs stay well below this rate.
                if (m_hasCruiseSpeed && dt > 0.0005f)
                {
                    float dropRate = (m_lastCruiseSpeedKmh - speed) / dt;
                    if (dropRate > 55f && speed < TargetKmh - 8f)
                    {
                        CancelCruise();
                        return I18n.T("定速巡航已退出：碰撞或急剧减速", "Cruise disengaged: collision or sharp slowdown");
                    }
                }
                m_lastCruiseSpeedKmh = speed;
                m_hasCruiseSpeed = true;
                // A collision or a climb that makes the car fail to hold speed should not keep
                // pushing the throttle forever; bail out after a short grace period.
                if (TargetKmh - speed >= 18f)
                {
                    m_underspeedTime += dt;
                    if (m_underspeedTime > 1.6f)
                    {
                        CancelCruise();
                        return I18n.T("定速巡航已退出：无法维持车速", "Cruise disengaged: cannot hold speed");
                    }
                }
                else
                {
                    m_underspeedTime = 0f;
                }

                // Holding throttle lets the driver accelerate freely; releasing it resumes cruise.
                if (manualThrottle > 0.06f)
                {
                    ManualThrottleOverride = true;
                    m_throttleOut = 0f;
                    m_brakeOut = 0f;
                    return null;
                }
                ManualThrottleOverride = false;

                float error = TargetKmh - speed;
                float targetThrottle = 0f;
                float targetBrake = 0f;
                if (error > 0.4f)
                    targetThrottle = Mathf.Clamp01(error / (rail ? 22f : 10f));
                else if (error < -1.2f)
                    targetBrake = Mathf.Min(0.70f, Mathf.Clamp01((-error) / (rail ? 26f : 14f)));

                float tRate = rail ? 1.8f : 2.6f;
                float bRate = rail ? 2.2f : 3.6f;
                m_throttleOut = Mathf.MoveTowards(m_throttleOut, targetThrottle, dt * tRate);
                m_brakeOut = Mathf.MoveTowards(m_brakeOut, targetBrake, dt * bRate);
                inp.Throttle = m_throttleOut;
                inp.Brake = m_brakeOut;
                return null;
            }

            // ---- Speed limiter ----
            m_throttleOut = 0f;
            m_brakeOut = 0f;
            ManualThrottleOverride = false;
            if (!IsForward(v))
            {
                // Reverse is not speed-limited; leave the driver's pedals untouched.
                m_limitBrakeOut = 0f;
                return null;
            }
            if (manualBrake > 0.04f)
            {
                // The driver is already braking; let the pedal do the work.
                m_limitBrakeOut = 0f;
                return null;
            }

            float over = speed - TargetKmh;
            float tapered = manualThrottle;
            if (over >= -2.5f)
            {
                // Smoothly close the throttle as the target speed approaches, then cut it fully.
                float allowed = Mathf.Clamp01(-over / 2.5f);
                tapered = Mathf.Min(manualThrottle, allowed);
            }
            inp.Throttle = tapered;

            float targetLimitBrake = 0f;
            if (over > 1.0f)
                targetLimitBrake = Mathf.Min(0.55f, (over - 0.5f) / (rail ? 30f : 26f));
            m_limitBrakeOut = Mathf.MoveTowards(m_limitBrakeOut, targetLimitBrake, dt * 2.5f);
            inp.Brake = Mathf.Max(manualBrake, m_limitBrakeOut);
            return null;
        }
    }
}
