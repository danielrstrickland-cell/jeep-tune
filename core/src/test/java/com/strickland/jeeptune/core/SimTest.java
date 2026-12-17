package com.strickland.jeeptune.core;

import java.io.File;
import java.nio.file.Files;

/**
 * The simulator's core: log reading, drive replay and the estimated dyno, on the synthetic image. When JEEP_STOCK_BIN
 * names the real stock read (never in the repo), realStock* check the dyno against the factory rating, and when
 * JEEP_DRIVE_LOG names a real Jeep Dash drive log they replay it too.
 */
public class SimTest {
    static final String HEAD = "time_ms,rpm,spark,iat,throttle,map_kpa,stft,ltft,inj_ms\n";

    /** One sample a second sitting at one rpm / MAP point; slow channels only on the first row, like the real logs. */
    static SimLog steady(int n, double rpm, double map, double stft, double ltft, double iat) {
        StringBuilder sb = new StringBuilder("# profile=jeep\n").append(HEAD);
        for (int i = 0; i < n; i++) {
            sb.append(i * 1000).append(',').append(rpm).append(',');
            if (i == 0) sb.append("20,").append(iat).append(",13.7,"); else sb.append(",,,");
            sb.append(map).append(',').append(stft).append(',').append(ltft).append(",5.0\n");
        }
        return SimLog.parse(sb.toString());
    }

    public static void logCarriesSlowChannelsAndSkipsRowsWithoutRpm() {
        SimLog l = SimLog.parse("# x\n" + HEAD
                + "0,700,10,150,13.7,48,1,-10,5\n"
                + "1000,710,,,,49,,,5.1\n"
                + "2000,,,,,50,,,\n"
                + "9000,720,,,,47,,,5.2\n"
                + "30000,730,,,,47,,,5.2\n");
        T.eq(4, l.count(), "row without rpm dropped");
        T.near(150, l.get(SimLog.IAT, 1), 1e-9, "iat carried");
        T.ok(l.sparkFresh[0] && !l.sparkFresh[1], "fresh spark only where read");
        T.near(-10, l.get(SimLog.LTFT, 2), 1e-9, "ltft carried 9 s");
        T.ok(Double.isNaN(l.get(SimLog.LTFT, 3)), "not carried past the hold time");
        T.near(1.0, l.dt(0), 1e-9, "dt");
        T.near(2.0, l.dt(1), 1e-9, "gap capped at 2 s");
        T.ok(l.has[SimLog.INJ] && !l.has[SimLog.COOLANT], "which columns exist");
    }

    public static void sameFilesReplayClean() {
        CalDef d = CalTest.realDef();
        byte[] b = EditTest.image(d);
        SimReplay r = SimReplay.run(new CalImage(b, d), new CalImage(b.clone(), d), steady(30, 1700, 52.7, 0, -10, 120));
        T.ok(r.ok(), "ran");
        T.near(30, r.runSeconds, 1e-6, "run time");
        T.near(0, r.changedSeconds, 1e-9, "nothing changed");
        T.eq(0, r.changedCells, "cells");
        T.near(30, r.cells[4][4].seconds, 1e-6, "time lands in the 1700 x 52.7 cell");
        T.eq("cover", r.flags.get(0).kind, "says the files match");
    }

    public static void fuelCutInClosedLoopPredictsTrim() {
        CalDef d = CalTest.realDef();
        CalEdit e = new CalEdit(EditTest.image(d), d);
        e.edit(d.table("fuelA"), EditTest.cells(4, 4), CalEdit.Op.PERCENT, -10);
        SimReplay r = SimReplay.run(e.baseImage(), e.image(), steady(30, 1700, 52.7, 0, -10, 120));
        T.near(30, r.changedSeconds, 1e-6, "whole log in the edited cell");
        T.near(-10, r.cells[4][4].fuelPct, 0.1, "fuel change");
        T.near(-10, r.trimLoggedAvg, 1e-6, "logged trim");
        T.near(0, r.trimPredAvg, 0.15, "trim predicted back to zero");
        T.near(0, r.leanLoadSeconds, 1e-9, "closed loop, so not a lean-under-load case");
        SimReplay.Flag f = r.flags.get(0);
        T.ok(f.kind.equals("trim") && f.estimated && f.level == Risk.Level.NOTE, "trim note, marked estimated");
        // The same cut where trims are already at zero pushes them lean-side instead.
        SimReplay r2 = SimReplay.run(e.baseImage(), e.image(), steady(30, 1700, 52.7, 0, 16, 120));
        T.ok(r2.trimPredAvg > 25 && r2.flags.get(0).level == Risk.Level.DANGER, "past the assumed trim limit");
    }

    public static void fuelCutUnderLoadIsLean() {
        CalDef d = CalTest.realDef();
        CalEdit e = new CalEdit(EditTest.image(d), d);
        e.edit(d.table("fuelA"), EditTest.cells(4, 7), CalEdit.Op.PERCENT, -10);
        SimReplay r = SimReplay.run(e.baseImage(), e.image(), steady(20, 1700, 92.3, 0, 0, 120));
        T.near(20, r.leanLoadSeconds, 1e-6, "open loop time");
        T.near(SimModel.WOT_AFR / 0.9, r.worstAfr, 0.05, "estimated air/fuel");
        T.ok(r.flags.get(0).kind.equals("lean") && r.flags.get(0).level == Risk.Level.DANGER && r.flags.get(0).estimated, "lean danger");
        T.eq(1, r.changedVisited, "visited");
    }

    public static void sparkAddedUnderLoadIsKnockProne() {
        CalDef d = CalTest.realDef();
        CalEdit e = new CalEdit(EditTest.image(d), d);
        e.edit(d.table("sparkA"), EditTest.cells(4, 6, 10, 6), CalEdit.Op.ADD, 2);
        SimReplay cool = SimReplay.run(e.baseImage(), e.image(), steady(10, 1700, 79.1, 0, 0, 100));
        T.near(10, cool.knockSeconds, 1e-6, "time with added timing under load");
        T.near(2, cool.maxSparkAdd, 0.01, "how much");
        T.eq(Risk.Level.CAUTION, cool.flags.get(0).level, "cool air below 80 kPa: caution");
        SimReplay hot = SimReplay.run(e.baseImage(), e.image(), steady(10, 1700, 79.1, 0, 0, 150));
        T.eq(Risk.Level.DANGER, hot.flags.get(0).level, "hot intake air: danger");
        T.ok(!hot.flags.get(0).estimated, "timing and temperature are real, not estimated");
        T.eq("cover", hot.flags.get(hot.flags.size() - 1).kind, "one edited cell never reached");
        SimReplay light = SimReplay.run(e.baseImage(), e.image(), steady(10, 1700, 39.5, 0, 0, 150));
        T.near(0, light.knockSeconds, 1e-9, "light load does not count");
    }

    public static void modelCurvesPeakWhereTheyShould() {
        T.near(1, SimModel.sparkEff(SimModel.mbt(3000), 3000), 1e-9, "best timing");
        T.ok(SimModel.sparkEff(SimModel.mbt(3000) - 10, 3000) < 0.95, "10 deg short costs about 5 percent");
        T.ok(SimModel.sparkEff(SimModel.mbt(3000) + 4, 3000) < 1, "past best timing loses too");
        T.near(1, SimModel.lambdaEff(0.86), 1e-9, "best mixture");
        T.ok(SimModel.lambdaEff(1.0) < SimModel.lambdaEff(0.9) && SimModel.lambdaEff(0.7) < 1, "falls both sides");
        T.ok(SimModel.lines().length >= 6, "estimates are listed for the screen");
    }

    public static void dynoComparesTwoFiles() {
        CalDef d = CalTest.realDef();
        byte[] b = EditTest.image(d);
        SimDyno same = SimDyno.run(new CalImage(b, d), new CalImage(b.clone(), d));
        T.ok(same.ok() && same.rpm.length > 20, "ran");
        for (int i = 0; i < same.rpm.length; i++) T.near(same.tqStock[i], same.tqCur[i], 1e-9, "same file, same curve");
        T.ok(!same.timingAdded && !same.leaner, "no flags");
        T.near(same.zeroSixtyStock, same.zeroSixtyCur, 1e-9, "same 0-60");
        // Leaner at wide throttle from an assumed 12.8:1 loses torque in the model and is flagged.
        CalEdit e = new CalEdit(b, d);
        java.util.List<int[]> wot = new java.util.ArrayList<>();
        for (int r = 0; r < 17; r++) { wot.add(new int[]{r, 7}); wot.add(new int[]{r, 8}); }
        e.edit(d.table("fuelA"), wot, CalEdit.Op.PERCENT, -8);
        SimDyno lean = SimDyno.run(e.baseImage(), e.image());
        T.ok(lean.leaner && lean.leanestAfr > 13.7, "leaner flagged with the estimated ratio");
        T.ok(lean.peakTqCur < lean.peakTqStock && lean.maxLossTq < 0, "torque falls");
        T.ok(lean.zeroSixtyCur > lean.zeroSixtyStock, "slower");
    }

    /** Runs only when JEEP_STOCK_BIN names the real stock read. */
    public static void realStockDynoMatchesFactoryRating() throws java.io.IOException {
        String p = System.getenv("JEEP_STOCK_BIN");
        if (p == null || !new File(p).exists()) return;
        CalDef d = CalTest.realDef();
        CalEdit e = new CalEdit(Files.readAllBytes(new File(p).toPath()), d);
        SimDyno s = SimDyno.run(e.baseImage(), e.image());
        int i32 = 20, i40 = 28;                       // 1200 + 100 * i
        T.near(3200, s.rpm[i32], 1e-9, "index");
        T.near(SimModel.RATED_TQ, s.tqStock[i32], 2.5, "345 lb-ft at 3200");
        T.near(SimModel.RATED_HP, s.hpStock[i40], 2.5, "245 hp at 4000");
        T.ok(s.zeroSixtyStock > 6 && s.zeroSixtyStock < 10, "0-60 in a believable range: " + s.zeroSixtyStock);
        // +3 deg where stock is well short of estimated best timing gains a little; the flag says it needs no ping.
        e.edit(d.table("sparkA"), EditTest.cells(12, 7, 12, 8, 13, 7, 13, 8), CalEdit.Op.ADD, 3);
        SimDyno a = SimDyno.run(e.baseImage(), e.image());
        T.ok(a.timingAdded && a.maxGainTq > 2 && a.maxGainTq < 25, "small gain: " + a.maxGainTq);
        String lp = System.getenv("JEEP_DRIVE_LOG");
        if (lp == null || !new File(lp).exists()) return;
        SimLog log = SimLog.parse(new String(Files.readAllBytes(new File(lp).toPath()), java.nio.charset.StandardCharsets.UTF_8));
        SimReplay r = SimReplay.run(e.baseImage(), e.baseImage(), log);
        T.ok(r.runSeconds > 300 && r.fuelFitN > 200, "a real drive");
        T.ok(r.fuelFitPct < 15, "stock fuel table explains logged pulse width: median error " + r.fuelFitPct + "%");
    }
}
