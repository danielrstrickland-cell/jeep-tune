using System.Text;

namespace JeepFlasher.Core;

/// <summary>Everything known at the moment a write is asked for. <see cref="WriteGate"/> turns it into a go / no-go.</summary>
public sealed record WriteReadiness
{
    /// <summary>The image the operator wants to write.</summary>
    public required byte[] Image { get; init; }
    /// <summary>Part number read from the computer that is plugged in right now (from the link test). May be "" in a
    /// recovery, where a half-written module can no longer answer — then <see cref="Recovery"/> authorizes instead.</summary>
    public required string ConnectedPart { get; init; }
    /// <summary>A full, verified backup of THIS computer exists (stock SHA match, or two full reads that matched).</summary>
    public required bool BackupVerified { get; init; }
    /// <summary>Part number of that backup (must match the connected computer).</summary>
    public required string BackupPart { get; init; }
    public required double BatteryVolts { get; init; }
    /// <summary>The operator typed the go-ahead for this exact write.</summary>
    public required bool OperatorConfirmed { get; init; }
    /// <summary>A real cable (true) vs the simulated PCM (false).</summary>
    public required bool RealCable { get; init; }
    /// <summary>The protocol; its confirmation flags gate a real write.</summary>
    public required ProgProtocol Protocol { get; init; }

    /// <summary>The identified flash chip. Advisory at the gate; the hard refusal of an unknown/unsupported chip is in
    /// the write sequence itself (<see cref="WriteJob.RunGuarded"/>), where the live electronic ID is read under
    /// programming voltage. Defaults to <see cref="FlashChip.Unknown"/>.</summary>
    public FlashChip Chip { get; init; } = FlashChip.Unknown;

    /// <summary>Set to recover a write interrupted by power loss: the saved session (see <see cref="WriteSession"/>)
    /// authorizes the rewrite in place of a live part read, because the half-written module can't answer. Null for a
    /// normal write.</summary>
    public WriteSession? Recovery { get; init; }

    /// <summary>Was pin-6 (the programming line) voltage checked UNDER LOAD, not just at idle? The factory bulletin
    /// warns idle voltage can look fine while it sags under the write's current draw (findings §3). The live
    /// under-load reading is a hardware hook the UI supplies; when false, the gate adds a non-blocking warning.</summary>
    public bool Pin6CheckedUnderLoad { get; init; }

    /// <summary>Absolute minimum battery voltage; below this the write is blocked.</summary>
    public const double MinVolts = 11.5;
    /// <summary>Recommended battery voltage: the factory bulletin says put a charger on and get as close to 14 V as
    /// possible (findings §3, §5.7). Below this is a warning, not a block, so a healthy 12.6 V bench run still passes.</summary>
    public const double RecommendedVolts = 14.0;
}

/// <summary>The checks that must all pass before any erase or write. Returns the reasons it is NOT allowed.</summary>
public static class WriteGate
{
    // ---- superseded Ram tune blocklist (findings §5 / do-not-use folder) ----
    // Old Ram tunes that must never be flashed again. The v1/v2 files were read straight out of
    // /mnt/project-files/ram-tune/do-not-use/ and their full SHA-256 confirmed. v3 was not present there, so it is
    // blocked by its known 8-char prefix; v4 is still pending. The write is LOCKED regardless (AllConfirmed false), so
    // this is belt-and-braces: even once the lock opens, these exact images can never be written.
    private static readonly string[] SupersededFullSha =
    {
        "49424e0cef32c516107e1e9ac3e0763153e7bd67d749fca0e09e3e71bd2a97fd", // v1 base   (OLD-ram_59base.bin)
        "e8ff4de98e1161319fb1c212875f0a66d1b394ed72693b616766c270f3c7dad4", // v1 pops   (OLD-ram_59base_pops.bin)
        "517b14f29b716deda5da36f97aa3f022d79cf8694127dba23b6aa0ded33cf7de", // v2 base   (OLD-ram_59base_v2.bin)
        "d5f440879725e8caa1a5582cb691489e86142e0e95ccb7dc7826ecbd54a4e514", // v2 pops   (OLD-ram_59base_pops_v2.bin)
    };
    private static readonly string[] SupersededPrefix =
    {
        "49424e0c", "e8ff4de9", "517b14f2", "d5f44087", // v1/v2 (also covered by full SHA above)
        "8f928bef",                                      // v3 base  (file not present; prefix per spec, v4 pending)
        "1718efcd",                                      // v3 pops  (file not present; prefix per spec, v4 pending)
        "54516cc2", "725edbd6",                          // v4 base / pops
        "34399b44", "e94f4b12",                          // v5 base / pops
        "7ecd4575", "2e224872",                          // v6 base / pops
        "388052f9",                                      // v7 pops RETIRED (N/P idle guard gap)
        "168f779d", "90365815",                          // v7 base / v7b pops — superseded by v8 (cfbc306a base / f8cc548d pops), the current candidates
    };

    /// <summary>True if this image is a known-superseded Ram tune (full SHA match, or a known prefix for v3 to v7).</summary>
    public static bool IsSupersededTune(string sha256)
    {
        foreach (string full in SupersededFullSha)
            if (string.Equals(sha256, full, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (string pre in SupersededPrefix)
            if (sha256.StartsWith(pre, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static IReadOnlyList<string> Blockers(WriteReadiness r)
    {
        var no = new List<string>();
        ImageCheck c = ImageCheck.Of(r.Image);

        if (!c.SizeOk) no.Add($"The image is {r.Image.Length:N0} bytes, not {Pcm.FlashSize:N0}.");

        // Superseded Ram tune: refuse by SHA, whatever else is true.
        if (c.SizeOk && IsSupersededTune(c.Sha256))
            no.Add($"This image is a superseded Ram tune (SHA {c.Sha256[..8]}…) and must not be flashed. Use the current tune.");

        if (r.Recovery is WriteSession sess)
        {
            // Recovery: a half-written module can't be read, so authorize from the saved session instead of a live
            // part read — but ONLY if the session is for THIS exact image, so recovery can't flash a different file.
            if (c.SizeOk && !string.Equals(sess.ImageSha256, c.Sha256, StringComparison.OrdinalIgnoreCase))
                no.Add("The recovery session is for a different image than the one being written. Refusing to recover.");
            if (c.SizeOk && sess.ConnectedPart != c.PartNumber)
                no.Add($"The recovery session is for part {sess.ConnectedPart}, but the image is {c.PartNumber}.");
        }
        else
        {
            // Normal write: part read from the running program must match the image, backed by a verified backup.
            if (c.SizeOk && c.PartNumber != r.ConnectedPart)
                no.Add($"The image is for part {c.PartNumber}, but the computer plugged in is {r.ConnectedPart}. They must match.");

            if (!r.BackupVerified)
                no.Add("No verified backup of this computer. Read it twice and confirm a match (or match the stock file) first.");
            else if (r.BackupPart != r.ConnectedPart)
                no.Add($"The verified backup is of part {r.BackupPart}, not the {r.ConnectedPart} that is plugged in.");
        }

        if (c.SizeOk && !c.ChecksumRuleKnown)
            no.Add($"The image's part number ({(c.PartNumber.Length == 0 ? "none" : c.PartNumber)}) matches no known checksum profile ({string.Join(", ", ChecksumProfile.All.Select(p => p.Name))}), so the image can't be cleared to write.");
        else if (c.SizeOk && !c.ChecksumOk)
            no.Add($"The image fails the {c.Profile!.Name} checksum (sum 0x{c.Sum8:X2}, must be 0x{c.SumTarget:X2}). Fix it before writing.");

        if (r.BatteryVolts < WriteReadiness.MinVolts)
            no.Add($"Battery is {r.BatteryVolts:0.0} V (needs at least {WriteReadiness.MinVolts:0.0} V). Put a charger on.");

        if (!r.OperatorConfirmed)
            no.Add("Waiting for your typed go-ahead for this write.");

        if (r.RealCable && !r.Protocol.AllConfirmed)
            no.Add("Not allowed on a real computer yet: unconfirmed for 56041519AE — " + string.Join("; ", r.Protocol.Unconfirmed()) + ".");

        return no;
    }

    /// <summary>Non-blocking cautions the UI should show even when the write is allowed (findings §5.7).</summary>
    public static IReadOnlyList<string> Warnings(WriteReadiness r)
    {
        var w = new List<string>();
        if (r.BatteryVolts >= WriteReadiness.MinVolts && r.BatteryVolts < WriteReadiness.RecommendedVolts)
            w.Add($"Battery is {r.BatteryVolts:0.0} V. The factory bulletin wants a charger on, as close to {WriteReadiness.RecommendedVolts:0.0} V as possible, during the write.");
        if (!r.Pin6CheckedUnderLoad)
            w.Add("Programming-line (pin 6) voltage has not been checked UNDER LOAD. It can look fine at idle and sag during the write.");
        return w;
    }

    public static bool CanWrite(WriteReadiness r) => Blockers(r).Count == 0;
}

/// <summary>
/// Runs the write once the gate is clear: enter the loader, erase, write every block, then read the whole flash back
/// and prove it matches. A journal next to the image records how far the burn got, so an interrupted write resumes
/// instead of starting the erase again. It never writes a block it has not been given, and it fails loudly if the
/// read-back differs by even one byte.
///
/// <see cref="Run"/> is the original straight write/resume path (kept for the existing tests). <see cref="RunGuarded"/>
/// is the safety-critical path from findings §5: chip-ID gate, a saved recovery session, the full 28F010 erase
/// algorithm (0x00 pass → erase-with-verify → blank-check → program, with pulse caps), a no-Cancel lock once the chip
/// is being modified, and recovery that restarts from the 0x00 pass. Both share the same read-back verify.
/// </summary>
public sealed class WriteJob(IProgrammer prog, ProgProtocol protocol, byte[] image, string journalPath)
{
    private enum Phase { None, Erased, Writing, Written }

    public string JournalPath => journalPath;
    /// <summary>Default path of the recovery session file that sits next to the journal.</summary>
    public string SessionPath => journalPath + ".session";

    /// <summary>True once the write has begun modifying the chip (the 0x00 pass or erase). From that point the write
    /// must NOT be cancelled and the window must NOT be closed — stopping mid-erase leaves a Non-Responsive module
    /// (findings §5.6). The UI reads <see cref="CanCancel"/>.</summary>
    public bool EraseStarted { get; private set; }

    /// <summary>Whether the operator may still cancel / close the window. False once the chip is being modified.</summary>
    public bool CanCancel => !EraseStarted;

    /// <summary>The last error from a guarded run, if it failed after the chip was being modified. The UI offers a
    /// retry (keeping the loader session alive, voltage off is fine) BEFORE any key-off prompt (findings §5.5).</summary>
    public string? LastError { get; private set; }
    public bool CanRetry { get; private set; }

    private readonly string _imageSha = Compat.Sha256Hex(image);

    /// <summary>How many image bytes a previous run had already burned and journalled (for the original write path).</summary>
    public int Resumable()
    {
        var (phase, done, _) = ReadJournal();
        return phase is Phase.Writing or Phase.Written ? done : 0;
    }

    public void Run(Func<bool> keyOn, Action<ProgStep, string> report, Action<int> progress, CancellationToken cancel)
    {
        if (image.Length != Pcm.FlashSize) throw new ProgrammerException("The image is not 256 KB.");
        int block = prog.BlockSize;
        if (block <= 0 || Pcm.FlashSize % block != 0) throw new ProgrammerException("Bad block size.");

        var (phase, done, sha) = ReadJournal();
        // Journal fix (findings §5.2): a journal left from a DIFFERENT image must never make this a no-op or mix two
        // files. If its image SHA doesn't match the image in hand, ignore it and start from a full erase.
        if (sha != null && !string.Equals(sha, _imageSha, StringComparison.OrdinalIgnoreCase))
        {
            phase = Phase.None;
            done = 0;
        }
        try
        {
            prog.Enter(keyOn, report);

            if (phase is not (Phase.Writing or Phase.Written))
            {
                report(ProgStep.Erase, "Erasing flash.");
                prog.Erase(protocol.FlashStart, protocol.FlashEnd, _ => { }, cancel);
                WriteJournal(Phase.Erased, 0);
                done = 0;
            }
            else
            {
                report(ProgStep.Write, $"Resuming the write at {done * 100 / Pcm.FlashSize}%.");
            }

            report(ProgStep.Write, "Writing.");
            progress(done);
            for (int a = done; a < Pcm.FlashSize; a += block)
            {
                cancel.ThrowIfCancellationRequested();
                prog.WriteBlock(a, image.AsSpan(a, block));
                WriteJournal(Phase.Writing, a + block);
                progress(a + block);
            }
            WriteJournal(Phase.Written, Pcm.FlashSize);

            report(ProgStep.Verify, "Reading the flash back to check it.");
            try
            {
                VerifyReadBack(progress, cancel);
            }
            catch (ProgrammerException)
            {
                // Read-back failed: do NOT leave the journal at "Written" (that would make a re-run a no-op and fail
                // the same way). Clear it so the next run does a full erase + rewrite (findings §5.2).
                TryDelete(journalPath);
                throw;
            }
            report(ProgStep.Verify, "Verified: the computer now holds this image, byte for byte.");
            TryDelete(journalPath);
        }
        finally
        {
            report(ProgStep.Leave, "Removing the programming voltage.");
            prog.Leave();
        }
    }

    /// <summary>
    /// The safety-critical write (findings §5). A <paramref name="plan"/> carries the identified chip and either a
    /// live part number or a recovery session. The sequence: identify-chip gate → save a recovery session → 0x00 pass
    /// → erase-with-verify (≤1000 pulses) → blank-check → program (≤25 pulses/block) → read-back verify. Once the
    /// chip starts being modified it cannot be cancelled. On error it keeps the loader session logically alive (voltage
    /// off) and leaves the recovery session on disk so the write can be retried/recovered without a part read.
    /// </summary>
    public void RunGuarded(GuardedWrite plan, Func<bool> keyOn, Action<ProgStep, string> report, Action<int> progress, CancellationToken cancel)
    {
        if (image.Length != Pcm.FlashSize) throw new ProgrammerException("The image is not 256 KB.");
        int block = prog.BlockSize;
        if (block <= 0 || Pcm.FlashSize % block != 0) throw new ProgrammerException("Bad block size.");

        // 1. CHIP-ID GATE — refuse BEFORE any erase if the chip is unknown or we have no algorithm for it.
        string? chipBlock = FlashAlgorithm.Blocker(plan.Chip);
        if (chipBlock != null) throw new ProgrammerException(chipBlock);

        // Recovery gate: only rewrite from a saved session if that session is for THIS exact image.
        if (plan.Recovery is WriteSession sess &&
            !string.Equals(sess.ImageSha256, _imageSha, StringComparison.OrdinalIgnoreCase))
            throw new ProgrammerException("The recovery session is for a different image. Refusing to recover; do a full read + fresh write instead.");

        string sessionPath = plan.SessionPath ?? SessionPath;
        var session = new WriteSession
        {
            ImageSha256 = _imageSha,
            ConnectedPart = plan.Recovery?.ConnectedPart ?? plan.ConnectedPart,
            Chip = plan.Chip,
            Phase = WritePhase.None,
            Progress = 0,
        };

        LastError = null;
        CanRetry = false;
        try
        {
            cancel.ThrowIfCancellationRequested();   // last chance to cancel: nothing touched yet
            prog.Enter(keyOn, report);

            // 2. LIVE ELECTRONIC-ID GATE (findings §5.3). Now that programming voltage is on (Enter succeeded), read the
            // 28F010 Read-Identifier (0x90) off the real chip and REFUSE unless the manufacturer+device code matches the
            // planned chip's expected 28F010-class ID. This runs BEFORE EraseStarted, so a wrong/unknown chip aborts
            // with nothing modified. On real hardware it is reached only on the unlocked path: SciProgrammer.Enter throws
            // while AllConfirmed is false, so this never runs on a real cable until the protocol is confirmed.
            byte[]? expectedId = FlashAlgorithm.ExpectedId(plan.Chip);
            if (expectedId == null)
                throw new ProgrammerException($"No expected electronic ID for chip {plan.Chip}; refusing to erase.");
            byte[] liveId = prog.ReadElectronicId();
            if (!FlashAlgorithm.IdMatches(expectedId, liveId))
                throw new ProgrammerException(
                    $"Flash electronic ID {SciChannel.Hex(liveId)} does not match the expected 28F010 ID {SciChannel.Hex(expectedId)}. "
                    + "Aborting before any erase: this is not the chip the write algorithm is for.");
            report(ProgStep.Erase, $"Flash chip: {plan.Chip}, electronic ID {SciChannel.Hex(liveId)} matches. Beginning the erase sequence.");

            // From here the chip is being modified: no cancel, no window-close.
            EraseStarted = true;
            session.Save(sessionPath);   // save the recovery session BEFORE the first destructive step

            ZeroPass(block, session, sessionPath, report, progress);
            ErasePass(session, sessionPath, report, progress);
            BlankCheck(block, report, progress);
            ProgramPass(block, session, sessionPath, report, progress);

            report(ProgStep.Verify, "Reading the flash back to check it.");
            VerifyReadBack(progress, CancellationToken.None);   // once writing, see the verify through

            session.Phase = WritePhase.Verified;
            report(ProgStep.Verify, "Verified: the computer now holds this image, byte for byte.");
            TryDelete(journalPath);
            TryDelete(sessionPath);
        }
        catch (OperationCanceledException)
        {
            throw;   // only reachable before EraseStarted; nothing was modified
        }
        catch (Exception e)
        {
            // Keep the loader session alive and offer a retry before any key-off (findings §5.5). The recovery session
            // stays on disk so the rewrite can be authorized even if the module is now Non-Responsive. Clear the
            // journal, though, so the plain resume path can never treat a half-done burn as "Written" (findings §5.2);
            // recovery via RunGuarded always restarts from the 0x00 pass.
            LastError = e.Message;
            CanRetry = true;
            TryDelete(journalPath);
            throw;
        }
        finally
        {
            // Dropping the programming voltage is always safe (findings §5.5: "voltage off while waiting is fine").
            report(ProgStep.Leave, "Removing the programming voltage.");
            prog.Leave();
        }
    }

    // ---- the 28F010 erase algorithm (findings §3, §5.4); pulse caps/verify are logic here ----

    /// <summary>
    /// Programming-voltage (Vpp) watchdog (findings §3, §5). Reads the voltage the cable is ACTUALLY putting out, under
    /// load, and aborts the burn if it has sagged below <see cref="FlashAlgorithm.FlashVppFloorMv"/>. The caller only
    /// invokes this once the chip is being modified, so a sag throws and the catch in <see cref="RunGuarded"/> marks the
    /// write retryable and leaves the recovery session on disk — the chip is never left silently half-programmed.
    /// </summary>
    private void CheckVpp(Action<ProgStep, string> report)
    {
        uint mv = prog.ReadProgVoltageMv();
        if (mv < FlashAlgorithm.FlashVppFloorMv)
            throw new ProgrammerException(
                $"Programming voltage sagged to {mv / 1000.0:0.0} V (floor {FlashAlgorithm.FlashVppFloorMv / 1000.0:0.0} V). "
                + "Aborting the burn before the chip is left half-programmed. Fix the supply and retry.");
    }

    /// <summary>Program every byte to 0x00 before the bulk erase, so the erase is uniform. Recovery starts here too.</summary>
    private void ZeroPass(int block, WriteSession session, string sessionPath, Action<ProgStep, string> report, Action<int> progress)
    {
        report(ProgStep.Erase, "Programming every byte to 0x00 before the erase.");
        session.Phase = WritePhase.Zeroing;
        for (int a = 0; a < Pcm.FlashSize; a += block)
        {
            CheckVpp(report);
            // A program pulse only clears bits; cap the retries like a real program.
            int pulses = 0;
            while (true)
            {
                prog.ProgramZero(a, block);
                pulses++;
                // Program-verify MARGIN read, not a plain read: catch a cell that only marginally programmed to 0.
                byte[] got = prog.ReadBackVerify(a, block, protocol.ProgramVerifyCommand);
                if (AllEqual(got, 0x00)) break;
                if (pulses >= FlashAlgorithm.ProgramPulseCap)
                    throw new ProgrammerException($"0x00 pass failed at 0x{a:X5} after {pulses} pulses.");
            }
            session.Progress = a + block;
            session.Save(sessionPath);
            progress(a + block);
        }
        session.Phase = WritePhase.Zeroed;
        session.Save(sessionPath);
    }

    /// <summary>Bulk-erase with verify, capped at 1000 pulses (28F010 data sheet).</summary>
    private void ErasePass(WriteSession session, string sessionPath, Action<ProgStep, string> report, Action<int> progress)
    {
        report(ProgStep.Erase, "Erasing (with verify).");
        session.Phase = WritePhase.Erasing;
        session.Save(sessionPath);
        int pulses = 0;
        while (true)
        {
            prog.Erase(protocol.FlashStart, protocol.FlashEnd, _ => { }, CancellationToken.None);
            pulses++;
            // Watch the programming voltage after each erase pulse: an erase draws current and the supply can sag here.
            CheckVpp(report);
            if (IsBlank(prog.BlockSize)) break;
            if (pulses >= FlashAlgorithm.EraseVerifyPulseCap)
                throw new ProgrammerException($"Erase did not verify blank after {pulses} pulses (cap {FlashAlgorithm.EraseVerifyPulseCap}).");
        }
        session.Phase = WritePhase.Erased;
        session.Progress = 0;
        session.Save(sessionPath);
        progress(0);
    }

    /// <summary>Blank-check all 256 KB: every byte must read 0xFF under erase-verify margin before programming.</summary>
    private void BlankCheck(int block, Action<ProgStep, string> report, Action<int> progress)
    {
        report(ProgStep.Erase, "Blank-checking all 256 KB (erase-verify margin).");
        for (int a = 0; a < Pcm.FlashSize; a += block)
        {
            // Erase-verify MARGIN read, not a plain read: a plain read can show 0xFF on a cell that erased only barely.
            byte[] got = prog.ReadBackVerify(a, block, protocol.EraseVerifyCommand);
            for (int i = 0; i < block; i++)
                if (got[i] != 0xFF)
                    throw new ProgrammerException($"Blank-check failed at 0x{a + i:X5}: read 0x{got[i]:X2}, expected 0xFF.");
            progress(a + block);
        }
    }

    /// <summary>Program the image with a 25-pulse-per-block cap and a per-block program-verify margin read.</summary>
    private void ProgramPass(int block, WriteSession session, string sessionPath, Action<ProgStep, string> report, Action<int> progress)
    {
        report(ProgStep.Write, "Writing.");
        session.Phase = WritePhase.Writing;
        for (int a = 0; a < Pcm.FlashSize; a += block)
        {
            CheckVpp(report);
            int pulses = 0;
            while (true)
            {
                prog.WriteBlock(a, image.AsSpan(a, block));
                pulses++;
                // Program-verify MARGIN read, not a plain read: catch a marginally-programmed cell.
                byte[] got = prog.ReadBackVerify(a, block, protocol.ProgramVerifyCommand);
                if (BlockMatches(got, a)) break;
                if (pulses >= FlashAlgorithm.ProgramPulseCap)
                    throw new ProgrammerException($"Program failed at 0x{a:X5} after {pulses} pulses (cap {FlashAlgorithm.ProgramPulseCap}).");
            }
            WriteJournal(Phase.Writing, a + block);
            session.Progress = a + block;
            session.Save(sessionPath);
            progress(a + block);
        }
        WriteJournal(Phase.Written, Pcm.FlashSize);
        session.Phase = WritePhase.Written;
        session.Save(sessionPath);
    }

    private bool IsBlank(int block)
    {
        for (int a = 0; a < Pcm.FlashSize; a += block)
        {
            // Erase-verify margin read, matching BlankCheck.
            byte[] got = prog.ReadBackVerify(a, block, protocol.EraseVerifyCommand);
            for (int i = 0; i < got.Length; i++) if (got[i] != 0xFF) return false;
        }
        return true;
    }

    private bool BlockMatches(byte[] got, int addr)
    {
        if (got.Length != prog.BlockSize) return false;
        for (int i = 0; i < got.Length; i++) if (got[i] != image[addr + i]) return false;
        return true;
    }

    private static bool AllEqual(byte[] b, byte v)
    {
        for (int i = 0; i < b.Length; i++) if (b[i] != v) return false;
        return true;
    }

    /// <summary>Reads all of flash back through the programmer and compares it with the image; throws on any difference.</summary>
    public void VerifyReadBack(Action<int> progress, CancellationToken cancel)
    {
        int block = prog.BlockSize;
        for (int a = 0; a < Pcm.FlashSize; a += block)
        {
            cancel.ThrowIfCancellationRequested();
            byte[] got = prog.ReadBack(a, block);
            if (got.Length != block) throw new ProgrammerException($"read-back at 0x{a:X5}: got {got.Length} bytes, wanted {block}.");
            for (int i = 0; i < block; i++)
                if (got[i] != image[a + i])
                    throw new ProgrammerException(
                        $"Read-back DIFFERS at 0x{a + i:X5}: computer has 0x{got[i]:X2}, image has 0x{image[a + i]:X2}. "
                        + "The flash does not match. Do not drive it; re-run the write.");
            progress(a + block);
        }
    }

    // ---- journal: one short line "phase done sha" ----

    private (Phase, int, string?) ReadJournal()
    {
        try
        {
            if (!File.Exists(journalPath)) return (Phase.None, 0, null);
            string[] parts = File.ReadAllText(journalPath).Trim().Split(' ');
            if (parts.Length >= 2 && Enum.TryParse(parts[0], out Phase ph) && int.TryParse(parts[1], out int done))
            {
                string? sha = parts.Length >= 3 ? parts[2] : null;
                return (ph, Compat.Clamp(done, 0, Pcm.FlashSize), sha);
            }
        }
        catch (Exception e) when (e is IOException or FormatException) { }
        return (Phase.None, 0, null);
    }

    private void WriteJournal(Phase phase, int done)
    {
        File.WriteAllText(journalPath, $"{phase} {done} {_imageSha}", Encoding.ASCII);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { }
    }
}

/// <summary>
/// Plan for a safety-critical write (<see cref="WriteJob.RunGuarded"/>): the identified chip, the live part number (or
/// a recovery session that stands in for it), and where the recovery session file lives.
/// </summary>
public sealed record GuardedWrite
{
    /// <summary>The identified flash chip. Unknown or an unsupported type refuses the write before any erase.</summary>
    public required FlashChip Chip { get; init; }
    /// <summary>Part number read from the running program, or "" in a recovery.</summary>
    public string ConnectedPart { get; init; } = "";
    /// <summary>Non-null to recover an interrupted write; only proceeds if its image SHA matches the image in hand.</summary>
    public WriteSession? Recovery { get; init; }
    /// <summary>Where to write the recovery session. Defaults to <see cref="WriteJob.SessionPath"/>.</summary>
    public string? SessionPath { get; init; }
}
