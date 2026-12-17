package com.strickland.jeeptune.core;

/**
 * The live readings Jeep Dash sent, kept (up to about an hour at 5 a second) so any table with real rpm and MAP axes can
 * be filled from them, not only the one open when they arrived. NaN marks a value the dash did not send.
 */
public final class LiveSamples {
    public static final int MAX = 20000;
    private final float[][] v = new float[6][MAX];      // rpm, map, stft, ltft, spark, knock
    private int n, start;

    public int size() { return n; }

    public void clear() { n = 0; start = 0; }

    public void add(float rpm, float map, float stft, float ltft, float spark, float knock) {
        int i = (start + n) % MAX;
        if (n == MAX) { start = (start + 1) % MAX; } else n++;
        v[0][i] = rpm; v[1][i] = map; v[2][i] = stft; v[3][i] = ltft; v[4][i] = spark; v[5][i] = knock;
    }

    /** Bins every kept reading into the cells of this table (null when it has no real rpm/MAP axes). */
    public LiveCells bin(CalTable t) {
        if (t == null || !t.hasRealAxes()) return null;
        LiveCells c = new LiveCells(t.rows, t.cols);
        for (int k = 0; k < n; k++) {
            int i = (start + k) % MAX;
            c.add(t.rowPos(v[0][i]), t.colPos(v[1][i]), v[2][i], v[3][i], v[4][i], v[5][i]);
        }
        c.clearCurrent();
        return c;
    }
}
