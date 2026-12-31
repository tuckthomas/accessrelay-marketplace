using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AccessRelay.GoogleColab;

internal sealed record ColabCheckpoint(int Epoch, long Bytes, string Sha256);

// Content-addressed resume slot. CLI credentials and executable checkpoint formats never
// enter the UI. Only the reviewed trainer on the runtime deserializes the weights.
internal sealed class ColabCheckpointStore
{
    private const int MaxBytes = 128 * 1024 * 1024;
    private readonly string _dir;
    private readonly int _epochs;
    private string Pointer => Path.Combine(_dir, "latest.json");
    internal string FilePath(ColabCheckpoint checkpoint) => Path.Combine(_dir, checkpoint.Sha256 + ".pt");

    internal ColabCheckpointStore(string root, ColabUploadPreview preview, int epochs)
    {
        _epochs = epochs;
        string key = $"v1:{preview.DestinationAccountLabel.Trim().ToLowerInvariant()}:{preview.RecipeId}:{preview.ManifestSha256}:{epochs}";
        _dir = Path.Combine(root, "checkpoints", Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key))));
    }

    private ColabCheckpoint? Metadata(string file)
    {
        if (new FileInfo(file) is not { Exists: true, Length: > 0 and <= 4096, LinkTarget: null }) return null;
        var info = JsonSerializer.Deserialize<ColabCheckpoint>(File.ReadAllBytes(file));
        return info is { Epoch: > 0, Bytes: > 0 and <= MaxBytes } && info.Epoch <= _epochs &&
            ColabPolicy.IsHash(info.Sha256) ? info : null;
    }

    internal ColabCheckpoint? Latest()
    {
        try
        {
            var info = Metadata(Pointer);
            if (info is null || new FileInfo(FilePath(info)) is not { Exists: true, LinkTarget: null } file ||
                file.Length != info.Bytes || file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                !string.Equals(ColabStaging.ComputeFileSha256(file.FullName), info.Sha256, StringComparison.OrdinalIgnoreCase))
                return null;
            return info;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    internal void Forget()
    {
        // Only this account, recipe, exact script/dataset manifest and epoch schedule.
        ColabStaging.TryDeleteDirectory(_dir);
    }

    internal async Task<ColabCheckpoint?> CaptureAsync(
        IColabTransferRuntime transfer, Guid sessionId, string remote, string local, int current, CancellationToken token)
    {
        string manifest = Path.Combine(local, "incoming.json");
        string pending = Path.Combine(local, "incoming.pt");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            var ct = timeout.Token;
            File.Delete(manifest);
            await transfer.DownloadAsync(sessionId, remote + ".json", manifest, ct).ConfigureAwait(false);
            var info = Metadata(manifest);
            if (info == null || info.Epoch <= current) return null;
            File.Delete(pending);
            await transfer.DownloadAsync(sessionId, remote + ".pt", pending, ct).ConfigureAwait(false);
            if (new FileInfo(pending).Length != info.Bytes ||
                !string.Equals(ColabStaging.ComputeFileSha256(pending), info.Sha256, StringComparison.OrdinalIgnoreCase))
                return null; // The trainer replaced the checkpoint between reads. Keep the previous one.
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(_dir);
            var previous = Latest();
            if (previous != null && previous.Epoch >= info.Epoch) return previous;
            File.Move(pending, FilePath(info), overwrite: true);
            File.Move(manifest, Pointer, overwrite: true);
            if (previous != null && previous.Sha256 != info.Sha256) File.Delete(FilePath(previous));
            return info;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ColabException or OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return null; // No complete remote checkpoint yet, or a transient transfer failure.
        }
    }

    internal async Task<string[]> RestoreAsync(ColabCheckpoint resume, IColabTransferRuntime transfer, Guid sessionId,
        string remote, string local, List<string> cleanup, CancellationToken token)
    {
        if (Latest() != resume) throw new ColabException(ColabFailure.NotApproved, "The approved checkpoint changed. Preview again.");
        using var input = File.OpenRead(FilePath(resume));
        byte[] buffer = new byte[ColabWorker.DefaultUploadChunkBytes];
        var chunks = new List<string>();
        while (input.Position < input.Length)
        {
            var part = remote + $".part{chunks.Count:D3}";
            string path = Path.Combine(local, $"resume-{chunks.Count:D3}.bin");
            int size = (int)Math.Min(input.Length - input.Position, buffer.Length);
            await input.ReadExactlyAsync(buffer.AsMemory(0, size), token).ConfigureAwait(false);
            await using (var output = File.Create(path))
                await output.WriteAsync(buffer.AsMemory(0, size), token).ConfigureAwait(false);
            cleanup.Add(part);
            await transfer.UploadAsync(sessionId, path, part, token).ConfigureAwait(false);
            chunks.Add(part);
            File.Delete(path);
        }
        return [.. chunks];
    }
}
