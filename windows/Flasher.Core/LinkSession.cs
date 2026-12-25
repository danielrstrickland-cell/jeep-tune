namespace JeepFlasher.Core;

/// <summary>Owns the cable connection, and can make it again by itself after the cable, the key or the driver dropped out.</summary>
public sealed class LinkSession(Func<IPassThru> open, uint protocol, Action<string> log) : IDisposable
{
    private IPassThru? _pt;
    private IReadOnlyDictionary<uint, uint>? _timers;

    public SciChannel? Channel { get; private set; }
    public Pcm? Pcm { get; private set; }
    /// <summary>The 4 part-number bytes of the computer found first.</summary>
    public byte[] Part { get; private set; } = Array.Empty<byte>();
    public double Volts { get; private set; }
    /// <summary>Applied to every new channel (trace, clock).</summary>
    public Action<SciChannel>? Setup;
    /// <summary>Waits this many ms or throws when cancelled. Tests replace it.</summary>
    public Action<int, CancellationToken> Wait = (ms, cancel) => { if (cancel.WaitHandle.WaitOne(ms)) cancel.ThrowIfCancellationRequested(); };

    public Pcm Connect()
    {
        Close();
        _pt = open();
        Channel = new SciChannel(_pt, protocol) { Trace = log, KnownTimers = _timers };
        Setup?.Invoke(Channel);
        Channel.Open();
        if (_timers == null && Channel.DefaultTimers.Count > 0) _timers = Channel.DefaultTimers;
        if (_timers != null) Channel.Use(ReadMethod.AsBefore);
        Volts = Channel.BatteryVolts();
        log($"battery {Volts:0.0} V");
        var pcm = new Pcm(Channel);
        Part = pcm.LinkTest();
        return Pcm = pcm;
    }

    /// <summary>Keeps trying to reach the same computer: every few seconds at first, then twice a minute, for up to 30 minutes.</summary>
    public Pcm Reconnect(CancellationToken cancel, ReadStats? stats = null)
    {
        byte[] was = Part;
        double waited = 0;
        for (int n = 1; ; n++)
        {
            int ms = Math.Min(30000, 2000 * n);
            Close();   // let go of the cable while waiting, so Windows can bring it back
            Wait(ms, cancel);
            waited += ms;
            if (stats != null) stats.Doing = $"Connecting again (try {n}). Check cable and key";
            try
            {
                Pcm pcm = Connect();
                if (was.Length > 0 && !was.SequenceEqual(Part))
                {
                    Part = was;
                    throw new WrongComputerException("A different engine computer answered after the connection was lost.");
                }
                log($"connected again at try {n}");
                Channel!.Trace = null;
                return pcm;
            }
            catch (Exception e) when (e is PassThruException || e is LinkException && e is not (KeyCycleException or WrongComputerException))
            {
                log($"connect try {n}: {e.Message}");
                if (waited > 30 * 60 * 1000.0) throw;
            }
        }
    }

    public void Close()
    {
        Pcm = null;
        Channel?.Dispose();
        Channel = null;
        (_pt as IDisposable)?.Dispose();
        _pt = null;
    }

    public void Dispose() => Close();
}
