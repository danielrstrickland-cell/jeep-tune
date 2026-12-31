using System.Drawing.Imaging;
using JeepFlasher.Core;

namespace JeepFlasher.App;

/// <summary>
/// Used by the CI build: pictures of the pops screens at normal, 125% and 150% Windows text, plus fit.txt listing
/// anything cut off. Larger text is imitated by scaling fonts and bounds together, which is what Windows DPI does.
/// </summary>
internal static class PopsPictures
{
    public static void Save(string dir)
    {
        var report = new List<string>();
        var area = Screen.PrimaryScreen!.WorkingArea;
        report.Add($"build machine screen {area.Width}x{area.Height}; D610 smallest screen 1024x768");
        foreach (int percent in new[] { 100, 125, 150 })
        {
            float k = percent / 100f;
            Shoot(dir, $"pops-nofile-{percent}", k, report, f => { });
            Shoot(dir, $"pops-off-{percent}", k, report, f => f.ShowForPicture(0, PopsTune.Mid, 2));
            for (int range = 0; range < PopsTune.Ranges.Length; range++)
            {
                int r = range;
                Shoot(dir, $"pops-{PopsTune.Ranges[r].ToLowerInvariant()}-{percent}", k, report,
                    f => f.ShowForPicture(PopsTune.Names.Length - 1, r, 2));
            }
            using var w = new WizardForm();
            w.Show();
            for (int i = 0; i < w.PageCount; i++)
            {
                w.ShowPageForPicture(i);
                Application.DoEvents();
                if (!All(w).Any(c => c.Visible && c.Text.Contains("Pops wizard"))) continue;
                Scale(w, k);
                Snap(w, dir, $"write-page-{percent}", report);
                w.ShowPickedForPicture(Path.Combine(dir, PopsTune.FileName(PopsTune.Names.Length - 1, PopsTune.Ranges.Length - 1, 1)));
                Snap(w, dir, $"write-picked-{percent}", report);
                break;
            }
        }
        File.WriteAllLines(Path.Combine(dir, "fit.txt"), report);
    }

    private static void Shoot(string dir, string name, float k, List<string> report, Action<PopsForm> set)
    {
        using var f = new PopsForm(dir);
        f.Show();
        set(f);
        Scale(f, k);
        Snap(f, dir, name, report);
    }

    private static IEnumerable<Control> All(Control c) =>
        c.Controls.Cast<Control>().SelectMany(x => new[] { x }.Concat(All(x)));

    private static void Scale(Form f, float k)
    {
        if (k == 1f) return;
        var fonts = new Control[] { f }.Concat(All(f)).Select(c => (c, font: c.Font)).ToList();
        foreach (var (c, font) in fonts) c.Font = new Font(font.FontFamily, font.Size * k, font.Style);
        f.Scale(new SizeF(k, k));
    }

    private static void Snap(Form f, string dir, string name, List<string> report)
    {
        Application.DoEvents();
        if (f.Width > 1024 || f.Height > 728) report.Add($"{name}: window {f.Width}x{f.Height} is bigger than the D610 screen");
        foreach (var c in All(f).Where(c => c.Visible && c.Text.Length > 0))
        {
            if (c.Right > c.Parent!.ClientSize.Width || c.Bottom > c.Parent.ClientSize.Height)
                report.Add($"{name}: '{Short(c)}' runs off its panel");
            if (c is Label { AutoSize: false, AutoEllipsis: false })
            {
                var need = TextRenderer.MeasureText(c.Text, c.Font, new Size(c.Width, int.MaxValue), TextFormatFlags.WordBreak);
                if (need.Height > c.Height + 2 || need.Width > c.Width + 2)
                    report.Add($"{name}: '{Short(c)}' needs {need.Width}x{need.Height}, has {c.Width}x{c.Height}");
            }
            else if (c is ButtonBase)
            {
                var need = TextRenderer.MeasureText(c.Text, c.Font);
                if (need.Width > c.Width) report.Add($"{name}: button '{Short(c)}' text is wider than the button");
            }
        }
        using var bmp = new Bitmap(f.Width, f.Height);
        f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
        bmp.Save(Path.Combine(dir, name + ".png"), ImageFormat.Png);
    }

    private static string Short(Control c) => (c.Text.Length > 40 ? c.Text.Substring(0, 40) : c.Text).Replace('\n', ' ');
}
