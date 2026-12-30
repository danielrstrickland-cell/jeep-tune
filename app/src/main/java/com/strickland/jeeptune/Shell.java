package com.strickland.jeeptune;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Intent;
import android.text.TextUtils;
import android.view.Gravity;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;

import com.strickland.jeeptune.core.ReadJob;

import java.io.File;
import java.io.IOException;
import java.nio.file.Files;
import java.text.ParseException;
import java.text.SimpleDateFormat;
import java.util.Arrays;
import java.util.Locale;

/**
 * The bar across the top of every screen: the app name and open file, then the four steps of the job (Read, Tables,
 * Simulate, Export). Tapping a step goes there. Screens stay open underneath, so coming back is instant and keeps
 * its place.
 */
final class Shell {
    static final int READ = 0, TABLES = 1, SIMULATE = 2, EXPORT = 3;
    private static final String[] NAMES = {"Read", "Tables", "Simulate", "Export"};

    /** A screen can take a step tap itself (return true), for example Export while already on the editor. */
    interface Host { boolean onStep(int step); }

    final LinearLayout view;
    private final Activity a;
    private final int current;
    private final TextView tvFile;
    private final TextView[] num = new TextView[4], sub = new TextView[4];

    Shell(Activity act, int currentStep) {
        a = act;
        current = currentStep;
        view = new LinearLayout(a);
        view.setGravity(Gravity.CENTER_VERTICAL);
        if (android.os.Build.VERSION.SDK_INT >= 30) {
            // dark clock and icons on the Daytime theme, light ones on the dark themes
            a.getWindow().getDecorView();
            android.view.WindowInsetsController wc = a.getWindow().getInsetsController();
            int light = android.view.WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS | android.view.WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS;
            if (wc != null) wc.setSystemBarsAppearance(Ui.day ? light : 0, light);
        }

        LinearLayout id = new LinearLayout(a);
        id.setOrientation(LinearLayout.VERTICAL);
        id.addView(Ui.title(a, "Jeep Tune", 20));
        tvFile = Ui.text(a, "", 12, Ui.DIM);
        tvFile.setSingleLine(true);
        tvFile.setEllipsize(TextUtils.TruncateAt.MIDDLE);
        id.addView(tvFile);
        view.addView(id, new LinearLayout.LayoutParams(Ui.dp(a, 196), -2));

        LinearLayout steps = new LinearLayout(a);
        steps.setBackground(Ui.glass(a));
        int p4 = Ui.dp(a, 4);
        steps.setPadding(p4, p4, p4, p4);
        for (int i = 0; i < 4; i++) {
            final int step = i;
            LinearLayout s = new LinearLayout(a);
            s.setGravity(Gravity.CENTER_VERTICAL);
            s.setPadding(Ui.dp(a, 12), Ui.dp(a, 8), Ui.dp(a, 12), Ui.dp(a, 8));
            if (i == current) s.setBackground(Ui.shape(a, Ui.ACC_BG, 0, 12));
            num[i] = Ui.text(a, String.valueOf(i + 1), 13, Ui.DIM);
            num[i].setTypeface(Ui.MEDIUM);
            num[i].setGravity(Gravity.CENTER);
            s.addView(num[i], new LinearLayout.LayoutParams(Ui.dp(a, 28), Ui.dp(a, 28)));
            LinearLayout t = new LinearLayout(a);
            t.setOrientation(LinearLayout.VERTICAL);
            TextView name = Ui.text(a, NAMES[i], 13, i == current ? Ui.TEXT : Ui.AXIS);
            name.setTypeface(Ui.MEDIUM);
            t.addView(name);
            sub[i] = Ui.text(a, "", 11, Ui.DIM);
            sub[i].setSingleLine(true);
            sub[i].setEllipsize(TextUtils.TruncateAt.END);
            t.addView(sub[i]);
            LinearLayout.LayoutParams tl = new LinearLayout.LayoutParams(0, -2, 1);
            tl.leftMargin = Ui.dp(a, 12);
            s.addView(t, tl);
            s.setOnClickListener(v -> go(a, step));
            LinearLayout.LayoutParams sl = new LinearLayout.LayoutParams(0, -2, 1);
            if (i > 0) sl.leftMargin = p4;
            steps.addView(s, sl);
            dot(i, false);
        }
        LinearLayout.LayoutParams stl = new LinearLayout.LayoutParams(0, -2, 1);
        stl.leftMargin = Ui.dp(a, 12);
        view.addView(steps, stl);

        Button pops = Ui.button(a, "Pops");
        if (a instanceof PopsActivity) Ui.style(pops, true);
        pops.setOnClickListener(v -> open(a, PopsActivity.class, false));
        LinearLayout.LayoutParams pl = new LinearLayout.LayoutParams(-2, -2);
        pl.leftMargin = Ui.dp(a, 12);
        view.addView(pops, pl);

        Button theme = Ui.button(a, "Theme");
        theme.setOnClickListener(v -> pickTheme());
        LinearLayout.LayoutParams gl = new LinearLayout.LayoutParams(-2, -2);
        gl.leftMargin = Ui.dp(a, 12);
        view.addView(theme, gl);
        refresh();
    }

    private void dot(int i, boolean done) {
        boolean cur = i == current;
        num[i].setBackground(Ui.shape(a, cur ? Ui.ACC : done ? Ui.GREEN_BG : Ui.CHIP, 0, 14));
        num[i].setTextColor(cur ? Ui.ON_ACC : done ? Ui.GREEN : Ui.DIM);
    }

    /** The line under the app name: the file this screen is working on. */
    void file(String s) { if (!s.contentEquals(tvFile.getText())) tvFile.setText(s); }

    /** The small line under a step's name. */
    void sub(int step, String s) { if (!s.contentEquals(sub[step].getText())) sub[step].setText(s); }

    /**
     * Fills in the lines the bar can work out for itself. Call it when the screen comes back to the front. Looking
     * through the saved reads touches the disk, so that part runs off the main thread and fills in when it is done.
     */
    void refresh() {
        sub(TABLES, Work.tableName.isEmpty() ? "View and edit" : Work.tableName);
        if (sub[SIMULATE].getText().length() == 0) sub(SIMULATE, "Drive log replay, dyno estimate");
        new Thread(() -> {
            ReadJob verified = null;
            boolean any = false;
            for (ReadJob j : TuneApp.engine.store.all()) {        // oldest first
                if (!j.complete() || j.size != ReadJob.FULL) continue;
                any = true;
                if (!j.verifiedOf.isEmpty()) verified = j;
            }
            final String read = verified != null ? "Verified " + day(verified.id) : any ? "Not verified yet" : "No full read yet";
            final boolean done = verified != null;
            final String export = exportLine();
            view.post(() -> {
                sub(READ, read);
                dot(READ, done);
                sub(EXPORT, export);
            });
        }, "shell-status").start();
    }

    /** Read ids start with the date, 20261124-...; anything else is shown as it is. */
    private static String day(String id) {
        try {
            if (id.length() >= 8) return new SimpleDateFormat("MMM d", Locale.US).format(new SimpleDateFormat("yyyyMMdd", Locale.US).parse(id.substring(0, 8)));
        } catch (ParseException ignored) { }
        return id;
    }

    private String exportLine() {
        File dir = new File(a.getFilesDir(), "editor"), fb = new File(dir, "base.bin"), fw = new File(dir, "work.bin");
        if (!fb.exists() || !fw.exists()) return "No edit yet";
        if (Work.changed > 0) return Work.changed + (Work.changed == 1 ? " value changed" : " values changed");
        if (Work.changed == 0) return "No changes yet";
        try {
            return Arrays.equals(Files.readAllBytes(fb.toPath()), Files.readAllBytes(fw.toPath())) ? "No changes yet" : "Edit in progress";
        } catch (IOException e) {
            return "";
        }
    }

    private void pickTheme() {
        new AlertDialog.Builder(a).setTitle("Theme")
                .setSingleChoiceItems(Ui.THEMES, Ui.theme, (d, which) -> {
                    d.dismiss();
                    if (which == Ui.theme) return;
                    Ui.setTheme(a, which);
                    a.recreate();
                })
                .setNegativeButton("Cancel", null).show();
    }

    static void go(Activity a, int step) {
        if (a instanceof Host && ((Host) a).onStep(step)) return;
        Class<?> c = step == READ ? MainActivity.class : step == SIMULATE ? SimActivity.class
                : step == EXPORT || Work.editMode ? EditActivity.class : TablesActivity.class;
        open(a, c, step == EXPORT);
    }

    /** Brings a screen to the front without the slide, so the workspace feels like one screen. */
    static void open(Activity a, Class<?> c, boolean export) {
        if (c.isInstance(a) && !export) return;
        Intent i = new Intent(a, c).addFlags(Intent.FLAG_ACTIVITY_REORDER_TO_FRONT | Intent.FLAG_ACTIVITY_NO_ANIMATION);
        if (export) i.putExtra("export", true);
        a.startActivity(i);
        a.overridePendingTransition(0, 0);
    }
}
