using JeepFlasher.Core;

namespace JeepFlasher.Tests;

/// <summary>
/// Tests for Probe B (test 2) against a simulated bootstrap PCM that also accepts the loader upload/run and then
/// serves our loader's read protocol from a backing image. The sim ASSUMES the loader works (it can't run real
/// CPU16); it tests Probe B's orchestration, the compare-to-backup logic, the lock-on-mismatch, and the safety
/// interlocks (voltage-off before upload, byte-for-byte echo, integrity, seed sanity, voltage clamp).
/// </summary>
public static class ProbeBTests
{
    private static readonly ProbeTiming Fast = new() { KeyOnWaitMs = 300, HelloMs = 300, StepMs = 100 };

    public static void Run(Action<bool, string> check)
    {
        // ---- happy path: unlock, upload, run, samples match ----
        {
            byte[] img = MakeImage();
            var cable = new LoaderSimCable(img);
            var sci = new SciChannel(cable) { NowMs = () => cable.Ms, Pause = ms => cable.Ms += ms };
            var probe = new ProbeB(sci, new ProgProtocol(), JtecKeys.Level3, Fast);
            int[] samples = { 0x00000, 0x00007, 0x12345, 0x3FFFF };
            ProbeBResult r = probe.Run(() => true, _ => { }, (byte[])img.Clone(), samples);
            check(r.UnlockOk, "ProbeB: unlock accepted");
            check(r.LoaderUploaded, "ProbeB: loader uploaded");
            check(r.LoaderRan, "ProbeB: loader ran");
            check(r.SampleReadOk, "ProbeB: all samples match the backup");
            check(cable.KeySubmissions == 1, "ProbeB: key submitted exactly once");
            check(cable.UploadedMatchesLoader(), "ProbeB: the bytes uploaded equal our read-only loader");
            check(r.FinalVoltageMv == 0, "ProbeB: voltage off at the end");
            check(cable.MaxVoltageSeen <= new ProgProtocol().BootstrapMillivolts, "ProbeB: never used flash voltage");
            check(cable.VoltageWhileRunning == 0, "ProbeB: loader ran with the programming voltage OFF");
            check(cable.UploadBaseAddr == (JtecLoader.LoadAddr & 0xFFFFF), "ProbeB: full 20-bit load address was sent");
        }
        // ---- a sample mismatch keeps the write lockable ----
        {
            byte[] img = MakeImage();
            byte[] backup = (byte[])img.Clone();
            backup[0x12345] ^= 0xFF;                       // backup differs from what the loader "reads"
            var cable = new LoaderSimCable(img);
            var sci = new SciChannel(cable) { NowMs = () => cable.Ms, Pause = ms => cable.Ms += ms };
            var probe = new ProbeB(sci, new ProgProtocol(), JtecKeys.Level3, Fast);
            ProbeBResult r = probe.Run(() => true, _ => { }, backup, new[] { 0x12345 });
            check(r.LoaderRan && !r.SampleReadOk, "ProbeB: mismatch reported, not a pass");
            check(r.FirstMismatchOffset == 0x12345, "ProbeB: mismatch offset is right");
            check(r.Summary().Contains("stays locked"), "ProbeB: summary says the write stays locked");
            check(r.FinalVoltageMv == 0, "ProbeB: voltage off after a mismatch");
        }
        // ---- refused key: stops at unlock, never uploads ----
        {
            byte[] img = MakeImage();
            var cable = new LoaderSimCable(img) { AcceptKey = false };
            var sci = new SciChannel(cable) { NowMs = () => cable.Ms, Pause = ms => cable.Ms += ms };
            var probe = new ProbeB(sci, new ProgProtocol(), JtecKeys.Level3, Fast);
            ProbeBResult r = probe.Run(() => true, _ => { }, (byte[])img.Clone(), new[] { 0 });
            check(!r.UnlockOk && !r.LoaderUploaded, "ProbeB: refused key -> no upload");
            check(cable.KeySubmissions == 1, "ProbeB: refused key still sent once only");
            check(r.FinalVoltageMv == 0, "ProbeB: voltage off after refusal");
        }
        // ---- fast full read returns the image and a measured rate ----
        {
            byte[] img = MakeImage();
            var cable = new LoaderSimCable(img);
            var sci = new SciChannel(cable) { NowMs = () => cable.Ms, Pause = ms => cable.Ms += ms };
            var probe = new ProbeB(sci, new ProgProtocol(), JtecKeys.Level3, Fast);
            int last = 0;
            FastReadResult fr = probe.FullReadFast(() => true, _ => { }, n => last = n);
            check(fr.Ok, "ProbeB: fast read ok");
            check(fr.Image.Length == Pcm.FlashSize && Same(fr.Image, img), "ProbeB: fast read returns the whole image");
            check(last == Pcm.FlashSize, "ProbeB: progress reached the end");
            check(fr.MsPerByte >= 0, "ProbeB: a byte rate was measured");
        }

        // ======== SAFETY INTERLOCKS (F1-F7) ========

        // F3: a corrupted echo of the upload aborts BEFORE the loader is ever run.
        {
            byte[] img = MakeImage();
            var cable = new LoaderSimCable(img) { CorruptEcho = true };
            var sci = new SciChannel(cable) { NowMs = () => cable.Ms, Pause = ms => cable.Ms += ms };
            var probe = new ProbeB(sci, new ProgProtocol(), JtecKeys.Level3, Fast);
            ProbeBResult r = probe.Run(() => true, _ => { }, (byte[])img.Clone(), new[] { 0 });
            check(r.UnlockOk && !r.LoaderUploaded && !r.LoaderRan, "ProbeB F3: echo mismatch -> abort before run");
            check(!cable.DidRun, "ProbeB F3: run command never sent after a bad echo");
            check(r.FinalVoltageMv == 0, "ProbeB F3: voltage off after echo-abort");
        }
        // F1/F2: the programming voltage still reading high -> refuse to upload or run.
        {
            byte[] img = MakeImage();
            var cable = new LoaderSimCable(img) { ForceReadbackMv = 5000 };   // meter says 5 V even after OFF
            var sci = new SciChannel(cable) { NowMs = () => cable.Ms, Pause = ms => cable.Ms += ms };
            var probe = new ProbeB(sci, new ProgProtocol(), JtecKeys.Level3, Fast);
            ProbeBResult r = probe.Run(() => true, _ => { }, (byte[])img.Clone(), new[] { 0 });
            check(r.UnlockOk && !r.LoaderUploaded && !r.LoaderRan, "ProbeB F1: high Vpp readback -> no upload/run");
            check(!cable.DidUpload && !cable.DidRun, "ProbeB F1: nothing uploaded while Vpp reads high");
            check(r.Note != null && r.Note.Contains("5.0 V"), "ProbeB F1: refusal names the measured voltage");
        }
        // F2: the meter can't be read at all -> refuse, and tell the operator to confirm with a meter.
        {
            byte[] img = MakeImage();
            var cable = new LoaderSimCable(img) { ReadProgThrowOnCall = 2 };  // 1st readback (unlock) ok, interlock throws
            var sci = new SciChannel(cable) { NowMs = () => cable.Ms, Pause = ms => cable.Ms += ms };
            var probe = new ProbeB(sci, new ProgProtocol(), JtecKeys.Level3, Fast);
            ProbeBResult r = probe.Run(() => true, _ => { }, (byte[])img.Clone(), new[] { 0 });
            check(r.UnlockOk && !r.LoaderUploaded && !r.LoaderRan, "ProbeB F2: unreadable meter -> no upload/run");
            check(r.Note != null && r.Note.Contains("meter"), "ProbeB F2: refusal tells operator to use a meter");
        }
        // F6: a seed that is just our request byte echoed back -> refuse to compute/send a key.
        {
            byte[] img = MakeImage();
            var cable = new LoaderSimCable(img) { Seed = new byte[] { 0x2C, 0x71 } };  // 0x2C == SeedRequest
            var sci = new SciChannel(cable) { NowMs = () => cable.Ms, Pause = ms => cable.Ms += ms };
            var probe = new ProbeB(sci, new ProgProtocol(), JtecKeys.Level3, Fast);
            ProbeBResult r = probe.Run(() => true, _ => { }, (byte[])img.Clone(), new[] { 0 });
            check(!r.UnlockOk && cable.KeySubmissions == 0, "ProbeB F6: echoed-request seed -> no key sent");
            check(r.FinalVoltageMv == 0, "ProbeB F6: voltage off after seed refusal");
        }
        // F6: a seed shorter than expected -> refuse, no key.
        {
            byte[] img = MakeImage();
            var cable = new LoaderSimCable(img) { ShortSeed = true };
            var sci = new SciChannel(cable) { NowMs = () => cable.Ms, Pause = ms => cable.Ms += ms };
            var probe = new ProbeB(sci, new ProgProtocol(), JtecKeys.Level3, Fast);
            ProbeBResult r = probe.Run(() => true, _ => { }, (byte[])img.Clone(), new[] { 0 });
            check(!r.UnlockOk && cable.KeySubmissions == 0, "ProbeB F6: short seed -> no key sent");
        }
        // F7: a bad (too-high) bootstrap voltage in the protocol is clamped on the line.
        {
            byte[] img = MakeImage();
            var cable = new LoaderSimCable(img);
            var sci = new SciChannel(cable) { NowMs = () => cable.Ms, Pause = ms => cable.Ms += ms };
            var probe = new ProbeB(sci, new ProgProtocol { BootstrapMillivolts = 20000 }, JtecKeys.Level3, Fast);
            ProbeBResult r = probe.Run(() => true, _ => { }, (byte[])img.Clone(), new[] { 0 });
            check(cable.MaxVoltageSeen <= 12500, "ProbeB F7: bootstrap voltage clamped to <= 12.5 V on the line");
            check(cable.MaxVoltageSeen == 12500, "ProbeB F7: clamp commanded exactly 12.5 V, not the 20 V asked");
            check(r.FinalVoltageMv == 0, "ProbeB F7: voltage off at the end");
        }

        // ======== LOADER INTEGRITY & READ-ONLY SCAN (F5) ========
        check(JtecLoader.HasNoFlashWrite(), "JtecLoader: HasNoFlashWrite passes (read-only)");
        check(JtecLoader.IntegrityOk(), "JtecLoader: IntegrityOk passes (bytes match the audited checksum)");
        check(JtecLoader.Code.Length == 118, "JtecLoader: expected length (118 bytes)");
        check(JtecLoader.RunSignal == 0x22, "JtecLoader: run-signal byte is 0x22");
        // F5 negative: the scan rejects an injected 28F010 bulk-erase sequence.
        check(!JtecLoader.HasNoFlashWrite(new byte[] { 0xF5, 0x0F, 0x20, 0x20, 0xA0, 0x37, 0x9E }),
            "JtecLoader F5: scan rejects an erase sequence (20 20 A0)");
        // F5 negative: the scan rejects a store that targets flash (staa $0000,z via the paged store opcode).
        {
            byte[] bad = (byte[])JtecLoader.Code.Clone();
            bad[^4] = 0x17; bad[^3] = 0x6A; bad[^2] = 0x00; bad[^1] = 0x00;   // staa $0000,z  (not SCDR, not scratch)
            check(!JtecLoader.HasNoFlashWrite(bad), "JtecLoader F5: scan rejects a store to a non-whitelisted address");
        }
        // F5 negative: a page0 store to a non-scratch offset is rejected.
        check(!JtecLoader.HasNoFlashWrite(new byte[] { 0x6A, 0x40 }),
            "JtecLoader F5: scan rejects a page0 store outside the RAM scratch");
    }

    private static byte[] MakeImage()
    {
        var img = new byte[Pcm.FlashSize];
        var rnd = new Random(2001);
        rnd.NextBytes(img);
        return img;
    }

    private static bool Same(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }
}

/// <summary>A bootstrap PCM sim that also accepts the loader upload/run and serves the loader read protocol.</summary>
sealed class LoaderSimCable : IPassThru
{
    private readonly byte[] _image;
    public LoaderSimCable(byte[] image) { _image = image; }

    public bool AcceptKey = true;
    public byte[] Seed = { 0x3A, 0x71 };
    public bool ShortSeed;                    // return fewer seed bytes than asked (F6)
    public bool CorruptEcho;                  // flip a byte of the echoed upload header (F3)
    public uint? ForceReadbackMv;             // meter reads this no matter the commanded voltage (F1)
    public int ReadProgThrowOnCall;           // nth ReadProgVoltage call throws (0 = never) (F2)

    public double Ms;
    public int KeySubmissions;
    public uint Mv;
    public uint MaxVoltageSeen;
    public uint VoltageWhileRunning = uint.MaxValue;   // Mv observed at the moment the loader starts running
    public bool DidUpload;                    // an upload header was accepted
    public bool DidRun;                       // a run command was accepted
    public int UploadBaseAddr = -1;           // the 20-bit address the loader was uploaded to
    private readonly List<byte> _uploaded = new();
    private int _uploadRemaining;
    private bool _running;
    private int _readProgCalls;

    private readonly Queue<PassThruMsg> _rx = new();

    public bool UploadedMatchesLoader()
    {
        if (_uploaded.Count != JtecLoader.Code.Length) return false;
        for (int i = 0; i < _uploaded.Count; i++) if (_uploaded[i] != JtecLoader.Code[i]) return false;
        return UploadBaseAddr == (JtecLoader.LoadAddr & 0xFFFFF);
    }

    public uint Open() => 1;
    public void Close(uint d) { }
    public uint Connect(uint d, uint pr, uint f, uint b) => 2;
    public void Disconnect(uint c) { }
    public uint StartPassAllFilter(uint c, uint pr) => 3;
    public void ClearRx(uint c) => _rx.Clear();
    public uint ReadVbatt(uint d) => 13100;

    public uint ReadProgVoltage(uint d)
    {
        _readProgCalls++;
        if (ReadProgThrowOnCall != 0 && _readProgCalls == ReadProgThrowOnCall)
            throw new IOException("sim: programming-voltage meter unavailable");
        return ForceReadbackMv ?? Mv;
    }

    public string Version(uint d) => "loader-sim 1.0";
    public uint? GetConfig(uint c, uint pr) => null;
    public void SetConfig(uint c, uint pr, uint v) { }
    public uint Reconnect(uint d, uint c, uint pr, uint f, uint b) => 2;

    public void SetProgrammingVoltage(uint d, uint pin, uint mv)
    {
        Mv = mv == J2534.VOLTAGE_OFF ? 0 : mv;
        if (Mv > MaxVoltageSeen) MaxVoltageSeen = Mv;
        if (Mv > 0) _rx.Enqueue(new PassThruMsg(new byte[] { 0x00 }, 0));   // hello on entry voltage
    }

    public void Write(uint c, uint protocol, byte[] data, uint tx, uint timeout)
    {
        if (data.Length == 0) return;
        if (_running)
        {
            // loader read protocol: bank, hi, lo, lenHi, lenLo -> stream len bytes
            int bank = data[0], addr = (data[1] << 8) | data[2], len = (data[3] << 8) | data[4];
            int baseOff = (bank << 16) | addr;
            var outb = new byte[len];
            for (int i = 0; i < len; i++) outb[i] = _image[baseOff + i];
            _rx.Enqueue(new PassThruMsg(outb, 0));
            return;
        }
        if (_uploadRemaining > 0)                                       // streamed loader bytes: echo + collect
        {
            foreach (byte b in data) _uploaded.Add(b);
            _uploadRemaining -= data.Length;
            _rx.Enqueue(new PassThruMsg((byte[])data.Clone(), 0));      // bootstrap echoes the bytes
            return;
        }
        byte cmd = data[0];
        if (cmd == 0x7F) _rx.Enqueue(One(0x06));                        // ping -> pong
        else if (cmd == 0x2C)                                           // seed request
        {
            if (ShortSeed) _rx.Enqueue(new PassThruMsg(new[] { Seed[0] }, 0));
            else _rx.Enqueue(new PassThruMsg((byte[])Seed.Clone(), 0));
        }
        else if (cmd == 0x2D)                                           // key submit
        {
            KeySubmissions++;
            byte[] want = JtecKeys.Level3(Seed);
            bool ok = AcceptKey && data.Length == 3 && data[1] == want[0] && data[2] == want[1];
            _rx.Enqueue(One(ok ? (byte)0x01 : (byte)0x15));
        }
        else if (cmd == 0x4C)                                           // upload preamble: 4C a2 a1 a0 lHi lLo
        {
            DidUpload = true;
            UploadBaseAddr = (data[1] << 16) | (data[2] << 8) | data[3];
            _uploadRemaining = (data[4] << 8) | data[5];
            _uploaded.Clear();
            var echo = (byte[])data.Clone();
            if (CorruptEcho) echo[^1] ^= 0xFF;                          // corrupt the echoed header (F3)
            _rx.Enqueue(new PassThruMsg(echo, 0));
        }
        else if (cmd == 0x47)                                           // run loader: 47 a2 a1 a0 -> echo + loader's 0x22
        {
            DidRun = true;
            _running = true;
            VoltageWhileRunning = Mv;
            _rx.Enqueue(new PassThruMsg(new byte[] { 0x47, data[1], data[2], data[3], JtecLoader.RunSignal }, 0));
        }
    }

    public PassThruMsg? Read(uint c, uint timeoutMs)
    {
        if (_rx.Count > 0) { Ms += 1; return _rx.Dequeue(); }
        Ms += timeoutMs;
        return null;
    }

    private static PassThruMsg One(byte b) => new(new[] { b }, 0);
}
