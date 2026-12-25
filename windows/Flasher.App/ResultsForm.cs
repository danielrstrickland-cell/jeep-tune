using JeepFlasher.Core;

namespace JeepFlasher.App;

/// <summary>The whole outcome in large type on one plain screen, so that one phone photo of it is enough.</summary>
public sealed class ResultsForm : Form
{
    public ResultsForm(RunResult r, Rectangle screen)
    {
        Text = "Jeep Flasher results - take a photo of this screen";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Bounds = screen;
        BackColor = Color.White;

        var head = new Label { Text = r.Headline, Dock = DockStyle.Top, Height = 48, TextAlign = ContentAlignment.MiddleCenter };
        head.Font = Fit(r.Headline, "Tahoma", FontStyle.Bold, 20f, ClientSize.Width - 20, 44);
        head.ForeColor = Color.White;
        head.BackColor = r.Headline.StartsWith("GOOD") ? Color.DarkGreen : Color.Navy;

        var ok = new Button { Text = "Close", Width = 90, Height = 26, FlatStyle = FlatStyle.System, DialogResult = DialogResult.OK };
        var foot = new Panel { Dock = DockStyle.Bottom, Height = 36, BackColor = SystemColors.Control };
        ok.Location = new Point(ClientSize.Width - 100, 5);
        foot.Controls.Add(ok);

        string text = r.Body();
        var body = new Label { Text = text, Dock = DockStyle.Fill, UseMnemonic = false, Padding = new Padding(10, 6, 4, 0) };
        body.Font = Fit(text, "Courier New", FontStyle.Bold, 16f, ClientSize.Width - 24, ClientSize.Height - 48 - 36 - 10);
        Controls.Add(body);
        Controls.Add(foot);
        Controls.Add(head);
        AcceptButton = CancelButton = ok;
    }

    /// <summary>The largest size up to <paramref name="size"/> at which the text fits.</summary>
    private static Font Fit(string text, string family, FontStyle style, float size, int w, int h)
    {
        while (true)
        {
            var f = new Font(family, size, style);
            Size s = TextRenderer.MeasureText(text, f);
            if (size <= 7f || s.Width <= w && s.Height <= h) return f;
            f.Dispose();
            size -= 0.5f;
        }
    }
}
