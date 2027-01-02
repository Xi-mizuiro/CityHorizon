using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>Map panel, minimap and turn-by-turn guidance overlay (partial of ModUi).</summary>
    public partial class ModUi
    {
        public NavSystem Nav;
        public bool MapOpen;

        // Map panel state (world XZ, zoom in GUI px per metre)
        private Vector2 m_mapCenter;
        private float m_mapZoom = 0.34f;             // rendered zoom; eased toward m_mapZoomTarget while wheel-zooming
        private float m_mapZoomTarget = 0.34f;       // wheel input only accumulates here (log space)
        private bool m_mapZoomAnimating;
        private Vector2 m_mapZoomAnchorScreen;       // GUI point under the cursor when the wheel last ticked
        private Vector2 m_mapZoomAnchorWorld;        // world point held under that GUI point while zooming
        private const float MapZoomMin = 0.047f;
        private const float MapZoomMax = 2.8f;
        private const float MapZoomStepIn = 0.86f;
        private const float MapZoomStepOut = 1.16f;
        private const float MapZoomSmoothTau = 0.07f;   // exponential ease time constant (seconds)
        private const float MapZoomSnapLog = 0.0035f;   // relative remaining zoom at which to snap to target
        private bool m_mapDragging;
        private bool m_mapKeyPanning;
        private Vector2 m_mapDragStart;
        private Vector2 m_mapDragCenter;
        private bool m_mapHoverValid;
        private Vector2 m_mapHoverWorld;
        private Vector2 m_mapHoverPickMouse;
        private Vector2 m_mapHoverPickCenter;
        private float m_mapHoverPickZoom = -1f;
        private Vector2 m_mapCanvasSize = new Vector2(690f, 598f);
        private bool m_mapFullscreen;
        private bool m_mapFsPressed;
        private const float MapFsButtonSize = 32f;
        private const float MapFsButtonInset = 12f;
        // Windowed <-> fullscreen map transition: 0 = windowed canvas, 1 = edge-to-edge map.
        // Time-based cubic ease-out so the duration is predictable and reversible from any point.
        private const float MapFsAnimDuration = 0.22f;
        private bool m_mapFsAnimActive;
        private bool m_mapFsPrebuilding;   // entering fullscreen: hold at the start while caches prebuild
        private bool m_mapLayerRebuilt;    // Repaint-only: did DrawMapCanvas rebuild a vector layer this frame?
        private float m_mapFsAnimNow;
        private float m_mapFsAnimFrom;
        private float m_mapFsAnimStart;
        private float m_mapFsAnimDur;

        // Turn card motion cache (lets the card slide/fade out after the destination is cleared)
        private SmoothVal m_turnCardAnim;
        private SmoothVal m_turnCardSlide;
        private Texture2D m_turnIcon;
        private string m_turnLine1 = "";
        private string m_turnLine2 = "";
        private Color m_turnIconCol = Color.white;
        private bool m_turnIconError;
        private bool m_turnCacheValid;
        private int m_turnSig = -1;
        // Turn card data is rebuilt at most once per frame, not on every OnGUI event.
        private int m_turnCalcFrame = -1;
        private bool m_turnCalcHidden;
        private Texture2D m_turnCalcIcon;
        private string m_turnCalcLine1 = "";
        private string m_turnCalcLine2 = "";
        private Color m_turnCalcIconCol = Color.white;
        private bool m_turnCalcIconError;
        private float m_turnCalcSlideOff;

        // Minimap smoothing
        private float m_miniYaw;
        private float m_miniView = 470f;
        private bool m_miniInit;
        private int m_miniFrame = -1;
        private const int MiniTexSize = 256;
        private Texture2D m_miniTex;
        private Color32[] m_miniPx;
        private Vector2 m_miniTexCenter;
        private float m_miniTexYaw, m_miniTexView;
        private int m_miniTexMapVer = -1;
        private int m_miniTexNavVer = -1;
        private int m_miniTexFrame = -1;
        private NavRoute m_miniTexRoute;
        private Vector2[] m_miniRoutePts;

        // ---- map navigation route overlay ----
        // The whole visible route is rendered once into a canvas-sized straight-alpha texture via
        // a distance field over its DisplayPoints polyline. Casing and cyan core come from the
        // same field, so corners are round, antialiasing is smooth and no per-segment casing quad
        // can overlap or cut a notch into the core. Only touched pixels are cleared/composited.
        private const float RouteCasingWidth = 7.5f;   // logical px (matches the old per-segment stroke)
        private const float RouteCoreWidth = 4.4f;
        private static readonly Color RouteCasingColor = new Color(0.025f, 0.05f, 0.075f, 0.82f);
        private static readonly Color RouteCoreColor = new Color(0.286f, 0.776f, 0.933f, 1f);
        private Texture2D m_routeTex;
        private byte[] m_routeRaw;
        private float[] m_routeDist;
        private int[] m_routeTouched = new int[4096];
        private int m_routeTouchedCount;
        private Vector2[] m_routeScreenPts;
        private int m_routeW, m_routeH;
        private bool m_routeValid;
        private Vector2 m_routeCenter;
        private float m_routeZoom, m_routeScale, m_routeProgress;
        private int m_routeMapVer = -1;
        private NavRoute m_routeRef;
        private int m_scaleTxtKey = int.MinValue;
        private string m_scaleTxtCache = "";

        // Vector road overlay. The 4096 baked map is ~2.8 m per texel, so its roads turn soft
        // when magnified and can be clipped by the building layer drawn above the baked map at
        // low zoom. The visible roads are always rasterised on the CPU as anti-aliased vector
        // strokes at physical pixel resolution, on top of the buildings, so roads stay crisp and
        // unbroken at every zoom level. The layer is rebuilt only when the view (centre / zoom)
        // or the road snapshot changes.
        private const float MapTexel = NavMap.WorldSize / NavMap.MapTexSize;
        private const int MapLayerMaxTexels = 1920;    // resting vector layer long side (1.25x overscan keeps a 1536 px visible core)
        private const int MapFullscreenLayerMaxTexels = 2560; // base fullscreen texel budget; expanded only when needed for 1:1 physical pixels
        private const int MapLayerHardTexelCap = 4096; // keeps 4K crisp without letting huge displays allocate unbounded layers
        private const float MapLayerOverscan = 1.25f;  // maximum cached pan margin; shrinks first on large viewports so visible pixels stay 1:1
        private Texture2D m_detailTex;
        private byte[] m_detailRaw;
        private float[] m_detailR, m_detailG, m_detailB, m_detailA;
        private int m_detailW, m_detailH;
        private bool m_detailValid;
        private int m_detailMapVer = -1;
        private Vector2 m_detailCenter;
        private float m_detailZoom, m_detailPhys, m_detailCanvasW, m_detailCanvasH;
        // Screen-space stroke lists + working buffers shared with the band workers during a rebuild.
        // One capsule per road segment (plus node stubs); collected on the main thread in the same
        // display order as the baked map, then rasterised in parallel.
        // Casings are re-stroked in an opaque dark tone first: the baked casing is only ~1 texel
        // wide, so past a few times zoom its soft fringe would read as a grey halo around crisp roads.
        private struct DetailStroke { public float ax, ay, bx, by, r, cr, cg, cb, ca, skip2; public int x0, y0, x1, y1; }
        // Strokes are collected in the shared painter's-order plan and rasterised into one
        // premultiplied buffer without per-pixel height clipping; every band replays the list.
        private readonly List<DetailStroke> m_drStrokes = new List<DetailStroke>(8192);
        private int m_drW, m_drH;
        private float m_drPhys, m_drOffX, m_drOffY; // world -> overlay texel transform for stroke collection
        private BandWorkerPool m_bandPool;
        private string m_bandWorkerError;
        // Retry backoff for the vector layers: a failed parallel raster is never cached and is
        // retried after a short, growing pause instead of re-running on every Repaint.
        private float m_detailRetryAt;
        private int m_detailFailCount;
        private float m_bldRetryAt;
        private int m_bldFailCount;

        // ---- vector building layer ----
        // Footprints used to sit baked into the 4096 base texture, where they were too faint to read
        // and turned soft when zoomed in. They are now rasterised as anti-aliased rectangles at
        // physical pixel resolution, drawn between the base map and the vector road layer, and faded
        // out smoothly once the view zooms far enough that buildings would shrink to sub-pixel noise.
        private const float BuildingFullZoom = 0.15f;    // px/m: footprints fully opaque from here up
        private const float BuildingFadeZoom = 0.07f;    // px/m: completely gone at or below this zoom
        private const float BuildingFadeTau = 0.11f;    // seconds, exponential smoothing of the fade
        private const float BuildingInset = 0.4f;       // metres trimmed per side (clean road gap)
        private const float BuildingStrokePx = 2f;      // uniform physical-pixel outline so zooming out never thins it
        private const float BuildingSwapFadeDuration = 0.18f; // seconds, old/new cache crossfade after a settle rebuild
        private const float BuildingLiveTexelFactor = 0.5f;   // half-res streaming cache during wheel-zoom gestures
        private const float BuildingLiveZoomLogStep = 0.20f;  // refresh the streaming cache after ~22% scale drift
        private const float BuildingLiveMinInterval = 0.09f;  // minimum seconds between on-the-fly zoom rebuilds

        private enum BuildingKind : byte
        {
            Residential = 0,
            Commercial = 1,
            Industrial = 2,
            Office = 3,
            PublicService = 4,
            Park = 5,
            Other = 6,
        }

        // Source texture bytes (Unity's linear colour space shows these as the approved palette:
        // muted dark fills with equally bright type-tinted hairlines).
        private static readonly Color32[] BuildingFills =
        {
            new Color32(100, 136, 116, 255),  // Residential
            new Color32(92, 128, 164, 255),   // Commercial
            new Color32(136, 122, 89, 255),   // Industrial
            new Color32(142, 109, 139, 255),  // Office (dark pink)
            new Color32(142, 90, 89, 255),    // Public service (dark red)
            new Color32(113, 130, 90, 255),   // Park (olive)
            new Color32(100, 121, 139, 255),  // Other (neutral slate)
        };
        private static readonly Color32[] BuildingLines =
        {
            new Color32(155, 192, 168, 255),
            new Color32(140, 181, 215, 255),
            new Color32(190, 175, 137, 255),
            new Color32(199, 161, 191, 255),
            new Color32(212, 158, 148, 255),
            new Color32(168, 187, 146, 255),
            new Color32(158, 181, 203, 255),
        };

        private struct BuildingFoot { public float x, z, cos, sin, hw, hl; public BuildingKind kind; }
        private BuildingFoot[] m_bFoot = new BuildingFoot[1024];
        private int m_bFootCount;
        private int m_bFootHash;
        private float m_bNextScan;
        private int m_bSnapVer;
        private float m_bldAlpha = -1f;                 // < 0: snap to target on next frame
        private Texture2D m_bldTex;
        private byte[] m_bldRaw;
        private int m_bldW, m_bldH;
        private bool m_bldValid;
        private bool m_bldColored = true;              // cached layer used the per-type palette
        private int m_bldSnapVer = -1;
        private int m_bldMapVer = -1;
        private Vector2 m_bldCenter;
        private float m_bldZoom, m_bldPhys, m_bldCanvasW, m_bldCanvasH;
        // Smooth handoff after a settle rebuild: old/new layers are cross-dissolved per pixel on
        // the CPU into a single texture (old*(1-t)+new*t in premultiplied space), so the layer is
        // only drawn once and translucent edges never stack to a brighter flash. When idle the
        // spare raw buffer is reused as the next raster target.
        private byte[] m_bldShownRaw;                  // CPU bytes of the currently displayed layer
        private byte[] m_bldAlignedRaw;                // old layer resampled onto the new cache grid
        private byte[] m_bldBlendRaw;                  // crossfade output uploaded while fading
        private bool m_bldFadeActive;
        private float m_bldSwapProgress = 1f;
        private int m_bldFadeW, m_bldFadeH;
        private float m_bldFadeT;
        private byte[] m_rsSrc, m_rsDst;
        private int m_rsSW, m_rsSH, m_rsDW, m_rsDH;
        private float m_rsStepX, m_rsBaseX, m_rsStepY, m_rsBaseY;
        private bool m_rsStretchEdges;
        private float m_bldNextLiveRebuild;

        // Visible buildings transformed to layer texel space once on the main thread, then rasterised
        // in parallel by row bands (disjoint rows -> no locks). Working dimensions are separate from
        // the cache metadata above so a worker error can never leave a half-claimed cache.
        private struct BldDraw
        {
            public float cx, cy, hw, hl, cos, sin, ex, ey, stroke;
            public int kind;
        }
        private BldDraw[] m_bDraw = new BldDraw[1024];
        private int m_bDrawCount;
        private int m_bwW, m_bwH;
        private float m_bwPhys, m_bwOffX, m_bwOffY;

        /// <summary>
        /// Persistent worker threads rasterising horizontal bands of the map vector layers (roads and
        /// buildings) in parallel. Band pixel ranges are disjoint, so workers write the shared raw
        /// buffers without locks; the main thread renders band 0 and waits for the rest.
        /// </summary>
        private sealed class BandWorkerPool
        {
            private readonly ModUi m_Owner;
            private readonly AutoResetEvent[] m_Wake;
            private readonly Thread[] m_Threads;
            private readonly ManualResetEvent m_Done = new ManualResetEvent(false);
            private Action<int, int> m_Job;
            private int m_Remaining;
            private volatile bool m_Stop;

            public BandWorkerPool(ModUi owner, int bands)
            {
                m_Owner = owner;
                int workers = bands - 1;
                m_Wake = new AutoResetEvent[workers];
                m_Threads = new Thread[workers];
                for (int i = 0; i < workers; i++)
                {
                    int band = i + 1;
                    AutoResetEvent wake = new AutoResetEvent(false);
                    m_Wake[i] = wake;
                    Thread t = new Thread(delegate() { WorkerLoop(band, wake); });
                    t.IsBackground = true;
                    t.Priority = System.Threading.ThreadPriority.AboveNormal;
                    t.Name = "CityHorizonMapBand" + band;
                    m_Threads[i] = t;
                    t.Start();
                }
            }

            private void WorkerLoop(int band, AutoResetEvent wake)
            {
                int bands = m_Wake.Length + 1;
                while (true)
                {
                    wake.WaitOne();
                    if (m_Stop) return;
                    try
                    {
                        Action<int, int> job = m_Job;
                        if (job != null) job(band, bands);
                    }
                    catch (Exception ex) { m_Owner.m_bandWorkerError = ex.ToString(); }
                    finally
                    {
                        // The count must be released on EVERY exit path: the main thread blocks
                        // in Run()'s WaitOne until every worker has decremented. A decrement after
                        // the catch block was not enough, because ThreadAbortException is
                        // re-raised once the catch completes and would skip it.
                        if (Interlocked.Decrement(ref m_Remaining) == 0) m_Done.Set();
                    }
                }
            }

            /// <summary>Runs one band job; returns false when this band or any worker threw.</summary>
            public bool Run(Action<int, int> job)
            {
                int bands = m_Wake.Length + 1;
                m_Job = job;
                Thread.MemoryBarrier();
                m_Owner.m_bandWorkerError = null;
                m_Done.Reset();
                m_Remaining = m_Wake.Length;
                for (int i = 0; i < m_Wake.Length; i++) m_Wake[i].Set();
                try { job(0, bands); }
                catch (Exception ex) { m_Owner.m_bandWorkerError = ex.ToString(); }
                m_Done.WaitOne();
                return m_Owner.m_bandWorkerError == null;
            }

            /// <summary>True when any pooled worker thread has terminated (e.g. aborted at domain unload).</summary>
            public bool HasDeadWorker()
            {
                for (int i = 0; i < m_Threads.Length; i++)
                {
                    Thread t = m_Threads[i];
                    if (t != null && !t.IsAlive) return true;
                }
                return false;
            }

            public void Stop()
            {
                m_Stop = true;
                for (int i = 0; i < m_Wake.Length; i++) m_Wake[i].Set();
                bool allExited = true;
                for (int i = 0; i < m_Threads.Length; i++)
                {
                    Thread t = m_Threads[i];
                    if (t == null) continue;
                    bool joined;
                    try { joined = t.Join(250); }
                    catch { joined = false; }
                    if (!joined) allExited = false;
                }
                // Only release the kernel events once every worker has exited; a worker still
                // waiting on them would otherwise hit ObjectDisposedException on a background
                // thread. Leaving them undisposed (one pool per session) is the safer failure.
                if (!allExited) return;
                m_Done.Close();
                for (int i = 0; i < m_Wake.Length; i++) m_Wake[i].Close();
            }
        }

        /// <summary>Creates the shared band worker pool with enough threads to use the CPU well.</summary>
        private void EnsureBandPool()
        {
            // m_Remaining is armed from every wake event, so a worker that died on its own
            // (ThreadAbortException is re-raised after catch/finally and terminates the thread)
            // would hang the next Run() forever: replace the whole pool instead of reusing it.
            if (m_bandPool != null && m_bandPool.HasDeadWorker())
            {
                m_bandPool.Stop();
                m_bandPool = null;
            }
            if (m_bandPool != null) return;
            // One band per worker plus the main thread's band 0. Cap at 12 workers so a very high
            // core-count CPU does not oversubscribe the game during the short rebuild burst.
            int workers = Mathf.Clamp(SystemInfo.processorCount - 1, 2, 12);
            m_bandPool = new BandWorkerPool(this, workers + 1);
        }

        /// <summary>Forgets any pending layer-rebuild backoff (map closed, city switched, UI disposed).</summary>
        private void ResetMapLayerBackoff()
        {
            m_detailRetryAt = 0f; m_detailFailCount = 0;
            m_bldRetryAt = 0f; m_bldFailCount = 0;
        }

        /// <summary>Stops the vector-layer worker threads (called when the mod unloads).</summary>
        public void ShutdownMapWorkers()
        {
            if (m_bandPool == null) return;
            m_bandPool.Stop();
            m_bandPool = null;
        }

        /// <summary>
        /// Releases every Unity object and large CPU buffer owned by the UI. Called when the
        /// runtime component is destroyed (mod disabled or unloaded): textures, icons and
        /// dynamic fonts created with HideAndDontSave otherwise survive scene unloads and
        /// accumulate across disable / re-enable cycles. Safe to call more than once.
        /// </summary>
        public void Dispose()
        {
            ShutdownMapWorkers();

            for (int i = 0; i < m_ownedTex.Count; i++)
            {
                Texture2D t = m_ownedTex[i];
                if (t != null) UnityEngine.Object.Destroy(t);
            }
            m_ownedTex.Clear();

            ReleaseTex(ref m_hoverReticle);
            ReleaseTex(ref m_miniTex);
            ReleaseTex(ref m_routeTex);
            ReleaseTex(ref m_detailTex);
            ReleaseTex(ref m_bldTex);

            // Dynamic fonts are native objects created at init time as well.
            if (m_fontNum != null && !ReferenceEquals(m_fontNum, m_font))
                UnityEngine.Object.Destroy(m_fontNum);
            if (m_font != null) UnityEngine.Object.Destroy(m_font);
            m_font = null;
            m_fontNum = null;

            // Drop the large CPU-side layer buffers along with the textures that used them.
            m_miniPx = null;
            m_miniRoutePts = null;
            m_miniTexRoute = null;
            m_routeRaw = null;
            m_routeDist = null;
            m_routeScreenPts = null;
            m_routeTouchedCount = 0;
            m_detailRaw = null;
            m_detailR = null; m_detailG = null; m_detailB = null; m_detailA = null;
            m_drStrokes.Clear();
            m_bFootCount = 0;
            m_bDrawCount = 0;
            m_bldRaw = null;
            m_bldShownRaw = null;
            m_bldAlignedRaw = null;
            m_bldBlendRaw = null;
            m_rsSrc = null; m_rsDst = null;

            // Invalidate every cached view and allow a later Draw to rebuild from scratch if this
            // instance is ever reused (OnDestroy is terminal today, but the reset costs nothing).
            m_miniTexMapVer = -1; m_miniTexNavVer = -1; m_miniTexFrame = -1;
            m_routeValid = false; m_routeW = m_routeH = 0; m_routeRef = null; m_routeMapVer = -1;
            m_detailValid = false; m_detailW = m_detailH = 0; m_detailMapVer = -1;
            m_bldValid = false; m_bldW = m_bldH = 0; m_bldSnapVer = -1; m_bldMapVer = -1;
            ResetMapLayerBackoff();
            m_bldFadeActive = false; m_bldSwapProgress = 1f;
            m_hoverScale = -1f;
            m_turnIcon = null; m_turnCalcIcon = null; m_turnCacheValid = false; m_turnCalcFrame = -1;
            m_init = false;
        }

        private static void ReleaseTex(ref Texture2D t)
        {
            if (t != null) UnityEngine.Object.Destroy(t);
            t = null;
        }

        // Destination-pick reticle, baked into one texture so every ring is exactly concentric
        private Texture2D m_hoverReticle;
        private float m_hoverScale = -1f;

        // Palette shortcuts (initialised in EnsureMapInit)
        private Color m_cTextMain, m_cTextSoft, m_cTextMuted, m_cAccent, m_cAccentLight, m_cAmber, m_cAmberLight;

        // Navigation icons: Material Symbols Rounded (Apache 2.0) rasterised into embedded PNGs.
        private Texture2D m_iconPin, m_iconNavArrow, m_iconCompass, m_iconCompassNorth, m_iconDisc, m_iconTurnStraight;
        private Texture2D m_iconTurnLeft, m_iconTurnRight, m_iconTurnSlightLeft, m_iconTurnSlightRight;
        private Texture2D m_iconTurnSharpLeft, m_iconTurnSharpRight, m_iconTurnUturn, m_iconTurnArrive;
        private Texture2D m_iconFullscreen, m_iconFullscreenExit, m_iconClose;

        // Extra styles
        private GUIStyle m_boxFrameLine, m_boxMapFrame, m_boxTurnBadge, m_boxTurnBadgeRed;
        private GUIStyle m_boxMapFs, m_boxMapFsHover, m_boxMapFsPressed;
        private GUIStyle m_mapCornerStyle, m_mapCanvasCornerStyle;
        private GUIStyle m_navDist, m_navTurn, m_navSub, m_mapStat, m_mapBig, m_mapBody, m_mapBodyDim, m_mapLegend;
        private GUIStyle m_scaleTxt;

        /// <summary>Loads one pre-rasterised white-alpha navigation icon embedded in the assembly.</summary>
        private Texture2D LoadNavIcon(string name)
        {
            try
            {
                using (Stream stream = typeof(ModUi).Assembly.GetManifestResourceStream("CityHorizon.NavIcons." + name + ".png"))
                {
                    if (stream == null)
                    {
                        CHLog.Warn("Navigation icon missing: " + name);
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
                    tex.name = "CHNavIcon_" + name;
                    if (!tex.LoadImage(data))
                    {
                        CHLog.Warn("Navigation icon decode failed: " + name);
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
                CHLog.Warn("Navigation icon load failed (" + name + "): " + e.Message);
                return null;
            }
        }

        private void EnsureMapInit()
        {
            // v5 neutral vanilla slate palette (kept in step with ModUi.cs)
            m_cTextMain = new Color(0.929f, 0.953f, 0.965f, 1f);
            m_cTextSoft = new Color(0.722f, 0.788f, 0.824f, 1f);
            m_cTextMuted = new Color(0.557f, 0.635f, 0.678f, 1f);
            m_cAccent = new Color(0.286f, 0.776f, 0.933f, 1f);
            m_cAccentLight = new Color(0.510f, 0.878f, 0.988f, 1f);
            m_cAmber = new Color(0.898f, 0.647f, 0.294f, 1f);
            m_cAmberLight = new Color(0.949f, 0.714f, 0.361f, 1f);

            // ---- navigation icons (official Material Symbols Rounded artwork, embedded PNG) ----
            m_iconPin = LoadNavIcon("pin");
            m_iconNavArrow = LoadNavIcon("nav_arrow");
            m_iconCompass = LoadNavIcon("compass");
            m_iconCompassNorth = LoadNavIcon("compass_north");
            m_iconTurnStraight = LoadNavIcon("turn_straight");
            m_iconTurnLeft = LoadNavIcon("turn_left");
            m_iconTurnRight = LoadNavIcon("turn_right");
            m_iconTurnSlightLeft = LoadNavIcon("turn_slight_left");
            m_iconTurnSlightRight = LoadNavIcon("turn_slight_right");
            m_iconTurnSharpLeft = LoadNavIcon("turn_sharp_left");
            m_iconTurnSharpRight = LoadNavIcon("turn_sharp_right");
            m_iconTurnUturn = LoadNavIcon("turn_uturn");
            m_iconTurnArrive = LoadNavIcon("turn_arrive");
            m_iconFullscreen = LoadNavIcon("fullscreen");
            m_iconFullscreenExit = LoadNavIcon("fullscreen_exit");
            m_iconClose = LoadNavIcon("close");
            m_iconDisc = MakeIcon(64, delegate(float x, float y) { return SdCircle(x, y, 0f, 0f, 31f); });

            // ---- styles ----
            m_boxFrameLine = BoxStyle(RoundTex(new Color(1f, 1f, 1f, 0f), new Color(1f, 1f, 1f, 0f), new Color(1f, 1f, 1f, 0.13f), 1, 4), 8);
            // Opaque dark-slate mount around the city-map viewport, matching its 4px rounded mask.
            Color mapBezel = new Color(30f / 255f, 39f / 255f, 43f / 255f, 1f); // #1E272B
            m_boxMapFrame = BoxStyle(RoundTex(mapBezel, mapBezel, new Color(1f, 1f, 1f, 0.12f), 1, 6), 8);
            m_mapCanvasCornerStyle = BoxStyle(Own(MakeCornerMaskTex(4f, mapBezel)), 8);
            // Floating map control: same HUD plate/border/corner family as the rest of the map UI.
            Color fsBg = new Color(42f / 255f, 52f / 255f, 56f / 255f, 0.83f);          // #2A3438
            // Hover/pressed fills are fully opaque: with the layered transition below the
            // button stays at its normal translucency and solidifies smoothly on hover,
            // instead of dipping in opacity mid-crossfade.
            Color fsBgHover = new Color(57f / 255f, 71f / 255f, 77f / 255f, 1f);       // #39474D
            Color fsBgPressed = new Color(31f / 255f, 40f / 255f, 44f / 255f, 1f);     // #1F282C
            m_boxMapFs = BoxStyle(RoundTex(fsBg, fsBg, new Color(1f, 1f, 1f, 0.13f), 1, 4), 8);
            m_boxMapFsHover = BoxStyle(RoundTex(fsBgHover, fsBgHover, new Color(1f, 1f, 1f, 0.26f), 1, 4), 8);
            m_boxMapFsPressed = BoxStyle(RoundTex(fsBgPressed, fsBgPressed, new Color(1f, 1f, 1f, 0.22f), 1, 4), 8);
            m_mapCornerStyle = BoxStyle(Own(MakeCornerMaskTex(4f, new Color(42f / 255f, 52f / 255f, 56f / 255f, 0.83f))), 8);
            Color amberFill = new Color(0.898f, 0.647f, 0.294f, 0.14f);
            Color amberBorder = new Color(0.898f, 0.647f, 0.294f, 0.28f);
            m_boxTurnBadge = BoxStyle(RoundTex(amberFill, amberFill, amberBorder, 1, 10), 10);
            Color redFill = new Color(0.816f, 0.396f, 0.345f, 0.14f);
            Color redBorder = new Color(0.816f, 0.396f, 0.345f, 0.30f);
            m_boxTurnBadgeRed = BoxStyle(RoundTex(redFill, redFill, redBorder, 1, 10), 10);

            m_navDist = NumLabel(18, new Color(0.965f, 0.980f, 0.988f, 1f));
            m_navDist.fontStyle = FontStyle.Bold;
            m_navTurn = BaseLabel(12, new Color(0.80f, 0.86f, 0.89f, 1f));
            m_navSub = BaseLabel(11, m_cTextMuted);
            m_mapStat = NumLabel(28, new Color(0.965f, 0.980f, 0.988f, 1f));
            m_mapStat.fontStyle = FontStyle.Bold;
            m_mapBig = BaseLabel(15, m_cTextMain);
            m_mapBig.fontStyle = FontStyle.Bold;
            m_mapBig.wordWrap = true;
            m_mapBig.alignment = TextAnchor.UpperLeft;
            m_mapBody = BaseLabel(12, m_cTextSoft);
            m_mapBody.wordWrap = true;
            m_mapBody.alignment = TextAnchor.UpperLeft;
            m_mapBodyDim = BaseLabel(12, new Color(0.62f, 0.69f, 0.73f, 1f));
            m_mapBodyDim.wordWrap = true;
            m_mapBodyDim.alignment = TextAnchor.UpperLeft;
            m_mapLegend = BaseLabel(12, m_cTextSoft);
            m_scaleTxt = NumLabel(9, new Color(0.816f, 0.878f, 0.918f, 0.92f));
        }

        // =================================================================== open / close
        private static Vector2 ClampMapCenter(Vector2 c)
        {
            c.x = Mathf.Clamp(c.x, -NavMap.WorldHalf, NavMap.WorldHalf);
            c.y = Mathf.Clamp(c.y, -NavMap.WorldHalf, NavMap.WorldHalf);
            return c;
        }

        public void OpenMap(Vector2 centerWorld)
        {
            bool wasOpen = MapOpen || GarageOpen || SettingsOpen;
            CancelPanelClose();
            // Switching from another panel: run its close hooks (settings save, cursor state).
            if (SettingsOpen) CloseSettingsInternal(false);
            if (GarageOpen) CloseGarageInternal(false);
            CancelPanelSwap();
            MapOpen = true;
            m_mapFullscreen = false;
            m_mapFsPressed = false;
            ResetMapFullscreenAnimation();
            RestartPanelIntro(wasOpen || m_panelAnimNow > 0.05f);
            m_mapCenter = ClampMapCenter(centerWorld);
            m_mapZoom = 0.34f;
            m_mapZoomTarget = 0.34f;
            m_mapZoomAnimating = false;
            m_mapDragging = false;
            m_mapKeyPanning = false;
            m_mapHoverValid = false;
            m_mapHoverPickZoom = -1f;
            m_detailValid = false;
            m_bldValid = false;
            ReleaseBuildingSwapTexture();
            m_bldNextLiveRebuild = 0f;
            m_bldAlpha = -1f;
            m_bNextScan = 0f;
            try { GUIUtility.keyboardControl = 0; } catch { }
        }

        private void CaptureMapCloseVisual()
        {
            if (m_mapFsAnimActive) m_closeMapT = Mathf.Clamp01(m_mapFsAnimNow);
            else m_closeMapT = m_mapFullscreen ? 1f : 0f;
            m_closeMapFsTarget = m_mapFullscreen;
        }

        public void CloseMap()
        {
            CloseMapInternal(true);
        }

        private void CloseMapInternal(bool animate)
        {
            if (!MapOpen) return;
            bool willAnimate = animate && m_animEnabled;
            if (willAnimate)
            {
                CancelPanelClose();
                CaptureMapCloseVisual();
                BeginPanelClose(PanelKindMap);
            }
            else
            {
                CancelPanelClose();
            }
            MapOpen = false;
            m_mapFullscreen = false;
            ResetMapLayerBackoff();
            m_mapFsPressed = false;
            ResetMapFullscreenAnimation();
            m_mapDragging = false;
            m_mapKeyPanning = false;
            m_mapZoomAnimating = false;
            m_mapZoomTarget = m_mapZoom;
            if (!willAnimate)
            {
                m_mapHoverValid = false;
                m_mapHoverPickZoom = -1f;
                ReleaseBuildingSwapTexture();
            }
            if (Nav == null || !Nav.HasDestination)
            {
                m_turnCardAnim.V = 0f;
                m_turnCardAnim.Frame = -1;
                m_turnCardSlide.V = 1f;
                m_turnCardSlide.Frame = -1;
                m_turnCacheValid = false;
                m_turnSig = -1;
            }
            try
            {
                ModSettings cur = ModSettings.Current;
                if (cur != null && cur.Dirty) cur.Save();
            }
            catch { }
        }

        // =================================================================== minimap + turn card (driving HUD)
        private static string TurnText(TurnKind k)
        {
            switch (k)
            {
                case TurnKind.SlightLeft: return I18n.T("稍向左转", "Slight left");
                case TurnKind.Left: return I18n.T("左转", "Turn left");
                case TurnKind.SharpLeft: return I18n.T("急左转", "Sharp left");
                case TurnKind.SlightRight: return I18n.T("稍向右转", "Slight right");
                case TurnKind.Right: return I18n.T("右转", "Turn right");
                case TurnKind.SharpRight: return I18n.T("急右转", "Sharp right");
                case TurnKind.Uturn: return I18n.T("掉头", "Make a U-turn");
                case TurnKind.Arrive: return I18n.T("到达目的地", "Arrive at destination");
                default: return I18n.T("直行", "Go straight");
            }
        }

        private Texture2D TurnTex(TurnKind k)
        {
            switch (k)
            {
                case TurnKind.SlightLeft: return m_iconTurnSlightLeft;
                case TurnKind.Left: return m_iconTurnLeft;
                case TurnKind.SharpLeft: return m_iconTurnSharpLeft;
                case TurnKind.SlightRight: return m_iconTurnSlightRight;
                case TurnKind.Right: return m_iconTurnRight;
                case TurnKind.SharpRight: return m_iconTurnSharpRight;
                case TurnKind.Uturn: return m_iconTurnUturn;
                case TurnKind.Arrive: return m_iconTurnArrive;
                default: return m_iconTurnStraight;
            }
        }

        private static string EtaText(float seconds)
        {
            if (seconds < 45f) return I18n.T("不到 1 分钟", "<1 min");
            int mins = Mathf.Max(1, Mathf.RoundToInt(seconds / 60f));
            if (mins >= 60)
            {
                int h = mins / 60, m = mins % 60;
                return h + I18n.T(" 小时 ", " h ") + m + I18n.T(" 分钟", " min");
            }
            return mins + I18n.T(" 分钟", " min");
        }

        private static string TurnDistText(float meters)
        {
            if (meters >= 1000f)
                return (meters / 1000f).ToString("0.0", CultureInfo.InvariantCulture) + " km";
            if (meters >= 100f) return (Mathf.RoundToInt(meters / 10f) * 10) + " m";
            return (Mathf.RoundToInt(meters / 5f) * 5) + " m";
        }

        /// <summary>9-slice corner mask: transparent centre, opaque rounded corners matching m_boxDeep.</summary>
        private static Texture2D MakeCornerMaskTex(float radius, Color c)
        {
            const int S = 32;
            Texture2D t = new Texture2D(S, S, TextureFormat.RGBA32, false, true);
            t.hideFlags = HideFlags.HideAndDontSave;
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            float half = S * 0.5f;
            for (int y = 0; y < S; y++)
            {
                float py = y + 0.5f - half;
                for (int x = 0; x < S; x++)
                {
                    float px = x + 0.5f - half;
                    float sd = SdRoundBox(px, py, 0f, 0f, half, half, radius);
                    float inside = Mathf.Clamp01(0.5f - sd);
                    t.SetPixel(x, y, new Color(c.r, c.g, c.b, c.a * (1f - inside)));
                }
            }
            t.Apply();
            return t;
        }

        /// <summary>
        /// Rotates subsequent drawing around a pivot given in the current GUI coordinate space
        /// (local to the active GUI.BeginClip when one is open).
        /// <para>
        /// Do not use <see cref="GUIUtility.RotateAroundPivot"/> here: the mod scales GUI.matrix for the
        /// city's UI scale, and RotateAroundPivot converts the pivot with GUI.matrix temporarily reset to
        /// identity. That mixes unscaled pivot units with the scaled matrix, so rotated content (the
        /// heading-up minimap, route lines, vehicle arrow, compass) orbits far outside its panel and the
        /// clip rectangle no longer holds it. Building the matrix in the same space as the pivot keeps
        /// the pivot fixed and leaves the clip rect exactly where it was.
        /// </para>
        /// </summary>
        private static void RotateGui(float angleDeg, Vector2 pivot, Matrix4x4 baseMatrix, Vector2 clipOrigin)
        {
            // Coordinates inside GUI.BeginClip are translated by the clip's top-left *before* the
            // matrix is applied. The rotation pivot therefore has to live in that shifted space.
            Vector2 p = new Vector2(pivot.x + clipOrigin.x, pivot.y + clipOrigin.y);
            Matrix4x4 toPivot = Matrix4x4.TRS(new Vector3(p.x, p.y, 0f), Quaternion.identity, Vector3.one);
            Matrix4x4 fromPivot = Matrix4x4.TRS(new Vector3(-p.x, -p.y, 0f), Quaternion.identity, Vector3.one);
            Matrix4x4 rot = Matrix4x4.TRS(Vector3.zero, Quaternion.Euler(0f, 0f, angleDeg), Vector3.one);
            GUI.matrix = baseMatrix * toPivot * rot * fromPivot;
        }

        private void DrawRotatedLine(Vector2 p0, Vector2 p1, float thickness, Color color, Texture2D tex, Vector2 clipOrigin)
        {
            float dx = p1.x - p0.x, dy = p1.y - p0.y;
            float len = Mathf.Sqrt(dx * dx + dy * dy);
            if (len < 0.01f) return;
            float ang = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg;
            Matrix4x4 saved = GUI.matrix;
            Color old = GUI.color;
            RotateGui(ang, p0, saved, clipOrigin);
            GUI.color = PageColor(color);
            GUI.DrawTexture(new Rect(p0.x, p0.y - thickness * 0.5f, len + thickness * 0.35f, thickness), tex);
            GUI.color = old;
            GUI.matrix = saved;
        }

        /// <summary>Draws the visible navigation route from a cached antialiased distance-field texture.</summary>
        private void DrawMapRoute(Rect canvas, bool layerAnimating)
        {
            NavRoute route = Nav != null && Nav.HasGuidance ? Nav.Route : null;
            if (route == null || route.Points == null || route.Points.Length < 2) return;
            if (canvas.width < 1f || canvas.height < 1f) return;
            float scale = Mathf.Max(0.01f, m_scale);
            int needW = Mathf.Max(1, Mathf.CeilToInt(canvas.width * scale));
            int needH = Mathf.Max(1, Mathf.CeilToInt(canvas.height * scale));
            bool reallocated = false;
            int capW = needW, capH = needH;
            if (layerAnimating)
            {
                // Map/fullscreen transitions resize the canvas every frame while the centre and
                // zoom stay put. Adopt the settled fullscreen budget up front (during entering's
                // prebuild hold) so the route texture and its raw/dist buffers are not reallocated
                // mid-animation; the texture is centred on the canvas and clipped, so any
                // capacity >= the current canvas works for every frame of the transition.
                int fullW = Mathf.CeilToInt(Mathf.Max(1f, m_vw) * scale);
                int fullH = Mathf.CeilToInt(Mathf.Max(1f, m_vh) * scale);
                if (fullW > capW) capW = fullW;
                if (fullH > capH) capH = fullH;
            }
            if (m_routeTex == null || m_routeW < 1 || m_routeH < 1 || m_routeW < capW || m_routeH < capH)
            {
                AllocateRouteTexture(capW, capH);
                reallocated = true;
            }
            else if (!layerAnimating && (m_routeW > needW + 32 || m_routeH > needH + 32))
            {
                // Back to a smaller settled canvas after exiting fullscreen: reclaim the oversized
                // texture once the transition has finished.
                AllocateRouteTexture(needW, needH);
                reallocated = true;
            }

            bool need = reallocated || !m_routeValid
                || m_routeScale != scale || m_routeCenter != m_mapCenter || m_routeZoom != m_mapZoom
                || m_routeMapVer != Nav.MapVersion || !ReferenceEquals(m_routeRef, route)
                || Mathf.Abs(m_routeProgress - Nav.Progress) >= 0.15f;
            if (need)
            {
                try
                {
                    RebuildRouteTexture(route, m_routeW, m_routeH, scale);
                }
                catch (Exception ex)
                {
                    m_routeValid = false;
                    CHLog.WarnOnce("map_route_tex", "Map route overlay rebuild failed: " + ex.Message);
                    return;
                }
            }
            if (m_routeTex == null) return;
            Color old = GUI.color;
            GUI.color = PageColor(Color.white);
            GUI.BeginClip(new Rect(canvas.x, canvas.y, canvas.width, canvas.height));
            try
            {
                float drawW = m_routeW / scale;
                float drawH = m_routeH / scale;
                float x0 = (canvas.width - drawW) * 0.5f;
                float y0 = (canvas.height - drawH) * 0.5f;
                GUI.DrawTexture(new Rect(x0, y0, drawW, drawH), m_routeTex, ScaleMode.StretchToFill, true);
            }
            finally
            {
                GUI.EndClip();
            }
            GUI.color = old;
        }

        private void AllocateRouteTexture(int tw, int th)
        {
            if (m_routeTex != null) UnityEngine.Object.Destroy(m_routeTex);
            m_routeTex = new Texture2D(tw, th, TextureFormat.RGBA32, false);
            m_routeTex.hideFlags = HideFlags.HideAndDontSave;
            m_routeTex.name = "CityHorizonMapRoute";
            m_routeTex.wrapMode = TextureWrapMode.Clamp;
            m_routeTex.filterMode = FilterMode.Bilinear;
            m_routeW = tw;
            m_routeH = th;
            m_routeRaw = new byte[tw * th * 4];
            m_routeDist = new float[tw * th];
            m_routeTouchedCount = 0;
            m_routeValid = false;
        }

        private void RebuildRouteTexture(NavRoute route, int tw, int th, float scale)
        {
            // Clear only pixels painted by the previous build; the distance array was already
            // reset while composing, but clear it again defensively. A freshly allocated texture
            // starts with m_routeTouchedCount == 0 and zeroed buffers.
            byte[] raw = m_routeRaw;
            float[] dist = m_routeDist;
            int prevCount = Mathf.Min(m_routeTouchedCount, m_routeTouched.Length);
            for (int i = 0; i < prevCount; i++)
            {
                int idx = m_routeTouched[i];
                dist[idx] = 0f;
                int y = idx / tw;
                int x = idx - y * tw;
                int off = ((th - 1 - y) * tw + x) * 4;
                raw[off] = 0; raw[off + 1] = 0; raw[off + 2] = 0; raw[off + 3] = 0;
            }
            m_routeTouchedCount = 0;

            bool useDisplay = route.DisplayPoints != null && route.DisplayCum != null
                && route.DisplayPoints.Length >= 2 && route.DisplayPoints.Length == route.DisplayCum.Length;
            Vector2[] src = useDisplay ? route.DisplayPoints : route.Points;
            float[] segCum = useDisplay ? route.DisplayCum : route.Cum;
            int n = src.Length;
            if (m_routeScreenPts == null || m_routeScreenPts.Length < n) m_routeScreenPts = new Vector2[n];

            float halfW = tw * 0.5f;
            float halfH = th * 0.5f;
            float zoomPix = m_mapZoom * scale;
            for (int i = 0; i < n; i++)
            {
                m_routeScreenPts[i] = new Vector2(
                    halfW + (src[i].x - m_mapCenter.x) * zoomPix,
                    halfH - (src[i].y - m_mapCenter.y) * zoomPix);
            }

            float outerHalf = RouteCasingWidth * 0.5f * scale;
            float fillHalf = RouteCoreWidth * 0.5f * scale;
            if (fillHalf > outerHalf - 0.25f) fillHalf = Mathf.Max(0.1f, outerHalf - 0.25f);
            float stampR = outerHalf + 1.25f;
            float progress = Nav.Progress;
            int tc = 0;
            int[] touched = m_routeTouched;

            for (int i = 1; i < n; i++)
            {
                if (RouteSegPassed(segCum, i, progress)) continue;
                Vector2 a = m_routeScreenPts[i - 1], b = m_routeScreenPts[i];
                float dx = b.x - a.x, dy = b.y - a.y;
                float len2 = dx * dx + dy * dy;
                float minX = Mathf.Min(a.x, b.x) - stampR;
                float maxX = Mathf.Max(a.x, b.x) + stampR;
                float minY = Mathf.Min(a.y, b.y) - stampR;
                float maxY = Mathf.Max(a.y, b.y) + stampR;
                if (maxX < 0f || maxY < 0f || minX > tw || minY > th) continue;
                int x0 = Mathf.Max(0, Mathf.FloorToInt(minX));
                int x1 = Mathf.Min(tw - 1, Mathf.CeilToInt(maxX));
                int y0 = Mathf.Max(0, Mathf.FloorToInt(minY));
                int y1 = Mathf.Min(th - 1, Mathf.CeilToInt(maxY));
                if (x1 < x0 || y1 < y0) continue;
                float invLen2 = len2 > 0.000001f ? 1f / len2 : 0f;
                for (int y = y0; y <= y1; y++)
                {
                    float py = y + 0.5f - a.y;
                    int row = y * tw;
                    for (int x = x0; x <= x1; x++)
                    {
                        float px = x + 0.5f - a.x;
                        float t = invLen2 > 0f ? Mathf.Clamp01((px * dx + py * dy) * invLen2) : 0f;
                        float qx = px - dx * t, qy = py - dy * t;
                        float stored = qx * qx + qy * qy + 1f; // 0 stays "untouched" sentinel
                        int idx = row + x;
                        float cur = dist[idx];
                        if (cur == 0f)
                        {
                            dist[idx] = stored;
                            if (tc == touched.Length) Array.Resize(ref touched, touched.Length * 2);
                            touched[tc++] = idx;
                        }
                        else if (stored < cur)
                        {
                            dist[idx] = stored;
                        }
                    }
                }
            }
            m_routeTouched = touched;
            m_routeTouchedCount = tc;

            float cr = RouteCasingColor.r, cg = RouteCasingColor.g, cb = RouteCasingColor.b, ca = RouteCasingColor.a;
            float fr = RouteCoreColor.r, fg = RouteCoreColor.g, fb = RouteCoreColor.b;
            float edgeOut = outerHalf + 0.5f;
            float edgeFill = fillHalf + 0.5f;
            for (int k = 0; k < tc; k++)
            {
                int idx = touched[k];
                float stored = dist[idx];
                dist[idx] = 0f;
                if (stored <= 0f) continue;
                float d = Mathf.Sqrt(stored - 1f);
                if (d >= edgeOut) continue;
                float covOuter = edgeOut - d;
                if (covOuter > 1f) covOuter = 1f;
                float covFill = edgeFill - d;
                if (covFill < 0f) covFill = 0f;
                else if (covFill > 1f) covFill = 1f;
                float a0 = ca * covOuter;
                float a1 = covFill;
                float invA = a1 + a0 * (1f - a1);
                if (invA <= 0.0001f) continue;
                float wFill = a1 / invA;
                float wCase = a0 * (1f - a1) / invA;
                int y = idx / tw;
                int x = idx - y * tw;
                int off = ((th - 1 - y) * tw + x) * 4;
                raw[off] = (byte)(EncodeRouteSrgb(fr * wFill + cr * wCase) * 255f + 0.5f);
                raw[off + 1] = (byte)(EncodeRouteSrgb(fg * wFill + cg * wCase) * 255f + 0.5f);
                raw[off + 2] = (byte)(EncodeRouteSrgb(fb * wFill + cb * wCase) * 255f + 0.5f);
                int ai = (int)(invA * 255f + 0.5f);
                raw[off + 3] = (byte)(ai > 255 ? 255 : ai);
            }

            m_routeTex.LoadRawTextureData(raw);
            m_routeTex.Apply(false, false);
            m_routeScale = scale;
            m_routeCenter = m_mapCenter;
            m_routeZoom = m_mapZoom;
            m_routeMapVer = Nav.MapVersion;
            m_routeRef = route;
            m_routeProgress = progress;
            m_routeValid = true;
        }

        /// <summary>
        /// The route texture is uploaded as sRGB and decoded by Unity's linear colour space, while
        /// GUI.color values (the old per-segment route) land on screen directly. Gamma-encode the
        /// finished on-screen channel so the baked cyan/casing keep the same visible colour.
        /// </summary>
        private static float EncodeRouteSrgb(float c)
        {
            if (c <= 0f) return 0f;
            if (c >= 1f) return 1f;
            if (c <= 0.0031308f) return 12.92f * c;
            return 1.055f * Mathf.Pow(c, 1f / 2.4f) - 0.055f;
        }

        /// <summary>
        /// Matrix-free thick line for content inside a GUI clip. Rotating GUI.matrix inside a clip
        /// also rotates the clip rectangle in Unity 5.6, so 2D overlays inside clips use overlapping
        /// discs instead of rotated quads.
        /// </summary>
        private static bool ClipEdge(float p, float q, ref float t0, ref float t1)
        {
            if (Mathf.Abs(p) < 0.00001f) return q >= 0f;
            float t = q / p;
            if (p < 0f)
            {
                if (t > t1) return false;
                if (t > t0) t0 = t;
            }
            else
            {
                if (t < t0) return false;
                if (t < t1) t1 = t;
            }
            return true;
        }

        private static bool ClipSegmentRect(Vector2 a, Vector2 b, Rect r, out Vector2 ca, out Vector2 cb)
        {
            ca = a; cb = b;
            float t0 = 0f, t1 = 1f;
            float dx = b.x - a.x, dy = b.y - a.y;
            if (!ClipEdge(-dx, a.x - r.xMin, ref t0, ref t1)) return false;
            if (!ClipEdge(dx, r.xMax - a.x, ref t0, ref t1)) return false;
            if (!ClipEdge(-dy, a.y - r.yMin, ref t0, ref t1)) return false;
            if (!ClipEdge(dy, r.yMax - a.y, ref t0, ref t1)) return false;
            ca = new Vector2(a.x + dx * t0, a.y + dy * t0);
            cb = new Vector2(a.x + dx * t1, a.y + dy * t1);
            return true;
        }

        private void DrawDisc(Vector2 center, float size, Color color, Texture2D disc)
        {
            Color old = GUI.color;
            GUI.color = PageColor(color);
            GUI.DrawTexture(new Rect(center.x - size * 0.5f, center.y - size * 0.5f, size, size), disc, ScaleMode.StretchToFill, true);
            GUI.color = old;
        }

        /// <summary>Draws a square white-alpha icon texture tinted by <paramref name="color"/>, centred on <paramref name="center"/>.</summary>
        private void DrawIcon(Texture2D icon, Vector2 center, float size, Color color)
        {
            if (icon == null) return;
            Color old = GUI.color;
            GUI.color = PageColor(color);
            GUI.DrawTexture(new Rect(center.x - size * 0.5f, center.y - size * 0.5f, size, size), icon, ScaleMode.StretchToFill, true);
            GUI.color = old;
        }

        /// <summary>Draws a soft offset silhouette behind the icon so it stays legible on bright road colours.</summary>
        private void DrawIconShadowed(Texture2D icon, Vector2 center, float size, Color color, float shadowDy, float shadowAlpha)
        {
            if (icon == null) return;
            DrawIcon(icon, center + new Vector2(0f, shadowDy), size, new Color(0f, 0f, 0f, shadowAlpha));
            DrawIcon(icon, center, size, color);
        }

        /// <summary>Rounded amber (or error-red for a broken route) badge holding a manoeuvre icon.</summary>
        private void DrawTurnBadge(Rect r, Texture2D icon, Color iconColor, bool error, float alpha = 1f)
        {
            if (alpha <= 0.002f) return;
            Color old = GUI.color;
            if (alpha < 0.999f) GUI.color = PageColor(1f, 1f, 1f, alpha);
            GUI.Box(r, GUIContent.none, error ? m_boxTurnBadgeRed : m_boxTurnBadge);
            GUI.color = old;
            DrawIcon(icon, r.center, r.height * 0.64f, new Color(iconColor.r, iconColor.g, iconColor.b, iconColor.a * alpha));
        }

        // ---------------- minimap route baked into the minimap texture ----------------
        // Drawing the route with hundreds of overlapping GUI.DrawTexture dots on every OnGUI event
        // (Layout + Repaint + input events per frame) was by far the heaviest IMGUI path during
        // navigation and allocated short-lived arrays for clipping. The route is now composited
        // directly into the 256px minimap pixel buffer before its single texture upload, so screen
        // rendering costs one draw call and the rasteriser only touches pixels along the route.
        private void OverlayMinimapRoute(Color32[] px, int size, Vector2 center, float view, float yawDeg, float inner)
        {
            NavRoute route = Nav != null && Nav.HasGuidance ? Nav.Route : null;
            if (route == null || route.Points == null || route.Points.Length < 2) return;
            bool useDisplay = route.DisplayPoints != null && route.DisplayCum != null
                && route.DisplayPoints.Length >= 2 && route.DisplayPoints.Length == route.DisplayCum.Length;
            Vector2[] src = useDisplay ? route.DisplayPoints : route.Points;
            float[] segCum = useDisplay ? route.DisplayCum : route.Cum;
            int n = src.Length;
            if (m_miniRoutePts == null || m_miniRoutePts.Length < n) m_miniRoutePts = new Vector2[n];

            float ppm = size / Mathf.Max(1f, view);
            float half = size * 0.5f;
            float ca = Mathf.Cos(yawDeg * Mathf.Deg2Rad);
            float sa = Mathf.Sin(yawDeg * Mathf.Deg2Rad);
            for (int i = 0; i < n; i++)
            {
                float rx = src[i].x - center.x;
                float rz = src[i].y - center.y;
                m_miniRoutePts[i] = new Vector2(half + (rx * ca - rz * sa) * ppm,
                                                half + (rx * sa + rz * ca) * ppm);
            }

            float texPerGui = size / Mathf.Max(1f, inner);
            // Same two-pass stroke (dark casing, cyan core) as the big map, using the exact same
            // colours/widths. Minimap pixels are stored sRGB-encoded like the base map, so encode
            // the final on-screen channels or the texture decode makes the route look too dark.
            Color casing = RouteCasingColor;
            Color core = RouteCoreColor;
            for (int pass = 0; pass < 2; pass++)
            {
                float radius = (pass == 0 ? RouteCasingWidth : RouteCoreWidth) * 0.5f * texPerGui;
                if (radius < 0.6f) radius = 0.6f;
                Color c = pass == 0 ? casing : core;
                float cr = EncodeRouteSrgb(c.r);
                float cg = EncodeRouteSrgb(c.g);
                float cb = EncodeRouteSrgb(c.b);
                float calpha = c.a;
                Vector2 prev = m_miniRoutePts[0];
                for (int i = 1; i < n; i++)
                {
                    Vector2 cur = m_miniRoutePts[i];
                    if (!RouteSegPassed(segCum, i, Nav.Progress))
                        RasterMinimapCapsule(px, size, prev.x, prev.y, cur.x, cur.y, radius, cr, cg, cb, calpha);
                    prev = cur;
                }
            }
        }

        private static void RasterMinimapCapsule(Color32[] px, int size,
            float ax, float ay, float bx, float by, float radius,
            float cr, float cg, float cb, float calpha)
        {
            float outer = radius + 0.5f;
            float outer2 = outer * outer;
            float inner = radius - 0.5f;
            float inner2 = inner > 0f ? inner * inner : -1f;
            float dx = bx - ax, dy = by - ay;
            float len2 = dx * dx + dy * dy;
            float invLen2 = len2 > 0.0001f ? 1f / len2 : 0f;

            if (Mathf.Abs(dx) >= Mathf.Abs(dy))
            {
                if (Mathf.Abs(dx) < 0.0001f)
                {
                    // Degenerate segment: single round cap.
                    int cx0 = Mathf.Max(0, Mathf.FloorToInt(ax - outer));
                    int cx1 = Mathf.Min(size - 1, Mathf.CeilToInt(ax + outer));
                    int cy0 = Mathf.Max(0, Mathf.FloorToInt(ay - outer));
                    int cy1 = Mathf.Min(size - 1, Mathf.CeilToInt(ay + outer));
                    for (int y = cy0; y <= cy1; y++)
                        for (int x = cx0; x <= cx1; x++)
                            BlendMinimapPixel(px, size, x, y, ax, ay, dx, dy, invLen2, outer, outer2, inner2, cr, cg, cb, calpha);
                    return;
                }
                int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(ax, bx) - outer));
                int x1 = Mathf.Min(size - 1, Mathf.CeilToInt(Mathf.Max(ax, bx) + outer));
                if (x0 > x1) return;
                float invDx = 1f / dx;
                for (int x = x0; x <= x1; x++)
                {
                    float tc = (x + 0.5f - ax) * invDx;
                    if (tc < 0f) tc = 0f; else if (tc > 1f) tc = 1f;
                    float cy = ay + dy * tc;
                    int y0 = Mathf.Max(0, Mathf.FloorToInt(cy - outer));
                    int y1 = Mathf.Min(size - 1, Mathf.CeilToInt(cy + outer));
                    for (int y = y0; y <= y1; y++)
                        BlendMinimapPixel(px, size, x, y, ax, ay, dx, dy, invLen2, outer, outer2, inner2, cr, cg, cb, calpha);
                }
            }
            else
            {
                int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(ay, by) - outer));
                int y1 = Mathf.Min(size - 1, Mathf.CeilToInt(Mathf.Max(ay, by) + outer));
                if (y0 > y1) return;
                float invDy = 1f / dy;
                for (int y = y0; y <= y1; y++)
                {
                    float tc = (y + 0.5f - ay) * invDy;
                    if (tc < 0f) tc = 0f; else if (tc > 1f) tc = 1f;
                    float cx = ax + dx * tc;
                    int x0 = Mathf.Max(0, Mathf.FloorToInt(cx - outer));
                    int x1 = Mathf.Min(size - 1, Mathf.CeilToInt(cx + outer));
                    for (int x = x0; x <= x1; x++)
                        BlendMinimapPixel(px, size, x, y, ax, ay, dx, dy, invLen2, outer, outer2, inner2, cr, cg, cb, calpha);
                }
            }
        }

        private static void BlendMinimapPixel(Color32[] px, int size, int x, int y,
            float ax, float ay, float dx, float dy, float invLen2,
            float outer, float outer2, float inner2,
            float cr, float cg, float cb, float calpha)
        {
            float vx = x + 0.5f - ax;
            float vy = y + 0.5f - ay;
            float t = len2Guard(vx * dx + vy * dy, invLen2);
            float qx = vx - dx * t;
            float qy = vy - dy * t;
            float d2 = qx * qx + qy * qy;
            if (d2 >= outer2) return;
            float cov;
            if (d2 <= inner2) cov = 1f;
            else
            {
                cov = outer - Mathf.Sqrt(d2);
                if (cov <= 0f) return;
                if (cov > 1f) cov = 1f;
            }
            float a = calpha * cov;
            float ia = 1f - a;
            int idx = y * size + x;
            Color32 dst = px[idx];
            px[idx] = new Color32(
                (byte)(cr * a * 255f + dst.r * ia + 0.5f),
                (byte)(cg * a * 255f + dst.g * ia + 0.5f),
                (byte)(cb * a * 255f + dst.b * ia + 0.5f),
                255);
        }

        private static float len2Guard(float dot, float invLen2)
        {
            float t = dot * invLen2;
            return t < 0f ? 0f : (t > 1f ? 1f : t);
        }

        /// <summary>Draws the driving minimap (bottom-left) and the turn-by-turn card above it.</summary>
        private void DrawNavigation(ModSettings s, HudData h)
        {
            if (Nav == null) return;
            if (m_hudAlpha <= 0.002f || m_hudFlyHidden > 0.999f) return;
            const float inset = 6f;
            float inner = Mathf.Round(196f * Mathf.Clamp(s.MinimapScale, 0.8f, 1.4f));
            float outer = inner + inset * 2f;
            float ox = 16f - m_hudFlyHidden * (Mathf.Max(outer, 286f) + 40f);
            float oy = m_vh - 26f - 12f - outer;
            float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0.001f, 0.05f);

            // ---------------- turn card above minimap (stays when the minimap is hidden) ----------------
            float turnTarget = Nav.HasDestination ? 1f : 0f;
            float turnAlpha = StepSmooth(ref m_turnCardAnim, turnTarget, 0.065f);
            float turnBottom = s.MinimapEnabled ? oy - 10f : oy + outer;
            if (Nav.HasDestination || (turnAlpha > 0.002f && m_turnCacheValid))
                DrawTurnCard(s, ox, turnBottom, Mathf.Max(outer, 286f), turnAlpha);

            if (!s.MinimapEnabled) return;

            // ---------------- minimap panel ----------------
            Color oldCol = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, m_hudAlpha);
            GUI.Box(new Rect(ox - 8f, oy - 5f, outer + 16f, outer + 16f), GUIContent.none, m_boxShadow);
            GUI.Box(new Rect(ox, oy, outer, outer), GUIContent.none, m_boxHud);
            Rect ir = new Rect(ox + inset, oy + inset, inner, inner);
            GUI.Box(ir, GUIContent.none, m_boxDeep);

            if (Nav.MinimapReady)
            {
                // While exiting after the vehicle is released, keep showing the last minimap
                // centre/heading/detail instead of jumping to world origin or resampling.
                bool hasVeh = Nav.HasVehicle;
                bool freezeMini = m_hudExiting && !hasVeh;
                Vector2 vpos = hasVeh ? Nav.VehiclePos : (freezeMini ? m_miniTexCenter : Vector2.zero);
                float yaw = hasVeh ? Nav.VehicleYaw : (freezeMini ? m_miniTexYaw : 0f);
                if (!m_miniInit)
                {
                    m_miniInit = true;
                    m_miniYaw = yaw;
                    m_miniView = 470f;
                }
                // OnGUI runs several events per frame (Layout, Repaint, input): advance the
                // smoothed heading / zoom at most once per frame so the motion speed is stable.
                if (m_miniFrame != Time.frameCount)
                {
                    m_miniFrame = Time.frameCount;
                    if (!freezeMini)
                    {
                        float dyaw = Mathf.DeltaAngle(m_miniYaw, yaw);
                        if (Mathf.Abs(dyaw) > 100f) m_miniYaw = yaw;
                        else m_miniYaw = Mathf.LerpAngle(m_miniYaw, yaw, 1f - Mathf.Exp(-dt * 7f));
                        float targetView = 470f;
                        if (s.MinimapAutoZoom)
                        {
                            float sf = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(Mathf.Abs(Nav.VehicleSpeedKmh) / 95f));
                            targetView = Mathf.Lerp(420f, 660f, sf);
                        }
                        m_miniView = Mathf.Lerp(m_miniView, targetView, 1f - Mathf.Exp(-dt * 2.6f));
                    }
                }

                float ppm = inner / m_miniView;
                float shownYaw = s.MinimapHeadingUp ? m_miniYaw : 0f;
                float rot = -shownYaw; // map rotates opposite to heading so heading points up

                // Small upright/rotated minimap texture sampled on the CPU. Using GUI.matrix to
                // rotate the big map inside a clip also rotates the clip rect in Unity 5.6, which
                // made the minimap spill outside its panel and orbit around the wrong point.
                if (m_miniTex == null)
                {
                    m_miniTex = new Texture2D(MiniTexSize, MiniTexSize, TextureFormat.RGBA32, false);
                    m_miniTex.hideFlags = HideFlags.HideAndDontSave;
                    m_miniTex.name = "CityHorizonMiniMap";
                    m_miniTex.wrapMode = TextureWrapMode.Clamp;
                    m_miniTex.filterMode = FilterMode.Bilinear;
                    m_miniPx = new Color32[MiniTexSize * MiniTexSize];
                }
                NavRoute routeNow = Nav.HasGuidance ? Nav.Route : null;
                bool routeChanged = !ReferenceEquals(m_miniTexRoute, routeNow);
                // Resample only once the view has moved by something visible on screen. At
                // 300 km/h the old 0.35 m threshold resampled + uploaded all 256x256 pixels on
                // every frame; 0.75 map texels (~1.2-1.9 m at the normal/auto zoom) keeps the
                // background within a sub-pixel of the arrow while cutting uploads to ~30 Hz.
                float texelWorld = m_miniView / MiniTexSize;
                float moveEps = Mathf.Max(0.35f, texelWorld * 0.75f);
                bool miniDirty = m_miniTexMapVer != Nav.MinimapVersion
                                 || m_miniTexNavVer != Nav.MapVersion
                                 || routeChanged
                                 || (vpos - m_miniTexCenter).sqrMagnitude > moveEps * moveEps
                                 || Mathf.Abs(Mathf.DeltaAngle(m_miniTexYaw, shownYaw)) > 0.3f
                                 || Mathf.Abs(m_miniTexView - m_miniView) > 1.5f;
                // Do not resample 256x256 minimap pixels while the HUD is sliding/fading out:
                // the texture is only visible for a quarter second and is already frozen (or can
                // stay one frame stale for that long) without affecting the exit animation.
                if (!m_hudExiting && !freezeMini && miniDirty && m_miniTexFrame != Time.frameCount)
                {
                    m_miniTexFrame = Time.frameCount;
                    if (Nav.SampleMinimap(m_miniPx, MiniTexSize, vpos, m_miniView, shownYaw))
                    {
                        OverlayMinimapRoute(m_miniPx, MiniTexSize, vpos, m_miniView, shownYaw, inner);
                        m_miniTex.SetPixels32(m_miniPx);
                        m_miniTex.Apply(false, false);
                        m_miniTexCenter = vpos;
                        m_miniTexYaw = shownYaw;
                        m_miniTexView = m_miniView;
                        m_miniTexMapVer = Nav.MinimapVersion;
                        m_miniTexNavVer = Nav.MapVersion;
                        m_miniTexRoute = routeNow;
                    }
                }

                Vector2 half = new Vector2(inner * 0.5f, inner * 0.5f);
                Vector2 mapClip = new Vector2(ir.x, ir.y);
                GUI.BeginClip(ir);
                try
                {
                    // ---- map texture (already rotated on the CPU, drawn unrotated) ----
                    Color oc = GUI.color;
                    GUI.color = new Color(1f, 1f, 1f, m_hudAlpha);
                    GUI.DrawTexture(new Rect(0f, 0f, inner, inner), m_miniTex, ScaleMode.StretchToFill, false);
                    GUI.color = oc;

                    // world -> minimap local coordinates (heading-up aware)
                    float cosR = Mathf.Cos(rot * Mathf.Deg2Rad), sinR = Mathf.Sin(rot * Mathf.Deg2Rad);

                    // ---- destination marker (edge arrow when off-view, pin when visible) ----
                    if (Nav.HasDestination)
                    {
                        Vector2 dest = Nav.Route != null ? Nav.Route.DestPos : Nav.Destination;
                        float dx = (dest.x - vpos.x) * ppm;
                        float dy = -(dest.y - vpos.y) * ppm;
                        Vector2 rel = new Vector2(dx * cosR - dy * sinR, dx * sinR + dy * cosR);
                        float limit = inner * 0.5f - 13f;
                        float maxAbs = Mathf.Max(Mathf.Abs(rel.x), Mathf.Abs(rel.y));
                        bool clamped = false;
                        if (maxAbs > limit && maxAbs > 0.001f)
                        {
                            rel *= limit / maxAbs;
                            clamped = true;
                        }
                        Vector2 dp = half + rel;
                        if (clamped)
                        {
                            // Off-map: a small amber arrow hugging the edge, pointing toward the destination.
                            float ang = Mathf.Atan2(rel.y, rel.x) * Mathf.Rad2Deg + 90f;
                            Matrix4x4 savedEdge = GUI.matrix;
                            RotateGui(ang, dp, savedEdge, mapClip);
                            DrawIconShadowed(m_iconNavArrow, dp, 12f, new Color(m_cAmber.r, m_cAmber.g, m_cAmber.b, 0.96f), 1.0f, 0.5f);
                            GUI.matrix = savedEdge;
                        }
                        else
                        {
                            // Tip-anchored outline pin with a light offset shadow instead of the old dark coin.
                            float ps = 26f;
                            Vector2 pc = new Vector2(dp.x, dp.y + 2f - ps * 0.5f);
                            DrawIconShadowed(m_iconPin, pc, ps, m_cAmber, 1.8f, 0.6f);
                        }
                    }

                    // ---- vehicle marker: white solid dart on a dark disc with a faint cyan rim ----
                    Matrix4x4 savedArrow = GUI.matrix;
                    if (!s.MinimapHeadingUp) RotateGui(yaw, half, savedArrow, mapClip);
                    DrawDisc(half, 32f, new Color(0.286f, 0.776f, 0.933f, 0.32f), m_iconDisc);
                    DrawDisc(half, 30f, new Color(0.035f, 0.063f, 0.090f, 0.86f), m_iconDisc);
                    DrawIcon(m_iconNavArrow, half, 18f, new Color(0.969f, 0.988f, 1f, 1f));
                    GUI.matrix = savedArrow;

                    // ---- scale text (bottom-left, follows live zoom) ----
                    float scaleDist = 80f / Mathf.Max(0.0001f, ppm);
                    int scaleKey = scaleDist >= 950f
                        ? 100000 + Mathf.RoundToInt(scaleDist / 100f)
                        : Mathf.Max(50, Mathf.RoundToInt(scaleDist / 50f));
                    if (scaleKey != m_scaleTxtKey)
                    {
                        m_scaleTxtKey = scaleKey;
                        m_scaleTxtCache = scaleDist >= 950f
                            ? (Mathf.Round(scaleDist / 100f) / 10f).ToString("0.0", CultureInfo.InvariantCulture) + " km"
                            : Mathf.Max(50, Mathf.RoundToInt(scaleDist / 50f) * 50) + " m";
                    }
                    string scaleTxt = m_scaleTxtCache;
                    Rect sr = new Rect(9f, inner - 22f, 92f, 14f);
                    Color oldContent = GUI.contentColor;
                    GUI.contentColor = new Color(0f, 0f, 0f, 0.55f);
                    GUI.Label(new Rect(sr.x + 1f, sr.y + 1f, sr.width, sr.height), scaleTxt, m_scaleTxt);
                    GUI.contentColor = Color.white;
                    GUI.Label(sr, scaleTxt, m_scaleTxt);
                    GUI.contentColor = oldContent;
                }
                finally
                {
                    GUI.EndClip();
                }

                // ---- compass (top-right of minimap): Material explore glyph, needle rotated with heading ----
                const float compassSize = 28f;
                Rect nr = new Rect(ir.x + inner - 8f - compassSize, ir.y + 8f, compassSize, compassSize);
                Vector2 nc = nr.center;
                // The explore needle rests at +45 degrees (north-east); offset it so north points up at yaw 0.
                float compassAng = -45f - (s.MinimapHeadingUp ? m_miniYaw : 0f);
                Matrix4x4 savedN = GUI.matrix;
                RotateGui(compassAng, nc, savedN, Vector2.zero);
                DrawIconShadowed(m_iconCompass, nc, compassSize - 2f, new Color(0.949f, 0.973f, 0.984f, 1f), 1.2f, 0.55f);
                // North half of the needle in the navigation accent cyan; south half stays light grey.
                DrawIcon(m_iconCompassNorth, nc, compassSize - 2f, m_cAccent);
                GUI.matrix = savedN;
            }
            else
            {
                // texture still building
                string loadTxt = I18n.T("地图生成中 ", "Building map ") + Mathf.RoundToInt(Mathf.Clamp01(Nav.MapProgress) * 100f) + "%";
                GUI.Label(new Rect(ir.x, ir.y + inner * 0.5f - 10f, inner, 20f), loadTxt, m_centerTiny);
            }
            // ---- rounded corners mask + hairline frame ----
            GUI.Box(ir, GUIContent.none, m_mapCornerStyle);
            GUI.Box(new Rect(ir.x, ir.y, ir.width, ir.height), GUIContent.none, m_boxFrameLine);
            GUI.color = oldCol;
        }

        private void DrawTurnCard(ModSettings s, float x, float bottom, float width, float alpha)
        {
            if (alpha <= 0.002f || m_hudAlpha <= 0.002f) return;
            const float hcard = 62f;
            float y = bottom - hcard;
            Color oldCol = GUI.color;

            // OnGUI fires Layout, Repaint and input events every frame; build strings/animation
            // state once per frame and reuse it for the remaining events.
            int frame = Time.frameCount;
            if (m_turnCalcFrame != frame)
            {
                m_turnCalcFrame = frame;
                m_turnCalcHidden = false;
                Texture2D icon = null;
                string line1 = "", line2 = "";
                Color iconCol = m_cAmberLight;
                bool iconError = false;
                float slideOff = 0f;
                if (Nav.HasDestination)
                {
                    int sigState = 0;
                    TurnKind sigKind = TurnKind.Continue;
                    float sigCum = 0f;
                    if (Nav.HasGuidance && Nav.Route != null)
                    {
                        TurnKind kind = Nav.NextTurn.Kind;
                        sigKind = kind;
                        sigCum = Nav.NextTurn.Cum;
                        bool straightToDest = kind == TurnKind.Arrive && Nav.RemainingDistance > 40f;
                        icon = straightToDest ? m_iconTurnStraight : TurnTex(kind);
                        if (kind == TurnKind.Arrive)
                        {
                            line1 = NavSystem.FormatDist(Nav.RemainingDistance);
                            line2 = straightToDest
                                ? TurnText(TurnKind.Continue) + " · " + EtaText(Nav.EtaSeconds)
                                : TurnText(kind);
                        }
                        else
                        {
                            line1 = TurnDistText(Nav.NextTurnDistance);
                            line2 = TurnText(kind) + " · " + EtaText(Nav.EtaSeconds);
                        }
                        iconCol = m_cAmberLight;
                    }
                    else if (Nav.RouteFailed)
                    {
                        sigState = 1;
                        icon = m_iconTurnArrive;
                        line1 = I18n.T("路线中断", "Route lost");
                        line2 = I18n.T("无法到达该目的地", "Destination unreachable");
                        iconCol = new Color(0.902f, 0.435f, 0.384f, 1f);
                        iconError = true;
                    }
                    else
                    {
                        sigState = 2;
                        icon = m_iconPin;
                        line1 = I18n.T("正在规划路线…", "Planning route…");
                        line2 = I18n.T("请稍候", "One moment");
                        iconCol = m_cAmberLight;
                    }
                    m_turnIcon = icon;
                    m_turnLine1 = line1;
                    m_turnLine2 = line2;
                    m_turnIconCol = iconCol;
                    m_turnIconError = iconError;
                    m_turnCacheValid = true;
                    int sig = sigState * 73856093;
                    sig = sig * 31 + (int)sigKind;
                    sig = sig * 31 + Mathf.RoundToInt(sigCum * 4f);
                    sig = sig * 31 + (icon != null ? icon.GetHashCode() : 0);
                    if (sig != m_turnSig)
                    {
                        m_turnSig = sig;
                        m_turnCardSlide.V = m_animEnabled ? 0f : 1f;
                        m_turnCardSlide.Frame = -1;
                    }
                    StepSmooth(ref m_turnCardSlide, 1f, 0.055f);
                    slideOff = (1f - Mathf.Clamp01(m_turnCardSlide.V)) * 7f;
                }
                else
                {
                    m_turnSig = -1;
                    if (!m_turnCacheValid)
                    {
                        m_turnCalcHidden = true;
                        return;
                    }
                    icon = m_turnIcon;
                    line1 = m_turnLine1;
                    line2 = m_turnLine2;
                    iconCol = m_turnIconCol;
                    iconError = m_turnIconError;
                }
                m_turnCalcIcon = icon;
                m_turnCalcLine1 = line1;
                m_turnCalcLine2 = line2;
                m_turnCalcIconCol = iconCol;
                m_turnCalcIconError = iconError;
                m_turnCalcSlideOff = slideOff;
            }
            if (m_turnCalcHidden) return;
            Texture2D drawIcon = m_turnCalcIcon;
            string drawLine1 = m_turnCalcLine1;
            string drawLine2 = m_turnCalcLine2;
            Color drawIconCol = m_turnCalcIconCol;
            bool drawIconError = m_turnCalcIconError;
            y += m_turnCalcSlideOff;

            GUI.color = new Color(1f, 1f, 1f, alpha * m_hudAlpha);
            GUI.Box(new Rect(x - 8f, y - 5f, width + 16f, hcard + 14f), GUIContent.none, m_boxShadow);
            GUI.Box(new Rect(x, y, width, hcard), GUIContent.none, m_boxHud);
            DrawTurnBadge(new Rect(x + 13f, y + 13f, 36f, 36f), drawIcon, drawIconCol, drawIconError, alpha);

            GUI.Label(new Rect(x + 58f, y + 6f, width - 68f, 25f), drawLine1, m_navDist);
            GUI.Label(new Rect(x + 58f, y + 30f, width - 68f, 18f), drawLine2, m_navTurn);

            // subtle route progress line
            float pw = width - 28f;
            if (pw > 4f)
            {
                Color pc = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, 0.12f * alpha * m_hudAlpha);
                GUI.DrawTexture(new Rect(x + 14f, y + hcard - 6f, pw, 2f), m_texWhite);
                float frac = (Nav.HasGuidance && Nav.Route != null && Nav.Route.Length > 0.1f)
                    ? Mathf.Clamp01(1f - Nav.RemainingDistance / Nav.Route.Length) : 0f;
                if (frac > 0.003f)
                {
                    GUI.color = new Color(m_cAccent.r, m_cAccent.g, m_cAccent.b, alpha * m_hudAlpha);
                    GUI.DrawTexture(new Rect(x + 14f, y + hcard - 6f, Mathf.Max(2f, pw * frac), 2f), m_texWhite);
                }
                GUI.color = pc;
            }
            GUI.color = oldCol;
        }

        // =================================================================== full city map panel
        private static Rect MapFullscreenButtonRect(Rect canvas)
        {
            const float s = MapFsButtonSize;
            return new Rect(canvas.xMax - MapFsButtonInset - s, canvas.yMax - MapFsButtonInset - s, s, s);
        }

        private void ResetMapFullscreenAnimation()
        {
            m_mapFsAnimActive = false;
            m_mapFsPrebuilding = false;
            m_mapLayerRebuilt = false;
            m_mapFsAnimNow = 0f;
            m_mapFsAnimFrom = 0f;
            m_mapFsAnimStart = 0f;
            m_mapFsAnimDur = 0f;
        }

        /// <summary>Advances the windowed <-> fullscreen map geometry once per painted frame.</summary>
        private void AdvanceMapFullscreenAnimation()
        {
            float target = m_mapFullscreen ? 1f : 0f;
            if (!m_animEnabled)
            {
                m_mapFsAnimActive = false;
                m_mapFsPrebuilding = false;
                m_mapFsAnimNow = target;
                return;
            }
            if (!m_mapFsAnimActive)
            {
                m_mapFsAnimNow = target;
                return;
            }
            if (m_mapFsPrebuilding)
            {
                // Keep the windowed view still until the full-size vector layers have been
                // rasterised, so their one-off build cost never eats into the motion itself.
                m_mapFsAnimNow = m_mapFsAnimFrom;
                return;
            }
            float dur = Mathf.Max(0.001f, m_mapFsAnimDur);
            float u = Mathf.Clamp01((Time.unscaledTime - m_mapFsAnimStart) / dur);
            m_mapFsAnimNow = Mathf.Lerp(m_mapFsAnimFrom, target, TabEaseOut(u));
            if (u >= 1f)
            {
                m_mapFsAnimNow = target;
                m_mapFsAnimActive = false;
            }
        }

        /// <summary>Toggles map fullscreen without moving the current world centre or zoom.</summary>
        private void ToggleMapFullscreen()
        {
            m_mapFullscreen = !m_mapFullscreen;
            m_mapFsPressed = false;
            m_mapDragging = false;
            m_mapKeyPanning = false;
            CancelMapZoomAnimation();
            m_mapHoverValid = false;
            m_mapHoverPickZoom = -1f;

            float target = m_mapFullscreen ? 1f : 0f;
            m_mapFsPrebuilding = false;
            if (!m_animEnabled || Mathf.Abs(m_mapFsAnimNow - target) < 0.0001f)
            {
                m_mapFsAnimActive = false;
                m_mapFsAnimNow = target;
            }
            else
            {
                // Reverse from the current visual progress; scale duration by remaining distance so
                // a mid-flight reversal keeps the same peak speed instead of stalling.
                m_mapFsAnimActive = true;
                m_mapFsAnimFrom = m_mapFsAnimNow;
                m_mapFsAnimStart = Time.unscaledTime;
                m_mapFsAnimDur = Mathf.Max(0.05f, MapFsAnimDuration * Mathf.Abs(target - m_mapFsAnimNow));
                m_mapFsPrebuilding = m_mapFullscreen;
            }
        }

        /// <summary>Esc layer hook: leaves map fullscreen before the map itself is closed.</summary>
        public bool TryExitMapFullscreen()
        {
            if (!MapOpen || !m_mapFullscreen) return false;
            ToggleMapFullscreen();
            return true;
        }

        /// <summary>Consumes pointer events over the floating fullscreen button so map picking never triggers through it.</summary>
        private bool HandleMapFullscreenButton(Rect r)
        {
            Event e = Event.current;
            if (e == null) return false;
            Vector2 mp = e.mousePosition;
            bool over = r.Contains(mp);
            switch (e.type)
            {
                case EventType.MouseDown:
                    if (!over && m_mapFsPressed) m_mapFsPressed = false;
                    if (over)
                    {
                        if (e.button == 0) m_mapFsPressed = true;
                        e.Use();
                        return true;
                    }
                    break;
                case EventType.MouseDrag:
                    if (m_mapFsPressed)
                    {
                        e.Use();
                        return true;
                    }
                    break;
                case EventType.MouseUp:
                    if (m_mapFsPressed)
                    {
                        bool click = e.button == 0 && over;
                        m_mapFsPressed = false;
                        e.Use();
                        if (click) ToggleMapFullscreen();
                        return true;
                    }
                    break;
                case EventType.ScrollWheel:
                    if (over)
                    {
                        e.Use();
                        return true;
                    }
                    break;
            }
            return false;
        }

        private void DrawMapFullscreenButton(Rect r)
        {
            DrawMapFullscreenButton(r, m_mapFullscreen);
        }

        private void DrawMapFullscreenButton(Rect r, bool fullscreenState)
        {
            Event e = Event.current;
            bool hover = !m_pageDrawOnly && e != null && r.Contains(e.mousePosition);
            float hv = StepHover(unchecked((int)0x4D617046), hover, AnimHoverTau);
            float pv = StepHover(unchecked((int)(0x4D617046 ^ 0x5BD1E995)), m_mapFsPressed && !m_pageDrawOnly, AnimPressTau);
            Color oc = GUI.color;
            float hoverA = hv * (1f - pv);
            // Keep the normal translucent plate fully drawn and lay the opaque hover/press
            // plates on top. Alpha then rises .83 → 1.0 monotonically (no transparent dip).
            GUI.color = PageColor(Color.white);
            GUI.Box(r, GUIContent.none, m_boxMapFs);
            if (hoverA > 0.002f) DrawBgTex(r, m_boxMapFs, m_boxMapFsHover.normal.background, hoverA);
            if (pv > 0.002f) DrawBgTex(r, m_boxMapFs, m_boxMapFsPressed.normal.background, pv);
            GUI.color = oc;
            Texture2D icon = fullscreenState ? m_iconFullscreenExit : m_iconFullscreen;
            Color iconCol = Color.Lerp(new Color(0.929f, 0.953f, 0.965f, 0.96f), Color.white, hv);
            iconCol = Color.Lerp(iconCol, new Color(1f, 1f, 1f, 0.76f), pv);
            DrawIcon(icon, r.center, 18f, iconCol);
        }

        private struct MapWindowLayout
        {
            public float px, py, pw, ph;
            public float ix0, ix1, iw;
            public float bodyY, bodyH;
            public Rect mapRect, infoRect, canvas;
        }

        private MapWindowLayout GetMapWindowLayout()
        {
            MapWindowLayout l = new MapWindowLayout();
            l.pw = Mathf.Min(1020f, m_vw - 48f);
            l.ph = Mathf.Min(760f, m_vh - 40f);
            l.px = (m_vw - l.pw) * 0.5f;
            l.py = (m_vh - l.ph) * 0.5f + PanelSlideOffset();
            l.ix0 = l.px + 30f;
            l.ix1 = l.px + l.pw - 30f;
            l.iw = l.ix1 - l.ix0;
            l.bodyY = l.py + 88f;
            l.bodyH = Mathf.Max(120f, l.ph - 88f - 30f);
            const float gap = 20f;
            const float rightW = 252f;
            float mapW = l.iw - rightW - gap;
            l.mapRect = new Rect(l.ix0, l.bodyY, mapW, l.bodyH);
            l.infoRect = new Rect(l.ix0 + mapW + gap, l.bodyY, rightW, l.bodyH);
            l.canvas = new Rect(l.mapRect.x + 6f, l.mapRect.y + 6f, l.mapRect.width - 12f, l.mapRect.height - 12f);
            return l;
        }

        private static Rect LerpRect(Rect a, Rect b, float t)
        {
            return new Rect(Mathf.LerpUnclamped(a.x, b.x, t),
                            Mathf.LerpUnclamped(a.y, b.y, t),
                            Mathf.LerpUnclamped(a.width, b.width, t),
                            Mathf.LerpUnclamped(a.height, b.height, t));
        }

        private void DrawMapPanel(ModSettings s)
        {
            AdvanceMapFullscreenAnimation();
            float t = Mathf.Clamp01(m_mapFsAnimNow);
            if (!m_mapFsAnimActive && t <= 0.0005f)
            {
                DrawMapWindowedPanel(s);
                return;
            }
            if (!m_mapFsAnimActive && t >= 0.9995f)
            {
                DrawMapFullscreenPanel(s);
                return;
            }
            DrawMapFullscreenTransition(s, t);
        }

        private void DrawMapClose(ModSettings s, float closeAlpha)
        {
            Color oldColor = GUI.color;
            Color oldContent = GUI.contentColor;
            float oldPageAlpha = m_pageAlpha;
            bool oldDrawOnly = m_pageDrawOnly;
            bool oldCloseVisual = m_mapCloseVisual;
            m_mapCloseVisual = true;
            m_pageDrawOnly = true;
            m_pageAlpha = closeAlpha;
            GUI.color = new Color(1f, 1f, 1f, closeAlpha);
            GUI.contentColor = Color.white;
            try
            {
                float t = Mathf.Clamp01(m_closeMapT);
                if (t <= 0.0005f) DrawMapCloseWindowed(s);
                else if (t >= 0.9995f) DrawMapCloseFullscreen(s);
                else DrawMapCloseTransition(s, t);
            }
            finally
            {
                GUI.color = oldColor;
                GUI.contentColor = oldContent;
                m_pageAlpha = oldPageAlpha;
                m_pageDrawOnly = oldDrawOnly;
                m_mapCloseVisual = oldCloseVisual;
            }
        }

        private void DrawMapCloseWindowed(ModSettings s)
        {
            DrawDimBackdrop();
            MapWindowLayout l = GetMapWindowLayout();
            bool railOnly = Nav != null && Nav.RailMapOnly;
            WindowChrome(l.px, l.py, l.pw, l.ph, railOnly ? I18n.T("城市地图", "City Map") : I18n.T("城市地图 · 导航", "City Map · Navigation"));
            Rect canvas = l.canvas;
            m_mapCanvasSize = new Vector2(canvas.width, canvas.height);
            Rect fsBtn = MapFullscreenButtonRect(canvas);
            DrawMapCanvas(s, canvas, canvas, false, false, false);
            GUI.Box(canvas, GUIContent.none, m_mapCanvasCornerStyle);
            GUI.Box(canvas, GUIContent.none, m_boxFrameLine);
            DrawMapFullscreenButton(fsBtn, m_closeMapFsTarget);
            DrawMapInfo(s, l.infoRect, canvas);
        }

        private void DrawMapCloseFullscreen(ModSettings s)
        {
            Rect fsCanvas = new Rect(0f, 0f, m_vw, m_vh);
            m_mapCanvasSize = new Vector2(fsCanvas.width, fsCanvas.height);
            Rect fsBtn = MapFullscreenButtonRect(fsCanvas);
            DrawMapCanvas(s, fsCanvas, fsCanvas, true, true, false);
            DrawMapFullscreenButton(fsBtn, m_closeMapFsTarget);
        }

        private void DrawMapCloseTransition(ModSettings s, float t)
        {
            DrawDimBackdrop();
            MapWindowLayout l = GetMapWindowLayout();
            Rect fsCanvas = new Rect(0f, 0f, m_vw, m_vh);
            Rect canvas = LerpRect(l.canvas, fsCanvas, t);
            m_mapCanvasSize = new Vector2(canvas.width, canvas.height);
            bool railOnly = Nav != null && Nav.RailMapOnly;

            WindowChrome(l.px, l.py, l.pw, l.ph, railOnly ? I18n.T("城市地图", "City Map") : I18n.T("城市地图 · 导航", "City Map · Navigation"));
            GUI.Box(l.mapRect, GUIContent.none, m_boxMapFrame);
            DrawMapInfo(s, l.infoRect, l.canvas);

            bool targetFull = m_closeMapFsTarget;
            Rect layerCanvas = targetFull ? fsCanvas : l.canvas;
            DrawMapCanvas(s, canvas, layerCanvas, targetFull, true, true);
            Rect fsBtn = MapFullscreenButtonRect(canvas);
            DrawMapFullscreenButton(fsBtn, targetFull);
        }

        private void DrawMapFullscreenPanel(ModSettings s)
        {
            // Edge-to-edge map: the canvas is the whole game viewport, chrome and sidebar hidden.
            Rect fsCanvas = new Rect(0f, 0f, m_vw, m_vh);
            m_mapCanvasSize = new Vector2(fsCanvas.width, fsCanvas.height);
            Rect fsBtnFull = MapFullscreenButtonRect(fsCanvas);
            if (Event.current == null || Event.current.type == EventType.Repaint)
            {
                UpdateMapKeyboardPan(fsCanvas);
                UpdateMapZoomAnimation(fsCanvas);
            }
            if (HandleMapFullscreenButton(fsBtnFull)) return;
            HandleMapInput(s, fsCanvas, fsBtnFull);
            DrawMapCanvas(s, fsCanvas, fsCanvas, true, true, false);
            DrawMapFullscreenButton(fsBtnFull);
        }

        private void DrawMapWindowedPanel(ModSettings s)
        {
            DrawDimBackdrop();
            MapWindowLayout l = GetMapWindowLayout();
            bool railOnly = Nav != null && Nav.RailMapOnly;
            if (WindowChrome(l.px, l.py, l.pw, l.ph, railOnly ? I18n.T("城市地图", "City Map") : I18n.T("城市地图 · 导航", "City Map · Navigation")))
            {
                CloseMap();
                return;
            }

            Rect canvas = l.canvas;
            m_mapCanvasSize = new Vector2(canvas.width, canvas.height);
            Rect fsBtn = MapFullscreenButtonRect(canvas);

            // Advance the eased wheel zoom once per painted frame, before hover picking / drawing,
            // so every overlay reads the same current transform.
            if (Event.current == null || Event.current.type == EventType.Repaint)
            {
                UpdateMapKeyboardPan(canvas);
                UpdateMapZoomAnimation(canvas);
            }
            if (HandleMapFullscreenButton(fsBtn)) return;
            HandleMapInput(s, canvas, fsBtn);
            DrawMapCanvas(s, canvas, canvas, false, false, false);
            GUI.Box(canvas, GUIContent.none, m_mapCanvasCornerStyle);
            GUI.Box(canvas, GUIContent.none, m_boxFrameLine);
            DrawMapFullscreenButton(fsBtn);
            DrawMapInfo(s, l.infoRect, canvas);
        }

        private void DrawMapFullscreenTransition(ModSettings s, float t)
        {
            MapWindowLayout l = GetMapWindowLayout();
            Rect fsCanvas = new Rect(0f, 0f, m_vw, m_vh);
            Rect canvas = LerpRect(l.canvas, fsCanvas, t);
            m_mapCanvasSize = new Vector2(canvas.width, canvas.height);
            Rect fsBtn = MapFullscreenButtonRect(canvas);

            // Only the fullscreen button stays clickable while the map geometry is moving.
            if (HandleMapFullscreenButton(fsBtn)) return;
            Event ev = Event.current;
            if (ev != null && canvas.Contains(ev.mousePosition)
                && (ev.type == EventType.ScrollWheel || ev.type == EventType.MouseDown
                    || ev.type == EventType.MouseUp || ev.type == EventType.MouseDrag))
                ev.Use();

            DrawDimBackdrop();
            bool railOnly = Nav != null && Nav.RailMapOnly;

            // Draw the window contents underneath without accepting input; the expanding map canvas
            // is painted over them, and the reverse animation naturally reveals them again.
            bool oldDrawOnly = m_pageDrawOnly;
            m_pageDrawOnly = true;
            try
            {
                WindowChrome(l.px, l.py, l.pw, l.ph, railOnly ? I18n.T("城市地图", "City Map") : I18n.T("城市地图 · 导航", "City Map · Navigation"));
                GUI.Box(l.mapRect, GUIContent.none, m_boxMapFrame);
                DrawMapInfo(s, l.infoRect, l.canvas);
            }
            finally
            {
                m_pageDrawOnly = oldDrawOnly;
            }

            // Entering fullscreen prebuilds the larger vector layers once at the final canvas size;
            // leaving reuses that fullsize cache while the viewport shrinks and rebuilds after settling.
            bool entering = m_mapFullscreen;
            Rect layerCanvas = entering ? fsCanvas : l.canvas;
            DrawMapCanvas(s, canvas, layerCanvas, entering, true, true);
            if (entering && m_mapFsPrebuilding && (Event.current == null || Event.current.type == EventType.Repaint))
            {
                // DrawMapCanvas already held geometry at the windowed pose while rebuilding; once a
                // Repaint completes without another layer rebuild the animation clock can start.
                if (!m_mapLayerRebuilt)
                {
                    m_mapFsPrebuilding = false;
                    m_mapFsAnimFrom = m_mapFsAnimNow;
                    m_mapFsAnimStart = Time.unscaledTime;
                    m_mapFsAnimDur = Mathf.Max(0.05f, MapFsAnimDuration * Mathf.Abs(1f - m_mapFsAnimNow));
                }
            }
            DrawMapFullscreenButton(fsBtn);
        }

        /// <summary>True once the whole polyline segment ending at point i lies behind the car.</summary>
        private static bool RouteSegPassed(float[] cum, int i, float progress)
        {
            if (cum == null || progress <= 1.5f) return false;
            if (i <= 0 || i >= cum.Length) return false;
            return cum[i] <= progress - 3f;
        }

        private Vector2 MapScreenToWorld(Vector2 guiPos, Rect canvas)
        {
            float wx = m_mapCenter.x + (guiPos.x - canvas.center.x) / m_mapZoom;
            float wz = m_mapCenter.y - (guiPos.y - canvas.center.y) / m_mapZoom;
            return new Vector2(wx, wz);
        }

        private Vector2 MapWorldToScreen(Vector2 world, Rect canvas)
        {
            return new Vector2(canvas.center.x + (world.x - m_mapCenter.x) * m_mapZoom,
                               canvas.center.y - (world.y - m_mapCenter.y) * m_mapZoom);
        }

        private void UpdateMapHover(Vector2 mp, bool inside, Rect canvas)
        {
            if (!inside || Nav == null || m_mapDragging || m_mapZoomAnimating || Nav.Map == null)
            {
                m_mapHoverValid = false;
                m_mapHoverPickZoom = -1f;
                return;
            }
            // Picking scans every road edge; only redo it when the pointer or the view actually moved.
            if (m_mapHoverPickZoom == m_mapZoom && m_mapHoverPickMouse == mp && m_mapHoverPickCenter == m_mapCenter)
                return;
            m_mapHoverPickZoom = m_mapZoom;
            m_mapHoverPickMouse = mp;
            m_mapHoverPickCenter = m_mapCenter;
            m_mapHoverValid = false;
            Vector2 w = MapScreenToWorld(mp, canvas);
            NavRoadHit hit;
            if (Nav.TryPickRoad(w, Mathf.Max(10f / m_mapZoom, 8f), out hit) && hit.Valid)
            {
                m_mapHoverValid = true;
                m_mapHoverWorld = hit.Point;
            }
        }

        private void HandleMapInput(ModSettings s, Rect canvas, Rect fsButton)
        {
            Event e = Event.current;
            if (e == null) return;
            Vector2 mp = e.mousePosition;
            bool inside = canvas.Contains(mp) && !fsButton.Contains(mp);
            // While the very first texture is still rasterising there is nothing on screen to aim at.
            if (Nav == null || Nav.MapTexture == null)
            {
                if (inside && e.type == EventType.ScrollWheel) e.Use();
                return;
            }
            switch (e.type)
            {
                case EventType.Repaint:
                    UpdateMapHover(mp, inside, canvas);
                    break;

                case EventType.ScrollWheel:
                    if (inside && !m_mapDragging)
                    {
                        float dy = e.delta.y;
                        float ady = Mathf.Abs(dy);
                        if (ady > 0.0001f)
                        {
                            // Notched wheels (|delta| >= 1) are one step per event; fractional
                            // high-resolution wheels / trackpads accumulate proportionally.
                            float steps = ady >= 0.999f
                                ? (dy > 0f ? 1f : -1f)
                                : Mathf.Clamp(dy, -3f, 3f);
                            float factor = steps > 0f ? MapZoomStepIn : MapZoomStepOut;
                            float nz = Mathf.Clamp(m_mapZoomTarget * Mathf.Pow(factor, Mathf.Abs(steps)),
                                                   MapZoomMin, MapZoomMax);
                            if (Mathf.Abs(nz - m_mapZoomTarget) > 0.00005f)
                            {
                                // Pin the world point currently under the cursor while easing.
                                m_mapZoomAnchorScreen = mp;
                                m_mapZoomAnchorWorld = MapScreenToWorld(mp, canvas);
                                m_mapZoomTarget = nz;
                                m_mapZoomAnimating = true;
                            }
                        }
                        e.Use();
                    }
                    break;

                case EventType.MouseDown:
                    if (inside)
                    {
                        if (e.button == 2)
                        {
                            // Grabbing the map stops any remaining zoom glide so panning stays direct.
                            CancelMapZoomAnimation();
                            // Middle mouse pans the map; left mouse is reserved for picking roads.
                            m_mapDragging = true;
                            m_mapDragStart = mp;
                            m_mapDragCenter = m_mapCenter;
                            e.Use();
                        }
                        else if (e.button == 1)
                        {
                            if (Nav != null && Nav.HasDestination) Nav.ClearDestination(true);
                            e.Use();
                        }
                    }
                    break;

                case EventType.MouseDrag:
                    if (m_mapDragging && e.button == 2)
                    {
                        Vector2 d = mp - m_mapDragStart;
                        // Screen Y grows downward while map world Z grows upward: dragging the mouse up
                        // must decrease the world centre so the map pans with the pointer.
                        m_mapCenter = ClampMapCenter(m_mapDragCenter - new Vector2(d.x, -d.y) / m_mapZoom);
                        e.Use();
                    }
                    break;

                case EventType.MouseUp:
                    if (m_mapDragging && e.button == 2)
                    {
                        m_mapDragging = false;
                        e.Use();
                    }
                    else if (!m_mapDragging && e.button == 0 && inside)
                    {
                        e.Use();
                        if (Nav != null)
                        {
                            if (Nav.RailMapOnly)
                            {
                                SetToast(I18n.T("轨道载具不支持道路导航", "Rail vehicles do not support road navigation"), 1.8f);
                                UpdateMapHover(mp, inside, canvas);
                                break;
                            }
                            Vector2 w = MapScreenToWorld(mp, canvas);
                            NavRoadHit hit;
                            if (Nav.TryPickRoad(w, Mathf.Max(16f / m_mapZoom, 9f), out hit) && hit.Valid)
                            {
                                Nav.SetDestination(hit);
                            }
                            else
                            {
                                SetToast(I18n.T("请点击道路设置目的地", "Click on a road to set a destination"), 1.6f);
                            }
                            UpdateMapHover(mp, inside, canvas);
                        }
                    }
                    break;
            }
        }

        /// <summary>WASD pans the map at a constant on-screen speed, so it feels the same at every zoom.</summary>
        private void UpdateMapKeyboardPan(Rect canvas)
        {
            float dx = (Input.GetKey(KeyCode.D) ? 1f : 0f) - (Input.GetKey(KeyCode.A) ? 1f : 0f);
            float dy = (Input.GetKey(KeyCode.W) ? 1f : 0f) - (Input.GetKey(KeyCode.S) ? 1f : 0f);
            if (Mathf.Abs(dx) < 0.001f && Mathf.Abs(dy) < 0.001f)
            {
                m_mapKeyPanning = false;
                return;
            }
            // Like grabbing the map, keyboard panning takes over from any wheel-zoom glide.
            if (m_mapZoomAnimating) CancelMapZoomAnimation();
            float len = Mathf.Sqrt(dx * dx + dy * dy);
            dx /= len;
            dy /= len;
            float speedPx = Mathf.Max(260f, Mathf.Min(canvas.width, canvas.height) * 0.55f);
            float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0f, 0.05f);
            float worldStep = speedPx * dt / Mathf.Max(0.0001f, m_mapZoom);
            // W / D move the view north / east (world +Z / +X), matching screen-up and screen-right.
            m_mapCenter = ClampMapCenter(m_mapCenter + new Vector2(dx, dy) * worldStep);
            m_mapKeyPanning = true;
            m_mapHoverPickZoom = -1f;
        }

        /// <summary>
        /// Advances the eased wheel zoom one painted frame. Interpolation runs in log-zoom space so
        /// each multiplicative notch has the same feel in both directions; the world point under the
        /// cursor at the last wheel tick stays pinned to that screen point for the whole glide.
        /// </summary>
        private void UpdateMapZoomAnimation(Rect canvas)
        {
            if (!m_mapZoomAnimating) return;
            if (m_mapZoomTarget == m_mapZoom)
            {
                m_mapZoomAnimating = false;
                return;
            }
            float dt = Time.unscaledDeltaTime;
            if (dt <= 0f) return;
            if (dt > 0.05f) dt = 0.05f;
            float curLog = Mathf.Log(m_mapZoom);
            float targetLog = Mathf.Log(m_mapZoomTarget);
            float k = 1f - Mathf.Exp(-dt / MapZoomSmoothTau);
            float nextLog = curLog + (targetLog - curLog) * k;
            float nz = Mathf.Exp(nextLog);
            if (Mathf.Abs(targetLog - nextLog) < MapZoomSnapLog)
            {
                nz = m_mapZoomTarget;
                m_mapZoomAnimating = false;
            }
            if (nz != m_mapZoom)
            {
                m_mapZoom = nz;
                float offX = m_mapZoomAnchorScreen.x - canvas.center.x;
                float offY = m_mapZoomAnchorScreen.y - canvas.center.y;
                m_mapCenter = ClampMapCenter(new Vector2(
                    m_mapZoomAnchorWorld.x - offX / m_mapZoom,
                    m_mapZoomAnchorWorld.y + offY / m_mapZoom));
            }
            // While zooming the cached vector layers stay frozen (GPU-scaled); the moment the glide
            // snaps to its target in this frame, DrawMapCanvas sees m_mapZoomAnimating == false and
            // rebuilds the crisp layers immediately, with no artificial settle delay.
        }

        private void CancelMapZoomAnimation()
        {
            m_mapZoomAnimating = false;
            m_mapZoomTarget = m_mapZoom;
        }

        /// <summary>Jumps straight to a zoom level (button shortcuts) and cancels any padded wheel glide.</summary>
        private void SetMapZoomImmediate(float zoom)
        {
            m_mapZoom = Mathf.Clamp(zoom, MapZoomMin, MapZoomMax);
            m_mapZoomTarget = m_mapZoom;
            m_mapZoomAnimating = false;
            m_mapHoverPickZoom = -1f;
        }

        /// <summary>
        /// Chooses the cached world footprint and texel density for a vector layer. The long-side
        /// texel budget stays at its base value on normal displays; when a viewport's physical
        /// long side exceeds it (e.g. 2560 px wide at UI scale 1.75), the budget expands just
        /// enough for one texel per physical pixel, up to the hard cap, while the overscan pan
        /// margin shrinks first. Small footprints therefore remain crisp at rest without growing
        /// the texture budget on 1080p or on smaller windowed map panels.
        /// </summary>
        private void ResolveVectorLayerCover(Rect canvas, int baseMaxTexels,
                                             out float coverW, out float coverH, out float texelScale)
        {
            float viewLongPhys = Mathf.Max(canvas.width, canvas.height) * m_scale;
            float budget = baseMaxTexels;
            if (viewLongPhys > budget)
                budget = Mathf.Min(viewLongPhys, MapLayerHardTexelCap);
            float overscan = Mathf.Clamp(budget / Mathf.Max(1f, viewLongPhys), 1f, MapLayerOverscan);
            coverW = canvas.width * overscan;
            coverH = canvas.height * overscan;
            texelScale = Mathf.Min(m_scale, budget / Mathf.Max(coverW, coverH));
        }

        /// <summary>True when a cached layer's covered world rectangle still contains the whole viewport.</summary>
        private bool LayerCoversViewport(Vector2 cacheCenter, float cacheZoom, float cacheW, float cacheH, Rect canvas)
        {
            if (cacheZoom <= 0f || cacheW <= 0f || cacheH <= 0f) return false;
            float scale = m_mapZoom / cacheZoom;
            float w = cacheW * scale;
            float h = cacheH * scale;
            float x = canvas.width * 0.5f + (cacheCenter.x - m_mapCenter.x) * m_mapZoom - w * 0.5f;
            float y = canvas.height * 0.5f - (cacheCenter.y - m_mapCenter.y) * m_mapZoom - h * 0.5f;
            return x <= 0.01f && y <= 0.01f && x + w >= canvas.width - 0.01f && y + h >= canvas.height - 0.01f;
        }

        /// <summary>
        /// Draws a cached world-space layer at the current pan/zoom entirely on the GPU. During pan and
        /// zoom gestures the cached texture is translated/scaled instead of re-rasterised; a crisp
        /// rebuild runs once the view settles.
        /// </summary>
        private void DrawCachedLayer(Texture2D tex, Vector2 cacheCenter, float cacheZoom, float cacheW, float cacheH,
                                     Rect canvas, Color color, bool pixelSnap = false)
        {
            if (tex == null || cacheZoom <= 0f || cacheW <= 0f || cacheH <= 0f) return;
            float scale = m_mapZoom / cacheZoom;
            float w = cacheW * scale;
            float h = cacheH * scale;
            float x = canvas.width * 0.5f + (cacheCenter.x - m_mapCenter.x) * m_mapZoom - w * 0.5f;
            float y = canvas.height * 0.5f - (cacheCenter.y - m_mapCenter.y) * m_mapZoom - h * 0.5f;
            // At rest the cache is allocated with an exact integer texel size matching its physical
            // footprint. Snap non-zooming draws to physical pixels so bilinear sampling is 1:1 and
            // sharp 1-2 px outlines do not get smeared across two screen pixels. Gestures keep the
            // continuous floating transform so pan/zoom stays smooth.
            if (pixelSnap && Mathf.Abs(scale - 1f) < 0.0001f
                && Mathf.Abs(w * m_scale - tex.width) < 0.25f
                && Mathf.Abs(h * m_scale - tex.height) < 0.25f)
            {
                float px = Mathf.Round((canvas.x + x) * m_scale) / m_scale - canvas.x;
                float py = Mathf.Round((canvas.y + y) * m_scale) / m_scale - canvas.y;
                x = px;
                y = py;
                w = tex.width / m_scale;
                h = tex.height / m_scale;
            }
            GUI.color = PageColor(color);
            GUI.DrawTexture(new Rect(x, y, w, h), tex, ScaleMode.StretchToFill, true);
        }

        /// <summary>Advances the old/new building-layer cross-dissolve and re-uploads the blended frame.</summary>
        private void AdvanceBuildingSwapFade()
        {
            if (!m_bldFadeActive) return;
            if (!m_animEnabled)
            {
                FinishBuildingFade();
                return;
            }
            float dt = Time.unscaledDeltaTime;
            if (dt <= 0f) return;
            if (dt > 0.05f) dt = 0.05f;
            m_bldSwapProgress += dt / BuildingSwapFadeDuration;
            if (m_bldSwapProgress >= 1f)
            {
                FinishBuildingFade();
                return;
            }
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(m_bldSwapProgress));
            if (!BlendBuildingRawAt(t))
            {
                // Skip this frame's upload; the next frame recomputes the blend at its new t.
                CHLog.WarnOnce("map-building-blend", "Map building fade worker failed: " + m_bandWorkerError);
                m_bandWorkerError = null;
                return;
            }
            if (m_bldTex != null && m_bldBlendRaw != null)
            {
                m_bldTex.LoadRawTextureData(m_bldBlendRaw);
                m_bldTex.Apply(false, false);
            }
        }

        private void FinishBuildingFade()
        {
            if (m_bldFadeActive && m_bldTex != null && m_bldRaw != null)
            {
                m_bldTex.LoadRawTextureData(m_bldRaw);
                m_bldTex.Apply(false, false);
            }
            byte[] oldShown = m_bldShownRaw;
            m_bldShownRaw = m_bldRaw;
            m_bldRaw = m_bldBlendRaw ?? oldShown;
            m_bldBlendRaw = null;
            m_bldFadeActive = false;
            m_bldSwapProgress = 1f;
        }

        /// <summary>Drops CPU fade buffers when the map panel closes/reopens.</summary>
        private void ReleaseBuildingSwapTexture()
        {
            m_bldShownRaw = null;
            m_bldAlignedRaw = null;
            m_bldBlendRaw = null;
            m_bldFadeActive = false;
            m_bldSwapProgress = 1f;
        }

        /// <summary>Resamples the previously displayed layer straight-alpha bytes onto the new cache grid.</summary>
        private bool ResampleBuildingRaw(byte[] src, int sw, int sh, float srcPhys, Vector2 srcCenter,
                                         byte[] dst, int dw, int dh, float dstPhys, Vector2 dstCenter,
                                         bool stretchEdges)
        {
            m_rsSrc = src; m_rsDst = dst;
            m_rsSW = sw; m_rsSH = sh; m_rsDW = dw; m_rsDH = dh;
            m_rsStretchEdges = stretchEdges;
            float sx = srcPhys / Mathf.Max(0.0001f, dstPhys);
            float srcOffX = sw * 0.5f - srcCenter.x * srcPhys;
            float srcOffY = sh * 0.5f - srcCenter.y * srcPhys;
            float dstOffX = dw * 0.5f - dstCenter.x * dstPhys;
            float dstOffY = dh * 0.5f - dstCenter.y * dstPhys;
            m_rsStepX = sx; m_rsBaseX = srcOffX - dstOffX * sx;
            m_rsStepY = sx; m_rsBaseY = srcOffY - dstOffY * sx;
            EnsureBandPool();
            return m_bandPool.Run(ResampleBuildingBand);
        }

        private void ResampleBuildingBand(int band, int bands)
        {
            int sw = m_rsSW, sh = m_rsSH, dw = m_rsDW, dh = m_rsDH;
            int y0 = dh * band / bands;
            int y1 = dh * (band + 1) / bands;
            byte[] src = m_rsSrc, dst = m_rsDst;
            int rowBytes = dw * 4;
            int syBase = y0 * rowBytes;
            bool stretch = m_rsStretchEdges;
            // Compute per-row source Y once, then walk X bilinearly. In normal mode anything whose
            // centre falls outside the old cache's texel-edge bounds is transparent: clamping
            // edge texels there would stretch a building cut by the old cache border into a long
            // ghost streak across newly exposed map area. Legacy trail mode keeps that clamp.
            for (int y = y0; y < y1; y++, syBase += rowBytes)
            {
                float syRaw = (y + 0.5f) * m_rsStepY + m_rsBaseY - 0.5f;
                if (!stretch && (syRaw < -0.5f || syRaw > sh - 0.5f))
                {
                    Array.Clear(dst, syBase, rowBytes);
                    continue;
                }
                float sy = Mathf.Clamp(syRaw, 0f, sh - 1f);
                int iy0 = (int)sy;
                int iy1 = iy0 + 1 < sh ? iy0 + 1 : iy0;
                float fy = sy - iy0;
                float wy0 = 1f - fy, wy1 = fy;
                int row0 = iy0 * sw * 4, row1 = iy1 * sw * 4;
                int p = syBase;
                for (int x = 0; x < dw; x++, p += 4)
                {
                    float sxRaw = (x + 0.5f) * m_rsStepX + m_rsBaseX - 0.5f;
                    if (!stretch && (sxRaw < -0.5f || sxRaw > sw - 0.5f))
                    {
                        dst[p] = 0; dst[p + 1] = 0; dst[p + 2] = 0; dst[p + 3] = 0;
                        continue;
                    }
                    float sx = Mathf.Clamp(sxRaw, 0f, sw - 1f);
                    int ix0 = (int)sx;
                    int ix1 = ix0 + 1 < sw ? ix0 + 1 : ix0;
                    float fx = sx - ix0;
                    float w00 = (1f - fx) * wy0, w10 = fx * wy0;
                    float w01 = (1f - fx) * wy1, w11 = fx * wy1;
                    int i00 = row0 + ix0 * 4, i10 = row0 + ix1 * 4;
                    int i01 = row1 + ix0 * 4, i11 = row1 + ix1 * 4;
                    // Straight-alpha channels are filtered independently, matching the old
                    // bilinear-scaled draw this layer used to show during a cache handoff.
                    dst[p] = (byte)(src[i00] * w00 + src[i10] * w10 + src[i01] * w01 + src[i11] * w11 + 0.5f);
                    dst[p + 1] = (byte)(src[i00 + 1] * w00 + src[i10 + 1] * w10 + src[i01 + 1] * w01 + src[i11 + 1] * w11 + 0.5f);
                    dst[p + 2] = (byte)(src[i00 + 2] * w00 + src[i10 + 2] * w10 + src[i01 + 2] * w01 + src[i11 + 2] * w11 + 0.5f);
                    dst[p + 3] = (byte)(src[i00 + 3] * w00 + src[i10 + 3] * w10 + src[i01 + 3] * w01 + src[i11 + 3] * w11 + 0.5f);
                }
            }
        }

        /// <summary>Cross-dissolves old and new building layers in premultiplied space into one raw buffer.</summary>
        private bool BlendBuildingRawAt(float t)
        {
            m_bldFadeT = Mathf.Clamp01(t);
            m_bldFadeW = m_bldW;
            m_bldFadeH = m_bldH;
            EnsureBandPool();
            return m_bandPool.Run(BlendBuildingBand);
        }

        private void BlendBuildingBand(int band, int bands)
        {
            int w = m_bldFadeW, h = m_bldFadeH;
            int y0 = h * band / bands;
            int y1 = h * (band + 1) / bands;
            int start = y0 * w * 4, count = (y1 - y0) * w * 4;
            byte[] oldRaw = m_bldAlignedRaw, newRaw = m_bldRaw, outRaw = m_bldBlendRaw;
            Array.Clear(outRaw, start, count);
            float t = m_bldFadeT, u = 1f - t;
            int end = start + count;
            for (int i = start; i < end; i += 4)
            {
                int oa = oldRaw[i + 3], na = newRaw[i + 3];
                if ((oa | na) == 0) continue;
                float w0 = oa * u, w1 = na * t;
                float sum = w0 + w1;
                if (sum <= 0.0001f) continue;
                float inv = 1f / sum;
                outRaw[i] = (byte)((oldRaw[i] * w0 + newRaw[i] * w1) * inv + 0.5f);
                outRaw[i + 1] = (byte)((oldRaw[i + 1] * w0 + newRaw[i + 1] * w1) * inv + 0.5f);
                outRaw[i + 2] = (byte)((oldRaw[i + 2] * w0 + newRaw[i + 2] * w1) * inv + 0.5f);
                int a = (int)(sum + 0.5f);
                outRaw[i + 3] = (byte)(a > 255 ? 255 : a);
            }
        }

        private void DrawMapCanvas(ModSettings s, Rect canvas, Rect cacheCanvas,
                                   bool fullscreenLayerBudget, bool fullscreenLook, bool layerAnimating)
        {
            // DrawMapPanel runs for Layout/input events too; rasterising or uploading textures on
            // those passes wastes a full extra rebuild per frame. Paint only on Repaint.
            if (Event.current != null && Event.current.type != EventType.Repaint) return;
            m_mapLayerRebuilt = false;
            Color old = GUI.color;
            if (fullscreenLook)
            {
                GUI.color = PageColor(19f / 255f, 28f / 255f, 32f / 255f, 1f); // #131C20, matches map land base
                GUI.DrawTexture(canvas, m_texWhite, ScaleMode.StretchToFill, true);
                GUI.color = old;
            }
            if (Nav == null || Nav.MapTexture == null)
            {
                float prog = Nav != null ? Mathf.Clamp01(Nav.MapProgress) : 0f;
                GUI.Label(new Rect(canvas.x + 20f, canvas.y + canvas.height * 0.5f - 34f, canvas.width - 40f, 26f),
                    I18n.T("正在生成城市地图…", "Building city map…"), m_center);
                GUI.Label(new Rect(canvas.x + 20f, canvas.y + canvas.height * 0.5f - 2f, canvas.width - 40f, 20f),
                    Mathf.RoundToInt(prog * 100f) + "%", m_centerTiny);
                Rect bar = new Rect(canvas.center.x - 120f, canvas.y + canvas.height * 0.5f + 28f, 240f, 3f);
                GUI.color = PageColor(1f, 1f, 1f, 0.12f);
                GUI.DrawTexture(bar, m_texWhite);
                GUI.color = PageColor(m_cAccent);
                GUI.DrawTexture(new Rect(bar.x, bar.y, Mathf.Max(1f, bar.width * prog), bar.height), m_texWhite);
                GUI.color = old;
                return;
            }

            // ---- building layer fade: follows the map zoom, eased over time so wheel steps read as one motion ----
            float bldTarget = BuildingTargetAlpha(s);
            if (m_bldAlpha < 0f) m_bldAlpha = bldTarget;
            else if (m_bldAlpha != bldTarget)
            {
                float bdt = Time.unscaledDeltaTime;
                if (bdt > 0.05f) bdt = 0.05f;
                float bk = 1f - Mathf.Exp(-bdt / BuildingFadeTau);
                m_bldAlpha += (bldTarget - m_bldAlpha) * bk;
                if (Mathf.Abs(bldTarget - m_bldAlpha) < 0.003f) m_bldAlpha = bldTarget;
            }
            AdvanceBuildingSwapFade();
            if (s.MapShowBuildings && m_mapZoom > BuildingFadeZoom && Time.unscaledTime >= m_bNextScan && !m_mapCloseVisual)
                RefreshBuildingSnapshot();

            const float HALF = NavMap.WorldHalf;
            const float WS = NavMap.WorldSize;
            float halfWc = canvas.width * 0.5f, halfHc = canvas.height * 0.5f;

            // ---- base texture (only the visible part of the world) ----
            GUI.BeginClip(canvas);
            try
            {
                float halfW = canvas.width * 0.5f, halfH = canvas.height * 0.5f;
                float wx0 = m_mapCenter.x - halfW / m_mapZoom, wx1 = m_mapCenter.x + halfW / m_mapZoom;
                float wz0 = m_mapCenter.y - halfH / m_mapZoom, wz1 = m_mapCenter.y + halfH / m_mapZoom;
                float cx0 = Mathf.Max(wx0, -HALF), cx1 = Mathf.Min(wx1, HALF);
                float cz0 = Mathf.Max(wz0, -HALF), cz1 = Mathf.Min(wz1, HALF);
                if (cx1 > cx0 && cz1 > cz0)
                {
                    Rect dst = new Rect(halfW + (cx0 - m_mapCenter.x) * m_mapZoom,
                                        halfH - (cz1 - m_mapCenter.y) * m_mapZoom,
                                        (cx1 - cx0) * m_mapZoom, (cz1 - cz0) * m_mapZoom);
                    Rect uv = new Rect((cx0 + HALF) / WS, (cz0 + HALF) / WS, (cx1 - cx0) / WS, (cz1 - cz0) / WS);
                    GUI.color = PageColor(Color.white);
                    GUI.DrawTextureWithTexCoords(dst, Nav.MapTexture, uv, true);
                    GUI.color = old;
                }
            }
            finally
            {
                GUI.EndClip();
            }

            bool viewSettled = !m_mapDragging && !m_mapKeyPanning && !m_mapZoomAnimating && !layerAnimating;
            bool enteringFullscreen = layerAnimating && m_mapFullscreen;
            bool rebuiltBuilding = false;

            // ---- building footprints: vector overlay between the base map and the vector roads ----
            if (m_bldAlpha > 0.004f && m_bFootCount > 0)
            {
                float bCoverW, bCoverH, bScale;
                ResolveVectorLayerCover(cacheCanvas, fullscreenLayerBudget ? MapFullscreenLayerMaxTexels : MapLayerMaxTexels,
                                        out bCoverW, out bCoverH, out bScale);
                float bPhys = m_mapZoom * bScale;
                int btw = Mathf.Max(1, Mathf.CeilToInt(bCoverW * bScale));
                int bth = Mathf.Max(1, Mathf.CeilToInt(bCoverH * bScale));
                // Tie the cached world footprint to the exact integer texel size so a settled draw
                // maps one texel to one physical pixel instead of being slightly resampled by ceil().
                bCoverW = btw / bScale;
                bCoverH = bth / bScale;
                bool hasCache = m_bldValid && m_bldTex != null;
                // Wheel zoom streams a cheap half-resolution building cover whenever the cached
                // world footprint stops covering the viewport or the scale has drifted enough to
                // look soft. The full-resolution crisp layer still replaces it once the glide
                // settles. Rebuilds are time-gated so a long gesture cannot upload every frame.
                bool zooming = m_mapZoomAnimating;
                float liveScale = bScale * BuildingLiveTexelFactor;
                int ltw = Mathf.Max(1, Mathf.CeilToInt(bCoverW * liveScale));
                int lth = Mathf.Max(1, Mathf.CeilToInt(bCoverH * liveScale));
                float liveCoverW = ltw / liveScale;
                float liveCoverH = lth / liveScale;
                bool cacheCommon = hasCache
                    && m_bldColored == s.MapColorBuildings
                    && m_bldSnapVer == m_bSnapVer && m_bldMapVer == Nav.MapVersion;
                bool cacheFullSized = cacheCommon
                    && m_bldW == btw && m_bldH == bth
                    && m_bldCanvasW == bCoverW && m_bldCanvasH == bCoverH;
                bool cacheLiveSized = cacheCommon && zooming
                    && m_bldW == ltw && m_bldH == lth
                    && m_bldCanvasW == liveCoverW && m_bldCanvasH == liveCoverH;
                bool cacheCompatible = cacheFullSized || cacheLiveSized;
                bool cacheFresh = cacheFullSized
                    && m_bldZoom == m_mapZoom && m_bldPhys == bPhys;
                bool covers = cacheFresh && LayerCoversViewport(m_bldCenter, m_bldZoom, bCoverW, bCoverH, canvas);
                // A palette toggle is not a pan/zoom gesture: rebuild immediately even if the
                // user happens to be dragging or zooming so the checkbox responds at once.
                bool paletteChanged = hasCache && m_bldColored != s.MapColorBuildings;
                bool prebuildFull = enteringFullscreen && !cacheFresh;
                // While dragging or holding WASD, keep streaming a fresh building cover as the view
                // leaves the previous one instead of waiting for the map to stop.
                bool panning = m_mapDragging || m_mapKeyPanning;
                bool coverageOk = cacheCompatible
                    && LayerCoversViewport(m_bldCenter, m_bldZoom, m_bldCanvasW, m_bldCanvasH, canvas);
                float zoomLog = cacheCompatible && m_bldZoom > 0f
                    ? Mathf.Abs(Mathf.Log(m_mapZoom / m_bldZoom)) : float.MaxValue;
                bool liveGateOpen = Time.unscaledTime >= m_bldNextLiveRebuild;
                bool needLive = zooming && liveGateOpen
                    && (!coverageOk || zoomLog >= BuildingLiveZoomLogStep);
                bool allowFull = viewSettled || paletteChanged || prebuildFull
                    || (panning && !zooming) || (!hasCache && !zooming);
                if (!m_mapCloseVisual && !covers && (allowFull || needLive) && Time.unscaledTime >= m_bldRetryAt)
                {
                    bool built;
                    if (allowFull)
                    {
                        // Cross-dissolve the rebuilt crisp layer with the currently displayed one
                        // (blended on the CPU into a single texture, so edges never double-cover).
                        // During a drag, fade only when the legacy trail option is enabled; normal
                        // pan rebuilds swap directly so new areas never lag or ghost.
                        bool legacyTrail = s.MapBuildingTrail;
                        bool crossfade = legacyTrail || viewSettled || paletteChanged;
                        built = RebuildBuildingLayer(btw, bth, bPhys, bScale, bCoverW, bCoverH,
                            s.MapColorBuildings, crossfade, legacyTrail);
                    }
                    else
                    {
                        built = RebuildBuildingLayer(ltw, lth, m_mapZoom * liveScale, liveScale,
                            liveCoverW, liveCoverH, s.MapColorBuildings, false, false);
                        m_bldNextLiveRebuild = Time.unscaledTime + BuildingLiveMinInterval;
                    }
                    if (built)
                    {
                        rebuiltBuilding = true;
                        m_mapLayerRebuilt = true;
                    }
                }
                if (m_bldValid && m_bldTex != null)
                {
                    GUI.BeginClip(canvas);
                    try
                    {
                        DrawCachedLayer(m_bldTex, m_bldCenter, m_bldZoom, m_bldCanvasW, m_bldCanvasH,
                                        canvas, new Color(1f, 1f, 1f, m_bldAlpha), viewSettled);
                    }
                    finally
                    {
                        GUI.EndClip();
                    }
                    GUI.color = old;
                }
            }

            // ---- vector road layer (always on top of buildings) ----
            // Cached as an oversized GPU texture and transformed while panning/zooming so gestures
            // never block on rasterisation; a crisp rebuild runs once the view has settled.
            if (Nav.Map != null && Nav.Map.Edges != null && Nav.Map.Edges.Length > 0)
            {
                float dCoverW, dCoverH, dScale;
                ResolveVectorLayerCover(cacheCanvas, fullscreenLayerBudget ? MapFullscreenLayerMaxTexels : MapLayerMaxTexels,
                                        out dCoverW, out dCoverH, out dScale);
                float dPhys = m_mapZoom * dScale;
                int tw = Mathf.Max(1, Mathf.CeilToInt(dCoverW * dScale));
                int th = Mathf.Max(1, Mathf.CeilToInt(dCoverH * dScale));
                dCoverW = tw / dScale;
                dCoverH = th / dScale;
                bool hasCache = m_detailValid && m_detailTex != null;
                bool cacheFresh = hasCache
                    && m_detailMapVer == Nav.MapVersion
                    && m_detailZoom == m_mapZoom && m_detailPhys == dPhys
                    && m_detailW == tw && m_detailH == th
                    && m_detailCanvasW == dCoverW && m_detailCanvasH == dCoverH;
                bool covers = cacheFresh && LayerCoversViewport(m_detailCenter, m_detailZoom, dCoverW, dCoverH, canvas);
                // When both layers need a full rebuild, rasterise buildings this frame and let the
                // road layer catch up on the next frame rather than stalling one frame twice as long.
                bool prebuildFull = enteringFullscreen && !cacheFresh;
                if (!m_mapCloseVisual && !covers && (viewSettled || !hasCache || prebuildFull) && !rebuiltBuilding
                    && Time.unscaledTime >= m_detailRetryAt)
                {
                    if (RebuildDetailRoads(tw, th, dPhys, dCoverW, dCoverH)) m_mapLayerRebuilt = true;
                }
                if (m_detailValid && m_detailTex != null)
                {
                    GUI.BeginClip(canvas);
                    try
                    {
                        DrawCachedLayer(m_detailTex, m_detailCenter, m_detailZoom, m_detailCanvasW, m_detailCanvasH,
                                        canvas, Color.white, viewSettled);
                    }
                    finally
                    {
                        GUI.EndClip();
                    }
                    GUI.color = old;
                }
            }

            // ---- navigation route overlay: one antialiased distance-field texture, clipped to the map ----
            if (Nav.HasGuidance && Nav.Route != null && Nav.Route.Points != null && Nav.Route.Points.Length >= 2)
                DrawMapRoute(canvas, layerAnimating);

            Vector2 mapClip = new Vector2(canvas.x, canvas.y);
            GUI.BeginClip(canvas);
            try
            {
                // ---- hovered road marker: baked concentric reticle (outline ring + accent ring + dot) ----
                if (m_mapHoverValid && !m_mapDragging)
                {
                    Vector2 hp = new Vector2(halfWc + (m_mapHoverWorld.x - m_mapCenter.x) * m_mapZoom,
                                             halfHc - (m_mapHoverWorld.y - m_mapCenter.y) * m_mapZoom);
                    EnsureHoverReticle();
                    DrawIcon(m_hoverReticle, hp, 32f, Color.white);
                }

                // ---- destination pin (tip anchored to the road, light shadow, no heavy coin) ----
                if (Nav.HasDestination)
                {
                    Vector2 dest = Nav.Route != null ? Nav.Route.DestPos : Nav.Destination;
                    Vector2 dp = new Vector2(halfWc + (dest.x - m_mapCenter.x) * m_mapZoom,
                                             halfHc - (dest.y - m_mapCenter.y) * m_mapZoom);
                    float ps = 28f;
                    Vector2 pc = new Vector2(dp.x, dp.y + 2f - ps * 0.5f);
                    DrawIconShadowed(m_iconPin, pc, ps, m_cAmber, 2f, 0.55f);
                }

                // ---- vehicle marker: white dart on a dark disc, scaled with the map zoom ----
                if (Nav.HasVehicle)
                {
                    Vector2 vp = new Vector2(halfWc + (Nav.VehiclePos.x - m_mapCenter.x) * m_mapZoom,
                                             halfHc - (Nav.VehiclePos.y - m_mapCenter.y) * m_mapZoom);
                    // Sub-linear zoom scaling: 1.0x at the default zoom (0.34 px/m), shrinking at
                    // whole-city views and growing while zooming in, capped at 2.0x.
                    float vs = Mathf.Clamp(Mathf.Pow(m_mapZoom / 0.34f, 0.35f), 0.62f, 2f);
                    Matrix4x4 savedA = GUI.matrix;
                    RotateGui(Nav.VehicleYaw, vp, savedA, mapClip);
                    DrawDisc(vp, 32f * vs, new Color(0.286f, 0.776f, 0.933f, 0.32f), m_iconDisc);
                    DrawDisc(vp, 30f * vs, new Color(0.035f, 0.063f, 0.090f, 0.88f), m_iconDisc);
                    DrawIcon(m_iconNavArrow, vp, 18f * vs, new Color(0.969f, 0.988f, 1f, 1f));
                    GUI.matrix = savedA;
                }
            }
            finally
            {
                GUI.EndClip();
            }
            GUI.color = old;
            if (!fullscreenLook)
                GUI.Box(new Rect(canvas.x, canvas.y, canvas.width, canvas.height), GUIContent.none, m_boxFrameLine);
        }

        // =================================================================== high-zoom vector road layer

        /// <summary>
        /// Rasterises the visible road network into a canvas-sized RGBA texture with analytic
        /// anti-aliasing (float accumulation, straight-alpha output). The texture is oversized by
        /// <see cref="MapLayerOverscan"/> so panning within the margin reuses it untouched, and a
        /// crisp rebuild runs only after the view settles. Geometry, widths, colours and node
        /// stubs mirror <see cref="NavTextureBuilder"/> so this layer sits exactly on the baked one.
        /// </summary>
        private bool RebuildDetailRoads(int tw, int th, float physScale, float coverW, float coverH)
        {
            int n = tw * th;
            if (m_detailR == null || m_detailR.Length != n)
            {
                m_detailR = new float[n];
                m_detailG = new float[n];
                m_detailB = new float[n];
                m_detailA = new float[n];
                m_detailRaw = new byte[n * 4];
            }
            m_drW = tw;
            m_drH = th;
            m_drPhys = physScale;
            m_drOffX = tw * 0.5f - m_mapCenter.x * physScale;
            m_drOffY = th * 0.5f - m_mapCenter.y * physScale;
            CollectDetailStrokes();

            // Rasterise in parallel bands straight into the RGBA32 upload buffer. Band 0 runs on
            // the main thread while the persistent workers take the remaining bands.
            EnsureBandPool();
            if (!m_bandPool.Run(DetailRenderBand))
            {
                // A band failed: keep the previous layer (if any) on screen, never cache the
                // partially rasterised buffer and retry after a short, growing pause.
                CHLog.WarnOnce("map-detail-worker", "Map detail worker failed: " + m_bandWorkerError);
                m_bandWorkerError = null;
                m_detailFailCount++;
                m_detailRetryAt = Time.unscaledTime + Mathf.Min(0.5f * m_detailFailCount, 4f);
                return false;
            }
            m_detailFailCount = 0;
            m_detailRetryAt = 0f;

            if (m_detailTex == null || m_detailTex.width != tw || m_detailTex.height != th)
            {
                if (m_detailTex != null) UnityEngine.Object.Destroy(m_detailTex);
                m_detailTex = new Texture2D(tw, th, TextureFormat.RGBA32, false);
                m_detailTex.hideFlags = HideFlags.HideAndDontSave;
                m_detailTex.name = "CityHorizonMapDetail";
                m_detailTex.wrapMode = TextureWrapMode.Clamp;
                m_detailTex.filterMode = FilterMode.Bilinear;
            }
            // Raw RGBA upload skips Unity's Color32[] -> native pixel conversion and is markedly
            // faster than SetPixels32 for multi-megapixel layers.
            m_detailTex.LoadRawTextureData(m_detailRaw);
            m_detailTex.Apply(false, false);

            m_detailValid = true;
            m_detailMapVer = Nav.MapVersion;
            m_detailW = tw;
            m_detailH = th;
            m_detailCenter = m_mapCenter;
            m_detailZoom = m_mapZoom;
            m_detailPhys = physScale;
            m_detailCanvasW = coverW;
            m_detailCanvasH = coverH;
            return true;
        }

        /// <summary>Transforms the shared ordered road plan into screen-space capsule strokes (main thread).</summary>
        private void CollectDetailStrokes()
        {
            m_drStrokes.Clear();
            NavMap map = Nav.Map;
            if (map == null || map.Edges == null || map.RoadPlan == null) return;
            NavEdge[] edges = map.Edges;
            NavRoadDrawStep[] steps = map.RoadPlan.Steps;
            // Casing: the road fill plus the baked casing ring, with a small extra margin to
            // swallow the softened rim of the magnified baked map.
            float casingPad = (NavTextureBuilder.RoadCasingMargin + 0.35f) * MapTexel * m_drPhys;
            Color32 casingColor = NavTextureBuilder.RoadCasingColor;
            for (int i = 0; i < steps.Length; i++)
            {
                NavRoadDrawStep step = steps[i];
                NavEdge e = edges[step.Edge];
                if (e == null || e.Pts == null || e.Pts.Length < 2) continue;
                int tier = Mathf.Clamp(e.Tier, 0, 3);
                int colorTier = Mathf.Clamp(e.ColorTier, 0, 3);
                if (step.Kind == NavRoadDrawKind.EdgeCasing)
                {
                    if (tier >= 3) continue;
                    float roadR = NavTextureBuilder.TierWidth[tier] * 0.5f * MapTexel * m_drPhys;
                    float r = roadR + casingPad;
                    if (!EdgeOnCanvas(e, r)) continue;
                    float fillInner = roadR - 0.5f;
                    float skip2 = fillInner > 0f ? fillInner * fillInner : -1f;
                    AddEdgeStrokes(e, step.P0, step.P1, r, casingColor.r / 255f, casingColor.g / 255f,
                                   casingColor.b / 255f, 1f, skip2);
                }
                else if (step.Kind == NavRoadDrawKind.EdgeFill)
                {
                    float roadR = NavTextureBuilder.TierWidth[tier] * 0.5f * MapTexel * m_drPhys;
                    if (!EdgeOnCanvas(e, roadR)) continue;
                    Color32 tc = NavTextureBuilder.TierColor[colorTier];
                    AddEdgeStrokes(e, step.P0, step.P1, roadR, tc.r / 255f, tc.g / 255f, tc.b / 255f,
                                   colorTier == 3 ? 0.82f : 1f, -1f);
                }
                else
                {
                    if (tier >= 3) continue; // paths have no casing to patch over
                    float roadR = NavTextureBuilder.TierWidth[tier] * 0.5f * MapTexel * m_drPhys;
                    if (!EdgeOnCanvas(e, roadR)) continue;
                    Color32 tc = NavTextureBuilder.TierColor[colorTier];
                    if (step.Kind == NavRoadDrawKind.JoinFill)
                        AddJoinStroke(e, step.P0, roadR, tc.r / 255f, tc.g / 255f, tc.b / 255f);
                    else
                        AddPatchStroke(e, step, roadR, tc.r / 255f, tc.g / 255f, tc.b / 255f);
                }
            }
        }

        private bool EdgeOnCanvas(NavEdge e, float radius)
        {
            float cx = e.Min.x * m_drPhys + m_drOffX, cy = e.Min.y * m_drPhys + m_drOffY;
            float ex = e.Max.x * m_drPhys + m_drOffX, ey = e.Max.y * m_drPhys + m_drOffY;
            return !(ex + radius < 0f || cx - radius > m_drW || ey + radius < 0f || cy - radius > m_drH);
        }

        private static bool HasStub(Vector2 boundary, Vector2 node)
        {
            return (node - boundary).sqrMagnitude >= 0.04f;
        }

        private void AddEdgeStrokes(NavEdge e, int p0, int p1, float r, float cr, float cg, float cb, float ca, float skip2)
        {
            Vector2[] pts = e.Pts;
            if (pts == null || pts.Length < 2) return;
            int n = pts.Length;
            if (p0 < 0) p0 = 0;
            if (p1 >= n) p1 = n - 1;
            if (p1 <= p0) return;
            float phys = m_drPhys, ox = m_drOffX, oy = m_drOffY;
            DetailStroke s;
            s.r = r; s.cr = cr; s.cg = cg; s.cb = cb; s.ca = ca; s.skip2 = skip2;
            s.ax = s.ay = s.bx = s.by = 0f;
            s.x0 = s.y0 = s.x1 = s.y1 = 0;
            float prevX = pts[p0].x * phys + ox, prevY = pts[p0].y * phys + oy;
            if (e.HasBezier)
            {
                int segCount = n - 1;
                if (segCount > 0)
                {
                    float t0 = p0 / (float)segCount;
                    float t1 = p1 / (float)segCount;
                    // Flatten the exact centreline down to sub-pixel error in the current
                    // rasterisation scale so curved casings stay smooth instead of faceted.
                    float tol = 0.18f / Mathf.Max(phys, 0.001f);
                    Bezier3 sub = e.Bezier.Cut(t0, t1);
                    FlattenBezierStroke(sub.a, sub.b, sub.c, sub.d, tol * tol, s, 0);
                    prevX = pts[p1].x * phys + ox; prevY = pts[p1].y * phys + oy;
                }
            }
            else
            {
                for (int k = p0 + 1; k <= p1; k++)
                {
                    float curX = pts[k].x * phys + ox, curY = pts[k].y * phys + oy;
                    s.ax = prevX; s.ay = prevY; s.bx = curX; s.by = curY;
                    AddDetailStroke(s, m_drStrokes);
                    prevX = curX; prevY = curY;
                }
            }
            // NetSegment beziers stop at the node boundary, so bridge to the node centre to
            // close junctions exactly like the baked map. Only a full edge owns these stubs.
            if (p0 == 0 && HasStub(pts[0], e.StartPos))
            {
                s.ax = pts[0].x * phys + ox; s.ay = pts[0].y * phys + oy;
                s.bx = e.StartPos.x * phys + ox; s.by = e.StartPos.y * phys + oy;
                AddDetailStroke(s, m_drStrokes);
            }
            if (p1 == n - 1 && HasStub(pts[p1], e.EndPos))
            {
                s.ax = pts[p1].x * phys + ox; s.ay = pts[p1].y * phys + oy;
                s.bx = e.EndPos.x * phys + ox; s.by = e.EndPos.y * phys + oy;
                AddDetailStroke(s, m_drStrokes);
            }
        }

        private void FlattenBezierStroke(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3,
                                         float tol2, DetailStroke s, int depth)
        {
            if (depth >= 7
                || (DistSqPointSegmentXZ(p1, p0, p3) <= tol2 && DistSqPointSegmentXZ(p2, p0, p3) <= tol2))
            {
                float ax = p0.x * m_drPhys + m_drOffX, ay = p0.z * m_drPhys + m_drOffY;
                float bx = p3.x * m_drPhys + m_drOffX, by = p3.z * m_drPhys + m_drOffY;
                if ((bx - ax) * (bx - ax) + (by - ay) * (by - ay) >= 0.0001f)
                {
                    s.ax = ax; s.ay = ay; s.bx = bx; s.by = by;
                    AddDetailStroke(s, m_drStrokes);
                }
                return;
            }
            // de Casteljau midpoint split straight from control points (no curve evaluations).
            Vector3 m0 = (p0 + p1) * 0.5f, m1 = (p1 + p2) * 0.5f, m2 = (p2 + p3) * 0.5f;
            Vector3 q0 = (m0 + m1) * 0.5f, q1 = (m1 + m2) * 0.5f;
            Vector3 mid = (q0 + q1) * 0.5f;
            FlattenBezierStroke(p0, m0, q0, mid, tol2, s, depth + 1);
            FlattenBezierStroke(mid, q1, m2, p3, tol2, s, depth + 1);
        }

        private static float DistSqPointSegmentXZ(Vector3 p, Vector3 a, Vector3 b)
        {
            float vx = b.x - a.x, vz = b.z - a.z;
            float wx = p.x - a.x, wz = p.z - a.z;
            float len2 = vx * vx + vz * vz;
            float t = len2 > 0.000001f ? Mathf.Clamp01((wx * vx + wz * vz) / len2) : 0f;
            float dx = wx - vx * t, dz = wz - vz * t;
            return dx * dx + dz * dz;
        }

        private void AddPatchStroke(NavEdge e, NavRoadDrawStep step, float r, float cr, float cg, float cb)
        {
            int last = e.Pts.Length - 1;
            Vector2 a, b;
            if (step.Kind == NavRoadDrawKind.PatchStub)
            {
                a = step.AtStart ? e.StartPos : e.EndPos;
                b = step.AtStart ? e.Pts[0] : e.Pts[last];
            }
            else
            {
                a = step.AtStart ? e.Pts[0] : e.Pts[last];
                b = step.AtStart ? e.Pts[1] : e.Pts[last - 1];
                float maxReach = r / m_drPhys + (NavTextureBuilder.RoadCasingMargin + 0.35f) * MapTexel;
                float dx = b.x - a.x, dy = b.y - a.y;
                float len = Mathf.Sqrt(dx * dx + dy * dy);
                if (len > maxReach && len > 0.0001f)
                {
                    float k = Mathf.Clamp01(maxReach / len);
                    b = a + new Vector2(dx, dy) * k;
                }
            }
            AddDetailSegment(a, b, r, cr, cg, cb, 1f);
        }

        /// <summary>Fill-only seam cover between two height-band pieces of one edge (both directions).</summary>
        private void AddJoinStroke(NavEdge e, int point, float r, float cr, float cg, float cb)
        {
            Vector2[] pts = e.Pts;
            if (pts == null || point < 0 || point >= pts.Length) return;
            float maxReach = r / m_drPhys + (NavTextureBuilder.RoadCasingMargin + 0.35f) * MapTexel;
            Vector2 c = pts[point];
            if (point > 0) AddJoinArm(c, pts[point - 1], r, maxReach, cr, cg, cb);
            if (point + 1 < pts.Length) AddJoinArm(c, pts[point + 1], r, maxReach, cr, cg, cb);
        }

        private void AddJoinArm(Vector2 a, Vector2 b, float r, float maxReach, float cr, float cg, float cb)
        {
            float dx = b.x - a.x, dy = b.y - a.y;
            float len = Mathf.Sqrt(dx * dx + dy * dy);
            if (len < 0.0001f) return;
            float k = Mathf.Min(1f, maxReach / len);
            Vector2 bb = a + new Vector2(dx, dy) * k;
            AddDetailSegment(a, bb, r, cr, cg, cb, 1f);
        }

        private void AddDetailSegment(Vector2 a, Vector2 b, float r, float cr, float cg, float cb, float ca)
        {
            float ax = a.x * m_drPhys + m_drOffX, ay = a.y * m_drPhys + m_drOffY;
            float bx = b.x * m_drPhys + m_drOffX, by = b.y * m_drPhys + m_drOffY;
            if ((bx - ax) * (bx - ax) + (by - ay) * (by - ay) < 0.0001f) return;
            DetailStroke s;
            s.r = r; s.cr = cr; s.cg = cg; s.cb = cb; s.ca = ca; s.skip2 = -1f;
            s.x0 = s.y0 = s.x1 = s.y1 = 0;
            s.ax = ax; s.ay = ay; s.bx = bx; s.by = by;
            AddDetailStroke(s, m_drStrokes);
        }

        /// <summary>Clips a stroke's bounding box to the layer once, and drops fully off-layer segments.</summary>
        private void AddDetailStroke(DetailStroke s, List<DetailStroke> dst)
        {
            float outer = s.r + 0.5f;
            int ry0 = Mathf.FloorToInt(Mathf.Min(s.ay, s.by) - outer);
            int ry1 = Mathf.CeilToInt(Mathf.Max(s.ay, s.by) + outer);
            if (ry1 < 0 || ry0 >= m_drH) return;
            int rx0 = Mathf.FloorToInt(Mathf.Min(s.ax, s.bx) - outer);
            int rx1 = Mathf.CeilToInt(Mathf.Max(s.ax, s.bx) + outer);
            if (rx1 < 0 || rx0 >= m_drW) return;
            s.y0 = ry0 < 0 ? 0 : ry0;
            s.y1 = ry1 >= m_drH ? m_drH - 1 : ry1;
            s.x0 = rx0 < 0 ? 0 : rx0;
            s.x1 = rx1 >= m_drW ? m_drW - 1 : rx1;
            dst.Add(s);
        }

        /// <summary>
        /// Renders one horizontal band of the vector layer: clears its rows and replays the shared
        /// ordered stroke list (complete road chains, junction patches, height-band joins), then
        /// converts premultiplied floats straight into the RGBA32 upload bytes.
        /// </summary>
        private void DetailRenderBand(int band, int bands)
        {
            int tw = m_drW, th = m_drH;
            int y0 = th * band / bands;
            int y1 = th * (band + 1) / bands - 1;
            if (y1 < y0) return;
            int start = y0 * tw, count = (y1 - y0 + 1) * tw;
            float[] sR = m_detailR, sG = m_detailG, sB = m_detailB, sA = m_detailA;
            Array.Clear(sR, start, count);
            Array.Clear(sG, start, count);
            Array.Clear(sB, start, count);
            Array.Clear(sA, start, count);

            for (int i = 0; i < m_drStrokes.Count; i++)
            {
                DetailStroke st = m_drStrokes[i];
                if (st.y1 < y0 || st.y0 > y1) continue;
                DetailCapsule(st, y0, y1);
            }

            byte[] dst = m_detailRaw;
            int end = start + count;
            int p = start << 2;
            for (int i = start; i < end; i++, p += 4)
            {
                float a = sA[i];
                if (a <= 0.003f)
                {
                    dst[p] = 0; dst[p + 1] = 0; dst[p + 2] = 0; dst[p + 3] = 0;
                    continue;
                }
                float inv = 255f / a;
                int r = (int)(sR[i] * inv + 0.5f);
                int g = (int)(sG[i] * inv + 0.5f);
                int b = (int)(sB[i] * inv + 0.5f);
                int al = (int)(a * 255f + 0.5f);
                dst[p] = (byte)(r > 255 ? 255 : r);
                dst[p + 1] = (byte)(g > 255 ? 255 : g);
                dst[p + 2] = (byte)(b > 255 ? 255 : b);
                dst[p + 3] = (byte)(al > 255 ? 255 : al);
            }
        }

        /// <summary>Anti-aliased capsule stroke composited into the premultiplied float buffers, rows clipped to [clipY0, clipY1].</summary>
        private void DetailCapsule(DetailStroke s, int clipY0, int clipY1)
        {
            float ax = s.ax, ay = s.ay, bx = s.bx, by = s.by, r = s.r;
            int y0 = s.y0 < clipY0 ? clipY0 : s.y0;
            int y1 = s.y1 > clipY1 ? clipY1 : s.y1;
            if (y1 < y0) return;
            int x0 = s.x0, x1 = s.x1;
            float outer = r + 0.5f;
            float vx = bx - ax, vy = by - ay;
            float len2 = vx * vx + vy * vy;
            float inv = len2 > 0.0001f ? 1f / len2 : 0f;
            float vxInv = vx * inv, vyInv = vy * inv;
            float outer2 = outer * outer;
            float innerR = r - 0.5f;
            float inner2 = innerR > 0f ? innerR * innerR : -1f;
            float skip2 = s.skip2;
            float alpha = s.ca, cr = s.cr, cg = s.cg, cb = s.cb;
            float solidMul = 1f - alpha;
            float solidR = cr * alpha, solidG = cg * alpha, solidB = cb * alpha;
            float[] rr = m_detailR, gg = m_detailG, bb = m_detailB, aa = m_detailA;
            int tw = m_drW;
            for (int y = y0; y <= y1; y++)
            {
                float py = y + 0.5f - ay;
                int row = y * tw;
                float px = x0 + 0.5f - ax;
                float pyVy = py * vyInv;
                float t = px * vxInv + pyVy;
                for (int x = x0; x <= x1; x++, px += 1f, t += vxInv)
                {
                    float tc = t;
                    if (tc < 0f) tc = 0f; else if (tc > 1f) tc = 1f;
                    float qx = px - vx * tc, qy = py - vy * tc;
                    float d2 = qx * qx + qy * qy;
                    if (d2 >= outer2 || d2 <= skip2) continue;
                    int idx = row + x;
                    if (d2 <= inner2)
                    {
                        // Fully covered core: constant alpha, no square root needed.
                        rr[idx] = solidR + rr[idx] * solidMul;
                        gg[idx] = solidG + gg[idx] * solidMul;
                        bb[idx] = solidB + bb[idx] * solidMul;
                        aa[idx] = alpha + aa[idx] * solidMul;
                        continue;
                    }
                    float cov = outer - Mathf.Sqrt(d2);
                    if (cov <= 0f) continue;
                    if (cov > 1f) cov = 1f;
                    float sa = alpha * cov;
                    float ia = 1f - sa;
                    rr[idx] = cr * sa + rr[idx] * ia;
                    gg[idx] = cg * sa + gg[idx] * ia;
                    bb[idx] = cb * sa + bb[idx] * ia;
                    aa[idx] = sa + aa[idx] * ia;
                }
            }
        }

        // =================================================================== vector building layer

        /// <summary>Target opacity of the building overlay for the current map zoom (0 = hidden).</summary>
        private float BuildingTargetAlpha(ModSettings s)
        {
            if (!s.MapShowBuildings) return 0f;
            float t = (m_mapZoom - BuildingFadeZoom) / (BuildingFullZoom - BuildingFadeZoom);
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f;
            return t * t * (3f - 2f * t);
        }

        private static BuildingKind ClassifyBuilding(BuildingInfo info)
        {
            ItemClass cls = info != null ? info.m_class : null;
            if (cls == null) return BuildingKind.Other;
            switch (cls.m_service)
            {
                case ItemClass.Service.Residential:
                    return BuildingKind.Residential;
                case ItemClass.Service.Commercial:
                case ItemClass.Service.Tourism:
                case ItemClass.Service.Hotel:
                    return BuildingKind.Commercial;
                case ItemClass.Service.Industrial:
                case ItemClass.Service.PlayerIndustry:
                case ItemClass.Service.Fishing:
                    return BuildingKind.Industrial;
                case ItemClass.Service.Office:
                    return BuildingKind.Office;
                case ItemClass.Service.Beautification:
                    return BuildingKind.Park;
                case ItemClass.Service.HealthCare:
                case ItemClass.Service.PoliceDepartment:
                case ItemClass.Service.FireDepartment:
                case ItemClass.Service.Education:
                case ItemClass.Service.PlayerEducation:
                case ItemClass.Service.PublicTransport:
                case ItemClass.Service.Garbage:
                case ItemClass.Service.Water:
                case ItemClass.Service.Electricity:
                case ItemClass.Service.Disaster:
                case ItemClass.Service.ServicePoint:
                    return BuildingKind.PublicService;
                default:
                    return BuildingKind.Other;
            }
        }

        /// <summary>
        /// Re-scans the building buffer (about once every two seconds while the map is open) into a
        /// compact footprint snapshot. A hash over the live footprints bumps the snapshot version so
        /// the cached layer texture is rebuilt only when the city actually changed.
        /// </summary>
        private void RefreshBuildingSnapshot()
        {
            m_bNextScan = Time.unscaledTime + 2f;
            Building[] buf = null;
            try
            {
                BuildingManager bm = Singleton<BuildingManager>.instance;
                if (bm != null) buf = bm.m_buildings.m_buffer;
            }
            catch { }

            int n = 0;
            int hash = 17;
            if (buf != null)
            {
                for (int i = 0; i < buf.Length; i++)
                {
                    Building b = buf[i];
                    if ((b.m_flags & Building.Flags.Created) == 0) continue;
                    if ((b.m_flags & (Building.Flags.Deleted | Building.Flags.Collapsed | Building.Flags.BurnedDown
                                      | Building.Flags.Demolishing | Building.Flags.Hidden)) != 0) continue;
                    if (b.m_parentBuilding != 0) continue; // sub-buildings share the root footprint
                    if (b.m_width == 0 || b.m_length == 0) continue;
                    BuildingInfo info = b.Info;
                    if (info == null) continue;
                    // Map-editor/landscaping rocks use DecorationBuildingAI; they (and similar
                    // decorative helpers) should not be drawn as city buildings on the map.
                    if (info.m_buildingAI is DecorationBuildingAI) continue;
                    if (info.m_class != null && info.m_class.m_service == ItemClass.Service.Natural) continue;
                    // m_width / m_length count 8 m footprint cells: half extents are 4 m per cell.
                    float hw = b.m_width * 4f - BuildingInset;
                    float hl = b.m_length * 4f - BuildingInset;
                    if (hw <= 0.2f || hl <= 0.2f) continue;

                    if (n == m_bFoot.Length) Array.Resize(ref m_bFoot, m_bFoot.Length * 2);
                    float angle = b.m_angle;
                    BuildingKind kind = ClassifyBuilding(info);
                    BuildingFoot f;
                    f.x = b.m_position.x;
                    f.z = b.m_position.z;
                    f.cos = Mathf.Cos(angle);
                    f.sin = Mathf.Sin(angle);
                    f.hw = hw;
                    f.hl = hl;
                    f.kind = kind;
                    m_bFoot[n++] = f;

                    hash = hash * 31 + i;
                    hash = hash * 31 + (int)b.m_width;
                    hash = hash * 31 + (int)b.m_length;
                    hash = hash * 31 + (int)kind;
                    hash = hash * 31 + f.x.GetHashCode();
                    hash = hash * 31 + f.z.GetHashCode();
                    hash = hash * 31 + f.cos.GetHashCode();
                    hash = hash * 31 + f.sin.GetHashCode();
                }
            }
            if (n != m_bFootCount || hash != m_bFootHash)
            {
                m_bFootCount = n;
                m_bFootHash = hash;
                m_bSnapVer++;
            }
        }

        /// <summary>
        /// Rasterises the visible building footprints into a straight-alpha RGBA layer at layer
        /// resolution. Each footprint is an exact rotated rectangle with analytic edge coverage and
        /// a uniform 2 physical-pixel inner outline.
        /// The cached texture is reused across pans via <see cref="DrawCachedLayer"/> and rebuilt
        /// at full resolution once the view settles.
        /// </summary>
        private bool RebuildBuildingLayer(int tw, int th, float phys, float layerScale,
                                          float coverW, float coverH, bool colored, bool crossfade,
                                          bool stretchOldEdges)
        {
            int n = tw * th;
            int rawBytes = n * 4;
            // A running cross-dissolve still reads m_bldRaw as its incoming layer on the following
            // frames (blend + final upload), so rasterising into it now would let a failed rebuild
            // corrupt the layer on screen. Finish the old fade first: it turns m_bldRaw into a spare.
            if (m_bldFadeActive) FinishBuildingFade();
            if (m_bldRaw == null || m_bldRaw.Length != rawBytes) m_bldRaw = new byte[rawBytes];

            float offX = tw * 0.5f - m_mapCenter.x * phys;
            float offY = th * 0.5f - m_mapCenter.y * phys;
            // One physical screen pixel expressed in layer texels (normally exactly 1 texel when
            // the layer is rasterised 1:1 with physical pixels).
            float texelsPerPx = layerScale / Mathf.Max(0.01f, m_scale);
            // Transform and frustum-cull the footprints once on the main thread; workers then
            // rasterise disjoint row bands straight into the RGBA32 upload buffer.
            m_bwW = tw;
            m_bwH = th;
            m_bwPhys = phys;
            m_bwOffX = offX;
            m_bwOffY = offY;
            m_bDrawCount = 0;
            const float pad = 2f;
            for (int k = 0; k < m_bFootCount; k++)
            {
                BuildingFoot f = m_bFoot[k];
                int kindIdx = colored ? (int)f.kind : (int)BuildingKind.Other;
                float cx = f.x * phys + offX;
                float cy = f.z * phys + offY;
                float hw = f.hw * phys;
                float hl = f.hl * phys;
                float ac = Mathf.Abs(f.cos), asn = Mathf.Abs(f.sin);
                float ex = ac * hw + asn * hl;
                float ey = asn * hw + ac * hl;
                if (cx + ex + pad < 0f || cx - ex - pad > tw || cy + ey + pad < 0f || cy - ey - pad > th)
                    continue;

                // Uniform physical-pixel outline for every footprint at every zoom level: never
                // proportional to building size and never narrowed to a 1 px outer hairline.
                float strokeTexels = BuildingStrokePx * texelsPerPx;

                if (m_bDrawCount == m_bDraw.Length) Array.Resize(ref m_bDraw, m_bDraw.Length * 2);
                BldDraw d;
                d.cx = cx; d.cy = cy; d.hw = hw; d.hl = hl;
                d.cos = f.cos; d.sin = f.sin;
                d.ex = ex; d.ey = ey; d.stroke = strokeTexels; d.kind = kindIdx;
                m_bDraw[m_bDrawCount++] = d;
            }

            if (m_bDrawCount == 0)
            {
                Array.Clear(m_bldRaw, 0, rawBytes);
            }
            else
            {
                EnsureBandPool();
                if (!m_bandPool.Run(BuildingRenderBand))
                {
                    // Never cache a partially rasterised layer; keep the old one and retry later.
                    CHLog.WarnOnce("map-building-worker", "Map building worker failed: " + m_bandWorkerError);
                    m_bandWorkerError = null;
                    m_bldFailCount++;
                    m_bldRetryAt = Time.unscaledTime + Mathf.Min(0.5f * m_bldFailCount, 4f);
                    return false;
                }
            }

            // Snapshot the currently displayed CPU bytes before the cache metadata below is replaced.
            byte[] oldDisplay = m_bldFadeActive ? m_bldBlendRaw : m_bldShownRaw;
            int oldW = m_bldW, oldH = m_bldH;
            Vector2 oldCenter = m_bldCenter;
            float oldPhys = m_bldPhys;
            bool doFade = crossfade && m_animEnabled && m_bldValid && m_bldTex != null
                && oldDisplay != null && oldW > 0 && oldH > 0 && oldDisplay.Length == oldW * oldH * 4;
            if (doFade)
            {
                if (m_bldAlignedRaw == null || m_bldAlignedRaw.Length != rawBytes)
                    m_bldAlignedRaw = new byte[rawBytes];
                if (!ResampleBuildingRaw(oldDisplay, oldW, oldH, oldPhys, oldCenter,
                                         m_bldAlignedRaw, tw, th, phys, m_mapCenter, stretchOldEdges))
                {
                    // Degrade to a direct swap instead of fading through a partial resample.
                    CHLog.WarnOnce("map-building-resample", "Map building resample worker failed: " + m_bandWorkerError);
                    m_bandWorkerError = null;
                    doFade = false;
                }
            }

            if (m_bldTex != null && (m_bldTex.width != tw || m_bldTex.height != th))
            {
                UnityEngine.Object.Destroy(m_bldTex);
                m_bldTex = null;
            }
            if (m_bldTex == null) m_bldTex = CreateBuildingTexture(tw, th);
            Texture2D target = m_bldTex;

            m_bldColored = colored;
            m_bldSnapVer = m_bSnapVer;
            m_bldMapVer = Nav.MapVersion;
            m_bldW = tw;
            m_bldH = th;
            m_bldCenter = m_mapCenter;
            m_bldZoom = m_mapZoom;
            m_bldPhys = phys;
            m_bldCanvasW = coverW;
            m_bldCanvasH = coverH;

            bool fadeUploaded = false;
            if (doFade)
            {
                // The just-resampled display buffer is no longer needed as source bytes, so it
                // doubles as the crossfade output buffer (alternating with the raster target).
                if (oldDisplay != null && oldDisplay.Length == rawBytes)
                {
                    m_bldShownRaw = null;
                    m_bldBlendRaw = oldDisplay;
                }
                else
                {
                    m_bldShownRaw = null;
                    if (m_bldBlendRaw == null || m_bldBlendRaw.Length != rawBytes)
                        m_bldBlendRaw = new byte[rawBytes];
                }
                m_bldFadeActive = true;
                m_bldSwapProgress = 0f;
                if (BlendBuildingRawAt(0f))
                {
                    target.LoadRawTextureData(m_bldBlendRaw);
                    fadeUploaded = true;
                }
                else
                {
                    // No usable first blended frame: fall through to a direct swap below.
                    CHLog.WarnOnce("map-building-blend", "Map building fade worker failed: " + m_bandWorkerError);
                    m_bandWorkerError = null;
                }
            }
            if (!fadeUploaded)
            {
                target.LoadRawTextureData(m_bldRaw);
                byte[] scratch = m_bldBlendRaw ?? m_bldShownRaw;
                m_bldShownRaw = m_bldRaw;
                m_bldRaw = scratch;
                m_bldBlendRaw = null;
                m_bldFadeActive = false;
                m_bldSwapProgress = 1f;
            }
            target.Apply(false, false);
            m_bldTex = target;
            m_bldValid = true;
            m_bldFailCount = 0;
            m_bldRetryAt = 0f;
            return true;
        }

        private static Texture2D CreateBuildingTexture(int tw, int th)
        {
            Texture2D tex = new Texture2D(tw, th, TextureFormat.RGBA32, false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.name = "CityHorizonMapBuildings";
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            return tex;
        }

        /// <summary>
        /// Rasterises one horizontal band of the vector building layer. Every band owns a disjoint
        /// byte range of <see cref="m_bldRaw"/>, so workers run lock-free; footprints are processed
        /// in the same order as the original single-threaded pass to keep overlaps deterministic.
        /// </summary>
        private void BuildingRenderBand(int band, int bands)
        {
            int tw = m_bwW, th = m_bwH;
            int y0 = th * band / bands;
            int y1 = th * (band + 1) / bands - 1;
            if (y1 < y0) return;
            int startByte = y0 * tw * 4;
            int byteCount = (y1 - y0 + 1) * tw * 4;
            byte[] raw = m_bldRaw;
            Array.Clear(raw, startByte, byteCount);

            int count = m_bDrawCount;
            if (count == 0) return;
            const float pad = 2f;
            for (int k = 0; k < count; k++)
            {
                BldDraw d = m_bDraw[k];
                int by0 = Mathf.Max(y0, Mathf.FloorToInt(d.cy - d.ey - pad));
                int by1 = Mathf.Min(y1, Mathf.CeilToInt(d.cy + d.ey + pad));
                if (by1 < by0) continue;
                int bx0 = Mathf.Max(0, Mathf.FloorToInt(d.cx - d.ex - pad));
                int bx1 = Mathf.Min(tw - 1, Mathf.CeilToInt(d.cx + d.ex + pad));
                if (bx1 < bx0) continue;

                Color32 fill = BuildingFills[d.kind];
                Color32 line = BuildingLines[d.kind];
                int fr = fill.r, fg = fill.g, fb = fill.b;
                int lr = line.r, lg = line.g, lb = line.b;
                float cx = d.cx, cy = d.cy, hw = d.hw, hl = d.hl, stroke = d.stroke;
                float c = d.cos, s = d.sin;
                for (int y = by0; y <= by1; y++)
                {
                    float dy = y + 0.5f - cy;
                    float dx = bx0 + 0.5f - cx;
                    // World yaw in map space: footprint axes are (cos, sin) and (sin, -cos).
                    float u = dx * c + dy * s;
                    float v = dx * s - dy * c;
                    int b = (y * tw + bx0) << 2;
                    for (int x = bx0; x <= bx1; x++, u += c, v += s, b += 4)
                    {
                        float qx = (u < 0f ? -u : u) - hw;
                        float qy = (v < 0f ? -v : v) - hl;
                        // Exact rotated-box SDF; the sqrt is only needed in the rounded corners.
                        float sd;
                        if (qx > 0f && qy > 0f) sd = Mathf.Sqrt(qx * qx + qy * qy);
                        else sd = qx > qy ? qx : qy;

                        // Separate the footprint's silhouette coverage from the line's share of
                        // that coverage. This keeps the outline crisp without stacked AA halos.
                        float footCov = 0.5f - sd;
                        if (footCov <= 0f) continue;
                        if (footCov > 1f) footCov = 1f;
                        float innerCov = 0.5f - sd - stroke;
                        if (innerCov < 0f) innerCov = 0f;
                        else if (innerCov > 1f) innerCov = 1f;
                        float alpha = footCov;
                        float lineCov = footCov - innerCov;
                        if (lineCov < 0f) lineCov = 0f;
                        if (alpha <= 0f) continue;
                        float lineFrac = lineCov / alpha;
                        if (lineFrac < 0f) lineFrac = 0f;
                        else if (lineFrac > 1f) lineFrac = 1f;

                        if (lineFrac <= 0.0001f)
                        {
                            if (alpha >= 1f)
                            {
                                raw[b] = (byte)fr; raw[b + 1] = (byte)fg; raw[b + 2] = (byte)fb; raw[b + 3] = 255;
                            }
                            else BlendBuildingRaw(raw, b, fr, fg, fb, alpha);
                        }
                        else if (lineFrac >= 0.9999f)
                        {
                            if (alpha >= 1f)
                            {
                                raw[b] = (byte)lr; raw[b + 1] = (byte)lg; raw[b + 2] = (byte)lb; raw[b + 3] = 255;
                            }
                            else BlendBuildingRaw(raw, b, lr, lg, lb, alpha);
                        }
                        else
                        {
                            float cr = fr + (lr - fr) * lineFrac;
                            float cg = fg + (lg - fg) * lineFrac;
                            float cb = fb + (lb - fb) * lineFrac;
                            if (alpha >= 1f)
                            {
                                raw[b] = RoundByte(cr); raw[b + 1] = RoundByte(cg); raw[b + 2] = RoundByte(cb); raw[b + 3] = 255;
                            }
                            else BlendBuildingRaw(raw, b, cr, cg, cb, alpha);
                        }
                    }
                }
            }
        }

        /// <summary>Rounds a non-negative float in byte range and clamps it to 0..255.</summary>
        private static byte RoundByte(float v)
        {
            int i = (int)(v + 0.5f);
            return (byte)(i < 0 ? 0 : (i > 255 ? 255 : i));
        }

        /// <summary>Straight-alpha source-over of a colour at coverage sa into one RGBA32 layer pixel.</summary>
        private static void BlendBuildingRaw(byte[] raw, int i, float sr, float sg, float sb, float sa)
        {
            if (sa <= 0f) return;
            if (sa >= 1f)
            {
                raw[i] = RoundByte(sr); raw[i + 1] = RoundByte(sg); raw[i + 2] = RoundByte(sb); raw[i + 3] = 255;
                return;
            }
            int da = raw[i + 3];
            if (da == 0)
            {
                int al = (int)(sa * 255f + 0.5f);
                if (al <= 0) return;
                raw[i] = RoundByte(sr); raw[i + 1] = RoundByte(sg); raw[i + 2] = RoundByte(sb);
                raw[i + 3] = (byte)(al > 255 ? 255 : al);
                return;
            }
            if (da == 255)
            {
                float ia = 1f - sa;
                raw[i] = RoundByte(sr * sa + raw[i] * ia);
                raw[i + 1] = RoundByte(sg * sa + raw[i + 1] * ia);
                raw[i + 2] = RoundByte(sb * sa + raw[i + 2] * ia);
                return;
            }
            float daf = da * (1f / 255f);
            float oa = sa + daf * (1f - sa);
            if (oa <= 0.0001f) return;
            float inv = 1f / oa;
            float ks = sa * inv;
            float kd = daf * (1f - sa) * inv;
            raw[i] = RoundByte(sr * ks + raw[i] * kd);
            raw[i + 1] = RoundByte(sg * ks + raw[i + 1] * kd);
            raw[i + 2] = RoundByte(sb * ks + raw[i + 2] * kd);
            raw[i + 3] = RoundByte(oa * 255f);
        }

        // =================================================================== hover pick reticle

        private void EnsureHoverReticle()
        {
            if (m_hoverReticle != null && Mathf.Abs(m_hoverScale - m_scale) < 0.005f) return;
            if (m_hoverReticle != null) UnityEngine.Object.Destroy(m_hoverReticle);
            int size = Mathf.Clamp(Mathf.RoundToInt(32f * m_scale), 16, 64);
            m_hoverReticle = MakeHoverReticle(size, size / 32f);
            m_hoverScale = m_scale;
        }

        private static void BlendLayer(ref float pr, ref float pg, ref float pb, ref float pa,
                                       float cr, float cg, float cb, float alpha, float cov)
        {
            if (cov <= 0f) return;
            if (cov > 1f) cov = 1f;
            float sa = alpha * cov;
            float ia = 1f - sa;
            pr = cr * sa + pr * ia;
            pg = cg * sa + pg * ia;
            pb = cb * sa + pb * ia;
            pa = sa + pa * ia;
        }

        /// <summary>
        /// Bakes the destination-pick reticle (dark outline ring, cyan ring, dark core, light
        /// core dot) into a single texture at physical resolution. Because every ring is one
        /// radial SDF they share the exact same centre and stay razor sharp at any UI scale.
        /// </summary>
        private static Texture2D MakeHoverReticle(int size, float pxPerVirtual)
        {
            Texture2D t = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
            t.hideFlags = HideFlags.HideAndDontSave;
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            float half = size * 0.5f;
            float u = 1f / pxPerVirtual; // one physical texel in virtual pixels (AA ramp width)
            const float darkR = 0.027f, darkG = 0.055f, darkB = 0.075f;
            const float cyanR = 0.286f, cyanG = 0.776f, cyanB = 0.933f;
            const float lightR = 0.639f, lightG = 0.914f, lightB = 1f;
            // Geometry in the 32 px virtual reticle box (centre 16,16)
            const float outlineRadius = 12.35f, outlineHalf = 1.5f;  // dark contrast ring
            const float ringRadius = 11.45f, ringHalf = 0.95f;        // accent ring
            const float coreDarkRadius = 3.3f, coreLightRadius = 1.95f;
            for (int y = 0; y < size; y++)
            {
                float py = (y + 0.5f - half) / pxPerVirtual;
                for (int x = 0; x < size; x++)
                {
                    float px = (x + 0.5f - half) / pxPerVirtual;
                    float d = Mathf.Sqrt(px * px + py * py);
                    float pr = 0f, pg = 0f, pb = 0f, pa = 0f;
                    BlendLayer(ref pr, ref pg, ref pb, ref pa, darkR, darkG, darkB, 0.78f,
                        Mathf.Clamp01((outlineHalf + 0.5f * u - Mathf.Abs(d - outlineRadius)) / u));
                    BlendLayer(ref pr, ref pg, ref pb, ref pa, cyanR, cyanG, cyanB, 1f,
                        Mathf.Clamp01((ringHalf + 0.5f * u - Mathf.Abs(d - ringRadius)) / u));
                    BlendLayer(ref pr, ref pg, ref pb, ref pa, darkR, darkG, darkB, 0.92f,
                        Mathf.Clamp01((coreDarkRadius + 0.5f * u - d) / u));
                    BlendLayer(ref pr, ref pg, ref pb, ref pa, lightR, lightG, lightB, 1f,
                        Mathf.Clamp01((coreLightRadius + 0.5f * u - d) / u));
                    if (pa <= 0.001f)
                    {
                        t.SetPixel(x, y, new Color(0f, 0f, 0f, 0f));
                        continue;
                    }
                    float inv = 1f / pa;
                    t.SetPixel(x, y, new Color(Mathf.Clamp01(pr * inv), Mathf.Clamp01(pg * inv),
                                               Mathf.Clamp01(pb * inv), Mathf.Clamp01(pa)));
                }
            }
            t.Apply();
            return t;
        }

        /// <summary>Legend swatch colour for a drivable road tier; matches the baked/vector map on screen.</summary>
        private static Color RoadLegendColor(int colorTier)
        {
            Color32 c = NavTextureBuilder.TierDisplayColor[Mathf.Clamp(colorTier, 0, 2)];
            return new Color(c.r / 255f, c.g / 255f, c.b / 255f, 1f);
        }

        private void LegendRow(float x, ref float y, Color swatch, string label, int mode)
        {
            // mode 0 = road line, 1 = pin, 2 = vehicle arrow, 3 = route line
            if (mode == 0)
            {
                Color old = GUI.color;
                GUI.color = PageColor(swatch);
                GUI.DrawTexture(new Rect(x, y + 7f, 24f, 4f), m_texWhite);
                GUI.color = old;
            }
            else if (mode == 3)
            {
                Color old = GUI.color;
                GUI.color = PageColor(swatch);
                GUI.DrawTexture(new Rect(x, y + 7f, 24f, 4f), m_texWhite);
                GUI.color = old;
            }
            else if (mode == 1)
            {
                DrawIconShadowed(m_iconPin, new Vector2(x + 12f, y + 8.5f), 17f, swatch, 1f, 0.45f);
            }
            else
            {
                Vector2 vc = new Vector2(x + 12f, y + 8.5f);
                DrawDisc(vc, 22f, new Color(0.286f, 0.776f, 0.933f, 0.32f), m_iconDisc);
                DrawDisc(vc, 20f, new Color(0.04f, 0.07f, 0.10f, 0.90f), m_iconDisc);
                DrawIcon(m_iconNavArrow, vc, 12.5f, swatch);
            }
            GUI.Label(new Rect(x + 34f, y, 160f, 17f), label, m_mapLegend);
            y += 19f;
        }

        private float MapSideSection(float x, float y, float w, string title)
        {
            Color old = GUI.color;
            GUI.color = PageColor(Color.white);
            GUI.DrawTexture(new Rect(x, y + 4f, 3f, 12f), m_texAccent);
            GUI.color = old;
            GUI.Label(new Rect(x + 12f, y, w - 12f, 20f), title, m_section);
            return y + 28f;
        }

        private void DrawMapInfo(ModSettings s, Rect area, Rect canvas)
        {
            float x = area.x;
            float w = area.width;
            float y = area.y;

            y = MapSideSection(x, y, w, I18n.T("导航", "NAVIGATION"));

            if (Nav != null && Nav.RailMapOnly)
            {
                GUI.Label(new Rect(x, y, w, 44f), I18n.T("轨道载具不支持道路导航。", "Rail vehicles do not support road navigation."), m_mapBody);
                y += 46f;
                GUI.Label(new Rect(x, y, w, 40f), I18n.T("仍可查看地图与小地图、定位车辆与浏览道路。", "You can still view the map and minimap, locate the vehicle and browse roads."), m_mapBodyDim);
                y += 46f;
            }
            else if (Nav != null && Nav.HasDestination)
            {
                if (Nav.HasGuidance && Nav.Route != null)
                {
                    GUI.Label(new Rect(x, y, w, 34f), NavSystem.FormatDist(Nav.RemainingDistance), m_mapStat);
                    y += 35f;
                    GUI.Label(new Rect(x, y, w, 18f), I18n.T("预计 ", "ETA ") + EtaText(Nav.EtaSeconds) + I18n.T(" · 全程 ", " · total ") + NavSystem.FormatDist(Nav.Route.Length), m_lblSmall);
                    y += 24f;

                    Rect chip = new Rect(x, y, w, 42f);
                    GUI.Box(chip, GUIContent.none, m_boxChip);
                    bool straightToDest = Nav.NextTurn.Kind == TurnKind.Arrive && Nav.RemainingDistance > 40f;
                    TurnKind chipKind = straightToDest ? TurnKind.Continue : Nav.NextTurn.Kind;
                    DrawTurnBadge(new Rect(chip.x + 8f, chip.y + 7f, 28f, 28f), TurnTex(chipKind), m_cAmberLight, false);
                    string nextLbl;
                    if (chipKind == TurnKind.Arrive) nextLbl = TurnText(TurnKind.Arrive);
                    else if (straightToDest) nextLbl = I18n.T("直行至目的地", "Go straight to destination") + " · " + TurnDistText(Nav.NextTurnDistance);
                    else nextLbl = TurnText(Nav.NextTurn.Kind) + " · " + TurnDistText(Nav.NextTurnDistance);
                    GUI.Label(new Rect(chip.x + 44f, chip.y, chip.width - 52f, chip.height), nextLbl, m_lblSmall);
                    y += 52f;
                }
                else if (Nav.RouteFailed)
                {
                    Color oc = GUI.contentColor;
                    GUI.contentColor = PageColor(0.816f, 0.396f, 0.345f, 1f);
                    GUI.Label(new Rect(x, y, w, 24f), I18n.T("无法到达该目的地", "Destination unreachable"), m_mapBig);
                    GUI.contentColor = oc;
                    y += 30f;
                    GUI.Label(new Rect(x, y, w, 48f), I18n.T("道路不连通或方向受限，已自动重试中。", "Roads are not connected or direction-restricted; retrying."), m_mapBodyDim);
                    y += 54f;
                }
                else
                {
                    string t1 = Nav.HasVehicle ? I18n.T("正在规划路线…", "Planning route…") : I18n.T("尚未开始驾驶", "Not driving yet");
                    string t2 = Nav.HasVehicle ? I18n.T("路网正在生成或更新，请稍候。", "Network is updating, one moment.") : I18n.T("进入驾驶后会自动规划路线并开始导航。", "Route is planned automatically when you start driving.");
                    GUI.Label(new Rect(x, y, w, 24f), t1, m_mapBig);
                    y += 30f;
                    GUI.Label(new Rect(x, y, w, 42f), t2, m_mapBodyDim);
                    y += 48f;
                }
                if (AnimButton(new Rect(x, y, w, 32f), I18n.T("清除目的地", "Clear destination"), m_btnSmall))
                    Nav.ClearDestination(true);
                y += 44f;
            }
            else
            {
                GUI.Label(new Rect(x, y, w, 44f), I18n.T("点击地图上的道路，设为导航目的地。", "Click any road on the map to set a destination."), m_mapBody);
                y += 48f;
                GUI.Label(new Rect(x, y, w, 40f), I18n.T("滚轮缩放，按住中键拖拽或 WASD 平移。", "Scroll to zoom; middle-drag or WASD to pan."), m_mapBodyDim);
                y += 46f;
            }

            Color lc = GUI.color;
            GUI.color = PageColor(Color.white);
            GUI.DrawTexture(new Rect(x, y, w, 1f), m_texHairline);
            GUI.color = lc;
            y += 14f;
            y = MapSideSection(x, y, w, I18n.T("地图控制", "MAP CONTROLS"));

            float bw = Mathf.Floor((w - 8f) * 0.5f);
            if (AnimButton(new Rect(x, y, bw, 32f), I18n.T("回到车辆", "Center car"), m_btnSmall))
            {
                if (Nav != null && Nav.HasVehicle)
                {
                    m_mapCenter = ClampMapCenter(Nav.VehiclePos);
                    SetMapZoomImmediate(Mathf.Max(m_mapZoom, 0.34f));
                }
            }
            if (AnimButton(new Rect(x + bw + 8f, y, w - bw - 8f, 32f), I18n.T("全城", "Whole city"), m_btnSmall))
            {
                m_mapCenter = Vector2.zero;
                SetMapZoomImmediate(Mathf.Min(canvas.width, canvas.height) / (NavMap.WorldSize * 1.06f));
            }
            y += 42f;

            bool oldB = s.MapShowBuildings;
            bool newB = CheckBox(new Rect(x, y, w, 26f), s.MapShowBuildings, I18n.T("显示建筑轮廓", "Building footprints"));
            if (newB != oldB) { s.MapShowBuildings = newB; s.Dirty = true; }
            y += 27f;
            if (s.MapShowBuildings)
            {
                bool oldCol = s.MapColorBuildings;
                bool newCol = CheckBox(new Rect(x + 12f, y, w - 12f, 26f), s.MapColorBuildings, I18n.T("建筑按类型着色", "Colour buildings by type"));
                if (newCol != oldCol) { s.MapColorBuildings = newCol; s.Dirty = true; }
                y += 27f;
            }
            bool oldH = s.MinimapHeadingUp;
            bool newH = CheckBox(new Rect(x, y, w, 26f), s.MinimapHeadingUp, I18n.T("小地图车头朝上", "Minimap heading up"));
            if (newH != oldH) { s.MinimapHeadingUp = newH; s.Dirty = true; }
            y += 27f;
            bool oldM = s.MinimapEnabled;
            bool newM = CheckBox(new Rect(x, y, w, 26f), s.MinimapEnabled, I18n.T("显示小地图", "Show minimap"));
            if (newM != oldM) { s.MinimapEnabled = newM; s.Dirty = true; }
            y += 32f;

            GUI.color = PageColor(Color.white);
            GUI.DrawTexture(new Rect(x, y, w, 1f), m_texHairline);
            GUI.color = lc;
            y += 14f;
            y = MapSideSection(x, y, w, I18n.T("图例", "LEGEND"));

            LegendRow(x, ref y, RoadLegendColor(2), I18n.T("高速公路", "Highway"), 0);
            LegendRow(x, ref y, RoadLegendColor(1), I18n.T("主干道", "Arterial road"), 0);
            LegendRow(x, ref y, RoadLegendColor(0), I18n.T("次干道与支路", "Local street"), 0);
            LegendRow(x, ref y, new Color(0.27f, 0.34f, 0.40f, 1f), I18n.T("步行路径", "Pedestrian path"), 0);
            if (!(Nav != null && Nav.RailMapOnly))
            {
                LegendRow(x, ref y, new Color(0.286f, 0.776f, 0.933f, 1f), I18n.T("导航路线", "Route"), 3);
                LegendRow(x, ref y, m_cAmber, I18n.T("目的地", "Destination"), 1);
            }
            LegendRow(x, ref y, new Color(0.964f, 0.988f, 1.0f, 1f), I18n.T("你的车辆", "Your vehicle"), 2);
            y += 4f;

            // road network stats / build progress at the bottom of the sidebar
            string stat;
            if (Nav != null && Nav.Map != null)
            {
                if (Nav.MapTexture == null)
                    stat = I18n.T("地图生成中 ", "Building map ") + Mathf.RoundToInt(Mathf.Clamp01(Nav.MapProgress) * 100f) + "%";
                else if (Nav.RailMapOnly)
                    stat = string.Format(I18n.T("路网 {0} 段 · 仅浏览", "{0} road segments · browse only"), Nav.Map.Edges.Length);
                else
                    stat = string.Format(I18n.T("路网 {0} 段 · 可驾驶 {1} 段", "{0} segments · {1} drivable"), Nav.Map.Edges.Length, Nav.Map.DrivableEdges);
            }
            else
            {
                stat = I18n.T("正在读取城市路网…", "Reading road network…");
            }
            GUI.Label(new Rect(x, area.y + area.height - 20f, w, 16f), stat, m_lblTiny);
        }
    }
}
