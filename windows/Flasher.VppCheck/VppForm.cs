using System.Runtime.Versioning;
using JeepFlasher.Core;
using WinTimer = System.Windows.Forms.Timer;

namespace JeepFlasher.VppCheck;

/// <summary>
/// BENCH-ONLY voltage check for the Mongoose. It only asks the cable to put a programming
/// voltage on OBD pin 6 so you can measure it with a meter. It never opens an SCI channel and
/// never sends anything to an engine computer: it has no read or write code at all.
/// The voltage turns itself off after a few seconds, and off again when the window closes.
/// </summary>
public sealed class VppForm : Form
{
    private const int W = 560, H = 440;
    private const int AutoOffSeconds = 20;   // the voltage shuts off on its own after this long

    private readonly Panel _gate = new();
    private readonly Panel _main = new();
    private readonly CheckBox _ack = new();
    private readonly Button _continue = new();

    private readonly ComboBox _drivers = new();
    private readonly Button _refresh = new(), _open = new();
    private readonly Label _status = new(), _supply = new(), _countdown = new(), _readback = new();
    private readonly Button _v12 = new(), _v20 = new(), _off = new();
    private readonly TextBox _logBox = new();
    private readonly WinTimer _tick = new() { Interval = 1000 };

    private NativePassThru? _pt;
    private uint _device;
    private bool _opened;
    private bool _voltageOn;
    private int _secondsLeft;

    public VppForm()
    {
        Text = "Mongoose voltage check (bench only)";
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

        _tick.Tick += OnTick;
        FormClosing += (_, _) => AllOff();
    }

    // ---- warning gate ----------------------------------------------------
    private void BuildGate()
    {
        _gate.Bounds = new Rectangle(0, 0, W, H);
        _gate.BackColor = Color.White;

        var band = new Panel { Bounds = new Rectangle(0, 0, W, 54), BackColor = Color.FromArgb(128, 0, 0) };
        var bandText = new Label
        {
            Text = "Voltage check \u2013 read this first",
            ForeColor = Color.White,
            Font = new Font("Tahoma", 11f, FontStyle.Bold),
            AutoSize = false,
            Bounds = new Rectangle(16, 0, W - 32, 54),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        band.Controls.Add(bandText);

        var body = new Label
        {
            AutoSize = false,
            Bounds = new Rectangle(24, 72, W - 48, 214),
            Text =
                "This tool checks ONE thing: whether your Mongoose can put out the high voltage that "
                + "flashing a computer needs. It asks the cable for a voltage on OBD pin 6 and shows the "
                + "cable's own reading of that pin, so usually no meter is needed.\r\n\r\n"
                + "It does NOT read or write any engine computer. It cannot \u2013 there is no such code in it.\r\n\r\n"
                + "USE IT WITH NO ENGINE COMPUTER CONNECTED:\r\n"
                + "   \u2022  On the bench, OR in the Jeep with the engine computer unplugged.\r\n"
                + "   \u2022  First make sure OBD pin 6 does NOT connect to pin 3.\r\n"
                + "   \u2022  Pin 6 can carry about 20 volts while a check runs. Keep probes off the\r\n"
                + "       other pins so nothing is bridged.\r\n"
                + "   \u2022  The voltage turns itself off after " + AutoOffSeconds + " seconds, and when you close this window.",
        };

        _ack.Bounds = new Rectangle(24, 300, W - 48, 40);
        _ack.Text = "I understand. No engine computer is plugged into this cable, and OBD pin 6 does not reach pin 3.";
        _ack.AutoSize = false;
        _ack.CheckedChanged += (_, _) => _continue.Enabled = _ack.Checked;

        _continue.Bounds = new Rectangle(W - 180, 356, 156, 30);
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

        var step1 = Header("1. Pick the cable, then open it", 12);
        _drivers.DropDownStyle = ComboBoxStyle.DropDownList;
        _drivers.Bounds = new Rectangle(24, 36, 360, 24);
        _refresh.Bounds = new Rectangle(392, 35, 64, 26);
        _refresh.Text = "Refresh";
        _refresh.Click += (_, _) => RefreshDrivers();
        _open.Bounds = new Rectangle(460, 35, 76, 26);
        _open.Text = "Open";
        _open.Click += (_, _) => OpenCable();

        _status.Bounds = new Rectangle(24, 66, W - 48, 18);
        _status.Text = "No cable open.";
        _supply.Bounds = new Rectangle(24, 86, W - 48, 18);
        _supply.ForeColor = Color.FromArgb(0, 0, 160);

        var step2 = Header("2. Put a voltage on pin 6, then read pin 6 with your meter", 116);
        _v12.Bounds = new Rectangle(24, 142, 180, 32);
        _v12.Text = "Put 12 V on pin 6";
        _v12.Enabled = false;
        _v12.Click += (_, _) => PutVoltage(12000);
        _v20.Bounds = new Rectangle(214, 142, 180, 32);
        _v20.Text = "Put 20 V on pin 6";
        _v20.Enabled = false;
        _v20.Click += (_, _) => PutVoltage(20000);
        _off.Bounds = new Rectangle(404, 142, 132, 32);
        _off.Text = "VOLTAGE OFF";
        _off.Enabled = false;
        _off.Click += (_, _) => AllOff();

        _readback.Bounds = new Rectangle(24, 180, W - 48, 22);
        _readback.Font = new Font("Tahoma", 11f, FontStyle.Bold);

        _countdown.Bounds = new Rectangle(24, 204, W - 48, 18);
        _countdown.ForeColor = SystemColors.GrayText;

        var tip = new Label
        {
            AutoSize = false,
            Bounds = new Rectangle(24, 226, W - 48, 30),
            ForeColor = SystemColors.GrayText,
            Text = "The big number is the cable's OWN reading of pin 6 \u2013 no meter needed. "
                 + "Pass = about 20 V (19 V or more) when you press 20 V.",
        };

        _logBox.Multiline = true;
        _logBox.ReadOnly = true;
        _logBox.ScrollBars = ScrollBars.Vertical;
        _logBox.BackColor = Color.White;
        _logBox.Bounds = new Rectangle(24, 258, W - 48, H - 258 - 16);

        _main.Controls.AddRange(new Control[]
        {
            step1, _drivers, _refresh, _open, _status, _supply,
            step2, _v12, _v20, _off, _readback, _countdown, tip, _logBox,
        });
    }

    private static Label Header(string text, int y) => new()
    {
        Text = text,
        Font = new Font("Tahoma", 8.25f, FontStyle.Bold),
        AutoSize = false,
        Bounds = new Rectangle(8, y, W - 16, 20),
        BackColor = SystemColors.Control,
        TextAlign = ContentAlignment.MiddleLeft,
    };

    // ---- actions ---------------------------------------------------------
    [SupportedOSPlatform("windows")]
    private void RefreshDrivers()
    {
        _drivers.Items.Clear();
        try
        {
            foreach (Driver d in Driver.Installed())
                _drivers.Items.Add(d);
        }
        catch (Exception e) { Log("Could not read the installed cable list: " + e.Message); }
        if (_drivers.Items.Count > 0 && _drivers.SelectedIndex < 0) _drivers.SelectedIndex = 0;
        if (_drivers.Items.Count == 0) Log("No J2534 cable is installed on this PC.");
    }

    private void OpenCable()
    {
        AllOff();
        CloseCable();
        if (_drivers.SelectedItem is not Driver d) { Log("Pick a cable first."); return; }
        if (!d.DllExists) { Log("The driver file for this cable is missing: " + d.Dll); return; }
        try
        {
            _pt = new NativePassThru(d.Dll);
            _device = _pt.Open();
            _opened = true;
            _status.Text = "Cable open: " + d.Name + ".";
            Log("Opened " + d.Name + ".");
            try { Log("Cable reports: " + _pt.Version(_device) + "."); }
            catch (Exception e) { Log("(could not read cable version: " + e.Message + ")"); }
            ShowSupply();
            _v12.Enabled = _v20.Enabled = true;
        }
        catch (Exception e)
        {
            Log("Could not open the cable: " + e.Message);
            CloseCable();
        }
    }

    private void ShowSupply()
    {
        if (_pt == null) return;
        try
        {
            double v = _pt.ReadVbatt(_device) / 1000.0;
            _supply.Text = $"Supply voltage the cable sees (OBD pin 16): {v:0.0} V.";
            if (v < 6.0)
                _supply.Text += "  \u2190 looks like no 12 V is reaching the cable. Feed 12 V to the OBD plug first (see steps).";
        }
        catch (Exception e) { _supply.Text = "Supply voltage: could not read (" + e.Message + ")."; }
    }

    private void PutVoltage(uint millivolts)
    {
        if (_pt == null || !_opened) { Log("Open the cable first."); return; }
        try
        {
            _pt.SetProgrammingVoltage(_device, J2534.PROG_PIN_SCI_A, millivolts);
            _voltageOn = true;
            _lastReadV = _loggedV = -1;
            _secondsLeft = AutoOffSeconds;
            _v12.Enabled = _v20.Enabled = false;
            _off.Enabled = true;
            _tick.Start();
            Log($"Asked the cable for {millivolts / 1000.0:0.0} V on pin 6.");
            UpdateCountdown();
            ShowReadback();
        }
        catch (Exception e)
        {
            Log("The cable would not set the voltage: " + e.Message);
            AllOff();
        }
    }

    private bool _readbackUnsupported;
    private double _lastReadV = -1;     // most recent pin-6 reading this run; kept on screen after the voltage turns off
    private double _loggedV = -1;       // last value written to the log, so it isn't logged every tick

    private void ShowReadback()
    {
        if (_pt == null || !_voltageOn) return;
        if (_readbackUnsupported)
        {
            _readback.Text = "This cable won't report its own voltage \u2013 use a meter on pin 6.";
            _readback.ForeColor = SystemColors.ControlText;
            return;
        }
        try
        {
            double v = _pt.ReadProgVoltage(_device) / 1000.0;
            _lastReadV = v;
            _readback.Text = $"Pin 6 now reads about {v:0.0} V (the cable's own reading).";
            _readback.ForeColor = ReadColor(v);
            // Write it to the log so the number survives after the voltage auto-turns-off.
            if (_loggedV < 0 || Math.Abs(v - _loggedV) >= 0.2) { Log($"Pin 6 reading: {v:0.0} V."); _loggedV = v; }
        }
        catch (Exception e)
        {
            _readbackUnsupported = true;
            _readback.Text = "This cable won't report its own voltage \u2013 use a meter on pin 6.";
            _readback.ForeColor = SystemColors.ControlText;
            Log("(cable has no voltage readback: " + e.Message + ")");
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        _secondsLeft--;
        if (_secondsLeft <= 0) { AllOff(); Log("Voltage turned off automatically."); return; }
        UpdateCountdown();
        ShowReadback();
    }

    private void UpdateCountdown() =>
        _countdown.Text = _voltageOn ? $"Voltage ON \u2013 turns off in {_secondsLeft} s. Press VOLTAGE OFF to stop now." : "";

    private void AllOff()
    {
        _tick.Stop();
        bool wasOn = _voltageOn;
        if (_pt != null && _voltageOn)
        {
            try
            {
                _pt.SetProgrammingVoltage(_device, J2534.PROG_PIN_SCI_A, J2534.VOLTAGE_OFF);
                // Confirm pin 6 actually dropped (not just that the command was accepted).
                if (!_readbackUnsupported)
                    try
                    {
                        double off = _pt.ReadProgVoltage(_device) / 1000.0;
                        Log(off > 5.0
                            ? $"WARNING: pin 6 still reads {off:0.0} V after off \u2013 unplug the cable from USB."
                            : $"Confirmed: pin 6 released ({off:0.0} V).");
                    }
                    catch { /* readback not supported; the off command still went */ }
            }
            catch (Exception e) { Log("(trouble turning the voltage off: " + e.Message + ")"); }
        }
        // A computer that was powered during a 20 V check can latch into bootstrap mode and won't run or read.
        if (wasOn) Log("If an engine computer was connected, cycle its key (off, then on) before it will run or read.");
        _voltageOn = false;
        _countdown.Text = "";
        // Keep the last reading on screen (and in the log) so it doesn't vanish when the voltage turns off.
        if (_lastReadV >= 0)
        {
            _readback.Text = $"Last reading: {_lastReadV:0.0} V on pin 6 (voltage now off).";
            _readback.ForeColor = ReadColor(_lastReadV);
            Log($"Voltage off. Last pin 6 reading: {_lastReadV:0.0} V.");
            _lastReadV = -1;
        }
        else _readback.Text = "";
        _off.Enabled = false;
        if (_opened) _v12.Enabled = _v20.Enabled = true;
    }

    private static Color ReadColor(double v) =>
        v >= 19.0 ? Color.FromArgb(0, 128, 0) : v >= 13.0 ? Color.FromArgb(180, 120, 0) : Color.FromArgb(160, 0, 0);

    private void CloseCable()
    {
        if (_pt != null)
        {
            try { if (_opened) _pt.Close(_device); } catch { /* closing anyway */ }
            _pt.Dispose();
            _pt = null;
        }
        _opened = false;
        _v12.Enabled = _v20.Enabled = _off.Enabled = false;
    }

    private void Log(string line) => _logBox.AppendText(line + "\r\n");

    // ---- for CI screenshots only ----
    public void ShowMainForPicture() { _gate.Visible = false; _main.Visible = true; }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { AllOff(); CloseCable(); _tick.Dispose(); }
        base.Dispose(disposing);
    }
}
