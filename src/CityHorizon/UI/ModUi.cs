using System;
using System.Collections.Generic;
using UnityEngine;

namespace CityHorizon
{
    public class HudData
    {
        public bool Driving;
        public bool CollisionEnabled;
        public bool Handbrake;
        public bool OnRoad;
        public bool UsingGamepad;
        public float SpeedKmh;
        public float Rpm;
        public float IdleRpm;
        public float RedlineRpm;
        public string GearText = "D1";
        public string ViewName = "";

        // Spawn placement mode
        public bool Placing;
        public bool PlaceHasSpot;
        public bool PlaceValid;
        public bool PlaceOnRoad;
        public int PlaceReason;
        public float PlaceYawOffset;
    }

    /// <summary>IMGUI front-end: garage panel (F9), settings panel (F10), driving HUD, toasts and idle hint.</summary>
    public partial class ModUi
    {
        public bool GarageOpen;
        public bool SettingsOpen;
        public bool SearchFocused;

        public Func<VehicleEntry, bool> OnSpawn;
        public Action OnGarageClosed;
        public Action OnSettingsClosed;
        public Action OnDefaultsReset;

        private string m_search = "";
        private int m_classFilter = -1;
        private Vector2 m_garageScroll;
        private Vector2 m_settingsScroll;
        private float m_settingsContentH;
        private int m_tabIndex;
        private List<VehicleEntry> m_entries;
        private bool m_catalogLoaded;
        private float m_resetConfirmUntil;

        // Key rebinding (F10 “键位” tab)
        private int m_captureAction = -1;          // GameAction index waiting for a key, -1 = none
        private string m_captureMsg = "";
        private Color m_captureMsgColor = Color.white;
        private float m_keyResetConfirmUntil;
        private int m_swallowUntilFrame = -1;

        /// <summary>True while the settings panel waits for a new key press.</summary>
        public bool CapturingKey { get { return m_captureAction >= 0; } }

        /// <summary>
        /// True on the frame right after a capture finished: Unity's Input.GetKeyDown for the key
        /// that was just consumed by the IMGUI capture can still fire one Update later, so all
        /// driving toggles must be ignored on that frame.
        /// </summary>
        public bool SwallowingKey { get { return Time.frameCount <= m_swallowUntilFrame; } }

        /// <summary>Stops waiting for a key without changing any binding.</summary>
        public void CancelCapture()
        {
            m_captureAction = -1;
            m_captureMsg = "";
        }

        private string m_toast = "";
        private float m_toastUntil;
        private float m_toastDuration = 2.2f;

        private Font m_font;
        private bool m_init;
        private float m_scale = 1f;
        private float m_vw, m_vh;

        // Procedural textures -------------------------------------------------------------
        private Texture2D m_texDim, m_texWhite, m_texHairline, m_texDot, m_texFill;
        private Texture2D m_iconAll, m_iconCar, m_iconVan, m_iconBus, m_iconTruck, m_iconOther;
        private Texture2D m_iconSearch, m_iconGauge, m_iconTire, m_iconCamera, m_iconKey, m_iconSliders, m_iconCheck;

        // Box / panel styles
        private GUIStyle m_boxWindow, m_boxShadow, m_boxDeep, m_boxRowHover, m_boxRowSel, m_boxChip, m_boxChipAccent;
        private GUIStyle m_boxBadge, m_boxTrack, m_boxValue, m_boxToggle, m_boxToggleOn, m_boxKeyChip;

        // Controls
        private GUIStyle m_btn, m_btnSmall, m_btnAccent, m_btnAccentSmall, m_btnOutlineSmall, m_btnClose, m_btnDanger;
        private GUIStyle m_btnKey, m_btnKeyCapture, m_chip, m_chipActive, m_nav, m_navActive;
        private GUIStyle m_searchField, m_toggleLabel, m_slider, m_thumb;

        // Text
        private GUIStyle m_lbl, m_lblDim, m_lblSmall, m_lblTiny, m_center, m_centerTiny;
        private GUIStyle m_title, m_subtitle, m_section, m_status, m_rowName, m_rowSub, m_valueText, m_keyLabel;
        private GUIStyle m_hintWrap, m_noteWrap, m_noteSmall;
        private GUIStyle m_speed, m_gear, m_toastStyle;
        private float m_contentW = 900f;

        public void SetToast(string msg, float seconds = 2.2f)
        {
            m_toast = msg ?? "";
            m_toastDuration = Mathf.Max(0.5f, seconds);
            m_toastUntil = Time.unscaledTime + m_toastDuration;
        }

        public void CloseAll()
        {
            GarageOpen = false;
            SettingsOpen = false;
            MapOpen = false;
            m_mapDragging = false;
            m_mapHoverValid = false;
            m_miniInit = false;
            m_miniYaw = 0f;
            m_miniView = 470f;
            SearchFocused = false;
            m_catalogLoaded = false;
            m_entries = null;
            m_captureAction = -1;
            m_captureMsg = "";
            try { GUIUtility.keyboardControl = 0; } catch { }
        }

        public void OpenGarage()
        {
            if (!m_catalogLoaded || m_entries == null)
            {
                m_entries = VehicleCatalog.Build();
                m_catalogLoaded = true;
            }
            // Leaving another panel: let it save / run its close hooks first.
            if (MapOpen) CloseMap();
            if (SettingsOpen) CloseSettings();
            GarageOpen = true;
            MapOpen = false;
            m_mapDragging = false;
            m_garageScroll = Vector2.zero;
            RefreshFiltered();
        }

        public void CloseGarage()
        {
            if (!GarageOpen) return;
            GarageOpen = false;
            SearchFocused = false;
            try { GUIUtility.keyboardControl = 0; } catch { }
            if (OnGarageClosed != null) OnGarageClosed();
        }

        public void OpenSettings()
        {
            if (MapOpen) CloseMap();
            if (GarageOpen) CloseGarage();
            SettingsOpen = true;
            MapOpen = false;
            m_mapDragging = false;
            m_settingsScroll = Vector2.zero;
            m_settingsContentH = 0f;
            m_resetConfirmUntil = 0f;
            m_captureAction = -1;
            m_captureMsg = "";
            m_keyResetConfirmUntil = 0f;
        }

        public void CloseSettings()
        {
            if (!SettingsOpen) return;
            SettingsOpen = false;
            m_resetConfirmUntil = 0f;
            m_captureAction = -1;
            m_captureMsg = "";
            m_keyResetConfirmUntil = 0f;
            if (OnSettingsClosed != null) OnSettingsClosed();
        }

        private void RefreshCatalog()
        {
            m_entries = VehicleCatalog.Build();
            m_catalogLoaded = true;
            m_garageScroll = Vector2.zero;
        }

        // ------------------------------------------------------------ setup
        private void EnsureInit()
        {
            if (m_init) return;
            m_init = true;
            try
            {
                m_font = Font.CreateDynamicFontFromOSFont(
                    new string[] { "Microsoft YaHei UI", "Microsoft YaHei", "微软雅黑", "SimHei", "PingFang SC", "Arial" }, 16);
            }
            catch { m_font = null; }

            // ---------------------------------------------------------------- palette
            Color textMain = new Color(0.87f, 0.91f, 0.94f, 1f);
            Color textSoft = new Color(0.67f, 0.74f, 0.79f, 1f);
            Color textMuted = new Color(0.50f, 0.58f, 0.63f, 1f);
            Color accent = new Color(0.31f, 0.61f, 0.80f, 1f);          // vanilla steel blue
            Color accentLight = new Color(0.61f, 0.84f, 0.95f, 1f);

            m_texWhite = Tex(Color.white);
            m_texHairline = Tex(new Color(1f, 1f, 1f, 0.075f));
            m_texDim = GradientTex(new Color(0.025f, 0.040f, 0.055f, 0.56f), new Color(0.010f, 0.020f, 0.030f, 0.72f));

            // Panel & container sprites
            Color panelTop = new Color(0.143f, 0.186f, 0.220f, 0.975f);
            Color panelBot = new Color(0.102f, 0.137f, 0.165f, 0.985f);
            Color panelBorder = new Color(0.330f, 0.404f, 0.463f, 0.96f);
            Color deepTop = new Color(0.078f, 0.110f, 0.135f, 0.90f);
            Color deepBot = new Color(0.062f, 0.090f, 0.113f, 0.92f);
            Color deepBorder = new Color(0.220f, 0.275f, 0.318f, 0.90f);

            m_boxWindow = BoxStyle(RoundTex(panelTop, panelBot, panelBorder, 1, 6), 8);
            m_boxShadow = BoxStyle(ShadowTex(64), 22);
            m_boxDeep = BoxStyle(RoundTex(deepTop, deepBot, deepBorder, 1, 5), 8);
            m_boxRowHover = BoxStyle(RoundTex(new Color(1f, 1f, 1f, 0.050f), new Color(1f, 1f, 1f, 0.035f), new Color(1f, 1f, 1f, 0f), 0, 5), 5);
            m_boxRowSel = BoxStyle(RoundTex(new Color(accent.r, accent.g, accent.b, 0.19f), new Color(accent.r, accent.g, accent.b, 0.13f), new Color(accent.r, accent.g, accent.b, 0.55f), 1, 5), 5);
            m_boxChip = BoxStyle(RoundTex(new Color(1f, 1f, 1f, 0.075f), new Color(1f, 1f, 1f, 0.05f), new Color(1f, 1f, 1f, 0.10f), 1, 5), 5);
            m_boxChipAccent = BoxStyle(RoundTex(new Color(accent.r, accent.g, accent.b, 0.24f), new Color(accent.r, accent.g, accent.b, 0.16f), new Color(accent.r, accent.g, accent.b, 0.65f), 1, 5), 5);
            m_boxBadge = BoxStyle(RoundTex(Color.white, Color.white, new Color(1f, 1f, 1f, 0f), 0, 5), 8);
            m_texDot = MakeIcon(16, delegate(float x, float y) { return SdCircle(x, y, 0f, 0f, 6.8f); });
            m_texFill = GradientTex(accentLight, accent);
            m_boxTrack = BoxStyle(RoundTex(new Color(0.065f, 0.090f, 0.110f, 0.95f), new Color(0.065f, 0.090f, 0.110f, 0.95f), new Color(0.205f, 0.260f, 0.305f, 0.95f), 1, 5), 5);
            m_boxValue = BoxStyle(RoundTex(new Color(0.070f, 0.100f, 0.125f, 0.92f), new Color(0.060f, 0.085f, 0.108f, 0.92f), new Color(0.210f, 0.270f, 0.315f, 0.90f), 1, 4), 5);
            m_boxToggle = BoxStyle(RoundTex(new Color(0.080f, 0.112f, 0.138f, 0.98f), new Color(0.072f, 0.102f, 0.126f, 0.98f), new Color(0.310f, 0.380f, 0.432f, 0.96f), 1, 4), 5);
            m_boxToggleOn = BoxStyle(RoundTex(new Color(0.380f, 0.685f, 0.880f, 1f), new Color(0.255f, 0.535f, 0.730f, 1f), new Color(0.600f, 0.830f, 0.950f, 0.96f), 1, 4), 5);
            m_boxKeyChip = BoxStyle(RoundTex(new Color(0.155f, 0.200f, 0.238f, 0.98f), new Color(0.118f, 0.158f, 0.192f, 0.98f), new Color(0.360f, 0.435f, 0.492f, 0.95f), 1, 4), 5);

            // Buttons
            Texture2D btnN = RoundTex(new Color(0.176f, 0.226f, 0.267f, 0.98f), new Color(0.133f, 0.176f, 0.210f, 0.98f), new Color(0.320f, 0.394f, 0.450f, 0.96f), 1, 4);
            Texture2D btnH = RoundTex(new Color(0.235f, 0.298f, 0.348f, 1f), new Color(0.184f, 0.238f, 0.282f, 1f), new Color(0.435f, 0.525f, 0.590f, 1f), 1, 4);
            Texture2D btnA = RoundTex(new Color(0.135f, 0.176f, 0.208f, 1f), new Color(0.105f, 0.140f, 0.168f, 1f), new Color(0.280f, 0.350f, 0.405f, 1f), 1, 4);
            Texture2D priN = RoundTex(new Color(0.365f, 0.665f, 0.855f, 1f), new Color(0.265f, 0.550f, 0.750f, 1f), new Color(0.560f, 0.805f, 0.940f, 1f), 1, 4);
            Texture2D priH = RoundTex(new Color(0.430f, 0.725f, 0.905f, 1f), new Color(0.315f, 0.615f, 0.815f, 1f), new Color(0.660f, 0.865f, 0.970f, 1f), 1, 4);
            Texture2D priA = RoundTex(new Color(0.255f, 0.495f, 0.660f, 1f), new Color(0.205f, 0.425f, 0.585f, 1f), new Color(0.460f, 0.680f, 0.810f, 1f), 1, 4);
            Texture2D outN = RoundTex(new Color(1f, 1f, 1f, 0.025f), new Color(1f, 1f, 1f, 0.010f), new Color(0.360f, 0.435f, 0.492f, 0.85f), 1, 4);
            Texture2D outH = RoundTex(new Color(0.365f, 0.665f, 0.855f, 1f), new Color(0.265f, 0.550f, 0.750f, 1f), new Color(0.560f, 0.805f, 0.940f, 1f), 1, 4);
            Texture2D dangerN = RoundTex(new Color(0.56f, 0.255f, 0.235f, 1f), new Color(0.48f, 0.208f, 0.192f, 1f), new Color(0.72f, 0.38f, 0.34f, 1f), 1, 4);
            Texture2D dangerH = RoundTex(new Color(0.67f, 0.29f, 0.27f, 1f), new Color(0.58f, 0.24f, 0.22f, 1f), new Color(0.82f, 0.46f, 0.41f, 1f), 1, 4);
            Texture2D keyN = RoundTex(new Color(0.176f, 0.228f, 0.272f, 1f), new Color(0.129f, 0.170f, 0.205f, 1f), new Color(0.380f, 0.455f, 0.512f, 0.95f), 1, 4);
            Texture2D keyH = RoundTex(new Color(0.245f, 0.310f, 0.360f, 1f), new Color(0.190f, 0.248f, 0.292f, 1f), new Color(0.500f, 0.640f, 0.730f, 1f), 1, 4);
            Texture2D keyCap = RoundTex(new Color(0.44f, 0.33f, 0.20f, 1f), new Color(0.36f, 0.265f, 0.165f, 1f), new Color(0.88f, 0.68f, 0.34f, 1f), 1, 4);

            m_btn = MakeButton(btnN, btnH, btnA, 14, textMain, TextAnchor.MiddleCenter, false);
            m_btnSmall = MakeButton(btnN, btnH, btnA, 12, textSoft, TextAnchor.MiddleCenter, false);
            m_btnAccent = MakeButton(priN, priH, priA, 14, Color.white, TextAnchor.MiddleCenter, true);
            m_btnAccentSmall = MakeButton(priN, priH, priA, 12, Color.white, TextAnchor.MiddleCenter, true);
            m_btnOutlineSmall = MakeButton(outN, outH, priA, 12, new Color(0.84f, 0.90f, 0.93f, 1f), TextAnchor.MiddleCenter, false);
            m_btnDanger = MakeButton(dangerN, dangerH, dangerN, 13, new Color(0.98f, 0.94f, 0.92f, 1f), TextAnchor.MiddleCenter, true);
            m_btnClose = MakeButton(null, outN, btnA, 20, textMain, TextAnchor.MiddleCenter, false);
            m_btnClose.padding = new RectOffset(0, 0, 0, 2);
            m_btnKey = MakeButton(keyN, keyH, priA, 12, textMain, TextAnchor.MiddleCenter, true);
            m_btnKeyCapture = MakeButton(keyCap, keyCap, keyCap, 12, new Color(1f, 0.94f, 0.82f, 1f), TextAnchor.MiddleCenter, true);

            m_chip = MakeButton(btnN, btnH, btnA, 12, textSoft, TextAnchor.MiddleLeft, false);
            m_chip.padding = new RectOffset(27, 10, 4, 4);
            m_chipActive = MakeButton(priA, priH, priA, 12, Color.white, TextAnchor.MiddleLeft, true);
            m_chipActive.padding = new RectOffset(27, 10, 4, 4);

            Texture2D navActiveTex = RoundTex(new Color(accent.r, accent.g, accent.b, 0.22f), new Color(accent.r, accent.g, accent.b, 0.14f), new Color(accent.r, accent.g, accent.b, 0.58f), 1, 4);
            Texture2D navHoverTex = RoundTex(new Color(1f, 1f, 1f, 0.065f), new Color(1f, 1f, 1f, 0.040f), new Color(1f, 1f, 1f, 0f), 0, 4);
            Texture2D navN = RoundTex(new Color(1f, 1f, 1f, 0f), new Color(1f, 1f, 1f, 0f), new Color(1f, 1f, 1f, 0f), 0, 4);
            m_nav = MakeButton(navN, navHoverTex, navHoverTex, 13, textSoft, TextAnchor.MiddleLeft, false);
            m_nav.padding = new RectOffset(42, 10, 4, 4);
            m_navActive = MakeButton(navActiveTex, navActiveTex, navActiveTex, 13, Color.white, TextAnchor.MiddleLeft, true);
            m_navActive.padding = new RectOffset(42, 10, 4, 4);

            m_searchField = new GUIStyle();
            m_searchField.normal.background = RoundTex(new Color(0.065f, 0.092f, 0.115f, 0.98f), new Color(0.060f, 0.085f, 0.106f, 0.98f), new Color(0.245f, 0.305f, 0.350f, 0.95f), 1, 4);
            m_searchField.focused.background = RoundTex(new Color(0.070f, 0.100f, 0.125f, 1f), new Color(0.064f, 0.092f, 0.115f, 1f), new Color(0.360f, 0.650f, 0.840f, 1f), 1, 4);
            m_searchField.hover.background = m_searchField.normal.background;
            m_searchField.border = new RectOffset(8, 8, 8, 8);
            m_searchField.normal.textColor = textMain;
            m_searchField.focused.textColor = textMain;
            m_searchField.font = m_font;
            m_searchField.fontSize = 13;
            m_searchField.alignment = TextAnchor.MiddleLeft;
            m_searchField.padding = new RectOffset(32, 10, 5, 5);
            m_searchField.clipping = TextClipping.Clip;

            m_toggleLabel = new GUIStyle();
            m_toggleLabel.font = m_font;
            m_toggleLabel.fontSize = 13;
            m_toggleLabel.alignment = TextAnchor.MiddleLeft;
            m_toggleLabel.wordWrap = false;
            m_toggleLabel.normal.textColor = textMain;
            m_toggleLabel.hover.textColor = Color.white;
            m_toggleLabel.padding = new RectOffset(0, 0, 0, 0);
            m_toggleLabel.clipping = TextClipping.Clip;

            m_slider = new GUIStyle();
            m_slider.normal.background = null;
            m_slider.hover.background = null;
            m_slider.active.background = null;
            m_slider.fixedHeight = 18f;
            m_slider.margin = new RectOffset(0, 0, 0, 0);

            Texture2D thumbN = RoundTex(new Color(0.70f, 0.885f, 0.975f, 1f), new Color(0.365f, 0.660f, 0.850f, 1f), new Color(0.82f, 0.930f, 0.985f, 1f), 1, 4);
            Texture2D thumbH = RoundTex(new Color(0.80f, 0.930f, 0.990f, 1f), new Color(0.440f, 0.725f, 0.900f, 1f), new Color(0.90f, 0.965f, 1f), 1, 4);
            m_thumb = new GUIStyle();
            m_thumb.normal.background = thumbN;
            m_thumb.hover.background = thumbH;
            m_thumb.active.background = thumbH;
            m_thumb.border = new RectOffset(6, 6, 6, 6);
            m_thumb.fixedWidth = 13f;
            m_thumb.fixedHeight = 18f;
            m_thumb.margin = new RectOffset(0, 0, 0, 0);

            // Typography
            m_lbl = BaseLabel(14, textMain);
            m_lblDim = BaseLabel(13, textSoft);
            m_lblSmall = BaseLabel(12, new Color(0.65f, 0.72f, 0.77f, 1f));
            m_lblTiny = BaseLabel(11, textMuted);
            m_hintWrap = BaseLabel(11, textMuted);
            m_hintWrap.wordWrap = true;
            m_noteWrap = BaseLabel(11, textMuted);
            m_noteWrap.wordWrap = true;
            m_noteSmall = BaseLabel(12, new Color(0.65f, 0.72f, 0.77f, 1f));
            m_noteSmall.wordWrap = true;
            m_center = BaseLabel(14, textMain);
            m_center.alignment = TextAnchor.MiddleCenter;
            m_centerTiny = BaseLabel(10, textMuted);
            m_centerTiny.alignment = TextAnchor.MiddleCenter;
            m_title = BaseLabel(23, new Color(0.94f, 0.965f, 0.98f, 1f));
            m_title.fontStyle = FontStyle.Bold;
            m_subtitle = BaseLabel(12, textSoft);
            m_section = BaseLabel(12, accentLight);
            m_section.fontStyle = FontStyle.Bold;
            m_status = BaseLabel(15, new Color(0.93f, 0.96f, 0.98f, 1f));
            m_status.fontStyle = FontStyle.Bold;
            m_rowName = BaseLabel(14, new Color(0.90f, 0.94f, 0.96f, 1f));
            m_rowSub = BaseLabel(11, textMuted);
            m_valueText = BaseLabel(12, new Color(0.72f, 0.885f, 0.965f, 1f));
            m_valueText.alignment = TextAnchor.MiddleCenter;
            m_keyLabel = BaseLabel(11, new Color(0.82f, 0.88f, 0.92f, 1f));
            m_keyLabel.alignment = TextAnchor.MiddleCenter;
            m_keyLabel.fontStyle = FontStyle.Bold;
            m_speed = BaseLabel(48, new Color(0.95f, 0.975f, 0.985f, 1f));
            m_speed.fontStyle = FontStyle.Bold;
            m_speed.alignment = TextAnchor.MiddleRight;
            m_gear = BaseLabel(25, accentLight);
            m_gear.fontStyle = FontStyle.Bold;
            m_gear.alignment = TextAnchor.MiddleCenter;
            m_toastStyle = BaseLabel(13, new Color(0.92f, 0.955f, 0.97f, 1f));
            m_toastStyle.alignment = TextAnchor.MiddleLeft;

            // Icons
            m_iconAll = MakeIcon(18, delegate(float x, float y)
            {
                float a = SdRoundBox(x, y, -4.1f, -4.1f, 2.9f, 2.9f, 1.0f);
                float b = SdRoundBox(x, y, 4.1f, -4.1f, 2.9f, 2.9f, 1.0f);
                float c = SdRoundBox(x, y, -4.1f, 4.1f, 2.9f, 2.9f, 1.0f);
                float d = SdRoundBox(x, y, 4.1f, 4.1f, 2.9f, 2.9f, 1.0f);
                return Mathf.Min(Mathf.Min(a, b), Mathf.Min(c, d));
            });
            m_iconCar = MakeIcon(18, delegate(float x, float y)
            {
                float body = SdRoundBox(x, y, 0f, 2.3f, 7.0f, 2.4f, 1.2f);
                float cabin = SdRoundBox(x, y, -0.2f, -1.6f, 4.1f, 2.6f, 1.6f);
                float wheels = Mathf.Min(SdCircle(x, y, -4.3f, 4.6f, 2.0f), SdCircle(x, y, 4.3f, 4.6f, 2.0f));
                float win = SdRoundBox(x, y, 0f, -1.55f, 2.9f, 1.25f, 0.7f);
                return Mathf.Max(Mathf.Min(Mathf.Min(body, cabin), wheels), -win);
            });
            m_iconVan = MakeIcon(18, delegate(float x, float y)
            {
                float body = SdRoundBox(x, y, 0f, 0.2f, 6.6f, 4.8f, 1.6f);
                float wheels = Mathf.Min(SdCircle(x, y, -4.0f, 5.2f, 1.9f), SdCircle(x, y, 4.4f, 5.2f, 1.9f));
                float win = SdRoundBox(x, y, 2.5f, -1.6f, 2.4f, 1.5f, 0.5f);
                return Mathf.Max(Mathf.Min(body, wheels), -win);
            });
            m_iconBus = MakeIcon(18, delegate(float x, float y)
            {
                float body = SdRoundBox(x, y, 0f, 0.4f, 7.1f, 4.9f, 1.5f);
                float w1 = SdRoundBox(x, y, -4.8f, -1.6f, 1.2f, 1.35f, 0.4f);
                float w2 = SdRoundBox(x, y, -1.6f, -1.6f, 1.2f, 1.35f, 0.4f);
                float w3 = SdRoundBox(x, y, 1.6f, -1.6f, 1.2f, 1.35f, 0.4f);
                float w4 = SdRoundBox(x, y, 4.8f, -1.6f, 1.2f, 1.35f, 0.4f);
                float wins = Mathf.Min(Mathf.Min(w1, w2), Mathf.Min(w3, w4));
                float wheels = Mathf.Min(SdCircle(x, y, -4.4f, 5.3f, 1.9f), SdCircle(x, y, 4.4f, 5.3f, 1.9f));
                return Mathf.Max(Mathf.Min(body, wheels), -wins);
            });
            m_iconTruck = MakeIcon(18, delegate(float x, float y)
            {
                float cargo = SdRoundBox(x, y, -2.4f, -0.3f, 4.6f, 4.0f, 1.0f);
                float cab = SdRoundBox(x, y, 4.3f, 1.1f, 2.6f, 2.6f, 0.9f);
                float wheels = Mathf.Min(SdCircle(x, y, -3.8f, 4.6f, 2.0f), SdCircle(x, y, 4.4f, 4.6f, 2.0f));
                float win = SdRoundBox(x, y, 4.5f, 0.25f, 1.2f, 1.05f, 0.3f);
                return Mathf.Max(Mathf.Min(Mathf.Min(cargo, cab), wheels), -win);
            });
            m_iconOther = MakeIcon(18, delegate(float x, float y)
            {
                float a = SdCircle(x, y, -5.2f, 0f, 1.8f);
                float b = SdCircle(x, y, 0f, 0f, 1.8f);
                float c = SdCircle(x, y, 5.2f, 0f, 1.8f);
                return Mathf.Min(Mathf.Min(a, b), c);
            });
            m_iconSearch = MakeIcon(18, delegate(float x, float y)
            {
                float ring = Mathf.Max(SdCircle(x, y, -1.2f, -1.2f, 5.2f), -SdCircle(x, y, -1.2f, -1.2f, 3.5f));
                float handle = SdSeg(x, y, 2.6f, 2.6f, 6.4f, 6.4f, 1.7f);
                return Mathf.Min(ring, handle);
            });
            m_iconGauge = MakeIcon(18, delegate(float x, float y)
            {
                float ring = Mathf.Max(SdCircle(x, y, 0f, 0.9f, 7.0f), -SdCircle(x, y, 0f, 0.9f, 5.6f));
                float needle = SdSeg(x, y, 0f, 0.9f, 3.4f, -3.5f, 1.5f);
                float hub = SdCircle(x, y, 0f, 0.9f, 1.7f);
                return Mathf.Min(Mathf.Min(ring, needle), hub);
            });
            m_iconTire = MakeIcon(18, delegate(float x, float y)
            {
                float ring = Mathf.Max(SdCircle(x, y, 0f, 0f, 7.0f), -SdCircle(x, y, 0f, 0f, 5.1f));
                float hub = SdCircle(x, y, 0f, 0f, 2.2f);
                float s1 = SdSeg(x, y, -6.0f, 0f, 6.0f, 0f, 1.5f);
                float s2 = SdSeg(x, y, 0f, -6.0f, 0f, 6.0f, 1.5f);
                return Mathf.Min(Mathf.Min(ring, hub), Mathf.Min(s1, s2));
            });
            m_iconCamera = MakeIcon(18, delegate(float x, float y)
            {
                float body = SdRoundBox(x, y, 0f, 1.0f, 6.5f, 4.2f, 1.2f);
                float bump = SdRoundBox(x, y, -1.8f, -4.0f, 2.2f, 1.3f, 0.5f);
                float lens = SdCircle(x, y, 0f, 1.0f, 2.4f);
                float pupil = SdCircle(x, y, 0f, 1.0f, 1.15f);
                return Mathf.Min(Mathf.Max(Mathf.Min(body, bump), -lens), pupil);
            });
            m_iconKey = MakeIcon(18, delegate(float x, float y)
            {
                float outer = SdRoundBox(x, y, 0f, 0f, 6.5f, 6.5f, 2.0f);
                float inner = SdRoundBox(x, y, 0f, 0f, 5.0f, 5.0f, 1.3f);
                float ring = Mathf.Max(outer, -inner);
                float cap = SdRoundBox(x, y, 0f, 0.5f, 2.4f, 0.8f, 0.4f);
                return Mathf.Min(ring, cap);
            });
            m_iconSliders = MakeIcon(18, delegate(float x, float y)
            {
                float l1 = SdSeg(x, y, -6f, -4.5f, 6f, -4.5f, 1.3f);
                float l2 = SdSeg(x, y, -6f, 0f, 6f, 0f, 1.3f);
                float l3 = SdSeg(x, y, -6f, 4.5f, 6f, 4.5f, 1.3f);
                float k1 = SdCircle(x, y, -2.5f, -4.5f, 2.0f);
                float k2 = SdCircle(x, y, 2.2f, 0f, 2.0f);
                float k3 = SdCircle(x, y, -1.2f, 4.5f, 2.0f);
                return Mathf.Min(Mathf.Min(l1, l2), Mathf.Min(l3, Mathf.Min(k1, Mathf.Min(k2, k3))));
            });
            m_iconCheck = MakeIcon(16, delegate(float x, float y)
            {
                float a = SdSeg(x, y, -4.2f, 0.3f, -1.0f, 3.5f, 2.0f);
                float b = SdSeg(x, y, -1.0f, 3.5f, 4.5f, -3.4f, 2.0f);
                return Mathf.Min(a, b);
            });
            EnsureMapInit();
        }

        private void DrawDot(float x, float y, float size, Color c)
        {
            Color old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(new Rect(x, y, size, size), m_texDot, ScaleMode.StretchToFill, true);
            GUI.color = old;
        }

        private GUIStyle BoxStyle(Texture2D bg, int border)
        {
            GUIStyle s = new GUIStyle();
            s.normal.background = bg;
            s.border = new RectOffset(border, border, border, border);
            s.padding = new RectOffset(0, 0, 0, 0);
            return s;
        }

        private GUIStyle MakeButton(Texture2D n, Texture2D h, Texture2D a, int fontSize, Color textColor, TextAnchor align, bool bold)
        {
            GUIStyle s = new GUIStyle();
            s.font = m_font;
            s.fontSize = fontSize;
            s.alignment = align;
            s.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            s.border = new RectOffset(8, 8, 8, 8);
            s.padding = new RectOffset(12, 12, 5, 5);
            s.normal.background = n;
            s.normal.textColor = textColor;
            s.hover.background = h;
            s.hover.textColor = textColor;
            s.active.background = a;
            s.active.textColor = textColor;
            s.focused.background = n;
            s.focused.textColor = textColor;
            s.clipping = TextClipping.Clip;
            return s;
        }

        private GUIStyle BaseLabel(int size, Color color)
        {
            GUIStyle s = new GUIStyle();
            s.font = m_font;
            s.fontSize = size;
            s.normal.textColor = color;
            s.alignment = TextAnchor.MiddleLeft;
            s.wordWrap = false;
            s.richText = false;
            s.padding = new RectOffset(0, 0, 0, 0);
            s.clipping = TextClipping.Clip;
            return s;
        }

        // ------------------------------------------------------------ procedural textures
        private static Texture2D Tex(Color c)
        {
            Texture2D t = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            t.hideFlags = HideFlags.HideAndDontSave;
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        private static Texture2D GradientTex(Color top, Color bottom)
        {
            Texture2D t = new Texture2D(1, 64, TextureFormat.RGBA32, false);
            t.hideFlags = HideFlags.HideAndDontSave;
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            for (int y = 0; y < 64; y++)
                t.SetPixel(0, y, Color.Lerp(bottom, top, y / 63f));
            t.Apply();
            return t;
        }

        private static float SdCircle(float x, float y, float cx, float cy, float r)
        {
            float dx = x - cx, dy = y - cy;
            return Mathf.Sqrt(dx * dx + dy * dy) - r;
        }

        private static float SdRoundBox(float x, float y, float cx, float cy, float hx, float hy, float r)
        {
            float px = x - cx, py = y - cy;
            r = Mathf.Min(r, Mathf.Min(hx, hy));
            float qx = Mathf.Abs(px) - (hx - r);
            float qy = Mathf.Abs(py) - (hy - r);
            float ox = Mathf.Max(qx, 0f), oy = Mathf.Max(qy, 0f);
            return Mathf.Min(Mathf.Max(qx, qy), 0f) + Mathf.Sqrt(ox * ox + oy * oy) - r;
        }

        private static float SdSeg(float x, float y, float ax, float ay, float bx, float by, float thickness)
        {
            float vx = bx - ax, vy = by - ay;
            float wx = x - ax, wy = y - ay;
            float len2 = vx * vx + vy * vy;
            float t = len2 > 0.00001f ? Mathf.Clamp01((wx * vx + wy * vy) / len2) : 0f;
            float px = wx - vx * t, py = wy - vy * t;
            return Mathf.Sqrt(px * px + py * py) - thickness * 0.5f;
        }

        /// <summary>Anti-aliased rounded 9-slice texture with optional 1px border and vertical gradient.</summary>
        private static Texture2D RoundTex(Color top, Color bottom, Color border, int borderWidth, int radius)
        {
            const int S = 32;
            Texture2D t = new Texture2D(S, S, TextureFormat.RGBA32, false);
            t.hideFlags = HideFlags.HideAndDontSave;
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            float half = S * 0.5f;
            float bw = Mathf.Max(0, borderWidth);
            float outerR = Mathf.Min(radius, S * 0.5f - 0.01f);
            float innerHalf = half - bw;
            float innerR = Mathf.Max(0.5f, radius - bw);
            for (int y = 0; y < S; y++)
            {
                float py = y + 0.5f - half;
                float gy = y / (S - 1f);
                Color fill = Color.Lerp(bottom, top, gy);
                for (int x = 0; x < S; x++)
                {
                    float px = x + 0.5f - half;
                    float sdO = SdRoundBox(px, py, 0f, 0f, half, half, outerR);
                    float covO = Mathf.Clamp01(0.5f - sdO);
                    float covI = 0f;
                    if (bw > 0f)
                    {
                        float sdI = SdRoundBox(px, py, 0f, 0f, innerHalf, innerHalf, innerR);
                        covI = Mathf.Clamp01(0.5f - sdI);
                    }
                    else
                    {
                        covI = covO;
                    }
                    float covB = Mathf.Max(0f, covO - covI);
                    float fa = fill.a * covI;
                    float ba = border.a * covB;
                    float outA = fa + ba;
                    if (outA <= 0.0001f)
                    {
                        t.SetPixel(x, y, new Color(0f, 0f, 0f, 0f));
                        continue;
                    }
                    float r = (fill.r * fa + border.r * ba) / outA;
                    float g = (fill.g * fa + border.g * ba) / outA;
                    float b = (fill.b * fa + border.b * ba) / outA;
                    t.SetPixel(x, y, new Color(Mathf.Clamp01(r), Mathf.Clamp01(g), Mathf.Clamp01(b), Mathf.Clamp01(outA)));
                }
            }
            t.Apply();
            return t;
        }

        private static Texture2D ShadowTex(int size)
        {
            Texture2D t = new Texture2D(size, size, TextureFormat.RGBA32, false);
            t.hideFlags = HideFlags.HideAndDontSave;
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            float half = size * 0.5f;
            for (int y = 0; y < size; y++)
            {
                float py = y + 0.5f - half;
                for (int x = 0; x < size; x++)
                {
                    float px = x + 0.5f - half;
                    float sd = SdRoundBox(px, py, 0f, 0f, half - 14f, half - 14f, 9f);
                    float a = Mathf.Clamp01(1f - (sd + 4f) / 16f);
                    a = a * a * 0.50f;
                    t.SetPixel(x, y, new Color(0f, 0f, 0f, a));
                }
            }
            t.Apply();
            return t;
        }

        /// <summary>Rasterises a signed-distance glyph into a white alpha texture whose SDF space is x-right / y-down, matching screen-space icon layout.</summary>
        private static Texture2D MakeIcon(int size, Func<float, float, float> sdf)
        {
            Texture2D t = new Texture2D(size, size, TextureFormat.RGBA32, false);
            t.hideFlags = HideFlags.HideAndDontSave;
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            float half = size * 0.5f;
            for (int y = 0; y < size; y++)
            {
                float py = half - (y + 0.5f); // texture row 0 is the bottom pixel, so flip to keep +y pointing down
                for (int x = 0; x < size; x++)
                {
                    float px = x + 0.5f - half;
                    float d = sdf(px, py);
                    float a = Mathf.Clamp01(0.5f - d);
                    t.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
            }
            t.Apply();
            return t;
        }

        // ------------------------------------------------------------ main draw
        public void Draw(ModSettings s, HudData hud)
        {
            try
            {
                EnsureInit();
                float scale = Mathf.Clamp(Screen.height / 900f, 0.62f, 1.75f);
                m_scale = scale;
                m_vw = Screen.width / scale;
                m_vh = Screen.height / scale;
                Matrix4x4 old = GUI.matrix;
                GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
                try
                {
                    if (MapOpen) DrawMapPanel(s);
                    else if (GarageOpen) DrawGarage(s);
                    else if (SettingsOpen) DrawSettings(s);
                    else if (hud != null && hud.Driving) DrawHud(s, hud);
                    else if (hud != null && hud.Placing) DrawPlacementHint(s, hud);
                    else DrawIdleHint(s);
                    DrawToast(); // drawn last so notifications stay readable above any open panel
                }
                finally
                {
                    GUI.matrix = old;
                }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("ModUi.Draw", e);
            }
        }

        private void DrawToast()
        {
            if (string.IsNullOrEmpty(m_toast) || Time.unscaledTime > m_toastUntil) return;
            float alpha = Mathf.Clamp01((m_toastUntil - Time.unscaledTime) / 0.20f);
            float w = Mathf.Min(m_vw - 40f, Mathf.Max(150f, m_toastStyle.CalcSize(new GUIContent(m_toast)).x + 54f));
            Rect r = new Rect((m_vw - w) * 0.5f, 24f, w, 36f);
            Color old = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.Box(new Rect(r.x - 8f, r.y - 6f, w + 16f, r.height + 14f), GUIContent.none, m_boxShadow);
            GUI.Box(r, GUIContent.none, m_boxWindow);
            DrawDot(r.x + 14f, r.y + 14f, 8f, new Color(0.366f, 0.722f, 0.930f, alpha));
            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.Label(new Rect(r.x + 30f, r.y, w - 40f, r.height), m_toast, m_toastStyle);
            GUI.color = old;
        }

        private void DrawKeycap(Rect r, string label)
        {
            GUI.Box(r, GUIContent.none, m_boxKeyChip);
            GUI.Label(r, label, m_keyLabel);
        }

        private void DrawIdleHint(ModSettings s)
        {
            string k1 = GameKeys.Display(GameKeys.Get(s, GameAction.Garage));
            string k2 = GameKeys.Display(GameKeys.Get(s, GameAction.Settings));
            string k3 = GameKeys.Display(GameKeys.Get(s, GameAction.Map));
            string t1 = I18n.T("召唤座驾", "Vehicle Garage");
            string t2 = I18n.T("驾驶设置", "Driving Settings");
            string t3 = I18n.T("城市地图", "City Map");
            float kw1 = Mathf.Max(30f, m_keyLabel.CalcSize(new GUIContent(k1)).x + 16f);
            float kw2 = Mathf.Max(30f, m_keyLabel.CalcSize(new GUIContent(k2)).x + 16f);
            float kw3 = Mathf.Max(30f, m_keyLabel.CalcSize(new GUIContent(k3)).x + 16f);
            float tw1 = m_lblSmall.CalcSize(new GUIContent(t1)).x;
            float tw2 = m_lblSmall.CalcSize(new GUIContent(t2)).x;
            float tw3 = m_lblSmall.CalcSize(new GUIContent(t3)).x;
            float w = 14f + kw1 + 8f + tw1 + 16f + 1f + 16f + kw2 + 8f + tw2 + 16f + 1f + 16f + kw3 + 8f + tw3 + 14f;
            Rect r = new Rect(Mathf.Max(10f, (m_vw - w) * 0.5f), m_vh - 50f, w, 34f);
            GUI.Box(new Rect(r.x - 8f, r.y - 6f, w + 16f, r.height + 14f), GUIContent.none, m_boxShadow);
            GUI.Box(r, GUIContent.none, m_boxWindow);
            float x = r.x + 14f;
            DrawKeycap(new Rect(x, r.y + 6f, kw1, 22f), k1);
            x += kw1 + 8f;
            GUI.Label(new Rect(x, r.y, tw1, r.height), t1, m_lblSmall);
            x += tw1 + 16f;
            GUI.DrawTexture(new Rect(x, r.y + 8f, 1f, r.height - 16f), m_texHairline);
            x += 1f + 16f;
            DrawKeycap(new Rect(x, r.y + 6f, kw2, 22f), k2);
            x += kw2 + 8f;
            GUI.Label(new Rect(x, r.y, tw2, r.height), t2, m_lblSmall);
            x += tw2 + 16f;
            GUI.DrawTexture(new Rect(x, r.y + 8f, 1f, r.height - 16f), m_texHairline);
            x += 1f + 16f;
            DrawKeycap(new Rect(x, r.y + 6f, kw3, 22f), k3);
            x += kw3 + 8f;
            GUI.Label(new Rect(x, r.y, tw3, r.height), t3, m_lblSmall);
        }

        // ------------------------------------------------------------ Spawn placement overlay
        private void DrawPlacementHint(ModSettings s, HudData h)
        {
            string title = I18n.T("选点召唤 · 左键确认 · Esc / 右键取消 · Q / E 旋转车头",
                                  "Place vehicle · LMB confirm · Esc / RMB cancel · Q / E rotate");
            string status;
            Color statusCol = new Color(0.55f, 0.82f, 0.94f);
            if (!h.PlaceHasSpot)
            {
                status = I18n.T("把鼠标移到道路或地面上选择位置", "Move the mouse onto a road or the ground");
                statusCol = new Color(0.80f, 0.85f, 0.88f);
            }
            else if (!h.PlaceValid)
            {
                if (h.PlaceReason == 1) status = I18n.T("此处无法召唤：水面", "Cannot spawn here: water");
                else if (h.PlaceReason == 2) status = I18n.T("此处无法召唤：建筑物", "Cannot spawn here: building");
                else status = I18n.T("此处无法召唤", "Cannot spawn here");
                statusCol = new Color(0.93f, 0.52f, 0.45f);
            }
            else if (h.PlaceOnRoad)
            {
                status = I18n.T("道路 · 自动吸附车道中心", "Road · snapping to lane centre");
                statusCol = new Color(0.55f, 0.82f, 0.94f);
            }
            else
            {
                status = I18n.T("地面", "Ground");
                statusCol = new Color(0.84f, 0.89f, 0.92f);
            }
            string yaw = string.Format(I18n.T("车头 {0:+0;-0;0}°", "Heading {0:+0;-0;0}°"), h.PlaceYawOffset);

            float w = Mathf.Min(m_vw - 40f, 700f);
            float ph = 70f;
            float rx = (m_vw - w) * 0.5f, ry = m_vh - 146f;
            GUI.Box(new Rect(rx - 10f, ry - 8f, w + 20f, ph + 22f), GUIContent.none, m_boxShadow);
            GUI.Box(new Rect(rx, ry, w, ph), GUIContent.none, m_boxWindow);
            GUI.Label(new Rect(rx + 22f, ry + 8f, w - 44f, 20f), title, m_lblSmall);

            Color oldCol = GUI.color;
            DrawDot(rx + 22f, ry + 41f, 8f, statusCol);
            GUI.color = oldCol;
            Color oldContent = GUI.contentColor;
            GUI.contentColor = statusCol;
            GUI.Label(new Rect(rx + 38f, ry + 30f, w - 190f, 30f), status, m_status);
            GUI.contentColor = oldContent;

            Rect yr = new Rect(rx + w - 138f, ry + 33f, 116f, 24f);
            GUI.Box(yr, GUIContent.none, m_boxChip);
            GUI.Label(yr, yaw, m_keyLabel);
        }

        // ------------------------------------------------------------ HUD
        private void DrawHud(ModSettings s, HudData h)
        {
            if (s.HideHud) return;
            DrawNavigation(s, h);
            float pw = 342f, ph = 146f;
            float px = m_vw - pw - 22f, py = m_vh - ph - 22f;
            GUI.Box(new Rect(px - 10f, py - 8f, pw + 20f, ph + 22f), GUIContent.none, m_boxShadow);
            GUI.Box(new Rect(px, py, pw, ph), GUIContent.none, m_boxWindow);

            float speedVal = Mathf.Abs(h.SpeedKmh);
            GUI.Label(new Rect(px + 14f, py + 4f, 150f, 66f), Mathf.RoundToInt(speedVal).ToString(), m_speed);
            GUI.Label(new Rect(px + 170f, py + 47f, 56f, 20f), "km/h", m_lblDim);

            // Gear tile
            Rect gr = new Rect(px + pw - 86f, py + 16f, 66f, 62f);
            GUI.Box(gr, GUIContent.none, m_boxDeep);
            GUI.Label(new Rect(gr.x, gr.y + 3f, gr.width, 36f), h.GearText ?? "D1", m_gear);
            GUI.Label(new Rect(gr.x, gr.y + 39f, gr.width, 17f), I18n.T("当前挡位", "GEAR"), m_centerTiny);

            // RPM track
            float rx = px + 24f, ry = py + 84f, rw = pw - 48f;
            GUI.Box(new Rect(rx, ry, rw, 10f), GUIContent.none, m_boxTrack);
            float rpmMax = Mathf.Max(1f, h.RedlineRpm);
            float rt = Mathf.Clamp01((h.Rpm - h.IdleRpm * 0.5f) / Mathf.Max(1f, rpmMax - h.IdleRpm * 0.5f));
            int segs = 30;
            float gap = 2f;
            float sw = (rw - 12f - gap * (segs - 1)) / segs;
            Color old = GUI.color;
            for (int i = 0; i < segs; i++)
            {
                float segT = (i + 1f) / segs;
                if (segT <= rt + 0.0001f)
                {
                    GUI.color = segT > 0.90f ? new Color(0.88f, 0.44f, 0.38f, 1f)
                        : (segT > 0.74f ? new Color(0.90f, 0.68f, 0.31f, 1f) : new Color(0.56f, 0.83f, 0.95f, 1f));
                    GUI.DrawTexture(new Rect(rx + 6f + i * (sw + gap), ry + 3f, sw, 4f), m_texWhite);
                }
            }
            GUI.color = old;
            GUI.Label(new Rect(rx, ry + 11f, 80f, 15f), "RPM", m_lblTiny);
            string rpmTxt = Mathf.RoundToInt(h.Rpm) + " rpm";
            float rpmW = m_lblTiny.CalcSize(new GUIContent(rpmTxt)).x;
            GUI.Label(new Rect(rx + rw - rpmW, ry + 11f, rpmW + 2f, 15f), rpmTxt, m_lblTiny);

            // Status chips
            float cx = px + 20f, cy = py + ph - 30f, ch = 22f;
            string viewTxt = string.IsNullOrEmpty(h.ViewName) ? I18n.T("视角", "View") : h.ViewName;
            float cw = m_lblSmall.CalcSize(new GUIContent(viewTxt)).x + 18f;
            GUI.Box(new Rect(cx, cy, cw, ch), GUIContent.none, m_boxChip);
            GUI.Label(new Rect(cx + 9f, cy, cw - 12f, ch), viewTxt, m_lblSmall);
            cx += cw + 6f;

            string colText = h.CollisionEnabled ? I18n.T("碰撞 开", "Collision ON") : I18n.T("碰撞 关", "Collision OFF");
            float colW = m_lblSmall.CalcSize(new GUIContent(colText)).x + 27f;
            if (cx + colW <= px + pw - 18f)
            {
                GUI.Box(new Rect(cx, cy, colW, ch), GUIContent.none, m_boxChip);
                old = GUI.color;
                GUI.color = h.CollisionEnabled ? new Color(0.50f, 0.78f, 0.62f, 1f) : new Color(0.44f, 0.50f, 0.55f, 1f);
                GUI.DrawTexture(new Rect(cx + 9f, cy + 8f, 6f, 6f), m_texDot, ScaleMode.StretchToFill, true);
                GUI.color = old;
                GUI.Label(new Rect(cx + 19f, cy, colW - 22f, ch), colText, m_lblSmall);
                cx += colW + 6f;
            }
            if (h.Handbrake || !h.OnRoad)
            {
                string tag = h.Handbrake ? I18n.T("手刹", "HANDBRAKE") : I18n.T("越野", "Off-road");
                float tagW = m_lblSmall.CalcSize(new GUIContent(tag)).x + 27f;
                if (cx + tagW <= px + pw - 18f)
                {
                    GUI.Box(new Rect(cx, cy, tagW, ch), GUIContent.none, m_boxChip);
                    old = GUI.color;
                    GUI.color = new Color(0.90f, 0.68f, 0.31f, 1f);
                    GUI.DrawTexture(new Rect(cx + 9f, cy + 8f, 6f, 6f), m_texDot, ScaleMode.StretchToFill, true);
                    GUI.color = old;
                    Color o2 = GUI.contentColor;
                    GUI.contentColor = new Color(0.95f, 0.78f, 0.48f, 1f);
                    GUI.Label(new Rect(cx + 19f, cy, tagW - 22f, ch), tag, m_lblSmall);
                    GUI.contentColor = o2;
                }
            }

            // Bottom control hints
            string kDrive = string.Format("{0}/{1}/{2}/{3}",
                GameKeys.Display(GameKeys.Get(s, GameAction.Throttle)),
                GameKeys.Display(GameKeys.Get(s, GameAction.SteerLeft)),
                GameKeys.Display(GameKeys.Get(s, GameAction.Brake)),
                GameKeys.Display(GameKeys.Get(s, GameAction.SteerRight)));
            string hints = h.UsingGamepad
                ? I18n.T("左摇杆 转向 · RT 油门 · LT 刹车 · A 手刹 · B 视角 · Y 下车",
                         "LS Steer · RT Throttle · LT Brake · A Handbrake · B View · Y Exit")
                : string.Format(I18n.T("{0} 驾驶 · {1} 手刹 · 右键环视 · {2} 视角 · {5} 退出 · {6} 地图",
                                       "{0} Drive · {1} Handbrake · RMB Look · {2} View · {5} Exit · {6} Map"),
                    kDrive,
                    GameKeys.Display(GameKeys.Get(s, GameAction.Handbrake)),
                    GameKeys.Display(GameKeys.Get(s, GameAction.CycleCamera)),
                    GameKeys.Display(GameKeys.Get(s, GameAction.ResetVehicle)),
                    GameKeys.Display(GameKeys.Get(s, GameAction.ToggleCollision)),
                    GameKeys.Display(GameKeys.Get(s, GameAction.ExitVehicle)),
                    GameKeys.Display(GameKeys.Get(s, GameAction.Map)));
            float rightLimit = px - 14f;
            float minLeft = 16f;
            if (s.MinimapEnabled && Nav != null)
                minLeft = 22f + Mathf.Round(196f * Mathf.Clamp(s.MinimapScale, 0.8f, 1.4f)) + 14f + 12f;
            float avail = Mathf.Max(200f, rightLimit - minLeft);
            float hintW = m_lblTiny.CalcSize(new GUIContent(hints)).x + 28f;
            float hw = Mathf.Min(avail, Mathf.Max(320f, hintW));
            Rect hr = new Rect(Mathf.Max(minLeft, rightLimit - hw - 8f), m_vh - 36f, hw, 26f);
            GUI.Box(hr, GUIContent.none, m_boxWindow);
            GUI.Label(new Rect(hr.x + 12f, hr.y, hw - 24f, hr.height), hints, m_lblTiny);
        }

        // ------------------------------------------------------------ Garage
        private int m_filteredCount;
        private void RefreshFiltered()
        {
            m_filteredCount = 0;
            if (m_entries == null) return;
            for (int i = 0; i < m_entries.Count; i++)
            {
                if (PassesFilter(m_entries[i])) m_filteredCount++;
            }
        }

        private bool PassesFilter(VehicleEntry e)
        {
            if (e == null || e.Info == null) return false;
            if (m_classFilter >= 0 && (int)e.Class != m_classFilter) return false;
            if (!string.IsNullOrEmpty(m_search))
            {
                string q = m_search.Trim();
                if (q.Length > 0)
                {
                    bool hit = (e.DisplayName != null && e.DisplayName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                        || (e.DisplayNameZh != null && e.DisplayNameZh.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (!hit) return false;
                }
            }
            return true;
        }

        private static Color ClassColor(VehicleClass c)
        {
            switch (c)
            {
                case VehicleClass.Car: return new Color(0.40f, 0.70f, 0.89f, 1f);
                case VehicleClass.Van: return new Color(0.47f, 0.75f, 0.62f, 1f);
                case VehicleClass.Bus: return new Color(0.88f, 0.67f, 0.34f, 1f);
                case VehicleClass.Truck: return new Color(0.80f, 0.52f, 0.42f, 1f);
                default: return new Color(0.61f, 0.67f, 0.72f, 1f);
            }
        }

        private Texture2D ClassIcon(VehicleClass c)
        {
            switch (c)
            {
                case VehicleClass.Car: return m_iconCar;
                case VehicleClass.Van: return m_iconVan;
                case VehicleClass.Bus: return m_iconBus;
                case VehicleClass.Truck: return m_iconTruck;
                default: return m_iconOther;
            }
        }

        private void DrawClassBadge(Rect r, Texture2D icon, Color col)
        {
            Color old = GUI.color;
            GUI.color = new Color(col.r, col.g, col.b, 0.14f);
            GUI.Box(r, GUIContent.none, m_boxBadge);
            GUI.color = col;
            float isz = Mathf.Min(19f, r.width - 6f);
            GUI.DrawTexture(new Rect(r.x + (r.width - isz) * 0.5f, r.y + (r.height - isz) * 0.5f, isz, isz), icon, ScaleMode.ScaleToFit, true);
            GUI.color = old;
        }

        private void DrawGarage(ModSettings s)
        {
            GUI.DrawTexture(new Rect(0, 0, m_vw, m_vh), m_texDim, ScaleMode.StretchToFill, true);
            float pw = Mathf.Min(1000f, m_vw - 48f);
            float ph = Mathf.Min(760f, m_vh - 40f);
            float px = (m_vw - pw) * 0.5f, py = (m_vh - ph) * 0.5f;
            GUI.Box(new Rect(px - 10f, py - 8f, pw + 20f, ph + 22f), GUIContent.none, m_boxShadow);
            GUI.Box(new Rect(px, py, pw, ph), GUIContent.none, m_boxWindow);

            GUI.Label(new Rect(px + 28f, py + 12f, 460f, 34f), I18n.T("座驾车库", "Vehicle Garage"), m_title);
            GUI.Label(new Rect(px + 30f, py + 46f, pw - 120f, 20f),
                I18n.T("召唤专属座驾 · 不影响原版交通与城市模拟", "Summon a personal vehicle · vanilla traffic and simulation stay untouched"),
                m_subtitle);
            if (GUI.Button(new Rect(px + pw - 58f, py + 18f, 32f, 32f), "×", m_btnClose)) { CloseGarage(); return; }
            GUI.DrawTexture(new Rect(px + 28f, py + 76f, pw - 56f, 1f), m_texHairline);

            float ty = py + 88f;
            // Search
            GUI.SetNextControlName("CH_Search");
            string newSearch = GUI.TextField(new Rect(px + 28f, ty, 242f, 32f), m_search, 40, m_searchField);
            if (newSearch != m_search)
            {
                m_search = newSearch;
                RefreshFiltered();
            }
            SearchFocused = GUI.GetNameOfFocusedControl() == "CH_Search";
            Color oldColor = GUI.color;
            GUI.color = new Color(0.56f, 0.64f, 0.70f, 1f);
            GUI.DrawTexture(new Rect(px + 39f, ty + 8f, 16f, 16f), m_iconSearch, ScaleMode.ScaleToFit, true);
            GUI.color = oldColor;
            if (m_search.Length == 0 && !SearchFocused)
                GUI.Label(new Rect(px + 61f, ty, 200f, 32f), I18n.T("搜索车型…", "Search vehicles…"), m_lblTiny);

            // Class filter chips with icons
            string[] names = {
                I18n.T("全部", "All"), I18n.T("轿车", "Car"), I18n.T("厢式", "Van"),
                I18n.T("公交", "Bus"), I18n.T("货车", "Truck"), I18n.T("其他", "Other")
            };
            int[] classes = { -1, 0, 1, 2, 3, 4 };
            Texture2D[] icons = { m_iconAll, m_iconCar, m_iconVan, m_iconBus, m_iconTruck, m_iconOther };
            float fx = px + 286f;
            for (int i = 0; i < 6; i++)
            {
                int cls = classes[i];
                bool active = m_classFilter == cls;
                float fw = Mathf.Max(58f, m_lblSmall.CalcSize(new GUIContent(names[i])).x + 40f);
                if (GUI.Button(new Rect(fx, ty, fw, 32f), names[i], active ? m_chipActive : m_chip))
                {
                    m_classFilter = cls;
                    RefreshFiltered();
                    m_garageScroll = Vector2.zero;
                }
                Color ic = active ? new Color(0.82f, 0.93f, 0.99f, 1f)
                    : (cls >= 0 ? ClassColor((VehicleClass)cls) : new Color(0.62f, 0.70f, 0.76f, 1f));
                oldColor = GUI.color;
                GUI.color = ic;
                GUI.DrawTexture(new Rect(fx + 9f, ty + 8f, 16f, 16f), icons[i], ScaleMode.ScaleToFit, true);
                GUI.color = oldColor;
                fx += fw + 5f;
            }
            if (GUI.Button(new Rect(px + pw - 28f - 86f, ty, 86f, 32f), I18n.T("重新扫描", "Rescan"), m_btnOutlineSmall))
            {
                RefreshCatalog();
                RefreshFiltered();
                SetToast(I18n.T("已重新扫描道路载具", "Vehicle catalog rescanned"), 1.6f);
            }

            string countText = m_entries == null
                ? I18n.T("正在扫描…", "Scanning…")
                : string.Format(I18n.T("共 {0} 辆可用道路载具 · 显示 {1} 辆", "{0} road vehicles available · {1} shown"), m_entries.Count, m_filteredCount);
            GUI.Label(new Rect(px + 30f, py + 129f, 360f, 18f), countText, m_lblSmall);
            string help = I18n.T("左键确认 · Esc / 右键取消 · Q / E 转车头 · 道路自动吸附", "LMB confirm · Esc/RMB cancel · Q/E rotate · roads snap to lanes");
            float helpW = m_lblTiny.CalcSize(new GUIContent(help)).x;
            GUI.Label(new Rect(px + pw - 28f - helpW, py + 129f, helpW + 2f, 18f), help, m_lblTiny);

            // List
            float listX = px + 28f, listY = py + 152f, listW = pw - 56f;
            float listH = ph - 152f - 60f;
            GUI.Box(new Rect(listX, listY, listW, listH), GUIContent.none, m_boxDeep);
            if (m_entries == null || m_entries.Count == 0)
            {
                GUI.Label(new Rect(listX, listY + listH * 0.5f - 12f, listW, 24f),
                    I18n.T("没有找到可召唤的道路载具（需先载入一个城市）", "No road vehicles found (load a city first)"), m_center);
            }
            else
            {
                Rect view = new Rect(listX + 8f, listY + 8f, listW - 16f, listH - 16f);
                float rowW = view.width - 18f;
                float rowH = 50f, rowGap = 2f;
                float contentH = Mathf.Max(view.height, m_filteredCount * (rowH + rowGap) + 6f);
                m_garageScroll = GUI.BeginScrollView(view, m_garageScroll,
                    new Rect(0f, 0f, rowW, contentH), false, true);

                float y = 2f;
                for (int i = 0; i < m_entries.Count; i++)
                {
                    VehicleEntry e = m_entries[i];
                    if (!PassesFilter(e)) continue;
                    bool last = e.Index == s.LastVehicle;
                    Rect rr = new Rect(0f, y, rowW, rowH);
                    bool hover = rr.Contains(Event.current.mousePosition);
                    if (last) GUI.Box(rr, GUIContent.none, m_boxRowSel);
                    else if (hover) GUI.Box(rr, GUIContent.none, m_boxRowHover);

                    Color clsCol = ClassColor(e.Class);
                    DrawClassBadge(new Rect(rr.x + 12f, rr.y + 9f, 32f, 32f), ClassIcon(e.Class), clsCol);

                    float btnW = 104f, btnH = 30f;
                    Rect br = new Rect(rr.x + rr.width - btnW - 12f, rr.y + 10f, btnW, btnH);
                    float textW = Mathf.Max(120f, br.x - (rr.x + 56f) - 92f);
                    GUI.Label(new Rect(rr.x + 56f, rr.y + 5f, textW, 22f), e.LocalName ?? "?", m_rowName);
                    GUI.Label(new Rect(rr.x + 57f, rr.y + 26f, textW, 17f), VehicleCatalog.ClassName(e.Class), m_rowSub);

                    if (last)
                    {
                        Rect cr = new Rect(br.x - 70f, rr.y + 14f, 62f, 22f);
                        GUI.Box(cr, GUIContent.none, m_boxChipAccent);
                        GUI.Label(cr, I18n.T("上次驾驶", "Last used"), m_keyLabel);
                    }

                    if (GUI.Button(br, I18n.T("选择位置", "Place"), m_btnOutlineSmall))
                    {
                        VehicleEntry chosen = e;
                        GUI.EndScrollView();
                        bool ok = false;
                        try { ok = OnSpawn != null && OnSpawn(chosen); }
                        catch (Exception ex) { CHLog.Error("Spawn callback failed", ex); }
                        if (ok) return;
                        m_garageScroll = new Vector2(m_garageScroll.x, Mathf.Max(0f, y - 80f));
                        return;
                    }
                    if (!last && !hover)
                        GUI.DrawTexture(new Rect(rr.x + 56f, rr.y + rowH - 1f, rr.width - 68f, 1f), m_texHairline);
                    y += rowH + rowGap;
                }
                GUI.EndScrollView();
            }

            // Footer
            float fy = py + ph - 44f;
            GUI.DrawTexture(new Rect(px + 28f, fy - 6f, pw - 56f, 1f), m_texHairline);
            string gKey = GameKeys.Display(GameKeys.Get(s, GameAction.Garage));
            GUI.Label(new Rect(px + 30f, fy, pw - 220f, 30f),
                I18n.T("提示：" + gKey + " / Esc 关闭车库", gKey + " or Esc closes the garage"), m_lblTiny);
            if (GUI.Button(new Rect(px + pw - 28f - 118f, fy - 1f, 118f, 32f), I18n.T("关闭 (" + gKey + ")", "Close (" + gKey + ")"), m_btn))
            {
                CloseGarage();
            }
        }

        // ------------------------------------------------------------ Settings
        private void DrawSettings(ModSettings s)
        {
            GUI.DrawTexture(new Rect(0, 0, m_vw, m_vh), m_texDim, ScaleMode.StretchToFill, true);
            float pw = Mathf.Min(1020f, m_vw - 48f);
            float ph = Mathf.Min(760f, m_vh - 40f);
            float px = (m_vw - pw) * 0.5f, py = (m_vh - ph) * 0.5f;
            GUI.Box(new Rect(px - 10f, py - 8f, pw + 20f, ph + 22f), GUIContent.none, m_boxShadow);
            GUI.Box(new Rect(px, py, pw, ph), GUIContent.none, m_boxWindow);

            GUI.Label(new Rect(px + 28f, py + 12f, 560f, 34f), I18n.T("城市地平线 · 驾驶设置", "City Horizon · Driving Settings"), m_title);
            GUI.Label(new Rect(px + 30f, py + 46f, 620f, 20f),
                I18n.T("调校你的专属座驾 · 所有改动实时生效并自动保存", "Tune your ride · changes apply live and save automatically"), m_subtitle);
            if (GUI.Button(new Rect(px + pw - 58f, py + 18f, 32f, 32f), "×", m_btnClose)) { CloseSettings(); SaveAndNotify(s); return; }
            GUI.DrawTexture(new Rect(px + 28f, py + 76f, pw - 56f, 1f), m_texHairline);

            // Left navigation + right content card
            float sideX = px + 16f, sideY = py + 88f, sideW = 190f, sideH = ph - 88f - 58f;
            float cardX = px + 218f, cardY = sideY, cardW = pw - 218f - 16f, cardH = sideH;
            GUI.Box(new Rect(sideX, sideY, sideW, sideH), GUIContent.none, m_boxDeep);
            GUI.Box(new Rect(cardX, cardY, cardW, cardH), GUIContent.none, m_boxDeep);

            string[] tabs = { I18n.T("驾驶手感", "Driving"), I18n.T("物理与抓地", "Physics"), I18n.T("视角相机", "Camera"), I18n.T("键位", "Keys"), I18n.T("通用与碰撞", "General"), I18n.T("导航与地图", "Navigation & Map") };
            Texture2D[] navIcons = { m_iconGauge, m_iconTire, m_iconCamera, m_iconKey, m_iconSliders, m_iconMap };
            float navY = sideY + 10f;
            for (int i = 0; i < tabs.Length; i++)
            {
                bool active = m_tabIndex == i;
                Rect nr = new Rect(sideX + 8f, navY + i * 48f, sideW - 16f, 44f);
                if (GUI.Button(nr, tabs[i], active ? m_navActive : m_nav))
                {
                    if (m_tabIndex != i)
                    {
                        m_tabIndex = i;
                        m_settingsScroll = Vector2.zero;
                        m_settingsContentH = 0f;
                        m_captureAction = -1;
                        m_captureMsg = "";
                        m_resetConfirmUntil = 0f;
                        m_keyResetConfirmUntil = 0f;
                    }
                }
                Color oldC = GUI.color;
                GUI.color = active ? new Color(0.74f, 0.90f, 0.98f, 1f) : new Color(0.56f, 0.65f, 0.71f, 1f);
                GUI.DrawTexture(new Rect(nr.x + 13f, nr.y + 13f, 18f, 18f), navIcons[i], ScaleMode.ScaleToFit, true);
                if (active)
                {
                    GUI.color = new Color(0.45f, 0.74f, 0.92f, 1f);
                    GUI.DrawTexture(new Rect(nr.x + 1f, nr.y + 11f, 3f, 22f), m_texWhite);
                }
                GUI.color = oldC;
            }
            string ver = "CITY HORIZON  " + CityHorizonMod.Version;
            GUI.Label(new Rect(sideX, sideY + sideH - 28f, sideW, 18f), ver, m_centerTiny);

            // While waiting for a new key, intercept the key press BEFORE any control can react to it.
            if (m_captureAction >= 0) HandleCaptureEvent(s);

            float areaX = cardX + 14f, areaY = cardY + 12f, areaW = cardW - 28f;
            float areaH = cardH - 24f;

            // Content height is measured at the end of the previous tab draw (see below) so the
            // scroll range ends exactly at the last control instead of a guessed constant.
            float contentH = Mathf.Max(areaH, m_settingsContentH);
            m_settingsScroll.y = Mathf.Clamp(m_settingsScroll.y, 0f, Mathf.Max(0f, contentH - areaH));

            Rect settingsRect = new Rect(areaX, areaY, areaW, areaH);
            m_settingsScroll = GUI.BeginScrollView(settingsRect, m_settingsScroll,
                new Rect(0f, 0f, areaW - 18f, contentH), false, true);
            float y = 10f;
            float rowW = areaW - 24f;
            m_contentW = rowW;

            if (m_tabIndex == 0)
            {
                y = Section(y, I18n.T("转向", "Steering"));
                Slider(rowW, ref y, I18n.T("转向灵敏度", "Steering sensitivity"), I18n.T("整体转向响应倍率", "Overall steering response multiplier"), ref s.SteeringSensitivity, 0.3f, 2.5f, "0.00", "x", s);
                Slider(rowW, ref y, I18n.T("最大转向角", "Max steering angle"), I18n.T("低速时的前轮最大转角", "Front wheel angle at low speed"), ref s.SteeringMaxAngle, 20f, 50f, "0", "°", s);
                Slider(rowW, ref y, I18n.T("高速转向衰减", "High-speed steer falloff"), I18n.T("高速时限制打方向幅度，越大越稳", "Limits steering lock at speed"), ref s.SteeringSpeedFactor, 0f, 2.5f, "0.00", "", s);
                Slider(rowW, ref y, I18n.T("键盘打方向时间", "Keyboard steer-in time"), I18n.T("键盘/方向键打满方向所需秒数", "Seconds to full lock on keyboard"), ref s.KeyboardSteerTime, 0.03f, 0.6f, "0.00", "s", s);
                Slider(rowW, ref y, I18n.T("键盘回正时间", "Keyboard return time"), I18n.T("松开方向键后回正所需秒数", "Seconds to re-center on keyboard"), ref s.KeyboardReturnTime, 0.03f, 0.8f, "0.00", "s", s);
                y = Section(y, I18n.T("油门与挡位", "Throttle & Gears"));
                Slider(rowW, ref y, I18n.T("加速缩放", "Acceleration scale"), I18n.T("功率与推背感倍率", "Engine power multiplier"), ref s.AccelerationScale, 0.3f, 3f, "0.00", "x", s);
                Slider(rowW, ref y, I18n.T("极速缩放", "Top speed scale"), I18n.T("各类车型最高时速倍率", "Top speed multiplier"), ref s.SpeedScale, 0.4f, 4f, "0.00", "x", s);
                Slider(rowW, ref y, I18n.T("油门响应时间", "Throttle response"), I18n.T("0 = 零延迟，越大越柔和", "0 = instant, higher = softer"), ref s.ThrottleResponse, 0f, 0.4f, "0.00", "s", s);
                Slider(rowW, ref y, I18n.T("刹车响应时间", "Brake response"), I18n.T("0 = 零延迟，越大越柔和", "0 = instant, higher = softer"), ref s.BrakeResponse, 0f, 0.4f, "0.00", "s", s);
                y = Section(y, I18n.T("手柄", "Gamepad"));
                Slider(rowW, ref y, I18n.T("摇杆死区", "Stick deadzone"), I18n.T("低于该阈值视为回中", "Ignore stick input below this"), ref s.GamepadDeadzone, 0f, 0.4f, "0.00", "", s);
                Slider(rowW, ref y, I18n.T("摇杆曲线", "Stick curve"), I18n.T("越大越容易微操，1 为线性", "Higher = finer near center, 1 = linear"), ref s.GamepadCurve, 1f, 3f, "0.00", "", s);
            }
            else if (m_tabIndex == 1)
            {
                y = Section(y, I18n.T("抓地与稳定", "Grip & Stability"));
                Slider(rowW, ref y, I18n.T("轮胎抓地力", "Tire grip"), I18n.T("越高越抓地、越不飘，低则易滑", "Higher sticks more, lower slides"), ref s.Grip, 0.4f, 2.5f, "0.00", "x", s);
                Slider(rowW, ref y, I18n.T("车轮防抱死 ABS", "ABS strength"), I18n.T("0 关闭，1 完全防抱死", "0 off, 1 full anti-lock"), ref s.AbsStrength, 0f, 1f, "0.00", "", s);
                Slider(rowW, ref y, I18n.T("牵引力控制 TC", "Traction control"), I18n.T("抑制起步/出弯打滑", "Prevents wheelspin"), ref s.TcStrength, 0f, 1f, "0.00", "", s);
                Slider(rowW, ref y, I18n.T("车身稳定 ESC", "Stability control"), I18n.T("修正过度甩尾；0 可自由漂移", "Corrects slides; 0 allows drifting"), ref s.EscStrength, 0f, 1f, "0.00", "", s);
                y = Section(y, I18n.T("悬挂与空气动力", "Suspension & Aero"));
                Slider(rowW, ref y, I18n.T("悬挂刚度", "Suspension stiffness"), I18n.T("越高越硬朗、侧倾越小", "Firmer = less body roll"), ref s.SuspensionStiffness, 0.4f, 2.5f, "0.00", "x", s);
                Slider(rowW, ref y, I18n.T("悬挂阻尼", "Suspension damping"), I18n.T("抑制多余弹跳", "Controls bounce"), ref s.SuspensionDamping, 0.4f, 2.5f, "0.00", "x", s);
                Slider(rowW, ref y, I18n.T("下压力", "Downforce"), I18n.T("高速时增加贴地力", "Extra grip at speed"), ref s.Downforce, 0f, 2.5f, "0.00", "", s);
            }
            else if (m_tabIndex == 2)
            {
                y = Section(y, I18n.T("视角", "Views"));
                GUI.Label(new Rect(2f, y, 308f, 32f),
                    string.Format(I18n.T("默认视角（{0} 切换，直选见键位页）", "Default view ({0} cycles; direct keys: Keys tab)"),
                        GameKeys.Display(GameKeys.Get(s, GameAction.CycleCamera))),
                    m_lbl);
                for (int i = 0; i < DriveCamera.ViewCount; i++)
                {
                    int col = i % 4;
                    int row = i / 4;
                    float bw = Mathf.Floor((rowW - 316f - 12f) / 4f);
                    if (GUI.Button(new Rect(316f + col * (bw + 4f), y + row * 32f, bw, 28f), DriveCamera.ViewNameFor(i), s.DefaultView == i ? m_btnAccentSmall : m_btnSmall))
                    {
                        s.DefaultView = i;
                        s.Dirty = true;
                    }
                }
                y += 106f;
                y = Section(y, I18n.T("退出驾驶后的视角", "Camera after exiting"));
                GUI.Label(new Rect(0f, y, 300f, 32f), I18n.T("下车镜头", "On exit"), m_lbl);
                string[] exitNames = {
                    I18n.T("恢复原位", "Restore original"),
                    I18n.T("原地 · 地图镜头", "Stay · Map camera"),
                    I18n.T("原地 · 贴近驾驶", "Stay · Driving-like")
                };
                for (int i = 0; i < 3; i++)
                {
                    float ew = Mathf.Floor((rowW - 316f - 8f) / 3f);
                    if (GUI.Button(new Rect(316f + i * (ew + 4f), y, ew, 28f), exitNames[i], s.ExitViewMode == i ? m_btnAccentSmall : m_btnSmall))
                    {
                        s.ExitViewMode = i;
                        s.Dirty = true;
                    }
                }
                y += 32f;
                GUI.Label(new Rect(0f, y, rowW, 20f),
                    I18n.T("下车时镜头约 0.45 秒平滑过渡到所选视角；座驾会淡出消失。",
                           "The camera blends for ~0.45 s to the chosen view; the car fades out."),
                    m_lblTiny);
                y += 26f;
                Slider(rowW, ref y, I18n.T("座舱视场角 FOV", "Cockpit FOV"), I18n.T("座舱第一人称的纵向视野角度", "Vertical field of view in cockpit"), ref s.CockpitFov, 45f, 105f, "0", "°", s);
                Slider(rowW, ref y, I18n.T("外部视角 FOV", "Exterior FOV"), I18n.T("引擎盖/保险杠/追尾/车顶等外部视角的基础纵向视野", "Base vertical FOV for hood, bumper, chase, roof and other exterior views"), ref s.ExternalFov, 45f, 100f, "0", "°", s);
                Slider(rowW, ref y, I18n.T("追尾距离", "Chase distance"), I18n.T("追尾、航拍、侧拍、环绕的距离倍率", "Distance multiplier for chase, drone, side and orbit views"), ref s.ChaseDistance, 0.7f, 1.5f, "0.00", "x", s);
                Slider(rowW, ref y, I18n.T("追尾高度", "Chase height"), I18n.T("追尾类视角的机位高度倍率", "Height multiplier for chase-family views"), ref s.ChaseHeight, 0.7f, 1.5f, "0.00", "x", s);
                bool oldTurn = s.LookIntoTurn;
                bool newTurn = CheckBox(new Rect(0f, y + 2f, rowW, 28f), s.LookIntoTurn, I18n.T("入弯视线：转向时追尾镜头自动看向弯内", "Look into turn: chase cameras lean toward the corner"));
                if (newTurn != oldTurn) { s.LookIntoTurn = newTurn; s.Dirty = true; }
                y += 34f;
                Slider(rowW, ref y, I18n.T("速度感 FOV", "Speed FOV boost"), I18n.T("越快视野越广，增加速度感", "Wider FOV at high speed"), ref s.SpeedFov, 0f, 30f, "0.0", "°", s);
                Slider(rowW, ref y, I18n.T("镜头颠簸", "Camera shake"), I18n.T("路面与高速震动强度", "Road/speed vibration"), ref s.CameraShake, 0f, 2.5f, "0.00", "", s);
                Slider(rowW, ref y, I18n.T("加减速俯仰", "Accel pitch effect"), I18n.T("加速抬头/刹车点头幅度", "Nose lift/dive feel"), ref s.CameraPitchEffect, 0f, 2.5f, "0.00", "", s);
                Slider(rowW, ref y, I18n.T("过弯侧倾", "Cornering roll"), I18n.T("过弯时镜头额外倾斜", "Extra camera lean in turns"), ref s.CameraRollEffect, 0f, 2.5f, "0.00", "", s);
                y = Section(y, I18n.T("环视", "Look-around"));
                Slider(rowW, ref y, I18n.T("鼠标环视灵敏度", "Mouse look sensitivity"), I18n.T("按住右键环视时的灵敏度", "While holding RMB"), ref s.MouseSensitivity, 0.2f, 8f, "0.00", "", s);
                Slider(rowW, ref y, I18n.T("手柄环视灵敏度", "Gamepad look sensitivity"), I18n.T("右摇杆环视速度", "Right stick look speed"), ref s.GamepadLookSensitivity, 30f, 360f, "0", "°/s", s);
                Slider(rowW, ref y, I18n.T("方向键环视速度", "Arrow-key look speed"), I18n.T("按住方向键 ←→↑↓ 转视角的速度", "Look speed while holding the arrow keys"), ref s.ArrowLookSensitivity, 30f, 360f, "0", "°/s", s);
                Slider(rowW, ref y, I18n.T("回正时间", "Look recenter time"), I18n.T("松开环视后视线回正快慢", "Time to return to forward"), ref s.LookRecenterTime, 0.05f, 2f, "0.00", "s", s);
                y = Section(y, I18n.T("座舱位置与大小", "Seat & Cockpit"));
                Slider(rowW, ref y, I18n.T("座椅前后", "Seat fore/aft"), I18n.T("正值向后挪，看清仪表台", "Positive moves camera back"), ref s.SeatOffsetZ, -0.6f, 0.6f, "0.00", "m", s);
                Slider(rowW, ref y, I18n.T("座椅高度", "Seat height"), I18n.T("调整驾驶员视点高度", "Eye height offset"), ref s.SeatOffsetY, -0.35f, 0.35f, "0.00", "m", s);
                Slider(rowW, ref y, I18n.T("座椅左右", "Seat lateral"), I18n.T("左右微调视点", "Eye lateral offset"), ref s.SeatOffsetX, -0.5f, 0.5f, "0.00", "m", s);
                Slider(rowW, ref y, I18n.T("座舱缩放", "Cockpit scale"), I18n.T("整体放大/缩小程序化座舱", "Scale the procedural cockpit"), ref s.CockpitScale, 0.65f, 1.4f, "0.00", "x", s);
                bool oldHud = s.HideHud;
                bool newHud = CheckBox(new Rect(0f, y + 2f, rowW, 28f), s.HideHud, I18n.T("隐藏驾驶 HUD（只保留纯视角画面）", "Hide driving HUD (clean view)"));
                if (newHud != oldHud) { s.HideHud = newHud; s.Dirty = true; }
                y += 34f;
            }
            else if (m_tabIndex == 4)
            {
                y = Section(y, I18n.T("碰撞（只挡玩家车，不改变原版模拟）", "Collision (blocks only your car; vanilla sim untouched)"));
                bool col = CheckBox(new Rect(0f, y + 4f, rowW, 28f), s.CollisionEnabled, I18n.T("总开关：开启后建筑/车辆/行人会挡住座驾（默认开，游戏内 X 切换）", "Master switch: buildings/vehicles/pedestrians block your car (default ON, press X in game)"));
                if (col != s.CollisionEnabled) { s.CollisionEnabled = col; s.Dirty = true; }
                y += 36f;
                bool ped = CheckBox(new Rect(20f, y + 4f, rowW - 20f, 28f), s.CollidePedestrians, I18n.T("行人也会阻挡座驾（关闭后可从行人身上穿过）", "Pedestrians block the car too"));
                if (ped != s.CollidePedestrians) { s.CollidePedestrians = ped; s.Dirty = true; }
                y += 34f;
                string colNote = I18n.T("说明：碰撞只是几何阻挡，不会推动/损坏对方，也不会触发投诉、死亡或物流变化。座驾不会注册进原版交通。",
                        "Note: collision is purely geometric. It never pushes or damages others and never triggers complaints, deaths or logistics changes.");
                float colNoteH = Mathf.Max(20f, m_noteSmall.CalcHeight(new GUIContent(colNote), rowW - 4f));
                GUI.Label(new Rect(2f, y, rowW - 4f, colNoteH + 2f), colNote, m_noteSmall);
                y += colNoteH + 10f;

                y = Section(y, I18n.T("语言", "Language"));
                GUI.Label(new Rect(0f, y + 2f, 300f, 30f), I18n.T("界面语言", "Interface language"), m_lbl);
                string[] langs = { I18n.T("自动", "Auto"), "中文", "English" };
                for (int i = 0; i < 3; i++)
                {
                    if (GUI.Button(new Rect(316f + i * 92f, y, 86f, 28f), langs[i], s.Language == i ? m_btnAccentSmall : m_btnSmall))
                    {
                        s.Language = i;
                        s.Dirty = true;
                    }
                }
                y += 42f;

                y = Section(y, I18n.T("重置", "Reset"));
                bool confirming = Time.unscaledTime < m_resetConfirmUntil;
                string resetLabel = confirming
                    ? I18n.T("再次点击确认重置", "Click again to confirm reset")
                    : I18n.T("重置为默认设置", "Reset to defaults");
                if (GUI.Button(new Rect(0f, y, 240f, 32f), resetLabel, confirming ? m_btnDanger : m_btn))
                {
                    if (confirming)
                    {
                        s.ResetToDefaults();
                        m_resetConfirmUntil = 0f;
                        if (OnDefaultsReset != null) OnDefaultsReset();
                        SetToast(I18n.T("已恢复默认设置", "Defaults restored"), 1.8f);
                    }
                    else
                    {
                        m_resetConfirmUntil = Time.unscaledTime + 3f;
                    }
                }
                if (confirming)
                    GUI.Label(new Rect(258f, y, rowW - 258f, 32f), string.Format(I18n.T("将在 {0:0.0}s 后取消", "Cancels in {0:0.0}s"), m_resetConfirmUntil - Time.unscaledTime), m_lblTiny);
                y += 42f;
            }
            else if (m_tabIndex == 5)
            {
                y = Section(y, I18n.T("小地图", "Minimap"));
                bool oldEn = s.MinimapEnabled;
                bool newEn = CheckBox(new Rect(0f, y + 2f, rowW, 28f), s.MinimapEnabled, I18n.T("驾驶时在左下角显示导航小地图", "Show the navigation minimap while driving"));
                if (newEn != oldEn) { s.MinimapEnabled = newEn; s.Dirty = true; }
                y += 34f;
                bool oldHead = s.MinimapHeadingUp;
                bool newHead = CheckBox(new Rect(0f, y + 2f, rowW, 28f), s.MinimapHeadingUp, I18n.T("车头朝上（关闭则固定北向朝上）", "Heading up (off = fixed north up)"));
                if (newHead != oldHead) { s.MinimapHeadingUp = newHead; s.Dirty = true; }
                y += 34f;
                bool oldAuto = s.MinimapAutoZoom;
                bool newAuto = CheckBox(new Rect(0f, y + 2f, rowW, 28f), s.MinimapAutoZoom, I18n.T("随车速自动缩放视野（越快看得越远）", "Auto zoom with speed (see farther at speed)"));
                if (newAuto != oldAuto) { s.MinimapAutoZoom = newAuto; s.Dirty = true; }
                y += 36f;
                Slider(rowW, ref y, I18n.T("小地图大小", "Minimap size"), I18n.T("0.80 小巧 · 1.00 标准 · 1.40 醒目", "0.80 compact · 1.00 standard · 1.40 large"), ref s.MinimapScale, 0.8f, 1.4f, "0.00", "x", s);
                y = Section(y, I18n.T("3D 导航引导线", "3D Route Guide"));
                bool oldG = s.GuidelineEnabled;
                bool newG = CheckBox(new Rect(0f, y + 2f, rowW, 28f), s.GuidelineEnabled, I18n.T("驾驶时在路面显示 3D 导航引导线（光带 + 终点光环）", "Show the 3D navigation guide on the road while driving (ribbon + destination halo)"));
                if (newG != oldG) { s.GuidelineEnabled = newG; s.Dirty = true; }
                y += 34f;
                if (s.GuidelineEnabled)
                {
                    bool oldCh = s.GuidelineChevrons;
                    bool newCh = CheckBox(new Rect(0f, y + 2f, rowW, 28f), s.GuidelineChevrons, I18n.T("显示流动箭头（关闭后只保留柔光带）", "Flowing chevrons (off = soft light ribbon only)"));
                    if (newCh != oldCh) { s.GuidelineChevrons = newCh; s.Dirty = true; }
                    y += 32f;
                    bool oldHalo = s.GuidelineDestHalo;
                    bool newHalo = CheckBox(new Rect(0f, y + 2f, rowW, 28f), s.GuidelineDestHalo, I18n.T("终点脉冲光环（接近目的地时出现）", "Pulsing destination halo (appears as you approach)"));
                    if (newHalo != oldHalo) { s.GuidelineDestHalo = newHalo; s.Dirty = true; }
                    y += 36f;
                    Slider(rowW, ref y, I18n.T("引导线长度", "Guide length"), I18n.T("45 精简 · 80 标准 · 120 远景", "45 compact · 80 standard · 120 long-range"), ref s.GuidelineRange, 45f, 120f, "0", " m", s);
                    Slider(rowW, ref y, I18n.T("引导线亮度", "Guide brightness"), I18n.T("35% 低调 · 85% 标准 · 100% 醒目", "35% subtle · 85% standard · 100% bold"), ref s.GuidelineBrightness, 35f, 100f, "0", "%", s);
                }
                y = Section(y, I18n.T("城市地图", "City Map"));
                bool oldB = s.MapShowBuildings;
                bool newB = CheckBox(new Rect(0f, y + 2f, rowW, 28f), s.MapShowBuildings, I18n.T("显示建筑轮廓（关闭后地图更简洁）", "Show building footprints (cleaner map when off)"));
                if (newB != oldB) { s.MapShowBuildings = newB; s.Dirty = true; }
                y += 36f;
                string note = I18n.T("快捷操作：按 " + GameKeys.Display(GameKeys.Get(s, GameAction.Map)) + " 打开 / 关闭城市地图（驾驶时打开会自动刹停）；点击道路设为目的地；滚轮缩放、左键拖拽平移、右键清除目的地。偏离路线约 30 米会自动重算，接近目的地自动结束导航。",
                    "Shortcuts: " + GameKeys.Display(GameKeys.Get(s, GameAction.Map)) + " opens / closes the city map (the car brakes automatically while open). Click a road to set the destination; scroll to zoom, drag to pan, right-click to clear. Deviating ~30 m reroutes automatically; arriving ends guidance.");
                float noteH = Mathf.Max(20f, m_noteSmall.CalcHeight(new GUIContent(note), rowW - 4f));
                GUI.Label(new Rect(2f, y, rowW - 4f, noteH + 4f), note, m_noteSmall);
                y += noteH + 12f;
            }
            else
            {
                y = DrawKeysTab(s, y, rowW);
            }
            m_settingsContentH = Mathf.Max(areaH, y + 10f);
            GUI.EndScrollView();

            // Footer
            float fy = py + ph - 46f;
            GUI.DrawTexture(new Rect(px + 28f, fy - 6f, pw - 56f, 1f), m_texHairline);
            GUI.Label(new Rect(px + 30f, fy, pw - 400f, 32f),
                I18n.T("修改即时生效，关闭面板时自动保存到 CityHorizon.xml", "Changes apply live and save to CityHorizon.xml when closed"), m_lblTiny);
            string closeLabel = I18n.T("保存并关闭 (" + GameKeys.Display(GameKeys.Get(s, GameAction.Settings)) + ")", "Save & Close (" + GameKeys.Display(GameKeys.Get(s, GameAction.Settings)) + ")");
            float closeW = Mathf.Max(158f, m_btnAccent.CalcSize(new GUIContent(closeLabel)).x + 26f);
            float closeX = px + pw - 28f - closeW;
            if (GUI.Button(new Rect(closeX, fy - 1f, closeW, 32f), closeLabel, m_btnAccent))
            {
                SaveAndNotify(s);
                CloseSettings();
                return;
            }
            if (GUI.Button(new Rect(closeX - 8f - 88f, fy - 1f, 88f, 32f), I18n.T("保存", "Save"), m_btn))
            {
                s.Dirty = true;
                s.Save();
                SetToast(I18n.T("设置已保存", "Settings saved"), 1.6f);
            }
        }

        private void SaveAndNotify(ModSettings s)
        {
            s.Dirty = true;
            s.Save();
        }

        // ------------------------------------------------------------ Key rebinding
        private void HandleCaptureEvent(ModSettings s)
        {
            Event e = Event.current;
            if (e == null || s == null) return;
            if (e.type == EventType.KeyDown)
            {
                KeyCode k = e.keyCode;
                if (k == KeyCode.None) return;
                e.Use();
                if (k == KeyCode.Escape)
                {
                    // Esc-cancel is handled centrally in ModRuntime.Update (Input.GetKeyDown) so the
                    // same press can never both cancel the capture and close the panel / exit driving.
                    return;
                }
                if (!GameKeys.IsBindable((int)k))
                {
                    m_captureMsg = I18n.T("不支持绑定该按键，请换一个键（Esc 取消）", "That key cannot be bound — press another (Esc cancels)");
                    m_captureMsgColor = new Color(0.95f, 0.42f, 0.32f);
                    return;
                }
                int owner = GameKeys.FindOwner(s, k, m_captureAction);
                if (owner >= 0)
                {
                    m_captureMsg = string.Format(
                        I18n.T("冲突：「{0}」已被「{1}」占用，请换一个键（Esc 取消）", "Conflict: \"{0}\" is already used by \"{1}\" — press another (Esc cancels)"),
                        GameKeys.Display(k), GameKeys.ActionLabel((GameAction)owner));
                    m_captureMsgColor = new Color(0.95f, 0.42f, 0.32f);
                    return;
                }
                GameKeys.Set(s, (GameAction)m_captureAction, k);
                s.Dirty = true;
                m_captureAction = -1;
                m_captureMsg = "";
                m_swallowUntilFrame = Time.frameCount + 1;
                return;
            }
            if (e.type == EventType.MouseDown)
            {
                // Click anywhere cancels capture; swallow the click so no control fires.
                e.Use();
                m_captureAction = -1;
                m_captureMsg = "";
            }
        }

        private float DrawKeysTab(ModSettings s, float startY, float rowW)
        {
            float y = startY;
            y = Section(y, I18n.T("键盘键位（点击右侧按键后按下新键；Esc 或点击空白处取消）",
                                   "Keyboard bindings (click a key, then press the new one; Esc or a click cancels)"));

            if (m_captureAction >= 0)
            {
                GameAction ca = (GameAction)m_captureAction;
                string banner = m_captureAction == (int)GameAction.ExitVehicle
                    ? string.Format(I18n.T("正在为「{0}」设置新按键：请按下新键（Esc 取消；要恢复 Esc 退出请用下方「恢复默认键位」）",
                                           "Setting \"{0}\": press a key (Esc cancels; use \"Restore default keys\" below to get Esc back)"),
                                    GameKeys.ActionLabel(ca))
                    : string.Format(I18n.T("正在为「{0}」设置新按键：请按下新键（Esc 取消）", "Setting \"{0}\": press a key (Esc cancels)"),
                                    GameKeys.ActionLabel(ca));
                Color oldTint = GUI.color;
                GUI.color = new Color(0.90f, 0.68f, 0.31f, 1f);
                GUI.Box(new Rect(0f, y, rowW, 28f), GUIContent.none, m_boxChip);
                GUI.color = oldTint;
                Color oldB = GUI.contentColor;
                GUI.contentColor = new Color(0.95f, 0.80f, 0.50f, 1f);
                GUI.Label(new Rect(18f, y, rowW - 26f, 28f), banner, m_lblSmall);
                GUI.contentColor = oldB;
                y += 34f;
            }

            for (int i = 0; i < GameKeys.Count; i++)
            {
                GameAction act = (GameAction)i;
                KeyCode k = GameKeys.Get(s, act);
                bool cap = m_captureAction == i;
                bool hasMsg = cap && !string.IsNullOrEmpty(m_captureMsg);
                float rowH = hasMsg ? 60f : 40f;
                if (cap)
                {
                    Color oldTint = GUI.color;
                    GUI.color = new Color(0.90f, 0.68f, 0.31f, 1f);
                    GUI.Box(new Rect(0f, y - 2f, rowW, 36f), GUIContent.none, m_boxChip);
                    GUI.color = oldTint;
                }

                GUI.Label(new Rect(8f, y, 240f, 32f), GameKeys.ActionLabel(act), m_lbl);
                string btnLabel = cap ? I18n.T("按下新按键…", "Press a key…") : GameKeys.Display(k);
                if (GUI.Button(new Rect(252f, y + 1f, 164f, 30f), btnLabel, cap ? m_btnKeyCapture : m_btnKey))
                {
                    if (!cap)
                    {
                        m_captureAction = i;
                        m_captureMsg = "";
                        m_captureMsgColor = new Color(0.95f, 0.50f, 0.40f, 1f);
                    }
                }

                Color oldC = GUI.contentColor;
                string note = GameKeys.VanillaNote(k);
                if (cap)
                {
                    GUI.contentColor = new Color(0.95f, 0.76f, 0.40f, 1f);
                    GUI.Label(new Rect(428f, y, rowW - 432f, 32f), I18n.T("等待按键…（Esc 取消）", "Waiting for a key… (Esc cancels)"), m_lblTiny);
                }
                else if (!string.IsNullOrEmpty(note))
                {
                    GUI.contentColor = new Color(0.90f, 0.68f, 0.31f, 1f);
                    GUI.Label(new Rect(428f, y, rowW - 432f, 32f), note, m_lblTiny);
                }
                if (hasMsg)
                {
                    GUI.contentColor = m_captureMsgColor;
                    GUI.Label(new Rect(8f, y + 33f, rowW - 16f, 20f), m_captureMsg, m_lblTiny);
                }
                GUI.contentColor = oldC;
                y += rowH;
            }

            y += 6f;
            y = Section(y, I18n.T("键位管理", "Key management"));
            bool confirming = Time.unscaledTime < m_keyResetConfirmUntil;
            string resetLabel = confirming
                ? I18n.T("再次点击确认恢复默认键位", "Click again to confirm")
                : I18n.T("恢复默认键位", "Restore default keys");
            if (GUI.Button(new Rect(0f, y, 240f, 32f), resetLabel, confirming ? m_btnDanger : m_btn))
            {
                if (confirming)
                {
                    s.Keys = GameKeys.Defaults();
                    s.Dirty = true;
                    m_captureAction = -1;
                    m_captureMsg = "";
                    m_keyResetConfirmUntil = 0f;
                    SetToast(I18n.T("已恢复默认键位", "Default keys restored"), 1.6f);
                }
                else
                {
                    m_keyResetConfirmUntil = Time.unscaledTime + 3f;
                }
            }
            if (confirming)
                GUI.Label(new Rect(258f, y, rowW - 258f, 32f), string.Format(I18n.T("将在 {0:0.0}s 后取消", "Cancels in {0:0.0}s"), m_keyResetConfirmUntil - Time.unscaledTime), m_lblTiny);
            y += 42f;

            string keyNote = I18n.T("说明：改动立即生效并随设置一起保存；手柄按键和鼠标右键环视固定不可改。被原版占用的键（空格 / 1 2 3 / Esc）在驾驶时自动屏蔽原版功能，退出驾驶或打开面板后恢复原版行为。",
                                    "Changes apply live and are saved with the settings. Gamepad buttons and RMB look are fixed. Keys shared with the base game (Space / 1 2 3 / Esc) suppress the vanilla action while driving; exiting the vehicle or opening a panel restores vanilla behaviour.");
            float keyNoteH = Mathf.Max(18f, m_noteWrap.CalcHeight(new GUIContent(keyNote), rowW - 6f));
            GUI.Label(new Rect(2f, y, rowW - 6f, keyNoteH + 2f), keyNote, m_noteWrap);
            return y + keyNoteH + 14f;
        }

        private float Section(float y, string title)
        {
            float tw = m_section.CalcSize(new GUIContent(title)).x;
            DrawDot(0f, y + 10f, 6f, new Color(0.45f, 0.74f, 0.92f, 1f));
            GUI.Label(new Rect(12f, y, tw + 8f, 26f), title, m_section);
            GUI.DrawTexture(new Rect(20f + tw, y + 13f, Mathf.Max(24f, m_contentW - 20f - tw), 1f), m_texHairline);
            return y + 32f;
        }

        private bool CheckBox(Rect r, bool value, string label)
        {
            Event e = Event.current;
            bool hover = e != null && r.Contains(e.mousePosition);
            if (e != null && e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition))
            {
                value = !value;
                e.Use();
            }
            float bs = 18f;
            Rect box = new Rect(r.x + 2f, r.y + (r.height - bs) * 0.5f, bs, bs);
            if (hover)
                GUI.Box(new Rect(r.x, r.y + 2f, r.width, r.height - 4f), GUIContent.none, m_boxRowHover);
            GUI.Box(box, GUIContent.none, value ? m_boxToggleOn : m_boxToggle);
            if (value)
            {
                Color old = GUI.color;
                GUI.color = Color.white;
                GUI.DrawTexture(new Rect(box.x + 3.5f, box.y + 3.5f, 11f, 11f), m_iconCheck, ScaleMode.ScaleToFit, true);
                GUI.color = old;
            }
            Color oc = GUI.contentColor;
            if (hover) GUI.contentColor = Color.white;
            GUI.Label(new Rect(r.x + bs + 12f, r.y, r.width - bs - 12f, r.height), label, m_toggleLabel);
            GUI.contentColor = oc;
            return value;
        }

        private void Slider(float rowW, ref float y, string label, string hint, ref float value, float min, float max, string fmt, string unit, ModSettings s)
        {
            bool hasHint = !string.IsNullOrEmpty(hint);
            const float hintW = 296f;
            float hintH = hasHint ? Mathf.Max(16f, m_hintWrap.CalcHeight(new GUIContent(hint), hintW)) : 0f;
            float h = hasHint ? Mathf.Max(46f, 24f + hintH + 6f) : 34f;
            float x0 = 4f;
            Event ev = Event.current;
            if (ev != null && new Rect(0f, y, rowW, h).Contains(ev.mousePosition))
                GUI.Box(new Rect(0f, y - 1f, rowW, h), GUIContent.none, m_boxRowHover);
            if (hasHint)
            {
                GUI.Label(new Rect(x0, y + 2f, 294f, 21f), label, m_lbl);
                GUI.Label(new Rect(x0, y + 21f, hintW, hintH + 2f), hint, m_hintWrap);
            }
            else
            {
                GUI.Label(new Rect(x0, y, 294f, h), label, m_lbl);
            }
            float sx = 306f;
            float sw = Mathf.Max(80f, rowW - sx - 84f);
            float cy = y + (h - 18f) * 0.5f + 2f;
            GUI.Box(new Rect(sx, cy + 4f, sw, 10f), GUIContent.none, m_boxTrack);
            float frac = Mathf.Clamp01((value - min) / Mathf.Max(0.0001f, max - min));
            if (frac > 0.004f)
            {
                float thumbCenter = 6.5f + Mathf.Max(0f, sw - 13f) * frac;
                GUI.DrawTexture(new Rect(sx + 2f, cy + 7f, Mathf.Max(4f, thumbCenter - 2f), 4f), m_texFill);
            }
            float old = value;
            float nv = GUI.HorizontalSlider(new Rect(sx, cy, sw, 18f), value, min, max, m_slider, m_thumb);
            if (Mathf.Abs(nv - old) > 0.00001f)
            {
                value = nv;
                s.Dirty = true;
            }
            string txt = value.ToString(fmt) + (unit ?? "");
            Rect vr = new Rect(rowW - 72f, y + (h - 24f) * 0.5f, 68f, 24f);
            GUI.Box(vr, GUIContent.none, m_boxValue);
            GUI.Label(vr, txt, m_valueText);
            y += h;
        }
    }
}