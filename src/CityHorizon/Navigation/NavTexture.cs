using System;
using System.Collections.Generic;
using System.Diagnostics;
using ColossalFramework;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Time-sliced CPU rasteriser for the dark navigation map.
    /// Produces a 4096x4096 mip-mapped texture: relief-shaded land / water base, road hierarchy
    /// (casing + fill), unlocked-city boundary. Step() is called once per frame so a rebuild never
    /// blocks the simulation for more than a few milliseconds. Building footprints are not baked
    /// in here: the map panel draws them as a vector overlay that stays crisp and fades with zoom.
    /// </summary>
    public class NavTextureBuilder
    {
        private const int Size = NavMap.MapTexSize;
        private const float HALF = NavMap.WorldHalf;
        private const float TEXEL = (HALF * 2f) / Size;
        private const int GN = 256;

        private enum Stage { Terrain, Shade, Base, RoadRender, Boundary, Finalize, Done }

        private NavMap m_map;
        // m_px is the last COMPLETE map, read by the minimap; m_workPx is the build target.
        // Publishing swaps the two only once all rows, roads and boundary are finished, so the
        // minimap never samples a half-rebuilt buffer (which looked like blank patches).
        private Color32[] m_px;
        private Color32[] m_workPx;
        private Stage m_stage = Stage.Terrain;
        private int m_cursor;
        private float m_progress;
        private float[] m_rowWater, m_rowLand, m_rowShade, m_rowDepth;

        // Terrain grid (GN x GN)
        private float[] m_gSurf;    // surface height (incl. water)
        private float[] m_gLand;    // raw terrain height
        private float[] m_gDepth;   // water surface - land (positive = submerged)
        private float[] m_gWater;   // 0..1 water weight
        private float[] m_gShade;   // baked relief shade
        private bool[] m_tileOpen;  // 5x5 unlocked tiles
        private bool m_hasArea;

        // Base fill lookup tables
        private float[] m_colTXF;
        private int[] m_colTile;
        private int[] m_colX0I;

        // Road pass state
        private NavRoadRenderPlan m_roadPlan;
        private int m_roadStep;
        private int m_roadSub;

        public Texture2D Texture { get; private set; }
        public bool IsDone { get { return m_stage == Stage.Done; } }
        public bool AtFinalize { get { return m_stage == Stage.Finalize; } }
        public float Progress { get { return m_progress; } }
        /// <summary>True once a complete map snapshot is available for CPU minimap sampling.</summary>
        public bool HasPublished { get; private set; }
        /// <summary>Incremented on every complete snapshot publication (minimap invalidation).</summary>
        public int PublishRevision { get; private set; }

        public void Begin(NavMap map)
        {
            m_map = map;
            Texture = null;
            // Reuse both CPU pixel buffers and terrain grids across rebuilds. The published
            // buffer must stay untouched while the next map renders into the work buffer, so
            // both are allocated once here (never during a driving rebuild) and swapped on
            // publication. Base overwrites every work pixel before roads are blended on top.
            if (m_px == null || m_px.Length != Size * Size) m_px = new Color32[Size * Size];
            if (m_workPx == null || m_workPx.Length != Size * Size) m_workPx = new Color32[Size * Size];
            if (m_gSurf == null || m_gSurf.Length != GN * GN)
            {
                m_gSurf = new float[GN * GN];
                m_gLand = new float[GN * GN];
                m_gDepth = new float[GN * GN];
                m_gWater = new float[GN * GN];
                m_gShade = new float[GN * GN];
            }
            if (m_rowWater == null)
            {
                m_rowWater = new float[GN];
                m_rowLand = new float[GN];
                m_rowShade = new float[GN];
                m_rowDepth = new float[GN];
            }
            m_stage = Stage.Terrain;
            m_cursor = 0;
            m_progress = 0f;
            m_roadPlan = null;
            m_roadStep = 0;
            m_roadSub = 0;

            m_tileOpen = new bool[25];
            m_hasArea = false;
            try
            {
                GameAreaManager am = Singleton<GameAreaManager>.instance;
                if (am != null)
                {
                    m_hasArea = true;
                    for (int z = 0; z < 5; z++)
                        for (int x = 0; x < 5; x++)
                            m_tileOpen[z * 5 + x] = am.IsUnlocked(x, z);
                }
            }
            catch { m_hasArea = false; }

            m_colX0I = new int[Size];
            m_colTXF = new float[Size];
            m_colTile = new int[Size];
            for (int x = 0; x < Size; x++)
            {
                float wx = -HALF + (x + 0.5f) * TEXEL;
                float gx = (wx + HALF) / (HALF * 2f) * (GN - 1);
                int x0 = Mathf.Clamp((int)gx, 0, GN - 2);
                m_colX0I[x] = x0;
                m_colTXF[x] = Mathf.Clamp01(gx - x0);
                int tx = (int)Mathf.Floor((wx + 4800f) / 1920f);
                m_colTile[x] = (tx >= 0 && tx < 5) ? tx : -1;
            }
        }

        public Texture2D TakeTexture()
        {
            Texture2D t = Texture;
            Texture = null;
            return t;
        }

        /// <summary>
        /// CPU-samples a rotated minimap crop straight from the finished map pixels.
        /// Drawing the 4096 map with a rotated IMGUI matrix would also rotate the clip rect and
        /// let the minimap spill over the world, so the minimap gets its own small upright texture.
        /// Row 0 of the output is the bottom (south when yaw = 0).
        /// </summary>
        public bool SampleMinimap(Color32[] dst, int outSize, float centerX, float centerZ, float viewMeters, float yawDeg)
        {
            if (!HasPublished || m_px == null || m_px.Length != Size * Size) return false;
            if (dst == null || dst.Length < outSize * outSize) return false;
            float ppm = outSize / Mathf.Max(1f, viewMeters);
            float invPpm = 1f / ppm;
            float half = outSize * 0.5f;
            float a = yawDeg * Mathf.Deg2Rad;
            float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
            float invTexel = 1f / TEXEL;
            float lim = Size - 1.001f;
            // Per-pixel world coordinates step linearly along each texture row/column; using
            // incremental steps and factored bilinear lerps cuts the inner-loop math roughly in half.
            float wxStep = ca * invPpm;
            float wzStep = -sa * invPpm;
            float fxStep = wxStep * invTexel;
            float fyStep = wzStep * invTexel;
            // Fast path for the normal interior case: when the whole rotated crop is strictly
            // inside the map, skip the four edge clamps and bounds checks per pixel. Each
            // minimap rebuild samples 65k pixels, so this is a meaningful CPU saving at speed.
            float fxCenter = (centerX + HALF) * invTexel - 0.5f;
            float fyCenter = (centerZ + HALF) * invTexel - 0.5f;
            float span = half * 1.41421356f * invPpm * invTexel + 0.001f;
            if (fxCenter - span >= 0f && fxCenter + span <= lim
                && fyCenter - span >= 0f && fyCenter + span <= lim)
            {
                for (int y = 0; y < outSize; y++)
                {
                    float dy = (y + 0.5f - half) * invPpm;
                    int row = y * outSize;
                    float wxRow = centerX + (0.5f - half) * invPpm * ca + dy * sa;
                    float wzRow = centerZ - (0.5f - half) * invPpm * sa + dy * ca;
                    float fx = (wxRow + HALF) * invTexel - 0.5f;
                    float fy = (wzRow + HALF) * invTexel - 0.5f;
                    for (int x = 0; x < outSize; x++, fx += fxStep, fy += fyStep)
                    {
                        int x0 = (int)fx, y0 = (int)fy;
                        float tx = fx - x0, ty = fy - y0;
                        int i00 = y0 * Size + x0;
                        int i10 = i00 + 1, i01 = i00 + Size, i11 = i01 + 1;
                        Color32 c00 = m_px[i00], c10 = m_px[i10], c01 = m_px[i01], c11 = m_px[i11];
                        float topR = c00.r + (c10.r - c00.r) * tx;
                        float topG = c00.g + (c10.g - c00.g) * tx;
                        float topB = c00.b + (c10.b - c00.b) * tx;
                        float botR = c01.r + (c11.r - c01.r) * tx;
                        float botG = c01.g + (c11.g - c01.g) * tx;
                        float botB = c01.b + (c11.b - c01.b) * tx;
                        dst[row + x] = new Color32(
                            (byte)(topR + (botR - topR) * ty + 0.5f),
                            (byte)(topG + (botG - topG) * ty + 0.5f),
                            (byte)(topB + (botB - topB) * ty + 0.5f),
                            255);
                    }
                }
                return true;
            }
            for (int y = 0; y < outSize; y++)
            {
                float dy = (y + 0.5f - half) * invPpm;
                int row = y * outSize;
                float wxRow = centerX + (0.5f - half) * invPpm * ca + dy * sa;
                float wzRow = centerZ - (0.5f - half) * invPpm * sa + dy * ca;
                float fx = (wxRow + HALF) * invTexel - 0.5f;
                float fy = (wzRow + HALF) * invTexel - 0.5f;
                for (int x = 0; x < outSize; x++, fx += fxStep, fy += fyStep)
                {
                    float cfx = fx < 0f ? 0f : (fx > lim ? lim : fx);
                    float cfy = fy < 0f ? 0f : (fy > lim ? lim : fy);
                    int x0 = (int)cfx, y0 = (int)cfy;
                    int x1 = x0 + 1 < Size ? x0 + 1 : Size - 1;
                    int y1 = y0 + 1 < Size ? y0 + 1 : Size - 1;
                    float tx = cfx - x0, ty = cfy - y0;
                    int i00 = y0 * Size + x0, i10 = y0 * Size + x1;
                    int i01 = y1 * Size + x0, i11 = y1 * Size + x1;
                    Color32 c00 = m_px[i00], c10 = m_px[i10], c01 = m_px[i01], c11 = m_px[i11];
                    float topR = c00.r + (c10.r - c00.r) * tx;
                    float topG = c00.g + (c10.g - c00.g) * tx;
                    float topB = c00.b + (c10.b - c00.b) * tx;
                    float botR = c01.r + (c11.r - c01.r) * tx;
                    float botG = c01.g + (c11.g - c01.g) * tx;
                    float botB = c01.b + (c11.b - c01.b) * tx;
                    dst[row + x] = new Color32(
                        (byte)(topR + (botR - topR) * ty + 0.5f),
                        (byte)(topG + (botG - topG) * ty + 0.5f),
                        (byte)(topB + (botB - topB) * ty + 0.5f),
                        255);
                }
            }
            return true;
        }

        public void Dispose()
        {
            m_px = null;
            m_workPx = null;
            m_gSurf = m_gLand = m_gDepth = m_gWater = m_gShade = null;
            m_rowWater = m_rowLand = m_rowShade = m_rowDepth = null;
            m_map = null;
            HasPublished = false;
        }

        // ------------------------------------------------------------------ step dispatch
        /// <summary>Advance rasterisation for at most budgetMs milliseconds (0 = default slice).</summary>
        public void Step(float budgetMs)
        {
            if (m_stage == Stage.Done) return;
            if (budgetMs <= 0f) budgetMs = 4f;
            Stopwatch sw = Stopwatch.StartNew();
            switch (m_stage)
            {
                case Stage.Terrain: StepTerrain(sw, budgetMs); break;
                case Stage.Shade: StepShade(); break;
                case Stage.Base: StepBase(sw, budgetMs); break;
                case Stage.RoadRender: StepRoadRender(sw, budgetMs); break;
                case Stage.Boundary: StepBoundary(); break;
                case Stage.Finalize: StepFinalize(); break;
            }
        }

        private static bool OutOfTime(Stopwatch sw, float budgetMs)
        {
            return sw.Elapsed.TotalMilliseconds >= budgetMs;
        }

        // ------------------------------------------------------------------ terrain sampling
        private void StepTerrain(Stopwatch sw, float budgetMs)
        {
            TerrainManager tm = null;
            try { tm = Singleton<TerrainManager>.instance; } catch { }
            int rows = 16;
            for (int r = 0; r < rows && m_cursor < GN; r++, m_cursor++)
            {
                if (r > 0 && OutOfTime(sw, budgetMs)) break;
                int j = m_cursor;
                float wz = -HALF + j / (float)(GN - 1) * (HALF * 2f);
                for (int i = 0; i < GN; i++)
                {
                    float wx = -HALF + i / (float)(GN - 1) * (HALF * 2f);
                    float land = 0f, surf = 0f;
                    bool water = false;
                    if (tm != null)
                    {
                        try
                        {
                            Vector3 wp = new Vector3(wx, 0f, wz);
                            land = tm.SampleRawHeightSmooth(wp);
                            surf = tm.SampleBlockHeightSmoothWithWater(wp, false, 0f, out water);
                        }
                        catch { }
                    }
                    if (float.IsNaN(land) || float.IsInfinity(land)) land = 0f;
                    if (float.IsNaN(surf) || float.IsInfinity(surf)) surf = land;
                    int idx = j * GN + i;
                    m_gLand[idx] = land;
                    m_gSurf[idx] = surf;
                    float depth = surf - land;
                    m_gDepth[idx] = depth > 0f ? depth : 0f;
                    m_gWater[idx] = water ? 1f : 0f;
                }
            }
            m_progress = 0.10f * (m_cursor / (float)GN);
            if (m_cursor >= GN) { m_stage = Stage.Shade; m_cursor = 0; }
        }

        private void StepShade()
        {
            try
            {
                for (int j = 0; j < GN; j++)
                {
                    int jm = j > 0 ? j - 1 : 0;
                    int jp = j < GN - 1 ? j + 1 : GN - 1;
                    for (int i = 0; i < GN; i++)
                    {
                        int im = i > 0 ? i - 1 : 0;
                        int ip = i < GN - 1 ? i + 1 : GN - 1;
                        float hx = m_gLand[j * GN + ip] - m_gLand[j * GN + im];
                        float hz = m_gLand[jp * GN + i] - m_gLand[jm * GN + i];
                        float s = 1f + hx * 0.010f + hz * 0.008f;
                        m_gShade[j * GN + i] = Mathf.Clamp(s, 0.76f, 1.26f);
                    }
                }
            }
            catch { }
            m_stage = Stage.Base;
            m_cursor = 0;
            m_progress = 0.12f;
        }

        // ------------------------------------------------------------------ base land / water fill
        // Precomputed sRGB byte LUT for the base pass. The base fill encodes 3 channels for
        // every one of the 16.7M pixels; doing Mathf.Pow per channel there dominated the whole
        // map build. Quantising the linear channel to 1/8191 changes at most the final rounded
        // byte by one and is visually identical, while removing ~50M pow calls per rebuild.
        private const int SrgbLutSize = 8192;
        private static readonly byte[] s_srgbLut = BuildSrgbLut();

        private static byte[] BuildSrgbLut()
        {
            byte[] lut = new byte[SrgbLutSize];
            for (int i = 0; i < SrgbLutSize; i++)
            {
                float c = i / (float)(SrgbLutSize - 1);
                lut[i] = (byte)Mathf.Clamp(Mathf.RoundToInt(EncodeSrgb(c) * 255f), 0, 255);
            }
            return lut;
        }

        private void StepBase(Stopwatch sw, float budgetMs)
        {
            // Target on-screen base palette (deep neutral slate, matched to the v5 UI):
            // land #131C20, deep water #0F1D25, shallow water #17303A.
            // The map texture and minimap texture are uploaded as sRGB and decoded by Unity's
            // linear colour space, so the finished screen colour is gamma-encoded below before
            // writing into m_workPx. Building and road layers keep their existing palettes.
            const float lr = 19f / 255f, lg = 28f / 255f, lb = 32f / 255f;   // land #131C20
            const float wr = 15f / 255f, wg = 29f / 255f, wb = 37f / 255f;   // deep water #0F1D25
            const float sr = 23f / 255f, sg = 48f / 255f, sb = 58f / 255f;   // shallow water #17303A

            int rows = 160;
            for (int r = 0; r < rows && m_cursor < Size; r++, m_cursor++)
            {
                if (r > 0 && OutOfTime(sw, budgetMs)) break;
                int y = m_cursor; // texture row 0 = world -HALF (south)
                float wz = -HALF + (y + 0.5f) * TEXEL;
                float gz = (wz + HALF) / (HALF * 2f) * (GN - 1);
                int z0 = Mathf.Clamp((int)gz, 0, GN - 2);
                int z1 = z0 + 1;
                float tz = Mathf.Clamp01(gz - z0);
                // Bilinear terrain sampling is separable: vertically interpolate the 256-wide
                // grid once per output row, then each output pixel needs only one horizontal
                // lerp per field instead of four grid reads for each of the 4096 pixels.
                int gb0 = z0 * GN, gb1 = z1 * GN;
                for (int c = 0; c < GN; c++)
                {
                    int i0 = gb0 + c, i1 = gb1 + c;
                    float w0 = m_gWater[i0], l0 = m_gLand[i0], s0 = m_gShade[i0], d0 = m_gDepth[i0];
                    m_rowWater[c] = w0 + (m_gWater[i1] - w0) * tz;
                    m_rowLand[c] = l0 + (m_gLand[i1] - l0) * tz;
                    m_rowShade[c] = s0 + (m_gShade[i1] - s0) * tz;
                    m_rowDepth[c] = d0 + (m_gDepth[i1] - d0) * tz;
                }
                int zTile = (int)Mathf.Floor((wz + 4800f) / 1920f);
                bool rowTileOk = zTile >= 0 && zTile < 5;
                int rowBase = y * Size;

                for (int x = 0; x < Size; x++)
                {
                    int x0 = m_colX0I[x];
                    float tx = m_colTXF[x];
                    float water = m_rowWater[x0] + (m_rowWater[x0 + 1] - m_rowWater[x0]) * tx;
                    float h = m_rowLand[x0] + (m_rowLand[x0 + 1] - m_rowLand[x0]) * tx;
                    float shade = m_rowShade[x0] + (m_rowShade[x0 + 1] - m_rowShade[x0]) * tx;

                    float r0, g0, b0;
                    float w = (water - 0.30f) * 2.5f;
                    if (w < 0f) w = 0f; else if (w > 1f) w = 1f;
                    if (w > 0.0001f)
                    {
                        float depth = m_rowDepth[x0] + (m_rowDepth[x0 + 1] - m_rowDepth[x0]) * tx;
                        float dt = depth * (1f / 14f);
                        if (dt < 0f) dt = 0f; else if (dt > 1f) dt = 1f;
                        dt = dt * dt * (3f - 2f * dt);
                        float wrr = sr + (wr - sr) * dt;
                        float wgg = sg + (wg - sg) * dt;
                        float wbb = sb + (wb - sb) * dt;
                        // gentle water surface variation from relief shade
                        float ws = 0.94f + 0.06f * (shade < 0.85f ? 0.85f : (shade > 1.2f ? 1.2f : shade));
                        float lr0 = lr * shade, lg0 = lg * shade, lb0 = lb * shade;
                        r0 = lr0 + (wrr * ws - lr0) * w;
                        g0 = lg0 + (wgg * ws - lg0) * w;
                        b0 = lb0 + (wbb * ws - lb0) * w;
                    }
                    else
                    {
                        // Subtle relief lift on the already-dark slate target (roughly +2 RGB max).
                        float elev = (h + 30f) * (1f / 220f);
                        if (elev < 0f) elev = 0f; else if (elev > 1f) elev = 1f;
                        elev *= 0.012f;
                        r0 = lr * shade + elev * 0.75f;
                        g0 = lg * shade + elev * 0.95f;
                        b0 = lb * shade + elev * 1.05f;
                    }

                    // Locked / outside tiles step down to about #0E1519 so the playable city reads clearly.
                    bool open = true;
                    if (m_hasArea)
                    {
                        int txTile = m_colTile[x];
                        open = rowTileOk && txTile >= 0 && txTile < 5 && m_tileOpen[zTile * 5 + txTile];
                    }
                    if (!open)
                    {
                        r0 *= 0.76f;
                        g0 *= 0.76f;
                        b0 *= 0.76f;
                    }

                    // Inline LUT lookups keep the 16.7M-pixel base pass free of helper calls.
                    byte rr = r0 <= 0f ? (byte)0 : (r0 >= 1f ? (byte)255 : s_srgbLut[(int)(r0 * (SrgbLutSize - 1) + 0.5f)]);
                    byte gg = g0 <= 0f ? (byte)0 : (g0 >= 1f ? (byte)255 : s_srgbLut[(int)(g0 * (SrgbLutSize - 1) + 0.5f)]);
                    byte bb = b0 <= 0f ? (byte)0 : (b0 >= 1f ? (byte)255 : s_srgbLut[(int)(b0 * (SrgbLutSize - 1) + 0.5f)]);
                    m_workPx[rowBase + x] = new Color32(rr, gg, bb, 255);
                }
            }
            m_progress = 0.12f + 0.42f * (m_cursor / (float)Size);
            if (m_cursor >= Size)
            {
                m_roadPlan = m_map != null && m_map.RoadPlan != null ? m_map.RoadPlan : NavRoadRenderPlan.Empty;
                m_stage = Stage.RoadRender;
                m_cursor = 0;
                m_roadStep = 0;
                m_roadSub = 0;
            }
        }

        // ------------------------------------------------------------------ roads
        // Shared with ModUi's high-zoom vector road layer so both layers use identical widths/colours.
        public static readonly float[] TierWidth = { 2.0f, 3.0f, 3.9f, 1.2f };

        // Target on-screen colours for the three drivable map tiers (0 secondary/local, 1 arterial,
        // 2 highway). The legend draws these directly; TierColor translates them for sRGB textures.
        public static readonly Color32[] TierDisplayColor =
        {
            new Color32(123, 149, 168, 255),   // #7B95A8 secondary / local street
            new Color32(152, 184, 206, 255),   // #98B8CE arterial road
            new Color32(180, 206, 222, 255)    // #B4CEDE highway
        };

        // Raw bytes uploaded to the sRGB map / vector textures. The linear-colour-space project
        // decodes sRGB texture bytes once on sampling, so display targets need one extra gamma
        // encoding here; writing display bytes directly would darken them a second time.
        // Pedestrian paths keep their prior texture-space tone.
        public static readonly Color32[] TierColor =
        {
            EncodeSrgbColor(TierDisplayColor[0]),
            EncodeSrgbColor(TierDisplayColor[1]),
            EncodeSrgbColor(TierDisplayColor[2]),
            new Color32(70, 87, 100, 255)      // pedestrian / path (unchanged)
        };

        private static Color32 EncodeSrgbColor(Color32 display)
        {
            return new Color32(
                (byte)Mathf.Clamp(Mathf.RoundToInt(EncodeSrgb(display.r / 255f) * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(EncodeSrgb(display.g / 255f) * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(EncodeSrgb(display.b / 255f) * 255f), 0, 255),
                255);
        }

        public const float RoadCasingMargin = 0.65f; // thinner ring, map texels per side
        // Pre-encoded for Unity's linear map texture: stored (98,115,127) is displayed as the
        // deep ink-blue casing #1F2C36 (31,44,54): reads as a quiet dark seam that still separates
        // close parallel roads without the dusty blue halo of a mid-light slate.
        public static readonly Color32 RoadCasingColor = new Color32(98, 115, 127, 255);

        private static bool HasStub(Vector2 boundary, Vector2 node)
        {
            return (node - boundary).sqrMagnitude >= 0.04f;
        }

        private void StepRoadRender(Stopwatch sw, float budgetMs)
        {
            NavRoadRenderPlan plan = m_roadPlan ?? NavRoadRenderPlan.Empty;
            NavEdge[] edges = m_map != null ? m_map.Edges : null;
            if (edges == null || plan.Steps.Length == 0)
            {
                m_stage = Stage.Boundary;
                m_progress = 0.92f;
                return;
            }
            int guard = 0;
            while (m_roadStep < plan.Steps.Length)
            {
                if ((guard++ & 15) == 0 && OutOfTime(sw, budgetMs)) break;
                NavRoadDrawStep step = plan.Steps[m_roadStep];
                NavEdge e = edges[step.Edge];
                if (e == null || e.Pts == null || e.Pts.Length < 2)
                {
                    m_roadStep++;
                    m_roadSub = 0;
                    continue;
                }
                if (step.Kind == NavRoadDrawKind.EdgeCasing || step.Kind == NavRoadDrawKind.EdgeFill)
                {
                    int n = e.Pts.Length;
                    int p0 = Mathf.Clamp(step.P0, 0, n - 1);
                    int p1 = Mathf.Clamp(step.P1, 0, n - 1);
                    if (p1 <= p0)
                    {
                        m_roadStep++;
                        m_roadSub = 0;
                        continue;
                    }
                    bool hasStartStub = p0 == 0 && HasStub(e.Pts[0], e.StartPos);
                    bool hasEndStub = p1 == n - 1 && HasStub(e.Pts[p1], e.EndPos);
                    int segCount = p1 - p0;
                    int total = segCount + (hasStartStub ? 1 : 0) + (hasEndStub ? 1 : 0);
                    if (m_roadSub >= total)
                    {
                        m_roadStep++;
                        m_roadSub = 0;
                        continue;
                    }
                    DrawEdgeCapsule(e, step.Kind == NavRoadDrawKind.EdgeCasing, m_roadSub,
                                    p0, p1, hasStartStub, hasEndStub);
                    m_roadSub++;
                    if (m_roadSub >= total)
                    {
                        m_roadStep++;
                        m_roadSub = 0;
                    }
                }
                else
                {
                    DrawPatchCapsule(e, step);
                    m_roadStep++;
                    m_roadSub = 0;
                }
            }
            if (m_roadStep >= plan.Steps.Length)
            {
                m_stage = Stage.Boundary;
                m_progress = 0.92f;
            }
            else
            {
                m_progress = 0.54f + 0.34f * Mathf.Clamp01(m_roadStep / (float)plan.Steps.Length);
            }
        }

        private void DrawEdgeCapsule(NavEdge e, bool casing, int sub, int p0, int p1,
                                     bool hasStartStub, bool hasEndStub)
        {
            int segCount = p1 - p0;
            Vector2 a, b;
            if (sub < segCount)
            {
                a = e.Pts[p0 + sub];
                b = e.Pts[p0 + sub + 1];
            }
            else if (hasStartStub && sub == segCount)
            {
                a = e.Pts[p0];
                b = e.StartPos;
            }
            else
            {
                a = e.Pts[p1];
                b = e.EndPos;
            }
            float ax = ((a.x + HALF) / TEXEL) - 0.5f;
            float ay = ((a.y + HALF) / TEXEL) - 0.5f;
            float bx = ((b.x + HALF) / TEXEL) - 0.5f;
            float by = ((b.y + HALF) / TEXEL) - 0.5f;
            int tier = Mathf.Clamp(e.Tier, 0, 3);
            float baseW = TierWidth[tier];
            if (casing)
            {
                float rad = baseW * 0.5f + NavTextureBuilder.RoadCasingMargin;
                DrawRoadCapsule(ax, ay, bx, by, rad, NavTextureBuilder.RoadCasingColor, 0.92f);
            }
            else
            {
                int colorTier = Mathf.Clamp(e.ColorTier, 0, 3);
                Color32 col = TierColor[colorTier];
                float alpha = colorTier == 3 ? 0.82f : 1f;
                DrawRoadCapsule(ax, ay, bx, by, baseW * 0.5f, col, alpha);
            }
        }

        private void DrawPatchCapsule(NavEdge e, NavRoadDrawStep step)
        {
            if (e.Tier >= 3) return;
            int tier = Mathf.Clamp(e.Tier, 0, 3);
            if (step.Kind == NavRoadDrawKind.JoinFill)
            {
                DrawJoinFillCapsule(e, step.P0, tier);
                return;
            }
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
                // Only patch just past this arm's own casing radius. Painting the whole first
                // 16 m sample would erase the separator casing of a nearby parallel road.
                float maxReach = (TierWidth[tier] * 0.5f + NavTextureBuilder.RoadCasingMargin) * TEXEL;
                Vector2 d = b - a;
                float len = Mathf.Sqrt(d.x * d.x + d.y * d.y);
                if (len > maxReach && len > 0.0001f)
                {
                    float k = maxReach / len;
                    b = a + d * k;
                }
            }
            if ((b - a).sqrMagnitude < 0.0001f) return;
            float ax = ((a.x + HALF) / TEXEL) - 0.5f;
            float ay = ((a.y + HALF) / TEXEL) - 0.5f;
            float bx = ((b.x + HALF) / TEXEL) - 0.5f;
            float by = ((b.y + HALF) / TEXEL) - 0.5f;
            Color32 col = TierColor[Mathf.Clamp(e.ColorTier, 0, 3)];
            DrawRoadCapsule(ax, ay, bx, by, TierWidth[tier] * 0.5f, col, 1f);
        }

        /// <summary>Fill-only cover hiding the casing seam between two height-band pieces of one edge.</summary>
        private void DrawJoinFillCapsule(NavEdge e, int point, int tier)
        {
            int n = e.Pts.Length;
            if (point < 0 || point >= n) return;
            float r = TierWidth[tier] * 0.5f;
            float maxReach = (r + NavTextureBuilder.RoadCasingMargin) * TEXEL;
            Color32 col = TierColor[Mathf.Clamp(e.ColorTier, 0, 3)];
            Vector2 c = e.Pts[point];
            if (point > 0) DrawJoinArm(c, e.Pts[point - 1], r, maxReach, col);
            if (point + 1 < n) DrawJoinArm(c, e.Pts[point + 1], r, maxReach, col);
        }

        private void DrawJoinArm(Vector2 a, Vector2 b, float r, float maxReach, Color32 col)
        {
            Vector2 d = b - a;
            float len = Mathf.Sqrt(d.x * d.x + d.y * d.y);
            if (len < 0.0001f) return;
            float k = Mathf.Min(1f, maxReach / len);
            Vector2 bb = a + d * k;
            float ax = ((a.x + HALF) / TEXEL) - 0.5f;
            float ay = ((a.y + HALF) / TEXEL) - 0.5f;
            float bx = ((bb.x + HALF) / TEXEL) - 0.5f;
            float by = ((bb.y + HALF) / TEXEL) - 0.5f;
            DrawRoadCapsule(ax, ay, bx, by, r, col, 1f);
        }

        private void DrawRoadCapsule(float ax, float ay, float bx, float by, float radius, Color32 col, float alpha)
        {
            DrawCapsule(ax, ay, bx, by, radius, col, alpha);
        }

        private void DrawCapsule(float ax, float ay, float bx, float by, float radius, Color32 col, float alpha)
        {
            float r = radius;
            int x0 = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(ax, bx) - r - 1f), 0, Size - 1);
            int x1 = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(ax, bx) + r + 1f), 0, Size - 1);
            int y0 = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(ay, by) - r - 1f), 0, Size - 1);
            int y1 = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(ay, by) + r + 1f), 0, Size - 1);
            float vx = bx - ax, vy = by - ay;
            float len2 = vx * vx + vy * vy;
            float edgeOuter = r + 0.55f;
            for (int y = y0; y <= y1; y++)
            {
                float py = y - ay;
                int row = y * Size;
                for (int x = x0; x <= x1; x++)
                {
                    float px = x - ax;
                    float t = len2 > 0.00001f ? Mathf.Clamp01((px * vx + py * vy) / len2) : 0f;
                    float qx = px - vx * t, qy = py - vy * t;
                    float d2 = qx * qx + qy * qy;
                    if (d2 > edgeOuter * edgeOuter) continue;
                    float d = Mathf.Sqrt(d2);
                    float cov = Mathf.Clamp01(r + 0.5f - d);
                    if (cov > 0.001f) Blend(row + x, col, alpha * cov);
                }
            }
        }

        // ------------------------------------------------------------------ unlocked boundary
        private void StepBoundary()
        {
            if (m_hasArea)
            {
                Color32 col = new Color32(118, 194, 240, 255);
                for (int z = 0; z < 5; z++)
                {
                    for (int x = 0; x < 5; x++)
                    {
                        if (!m_tileOpen[z * 5 + x]) continue;
                        float minX = (x - 2.5f) * 1920f, maxX = (x - 1.5f) * 1920f;
                        float minZ = (z - 2.5f) * 1920f, maxZ = (z - 1.5f) * 1920f;
                        if (x == 0 || !m_tileOpen[z * 5 + x - 1])
                            DrawWorldLine(minX, minZ, minX, maxZ, 1.3f, col, 0.62f);
                        if (x == 4 || !m_tileOpen[z * 5 + x + 1])
                            DrawWorldLine(maxX, minZ, maxX, maxZ, 1.3f, col, 0.62f);
                        if (z == 0 || !m_tileOpen[(z - 1) * 5 + x])
                            DrawWorldLine(minX, minZ, maxX, minZ, 1.3f, col, 0.62f);
                        if (z == 4 || !m_tileOpen[(z + 1) * 5 + x])
                            DrawWorldLine(minX, maxZ, maxX, maxZ, 1.3f, col, 0.62f);
                    }
                }
            }
            // Publish the complete CPU snapshot before the (possibly deferred) GPU upload so
            // the minimap can use the new map immediately and never sees partially built rows.
            PublishSnapshot();
            m_stage = Stage.Finalize;
            m_progress = 0.96f;
        }

        private void PublishSnapshot()
        {
            Color32[] prevPublished = m_px;
            m_px = m_workPx;
            m_workPx = prevPublished;
            HasPublished = true;
            PublishRevision++;
        }

        private void DrawWorldLine(float wx0, float wz0, float wx1, float wz1, float radius, Color32 col, float alpha)
        {
            float ax = ((wx0 + HALF) / TEXEL) - 0.5f;
            float ay = ((wz0 + HALF) / TEXEL) - 0.5f;
            float bx = ((wx1 + HALF) / TEXEL) - 0.5f;
            float by = ((wz1 + HALF) / TEXEL) - 0.5f;
            float len = Mathf.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
            int steps = Mathf.Max(1, Mathf.CeilToInt(len / 64f));
            for (int i = 0; i < steps; i++)
            {
                float t0 = i / (float)steps, t1 = (i + 1) / (float)steps;
                DrawCapsule(Mathf.Lerp(ax, bx, t0), Mathf.Lerp(ay, by, t0),
                            Mathf.Lerp(ax, bx, t1), Mathf.Lerp(ay, by, t1), radius, col, alpha);
            }
        }

        // ------------------------------------------------------------------ upload
        private void StepFinalize()
        {
            try
            {
                Texture2D t = new Texture2D(Size, Size, TextureFormat.RGBA32, true);
                t.hideFlags = HideFlags.HideAndDontSave;
                t.name = "CityHorizonNavMap";
                t.wrapMode = TextureWrapMode.Clamp;
                t.filterMode = FilterMode.Trilinear;
                t.anisoLevel = 2;
                t.SetPixels32(m_px);
                t.Apply(true, true);
                Texture = t;
            }
            catch (Exception e)
            {
                CHLog.Warn("NavTexture upload failed: " + e.Message);
                Texture = null;
            }
            // Keep m_px / terrain grids alive: the same builder instance is reused for the next
            // rebuild (Dispose releases them when the city is unloaded).
            m_stage = Stage.Done;
            m_progress = 1f;
        }

        /// <summary>
        /// Encodes a desired linear-light screen value into the sRGB byte space used by Unity's
        /// sRGB textures, so the on-screen colour after Unity's linear sampling is the target
        /// display value. Used by the base terrain palette and by <see cref="TierColor"/> so the
        /// road tiers' approved display colours survive the extra texture decode unchanged.
        /// </summary>
        private static float EncodeSrgb(float c)
        {
            if (c <= 0f) return 0f;
            if (c <= 0.0031308f) return 12.92f * c;
            return 1.055f * Mathf.Pow(c, 1f / 2.4f) - 0.055f;
        }

        private void Blend(int idx, Color32 src, float alpha)
        {
            if (alpha <= 0.001f) return;
            if (alpha > 1f) alpha = 1f;
            Color32 d = m_workPx[idx];
            float ia = 1f - alpha;
            m_workPx[idx] = new Color32(
                (byte)(src.r * alpha + d.r * ia + 0.5f),
                (byte)(src.g * alpha + d.g * ia + 0.5f),
                (byte)(src.b * alpha + d.b * ia + 0.5f),
                255);
        }
    }
}