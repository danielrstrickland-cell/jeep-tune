package com.strickland.jeeptune;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.ContentResolver;
import android.content.ContentValues;
import android.content.Intent;
import android.database.Cursor;
import android.graphics.Typeface;
import android.net.Uri;
import android.os.Build;
import android.provider.MediaStore;
import android.provider.OpenableColumns;
import android.text.InputType;
import android.view.Gravity;
import android.view.View;
import android.widget.Button;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.HorizontalScrollView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import com.strickland.jeeptune.core.CalDef;
import com.strickland.jeeptune.core.CalEdit;
import com.strickland.jeeptune.core.CalImage;
import com.strickland.jeeptune.core.CalTable;
import com.strickland.jeeptune.core.CellInfo;
import com.strickland.jeeptune.core.Checksum;
import com.strickland.jeeptune.core.ReadJob;
import com.strickland.jeeptune.core.Risk;
import com.strickland.jeeptune.core.TableGroups;
import com.strickland.jeeptune.core.Units;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Date;
import java.util.List;
import java.util.Locale;

/**
 * Table editor: changes calibration tables and scalars on a working copy of a .bin, with undo, flags for risky edits
 * and a checksum fix on export. It only ever saves a file. It never talks to the dongle or the engine computer and
 * sends no frames (the Frames.java allow-list is untouched).
 */
public final class EditActivity extends Activity implements EditGridView.Listener, TableRenderer.Listener {
    private static final int REQ_OPEN = 1;
    private static final int BG = MainActivity.BG, PANEL = MainActivity.PANEL, BORDER = MainActivity.BORDER, TEXT = MainActivity.TEXT,
            DIM = MainActivity.DIM, AMBER = MainActivity.AMBER, AMBER_BG = MainActivity.AMBER_BG, AMBER_TX = MainActivity.AMBER_TX,
            GREEN = MainActivity.GREEN, RED = MainActivity.RED, CHIP = MainActivity.CHIP;
    private static final int RED_BG = 0xFF3A1414, RED_TX = 0xFFFF8A80, GREEN_BG = 0xFF12301F;

    /** A file handed over by the Tables viewer's Edit button (too big for an Intent extra). */
    static byte[] pendingBytes;
    static String pendingName;

    private CalDef def;
    private List<TableGroups.Group> groups;
    private int gi, mi;                    // gi == groups.size() means the Scalars chip
    private CalEdit edit;
    private String baseName = "";
    private CalTable curT, baseT;
    private boolean showStock, view3d;
    private GlRenderer gl;

    private EditGridView grid;
    private ScrollView scalarScroll;
    private LinearLayout chipRow, subRow, scalarBox, flagBox, changeBox, selCard;
    private TextView tvFile, pillChanged, pillSum, tvSel, tvBig, tvEmpty;
    private Button bUndo, bRedo, bStock, b3d, bExport;
    private final Button[] bStep = new Button[4];
    private Button bSet, bPct, bSmooth, bBack;
    private final double[] stepAmt = new double[4];
    private boolean stepPercent;

    // ---------- lifecycle ----------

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
        groups = TableGroups.build(def);
        setContentView(build());
        resumeSaved();
        final byte[] pb = pendingBytes;
        final String pn = pendingName;
        pendingBytes = null;
        pendingName = null;
        if (pb != null) {
            if (edit != null && edit.dirty() && !java.util.Arrays.equals(pb, edit.baseImage().data)) {
                new AlertDialog.Builder(this)
                        .setTitle("An edit is in progress")
                        .setMessage("You have unsaved changes on " + baseName + ". Keep going with those, or drop them and start from " + pn + "?")
                        .setPositiveButton("Keep my edit", null)
                        .setNegativeButton("Start from " + pn, (d, w) -> start(pb, pn))
                        .show();
            } else if (edit == null || !java.util.Arrays.equals(pb, edit.baseImage().data)) {
                start(pb, pn);
            }
        } else if (edit == null) {
            chooseFile();
        }
        refresh();
    }

    private File dir() {
        File d = new File(getFilesDir(), "editor");
        d.mkdirs();
        return d;
    }

    private void resumeSaved() {
        File fb = new File(dir(), "base.bin"), fw = new File(dir(), "work.bin"), fn = new File(dir(), "name.txt");
        if (!fb.exists() || !fw.exists()) return;
        try {
            edit = CalEdit.resume(Files.readAllBytes(fb.toPath()), Files.readAllBytes(fw.toPath()), def);
            baseName = fn.exists() ? new String(Files.readAllBytes(fn.toPath()), StandardCharsets.UTF_8) : "saved edit";
        } catch (IOException | RuntimeException e) {
            edit = null;
            Toast.makeText(this, "Could not pick up the saved edit: " + e.getMessage(), Toast.LENGTH_LONG).show();
        }
    }

    private void persist() {
        if (edit == null) return;
        try {
            Files.write(new File(dir(), "work.bin").toPath(), edit.workCopy());
        } catch (IOException e) {
            Toast.makeText(this, "Could not save the edit in progress: " + e.getMessage(), Toast.LENGTH_LONG).show();
        }
    }

    /** Starts a new editing session from a file, after checking it is the right computer and a clean read. */
    private void start(byte[] bytes, String name) {
        CalImage im = new CalImage(bytes, def);
        CalImage.PartCheck pc = im.partCheck();
        Checksum.Status st = Checksum.check(bytes);
        String why = !pc.good() ? pc.text + ". The table definitions are for " + def.part + " only."
                : !st.ok ? st.text + ". The file fails the computer's own self-test, so it may be a bad read." : null;
        if (why != null) {
            new AlertDialog.Builder(this).setTitle("Not editing this file").setMessage(why).setPositiveButton("OK", null).show();
            return;
        }
        try {
            Files.write(new File(dir(), "base.bin").toPath(), bytes);
            Files.write(new File(dir(), "work.bin").toPath(), bytes);
            Files.write(new File(dir(), "name.txt").toPath(), name.getBytes(StandardCharsets.UTF_8));
        } catch (IOException e) {
            Toast.makeText(this, "Could not save the working copy: " + e.getMessage(), Toast.LENGTH_LONG).show();
        }
        edit = new CalEdit(bytes, def);
        baseName = name;
        refresh();
    }

    // ---------- screen ----------

    private int dp(int v) { return Math.round(v * getResources().getDisplayMetrics().density); }

    private android.graphics.drawable.GradientDrawable shape(int fill, int stroke, int radius) {
        android.graphics.drawable.GradientDrawable g = new android.graphics.drawable.GradientDrawable();
        g.setColor(fill);
        g.setStroke(dp(1), stroke);
        g.setCornerRadius(dp(radius));
        return g;
    }

    private TextView text(String s, int sp, int color) {
        TextView t = new TextView(this);
        t.setText(s);
        t.setTextSize(sp);
        t.setTextColor(color);
        return t;
    }

    private TextView pill(int bg, int fg) {
        TextView t = text("", 12, fg);
        t.setBackground(shape(bg, bg, 20));
        t.setPadding(dp(12), dp(5), dp(12), dp(5));
        return t;
    }

    private Button button(String s) {
        Button b = new Button(this);
        b.setText(s);
        b.setAllCaps(false);
        b.setTextSize(13);
        b.setMinHeight(dp(40));
        b.setMinimumHeight(dp(40));
        b.setMinWidth(dp(48));
        b.setMinimumWidth(dp(48));
        b.setPadding(dp(12), 0, dp(12), 0);
        b.setSingleLine(true);
        style(b, false);
        return b;
    }

    private void style(Button b, boolean selected) {
        b.setBackground(shape(selected ? AMBER_BG : CHIP, selected ? AMBER : BORDER, 8));
        b.setTextColor(selected ? AMBER_TX : TEXT);
    }

    private void enable(Button b, boolean on) {
        b.setEnabled(on);
        b.setAlpha(on ? 1f : 0.4f);
    }

    private LinearLayout row() {
        LinearLayout l = new LinearLayout(this);
        l.setGravity(Gravity.CENTER_VERTICAL);
        return l;
    }

    private LinearLayout card() {
        LinearLayout l = new LinearLayout(this);
        l.setOrientation(LinearLayout.VERTICAL);
        l.setBackground(shape(PANEL, BORDER, 10));
        l.setPadding(dp(12), dp(10), dp(12), dp(10));
        return l;
    }

    private LinearLayout.LayoutParams lp(int w, int h, int left, int top) {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(w, h);
        p.leftMargin = dp(left);
        p.topMargin = dp(top);
        return p;
    }

    private View build() {
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(BG);
        root.setPadding(dp(16), dp(8), dp(16), dp(8));

        LinearLayout head = row();
        Button back = button("‹ Back");
        back.setOnClickListener(v -> finish());
        head.addView(back);
        TextView title = text("Edit tables", 20, TEXT);
        title.setTypeface(Typeface.DEFAULT_BOLD);
        head.addView(title, lp(-2, -2, 12, 0));
        tvFile = text("", 13, DIM);
        tvFile.setSingleLine(true);
        tvFile.setEllipsize(android.text.TextUtils.TruncateAt.END);
        LinearLayout.LayoutParams fl = new LinearLayout.LayoutParams(0, -2, 1);
        fl.leftMargin = dp(12);
        head.addView(tvFile, fl);
        pillChanged = pill(AMBER_BG, AMBER_TX);
        pillSum = pill(GREEN_BG, GREEN);
        head.addView(pillChanged, lp(-2, -2, 8, 0));
        head.addView(pillSum, lp(-2, -2, 8, 0));
        bUndo = button("Undo");
        bRedo = button("Redo");
        bStock = button("Show stock");
        b3d = button("3D");
        b3d.setOnClickListener(v -> { view3d = !view3d; refresh(); });
        Button open = button("Open…");
        bExport = button("Export .bin");
        bUndo.setOnClickListener(v -> { if (edit != null) { String l = edit.undo(); if (l != null) toast("Undid: " + l); changed(); } });
        bRedo.setOnClickListener(v -> { if (edit != null) { String l = edit.redo(); if (l != null) toast("Redid: " + l); changed(); } });
        bStock.setOnClickListener(v -> { showStock = !showStock; grid.setShowStock(showStock); style(bStock, showStock); });
        open.setOnClickListener(v -> chooseFile());
        bExport.setOnClickListener(v -> confirmExport());
        head.addView(bUndo, lp(-2, -2, 8, 0));
        head.addView(bRedo, lp(-2, -2, 6, 0));
        head.addView(bStock, lp(-2, -2, 6, 0));
        head.addView(b3d, lp(-2, -2, 6, 0));
        head.addView(open, lp(-2, -2, 6, 0));
        Button sim = button("Simulate");
        sim.setOnClickListener(v -> { persist(); startActivity(new Intent(this, SimActivity.class)); });
        head.addView(sim, lp(-2, -2, 6, 0));
        head.addView(bExport, lp(-2, -2, 6, 0));
        bExport.setBackground(shape(AMBER, AMBER, 8));
        bExport.setTextColor(0xFF1A1206);
        root.addView(head);

        HorizontalScrollView hs = new HorizontalScrollView(this);
        hs.setHorizontalScrollBarEnabled(false);
        chipRow = row();
        hs.addView(chipRow);
        root.addView(hs, lp(-1, -2, 0, 8));
        HorizontalScrollView hs2 = new HorizontalScrollView(this);
        hs2.setHorizontalScrollBarEnabled(false);
        subRow = row();
        hs2.addView(subRow);
        root.addView(hs2, lp(-1, -2, 0, 4));

        LinearLayout mid = row();
        mid.setGravity(Gravity.TOP);
        FrameLayout stage = new FrameLayout(this);
        grid = new EditGridView(this);
        grid.setListener(this);
        stage.addView(grid, new FrameLayout.LayoutParams(-1, -1));
        gl = new GlRenderer(this);
        gl.setListener(this);
        gl.setMode(TableRenderer.SURFACE);
        gl.setShowGhost(true);
        gl.view().setVisibility(View.GONE);
        stage.addView(gl.view(), new FrameLayout.LayoutParams(-1, -1));
        scalarScroll = new ScrollView(this);
        scalarBox = new LinearLayout(this);
        scalarBox.setOrientation(LinearLayout.VERTICAL);
        scalarScroll.addView(scalarBox);
        scalarScroll.setVisibility(View.GONE);
        stage.addView(scalarScroll, new FrameLayout.LayoutParams(-1, -1));
        tvEmpty = text("Open a saved read or a .bin to start. Edits go to a copy; the file you open is never changed.", 14, DIM);
        tvEmpty.setGravity(Gravity.CENTER);
        stage.addView(tvEmpty, new FrameLayout.LayoutParams(-1, -1));
        mid.addView(stage, new LinearLayout.LayoutParams(0, -1, 1));

        ScrollView sideScroll = new ScrollView(this);
        LinearLayout side = new LinearLayout(this);
        side.setOrientation(LinearLayout.VERTICAL);
        sideScroll.addView(side);

        selCard = card();
        tvSel = text("", 12, DIM);
        tvBig = text("", 22, TEXT);
        selCard.addView(tvSel);
        selCard.addView(tvBig, lp(-2, -2, 0, 4));
        LinearLayout r1 = row(), r2 = row();
        for (int i = 0; i < 4; i++) {
            final int k = i;
            bStep[i] = button("");
            bStep[i].setOnClickListener(v -> apply(stepPercent ? CalEdit.Op.PERCENT : CalEdit.Op.ADD, stepAmt[k]));
            r1.addView(bStep[i], new LinearLayout.LayoutParams(0, -2, 1));
            if (i > 0) ((LinearLayout.LayoutParams) bStep[i].getLayoutParams()).leftMargin = dp(6);
        }
        bSet = button("Set value");
        bPct = button("± %");
        bSmooth = button("Smooth");
        bBack = button("Stock");
        bSet.setOnClickListener(v -> askNumber("Set value" + (curT != null ? " (" + curT.unit + ")" : ""), true, x -> apply(CalEdit.Op.SET, x)));
        bPct.setOnClickListener(v -> askNumber("Change by percent (for example -3 or 5)", true, x -> apply(CalEdit.Op.PERCENT, x)));
        bSmooth.setOnClickListener(v -> apply(CalEdit.Op.SMOOTH, 0));
        bBack.setOnClickListener(v -> apply(CalEdit.Op.STOCK, 0));
        Button[] second = {bSet, bPct, bSmooth, bBack};
        for (int i = 0; i < 4; i++) {
            second[i].setPadding(dp(4), 0, dp(4), 0);
            r2.addView(second[i], new LinearLayout.LayoutParams(0, -2, i == 0 ? 1.3f : i == 1 ? 0.8f : 1));
            if (i > 0) ((LinearLayout.LayoutParams) second[i].getLayoutParams()).leftMargin = dp(6);
        }
        selCard.addView(r1, lp(-1, -2, 0, 8));
        selCard.addView(r2, lp(-1, -2, 0, 6));
        side.addView(selCard);

        flagBox = new LinearLayout(this);
        flagBox.setOrientation(LinearLayout.VERTICAL);
        side.addView(flagBox, lp(-1, -2, 0, 0));

        LinearLayout cc = card();
        cc.addView(text("Changes (tap to jump)", 12, DIM));
        changeBox = new LinearLayout(this);
        changeBox.setOrientation(LinearLayout.VERTICAL);
        cc.addView(changeBox);
        side.addView(cc, lp(-1, -2, 0, 8));

        LinearLayout.LayoutParams sl = new LinearLayout.LayoutParams(dp(360), -1);
        sl.leftMargin = dp(12);
        mid.addView(sideScroll, sl);
        root.addView(mid, lp(-1, 0, 0, 6));
        ((LinearLayout.LayoutParams) mid.getLayoutParams()).weight = 1;
        Fit.apply(root);
        return root;
    }

    private void toast(String s) { Toast.makeText(this, s, Toast.LENGTH_SHORT).show(); }

    // ---------- chips ----------

    private boolean onScalars() { return gi >= groups.size(); }

    private void renderChips() {
        chipRow.removeAllViews();
        for (int i = 0; i <= groups.size(); i++) {
            final int g = i;
            boolean dot = false;
            String label;
            if (i < groups.size()) {
                TableGroups.Group grp = groups.get(i);
                label = grp.label + (grp.members.get(0).uncertain() && grp.members.size() == 1 ? " ?" : "");
                if (edit != null) for (CalDef.TableDef t : grp.members) dot |= edit.tableChanged(t);
            } else {
                label = "Scalars";
                if (edit != null) for (CalEdit.Change c : edit.changes()) dot |= c.scalar != null;
            }
            Button c = button(label + (dot ? "  •" : ""));
            style(c, i == gi);
            c.setOnClickListener(v -> { gi = g; mi = 0; refresh(); });
            chipRow.addView(c, lp(-2, -2, i == 0 ? 0 : 6, 0));
        }
        subRow.removeAllViews();
        boolean sub = !onScalars() && groups.get(gi).members.size() > 1;
        ((View) subRow.getParent()).setVisibility(sub ? View.VISIBLE : View.GONE);
        if (!sub) return;
        TableGroups.Group grp = groups.get(gi);
        for (int m = 0; m < grp.members.size(); m++) {
            final int mm = m;
            CalDef.TableDef t = grp.members.get(m);
            Button c = button(t.cleanName() + (t.uncertain() ? " ?" : "") + (edit != null && edit.tableChanged(t) ? "  •" : ""));
            c.setTextSize(12);
            style(c, m == mi);
            c.setOnClickListener(v -> { mi = mm; refresh(); });
            subRow.addView(c, lp(-2, -2, m == 0 ? 0 : 6, 0));
        }
    }

    // ---------- showing things ----------

    /** After any edit: save the working copy and redraw. */
    private void changed() {
        persist();
        refresh();
    }

    private void refresh() {
        renderChips();
        boolean has = edit != null;
        tvEmpty.setVisibility(has ? View.GONE : View.VISIBLE);
        boolean table = has && !onScalars();
        grid.setVisibility(table && !view3d ? View.VISIBLE : View.GONE);
        gl.view().setVisibility(table && view3d ? View.VISIBLE : View.GONE);
        style(b3d, view3d);
        enable(b3d, table);
        scalarScroll.setVisibility(has && onScalars() ? View.VISIBLE : View.GONE);
        selCard.setVisibility(onScalars() ? View.GONE : View.VISIBLE);
        if (has && !onScalars()) {
            CalDef.TableDef t = groups.get(gi).members.get(mi);
            curT = edit.image().table(t);
            baseT = edit.baseImage().table(t);
            grid.setTable(curT, baseT);
            // the 3D view is only fed while it shows; stock is the translucent ghost under the edited surface
            if (view3d) gl.setTable(curT, baseT, null);
        } else {
            curT = null;
            baseT = null;
        }
        if (has && onScalars()) renderScalars();
        tvFile.setText(has ? "working copy of " + baseName : "no file open");
        enable(bUndo, has && edit.canUndo());
        enable(bRedo, has && edit.canRedo());
        enable(bStock, has && !onScalars() && !view3d);
        enable(bExport, has && edit.dirty());
        List<CalEdit.Change> changes = has ? edit.changes() : new ArrayList<>();
        int n = 0;
        for (CalEdit.Change c : changes) n += c.cells;
        pillChanged.setText(n == 0 ? "No changes" : n + (n == 1 ? " value changed" : " values changed"));
        pillChanged.setVisibility(has ? View.VISIBLE : View.GONE);
        pillSum.setText(n == 0 ? "Checksum OK" : "Checksum fixed on export");
        pillSum.setVisibility(has ? View.VISIBLE : View.GONE);
        renderSelection();
        renderFlags();
        renderChanges(changes);
    }

    @Override
    public void onSelection() { renderSelection(); }

    /** A tap on the 3D surface selects that cell, so the side panel edits it. */
    @Override
    public void onCell(int r, int c) {
        grid.select(r, c);
        renderSelection();
    }

    @Override
    public void onSwipe(int dir) { }

    @Override
    protected void onStart() {
        super.onStart();
        if (gl != null) gl.onResume();
    }

    @Override
    protected void onStop() {
        if (gl != null) gl.onPause();
        super.onStop();
    }

    @Override
    protected void onDestroy() {
        if (gl != null) gl.destroy();
        super.onDestroy();
    }

    private static String range(double a, double b, int dec) {
        String x = CellInfo.num(a, dec), y = CellInfo.num(b, dec);
        return x.equals(y) ? x : x + " to " + y;
    }

    private void renderSelection() {
        List<int[]> sel = curT != null && curT.ok() ? grid.selection() : new ArrayList<>();
        boolean any = !sel.isEmpty();
        for (Button b : bStep) enable(b, any);
        enable(bSet, any);
        enable(bPct, any);
        enable(bSmooth, any && !curT.curve);
        enable(bBack, any);
        if (curT == null || !curT.ok()) {
            tvSel.setText(curT != null ? curT.error : "");
            tvBig.setText("");
            return;
        }
        // step buttons: degrees in 0.5 and 1.0, two-byte tables (fuel) in percent, the rest in stored steps
        double step = CalEdit.rawStep(curT);
        stepPercent = curT.cellSize == 2;
        double small = stepPercent ? 1 : step, big = stepPercent ? 5 : (curT.unit.startsWith("deg") ? 2 * step : 5 * step);
        double[] a = {-big, -small, small, big};
        int dec = Math.max(curT.dec, step < 1 ? 1 : 0);
        for (int i = 0; i < 4; i++) {
            stepAmt[i] = a[i];
            bStep[i].setText(stepPercent ? String.format(Locale.US, "%+.0f%%", a[i]) : String.format(Locale.US, "%+." + dec + "f", a[i]));
        }
        if (!any) {
            tvSel.setText("Tap a cell or drag across cells. Tap a row or column heading for all of it.");
            tvBig.setText(curT.name());
            return;
        }
        double rLo = Double.MAX_VALUE, rHi = -Double.MAX_VALUE, cLo = Double.MAX_VALUE, cHi = -Double.MAX_VALUE,
                dLo = Double.MAX_VALUE, dHi = -Double.MAX_VALUE, vLo = Double.MAX_VALUE, vHi = -Double.MAX_VALUE;
        for (int[] rc : sel) {
            int r = rc[0], c = rc[1];
            rLo = Math.min(rLo, curT.rowAxis[r]);
            rHi = Math.max(rHi, curT.rowAxis[r]);
            cLo = Math.min(cLo, curT.colAxis[c]);
            cHi = Math.max(cHi, curT.colAxis[c]);
            double d = baseT != null && baseT.ok() ? curT.val[r][c] - baseT.val[r][c] : 0;
            dLo = Math.min(dLo, d);
            dHi = Math.max(dHi, d);
            vLo = Math.min(vLo, curT.val[r][c]);
            vHi = Math.max(vHi, curT.val[r][c]);
        }
        StringBuilder sb = new StringBuilder("Selected: ").append(sel.size()).append(sel.size() == 1 ? " cell" : " cells");
        if (!curT.curve) sb.append(", ").append(range(rLo, rHi, curT.rowDec)).append(' ').append(curT.rowUnit);
        sb.append(", ").append(range(cLo, cHi, curT.colDec)).append(' ').append(curT.colUnit);
        sb.append("\nNow ").append(range(vLo, vHi, curT.dec)).append(' ').append(curT.unit);
        tvSel.setText(sb);
        int dd = Math.max(curT.dec, 1);
        boolean same = Math.abs(dLo) < 1e-9 && Math.abs(dHi) < 1e-9;
        tvBig.setText(same ? "Stock" : Math.abs(dLo - dHi) < 1e-9
                ? String.format(Locale.US, "%+." + dd + "f %s from stock", dLo, curT.unit)
                : String.format(Locale.US, "%+." + dd + "f to %+." + dd + "f %s", dLo, dHi, curT.unit));
    }

    private void apply(CalEdit.Op op, double amount) {
        if (edit == null || curT == null || onScalars()) return;
        List<int[]> sel = grid.selection();
        if (sel.isEmpty()) return;
        int n = edit.edit(groups.get(gi).members.get(mi), sel, op, amount);
        if (edit.lastClamped > 0) toast(edit.lastClamped + (edit.lastClamped == 1 ? " cell is" : " cells are") + " at the limit of what the table can store");
        else if (n == 0) toast("Nothing changed");
        if (n > 0) changed();
    }

    private void renderFlags() {
        flagBox.removeAllViews();
        if (edit == null) return;
        for (Risk.Flag f : Risk.analyze(edit.image(), edit.baseImage())) {
            boolean danger = f.level == Risk.Level.DANGER, caution = f.level == Risk.Level.CAUTION;
            TextView t = text(f.text, 12, danger ? RED_TX : caution ? AMBER_TX : DIM);
            int bg = danger ? RED_BG : caution ? AMBER_BG : PANEL;
            t.setBackground(shape(bg, danger ? RED : caution ? AMBER : BORDER, 8));
            t.setPadding(dp(12), dp(8), dp(12), dp(8));
            flagBox.addView(t, lp(-1, -2, 0, 8));
        }
    }

    private void renderChanges(List<CalEdit.Change> changes) {
        changeBox.removeAllViews();
        if (edit == null) return;
        if (changes.isEmpty()) {
            changeBox.addView(text("Nothing changed yet. This matches " + baseName + ".", 12, DIM), lp(-1, -2, 0, 6));
            return;
        }
        for (final CalEdit.Change c : changes) {
            LinearLayout r = row();
            TextView t = text(c.name + "\n" + c.text, 12, TEXT);
            t.setOnClickListener(v -> jump(c));
            r.addView(t, new LinearLayout.LayoutParams(0, -2, 1));
            Button rev = button("Revert");
            rev.setTextSize(12);
            rev.setOnClickListener(v -> {
                if (c.table != null) edit.revertTable(c.table); else edit.revertScalar(c.scalar);
                changed();
            });
            r.addView(rev, lp(-2, -2, 6, 0));
            changeBox.addView(r, lp(-1, -2, 0, 6));
        }
        CalEdit.Export x = null;
        try { x = edit.export(baseName); } catch (RuntimeException ignored) { }
        String sum = x == null ? "Checksum: cannot be fixed" : String.format(Locale.US, "Checksum byte 0x%05X: %02X to %02X on export", Checksum.SPARE, x.spareBefore, x.spareAfter);
        changeBox.addView(text(sum + "\nBytes changed: " + edit.changedBytes() + " + 1", 12, DIM), lp(-1, -2, 0, 8));
        if (changes.size() > 1) {
            Button all = button("Everything back to stock");
            all.setOnClickListener(v -> { edit.revertAll(); changed(); });
            changeBox.addView(all, lp(-1, -2, 0, 8));
        }
    }

    private void jump(CalEdit.Change c) {
        if (c.scalar != null) { gi = groups.size(); mi = 0; refresh(); return; }
        for (int g = 0; g < groups.size(); g++) {
            int m = groups.get(g).members.indexOf(c.table);
            if (m < 0) continue;
            gi = g;
            mi = m;
            refresh();
            grid.select(c.firstRow, c.firstCol);
            renderSelection();
            return;
        }
    }

    // ---------- scalars ----------

    private void renderScalars() {
        scalarBox.removeAllViews();
        for (final CalDef.ScalarDef s : def.scalars) {
            CalImage.Scalar now = edit.image().scalar(s), was = edit.baseImage().scalar(s);
            LinearLayout c = card();
            LinearLayout r = row();
            boolean diff = now.raw != was.raw;
            TextView name = text(s.cleanName() + (s.uncertain() ? " ?" : ""), 14, TEXT);
            TextView val = text(now.valueText() + (diff ? "   (stock " + was.valueText() + ")" : ""), 14, diff ? AMBER_TX : DIM);
            r.addView(name, new LinearLayout.LayoutParams(0, -2, 1));
            r.addView(val, lp(-2, -2, 8, 0));
            Button set = button("Set"), pct = button("± %"), stock = button("Stock");
            final boolean unitKnown = s.scale.parsed;
            set.setOnClickListener(v -> askNumber(s.cleanName() + (unitKnown ? " (" + s.scale.unit + ")" : " (stored number)"), false, x -> {
                if (edit.setScalarValue(s, x)) changed();
            }));
            pct.setOnClickListener(v -> askNumber("Change by percent (for example -3 or 5)", true, x -> {
                if (edit.setScalar(s, Math.round(edit.image().scalar(s).raw * (1 + x / 100.0)))) changed();
            }));
            stock.setOnClickListener(v -> { if (edit.revertScalar(s)) changed(); });
            enable(stock, diff);
            r.addView(set, lp(-2, -2, 10, 0));
            r.addView(pct, lp(-2, -2, 6, 0));
            r.addView(stock, lp(-2, -2, 6, 0));
            c.addView(r);
            if (s.id.equals("speedK")) c.addView(text("Indicated speed follows this number: +3% here reads 3% faster.", 12, DIM));
            scalarBox.addView(c, lp(-1, -2, 0, 8));
        }
        scalarBox.addView(text("? = not confirmed in the definition yet", 12, DIM), lp(-2, -2, 4, 8));
    }

    private interface NumberUse { void use(double x); }

    private void askNumber(String title, boolean signed, NumberUse use) {
        final EditText in = new EditText(this);
        in.setInputType(InputType.TYPE_CLASS_NUMBER | InputType.TYPE_NUMBER_FLAG_DECIMAL | (signed ? InputType.TYPE_NUMBER_FLAG_SIGNED : 0));
        in.setSingleLine(true);
        new AlertDialog.Builder(this).setTitle(title).setView(in)
                .setPositiveButton("OK", (d, w) -> {
                    try {
                        use.use(Double.parseDouble(in.getText().toString().trim()));
                    } catch (NumberFormatException e) {
                        toast("That is not a number");
                    }
                })
                .setNegativeButton("Cancel", null).show();
    }

    // ---------- opening a file ----------

    private void chooseFile() {
        final List<ReadJob> list = new ArrayList<>();
        for (ReadJob j : TuneApp.engine.store.all()) if (j.complete() && j.size == ReadJob.FULL) list.add(0, j);
        List<String> names = new ArrayList<>();
        for (ReadJob j : list) names.add(j.id + (j.verifiedOf.isEmpty() ? "" : "  ·  verified"));
        names.add("Pick a file…");
        new AlertDialog.Builder(this)
                .setTitle(edit != null && edit.dirty() ? "Open a .bin (drops the edit in progress)" : "Open a .bin to edit")
                .setItems(names.toArray(new String[0]), (d, which) -> {
                    if (which < list.size()) start(list.get(which).data.clone(), list.get(which).id + ".bin");
                    else {
                        Intent i = new Intent(Intent.ACTION_OPEN_DOCUMENT);
                        i.addCategory(Intent.CATEGORY_OPENABLE);
                        i.setType("*/*");
                        startActivityForResult(i, REQ_OPEN);
                    }
                })
                .show();
    }

    @Override
    protected void onActivityResult(int req, int res, Intent data) {
        super.onActivityResult(req, res, data);
        if (req != REQ_OPEN || res != RESULT_OK || data == null || data.getData() == null) return;
        Uri uri = data.getData();
        try (InputStream in = getContentResolver().openInputStream(uri)) {
            if (in == null) throw new IOException("cannot open the file");
            start(readAll(in, 8 << 20), displayName(uri));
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
        return p == null ? "file" : p;
    }

    // ---------- export (a file only) ----------

    private void confirmExport() {
        if (edit == null || !edit.dirty()) return;
        final CalEdit.Export x;
        try {
            x = edit.export(baseName);
        } catch (RuntimeException e) {
            new AlertDialog.Builder(this).setTitle("Cannot export").setMessage(e.getMessage()).setPositiveButton("OK", null).show();
            return;
        }
        StringBuilder sb = new StringBuilder("This saves a new .bin and a text report to Downloads/JeepTune. Nothing is sent to the engine computer.\n");
        for (CalEdit.Change c : edit.changes()) sb.append("\n").append(c.name).append(": ").append(c.text);
        List<Risk.Flag> flags = Risk.analyze(edit.image(), edit.baseImage());
        for (Risk.Flag f : flags) if (f.level != Risk.Level.NOTE) sb.append("\n\n").append(f.text);
        new AlertDialog.Builder(this)
                .setTitle(Risk.worst(flags) == Risk.Level.DANGER ? "Export with risky edits?" : "Export edited .bin?")
                .setMessage(sb)
                .setPositiveButton("Export", (d, w) -> doExport(x))
                .setNegativeButton("Cancel", null).show();
    }

    private void doExport(CalEdit.Export x) {
        String stem = "jeeptune-edit-" + new SimpleDateFormat("yyyyMMdd-HHmm", Locale.US).format(new Date()) + "-" + x.sha256.substring(0, 8);
        try {
            write(stem + ".bin", "application/octet-stream", x.bytes);
            write(stem + ".txt", "text/plain", x.report.getBytes(StandardCharsets.UTF_8));
        } catch (IOException e) {
            new AlertDialog.Builder(this).setTitle("Export failed").setMessage(e.getMessage()).setPositiveButton("OK", null).show();
            return;
        }
        new AlertDialog.Builder(this).setTitle("Exported")
                .setMessage("Downloads/JeepTune/" + stem + ".bin\nand " + stem + ".txt (what changed)\n\nSHA-256 " + x.sha256
                        + "\n\nChecksum fixed. The file was not sent anywhere.")
                .setPositiveButton("OK", null).show();
    }

    private void write(String name, String mime, byte[] bytes) throws IOException {
        if (Build.VERSION.SDK_INT < 29) throw new IOException("Saving to Downloads needs Android 10 or newer");
        ContentResolver r = getContentResolver();
        ContentValues v = new ContentValues();
        v.put(MediaStore.MediaColumns.DISPLAY_NAME, name);
        v.put(MediaStore.MediaColumns.MIME_TYPE, mime);
        v.put(MediaStore.MediaColumns.RELATIVE_PATH, "Download/JeepTune");
        v.put(MediaStore.MediaColumns.IS_PENDING, 1);
        Uri u = r.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, v);
        if (u == null) throw new IOException("could not create " + name);
        try (OutputStream out = r.openOutputStream(u)) {
            if (out == null) throw new IOException("could not open " + name);
            out.write(bytes);
        }
        v.clear();
        v.put(MediaStore.MediaColumns.IS_PENDING, 0);
        r.update(u, v, null, null);
    }
}
