package com.strickland.jeeptune;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.DashPathEffect;
import android.graphics.Paint;
import android.graphics.Path;
import android.view.View;

import com.strickland.jeeptune.core.SimDyno;

/** The estimated dyno chart: torque and power against rpm, stock dashed and the edited file solid. Canvas only; redraws only when the data changes. */
final class SimChartView extends View {
    private final float dp;
    private final Paint line = new Paint(Paint.ANTI_ALIAS_FLAG), txt = new Paint(Paint.ANTI_ALIAS_FLAG), grid = new Paint();
    private final DashPathEffect dash;
    private final Path path = new Path();
    private SimDyno d;

    SimChartView(Context ctx) {
        super(ctx);
        dp = ctx.getResources().getDisplayMetrics().density;
        line.setStyle(Paint.Style.STROKE);
        line.setStrokeWidth(2.2f * dp);
        line.setStrokeJoin(Paint.Join.ROUND);
        dash = new DashPathEffect(new float[]{5 * dp, 4 * dp}, 0);
        grid.setColor(Ui.BORDER);
        grid.setStrokeWidth(dp);
        txt.setTextSize(11 * dp);
        txt.setColor(Ui.DIM);
    }

    void setDyno(SimDyno dyno) { d = dyno; invalidate(); }

    @Override
    protected void onDraw(Canvas c) {
        if (d == null || !d.ok() || d.rpm.length < 2) return;
        float l = 40 * dp, r = getWidth() - 12 * dp, t = 10 * dp, b = getHeight() - 22 * dp;
        double hi = 0;
        for (int i = 0; i < d.rpm.length; i++) hi = Math.max(hi, Math.max(Math.max(d.tqStock[i], d.tqCur[i]), Math.max(d.hpStock[i], d.hpCur[i])));
        double top = Math.ceil((hi + 15) / 50) * 50, bottom = 50;
        double r0 = d.rpm[0], r1 = d.rpm[d.rpm.length - 1];
        txt.setTextAlign(Paint.Align.RIGHT);
        for (double v = 100; v <= top; v += 50) {
            float y = (float) (b - (v - bottom) / (top - bottom) * (b - t));
            c.drawLine(l, y, r, y, grid);
            c.drawText(String.valueOf((int) v), l - 6 * dp, y + 4 * dp, txt);
        }
        txt.setTextAlign(Paint.Align.CENTER);
        for (double v = Math.ceil(r0 / 500) * 500; v <= r1; v += 500)
            c.drawText(String.valueOf((int) v), (float) (l + (v - r0) / (r1 - r0) * (r - l)), getHeight() - 6 * dp, txt);
        curve(c, d.tqStock, Ui.MUTED, true, l, r, t, b, bottom, top);
        curve(c, d.hpStock, Ui.MUTED, true, l, r, t, b, bottom, top);
        curve(c, d.tqCur, Ui.WARN, false, l, r, t, b, bottom, top);
        curve(c, d.hpCur, Ui.GREEN, false, l, r, t, b, bottom, top);
        txt.setTextAlign(Paint.Align.LEFT);
        txt.setColor(Ui.WARN);
        c.drawText("torque lb-ft (est.)", l + 8 * dp, t + 12 * dp, txt);
        txt.setColor(Ui.GREEN);
        c.drawText("power hp (est.)", l + 8 * dp, b - 8 * dp, txt);
        txt.setColor(Ui.DIM);
        txt.setTextAlign(Paint.Align.RIGHT);
        c.drawText("dashed = stock", r - 4 * dp, t + 12 * dp, txt);
    }

    private void curve(Canvas c, double[] y, int color, boolean dashed, float l, float r, float t, float b, double bottom, double top) {
        path.rewind();
        double r0 = d.rpm[0], r1 = d.rpm[d.rpm.length - 1];
        for (int i = 0; i < y.length; i++) {
            float px = (float) (l + (d.rpm[i] - r0) / (r1 - r0) * (r - l));
            float py = (float) (b - (Math.max(bottom, y[i]) - bottom) / (top - bottom) * (b - t));
            if (i == 0) path.moveTo(px, py); else path.lineTo(px, py);
        }
        line.setColor(color);
        line.setPathEffect(dashed ? dash : null);
        c.drawPath(path, line);
    }
}
