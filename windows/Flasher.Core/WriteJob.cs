using System.Text;

namespace JeepFlasher.Core;

/// <summary>Everything known at the moment a write is asked for. <see cref="WriteGate"/> turns it into a go / no-go.</summary>
public sealed record WriteReadiness
{
    /// <summary>The image the operator wants to write.</summary>
    public required byte[] Image { get; init; }
    /// <summary>Part number read from the computer that is plugged in right now (from the link test).</summary>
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

    public const double MinVolts = 11.5;
}

/// <summary>The checks that must all pass before any erase or write. Returns the reasons it is NOT allowed.</summary>
public static class WriteGate
{
    public static IReadOnlyList<string> Blockers(WriteReadiness r)
    {
        var no = new List<string>();
        ImageCheck c = ImageCheck.Of(r.Image);

        if (!c.SizeOk) no.Add($"The image is {r.Image.Length:N0} bytes, not {Pcm.FlashSize:N0}.");

        if (c.SizeOk && c.PartNumber != r.ConnectedPart)
            no.Add($"The image is for part {c.PartNumber}, but the computer plugged in is {r.ConnectedPart}. They must match.");

        if (c.SizeOk && !c.ChecksumRuleKnown)
            no.Add($"The checksum rule is only proven for {ImageCheck.StockPart}, not {c.PartNumber}, so the image can't be cleared to write.");
        else if (c.SizeOk && !c.ChecksumOk)
            no.Add($"The image fails the checksum (sum 0x{c.Sum8:X2}, must be 0x{c.SumTarget:X2}). Fix it before writing.");

        if (!r.BackupVerified)
            no.Add("No verified backup of this computer. Read it twice and confirm a match (or match the stock file) first.");
        else if (r.BackupPart != r.ConnectedPart)
            no.Add($"The verified backup is of part {r.BackupPart}, not the {r.ConnectedPart} that is plugged in.");

        if (r.BatteryVolts < WriteReadiness.MinVolts)
            no.Add($"Battery is {r.BatteryVolts:0.0} V (needs {WriteReadiness.MinVolts:0.0} V). Put a charger on.");

        if (!r.OperatorConfirmed)
            no.Add("Waiting for your typed go-ahead for this write.");

        if (r.RealCable && !r.Protocol.AllConfirmed)
            no.Add("Not allowed on a real computer yet: unconfirmed for 56041519AE — " + string.Join("; ", r.Protocol.Unconfirmed()) + ".");

        return no;
    }

    public static bool CanWrite(WriteReadiness r) => Blockers(r).Count == 0;
}

/// <summary>
/// Runs the write once the gate is clear: enter the loader, erase, write every block, then read the whole flash back
/// and prove it matches. A journal next to the image records how far the burn got, so an interrupted write resumes
/// instead of starting the erase again. It never writes a block it has not been given, and it fails loudly if the
/// read-back differs by even one byte.
/// </summary>
public sealed class WriteJob(IProgrammer prog, ProgProtocol protocol, byte[] image, string journalPath)
{
    private enum Phase { None, Erased, Writing, Written }

    public string JournalPath => journalPath;

    /// <summary>How many image bytes a previous run had already burned and journalled.</summary>
    public int Resumable()
    {
        var (phase, done) = ReadJournal();
        return phase is Phase.Writing or Phase.Written ? done : 0;
    }

    public void Run(Func<bool> keyOn, Action<ProgStep, string> report, Action<int> progress, CancellationToken cancel)
    {
        if (image.Length != Pcm.FlashSize) throw new ProgrammerException("The image is not 256 KB.");
        int block = prog.BlockSize;
        if (block <= 0 || Pcm.FlashSize % block != 0) throw new ProgrammerException("Bad block size.");

        var (phase, done) = ReadJournal();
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
            VerifyReadBack(progress, cancel);
            report(ProgStep.Verify, "Verified: the computer now holds this image, byte for byte.");
            try { File.Delete(journalPath); } catch (IOException) { }
        }
        finally
        {
            report(ProgStep.Leave, "Removing the programming voltage.");
            prog.Leave();
        }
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

    // ---- journal: one short line "phase done" ----

    private (Phase, int) ReadJournal()
    {
        try
        {
            if (!File.Exists(journalPath)) return (Phase.None, 0);
            string[] parts = File.ReadAllText(journalPath).Trim().Split(' ');
            if (parts.Length == 2 && Enum.TryParse(parts[0], out Phase ph) && int.TryParse(parts[1], out int done))
                return (ph, Compat.Clamp(done, 0, Pcm.FlashSize));
        }
        catch (Exception e) when (e is IOException or FormatException) { }
        return (Phase.None, 0);
    }

    private void WriteJournal(Phase phase, int done)
    {
        File.WriteAllText(journalPath, $"{phase} {done}", Encoding.ASCII);
    }
}
