package com.strickland.jeeptune;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.ContentResolver;
import android.content.BroadcastReceiver;
import android.content.ContentValues;
import android.content.Context;
import android.content.IntentFilter;
import android.os.SystemClock;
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
import com.strickland.jeeptune.core.LiveCells;
import com.strickland.jeeptune.core.ReadJob;
import com.strickland.jeeptune.core.Risk;
import com.strickland.jeeptune.core.TableGroups;
import com.strickland.jeeptune.core.TrimScale;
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
public final class EditActivity extends Activity implements EditGridView.Listener, TableRenderer.Listener, Shell.Host {
    private static final int REQ_OPEN = 1;
    // the theme's colours, read when the screen is built (a theme change rebuilds the screen)
    private final int PANEL = Ui.PANEL, BORDER = Ui.BORDER, TEXT = Ui.TEXT, DIM = Ui.DIM, AMBER = Ui.WARN, AMBER_BG = Ui.WARN_BG,
            AMBER_TX = Ui.WARN_TX, GREEN = Ui.GREEN, RED = Ui.RED, RED_BG = Ui.RED_BG, RED_TX = Ui.RED_TX, GREEN_BG = Ui.GREEN_BG;
    private final int uiVersion = Ui.version;

    /** A file handed over by the Tables viewer's Edit button (too big for an Intent extra). */
    static byte[] pendingBytes;
    static String pendingName;

    private CalDef def;
    private List<TableGroups.Group> groups;
    private int gi, mi;                    // gi == groups.size() means the Scalars chip
    private CalEdit edit;
    private String baseName = "";
    private CalTable curT, baseT;
    private boolean showStock, view3d, blocks3d;
    private GlRenderer gl;

    private EditGridView grid;
    // live feed from Jeep Dash: what the engine did in each cell of this table, shown on the grid
    private static final String ACTION_LIVE = "com.strickland.jeepdash.action.LIVE";
    private static final long LIVE_STALE_MS = 2500;
    private LiveCells cells;
    private CalDef.TableDef cellsFor;
    private int liveMode = EditGridView.LIVE_TRIM;
    private long liveAt;
    private boolean liveOn;
    private TextView tvLive;
    private LinearLayout liveBar;
    private Button bLiveTrim, bLiveTiming, bLiveKnock;
    private final android.os.Handler liveUi = new android.os.Handler(android.os.Looper.getMainLooper());
    private ScrollView scalarScroll;
    private Shell shell;
    private TableList list;
    private int syncG = -1, syncM = -1;    // the selection last shared with the View screen
    private LinearLayout scalarBox, flagBox, changeBox, selCard;
    private TextView pillChanged, pillSum, tvSel, tvBig, tvEmpty;
    private Button bUndo, bRedo, bStock, bGrid, b3d, bBlocks, bExport;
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
        if (!takePending() && edit == null) chooseFile();
        refresh();
        if (getIntent().getBooleanExtra("export", false)) onStep(Shell.EXPORT);
    }

    /** Picks up a file handed over by the View screen. True when there was one. */
    private boolean takePending() {
        final byte[] pb = pendingBytes;
        final String pn = pendingName;
        pendingBytes = null;
        pendingName = null;
        if (pb == null) return false;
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
        return true;
    }

    @Override
    protected void onNewIntent(Intent i) {
        super.onNewIntent(i);
        setIntent(i);
        if (groups == null) return;
        takePending();
        if (i.getBooleanExtra("export", false)) onStep(Shell.EXPORT);
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (groups == null) return;
        if (uiVersion != Ui.version) { recreate(); return; }
        Work.editMode = true;
        // the table picked on the View screen while this one was underneath
        if ((Work.gi != syncG || Work.mi != syncM) && Work.gi >= 0 && Work.gi < groups.size()
                && Work.mi >= 0 && Work.mi < groups.get(Work.gi).members.size()) {
            gi = Work.gi;
            mi = Work.mi;
        }
        refresh();
    }

    /** Steps on the top bar: Export saves from here, and Tables is this screen already. */
    @Override
    public boolean onStep(int step) {
        if (step == Shell.TABLES) return true;
        if (step != Shell.EXPORT) return false;
        if (edit != null && edit.dirty()) confirmExport();
        else toast(edit == null ? "Open a file and change a value first" : "Nothing to export yet. Change a value first.");
        return true;
    }

    private void toView() {
        Work.editMode = false;
        if (Work.viewBytes == null && edit != null) {
            Work.viewBytes = edit.baseImage().data.clone();
            Work.viewName = baseName;
        }
        Shell.open(this, TablesActivity.class, false);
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

    private int dp(int v) { return Ui.dp(this, v); }
    private android.graphics.drawable.GradientDrawable shape(int fill, int stroke, int radius) { return Ui.shape(this, fill, stroke, radius); }
    private TextView text(String s, int sp, int color) { return Ui.text(this, s, sp, color); }
    private TextView pill(int bg, int fg) { return Ui.pill(this, bg, fg); }
    private Button button(String s) { return Ui.button(this, s); }
    private void style(Button b, boolean selected) { Ui.style(b, selected); }
    private void enable(Button b, boolean on) { Ui.enable(b, on); }
    private LinearLayout card() { return Ui.card(this); }

    private LinearLayout row() {
        LinearLayout l = new LinearLayout(this);
        l.setGravity(Gravity.CENTER_VERTICAL);
        return l;
    }

    private LinearLayout.LayoutParams lp(int w, int h, int left, int top) {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(w, h);
        p.leftMargin = dp(left);
        p.topMargin = dp(top);
        return p;
    }

    /** Top bar, then three columns: the table list, the table itself, and the tools for the selected cells. */
    private View build() {
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackground(Ui.background());
        root.setPadding(dp(16), dp(8), dp(16), dp(16));
        shell = new Shell(this, Shell.TABLES);
        root.addView(shell.view);

        LinearLayout mid = row();
        mid.setGravity(Gravity.TOP);
        list = new TableList(this, groups, true, (g, m) -> { gi = g; mi = m; refresh(); });
        mid.addView(list.view, new LinearLayout.LayoutParams(dp(196), -1));

        // ----- middle: View/Edit and Grid/3D switches, then the table
        LinearLayout center = new LinearLayout(this);
        center.setOrientation(LinearLayout.VERTICAL);
        LinearLayout bar = row();
        LinearLayout modeBox = Ui.segBox(this);
        Button bView = Ui.segButton(modeBox, "View");
        Ui.seg(Ui.segButton(modeBox, "Edit"), true);
        bView.setOnClickListener(v -> toView());
        bar.addView(modeBox);
        LinearLayout viewBox = Ui.segBox(this);
        bGrid = Ui.segButton(viewBox, "Grid");
        b3d = Ui.segButton(viewBox, "3D");
        bBlocks = Ui.segButton(viewBox, "Blocks");
        blocks3d = getSharedPreferences("tables", MODE_PRIVATE).getBoolean(TablesActivity.PREF_BLOCKS, false);
        bGrid.setOnClickListener(v -> { view3d = false; refresh(); });
        b3d.setOnClickListener(v -> set3d(false));
        bBlocks.setOnClickListener(v -> set3d(true));
        bar.addView(viewBox, lp(-2, -2, 12, 0));
        bar.addView(new View(this), new LinearLayout.LayoutParams(0, 1, 1));
        Button open = button("Open");
        bExport = button("Export .bin");
        Ui.primary(bExport);
        open.setOnClickListener(v -> chooseFile());
        bExport.setOnClickListener(v -> confirmExport());
        bar.addView(open);
        bar.addView(bExport, lp(-2, -2, 8, 0));
        center.addView(bar);

        liveBar = row();
        liveBar.setGravity(Gravity.CENTER_VERTICAL);
        tvLive = text("", 12, DIM);
        tvLive.setSingleLine(true);
        tvLive.setEllipsize(android.text.TextUtils.TruncateAt.END);
        liveBar.addView(tvLive, new LinearLayout.LayoutParams(0, -2, 1));
        LinearLayout liveBox = Ui.segBox(this);
        bLiveTrim = Ui.segButton(liveBox, "Trim");
        bLiveTiming = Ui.segButton(liveBox, "Timing");
        bLiveKnock = Ui.segButton(liveBox, "Knock");
        bLiveTrim.setOnClickListener(v -> setLiveMode(EditGridView.LIVE_TRIM));
        bLiveTiming.setOnClickListener(v -> setLiveMode(EditGridView.LIVE_TIMING));
        bLiveKnock.setOnClickListener(v -> setLiveMode(EditGridView.LIVE_KNOCK));
        liveBar.addView(liveBox, lp(-2, -2, 8, 0));
        Button liveClear = button("Clear live");
        liveClear.setOnClickListener(v -> { Work.live.clear(); cells = null; cellsFor = null; showLive(); });
        liveBar.addView(liveClear, lp(-2, -2, 8, 0));
        liveBar.setVisibility(View.GONE);
        center.addView(liveBar, lp(-1, -2, 0, 8));
        setLiveMode(liveMode);

        FrameLayout stage = new FrameLayout(this);
        stage.setBackground(shape(Ui.STAGE, BORDER, 16));
        stage.setPadding(dp(4), dp(8), dp(12), dp(12));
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
        scalarBox.setPadding(dp(8), 0, 0, 0);
        scalarScroll.addView(scalarBox);
        scalarScroll.setVisibility(View.GONE);
        stage.addView(scalarScroll, new FrameLayout.LayoutParams(-1, -1));
        tvEmpty = text("Open a saved read or a .bin to start. Edits go to a copy; the file you open is never changed.", 14, DIM);
        tvEmpty.setGravity(Gravity.CENTER);
        stage.addView(tvEmpty, new FrameLayout.LayoutParams(-1, -1));
        LinearLayout.LayoutParams stl = new LinearLayout.LayoutParams(-1, 0, 1);
        stl.topMargin = dp(12);
        center.addView(stage, stl);
        LinearLayout.LayoutParams cl = new LinearLayout.LayoutParams(0, -1, 1);
        cl.leftMargin = dp(12);
        mid.addView(center, cl);

        // ----- right: the selection and its tools, warnings, the list of changes, then undo
        LinearLayout right = new LinearLayout(this);
        right.setOrientation(LinearLayout.VERTICAL);
        ScrollView sideScroll = new ScrollView(this);
        sideScroll.setVerticalScrollBarEnabled(false);
        LinearLayout side = new LinearLayout(this);
        side.setOrientation(LinearLayout.VERTICAL);
        sideScroll.addView(side);

        selCard = card();
        tvSel = text("", 12, DIM);
        tvBig = Ui.title(this, "", 20);
        selCard.addView(tvSel);
        selCard.addView(tvBig, lp(-2, -2, 0, 4));
        LinearLayout r1 = row(), r2 = row();
        for (int i = 0; i < 4; i++) {
            final int k = i;
            bStep[i] = button("");
            bStep[i].setPadding(0, 0, 0, 0);
            bStep[i].setOnClickListener(v -> apply(stepPercent ? CalEdit.Op.PERCENT : CalEdit.Op.ADD, stepAmt[k]));
            r1.addView(bStep[i], new LinearLayout.LayoutParams(0, -2, 1));
            if (i > 0) ((LinearLayout.LayoutParams) bStep[i].getLayoutParams()).leftMargin = dp(8);
        }
        bSet = button("Set");
        bPct = button("± %");
        bSmooth = button("Smooth");
        bBack = button("Stock");
        bSet.setOnClickListener(v -> askNumber("Set value" + (curT != null ? " (" + curT.unit + ")" : ""), true, x -> apply(CalEdit.Op.SET, x)));
        bPct.setOnClickListener(v -> askNumber("Change by percent (for example -3 or 5)", true, x -> apply(CalEdit.Op.PERCENT, x)));
        bSmooth.setOnClickListener(v -> apply(CalEdit.Op.SMOOTH, 0));
        bBack.setOnClickListener(v -> apply(CalEdit.Op.STOCK, 0));
        Button[] second = {bSet, bPct, bSmooth, bBack};
        for (int i = 0; i < 4; i++) {
            second[i].setPadding(0, 0, 0, 0);
            r2.addView(second[i], new LinearLayout.LayoutParams(0, -2, 1));
            if (i > 0) ((LinearLayout.LayoutParams) second[i].getLayoutParams()).leftMargin = dp(8);
        }
        selCard.addView(r1, lp(-1, -2, 0, 12));
        selCard.addView(r2, lp(-1, -2, 0, 8));
        side.addView(selCard);

        flagBox = new LinearLayout(this);
        flagBox.setOrientation(LinearLayout.VERTICAL);
        side.addView(flagBox, lp(-1, -2, 0, 0));

        LinearLayout cc = card();
        LinearLayout ch = row();
        ch.addView(Ui.title(this, "Changes", 14), new LinearLayout.LayoutParams(0, -2, 1));
        pillChanged = pill(Ui.CHIP, Ui.AXIS);
        ch.addView(pillChanged);
        cc.addView(ch);
        pillSum = pill(GREEN_BG, GREEN);
        cc.addView(pillSum, lp(-2, -2, 0, 8));
        changeBox = new LinearLayout(this);
        changeBox.setOrientation(LinearLayout.VERTICAL);
        cc.addView(changeBox);
        side.addView(cc, lp(-1, -2, 0, 12));
        right.addView(sideScroll, new LinearLayout.LayoutParams(-1, 0, 1));

        LinearLayout undo = row();
        bUndo = button("Undo");
        bRedo = button("Redo");
        bStock = button("Show stock");
        bUndo.setPadding(0, 0, 0, 0);
        bRedo.setPadding(0, 0, 0, 0);
        bStock.setPadding(0, 0, 0, 0);
        bUndo.setOnClickListener(v -> { if (edit != null) { String l = edit.undo(); if (l != null) toast("Undid: " + l); changed(); } });
        bRedo.setOnClickListener(v -> { if (edit != null) { String l = edit.redo(); if (l != null) toast("Redid: " + l); changed(); } });
        bStock.setOnClickListener(v -> { showStock = !showStock; grid.setShowStock(showStock); style(bStock, showStock); });
        undo.addView(bUndo, new LinearLayout.LayoutParams(0, -2, 1));
        LinearLayout.LayoutParams ul = new LinearLayout.LayoutParams(0, -2, 1);
        ul.leftMargin = dp(8);
        undo.addView(bRedo, ul);
        ul = new LinearLayout.LayoutParams(0, -2, 1.4f);
        ul.leftMargin = dp(8);
        undo.addView(bStock, ul);
        right.addView(undo, lp(-1, -2, 0, 12));

        LinearLayout.LayoutParams sl = new LinearLayout.LayoutParams(dp(304), -1);
        sl.leftMargin = dp(12);
        mid.addView(right, sl);
        LinearLayout.LayoutParams ml = new LinearLayout.LayoutParams(-1, 0, 1);
        ml.topMargin = dp(12);
        root.addView(mid, ml);
        Fit.apply(root);
        return root;
    }

    private void toast(String s) { Toast.makeText(this, s, Toast.LENGTH_SHORT).show(); }

    // ---------- table list ----------

    private boolean onScalars() { return gi >= groups.size(); }

    private void renderChips() {
        list.render(gi, mi, edit == null ? null : new TableList.Marks() {
            @Override public boolean changed(CalDef.TableDef t) { return edit.tableChanged(t); }
            @Override public boolean scalarsChanged() {
                for (CalEdit.Change c : edit.changes()) if (c.scalar != null) return true;
                return false;
            }
        });
        if (!onScalars()) {
            Work.gi = syncG = gi;
            Work.mi = syncM = mi;
        }
    }

    // ---------- showing things ----------

    /** After any edit: save the working copy and redraw. */
    private void changed() {
        persist();
        refresh();
    }

    /** Shows the 3D view as the smooth surface or as one block per cell; the look is remembered and shared with View. */
    private void set3d(boolean blocks) {
        view3d = true;
        blocks3d = blocks;
        getSharedPreferences("tables", MODE_PRIVATE).edit().putBoolean(TablesActivity.PREF_BLOCKS, blocks).apply();
        refresh();
    }

    private void refresh() {
        renderChips();
        boolean has = edit != null;
        tvEmpty.setVisibility(has ? View.GONE : View.VISIBLE);
        boolean table = has && !onScalars();
        grid.setVisibility(table && !view3d ? View.VISIBLE : View.GONE);
        gl.view().setVisibility(table && view3d ? View.VISIBLE : View.GONE);
        Ui.seg(bGrid, !view3d);
        Ui.seg(b3d, view3d && !blocks3d);
        Ui.seg(bBlocks, view3d && blocks3d);
        enable(bGrid, table);
        enable(b3d, table);
        enable(bBlocks, table);
        scalarScroll.setVisibility(has && onScalars() ? View.VISIBLE : View.GONE);
        selCard.setVisibility(onScalars() ? View.GONE : View.VISIBLE);
        if (has && !onScalars()) {
            CalDef.TableDef t = groups.get(gi).members.get(mi);
            curT = edit.image().table(t);
            baseT = edit.baseImage().table(t);
            grid.setTable(curT, baseT);
            // the 3D view is only fed while it shows; stock is the translucent ghost under the edited surface
            if (view3d) { gl.setBlocks(blocks3d); gl.setTable(curT, baseT, null); }
        } else {
            curT = null;
            baseT = null;
        }
        showLive();
        if (has && onScalars()) renderScalars();
        shell.file(has ? "working copy of " + baseName : "no file open");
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
        Work.changed = has ? n : -1;
        Work.tableName = !has ? "" : onScalars() ? "Scalars" : groups.get(gi).members.get(mi).cleanName();
        shell.refresh();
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
        IntentFilter f = new IntentFilter(ACTION_LIVE);
        if (Build.VERSION.SDK_INT >= 33) registerReceiver(liveReceiver, f, Context.RECEIVER_EXPORTED);
        else registerReceiver(liveReceiver, f);
        liveUi.postDelayed(liveCheck, 1000);
        showLive();
    }

    @Override
    protected void onStop() {
        liveUi.removeCallbacks(liveCheck);
        try { unregisterReceiver(liveReceiver); } catch (IllegalArgumentException ignored) { }
        if (gl != null) gl.onPause();
        super.onStop();
    }

    // ---------- live feed from Jeep Dash ----------

    private final BroadcastReceiver liveReceiver = new BroadcastReceiver() {
        @Override public void onReceive(Context c, Intent i) {
            float rpm = i.getFloatExtra("rpm", Float.NaN), map = i.getFloatExtra("map_kpa", Float.NaN);
            if (Float.isNaN(rpm) || Float.isNaN(map)) return;
            float stft = (float) TrimScale.reading(i.getFloatExtra("stft", Float.NaN)), ltft = (float) TrimScale.reading(i.getFloatExtra("ltft", Float.NaN)),
                    spark = i.getFloatExtra("spark", Float.NaN), knock = i.getFloatExtra("knock_v", Float.NaN);
            Work.live.add(rpm, map, stft, ltft, spark, knock);
            liveAt = SystemClock.elapsedRealtime();
            liveOn = true;
            if (curT == null || !curT.hasRealAxes() || view3d || onScalars()) { showLive(); return; }
            if (cells == null || cellsFor != curT.def || cells.rows != curT.rows || cells.cols != curT.cols) {
                cells = Work.live.bin(curT);          // includes this reading
                cellsFor = curT.def;
                if (cells != null) cells.markCurrent(curT.rowPos(rpm), curT.colPos(map));
            } else {
                cells.add(curT.rowPos(rpm), curT.colPos(map), stft, ltft, spark, knock);
            }
            showLive();
        }
    };

    private final Runnable liveCheck = new Runnable() {
        @Override public void run() {
            if (liveOn && SystemClock.elapsedRealtime() - liveAt > LIVE_STALE_MS) {
                liveOn = false;
                if (cells != null) cells.clearCurrent();
                showLive();
            }
            liveUi.postDelayed(this, 1000);
        }
    };

    private void setLiveMode(int m) {
        liveMode = m;
        Ui.seg(bLiveTrim, m == EditGridView.LIVE_TRIM);
        Ui.seg(bLiveTiming, m == EditGridView.LIVE_TIMING);
        Ui.seg(bLiveKnock, m == EditGridView.LIVE_KNOCK);
        if (grid != null) showLive();
    }

    /** Bar above the grid (tables with real rpm and MAP axes only) and the cell figures on it. */
    private void showLive() {
        if (grid == null || liveBar == null) return;
        boolean can = curT != null && curT.hasRealAxes() && !view3d && !onScalars();
        liveBar.setVisibility(can ? View.VISIBLE : View.GONE);
        if (!can) { grid.setLive(null, liveMode); return; }
        if (cells == null || cellsFor != curT.def || cells.rows != curT.rows || cells.cols != curT.cols) {
            cells = Work.live.size() == 0 ? null : Work.live.bin(curT);
            cellsFor = curT.def;
            if (cells != null && !liveOn) cells.clearCurrent();
        }
        grid.setLive(cells, liveMode);
        if (!liveOn) {
            tvLive.setText(Work.live.size() == 0 ? "Live: waiting for Jeep Dash (it must be linked and reading)"
                    : "Live: Jeep Dash is not sending now, showing " + Work.live.size() + " readings kept");
        } else {
            tvLive.setText("Live from Jeep Dash: " + Work.live.size() + " readings in the cells; teal outline = where the engine is now");
        }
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
            tvSel.setText(curT.name() + "\nTap a cell or drag across cells. Tap a row or column heading for all of it.");
            tvBig.setText("Nothing selected");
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
            changeBox.addView(text("Nothing changed yet. This matches " + baseName + ".", 12, DIM), lp(-1, -2, 0, 8));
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
            r.addView(rev, lp(-2, -2, 8, 0));
            changeBox.addView(r, lp(-1, -2, 0, 8));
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
            TextView name = text(s.cleanName() + (s.uncertain() ? "  (unsure)" : ""), 14, TEXT);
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
            r.addView(set, lp(-2, -2, 12, 0));
            r.addView(pct, lp(-2, -2, 8, 0));
            r.addView(stock, lp(-2, -2, 8, 0));
            c.addView(r);
            if (s.id.equals("speedK")) c.addView(text("Indicated speed follows this number: +3% here reads 3% faster.", 12, DIM));
            scalarBox.addView(c, lp(-1, -2, 0, 8));
        }
        scalarBox.addView(text("unsure = not confirmed in the definition yet", 12, DIM), lp(-2, -2, 4, 8));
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
