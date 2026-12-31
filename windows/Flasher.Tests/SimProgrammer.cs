using JeepFlasher.Core;

namespace JeepFlasher.Tests;

/// <summary>
/// A pretend engine computer at the programmer level: it holds a flash buffer, erases it, takes block writes and
/// hands flash back for verify. It lets <see cref="WriteJob"/> be driven end to end with no cable and no wire protocol.
/// It is NOT a real computer (<see cref="IsReal"/> false), so it never claims to confirm the real protocol values.
/// </summary>
sealed class SimProgrammer(byte[] flash, ProgProtocol p) : IProgrammer
{
    public byte[] Flash => flash;
    public bool Erased = false;
    public bool Entered = false;
    public int FailWriteAfterBlocks = -1;   // throw after this many WriteBlock calls (to test interruption/resume)
    public int FailZeroAfterBlocks = -1;    // throw after this many ProgramZero calls (power loss during the 0x00 pass)
    public bool FailErase = false;          // throw on Erase (power loss during the erase)
    public bool FailVerify = false;         // throw on the final read-back verify (power loss during verify)
    public int CorruptAt = -1;              // return a wrong byte at this address on read-back (to test the verify)

    // --- electronic-ID (chip-ID gate) ---
    public byte[] ElectronicId = (byte[])FlashAlgorithm.Expected28F010Id.Clone();   // matches the expected ID by default
    public int IdReads;                     // how many times the ID was read

    // --- margin-mode verify (so a test can prove the verify path issues the margin command) ---
    public readonly List<byte> MarginCommands = new();   // every margin opcode seen on ReadBackVerify

    // --- programming-voltage monitoring (so a test can inject a mid-burn sag) ---
    public uint ProgVoltageMv = 12000;      // a healthy Vpp by default
    public bool SagDuringErase = false;     // once the erase has started, report a sagging voltage
    public bool SagDuringProgram = false;   // once programming has started, report a sagging voltage
    public uint SagMv = 10000;              // the sagged reading (below the floor)
    private bool _erasing, _programming;

    private int _writes;
    private int _zeros;

    public int BlockSize => p.WriteBlock;
    public bool IsReal => false;

    public byte[] ReadElectronicId()
    {
        if (!Entered) throw new ProgrammerException("sim: electronic-ID read before enter");
        IdReads++;
        return (byte[])ElectronicId.Clone();
    }

    public byte[] ReadBackVerify(int addr, int length, byte marginCommand)
    {
        MarginCommands.Add(marginCommand);
        return ReadBack(addr, length);
    }

    public uint ReadProgVoltageMv()
    {
        if (_erasing && SagDuringErase) return SagMv;
        if (_programming && SagDuringProgram) return SagMv;
        return ProgVoltageMv;
    }

    public void Enter(Func<bool> keyOn, Action<ProgStep, string> report)
    {
        report(ProgStep.EnterBootstrap, "sim: bootstrap");
        if (!keyOn()) throw new ProgrammerException("sim: cancelled at key-on");
        report(ProgStep.Unlock, "sim: unlocked");
        Entered = true;
    }

    public void Erase(int start, int end, Action<int> progress, CancellationToken cancel)
    {
        if (!Entered) throw new ProgrammerException("sim: erase before enter");
        _erasing = true;
        if (FailErase) throw new ProgrammerException("sim: power lost during erase");
        for (int i = start; i < end; i++) flash[i] = 0xFF;
        Erased = true;
        progress(end - start);
    }

    // Pre-erase 0x00 conditioning: allowed BEFORE the erase (programming only clears bits), unlike WriteBlock.
    public void ProgramZero(int addr, int length)
    {
        if (!Entered) throw new ProgrammerException("sim: zero before enter");
        if (FailZeroAfterBlocks >= 0 && _zeros >= FailZeroAfterBlocks) throw new ProgrammerException("sim: power lost during 0x00 pass");
        _zeros++;
        flash.AsSpan(addr, length).Clear();
    }

    public void WriteBlock(int addr, ReadOnlySpan<byte> data)
    {
        if (!Entered) throw new ProgrammerException("sim: write before enter");
        if (!Erased) throw new ProgrammerException("sim: write before erase");
        _programming = true;
        if (FailWriteAfterBlocks >= 0 && _writes >= FailWriteAfterBlocks) throw new ProgrammerException("sim: cable yanked");
        _writes++;
        data.CopyTo(flash.AsSpan(addr, data.Length));
    }

    public byte[] ReadBack(int addr, int length)
    {
        if (!Entered) throw new ProgrammerException("sim: read before enter");
        // Power loss during the FINAL verify: fire only once every block has been written (so the earlier per-block
        // program verify of block 0, at _writes==1, is untouched) and only on the first block the verify reads.
        if (FailVerify && addr == 0 && _writes >= Pcm.FlashSize / BlockSize)
            throw new ProgrammerException("sim: power lost during verify read-back");
        byte[] got = flash.AsSpan(addr, length).ToArray();
        if (CorruptAt >= addr && CorruptAt < addr + length) got[CorruptAt - addr] ^= 0xFF;
        return got;
    }

    public void Leave() { }
}
