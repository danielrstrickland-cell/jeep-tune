package com.strickland.jeeptune;

import android.app.Activity;
import android.content.pm.PackageManager;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowManager;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import com.strickland.jeeptune.core.Ecu;
import com.strickland.jeeptune.core.Fmt;
import com.strickland.jeeptune.core.Gate;
import com.strickland.jeeptune.core.JobStore;
import com.strickland.jeeptune.core.ReadJob;
import com.strickland.jeeptune.core.Timing;

import java.io.IOException;

/** Step 1 of the workspace: reads the engine computer's flash to a file. Read-only. */
public final class MainActivity extends Activity {
    // the theme's colours, read when the screen is built (a theme change rebuilds the screen)
    private final int PANEL = Ui.PANEL, BORDER = Ui.BORDER, TEXT = Ui.TEXT, DIM = Ui.DIM, AMBER_TX = Ui.WARN_TX, GREEN = Ui.GREEN,
            RED = Ui.RED, MUTED = Ui.MUTED, CODE_BG = Ui.CODE_BG;
    private final int uiVersion = Ui.version;
    private Shell shell;
    private boolean shownVerified;

    private final Handler ui = new Handler(Looper.getMainLooper());
    private TuneEngine eng;
    private int amount = ReadJob.FULL;
    private Timing timing = Timing.NORMAL;

    private TextView chipDongle, tvCheck1, tvCheck2, tvCheck3, ic1, ic2, ic3;
    private CheckBox charger;
    private Button bAmount1, bAmount2, bTimeN, bTimeF, bTimeX, bMain, bSave, bCompare, bExport;
    private TextView tvTitle, tvDone, tvAvg, tvRetries, tvLeft, tvSessions, tvSaved, tvMsg, tvBytes, tvLog;
    private ProgressBar bar;

    private final Runnable tick = new Runnable() {
        @Override public void run() {
            render();
            ui.postDelayed(this, 400);
        }
    };

    @Override
    protected void onCreate(Bundle b) {
        super.onCreate(b);
        eng = TuneApp.engine;
        eng.loadLatest();
        setContentView(build());
        java.util.ArrayList<String> need = new java.util.ArrayList<>();
        if (!eng.hasPermission()) need.add(android.Manifest.permission.BLUETOOTH_CONNECT);
        // Android 13+: without this the read still runs, but its notification is hidden
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(android.Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
            need.add(android.Manifest.permission.POST_NOTIFICATIONS);
        if (!need.isEmpty()) requestPermissions(need.toArray(new String[0]), 1);
        else eng.begin();
        UpdateChecker.check(this, version(), false);
    }

    @Override
    public void onRequestPermissionsResult(int code, String[] p, int[] r) {
        if (eng.hasPermission()) eng.begin();   // begin() is a no-op when already started
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (uiVersion != Ui.version) { recreate(); return; }
        shell.refresh();
        ui.post(tick);
    }
    @Override protected void onPause() { super.onPause(); ui.removeCallbacks(tick); }

    private long version() {
        try {
            android.content.pm.PackageInfo pi = getPackageManager().getPackageInfo(getPackageName(), 0);
            return Build.VERSION.SDK_INT >= 28 ? pi.getLongVersionCode() : pi.versionCode;
        } catch (PackageManager.NameNotFoundException e) {
            return 0;
        }
    }

    // ---------- building the screen ----------

    private int dp(int v) { return Ui.dp(this, v); }

    private TextView text(String s, int sp, int color, boolean bold) {
        TextView t = Ui.text(this, s, sp, color);
        if (bold) t.setTypeface(Ui.MEDIUM);
        return t;
    }

    private TextView mono(int sp, int color) {
        TextView t = text("", sp, color, false);
        t.setTypeface(Typeface.MONOSPACE);
        return t;
    }

    /** A glass card; CODE_BG gives the darker well the hex view sits in. */
    private LinearLayout col(int fill, int padH, int padV) {
        LinearLayout l = new LinearLayout(this);
        l.setOrientation(LinearLayout.VERTICAL);
        if (fill != 0) l.setBackground(Ui.shape(this, fill, BORDER, 16));
        l.setPadding(dp(padH), dp(padV), dp(padH), dp(padV));
        return l;
    }

    private LinearLayout.LayoutParams lp(int w, int h, int top) {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(w, h);
        p.topMargin = dp(top);
        return p;
    }

    private Button button(String s, int minH, int sp) {
        Button b = Ui.button(this, s);
        b.setTextSize(sp);
        b.setMinHeight(dp(minH));
        b.setMinimumHeight(dp(minH));
        return b;
    }

    /** Restyles a button only when its state changed, so the 400 ms refresh does not redraw anything that is the same. */
    private void style(Button b, boolean selected, boolean enabled) {
        String key = (selected ? "s" : "n") + (enabled ? "e" : "d");
        if (key.equals(b.getTag())) return;
        b.setTag(key);
        b.setEnabled(enabled);
        Ui.style(b, selected);
        b.setAlpha(enabled ? 1f : 0.4f);
    }

    private TextView chip(String s) {
        TextView t = Ui.pill(this, Ui.CHIP, Ui.AXIS);
        t.setText(s);
        return t;
    }

    private LinearLayout checkRow(TextView[] out, String sub) {
        LinearLayout r = new LinearLayout(this);
        r.setGravity(Gravity.CENTER_VERTICAL);
        r.setMinimumHeight(dp(44));
        TextView icon = text("○", 20, MUTED, true);
        icon.setGravity(Gravity.CENTER);
        r.addView(icon, new LinearLayout.LayoutParams(dp(30), ViewGroup.LayoutParams.WRAP_CONTENT));
        LinearLayout t = new LinearLayout(this);
        t.setOrientation(LinearLayout.VERTICAL);
        TextView title = text("", 14, TEXT, false);
        t.addView(title);
        t.addView(text(sub, 12, DIM, false));
        r.addView(t);
        out[0] = icon;
        out[1] = title;
        return r;
    }

    private View build() {
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackground(Ui.background());
        root.setPadding(dp(16), dp(8), dp(16), dp(16));
        shell = new Shell(this, Shell.READ);
        root.addView(shell.view);

        LinearLayout head = new LinearLayout(this);
        head.setGravity(Gravity.CENTER_VERTICAL);
        head.addView(Ui.title(this, "Read the engine computer", 16), new LinearLayout.LayoutParams(0, -2, 1));
        chipDongle = chip("Dongle: ...");
        head.addView(chipDongle);
        TextView c2 = chip("Chrysler SCI · 7812.5 baud");
        head.addView(c2, lp(-2, -2, 0));
        ((LinearLayout.LayoutParams) c2.getLayoutParams()).leftMargin = dp(8);
        TextView ro = Ui.pill(this, Ui.GREEN_BG, GREEN);
        ro.setText("Read only");
        head.addView(ro, lp(-2, -2, 0));
        ((LinearLayout.LayoutParams) ro.getLayoutParams()).leftMargin = dp(8);
        root.addView(head, lp(-1, -2, 12));

        LinearLayout body = new LinearLayout(this);
        root.addView(body, new LinearLayout.LayoutParams(-1, 0, 1));
        ((LinearLayout.LayoutParams) body.getLayoutParams()).topMargin = dp(12);

        // ----- left column
        LinearLayout left = new LinearLayout(this);
        left.setOrientation(LinearLayout.VERTICAL);
        ScrollView ls = new ScrollView(this);
        ls.addView(left);
        ls.setVerticalScrollBarEnabled(false);
        body.addView(ls, new LinearLayout.LayoutParams(dp(372), -1));

        LinearLayout before = col(PANEL, 16, 12);
        before.addView(text("Before you start", 15, TEXT, true));
        TextView[] o = new TextView[2];
        before.addView(checkRow(o, "Engine speed reads 0 rpm"));
        ic1 = o[0]; tvCheck1 = o[1];
        before.addView(checkRow(o, "Engine computer answering"));
        ic2 = o[0]; tvCheck2 = o[1];
        before.addView(checkRow(o, "Pauses below 12.0 V, resumes above 12.4 V"));
        ic3 = o[0]; tvCheck3 = o[1];
        tvCheck1.setText("Engine off");
        tvCheck2.setText("Key on");
        charger = new CheckBox(this);
        charger.setText("Battery charger connected\nYou confirm this one");
        charger.setTextColor(TEXT);
        charger.setTextSize(14);
        charger.setButtonTintList(android.content.res.ColorStateList.valueOf(Ui.ACC));
        charger.setMinHeight(dp(48));
        charger.setOnCheckedChangeListener((v, on) -> eng.charger = on);
        charger.setChecked(eng.charger);
        before.addView(charger);
        left.addView(before, lp(-1, -2, 0));

        LinearLayout set = col(PANEL, 16, 12);
        set.addView(text("Test settings", 15, TEXT, true));
        set.addView(text("Amount to read (from address 000000)", 12, DIM, false), lp(-2, -2, 12));
        LinearLayout r1 = new LinearLayout(this);
        bAmount1 = button("1 KB test", 44, 14);
        bAmount2 = button("Full 256 KB", 44, 14);
        bAmount1.setOnClickListener(v -> { amount = ReadJob.KB1; render(); });
        bAmount2.setOnClickListener(v -> { amount = ReadJob.FULL; render(); });
        r1.addView(bAmount1, new LinearLayout.LayoutParams(0, -2, 1));
        r1.addView(bAmount2, new LinearLayout.LayoutParams(0, -2, 1));
        ((LinearLayout.LayoutParams) bAmount2.getLayoutParams()).leftMargin = dp(8);
        set.addView(r1, lp(-1, -2, 8));
        set.addView(text("Dongle timing", 12, DIM, false), lp(-2, -2, 12));
        LinearLayout r2 = new LinearLayout(this);
        bTimeN = button("Normal 120 ms", 44, 13);
        bTimeF = button("Fast 30 ms", 44, 13);
        bTimeX = button("Faster 10 ms", 44, 13);
        bTimeN.setPadding(0, 0, 0, 0);
        bTimeF.setPadding(0, 0, 0, 0);
        bTimeX.setPadding(0, 0, 0, 0);
        bTimeN.setOnClickListener(v -> { timing = Timing.NORMAL; render(); });
        bTimeF.setOnClickListener(v -> { timing = Timing.FAST; render(); });
        bTimeX.setOnClickListener(v -> { timing = Timing.FASTER; render(); });
        r2.addView(bTimeN, new LinearLayout.LayoutParams(0, -2, 1));
        r2.addView(bTimeF, new LinearLayout.LayoutParams(0, -2, 1));
        r2.addView(bTimeX, new LinearLayout.LayoutParams(0, -2, 1));
        ((LinearLayout.LayoutParams) bTimeF.getLayoutParams()).leftMargin = dp(8);
        ((LinearLayout.LayoutParams) bTimeX.getLayoutParams()).leftMargin = dp(8);
        set.addView(r2, lp(-1, -2, 8));
        left.addView(set, lp(-1, -2, 12));

        bMain = button("Start", 52, 16);
        bMain.setOnClickListener(v -> onMain());
        left.addView(bMain, lp(-1, -2, 12));
        TextView note = text("Sends only flash-read requests (26). Nothing is written. Safe to stop any time: key off or close the app, "
                + "and it picks up where it left off. Keeps reading with the screen off or the app closed (see the notification). "
                + "Pauses if the battery drops below 12.0 V and carries on above 12.4 V. Stops on its own if the engine starts "
                + "or 5 reads in a row get no answer.", 12, DIM, false);
        left.addView(note, lp(-1, -2, 12));

        // ----- right column
        LinearLayout right = new LinearLayout(this);
        right.setOrientation(LinearLayout.VERTICAL);
        ScrollView rs = new ScrollView(this);
        rs.addView(right);
        LinearLayout.LayoutParams rlp = new LinearLayout.LayoutParams(0, -1, 1);
        rlp.leftMargin = dp(12);
        rs.setVerticalScrollBarEnabled(false);
        body.addView(rs, rlp);

        LinearLayout prog = col(PANEL, 16, 12);
        LinearLayout top = new LinearLayout(this);
        tvTitle = text("", 15, TEXT, true);
        tvDone = text("", 14, Ui.AXIS, false);
        top.addView(tvTitle, new LinearLayout.LayoutParams(0, -2, 1));
        top.addView(tvDone);
        prog.addView(top);
        bar = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        bar.setMax(1000);
        bar.setProgressTintList(android.content.res.ColorStateList.valueOf(Ui.ACC));
        bar.setProgressBackgroundTintList(android.content.res.ColorStateList.valueOf(Ui.MUTED));
        prog.addView(bar, lp(-1, dp(12), 12));
        LinearLayout stats = new LinearLayout(this);
        tvAvg = stat(stats, "Avg per read");
        tvRetries = stat(stats, "Retries");
        tvLeft = stat(stats, "Time left at this speed");
        tvLeft.setTextColor(Ui.ACC_TX);
        tvSessions = stat(stats, "Sessions so far");
        prog.addView(stats, lp(-1, -2, 12));
        tvSaved = text("", 13, Ui.AXIS, false);
        prog.addView(tvSaved, lp(-1, -2, 12));
        tvMsg = text("", 14, AMBER_TX, true);
        prog.addView(tvMsg, lp(-1, -2, 8));
        right.addView(prog, lp(-1, -2, 0));

        LinearLayout hex = col(CODE_BG, 16, 12);
        hex.addView(text("Flash bytes as they come in (-- = not read yet)", 12, DIM, false));
        tvBytes = mono(13, TEXT);
        hex.addView(tvBytes, lp(-1, -2, 8));
        right.addView(hex, lp(-1, -2, 12));

        LinearLayout log = col(PANEL, 16, 12);
        log.addView(text("Log (saved with the file)", 12, DIM, false));
        tvLog = mono(12, Ui.AXIS);
        log.addView(tvLog, lp(-1, -2, 4));
        right.addView(log, lp(-1, -2, 12));

        LinearLayout acts = new LinearLayout(this);
        acts.setGravity(Gravity.CENTER_VERTICAL);
        bSave = button("Save .bin + log", 48, 15);
        bCompare = button("Read again and compare", 48, 15);
        bSave.setOnClickListener(v -> onSave());
        bCompare.setOnClickListener(v -> onCompare());
        bExport = button("Export verified copy", 48, 15);
        bExport.setOnClickListener(v -> onExport());
        bExport.setVisibility(View.GONE);
        acts.addView(bSave);
        acts.addView(bCompare, lp(-2, -2, 0));
        ((LinearLayout.LayoutParams) bCompare.getLayoutParams()).leftMargin = dp(12);
        acts.addView(bExport, lp(-2, -2, 0));
        ((LinearLayout.LayoutParams) bExport.getLayoutParams()).leftMargin = dp(12);
        TextView hint = text("Two matching full reads = a verified copy.", 13, DIM, false);
        acts.addView(hint, lp(-2, -2, 0));
        ((LinearLayout.LayoutParams) hint.getLayoutParams()).leftMargin = dp(12);
        right.addView(acts, lp(-1, -2, 12));
        Fit.apply(root);
        return root;
    }

    private TextView stat(LinearLayout row, String label) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        c.addView(text(label, 12, DIM, false));
        TextView v = text("--", 20, TEXT, true);
        c.addView(v);
        row.addView(c, new LinearLayout.LayoutParams(0, -2, 1));
        return v;
    }

    // ---------- actions ----------

    private void onMain() {
        ReadJob j = eng.job;
        if (eng.running) { eng.pause(); return; }
        try {
            if (j == null || j.complete()) j = eng.store.create(amount, timing, null);
            j.timing = timing;
            String why = eng.start(j);
            if (why != null) Toast.makeText(this, why, Toast.LENGTH_LONG).show();
            else ReadService.launch(this);
        } catch (IOException e) {
            Toast.makeText(this, "Cannot create the job: " + e.getMessage(), Toast.LENGTH_LONG).show();
        }
    }

    private void onCompare() {
        ReadJob j = eng.job;
        if (j == null || !j.complete() || eng.running) return;
        String why = Gate.blocker(eng.connected, eng.check, eng.charger);
        if (why != null) { Toast.makeText(this, why, Toast.LENGTH_LONG).show(); return; }
        try {
            ReadJob second = eng.store.create(j.size, timing, j.compareTo.isEmpty() ? j.id : j.compareTo);
            if (eng.start(second) == null) ReadService.launch(this);
        } catch (IOException e) {
            Toast.makeText(this, "Cannot create the job: " + e.getMessage(), Toast.LENGTH_LONG).show();
        }
    }

    private void onSave() {
        final ReadJob j = eng.job;
        if (j == null) return;
        new Thread(() -> {
            String m;
            boolean ok = false;
            try { m = Saver.save(getApplicationContext(), j, eng.store); ok = true; } catch (IOException e) { m = "Save failed: " + e.getMessage(); }
            final String msg = m;
            final boolean done = ok;
            ui.post(() -> {
                Toast.makeText(this, msg, Toast.LENGTH_LONG).show();
                if (done) startActivity(Saver.shareIntent(j));
            });
        }, "saver").start();
    }

    private void onExport() {
        final ReadJob j = eng.job;
        if (j == null || j.verifiedOf.isEmpty() || eng.running) return;
        new Thread(() -> {
            try {
                final android.content.Intent send = Saver.exportIntent(j);
                ui.post(() -> startActivity(send));
            } catch (IOException e) {
                ui.post(() -> Toast.makeText(this, "Export failed: " + e.getMessage(), Toast.LENGTH_LONG).show());
            }
        }, "export").start();
    }

    // ---------- drawing the state ----------

    private void mark(TextView icon, int state) {
        icon.setText(state > 0 ? "✓" : state < 0 ? "✕" : "○");
        icon.setTextColor(state > 0 ? GREEN : state < 0 ? RED : MUTED);
    }

    private void render() {
        boolean running = eng.running;
        ReadJob j = eng.job;
        Ecu.Check c = eng.check;
        chipDongle.setText("Dongle: " + eng.linkStatus);
        boolean have = c != null && c.answering;
        mark(ic1, !have ? 0 : c.rpm == 0 ? 1 : -1);
        mark(ic2, have ? 1 : 0);
        mark(ic3, !have ? 0 : c.volts >= Gate.MIN_VOLTS ? 1 : -1);
        tvCheck3.setText(have ? String.format("Battery %.1f V", c.volts) : "Battery -- V");
        if (have && c.rpm > 0) tvCheck1.setText("Engine off (reads " + c.rpm + " rpm)"); else tvCheck1.setText("Engine off");

        boolean locked = running || (j != null && !j.complete());
        int amt = locked && j != null ? j.size : amount;
        style(bAmount1, amt == ReadJob.KB1, !locked);
        style(bAmount2, amt == ReadJob.FULL, !locked);
        style(bTimeN, timing == Timing.NORMAL, !running);
        style(bTimeF, timing == Timing.FAST, !running);
        style(bTimeX, timing == Timing.FASTER, !running);

        boolean canStart = Gate.blocker(eng.connected, c, eng.charger) == null;
        bMain.setText(running ? "Pause & save" : (j != null && !j.complete() && j.next > 0) ? "Resume" : "Start");
        boolean go = running || canStart;
        if (!Boolean.valueOf(go).equals(bMain.getTag())) {
            bMain.setTag(go);
            bMain.setEnabled(go);
            if (go) Ui.primary(bMain); else Ui.style(bMain, false);
            bMain.setAlpha(go ? 1f : 0.4f);
        }

        byte[] view = j != null ? j.data : new byte[16 * 9];
        int next = j != null ? j.next : 0;
        int size = j != null ? j.size : amount;
        if (j == null) {
            tvTitle.setText((amount == ReadJob.FULL ? "Full read 000000 – 03FFFF" : "1 KB test 000000 – 0003FF") + " · not started");
        } else {
            String kind = j.size == ReadJob.FULL ? "Full read 000000 – 03FFFF" : "1 KB test 000000 – 0003FF";
            tvTitle.setText(kind + (!j.compareTo.isEmpty() ? " · second read" : "") + (j.sessions > 1 ? " · resumed" : ""));
        }
        tvDone.setText(Fmt.count(next) + " of " + Fmt.count(size) + " bytes · " + Fmt.percent(next, size) + "%");
        bar.setProgress(size == 0 ? 0 : (int) (next * 1000L / size));
        long avg = j == null ? 0 : j.avgMs();
        tvAvg.setText(avg > 0 ? avg + " ms" : "--");
        tvRetries.setText(String.valueOf(j == null ? 0 : j.retries));
        tvLeft.setText(j == null || j.complete() ? "--" : Fmt.timeLeft(size - next, avg));
        tvSessions.setText(String.valueOf(j == null ? 0 : j.sessions));
        StringBuilder s = new StringBuilder("Saved on the tablet every 64 bytes");
        if (j != null && j.lastSaveMs > 0) s.append(" · last save ").append(Fmt.ago(System.currentTimeMillis() - j.lastSaveMs));
        if (j != null && !j.resumeCheck.isEmpty()) s.append(" · resume check ").append(j.resumeCheck);
        tvSaved.setText(s.toString());

        String msg = eng.message;
        JobStore.Compared cmp = eng.compared;
        if (j != null && !j.verifiedOf.isEmpty()) {
            msg = "Verified copy";
            tvMsg.setTextColor(GREEN);
        } else {
            tvMsg.setTextColor(AMBER_TX);
            if (cmp != null && cmp.error == null && !cmp.verified) {
                StringBuilder m = new StringBuilder("Reads differ: " + Fmt.count(cmp.mismatches) + " bytes. First at");
                for (int a : cmp.first) m.append(String.format(" %06X", a));
                msg = m.toString();
            }
        }
        if (running) {
            double v = eng.liveVolts();
            String vs = v >= 0 ? String.format("%.1f V", v) : "-- V";
            if (eng.lowBatteryPause()) {
                msg = "Paused \u2014 low battery (" + vs + "). Carries on above 12.4 V.";
                tvMsg.setTextColor(RED);
            } else if (v >= 0) {
                msg = "Battery " + vs;
            }
        }
        tvMsg.setText(msg == null ? "" : msg);
        tvMsg.setVisibility(msg == null || msg.isEmpty() ? View.GONE : View.VISIBLE);

        tvBytes.setText(Fmt.rows(view, next, 9));
        String[] lines = j == null ? new String[0] : j.recentLog();
        tvLog.setText(lines.length == 0 ? "-" : android.text.TextUtils.join("\n", lines));

        boolean done = j != null && j.complete() && !running;
        style(bSave, false, j != null && !running && new java.io.File(j.dir, "log.txt").exists());
        style(bCompare, false, done && canStart);
        boolean verified = j != null && !j.verifiedOf.isEmpty() && !running;
        if (verified != shownVerified) { shownVerified = verified; shell.refresh(); }
        shell.file(j == null ? "no read yet" : j.id);
        bExport.setVisibility(verified ? View.VISIBLE : View.GONE);
        if (verified) style(bExport, false, true);
        if (running) getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        else getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
    }
}
