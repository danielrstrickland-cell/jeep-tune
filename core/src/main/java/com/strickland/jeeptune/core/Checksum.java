package com.strickland.jeeptune.core;

import java.util.Locale;

/**
 * The JTEC flash self-test (56041519AE, routine at 0x12B6A, run at key-off): the 8-bit sum of 0x00000-0x2B3FF must
 * equal the byte the pointer at 0x0200 leads to (0x273F + 3 = 0x2742, the last BCD byte of the part number).
 * An edited image is brought back into balance by changing the unused byte at 0x2B3FF, the last one summed.
 */
public final class Checksum {
    public static final int END = 0x2B400;          // exclusive
    public static final int SPARE = 0x2B3FF;
    private static final int PTR_BANK = 0x0201, PTR_WORD = 0x0202;

    private Checksum() { }

    public static final class Status {
        public final boolean ok;
        public final int sum, stored, target, spare;
        public final String text;

        Status(boolean ok, int sum, int stored, int target, int spare, String text) {
            this.ok = ok;
            this.sum = sum;
            this.stored = stored;
            this.target = target;
            this.spare = spare;
            this.text = text;
        }
    }

    /** Address of the byte the sum is compared with, read from the image's own pointer; -1 when it cannot be used. */
    public static int target(byte[] img) {
        if (img.length < END) return -1;
        int bank = img[PTR_BANK] & 0x0F;
        int t = (((bank << 16) | ((img[PTR_WORD] & 0xFF) << 8) | (img[PTR_WORD + 1] & 0xFF)) + 3) & 0xFFFFF;
        return t < END && t != SPARE ? t : -1;
    }

    public static int sum(byte[] img) {
        int a = 0;
        for (int i = 0; i < END; i++) a += img[i];
        return a & 0xFF;
    }

    public static Status check(byte[] img) {
        int t = target(img);
        if (t < 0) return new Status(false, 0, 0, -1, 0, "Checksum cannot be checked in this file");
        int sum = sum(img), stored = img[t] & 0xFF, spare = img[SPARE] & 0xFF;
        boolean ok = sum == stored;
        return new Status(ok, sum, stored, t, spare, String.format(Locale.US, ok ? "Checksum OK (%02X)" : "Checksum off: sum %02X, expected %02X", sum, stored));
    }

    /** Changes the spare byte so the self-test passes. Returns the new spare byte. Only that one byte is touched. */
    public static int fix(byte[] img) {
        int t = target(img);
        if (t < 0) throw new IllegalStateException("This file has no usable checksum pointer");
        int off = ((img[t] & 0xFF) - sum(img)) & 0xFF;
        img[SPARE] = (byte) ((img[SPARE] & 0xFF) + off);
        if (!check(img).ok) throw new IllegalStateException("Checksum fix did not hold");
        return img[SPARE] & 0xFF;
    }
}
