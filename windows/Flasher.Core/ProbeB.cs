using System.Diagnostics;

namespace JeepFlasher.Core;

/// <summary>
/// PROBE B — test 2. The full one-session chain: bootstrap entry → handshake → seed/key unlock (once) → upload OUR
/// read-only loader (<see cref="JtecLoader"/>) into RAM → run it → read sample bytes and compare them to Dan's
/// backup. It proves the upload + run + read path without being able to change the flash.
///
/// FLASH-SAFE BY CONSTRUCTION:
///   * It references NO erase/write/program command (never touches ProgProtocol.EraseCommand / WriteLoad /
///     WriteCommit) and uploads only <see cref="JtecLoader"/>, which <see cref="JtecLoader.HasNoFlashWrite"/> proves
///     read-only.
///   * It uses only the bootstrap entry voltage, never the flash voltage, and drops the voltage (confirmed by
///     readback) BEFORE uploading/running the loader, so the loader runs with Vpp OFF (chips in read mode).
///   * The key is submitted exactly once (no retry). A finally always drops the voltage and reads it back.
///
/// UNCONFIRMED (this probe exists to test these on the real PCM; a failure here is a result, not a fault, and nothing
/// can be harmed): the bootstrap upload/run opcodes (ProgProtocol.UploadCommand / KernelLoadAddr / RunKernel) and the
/// loader's exact RAM address / SCI byte layout. If the loader uploads and runs but the bytes don't match the backup,
/// that points at the loader's byte/bit layout, not at a damaged computer — and the write stays locked.
/// </summary>
public sealed class ProbeB(SciChannel sci, ProgProtocol p, Func<byte[], byte[]> seedToKey, ProbeTiming? timing = null)
{
    private readonly ProbeTiming _t = timing ?? new ProbeTiming();

    // ProbeB-local safety constants (ProbeTiming lives in ProbeA.cs, which stays untouched).
    private const int SettleMs = 150;                 // let the programming line discharge before we trust a readback
    private const int DrainMs = 50;                   // quiet time that ends the leftover-byte drain
    private const uint VppOffCeilingMv = 1000;        // readback must be below this before we upload/run the loader
    private const uint BootstrapCeilingMv = 12500;    // never command more than this on the programming line (F7)

    public ProbeBResult Run(Func<bool> keyOn, Action<string> log, byte[] backup, int[] sampleOffsets)
    {
        var r = new ProbeBResult();
        bool voltageOn = false;
        try
        {
            if (!Unlock(keyOn, log, r, ref voltageOn)) return r;

            // The loader is read-only AND is exactly the audited bytes; refuse to upload anything else.
            if (!JtecLoader.HasNoFlashWrite())
            {
                r.Note = "Internal check failed: the loader is not read-only. Nothing uploaded.";
                return r;
            }
            if (!JtecLoader.IntegrityOk())
            {
                r.Note = "Internal check failed: the loader bytes don't match their audited checksum. Nothing uploaded.";
                return r;
            }

            // HARD INTERLOCK (F1/F2): the loader runs with Vpp OFF, so prove the line is actually discharged before we
            // upload or run anything. If the meter can't be read, we do NOT proceed — a human must confirm with a meter.
            if (!VppConfirmedOff(log, r)) return r;

            log($"Uploading our read-only loader ({JtecLoader.Code.Length} bytes) to RAM. " +
                "It has no erase or write code and runs with the programming voltage off.");
            r.LoaderUploaded = Upload(JtecLoader.Code, JtecLoader.LoadAddr, log);
            if (!r.LoaderUploaded) { log("Upload was not echoed back byte-for-byte (the JTEC load address is the unconfirmed part)."); return r; }

            r.LoaderRan = RunLoader(JtecLoader.LoadAddr, log);
            if (!r.LoaderRan) return r;

            // Read each sample byte through the loader and compare to the backup.
            r.SampleReadOk = true;
            foreach (int off in sampleOffsets)
            {
                byte got = ReadOne(off);
                byte want = backup[off];
                if (got != want)
                {
                    r.SampleReadOk = false;
                    r.FirstMismatchOffset = off; r.GotByte = got; r.WantByte = want;
                    log($"Sample 0x{off:X5}: read 0x{got:X2}, backup has 0x{want:X2} -> MISMATCH (write stays locked).");
                    break;
                }
                log($"Sample 0x{off:X5}: 0x{got:X2} matches the backup.");
            }
            return r;
        }
        finally { DropVoltage(ref voltageOn, log, r); }
    }

    /// <summary>Item 3: read the whole flash through the loader, measuring the real byte rate.</summary>
    public FastReadResult FullReadFast(Func<bool> keyOn, Action<string> log, Action<int> progress)
    {
        var res = new FastReadResult();
        var r = new ProbeBResult();
        bool voltageOn = false;
        try
        {
            if (!Unlock(keyOn, log, r, ref voltageOn) || !JtecLoader.HasNoFlashWrite() || !JtecLoader.IntegrityOk()) { res.Note = r.Summary(); return res; }
            if (!VppConfirmedOff(log, r)) { res.Note = r.Note ?? "programming voltage not confirmed off"; return res; }
            if (!(r.LoaderUploaded = Upload(JtecLoader.Code, JtecLoader.LoadAddr, log))) { res.Note = "loader upload was not echoed back byte-for-byte"; return res; }
            if (!RunLoader(JtecLoader.LoadAddr, log)) { res.Note = "loader did not run"; return res; }

            var img = new byte[Pcm.FlashSize];
            const int block = 0x1000;                 // 4 KB blocks; never crosses a 64 KB bank
            var sw = Stopwatch.StartNew();
            for (int off = 0; off < Pcm.FlashSize; off += block)
            {
                byte[] part = ReadBlock(off, block);
                if (part.Length != block) { res.Note = $"short read at 0x{off:X5}"; res.Image = img; return res; }
                part.CopyTo(img, off);
                progress(off + block);
            }
            sw.Stop();
            res.Image = img;
            res.MsPerByte = sw.Elapsed.TotalMilliseconds / Pcm.FlashSize;
            res.Ok = true;
            res.Note = $"Full read via loader: {Pcm.FlashSize} bytes in {sw.Elapsed.TotalSeconds:0.0} s, {res.MsPerByte:0.00} ms/byte.";
            log(res.Note);
            return res;
        }
        finally { DropVoltage(ref voltageOn, log, r); }
    }

    // ---- bootstrap + unlock (same chain and safety as Probe A; duplicated to leave Probe A untouched) ----
    private bool Unlock(Func<bool> keyOn, Action<string> log, ProbeBResult r, ref bool voltageOn)
    {
        sci.Open();
        // F7: mark the line "on" BEFORE we command it (so the finally always drops it even if the call throws), and
        // clamp the commanded voltage so a bad ProgProtocol value can never drive the programming line too high.
        uint bootMv = Math.Min(p.BootstrapMillivolts, BootstrapCeilingMv);
        log($"Putting {bootMv / 1000.0:0.0} V on SCI-RX (pin {sci.ProgPin}) to enter bootstrap.");
        voltageOn = true;
        sci.SetProgrammingVoltage(bootMv);

        log("Turn the ignition ON (engine OFF) now.");
        if (!WaitKeyOn(keyOn)) { r.Note = "Cancelled before the computer entered bootstrap."; return false; }

        bool entered = WaitForByte(p.BootstrapHello, _t.HelloMs);
        sci.SetProgrammingVoltage(J2534.VOLTAGE_OFF);
        voltageOn = false;
        uint off = sci.ReadProgVoltage();
        log($"Bootstrap {(entered ? "entered" : "not signalled")}; programming voltage commanded OFF, reads {off / 1000.0:0.0} V.");
        if (!entered) { r.Note = "Did not enter bootstrap."; return false; }

        sci.ClearRx();
        sci.Reconnect(p.BootstrapBaud);

        byte[] pong = sci.Transact(new[] { p.BootstrapPing }, 1, _t.StepMs);
        if (!(pong.Length >= 1 && pong[0] == p.BootstrapPong)) { r.Note = "Handshake did not answer."; return false; }

        // Drain anything left over from the handshake, so a stray byte can't shift the seed and send a wrong key.
        byte[] stray = sci.Transact(Array.Empty<byte>(), 0, DrainMs, quietMs: DrainMs);
        if (stray.Length > 0) log($"Ignored leftover bytes after the handshake: {Show(stray)}");
        sci.ClearRx();

        byte[] seed = sci.Transact(new[] { p.SeedRequest }, p.SeedLength, _t.StepMs);
        log($"Security seed: {Show(seed)}");
        // F6: refuse to compute/send a key on a seed we don't trust — too short, or just the request byte echoed back
        // (which would mean the PCM never answered and we'd be feeding our own byte into the key math).
        if (seed.Length < p.SeedLength) { r.Note = "No security seed came back (seed too short)."; return false; }
        if (seed[0] == p.SeedRequest) { r.Note = "Seed looks like our own request echoed back, not a real seed. No key sent."; return false; }
        byte[] use = seed;
        if (seed.Length > p.SeedLength) { use = new byte[p.SeedLength]; Array.Copy(seed, use, p.SeedLength); }

        byte[] key = seedToKey(use);                 // sent ONCE, no retry
        byte[] ack = sci.Transact(Concat(new[] { p.KeySubmit }, key), 1, _t.StepMs);
        r.UnlockOk = ack.Length >= 1 && ack[0] == p.KeyAccepted;
        log($"Unlock: key {SciChannel.Hex(key)} -> {(r.UnlockOk ? "ACCEPTED" : "not accepted")}");
        if (!r.UnlockOk) r.Note = "Computer did not accept our key (unlock math or command byte wrong for this part).";
        return r.UnlockOk;
    }

    // F1/F2 interlock: the loader runs with Vpp OFF. Give the line time to discharge, then read the meter. We proceed
    // ONLY if the readback is comfortably below the write threshold. If the meter can't be read we refuse to proceed
    // and tell the operator to confirm with a handheld meter — we never assume the line is off.
    private bool VppConfirmedOff(Action<string> log, ProbeBResult r)
    {
        Thread.Sleep(SettleMs);
        uint mv;
        try { mv = sci.ReadProgVoltage(); }
        catch
        {
            r.Note = "Could not read the programming voltage back. Not uploading — confirm with a meter that pin "
                     + sci.ProgPin + " is at 0 V before retrying.";
            log(r.Note);
            return false;
        }
        if (mv >= VppOffCeilingMv)
        {
            r.Note = $"Programming voltage still reads {mv / 1000.0:0.0} V (must be below {VppOffCeilingMv / 1000.0:0.0} V). "
                     + "Not uploading the loader.";
            log(r.Note);
            return false;
        }
        log($"Programming voltage confirmed off at {mv / 1000.0:0.0} V. Safe to upload the read-only loader.");
        return true;
    }

    // ---- loader upload / run (real family protocol; uses ONLY upload+run+read, NEVER erase/write) ----
    // Preamble: UploadCommand(0x4C) + 3-byte load address + 2-byte length; then the loader bytes streamed in blocks,
    // each echoed back by the bootstrap (no per-block checksum/ack). We send the FULL 20-bit load address (F1) and
    // compare every echoed byte to what we sent (F3) — one mismatch aborts, so we never run a half-uploaded loader.
    private bool Upload(byte[] code, int loadAddr, Action<string> log)
    {
        int a = loadAddr & 0xFFFFF;                             // full 20-bit address, not truncated to 16
        var pre = new byte[] { p.UploadCommand, (byte)(a >> 16), (byte)(a >> 8), (byte)a,
                               (byte)(code.Length >> 8), (byte)code.Length };
        byte[] echo = sci.Transact(pre, pre.Length, _t.StepMs, quietMs: 50);
        if (!EchoMatches(pre, echo)) { log($"Upload header not echoed byte-for-byte: sent {Show(pre)}, got {Show(echo)}."); return false; }
        for (int o = 0; o < code.Length; o += p.UploadBlock)
        {
            int n = Math.Min(p.UploadBlock, code.Length - o);
            byte[] block = new byte[n]; Array.Copy(code, o, block, 0, n);
            byte[] bEcho = sci.Transact(block, n, _t.StepMs, quietMs: 50);
            if (!EchoMatches(block, bEcho)) { log($"Loader block at +{o} not echoed byte-for-byte; aborting before run."); return false; }
        }
        log($"Loader bytes sent to 0x{loadAddr:X5} and echoed back byte-for-byte.");
        return true;
    }

    // Start the loader: RunKernel(0x47) + 3-byte address. The loader we wrote sends its own run-signal (0x22) over SCI
    // the instant it starts (JtecLoader.RunSignal), so that byte in the reply IS the proof it is running — no separate
    // liveness ping needed.
    private bool RunLoader(int loadAddr, Action<string> log)
    {
        int a = loadAddr & 0xFFFFF;
        byte[] run = sci.Transact(new[] { p.RunKernel, (byte)(a >> 16), (byte)(a >> 8), (byte)a }, 5, _t.StepMs, quietMs: 50);
        bool ran = Array.IndexOf(run, JtecLoader.RunSignal) >= 0;
        log($"Run loader (47 {a:X5}): got {Show(run)} -> {(ran ? "loader sent its 0x22 run-signal (running)" : "no 0x22 run-signal from the loader")}");
        return ran;
    }

    private static bool EchoMatches(byte[] sent, byte[] echo)
    {
        if (echo.Length < sent.Length) return false;
        for (int i = 0; i < sent.Length; i++) if (echo[i] != sent[i]) return false;
        return true;
    }

    private byte ReadOne(int offset)
    {
        byte[] d = ReadBlock(offset, 1);
        return d.Length >= 1 ? d[0] : (byte)0xFF;
    }

    private byte[] ReadBlock(int offset, int len)
    {
        int bank = offset >> 16, addr = offset & 0xFFFF;
        byte[] hdr = JtecLoader.ReadRequest(bank, addr, len);
        return sci.Transact(hdr, len, _t.StepMs, quietMs: 50);
    }

    private void DropVoltage(ref bool voltageOn, Action<string> log, ProbeBResult r)
    {
        try { if (voltageOn) sci.SetProgrammingVoltage(J2534.VOLTAGE_OFF); } catch { /* leaving anyway */ }
        try { r.FinalVoltageMv = sci.ReadProgVoltage(); log($"Done. Programming voltage reads {r.FinalVoltageMv / 1000.0:0.0} V (expected 0.0)."); }
        catch { /* best effort */ }
    }

    private bool WaitKeyOn(Func<bool> keyOn)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < _t.KeyOnWaitMs) { if (keyOn()) return true; Thread.Sleep(100); }
        return false;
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

    private static string Show(byte[] b) => b.Length == 0 ? "nothing" : SciChannel.Hex(b);
    private static byte[] Concat(byte[] a, byte[] b) { var r = new byte[a.Length + b.Length]; a.CopyTo(r, 0); b.CopyTo(r, a.Length); return r; }
}

public sealed class ProbeBResult
{
    public bool UnlockOk, LoaderUploaded, LoaderRan, SampleReadOk;
    public int FirstMismatchOffset = -1;
    public byte GotByte, WantByte;
    public double MsPerByte;
    public uint FinalVoltageMv = uint.MaxValue;
    public string? Note;

    public string Summary()
    {
        if (!UnlockOk) return Note ?? "Unlock did not pass, so test 2 did not start.";
        if (!LoaderUploaded) return "Unlocked, but the loader upload was not acknowledged (an unconfirmed bootstrap command).";
        if (!LoaderRan) return "Loader uploaded, but it did not start (an unconfirmed bootstrap command).";
        if (!SampleReadOk) return $"Loader ran, but a byte it read did not match the backup at 0x{FirstMismatchOffset:X5} (read 0x{GotByte:X2}, backup 0x{WantByte:X2}). The write stays locked.";
        return "Loader uploaded, ran, and read back bytes that match the backup. The read path works on this computer.";
    }
}

public sealed class FastReadResult
{
    public bool Ok;
    public byte[] Image = Array.Empty<byte>();
    public double MsPerByte;
    public string Note = "";
}
