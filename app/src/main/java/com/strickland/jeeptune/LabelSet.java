package com.strickland.jeeptune;

import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Paint;

import com.strickland.jeeptune.core.CalTable;
import com.strickland.jeeptune.core.CellInfo;
import com.strickland.jeeptune.core.SurfaceMesh;
import com.strickland.jeeptune.core.Units;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

/**
 * Labels for the 3D view: axis values, the round values on the back wall and, with blocks, each cell's value on top of
 * its block. Every different string is drawn once with Canvas into one bitmap (an atlas, packed in rows); the GL thread
 * uploads it as a texture and draws a small quad at each label's projected anchor.
 */
final class LabelSet {
    static final int CENTER = 0, RIGHT = 1, LEFT = 2;
    private static final int ATLAS_W = 1024;

    static final class Label {
        double x, y, z;          // anchor in world space
        int align;
        float dx, dy;            // pixel offset from the anchor (y up)
        int w, h;                // size in pixels
        float u0, v0, u1, v1;
        String text;
        int row = -1, col = -1;  // the cell a block value belongs to; -1 for axis and wall labels
    }

    final List<Label> labels = new ArrayList<>();
    Bitmap atlas;

    static LabelSet build(CalTable t, SurfaceMesh m, float density) {
        LabelSet s = new LabelSet();
        Paint p = new Paint(Paint.ANTI_ALIAS_FLAG);
        p.setTextSize(12 * density);
        p.setColor(Ui.TEXT);
        double xl = m.bx0, zf = m.bzf, zb = m.bzb;
        for (int c = 0; c < m.cols; c++)
            s.add(CellInfo.num(t.colAxis[c], t.colDec), m.x[c], 0, zf, CENTER, 0, -14 * density);
        s.add(axisTitle(t.colUnit), 0, 0, zf, CENTER, 0, -34 * density);
        int step = m.rows > 10 ? 2 : 1;
        for (int r = 0; r < m.rows; r += step)
            s.add(CellInfo.num(t.rowAxis[r], t.rowDec), xl, 0, m.z[r], RIGHT, -8 * density, 0);
        s.add(axisTitle(t.rowUnit), xl, 0, 0, RIGHT, -52 * density, 0);
        String u = t.unit == null ? "" : t.unit;
        // one label per wall line, on the back-left post where the surface never covers it (a line at the floor would
        // sit on the last row label, so it goes without); without round values, just the range
        if (m.ticks.length == 0) {
            s.add(Units.format(m.hi, t.unit, t.dec) + " " + u, xl, SurfaceMesh.HEIGHT, zb, RIGHT, -8 * density, 0);
        } else {
            double gap = m.ticks.length > 1 ? Math.abs(m.ticks[1] - m.ticks[0]) : 1;
            int dec = gap >= 1 ? 0 : gap >= 0.1 ? 1 : 2;
            for (int i = 0; i < m.ticks.length; i++) {
                if (m.tickY[i] < 0.05) continue;
                s.add(CellInfo.num(m.ticks[i], dec) + (i == m.ticks.length - 1 ? " " + u : ""), xl, m.tickY[i], zb, RIGHT, -8 * density, 0);
            }
        }
        int axisCount = s.labels.size();
        if (m.blocks) {
            for (int r = 0; r < m.rows; r++)
                for (int c = 0; c < m.cols; c++) {
                    Label l = s.add(CellInfo.num(t.val[r][c], t.dec), m.x[c], m.labelY(r, c), m.z[r], CENTER, 0, 7 * density);
                    l.row = r;
                    l.col = c;
                }
        }
        // block values: a little smaller, white with a dark edge so they read on any block colour
        Paint cell = new Paint(Paint.ANTI_ALIAS_FLAG);
        cell.setTextSize(11 * density);
        cell.setFakeBoldText(true);
        cell.setColor(0xFFFFFFFF);
        Paint edge = new Paint(cell);
        edge.setStyle(Paint.Style.STROKE);
        edge.setStrokeWidth(2.5f * density);
        edge.setStrokeJoin(Paint.Join.ROUND);
        edge.setColor(0xE60B1016);

        // atlas: each different string once, packed left to right in rows
        Paint.FontMetrics fm = p.getFontMetrics();
        int band = (int) Math.ceil(fm.descent - fm.ascent) + 6, pad = 4;
        Map<String, int[]> placed = new HashMap<>();
        List<Object[]> draws = new ArrayList<>();
        int x = 0, y = 0;
        for (int i = 0; i < s.labels.size(); i++) {
            Label l = s.labels.get(i);
            boolean isCell = i >= axisCount;
            String key = (isCell ? "c" : "a") + l.text;
            int[] at = placed.get(key);
            if (at == null) {
                int w = Math.min(ATLAS_W, (int) Math.ceil((isCell ? cell : p).measureText(l.text)) + 2 * pad);
                if (x + w > ATLAS_W) { x = 0; y += band; }
                at = new int[]{x, y, w};
                placed.put(key, at);
                draws.add(new Object[]{l.text, at, isCell});
                x += w;
            }
            l.w = at[2];
            l.h = band;
            l.u0 = at[0];
            l.v0 = at[1];
        }
        int h = y + band;
        s.atlas = Bitmap.createBitmap(ATLAS_W, h, Bitmap.Config.ARGB_8888);
        Canvas cv = new Canvas(s.atlas);
        for (Object[] d : draws) {
            int[] at = (int[]) d[1];
            float bx = at[0] + pad, by = at[1] + 3 - fm.ascent;
            if ((Boolean) d[2]) {
                cv.drawText((String) d[0], bx, by, edge);
                cv.drawText((String) d[0], bx, by, cell);
            } else {
                cv.drawText((String) d[0], bx, by, p);
            }
        }
        for (Label l : s.labels) {
            l.u1 = (l.u0 + l.w) / ATLAS_W;
            l.u0 = l.u0 / ATLAS_W;
            l.v1 = (l.v0 + band) / h;
            l.v0 = l.v0 / h;
        }
        return s;
    }

    private static String axisTitle(String unit) {
        if (unit == null) return "";
        if (unit.equals("kPa")) return "MAP kPa";
        return unit;
    }

    private Label add(String text, double x, double y, double z, int align, float dx, float dy) {
        Label l = new Label();
        l.text = text;
        l.x = x;
        l.y = y;
        l.z = z;
        l.align = align;
        l.dx = dx;
        l.dy = dy;
        labels.add(l);
        return l;
    }
}
