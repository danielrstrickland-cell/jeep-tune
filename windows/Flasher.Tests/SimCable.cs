using JeepFlasher.Core;

namespace JeepFlasher.Tests;

/// <summary>A pretend J2534 cable with an engine computer behind it that serves a flash image over SCI command 26.</summary>
sealed class SimCable(byte[] rom) : IPassThru
{
    public readonly List<string> Calls = new();
    public bool Answering = true;
    public bool Echo = true;              // computer echoes each request byte
    public bool EchoCommand = true;       // false: echo the address bytes only
    public Func<double>? StallMs;         // the laptop itself hangs this long in a call; the cable and the computer run on
    private double Stall() => StallMs?.Invoke() ?? 0;
    private const double HalfRequestMs = 150;   // the computer forgets a half request after this (14 ticks in its code)
    private double _lastByte;
    public bool Reject7813 = false;
    public bool TxNotes = false;          // cable also reports our own sends
    public bool OneMessagePerByte = false;
    public int DropAnswers = 0;           // upcoming requests that get no value byte
    public int WrongAddressFrom = -1;     // from this many requests on, the echoed low address byte is off by one
    public int Requests = 0;
    public uint Millivolts = 12600;
    public int MaxAddrSeen = -1;

    private readonly Queue<PassThruMsg> _rx = new();
    private readonly List<byte> _req = new();
    private bool _open, _connected;

    public uint Open() { Calls.Add("Open"); _open = true; return 1; }
    public void Close(uint d) { Calls.Add("Close"); _open = false; }

    public uint Connect(uint d, uint protocol, uint flags, uint baud)
    {
        Calls.Add($"Connect p={protocol} f={flags} baud={baud}");
        if (!_open) throw new PassThruException("PassThruConnect", 0x1A, "");
        if (Reject7813 && baud == 7813) throw new PassThruException("PassThruConnect", J2534.ERR_INVALID_BAUDRATE, "");
        _connected = true;
        return 2;
    }

    public void Disconnect(uint c) { Calls.Add("Disconnect"); _connected = false; }
    public uint StartPassAllFilter(uint c, uint p) { Calls.Add("Filter"); return 3; }
    public void ClearRx(uint c) => _rx.Clear();   // the cable's buffer only: a half request stays in the computer
    public uint ReadVbatt(uint d) { Calls.Add("Vbatt"); return Millivolts; }
    public uint ReadProgVoltage(uint d) { Calls.Add("ProgVolts"); return 0; }   // read-only cable makes no programming voltage
    public string Version(uint d) => "sim 1.0";

    // A slow cable on its own clock: a blocking send, a reply that is only handed over once the cable's timers ran out.
    public double Ms;
    public bool Slow = false;
    public double SendMs = 150, PcmMs = 14;
    public readonly Dictionary<uint, uint> Timers = new();
    public uint NeedsT1 = 0;              // T1 below this cuts requests short
    public int UnplugAfter = -1;          // the cable goes away after this many requests, once
    public int FlipEvery = 0;             // every n-th value is wrong when the Quick (0 ms) send is used
    public int Zeros = 0;
    public int MissEvery = 0;             // every n-th request gets no value, whatever the method
    public bool MissOnlyBlocking = false; // ... but only with the blocking send
    private double _ready;
    public void Pull() { _gone = true; }
    private bool _gone;
    public void PlugIn() { _gone = false; }

    public uint? GetConfig(uint c, uint p) => Timers.TryGetValue(p, out uint v) ? v : null;
    public void SetConfig(uint c, uint p, uint v)
    {
        if (!Timers.ContainsKey(p)) throw new PassThruException("SET_CONFIG", 1, "");
        Timers[p] = v;
    }

    // Read-only cable: the programming calls must never be reached on the read path.
    public void SetProgrammingVoltage(uint d, uint pin, uint mv) => throw new InvalidOperationException("read-only sim has no programming voltage");
    public uint Reconnect(uint d, uint c, uint protocol, uint flags, uint baud) => throw new InvalidOperationException("read-only sim does not reconnect");

    public void Write(uint c, uint protocol, byte[] data, uint txFlags, uint timeoutMs)
    {
        if (!_connected) throw new PassThruException("PassThruWriteMsgs", 0x02, "");
        if (txFlags != 0) throw new InvalidOperationException("TxFlags must stay 0, got 0x" + txFlags.ToString("X"));
        if (_gone) throw new PassThruException("PassThruWriteMsgs", J2534.ERR_NOT_CONNECTED, "");
        if (UnplugAfter >= 0 && Requests >= UnplugAfter) { UnplugAfter = -1; _gone = true; _req.AddRange(data.Take(2)); return; }
        if (Slow)
        {
            if (timeoutMs > 0) Ms += SendMs;
            _ready = Ms + PcmMs + Timers.Values.Sum(v => (double)v);
            // Request cut short: the computer keeps a half request, as the real one does.
            if (data.Length == 4 && Timers.TryGetValue(J2534.T1_MAX, out uint t1) && t1 < NeedsT1) data = data.Take(3).ToArray();
        }
        double started = Ms;
        if (_req.Count > 0 && started - _lastByte > HalfRequestMs) _req.Clear();
        _lastByte = Ms;
        if (_req.Count == 0 && data.All(b => b == 0))   // idle: a byte below 10 is echoed as 00 and ignored
        {
            Zeros++;
            if (Answering) _rx.Enqueue(new PassThruMsg(data.ToArray(), 0));
            Ms += Stall();
            return;
        }
        if (_req.Count == 0 && data[0] != 0x26)
            throw new InvalidOperationException("only command 26 may be sent, got " + SciChannel.Hex(data));
        if (TxNotes) _rx.Enqueue(new PassThruMsg(data, J2534.RX_TX_MSG_TYPE));
        if (!Answering) return;
        var outBytes = new List<byte>();
        for (int i = 0; i < data.Length; i++)
        {
            byte b = data[i];
            _req.Add(b);
            bool low = _req.Count == 4;
            if (Echo && (EchoCommand || _req.Count > 1))
                outBytes.Add(low && WrongAddressFrom >= 0 && Requests >= WrongAddressFrom ? (byte)(b + 1) : b);
            if (!low) continue;
            int addr = (_req[1] << 16) | (_req[2] << 8) | _req[3];
            _req.Clear();
            Requests++;
            MaxAddrSeen = Math.Max(MaxAddrSeen, addr);
            if (MissEvery > 0 && Requests % MissEvery == 0 && (!MissOnlyBlocking || timeoutMs > 0)) continue;
            if (DropAnswers > 0) { DropAnswers--; continue; }
            byte val = addr < rom.Length ? rom[addr] : (byte)0xFF;
            if (FlipEvery > 0 && timeoutMs == 0 && Requests % FlipEvery == 0) val ^= 0x10;
            outBytes.Add(val);
        }
        Ms += Stall();
        if (outBytes.Count == 0) return;
        if (SplitAnswers && outBytes.Count > 2)
        {
            // As in the first real log: 26 00 first, the rest later.
            _rx.Enqueue(new PassThruMsg(outBytes.Take(2).ToArray(), 0));
            outBytes.RemoveRange(0, 2);
        }
        if (OneMessagePerByte) foreach (byte b in outBytes) _rx.Enqueue(new PassThruMsg(new[] { b }, 0));
        else _rx.Enqueue(new PassThruMsg(outBytes.ToArray(), 0));
    }

    public bool SplitAnswers = false;

    public PassThruMsg? Read(uint c, uint timeoutMs)
    {
        double stall = Stall();
        if (stall > 0) { Ms += stall; if (stall > timeoutMs) return null; }   // came back too late to look
        if (_rx.Count > 0 && _ready <= Ms + timeoutMs) { Ms = Math.Max(Ms, _ready); return _rx.Dequeue(); }
        Ms += timeoutMs;
        return null;
    }
}
