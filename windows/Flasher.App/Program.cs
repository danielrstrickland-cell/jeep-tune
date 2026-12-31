using System.Drawing.Imaging;

namespace JeepFlasher.App;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // Classic look on purpose (Windows 2000/XP wizard): visual styles stay off.
#if !NETFRAMEWORK
        // .NET 8 only; on the .NET Framework 4.8 (Windows 7) build DPI awareness comes from the app manifest.
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
#endif
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length == 2 && args[0] == "--screenshots")
        {
            // Used by the CI build to save a picture of every page.
            Directory.CreateDirectory(args[1]);
            using var f = new WizardForm();
            f.Show();
            for (int i = 0; i < f.PageCount; i++)
            {
                f.ShowPageForPicture(i);
                Application.DoEvents();
                using var bmp = new Bitmap(f.Width, f.Height);
                f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                bmp.Save(Path.Combine(args[1], $"page-{i + 1}.png"), ImageFormat.Png);
            }
            using (var pops = new PopsForm(args[1]))
            {
                pops.Show();
                Application.DoEvents();
                using var shot = new Bitmap(pops.Width, pops.Height);
                pops.DrawToBitmap(shot, new Rectangle(0, 0, pops.Width, pops.Height));
                shot.Save(Path.Combine(args[1], "pops.png"), ImageFormat.Png);
            }
            using Form r = WizardForm.ResultsForPicture();
            r.Show();
            Application.DoEvents();
            using var big = new Bitmap(r.Width, r.Height);
            r.DrawToBitmap(big, new Rectangle(0, 0, r.Width, r.Height));
            big.Save(Path.Combine(args[1], "results.png"), ImageFormat.Png);
            return 0;
        }
        Application.Run(new WizardForm());
        return 0;
    }
}
