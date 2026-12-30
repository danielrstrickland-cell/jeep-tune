using System.Diagnostics;

namespace JeepFlasher.Core;

/// <summary>
/// One Chrysler SCI channel through a J2534 cable, at the slow diagnostic speed (7812.5 baud).
/// It only opens, sends request bytes and collects answer bytes. It never asks the cable for a programming voltage.
/// </summary>
public sealed class SciChannel : IDisposable
{
    // PassThruWriteMsgs timeout. Generous on purpose: on a slow host (e.g. a Pentium-M laptop) the driver can
    // need far longer than the on-wire time to queue a short SCI message, and a tight value returns ERR_TIMEOUT (0x09).
    private const double AnswerLimitMs = 30000;   // a line that never stops talking must not hold the program

    private const uint WriteTimeoutMs = 5000;

    private readonly IPassThru _pt;
    private readonly uint _protocol;
    private uint _device, _channel;
    private bool _deviceOpen, _channelOpen;

    /// <summary>Every request and answer, as text lines. The wizard shows and saves these.</summary>
    public Action<string>? Trace;
    /// <summary>Gets the first requests after <see cref="WatchFrom"/> and every one that took over a second, when Trace is off.</summary>
    public Action<string>? Watch;
    private int _watchAll, _watchSlow;
    public void WatchFrom(int all, int slow) { _watchAll = all; _watchSlow = slow; }
    /// <summary>Called whenever answer bytes came in.</summary>
    public Action? Answered;

    public string CableVersion { get; private set; } = "";
    public uint Baud { get; private set; }

    // Running timing totals so a caller (the read job) can see where the per-byte time goes without logging every
    // single transaction. WriteMs = time inside PassThruWriteMsgs; WaitMs = time waiting for and collecting the answer.
    public double WriteMs { get; private set; }
    public double WaitMs { get; private set; }
    public int Transactions => _each.Count;
    private readonly List<double> _each = new();
    public void ResetTiming() { WriteMs = 0; WaitMs = 0; _each.Clear(); }
    /// <summary>The time below which this share (0 to 1) of the round trips since the last reset finished.</summary>
    public double Percentile(double share)
    {
        if (_each.Count == 0) return 0;
        List<double> s = _each.OrderBy(x => x).ToList();
        return s[Math.Min(s.Count - 1, (int)(s.Count * share))];
    }

    /// <summary>Clock and pause. Tests replace them so a simulated slow cable costs no real time.</summary>
    public Func<double> NowMs = () => Ticks.Elapsed.TotalMilliseconds;
    public Action<int> Pause = Thread.Sleep;
    private static readonly Stopwatch Ticks = Stopwatch.StartNew();

    /// <summary>Asks Windows for 1 ms (true) or normal (false) timer steps. Set by the app; the driver's own waits depend on it.</summary>
    public Action<bool>? FineClock;

    /// <summary>The cable's own SCI timers as found at open. Empty when the cable does not report them.</summary>
    public IReadOnlyDictionary<uint, uint> DefaultTimers => _defaults;
    /// <summary>Timers from the first connection. A driver may keep changed values over a reconnect; these stay the normal ones.</summary>
    public IReadOnlyDictionary<uint, uint>? KnownTimers;
    private readonly Dictionary<uint, uint> _defaults = new(), _now = new();
    public ReadMethod Method { get; private set; } = ReadMethod.AsBefore;

    /// <summary>Changes how the cable is driven. Only cable and Windows settings change; the Jeep sees the same requests.</summary>
    public void Use(ReadMethod m)
    {
        foreach (KeyValuePair<uint, uint> d in _defaults)
        {
            uint want = m.Timers != null && m.Timers.TryGetValue(d.Key, out uint v) ? v : d.Value;
            if (_now[d.Key] == want) continue;
            _pt.SetConfig(_channel, d.Key, want);
            _now[d.Key] = want;
        }
        FineClock?.Invoke(m.FineClock);
        Method = m;
    }

    public SciChannel(IPassThru pt, uint protocol = J2534.SCI_A_ENGINE)
    {
        if (protocol != J2534.SCI_A_ENGINE && protocol != J2534.SCI_B_ENGINE) throw new ArgumentException("engine SCI only");
        _pt = pt;
        _protocol = protocol;
    }

    public void Open()
    {
        _device = _pt.Open();
        _deviceOpen = true;
        CableVersion = _pt.Version(_device);
        Trace?.Invoke("cable: " + CableVersion);
        // The J2534 documents write the slow SCI speed as 7813; some drivers want 7812.
        try { _channel = _pt.Connect(_device, _protocol, 0, 7813); Baud = 7813; }
        catch (PassThruException e) when (e.Code == J2534.ERR_INVALID_BAUDRATE)
        {
            _channel = _pt.Connect(_device, _protocol, 0, 7812);
            Baud = 7812;
        }
        _channelOpen = true;
        _pt.StartPassAllFilter(_channel, _protocol);
        _pt.ClearRx(_channel);
        Trace?.Invoke($"SCI {(_protocol == J2534.SCI_A_ENGINE ? "A" : "B")} engine channel open at {Baud} baud");
        foreach (uint t in ReadMethod.TimerIds)
            if (_pt.GetConfig(_channel, t) is uint v)
            {
                _now[t] = v;
                _defaults[t] = KnownTimers != null && KnownTimers.TryGetValue(t, out uint known) ? known : v;
            }
        Trace?.Invoke("cable timers: " + (_defaults.Count == 0 ? "not reported"
            : string.Join(", ", _now.Select(d => $"{ReadMethod.TimerName(d.Key)}={d.Value}"))) + $"; loopback={_pt.GetConfig(_channel, J2534.LOOPBACK)?.ToString() ?? "?"}");
    }

    public double BatteryVolts() => _pt.ReadVbatt(_device) / 1000.0;

    /// <summary>The cable's own reading of the programming pin, in millivolts (0 when off). Used to confirm the
    /// voltage really dropped after a probe; never used to decide it is safe to write.</summary>
    public uint ReadProgVoltage() => _pt.ReadProgVoltage(_device);

    public void ClearRx() => _pt.ClearRx(_channel);

    /// <summary>OBD pin this channel's bootstrap/flash voltage goes on: 6 for SCI A, 12 for SCI B.</summary>
    public uint ProgPin => _protocol == J2534.SCI_A_ENGINE ? J2534.PROG_PIN_SCI_A : J2534.PROG_PIN_SCI_B;

    /// <summary>Puts a programming voltage on the SCI-RX pin (millivolts), or removes it with <see cref="J2534.VOLTAGE_OFF"/>.</summary>
    public void SetProgrammingVoltage(uint millivolts)
    {
        _pt.SetProgrammingVoltage(_device, ProgPin, millivolts);
        Trace?.Invoke(millivolts == J2534.VOLTAGE_OFF ? "programming voltage OFF" : $"programming voltage {millivolts / 1000.0:0.0} V on pin {ProgPin}");
    }

    /// <summary>Reopens the channel at a new speed (the bootstrap loader runs at 62500 baud, not 7812.5).</summary>
    public void Reconnect(uint baud)
    {
        _channel = _pt.Reconnect(_device, _channel, _protocol, 0, baud);
        Baud = baud;
        _pt.StartPassAllFilter(_channel, _protocol);
        _pt.ClearRx(_channel);
        Trace?.Invoke($"SCI reconnected at {baud} baud");
    }

    /// <summary>
    /// Sends the bytes in one message, then collects answer bytes. Stops when <paramref name="expect"/> bytes are in, when the
    /// line has been quiet for <paramref name="quietMs"/> after at least one byte (0 = don't use), or when nothing came for
    /// <paramref name="timeoutMs"/>, counted from the last byte.
    /// The time only counts as over after two looks at the cable that STARTED after it, were not held up, and found nothing. A laptop that was
    /// stuck for seconds therefore still picks up the answer that has been waiting in the cable, instead of calling it missed.
    /// </summary>
    public byte[] Transact(byte[] tx, int expect, int timeoutMs, int quietMs = 0)
    {
        double t0 = NowMs();
        // Timeout 0 = the driver queues the message and returns; otherwise it holds the call until the message is out.
        if (tx.Length > 0) _pt.Write(_channel, _protocol, tx, 0, Method.QuickSend ? 0 : WriteTimeoutMs);   // empty tx = listen only
        double sent = NowMs(), last = sent, now = sent;
        int empty = 0;
        var rx = new List<byte>(expect > 0 ? expect : 16);
        while (now - sent < AnswerLimitMs && !(expect > 0 && rx.Count >= expect))
        {
            double left = (quietMs > 0 && rx.Count > 0 ? quietMs : timeoutMs) - (now - last);
            uint wait = (uint)Math.Max(1, Math.Min(left <= 0 ? 100 : left, quietMs > 0 ? quietMs : Method.QuickSend ? 500 : 50));
            double looked = now;
            PassThruMsg? m = _pt.Read(_channel, wait);
            now = NowMs();
            // A look during which the laptop hung is no proof that nothing is there.
            if (m == null) { if (left <= 0 && now - looked < wait + 150 && ++empty == 2) break; continue; }
            if ((m.RxStatus & J2534.RX_TX_MSG_TYPE) != 0) continue;   // the cable's note about our own send
            if (m.Data.Length == 0) continue;
            rx.AddRange(m.Data);
            last = now;
            empty = 0;
        }
        byte[] got = rx.ToArray();
        WriteMs += sent - t0;
        WaitMs += now - sent;
        _each.Add(now - t0);
        if (got.Length > 0) Answered?.Invoke();
        Action<string>? to = Trace;
        if (to == null && Watch != null && (_watchAll > 0 ? _watchAll-- > 0 : now - t0 > 1000 && _watchSlow-- > 0)) to = Watch;
        to?.Invoke($"TX {Hex(tx)} | RX {(got.Length == 0 ? "nothing" : Hex(got))} | send {sent - t0:0.0} + wait {now - sent:0.0} ms");
        return got;
    }

    public static string Hex(byte[] b) => string.Join(" ", b.Select(x => x.ToString("X2")));

    public void Dispose()
    {
        if (_channelOpen) { try { Use(ReadMethod.AsBefore); } catch (PassThruException) { /* the cable may be gone */ } }
        if (_channelOpen) { try { _pt.Disconnect(_channel); } catch (PassThruException) { } _channelOpen = false; }
        if (_deviceOpen) { try { _pt.Close(_device); } catch (PassThruException) { } _deviceOpen = false; }
    }
}
