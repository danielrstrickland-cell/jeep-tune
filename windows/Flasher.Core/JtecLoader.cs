using System.Security.Cryptography;
using System.Text;

namespace JeepFlasher.Core;

/// <summary>
/// OUR OWN read-only 68HC16 (CPU16) loader for test 2 (<see cref="ProbeB"/>). It is uploaded into the PCM's RAM in
/// bootstrap mode and run; on entry it sends one run-signal byte (0x22), then it only reads flash bytes and sends
/// them back over SCI. It can NOT erase or program the flash — see <see cref="HasNoFlashWrite()"/> and the listing.
/// We wrote it ourselves; no ChryslerScanner (GPL) code was copied.
///
/// SAFE BY CONSTRUCTION (checkable):
///   * The only flash access is a READ (ldaa $00,x). The only stores go to internal-RAM scratch ($F8080-$F8083) and
///     to the SCI data register (SCDR, $7C0F,z). There is no erase (20,20,A0) or program (40/C0) sequence anywhere.
///   * ProbeB runs it with the programming voltage ENFORCED OFF (readback &lt; 1 V before upload), so the 28F010 chips
///     are in read mode and can't be programmed even if the upload mis-lands. Two independent guarantees.
///   * <see cref="Sha256Hex"/> pins the exact bytes; <see cref="IntegrityOk"/> refuses any altered loader.
///
/// NOT PROVEN AT THE DESK (tested only on the real PCM by Probe B; a failure there harms nothing): the bootstrap
/// upload/run command bytes are source-pinned (ChryslerScanner board thread 8 + dino2gnt/SBECBootloader) but the
/// JTEC LOAD ADDRESS / its width is not; and the loader's internal scratch ($F8080) and SCI byte/bit layout are
/// reasoned from the real image, not run. If it uploads+runs but reads garbage, that is the byte/bit layout to fix.
///
/// Encoding proof: every byte was assembled by our tiny CPU16 assembler and round-tripped through the MAME-derived
/// disassembler; each instruction and branch target disassembles exactly as intended (see /tmp/analysis/loader).
///
/// ASSEMBLY LISTING (Z=$8000, ZK=$0F so $7Cxx,z = QSM $FFC00; XK:IX = 20-bit flash address; IY = byte counter):
///   start:  ldab #$0F ; tbzk ; ldz #$8000           ; point Z/ZK at the QSM block
///           ldaa #$22                               ; run-signal
///   rdy:    ldab $7C0C,z ; bitb #$01 ; beq rdy       ; wait SCI TDRE
///           staa $7C0F,z                            ; SEND 0x22 ("loader running") -- ProbeB waits for this
///   main:
///   rxbank: ldab $7C0D,z ; bitb #$40 ; beq rxbank    ; wait SCI RDRF
///           ldab $7C0F,z ; tbxk                      ; bank -> XK
///   rxhi:   (wait) ldaa $7C0F,z ; staa $80,z         ; addr hi -> scratch
///   rxlo:   (wait) ldaa $7C0F,z ; staa $81,z         ; addr lo -> scratch
///           ldx $80,z                                ; IX = addr hi:lo
///   rxlh:   (wait) ldaa $7C0F,z ; staa $82,z         ; len hi
///   rxll:   (wait) ldaa $7C0F,z ; staa $83,z         ; len lo
///           ldy $82,z                                ; IY = len
///   stream: ldaa $00,x                               ; READ flash[XK:IX]  (the only flash access)
///   txw:    ldab $7C0C,z ; bitb #$01 ; beq txw        ; wait SCI TDRE
///           staa $7C0F,z                             ; send the byte
///           aix #1 ; aiy #-1 ; bne stream            ; next byte
///           bra main                                 ; next request
/// </summary>
public static class JtecLoader
{
    /// <summary>The proven loader bytes (118). Position-independent code; see the listing.</summary>
    public static readonly byte[] Code =
    {
        0xF5,0x0F,0x37,0x9E,0x37,0xBE,0x80,0x00,0x75,0x22,0x17,0xE5,0x7C,0x0C,0xF9,0x01,
        0xB7,0xF4,0x17,0x6A,0x7C,0x0F,0x17,0xE5,0x7C,0x0D,0xF9,0x40,0xB7,0xF4,0x17,0xE5,
        0x7C,0x0F,0x37,0x9C,0x17,0xE5,0x7C,0x0D,0xF9,0x40,0xB7,0xF4,0x17,0x65,0x7C,0x0F,
        0x6A,0x80,0x17,0xE5,0x7C,0x0D,0xF9,0x40,0xB7,0xF4,0x17,0x65,0x7C,0x0F,0x6A,0x81,
        0xEC,0x80,0x17,0xE5,0x7C,0x0D,0xF9,0x40,0xB7,0xF4,0x17,0x65,0x7C,0x0F,0x6A,0x82,
        0x17,0xE5,0x7C,0x0D,0xF9,0x40,0xB7,0xF4,0x17,0x65,0x7C,0x0F,0x6A,0x83,0xED,0x82,
        0x45,0x00,0x17,0xE5,0x7C,0x0C,0xF9,0x01,0xB7,0xF4,0x17,0x6A,0x7C,0x0F,0x3C,0x01,
        0x3D,0xFF,0xB6,0xE8,0xB0,0x9C,
    };

    /// <summary>SHA-256 of the audited <see cref="Code"/>. Pins the exact loader; see <see cref="IntegrityOk"/>.</summary>
    public static readonly string Sha256Hex = "6590004f9c0482a05ff13af4713cfe9d29ec6c10917545d4c0491be4c2463343";

    /// <summary>The byte the loader sends over SCI the moment it starts running (the run-signal ProbeB waits for).</summary>
    public const byte RunSignal = 0x22;

    /// <summary>Assumed RAM address the bootstrap uploads the loader to and runs it from. UNCONFIRMED (internal RAM).
    /// The code is position-independent, so this only needs to be real, runnable RAM. ProbeB sends the FULL address
    /// (no truncation).</summary>
    public const int LoadAddr = 0xF8000;
    public const int Entry = 0xF8000;

    // ---- the loader's own PC-facing read protocol (we defined it) ----
    /// <summary>A read request is these 5 bytes; the loader then streams <c>Len</c> bytes back. addr+len must stay
    /// within one 64 KB bank (the loader does not carry IX across a bank boundary).</summary>
    public const int RequestBytes = 5;   // bank, addrHi, addrLo, lenHi, lenLo
    public static byte[] ReadRequest(int bank, int addr, int len) =>
        new[] { (byte)bank, (byte)(addr >> 8), (byte)addr, (byte)(len >> 8), (byte)len };

    /// <summary>Recomputes SHA-256 of <see cref="Code"/> and checks it against <see cref="Sha256Hex"/>. ProbeB calls
    /// this before uploading and refuses on mismatch, so an altered loader is never sent.</summary>
    public static bool IntegrityOk()
    {
        using var sha = SHA256.Create();
        byte[] h = sha.ComputeHash(Code);
        var sb = new StringBuilder(h.Length * 2);
        foreach (byte b in h) sb.Append(b.ToString("x2"));
        return string.Equals(sb.ToString(), Sha256Hex, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True iff the audited loader contains no flash erase/program command and no store that targets flash.</summary>
    public static bool HasNoFlashWrite() => HasNoFlashWrite(Code);

    /// <summary>
    /// The opcode scan, exposed on arbitrary bytes so it can be tested on a malicious pattern. Rejects the 28F010
    /// bulk-erase sequence 20,20,A0 and any store opcode except the two whitelisted <c>staa</c> forms (to RAM scratch
    /// $80-$83,z, or to the SCI data register $7C0F,z). Unknown/garbled bytes also reject.
    /// </summary>
    public static bool HasNoFlashWrite(byte[] c)
    {
        for (int i = 0; i + 2 < c.Length; i++)
            if (c[i] == 0x20 && c[i + 1] == 0x20 && c[i + 2] == 0xA0) return false;
        var storeZ8 = new HashSet<byte> { 0x80, 0x81, 0x82, 0x83 };
        int p = 0;
        while (p < c.Length)
        {
            int len = InsnLen(c, p);
            if (len <= 0 || p + len > c.Length) return false;
            byte op = c[p];
            if (op == 0x6A)                                   // staa $off,z (page0) -> must be scratch
            {
                if (!storeZ8.Contains(c[p + 1])) return false;
            }
            else if (op == 0x17 && c[p + 1] == 0x6A)          // staa $xxxx,z (page1) -> must be SCDR
            {
                int off = (c[p + 2] << 8) | c[p + 3];
                if (off != 0x7C0F) return false;
            }
            else if (IsBannedStore(c, p)) return false;       // any other store => reject
            p += len;
        }
        return true;
    }

    private static bool IsBannedStore(byte[] c, int p)
    {
        byte op = c[p];
        byte[] page0Store = { 0x4A, 0x5A, 0xCA, 0xDA, 0xEA, 0x8A, 0x9A, 0xAA };   // 0x6A handled above
        if (Array.IndexOf(page0Store, op) >= 0) return true;
        if ((op == 0x17 || op == 0x27 || op == 0x37) && p + 1 < c.Length)
        {
            byte lo = c[p + 1];
            byte[] pagedStore = { 0x4A, 0x5A, 0xCA, 0xDA, 0xEA, 0x8A, 0x9A, 0xAA };  // staa(!=6A)/stab/std
            if (Array.IndexOf(pagedStore, lo) >= 0) return true;
        }
        return false;
    }

    private static int InsnLen(byte[] c, int p)
    {
        byte op = c[p];
        switch (op)
        {
            case 0xF5: case 0x75: case 0xF9: case 0x6A: case 0xEC: case 0xED:
            case 0x45: case 0x3C: case 0x3D: case 0xB0: case 0xB6: case 0xB7:
                return 2;
            case 0x37:
                return p + 1 < c.Length && c[p + 1] is 0x9C or 0x9E or 0x9D or 0x9F ? 2 : 4;
            case 0x17: case 0x27:
                return 4;
            default:
                return -1;
        }
    }
}
