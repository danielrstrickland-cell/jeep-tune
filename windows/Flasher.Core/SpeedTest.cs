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
        void Try(ReadMethod m)
        {
            MethodResult r = Probe(m, Quick, cancel);
            if (r.Correct && (!best.Correct || r.MsPerByte < best.MsPerByte * Gain)) best = r;
        }

        Try(new ReadMethod("Quick send", QuickSend: true));
        Try(new ReadMethod("Quick send, fine clock", QuickSend: true, FineClock: true));
        if (!best.Method.FineClock) Try(new ReadMethod("Fine clock", FineClock: true));

        if (ch.DefaultTimers.Count > 0)
        {
            // All cable timers down together, a step at a time, until one step fails.
            ReadMethod from = best.Method;
            bool failed = false;
            foreach (uint ms in new uint[] { 20, 10, 5, 2 })
            {
                var change = ch.DefaultTimers.Where(d => d.Value > ms).Select(d => new KeyValuePair<uint, uint>(d.Key, ms)).ToList();
                if (change.Count == 0) continue;
                Try(from.With($"Cable waits {ms} ms", change));
                failed = !Results[Results.Count - 1].Correct;
                if (failed) break;
            }
            // Something needed its time. Find out which timers can still come down one by one.
            if (failed)
                foreach (uint id in ReadMethod.TimerIds)
                    foreach (uint ms in new uint[] { 10, 5, 2 })
                    {
                        if (!ch.DefaultTimers.TryGetValue(id, out uint normal)) break;
                        uint current = best.Method.Timers != null && best.Method.Timers.TryGetValue(id, out uint c) ? c : normal;
                        if (current <= ms) continue;
                        MethodResult before = best;
                        Try(best.Method.With($"{ReadMethod.TimerName(id)} = {ms} ms", new[] { new KeyValuePair<uint, uint>(id, ms) }));
                        if (best == before) break;
                    }
        }

        // The winner must also read all 256 test bytes without a miss, or the next one gets its turn.
        var good = new List<ReadMethod>();
        foreach (MethodResult r in Results.Where(r => r.Correct && r.Method != ReadMethod.AsBefore).OrderBy(r => r.MsPerByte).ToList())
        {
            if (start.Correct && r.MsPerByte >= start.MsPerByte) continue;
            if (good.Count == 0 && !Probe(r.Method, 256, cancel).Correct) continue;
            good.Add(r.Method);
        }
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
        int misses = 0, allowed = m == ReadMethod.AsBefore ? 8 : Math.Max(count > Quick ? 3 : 1, (int)(2 * _missRate * count));
        double t0 = ch.NowMs();
        while (note.Length == 0 && n < count)
        {
            cancel.ThrowIfCancellationRequested();
            int v;
            try { v = pcm.TryByte(Address(n)); }
            catch (KeyCycleException) { v = -1; }   // harmless here: no test address byte is a command
            if (v < 0)
            {
                if (++misses > allowed) note = $"{misses} missed answers in {n + misses} tries";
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
        var r = new MethodResult(m, ok, each, n, ok ? (count == 256 ? "confirmed on 256 bytes" : "") : note, misses);
        Results.Add(r);
        log($"speed test: {m.Name}: {(ok ? "correct" : "NOT USABLE, " + note)}, {each:0.0} ms/byte over {n} bytes, {misses} missed, {ch.Transactions} round trips "
            + $"(send {ch.WriteMs / Math.Max(1, ch.Transactions):0.0}, wait {ch.WaitMs / Math.Max(1, ch.Transactions):0.0}; "
            + $"min {ch.Percentile(0):0.0}, median {ch.Percentile(0.5):0.0}, 95% {ch.Percentile(0.95):0.0}, max {ch.Percentile(1):0.0})"
            + (m.Timers == null ? "" : " timers " + m.TimerText));
        if (!ok) { ch.Use(ReadMethod.AsBefore); pcm.Resync(); }
        return r;
    }
}
