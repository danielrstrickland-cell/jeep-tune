package com.strickland.jeeptune.core;

import java.io.File;
import java.nio.file.Files;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;

/**
 * The table editor's core: edits, undo, checksum fix, risk flags and export, on the synthetic image. When the
 * environment variable JEEP_STOCK_BIN points at a real stock read (never in the repo), realStock* also run on it.
 */
public class EditTest {
    static byte[] image(CalDef d) {
        byte[] b = CalTest.image(d);
        b[0x0202] = 0x27;
        b[0x0203] = 0x3F;                       // pointer the self-test follows: 0x273F + 3 = 0x2742
        b[Checksum.SPARE] = (byte) 0xFF;
        Checksum.fix(b);
        return b;
    }

    static List<int[]> cells(int... rc) {
        List<int[]> l = new ArrayList<>();
        for (int i = 0; i < rc.length; i += 2) l.add(new int[]{rc[i], rc[i + 1]});
        return l;
    }

    public static void checksumFindsTargetAndFixes() {
        CalDef d = CalTest.realDef();
        byte[] b = image(d);
        T.eq(0x2742, Checksum.target(b), "target from pointer");
        T.ok(Checksum.check(b).ok, "balanced");
        b[0x286B] += 7;
        T.ok(!Checksum.check(b).ok, "edit breaks it");
        byte[] before = b.clone();
        Checksum.fix(b);
        T.ok(Checksum.check(b).ok, "fixed");
        for (int i = 0; i < b.length; i++) if (i != Checksum.SPARE) T.eq(before[i], b[i], "only the spare byte moves");
        T.eq(-1, Checksum.target(new byte[100]), "short file");
    }

    public static void addSetPercentAndUndo() {
        CalDef d = CalTest.realDef();
        byte[] b = image(d);
        CalEdit e = new CalEdit(b, d);
        CalDef.TableDef sa = d.table("sparkA");
        T.ok(!e.dirty() && !e.canUndo(), "clean");
        T.eq(2, e.edit(sa, cells(2, 4, 2, 5, 2, 4), CalEdit.Op.ADD, 2.0), "two cells (duplicate ignored)");
        CalTable t = e.image().table(sa);
        T.eq(26, t.raw[2][4], "raw +4");
        T.near(13.0, t.val[2][4], 1e-9, "+2 deg");
        T.eq(2, e.changedBytes(), "bytes");
        T.ok(e.tableChanged(sa) && !e.tableChanged(d.table("fuelA")), "which table");
        T.eq(1, e.edit(sa, cells(2, 4), CalEdit.Op.SET, 20.0), "set");
        T.eq(40, e.image().table(sa).raw[2][4], "set raw");
        T.ok(e.undo() != null, "undo set");
        T.eq(26, e.image().table(sa).raw[2][4], "after undo");
        T.ok(e.redo() != null, "redo");
        T.eq(40, e.image().table(sa).raw[2][4], "after redo");
        e.undo();
        e.undo();
        T.ok(!e.dirty() && e.canRedo(), "all undone");
        CalDef.TableDef fa = d.table("fuelA");
        int was = e.image().table(fa).raw[3][3];
        e.edit(fa, cells(3, 3), CalEdit.Op.PERCENT, -5);
        T.ok(!e.canRedo(), "new edit clears redo");
        T.eq((int) Math.round(was * 0.95), e.image().table(fa).raw[3][3], "word cell -5%");
        T.eq(0, e.edit(sa, cells(99, 99), CalEdit.Op.ADD, 1), "outside the table");
        T.eq(Arrays.hashCode(b), Arrays.hashCode(e.baseImage().data), "base untouched");
    }

    public static void clampSmoothStockAndSigned() {
        CalDef d = CalTest.realDef();
        CalEdit e = new CalEdit(image(d), d);
        CalDef.TableDef sa = d.table("sparkA");
        e.edit(sa, cells(16, 8), CalEdit.Op.ADD, 500);
        T.eq(255, e.image().table(sa).raw[16][8], "clamped high");
        T.eq(1, e.lastClamped, "clamp count");
        CalDef.TableDef iat = d.table("iatRetard");
        e.edit(iat, cells(1, 1), CalEdit.Op.ADD, -100);
        T.eq(-128, e.image().table(iat).raw[1][1], "signed clamp");
        e.edit(iat, cells(1, 1), CalEdit.Op.SET, -1.5);
        T.eq(-3, e.image().table(iat).raw[1][1], "signed set");
        e.edit(sa, cells(5, 5), CalEdit.Op.SET, 0);
        e.edit(sa, cells(5, 5), CalEdit.Op.SMOOTH, 0);
        T.eq(40, e.image().table(sa).raw[5][5], "mean of self 0 and neighbours 41,59,49,51");
        T.ok(e.revertTable(sa) > 0, "table back to stock");
        T.ok(!e.tableChanged(sa) && e.tableChanged(iat), "only that table");
        CalDef.TableDef cu = d.table("idleSparkPN");
        e.edit(cu, cells(0, 2), CalEdit.Op.ADD, 1.0);
        T.eq(10, e.image().table(cu).raw[0][2], "curve y +2 raw");
        T.ok(e.revertAll(), "all back");
        T.ok(!e.dirty(), "clean again");
        e.undo();
        T.ok(e.dirty(), "revert all is one undo step");
    }

    public static void scalarsAndChangeList() {
        CalDef d = CalTest.realDef();
        CalEdit e = new CalEdit(image(d), d);
        CalDef.ScalarDef rev = d.scalars.get(1), spd = d.scalars.get(3);
        T.ok(e.setScalarValue(rev, 5500), "rev limit");
        T.near(5500, e.image().scalar(rev).value, 1e-9, "value");
        T.ok(!e.setScalarValue(rev, 5500), "same value is no change");
        T.ok(e.setScalar(spd, 29664000L), "u32");
        T.eq(29664000L, e.image().scalar(spd).raw, "u32 raw");
        e.edit(d.table("sparkA"), cells(1, 1, 1, 2), CalEdit.Op.ADD, 1.0);
        List<CalEdit.Change> ch = e.changes();
        T.eq(3, ch.size(), "three entries");
        T.eq("2 cells, +1.0 deg", ch.get(0).text, "table text");
        T.ok(ch.get(1).text.contains("5300 rpm to 5500 rpm"), "scalar text: " + ch.get(1).text);
        T.ok(e.revertScalar(rev), "scalar back");
        T.eq(2, e.changes().size(), "two left");
    }

    public static void flagsKnockLeanRev() {
        CalDef d = CalTest.realDef();
        CalEdit e = new CalEdit(image(d), d);
        T.eq(0, Risk.analyze(e.image(), e.baseImage()).size(), "no edits, no flags");
        CalDef.TableDef sa = d.table("sparkA"), fa = d.table("fuelA");
        e.edit(sa, cells(3, 0), CalEdit.Op.ADD, 1.0);                 // 14.8 kPa column: light load
        List<Risk.Flag> f = Risk.analyze(e.image(), e.baseImage());
        T.eq(1, f.size(), "one flag");
        T.eq(Risk.Level.CAUTION, f.get(0).level, "light load spark is a caution");
        e.edit(sa, cells(3, 8), CalEdit.Op.ADD, 1.0);                 // 105 kPa
        f = Risk.analyze(e.image(), e.baseImage());
        T.eq(Risk.Level.DANGER, f.get(0).level, "high load spark is danger");
        T.ok(f.get(0).text.startsWith("Knock-prone") && f.get(0).text.contains("2 cells"), f.get(0).text);
        e.revertAll();
        e.edit(sa, cells(3, 8), CalEdit.Op.ADD, -2.0);
        T.eq(0, Risk.analyze(e.image(), e.baseImage()).size(), "less spark is not flagged");
        e.edit(fa, cells(10, 8), CalEdit.Op.PERCENT, -6);
        f = Risk.analyze(e.image(), e.baseImage());
        T.ok(f.size() == 1 && f.get(0).kind.equals("lean") && f.get(0).level == Risk.Level.DANGER, "lean at load");
        e.edit(fa, cells(10, 8), CalEdit.Op.STOCK, 0);
        e.edit(fa, cells(10, 0), CalEdit.Op.PERCENT, 6);
        f = Risk.analyze(e.image(), e.baseImage());
        T.ok(f.size() == 1 && f.get(0).level == Risk.Level.NOTE, "richer is a note");
        e.revertAll();
        e.setScalarValue(d.scalars.get(1), 5600);
        e.edit(d.table("iatRetard"), cells(1, 1), CalEdit.Op.ADD, 1.0);
        e.edit(d.table("idleRpmA"), cells(0, 1), CalEdit.Op.ADD, -40);
        f = Risk.analyze(e.image(), e.baseImage());
        String kinds = "";
        for (Risk.Flag x : f) kinds += x.kind + " ";
        T.eq("knock unconfirmed idle unconfirmed rev ", kinds, "kinds");
        T.eq(Risk.Level.DANGER, Risk.worst(f), "worst");
    }

    public static void exportFixesChecksumAndRefusesStrays() {
        CalDef d = CalTest.realDef();
        byte[] b = image(d);
        CalEdit e = new CalEdit(b, d);
        e.edit(d.table("sparkA"), cells(11, 6, 11, 7, 12, 6, 12, 7, 13, 6, 13, 7), CalEdit.Op.ADD, 2.0);
        CalEdit.Export x = e.export("test.bin");
        T.ok(Checksum.check(x.bytes).ok, "exported file passes the self-test");
        T.eq((x.spareBefore - 24) & 0xFF, x.spareAfter, "six cells +4 raw: spare drops 24");
        int diff = 0;
        for (int i = 0; i < b.length; i++) if (b[i] != x.bytes[i]) diff++;
        T.eq(7, diff, "6 cells + spare");
        T.ok(x.report.contains("Knock-prone") && x.report.contains("Not sent to any engine computer"), "report");
        T.ok(new CalImage(x.bytes, d).partCheck().good(), "part number intact");
        T.ok(!Checksum.check(e.workCopy()).ok, "working copy is left as edited");
        CalEdit again = CalEdit.resume(b, e.workCopy(), d);
        T.eq(6, again.changedBytes(), "resume keeps edits");
        byte[] bad = e.workCopy();
        bad[0x100] ^= 1;
        try {
            CalEdit.resume(b, bad, d);
            throw new AssertionError("stray byte accepted");
        } catch (IllegalArgumentException expected) { }
        CalEdit.Export clean = new CalEdit(b, d).export("test.bin");
        T.eq(b, clean.bytes, "no edits: export is identical");
    }

    /** Runs only when JEEP_STOCK_BIN names the real stock read. */
    public static void realStockRoundTrip() throws java.io.IOException {
        String p = System.getenv("JEEP_STOCK_BIN");
        if (p == null || !new File(p).exists()) return;
        CalDef d = CalTest.realDef();
        byte[] b = Files.readAllBytes(new File(p).toPath());
        T.eq(d.imageSha256, new CalImage(b, d).sha256(), "the def's reference image");
        Checksum.Status st = Checksum.check(b);
        T.ok(st.ok && st.target == 0x2742 && st.stored == 0x19 && st.spare == 0xFF, "stock checksum: " + st.text);
        CalEdit e = new CalEdit(b, d);
        CalDef.TableDef sa = d.table("sparkA");
        T.near(30.0, e.image().table(sa).val[12][6], 1e-9, "3209 rpm x 79 kPa stock spark");
        e.edit(sa, cells(11, 6, 11, 7, 12, 6, 12, 7, 13, 6, 13, 7), CalEdit.Op.ADD, 2.0);
        e.setScalarValue(d.scalars.get(1), 5500);
        e.edit(d.table("fuelA"), cells(14, 8), CalEdit.Op.PERCENT, -3);
        CalEdit.Export x = e.export("stock.bin");
        T.ok(Checksum.check(x.bytes).ok, "edited real image passes the self-test");
        T.near(32.0, new CalImage(x.bytes, d).table(sa).val[12][6], 1e-9, "edited cell");
        T.eq(5500L, Math.round(new CalImage(x.bytes, d).scalar(d.scalars.get(1)).value), "rev limit");
        List<Risk.Flag> f = Risk.analyze(e.image(), e.baseImage());
        T.eq(Risk.Level.DANGER, Risk.worst(f), "flags");
        System.out.println(x.report);
        e.revertAll();
        T.eq(b, e.export("stock.bin").bytes, "back to stock is byte-identical to the stock read");
    }
}
