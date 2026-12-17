package com.strickland.jeeptune;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Intent;
import android.database.Cursor;
import android.graphics.Typeface;
import android.net.Uri;
import android.os.Handler;
import android.os.Looper;
import android.provider.OpenableColumns;
import android.view.Gravity;
import android.view.View;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import com.strickland.jeeptune.core.CalDef;
import com.strickland.jeeptune.core.CalImage;
import com.strickland.jeeptune.core.Risk;
import com.strickland.jeeptune.core.SimDyno;
import com.strickland.jeeptune.core.SimLog;
import com.strickland.jeeptune.core.SimModel;
import com.strickland.jeeptune.core.SimReplay;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

/**
 * Simulate: tests the editor's working copy against stock before anything is flashed. Left: what a real drive log
 * says about the edit. Right: an estimated dyno and the map of where the drive ran. It reads the editor's saved
 * session (files/editor/base.bin and work.bin) and a Jeep Dash drive log; it never talks to the dongle or the
 * engine computer and never changes a file. Everything estimated is tagged "est." (see SimModel).
 */
public final class SimActivity extends Activity {
    private static final int REQ_LOG = 1;
    // the theme's colours, read when the screen is built (a theme change rebuilds the screen)
    private final int PANEL = Ui.PANEL, BORDER = Ui.BORDER, TEXT = Ui.TEXT, DIM = Ui.DIM, AMBER_BG = Ui.WARN_BG, AMBER_TX = Ui.WARN_TX,
            GREEN = Ui.GREEN, RED_BG = Ui.RED_BG, RED_TX = Ui.RED_TX, GREEN_BG = Ui.GREEN_BG;
    private final int uiVersion = Ui.version;
    private Shell shell;

    private final Handler main = new Handler(Looper.getMainLooper());
    private CalDef def;
    private CalImage base, cur;
    private String fileName = "", logName = "";
    private SimReplay replay;
    private SimDyno dyno;
    private boolean showEstimates;
    private long sessionStamp = Long.MIN_VALUE;

    private TextView tvFile, pillRisk, tvLog, tvCell;
    private TextView[] statBig = new TextView[4], statSmall = new TextView[4];
    private LinearLayout flagBox;
    private SimChartView chart;
    private SimMapView map;

    @Override
    protected void onCreate(android.os.Bundle b) {
        super.onCreate(b);
        try (InputStream in = getAssets().open("defs/56041519.json")) {
            def = CalDef.parse(new String(readAll(in, 1 << 20), StandardCharsets.UTF_8));
        } catch (IOException | RuntimeException e) {
            Toast.makeText(this, "Cannot read the table definitions: " + e.getMessage(), Toast.LENGTH_LONG).show();
            finish();
            return;
        }
        setContentView(build());
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (def == null) return;
        if (uiVersion != Ui.version) { recreate(); return; }
        shell.refresh();
        File fw = new File(editorDir(), "work.bin");
        long stamp = fw.exists() ? fw.lastModified() * 31 + fw.length() : -1;
        if (stamp != sessionStamp || base == null) {       // first open, or the edit changed while we were away
            sessionStamp = stamp;
            replay = null;
            loadSession();
            loadSavedLog();
        }
        refresh();
    }

    private File editorDir() { return new File(getFilesDir(), "editor"); }

    private File simDir() {
        File d = new File(getFilesDir(), "sim");
        d.mkdirs();
        return d;
    }

    /** Picks up the editor's stock copy and working copy. The dyno needs only these two. */
    private void loadSession() {
        File fb = new File(editorDir(), "base.bin"), fw = new File(editorDir(), "work.bin"), fn = new File(editorDir(), "name.txt");
        base = cur = null;
        dyno = null;
        if (!fb.exists() || !fw.exists()) return;
        try {
            base = new CalImage(Files.readAllBytes(fb.toPath()), def);
            cur = new CalImage(Files.readAllBytes(fw.toPath()), def);
            fileName = fn.exists() ? new String(Files.readAllBytes(fn.toPath()), StandardCharsets.UTF_8) : "saved edit";
            dyno = SimDyno.run(base, cur);
        } catch (IOException | RuntimeException e) {
            base = cur = null;
            Toast.makeText(this, "Could not read the editor's files: " + e.getMessage(), Toast.LENGTH_LONG).show();
        }
    }

    /** Replays the last log again (kept as a private copy), so coming back from the editor shows the new edit at once. */
    private void loadSavedLog() {
        File f = new File(simDir(), "log.csv"), n = new File(simDir(), "log-name.txt");
        if (base == null || !f.exists()) return;
        try {
            String name = n.exists() ? new String(Files.readAllBytes(n.toPath()), StandardCharsets.UTF_8) : "last log";
            runLog(Files.readAllBytes(f.toPath()), name, false);
        } catch (IOException ignored) { }
    }

    private void runLog(final byte[] bytes, final String name, final boolean keep) {
        if (base == null) return;
        final CalImage b0 = base, c0 = cur;
        tvLog.setText("Reading " + name + "…");
        new Thread(() -> {
            SimReplay r = null;
            String err = null;
            try {
                r = SimReplay.run(b0, c0, SimLog.parse(new String(bytes, StandardCharsets.UTF_8)));
                if (!r.ok()) err = r.error;
                else if (keep) {
                    Files.write(new File(simDir(), "log.csv").toPath(), bytes);
                    Files.write(new File(simDir(), "log-name.txt").toPath(), name.getBytes(StandardCharsets.UTF_8));
                }
            } catch (IOException | RuntimeException e) {
                err = e.getMessage();
            }
            final SimReplay fr = err == null ? r : null;
            final String fe = err;
            main.post(() -> {
                if (isFinishing() || b0 != base) return;
                if (fe != null) Toast.makeText(this, "Could not use that log: " + fe, Toast.LENGTH_LONG).show();
                replay = fr;
                logName = fr == null ? "" : name;
                refresh();
            });
        }, "sim-replay").start();
    }

    // ---------- screen ----------

    private int dp(int v) { return Ui.dp(this, v); }
    private android.graphics.drawable.GradientDrawable shape(int fill, int stroke, int radius) { return Ui.shape(this, fill, stroke, radius); }
    private TextView text(String s, int sp, int color) { return Ui.text(this, s, sp, color); }
    private TextView pill(int bg, int fg) { return Ui.pill(this, bg, fg); }
    private Button button(String s) { return Ui.button(this, s); }
    private LinearLayout card() { return Ui.card(this); }

    private LinearLayout.LayoutParams lp(int w, int h, int left, int top) {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(w, h);
        p.leftMargin = dp(left);
        p.topMargin = dp(top);
        return p;
    }

    private TextView title(String s) { return Ui.title(this, s, 15); }

    private View build() {
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackground(Ui.background());
        root.setPadding(dp(16), dp(8), dp(16), dp(16));
        shell = new Shell(this, Shell.SIMULATE);
        root.addView(shell.view);

        LinearLayout head = new LinearLayout(this);
        head.setGravity(Gravity.CENTER_VERTICAL);
        tvFile = text("", 13, DIM);
        tvFile.setSingleLine(true);
        tvFile.setEllipsize(android.text.TextUtils.TruncateAt.END);
        head.addView(tvFile, new LinearLayout.LayoutParams(0, -2, 1));
        pillRisk = pill(RED_BG, RED_TX);
        head.addView(pillRisk, lp(-2, -2, 8, 0));
        TextView safe = pill(GREEN_BG, GREEN);
        safe.setText("Nothing is sent to the Jeep");
        head.addView(safe, lp(-2, -2, 8, 0));
        Button log = button("Drive log");
        log.setOnClickListener(v -> pickLog());
        head.addView(log, lp(-2, -2, 8, 0));
        Button fuel = button("Fuel helper");
        fuel.setOnClickListener(v -> startActivity(new Intent(this, FuelHelperActivity.class)));
        head.addView(fuel, lp(-2, -2, 8, 0));
        Button fromDash = button("From Jeep Dash");
        fromDash.setOnClickListener(v -> pickFromDash());
        head.addView(fromDash, lp(-2, -2, 8, 0));
        root.addView(head, lp(-1, -2, 0, 12));

        LinearLayout body = new LinearLayout(this);
        // Left: what the drive says.
        ScrollView sv = new ScrollView(this);
        sv.setBackground(Ui.glass(this));
        LinearLayout left = new LinearLayout(this);
        left.setOrientation(LinearLayout.VERTICAL);
        left.setPadding(dp(16), dp(12), dp(16), dp(12));
        left.addView(title("What this drive says"));
        tvLog = text("", 13, DIM);
        left.addView(tvLog, lp(-1, -2, 0, 2));
        flagBox = new LinearLayout(this);
        flagBox.setOrientation(LinearLayout.VERTICAL);
        left.addView(flagBox, lp(-1, -2, 0, 0));
        sv.addView(left);
        body.addView(sv, new LinearLayout.LayoutParams(0, -1, 1));

        // Right: dyno over drive map.
        LinearLayout right = new LinearLayout(this);
        right.setOrientation(LinearLayout.VERTICAL);
        LinearLayout dc = card();
        LinearLayout dh = new LinearLayout(this);
        dh.setGravity(Gravity.CENTER_VERTICAL);
        dh.addView(title("Virtual dyno"));
        TextView est = pill(AMBER_BG, AMBER_TX);
        est.setText("estimated");
        dh.addView(est, lp(-2, -2, 8, 0));
        dc.addView(dh);
        LinearLayout stats = new LinearLayout(this);
        String[] names = {"Peak torque (est.)", "Peak power (est.)", "0-60 (est.)", "Biggest change (est.)"};
        for (int i = 0; i < 4; i++) {
            LinearLayout s = new LinearLayout(this);
            s.setOrientation(LinearLayout.VERTICAL);
            s.addView(text(names[i], 12, DIM));
            statBig[i] = text("", 19, TEXT);
            statBig[i].setTypeface(Typeface.DEFAULT_BOLD);
            statBig[i].setFontFeatureSettings("tnum");
            s.addView(statBig[i]);
            statSmall[i] = text("", 12, DIM);
            s.addView(statSmall[i]);
            stats.addView(s, lp(-2, -2, i == 0 ? 0 : 20, 4));
        }
        dc.addView(stats);
        chart = new SimChartView(this);
        dc.addView(chart, new LinearLayout.LayoutParams(-1, 0, 1));
        right.addView(dc, new LinearLayout.LayoutParams(-1, 0, 1));

        LinearLayout mc = card();
        mc.addView(title("Where you drove, and what changes there"));
        map = new SimMapView(this);
        map.setListener((r, c) -> tvCell.setText(replay == null ? "" : replay.cellLine(r, c)));
        mc.addView(map, new LinearLayout.LayoutParams(-1, 0, 1));
        tvCell = text("", 12, DIM);
        tvCell.setSingleLine(true);
        tvCell.setEllipsize(android.text.TextUtils.TruncateAt.END);
        mc.addView(tvCell, lp(-1, -2, 0, 4));
        LinearLayout.LayoutParams mlp = new LinearLayout.LayoutParams(-1, 0, 1.15f);
        mlp.topMargin = dp(12);
        right.addView(mc, mlp);
        LinearLayout.LayoutParams rlp = new LinearLayout.LayoutParams(0, -1, 2);
        rlp.leftMargin = dp(12);
        body.addView(right, rlp);

        LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(-1, 0, 1);
        blp.topMargin = dp(12);
        root.addView(body, blp);
        Fit.apply(root);
        return root;
    }

    private static final String LEGEND = "Grey = time spent  ·  amber outline = edited cell  ·  red = timing added  ·  blue = fuel removed  ·  green = fuel added. Rows rpm, columns MAP kPa. Tap a cell.";

    private void addFlag(Risk.Level level, boolean estimated, String s) {
        boolean danger = level == Risk.Level.DANGER, caution = level == Risk.Level.CAUTION;
        TextView t = text((danger ? "Danger  ·  " : caution ? "Caution  ·  " : "") + (estimated ? "est.  ·  " : "") + s, 13,
                danger ? RED_TX : caution ? AMBER_TX : TEXT);
        t.setBackground(danger ? shape(RED_BG, 0, 12) : caution ? shape(AMBER_BG, 0, 12) : shape(PANEL, BORDER, 12));
        t.setPadding(dp(12), dp(8), dp(12), dp(8));
        flagBox.addView(t, lp(-1, -2, 0, 8));
    }

    private void refresh() {
        flagBox.removeAllViews();
        if (base == null) {
            tvFile.setText("");
            shell.file("no edit open");
            shell.sub(Shell.SIMULATE, "Needs an edit first");
            pillRisk.setVisibility(View.GONE);
            tvLog.setText("No edit in progress. Open a .bin under Tables, Edit first, then come back here.");
            chart.setDyno(null);
            map.setReplay(null);
            tvCell.setText("");
            for (int i = 0; i < 4; i++) { statBig[i].setText("–"); statSmall[i].setText(""); }
            return;
        }
        tvFile.setText(fileName + "  ·  edited vs stock");
        shell.file("working copy of " + fileName);
        shell.sub(Shell.SIMULATE, replay == null ? "Needs a drive log" : logName);
        List<SimReplay.Flag> flags = new ArrayList<>();
        if (replay != null) flags.addAll(replay.flags);
        if (dyno != null) flags.addAll(dyno.notes());
        int danger = 0, caution = 0;
        for (SimReplay.Flag f : flags) { if (f.level == Risk.Level.DANGER) danger++; else if (f.level == Risk.Level.CAUTION) caution++; }
        if (danger + caution == 0) pillRisk.setVisibility(View.GONE);
        else {
            pillRisk.setVisibility(View.VISIBLE);
            pillRisk.setText(danger > 0 ? danger + " danger" : caution + (caution == 1 ? " caution" : " cautions"));
            pillRisk.setBackground(danger > 0 ? shape(RED_BG, 0, 14) : shape(AMBER_BG, 0, 14));
            pillRisk.setTextColor(danger > 0 ? RED_TX : AMBER_TX);
        }
        if (replay == null) {
            tvLog.setText("No drive log loaded. Tap Drive log and pick a Jeep Dash drive CSV to see what this edit does on a real drive. The dyno on the right needs no log.");
            tvCell.setText("");
        } else {
            StringBuilder sb = new StringBuilder(logName).append("  ·  ").append(SimReplay.dur(replay.runSeconds)).append(" running  ·  ")
                    .append(SimReplay.dur(replay.changedSeconds)).append(" where the edit changes fuel or timing");
            if (replay.fuelFitN >= 50) sb.append(String.format(Locale.US, "  ·  check: stock fuel table matches logged pulse width within %.0f%% (median)", replay.fuelFitPct));
            if (replay.sparkFitN >= 50) sb.append(String.format(Locale.US, ", stock spark table within %.1f deg of logged timing", replay.sparkFitDeg));
            tvLog.setText(sb);
            tvCell.setText(LEGEND);
        }
        for (SimReplay.Flag f : flags) addFlag(f.level, f.estimated, f.text);
        TextView est = text("", 13, DIM);
        StringBuilder eb = new StringBuilder("Estimates used");
        if (showEstimates) for (String l : SimModel.lines()) eb.append("\n\n").append(l);
        else eb.append("  ·  factory rating, full-throttle air/fuel, best timing, trim limit, vehicle weight. Tap to show all.");
        est.setText(eb);
        est.setBackground(shape(PANEL, BORDER, 12));
        est.setPadding(dp(12), dp(8), dp(12), dp(8));
        est.setOnClickListener(v -> { showEstimates = !showEstimates; refresh(); });
        flagBox.addView(est, lp(-1, -2, 0, 8));

        chart.setDyno(dyno);
        map.setReplay(replay);
        if (dyno != null && dyno.ok()) {
            statBig[0].setText(String.format(Locale.US, "%.0f → %.0f lb-ft", dyno.peakTqStock, dyno.peakTqCur));
            statSmall[0].setText(String.format(Locale.US, "at %.0f rpm", dyno.peakTqRpmCur));
            statBig[1].setText(String.format(Locale.US, "%.0f → %.0f hp", dyno.peakHpStock, dyno.peakHpCur));
            statSmall[1].setText(String.format(Locale.US, "at %.0f rpm", dyno.peakHpRpmCur));
            statBig[2].setText(String.format(Locale.US, "%.1f → %.1f s", dyno.zeroSixtyStock, dyno.zeroSixtyCur));
            statSmall[2].setText("full throttle, flat road");
            boolean gain = dyno.maxGainTq >= 0.5, loss = dyno.maxLossTq <= -0.5;
            statBig[3].setText(!gain && !loss ? "none" : (gain ? String.format(Locale.US, "+%.0f", dyno.maxGainTq) : "")
                    + (gain && loss ? " / " : "") + (loss ? String.format(Locale.US, "%.0f", dyno.maxLossTq) : "") + " lb-ft");
            statSmall[3].setText(!gain && !loss ? "full-throttle cells unchanged" : "at " + (gain ? String.format(Locale.US, "%.0f", dyno.maxGainRpm) : "")
                    + (gain && loss ? " / " : "") + (loss ? String.format(Locale.US, "%.0f", dyno.maxLossRpm) : "") + " rpm");
        } else {
            for (int i = 0; i < 4; i++) { statBig[i].setText("–"); statSmall[i].setText(""); }
            if (dyno != null) statSmall[0].setText(dyno.error);
        }
    }

    // ---------- drive log ----------

    private void pickLog() {
        if (base == null) {
            new AlertDialog.Builder(this).setTitle("No edit in progress").setMessage("Open a .bin in the table editor first.").setPositiveButton("OK", null).show();
            return;
        }
        Intent i = new Intent(Intent.ACTION_OPEN_DOCUMENT);
        i.addCategory(Intent.CATEGORY_OPENABLE);
        i.setType("*/*");
        startActivityForResult(i, REQ_LOG);
    }

    private static final Uri DASH_LOGS = Uri.parse("content://com.strickland.jeepdash.logs/logs");

    /** Lists the drive and tune logs Jeep Dash shares (read only, newest first) and replays the one picked. */
    private void pickFromDash() {
        if (base == null) {
            new AlertDialog.Builder(this).setTitle("No edit in progress").setMessage("Open a .bin in the table editor first.").setPositiveButton("OK", null).show();
            return;
        }
        final List<String> ids = new ArrayList<>(), names = new ArrayList<>();
        String err = null;
        try (Cursor c = getContentResolver().query(DASH_LOGS, null, null, null, null)) {
            if (c == null) err = "Jeep Dash is not installed on this tablet.";
            else while (c.moveToNext() && ids.size() < 60) {
                ids.add(c.getString(0));
                String when = new java.text.SimpleDateFormat("MMM d, h:mm a", Locale.US).format(new java.util.Date(c.getLong(3)));
                names.add(c.getString(1) + "\n" + when + " \u00b7 " + Math.max(1, c.getLong(2) / 1024) + " KB");
            }
        } catch (RuntimeException e) {
            err = "Could not reach Jeep Dash (" + e.getClass().getSimpleName() + "). Install or update it and try again.";
        }
        if (err != null || ids.isEmpty()) {
            new AlertDialog.Builder(this).setTitle("Jeep Dash logs").setMessage(err != null ? err : "Jeep Dash has no drive or tune logs yet. Record one there first.")
                    .setPositiveButton("OK", null).show();
            return;
        }
        new AlertDialog.Builder(this).setTitle("Pick a Jeep Dash log")
                .setItems(names.toArray(new String[0]), (d, which) -> {
                    String name = names.get(which);
                    name = name.substring(0, name.indexOf('\n'));
                    final String fname = name;
                    try (InputStream in = getContentResolver().openInputStream(Uri.parse("content://com.strickland.jeepdash.logs/log/" + ids.get(which)))) {
                        if (in == null) throw new IOException("cannot open the file");
                        runLog(readAll(in, 64 << 20), fname, true);
                    } catch (IOException | RuntimeException e) {
                        Toast.makeText(this, "Cannot read it: " + e.getMessage(), Toast.LENGTH_LONG).show();
                    }
                })
                .setNegativeButton("Cancel", null).show();
    }

    @Override
    protected void onActivityResult(int req, int res, Intent data) {
        super.onActivityResult(req, res, data);
        if (req != REQ_LOG || res != RESULT_OK || data == null || data.getData() == null) return;
        Uri uri = data.getData();
        try (InputStream in = getContentResolver().openInputStream(uri)) {
            if (in == null) throw new IOException("cannot open the file");
            byte[] bytes = readAll(in, 64 << 20);
            runLog(bytes, displayName(uri), true);
        } catch (IOException e) {
            Toast.makeText(this, "Cannot read it: " + e.getMessage(), Toast.LENGTH_LONG).show();
        }
    }

    private static byte[] readAll(InputStream in, int max) throws IOException {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        byte[] buf = new byte[16384];
        int n;
        while ((n = in.read(buf)) > 0) {
            out.write(buf, 0, n);
            if (out.size() > max) throw new IOException("file is too large");
        }
        return out.toByteArray();
    }

    private String displayName(Uri uri) {
        try (Cursor c = getContentResolver().query(uri, new String[]{OpenableColumns.DISPLAY_NAME}, null, null, null)) {
            if (c != null && c.moveToFirst()) return c.getString(0);
        } catch (RuntimeException ignored) { }
        String p = uri.getLastPathSegment();
        return p == null ? "log" : p;
    }
}
