using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AccessRelay.GoogleColab;

internal sealed record ColabWorkerRequest(
    ColabJob Job,
    ColabStagedBundle Bundle,
    ImmutableDictionary<string, string> Parameters,
    string OutputRoot,
    string QuarantineRoot,
    decimal EstimatedUnitsPerHour = 2.0m,
    ColabCheckpoint? Resume = null,
    bool ReuseInputs = false,
    bool CacheInDrive = false);

internal sealed record ColabPhaseUpdate(Guid JobId, ColabTransferPhase Phase, int Percent, string Message, int? CheckpointEpoch = null);

internal sealed class ColabWorker : IColabWorker
{
    internal const long DefaultUploadChunkBytes = 8L * 1024 * 1024;
    private readonly IColabTransferRuntime _transfer;
    private readonly ColabRecipeCatalog _catalog;
    private readonly ColabConsentRegistry _consent;
    private readonly TimeProvider _clock;
    private readonly long _uploadChunkBytes;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, ColabWorkerRequest> _pending = [];
    private readonly Dictionary<Guid, ColabValidatedOutput> _outputs = [];
    private readonly List<string> _diagnostics = [];
    private readonly Action<ColabPhaseUpdate>? _onPhase;

    internal ColabWorker(
        IColabTransferRuntime transfer,
        ColabRecipeCatalog catalog,
        ColabConsentRegistry consent,
        TimeProvider clock,
        Action<ColabPhaseUpdate>? onPhase = null,
        long uploadChunkBytes = DefaultUploadChunkBytes)
    {
        if (uploadChunkBytes <= 0) throw new ArgumentOutOfRangeException(nameof(uploadChunkBytes));
        _transfer = transfer;
        _catalog = catalog;
        _consent = consent;
        _clock = clock;
        _onPhase = onPhase;
        _uploadChunkBytes = uploadChunkBytes;
    }

    internal ImmutableArray<string> DiagnosticLog
    {
        get { lock (_gate) return [.. _diagnostics]; }
    }

    internal void Register(ColabWorkerRequest request)
    {
        lock (_gate)
            if (!_pending.TryAdd(request.Job.JobId, request))
                throw new ColabException(ColabFailure.Duplicate);
    }

    internal void RegisterApproved(ColabWorkerRequest request)
    {
        Register(request);
        var job = request.Job;
        _consent.Grant(job.SessionId, job.JobId, request.Bundle.Preview.ManifestSha256, job.RecipeId);
    }

    internal void Unregister(ColabJob job)
    {
        _consent.Revoke(job.SessionId, job.JobId);
        lock (_gate) _pending.Remove(job.JobId);
    }

    internal ColabValidatedOutput? GetPublishedOutput(Guid jobId)
    {
        lock (_gate) return _outputs.TryGetValue(jobId, out var o) ? o : null;
    }

    private void Log(string message)
    {
        lock (_gate)
        {
            if (_diagnostics.Count >= 200) _diagnostics.RemoveAt(0);
            _diagnostics.Add($"[{_clock.GetUtcNow():O}] {message}");
        }
    }

    private void Emit(Guid jobId, ColabTransferPhase phase, int percent, string message, int? checkpointEpoch = null)
    {
        Log($"job={jobId:N} phase={phase} pct={percent} msg={message}");
        _onPhase?.Invoke(new ColabPhaseUpdate(jobId, phase, percent, message, checkpointEpoch));
    }

    public bool Approved(ColabJob job, ColabDevice device)
    {
        var recipe = _catalog.Find(job.RecipeId);
        if (recipe is null || recipe.Workload != job.Workload || device.FreeMiB < recipe.MinimumFreeMiB) return false;
        ColabWorkerRequest? request;
        lock (_gate) _pending.TryGetValue(job.JobId, out request);
        if (request is null || request.Job.SessionId != job.SessionId || request.Job.RecipeId != job.RecipeId) return false;
        if (job.Limits.MaxDuration > recipe.MaxDuration) return false;
        return _consent.IsGranted(job.SessionId, job.JobId, request.Bundle.Preview.ManifestSha256, job.RecipeId);
    }

    public async Task<ImmutableArray<ColabArtifact>> RunAsync(
        ColabJob job,
        string ownedName,
        Action<int, decimal> report,
        CancellationToken token)
    {
        ColabWorkerRequest? request;
        lock (_gate) _pending.TryGetValue(job.JobId, out request);
        if (request is null) throw new ColabException(ColabFailure.NotApproved);
        var recipe = _catalog.Find(job.RecipeId) ?? throw new ColabException(ColabFailure.NotApproved);
        if (!_consent.IsGranted(job.SessionId, job.JobId, request.Bundle.Preview.ManifestSha256, job.RecipeId))
            throw new ColabException(ColabFailure.NotApproved);

        string remotePrefix = $"/content/{ownedName}-job-{job.JobId:N}";
        string remoteInputs = request.ReuseInputs
            ? $"/content/{ownedName}-job-{job.SessionId:N}-cache-{request.Bundle.Artifact.Sha256}.zip"
            : remotePrefix + "-inputs.zip";
        string remoteCheckpoint = remotePrefix + "-checkpoint";
        int epochs = int.Parse(request.Parameters.GetValueOrDefault("epochs", "10"), CultureInfo.InvariantCulture);
        var checkpoint = recipe.EntryScript == "Train-BallDetector.py"
            ? new ColabCheckpointStore(Path.GetDirectoryName(request.OutputRoot)!, request.Bundle.Preview, epochs) : null;
        string remoteConfig = remotePrefix + "-config.json";
        string remoteOutputs = remotePrefix + "-outputs.zip";
        string remoteBase = $"/content/{ownedName}/job-{job.JobId:N}";
        string localJobDir = Path.Combine(request.Bundle.StagingDirectory, "run-" + job.JobId.ToString("N"));
        string localConfig = Path.Combine(localJobDir, "job-config.json");
        string localRunner = Path.Combine(localJobDir, "bootstrap_runner.py");
        string localOutputArchive = Path.Combine(localJobDir, "outputs.zip");
        long startedAt = _clock.GetTimestamp();

        decimal Estimate()
        {
            decimal elapsedHours = (decimal)_clock.GetElapsedTime(startedAt).Ticks / TimeSpan.TicksPerHour;
            decimal est = Math.Round(Math.Max(0.0001m, elapsedHours * request.EstimatedUnitsPerHour), 4, MidpointRounding.AwayFromZero);
            return Math.Min(est, job.Limits.MaxComputeUnits);
        }

        int lastPercent = 0;
        object progressGate = new();
        void Report(int percent, ColabTransferPhase phase, string message, int? epoch = null)
        {
            lock (progressGate)
            {
                int bounded = Math.Clamp(percent, lastPercent, 99);
                lastPercent = bounded;
                Emit(job.JobId, phase, bounded, message, epoch);
                report(bounded, Estimate());
            }
        }

        var remoteCleanupPaths = new List<string> { remoteConfig, remoteOutputs };
        if (!request.ReuseInputs) remoteCleanupPaths.Add(remoteInputs);
        if (checkpoint is not null)
        {
            remoteCleanupPaths.Add(remoteCheckpoint + ".json");
            remoteCleanupPaths.Add(remoteCheckpoint + ".pt");
        }
        var uploadedRemoteChunks = new List<string>();
        bool chunksCleanedRemotely = false;
        try
        {
            token.ThrowIfCancellationRequested();
            Report(5, ColabTransferPhase.Staging, "Preparing structured configuration.");
            Directory.CreateDirectory(localJobDir);

            if (!string.Equals(ColabStaging.ComputeFileSha256(request.Bundle.ArchivePath), request.Bundle.Artifact.Sha256,
                StringComparison.OrdinalIgnoreCase))
                throw new ColabException(ColabFailure.TransferFailed);

            long archiveBytes = new FileInfo(request.Bundle.ArchivePath).Length;
            bool cached = request.ReuseInputs && await CheckCacheAsync(job.SessionId, localJobDir, remoteInputs,
                request.Bundle.Artifact.Sha256, token).ConfigureAwait(false);
            bool driveHit = request.CacheInDrive && !cached && await ColabDatasetCache.RestoreAsync(
                _transfer, job, localJobDir, remoteInputs, request.Bundle.Artifact.Sha256, archiveBytes, token).ConfigureAwait(false);
            cached |= driveHit;
            var localChunkPaths = new List<(string LocalPath, string RemotePath)>();
            if (!cached && archiveBytes > _uploadChunkBytes)
            {
                int chunkIndex = 0;
                byte[] copyBuffer = new byte[Math.Min(1024 * 1024, (int)Math.Min(int.MaxValue, _uploadChunkBytes))];
                using var archiveStream = new FileStream(request.Bundle.ArchivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                while (archiveStream.Position < archiveStream.Length)
                {
                    token.ThrowIfCancellationRequested();
                    string localChunk = Path.Combine(localJobDir, $"part-{chunkIndex:D3}.bin");
                    string remoteChunk = $"{remoteInputs}.part{chunkIndex:D3}";
                    long remainingForChunk = Math.Min(_uploadChunkBytes, archiveStream.Length - archiveStream.Position);
                    using (var chunkStream = new FileStream(localChunk, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        while (remainingForChunk > 0)
                        {
                            int toRead = (int)Math.Min(copyBuffer.Length, remainingForChunk);
                            int read = archiveStream.Read(copyBuffer, 0, toRead);
                            if (read <= 0) break;
                            chunkStream.Write(copyBuffer, 0, read);
                            remainingForChunk -= read;
                        }
                    }
                    localChunkPaths.Add((localChunk, remoteChunk));
                    chunkIndex++;
                }
            }

            string[] resumeParts = [];
            if (request.Resume is { } resume)
            {
                if (checkpoint is null) throw new ColabException(ColabFailure.NotApproved);
                Report(12, ColabTransferPhase.Uploading, $"Restoring the verified checkpoint from epoch {resume.Epoch}.");
                resumeParts = await checkpoint.RestoreAsync(resume, _transfer, job.SessionId, remoteCheckpoint, localJobDir,
                    remoteCleanupPaths, token).ConfigureAwait(false);
            }
            string[] inputChunks = localChunkPaths.Select(c => c.RemotePath).ToArray();
            int maxDurationSeconds = (int)Math.Clamp(job.Limits.MaxDuration.TotalSeconds - 60, 30, 7200);
            var configPayload = new
            {
                schemaVersion = 1,
                recipeId = recipe.RecipeId,
                workload = recipe.Workload.ToString(),
                entryScript = recipe.EntryScript,
                requiresCuda = recipe.RequiresCuda,
                maxDurationSeconds,
                remoteBase,
                inputArchive = remoteInputs,
                inputChunks,
                inputSha256 = request.Bundle.Artifact.Sha256,
                keepInputs = request.ReuseInputs,
                saveDriveCache = request.CacheInDrive && !driveHit,
                checkpoint = checkpoint is not null ? remoteCheckpoint : null,
                resumeParts,
                resumeSha256 = request.Resume?.Sha256,
                outputArchive = remoteOutputs,
                expectedOutputFiles = recipe.ExpectedOutputFiles,
                options = recipe.Options,
                parameters = SanitizeParameters(request.Parameters, recipe)
            };
            await File.WriteAllTextAsync(localConfig, JsonSerializer.Serialize(configPayload), ColabNativeCli.Utf8NoBom, token).ConfigureAwait(false);
            var runner = (request.CacheInDrive ? ColabDatasetCache.Python + "\n" : "") + BuildBootstrapScript(remoteConfig);
            await File.WriteAllTextAsync(localRunner, runner, ColabNativeCli.Utf8NoBom, token).ConfigureAwait(false);

            token.ThrowIfCancellationRequested();
            Report(15, ColabTransferPhase.Uploading, cached ? "Reusing the verified dataset on this runtime." : "Uploading reviewed dataset bundle.");
            try
            {
                if (localChunkPaths.Count > 0)
                {
                    for (int i = 0; i < localChunkPaths.Count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var (localChunk, remoteChunk) = localChunkPaths[i];
                        uploadedRemoteChunks.Add(remoteChunk);
                        await _transfer.UploadAsync(job.SessionId, localChunk, remoteChunk, token).ConfigureAwait(false);
                        try { File.Delete(localChunk); } catch (IOException) { }
                        int pct = 15 + (int)Math.Round(((i + 1) / (double)localChunkPaths.Count) * 9.0);
                        Report(Math.Min(pct, 24), ColabTransferPhase.Uploading,
                            $"Uploaded dataset chunk {i + 1} of {localChunkPaths.Count}.");
                    }
                }
                else if (!cached)
                {
                    await _transfer.UploadAsync(job.SessionId, request.Bundle.ArchivePath, remoteInputs, token).ConfigureAwait(false);
                }
                await _transfer.UploadAsync(job.SessionId, localConfig, remoteConfig, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (ColabException) { throw; }
            catch (Exception) { throw new ColabException(ColabFailure.TransferFailed); }

            token.ThrowIfCancellationRequested();
            Report(25, ColabTransferPhase.Executing, $"Running fixed recipe {recipe.RecipeId}.");
            using var signals = new SemaphoreSlim(0, 1);
            var execution = _transfer.ExecuteFileAsync(job.SessionId, localRunner, job.Limits.MaxDuration, line =>
            {
                if (line.StartsWith("CHECKPOINT ", StringComparison.Ordinal))
                {
                    if (signals.CurrentCount == 0) signals.Release();
                    return;
                }
                if (line == "AR_CHUNKS_CLEANED")
                {
                    chunksCleanedRemotely = true;
                    return;
                }
                var m = Regex.Match(line, @"\APROGRESS\s+([0-9]{1,3})\b");
                if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pct))
                    Report(25 + (int)(Math.Clamp(pct, 0, 100) * 0.55), ColabTransferPhase.Executing, $"Recipe progress {pct}%.");
            }, token);

            if (checkpoint != null)
            {
                // CLI releases can buffer output. Also look for a checkpoint on a timer.
                int saved = request.Resume?.Epoch ?? 0;
                async Task StoreCheckpointAsync()
                {
                    if (await checkpoint.CaptureAsync(_transfer, job.SessionId, remoteCheckpoint, localJobDir,
                            saved, token).ConfigureAwait(false) is not { } verified) return;
                    saved = verified.Epoch;
                    Report(25 + saved * 55 / epochs, ColabTransferPhase.Executing,
                        $"Saved epoch {saved} of {epochs} locally.", saved);
                }
                while (!execution.IsCompleted)
                {
                    using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
                    var tick = signals.WaitAsync(TimeSpan.FromSeconds(15), wait.Token);
                    await Task.WhenAny(execution, tick).ConfigureAwait(false);
                    wait.Cancel();
                    if (execution.IsCompleted) break;
                    token.ThrowIfCancellationRequested();
                    await StoreCheckpointAsync().ConfigureAwait(false);
                }
                if (!token.IsCancellationRequested && saved < epochs)
                    await StoreCheckpointAsync().ConfigureAwait(false);
            }
            await execution.ConfigureAwait(false);

            token.ThrowIfCancellationRequested();
            Report(82, ColabTransferPhase.Downloading, "Downloading outputs to quarantine.");
            try { await _transfer.DownloadAsync(job.SessionId, remoteOutputs, localOutputArchive, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (ColabException) { throw; }
            catch (Exception) { throw new ColabException(ColabFailure.TransferFailed); }

            token.ThrowIfCancellationRequested();
            Report(90, ColabTransferPhase.Validating, "Validating downloaded outputs.");
            var validated = ColabQuarantine.ExtractAndPublish(
                localOutputArchive, recipe, job, request.QuarantineRoot, request.OutputRoot);
            lock (_gate) _outputs[job.JobId] = validated;
            checkpoint?.Forget();
            Report(99, ColabTransferPhase.Completed, "Outputs validated and published as candidate.");
            return validated.Artifacts;
        }
        catch (OperationCanceledException)
        {
            Emit(job.JobId, ColabTransferPhase.Cancelled, lastPercent, "Job cancelled.");
            throw;
        }
        catch (ColabException ex)
        {
            string detail = string.IsNullOrWhiteSpace(ex.Message) ? ex.Reason.ToString() : $"{ex.Reason}: {ex.Message}";
            Emit(job.JobId, ColabTransferPhase.Failed, lastPercent, $"Job failed: {detail}");
            throw;
        }
        catch (Exception)
        {
            Emit(job.JobId, ColabTransferPhase.Failed, lastPercent, "Job failed during execution.");
            throw new ColabException(ColabFailure.ExecutionFailed);
        }
        finally
        {
            Emit(job.JobId, ColabTransferPhase.CleaningUp, lastPercent, "Cleaning temporary staging and remote files.");
            if (!chunksCleanedRemotely && uploadedRemoteChunks.Count > 0)
                remoteCleanupPaths.AddRange(uploadedRemoteChunks);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            foreach (string remotePath in remoteCleanupPaths)
            {
                if (cleanup.IsCancellationRequested || token.IsCancellationRequested) break; // Session shutdown discards the owned VM.
                try { await _transfer.RemoveRemoteAsync(job.SessionId, remotePath, cleanup.Token).ConfigureAwait(false); }
                catch (Exception) { Log($"job={job.JobId:N} remote-cleanup-unconfirmed file={Path.GetFileName(remotePath)}"); }
            }
            ColabStaging.TryDeleteDirectory(localJobDir);
            ColabStaging.TryDeleteDirectory(request.Bundle.StagingDirectory);
            Unregister(job);
        }
    }

    private async Task<bool> CheckCacheAsync(Guid sessionId, string local, string archive, string digest, CancellationToken token)
    {
        // Only a locally constructed, session-scoped content address can enter the script.
        if (!ColabPolicy.IsHash(digest) || !ColabNativeCli.ValidRemotePath(sessionId, archive))
            throw new ColabException(ColabFailure.InvalidRequest);
        string script = Path.Combine(local, "verify_cache.py");
        await File.WriteAllTextAsync(script, $$"""
            import hashlib, pathlib
            cached = pathlib.Path("{{archive}}")
            if cached.is_file() and not cached.is_symlink():
                with cached.open("rb") as stream:
                    if hashlib.file_digest(stream, "sha256").hexdigest() == "{{digest}}":
                        print("AR_CACHE_HIT", flush=True)
            """, ColabNativeCli.Utf8NoBom, token).ConfigureAwait(false);
        bool reuse = false;
        await _transfer.ExecuteFileAsync(sessionId, script, TimeSpan.FromMinutes(1),
            line => { if (line == "AR_CACHE_HIT") reuse = true; }, token).ConfigureAwait(false);
        return reuse;
    }

    private static Dictionary<string, string> SanitizeParameters(
        ImmutableDictionary<string, string> parameters,
        ColabRecipeDefinition recipe)
    {
        var clean = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in parameters)
        {
            if (!Regex.IsMatch(key, @"\A[a-zA-Z0-9_-]{1,40}\z"))
                throw new ColabException(ColabFailure.InvalidRequest);
            if (value.Length > 256 || value.Contains('\0') || value.Contains('\n') || value.Contains('\r'))
                throw new ColabException(ColabFailure.InvalidRequest);
            if (key == "epochs" && (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int epochs)
                || epochs < 1 || epochs > recipe.MaxEpochs))
                throw new ColabException(ColabFailure.InvalidRequest);
            clean[key] = value;
        }
        return clean;
    }

    private static string BuildBootstrapScript(string remoteConfigPath)
    {
        if (!Regex.IsMatch(remoteConfigPath, @"\A/content/ar-[a-f0-9]{32}-job-[a-f0-9]{32}-config\.json\z"))
            throw new ColabException(ColabFailure.InvalidRequest);
        return $$"""
            import hashlib
            import importlib.util
            import json
            import pathlib
            import shutil
            import stat
            import subprocess
            import sys
            import zipfile

            CONFIG_PATH = pathlib.Path("{{remoteConfigPath}}")
            ALLOWED_OUT_EXTS = {".onnx", ".json", ".jsonl", ".csv", ".txt", ".log", ".pt", ".safetensors"}

            def sha256_file(path):
                h = hashlib.sha256()
                with open(path, "rb") as f:
                    for chunk in iter(lambda: f.read(65536), b""):
                        h.update(chunk)
                return h.hexdigest()

            def safe_extract(zip_path, dest):
                dest = dest.resolve()
                dest.mkdir(parents=True, exist_ok=True)
                with zipfile.ZipFile(zip_path, "r") as zf:
                    for info in zf.infolist():
                        mode = (info.external_attr >> 16)
                        if stat.S_ISLNK(mode):
                            raise RuntimeError("SYMLINK_REJECTED")
                        if info.filename.startswith("/") or ".." in pathlib.PurePosixPath(info.filename).parts:
                            raise RuntimeError("PATH_TRAVERSAL_REJECTED")
                        target = (dest / info.filename).resolve()
                        if dest not in target.parents and target != dest:
                            raise RuntimeError("PATH_TRAVERSAL_REJECTED")
                        if info.is_dir():
                            target.mkdir(parents=True, exist_ok=True)
                        else:
                            target.parent.mkdir(parents=True, exist_ok=True)
                            with zf.open(info, "r") as src, open(target, "wb") as dst:
                                shutil.copyfileobj(src, dst)

            def discover_vision_sessions(dataset_root):
                train_dirs = []
                val_dirs = []
                candidates = []
                if (dataset_root / "session.json").is_file() and (dataset_root / "labels.json").is_file():
                    candidates.append(dataset_root)
                for labels_path in sorted(dataset_root.rglob("labels.json")):
                    parent = labels_path.parent
                    if (parent / "session.json").is_file() and parent not in candidates:
                        candidates.append(parent)
                for folder in candidates:
                    labels = json.loads((folder / "labels.json").read_text(encoding="utf-8-sig"))
                    split = labels.get("split")
                    if split == "train":
                        train_dirs.append(str(folder.resolve()))
                    elif split == "validation":
                        val_dirs.append(str(folder.resolve()))
                return train_dirs, val_dirs

            def main():
                cfg = json.loads(CONFIG_PATH.read_text(encoding="utf-8-sig"))
                base = pathlib.Path(cfg["remoteBase"])
                work_in = base / "work_in"
                work_out = base / "work_out"
                input_archive = None
                try:
                    work_out.mkdir(parents=True, exist_ok=True)
                    input_archive = pathlib.Path(cfg["inputArchive"])
                    chunks = cfg.get("inputChunks") or []
                    if chunks:
                        input_archive.parent.mkdir(parents=True, exist_ok=True)
                        with open(input_archive, "wb") as dst:
                            for chunk_name in chunks:
                                chunk_path = pathlib.Path(chunk_name)
                                with open(chunk_path, "rb") as src:
                                    shutil.copyfileobj(src, dst, length=1024 * 1024)
                                chunk_path.unlink(missing_ok=True)
                        print("AR_CHUNKS_CLEANED", flush=True)
                    expected_sha = str(cfg["inputSha256"]).lower()
                    if sha256_file(input_archive).lower() != expected_sha:
                        raise RuntimeError("INPUT_ARCHIVE_SHA_MISMATCH")
                    if cfg["saveDriveCache"]:
                        ar_cache_dataset(input_archive, expected_sha)
                    safe_extract(input_archive, work_in)

                    requires_cuda = bool(cfg.get("requiresCuda", True))
                    if requires_cuda:
                        import torch
                        if not torch.cuda.is_available():
                            raise RuntimeError("CUDA_UNAVAILABLE")

                    entry_name = cfg["entryScript"]
                    entry = work_in / entry_name
                    if not entry.is_file():
                        entry = next(work_in.rglob(entry_name), None)
                    if entry is None:
                        raise RuntimeError("RECIPE_SCRIPT_MISSING")

                    params = cfg.get("parameters", {})
                    epochs = int(params.get("epochs", 10))
                    max_seconds = int(cfg.get("maxDurationSeconds", 1800))
                    dataset_root = work_in / "dataset"

                    argv = [sys.executable, str(entry), "--out", str(work_out)]
                    if entry_name == "Train-AutopilotPolicy.py":
                        manifest_rel = params.get("dataset-manifest", "dataset/dataset-manifest.json")
                        manifest_path = (work_in / manifest_rel).resolve()
                        argv.extend([
                            "--dataset-manifest", str(manifest_path),
                            "--epochs", str(epochs),
                            "--max-seconds", str(max_seconds),
                        ])
                        if requires_cuda:
                            argv.extend(["--device", "cuda"])
                        if importlib.util.find_spec("onnx") is None:
                            argv.append("--allow-no-onnx")
                    elif entry_name in ("Train-VisionModel.py", "Run-VisionExperiments.py"):
                        train_dirs, val_dirs = discover_vision_sessions(dataset_root)
                        if not train_dirs or not val_dirs:
                            raise RuntimeError("VISION_SPLITS_MISSING")
                        argv.extend(["--train", *train_dirs, "--validation", *val_dirs, "--epochs", str(epochs)])
                        if requires_cuda:
                            argv.extend(["--device", "cuda"])
                        if entry_name == "Run-VisionExperiments.py":
                            thresholds = next(dataset_root.rglob("locked-thresholds.json"), None)
                            if thresholds is None:
                                raise RuntimeError("LOCKED_THRESHOLDS_MISSING")
                            argv.extend([
                                "--locked-thresholds", str(thresholds.resolve()),
                                "--max-run-seconds", str(max(60, max_seconds)),
                            ])
                    elif entry_name == "Train-BallDetector.py":
                        # The export is checked against PyTorch on the runtime, so both packages have to be there.
                        for package, version in (("onnx", "1.23.2"), ("onnxruntime", "1.31.1")):
                            if importlib.util.find_spec(package) is None:
                                subprocess.check_call([sys.executable, "-m", "pip", "install", "-q", f"{package}=={version}"])
                        train_dirs, val_dirs = discover_vision_sessions(dataset_root)
                        if not train_dirs or not val_dirs:
                            raise RuntimeError("VISION_SPLITS_MISSING")
                        argv.extend(["--train", *train_dirs, "--validation", *val_dirs, "--epochs", str(epochs)])
                        argv.extend(cfg.get("options", []))
                        checkpoint = pathlib.Path(cfg["checkpoint"] + ".pt")
                        status_file = checkpoint.with_suffix(".json")
                        argv.extend(["--checkpoint", str(checkpoint)])
                        if cfg.get("resumeParts"):
                            with checkpoint.open("wb") as dst:
                                for part in cfg["resumeParts"]:
                                    with open(part, "rb") as src:
                                        shutil.copyfileobj(src, dst)
                            if sha256_file(checkpoint) != cfg["resumeSha256"]:
                                raise RuntimeError("CHECKPOINT_SHA_MISMATCH")
                            argv.extend(["--resume", str(checkpoint)])
                        if not requires_cuda:
                            argv.append("--cpu")
                    else:
                        raise RuntimeError("UNSUPPORTED_RECIPE_SCRIPT")

                    saw_oom = False
                    proc = subprocess.Popen(
                        argv,
                        stdout=subprocess.PIPE,
                        stderr=subprocess.STDOUT,
                        text=True,
                        encoding="utf-8",
                        errors="replace",
                        bufsize=1,
                    )
                    assert proc.stdout is not None
                    for raw_line in proc.stdout:
                        line = raw_line.strip()
                        if not line:
                            continue
                        if "out of memory" in line.lower():
                            saw_oom = True
                        if line.startswith("CHECKPOINT ") and entry_name == "Train-BallDetector.py":
                            epoch = int(line.split()[1])
                            # The trainer replaces the file atomically. A second read after
                            # the digest prevents publication across a replacement boundary.
                            stat_before = checkpoint.stat()
                            info = {"Epoch": epoch, "Bytes": stat_before.st_size, "Sha256": sha256_file(checkpoint)}
                            stat_after = checkpoint.stat()
                            stable = (stat_before.st_ino, stat_before.st_mtime_ns) == (stat_after.st_ino, stat_after.st_mtime_ns)
                            if stable and 0 < epoch <= epochs:
                                pending = status_file.with_suffix(".tmp")
                                pending.write_text(json.dumps(info), encoding="utf-8")
                                pending.replace(status_file)
                                print(f"CHECKPOINT {epoch}", flush=True)
                        elif line.startswith("PROGRESS "):
                            print(line, flush=True)
                        elif line.startswith("{") and '"epoch"' in line:
                            try:
                                parsed = json.loads(line)
                                ep = int(parsed.get("epoch", 0))
                                if epochs > 0 and ep >= 1:
                                    pct = min(100, int(round((ep / epochs) * 100.0)))
                                    print(f"PROGRESS {pct}", flush=True)
                            except (ValueError, TypeError):
                                pass
                    returncode = proc.wait()

                    error = None
                    status = "ok" if returncode == 0 else "failed"
                    if returncode == 3 or (returncode != 0 and saw_oom):
                        error = "OUT_OF_MEMORY"

                    files = []
                    for item in sorted(work_out.rglob("*")):
                        if item.is_file() and item.suffix.lower() in ALLOWED_OUT_EXTS:
                            rel = item.relative_to(work_out).as_posix()
                            files.append({"path": rel, "bytes": item.stat().st_size, "sha256": sha256_file(item)})

                    manifest = {"schemaVersion": 1, "recipeId": cfg["recipeId"], "status": status, "error": error, "files": files}
                    manifest_path = work_out / "outputs-manifest.json"
                    manifest_path.write_text(json.dumps(manifest), encoding="utf-8")

                    out_zip = pathlib.Path(cfg["outputArchive"])
                    with zipfile.ZipFile(out_zip, "w", compression=zipfile.ZIP_DEFLATED) as zf:
                        for f in files:
                            zf.write(work_out / f["path"], arcname=f["path"])
                        zf.write(manifest_path, arcname="outputs-manifest.json")
                finally:
                    if input_archive is not None and not cfg.get("keepInputs"):
                        input_archive.unlink(missing_ok=True)
                    shutil.rmtree(base, ignore_errors=True)

            if __name__ == "__main__":
                main()
            """;
    }
}
