package com.strickland.jeeptune.core;

public final class TrimScaleTest {
    public static void everyOldReadingIsPutRightOnceAndNoRightOneIsTouched() {
        for (int c = -128; c <= 127; c++) {
            double right = c * 100 / 384.0;
            for (double old : new double[]{c * 0.196, (float) (c * 0.196)}) {
                T.near(right, TrimScale.reading(old), 1e-9, "old reading of count " + c);
                T.near(right, TrimScale.reading(TrimScale.reading(old)), 1e-9, "twice is the same as once, count " + c);
            }
            for (double ok : new double[]{right, (float) right, c * 100 / 128.0})
                T.near(ok, TrimScale.reading(ok), 0, "a right reading stays, count " + c);
        }
        T.ok(Double.isNaN(TrimScale.reading(Double.NaN)), "missing stays missing");
    }

    public static void oldAndNewLogsReadTheSame() {
        String head = "time_ms,vehicle,rpm,map_kpa,stft,ltft\n";
        SimLog was = SimLog.parse(head + "0,Jeep,700,48,1.568,-11.76\n1000,Jeep,700,48,,\n"),
                is = SimLog.parse(head + "0,Jeep,700,48," + 8 * TrimScale.PCT + "," + -60 * TrimScale.PCT + "\n1000,Jeep,700,48,,\n");
        for (int i = 0; i < 2; i++) {
            T.near(is.get(SimLog.STFT, i), was.get(SimLog.STFT, i), 1e-9, "short trim row " + i);
            T.near(-15.625, was.get(SimLog.LTFT, i), 1e-9, "long trim row " + i);
        }
        T.ok(was.oldTrims && !is.oldTrims, "says which log was converted");
        T.near(48, was.get(SimLog.MAP, 0), 0, "nothing else moves");
    }
}
