using JeepFlasher.Core;

namespace JeepFlasher.Tests;

/// <summary>
/// A pretend JTEC in BOOTSTRAP mode, for testing <see cref="ProbeA"/>. It answers the bootstrap handshake, hands out a
/// security seed, and checks the key. It has NO flash array and NO erase/write commands — matching the real thing:
/// before a kernel is uploaded, bootstrap mode cannot touch flash. (This sim never implements upload/erase/write, so a
/// probe test literally cannot exercise a write even by accident.)
/// </summary>
sealed class BootstrapSimCable : IPassThru
{
    public readonly List<string> Calls = new();
    public double Ms;

    // Knobs for the failure-path tests.
    public bool EnterBootstrap = true;   // emit the hello byte once the entry voltage is on
    public bool Pong = true;             // answer the handshake
    public bool GiveSeed = true;         // hand out a seed
    public bool AcceptKey = true;        // accept the correct key
    public byte[] Seed = { 0x3A, 0x71 };
    public byte Nack = 0x15;

    public uint LastSetMv = uint.MaxValue;   // what SetProgrammingVoltage was last told
    public uint Mv;                          // current pin voltage the cable would read back (0 = off)
    public readonly List<uint> VoltageHistory = new();
    public int KeySubmissions;               // how many times a key was submitted (must be <= 1)

    private readonly Queue<PassThruMsg> _rx = new();
    private bool _open;

    public uint Open() { Calls.Add("Open"); _open = true; return 1; }
    public void Close(uint d) { _open = false; }
    public uint Connect(uint d, uint protocol, uint flags, uint baud) { if (!_open) throw new PassThruException("PassThruConnect", 0x1A, ""); return 2; }
    public void Disconnect(uint c) { }
    public uint StartPassAllFilter(uint c, uint p) => 3;
    public void ClearRx(uint c) => _rx.Clear();
    public uint ReadVbatt(uint d) => 13100;
    public uint ReadProgVoltage(uint d) { Calls.Add("ProgVolts"); return Mv; }
    public string Version(uint d) => "bootstrap-sim 1.0";
    public uint? GetConfig(uint c, uint p) => null;
    public void SetConfig(uint c, uint p, uint v) { }
    public uint Reconnect(uint d, uint c, uint protocol, uint flags, uint baud) { Calls.Add($"Reconnect baud={baud}"); return 2; }

    public void SetProgrammingVoltage(uint d, uint pin, uint mv)
    {
        LastSetMv = mv;
        Mv = mv == J2534.VOLTAGE_OFF ? 0 : mv;
        VoltageHistory.Add(Mv);
        Calls.Add($"Vpp pin={pin} mv={(mv == J2534.VOLTAGE_OFF ? "OFF" : mv.ToString())}");
        // The real PCM signals bootstrap only once it powers up with the entry voltage present.
        if (EnterBootstrap && Mv > 0) _rx.Enqueue(new PassThruMsg(new byte[] { 0x00 }, 0));   // BootstrapHello = 0x00
    }

    public void Write(uint c, uint protocol, byte[] data, uint txFlags, uint timeoutMs)
    {
        if (data.Length == 0) return;                      // listen-only
        byte cmd = data[0];
        if (cmd == 0x7F) { if (Pong) _rx.Enqueue(new PassThruMsg(new byte[] { 0x06 }, 0)); }        // ping -> pong
        else if (cmd == 0x2C) { if (GiveSeed) _rx.Enqueue(new PassThruMsg((byte[])Seed.Clone(), 0)); } // seed request
        else if (cmd == 0x2D)                                                                           // key submit
        {
            KeySubmissions++;
            byte[] want = JtecKeys.Level3(Seed);
            bool ok = AcceptKey && data.Length == 3 && data[1] == want[0] && data[2] == want[1];
            _rx.Enqueue(new PassThruMsg(new byte[] { ok ? (byte)0x01 : Nack }, 0));
        }
    }

    public PassThruMsg? Read(uint c, uint timeoutMs)
    {
        if (_rx.Count > 0) { Ms += 1; return _rx.Dequeue(); }
        Ms += timeoutMs;   // nothing waiting: time passes
        return null;
    }
}
