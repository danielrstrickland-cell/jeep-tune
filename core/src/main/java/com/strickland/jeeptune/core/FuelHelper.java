package com.strickland.jeeptune.core;

import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.Locale;

/**
 * Part-throttle fuel helper. Reads a real Jeep Dash drive log and, for each Fuel A cell the engine actually
 * sat in while in closed loop, works out how far the computer's own fuel trims (short plus long term, in percent,
 * positive = adding fuel) had to correct it. A cell whose trims average +4 % is 4 % too lean, so the suggestion adds 4 %.
 * Nothing here is estimated: every number comes from the log or the calibration. It only proposes; the caller applies
 * the cells the person approves to the editor's working copy, and nothing is ever sent to the engine computer.
 *
 * Left out of the maths on purpose: open loop (high MAP or wide throttle), fuel cut, cold engine before closed loop,
 * trims that sit frozen at one value, sudden throttle or MAP moves, and rows where the trim was only carried forward.
 * A narrowband sensor only says rich or lean around 14.7, so this cleans up closed-loop cells and says nothing about
 * wide-open throttle. A wideband input (log column wb_afr) is reserved but not used yet.
 */
public final class FuelHelper {
    private FuelHelper() { }

    /** A suggestion never moves a cell by more than this many percent in one pass. */
    public static final double MAX_STEP_PCT = 5;
    /** Trims this close to zero are noise, not a table error. */
    public static final double DEADBAND_PCT = 1.5;
    /** Seconds in a cell (spread over its four corners) for a low / medium / high confidence suggestion. */
    public static final double LOW_S = 4, MED_S = 10, HIGH_S = 25;
    /** Engine temperature below which the computer is still in open loop after a start, deg F. */
    public static final double CLOSED_LOOP_F = 160;
    /** A short-term trim that does not change for this long is frozen (open loop), not working. */
    public static final double FROZEN_S = 8;
    /** Speeds of change above which a sample is a transient, not steady state. */
    public static final double MAX_MAP_RATE = 15, MAX_RPM_RATE = 400, MAX_THR_RATE = 15;
    /** Idle zone for the mechanical-fault check, and the trims that make it suspicious. */
    public static final double IDLE_MAX_RPM = 1000, IDLE_MIN_RPM = 500, IDLE_MAX_KPA = 60, MECH_TRIM_PCT = 8;
    /** Idle MAP above this is higher than a healthy stock V8 usually shows at sea level (typical 30-40 kPa). */
    public static final double HIGH_IDLE_KPA = 45;

    public enum Confidence { LOW, MEDIUM, HIGH }

    /** One cell's evidence and suggestion. */
    public static final class Cell {
        public final int row, col;
        public final double rpm, kpa;
        public double seconds;               // weight of samples that landed here (corner-shared), in seconds
        public int hits;                     // samples that touched this cell
        public double errPct, stftPct, ltftPct;   // time-weighted mean total, short-term and long-term trim
        public double suggestPct;            // change to Fuel A and B (after the per-pass cap); 0 when none
        public boolean capped, lean, idle, mech, selected;
        public Confidence conf = Confidence.LOW;
        public Risk.Level level = Risk.Level.NOTE;
        public String note = "";
        Cell(int row, int col, double rpm, double kpa) { this.row = row; this.col = col; this.rpm = rpm; this.kpa = kpa; }
        public boolean hasSuggestion() { return suggestPct != 0; }
    }

    public static final class Warning {
        public final Risk.Level level;
        public final String text;
        Warning(Risk.Level level, String text) { this.level = level; this.text = text; }
    }

    public static final class Result {
        public String error;                                   // null when the analysis ran
        public final List<Cell> cells = new ArrayList<>();     // cells with a suggestion, biggest change first
        public final List<Warning> warnings = new ArrayList<>();
        public CalTable fuelA, fuelB;
        public double[][] seconds, errPct;                     // whole grid, for a map view
        public double totalSeconds, usedSeconds;
        public double openLoopS, coldS, cutS, frozenS, transientS, noTrimS, belowRunS;
        public double idleSeconds, idleTrimPct = Double.NaN, idleMapKpa = Double.NaN;
        public int wbSamples;
        public boolean ok() { return error == null; }
    }

    /**
     * Analyses a drive log against the working calibration. The grid comes from the fuel table's own rpm and MAP
     * axes. Sample weight is spread over the four surrounding cells the same way the computer interpolates the table.
     */
    public static Result analyze(CalImage cur, SimLog log) {
        Result o = new Result();
        CalDef.TableDef fd = cur.def.table("fuelA"), bd = cur.def.table("fuelB");
        if (fd == null) { o.error = "The definition has no fuelA table"; return o; }
        CalTable fa = cur.table(fd);
        if (!fa.hasRealAxes()) { o.error = "Fuel A could not be read from this file"; return o; }
        o.fuelA = fa;
        o.fuelB = bd == null ? null : cur.table(bd);
        if (!log.has[SimLog.STFT] || !log.has[SimLog.LTFT]) { o.error = "This log has no stft / ltft columns, so there is nothing to learn from"; return o; }
        int n = log.count();
        int rows = fa.rows, cols = fa.cols;
        double[][] w = new double[rows][cols], sT = new double[rows][cols], sS = new double[rows][cols], sL = new double[rows][cols];
        int[][] hit = new int[rows][cols];
        o.seconds = w;

        boolean[] frozen = frozenRows(log);
        double closedThrottle = Double.MAX_VALUE;
        for (int i = 0; i < n; i++) {
            double th = log.get(SimLog.THROTTLE, i);
            if (!Double.isNaN(th)) closedThrottle = Math.min(closedThrottle, th);
            if (!Double.isNaN(log.get(SimLog.WB_AFR, i))) o.wbSamples++;
        }
        double idleW = 0, idleTrim = 0, idleMap = 0;
        for (int i = 0; i < n; i++) {
            double dt = log.dt(i);
            if (dt <= 0) continue;
            double rpm = log.get(SimLog.RPM, i), map = log.get(SimLog.MAP, i);
            o.totalSeconds += dt;
            if (rpm < 450) { o.belowRunS += dt; continue; }
            double stft = log.get(SimLog.STFT, i), ltft = log.get(SimLog.LTFT, i);
            double inj = log.get(SimLog.INJ, i), th = log.get(SimLog.THROTTLE, i), cool = log.get(SimLog.COOLANT, i);
            if (!Double.isNaN(inj) && inj < 0.3) { o.cutS += dt; continue; }
            if (!Double.isNaN(cool) && cool < CLOSED_LOOP_F) { o.coldS += dt; continue; }
            if (map >= SimModel.OPEN_LOOP_KPA || (!Double.isNaN(th) && th - closedThrottle >= SimModel.OPEN_LOOP_THROTTLE)) { o.openLoopS += dt; continue; }
            if (Double.isNaN(stft) || Double.isNaN(ltft) || !log.trimFresh[i]) { o.noTrimS += dt; continue; }
            if (frozen[i]) { o.frozenS += dt; continue; }
            if (isTransient(log, i)) { o.transientS += dt; continue; }
            double total = stft + ltft;
            o.usedSeconds += dt;
            if (rpm >= IDLE_MIN_RPM && rpm <= IDLE_MAX_RPM && map <= IDLE_MAX_KPA) {
                idleW += dt;
                idleTrim += total * dt;
                idleMap += map * dt;
            }
            double rp = fa.rowPos(rpm), cp = fa.colPos(map);
            int r0 = (int) Math.floor(rp), c0 = (int) Math.floor(cp);
            int r1 = Math.min(rows - 1, r0 + 1), c1 = Math.min(cols - 1, c0 + 1);
            double fr = rp - r0, fc = cp - c0;
            int[][] rc = {{r0, c0}, {r0, c1}, {r1, c0}, {r1, c1}};
            double[] wt = {(1 - fr) * (1 - fc), (1 - fr) * fc, fr * (1 - fc), fr * fc};
            for (int k = 0; k < 4; k++) {
                if (wt[k] <= 0) continue;
                // two corners can be the same cell at the table's edge: their weights simply add
                double x = wt[k] * dt;
                w[rc[k][0]][rc[k][1]] += x;
                sT[rc[k][0]][rc[k][1]] += total * x;
                sS[rc[k][0]][rc[k][1]] += stft * x;
                sL[rc[k][0]][rc[k][1]] += ltft * x;
                if (wt[k] >= 0.25) hit[rc[k][0]][rc[k][1]]++;
            }
        }
        o.errPct = new double[rows][cols];
        if (idleW > 0) { o.idleSeconds = idleW; o.idleTrimPct = idleTrim / idleW; o.idleMapKpa = idleMap / idleW; }
        boolean mech = idleW >= 20 && Math.abs(o.idleTrimPct) >= MECH_TRIM_PCT;
        for (int r = 0; r < rows; r++) for (int c = 0; c < cols; c++) {
            if (w[r][c] <= 0) continue;
            double e = sT[r][c] / w[r][c];
            o.errPct[r][c] = e;
            Cell x = new Cell(r, c, fa.rowAxis[r], fa.colAxis[c]);
            x.seconds = w[r][c];
            x.hits = hit[r][c];
            x.errPct = e;
            x.stftPct = sS[r][c] / w[r][c];
            x.ltftPct = sL[r][c] / w[r][c];
            x.idle = x.rpm <= IDLE_MAX_RPM && x.kpa <= IDLE_MAX_KPA;
            x.conf = x.seconds >= HIGH_S ? Confidence.HIGH : x.seconds >= MED_S ? Confidence.MEDIUM : Confidence.LOW;
            if (x.seconds < LOW_S || Math.abs(e) < DEADBAND_PCT) continue;
            double s = Math.max(-MAX_STEP_PCT, Math.min(MAX_STEP_PCT, e));
            x.capped = Math.abs(e) > MAX_STEP_PCT;
            x.suggestPct = Math.round(s * 10) / 10.0;
            if (x.suggestPct == 0) continue;
            x.lean = x.suggestPct < 0;
            x.mech = mech && x.idle;
            describe(x, o.idleMapKpa);
            x.selected = x.conf != Confidence.LOW && !x.mech && x.level != Risk.Level.DANGER;
            o.cells.add(x);
        }
        if (log.oldTrims) o.warnings.add(new Warning(Risk.Level.NOTE, "This log is from an older Jeep Dash that showed fuel trims about 25% too small. They were put right here; the file is unchanged. Suggestions made from it before this version were too small too."));
        Collections.sort(o.cells, (a, b) -> Double.compare(Math.abs(b.suggestPct) * b.seconds, Math.abs(a.suggestPct) * a.seconds));
        warnings(o, mech);
        return o;
    }

    /** Lean and knock flags per cell, in plain words. Removing fuel always gets a flag; the level goes up with load. */
    private static void describe(Cell x, double idleMap) {
        StringBuilder sb = new StringBuilder();
        sb.append(String.format(Locale.US, "Trims averaged %+.1f%% (short %+.1f, long %+.1f) over %s, %d samples. ",
                x.errPct, x.stftPct, x.ltftPct, dur(x.seconds), x.hits));
        if (x.lean) {
            x.level = x.kpa >= 60 ? Risk.Level.CAUTION : Risk.Level.NOTE;
            sb.append("Leans this cell by ").append(String.format(Locale.US, "%.1f%%", -x.suggestPct)).append(".");
            if (x.kpa >= 60) sb.append(" At this load a lean cell is knock-prone and the O2 sensors stop correcting close to open loop, so check for ping after.");
            else sb.append(" It only moves the fuel the computer was already pulling out.");
        } else {
            sb.append("Adds ").append(String.format(Locale.US, "%.1f%%", x.suggestPct)).append(" fuel; richer is the safe direction.");
        }
        if (x.capped) sb.append(String.format(Locale.US, " Wanted %+.1f%%, held to %+.0f%% for this pass; run it again after a drive.", x.errPct, x.suggestPct));
        if (x.mech) {
            sb.append(" Idle trims this far off usually mean something mechanical, so this one starts unticked.");
            x.level = x.lean ? Risk.Level.CAUTION : x.level;
        }
        x.note = sb.toString();
    }

    private static void warnings(Result o, boolean mech) {
        if (o.usedSeconds < 30) {
            o.warnings.add(new Warning(Risk.Level.CAUTION, "Only " + dur(o.usedSeconds) + " of this log was usable closed-loop driving. Suggestions from this little are weak; drive 20 minutes or more with some steady cruising."));
        }
        if (mech) {
            boolean rich = o.idleTrimPct < 0;
            o.warnings.add(new Warning(Risk.Level.DANGER, String.format(Locale.US,
                    "Idle trims average %+.1f%% (%s). A table error rarely looks like this at idle. Suspect %s before touching the idle cells. They are unticked.",
                    o.idleTrimPct, dur(o.idleSeconds),
                    rich ? "something mechanical: a leaking injector, purge vapour, fuel pressure, low idle vacuum, or the cylinder 8 header leak upsetting the front O2 sensor"
                            : "a vacuum leak, weak fuel pressure or a clogged injector")));
        }
        if (!Double.isNaN(o.idleMapKpa) && o.idleMapKpa >= HIGH_IDLE_KPA && o.idleSeconds >= 20) {
            o.warnings.add(new Warning(Risk.Level.CAUTION, String.format(Locale.US,
                    "Idle MAP averaged %.0f kPa. A healthy stock V8 at sea level is usually 30 to 40, so low vacuum (timing chain, valves, leak) can be the real cause of rich idle trims. Tuning over it would hide it.",
                    o.idleMapKpa)));
        }
        if (o.wbSamples > 0)
            o.warnings.add(new Warning(Risk.Level.NOTE, o.wbSamples + " samples in this log have a wb_afr column. The wideband input is not built yet, so only the trims were used."));
        o.warnings.add(new Warning(Risk.Level.NOTE, String.format(Locale.US,
                "Used %s of %s running. Left out: open loop %s, cold %s, fuel cut %s, frozen trims %s, throttle or MAP moving %s, trim not freshly read %s.",
                dur(o.usedSeconds), dur(o.totalSeconds - o.belowRunS), dur(o.openLoopS), dur(o.coldS), dur(o.cutS), dur(o.frozenS), dur(o.transientS), dur(o.noTrimS))
));
        o.warnings.add(new Warning(Risk.Level.NOTE,
                "Narrowband sensors only say rich or lean around 14.7:1, so this cleans up idle and cruise only. Wide-open throttle runs open loop with no trims; it needs a wideband and its own pass."));
    }

    /** Rows whose short-term trim sat at exactly one value for FROZEN_S or longer (the computer holds it in open loop). */
    static boolean[] frozenRows(SimLog log) {
        int n = log.count();
        boolean[] f = new boolean[n];
        int start = -1;
        double val = Double.NaN, startT = 0, lastT = 0;
        int lastIdx = -1;
        for (int i = 0; i <= n; i++) {
            boolean fresh = i < n && log.trimFresh[i] && !Double.isNaN(log.get(SimLog.STFT, i));
            if (i < n && !fresh) continue;
            double v = i < n ? log.get(SimLog.STFT, i) : Double.NaN;
            if (i < n && start >= 0 && v == val) { lastT = log.t[i]; lastIdx = i; continue; }
            if (start >= 0 && lastT - startT >= FROZEN_S * 1000) {
                // freeze everything from the first of the run to the end of the span it holds
                for (int k = start; k <= lastIdx; k++) f[k] = true;
                int k = lastIdx + 1;
                while (k < n && !log.trimFresh[k]) { f[k] = true; k++; }
            }
            if (i < n) { start = i; lastIdx = i; val = v; startT = lastT = log.t[i]; }
        }
        return f;
    }

    /** True when throttle, MAP or rpm are moving fast around this sample, so the trims are chasing a change. */
    static boolean isTransient(SimLog log, int i) {
        int a = Math.max(0, i - 1), b = Math.min(log.count() - 1, i + 1);
        return moving(log, a, i) || moving(log, i, b);
    }

    private static boolean moving(SimLog log, int a, int b) {
        double span = (log.t[b] - log.t[a]) / 1000.0;
        if (span <= 0 || span > 3) return false;
        if (Math.abs(log.get(SimLog.MAP, b) - log.get(SimLog.MAP, a)) / span > MAX_MAP_RATE) return true;
        if (Math.abs(log.get(SimLog.RPM, b) - log.get(SimLog.RPM, a)) / span > MAX_RPM_RATE) return true;
        double t0 = log.get(SimLog.THROTTLE, a), t1 = log.get(SimLog.THROTTLE, b);
        return !Double.isNaN(t0) && !Double.isNaN(t1) && Math.abs(t1 - t0) / span > MAX_THR_RATE;
    }

    /**
     * Applies the chosen suggestions to Fuel A only: the code reads Fuel B only while EGR is on, and EGR
     * never turns on in this calibration. One undo step per table and percent.
     * Returns the number of cells changed in Fuel A.
     */
    public static int apply(CalEdit e, List<Cell> chosen) {
        CalDef.TableDef fa = e.def.table("fuelA");
        int changed = 0;
        // group cells by the percent so each group is one undo step
        List<Double> pcts = new ArrayList<>();
        for (Cell c : chosen) if (c.hasSuggestion() && !pcts.contains(c.suggestPct)) pcts.add(c.suggestPct);
        Collections.sort(pcts);
        for (double p : pcts) {
            List<int[]> cells = new ArrayList<>();
            for (Cell c : chosen) if (c.suggestPct == p) cells.add(new int[]{c.row, c.col});
            if (fa != null) changed += e.edit(fa, cells, CalEdit.Op.PERCENT, p);
        }
        return changed;
    }

    public static String dur(double s) {
        if (s < 60) return String.format(Locale.US, "%.0f s", s);
        return String.format(Locale.US, "%d min %02d s", (int) (s / 60), (int) Math.round(s % 60) % 60);
    }
}
