using System.Diagnostics;

namespace JeepFlasher.Core;

/// <summary>
/// Flash programming over a real J2534 SCI cable. Every PCM-specific value comes from <see cref="ProgProtocol"/>.
///
/// Hard rule (project rule: no feature built on an estimated value): if any value is still unconfirmed for this
/// PCM, <see cref="Enter"/> throws before touching the cable. So on real hardware this class does nothing until Dan
/// has confirmed the bootstrap, seed/key, kernel and worker values from a real capture. The simulated PCM in the
/// tests uses the same protocol object but is reached through a different programmer, so the write path can still be
/// exercised end to end in software.
///
/// Wire framing (mirror of the simulator). Addresses are 3 bytes, big-endian. The loader runs at high speed and its
/// replies are taken as pure payloads (no echo) — itself a modelling choice to confirm on the real loader.
///   ping    [ping]                                  -> [pong]
///   seed    [seedReq]                               -> [seed x SeedLength]
///   key     [keySubmit, key...]                     -> [KeyAccepted]
///   upload  [uploadCmd, a2,a1,a0, len, data, csum8] -> [uploadAck]
///   run     [runKernel, a2,a1,a0]                   -> [runAck]
///   erase   [eraseCmd, s2,s1,s0, e2,e1,e0]          -> [eraseAck]   (slow: polled)
///   write   [writeLoad, a2,a1,a0, len, data, csum8] -> [writeLoadAck]; [writeCommit, a2,a1,a0] -> [writeCommitAck]
///   read    [readCmd, a2,a1,a0, len]                -> [readAck, data x len]
/// </summary>
public sealed class SciProgrammer(SciChannel sci, ProgProtocol p) : IProgrammer
{
    private const int HandshakeMs = 600, StepMs = 800, WriteMs = 1500, ReadMs = 1500, EraseMs = 25000, HelloMs = 5000;

    private bool _voltageOn;

    public int BlockSize => p.WriteBlock;
    public bool IsReal => true;

    public void Enter(Func<bool> keyOn, Action<ProgStep, string> report)
    {
        if (!p.AllConfirmed)
            throw new ProgrammerException(
                "Writing to a real engine computer is blocked: these values are not yet confirmed for 56041519AE — "
                + string.Join("; ", p.Unconfirmed())
                + ". Confirm them from a real bootstrap-mode capture first. (The simulated PCM is not a confirmation.)");
        if (p.Kernel is not { Length: > 0 })
            throw new ProgrammerException("No RAM worker kernel is loaded. The write path cannot run without it.");
        // Defense-in-depth: refuse to upload unless OUR audited worker kernel still matches its pinned SHA-256,
        // mirroring how ProbeB guards JtecLoader.IntegrityOk() before an upload. A tampered/corrupted kernel is never
        // sent to a real PCM. (This runs before any voltage is applied, so nothing is touched on a failure.)
        if (!JtecWriteKernel.IntegrityOk())
            throw new ProgrammerException(
                "Internal check failed: the worker-kernel bytes don't match their audited SHA-256. Nothing uploaded.");

        report(ProgStep.EnterBootstrap, $"Putting {p.BootstrapMillivolts / 1000.0:0.0} V on SCI-RX (pin {sci.ProgPin}).");
        sci.SetProgrammingVoltage(p.BootstrapMillivolts);
        _voltageOn = true;

        report(ProgStep.KeyOn, "Turn the ignition ON (engine OFF) now.");
        if (!keyOn()) { Leave(); throw new ProgrammerException("Cancelled before the engine computer entered bootstrap."); }

        report(ProgStep.EnterBootstrap, "Waiting for the computer to enter bootstrap...");
        if (!WaitForByte(p.BootstrapHello, HelloMs))
            throw new ProgrammerException("The computer did not signal bootstrap entry. Key OFF, wait 15 s, and try again.");

        sci.SetProgrammingVoltage(J2534.VOLTAGE_OFF);
        _voltageOn = false;
        Thread.Sleep(50);
        sci.ClearRx();
        sci.Reconnect(p.BootstrapBaud);

        report(ProgStep.Handshake, "Waking the loader.");
        ExpectAck(new[] { p.BootstrapPing }, p.BootstrapPong, HandshakeMs, "loader handshake");

        report(ProgStep.Unlock, "Unlocking (seed/key).");
        byte[] seed = Exact(new[] { p.SeedRequest }, p.SeedLength, StepMs, "security seed");
        byte[] key = p.SeedToKey(seed);
        ExpectAck(Concat(new[] { p.KeySubmit }, key), p.KeyAccepted, StepMs, "security key");

        report(ProgStep.UploadKernel, $"Uploading the worker kernel ({p.Kernel!.Length} bytes).");
        for (int off = 0; off < p.Kernel.Length; off += p.UploadBlock)
        {
            int n = Math.Min(p.UploadBlock, p.Kernel.Length - off);
            ExpectAck(Block(p.UploadCommand, p.KernelLoadAddr + off, p.Kernel.AsSpan(off, n)), p.UploadAck, StepMs, "kernel upload");
        }
        ExpectAck(Addr(p.RunKernel, p.KernelLoadAddr), p.RunAck, StepMs, "start kernel");
    }

    public byte[] ReadElectronicId()
    {
        // 28F010 Read-Identifier (0x90): under programming voltage the chip answers with manufacturer + device code.
        // Wire framing is a SCAFFOLD to confirm from a real capture (reply shape unknown for the JTEC loader). It is
        // reached only after Enter() succeeds, and Enter throws while AllConfirmed is false, so this never runs on a
        // real cable until the protocol is confirmed; the write lock holds.
        Vpp(true);
        byte[] rx = Exact(new[] { p.ElectronicIdCommand }, 1 + 2, StepMs, "read electronic ID");
        if (rx[0] != p.ReadAck) throw new ProgrammerException($"electronic ID: bad ack 0x{rx[0]:X2}");
        return new[] { rx[1], rx[2] };
    }

    public void Erase(int start, int end, Action<int> progress, CancellationToken cancel)
    {
        Vpp(true);
        cancel.ThrowIfCancellationRequested();
        progress(0);
        sci.ClearRx();
        // Erase is slow (notes: ~15 s), so the ack carries its own long timeout rather than a poll loop.
        var tx = new byte[] { p.EraseCommand, B2(start), B1(start), B0(start), B2(end), B1(end), B0(end) };
        ExpectAck(tx, p.EraseAck, EraseMs, "erase");
        progress(end - start);
    }

    public void ProgramZero(int addr, int length)
    {
        Vpp(true);
        // Programming only clears bits (to 0), so the pre-erase 0x00 pass uses the same program command as a normal
        // write, with an all-zero payload. The chip command bytes come from ProgProtocol; with AllConfirmed false this
        // never reaches a real cable (Enter throws first), so the write lock holds.
        var zeros = new byte[length];
        ExpectAck(Block(p.WriteLoad, addr, zeros), p.WriteLoadAck, WriteMs, $"zero buffer at 0x{addr:X5}");
        ExpectAck(Addr(p.WriteCommit, addr), p.WriteCommitAck, WriteMs, $"burn zeros at 0x{addr:X5}");
    }

    public void WriteBlock(int addr, ReadOnlySpan<byte> data)
    {
        Vpp(true);
        ExpectAck(Block(p.WriteLoad, addr, data), p.WriteLoadAck, WriteMs, $"write buffer at 0x{addr:X5}");
        ExpectAck(Addr(p.WriteCommit, addr), p.WriteCommitAck, WriteMs, $"burn at 0x{addr:X5}");
    }

    public byte[] ReadBack(int addr, int length)
    {
        var tx = new byte[] { p.ReadCommand, B2(addr), B1(addr), B0(addr), (byte)(length >> 8), (byte)length };
        byte[] rx = Exact(tx, 1 + length, ReadMs, $"read-back at 0x{addr:X5}");
        if (rx[0] != p.ReadAck) throw new ProgrammerException($"read-back at 0x{addr:X5}: bad ack 0x{rx[0]:X2}");
        var body = new byte[rx.Length - 1];
        Array.Copy(rx, 1, body, 0, body.Length);
        return body;
    }

    public byte[] ReadBackVerify(int addr, int length, byte marginCommand)
    {
        // 28F010 margin-mode verify: the chip is read in erase-verify / program-verify margin mode instead of a plain
        // read. Wire framing mirrors ReadBack with the margin opcode in place of ReadCommand. SCAFFOLD — confirm the
        // real framing from a capture. Never reaches a real cable while AllConfirmed is false (Enter throws first).
        Vpp(true);
        var tx = new byte[] { marginCommand, B2(addr), B1(addr), B0(addr), (byte)(length >> 8), (byte)length };
        byte[] rx = Exact(tx, 1 + length, ReadMs, $"margin verify 0x{marginCommand:X2} at 0x{addr:X5}");
        if (rx[0] != p.ReadAck) throw new ProgrammerException($"margin verify at 0x{addr:X5}: bad ack 0x{rx[0]:X2}");
        var body = new byte[rx.Length - 1];
        Array.Copy(rx, 1, body, 0, body.Length);
        return body;
    }

    public uint ReadProgVoltageMv() => sci.ReadProgVoltage();

    public void Leave()
    {
        try { if (_voltageOn) { sci.SetProgrammingVoltage(J2534.VOLTAGE_OFF); _voltageOn = false; } }
        catch (PassThruException) { /* leaving anyway */ }
    }

    // ---- helpers ----

    private void Vpp(bool on)
    {
        if (on && (!_voltageOn)) { sci.SetProgrammingVoltage(p.FlashMillivolts); _voltageOn = true; }
    }

    private bool WaitForByte(byte want, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            byte[] rx = sci.Transact(Array.Empty<byte>(), 1, 200);
            foreach (byte b in rx) if (b == want) return true;
        }
        return false;
    }

    private void ExpectAck(byte[] tx, byte ack, int timeoutMs, string what)
    {
        byte[] rx = sci.Transact(tx, 1, timeoutMs);
        if (rx.Length < 1 || rx[0] != ack)
            throw new ProgrammerException($"{what}: expected 0x{ack:X2}, got {(rx.Length == 0 ? "nothing" : SciChannel.Hex(rx))}");
    }

    private byte[] Exact(byte[] tx, int expect, int timeoutMs, string what)
    {
        byte[] rx = sci.Transact(tx, expect, timeoutMs);
        if (rx.Length < expect)
            throw new ProgrammerException($"{what}: expected {expect} bytes, got {(rx.Length == 0 ? "nothing" : SciChannel.Hex(rx))}");
        if (rx.Length == expect) return rx;
        var trimmed = new byte[expect];
        Array.Copy(rx, 0, trimmed, 0, expect);
        return trimmed;
    }

    private static byte[] Addr(byte cmd, int addr) => new[] { cmd, B2(addr), B1(addr), B0(addr) };

    private static byte[] Block(byte cmd, int addr, ReadOnlySpan<byte> data)
    {
        // [cmd, a2,a1,a0, lenHi,lenLo, data..., csum8] — length is 2 bytes so a 256-byte block fits.
        var buf = new byte[6 + data.Length + 1];
        buf[0] = cmd; buf[1] = B2(addr); buf[2] = B1(addr); buf[3] = B0(addr);
        buf[4] = (byte)(data.Length >> 8); buf[5] = (byte)data.Length;
        data.CopyTo(buf.AsSpan(6));
        int sum = 0;
        for (int i = 0; i < data.Length; i++) sum += data[i];
        buf[^1] = (byte)(sum & 0xFF);
        return buf;
    }

    private static byte[] Concat(byte[] a, byte[] b) { var r = new byte[a.Length + b.Length]; a.CopyTo(r, 0); b.CopyTo(r, a.Length); return r; }
    private static byte B2(int a) => (byte)(a >> 16);
    private static byte B1(int a) => (byte)(a >> 8);
    private static byte B0(int a) => (byte)a;
}
