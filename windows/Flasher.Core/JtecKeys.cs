namespace JeepFlasher.Core;

/// <summary>
/// Seed→key security transforms for the Chrysler SBEC/EATX/JTEC family.
///
/// These are OUR OWN implementations of the publicly documented formulas (the ChryslerScanner project documents the
/// same math; we do not copy its code). They are UNCONFIRMED for Dan's exact 2001 Ram part until the PCM accepts a
/// key — which is exactly what the flash-safe <see cref="ProbeA"/> is for. Computing a key sends nothing on its own.
/// </summary>
public static class JtecKeys
{
    private static ushort Ror16(ushort v, int n)
    {
        n &= 15;
        return (ushort)((v >> n) | (v << (16 - n)));
    }

    private static ushort Be(byte[] seed) => (ushort)((seed[0] << 8) | seed[1]);
    private static byte[] Bytes(ushort v) => new[] { (byte)(v >> 8), (byte)v };

    /// <summary>Level 1 (running-program EEPROM/RAM write): key = (seed&lt;&lt;2) + 0x9018. 16-bit seed.</summary>
    public static byte[] Level1(byte[] seed) => Bytes((ushort)((Be(seed) << 2) + 0x9018));

    /// <summary>
    /// Level 3 (bootstrap flash write): t = (seed + 0x247C) | 5; t = rotate-right(t, seed low nibble); key = t | 0x247C.
    /// 16-bit. This is the one a flash write needs; Probe A tries it so we learn if this part uses it.
    /// </summary>
    public static byte[] Level3(byte[] seed)
    {
        ushort s = Be(seed);
        ushort t = (ushort)((s + 0x247C) | 5);
        t = Ror16(t, s & 0x0F);
        return Bytes((ushort)(t | 0x247C));
    }
}
