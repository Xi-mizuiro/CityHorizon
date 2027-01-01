using UnityEngine;

namespace CityHorizon
{
    public class DriveInput
    {
        public float Throttle;   // 0..1 pedal (W / RT)
        public float Brake;      // 0..1 pedal (S / LT)
        public float Steer;      // -1..1, +1 = right
        public bool Handbrake;
        // True when a modal panel (map / garage / settings) holds the controls: the car should
        // brake to a stop and stay put, never auto-engage reverse or flare launch RPM.
        public bool PanelHold;
        public bool FreeLook;
        public float LookMouseX;
        public float LookMouseY;
        public float LookStickX;
        public float LookStickY;
        public float LookKeyX;
        public float LookKeyY;
        public bool UsingGamepad;

        public bool ToggleGarage;
        public bool ToggleSettings;
        public bool ToggleMap;
        public bool ToggleCamera;
        public int DirectView = -1; // direct-view keys: jump straight to a view (0-based index), -1 = none
        public bool ExitVehicle;
        public bool ResetVehicle;
        public bool ToggleCollision;
        public bool ToggleClock;
        public bool ToggleCruise;
        public bool ToggleSpeedLimit;
        public bool SpeedTargetDown;
        public bool SpeedTargetUp;

        public void ClearDriving()
        {
            Throttle = 0f;
            Brake = 0f;
            Steer = 0f;
            Handbrake = false;
            PanelHold = false;
            FreeLook = false;
            LookMouseX = 0f;
            LookMouseY = 0f;
            LookStickX = 0f;
            LookStickY = 0f;
            LookKeyX = 0f;
            LookKeyY = 0f;
        }

        public void ResetAll()
        {
            ClearDriving();
            UsingGamepad = false;
            ToggleGarage = false;
            ToggleSettings = false;
            ToggleMap = false;
            ToggleCamera = false;
            DirectView = -1;
            ExitVehicle = false;
            ResetVehicle = false;
            ToggleCollision = false;
            ToggleClock = false;
            ToggleCruise = false;
            ToggleSpeedLimit = false;
            SpeedTargetDown = false;
            SpeedTargetUp = false;
        }
    }

    public class InputState
    {
        private float m_kbSteer;
        private float m_throttle;
        private float m_brake;
        private ushort m_prevButtons;
        private bool m_havePrevButtons;
        private bool m_usingGamepad;

        // XInput button masks
        private const ushort PAD_DPAD_UP = 0x0001;
        private const ushort PAD_DPAD_DOWN = 0x0002;
        private const ushort PAD_DPAD_LEFT = 0x0004;
        private const ushort PAD_DPAD_RIGHT = 0x0008;
        private const ushort PAD_START = 0x0010;
        private const ushort PAD_BACK = 0x0020;
        private const ushort PAD_LTHUMB = 0x0040;
        private const ushort PAD_RTHUMB = 0x0080;
        private const ushort PAD_LB = 0x0100;
        private const ushort PAD_RB = 0x0200;
        private const ushort PAD_A = 0x1000;
        private const ushort PAD_B = 0x2000;
        private const ushort PAD_X = 0x4000;
        private const ushort PAD_Y = 0x8000;

        private ushort m_buttons;
        private XInputGamepad m_pad;
        private bool m_padConnected;
        private readonly DriveInput m_output = new DriveInput();

        public void ResetDriving()
        {
            m_kbSteer = 0f;
            m_throttle = 0f;
            m_brake = 0f;
        }

        private static float ApplyDeadzoneCurve(float value, float deadzone, float curve)
        {
            float a = Mathf.Abs(value);
            if (a <= deadzone) return 0f;
            float n = Mathf.Clamp01((a - deadzone) / Mathf.Max(0.01f, 1f - deadzone));
            n = Mathf.Pow(n, curve);
            return (value < 0f) ? -n : n;
        }

        private ushort JustPressed(ushort mask)
        {
            if (!m_havePrevButtons) return 0;
            return (ushort)(m_buttons & ~m_prevButtons & mask);
        }

        /// <summary>
        /// Samples gamepad + rebindable keyboard. <paramref name="uiCapturing"/> is true while the
        /// settings panel is waiting for a new key: every keyboard edge is ignored so the pressed
        /// key can never trigger a toggle / view switch / exit.
        /// </summary>
        public DriveInput Sample(float dt, bool driving, bool inputEnabled, bool uiCapturing, ModSettings s)
        {
            DriveInput inp = m_output;
            inp.ResetAll();
            if (dt < 0f) dt = 0f;
            if (dt > 0.1f) dt = 0.1f;
            if (s == null) s = ModSettings.Current;

            // Poll gamepad once per frame.
            XInputGamepad pad;
            m_padConnected = XInputReader.TryGetState(out pad);
            if (m_padConnected)
            {
                m_pad = pad;
                m_buttons = pad.wButtons;
            }
            else
            {
                m_buttons = 0;
            }

            // ---- Global toggle edges (work whether driving or not) ----
            bool padGarage = JustPressed(PAD_BACK) != 0;
            bool padSettings = JustPressed(PAD_START) != 0;
            bool padCam = JustPressed(PAD_B) != 0;
            bool padExit = JustPressed(PAD_Y) != 0;
            bool padReset = JustPressed(PAD_DPAD_DOWN) != 0;
            bool padCollision = JustPressed(PAD_X) != 0;
            bool padCruise = JustPressed(PAD_LB) != 0;
            bool padLimit = JustPressed(PAD_RB) != 0;
            bool padTargetDown = JustPressed(PAD_DPAD_LEFT) != 0;
            bool padTargetUp = JustPressed(PAD_DPAD_RIGHT) != 0;

            if (!uiCapturing)
            {
                if (m_havePrevButtons)
                {
                    inp.ToggleGarage = GameKeys.Pressed(s, GameAction.Garage) || padGarage;
                    inp.ToggleSettings = GameKeys.Pressed(s, GameAction.Settings) || padSettings;
                    inp.ToggleMap = GameKeys.Pressed(s, GameAction.Map);
                    inp.ToggleCamera = GameKeys.Pressed(s, GameAction.CycleCamera) || padCam;
                    inp.ExitVehicle = GameKeys.Pressed(s, GameAction.ExitVehicle) || padExit;
                    inp.ResetVehicle = GameKeys.Pressed(s, GameAction.ResetVehicle) || padReset;
                    inp.ToggleCollision = GameKeys.Pressed(s, GameAction.ToggleCollision) || padCollision;
                    inp.ToggleClock = GameKeys.Pressed(s, GameAction.ToggleClock);
                    inp.ToggleCruise = GameKeys.Pressed(s, GameAction.ToggleCruise) || padCruise;
                    inp.ToggleSpeedLimit = GameKeys.Pressed(s, GameAction.ToggleSpeedLimit) || padLimit;
                    inp.SpeedTargetDown = GameKeys.Pressed(s, GameAction.SpeedTargetDown) || padTargetDown;
                    inp.SpeedTargetUp = GameKeys.Pressed(s, GameAction.SpeedTargetUp) || padTargetUp;
                }
                else
                {
                    inp.ToggleGarage = GameKeys.Pressed(s, GameAction.Garage);
                    inp.ToggleSettings = GameKeys.Pressed(s, GameAction.Settings);
                    inp.ToggleMap = GameKeys.Pressed(s, GameAction.Map);
                    inp.ToggleClock = GameKeys.Pressed(s, GameAction.ToggleClock);
                    inp.ToggleCruise = GameKeys.Pressed(s, GameAction.ToggleCruise);
                    inp.ToggleSpeedLimit = GameKeys.Pressed(s, GameAction.ToggleSpeedLimit);
                    inp.SpeedTargetDown = GameKeys.Pressed(s, GameAction.SpeedTargetDown);
                    inp.SpeedTargetUp = GameKeys.Pressed(s, GameAction.SpeedTargetUp);
                }
            }
            m_prevButtons = m_buttons;
            m_havePrevButtons = true;

            if (uiCapturing || !driving || !inputEnabled)
            {
                m_kbSteer = 0f;
                m_throttle = 0f;
                m_brake = 0f;
                inp.UsingGamepad = m_usingGamepad;
                return inp;
            }

            // ---- Determine if gamepad is actively used ----
            float rawLx = m_padConnected ? Mathf.Clamp(m_pad.sThumbLX / 32767f, -1f, 1f) : 0f;
            float rawLy = m_padConnected ? Mathf.Clamp(m_pad.sThumbLY / 32767f, -1f, 1f) : 0f;
            float rawRx = m_padConnected ? Mathf.Clamp(m_pad.sThumbRX / 32767f, -1f, 1f) : 0f;
            float rawRy = m_padConnected ? Mathf.Clamp(m_pad.sThumbRY / 32767f, -1f, 1f) : 0f;
            float rawLt = m_padConnected ? (m_pad.bLeftTrigger / 255f) : 0f;
            float rawRt = m_padConnected ? (m_pad.bRightTrigger / 255f) : 0f;

            float gpSteer = ApplyDeadzoneCurve(rawLx, s.GamepadDeadzone, s.GamepadCurve);
            float gpThrottle = ApplyDeadzoneCurve(rawRt, s.GamepadDeadzone, s.GamepadCurve);
            float gpBrake = ApplyDeadzoneCurve(rawLt, s.GamepadDeadzone, s.GamepadCurve);
            float gpLookX = ApplyDeadzoneCurve(rawRx, s.GamepadDeadzone, s.GamepadCurve);
            float gpLookY = ApplyDeadzoneCurve(rawRy, s.GamepadDeadzone, s.GamepadCurve);

            bool gpActive = Mathf.Abs(gpSteer) > 0.02f || gpThrottle > 0.02f || gpBrake > 0.02f
                            || Mathf.Abs(gpLookX) > 0.02f || Mathf.Abs(gpLookY) > 0.02f
                            || (m_padConnected && (m_buttons & (PAD_A | PAD_B | PAD_X | PAD_Y | PAD_LB | PAD_RB
                                                                 | PAD_DPAD_LEFT | PAD_DPAD_RIGHT)) != 0);
            if (gpActive) m_usingGamepad = true;
            else if (Input.anyKeyDown || Mathf.Abs(Input.GetAxisRaw("Mouse X")) > 0.01f || Mathf.Abs(Input.GetAxisRaw("Mouse Y")) > 0.01f)
                m_usingGamepad = false;

            // ---- Keyboard steering ramp (starts immediately, no dead phase) ----
            float kbTarget = 0f;
            if (GameKeys.Held(s, GameAction.SteerRight)) kbTarget += 1f;
            if (GameKeys.Held(s, GameAction.SteerLeft)) kbTarget -= 1f;

            float steerTime = Mathf.Max(0.02f, s.KeyboardSteerTime);
            float returnTime = Mathf.Max(0.02f, s.KeyboardReturnTime);
            if (kbTarget != 0f)
            {
                float rate = 1f / steerTime;
                if (m_kbSteer != 0f && Mathf.Sign(kbTarget) != Mathf.Sign(m_kbSteer))
                    rate = 1f / Mathf.Min(steerTime, returnTime);
                m_kbSteer = Mathf.MoveTowards(m_kbSteer, kbTarget, rate * dt);
            }
            else
            {
                m_kbSteer = Mathf.MoveTowards(m_kbSteer, 0f, (1f / returnTime) * dt);
            }

            // ---- Pedals: combine keyboard + gamepad ----
            float rawThrottle = Mathf.Max(GameKeys.Held(s, GameAction.Throttle) ? 1f : 0f, gpThrottle);
            float rawBrake = Mathf.Max(GameKeys.Held(s, GameAction.Brake) ? 1f : 0f, gpBrake);

            float tResp = s.ThrottleResponse;
            float bResp = s.BrakeResponse;
            if (tResp <= 0.001f) m_throttle = rawThrottle;
            else m_throttle = Mathf.MoveTowards(m_throttle, rawThrottle, dt / tResp);
            if (bResp <= 0.001f) m_brake = rawBrake;
            else m_brake = Mathf.MoveTowards(m_brake, rawBrake, dt / bResp);

            inp.Throttle = Mathf.Clamp01(m_throttle);
            inp.Brake = Mathf.Clamp01(m_brake);
            inp.Handbrake = GameKeys.Held(s, GameAction.Handbrake) || (m_padConnected && (m_buttons & PAD_A) != 0);

            // Gamepad stick takes priority whenever deflected; otherwise keyboard ramp.
            if (Mathf.Abs(gpSteer) > 0.02f)
                inp.Steer = gpSteer;
            else
                inp.Steer = m_kbSteer;
            inp.Steer = Mathf.Clamp(inp.Steer, -1f, 1f);

            // ---- Free look ----
            bool rmb = Input.GetMouseButton(1);
            inp.LookMouseX = rmb ? Input.GetAxisRaw("Mouse X") : 0f;
            inp.LookMouseY = rmb ? Input.GetAxisRaw("Mouse Y") : 0f;
            inp.LookStickX = Mathf.Abs(gpLookX) > 0.02f ? gpLookX : 0f;
            inp.LookStickY = Mathf.Abs(gpLookY) > 0.02f ? gpLookY : 0f;

            // Arrow keys: hold to turn the view direction (look around), release to recenter.
            float keyLookX = 0f, keyLookY = 0f;
            if (Input.GetKey(KeyCode.LeftArrow)) keyLookX -= 1f;
            if (Input.GetKey(KeyCode.RightArrow)) keyLookX += 1f;
            if (Input.GetKey(KeyCode.DownArrow)) keyLookY -= 1f;
            if (Input.GetKey(KeyCode.UpArrow)) keyLookY += 1f;
            inp.LookKeyX = keyLookX;
            inp.LookKeyY = keyLookY;

            inp.FreeLook = rmb || inp.LookStickX != 0f || inp.LookStickY != 0f
                           || Mathf.Abs(keyLookX) > 0.01f || Mathf.Abs(keyLookY) > 0.01f;
            inp.UsingGamepad = m_usingGamepad;

            // Direct view selection: whichever view keys are bound (Numpad 1..9 / 0 by default).
            for (int i = 0; i < DriveCamera.ViewCount; i++)
            {
                if (GameKeys.Pressed(s, GameAction.ViewCockpit + i))
                {
                    inp.DirectView = i;
                    break;
                }
            }

            return inp;
        }

        public void ForceReleaseGamepadButtons()
        {
            m_prevButtons = m_buttons;
        }
    }
}