package com.strickland.jeeptune;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.BroadcastReceiver;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.Manifest;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.content.IntentFilter;
import android.database.Cursor;
import android.graphics.Typeface;
import android.location.Location;
import android.location.LocationListener;
import android.location.LocationManager;
import android.net.Uri;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.provider.OpenableColumns;
import android.view.Gravity;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.FrameLayout;
import android.widget.HorizontalScrollView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.SeekBar;
import android.widget.TextView;
import android.widget.Toast;

import com.strickland.jeeptune.core.CalDef;
import com.strickland.jeeptune.core.CalImage;
import com.strickland.jeeptune.core.CalTable;
import com.strickland.jeeptune.core.CellInfo;
import com.strickland.jeeptune.core.ImageDiff;
import com.strickland.jeeptune.core.MotionGate;
import com.strickland.jeeptune.core.ReadJob;
import com.strickland.jeeptune.core.Replay;
import com.strickland.jeeptune.core.TableGroups;
import com.strickland.jeeptune.core.TuneCsv;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;

/**
 * Calibration table viewer. READ-ONLY: it decodes tables from a .bin file the owner already has and draws them. It
 * never talks to the engine computer, never writes or edits a .bin, and sends no dongle frames.
 */
public final class TablesActivity extends Activity implements TableRenderer.Listener {
    private static final int REQ_OPEN = 1, REQ_COMPARE = 2, REQ_LOG = 3;
    private static final String ACTION_LIVE = "com.strickland.jeepdash.action.LIVE";
    private static final long LIVE_STALE_MS = 2500;
    // the theme's colours, read when the screen is built (a theme change rebuilds the screen)
    private final int BORDER = Ui.BORDER, TEXT = Ui.TEXT, DIM = Ui.DIM, AMBER_TX = Ui.WARN_TX, GREEN = Ui.GREEN, RED = Ui.RED, MUTED = Ui.MUTED;
    private final int uiVersion = Ui.version;
    private Shell shell;
    private TableList list;

    private final Handler ui = new Handler(Looper.getMainLooper());
    private CalDef def;
    private List<TableGroups.Group> groups;
    private int gi, mi;

    private CalImage cur, ref;
    private String curName = "", refName = "";
    private CalTable curT, refT;
    private ImageDiff diff;
    private TuneCsv csv;
    private String csvName = "";
    private int[][] hits;
    private Replay replay;
    private int mode = TableRenderer.GRID;
    private boolean showHits, showGhost;
    private double liveRpm = Double.NaN, liveMap = Double.NaN;
    private long liveAt;

    private static final String PREFS = "tables", PREF_NATIVE = "renderer_native";
    /** Shared with the editor: the 3D view shows one block per cell instead of the smooth surface. */
    static final String PREF_BLOCKS = "blocks3d";
    private static final long GPS_STALE_MS = 5000;
    private TableRenderer renderer;
    private boolean useNative = true, started;
    private FrameLayout stage;
    private TextView tip;
    private Button bRenderer, bTilt, bReset, bBlocks, bScalars;
    private boolean blocks3d;
    private LinearLayout panel;
    private TextView panelBody;
    private Button bPanelScalars, bPanelChanges;
    private int panelTab = 1;                 // 1 scalars, 2 changes
    private TiltController tilt;
    private boolean tiltOn;
    private long lastLiveBroadcast;           // elapsedRealtime of the last LIVE broadcast, any content
    private double gpsMph = Double.NaN;
    private long gpsAt;
    private LocationManager locMgr;
    private boolean penButton;
    private boolean lastAnimating;
    private TextView tvFile, tvPart, tvSha, tvCompare, tvInfo, tvReplayTime, tvLogName, tvSliceLabel;
    private LinearLayout replayRow, sliceBox;
    private Button bGrid, bSurface, bSlice, bChanges, bPlay, bS1, bS4, bS16;
    private CheckBox cbHits, cbGhost;
    private SeekBar sbSlice, sbReplay;
    private boolean seeking;
    private long lastTick;

    private final BroadcastReceiver liveReceiver = new BroadcastReceiver() {
        @Override public void onReceive(Context c, Intent i) {
            lastLiveBroadcast = SystemClock.elapsedRealtime();
            float rpm = i.getFloatExtra("rpm", Float.NaN), map = i.getFloatExtra("map_kpa", Float.NaN);
            if (Float.isNaN(rpm) || Float.isNaN(map)) return;
            liveRpm = rpm;
            liveMap = map;
            liveAt = SystemClock.elapsedRealtime();
            lastLiveBroadcast = liveAt;
            pushLive();
        }
    };

    private final Runnable tick = new Runnable() {
        @Override public void run() {
            if (renderer == null) return;     // the screen closed itself in onCreate (definitions unreadable)
            long now = SystemClock.elapsedRealtime();
            long dt = now - lastTick;
            lastTick = now;
            if (replay != null && replay.advance(dt)) {
                pushReplay();
                if (!replay.playing()) bPlay.setText("Play");
            }
            if (!Double.isNaN(liveRpm) && now - liveAt > LIVE_STALE_MS) {
                liveRpm = Double.NaN;
                liveMap = Double.NaN;
                pushLive();
            }
            updateMotionGate(now);
            boolean anim = (replay != null && replay.playing()) || !Double.isNaN(liveRpm) || tiltOn;
            if (anim != lastAnimating) { lastAnimating = anim; renderer.setAnimating(anim); }
            ui.postDelayed(this, 70);
        }
    };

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
        useNative = getSharedPreferences(PREFS, MODE_PRIVATE).getBoolean(PREF_NATIVE, true);
        blocks3d = getSharedPreferences(PREFS, MODE_PRIVATE).getBoolean(PREF_BLOCKS, false);
        tilt = new TiltController(this, (yaw, pitch) -> { if (renderer != null) renderer.setTiltOffset(yaw, pitch); });
        locMgr = (LocationManager) getSystemService(Context.LOCATION_SERVICE);
        setContentView(build());
        installRenderer();
        renderChips();
        render();
        if (Work.viewBytes != null) setImage(Work.viewBytes, Work.viewName, false);
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (groups == null) return;
        if (uiVersion != Ui.version) { recreate(); return; }
        Work.editMode = false;
        if (cur == null && Work.viewBytes != null) setImage(Work.viewBytes, Work.viewName, false);
        // the table picked on the Edit screen while this one was underneath
        if ((Work.gi != gi || Work.mi != mi) && Work.gi >= 0 && Work.gi < groups.size()
                && Work.mi >= 0 && Work.mi < groups.get(Work.gi).members.size()) select(Work.gi, Work.mi);
        shell.refresh();
    }

    /** The Edit side of the switch: hands the open file to the editor, which keeps its own working copy. */
    private void toEdit() {
        if (cur != null) { EditActivity.pendingBytes = cur.data.clone(); EditActivity.pendingName = curName; }
        Work.editMode = true;
        Shell.open(this, EditActivity.class, false);
    }

    @Override
    protected void onStart() {
        super.onStart();
        IntentFilter f = new IntentFilter(ACTION_LIVE);
        if (Build.VERSION.SDK_INT >= 33) registerReceiver(liveReceiver, f, Context.RECEIVER_EXPORTED);
        else registerReceiver(liveReceiver, f);
        lastTick = SystemClock.elapsedRealtime();
        started = true;
        if (renderer != null) renderer.onResume();
        startGps();
        ui.post(tick);
    }

    @Override
    protected void onStop() {
        ui.removeCallbacks(tick);
        try { unregisterReceiver(liveReceiver); } catch (IllegalArgumentException ignored) { }
        if (replay != null) { replay.pause(); bPlay.setText("Play"); }
        started = false;
        setTilt(false);
        stopGps();
        if (renderer != null) { renderer.setAnimating(false); lastAnimating = false; renderer.onPause(); }
        super.onStop();
    }

    @Override
    protected void onDestroy() {
        ui.removeCallbacksAndMessages(null);
        if (renderer != null) renderer.destroy();
        super.onDestroy();
    }

    // ---------- screen ----------

    private int dp(int v) { return Ui.dp(this, v); }
    private android.graphics.drawable.GradientDrawable shape(int fill, int stroke, int radius) { return Ui.shape(this, fill, stroke, radius); }
    private TextView text(String s, int sp, int color) { return Ui.text(this, s, sp, color); }
    private Button button(String s) { return Ui.button(this, s); }
    private void style(Button b, boolean selected) { Ui.style(b, selected); }

    private LinearLayout row() {
        LinearLayout l = new LinearLayout(this);
        l.setGravity(Gravity.CENTER_VERTICAL);
        return l;
    }

    private LinearLayout.LayoutParams gap(int w, int h, int left) {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(w, h);
        p.leftMargin = dp(left);
        return p;
    }

    private LinearLayout.LayoutParams below(int w, int h, int top) {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(w, h);
        p.topMargin = dp(top);
        return p;
    }

    /** Three buttons sharing a row equally. */
    private void updateBlocksButton() {
        bBlocks.setText(blocks3d ? "Blocks: on" : "Blocks: off");
        style(bBlocks, blocks3d);
    }

    private LinearLayout thirds(Button... bs) {
        LinearLayout r = row();
        for (int i = 0; i < bs.length; i++) {
            bs[i].setPadding(0, 0, 0, 0);
            LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(0, -2, 1);
            if (i > 0) p.leftMargin = dp(8);
            r.addView(bs[i], p);
        }
        return r;
    }

    /** Top bar, then three columns: the table list, the table itself, and the file with its scalars and changes. */
    private View build() {
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackground(Ui.background());
        root.setPadding(dp(16), dp(8), dp(16), dp(16));
        shell = new Shell(this, Shell.TABLES);
        root.addView(shell.view);

        LinearLayout mid = row();
        mid.setGravity(Gravity.TOP);
        list = new TableList(this, groups, false, this::select);
        mid.addView(list.view, new LinearLayout.LayoutParams(dp(196), -1));

        // ----- middle: View/Edit and Grid/3D/Slice switches, the table, then replay and the cell readout
        LinearLayout center = new LinearLayout(this);
        center.setOrientation(LinearLayout.VERTICAL);
        LinearLayout ctl = row();
        LinearLayout modeBox = Ui.segBox(this);
        Ui.seg(Ui.segButton(modeBox, "View"), true);
        Ui.segButton(modeBox, "Edit").setOnClickListener(v -> toEdit());
        ctl.addView(modeBox);
        LinearLayout viewBox = Ui.segBox(this);
        bGrid = Ui.segButton(viewBox, "Grid");
        bSurface = Ui.segButton(viewBox, "3D");
        bSlice = Ui.segButton(viewBox, "Slice");
        bGrid.setOnClickListener(v -> setMode(TableRenderer.GRID));
        bSurface.setOnClickListener(v -> setMode(TableRenderer.SURFACE));
        bSlice.setOnClickListener(v -> setMode(TableRenderer.SLICE));
        ctl.addView(viewBox, gap(-2, -2, 12));
        sliceBox = row();
        tvSliceLabel = text("", 12, Ui.ACC_TX);
        tvSliceLabel.setMinWidth(dp(112));
        sbSlice = new SeekBar(this);
        sbSlice.setOnSeekBarChangeListener(new SimpleSeek() {
            @Override public void onProgressChanged(SeekBar s, int p, boolean user) { sliceRow(p); }
        });
        sliceBox.addView(tvSliceLabel);
        sliceBox.addView(sbSlice, new LinearLayout.LayoutParams(0, -2, 1));
        LinearLayout.LayoutParams sbl = new LinearLayout.LayoutParams(0, -2, 1);
        sbl.leftMargin = dp(16);
        ctl.addView(sliceBox, sbl);
        center.addView(ctl);

        stage = new FrameLayout(this);
        stage.setBackground(shape(Ui.STAGE, BORDER, 16));
        stage.setPadding(dp(4), dp(8), dp(12), dp(12));
        tip = text("", 12, TEXT);
        tip.setBackground(shape(Ui.SOLID, Ui.ACC, 12));
        tip.setPadding(dp(12), dp(8), dp(12), dp(8));
        tip.setVisibility(View.GONE);
        tip.setElevation(dp(8));
        LinearLayout.LayoutParams stl = new LinearLayout.LayoutParams(-1, 0, 1);
        stl.topMargin = dp(12);
        center.addView(stage, stl);

        replayRow = row();
        tvLogName = text("", 12, DIM);
        tvLogName.setSingleLine(true);
        tvLogName.setEllipsize(android.text.TextUtils.TruncateAt.END);
        tvLogName.setMaxWidth(dp(160));
        bPlay = button("Play");
        bPlay.setOnClickListener(v -> togglePlay());
        sbReplay = new SeekBar(this);
        sbReplay.setMax(1000);
        sbReplay.setOnSeekBarChangeListener(new SimpleSeek() {
            @Override public void onProgressChanged(SeekBar s, int p, boolean user) {
                if (user && replay != null) { replay.seekFraction(p / 1000.0); pushReplay(); }
            }
            @Override public void onStartTrackingTouch(SeekBar s) { seeking = true; }
            @Override public void onStopTrackingTouch(SeekBar s) { seeking = false; }
        });
        tvReplayTime = text("0:00 / 0:00", 12, TEXT);
        bS1 = button("1x");
        bS4 = button("4x");
        bS16 = button("16x");
        bS1.setOnClickListener(v -> speed(1));
        bS4.setOnClickListener(v -> speed(4));
        bS16.setOnClickListener(v -> speed(16));
        replayRow.addView(bPlay);
        replayRow.addView(sbReplay, new LinearLayout.LayoutParams(0, -2, 1));
        replayRow.addView(tvReplayTime, gap(-2, -2, 8));
        replayRow.addView(bS1, gap(-2, -2, 8));
        replayRow.addView(bS4, gap(-2, -2, 4));
        replayRow.addView(bS16, gap(-2, -2, 4));
        replayRow.addView(tvLogName, gap(-2, -2, 12));
        replayRow.setVisibility(View.GONE);
        center.addView(replayRow, below(-1, -2, 8));

        tvInfo = text("Tap a cell for its address and value.", 12, DIM);
        tvInfo.setTypeface(Typeface.MONOSPACE);
        tvInfo.setSingleLine(true);
        tvInfo.setEllipsize(android.text.TextUtils.TruncateAt.END);
        center.addView(tvInfo, below(-1, -2, 8));
        LinearLayout.LayoutParams cl = new LinearLayout.LayoutParams(0, -1, 1);
        cl.leftMargin = dp(12);
        mid.addView(center, cl);

        // ----- right: the open file, view options, then scalars or the changes against the compare file
        LinearLayout right = new LinearLayout(this);
        right.setOrientation(LinearLayout.VERTICAL);
        LinearLayout file = Ui.card(this);
        tvFile = Ui.title(this, "No file open", 14);
        tvFile.setSingleLine(true);
        tvFile.setEllipsize(android.text.TextUtils.TruncateAt.MIDDLE);
        tvPart = text("", 12, DIM);
        tvCompare = text("", 12, AMBER_TX);
        tvSha = text("", 10, MUTED);
        tvSha.setTypeface(Typeface.MONOSPACE);
        tvSha.setOnClickListener(v -> copySha());
        file.addView(tvFile);
        file.addView(tvPart, below(-1, -2, 4));
        file.addView(tvCompare);
        file.addView(tvSha, below(-1, -2, 4));
        Button open = button("Open"), cmp = button("Compare"), log = button("Tune log");
        open.setOnClickListener(v -> chooseImage(false));
        cmp.setOnClickListener(v -> chooseImage(true));
        log.setOnClickListener(v -> pickDocument(REQ_LOG));
        file.addView(thirds(open, cmp, log), below(-1, -2, 12));
        right.addView(file);

        LinearLayout opts = Ui.card(this);
        LinearLayout checks = row();
        cbHits = check("Hit map");
        cbGhost = check("Ghost stock");
        cbHits.setOnCheckedChangeListener((v, on) -> { showHits = on; renderer.setShowHits(on); });
        cbGhost.setOnCheckedChangeListener((v, on) -> { showGhost = on; renderer.setShowGhost(on); });
        checks.addView(cbHits, new LinearLayout.LayoutParams(0, -2, 1));
        checks.addView(cbGhost, new LinearLayout.LayoutParams(0, -2, 1));
        opts.addView(checks);
        bTilt = button("Tilt: off");
        bTilt.setOnClickListener(v -> setTilt(!tiltOn));
        bReset = button("Reset view");
        bReset.setOnClickListener(v -> renderer.resetCamera());
        bRenderer = button("");
        bRenderer.setOnClickListener(v -> toggleRenderer());
        bBlocks = button("Blocks: off");
        bBlocks.setOnClickListener(v -> {
            blocks3d = !blocks3d;
            getSharedPreferences(PREFS, MODE_PRIVATE).edit().putBoolean(PREF_BLOCKS, blocks3d).apply();
            renderer.setBlocks(blocks3d);
            updateBlocksButton();
        });
        opts.addView(thirds(bTilt, bReset, bBlocks), below(-1, -2, 8));
        opts.addView(bRenderer, below(-1, -2, 8));
        right.addView(opts, below(-1, -2, 12));

        panel = Ui.card(this);
        LinearLayout tabs = Ui.segBox(this);
        bPanelScalars = Ui.segButton(tabs, "Scalars");
        bPanelChanges = Ui.segButton(tabs, "Changes");
        bScalars = bPanelScalars;
        bChanges = bPanelChanges;
        bPanelScalars.setOnClickListener(v -> showPanel(1));
        bPanelChanges.setOnClickListener(v -> showPanel(2));
        panel.addView(tabs, new LinearLayout.LayoutParams(-2, -2));
        panelBody = text("", 12, TEXT);
        panelBody.setTypeface(Typeface.MONOSPACE);
        panelBody.setTextIsSelectable(true);
        ScrollView ps = new ScrollView(this);
        ps.addView(panelBody);
        LinearLayout.LayoutParams psl = new LinearLayout.LayoutParams(-1, 0, 1);
        psl.topMargin = dp(8);
        panel.addView(ps, psl);
        LinearLayout.LayoutParams pl = new LinearLayout.LayoutParams(-1, 0, 1);
        pl.topMargin = dp(12);
        right.addView(panel, pl);

        LinearLayout.LayoutParams rl = new LinearLayout.LayoutParams(dp(304), -1);
        rl.leftMargin = dp(12);
        mid.addView(right, rl);
        LinearLayout.LayoutParams ml = new LinearLayout.LayoutParams(-1, 0, 1);
        ml.topMargin = dp(12);
        root.addView(mid, ml);
        Fit.apply(root);
        return root;
    }

    private CheckBox check(String s) {
        CheckBox c = new CheckBox(this);
        c.setText(s);
        c.setTextColor(TEXT);
        c.setTextSize(13);
        c.setButtonTintList(android.content.res.ColorStateList.valueOf(Ui.ACC));
        return c;
    }

    /** SeekBar listener with every method optional. */
    private abstract static class SimpleSeek implements SeekBar.OnSeekBarChangeListener {
        @Override public void onStartTrackingTouch(SeekBar s) { }
        @Override public void onStopTrackingTouch(SeekBar s) { }
    }

    private void renderChips() {
        list.render(gi, mi, null);
        Work.gi = gi;
        Work.mi = mi;
        Work.tableName = groups.get(gi).members.get(mi).cleanName();
        if (shell != null) shell.refresh();
    }

    // ---------- choosing files ----------

    private void pickDocument(int req) {
        Intent i = new Intent(Intent.ACTION_OPEN_DOCUMENT);
        i.addCategory(Intent.CATEGORY_OPENABLE);
        i.setType("*/*");
        startActivityForResult(i, req);
    }

    private void chooseImage(boolean forCompare) {
        List<ReadJob> jobs = new ArrayList<>();
        ReadJob stock = null;
        for (ReadJob j : TuneApp.engine.store.all()) {      // oldest first
            if (!j.complete()) continue;
            jobs.add(j);
            if (stock == null && !j.verifiedOf.isEmpty() && j.size == ReadJob.FULL) stock = j;
        }
        java.util.Collections.reverse(jobs);               // newest first
        if (forCompare && stock != null) { jobs.remove(stock); jobs.add(0, stock); }
        final List<ReadJob> list = jobs;
        final ReadJob stockJob = stock;
        List<String> names = new ArrayList<>();
        for (ReadJob j : list) {
            names.add((j == stockJob && forCompare ? "Stock: " : "") + j.id + "  ·  " + (j.size / 1024) + " KB"
                    + (j.verifiedOf.isEmpty() ? "" : "  ·  verified"));
        }
        names.add("Pick a file…");
        final boolean canClear = forCompare && ref != null;
        if (canClear) names.add("Clear compare");
        new AlertDialog.Builder(this)
                .setTitle(forCompare ? "Compare with…" : "Open a .bin")
                .setItems(names.toArray(new String[0]), (d, which) -> {
                    if (which < list.size()) {
                        ReadJob j = list.get(which);
                        setImage(j.data.clone(), j.id + ".bin", forCompare);
                    } else if (which == list.size()) {
                        pickDocument(forCompare ? REQ_COMPARE : REQ_OPEN);
                    } else {
                        ref = null;
                        refName = "";
                        diff = null;
                        refresh();
                    }
                })
                .show();
    }

    @Override
    protected void onActivityResult(int req, int res, Intent data) {
        super.onActivityResult(req, res, data);
        if (res != RESULT_OK || data == null || data.getData() == null) return;
        final Uri uri = data.getData();
        new Thread(() -> {
            try (InputStream in = getContentResolver().openInputStream(uri)) {
                if (in == null) throw new IOException("cannot open the file");
                final byte[] bytes = readAll(in, req == REQ_LOG ? 64 << 20 : 8 << 20);
                final String name = displayName(uri);
                ui.post(() -> {
                    if (req == REQ_LOG) setLog(bytes, name);
                    else setImage(bytes, name, req == REQ_COMPARE);
                });
            } catch (IOException e) {
                ui.post(() -> Toast.makeText(this, "Cannot read it: " + e.getMessage(), Toast.LENGTH_LONG).show());
            }
        }, "tables-open").start();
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

    private void setImage(byte[] bytes, String name, boolean asCompare) {
        CalImage im = new CalImage(bytes, def);
        if (asCompare) {
            ref = im;
            refName = name;
        } else {
            cur = im;
            curName = name;
            Work.viewBytes = bytes;
            Work.viewName = name;
        }
        diff = cur != null && ref != null ? ImageDiff.compare(cur, ref) : null;
        if (hits != null || csv != null) hits = null;
        refresh();
    }

    private void setLog(byte[] bytes, String name) {
        try {
            csv = TuneCsv.parse(new String(bytes, StandardCharsets.UTF_8));
        } catch (IllegalArgumentException e) {
            Toast.makeText(this, e.getMessage(), Toast.LENGTH_LONG).show();
            return;
        }
        if (csv.count() == 0) {
            Toast.makeText(this, "No rpm/MAP samples in this log", Toast.LENGTH_LONG).show();
            csv = null;
            return;
        }
        csvName = name;
        refresh();
    }

    // ---------- showing things ----------

    private void select(int g, int m) {
        tip.setVisibility(View.GONE);
        gi = g;
        mi = m;
        renderChips();
        refresh();
    }

    private void setMode(int m) {
        mode = m;
        renderer.setMode(m);
        render();
    }

    private void sliceRow(int r) {
        renderer.setSliceRow(r);
        if (curT != null && curT.ok() && !curT.curve && r < curT.rows) {
            tvSliceLabel.setText(String.format(java.util.Locale.US, "%.0f rpm (row %d)", curT.rowAxis[r], r));
            if (!curT.rowKnown) tvSliceLabel.setText("row " + r);
        }
    }

    /** Re-decodes the selected table for the open files and sends it to the renderer. */
    private void refresh() {
        CalDef.TableDef t = groups.get(gi).members.get(mi);
        curT = cur == null ? null : cur.table(t);
        refT = ref == null ? null : ref.table(t);
        hits = csv != null && curT != null && curT.hasRealAxes() ? csv.hits(curT) : null;
        if (replay == null && csv != null) replay = new Replay(csv, curT);
        if (replay != null) replay.setTable(curT != null && curT.hasRealAxes() ? curT : null);
        if (curT != null) {
            renderer.setTable(curT, refT, hits);
            if (curT.ok() && !curT.curve) {
                sbSlice.setMax(Math.max(0, curT.rows - 1));
                sliceRow(Math.min(sbSlice.getProgress(), curT.rows - 1));
            }
        }
        pushReplay();
        pushLive();
        render();
    }

    private void render() {
        Ui.seg(bGrid, mode == TableRenderer.GRID);
        Ui.seg(bSurface, mode == TableRenderer.SURFACE);
        Ui.seg(bSlice, mode == TableRenderer.SLICE);
        boolean grid = curT != null && curT.ok() && !curT.curve;
        bGrid.setEnabled(grid);
        bSurface.setEnabled(grid);
        bSlice.setEnabled(grid);
        sliceBox.setVisibility(grid && mode == TableRenderer.SLICE ? View.VISIBLE : View.INVISIBLE);
        cbHits.setEnabled(hits != null);
        cbGhost.setEnabled(ref != null);
        replayRow.setVisibility(csv != null ? View.VISIBLE : View.GONE);
        if (csv != null) {
            boolean ok = replay != null && curT != null && curT.hasRealAxes();
            bPlay.setEnabled(ok);
            tvLogName.setText(csvName + (csv.profile.isEmpty() ? "" : " · " + csv.profile) + (ok ? "" : " · axes unknown here"));
            style(bS1, replay != null && replay.speed() == 1);
            style(bS4, replay != null && replay.speed() == 4);
            style(bS16, replay != null && replay.speed() == 16);
        }
        if (cur == null) {
            tvFile.setText("No file open");
            tvPart.setText("Open a saved read or pick a .bin");
            tvSha.setText("");
        } else {
            CalImage.PartCheck pc = cur.partCheck();
            tvFile.setText(curName);
            tvPart.setText((cur.data.length / 1024) + " KB  ·  " + pc.text);
            tvPart.setTextColor(pc.good() ? GREEN : RED);
            tvSha.setText("SHA-256 " + cur.sha256() + "  (tap to copy)");
        }
        tvCompare.setVisibility(ref == null ? View.GONE : View.VISIBLE);
        tvCompare.setText(ref == null ? "" : "Compare: " + refName + (diff != null ? "  ·  " + diff.changedBytes + " bytes differ" : ""));
        bChanges.setVisibility(diff != null ? View.VISIBLE : View.GONE);
        if (diff == null && panelTab == 2) panelTab = 1;
        bRenderer.setText(useNative ? "3D drawn by: this app" : "3D drawn by: web view");
        shell.file(cur == null ? "no file open" : curName);
        bReset.setVisibility(useNative ? View.VISIBLE : View.GONE);
        bBlocks.setVisibility(useNative ? View.VISIBLE : View.GONE);
        updateBlocksButton();
        updatePanel();
        updateTiltButton(SystemClock.elapsedRealtime());
    }

    @Override
    public void onCell(int r, int c) {
        if (curT != null) {
            String s = CellInfo.describe(curT, refT, r, c);
            if (hits != null && !curT.curve && showHits) s += "  ·  " + hits[r][c] + " samples";
            tvInfo.setText(s);
        }
    }

    @Override
    public void onSwipe(int dir) {
        int total = 0, at = 0;
        for (int g = 0; g < groups.size(); g++) {
            for (int m = 0; m < groups.get(g).members.size(); m++) {
                if (g == gi && m == mi) at = total;
                total++;
            }
        }
        int n = (at + dir + total) % total, g = 0;
        while (n >= groups.get(g).members.size()) { n -= groups.get(g).members.size(); g++; }
        select(g, n);
    }

    // ---------- replay and live ----------

    private void togglePlay() {
        if (replay == null || curT == null || !curT.hasRealAxes()) return;
        if (replay.playing()) { replay.pause(); bPlay.setText("Play"); }
        else { replay.play(); bPlay.setText(replay.playing() ? "Pause" : "Play"); lastTick = SystemClock.elapsedRealtime(); }
    }

    private void speed(int x) {
        if (replay != null) replay.setSpeed(x);
        render();
    }

    private void pushReplay() {
        if (replay == null || curT == null || !curT.hasRealAxes()) {
            renderer.setDot(TableRenderer.REPLAY, Double.NaN, Double.NaN);
            renderer.setTrail(new double[0], new double[0], new double[0]);
            return;
        }
        renderer.setDot(TableRenderer.REPLAY, replay.rowNow(), replay.colNow());
        double[][] tr = replay.trail();
        renderer.setTrail(tr[0], tr[1], tr[2]);
        if (!seeking) sbReplay.setProgress((int) Math.round(replay.fraction() * 1000));
        tvReplayTime.setText(Replay.clock(replay.position()) + " / " + Replay.clock(replay.length()));
    }

    private void pushLive() {
        if (curT == null || !curT.hasRealAxes() || Double.isNaN(liveRpm)) {
            renderer.setDot(TableRenderer.LIVE, Double.NaN, Double.NaN);
            return;
        }
        renderer.setDot(TableRenderer.LIVE, curT.rowPos(liveRpm), curT.colPos(liveMap));
    }

    // ---------- side panel: scalars and changes (inline, collapsible) ----------

    private void togglePanel(int tab) { showPanel(panelTab == tab ? 0 : tab); }

    private void showPanel(int tab) {
        panelTab = tab;
        updatePanel();
    }

    private void updatePanel() {
        Ui.seg(bPanelScalars, panelTab == 1);
        Ui.seg(bPanelChanges, panelTab == 2);
        if (panelTab == 1) panelBody.setText(scalarsText());
        else if (panelTab == 2) panelBody.setText(diff == null ? "Pick a compare file (Compare) to list what changed."
                : android.text.TextUtils.join("\n", diff.lines(400)));
    }

    private String scalarsText() {
        if (cur == null) return "Open a .bin first.";
        StringBuilder sb = new StringBuilder();
        List<CalImage.Scalar> now = cur.scalars();
        List<CalImage.Scalar> was = ref == null ? null : ref.scalars();
        for (int i = 0; i < now.size(); i++) {
            sb.append(now.get(i).line());
            if (was != null && was.get(i).raw != now.get(i).raw) sb.append("\n    compare file: ").append(was.get(i).valueText());
            sb.append("\n\n");
        }
        return sb.append("? = not confirmed yet").toString();
    }

    // ---------- renderer choice ----------

    private void installRenderer() {
        if (renderer != null) {
            stage.removeView(renderer.view());
            renderer.setAnimating(false);
            renderer.onPause();
            renderer.destroy();
        }
        lastAnimating = false;
        renderer = useNative ? new GlRenderer(this) : new PlotlyRenderer(this);
        renderer.setListener(this);
        stage.addView(renderer.view(), 0, new FrameLayout.LayoutParams(-1, -1));
        if (tip.getParent() == null) stage.addView(tip, new FrameLayout.LayoutParams(-2, -2));
        if (started) renderer.onResume();
        renderer.setMode(mode);
        renderer.setShowHits(showHits);
        renderer.setShowGhost(showGhost);
        renderer.setBlocks(blocks3d);
        if (tiltOn && !renderer.supportsTilt()) setTilt(false);
        refresh();
    }

    private void toggleRenderer() {
        useNative = !useNative;
        getSharedPreferences(PREFS, MODE_PRIVATE).edit().putBoolean(PREF_NATIVE, useNative).apply();
        tip.setVisibility(View.GONE);
        installRenderer();
    }

    // ---------- tilt to orbit ----------

    private void setTilt(boolean on) {
        if (on && (!tilt.available() || !renderer.supportsTilt() || motionBlocked(SystemClock.elapsedRealtime()))) on = false;
        if (on == tiltOn) { updateTiltButton(SystemClock.elapsedRealtime()); return; }
        tiltOn = on;
        if (on) tilt.start(); else tilt.stop();
        updateTiltButton(SystemClock.elapsedRealtime());
    }

    private boolean motionBlocked(long now) {
        double mph = gpsMph;
        if (now - gpsAt > GPS_STALE_MS) mph = Double.NaN;
        return MotionGate.moving(now, lastLiveBroadcast, mph);
    }

    /** Tilt switches itself off and greys out while the Jeep is moving. */
    private void updateMotionGate(long now) {
        if (tiltOn && motionBlocked(now)) setTilt(false);
        else updateTiltButton(now);
    }

    private String tiltShown = "";

    private void updateTiltButton(long now) {
        boolean blocked = motionBlocked(now), can = tilt.available() && renderer != null && renderer.supportsTilt();
        String label = !tilt.available() ? "Tilt: no sensor" : blocked ? "Tilt: moving" : tiltOn ? "Tilt: on" : "Tilt: off";
        String key = label + can;
        if (key.equals(tiltShown)) return;
        tiltShown = key;
        bTilt.setEnabled(can && !blocked);
        bTilt.setAlpha(can && !blocked ? 1f : 0.4f);
        bTilt.setText(label);
        style(bTilt, tiltOn);
    }

    private final LocationListener gps = new LocationListener() {
        @Override public void onLocationChanged(Location l) {
            gpsMph = l.hasSpeed() ? MotionGate.mph(l.getSpeed()) : Double.NaN;
            gpsAt = SystemClock.elapsedRealtime();
        }
        @Override public void onStatusChanged(String p, int s, android.os.Bundle e) { }
        @Override public void onProviderEnabled(String p) { }
        @Override public void onProviderDisabled(String p) { gpsMph = Double.NaN; }
    };

    /** Only listens when location permission is already granted; this screen never asks for it. */
    private void startGps() {
        if (locMgr == null || checkSelfPermission(Manifest.permission.ACCESS_FINE_LOCATION) != PackageManager.PERMISSION_GRANTED) return;
        try {
            locMgr.requestLocationUpdates(LocationManager.GPS_PROVIDER, 1000, 0f, gps);
        } catch (SecurityException | IllegalArgumentException ignored) { }
    }

    private void stopGps() {
        if (locMgr != null) {
            try { locMgr.removeUpdates(gps); } catch (SecurityException ignored) { }
        }
        gpsMph = Double.NaN;
    }

    // ---------- pen: hover card, barrel button, media keys ----------

    @Override
    public void onHover(int r, int c, float x, float y) {
        String body = r < 0 || curT == null ? "" : android.text.TextUtils.join("\n", CellInfo.tooltip(curT, refT, hits, r, c));
        if (body.isEmpty()) { tip.setVisibility(View.GONE); return; }
        tip.setText(body);
        tip.setVisibility(View.VISIBLE);
        tip.measure(View.MeasureSpec.UNSPECIFIED, View.MeasureSpec.UNSPECIFIED);
        int w = tip.getMeasuredWidth(), h = tip.getMeasuredHeight(), sw = stage.getWidth(), sh = stage.getHeight();
        float tx = x + dp(18), ty = y + dp(18);
        if (tx + w > sw) tx = x - dp(18) - w;
        if (ty + h > sh) ty = y - dp(18) - h;
        tip.setTranslationX(Math.max(0, tx));
        tip.setTranslationY(Math.max(0, ty));
    }

    private void penButtonCheck(MotionEvent ev) {
        if (!Pen.isStylus(ev)) return;
        boolean down = (ev.getButtonState() & MotionEvent.BUTTON_STYLUS_PRIMARY) != 0;
        if (down && !penButton) togglePlay();
        penButton = down;
    }

    @Override
    public boolean dispatchTouchEvent(MotionEvent ev) {
        penButtonCheck(ev);
        return super.dispatchTouchEvent(ev);
    }

    @Override
    public boolean dispatchGenericMotionEvent(MotionEvent ev) {
        penButtonCheck(ev);
        return super.dispatchGenericMotionEvent(ev);
    }

    @Override
    public boolean onKeyDown(int code, KeyEvent ev) {
        if (replay != null && ev.getRepeatCount() == 0) {
            switch (code) {
                case KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE: togglePlay(); return true;
                case KeyEvent.KEYCODE_MEDIA_PLAY: if (!replay.playing()) togglePlay(); return true;
                case KeyEvent.KEYCODE_MEDIA_PAUSE: if (replay.playing()) togglePlay(); return true;
                case KeyEvent.KEYCODE_MEDIA_NEXT: stepReplay(1); return true;
                case KeyEvent.KEYCODE_MEDIA_PREVIOUS: stepReplay(-1); return true;
                default: break;
            }
        }
        return super.onKeyDown(code, ev);
    }

    private void stepReplay(int seconds) {
        if (replay == null || curT == null || !curT.hasRealAxes()) return;
        replay.step(seconds);
        pushReplay();
    }

    private void copySha() {
        if (cur == null) return;
        ClipboardManager cm = (ClipboardManager) getSystemService(Context.CLIPBOARD_SERVICE);
        cm.setPrimaryClip(ClipData.newPlainText("SHA-256", cur.sha256()));
        Toast.makeText(this, "SHA-256 copied", Toast.LENGTH_SHORT).show();
    }
}
