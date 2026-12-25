using System.Text;

namespace JeepFlasher.Core;

/// <summary>Everything worth knowing about a run, short enough to fit one photo of the screen.</summary>
public sealed class RunResult
{
    public string Outcome = "";
    public string Part = "";
    public string Cable = "";
    public List<MethodResult> Speeds = new();
    public string Used = "";
    public int Done, StartedAt, Retries, Reconnects, Misreads, Differences, Compared = -1;
    public TimeSpan Elapsed;
    /// <summary>The part of <see cref="Elapsed"/> spent on the read itself, without connecting and the speed test.</summary>
    public TimeSpan Reading;
    public double Volts;
    public string Requests = "";
    public ImageCheck? Check;
    public string LogFile = "";

    public string Headline => Check == null ? Outcome
        : Check.IsStock ? "GOOD READ: matches your stock backup"
        : Compared == Pcm.FlashSize && Differences == 0 ? "GOOD READ: same as the backup file"
        : "READ COMPLETE, NOT VERIFIED";

    public string Body()
    {
        var sb = new StringBuilder();
        void L(string s = "") => sb.Append(s).Append("\r\n");
        if (Check != null && Outcome.Length > 0) L(Outcome);
        L($"Computer   {Part}    Battery {Volts:0.0} V");
        L($"Bytes      {Done:N0} of {Pcm.FlashSize:N0} ({Done * 100.0 / Pcm.FlashSize:0.0}%)");
        int got = Done - StartedAt;
        L($"This run   {got:N0} bytes in {(int)Elapsed.TotalHours}:{Elapsed:mm\\:ss}" + (got > 0 && Reading > TimeSpan.Zero ? $", {Reading.TotalMilliseconds / got:0.0} ms/byte" : ""));
        L($"Repeats {Retries}   Misreads {Misreads}   Reconnects {Reconnects}");
        if (Requests.Length > 0) L("Requests   " + Requests);
        L(Compared < 0 ? "Backup file: none chosen" : $"Backup file: {Compared:N0} bytes compared, {Differences:N0} differ");
        if (Check != null)
        {
            L($"Checksum   {Check.Sum8:X2}, wants {Check.SumTarget:X2}" + (Check.ChecksumRuleKnown ? Check.ChecksumOk ? "  OK" : "  WRONG" : "  (rule unproven for this part)"));
            L($"SHA-256    {Check.Sha256.Substring(0, 16)}...");
        }
        L();
        L("SPEED TEST                             ms/byte");
        if (Speeds.Count == 0) L("  not run");
        foreach (MethodResult r in Speeds)
            L($"{(r.Method.Name == Used ? ">" : " ")} {r.Method.Name,-34}{(r.Correct ? $"{r.MsPerByte,7:0.0}{(r.Bytes == 256 ? " x256" : "")}{(r.Misses > 0 ? $"  {r.Misses} missed" : "")}" : $"  FAIL after {r.Bytes}")}");
        string timers = Speeds.FirstOrDefault(r => r.Method.Name == Used)?.Method.TimerText ?? "";
        L($"Used at the end: {Used}{(timers.Length > 0 ? "  (" + timers + ")" : "")}");
        if (LogFile.Length > 0) L("Log: " + LogFile);
        return sb.ToString();
    }
}
