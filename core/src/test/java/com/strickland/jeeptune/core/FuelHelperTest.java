package com.strickland.jeeptune.core;

import java.io.File;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.ArrayList;
import java.util.List;

/**
 * The part-throttle fuel helper on the synthetic image. The logs here are built only to exercise the rules (what is
 * left out, the cap, the flags); when JEEP_DRIVE_LOG names a real Jeep Dash drive log the helper also runs on it.
 */
public class FuelHelperTest {
    static final String HEAD = "time_ms,rpm,spark,iat,throttle,map_kpa,stft,ltft,inj_ms,coolant\n";

    /** n seconds at one rpm / MAP, 1 sample a second, short-term trim wobbling +/- wob around stft so it is not frozen. */
    static SimLog steady(int n, double rpm, double map, double stft, double wob, double ltft, double coolant, double inj) {
        StringBuilder sb = new StringBuilder(HEAD);
        for (int i = 0; i < n; i++) {
            double s = stft + (i % 2 == 0 ? wob : -wob);
            sb.append(i * 1000).append(',').append(rpm).append(",20,100,13.7,").append(map).append(',')
                    .append(s).append(',').append(ltft).append(',').append(inj).append(',').append(coolant).append('\n');
        }
        return SimLog.parse(sb.toString());
    }

    static CalImage img() {
        CalDef d = CalTest.realDef();
        return new CalImage(EditTest.image(d), d);
    }

    public static void cruiseLeanTrimsSuggestMoreFuelWithCap() {
        FuelHelper.Result r = FuelHelper.analyze(img(), steady(60, 1700, 52.7, 4, 2, 2, 190, 5));
        T.ok(r.ok(), "ran");
        T.ok(!r.cells.isEmpty(), "has suggestions");
        FuelHelper.Cell c = r.cells.get(0);
        T.near(6, c.errPct, 0.01, "mean total trim");
        T.near(5, c.suggestPct, 1e-9, "held to the cap");
        T.ok(c.capped && !c.lean && c.selected, "capped, rich-direction, ticked");
        T.eq(FuelHelper.Confidence.HIGH, c.conf, "60 s is high confidence");
        T.near(60, r.usedSeconds, 1e-6, "all used");
    }

    public static void smallTrimsAreNoise() {
        FuelHelper.Result r = FuelHelper.analyze(img(), steady(60, 1700, 52.7, 0.4, 1, 0.5, 190, 5));
        T.ok(r.cells.isEmpty(), "under the deadband, nothing suggested");
    }

    public static void leftOutSamplesDoNotCount() {
        FuelHelper.Result cold = FuelHelper.analyze(img(), steady(60, 1700, 52.7, 4, 2, 2, 120, 5));
        T.ok(cold.cells.isEmpty() && cold.coldS > 59, "cold engine is open loop");
        FuelHelper.Result open = FuelHelper.analyze(img(), steady(60, 3000, 92, 4, 2, 2, 190, 5));
        T.ok(open.cells.isEmpty() && open.openLoopS > 59, "high MAP is open loop");
        FuelHelper.Result cut = FuelHelper.analyze(img(), steady(60, 1700, 20, 4, 2, 2, 190, 0.1));
        T.ok(cut.cells.isEmpty() && cut.cutS > 59, "fuel cut");
        FuelHelper.Result frozen = FuelHelper.analyze(img(), steady(60, 1700, 52.7, 4, 0, 2, 190, 5));
        T.ok(frozen.cells.isEmpty() && frozen.frozenS > 59, "a trim that never moves is frozen, not measured");
    }

    public static void carriedForwardTrimsAreNotCounted() {
        StringBuilder sb = new StringBuilder(HEAD);
        for (int i = 0; i < 40; i++) {
            sb.append(i * 1000).append(",1700,20,100,13.7,52.7,");
            if (i % 5 == 0) sb.append(i % 10 == 0 ? "6" : "2").append(",2,5,190\n"); else sb.append(",,5,190\n");
        }
        FuelHelper.Result r = FuelHelper.analyze(img(), SimLog.parse(sb.toString()));
        T.near(8, r.usedSeconds, 1e-6, "only the freshly read rows (8 of 40) count");
        T.near(40, r.totalSeconds, 1e-6, "total");
    }

    public static void transientsAreLeftOut() {
        StringBuilder sb = new StringBuilder(HEAD);
        for (int i = 0; i < 20; i++) {
            double map = 40 + (i % 2) * 30;
            sb.append(i * 1000).append(",1700,20,100,13.7,").append(map).append(',').append(i % 2 == 0 ? 5 : 3).append(",2,5,190\n");
        }
        FuelHelper.Result r = FuelHelper.analyze(img(), SimLog.parse(sb.toString()));
        T.ok(r.usedSeconds < 1 && r.transientS > 15, "MAP jumping 30 kPa a second is not steady");
    }

    public static void richIdleLooksMechanicalAndStartsUnticked() {
        FuelHelper.Result r = FuelHelper.analyze(img(), steady(90, 700, 48, -10, 2, -3, 190, 3));
        T.ok(r.ok() && !r.cells.isEmpty(), "ran");
        boolean danger = false, vac = false;
        for (FuelHelper.Warning w : r.warnings) {
            if (w.level == Risk.Level.DANGER && w.text.contains("mechanical")) danger = true;
            if (w.text.contains("Idle MAP averaged 48")) vac = true;
        }
        T.ok(danger, "idle trims of -13 percent are called mechanical");
        T.ok(vac, "idle MAP warning");
        for (FuelHelper.Cell c : r.cells) T.ok(c.idle && c.mech && c.lean && !c.selected, "idle cells held back");
        T.near(-5, r.cells.get(0).suggestPct, 1e-9, "still shows the capped number");
    }

    public static void leaningUnderLoadIsFlagged() {
        FuelHelper.Result r = FuelHelper.analyze(img(), steady(60, 2000, 70, -4, 2, -1, 190, 6));
        FuelHelper.Cell c = r.cells.get(0);
        T.ok(c.lean && c.level == Risk.Level.CAUTION && c.note.contains("knock"), "knock-prone flag at 70 kPa");
        T.near(-5, c.suggestPct, 1e-9, "cap");
        FuelHelper.Result lo = FuelHelper.analyze(img(), steady(60, 2000, 40, -4, 2, -1, 190, 6));
        T.ok(lo.cells.get(0).lean && lo.cells.get(0).level == Risk.Level.NOTE, "light lean at low load is a note");
    }

    public static void applyMovesFuelAOnlyAndUndoes() {
        CalDef d = CalTest.realDef();
        CalEdit e = new CalEdit(EditTest.image(d), d);
        FuelHelper.Result r = FuelHelper.analyze(e.image(), steady(60, 1700, 52.7, 4, 2, 2, 190, 5));
        FuelHelper.Cell c = r.cells.get(0);
        double a0 = e.image().table(d.table("fuelA")).valAt(c.row, c.col), b0 = e.image().table(d.table("fuelB")).valAt(c.row, c.col);
        List<FuelHelper.Cell> pick = new ArrayList<>();
        for (FuelHelper.Cell x : r.cells) if (x.selected) pick.add(x);
        T.ok(FuelHelper.apply(e, pick) >= 1, "changed cells");
        T.near(a0 * 1.05, e.image().table(d.table("fuelA")).valAt(c.row, c.col), a0 * 0.002, "fuel A +5%");
        T.near(b0, e.image().table(d.table("fuelB")).valAt(c.row, c.col), 1e-9, "fuel B untouched (EGR-on table, never read)");
        T.ok(e.dirty() && e.canUndo(), "an ordinary undoable edit");
        while (e.canUndo()) e.undo();
        T.ok(!e.dirty(), "undo puts it all back");
    }

    public static void lowSampleCellsStartUnticked() {
        FuelHelper.Result r = FuelHelper.analyze(img(), steady(6, 1700, 52.7, 4, 2, 2, 190, 5));
        T.ok(!r.cells.isEmpty(), "6 s is enough to show");
        for (FuelHelper.Cell c : r.cells) T.ok(c.conf == FuelHelper.Confidence.LOW && !c.selected, "but low confidence is not ticked");
    }

    /** Runs only when JEEP_DRIVE_LOG names a real Jeep Dash drive log. Prints the findings. */
    public static void realDriveLog() throws java.io.IOException {
        String lp = System.getenv("JEEP_DRIVE_LOG");
        if (lp == null || !new File(lp).exists()) return;
        SimLog log = SimLog.parse(new String(Files.readAllBytes(new File(lp).toPath()), StandardCharsets.UTF_8));
        FuelHelper.Result r = FuelHelper.analyze(img(), log);
        T.ok(r.ok(), "real log analysed: " + r.error);
        System.out.printf("real log: %d suggestions, used %s of %s%n", r.cells.size(), FuelHelper.dur(r.usedSeconds), FuelHelper.dur(r.totalSeconds));
        for (FuelHelper.Warning w : r.warnings) System.out.println("  [" + w.level + "] " + w.text);
        for (FuelHelper.Cell c : r.cells) System.out.printf("  %5.0f rpm x %3.0f kPa  %+5.1f%% (wanted %+5.1f)  %s %s %.0fs%n", c.rpm, c.kpa, c.suggestPct, c.errPct, c.conf, c.selected ? "ticked" : "held", c.seconds);
    }
}
