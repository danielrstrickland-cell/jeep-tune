using JeepFlasher.Core;

namespace JeepFlasher.Tests;

/// <summary>
/// Tests for the safety-critical guarded write and recovery path (<see cref="WriteJob.RunGuarded"/>, <see cref="WriteGate"/>,
/// <see cref="WriteSession"/>). Everything runs against the existing <see cref="SimProgrammer"/>/<see cref="ProgCable"/>
/// test doubles. These rehearse findings §5: power loss at every destructive stage with a clean recovery each time, the
/// chip-ID gate, the superseded-tune blocklist, and proof the write stays LOCKED while the protocol is unconfirmed.
/// </summary>
public static class WriteRecoveryTests
{
    public static void Run(Action<bool, string> check)
    {
        byte[] good = MakeImage();
        int blocks = Pcm.FlashSize / new ProgProtocol().WriteBlock;

        string dir = Path.Combine(Path.GetTempPath(), "jeep-recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        int n = 0;
        try
        {
            // ---- cancel / no-cancel state ----
            {
                var sp = new SimProgrammer(new byte[Pcm.FlashSize], new ProgProtocol());
                var job = new WriteJob(sp, new ProgProtocol(), good, Path.Combine(dir, $"j{n++}"));
                check(job.CanCancel && !job.EraseStarted, "guarded: cancel allowed before the write starts");

                var cts = new System.Threading.CancellationTokenSource();
                cts.Cancel();
                bool cancelled = false;
                try { job.RunGuarded(Plan(FlashChip.Jtec_28F010_x2), () => true, (_, _) => { }, _ => { }, cts.Token); }
                catch (OperationCanceledException) { cancelled = true; }
                check(cancelled && !sp.Entered, "guarded: a cancel before the chip is touched stops cleanly, nothing entered");
                check(job.CanCancel, "guarded: still cancellable after a pre-erase cancel");
            }

            // ---- happy path: full guarded write completes ----
            {
                byte[] flash = new byte[Pcm.FlashSize];
                var proto = new ProgProtocol();
                var sp = new SimProgrammer(flash, proto);
                var job = new WriteJob(sp, proto, good, Path.Combine(dir, $"j{n++}"));
                job.RunGuarded(Plan(FlashChip.Jtec_28F010_x2), () => true, (_, _) => { }, _ => { }, default);
                check(flash.AsSpan().SequenceEqual(good), "guarded: the computer now holds the image");
                check(sp.Entered && sp.Erased, "guarded: entered and erased");
                check(job.EraseStarted && !job.CanCancel, "guarded: cancel is locked once the chip is modified");
                check(!File.Exists(job.JournalPath) && !File.Exists(job.SessionPath), "guarded: journal and session cleared after a verified write");
            }

            // ---- power loss at each destructive stage, then recover ----
            check(RecoverCase(dir, $"j{n++}", good, blocks, sp => sp.FailZeroAfterBlocks = 10), "recovery: power lost during the 0x00 pass recovers to a full image");
            check(RecoverCase(dir, $"j{n++}", good, blocks, sp => sp.FailErase = true), "recovery: power lost during the erase recovers to a full image");
            check(RecoverCase(dir, $"j{n++}", good, blocks, sp => sp.FailWriteAfterBlocks = 300), "recovery: power lost during a block write recovers to a full image");
            check(RecoverCase(dir, $"j{n++}", good, blocks, sp => sp.FailVerify = true), "recovery: power lost during the verify recovers to a full image");

            // The interruption really does leave a usable recovery session, and cancel is locked by then.
            {
                byte[] flash = new byte[Pcm.FlashSize];
                var proto = new ProgProtocol();
                var sp = new SimProgrammer(flash, proto) { FailWriteAfterBlocks = 300 };
                var job = new WriteJob(sp, proto, good, Path.Combine(dir, $"j{n++}"));
                bool threw = false;
                try { job.RunGuarded(Plan(FlashChip.Jtec_28F010_x2), () => true, (_, _) => { }, _ => { }, default); }
                catch (ProgrammerException) { threw = true; }
                check(threw && job.EraseStarted && !job.CanCancel, "recovery: an interrupted write locks cancel and reports the error");
                check(job.CanRetry && job.LastError != null, "recovery: a retry is offered with the loader session kept alive");
                WriteSession? s = WriteSession.Load(job.SessionPath);
                check(s != null && s.ImageSha256 == Compat8(good) && s.ConnectedPart == "56041519", "recovery: the saved session records the image SHA, part and chip");
                check(!File.Exists(job.JournalPath), "recovery: the journal is cleared so a plain resume can't no-op a half-done burn");
            }

            // ---- a recovery session for a DIFFERENT image is refused ----
            {
                byte[] flash = new byte[Pcm.FlashSize];
                var proto = new ProgProtocol();
                var sp = new SimProgrammer(flash, proto);
                var otherImage = MakeImage(); otherImage[0x100] ^= 0xFF;   // different bytes -> different SHA
                var staleSession = new WriteSession { ImageSha256 = Compat8(otherImage), ConnectedPart = "56041519", Chip = FlashChip.Jtec_28F010_x2 };
                var plan = Plan(FlashChip.Jtec_28F010_x2) with { ConnectedPart = "", Recovery = staleSession };
                var job = new WriteJob(sp, proto, good, Path.Combine(dir, $"j{n++}"));
                bool refused = false;
                try { job.RunGuarded(plan, () => true, (_, _) => { }, _ => { }, default); }
                catch (ProgrammerException e) { refused = e.Message.Contains("different image"); }
                check(refused && !sp.Entered, "recovery: a session for a different image is refused before the chip is touched");
            }

            // ---- journal fix: a journal from a DIFFERENT image forces a full erase, not a no-op (plain Run) ----
            {
                byte[] flash = new byte[Pcm.FlashSize];   // all zero: if the write no-ops, verify will fail
                var proto = new ProgProtocol();
                var sp = new SimProgrammer(flash, proto);
                string journal = Path.Combine(dir, $"j{n++}");
                File.WriteAllText(journal, $"Written {Pcm.FlashSize} {Compat8(MakeImage2())}");   // a stale, different-image journal
                var job = new WriteJob(sp, proto, good, journal);
                check(job.Resumable() == Pcm.FlashSize, "journal fix: stale journal claims the write was finished");
                job.Run(() => true, (_, _) => { }, _ => { }, default);
                check(flash.AsSpan().SequenceEqual(good), "journal fix: a different-image journal forced a full erase + rewrite, not a no-op");
                check(!File.Exists(journal), "journal fix: journal cleared after the clean write");
            }

            // ---- journal fix: a failed read-back does NOT leave the journal at Written ----
            {
                byte[] flash = new byte[Pcm.FlashSize];
                var proto = new ProgProtocol();
                var sp = new SimProgrammer(flash, proto) { CorruptAt = 0x2345 };
                string journal = Path.Combine(dir, $"j{n++}");
                var job = new WriteJob(sp, proto, good, journal);
                bool threw = false;
                try { job.Run(() => true, (_, _) => { }, _ => { }, default); }
                catch (ProgrammerException e) { threw = e.Message.Contains("Read-back DIFFERS"); }
                check(threw, "journal fix: a bad read-back throws");
                check(!File.Exists(journal), "journal fix: the journal is cleared after a failed read-back so a re-run isn't a no-op");
            }

            // ---- chip-ID gate blocks before any erase ----
            {
                var proto = new ProgProtocol();
                foreach (var (chip, needle, what) in new[]
                {
                    (FlashChip.Unknown, "not identified", "Unknown chip"),
                    (FlashChip.JtecPlus_256k, "JTEC+", "unsupported JTEC+ chip"),
                })
                {
                    var sp = new SimProgrammer(new byte[Pcm.FlashSize], proto);
                    var job = new WriteJob(sp, proto, good, Path.Combine(dir, $"j{n++}"));
                    bool blocked = false;
                    try { job.RunGuarded(Plan(chip), () => true, (_, _) => { }, _ => { }, default); }
                    catch (ProgrammerException e) { blocked = e.Message.Contains(needle); }
                    check(blocked, $"chip-ID gate: {what} is refused");
                    check(!sp.Entered && !job.EraseStarted, $"chip-ID gate: {what} refused before entering the loader");
                }
            }

            // ---- superseded-tune blocklist ----
            {
                check(WriteGate.IsSupersededTune("49424e0cef32c516107e1e9ac3e0763153e7bd67d749fca0e09e3e71bd2a97fd"), "blocklist: v1 base full SHA blocked");
                check(WriteGate.IsSupersededTune("E8FF4DE98E1161319FB1C212875F0A66D1B394ED72693B616766C270F3C7DAD4"), "blocklist: v1 pops blocked (case-insensitive)");
                check(WriteGate.IsSupersededTune("517b14f29b716deda5da36f97aa3f022d79cf8694127dba23b6aa0ded33cf7de"), "blocklist: v2 base full SHA blocked");
                check(WriteGate.IsSupersededTune("d5f440879725e8caa1a5582cb691489e86142e0e95ccb7dc7826ecbd54a4e514"), "blocklist: v2 pops full SHA blocked");
                check(WriteGate.IsSupersededTune("8f928bef0000000000000000000000000000000000000000000000000000beef"), "blocklist: v3 base prefix blocked (v4 pending)");
                check(WriteGate.IsSupersededTune("1718efcd0000000000000000000000000000000000000000000000000000beef"), "blocklist: v3 pops prefix blocked (v4 pending)");
                foreach (string pre in new[] { "54516cc2", "725edbd6", "34399b44", "e94f4b12", "7ecd4575", "2e224872" })
                    check(WriteGate.IsSupersededTune(pre + new string('0', 56)), $"blocklist: {pre} prefix blocked");
                check(!WriteGate.IsSupersededTune(ImageCheck.StockSha256), "blocklist: the stock image is NOT blocked");
                check(!WriteGate.IsSupersededTune(Compat8(good)), "blocklist: a current image is NOT blocked");

                // If the real do-not-use files are present, a full gate run blocks one of them.
                const string donot = "/mnt/project-files/ram-tune/do-not-use/OLD-ram_59base.bin";
                if (File.Exists(donot) && new FileInfo(donot).Length == Pcm.FlashSize)
                {
                    byte[] bad = File.ReadAllBytes(donot);
                    var r = new WriteReadiness
                    {
                        Image = bad, ConnectedPart = "56041519", BackupVerified = true, BackupPart = "56041519",
                        BatteryVolts = 12.6, OperatorConfirmed = true, RealCable = false, Protocol = new ProgProtocol(),
                    };
                    check(WriteGate.Blockers(r).Any(b => b.Contains("superseded")), "blocklist: the gate blocks a real do-not-use tune file");
                }
            }

            // ---- recovery authorization from a session when the module can't be read ----
            {
                var r = new WriteReadiness
                {
                    Image = good, ConnectedPart = "", BackupVerified = false, BackupPart = "",   // half-written module: no live read, no backup
                    BatteryVolts = 12.6, OperatorConfirmed = true, RealCable = false, Protocol = new ProgProtocol(),
                    Recovery = new WriteSession { ImageSha256 = Compat8(good), ConnectedPart = "56041519", Chip = FlashChip.Jtec_28F010_x2 },
                };
                check(WriteGate.CanWrite(r), "gate: recovery authorizes the rewrite from the saved session (no live part read needed)");

                var rMismatch = r with { Recovery = new WriteSession { ImageSha256 = Compat8(MakeImage2()), ConnectedPart = "56041519", Chip = FlashChip.Jtec_28F010_x2 } };
                check(!WriteGate.CanWrite(rMismatch), "gate: recovery is refused when the session's image SHA doesn't match");
            }

            // ---- battery: hard floor blocks, recommended level warns ----
            {
                var ok = new WriteReadiness
                {
                    Image = good, ConnectedPart = "56041519", BackupVerified = true, BackupPart = "56041519",
                    BatteryVolts = 12.6, OperatorConfirmed = true, RealCable = false, Protocol = new ProgProtocol(),
                };
                check(WriteGate.CanWrite(ok), "battery: a 12.6 V bench run is allowed");
                check(WriteGate.Warnings(ok).Any(w => w.Contains("14")), "battery: below ~14 V raises a (non-blocking) charger warning");
                check(WriteGate.Warnings(ok).Any(w => w.Contains("under load", StringComparison.OrdinalIgnoreCase)), "battery: pin-6 under-load check is flagged as a hook");
                check(!WriteGate.CanWrite(ok with { BatteryVolts = 11.0 }), "battery: below the 11.5 V floor blocks");
                check(!WriteGate.Warnings(ok with { BatteryVolts = 14.2, Pin6CheckedUnderLoad = true }).Any(), "battery: a charged pack checked under load has no warnings");
            }

            // ---- the LOCK stays closed: a real guarded write is blocked while the protocol is unconfirmed ----
            {
                var pc = new ProgProtocol { Kernel = new byte[16] };   // confirmation flags all false
                var cable = new ProgCable(new byte[Pcm.FlashSize], pc);
                var sci = new SciChannel(cable);
                sci.Open();
                var prog = new SciProgrammer(sci, pc);
                var job = new WriteJob(prog, pc, good, Path.Combine(dir, $"j{n++}"));
                bool locked = false;
                try { job.RunGuarded(Plan(FlashChip.Jtec_28F010_x2), () => true, (_, _) => { }, _ => { }, default); }
                catch (ProgrammerException e) { locked = e.Message.Contains("not yet confirmed"); }
                check(locked, "LOCK: a real guarded write is refused while any protocol value is unconfirmed");
                check(cable.Events.Count == 0 && !job.EraseStarted, "LOCK: nothing reached the cable and the chip was never touched");
                check(!pc.AllConfirmed, "LOCK: AllConfirmed is still false");

                var ready = new WriteReadiness
                {
                    Image = good, ConnectedPart = "56041519", BackupVerified = true, BackupPart = "56041519",
                    BatteryVolts = 12.6, OperatorConfirmed = true, RealCable = true, Protocol = new ProgProtocol(),
                };
                check(!WriteGate.CanWrite(ready), "LOCK: the gate blocks a real write while unconfirmed");
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    // Run a guarded write that fails at some stage, confirm the session survived, then recover on a fresh programmer
    // (same physical flash) and confirm a full, correct image. Returns true iff every expectation held.
    private static bool RecoverCase(string dir, string name, byte[] good, int blocks, Action<SimProgrammer> arm)
    {
        byte[] flash = new byte[Pcm.FlashSize];
        var proto = new ProgProtocol();
        string journal = Path.Combine(dir, name);

        var sp = new SimProgrammer(flash, proto);
        arm(sp);
        var job = new WriteJob(sp, proto, good, journal);
        bool interrupted = false;
        try { job.RunGuarded(Plan(FlashChip.Jtec_28F010_x2), () => true, (_, _) => { }, _ => { }, default); }
        catch (ProgrammerException) { interrupted = true; }
        if (!interrupted) return false;
        if (!job.EraseStarted || job.CanCancel) return false;          // chip was being modified -> cancel locked
        if (!File.Exists(job.SessionPath)) return false;               // recovery session saved before erase

        WriteSession? session = WriteSession.Load(job.SessionPath);
        if (session == null || session.ImageSha256 != Compat8(good)) return false;

        // Recover: a fresh programmer (half-written chip still in place), authorized by the saved session, no live read.
        var sp2 = new SimProgrammer(flash, proto);
        var job2 = new WriteJob(sp2, proto, good, journal);
        var plan = Plan(FlashChip.Jtec_28F010_x2) with { ConnectedPart = "", Recovery = session };
        job2.RunGuarded(plan, () => true, (_, _) => { }, _ => { }, default);

        if (!flash.AsSpan().SequenceEqual(good)) return false;         // recovery produced the full, correct image
        if (File.Exists(job2.SessionPath) || File.Exists(job2.JournalPath)) return false;   // cleaned up after success
        return true;
    }

    private static GuardedWrite Plan(FlashChip chip) => new() { Chip = chip, ConnectedPart = "56041519" };

    private static string Compat8(byte[] img) => ImageCheck.Of(img).Sha256;

    private static byte[] MakeImage() => MakeImage(2024);
    private static byte[] MakeImage2() => MakeImage(7777);

    private static byte[] MakeImage(int seed)
    {
        var rom = new byte[Pcm.FlashSize];
        var rnd = new Random(seed);
        rnd.NextBytes(rom.AsSpan(0, 0x30000));
        Array.Fill(rom, (byte)0xFF, 0x30000, 0x10000);
        new byte[] { 0x56, 0x04, 0x15, 0x19 }.CopyTo(rom, Pcm.PartNumberAddr);
        int s = 0;
        for (int i = 0; i < ImageCheck.ChecksumEnd; i++) s = (s + rom[i]) & 0xFF;
        rom[0x2B3FF] = (byte)(rom[0x2B3FF] + 0x19 - s);
        return rom;
    }
}
