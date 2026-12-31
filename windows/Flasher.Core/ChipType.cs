namespace JeepFlasher.Core;

/// <summary>
/// The flash chip the JTEC uses. The write refuses to erase a chip it has no algorithm for, because the erase/program
/// recipe (pulse counts, pre-erase conditioning) differs by part. This unit's chip is NOT yet identified on Dan's PCM
/// (research/flash-recovery/findings.md, "OPEN RISK"): the two-chip 28F010 layout is inferred from older JTECs, while
/// a single 256K chip would point to a JTEC+ with a DIFFERENT algorithm. So the type is a required, confirmed input to
/// the write, and the live electronic ID is read (under programming voltage) as the first gated step of the real write.
/// </summary>
public enum FlashChip
{
    /// <summary>Not identified. The write MUST refuse — we never erase a chip we can't name.</summary>
    Unknown = 0,
    /// <summary>Two TI/AMD 28F010 (128K×8) devices, the inferred older-JTEC layout. We have this bulk-erase algorithm.</summary>
    Jtec_28F010_x2,
    /// <summary>A single 256K device as seen on some 2000+ vehicles (JTEC+). Its algorithm differs and is NOT implemented.</summary>
    JtecPlus_256k,
}

/// <summary>
/// The erase/program algorithm limits from the 28F010 data sheets (findings §3): program every byte to 0x00 before a
/// bulk erase, erase with verify capped at 1000 pulses, blank-check, then program with a 25-pulse cap. The pulse-cap
/// and verify LOGIC lives in <see cref="WriteJob"/>; the actual chip command bytes come from <see cref="ProgProtocol"/>.
/// </summary>
public static class FlashAlgorithm
{
    /// <summary>Max bulk-erase pulses before the write gives up (28F010 data sheet). Each pulse is one Erase command.</summary>
    public const int EraseVerifyPulseCap = 1000;
    /// <summary>Max program pulses per block before the write gives up (28F010 data sheet).</summary>
    public const int ProgramPulseCap = 25;

    /// <summary>
    /// Programming-voltage (Vpp) floor, in millivolts, watched DURING the erase and program passes. The 28F010 needs
    /// ~12 V Vpp at the chip; if it sags below this under the write's current draw, the burn must abort before the chip
    /// is left half-programmed (findings §3: idle voltage can look fine and sag under load). The exact minimum is to be
    /// CONFIRMED from the 28F010 Vpp spec / a real capture; 11.5 V is a conservative floor for a 12 V part.
    /// </summary>
    public const uint FlashVppFloorMv = 11500;

    /// <summary>
    /// Expected flash electronic ID (manufacturer byte + device byte) for the two-chip 28F010 layout, read with the
    /// Read-Identifier (0x90) command under programming voltage. PLACEHOLDER — the real value is to be CONFIRMED from
    /// the TI/AMD 28F010 data sheet and a live capture on Dan's PCM; it does NOT feed any confirmation flag and does
    /// not change the write lock. The write refuses to erase unless the live ID matches this.
    /// </summary>
    public static readonly byte[] Expected28F010Id = { 0x89, 0xB4 };

    /// <summary>The expected electronic ID for a chip type, or null for a type we have no ID for (never erase it).</summary>
    public static byte[]? ExpectedId(FlashChip chip) =>
        chip == FlashChip.Jtec_28F010_x2 ? Expected28F010Id : null;

    /// <summary>True when the live electronic ID matches the expected ID exactly.</summary>
    public static bool IdMatches(byte[] expected, byte[] live) =>
        live.Length == expected.Length && live.AsSpan().SequenceEqual(expected);

    /// <summary>True only for chip types whose erase/program algorithm this code actually has.</summary>
    public static bool HaveAlgorithm(FlashChip chip) => chip == FlashChip.Jtec_28F010_x2;

    /// <summary>A reason the chip may not be erased, or null if it is a supported type.</summary>
    public static string? Blocker(FlashChip chip) => chip switch
    {
        FlashChip.Unknown =>
            "The flash chip type is not identified. The write will not erase an unknown chip. "
            + "Identify it (read the electronic ID under programming voltage) before writing.",
        FlashChip.JtecPlus_256k =>
            "This is a JTEC+ (single 256K chip). Its erase/program algorithm is not implemented, so the write is blocked.",
        FlashChip.Jtec_28F010_x2 => null,
        _ => "Unsupported flash chip type; the write is blocked.",
    };
}
