using System.Drawing.Imaging;

namespace JeepFlasher.VppCheck;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // Classic Windows 2000/XP look, same as the wizard: visual styles stay off.
#if !NETFRAMEWORK
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
#endif
        Application.SetCompatibleTextRenderingDefault(false);

        if (args.Length == 2 && args[0] == "--screenshots")
        {
            // CI only: save a picture of each screen, with no cable attached.
            Directory.CreateDirectory(args[1]);
            using var f = new VppForm();
            f.Show();
            Application.DoEvents();
            Save(f, Path.Combine(args[1], "vpp-1-warning.png"));
            f.ShowMainForPicture();
            Application.DoEvents();
            Save(f, Path.Combine(args[1], "vpp-2-main.png"));
            return 0;
        }

        Application.Run(new VppForm());
        return 0;
    }

    private static void Save(Form f, string path)
    {
        using var bmp = new Bitmap(f.Width, f.Height);
        f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
        bmp.Save(path, ImageFormat.Png);
    }
}
