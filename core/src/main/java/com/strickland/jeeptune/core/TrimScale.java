package com.strickland.jeeptune.core;

/**
 * The scale of the fuel trims Jeep Dash logs and sends. The 5.9's program multiplies fuel by 1 + count/384, so a count is
 * 100/384 = 0.26 %. Jeep Dash up to dash-403 wrote 0.196 % a count, about 25 % too small. An old reading is a whole number of 0.196
 * steps, which no right one is (checked for every count in TrimScaleTest), so the number itself says whether it needs putting
 * right, and doing it twice changes nothing. Ram computer readings were always right and stay as they are. Same rule as
 * TrimScale in jeep-dash; keep the two alike.
 */
public final class TrimScale {
    private TrimScale() { }

    public static final double PCT = 100 / 384.0, OLD_PCT = 0.196;
    /** The closest a right reading comes to an old step is 0.0007 (other than zero, the same in both). */
    private static final double NEAR = 0.0002;

    /** True for a reading on the old scale. */
    public static boolean old(double x) {
        long n = Math.round(x / OLD_PCT);
        return n != 0 && Math.abs(n) <= 128 && Math.abs(x - n * OLD_PCT) < NEAR;
    }

    /** The reading on the right scale (NaN stays NaN). */
    public static double reading(double x) { return old(x) ? Math.round(x / OLD_PCT) * PCT : x; }
}
