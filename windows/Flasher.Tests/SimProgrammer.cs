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
    public int CorruptAt = -1;              // return a wrong byte at this address on read-back (to test the verify)
    private int _writes;

    public int BlockSize => p.WriteBlock;
    public bool IsReal => false;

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
        for (int i = start; i < end; i++) flash[i] = 0xFF;
        Erased = true;
        progress(end - start);
    }

    public void WriteBlock(int addr, ReadOnlySpan<byte> data)
    {
        if (!Entered) throw new ProgrammerException("sim: write before enter");
        if (!Erased) throw new ProgrammerException("sim: write before erase");
        if (FailWriteAfterBlocks >= 0 && _writes >= FailWriteAfterBlocks) throw new ProgrammerException("sim: cable yanked");
        _writes++;
        data.CopyTo(flash.AsSpan(addr, data.Length));
    }

    public byte[] ReadBack(int addr, int length)
    {
        if (!Entered) throw new ProgrammerException("sim: read before enter");
        byte[] got = flash.AsSpan(addr, length).ToArray();
        if (CorruptAt >= addr && CorruptAt < addr + length) got[CorruptAt - addr] ^= 0xFF;
        return got;
    }

    public void Leave() { }
}
