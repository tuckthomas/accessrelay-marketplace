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
    decimal EstimatedUnitsPerHour = 2.0m);

internal sealed record ColabPhaseUpdate(Guid JobId, ColabTransferPhase Phase, int Percent, string Message);

internal sealed class ColabWorker : IColabWorker
{
    private readonly IColabTransferRuntime _transfer;
    private readonly ColabRecipeCatalog _catalog;
    private readonly ColabConsentRegistry _consent;
    private readonly TimeProvider _clock;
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
        Action<ColabPhaseUpdate>? onPhase = null)
    {
        _transfer = transfer;
        _catalog = catalog;
        _consent = consent;
        _clock = clock;
        _onPhase = onPhase;
    }

    internal ImmutableArray<string> DiagnosticLog
    {
        get { lock (_gate) return [.. _diagnostics]; }
    }

    internal void Register(ColabWorkerRequest request)
    {
        lock (_gate) _pending[request.Job.JobId] = request;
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

    private void Emit(Guid jobId, ColabTransferPhase phase, int percent, string message)
    {
        Log($"job={jobId:N} phase={phase} pct={percent} msg={message}");
        _onPhase?.Invoke(new ColabPhaseUpdate(jobId, phase, percent, message));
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

        string remoteBase = $"/content/{ownedName}/job-{job.JobId:N}";
        string remoteInputs = remoteBase + "/inputs.zip";
        string remoteConfig = remoteBase + "/job-config.json";
        string remoteOutputs = remoteBase + "/outputs.zip";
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
        void Report(int percent, ColabTransferPhase phase, string message)
        {
            int bounded = Math.Clamp(percent, lastPercent, 99);
            lastPercent = bounded;
            Emit(job.JobId, phase, bounded, message);
            report(bounded, Estimate());
        }

        try
        {
            token.ThrowIfCancellationRequested();
            Report(5, ColabTransferPhase.Staging, "Preparing structured configuration.");
            Directory.CreateDirectory(localJobDir);

            if (!string.Equals(ColabStaging.ComputeFileSha256(request.Bundle.ArchivePath), request.Bundle.Artifact.Sha256,
                StringComparison.OrdinalIgnoreCase))
                throw new ColabException(ColabFailure.TransferFailed);

            var configPayload = new
            {
                schemaVersion = 1,
                recipeId = recipe.RecipeId,
                entryScript = recipe.EntryScript,
                requiresCuda = recipe.RequiresCuda,
                remoteBase,
                inputArchive = remoteInputs,
                outputArchive = remoteOutputs,
                expectedOutputFiles = recipe.ExpectedOutputFiles,
                parameters = SanitizeParameters(request.Parameters, recipe)
            };
            await File.WriteAllTextAsync(localConfig, JsonSerializer.Serialize(configPayload), Encoding.UTF8, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(localRunner, BuildBootstrapScript(remoteConfig), Encoding.UTF8, token).ConfigureAwait(false);

            token.ThrowIfCancellationRequested();
            Report(15, ColabTransferPhase.Uploading, "Uploading reviewed dataset bundle.");
            try
            {
                await _transfer.UploadAsync(job.SessionId, request.Bundle.ArchivePath, remoteInputs, token).ConfigureAwait(false);
                await _transfer.UploadAsync(job.SessionId, localConfig, remoteConfig, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (ColabException) { throw; }
            catch (Exception) { throw new ColabException(ColabFailure.TransferFailed); }

            token.ThrowIfCancellationRequested();
            Report(25, ColabTransferPhase.Executing, $"Running fixed recipe {recipe.RecipeId}.");
            await _transfer.ExecuteFileAsync(job.SessionId, localRunner, job.Limits.MaxDuration, line =>
            {
                var m = Regex.Match(line, @"\APROGRESS\s+([0-9]{1,3})\b");
                if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pct))
                    Report(25 + (int)(Math.Clamp(pct, 0, 100) * 0.55), ColabTransferPhase.Executing, $"Recipe progress {pct}%.");
            }, token).ConfigureAwait(false);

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
            Emit(job.JobId, ColabTransferPhase.Failed, lastPercent, $"Job failed: {ex.Reason}.");
            throw;
        }
        catch (Exception)
        {
            Emit(job.JobId, ColabTransferPhase.Failed, lastPercent, "Job failed during execution.");
            throw new ColabException(ColabFailure.ExecutionFailed);
        }
        finally
        {
            Emit(job.JobId, ColabTransferPhase.CleaningUp, lastPercent, "Cleaning temporary staging and remote directory.");
            try { await _transfer.RemoveRemoteAsync(job.SessionId, remoteBase, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception) { Log($"job={job.JobId:N} remote-cleanup-unconfirmed"); }
            ColabStaging.TryDeleteDirectory(localJobDir);
            ColabStaging.TryDeleteDirectory(request.Bundle.StagingDirectory);
            _consent.Revoke(job.SessionId, job.JobId);
            lock (_gate) _pending.Remove(job.JobId);
        }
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
        if (!Regex.IsMatch(remoteConfigPath, @"\A/content/ar-[a-f0-9]{32}/job-[a-f0-9]{32}/job-config\.json\z"))
            throw new ColabException(ColabFailure.InvalidRequest);
        return $$"""
            import hashlib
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

            def main():
                cfg = json.loads(CONFIG_PATH.read_text(encoding="utf-8"))
                base = pathlib.Path(cfg["remoteBase"])
                work_in = base / "work_in"
                work_out = base / "work_out"
                work_out.mkdir(parents=True, exist_ok=True)
                safe_extract(pathlib.Path(cfg["inputArchive"]), work_in)

                if cfg.get("requiresCuda", True):
                    import torch
                    if not torch.cuda.is_available():
                        raise RuntimeError("CUDA_UNAVAILABLE")

                entry = work_in / cfg["entryScript"]
                if not entry.is_file():
                    entry = next(work_in.rglob(cfg["entryScript"]), None)
                if entry is None:
                    raise RuntimeError("RECIPE_SCRIPT_MISSING")

                argv = [sys.executable, str(entry), "--out", str(work_out)]
                for key, val in sorted(cfg.get("parameters", {}).items()):
                    if key == "dataset-manifest":
                        argv.extend(["--dataset-manifest", str((work_in / val).resolve())])
                    else:
                        argv.extend([f"--{key}", str(val)])

                result = subprocess.run(argv, check=False)
                error = None
                status = "ok" if result.returncode == 0 else "failed"
                if result.returncode == 3:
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

            if __name__ == "__main__":
                main()
            """;
    }
}
