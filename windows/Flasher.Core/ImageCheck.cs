namespace JeepFlasher.Core;

/// <summary>
/// One checksum/layout rule for a flash image. A profile is selected from the image's own part number (see
/// <see cref="Detect"/>): different JTEC families keep the part number in a different place and balance a different
/// checksum, so a single hardcoded rule would wrongly reject a valid image from the other family.
///
/// The rule is: <c>sum8(image[ChecksumStart .. ChecksumEnd)) &amp; 0xFF == image[ChecksumTargetAddr]</c>, plus an
/// optional "bank 3 (0x30000..0x40000) must be blank 0xFF" requirement. <see cref="BalancerAddr"/> is the byte a tune
/// tool adjusts so the sum lands on the target; it is documentation only (it falls inside the summed range).
/// </summary>
public sealed class ChecksumProfile
{
    /// <summary>Short name for logs ("ZJ_59" / "Ram").</summary>
    public required string Name { get; init; }
    /// <summary>The part-number string that selects this profile.</summary>
    public required string PartKey { get; init; }
    /// <summary>Where the part number lives in the image.</summary>
    public required int PartOffset { get; init; }
    /// <summary>How the part number is stored at <see cref="PartOffset"/>.</summary>
    public required PartFormat PartFormat { get; init; }
    /// <summary>First byte of the summed range (0 so far).</summary>
    public required int ChecksumStart { get; init; }
    /// <summary>One past the last byte of the summed range.</summary>
    public required int ChecksumEnd { get; init; }
    /// <summary>Address of the byte the 8-bit sum must equal.</summary>
    public required int ChecksumTargetAddr { get; init; }
    /// <summary>The byte a tune tool tweaks to balance the sum (inside the summed range). Documentation only.</summary>
    public required int BalancerAddr { get; init; }
    /// <summary>True when bank 3 (0x30000..0x40000) must read all 0xFF for the image to be valid.</summary>
    public required bool RequireBank3Blank { get; init; }

    /// <summary>The ZJ 5.9 (56041519AE) rule, proven on Dan's stock read: sum[0,0x2B400) == byte@0x2742, bank 3 blank.
    /// The part number is 4 BCD bytes at 0x273F (the last of which, 0x2742, doubles as the checksum target).</summary>
    public static readonly ChecksumProfile Zj59 = new()
    {
        Name = "ZJ_59", PartKey = "56041519", PartOffset = 0x273F, PartFormat = PartFormat.Bcd4,
        ChecksumStart = 0, ChecksumEnd = 0x2B400, ChecksumTargetAddr = 0x2742, BalancerAddr = 0x2B3FF,
        RequireBank3Blank = true,
    };

    /// <summary>The Ram (56040273AG) rule: sum[0,0x38400) == byte@0x1003, balancer at 0x383FF, bank 3 NOT blank (it is
    /// inside the summed range). The part number is the ASCII string "56040273AG" at 0x1014 (the ZJ location 0x273F is
    /// zero in a Ram image). Confirmed against ram_59base_v7.bin and ram_59base_pops_v7b.bin.</summary>
    public static readonly ChecksumProfile Ram = new()
    {
        Name = "Ram", PartKey = "56040273AG", PartOffset = 0x1014, PartFormat = PartFormat.Ascii,
        ChecksumStart = 0, ChecksumEnd = 0x38400, ChecksumTargetAddr = 0x1003, BalancerAddr = 0x383FF,
        RequireBank3Blank = false,
    };

    /// <summary>All profiles, tried in order. ZJ is tried first; its 0x273F part is zero in a Ram image, so there is
    /// no cross-match.</summary>
    public static readonly ChecksumProfile[] All = { Zj59, Ram };

    /// <summary>
    /// Pick the profile whose part number the image carries, or null if the image matches none (FAIL CLOSED — an
    /// unrecognized image is never validated). <paramref name="part"/> gets the part string that was read (for display
    /// / matching); <paramref name="isBcd"/> reports whether that string came from a clean BCD field.
    /// </summary>
    public static ChecksumProfile? Detect(byte[] img, out string part, out bool isBcd)
    {
        // ZJ location first: 4 BCD bytes at 0x273F.
        string zjPart = ImageCheck.PartText(img.AsSpan(Zj59.PartOffset, 4), out bool zjBcd);
        if (zjBcd && zjPart == Zj59.PartKey) { part = zjPart; isBcd = true; return Zj59; }

        // Ram location: ASCII part string at 0x1014.
        string ascii = ImageCheck.AsciiText(img.AsSpan(Ram.PartOffset, Ram.PartKey.Length));
        if (ascii == Ram.PartKey) { part = ascii; isBcd = false; return Ram; }

        // Unrecognized: report the ZJ-location BCD read for display, but select no profile.
        part = zjPart; isBcd = zjBcd; return null;
    }
}

/// <summary>How a part number is stored in an image.</summary>
public enum PartFormat { Bcd4, Ascii }

/// <summary>Checks on a 256 KB flash image. The checksum/layout rule comes from a <see cref="ChecksumProfile"/> that is
/// selected from the image's own part number, so both the ZJ 5.9 and the Ram image validate under their own rule.</summary>
public sealed class ImageCheck
{
    /// <summary>Dan's verified stock read of 56041519AE (two matching reads, 2026-11-23).</summary>
    public const string StockSha256 = "2d3c2ff48c81177c95221f3392e75f3874c808b8b00a4267842fbea24362c88b";
    public const string StockPart = "56041519";
    // Kept for the tests/tools that build a ZJ image to these offsets; they are the ZJ_59 profile's values.
    public const int ChecksumEnd = 0x2B400;          // ZJ sum covers 0x00000..0x2B3FF
    public const int ChecksumTargetAddr = 0x2742;    // ZJ: last BCD byte of the part number

    public bool SizeOk { get; private init; }
    public string Sha256 { get; private init; } = "";
    public string PartNumber { get; private init; } = "";
    public bool PartIsBcd { get; private init; }
    /// <summary>The selected checksum/layout profile, or null when the image's part number is unrecognized.</summary>
    public ChecksumProfile? Profile { get; private init; }
    public int Sum8 { get; private init; }
    public int SumTarget { get; private init; }
    public bool Bank3Blank { get; private init; }

    public bool IsStock => Sha256 == StockSha256;
    /// <summary>True when a profile was selected (the image's part number is one we know the rule for). An image whose
    /// part number matches nothing is NOT cleared to write.</summary>
    public bool ChecksumRuleKnown => Profile != null;
    /// <summary>Valid when the known-good stock SHA matches (fast-path), or the selected profile's rule holds:
    /// the 8-bit sum equals the target byte and (for ZJ) bank 3 is blank.</summary>
    public bool ChecksumOk =>
        SizeOk && (IsStock ||
            (Profile != null && Sum8 == SumTarget && (!Profile.RequireBank3Blank || Bank3Blank)));

    public static ImageCheck Of(byte[] img)
    {
        bool sizeOk = img.Length == Pcm.FlashSize;
        string part = "";
        bool bcd = false;
        ChecksumProfile? profile = null;
        int sum = 0, target = 0;
        bool blank = false;
        if (sizeOk)
        {
            profile = ChecksumProfile.Detect(img, out part, out bcd);
            blank = IsBlankRange(img, 0x30000, 0x40000);
            if (profile != null)
            {
                for (int i = profile.ChecksumStart; i < profile.ChecksumEnd; i++) sum = (sum + img[i]) & 0xFF;
                target = img[profile.ChecksumTargetAddr];
            }
        }
        return new ImageCheck
        {
            SizeOk = sizeOk,
            Sha256 = Compat.Sha256Hex(img),
            PartNumber = part, PartIsBcd = bcd, Profile = profile, Sum8 = sum, SumTarget = target, Bank3Blank = blank,
        };
    }

    /// <summary>
    /// Validate <paramref name="img"/> strictly under <paramref name="prof"/>, ignoring auto-detection. Used to prove a
    /// cross-rule check such as "a Ram image must NOT pass the ZJ 5.9 rule".
    /// </summary>
    public static bool ValidatesUnder(byte[] img, ChecksumProfile prof)
    {
        if (img.Length != Pcm.FlashSize) return false;
        int sum = 0;
        for (int i = prof.ChecksumStart; i < prof.ChecksumEnd; i++) sum = (sum + img[i]) & 0xFF;
        if (sum != img[prof.ChecksumTargetAddr]) return false;
        if (prof.RequireBank3Blank && !IsBlankRange(img, 0x30000, 0x40000)) return false;
        return true;
    }

    private static bool IsBlankRange(byte[] img, int start, int end)
    {
        for (int i = start; i < end; i++) if (img[i] != 0xFF) return false;
        return true;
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

    /// <summary>The ASCII text in <paramref name="bytes"/> (any non-printable byte ends the string), e.g. the Ram
    /// image's "56040273AG" at 0x1014.</summary>
    public static string AsciiText(ReadOnlySpan<byte> bytes)
    {
        var c = new char[bytes.Length];
        int n = 0;
        foreach (byte b in bytes)
        {
            if (b < 0x20 || b > 0x7E) break;
            c[n++] = (char)b;
        }
        return new string(c, 0, n);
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
