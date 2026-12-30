using System.Drawing.Imaging;

namespace JeepFlasher.JeepTest;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
#if !NETFRAMEWORK
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
#endif
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length == 2 && args[0] == "--screenshots")
        {
            // Used by the CI build to save a picture of the screen.
            Directory.CreateDirectory(args[1]);
            using var f = new ProbeForm();
            f.Show();
            Application.DoEvents();
            using (var gate = new Bitmap(f.Width, f.Height))
            {
                f.DrawToBitmap(gate, new Rectangle(0, 0, f.Width, f.Height));
                gate.Save(Path.Combine(args[1], "jeeptest-gate.png"), ImageFormat.Png);
            }
            f.ShowMainForPicture();
            Application.DoEvents();
            using var main = new Bitmap(f.Width, f.Height);
            f.DrawToBitmap(main, new Rectangle(0, 0, f.Width, f.Height));
            main.Save(Path.Combine(args[1], "jeeptest-main.png"), ImageFormat.Png);
            return 0;
        }
        Application.Run(new ProbeForm());
        return 0;
    }
}
