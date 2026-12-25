using JeepFlasher.Core;

namespace JeepFlasher.Tests;

/// <summary>
/// A pretend J2534 cable with a JTEC-like computer behind it that speaks the FULL programming protocol, so the real
/// transport (<see cref="SciProgrammer"/>) can be driven byte for byte: bootstrap voltage, high-speed reconnect,
/// handshake, seed/key, kernel upload, erase, write and read-back. It mirrors <see cref="SciProgrammer"/>'s framing.
/// Confirming the transport against THIS is a framing check only, never a confirmation of the real PCM values.
/// </summary>
sealed class ProgCable(byte[] flash, ProgProtocol p) : IPassThru
{
    public readonly List<string> Events = new();
    public uint Millivolts = 12600;
    private readonly byte[] _seed = { 0x3C, 0xA7 };
    private readonly Queue<byte[]> _rx = new();
    private readonly Dictionary<int, byte[]> _wbuf = new();
    private uint _voltage = J2534.VOLTAGE_OFF;
    private uint _baud;
    private bool _connected, _bootstrapped, _loader, _unlocked, _kernel;

    public byte[] Flash => flash;

    public uint Open() => 1;
    public void Close(uint d) { }
    public uint Connect(uint d, uint protocol, uint flags, uint baud) { _connected = true; _baud = baud; return 2; }
    public void Disconnect(uint c) => _connected = false;
    public uint StartPassAllFilter(uint c, uint pr) => 3;
    public void ClearRx(uint c) => _rx.Clear();
    public uint ReadVbatt(uint d) => Millivolts;
    // A measuring cable: reports what it is actually putting out (0 when off), not just the last setting.
    public uint ReadProgVoltage(uint d) => _voltage == J2534.VOLTAGE_OFF ? 0 : _voltage;
    public string Version(uint d) => "prog-sim 1.0";
    public uint? GetConfig(uint c, uint p) => null;
    public void SetConfig(uint c, uint p, uint v) => throw new InvalidOperationException("no config");

    public void SetProgrammingVoltage(uint d, uint pin, uint mv)
    {
        Events.Add(mv == J2534.VOLTAGE_OFF ? "volts off" : $"volts {mv} pin {pin}");
        _voltage = mv;
        if (mv == p.BootstrapMillivolts && !_bootstrapped) { _bootstrapped = true; _rx.Enqueue(new[] { p.BootstrapHello }); }
    }

    public uint Reconnect(uint d, uint c, uint protocol, uint flags, uint baud)
    {
        _baud = baud;
        if (baud == p.BootstrapBaud) _loader = true;
        Events.Add($"reconnect {baud}");
        return 4;
    }

    public PassThruMsg? Read(uint c, uint timeoutMs) => _rx.Count > 0 ? new PassThruMsg(_rx.Dequeue(), 0) : null;

    public void Write(uint c, uint protocol, byte[] data, uint txFlags, uint timeoutMs)
    {
        if (!_connected) throw new PassThruException("Write", 0x02, "");
        if (data.Length == 0) return;
        byte cmd = data[0];
        if (cmd == p.BootstrapPing) { Need(_loader, "ping before loader"); _rx.Enqueue(new[] { p.BootstrapPong }); }
        else if (cmd == p.SeedRequest) { Need(_loader, "seed before loader"); _rx.Enqueue((byte[])_seed.Clone()); }
        else if (cmd == p.KeySubmit)
        {
            byte[] want = p.SeedToKey(_seed), got = data[1..];
            _unlocked = want.AsSpan().SequenceEqual(got);
            _rx.Enqueue(new[] { _unlocked ? p.KeyAccepted : (byte)0xEE });
        }
        else if (cmd == p.UploadCommand) { Need(_unlocked, "upload before unlock"); _rx.Enqueue(new[] { Block(data, out _, out _) ? p.UploadAck : (byte)0xEE }); }
        else if (cmd == p.RunKernel) { Need(_unlocked, "run before unlock"); _kernel = true; _rx.Enqueue(new[] { p.RunAck }); }
        else if (cmd == p.EraseCommand)
        {
            Need(_kernel, "erase before kernel"); Need(_voltage == p.FlashMillivolts, "erase without flash voltage");
            int s = A(data, 1), e = A(data, 4);
            for (int i = s; i < e && i < flash.Length; i++) flash[i] = 0xFF;
            _rx.Enqueue(new[] { p.EraseAck });
        }
        else if (cmd == p.WriteLoad)
        {
            Need(_kernel, "write before kernel"); Need(_voltage == p.FlashMillivolts, "write without flash voltage");
            _rx.Enqueue(new[] { Block(data, out int addr, out byte[] payload) ? Keep(addr, payload) : (byte)0xEE });
        }
        else if (cmd == p.WriteCommit)
        {
            int addr = A(data, 1);
            if (_wbuf.Remove(addr, out byte[]? payload)) { payload.CopyTo(flash, addr); _rx.Enqueue(new[] { p.WriteCommitAck }); }
            else _rx.Enqueue(new[] { (byte)0xEE });
        }
        else if (cmd == p.ReadCommand)
        {
            int addr = A(data, 1); int len = (data[4] << 8) | data[5];
            var outb = new byte[1 + len]; outb[0] = p.ReadAck;
            Array.Copy(flash, addr, outb, 1, len);
            _rx.Enqueue(outb);
        }
        else throw new InvalidOperationException("prog-sim: unknown command 0x" + cmd.ToString("X2"));
    }

    private byte Keep(int addr, byte[] payload) { _wbuf[addr] = payload; return p.WriteLoadAck; }

    private static void Need(bool ok, string why) { if (!ok) throw new InvalidOperationException("prog-sim: " + why); }
    private static int A(byte[] d, int i) => (d[i] << 16) | (d[i + 1] << 8) | d[i + 2];

    /// <summary>Parse [cmd, a2,a1,a0, len, data..., csum8]; checks the checksum.</summary>
    private static bool Block(byte[] d, out int addr, out byte[] payload)
    {
        addr = A(d, 1);
        int len = (d[4] << 8) | d[5];
        payload = d[6..(6 + len)];
        int sum = 0;
        foreach (byte b in payload) sum += b;
        return (byte)(sum & 0xFF) == d[6 + len];
    }
}
