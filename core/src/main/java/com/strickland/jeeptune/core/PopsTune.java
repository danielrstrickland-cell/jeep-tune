package com.strickland.jeeptune.core;

import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;

/**
 * Decel pops in a 2001 Ram 5.9 file (56040273AG). Read from the program code and run in an emulator, never heard on
 * the engine.
 *
 * <p>Pops are later spark in the two lowest-load cells of one or two rows of the main spark table, in both copies of
 * the table (value is degrees x 2, stock 40 degrees). The range picks the rows: Mid is the 2816 rpm row, Lower the
 * 2416 rpm row, Wider both. All of them fade out by 31 kPa. Two guards keep the idle speed correction (in gear and in
 * neutral) from pulling spark lower still. Lower and Wider also start the coasting fuel cut earlier so a long coast
 * cannot pop without limit. 0x46A4 is how long the fuel stays on up there.
 */
public final class PopsTune {
    public static final int SIZE = 262144;
    static final int HOW_LONG = 0x46A4, CUT_START = 0x46CD;
    /** Both table copies of the two lowest-load cells: the 2816 rpm row, then the row below it. */
    static final int[] MID_CELLS = {0x3240, 0x3241, 0x32DC, 0x32DD}, LOW_CELLS = {0x3237, 0x3238, 0x32D3, 0x32D4};
    static final int SUM_END = 0x38400, SPARE = 0x383FF, TARGET = 0x1003;

    public static final String[] NAMES = {"Off", "30\u00B0", "25\u00B0", "20\u00B0", "15\u00B0", "10\u00B0"};
    private static final int[] DEGREES = {40, 30, 25, 20, 15, 10};
    public static final String[] RANGES = {"Mid", "Lower", "Wider"};
    public static final int MID = 0, LOWER = 1, WIDER = 2;
    public static final String[] LENGTHS = {"Short", "Medium", "Long"};
    private static final int[] TICKS = {80, 160, 255};

    /** The guard bytes, with their values when pops are off and on. */
    static final int[] ADDRS = {0x2EDD, 0x2EEC, 0x2EED, 0x2EEE, 0x2EEF, 0x2EFF, 0x2F00, 0x2F01, 0x2F02};
    static final int[] OFF = {0x87, 0xFF, 0xFF, 0xFF, 0xFF, 0x68, 0xE4, 0x78, 0xE0};
    static final int[] ON = {0x89, 0xF0, 0xEC, 0xFF, 0x00, 0xF0, 0xEC, 0xFF, 0x00};

    /** ram_59base_v8.bin, the one file the settings were checked on. With its pops settings set to Off it matches this. */
    private static final String BASE_SHA = "cfbc306ab86b2e516978c542304d62c57c82c9b23bbacc82dc4319debcc51011";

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
        if (!sha256(set(img, 0, MID, 0)).equals(baseSha)) return "This is not a file the wizard knows. Open ram_59base_v8.bin.";
        return null;
    }

    /** 0 to 5 when the cells, guards and fuel cut agree, else -1. */
    public static int level(byte[] img) {
        for (int level = 0; level < DEGREES.length; level++)
            for (int range = 0; range < RANGES.length; range++)
                if (matches(img, level, range)) return level;
        return -1;
    }

    /** The range a file is at; Mid when pops are off or the file is not one the wizard can read. */
    public static int range(byte[] img) {
        for (int level = 1; level < DEGREES.length; level++)
            for (int range = 0; range < RANGES.length; range++)
                if (matches(img, level, range)) return range;
        return MID;
    }

    private static boolean matches(byte[] img, int level, int range) {
        int v = DEGREES[level] * 2, stock = DEGREES[0] * 2;
        for (int a : MID_CELLS) if ((img[a] & 0xFF) != (level > 0 && range == LOWER ? stock : v)) return false;
        for (int a : LOW_CELLS) if ((img[a] & 0xFF) != (level > 0 && range == MID ? stock : v)) return false;
        int[] guard = level == 0 ? OFF : ON;
        for (int i = 0; i < ADDRS.length; i++) if ((img[ADDRS[i]] & 0xFF) != guard[i]) return false;
        return (img[CUT_START] & 0xFF) == cutStart(level, range);
    }

    private static int cutStart(int level, int range) {
        return level == 0 || range == MID ? 0x35 : 0x29;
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
    public static byte[] apply(byte[] img, int level, int range, int length) {
        return apply(img, level, range, length, BASE_SHA);
    }

    static byte[] apply(byte[] img, int level, int range, int length, String baseSha) {
        String why = problem(img, baseSha);
        if (why != null) throw new IllegalArgumentException(why);
        byte[] out = set(img, level, range, length);
        if (problem(out, baseSha) != null) throw new IllegalStateException("Checksum fix did not hold");
        return out;
    }

    private static byte[] set(byte[] img, int level, int range, int length) {
        byte[] out = img.clone();
        byte on = (byte) (DEGREES[level] * 2), stock = (byte) (DEGREES[0] * 2);
        for (int a : MID_CELLS) out[a] = level > 0 && range == LOWER ? stock : on;
        for (int a : LOW_CELLS) out[a] = level > 0 && range == MID ? stock : on;
        out[CUT_START] = (byte) cutStart(level, range);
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
