package com.strickland.jeeptune;

import android.app.Activity;
import android.content.Intent;
import android.content.res.ColorStateList;
import android.net.Uri;
import android.os.Bundle;
import android.view.Gravity;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.SeekBar;
import android.widget.TextView;
import android.widget.Toast;

import com.strickland.jeeptune.core.PopsTune;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.nio.file.Files;
import java.util.Locale;

/**
 * Pops wizard: four steps on the left (Pops, How long, Check, Save), the current step in the middle, what changes and what
 * to watch on the right. It edits a copy of a Ram computer file. Nothing is sent to the engine computer.
 */
public final class PopsActivity extends Activity {
    private static final int REQ_BIN = 1;
    private static final String[] STEPS = {"Pops", "How long", "Check", "Save"};
    private static final String[] STEP_SUB = {"spark", "each time", "what changes", "new file"};

    private byte[] base;
    private int step, level, range, length = 2, uiVersion;
    /** For each range: where it pops, how often on the logged drives, and the exhaust heat next to Mid. */
    private static final String[] RANGE_RPM = {"2400 to 3200", "2000 to 2800", "2000 to 3200"};
    private static final String[] RANGE_OFTEN = {"about 3 times an hour", "about 8 times an hour", "about 10 times an hour"};
    private static final String[] RANGE_HEAT = {"least exhaust heat", "about 3x the exhaust heat of Mid", "about 4x the exhaust heat of Mid"};
    private String saved = "";
    private Shell shell;
    private LinearLayout rail, middle, side, navHolder;

    @Override
    protected void onCreate(Bundle b) {
        super.onCreate(b);
        try {
            File f = baseFile();
            if (f.exists()) {
                byte[] d = Files.readAllBytes(f.toPath());
                if (PopsTune.problem(d) == null) base = d;
            }
        } catch (IOException ignored) { }
        level = base == null ? 0 : PopsTune.level(base);
        length = base == null ? 2 : PopsTune.length(base);
        range = base == null ? PopsTune.MID : PopsTune.range(base);
        if (b != null) {
            step = b.getInt("step");
            level = b.getInt("level", level);
            length = b.getInt("length", length);
            range = b.getInt("range", range);
        }
        build();
    }

    @Override
    protected void onSaveInstanceState(Bundle b) {
        super.onSaveInstanceState(b);
        b.putInt("step", step);
        b.putInt("level", level);
        b.putInt("length", length);
        b.putInt("range", range);
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (uiVersion != Ui.version) build();
        shell.refresh();
    }

    private File baseFile() { return new File(getFilesDir(), "pops-base.bin"); }

    private int dp(float v) { return Ui.dp(this, v); }

    private void build() {
        uiVersion = Ui.version;
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackground(Ui.background());
        root.setPadding(dp(16), dp(8), dp(16), dp(16));
        shell = new Shell(this, -1);
        root.addView(shell.view);

        LinearLayout head = new LinearLayout(this);
        head.setGravity(Gravity.CENTER_VERTICAL);
        head.addView(Ui.title(this, "Pops wizard", 16), new LinearLayout.LayoutParams(0, -2, 1));
        TextView safe = Ui.pill(this, Ui.GREEN_BG, Ui.GREEN);
        safe.setText("Makes a file only. Nothing is sent to the Jeep.");
        head.addView(safe);
        root.addView(head, lp(-1, -2, 0, 12));

        LinearLayout body = new LinearLayout(this);
        rail = Ui.card(this);
        body.addView(rail, new LinearLayout.LayoutParams(0, -1, 2));
        // Back and Next sit under the scrolling part, so larger text can never push them off the screen
        LinearLayout centre = new LinearLayout(this);
        centre.setOrientation(LinearLayout.VERTICAL);
        centre.setBackground(Ui.glass(this));
        LinearLayout.LayoutParams cp = new LinearLayout.LayoutParams(0, -1, 5);
        cp.leftMargin = dp(12);
        body.addView(centre, cp);
        ScrollView sv = new ScrollView(this);
        middle = new LinearLayout(this);
        middle.setOrientation(LinearLayout.VERTICAL);
        middle.setPadding(dp(20), dp(16), dp(20), dp(8));
        sv.addView(middle);
        centre.addView(sv, new LinearLayout.LayoutParams(-1, 0, 1));
        navHolder = new LinearLayout(this);
        navHolder.setPadding(dp(20), dp(8), dp(20), dp(16));
        centre.addView(navHolder, new LinearLayout.LayoutParams(-1, -2));
        side = column(body, 3);
        LinearLayout.LayoutParams bl = new LinearLayout.LayoutParams(-1, 0, 1);
        bl.topMargin = dp(12);
        root.addView(body, bl);
        setContentView(root);
        Fit.apply(root);
        show();
    }

    private LinearLayout column(LinearLayout body, int weight) {
        ScrollView sv = new ScrollView(this);
        sv.setBackground(Ui.glass(this));
        LinearLayout l = new LinearLayout(this);
        l.setOrientation(LinearLayout.VERTICAL);
        l.setPadding(dp(20), dp(16), dp(20), dp(16));
        sv.addView(l);
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(0, -1, weight);
        p.leftMargin = dp(12);
        body.addView(sv, p);
        return l;
    }

    private LinearLayout.LayoutParams lp(int w, int h, int left, int top) {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(w, h);
        p.leftMargin = dp(left);
        p.topMargin = dp(top);
        return p;
    }

    private TextView line(LinearLayout to, String s, int sp, int color, int top) {
        TextView t = Ui.text(this, s, sp, color);
        to.addView(t, lp(-1, -2, 0, top));
        return t;
    }

    private void show() {
        rail.removeAllViews();
        for (int i = 0; i < STEPS.length; i++) {
            final int to = i;
            LinearLayout row = new LinearLayout(this);
            row.setOrientation(LinearLayout.VERTICAL);
            row.setPadding(dp(12), dp(10), dp(12), dp(10));
            if (i == step) row.setBackground(Ui.shape(this, Ui.ACC_BG, 0, 12));
            line(row, (i + 1) + ". " + STEPS[i], 15, i == step ? Ui.TEXT : Ui.AXIS, 0).setTypeface(Ui.MEDIUM);
            line(row, STEP_SUB[i], 12, Ui.DIM, 0);
            row.setOnClickListener(v -> {
                if (to == 0 || base != null) {
                    step = to;
                    show();
                }
            });
            rail.addView(row, lp(-1, -2, 0, i == 0 ? 0 : 4));
        }

        middle.removeAllViews();
        line(middle, STEPS[step], 24, Ui.TEXT, 0).setTypeface(Ui.MEDIUM);
        if (step == 0) amount();
        else if (step == 1) howLong();
        else if (step == 2) check();
        else save();

        navHolder.removeAllViews();
        LinearLayout nav = new LinearLayout(this);
        if (step > 0) {
            Button back = Ui.button(this, "Back");
            back.setOnClickListener(v -> {
                step--;
                show();
            });
            nav.addView(back);
        } else if (base != null) {
            // first step has no Back, so changing the file lives there
            Button other = Ui.button(this, "Open a different file");
            other.setOnClickListener(v -> pick());
            nav.addView(other);
        }
        nav.addView(new android.view.View(this), new LinearLayout.LayoutParams(0, 1, 1));
        Button next = Ui.button(this, step == 3 ? "Save file" : "Next");
        Ui.primary(next);
        Ui.enable(next, base != null);
        next.setOnClickListener(v -> {
            if (step < 3) {
                step++;
                show();
            } else write();
        });
        nav.addView(next, lp(dp(160), -2, 0, 0));
        navHolder.addView(nav, new LinearLayout.LayoutParams(-1, -2));
        side();
        shell.file(base == null ? "no file open" : getPreferences(MODE_PRIVATE).getString("name", "Ram file"));
    }

    private void amount() {
        line(middle, "Later spark when you lift off. Each step is 5 degrees later.", 13, Ui.DIM, 4);
        if (base == null) {
            Button open = Ui.button(this, "Open the Ram file");
            Ui.primary(open);
            open.setOnClickListener(v -> pick());
            line(middle, "Start from ram_59base_v8.bin.", 13, Ui.AXIS, 16);
            middle.addView(open, lp(-2, -2, 0, 16));
            return;
        }
        slider(PopsTune.NAMES, level, v -> level = v, "Off: stock 40\u00B0", "10\u00B0: latest, reach it one step at a time");
        line(middle, "Start at 30\u00B0. Go one step only after driving and logging it. Louder is expected, not proven.", 13, Ui.AXIS, 16);
        line(middle, "Range", 15, Ui.TEXT, 16).setTypeface(Ui.MEDIUM);
        LinearLayout box = Ui.segBox(this);
        for (int i = 0; i < PopsTune.RANGES.length; i++) {
            final int to = i;
            Button c = Ui.segButton(box, PopsTune.RANGES[i]);
            Ui.seg(c, i == range);
            c.setOnClickListener(v -> {
                range = to;
                saved = "";
                show();
            });
        }
        middle.addView(box, lp(-2, -2, 0, 8));
        line(middle, rangeText(), 13, range == PopsTune.MID ? Ui.AXIS : Ui.WARN_TX, 8);
    }

    private void pick() {
        Intent i = new Intent(Intent.ACTION_OPEN_DOCUMENT);
        i.addCategory(Intent.CATEGORY_OPENABLE);
        i.setType("*/*");
        startActivityForResult(i, REQ_BIN);
    }

    private void howLong() {
        line(middle, "How long one coast keeps popping.", 13, Ui.DIM, 4);
        if (level == 0) {
            line(middle, "Pops are off, so there is nothing to set here.", 14, Ui.AXIS, 24);
            return;
        }
        slider(PopsTune.LENGTHS, length, v -> length = v, "Short: about 1 s", "Long: about 3 s");
        line(middle, "Fuel stays on this long after you lift off, which ends the pops, even on a long steady coast.", 13, Ui.AXIS, 16);
    }

    private void slider(String[] names, int at, java.util.function.IntConsumer set, String low, String high) {
        final TextView name = line(middle, names[at], 28, Ui.ACC_TX, 24);
        SeekBar bar = new SeekBar(this);
        bar.setMax(names.length - 1);
        bar.setProgress(at);
        // the device theme's slider is nearly invisible on the light theme
        bar.setThumbTintList(ColorStateList.valueOf(Ui.ACC));
        bar.setProgressTintList(ColorStateList.valueOf(Ui.ACC));
        bar.setProgressBackgroundTintList(ColorStateList.valueOf(Ui.MUTED));
        bar.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener() {
            @Override public void onProgressChanged(SeekBar s, int v, boolean user) {
                set.accept(v);
                saved = "";
                name.setText(names[v]);
                side();
            }
            @Override public void onStartTrackingTouch(SeekBar s) { }
            @Override public void onStopTrackingTouch(SeekBar s) { }
        });
        middle.addView(bar, lp(-1, dp(48), 0, 8));
        LinearLayout ends = new LinearLayout(this);
        ends.addView(Ui.text(this, low, 12, Ui.DIM), new LinearLayout.LayoutParams(0, -2, 1));
        ends.addView(Ui.text(this, high, 12, Ui.DIM));
        middle.addView(ends);
    }

    private void check() {
        line(middle, summary(), 16, Ui.TEXT, 16);
        if (level == 0) {
            line(middle, "Spark goes back to stock in those cells.", 13, Ui.AXIS, 8);
        } else {
            line(middle, "Spark at light load from about " + RANGE_RPM[range] + " rpm becomes " + PopsTune.degrees(level)
                    + " degrees instead of 40, fading in and out at the ends. It also applies with the pedal barely open there.",
                    13, Ui.AXIS, 8);
            if (range != PopsTune.MID)
                line(middle, "The coasting fuel cut starts at about 2000 rpm instead of 2400, so long coasts stop popping.",
                        13, Ui.AXIS, 8);
            line(middle, PopsTune.RANGES[range] + " range: " + RANGE_OFTEN[range] + ", " + RANGE_HEAT[range] + ".", 13, Ui.AXIS, 8);
            line(middle, "Later spark means a hotter exhaust, and the muffler welds take the shock.", 13, Ui.WARN_TX, 16);
        }
    }

    private void save() {
        line(middle, "Saves a copy to Downloads/JeepTune/. Your file is not changed.", 13, Ui.AXIS, 12);
        line(middle, fileName(), 15, Ui.TEXT, 12);
        if (!saved.isEmpty()) line(middle, saved, 14, Ui.GREEN, 16);
    }

    private String rangeText() {
        return RANGE_RPM[range] + " rpm, " + RANGE_OFTEN[range] + " on your logs, " + RANGE_HEAT[range] + ".";
    }

    private String summary() {
        return level == 0 ? "Pops: Off" : "Pops: " + PopsTune.NAMES[level] + ", " + PopsTune.RANGES[range].toLowerCase(Locale.US) + " range, " + PopsTune.LENGTHS[length].toLowerCase(Locale.US);
    }

    private void side() {
        side.removeAllViews();
        line(side, "What this changes", 15, Ui.TEXT, 0).setTypeface(Ui.MEDIUM);
        line(side, base == null ? "Open a file first" : summary(), 13, Ui.AXIS, 8);
        line(side, base == null || level == 0 ? "Spark at light load" : "Spark, light load, " + RANGE_RPM[range] + " rpm", 13, Ui.AXIS, 4);
        line(side, "Checksum: fixed on save", 13, Ui.AXIS, 4);
        line(side, "Watch on first drive", 15, Ui.TEXT, 20).setTypeface(Ui.MEDIUM);
        line(side, "Pops when you lift off in your range\nNone in the first minutes after a start\nLoud bangs or new muffler noise\n"
                + "Stall or hanging idle at a stop\nCoolant temp and fuel trims\nLog the drive in Jeep Dash", 13, Ui.AXIS, 8);
        line(side, "Checked in an emulator, not yet heard on the engine.", 12, Ui.DIM, 16);
    }

    private String fileName() {
        return level == 0 ? "ram-pops-off.bin"
                : ("ram-pops-" + PopsTune.degrees(level) + "deg-" + PopsTune.RANGES[range] + "-" + PopsTune.LENGTHS[length] + ".bin").toLowerCase(Locale.US);
    }

    private void write() {
        try {
            saved = Saver.saveBytes(this, PopsTune.apply(base, level, range, length), fileName());
        } catch (IOException | RuntimeException e) {
            saved = "";
            Toast.makeText(this, "Could not save: " + e.getMessage(), Toast.LENGTH_LONG).show();
        }
        show();
    }

    @Override
    protected void onActivityResult(int req, int res, Intent data) {
        super.onActivityResult(req, res, data);
        if (req != REQ_BIN || res != RESULT_OK || data == null || data.getData() == null) return;
        Uri uri = data.getData();
        try (InputStream in = getContentResolver().openInputStream(uri)) {
            if (in == null) throw new IOException("cannot open the file");
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] buf = new byte[16384];
            int n;
            while ((n = in.read(buf)) > 0 && out.size() <= PopsTune.SIZE) out.write(buf, 0, n);
            byte[] d = out.toByteArray();
            String why = PopsTune.problem(d);
            if (why != null) {
                Toast.makeText(this, why, Toast.LENGTH_LONG).show();
                return;
            }
            Files.write(baseFile().toPath(), d);
            base = d;
            level = PopsTune.level(d);
            length = PopsTune.length(d);
            range = PopsTune.range(d);
            saved = "";
            String p = uri.getLastPathSegment();
            getPreferences(MODE_PRIVATE).edit().putString("name", p == null ? "Ram file" : p.substring(p.lastIndexOf('/') + 1)).apply();
            show();
        } catch (IOException e) {
            Toast.makeText(this, "Cannot read it: " + e.getMessage(), Toast.LENGTH_LONG).show();
        }
    }
}
