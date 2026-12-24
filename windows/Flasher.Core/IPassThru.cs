namespace JeepFlasher.Core;

/// <summary>The handful of J2534 (04.04) calls this program uses. NativePassThru is the real driver; tests use a recorder.</summary>
public interface IPassThru
{
    uint Open();
    void Close(uint deviceId);
    uint Connect(uint deviceId, uint protocolId, uint flags, uint baud);
    void Disconnect(uint channelId);
    uint StartPassAllFilter(uint channelId, uint protocolId);
    void Write(uint channelId, uint protocolId, byte[] data, uint txFlags, uint timeoutMs);
    /// <summary>One received message, or null when nothing arrived within the timeout.</summary>
    PassThruMsg? Read(uint channelId, uint timeoutMs);
    void ClearRx(uint channelId);
    /// <summary>Battery voltage on OBD pin 16, in millivolts.</summary>
    uint ReadVbatt(uint deviceId);
    string Version(uint deviceId);

    /// <summary>
    /// Asks the cable to put a programming voltage on one OBD pin (J2534 SET_PROGRAMMING_VOLTAGE), in millivolts.
    /// <see cref="J2534.VOLTAGE_OFF"/> removes it. The bootstrap/flash path needs this; the read side never calls it.
    /// A cable that can't do it throws, and the write path stops with a clear message.
    /// </summary>
    void SetProgrammingVoltage(uint deviceId, uint pinNumber, uint millivolts);

    /// <summary>Closes the current channel and opens a new one at <paramref name="baud"/> (e.g. the 62500 bootstrap speed).</summary>
    uint Reconnect(uint deviceId, uint channelId, uint protocolId, uint flags, uint baud);
}

public sealed record PassThruMsg(byte[] Data, uint RxStatus);

public sealed class PassThruException(string call, uint code, string detail)
    : Exception($"{call} failed: {J2534.ErrorName(code)}{(detail.Length > 0 ? " (" + detail + ")" : "")}")
{
    public uint Code { get; } = code;
}

/// <summary>J2534-1 04.04 numbers. The programming-voltage call lives in <see cref="NativePassThru"/> (PassThruSetProgrammingVoltage).</summary>
public static class J2534
{
    public const uint SCI_A_ENGINE = 0x07, SCI_B_ENGINE = 0x09;
    public const uint PASS_FILTER = 1;
    public const uint READ_VBATT = 3, CLEAR_RX_BUFFER = 8;
    public const uint RX_TX_MSG_TYPE = 1, RX_START_OF_MESSAGE = 2;
    public const uint STATUS_NOERROR = 0, ERR_TIMEOUT = 0x09, ERR_INVALID_BAUDRATE = 0x19, ERR_BUFFER_EMPTY = 0x10;
    public const int MSG_HEADER = 24, MSG_DATA = 4128, MSG_SIZE = MSG_HEADER + MSG_DATA;

    /// <summary>J2534 PassThruSetProgrammingVoltage: this value removes the voltage. (0xFFFFFFFE would short the pin to ground.)</summary>
    public const uint VOLTAGE_OFF = 0xFFFFFFFF;
    /// <summary>The OBD pin the JTEC takes its bootstrap/flash voltage on. Pin 6 = SCI-A RX (the usual one for this Jeep).</summary>
    public const uint PROG_PIN_SCI_A = 6, PROG_PIN_SCI_B = 12;

    private static readonly string[] Names =
    {
        "no error", "not supported", "invalid channel id", "invalid protocol id", "null parameter", "invalid ioctl value",
        "invalid flags", "failed", "cable not connected", "timeout", "invalid message", "invalid time interval",
        "exceeded limit", "invalid message id", "device in use", "invalid ioctl id", "buffer empty", "buffer full",
        "buffer overflow", "pin invalid", "channel in use", "message protocol id", "invalid filter id",
        "no flow control", "not unique", "invalid baud rate", "invalid device id",
    };

    public static string ErrorName(uint code) => code < Names.Length ? $"{Names[code]} (0x{code:X2})" : $"error 0x{code:X2}";
}
