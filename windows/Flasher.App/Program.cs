using System.Drawing.Imaging;

namespace JeepFlasher.App;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // Classic look on purpose (Windows 2000/XP wizard): visual styles stay off.
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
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
            return 0;
        }
        Application.Run(new WizardForm());
        return 0;
    }
}
