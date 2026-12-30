namespace JeepFlasher.Core;

/// <summary>Outcome of <see cref="ReadbackVerify.Verify"/>.</summary>
public readonly struct VerifyResult
{
    /// <summary>True when every checked byte matched.</summary>
    public readonly bool Ok;
    /// <summary>Absolute offset of the first byte that did not match, or -1 when <see cref="Ok"/>.</summary>
    public readonly int FirstMismatch;
    /// <summary>The byte read back at <see cref="FirstMismatch"/> (0 when Ok, or when nothing came back).</summary>
    public readonly byte Got;
    /// <summary>The byte expected at <see cref="FirstMismatch"/> (0 when Ok).</summary>
    public readonly byte Want;
    /// <summary>How many bytes were compared, including the mismatching one.</summary>
    public readonly int BytesChecked;

    public VerifyResult(bool ok, int firstMismatch, byte got, byte want, int bytesChecked)
    {
        Ok = ok;
        FirstMismatch = firstMismatch;
        Got = got;
        Want = want;
        BytesChecked = bytesChecked;
    }
}

/// <summary>
/// A quick verify after a write: reads back only the bytes that changed instead of the whole flash.
/// <para>
/// CAVEAT: these flash chips erase the WHOLE chip, so every write rewrites everything, including the bytes that did
/// not change. A quick verify CHECKS only a subset; a clean result says nothing about the bytes outside the ranges.
/// The first write must still get a full-range check.
/// </para>
/// </summary>
public static class ReadbackVerify
{
    /// <summary>
    /// The contiguous ranges covering every offset where the two images differ, each widened by <paramref name="pad"/>
    /// bytes on both sides (clamped to the image), with overlapping or touching ranges merged. In ascending order.
    /// </summary>
    /// <exception cref="ArgumentException">The images differ in length.</exception>
    public static IReadOnlyList<(int Start, int Len)> ChangedRanges(byte[] baseline, byte[] updated, int pad = 0)
    {
        if (baseline.Length != updated.Length)
            throw new ArgumentException($"Images differ in length: {baseline.Length} and {updated.Length} bytes.", nameof(updated));
        if (pad < 0) throw new ArgumentOutOfRangeException(nameof(pad));

        var ranges = new List<(int Start, int Len)>();
        int n = baseline.Length;
        for (int i = 0; i < n; i++)
        {
            if (baseline[i] == updated[i]) continue;
            int start = i - Math.Min(pad, i);
            int end = i + 1 + Math.Min(pad, n - i - 1);   // exclusive
            int last = ranges.Count - 1;
            if (last >= 0 && start <= ranges[last].Start + ranges[last].Len)
                ranges[last] = (ranges[last].Start, end - ranges[last].Start);
            else
                ranges.Add((start, end - start));
        }
        return ranges;
    }

    /// <summary>
    /// Reads each range with <paramref name="readRange"/>(start, len) and compares it to the same offsets of
    /// <paramref name="expected"/>, stopping at the first mismatch. A reply of the wrong length counts as a mismatch at
    /// the start of its range. With no ranges the result is Ok with 0 bytes checked.
    /// </summary>
    public static VerifyResult Verify(byte[] expected, IEnumerable<(int Start, int Len)> ranges, Func<int, int, byte[]> readRange)
    {
        int checkedBytes = 0;
        foreach (var (start, len) in ranges)
        {
            if (start < 0 || len <= 0 || start > expected.Length - len)
                throw new ArgumentOutOfRangeException(nameof(ranges), $"Range ({start}, {len}) is empty or outside the image.");
            byte[] got = readRange(start, len);
            if (got == null || got.Length != len)
                return new VerifyResult(false, start, got is { Length: > 0 } ? got[0] : (byte)0, expected[start], checkedBytes);
            for (int i = 0; i < len; i++)
            {
                checkedBytes++;
                if (got[i] != expected[start + i])
                    return new VerifyResult(false, start + i, got[i], expected[start + i], checkedBytes);
            }
        }
        return new VerifyResult(true, -1, 0, 0, checkedBytes);
    }
}
