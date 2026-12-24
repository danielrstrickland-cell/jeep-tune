using System.Security.Cryptography;
using System.Text;

namespace JeepFlasher.Core;

/// <summary>
/// Small helpers written to behave identically on .NET 8 and on the .NET Framework 4.8 build (the
/// Windows 7 target), so the rest of Core has a single code path instead of per-framework #ifs.
/// </summary>
internal static class Compat
{
    /// <summary>Lower-case hex SHA-256 of the bytes (e.g. "2d3c2ff4..."). Same output on both frameworks.</summary>
    public static string Sha256Hex(byte[] data)
    {
        byte[] hash;
        using (var sha = SHA256.Create()) hash = sha.ComputeHash(data);
        var sb = new StringBuilder(hash.Length * 2);
        foreach (byte b in hash) sb.Append(b.ToString("x2"));
        return sb.ToString();
    }
}
