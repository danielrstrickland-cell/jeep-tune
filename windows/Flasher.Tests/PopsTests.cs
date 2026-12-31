using JeepFlasher.Core;

namespace JeepFlasher.Tests;

/// <summary>
/// The pops settings on a blank stand-in image. Set JEEP_POPS_BASE to the real base file to also check the same
/// hashes the tablet wizard is checked against.
/// </summary>
static class PopsTests
{
    static string Hex(byte[] d) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(d)).ToLowerInvariant();

    public static void Run(Action<bool, string> check)
    {
        var d = new byte[PopsTune.Size];
        d[0x0202] = 0x10;
        new byte[] { 0x56, 0x04, 0x02, 0x73 }.CopyTo(d, 0x1000);
        foreach (int a in PopsTune.MidCells) d[a] = 80;
        foreach (int a in PopsTune.LowCells) d[a] = 80;
        d[PopsTune.CutStartAddr] = 0x35;
        for (int i = 0; i < PopsTune.GuardAddrs.Length; i++) d[PopsTune.GuardAddrs[i]] = PopsTune.GuardOff[i];
        d[PopsTune.HowLong + 1] = 255;
        d[0x383FF] = unchecked((byte)(d[0x1003] - PopsTune.Sum(d)));
        string sha = Hex(d);

        check(PopsTune.Problem(d, sha) == null && PopsTune.Level(d) == 0, "pops: stand-in usable and Off");
        bool all = true;
        for (int level = 1; level < PopsTune.Names.Length; level++)
            for (int range = 0; range < 3; range++)
                for (int len = 0; len < 3; len++)
                {
                    byte[] o = PopsTune.Apply(d, level, range, len, sha);
                    all &= PopsTune.Level(o) == level && PopsTune.Range(o) == range && PopsTune.Length(o) == len
                           && PopsTune.Apply(o, 0, range, len, sha).SequenceEqual(d);
                }
        check(all, "pops: every choice reads back and Off restores the file");
        check(PopsTune.Problem(new byte[10]) != null && PopsTune.Problem(d) != null, "pops: short and unknown files refused");

        string? path = Environment.GetEnvironmentVariable("JEEP_POPS_BASE");
        if (string.IsNullOrEmpty(path)) return;
        byte[] real = File.ReadAllBytes(path);
        string[][] want =
        {
            new[] { "f8cc548d2c6e", "4aac4f29e771", "49b8e9e2eb29", "33372c61e363", "bbfc6859ab4d" },
            new[] { "ad291628b89d", "2b639f98299b", "c26febcc5315", "f59e0c3ab127", "d126be74e1be" },
            new[] { "2703908ad788", "4822869effb3", "45aab631177c", "4837e03d1b02", "c1191af4bd8a" },
        };
        for (int range = 0; range < 3; range++)
            for (int level = 1; level <= 5; level++)
                check(Hex(PopsTune.Apply(real, level, range, 2)).StartsWith(want[range][level - 1], StringComparison.Ordinal),
                    $"pops: tablet hash {PopsTune.Ranges[range]} {PopsTune.Degrees[level]}");
    }
}
