package com.strickland.jeeptune.core;

import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.BitSet;
import java.util.Deque;
import java.util.List;
import java.util.Locale;

/**
 * An editing session on a copy of a flash image. The base bytes never change; edits go to a working copy, only at
 * addresses the def names as table cells or scalars, with undo and redo. Export gives a new byte array with the
 * checksum fixed. Nothing here talks to a dongle or an engine computer.
 */
public final class CalEdit {
    public enum Op { ADD, PERCENT, SET, SMOOTH, STOCK }

    private static final class Step {
        final String label;
        final int[] addr;
        final byte[] before, after;
        Step(String label, int[] addr, byte[] before, byte[] after) {
            this.label = label;
            this.addr = addr;
            this.before = before;
            this.after = after;
        }
    }

    /** What changed in one table or scalar, for the changes list. */
    public static final class Change {
        public final CalDef.TableDef table;      // one of these two is set
        public final CalDef.ScalarDef scalar;
        public final int cells, firstRow, firstCol;
        public final double minDelta, maxDelta;
        public final String name, text;

        Change(CalDef.TableDef table, CalDef.ScalarDef scalar, int cells, int firstRow, int firstCol, double minDelta, double maxDelta, String name, String text) {
            this.table = table;
            this.scalar = scalar;
            this.cells = cells;
            this.firstRow = firstRow;
            this.firstCol = firstCol;
            this.minDelta = minDelta;
            this.maxDelta = maxDelta;
            this.name = name;
            this.text = text;
        }
    }

    public static final class Export {
        public final byte[] bytes;
        public final String sha256, report;
        public final int spareBefore, spareAfter;
        Export(byte[] bytes, String sha256, String report, int spareBefore, int spareAfter) {
            this.bytes = bytes;
            this.sha256 = sha256;
            this.report = report;
            this.spareBefore = spareBefore;
            this.spareAfter = spareAfter;
        }
    }

    public final CalDef def;
    private final byte[] base, work;
    private final CalImage baseImage, workImage;
    private final BitSet editable = new BitSet();
    private final Deque<Step> undo = new ArrayDeque<>(), redo = new ArrayDeque<>();
    private static final int MAX_UNDO = 200;
    /** Cells the last edit could not move all the way because the stored number hit its limit. */
    public int lastClamped;

    public CalEdit(byte[] baseBytes, CalDef def) {
        this.def = def;
        this.base = baseBytes.clone();
        this.work = baseBytes.clone();
        this.baseImage = new CalImage(base, def);
        this.workImage = new CalImage(work, def);
        for (CalDef.TableDef t : def.tables) {
            CalTable ct = baseImage.table(t);
            if (!ct.ok()) continue;
            for (int[] row : ct.addr) for (int a : row) editable.set(a, a + ct.cellSize);
        }
        for (CalDef.ScalarDef s : def.scalars) if (s.addr + s.size() <= base.length) editable.set(s.addr, s.addr + s.size());
        int t = Checksum.target(base);
        if (t >= 0) editable.clear(t);
        editable.clear(Checksum.SPARE);
        for (int a : CalImage.PART_ADDRS) editable.clear(a, a + CalImage.PART_BYTES);
    }

    /** Picks up a saved working copy. Throws when it differs from the base anywhere an edit could not have made. */
    public static CalEdit resume(byte[] baseBytes, byte[] saved, CalDef def) {
        CalEdit e = new CalEdit(baseBytes, def);
        if (saved.length != e.base.length) throw new IllegalArgumentException("Saved edit is a different size than the file");
        for (int i = 0; i < saved.length; i++) {
            if (saved[i] != e.base[i] && !e.editable.get(i)) throw new IllegalArgumentException(String.format("Saved edit differs outside the tables at 0x%05X", i));
        }
        System.arraycopy(saved, 0, e.work, 0, saved.length);
        return e;
    }

    /** The edited image (live view of the working copy) and the untouched one. */
    public CalImage image() { return workImage; }
    public CalImage baseImage() { return baseImage; }
    public byte[] workCopy() { return work.clone(); }

    public boolean canUndo() { return !undo.isEmpty(); }
    public boolean canRedo() { return !redo.isEmpty(); }
    public String undoLabel() { return undo.isEmpty() ? "" : undo.peek().label; }

    public boolean dirty() { return !Arrays.equals(base, work); }

    public int changedBytes() {
        int n = 0;
        for (int i = 0; i < base.length; i++) if (base[i] != work[i]) n++;
        return n;
    }

    // ---------- edits ----------

    public static int minRaw(CalTable t) { return t.signed ? -128 : 0; }
    public static int maxRaw(CalTable t) { return t.cellSize == 2 ? 65535 : (t.signed ? 127 : 255); }

    /** The value one step of the stored number is worth (0.5 deg for spark, 0.0044 ms for fuel). */
    public static double rawStep(CalTable t) {
        CalDef.Scale s = t.curve ? t.def.yScale : t.def.scale;
        return Math.abs(s.apply(1) - s.apply(0));
    }

    /**
     * Applies one operation to the given cells ({row, col} each) as a single undo step. ADD and SET take an amount in
     * the table's unit, PERCENT a percentage of the value; SMOOTH averages each cell with its neighbours; STOCK puts
     * the base file's numbers back. Returns how many cells changed.
     */
    public int edit(CalDef.TableDef td, List<int[]> cells, Op op, double amount) {
        CalTable t = workImage.table(td), b = baseImage.table(td);
        lastClamped = 0;
        if (!t.ok() || !b.ok() || cells.isEmpty()) return 0;
        CalDef.Scale sc = t.curve ? td.yScale : td.scale;
        int lo = minRaw(t), hi = maxRaw(t);
        List<int[]> writes = new ArrayList<>();          // {addr, raw}
        boolean[][] seen = new boolean[t.rows][t.cols];
        for (int[] rc : cells) {
            int r = rc[0], c = rc[1];
            if (r < 0 || c < 0 || r >= t.rows || c >= t.cols || seen[r][c]) continue;
            seen[r][c] = true;
            int old = t.raw[r][c];
            double want;
            switch (op) {
                case ADD: want = sc.invert(t.val[r][c] + amount); break;
                case PERCENT: want = sc.op == '*' || sc.op == '/' ? old * (1 + amount / 100.0) : sc.invert(t.val[r][c] * (1 + amount / 100.0)); break;
                case SET: want = sc.invert(amount); break;
                case SMOOTH: {
                    double sum = old;
                    int n = 1;
                    if (r > 0) { sum += t.raw[r - 1][c]; n++; }
                    if (r < t.rows - 1) { sum += t.raw[r + 1][c]; n++; }
                    if (c > 0) { sum += t.raw[r][c - 1]; n++; }
                    if (c < t.cols - 1) { sum += t.raw[r][c + 1]; n++; }
                    want = sum / n;
                    break;
                }
                default: want = b.raw[r][c]; break;
            }
            long nr = Math.round(want);
            if (nr < lo || nr > hi) { lastClamped++; nr = Math.max(lo, Math.min(hi, nr)); }
            if (nr != old) writes.add(new int[]{t.addr[r][c], (int) nr});
        }
        if (writes.isEmpty()) return 0;
        int size = t.cellSize;
        int[] addr = new int[writes.size() * size];
        byte[] after = new byte[addr.length];
        for (int i = 0; i < writes.size(); i++) {
            int a = writes.get(i)[0], v = writes.get(i)[1];
            for (int k = 0; k < size; k++) {
                addr[i * size + k] = a + k;
                after[i * size + k] = (byte) (v >> (8 * (size - 1 - k)));
            }
        }
        commit(label(td, t, writes.size(), op, amount), addr, after);
        return writes.size();
    }

    private static String label(CalDef.TableDef td, CalTable t, int n, Op op, double amount) {
        String cells = n + (n == 1 ? " cell" : " cells"), what;
        switch (op) {
            case ADD: what = signed(amount, t.unit, Math.max(t.dec, 1)); break;
            case PERCENT: what = String.format(Locale.US, "%+.1f%%", amount); break;
            case SET: what = "set to " + Units.format(amount, t.unit, t.dec) + " " + t.unit; break;
            case SMOOTH: what = "smoothed"; break;
            default: what = "back to stock"; break;
        }
        return td.cleanName() + ": " + cells + " " + what;
    }

    static String signed(double v, String unit, int dec) {
        return String.format(Locale.US, "%+." + dec + "f %s", v, unit);
    }

    /** Sets a scalar's stored number (clamped to what fits). Returns true when it changed. */
    public boolean setScalar(CalDef.ScalarDef s, long raw) {
        long max = (1L << (8 * s.size())) - 1;
        raw = Math.max(0, Math.min(max, raw));
        CalImage.Scalar now = workImage.scalar(s);
        if (now.error != null || now.raw == raw) return false;
        int[] addr = new int[s.size()];
        byte[] after = new byte[s.size()];
        for (int k = 0; k < addr.length; k++) {
            addr[k] = s.addr + k;
            after[k] = (byte) (raw >> (8 * (addr.length - 1 - k)));
        }
        commit(s.cleanName() + ": " + now.raw + " to " + raw, addr, after);
        return true;
    }

    /** Sets a scalar from a value in its unit (5300 rpm). */
    public boolean setScalarValue(CalDef.ScalarDef s, double value) { return setScalar(s, Math.round(s.scale.invert(value))); }

    public boolean revertScalar(CalDef.ScalarDef s) { return setScalar(s, baseImage.scalar(s).raw); }

    /** Puts every cell of one table back to the base file's numbers (one undo step). */
    public int revertTable(CalDef.TableDef td) {
        CalTable t = workImage.table(td);
        if (!t.ok()) return 0;
        List<int[]> all = new ArrayList<>();
        for (int r = 0; r < t.rows; r++) for (int c = 0; c < t.cols; c++) all.add(new int[]{r, c});
        return edit(td, all, Op.STOCK, 0);
    }

    /** Puts everything back to the base file (one undo step). */
    public boolean revertAll() {
        List<Integer> at = new ArrayList<>();
        for (int i = 0; i < base.length; i++) if (base[i] != work[i]) at.add(i);
        if (at.isEmpty()) return false;
        int[] addr = new int[at.size()];
        byte[] after = new byte[addr.length];
        for (int i = 0; i < addr.length; i++) { addr[i] = at.get(i); after[i] = base[addr[i]]; }
        commit("Everything back to stock", addr, after);
        return true;
    }

    private void commit(String label, int[] addr, byte[] after) {
        byte[] before = new byte[addr.length];
        for (int i = 0; i < addr.length; i++) {
            if (!editable.get(addr[i])) throw new IllegalStateException(String.format("0x%05X is not an editable table byte", addr[i]));
            before[i] = work[addr[i]];
        }
        for (int i = 0; i < addr.length; i++) work[addr[i]] = after[i];
        undo.push(new Step(label, addr, before, after));
        while (undo.size() > MAX_UNDO) undo.removeLast();
        redo.clear();
    }

    public String undo() {
        if (undo.isEmpty()) return null;
        Step s = undo.pop();
        for (int i = 0; i < s.addr.length; i++) work[s.addr[i]] = s.before[i];
        redo.push(s);
        return s.label;
    }

    public String redo() {
        if (redo.isEmpty()) return null;
        Step s = redo.pop();
        for (int i = 0; i < s.addr.length; i++) work[s.addr[i]] = s.after[i];
        undo.push(s);
        return s.label;
    }

    // ---------- what changed ----------

    public boolean tableChanged(CalDef.TableDef td) {
        CalTable t = workImage.table(td);
        if (!t.ok()) return false;
        for (int i = t.start; i < t.end; i++) if (base[i] != work[i]) return true;
        return false;
    }

    public List<Change> changes() {
        List<Change> out = new ArrayList<>();
        for (CalDef.TableDef td : def.tables) {
            CalTable t = workImage.table(td), b = baseImage.table(td);
            if (!t.ok() || !b.ok()) continue;
            int n = 0, fr = -1, fc = -1;
            double lo = Double.MAX_VALUE, hi = -Double.MAX_VALUE;
            for (int r = 0; r < t.rows; r++) for (int c = 0; c < t.cols; c++) {
                if (t.raw[r][c] == b.raw[r][c]) continue;
                if (n++ == 0) { fr = r; fc = c; }
                double d = t.val[r][c] - b.val[r][c];
                lo = Math.min(lo, d);
                hi = Math.max(hi, d);
            }
            if (n == 0) continue;
            int dec = Math.max(t.dec, 1);
            String delta = Math.abs(lo - hi) < 1e-9 ? signed(lo, t.unit, dec) : signed(lo, "", dec).trim() + " to " + signed(hi, t.unit, dec);
            out.add(new Change(td, null, n, fr, fc, lo, hi, td.cleanName(), n + (n == 1 ? " cell, " : " cells, ") + delta));
        }
        for (CalDef.ScalarDef s : def.scalars) {
            CalImage.Scalar now = workImage.scalar(s), was = baseImage.scalar(s);
            if (now.error != null || now.raw == was.raw) continue;
            out.add(new Change(null, s, 1, 0, 0, now.value - was.value, now.value - was.value, s.cleanName(), was.valueText() + " to " + now.valueText()));
        }
        return out;
    }

    // ---------- export ----------

    /**
     * A new image with the edits and the checksum fixed. Refuses (throws) unless every changed byte is a table or
     * scalar byte or the checksum spare byte, the part number is untouched and the self-test sum passes.
     */
    public Export export(String baseName) {
        byte[] out = work.clone();
        int spareBefore = out[Checksum.SPARE] & 0xFF;
        int spareAfter = Checksum.fix(out);
        if (out.length != base.length) throw new IllegalStateException("Size changed");
        for (int i = 0; i < out.length; i++) {
            if (out[i] != base[i] && i != Checksum.SPARE && !editable.get(i))
                throw new IllegalStateException(String.format("Unexpected change at 0x%05X", i));
        }
        CalImage img = new CalImage(out, def);
        for (int a : CalImage.PART_ADDRS) {
            String x = img.bcd(a, CalImage.PART_BYTES), y = baseImage.bcd(a, CalImage.PART_BYTES);
            if (x == null ? y != null : !x.equals(y)) throw new IllegalStateException("Part number changed");
        }
        Checksum.Status st = Checksum.check(out);
        if (!st.ok) throw new IllegalStateException(st.text);
        StringBuilder sb = new StringBuilder();
        sb.append("Jeep Tune edited calibration\n");
        sb.append("Made from: ").append(baseName).append("\n");
        sb.append("Base SHA-256: ").append(baseImage.sha256()).append("\n");
        sb.append("This file SHA-256: ").append(img.sha256()).append("\n");
        sb.append(String.format(Locale.US, "Checksum: sum %02X matches byte at 0x%05X; spare byte 0x%05X %02X to %02X\n", st.sum, st.target, Checksum.SPARE, spareBefore, spareAfter));
        sb.append("Not sent to any engine computer by this app.\n\nChanges\n");
        for (Change c : changes()) sb.append("- ").append(c.name).append(": ").append(c.text).append("\n");
        List<Risk.Flag> flags = Risk.analyze(workImage, baseImage);
        sb.append("\nFlags\n");
        if (flags.isEmpty()) sb.append("- none\n");
        for (Risk.Flag f : flags) sb.append("- ").append(f.level).append(": ").append(f.text).append("\n");
        sb.append("\nCells\n");
        for (String l : ImageDiff.compare(img, baseImage).lines(2000)) sb.append(l).append("\n");
        return new Export(out, img.sha256(), sb.toString(), spareBefore, spareAfter);
    }
}
