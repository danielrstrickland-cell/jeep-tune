namespace JeepFlasher.Core;

/// <summary>
/// Reads all 256 KB into a file. Progress is kept in "name.part", so a dropped cable or a closed laptop lid
/// picks up where it stopped. The finished file only gets its real name when every byte is in.
/// </summary>
public sealed class ReadJob(Pcm pcm, string path)
{
    public const int Chunk = 256;
    private const int Overlap = 16;

    public string PartPath => path + ".part";

    /// <summary>Bytes already saved by an earlier run (a whole number of chunks).</summary>
    public int Saved()
    {
        if (!File.Exists(PartPath)) return 0;
        long len = new FileInfo(PartPath).Length;
        return (int)Math.Min(len - len % Chunk, Pcm.FlashSize);
    }

    /// <param name="progress">Called with bytes done after each chunk.</param>
    public byte[] Run(Action<int>? progress, CancellationToken cancel)
    {
        int start = Saved();
        byte[] img = new byte[Pcm.FlashSize];
        if (start > 0)
        {
            using (var f = File.OpenRead(PartPath)) Compat.ReadExactly(f, img, 0, start);
            // Same computer as before? The last saved bytes must read back the same.
            for (int a = start - Overlap; a < start; a++)
                if (pcm.ReadByte(a) != img[a])
                    throw new LinkException($"The saved part does not match this computer at 0x{a:X5}. Delete {Path.GetFileName(PartPath)} to start over.");
        }
        using (var f = new FileStream(PartPath, FileMode.OpenOrCreate, FileAccess.Write))
        {
            f.SetLength(start);
            f.Position = start;
            progress?.Invoke(start);
            for (int a = start; a < Pcm.FlashSize; a += Chunk)
            {
                cancel.ThrowIfCancellationRequested();
                for (int i = 0; i < Chunk; i++) img[a + i] = pcm.ReadByte(a + i);
                f.Write(img, a, Chunk);
                f.Flush(true);
                progress?.Invoke(a + Chunk);
            }
        }
        Compat.MoveReplace(PartPath, path);
        return img;
    }
}
