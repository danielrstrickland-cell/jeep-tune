namespace JeepFlasher.Core;

/// <summary>
/// Decel pops in a 2001 Ram 5.9 file (56040273AG). The same rules as the tablet's PopsTune.java: every choice must
/// give the same file, byte for byte. Making a file here approves nothing; it goes through the write step's checks
/// like any other file.
/// </summary>
public static class PopsTune
{
    public const int Size = 262144;
    /// <summary>ram_59base_v8.bin, the one file the settings were checked on. With pops Off a file matches this.</summary>
    public const string BaseSha256 = "cfbc306ab86b2e516978c542304d62c57c82c9b23bbacc82dc4319debcc51011";
    public const string BaseName = "ram_59base_v8.bin";

    public const int HowLong = 0x46A4, CutStartAddr = 0x46CD;
    const int SumEnd = 0x38400, Spare = 0x383FF, Target = 0x1003;
    public static readonly int[] MidCells = { 0x3240, 0x3241, 0x32DC, 0x32DD }, LowCells = { 0x3237, 0x3238, 0x32D3, 0x32D4 };

    public static readonly string[] Names = { "Off", "30\u00B0", "25\u00B0", "20\u00B0", "15\u00B0", "10\u00B0" };
    public static readonly int[] Degrees = { 40, 30, 25, 20, 15, 10 };
    public static readonly string[] Ranges = { "Mid", "Lower", "Wider" };
    public const int Mid = 0, Lower = 1, Wider = 2;
    public static readonly string[] Lengths = { "Short", "Medium", "Long" };
    static readonly int[] Ticks = { 80, 160, 255 };
    public static readonly string[] RangeRpm = { "2400 to 3200", "2000 to 2800", "2000 to 3200" };
    public static readonly string[] RangeOften = { "about 3 times an hour", "about 8 times an hour", "about 10 times an hour" };
    public static readonly string[] RangeHeat = { "least exhaust heat", "about 3x the exhaust heat of Mid", "about 4x the exhaust heat of Mid" };

    public static readonly int[] GuardAddrs = { 0x2EDD, 0x2EEC, 0x2EED, 0x2EEE, 0x2EEF, 0x2EFF, 0x2F00, 0x2F01, 0x2F02 };
    public static readonly byte[] GuardOff = { 0x87, 0xFF, 0xFF, 0xFF, 0xFF, 0x68, 0xE4, 0x78, 0xE0 };
    static readonly byte[] GuardOn = { 0x89, 0xF0, 0xEC, 0xFF, 0x00, 0xF0, 0xEC, 0xFF, 0x00 };

    /// <summary>Why this file cannot be used, or null when it can.</summary>
    public static string? Problem(byte[] img, string baseSha = BaseSha256)
    {
        if (img.Length != Size) return $"This file is {img.Length} bytes. The wizard needs a {Size} byte computer file.";
        if (!At(img, 0x1000, 0x56, 0x04, 0x02, 0x73) || !At(img, 0x0200, 0x00, 0x00, 0x10, 0x00))
            return "This wizard only works on the 2001 Ram computer file (56040273).";
        if (Level(img) < 0) return "The pops settings in this file are not what the wizard expects, so it was left alone.";
        if (Sum(img) != img[Target]) return "This file's checksum is already wrong, so it was left alone.";
        if (Compat.Sha256Hex(Set(img, 0, Mid, 0)) != baseSha) return "This is not a file the wizard knows. Open " + BaseName + ".";
        return null;
    }

    /// <summary>0 to 5 when the cells, guards and fuel cut agree, else -1.</summary>
    public static int Level(byte[] img)
    {
        for (int level = 0; level < Degrees.Length; level++)
            for (int range = 0; range < Ranges.Length; range++)
                if (Matches(img, level, range)) return level;
        return -1;
    }

    /// <summary>The range a file is at; Mid when pops are off or the file is not one the wizard can read.</summary>
    public static int Range(byte[] img)
    {
        for (int level = 1; level < Degrees.Length; level++)
            for (int range = 0; range < Ranges.Length; range++)
                if (Matches(img, level, range)) return range;
        return Mid;
    }

    /// <summary>The "how long" step a file is at; Long when its value is not one of the steps.</summary>
    public static int Length(byte[] img)
    {
        int i = Array.IndexOf(Ticks, (img[HowLong] << 8) | img[HowLong + 1]);
        return i < 0 ? Ticks.Length - 1 : i;
    }

    /// <summary>A copy of the file with these settings and the checksum balanced. The input is not changed.</summary>
    public static byte[] Apply(byte[] img, int level, int range, int length, string baseSha = BaseSha256)
    {
        string? why = Problem(img, baseSha);
        if (why != null) throw new ArgumentException(why);
        byte[] o = Set(img, level, range, length);
        if (Problem(o, baseSha) != null) throw new InvalidOperationException("Checksum fix did not hold");
        return o;
    }

    public static string FileName(int level, int range, int length) =>
        level == 0 ? "ram-pops-off.bin" : $"ram-pops-{Degrees[level]}deg-{Ranges[range]}-{Lengths[length]}.bin".ToLowerInvariant();

    static byte[] Set(byte[] img, int level, int range, int length)
    {
        var o = (byte[])img.Clone();
        byte on = (byte)(Degrees[level] * 2), stock = (byte)(Degrees[0] * 2);
        foreach (int a in MidCells) o[a] = level > 0 && range == Lower ? stock : on;
        foreach (int a in LowCells) o[a] = level > 0 && range == Mid ? stock : on;
        o[CutStartAddr] = CutStart(level, range);
        byte[] guard = level == 0 ? GuardOff : GuardOn;
        for (int i = 0; i < GuardAddrs.Length; i++) o[GuardAddrs[i]] = guard[i];
        int ticks = level == 0 ? Ticks[Ticks.Length - 1] : Ticks[length];
        o[HowLong] = (byte)(ticks >> 8);
        o[HowLong + 1] = (byte)ticks;
        o[Spare] = unchecked((byte)(o[Spare] + o[Target] - Sum(o)));
        return o;
    }

    static bool Matches(byte[] img, int level, int range)
    {
        int v = Degrees[level] * 2, stock = Degrees[0] * 2;
        foreach (int a in MidCells) if (img[a] != (level > 0 && range == Lower ? stock : v)) return false;
        foreach (int a in LowCells) if (img[a] != (level > 0 && range == Mid ? stock : v)) return false;
        byte[] guard = level == 0 ? GuardOff : GuardOn;
        for (int i = 0; i < GuardAddrs.Length; i++) if (img[GuardAddrs[i]] != guard[i]) return false;
        return img[CutStartAddr] == CutStart(level, range);
    }

    static byte CutStart(int level, int range) => (byte)(level == 0 || range == Mid ? 0x35 : 0x29);

    public static byte Sum(byte[] img)
    {
        int a = 0;
        for (int i = 0; i < SumEnd; i++) a += img[i];
        return (byte)a;
    }

    static bool At(byte[] img, int addr, params byte[] want)
    {
        for (int i = 0; i < want.Length; i++) if (img[addr + i] != want[i]) return false;
        return true;
    }
}
