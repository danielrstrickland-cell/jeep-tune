package com.strickland.jeeptune.core;

/**
 * The colour ramp. On its own it is pale blue #E6F1FB (low) to amber #BA7517 (high); the app swaps in the colours of
 * its theme with {@link #set}.
 */
public final class Ramp {
    private Ramp() { }

    public static final int LOW = 0xE6F1FB, HIGH = 0xBA7517, WARM = 0xE8590C, COOL = 0x2F8FE0;

    /** Opaque ARGB for t in 0..1 (clamped; NaN gives the low colour). */
    public static int argb(double t) {
        if (Double.isNaN(t)) t = 0;
        t = Math.max(0, Math.min(1, t));
        if (mid < 0) return 0xFF000000 | mix(low, high, t);
        return 0xFF000000 | (t < MID_AT ? mix(low, mid, t / MID_AT) : mix(mid, high, (t - MID_AT) / (1 - MID_AT)));
    }

    private static final double MID_AT = 0.6;
    private static volatile int low = LOW, mid = -1, high = HIGH;

    /** Uses these three colours (low, at 60%, high) from now on. */
    public static void set(int lowRgb, int midRgb, int highRgb) {
        low = lowRgb & 0xFFFFFF;
        mid = midRgb & 0xFFFFFF;
        high = highRgb & 0xFFFFFF;
    }

    /** Raised / lowered cell colours on the 3D surface (they must stand out from the surface ramp below). */
    public static final int SURF_UP = 0xFF3D81, SURF_DOWN = 0x6FC3FF;
    private static final double[] S_AT = {0, 0.30, 0.55, 0.80, 1};
    private static final int[] S_RGB = {0x1B2A4A, 0x1F6F8B, 0x3FB8A0, 0xF0B040, 0xF2603C};

    /** The 3D surface ramp: navy, teal, green, amber, coral. Wider than the grid ramp so height bands read at a glance. */
    public static int surface(double t) {
        if (Double.isNaN(t)) t = 0;
        t = Math.max(0, Math.min(1, t));
        for (int i = 1; i < S_AT.length; i++)
            if (t <= S_AT[i]) return 0xFF000000 | mix(S_RGB[i - 1], S_RGB[i], (t - S_AT[i - 1]) / (S_AT[i] - S_AT[i - 1]));
        return 0xFF000000 | S_RGB[S_RGB.length - 1];
    }

    public static int mix(int a, int b, double t) {
        int r = (int) Math.round(((a >> 16) & 255) * (1 - t) + ((b >> 16) & 255) * t);
        int g = (int) Math.round(((a >> 8) & 255) * (1 - t) + ((b >> 8) & 255) * t);
        int bl = (int) Math.round((a & 255) * (1 - t) + (b & 255) * t);
        return (r << 16) | (g << 8) | bl;
    }

    /** rgb floats 0..1 into out[off..off+2]. */
    public static void rgb(int argb, float[] out, int off) {
        out[off] = ((argb >> 16) & 255) / 255f;
        out[off + 1] = ((argb >> 8) & 255) / 255f;
        out[off + 2] = (argb & 255) / 255f;
    }
}
