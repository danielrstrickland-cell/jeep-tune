using JeepFlasher.Core;

namespace JeepFlasher.Tests;

/// <summary>
/// A simulated TWO-LANE 28F010 flash as the Ram/JTEC PCM really has it: two independent 128K×8 chips on a shared
/// 16-bit bus. The EVEN-lane chip (lower lane, CS2) answers even byte addresses; the ODD-lane chip (upper lane, CS1)
/// answers odd byte addresses. A0 routes each 8-bit bus cycle to exactly ONE chip, so the two chips have independent
/// command state machines and independent arrays — the model proves a program/erase on one lane never touches the
/// other. Each lane models the public 28F010 command set (0xFF read, 0x90 id, 0x40 program, 0xC0/0xA0 verify, 0x20
/// setup + 0x20 confirm erase), "program only clears bits" (cell &amp;= datum, so a non-erased cell cannot be
/// programmed back up), and per-lane erase-pulse accounting with a configurable debt (to exercise the over-erase cap).
///
/// It also models the 68HC16 software watchdog (COP): every bus cycle increments a counter and
/// <see cref="ServiceCop"/> clears it; if the counter passes <see cref="CopLimit"/> the chip latches
/// <see cref="ResetTripped"/> — standing in for the CPU reset that a real mid-erase watchdog timeout would cause.
/// </summary>
sealed class Flash28F010
{
    private enum Mode { Read, Id, ProgramSetup, ProgramVerify, EraseSetup, EraseVerify }

    private sealed class Lane
    {
        public readonly byte[] Array;
        public Mode Mode = Mode.Read;
        public byte Mfr, Dev;
        public int EraseDebt;            // erase pulses still needed before this lane reads blank
        public int ErasePulses, ProgramPulses;
        public Lane(int bytes, byte mfr, byte dev) { Array = new byte[bytes]; Mfr = mfr; Dev = dev; }
    }

    private readonly Lane _even, _odd;
    public readonly int Size;            // total byte addresses (even + odd); lane size = Size/2

    public int CopLimit = 24;
    public bool ResetTripped { get; private set; }
    private int _sinceCop;

    public int BusWrites, BusReads;

    public Flash28F010(int size = 0x400, int evenDebt = 0, int oddDebt = 0,
                       byte evenMfr = 0x89, byte evenDev = 0xB4, byte oddMfr = 0x89, byte oddDev = 0xB4)
    {
        Size = size;
        _even = new Lane(size / 2, evenMfr, evenDev) { EraseDebt = evenDebt };
        _odd  = new Lane(size / 2, oddMfr,  oddDev)  { EraseDebt = oddDebt };
    }

    public byte[] EvenArray => _even.Array;
    public byte[] OddArray => _odd.Array;
    public int EvenErasePulses => _even.ErasePulses;
    public int OddErasePulses => _odd.ErasePulses;

    /// <summary>Pre-set a byte in the model's array (test fixture helper), bypassing the command machine.</summary>
    public void Poke(int addr, byte v) { LaneOf(addr).Array[addr >> 1] = v; }
    public byte Peek(int addr) => LaneOf(addr).Array[addr >> 1];

    public void ServiceCop() => _sinceCop = 0;

    private Lane LaneOf(int addr) => (addr & 1) == 0 ? _even : _odd;

    private void Tick()
    {
        if (++_sinceCop > CopLimit) ResetTripped = true;
    }

    public void BusWrite(int addr, byte data)
    {
        BusWrites++;
        Tick();
        Lane lane = LaneOf(addr);
        int ia = addr >> 1;

        if (lane.Mode == Mode.ProgramSetup)
        {
            lane.Array[ia] &= data;          // programming only clears bits (1 -> 0)
            lane.ProgramPulses++;
            lane.Mode = Mode.Read;
            return;
        }
        if (lane.Mode == Mode.EraseSetup && data == 0x20)
        {
            lane.ErasePulses++;              // erase confirm = one erase pulse on THIS chip
            if (lane.EraseDebt > 0) lane.EraseDebt--;
            if (lane.EraseDebt == 0) System.Array.Fill(lane.Array, (byte)0xFF);
            lane.Mode = Mode.Read;
            return;
        }
        lane.Mode = data switch
        {
            0x90 => Mode.Id,
            0x40 => Mode.ProgramSetup,
            0xC0 => Mode.ProgramVerify,
            0xA0 => Mode.EraseVerify,
            0x20 => Mode.EraseSetup,
            _ => Mode.Read,                  // 0xFF and anything else -> read
        };
    }

    public byte BusRead(int addr)
    {
        BusReads++;
        Tick();
        Lane lane = LaneOf(addr);
        int ia = addr >> 1;
        return lane.Mode == Mode.Id ? (ia == 0 ? lane.Mfr : lane.Dev) : lane.Array[ia];
    }
}

enum KResult { Ok, EraseFail, ProgramFail, BadLen }

/// <summary>
/// A line-for-line C# transliteration of <see cref="JtecWriteKernel"/>'s algorithm, driving the two-lane
/// <see cref="Flash28F010"/> model with exactly the raw 28F010 bus cycles the kernel listing issues. This is what the
/// tests execute: there is no CPU16 emulator, so the kernel BYTES are proven only by the disassembler round-trip,
/// while this transliteration proves the ALGORITHM. The two must be kept in step — the kernel listing in
/// <see cref="JtecWriteKernel"/> is the reference. The per-lane erase WALK is size-parameterised here to the model's
/// <see cref="Flash28F010.Size"/>; in the kernel it is the fixed 4-bank × 0x8000-step walk over the whole 128 KB lane,
/// the same "verify every byte of this lane" logic.
/// </summary>
sealed class KernelSim(Flash28F010 bus)
{
    /// <summary>Set false to model a kernel that does NOT service the watchdog, to prove servicing is what keeps the
    /// COP from tripping during the long erase.</summary>
    public bool ServiceWatchdog = true;

    public int EraseCap = FlashAlgorithm.EraseVerifyPulseCap;   // 1000
    public int ProgramCap = FlashAlgorithm.ProgramPulseCap;     // 25

    private void Cop() { if (ServiceWatchdog) bus.ServiceCop(); }

    /// <summary>0x90: read-identifier on each lane, return [evenMfr, evenDev, oddMfr, oddDev].</summary>
    public byte[] ElectronicId()
    {
        Cop();
        bus.BusWrite(0, 0x90);                       // read-ID to the even chip
        bus.BusWrite(1, 0x90);                       // read-ID to the odd chip
        byte em = bus.BusRead(0), ed = bus.BusRead(2), om = bus.BusRead(1), od = bus.BusRead(3);
        bus.BusWrite(0, 0xFF); bus.BusWrite(1, 0xFF); // reset both chips to read
        return new[] { em, ed, om, od };
    }

    /// <summary>Models the kernel's doLoad RAM buffer (256 bytes) immediately followed by scratch. A write past the
    /// buffer lands in <see cref="ScratchGuard"/>, so an unchecked out-of-range length visibly corrupts scratch.</summary>
    public readonly byte[] LoadRam = new byte[256 + 16];
    public int ScratchGuard => 256;   // first scratch byte sits right after the 256-byte buffer
    /// <summary>Set false to model a doLoad WITHOUT the bound check, to prove the check is load-bearing.</summary>
    public bool BoundCheckLoad = true;

    /// <summary>0x40 WriteLoad: bound-check the PC-supplied length to 1..256, then fill the buffer. Mirrors the
    /// kernel's doLoad: LEN==0 would loop 65536 bytes and LEN>256 would overflow the 256-byte buffer into scratch.</summary>
    public KResult Load(int len)
    {
        Cop();
        if (BoundCheckLoad && (len == 0 || len > 256)) return KResult.BadLen;   // reject before touching RAM
        int n = len == 0 ? 65536 : len;                                         // kernel down-counter: 0 -> 65536
        for (int i = 0; i < n && i < LoadRam.Length; i++) LoadRam[i] = 0xAB;     // would spill into scratch if unchecked
        return KResult.Ok;
    }

    /// <summary>0x20: Quick-Erase each chip separately, with its own setup/confirm, its own verify walk, its own
    /// pulse accounting and the over-erase cap. Returns EraseFail if a lane exceeds the cap (never loops past it).</summary>
    public KResult Erase()
    {
        Cop();
        for (int lane = 0; lane <= 1; lane++)        // even chip, then odd chip — separately
        {
            int pulses = 0;
            while (true)
            {
                Cop();
                bus.BusWrite(lane, 0x20);            // erase setup   (this lane only)
                bus.BusWrite(lane, 0x20);            // erase confirm (this lane only) -> one erase pulse
                Cop();                               // erase settle (COP serviced across the long erase)
                bool blank = true;
                for (int a = lane; a < bus.Size; a += 2)   // verify walk over EVERY byte of THIS lane
                {
                    Cop();                           // service watchdog on every step of the long walk
                    bus.BusWrite(a, 0xA0);           // erase-verify setup to this address (this lane)
                    if (bus.BusRead(a) != 0xFF) { blank = false; break; }   // early-break -> re-pulse
                }
                if (blank) { bus.BusWrite(lane, 0xFF); break; }   // lane verified -> reset to read, next lane
                pulses++;
                if (pulses >= EraseCap) return KResult.EraseFail; // over-erase guard: STOP, report failure
            }
        }
        return KResult.Ok;
    }

    /// <summary>0x40 load + 0x42 commit: program each byte with the 28F010 Quick-Pulse algorithm on its own lane
    /// (addr&amp;1 selects the chip), program-verify each pulse, cap at ProgramCap pulses/byte.</summary>
    public KResult Program(int addr, byte[] data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            Cop();
            int a = addr + i; byte datum = data[i];
            int pulses = 0;
            while (true)
            {
                bus.BusWrite(a, 0x40);               // program setup (this lane)
                bus.BusWrite(a, datum);              // program pulse
                bus.BusWrite(a, 0xC0);               // program-verify setup
                if (bus.BusRead(a) == datum) break;  // verified
                pulses++;
                if (pulses >= ProgramCap) { Reset(); return KResult.ProgramFail; }
            }
        }
        Reset();
        return KResult.Ok;
    }

    /// <summary>0x45 (margin 0) / 0xA0 / 0xC0: stream-read len bytes, optionally through a margin command.</summary>
    public byte[] Read(int addr, int len, byte margin)
    {
        var o = new byte[len];
        for (int i = 0; i < len; i++)
        {
            Cop();
            if (margin != 0) bus.BusWrite(addr + i, margin);
            o[i] = bus.BusRead(addr + i);
        }
        if (margin != 0) Reset();
        return o;
    }

    private void Reset() { bus.BusWrite(0, 0xFF); bus.BusWrite(1, 0xFF); }  // both chips back to read mode
}
