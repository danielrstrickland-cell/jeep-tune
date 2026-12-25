package com.strickland.jeeptune;

import android.app.Activity;
import android.text.TextUtils;
import android.view.Gravity;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import com.strickland.jeeptune.core.CalDef;
import com.strickland.jeeptune.core.TableGroups;

import java.util.List;

/**
 * The list of tables down the left of the workspace, sorted under plain headings (Spark, Fuel, Idle and shift).
 * A set of curves that belong together is one row that opens to show its members. It is rebuilt only when the
 * selection or an edit changes.
 */
final class TableList {
    interface Listener { void onPick(int group, int member); }

    /** Which rows carry a "changed" dot. Null means none. */
    interface Marks {
        boolean changed(CalDef.TableDef t);
        boolean scalarsChanged();
    }

    private static final String[] HEADINGS = {"Spark", "Fuel", "Idle and shift", "Other"};

    final ScrollView view;
    private final Activity a;
    private final List<TableGroups.Group> groups;
    private final boolean scalars;
    private final Listener listener;
    private final LinearLayout box;

    /** With scalars, the list ends with a "Single values" row whose group number is groups.size(). */
    TableList(Activity act, List<TableGroups.Group> groups, boolean scalars, Listener l) {
        a = act;
        this.groups = groups;
        this.scalars = scalars;
        listener = l;
        view = new ScrollView(a);
        view.setBackground(Ui.glass(a));
        view.setVerticalScrollBarEnabled(false);
        box = new LinearLayout(a);
        box.setOrientation(LinearLayout.VERTICAL);
        int p = Ui.dp(a, 8);
        box.setPadding(p, Ui.dp(a, 4), p, p);
        view.addView(box);
    }

    private static int heading(TableGroups.Group g) {
        String id = g.members.get(0).id;
        if (id.startsWith("spark") || id.startsWith("idleSpark") || id.endsWith("Retard")) return 0;
        if (id.startsWith("fuel")) return 1;
        if (id.startsWith("idleRpm") || id.startsWith("shift")) return 2;
        return 3;
    }

    void render(int gi, int mi, Marks marks) {
        box.removeAllViews();
        for (int h = 0; h < HEADINGS.length; h++) {
            boolean first = true;
            for (int g = 0; g < groups.size(); g++) {
                TableGroups.Group grp = groups.get(g);
                if (heading(grp) != h) continue;
                if (first) { caption(HEADINGS[h]); first = false; }
                boolean many = grp.members.size() > 1, dot = false;
                if (marks != null) for (CalDef.TableDef t : grp.members) dot |= marks.changed(t);
                final int gg = g;
                row(grp.label, !many && grp.members.get(0).uncertain(), dot, g == gi && !many, g == gi && many, false)
                        .setOnClickListener(v -> listener.onPick(gg, 0));
                if (!many || g != gi) continue;
                for (int m = 0; m < grp.members.size(); m++) {
                    CalDef.TableDef t = grp.members.get(m);
                    final int mm = m;
                    row(t.cleanName(), t.uncertain(), marks != null && marks.changed(t), m == mi, false, true)
                            .setOnClickListener(v -> listener.onPick(gg, mm));
                }
            }
        }
        if (scalars) {
            caption("Single values");
            row("Scalars", false, marks != null && marks.scalarsChanged(), gi >= groups.size(), false, false)
                    .setOnClickListener(v -> listener.onPick(groups.size(), 0));
        }
    }

    private void caption(String s) {
        TextView t = Ui.text(a, s, 11, Ui.MUTED);
        t.setPadding(Ui.dp(a, 12), Ui.dp(a, 12), Ui.dp(a, 12), Ui.dp(a, 4));
        box.addView(t);
    }

    private LinearLayout row(String name, boolean unsure, boolean dot, boolean selected, boolean open, boolean child) {
        LinearLayout r = new LinearLayout(a);
        r.setGravity(Gravity.CENTER_VERTICAL);
        r.setMinimumHeight(Ui.dp(a, child ? 36 : 40));
        r.setPadding(Ui.dp(a, child ? 24 : 12), 0, Ui.dp(a, 12), 0);
        if (selected) r.setBackground(Ui.shape(a, Ui.ACC_BG, 0, 10));
        TextView t = Ui.text(a, name, child ? 12 : 13, selected || open ? Ui.TEXT : Ui.AXIS);
        t.setTypeface(Ui.MEDIUM);
        t.setSingleLine(true);
        t.setEllipsize(TextUtils.TruncateAt.END);
        r.addView(t, new LinearLayout.LayoutParams(0, -2, 1));
        if (unsure) tag(r, "unsure", Ui.WARN_TX);
        if (dot) tag(r, "edited", Ui.ACC_TX);
        box.addView(r, new LinearLayout.LayoutParams(-1, -2));
        return r;
    }

    private void tag(LinearLayout r, String s, int color) {
        TextView t = Ui.text(a, s, 11, color);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(-2, -2);
        lp.leftMargin = Ui.dp(a, 8);
        r.addView(t, lp);
    }
}
