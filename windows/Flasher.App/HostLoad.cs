using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace JeepFlasher.App;

/// <summary>How busy the laptop is and how fast its processor runs right now. A starved laptop makes every request slow.</summary>
internal sealed class HostLoad
{
    [StructLayout(LayoutKind.Sequential)] private struct PowerInfo { public uint Number, MaxMhz, CurrentMhz, MhzLimit, MaxIdleState, IdleState; }
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("powrprof.dll")] private static extern int CallNtPowerInformation(int level, IntPtr input, int inputLen, [Out] PowerInfo[] output, int outputLen);

    private long _idle, _total;
    private TimeSpan _own;

    public HostLoad() => Sample();

    /// <summary>Since the last call, e.g. "97% busy (this program 12%), 600 of 1600 MHz".</summary>
    public string Sample()
    {
        try
        {
            if (!GetSystemTimes(out long idle, out long kernel, out long user)) return "";
            long total = kernel + user;   // kernel time includes idle time
            TimeSpan own = Process.GetCurrentProcess().TotalProcessorTime;
            long span = Math.Max(1, total - _total);
            string text = $"{100 - 100.0 * (idle - _idle) / span:0}% busy (this program {100.0 * (own - _own).Ticks / span:0}%)";
            _idle = idle; _total = total; _own = own;
            var info = new PowerInfo[Environment.ProcessorCount];
            if (CallNtPowerInformation(11, IntPtr.Zero, 0, info, info.Length * Marshal.SizeOf<PowerInfo>()) == 0)
                text += $", {info[0].CurrentMhz} of {info[0].MaxMhz} MHz" + (info[0].MhzLimit < info[0].MaxMhz ? $", limit {info[0].MhzLimit}" : "");
            return text;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or Win32Exception or InvalidOperationException) { return ""; }
    }

    /// <summary>The programs that used the most processor time over the next few seconds.</summary>
    public static string Busiest(int ms, CancellationToken cancel)
    {
        Dictionary<int, (string Name, TimeSpan Used)> before = Snapshot();
        var clock = Stopwatch.StartNew();
        cancel.WaitHandle.WaitOne(ms);
        double span = clock.Elapsed.TotalMilliseconds * Environment.ProcessorCount;
        return string.Join(", ", Snapshot().Where(p => before.ContainsKey(p.Key))
            .Select(p => (p.Value.Name, Share: 100 * (p.Value.Used - before[p.Key].Used).TotalMilliseconds / span))
            .Where(p => p.Share >= 1).OrderByDescending(p => p.Share).Take(5).Select(p => $"{p.Name} {p.Share:0}%"));
    }

    private static Dictionary<int, (string Name, TimeSpan Used)> Snapshot()
    {
        var all = new Dictionary<int, (string Name, TimeSpan Used)>();
        foreach (Process p in Process.GetProcesses())
            using (p)
                try { if (p.Id != 0) all[p.Id] = (p.ProcessName, p.TotalProcessorTime); }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException) { /* protected or gone */ }
        return all;
    }
}
