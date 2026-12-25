package com.strickland.jeeptune.core;

/** Binning and averaging in LiveCells (the arithmetic only; the values are made up here, never shown in the app). */
public final class LiveCellsTest {
    private LiveCellsTest() { }

    public static void readingsLandInTheNearestCellAndAverage() {
        LiveCells l = new LiveCells(4, 5);
        l.add(1.4, 2.6, 2, 3, 20, 0.5);
        l.add(1.2, 3.4, 4, 3, 22, 0.9);
        T.eq(2, l.hits(1, 3), "both readings in cell 1,3");
        T.near(6.0, l.trim(1, 3), 1e-9, "trim average of short plus long");
        T.near(21.0, l.spark(1, 3), 1e-9, "timing average");
        T.near(0.9, l.knockMax(1, 3), 1e-9, "knock max");
        T.eq(1, l.curRow, "current row");
        T.eq(3, l.curCol, "current col");
    }

    public static void missingValuesAreSkippedNotFilledIn() {
        LiveCells l = new LiveCells(3, 3);
        double nan = Double.NaN;
        l.add(0, 0, nan, nan, nan, nan);
        T.eq(1, l.hits(0, 0), "counted");
        T.ok(Double.isNaN(l.trim(0, 0)) && Double.isNaN(l.spark(0, 0)) && Double.isNaN(l.knockMax(0, 0)), "no figures without readings");
        l.add(0, 0, 3, nan, nan, nan);
        T.near(3.0, l.trim(0, 0), 1e-9, "trim from the one reading that had it");
    }

    public static void positionsOutsideTheTableClampToTheEdge() {
        LiveCells l = new LiveCells(3, 3);
        l.add(-4, 9, Double.NaN, Double.NaN, Double.NaN, Double.NaN);
        T.eq(1, l.hits(0, 2), "clamped");
    }

    public static void samplesKeepTheNewestWhenFull() {
        LiveSamples s = new LiveSamples();
        for (int i = 0; i < LiveSamples.MAX + 5; i++) s.add(i, 1, Float.NaN, Float.NaN, Float.NaN, Float.NaN);
        T.eq(LiveSamples.MAX, s.size(), "capped");
        s.clear();
        T.eq(0, s.size(), "cleared");
    }
}
