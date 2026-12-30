package com.strickland.jeeptune.core;

/**
 * The decel pops setting in a 2001 Ram 5.9 file (56040273AG). Read from the program code, not yet driven.
 *
 * <p>With the throttle closed and the car slowing, the computer subtracts the first point of the curve at 0x3A5F from
 * the injector pulse, then holds the pulse to the minimum at 0x344E (450 counts). The stock value 0x4000 subtracts
 * everything. Zero leaves the normal coast fuel in, which is the most this setting can add. Anything above roughly
 * 0x00A0 ends up at the floor, the same as stock, so the levels sit below that. Nothing else in the file changes
 * except the checksum byte.
 */
public final class PopsTune {
    public static final int SIZE = 262144;
    static final int PULL = 0x3A61;                 // 16-bit, high byte first
    static final int SUM_END = 0x38400, SPARE = 0x383FF, TARGET = 0x1003;

    public static final String[] NAMES = {"Normal", "Light", "Medium", "Strong", "Max"};
    private static final int[] PULLS = {0x4000, 96, 64, 32, 0};
    public static final int STOCK_PULL = 0x4000;

    private PopsTune() { }

    /** Why this file cannot be used, or null when it can. */
    public static String problem(byte[] img) {
        if (img.length != SIZE) return "This file is " + img.length + " bytes. The wizard needs a " + SIZE + " byte computer file.";
        if (!at(img, 0x1000, 0x56, 0x04, 0x02, 0x73)) return "This wizard only works on the 2001 Ram computer file (56040273).";
        if (!at(img, 0x0200, 0x00, 0x00, 0x10, 0x00) || !at(img, 0x344E, 0x01, 0xC2)
                || !at(img, 0x3A5F, 0x03, 0x40) || !at(img, 0x3A63, 0x54, 0x08, 0x00, 0x90, 0x08, 0x00))
            return "The decel setting in this file is not where it is expected, so it was left alone.";
        if (sum(img) != (img[TARGET] & 0xFF)) return "This file's checksum is already wrong, so it was left alone.";
        return null;
    }

    public static int pull(byte[] img) {
        return ((img[PULL] & 0xFF) << 8) | (img[PULL + 1] & 0xFF);
    }

    public static int pullFor(int level) {
        return PULLS[level];
    }

    /** The level a file is at, or -1 when its value is not one of the levels. */
    public static int level(byte[] img) {
        int p = pull(img);
        for (int i = 0; i < PULLS.length; i++) if (PULLS[i] == p) return i;
        return -1;
    }

    /** A copy of the file at this level with the checksum brought back into balance. The input is not changed. */
    public static byte[] apply(byte[] img, int level) {
        String why = problem(img);
        if (why != null) throw new IllegalArgumentException(why);
        byte[] out = img.clone();
        out[PULL] = (byte) (PULLS[level] >> 8);
        out[PULL + 1] = (byte) PULLS[level];
        out[SPARE] += (byte) ((out[TARGET] & 0xFF) - sum(out));
        if (problem(out) != null) throw new IllegalStateException("Checksum fix did not hold");
        return out;
    }

    static int sum(byte[] img) {
        int a = 0;
        for (int i = 0; i < SUM_END; i++) a += img[i];
        return a & 0xFF;
    }

    private static boolean at(byte[] img, int addr, int... want) {
        for (int i = 0; i < want.length; i++) if ((img[addr + i] & 0xFF) != want[i]) return false;
        return true;
    }
}
