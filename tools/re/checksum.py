#!/usr/bin/env python3
"""ROM self-test of the 1998 Chrysler JTEC PCM 56041519AE (MC68HC16 / CPU16).

Reproduces the routine at 0x12B6A (called once from the power-down path at
0x12A42):

    clrd ; tbxk ; ldx #0            ; XK:IX = 0x00000, A = 0
  outer:
    lde #16                         ; 16 x 16 bytes = 256-byte block
  inner:
    adda 0,x ... adda 15,x          ; 8-bit add, carry discarded
    aix #16                         ; 20-bit add (carries into XK)
    sube #1 ; bne inner
    (service watchdog 55/AA -> SWSR)
    brset PORTF0 bit0 -> abort      ; no result recorded
    txkb ; cmpb #2 ; bcs outer      ; banks 0,1: keep going
    bhi done
    cpx #$B3F0 ; bcs outer          ; bank 2: stop once IX >= B3F0
  done:
    ldab $0201 ; tbyk ; ldy $0202   ; pointer at 0x0200: 00 00 27 3F
    cmpa 3,y                        ; target byte = [0x273F + 3] = 0x2742
    beq ok -> bset $802,z #$20      ; RAM F8802 bit5 = ROM test passed
    else   -> bset $802,z #$40      ; RAM F8802 bit6 = ROM test FAILED

Because the end test only runs after each 256-byte block, the summed range is
0x00000-0x2B3FF inclusive (the last block runs 16 bytes past the B3F0 limit).
The target byte (0x2742, last BCD byte "19" of part number 56041519) is itself
inside the summed range, so the condition is equivalent to:
    sum(bytes 0x00000-0x2B3FF except 0x2742) mod 256 == 0
"""
import sys

START = 0x00000
LIMIT_BANK, LIMIT_IX = 2, 0xB3F0
PTR_BANK_ADDR, PTR_WORD_ADDR = 0x0201, 0x0202


def rom_sum(img):
    """Emulate the 0x12B6A loop exactly; returns (sum8, end_exclusive)."""
    a = 0
    x = START
    while True:
        for _ in range(16):                 # lde #16
            for k in range(16):             # adda 0..15,x
                a = (a + img[x + k]) & 0xFF
            x = (x + 16) & 0xFFFFF          # aix #16 (20-bit)
        xk, ix = x >> 16, x & 0xFFFF
        if xk < LIMIT_BANK:
            continue
        if xk > LIMIT_BANK or ix >= LIMIT_IX:
            return a, x


def target_addr(img):
    bank = img[PTR_BANK_ADDR] & 0x0F
    ptr = (img[PTR_WORD_ADDR] << 8) | img[PTR_WORD_ADDR + 1]
    return ((bank << 16) | ptr) + 3 & 0xFFFFF


def check(img):
    s, end = rom_sum(img)
    t = target_addr(img)
    return s, img[t], t, end, s == img[t]


def fix(img, at):
    """Set byte `at` so the test passes. Returns (old, new)."""
    img = bytearray(img) if not isinstance(img, bytearray) else img
    t = target_addr(img)
    _, end = rom_sum(img)
    if at == t:
        raise ValueError("cannot correct via the target byte itself (it cancels out)")
    if not (START <= at < end) or PTR_BANK_ADDR <= at < PTR_WORD_ADDR + 2:
        raise ValueError("fix byte must be inside the summed range and not the pointer")
    s, _ = rom_sum(img)
    old = img[at]
    new = (old + img[t] - s) & 0xFF
    img[at] = new
    return old, new


def main():
    path = sys.argv[1] if len(sys.argv) > 1 else '/home/claude/data/flash.bin'
    fix_at = int(sys.argv[2], 16) if len(sys.argv) > 2 else 0x2B3FF
    img = bytearray(open(path, 'rb').read())

    s, tv, t, end, ok = check(img)
    print(f"stock : sum8[0x00000-0x{end-1:05X}] = 0x{s:02X}, target [0x{t:05X}] = 0x{tv:02X} -> {'PASS' if ok else 'FAIL'}")
    assert ok, "acceptance test failed on stock image"
    rest = (sum(img[START:end]) - img[t]) & 0xFF
    print(f"        sum excluding target byte = 0x{rest:02X} (must be 0x00)")

    # tamper: flip one calibration byte (first cell of spark table A at 0x286B)
    bad = bytearray(img)
    cell = 0x286B
    bad[cell] ^= 0x01
    s2, tv2, _, _, ok2 = check(bad)
    print(f"tamper: [0x{cell:05X}] 0x{img[cell]:02X}->0x{bad[cell]:02X}: sum8 = 0x{s2:02X} vs 0x{tv2:02X} -> {'PASS' if ok2 else 'FAIL'}")
    assert not ok2

    old, new = fix(bad, fix_at)
    s3, tv3, _, _, ok3 = check(bad)
    print(f"fix   : [0x{fix_at:05X}] 0x{old:02X}->0x{new:02X}: sum8 = 0x{s3:02X} vs 0x{tv3:02X} -> {'PASS' if ok3 else 'FAIL'}")
    assert ok3
    diff = [i for i in range(len(img)) if img[i] != bad[i]]
    print("changed bytes vs stock:", ', '.join(f"0x{i:05X}" for i in diff))


if __name__ == '__main__':
    main()
