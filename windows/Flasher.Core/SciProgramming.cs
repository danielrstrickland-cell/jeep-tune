namespace JeepFlasher.Core;

/// <summary>
/// Every value in the JTEC flash-programming path that is NOT yet proven on Dan's own 56041519AE.
///
/// These come from the SBEC3 / ChryslerScanner family (GPL reference, see docs) and the JTEC bootstrap notes.
/// JTEC is a different controller from the SBEC3 the reference targets, so until each value is checked against the
/// real cable and a real bootstrap-mode capture, NONE of them may drive a real write. <see cref="SciProgrammer"/>
/// refuses to touch a real cable while <see cref="AllConfirmed"/> is false; only the simulated PCM runs on them.
///
/// Passing the simulated tests does NOT confirm anything here: the simulator was built from these same guesses.
/// Confirming means: capture the PCM's real bootstrap handshake / seed / worker replies with the Mongoose, check each
/// value, set its flag true, and commit the capture-backed source.
/// </summary>
public sealed class ProgProtocol
{
    // ---- bootstrap entry ----
    /// <summary>Voltage put on SCI-RX to enter bootstrap, in millivolts. Notes say ~12 V (can be raw battery).</summary>
    public uint BootstrapMillivolts = 12000;
    /// <summary>Voltage for erase/write ("VPP"), in millivolts. Notes say ~20 V on SCI-RX.</summary>
    public uint FlashMillivolts = 20000;
    /// <summary>Baud for the bootstrap loader and workers (high-speed SCI).</summary>
    public uint BootstrapBaud = 62500;
    /// <summary>Byte the PCM emits once when it enters bootstrap after the key is turned on.</summary>
    public byte BootstrapHello = 0x00;
    /// <summary>Byte we send to wake the loader once the entry voltage is cleared.</summary>
    public byte BootstrapPing = 0x7F;
    /// <summary>Byte the loader answers <see cref="BootstrapPing"/> with.</summary>
    public byte BootstrapPong = 0x06;
    public bool BootstrapConfirmed = false;

    // ---- seed / key unlock ----
    /// <summary>Request byte that asks the loader for its security seed.</summary>
    public byte SeedRequest = 0x2C;
    /// <summary>How many seed bytes come back.</summary>
    public int SeedLength = 2;
    /// <summary>Byte that submits the computed key.</summary>
    public byte KeySubmit = 0x2D;
    /// <summary>Loader's "unlocked" answer to a correct key.</summary>
    public byte KeyAccepted = 0x01;
    /// <summary>The seed→key transform. UNKNOWN for JTEC; the placeholder is a byte-swap-and-add used only by the sim.</summary>
    public Func<byte[], byte[]> SeedToKey = seed =>
    {
        byte[] key = new byte[seed.Length];
        for (int i = 0; i < seed.Length; i++) key[i] = (byte)(seed[seed.Length - 1 - i] + 0x5A);
        return key;
    };
    public bool SeedKeyConfirmed = false;

    // ---- RAM kernel (the little program the loader runs to erase/write/read) ----
    /// <summary>
    /// The worker kernel for the 68HC16 JTEC. It is NOT in this repo: it is machine code, licensed (GPL reference),
    /// and unproven for this part. The operator points the wizard at a kernel file; without one the write path is off.
    /// </summary>
    public byte[]? Kernel = null;
    /// <summary>RAM address the kernel is uploaded to and run from.</summary>
    public int KernelLoadAddr = 0x080000;
    /// <summary>Upload one RAM block: command, then 3 address bytes, length, data, 8-bit checksum. Ack = <see cref="UploadAck"/>.</summary>
    public byte UploadCommand = 0x30;
    public byte UploadAck = 0x31;
    public int UploadBlock = 256;
    /// <summary>Command that transfers control to the uploaded kernel.</summary>
    public byte RunKernel = 0x32;
    public byte RunAck = 0x33;
    public bool KernelConfirmed = false;

    // ---- erase / write / read-back (kernel worker commands) ----
    public byte EraseCommand = 0x20;
    public byte EraseAck = 0x22;
    /// <summary>Flash region the erase clears and the write fills. Stock code lives below 0x2B400; bank 3 is blank.</summary>
    public int FlashStart = 0x00000;
    public int FlashEnd = Pcm.FlashSize;        // 0x40000
    public byte WriteLoad = 0x40;               // load one write-buffer block
    public byte WriteLoadAck = 0x41;
    public byte WriteCommit = 0x42;             // burn the buffer to flash
    public byte WriteCommitAck = 0x43;
    public int WriteBlock = 256;
    public byte ReadCommand = 0x45;             // bulk read back for verify
    public byte ReadAck = 0x46;
    public int ReadBlock = 256;
    public bool WorkersConfirmed = false;

    /// <summary>True only when every placeholder above has been checked against the real PCM. Guards real writes.</summary>
    public bool AllConfirmed => BootstrapConfirmed && SeedKeyConfirmed && KernelConfirmed && WorkersConfirmed;

    /// <summary>Plain list of what is still a guess, for the wizard and the log.</summary>
    public IReadOnlyList<string> Unconfirmed()
    {
        var list = new List<string>();
        if (!BootstrapConfirmed) list.Add("bootstrap entry (voltages, hello/ping/pong, baud)");
        if (!SeedKeyConfirmed) list.Add("seed/key security unlock");
        if (!KernelConfirmed) list.Add("RAM worker kernel (binary + load/run commands)");
        if (!WorkersConfirmed) list.Add("erase / write / read-back worker commands");
        return list;
    }
}

public sealed class ProgrammerException(string message) : Exception(message);

/// <summary>Steps of a write, reported to the UI and the log.</summary>
public enum ProgStep { EnterBootstrap, KeyOn, Handshake, Unlock, UploadKernel, Erase, Write, Verify, Leave }

/// <summary>
/// Drives flash programming: enter the loader, erase, write blocks, read back, leave. A real cable
/// (<see cref="SciProgrammer"/>) or the simulated PCM in the tests both implement this, so <see cref="WriteJob"/>
/// is exercised end to end in software.
/// </summary>
public interface IProgrammer
{
    int BlockSize { get; }
    /// <summary>Whether this programmer can act on a real engine computer (false = simulation only).</summary>
    bool IsReal { get; }

    /// <summary>Enter bootstrap, handshake, unlock, upload and start the kernel. <paramref name="keyOn"/> asks the
    /// operator to turn the ignition on at the right moment (returns false to abort).</summary>
    void Enter(Func<bool> keyOn, Action<ProgStep, string> report);
    void Erase(int start, int end, Action<int> progress, CancellationToken cancel);
    void WriteBlock(int addr, ReadOnlySpan<byte> data);
    byte[] ReadBack(int addr, int length);
    /// <summary>Remove the programming voltage and leave the loader. Safe to call more than once.</summary>
    void Leave();
}
