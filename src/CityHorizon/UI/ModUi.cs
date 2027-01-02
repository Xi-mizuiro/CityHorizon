using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace CityHorizon
{
    public class HudData
    {
        public bool Driving;
        public bool CollisionEnabled;
        public bool Handbrake;
        public bool Rail;
        public bool OnRoad;
        public bool UsingGamepad;
        public float SpeedKmh;
        public float Rpm;
        public float IdleRpm;
        public float RedlineRpm;
        public string GearText = "D1";
        public string ViewName = "";
        public int AssistMode;          // 0 off, 1 cruise, 2 speed limit
        public float AssistTargetKmh;
        public float AssistChangedAt = -10f;

        // Spawn placement mode
        public bool Placing;
        public bool PlaceHasSpot;
        public bool PlaceValid;
        public bool PlaceOnRoad;
        public bool PlaceRail;
        public int PlaceReason;
        public float PlaceYawOffset;
    }

    /// <summary>IMGUI front-end: garage panel (F9), settings panel (F10), driving HUD, toasts and idle entry button.</summary>
    public partial class ModUi
    {
        public bool GarageOpen;
        public bool SettingsOpen;
        public bool SearchFocused;
        // Driver underwater overlay state, set by RuntimeBehaviour once per frame before Draw.
        public float UnderwaterBlend;
        public float UnderwaterDepth;

        public Func<VehicleEntry, bool> OnSpawn;
        public Action OnGarageClosed;
        public Action OnSettingsClosed;
        public Action OnDefaultsReset;

        private string m_search = "";
        // OS IME is disabled by the base game at startup (Starter.Awake sets
        // Input.imeCompositionMode = Off). Re-enable it only while our garage search field is
        // focused, and always restore the mode captured beforehand so nothing outside the
        // search box (especially driving keys) ever sees an active IME.
        private bool m_searchImeActive;
        private IMECompositionMode m_searchImeRestore = IMECompositionMode.Off;
        // Dedicated search-box motion state; kept out of m_hoverAnims because that dictionary
        // is cleared whenever the search text or filter changes, which must not restart the
        // focus animation mid-typing.
        private SmoothVal m_searchHoverAnim;
        private SmoothVal m_searchFocusAnim;
        private int m_searchKeyHandledFrame = -1;
        private bool m_searchFocusPending;
        private const int FilterRider = -2; // garage filter grouping TwoWheeler + Trike under "骑行"
        private const string SearchControlName = "CH_Search";
        private int m_classFilter = -1;
        private Vector2 m_garageScroll;
        private Vector2 m_settingsScroll;
        private float m_settingsContentH;
        private int m_tabIndex;
        private readonly TabAnimState m_settingsTabAnim = new TabAnimState();
        private readonly TabAnimState m_garageTabAnim = new TabAnimState();
        // Critically damped spring rates for the tab underline. Starts from rest, accelerates
        // smoothly and settles without overshoot; retargets keep their current velocity.
        private const float TabMoveOmega = 21f;
        private const float TabWeightOmega = 24f;
        private List<VehicleEntry> m_entries;
        private bool m_catalogLoaded;
        private float m_resetConfirmUntil;
        // Garage inline factory-paint palette (one row expanded at a time).
        private int m_paintOpenIndex = -1;
        private bool m_paintOpenWanted;
        private SmoothVal m_paintOpenAnim;
        private const float PaintPanelH = 44f;
        private const float PaintCardH = 38f;

        // Key rebinding (F10 “键位” tab)
        private int m_captureAction = -1;          // GameAction index waiting for a key, -1 = none
        private string m_captureMsg = "";
        private Color m_captureMsgColor = Color.white;
        private float m_keyResetConfirmUntil;
        private int m_swallowUntilFrame = -1;

        // Inline number editing for sliders (click a slider's value to type an exact 0.01 value)
        private string m_sliderEditKey = "";
        private string m_sliderEditText = "";
        private bool m_sliderEditReplaceOnType;
        private bool m_sliderEditFocusPending;
        private float m_sliderEditOriginalValue;
        private string m_sliderPendingKey = "";
        private string m_sliderRestoreKey = "";
        private float m_sliderRestoreValue;
        private int m_sliderCancelFrame = -1;
        // Shared selection highlight for editable text fields (garage search + slider value).
        // IMGUI otherwise falls back to the default orange skin selection.
        private static readonly Color FieldSelectionColor = new Color(0.286f, 0.776f, 0.933f, 0.42f);

        /// <summary>True while a slider value text field is being edited.</summary>
        public bool EditingNumber { get { return m_sliderEditKey.Length > 0; } }

        /// <summary>True during the short Garage &lt;-&gt; Settings page transition (input is held).</summary>
        public bool PanelSwapping { get { return m_swapActive && (GarageOpen || SettingsOpen); } }

        /// <summary>True if the focused search box consumed Esc/Enter in the current frame's
        /// IMGUI event, so UpdateCore must not treat the same Esc as a garage-close press.</summary>
        public bool SearchKeyHandledThisFrame
        {
            get { return m_searchKeyHandledFrame == Time.frameCount; }
        }

        /// <summary>True while the search field has an active IME composition (preedit) string.</summary>
        public bool SearchImeComposing
        {
            get
            {
                if (!m_searchImeActive) return false;
                try { return !string.IsNullOrEmpty(Input.compositionString); }
                catch { return false; }
            }
        }

        /// <summary>
        /// Keeps the OS IME enabled only while the garage search field is focused and the game
        /// window has focus. Called every frame and right when the field is clicked, so IME
        /// activation happens before the click is handed to the text field.
        /// </summary>
        public void SyncSearchIme()
        {
            bool appFocused;
            try { appFocused = Application.isFocused; } catch { appFocused = true; }
            if (!appFocused)
            {
                // The game window is inactive: drop the overlay's focus too, otherwise coming
                // back would show a stale focus ring and re-enable the IME without a live caret.
                if (SearchFocused) EndSearchFocus();
                else RestoreSearchIme();
                return;
            }

            bool want = false;
            try
            {
                want = GarageOpen && SearchFocused && !m_pageDrawOnly;
            }
            catch { want = false; }

            if (!want)
            {
                RestoreSearchIme();
                return;
            }

            try
            {
                if (!m_searchImeActive)
                {
                    m_searchImeRestore = Input.imeCompositionMode;
                    m_searchImeActive = true;
                }
                if (Input.imeCompositionMode != IMECompositionMode.On)
                    Input.imeCompositionMode = IMECompositionMode.On;
            }
            catch
            {
                RestoreSearchIme();
            }
        }

        /// <summary>Restores the IME composition mode captured before search focus was gained.</summary>
        public void RestoreSearchIme()
        {
            if (!m_searchImeActive) return;
            try { Input.imeCompositionMode = m_searchImeRestore; } catch { }
            m_searchImeActive = false;
        }

        /// <summary>Leaves the garage search field and restores the IME mode.</summary>
        private void EndSearchFocus()
        {
            SearchFocused = false;
            m_searchFocusPending = false;
            try { GUIUtility.keyboardControl = 0; } catch { }
            RestoreSearchIme();
        }

        /// <summary>Esc/Enter layer: leave the garage search field without closing the garage.
        /// Esc passes clearText=true so the query and its filter are discarded; Enter keeps them.
        /// Returns false when no search field is focused.</summary>
        public bool TryExitSearchFocus(bool clearText = false)
        {
            if (!GarageOpen || !SearchFocused) return false;
            EndSearchFocus();
            if (clearText) SetSearchQuery("");
            return true;
        }

        private void SetSearchQuery(string value)
        {
            value = value ?? "";
            if (value == m_search) return;
            m_search = value;
            RefreshFiltered();
            m_garageScroll = Vector2.zero;
            m_scrollDragging = false;
            m_hoverAnims.Clear();
        }

        /// <summary>Cancels an active slider number edit and restores its previous value (Esc layer).</summary>
        public bool CancelNumberEdit()
        {
            if (m_sliderEditKey.Length == 0) return false;
            m_sliderRestoreKey = m_sliderEditKey;
            m_sliderRestoreValue = m_sliderEditOriginalValue;
            m_sliderEditKey = "";
            m_sliderEditText = "";
            m_sliderEditFocusPending = false;
            m_sliderPendingKey = "";
            m_sliderCancelFrame = Time.frameCount;
            try { GUIUtility.keyboardControl = 0; } catch { }
            return true;
        }

        // Custom slim scrollbar state (settings + garage)
        private bool m_scrollDragging;
        private float m_scrollDragOffset;

        // Lightweight UI motion (all driven by unscaled time, advanced at most once per frame).
        private struct SmoothVal { public float V; public int Frame; }
        private readonly Dictionary<int, SmoothVal> m_hoverAnims = new Dictionary<int, SmoothVal>(96);
        private readonly Dictionary<GUIStyle, bool> m_styleOpaque = new Dictionary<GUIStyle, bool>(24);
        private bool m_animEnabled = true;
        private int m_animFrame = -1;
        private float m_animDt = 0.016f;
        private SmoothVal m_panelAnim;
        private float m_panelAnimNow = 1f;
        private SmoothVal m_placeAnim;
        private float m_placeAnimNow;
        private bool m_placeActive;
        private bool m_placeFadeActive;
        private float m_placeFadeStart;
        private float m_placeFadeFrom;
        private readonly HudData m_placeHintSnapshot = new HudData();
        private SmoothVal m_scrollAnim;
        private const float AnimHoverTau = 0.075f;
        private const float AnimPressTau = 0.04f;
        private const float AnimPanelTau = 0.075f;
        private const float AnimToggleTau = 0.055f;
        private const float AnimPlaceTau = 0.09f;
        private const float AnimFieldTau = 0.065f;
        private const float AnimDisabledTau = 0.12f;
        // Every settings row reserves this right-hand gutter so the per-option reset button
        // can fade in/out without ever shifting the label, track or value field.
        private const float ResetSlotW = 30f;
        private const float ResetBtnSize = 24f;

        // Garage <-> Settings page swap: shared window shell, outgoing page exits
        // downward while the incoming page settles in from above.
        private const int PanelKindGarage = 1;
        private const int PanelKindSettings = 2;
        private const int PanelKindMap = 3;
        private const float PanelMaxWidth = 920f;
        private const float PanelGarageHeight = 740f;
        private const float PanelSettingsHeight = 760f;
        private const float PanelSwapDuration = 0.20f;
        private const float PanelSwapShift = 8f;
        private const float PanelSwapOutEnd = 0.42f;
        private const float PanelSwapInStart = 0.34f;
        private const float PanelCloseDuration = 0.16f;
        private const float PanelCloseShift = 6f;
        private const float PlaceCloseDuration = 0.14f;
        private bool m_closeActive;
        private int m_closeKind;
        private float m_closeStart;
        private float m_closeFromBackdrop = 1f;
        private float m_closeMapT;
        private bool m_closeMapFsTarget;
        private bool m_mapCloseVisual;
        private bool m_swapActive;
        private int m_swapFrom;
        private int m_swapTo;
        private float m_swapStart;
        private bool m_pageDrawOnly;
        private bool m_pageFrameOverride;
        private Rect m_pageFrame;
        private float m_pageAlpha = 1f;

        // Explicit press/release tracking for panel buttons. Unity's GUI.Button pairs
        // MouseDown and MouseUp through GUIUtility.hotControl using control IDs derived from
        // the OnGUI call order; conditional controls or focus changes between the two events
        // can change those IDs and silently drop the first click after a panel opens.
        private bool m_hasActivePress;
        private int m_activePressKey;
        private Vector2 m_activePressPos;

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
        private float m_toastStart;
        private float m_toastUntil;
        private float m_toastDuration = 2.2f;

        // HUD readouts — continuous vertical tickers between integer values.
        private float m_speedVisual;
        private float m_speedLastTime = -1f;
        private float m_gearVisual = 1f;
        private float m_gearLastTime = -1f;
        private const float HudRollTau = 0.085f;
        private const float SpeedSlidePx = 56f;
        private const float GearSlidePx = 28f;
        private float m_speedDigitAdv = -1f;
        private float m_gearDigitAdv = -1f;
        private float m_gearPrefixW = -1f;
        private SmoothVal m_assistFade;
        private int m_hudAssistModeCache = -1;
        private int m_hudAssistTargetCache = -1;
        private string m_hudAssistTextCache = "";
        private float m_hudAssistPillW = 140f;
        // Per-frame HUD cache: key hints and text measurements only change when bindings,
        // language or the active text change, not on every OnGUI/Layout pass.
        private long m_hudHintsKey = -1;
        private string m_hudHintsCache = "";
        private int m_hudRpmCache = -1;
        private string m_hudRpmText = "0 RPM";
        private string m_hudViewTextCache;
        private float m_hudViewWidth;
        private string m_hudColTextCache;
        private float m_hudColWidth;
        // Driving HUD enter/exit transition: 0 = fully hidden, 1 = settled. The visual
        // position/alpha is derived from an ease-out of this linear progress each frame.
        private readonly HudData m_hudSnapshot = new HudData();
        private float m_hudAnimP = 1f;
        private int m_hudAnimDir; // 1 entering, -1 exiting, 0 settled/hidden
        private bool m_hudWasDriving;
        private float m_hudAlpha = 1f;
        private float m_hudFlyHidden;
        private bool m_hudExiting;
        // Per-frame visual result cached by UpdateHudLifecycle so the several OnGUI events
        // in a frame share one easing/branching result instead of recomputing it each pass.
        private float m_hudFrameAlpha = 1f;
        private float m_hudFrameFlyHidden;
        private const float HudEnterDuration = 0.34f;
        private const float HudExitDuration = 0.24f;
        private static readonly string[] DigitGlyphs = { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9" };

        private Font m_font;
        private Font m_fontNum;
        private bool m_init;
        private float m_scale = 1f;
        private float m_vw, m_vh;

        // Every texture created by the factories below is recorded here so Dispose() can free
        // them all: they use HideAndDontSave and would otherwise outlive the mod component and
        // accumulate across disable / re-enable cycles and city unloads.
        private readonly List<Texture2D> m_ownedTex = new List<Texture2D>();

        private Texture2D Own(Texture2D t)
        {
            if (t != null) m_ownedTex.Add(t);
            return t;
        }

        // Procedural textures -------------------------------------------------------------
        private Texture2D m_texDim, m_texWhite, m_texHairline, m_texSoftHairline, m_texAccent, m_texDot;
        private Texture2D m_texUnderwaterBase, m_texUnderwaterCaustics;
        private Texture2D m_texPaintDot, m_texPaintRingBase, m_texPaintRingHover, m_texPaintRingSel, m_iconChevronDown, m_iconChevronUp;
        private Texture2D m_iconAll, m_iconCar, m_iconVan, m_iconBus, m_iconTruck, m_iconTwoWheeler, m_iconTrike, m_iconOther, m_iconRail;
        private Texture2D m_iconSearch, m_iconCheck;
        private Texture2D m_iconBtnSettings, m_iconBtnGarage, m_iconReset;

        // Box / panel styles
        private GUIStyle m_boxWindow, m_boxShadow, m_boxHudShadow, m_boxDeep, m_boxHud;
        private GUIStyle m_boxRowHover, m_boxRowSel, m_boxTrack, m_boxChip, m_boxPaintCard;
        private GUIStyle m_boxToggle, m_boxToggleOn, m_boxAssistCruise, m_boxAssistLimit;

        // Controls
        private GUIStyle m_btn, m_btnSmall, m_btnAccent, m_btnAccentSmall, m_btnClose, m_btnDanger;
        private GUIStyle m_btnGhost, m_btnText, m_btnKey, m_btnKeyCapture, m_btnLabel;
        private GUIStyle m_searchField, m_toggleLabel, m_sliderFieldFrame;
        private GUIStyle m_searchFill, m_searchHoverWash, m_searchBorder;
        private GUIStyle m_rescanMeasure;
        private Texture2D m_texSliderKnob;

        // Text
        private GUIStyle m_brand, m_stripBrand, m_title, m_subtitle, m_section, m_tab, m_tabActive, m_ver;
        private Color m_tabColor, m_tabActiveColor;
        private Color m_colAccent, m_colAccentHi;
        private GUIStyle m_lbl, m_lblDim, m_lblSmall, m_lblTiny, m_center, m_centerTiny;
        private GUIStyle m_rowName, m_rowNameSel, m_rowSub, m_valueText, m_valueUnit;
        private GUIStyle m_hint, m_hintWrap, m_noteWrap, m_noteSmall;
        private GUIStyle m_speed, m_speedDigit, m_unit, m_gearLabel, m_gear, m_gearDigit, m_gearPrefix, m_rpmText, m_statusTxt, m_toastStyle, m_assistText;
        private GUIStyle m_searchPlaceholder, m_placeTitle, m_placeStatus, m_placeYaw, m_stripHint, m_sliderField;
        private float m_contentW = 860f;

        public void SetToast(string msg, float seconds = 2.2f)
        {
            float now = Time.unscaledTime;
            // Re-triggering while a toast is already on screen should refresh its text and
            // lifetime without replaying the slide/fade-in (which would blink the toast).
            bool visible = !string.IsNullOrEmpty(m_toast) && now < m_toastUntil;
            m_toast = msg ?? "";
            m_toastDuration = Mathf.Max(0.5f, seconds);
            if (!visible) m_toastStart = now;
            m_toastUntil = now + m_toastDuration;
        }

        public void CloseAll()
        {
            CancelPanelSwap();
            CancelPanelClose();
            ResetActivePress();
            GarageOpen = false;
            SettingsOpen = false;
            MapOpen = false;
            ResetMapLayerBackoff();
            m_panelAnim.V = 0f;
            m_panelAnim.Frame = -1;
            m_panelAnimNow = 0f;
            m_placeActive = false;
            m_placeFadeActive = false;
            m_placeAnim.V = 0f;
            m_placeAnim.Frame = -1;
            m_placeAnimNow = 0f;
            m_mapDragging = false;
            m_mapHoverValid = false;
            m_miniInit = false;
            m_miniYaw = 0f;
            m_miniView = 470f;
            m_turnCardAnim.V = 0f;
            m_turnCardAnim.Frame = -1;
            m_turnCardSlide.V = 1f;
            m_turnCardSlide.Frame = -1;
            m_turnCacheValid = false;
            m_turnCalcFrame = -1;
            m_turnSig = -1;
            m_turnIcon = null;
            m_turnLine1 = "";
            m_turnLine2 = "";
            EndSearchFocus();
            m_catalogLoaded = false;
            m_entries = null;
            m_captureAction = -1;
            m_captureMsg = "";
            m_scrollDragging = false;
            ClearSliderEdit();
            try { GUIUtility.keyboardControl = 0; } catch { }
        }

        private void CancelPanelSwap()
        {
            m_swapActive = false;
            m_swapFrom = 0;
            m_swapTo = 0;
        }

        private void ResetActivePress()
        {
            m_hasActivePress = false;
            m_activePressKey = 0;
        }

        private void BeginPanelClose(int kind)
        {
            m_closeActive = true;
            m_closeKind = kind;
            m_closeStart = Time.unscaledTime;
            m_closeFromBackdrop = Mathf.Clamp01(m_panelAnimNow);
        }

        private void FinishPanelCloseCleanup()
        {
            if (m_closeKind == PanelKindMap)
            {
                ReleaseBuildingSwapTexture();
                m_mapHoverValid = false;
                m_mapHoverPickZoom = -1f;
            }
            m_closeMapT = 0f;
            m_closeMapFsTarget = false;
        }

        private void EndPanelClose()
        {
            if (m_closeActive) FinishPanelCloseCleanup();
            m_closeActive = false;
            m_closeKind = 0;
            m_panelAnim.V = 0f;
            m_panelAnim.Frame = -1;
            m_panelAnimNow = 0f;
        }

        private void CancelPanelClose()
        {
            if (!m_closeActive) return;
            FinishPanelCloseCleanup();
            m_closeActive = false;
            m_closeKind = 0;
        }

        private void StartPanelSwap(int from, int to)
        {
            if (!m_animEnabled || from == 0 || to == 0 || from == to)
            {
                CancelPanelSwap();
                return;
            }
            m_swapActive = true;
            m_swapFrom = from;
            m_swapTo = to;
            m_swapStart = Time.unscaledTime;
        }

        private static float PanelSmooth01(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        private static float PanelWidthFor(float vw)
        {
            return Mathf.Min(PanelMaxWidth, vw - 48f);
        }

        private static float PanelHeightFor(int kind, float vh)
        {
            float max = kind == PanelKindGarage ? PanelGarageHeight : PanelSettingsHeight;
            return Mathf.Min(max, vh - 40f);
        }

        public void OpenGarage()
        {
            int from = GarageOpen ? PanelKindGarage : (SettingsOpen ? PanelKindSettings : 0);
            bool wasOpen = MapOpen || GarageOpen || SettingsOpen;
            CancelPanelClose();
            ResetActivePress();
            EndSearchFocus();
            if (!m_catalogLoaded || m_entries == null)
            {
                m_entries = VehicleCatalog.Build();
                m_catalogLoaded = true;
            }
            if (MapOpen) CloseMapInternal(false);
            GarageOpen = true;
            MapOpen = false;
            // Keep PanelOpen true while the old page fires its close hook (cursor state).
            if (SettingsOpen) CloseSettingsInternal(false);
            m_garageTabAnim.Reset();
            m_searchHoverAnim.V = 0f;
            m_searchHoverAnim.Frame = -1;
            m_searchFocusAnim.V = 0f;
            m_searchFocusAnim.Frame = -1;
            m_mapDragging = false;
            m_garageScroll = Vector2.zero;
            m_scrollDragging = false;
            ClearSliderEdit();
            try { GUIUtility.keyboardControl = 0; } catch { }
            RefreshFiltered();
            RestartPanelIntro(wasOpen || m_panelAnimNow > 0.05f);
            if (from == PanelKindSettings) StartPanelSwap(from, PanelKindGarage);
            else CancelPanelSwap();
        }

        public void CloseGarage()
        {
            CloseGarageInternal(true);
        }

        private void CloseGarageInternal(bool animate)
        {
            if (!GarageOpen) return;
            if (animate && m_animEnabled)
            {
                CancelPanelClose();
                BeginPanelClose(PanelKindGarage);
            }
            else
            {
                CancelPanelClose();
            }
            CancelPanelSwap();
            ResetActivePress();
            GarageOpen = false;
            EndSearchFocus();
            m_scrollDragging = false;
            if (OnGarageClosed != null) OnGarageClosed();
        }

        public void OpenSettings()
        {
            int from = SettingsOpen ? PanelKindSettings : (GarageOpen ? PanelKindGarage : 0);
            bool wasOpen = MapOpen || GarageOpen || SettingsOpen;
            CancelPanelClose();
            ResetActivePress();
            EndSearchFocus();
            if (MapOpen) CloseMapInternal(false);
            SettingsOpen = true;
            MapOpen = false;
            if (GarageOpen) CloseGarageInternal(false);
            m_settingsTabAnim.Reset();
            m_mapDragging = false;
            m_settingsScroll = Vector2.zero;
            m_settingsContentH = 0f;
            m_resetConfirmUntil = 0f;
            m_captureAction = -1;
            m_captureMsg = "";
            m_keyResetConfirmUntil = 0f;
            m_scrollDragging = false;
            ClearSliderEdit();
            try { GUIUtility.keyboardControl = 0; } catch { }
            RestartPanelIntro(wasOpen || m_panelAnimNow > 0.05f);
            if (from == PanelKindGarage) StartPanelSwap(from, PanelKindSettings);
            else CancelPanelSwap();
        }

        public void CloseSettings()
        {
            CloseSettingsInternal(true);
        }

        private void CloseSettingsInternal(bool animate)
        {
            if (!SettingsOpen) return;
            if (animate && m_animEnabled)
            {
                CancelPanelClose();
                BeginPanelClose(PanelKindSettings);
            }
            else
            {
                CancelPanelClose();
            }
            CancelPanelSwap();
            ResetActivePress();
            SettingsOpen = false;
            RestoreSearchIme();
            m_resetConfirmUntil = 0f;
            m_captureAction = -1;
            m_captureMsg = "";
            m_keyResetConfirmUntil = 0f;
            m_scrollDragging = false;
            ClearSliderEdit();
            if (OnSettingsClosed != null) OnSettingsClosed();
        }

        private void RefreshCatalog()
        {
            m_entries = VehicleCatalog.Build();
            m_catalogLoaded = true;
            m_garageScroll = Vector2.zero;
            m_scrollDragging = false;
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
            try
            {
                m_fontNum = Font.CreateDynamicFontFromOSFont(
                    new string[] { "Bahnschrift", "Segoe UI", "Arial" }, 32);
            }
            catch { m_fontNum = null; }
            if (m_fontNum == null) m_fontNum = m_font;

            // ---------------------------------------------------------------- v5 palette — neutral slate, closer to vanilla CS1
            Color textMain = new Color(0.929f, 0.953f, 0.965f, 1f);      // #EDF3F6
            Color textSoft = new Color(0.722f, 0.788f, 0.824f, 1f);      // #B8C9D2
            Color textMuted = new Color(0.557f, 0.635f, 0.678f, 1f);     // #8EA2AD
            Color textDim = new Color(0.396f, 0.478f, 0.525f, 1f);       // #657A86
            Color accent = new Color(0.286f, 0.776f, 0.933f, 1f);        // #49C6EE
            Color accentHi = new Color(0.510f, 0.878f, 0.988f, 1f);      // #82E0FC
            m_colAccent = accent;
            m_colAccentHi = accentHi;
            Color green = new Color(60f / 255f, 127f / 255f, 70f / 255f, 1f);   // #3C7F46, enough contrast for white text
            Color greenH = new Color(69f / 255f, 141f / 255f, 79f / 255f, 1f);  // #458D4F
            Color greenA = new Color(52f / 255f, 111f / 255f, 61f / 255f, 1f);  // #346F3D
            Color amber = new Color(0.898f, 0.647f, 0.294f, 1f);         // #E5A54B
            Color red = new Color(0.816f, 0.396f, 0.345f, 1f);           // #D06558
            Color clear = new Color(0f, 0f, 0f, 0f);

            m_texWhite = Tex(Color.white);
            m_texHairline = Tex(new Color(1f, 1f, 1f, 0.11f));
            m_texSoftHairline = Tex(new Color(1f, 1f, 1f, 0.065f));
            m_texAccent = Tex(accent);
            m_texUnderwaterBase = UnderwaterBaseTex();
            m_texUnderwaterCaustics = CausticTex();
            // Slightly more translucent than the original slate proposal so gameplay shows through.
            m_texDim = GradientTex(new Color(10f / 255f, 17f / 255f, 21f / 255f, 0.36f),
                new Color(10f / 255f, 17f / 255f, 21f / 255f, 0.48f));
            m_texDot = MakeIcon(16, delegate(float x, float y) { return SdCircle(x, y, 0f, 0f, 6.8f); });
            // Paint swatch textures are all authored at 64px and always drawn in the SAME 32px box,
            // so the dot and every ring share one exact centre (no size-dependent sub-pixel drift).
            // Texture radii map to logical px at half scale: dot radius 10, base ring 12.5,
            // hover ring 13.6, selected ring 14.4 (outer edge 15.1, comfortably inside the box).
            m_texPaintDot = MakeIcon(64, delegate(float x, float y) { return SdCircle(x, y, 0f, 0f, 20.0f); });
            m_texPaintRingBase = MakeIcon(64, delegate(float x, float y)
            {
                return Mathf.Abs(SdCircle(x, y, 0f, 0f, 25.0f)) - 1.1f;
            });
            m_texPaintRingHover = MakeIcon(64, delegate(float x, float y)
            {
                return Mathf.Abs(SdCircle(x, y, 0f, 0f, 27.2f)) - 1.25f;
            });
            m_texPaintRingSel = MakeIcon(64, delegate(float x, float y)
            {
                return Mathf.Abs(SdCircle(x, y, 0f, 0f, 28.8f)) - 1.4f;
            });
            m_iconChevronDown = MakeIcon(12, delegate(float x, float y)
            {
                float a = SdSeg(x, y, -3.6f, 1.9f, 0f, -2.0f, 1.7f);
                float b = SdSeg(x, y, 0f, -2.0f, 3.6f, 1.9f, 1.7f);
                return Mathf.Min(a, b);
            });
            m_iconChevronUp = MakeIcon(12, delegate(float x, float y)
            {
                float a = SdSeg(x, y, -3.6f, -1.9f, 0f, 2.0f, 1.7f);
                float b = SdSeg(x, y, 0f, 2.0f, 3.6f, -1.9f, 1.7f);
                return Mathf.Min(a, b);
            });

            // Panel & container sprites — neutral vanilla slate, flat with a faint top-to-bottom shift
            Color winTop = new Color(53f / 255f, 63f / 255f, 67f / 255f, 0.88f);    // #353F43
            Color winBottom = new Color(44f / 255f, 54f / 255f, 58f / 255f, 0.88f); // #2C363A
            Color hudTop = new Color(51f / 255f, 61f / 255f, 65f / 255f, 0.83f);    // #333D41
            Color hudBottom = new Color(42f / 255f, 52f / 255f, 56f / 255f, 0.83f); // #2A3438
            Color deepBg = new Color(31f / 255f, 40f / 255f, 44f / 255f, 0.52f);    // #1F282C
            Color hudBorder = new Color(1f, 1f, 1f, 0.13f);

            m_boxWindow = BoxStyle(RoundTex(winTop, winBottom, hudBorder, 1, 6), 8);
            m_boxShadow = BoxStyle(ShadowTex(64), 22);
            m_boxHudShadow = BoxStyle(RoundTex(new Color(7f / 255f, 13f / 255f, 16f / 255f, 0.46f),
                new Color(7f / 255f, 13f / 255f, 16f / 255f, 0.46f), clear, 0, 6), 8);
            m_boxDeep = BoxStyle(RoundTex(deepBg, deepBg, new Color(1f, 1f, 1f, 0.10f), 1, 5), 8);
            m_boxHud = BoxStyle(RoundTex(hudTop, hudBottom, hudBorder, 1, 6), 8);
            m_boxRowHover = BoxStyle(RoundTex(new Color(1f, 1f, 1f, 0.055f), new Color(1f, 1f, 1f, 0.055f), clear, 0, 4), 6);
            m_boxRowSel = BoxStyle(RoundTex(new Color(accent.r, accent.g, accent.b, 0.16f), new Color(accent.r, accent.g, accent.b, 0.16f), clear, 0, 4), 6);
            m_boxChip = BoxStyle(RoundTex(new Color(1f, 1f, 1f, 0.06f), new Color(1f, 1f, 1f, 0.06f), new Color(1f, 1f, 1f, 0.095f), 1, 4), 6);
            Color pillTop = new Color(30f / 255f, 40f / 255f, 44f / 255f, 0.90f);
            Color pillBottom = new Color(25f / 255f, 34f / 255f, 38f / 255f, 0.90f);
            m_boxAssistCruise = BoxStyle(RoundTex(pillTop, pillBottom, new Color(accent.r, accent.g, accent.b, 0.58f), 1, 11), 12);
            m_boxAssistLimit = BoxStyle(RoundTex(pillTop, pillBottom, new Color(amber.r, amber.g, amber.b, 0.62f), 1, 11), 12);
            // Inset card behind the inline factory-paint swatches: slightly deeper than the row hover fill.
            m_boxPaintCard = BoxStyle(RoundTex(new Color(26f / 255f, 35f / 255f, 39f / 255f, 0.62f),
                new Color(21f / 255f, 29f / 255f, 33f / 255f, 0.62f), new Color(1f, 1f, 1f, 0.085f), 1, 4), 8);
            // 9-sliced 1px solid accent outline for the active slider value field. The 8px
            // slice border keeps all four edges exactly 1px instead of stretching the texture.
            m_sliderFieldFrame = BoxStyle(RoundTex(clear, clear, accent, 1, 4), 8);
            // Search box chrome is drawn manually so hover / focus can cross-fade smoothly.
            // The TextField itself uses transparent backgrounds to keep native text, caret,
            // selection and IME composition rendering untouched.
            m_searchFill = BoxStyle(RoundTex(deepBg, deepBg, clear, 0, 4), 8);
            m_searchHoverWash = BoxStyle(RoundTex(Color.white, Color.white, clear, 0, 4), 8);
            m_searchBorder = BoxStyle(RoundTex(clear, clear, Color.white, 1, 4), 8);
            m_boxTrack = BoxStyle(RoundTex(new Color(1f, 1f, 1f, 0.14f), new Color(1f, 1f, 1f, 0.14f), clear, 0, 2), 6);
            m_boxToggle = BoxStyle(RoundTex(new Color(1f, 1f, 1f, 0.055f), new Color(1f, 1f, 1f, 0.055f), new Color(1f, 1f, 1f, 0.24f), 1, 4), 6);
            m_boxToggleOn = BoxStyle(RoundTex(accent, accent, clear, 0, 4), 6);

            // Buttons — flat small-radius fills
            Texture2D btnN = RoundTex(new Color(1f, 1f, 1f, 0.075f), new Color(1f, 1f, 1f, 0.075f), new Color(1f, 1f, 1f, 0.13f), 1, 4);
            Texture2D btnH = RoundTex(new Color(1f, 1f, 1f, 0.12f), new Color(1f, 1f, 1f, 0.12f), new Color(1f, 1f, 1f, 0.20f), 1, 4);
            Texture2D btnA = RoundTex(new Color(1f, 1f, 1f, 0.045f), new Color(1f, 1f, 1f, 0.045f), new Color(1f, 1f, 1f, 0.10f), 1, 4);
            Texture2D priN = RoundTex(green, green, clear, 0, 4);
            Texture2D priH = RoundTex(greenH, greenH, clear, 0, 4);
            Texture2D priA = RoundTex(greenA, greenA, clear, 0, 4);
            Texture2D cyanN = RoundTex(accent, accent, clear, 0, 4);
            Texture2D cyanH = RoundTex(accentHi, accentHi, clear, 0, 4);
            Texture2D cyanA = RoundTex(new Color(0.24f, 0.68f, 0.82f, 1f), new Color(0.24f, 0.68f, 0.82f, 1f), clear, 0, 4);
            Texture2D dangerN = RoundTex(new Color(0.58f, 0.27f, 0.24f, 1f), new Color(0.58f, 0.27f, 0.24f, 1f), new Color(0.78f, 0.42f, 0.36f, 1f), 1, 4);
            Texture2D dangerH = RoundTex(new Color(0.65f, 0.31f, 0.27f, 1f), new Color(0.65f, 0.31f, 0.27f, 1f), new Color(0.86f, 0.48f, 0.42f, 1f), 1, 4);
            Texture2D keyN = RoundTex(new Color(1f, 1f, 1f, 0.065f), new Color(1f, 1f, 1f, 0.065f), new Color(1f, 1f, 1f, 0.15f), 1, 4);
            Texture2D keyH = RoundTex(new Color(1f, 1f, 1f, 0.12f), new Color(1f, 1f, 1f, 0.12f), new Color(1f, 1f, 1f, 0.24f), 1, 4);
            Texture2D keyCap = RoundTex(new Color(amber.r, amber.g, amber.b, 0.22f), new Color(amber.r, amber.g, amber.b, 0.22f), new Color(amber.r, amber.g, amber.b, 0.85f), 1, 4);
            Texture2D ghostH = RoundTex(new Color(1f, 1f, 1f, 0.06f), new Color(1f, 1f, 1f, 0.06f), clear, 0, 4);
            Texture2D ghostA = RoundTex(new Color(1f, 1f, 1f, 0.035f), new Color(1f, 1f, 1f, 0.035f), clear, 0, 4);

            m_btn = MakeButton(btnN, btnH, btnA, 13, new Color(0.839f, 0.882f, 0.910f, 1f), TextAnchor.MiddleCenter, false);
            m_btnSmall = MakeButton(btnN, btnH, btnA, 12, textSoft, TextAnchor.MiddleCenter, false);
            m_btnAccent = MakeButton(priN, priH, priA, 13, new Color(0.965f, 0.984f, 0.965f, 1f), TextAnchor.MiddleCenter, true);
            m_btnAccentSmall = MakeButton(cyanN, cyanH, cyanA, 12, new Color(0.039f, 0.110f, 0.141f, 1f), TextAnchor.MiddleCenter, true);
            m_btnDanger = MakeButton(dangerN, dangerH, dangerN, 13, new Color(0.980f, 0.941f, 0.925f, 1f), TextAnchor.MiddleCenter, true);
            m_btnGhost = MakeButton(null, ghostH, ghostA, 13, textSoft, TextAnchor.MiddleCenter, false);
            m_btnText = MakeButton(null, ghostH, ghostA, 12, new Color(0.64f, 0.71f, 0.75f, 1f), TextAnchor.MiddleCenter, false);
            m_btnText.padding = new RectOffset(12, 12, 4, 4);
            m_rescanMeasure = BaseLabel(12, new Color(0.64f, 0.71f, 0.75f, 1f));
            // All buttons share the same flat plate, border and 4px corner so panels, footers and icons feel like one family.
            m_btnClose = MakeButton(btnN, btnH, btnA, 16, new Color(0.839f, 0.882f, 0.910f, 1f), TextAnchor.MiddleCenter, false);
            m_btnClose.padding = new RectOffset(0, 0, 0, 0);
            m_btnKey = MakeButton(keyN, keyH, btnA, 12, textMain, TextAnchor.MiddleCenter, true);
            m_btnKeyCapture = MakeButton(keyCap, keyCap, keyCap, 12, new Color(1f, 0.91f, 0.72f, 1f), TextAnchor.MiddleCenter, true);
            // Text style for icon+label secondary buttons (matches m_btn text colour).
            m_btnLabel = BaseLabel(13, new Color(0.839f, 0.882f, 0.910f, 1f));
            m_btnLabel.alignment = TextAnchor.MiddleLeft;

            m_searchField = new GUIStyle();
            m_searchField.normal.background = null;
            m_searchField.focused.background = null;
            m_searchField.hover.background = null;
            m_searchField.active.background = null;
            m_searchField.border = new RectOffset(8, 8, 8, 8);
            m_searchField.normal.textColor = textMain;
            m_searchField.focused.textColor = textMain;
            m_searchField.hover.textColor = textMain;
            m_searchField.font = m_font;
            m_searchField.fontSize = 12;
            m_searchField.alignment = TextAnchor.MiddleLeft;
            m_searchField.padding = new RectOffset(30, 8, 5, 5);
            m_searchField.clipping = TextClipping.Clip;

            m_sliderField = new GUIStyle();
            m_sliderField.normal.background = null;
            m_sliderField.focused.background = null;
            m_sliderField.hover.background = null;
            m_sliderField.active.background = null;
            m_sliderField.border = new RectOffset(0, 0, 0, 0);
            m_sliderField.margin = new RectOffset(0, 0, 0, 0);
            m_sliderField.padding = new RectOffset(0, 0, 0, 0);
            m_sliderField.normal.textColor = textMain;
            m_sliderField.focused.textColor = textMain;
            m_sliderField.hover.textColor = textMain;
            m_sliderField.font = m_fontNum != null ? m_fontNum : m_font;
            m_sliderField.fontSize = 12;
            m_sliderField.alignment = TextAnchor.MiddleRight;
            m_sliderField.clipping = TextClipping.Clip;
            m_sliderField.wordWrap = false;

            m_toggleLabel = new GUIStyle();
            m_toggleLabel.font = m_font;
            m_toggleLabel.fontSize = 13;
            m_toggleLabel.alignment = TextAnchor.MiddleLeft;
            m_toggleLabel.wordWrap = false;
            m_toggleLabel.normal.textColor = new Color(0.871f, 0.914f, 0.937f, 1f);
            m_toggleLabel.hover.textColor = textMain;
            m_toggleLabel.padding = new RectOffset(0, 0, 0, 0);
            m_toggleLabel.clipping = TextClipping.Clip;

            m_texSliderKnob = MakeIcon(32, delegate(float x, float y) { return SdCircle(x, y, 0f, 0f, 15.2f); });

            // Typography — strong hierarchy, minimal sizes; numbers use Bahnschrift when available
            m_brand = BaseLabel(9, new Color(0.50f, 0.65f, 0.73f, 1f));
            m_brand.fontStyle = FontStyle.Bold;
            m_stripBrand = BaseLabel(9, new Color(0.56f, 0.66f, 0.73f, 1f));
            m_stripBrand.fontStyle = FontStyle.Bold;
            m_title = BaseLabel(20, textMain);
            m_title.fontStyle = FontStyle.Bold;
            m_subtitle = BaseLabel(11, textMuted);
            m_section = BaseLabel(13, textMain);
            m_section.fontStyle = FontStyle.Bold;
            m_tabColor = new Color(0.62f, 0.69f, 0.73f, 1f);
            m_tabActiveColor = textMain;
            m_tab = BaseLabel(14, m_tabColor);
            m_tabActive = BaseLabel(14, m_tabActiveColor);
            m_tabActive.fontStyle = FontStyle.Bold;
            m_ver = NumLabel(10, new Color(0.48f, 0.56f, 0.61f, 1f));
            m_ver.alignment = TextAnchor.MiddleRight;

            m_lbl = BaseLabel(13, new Color(0.886f, 0.922f, 0.941f, 1f));
            m_lblDim = BaseLabel(13, textSoft);
            m_lblSmall = BaseLabel(11, textSoft);
            m_lblTiny = BaseLabel(11, textMuted);
            m_center = BaseLabel(13, textSoft);
            m_center.alignment = TextAnchor.MiddleCenter;
            m_centerTiny = BaseLabel(10, textMuted);
            m_centerTiny.alignment = TextAnchor.MiddleCenter;
            m_rowName = BaseLabel(14, new Color(0.835f, 0.878f, 0.906f, 1f));
            m_rowNameSel = BaseLabel(14, textMain);
            m_rowNameSel.fontStyle = FontStyle.Bold;
            m_rowSub = BaseLabel(12, new Color(0.58f, 0.655f, 0.70f, 1f));
            m_valueText = NumLabel(12, new Color(0.745f, 0.812f, 0.855f, 1f));
            m_valueText.alignment = TextAnchor.MiddleRight;
            m_valueUnit = NumLabel(11, new Color(0.612f, 0.678f, 0.718f, 1f));
            m_valueUnit.alignment = TextAnchor.MiddleRight;

            m_hint = BaseLabel(11, new Color(0.53f, 0.605f, 0.65f, 1f));
            m_hintWrap = BaseLabel(11, new Color(0.53f, 0.605f, 0.65f, 1f));
            m_hintWrap.wordWrap = true;
            m_hintWrap.alignment = TextAnchor.UpperLeft;
            m_noteWrap = BaseLabel(12, textSoft);
            m_noteWrap.wordWrap = true;
            m_noteWrap.alignment = TextAnchor.UpperLeft;
            m_noteSmall = BaseLabel(12, textSoft);
            m_noteSmall.wordWrap = true;
            m_noteSmall.alignment = TextAnchor.UpperLeft;

            m_speed = NumLabel(54, new Color(0.969f, 0.984f, 0.992f, 1f));
            m_speed.fontStyle = FontStyle.Bold;
            m_speed.alignment = TextAnchor.MiddleLeft;
            m_unit = NumLabel(11, new Color(0.68f, 0.75f, 0.79f, 1f));
            m_unit.alignment = TextAnchor.MiddleLeft;
            m_gearLabel = BaseLabel(10, new Color(0.60f, 0.67f, 0.71f, 1f));
            m_gearLabel.alignment = TextAnchor.MiddleCenter;
            m_gear = NumLabel(27, accentHi);
            m_gear.fontStyle = FontStyle.Bold;
            m_gear.alignment = TextAnchor.MiddleCenter;
            // Per-digit ticker styles: each digit sits in its own fixed-width cell, so only
            // the digits that actually change roll and the rest stay perfectly still.
            m_speedDigit = new GUIStyle(m_speed);
            m_speedDigit.alignment = TextAnchor.MiddleCenter;
            m_speedDigit.clipping = TextClipping.Overflow;
            m_gearDigit = new GUIStyle(m_gear);
            m_gearDigit.clipping = TextClipping.Overflow;
            m_gearPrefix = new GUIStyle(m_gear);
            m_gearPrefix.clipping = TextClipping.Overflow;
            m_rpmText = NumLabel(10, new Color(0.58f, 0.65f, 0.70f, 1f));
            m_rpmText.alignment = TextAnchor.MiddleRight;
            m_statusTxt = BaseLabel(11, new Color(0.73f, 0.80f, 0.84f, 1f));
            m_assistText = BaseLabel(12, Color.white);
            m_assistText.fontStyle = FontStyle.Bold;
            m_assistText.alignment = TextAnchor.MiddleLeft;
            m_toastStyle = BaseLabel(13, textMain);

            m_searchPlaceholder = BaseLabel(12, new Color(0.48f, 0.55f, 0.60f, 1f));
            m_placeTitle = BaseLabel(11, textSoft);
            m_placeStatus = BaseLabel(14, textMain);
            m_placeStatus.fontStyle = FontStyle.Bold;
            m_placeYaw = NumLabel(11, textSoft);
            m_placeYaw.alignment = TextAnchor.MiddleRight;
            m_stripHint = BaseLabel(11, new Color(0.74f, 0.80f, 0.84f, 1f));
            m_stripHint.alignment = TextAnchor.MiddleCenter;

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
            m_iconTwoWheeler = MakeIcon(18, delegate(float x, float y)
            {
                // Side-view moped/scooter: two wheels, low deck, saddle and raised handlebar.
                float rearW = Mathf.Max(SdCircle(x, y, -4.9f, 4.0f, 2.35f), -SdCircle(x, y, -4.9f, 4.0f, 1.15f));
                float frontW = Mathf.Max(SdCircle(x, y, 4.9f, 4.0f, 2.35f), -SdCircle(x, y, 4.9f, 4.0f, 1.15f));
                float tail = SdRoundBox(x, y, -2.7f, 1.0f, 3.6f, 1.45f, 0.75f);
                float deck = SdSeg(x, y, -1.6f, 1.8f, 3.0f, 1.8f, 0.85f);
                float seat = SdRoundBox(x, y, -3.5f, -1.35f, 2.9f, 1.0f, 0.62f);
                float shield = SdRoundBox(x, y, 3.2f, 0.5f, 1.0f, 2.1f, 0.65f);
                float column = SdSeg(x, y, 3.5f, 1.6f, 4.2f, -2.35f, 0.75f);
                float bar = SdRoundBox(x, y, 4.3f, -2.9f, 3.1f, 0.72f, 0.58f);
                float bodyAll = Mathf.Min(tail, Mathf.Min(deck, Mathf.Min(seat, Mathf.Min(shield, Mathf.Min(column, bar)))));
                return Mathf.Min(Mathf.Min(rearW, frontW), bodyAll);
            });
            m_iconTrike = MakeIcon(18, delegate(float x, float y)
            {
                // Side-view auto-rickshaw: wrapped cabin silhouette with a cut-out window.
                float rearW = Mathf.Max(SdCircle(x, y, -4.6f, 4.0f, 2.25f), -SdCircle(x, y, -4.6f, 4.0f, 1.1f));
                float frontW = Mathf.Max(SdCircle(x, y, 4.9f, 4.0f, 2.05f), -SdCircle(x, y, 4.9f, 4.0f, 1.0f));
                float cabin = SdRoundBox(x, y, -0.7f, -0.7f, 4.5f, 2.85f, 1.65f);
                float win = SdRoundBox(x, y, -0.3f, -1.35f, 2.7f, 1.05f, 0.45f);
                cabin = Mathf.Max(cabin, -win);
                float sill = SdRoundBox(x, y, -0.5f, 2.05f, 4.35f, 0.62f, 0.38f);
                float nose = SdSeg(x, y, 3.3f, 1.6f, 5.0f, 0.6f, 0.78f);
                float cabinAll = Mathf.Min(cabin, Mathf.Min(sill, nose));
                return Mathf.Min(Mathf.Min(rearW, frontW), cabinAll);
            });
            m_iconRail = MakeIcon(18, delegate(float x, float y)
            {
                // Front-view train cab above a pair of rails.
                float body = SdRoundBox(x, y, 0f, -1.4f, 6.2f, 4.6f, 1.4f);
                float win = SdRoundBox(x, y, 0f, -2.3f, 4.0f, 1.5f, 0.5f);
                float cab = Mathf.Max(body, -win);
                float rails = Mathf.Min(SdSeg(x, y, -2.4f, 2.4f, -3.4f, 6.4f, 0.75f),
                                         SdSeg(x, y, 2.4f, 2.4f, 3.4f, 6.4f, 0.75f));
                return Mathf.Min(cab, rails);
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
            m_iconCheck = MakeIcon(16, delegate(float x, float y)
            {
                float a = SdSeg(x, y, -4.2f, 0.3f, -1.0f, 3.5f, 2.2f);
                float b = SdSeg(x, y, -1.0f, 3.5f, 4.5f, -3.4f, 2.2f);
                return Mathf.Min(a, b);
            });
            m_iconBtnSettings = LoadUiIcon("cityhorizon_settings_80");
            m_iconBtnGarage = LoadUiIcon("cityhorizon_garage_80");
            m_iconReset = LoadUiIcon("cityhorizon_reset_80");
            EnsureMapInit();
        }

        private Texture2D LoadUiIcon(string name)
        {
            try
            {
                using (Stream stream = typeof(ModUi).Assembly.GetManifestResourceStream("CityHorizon.UiIcons." + name + ".png"))
                {
                    if (stream == null)
                    {
                        CHLog.Warn("UI icon missing: " + name);
                        return null;
                    }
                    byte[] data = new byte[stream.Length];
                    int read = 0;
                    while (read < data.Length)
                    {
                        int n = stream.Read(data, read, data.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    tex.hideFlags = HideFlags.HideAndDontSave;
                    tex.name = "CHUiIcon_" + name;
                    if (!tex.LoadImage(data))
                    {
                        CHLog.Warn("UI icon decode failed: " + name);
                        UnityEngine.Object.Destroy(tex);
                        return null;
                    }
                    tex.wrapMode = TextureWrapMode.Clamp;
                    tex.filterMode = FilterMode.Bilinear;
                    return Own(tex);
                }
            }
            catch (Exception e)
            {
                CHLog.Warn("UI icon load failed: " + name + " — " + e.Message);
                return null;
            }
        }

        private void DrawDot(float x, float y, float size, Color c)
        {
            Color old = GUI.color;
            GUI.color = PageColor(c);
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

        private GUIStyle NumLabel(int size, Color color)
        {
            GUIStyle s = BaseLabel(size, color);
            s.font = m_fontNum != null ? m_fontNum : m_font;
            return s;
        }

        // ------------------------------------------------------------ procedural textures
        private Texture2D Tex(Color c)
        {
            // Linear upload: IMGUI writes shader output straight to the backbuffer in linear
            // colour space, so sRGB-decoded UI textures looked near-black in game. Keeping the
            // authored sRGB values untouched makes the palette above match what is on screen.
            Texture2D t = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
            t.hideFlags = HideFlags.HideAndDontSave;
            t.SetPixel(0, 0, c);
            t.Apply();
            return Own(t);
        }

        private Texture2D GradientTex(Color top, Color bottom)
        {
            Texture2D t = new Texture2D(1, 64, TextureFormat.RGBA32, false, true);
            t.hideFlags = HideFlags.HideAndDontSave;
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            for (int y = 0; y < 64; y++)
                t.SetPixel(0, y, Color.Lerp(bottom, top, y / 63f));
            t.Apply();
            return Own(t);
        }

        /// <summary>Pre-baked underwater tint: blue-green top-to-bottom gradient plus dark vignette.</summary>
        private Texture2D UnderwaterBaseTex()
        {
            const int S = 128;
            Texture2D t = new Texture2D(S, S, TextureFormat.RGBA32, false, true);
            t.hideFlags = HideFlags.HideAndDontSave;
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color top = new Color(0.09f, 0.42f, 0.52f, 0.34f);
            Color bottom = new Color(0.015f, 0.11f, 0.20f, 0.58f);
            Color darkEdge = new Color(0.006f, 0.03f, 0.065f, 0.76f);
            for (int y = 0; y < S; y++)
            {
                float v = y / (S - 1f);
                Color baseC = Color.Lerp(bottom, top, v);
                for (int x = 0; x < S; x++)
                {
                    float u = x / (S - 1f);
                    float dx = (u - 0.5f) * 2f;
                    float dy = (v - 0.5f) * 2f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float vig = Mathf.Clamp01((r - 0.38f) / 0.82f);
                    vig = vig * vig * (3f - 2f * vig);
                    Color c = Color.Lerp(baseC, darkEdge, vig * 0.72f);
                    c.a = Mathf.Lerp(baseC.a, darkEdge.a, vig * 0.72f);
                    t.SetPixel(x, y, c);
                }
            }
            t.Apply();
            return Own(t);
        }

        private static float Hash01(int n)
        {
            unchecked
            {
                uint x = (uint)(n + 1) * 747796405u + 2891336453u;
                x ^= x >> 16;
                x *= 2246822519u;
                x ^= x >> 13;
                x *= 3266489917u;
                x ^= x >> 16;
                return (x & 0xFFFFFFu) / 16777216f;
            }
        }

        /// <summary>Seamless (4x4 wrapped Voronoi) caustic web texture, repeating via UV scroll.</summary>
        private Texture2D CausticTex()
        {
            const int S = 128;
            const int Cells = 4;
            Texture2D t = new Texture2D(S, S, TextureFormat.RGBA32, false, true);
            t.hideFlags = HideFlags.HideAndDontSave;
            t.wrapMode = TextureWrapMode.Repeat;
            t.filterMode = FilterMode.Bilinear;
            float[] fx = new float[Cells * Cells];
            float[] fy = new float[Cells * Cells];
            for (int i = 0; i < fx.Length; i++)
            {
                fx[i] = Hash01(i * 2 + 1);
                fy[i] = Hash01(i * 2 + 2 + 97);
            }
            for (int y = 0; y < S; y++)
            {
                float v = (y + 0.5f) / S;
                for (int x = 0; x < S; x++)
                {
                    float u = (x + 0.5f) / S;
                    float d1 = 9f, d2 = 9f;
                    for (int cy = 0; cy < Cells; cy++)
                    {
                        for (int cx = 0; cx < Cells; cx++)
                        {
                            int i = cy * Cells + cx;
                            float du = Mathf.Abs(u * Cells - (cx + fx[i]));
                            du = Mathf.Min(du, Cells - du);
                            float dv = Mathf.Abs(v * Cells - (cy + fy[i]));
                            dv = Mathf.Min(dv, Cells - dv);
                            float d = Mathf.Sqrt(du * du + dv * dv);
                            if (d < d1) { d2 = d1; d1 = d; }
                            else if (d < d2) d2 = d;
                        }
                    }
                    float edge = Mathf.Clamp01(1f - (d2 - d1) / 0.32f);
                    edge = edge * edge;
                    float glow = Mathf.Clamp01(1f - d1 / 0.62f);
                    float a = Mathf.Clamp01(edge * 0.68f + glow * glow * 0.12f);
                    t.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
            }
            t.Apply();
            return Own(t);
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

        /// <summary>Anti-aliased rounded 9-slice texture with optional 1px border.</summary>
        private Texture2D RoundTex(Color top, Color bottom, Color border, int borderWidth, int radius)
        {
            const int S = 32;
            Texture2D t = new Texture2D(S, S, TextureFormat.RGBA32, false, true);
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
            return Own(t);
        }

        private Texture2D ShadowTex(int size)
        {
            Texture2D t = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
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
                    a = a * a * 0.46f;
                    // Cool slate-black instead of pure black so the soft edge belongs to the palette.
                    t.SetPixel(x, y, new Color(7f / 255f, 13f / 255f, 16f / 255f, a));
                }
            }
            t.Apply();
            return Own(t);
        }

        /// <summary>Rasterises a signed-distance glyph into a white alpha texture whose SDF space is x-right / y-down, matching screen-space icon layout.</summary>
        private Texture2D MakeIcon(int size, Func<float, float, float> sdf)
        {
            Texture2D t = new Texture2D(size, size, TextureFormat.RGBA32, false);
            t.hideFlags = HideFlags.HideAndDontSave;
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            float half = size * 0.5f;
            for (int y = 0; y < size; y++)
            {
                float py = half - (y + 0.5f);
                for (int x = 0; x < size; x++)
                {
                    float px = x + 0.5f - half;
                    float d = sdf(px, py);
                    float a = Mathf.Clamp01(0.5f - d);
                    t.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
            }
            t.Apply();
            return Own(t);
        }

        // ------------------------------------------------------------ shared chrome / layout helpers
        private Color PageColor(Color c)
        {
            return new Color(c.r, c.g, c.b, c.a * m_pageAlpha * m_hudAlpha);
        }

        private Color PageColor(float r, float g, float b, float a = 1f)
        {
            return new Color(r, g, b, a * m_pageAlpha * m_hudAlpha);
        }

        private void DrawWindowFrameBox(float px, float py, float pw, float ph)
        {
            GUI.Box(new Rect(px - 10f, py - 8f, pw + 20f, ph + 22f), GUIContent.none, m_boxShadow);
            GUI.Box(new Rect(px, py, pw, ph), GUIContent.none, m_boxWindow);
        }

        private void DrawWindowBrand(float px, float py)
        {
            SpacedText(px + 30f, py + 16f, 14f, "CITY HORIZON", m_brand, 1.55f);
        }

        private void DrawWindowTitle(float px, float py, float pw, string title)
        {
            GUI.Label(new Rect(px + 30f, py + 30f, pw - 110f, 28f), title, m_title);
        }

        private bool DrawWindowCloseButton(float px, float py, float pw)
        {
            Rect closeR = new Rect(px + pw - 48f, py + 20f, 30f, 30f);
            bool closeClicked = AnimButton(closeR, null, m_btnClose, 100);
            if (m_iconClose != null)
                DrawIcon(m_iconClose, closeR.center, 17f, m_btnClose.normal.textColor);
            else
                GUI.Label(closeR, "×", m_btnClose);
            return closeClicked;
        }

        private bool WindowChrome(float px, float py, float pw, float ph, string title)
        {
            DrawWindowFrameBox(px, py, pw, ph);
            DrawWindowBrand(px, py);
            DrawWindowTitle(px, py, pw, title);
            return DrawWindowCloseButton(px, py, pw);
        }

        private void SpacedText(float x, float y, float h, string text, GUIStyle style, float spacing)
        {
            if (string.IsNullOrEmpty(text)) return;
            float cx = x;
            for (int i = 0; i < text.Length; i++)
            {
                string ch = text.Substring(i, 1);
                float w = style.CalcSize(new GUIContent(ch)).x;
                if (ch != " ") GUI.Label(new Rect(cx, y, w + 4f, h), ch, style);
                cx += w + spacing;
            }
        }

        private sealed class TabAnimState
        {
            public int Active = -1;
            public int Frame = -1;
            public float X, VX, W, VW;
            public float TargetX, TargetW;
            public float[] Weights = new float[0];
            public float[] WeightV = new float[0];

            public void Reset()
            {
                Active = -1;
                Frame = -1;
                X = VX = W = VW = 0f;
                TargetX = TargetW = 0f;
                Weights = new float[0];
                WeightV = new float[0];
            }
        }

        private static float TabEaseOut(float t)
        {
            t = Mathf.Clamp01(t);
            float inv = 1f - t;
            return 1f - inv * inv * inv;
        }

        /// <summary>Exact step of a critically damped spring (x'' + 2ωx' + ω²x = 0).
        /// Keeps position and velocity continuous across per-frame steps and target changes.</summary>
        private static void StepTabSpring(ref float x, ref float v, float target, float omega, float dt, float snapDist)
        {
            float d = x - target;
            float a = v + omega * d;
            float e = Mathf.Exp(-omega * dt);
            float nd = (d + a * dt) * e;
            float nv = (v - omega * a * dt) * e;
            if (Mathf.Abs(nd) < snapDist && Mathf.Abs(nv) < snapDist * omega * 2f)
            {
                x = target;
                v = 0f;
            }
            else
            {
                x = target + nd;
                v = nv;
            }
        }

        private int TextTabs(float x, float y, float w, string[] labels, int active, TabAnimState anim)
        {
            if (labels == null || labels.Length == 0) return active;
            int n = labels.Length;
            if (active < 0 || active >= n) active = 0;

            float[] xs = new float[n];
            float[] ws = new float[n];
            GUIContent[] contents = new GUIContent[n];
            float cx = x;
            int chosen = active;
            for (int i = 0; i < n; i++)
            {
                // Reserve the wider of the regular and bold styles so selecting a tab never
                // reflows its neighbours while the underline and colours are animating.
                GUIContent content = new GUIContent(labels[i] ?? "");
                contents[i] = content;
                float wInactive = m_tab.CalcSize(content).x;
                float wActive = m_tabActive.CalcSize(content).x;
                float tw = Mathf.Max(wInactive, wActive);
                xs[i] = cx;
                ws[i] = tw;
                if (ClickRegion(new Rect(cx - 2f, y, tw + 4f, 36f), -1000 - i)) chosen = i;
                cx += tw + 27f;
            }

            float targetX = xs[active];
            float targetW = ws[active] + 2f;
            bool needInit = anim.Active < 0 || anim.Active >= n
                || anim.Weights == null || anim.Weights.Length != n
                || anim.WeightV == null || anim.WeightV.Length != n;
            // Resolution / font metrics changed while the same tab stays selected: land cleanly
            // on the new rect instead of animating from stale coordinates.
            bool layoutShift = !needInit && active == anim.Active
                && (Mathf.Abs(targetX - anim.TargetX) > 0.5f || Mathf.Abs(targetW - anim.TargetW) > 0.5f);
            if (needInit || layoutShift || !m_animEnabled)
            {
                if (needInit || anim.Weights == null || anim.Weights.Length != n)
                {
                    anim.Weights = new float[n];
                    anim.WeightV = new float[n];
                }
                anim.Active = active;
                anim.Frame = Time.frameCount;
                anim.X = anim.TargetX = targetX;
                anim.W = anim.TargetW = targetW;
                anim.VX = anim.VW = 0f;
                for (int i = 0; i < n; i++)
                {
                    anim.Weights[i] = i == active ? 1f : 0f;
                    anim.WeightV[i] = 0f;
                }
            }
            else
            {
                // Re-target in place: position, width and colour weights keep their current
                // spring velocity, so rapid tab clicks glide through instead of snapping.
                anim.Active = active;
                anim.TargetX = targetX;
                anim.TargetW = targetW;
                if (anim.Frame != Time.frameCount)
                {
                    anim.Frame = Time.frameCount;
                    float dt = Mathf.Clamp(m_animDt, 0.001f, 0.05f);
                    StepTabSpring(ref anim.X, ref anim.VX, targetX, TabMoveOmega, dt, 0.02f);
                    StepTabSpring(ref anim.W, ref anim.VW, targetW, TabMoveOmega, dt, 0.02f);
                    for (int i = 0; i < n; i++)
                    {
                        float wt = i == active ? 1f : 0f;
                        float wc = anim.Weights[i];
                        float wv = anim.WeightV[i];
                        StepTabSpring(ref wc, ref wv, wt, TabWeightOmega, dt, 0.002f);
                        anim.Weights[i] = wc;
                        anim.WeightV[i] = wv;
                    }
                }
            }

            float barX = anim.X;
            float barW = anim.W;

            for (int i = 0; i < n; i++)
            {
                bool isActiveTab = i == active;
                GUIStyle st = isActiveTab ? m_tabActive : m_tab;
                float weight = i < anim.Weights.Length ? anim.Weights[i] : 0f;
                Color tabCol = Color.Lerp(m_tabColor, m_tabActiveColor, Mathf.Clamp01(weight));
                // Track hover for every tab (including the active one) so its hover weight
                // never goes stale while active and lingers after switching away.
                bool hovTab = !m_pageDrawOnly && Event.current != null && new Rect(xs[i] - 2f, y, ws[i] + 4f, 36f).Contains(Event.current.mousePosition);
                int hKey = unchecked(0x54AB0000 ^ (labels[i] != null ? labels[i].GetHashCode() : i));
                float hv = StepHover(hKey, hovTab, AnimHoverTau);
                if (!isActiveTab && hv > 0.002f) tabCol = Color.Lerp(tabCol, m_tabActiveColor, 0.42f * hv);
                st.normal.textColor = tabCol;
                GUI.Label(new Rect(xs[i], y, ws[i] + 8f, 36f), contents[i], st);
            }
            m_tab.normal.textColor = m_tabColor;
            m_tabActive.normal.textColor = m_tabActiveColor;

            Color old = GUI.color;
            GUI.color = PageColor(Color.white);
            GUI.DrawTexture(new Rect(barX, y + 33f, barW, 2f), m_texAccent);
            GUI.DrawTexture(new Rect(x, y + 36f, w, 1f), m_texHairline);
            GUI.color = old;
            return chosen;
        }

        private static float ScrollThumbHeight(float viewH, float contentH)
        {
            if (contentH <= viewH || contentH <= 0.001f) return viewH;
            return Mathf.Max(30f, viewH * (viewH / contentH));
        }

        private void HandleScrollInput(Rect area, float contentH, ref Vector2 scroll, out bool scrollable)
        {
            float max = Mathf.Max(0f, contentH - area.height);
            scrollable = max > 0.5f;
            scroll.y = Mathf.Clamp(scroll.y, 0f, max);
            if (m_pageDrawOnly) return;
            Event e = Event.current;
            if (e == null) return;

            if (e.type == EventType.ScrollWheel && area.Contains(e.mousePosition))
            {
                if (scrollable) scroll.y = Mathf.Clamp(scroll.y + e.delta.y * 28f, 0f, max);
                e.Use();
            }

            if (!scrollable)
            {
                if (e.type == EventType.MouseUp) m_scrollDragging = false;
                return;
            }

            float thumbH = ScrollThumbHeight(area.height, contentH);
            float thumbY = area.y + (max > 0.001f ? (scroll.y / max) * (area.height - thumbH) : 0f);
            Rect hit = new Rect(area.x + area.width - 12f, area.y, 12f, area.height);

            if (e.type == EventType.MouseDown && e.button == 0 && hit.Contains(e.mousePosition))
            {
                ClearSliderEdit();
                if (e.mousePosition.y >= thumbY && e.mousePosition.y <= thumbY + thumbH)
                {
                    m_scrollDragOffset = e.mousePosition.y - thumbY;
                }
                else
                {
                    m_scrollDragOffset = thumbH * 0.5f;
                    float t = Mathf.Clamp01((e.mousePosition.y - m_scrollDragOffset - area.y) / Mathf.Max(1f, area.height - thumbH));
                    scroll.y = t * max;
                }
                m_scrollDragging = true;
                e.Use();
            }
            else if (m_scrollDragging)
            {
                if (e.type == EventType.MouseDrag)
                {
                    float t = Mathf.Clamp01((e.mousePosition.y - m_scrollDragOffset - area.y) / Mathf.Max(1f, area.height - thumbH));
                    scroll.y = t * max;
                    e.Use();
                }
                else if (e.type == EventType.MouseUp)
                {
                    m_scrollDragging = false;
                }
            }
        }

        private void BeginScrollContent(Rect area, float scrollY)
        {
            // Same clip mechanism Unity's ScrollView uses: content is drawn in local coordinates and
            // mouse input inside the clip is automatically translated by GUIClip.
            GUI.BeginClip(area, new Vector2(0f, -scrollY), Vector2.zero, false);
        }

        private void EndScrollContent()
        {
            GUI.EndClip();
        }

        private void DrawScrollbar(Rect area, float contentH, Vector2 scroll)
        {
            if (contentH <= area.height + 0.5f) return;
            float max = contentH - area.height;
            float thumbH = ScrollThumbHeight(area.height, contentH);
            float thumbY = area.y + (area.height - thumbH) * (max > 0.001f ? Mathf.Clamp01(scroll.y / max) : 0f);
            bool hot = !m_pageDrawOnly && (m_scrollDragging || new Rect(area.x + area.width - 12f, area.y, 12f, area.height).Contains(Event.current.mousePosition));
            float hotAnim = StepSmooth(ref m_scrollAnim, hot ? 1f : 0f, 0.085f);
            float thumbW = 4f + 1.5f * hotAnim;
            Color old = GUI.color;
            GUI.color = PageColor(1f, 1f, 1f, Mathf.Lerp(0.06f, 0.10f, hotAnim));
            GUI.DrawTexture(new Rect(area.x + area.width - 4f, area.y + 2f, 4f, area.height - 4f), m_texWhite);
            GUI.color = PageColor(1f, 1f, 1f, Mathf.Lerp(0.26f, 0.40f, hotAnim));
            GUI.DrawTexture(new Rect(area.x + area.width - thumbW, thumbY, thumbW, thumbH), m_texWhite);
            GUI.color = old;
        }

        private void DrawUnderwaterOverlay()
        {
            float a = Mathf.Clamp01(UnderwaterBlend);
            if (a <= 0.002f || m_texUnderwaterBase == null) return;
            float w = Screen.width;
            float h = Screen.height;
            Color old = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, a);
            GUI.DrawTexture(new Rect(0f, 0f, w, h), m_texUnderwaterBase, ScaleMode.StretchToFill, true);
            float deep = Mathf.Clamp01((UnderwaterDepth - 1f) / 7f);
            if (deep > 0.002f)
            {
                GUI.color = new Color(0.01f, 0.035f, 0.07f, a * deep * 0.55f);
                GUI.DrawTexture(new Rect(0f, 0f, w, h), m_texWhite);
            }
            if (m_texUnderwaterCaustics != null)
            {
                float tt = Time.unscaledTime;
                float tilesX = Mathf.Max(1.25f, w / 480f);
                float tilesY = Mathf.Max(1.25f, h / 480f);
                float ca = a * Mathf.Lerp(0.075f, 0.12f, Mathf.Clamp01(UnderwaterDepth / 6f));
                GUI.color = new Color(1f, 1f, 1f, ca);
                GUI.DrawTextureWithTexCoords(new Rect(0f, 0f, w, h), m_texUnderwaterCaustics,
                    new Rect(Mathf.Repeat(tt * 0.015f, 1f), Mathf.Repeat(tt * 0.009f, 1f), tilesX, tilesY));
                GUI.color = new Color(1f, 1f, 1f, ca * 0.65f);
                GUI.DrawTextureWithTexCoords(new Rect(0f, 0f, w, h), m_texUnderwaterCaustics,
                    new Rect(Mathf.Repeat(0.31f - tt * 0.011f, 1f), Mathf.Repeat(0.17f - tt * 0.007f, 1f),
                        tilesX * 1.37f, tilesY * 1.37f));
            }
            GUI.color = old;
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
                m_animEnabled = s == null || s.UiAnimations;
                if (m_animFrame != Time.frameCount)
                {
                    m_animFrame = Time.frameCount;
                    m_animDt = Mathf.Clamp(Time.unscaledDeltaTime, 0.001f, 0.05f);
                    UpdateHudLifecycle(s, hud);
                }
                bool anyPanel = MapOpen || GarageOpen || SettingsOpen;
                Event drawEvent = Event.current;
                if (drawEvent != null && drawEvent.rawType == EventType.MouseDown)
                {
                    ResetActivePress();
                    // A click during the garage <-> settings page swap lands on the incoming page:
                    // finish the short slide at once so the click is handled instead of hitting a
                    // draw-only page.
                    if (m_swapActive && (GarageOpen || SettingsOpen)) CancelPanelSwap();
                }
                if (anyPanel && m_closeActive) CancelPanelClose();
                if (anyPanel)
                {
                    // Our panels are IMGUI overlays on top of the native UGUI tree. Tell the
                    // game's UIInput that the mouse is consumed so clicks never fall through to
                    // native buttons behind the overlay (e.g. the bottom-right Free Camera
                    // button behind the fullscreen map toggle when not driving).
                    try { ColossalFramework.UI.UIInput.MouseUsed(); } catch { }
                }
                bool placingNow = !anyPanel && hud != null && !hud.Driving && hud.Placing;
                if (anyPanel)
                {
                    m_placeActive = false;
                    m_placeFadeActive = false;
                    m_placeAnim.V = 0f;
                    m_placeAnim.Frame = -1;
                    m_placeAnimNow = 0f;
                }
                else
                {
                    UpdatePlacementHintAnim(placingNow, hud);
                }

                float closeAlpha = 1f;
                bool closingNow = false;
                if (!anyPanel && m_closeActive)
                {
                    if (!m_animEnabled)
                    {
                        EndPanelClose();
                    }
                    else
                    {
                        float cu = Mathf.Clamp01((Time.unscaledTime - m_closeStart) / PanelCloseDuration);
                        if (cu >= 1f)
                        {
                            EndPanelClose();
                        }
                        else
                        {
                            closingNow = true;
                            closeAlpha = 1f - PanelSmooth01(cu);
                            m_panelAnimNow = Mathf.Min(m_closeFromBackdrop, closeAlpha);
                            m_panelAnim.V = m_panelAnimNow;
                            m_panelAnim.Frame = m_animFrame;
                        }
                    }
                }
                if (!closingNow)
                    m_panelAnimNow = StepSmooth(ref m_panelAnim, anyPanel ? 1f : 0f, AnimPanelTau);
                if (!m_animEnabled || (m_swapActive && !GarageOpen && !SettingsOpen)) CancelPanelSwap();
                Matrix4x4 old = GUI.matrix;
                GUI.matrix = Matrix4x4.identity;
                try { DrawUnderwaterOverlay(); }
                catch (Exception uwEx) { CHLog.WarnOnce("ModUi.UnderwaterOverlay", "Underwater overlay failed: " + uwEx.Message); }
                finally { GUI.matrix = old; }
                GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
                try
                {
                    if (MapOpen) DrawMapPanel(s);
                    else if (m_swapActive && (GarageOpen || SettingsOpen)) DrawPanelSwap(s);
                    else if (GarageOpen) DrawGarage(s);
                    else if (SettingsOpen) DrawSettings(s);
                    else
                    {
                        bool placingVisible = hud != null && !hud.Driving && hud.Placing;
                        if (hud != null && hud.Driving) DrawHud(s, hud, false);
                        else if (m_hudAnimDir < 0 && m_hudAnimP > 0.0001f && m_hudSnapshot.Driving)
                            DrawHud(s, m_hudSnapshot, true);
                        else if (placingVisible) DrawPlacementHint(s, hud);
                        if (m_placeFadeActive && !placingVisible)
                            DrawPlacementHint(s, m_placeHintSnapshot);
                        if (closingNow) DrawPanelClose(s, closeAlpha);
                    }
                    // Idle entry is a native UGUI button (LauncherButton) so it can be dragged / docked in UUI.
                    DrawToast(); // drawn last so notifications stay readable above any open panel
                }
                finally
                {
                    GUI.matrix = old;
                    if (drawEvent != null && drawEvent.rawType == EventType.MouseUp) ResetActivePress();
                }
            }
            catch (Exception e)
            {
                CHLog.ErrorOnce("ModUi.Draw", e);
            }
        }

        private static void CopyPlacementHint(HudData dst, HudData src)
        {
            dst.PlaceHasSpot = src.PlaceHasSpot;
            dst.PlaceValid = src.PlaceValid;
            dst.PlaceOnRoad = src.PlaceOnRoad;
            dst.PlaceRail = src.PlaceRail;
            dst.PlaceReason = src.PlaceReason;
            dst.PlaceYawOffset = src.PlaceYawOffset;
        }

        private static void CopyHudData(HudData dst, HudData src)
        {
            dst.Driving = src.Driving;
            dst.CollisionEnabled = src.CollisionEnabled;
            dst.Handbrake = src.Handbrake;
            dst.Rail = src.Rail;
            dst.OnRoad = src.OnRoad;
            dst.UsingGamepad = src.UsingGamepad;
            dst.SpeedKmh = src.SpeedKmh;
            dst.Rpm = src.Rpm;
            dst.IdleRpm = src.IdleRpm;
            dst.RedlineRpm = src.RedlineRpm;
            dst.GearText = src.GearText;
            dst.ViewName = src.ViewName;
            dst.AssistMode = src.AssistMode;
            dst.AssistTargetKmh = src.AssistTargetKmh;
            dst.AssistChangedAt = src.AssistChangedAt;
            dst.Placing = src.Placing;
            dst.PlaceHasSpot = src.PlaceHasSpot;
            dst.PlaceValid = src.PlaceValid;
            dst.PlaceOnRoad = src.PlaceOnRoad;
            dst.PlaceRail = src.PlaceRail;
            dst.PlaceReason = src.PlaceReason;
            dst.PlaceYawOffset = src.PlaceYawOffset;
        }

        /// <summary>
        /// Tracks driving sessions independently of which UI panel is open so opening or
        /// closing the map/garage/settings never replays the HUD entrance. The transition
        /// progress advances once per frame; visual easing is applied when drawing.
        /// </summary>
        private void UpdateHudLifecycle(ModSettings s, HudData hud)
        {
            bool driving = hud != null && hud.Driving;
            bool animate = s == null || s.UiAnimations;
            if (!animate)
            {
                if (driving) CopyHudData(m_hudSnapshot, hud);
                m_hudAnimDir = 0;
                m_hudAnimP = driving ? 1f : 0f;
                m_hudWasDriving = driving;
            }
            else
            {
                bool transitioned = false;
                if (driving && !m_hudWasDriving)
                {
                    // Fresh session starts fully hidden; if we were already leaving, keep the
                    // current progress so an immediate re-entry reverses smoothly from where it is.
                    if (m_hudAnimDir >= 0) m_hudAnimP = 0f;
                    m_hudAnimDir = 1;
                    transitioned = true;
                }
                else if (!driving && m_hudWasDriving)
                {
                    if (m_hudAnimDir <= 0) m_hudAnimP = 1f;
                    m_hudAnimDir = -1;
                    transitioned = true;
                }
                if (driving) CopyHudData(m_hudSnapshot, hud);
                m_hudWasDriving = driving;

                if (m_hudAnimDir != 0 && !transitioned)
                {
                    float dur = m_hudAnimDir > 0 ? HudEnterDuration : HudExitDuration;
                    m_hudAnimP += (m_hudAnimDir > 0 ? 1f : -1f) * (m_animDt / Mathf.Max(0.01f, dur));
                    if (m_hudAnimP >= 1f)
                    {
                        m_hudAnimP = 1f;
                        m_hudAnimDir = 0;
                    }
                    else if (m_hudAnimP <= 0f)
                    {
                        m_hudAnimP = 0f;
                        m_hudAnimDir = 0;
                    }
                }
            }

            // Cache the eased visual state once for this frame. When the global motion toggle
            // is off, the progress is snapped to 0/1 so this still yields instant on/off.
            float vis = TabEaseOut(m_hudAnimP);
            bool fly = s == null || s.HudFlyInAnim;
            m_hudFrameAlpha = fly ? 1f : vis;
            m_hudFrameFlyHidden = fly ? 1f - vis : 0f;
        }

        private void UpdatePlacementHintAnim(bool placingNow, HudData hud)
        {
            if (placingNow)
            {
                CopyPlacementHint(m_placeHintSnapshot, hud);
                if (!m_placeActive)
                {
                    // Fresh placement session: start fully transparent so every entry fades in.
                    m_placeAnim.V = 0f;
                    m_placeAnim.Frame = -1;
                    m_placeAnimNow = 0f;
                }
                m_placeActive = true;
                m_placeFadeActive = false;
                m_placeAnimNow = StepSmooth(ref m_placeAnim, 1f, AnimPlaceTau);
                return;
            }

            if (m_placeActive)
            {
                m_placeActive = false;
                if (m_animEnabled && m_placeAnimNow > 0.002f)
                {
                    m_placeFadeActive = true;
                    m_placeFadeStart = Time.unscaledTime;
                    m_placeFadeFrom = m_placeAnimNow;
                }
                else
                {
                    m_placeFadeActive = false;
                    m_placeAnim.V = 0f;
                    m_placeAnim.Frame = -1;
                    m_placeAnimNow = 0f;
                }
            }

            if (m_placeFadeActive)
            {
                if (!m_animEnabled)
                {
                    m_placeFadeActive = false;
                    m_placeAnimNow = 0f;
                    m_placeAnim.V = 0f;
                    m_placeAnim.Frame = -1;
                    return;
                }
                float u = Mathf.Clamp01((Time.unscaledTime - m_placeFadeStart) / PlaceCloseDuration);
                if (u >= 1f)
                {
                    m_placeFadeActive = false;
                    m_placeAnimNow = 0f;
                    m_placeAnim.V = 0f;
                    m_placeAnim.Frame = -1;
                }
                else
                {
                    m_placeAnimNow = m_placeFadeFrom * (1f - PanelSmooth01(u));
                    if (m_placeAnimNow <= 0.002f)
                    {
                        m_placeFadeActive = false;
                        m_placeAnimNow = 0f;
                        m_placeAnim.V = 0f;
                        m_placeAnim.Frame = -1;
                    }
                }
            }
            else if (!placingNow)
            {
                m_placeAnim.V = 0f;
                m_placeAnim.Frame = -1;
                m_placeAnimNow = 0f;
            }
        }

        // ------------------------------------------------------------ UI motion helpers
        private float StepSmooth(ref SmoothVal st, float target, float tau)
        {
            if (!m_animEnabled)
            {
                st.V = target;
                st.Frame = m_animFrame;
                return target;
            }
            if (st.V == target) return target;
            if (st.Frame != m_animFrame)
            {
                st.Frame = m_animFrame;
                float k = 1f - Mathf.Exp(-m_animDt / Mathf.Max(0.008f, tau));
                st.V = Mathf.Lerp(st.V, target, k);
                if (Mathf.Abs(st.V - target) < 0.0025f) st.V = target;
            }
            return st.V;
        }

        private float StepHover(int key, bool hover, float tau)
        {
            if (!m_animEnabled)
            {
                float t = hover ? 1f : 0f;
                SmoothVal old;
                if (m_hoverAnims.TryGetValue(key, out old))
                {
                    old.V = t;
                    old.Frame = m_animFrame;
                    m_hoverAnims[key] = old;
                }
                return t;
            }
            float target = hover ? 1f : 0f;
            SmoothVal st;
            if (!m_hoverAnims.TryGetValue(key, out st))
            {
                if (!hover) return 0f;
                st.V = 0f;
                st.Frame = -1;
            }
            else if (st.V == target)
            {
                return target;
            }
            float v = StepSmooth(ref st, target, tau);
            m_hoverAnims[key] = st;
            return v;
        }

        private float StepKeyed(int key, float target, float tau, bool startAtTarget = false)
        {
            SmoothVal st;
            if (!m_hoverAnims.TryGetValue(key, out st))
            {
                st.V = startAtTarget ? target : 0f;
                st.Frame = -1;
                float init = StepSmooth(ref st, target, tau);
                m_hoverAnims[key] = st;
                return init;
            }
            if (st.V == target) return target;
            float v = StepSmooth(ref st, target, tau);
            m_hoverAnims[key] = st;
            return v;
        }

        private void RestartPanelIntro(bool preserveBackdrop = false)
        {
            // Switching between panels (or reopening while the dimmer is still fading out)
            // keeps the current backdrop state, so the screen never flashes bright mid-switch.
            if (!preserveBackdrop)
            {
                m_panelAnim.V = 0f;
                m_panelAnim.Frame = -1;
                m_panelAnimNow = 0f;
            }
            m_scrollAnim.V = 0f;
            m_scrollAnim.Frame = -1;
            m_searchHoverAnim.V = 0f;
            m_searchHoverAnim.Frame = -1;
            m_searchFocusAnim.V = 0f;
            m_searchFocusAnim.Frame = -1;
            m_hoverAnims.Clear();
        }

        private static int RectKey(Rect r, string label, int salt)
        {
            unchecked
            {
                int h = salt;
                h = h * 397 ^ (int)(r.x * 4f);
                h = h * 397 ^ (int)(r.y * 4f);
                h = h * 397 ^ (int)(r.width * 4f);
                h = h * 397 ^ (int)(r.height * 4f);
                h = h * 397 ^ (label != null ? label.GetHashCode() : 0);
                return h;
            }
        }

        private void DrawBgTex(Rect r, GUIStyle style, Texture2D tex, float alpha)
        {
            if (style == null || tex == null || alpha <= 0.001f) return;
            Texture2D oldBg = style.normal.background;
            Color oldCol = GUI.color;
            style.normal.background = tex;
            GUI.color = PageColor(1f, 1f, 1f, Mathf.Clamp01(alpha));
            style.Draw(r, GUIContent.none, false, false, false, false);
            GUI.color = oldCol;
            style.normal.background = oldBg;
        }

        // True when a button's base texture is fully opaque, so hover/press layers can be
// cross-faded on top without the control turning see-through mid-transition.
        private bool StyleOpaque(GUIStyle style)
        {
            if (style == null) return false;
            bool v;
            if (m_styleOpaque.TryGetValue(style, out v)) return v;
            Texture2D t = style.normal.background;
            v = false;
            if (t != null)
            {
                try
                {
                    Color c = t.GetPixel(t.width / 2, t.height / 2);
                    v = c.a > 0.98f;
                }
                catch { }
            }
            m_styleOpaque[style] = v;
            return v;
        }

        private const float ClickMoveTolerance = 10f;

        /// <summary>
        /// Press/release click handling for panel controls. Unlike GUI.Button this does not depend
        /// on GUIUtility.hotControl or on OnGUI control IDs staying identical between MouseDown
        /// and MouseUp, so focus changes from the search field, conditional controls or the small
        /// panel-open slide can never swallow the first click. A press still activates on release
        /// when the pointer stayed within ClickMoveTolerance GUI units of where it went down.
        /// </summary>
        private bool ClickRegion(Rect r, int key)
        {
            if (m_pageDrawOnly) return false;
            Event e = Event.current;
            if (e == null) return false;
            EventType raw = e.rawType;
            if (raw == EventType.MouseDown)
            {
                if (e.button == 0 && !m_hasActivePress && r.Contains(e.mousePosition))
                {
                    m_hasActivePress = true;
                    m_activePressKey = key;
                    m_activePressPos = e.mousePosition;
                    e.Use();
                }
                return false;
            }
            if (raw == EventType.MouseUp)
            {
                if (e.button != 0 || !m_hasActivePress || m_activePressKey != key) return false;
                Vector2 d = e.mousePosition - m_activePressPos;
                bool accepted = r.Contains(e.mousePosition) || d.sqrMagnitude <= ClickMoveTolerance * ClickMoveTolerance;
                ResetActivePress();
                e.Use();
                return accepted;
            }
            return false;
        }

        private bool AnimButton(Rect r, string label, GUIStyle style, int clickId = 0)
        {
            int pressKey = clickId != 0
                ? clickId
                : unchecked(0x1B873593 ^ (label ?? "").GetHashCode() ^ (int)(r.x * 4f) ^ ((int)(r.width * 4f) << 8));
            bool clicked = ClickRegion(r, pressKey);
            Event e = Event.current;
            bool hover = !m_pageDrawOnly && e != null && r.Contains(e.mousePosition);
            bool pressActive = m_hasActivePress && m_activePressKey == pressKey;
            bool pressed = pressActive || (!m_hasActivePress && hover && Input.GetMouseButton(0));
            int key = RectKey(r, label, 0x1B873593);
            float hv = StepHover(key, hover, AnimHoverTau);
            float pv = StepHover(key ^ 0x5BD1E995, pressed, AnimPressTau);
            Color oldCol = GUI.color;
            float hoverA = hv * (1f - pv);
            if (StyleOpaque(style))
            {
                // Opaque fills: keep the base fully opaque and lay the hover/press colours
                // on top (pure colour cross-fade, no see-through dip mid-transition).
                style.Draw(r, GUIContent.none, false, false, false, false);
                if (style.hover.background != null && hv > 0.002f) DrawBgTex(r, style, style.hover.background, hv);
                if (style.active.background != null && pv > 0.002f) DrawBgTex(r, style, style.active.background, pv);
            }
            else
            {
                float baseA = Mathf.Clamp01(1f - Mathf.Max(hv, pv));
                if (baseA > 0.002f)
                {
                    GUI.color = PageColor(1f, 1f, 1f, baseA);
                    style.Draw(r, GUIContent.none, false, false, false, false);
                    GUI.color = oldCol;
                }
                if (style.hover.background != null && hoverA > 0.002f) DrawBgTex(r, style, style.hover.background, hoverA);
                if (style.active.background != null && pv > 0.002f) DrawBgTex(r, style, style.active.background, pv);
            }
            GUI.color = oldCol;
            if (!string.IsNullOrEmpty(label))
            {
                Texture2D oldBg = style.normal.background;
                style.normal.background = null;
                // Unity's MiddleCenter centres the font's em/line box, while CJK ink in
                // Microsoft YaHei UI sits lower inside that box. Lift the label rect by a
                // small optical amount so 12 px and 13 px button text reads dead-centre.
                float lift = style.fontSize >= 13 ? 2.9f : 1.6f;
                GUI.Label(new Rect(r.x, r.y - lift, r.width, r.height), label, style);
                style.normal.background = oldBg;
            }
            return clicked;
        }

        private void DrawDimBackdrop()
        {
            float a = Mathf.Clamp01(m_panelAnimNow);
            if (a <= 0.001f) return;
            Color old = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, a);
            GUI.DrawTexture(new Rect(0f, 0f, m_vw, m_vh), m_texDim, ScaleMode.StretchToFill, true);
            GUI.color = old;
        }

        private float PanelSlideOffset()
        {
            return (1f - Mathf.Clamp01(m_panelAnimNow)) * 6f;
        }

        private void DrawPanelPage(ModSettings s, int kind, float px, float py, float pw, float ph,
            float dy, float alpha, Rect clip)
        {
            Color oldColor = GUI.color;
            Color oldContent = GUI.contentColor;
            float oldAlpha = m_pageAlpha;
            bool oldDrawOnly = m_pageDrawOnly;
            bool oldOverride = m_pageFrameOverride;
            Rect oldFrame = m_pageFrame;
            m_pageAlpha = alpha;
            m_pageDrawOnly = true;
            m_pageFrameOverride = true;
            GUI.BeginClip(clip);
            try
            {
                // BeginClip rebases the GUI origin to clip.min; shift the frame back so all
                // existing absolute-coordinate layout code lands at the same screen spot.
                m_pageFrame = new Rect(px - clip.x, py - clip.y + dy, pw, ph);
                GUI.color = new Color(1f, 1f, 1f, alpha);
                GUI.contentColor = Color.white;
                if (kind == PanelKindGarage) DrawGarage(s);
                else DrawSettings(s);
            }
            finally
            {
                GUI.EndClip();
                GUI.color = oldColor;
                GUI.contentColor = oldContent;
                m_pageAlpha = oldAlpha;
                m_pageDrawOnly = oldDrawOnly;
                m_pageFrameOverride = oldOverride;
                m_pageFrame = oldFrame;
            }
        }

        private void DrawPanelSwap(ModSettings s)
        {
            float u = Mathf.Clamp01((Time.unscaledTime - m_swapStart) / PanelSwapDuration);
            int from = m_swapFrom, to = m_swapTo;
            Color oldColor = GUI.color;
            Color oldContent = GUI.contentColor;
            try
            {
                GUI.color = Color.white;
                GUI.contentColor = Color.white;
                DrawDimBackdrop();

                float pw = PanelWidthFor(m_vw);
                float hFrom = PanelHeightFor(from, m_vh);
                float hTo = PanelHeightFor(to, m_vh);
                float ph = Mathf.Lerp(hFrom, hTo, TabEaseOut(u));
                float px = (m_vw - pw) * 0.5f;
                float py = (m_vh - ph) * 0.5f + PanelSlideOffset();
                DrawWindowFrameBox(px, py, pw, ph);

                // Outgoing page slides down and fades; incoming starts above and settles down.
                float pOut = Mathf.Clamp01(u / PanelSwapOutEnd);
                float pIn = Mathf.Clamp01((u - PanelSwapInStart) / (1f - PanelSwapInStart));
                float aOut = 1f - PanelSmooth01(pOut);
                float aIn = PanelSmooth01(pIn);
                float offOut = PanelSwapShift * TabEaseOut(pOut);
                float offIn = -PanelSwapShift * (1f - TabEaseOut(pIn));

                Rect clip = new Rect(px + 2f, py + 24f, pw - 4f, Mathf.Max(8f, ph - 26f));
                if (aOut > 0.002f) DrawPanelPage(s, from, px, py, pw, ph, offOut, aOut, clip);
                if (aIn > 0.002f) DrawPanelPage(s, to, px, py, pw, ph, offIn, aIn, clip);

                // Fixed shell header sits above the sliding pages.
                DrawWindowBrand(px, py);
                bool oldDrawOnly = m_pageDrawOnly;
                m_pageDrawOnly = true;
                try { DrawWindowCloseButton(px, py, pw); }
                finally { m_pageDrawOnly = oldDrawOnly; }
            }
            finally
            {
                GUI.color = oldColor;
                GUI.contentColor = oldContent;
            }
            if (u >= 1f) CancelPanelSwap();
        }

        private void DrawPanelClose(ModSettings s, float closeAlpha)
        {
            if (!m_closeActive) return;
            if (m_closeKind == PanelKindMap)
            {
                DrawMapClose(s, closeAlpha);
                return;
            }
            if (m_closeKind != PanelKindGarage && m_closeKind != PanelKindSettings) return;

            int kind = m_closeKind;
            float pw = PanelWidthFor(m_vw);
            float ph = PanelHeightFor(kind, m_vh);
            float px = (m_vw - pw) * 0.5f;
            float dy = PanelCloseShift * (1f - Mathf.Min(Mathf.Clamp01(closeAlpha), Mathf.Clamp01(m_closeFromBackdrop)));
            float py = (m_vh - ph) * 0.5f + dy;

            Color oldColor = GUI.color;
            Color oldContent = GUI.contentColor;
            float oldPageAlpha = m_pageAlpha;
            bool oldDrawOnly = m_pageDrawOnly;
            bool oldOverride = m_pageFrameOverride;
            Rect oldFrame = m_pageFrame;
            try
            {
                m_pageAlpha = closeAlpha;
                m_pageDrawOnly = true;
                GUI.color = new Color(1f, 1f, 1f, closeAlpha);
                GUI.contentColor = Color.white;
                DrawDimBackdrop();
                DrawWindowFrameBox(px, py, pw, ph);
                Rect clip = new Rect(px + 2f, py + 24f, pw - 4f, Mathf.Max(8f, ph - 26f));
                DrawPanelPage(s, kind, px, py, pw, ph, 0f, closeAlpha, clip);
                // Keep the fixed shell header above the fading page, matching DrawPanelSwap.
                DrawWindowBrand(px, py);
                DrawWindowCloseButton(px, py, pw);
            }
            finally
            {
                GUI.color = oldColor;
                GUI.contentColor = oldContent;
                m_pageAlpha = oldPageAlpha;
                m_pageDrawOnly = oldDrawOnly;
                m_pageFrameOverride = oldOverride;
                m_pageFrame = oldFrame;
            }
        }

        private void DrawToast()
        {
            float now = Time.unscaledTime;
            if (string.IsNullOrEmpty(m_toast) || now > m_toastUntil) return;
            float outA = Mathf.Clamp01((m_toastUntil - now) / 0.20f);
            float alpha = outA;
            float ty = 18f;
            if (m_animEnabled)
            {
                float t = Mathf.Clamp01((now - m_toastStart) / 0.16f);
                float inv = 1f - t;
                float e = 1f - inv * inv * inv;
                alpha = Mathf.Min(e, outA);
                ty = 18f + (1f - e) * 6f;
            }
            if (alpha <= 0.002f) return;
            float w = Mathf.Min(m_vw - 40f, Mathf.Max(150f, m_toastStyle.CalcSize(new GUIContent(m_toast)).x + 52f));
            Rect r = new Rect((m_vw - w) * 0.5f, ty, w, 34f);
            Color old = GUI.color;
            // One alpha for shadow, surface, accent bar, icon and label so the whole card fades out together.
            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.Box(new Rect(r.x - 7f, r.y - 3f, w + 14f, r.height + 10f), GUIContent.none, m_boxShadow);
            GUI.Box(r, GUIContent.none, m_boxHud);
            GUI.DrawTexture(new Rect(r.x, r.y + 4f, 3f, r.height - 8f), m_texAccent);
            GUI.color = new Color(0.286f, 0.776f, 0.933f, alpha);
            GUI.DrawTexture(new Rect(r.x + 13f, r.y + 11f, 12f, 12f), m_iconCheck, ScaleMode.ScaleToFit, true);
            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.Label(new Rect(r.x + 31f, r.y, w - 38f, r.height), m_toast, m_toastStyle);
            GUI.color = old;
        }

        // Secondary footer buttons with the supplied Material Symbols icon to the left of the label.
        private float IconButtonWidth(string label, Texture2D icon, GUIStyle buttonStyle)
        {
            float w = buttonStyle.CalcSize(new GUIContent(label)).x + 28f;
            if (icon != null) w += 24f;
            return w;
        }

        private bool DrawIconButton(Rect r, Texture2D icon, string label, GUIStyle buttonStyle)
        {
            bool clicked = AnimButton(r, "", buttonStyle, 200);
            const float iconSize = 18f;
            const float gap = 6f;
            float lw = m_btnLabel.CalcSize(new GUIContent(label)).x;
            float cw = (icon != null ? iconSize + gap : 0f) + lw;
            float x = r.x + (r.width - cw) * 0.5f;
            if (icon != null)
            {
                Color old = GUI.color;
                GUI.color = PageColor(1f, 1f, 1f, 0.94f);
                GUI.DrawTexture(new Rect(x, r.y + (r.height - iconSize) * 0.5f, iconSize, iconSize), icon, ScaleMode.ScaleToFit, true);
                GUI.color = old;
                x += iconSize + gap;
            }
            GUI.Label(new Rect(x, r.y, lw + 2f, r.height), label, m_btnLabel);
            return clicked;
        }

        // ------------------------------------------------------------ Spawn placement overlay
        private void DrawPlacementHint(ModSettings s, HudData h)
        {
            string title = h.PlaceRail
                ? I18n.T("选点召唤（轨道）· 左键确认 · Esc / 右键取消 · Q / E 掉头",
                         "Place rail vehicle · LMB confirm · Esc / RMB cancel · Q / E flip")
                : I18n.T("选点召唤 · 左键确认 · Esc / 右键取消 · Q / E 旋转车头",
                         "Place vehicle · LMB confirm · Esc / RMB cancel · Q / E rotate");
            string status;
            Color statusCol;
            if (h.PlaceReason == 4)
            {
                status = I18n.T("视角太远 · 请拉近视角后再放置", "View too far · zoom in to place");
                statusCol = new Color(0.898f, 0.647f, 0.294f, 1f); // HUD amber #E5A54B
            }
            else if (!h.PlaceHasSpot)
            {
                status = h.PlaceRail
                    ? I18n.T("把鼠标移到轨道或轨道道路附近选择位置", "Move the mouse near a rail line or tram road")
                    : I18n.T("把鼠标移到道路或地面上选择位置", "Move the mouse onto a road or the ground");
                statusCol = new Color(0.722f, 0.788f, 0.824f, 1f); // textSoft
            }
            else if (!h.PlaceValid)
            {
                if (h.PlaceReason == 5) status = I18n.T("此处附近没有可用的轨道", "No matching track nearby");
                else if (h.PlaceReason == 1) status = I18n.T("此处无法召唤：水面", "Cannot spawn here: water");
                else if (h.PlaceReason == 2) status = I18n.T("此处无法召唤：建筑物", "Cannot spawn here: building");
                else status = I18n.T("此处无法召唤", "Cannot spawn here");
                statusCol = new Color(0.816f, 0.396f, 0.345f, 1f); // HUD red #D06558
            }
            else if (h.PlaceRail)
            {
                status = I18n.T("轨道 · 自动吸附轨道中心线（整列编组）", "Track · snapping to rail centreline (full consist)");
                statusCol = new Color(0.286f, 0.776f, 0.933f, 1f); // HUD accent #49C6EE
            }
            else if (h.PlaceOnRoad)
            {
                status = I18n.T("道路 · 自动吸附车道中心", "Road · snapping to lane centre");
                statusCol = new Color(0.286f, 0.776f, 0.933f, 1f); // HUD accent #49C6EE
            }
            else
            {
                status = I18n.T("地面", "Ground");
                statusCol = new Color(108f / 255f, 184f / 255f, 112f / 255f, 1f); // HUD status green
            }
            string yaw = h.PlaceRail
                ? (Mathf.Abs(Mathf.DeltaAngle(h.PlaceYawOffset, 0f)) > 90f ? I18n.T("方向 反向", "Direction reversed") : I18n.T("方向 正向", "Direction forward"))
                : string.Format(I18n.T("车头 {0:+0;-0;0}°", "Heading {0:+0;-0;0}°"), h.PlaceYawOffset);
            float alpha = Mathf.Clamp01(m_placeAnimNow);
            if (alpha <= 0.002f) return;

            float w = Mathf.Min(m_vw - 40f, 520f);
            float ph = 66f;
            // Keep clear of the vanilla bottom toolbar (roughly ~60 design units tall):
            // bottom edge sits 104 units above the screen bottom.
            float rx = (m_vw - w) * 0.5f, ry = m_vh - 170f;
            Color old = GUI.color;
            // One alpha for shadow, surface, accent bar, dot and labels so the card fades in together.
            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.Box(new Rect(rx - 7f, ry - 3f, w + 14f, ph + 12f), GUIContent.none, m_boxShadow);
            GUI.Box(new Rect(rx, ry, w, ph), GUIContent.none, m_boxHud);
            GUI.DrawTexture(new Rect(rx, ry + 4f, 3f, ph - 8f), m_texAccent);
            GUI.Label(new Rect(rx + 22f, ry + 7f, w - 44f, 18f), title, m_placeTitle);
            DrawDot(rx + 22f, ry + 42f, 7f, new Color(statusCol.r, statusCol.g, statusCol.b, statusCol.a * alpha));
            GUI.Label(new Rect(rx + 36f, ry + 29f, w - 190f, 30f), status, m_placeStatus);
            GUI.Label(new Rect(rx + w - 166f, ry + 29f, 146f, 30f), yaw, m_placeYaw);
            GUI.color = old;
        }

        // ------------------------------------------------------------ HUD
        private void DrawHud(ModSettings s, HudData h, bool exiting)
        {
            if (s.HideHud || m_hudFrameAlpha <= 0.002f) return;
            float prevHudAlpha = m_hudAlpha;
            float prevHudFlyHidden = m_hudFlyHidden;
            bool prevHudExiting = m_hudExiting;
            Color prevGui = GUI.color;
            m_hudAlpha = m_hudFrameAlpha;
            m_hudFlyHidden = m_hudFrameFlyHidden;
            m_hudExiting = exiting;
            GUI.color = new Color(1f, 1f, 1f, m_hudAlpha);
            try
            {
                DrawHudCore(s, h);
            }
            finally
            {
                GUI.color = prevGui;
                m_hudAlpha = prevHudAlpha;
                m_hudFlyHidden = prevHudFlyHidden;
                m_hudExiting = prevHudExiting;
            }
        }

        private void DrawHudCore(ModSettings s, HudData h)
        {
            Color old = GUI.color;
            // Fully slid out (first entry frame): the speed/minimap panels are off-screen and
            // DrawNavigation would early-out anyway, so only the fixed shortcut strip remains.
            if (m_hudFlyHidden > 0.999f)
            {
                DrawHudShortcutStrip(s, h, old);
                return;
            }

            DrawNavigation(s, h);

            float pw = 318f, ph = 124f;
            float px = m_vw - 16f - pw + m_hudFlyHidden * (pw + 40f);
            float py = m_vh - 26f - 12f - ph;
            GUI.color = new Color(1f, 1f, 1f, m_hudAlpha);
            GUI.Box(new Rect(px, py, pw, ph), GUIContent.none, m_boxHudShadow);
            // Same glass surface as the settings/garage panels, dialled a bit more see-through
            // so the road stays visible behind the driving readout.
            GUI.color = new Color(1f, 1f, 1f, 0.72f * m_hudAlpha);
            GUI.Box(new Rect(px, py, pw, ph), GUIContent.none, m_boxWindow);
            GUI.color = new Color(1f, 1f, 1f, m_hudAlpha);

            // Speed assist status pill, tucked above the speed card's right edge.
            float now = Time.unscaledTime;
            if (h.AssistMode != 0)
            {
                float assistFade = StepSmooth(ref m_assistFade, 1f, AnimHoverTau);
                int assistTarget = Mathf.RoundToInt(h.AssistTargetKmh);
                if (h.AssistMode != m_hudAssistModeCache || assistTarget != m_hudAssistTargetCache)
                {
                    m_hudAssistModeCache = h.AssistMode;
                    m_hudAssistTargetCache = assistTarget;
                    m_hudAssistTextCache = h.AssistMode == 1
                        ? string.Format(I18n.T("巡航 {0:0} km/h", "CRUISE {0:0} km/h"), h.AssistTargetKmh)
                        : string.Format(I18n.T("限速 {0:0} km/h", "LIMIT {0:0} km/h"), h.AssistTargetKmh);
                    m_hudAssistPillW = Mathf.Max(132f,
                        m_assistText.CalcSize(new GUIContent(m_hudAssistTextCache)).x + 38f);
                }
                float pulse = Mathf.Clamp01(1f - (now - h.AssistChangedAt) / 0.26f);
                pulse *= pulse;
                float pillW = m_hudAssistPillW, pillH = 24f;
                float pillX = px + pw - pillW;
                float pillY = py - 30f - 3.5f * pulse;
                Color pc = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, assistFade * m_hudAlpha);
                GUI.Box(new Rect(pillX, pillY, pillW, pillH), GUIContent.none,
                    h.AssistMode == 1 ? m_boxAssistCruise : m_boxAssistLimit);
                Color tint = h.AssistMode == 1
                    ? new Color(0.50f, 0.83f, 0.97f, 1f)
                    : new Color(0.95f, 0.72f, 0.38f, 1f);
                GUI.color = new Color(tint.r, tint.g, tint.b, assistFade * m_hudAlpha);
                GUI.DrawTexture(new Rect(pillX + 12f, pillY + 9f, 6f, 6f), m_texDot, ScaleMode.StretchToFill, true);
                GUI.Label(new Rect(pillX + 24f, pillY, pillW - 33f, pillH), m_hudAssistTextCache, m_assistText);
                GUI.color = pc;
            }
            else
            {
                m_assistFade.V = 0f;
                m_assistFade.Frame = -1;
            }

            float speedVal = Mathf.Abs(h.SpeedKmh);
            int speedTarget = Mathf.RoundToInt(speedVal);
            StepHudRoll(ref m_speedVisual, ref m_speedLastTime, now, speedTarget, s.SpeedNumberAnim);
            DrawSpeedNumber(new Rect(px + 18f, py + 6f, 150f, 66f), m_speedVisual);
            GUI.Label(new Rect(px + 136f, py + 43f, 58f, 18f), "km/h", m_unit);

            // vertical divider
            GUI.DrawTexture(new Rect(px + 195f, py + 14f, 1f, 58f), m_texHairline);

            // Gear — plain type, no box
            float gcx = (px + 195f + px + pw - 14f) * 0.5f;
            GUI.Label(new Rect(gcx - 60f, py + 12f, 120f, 16f), I18n.T("挡位", "GEAR"), m_gearLabel);
            int gearTarget = GearOrder(h.GearText);
            StepHudRoll(ref m_gearVisual, ref m_gearLastTime, now, gearTarget, s.GearNumberAnim);
            DrawGearNumber(new Rect(gcx - 60f, py + 31f, 120f, 34f), m_gearVisual);

            // RPM line
            float rx0 = px + 20f, rx1 = px + pw - 20f;
            float ry = py + 84f;
            string rpmTxt;
            int rpmInt = Mathf.RoundToInt(h.Rpm);
            if (rpmInt != m_hudRpmCache)
            {
                m_hudRpmCache = rpmInt;
                m_hudRpmText = rpmInt + " RPM";
            }
            rpmTxt = m_hudRpmText;
            GUI.Label(new Rect(rx1 - 110f, ry - 21f, 110f, 14f), rpmTxt, m_rpmText);
            float rpmMax = Mathf.Max(1f, h.RedlineRpm);
            float rt = Mathf.Clamp01((h.Rpm - h.IdleRpm * 0.5f) / Mathf.Max(1f, rpmMax - h.IdleRpm * 0.5f));
            Color oc = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.13f * m_hudAlpha);
            GUI.DrawTexture(new Rect(rx0, ry, rx1 - rx0, 3f), m_texWhite);
            if (rt > 0.004f)
            {
                GUI.color = new Color(0.286f, 0.776f, 0.933f, m_hudAlpha);
                GUI.DrawTexture(new Rect(rx0, ry, Mathf.Max(2f, (rx1 - rx0) * rt), 3f), m_texWhite);
            }
            GUI.color = oc;

            // Status row — plain text, colored dots, no capsules
            float sy = py + 104f;
            string viewTxt = string.IsNullOrEmpty(h.ViewName) ? I18n.T("视角", "View") : h.ViewName;
            float sx = px + 20f;
            GUI.Label(new Rect(sx, sy - 8f, 150f, 16f), viewTxt, m_statusTxt);
            if (viewTxt != m_hudViewTextCache)
            {
                m_hudViewTextCache = viewTxt;
                m_hudViewWidth = m_statusTxt.CalcSize(new GUIContent(viewTxt)).x;
            }
            sx += Mathf.Min(150f, m_hudViewWidth) + 10f;

            if (h.Rail)
            {
                if (h.Handbrake)
                {
                    DrawDot(sx, sy - 3f, 6f, new Color(0.898f, 0.647f, 0.294f, 1f));
                    GUI.Label(new Rect(sx + 10f, sy - 8f, 140f, 16f), I18n.T("紧急制动", "EMERGENCY BRAKE"), m_statusTxt);
                }
            }
            else
            {
                DrawDot(sx, sy - 3f, 6f, h.CollisionEnabled ? new Color(108f / 255f, 184f / 255f, 112f / 255f, 1f) : new Color(0.42f, 0.48f, 0.52f, 1f));
                string colText = h.CollisionEnabled ? I18n.T("碰撞 开", "Collision ON") : I18n.T("碰撞 关", "Collision OFF");
                GUI.Label(new Rect(sx + 10f, sy - 8f, 110f, 16f), colText, m_statusTxt);
                if (colText != m_hudColTextCache)
                {
                    m_hudColTextCache = colText;
                    m_hudColWidth = m_statusTxt.CalcSize(new GUIContent(colText)).x;
                }
                sx += 10f + m_hudColWidth + 10f;

                if (h.Handbrake || !h.OnRoad)
                {
                    string tag = h.Handbrake ? I18n.T("手刹", "HANDBRAKE") : I18n.T("越野", "Off-road");
                    if (sx + 30f < px + pw - 12f)
                    {
                        DrawDot(sx, sy - 3f, 6f, new Color(0.898f, 0.647f, 0.294f, 1f));
                        GUI.Label(new Rect(sx + 10f, sy - 8f, 90f, 16f), tag, m_statusTxt);
                    }
                }
            }

            // Bottom full-width hint strip (sits 26px above the bottom edge)
            DrawHudShortcutStrip(s, h, old);
            GUI.color = old;
        }

        private void DrawHudShortcutStrip(ModSettings s, HudData h, Color old)
        {
            if (!s.ShowShortcutHints) return;
            // In fly mode the strip stays fixed on entry and simply disappears on exit.
            if (m_hudExiting && s.HudFlyInAnim) return;
            float stripH = 26f;
            float sy0 = m_vh - stripH;
            GUI.color = new Color(36f / 255f, 45f / 255f, 49f / 255f, 0.74f * m_hudAlpha); // #242D31, slightly translucent
            GUI.DrawTexture(new Rect(0f, sy0, m_vw, stripH), m_texWhite);
            GUI.color = new Color(1f, 1f, 1f, 0.13f * m_hudAlpha);
            GUI.DrawTexture(new Rect(0f, sy0, m_vw, 1f), m_texWhite);
            GUI.color = old;
            SpacedText(16f, sy0, stripH, "CITY HORIZON", m_stripBrand, 1.45f);

            long hintKey = HudHintKey(s, h.UsingGamepad);
            if (hintKey != m_hudHintsKey)
            {
                m_hudHintsKey = hintKey;
                m_hudHintsCache = BuildHudHints(s, h.UsingGamepad);
            }
            GUI.Label(new Rect(170f, sy0, Mathf.Max(100f, m_vw - 340f), stripH), m_hudHintsCache, m_stripHint);
        }

        private static long HudHintKey(ModSettings s, bool gamepad)
        {
            long h = gamepad ? 1L : 0L;
            h = h * 2L + (I18n.IsChinese ? 1L : 0L);
            h = h * 31L + (int)GameKeys.Get(s, GameAction.Throttle);
            h = h * 31L + (int)GameKeys.Get(s, GameAction.SteerLeft);
            h = h * 31L + (int)GameKeys.Get(s, GameAction.Brake);
            h = h * 31L + (int)GameKeys.Get(s, GameAction.SteerRight);
            h = h * 31L + (int)GameKeys.Get(s, GameAction.Handbrake);
            h = h * 31L + (int)GameKeys.Get(s, GameAction.CycleCamera);
            h = h * 31L + (int)GameKeys.Get(s, GameAction.ExitVehicle);
            h = h * 31L + (int)GameKeys.Get(s, GameAction.Map);
            h = h * 31L + (int)GameKeys.Get(s, GameAction.ToggleCruise);
            h = h * 31L + (int)GameKeys.Get(s, GameAction.ToggleSpeedLimit);
            return h;
        }

        private static string BuildHudHints(ModSettings s, bool gamepad)
        {
            if (gamepad)
                return I18n.T("左摇杆 转向 · RT 油门 · LT 刹车 · A 手刹 · B 视角 · LB 定速巡航 · RB 速度上限 · Y 下车",
                              "LS Steer · RT Throttle · LT Brake · A Handbrake · B View · LB Cruise · RB Speed limit · Y Exit");
            string kDrive = string.Format("{0}/{1}/{2}/{3}",
                GameKeys.Display(GameKeys.Get(s, GameAction.Throttle)),
                GameKeys.Display(GameKeys.Get(s, GameAction.SteerLeft)),
                GameKeys.Display(GameKeys.Get(s, GameAction.Brake)),
                GameKeys.Display(GameKeys.Get(s, GameAction.SteerRight)));
            return string.Format(I18n.T("{0} 驾驶 · {1} 手刹 · 右键环视 · {2} 视角 · {7} 定速巡航 · {8} 速度上限 · {5} 退出 · {6} 地图",
                                        "{0} Drive · {1} Handbrake · RMB Look · {2} View · {7} Cruise · {8} Speed limit · {5} Exit · {6} Map"),
                kDrive,
                GameKeys.Display(GameKeys.Get(s, GameAction.Handbrake)),
                GameKeys.Display(GameKeys.Get(s, GameAction.CycleCamera)),
                GameKeys.Display(GameKeys.Get(s, GameAction.ResetVehicle)),
                GameKeys.Display(GameKeys.Get(s, GameAction.ToggleCollision)),
                GameKeys.Display(GameKeys.Get(s, GameAction.ExitVehicle)),
                GameKeys.Display(GameKeys.Get(s, GameAction.Map)),
                GameKeys.Display(GameKeys.Get(s, GameAction.ToggleCruise)),
                GameKeys.Display(GameKeys.Get(s, GameAction.ToggleSpeedLimit)));
        }

        /// <summary>
        /// Advances a HUD ticker toward its integer target. Exponential smoothing keeps rapid
        /// 1 km/h (or shift) steps continuous instead of restarting a fixed-duration tween.
        /// Disabling the animation snaps straight to the target and resets the clock so turning
        /// it back on mid-drive starts settled.
        /// </summary>
        private static void StepHudRoll(ref float visual, ref float lastTime, float now, int target, bool animate)
        {
            if (!animate)
            {
                visual = target;
                lastTime = -1f;
                return;
            }
            float dt = now - lastTime;
            if (lastTime < 0f || dt > 0.25f || dt < 0f)
            {
                // First HUD frame (or returning after a pause/panel): start settled, no stale roll.
                visual = target;
                lastTime = now;
                return;
            }
            if (dt > 0f)
            {
                float k = 1f - Mathf.Exp(-dt / HudRollTau);
                visual = Mathf.Lerp(visual, target, k);
                if (Mathf.Abs(target - visual) < 0.002f) visual = target;
            }
            lastTime = now;
        }

        /// <summary>R = 0, D1 = 1, D2 = 2 ... so gear changes roll in a natural order.</summary>
        private static int GearOrder(string text)
        {
            if (string.IsNullOrEmpty(text)) return 1;
            text = text.Trim();
            if (text == "R") return 0;
            if (text.Length > 1 && (text[0] == 'D' || text[0] == 'd'))
            {
                int n = 0;
                for (int i = 1; i < text.Length; i++)
                {
                    char c = text[i];
                    if (c < '0' || c > '9') return 1;
                    n = n * 10 + (c - '0');
                }
                return n > 0 ? n : 1;
            }
            return 1;
        }

        private static string GearTextAt(int order)
        {
            return order <= 0 ? "R" : "D" + order;
        }

        private static int DigitCount(int n)
        {
            if (n < 0) n = -n;
            int c = 1;
            while (n >= 10)
            {
                n /= 10;
                c++;
            }
            return c;
        }

        /// <summary>Widest single-digit advance of a style, used as the fixed column width.</summary>
        private static float DigitAdvance(GUIStyle style, ref float cache)
        {
            if (cache > 0f) return cache;
            float w = 0f;
            for (int d = 0; d <= 9; d++)
            {
                float dw = style.CalcSize(new GUIContent(DigitGlyphs[d])).x;
                if (dw > w) w = dw;
            }
            cache = Mathf.Max(8f, Mathf.Ceil(w));
            return cache;
        }

        private float GearPrefixWidth()
        {
            if (m_gearPrefixW <= 0f)
                m_gearPrefixW = m_gearPrefix.CalcSize(new GUIContent("D")).x;
            return m_gearPrefixW;
        }

        /// <summary>
        /// Draws the speed as a per-digit masked vertical ticker: every decimal column has its
        /// own fixed cell, so 71 → 72 only rolls the ones digit while the tens digit stays put.
        /// Rolling digits follow the original direction — rising values slide downward (new
        /// digit enters from above, old leaves downward and fades), falling values reverse.
        /// A carry that changes the number of digits (9 → 10, 99 → 100) still rolls the whole
        /// string since every column shifts.
        /// </summary>
        private void DrawSpeedNumber(Rect baseRect, float visual)
        {
            visual = Mathf.Max(0f, visual);
            Rect clip = new Rect(baseRect.x - 6f, baseRect.y - 4f, baseRect.width + 6f, baseRect.height + 8f);
            Color oldColor = GUI.color;
            GUI.BeginClip(clip);
            try
            {
                int lo = Mathf.FloorToInt(visual);
                int hi = lo + 1;
                float f = visual - lo;
                float y0 = baseRect.y - clip.y;
                float x0 = baseRect.x - clip.x;

                if (DigitCount(lo) != DigitCount(hi))
                {
                    for (int i = 0; i < 2; i++)
                    {
                        int n = lo + i;
                        float dist = Mathf.Abs(visual - n);
                        if (dist >= 0.999f) continue;
                        float alpha = Mathf.SmoothStep(0f, 1f, 1f - dist);
                        if (alpha <= 0.002f) continue;
                        GUI.color = new Color(1f, 1f, 1f, alpha * m_hudAlpha);
                        GUI.Label(new Rect(x0, y0 + (visual - n) * SpeedSlidePx, baseRect.width, baseRect.height), n.ToString(), m_speed);
                    }
                    return;
                }

                int digits = DigitCount(lo);
                float adv = DigitAdvance(m_speedDigit, ref m_speedDigitAdv);
                float aOld = Mathf.SmoothStep(0f, 1f, 1f - f);
                float aNew = Mathf.SmoothStep(0f, 1f, f);
                int div = 1;
                for (int k = 0; k < digits; k++) // k = 0 is the ones column
                {
                    int oldD = (lo / div) % 10;
                    int newD = (hi / div) % 10;
                    float colX = x0 + (digits - 1 - k) * adv;
                    div *= 10;

                    if (oldD == newD)
                    {
                        GUI.color = new Color(1f, 1f, 1f, m_hudAlpha);
                        GUI.Label(new Rect(colX, y0, adv, baseRect.height), DigitGlyphs[oldD], m_speedDigit);
                        continue;
                    }
                    if (aOld > 0.002f)
                    {
                        GUI.color = new Color(1f, 1f, 1f, aOld * m_hudAlpha);
                        GUI.Label(new Rect(colX, y0 + f * SpeedSlidePx, adv, baseRect.height), DigitGlyphs[oldD], m_speedDigit);
                    }
                    if (aNew > 0.002f)
                    {
                        GUI.color = new Color(1f, 1f, 1f, aNew * m_hudAlpha);
                        GUI.Label(new Rect(colX, y0 - (1f - f) * SpeedSlidePx, adv, baseRect.height), DigitGlyphs[newD], m_speedDigit);
                    }
                }
            }
            finally
            {
                GUI.EndClip();
                GUI.color = oldColor;
            }
        }

        /// <summary>
        /// Same masked ticker for the gear readout. In the D1…D9 range the "D" prefix is fixed
        /// and only the digit rolls (D2 → D3 just swaps 2 for 3); transitions involving R or a
        /// digit-count change fall back to rolling the whole label.
        /// </summary>
        private void DrawGearNumber(Rect baseRect, float visual)
        {
            visual = Mathf.Max(0f, visual);
            Rect clip = new Rect(baseRect.x, baseRect.y - 2f, baseRect.width, baseRect.height + 2f);
            Color oldColor = GUI.color;
            GUI.BeginClip(clip);
            try
            {
                int lo = Mathf.FloorToInt(visual);
                int hi = lo + 1;
                float f = visual - lo;
                float y0 = baseRect.y - clip.y;

                bool digitwise = lo >= 1 && hi >= 1 && DigitCount(lo) == DigitCount(hi);
                if (!digitwise)
                {
                    for (int i = 0; i < 2; i++)
                    {
                        int n = lo + i;
                        float dist = Mathf.Abs(visual - n);
                        if (dist >= 0.999f) continue;
                        float alpha = Mathf.SmoothStep(0f, 1f, 1f - dist);
                        if (alpha <= 0.002f) continue;
                        float dy = (visual - n) * GearSlidePx;
                        GUI.color = new Color(1f, 1f, 1f, alpha * m_hudAlpha);
                        GUI.Label(new Rect(baseRect.x - clip.x, y0 + dy, baseRect.width, baseRect.height), GearTextAt(n), m_gear);
                    }
                    return;
                }

                float adv = DigitAdvance(m_gearDigit, ref m_gearDigitAdv);
                float wPrefix = GearPrefixWidth();
                int digits = DigitCount(hi);
                float totalW = wPrefix + adv * digits;
                float left = baseRect.x + (baseRect.width - totalW) * 0.5f - clip.x;

                GUI.color = new Color(1f, 1f, 1f, m_hudAlpha);
                GUI.Label(new Rect(left, y0, wPrefix, baseRect.height), "D", m_gearPrefix);

                float aOld = Mathf.SmoothStep(0f, 1f, 1f - f);
                float aNew = Mathf.SmoothStep(0f, 1f, f);
                int div = 1;
                for (int k = 0; k < digits; k++)
                {
                    int oldD = (lo / div) % 10;
                    int newD = (hi / div) % 10;
                    float colX = left + wPrefix + (digits - 1 - k) * adv;
                    div *= 10;

                    if (oldD == newD)
                    {
                        GUI.color = new Color(1f, 1f, 1f, m_hudAlpha);
                        GUI.Label(new Rect(colX, y0, adv, baseRect.height), DigitGlyphs[oldD], m_gearDigit);
                        continue;
                    }
                    if (aOld > 0.002f)
                    {
                        GUI.color = new Color(1f, 1f, 1f, aOld * m_hudAlpha);
                        GUI.Label(new Rect(colX, y0 + f * GearSlidePx, adv, baseRect.height), DigitGlyphs[oldD], m_gearDigit);
                    }
                    if (aNew > 0.002f)
                    {
                        GUI.color = new Color(1f, 1f, 1f, aNew * m_hudAlpha);
                        GUI.Label(new Rect(colX, y0 - (1f - f) * GearSlidePx, adv, baseRect.height), DigitGlyphs[newD], m_gearDigit);
                    }
                }
            }
            finally
            {
                GUI.EndClip();
                GUI.color = oldColor;
            }
        }

        // ------------------------------------------------------------ Garage
        private int m_filteredCount;
        private void ResetPaintPalette()
        {
            m_paintOpenIndex = -1;
            m_paintOpenWanted = false;
            m_paintOpenAnim.V = 0f;
            m_paintOpenAnim.Frame = -1;
        }

        private void RefreshFiltered()
        {
            m_filteredCount = 0;
            // Any filter/search/catalog change can remove the expanded row from the list; close
            // the inline palette so no stale height or selection leaks into the new result set.
            ResetPaintPalette();
            if (m_entries == null) return;
            for (int i = 0; i < m_entries.Count; i++)
            {
                if (PassesFilter(m_entries[i])) m_filteredCount++;
            }
        }

        private bool PassesFilter(VehicleEntry e)
        {
            if (e == null || e.Info == null) return false;
            if (m_classFilter == FilterRider)
            {
                if (e.Class != VehicleClass.TwoWheeler && e.Class != VehicleClass.Trike) return false;
            }
            else if (m_classFilter >= 0 && (int)e.Class != m_classFilter) return false;
            if (!string.IsNullOrEmpty(m_search))
            {
                string q = m_search.Trim();
                if (q.Length > 0 && !VehicleSearch.Matches(e, q)) return false;
            }
            return true;
        }

        private static Color ClassColor(VehicleClass c)
        {
            switch (c)
            {
                case VehicleClass.Car: return new Color(0.400f, 0.690f, 0.816f, 1f);     // #66B0D0
                case VehicleClass.Van: return new Color(0.439f, 0.682f, 0.533f, 1f);     // #70AE88
                case VehicleClass.Bus: return new Color(0.827f, 0.651f, 0.353f, 1f);     // #D3A65A
                case VehicleClass.Truck: return new Color(0.776f, 0.502f, 0.408f, 1f);   // #C68068
                case VehicleClass.TwoWheeler:
                case VehicleClass.Trike: return new Color(0.353f, 0.776f, 0.820f, 1f); // #5AC6D1 (骑行)
                case VehicleClass.Rail: return new Color(0.482f, 0.631f, 0.784f, 1f);    // #7BA1C8
                default: return new Color(0.608f, 0.667f, 0.714f, 1f);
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
                case VehicleClass.TwoWheeler: return m_iconTwoWheeler;
                case VehicleClass.Trike: return m_iconTrike;
                case VehicleClass.Rail: return m_iconRail;
                default: return m_iconOther;
            }
        }

        private static float PaintEase(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        private void TogglePaintPalette(int index)
        {
            if (m_paintOpenIndex == index)
            {
                m_paintOpenWanted = !m_paintOpenWanted;
            }
            else
            {
                m_paintOpenIndex = index;
                m_paintOpenWanted = true;
                m_paintOpenAnim.V = 0f;
                m_paintOpenAnim.Frame = -1;
            }
        }

        private void ScrollPaintRowIntoView(float rowY, float baseRowH, Rect listArea)
        {
            if (!m_paintOpenWanted || m_paintOpenIndex < 0) return;
            float needBottom = rowY + baseRowH + PaintPanelH + 4f;
            if (needBottom <= m_garageScroll.y + listArea.height) return;
            float fullContent = Mathf.Max(listArea.height, m_filteredCount * 41f + PaintPanelH);
            float maxScroll = Mathf.Max(0f, fullContent - listArea.height);
            m_garageScroll.y = Mathf.Clamp(needBottom - listArea.height, 0f, maxScroll);
        }

        private VehiclePaint.Swatch[] PaintPaletteOf(VehicleEntry e)
        {
            if (e == null) return null;
            VehiclePaint.Swatch[] p = e.PaintPalette;
            if (p == null || p.Length == 0)
            {
                p = VehiclePaint.BuildPalette(e.Info);
                e.PaintPalette = p;
            }
            return p;
        }

        /// <summary>Small paint chip near the Place button: paint dot plus a chevron when the vehicle has a choice.</summary>
        private bool DrawPaintChip(Rect r, Color color, bool multi, bool open, bool frameRow, float openT, int clickId)
        {
            Color old = GUI.color;
            bool clicked = false;
            if (multi)
            {
                clicked = AnimButton(r, null, m_btnSmall, clickId);
                // Only the row whose palette is actually expanded shows the accent frame; every
                // other chip stays plain even while one palette is open somewhere in the list.
                float oe = PaintEase(openT);
                if (frameRow && oe > 0.004f)
                {
                    GUI.color = PageColor(1f, 1f, 1f, 0.9f * oe);
                    m_sliderFieldFrame.Draw(r, GUIContent.none, false, false, false, false);
                    GUI.color = old;
                }
            }
            else
            {
                GUI.color = PageColor(1f, 1f, 1f, 0.9f);
                GUI.Box(r, GUIContent.none, m_boxChip);
                GUI.color = old;
            }

            float cx = multi ? r.x + 13f : r.x + r.width * 0.5f;
            float cy = r.y + r.height * 0.5f;
            Rect box = new Rect(cx - 12f, cy - 12f, 24f, 24f);
            GUI.color = PageColor(1f, 1f, 1f, 0.32f);
            GUI.DrawTexture(box, m_texPaintRingBase, ScaleMode.StretchToFill, true);
            GUI.color = PageColor(color.r, color.g, color.b, 1f);
            GUI.DrawTexture(box, m_texPaintDot, ScaleMode.StretchToFill, true);
            if (multi)
            {
                bool hover = !m_pageDrawOnly && Event.current != null && r.Contains(Event.current.mousePosition);
                GUI.color = PageColor(0.722f, 0.788f, 0.824f, (hover || open) ? 1f : 0.78f);
                GUI.DrawTexture(new Rect(r.x + 26f, cy - 5f, 10f, 10f),
                    open ? m_iconChevronUp : m_iconChevronDown, ScaleMode.ScaleToFit, true);
            }
            GUI.color = old;
            return clicked;
        }

        /// <summary>
        /// Inline factory-paint strip revealed under an expanded garage row. The clip height grows
        /// from zero so the inset card slides open instead of overlapping the next row.
        /// </summary>
        private void DrawPaintPalette(VehicleEntry e, VehiclePaint.Swatch[] palette, ModSettings s, int selectedChannel, Rect clipRect)
        {
            if (palette == null || palette.Length == 0 || clipRect.height < 0.5f || clipRect.width < 40f) return;
            Color old = GUI.color;
            GUI.BeginClip(clipRect);
            try
            {
                float cw = clipRect.width;
                Rect card = new Rect(0f, 2f, cw, PaintCardH);
                GUI.color = PageColor(1f, 1f, 1f, 1f);
                m_boxPaintCard.Draw(card, GUIContent.none, false, false, false, false);

                float midY = 2f + PaintCardH * 0.5f;
                string label = I18n.T("原厂配色", "Factory paint");
                float lw = m_rowSub.CalcSize(new GUIContent(label)).x;
                GUI.Label(new Rect(14f, 2f, lw + 2f, PaintCardH), label, m_rowSub);

                float divX = 14f + lw + 13f;
                GUI.color = PageColor(1f, 1f, 1f, 0.12f);
                GUI.DrawTexture(new Rect(divX, 2f + 11f, 1f, PaintCardH - 22f), m_texWhite);
                GUI.color = PageColor(1f, 1f, 1f, 1f);

                float firstCx = divX + 24f;
                const float pitch = 36f;
                for (int i = 0; i < palette.Length; i++)
                {
                    VehiclePaint.Swatch sw = palette[i];
                    float cx = firstCx + i * pitch;
                    float cy = midY;
                    Rect hit = new Rect(cx - 16f, cy - 16f, 32f, 32f);
                    bool hover = !m_pageDrawOnly && Event.current != null && hit.Contains(Event.current.mousePosition);
                    bool selected = sw.Channel == selectedChannel;
                    int hoverKey = unchecked(0x5017A000 ^ (e.Index * 397) ^ (i * 17));
                    float hv = StepHover(hoverKey, hover && !selected, AnimHoverTau);
                    float st = StepHover(hoverKey ^ 0x55AA, selected, AnimHoverTau);

                    Rect box32 = new Rect(cx - 16f, cy - 16f, 32f, 32f);
                    GUI.color = PageColor(1f, 1f, 1f, 0.22f);
                    GUI.DrawTexture(box32, m_texPaintRingBase, ScaleMode.StretchToFill, true);
                    if (hv > 0.004f)
                    {
                        // Unselected hover: a bright neutral halo (keeps the cyan selection ring unambiguous).
                        // Every ring uses the same box32 rect, so it stays exactly concentric and only fades in.
                        GUI.color = PageColor(1f, 1f, 1f, 0.72f * hv);
                        GUI.DrawTexture(box32, m_texPaintRingHover, ScaleMode.StretchToFill, true);
                    }
                    if (st > 0.004f)
                    {
                        GUI.color = PageColor(m_colAccent.r, m_colAccent.g, m_colAccent.b, 0.95f * st);
                        GUI.DrawTexture(box32, m_texPaintRingSel, ScaleMode.StretchToFill, true);
                    }
                    GUI.color = PageColor(sw.Color.r, sw.Color.g, sw.Color.b, 1f);
                    GUI.DrawTexture(box32, m_texPaintDot, ScaleMode.StretchToFill, true);

                    if (!m_pageDrawOnly && ClickRegion(hit, unchecked(0x5017B000 ^ (e.Index * 397) ^ (i * 31))))
                    {
                        if (sw.Channel != selectedChannel)
                        {
                            s.SetPaintChannel(e.PrefabName, sw.Channel);
                            s.Save();
                        }
                    }
                }

                GUI.color = PageColor(1f, 1f, 1f, 0.9f);
                string hint = I18n.T("下次召唤生效", "Applies on next spawn");
                float hw = m_lblTiny.CalcSize(new GUIContent(hint)).x;
                GUI.Label(new Rect(cw - 14f - hw, 2f, hw + 2f, PaintCardH), hint, m_lblTiny);
            }
            finally
            {
                GUI.EndClip();
                GUI.color = old;
            }
        }

        private void DrawGarage(ModSettings s)
        {
            if (!m_pageDrawOnly) DrawDimBackdrop();
            float pw, ph, px, py;
            if (m_pageFrameOverride)
            {
                px = m_pageFrame.x; py = m_pageFrame.y; pw = m_pageFrame.width; ph = m_pageFrame.height;
            }
            else
            {
                pw = PanelWidthFor(m_vw);
                ph = PanelHeightFor(PanelKindGarage, m_vh);
                px = (m_vw - pw) * 0.5f; py = (m_vh - ph) * 0.5f + PanelSlideOffset();
            }
            string pageTitle = I18n.T("座驾车库", "Vehicle Garage");
            if (m_pageDrawOnly)
            {
                DrawWindowTitle(px, py, pw, pageTitle);
            }
            else if (WindowChrome(px, py, pw, ph, pageTitle))
            {
                CloseGarage();
                return;
            }

            float ix0 = px + 30f, ix1 = px + pw - 30f, iw = ix1 - ix0;
            float hy = py + 72f;
            float tabsY = hy + 2f;

            // Text tabs (also class filter) ------------------------------------------------
            string[] names = {
                I18n.T("全部", "All"), I18n.T("轿车", "Car"), I18n.T("厢式", "Van"),
                I18n.T("公交", "Bus"), I18n.T("货车", "Truck"),
                I18n.T("骑行", "2/3-Wheel"), I18n.T("轨道", "Rail"),
                I18n.T("其他", "Other")
            };
            int[] classes = { -1, 0, 1, 2, 3, FilterRider, 7, 4 };
            int activeTab = 0;
            for (int i = 0; i < classes.Length; i++) if (m_classFilter == classes[i]) { activeTab = i; break; }
            int chosenTab = TextTabs(ix0, tabsY, iw, names, activeTab, m_garageTabAnim);
            if (chosenTab != activeTab)
            {
                m_classFilter = classes[chosenTab];
                RefreshFiltered();
                m_garageScroll = Vector2.zero;
                m_scrollDragging = false;
                // Drop per-row/button hover states so rows in the new filter never inherit
                // a stale highlight from the previous tab.
                m_hoverAnims.Clear();
            }

            // Search field + text action on the right of the tab row
            float searchX = ix1 - 92f - 188f;
            float searchY = tabsY;
            Rect searchRect = new Rect(searchX, searchY, 188f, 32f);
            Event sev = Event.current;
            // Consume Esc / Enter on the IMGUI key event itself. While a TextField owns
            // keyboard focus the key may be consumed before Input.GetKeyDown is observed, and
            // IMGUI input events can arrive before UpdateCore in the same frame.
            if (!m_pageDrawOnly && SearchFocused && sev != null && sev.rawType == EventType.KeyDown
                && m_searchKeyHandledFrame != Time.frameCount && !SearchImeComposing)
            {
                KeyCode key = sev.keyCode;
                if (key == KeyCode.Escape || key == KeyCode.Return || key == KeyCode.KeypadEnter)
                {
                    sev.Use();
                    m_searchKeyHandledFrame = Time.frameCount;
                    TryExitSearchFocus(key == KeyCode.Escape);
                }
            }
            // Focus is event-driven: a click inside grants focus (and enables the IME before
            // GUI.TextField sees the click), any click outside or leaving the game window drops
            // it. Resolving this before the motion step keeps the focus animation same-frame and
            // avoids polling GUI.GetNameOfFocusedControl(), whose transient Layout-pass empties
            // used to make the outline and placeholder blink.
            if (!m_pageDrawOnly && sev != null && sev.rawType == EventType.MouseDown)
            {
                bool inside = searchRect.Contains(sev.mousePosition);
                if (inside)
                {
                    if (sev.button == 0)
                    {
                        SearchFocused = true;
                        m_searchFocusPending = true;
                        SyncSearchIme();
                    }
                }
                else if (SearchFocused)
                {
                    EndSearchFocus();
                }
            }
            bool searchHover = !m_pageDrawOnly && sev != null && searchRect.Contains(sev.mousePosition);
            float searchHv = StepSmooth(ref m_searchHoverAnim, searchHover ? 1f : 0f, AnimHoverTau);
            float searchFc = StepSmooth(ref m_searchFocusAnim, (!m_pageDrawOnly && SearchFocused) ? 1f : 0f, AnimFieldTau);

            // Animated chrome: the neutral border brightens on hover, then cross-fades into
            // the accent outline on focus. The fill stays neutral dark; only the outline and
            // icon take the accent colour. Drawn underneath the text field so text, caret,
            // selection and IME preedit stay rendered by the native control.
            Color oldSearchColor = GUI.color;
            GUI.color = PageColor(1f, 1f, 1f, 1f);
            // Draw the decorative chrome with GUIStyle.Draw (no control IDs). Conditional
            // GUI.Box calls here used to shift the search field's IMGUI control ID as the
            // focus animation crossed thresholds, silently dropping its keyboard focus.
            m_searchFill.Draw(searchRect, GUIContent.none, false, false, false, false);
            if (searchHv > 0.003f && searchFc < 0.997f)
            {
                GUI.color = PageColor(1f, 1f, 1f, 0.055f * searchHv * (1f - searchFc));
                m_searchHoverWash.Draw(searchRect, GUIContent.none, false, false, false, false);
            }
            float neutralBorderA = (0.11f + 0.09f * searchHv) * (1f - searchFc);
            if (neutralBorderA > 0.003f)
            {
                GUI.color = PageColor(1f, 1f, 1f, neutralBorderA);
                m_searchBorder.Draw(searchRect, GUIContent.none, false, false, false, false);
            }
            if (searchFc > 0.003f)
            {
                GUI.color = PageColor(1f, 1f, 1f, 0.65f * searchFc);
                m_sliderFieldFrame.Draw(searchRect, GUIContent.none, false, false, false, false);
            }
            GUI.color = oldSearchColor;

            string newSearch = m_search;
            if (m_pageDrawOnly)
            {
                GUI.Label(searchRect, m_search, m_searchField);
            }
            else
            {
                GUISkin skin = GUI.skin;
                Color oldSel = Color.white;
                bool hasSkin = skin != null;
                if (hasSkin)
                {
                    oldSel = skin.settings.selectionColor;
                    skin.settings.selectionColor = FieldSelectionColor;
                }
                try
                {
                    GUI.SetNextControlName(SearchControlName);
                    newSearch = GUI.TextField(searchRect, m_search, 40, m_searchField);
                    // Apply the pending focus on every event until the next Repaint (same
                    // proven pattern as the slider value editor); MouseDown alone can be too
                    // early for IMGUI to retain keyboard control on the control.
                    if (m_searchFocusPending)
                    {
                        GUI.FocusControl(SearchControlName);
                        if (sev != null && sev.type == EventType.Repaint)
                            m_searchFocusPending = false;
                    }
                }
                finally
                {
                    if (hasSkin) skin.settings.selectionColor = oldSel;
                }
            }
            if (!m_pageDrawOnly && newSearch != m_search)
                SetSearchQuery(newSearch);
            // Search icon follows the same hover / focus blend as the field outline.
            Color searchIconCol = new Color(0.55f, 0.63f, 0.68f, 1f);
            searchIconCol = Color.Lerp(searchIconCol, new Color(0.68f, 0.76f, 0.81f, 1f), searchHv);
            searchIconCol = Color.Lerp(searchIconCol, new Color(0.510f, 0.878f, 0.988f, 1f), searchFc);
            Color oc = GUI.color;
            GUI.color = PageColor(searchIconCol);
            GUI.DrawTexture(new Rect(searchX + 10f, searchY + 9f, 14f, 14f), m_iconSearch, ScaleMode.ScaleToFit, true);
            GUI.color = oc;
            // Placeholder fades with focus: out on focus, back in on blur when the box is empty.
            if (m_search.Length == 0)
            {
                float placeholderA = m_pageDrawOnly ? 1f : Mathf.Clamp01(1f - searchFc);
                if (placeholderA > 0.003f)
                {
                    Color oldPh = GUI.color;
                    GUI.color = PageColor(1f, 1f, 1f, placeholderA);
                    GUI.Label(new Rect(searchX + 29f, searchY, 150f, 32f), I18n.T("车型 / 拼音 / 首字母", "Name / pinyin / initials"), m_searchPlaceholder);
                    GUI.color = oldPh;
                }
            }
            string rescanLabel = I18n.T("重新扫描", "Rescan");
            float rescanW = Mathf.Ceil(m_rescanMeasure.CalcSize(new GUIContent(rescanLabel)).x) + 24f;
            Rect rescanRect = new Rect(ix1 - rescanW, searchY, rescanW, 32f);
            if (AnimButton(rescanRect, rescanLabel, m_btnText, 300))
            {
                RefreshCatalog();
                RefreshFiltered();
                SetToast(I18n.T("已重新扫描载具", "Vehicle catalog rescanned"), 1.6f);
            }

            float tabsBottom = tabsY + 36f;
            float metaY = tabsBottom + 14f;
            string countText = m_entries == null
                ? I18n.T("正在扫描…", "Scanning…")
                : string.Format(I18n.T("{0} 辆可用载具  ·  显示 {1}", "{0} vehicles available  ·  {1} shown"), m_entries.Count, m_filteredCount);
            GUI.Label(new Rect(ix0, metaY, 360f, 16f), countText, m_lblTiny);
            string help = m_classFilter == 7
                ? I18n.T("左键确认 · Esc / 右键取消 · Q / E 转车头 · 轨道自动吸附", "LMB confirm · Esc / RMB cancel · Q / E rotate · snaps to rail centreline")
                : I18n.T("左键确认 · Esc / 右键取消 · Q / E 转车头 · 道路自动吸附", "LMB confirm · Esc / RMB cancel · Q / E rotate · roads snap to lanes");
            float helpW = m_lblTiny.CalcSize(new GUIContent(help)).x;
            GUI.Label(new Rect(ix1 - helpW, metaY, helpW + 2f, 16f), help, m_lblTiny);

            // List — no header, no zebra rows, no icon tiles ---------------------------------
            float ly0 = metaY + 24f;
            float ly1 = py + ph - 60f;
            Rect listArea = new Rect(ix0 - 8f, ly0, iw + 8f, Mathf.Max(40f, ly1 - ly0));
            VehicleEntry spawnChosen = null;
            float spawnFailScroll = -1f;
            if (m_entries == null || m_entries.Count == 0)
            {
                GUI.Label(new Rect(ix0, ly0 + listArea.height * 0.5f - 12f, iw, 24f),
                    I18n.T("没有找到可召唤的载具（需先载入一个城市）", "No vehicles found (load a city first)"), m_center);
            }
            else
            {
                const float rowH = 41f;
                float paintOpen = StepSmooth(ref m_paintOpenAnim,
                    (m_paintOpenWanted && m_paintOpenIndex >= 0) ? 1f : 0f, AnimToggleTau);
                if (!m_paintOpenWanted && paintOpen < 0.008f)
                {
                    m_paintOpenIndex = -1;
                    m_paintOpenAnim.V = 0f;
                    paintOpen = 0f;
                }
                float paintOpenPx = (m_paintOpenIndex >= 0) ? PaintPanelH * PaintEase(paintOpen) : 0f;
                float contentH = Mathf.Max(listArea.height, m_filteredCount * rowH + paintOpenPx);
                bool scrollable;
                HandleScrollInput(listArea, contentH, ref m_garageScroll, out scrollable);
                float rowW = listArea.width - 6f; // leaves 2px gap + 4px scrollbar on the right
                BeginScrollContent(listArea, m_garageScroll.y);
                try
                {
                    float y = 0f;
                    for (int i = 0; i < m_entries.Count; i++)
                    {
                        VehicleEntry e = m_entries[i];
                        if (!PassesFilter(e)) continue;
                        bool paintRow = e.Index == m_paintOpenIndex && paintOpen > 0.003f;
                        float rowFullH = rowH + (paintRow ? PaintPanelH * PaintEase(paintOpen) : 0f);
                        // Skip rows outside the scroll viewport (they would be clipped anyway;
                        // this keeps scrolling/animation cost tied to visible rows only).
                        if (y + rowFullH <= m_garageScroll.y - 1f || y >= m_garageScroll.y + listArea.height + 1f)
                        {
                            y += rowFullH;
                            continue;
                        }
                        bool last = e.Index == s.LastVehicle;
                        Rect rr = new Rect(0f, y, rowW, rowH);
                        bool hover = !m_pageDrawOnly && rr.Contains(Event.current.mousePosition);
                        float rowHover = StepHover(unchecked(0x600D0000 ^ e.Index), hover, AnimHoverTau);
                        if (last)
                        {
                            GUI.Box(rr, GUIContent.none, m_boxRowSel);
                        }
                        else if (rowHover > 0.003f)
                        {
                            Color rbc = GUI.color;
                            GUI.color = PageColor(1f, 1f, 1f, rowHover);
                            GUI.Box(rr, GUIContent.none, m_boxRowHover);
                            GUI.color = rbc;
                        }

                        if (last)
                        {
                            Color bc = GUI.color;
                            GUI.color = PageColor(Color.white);
                            GUI.DrawTexture(new Rect(0f, y + 7f, 3f, rowH - 14f), m_texAccent);
                            GUI.color = bc;
                        }

                        Color clsCol = ClassColor(e.Class);
                        Color ic = new Color(clsCol.r, clsCol.g, clsCol.b, last ? 1f : Mathf.Lerp(0.72f, 1f, rowHover));
                        oc = GUI.color;
                        GUI.color = PageColor(ic);
                        GUI.DrawTexture(new Rect(rr.x + 14f, rr.y + 12.5f, 16f, 16f), ClassIcon(e.Class), ScaleMode.ScaleToFit, true);
                        GUI.color = oc;

                        GUI.Label(new Rect(rr.x + 42f, rr.y, 312f, rowH), e.LocalName ?? "?", last ? m_rowNameSel : m_rowName);
                        GUI.Label(new Rect(rr.x + 364f, rr.y, 220f, rowH), VehicleCatalog.ClassName(e.Class), m_rowSub);

                        if (last)
                        {
                            DrawDot(rr.x + 597f, rr.y + rowH * 0.5f - 3f, 6f, new Color(0.898f, 0.647f, 0.294f, 1f));
                            GUI.Label(new Rect(rr.x + 611f, rr.y, 100f, rowH), I18n.T("上次驾驶", "Last used"), m_rowSub);
                        }

                        VehiclePaint.Swatch[] palette = PaintPaletteOf(e);
                        bool multiPaint = palette != null && palette.Length > 1;
                        int selChannel = VehiclePaint.ResolvePaletteChannel(palette, s.GetPaintChannel(e.PrefabName));
                        Color paintCol = VehiclePaint.SelectedSwatch(palette, selChannel).Color;

                        if (paintRow)
                        {
                            Rect cardClip = new Rect(42f, y + rowH, rowW - 52f, PaintPanelH * PaintEase(paintOpen));
                            DrawPaintPalette(e, palette, s, selChannel, cardClip);
                        }

                        float btnW = 84f, btnH = 25f;
                        Rect br = new Rect(rowW - 10f - btnW, rr.y + 8f, btnW, btnH);
                        if (AnimButton(br, I18n.T("选择位置", "Place"), last ? m_btnAccentSmall : m_btnSmall, 1000 + e.Index))
                        {
                            spawnChosen = e;
                            spawnFailScroll = Mathf.Max(0f, y - 80f);
                        }

                        Rect chipR = new Rect(br.x - 44f, rr.y + 8f, 38f, 25f);
                        bool chipClicked = DrawPaintChip(chipR, paintCol, multiPaint,
                            paintRow && m_paintOpenWanted, paintRow, paintOpen, 2000 + e.Index);
                        if (chipClicked)
                        {
                            TogglePaintPalette(e.Index);
                            ScrollPaintRowIntoView(y, rowH, listArea);
                        }

                        // The rest of the row is also a large, forgiving hit target for the palette.
                        // Called after Place/chip so those controls have already claimed their click.
                        if (multiPaint && ClickRegion(rr, unchecked(0x4A1F0000 ^ (e.Index * 397))))
                        {
                            TogglePaintPalette(e.Index);
                            ScrollPaintRowIntoView(y, rowH, listArea);
                        }

                        if (!last && rowHover < 0.995f)
                        {
                            Color lc = GUI.color;
                            GUI.color = PageColor(1f, 1f, 1f, 0.035f * (1f - rowHover));
                            GUI.DrawTexture(new Rect(rr.x + 42f, y + rowFullH - 1f, rowW - 54f, 1f), m_texWhite);
                            GUI.color = lc;
                        }
                        y += rowFullH;
                    }
                }
                finally
                {
                    EndScrollContent();
                }
                DrawScrollbar(listArea, contentH, m_garageScroll);

                if (spawnChosen != null)
                {
                    bool ok = false;
                    try { ok = OnSpawn != null && OnSpawn(spawnChosen); }
                    catch (Exception ex) { CHLog.Error("Spawn callback failed", ex); }
                    if (ok) return;
                    m_garageScroll = new Vector2(m_garageScroll.x, spawnFailScroll < 0f ? 0f : spawnFailScroll);
                }
            }

            // Footer -------------------------------------------------------------------------
            float fy = py + ph - 58f;
            Color fc = GUI.color;
            GUI.color = PageColor(Color.white);
            GUI.DrawTexture(new Rect(ix0, fy, iw, 1f), m_texHairline);
            GUI.color = fc;
            float by = fy + 11f;
            string sKey = GameKeys.Display(GameKeys.Get(s, GameAction.Settings));
            string settingsLabel = I18n.T("驾驶设置 (" + sKey + ")", "Driving Settings (" + sKey + ")");
            float settingsW = Mathf.Max(140f, IconButtonWidth(settingsLabel, m_iconBtnSettings, m_btn));
            float settingsX = ix1 - settingsW;
            if (DrawIconButton(new Rect(settingsX, by, settingsW, 32f), m_iconBtnSettings, settingsLabel, m_btn))
            {
                OpenSettings();
                return;
            }
        }

        // ------------------------------------------------------------ Settings
        private void DrawSettings(ModSettings s)
        {
            Event dEv = Event.current;
            if (!m_pageDrawOnly && dEv != null && m_sliderCancelFrame == Time.frameCount && dEv.type == EventType.KeyDown && dEv.keyCode == KeyCode.Escape)
                dEv.Use();
            if (!m_pageDrawOnly) DrawDimBackdrop();
            float pw, ph, px, py;
            if (m_pageFrameOverride)
            {
                px = m_pageFrame.x; py = m_pageFrame.y; pw = m_pageFrame.width; ph = m_pageFrame.height;
            }
            else
            {
                pw = PanelWidthFor(m_vw);
                ph = PanelHeightFor(PanelKindSettings, m_vh);
                px = (m_vw - pw) * 0.5f; py = (m_vh - ph) * 0.5f + PanelSlideOffset();
            }
            string pageTitle = I18n.T("驾驶设置", "Driving Settings");
            if (m_pageDrawOnly)
            {
                DrawWindowTitle(px, py, pw, pageTitle);
            }
            else if (WindowChrome(px, py, pw, ph, pageTitle))
            {
                SaveAndNotify(s);
                CloseSettings();
                return;
            }

            float ix0 = px + 30f, ix1 = px + pw - 30f, iw = ix1 - ix0;
            float hy = py + 72f;
            float tabsY = hy + 2f;

            string[] tabs = {
                I18n.T("驾驶手感", "Driving"), I18n.T("物理与抓地", "Physics"), I18n.T("视角相机", "Camera"),
                I18n.T("键位", "Keys"), I18n.T("通用与碰撞", "General"), I18n.T("导航与地图", "Navigation & Map")
            };
            int chosenTab = TextTabs(ix0, tabsY, iw, tabs, m_tabIndex, m_settingsTabAnim);
            if (chosenTab != m_tabIndex)
            {
                ClearSliderEdit();
                m_tabIndex = chosenTab;
                m_settingsScroll = Vector2.zero;
                m_settingsContentH = 0f;
                m_scrollDragging = false;
                m_captureAction = -1;
                m_captureMsg = "";
                m_resetConfirmUntil = 0f;
                m_keyResetConfirmUntil = 0f;
                m_hoverAnims.Clear();
            }
            GUI.Label(new Rect(ix1 - 160f, tabsY, 160f, 36f), "v" + CityHorizonMod.Version, m_ver);

            // While waiting for a new key, intercept the key press BEFORE any control can react to it.
            if (!m_pageDrawOnly && m_captureAction >= 0) HandleCaptureEvent(s);

            float footerLineY = py + ph - 58f;
            float areaX = ix0, areaY = tabsY + 36f + 18f, areaW = iw;
            float areaH = Mathf.Max(80f, footerLineY - 14f - areaY);
            float contentH = Mathf.Max(areaH, m_settingsContentH);
            Rect area = new Rect(areaX, areaY, areaW, areaH);
            bool scrollable;
            HandleScrollInput(area, contentH, ref m_settingsScroll, out scrollable);
            // Always reserve the scrollbar gutter so switching between a short and a long page
            // never reflows the content width (a one-frame rowW jump used to look like a flash).
            float rowW = areaW - 16f;
            m_contentW = rowW;

            BeginScrollContent(area, m_settingsScroll.y);
            try
            {
                float y = 0f;

                if (m_tabIndex == 0)
                {
                    y = Section(y, I18n.T("转向", "Steering"));
                    Slider(rowW, ref y, I18n.T("转向灵敏度", "Steering sensitivity"), I18n.T("整体转向响应倍率", "Overall steering response multiplier"), ref s.SteeringSensitivity, 0.3f, 2.5f, "0.00", "x", ModSettings.Default.SteeringSensitivity, s);
                    Slider(rowW, ref y, I18n.T("最大转向角", "Max steering angle"), I18n.T("低速时的前轮最大转角", "Front wheel angle at low speed"), ref s.SteeringMaxAngle, 20f, 50f, "0", "°", ModSettings.Default.SteeringMaxAngle, s);
                    Slider(rowW, ref y, I18n.T("高速转向衰减", "High-speed steer falloff"), I18n.T("高速时限制打方向幅度，越大越稳", "Limits steering lock at speed"), ref s.SteeringSpeedFactor, 0f, 2.5f, "0.00", "", ModSettings.Default.SteeringSpeedFactor, s);
                    Slider(rowW, ref y, I18n.T("键盘打方向时间", "Keyboard steer-in time"), I18n.T("键盘/方向键打满方向所需秒数", "Seconds to full lock on keyboard"), ref s.KeyboardSteerTime, 0.03f, 0.6f, "0.00", "s", ModSettings.Default.KeyboardSteerTime, s);
                    Slider(rowW, ref y, I18n.T("键盘回正时间", "Keyboard return time"), I18n.T("松开方向键后回正所需秒数", "Seconds to re-center on keyboard"), ref s.KeyboardReturnTime, 0.03f, 0.8f, "0.00", "s", ModSettings.Default.KeyboardReturnTime, s);
                    y += 10f;
                    y = Section(y, I18n.T("油门与挡位", "Throttle & Gears"));
                    Slider(rowW, ref y, I18n.T("加速缩放", "Acceleration scale"), I18n.T("功率与推背感倍率", "Engine power multiplier"), ref s.AccelerationScale, 0.3f, 3f, "0.00", "x", ModSettings.Default.AccelerationScale, s);
                    Slider(rowW, ref y, I18n.T("极速缩放", "Top speed scale"), I18n.T("各类车型最高时速倍率", "Top speed multiplier"), ref s.SpeedScale, 0.4f, 4f, "0.00", "x", ModSettings.Default.SpeedScale, s);
                    y += ToggleRow(rowW, y, I18n.T("匹配原版车流速度", "Match vanilla traffic speed"),
                        I18n.T("世界实际速度 ×2.16 · 仪表盘与驾驶手感不变", "World motion ×2.16 · dashboard & handling unchanged"),
                        ref s.MatchVanillaTrafficSpeed, ModSettings.Default.MatchVanillaTrafficSpeed, s);
                    Slider(rowW, ref y, I18n.T("油门响应时间", "Throttle response"), I18n.T("0 = 零延迟，越大越柔和", "0 = instant, higher = softer"), ref s.ThrottleResponse, 0f, 0.4f, "0.00", "s", ModSettings.Default.ThrottleResponse, s);
                    Slider(rowW, ref y, I18n.T("刹车响应时间", "Brake response"), I18n.T("0 = 零延迟，越大越柔和", "0 = instant, higher = softer"), ref s.BrakeResponse, 0f, 0.4f, "0.00", "s", ModSettings.Default.BrakeResponse, s);
                    y += 10f;
                    y = Section(y, I18n.T("暂停与后台", "Pause & Background"));
                    y += ToggleRow(rowW, y, I18n.T("打开地图 / 车库 / 设置面板时暂停自己的车辆", "Pause your own vehicle while the map / garage / settings panel is open"),
                        I18n.T("默认开启", "On by default"),
                        ref s.MenuPauseVehicle, ModSettings.Default.MenuPauseVehicle, s);
                    if (s.MenuPauseVehicle)
                    {
                        y += ToggleRow(rowW, y, I18n.T("打开面板时暂停城市模拟", "Pause the city simulation while a panel is open"),
                            I18n.T("默认关闭 · 时间、车流与市民全部冻结", "Off by default · freezes time, traffic & citizens"),
                            ref s.MenuPauseSimulation, ModSettings.Default.MenuPauseSimulation, s);
                    }
                    else
                    {
                        y += ToggleRow(rowW, y, I18n.T("打开地图 / 车库 / 设置面板时自动制动", "Brake automatically while the map / garage / settings panel is open"),
                            I18n.T("默认开启", "On by default"),
                            ref s.MenuAutoBrake, ModSettings.Default.MenuAutoBrake, s);
                        y += ToggleRow(rowW, y, I18n.T("面板制动时同时拉手刹", "Also use the handbrake while panel-braking"),
                            I18n.T("默认关闭 · 只用普通刹车更稳、不甩尾", "Off by default · service brake only is stable and won't slide"),
                            ref s.MenuBrakeHandbrake, ModSettings.Default.MenuBrakeHandbrake, s);
                    }
                    y += ToggleRow(rowW, y, I18n.T("窗口失去焦点时暂停自己的车辆", "Pause your own vehicle while the window is unfocused"),
                        I18n.T("默认开启 · 城市模拟继续运行 · 切回游戏后恢复", "On by default · city keeps running · resumes when you return"),
                        ref s.PauseVehicleOnFocusLoss, ModSettings.Default.PauseVehicleOnFocusLoss, s);
                    y += 10f;
                    y = Section(y, I18n.T("车辆灯光", "Vehicle Lights"));
                    y += ToggleRow(rowW, y, I18n.T("启用原版车辆灯光", "Enable stock vehicle lights"), ref s.VehicleStockLights, ModSettings.Default.VehicleStockLights, s);
                    y += ToggleRow(rowW, y, I18n.T("暂停时灯光仍然有效", "Keep lights flashing while paused"),
                        I18n.T("默认开启 · 转向灯与警报灯继续闪烁", "On by default · turn signals & emergency lights keep flashing"),
                        ref s.PauseLightsActive, ModSettings.Default.PauseLightsActive, s);
                    y += ToggleRow(rowW, y, I18n.T("拉手刹时点亮刹车灯", "Brake lamps on with handbrake"),
                        I18n.T("默认关闭 · 含面板驻车", "Off by default · also applies to panel hold"),
                        ref s.HandbrakeBrakeLight, ModSettings.Default.HandbrakeBrakeLight, s);
                    y += 10f;
                    y = Section(y, I18n.T("手柄", "Gamepad"));
                    Slider(rowW, ref y, I18n.T("手柄死区", "Gamepad deadzone"), I18n.T("摇杆与扳机低于该阈值视为回中", "Ignore stick/trigger input below this"), ref s.GamepadDeadzone, 0f, 0.4f, "0.00", "", ModSettings.Default.GamepadDeadzone, s);
                    Slider(rowW, ref y, I18n.T("手柄输入曲线", "Gamepad input curve"), I18n.T("摇杆与扳机的响应曲线，越大越容易微操，1 为线性", "Stick/trigger response curve; higher = finer near center, 1 = linear"), ref s.GamepadCurve, 1f, 3f, "0.00", "", ModSettings.Default.GamepadCurve, s);
                }
                else if (m_tabIndex == 1)
                {
                    y = Section(y, I18n.T("抓地与稳定", "Grip & Stability"));
                    Slider(rowW, ref y, I18n.T("轮胎抓地力", "Tire grip"), I18n.T("越高越抓地、越不飘，低则易滑", "Higher sticks more, lower slides"), ref s.Grip, 0.4f, 2.5f, "0.00", "x", ModSettings.Default.Grip, s);
                    Slider(rowW, ref y, I18n.T("车轮防抱死 ABS", "ABS strength"), I18n.T("0 关闭，1 完全防抱死", "0 off, 1 full anti-lock"), ref s.AbsStrength, 0f, 1f, "0.00", "", ModSettings.Default.AbsStrength, s);
                    Slider(rowW, ref y, I18n.T("牵引力控制 TC", "Traction control"), I18n.T("抑制起步/出弯打滑", "Prevents wheelspin"), ref s.TcStrength, 0f, 1f, "0.00", "", ModSettings.Default.TcStrength, s);
                    Slider(rowW, ref y, I18n.T("车身稳定 ESC", "Stability control"), I18n.T("修正过度甩尾；0 可自由漂移", "Corrects slides; 0 allows drifting"), ref s.EscStrength, 0f, 1f, "0.00", "", ModSettings.Default.EscStrength, s);
                    y += 10f;
                    y = Section(y, I18n.T("落水", "Water"));
                    y += ToggleRow(rowW, y, I18n.T("启用落水物理与水下效果", "Enable water physics & underwater look"),
                        I18n.T("默认开启 · 关闭后与旧版一致：可在水下行驶，且跳过全部水面采样、落水物理与水下光影",
                               "On by default · off restores underwater driving and skips all water sampling, physics & visuals"),
                        ref s.WaterPhysicsEnabled, ModSettings.Default.WaterPhysicsEnabled, s);
                    y += 10f;
                    y = Section(y, I18n.T("悬挂与空气动力", "Suspension & Aero"));
                    Slider(rowW, ref y, I18n.T("悬挂刚度", "Suspension stiffness"), I18n.T("越高越硬朗、侧倾越小", "Firmer = less body roll"), ref s.SuspensionStiffness, 0.4f, 2.5f, "0.00", "x", ModSettings.Default.SuspensionStiffness, s);
                    Slider(rowW, ref y, I18n.T("悬挂阻尼", "Suspension damping"), I18n.T("抑制多余弹跳", "Controls bounce"), ref s.SuspensionDamping, 0.4f, 2.5f, "0.00", "x", ModSettings.Default.SuspensionDamping, s);
                    Slider(rowW, ref y, I18n.T("下压力", "Downforce"), I18n.T("高速时增加贴地力", "Extra grip at speed"), ref s.Downforce, 0f, 2.5f, "0.00", "", ModSettings.Default.Downforce, s);
                    y += 10f;
                    y = Section(y, I18n.T("重型车辆", "Heavy Vehicles"));
                    Slider(rowW, ref y, I18n.T("重型车重心高度", "Heavy vehicle CG height"), I18n.T("100% = 当前调校 · 货车 30% / 公交 32% / 高重心厢式车 32% 车高 · 越低越稳", "100% = stock · truck 30% / bus 32% / tall van 32% of height · lower is more stable"), ref s.HeavyCgHeightPercent, 80f, 120f, "0", "%", ModSettings.Default.HeavyCgHeightPercent, s);
                    Slider(rowW, ref y, I18n.T("重型车过弯稳定上限", "Heavy lateral stability cap"), I18n.T("货车/高重心厢式车占静态翻车阈值的百分比；越低越稳，越高过弯越快", "Trucks / tall vans: percent of static rollover threshold; lower = safer, higher = faster cornering"), ref s.HeavyLateralCapPercent, 50f, 90f, "0", "%", ModSettings.Default.HeavyLateralCapPercent, s);
                    Slider(rowW, ref y, I18n.T("公交过弯稳定上限", "Bus lateral stability cap"), I18n.T("占公交静态翻车阈值的百分比；默认 85%，比货车更少干预、更自然", "Percent of bus static rollover threshold; stock 85%, intervenes slightly less than trucks"), ref s.BusLateralCapPercent, 50f, 90f, "0", "%", ModSettings.Default.BusLateralCapPercent, s);
                    Slider(rowW, ref y, I18n.T("重型车防倾杆强度", "Heavy anti-roll bar strength"), I18n.T("相对悬架弹簧刚度的倍率；0.45x 等于普通车，越高侧倾越小", "Multiple of spring stiffness; 0.45x = normal car, higher = less roll"), ref s.HeavyAntiRollStiffness, 0.45f, 1.20f, "0.00", "x", ModSettings.Default.HeavyAntiRollStiffness, s);
                    Slider(rowW, ref y, I18n.T("重型车侧倾阻尼", "Heavy roll damping"), I18n.T("1.35 等于普通车，越高侧倾收敛越快", "1.35 = normal car, higher settles roll faster"), ref s.HeavyRollDamping, 1.35f, 3.50f, "0.00", "", ModSettings.Default.HeavyRollDamping, s);
                    Slider(rowW, ref y, I18n.T("货车动力", "Truck power"), I18n.T("相对当前默认 2.40x 的百分比 · 全局加速缩放仍会叠加", "Percent of stock tuning 2.40x · global acceleration scale still applies"), ref s.TruckPowerPercent, 60f, 160f, "0", "%", ModSettings.Default.TruckPowerPercent, s);
                    Slider(rowW, ref y, I18n.T("公交动力", "Bus power"), I18n.T("相对当前默认 1.85x 的百分比 · 全局加速缩放仍会叠加", "Percent of stock tuning 1.85x · global acceleration scale still applies"), ref s.BusPowerPercent, 70f, 150f, "0", "%", ModSettings.Default.BusPowerPercent, s);
                    y += 10f;
                    y = Section(y, I18n.T("轨道与特种车辆", "Rail & Emergency Vehicles"));
                    Slider(rowW, ref y, I18n.T("轨道极速倍率", "Rail top speed"), I18n.T("按比例调整地铁/城际/经典/货运极速；全局极速缩放仍会叠加", "Scales metro, intercity, classic and freight tops together; global top speed scale still applies"), ref s.RailSpeedPercent, 50f, 150f, "0", "%", ModSettings.Default.RailSpeedPercent, s);
                    Slider(rowW, ref y, I18n.T("轨道紧急制动倍率", "Rail emergency brake"), I18n.T("相对常用制动减速度的倍率；1.20x 略强于普通制动", "Multiple of service brake decel; 1.20x is slightly stronger than normal braking"), ref s.RailEmergencyBrake, 1.20f, 3.00f, "0.00", "x", ModSettings.Default.RailEmergencyBrake, s);
                    Slider(rowW, ref y, I18n.T("消防车极速", "Fire truck top speed"), I18n.T("最终极速仍会乘以全局极速缩放", "Final top speed is still multiplied by global top speed scale"), ref s.FireTruckTopSpeedKmh, 85f, 140f, "0", "km/h", ModSettings.Default.FireTruckTopSpeedKmh, s);
                    Slider(rowW, ref y, I18n.T("救护车极速", "Ambulance top speed"), I18n.T("最终极速仍会乘以全局极速缩放", "Final top speed is still multiplied by global top speed scale"), ref s.AmbulanceTopSpeedKmh, 125f, 180f, "0", "km/h", ModSettings.Default.AmbulanceTopSpeedKmh, s);
                    Slider(rowW, ref y, I18n.T("警车极速", "Police car top speed"), I18n.T("最终极速仍会乘以全局极速缩放", "Final top speed is still multiplied by global top speed scale"), ref s.PoliceCarTopSpeedKmh, 160f, 240f, "0", "km/h", ModSettings.Default.PoliceCarTopSpeedKmh, s);
                }
                else if (m_tabIndex == 2)
                {
                    y = Section(y, I18n.T("视角", "Views"));
                    LabelWithNote(new Rect(12f, y, 296f, 32f),
                        I18n.T("默认视角", "Default view"),
                        string.Format(I18n.T("{0} 切换 · 直选见键位页", "{0} cycles · direct keys: Keys tab"),
                            GameKeys.Display(GameKeys.Get(s, GameAction.CycleCamera))),
                        m_lbl);
                    for (int i = 0; i < DriveCamera.ViewCount; i++)
                    {
                        int col = i % 4;
                        int row = i / 4;
                        float bw = Mathf.Floor((rowW - ResetSlotW - 316f - 12f) / 4f);
                        if (AnimButton(new Rect(316f + col * (bw + 4f), y + row * 32f, bw, 28f), DriveCamera.ViewNameFor(i), s.DefaultView == i ? m_btnAccentSmall : m_btnSmall, 3000 + i))
                        {
                            s.DefaultView = i;
                            s.Dirty = true;
                        }
                    }
                    if (ResetButton(ResetButtonRect(rowW, y + 14f), s.DefaultView != ModSettings.Default.DefaultView, 0x51D71A01) && s.DefaultView != ModSettings.Default.DefaultView)
                    {
                        s.DefaultView = ModSettings.Default.DefaultView;
                        s.Dirty = true;
                        ClearSliderEdit();
                    }
                    y += 100f;
                    GUI.Label(new Rect(12f, y, rowW - 12f, 20f),
                        I18n.T("默认视角在下次召唤车辆时应用。", "The default view applies on the next spawn."),
                        m_lblTiny);
                    y += 26f;
                    y = Section(y, I18n.T("退出驾驶后的视角", "Camera after exiting"));
                    GUI.Label(new Rect(12f, y, 296f, 32f), I18n.T("下车镜头", "On exit"), m_lbl);
                    string[] exitNames = {
                        I18n.T("恢复原位", "Restore original"),
                        I18n.T("原地 · 地图镜头", "Stay · Map camera"),
                        I18n.T("原地 · 贴近驾驶", "Stay · Driving-like")
                    };
                    for (int i = 0; i < 3; i++)
                    {
                        float ew = Mathf.Floor((rowW - ResetSlotW - 316f - 8f) / 3f);
                        if (AnimButton(new Rect(316f + i * (ew + 4f), y, ew, 28f), exitNames[i], s.ExitViewMode == i ? m_btnAccentSmall : m_btnSmall, 3100 + i))
                        {
                            s.ExitViewMode = i;
                            s.Dirty = true;
                        }
                    }
                    if (ResetButton(ResetButtonRect(rowW, y + 14f), s.ExitViewMode != ModSettings.Default.ExitViewMode, 0x51D71A02) && s.ExitViewMode != ModSettings.Default.ExitViewMode)
                    {
                        s.ExitViewMode = ModSettings.Default.ExitViewMode;
                        s.Dirty = true;
                        ClearSliderEdit();
                    }
                    y += 32f;
                    GUI.Label(new Rect(12f, y, rowW - 12f, 20f),
                        I18n.T("下车时镜头约 0.45 秒平滑过渡到所选视角；座驾会淡出消失。",
                               "The camera blends for ~0.45 s to the chosen exit view; the car fades out."),
                        m_lblTiny);
                    y += 26f;
                    Slider(rowW, ref y, I18n.T("座舱视场角 FOV", "Cockpit FOV"), I18n.T("座舱第一人称的纵向视野角度", "Vertical field of view in cockpit"), ref s.CockpitFov, 45f, 105f, "0", "°", ModSettings.Default.CockpitFov, s);
                    Slider(rowW, ref y, I18n.T("外部视角 FOV", "Exterior FOV"), I18n.T("引擎盖/保险杠/追尾/车顶等外部视角的基础纵向视野", "Base vertical FOV for hood, bumper, chase, roof and other exterior views"), ref s.ExternalFov, 45f, 100f, "0", "°", ModSettings.Default.ExternalFov, s);
                    Slider(rowW, ref y, I18n.T("追尾距离", "Chase distance"), I18n.T("追尾、航拍、侧拍、环绕的距离倍率", "Distance multiplier for chase, drone, side and orbit views"), ref s.ChaseDistance, 0.7f, 1.5f, "0.00", "x", ModSettings.Default.ChaseDistance, s);
                    Slider(rowW, ref y, I18n.T("追尾高度", "Chase height"), I18n.T("追尾类视角的机位高度倍率", "Height multiplier for chase-family views"), ref s.ChaseHeight, 0.7f, 1.5f, "0.00", "x", ModSettings.Default.ChaseHeight, s);
                    y += ToggleRow(rowW, y, I18n.T("入弯视线", "Look into turn"),
                        I18n.T("转向时追尾镜头自动看向弯内", "Chase cameras lean toward the corner in turns"),
                        ref s.LookIntoTurn, ModSettings.Default.LookIntoTurn, s);
                    Slider(rowW, ref y, I18n.T("速度感 FOV", "Speed FOV boost"), I18n.T("越快视野越广，增加速度感", "Wider FOV at high speed"), ref s.SpeedFov, 0f, 40f, "0.0", "°", ModSettings.Default.SpeedFov, s);
                    y += ToggleRow(rowW, y, I18n.T("开启动态模糊", "Enable motion blur"),
                        I18n.T("高速时出现", "At high speed"),
                        ref s.MotionBlurEnabled, ModSettings.Default.MotionBlurEnabled, s);
                    Slider(rowW, ref y, I18n.T("动态模糊强度", "Motion blur strength"), I18n.T("高速行驶时画面边缘的拖影强度 · 100% = 默认 · 0 = 关闭", "Edge streaking at high speed · 100% = default · 0 = off"), ref s.MotionBlurStrength, 0f, 200f, "0", "%", ModSettings.Default.MotionBlurStrength, s, disabled: !s.MotionBlurEnabled);
                    y += ToggleRow(rowW, y, I18n.T("开启镜头微振动", "Enable camera shake"),
                        I18n.T("关闭后镜头与座舱保持平稳", "Off keeps camera and cabin steady"),
                        ref s.CameraShakeEnabled, ModSettings.Default.CameraShakeEnabled, s);
                    Slider(rowW, ref y, I18n.T("镜头颠簸", "Camera shake"), I18n.T("路面与高速震动强度", "Road/speed vibration"), ref s.CameraShake, 0f, 4f, "0.0", "", ModSettings.Default.CameraShake, s, disabled: !s.CameraShakeEnabled);
                    y += ToggleRow(rowW, y, I18n.T("车辆滞空时震动", "Shake while airborne"),
                        I18n.T("默认开启 · 关闭后腾空期间镜头与座舱保持平稳", "On by default · off keeps camera and cabin steady while airborne"),
                        ref s.CameraShakeInAir, ModSettings.Default.CameraShakeInAir, s);
                    Slider(rowW, ref y, I18n.T("加减速俯仰", "Accel pitch effect"), I18n.T("加速抬头/刹车点头幅度", "Nose lift/dive feel"), ref s.CameraPitchEffect, 0f, 2.5f, "0.00", "", ModSettings.Default.CameraPitchEffect, s);
                    Slider(rowW, ref y, I18n.T("过弯侧倾", "Cornering roll"), I18n.T("过弯时镜头额外倾斜", "Extra camera lean in turns"), ref s.CameraRollEffect, 0f, 2.5f, "0.00", "", ModSettings.Default.CameraRollEffect, s);
                    y += 10f;
                    y = Section(y, I18n.T("环视", "Look-around"));
                    Slider(rowW, ref y, I18n.T("鼠标环视灵敏度", "Mouse look sensitivity"), I18n.T("按住右键环视时的灵敏度", "While holding RMB"), ref s.MouseSensitivity, 0.2f, 8f, "0.00", "", ModSettings.Default.MouseSensitivity, s);
                    Slider(rowW, ref y, I18n.T("手柄环视灵敏度", "Gamepad look sensitivity"), I18n.T("右摇杆环视速度", "Right stick look speed"), ref s.GamepadLookSensitivity, 30f, 360f, "0", "°/s", ModSettings.Default.GamepadLookSensitivity, s);
                    Slider(rowW, ref y, I18n.T("方向键环视速度", "Arrow-key look speed"), I18n.T("按住方向键 ←→↑↓ 转视角的速度", "Look speed while holding the arrow keys"), ref s.ArrowLookSensitivity, 30f, 360f, "0", "°/s", ModSettings.Default.ArrowLookSensitivity, s);
                    Slider(rowW, ref y, I18n.T("回正时间", "Look recenter time"), I18n.T("松开环视后视线回正快慢", "Time to return to forward"), ref s.LookRecenterTime, 0.05f, 2f, "0.00", "s", ModSettings.Default.LookRecenterTime, s);
                    Slider(rowW, ref y, I18n.T("回正延迟时间", "Look recenter delay"), I18n.T("松开环视后等待多久才开始回正", "Wait before returning to forward"), ref s.LookRecenterDelay, 0f, 5f, "0.00", "s", ModSettings.Default.LookRecenterDelay, s);
                    y += 10f;
                    y = Section(y, I18n.T("座舱位置与大小", "Seat & Cockpit"));
                    Slider(rowW, ref y, I18n.T("座椅前后", "Seat fore/aft"), I18n.T("正值向后挪，看清仪表台", "Positive moves camera back"), ref s.SeatOffsetZ, -0.6f, 0.6f, "0.00", "m", ModSettings.Default.SeatOffsetZ, s);
                    Slider(rowW, ref y, I18n.T("座椅高度", "Seat height"), I18n.T("调整驾驶员视点高度", "Eye height offset"), ref s.SeatOffsetY, -0.35f, 0.35f, "0.00", "m", ModSettings.Default.SeatOffsetY, s);
                    Slider(rowW, ref y, I18n.T("座椅左右", "Seat lateral"), I18n.T("左右微调视点", "Eye lateral offset"), ref s.SeatOffsetX, -0.5f, 0.5f, "0.00", "m", ModSettings.Default.SeatOffsetX, s);
                    Slider(rowW, ref y, I18n.T("座舱缩放", "Cockpit scale"), I18n.T("整体放大/缩小座舱模型", "Scale the cockpit model"), ref s.CockpitScale, CockpitVisual.MinCockpitScale, 1.4f, "0.00", "x", ModSettings.Default.CockpitScale, s);
                    y += ToggleRow(rowW, y, I18n.T("驾驶舱随光影变亮变暗", "Cockpit brightens/dims with scene lighting"),
                        I18n.T("默认开启 · 关闭后保持固定亮度，不再随昼夜、阴影与路灯变化", "On by default · off keeps a fixed brightness regardless of time of day, shadow & street lamps"),
                        ref s.CockpitAdaptiveLighting, ModSettings.Default.CockpitAdaptiveLighting, s);
                    if (s.CockpitAdaptiveLighting)
                    {
                        y += ToggleRow(rowW, y, I18n.T("夜间路灯照亮座舱", "Night street lamps light the cockpit"),
                            I18n.T("默认开启 · 关闭后座舱不再受路灯提亮", "On by default · off keeps the cabin unaffected by street lamps"),
                            ref s.CockpitStreetLampLighting, ModSettings.Default.CockpitStreetLampLighting, s);
                        Slider(rowW, ref y, I18n.T("路灯照亮亮度", "Street lamp brightness"),
                            I18n.T("默认 150% · 100% 为原亮度 · 0 关闭", "Default 150% · 100% = previous brightness · 0 off"),
                            ref s.CockpitStreetLampBrightness, 0f, 300f, "0", "%",
                            ModSettings.Default.CockpitStreetLampBrightness, s, disabled: !s.CockpitStreetLampLighting);
                    }
                    y += ToggleRow(rowW, y, I18n.T("显示快捷键提示栏", "Show shortcut hint bar"),
                        I18n.T("默认开启 · 关闭后仅隐藏驾驶界面底部的按键提示条", "On by default · hides only the bottom key-hint bar while driving"),
                        ref s.ShowShortcutHints, ModSettings.Default.ShowShortcutHints, s);
                    y += ToggleRow(rowW, y, I18n.T("隐藏驾驶 HUD", "Hide driving HUD"),
                        I18n.T("只保留纯视角画面", "Clean view without overlays"),
                        ref s.HideHud, ModSettings.Default.HideHud, s);
                    y += 10f;
                    y = Section(y, I18n.T("中控屏时钟", "Center Screen Clock"));
                    GUI.Label(new Rect(12f, y, 296f, 32f), I18n.T("时间来源", "Time source"), m_lbl);
                    string[] clockNames = {
                        I18n.T("现实时间", "Real time"),
                        I18n.T("游戏世界时间", "City time")
                    };
                    for (int i = 0; i < 2; i++)
                    {
                        bool selected = s.ScreenClockGameTime == (i == 1);
                        float cw = Mathf.Floor((rowW - ResetSlotW - 316f - 8f) / 2f);
                        if (AnimButton(new Rect(316f + i * (cw + 4f), y, cw, 28f), clockNames[i], selected ? m_btnAccentSmall : m_btnSmall, 3200 + i))
                        {
                            bool next = i == 1;
                            if (s.ScreenClockGameTime != next)
                            {
                                s.ScreenClockGameTime = next;
                                s.Dirty = true;
                                CockpitBuilder.RefreshCenterScreen();
                            }
                        }
                    }
                    if (ResetButton(ResetButtonRect(rowW, y + 14f), s.ScreenClockGameTime != ModSettings.Default.ScreenClockGameTime, 0x51D71A04) && s.ScreenClockGameTime != ModSettings.Default.ScreenClockGameTime)
                    {
                        s.ScreenClockGameTime = ModSettings.Default.ScreenClockGameTime;
                        s.Dirty = true;
                        CockpitBuilder.RefreshCenterScreen();
                        ClearSliderEdit();
                    }
                    y += 34f;
                    string clockNote = string.Format(
                        I18n.T("驾驶时按 {0} 可快速切换；中控屏与数字仪表时钟会同步更新。现实时间取电脑本地时间，游戏世界时间取当前城市昼夜循环的实际时刻（关闭昼夜循环时为固定正午 12:00）。",
                               "Press {0} while driving to toggle; the centre screen and digital cluster clock follow it. Real time uses your PC clock; city time uses the current city's day/night clock (fixed at 12:00 when the day/night cycle is disabled)."),
                        GameKeys.Display(GameKeys.Get(s, GameAction.ToggleClock)));
                    float clockNoteH = Mathf.Max(18f, m_noteWrap.CalcHeight(new GUIContent(clockNote), rowW - 30f));
                    GUI.Label(new Rect(14f, y, rowW - 30f, clockNoteH + 2f), clockNote, m_noteWrap);
                    y += clockNoteH + 14f;
                    y = Section(y, I18n.T("HUD 动画", "HUD Motion"));
                    y += ToggleRow(rowW, y, I18n.T("驾驶 HUD 飞入动画", "HUD slide-in animation"),
                        I18n.T("默认开启 · 关闭后改为淡入淡出", "On by default · off uses fade in/out"),
                        ref s.HudFlyInAnim, ModSettings.Default.HudFlyInAnim, s);
                    y += ToggleRow(rowW, y, I18n.T("速度数字切换动画", "Speed digits: slide + fade"),
                        I18n.T("增大下滑淡入 · 减小上滑淡入", "Down when increasing · up when decreasing"),
                        ref s.SpeedNumberAnim, ModSettings.Default.SpeedNumberAnim, s);
                    y += ToggleRow(rowW, y, I18n.T("档位切换动画", "Gear changes: slide + fade"),
                        I18n.T("升挡下滑淡入 · 降挡上滑淡入", "Down on upshift · up on downshift"),
                        ref s.GearNumberAnim, ModSettings.Default.GearNumberAnim, s);
                    y += 10f;
                    y = Section(y, I18n.T("轮胎特效", "Tire Effects"));
                    y += ToggleRow(rowW, y, I18n.T("漂移与手刹时在地面留下轮胎刹车印", "Leave tire skid marks when drifting or handbraking"), ref s.SkidMarksEnabled, ModSettings.Default.SkidMarksEnabled, s);
                    if (s.SkidMarksEnabled)
                    {
                        Slider(rowW, ref y, I18n.T("轮胎印浓度", "Tire mark strength"), I18n.T("20% 清淡 · 70% 标准 · 100% 浓黑", "20% subtle · 70% standard · 100% bold"), ref s.SkidMarkStrength, 20f, 100f, "0", "%", ModSettings.Default.SkidMarkStrength, s);
                    }
                    y += ToggleRow(rowW, y, I18n.T("漂移与手刹时冒少量轮胎白烟", "A light puff of white tire smoke while drifting or handbraking"), ref s.TireSmokeEnabled, ModSettings.Default.TireSmokeEnabled, s);
                }
                else if (m_tabIndex == 4)
                {
                    y = Section(y, I18n.T("入口按钮", "Launcher Button"));
                    y += ToggleRow(rowW, y, I18n.T("折叠进 Unified UI 面板", "Fold launcher button into the Unified UI panel"),
                        I18n.T("关闭则使用右上角独立按钮", "Off: standalone button in the Esc column"),
                        ref s.LauncherFoldUui, ModSettings.Default.LauncherFoldUui, s);
                    string launcherNote = I18n.T("开启后：检测到 Unified UI 库时，入口按钮会进入 UUI 面板并随面板收起；未检测到则自动继续使用右上角独立按钮。关闭后始终使用右上角 Esc 列的独立按钮。切换立即生效。",
                            "On: the entry button folds into the Unified UI panel when UnifiedUILib is present; if no library is found it falls back to the standalone Esc-column button. Off: always use the standalone button. Changes apply immediately.");
                    float launcherNoteH = Mathf.Max(20f, m_noteSmall.CalcHeight(new GUIContent(launcherNote), rowW - 26f));
                    GUI.Label(new Rect(14f, y, rowW - 26f, launcherNoteH + 2f), launcherNote, m_noteSmall);
                    y += launcherNoteH + 14f;

                    y = Section(y, I18n.T("碰撞", "Collision"),
                        I18n.T("只挡玩家车，不改变原版模拟", "Blocks only your car; vanilla sim untouched"));
                    y += 2f;
                    y += ToggleRow(rowW, y, I18n.T("总开关", "Master switch"),
                        I18n.T("开启后按下方分类阻挡座驾 · 默认开启 · 游戏内 X 切换", "Applies the block types below · on by default · press X in game"),
                        ref s.CollisionEnabled, ModSettings.Default.CollisionEnabled, s);
                    y += ToggleRow(rowW, y, I18n.T("建筑物阻挡座驾", "Buildings block the car"),
                        I18n.T("默认开启", "On by default"),
                        ref s.CollideBuildings, ModSettings.Default.CollideBuildings, s, 20f);
                    y += ToggleRow(rowW, y, I18n.T("车辆阻挡座驾", "Vehicles block the car"),
                        I18n.T("默认关闭", "Off by default"),
                        ref s.CollideVehicles, ModSettings.Default.CollideVehicles, s, 20f);
                    y += ToggleRow(rowW, y, I18n.T("行人阻挡座驾", "Pedestrians block the car"),
                        I18n.T("默认关闭", "Off by default"),
                        ref s.CollidePedestrians, ModSettings.Default.CollidePedestrians, s, 20f);
                    string colNote = I18n.T("说明：总开关开启时，上面三类分别生效，默认只挡建筑物。碰撞只是几何阻挡，不会推动/损坏对方，也不会触发投诉、死亡或物流变化。座驾不会注册进原版交通。",
                            "Note: the three types above apply independently while the master switch is on; by default only buildings block the car. Collision is purely geometric and never pushes or damages others or triggers complaints, deaths or logistics changes.");
                    float colNoteH = Mathf.Max(20f, m_noteSmall.CalcHeight(new GUIContent(colNote), rowW - 26f));
                    GUI.Label(new Rect(14f, y, rowW - 26f, colNoteH + 2f), colNote, m_noteSmall);
                    y += colNoteH + 14f;

                    y = Section(y, I18n.T("界面", "Interface"));
                    y += ToggleRow(rowW, y, I18n.T("界面动效", "UI motion"),
                        I18n.T("按钮、面板、切页与提示的平滑过渡", "Smooth transitions for buttons, panels, tabs and toasts"),
                        ref s.UiAnimations, ModSettings.Default.UiAnimations, s);
                    y += 2f;

                    y = Section(y, I18n.T("语言", "Language"));
                    GUI.Label(new Rect(12f, y + 2f, 296f, 30f), I18n.T("界面语言", "Interface language"), m_lbl);
                    string[] langs = { I18n.T("自动", "Auto"), "中文", "English" };
                    for (int i = 0; i < 3; i++)
                    {
                        if (AnimButton(new Rect(316f + i * 92f, y, 86f, 28f), langs[i], s.Language == i ? m_btnAccentSmall : m_btnSmall, 3300 + i))
                        {
                            s.Language = i;
                            s.Dirty = true;
                        }
                    }
                    if (ResetButton(ResetButtonRect(rowW, y + 14f), s.Language != ModSettings.Default.Language, 0x51D71A03) && s.Language != ModSettings.Default.Language)
                    {
                        s.Language = ModSettings.Default.Language;
                        s.Dirty = true;
                        ClearSliderEdit();
                    }
                    y += 42f;

                    y = Section(y, I18n.T("重置", "Reset"));
                    bool confirming = Time.unscaledTime < m_resetConfirmUntil;
                    string resetLabel = confirming
                        ? I18n.T("再次点击确认重置", "Click again to confirm reset")
                        : I18n.T("重置为默认设置", "Reset to defaults");
                    if (AnimButton(new Rect(12f, y, 240f, 32f), resetLabel, confirming ? m_btnDanger : m_btn, 3400))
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
                        GUI.Label(new Rect(266f, y, rowW - 266f, 32f), string.Format(I18n.T("将在 {0:0.0}s 后取消", "Cancels in {0:0.0}s"), m_resetConfirmUntil - Time.unscaledTime), m_lblTiny);
                    y += 42f;
                }
                else if (m_tabIndex == 5)
                {
                    y = Section(y, I18n.T("小地图", "Minimap"));
                    y += ToggleRow(rowW, y, I18n.T("驾驶时在左下角显示导航小地图", "Show the navigation minimap while driving"), ref s.MinimapEnabled, ModSettings.Default.MinimapEnabled, s);
                    y += ToggleRow(rowW, y, I18n.T("车头朝上", "Heading up"),
                        I18n.T("关闭则固定北向朝上", "Off = fixed north up"),
                        ref s.MinimapHeadingUp, ModSettings.Default.MinimapHeadingUp, s);
                    y += ToggleRow(rowW, y, I18n.T("随车速自动缩放视野", "Auto zoom with speed"),
                        I18n.T("越快看得越远", "See farther at speed"),
                        ref s.MinimapAutoZoom, ModSettings.Default.MinimapAutoZoom, s);
                    y += 2f;
                    Slider(rowW, ref y, I18n.T("小地图大小", "Minimap size"), I18n.T("0.80 小巧 · 1.00 标准 · 1.40 醒目", "0.80 compact · 1.00 standard · 1.40 large"), ref s.MinimapScale, 0.8f, 1.4f, "0.00", "x", ModSettings.Default.MinimapScale, s);
                    y += 10f;
                    y = Section(y, I18n.T("3D 导航引导线", "3D Route Guide"));
                    y += ToggleRow(rowW, y, I18n.T("驾驶时在路面显示 3D 导航引导线", "Show the 3D navigation guide on the road while driving"),
                        I18n.T("光带 + 终点光环", "Ribbon + destination halo"),
                        ref s.GuidelineEnabled, ModSettings.Default.GuidelineEnabled, s);
                    if (s.GuidelineEnabled)
                    {
                        y += ToggleRow(rowW, y, I18n.T("显示流向提示", "Show flow markers"),
                            I18n.T("关闭后只保留柔光带", "Off = soft light ribbon only"),
                            ref s.GuidelineChevrons, ModSettings.Default.GuidelineChevrons, s, 20f);
                        if (s.GuidelineChevrons)
                        {
                            y += ToggleRow(rowW, y, I18n.T("使用流光光梭", "Use flowing light shuttles"),
                                I18n.T("默认开启 · 关闭后改用经典箭头", "On by default · off uses classic chevrons"),
                                ref s.GuidelineComets, ModSettings.Default.GuidelineComets, s, 40f);
                        }
                        y += ToggleRow(rowW, y, I18n.T("终点脉冲光环", "Pulsing destination halo"),
                            I18n.T("接近目的地时出现", "Appears as you approach"),
                            ref s.GuidelineDestHalo, ModSettings.Default.GuidelineDestHalo, s, 20f);
                        y += 2f;
                        Slider(rowW, ref y, I18n.T("引导线长度", "Guide length"), I18n.T("45 精简 · 80 标准 · 120 远景", "45 compact · 80 standard · 120 long-range"), ref s.GuidelineRange, 45f, 120f, "0", " m", ModSettings.Default.GuidelineRange, s);
                        Slider(rowW, ref y, I18n.T("引导线亮度", "Guide brightness"), I18n.T("35% 低调 · 85% 标准 · 100% 醒目", "35% subtle · 85% standard · 100% bold"), ref s.GuidelineBrightness, 35f, 100f, "0", "%", ModSettings.Default.GuidelineBrightness, s);
                    }
                    y += 10f;
                    y = Section(y, I18n.T("城市地图", "City Map"));
                    y += ToggleRow(rowW, y, I18n.T("显示建筑轮廓", "Show building footprints"),
                        I18n.T("关闭后地图更简洁", "Cleaner map when off"),
                        ref s.MapShowBuildings, ModSettings.Default.MapShowBuildings, s);
                    if (s.MapShowBuildings)
                    {
                        y += ToggleRow(rowW, y, I18n.T("按建筑类型着色", "Colour buildings by type"),
                            I18n.T("关闭后统一为中性蓝灰", "Off = neutral slate"),
                            ref s.MapColorBuildings, ModSettings.Default.MapColorBuildings, s, 20f);
                        y += ToggleRow(rowW, y, I18n.T("拖动时保留旧版建筑拖尾残影", "Keep legacy building drag trails while panning"),
                            I18n.T("趣味效果 · 默认关闭", "Fun effect · off by default"),
                            ref s.MapBuildingTrail, ModSettings.Default.MapBuildingTrail, s, 20f);
                    }
                    y += 2f;
                    string note = I18n.T("快捷操作：按 " + GameKeys.Display(GameKeys.Get(s, GameAction.Map)) + " 打开 / 关闭城市地图（驾驶时打开会暂停自己的车辆）；左键点击道路设为目的地；滚轮缩放、中键拖拽平移、右键清除目的地。偏离路线约 30 米会自动重算，接近目的地自动结束导航。",
                        "Shortcuts: " + GameKeys.Display(GameKeys.Get(s, GameAction.Map)) + " opens / closes the city map (pauses your own vehicle while open). Left-click a road to set the destination; scroll to zoom, middle-drag to pan, right-click to clear. Deviating ~30 m reroutes automatically; arriving ends guidance.");
                    float noteH = Mathf.Max(20f, m_noteSmall.CalcHeight(new GUIContent(note), rowW - 26f));
                    GUI.Label(new Rect(14f, y, rowW - 26f, noteH + 4f), note, m_noteSmall);
                    y += noteH + 16f;
                }
                else
                {
                    y = DrawKeysTab(s, y, rowW - 12f);
                }
                m_settingsContentH = Mathf.Max(areaH, y + 10f);
            }
            finally
            {
                EndScrollContent();
            }
            DrawScrollbar(area, Mathf.Max(areaH, m_settingsContentH), m_settingsScroll);

            // Footer -------------------------------------------------------------------------
            float fy = footerLineY;
            Color fc = GUI.color;
            GUI.color = PageColor(Color.white);
            GUI.DrawTexture(new Rect(ix0, fy, iw, 1f), m_texHairline);
            GUI.color = fc;
            float by = fy + 11f;
            string closeLabel = I18n.T("保存并关闭 (" + GameKeys.Display(GameKeys.Get(s, GameAction.Settings)) + ")", "Save & Close (" + GameKeys.Display(GameKeys.Get(s, GameAction.Settings)) + ")");
            float closeW = Mathf.Max(152f, m_btnAccent.CalcSize(new GUIContent(closeLabel)).x + 28f);
            float closeX = ix1 - closeW;
            string gKey = GameKeys.Display(GameKeys.Get(s, GameAction.Garage));
            string garageLabel = I18n.T("座驾车库 (" + gKey + ")", "Vehicle Garage (" + gKey + ")");
            float garageW = Mathf.Max(136f, IconButtonWidth(garageLabel, m_iconBtnGarage, m_btn));
            float saveX = closeX - 10f - 68f;
            float garageX = saveX - 8f - garageW;
            GUI.Label(new Rect(ix0, fy, Mathf.Max(80f, garageX - 16f - ix0), 54f),
                I18n.T("修改即时生效，关闭面板时自动保存到 CityHorizon.xml", "Changes apply live and save to CityHorizon.xml when closed"), m_lblTiny);
            if (AnimButton(new Rect(closeX, by, closeW, 32f), closeLabel, m_btnAccent, 3500))
            {
                SaveAndNotify(s);
                CloseSettings();
                return;
            }
            if (AnimButton(new Rect(saveX, by, 68f, 32f), I18n.T("保存", "Save"), m_btnGhost, 3600))
            {
                s.Dirty = true;
                s.Save();
                SetToast(I18n.T("设置已保存", "Settings saved"), 1.6f);
            }
            if (DrawIconButton(new Rect(garageX, by, garageW, 32f), m_iconBtnGarage, garageLabel, m_btn))
            {
                // Closing Settings for the garage runs OnSettingsClosed -> S.Save once.
                OpenGarage();
                return;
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
                    m_captureMsgColor = new Color(0.816f, 0.396f, 0.345f, 1f);
                    return;
                }
                int owner = GameKeys.FindOwner(s, k, m_captureAction);
                if (owner >= 0)
                {
                    m_captureMsg = string.Format(
                        I18n.T("冲突：「{0}」已被「{1}」占用，请换一个键（Esc 取消）", "Conflict: \"{0}\" is already used by \"{1}\" — press another (Esc cancels)"),
                        GameKeys.Display(k), GameKeys.ActionLabel((GameAction)owner));
                    m_captureMsgColor = new Color(0.816f, 0.396f, 0.345f, 1f);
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

        private void ResetKeyBinding(ModSettings s, GameAction act, KeyCode defKey)
        {
            if (s == null) return;
            if (s.Keys == null || s.Keys.Length != GameKeys.Count) s.Keys = GameKeys.Defaults();
            int idx = (int)act;
            KeyCode cur = GameKeys.Get(s, act);
            if (cur == defKey) return;
            int owner = GameKeys.FindOwner(s, defKey, idx);
            s.Keys[idx] = (int)defKey;
            if (owner >= 0)
            {
                // Swap with the action currently holding this default key so bindings stay unique.
                if (GameKeys.IsBindable((int)cur))
                {
                    s.Keys[owner] = (int)cur;
                }
                else
                {
                    int od = GameKeys.Defaults()[owner];
                    bool taken = false;
                    for (int j = 0; j < GameKeys.Count; j++)
                    {
                        if (j == owner) continue;
                        if (s.Keys[j] == od) { taken = true; break; }
                    }
                    s.Keys[owner] = taken ? (int)KeyCode.None : od;
                }
                SetToast(string.Format(
                    I18n.T("「{0}」已恢复 {1}，「{2}」改为 {3}", "\"{0}\" restored to {1}; \"{2}\" moved to {3}"),
                    GameKeys.ActionLabel(act), GameKeys.Display(defKey),
                    GameKeys.ActionLabel((GameAction)owner), GameKeys.Display(cur)),
                    2.4f);
            }
            s.Dirty = true;
            m_captureAction = -1;
            m_captureMsg = "";
            ClearSliderEdit();
        }

        private float DrawKeysTab(ModSettings s, float startY, float rowW)
        {
            float y = startY;
            int[] keyDefaults = GameKeys.Defaults();
            y = Section(y, I18n.T("键盘键位", "Keyboard bindings"),
                        I18n.T("点击右侧按键后按下新键 · Esc 或点击空白处取消", "Click a key, then press the new one · Esc or click elsewhere cancels"));

            if (m_captureAction >= 0)
            {
                GameAction ca = (GameAction)m_captureAction;
                string banner = m_captureAction == (int)GameAction.ExitVehicle
                    ? string.Format(I18n.T("正在为「{0}」设置新按键：请按下新键（Esc 取消；要恢复 Esc 退出可点该行右侧的回转图标）",
                                           "Setting \"{0}\": press a key (Esc cancels; use the reset icon on this row to get Esc back)"),
                                    GameKeys.ActionLabel(ca))
                    : string.Format(I18n.T("正在为「{0}」设置新按键：请按下新键（Esc 取消）", "Setting \"{0}\": press a key (Esc cancels)"),
                                    GameKeys.ActionLabel(ca));
                GUI.Box(new Rect(12f, y, rowW - 12f, 30f), GUIContent.none, m_boxChip);
                Color oldBar = GUI.color;
                GUI.color = PageColor(Color.white);
                GUI.DrawTexture(new Rect(12f, y + 5f, 3f, 20f), m_texAccent);
                GUI.color = oldBar;
                Color oldB = GUI.contentColor;
                GUI.contentColor = new Color(0.898f, 0.647f, 0.294f, 1f);
                GUI.Label(new Rect(26f, y, rowW - 40f, 30f), banner, m_lblSmall);
                GUI.contentColor = oldB;
                y += 36f;
            }

            for (int i = 0; i < GameKeys.Count; i++)
            {
                GameAction act = (GameAction)i;
                KeyCode k = GameKeys.Get(s, act);
                bool cap = m_captureAction == i;
                bool hasMsg = cap && !string.IsNullOrEmpty(m_captureMsg);
                float rowH = hasMsg ? 60f : 38f;
                if (cap)
                {
                    GUI.Box(new Rect(12f, y, rowW - 12f, 34f), GUIContent.none, m_boxRowSel);
                    Color oldBar = GUI.color;
                    GUI.color = PageColor(Color.white);
                    GUI.DrawTexture(new Rect(12f, y + 6f, 3f, 22f), m_texAccent);
                    GUI.color = oldBar;
                }

                GUI.Label(new Rect(24f, y, 240f, 32f), GameKeys.ActionLabel(act), m_lbl);
                string btnLabel = cap ? I18n.T("按下新按键…", "Press a key…") : GameKeys.Display(k);
                if (AnimButton(new Rect(264f, y + 2f, 164f, 28f), btnLabel, cap ? m_btnKeyCapture : m_btnKey, 4000 + i))
                {
                    if (!cap)
                    {
                        m_captureAction = i;
                        m_captureMsg = "";
                        m_captureMsgColor = new Color(0.816f, 0.396f, 0.345f, 1f);
                    }
                }
                KeyCode defKey = (KeyCode)keyDefaults[i];
                Rect keyResetRect = new Rect(434f, y + 4f, ResetBtnSize, ResetBtnSize);
                if (ResetButton(keyResetRect, k != defKey, unchecked(0x6B1D5E77 ^ (i * 397))))
                    ResetKeyBinding(s, act, defKey);

                Color oldC = GUI.contentColor;
                string note = GameKeys.VanillaNote(k);
                bool actionNote = false;
                if (string.IsNullOrEmpty(note))
                {
                    note = GameKeys.ActionNote(act);
                    actionNote = !string.IsNullOrEmpty(note);
                }
                const float noteX = 466f;
                float noteW = Mathf.Max(60f, rowW - noteX - 10f);
                if (cap)
                {
                    GUI.contentColor = new Color(0.898f, 0.647f, 0.294f, 1f);
                    GUI.Label(new Rect(noteX, y, noteW, 32f), I18n.T("等待按键…（Esc 取消）", "Waiting for a key… (Esc cancels)"), m_lblTiny);
                }
                else if (!string.IsNullOrEmpty(note))
                {
                    GUI.contentColor = actionNote
                        ? new Color(0.580f, 0.655f, 0.700f, 1f)
                        : new Color(0.898f, 0.647f, 0.294f, 1f);
                    GUI.Label(new Rect(noteX, y, noteW, 32f), note, m_lblTiny);
                }
                if (hasMsg)
                {
                    GUI.contentColor = m_captureMsgColor;
                    GUI.Label(new Rect(24f, y + 33f, rowW - 40f, 20f), m_captureMsg, m_lblTiny);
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
            if (AnimButton(new Rect(12f, y, 240f, 32f), resetLabel, confirming ? m_btnDanger : m_btn, 4500))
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
                GUI.Label(new Rect(266f, y, rowW - 266f, 32f), string.Format(I18n.T("将在 {0:0.0}s 后取消", "Cancels in {0:0.0}s"), m_keyResetConfirmUntil - Time.unscaledTime), m_lblTiny);
            y += 42f;

            string keyNote = I18n.T("说明：改动立即生效并随设置一起保存；点击每行右侧的回转图标可单独恢复该键（若默认键被其他功能占用会自动交换），也可用上方「恢复默认键位」全部恢复。手柄按键和鼠标右键环视固定不可改。被原版占用的键（空格 / 1 2 3 / Esc）在驾驶时自动屏蔽原版功能，退出驾驶或打开面板后恢复原版行为。",
                                    "Changes apply live and are saved with the settings. Click the circular-arrow icon on a row to restore just that key (if its default is taken, the two bindings swap automatically), or use \"Restore default keys\" above to reset all. Gamepad buttons and RMB look are fixed. Keys shared with the base game (Space / 1 2 3 / Esc) suppress the vanilla action while driving; exiting the vehicle or opening a panel restores vanilla behaviour.");
            float keyNoteH = Mathf.Max(18f, m_noteWrap.CalcHeight(new GUIContent(keyNote), rowW - 30f));
            GUI.Label(new Rect(14f, y, rowW - 30f, keyNoteH + 2f), keyNote, m_noteWrap);
            return y + keyNoteH + 14f;
        }

        private float Section(float y, string title, string note = null)
        {
            Color old = GUI.color;
            GUI.color = PageColor(Color.white);
            GUI.DrawTexture(new Rect(0f, y + 4f, 3f, 12f), m_texAccent);
            GUI.color = old;
            float tw = m_section.CalcSize(new GUIContent(title)).x;
            GUI.Label(new Rect(12f, y, tw + 10f, 20f), title, m_section);
            float lineX = 12f + tw + 14f;
            if (!string.IsNullOrEmpty(note))
            {
                const float noteGap = 10f;
                float noteW = m_hint.CalcSize(new GUIContent(note)).x;
                GUI.Label(new Rect(12f + tw + noteGap, y, Mathf.Max(40f, m_contentW - 12f - tw - noteGap), 20f), note, m_hint);
                lineX = 12f + tw + noteGap + noteW + 14f;
            }
            if (lineX < m_contentW)
                GUI.DrawTexture(new Rect(lineX, y + 9f, m_contentW - lineX, 1f), m_texHairline);
            return y + 30f;
        }

        private void LabelWithNote(Rect r, string label, string note, GUIStyle style)
        {
            float lw = style.CalcSize(new GUIContent(label)).x;
            GUI.Label(new Rect(r.x, r.y, Mathf.Min(r.width, lw + 2f), r.height), label, style);
            if (string.IsNullOrEmpty(note)) return;
            const float gap = 10f;
            float nx = r.x + lw + gap;
            float nw = r.xMax - nx;
            if (nw > 4f)
                GUI.Label(new Rect(nx, r.y, nw, r.height), note, m_hint);
        }

        private static Rect ResetButtonRect(float rowW, float centerY)
        {
            return new Rect(rowW - ResetBtnSize, centerY - ResetBtnSize * 0.5f, ResetBtnSize, ResetBtnSize);
        }

        /// <summary>Small per-option reset control: hidden at default, fades in when modified.</summary>
        private bool ResetButton(Rect r, bool modified, int key)
        {
            Event e = Event.current;
            bool drawOnly = m_pageDrawOnly;
            bool hover = !drawOnly && modified && e != null && r.Contains(e.mousePosition);
            float rv = StepKeyed(key ^ 0x34E9A1C7, modified ? 1f : 0f, AnimFieldTau, true);
            float hv = StepHover(key ^ 0x1F3D5B79, hover, AnimHoverTau);
            bool clicked = false;
            if (!drawOnly && modified && e != null && e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition))
            {
                clicked = true;
                e.Use();
            }
            if (rv <= 0.002f) return clicked;

            Color iconCol = Color.Lerp(new Color(0.76f, 0.82f, 0.86f, 0.55f),
                                       new Color(0.88f, 0.93f, 0.96f, 1f), hv);
            iconCol.a *= rv;
            DrawIcon(m_iconReset, r.center, 16f, iconCol);
            return clicked;
        }

        private float ToggleRow(float rowW, float y, string label, ref bool value, bool defaultValue, ModSettings s, float indent = 0f)
        {
            return ToggleRow(rowW, y, label, null, ref value, defaultValue, s, indent);
        }

        private float ToggleRow(float rowW, float y, string label, string note, ref bool value, bool defaultValue, ModSettings s, float indent = 0f)
        {
            float x = 12f + indent;
            Rect r = new Rect(x, y + 2f, Mathf.Max(40f, rowW - ResetSlotW - x), 28f);
            const float textOffset = 28f;
            float textX = r.x + textOffset;
            float avail = Mathf.Max(24f, r.width - textOffset - 6f);
            bool hasNote = !string.IsNullOrEmpty(note);
            bool inlineNote = false;
            float wrapNoteH = 0f;
            if (hasNote)
            {
                float titleW = m_toggleLabel.CalcSize(new GUIContent(label)).x;
                float noteW = m_hint.CalcSize(new GUIContent(note)).x;
                inlineNote = titleW + 10f + noteW <= avail;
                if (!inlineNote)
                    wrapNoteH = Mathf.Max(16f, m_hintWrap.CalcHeight(new GUIContent(note), avail));
            }
            bool old = value;
            bool nv = CheckBox(r, value, label, inlineNote ? note : null);
            if (nv != old) { value = nv; s.Dirty = true; }
            if (hasNote && !inlineNote)
                GUI.Label(new Rect(textX, y + 27f, avail, wrapNoteH + 2f), note, m_hintWrap);
            Rect rr = ResetButtonRect(rowW, y + 16f);
            if (ResetButton(rr, value != defaultValue, RectKey(rr, label, 0x6F0D5E11)) && value != defaultValue)
            {
                value = defaultValue;
                s.Dirty = true;
                ClearSliderEdit();
            }
            return wrapNoteH > 0f ? 28f + wrapNoteH + 8f : 34f;
        }

        private bool CheckBox(Rect r, bool value, string label, string note = null)
        {
            Event e = Event.current;
            bool hover = !m_pageDrawOnly && e != null && r.Contains(e.mousePosition);
            if (!m_pageDrawOnly && e != null && e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition))
            {
                value = !value;
                e.Use();
            }
            int ckKey = RectKey(r, label, 0x2C1B3C6D);
            float hv = StepHover(ckKey, hover, AnimHoverTau);
            float tv = StepKeyed(ckKey ^ 0x70A661, value ? 1f : 0f, AnimToggleTau, true);
            const float bs = 16f;
            if (hv > 0.003f)
            {
                Color oldBg = GUI.color;
                GUI.color = PageColor(1f, 1f, 1f, hv);
                GUI.Box(new Rect(r.x - 4f, r.y, r.width + 4f, r.height), GUIContent.none, m_boxRowHover);
                GUI.color = oldBg;
            }
            Rect box = new Rect(r.x + 2f, r.y + (r.height - bs) * 0.5f, bs, bs);
            if (tv < 0.999f) GUI.Box(box, GUIContent.none, m_boxToggle);
            if (tv > 0.001f)
            {
                Color old = GUI.color;
                GUI.color = PageColor(1f, 1f, 1f, tv);
                GUI.Box(box, GUIContent.none, m_boxToggleOn);
                GUI.color = PageColor(0.039f, 0.110f, 0.141f, tv);
                GUI.DrawTexture(new Rect(box.x + 3f, box.y + 3f, 10f, 10f), m_iconCheck, ScaleMode.ScaleToFit, true);
                GUI.color = old;
            }
            Color baseText = m_toggleLabel.normal.textColor;
            if (hv > 0.002f) m_toggleLabel.normal.textColor = Color.Lerp(baseText, m_toggleLabel.hover.textColor, hv);
            float textX = r.x + bs + 12f;
            float textW = r.width - bs - 12f;
            GUI.Label(new Rect(textX, r.y, textW, r.height), label, m_toggleLabel);
            m_toggleLabel.normal.textColor = baseText;
            if (!string.IsNullOrEmpty(note))
            {
                float titleW = Mathf.Min(textW, m_toggleLabel.CalcSize(new GUIContent(label)).x);
                float noteX = textX + titleW + 10f;
                float noteW = r.xMax - noteX;
                if (noteW > 4f)
                    GUI.Label(new Rect(noteX, r.y, noteW, r.height), note, m_hint);
            }
            return value;
        }

        private static float RoundSliderValue(float v)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) return v;
            return (float)(Math.Round((double)v * 100.0, MidpointRounding.AwayFromZero) / 100.0);
        }

        private static string FormatSliderValue(float v, string fmt)
        {
            double r = Math.Round((double)v * 100.0, MidpointRounding.AwayFromZero) / 100.0;
            if (Math.Abs(r) < 0.0000001) r = 0.0;
            string pattern = fmt == "0" ? "0.##" : "0.0#";
            return r.ToString(pattern, CultureInfo.InvariantCulture);
        }

        private static string FilterSliderInput(string text, bool allowNegative)
        {
            if (string.IsNullOrEmpty(text)) return "";
            StringBuilder sb = new StringBuilder();
            bool neg = false, dot = false;
            int decimals = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '-' && allowNegative && sb.Length == 0 && !dot && !neg) { neg = true; continue; }
                if (c >= '0' && c <= '9')
                {
                    if (dot)
                    {
                        if (decimals >= 2) continue;
                        decimals++;
                    }
                    sb.Append(c);
                    continue;
                }
                if ((c == '.' || c == ',') && !dot)
                {
                    dot = true;
                    sb.Append('.');
                }
            }
            return (neg ? "-" : "") + sb.ToString();
        }

        private static bool TryParseSliderValue(string text, out float value)
        {
            value = 0f;
            if (string.IsNullOrEmpty(text)) return false;
            if (text == "-" || text == "." || text == "-.") return false;
            if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return false;
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private void ClearSliderEdit()
        {
            bool had = m_sliderEditKey.Length > 0 || m_sliderEditFocusPending || m_sliderPendingKey.Length > 0 || m_sliderRestoreKey.Length > 0;
            m_sliderEditKey = "";
            m_sliderEditText = "";
            m_sliderEditReplaceOnType = false;
            m_sliderEditFocusPending = false;
            m_sliderPendingKey = "";
            m_sliderRestoreKey = "";
            if (had)
            {
                try { GUIUtility.keyboardControl = 0; } catch { }
            }
        }

        private void BeginSliderEdit(string key, float value, string fmt)
        {
            m_sliderEditKey = key;
            m_sliderEditText = FormatSliderValue(value, fmt);
            m_sliderEditOriginalValue = value;
            m_sliderEditReplaceOnType = true;
            m_sliderEditFocusPending = true;
            m_sliderPendingKey = "";
        }

        private void CommitSliderEdit(ref float value, float min, float max, ModSettings s)
        {
            if (TryParseSliderValue(m_sliderEditText, out float parsed))
            {
                float r = Mathf.Clamp(RoundSliderValue(parsed), min, max);
                if (Mathf.Abs(r - value) > 0.00001f) { value = r; s.Dirty = true; }
            }
            else if (Mathf.Abs(value - m_sliderEditOriginalValue) > 0.00001f)
            {
                value = m_sliderEditOriginalValue;
                s.Dirty = true;
            }
            ClearSliderEdit();
        }

        private void Slider(float rowW, ref float y, string label, string hint, ref float value, float min, float max, string fmt, string unit, float defaultValue, ModSettings s, bool disabled = false)
        {
            const float labelX = 12f;
            const float labelW = 330f;
            const float sx = 356f;
            float sw = Mathf.Max(80f, rowW - sx - 92f - ResetSlotW);
            bool hasHint = !string.IsNullOrEmpty(hint);
            bool wrapHint = hasHint && m_hint.CalcSize(new GUIContent(hint)).x > labelW - 4f;
            float hintH = !hasHint ? 0f : (wrapHint ? Mathf.Max(16f, m_hintWrap.CalcHeight(new GUIContent(hint), labelW - 4f)) : 16f);
            float h = wrapHint ? Mathf.Max(40f, 24f + hintH + 6f) : 40f;

            string key = label + "|" + min.ToString(CultureInfo.InvariantCulture) + "|" + max.ToString(CultureInfo.InvariantCulture);
            int sKey = unchecked(key.GetHashCode() ^ 0x51F15E00);
            float disabledF = StepKeyed(sKey ^ 0x3B619A57, disabled ? 1f : 0f, AnimDisabledTau, true);

            Color oldGui = GUI.color;
            float labelFade = Mathf.Lerp(1f, 0.42f, disabledF);
            if (labelFade < 0.999f)
                GUI.color = new Color(oldGui.r, oldGui.g, oldGui.b, oldGui.a * labelFade);
            GUI.Label(new Rect(labelX, y, labelW, 20f), label, m_lbl);
            if (hasHint)
            {
                if (wrapHint)
                    GUI.Label(new Rect(labelX, y + 20f, labelW - 4f, hintH + 2f), hint, m_hintWrap);
                else
                    GUI.Label(new Rect(labelX, y + 20f, labelW, 16f), hint, m_hint);
            }
            GUI.color = oldGui;

            float cy = y + 20.5f;
            const float knobSize = 13f;
            const float valueW = 80f;
            Rect valRect = new Rect(rowW - ResetSlotW - valueW, cy - 11f, valueW, 22f);
            bool modified = Mathf.Abs(value - defaultValue) > 0.0001f;
            Event e = Event.current;
            bool drawOnly = m_pageDrawOnly;
            bool allowNegative = min < 0f;

            // Disabled sliders stay visible as read-only controls: finish any in-progress edit
            // once, drop pending interactions, but never change the stored value here.
            if (!drawOnly && disabled)
            {
                if (m_sliderEditKey == key) CommitSliderEdit(ref value, min, max, s);
                if (m_sliderPendingKey == key) m_sliderPendingKey = "";
                if (m_sliderRestoreKey == key) m_sliderRestoreKey = "";
            }

            if (!drawOnly && !disabled && m_sliderRestoreKey == key)
            {
                if (Mathf.Abs(value - m_sliderRestoreValue) > 0.00001f)
                {
                    value = m_sliderRestoreValue;
                    s.Dirty = true;
                }
                m_sliderRestoreKey = "";
            }

            if (!drawOnly && !disabled && m_sliderPendingKey == key && m_sliderEditKey.Length == 0)
            {
                m_sliderPendingKey = "";
                BeginSliderEdit(key, value, fmt);
            }
            bool editing = !drawOnly && !disabled && m_sliderEditKey == key;

            if (!drawOnly && editing && e != null)
            {
                if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter))
                {
                    CommitSliderEdit(ref value, min, max, s);
                    editing = false;
                    e.Use();
                }
                else if (e.type == EventType.MouseDown && e.button == 0 && !valRect.Contains(e.mousePosition))
                {
                    CommitSliderEdit(ref value, min, max, s);
                    editing = false;
                }
            }

            if (!drawOnly && !disabled && !editing && e != null && e.type == EventType.MouseDown && e.button == 0 && valRect.Contains(e.mousePosition))
            {
                if (m_sliderEditKey.Length > 0)
                {
                    // Another slider is being edited; it will commit on this same click, then open next frame.
                    m_sliderPendingKey = key;
                }
                else
                {
                    e.Use();
                    BeginSliderEdit(key, value, fmt);
                    editing = true;
                }
            }

            // Shared numeric / unit metrics. Rest, hover and edit all use the same 80x22
            // footprint, Bahnschrift digits and 8px right inset so text never jumps on click.
            const float valuePad = 8f;
            string unitText = (unit ?? "").Trim();
            bool hasUnit = unitText.Length > 0;
            float unitGap = hasUnit ? 4f : 0f;
            float unitW = hasUnit ? Mathf.Ceil(m_valueUnit.CalcSize(new GUIContent(unitText)).x) + 0.5f : 0f;
            float numX = valRect.x + 2f;
            float numRight = valRect.xMax - valuePad - unitW - (hasUnit ? unitGap : 0f);

            bool hoverVal = !drawOnly && !disabled && !editing && e != null && valRect.Contains(e.mousePosition);
            float vh = StepHover(sKey ^ 0x7777BEEF, hoverVal, AnimHoverTau);
            float editF = StepKeyed(sKey ^ 0x5E1EC7ED, editing ? 1f : 0f, AnimFieldTau);
            // Cross-fade the neutral chip and the accent frame so entering / leaving edit never dips.
            float plateA = 1f - (1f - vh) * (1f - editF);
            Color oldColor = GUI.color;
            if (plateA > 0.003f)
            {
                GUI.color = PageColor(1f, 1f, 1f, Mathf.Clamp01(plateA));
                GUI.Box(valRect, GUIContent.none, m_boxChip);
            }
            if (editF > 0.003f)
            {
                GUI.color = PageColor(1f, 1f, 1f, Mathf.Clamp01(editF));
                GUI.Box(valRect, GUIContent.none, m_sliderFieldFrame);
            }
            GUI.color = oldColor;

            if (editing)
            {
                Rect editRect = new Rect(valRect.x + 4f, valRect.y,
                    Mathf.Max(8f, numRight - (valRect.x + 4f)), valRect.height);
                GUISkin skin = GUI.skin;
                Color oldSel = Color.white, oldCur = Color.white;
                if (skin != null)
                {
                    oldSel = skin.settings.selectionColor;
                    oldCur = skin.settings.cursorColor;
                    skin.settings.selectionColor = FieldSelectionColor;
                    skin.settings.cursorColor = new Color(0.510f, 0.878f, 0.988f, 1f);
                }
                try
                {
                    GUI.SetNextControlName("CH_SliderValueEdit");
                    string raw = GUI.TextField(editRect, m_sliderEditText, 16, m_sliderField);
                    if (m_sliderEditFocusPending)
                    {
                        GUI.FocusControl("CH_SliderValueEdit");
                        if (e != null && e.type == EventType.Repaint)
                            m_sliderEditFocusPending = false;
                    }
                    if (raw != m_sliderEditText)
                    {
                        string edited = raw;
                        if (m_sliderEditReplaceOnType)
                        {
                            if (edited.StartsWith(m_sliderEditText) && edited.Length > m_sliderEditText.Length)
                            {
                                edited = edited.Substring(m_sliderEditText.Length);
                                m_sliderEditReplaceOnType = false;
                            }
                            else if (edited != m_sliderEditText)
                            {
                                m_sliderEditReplaceOnType = false;
                            }
                        }
                        string filtered = FilterSliderInput(edited, allowNegative);
                        if (filtered.Length == 0 && edited.Length > 0)
                            filtered = m_sliderEditText; // reject disallowed characters
                        if (filtered != m_sliderEditText)
                        {
                            m_sliderEditText = filtered;
                            if (TryParseSliderValue(filtered, out float parsed))
                            {
                                float r = Mathf.Clamp(RoundSliderValue(parsed), min, max);
                                if (Mathf.Abs(r - value) > 0.00001f)
                                {
                                    value = r;
                                    s.Dirty = true;
                                }
                            }
                        }
                    }
                }
                finally
                {
                    if (skin != null)
                    {
                        skin.settings.selectionColor = oldSel;
                        skin.settings.cursorColor = oldCur;
                    }
                }
            }

            // Custom drawn + custom dragged slider so the knob centre, fill end and track
            // all share the exact same vertical axis (GUI.HorizontalSlider sat ~2 px high).
            float old = value;
            int id = GUIUtility.GetControlID(FocusType.Passive);
            Rect hit = new Rect(sx - knobSize * 0.5f - 1f, cy - 10f, sw + knobSize + 2f, 20f);
            bool active = !drawOnly && !disabled && GUIUtility.hotControl == id;
            if (!drawOnly && !disabled && e != null)
            {
                if (e.type == EventType.MouseDown && e.button == 0 && hit.Contains(e.mousePosition))
                {
                    GUIUtility.hotControl = id;
                    active = true;
                }
                if (active && (e.type == EventType.MouseDown || e.type == EventType.MouseDrag) && e.button == 0)
                {
                    float t = Mathf.Clamp01((e.mousePosition.x - sx) / Mathf.Max(1f, sw));
                    float raw = min + (max - min) * t;
                    value = Mathf.Clamp(RoundSliderValue(raw), min, max);
                    e.Use();
                }
                else if (active && e.type == EventType.MouseUp && e.button == 0)
                {
                    GUIUtility.hotControl = 0;
                    active = false;
                    e.Use();
                }
            }
            if (Mathf.Abs(value - old) > 0.00001f) s.Dirty = true;

            float frac = Mathf.Clamp01((value - min) / Mathf.Max(0.0001f, max - min));
            float kx = sx + sw * frac;
            bool hoverTrack = !drawOnly && !disabled && e != null && hit.Contains(e.mousePosition) && !valRect.Contains(e.mousePosition);
            float hv = StepHover(sKey, hoverTrack || active, AnimHoverTau);
            float av = StepHover(sKey ^ 0x1199A3C5, active, AnimPressTau);
            Color oc = GUI.color;
            float trackA = Mathf.Min(0.28f, Mathf.Lerp(0.12f, 0.20f, hv) + 0.06f * av);
            Color trackCol = Color.Lerp(new Color(1f, 1f, 1f, trackA), new Color(0.70f, 0.74f, 0.77f, 0.12f), disabledF);
            GUI.color = PageColor(trackCol);
            GUI.DrawTexture(new Rect(sx, cy - 2f, sw, 4f), m_texWhite);
            if (frac > 0.004f)
            {
                Color fillCol = Color.Lerp(new Color(0.286f, 0.776f, 0.933f, 1f), new Color(0.62f, 0.67f, 0.70f, 0.42f), disabledF);
                GUI.color = PageColor(fillCol);
                GUI.DrawTexture(new Rect(sx, cy - 2f, Mathf.Max(2f, sw * frac), 4f), m_texWhite);
            }
            // Both ends are opaque, so the white -> neutral grey cross-fade never lets the
            // filled part of the track show through the knob as a bright notch.
            Color knobCol = Color.Lerp(Color.white, new Color(0.525f, 0.557f, 0.580f, 1f), disabledF);
            GUI.color = PageColor(knobCol);
            GUI.DrawTexture(new Rect(kx - knobSize * 0.5f, cy - knobSize * 0.5f, knobSize, knobSize),
                m_texSliderKnob, ScaleMode.StretchToFill, true);
            GUI.color = oc;

            Color baseNum = m_valueText.normal.textColor;
            Color baseUnit = m_valueUnit.normal.textColor;
            float hi = Mathf.Clamp01(Mathf.Max(vh, editF));
            if (!editing)
            {
                Color numCol = Color.Lerp(baseNum, new Color(0.929f, 0.953f, 0.965f, 1f), hi);
                Color numDisabled = new Color(baseNum.r * 0.74f, baseNum.g * 0.74f, baseNum.b * 0.74f, baseNum.a * 0.42f);
                m_valueText.normal.textColor = Color.Lerp(numCol, numDisabled, disabledF);
                GUI.Label(new Rect(numX, cy - 8f, Mathf.Max(4f, numRight - numX), 16f),
                    FormatSliderValue(value, fmt), m_valueText);
            }
            if (hasUnit)
            {
                float unitHi = editing ? 0.72f : hi;
                Color unitCol = Color.Lerp(baseUnit, new Color(0.72f, 0.78f, 0.81f, 1f), unitHi);
                Color unitDisabled = new Color(baseUnit.r * 0.74f, baseUnit.g * 0.74f, baseUnit.b * 0.74f, baseUnit.a * 0.42f);
                m_valueUnit.normal.textColor = Color.Lerp(unitCol, unitDisabled, disabledF);
                GUI.Label(new Rect(valRect.xMax - valuePad - unitW - 2f, cy - 8f, unitW + 2f, 16f),
                    unitText, m_valueUnit);
            }
            m_valueText.normal.textColor = baseNum;
            m_valueUnit.normal.textColor = baseUnit;

            if (ResetButton(ResetButtonRect(rowW, cy), modified && !disabled, sKey ^ 0x7E5E7A11))
            {
                value = defaultValue;
                s.Dirty = true;
                ClearSliderEdit();
            }
            y += h;
        }
    }
}