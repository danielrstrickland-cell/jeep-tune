using System.Globalization;
using System.Text;

namespace JeepFlasher.Core;

/// <summary>Where a write is in its destructive sequence. Recorded in the journal and the recovery session file.</summary>
public enum WritePhase
{
    None = 0,
    /// <summary>Programming every byte to 0x00 (pre-erase conditioning).</summary>
    Zeroing,
    Zeroed,
    Erasing,
    Erased,
    Writing,
    Written,
    Verified,
}

/// <summary>
/// The recovery session: what is saved to disk BEFORE the erase so a write interrupted by power loss can be finished
/// even when the half-written computer can no longer answer a part-number read (findings §5.1).
///
/// <see cref="WriteGate"/> normally authorizes a write from the part number read out of the RUNNING program. A
/// partially erased ("Non-Responsive") module can't answer, so <see cref="WriteReadiness.Recovery"/> authorizes the
/// rewrite from this saved file instead — but ONLY when <see cref="ImageSha256"/> matches the image being written, so
/// recovery can never flash a different file than the one that was interrupted.
/// </summary>
public sealed class WriteSession
{
    /// <summary>SHA-256 of the image this session is burning. Recovery proceeds only if it matches the current image.</summary>
    public required string ImageSha256 { get; init; }
    /// <summary>Part number read from the computer at the moment the session was saved (before the erase).</summary>
    public required string ConnectedPart { get; init; }
    /// <summary>The identified flash chip type.</summary>
    public required FlashChip Chip { get; init; }
    /// <summary>How far the destructive sequence had got.</summary>
    public WritePhase Phase { get; set; }
    /// <summary>Image bytes conditioned/written so far (for progress display only).</summary>
    public int Progress { get; set; }

    /// <summary>Writes the session as a few "key=value" lines (no JSON: identical on .NET 8 and .NET Framework 4.6).</summary>
    public void Save(string path)
    {
        var sb = new StringBuilder();
        sb.Append("sha=").Append(ImageSha256).Append('\n');
        sb.Append("part=").Append(ConnectedPart).Append('\n');
        sb.Append("chip=").Append(Chip.ToString()).Append('\n');
        sb.Append("phase=").Append(Phase.ToString()).Append('\n');
        sb.Append("progress=").Append(Progress.ToString(CultureInfo.InvariantCulture)).Append('\n');
        // Write to a temp file then move into place so a crash never leaves a half-written session file.
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, sb.ToString(), Encoding.ASCII);
        Compat.MoveReplace(tmp, path);
    }

    /// <summary>Reads a session file, or null if it is missing or unreadable.</summary>
    public static WriteSession? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            string sha = "", part = "";
            FlashChip chip = FlashChip.Unknown;
            WritePhase phase = WritePhase.None;
            int progress = 0;
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq);
                string val = line.Substring(eq + 1);
                switch (key)
                {
                    case "sha": sha = val; break;
                    case "part": part = val; break;
                    case "chip": Enum.TryParse(val, out chip); break;
                    case "phase": Enum.TryParse(val, out phase); break;
                    case "progress": int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out progress); break;
                }
            }
            if (sha.Length == 0) return null;
            return new WriteSession { ImageSha256 = sha, ConnectedPart = part, Chip = chip, Phase = phase, Progress = progress };
        }
        catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
