using System.Security.Cryptography;

namespace OpenVisionLab.ThreeD.Data;

/// <summary>One synchronous Windows presentation update. The read handle excludes writes and replacement.</summary>
public sealed class C3DSourceReadLease : IDisposable
{
    private readonly FileStream stream;
    private readonly int thread = Environment.CurrentManagedThreadId;
    private readonly string hash;
    private readonly int width;
    private readonly int height;

    private C3DSourceReadLease(FileStream stream, C3DHeightGrid grid)
    {
        this.stream = stream;
        hash = grid.ContentSha256;
        width = grid.Width;
        height = grid.Height;
    }

    public static C3DSourceReadLease? TryAcquire(C3DHeightGrid? grid)
    {
        if (!OperatingSystem.IsWindows() || grid is null || grid.IsSignedDelta || grid.ValidSampleCount == 0
            || !string.Equals(Path.GetExtension(grid.SourcePath), ".c3d", StringComparison.OrdinalIgnoreCase))
            return null;
        FileStream? file = null;
        try
        {
            file = new FileStream(grid.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.SequentialScan);
            if (file.Length != grid.SourceByteLength ||
                !string.Equals(Convert.ToHexString(SHA256.HashData(file)), grid.ContentSha256, StringComparison.OrdinalIgnoreCase))
                return null;
            var lease = new C3DSourceReadLease(file, grid);
            file = null;
            return lease;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        finally { file?.Dispose(); }
    }

    public long ByteLength => stream.Length;

    public bool Matches(string? path, string? sha256, int columns, int rows) =>
        thread == Environment.CurrentManagedThreadId && stream.CanRead && width == columns && height == rows
        && string.Equals(stream.Name, path, StringComparison.Ordinal)
        && string.Equals(hash, sha256, StringComparison.OrdinalIgnoreCase);

    public void Dispose() => stream.Dispose();
}
