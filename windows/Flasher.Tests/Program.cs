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
    sci = new SciChannel(sim) { NowMs = () => sim.Ms, Pause = ms => sim.Ms += ms };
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
    Check(e != null && e.Message.Contains("not cleanly enough"), "bare value message");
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

// --- a cut-off request never turns into another command (SimCable throws on anything but 26 and idle 00s)
for (int cut = 1; cut <= 3; cut++)
{
    var sim = new SimCable(rom);
    Pcm pcm = Link(sim, out _);
    sim.Write(0, 7, new byte[] { 0x26, 0x02, 0x28 }.Take(cut).ToArray(), 0, 0);   // 28 would be a memory write if it came first
    byte[] part = pcm.LinkTest();
    Check(ImageCheck.PartText(part, out _) == "56041519", $"link test recovers a request cut after {cut} byte(s)");
}

// --- speed test, trouble and reconnect on a slow cable
Dictionary<uint, uint> Standard() => new() { [J2534.T1_MAX] = 20, [J2534.T2_MAX] = 100, [J2534.T3_MAX] = 50, [J2534.T4_MAX] = 20, [J2534.T5_MAX] = 100 };
SimCable SlowCable(uint needsT1 = 0)
{
    var s = new SimCable(rom) { Slow = true, NeedsT1 = needsT1 };
    foreach (var t in Standard()) s.Timers[t.Key] = t.Value;
    return s;
}
for (int a = 0; a < 256; a++) Check(SpeedTest.Address(a) >> 8 < 16 && (SpeedTest.Address(a) & 255) < 16, "speed test address bytes are never commands");
Check(Enumerable.Range(0, 256).Select(SpeedTest.Address).Distinct().Count() == 256, "256 different test addresses");
{
    var sim = SlowCable();
    Pcm pcm = Link(sim, out SciChannel sci);
    pcm.LinkTest();
    var lines = new List<string>();
    var test = new SpeedTest(pcm, null, lines.Add);
    List<ReadMethod> m = test.Run(default);
    Check(test.Results[0].MsPerByte > 400 && m[0].QuickSend && m[0].Timers!.Values.All(v => v == 2), "finds the fastest: " + m[0].Name);
    Check(m[^1] == ReadMethod.AsBefore && sim.Timers.Values.All(v => v == 2), "old way kept as the last resort, winner left active");
    Check(test.Results[^1].Bytes == 256 && test.Results[^1].Correct, "winner confirmed on 256 bytes");
}
{
    var sim = SlowCable(needsT1: 8);
    Pcm pcm = Link(sim, out SciChannel sci);
    pcm.LinkTest();
    var test = new SpeedTest(pcm, rom, _ => { });
    List<ReadMethod> m = test.Run(default);
    Check(m[0].Timers![J2534.T1_MAX] == 10 && m[0].Timers![J2534.T5_MAX] == 2, "backs T1 off alone when it is needed");
    Check(test.Results.Any(r => !r.Correct), "the failed setting is reported");
    Check(m.All(x => x.Timers == null || x.Timers.GetValueOrDefault(J2534.T1_MAX, 20u) >= 8), "a failed setting is never kept");
}
{
    var sim = new SimCable(rom) { Slow = true };   // a cable that does not report its timers
    Pcm pcm = Link(sim, out _);
    pcm.LinkTest();
    Check(new SpeedTest(pcm, null, _ => { }).Run(default)[0].QuickSend, "works without timer support");
}
{
    var sim = new SimCable(rom) { FlipEvery = 7, Slow = true };
    Pcm pcm = Link(sim, out _);
    pcm.LinkTest();
    List<ReadMethod> m = new SpeedTest(pcm, null, _ => { }).Run(default);
    Check(m.All(x => !x.QuickSend), "a method that returns wrong values is refused");
}
// The first real run: the usual way missed its third answer. The test must go on, and the link test must not settle for byte by byte.
foreach (bool blockingOnly in new[] { false, true })
{
    var sim = SlowCable();
    sim.MissEvery = blockingOnly ? 5 : 40;
    sim.MissOnlyBlocking = blockingOnly;
    Pcm pcm = Link(sim, out _);
    pcm.LinkTest();
    Check(pcm.Shape == AnswerShape.Echo, "one missed answer does not demote the link: " + pcm.Shape);
    var test = new SpeedTest(pcm, null, _ => { });
    List<ReadMethod> m = test.Run(default);
    Check(test.Results.Count > 4 && test.Results[0].Misses > 0 && m[0].QuickSend, $"speed test goes on after misses: {test.Results.Count} methods, {m[0].Name}");
    Check(test.Results[0].Correct == !blockingOnly, "a usual way that keeps missing is reported as failed");
}
// A laptop that hangs for up to 2.4 s in any call, with answers in two pieces, as on 2026-12-25: late is not wrong.
{
    var sim = SlowCable();
    sim.SplitAnswers = true;
    var rnd = new Random(1);
    sim.StallMs = () => rnd.Next(4) == 0 ? rnd.Next(2400) : 0;
    var trace = new List<string>();
    Pcm pcm = Link(sim, out SciChannel sci, trace);
    pcm.LinkTest();
    for (int a = 0; a < 3000; a++) if (pcm.ReadByte(a * 87) != rom[a * 87]) { Check(false, "wrong value on a hanging laptop"); break; }
    Check(pcm.Retries == 0 && pcm.LostEchoes == 0, $"late answers are not thrown away ({pcm.Retries} repeats)");
    Check(trace.All(t => !t.StartsWith("TX") || t.StartsWith("TX 26 ") && t.IndexOf('|') == 15 || t.StartsWith("TX 00 00 00 |")), "requests are only ever sent whole");
}
// A half request left in the computer is given time to expire before anything is sent.
{
    var sim = SlowCable();
    Pcm pcm = Link(sim, out _);
    sim.Write(0, 7, new byte[] { 0x26, 0x00 }, 0, 0);
    double t = sim.Ms;
    pcm.Resync();
    Check(sim.Ms - t >= 2000 && sim.Zeros == 1, "silence first, then the zeros");
}
// A setting that cuts requests short is dropped at the first one, also in the middle of a read.
{
    var sim = SlowCable(needsT1: 8);
    Pcm pcm = Link(sim, out _);
    pcm.LinkTest();
    var test = new SpeedTest(pcm, rom, _ => { });
    test.Run(default);
    Check(test.Results.Where(r => !r.Correct).All(r => r.Bytes == 0 && r.Misses == 1), "one cut request ends a method's test");
}
string sdir = Path.Combine(Path.GetTempPath(), "jeepflasher-stest-" + Guid.NewGuid().ToString("N"));
try
{
    string old = Path.Combine(sdir, "JeepFlasher (1)"), now = Path.Combine(sdir, "JeepFlasher 0.4");
    Directory.CreateDirectory(Path.Combine(old, "JeepFlasher"));
    Directory.CreateDirectory(now);
    string save = SaveFolder.Choose("", now);
    Check(save == Path.Combine(now, "JeepFlasher"), "no Documents folder: beside the program, got " + save);
    Check(SaveFolder.Choose(sdir, now) == Path.Combine(sdir, "JeepFlasher"), "Documents folder used when there is one");
    Check(SaveFolder.FindPart(save, now, Array.Empty<string>(), "pcm-56041519-read") == null, "nothing to continue");
    string part = Path.Combine(old, "JeepFlasher", "pcm-56041519-read.bin.part");
    File.WriteAllBytes(part, new byte[9216]);
    Check(SaveFolder.FindPart(save, now + Path.DirectorySeparatorChar, Array.Empty<string>(), "pcm-56041519-read") == part, "finds the unfinished read beside an older program");
}
finally { Directory.Delete(sdir, true); }
string rdir = Path.Combine(Path.GetTempPath(), "jeepflasher-rtest-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(rdir);
try
{
    LinkSession Session(SimCable sim, List<string> log)
    {
        var s = new LinkSession(() => sim, J2534.SCI_A_ENGINE, log.Add) { Setup = c => { c.NowMs = () => sim.Ms; c.Pause = ms => sim.Ms += ms; } };
        s.Wait = (ms, _) => { sim.Ms += ms; if (sim.Ms > 60000) sim.PlugIn(); };
        return s;
    }
    var quick = new[] { new ReadMethod("Quick send", QuickSend: true).With("Quick send", new[] { new KeyValuePair<uint, uint>(J2534.T2_MAX, 5) }), ReadMethod.AsBefore };

    // Resume a .part from the old build, lose the cable in the middle of a request, carry on, end with a true image.
    {
        var sim = SlowCable();
        var log = new List<string>();
        LinkSession s = Session(sim, log);
        string path = Path.Combine(rdir, "a.bin");
        File.WriteAllBytes(path + ".part", rom.AsSpan(0, 9216).ToArray());
        Pcm pcm = s.Connect();
        s.Channel!.Trace = null;
        sim.UnplugAfter = sim.Requests + 5000;
        var stats = new ReadStats();
        var job = new ReadJob(pcm, path) { Stats = stats, Reference = rom, Methods = quick, Recover = c => s.Reconnect(c, stats), Log = log.Add };
        byte[] img = job.Run(null, default);
        Check(img.AsSpan().SequenceEqual(rom) && File.ReadAllBytes(path).AsSpan().SequenceEqual(rom), "true image after a pulled cable");
        s.Channel!.Use(ReadMethod.AsBefore);
        Check(sim.Timers[J2534.T2_MAX] == 100, "normal cable timers are restored after a reconnect");
        Check(stats.StartedAt == 9216 && stats.Reconnects == 1, $"resumed at 9216, reconnected {stats.Reconnects}x");
        Check(stats.Compared == Pcm.FlashSize && stats.Differences == 0, $"all bytes compared: {stats.Compared}, {stats.Differences}");
        Check(stats.Done == Pcm.FlashSize && stats.Millivolts == 12600, "live numbers");
        Check(log.Any(l => l.StartsWith("timing to")), "timing lines");
    }
    // A method that goes bad during the read: misreads are caught against the backup file and a slower method takes over.
    {
        var sim = SlowCable();
        var log = new List<string>();
        Pcm pcm = Session(sim, log).Connect();
        pcm.Channel.Trace = null;
        sim.FlipEvery = 1501;
        var stats = new ReadStats();
        byte[] img = new ReadJob(pcm, Path.Combine(rdir, "b.bin")) { Stats = stats, Reference = rom, Methods = quick, Log = log.Add }.Run(null, default);
        Check(img.AsSpan().SequenceEqual(rom), "misreads do not reach the file");
        Check(stats.Misreads == 1 && stats.MethodName == "As before", $"fell back after a misread ({stats.Misreads}, {stats.MethodName})");
    }
    // The backup file is only compared: a true difference stays as the computer has it.
    {
        byte[] old = (byte[])rom.Clone();
        old[0x286B] ^= 1; old[0x100] ^= 1;
        Pcm pcm = Session(SlowCable(), new()).Connect();
        pcm.Channel.Trace = null;
        var stats = new ReadStats();
        byte[] img = new ReadJob(pcm, Path.Combine(rdir, "c.bin")) { Stats = stats, Reference = old, Methods = quick }.Run(null, default);
        Check(img.AsSpan().SequenceEqual(rom) && stats.Differences == 2 && stats.Misreads == 0, $"true differences are reported, not copied ({stats.Differences})");
    }
    // Unattended: a low battery stops the read with everything saved; one low reading does not.
    {
        var sim = SlowCable();
        var log = new List<string>();
        LinkSession s = Session(sim, log);
        Pcm pcm = s.Connect();
        pcm.Channel.Trace = null;
        string path = Path.Combine(rdir, "low.bin");
        ReadJob Job(Pcm p) => new(p, path) { Methods = quick, VoltsEvery = 0, Recover = c => s.Reconnect(c), Log = log.Add };
        var e = Throws<LowBatteryException>(() => Job(pcm).Run(d => sim.Millivolts = d is 4096 or >= 8192 ? 11900u : 12400u, default), "low battery stops the read");
        Check(new FileInfo(path + ".part").Length == 8192 + 3 * 256 && e != null && e.Message.Contains("11.9 V"), $"saved up to the stop: {new FileInfo(path + ".part").Length}");
        Check(File.ReadAllBytes(path + ".part").AsSpan().SequenceEqual(rom.AsSpan(0, 8192 + 3 * 256)), "saved bytes are true");
        sim.Millivolts = 12600;
        Check(Job(pcm).Run(null, default).AsSpan().SequenceEqual(rom), "goes on after charging");
    }
    // Unattended: a link that keeps dropping stops after 10 new connections. A reply without the 26 stops at once.
    {
        var sim = SlowCable();
        LinkSession s = Session(sim, new());
        Pcm pcm = s.Connect();
        pcm.Channel.Trace = null;
        var stats = new ReadStats();
        var job = new ReadJob(pcm, Path.Combine(rdir, "drop.bin")) { Stats = stats, Methods = quick, Recover = c => { sim.PlugIn(); return s.Reconnect(c); } };
        Throws<PassThruException>(() => job.Run(_ => sim.UnplugAfter = sim.Requests + 100, default), "a link that keeps dropping stops the read");
        Check(stats.Reconnects == ReadJob.MaxReconnects, $"after {stats.Reconnects} new connections");

        sim = SlowCable();
        s = Session(sim, new());
        pcm = s.Connect();
        pcm.Channel.Trace = null;
        int before = 0;
        stats = new ReadStats();
        job = new ReadJob(pcm, Path.Combine(rdir, "no26.bin")) { Stats = stats, Methods = quick, Recover = c => s.Reconnect(c) };
        Throws<KeyCycleException>(() => job.Run(d => { if (d == 1024) { sim.EchoCommand = false; before = sim.Requests; } }, default), "a reply without the 26 stops the read");
        Check(sim.Requests == before + 1 && stats.Reconnects == 0, "and nothing more is sent");
    }
    // Another computer after the cable came back.
    {
        byte[] swapped = (byte[])rom.Clone();
        swapped[Pcm.PartNumberAddr + 1] ^= 0x11;
        var first = SlowCable();
        var second = new SimCable(swapped);
        bool lost = false;
        var s = new LinkSession(() => lost ? second : first, J2534.SCI_A_ENGINE, _ => { }) { Wait = (_, _) => lost = true };
        s.Setup = c => { c.NowMs = () => lost ? second.Ms : first.Ms; c.Pause = _ => { }; };
        Pcm pcm = s.Connect();
        s.Channel!.Trace = null;
        first.UnplugAfter = first.Requests + 100;
        Throws<WrongComputerException>(() => new ReadJob(pcm, Path.Combine(rdir, "d.bin")) { Methods = quick, Recover = c => s.Reconnect(c) }.Run(null, default), "a swapped computer stops the read");
    }
    // The results screen fits and says the right thing.
    {
        var r = new RunResult { Part = "56041519", Done = Pcm.FlashSize, Check = ImageCheck.Of(rom), Compared = Pcm.FlashSize, Used = "Quick send", Elapsed = TimeSpan.FromHours(26) };
        r.Speeds.Add(new MethodResult(quick[0], true, 25.4, 48, ""));
        r.Speeds.Add(new MethodResult(quick[1], false, 25.4, 3, "no valid answer at byte 4"));
        Check(r.Headline.StartsWith("GOOD READ") && r.Body().Contains("26:00:00") && r.Body().Contains("> Quick send") && r.Body().Contains("FAIL"), "results text:\n" + r.Body());
        r.Differences = 3;
        Check(real || r.Headline.Contains("NOT VERIFIED"), "differences are not called good");
    }
}
finally { Directory.Delete(rdir, true); }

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

// --- JtecKeys: the Level-3 math, against hand-computed values
{
    byte[] k = JtecKeys.Level3(new byte[] { 0x3A, 0x71 });
    Check(k.Length == 2 && k[0] == 0xAF && k[1] == 0x7E, $"L3(3A71) = {SciChannel.Hex(k)} (want AF 7E)");
    byte[] k1 = JtecKeys.Level1(new byte[] { 0x10, 0x00 });   // (0x1000<<2)+0x9018 = 0xD018
    Check(k1[0] == 0xD0 && k1[1] == 0x18, $"L1(1000) = {SciChannel.Hex(k1)} (want D0 18)");
}

// --- Probe A: the flash-safe bootstrap + unlock probe
ProbeTiming fast = new() { KeyOnWaitMs = 300, HelloMs = 300, StepMs = 100 };
ProbeA MakeProbe(BootstrapSimCable cable, out SciChannel sci)
{
    sci = new SciChannel(cable) { NowMs = () => cable.Ms, Pause = ms => cable.Ms += ms };
    return new ProbeA(sci, new ProgProtocol(), JtecKeys.Level3, fast);
}
{
    // Happy path: bootstrap, handshake, seed, key accepted.
    var cable = new BootstrapSimCable();
    var probe = MakeProbe(cable, out _);
    ProbeResult r = probe.Run(() => true, _ => { });
    Check(r.BootstrapEntered, "probe: entered bootstrap");
    Check(r.HandshakeOk, "probe: handshake ok");
    Check(r.SeedOk && r.SeedRx.Length == 2, "probe: got a 2-byte seed");
    Check(r.KeyAccepted, "probe: key accepted");
    Check(r.KeyTx.Length == 2 && r.KeyTx[0] == 0xAF && r.KeyTx[1] == 0x7E, "probe: computed the right key");
    Check(cable.KeySubmissions == 1, "probe: key submitted exactly once");
    // Voltage was only ever the bootstrap entry level, never the 20 V flash level, and it ended off.
    Check(cable.VoltageHistory.All(v => v == 0 || v == new ProgProtocol().BootstrapMillivolts), "probe: only ever bootstrap voltage, never flash voltage");
    Check(cable.LastSetMv == J2534.VOLTAGE_OFF, "probe: last voltage command was OFF");
    Check(r.FinalVoltageMv == 0, "probe: readback confirms voltage off at the end");
    Check(r.VoltageOffConfirmedMv == 0, "probe: voltage dropped and confirmed before talking to the loader");
}
{
    // Refused key: seed comes back but the PCM rejects our key. One attempt only, voltage still ends off.
    var cable = new BootstrapSimCable { AcceptKey = false };
    var probe = MakeProbe(cable, out _);
    ProbeResult r = probe.Run(() => true, _ => { });
    Check(r.SeedOk && !r.KeyAccepted, "probe: refused key reported as not accepted");
    Check(cable.KeySubmissions == 1, "probe: refused key still submitted only once (no hammering -> no lockout)");
    Check(cable.LastSetMv == J2534.VOLTAGE_OFF && r.FinalVoltageMv == 0, "probe: voltage off after a refused key");
    Check(r.Summary().Contains("did not accept"), "probe: summary explains the refusal");
}
{
    // No bootstrap entry (wrong entry conditions): voltage still dropped + confirmed, no further traffic.
    var cable = new BootstrapSimCable { EnterBootstrap = false };
    var probe = MakeProbe(cable, out _);
    ProbeResult r = probe.Run(() => true, _ => { });
    Check(!r.BootstrapEntered, "probe: no bootstrap entry detected");
    Check(cable.KeySubmissions == 0, "probe: no key sent when bootstrap was never entered");
    Check(cable.LastSetMv == J2534.VOLTAGE_OFF && r.FinalVoltageMv == 0, "probe: voltage off even when entry failed");
}
{
    // Operator cancels (never confirms key-on): voltage goes on then off, nothing else.
    var cable = new BootstrapSimCable();
    var probe = MakeProbe(cable, out _);
    ProbeResult r = probe.Run(() => false, _ => { });
    Check(!r.BootstrapEntered && cable.KeySubmissions == 0, "probe: cancel does nothing past entry voltage");
    Check(cable.LastSetMv == J2534.VOLTAGE_OFF, "probe: voltage dropped after cancel");
    Check(r.Summary().Contains("Cancelled"), "probe: summary says cancelled");
}

// --- Probe B (loader read-test), readback-verify + report file, and the guarded-write/recovery step
ProbeBTests.Run(Check);
VerifyReportTests.Run(Check);
WriteRecoveryTests.Run(Check);
WriteHardeningTests.Run(Check);
TwoLaneKernelTests.Run(Check);

Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

// local helper for the write tests
bool Blocked(WriteReadiness r, string needle) =>
    WriteGate.Blockers(r).Any(x => x.Contains(needle, StringComparison.OrdinalIgnoreCase));
