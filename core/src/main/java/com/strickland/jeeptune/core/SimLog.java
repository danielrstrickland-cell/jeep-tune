package com.strickland.jeeptune.core;

import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

/**
 * A Jeep Dash drive log read for the simulator: every channel the replay needs, not only rpm and MAP. Newer logs
 * poll slow channels less often and leave the cell blank in between, so blanks carry the last value forward for up
 * to HOLD_MS. A row is kept only when it has its own rpm and MAP. Temperatures are in deg F as logged.
 */
public final class SimLog {
    public static final double HOLD_MS = 10000;
    public static final String[] COLS = {"rpm", "map_kpa", "spark", "inj_ms", "stft", "ltft", "iat", "coolant", "throttle", "speed", "baro", "wb_afr"};
    public static final int RPM = 0, MAP = 1, SPARK = 2, INJ = 3, STFT = 4, LTFT = 5, IAT = 6, COOLANT = 7, THROTTLE = 8, SPEED = 9, BARO = 10, WB_AFR = 11;

    public double[] t = new double[0];              // ms
    public final double[][] v = new double[COLS.length][0];
    public boolean[] sparkFresh = new boolean[0];   // spark was read on this row, not carried forward
    public boolean[] trimFresh = new boolean[0];    // short-term trim was read on this row, not carried forward
    public final boolean[] has = new boolean[COLS.length];
    public boolean oldTrims;                        // the log had fuel trims on Jeep Dash's old scale; v has them put right (see TrimScale)

    public int count() { return t.length; }
    public double get(int col, int i) { return v[col][i]; }

    /** Seconds this sample stands for: the gap to the next one, capped at 2 s so pauses in the log do not count. */
    public double dt(int i) {
        if (count() < 2) return 0;
        double d = i + 1 < count() ? t[i + 1] - t[i] : t[i] - t[i - 1];
        return Math.max(0, Math.min(2000, d)) / 1000.0;
    }

    public static SimLog parse(String text) {
        String[] lines = text.split("\r?\n");
        int li = 0;
        while (li < lines.length && (lines[li].trim().isEmpty() || lines[li].trim().startsWith("#"))) li++;
        if (li >= lines.length) throw new IllegalArgumentException("No header row in this log");
        String[] head = lines[li++].split(",", -1);
        int ti = -1;
        int[] idx = new int[COLS.length];
        java.util.Arrays.fill(idx, -1);
        for (int i = 0; i < head.length; i++) {
            String h = head[i].trim().toLowerCase(Locale.ROOT);
            if (h.equals("time_ms")) ti = i;
            for (int c = 0; c < COLS.length; c++) if (idx[c] < 0 && h.equals(COLS[c])) idx[c] = i;
            if (idx[MAP] < 0 && h.equals("map")) idx[MAP] = i;
        }
        if (idx[RPM] < 0) throw new IllegalArgumentException("This log has no rpm column");
        if (idx[MAP] < 0) throw new IllegalArgumentException("This log has no map_kpa column");
        SimLog out = new SimLog();
        for (int c = 0; c < COLS.length; c++) out.has[c] = idx[c] >= 0;
        double[] last = new double[COLS.length], lastT = new double[COLS.length];
        java.util.Arrays.fill(last, Double.NaN);
        List<double[]> rows = new ArrayList<>();
        List<Boolean> fresh = new ArrayList<>(), tfresh = new ArrayList<>();
        for (; li < lines.length; li++) {
            String l = lines[li];
            if (l.isEmpty() || l.charAt(0) == '#') continue;
            String[] f = l.split(",", -1);
            double tm = ti >= 0 ? cell(f, ti) : rows.size() * 1000.0;
            if (Double.isNaN(tm)) continue;
            double[] row = new double[COLS.length + 1];
            row[COLS.length] = tm;
            boolean sf = false, tf = false, own = true;
            for (int c = 0; c < COLS.length; c++) {
                double x = idx[c] >= 0 ? cell(f, idx[c]) : Double.NaN;
                if ((c == STFT || c == LTFT) && TrimScale.old(x)) { x = TrimScale.reading(x); out.oldTrims = true; }
                if (!Double.isNaN(x)) {
                    last[c] = x;
                    lastT[c] = tm;
                    if (c == SPARK) sf = true;
                    if (c == STFT) tf = true;
                } else if (c == RPM || c == MAP) own = false;
                row[c] = !Double.isNaN(last[c]) && tm - lastT[c] <= HOLD_MS ? last[c] : Double.NaN;
            }
            if (!own) continue;
            rows.add(row);
            fresh.add(sf);
            tfresh.add(tf);
        }
        int n = rows.size();
        out.t = new double[n];
        out.sparkFresh = new boolean[n];
        out.trimFresh = new boolean[n];
        for (int c = 0; c < COLS.length; c++) out.v[c] = new double[n];
        for (int i = 0; i < n; i++) {
            double[] r = rows.get(i);
            out.t[i] = r[COLS.length];
            out.sparkFresh[i] = fresh.get(i);
            out.trimFresh[i] = tfresh.get(i);
            for (int c = 0; c < COLS.length; c++) out.v[c][i] = r[c];
        }
        return out;
    }

    private static double cell(String[] f, int i) {
        if (i >= f.length) return Double.NaN;
        String s = f[i].trim();
        if (s.isEmpty()) return Double.NaN;
        try {
            double d = Double.parseDouble(s);
            return Double.isInfinite(d) ? Double.NaN : d;
        } catch (NumberFormatException e) {
            return Double.NaN;
        }
    }
}
