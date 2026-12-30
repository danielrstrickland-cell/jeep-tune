using JeepFlasher.Core;

namespace JeepFlasher.JeepTest;

/// <summary>
/// The Stop button. Once stop is asked for, every call that talks to the computer throws
/// <see cref="OperationCanceledException"/>. Removing the programming voltage, reading it back, and closing the cable
/// always go through, so the test can leave things safe on its way out.
/// </summary>
internal sealed class StoppablePassThru : IPassThru
{
    private readonly IPassThru _inner;
    private readonly Func<bool> _stop;

    public StoppablePassThru(IPassThru inner, Func<bool> stop)
    {
        _inner = inner;
        _stop = stop;
    }

    private void Guard()
    {
        if (_stop()) throw new OperationCanceledException();
    }

    public uint Open() { Guard(); return _inner.Open(); }
    public uint Connect(uint deviceId, uint protocolId, uint flags, uint baud) { Guard(); return _inner.Connect(deviceId, protocolId, flags, baud); }
    public uint StartPassAllFilter(uint channelId, uint protocolId) { Guard(); return _inner.StartPassAllFilter(channelId, protocolId); }
    public void Write(uint channelId, uint protocolId, byte[] data, uint txFlags, uint timeoutMs) { Guard(); _inner.Write(channelId, protocolId, data, txFlags, timeoutMs); }
    public PassThruMsg? Read(uint channelId, uint timeoutMs) { Guard(); return _inner.Read(channelId, timeoutMs); }
    public void ClearRx(uint channelId) { Guard(); _inner.ClearRx(channelId); }
    public uint Reconnect(uint deviceId, uint channelId, uint protocolId, uint flags, uint baud) { Guard(); return _inner.Reconnect(deviceId, channelId, protocolId, flags, baud); }

    public void SetProgrammingVoltage(uint deviceId, uint pinNumber, uint millivolts)
    {
        if (millivolts != J2534.VOLTAGE_OFF) Guard();
        _inner.SetProgrammingVoltage(deviceId, pinNumber, millivolts);
    }

    public void Close(uint deviceId) => _inner.Close(deviceId);
    public void Disconnect(uint channelId) => _inner.Disconnect(channelId);
    public uint ReadVbatt(uint deviceId) => _inner.ReadVbatt(deviceId);
    public uint ReadProgVoltage(uint deviceId) => _inner.ReadProgVoltage(deviceId);
    public string Version(uint deviceId) => _inner.Version(deviceId);
    public uint? GetConfig(uint channelId, uint parameter) => _inner.GetConfig(channelId, parameter);
    public void SetConfig(uint channelId, uint parameter, uint value) => _inner.SetConfig(channelId, parameter, value);
}
