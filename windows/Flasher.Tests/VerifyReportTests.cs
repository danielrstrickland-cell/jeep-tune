using JeepFlasher.Core;

namespace JeepFlasher.Tests;

/// <summary>Tests for <see cref="ReadbackVerify"/> and <see cref="RunReport"/>, on in-memory data.</summary>
public static class VerifyReportTests
{
    public static void Run(System.Action<bool, string> check)
    {
        var a = new byte[64];
        byte[] With(params int[] offsets)
        {
            var b = (byte[])a.Clone();
            foreach (int o in offsets) b[o] ^= 0x5A;
            return b;
        }
        bool Ranges(byte[] b, int pad, params (int, int)[] want) => ReadbackVerify.ChangedRanges(a, b, pad).SequenceEqual(want);

        check(Ranges(With(), 0), "no change gives no ranges");
        check(Ranges(With(10), 0, (10, 1)), "one changed byte gives one range");
        check(Ranges(With(10, 11, 12), 0, (10, 3)), "adjacent changes merge");
        check(Ranges(With(5, 40), 0, (5, 1), (40, 1)), "separate changes give two ranges");
        check(Ranges(With(1, 62), 4, (0, 6), (58, 6)), "padding clamps at both ends");
        check(Ranges(With(10, 15), 2, (8, 10)), "padding that closes the gap merges ranges");

        bool threw = false;
        try { ReadbackVerify.ChangedRanges(a, new byte[63]); }
        catch (ArgumentException) { threw = true; }
        check(threw, "different lengths throw");

        byte[] updated = With(5, 40, 41);
        var ranges = ReadbackVerify.ChangedRanges(a, updated);
        byte[] flash = (byte[])updated.Clone();
        byte[] Read(int start, int len) => flash.Skip(start).Take(len).ToArray();

        VerifyResult ok = ReadbackVerify.Verify(updated, ranges, Read);
        check(ok.Ok && ok.FirstMismatch == -1 && ok.BytesChecked == 3, "matching read-back verifies");

        flash[41] = 0x99;
        VerifyResult bad = ReadbackVerify.Verify(updated, ranges, Read);
        check(!bad.Ok && bad.FirstMismatch == 41 && bad.Got == 0x99 && bad.Want == 0x5A && bad.BytesChecked == 3,
            "mismatch reports its absolute offset, got and want");

        VerifyResult shortRead = ReadbackVerify.Verify(updated, ranges, (_, len) => new byte[len - 1]);
        check(!shortRead.Ok && shortRead.FirstMismatch == 5, "short read is a mismatch at the range start");

        var report = new RunReport();
        report.Section("Write");
        report.Line("wrote the tune");
        report.Section("Verify");
        report.Result("Bytes checked", "3");
        string text = report.Build();
        int write = text.IndexOf("Write", StringComparison.Ordinal), verify = text.IndexOf("## Verify", StringComparison.Ordinal);
        check(text.StartsWith("# JeepFlasher session report", StringComparison.Ordinal) && write > 0 && verify > write
            && text.Contains("Bytes checked: 3"), "report holds its header and sections in order");

        string path = Path.GetTempFileName();
        try
        {
            report.Save(path);
            check(File.ReadAllText(path) == text, "saved report reads back identical");
        }
        finally { File.Delete(path); }
    }
}
