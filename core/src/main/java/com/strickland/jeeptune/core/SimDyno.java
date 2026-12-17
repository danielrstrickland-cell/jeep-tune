package com.strickland.jeeptune.core;

/**
 * An estimated wide-throttle pull for the stock and the edited calibration. Airflow is taken from the stock fuel
 * table (pulse width follows air), the stock curve is scaled to the factory rating, and the edited curve differs only
 * by what the edit changes: timing against estimated best timing, and mixture against estimated best mixture. Good
 * for comparing two files; not a real horsepower number. Every output is an estimate (see SimModel).
 */
public final class SimDyno {
    public String error;
    public double[] rpm = new double[0], tqStock, tqCur, hpStock, hpCur, sparkStock, sparkCur, afrCur;
    public double peakTqStock, peakTqCur, peakHpStock, peakHpCur, peakTqRpmStock, peakTqRpmCur, peakHpRpmStock, peakHpRpmCur;
    public double maxGainTq, maxGainRpm, maxLossTq, maxLossRpm;
    public double zeroSixtyStock = Double.NaN, zeroSixtyCur = Double.NaN;
    public boolean timingAdded, pastBestTiming, leaner;
    public double leanestAfr = SimModel.WOT_AFR;

    public boolean ok() { return error == null; }

    public static SimDyno run(CalImage base, CalImage cur) {
        SimDyno o = new SimDyno();
        CalDef.TableDef fd = cur.def.table("fuelA"), sd = cur.def.table("sparkA");
        if (fd == null || sd == null) { o.error = "The definition has no fuelA / sparkA table"; return o; }
        CalTable fB = base.table(fd), fC = cur.table(fd), sB = base.table(sd), sC = cur.table(sd);
        for (CalTable t : new CalTable[]{fB, fC, sB, sC}) if (!t.hasRealAxes()) { o.error = t.name() + " could not be read from this file"; return o; }
        double lo = Math.max(1200, fB.rowAxis[0]), hi = fB.rowAxis[fB.rows - 1];
        int n = (int) Math.floor((hi - lo) / 100) + 1;
        o.rpm = new double[n];
        o.tqStock = new double[n]; o.tqCur = new double[n]; o.hpStock = new double[n]; o.hpCur = new double[n];
        o.sparkStock = new double[n]; o.sparkCur = new double[n]; o.afrCur = new double[n];
        double lam0 = SimModel.WOT_AFR / SimModel.STOICH;
        // Indicated torque = k * air * efficiencies; brake = indicated - friction, friction = fr * (rpm/1000)^2.
        // k and fr are solved so the stock curve passes through the two factory rating points.
        double r1 = SimModel.RATED_TQ_RPM, r2 = SimModel.RATED_HP_RPM, t1 = SimModel.RATED_TQ, t2 = SimModel.RATED_HP * 5252 / r2;
        double a1 = ind(fB, sB, r1, 1), a2 = ind(fB, sB, r2, 1);
        double q1 = r1 * r1 / 1e6, q2 = r2 * r2 / 1e6;
        double det = a1 * q2 - a2 * q1;
        double k = (t1 * q2 - t2 * q1) / det, fr = (a2 * t1 - a1 * t2) / det;
        if (!(k > 0) || fr < 1 || fr > 9) {      // rating points do not fit this table: fall back to a typical friction
            fr = 4;
            k = (t1 + fr * q1) / a1;
        }
        for (int i = 0; i < n; i++) {
            double r = lo + i * 100, row = fB.rowPos(r), col = fB.colPos(SimModel.WOT_KPA);
            double fs = fB.interp(row, col), fc = fC.interp(row, col), ratio = fs > 0 ? fc / fs : 1;
            double fric = fr * r * r / 1e6;
            o.rpm[i] = r;
            o.sparkStock[i] = sB.interp(row, col);
            o.sparkCur[i] = sC.interp(row, col);
            o.afrCur[i] = SimModel.WOT_AFR / ratio;
            o.tqStock[i] = k * ind(fB, sB, r, 1) - fric;
            o.tqCur[i] = k * ind(fB, sC, r, SimModel.lambdaEff(lam0 / ratio) / SimModel.lambdaEff(lam0)) - fric;
            o.hpStock[i] = o.tqStock[i] * r / 5252;
            o.hpCur[i] = o.tqCur[i] * r / 5252;
            if (o.tqStock[i] > o.peakTqStock) { o.peakTqStock = o.tqStock[i]; o.peakTqRpmStock = r; }
            if (o.tqCur[i] > o.peakTqCur) { o.peakTqCur = o.tqCur[i]; o.peakTqRpmCur = r; }
            if (o.hpStock[i] > o.peakHpStock) { o.peakHpStock = o.hpStock[i]; o.peakHpRpmStock = r; }
            if (o.hpCur[i] > o.peakHpCur) { o.peakHpCur = o.hpCur[i]; o.peakHpRpmCur = r; }
            double d = o.tqCur[i] - o.tqStock[i];
            if (d > o.maxGainTq) { o.maxGainTq = d; o.maxGainRpm = r; }
            if (d < o.maxLossTq) { o.maxLossTq = d; o.maxLossRpm = r; }
            if (o.sparkCur[i] > o.sparkStock[i] + 0.05) {
                o.timingAdded = true;
                if (o.sparkCur[i] > SimModel.mbt(r) + 0.05) o.pastBestTiming = true;
            }
            if (o.afrCur[i] > SimModel.WOT_AFR + 0.05) { o.leaner = true; o.leanestAfr = Math.max(o.leanestAfr, o.afrCur[i]); }
        }
        o.zeroSixtyStock = zeroSixty(o.rpm, o.tqStock);
        o.zeroSixtyCur = zeroSixty(o.rpm, o.tqCur);
        return o;
    }

    /** Warnings that belong next to the dyno numbers, so a gain is never shown without its risk. */
    public java.util.List<SimReplay.Flag> notes() {
        java.util.List<SimReplay.Flag> out = new java.util.ArrayList<>();
        if (!ok()) return out;
        if (leaner) out.add(new SimReplay.Flag(leanestAfr >= 13.3 ? Risk.Level.DANGER : Risk.Level.CAUTION, "lean", String.format(java.util.Locale.US,
                "Lean at full throttle: air/fuel goes from about %.1f to %.1f. Open loop, so nothing corrects it.", SimModel.WOT_AFR, leanestAfr), true));
        if (timingAdded) out.add(new SimReplay.Flag(Risk.Level.CAUTION, "knock",
                "The dyno gain from added full-throttle timing only happens if the engine does not ping. Knock is not modelled and there is no knock sensor."
                        + (pastBestTiming ? " Some of it is past the estimated best timing, where more timing loses torque." : ""), true));
        return out;
    }

    /** Air (stock pulse width at wide throttle) times spark efficiency times a mixture factor. */
    private static double ind(CalTable fuelStock, CalTable spark, double rpm, double mix) {
        double row = fuelStock.rowPos(rpm), col = fuelStock.colPos(SimModel.WOT_KPA);
        return fuelStock.interp(row, col) * SimModel.sparkEff(spark.interp(row, col), rpm) * mix;
    }

    private static double at(double[] x, double[] y, double v) {
        if (v <= x[0]) return y[0];
        for (int i = 0; i < x.length - 1; i++) if (v <= x[i + 1]) return y[i] + (y[i + 1] - y[i]) * (v - x[i]) / (x[i + 1] - x[i]);
        return y[y.length - 1];
    }

    /** Seconds from rest to 60 mph on a flat road, full throttle, 1st then 2nd. NaN if it never gets there. */
    public static double zeroSixty(double[] rpmAxis, double[] tqLbFt) {
        double mass = SimModel.MASS_LB * 0.45359, v = 0, t = 0, dt = 0.005, shiftLeft = 0;
        int gear = 0;
        while (v < 60 * 0.44704) {
            if (t > 60) return Double.NaN;
            double mph = v / 0.44704, rpmOut = mph * SimModel.RPM_PER_MPH[gear];
            double force = 0;
            if (shiftLeft > 0) shiftLeft -= dt;
            else {
                if (rpmOut >= SimModel.SHIFT_RPM && gear < SimModel.RPM_PER_MPH.length - 1) { gear++; shiftLeft = SimModel.SHIFT_S; continue; }
                // Torque converter: the engine sits at stall until the road catches up; torque is multiplied while it slips.
                double rpmEng = Math.max(SimModel.STALL_RPM, rpmOut / 0.95), sr = rpmOut / rpmEng;
                double mult = sr >= 0.9 ? 1 : 1 + (SimModel.STALL_RATIO - 1) * (1 - sr / 0.9);
                double tqNm = at(rpmAxis, tqLbFt, rpmEng) * 1.35582 * mult;
                // Force at the tires from torque at the converter output: F = T * (rad/s per m/s).
                force = tqNm * SimModel.DRIVELINE_EFF * SimModel.RPM_PER_MPH[gear] * (2 * Math.PI / 60) / 0.44704;
            }
            double drag = 0.5 * 1.2 * SimModel.CDA_M2 * v * v + SimModel.CRR * mass * 9.81;
            v = Math.max(0, v + (force - drag) / mass * dt);
            t += dt;
        }
        return t;
    }
}
