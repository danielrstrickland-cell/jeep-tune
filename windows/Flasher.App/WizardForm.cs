using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using JeepFlasher.Core;

namespace JeepFlasher.App;

/// <summary>The whole program: a Windows 2000/XP style wizard. Connect, identify, read, verify. Writing is not in this version.</summary>
public sealed class WizardForm : Form
{
    private const int W = 560, H = 400, HeaderH = 58, FooterH = 46, SideW = 164;

    private readonly Panel _header = new(), _side = new(), _body = new();
    private readonly Label _title = new(), _subtitle = new();
    private readonly Button _back = new(), _next = new(), _cancel = new();
    private readonly List<Page> _pages = new();
    private int _page;

    // state
    private LinkSession? _link;
    private SciChannel? _sci => _link?.Channel;
    private Pcm? _pcm => _link?.Pcm;
    private bool _relink;                       // the last run ended in an error: connect afresh before the next one
    private byte[]? _reference;                 // the dongle backup to compare with, picked by the user, only ever read
    private List<ReadMethod>? _methods;         // from the speed test, fastest first
    private readonly List<MethodResult> _speeds = new();
    private int _repeatLimit = ReadJob.TroubleLimit;
    private ReadStats? _stats;
    private RunResult? _result;
    private DateTime _runStart, _loadAt, _loadLogged;
    private readonly HostLoad _load = new();
    private string _laptop = "";
    private readonly Queue<(DateTime At, int Done)> _recent = new();
    private string _logPath = "";
    private readonly StringBuilder _unsaved = new();
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    private string _part = "";
    private byte[]? _image;
    private string _imagePath = "";
    private bool _secondReadMatches, _secondPending;
    private bool _backupVerified;
    private double _lastVolts;
    private byte[]? _writeImage;
    private string _writeImagePath = "";
    private readonly ProgProtocol _proto = new();
    private CancellationTokenSource? _stop;
    private bool _busy;
    private readonly StringBuilder _log = new();

    // controls that pages share
    private readonly ListBox _drivers = new();
    private readonly ComboBox _pins = new();
    private readonly Label _linkStatus = new();
    private readonly TextBox _linkLog = new();
    private readonly Button _saveLog = new(), _retest = new();
    private readonly Label _readFile = new(), _readStatus = new(), _refFile = new();
    private readonly Button _pickRef = new(), _showResult = new();
    private readonly ProgressBar _bar = new();
    private readonly Button _startStop = new();
    private readonly TextBox _verify = new();
    private readonly Button _compare = new(), _readAgain = new();
    private readonly Label _writeFile = new(), _writeStatus = new();
    private readonly TextBox _writeChecks = new(), _confirm = new();
    private readonly Button _pickWrite = new(), _writeBtn = new(), _popsBtn = new();
    private readonly ProgressBar _writeBar = new();

    private sealed record Page(string Title, string Subtitle, Panel Panel, bool Welcome = false);

    public int PageCount => _pages.Count;

    public WizardForm()
    {
        Text = "Jeep Flasher 0.4";
        Font = new Font("Tahoma", 8.25f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(W, H);
        BackColor = SystemColors.Control;

        _header.SetBounds(0, 0, W, HeaderH);
        _header.BackColor = SystemColors.Window;
        _title.SetBounds(20, 10, W - 40, 16);
        _title.Font = new Font(Font, FontStyle.Bold);
        _subtitle.SetBounds(40, 28, W - 60, 26);
        _header.Controls.Add(_title);
        _header.Controls.Add(_subtitle);
        _header.Paint += (_, e) => Etch(e.Graphics, 0, _header.Height - 2, _header.Width);

        _side.SetBounds(0, 0, SideW, H - FooterH);
        _side.Paint += PaintSide;

        _body.SetBounds(0, HeaderH, W, H - HeaderH - FooterH);

        var footer = new Panel();
        footer.SetBounds(0, H - FooterH, W, FooterH);
        footer.Paint += (_, e) => Etch(e.Graphics, 0, 0, footer.Width);
        Btn(_back, "< &Back", W - 257, 12, (_, _) => Go(-1));
        Btn(_next, "&Next >", W - 182, 12, (_, _) => Go(+1));
        Btn(_cancel, "Cancel", W - 95, 12, (_, _) => Close());
        footer.Controls.AddRange(new Control[] { _back, _next, _cancel });
        AcceptButton = _next;
        CancelButton = _cancel;

        Controls.AddRange(new Control[] { _header, _side, _body, footer });
        BuildPages();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ShowPage(0);
        FormClosing += OnClosing;
        _tick.Tick += (_, _) => { ShowLive(); SaveUnsavedLog(); };
        _tick.Start();
    }

    // ---------- look

    private static void Etch(Graphics g, int x, int y, int w)
    {
        g.DrawLine(SystemPens.ControlDark, x, y, x + w, y);
        g.DrawLine(SystemPens.ControlLightLight, x, y + 1, x + w, y + 1);
    }

    private void PaintSide(object? sender, PaintEventArgs e)
    {
        Rectangle r = _side.ClientRectangle;
        using var b = new LinearGradientBrush(r, Color.FromArgb(0, 0, 128), Color.FromArgb(16, 132, 208), 90f);
        e.Graphics.FillRectangle(b, r);
        using var big = new Font("Tahoma", 16f, FontStyle.Bold);
        float k = e.Graphics.DpiX / 96f;   // Graphics.DpiX works on both net8 and net46 (Control.DeviceDpi is 4.7+)
        e.Graphics.DrawString("Jeep\nFlasher", big, Brushes.White, 14 * k, 18 * k);
        e.Graphics.DrawString("JTEC engine computer\nread and verify", Font, Brushes.White, 16 * k, 84 * k);
        e.Graphics.DrawString("Read \u00b7 verify \u00b7 write", Font, Brushes.White, 16 * k, r.Height - 28 * k);
    }

    private static void Btn(Button b, string text, int x, int y, EventHandler click)
    {
        b.Text = text;
        b.SetBounds(x, y, 75, 23);
        b.FlatStyle = FlatStyle.System;
        b.Click += click;
    }

    private static Label Para(Panel p, string text, int x, int y, int w, int h)
    {
        var l = new Label { Text = text };
        l.SetBounds(x, y, w, h);
        p.Controls.Add(l);
        return l;
    }

    // ---------- pages

    private Panel NewPanel(bool welcome = false)
    {
        var p = new Panel { Visible = false };
        if (welcome) { p.SetBounds(SideW, 0, W - SideW, H - FooterH); p.BackColor = SystemColors.Window; }
        else p.SetBounds(0, 0, W, H - HeaderH - FooterH);
        return p;
    }

    private void BuildPages()
    {
        // 1 welcome
        Panel p = NewPanel(true);
        var hello = Para(p, "Welcome to the Jeep Flasher Wizard", 16, 16, 360, 44);
        hello.Font = new Font("Verdana", 12f, FontStyle.Bold);
        Para(p, "This wizard reads the whole memory of the Jeep's engine computer through the Mongoose cable, "
                + "saves it as a file, and checks it against your stock backup.", 16, 70, 360, 44);
        Para(p, "Before you continue:\n\n"
                + "  \u2022  Install the Mongoose driver from Drew Technologies.\n"
                + "  \u2022  Plug the cable into the laptop and the Jeep.\n"
                + "  \u2022  Key ON, engine OFF. Laptop on its charger.\n"
                + "  \u2022  Use a battery charger on the Jeep: the read takes a while.", 16, 122, 360, 100);
        Para(p, "Reading and verifying work now. Writing is built and gated: it stays locked until a verified backup "
                + "exists and its protocol has been confirmed for this computer on the real cable.", 16, 232, 360, 44);
        Para(p, "To continue, click Next.", 16, 320, 360, 16);
        _pages.Add(new Page("", "", p, true));
        Controls.Add(p);

        // 2 cable
        p = NewPanel();
        Para(p, "Cables installed on this computer:", 40, 14, 400, 16);
        _drivers.SetBounds(40, 34, 480, 108);
        _drivers.IntegralHeight = false;
        p.Controls.Add(_drivers);
        Para(p, "Connector pins:", 40, 160, 100, 16);
        _pins.SetBounds(140, 156, 380, 21);
        _pins.DropDownStyle = ComboBoxStyle.DropDownList;
        _pins.Items.Add("SCI A engine (pins 6 and 7) - the usual one for this Jeep");
        _pins.Items.Add("SCI B engine (pins 12 and 7)");
        _pins.SelectedIndex = 0;
        p.Controls.Add(_pins);
        Para(p, "Leave the pins on SCI A unless a link test fails and you are told to try B.\n\n"
                + "No cable in the list? Install the Mongoose driver, then click Back and Next.", 40, 190, 480, 60);
        AddBody(p, "Choose the Cable", "Pick the Mongoose from the list of installed cable drivers.");

        // 3 link
        p = NewPanel();
        _linkStatus.SetBounds(40, 12, 480, 64);
        p.Controls.Add(_linkStatus);
        _linkLog.SetBounds(40, 80, 480, 164);
        _linkLog.Multiline = true;
        _linkLog.ReadOnly = true;
        _linkLog.ScrollBars = ScrollBars.Vertical;
        _linkLog.Font = new Font("Courier New", 8.25f);
        _linkLog.BackColor = SystemColors.Window;
        p.Controls.Add(_linkLog);
        Btn(_retest, "&Test again", 40, 254, (_, _) => StartLinkTest());
        Btn(_saveLog, "&Save log...", 122, 254, (_, _) => SaveLog());
        p.Controls.AddRange(new Control[] { _retest, _saveLog });
        AddBody(p, "Connect and Identify", "The wizard opens the cable and asks the engine computer for its part number.");

        // 4 read
        p = NewPanel();
        _readFile.SetBounds(40, 6, 480, 16);
        _readFile.AutoEllipsis = true;
        p.Controls.Add(_readFile);
        Btn(_pickRef, "&Backup file...", 40, 26, (_, _) => PickReference());
        _pickRef.Width = 100;
        _refFile.SetBounds(148, 30, 372, 16);
        _refFile.AutoEllipsis = true;
        _refFile.Text = "Optional: your dongle backup, compared byte by byte while it reads.";
        p.Controls.AddRange(new Control[] { _pickRef, _refFile });
        _bar.SetBounds(40, 58, 480, 18);
        _bar.Maximum = Pcm.FlashSize;
        _bar.Style = ProgressBarStyle.Blocks;
        p.Controls.Add(_bar);
        _readStatus.SetBounds(40, 82, 480, 146);
        _readStatus.Font = new Font("Courier New", 8.25f);
        _readStatus.UseMnemonic = false;
        p.Controls.Add(_readStatus);
        Btn(_startStop, "&Start", 40, 231, (_, _) => StartOrStopRead(_secondPending));
        Btn(_showResult, "Show &results", 122, 231, (_, _) => ShowResult());
        _showResult.Width = 100;
        _showResult.Enabled = false;
        p.Controls.AddRange(new Control[] { _startStop, _showResult });
        Para(p, "Start runs a speed test, then the read. You can stop at any time; it continues from there. "
                + "Keep the key ON and do not start the engine.", 40, 260, 480, 42);
        AddBody(p, "Read the Engine Computer", "All 256 KB are read one byte at a time. The time left is measured while it runs.");

        // 5 verify
        p = NewPanel();
        _verify.SetBounds(40, 12, 480, 232);
        _verify.Multiline = true;
        _verify.ReadOnly = true;
        _verify.ScrollBars = ScrollBars.Vertical;
        _verify.BackColor = SystemColors.Window;
        p.Controls.Add(_verify);
        Btn(_compare, "&Compare with a file...", 40, 254, (_, _) => CompareWithFile());
        _compare.Width = 140;
        Btn(_readAgain, "&Read again to confirm", 188, 254, (_, _) => { _secondPending = true; ShowPage(3); StartOrStopRead(true); });
        _readAgain.Width = 140;
        p.Controls.AddRange(new Control[] { _compare, _readAgain });
        AddBody(p, "Verify the Read", "The file is checked against your stock backup and the computer's own checksum.");

        // 6 write (gated)
        p = NewPanel();
        Btn(_pickWrite, "Choose &image...", 40, 12, (_, _) => PickWriteImage());
        _pickWrite.Width = 120;
        _writeFile.SetBounds(168, 15, 352, 16);
        p.Controls.Add(_pickWrite);
        p.Controls.Add(_writeFile);
        _writeChecks.SetBounds(40, 40, 480, 150);
        _writeChecks.Multiline = true;
        _writeChecks.ReadOnly = true;
        _writeChecks.ScrollBars = ScrollBars.Vertical;
        _writeChecks.Font = new Font("Courier New", 8.25f);
        _writeChecks.BackColor = SystemColors.Window;
        p.Controls.Add(_writeChecks);
        Para(p, "To arm, type:  WRITE <part number>", 40, 196, 300, 16);
        _confirm.SetBounds(40, 214, 200, 21);
        _confirm.TextChanged += (_, _) => RefreshWriteChecks();
        p.Controls.Add(_confirm);
        Btn(_writeBtn, "&Write", 250, 213, (_, _) => { if (_busy) _stop?.Cancel(); else StartWrite(); });
        _writeBtn.Enabled = false;
        p.Controls.Add(_writeBtn);
        Btn(_popsBtn, "&Pops wizard...", 400, 213, (_, _) => MakePopsFile());
        _popsBtn.Width = 120;
        p.Controls.Add(_popsBtn);
        _writeBar.SetBounds(40, 246, 480, 18);
        _writeBar.Maximum = Pcm.FlashSize;
        p.Controls.Add(_writeBar);
        _writeStatus.SetBounds(40, 270, 480, 16);
        p.Controls.Add(_writeStatus);
        AddBody(p, "Write the Engine Computer", "Erases and rewrites all 256 KB, then reads it back to prove it took.");
    }

    private void AddBody(Panel p, string title, string subtitle)
    {
        _pages.Add(new Page(title, subtitle, p));
        _body.Controls.Add(p);
    }

    private void ShowPage(int i)
    {
        _page = i;
        Page pg = _pages[i];
        foreach (Page other in _pages) other.Panel.Visible = other == pg;
        _header.Visible = _body.Visible = !pg.Welcome;
        _side.Visible = pg.Welcome;
        _title.Text = pg.Title;
        _subtitle.Text = pg.Subtitle;
        _next.Text = i == _pages.Count - 1 ? "Finish" : "&Next >";
        if (i == 5) RefreshWriteChecks();
        UpdateButtons();
    }

    /// <summary>For the CI pictures only: shows a page without running its work.</summary>
    public void ShowPageForPicture(int i)
    {
        ShowPage(i);
        if (i == 1) { _drivers.Items.Clear(); _drivers.Items.Add("(installed cable drivers are listed here)"); }
        if (i == 3)
        {
            _readFile.Text = "Saved to: (your Documents)\\JeepFlasher\\pcm-56041519-read.bin";
            _bar.Value = 96000;
            _readStatus.Text = LiveText(new ReadStats
            {
                Doing = "Reading (EXAMPLE PICTURE)", MethodName = "Example method", Done = 96000, StartedAt = 9216, Compared = 96000, Millivolts = 12400,
            }, TimeSpan.FromMinutes(100), 100, "50% busy (this program 5%), 1600 of 1600 MHz");
        }
        _next.Enabled = true;
    }

    private void UpdateButtons()
    {
        _back.Enabled = _page > 0 && !_busy;
        bool canNext = _page switch
        {
            1 => _drivers.SelectedItem is Driver,
            2 => _pcm?.Shape != null,
            3 => _image != null,
            _ => true,
        };
        _next.Enabled = canNext && !_busy;
        _retest.Enabled = !_busy;
        _compare.Enabled = _readAgain.Enabled = !_busy && _image != null;
        _pickRef.Enabled = !_busy;
        _showResult.Enabled = !_busy && _result != null;
    }

    private void Go(int dir)
    {
        if (_busy) return;
        int to = _page + dir;
        if (to >= _pages.Count) { Close(); return; }
        if (to < 0) return;
        ShowPage(to);
        if (dir > 0 && to == 1) ListDrivers();
        if (dir > 0 && to == 2) StartLinkTest();
        if (dir > 0 && to == 3) PrepareRead();
        if (dir > 0 && to == 4) ShowVerify(null);
        if (dir > 0 && to == 5) PrepareWrite();
    }

    // ---------- cable list

    private void ListDrivers()
    {
        _drivers.Items.Clear();
        List<Driver> found;
        try { found = Driver.Installed(); }
        catch (Exception e) { found = new(); Log("driver list: " + e.Message); }
        foreach (Driver d in found) _drivers.Items.Add(d);
        if (found.Count == 0) _drivers.Items.Add("(no J2534 cable driver is installed)");
        int pick = found.FindIndex(d => d.Name.IndexOf("Mongoose", StringComparison.OrdinalIgnoreCase) >= 0);
        if (pick < 0 && found.Count == 1) pick = 0;
        _drivers.SelectedIndexChanged -= DriverPicked;
        _drivers.SelectedIndexChanged += DriverPicked;
        if (pick >= 0) _drivers.SelectedIndex = pick;
        UpdateButtons();
    }

    private void DriverPicked(object? s, EventArgs e) => UpdateButtons();

    // ---------- link test

    /// <summary>For the log file and the saved log only. Used for single requests, which must not cost screen time.</summary>
    private void LogQuiet(string line)
    {
        string stamped = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + line;
        lock (_log) { _log.AppendLine(stamped); _unsaved.AppendLine(stamped); }
    }

    private void Log(string line)
    {
        LogQuiet(line);
        if (IsHandleCreated) BeginInvoke(() => { if (_linkLog.TextLength < 60000) _linkLog.AppendText(line + "\r\n"); });
    }

    /// <summary>The log saves itself next to the program (the flash drive), or in Documents when that is read-only.</summary>
    private void SaveUnsavedLog()
    {
        string text;
        lock (_log)
        {
            if (_unsaved.Length == 0) return;
            text = _unsaved.ToString();
            _unsaved.Clear();
        }
        string name = $"jeepflasher-log-{DateTime.Now:yyyyMMdd-HHmmss}.txt";
        foreach (string path in _logPath.Length > 0 ? new[] { _logPath } : new[] { Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name), Path.Combine(Folder(), name) })
        {
            try { File.AppendAllText(path, text); _logPath = path; return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* try the next place */ }
        }
        // Nowhere to write just now (drive pulled or full): keep the text for the next try.
        lock (_log) _unsaved.Insert(0, text);
        _logPath = "";
    }

    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);
    private bool _fine;
    private void FineClock(bool on)
    {
        if (on == _fine) return;
        _fine = on;
        if (on) timeBeginPeriod(1); else timeEndPeriod(1);
    }

    /// <summary>The Drew Tech driver can write its own debug log. If it does, that slows every call, so it is worth knowing.</summary>
    private void NoteDriverLogs()
    {
        try
        {
            var dir = new DirectoryInfo(@"C:\DrewTech\Logs");
            if (!dir.Exists) { Log("driver debug logs: no folder"); return; }
            foreach (FileInfo f in dir.GetFiles().OrderByDescending(f => f.LastWriteTime).Take(5))
                Log($"driver debug log: {f.Name}, {f.Length:N0} bytes, last written {f.LastWriteTime:yyyy-MM-dd HH:mm}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log("driver debug logs: " + e.Message); }
    }

    private void CloseCable()
    {
        _link?.Close();
        _link = null;
        FineClock(false);
    }

    private void StartLinkTest()
    {
        if (_busy || _drivers.SelectedItem is not Driver driver) return;
        _busy = true;
        _linkLog.Clear();
        _linkStatus.Text = "Opening the cable and asking the engine computer for its part number...";
        UpdateButtons();
        uint protocol = _pins.SelectedIndex == 1 ? J2534.SCI_B_ENGINE : J2534.SCI_A_ENGINE;
        Task.Run(() =>
        {
            string status;
            try
            {
                CloseCable();
                Log($"driver: {driver.Name} ({driver.Dll})");
                if (!driver.DllExists) throw new LinkException("The driver file is missing: " + driver.Dll);
                NoteDriverLogs();
                _link = new LinkSession(() => new NativePassThru(driver.Dll), protocol, Log)
                {
                    Setup = c => { c.FineClock = FineClock; c.Answered = () => _stats?.Good(); c.Watch = LogQuiet; c.WatchFrom(64, 300); },
                };
                _link.Connect();
                double volts = _link.Volts;
                _lastVolts = volts;
                _part = ImageCheck.PartText(_link.Part, out bool bcd);
                status = $"Connected.  Cable: {_link.Channel!.CableVersion}\n"
                         + $"Engine computer part number: {_part}{(bcd ? "" : "  (not a normal part number)")}"
                         + (_part == ImageCheck.StockPart ? "  - matches your 5.9 computer." : "  - this is NOT 56041519 (spare computer?).") + "\n"
                         + $"Battery: {volts:0.0} V{(volts < 11.5 ? "  - LOW, put a charger on before a long read." : "")}\n"
                         + "Click Next to go to the read.";
            }
            catch (Exception e) when (e is LinkException or PassThruException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                Log("FAILED: " + e.Message);
                CloseCable();
                status = "Could not connect.\n" + e.Message + "\nFix it and click Test again, or save the log and send it in.";
            }
            BeginInvoke(() =>
            {
                // A fresh connection may be a different computer: an earlier read no longer counts.
                _image = null;
                _secondReadMatches = _secondPending = _backupVerified = _relink = false;
                _methods = null;
                _speeds.Clear();
                _result = null;
                _startStop.Enabled = true;
                _busy = false;
                _linkStatus.Text = status;
                UpdateButtons();
            });
        });
    }

    private void SaveLog()
    {
        using var dlg = new SaveFileDialog { Filter = "Text file|*.txt", FileName = $"jeepflasher-log-{DateTime.Now:yyyyMMdd-HHmmss}.txt" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        lock (_log) File.WriteAllText(dlg.FileName, _log.ToString());
    }

    // ---------- read

    private static string Folder()
    {
        string dir = SaveFolder.Choose(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), AppDomain.CurrentDomain.BaseDirectory);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>An unfinished read for this part number if there is one, else a new name that does not exist yet.</summary>
    private string PickPath(string suffix)
    {
        string dir = Folder(), stem = $"pcm-{_part}-{suffix}";
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] more = home.Length == 0 ? Array.Empty<string>() : new[] { Path.Combine(home, "Desktop"), Path.Combine(home, "Downloads"), Path.Combine(home, "Documents") };
        string? part = SaveFolder.FindPart(dir, AppDomain.CurrentDomain.BaseDirectory, more, stem);
        if (part != null) return part[..^5];
        for (int n = 1; ; n++)
        {
            string path = Path.Combine(dir, n == 1 ? stem + ".bin" : $"{stem}-{n}.bin");
            if (!File.Exists(path)) return path;
        }
    }

    private void PrepareRead()
    {
        if (_image != null) return;
        _imagePath = PickPath("read");
        _readFile.Text = "Saved to: " + _imagePath;
        int saved = _pcm == null ? 0 : new ReadJob(_pcm, _imagePath).Saved();
        if (saved > 0) Log($"unfinished read found: {_imagePath}.part, {saved:N0} bytes");
        _bar.Value = saved;
        _readStatus.Text = saved > 0
            ? $"An earlier read stopped at {saved:N0} bytes ({saved * 100.0 / Pcm.FlashSize:0.0}%). Click Start to continue it."
            : "Click Start to begin.";
        _startStop.Text = "&Start";
    }

    private void PickReference()
    {
        using var dlg = new OpenFileDialog { Filter = "Flash image|*.bin|All files|*.*", Title = "Your dongle backup of this computer" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            byte[] b = File.ReadAllBytes(dlg.FileName);
            string name = Path.GetFileName(dlg.FileName);
            ImageCheck c = ImageCheck.Of(b);
            if (!c.SizeOk) { _reference = null; _refFile.Text = $"{name} is not a 256 KB backup, so it is not used."; return; }
            if (c.PartNumber != _part) { _reference = null; _refFile.Text = $"{name} is for part {c.PartNumber}, not {_part}, so it is not used."; return; }
            _reference = b;
            _refFile.Text = $"Comparing with {name}" + (c.IsStock ? " (your verified stock backup)" : "");
            Log("backup file chosen: " + (c.IsStock ? "the verified stock backup" : "SHA-256 " + c.Sha256));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _reference = null; _refFile.Text = "Could not read the file: " + e.Message; }
    }

    private static string Span(TimeSpan t) => $"{(int)t.TotalHours}:{t:mm\\:ss}";

    /// <param name="msPerByte">Speed over about the last minute, 0 = not known yet.</param>
    private static string LiveText(ReadStats s, TimeSpan elapsed, double msPerByte, string laptop)
    {
        double quiet = s.SecondsSinceGood;
        string left = msPerByte > 0 ? "about " + Span(TimeSpan.FromMilliseconds((Pcm.FlashSize - s.Done) * msPerByte)) + " at this speed" : "measuring";
        return $"Now:        {s.Doing}\n"
             + $"Method:     {(s.MethodName.Length > 0 ? s.MethodName : "-")}\n"
             + $"Done:       {s.Done:N0} of {Pcm.FlashSize:N0} bytes ({s.Done * 100.0 / Pcm.FlashSize:0.0}%)\n"
             + $"Speed:      {(msPerByte > 0 ? $"{msPerByte:0.0} ms per byte, {1000 / msPerByte:0.0} bytes per second" : "measuring")}\n"
             + $"Elapsed:    {Span(elapsed)}    Left: {left}\n"
             + $"Last reply: {(quiet < 2 ? "just now" : $"{quiet:0} seconds ago")}\n"
             + $"Repeats:    {s.Retries}    Misreads: {s.Misreads}    Reconnects: {s.Reconnects}\n"
             + $"Jeep:       {(s.Millivolts > 0 ? $"{s.Millivolts / 1000.0:0.0} V{(s.Millivolts < 12000 ? "  LOW, use a charger" : "")}" : "-")}\n"
             + (s.Compared < 0 ? "Backup:     no file chosen" : $"Backup:     {s.Compared:N0} bytes compared, {s.Differences:N0} differ")
             + (laptop.Length > 0 ? "\nLaptop:     " + laptop : "");
    }

    /// <summary>Once a second: shows the worker's numbers. Labels repaint only when their text changes.</summary>
    private void ShowLive()
    {
        if (!_busy || _stats == null || _page != 3) return;
        DateTime now = DateTime.Now;
        int done = _stats.Done;
        double ms = 0;
        if (done > _stats.StartedAt)
        {
            _recent.Enqueue((now, done));
            while (_recent.Count > 61) _recent.Dequeue();
            var (at, was) = _recent.Peek();
            if (done > was && (now - at).TotalSeconds >= 3) ms = (now - at).TotalMilliseconds / (done - was);
        }
        if ((now - _loadAt).TotalSeconds >= 5)
        {
            _loadAt = now;
            _laptop = _load.Sample();
            if (_laptop.Length > 0 && (now - _loadLogged).TotalSeconds >= 60) { _loadLogged = now; LogQuiet("laptop: " + _laptop); }
        }
        string text = LiveText(_stats, now - _runStart, ms, _laptop);
        if (_readStatus.Text != text) _readStatus.Text = text;
        int bar = Math.Min(done, _bar.Maximum);
        if (_bar.Value != bar) _bar.Value = bar;
    }

    private void ShowResult()
    {
        if (_result == null) return;
        using var f = new ResultsForm(_result, Screen.FromControl(this).WorkingArea);
        f.ShowDialog(this);
    }

    /// <summary>For the CI pictures only: the results screen with made-up numbers, at the size of an old laptop.</summary>
    public static Form ResultsForPicture()
    {
        var r = new RunResult { Outcome = "EXAMPLE PICTURE, NOT A REAL READ", Part = "56041519", Done = 96000, StartedAt = 9216, Compared = 96000, Volts = 12.4, Elapsed = TimeSpan.FromMinutes(100), Reading = TimeSpan.FromMinutes(95), Used = "Example B", LogFile = "jeepflasher-log-example.txt" };
        r.Speeds.Add(new MethodResult(ReadMethod.AsBefore, true, 300, 48, ""));
        foreach (string n in new[] { "Quick send", "Quick send, fine clock", "Cable waits 20 ms", "Cable waits 10 ms", "Example B", "Cable waits 2 ms", "T4 = 10 ms", "T4 = 5 ms", "T1 = 10 ms", "T1 = 5 ms", "T3 = 10 ms", "T3 = 5 ms", "T2 = 10 ms", "T5 = 10 ms" })
            r.Speeds.Add(new MethodResult(new ReadMethod(n), n != "Cable waits 2 ms", 100, 48, ""));
        return new ResultsForm(r, new Rectangle(0, 0, 1024, 738));
    }

    /// <summary>One step ahead of other programs while reading. This program mostly waits, so it takes little from them.</summary>
    private static void Boost(bool on)
    {
        try { using var me = System.Diagnostics.Process.GetCurrentProcess(); me.PriorityClass = on ? System.Diagnostics.ProcessPriorityClass.AboveNormal : System.Diagnostics.ProcessPriorityClass.Normal; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { /* then without */ }
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
    private const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 1;

    private void StartOrStopRead(bool second)
    {
        if (_busy) { _stop?.Cancel(); return; }
        if (_link == null || _part.Length == 0) return;
        // Low-battery warning: a long read can be interrupted if the Jeep's voltage sags. It resumes, not restarts,
        // but a charger gives a clean run. Healthy key-on is ~12.4-12.6 V; warn below 12.2 V.
        if (_lastVolts > 0 && _lastVolts < 12.2
            && MessageBox.Show(this,
                $"The Jeep battery read {_lastVolts:0.0} V, which is low.\n\nA full read takes a while. If the voltage sags it can interrupt the read \u2014 it will resume where it stopped, not start over, but a charger on the Jeep gives a clean run.\n\nStart the read anyway?",
                "Low Jeep battery", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.No)
            return;
        LinkSession link = _link;
        string path = second ? PickPath("check") : _imagePath;
        _readFile.Text = "Saved to: " + path;
        _busy = true;
        _stop = new CancellationTokenSource();
        CancellationToken token = _stop.Token;
        _startStop.Text = "&Stop";
        _startStop.Enabled = true;
        var stats = new ReadStats { Millivolts = (int)(_lastVolts * 1000) };
        _stats = stats;
        _runStart = DateTime.Now;
        _recent.Clear();
        _load.Sample();
        _loadAt = _runStart;
        _loadLogged = default;
        _laptop = "";
        byte[]? reference = _reference;
        UpdateButtons();
        ShowLive();
        Log($"read started: {path}, backup file {(reference == null ? "not chosen" : "chosen")}, {Environment.OSVersion}, program 0.4");
        Task.Run(() =>
        {
            string status;
            byte[]? img = null;
            DateTime? reading = null;
            try
            {
                SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED);   // keep the laptop awake
                Boost(true);
                stats.Doing = "Checking how busy the laptop is";
                Log("busiest programs: " + HostLoad.Busiest(3000, token));
                Pcm pcm = _relink || link.Pcm == null ? link.Reconnect(token, stats) : link.Pcm;
                _relink = false;
                stats.Done = stats.StartedAt = new ReadJob(pcm, path) { Stats = stats }.Saved();
                for (int tries = 0; _methods == null; tries++)
                {
                    try
                    {
                        pcm.Channel.Trace = LogQuiet;   // every request of the speed test goes in the log file
                        var test = new SpeedTest(pcm, reference, Log, what => stats.Doing = what);
                        try { _methods = test.Run(token); }
                        finally { _repeatLimit = test.RepeatLimit; _speeds.Clear(); _speeds.AddRange(test.Results); }
                    }
                    catch (Exception e) when (e is PassThruException || e is LinkException && e is not KeyCycleException)
                    {
                        Log("speed test: link lost: " + e.Message);
                        pcm = link.Reconnect(token, stats);
                        stats.Reconnects++;
                        if (tries >= 1) _methods = new List<ReadMethod> { ReadMethod.AsBefore };
                    }
                }
                pcm.Channel.WatchFrom(64, 300);
                Log($"answer form: {pcm.Shape}");
                pcm.Channel.Trace = null;   // 262,144 lines would bury the log; trouble is still logged
                var job = new ReadJob(pcm, path)
                {
                    Stats = stats, Reference = reference, Methods = _methods, RepeatLimit = _repeatLimit, Recover = c => link.Reconnect(c, stats), Log = Log,
                };
                reading = DateTime.Now;
                img = job.Run(null, token);
                stats.Doing = "Read complete";
                status = "Read complete. Click Next for the full check.";
                Log("read complete");
            }
            catch (OperationCanceledException)
            {
                status = "Stopped. What was read is kept. Click Start to continue.";
                Log("read stopped by user");
            }
            catch (Exception e) when (e is LinkException or PassThruException or IOException or UnauthorizedAccessException or DllNotFoundException)
            {
                _relink = true;
                status = "The read stopped: " + e.Message + "\nWhat was read is kept. Fix it, then click Start.";
                Log("read failed: " + e.Message);
            }
            catch (Exception e)
            {
                // Nobody may be watching: never leave the screen hanging on something unforeseen.
                _relink = true;
                status = "The read stopped: " + e.Message + "\nWhat was read is kept. Save the log, then click Start to go on.";
                Log("read failed, unforeseen: " + e);
            }
            finally { SetThreadExecutionState(ES_CONTINUOUS); Boost(false); }
            BeginInvoke(() =>
            {
                _busy = false;
                if (_sci != null) _sci.Trace = Log;
                if (stats.Millivolts > 0) _lastVolts = stats.Millivolts / 1000.0;
                _startStop.Text = "&Start";
                _readStatus.Text = status;
                _bar.Value = Math.Min(stats.Done, _bar.Maximum);
                string? note = null;
                if (img != null && !second) { _image = img; _startStop.Enabled = false; }
                if (img != null && second)
                {
                    _secondPending = false;
                    _startStop.Enabled = false;
                    var (n, first) = ImageCheck.Diff(_image!, img);
                    _secondReadMatches = n == 0;
                    note = n == 0
                        ? "Second read: matches the first read byte for byte."
                        : $"Second read: DIFFERS from the first in {n:N0} bytes (first at 0x{first[0]:X5}). Do not trust either file yet.";
                }
                _result = new RunResult
                {
                    Outcome = note ?? (img != null ? "" : status.Split('\n')[0]),
                    Part = _part, Volts = _lastVolts, Used = stats.MethodName, Done = stats.Done, StartedAt = stats.StartedAt,
                    Retries = stats.Retries, Reconnects = stats.Reconnects, Misreads = stats.Misreads,
                    Compared = stats.Compared, Differences = stats.Differences,
                    Requests = _sci == null || _pcm == null ? "" : $"{_pcm.Shape}, median {_sci.Percentile(0.5):0} ms, max {_sci.Percentile(1):0} ms",
                    Elapsed = DateTime.Now - _runStart, Reading = reading == null ? TimeSpan.Zero : DateTime.Now - reading.Value, Check = img == null ? null : ImageCheck.Of(img),
                };
                _result.Speeds.AddRange(_speeds);
                Log("RESULT " + _result.Headline + "\r\n" + _result.Body());
                SaveUnsavedLog();
                _result.LogFile = Path.GetFileName(_logPath);
                UpdateButtons();
                if (img != null) { ShowPage(4); ShowVerify(note); }
                ShowResult();
            });
        });
    }

    // ---------- verify

    private void ShowVerify(string? extra)
    {
        if (_image == null) return;
        ImageCheck c = ImageCheck.Of(_image);
        // A read counts as a backup of the plugged-in computer when it equals stock or two full reads matched.
        _backupVerified = c.IsStock || _secondReadMatches;
        var sb = new StringBuilder();
        void Line(string s = "") => sb.Append(s).Append("\r\n");
        Line("File: " + _imagePath);
        Line("SHA-256: " + c.Sha256);
        Line();
        if (c.IsStock) Line("[ OK ]  Matches your verified stock backup exactly (same SHA-256).");
        else Line("[ -- ]  Does not match the stock backup of 56041519AE. Normal for the spare computer or an edited file.");
        Line($"[ {(c.PartIsBcd ? "OK" : "!!")} ]  Part number in the file: {c.PartNumber}");
        if (c.ChecksumRuleKnown)
            Line($"[ {(c.ChecksumOk ? "OK" : "!!")} ]  Checksum: sum {c.Sum8:X2}, must be {c.SumTarget:X2}.");
        else
            Line($"[ ?? ]  Checksum: sum {c.Sum8:X2}, byte at 0x2742 is {c.SumTarget:X2}. The rule is only proven for 56041519, so this is not a verdict.");
        Line($"[ {(c.Bank3Blank ? "OK" : "--")} ]  Top quarter (0x30000 and up) {(c.Bank3Blank ? "is blank, as on the stock file." : "is not blank.")}");
        Line();
        if (extra != null) Line(extra);
        if (c.IsStock) Line("Verified: this read is your stock file.");
        else if (_secondReadMatches) Line("Verified: two full reads of this computer match.");
        else Line("Not verified yet. Click \"Read again to confirm\": a backup counts only when two full reads match.");
        _verify.Text = sb.ToString();
        Log("verify: " + sb.ToString().Replace("\r\n", " | "));
    }

    private void CompareWithFile()
    {
        if (_image == null) return;
        using var dlg = new OpenFileDialog { Filter = "Flash image|*.bin|All files|*.*" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        byte[] other = File.ReadAllBytes(dlg.FileName);
        var (n, first) = ImageCheck.Diff(_image, other);
        string name = Path.GetFileName(dlg.FileName);
        ShowVerify(n == 0
            ? $"Compare: identical to {name}."
            : $"Compare: {n:N0} bytes differ from {name}. First at: {string.Join(", ", first.Take(8).Select(a => "0x" + a.ToString("X5")))}");
    }

    // ---------- write

    private void PrepareWrite()
    {
        _writeBar.Value = 0;
        _writeStatus.Text = "";
        RefreshWriteChecks();
    }

    private void PickWriteImage()
    {
        using var dlg = new OpenFileDialog { Filter = "Flash image|*.bin|All files|*.*" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            byte[] bytes = File.ReadAllBytes(dlg.FileName);
            _writeImage = bytes;
            _writeImagePath = dlg.FileName;
        }
        catch (IOException ex) { _writeStatus.Text = "Could not read the file: " + ex.Message; }
        RefreshWriteChecks();
    }

    /// <summary>Makes a pops file and picks it as the image. It gets the same checks as any file, and arming starts over.</summary>
    private void MakePopsFile()
    {
        using var dlg = new PopsForm(SaveFolder.Choose(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), AppDomain.CurrentDomain.BaseDirectory));
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.SavedPath == null) return;
        try
        {
            _writeImage = File.ReadAllBytes(dlg.SavedPath);
            _writeImagePath = dlg.SavedPath;
            _confirm.Text = "";
        }
        catch (IOException ex) { _writeStatus.Text = "Could not read the file: " + ex.Message; }
        RefreshWriteChecks();
    }

    // the whole path does not fit beside the button; it is still shown in the confirm box and the log
    private static string ImageLabel(string path) => Path.GetFileName(path);

    /// <summary>For the CI pictures only: the write page as it looks after a file is picked.</summary>
    internal void ShowPickedForPicture(string path) => _writeFile.Text = ImageLabel(path);

    private string ConfirmPhrase() => "WRITE " + (_part.Length > 0 ? _part : "?");

    private WriteReadiness? BuildReadiness()
    {
        if (_writeImage == null || _part.Length == 0) return null;
        return new WriteReadiness
        {
            Image = _writeImage,
            ConnectedPart = _part,
            BackupVerified = _backupVerified,
            BackupPart = _backupVerified ? _part : "",
            BatteryVolts = _lastVolts,
            OperatorConfirmed = _confirm.Text.Trim().Equals(ConfirmPhrase(), StringComparison.OrdinalIgnoreCase),
            RealCable = true,
            Protocol = _proto,
        };
    }

    private void RefreshWriteChecks()
    {
        _writeFile.Text = _writeImage == null ? "(no image chosen)" : ImageLabel(_writeImagePath);
        var sb = new StringBuilder();
        void L(string s = "") => sb.Append(s).Append("\r\n");

        L("Computer plugged in:   " + (_part.Length > 0 ? _part : "not identified - go back and connect"));
        L("Verified backup of it: " + (_backupVerified ? "yes" : "NO - read it twice (or match stock) first"));
        L($"Battery:               {_lastVolts:0.0} V");
        if (_writeImage != null)
        {
            ImageCheck c = ImageCheck.Of(_writeImage);
            string csum = !c.SizeOk ? "wrong size" : c.ChecksumRuleKnown ? (c.ChecksumOk ? "OK" : "FAILS") : "rule unproven for this part";
            L($"Image:                 part {c.PartNumber}, checksum {csum}");
            if (_image != null && c.SizeOk)
            {
                var (n, first) = ImageCheck.Diff(_image, _writeImage);
                L($"Changes vs the backup: {n:N0} bytes" + (n > 0 ? $" (first 0x{first[0]:X5})" : ""));
            }
        }
        L();

        WriteReadiness? r = BuildReadiness();
        if (r == null) L("Choose the image you want to write.");
        else
        {
            var blockers = WriteGate.Blockers(r);
            if (blockers.Count == 0) L("READY. Writing erases and rewrites the whole computer, then reads it back to check.");
            else { L("Blocked until:"); foreach (string b in blockers) L("  - " + b); }
        }
        if (!_proto.AllConfirmed)
        {
            L();
            L("The write protocol is NOT confirmed for 56041519AE, so a real write stays blocked.");
            L("Still a guess (needs a real bootstrap-mode capture):");
            foreach (string u in _proto.Unconfirmed()) L("  - " + u);
        }
        _writeChecks.Text = sb.ToString();

        _writeBtn.Text = _busy ? "&Stop" : "&Write";
        _writeBtn.Enabled = _busy || (!_busy && r != null && WriteGate.CanWrite(r));
        _pickWrite.Enabled = _popsBtn.Enabled = !_busy;
        _confirm.Enabled = !_busy;
    }

    private void StartWrite()
    {
        WriteReadiness? r = BuildReadiness();
        if (r == null || !WriteGate.CanWrite(r)) { RefreshWriteChecks(); return; }
        if (_pcm == null || _sci == null) { _writeStatus.Text = "Connect to the computer first."; return; }
        if (MessageBox.Show(this, $"Erase and rewrite {_part} with\n{_writeImagePath}\n\nThis cannot be undone.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

        byte[] image = _writeImage!;
        SciChannel sci = _sci;
        string journal = Path.Combine(Folder(), $"pcm-{_part}-write.journal");
        var job = new WriteJob(new SciProgrammer(sci, _proto), _proto, image, journal);
        _busy = true;
        _stop = new CancellationTokenSource();
        CancellationToken token = _stop.Token;
        UpdateButtons();
        RefreshWriteChecks();
        Log($"WRITE started: {_writeImagePath} -> {_part}");
        Task.Run(() =>
        {
            string status;
            try
            {
                job.Run(
                    () => (bool)Invoke(new Func<bool>(() =>
                        MessageBox.Show(this, "Turn the ignition ON (engine OFF), then click OK.",
                            Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) == DialogResult.OK)),
                    (step, msg) => { Log($"{step}: {msg}"); BeginInvoke(() => _writeStatus.Text = msg); },
                    done => BeginInvoke(() => _writeBar.Value = Math.Min(done, _writeBar.Maximum)),
                    token);
                status = "Write verified: the computer now holds this image, byte for byte.";
                Log("WRITE verified");
            }
            catch (OperationCanceledException) { status = "Write stopped. The flash is part-written; re-run to finish."; Log("WRITE stopped"); }
            catch (Exception e) when (e is ProgrammerException or PassThruException or LinkException or IOException)
            {
                status = "Write did not finish: " + e.Message;
                Log("WRITE failed: " + e.Message);
            }
            BeginInvoke(() =>
            {
                _busy = false;
                _writeStatus.Text = status;
                UpdateButtons();
                RefreshWriteChecks();
            });
        });
    }

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (_busy && _stop != null)
        {
            if (MessageBox.Show(this, "A read or write is running. Stop it and close?", Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { e.Cancel = true; return; }
            _stop.Cancel();
        }
        // The driver takes one call at a time, so while a read is still winding down the cable is left for Windows to release.
        if (!_busy) try { CloseCable(); } catch (Exception) { /* closing anyway */ }
        SaveUnsavedLog();
    }
}
