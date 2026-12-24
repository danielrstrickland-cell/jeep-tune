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

    /// <summary>Math.Clamp stand-in (Math.Clamp is not in .NET Framework 4.6).</summary>
    public static int Clamp(int value, int min, int max) => value < min ? min : (value > max ? max : value);

    /// <summary>Stream.ReadExactly stand-in: reads exactly <paramref name="count"/> bytes or throws.</summary>
    public static void ReadExactly(Stream s, byte[] buffer, int offset, int count)
    {
        int done = 0;
        while (done < count)
        {
            int n = s.Read(buffer, offset + done, count - done);
            if (n <= 0) throw new EndOfStreamException();
            done += n;
        }
    }

    /// <summary>File.Move(src, dest, overwrite:true) stand-in: the 3-arg overload is not in .NET Framework 4.6.</summary>
    public static void MoveReplace(string src, string dest)
    {
        if (File.Exists(dest)) File.Delete(dest);
        File.Move(src, dest);
    }
}
