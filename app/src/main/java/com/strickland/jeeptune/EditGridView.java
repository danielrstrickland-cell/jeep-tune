package com.strickland.jeeptune;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.view.MotionEvent;
import android.view.View;

import com.strickland.jeeptune.core.CalTable;
import com.strickland.jeeptune.core.CellInfo;
import com.strickland.jeeptune.core.Ramp;
import com.strickland.jeeptune.core.Units;

import java.util.ArrayList;
import java.util.List;

/**
 * The editor's grid: a heat map of one table (a curve shows as one row) where cells can be selected. Tap a cell,
 * drag for a block, tap a row or column heading for all of it, tap the corner for the whole table. Changed cells
 * are outlined warm (raised) or cool (lowered). Canvas only; redraws only when something changes.
 */
final class EditGridView extends View {
    interface Listener { void onSelection(); }

    private static final int BG = 0xFF0E1217, FG = 0xFFC9D3DD;
    private final float dp;
    private final Paint fill = new Paint(), txt = new Paint(Paint.ANTI_ALIAS_FLAG), line = new Paint(Paint.ANTI_ALIAS_FLAG);
    private Listener listener;
    private CalTable t, base;
    private boolean[][] sel = new boolean[0][0];
    private boolean showStock;
    private double lo, hi;
    private int aR = -1, aC = -1;
    private boolean dragging;

    EditGridView(Context ctx) {
        super(ctx);
        dp = ctx.getResources().getDisplayMetrics().density;
        txt.setTextAlign(Paint.Align.CENTER);
        line.setStyle(Paint.Style.STROKE);
    }

    void setListener(Listener l) { listener = l; }

    /** Shows a table. The selection is kept when it is the same table as before (after an edit). */
    void setTable(CalTable cur, CalTable stock) {
        boolean same = t != null && cur != null && t.def == cur.def && t.rows == cur.rows && t.cols == cur.cols;
        t = cur;
        base = stock != null && cur != null && stock.ok() && stock.rows == cur.rows && stock.cols == cur.cols ? stock : null;
        if (!same) {
            sel = ready() ? new boolean[t.rows][t.cols] : new boolean[0][0];
            aR = -1;
            aC = -1;
        }
        range();
        invalidate();
    }

    void setShowStock(boolean on) { showStock = on; range(); invalidate(); }

    private CalTable shown() { return showStock && base != null ? base : t; }

    private void range() {
        lo = Double.MAX_VALUE;
        hi = -Double.MAX_VALUE;
        if (!ready()) return;
        // one colour scale for stock and edited, so a cell's colour only moves when its value does
        for (double[] r : t.val) for (double v : r) { lo = Math.min(lo, v); hi = Math.max(hi, v); }
        if (base != null) for (double[] r : base.val) for (double v : r) { lo = Math.min(lo, v); hi = Math.max(hi, v); }
    }

    List<int[]> selection() {
        List<int[]> out = new ArrayList<>();
        for (int r = 0; r < sel.length; r++) for (int c = 0; c < sel[r].length; c++) if (sel[r][c]) out.add(new int[]{r, c});
        return out;
    }

    void select(int r, int c) {
        if (!ready() || r < 0 || c < 0 || r >= t.rows || c >= t.cols) return;
        clear();
        sel[r][c] = true;
        aR = r;
        aC = c;
        invalidate();
    }

    private void clear() { for (boolean[] row : sel) java.util.Arrays.fill(row, false); }

    private void rect(int r0, int c0, int r1, int c1) {
        clear();
        for (int r = Math.min(r0, r1); r <= Math.max(r0, r1); r++)
            for (int c = Math.min(c0, c1); c <= Math.max(c0, c1); c++) sel[r][c] = true;
    }

    // ---------- layout ----------

    private boolean ready() { return t != null && t.ok(); }
    private float lm() { return 64 * dp; }
    private float tm() { return 30 * dp; }
    private float cw() { return (getWidth() - lm()) / t.cols; }
    private float ch() { return Math.min((getHeight() - tm()) / t.rows, 64 * dp); }

    // ---------- drawing ----------

    @Override
    protected void onDraw(Canvas cv) {
        cv.drawColor(BG);
        if (!ready()) return;
        CalTable s = shown();
        float cw = cw(), ch = ch(), left = lm(), top = tm();
        double span = hi - lo;
        float gap = Math.max(1f, dp);
        txt.setTextAlign(Paint.Align.CENTER);
        txt.setTextSize(Math.min(15 * dp, Math.min(ch * 0.42f, cw * 0.26f)));
        for (int r = 0; r < t.rows; r++) {
            for (int c = 0; c < t.cols; c++) {
                float x = left + c * cw, y = top + r * ch;
                double f = span <= 0 ? 0.5 : (s.val[r][c] - lo) / span;
                fill.setColor(Ramp.argb(f));
                cv.drawRect(x + gap, y + gap, x + cw - gap, y + ch - gap, fill);
                txt.setColor(f > 0.62 ? 0xFFFFFFFF : 0xFF1A1206);
                cv.drawText(Units.format(s.val[r][c], s.unit, s.dec), x + cw / 2, y + ch / 2 + txt.getTextSize() * 0.35f, txt);
                if (base != null && base.raw[r][c] != t.raw[r][c]) {
                    line.setStrokeWidth(3 * dp);
                    line.setColor(0xFF000000 | (t.raw[r][c] > base.raw[r][c] ? Ramp.WARM : Ramp.COOL));
                    cv.drawRect(x + 2.5f * dp, y + 2.5f * dp, x + cw - 2.5f * dp, y + ch - 2.5f * dp, line);
                }
            }
        }
        line.setStrokeWidth(2 * dp);
        line.setColor(0xFFFFFFFF);
        for (int r = 0; r < t.rows; r++) for (int c = 0; c < t.cols; c++) {
            if (!sel[r][c]) continue;
            float x = left + c * cw, y = top + r * ch;
            if (r == 0 || !sel[r - 1][c]) cv.drawLine(x, y, x + cw, y, line);
            if (r == t.rows - 1 || !sel[r + 1][c]) cv.drawLine(x, y + ch, x + cw, y + ch, line);
            if (c == 0 || !sel[r][c - 1]) cv.drawLine(x, y, x, y + ch, line);
            if (c == t.cols - 1 || !sel[r][c + 1]) cv.drawLine(x + cw, y, x + cw, y + ch, line);
        }
        txt.setColor(FG);
        txt.setTextSize(12 * dp);
        for (int c = 0; c < t.cols; c++) cv.drawText(CellInfo.num(t.colAxis[c], t.colDec), left + (c + 0.5f) * cw, top - 8 * dp, txt);
        txt.setTextAlign(Paint.Align.RIGHT);
        if (!t.curve) for (int r = 0; r < t.rows; r++) cv.drawText(CellInfo.num(t.rowAxis[r], t.rowDec), left - 8 * dp, top + (r + 0.5f) * ch + 4 * dp, txt);
        else cv.drawText(t.unit, left - 8 * dp, top + 0.5f * ch + 4 * dp, txt);
        txt.setTextAlign(Paint.Align.LEFT);
        txt.setTextSize(11 * dp);
        txt.setColor(0xFFA3AFBC);
        cv.drawText(t.curve ? t.colUnit : t.rowUnit + " \\ " + t.colUnit, 4 * dp, top - 8 * dp, txt);
        if (showStock && base != null) {
            txt.setColor(0xFFF7C67A);
            cv.drawText("Showing stock values", left + 4 * dp, top + t.rows * ch + 16 * dp, txt);
        }
    }

    // ---------- touch ----------

    @Override
    public boolean onTouchEvent(MotionEvent ev) {
        if (!ready()) return true;
        float x = ev.getX(), y = ev.getY();
        int c = (int) Math.floor((x - lm()) / cw()), r = (int) Math.floor((y - tm()) / ch());
        boolean inCols = c >= 0 && c < t.cols, inRows = r >= 0 && r < t.rows;
        switch (ev.getActionMasked()) {
            case MotionEvent.ACTION_DOWN:
                dragging = false;
                if (x < lm() && y < tm()) rect(0, 0, t.rows - 1, t.cols - 1);
                else if (y < tm() && inCols) rect(0, c, t.rows - 1, c);
                else if (x < lm() && inRows) rect(r, 0, r, t.cols - 1);
                else if (inCols && inRows) {
                    aR = r;
                    aC = c;
                    dragging = true;
                    rect(r, c, r, c);
                } else clear();
                invalidate();
                return true;
            case MotionEvent.ACTION_MOVE:
                if (dragging) {
                    rect(aR, aC, Math.max(0, Math.min(t.rows - 1, r)), Math.max(0, Math.min(t.cols - 1, c)));
                    invalidate();
                }
                return true;
            case MotionEvent.ACTION_UP:
            case MotionEvent.ACTION_CANCEL:
                dragging = false;
                if (listener != null) listener.onSelection();
                return true;
            default:
                return true;
        }
    }
}
