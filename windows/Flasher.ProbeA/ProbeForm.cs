using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using JeepFlasher.Core;

namespace JeepFlasher.JeepTest;

/// <summary>
/// The one-screen Jeep PCM test: enter programming mode, unlock, upload our read-only loader, run it, and compare a
/// few bytes it reads with a backup file (<see cref="ProbeB"/>). READ-ONLY: this program calls nothing that erases or
/// writes the flash, and it does not unlock the write step. Nothing shown, logged or saved may name the cable's serial
/// number or the computer, so every outside text goes through <see cref="Clean"/>.
/// </summary>
public sealed class ProbeForm : Form
{
    private const int W = 940, H = 690;
    private const uint VoltageOffCeilingMv = 1000;

    private const int RowBoot = 0, RowUnlock = 1, RowVoltage = 2, RowUpload = 3, RowRun = 4, RowRead = 5;
    private static readonly string[] RowTitles =
    {
        "Enter programming mode",
        "Unlock \u2013 key accepted",
        "Programming voltage OFF before loader",
        "Loader uploaded",
        "Loader running",
        "Read matches backup",
    };

    private enum Mark { Pending, Pass, Fail, Skipped, Unverified }

    private static readonly Color Good = Color.FromArgb(0, 128, 0);
    private static readonly Color Bad = Color.FromArgb(170, 0, 0);
    private static readonly Color Amber = Color.FromArgb(160, 100, 0);

    private readonly Panel _gate = new();
    private readonly Panel _main = new();
    private readonly CheckBox _ack = new();
    private readonly Button _continue = new();

    private readonly ComboBox _drivers = new();
    private readonly Button _refresh = new(), _check = new(), _pick = new();
    private readonly Label _status = new(), _backupLabel = new();
    private readonly Button _run = new(), _keyOnBtn = new(), _stop = new();
    private readonly Label _prompt = new(), _summary = new(), _numbers = new(), _saved = new();
    private readonly Font _bigBadge = new("Tahoma", 13f, FontStyle.Bold), _smallBadge = new("Tahoma", 10f, FontStyle.Bold);
    private readonly Label[] _badges = new Label[RowTitles.Length];
    private readonly Label[] _details = new Label[RowTitles.Length];
    private readonly Mark[] _marks = new Mark[RowTitles.Length];
    private readonly TextBox _logBox = new();

    private Driver? _driver;
    private byte[]? _backup;
    private int[] _offsets = Array.Empty<int>();

    // One run. The lists are filled on the UI thread only.
    private readonly List<string> _runLog = new();
    private readonly List<string> _runBytes = new();
    private string _seed = "", _key = "", _reply = "", _lastSample = "";
    private uint _doneMv = uint.MaxValue;
    private int _samplesOk;
    private bool _runHadBackup;

    private volatile bool _keyOn;
    private volatile bool _cancel;
    private volatile bool _running;
    private Stopwatch? _closing;                 // started by the first close asked for during a test
    private Thread? _worker;
    private const int CloseWaitMs = 5000;

    public ProbeForm()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Jeep PCM test";
        FormBorderStyle = FormBorderStyle.Sizable;
        AutoScroll = true;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(W, H);
        Font = new Font("Tahoma", 9f);
        BackColor = SystemColors.Control;

        BuildGate();
        BuildMain();
        Controls.Add(_main);
        Controls.Add(_gate);
        _main.Visible = false;
        ResumeLayout(false);

        FormClosing += OnClosingWhileBusy;
    }

    // ---- warning gate ----------------------------------------------------
    private void BuildGate()
    {
        _gate.Bounds = new Rectangle(0, 0, W, H);
        _gate.BackColor = Color.White;

        var band = new Panel { Bounds = new Rectangle(0, 0, W, 60), BackColor = Color.FromArgb(0, 70, 140) };
        band.Controls.Add(new Label
        {
            Text = "Jeep PCM test \u2013 read this first",
            ForeColor = Color.White,
            Font = new Font("Tahoma", 14f, FontStyle.Bold),
            AutoSize = false,
            Bounds = new Rectangle(20, 0, W - 40, 60),
            TextAlign = ContentAlignment.MiddleLeft,
        });

        var body = new Label
        {
            AutoSize = false,
            Font = new Font("Tahoma", 11f),
            Bounds = new Rectangle(32, 80, W - 64, 480),
            Text =
                "This is a READ-ONLY unlock + loader test. No data is written to the PCM. It enters programming "
                + "(bootstrap) mode, unlocks, loads a small read-only program into the computer\u2019s temporary memory "
                + "(RAM), and reads a few bytes back.\r\n\r\n"
                + "It does not erase or write the computer\u2019s flash memory, and it does not unlock the write step. "
                + "The 5.9 PCM remains the untouched fallback.\r\n\r\n"
                + "Before you start:\r\n"
                + "   \u2022  Have the engine computer connected. Engine OFF.\r\n"
                + "   \u2022  Start with the key OFF. When the screen says so, turn the key ON (engine off), "
                + "then press \u201cKey is ON\u201d.\r\n\r\n"
                + "AFTERWARD the computer stays in programming mode until you power it down:\r\n"
                + "   \u2022  Unplug the cable from the OBD port and turn the key OFF.\r\n"
                + "   \u2022  Key ON \u2013 you should see the check-engine light and hear the fuel pump prime.\r\n"
                + "   \u2022  If not, disconnect the battery negative for about 30 seconds, reconnect, then key ON again.",
        };

        _ack.Bounds = new Rectangle(32, H - 120, W - 64, 44);
        _ack.Font = new Font("Tahoma", 11f);
        _ack.Text = "I understand this is a read-only test. It writes nothing to the PCM\u2019s flash memory.";
        _ack.CheckedChanged += (_, _) => _continue.Enabled = _ack.Checked;

        _continue.Bounds = new Rectangle(W - 212, H - 60, 180, 40);
        _continue.Font = new Font("Tahoma", 11f);
        _continue.Text = "Continue";
        _continue.Enabled = false;
        _continue.Click += (_, _) => { _gate.Visible = false; _main.Visible = true; RefreshDrivers(); };

        _gate.Controls.AddRange(new Control[] { band, body, _ack, _continue });
    }

    // ---- main panel ------------------------------------------------------
    private void BuildMain()
    {
        _main.Bounds = new Rectangle(0, 0, W, H);

        _drivers.DropDownStyle = ComboBoxStyle.DropDownList;
        _drivers.Bounds = new Rectangle(24, 14, 440, 26);
        _drivers.SelectedIndexChanged += (_, _) =>
        {
            if (_driver != null && _drivers.SelectedItem is DriverItem i && i.Driver != _driver)
            {
                _driver = null;
                _status.Text = "No cable checked yet.";
                _run.Enabled = false;
            }
        };
        Place(_refresh, "Refresh", 474, 12, 90, 30, (_, _) => RefreshDrivers());
        Place(_check, "Check cable", 572, 12, 120, 30, (_, _) => CheckCable());
        _status.Bounds = new Rectangle(704, 18, W - 728, 20);
        _status.Text = "No cable checked yet.";

        Place(_pick, "Pick backup file", 24, 50, 160, 30, (_, _) => PickBackup());
        _backupLabel.Bounds = new Rectangle(196, 56, W - 220, 20);
        _backupLabel.Text = "No backup picked (optional). The read-match row will be skipped.";

        Place(_run, "Run test", 24, 90, 320, 52, (_, _) => StartTest());
        _run.Font = new Font("Tahoma", 15f, FontStyle.Bold);
        _run.Enabled = false;
        Place(_keyOnBtn, "Key is ON", 356, 90, 240, 52, (_, _) => { _keyOn = true; _keyOnBtn.Enabled = false; _prompt.Text = "Working\u2026"; });
        _keyOnBtn.Font = new Font("Tahoma", 13f, FontStyle.Bold);
        _keyOnBtn.Enabled = false;
        Place(_stop, "Stop", 608, 90, 160, 52, (_, _) => RequestStop());
        _stop.Font = new Font("Tahoma", 13f, FontStyle.Bold);
        _stop.Enabled = false;

        _prompt.Bounds = new Rectangle(24, 148, W - 48, 24);
        _prompt.Font = new Font("Tahoma", 11f, FontStyle.Bold);
        _prompt.ForeColor = Color.FromArgb(0, 70, 140);
        _prompt.Text = "Check the cable, then press Run test (key OFF).";

        for (int i = 0; i < RowTitles.Length; i++)
        {
            int y = 176 + i * 46;
            _badges[i] = new Label
            {
                Bounds = new Rectangle(24, y, 120, 40),
                TextAlign = ContentAlignment.MiddleCenter,
                BorderStyle = BorderStyle.FixedSingle,
            };
            var title = new Label
            {
                Bounds = new Rectangle(156, y, W - 180, 23),
                Font = new Font("Tahoma", 13f, FontStyle.Bold),
                Text = RowTitles[i],
            };
            _details[i] = new Label { Bounds = new Rectangle(158, y + 23, W - 182, 18) };
            _main.Controls.AddRange(new Control[] { _badges[i], title, _details[i] });
            SetRow(i, Mark.Pending, "");
        }

        _summary.Bounds = new Rectangle(24, 456, W - 48, 62);
        _summary.Font = new Font("Tahoma", 13f, FontStyle.Bold);
        _numbers.Bounds = new Rectangle(24, 522, W - 48, 24);
        _numbers.Font = new Font("Tahoma", 12f);
        _saved.Bounds = new Rectangle(24, 548, W - 48, 20);

        _logBox.Multiline = true;
        _logBox.ReadOnly = true;
        _logBox.ScrollBars = ScrollBars.Vertical;
        _logBox.BackColor = Color.White;
        _logBox.Font = new Font("Consolas", 9f);
        _logBox.Bounds = new Rectangle(24, 574, W - 48, H - 574 - 12);

        _main.Controls.AddRange(new Control[]
        {
            _drivers, _refresh, _check, _status, _pick, _backupLabel, _run, _keyOnBtn, _stop,
            _prompt, _summary, _numbers, _saved, _logBox,
        });
    }

    private static void Place(Button b, string text, int x, int y, int w, int h, EventHandler click)
    {
        b.Text = text;
        b.Bounds = new Rectangle(x, y, w, h);
        b.Click += click;
    }

    private void SetRow(int row, Mark mark, string detail)
    {
        _marks[row] = mark;
        Label badge = _badges[row];
        badge.Text = mark switch { Mark.Pass => "PASS", Mark.Fail => "FAIL", Mark.Skipped => "SKIPPED", Mark.Unverified => "UNVERIFIED", _ => "\u2014" };
        badge.BackColor = mark switch { Mark.Pass => Good, Mark.Fail => Bad, Mark.Unverified => Amber, Mark.Skipped => Color.Gainsboro, _ => Color.White };
        badge.ForeColor = mark is Mark.Pass or Mark.Fail or Mark.Unverified ? Color.White : Color.DimGray;
        badge.Font = mark == Mark.Unverified ? _smallBadge : _bigBadge;
        _details[row].Text = detail;
    }

    // ---- cable and backup ------------------------------------------------
    private sealed class DriverItem
    {
        public DriverItem(Driver d) => Driver = d;
        public Driver Driver { get; }
        public override string ToString() => Clean(Driver.Name);
    }

    [SupportedOSPlatform("windows")]
    private void RefreshDrivers()
    {
        _drivers.Items.Clear();
        _driver = null;
        _run.Enabled = false;
        _status.Text = "No cable checked yet.";
        try { foreach (Driver d in Driver.Installed()) _drivers.Items.Add(new DriverItem(d)); }
        catch (Exception e) { Log("Could not read the installed cable list: " + Describe(e)); }
        if (_drivers.Items.Count > 0) _drivers.SelectedIndex = 0;
        else Log("No J2534 cable is installed on this PC.");
    }

    private void CheckCable()
    {
        if (_drivers.SelectedItem is not DriverItem item) { Log("Pick a cable first."); return; }
        Driver d = item.Driver;
        _driver = null;
        _run.Enabled = false;
        if (!d.DllExists) { _status.Text = "Driver file missing."; Log("The driver file for this cable is missing."); return; }
        // Liveness check only: open, read the supply voltage, close. The test opens its own fresh handle later.
        // The cable's version text is deliberately not shown.
        try
        {
            using var pt = new NativePassThru(d.Dll);
            uint dev = pt.Open();
            Log("Opened " + item + ".");
            try { Log($"Supply on OBD pin 16: {pt.ReadVbatt(dev) / 1000.0:0.0} V."); }
            catch (Exception e) { Log("No supply reading: " + Describe(e)); }
            pt.Close(dev);
            _driver = d;
            _status.Text = "Cable OK.";
            _run.Enabled = true;
        }
        catch (Exception e) { _status.Text = "Cable did not open."; Log("Could not open the cable: " + Describe(e)); }
    }

    private void PickBackup()
    {
        using var dlg = new OpenFileDialog { Title = "Pick the backup read (.bin)", Filter = "Backup read (*.bin)|*.bin|All files (*.*)|*.*" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _backup = null;
        _offsets = Array.Empty<int>();
        _backupLabel.Text = "No backup picked (optional). The read-match row will be skipped.";
        try
        {
            long size = new FileInfo(dlg.FileName).Length;
            if (size != Pcm.FlashSize) { Log($"That file is {size:N0} bytes. A backup must be exactly {Pcm.FlashSize:N0} bytes."); return; }
            byte[] data = File.ReadAllBytes(dlg.FileName);
            int[] offsets = SampleOffsets(data);
            if (offsets.Length == 0) { Log("That file is blank (only 00 / FF bytes), so it cannot be used to check a read."); return; }
            _backup = data;
            _offsets = offsets;
            _backupLabel.Text = $"Backup: {Clean(Path.GetFileName(dlg.FileName))} \u2013 {offsets.Length} sample bytes will be compared.";
        }
        catch (Exception e) { Log("Could not read that file: " + e.GetType().Name); }
    }

    // Six places spread over the 256 KB. Bytes that are 00 or FF are skipped: a read that got no answer comes back as FF,
    // and it must never count as a match.
    private static int[] SampleOffsets(byte[] data)
    {
        var picked = new List<int>();
        foreach (int start in new[] { 0x00200, 0x0C000, 0x18000, 0x24000, 0x30000, 0x3C000 })
            for (int off = start; off < data.Length; off++)
                if (data[off] != 0x00 && data[off] != 0xFF)
                {
                    if (!picked.Contains(off)) picked.Add(off);
                    break;
                }
        return picked.ToArray();
    }

    // ---- the test --------------------------------------------------------
    private void StartTest()
    {
        if (_running || _driver is not Driver d) return;
        _running = true;
        _keyOn = false;
        _cancel = false;
        _runLog.Clear();
        _runBytes.Clear();
        _seed = _key = _reply = _lastSample = "";
        _doneMv = uint.MaxValue;
        _samplesOk = 0;
        _runHadBackup = _backup != null;
        _logBox.Clear();
        _summary.Text = _numbers.Text = _saved.Text = "";
        for (int i = 0; i < RowTitles.Length; i++) SetRow(i, Mark.Pending, "");
        if (!_runHadBackup) SetRow(RowRead, Mark.Skipped, "skipped (no backup)");
        SetBusy(true);
        _prompt.Text = "Starting\u2026 leave the key OFF until told.";

        byte[] backup = _backup ?? Array.Empty<byte>();
        int[] offsets = _runHadBackup ? _offsets : Array.Empty<int>();
        _worker = new Thread(() => RunTest(d, backup, offsets)) { IsBackground = true };
        _worker.Start();
    }

    private void SetBusy(bool busy)
    {
        _run.Enabled = !busy && _driver != null;
        _drivers.Enabled = _refresh.Enabled = _check.Enabled = _pick.Enabled = !busy;
        _stop.Enabled = busy;
        _keyOnBtn.Enabled = false;
    }

    // Worker thread.
    private void RunTest(Driver d, byte[] backup, int[] offsets)
    {
        ProbeBResult? result = null;
        string error = "";
        try
        {
            var p = new ProgProtocol();
            using var pt = new NativePassThru(d.Dll);
            using var sci = new SciChannel(new StoppablePassThru(pt, () => _cancel));
            sci.Trace = line => BeginInvokeSafe(() => OnBytes(p, line));
            var probe = new ProbeB(sci, p, JtecKeys.Level3);
            result = probe.Run(KeyOn, line => BeginInvokeSafe(() => OnProbeLog(line)), backup, offsets);
        }
        catch (OperationCanceledException) { error = "Stopped by you."; }
        catch (Exception e) { error = _cancel ? "Stopped by you." : Describe(e); }
        BeginInvokeSafe(() => Finish(result, error));
    }

    private bool KeyOn()
    {
        if (_cancel) throw new OperationCanceledException();
        return _keyOn;
    }

    // Keeps only the request/answer byte lines (never the cable's version text).
    private void OnBytes(ProgProtocol p, string line)
    {
        if (!line.StartsWith("TX ", StringComparison.Ordinal) || line.StartsWith("TX  | RX nothing", StringComparison.Ordinal)) return;
        _runBytes.Add(Clean(line));
        string[] part = line.Split('|');
        if (part.Length < 2) return;
        string tx = part[0].Substring(3).Trim(), rx = part[1].Trim();
        if (rx.StartsWith("RX ", StringComparison.Ordinal)) rx = rx.Substring(3);
        if (tx == p.SeedRequest.ToString("X2")) _seed = rx;
        else if (tx.StartsWith(p.KeySubmit.ToString("X2") + " ", StringComparison.Ordinal)) { _key = tx.Substring(3); _reply = rx; }
    }

    private string UnlockBytes() =>
        _seed.Length == 0 ? "" : $"seed: {_seed}" + (_key.Length == 0 ? "" : $"     key sent: {_key}     reply: {_reply}");

    // Turns the engine's log lines into the live rows. Finish() settles anything still open.
    private void OnProbeLog(string line)
    {
        line = Clean(line);
        Log(line);
        if (line.StartsWith("Turn the ignition ON", StringComparison.Ordinal))
        {
            _prompt.Text = "NOW turn the key ON (engine OFF), then press \u201cKey is ON\u201d.";
            _keyOnBtn.Enabled = !_cancel;
        }
        else if (line.StartsWith("Bootstrap entered", StringComparison.Ordinal)) SetRow(RowBoot, Mark.Pass, "bootstrap entered");
        else if (line.StartsWith("Bootstrap not signalled", StringComparison.Ordinal)) SetRow(RowBoot, Mark.Fail, "the computer did not signal bootstrap");
        else if (line.StartsWith("Unlock: key ", StringComparison.Ordinal))
            SetRow(RowUnlock, line.EndsWith("ACCEPTED", StringComparison.Ordinal) ? Mark.Pass : Mark.Fail, UnlockBytes());
        else if (line.StartsWith("Programming voltage confirmed off", StringComparison.Ordinal)) SetRow(RowVoltage, Mark.Pass, line);
        else if (line.StartsWith("Loader bytes sent", StringComparison.Ordinal)) SetRow(RowUpload, Mark.Pass, "echoed back byte-for-byte");
        else if (line.StartsWith("Run loader", StringComparison.Ordinal))
        {
            // The 22 byte alone could come from the computer's own boot code. Only a matching read turns this green.
            if (line.Contains("(running)")) SetRow(RowRun, Mark.Unverified, "a 22 reply came back; not proof our loader ran");
            else SetRow(RowRun, Mark.Fail, line);
        }
        else if (line.StartsWith("Sample 0x", StringComparison.Ordinal))
        {
            _lastSample = line;
            if (!line.Contains("MISMATCH")) _samplesOk++;
        }
        else if (line.StartsWith("Done. Programming voltage reads ", StringComparison.Ordinal))
        {
            Match m = Regex.Match(line, @"reads (\d+)[.,](\d) V");
            if (m.Success) _doneMv = (uint)(int.Parse(m.Groups[1].Value) * 1000 + int.Parse(m.Groups[2].Value) * 100);
        }
    }

    private void Finish(ProbeBResult? r, string error)
    {
        _running = false;
        bool stopped = _cancel;
        uint finalMv = r != null && r.FinalVoltageMv != uint.MaxValue ? r.FinalVoltageMv : _doneMv;

        if (r != null && _runHadBackup && r.LoaderRan)
        {
            if (r.SampleReadOk)
            {
                SetRow(RowRun, Mark.Pass, "confirmed: it read back bytes that match the backup");
                SetRow(RowRead, Mark.Pass, $"{_samplesOk} of {_offsets.Length} sample bytes match the backup");
            }
            else
                SetRow(RowRead, Mark.Fail, $"at 0x{r.FirstMismatchOffset:X5}: got 0x{r.GotByte:X2}, backup has 0x{r.WantByte:X2}"
                    + (r.GotByte == 0xFF ? "  (FF can also mean no answer)" : ""));
        }

        // The first step that never finished is the one that failed. A stop by the operator is not a failure.
        if (!stopped)
        {
            int open = Array.IndexOf(_marks, Mark.Pending);
            if (open >= 0)
            {
                string why = error.Length > 0 ? error : r?.Note ?? r?.Summary() ?? "did not finish";
                SetRow(open, Mark.Fail, open == RowUnlock && _seed.Length > 0 ? why + "     " + UnlockBytes() : why);
            }
        }

        string summary;
        Color color;
        if (error.Length > 0 || r == null) { summary = "Test stopped: " + error; color = stopped ? Amber : Bad; }
        else if (r.LoaderRan && !_runHadBackup)
        {
            summary = "Unlocked. The loader upload/run could not be confirmed without a backup (read check skipped).";
            color = Amber;
        }
        else
        {
            summary = r.Summary();
            color = r.LoaderRan && r.SampleReadOk ? Good : Bad;
        }

        string volts;
        if (finalMv == uint.MaxValue)
        {
            volts = "Final voltage: could not be read \u2013 unplug the cable.";
            color = Bad;
        }
        else
        {
            volts = $"Final voltage: {finalMv / 1000.0:0.0} V";
            if (finalMv >= VoltageOffCeilingMv)
            {
                volts += "  \u2013 STILL ON. UNPLUG THE CABLE NOW.";
                color = Bad;
                SetRow(RowVoltage, Mark.Fail, volts);
            }
        }
        if (r != null && r.MsPerByte > 0) volts += $"          Read speed: {r.MsPerByte:0.00} ms/byte";

        _summary.Text = Clean(summary);
        _summary.ForeColor = color;
        _numbers.Text = volts;
        _numbers.ForeColor = color == Bad ? Bad : SystemColors.ControlText;
        _prompt.Text = "Finished. Unplug the cable and turn the key OFF before doing anything else.";
        SetBusy(false);
        SaveReport(volts);

        if (_closing != null) Close();
    }

    private void SaveReport(string volts)
    {
        var report = new RunReport();
        report.Section("Jeep PCM test (read-only: unlock + loader)");
        report.Result("Cable", _driver == null ? "none" : Clean(_driver.Name));
        report.Result("Backup", _runHadBackup ? BackupNote() : "none picked");
        report.Section("Results");
        for (int i = 0; i < RowTitles.Length; i++)
            report.Result(RowTitles[i], _badges[i].Text + (_details[i].Text.Length > 0 ? " \u2013 " + Clean(_details[i].Text) : ""));
        report.Result("Unlock bytes", UnlockBytes().Length > 0 ? UnlockBytes() : "none");
        if (_lastSample.Length > 0) report.Result("Last sample", _lastSample);
        report.Result("Summary", _summary.Text);
        report.Line(volts);
        report.Section("Log");
        foreach (string line in _runLog) report.Line(line);
        report.Section("Bytes");
        foreach (string line in _runBytes) report.Line(line);

        string name = $"JeepTest-report-{DateTime.Now:yyyyMMdd-HHmmss}.txt";
        string beside = AppDomain.CurrentDomain.BaseDirectory;
        string documents = SaveFolder.Choose(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), beside);
        foreach (string dir in new[] { beside, documents })
        {
            try
            {
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, name);
                report.Save(path);
                _saved.Text = "Report saved: " + Path.GetFileName(path);   // never the folder: it can hold the user's name
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* try the next folder */ }
        }
        _saved.Text = "The report could not be saved.";
    }

    private string BackupNote()
    {
        using var sha = SHA256.Create();
        string hex = BitConverter.ToString(sha.ComputeHash(_backup!)).Replace("-", "");
        return $"{_backup!.Length} bytes, SHA-256 starts {hex.Substring(0, 8)}, {_offsets.Length} sample bytes";
    }

    // Stop only raises a flag. The worker's next cable call throws, so the test unwinds on its own thread, drops the
    // voltage, and closes the cable. Nothing is torn down underneath a call that is still inside the driver.
    private void RequestStop()
    {
        _cancel = true;
        _stop.Enabled = false;
        _keyOnBtn.Enabled = false;
        _prompt.Text = "Stopping\u2026 if this does not finish within a few seconds, unplug the cable.";
    }

    // Closing mid-test must not end the program before the worker has dropped the voltage. Every close is held back
    // while the test is still running, for up to 5 seconds (after that the driver is stuck and the window may go).
    private void OnClosingWhileBusy(object? sender, FormClosingEventArgs e)
    {
        if (!_running) return;
        RequestStop();
        if (e.CloseReason != CloseReason.UserClosing)
        {
            _worker?.Join(CloseWaitMs);   // Windows is shutting down or similar: wait right here
            return;
        }
        if (_closing == null)
        {
            _closing = Stopwatch.StartNew();
            var limit = new System.Windows.Forms.Timer { Interval = CloseWaitMs + 100 };
            limit.Tick += (_, _) => { limit.Dispose(); Close(); };
            limit.Start();
        }
        if (_closing.ElapsedMilliseconds < CloseWaitMs) e.Cancel = true;
    }

    // ---- text ------------------------------------------------------------
    // Driver error text is free-form and could carry a serial number or a path, so only the call and code are kept.
    private static string Describe(Exception e)
    {
        if (e is PassThruException p)
        {
            int cut = p.Message.IndexOf(" failed", StringComparison.Ordinal);
            string call = cut > 0 ? p.Message.Substring(0, cut) : "cable call";
            return $"{call} failed: {J2534.ErrorName(p.Code)}";
        }
        if (e is DllNotFoundException or BadImageFormatException) return "the cable's driver could not be loaded";
        return e.GetType().Name + ": " + Clean(e.Message);
    }

    private static string Clean(string text)
    {
        text = Regex.Replace(text, @"[A-Za-z]:\\[^\r\n""]*|\\\\[^\r\n""]+", "(path)");
        text = Regex.Replace(text, @"\b(USB|FTDIBUS)\\\S+", "(device)", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"\b(serial( number| no\.?)?|s/n)\b\s*[:#=]?\s*[A-Za-z0-9-]*\d[A-Za-z0-9-]*", "(serial removed)", RegexOptions.IgnoreCase);
        string pc = Environment.MachineName;
        if (pc.Length >= 3) text = Regex.Replace(text, Regex.Escape(pc), "(this PC)", RegexOptions.IgnoreCase);
        return text;
    }

    private void BeginInvokeSafe(Action a)
    {
        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch (InvalidOperationException) { /* window gone */ }
    }

    private void Log(string line)
    {
        if (_running) _runLog.Add(line);
        _logBox.AppendText(line + "\r\n");
    }

    // ---- for CI screenshots only ----
    public void ShowMainForPicture() { _gate.Visible = false; _main.Visible = true; RefreshDrivers(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _cancel = true;
        base.Dispose(disposing);
    }
}
