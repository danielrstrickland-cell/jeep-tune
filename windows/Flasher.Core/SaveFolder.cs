namespace JeepFlasher.Core;

/// <summary>Where reads are saved, always as a full path, and where an unfinished one from an earlier version may be.</summary>
public static class SaveFolder
{
    public const string Name = "JeepFlasher";

    /// <summary>Documents\JeepFlasher. Windows can report no Documents folder at all; then a folder beside the program.</summary>
    public static string Choose(string documents, string programDir) =>
        Path.GetFullPath(Path.Combine(Path.IsPathRooted(documents) ? documents : programDir, Name));

    /// <summary>
    /// The unfinished read with the most bytes for this file name, or null. Looks in the save folder, beside the program,
    /// and beside programs in neighboring folders: version 0.2 and older saved there when Windows named no Documents folder.
    /// </summary>
    public static string? FindPart(string saveDir, string programDir, IEnumerable<string> alsoIn, string stem)
    {
        var dirs = new List<string> { saveDir, Path.Combine(programDir, Name) };
        string? parent = Path.GetDirectoryName(Path.GetFullPath(programDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        foreach (string? root in new[] { parent }.Concat(alsoIn))
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            dirs.Add(Path.Combine(root, Name));
            try { dirs.AddRange(Directory.GetDirectories(root).Select(d => Path.Combine(d, Name))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a folder we may not list */ }
        }
        string? best = null;
        long most = 0;
        foreach (string dir in dirs.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (string f in Directory.GetFiles(dir, stem + "*.bin.part").OrderBy(f => f))
                    if (new FileInfo(f).Length > most) { most = new FileInfo(f).Length; best = f; }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a folder we may not read */ }
        }
        return best;
    }
}
