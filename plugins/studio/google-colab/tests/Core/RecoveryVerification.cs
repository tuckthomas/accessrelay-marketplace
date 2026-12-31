using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using AccessRelay.GoogleColab;

internal static class RecoveryVerification
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static ColabOwnerOptions Options(string root)
    {
        Directory.CreateDirectory(root);
        var id = Guid.NewGuid();
        return new(root, id, "example@example.invalid", Path.Combine(root, "missing-venv"),
            new(id, 100, true, 2048), [ColabWorkload.VisionTraining],
            new(ColabAccelerator.T4, new(4, TimeSpan.FromMinutes(20)), 1));
    }

    private static ColabWorkerRequest Stage(ColabOwnerOptions options, Guid sid)
    {
        string root = options.Directory;
        string script = Path.Combine(root, "Train-BallDetector.py");
        File.WriteAllText(script, "# local fixture\n");
        string labels = Path.Combine(root, "labels.json");
        File.WriteAllText(labels, "{}");
        var recipe = ColabRecipeCatalog.Default.Find("ball-detector-train-v1")!;
        var bundle = ColabStaging.Stage(recipe, new Dictionary<string, string>
        {
            ["Train-BallDetector.py"] = script, ["dataset/example/labels.json"] = labels
        }, Path.Combine(root, "staging"), options.Subscriber);
        var job = new ColabJob(ColabJob.CurrentVersion, Guid.NewGuid(), sid, recipe.Workload, recipe.RecipeId,
            [bundle.Artifact], new(2, TimeSpan.FromMinutes(10)), [ColabArtifactKind.ModelBundle, ColabArtifactKind.Metrics]);
        return new(job, bundle, ImmutableDictionary<string, string>.Empty.Add("epochs", "60"),
            Path.Combine(root, "candidates"), Path.Combine(root, "quarantine"));
    }

    internal static async Task RunOwnerAsync()
    {
        var options = await ColabWire.ReadAsync<ColabOwnerOptions>(Console.OpenStandardInput(), default);
        using var lease = File.Open(options.LockPath(), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var runtime = new SimulatedRuntime(options);
        await new ColabOwner(options, runtime, runtime).RunAsync();
    }

    private sealed class SimulatedRuntime(ColabOwnerOptions options) : IColabRuntime, IColabTransferRuntime
    {
        internal readonly FakeTransferRuntime Output = new() { RecipeId = "ball-detector-train-v1" };
        internal readonly List<(string Name, long Bytes)> Uploaded = [];
        internal bool Corrupt, UseCache, UseDrive, NoDrive;
        internal decimal Rate = 1.32m;
        internal Guid? Owner;
        internal bool Disconnect;
        internal int Stops;
        private readonly byte[] _data = new byte[ColabWorker.DefaultUploadChunkBytes + 100];
        public Task<Guid> IdentityAsync(CancellationToken ct) => Task.FromResult(options.Account);
        public Task<ColabAccountUsage> UsageAsync(CancellationToken ct) =>
            Task.FromResult(new ColabAccountUsage(34, Owner == null ? 0 : Rate, Owner == null ? 0 : 1, DateTimeOffset.UtcNow));
        public Task<ColabAssignment[]> SessionsAsync(CancellationToken ct) =>
            Task.FromResult<ColabAssignment[]>(Owner is Guid id
                ? [new(ColabNativeCli.Name(id), Disconnect ? "another" : "owned", "T4")] : []);
        public Task AllocateAsync(Guid id, ColabAccelerator a, CancellationToken ct)
        {
            Owner = id;
            File.AppendAllText(Path.Combine(options.Directory, "allocations"), "1");
            return Task.CompletedTask;
        }
        public Task<ColabDevice> ProbeAsync(Guid id, CancellationToken ct) => Task.FromResult(new ColabDevice(ColabAccelerator.T4, 16000));
        public Task StopAsync(Guid id, CancellationToken ct)
        {
            Check(id == Owner, "Stopping an unowned runtime.");
            Owner = null;
            Stops++;
            return Task.CompletedTask;
        }
        public Task UploadAsync(Guid id, string local, string remote, CancellationToken ct)
        {
            Uploaded.Add((remote, new FileInfo(local).Length));
            return Output.UploadAsync(id, local, remote, ct);
        }
        public Task DownloadAsync(Guid id, string remote, string local, CancellationToken ct)
        {
            if (remote.EndsWith("-checkpoint.json"))
                return File.WriteAllBytesAsync(local, JsonSerializer.SerializeToUtf8Bytes(new ColabCheckpoint(5, _data.Length,
                    Corrupt ? new string('0', 64) : Convert.ToHexStringLower(SHA256.HashData(_data)))), ct);
            if (remote.EndsWith("-checkpoint.pt")) return File.WriteAllBytesAsync(local, _data, ct);
            return Output.DownloadAsync(id, remote, local, ct);
        }
        public async Task ExecuteFileAsync(Guid id, string script, TimeSpan timeout, Action<string>? line, CancellationToken token)
        {
            if (Path.GetFileName(script) == "verify_cache.py") { if (UseCache) line?.Invoke("AR_CACHE_HIT"); return; }
            if (Path.GetFileName(script) == "restore_dataset.py")
            {
                line?.Invoke(NoDrive ? "AR_DRIVE_UNAVAILABLE" : UseDrive ? "AR_DRIVE_HIT" : "AR_DRIVE_MISS");
                return;
            }
            await Output.ExecuteFileAsync(id, script, timeout, line, token);
            line?.Invoke("CHECKPOINT 5");
            while (!File.Exists(Path.Combine(options.Directory, "finish")))
                await Task.Delay(50, token);
        }
        public Task RemoveRemoteAsync(Guid id, string remote, CancellationToken ct) => Task.CompletedTask;
    }

    internal static async Task RunAsync(string temp)
    {
        // The real worker entry point, deliberately pointing at an empty venv. No Google account or GPU.
        var badCli = Options(Path.Combine(temp, "native"));
        var package = Directory.CreateDirectory(Path.Combine(badCli.Directory, "package", "runtime"));
        string workerDll = typeof(ColabOwner).Assembly.Location;
        File.Copy(workerDll, Path.Combine(package.FullName, Path.GetFileName(workerDll)));
        await using (var native = new ColabOwnerClient(badCli, package.Parent!.FullName))
        {
            Check((await native.RefreshAsync()).Failure == ColabFailure.Unavailable, "Missing CLI must fail closed.");
            Check(File.Exists(badCli.StatusPath()), "Owner did not publish a status.");
        }
        Console.WriteLine("PASS packaged worker entry point and fail-closed CLI startup.");

        var options = Options(Path.Combine(temp, "owned"));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        Process? process = null;
        async Task Launch(CancellationToken ct)
        {
            Check(process == null, "Reconnection attempted a second owner.");
            var launch = new ProcessStartInfo("dotnet")
            {
                ArgumentList = { typeof(RecoveryVerification).Assembly.Location, "--fake-training-owner" },
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true
            };
            process = Process.Start(launch)!;
            await ColabWire.SendAsync(process.StandardInput.BaseStream, options, ct);
            process.StandardInput.Close();
        }
        try
        {
            var client = new ColabOwnerClient(options, "", Launch);
            var st = await client.StartAsync(options.Start, deadline.Token);
            Check(st is { State: ColabSessionState.Running, SessionId: not null }, "Allocation failed.");
            Guid id = st.SessionId!.Value;
            var request = Stage(options, id);
            Check((await client.SubmitTrainingAsync(request, deadline.Token)).State == ColabJobState.Running, "Admission failed.");
            await client.DisposeAsync();
            await using var connected = new ColabOwnerClient(options, "", Launch);
            Check((await connected.RefreshAsync()).ActiveJobId == request.Job.JobId, "Reopen lost active job.");
            while (connected.Read()?.CheckpointEpoch != 5) await Task.Delay(100, deadline.Token);
            Check(connected.Observe(id, request.Job.JobId).State == ColabJobState.Running &&
                connected.Observe(Guid.NewGuid(), request.Job.JobId).Failure == ColabFailure.UnknownJob, "Wrong session observation.");
            Check(File.ReadAllText(Path.Combine(options.Directory, "allocations")) == "1", "Reopen allocated twice.");
            Check(!File.ReadAllText(options.StatusPath()).Contains(options.Subscriber), "Checkpoint status exposed the account.");
            File.WriteAllText(Path.Combine(options.Directory, "finish"), "");
            while (connected.GetStatus().Cleanup != ColabCleanup.Confirmed) await Task.Delay(100, deadline.Token);
            Check(connected.Observe(id, request.Job.JobId) is { State: ColabJobState.Completed, Percent: 100 }, "Detached job failed.");
            Check(connected.GetStatus().AccountUsage is { ActiveAssignments: 0, UnitsPerHour: 0 }, "GPU shutdown unconfirmed.");
            Check(File.Exists(Path.Combine(request.OutputRoot, "candidate-" + request.Job.JobId.ToString("N"), "training-run.json")), "No candidate.");
            await connected.RefreshAsync(deadline.Token);
            Check(connected.Observe(id, request.Job.JobId).State == ColabJobState.Completed, "Same-owner refresh erased the result.");
            await connected.DisposeAsync();
            await process!.WaitForExitAsync(deadline.Token);
            process.Dispose();
            process = null;
            await using var fresh = new ColabOwnerClient(options, "", Launch);
            await fresh.RefreshAsync(deadline.Token);
            Check(fresh.Observe(id, request.Job.JobId).State == ColabJobState.Completed, "Owner restart erased the result.");
            Console.WriteLine("PASS detached process, verified local checkpoint, reconnect, single allocation, result and shutdown.");

            File.Delete(Path.Combine(options.Directory, "finish"));
            var next = await fresh.StartAsync(options.Start, deadline.Token);
            var cancel = Stage(options, next.SessionId!.Value);
            Check((await fresh.SubmitTrainingAsync(cancel, deadline.Token)).State == ColabJobState.Running, "Second admission failed.");
            await fresh.CancelAsync(cancel.Job.SessionId, cancel.Job.JobId);
            Check(fresh.Read() is { Job.State: ColabJobState.Cancelled, Status.Cleanup: ColabCleanup.Confirmed }, "Cancellation did not stop the GPU.");
            var last = await fresh.StartAsync(options.Start, deadline.Token);
            var crash = Stage(options, last.SessionId!.Value);
            Check((await fresh.SubmitTrainingAsync(crash, deadline.Token)).State == ColabJobState.Running, "Crash fixture admission failed.");
            process!.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(deadline.Token);
            process.Dispose();
            process = null;
            // Windows can hold the final process handles briefly after WaitForExit has completed.
            for (int i = 0; i < 40 && fresh.GetStatus().Cleanup != ColabCleanup.Unconfirmed; i++)
                await Task.Delay(100, deadline.Token);
            Check(fresh.GetStatus().Cleanup == ColabCleanup.Unconfirmed, $"Dead owner falsely reported a live worker: {fresh.GetStatus()}.");
            Check((await fresh.RefreshAsync(deadline.Token)).Failure == ColabFailure.CleanupRequired, "Abandoned runtime not reported.");
            Check((await fresh.StartAsync(options.Start, deadline.Token)).State == ColabSessionState.CleanupUnconfirmed, "Abandoned runtime allowed another GPU.");
            await fresh.ReconcileAsync();
            Check(fresh.Observe(last.SessionId.Value, crash.Job.JobId) is { State: ColabJobState.Failed, Failure: ColabFailure.CleanupRequired },
                "Reconciliation lost the interrupted job result.");
            Console.WriteLine("PASS closed-client refresh, owner restart, cancellation and unconfirmed owner crash.");
        }
        finally
        {
            if (process is not null)
            {
                if (!process.WaitForExit(3000)) process.Kill(entireProcessTree: true);
                process.Dispose();
            }
        }
        await CheckTransfers(temp);
        await CheckLimits(temp);
        await CheckDeadline(temp);
    }

    private static async Task CheckTransfers(string temp)
    {
        var options = Options(Path.Combine(temp, "transfers"));
        var transfer = new SimulatedRuntime(options);
        var sid = Guid.NewGuid();
        var request = Stage(options, sid);
        var preview = request.Bundle.Preview;
        var resume = new ColabCheckpointStore(options.Directory, preview, 60);
        var point = await resume.CaptureAsync(transfer, sid, "-checkpoint", options.Directory, 0, default);
        Check(point != null && resume.Latest() == point, "Valid checkpoint lost.");
        Check(new ColabCheckpointStore(options.Directory, preview, 55).Latest() == null &&
            new ColabCheckpointStore(options.Directory, preview with { DestinationAccountLabel = "different" }, 60).Latest() == null &&
            new ColabCheckpointStore(options.Directory, preview with { ManifestSha256 = new string('0', 64) }, 60).Latest() == null,
            "Checkpoint crossed account, manifest or schedule boundaries.");
        transfer.Corrupt = true;
        Check(await resume.CaptureAsync(transfer, sid, "-checkpoint", options.Directory, 0, default) == null &&
            resume.Latest() == point, "Corrupt transfer replaced a verified checkpoint.");
        Check(GoogleColabPlugin.ApprovalDigest(preview, 60, null, false) != GoogleColabPlugin.ApprovalDigest(preview, 60, point, false)
            && GoogleColabPlugin.ApprovalDigest(preview, 60, point, false) != GoogleColabPlugin.ApprovalDigest(preview, 60, point, true),
            "Resume and Drive storage must be bound to approval.");
        File.WriteAllText(Path.Combine(options.Directory, "finish"), "");
        var worker = new ColabWorker(transfer, ColabRecipeCatalog.Default, new(), TimeProvider.System);
        async Task Run(ColabWorkerRequest job)
        {
            worker.RegisterApproved(job);
            await worker.RunAsync(job.Job, ColabNativeCli.Name(sid), (_, _) => { }, default);
        }
        transfer.UseCache = true;
        await Run(request with { Resume = point, ReuseInputs = true });
        Check(transfer.Uploaded.Count(p => p.Name.Contains("-checkpoint.part")) == 2 &&
            transfer.Uploaded.All(p => p.Bytes <= ColabWorker.DefaultUploadChunkBytes && !p.Name.EndsWith(".zip")), "Resume chunking or runtime cache failed.");
        Check(resume.Latest() is null, "Completed job left an active resume slot.");
        transfer.Uploaded.Clear();
        transfer.UseDrive = true;
        await Run(Stage(options, sid) with { CacheInDrive = true });
        Check(transfer.Uploaded.Count == 1 && transfer.Uploaded[0].Name.EndsWith("-config.json"), "Drive reuse uploaded the dataset again.");
        using (var python = Process.Start(new ProcessStartInfo("python")
        {
            UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true,
            ArgumentList = { "-I", "-B", Path.Combine(AppContext.BaseDirectory, "verify_bootstrap.py"), options.Directory }
        })!)
        {
            await python.StandardInput.BaseStream.WriteAsync(transfer.Output.LastScriptBytes!);
            python.StandardInput.Close();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await python.WaitForExitAsync(deadline.Token);
            Check(python.ExitCode == 0, "Production bootstrap rejected the synthetic trainer.");
        }
        transfer.Uploaded.Clear();
        transfer.NoDrive = true;
        try
        {
            await Run(Stage(options, sid) with { CacheInDrive = true });
            throw new InvalidOperationException("Disconnected Drive allowed an upload.");
        }
        catch (ColabException e) when (e.Reason == ColabFailure.TransferFailed) { }
        Check(transfer.Uploaded.Count == 0, "Unavailable Drive uploaded files.");
        Console.WriteLine("PASS resume isolation, tamper rejection, chunking, cache hit and unavailable Drive.");
    }

    private static async Task CheckLimits(string temp)
    {
        foreach (bool mismatch in new[] { false, true })
        {
            var options = Options(Path.Combine(temp, "budget-" + mismatch));
            var runtime = new SimulatedRuntime(options);
            var worker = new ColabWorker(runtime, ColabRecipeCatalog.Default, new(), TimeProvider.System);
            await using var sessions = new ColabSessionManager(runtime, new ColabLedger(Path.Combine(options.Directory, "ledger")),
                options.Subscription, ColabRecipeCatalog.Default.ToPolicy(options.Enabled), worker, TimeProvider.System);
            var started = await sessions.StartAsync(options.Start);
            var job = Stage(options, started.SessionId!.Value);
            using var admission = new CancellationTokenSource();
            await sessions.SubmitTrainingAsync(job, admission.Token);
            admission.Cancel();
            Check(sessions.GetStatus().ActiveJobId == job.Job.JobId, "Closing the caller cancelled an approved job.");
            runtime.Rate = 200;
            runtime.Disconnect = mismatch;
            Check(!await sessions.PollAsync(started.SessionId.Value), "Exceeded limits failed to stop new work.");
            Check(mismatch ? runtime.Stops == 0 && sessions.GetStatus().Cleanup == ColabCleanup.Unconfirmed :
                runtime.Stops == 1 && sessions.GetStatus().Cleanup == ColabCleanup.Confirmed, "Budget or ownership enforcement failed.");
        }
        Console.WriteLine("PASS spend limit and unrelated endpoint preservation.");
    }

    private static async Task CheckDeadline(string temp)
    {
        var options = Options(Path.Combine(temp, "deadline"));
        var runtime = new SimulatedRuntime(options);
        var worker = new ColabWorker(runtime, ColabRecipeCatalog.Default, new(), TimeProvider.System);
        await using var sessions = new ColabSessionManager(runtime, new ColabLedger(Path.Combine(options.Directory, "ledger")),
            options.Subscription, ColabRecipeCatalog.Default.ToPolicy(options.Enabled), worker, TimeProvider.System);
        var st = await sessions.StartAsync(options.Start);
        var request = Stage(options, st.SessionId!.Value);
        var job = request.Job with { Limits = new(2m, TimeSpan.FromSeconds(1)) };
        await sessions.SubmitTrainingAsync(request with { Job = job }, default);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (sessions.GetStatus().Cleanup != ColabCleanup.Confirmed) await Task.Delay(100, deadline.Token);
        Check(runtime.Stops == 1 && sessions.Observe(job.SessionId, job.JobId).Failure == ColabFailure.TimedOut,
            "Hard deadline did not terminate the owned runtime.");
        Console.WriteLine("PASS automatic GPU shutdown at job deadline.");
    }
}
