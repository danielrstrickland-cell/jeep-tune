using System.Diagnostics;
using System.Runtime.Versioning;
using JeepFlasher.Core;

namespace JeepFlasher.ProbeA;

/// <summary>
/// PROBE A screen. It runs the flash-safe programming-mode probe: enter bootstrap, do the loader handshake, and try
/// the seed/key unlock — then stop. It has NO erase/write code and uploads no kernel, so it cannot change the flash
/// (see <see cref="JeepFlasher.Core.ProbeA"/>). It only ever uses the bootstrap entry voltage, never the 20 V flash
/// voltage, drops the voltage as soon as the computer is in bootstrap, and turns it off when the window closes.
/// </summary>
public sealed class ProbeForm : Form
{
    private const int W = 620, H = 560;

    private readonly Panel _gate = new();
    private readonly Panel _main = new();
    private readonly CheckBox _ack = new();
    private readonly Button _continue = new();

    private readonly ComboBox _drivers = new();
    private readonly Button _refresh = new(), _check = new();
    private readonly Label _status = new();
    private readonly Button _start = new(), _keyOnBtn = new(), _stop = new();
    private readonly Label _summary = new();
    private readonly TextBox _logBox = new();

    private Driver? _driver;
    private volatile bool _keyOn;
    private volatile bool _cancel;
    private volatile bool _running;
    private NativePassThru? _activePt;

    public ProbeForm()
    {
        Text = "Probe A \u2013 bootstrap + unlock check (no write)";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(W, H);
        Font = new Font("Tahoma", 8.25f);
        BackColor = SystemColors.Control;

        BuildGate();
        BuildMain();
        Controls.Add(_main);
        Controls.Add(_gate);
        _main.Visible = false;

        FormClosing += (_, _) => { _cancel = true; ForceVoltageOff(); };
    }

    // ---- warning gate ----------------------------------------------------
    private void BuildGate()
    {
        _gate.Bounds = new Rectangle(0, 0, W, H);
        _gate.BackColor = Color.White;

        var band = new Panel { Bounds = new Rectangle(0, 0, W, 54), BackColor = Color.FromArgb(0, 70, 140) };
        band.Controls.Add(new Label
        {
            Text = "Probe A \u2013 read this first",
            ForeColor = Color.White,
            Font = new Font("Tahoma", 11f, FontStyle.Bold),
            AutoSize = false,
            Bounds = new Rectangle(16, 0, W - 32, 54),
            TextAlign = ContentAlignment.MiddleLeft,
        });

        var body = new Label
        {
            AutoSize = false,
            Bounds = new Rectangle(24, 72, W - 48, 300),
            Text =
                "This checks whether the computer will enter programming (bootstrap) mode, answer the loader, and "
                + "accept an unlock key. Then it STOPS.\r\n\r\n"
                + "It does NOT and CANNOT change the computer's memory. It uploads no program and sends no erase "
                + "or write command \u2013 there is no such code in it. It uses only the lower bootstrap voltage, never "
                + "the higher flash voltage, drops the voltage as soon as the computer is in bootstrap, and reads it "
                + "back to confirm it is off.\r\n\r\n"
                + "It submits the key only ONCE, so it cannot lock the computer out by guessing.\r\n\r\n"
                + "AFTERWARD the computer stays in bootstrap until you power it down. To get it running normally again:\r\n"
                + "   \u2022  Unplug the cable from the OBD port, turn the key OFF.\r\n"
                + "   \u2022  Key ON \u2013 you should see the check-engine light and hear the fuel pump prime for a second.\r\n"
                + "   \u2022  If not, disconnect the battery negative for about 30 seconds, reconnect, then key ON again.",
        };

        _ack.Bounds = new Rectangle(24, 388, W - 48, 56);
        _ack.Text = "I understand this only probes bootstrap and the unlock. It writes nothing. A verified backup and a "
                  + "separate go are still needed before any real write.";
        _ack.AutoSize = false;
        _ack.CheckedChanged += (_, _) => _continue.Enabled = _ack.Checked;

        _continue.Bounds = new Rectangle(W - 180, H - 48, 156, 30);
        _continue.Text = "Continue";
        _continue.Enabled = false;
        _continue.Click += (_, _) => { _gate.Visible = false; _main.Visible = true; RefreshDrivers(); };

        _gate.Controls.Add(band);
        _gate.Controls.Add(body);
        _gate.Controls.Add(_ack);
        _gate.Controls.Add(_continue);
    }

    // ---- main panel ------------------------------------------------------
    private void BuildMain()
    {
        _main.Bounds = new Rectangle(0, 0, W, H);

        var step1 = Header("1. Pick the cable, then check it", 12);
        _drivers.DropDownStyle = ComboBoxStyle.DropDownList;
        _drivers.Bounds = new Rectangle(24, 36, 400, 24);
        _refresh.Bounds = new Rectangle(432, 35, 72, 26);
        _refresh.Text = "Refresh";
        _refresh.Click += (_, _) => RefreshDrivers();
        _check.Bounds = new Rectangle(512, 35, 84, 26);
        _check.Text = "Check";
        _check.Click += (_, _) => CheckCable();

        _status.Bounds = new Rectangle(24, 66, W - 48, 18);
        _status.Text = "No cable checked yet.";

        var step2 = Header("2. Run the probe", 96);
        _start.Bounds = new Rectangle(24, 122, 220, 34);
        _start.Text = "Start probe";
        _start.Enabled = false;
        _start.Click += (_, _) => StartProbe();

        _keyOnBtn.Bounds = new Rectangle(256, 122, 160, 34);
        _keyOnBtn.Text = "The key is ON";
        _keyOnBtn.Enabled = false;
        _keyOnBtn.Click += (_, _) => { _keyOn = true; _keyOnBtn.Enabled = false; };

        _stop.Bounds = new Rectangle(428, 122, 168, 34);
        _stop.Text = "STOP / VOLTAGE OFF";
        _stop.Enabled = false;
        _stop.Click += (_, _) => { _cancel = true; ForceVoltageOff(); };

        _summary.Bounds = new Rectangle(24, 166, W - 48, 40);
        _summary.Font = new Font("Tahoma", 9.5f, FontStyle.Bold);

        _logBox.Multiline = true;
        _logBox.ReadOnly = true;
        _logBox.ScrollBars = ScrollBars.Vertical;
        _logBox.BackColor = Color.White;
        _logBox.Font = new Font("Consolas", 8.5f);
        _logBox.Bounds = new Rectangle(24, 212, W - 48, H - 212 - 16);

        _main.Controls.AddRange(new Control[] { step1, _drivers, _refresh, _check, _status, step2, _start, _keyOnBtn, _stop, _summary, _logBox });
    }

    private static Label Header(string text, int y) => new()
    {
        Text = text,
        Font = new Font("Tahoma", 8.25f, FontStyle.Bold),
        AutoSize = false,
        Bounds = new Rectangle(8, y, W - 16, 20),
        TextAlign = ContentAlignment.MiddleLeft,
    };

    // ---- actions ---------------------------------------------------------
    [SupportedOSPlatform("windows")]
    private void RefreshDrivers()
    {
        _drivers.Items.Clear();
        try { foreach (Driver d in Driver.Installed()) _drivers.Items.Add(d); }
        catch (Exception e) { Log("Could not read the installed cable list: " + e.Message); }
        if (_drivers.Items.Count > 0 && _drivers.SelectedIndex < 0) _drivers.SelectedIndex = 0;
        if (_drivers.Items.Count == 0) Log("No J2534 cable is installed on this PC.");
    }

    private void CheckCable()
    {
        if (_drivers.SelectedItem is not Driver d) { Log("Pick a cable first."); return; }
        if (!d.DllExists) { Log("The driver file for this cable is missing: " + d.Dll); return; }
        // Liveness check only: open, read version + supply, close. The probe opens its own fresh handle later.
        try
        {
            using var pt = new NativePassThru(d.Dll);
            uint dev = pt.Open();
            Log("Opened " + d.Name + ".");
            try { Log("Cable reports: " + pt.Version(dev) + "."); } catch (Exception e) { Log("(no version: " + e.Message + ")"); }
            try { Log($"Supply on OBD pin 16: {pt.ReadVbatt(dev) / 1000.0:0.0} V."); } catch (Exception e) { Log("(no supply reading: " + e.Message + ")"); }
            pt.Close(dev);
            _driver = d;
            _status.Text = "Cable OK: " + d.Name + ". Ready to probe.";
            _start.Enabled = true;
        }
        catch (Exception e) { Log("Could not open the cable: " + e.Message); _start.Enabled = false; }
    }

    private void StartProbe()
    {
        if (_running || _driver is not Driver d) return;
        _running = true;
        _keyOn = false;
        _cancel = false;
        _summary.Text = "";
        _summary.ForeColor = SystemColors.ControlText;
        _start.Enabled = false;
        _check.Enabled = false;
        _refresh.Enabled = false;
        _keyOnBtn.Enabled = true;
        _stop.Enabled = true;
        Log("----");
        Log("Starting Probe A. When the log says so, turn the key ON, then press \u201cThe key is ON\u201d.");

        var worker = new System.Threading.Thread(() => RunProbe(d)) { IsBackground = true };
        worker.Start();
    }

    private void RunProbe(Driver d)
    {
        ProbeResult? result = null;
        string error = "";
        NativePassThru? pt = null;
        try
        {
            pt = new NativePassThru(d.Dll);
            _activePt = pt;
            var sci = new SciChannel(pt);
            var probe = new JeepFlasher.Core.ProbeA(sci, new ProgProtocol(), JtecKeys.Level3);
            result = probe.Run(() => !_cancel && _keyOn, SafeLog);
        }
        catch (Exception e) { error = e.Message; }
        finally
        {
            _activePt = null;
            try { pt?.Dispose(); } catch { /* disposing anyway */ }
        }
        BeginInvokeSafe(() => Finish(result, error));
    }

    private void Finish(ProbeResult? result, string error)
    {
        _running = false;
        _keyOnBtn.Enabled = false;
        _stop.Enabled = false;
        _check.Enabled = true;
        _refresh.Enabled = true;
        _start.Enabled = _driver != null;
        if (error.Length > 0)
        {
            _summary.Text = "The probe stopped with an error: " + error;
            _summary.ForeColor = Color.FromArgb(160, 0, 0);
            Log("Error: " + error);
        }
        else if (result != null)
        {
            _summary.Text = result.Summary();
            _summary.ForeColor = result.KeyAccepted ? Color.FromArgb(0, 128, 0)
                : result.BootstrapEntered ? Color.FromArgb(180, 120, 0) : SystemColors.ControlText;
        }
        Log("The computer is now in bootstrap. Unplug the cable and cycle the key (see the warning page) before it will run or read.");
    }

    // STOP or window-close: tear the cable handle down. Closing the device makes the driver release any programming
    // voltage at once, and it ends any wait the probe is in. (The probe's own finally also drops the voltage.)
    private void ForceVoltageOff()
    {
        NativePassThru? pt = _activePt;
        _activePt = null;
        if (pt == null) return;
        try { pt.Dispose(); } catch { /* tearing down anyway */ }
    }

    private void SafeLog(string line) => BeginInvokeSafe(() => Log(line));

    private void BeginInvokeSafe(Action a)
    {
        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch { /* window gone */ }
    }

    private void Log(string line) => _logBox.AppendText(line + "\r\n");

    // ---- for CI screenshots only ----
    public void ShowMainForPicture() { _gate.Visible = false; _main.Visible = true; RefreshDrivers(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _cancel = true; ForceVoltageOff(); }
        base.Dispose(disposing);
    }
}
