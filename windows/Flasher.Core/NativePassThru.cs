using System.Runtime.InteropServices;
using System.Text;

namespace JeepFlasher.Core;

/// <summary>Loads a vendor J2534 DLL (the Mongoose driver) and calls it. Windows only; 32-bit drivers need the 32-bit build.</summary>
public sealed class NativePassThru : IPassThru, IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint OpenFn(IntPtr name, out uint deviceId);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint CloseFn(uint deviceId);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint ConnectFn(uint deviceId, uint protocol, uint flags, uint baud, out uint channelId);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint DisconnectFn(uint channelId);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint MsgsFn(uint channelId, IntPtr msgs, ref uint count, uint timeout);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint FilterFn(uint channelId, uint type, IntPtr mask, IntPtr pattern, IntPtr flow, out uint filterId);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint IoctlFn(uint id, uint ioctl, IntPtr input, IntPtr output);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint VersionFn(uint deviceId, IntPtr fw, IntPtr dll, IntPtr api);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint LastErrorFn(IntPtr text);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint SetVoltageFn(uint deviceId, uint pinNumber, uint voltage);

    private readonly IntPtr _lib;
    private readonly OpenFn _open;
    private readonly CloseFn _close;
    private readonly ConnectFn _connect;
    private readonly DisconnectFn _disconnect;
    private readonly MsgsFn _read, _write;
    private readonly FilterFn _filter;
    private readonly IoctlFn _ioctl;
    private readonly VersionFn _version;
    private readonly LastErrorFn _lastError;
    private readonly SetVoltageFn? _setVoltage;
    private readonly IntPtr _msg = Marshal.AllocHGlobal(J2534.MSG_SIZE);
    private readonly IntPtr _msg2 = Marshal.AllocHGlobal(J2534.MSG_SIZE);

    public NativePassThru(string dllPath)
    {
        _lib = LoadLib(dllPath);
        _open = Fn<OpenFn>("PassThruOpen");
        _close = Fn<CloseFn>("PassThruClose");
        _connect = Fn<ConnectFn>("PassThruConnect");
        _disconnect = Fn<DisconnectFn>("PassThruDisconnect");
        _read = Fn<MsgsFn>("PassThruReadMsgs");
        _write = Fn<MsgsFn>("PassThruWriteMsgs");
        _filter = Fn<FilterFn>("PassThruStartMsgFilter");
        _ioctl = Fn<IoctlFn>("PassThruIoctl");
        _version = Fn<VersionFn>("PassThruReadVersion");
        _lastError = Fn<LastErrorFn>("PassThruGetLastError");
        // Optional: a read-only cable need not export this. Looked up now so the write path can report it plainly.
        _setVoltage = TryFn<SetVoltageFn>("PassThruSetProgrammingVoltage");
    }

    private T Fn<T>(string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(GetExportPtr(name));

    private T? TryFn<T>(string name) where T : Delegate =>
        TryGetExportPtr(name, out IntPtr p) ? Marshal.GetDelegateForFunctionPointer<T>(p) : null;

    // DLL load/export lookup. .NET 8 has NativeLibrary; the .NET Framework 4.8 (Windows 7) build uses kernel32.
#if NETFRAMEWORK
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "LoadLibraryW")]
    private static extern IntPtr LoadLibraryW(string path);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string name);
    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeLibrary(IntPtr hModule);

    private static IntPtr LoadLib(string path)
    {
        IntPtr h = LoadLibraryW(path);
        if (h == IntPtr.Zero) throw new DllNotFoundException($"Could not load {path} (Win32 error {Marshal.GetLastWin32Error()}).");
        return h;
    }
    private IntPtr GetExportPtr(string name)
    {
        IntPtr p = GetProcAddress(_lib, name);
        if (p == IntPtr.Zero) throw new EntryPointNotFoundException($"{name} is not exported by the driver.");
        return p;
    }
    private bool TryGetExportPtr(string name, out IntPtr p)
    {
        p = GetProcAddress(_lib, name);
        return p != IntPtr.Zero;
    }
    private static void FreeLib(IntPtr h) => FreeLibrary(h);
#else
    private static IntPtr LoadLib(string path) => NativeLibrary.Load(path);
    private IntPtr GetExportPtr(string name) => NativeLibrary.GetExport(_lib, name);
    private bool TryGetExportPtr(string name, out IntPtr p) => NativeLibrary.TryGetExport(_lib, name, out p);
    private static void FreeLib(IntPtr h) => NativeLibrary.Free(h);
#endif

    private void Check(string call, uint code)
    {
        if (code == J2534.STATUS_NOERROR) return;
        string detail = "";
        IntPtr buf = Marshal.AllocHGlobal(256);
        try
        {
            Marshal.WriteByte(buf, 0);
            if (_lastError(buf) == J2534.STATUS_NOERROR) detail = Marshal.PtrToStringAnsi(buf) ?? "";
        }
        catch (Exception) { /* the code alone is enough */ }
        finally { Marshal.FreeHGlobal(buf); }
        throw new PassThruException(call, code, detail);
    }

    public uint Open() { Check("PassThruOpen", _open(IntPtr.Zero, out uint id)); return id; }
    public void Close(uint deviceId) => Check("PassThruClose", _close(deviceId));

    public uint Connect(uint deviceId, uint protocolId, uint flags, uint baud)
    {
        Check("PassThruConnect", _connect(deviceId, protocolId, flags, baud, out uint ch));
        return ch;
    }

    public void Disconnect(uint channelId) => Check("PassThruDisconnect", _disconnect(channelId));

    private static void Fill(IntPtr msg, uint protocolId, uint txFlags, byte[] data)
    {
        for (int i = 0; i < J2534.MSG_HEADER; i += 4) Marshal.WriteInt32(msg, i, 0);
        Marshal.WriteInt32(msg, 0, (int)protocolId);
        Marshal.WriteInt32(msg, 8, (int)txFlags);
        Marshal.WriteInt32(msg, 16, data.Length);
        Marshal.WriteInt32(msg, 20, data.Length);
        Marshal.Copy(data, 0, msg + J2534.MSG_HEADER, data.Length);
    }

    public uint StartPassAllFilter(uint channelId, uint protocolId)
    {
        // Mask 00 / pattern 00 over one byte: every message passes.
        Fill(_msg, protocolId, 0, new byte[] { 0 });
        Fill(_msg2, protocolId, 0, new byte[] { 0 });
        Check("PassThruStartMsgFilter", _filter(channelId, J2534.PASS_FILTER, _msg, _msg2, IntPtr.Zero, out uint id));
        return id;
    }

    public void Write(uint channelId, uint protocolId, byte[] data, uint txFlags, uint timeoutMs)
    {
        if (data.Length == 0 || data.Length > J2534.MSG_DATA) throw new ArgumentException("bad message length");
        Fill(_msg, protocolId, txFlags, data);
        uint n = 1;
        Check("PassThruWriteMsgs", _write(channelId, _msg, ref n, timeoutMs));
    }

    public PassThruMsg? Read(uint channelId, uint timeoutMs)
    {
        uint n = 1;
        uint code = _read(channelId, _msg, ref n, timeoutMs);
        if (code == J2534.ERR_BUFFER_EMPTY || code == J2534.ERR_TIMEOUT) return null;
        Check("PassThruReadMsgs", code);
        if (n == 0) return null;
        int size = Marshal.ReadInt32(_msg, 16);
        if (size < 0 || size > J2534.MSG_DATA) throw new PassThruException("PassThruReadMsgs", 0x0A, "bad size " + size);
        byte[] data = new byte[size];
        Marshal.Copy(_msg + J2534.MSG_HEADER, data, 0, size);
        return new PassThruMsg(data, (uint)Marshal.ReadInt32(_msg, 4));
    }

    public void ClearRx(uint channelId) => Check("PassThruIoctl CLEAR_RX_BUFFER", _ioctl(channelId, J2534.CLEAR_RX_BUFFER, IntPtr.Zero, IntPtr.Zero));

    // SCONFIG_LIST { count, pointer } followed by one SCONFIG { parameter, value }, all in _msg.
    private uint Config(uint channelId, uint ioctl, uint parameter, ref uint value)
    {
        const int item = 32;
        Marshal.WriteInt32(_msg, 0, 1);
        Marshal.WriteIntPtr(_msg, IntPtr.Size, _msg + item);
        Marshal.WriteInt32(_msg, item, (int)parameter);
        Marshal.WriteInt32(_msg, item + 4, (int)value);
        uint code = _ioctl(channelId, ioctl, _msg, IntPtr.Zero);
        value = (uint)Marshal.ReadInt32(_msg, item + 4);
        return code;
    }

    public uint? GetConfig(uint channelId, uint parameter)
    {
        uint value = 0;
        return Config(channelId, J2534.GET_CONFIG, parameter, ref value) == J2534.STATUS_NOERROR ? value : null;
    }

    public void SetConfig(uint channelId, uint parameter, uint value) =>
        Check($"PassThruIoctl SET_CONFIG 0x{parameter:X2}={value}", Config(channelId, J2534.SET_CONFIG, parameter, ref value));

    public uint ReadVbatt(uint deviceId)
    {
        Marshal.WriteInt32(_msg, 0, 0);
        Check("PassThruIoctl READ_VBATT", _ioctl(deviceId, J2534.READ_VBATT, IntPtr.Zero, _msg));
        return (uint)Marshal.ReadInt32(_msg, 0);
    }

    public uint ReadProgVoltage(uint deviceId)
    {
        Marshal.WriteInt32(_msg, 0, 0);
        Check("PassThruIoctl READ_PROG_VOLTAGE", _ioctl(deviceId, J2534.READ_PROG_VOLTAGE, IntPtr.Zero, _msg));
        return (uint)Marshal.ReadInt32(_msg, 0);
    }

    public string Version(uint deviceId)
    {
        IntPtr buf = Marshal.AllocHGlobal(3 * 128);
        try
        {
            for (int i = 0; i < 3 * 128; i++) Marshal.WriteByte(buf, i, 0);
            Check("PassThruReadVersion", _version(deviceId, buf, buf + 128, buf + 256));
            var sb = new StringBuilder();
            sb.Append("firmware ").Append(Marshal.PtrToStringAnsi(buf));
            sb.Append(", driver ").Append(Marshal.PtrToStringAnsi(buf + 128));
            sb.Append(", API ").Append(Marshal.PtrToStringAnsi(buf + 256));
            return sb.ToString();
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    public void SetProgrammingVoltage(uint deviceId, uint pinNumber, uint millivolts)
    {
        if (_setVoltage == null)
            throw new PassThruException("PassThruSetProgrammingVoltage", 1,
                "this cable's driver has no programming-voltage command, so it cannot flash the computer");
        Check("PassThruSetProgrammingVoltage", _setVoltage(deviceId, pinNumber, millivolts));
    }

    public uint Reconnect(uint deviceId, uint channelId, uint protocolId, uint flags, uint baud)
    {
        Check("PassThruDisconnect", _disconnect(channelId));
        Check("PassThruConnect", _connect(deviceId, protocolId, flags, baud, out uint ch));
        return ch;
    }

    public void Dispose()
    {
        Marshal.FreeHGlobal(_msg);
        Marshal.FreeHGlobal(_msg2);
        FreeLib(_lib);
    }
}
