package com.strickland.jeeptune.core;

import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;

/**
 * Decel pops in a 2001 Ram 5.9 file (56040273AG). Read from the program code and run in an emulator, never heard on
 * the engine.
 *
 * <p>Pops are later spark in the two lowest-load cells of the main spark table's 2816 rpm row, in both copies of the
 * table (value is degrees x 2, stock 40 degrees). It blends back to stock by 2432 and 3232 rpm and by 31 kPa. A guard
 * keeps the idle speed correction from pulling spark lower still. 0x46A4 is how long the fuel stays on up there.
 */
public final class PopsTune {
    public static final int SIZE = 262144;
    static final int CELL = 0x3240, CELL_COPY = 0x32DC, HOW_LONG = 0x46A4;
    static final int SUM_END = 0x38400, SPARE = 0x383FF, TARGET = 0x1003;

    public static final String[] NAMES = {"Off", "30\u00B0", "25\u00B0", "20\u00B0", "15\u00B0", "10\u00B0"};
    private static final int[] DEGREES = {40, 30, 25, 20, 15, 10};
    public static final String[] LENGTHS = {"Short", "Medium", "Long"};
    private static final int[] TICKS = {80, 160, 255};

    /** The guard bytes, with their values when pops are off and on. */
    static final int[] ADDRS = {0x2EDD, 0x2EEC, 0x2EED, 0x2EEE, 0x2EEF};
    static final int[] OFF = {0x87, 0xFF, 0xFF, 0xFF, 0xFF};
    static final int[] ON = {0x89, 0xF0, 0xEC, 0xFF, 0x00};

    /** ram_59base_v5.bin, the one file the settings were checked on. With its pops settings set to Off it matches this. */
    private static final String BASE_SHA = "34399b4401f152ecad9090a49449d5979d4d1da90cb915e2829fcfc32e795e2c";

    private PopsTune() { }

    /** Why this file cannot be used, or null when it can. */
    public static String problem(byte[] img) {
        return problem(img, BASE_SHA);
    }

    static String problem(byte[] img, String baseSha) {
        if (img.length != SIZE) return "This file is " + img.length + " bytes. The wizard needs a " + SIZE + " byte computer file.";
        if (!at(img, 0x1000, 0x56, 0x04, 0x02, 0x73) || !at(img, 0x0200, 0x00, 0x00, 0x10, 0x00))
            return "This wizard only works on the 2001 Ram computer file (56040273).";
        if (level(img) < 0) return "The pops settings in this file are not what the wizard expects, so it was left alone.";
        if (sum(img) != (img[TARGET] & 0xFF)) return "This file's checksum is already wrong, so it was left alone.";
        if (!sha256(set(img, 0, 0)).equals(baseSha)) return "This is not a file the wizard knows. Open ram_59base_v5.bin.";
        return null;
    }

    /** 0 to 5 when the four spark cells and the guard agree, else -1. */
    public static int level(byte[] img) {
        for (int level = 0; level < DEGREES.length; level++) {
            int v = DEGREES[level] * 2;
            if (!at(img, CELL, v, v) || !at(img, CELL_COPY, v, v)) continue;
            int[] want = level == 0 ? OFF : ON;
            for (int i = 0; i < ADDRS.length; i++) if ((img[ADDRS[i]] & 0xFF) != want[i]) return -1;
            return level;
        }
        return -1;
    }

    /** The "how long" step a file is at; Long when its value is not one of the steps. */
    public static int length(byte[] img) {
        int t = ((img[HOW_LONG] & 0xFF) << 8) | (img[HOW_LONG + 1] & 0xFF);
        for (int i = 0; i < TICKS.length; i++) if (TICKS[i] == t) return i;
        return TICKS.length - 1;
    }

    /** Spark in the edited cells at this level, degrees before top dead center. */
    public static int degrees(int level) {
        return DEGREES[level];
    }

    /** A copy of the file with these settings and the checksum brought back into balance. The input is not changed. */
    public static byte[] apply(byte[] img, int level, int length) {
        return apply(img, level, length, BASE_SHA);
    }

    static byte[] apply(byte[] img, int level, int length, String baseSha) {
        String why = problem(img, baseSha);
        if (why != null) throw new IllegalArgumentException(why);
        byte[] out = set(img, level, length);
        if (problem(out, baseSha) != null) throw new IllegalStateException("Checksum fix did not hold");
        return out;
    }

    private static byte[] set(byte[] img, int level, int length) {
        byte[] out = img.clone();
        for (int cell : new int[] {CELL, CELL_COPY}) out[cell] = out[cell + 1] = (byte) (DEGREES[level] * 2);
        int[] to = level == 0 ? OFF : ON;
        for (int i = 0; i < ADDRS.length; i++) out[ADDRS[i]] = (byte) to[i];
        int ticks = level == 0 ? TICKS[TICKS.length - 1] : TICKS[length];
        out[HOW_LONG] = (byte) (ticks >> 8);
        out[HOW_LONG + 1] = (byte) ticks;
        out[SPARE] += (byte) ((out[TARGET] & 0xFF) - sum(out));
        return out;
    }

    static int sum(byte[] img) {
        int a = 0;
        for (int i = 0; i < SUM_END; i++) a += img[i];
        return a & 0xFF;
    }

    static String sha256(byte[] img) {
        try {
            StringBuilder sb = new StringBuilder();
            for (byte b : MessageDigest.getInstance("SHA-256").digest(img)) sb.append(String.format("%02x", b));
            return sb.toString();
        } catch (NoSuchAlgorithmException e) {
            throw new IllegalStateException(e);
        }
    }

    private static boolean at(byte[] img, int addr, int... want) {
        for (int i = 0; i < want.length; i++) if ((img[addr + i] & 0xFF) != want[i]) return false;
        return true;
    }
}
