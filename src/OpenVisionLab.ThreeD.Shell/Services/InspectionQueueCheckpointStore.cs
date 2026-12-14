using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenVisionLab.ThreeD.Core;

namespace OpenVisionLab.ThreeD.Shell.Services;

// One unfinished batch per saved recipe in this user's record index. The Run directory
// is published atomically by ShellOrderedRunRecordWriter and is the only commit point.
internal sealed class InspectionQueueCheckpointStore(
    string recentRecordsPath, string? runRoot, ShellRunRecordPersistence records) : IDisposable
{
    private string? checkpointPath;
    private FileStream? lease;

    private string GetPath(string recipePath, string recipeSha256)
    {
        var key = Path.GetFullPath(recipePath).ToUpperInvariant() + "|" + recipeSha256.ToUpperInvariant();
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return Path.Combine(Path.GetFullPath(recentRecordsPath) + ".queues", name + ".json");
    }

    private void Acquire(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        lease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        checkpointPath = path;
    }

    public InspectionQueueCheckpoint? Load(string recipePath, string recipeSha256)
    {
        var path = GetPath(recipePath, recipeSha256);
        if (!File.Exists(path)) return null;
        Acquire(path);
        try
        {
            using var input = File.OpenRead(path);
            var checkpoint = InspectionQueueCheckpoint.Read(input);
            if (!string.Equals(checkpoint.RecipePath, recipePath, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(checkpoint.RecipeSha256, recipeSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            return checkpoint;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public (string Path, InspectionRunRecord? Record) ReadConfirmed(InspectionQueueCheckpoint checkpoint, InspectionQueueEntry entry)
    {
        var path = Path.Combine(ShellOrderedRunRecordWriter.ResolveRoot(runRoot), entry.RunId!, "run-record.json");
        var record = records.Read(path);
        var matches = record is { WorkflowKind: RunRecordWorkflowKind.Inspection }
            && record.RunId == entry.RunId
            && string.Equals(record.Source.Path, entry.SourcePath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(record.Source.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase)
            && string.Equals(record.Recipe.Path, checkpoint.RecipePath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(record.Recipe.Sha256, checkpoint.RecipeSha256, StringComparison.OrdinalIgnoreCase);
        return (path, matches ? record : null);
    }

    public void Save(InspectionQueueCheckpoint checkpoint)
    {
        var path = GetPath(checkpoint.RecipePath, checkpoint.RecipeSha256);
        if (lease is null)
        {
            Acquire(path);
            if (File.Exists(path))
            {
                Dispose();
                throw new IOException("An unfinished inspection list already exists.");
            }
        }
        if (path != checkpointPath) throw new InvalidDataException();
        var staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, checkpoint);
                if (stream.Length > InspectionQueueCheckpoint.MaximumBytes) throw new InvalidDataException();
                stream.Flush(flushToDisk: true);
            }
            File.Move(staging, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(staging)) File.Delete(staging);
        }
    }

    public void Clear()
    {
        if (checkpointPath is not null) File.Delete(checkpointPath);
        Dispose();
    }

    public void Dispose()
    {
        lease?.Dispose();
        lease = null;
        checkpointPath = null;
    }
}
