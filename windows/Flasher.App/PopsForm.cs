using JeepFlasher.Core;

namespace JeepFlasher.App;

/// <summary>
/// The pops wizard on one small screen: open the base file, pick strength, range and how long, save a new file.
/// Nothing is sent to the engine computer here. The saved file gets no approval; the write step checks it like any other.
/// </summary>
public sealed class PopsForm : Form
{
    private readonly ComboBox _strength = new(), _range = new(), _length = new();
    private readonly Label _file = new(), _info = new();
    private readonly Button _save = new();
    private readonly string _saveDir;
    private byte[]? _base;

    /// <summary>The file just written, or null.</summary>
    public string? SavedPath { get; private set; }

    public PopsForm(string saveDir)
    {
        _saveDir = saveDir;
        Text = "Pops wizard";
        Font = new Font("Tahoma", 8.25f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(500, 370);

        var open = new Button { Text = "Open base file...", FlatStyle = FlatStyle.System };
        open.SetBounds(16, 14, 120, 23);
        open.Click += (_, _) => Open();
        _file.SetBounds(146, 19, 340, 16);
        _file.AutoEllipsis = true;
        _file.Text = "Start from " + PopsTune.BaseName;
        Controls.AddRange(new Control[] { open, _file });

        Row("Pops (spark, stock 40)", _strength, PopsTune.Names, 50, 0);
        Row("Range", _range, PopsTune.Ranges, 78, PopsTune.Mid);
        Row("How long (about 1-3 s)", _length, PopsTune.Lengths, 106, 2);

        _info.SetBounds(16, 138, 468, 188);
        Controls.Add(_info);

        _save.Text = "Save file";
        _save.FlatStyle = FlatStyle.System;
        _save.SetBounds(326, 336, 75, 23);
        _save.Click += (_, _) => Save();
        var cancel = new Button { Text = "Cancel", FlatStyle = FlatStyle.System, DialogResult = DialogResult.Cancel };
        cancel.SetBounds(409, 336, 75, 23);
        Controls.AddRange(new Control[] { _save, cancel });
        CancelButton = cancel;

        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Refill();
    }

    private void Row(string label, ComboBox box, string[] items, int y, int at)
    {
        var l = new Label { Text = label };
        l.SetBounds(16, y + 3, 130, 16);
        box.SetBounds(146, y, 140, 21);
        box.DropDownStyle = ComboBoxStyle.DropDownList;
        box.Items.AddRange(items);
        box.SelectedIndex = at;
        box.SelectedIndexChanged += (_, _) => Refill();
        Controls.AddRange(new Control[] { l, box });
    }

    /// <summary>Sets the screen up as if a base file were open, for the build's pictures.</summary>
    internal void ShowForPicture(int level, int range, int length)
    {
        _file.Text = PopsTune.BaseName;
        _strength.SelectedIndex = level;
        _range.SelectedIndex = range;
        _length.SelectedIndex = length;
        _save.Enabled = true;
    }

    private void Refill()
    {
        if (_info.Parent == null) return;
        int level = _strength.SelectedIndex, range = _range.SelectedIndex;
        _range.Enabled = _length.Enabled = level > 0;
        _save.Enabled = _base != null;
        _info.Text = level == 0
            ? "Pops off: spark and fuel cut go back to the base file."
            : $"Later spark at light load from about {PopsTune.RangeRpm[range]} rpm when you lift off ({PopsTune.Degrees[level]} degrees).\n"
              + $"{PopsTune.RangeOften[range]} on your logs, {PopsTune.RangeHeat[range]}.\n"
              + (range != PopsTune.Mid ? "The coasting fuel cut starts at about 2000 rpm instead of 2400.\n" : "")
              + "\nLater spark runs the exhaust hotter, and the muffler welds take the shock. Start at 30, go one step "
              + "only after driving and logging it.\n\nWatch: loud bangs, new muffler noise, stall or hanging idle, coolant "
              + "temperature, fuel trims.\nChecked in an emulator, not yet heard on the engine.";
    }

    private void Open()
    {
        using var dlg = new OpenFileDialog { Filter = "Flash image|*.bin|All files|*.*", Title = "Open " + PopsTune.BaseName };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            byte[] d = File.ReadAllBytes(dlg.FileName);
            string? why = PopsTune.Problem(d);
            if (why != null) { MessageBox.Show(this, why, Text); return; }
            _base = d;
            _file.Text = Path.GetFileName(dlg.FileName);
            _strength.SelectedIndex = PopsTune.Level(d);
            _range.SelectedIndex = PopsTune.Range(d);
            _length.SelectedIndex = PopsTune.Length(d);
            Refill();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { MessageBox.Show(this, "Could not read the file: " + e.Message, Text); }
    }

    private void Save()
    {
        if (_base == null) return;
        try
        {
            byte[] o = PopsTune.Apply(_base, _strength.SelectedIndex, _range.SelectedIndex, _length.SelectedIndex);
            Directory.CreateDirectory(_saveDir);
            string path = Path.Combine(_saveDir, PopsTune.FileName(_strength.SelectedIndex, _range.SelectedIndex, _length.SelectedIndex));
            File.WriteAllBytes(path, o);
            SavedPath = path;
            DialogResult = DialogResult.OK;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            MessageBox.Show(this, "Could not save: " + e.Message, Text);
        }
    }
}
