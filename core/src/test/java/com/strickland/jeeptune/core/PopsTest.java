package com.strickland.jeeptune.core;

/** Uses a blank synthetic image holding only the bytes the wizard checks; no real computer file is in the repo. */
public final class PopsTest {
    private static void put(byte[] d, int a, int... v) {
        for (int i = 0; i < v.length; i++) d[a + i] = (byte) v[i];
    }

    private static byte[] image() {
        byte[] d = new byte[PopsTune.SIZE];
        put(d, 0x0200, 0x00, 0x00, 0x10, 0x00);
        put(d, 0x1000, 0x56, 0x04, 0x02, 0x73);
        put(d, 0x344E, 0x01, 0xC2);
        put(d, 0x3A5F, 0x03, 0x40, 0x40, 0x00, 0x54, 0x08, 0x00, 0x90, 0x08, 0x00);
        d[PopsTune.SPARE] = (byte) ((d[PopsTune.TARGET] & 0xFF) - PopsTune.sum(d));
        return d;
    }

    public static void levelsChangeOnlyThePullAndChecksum() {
        byte[] stock = image();
        T.eq(null, PopsTune.problem(stock), "stock usable");
        T.eq(0, PopsTune.level(stock), "stock is Normal");
        for (int level = 1; level < PopsTune.NAMES.length; level++) {
            byte[] out = PopsTune.apply(stock, level);
            T.eq(level, PopsTune.level(out), "level reads back");
            T.eq(null, PopsTune.problem(out), "checksum holds");
            for (int i = 0; i < out.length; i++)
                if (out[i] != stock[i]) T.ok(i == PopsTune.PULL || i == PopsTune.PULL + 1 || i == PopsTune.SPARE, "stray change at " + i);
            T.eq(stock, PopsTune.apply(out, 0), "Normal restores the file exactly");
        }
    }

    public static void refusesOtherFiles() {
        T.ok(PopsTune.problem(new byte[10]) != null, "short file");
        T.ok(PopsTune.problem(new byte[PopsTune.SIZE]) != null, "blank file");
        byte[] bad = image();
        bad[PopsTune.SPARE]++;
        T.ok(PopsTune.problem(bad) != null, "wrong checksum");
    }
}
