package com.strickland.jeeptune.core;

import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;

/**
 * Decel pops in a 2001 Ram 5.9 file (56040273AG). Confirmed from the program code and in an emulator, never heard
 * on the engine.
 *
 * <p>While coasting, closed-throttle spark drops to 16 degrees (from about 40) with fuel still on. 0x2E5A is the rpm
 * ceiling (rpm / 32) under which that happens: it sets how much of a coast can pop, not how loud. 0x46A4 is how long
 * before the coasting fuel cut ends it. The rest of the bytes are a speed floor, a guard that keeps spark from going
 * under 16 degrees, and the fuel cut points. They move together.
 */
public final class PopsTune {
    public static final int SIZE = 262144;
    static final int CEILING = 0x2E5A, HOW_LONG = 0x46A4;
    static final int SUM_END = 0x38400, SPARE = 0x383FF, TARGET = 0x1003;

    public static final String[] NAMES = {"Off", "Light", "Medium", "Strong", "Max"};
    private static final int[] CEILINGS = {0x26, 0x32, 0x3F, 0x50, 0x64};
    public static final String[] LENGTHS = {"Short", "Medium", "Long"};
    private static final int[] TICKS = {80, 160, 255};

    /** Where the switched bytes live, with their values when pops are off and on. */
    static final int[] ADDRS = {0x2E5B, 0x2EDD, 0x2EEC, 0x2EED, 0x2EEE, 0x2EEF, 0x46CD, 0x46CE, 0x46E9, 0x46EA};
    static final int[] OFF = {0x0C, 0x87, 0xFF, 0xFF, 0xFF, 0xFF, 0x35, 0x00, 0x0F, 0xB0};
    static final int[] ON = {0x28, 0x89, 0xF0, 0xEC, 0xFF, 0x00, 0x1F, 0x40, 0x17, 0x70};

    /** ram_59base_v3.bin, the one file the settings were checked on. With its pops settings set to Off it matches this. */
    private static final String BASE_SHA = "8f928bef64b6f62d8dd17236f3a67d217cba860ea9f6b3a03e5e0fda74c76dd9";

    private PopsTune() { }

    /** Why this file cannot be used, or null when it can. */
    public static String problem(byte[] img) {
        return problem(img, BASE_SHA);
    }

    static String problem(byte[] img, String baseSha) {
        if (img.length != SIZE) return "This file is " + img.length + " bytes. The wizard needs a " + SIZE + " byte computer file.";
        if (!at(img, 0x1000, 0x56, 0x04, 0x02, 0x73) || !at(img, 0x0200, 0x00, 0x00, 0x10, 0x00))
            return "This wizard only works on the 2001 Ram computer file (56040273).";
        if (levelBytes(img) < 0) return "The pops settings in this file are not what the wizard expects, so it was left alone.";
        if (sum(img) != (img[TARGET] & 0xFF)) return "This file's checksum is already wrong, so it was left alone.";
        if (!sha256(set(img, 0, 0)).equals(baseSha)) return "This is not a file the wizard knows. Open ram_59base_v3.bin.";
        return null;
    }

    /** 0 to 4 when the ceiling and every switched byte agree, else -1. */
    private static int levelBytes(byte[] img) {
        for (int level = 0; level < CEILINGS.length; level++) {
            if ((img[CEILING] & 0xFF) != CEILINGS[level]) continue;
            int[] want = level == 0 ? OFF : ON;
            for (int i = 0; i < ADDRS.length; i++) if ((img[ADDRS[i]] & 0xFF) != want[i]) return -1;
            return level;
        }
        return -1;
    }

    public static int level(byte[] img) {
        return levelBytes(img);
    }

    /** The "how long" step a file is at; Long when its value is not one of the steps. */
    public static int length(byte[] img) {
        int t = ((img[HOW_LONG] & 0xFF) << 8) | (img[HOW_LONG + 1] & 0xFF);
        for (int i = 0; i < TICKS.length; i++) if (TICKS[i] == t) return i;
        return TICKS.length - 1;
    }

    /** The highest rpm a level can pop at. */
    public static int ceilingRpm(int level) {
        return CEILINGS[level] * 32;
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
        out[CEILING] = (byte) CEILINGS[level];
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
