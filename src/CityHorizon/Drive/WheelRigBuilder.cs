using System;
using System.Collections.Generic;
using UnityEngine;

namespace CityHorizon
{
    /// <summary>Body + per-wheel meshes extracted from a vehicle prefab mesh (all in mesh local space).</summary>
    public class WheelMeshRig
    {
        public Mesh Body;
        public Mesh[] Wheels = new Mesh[4];
        public bool[] HasWheel = new bool[4];
        public Vector3[] Pivot = new Vector3[4];
    }

    /// <summary>Result of the pure geometry pass: which wheel (1..4) or body (0) each triangle belongs to.</summary>
    public class WheelSplitPlan
    {
        public int[] TriGroup;     // length = triangle count
        public int[] CompWheel;    // per connected component: -1 body, 0..3 wheel
        public int[] CompRole;     // 0 none, 1 primary wheel shell, 2 absorbed hub/disc
        public int CompCount;
        public int Found;
        public int NodeCount;
        // Measured geometric centre of each wheel's mesh geometry (mesh local space).
        public Vector3[] WheelCenter = new Vector3[4];
        public bool[] WheelCenterValid = new bool[4];
        public float[] WheelFitRadius = new float[4];
        public float[] WheelFitRms = new float[4];
    }

    /// <summary>
    /// Splits a Cities: Skylines vehicle mesh (chassis and wheels are baked into a single mesh and
    /// the stock shader animates the tyres by vertex proximity) into a body mesh and up to four
    /// wheel meshes. The wheels are found by welding the mesh by position, building connected
    /// components and accepting the component(s) that sit inside the wheel cylinder described by
    /// the game's tyre table (VehicleInfo.m_generatedInfo.m_tyres).
    /// Anything that does not match cleanly is left in the body, and a mesh with no recognisable
    /// wheel is left untouched.
    /// </summary>
    public static class WheelRigBuilder
    {
        public static WheelMeshRig Split(Mesh src, VehicleSpec spec, bool verbose)
        {
            if (src == null || spec == null) return null;
            try
            {
                if (!src.isReadable)
                {
                    CHLog.Warn("Wheel rig: mesh is not readable (" + src.name + "); wheels stay static");
                    return null;
                }
                Vector3[] verts = src.vertices;
                int vc = verts.Length;
                if (vc < 24) return null;

                // Submeshes are flattened: the vehicle is drawn with a single material anyway.
                List<int> triList = new List<int>(1024);
                int subCount = src.subMeshCount;
                for (int s = 0; s < subCount; s++)
                {
                    int[] t = src.GetTriangles(s);
                    if (t != null) triList.AddRange(t);
                }
                int tc = triList.Count / 3;
                if (tc < 8) return null;
                int[] tris = triList.ToArray();

                WheelSplitPlan plan = new WheelSplitPlan();
                Analyze(verts, tris, spec, plan, verbose);
                if (plan.Found == 0 || plan.TriGroup == null)
                {
                    CHLog.Info("Wheel rig: no wheel islands recognised in '" + src.name + "'; drawing the mesh rigidly");
                    return null;
                }

                WheelMeshRig rig = new WheelMeshRig();
                rig.Body = BuildMesh(src, verts, tris, plan.TriGroup, 0, src.name + "_body");
                int wc = Mathf.Clamp(spec.WheelCount, 2, 4);
                int wheelGroups = 0;
                for (int w = 0; w < wc; w++)
                {
                    Mesh wm = BuildMesh(src, verts, tris, plan.TriGroup, w + 1, src.name + "_wheel" + w);
                    if (wm != null)
                    {
                        rig.Wheels[w] = wm;
                        rig.HasWheel[w] = true;
                        rig.Pivot[w] = plan.WheelCenterValid[w] ? plan.WheelCenter[w] : spec.WheelLocal[w];
                        wheelGroups++;
                    }
                }
                if (rig.Body == null || wheelGroups == 0)
                {
                    rig.Body = null;
                    return null;
                }

                string info = "";
                for (int w = 0; w < wc; w++)
                {
                    if (rig.HasWheel[w])
                        info += string.Format(" w{0}:v={1}/t={2}", w, rig.Wheels[w].vertexCount, rig.Wheels[w].triangles.Length / 3);
                }
                CHLog.Info(string.Format("Wheel rig ready: body v={0}/t={1},{2} (wheels found {3}/{4}) radius=({5:F2})",
                    rig.Body.vertexCount, rig.Body.triangles.Length / 3, info, plan.Found, wc, spec.WheelRadius[0]));
                return rig;
            }
            catch (Exception e)
            {
                CHLog.Warn("Wheel rig failed: " + e.Message);
                return null;
            }
        }

        /// <summary>
        /// Pure geometry pass (no Unity engine objects, unit-testable off-line):
        /// welds vertices, builds connected components and classifies them against the tyre table.
        /// </summary>
        public static void Analyze(Vector3[] verts, int[] tris, VehicleSpec spec, WheelSplitPlan plan, bool verbose)
        {
            int vc = verts.Length;
            int tc = tris.Length / 3;

            // ---- weld vertices by position (1 mm grid) so UV / normal seams don't break islands ----
            int[] weld = new int[vc];
            Dictionary<long, int> nodeMap = new Dictionary<long, int>(vc);
            List<Vector3> nodePos = new List<Vector3>(vc);
            for (int i = 0; i < vc; i++)
            {
                Vector3 p = verts[i];
                long qx = ((long)Mathf.RoundToInt(p.x * 1000f) + 524288L) & 0xFFFFFL;
                long qy = ((long)Mathf.RoundToInt(p.y * 1000f) + 524288L) & 0xFFFFFL;
                long qz = ((long)Mathf.RoundToInt(p.z * 1000f) + 524288L) & 0xFFFFFL;
                long key = (qx << 40) | (qy << 20) | qz;
                int id;
                if (!nodeMap.TryGetValue(key, out id))
                {
                    id = nodePos.Count;
                    nodeMap.Add(key, id);
                    nodePos.Add(p);
                }
                weld[i] = id;
            }
            int nn = nodePos.Count;

            // ---- union-find over welded nodes ----
            int[] parent = new int[nn];
            for (int i = 0; i < nn; i++) parent[i] = i;
            for (int t = 0; t < tc; t++)
            {
                int a = weld[tris[t * 3]];
                int b = weld[tris[t * 3 + 1]];
                int c = weld[tris[t * 3 + 2]];
                Union(parent, a, b);
                Union(parent, a, c);
            }

            // ---- component ids and stats ----
            int[] rootComp = new int[nn];
            for (int i = 0; i < nn; i++) rootComp[i] = -1;
            int compCount = 0;
            int[] nodeComp = new int[nn];
            for (int n = 0; n < nn; n++)
            {
                int r = Find(parent, n);
                if (rootComp[r] < 0) rootComp[r] = compCount++;
                nodeComp[n] = rootComp[r];
            }

            Vector3[] cSum = new Vector3[compCount];
            Vector3[] cMin = new Vector3[compCount];
            Vector3[] cMax = new Vector3[compCount];
            int[] cNodes = new int[compCount];
            int[] cTris = new int[compCount];
            for (int c = 0; c < compCount; c++)
            {
                cMin[c] = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                cMax[c] = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            }
            for (int n = 0; n < nn; n++)
            {
                int c = nodeComp[n];
                Vector3 p = nodePos[n];
                cSum[c] += p;
                cMin[c] = Vector3.Min(cMin[c], p);
                cMax[c] = Vector3.Max(cMax[c], p);
                cNodes[c]++;
            }
            for (int t = 0; t < tc; t++)
                cTris[nodeComp[weld[tris[t * 3]]]]++;

            // ---- classify components as wheels ----
            int[] compWheel = new int[compCount];
            int[] compRole = new int[compCount]; // 0 none, 1 primary wheel shell, 2 absorbed hub/disc
            for (int c = 0; c < compCount; c++) { compWheel[c] = -1; compRole[c] = 0; }

            int found = 0;
            int wc = Mathf.Clamp(spec.WheelCount, 2, 4);
            for (int w = 0; w < wc; w++)
            {
                Vector3 ctr = spec.WheelLocal[w];
                float r = Mathf.Max(0.14f, spec.WheelRadius[w]);
                float halfW = Mathf.Max(0.16f, r * 0.95f);
                float cylR = r * 1.20f;

                int best = -1;
                float bestScore = -1f;
                for (int c = 0; c < compCount; c++)
                {
                    if (compWheel[c] >= 0) continue;
                    if (cNodes[c] < 6) continue;
                    Vector3 cen = cSum[c] / cNodes[c];
                    if (Mathf.Abs(cen.x - ctr.x) > halfW * 0.9f) continue;
                    if (Mathf.Abs(cen.y - ctr.y) > r * 0.45f) continue;
                    if (Mathf.Abs(cen.z - ctr.z) > r * 0.45f) continue;

                    bool ok = true;
                    float maxRad = 0f;
                    for (int n = 0; n < nn; n++)
                    {
                        if (nodeComp[n] != c) continue;
                        Vector3 p = nodePos[n];
                        if (Mathf.Abs(p.x - ctr.x) > halfW + 0.02f) { ok = false; break; }
                        float dy = p.y - ctr.y, dz = p.z - ctr.z;
                        float rad = Mathf.Sqrt(dy * dy + dz * dz);
                        if (rad > cylR) { ok = false; break; }
                        if (rad > maxRad) maxRad = rad;
                    }
                    if (!ok) continue;
                    if (maxRad < r * 0.60f) continue; // must actually reach the tyre radius
                    float score = maxRad * 2f + Mathf.Sqrt(cNodes[c]);
                    if (score > bestScore) { bestScore = score; best = c; }
                }
                if (best < 0) continue;

                compWheel[best] = w;
                compRole[best] = 1;
                found++;

                // Absorb small concentric islands inside the same wheel (rim, brake disc):
                // they must be centred on the axle and stay inside the tyre radius.
                for (int c = 0; c < compCount; c++)
                {
                    if (compWheel[c] >= 0) continue;
                    if (cNodes[c] < 4) continue;
                    Vector3 cen = cSum[c] / cNodes[c];
                    if (Mathf.Abs(cen.x - ctr.x) > halfW * 0.7f) continue;
                    if (Mathf.Abs(cen.y - ctr.y) > r * 0.25f) continue;
                    if (Mathf.Abs(cen.z - ctr.z) > r * 0.25f) continue;
                    bool ok = true;
                    float maxRad = 0f;
                    for (int n = 0; n < nn; n++)
                    {
                        if (nodeComp[n] != c) continue;
                        Vector3 p = nodePos[n];
                        if (Mathf.Abs(p.x - ctr.x) > halfW) { ok = false; break; }
                        float dy = p.y - ctr.y, dz = p.z - ctr.z;
                        float rad = Mathf.Sqrt(dy * dy + dz * dz);
                        if (rad > r * 1.05f) { ok = false; break; }
                        if (rad > maxRad) maxRad = rad;
                    }
                    if (!ok) continue;
                    if (maxRad < r * 0.25f) continue;
                    compWheel[c] = w;
                    compRole[c] = 2;
                }
            }

            // ---- measure each wheel's real geometric centre from its own vertices ----
            // The game's tyre table (m_tyres) stores the mean of the tyre vertex group and the
            // largest bounding extent, not the true hub centre: spinning a wheel around that
            // point makes it wobble eccentrically. Fit the tyre shell's circle in the (y,z)
            // plane (the axle runs along local X) and take x from the wheel's bounding box.
            for (int w = 0; w < wc; w++)
            {
                Vector3 mn = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                Vector3 mx = new Vector3(float.MinValue, float.MinValue, float.MinValue);
                int groupNodes = 0;
                for (int n = 0; n < nn; n++)
                {
                    if (compWheel[nodeComp[n]] != w) continue;
                    Vector3 p = nodePos[n];
                    mn = Vector3.Min(mn, p);
                    mx = Vector3.Max(mx, p);
                    groupNodes++;
                }
                if (groupNodes < 6) continue;
                Vector3 bboxCenter = (mn + mx) * 0.5f;

                // Kasa algebraic circle fit over the primary tyre shell nodes: a*y + b*z + c = y^2 + z^2
                double Sxx = 0.0, Sxy = 0.0, Syy = 0.0, Sx = 0.0, Sy = 0.0;
                double Sxz = 0.0, Syz = 0.0, Sn = 0.0;
                int fitN = 0;
                for (int n = 0; n < nn; n++)
                {
                    int c = nodeComp[n];
                    if (compWheel[c] != w || compRole[c] != 1) continue;
                    double u = nodePos[n].y, v = nodePos[n].z;
                    double q = u * u + v * v;
                    Sxx += u * u; Sxy += u * v; Syy += v * v;
                    Sx += u; Sy += v;
                    Sxz += u * q; Syz += v * q; Sn += q;
                    fitN++;
                }
                bool valid = false;
                Vector3 center = bboxCenter;
                float fitR = 0f, rms = 0f;
                double det = Determinant3(Sxx, Sxy, Sx, Sxy, Syy, Sy, Sx, Sy, (double)fitN);
                if (fitN >= 6 && Math.Abs(det) > 1e-9)
                {
                    double A = Determinant3(Sxz, Sxy, Sx, Syz, Syy, Sy, Sn, Sy, (double)fitN) / det;
                    double B = Determinant3(Sxx, Sxz, Sx, Sxy, Syz, Sy, Sx, Sn, (double)fitN) / det;
                    double C = Determinant3(Sxx, Sxy, Sxz, Sxy, Syy, Syz, Sx, Sy, Sn) / det;
                    double cy = A * 0.5, cz = B * 0.5;
                    double r2 = C + cy * cy + cz * cz;
                    if (!double.IsNaN(cy) && !double.IsNaN(cz) && r2 > 1e-6)
                    {
                        fitR = (float)Math.Sqrt(r2);
                        double err = 0.0;
                        for (int n = 0; n < nn; n++)
                        {
                            int c = nodeComp[n];
                            if (compWheel[c] != w || compRole[c] != 1) continue;
                            double dy = nodePos[n].y - cy, dz = nodePos[n].z - cz;
                            double d = Math.Sqrt(dy * dy + dz * dz) - fitR;
                            err += d * d;
                        }
                        rms = (float)Math.Sqrt(err / fitN);
                        float specR = Mathf.Max(0.10f, spec.WheelRadius[w]);
                        if (fitR > specR * 0.45f && fitR < specR * 1.6f && rms < fitR * 0.05f)
                        {
                            center = new Vector3(bboxCenter.x, (float)cy, (float)cz);
                            valid = true;
                        }
                    }
                }
                plan.WheelCenter[w] = center;
                plan.WheelCenterValid[w] = valid;
                plan.WheelFitRadius[w] = fitR;
                plan.WheelFitRms[w] = rms;
            }

            if (verbose)
            {
                CHLog.Info(string.Format("Wheel rig scan: verts={0} tris={1} nodes={2} comps={3} found={4}",
                    vc, tc, nn, compCount, found));
                for (int c = 0; c < compCount; c++)
                {
                    if (cNodes[c] < 5) continue;
                    Vector3 cen = cSum[c] / cNodes[c];
                    Vector3 sz = cMax[c] - cMin[c];
                    bool nearWheel = false;
                    for (int w = 0; w < wc; w++)
                    {
                        Vector3 ctr = spec.WheelLocal[w];
                        float r = Mathf.Max(0.14f, spec.WheelRadius[w]);
                        if (Mathf.Abs(cen.x - ctr.x) < r * 1.1f && Mathf.Abs(cen.y - ctr.y) < r * 1.3f && Mathf.Abs(cen.z - ctr.z) < r * 1.3f)
                            nearWheel = true;
                    }
                    if (!nearWheel && compWheel[c] < 0) continue;
                    CHLog.Info(string.Format(
                        "  comp#{0} nodes={1} tris={2} cen=({3:F2},{4:F2},{5:F2}) size=({6:F2},{7:F2},{8:F2}) role={9} wheel={10}",
                        c, cNodes[c], cTris[c], cen.x, cen.y, cen.z, sz.x, sz.y, sz.z, compRole[c], compWheel[c]));
                }
            }

            int[] triGroup = new int[tc];
            for (int t = 0; t < tc; t++)
            {
                int c = nodeComp[weld[tris[t * 3]]];
                int w = compWheel[c];
                triGroup[t] = w >= 0 ? (w + 1) : 0;
            }
            plan.TriGroup = triGroup;
            plan.CompWheel = compWheel;
            plan.CompRole = compRole;
            plan.CompCount = compCount;
            plan.Found = found;
            plan.NodeCount = nn;
        }

        private static double Determinant3(double a, double b, double c, double d, double e, double f, double g, double h, double i)
        {
            return a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
        }

        private static int Find(int[] parent, int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        private static void Union(int[] parent, int a, int b)
        {
            int ra = Find(parent, a), rb = Find(parent, b);
            if (ra != rb) parent[rb] = ra;
        }

        private static int MapIndex(int[] remap, List<int> origIdx, int orig)
        {
            int m = remap[orig];
            if (m < 0)
            {
                m = origIdx.Count;
                remap[orig] = m;
                origIdx.Add(orig);
            }
            return m;
        }

        private static Mesh BuildMesh(Mesh src, Vector3[] verts, int[] tris, int[] triGroup, int group, string name)
        {
            int tc = triGroup.Length;
            int keep = 0;
            for (int t = 0; t < tc; t++) if (triGroup[t] == group) keep++;
            if (keep == 0) return null;

            int vc = verts.Length;
            int[] remap = new int[vc];
            for (int i = 0; i < vc; i++) remap[i] = -1;
            List<int> origIdx = new List<int>(Mathf.Min(vc, keep * 3));
            int[] newTris = new int[keep * 3];
            int nt = 0;
            for (int t = 0; t < tc; t++)
            {
                if (triGroup[t] != group) continue;
                newTris[nt++] = MapIndex(remap, origIdx, tris[t * 3]);
                newTris[nt++] = MapIndex(remap, origIdx, tris[t * 3 + 1]);
                newTris[nt++] = MapIndex(remap, origIdx, tris[t * 3 + 2]);
            }
            int nv = origIdx.Count;

            Mesh m = new Mesh();
            m.name = name;
            Vector3[] p = new Vector3[nv];
            for (int j = 0; j < nv; j++) p[j] = verts[origIdx[j]];
            m.vertices = p;

            try
            {
                Vector3[] sn = src.normals;
                if (sn != null && sn.Length == vc)
                {
                    Vector3[] d = new Vector3[nv];
                    for (int j = 0; j < nv; j++) d[j] = sn[origIdx[j]];
                    m.normals = d;
                }
            }
            catch { }
            try
            {
                Vector4[] st = src.tangents;
                if (st != null && st.Length == vc)
                {
                    Vector4[] d = new Vector4[nv];
                    for (int j = 0; j < nv; j++) d[j] = st[origIdx[j]];
                    m.tangents = d;
                }
            }
            catch { }
            try
            {
                Vector2[] suv = src.uv;
                if (suv != null && suv.Length == vc)
                {
                    Vector2[] d = new Vector2[nv];
                    for (int j = 0; j < nv; j++) d[j] = suv[origIdx[j]];
                    m.uv = d;
                }
            }
            catch { }
            try
            {
                Vector2[] suv2 = src.uv2;
                if (suv2 != null && suv2.Length == vc)
                {
                    Vector2[] d = new Vector2[nv];
                    for (int j = 0; j < nv; j++) d[j] = suv2[origIdx[j]];
                    m.uv2 = d;
                }
            }
            catch { }
            try
            {
                Color32[] sc = src.colors32;
                if (sc != null && sc.Length == vc)
                {
                    Color32[] d = new Color32[nv];
                    for (int j = 0; j < nv; j++) d[j] = sc[origIdx[j]];
                    m.colors32 = d;
                }
            }
            catch { }
            m.triangles = newTris;
            m.RecalculateBounds();
            return m;
        }
    }
}