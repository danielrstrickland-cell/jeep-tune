package com.strickland.jeeptune.core;

/** Uses a blank synthetic image holding only the bytes the wizard checks; no real computer file is in the repo. */
public final class PopsTest {
    private static byte[] image() {
        byte[] d = new byte[PopsTune.SIZE];
        d[0x0202] = 0x10;
        d[0x1000] = 0x56;
        d[0x1001] = 0x04;
        d[0x1002] = 0x02;
        d[0x1003] = 0x73;
        for (int a : PopsTune.MID_CELLS) d[a] = 80;
        for (int a : PopsTune.LOW_CELLS) d[a] = 80;
        d[PopsTune.CUT_START] = 0x35;
        for (int i = 0; i < PopsTune.ADDRS.length; i++) d[PopsTune.ADDRS[i]] = (byte) PopsTune.OFF[i];
        d[PopsTune.HOW_LONG + 1] = (byte) 255;
        d[PopsTune.SPARE] = (byte) ((d[PopsTune.TARGET] & 0xFF) - PopsTune.sum(d));
        return d;
    }

    public static void everySettingReadsBackAndOffRestores() {
        byte[] off = image();
        String sha = PopsTune.sha256(off);
        T.eq(null, PopsTune.problem(off, sha), "usable");
        T.eq(0, PopsTune.level(off), "starts Off");
        for (int level = 1; level < PopsTune.NAMES.length; level++) {
            for (int range = 0; range < PopsTune.RANGES.length; range++) {
                for (int len = 0; len < PopsTune.LENGTHS.length; len++) {
                    byte[] out = PopsTune.apply(off, level, range, len, sha);
                    T.eq(level, PopsTune.level(out), "level");
                    T.eq(range, PopsTune.range(out), "range");
                    T.eq(len, PopsTune.length(out), "length");
                    T.eq(off, PopsTune.apply(out, 0, range, len, sha), "Off restores the file exactly");
                }
            }
        }
    }

    public static void refusesOtherFiles() {
        T.ok(PopsTune.problem(new byte[10]) != null, "short file");
        T.ok(PopsTune.problem(new byte[PopsTune.SIZE]) != null, "blank file");
        byte[] bad = image();
        bad[PopsTune.SPARE]++;
        T.ok(PopsTune.problem(bad) != null, "wrong checksum");
        byte[] half = image();
        for (int a : PopsTune.MID_CELLS) half[a] = 60;
        T.ok(PopsTune.problem(half) != null, "spark pulled without the guard");
        byte[] other = image();
        other[0x500] = 1;
        other[PopsTune.SPARE] = (byte) (other[PopsTune.SPARE] - 1);
        T.ok(PopsTune.problem(other, PopsTune.sha256(image())) != null, "a file the wizard does not know");
    }
}
