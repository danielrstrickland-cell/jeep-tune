using System.Diagnostics;

namespace JeepFlasher.Core;

/// <summary>Live numbers of a run. The worker writes them; the screen looks at them about once a second.</summary>
public sealed class ReadStats
{
    public volatile string Doing = "Starting";
    public volatile string MethodName = "";
    public volatile int Done, StartedAt, Retries, Reconnects, Misreads, Differences;
    /// <summary>Bytes compared with the chosen backup file so far; -1 when no file was chosen.</summary>
    public volatile int Compared = -1;
    public volatile int Millivolts;
    private long _lastGood = Stopwatch.GetTimestamp();
    public void Good() => Interlocked.Exchange(ref _lastGood, Stopwatch.GetTimestamp());
    public double SecondsSinceGood => (Stopwatch.GetTimestamp() - Interlocked.Read(ref _lastGood)) / (double)Stopwatch.Frequency;
}

/// <summary>
/// Reads all 256 KB into a file. Progress is kept in "name.part", so a dropped cable or a closed laptop lid
/// picks up where it stopped. The finished file only gets its real name when every byte is in.
/// Every saved byte comes from the engine computer; a backup file is only compared, never copied from.
/// </summary>
public sealed class ReadJob(Pcm pcm, string path)
{
    public const int Chunk = 256;
    private const int Overlap = 16;
    private const int TimingEvery = 2048;     // one timing line per 2 KB: about 128 lines for a whole read
    public const int TroubleLimit = 12;      // repeats within one timing block before a slower method is used; one misread is enough

    /// <summary>Below this the read saves and stops, as the dongle app does. Three readings in a row, about 30 seconds.</summary>
    public const double StopVolts = 12.0;
    /// <summary>Connections made again in one run before it stops: a link that keeps dropping needs a person.</summary>
    public const int MaxReconnects = 10;

    private int _low;
    private Pcm _pcm = pcm;
    private int _method, _retriesSeen, _lostSeen, _trouble;

    public ReadStats Stats { get; init; } = new();
    /// <summary>The dongle backup to compare with while reading, or null.</summary>
    public byte[]? Reference { get; init; }
    /// <summary>Read methods that passed the speed test, fastest first.</summary>
    public IReadOnlyList<ReadMethod> Methods { get; init; } = new[] { ReadMethod.AsBefore };
    public int RepeatLimit { get; init; } = TroubleLimit;
    /// <summary>Makes a new connection to the same computer after the link was lost. Null = stop instead.</summary>
    public Func<CancellationToken, Pcm>? Recover { get; init; }
    public Action<string>? Log { get; init; }
    /// <summary>Seconds between two looks at the battery.</summary>
    public double VoltsEvery { get; init; } = 10;

    public string PartPath => path + ".part";

    /// <summary>Bytes already saved by an earlier run (a whole number of chunks).</summary>
    public int Saved()
    {
        if (!File.Exists(PartPath)) return 0;
        long len = new FileInfo(PartPath).Length;
        return (int)Math.Min(len - len % Chunk, Pcm.FlashSize);
    }

    /// <param name="progress">Called with bytes done after each chunk.</param>
    public byte[] Run(Action<int>? progress, CancellationToken cancel)
    {
        int start = Saved();
        byte[] img = new byte[Pcm.FlashSize];
        Stats.Done = Stats.StartedAt = start;
        if (start > 0)
        {
            using (var f = File.OpenRead(PartPath)) Compat.ReadExactly(f, img, 0, start);
        }
        if (Reference != null)
        {
            Stats.Compared = 0;
            for (int a = 0; a < start; a++) Compare(img[a], a);
            if (start > 0) Log?.Invoke($"saved part: {start} bytes compared with the backup file, {Stats.Differences} differ");
        }
        _retriesSeen = _pcm.Retries;
        _lostSeen = _pcm.LostEchoes;
        WithRecovery(() => { UseMethod(); CheckOverlap(img, start); }, img, start, cancel);
        using (var f = new FileStream(PartPath, FileMode.OpenOrCreate, FileAccess.Write))
        {
            f.SetLength(start);
            f.Position = start;
            progress?.Invoke(start);
            _pcm.Channel.ResetTiming();
            double diskMs = 0;
            int block = start;
            DateTime volts = DateTime.MinValue;
            double lowVolts = 0;
            for (int a = start; a < Pcm.FlashSize; a += Chunk)
            {
                Stats.Doing = "Reading";
                // On trouble only the missing bytes of this chunk are read again.
                int i = 0, from = a;
                WithRecovery(() =>
                {
                    for (; i < Chunk; i++)
                    {
                        cancel.ThrowIfCancellationRequested();
                        img[from + i] = One(from + i);
                        Stats.Done = from + i + 1;
                        Stats.Good();
                    }
                    if ((DateTime.UtcNow - volts).TotalSeconds >= VoltsEvery)
                    {
                        double v = _pcm.Channel.BatteryVolts();
                        Stats.Millivolts = (int)(v * 1000);
                        volts = DateTime.UtcNow;
                        _low = v < StopVolts ? _low + 1 : 0;
                        if (_low >= 3) lowVolts = v;
                    }
                }, img, a, cancel);
                var disk = Stopwatch.StartNew();
                f.Write(img, a, Chunk);
                f.Flush(true);
                diskMs += disk.Elapsed.TotalMilliseconds;
                int done = a + Chunk;
                progress?.Invoke(done);
                if (lowVolts > 0 && done < Pcm.FlashSize)   // after the chunk is on the disk
                    throw new LowBatteryException($"Jeep battery at {lowVolts:0.0} V. Turn the key OFF and charge it.");
                if (done - block < TimingEvery) continue;
                SciChannel ch = _pcm.Channel;
                int bytes = done - block;
                Log?.Invoke($"timing to 0x{done:X5}: {(ch.WriteMs + ch.WaitMs + diskMs) / bytes:0.0} ms/byte (send {ch.WriteMs / bytes:0.0}, wait {ch.WaitMs / bytes:0.0}, "
                    + $"disk {diskMs / bytes:0.00}); round trips min {ch.Percentile(0):0.0}, median {ch.Percentile(0.5):0.0}, 95% {ch.Percentile(0.95):0.0}, max {ch.Percentile(1):0.0}; "
                    + $"{ch.Method.Name}; repeats {Stats.Retries}, {Stats.Millivolts / 1000.0:0.0} V");
                ch.ResetTiming();
                diskMs = 0;
                block = done;
                _trouble = 0;
            }
        }
        Compat.MoveReplace(PartPath, path);
        return img;
    }

    private void CheckOverlap(byte[] img, int end)
    {
        // Same computer as before? The last saved bytes must read back the same.
        for (int a = Math.Max(0, end - Overlap); a < end; a++)
            if (_pcm.ReadByte(a) != img[a])
                throw new WrongComputerException($"The saved part does not match this computer at 0x{a:X5}. Delete {Path.GetFileName(PartPath)} to start over.");
    }

    private byte One(int addr)
    {
        byte v = _pcm.ReadByte(addr);
        int more = _pcm.Retries - _retriesSeen;
        if (more > 0)
        {
            _retriesSeen = _pcm.Retries;
            Stats.Retries += more;
            // A request that did not arrive whole is a reason to slow down at once, not after a dozen.
            bool cut = _pcm.LostEchoes > _lostSeen;
            _lostSeen = _pcm.LostEchoes;
            Trouble(cut ? RepeatLimit : more, $"{more} repeat(s) at 0x{addr:X5}{(cut ? ", request not received whole" : "")}");
        }
        if (Reference == null || Reference[addr] == v) { Compare(v, addr); return v; }

        // Differs from the backup file. Ask twice more: a true difference reads the same every time.
        byte b = _pcm.ReadByte(addr), c = _pcm.ReadByte(addr);
        if (b != v || c != v)
        {
            Stats.Misreads++;
            Trouble(RepeatLimit, $"misread at 0x{addr:X5}: {v:X2}, {b:X2}, {c:X2}");
            if (b != c) throw new LinkException($"address 0x{addr:X5} does not read the same twice");
            v = b;
        }
        Compare(v, addr);
        return v;
    }

    private void Compare(byte v, int addr)
    {
        if (Reference == null) return;
        Stats.Compared++;
        if (Reference[addr] == v) return;
        if (++Stats.Differences <= 32) Log?.Invoke($"differs from the backup file at 0x{addr:X5}: computer {v:X2}, file {Reference[addr]:X2}");
    }

    private void UseMethod()
    {
        _pcm.Channel.Use(Methods[_method]);
        Stats.MethodName = Methods[_method].Name;
    }

    private void Trouble(int weight, string what)
    {
        Log?.Invoke("read: " + what + " with \"" + Methods[_method].Name + "\"");
        _trouble += weight;
        if (_trouble < RepeatLimit || _method >= Methods.Count - 1) return;
        _method++;
        _trouble = 0;
        UseMethod();
        Log?.Invoke($"read: changing to a slower method, \"{Methods[_method].Name}\"");
    }

    private void WithRecovery(Action work, byte[] img, int end, CancellationToken cancel)
    {
        bool lost = false;
        int failures = 0;
        while (true)
        {
            try
            {
                if (lost)
                {
                    Stats.Doing = "Connecting again";
                    _pcm = Recover!(cancel);
                    _retriesSeen = _pcm.Retries;
                    _lostSeen = _pcm.LostEchoes;
                    Stats.Reconnects++;
                    if (_method < Methods.Count - 1 && failures > 1) { _method++; _trouble = 0; }
                    UseMethod();
                    CheckOverlap(img, end);
                    lost = false;
                    Stats.Doing = "Reading";
                }
                work();
                return;
            }
            catch (Exception e) when (Recover != null && failures < 20 && Stats.Reconnects < MaxReconnects
                && (e is PassThruException || e is LinkException && e is not (KeyCycleException or WrongComputerException)))
            {
                Log?.Invoke("link lost: " + e.Message);
                lost = true;
                failures++;
            }
        }
    }
}

/// <summary>The Jeep's battery ran low; what was read is saved.</summary>
public sealed class LowBatteryException(string message) : LinkException(message);

/// <summary>The computer on the cable is not the one the saved bytes came from.</summary>
public sealed class WrongComputerException(string message) : LinkException(message);
