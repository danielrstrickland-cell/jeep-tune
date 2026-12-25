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
    private const uint WriteTimeoutMs = 2000;

    private readonly IPassThru _pt;
    private readonly uint _protocol;
    private uint _device, _channel;
    private bool _deviceOpen, _channelOpen;

    /// <summary>Every request and answer, as text lines. The wizard shows and saves these.</summary>
    public Action<string>? Trace;

    public string CableVersion { get; private set; } = "";
    public uint Baud { get; private set; }

    // Running timing totals so a caller (the read job) can see where the per-byte time goes without logging every
    // single transaction. WriteMs = time inside PassThruWriteMsgs; WaitMs = time waiting for and collecting the answer.
    public double WriteMs { get; private set; }
    public double WaitMs { get; private set; }
    public long Transactions { get; private set; }
    public void ResetTiming() { WriteMs = 0; WaitMs = 0; Transactions = 0; }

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
    }

    public double BatteryVolts() => _pt.ReadVbatt(_device) / 1000.0;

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
    /// Sends the bytes, then collects answer bytes. Stops when <paramref name="expect"/> bytes are in, when the line has
    /// been quiet for <paramref name="quietMs"/> after at least one byte (0 = don't use), or at the timeout.
    /// </summary>
    public byte[] Transact(byte[] tx, int expect, int timeoutMs, int quietMs = 0)
    {
        if (tx.Length > 0)
        {
            var w = Stopwatch.StartNew();
            _pt.Write(_channel, _protocol, tx, 0, WriteTimeoutMs);   // empty tx = listen only (polling)
            w.Stop();
            WriteMs += w.Elapsed.TotalMilliseconds;
        }
        var rx = new List<byte>(expect > 0 ? expect : 16);
        var total = Stopwatch.StartNew();
        var quiet = Stopwatch.StartNew();
        while (total.ElapsedMilliseconds < timeoutMs)
        {
            if (expect > 0 && rx.Count >= expect) break;
            if (quietMs > 0 && rx.Count > 0 && quiet.ElapsedMilliseconds >= quietMs) break;
            long left = timeoutMs - total.ElapsedMilliseconds;
            uint wait = (uint)Math.Max(1, Math.Min(left, quietMs > 0 ? quietMs : 50));
            PassThruMsg? m = _pt.Read(_channel, wait);
            if (m == null) continue;
            if ((m.RxStatus & J2534.RX_TX_MSG_TYPE) != 0) continue;   // the cable's note about our own send
            if (m.Data.Length == 0) continue;
            rx.AddRange(m.Data);
            quiet.Restart();
        }
        byte[] got = rx.ToArray();
        WaitMs += total.Elapsed.TotalMilliseconds;
        Transactions++;
        Trace?.Invoke($"TX {Hex(tx)} | RX {(got.Length == 0 ? "nothing" : Hex(got))} | {total.ElapsedMilliseconds} ms");
        return got;
    }

    public static string Hex(byte[] b) => string.Join(" ", b.Select(x => x.ToString("X2")));

    public void Dispose()
    {
        if (_channelOpen) { try { _pt.Disconnect(_channel); } catch (PassThruException) { } _channelOpen = false; }
        if (_deviceOpen) { try { _pt.Close(_device); } catch (PassThruException) { } _deviceOpen = false; }
    }
}
