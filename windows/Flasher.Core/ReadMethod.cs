namespace JeepFlasher.Core;

/// <summary>
/// One way of driving the cable during a read. Every method sends the same request (26 and an address), one at a time,
/// and checks the whole answer before the next request. They differ only in cable and Windows settings.
/// Queueing several requests is left out on purpose: if one byte were lost, the address bytes of the requests already
/// queued behind it could reach the engine computer as commands.
/// </summary>
public sealed record ReadMethod(string Name, bool QuickSend = false, bool FineClock = false, IReadOnlyDictionary<uint, uint>? Timers = null)
{
    public static readonly ReadMethod AsBefore = new("As before");

    public static readonly uint[] TimerIds = { J2534.T5_MAX, J2534.T2_MAX, J2534.T3_MAX, J2534.T1_MAX, J2534.T4_MAX };

    /// <summary>Cable timers that won on the Jeep on 2026-12-25: 113 ms per byte instead of 714, no repeats in 434 bytes.</summary>
    public static readonly IReadOnlyDictionary<uint, uint> FirstRun = new Dictionary<uint, uint>
    {
        [J2534.T1_MAX] = 10, [J2534.T2_MAX] = 10, [J2534.T3_MAX] = 20, [J2534.T5_MAX] = 10,
    };

    public static string TimerName(uint id) => id switch
    {
        J2534.T1_MAX => "T1", J2534.T2_MAX => "T2", J2534.T3_MAX => "T3", J2534.T4_MAX => "T4", J2534.T5_MAX => "T5", _ => $"0x{id:X}",
    };

    public string TimerText => Timers == null ? "" : string.Join(" ", Timers.Select(t => $"{TimerName(t.Key)}={t.Value}"));

    public ReadMethod With(string name, IEnumerable<KeyValuePair<uint, uint>> changes)
    {
        var t = new Dictionary<uint, uint>();
        if (Timers != null) foreach (KeyValuePair<uint, uint> k in Timers) t[k.Key] = k.Value;
        foreach (KeyValuePair<uint, uint> k in changes) t[k.Key] = k.Value;
        return this with { Name = name, Timers = t };
    }
}

/// <summary>What one method did in the speed test.</summary>
public sealed record MethodResult(ReadMethod Method, bool Correct, double MsPerByte, int Bytes, string Note, int Misses = 0, double Typical = 0);
