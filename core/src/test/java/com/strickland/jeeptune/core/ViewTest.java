package com.strickland.jeeptune.core;

import java.util.List;

/** Maths behind the native viewer: camera, mesh, picking, tilt, motion gate, replay steps, tooltip. No Android needed. */
public class ViewTest {
    private static CalTable sparkA(byte[] img) {
        CalDef d = CalTest.realDef();
        return new CalImage(img, d).table(d.table("sparkA"));
    }

    public static void rampEndsAndMiddle() {
        T.eq(0xFFE6F1FB, Ramp.argb(0), "low is pale blue");
        T.eq(0xFFBA7517, Ramp.argb(1), "high is amber");
        T.eq(0xFFE6F1FB, Ramp.argb(-5), "clamped low");
        T.eq(0xFFBA7517, Ramp.argb(9), "clamped high");
        int mid = Ramp.argb(0.5);
        T.near((0xE6 + 0xBA) / 2.0, (mid >> 16) & 255, 1.0, "mid red");
    }

    public static void meshNormalsAndColours() {
        CalDef d = CalTest.realDef();
        byte[] img = CalTest.image(d);
        CalTable t = sparkA(img);
        SurfaceMesh m = SurfaceMesh.build(t, null, null, false, false);
        int S = SurfaceMesh.SUB, vr = 16 * S + 1, vc = 8 * S + 1;
        T.eq(vr, m.vr, "vertex rows");
        T.eq(vr * vc * SurfaceMesh.FLOATS, m.verts.length, "vertex floats");
        T.eq((vr - 1) * (vc - 1) * 6, m.indices.length, "indices");
        T.ok(vr * vc < 32767, "fits 16-bit indices");
        // values rise with row and column, so the slope tilts normals; every normal is unit length with y > 0
        for (int i = 0; i < vr * vc; i++) {
            int o = i * SurfaceMesh.FLOATS;
            double l = Math.sqrt(m.verts[o + 3] * m.verts[o + 3] + m.verts[o + 4] * m.verts[o + 4] + m.verts[o + 5] * m.verts[o + 5]);
            T.near(1, l, 1e-5, "unit normal");
            T.ok(m.verts[o + 4] > 0, "normal faces up");
        }
        T.ok(m.verts[3] < 0, "height rises with column, so the normal leans back toward -x");
        // lowest cell navy, highest coral (the surface ramp), and a cell's own vertex carries its exact height
        T.near(0x1B / 255.0, m.verts[6], 1e-3, "low colour red");
        int last = m.vertexOf(16, 8) * SurfaceMesh.FLOATS;
        T.eq(vr * vc - 1, m.vertexOf(16, 8), "last cell is the last vertex");
        T.near(0xF2 / 255.0, m.verts[last + 6], 1e-3, "high colour red");
        int mid = m.vertexOf(7, 4) * SurfaceMesh.FLOATS;
        T.near(m.y[7][4], m.verts[mid + 1], 1e-6, "cell vertex height");
        T.near((m.y[7][4] + m.y[7][5]) / 2, m.verts[mid + 2 * SurfaceMesh.FLOATS + 1], 1e-6, "halfway vertex is the bilinear height");
        T.eq(0xFF1B2A4A, Ramp.surface(-1), "surface ramp low");
        T.eq(0xFFF2603C, Ramp.surface(2), "surface ramp high");
        T.eq(0xFF3FB8A0, Ramp.surface(0.55), "surface ramp stop");
        double[] tk = SurfaceMesh.niceTicks(3, 40);
        T.eq(java.util.Arrays.toString(new double[]{10, 20, 30, 40}), java.util.Arrays.toString(tk), "round wall values");
        T.eq("[1.0, 1.5, 2.0]", java.util.Arrays.toString(SurfaceMesh.niceTicks(0.9, 2.2)), "small range");
        T.eq("[-6.0, -4.0, -2.0, 0.0]", java.util.Arrays.toString(SurfaceMesh.niceTicks(-7, 0)), "negative range");
        T.eq(0, SurfaceMesh.niceTicks(5, 5).length, "flat table has no ticks");
        T.ok(m.ticks.length >= 3 && m.ticks.length <= 8 && m.tickY[0] >= 0 && m.tickY[m.ticks.length - 1] <= SurfaceMesh.HEIGHT + 1e-9, "ticks inside the box");
        T.near(SurfaceMesh.HEIGHT, m.verts[last + 1], 1e-5, "highest vertex at full height");
        T.ok(m.ghost == null, "no ghost without compare");
    }

    public static void flatSurfaceNormalIsUp() {
        double[][] h = new double[3][3];
        double[] x = {-1, 0, 1}, z = {1, 0, -1};
        double[] n = SurfaceMesh.normalOf(h, x, z, 1, 1);
        T.near(0, n[0], 1e-9, "nx");
        T.near(1, n[1], 1e-9, "ny");
        T.near(0, n[2], 1e-9, "nz");
    }

    public static void ghostTintAndOutlines() {
        CalDef d = CalTest.realDef();
        byte[] a = CalTest.image(d), b = CalTest.image(d);
        CalTable ref = sparkA(a);
        b[ref.addr[3][3]] += 6;     // raised
        b[ref.addr[5][5]] -= 6;     // lowered
        CalTable cur = sparkA(b);
        SurfaceMesh plain = SurfaceMesh.build(cur, ref, null, false, false);
        SurfaceMesh tint = SurfaceMesh.build(cur, ref, null, false, true);
        T.ok(tint.ghost != null && tint.ghost.length == tint.verts.length, "ghost made");
        T.near(0.3, tint.ghost[9], 1e-6, "ghost alpha 0.3");
        int o = tint.vertexOf(3, 3) * SurfaceMesh.FLOATS, p = tint.vertexOf(5, 5) * SurfaceMesh.FLOATS;
        T.ok(tint.verts[o + 6] > plain.verts[o + 6] + 0.2f, "raised cell tinted pink (more red)");
        T.ok(tint.verts[p + 8] > plain.verts[p + 8] + 0.2f, "lowered cell tinted light blue (more blue)");
        int far = tint.vertexOf(10, 1) * SurfaceMesh.FLOATS;
        T.near(plain.verts[far + 6], tint.verts[far + 6], 1e-6, "unchanged cells keep their colour");
        int plainSegs = plain.lines.length / SurfaceMesh.LINE_FLOATS / 2;
        T.eq(17 * 8 + 9 * 16 + 4 + 2 * 4 + 9 + 9 + plain.ticks.length * 2 + 3, plainSegs, "grid + base + two change rings + floor + walls");
    }

    public static void hitColouring() {
        CalDef d = CalTest.realDef();
        CalTable t = sparkA(CalTest.image(d));
        int[][] hits = new int[17][9];
        hits[4][4] = 100;
        SurfaceMesh m = SurfaceMesh.build(t, null, hits, true, false);
        int o = m.vertexOf(4, 4) * SurfaceMesh.FLOATS, q = m.vertexOf(0, 1) * SurfaceMesh.FLOATS;
        T.near(0xBA / 255.0, m.verts[o + 6], 1e-3, "busiest cell is amber");
        T.near(0xE6 / 255.0, m.verts[q + 6], 1e-3, "empty cell is pale");
    }

    public static void blocksOnePerCell() {
        CalDef d = CalTest.realDef();
        byte[] a = CalTest.image(d), b = CalTest.image(d);
        CalTable ref = sparkA(a);
        b[ref.addr[3][3]] += 6;
        CalTable cur = sparkA(b);
        SurfaceMesh m = SurfaceMesh.build(cur, ref, null, false, true, true), s = SurfaceMesh.build(cur, ref, null, false, true);
        int F = SurfaceMesh.FLOATS, cells = 17 * 9;
        T.ok(m.blocks && !s.blocks, "blocks flag");
        T.eq(cells * 20 * F, m.verts.length, "5 faces of 4 vertices per cell");
        T.eq(cells * 30, m.indices.length, "10 triangles per cell");
        T.ok(m.ghost != null && m.ghost.length == m.verts.length, "ghost blocks share the index buffer");
        int max = 0;
        for (short i : m.indices) max = Math.max(max, i);
        T.eq(cells * 20 - 1, max, "indices reach the last vertex and fit 16 bits");
        // the first four vertices of a cell are its top: flat at the cell's exact height, normal straight up
        int o = (7 * 9 + 4) * 20 * F;
        for (int k = 0; k < 4; k++) {
            T.near(m.y[7][4], m.verts[o + k * F + 1], 1e-6, "top at the cell value");
            T.near(1, m.verts[o + k * F + 4], 1e-6, "top normal up");
        }
        T.near(m.x[4] - 1.0 / 8 * SurfaceMesh.BLOCK_FILL, m.verts[o], 1e-6, "block spans most of the cell, with a gap");
        T.near(0, m.verts[o + 4 * F + 1], 1e-6, "sides start at the floor");
        // same colour as the smooth surface at the cell, tint included
        int so = s.vertexOf(7, 4) * F, c33 = (3 * 9 + 3) * 20 * F, s33 = s.vertexOf(3, 3) * F;
        T.near(s.verts[so + 6], m.verts[o + 6], 1e-6, "block colour = surface colour");
        T.near(s.verts[s33 + 6], m.verts[c33 + 6], 1e-6, "raised block tinted like the surface");
        // floor box is half a cell wider than the cell centres; no surface cell lines
        T.near(-1 - 1.0 / 8, m.bx0, 1e-9, "left edge");
        T.near(SurfaceMesh.ZS + SurfaceMesh.ZS / 16, m.bzf, 1e-9, "front edge");
        T.near(-1, s.bx0, 1e-9, "smooth surface keeps its box");
        T.eq(4 + 4 + 9 + 9 + m.ticks.length * 2 + 3, m.lines.length / SurfaceMesh.LINE_FLOATS / 2, "base + one change ring + floor + walls");
        // a zero cell still gets a sliver of height
        double lowest = Double.MAX_VALUE;
        for (int r = 0; r < 17; r++) for (int c = 0; c < 9; c++) lowest = Math.min(lowest, m.y[r][c]);
        T.near(0, lowest, 1e-9, "lowest cell is at the floor");
        // dots ride on the block top, not the slope between cells
        double[] wp = new double[3];
        m.worldPos(7.3, 4.2, wp);
        T.near(m.y[7][4], wp[1], 1e-9, "position inside a block sits on its top");
    }

    public static void blocksPickAndHideLabels() {
        CalDef d = CalTest.realDef();
        CalTable t = sparkA(CalTest.image(d));
        SurfaceMesh m = SurfaceMesh.build(t, null, null, false, false, true);
        // straight down onto a block picks it
        int[] hit = m.pick(new double[]{m.x[2], 5, m.z[11]}, new double[]{0, -1, 0});
        T.ok(hit != null && hit[0] == 11 && hit[1] == 2, "pick from above");
        T.ok(m.pick(new double[]{0, 5, 0}, new double[]{1, 0, 0}) == null, "miss");
        // a level ray from the front stops at the first block tall enough to reach it
        int tall = -1;
        for (int r = 0; r < 17 && tall < 0; r++) if (m.y[r][4] > 0.3) tall = r;
        T.ok(tall > 0, "spark rises with rpm");
        int[] front = m.pick(new double[]{m.x[4], 0.3, 5}, new double[]{0, 0, -1});
        T.ok(front != null && front[0] == tall && front[1] == 4, "level ray hits the first tall block");
        T.near(4.0, SurfaceMesh.boxHit(new double[]{0, 0.5, 5}, new double[]{0, 0, -1}, -1, 1, 0, 1, -1, 1), 1e-9, "box entry distance");
        T.ok(SurfaceMesh.boxHit(new double[]{0, 2, 5}, new double[]{0, 0, -1}, -1, 1, 0, 1, -1, 1) < 0, "ray over the box");
        // labels: from high above nothing is hidden; from low in front, a short block behind a tall one is
        double[] above = {0, 6, 0.2};
        for (int r = 0; r < 17; r++) for (int c = 0; c < 9; c++) T.ok(!m.labelHidden(above, r, c), "visible from above");
        double[] behind = {m.x[4], 0.02, -6};       // looking from the high-rpm side, low: tall rows stand in front
        T.ok(m.labelHidden(behind, 0, 4), "low front-row block hidden behind the tall rows");
        T.ok(!m.labelHidden(behind, 16, 4), "nearest block is never hidden");
        T.ok(!SurfaceMesh.build(t, null, null, false, false).labelHidden(behind, 0, 4), "smooth surface hides nothing");
    }

    public static void cameraRaysPickTheCellUnderTheCursor() {
        CalDef d = CalTest.realDef();
        CalTable t = sparkA(CalTest.image(d));
        SurfaceMesh m = SurfaceMesh.build(t, null, null, false, false);
        Cam cam = new Cam();
        double w = 1000, h = 700;
        double[] vp = new double[16];
        cam.viewProj(w / h, vp, null);
        int[] want = {6, 3};
        double[] wp = new double[3];
        m.worldPos(want[0], want[1], wp);
        double[] px = cam.project(vp, wp[0], wp[1], wp[2], w, h);
        T.ok(px != null && px[0] > 0 && px[0] < w && px[1] > 0 && px[1] < h, "cell is on screen");
        double[] o = new double[3], dir = new double[3];
        T.ok(cam.ray(px[0], px[1], w, h, o, dir), "ray");
        int[] hit = m.pick(o, dir);
        T.ok(hit != null && hit[0] == want[0] && hit[1] == want[1], "picked " + (hit == null ? "nothing" : hit[0] + "," + hit[1]));
        T.ok(m.pick(new double[]{0, 5, 0}, new double[]{1, 0, 0}) == null, "miss");
        // straight overhead
        cam.pitch = Math.PI / 2 - 0.03;
        cam.yaw = 0;
        double[] o2 = new double[3], d2 = new double[3];
        cam.ray(w / 2, h / 2, w, h, o2, d2);
        int[] mid = m.pick(o2, d2);
        T.ok(mid != null && mid[0] == 8 && mid[1] == 4, "centre of the table from above");
    }

    public static void cameraGesturesAndReset() {
        Cam c = new Cam();
        c.orbit(100, 0);
        T.ok(c.yaw < Cam.DEF_YAW, "drag right turns the view");
        c.orbit(0, 5000);
        T.ok(c.pitch <= Math.PI / 2, "pitch clamped");
        c.zoom(2);
        T.near(Cam.DEF_DIST / 2, c.dist, 1e-9, "pinch out zooms in");
        c.zoom(1000);
        T.ok(c.dist >= 1.4, "zoom limit");
        c.twist(0.5);
        c.pan(40, 40, 700);
        T.ok(c.panX != 0 && c.panY != 0 && c.roll == 0.5, "pan and twist");
        c.tiltYaw = 0.3;
        c.reset();
        T.eq(Cam.DEF_YAW, c.yaw, "yaw reset");
        T.eq(0.0, c.roll, "roll reset");
        T.eq(0.0, c.panX, "pan reset");
        T.near(0.3, c.tiltYaw, 1e-12, "tilt offset is separate from the reset");
        double[] a = new double[16], b = new double[16], inv = new double[16], id = new double[16];
        c.viewProj(1.5, a, null);
        T.ok(Mat4.invert(inv, a), "invertible");
        Mat4.mul(id, a, inv);
        for (int i = 0; i < 16; i++) T.near(i % 5 == 0 ? 1 : 0, id[i], 1e-6, "A * A^-1");
    }

    public static void tiltMaths() {
        float[] ident = {1, 0, 0, 0, 1, 0, 0, 0, 1};
        double cs = Math.cos(0.3), sn = Math.sin(0.3);
        float[] aboutX = {1, 0, 0, 0, (float) cs, (float) -sn, 0, (float) sn, (float) cs};
        double[] r0 = TiltOrbit.relative(ident, aboutX, 0);
        T.near(0.3, r0[0], 1e-5, "rotation about x");
        T.near(0, r0[1], 1e-5, "none about y");
        double[] r1 = TiltOrbit.relative(ident, aboutX, 1);
        T.near(0, r1[0], 1e-5, "display rotated 90: x becomes y");
        T.near(-0.3, r1[1], 1e-5, "sign flips");
        double[] same = TiltOrbit.relative(aboutX, aboutX, 0);
        T.near(0, same[0], 1e-9, "no change from the reference");
        double[] g = TiltOrbit.gyroStep(1.0, 0, 0.1, 0);
        T.near(0.1, g[0], 1e-9, "gyro integrates");
        double[] cam = TiltOrbit.toCamera(new double[]{10, -10}, 1, 1);
        T.near(1, cam[0], 1e-9, "yaw limited");
        T.near(1, cam[1], 1e-9, "pitch limited");
    }

    public static void motionGate() {
        T.ok(!MotionGate.moving(100000, 0, Double.NaN), "no live data, no GPS: free to tilt");
        T.ok(MotionGate.moving(100000, 96000, Double.NaN), "LIVE 4 s ago blocks");
        T.ok(!MotionGate.moving(100000, 94000, Double.NaN), "LIVE 6 s ago is old");
        T.ok(MotionGate.moving(100000, 0, 5.1), "5.1 mph blocks");
        T.ok(!MotionGate.moving(100000, 0, 4.9), "4.9 mph is fine");
        T.near(11.18, MotionGate.mph(5), 0.01, "5 m/s is 11.2 mph");
    }

    public static void replayStepsAndToggle() {
        TuneCsv csv = TuneCsv.parse("time_ms,rpm,map\n0,1000,30\n1000,1500,40\n2000,2000,50\n3000,2500,60\n");
        Replay r = new Replay(csv, null);
        r.step(1);
        T.near(1000, r.position(), 1e-9, "forward 1 s");
        r.step(1);
        r.step(-1);
        T.near(1000, r.position(), 1e-9, "back 1 s");
        r.step(-5);
        T.near(0, r.position(), 1e-9, "clamped at start");
        r.step(10);
        T.near(3000, r.position(), 1e-9, "clamped at end");
        r.toggle();
        T.ok(r.playing(), "toggle plays (restarts from the end)");
        T.near(0, r.position(), 1e-9, "restarted");
        r.toggle();
        T.ok(!r.playing(), "toggle pauses");
    }

    public static void tooltipLines() {
        CalDef d = CalTest.realDef();
        byte[] a = CalTest.image(d), b = CalTest.image(d);
        CalTable ref = sparkA(a);
        b[ref.addr[2][4]] += 1;
        CalTable cur = sparkA(b);
        int[][] hits = new int[17][9];
        hits[2][4] = 42;
        List<String> l = CellInfo.tooltip(cur, ref, hits, 2, 4);
        String all = String.join("|", l);
        T.eq("Main spark A (EGR off)", l.get(0), "table name");
        T.ok(l.get(1).contains("rpm") && l.get(1).contains("kPa"), "axes: " + l.get(1));
        T.ok(all.contains("Value  11.5 deg"), all);
        T.ok(all.contains("Raw  0x17 (23)"), all);
        T.ok(all.contains(String.format("Address  0x%06X", ref.addr[2][4])), all);
        T.ok(all.contains("Log samples  42"), all);
        T.ok(all.contains("Stock  11.0") && all.contains("(+0.5)"), all);
        T.ok(!String.join("|", CellInfo.tooltip(cur, null, null, 2, 4)).contains("Log samples"), "no log, no hits line");
        T.ok(CellInfo.tooltip(cur, ref, hits, 99, 0).isEmpty(), "out of range");
    }
}
