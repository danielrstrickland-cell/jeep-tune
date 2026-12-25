namespace JeepFlasher.Core;

/// <summary>
/// Times several ways of reading the same bytes and keeps the ones that return every byte correctly.
/// A missed answer is asked again and its lost time counts against the method; a wrong value rules the method out.
/// </summary>
public sealed class SpeedTest(Pcm pcm, byte[]? reference, Action<string> log, Action<string>? now = null)
{
    private const int Quick = 48;
    private const double Gain = 0.97;   // a gentler setting stays unless the next one is at least 3% faster

    /// <summary>
    /// The 256 test addresses. Every address byte is below 0x10, which the engine computer ignores as a command,
    /// so even an answer cut short by an untried cable setting cannot turn into anything but a read.
    /// </summary>
    public static int Address(int i) => ((i >> 4 & 15) << 8) | (i & 15);

    // Share of answers the usual way missed. On a flaky line the other methods are not held to a stricter standard.
    private double _missRate;

    /// <summary>Repeats per 2 KB of reading that are normal for this line, doubled. More than that is a reason to change method.</summary>
    public int RepeatLimit => Math.Max(ReadJob.TroubleLimit, (int)(2 * _missRate * 2048));

    public List<MethodResult> Results { get; } = new();

    private readonly int[] _want = Enumerable.Repeat(-1, 256).ToArray();

    /// <summary>The correct methods, fastest first. "As before" is always the last one.</summary>
    public List<ReadMethod> Run(CancellationToken cancel)
    {
        SciChannel ch = pcm.Channel;
        for (int i = 0; i < 256; i++) if (reference != null) _want[i] = reference[Address(i)];

        // The known-good way first. Without a backup file, its answers are what the others must match.
        MethodResult start = Probe(ReadMethod.AsBefore, Quick, cancel);
        if (!start.Correct && reference != null)
        {
            log("speed test: the usual way does not match the chosen backup file, so the file is not used to judge methods");
            for (int i = 0; i < 256; i++) _want[i] = -1;
            Results.Clear();
            start = Probe(ReadMethod.AsBefore, Quick, cancel);
        }
        // A usual way that misses answers is no reason to stop here: another method may be the cure.

        _missRate = start.Misses / (double)Math.Max(1, start.Bytes + start.Misses);
        MethodResult best = start;
        bool Try(ReadMethod m)
        {
            MethodResult r = Probe(m, Quick, cancel);
            bool better = r.Correct && (!best.Correct || r.Typical < best.Typical * Gain);
            if (better) best = r;
            return better;
        }

        // The cable's own waiting times made most of the difference on the first real run, so its winner comes first.
        var known = ch.DefaultTimers.Where(d => ReadMethod.FirstRun.TryGetValue(d.Key, out uint v) && v < d.Value)
            .Select(d => new KeyValuePair<uint, uint>(d.Key, ReadMethod.FirstRun[d.Key])).ToList();
        if (known.Count > 0) Try(ReadMethod.AsBefore.With("Known good", known));
        ReadMethod basis = best.Method;
        string stem = basis == ReadMethod.AsBefore ? "" : basis.Name + ", ";
        Try(basis with { Name = stem + "fine clock", FineClock = true });
        Try(best.Method with { Name = stem + (best.Method.FineClock ? "fine clock, " : "") + "quick send", QuickSend = true });

        // Then each cable timer down on its own, on top of the best so far.
        foreach (uint id in ReadMethod.TimerIds)
            foreach (uint ms in new uint[] { 10, 5, 2 })
            {
                if (!ch.DefaultTimers.TryGetValue(id, out uint normal)) break;
                uint current = best.Method.Timers != null && best.Method.Timers.TryGetValue(id, out uint c) ? c : normal;
                if (current <= ms) continue;
                if (!Try(best.Method.With($"{ReadMethod.TimerName(id)} = {ms} ms", new[] { new KeyValuePair<uint, uint>(id, ms) }))) break;
            }

        // 48 bytes on a busy laptop are a rough measure. The best three run all 256 test bytes; that decides.
        var final = new List<MethodResult>();
        foreach (MethodResult r in Results.Where(r => r.Correct && r.Method != ReadMethod.AsBefore && (!start.Correct || r.Typical < start.Typical)).OrderBy(r => r.Typical).ToList())
        {
            if (final.Count == 3) break;
            MethodResult f = Probe(r.Method, 256, cancel);
            if (f.Correct) final.Add(f);
        }
        List<ReadMethod> good = final.OrderBy(r => r.MsPerByte).Select(r => r.Method).ToList();
        good.Add(ReadMethod.AsBefore);
        ch.Use(good[0]);
        log("speed test: using \"" + good[0].Name + "\"");
        return good;
    }

    private MethodResult Probe(ReadMethod m, int count, CancellationToken cancel)
    {
        SciChannel ch = pcm.Channel;
        now?.Invoke($"Speed test {Results.Count + 1}: {m.Name}");
        string note = "";
        int n = 0;
        ch.ResetTiming();
        try { ch.Use(m); }
        catch (PassThruException e) when (e.Code != J2534.ERR_NOT_CONNECTED) { note = "cable refused the setting: " + e.Message; }
        int misses = 0, allowed = m == ReadMethod.AsBefore ? 8 : Math.Max(3, (int)(2 * _missRate * count));
        double t0 = ch.NowMs();
        while (note.Length == 0 && n < count)
        {
            cancel.ThrowIfCancellationRequested();
            int v, lost = pcm.LostEchoes;
            try { v = pcm.TryByte(Address(n)); }
            catch (KeyCycleException) { v = -1; }   // harmless here: no test address byte is a command
            if (v < 0)
            {
                misses++;
                // Missing echoes under a changed setting: the cable now talks faster than the engine computer listens.
                if (m != ReadMethod.AsBefore && pcm.LostEchoes > lost) note = $"request not received whole at byte {n + 1}";
                else if (misses > allowed) note = $"{misses} missed answers in {n + misses} tries";
                else pcm.Resync();
                continue;
            }
            if (_want[n] < 0) _want[n] = v;
            else if (_want[n] != v) { note = $"wrong value at byte {n + 1}"; continue; }
            n++;
        }
        double took = ch.NowMs() - t0;
        bool ok = note.Length == 0;
        double each = took / Math.Max(1, n);
        // The median ignores the odd moment in which the laptop hung. Missed answers cost real time and stay in.
        double typical = ch.Percentile(0.5) + misses * 1000.0 / Math.Max(1, n);
        var r = new MethodResult(m, ok, each, n, ok ? (count == 256 ? "confirmed on 256 bytes" : "") : note, misses, typical);
        Results.Add(r);
        log($"speed test: {m.Name}: {(ok ? "correct" : "NOT USABLE, " + note)}, {each:0.0} ms/byte over {n} bytes, {misses} missed, {ch.Transactions} round trips "
            + $"(send {ch.WriteMs / Math.Max(1, ch.Transactions):0.0}, wait {ch.WaitMs / Math.Max(1, ch.Transactions):0.0}; "
            + $"min {ch.Percentile(0):0.0}, median {ch.Percentile(0.5):0.0}, 95% {ch.Percentile(0.95):0.0}, max {ch.Percentile(1):0.0})"
            + (m.Timers == null ? "" : " timers " + m.TimerText));
        if (!ok) { ch.Use(ReadMethod.AsBefore); pcm.Resync(); }
        return r;
    }
}
