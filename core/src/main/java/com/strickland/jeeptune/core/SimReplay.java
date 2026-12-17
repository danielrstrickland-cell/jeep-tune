package com.strickland.jeeptune.core;

import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

/**
 * Runs a real drive log through the stock and the edited calibration and reports what the edit would have done on
 * that drive: where the engine actually ran, how much fuel and timing change there, what the fuel trims would have to
 * do, and where the edit is lean or adds timing under load. Table values and log samples are real; anything marked
 * estimated rests on SimModel. Nothing here talks to the engine computer.
 */
public final class SimReplay {
    public static final class Cell {
        public double seconds, fuelPct, sparkDeg;       // time here; time-weighted change, edited minus stock
        public double clSeconds, trimLogged, trimPred;  // closed-loop time and total trim, logged and predicted (estimated)
        public double maxIatF = Double.NaN;
        public boolean changed;                         // this table cell differs between the two files
    }

    public static final class Flag {
        public final Risk.Level level;
        public final String kind, text;                 // kind: lean, knock, trim, cover, fit
        public final boolean estimated;
        Flag(Risk.Level level, String kind, String text, boolean estimated) {
            this.level = level;
            this.kind = kind;
            this.text = text;
            this.estimated = estimated;
        }
    }

    public String error;                                // null when the replay ran
    public CalTable fuelBase, fuelCur, sparkBase, sparkCur;
    public Cell[][] cells = new Cell[0][0];
    public final List<Flag> flags = new ArrayList<>();
    public double runSeconds, changedSeconds;           // engine running; of that, in a spot where fuel or spark differs
    public double leanLoadSeconds, knockSeconds, hotKnockSeconds;
    public double worstAfr = Double.NaN, maxSparkAdd, maxKnockIatF = Double.NaN;
    public int changedCells, changedVisited;
    public double fuelFitPct = Double.NaN, sparkFitDeg = Double.NaN;   // how well the stock tables explain the log
    public int fuelFitN, sparkFitN;
    public double trimLoggedAvg = Double.NaN, trimPredAvg = Double.NaN, trimPredWorst = Double.NaN, trimSeconds;

    public boolean ok() { return error == null; }

    public static SimReplay run(CalImage base, CalImage cur, SimLog log) {
        SimReplay o = new SimReplay();
        CalDef.TableDef fd = cur.def.table("fuelA"), sd = cur.def.table("sparkA");
        if (fd == null || sd == null) { o.error = "The definition has no fuelA / sparkA table"; return o; }
        o.fuelBase = base.table(fd);
        o.fuelCur = cur.table(fd);
        o.sparkBase = base.table(sd);
        o.sparkCur = cur.table(sd);
        for (CalTable t : new CalTable[]{o.fuelBase, o.fuelCur, o.sparkBase, o.sparkCur})
            if (!t.hasRealAxes()) { o.error = t.name() + " could not be read from this file"; return o; }
        CalTable f = o.fuelBase;
        if (o.sparkBase.rows != f.rows || o.sparkBase.cols != f.cols) { o.error = "Fuel and spark tables have different shapes"; return o; }
        o.cells = new Cell[f.rows][f.cols];
        for (int r = 0; r < f.rows; r++) for (int c = 0; c < f.cols; c++) {
            Cell x = o.cells[r][c] = new Cell();
            x.changed = o.fuelCur.raw[r][c] != f.raw[r][c] || o.sparkCur.raw[r][c] != o.sparkBase.raw[r][c];
            if (x.changed) o.changedCells++;
        }
        double closedThrottle = Double.MAX_VALUE;
        for (int i = 0; i < log.count(); i++) {
            double th = log.get(SimLog.THROTTLE, i);
            if (!Double.isNaN(th)) closedThrottle = Math.min(closedThrottle, th);
        }
        List<Double> fuelErr = new ArrayList<>();
        double sparkErr = 0, trimL = 0, trimP = 0;
        for (int i = 0; i < log.count(); i++) {
            double rpm = log.get(SimLog.RPM, i), map = log.get(SimLog.MAP, i), dt = log.dt(i);
            if (rpm < 450 || dt <= 0) continue;
            double inj = log.get(SimLog.INJ, i);
            boolean fuelCut = !Double.isNaN(inj) && inj < 0.3;
            double row = f.rowPos(rpm), col = f.colPos(map);
            double fS = f.interp(row, col), fE = o.fuelCur.interp(row, col);
            double sS = o.sparkBase.interp(row, col), sE = o.sparkCur.interp(row, col);
            double ratio = fS > 0 ? fE / fS : 1, dSpark = sE - sS;
            double iat = log.get(SimLog.IAT, i), th = log.get(SimLog.THROTTLE, i);
            double stft = log.get(SimLog.STFT, i), ltft = log.get(SimLog.LTFT, i);
            boolean trims = !Double.isNaN(stft) && !Double.isNaN(ltft);
            boolean open = map >= SimModel.OPEN_LOOP_KPA || (!Double.isNaN(th) && th - closedThrottle >= SimModel.OPEN_LOOP_THROTTLE);
            o.runSeconds += dt;
            if (Math.abs(ratio - 1) > 0.002 || Math.abs(dSpark) > 0.05) o.changedSeconds += dt;
            Cell x = o.cells[CalTable.nearest(f.rowAxis, rpm)][CalTable.nearest(f.colAxis, map)];
            x.seconds += dt;
            x.fuelPct += (ratio - 1) * 100 * dt;
            x.sparkDeg += dSpark * dt;
            if (!Double.isNaN(iat)) x.maxIatF = Double.isNaN(x.maxIatF) ? iat : Math.max(x.maxIatF, iat);
            if (!fuelCut && trims && !open) {
                double total = stft + ltft, pred = ((1 + total / 100) / ratio - 1) * 100;
                x.clSeconds += dt;
                x.trimLogged += total * dt;
                x.trimPred += pred * dt;
                if (Math.abs(ratio - 1) > 0.002) {
                    o.trimSeconds += dt;
                    trimL += total * dt;
                    trimP += pred * dt;
                }
            }
            // Check of the stock table against the log: logged pulse width over the table value, no corrections applied.
            if (!fuelCut && !Double.isNaN(inj) && fS > 0 && map >= 35) fuelErr.add(Math.abs(inj / fS - 1) * 100);
            if (!fuelCut && open && ratio < 0.99) {
                o.leanLoadSeconds += dt;
                double afr = SimModel.WOT_AFR / ratio;
                o.worstAfr = Double.isNaN(o.worstAfr) ? afr : Math.max(o.worstAfr, afr);
            }
            if (dSpark > 0.05 && map >= SimModel.LOAD_KPA) {
                o.knockSeconds += dt;
                o.maxSparkAdd = Math.max(o.maxSparkAdd, dSpark);
                if (!Double.isNaN(iat)) {
                    o.maxKnockIatF = Double.isNaN(o.maxKnockIatF) ? iat : Math.max(o.maxKnockIatF, iat);
                    if (iat >= SimModel.HOT_IAT_F || map >= SimModel.HEAVY_KPA) o.hotKnockSeconds += dt;
                } else if (map >= SimModel.HEAVY_KPA) o.hotKnockSeconds += dt;
            }
            if (log.sparkFresh[i] && rpm > 900 && !Double.isNaN(th) && th - closedThrottle > 1.5 && !fuelCut) {
                sparkErr += Math.abs(log.get(SimLog.SPARK, i) - sS);
                o.sparkFitN++;
            }
        }
        for (Cell[] rowCells : o.cells) for (Cell x : rowCells) {
            if (x.seconds > 0) { x.fuelPct /= x.seconds; x.sparkDeg /= x.seconds; }
            if (x.clSeconds > 0) {
                x.trimLogged /= x.clSeconds;
                x.trimPred /= x.clSeconds;
                if (x.changed && x.clSeconds >= 5 && (Double.isNaN(o.trimPredWorst) || Math.abs(x.trimPred) > Math.abs(o.trimPredWorst))) o.trimPredWorst = x.trimPred;
            }
            if (x.changed && x.seconds > 0) o.changedVisited++;
        }
        if (o.trimSeconds > 0) { o.trimLoggedAvg = trimL / o.trimSeconds; o.trimPredAvg = trimP / o.trimSeconds; }
        if (!fuelErr.isEmpty()) {
            java.util.Collections.sort(fuelErr);
            o.fuelFitPct = fuelErr.get(fuelErr.size() / 2);
            o.fuelFitN = fuelErr.size();
        }
        if (o.sparkFitN > 0) o.sparkFitDeg = sparkErr / o.sparkFitN;
        o.buildFlags();
        return o;
    }

    private void buildFlags() {
        if (runSeconds <= 0) { flags.add(new Flag(Risk.Level.CAUTION, "cover", "This log has no samples with the engine running.", false)); return; }
        if (leanLoadSeconds > 0) {
            boolean bad = worstAfr >= 13.3;
            flags.add(new Flag(bad ? Risk.Level.DANGER : Risk.Level.CAUTION, "lean", String.format(Locale.US,
                    "Lean under load: %s of this drive ran in open loop where the edit cuts fuel. Air/fuel goes from about %.1f to as lean as %.1f. Nothing corrects it there.",
                    dur(leanLoadSeconds), SimModel.WOT_AFR, worstAfr), true));
        }
        if (knockSeconds > 0) {
            boolean bad = hotKnockSeconds > 0;
            String iat = Double.isNaN(maxKnockIatF) ? "" : String.format(Locale.US, " Intake air reached %.0f F there.", maxKnockIatF);
            flags.add(new Flag(bad ? Risk.Level.DANGER : Risk.Level.CAUTION, "knock", String.format(Locale.US,
                    "Knock-prone: %s of this drive ran at %d kPa or more with up to %.1f deg more timing%s.%s No knock sensor, so listen for ping.",
                    dur(knockSeconds), (int) SimModel.LOAD_KPA, maxSparkAdd,
                    bad ? String.format(Locale.US, ", %s of it hot or at %d kPa and up", dur(hotKnockSeconds), (int) SimModel.HEAVY_KPA) : "", iat), false));
        }
        if (trimSeconds > 0) {
            double w = Double.isNaN(trimPredWorst) ? trimPredAvg : trimPredWorst;
            Risk.Level lv = Math.abs(w) >= SimModel.TRIM_LIMIT ? Risk.Level.DANGER : Math.abs(w) >= SimModel.TRIM_CAUTION ? Risk.Level.CAUTION : Risk.Level.NOTE;
            String tail = lv == Risk.Level.NOTE
                    ? (Math.abs(trimPredAvg) < Math.abs(trimLoggedAvg) ? " The edit moves the trims toward zero." : " The trims move further from zero.")
                    : String.format(Locale.US, " Worst cell would need %+.0f%%, %s the assumed %d%% limit.", w, lv == Risk.Level.DANGER ? "past" : "close to", (int) SimModel.TRIM_LIMIT);
            flags.add(new Flag(lv, "trim", String.format(Locale.US,
                    "Closed loop, %s in fuel-edited cells: logged trim averaged %+.1f%%, predicted %+.1f%% with this file.%s",
                    dur(trimSeconds), trimLoggedAvg, trimPredAvg, tail), true));
        }
        if (changedCells > 0 && changedVisited < changedCells)
            flags.add(new Flag(Risk.Level.NOTE, "cover", (changedCells - changedVisited) + " of " + changedCells
                    + " edited cells were never reached in this drive, so the replay says nothing about them. The table flags still apply.", false));
        if (changedCells == 0)
            flags.add(new Flag(Risk.Level.NOTE, "cover", "Fuel A and Spark A are the same in both files, so this drive would run the same.", false));
    }

    /** One line for a tapped cell: where it is, time spent, what changes, and the trims (logged, and predicted which is estimated). */
    public String cellLine(int r, int c) {
        if (!ok() || r < 0 || c < 0 || r >= cells.length || c >= cells[r].length) return "";
        Cell x = cells[r][c];
        StringBuilder sb = new StringBuilder(String.format(Locale.US, "%.0f rpm x %.0f kPa", fuelBase.rowAxis[r], fuelBase.colAxis[c]));
        if (x.seconds <= 0) return sb.append(x.changed ? "  ·  edited, not reached in this drive" : "  ·  not reached in this drive").toString();
        sb.append("  ·  ").append(dur(x.seconds));
        sb.append(String.format(Locale.US, "  ·  fuel %+.1f%%  ·  timing %+.1f deg", x.fuelPct, x.sparkDeg));
        if (x.clSeconds > 0) sb.append(String.format(Locale.US, "  ·  trim logged %+.1f%%, predicted %+.1f%% (est.)", x.trimLogged, x.trimPred));
        if (!Double.isNaN(x.maxIatF)) sb.append(String.format(Locale.US, "  ·  intake air up to %.0f F", x.maxIatF));
        return sb.toString();
    }

    public static String dur(double s) {
        if (s < 60) return String.format(Locale.US, "%.0f s", s);
        return String.format(Locale.US, "%d min %02d s", (int) (s / 60), (int) Math.round(s % 60) % 60);
    }
}
