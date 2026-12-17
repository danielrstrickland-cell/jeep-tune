package com.strickland.jeeptune;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Intent;
import android.database.Cursor;
import android.net.Uri;
import android.os.Handler;
import android.os.Looper;
import android.provider.OpenableColumns;
import android.view.Gravity;
import android.view.View;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import com.strickland.jeeptune.core.CalDef;
import com.strickland.jeeptune.core.CalEdit;
import com.strickland.jeeptune.core.FuelHelper;
import com.strickland.jeeptune.core.Risk;
import com.strickland.jeeptune.core.SimLog;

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
 * Fuel helper: reads a real Jeep Dash drive log and proposes Fuel A / B corrections cell by cell from the computer's
 * own fuel trims (idle and cruise, closed loop only). You tick the cells you accept and apply them to the editor's
 * working copy, where they can be undone like any edit. Nothing is sent to the engine computer.
 */
public final class FuelHelperActivity extends Activity {
    private static final int REQ_LOG = 1;
    private final Handler main = new Handler(Looper.getMainLooper());
    private CalDef def;
    private byte[] baseBytes;
    private CalEdit edit;
    private FuelHelper.Result result;
    private final List<CheckBox> boxes = new ArrayList<>();
    private LinearLayout list;
    private TextView tvStatus;
    private Button bApply;
    private String logName = "";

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
        loadSession();
        loadSavedLog();
    }

    private File editorDir() { return new File(getFilesDir(), "editor"); }

    private File simDir() {
        File d = new File(getFilesDir(), "sim");
        d.mkdirs();
        return d;
    }

    private void loadSession() {
        File fb = new File(editorDir(), "base.bin"), fw = new File(editorDir(), "work.bin");
        edit = null;
        if (!fb.exists() || !fw.exists()) return;
        try {
            baseBytes = Files.readAllBytes(fb.toPath());
            edit = CalEdit.resume(baseBytes, Files.readAllBytes(fw.toPath()), def);
        } catch (IOException | RuntimeException e) {
            edit = null;
            Toast.makeText(this, "Could not read the editor's files: " + e.getMessage(), Toast.LENGTH_LONG).show();
        }
    }

    private void loadSavedLog() {
        File f = new File(simDir(), "log.csv"), n = new File(simDir(), "log-name.txt");
        if (edit == null || !f.exists()) return;
        try {
            String name = n.exists() ? new String(Files.readAllBytes(n.toPath()), StandardCharsets.UTF_8) : "last log";
            analyze(Files.readAllBytes(f.toPath()), name, false);
        } catch (IOException ignored) { }
    }

    private void analyze(final byte[] bytes, final String name, final boolean keep) {
        if (edit == null) return;
        final CalEdit e0 = edit;
        tvStatus.setText("Reading " + name + "…");
        new Thread(() -> {
            FuelHelper.Result r = null;
            String err = null;
            try {
                r = FuelHelper.analyze(e0.image(), SimLog.parse(new String(bytes, StandardCharsets.UTF_8)));
                if (!r.ok()) err = r.error;
                else if (keep) {
                    Files.write(new File(simDir(), "log.csv").toPath(), bytes);
                    Files.write(new File(simDir(), "log-name.txt").toPath(), name.getBytes(StandardCharsets.UTF_8));
                }
            } catch (IOException | RuntimeException x) {
                err = x.getMessage();
            }
            final FuelHelper.Result fr = err == null ? r : null;
            final String fe = err;
            main.post(() -> {
                if (isFinishing()) return;
                if (fe != null) Toast.makeText(this, "Could not use that log: " + fe, Toast.LENGTH_LONG).show();
                result = fr;
                logName = fr == null ? "" : name;
                show();
            });
        }, "fuel-helper").start();
    }

    // ---------- screen ----------

    private int dp(int v) { return Ui.dp(this, v); }

    private LinearLayout.LayoutParams lp(int w, int h, int left, int top) {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(w, h);
        p.leftMargin = dp(left);
        p.topMargin = dp(top);
        return p;
    }

    private View build() {
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackground(Ui.background());
        root.setPadding(dp(16), dp(8), dp(16), dp(16));
        Shell shell = new Shell(this, Shell.SIMULATE);
        root.addView(shell.view);

        LinearLayout head = new LinearLayout(this);
        head.setGravity(Gravity.CENTER_VERTICAL);
        head.addView(Ui.title(this, "Fuel helper: idle and cruise from your trims", 15), new LinearLayout.LayoutParams(0, -2, 1));
        TextView safe = Ui.pill(this, Ui.GREEN_BG, Ui.GREEN);
        safe.setText("Nothing is sent to the Jeep");
        head.addView(safe, lp(-2, -2, 8, 0));
        Button log = Ui.button(this, "Drive log");
        log.setOnClickListener(v -> pickLog());
        head.addView(log, lp(-2, -2, 8, 0));
        root.addView(head, lp(-1, -2, 0, 12));

        tvStatus = Ui.text(this, "", 13, Ui.DIM);
        root.addView(tvStatus, lp(-1, -2, 0, 6));

        ScrollView sv = new ScrollView(this);
        sv.setBackground(Ui.glass(this));
        list = new LinearLayout(this);
        list.setOrientation(LinearLayout.VERTICAL);
        list.setPadding(dp(16), dp(12), dp(16), dp(12));
        sv.addView(list);
        root.addView(sv, new LinearLayout.LayoutParams(-1, 0, 1));

        bApply = Ui.button(this, "Apply ticked cells to the edit");
        Ui.primary(bApply);
        bApply.setOnClickListener(v -> confirmApply());
        root.addView(bApply, lp(-1, -2, 0, 10));
        return root;
    }

    private void show() {
        list.removeAllViews();
        boxes.clear();
        if (edit == null) {
            tvStatus.setText("No edit in progress. Open a .bin in the table editor first.");
            Ui.enable(bApply, false);
            return;
        }
        if (result == null) {
            tvStatus.setText("Tap Drive log and pick a Jeep Dash drive CSV (20 minutes or more with steady cruising works best).");
            Ui.enable(bApply, false);
            return;
        }
        tvStatus.setText(logName + "  ·  " + result.cells.size() + " suggestions  ·  max " + (int) FuelHelper.MAX_STEP_PCT + "% per pass");
        for (FuelHelper.Warning w : result.warnings) list.addView(note(w.level, w.text), lp(-1, -2, 0, 6));
        if (result.cells.isEmpty()) {
            list.addView(Ui.text(this, "No cell needs a change from this drive: the trims stayed within " + FuelHelper.DEADBAND_PCT
                    + "% or there was not enough steady closed-loop time. Drive more, or pick a longer log.", 14, Ui.TEXT), lp(-1, -2, 0, 10));
        }
        for (final FuelHelper.Cell c : result.cells) {
            CheckBox cb = new CheckBox(this);
            cb.setChecked(c.selected);
            cb.setTextColor(Ui.TEXT);
            cb.setTextSize(14);
            cb.setText(String.format(Locale.US, "%.0f rpm × %.0f kPa   %+.1f%%   (%s confidence)", c.rpm, c.kpa, c.suggestPct, c.conf.name().toLowerCase(Locale.US)));
            cb.setOnCheckedChangeListener((v, on) -> updateApply());
            list.addView(cb, lp(-1, -2, 0, 10));
            boxes.add(cb);
            list.addView(note(c.level, c.note), lp(-1, -2, 32, 0));
        }
        updateApply();
    }

    private TextView note(Risk.Level level, String s) {
        boolean danger = level == Risk.Level.DANGER, caution = level == Risk.Level.CAUTION;
        TextView t = Ui.text(this, s, 12, danger ? Ui.RED_TX : caution ? Ui.WARN_TX : Ui.DIM);
        if (danger || caution) {
            t.setBackground(Ui.shape(this, danger ? Ui.RED_BG : Ui.WARN_BG, 0, 10));
            t.setPadding(dp(10), dp(6), dp(10), dp(6));
        }
        return t;
    }

    private List<FuelHelper.Cell> ticked() {
        List<FuelHelper.Cell> out = new ArrayList<>();
        if (result == null) return out;
        for (int i = 0; i < boxes.size() && i < result.cells.size(); i++) if (boxes.get(i).isChecked()) out.add(result.cells.get(i));
        return out;
    }

    private void updateApply() {
        int n = ticked().size();
        bApply.setText(n == 0 ? "Tick cells to apply" : "Apply " + n + (n == 1 ? " cell" : " cells") + " to the edit");
        Ui.enable(bApply, n > 0);
    }

    private void confirmApply() {
        final List<FuelHelper.Cell> pick = ticked();
        if (pick.isEmpty() || edit == null) return;
        int lean = 0;
        for (FuelHelper.Cell c : pick) if (c.lean) lean++;
        String msg = pick.size() + " cells in Fuel A and Fuel B. " + (lean > 0 ? lean + " of them take fuel out (leaner). " : "All add fuel. ")
                + "This changes the working copy in the editor only; you can undo it there. After a flash, reset the learned values so the long-term trims relearn.";
        new AlertDialog.Builder(this).setTitle("Apply to the edit?").setMessage(msg)
                .setPositiveButton("Apply", (d, w) -> doApply(pick)).setNegativeButton("Cancel", null).show();
    }

    private void doApply(List<FuelHelper.Cell> pick) {
        try {
            int n = FuelHelper.apply(edit, pick);
            Files.write(new File(editorDir(), "work.bin").toPath(), edit.workCopy());
            Toast.makeText(this, "Changed " + n + " cells. Undo is in the table editor.", Toast.LENGTH_LONG).show();
            finish();
        } catch (IOException | RuntimeException e) {
            Toast.makeText(this, "Could not apply: " + e.getMessage(), Toast.LENGTH_LONG).show();
        }
    }

    // ---------- drive log ----------

    private void pickLog() {
        if (edit == null) {
            new AlertDialog.Builder(this).setTitle("No edit in progress").setMessage("Open a .bin in the table editor first.").setPositiveButton("OK", null).show();
            return;
        }
        Intent i = new Intent(Intent.ACTION_OPEN_DOCUMENT);
        i.addCategory(Intent.CATEGORY_OPENABLE);
        i.setType("*/*");
        startActivityForResult(i, REQ_LOG);
    }

    @Override
    protected void onActivityResult(int req, int res, Intent data) {
        super.onActivityResult(req, res, data);
        if (req != REQ_LOG || res != RESULT_OK || data == null || data.getData() == null) return;
        Uri uri = data.getData();
        try (InputStream in = getContentResolver().openInputStream(uri)) {
            if (in == null) throw new IOException("cannot open the file");
            analyze(readAll(in, 64 << 20), displayName(uri), true);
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
