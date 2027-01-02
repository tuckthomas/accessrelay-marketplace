using System.Collections.Immutable;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AccessRelay.GoogleColab;

internal sealed record ColabRecipeDefinition(
    string RecipeId,
    string PluginId,
    string Title,
    ColabWorkload Workload,
    string Description,
    string AuditScript,
    string EntryScript,
    int MinimumFreeMiB,
    int MaxEpochs,
    TimeSpan MaxDuration,
    int MaxFileCount,
    long MaxTotalBytes,
    long MaxOutputBytes,
    ImmutableArray<string> AllowedInputExtensions,
    ImmutableArray<string> ExpectedOutputFiles,
    string License,
    bool RequiresCuda = true)
{
    /// <summary>Fixed settings for the training script. They come from this reviewed list, never from a request.</summary>
    public ImmutableArray<string> Options { get; init; } = [];
}

internal sealed class ColabRecipeCatalog
{
    internal static readonly ColabRecipeCatalog Default = new([
        new(
            "policy-imitation-v1",
            "nba2k27-autopilot",
            "Autopilot ML imitation policy training",
            ColabWorkload.PolicyTraining,
            "Behavioral cloning on game-split possessions; exports ONNX candidate and manifest only.",
            "Audit-AutopilotDataset.py",
            "Train-AutopilotPolicy.py",
            MinimumFreeMiB: 2048,
            MaxEpochs: 200,
            MaxDuration: TimeSpan.FromHours(2),
            MaxFileCount: 256,
            MaxTotalBytes: 1L * 1024 * 1024 * 1024,
            MaxOutputBytes: 256L * 1024 * 1024,
            AllowedInputExtensions: [".json", ".jsonl", ".csv", ".parquet", ".npy", ".npz", ".py", ".yaml", ".yml"],
            ExpectedOutputFiles: ["manifest.json", "training-run.json"],
            License: "MIT/Apache-2.0 compatible dependencies (PyTorch, ONNX)"),
        new(
            "policy-experiment-v1",
            "nba2k27-autopilot",
            "Autopilot ML policy experiment",
            ColabWorkload.PolicyExperiment,
            "Bounded architecture/seed experiment comparing imitation policy variants.",
            "Audit-AutopilotDataset.py",
            "Train-AutopilotPolicy.py",
            MinimumFreeMiB: 2048,
            MaxEpochs: 100,
            MaxDuration: TimeSpan.FromHours(2),
            MaxFileCount: 256,
            MaxTotalBytes: 1L * 1024 * 1024 * 1024,
            MaxOutputBytes: 256L * 1024 * 1024,
            AllowedInputExtensions: [".json", ".jsonl", ".csv", ".parquet", ".npy", ".npz", ".py", ".yaml", ".yml"],
            ExpectedOutputFiles: ["training-run.json", "manifest.json"],
            License: "MIT/Apache-2.0 compatible dependencies (PyTorch, ONNX)"),
        new(
            "vision-train-v1",
            "nba2k27-auto-green",
            "Auto-Green vision model training",
            ColabWorkload.VisionTraining,
            "Reviewed vision dataset trained remotely with CUDA, evaluated and promoted locally.",
            "Audit-VisionDataset.py",
            "Train-VisionModel.py",
            MinimumFreeMiB: 4096,
            MaxEpochs: 200,
            MaxDuration: TimeSpan.FromHours(2),
            MaxFileCount: 512,
            MaxTotalBytes: 2L * 1024 * 1024 * 1024,
            MaxOutputBytes: 512L * 1024 * 1024,
            AllowedInputExtensions: [".json", ".jsonl", ".csv", ".npy", ".npz", ".png", ".jpg", ".jpeg", ".bgra", ".py", ".yaml", ".yml"],
            ExpectedOutputFiles: ["manifest.json", "training-run.json"],
            License: "MIT/Apache-2.0 compatible dependencies (PyTorch, ONNX)"),
        new(
            "vision-experiments-v1",
            "nba2k27-auto-green",
            "Auto-Green vision experiments",
            ColabWorkload.VisionExperiment,
            "Bounded vision experiments returning metrics and optional candidate bundle.",
            "Audit-VisionDataset.py",
            "Run-VisionExperiments.py",
            MinimumFreeMiB: 4096,
            MaxEpochs: 100,
            MaxDuration: TimeSpan.FromHours(2),
            MaxFileCount: 512,
            MaxTotalBytes: 2L * 1024 * 1024 * 1024,
            MaxOutputBytes: 512L * 1024 * 1024,
            AllowedInputExtensions: [".json", ".jsonl", ".csv", ".npy", ".npz", ".png", ".jpg", ".jpeg", ".bgra", ".py", ".yaml", ".yml"],
            ExpectedOutputFiles: ["experiment-results.json"],
            License: "MIT/Apache-2.0 compatible dependencies (PyTorch, ONNX)"),
        BallDetector("ball-detector-train-v1", "NBA 2K27 ball detector training",
            "Trains the ball and rim detector on reviewed pictures. The held-out test stays on this PC."),
        BallDetector("ball-detector-more-balls-v1", "NBA 2K27 ball detector: extra drawn balls",
            "The same training with up to three extra balls placed in each picture. Compare both on the validation games.", "--extra-balls", "3"),
        BallDetector("ball-detector-three-pictures-v1", "NBA 2K27 ball detector: three pictures",
            "The same training with the two pictures before each one. Compare both on the validation games.", "--frames", "3"),
        BallDetector("ball-detector-plain-balls-v1", "NBA 2K27 ball detector: without ball color changes",
            "The same training without new colors and patterns on the ball. It shows whether those changes help.", "--no-local"),
        BallDetectorWithLicense("ball-detector-resnet18-v1", "NBA 2K27 ball detector: ResNet-18 pretrained (1 picture + extra balls)",
            "Pretrained BSD-3-Clause ResNet-18 encoder with a stride-4 FPN head and up to three extra balls.",
            "Torchvision ResNet-18 (BSD-3-Clause) + 0BSD FPN head. PyTorch BSD-3-Clause, ONNX Apache-2.0, ONNX Runtime MIT.",
            "--backbone", "resnet18", "--width", "96", "--extra-balls", "3", "--rate", "0.001"),
        BallDetectorWithLicense("ball-detector-resnet18-3f-v1", "NBA 2K27 ball detector: ResNet-18 pretrained (3 pictures + extra balls)",
            "Pretrained BSD-3-Clause ResNet-18 encoder with 3-frame input, stride-4 FPN head, and up to three extra balls.",
            "Torchvision ResNet-18 (BSD-3-Clause) + 0BSD FPN head. PyTorch BSD-3-Clause, ONNX Apache-2.0, ONNX Runtime MIT.",
            "--backbone", "resnet18", "--width", "96", "--frames", "3", "--extra-balls", "3", "--rate", "0.001")
    ]);

    private static ColabRecipeDefinition BallDetector(string id, string title, string description, params string[] options) =>
        BallDetectorWithLicense(id, title, description,
            "Own network, no outside checkpoint. PyTorch BSD-3-Clause, ONNX Apache-2.0, ONNX Runtime MIT.", options);

    private static ColabRecipeDefinition BallDetectorWithLicense(string id, string title, string description, string license, params string[] options) => new(
        id,
        "nba2k27-dribble-moves",
        title,
        ColabWorkload.VisionTraining,
        description,
        "Audit-BallDataset.py",
        "Train-BallDetector.py",
        MinimumFreeMiB: 4096,
        MaxEpochs: 200,
        MaxDuration: TimeSpan.FromHours(2),
        MaxFileCount: 512,
        MaxTotalBytes: 2L * 1024 * 1024 * 1024,
        MaxOutputBytes: 256L * 1024 * 1024,
        AllowedInputExtensions: [".json", ".npz", ".py"],
        ExpectedOutputFiles: ["manifest.json", "training-run.json"],
        License: license)
        { Options = ["--repeat", "4", .. options] };

    private readonly ImmutableDictionary<string, ColabRecipeDefinition> _recipes;

    internal ColabRecipeCatalog(IEnumerable<ColabRecipeDefinition> recipes) =>
        _recipes = recipes.ToImmutableDictionary(r => r.RecipeId, StringComparer.Ordinal);

    internal IReadOnlyCollection<ColabRecipeDefinition> All => _recipes.Values.ToArray();
    internal ColabRecipeDefinition? Find(string recipeId) => _recipes.TryGetValue(recipeId, out var r) ? r : null;

    internal ColabPolicy ToPolicy(IEnumerable<ColabWorkload> enabledWorkloads)
    {
        var enabled = enabledWorkloads.ToHashSet();
        var map = _recipes.Values
            .Where(r => enabled.Contains(r.Workload))
            .GroupBy(r => r.Workload)
            .ToImmutableDictionary(g => g.Key, g => g.Select(r => r.RecipeId).ToImmutableHashSet(StringComparer.Ordinal));
        return new ColabPolicy(map);
    }
}

internal sealed record ColabStagedBundle(
    ColabUploadPreview Preview,
    string ArchivePath,
    string StagingDirectory,
    ColabArtifact Artifact);

internal sealed record ColabValidatedOutput(
    string PublishedDirectory,
    ImmutableArray<ColabArtifact> Artifacts,
    ImmutableArray<string> VerifiedFiles);

internal sealed class ColabConsentRegistry
{
    private readonly object _gate = new();
    private readonly HashSet<(Guid SessionId, Guid JobId, string ManifestSha256, string RecipeId)> _grants = [];

    internal void Grant(Guid sessionId, Guid jobId, string manifestSha256, string recipeId)
    {
        if (sessionId == Guid.Empty || jobId == Guid.Empty || !ColabPolicy.IsHash(manifestSha256) ||
            !ColabPolicy.IsIdentifier(recipeId))
            throw new ColabException(ColabFailure.InvalidRequest);
        lock (_gate) _grants.Add((sessionId, jobId, manifestSha256.ToLowerInvariant(), recipeId));
    }

    internal bool IsGranted(Guid sessionId, Guid jobId, string manifestSha256, string recipeId)
    {
        if (sessionId == Guid.Empty || jobId == Guid.Empty || string.IsNullOrWhiteSpace(manifestSha256))
            return false;
        lock (_gate) return _grants.Contains((sessionId, jobId, manifestSha256.ToLowerInvariant(), recipeId));
    }

    internal void Revoke(Guid sessionId, Guid jobId)
    {
        lock (_gate) _grants.RemoveWhere(g => g.SessionId == sessionId && g.JobId == jobId);
    }
}

internal static class ColabStaging
{
    private static readonly Regex UnsafeSecretName = new(
        @"(?i)(^\.env(\..+)?$|\.key$|\.pem$|\.pfx$|\.p12$|\.token$|\.kdbx$|^sessions\.json$|^credentials|^id_rsa|^id_ed25519)",
        RegexOptions.Compiled);

    private static readonly HashSet<string> ExcludedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", "node_modules", "__pycache__", ".venv", "venv", "bin", "obj", ".vs"
    };

    internal static ColabStagedBundle Stage(
        ColabRecipeDefinition recipe,
        IReadOnlyDictionary<string, string> relativeToSourcePath,
        string stagingRoot,
        string destinationAccountLabel,
        IReadOnlyCollection<string>? trustedRoots = null)
    {
        if (relativeToSourcePath.Count == 0 || relativeToSourcePath.Count > recipe.MaxFileCount)
            throw new ColabException(ColabFailure.InvalidRequest);

        var normalizedRoots = (trustedRoots ?? [])
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r)))
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .OrderByDescending(r => r.Length)
            .ToArray();

        var allowed = recipe.AllowedInputExtensions.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var entries = new List<(string RelativePosix, string FullPath, long Bytes, string Category)>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;

        foreach (var (rawRelative, rawSource) in relativeToSourcePath.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            string relative = NormalizeSafeRelativePath(rawRelative);
            if (!seenPaths.Add(relative)) throw new ColabException(ColabFailure.InvalidRequest);

            string[] segments = relative.Split('/');
            if (segments.Any(s => ExcludedDirectories.Contains(s)))
                throw new ColabException(ColabFailure.NotApproved);
            string fileName = segments[^1];
            if (UnsafeSecretName.IsMatch(fileName))
                throw new ColabException(ColabFailure.NotApproved);
            string ext = Path.GetExtension(fileName);
            if (!allowed.Contains(ext))
                throw new ColabException(ColabFailure.NotApproved);

            if (!Path.IsPathFullyQualified(rawSource)) throw new ColabException(ColabFailure.InvalidRequest);
            var info = new FileInfo(rawSource);
            if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.LinkTarget != null)
                throw new ColabException(ColabFailure.NotApproved);
            EnsureNoSymlinkAncestor(info, normalizedRoots);

            long length = info.Length;
            if (length < 0 || totalBytes + length > recipe.MaxTotalBytes)
                throw new ColabException(ColabFailure.InvalidRequest);
            totalBytes += length;

            string category = Categorize(ext);
            entries.Add((relative, info.FullName, length, category));
        }

        string dir = Path.Combine(stagingRoot, "stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string archivePath = Path.Combine(dir, "inputs.zip");

        try
        {
            var staged = ImmutableArray.CreateBuilder<ColabStagedFile>(entries.Count);
            using (var stream = new FileStream(archivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false))
            {
                byte[] buffer = new byte[64 * 1024];
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                foreach (var entry in entries)
                {
                    string ext = Path.GetExtension(entry.RelativePosix);
                    var level = ext.ToLowerInvariant() is ".npz" or ".png" or ".jpg" or ".jpeg" or ".webp" or ".zip" or ".gz" or ".onnx"
                        ? CompressionLevel.NoCompression
                        : CompressionLevel.Fastest;
                    var zipEntry = zip.CreateEntry(entry.RelativePosix, level);
                    zipEntry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    using var input = new FileStream(entry.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    using var output = zipEntry.Open();
                    // Compute the manifest from exactly the bytes written into each ZIP entry.
                    long remaining = entry.Bytes;
                    while (remaining > 0)
                    {
                        int count = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                        if (count == 0) throw new ColabException(ColabFailure.NotApproved);
                        hash.AppendData(buffer, 0, count);
                        output.Write(buffer, 0, count);
                        remaining -= count;
                    }
                    if (input.ReadByte() != -1) throw new ColabException(ColabFailure.NotApproved);
                    staged.Add(new(entry.RelativePosix, entry.Bytes, Convert.ToHexStringLower(hash.GetHashAndReset()), entry.Category));
                }
            }

            string archiveSha = ComputeFileSha256(archivePath);
            long archiveBytes = new FileInfo(archivePath).Length;
            var stagedFiles = staged.MoveToImmutable();
            string manifestSha = ComputeManifestDigest(recipe.RecipeId, recipe.Workload, stagedFiles);
            var categories = stagedFiles.Select(f => f.Category).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToImmutableArray();
            var preview = new ColabUploadPreview(
                Guid.NewGuid(), manifestSha, recipe.Workload, recipe.RecipeId,
                stagedFiles.Length, totalBytes, categories,
                string.IsNullOrWhiteSpace(destinationAccountLabel) ? "Unverified account" : destinationAccountLabel.Trim(),
                stagedFiles);
            var artifact = new ColabArtifact(Guid.NewGuid(), ColabArtifactKind.ReviewedDataset, archiveBytes, archiveSha);
            return new ColabStagedBundle(preview, archivePath, dir, artifact);
        }
        catch
        {
            TryDeleteDirectory(dir);
            throw;
        }
    }

    internal static string NormalizeSafeRelativePath(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) throw new ColabException(ColabFailure.InvalidRequest);
        string normalized = raw.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Contains(':') || normalized.Contains('\0'))
            throw new ColabException(ColabFailure.InvalidRequest);
        string[] parts = normalized.Split('/');
        if (parts.Any(p => p.Length == 0 || p is "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new ColabException(ColabFailure.InvalidRequest);
        return string.Join('/', parts);
    }

    private static void EnsureNoSymlinkAncestor(FileInfo info, IReadOnlyList<string> trustedRoots)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string full = info.FullName;
        string? stopRoot = null;
        foreach (string root in trustedRoots)
        {
            if (full.StartsWith(root + Path.DirectorySeparatorChar, comparison))
            {
                stopRoot = root;
                break;
            }
        }

        var dir = info.Directory;
        while (dir is not null)
        {
            if (stopRoot is not null &&
                string.Equals(Path.TrimEndingDirectorySeparator(dir.FullName), stopRoot, comparison))
                break;
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint) || dir.LinkTarget != null)
                throw new ColabException(ColabFailure.NotApproved);
            dir = dir.Parent;
        }
    }

    private static string Categorize(string ext) => ext.ToLowerInvariant() switch
    {
        ".py" => "Reviewed script",
        ".json" or ".jsonl" or ".yaml" or ".yml" or ".csv" or ".parquet" => "Dataset metadata/table",
        ".png" or ".jpg" or ".jpeg" => "Reviewed image",
        ".npy" or ".npz" => "Numeric tensor",
        _ => "Data"
    };

    internal static string ComputeFileSha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    internal static string ComputeManifestDigest(string recipeId, ColabWorkload workload, ImmutableArray<ColabStagedFile> files)
    {
        var sb = new StringBuilder();
        sb.Append(recipeId).Append('|').Append(workload).Append('\n');
        foreach (var f in files.OrderBy(x => x.RelativePath, StringComparer.Ordinal))
            sb.Append(f.RelativePath).Append('|').Append(f.Bytes).Append('|').Append(f.Sha256.ToLowerInvariant()).Append('\n');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    internal static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

internal static class ColabQuarantine
{
    private static readonly HashSet<string> AllowedOutputExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".onnx", ".json", ".jsonl", ".csv", ".txt", ".log", ".pt", ".safetensors"
    };

    private static readonly HashSet<string> ForbiddenExecutableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".bat", ".cmd", ".ps1", ".sh", ".so", ".dylib", ".py", ".pyc", ".msi", ".com", ".scr", ".vbs", ".js"
    };

    private const int MaxEntries = 64;

    private sealed record OutputManifest(int SchemaVersion, string? RecipeId, string? Status, string? Error,
        List<OutputManifestFile>? Files);
    private sealed record OutputManifestFile(string Path, long Bytes, string Sha256);

    internal static ColabValidatedOutput ExtractAndPublish(
        string archivePath,
        ColabRecipeDefinition recipe,
        ColabJob job,
        string quarantineRoot,
        string outputRoot)
    {
        var archiveInfo = new FileInfo(archivePath);
        if (!archiveInfo.Exists || archiveInfo.Attributes.HasFlag(FileAttributes.ReparsePoint) || archiveInfo.LinkTarget != null)
            throw new ColabException(ColabFailure.TransferFailed);
        if (archiveInfo.Length <= 0 || archiveInfo.Length > recipe.MaxOutputBytes)
            throw new ColabException(ColabFailure.TransferFailed);

        string qDir = Path.Combine(quarantineRoot, "q-" + job.JobId.ToString("N"));
        string stagedOut = Path.Combine(outputRoot, ".staging-" + job.JobId.ToString("N"));
        string finalDir = Path.Combine(outputRoot, "candidate-" + job.JobId.ToString("N"));
        if (Directory.Exists(finalDir)) throw new ColabException(ColabFailure.Duplicate);

        Directory.CreateDirectory(qDir);
        try
        {
            long extractedTotal = 0;
            var extracted = new Dictionary<string, string>(StringComparer.Ordinal);
            using (var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false))
            {
                if (zip.Entries.Count == 0 || zip.Entries.Count > MaxEntries)
                    throw new ColabException(ColabFailure.TransferFailed);

                foreach (var entry in zip.Entries)
                {
                    int unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
                    if (unixMode == 0xA000) throw new ColabException(ColabFailure.TransferFailed);
                    if (string.IsNullOrEmpty(entry.Name) && entry.FullName.EndsWith('/')) continue;

                    string rel;
                    try { rel = ColabStaging.NormalizeSafeRelativePath(entry.FullName); }
                    catch (ColabException) { throw new ColabException(ColabFailure.TransferFailed); }
                    if (extracted.ContainsKey(rel)) throw new ColabException(ColabFailure.TransferFailed);

                    string ext = Path.GetExtension(rel);
                    if (ForbiddenExecutableExtensions.Contains(ext) || !AllowedOutputExtensions.Contains(ext))
                        throw new ColabException(ColabFailure.TransferFailed);

                    string target = Path.GetFullPath(Path.Combine(qDir, rel.Replace('/', Path.DirectorySeparatorChar)));
                    if (!target.StartsWith(Path.GetFullPath(qDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        throw new ColabException(ColabFailure.TransferFailed);

                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using var entryStream = entry.Open();
                    using var outStream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    byte[] buffer = new byte[16384];
                    int read;
                    while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        extractedTotal += read;
                        if (extractedTotal > recipe.MaxOutputBytes)
                            throw new ColabException(ColabFailure.TransferFailed);
                        outStream.Write(buffer, 0, read);
                    }
                    extracted[rel] = target;
                }
            }

            if (!extracted.TryGetValue("outputs-manifest.json", out var manifestPath))
                throw new ColabException(ColabFailure.TransferFailed);

            var manifest = JsonSerializer.Deserialize<OutputManifest>(
                File.ReadAllBytes(manifestPath),
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (manifest is null || manifest.SchemaVersion != 1 || manifest.Files is null)
                throw new ColabException(ColabFailure.TransferFailed);
            if (string.Equals(manifest.Error, "OUT_OF_MEMORY", StringComparison.OrdinalIgnoreCase))
                throw new ColabException(ColabFailure.AcceleratorUnavailable);
            if (!string.Equals(manifest.Status, "ok", StringComparison.OrdinalIgnoreCase))
                throw new ColabException(ColabFailure.ExecutionFailed);
            if (manifest.RecipeId != null && !string.Equals(manifest.RecipeId, recipe.RecipeId, StringComparison.Ordinal))
                throw new ColabException(ColabFailure.TransferFailed);

            var verified = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in manifest.Files)
            {
                string rel;
                try { rel = ColabStaging.NormalizeSafeRelativePath(f.Path); }
                catch (ColabException) { throw new ColabException(ColabFailure.TransferFailed); }
                if (!seen.Add(rel) || !extracted.TryGetValue(rel, out var localPath) || !ColabPolicy.IsHash(f.Sha256))
                    throw new ColabException(ColabFailure.TransferFailed);
                var info = new FileInfo(localPath);
                if (info.Length != f.Bytes || info.Length <= 0)
                    throw new ColabException(ColabFailure.TransferFailed);
                if (!string.Equals(ColabStaging.ComputeFileSha256(localPath), f.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new ColabException(ColabFailure.TransferFailed);

                string ext = Path.GetExtension(rel);
                if (ext.Equals(".json", StringComparison.OrdinalIgnoreCase))
                {
                    using var _ = JsonDocument.Parse(File.ReadAllBytes(localPath));
                }
                else if (ext.Equals(".onnx", StringComparison.OrdinalIgnoreCase) && info.Length < 8)
                    throw new ColabException(ColabFailure.TransferFailed);
                verified.Add(rel);
            }

            foreach (var required in recipe.ExpectedOutputFiles)
            {
                if (!verified.Any(v => string.Equals(Path.GetFileName(v), required, StringComparison.OrdinalIgnoreCase)))
                    throw new ColabException(ColabFailure.TransferFailed);
            }

            Directory.CreateDirectory(outputRoot);
            if (Directory.Exists(stagedOut)) ColabStaging.TryDeleteDirectory(stagedOut);
            Directory.CreateDirectory(stagedOut);
            foreach (var rel in verified)
            {
                string dst = Path.Combine(stagedOut, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(extracted[rel], dst, overwrite: false);
            }
            File.Copy(manifestPath, Path.Combine(stagedOut, "outputs-manifest.json"), overwrite: false);
            Directory.Move(stagedOut, finalDir);

            var artifacts = BuildArtifacts(job, finalDir, verified);
            return new ColabValidatedOutput(finalDir, artifacts, verified.ToImmutableArray());
        }
        catch (Exception e) when (e is JsonException or InvalidDataException)
        {
            throw new ColabException(ColabFailure.TransferFailed);
        }
        finally
        {
            ColabStaging.TryDeleteDirectory(qDir);
            ColabStaging.TryDeleteDirectory(stagedOut);
        }
    }

    private static ImmutableArray<ColabArtifact> BuildArtifacts(ColabJob job, string finalDir, List<string> verified)
    {
        var result = ImmutableArray.CreateBuilder<ColabArtifact>();
        foreach (var kind in job.Outputs)
        {
            string? match = kind switch
            {
                ColabArtifactKind.ModelBundle => verified.FirstOrDefault(v => v.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase))
                    ?? verified.FirstOrDefault(v => Path.GetFileName(v).Equals("manifest.json", StringComparison.OrdinalIgnoreCase)),
                ColabArtifactKind.Metrics => verified.FirstOrDefault(v =>
                        Path.GetFileName(v).Contains("metrics", StringComparison.OrdinalIgnoreCase) ||
                        Path.GetFileName(v).Equals("experiment-results.json", StringComparison.OrdinalIgnoreCase) ||
                        Path.GetFileName(v).Equals("training-run.json", StringComparison.OrdinalIgnoreCase))
                    ?? verified.FirstOrDefault(v => v.EndsWith(".json", StringComparison.OrdinalIgnoreCase)),
                _ => verified.FirstOrDefault()
            };
            if (match is null) throw new ColabException(ColabFailure.TransferFailed);
            string full = Path.Combine(finalDir, match.Replace('/', Path.DirectorySeparatorChar));
            long bytes = new FileInfo(full).Length;
            string sha = ColabStaging.ComputeFileSha256(full);
            Guid id;
            do { id = Guid.NewGuid(); } while (job.Inputs.Any(i => i.Id == id) || result.Any(r => r.Id == id));
            result.Add(new ColabArtifact(id, kind, bytes, sha));
        }
        return result.ToImmutable();
    }
}
