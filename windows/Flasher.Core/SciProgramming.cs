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
    /// <summary>Byte the PCM emits once when it enters bootstrap after the key is turned on.
    /// PLACEHOLDER — fill/confirm from a real bootstrap capture. 0x00 is a WEAK entry signal: it matches any idle line,
    /// a stop/break condition, or line noise, so waiting on 0x00 can FALSE-TRIGGER "bootstrap entered" when the PCM has
    /// not actually entered. On the punch list to replace with the real hello byte before <see cref="BootstrapConfirmed"/>
    /// is set. (Does not feed <see cref="AllConfirmed"/> on its own; the write lock stays on regardless.)</summary>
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
    /// The worker kernel for the 68HC16 JTEC: OUR OWN <see cref="JtecWriteKernel"/>, written from the public 28F010
    /// datasheet + 68HC16 reference (no GPL code copied). It is wired here so the scaffold is complete, but it is
    /// SIMULATION-TESTED ONLY and the write stays fully LOCKED — every Confirmed flag below is false, so
    /// <see cref="SciProgrammer.Enter"/> refuses a real cable and this kernel is never uploaded to a real PCM.
    /// </summary>
    public byte[]? Kernel = JtecWriteKernel.Code;
    /// <summary>
    /// RAM address the loader is uploaded to and run from. SBEC3 uses 0x0100 (see sources below); JTEC's internal RAM
    /// is at ~0xF8000, and 0x0100 is FLASH on a JTEC, so the JTEC load address is NOT the SBEC3 value and is NOT yet
    /// pinned. ProbeB uploads <see cref="JtecLoader.LoadAddr"/>; the address encoding/width for JTEC is the key
    /// remaining unknown that test 2 will reveal.
    /// </summary>
    public int KernelLoadAddr = JtecLoader.LoadAddr;
    // ---- bootstrap upload / run / alive: COMMAND BYTES pinned from public 68HC16-family sources ----
    //   ChryslerScanner community board, thread 8 "SBEC3 flash re-programming details": upload header 4C + offset +
    //     length (bytes echoed); StartLdr = 47 + offset (01 00), loader replies 22; worker dnld 10->11, 14 saved.
    //   dino2gnt/SBECBootloader ecuwriter.py: preamble "4C 01 00" + length, 32-byte blocks echoed; bootcmd "47 01 00"
    //     expects "47 01 00 22"; kernel-alive = write 10 expect 11; dump = 45 + addr + len, reply 46.
    //   Both are SBEC3 (68HC16); the on-chip bootstrap primary is the same family, so these command BYTES are taken
    //   as real for JTEC too. NOT independently confirmed on a JTEC capture -> KernelConfirmed stays false, write
    //   lock stays on. Only the JTEC load ADDRESS/width is still a guess.
    /// <summary>Upload header: <c>4C</c>, then the load address, then a 2-byte length; the data bytes are echoed back
    /// as they are sent (no per-block checksum/ack). The SBEC3 sources use a 2-byte (0x0100) address; JTEC RAM is at
    /// ~0xF8000, so ProbeB sends the FULL 20-bit load address as 3 bytes (that width is the unconfirmed part). Pinned
    /// from the sources above.</summary>
    public byte UploadCommand = 0x4C;
    /// <summary>Legacy per-block ack used by the OLD block-upload model in <see cref="SciProgrammer"/> (the locked
    /// write path). The real bootstrap echoes the data instead; ProbeB uses the echo, not this. Kept so the locked
    /// write path still builds; it is reconciled when the write path is confirmed.</summary>
    public byte UploadAck = 0x31;
    public int UploadBlock = 32;                // dino2gnt streams 32-byte blocks, each echoed
    /// <summary>Transfer control to the uploaded loader: <c>47</c> + the load address (ProbeB sends the full 20-bit
    /// address, 3 bytes). Our loader then emits <c>22</c> (<see cref="JtecLoader.RunSignal"/>) itself on entry, which
    /// is the proof it is running — see <see cref="RunAck"/>.</summary>
    public byte RunKernel = 0x47;
    /// <summary>The run-signal byte in the reply after <see cref="RunKernel"/>. Our loader sends it on entry.</summary>
    public byte RunAck = 0x22;
    /// <summary>Legacy liveness ping (write <c>10</c>, expect <c>11</c>) from the SBEC3 reference. OUR loader announces
    /// itself with <see cref="RunAck"/> on entry, so ProbeB does not use this ping; kept for the documented family
    /// protocol and any future kernel that needs it.</summary>
    public byte KernelAliveReq = 0x10;
    public byte KernelAlive = 0x11;
    /// <summary>True only after the above are checked against a real JTEC bootstrap capture (command bytes are
    /// source-pinned, but the JTEC load address is not, and nothing is confirmed on Dan's PCM).</summary>
    public bool KernelConfirmed = false;

    // ---- chip electronic ID (the live chip-type check) ----
    /// <summary>
    /// 28F010-family "Read Identifier" command (0x90): with programming voltage applied, the chip answers with its
    /// manufacturer + device code, which identifies the flash type. READING IT NEEDS PROGRAMMING VOLTAGE, so it is
    /// done as the FIRST gated step of the real write (under Vpp), NOT at the desk — see the chip-ID hook in
    /// <see cref="WriteJob.RunGuarded"/>. This value is source-pinned from the TI/AMD 28F010 data sheets but is NOT
    /// confirmed on Dan's PCM, so it does not feed <see cref="AllConfirmed"/> and the write lock is unaffected.
    /// </summary>
    public byte ElectronicIdCommand = 0x90;

    // ---- 28F010 margin-mode verify commands (program/erase verify, findings §5.4) ----
    /// <summary>28F010 ERASE-VERIFY (margin) command. After a bulk erase the chip must be read in erase-verify margin
    /// mode, not with an ordinary read, so a cell that erased only marginally is caught. PLACEHOLDER — fill/confirm from
    /// a real capture (the 0xA0 opcode is source-pinned from the data sheet but unconfirmed on Dan's PCM). Used in the
    /// blank-check / erase-verify path so the margin-verify requirement is explicit in code, never a silent plain read.
    /// Does not feed <see cref="AllConfirmed"/>; the write lock is unaffected.</summary>
    public byte EraseVerifyCommand = 0xA0;
    /// <summary>28F010 PROGRAM-VERIFY (margin) command. After a program pulse the byte must be read in program-verify
    /// margin mode so a marginally-programmed cell is caught. PLACEHOLDER — fill/confirm from a real capture (0xC0 is
    /// source-pinned from the data sheet, unconfirmed on Dan's PCM). Used in the program-verify path. Does not feed
    /// <see cref="AllConfirmed"/>.</summary>
    public byte ProgramVerifyCommand = 0xC0;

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
    /// <summary>Read the flash chip's electronic ID (manufacturer + device code) with the 28F010 Read-Identifier (0x90)
    /// command. VALID ONLY AFTER <see cref="Enter"/> (it needs programming voltage), so on real hardware it is reached
    /// only on the unlocked path. Returns the raw ID bytes for the caller to compare against the expected chip ID.</summary>
    byte[] ReadElectronicId();
    void Erase(int start, int end, Action<int> progress, CancellationToken cancel);
    /// <summary>Program a block toward all-0x00 (the pre-erase conditioning pass). Unlike <see cref="WriteBlock"/> it
    /// is allowed BEFORE the erase, because programming only clears bits. The 28F010 data sheet requires every byte be
    /// programmed to 0x00 before a bulk erase so the erase is uniform; this is that pass, one block at a time.</summary>
    void ProgramZero(int addr, int length);
    void WriteBlock(int addr, ReadOnlySpan<byte> data);
    byte[] ReadBack(int addr, int length);
    /// <summary>Read back using a 28F010 MARGIN-MODE verify command (erase-verify <see cref="ProgProtocol.EraseVerifyCommand"/>
    /// / program-verify <see cref="ProgProtocol.ProgramVerifyCommand"/>) instead of an ordinary read, so the blank-check
    /// and the program/erase verify catch a marginally-erased or marginally-programmed cell that a plain read would miss.</summary>
    byte[] ReadBackVerify(int addr, int length, byte marginCommand);
    /// <summary>The programming (Vpp) voltage the cable is actually putting out right now, in millivolts, read back
    /// UNDER LOAD. Monitored mid-burn: a sag below the floor aborts the write before the chip is left half-programmed.</summary>
    uint ReadProgVoltageMv();
    /// <summary>Remove the programming voltage and leave the loader. Safe to call more than once.</summary>
    void Leave();
}
