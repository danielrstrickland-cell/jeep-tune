using JeepFlasher.Core;

namespace JeepFlasher.Tests;

/// <summary>A pretend J2534 cable with an engine computer behind it that serves a flash image over SCI command 26.</summary>
sealed class SimCable(byte[] rom) : IPassThru
{
    public readonly List<string> Calls = new();
    public bool Answering = true;
    public bool Echo = true;              // computer echoes each request byte
    public bool EchoCommand = true;       // false: echo the address bytes only
    public bool NeedsByteByByte = false;  // bytes sent back to back are lost after the first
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
    public void ClearRx(uint c) { _rx.Clear(); _req.Clear(); }
    public uint ReadVbatt(uint d) { Calls.Add("Vbatt"); return Millivolts; }
    public string Version(uint d) => "sim 1.0";

    // Read-only cable: the programming calls must never be reached on the read path.
    public void SetProgrammingVoltage(uint d, uint pin, uint mv) => throw new InvalidOperationException("read-only sim has no programming voltage");
    public uint Reconnect(uint d, uint c, uint protocol, uint flags, uint baud) => throw new InvalidOperationException("read-only sim does not reconnect");

    public void Write(uint c, uint protocol, byte[] data, uint txFlags, uint timeoutMs)
    {
        if (!_connected) throw new PassThruException("PassThruWriteMsgs", 0x02, "");
        if (txFlags != 0) throw new InvalidOperationException("TxFlags must stay 0, got 0x" + txFlags.ToString("X"));
        if (_req.Count == 0 && data[0] != 0x26)
            throw new InvalidOperationException("only command 26 may be sent, got " + SciChannel.Hex(data));
        if (TxNotes) _rx.Enqueue(new PassThruMsg(data, J2534.RX_TX_MSG_TYPE));
        if (!Answering) return;
        var outBytes = new List<byte>();
        int take = NeedsByteByByte ? 1 : data.Length;
        for (int i = 0; i < take; i++)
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
            if (DropAnswers > 0) { DropAnswers--; continue; }
            outBytes.Add(addr < rom.Length ? rom[addr] : (byte)0xFF);
        }
        if (outBytes.Count == 0) return;
        if (OneMessagePerByte) foreach (byte b in outBytes) _rx.Enqueue(new PassThruMsg(new[] { b }, 0));
        else _rx.Enqueue(new PassThruMsg(outBytes.ToArray(), 0));
    }

    public PassThruMsg? Read(uint c, uint timeoutMs)
    {
        if (_rx.Count > 0) return _rx.Dequeue();
        return null;   // a real cable would wait; the test does not need to
    }
}
