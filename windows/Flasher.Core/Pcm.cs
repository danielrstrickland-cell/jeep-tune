namespace JeepFlasher.Core;

public sealed class LinkException(string message) : Exception(message);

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
/// stock backup. This is the only command the class can send.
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
        return Parse(sci.Transact(rq, shape == AnswerShape.Echo ? 5 : 4, TimeoutMs), addr, shape);
    }

    /// <summary>One flash byte, up to 3 tries. Needs <see cref="LinkTest"/> first.</summary>
    public byte ReadByte(int addr)
    {
        AnswerShape shape = Shape ?? throw new InvalidOperationException("run the link test first");
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0) { Thread.Sleep(100); sci.ClearRx(); }
            int v = ReadOnce(addr, shape);
            if (v >= 0) return (byte)v;
        }
        throw new LinkException($"no valid answer for address 0x{addr:X5} after 3 tries");
    }

    /// <summary>
    /// Finds out how answers arrive through this cable by reading the 4 part-number bytes, and returns them.
    /// Only shapes that repeat the address are accepted; a bare value with no address is refused.
    /// </summary>
    public byte[] LinkTest()
    {
        Shape = null;
        // Listen until the line goes quiet, so the true answer shape shows in the trace whatever it is.
        byte[] first = sci.Transact(Request(PartNumberAddr), 0, 1500, 120);
        AnswerShape[] order =
            Parse(first, PartNumberAddr, AnswerShape.Echo) >= 0 ? new[] { AnswerShape.Echo, AnswerShape.ByteByByte }
            : Parse(first, PartNumberAddr, AnswerShape.AddressOnly) >= 0 ? new[] { AnswerShape.AddressOnly, AnswerShape.ByteByByte }
            : new[] { AnswerShape.ByteByByte };
        foreach (AnswerShape shape in order)
        {
            Thread.Sleep(60);
            sci.ClearRx();
            byte[] part = new byte[4];
            bool ok = true;
            for (int i = 0; i < 4 && ok; i++)
            {
                int v = ReadOnce(PartNumberAddr + i, shape);
                if (v < 0) ok = false; else part[i] = (byte)v;
            }
            // Same 4 bytes twice in a row before the shape is trusted.
            for (int i = 0; i < 4 && ok; i++) ok = ReadOnce(PartNumberAddr + i, shape) == part[i];
            if (ok) { Shape = shape; return part; }
        }
        throw new LinkException(first.Length == 0
            ? "The engine computer did not answer. Check: key ON, engine off, cable fully seated."
            : "The engine computer answered, but not in a form that repeats the address, so reads can't be trusted. "
              + "Save the log and send it in.");
    }
}
