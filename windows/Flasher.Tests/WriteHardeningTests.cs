using JeepFlasher.Core;

namespace JeepFlasher.Tests;

/// <summary>
/// Tests for the write-step hardening (code-review fixes that do NOT depend on a captured hardware number):
///   1. ImageCheck checksum/layout PROFILES (ZJ_59 vs Ram), selected from the image's own part number.
///   2. the live electronic-ID gate in <see cref="WriteJob.RunGuarded"/> (matching ID proceeds, wrong ID aborts).
///   3. 28F010 margin-mode verify (erase-verify / program-verify) in the blank-check and program/erase verify paths.
///   4. mid-burn programming-voltage monitoring that aborts (fail-safe, retryable) on a sag.
/// The write stays fully LOCKED throughout: every guarded run here is against the sim doubles, and the real-cable lock
/// is re-checked at the end. No <c>Confirmed</c> flag is ever set.
/// </summary>
public static class WriteHardeningTests
{
    private const string RamBasePath = "/mnt/project-files/ram-tune/ram_59base_v7.bin";

    public static void Run(Action<bool, string> check)
    {
        // =====================================================================================================
        //  FIX 1 — checksum/layout profiles
        // =====================================================================================================
        {
            byte[] zj = MakeZjImage();
            ImageCheck cz = ImageCheck.Of(zj);
            check(cz.Profile == ChecksumProfile.Zj59, "profile: a 5.9 image selects the ZJ_59 profile");
            check(cz.ChecksumRuleKnown && cz.ChecksumOk, "profile: the 5.9 stock image still validates");
            check(ImageCheck.ValidatesUnder(zj, ChecksumProfile.Zj59), "profile: 5.9 image passes the ZJ_59 rule");
            check(!ImageCheck.ValidatesUnder(zj, ChecksumProfile.Ram), "profile: a 5.9 image does NOT pass the Ram rule");

            // A correct Ram image: the real base file if readable, otherwise a synthesized one that meets the Ram rule.
            byte[] ram = LoadOrSynthRam(out bool realRam);
            ImageCheck cr = ImageCheck.Of(ram);
            check(cr.Profile == ChecksumProfile.Ram, $"profile: a Ram image selects the Ram profile ({(realRam ? "real file" : "synthesized")})");
            check(cr.PartNumber == "56040273AG", "profile: Ram part number read from 0x1014 (" + cr.PartNumber + ")");
            check(cr.ChecksumRuleKnown && cr.ChecksumOk, "profile: a correct Ram image validates under the Ram profile");
            check(ImageCheck.ValidatesUnder(ram, ChecksumProfile.Ram), "profile: Ram image passes the Ram rule");

            // A Ram image judged by the 5.9 rule FAILS.
            check(!ImageCheck.ValidatesUnder(ram, ChecksumProfile.Zj59), "profile: a Ram image judged by the 5.9 rule FAILS");

            // A corrupted checksum FAILS (flip a byte inside the summed range, away from part/target/balancer).
            byte[] badRam = (byte[])ram.Clone();
            badRam[0x2000] ^= 0xFF;
            check(!ImageCheck.Of(badRam).ChecksumOk, "profile: a corrupted Ram checksum FAILS");
            byte[] badZj = (byte[])zj.Clone();
            badZj[0x5000] ^= 0xFF;
            check(!ImageCheck.Of(badZj).ChecksumOk, "profile: a corrupted 5.9 checksum FAILS");

            // An unrecognized part number fails closed (no profile, never cleared to write).
            byte[] unknown = (byte[])zj.Clone();
            unknown.AsSpan(0x273F, 4).Clear();               // wipe the ZJ part
            new byte[] { 0x56, 0x04, 0x99, 0x99 }.CopyTo(unknown, Pcm.PartNumberAddr);   // a part we don't know
            ImageCheck cu = ImageCheck.Of(unknown);
            check(cu.Profile == null && !cu.ChecksumRuleKnown && !cu.ChecksumOk, "profile: an unrecognized part fails closed");

            // WriteGate uses the RIGHT profile for a Ram image: a correct Ram image clears the checksum gate.
            var ramReady = new WriteReadiness
            {
                Image = ram, ConnectedPart = "56040273AG", BackupVerified = true, BackupPart = "56040273AG",
                BatteryVolts = 12.6, OperatorConfirmed = true, RealCable = false, Protocol = new ProgProtocol(),
            };
            check(!WriteGate.Blockers(ramReady).Any(b => b.Contains("checksum", StringComparison.OrdinalIgnoreCase)),
                "profile: WriteGate clears a correct Ram image under the Ram profile (no checksum blocker)");
            check(WriteGate.CanWrite(ramReady), "profile: WriteGate allows a complete Ram sim request");
            // The same image presented as if it were a ZJ computer is rejected (part mismatch), proving the gate is
            // part-number driven, not hardcoded to one family.
            check(!WriteGate.CanWrite(ramReady with { ConnectedPart = "56041519", BackupPart = "56041519" }),
                "profile: a Ram image against a ZJ computer is refused");
        }

        // =====================================================================================================
        //  FIX 2 — live electronic-ID gate
        // =====================================================================================================
        byte[] good = MakeZjImage();
        string dir = Path.Combine(Path.GetTempPath(), "jeep-harden-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        int n = 0;
        try
        {
            // Matching ID proceeds.
            {
                byte[] flash = new byte[Pcm.FlashSize];
                var proto = new ProgProtocol();
                var sp = new SimProgrammer(flash, proto);   // ElectronicId defaults to the expected 28F010 ID
                var job = new WriteJob(sp, proto, good, Path.Combine(dir, $"h{n++}"));
                job.RunGuarded(Plan(FlashChip.Jtec_28F010_x2), () => true, (_, _) => { }, _ => { }, default);
                check(sp.IdReads >= 1, "chip-ID: the live electronic ID was actually read");
                check(flash.AsSpan().SequenceEqual(good), "chip-ID: a matching ID lets the write complete");
            }

            // Wrong ID aborts before erase.
            {
                byte[] flash = new byte[Pcm.FlashSize];
                var proto = new ProgProtocol();
                var sp = new SimProgrammer(flash, proto) { ElectronicId = new byte[] { 0x00, 0x00 } };
                var job = new WriteJob(sp, proto, good, Path.Combine(dir, $"h{n++}"));
                bool aborted = false;
                try { job.RunGuarded(Plan(FlashChip.Jtec_28F010_x2), () => true, (_, _) => { }, _ => { }, default); }
                catch (ProgrammerException e) { aborted = e.Message.Contains("electronic ID"); }
                check(aborted, "chip-ID: a wrong electronic ID aborts the write");
                check(sp.Entered && !sp.Erased && !job.EraseStarted, "chip-ID: a wrong ID aborts BEFORE any erase");
            }

            // =================================================================================================
            //  FIX 3 — 28F010 margin-mode verify
            // =================================================================================================
            {
                byte[] flash = new byte[Pcm.FlashSize];
                var proto = new ProgProtocol();
                var sp = new SimProgrammer(flash, proto);
                var job = new WriteJob(sp, proto, good, Path.Combine(dir, $"h{n++}"));
                job.RunGuarded(Plan(FlashChip.Jtec_28F010_x2), () => true, (_, _) => { }, _ => { }, default);
                check(sp.MarginCommands.Contains(proto.EraseVerifyCommand), "margin: the erase-verify / blank-check path issues the erase-verify (0xA0) command");
                check(sp.MarginCommands.Contains(proto.ProgramVerifyCommand), "margin: the program/zero verify path issues the program-verify (0xC0) command");
            }

            // =================================================================================================
            //  FIX 4 — mid-burn programming-voltage monitoring
            // =================================================================================================
            {
                byte[] flash = new byte[Pcm.FlashSize];
                var proto = new ProgProtocol();
                var sp = new SimProgrammer(flash, proto) { SagDuringErase = true };   // Vpp sags once the erase starts
                var job = new WriteJob(sp, proto, good, Path.Combine(dir, $"h{n++}"));
                bool sagged = false;
                try { job.RunGuarded(Plan(FlashChip.Jtec_28F010_x2), () => true, (_, _) => { }, _ => { }, default); }
                catch (ProgrammerException e) { sagged = e.Message.Contains("voltage sagged", StringComparison.OrdinalIgnoreCase); }
                check(sagged, "voltage: a mid-erase Vpp sag aborts the burn");
                check(job.EraseStarted && !job.CanCancel, "voltage: the abort still locks cancel (the chip was being modified)");
                check(job.CanRetry && File.Exists(job.SessionPath), "voltage: the abort is flagged retryable with the recovery session kept");
                check(!flash.AsSpan().SequenceEqual(good), "voltage: the chip is NOT silently left holding the image (write never finished)");
                check(FlashAlgorithm.FlashVppFloorMv >= 11500 && FlashAlgorithm.FlashVppFloorMv <= 12000, "voltage: the Vpp floor is a named ~11.5-12 V constant");
            }

            // A program-pass sag also aborts (belt-and-braces: both passes are monitored).
            {
                byte[] flash = new byte[Pcm.FlashSize];
                var proto = new ProgProtocol();
                var sp = new SimProgrammer(flash, proto) { SagDuringProgram = true };
                var job = new WriteJob(sp, proto, good, Path.Combine(dir, $"h{n++}"));
                bool sagged = false;
                try { job.RunGuarded(Plan(FlashChip.Jtec_28F010_x2), () => true, (_, _) => { }, _ => { }, default); }
                catch (ProgrammerException e) { sagged = e.Message.Contains("voltage sagged", StringComparison.OrdinalIgnoreCase); }
                check(sagged && job.CanRetry, "voltage: a mid-program Vpp sag also aborts, retryable");
            }

            // =================================================================================================
            //  LOCK re-check: the chip-ID gate is never reached on a real cable while the protocol is unconfirmed.
            // =================================================================================================
            {
                var pc = new ProgProtocol { Kernel = new byte[16] };   // all confirmation flags false
                var cable = new ProgCable(new byte[Pcm.FlashSize], pc);
                var sci = new SciChannel(cable);
                sci.Open();
                var prog = new SciProgrammer(sci, pc);
                var job = new WriteJob(prog, pc, good, Path.Combine(dir, $"h{n++}"));
                bool locked = false;
                try { job.RunGuarded(Plan(FlashChip.Jtec_28F010_x2), () => true, (_, _) => { }, _ => { }, default); }
                catch (ProgrammerException e) { locked = e.Message.Contains("not yet confirmed"); }
                check(locked, "LOCK: a real guarded write is refused before any electronic-ID read while unconfirmed");
                check(cable.Events.Count == 0 && !job.EraseStarted, "LOCK: nothing reached the cable and the chip was never touched");
                check(!pc.AllConfirmed, "LOCK: AllConfirmed is still false");
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    private static GuardedWrite Plan(FlashChip chip) => new() { Chip = chip, ConnectedPart = "56041519" };

    /// <summary>A valid ZJ 5.9 image: part 56041519 at 0x273F, bank 3 blank, ZJ checksum balanced on 0x2B3FF.</summary>
    private static byte[] MakeZjImage()
    {
        var rom = new byte[Pcm.FlashSize];
        var rnd = new Random(4242);
        rnd.NextBytes(rom.AsSpan(0, 0x30000));
        Array.Fill(rom, (byte)0xFF, 0x30000, 0x10000);
        new byte[] { 0x56, 0x04, 0x15, 0x19 }.CopyTo(rom, Pcm.PartNumberAddr);   // -> "56041519", target byte 0x2742 = 0x19
        int s = 0;
        for (int i = 0; i < ChecksumProfile.Zj59.ChecksumEnd; i++) s = (s + rom[i]) & 0xFF;
        rom[ChecksumProfile.Zj59.BalancerAddr] = (byte)(rom[ChecksumProfile.Zj59.BalancerAddr] + 0x19 - s);
        return rom;
    }

    /// <summary>The real Ram base file if it is readable and the right size, else a synthesized image that satisfies
    /// the Ram profile rule (part "56040273AG" at 0x1014, sum[0,0x38400) == byte@0x1003, balanced on 0x383FF).</summary>
    private static byte[] LoadOrSynthRam(out bool real)
    {
        try
        {
            if (File.Exists(RamBasePath) && new FileInfo(RamBasePath).Length == Pcm.FlashSize)
            {
                byte[] file = File.ReadAllBytes(RamBasePath);
                if (ImageCheck.Of(file).Profile == ChecksumProfile.Ram) { real = true; return file; }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        real = false;
        var rom = new byte[Pcm.FlashSize];
        new Random(2073).NextBytes(rom);
        rom.AsSpan(0x273F, 4).Clear();                                   // ZJ part location is zero in a Ram image
        foreach ((byte b, int i) in Sel("56040273AG")) rom[0x1014 + i] = b;
        rom[0x1014 + 10] = 0x00;
        ChecksumProfile prof = ChecksumProfile.Ram;
        int target = rom[prof.ChecksumTargetAddr];
        int s = 0;
        for (int i = prof.ChecksumStart; i < prof.ChecksumEnd; i++) s = (s + rom[i]) & 0xFF;
        rom[prof.BalancerAddr] = (byte)(rom[prof.BalancerAddr] + target - s);
        return rom;
    }

    private static IEnumerable<(byte, int)> Sel(string ascii)
    {
        for (int i = 0; i < ascii.Length; i++) yield return ((byte)ascii[i], i);
    }
}
