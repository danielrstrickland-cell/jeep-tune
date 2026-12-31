using JeepFlasher.Core;

namespace JeepFlasher.Tests;

/// <summary>
/// Tests for OUR OWN two-lane 28F010 write/erase worker kernel (<see cref="JtecWriteKernel"/>). The kernel BYTES are
/// proven to decode to the intended CPU16 instructions by the disassembler round-trip (build_kernel.py / rt_kernel.py)
/// and pinned by SHA-256 here; the ALGORITHM is proven by running a line-for-line transliteration (<see cref="KernelSim"/>)
/// against a two-lane 28F010 model (<see cref="Flash28F010"/>). Everything here is SIMULATION ONLY and the real-cable
/// write stays fully LOCKED — the last block re-checks that a real guarded write is refused while AllConfirmed is false.
/// No <c>Confirmed</c> flag is ever set.
/// </summary>
public static class TwoLaneKernelTests
{
    public static void Run(Action<bool, string> check)
    {
        // =====================================================================================================
        //  KERNEL BYTES: pinned SHA + structural self-checks (the encoding round-trip is build_kernel.py/rt_kernel.py)
        // =====================================================================================================
        check(JtecWriteKernel.IntegrityOk(), "kernel: SHA-256 of the bytes matches the pinned value");
        check(JtecWriteKernel.Code.Length == 1122, $"kernel: {JtecWriteKernel.Code.Length} bytes as built");
        check(JtecWriteKernel.WatchdogServiceSites() >= 5, $"kernel: COP (0x55/0xAA -> SWSR) serviced in {JtecWriteKernel.WatchdogServiceSites()} places");
        check(JtecWriteKernel.Has28F010Commands(), "kernel: contains the 28F010 commands 0x20/0xA0/0x40/0xC0/0x90/0xFF");
        check(JtecWriteKernel.AppliesLaneOffset(), "kernel: applies a byte-lane offset (abx) to select the even/odd chip");
        check(JtecWriteKernel.Code.Length + JtecWriteKernel.BufferSize + JtecWriteKernel.ScratchSize <= JtecWriteKernel.RamWindowBytes,
            "kernel: code + 256-byte buffer + 64-byte scratch fit the stated RAM window");
        check(ReferenceEquals(new ProgProtocol().Kernel, JtecWriteKernel.Code), "kernel: wired as ProgProtocol.Kernel");
        check(!new ProgProtocol().AllConfirmed, "kernel: wiring it leaves AllConfirmed FALSE (write still locked)");

        // =====================================================================================================
        //  UPLOAD INTEGRITY GUARD (R1) — a tampered kernel (bad SHA) is refused on the upload path, before any cable
        //  traffic. The guard is only reachable past the lock, so this uses a locally-confirmed protocol (the global
        //  lock is re-proven at the end). We flip one kernel byte, confirm the refusal, then restore it.
        // =====================================================================================================
        {
            ProgProtocol Confirmed()
            {
                var p = new ProgProtocol();
                p.BootstrapConfirmed = p.SeedKeyConfirmed = p.KernelConfirmed = p.WorkersConfirmed = true;
                return p;
            }
            check(JtecWriteKernel.IntegrityOk(), "upload-guard: kernel integrity holds before tampering");
            byte saved = JtecWriteKernel.Code[0];
            JtecWriteKernel.Code[0] ^= 0xFF;   // tamper the audited bytes
            try
            {
                check(!JtecWriteKernel.IntegrityOk(), "upload-guard: tampering breaks the pinned SHA");
                var pc = Confirmed();
                var cable = new ProgCable(new byte[Pcm.FlashSize], pc);
                var sci = new SciChannel(cable); sci.Open();
                var prog = new SciProgrammer(sci, pc);
                bool refused = false;
                try { prog.Enter(() => true, (_, _) => { }); }
                catch (ProgrammerException e) { refused = e.Message.Contains("audited SHA"); }
                check(refused, "upload-guard: Enter refuses to upload a tampered kernel (SHA mismatch)");
                check(cable.Events.Count == 0, "upload-guard: nothing reached the cable (refused before any voltage)");
            }
            finally { JtecWriteKernel.Code[0] = saved; }
            check(JtecWriteKernel.IntegrityOk(), "upload-guard: kernel integrity restored after the test");
        }

        // =====================================================================================================
        //  ELECTRONIC ID — read per lane
        // =====================================================================================================
        {
            var bus = new Flash28F010(evenMfr: 0x89, evenDev: 0xB4, oddMfr: 0x89, oddDev: 0xB5);
            byte[] id = new KernelSim(bus).ElectronicId();
            check(id.Length == 4 && id[0] == 0x89 && id[1] == 0xB4 && id[2] == 0x89 && id[3] == 0xB5,
                $"electronic-ID: read both lanes [{Hex(id)}] (even then odd)");
        }

        // =====================================================================================================
        //  ERASE — clears BOTH lanes, with per-lane pulse accounting
        // =====================================================================================================
        {
            var bus = new Flash28F010(size: 0x400, evenDebt: 2, oddDebt: 3);   // start all 0x00 (post 00-pass)
            KResult r = new KernelSim(bus).Erase();
            check(r == KResult.Ok, "erase: completes OK");
            check(AllAre(bus.EvenArray, 0xFF), "erase: EVEN lane fully erased to 0xFF");
            check(AllAre(bus.OddArray, 0xFF), "erase: ODD lane fully erased to 0xFF");
            check(bus.EvenErasePulses == 2 && bus.OddErasePulses == 3, $"erase: each lane pulsed per its own debt (even {bus.EvenErasePulses}, odd {bus.OddErasePulses})");
        }

        // =====================================================================================================
        //  PROGRAM — writes both lanes correctly, and each lane uses ONLY its own strobe
        // =====================================================================================================
        {
            var bus = new Flash28F010(size: 0x400);
            var k = new KernelSim(bus);
            k.Erase();                                   // both lanes 0xFF
            // bytes 0..7: even addresses 0,2,4,6 -> even chip; odd addresses 1,3,5,7 -> odd chip
            byte[] data = { 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88 };
            check(k.Program(0, data) == KResult.Ok, "program: completes OK");
            check(bus.Peek(0) == 0x11 && bus.Peek(2) == 0x33 && bus.Peek(4) == 0x55 && bus.Peek(6) == 0x77, "program: EVEN-lane bytes land on the even chip");
            check(bus.Peek(1) == 0x22 && bus.Peek(3) == 0x44 && bus.Peek(5) == 0x66 && bus.Peek(7) == 0x88, "program: ODD-lane bytes land on the odd chip");
        }
        {
            // Two-lane SEPARATION: programming only EVEN addresses must leave the ODD chip untouched, and vice versa.
            var bus = new Flash28F010(size: 0x40);
            var k = new KernelSim(bus);
            k.Erase();
            k.Program(0, new byte[] { 0xA0 });           // even address 0 only
            check(bus.Peek(0) == 0xA0, "separation: even write reached the even chip");
            check(AllAre(bus.OddArray, 0xFF), "separation: the odd chip was NOT touched by an even-lane program");

            var bus2 = new Flash28F010(size: 0x40);
            var k2 = new KernelSim(bus2);
            k2.Erase();
            k2.Program(1, new byte[] { 0x0B });          // odd address 1 only
            check(bus2.Peek(1) == 0x0B, "separation: odd write reached the odd chip");
            check(AllAre(bus2.EvenArray, 0xFF), "separation: the even chip was NOT touched by an odd-lane program");
        }

        // =====================================================================================================
        //  doLoad LENGTH BOUND CHECK (R2) — out-of-range length is rejected without corrupting scratch
        // =====================================================================================================
        {
            var k = new KernelSim(new Flash28F010());
            check(k.Load(0) == KResult.BadLen, "doLoad: LEN==0 is rejected (would otherwise loop 65536 bytes)");
            check(k.LoadRam[k.ScratchGuard] == 0x00, "doLoad: a rejected LEN==0 wrote nothing (scratch intact)");
            check(k.Load(300) == KResult.BadLen, "doLoad: LEN>256 is rejected (would otherwise overflow the buffer)");
            check(k.LoadRam[k.ScratchGuard] == 0x00, "doLoad: a rejected LEN>256 wrote nothing (scratch intact)");
            check(k.Load(256) == KResult.Ok && k.LoadRam[k.ScratchGuard] == 0x00, "doLoad: LEN==256 (the max) is accepted and does NOT spill into scratch");
            check(k.Load(1) == KResult.Ok, "doLoad: LEN==1 (the min) is accepted");
            // Prove the bound check is load-bearing: without it, LEN>256 corrupts scratch.
            var unchecked2 = new KernelSim(new Flash28F010()) { BoundCheckLoad = false };
            unchecked2.Load(300);
            check(unchecked2.LoadRam[unchecked2.ScratchGuard] == 0xAB, "doLoad: WITHOUT the check, LEN>256 overflows into scratch (proves the guard matters)");
        }

        // =====================================================================================================
        //  PROGRAM of a NON-ERASED cell is caught (program only clears bits)
        // =====================================================================================================
        {
            var bus = new Flash28F010(size: 0x40);
            var k = new KernelSim(bus);
            k.Erase();
            bus.Poke(0, 0x00);                           // even cell left un-erased (all bits 0)
            KResult r = k.Program(0, new byte[] { 0xAA });   // needs 1-bits that cannot be set -> verify never matches
            check(r == KResult.ProgramFail, "program-needs-erase: programming a non-erased cell is caught (ProgramFail)");
        }

        // =====================================================================================================
        //  OVER-ERASE cap — aborts rather than looping, and does NOT go on to the other lane
        // =====================================================================================================
        {
            var bus = new Flash28F010(size: 0x40, evenDebt: FlashAlgorithm.EraseVerifyPulseCap + 5);
            KResult r = new KernelSim(bus).Erase();
            check(r == KResult.EraseFail, "over-erase: a lane that won't erase aborts with EraseFail");
            check(bus.EvenErasePulses == FlashAlgorithm.EraseVerifyPulseCap, $"over-erase: stopped exactly at the {FlashAlgorithm.EraseVerifyPulseCap}-pulse cap (did {bus.EvenErasePulses}, did not loop past it)");
            check(bus.OddErasePulses == 0, "over-erase: the odd lane was never pulsed — a failed lane aborts, it does not half-erase the pair");
        }

        // =====================================================================================================
        //  WATCHDOG — serviced during the long erase (reset flag never trips); unserviced, it DOES trip
        // =====================================================================================================
        {
            var bus = new Flash28F010(size: 0x400);
            new KernelSim(bus).Erase();
            check(!bus.ResetTripped, "watchdog: a serviced erase never trips the COP reset");
            check(bus.BusWrites + bus.BusReads > bus.CopLimit, "watchdog: the erase really was longer than one COP period (so servicing mattered)");

            var bus2 = new Flash28F010(size: 0x400);
            new KernelSim(bus2) { ServiceWatchdog = false }.Erase();
            check(bus2.ResetTripped, "watchdog: WITHOUT servicing, the same erase trips the COP reset (proves servicing is load-bearing)");
        }

        // =====================================================================================================
        //  BLANK-CHECK / READ-VERIFY — margin reads confirm 0xFF; a plain read agrees
        // =====================================================================================================
        {
            var bus = new Flash28F010(size: 0x40);
            var k = new KernelSim(bus);
            k.Erase();
            byte[] margin = k.Read(0, bus.Size, JtecWriteKernel.EraseVerifyCommand);   // 0xA0 margin
            check(AllAre(margin, 0xFF), "blank-check: erase-verify (0xA0) margin read sees all 0xFF across both lanes");
            k.Program(0, new byte[] { 0x3C, 0xC3 });                                   // even=0x3C, odd=0xC3
            byte[] pv = k.Read(0, 2, JtecWriteKernel.ProgramVerifyCommand);            // 0xC0 margin
            check(pv[0] == 0x3C && pv[1] == 0xC3, "read-verify: program-verify (0xC0) margin read returns the programmed bytes per lane");
            byte[] plain = k.Read(0, 2, 0x00);
            check(plain[0] == 0x3C && plain[1] == 0xC3, "read: a plain read agrees with the margin read");
        }

        // =====================================================================================================
        //  LOCK — a real guarded write is STILL refused while unconfirmed, even with the kernel wired in
        // =====================================================================================================
        {
            var pc = new ProgProtocol();                 // Kernel now defaults to JtecWriteKernel.Code; flags still false
            check(ReferenceEquals(pc.Kernel, JtecWriteKernel.Code) && !pc.AllConfirmed, "LOCK: kernel is loaded yet AllConfirmed is false");
            var cable = new ProgCable(new byte[Pcm.FlashSize], pc);
            var sci = new SciChannel(cable);
            sci.Open();
            var prog = new SciProgrammer(sci, pc);
            byte[] good = MakeImage();
            string dir = Path.Combine(Path.GetTempPath(), "jeep-2lane-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var job = new WriteJob(prog, pc, good, Path.Combine(dir, "k"));
                bool locked = false;
                try { job.RunGuarded(new GuardedWrite { Chip = FlashChip.Jtec_28F010_x2, ConnectedPart = "56041519" }, () => true, (_, _) => { }, _ => { }, default); }
                catch (ProgrammerException e) { locked = e.Message.Contains("not yet confirmed"); }
                check(locked, "LOCK: a real guarded write is refused before any chip access while the protocol is unconfirmed");
                check(cable.Events.Count == 0 && !job.EraseStarted, "LOCK: nothing reached the cable and the chip was never touched");
                check(!pc.AllConfirmed, "LOCK: AllConfirmed is still false");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }
    }

    private static bool AllAre(byte[] b, byte v)
    {
        foreach (byte x in b) if (x != v) return false;
        return true;
    }

    private static string Hex(byte[] b) => string.Join(" ", b.Select(x => x.ToString("X2")));

    private static byte[] MakeImage()
    {
        var rom = new byte[Pcm.FlashSize];
        var rnd = new Random(2468);
        rnd.NextBytes(rom.AsSpan(0, 0x30000));
        Array.Fill(rom, (byte)0xFF, 0x30000, 0x10000);
        new byte[] { 0x56, 0x04, 0x15, 0x19 }.CopyTo(rom, Pcm.PartNumberAddr);
        int s = 0;
        for (int i = 0; i < ImageCheck.ChecksumEnd; i++) s = (s + rom[i]) & 0xFF;
        rom[0x2B3FF] = (byte)(rom[0x2B3FF] + 0x19 - s);
        return rom;
    }
}
