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
}

/// <summary>
/// Reads the JTEC engine computer with SCI command 26 (read one flash byte), the same command Jeep Tune used for the
/// stock backup. This is the only command the class can send. After a bad answer it also sends 00 bytes, see <see cref="Resync"/>.
/// A request always goes to the cable as ONE 4-byte message, and the cable sends it out by itself. It is never sent byte by
/// byte: the engine computer drops a request that pauses too long, and would take the next address byte as a new command.
/// </summary>
public sealed class Pcm(SciChannel sci)
{
    public const int FlashSize = 0x40000;
    public const int PartNumberAddr = 0x273F;
    // How long the line must be silent before an answer counts as missed. A slow laptop hands answers over 1-2 s late.
    private const int TimeoutMs = 2500;
    // Longer than the engine computer keeps a half-received request. Its code counts one down after every byte (0x12E06) and
    // then clears it; in the log of 2026-12-25 one was gone after a gap of about 1 s.
    private const int SilenceMs = 2000;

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
            default:
                return rx.Length == 4 && rx.AsSpan(0, 3).SequenceEqual(rq.AsSpan(1, 3)) ? rx[3] : -1;
        }
    }

    private int ReadOnce(int addr, AnswerShape shape)
    {
        byte[] rq = Request(addr);
        byte[] all = sci.Transact(rq, shape == AnswerShape.Echo ? 5 : 4, TimeoutMs);
        // Something came back but no 26: the command byte itself was lost, so the address bytes may have been read as a command.
        if (shape == AnswerShape.Echo && all.Length > 0 && Array.IndexOf(all, (byte)0x26) < 0)
            throw new KeyCycleException($"garbled answer at 0x{addr:X5} ({SciChannel.Hex(all)}). Turn the key OFF, wait 10 seconds, turn it ON, then start again");
        int v = Parse(all, addr, shape);
        int echo = shape == AnswerShape.Echo ? 4 : 3;
        if (v < 0 && !(all.Length >= echo && all.AsSpan(0, echo).SequenceEqual(rq.AsSpan(4 - echo)))) LostEchoes++;
        return v;
    }

    /// <summary>
    /// Answers in which the request itself did not come back whole: bytes may have been lost on the way to the engine computer.
    /// A cable setting that does this is too fast and must not be used any longer.
    /// </summary>
    public int LostEchoes { get; private set; }

    /// <summary>Requests that had to be repeated since this connection was made.</summary>
    public int Retries { get; private set; }

    /// <summary>One flash byte with a single try, or -1. For the speed test, where a miss is a result.</summary>
    public int TryByte(int addr) => ReadOnce(addr, Shape ?? throw new InvalidOperationException("run the link test first"));

    /// <summary>
    /// Makes sure the engine computer is not holding a half-received request. Otherwise the bytes of the NEXT request would
    /// finish the old one and its leftover address bytes could be taken as commands (24, 27, 28 and 29 write memory).
    /// First silence, for longer than it keeps one. Only then three 00s in one message: idle, it answers each with 00 and
    /// ignores it (56041519AE code, dispatcher 0x0C958). Any other answer means it was not idle, so the same again.
    /// </summary>
    public void Resync()
    {
        for (int i = 0; i < 3; i++)
        {
            sci.Pause(SilenceMs);
            sci.ClearRx();
            byte[] rx = sci.Transact(new byte[3], 3, TimeoutMs);
            sci.ClearRx();
            if (rx.Length == 0 || rx.Length == 3 && rx.All(b => b == 0)) return;
        }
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
        byte[] first = Array.Empty<byte>();
        AnswerShape? found = null;
        for (int attempt = 0; attempt < 3 && found == null; attempt++)
        {
            byte[] rx = sci.Transact(Request(PartNumberAddr), 0, TimeoutMs, 600);
            if (rx.Length > 0) first = rx;
            foreach (AnswerShape s in new[] { AnswerShape.Echo, AnswerShape.AddressOnly })
                if (found == null && Parse(rx, PartNumberAddr, s) >= 0) found = s;
            if (found == null) Resync();
        }
        if (found is AnswerShape shape)
        {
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
            : "The engine computer answered, but not cleanly enough to trust. Save the log and send it in.");
    }
}
