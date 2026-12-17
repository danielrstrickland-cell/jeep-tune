package com.strickland.jeeptune.core;

/**
 * Geometry for the native 3D view, built from a decoded table with no Android classes so it can be tested. Index space is
 * even: columns (MAP) run left to right along x, rows (rpm) run front (row 0) to back along z, the value is height y.
 * Vertex layout: position(3) normal(3) colour(4). Lines: position(3) colour(4).
 */
public final class SurfaceMesh {
    public static final int FLOATS = 10, LINE_FLOATS = 7;
    public static final double HEIGHT = 0.7, ZS = 0.9, LINE_LIFT = 0.004;

    public final int rows, cols;
    public final double[] x, z;
    public final double[][] y;           // height per cell
    public final double lo, hi;          // value range used for height and colour
    public float[] verts;
    public short[] indices;
    public float[] ghost;                // same layout, null without a compatible compare table
    public float[] lines;                // grid, floor, wall lines, base outline, change outlines

    private final int[][] hits;

    /** Each cell-to-cell span is split into SUB steps, so colour and light blend smoothly across it. */
    public static final int SUB = 4;
    public int vr, vc;                   // smooth surface: vertex rows and columns, (rows-1)*SUB+1 and (cols-1)*SUB+1
    /** True when the mesh is one flat-topped block per cell instead of the smooth surface. */
    public boolean blocks;
    /** The box the floor and walls are drawn on: the cell centres, or half a cell wider with blocks. */
    public double bx0, bx1, bzf, bzb;
    public static final double BLOCK_FILL = 0.92;
    static final int BLOCK_VERTS = 20, BLOCK_IDX = 30;
    public double[] ticks = new double[0];   // values with a wall line and a label
    public double[] tickY = new double[0];   // their heights

    private SurfaceMesh(CalTable t, double lo, double hi, int[][] hits) {
        rows = t.rows;
        cols = t.cols;
        this.lo = lo;
        this.hi = hi;
        this.hits = hits;
        x = new double[cols];
        z = new double[rows];
        y = new double[rows][cols];
    }

    /** Index of the vertex that sits exactly on cell (r, c). */
    public int vertexOf(int r, int c) { return r * SUB * vc + c * SUB; }

    private static double[] range(CalTable t, CalTable ref) {
        double lo = Double.MAX_VALUE, hi = -Double.MAX_VALUE;
        for (int r = 0; r < t.rows; r++)
            for (int c = 0; c < t.cols; c++) {
                lo = Math.min(lo, t.val[r][c]);
                hi = Math.max(hi, t.val[r][c]);
                if (ref != null) { lo = Math.min(lo, ref.val[r][c]); hi = Math.max(hi, ref.val[r][c]); }
            }
        return new double[]{lo, hi};
    }

    public static boolean compatible(CalTable t, CalTable ref) {
        return t != null && ref != null && ref.ok() && t.ok() && ref.rows == t.rows && ref.cols == t.cols && ref.curve == t.curve;
    }

    /** Bilinear value of a cell grid at sub-vertex (i, j). */
    private static double fine(double[][] g, int i, int j) {
        int rows = g.length, cols = g[0].length;
        int r0 = Math.min(rows - 1, i / SUB), c0 = Math.min(cols - 1, j / SUB), r1 = Math.min(rows - 1, r0 + 1), c1 = Math.min(cols - 1, c0 + 1);
        double fr = (i - r0 * SUB) / (double) SUB, fc = (j - c0 * SUB) / (double) SUB;
        return (g[r0][c0] * (1 - fc) + g[r0][c1] * fc) * (1 - fr) + (g[r1][c0] * (1 - fc) + g[r1][c1] * fc) * fr;
    }

    private static double[] fineAxis(double[] a) {
        double[] f = new double[(a.length - 1) * SUB + 1];
        for (int i = 0; i < f.length; i++) {
            int k = Math.min(a.length - 2, i / SUB);
            double t = (i - k * SUB) / (double) SUB;
            f[i] = a[k] * (1 - t) + a[k + 1] * t;
        }
        return f;
    }

    private static double[][] fineGrid(double[][] g) {
        double[][] f = new double[(g.length - 1) * SUB + 1][(g[0].length - 1) * SUB + 1];
        for (int i = 0; i < f.length; i++) for (int j = 0; j < f[0].length; j++) f[i][j] = fine(g, i, j);
        return f;
    }

    /**
     * @param t must be a decoded grid (not a curve) with at least 2 rows and 2 columns
     * @param ref compare table or null
     * @param hits samples per cell or null; with hitColors the colour follows the hits instead of the value
     * @param tint raised cells pink, lowered cells light blue (needs a compatible ref)
     */
    public static SurfaceMesh build(CalTable t, CalTable ref, int[][] hits, boolean hitColors, boolean tint) {
        return build(t, ref, hits, hitColors, tint, false);
    }

    /** As above; with blocks, one flat-topped block per cell (its top at the cell's exact value) instead of the smooth surface. */
    public static SurfaceMesh build(CalTable t, CalTable ref, int[][] hits, boolean hitColors, boolean tint, boolean blocks) {
        if (t == null || !t.ok() || t.curve || t.rows < 2 || t.cols < 2) throw new IllegalArgumentException("not a grid");
        boolean cmp = compatible(t, ref);
        double[] rg = range(t, cmp ? ref : null);
        SurfaceMesh m = new SurfaceMesh(t, rg[0], rg[1], hits);
        double span = rg[1] - rg[0];
        for (int c = 0; c < t.cols; c++) m.x[c] = c / (double) (t.cols - 1) * 2 - 1;
        for (int r = 0; r < t.rows; r++) m.z[r] = (1 - 2.0 * r / (t.rows - 1)) * ZS;
        int maxHits = 1;
        if (hits != null) for (int[] row : hits) for (int h : row) maxHits = Math.max(maxHits, h);
        // per-cell grids: height, colour position 0..1, and how far the cell moved from the compare table (-1..1)
        double[][] cf = new double[t.rows][t.cols], up = new double[t.rows][t.cols], down = new double[t.rows][t.cols];
        boolean byHits = hitColors && hits != null;
        for (int r = 0; r < t.rows; r++)
            for (int c = 0; c < t.cols; c++) {
                m.y[r][c] = span <= 0 ? 0 : HEIGHT * (t.val[r][c] - rg[0]) / span;
                cf[r][c] = byHits ? Math.sqrt(hits[r][c] / (double) maxHits) : (span <= 0 ? 0 : (t.val[r][c] - rg[0]) / span);
                if (tint && cmp && t.raw[r][c] != ref.raw[r][c]) {
                    if (t.val[r][c] > ref.val[r][c]) up[r][c] = 1; else down[r][c] = 1;
                }
            }
        m.blocks = blocks;
        double hx = blocks ? 1.0 / (t.cols - 1) : 0, hz = blocks ? ZS / (t.rows - 1) : 0;
        m.bx0 = m.x[0] - hx;
        m.bx1 = m.x[t.cols - 1] + hx;
        m.bzf = m.z[0] + hz;
        m.bzb = m.z[t.rows - 1] - hz;
        m.buildTicks();
        if (blocks) {
            int[][] colour = new int[t.rows][t.cols];
            for (int r = 0; r < t.rows; r++)
                for (int c = 0; c < t.cols; c++) {
                    int col = byHits ? Ramp.argb(cf[r][c]) : Ramp.surface(cf[r][c]);
                    if (up[r][c] > 0) col = Ramp.mix(col & 0xFFFFFF, Ramp.SURF_UP, 0.6) | 0xFF000000;
                    if (down[r][c] > 0) col = Ramp.mix(col & 0xFFFFFF, Ramp.SURF_DOWN, 0.6) | 0xFF000000;
                    colour[r][c] = col;
                }
            m.verts = m.blockVerts(m.y, colour, 1f);
            m.indices = new short[t.rows * t.cols * BLOCK_IDX];
            int q = 0;
            for (int cell = 0; cell < t.rows * t.cols; cell++)
                for (int f = 0; f < 5; f++) {
                    int a = cell * BLOCK_VERTS + f * 4;
                    m.indices[q++] = (short) a; m.indices[q++] = (short) (a + 1); m.indices[q++] = (short) (a + 2);
                    m.indices[q++] = (short) a; m.indices[q++] = (short) (a + 2); m.indices[q++] = (short) (a + 3);
                }
            if (cmp) {
                double[][] gy = new double[t.rows][t.cols];
                for (int r = 0; r < t.rows; r++)
                    for (int c = 0; c < t.cols; c++) gy[r][c] = span <= 0 ? 0 : HEIGHT * (ref.val[r][c] - rg[0]) / span;
                m.ghost = m.blockVerts(gy, null, 0.30f);
            }
            m.lines = m.buildLines(t, cmp ? ref : null);
            return m;
        }
        m.vr = (t.rows - 1) * SUB + 1;
        m.vc = (t.cols - 1) * SUB + 1;
        m.verts = new float[m.vr * m.vc * FLOATS];
        m.indices = new short[(m.vr - 1) * (m.vc - 1) * 6];
        double[] fx = fineAxis(m.x), fz = fineAxis(m.z);
        double[][] fy = fineGrid(m.y);
        float[] rgb = new float[3];
        for (int i = 0; i < m.vr; i++) {
            for (int j = 0; j < m.vc; j++) {
                int o = (i * m.vc + j) * FLOATS;
                m.verts[o] = (float) fx[j];
                m.verts[o + 1] = (float) fy[i][j];
                m.verts[o + 2] = (float) fz[i];
                double[] n = normalOf(fy, fx, fz, i, j);
                m.verts[o + 3] = (float) n[0];
                m.verts[o + 4] = (float) n[1];
                m.verts[o + 5] = (float) n[2];
                double f = fine(cf, i, j);
                int col = byHits ? Ramp.argb(f) : Ramp.surface(f);
                double u = fine(up, i, j), d = fine(down, i, j);
                if (u > 0) col = Ramp.mix(col & 0xFFFFFF, Ramp.SURF_UP, 0.6 * u) | 0xFF000000;
                if (d > 0) col = Ramp.mix(col & 0xFFFFFF, Ramp.SURF_DOWN, 0.6 * d) | 0xFF000000;
                Ramp.rgb(col, rgb, 0);
                m.verts[o + 6] = rgb[0];
                m.verts[o + 7] = rgb[1];
                m.verts[o + 8] = rgb[2];
                m.verts[o + 9] = 1f;
            }
        }
        int k = 0;
        for (int i = 0; i < m.vr - 1; i++)
            for (int j = 0; j < m.vc - 1; j++) {
                short a = (short) (i * m.vc + j), b = (short) (a + 1), c2 = (short) (a + m.vc), d = (short) (c2 + 1);
                m.indices[k++] = a; m.indices[k++] = b; m.indices[k++] = d;
                m.indices[k++] = a; m.indices[k++] = d; m.indices[k++] = c2;
            }
        if (cmp) m.ghost = ghost(m, t, ref, fx, fz);
        m.lines = m.buildLines(t, cmp ? ref : null);
        return m;
    }

    /**
     * Blocks: per cell a top face and four sides (4 vertices each, flat normals), top at height h[r][c]. colour null
     * gives the grey ghost colour. A block always has a little height so a zero cell still shows.
     */
    private float[] blockVerts(double[][] h, int[][] colour, float alpha) {
        float[] v = new float[rows * cols * BLOCK_VERTS * FLOATS];
        double hx = 1.0 / (cols - 1) * BLOCK_FILL, hz = ZS / (rows - 1) * BLOCK_FILL;
        float[] rgb = {0.50f, 0.61f, 0.71f};
        int o = 0;
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++) {
                double x0 = x[c] - hx, x1 = x[c] + hx, z0 = z[r] - hz, z1 = z[r] + hz, top = Math.max(h[r][c], 0.004);
                if (colour != null) Ramp.rgb(colour[r][c], rgb, 0);
                double[][] f = {
                        {x0, top, z1, x1, top, z1, x1, top, z0, x0, top, z0, 0, 1, 0},        // top
                        {x0, 0, z1, x1, 0, z1, x1, top, z1, x0, top, z1, 0, 0, 1},            // toward +z
                        {x1, 0, z0, x0, 0, z0, x0, top, z0, x1, top, z0, 0, 0, -1},           // toward -z
                        {x1, 0, z1, x1, 0, z0, x1, top, z0, x1, top, z1, 1, 0, 0},            // +x
                        {x0, 0, z0, x0, 0, z1, x0, top, z1, x0, top, z0, -1, 0, 0}};          // -x
                for (double[] q : f)
                    for (int k = 0; k < 4; k++) {
                        v[o++] = (float) q[k * 3]; v[o++] = (float) q[k * 3 + 1]; v[o++] = (float) q[k * 3 + 2];
                        v[o++] = (float) q[12]; v[o++] = (float) q[13]; v[o++] = (float) q[14];
                        v[o++] = rgb[0]; v[o++] = rgb[1]; v[o++] = rgb[2]; v[o++] = alpha;
                    }
            }
        return v;
    }

    /** Round values (1, 2 or 5 times a power of ten apart, up to 7 of them) inside lo..hi for the wall lines and labels. */
    static double[] niceTicks(double lo, double hi) {
        double span = hi - lo;
        if (!(span > 0)) return new double[0];
        double raw = span / 5, pow = Math.pow(10, Math.floor(Math.log10(raw))), step = pow;
        for (double k : new double[]{1, 2, 5, 10}) { step = k * pow; if (span / step <= 6) break; }
        java.util.List<Double> out = new java.util.ArrayList<>();
        for (long n = (long) Math.ceil(lo / step - 1e-9); n * step <= hi + step * 1e-9; n++) out.add(Math.round(n * step * 1e9) / 1e9);
        double[] a = new double[out.size()];
        for (int i = 0; i < a.length; i++) a[i] = out.get(i);
        return a;
    }

    private void buildTicks() {
        ticks = niceTicks(lo, hi);
        tickY = new double[ticks.length];
        for (int i = 0; i < ticks.length; i++) tickY[i] = HEIGHT * (ticks[i] - lo) / (hi - lo);
    }

    private static float[] ghost(SurfaceMesh m, CalTable t, CalTable ref, double[] fx, double[] fz) {
        float[] g = new float[m.verts.length];
        double span = m.hi - m.lo;
        double[][] gy = new double[t.rows][t.cols];
        for (int r = 0; r < t.rows; r++)
            for (int c = 0; c < t.cols; c++) gy[r][c] = span <= 0 ? 0 : HEIGHT * (ref.val[r][c] - m.lo) / span;
        double[][] fy = fineGrid(gy);
        for (int i = 0; i < m.vr; i++)
            for (int j = 0; j < m.vc; j++) {
                int o = (i * m.vc + j) * FLOATS;
                g[o] = (float) fx[j];
                g[o + 1] = (float) fy[i][j];
                g[o + 2] = (float) fz[i];
                double[] n = normalOf(fy, fx, fz, i, j);
                g[o + 3] = (float) n[0];
                g[o + 4] = (float) n[1];
                g[o + 5] = (float) n[2];
                g[o + 6] = 0.50f; g[o + 7] = 0.61f; g[o + 8] = 0.71f; g[o + 9] = 0.30f;
            }
        return g;
    }

    private double[] normal(int r, int c) { return normalOf(y, x, z, r, c); }

    /** Per-vertex normal from central differences of the height grid (one-sided at the edges). */
    static double[] normalOf(double[][] h, double[] x, double[] z, int r, int c) {
        int rows = h.length, cols = h[0].length;
        int c0 = Math.max(0, c - 1), c1 = Math.min(cols - 1, c + 1), r0 = Math.max(0, r - 1), r1 = Math.min(rows - 1, r + 1);
        double dydx = (h[r][c1] - h[r][c0]) / (x[c1] - x[c0]);
        double dydz = (h[r1][c] - h[r0][c]) / (z[r1] - z[r0]);
        double nx = -dydx, ny = 1, nz = -dydz;
        double l = Math.sqrt(nx * nx + ny * ny + nz * nz);
        return new double[]{nx / l, ny / l, nz / l};
    }

    private float[] buildLines(CalTable t, CalTable ref) {
        boolean cmp = ref != null;
        int changed = 0;
        if (cmp) for (int r = 0; r < rows; r++) for (int c = 0; c < cols; c++) if (t.raw[r][c] != ref.raw[r][c]) changed++;
        int floorRows = (rows + 1) / 2;
        int surf = blocks ? 0 : rows * (cols - 1) + cols * (rows - 1);
        int segs = surf + 4 + changed * 4 + cols + floorRows + ticks.length * 2 + 3;
        float[] l = new float[segs * 2 * LINE_FLOATS];
        int[] o = {0};
        if (!blocks) {
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols - 1; c++)
                    seg(l, o, x[c], y[r][c] + LINE_LIFT, z[r], x[c + 1], y[r][c + 1] + LINE_LIFT, z[r], 0.04f, 0.06f, 0.09f, 0.45f);
            for (int c = 0; c < cols; c++)
                for (int r = 0; r < rows - 1; r++)
                    seg(l, o, x[c], y[r][c] + LINE_LIFT, z[r], x[c], y[r + 1][c] + LINE_LIFT, z[r + 1], 0.04f, 0.06f, 0.09f, 0.45f);
        }
        double xl = bx0, xr = bx1, zf = bzf, zb = bzb;
        // floor grid under the surface, then the two back walls: a line per round value, and the three corner posts
        for (int c = 0; c < cols; c++) seg(l, o, x[c], 0, zf, x[c], 0, zb, 0.22f, 0.27f, 0.33f, 0.55f);
        for (int r = 0; r < rows; r += 2) seg(l, o, xl, 0, z[r], xr, 0, z[r], 0.22f, 0.27f, 0.33f, 0.55f);
        for (double ty : tickY) {
            seg(l, o, xl, ty, zf, xl, ty, zb, 0.30f, 0.36f, 0.43f, 0.7f);
            seg(l, o, xl, ty, zb, xr, ty, zb, 0.30f, 0.36f, 0.43f, 0.7f);
        }
        seg(l, o, xl, 0, zb, xl, HEIGHT, zb, 0.30f, 0.36f, 0.43f, 0.7f);
        seg(l, o, xl, 0, zf, xl, HEIGHT, zf, 0.30f, 0.36f, 0.43f, 0.7f);
        seg(l, o, xr, 0, zb, xr, HEIGHT, zb, 0.30f, 0.36f, 0.43f, 0.7f);
        seg(l, o, xl, 0, zf, xr, 0, zf, 0.45f, 0.5f, 0.55f, 0.8f);
        seg(l, o, xr, 0, zf, xr, 0, zb, 0.45f, 0.5f, 0.55f, 0.8f);
        seg(l, o, xr, 0, zb, xl, 0, zb, 0.45f, 0.5f, 0.55f, 0.8f);
        seg(l, o, xl, 0, zb, xl, 0, zf, 0.45f, 0.5f, 0.55f, 0.8f);
        if (cmp) {
            float[] rgb = new float[3];
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++) {
                    if (t.raw[r][c] == ref.raw[r][c]) continue;
                    Ramp.rgb(t.val[r][c] > ref.val[r][c] ? Ramp.SURF_UP : Ramp.SURF_DOWN, rgb, 0);
                    square(l, o, r, c, blocks ? 0.47 : 0.4, rgb[0], rgb[1], rgb[2], 1f);
                }
        }
        return l;
    }

    /** Lines for a square ring (half-size = frac of a cell step) around one cell, at the surface height. */
    public float[] ring(int r, int c, double frac, float cr, float cg, float cb) {
        float[] l = new float[4 * 2 * LINE_FLOATS];
        square(l, new int[]{0}, r, c, frac, cr, cg, cb, 1f);
        return l;
    }

    private void square(float[] l, int[] o, int r, int c, double frac, float cr, float cg, float cb, float ca) {
        double hx = 2.0 / (cols - 1) * frac, hz = 2.0 * ZS / (rows - 1) * frac, yy = y[r][c] + 0.012;
        double x0 = x[c] - hx, x1 = x[c] + hx, z0 = z[r] - hz, z1 = z[r] + hz;
        seg(l, o, x0, yy, z0, x1, yy, z0, cr, cg, cb, ca);
        seg(l, o, x1, yy, z0, x1, yy, z1, cr, cg, cb, ca);
        seg(l, o, x1, yy, z1, x0, yy, z1, cr, cg, cb, ca);
        seg(l, o, x0, yy, z1, x0, yy, z0, cr, cg, cb, ca);
    }

    private static void seg(float[] l, int[] o, double x0, double y0, double z0, double x1, double y1, double z1,
                            float r, float g, float b, float a) {
        int i = o[0];
        l[i++] = (float) x0; l[i++] = (float) y0; l[i++] = (float) z0; l[i++] = r; l[i++] = g; l[i++] = b; l[i++] = a;
        l[i++] = (float) x1; l[i++] = (float) y1; l[i++] = (float) z1; l[i++] = r; l[i++] = g; l[i++] = b; l[i++] = a;
        o[0] = i;
    }

    // ---------- positions and picking ----------

    /** World position of a fractional cell position (row, col); out[3]. y is the surface height there. */
    public void worldPos(double row, double col, double[] out) {
        row = Math.max(0, Math.min(rows - 1, row));
        col = Math.max(0, Math.min(cols - 1, col));
        int r0 = (int) Math.floor(row), c0 = (int) Math.floor(col);
        int r1 = Math.min(rows - 1, r0 + 1), c1 = Math.min(cols - 1, c0 + 1);
        double fr = row - r0, fc = col - c0;
        double a = y[r0][c0] * (1 - fc) + y[r0][c1] * fc, b = y[r1][c0] * (1 - fc) + y[r1][c1] * fc;
        out[0] = x[c0] * (1 - fc) + x[c1] * fc;
        out[1] = blocks ? y[fr < 0.5 ? r0 : r1][fc < 0.5 ? c0 : c1] : a * (1 - fr) + b * fr;
        out[2] = z[r0] * (1 - fr) + z[r1] * fr;
    }

    /** Nearest cell {row, col} under a ray (Moller-Trumbore over the surface triangles), or null when it misses. */
    public int[] pick(double[] o, double[] d) {
        if (blocks) return pickBlock(o, d);
        double best = Double.MAX_VALUE;
        double[] hit = null;
        double[] p = new double[3];
        for (int r = 0; r < rows - 1; r++)
            for (int c = 0; c < cols - 1; c++) {
                double[][] v = {pt(r, c), pt(r, c + 1), pt(r + 1, c + 1), pt(r + 1, c)};
                double t1 = tri(o, d, v[0], v[1], v[2]), t2 = tri(o, d, v[0], v[2], v[3]);
                double t = Math.min(t1 < 0 ? Double.MAX_VALUE : t1, t2 < 0 ? Double.MAX_VALUE : t2);
                if (t < best) { best = t; hit = new double[]{o[0] + d[0] * t, o[2] + d[2] * t}; }
            }
        if (hit == null) return null;
        int bc = 0, br = 0;
        double bd = Double.MAX_VALUE;
        for (int c = 0; c < cols; c++) if (Math.abs(x[c] - hit[0]) < bd) { bd = Math.abs(x[c] - hit[0]); bc = c; }
        bd = Double.MAX_VALUE;
        for (int r = 0; r < rows; r++) if (Math.abs(z[r] - hit[1]) < bd) { bd = Math.abs(z[r] - hit[1]); br = r; }
        return new int[]{br, bc};
    }

    /** Blocks: the cell whose block the ray enters first, or null. */
    private int[] pickBlock(double[] o, double[] d) {
        double hx = 1.0 / (cols - 1) * BLOCK_FILL, hz = ZS / (rows - 1) * BLOCK_FILL, best = Double.MAX_VALUE;
        int[] hit = null;
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++) {
                double t = boxHit(o, d, x[c] - hx, x[c] + hx, 0, Math.max(y[r][c], 0.004), z[r] - hz, z[r] + hz);
                if (t >= 0 && t < best) { best = t; hit = new int[]{r, c}; }
            }
        return hit;
    }

    /** Distance along the ray o + t*d to where it enters the box, or -1 when it misses (slab test). */
    static double boxHit(double[] o, double[] d, double x0, double x1, double y0, double y1, double z0, double z1) {
        double[] lo = {x0, y0, z0}, hi = {x1, y1, z1};
        double tn = 0, tf = Double.MAX_VALUE;
        for (int k = 0; k < 3; k++) {
            if (Math.abs(d[k]) < 1e-12) {
                if (o[k] < lo[k] || o[k] > hi[k]) return -1;
                continue;
            }
            double a = (lo[k] - o[k]) / d[k], b = (hi[k] - o[k]) / d[k];
            tn = Math.max(tn, Math.min(a, b));
            tf = Math.min(tf, Math.max(a, b));
            if (tn > tf) return -1;
        }
        return tn;
    }

    /** Height of the point a block's value label hangs on: just above the middle of its top. */
    public double labelY(int r, int c) { return Math.max(y[r][c], 0.004) + 0.012; }

    /**
     * Blocks: true when another block stands between the eye and the label point of cell (r, c), so the value on a
     * block behind a taller one is not drawn through it.
     */
    public boolean labelHidden(double[] eye, int r, int c) {
        if (!blocks) return false;
        double[] p = {x[c], labelY(r, c), z[r]}, d = Mat4.sub(p, eye);
        double hx = 1.0 / (cols - 1) * BLOCK_FILL, hz = ZS / (rows - 1) * BLOCK_FILL, low = Math.min(eye[1], p[1]);
        for (int rr = 0; rr < rows; rr++)
            for (int cc = 0; cc < cols; cc++) {
                double top = Math.max(y[rr][cc], 0.004);
                if (top <= low || (rr == r && cc == c)) continue;      // the whole sight line is above this block
                double t = boxHit(eye, d, x[cc] - hx, x[cc] + hx, 0, top, z[rr] - hz, z[rr] + hz);
                if (t >= 0 && t < 1) return true;
            }
        return false;
    }

    private double[] pt(int r, int c) { return new double[]{x[c], y[r][c], z[r]}; }

    private static double tri(double[] o, double[] d, double[] a, double[] b, double[] c) {
        double[] e1 = Mat4.sub(b, a), e2 = Mat4.sub(c, a);
        double[] pv = Mat4.cross(d, e2);
        double det = Mat4.dot(e1, pv);
        if (Math.abs(det) < 1e-12) return -1;
        double inv = 1 / det;
        double[] tv = Mat4.sub(o, a);
        double u = Mat4.dot(tv, pv) * inv;
        if (u < 0 || u > 1) return -1;
        double[] qv = Mat4.cross(tv, e1);
        double v = Mat4.dot(d, qv) * inv;
        if (v < 0 || u + v > 1) return -1;
        double t = Mat4.dot(e2, qv) * inv;
        return t > 0 ? t : -1;
    }
}
