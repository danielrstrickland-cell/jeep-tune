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
}

public sealed record PassThruMsg(byte[] Data, uint RxStatus);

public sealed class PassThruException(string call, uint code, string detail)
    : Exception($"{call} failed: {J2534.ErrorName(code)}{(detail.Length > 0 ? " (" + detail + ")" : "")}")
{
    public uint Code { get; } = code;
}

/// <summary>J2534-1 04.04 numbers. Only what the read side needs: nothing here sets a programming voltage.</summary>
public static class J2534
{
    public const uint SCI_A_ENGINE = 0x07, SCI_B_ENGINE = 0x09;
    public const uint PASS_FILTER = 1;
    public const uint READ_VBATT = 3, CLEAR_RX_BUFFER = 8;
    public const uint RX_TX_MSG_TYPE = 1, RX_START_OF_MESSAGE = 2;
    public const uint STATUS_NOERROR = 0, ERR_TIMEOUT = 0x09, ERR_INVALID_BAUDRATE = 0x19, ERR_BUFFER_EMPTY = 0x10;
    public const int MSG_HEADER = 24, MSG_DATA = 4128, MSG_SIZE = MSG_HEADER + MSG_DATA;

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
