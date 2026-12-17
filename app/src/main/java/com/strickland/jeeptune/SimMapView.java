package com.strickland.jeeptune;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.view.MotionEvent;
import android.view.View;

import com.strickland.jeeptune.core.CalTable;
import com.strickland.jeeptune.core.SimReplay;

/**
 * Where the drive ran on the rpm x MAP grid and what the edit changes there. Grey = time spent, amber outline =
 * edited cell, red = timing added, blue = fuel removed, green = fuel added. Tap a cell for its numbers. Canvas only;
 * redraws only when the data or the selection changes.
 */
final class SimMapView extends View {
    interface Listener { void onCell(int row, int col); }

    private final float dp;
    private final Paint fill = new Paint(), txt = new Paint(Paint.ANTI_ALIAS_FLAG), edge = new Paint(Paint.ANTI_ALIAS_FLAG);
    private SimReplay r;
    private Listener listener;
    private int selR = -1, selC = -1;

    SimMapView(Context ctx) {
        super(ctx);
        dp = ctx.getResources().getDisplayMetrics().density;
        txt.setTextAlign(Paint.Align.CENTER);
        edge.setStyle(Paint.Style.STROKE);
    }

    void setListener(Listener l) { listener = l; }

    void setReplay(SimReplay replay) {
        r = replay;
        selR = selC = -1;
        invalidate();
    }

    private boolean ready() { return r != null && r.ok() && r.cells.length > 0; }
    private float left() { return 44 * dp; }
    private float top() { return 18 * dp; }

    private static int argb(int a, int rgb) { return (Math.max(0, Math.min(255, a)) << 24) | (rgb & 0xFFFFFF); }

    @Override
    protected void onDraw(Canvas c) {
        if (!ready()) return;
        CalTable t = r.fuelBase;
        int rows = t.rows, cols = t.cols;
        float cw = (getWidth() - left()) / cols, ch = (getHeight() - top()) / rows, pad = dp;
        txt.setColor(MainActivity.DIM);
        txt.setTextSize(Math.min(11 * dp, ch * 0.8f));
        txt.setTextAlign(Paint.Align.CENTER);
        for (int k = 0; k < cols; k++) c.drawText(String.valueOf(Math.round(t.colAxis[k])), left() + k * cw + cw / 2, 12 * dp, txt);
        for (int i = 0; i < rows; i++) {
            float y = top() + i * ch, base = y + ch / 2 + txt.getTextSize() * 0.35f;
            txt.setColor(MainActivity.DIM);
            txt.setTextAlign(Paint.Align.RIGHT);
            c.drawText(String.valueOf(Math.round(t.rowAxis[i])), left() - 6 * dp, base, txt);
            txt.setTextAlign(Paint.Align.CENTER);
            for (int k = 0; k < cols; k++) {
                SimReplay.Cell x = r.cells[i][k];
                float x0 = left() + k * cw;
                int color = 0xFF12171D;
                String label = null;
                if (x.seconds > 0) {
                    double a = Math.min(1, 0.18 + Math.log10(1 + x.seconds) / 3.2);
                    color = argb((int) (a * 0.45 * 255), MainActivity.MUTED);
                    if (x.sparkDeg > 0.05) { color = argb((int) ((0.35 + Math.min(0.5, x.sparkDeg / 8)) * 255), MainActivity.RED); label = String.format(java.util.Locale.US, "%+.1f\u00B0", x.sparkDeg); }
                    else if (x.fuelPct < -0.2) { color = argb((int) ((0.35 + Math.min(0.5, -x.fuelPct / 20)) * 255), 0x569CD6); label = String.format(java.util.Locale.US, "%+.0f%%", x.fuelPct); }
                    else if (x.fuelPct > 0.2) { color = argb((int) ((0.35 + Math.min(0.5, x.fuelPct / 20)) * 255), MainActivity.GREEN); label = String.format(java.util.Locale.US, "%+.0f%%", x.fuelPct); }
                    else if (x.sparkDeg < -0.05) label = String.format(java.util.Locale.US, "%+.1f\u00B0", x.sparkDeg);
                    else if (x.seconds >= 20) label = shortTime(x.seconds);
                }
                fill.setColor(color);
                c.drawRoundRect(x0 + pad, y + pad, x0 + cw - pad, y + ch - pad, 3 * dp, 3 * dp, fill);
                boolean sel = i == selR && k == selC;
                if (x.changed || sel) {
                    edge.setColor(sel ? MainActivity.TEXT : MainActivity.AMBER);
                    edge.setStrokeWidth((sel ? 2 : 1) * dp);
                    c.drawRoundRect(x0 + pad, y + pad, x0 + cw - pad, y + ch - pad, 3 * dp, 3 * dp, edge);
                }
                if (label != null) {
                    txt.setColor(x.changed && x.seconds > 0 && (Math.abs(x.fuelPct) > 0.2 || Math.abs(x.sparkDeg) > 0.05) ? MainActivity.TEXT : MainActivity.DIM);
                    c.drawText(label, x0 + cw / 2, base, txt);
                }
            }
        }
    }

    static String shortTime(double s) {
        return s < 60 ? Math.round(s) + "s" : (int) (s / 60) + "m" + String.format(java.util.Locale.US, "%02d", (int) (s % 60)) + "s";
    }

    @Override
    public boolean onTouchEvent(MotionEvent e) {
        if (!ready()) return false;
        if (e.getAction() == MotionEvent.ACTION_UP) {
            CalTable t = r.fuelBase;
            int k = (int) ((e.getX() - left()) / ((getWidth() - left()) / t.cols));
            int i = (int) ((e.getY() - top()) / ((getHeight() - top()) / t.rows));
            if (e.getX() >= left() && e.getY() >= top() && i >= 0 && i < t.rows && k >= 0 && k < t.cols) {
                selR = i;
                selC = k;
                invalidate();
                if (listener != null) listener.onCell(i, k);
            }
        }
        return true;
    }
}
