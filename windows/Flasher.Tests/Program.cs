using JeepFlasher.Core;
using JeepFlasher.Tests;

int failed = 0, passed = 0;
void Check(bool ok, string what)
{
    if (ok) { passed++; return; }
    failed++;
    Console.WriteLine("FAIL: " + what);
}
T Throws<T>(Action a, string what) where T : Exception
{
    try { a(); } catch (T e) { passed++; return e; }
    failed++;
    Console.WriteLine("FAIL (no " + typeof(T).Name + "): " + what);
    return null!;
}

// The image: Dan's real stock read when JEEP_STOCK_BIN points at it, else a stand-in built to the same rules.
string? stockPath = Environment.GetEnvironmentVariable("JEEP_STOCK_BIN");
bool real = !string.IsNullOrEmpty(stockPath) && File.Exists(stockPath);
byte[] rom;
if (real) rom = File.ReadAllBytes(stockPath!);
else
{
    rom = new byte[Pcm.FlashSize];
    var rnd = new Random(1997);
    rnd.NextBytes(rom.AsSpan(0, 0x30000));
    Array.Fill(rom, (byte)0xFF, 0x30000, 0x10000);
    new byte[] { 0x56, 0x04, 0x15, 0x19 }.CopyTo(rom, Pcm.PartNumberAddr);
    int s = 0;
    for (int i = 0; i < ImageCheck.ChecksumEnd; i++) s = (s + rom[i]) & 0xFF;
    rom[0x2B3FF] = (byte)(rom[0x2B3FF] + 0x19 - s);
}
Console.WriteLine(real ? "image: real stock file" : "image: stand-in (set JEEP_STOCK_BIN for the real one)");

// --- image checks
{
    ImageCheck c = ImageCheck.Of(rom);
    Check(c.SizeOk, "size");
    Check(c.PartNumber == "56041519" && c.PartIsBcd, "part number " + c.PartNumber);
    Check(c.ChecksumOk && c.SumTarget == 0x19, $"checksum sum {c.Sum8:X2} target {c.SumTarget:X2}");
    Check(c.Bank3Blank, "bank 3 blank");
    Check(c.ChecksumRuleKnown, "rule known for stock part");
    if (real) Check(c.IsStock, "stock SHA-256, got " + c.Sha256);
    byte[] bad = (byte[])rom.Clone();
    bad[0x286B] ^= 1;
    ImageCheck b = ImageCheck.Of(bad);
    Check(!b.ChecksumOk && !b.IsStock, "edited byte fails checksum and SHA");
    var (n, first) = ImageCheck.Diff(rom, bad);
    Check(n == 1 && first.Count == 1 && first[0] == 0x286B, "diff finds the one byte");
    Check(!ImageCheck.Of(new byte[100]).SizeOk, "short file refused");
    ImageCheck.PartText(new byte[] { 0x5A, 0, 0, 0 }, out bool bcd);
    Check(!bcd, "non-BCD part flagged");
}

Pcm Link(SimCable sim, out SciChannel sci, List<string>? trace = null)
{
    sci = new SciChannel(sim);
    if (trace != null) sci.Trace = trace.Add;
    sci.Open();
    return new Pcm(sci);
}

// --- connect order and settings
{
    var sim = new SimCable(rom);
    var trace = new List<string>();
    Pcm pcm = Link(sim, out SciChannel sci, trace);
    Check(string.Join(";", sim.Calls) == "Open;Connect p=7 f=0 baud=7813;Filter", "call order: " + string.Join(";", sim.Calls));
    Check(Math.Abs(sci.BatteryVolts() - 12.6) < 0.001, "battery volts");
    byte[] part = pcm.LinkTest();
    Check(pcm.Shape == AnswerShape.Echo, "echo shape, got " + pcm.Shape);
    Check(ImageCheck.PartText(part, out _) == "56041519", "part via link test");
    Check(pcm.ReadByte(0x2742) == 0x19, "read one byte");
    Check(trace.Any(t => t.StartsWith("TX 26 00 27 3F | RX 26 00 27 3F 56")), "trace line");
    sci.Dispose();
    Check(sim.Calls[^2] == "Disconnect" && sim.Calls[^1] == "Close", "closes channel then cable");
}
{
    var sim = new SimCable(rom) { Reject7813 = true };
    Link(sim, out SciChannel sci);
    Check(sci.Baud == 7812, "falls back to 7812");
}

// --- answer shapes
foreach (var (name, setup, want) in new (string, Action<SimCable>, AnswerShape)[]
{
    ("tx notes + one message per byte", s => { s.TxNotes = true; s.OneMessagePerByte = true; }, AnswerShape.Echo),
    ("address-only echo", s => s.EchoCommand = false, AnswerShape.AddressOnly),
    ("byte by byte", s => s.NeedsByteByByte = true, AnswerShape.ByteByByte),
})
{
    var sim = new SimCable(rom);
    setup(sim);
    Pcm pcm = Link(sim, out _);
    byte[] part = pcm.LinkTest();
    Check(pcm.Shape == want, $"{name}: shape {pcm.Shape}");
    Check(part[3] == 0x19 && pcm.ReadByte(0x10000) == rom[0x10000], name + ": values");
}
{
    var sim = new SimCable(rom) { Echo = false };   // bare value, no address: must be refused
    Pcm pcm = Link(sim, out _);
    var e = Throws<LinkException>(() => pcm.LinkTest(), "bare value refused");
    Check(e != null && e.Message.Contains("repeats the address"), "bare value message");
    Throws<InvalidOperationException>(() => pcm.ReadByte(0), "read before link test");
}
{
    var sim = new SimCable(rom) { Answering = false };
    Pcm pcm = Link(sim, out _);
    var e = Throws<LinkException>(() => pcm.LinkTest(), "silent computer");
    Check(e != null && e.Message.Contains("did not answer"), "silent message");
}

// --- retries and wrong echoes
{
    var sim = new SimCable(rom);
    Pcm pcm = Link(sim, out _);
    pcm.LinkTest();
    sim.DropAnswers = 2;
    Check(pcm.ReadByte(0x1234) == rom[0x1234], "third try succeeds");
    sim.DropAnswers = 3;
    Throws<LinkException>(() => pcm.ReadByte(0x1234), "three misses fail");
    sim.WrongAddressFrom = 0;
    Throws<LinkException>(() => pcm.ReadByte(0x1234), "wrong address echo is never accepted");
    Throws<ArgumentOutOfRangeException>(() => pcm.ReadByte(0x40000), "address past the end");
}

// --- full read, resume, verify
string dir = Path.Combine(Path.GetTempPath(), "jeepflasher-test-" + Environment.ProcessId);
Directory.CreateDirectory(dir);
try
{
    string outPath = Path.Combine(dir, "read.bin");
    var sim = new SimCable(rom);
    Pcm pcm = Link(sim, out _);
    pcm.LinkTest();
    var job = new ReadJob(pcm, outPath);
    using var stop = new CancellationTokenSource();
    Throws<OperationCanceledException>(() => job.Run(done => { if (done >= 0x8000) stop.Cancel(); }, stop.Token), "cancel mid-read");
    Check(job.Saved() == 0x8000 && !File.Exists(outPath), "part file kept, no final file yet");

    // Resume on a different computer is refused.
    byte[] other = (byte[])rom.Clone();
    other[0x7FFF] ^= 0x55;
    Pcm pcm2 = Link(new SimCable(other), out _);
    pcm2.LinkTest();
    var e = Throws<LinkException>(() => new ReadJob(pcm2, outPath).Run(null, default), "resume on other computer");
    Check(e != null && e.Message.Contains("does not match"), "resume mismatch message");
    Check(new ReadJob(pcm2, outPath).Saved() == 0x8000, "part file untouched by refused resume");

    int before = sim.Requests;
    byte[] img = job.Run(null, default);
    Check(sim.Requests - before == Pcm.FlashSize - 0x8000 + 16, "resume read only the rest plus the overlap");
    Check(img.AsSpan().SequenceEqual(rom), "image equals the computer's flash");
    Check(File.Exists(outPath) && !File.Exists(job.PartPath), "final file written, part file gone");
    Check(File.ReadAllBytes(outPath).AsSpan().SequenceEqual(rom), "file on disk equals the flash");
    Check(sim.MaxAddrSeen == Pcm.FlashSize - 1, "never asked past the end");
    ImageCheck c = ImageCheck.Of(img);
    Check(c.ChecksumOk, "read passes checksum");
    if (real) Check(c.IsStock, "read matches the stock SHA-256");

    // A flaky line: every 1000th answer dropped still gives a perfect image.
    var flaky = new SimCable(rom);
    Pcm pf = Link(flaky, out SciChannel sf);
    pf.LinkTest();
    int count = 0;
    sf.Trace = _ => { if (++count % 1000 == 0) flaky.DropAnswers = 1; };
    byte[] img2 = new ReadJob(pf, Path.Combine(dir, "flaky.bin")).Run(null, default);
    Check(img2.AsSpan().SequenceEqual(rom), "flaky line still reads true");
}
finally { Directory.Delete(dir, true); }

// =======================================================================================
//  WRITE SIDE
// =======================================================================================

// A good image to write: the stock rom passes the checksum and reads as part 56041519.
byte[] good = (byte[])rom.Clone();
const string Part = "56041519";

ProgProtocol Confirmed()
{
    var p = new ProgProtocol { Kernel = new byte[512] };
    p.BootstrapConfirmed = p.SeedKeyConfirmed = p.KernelConfirmed = p.WorkersConfirmed = true;
    return p;
}

var baseReady = new WriteReadiness
{
    Image = good, ConnectedPart = Part, BackupVerified = true, BackupPart = Part,
    BatteryVolts = 12.6, OperatorConfirmed = true, RealCable = false, Protocol = new ProgProtocol(),
};

// --- the gate
{
    Check(WriteGate.CanWrite(baseReady), "a complete sim request is allowed");

    Check(Blocked(baseReady with { BackupVerified = false }, "backup"), "no backup blocks");
    Check(Blocked(baseReady with { BackupPart = "56040000" }, "backup is of part"), "backup of the wrong computer blocks");
    Check(Blocked(baseReady with { ConnectedPart = "56040000" }, "image is for part"), "part mismatch blocks");
    Check(Blocked(baseReady with { BatteryVolts = 11.0 }, "Battery"), "low battery blocks");
    Check(Blocked(baseReady with { OperatorConfirmed = false }, "go-ahead"), "no go-ahead blocks");

    byte[] badImg = (byte[])good.Clone();
    badImg[0x286B] ^= 0x01;   // a changed code byte with the checksum left wrong
    Check(Blocked(baseReady with { Image = badImg }, "checksum"), "checksum failure blocks");
    Check(Blocked(baseReady with { Image = new byte[100] }, "bytes, not"), "wrong-size image blocks");

    // Real cable: unconfirmed values block, and confirming them clears that one blocker.
    Check(Blocked(baseReady with { RealCable = true }, "unconfirmed for 56041519AE"), "real cable with guesses is blocked");
    Check(WriteGate.CanWrite(baseReady with { RealCable = true, Protocol = Confirmed() }),
        "real cable allowed only once every value is confirmed");
}

string wdir = Path.Combine(Path.GetTempPath(), "jeepflasher-wtest-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(wdir);
try
{
    var proto = new ProgProtocol();   // flags false: fine for the sim programmer, which never claims to be real

    // --- WriteJob end to end against the sim computer
    {
        byte[] flash = new byte[Pcm.FlashSize];   // starts as a different image (all zero)
        var sp = new SimProgrammer(flash, proto);
        string journal = Path.Combine(wdir, "a.journal");
        var job = new WriteJob(sp, proto, good, journal);
        int last = -1;
        job.Run(() => true, (_, _) => { }, d => last = d, default);
        Check(sp.Entered && sp.Erased, "sim entered and erased");
        Check(flash.AsSpan().SequenceEqual(good), "the computer now holds the image");
        Check(last == Pcm.FlashSize, "progress reached 100%");
        Check(!File.Exists(journal), "journal cleared after a verified write");
    }

    // --- interruption then resume
    {
        byte[] flash = new byte[Pcm.FlashSize];
        string journal = Path.Combine(wdir, "b.journal");
        var sp1 = new SimProgrammer(flash, proto) { FailWriteAfterBlocks = 300 };
        var job1 = new WriteJob(sp1, proto, good, journal);
        Throws<ProgrammerException>(() => job1.Run(() => true, (_, _) => { }, _ => { }, default), "write interrupted");
        int done = new WriteJob(sp1, proto, good, journal).Resumable();
        Check(done == 300 * sp1.BlockSize, $"journal remembers {done} bytes burned");

        var sp2 = new SimProgrammer(flash, proto) { Erased = true };   // the flash is still physically erased
        new WriteJob(sp2, proto, good, journal).Run(() => true, (_, _) => { }, _ => { }, default);
        Check(flash.AsSpan().SequenceEqual(good), "resumed write finishes the image");
        Check(!File.Exists(journal), "journal cleared after the resumed write verifies");
    }

    // --- read-back catches a bad byte
    {
        byte[] flash = new byte[Pcm.FlashSize];
        var sp = new SimProgrammer(flash, proto) { CorruptAt = 0x1234 };
        var e = Throws<ProgrammerException>(
            () => new WriteJob(sp, proto, good, Path.Combine(wdir, "c.journal")).Run(() => true, (_, _) => { }, _ => { }, default),
            "read-back mismatch throws");
        Check(e != null && e.Message.Contains("Read-back DIFFERS"), "the mismatch is reported");
    }

    // --- the real transport (SciProgrammer) driven byte for byte through the wire protocol
    {
        var pc = Confirmed();
        byte[] flash = new byte[Pcm.FlashSize];
        var cable = new ProgCable(flash, pc);
        var sci = new SciChannel(cable);
        sci.Open();
        var prog = new SciProgrammer(sci, pc);
        new WriteJob(prog, pc, good, Path.Combine(wdir, "d.journal")).Run(() => true, (_, _) => { }, _ => { }, default);
        Check(flash.AsSpan().SequenceEqual(good), "real transport writes the image over the wire");
        Check(cable.Events.Contains($"volts {pc.BootstrapMillivolts} pin 6"), "put bootstrap voltage on pin 6");
        Check(cable.Events.Contains("reconnect 62500"), "reconnected at the bootstrap baud");
        Check(cable.Events.Contains($"volts {pc.FlashMillivolts} pin 6"), "raised to flash voltage");
        Check(cable.Events.Contains("volts off"), "voltage removed");
    }

    // --- SciProgrammer refuses a real write while any value is a guess
    {
        var pc = new ProgProtocol { Kernel = new byte[16] };   // flags false
        var cable = new ProgCable(new byte[Pcm.FlashSize], pc);
        var sci = new SciChannel(cable);
        sci.Open();
        var prog = new SciProgrammer(sci, pc);
        var e = Throws<ProgrammerException>(() => prog.Enter(() => true, (_, _) => { }), "unconfirmed real write refused");
        Check(e != null && e.Message.Contains("not yet confirmed"), "refusal names the unconfirmed values");
        Check(cable.Events.Count == 0, "nothing was sent to the cable");
    }
}
finally { Directory.Delete(wdir, true); }

Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

// local helper for the write tests
bool Blocked(WriteReadiness r, string needle) =>
    WriteGate.Blockers(r).Any(x => x.Contains(needle, StringComparison.OrdinalIgnoreCase));
