package com.strickland.jeeptune;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.ColorFilter;
import android.graphics.Paint;
import android.graphics.PixelFormat;
import android.graphics.RadialGradient;
import android.graphics.Rect;
import android.graphics.Shader;
import android.graphics.Typeface;
import android.graphics.drawable.Drawable;
import android.graphics.drawable.GradientDrawable;
import android.view.Gravity;
import android.view.View;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;

import com.strickland.jeeptune.core.Ramp;

/**
 * The one look every screen shares: colours for the chosen theme, glass panels, buttons, pills and the segmented
 * switch. Everything is a flat fill with a thin border (no blur, no animation), so nothing here costs the tablet's
 * graphics chip anything once a screen has been drawn.
 */
final class Ui {
    private Ui() { }

    static final String[] THEMES = {"Midnight", "Galaxy", "Forest", "Daytime"};
    private static final String PREFS = "ui", KEY = "theme";

    /** Goes up each time the theme changes, so a screen that was open underneath knows to rebuild itself. */
    static int version;
    static int theme;
    static boolean day;

    static int BG, STAGE, SOLID, PANEL, BORDER, CHIP, TEXT, AXIS, DIM, MUTED, CODE_BG;
    static int ACC, ACC_BG, ACC_TX, ON_ACC, GLOW1, GLOW2;
    static int WARN, WARN_BG, WARN_TX, GREEN, GREEN_BG, RED, RED_BG, RED_TX, RAISED, LOWERED;

    static final Typeface MEDIUM = Typeface.create("sans-serif-medium", Typeface.NORMAL);

    static void load(Context c) {
        apply(c.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getInt(KEY, 0));
    }

    static void setTheme(Context c, int t) {
        c.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().putInt(KEY, t).apply();
        apply(t);
        version++;
    }

    private static void apply(int t) {
        theme = t < 0 || t >= THEMES.length ? 0 : t;
        day = theme == 3;
        if (day) {
            BG = 0xFFEEF1F8; STAGE = 0xFFFFFFFF; SOLID = 0xF7FFFFFF; PANEL = 0xB8FFFFFF; BORDER = 0x240A1430; CHIP = 0xE6FFFFFF;
            TEXT = 0xFF141A2E; AXIS = 0xFF3C4660; DIM = 0xFF5A6680; MUTED = 0xFF8590A8; CODE_BG = 0x120A1430;
            ACC = 0xFF2F6BE6; ACC_BG = 0x262F6BE6; ACC_TX = 0xFF1E4FB8; ON_ACC = 0xFFFFFFFF; GLOW1 = 0x402F6BE6; GLOW2 = 0x337A4BE0;
            WARN = 0xFFB87400; WARN_BG = 0x2EF0A63A; WARN_TX = 0xFF8A5A00; GREEN = 0xFF1E8A55; GREEN_BG = 0x2646D28C;
            RED = 0xFFC4372B; RED_BG = 0x26E5604F; RED_TX = 0xFFB3261E; RAISED = 0xFFE8590C; LOWERED = 0xFF0B8FA8;
            Ramp.set(0xE6F1FB, 0x6EA0FF, 0x7A4BE0);
            return;
        }
        BG = 0xFF070B16; STAGE = 0xFF10152A; SOLID = 0xF2121830; PANEL = 0x0FFFFFFF; BORDER = 0x21FFFFFF; CHIP = 0x12FFFFFF;
        TEXT = 0xFFE8ECF6; AXIS = 0xFFAEB8CF; DIM = 0xFF8F9BB5; MUTED = 0xFF7D89A3; CODE_BG = 0x66000000;
        WARN = 0xFFF0A63A; WARN_BG = 0x2EF0A63A; WARN_TX = 0xFFF7C67A; GREEN = 0xFF7FE3AE; GREEN_BG = 0x2446D28C;
        RED = 0xFFE5604F; RED_BG = 0x33E5604F; RED_TX = 0xFFFF8A80; RAISED = 0xFFFF9A4D; LOWERED = 0xFF5CE1E6;
        if (theme == 1) {
            BG = 0xFF0B0716; STAGE = 0xFF15112A;
            ACC = 0xFFA98BFF; ACC_BG = 0x38A98BFF; ACC_TX = 0xFFE4DAFF; ON_ACC = 0xFF140A2E; GLOW1 = 0x4D8C5AFF; GLOW2 = 0x40D05AC8;
            Ramp.set(0x1A1838, 0x7A4BE0, 0xE08AF0);
        } else if (theme == 2) {
            BG = 0xFF06100D; STAGE = 0xFF0E1C18;
            ACC = 0xFF5FD39A; ACC_BG = 0x335FD39A; ACC_TX = 0xFFD2F5E3; ON_ACC = 0xFF04180F; GLOW1 = 0x402E9E6E; GLOW2 = 0x33309E9E;
            Ramp.set(0x10261E, 0x1F9D6B, 0xB6E36A);
        } else {
            ACC = 0xFF6EA0FF; ACC_BG = 0x386EA0FF; ACC_TX = 0xFFCFE0FF; ON_ACC = 0xFF06102A; GLOW1 = 0x4D466EFF; GLOW2 = 0x428C5AFF;
            Ramp.set(0x16203A, 0x3A6EDC, 0x966EF5);
        }
    }

    static int dp(Context c, float v) { return Math.round(v * c.getResources().getDisplayMetrics().density); }

    /** Black or white, whichever reads better on this fill. */
    static int on(int fill) {
        int r = (fill >> 16) & 255, g = (fill >> 8) & 255, b = fill & 255;
        return 0.299 * r + 0.587 * g + 0.114 * b > 150 ? 0xFF10182C : 0xFFFFFFFF;
    }

    // ---------- surfaces ----------

    /** The screen background: the theme's base colour with one soft glow top left and one bottom right. */
    static Drawable background() {
        return new Drawable() {
            private final Paint p = new Paint(Paint.ANTI_ALIAS_FLAG | Paint.DITHER_FLAG);
            private Shader s1, s2;

            @Override protected void onBoundsChange(Rect b) {
                float w = Math.max(1, b.width()), h = Math.max(1, b.height());
                s1 = new RadialGradient(w * 0.12f, 0, w * 0.55f, GLOW1, GLOW1 & 0x00FFFFFF, Shader.TileMode.CLAMP);
                s2 = new RadialGradient(w, h * 1.05f, w * 0.6f, GLOW2, GLOW2 & 0x00FFFFFF, Shader.TileMode.CLAMP);
            }

            @Override public void draw(Canvas c) {
                c.drawColor(BG);
                if (s1 == null) return;
                p.setShader(s1);
                c.drawRect(getBounds(), p);
                p.setShader(s2);
                c.drawRect(getBounds(), p);
            }

            @Override public void setAlpha(int a) { }
            @Override public void setColorFilter(ColorFilter f) { }
            @Override public int getOpacity() { return PixelFormat.OPAQUE; }
        };
    }

    static GradientDrawable shape(Context c, int fill, int stroke, int radiusDp) {
        GradientDrawable g = new GradientDrawable();
        g.setColor(fill);
        if (stroke != 0) g.setStroke(Math.max(1, dp(c, 1)), stroke);
        g.setCornerRadius(dp(c, radiusDp));
        return g;
    }

    static GradientDrawable glass(Context c) { return shape(c, PANEL, BORDER, 16); }

    /** A glass panel that stacks its children, with the standard 16dp padding. */
    static LinearLayout card(Context c) {
        LinearLayout l = new LinearLayout(c);
        l.setOrientation(LinearLayout.VERTICAL);
        l.setBackground(glass(c));
        int p = dp(c, 16);
        l.setPadding(p, dp(c, 12), p, dp(c, 12));
        return l;
    }

    // ---------- text ----------

    static TextView text(Context c, String s, int sp, int color) {
        TextView t = new TextView(c);
        t.setText(s);
        t.setTextSize(sp);
        t.setTextColor(color);
        t.setFontFeatureSettings("tnum");
        return t;
    }

    static TextView title(Context c, String s, int sp) {
        TextView t = text(c, s, sp, TEXT);
        t.setTypeface(MEDIUM);
        return t;
    }

    static TextView pill(Context c, int bg, int fg) {
        TextView t = text(c, "", 12, fg);
        t.setTypeface(MEDIUM);
        t.setSingleLine(true);
        t.setBackground(shape(c, bg, 0, 14));
        t.setGravity(Gravity.CENTER_VERTICAL);
        t.setMinHeight(dp(c, 28));
        t.setPadding(dp(c, 12), 0, dp(c, 12), 0);
        return t;
    }

    // ---------- buttons ----------

    static Button button(Context c, String s) {
        Button b = new Button(c);
        b.setText(s);
        b.setAllCaps(false);
        b.setTextSize(13);
        b.setTypeface(MEDIUM);
        b.setSingleLine(true);
        b.setStateListAnimator(null);
        b.setMinHeight(dp(c, 40));
        b.setMinimumHeight(dp(c, 40));
        b.setMinWidth(dp(c, 48));
        b.setMinimumWidth(dp(c, 48));
        b.setPadding(dp(c, 16), 0, dp(c, 16), 0);
        style(b, false);
        return b;
    }

    /** A normal button, or the same button shown as switched on. */
    static void style(Button b, boolean selected) {
        b.setBackground(shape(b.getContext(), selected ? ACC_BG : CHIP, selected ? ACC : BORDER, 12));
        b.setTextColor(selected ? ACC_TX : TEXT);
    }

    /** The one main action on a screen. */
    static void primary(Button b) {
        b.setBackground(shape(b.getContext(), ACC, 0, 12));
        b.setTextColor(ON_ACC);
    }

    static void enable(View v, boolean on) {
        v.setEnabled(on);
        v.setAlpha(on ? 1f : 0.4f);
    }

    // ---------- segmented switch ----------

    /** The tray a segmented switch sits in. Add buttons made by {@link #segButton} to it. */
    static LinearLayout segBox(Context c) {
        LinearLayout l = new LinearLayout(c);
        l.setGravity(Gravity.CENTER_VERTICAL);
        l.setBackground(shape(c, PANEL, BORDER, 14));
        int p = dp(c, 4);
        l.setPadding(p, p, p, p);
        return l;
    }

    static Button segButton(LinearLayout box, String s) {
        Context c = box.getContext();
        Button b = button(c, s);
        b.setMinHeight(dp(c, 32));
        b.setMinimumHeight(dp(c, 32));
        seg(b, false);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(-2, dp(c, 32));
        if (box.getChildCount() > 0) lp.leftMargin = dp(c, 4);
        box.addView(b, lp);
        return b;
    }

    static void seg(Button b, boolean selected) {
        b.setBackground(shape(b.getContext(), selected ? ACC_BG : 0, 0, 10));
        b.setTextColor(selected ? ACC_TX : DIM);
    }
}
