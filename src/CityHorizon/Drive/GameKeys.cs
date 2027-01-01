using System;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Every rebindable driving action. The order is the storage order inside ModSettings.Keys
    /// (do not reorder existing entries: the XML stores raw KeyCode ints by index).
    /// </summary>
    public enum GameAction
    {
        Throttle = 0,
        Brake,
        SteerLeft,
        SteerRight,
        Handbrake,
        CycleCamera,
        ExitVehicle,
        ResetVehicle,
        ToggleCollision,
        Garage,
        Settings,
        ViewCockpit,
        ViewHood,
        ViewBumper,
        ViewChase,
        ViewRoof,
        ViewCloseChase,
        ViewDrone,
        ViewSide,
        ViewWheel,
        ViewOrbit,
        Map,
        ToggleClock,
        ToggleCruise,
        ToggleSpeedLimit,
        SpeedTargetDown,
        SpeedTargetUp,
        Count
    }

    /// <summary>Key bindings: defaults, validation, display names and vanilla-conflict notes.</summary>
    public static class GameKeys
    {
        public const int Count = (int)GameAction.Count;

        public static int[] Defaults()
        {
            int[] k = new int[Count];
            k[(int)GameAction.Throttle] = (int)KeyCode.W;
            k[(int)GameAction.Brake] = (int)KeyCode.S;
            k[(int)GameAction.SteerLeft] = (int)KeyCode.A;
            k[(int)GameAction.SteerRight] = (int)KeyCode.D;
            k[(int)GameAction.Handbrake] = (int)KeyCode.Space;
            k[(int)GameAction.CycleCamera] = (int)KeyCode.C;
            k[(int)GameAction.ExitVehicle] = (int)KeyCode.Escape;
            k[(int)GameAction.ResetVehicle] = (int)KeyCode.R;
            k[(int)GameAction.ToggleCollision] = (int)KeyCode.X;
            k[(int)GameAction.Garage] = (int)KeyCode.F9;
            k[(int)GameAction.Settings] = (int)KeyCode.F10;
            // Views 0..8 -> Numpad 1..9, view 9 (Orbit) -> Numpad 0.
            for (int i = 0; i < 9; i++)
                k[(int)GameAction.ViewCockpit + i] = (int)(KeyCode.Keypad1 + i);
            k[(int)GameAction.ViewCockpit + 9] = (int)KeyCode.Keypad0;
            k[(int)GameAction.Map] = (int)KeyCode.N;
            k[(int)GameAction.ToggleClock] = (int)KeyCode.T;
            k[(int)GameAction.ToggleCruise] = (int)KeyCode.G;
            k[(int)GameAction.ToggleSpeedLimit] = (int)KeyCode.H;
            k[(int)GameAction.SpeedTargetDown] = (int)KeyCode.LeftBracket;
            k[(int)GameAction.SpeedTargetUp] = (int)KeyCode.RightBracket;
            return k;
        }

        public static bool IsBindable(int v)
        {
            if (v <= 0) return false;
            KeyCode k = (KeyCode)v;
            // Mouse buttons (Mouse0+) and gamepad buttons (JoystickButton*) sit above the keyboard range.
            if (k >= KeyCode.Mouse0) return false;
            return Enum.IsDefined(typeof(KeyCode), k);
        }

        private static bool UsedBefore(int[] arr, int index, int value)
        {
            for (int i = 0; i < index; i++)
                if (arr[i] == value) return true;
            return false;
        }

        /// <summary>
        /// 0.1.4 shipped Garage = F6 and Settings = F7. Settings on F7 collided with the base
        /// game's "Debug Output" (error log) key, so the defaults moved to F9 / F10 - the F-row
        /// keys the base game does not use. A saved table that still holds the exact old
        /// default pair is upgraded on load; anything the player rebound is left untouched.
        ///
        /// Up to 0.5.2 Map shipped on M, which is the Move It mod's move-mode key. The default
        /// is now N; a saved table that still has the old M default is upgraded unless the
        /// player already put something else on N. Custom map bindings are left untouched.
        /// </summary>
        public static void MigrateLegacyDefaults(int[] keys)
        {
            if (keys == null || keys.Length != Count) return;
            int g = (int)GameAction.Garage, st = (int)GameAction.Settings;
            if (keys[g] == (int)KeyCode.F6 && keys[st] == (int)KeyCode.F7)
            {
                keys[g] = (int)KeyCode.F9;
                keys[st] = (int)KeyCode.F10;
            }
            int map = (int)GameAction.Map;
            if (keys[map] == (int)KeyCode.M)
            {
                bool nTaken = false;
                for (int i = 0; i < Count; i++)
                {
                    if (i == map) continue;
                    if (keys[i] == (int)KeyCode.N) { nTaken = true; break; }
                }
                if (!nTaken) keys[map] = (int)KeyCode.N;
            }
        }

        /// <summary>
        /// Validates a deserialized binding table; bad/duplicate entries fall back to defaults.
        /// A table saved before a new action was appended is shorter than Count: existing entries
        /// are preserved in place and only the missing trailing actions get their defaults.
        /// </summary>
        public static int[] Sanitized(int[] src)
        {
            int[] defs = Defaults();
            if (src == null) return defs;
            int[] outK = new int[Count];
            for (int i = 0; i < Count; i++)
            {
                int v = (i < src.Length) ? src[i] : defs[i];
                if (!IsBindable(v) || UsedBefore(outK, i, v)) v = defs[i];
                if (!IsBindable(v) || UsedBefore(outK, i, v)) v = (int)KeyCode.None;
                outK[i] = v;
            }
            return outK;
        }

        public static KeyCode Get(ModSettings s, GameAction action)
        {
            int i = (int)action;
            if (i < 0 || i >= Count) return KeyCode.None;
            int[] keys = s != null ? s.Keys : null;
            if (keys == null || keys.Length != Count)
            {
                int def = Defaults()[i];
                return IsBindable(def) ? (KeyCode)def : KeyCode.None;
            }
            int v = keys[i];
            return IsBindable(v) ? (KeyCode)v : KeyCode.None;
        }

        public static void Set(ModSettings s, GameAction action, KeyCode key)
        {
            if (s == null) return;
            int i = (int)action;
            if (i < 0 || i >= Count) return;
            if (s.Keys == null || s.Keys.Length != Count) s.Keys = Defaults();
            s.Keys[i] = (int)key;
        }

        public static bool Held(ModSettings s, GameAction action)
        {
            KeyCode k = Get(s, action);
            return k != KeyCode.None && Input.GetKey(k);
        }

        public static bool Pressed(ModSettings s, GameAction action)
        {
            KeyCode k = Get(s, action);
            return k != KeyCode.None && Input.GetKeyDown(k);
        }

        /// <summary>Index of the action that already uses <paramref name="key"/>, or -1.</summary>
        public static int FindOwner(ModSettings s, KeyCode key, int excludeActionIndex)
        {
            for (int i = 0; i < Count; i++)
            {
                if (i == excludeActionIndex) continue;
                if (Get(s, (GameAction)i) == key) return i;
            }
            return -1;
        }

        public static string ActionLabel(GameAction action)
        {
            switch (action)
            {
                case GameAction.Throttle: return I18n.T("油门", "Throttle");
                case GameAction.Brake: return I18n.T("刹车 / 倒车", "Brake / reverse");
                case GameAction.SteerLeft: return I18n.T("向左转", "Steer left");
                case GameAction.SteerRight: return I18n.T("向右转", "Steer right");
                case GameAction.Handbrake: return I18n.T("手刹", "Handbrake");
                case GameAction.CycleCamera: return I18n.T("切换视角", "Cycle camera");
                case GameAction.ExitVehicle: return I18n.T("退出驾驶", "Exit vehicle");
                case GameAction.ResetVehicle: return I18n.T("车辆复位", "Reset vehicle");
                case GameAction.ToggleCollision: return I18n.T("碰撞开关", "Toggle collision");
                case GameAction.Garage: return I18n.T("打开 / 关闭车库", "Garage panel");
                case GameAction.Settings: return I18n.T("打开 / 关闭设置", "Settings panel");
                case GameAction.Map: return I18n.T("打开 / 关闭地图", "Map panel");
                case GameAction.ToggleClock: return I18n.T("切换中控屏时间来源", "Toggle screen clock source");
                case GameAction.ToggleCruise: return I18n.T("定速巡航开关", "Cruise control");
                case GameAction.ToggleSpeedLimit: return I18n.T("速度上限开关", "Speed limiter");
                case GameAction.SpeedTargetDown: return I18n.T("巡航 / 限速目标速度 −5", "Cruise / limit target −5");
                case GameAction.SpeedTargetUp: return I18n.T("巡航 / 限速目标速度 +5", "Cruise / limit target +5");
                default:
                    int vi = (int)action - (int)GameAction.ViewCockpit;
                    if (vi >= 0 && vi < DriveCamera.ViewCount)
                        return I18n.T("直选视角 · ", "View · ") + DriveCamera.ViewNameFor(vi);
                    return action.ToString();
            }
        }

        // Key names are queried from HUD/OnGUI/layout and tooltip code every frame; enum ToString
        // and string concatenation here used to allocate on every query. Cache per KeyCode and
        // language so the hot paths are allocation-free.
        private static readonly string[] s_displayZh = new string[600];
        private static readonly string[] s_displayEn = new string[600];

        private static string DisplayUncached(KeyCode k)
        {
            switch (k)
            {
                case KeyCode.None: return I18n.T("未绑定", "Unbound");
                case KeyCode.Space: return I18n.T("空格", "Space");
                case KeyCode.Escape: return "Esc";
                case KeyCode.Return: return "Enter";
                case KeyCode.Tab: return "Tab";
                case KeyCode.Backspace: return "Backspace";
                case KeyCode.Delete: return "Del";
                case KeyCode.UpArrow: return "↑";
                case KeyCode.DownArrow: return "↓";
                case KeyCode.LeftArrow: return "←";
                case KeyCode.RightArrow: return "→";
                case KeyCode.LeftShift:
                case KeyCode.RightShift: return "Shift";
                case KeyCode.LeftControl:
                case KeyCode.RightControl: return "Ctrl";
                case KeyCode.LeftAlt:
                case KeyCode.RightAlt: return "Alt";
                case KeyCode.Comma: return ",";
                case KeyCode.Period: return ".";
                case KeyCode.Slash: return "/";
                case KeyCode.Semicolon: return ";";
                case KeyCode.Quote: return "'";
                case KeyCode.LeftBracket: return "[";
                case KeyCode.RightBracket: return "]";
                case KeyCode.Backslash: return "\\";
                case KeyCode.Minus: return "-";
                case KeyCode.Equals: return "=";
                case KeyCode.BackQuote: return "`";
                case KeyCode.CapsLock: return "Caps";
                case KeyCode.Insert: return "Ins";
                case KeyCode.Home: return "Home";
                case KeyCode.End: return "End";
                case KeyCode.PageUp: return "PgUp";
                case KeyCode.PageDown: return "PgDn";
                case KeyCode.Numlock: return "NumLock";
                case KeyCode.ScrollLock: return "ScrLock";
                case KeyCode.Print: return "Print";
                case KeyCode.Pause: return "Pause";
            }
            if (k >= KeyCode.Keypad0 && k <= KeyCode.Keypad9)
                return I18n.T("小键盘 ", "Num ") + ((int)(k - KeyCode.Keypad0)).ToString();
            if (k >= KeyCode.Alpha0 && k <= KeyCode.Alpha9)
                return ((int)(k - KeyCode.Alpha0)).ToString();
            return k.ToString();
        }

        public static string Display(KeyCode k)
        {
            int idx = (int)k;
            if (idx >= 0 && idx < 600)
            {
                string[] cache = I18n.IsChinese ? s_displayZh : s_displayEn;
                string s = cache[idx];
                if (s != null) return s;
                s = DisplayUncached(k);
                cache[idx] = s;
                return s;
            }
            return DisplayUncached(k);
        }

        /// <summary>Non-empty when this key also triggers a base-game function that gets suppressed while driving.</summary>
        public static string ActionNote(GameAction action)
        {
            if (action == GameAction.ResetVehicle)
                return I18n.T("单击原地复位 · 连按两次回到最近道路", "Tap: reset in place · double-tap: nearest road");
            if (action == GameAction.ToggleCruise)
                return I18n.T("≥20 km/h 开启 · 按住油门临时加速 · 刹车退出", "Needs ≥20 km/h · hold throttle to override · brake cancels");
            if (action == GameAction.ToggleSpeedLimit)
                return I18n.T("按当前车速设定 · 静止时沿用上次目标", "Uses current speed · static reuses last target");
            if (action == GameAction.SpeedTargetDown || action == GameAction.SpeedTargetUp)
                return I18n.T("±5 km/h", "±5 km/h");
            return "";
        }

        public static string VanillaNote(KeyCode k)
        {
            if (k == KeyCode.Space)
                return I18n.T("原版占用（暂停/继续）· 驾驶时自动屏蔽", "Vanilla: pause/resume · suppressed while driving");
            if (k == KeyCode.Alpha1 || k == KeyCode.Alpha2 || k == KeyCode.Alpha3)
                return I18n.T("原版占用（模拟速度）· 驾驶时自动屏蔽", "Vanilla: simulation speed · suppressed while driving");
            if (k == KeyCode.Escape)
                return I18n.T("原版占用（暂停菜单/返回）· 驾驶时自动屏蔽", "Vanilla: pause menu / back · suppressed while driving");
            if (k == KeyCode.F1)
                return I18n.T("原版占用（快速保存）· 驾驶时自动屏蔽", "Vanilla: quick save · suppressed while driving");
            if (k == KeyCode.F7)
                return I18n.T("原版占用（错误信息输出）· 建议留给原版", "Vanilla: debug output · best left to the base game");
            if (k == KeyCode.F12)
                return I18n.T("原版占用（截图，Shift+F12 高清截图）", "Vanilla: screenshot (Shift+F12 hi-res)");
            return "";
        }
    }
}