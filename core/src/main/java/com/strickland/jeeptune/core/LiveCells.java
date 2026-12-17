package com.strickland.jeeptune.core;

/**
 * What the engine did in each cell of the open table while Jeep Dash was feeding live values: how many readings landed
 * in the cell, and for the readings that carried them, the average fuel trim (short plus long), the average timing and
 * the highest knock sensor voltage. Only values that arrived are counted (a missing value is skipped, never filled in),
 * so a cell shows a figure only after real readings.
 */
public final class LiveCells {
    public final int rows, cols;
    private final int[][] n, nTrim, nSpark, nKnock;
    private final double[][] trim, spark, knock;
    public int total;
    /** The cell the engine is in now, or -1. */
    public int curRow = -1, curCol = -1;

    public LiveCells(int rows, int cols) {
        this.rows = rows;
        this.cols = cols;
        n = new int[rows][cols]; nTrim = new int[rows][cols]; nSpark = new int[rows][cols]; nKnock = new int[rows][cols];
        trim = new double[rows][cols]; spark = new double[rows][cols]; knock = new double[rows][cols];
    }

    /** Adds one reading at a fractional table position; NaN for a value that was not sent. Trims are percent, knock volts. */
    public void add(double rowPos, double colPos, double stft, double ltft, double sparkDeg, double knockV) {
        int r = clamp((int) Math.round(rowPos), rows), c = clamp((int) Math.round(colPos), cols);
        curRow = r;
        curCol = c;
        n[r][c]++;
        total++;
        if (!Double.isNaN(stft) || !Double.isNaN(ltft)) {
            trim[r][c] += (Double.isNaN(stft) ? 0 : stft) + (Double.isNaN(ltft) ? 0 : ltft);
            nTrim[r][c]++;
        }
        if (!Double.isNaN(sparkDeg)) { spark[r][c] += sparkDeg; nSpark[r][c]++; }
        if (!Double.isNaN(knockV)) { knock[r][c] = nKnock[r][c] == 0 ? knockV : Math.max(knock[r][c], knockV); nKnock[r][c]++; }
    }

    /** Marks the cell the engine is in without counting a reading. */
    public void markCurrent(double rowPos, double colPos) {
        curRow = clamp((int) Math.round(rowPos), rows);
        curCol = clamp((int) Math.round(colPos), cols);
    }

    public void clearCurrent() { curRow = -1; curCol = -1; }

    private static int clamp(int v, int n) { return Math.max(0, Math.min(n - 1, v)); }

    public int hits(int r, int c) { return n[r][c]; }
    /** Average of short plus long trim in percent, or NaN when no reading carried one. */
    public double trim(int r, int c) { return nTrim[r][c] == 0 ? Double.NaN : trim[r][c] / nTrim[r][c]; }
    public double spark(int r, int c) { return nSpark[r][c] == 0 ? Double.NaN : spark[r][c] / nSpark[r][c]; }
    public double knockMax(int r, int c) { return nKnock[r][c] == 0 ? Double.NaN : knock[r][c]; }
}
