using System.Diagnostics;

namespace JeepFlasher.Core;

/// <summary>
/// PROBE A — the flash-safe programming-mode probe. It proves as much of the write chain as can be proven WITHOUT
/// ever being able to change the flash: bootstrap entry, the loader handshake, and the seed/key unlock. Then it stops.
///
/// WHY IT CANNOT WRITE FLASH (the safety case rests on what it SENDS, not on any voltage):
///   * In 68HC16 bootstrap mode the on-chip ROM has NO flash erase/write routine. Flash can only be programmed by a
///     worker kernel uploaded into RAM and run. This class NEVER uploads or runs a kernel — it has no code for it and
///     no reference to <see cref="ProgProtocol.Kernel"/>, UploadCommand, EraseCommand, WriteLoad or WriteCommit.
///   * With no kernel running, no erase/program command sequence is ever issued to the chips, so the flash array is
///     untouched regardless of what voltage is present. (These are 28F010-type chips that program at ~12 V; a low
///     voltage is NOT a reliable interlock, so the guarantee is "no write code runs", not "the voltage is low".)
///   * It uses only the bootstrap-entry voltage (<see cref="ProgProtocol.BootstrapMillivolts"/>), never the higher
///     flash voltage, and it drops the voltage as soon as the PCM is in bootstrap, then reads it back to confirm OFF.
///   * It submits the key exactly ONCE (no retry loop), so it cannot hammer the PCM into a lockout.
///
/// Running this still needs Dan's go. Nothing here is proven for the real part; the point is to find out, safely.
/// </summary>
public sealed class ProbeA(SciChannel sci, ProgProtocol p, Func<byte[], byte[]> seedToKey, ProbeTiming? timing = null)
{
    // Hard time bounds. The voltage is only on between entry and the hello byte; if the operator does not key on, or
    // the PCM never signals bootstrap, we give up and drop the voltage. Overridable so tests run fast.
    private readonly ProbeTiming _t = timing ?? new ProbeTiming();
    private int KeyOnWaitMs => _t.KeyOnWaitMs;   // operator has this long to turn the key on
    private int HelloMs => _t.HelloMs;            // and then this long for the PCM to signal bootstrap
    private int StepMs => _t.StepMs;

    public ProbeResult Run(Func<bool> keyOn, Action<string> log)
    {
        var r = new ProbeResult();
        var overall = Stopwatch.StartNew();
        bool voltageOn = false;
        try
        {
            sci.Open();
            log($"Putting {p.BootstrapMillivolts / 1000.0:0.0} V on SCI-RX (pin {sci.ProgPin}) to enter bootstrap.");
            log("This probe uploads no program and sends no erase or write command. It cannot change the flash.");
            sci.SetProgrammingVoltage(p.BootstrapMillivolts);
            voltageOn = true;

            log("Turn the ignition ON (engine OFF) now.");
            if (!WaitKeyOn(keyOn))
            {
                r.Note = "Cancelled before the computer entered bootstrap.";
                return r;
            }

            log("Waiting for the computer to enter bootstrap...");
            r.BootstrapEntered = WaitForByte(p.BootstrapHello, HelloMs);
            log(r.BootstrapEntered
                ? "Bootstrap entry signalled."
                : "No bootstrap-entry byte seen. (Entry voltage/among the unconfirmed values — this is a result, not a fault.)");

            // Drop the entry voltage immediately and CONFIRM it is off before doing anything else.
            sci.SetProgrammingVoltage(J2534.VOLTAGE_OFF);
            voltageOn = false;
            r.VoltageOffConfirmedMv = sci.ReadProgVoltage();
            log($"Programming voltage commanded OFF; cable reads back {r.VoltageOffConfirmedMv / 1000.0:0.0} V.");

            if (!r.BootstrapEntered) return r;

            sci.ClearRx();
            sci.Reconnect(p.BootstrapBaud);

            // Handshake.
            byte[] pong = sci.Transact(new[] { p.BootstrapPing }, 1, StepMs);
            r.HandshakeTx = new[] { p.BootstrapPing };
            r.HandshakeRx = pong;
            r.HandshakeOk = pong.Length >= 1 && pong[0] == p.BootstrapPong;
            log($"Handshake: sent {SciChannel.Hex(r.HandshakeTx)}, got {Show(pong)} -> {(r.HandshakeOk ? "OK" : "no/!=expected 0x" + p.BootstrapPong.ToString("X2"))}");
            if (!r.HandshakeOk) return r;

            // Seed request.
            byte[] seed = sci.Transact(new[] { p.SeedRequest }, p.SeedLength, StepMs);
            r.SeedRx = seed;
            r.SeedOk = seed.Length >= p.SeedLength;
            log($"Seed: sent {p.SeedRequest:X2}, got {Show(seed)}");
            if (!r.SeedOk) return r;

            // Compute the key (ours) and submit it ONCE. No retry.
            byte[] use = seed;
            if (seed.Length > p.SeedLength) { use = new byte[p.SeedLength]; Array.Copy(seed, use, p.SeedLength); }
            byte[] key = seedToKey(use);
            r.KeyTx = key;
            byte[] ack = sci.Transact(Concat(new[] { p.KeySubmit }, key), 1, StepMs);
            r.KeyRx = ack;
            r.KeyAccepted = ack.Length >= 1 && ack[0] == p.KeyAccepted;
            log($"Key: computed {SciChannel.Hex(key)}, sent, got {Show(ack)} -> {(r.KeyAccepted ? "ACCEPTED" : "not accepted")}");
            return r;
        }
        finally
        {
            try { if (voltageOn) sci.SetProgrammingVoltage(J2534.VOLTAGE_OFF); } catch { /* leaving anyway */ }
            try { r.FinalVoltageMv = sci.ReadProgVoltage(); log($"Done in {overall.ElapsedMilliseconds} ms. Programming voltage reads {r.FinalVoltageMv / 1000.0:0.0} V (expected 0.0)."); }
            catch { /* best effort */ }
        }
    }

    private bool WaitKeyOn(Func<bool> keyOn)
    {
        var sw = Stopwatch.StartNew();
        // keyOn() returns true once the operator confirms the key is on, false to abort. Bounded so the voltage can't
        // stay on forever if the operator walks away.
        while (sw.ElapsedMilliseconds < KeyOnWaitMs)
        {
            if (keyOn()) return true;
            Thread.Sleep(100);
        }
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

/// <summary>Time bounds for Probe A. Production defaults; tests pass small values so they do not wait in real time.</summary>
public sealed class ProbeTiming
{
    public int KeyOnWaitMs { get; init; } = 20000;
    public int HelloMs { get; init; } = 6000;
    public int StepMs { get; init; } = 1000;
}

/// <summary>What Probe A learned, step by step, with the raw bytes so a failed step still teaches us something.</summary>
public sealed class ProbeResult
{
    public bool BootstrapEntered;
    public uint VoltageOffConfirmedMv = uint.MaxValue;   // read back right after the entry voltage is dropped
    public byte[] HandshakeTx = Array.Empty<byte>();
    public byte[] HandshakeRx = Array.Empty<byte>();
    public bool HandshakeOk;
    public byte[] SeedRx = Array.Empty<byte>();
    public bool SeedOk;
    public byte[] KeyTx = Array.Empty<byte>();
    public byte[] KeyRx = Array.Empty<byte>();
    public bool KeyAccepted;
    public uint FinalVoltageMv = uint.MaxValue;
    public string? Note;

    /// <summary>How far the probe got, in plain words, for the log and the report.</summary>
    public string Summary()
    {
        if (Note != null) return Note;
        if (!BootstrapEntered) return "Did not enter bootstrap (entry voltage/hello is unconfirmed).";
        if (!HandshakeOk) return "Entered bootstrap, but the loader handshake did not answer as expected.";
        if (!SeedOk) return "Handshake OK, but no security seed came back.";
        if (!KeyAccepted) return "Got a seed, but the computer did not accept our key (our unlock math or command byte is wrong for this part).";
        return "Bootstrap + handshake + seed/key all passed. The unlock chain works on this computer.";
    }
}
