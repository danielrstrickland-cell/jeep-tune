package com.strickland.jeeptune.core;

/**
 * Every number the simulator assumes rather than reads from the calibration or a log. All of these are educated
 * estimates for a stock-cam 1998 5.9 Magnum in a 1997 ZJ on 31 inch tires; none was measured on this Jeep unless it
 * says "from logs". The screen lists them (lines()) so nothing estimated is shown as fact.
 */
public final class SimModel {
    private SimModel() { }

    // Factory rating of the 1998 5.9 Limited engine (published): the stock curve is scaled to pass through both.
    public static final double RATED_TQ = 345, RATED_TQ_RPM = 3200, RATED_HP = 245, RATED_HP_RPM = 4000;

    /** Manifold pressure used for the wide-throttle pull, kPa (sea-level baro in the logs is 99 to 100). */
    public static final double WOT_KPA = 100;
    /** Assumed stock wide-throttle air/fuel ratio. The fuel table shows no clear power-enrichment step, so this is a guess. */
    public static final double WOT_AFR = 12.8;
    public static final double STOICH = 14.7;
    /** Torque lost per degree squared away from best timing: 10 deg off costs about 5.5 percent. */
    public static final double SPARK_LOSS = 0.00055;
    /** Open loop (no oxygen-sensor correction) is assumed at or above this MAP, or this much throttle above closed. */
    public static final double OPEN_LOOP_KPA = 85, OPEN_LOOP_THROTTLE = 40;
    /** Knock gets more likely at and above this load, and with intake air at or above HOT_IAT_F. */
    public static final double LOAD_KPA = 60, HEAVY_KPA = 80, HOT_IAT_F = 140;
    /** Total fuel trim the computer is assumed able to hold before it sets a lean or rich code. Not found in factory text. */
    public static final double TRIM_LIMIT = 25, TRIM_CAUTION = 15;

    // Vehicle, for the 0-60 estimate.
    public static final double MASS_LB = 4300;            // ZJ V8 4x4 with lift, 31s and driver
    public static final double DRIVELINE_EFF = 0.80;      // automatic, full-time 4x4
    public static final double CDA_M2 = 1.15, CRR = 0.015;
    public static final double STALL_RPM = 2000, STALL_RATIO = 1.9;
    public static final double SHIFT_RPM = 4700, SHIFT_S = 0.35;
    /**
     * Engine rpm per mph in 1st, 2nd and 3rd. 4th with the converter locked measured 29.9 rpm per mph by GPS in the
     * Dec 2026 drive logs; the lower gears are that times the factory 44RE ratios 2.74 / 1.54 / 1.00 over 0.69. With
     * the Jeep's 3.73 axle the measured figure means the 31 inch tires roll at about 29 inches.
     */
    public static final double[] RPM_PER_MPH = {118.7, 66.7, 43.3};

    /** Estimated best-torque timing at wide throttle. */
    public static double mbt(double rpm) { return Math.max(26, Math.min(36, 22 + 3.2 * rpm / 1000)); }

    /** Share of best torque made at this timing (1 at best timing; falls either side). */
    public static double sparkEff(double spark, double rpm) {
        double d = mbt(rpm) - spark;
        return Math.max(0.6, 1 - SPARK_LOSS * d * d);
    }

    private static final double[] LAM = {0.70, 0.75, 0.80, 0.86, 0.90, 0.95, 1.00, 1.05, 1.10, 1.20};
    private static final double[] LAM_EFF = {0.95, 0.975, 0.99, 1.00, 0.995, 0.98, 0.96, 0.93, 0.89, 0.78};

    /** Share of best torque made at this lambda for the same air: best a little rich (about 12.6:1). */
    public static double lambdaEff(double lambda) {
        if (lambda <= LAM[0]) return LAM_EFF[0];
        for (int i = 0; i < LAM.length - 1; i++)
            if (lambda <= LAM[i + 1]) return LAM_EFF[i] + (LAM_EFF[i + 1] - LAM_EFF[i]) * (lambda - LAM[i]) / (LAM[i + 1] - LAM[i]);
        return LAM_EFF[LAM.length - 1];
    }

    /** What the simulator assumes, for the "Estimates" list on screen. */
    public static String[] lines() {
        return new String[]{
                "Stock curve shape comes from the stock fuel table at " + (int) WOT_KPA + " kPa (pulse width follows airflow), scaled to the factory rating: "
                        + (int) RATED_TQ + " lb-ft at " + (int) RATED_TQ_RPM + " and " + (int) RATED_HP + " hp at " + (int) RATED_HP_RPM + " rpm.",
                "Stock wide-throttle air/fuel is assumed " + WOT_AFR + ":1. Best power is assumed near 12.6:1.",
                "Best-torque timing is assumed 28 deg at 2000 rpm rising to 36 deg by 4400. Each degree away costs more: 10 deg off is about 5.5 percent.",
                "Knock is not modelled. A timing gain on the dyno only happens if the engine does not ping. There is no knock sensor.",
                "Open loop is assumed at " + (int) OPEN_LOOP_KPA + " kPa and up, or " + (int) OPEN_LOOP_THROTTLE + " percent throttle above closed. Below that the oxygen sensor is assumed to trim the change away.",
                "Fuel trim limit is assumed plus or minus " + (int) TRIM_LIMIT + " percent.",
                "0-60: " + (int) MASS_LB + " lb with driver, " + (int) (100 - DRIVELINE_EFF * 100) + " percent driveline loss, converter stall " + (int) STALL_RPM
                        + " rpm, shift at " + (int) SHIFT_RPM + ", full traction. Gearing: 4th measured from your logs by GPS (29.9 rpm per mph), lower gears from it with the factory 2.74 / 1.54 ratios and your 3.73 axle ("
                        + RPM_PER_MPH[0] + " in 1st, " + RPM_PER_MPH[1] + " in 2nd)."
        };
    }
}
