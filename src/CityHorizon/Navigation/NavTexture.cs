using System;
using System.Collections.Generic;
using System.Diagnostics;
using ColossalFramework;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>
    /// Time-sliced CPU rasteriser for the dark navigation map.
    /// Produces a 4096x4096 mip-mapped texture: relief-shaded land / water base, subtle building
    /// footprints, road hierarchy (casing + fill), unlocked-city boundary. Step() is called once
    /// per frame so a rebuild never blocks the simulation for more than a few milliseconds.
    /// </summary>
    public class NavTextureBuilder
    {
        private const int Size = NavMap.MapTexSize;
        private const float HALF = NavMap.WorldHalf;
        private const float TEXEL = (HALF * 2f) / Size;
        private const int GN = 256;

        private enum Stage { Terrain, Shade, Base, Buildings, RoadCasing, RoadFill, Boundary, Finalize, Done }

        private NavMap m_map;
        private bool m_showBuildings;
        private Color32[] m_px;
        private Stage m_stage = Stage.Terrain;
        private int m_cursor;
        private float m_progress;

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
        private int[] m_colX0I, m_colX1I;

        // Road pass state
        private int m_edgeCursor;
        private int m_segCursor;

        // Building scan state
        private int m_buildingCursor;

        public Texture2D Texture { get; private set; }
        public bool IsDone { get { return m_stage == Stage.Done; } }
        public bool AtFinalize { get { return m_stage == Stage.Finalize; } }
        public float Progress { get { return m_progress; } }

        public void Begin(NavMap map, bool showBuildings)
        {
            m_map = map;
            m_showBuildings = showBuildings;
            Texture = null;
            // Reuse the CPU pixel buffer and terrain grids across rebuilds. Every stage that
            // reads them writes them completely first (Base overwrites every pixel), so a
            // rebuild allocates nothing and never churns the large-object heap.
            if (m_px == null || m_px.Length != Size * Size) m_px = new Color32[Size * Size];
            if (m_gSurf == null || m_gSurf.Length != GN * GN)
            {
                m_gSurf = new float[GN * GN];
                m_gLand = new float[GN * GN];
                m_gDepth = new float[GN * GN];
                m_gWater = new float[GN * GN];
                m_gShade = new float[GN * GN];
            }
            m_stage = Stage.Terrain;
            m_cursor = 0;
            m_progress = 0f;
            m_edgeCursor = 0;
            m_segCursor = 0;
            m_buildingCursor = 0;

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
            m_colX1I = new int[Size];
            m_colTXF = new float[Size];
            m_colTile = new int[Size];
            for (int x = 0; x < Size; x++)
            {
                float wx = -HALF + (x + 0.5f) * TEXEL;
                float gx = (wx + HALF) / (HALF * 2f) * (GN - 1);
                int x0 = Mathf.Clamp((int)gx, 0, GN - 2);
                m_colX0I[x] = x0;
                m_colX1I[x] = x0 + 1;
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
            if (m_px == null || m_px.Length != Size * Size) return false;
            if (dst == null || dst.Length < outSize * outSize) return false;
            float ppm = outSize / Mathf.Max(1f, viewMeters);
            float half = outSize * 0.5f;
            float a = yawDeg * Mathf.Deg2Rad;
            float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
            float invTexel = 1f / TEXEL;
            float lim = Size - 1.001f;
            for (int y = 0; y < outSize; y++)
            {
                float dy = (y + 0.5f - half) / ppm;
                int row = y * outSize;
                for (int x = 0; x < outSize; x++)
                {
                    float dx = (x + 0.5f - half) / ppm;
                    float wx = centerX + dx * ca + dy * sa;
                    float wz = centerZ - dx * sa + dy * ca;
                    float fx = (wx + HALF) * invTexel - 0.5f;
                    float fy = (wz + HALF) * invTexel - 0.5f;
                    if (fx < 0f) fx = 0f; else if (fx > lim) fx = lim;
                    if (fy < 0f) fy = 0f; else if (fy > lim) fy = lim;
                    int x0 = (int)fx, y0 = (int)fy;
                    int x1 = x0 + 1 < Size ? x0 + 1 : Size - 1;
                    int y1 = y0 + 1 < Size ? y0 + 1 : Size - 1;
                    float tx = fx - x0, ty = fy - y0;
                    int i00 = y0 * Size + x0, i10 = y0 * Size + x1;
                    int i01 = y1 * Size + x0, i11 = y1 * Size + x1;
                    Color32 c00 = m_px[i00], c10 = m_px[i10], c01 = m_px[i01], c11 = m_px[i11];
                    float w00 = (1f - tx) * (1f - ty), w10 = tx * (1f - ty);
                    float w01 = (1f - tx) * ty, w11 = tx * ty;
                    dst[row + x] = new Color32(
                        (byte)(c00.r * w00 + c10.r * w10 + c01.r * w01 + c11.r * w11 + 0.5f),
                        (byte)(c00.g * w00 + c10.g * w10 + c01.g * w01 + c11.g * w11 + 0.5f),
                        (byte)(c00.b * w00 + c10.b * w10 + c01.b * w01 + c11.b * w11 + 0.5f),
                        255);
                }
            }
            return true;
        }

        public void Dispose()
        {
            m_px = null;
            m_gSurf = m_gLand = m_gDepth = m_gWater = m_gShade = null;
            m_map = null;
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
                case Stage.Buildings: StepBuildings(sw, budgetMs); break;
                case Stage.RoadCasing: StepRoads(true, sw, budgetMs); break;
                case Stage.RoadFill: StepRoads(false, sw, budgetMs); break;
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
        private static float Bilinear(float[] g, int x0, int x1, int z0, int z1, float tx, float tz)
        {
            float a = g[z0 * GN + x0] + (g[z0 * GN + x1] - g[z0 * GN + x0]) * tx;
            float b = g[z1 * GN + x0] + (g[z1 * GN + x1] - g[z1 * GN + x0]) * tx;
            return a + (b - a) * tz;
        }

        private void StepBase(Stopwatch sw, float budgetMs)
        {
            // base palette (sRGB 0..1)
            const float lr = 0.074f, lg = 0.106f, lb = 0.130f;      // land
            const float wr = 0.036f, wg = 0.094f, wb = 0.134f;      // deep water
            const float sr = 0.070f, sg = 0.172f, sb = 0.222f;      // shallow water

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
                int zTile = (int)Mathf.Floor((wz + 4800f) / 1920f);
                bool rowTileOk = zTile >= 0 && zTile < 5;
                int rowBase = y * Size;

                for (int x = 0; x < Size; x++)
                {
                    int x0 = m_colX0I[x], x1 = m_colX1I[x];
                    float tx = m_colTXF[x];
                    float water = Bilinear(m_gWater, x0, x1, z0, z1, tx, tz);
                    float h = Bilinear(m_gLand, x0, x1, z0, z1, tx, tz);
                    float shade = Bilinear(m_gShade, x0, x1, z0, z1, tx, tz);

                    float r0, g0, b0;
                    float w = Mathf.Clamp01((water - 0.30f) / 0.40f);
                    if (w > 0.0001f)
                    {
                        float depth = Bilinear(m_gDepth, x0, x1, z0, z1, tx, tz);
                        float dt = Mathf.Clamp01(depth / 14f);
                        dt = dt * dt * (3f - 2f * dt);
                        float wrr = sr + (wr - sr) * dt;
                        float wgg = sg + (wg - sg) * dt;
                        float wbb = sb + (wb - sb) * dt;
                        // gentle water surface variation from relief shade
                        float ws = 0.94f + 0.06f * Mathf.Clamp(shade, 0.85f, 1.2f);
                        float lr0 = lr * shade, lg0 = lg * shade, lb0 = lb * shade;
                        r0 = lr0 + (wrr * ws - lr0) * w;
                        g0 = lg0 + (wgg * ws - lg0) * w;
                        b0 = lb0 + (wbb * ws - lb0) * w;
                    }
                    else
                    {
                        float elev = Mathf.Clamp((h + 30f) / 220f, 0f, 1f) * 0.045f;
                        r0 = lr * shade + elev * 0.75f;
                        g0 = lg * shade + elev * 0.95f;
                        b0 = lb * shade + elev * 1.05f;
                    }

                    // locked / outside tiles are dimmed so the playable city reads clearly
                    bool open = true;
                    if (m_hasArea)
                    {
                        int txTile = m_colTile[x];
                        open = rowTileOk && txTile >= 0 && m_tileOpen[zTile * 5 + txTile];
                    }
                    if (!open)
                    {
                        r0 = r0 * 0.52f + 0.012f;
                        g0 = g0 * 0.52f + 0.017f;
                        b0 = b0 * 0.52f + 0.022f;
                    }

                    m_px[rowBase + x] = new Color32(
                        (byte)Mathf.Clamp(Mathf.RoundToInt(r0 * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(g0 * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(b0 * 255f), 0, 255),
                        255);
                }
            }
            m_progress = 0.12f + 0.42f * (m_cursor / (float)Size);
            if (m_cursor >= Size)
            {
                m_stage = m_showBuildings ? Stage.Buildings : Stage.RoadCasing;
                m_cursor = 0;
                m_edgeCursor = 0;
                m_segCursor = 0;
            }
        }

        // ------------------------------------------------------------------ buildings
        private void StepBuildings(Stopwatch sw, float budgetMs)
        {
            BuildingManager bm = null;
            try { bm = Singleton<BuildingManager>.instance; } catch { }
            if (bm == null)
            {
                m_stage = Stage.RoadCasing;
                m_edgeCursor = 0;
                m_segCursor = 0;
                return;
            }
            Building[] buf = bm.m_buildings.m_buffer;
            int end = Mathf.Min(buf.Length, m_buildingCursor + 6000);
            Color32 col = new Color32(42, 54, 65, 200); // subtle slate blocks
            for (int i = m_buildingCursor; i < end; i++)
            {
                if (((i - m_buildingCursor) & 127) == 0 && i > m_buildingCursor && OutOfTime(sw, budgetMs))
                {
                    end = i;
                    break;
                }
                Building b = buf[i];
                if ((b.m_flags & Building.Flags.Created) == 0) continue;
                if ((b.m_flags & (Building.Flags.Deleted | Building.Flags.Collapsed | Building.Flags.BurnedDown
                                  | Building.Flags.Demolishing | Building.Flags.Hidden)) != 0) continue;
                if (b.m_parentBuilding != 0) continue;
                if (b.m_width == 0 || b.m_length == 0) continue;
                float hw = b.m_width * 4f - 0.7f;
                float hl = b.m_length * 4f - 0.7f;
                if (hw <= 0.2f || hl <= 0.2f) continue;
                DrawBuilding(b.m_position.x, b.m_position.z, b.m_angle, hw, hl, col);
            }
            m_buildingCursor = end;
            m_progress = 0.54f + 0.14f * (m_buildingCursor / (float)Mathf.Max(1, buf.Length));
            if (m_buildingCursor >= buf.Length)
            {
                m_stage = Stage.RoadCasing;
                m_edgeCursor = 0;
                m_segCursor = 0;
            }
        }

        private void DrawBuilding(float cx, float cz, float angleRad, float hw, float hl, Color32 col)
        {
            float c = Mathf.Cos(angleRad), s = Mathf.Sin(angleRad);
            // Unity yaw: local +Z -> (s, c), local +X -> (c, -s)
            float rx = c, rz = -s;
            float fx = s, fz = c;
            float ex = Mathf.Abs(rx) * hw + Mathf.Abs(fx) * hl;
            float ez = Mathf.Abs(rz) * hw + Mathf.Abs(fz) * hl;
            int x0 = Mathf.Clamp(Mathf.FloorToInt((cx - ex + HALF) / TEXEL) - 1, 0, Size - 1);
            int x1 = Mathf.Clamp(Mathf.CeilToInt((cx + ex + HALF) / TEXEL) + 1, 0, Size - 1);
            int y0 = Mathf.Clamp(Mathf.FloorToInt((cz - ez + HALF) / TEXEL) - 1, 0, Size - 1);
            int y1 = Mathf.Clamp(Mathf.CeilToInt((cz + ez + HALF) / TEXEL) + 1, 0, Size - 1);
            if (x1 < x0 || y1 < y0) return;
            float a = col.a / 255f;
            for (int y = y0; y <= y1; y++)
            {
                float wz = -HALF + (y + 0.5f) * TEXEL - cz;
                int row = y * Size;
                for (int x = x0; x <= x1; x++)
                {
                    float wx = -HALF + (x + 0.5f) * TEXEL - cx;
                    float u = wx * rx + wz * rz;
                    float v = wx * fx + wz * fz;
                    if (Mathf.Abs(u) <= hw && Mathf.Abs(v) <= hl)
                        Blend(row + x, col, a);
                }
            }
        }

        // ------------------------------------------------------------------ roads
        // Shared with ModUi's high-zoom vector road layer so both layers use identical widths/colours.
        public static readonly float[] TierWidth = { 2.5f, 3.7f, 5.4f, 1.5f };
        public static readonly Color32[] TierColor =
        {
            new Color32(113, 133, 148, 255),   // local
            new Color32(163, 186, 201, 255),   // arterial
            new Color32(219, 232, 240, 255),   // highway
            new Color32(70, 87, 100, 255)      // pedestrian / path
        };

        private void StepRoads(bool casing, Stopwatch sw, float budgetMs)
        {
            if (m_map == null || m_map.Edges == null || m_map.Edges.Length == 0)
            {
                m_stage = casing ? Stage.RoadFill : Stage.Boundary;
                m_edgeCursor = 0;
                m_segCursor = 0;
                return;
            }
            NavEdge[] edges = m_map.Edges;
            int guard = 0;
            while (m_edgeCursor < edges.Length)
            {
                if ((guard++ & 15) == 0 && OutOfTime(sw, budgetMs)) break;
                NavEdge e = edges[m_edgeCursor];
                int n = e.Pts.Length;
                if (n < 2 || m_segCursor >= n - 1)
                {
                    m_edgeCursor++;
                    m_segCursor = 0;
                    continue;
                }
                int k = m_segCursor;
                Vector2 a = e.Pts[k], b = e.Pts[k + 1];
                float ca = ((a.x + HALF) / TEXEL) - 0.5f;
                float cb = ((a.y + HALF) / TEXEL) - 0.5f;
                float da = ((b.x + HALF) / TEXEL) - 0.5f;
                float db = ((b.y + HALF) / TEXEL) - 0.5f;
                float baseW = TierWidth[Mathf.Clamp(e.Tier, 0, 3)];
                if (casing)
                {
                    if (e.Tier < 3)
                        DrawCapsule(ca, cb, da, db, baseW * 0.5f + 1.05f, new Color32(8, 13, 18, 255), 0.92f);
                }
                else
                {
                    Color32 col = TierColor[Mathf.Clamp(e.Tier, 0, 3)];
                    DrawCapsule(ca, cb, da, db, baseW * 0.5f, col, e.Tier == 3 ? 0.82f : 1f);
                }
                // NetSegment beziers stop at the node boundary (the midpoint between the node's left/right
                // corners), so every segment used to end a few metres short of an intersection and the
                // map looked like a pile of dashes. Bridge each end to the node centre to close junctions.
                if (k == 0) DrawNodeLink(e.Pts[0], e.StartPos, e, baseW, casing);
                if (k == n - 2) DrawNodeLink(e.Pts[n - 1], e.EndPos, e, baseW, casing);
                m_segCursor++;
            }
            if (m_edgeCursor >= edges.Length)
            {
                if (casing)
                {
                    m_stage = Stage.RoadFill;
                    m_edgeCursor = 0;
                    m_segCursor = 0;
                    m_progress = 0.76f;
                }
                else
                {
                    m_stage = Stage.Boundary;
                    m_progress = 0.92f;
                }
                return;
            }
            m_progress = 0.68f + (casing ? 0.08f : 0.16f) * Mathf.Clamp01(m_edgeCursor / (float)Mathf.Max(1, edges.Length));
        }

        /// <summary>Draws the short stub between a segment's node-boundary endpoint and the node centre.</summary>
        private void DrawNodeLink(Vector2 end, Vector2 node, NavEdge e, float baseW, bool casing)
        {
            float wx = node.x - end.x, wz = node.y - end.y;
            if (wx * wx + wz * wz < 0.04f) return;
            float ax = ((end.x + HALF) / TEXEL) - 0.5f;
            float ay = ((end.y + HALF) / TEXEL) - 0.5f;
            float bx = ((node.x + HALF) / TEXEL) - 0.5f;
            float by = ((node.y + HALF) / TEXEL) - 0.5f;
            if (casing)
            {
                if (e.Tier < 3)
                    DrawCapsule(ax, ay, bx, by, baseW * 0.5f + 1.05f, new Color32(8, 13, 18, 255), 0.92f);
            }
            else
            {
                Color32 col = TierColor[Mathf.Clamp(e.Tier, 0, 3)];
                DrawCapsule(ax, ay, bx, by, baseW * 0.5f, col, e.Tier == 3 ? 0.82f : 1f);
            }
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
            float r2 = r * r;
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
            m_stage = Stage.Finalize;
            m_progress = 0.96f;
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

        private void Blend(int idx, Color32 src, float alpha)
        {
            if (alpha <= 0.001f) return;
            if (alpha > 1f) alpha = 1f;
            Color32 d = m_px[idx];
            float ia = 1f - alpha;
            m_px[idx] = new Color32(
                (byte)(src.r * alpha + d.r * ia + 0.5f),
                (byte)(src.g * alpha + d.g * ia + 0.5f),
                (byte)(src.b * alpha + d.b * ia + 0.5f),
                255);
        }
    }
}