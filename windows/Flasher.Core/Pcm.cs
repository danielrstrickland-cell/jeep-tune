namespace JeepFlasher.Core;

public class LinkException(string message) : Exception(message);

/// <summary>The computer may be holding something other than a read request. Nothing more may be sent until the key has been cycled.</summary>
public sealed class KeyCycleException(string message) : LinkException(message);

/// <summary>How an answer to "26 HH MM LL" arrives through this cable. Every accepted shape carries the address back.</summary>
public enum AnswerShape
{
    /// <summary>26 HH MM LL VV: the computer echoes the request, then the value.</summary>
    Echo,
    /// <summary>HH MM LL VV.</summary>
    AddressOnly,
    /// <summary>Request bytes sent one at a time, each echo checked, then VV.</summary>
    ByteByByte,
}

/// <summary>
/// Reads the JTEC engine computer with SCI command 26 (read one flash byte), the same command Jeep Tune used for the
/// stock backup. This is the only command the class can send. After a bad answer it also sends 00 bytes, see <see cref="Resync"/>.
/// </summary>
public sealed class Pcm(SciChannel sci)
{
    public const int FlashSize = 0x40000;
    public const int PartNumberAddr = 0x273F;
    // Per-byte read timeout. Generous for slow hosts/links: observed round trips on a Pentium-M host were ~0.8 s.
    private const int TimeoutMs = 1200;

    public AnswerShape? Shape { get; private set; }

    /// <summary>The underlying channel, so a job can read its timing totals.</summary>
    public SciChannel Channel => sci;

    private static byte[] Request(int addr)
    {
        if (addr < 0 || addr >= FlashSize) throw new ArgumentOutOfRangeException(nameof(addr));
        return new byte[] { 0x26, (byte)(addr >> 16), (byte)(addr >> 8), (byte)addr };
    }

    /// <summary>The value if the bytes fit the shape for this address, else -1.</summary>
    public static int Parse(byte[] rx, int addr, AnswerShape shape)
    {
        byte[] rq = Request(addr);
        switch (shape)
        {
            case AnswerShape.Echo:
                return rx.Length == 5 && rx.AsSpan(0, 4).SequenceEqual(rq) ? rx[4] : -1;
            case AnswerShape.AddressOnly:
                return rx.Length == 4 && rx.AsSpan(0, 3).SequenceEqual(rq.AsSpan(1, 3)) ? rx[3] : -1;
            default:
                return -1;
        }
    }

    private int ReadOnce(int addr, AnswerShape shape)
    {
        byte[] rq = Request(addr);
        if (shape == AnswerShape.ByteByByte)
        {
            for (int i = 0; i < 4; i++)
            {
                bool last = i == 3;
                byte[] rx = sci.Transact(new[] { rq[i] }, last ? 2 : 1, TimeoutMs);
                if (rx.Length < 1 || rx[0] != rq[i]) return -1;
                if (last) return rx.Length == 2 ? rx[1] : -1;
                if (rx.Length != 1) return -1;
            }
            return -1;
        }
        byte[] all = sci.Transact(rq, shape == AnswerShape.Echo ? 5 : 4, TimeoutMs);
        // Something came back but no 26: the command byte itself was lost, so the address bytes may have been read as a command.
        if (shape == AnswerShape.Echo && all.Length > 0 && Array.IndexOf(all, (byte)0x26) < 0)
            throw new KeyCycleException($"garbled answer at 0x{addr:X5} ({SciChannel.Hex(all)}). Turn the key OFF, wait 10 seconds, turn it ON, then start again");
        return Parse(all, addr, shape);
    }

    /// <summary>Requests that had to be repeated since this connection was made.</summary>
    public int Retries { get; private set; }

    /// <summary>One flash byte with a single try, or -1. For the speed test, where a miss is a result.</summary>
    public int TryByte(int addr) => ReadOnce(addr, Shape ?? throw new InvalidOperationException("run the link test first"));

    /// <summary>
    /// Clears a half-received request out of the engine computer. Without this, the bytes of the NEXT request would finish
    /// the old one and its leftover address bytes could be taken as commands (24, 27, 28 and 29 write memory).
    /// From the 56041519AE code (dispatcher 0x0C958): 26 takes 3 more bytes, so three 00s always finish it, as a read of a
    /// real address; and with nothing pending, a byte below 10 is echoed as 00 and ignored.
    /// </summary>
    public void Resync()
    {
        sci.Pause(100);
        for (int i = 0; i < 3; i++) sci.Transact(new byte[] { 0 }, 0, 500, 60);
        sci.ClearRx();
    }

    /// <summary>One flash byte, up to 3 tries. Needs <see cref="LinkTest"/> first.</summary>
    public byte ReadByte(int addr)
    {
        AnswerShape shape = Shape ?? throw new InvalidOperationException("run the link test first");
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0) { Retries++; Resync(); }
            int v = ReadOnce(addr, shape);
            if (v >= 0) return (byte)v;
        }
        Resync();
        throw new LinkException($"no valid answer for address 0x{addr:X5} after 3 tries");
    }

    // One missed answer must not make the link test give up a form that works: byte by byte costs four round trips per byte.
    private int Patient(int addr, AnswerShape shape)
    {
        int v = -1;
        for (int attempt = 0; attempt < 3 && v < 0; attempt++)
        {
            if (attempt > 0) Resync();
            v = ReadOnce(addr, shape);
        }
        return v;
    }

    /// <summary>
    /// Finds out how answers arrive through this cable by reading the 4 part-number bytes, and returns them.
    /// Only shapes that repeat the address are accepted; a bare value with no address is refused.
    /// </summary>
    public byte[] LinkTest()
    {
        Shape = null;
        Resync();   // an earlier run may have been cut off in the middle of a request
        // Listen until the line goes quiet, so the true answer shape shows in the trace whatever it is.
        byte[] first = sci.Transact(Request(PartNumberAddr), 0, 1500, 120);
        AnswerShape[] order =
            Parse(first, PartNumberAddr, AnswerShape.Echo) >= 0 ? new[] { AnswerShape.Echo, AnswerShape.ByteByByte }
            : Parse(first, PartNumberAddr, AnswerShape.AddressOnly) >= 0 ? new[] { AnswerShape.AddressOnly, AnswerShape.ByteByByte }
            : new[] { AnswerShape.ByteByByte };
        foreach (AnswerShape shape in order)
        {
            Resync();
            byte[] part = new byte[4];
            bool ok = true;
            for (int i = 0; i < 4 && ok; i++)
            {
                int v = Patient(PartNumberAddr + i, shape);
                if (v < 0) ok = false; else part[i] = (byte)v;
            }
            // Same 4 bytes twice in a row before the shape is trusted.
            for (int i = 0; i < 4 && ok; i++) ok = Patient(PartNumberAddr + i, shape) == part[i];
            if (ok) { Shape = shape; return part; }
        }
        throw new LinkException(first.Length == 0
            ? "The engine computer did not answer. Check: key ON, engine off, cable fully seated."
            : "The engine computer answered, but not in a form that repeats the address, so reads can't be trusted. "
              + "Save the log and send it in.");
    }
}
