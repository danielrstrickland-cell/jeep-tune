using System.Security.Cryptography;

namespace JeepFlasher.Core;

/// <summary>Checks on a 256 KB flash image. Rules come from docs/findings on the handoff branch (verified on the stock file).</summary>
public sealed class ImageCheck
{
    /// <summary>Dan's verified stock read of 56041519AE (two matching reads, 2026-11-23).</summary>
    public const string StockSha256 = "2d3c2ff48c81177c95221f3392e75f3874c808b8b00a4267842fbea24362c88b";
    public const string StockPart = "56041519";
    public const int ChecksumEnd = 0x2B400;          // sum covers 0x00000..0x2B3FF
    public const int ChecksumTargetAddr = 0x2742;    // last BCD byte of the part number

    public bool SizeOk { get; private init; }
    public string Sha256 { get; private init; } = "";
    public string PartNumber { get; private init; } = "";
    public bool PartIsBcd { get; private init; }
    public int Sum8 { get; private init; }
    public int SumTarget { get; private init; }
    public bool Bank3Blank { get; private init; }

    public bool IsStock => Sha256 == StockSha256;
    public bool ChecksumOk => SizeOk && Sum8 == SumTarget;
    /// <summary>The checksum rule was worked out on 56041519 only. For another part number it is not proven.</summary>
    public bool ChecksumRuleKnown => PartNumber == StockPart;

    public static ImageCheck Of(byte[] img)
    {
        bool sizeOk = img.Length == Pcm.FlashSize;
        string part = "";
        bool bcd = false;
        int sum = 0, target = 0;
        bool blank = false;
        if (sizeOk)
        {
            part = PartText(img.AsSpan(Pcm.PartNumberAddr, 4), out bcd);
            for (int i = 0; i < ChecksumEnd; i++) sum = (sum + img[i]) & 0xFF;
            target = img[ChecksumTargetAddr];
            blank = true;
            for (int i = 0x30000; i < 0x40000 && blank; i++) blank = img[i] == 0xFF;
        }
        return new ImageCheck
        {
            SizeOk = sizeOk,
            Sha256 = Convert.ToHexString(SHA256.HashData(img)).ToLowerInvariant(),
            PartNumber = part, PartIsBcd = bcd, Sum8 = sum, SumTarget = target, Bank3Blank = blank,
        };
    }

    /// <summary>Part number from its 4 BCD bytes, e.g. 56 04 15 19 gives "56041519".</summary>
    public static string PartText(ReadOnlySpan<byte> four, out bool isBcd)
    {
        isBcd = true;
        var c = new char[8];
        for (int i = 0; i < 4; i++)
        {
            int hi = four[i] >> 4, lo = four[i] & 15;
            if (hi > 9 || lo > 9) isBcd = false;
            c[i * 2] = "0123456789ABCDEF"[hi];
            c[i * 2 + 1] = "0123456789ABCDEF"[lo];
        }
        return new string(c);
    }

    /// <summary>Addresses where two images differ (up to <paramref name="max"/> listed) and the total count.</summary>
    public static (int count, List<int> first) Diff(byte[] a, byte[] b, int max = 16)
    {
        var first = new List<int>();
        int n = Math.Min(a.Length, b.Length), count = Math.Abs(a.Length - b.Length);
        for (int i = 0; i < n; i++)
        {
            if (a[i] == b[i]) continue;
            count++;
            if (first.Count < max) first.Add(i);
        }
        return (count, first);
    }
}
