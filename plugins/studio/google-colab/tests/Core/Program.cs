using System.Collections.Immutable;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AccessRelay.GoogleColab;
using AccessRelayStudio.Core;

if (args is ["--fake-training-owner"])
{
    await RecoveryVerification.RunOwnerAsync();
    return;
}

string temp = Path.Combine(Path.GetTempPath(), "ar-google-colab-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
try
{
    if (args is ["--recovery-only"])
    {
        await RecoveryVerification.RunAsync(temp);
        return;
    }
    var clock = new TestClock();
    var account = Guid.NewGuid();
    var id = Guid.NewGuid();

    // 1. Native Windows CLI arg allowlist & real 0.8.1 output parsing (no WSL/Linux).
    string sampleLocal = Path.Combine(temp, "inputs.zip");
    string sampleRemote = $"/content/{ColabNativeCli.Name(id)}/job-{id:N}/inputs.zip";
    foreach (var cmd in Enum.GetValues<ColabNativeCli.Command>())
    {
        var cliArgs = ColabNativeCli.Arguments(cmd, id, ColabAccelerator.T4, sampleLocal, sampleRemote, 120);
        Check(cliArgs[0] is "version" or "whoami" or "usage" or "sessions" or "new" or "exec" or "stop"
            or "upload" or "download" or "rm" or "logout", $"Unexpected command {cliArgs[0]}");
        Check(!cliArgs.Contains("pay") && !cliArgs.Contains("--all") && !cliArgs.Contains("drivemount"), "Forbidden CLI arg.");
    }
    Check(ColabNativeCli.ExtractIdentityEmail("Auth provider: oauth2\nEmail: user@example.invalid") == "user@example.invalid", "ExtractIdentityEmail valid.");
    Check(ColabNativeCli.ExtractIdentityEmail("Enter the authorization code: Auth provider: oauth2\nEmail: user@example.invalid") == "user@example.invalid", "ExtractIdentityEmail handles piped prompt prefix.");
    Check(ColabNativeCli.ExtractIdentityEmail("Auth provider: adc\nEmail: user@example.invalid") is null, "ExtractIdentityEmail rejects ADC.");
    Check(ColabNativeCli.ExtractIdentityEmail("Auth provider: oauth2\nEmail: a@x.io\nEmail: b@x.io") is null, "ExtractIdentityEmail rejects duplicates.");
    Check(ColabNativeCli.ExtractIdentityEmail("Auth provider: oauth2\nEmail: invalid") is null, "ExtractIdentityEmail rejects invalid email.");
    using var nativeCli = new ColabNativeCli(Path.Combine(temp, "venv"), temp, "user@example.invalid", account, clock);
    var inv = nativeCli.BuildInvocation(ColabNativeCli.Command.Usage);
    Check(!inv.FileName.Contains("wsl", StringComparison.OrdinalIgnoreCase), "Must run natively without WSL.");
    Check(inv.ArgumentList.Contains("--auth") && inv.ArgumentList.Contains("oauth2"), "Must pin oauth2.");
    // Optional integration check with the installed CLI. No network, credentials or runtime needed.
    if (Environment.GetEnvironmentVariable("AR_COLAB_TEST_VENV") is { Length: > 0 } venv)
    {
        using var client = new ColabNativeCli(venv, temp, "user@example.invalid", account, clock);
        using var process = new ColabCliWorker();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        async Task<ColabCliWorker.Reply> Run(ColabNativeCli.Command command, params string[] extra)
        {
            var info = client.BuildInvocation(command);
            info.Environment["HOME"] = info.Environment["USERPROFILE"] = temp;
            foreach (var arg in extra) info.ArgumentList.Add(arg);
            return await process.InvokeAsync(info, limit.Token);
        }
        var version = await Run(ColabNativeCli.Command.Version);
        Check(version.Code == 0 && version.Output.Trim() == "Version: " + ColabNativeCli.Pin, "CLI pin check.");
        var help = await Run(ColabNativeCli.Command.Identity, "--help");
        Check(help.Code == 0 && help.Output.Contains("whoami"), "Repeated CLI command.");
        Check((await Run(ColabNativeCli.Command.Identity, "--invalid-option")).Code != 0, "A CLI failure must be reported.");
        Check(await Run(ColabNativeCli.Command.Version) == version, "An error must not bleed into the next command.");
        Console.WriteLine("PASS real Colab CLI process reuse and error isolation.");
    }
    Check(ColabNativeCli.ParseSessions("[colab] No active sessions found on server.").Length == 0, "Empty sessions v1.");
    Check(ColabNativeCli.ParseSessions("[colab] No active sessions.").Length == 0, "Empty sessions v2 (0.8.1).");
    string advisory = "[colab] Pruned 1 stale local session(s).\n" +
                      "[colab] A new version of Colab CLI is available: 0.9.0 (current: 0.8.1)\n" +
                      "[colab] You can run 'colab update --install' to upgrade in place.\n" +
                      "[colab] Run 'pip install --upgrade google-colab-cli' to update.\n" +
                      "[colab] Notice: Minor fix available.\n" +
                      "[colab] To silence this check, set \"enable_update_check\": false in ~/.config/colab-cli/settings.json\n";
    Check(ColabNativeCli.ParseSessions(advisory + "[colab] No active sessions found on server.").Length == 0, "Empty sessions with advisory banners.");
    Check(ColabNativeCli.ParseSessions(advisory + "[personal] ep-1 | Hardware: L4 | Shape: Standard | Variant: GPU").Length == 1, "Session parse with advisory banners.");
    Check(ColabNativeCli.ParseUsage(advisory + "Current balance: 600 compute units\nUsage rate: 0/hr\nActive assignments: 0", clock.GetUtcNow()).Balance == 600m, "Usage parse with advisory banners.");
    Check(ColabNativeCli.IsAllocationReady(advisory + "[colab] Creating session 'ar-1'...\n[colab] Session READY.\n" + advisory), "Allocation READY with advisory banners.");
    Throws(() => ColabNativeCli.ParseUsage("Current balance: 600 compute units\nUnexpected line\nUsage rate: 0/hr\nActive assignments: 0", clock.GetUtcNow()), "malformed usage line");
    Throws(() => ColabNativeCli.ParseSessions("[colab] Unknown extra warning"), "malformed sessions line");
    Check(ColabNativeCli.ParseSessions("[personal] ep-1 | Hardware: L4 | Shape: Standard | Variant: GPU").Length == 1, "Session parse.");
    Check(ColabNativeCli.ParseUsage("Current balance: 600 compute units\nUsage rate: 0/hr\nActive assignments: 0", clock.GetUtcNow()).Balance == 600m, "Usage parse.");
    Check(ColabNativeCli.MatchesIdentity("Auth provider: oauth2\nEmail: user@example.invalid", "user@example.invalid"), "Identity match.");
    Check(!ColabNativeCli.MatchesIdentity("Auth provider: adc\nEmail: user@example.invalid", "user@example.invalid"), "Reject ADC.");
    Check(ColabNativeCli.ValidRemotePath(id, $"/content/{ColabNativeCli.Name(id)}-job-{id:N}-inputs.zip"), "Flat remote path allowed.");
    Check(ColabNativeCli.ValidRemotePath(id, $"/content/{ColabNativeCli.Name(id)}-job-{id:N}-config.json"), "Flat config path allowed.");
    Check(ColabNativeCli.ValidRemotePath(id, $"/content/{ColabNativeCli.Name(id)}-job-{id:N}-outputs.zip"), "Flat outputs path allowed.");
    Check(ColabNativeCli.ValidRemotePath(id, $"/content/{ColabNativeCli.Name(id)}-chat-{id:N}-in.json"), "Flat chat input path allowed.");
    Check(ColabNativeCli.ValidRemotePath(id, $"/content/{ColabNativeCli.Name(id)}-chat-{id:N}-out.json"), "Flat chat output path allowed.");
    Check(ColabNativeCli.ValidRemotePath(id, $"/content/{ColabNativeCli.Name(id)}-rvc-{id:N}-audio.wav"), "Flat rvc path allowed.");
    Check(ColabNativeCli.ValidRemotePath(id, $"/content/{ColabNativeCli.Name(id)}-tts-{id:N}-out.wav"), "Flat tts path allowed.");
    Check(ColabNativeCli.SanitizeFailureDetail("\u001b[0;31mSyntaxError\u001b[0m: bad") == "SyntaxError: bad", "SanitizeFailureDetail strips ANSI.");
    Check(!ColabNativeCli.ValidRemotePath(id, "/content/drive/MyDrive/secret"), "Reject Drive mount.");
    Check(!ColabNativeCli.ValidRemotePath(id, $"/content/{ColabNativeCli.Name(id)}/../other"), "Reject traversal.");

    // 2. Non-voice/ML workload LocalOnly guardrail + Stage 7 voice eligibility.
    Check(ColabPolicy.IsEligibleMlWorkload(ColabWorkload.VoiceTraining) &&
          ColabPolicy.IsEligibleMlWorkload(ColabWorkload.VoiceCloning) &&
          ColabPolicy.IsEligibleMlWorkload(ColabWorkload.ReferenceSpeech),
        "Stage 7 voice workloads must be eligible.");
    var policy = ColabRecipeCatalog.Default.ToPolicy([
        ColabWorkload.PolicyTraining, ColabWorkload.PolicyExperiment,
        ColabWorkload.VisionTraining, ColabWorkload.VisionExperiment
    ]);
    var sampleInput = new ColabArtifact(Guid.NewGuid(), ColabArtifactKind.ReviewedDataset, 32, new string('a', 64));
    foreach (var restricted in new[]
    {
        ColabWorkload.GameplayInference, ColabWorkload.XboxAudio, ColabWorkload.Unknown
    })
    {
        var job = new ColabJob(1, Guid.NewGuid(), id, restricted, "renamed-ml-preset", [sampleInput],
            new(2, TimeSpan.FromMinutes(5)), [ColabArtifactKind.ModelBundle, ColabArtifactKind.Metrics], ColabFallback.OfferLocal);
        var res = ColabPolicy.Reject(job, policy.Validate(job, true));
        Check(res.Failure == ColabFailure.LocalOnly && res.LocalOffer == ColabLocalTarget.None, $"Guardrail failed for {restricted}");
    }

    // 3. Staging secret/traversal/exe rejection + Quarantine hash/exe/traversal/OOM no-retry.
    string src = Path.Combine(temp, "src");
    Directory.CreateDirectory(src);
    string dsFile = Path.Combine(src, "dataset-manifest.json");
    string pyFile = Path.Combine(src, "Train-AutopilotPolicy.py");
    string envFile = Path.Combine(src, ".env");
    string keyFile = Path.Combine(src, "key.pem");
    File.WriteAllText(dsFile, """{"schemaVersion":1}""");
    File.WriteAllText(pyFile, "print('synthetic')\n");
    File.WriteAllText(envFile, "SECRET=1");
    File.WriteAllText(keyFile, "KEY");
    var recipe = ColabRecipeCatalog.Default.Find("policy-imitation-v1")!;
    Throws(() => ColabStaging.Stage(recipe, new Dictionary<string, string> { [".env"] = envFile }, temp, "u@x.invalid"), "secret .env");
    Throws(() => ColabStaging.Stage(recipe, new Dictionary<string, string> { ["key.pem"] = keyFile }, temp, "u@x.invalid"), "secret .pem");
    Throws(() => ColabStaging.Stage(recipe, new Dictionary<string, string> { ["../x.json"] = dsFile }, temp, "u@x.invalid"), "traversal");

    // Restricted Windows hosts can use an existing junction without creating or removing links.
    if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("AR_COLAB_TEST_JUNCTION_FILE") is { Length: > 0 } linked)
    {
        var parent = new FileInfo(linked).Directory!;
        var junction = parent;
        while (junction is not null && !junction.Attributes.HasFlag(FileAttributes.ReparsePoint)) junction = junction.Parent;
        Check(junction?.Parent != null && junction != parent, "Fixture must be beneath a Windows junction.");
        var files = new Dictionary<string, string> { ["fixture.json"] = linked };
        Throws(() => ColabStaging.Stage(recipe, files, temp, "u@x.invalid"), "junction without trusted root");
        var staged = ColabStaging.Stage(recipe, files, temp, "u@x.invalid", [parent.FullName]);
        Check(staged.Preview.FileCount == 1, "Trusted root beneath Windows junction should stage cleanly.");
        ColabStaging.TryDeleteDirectory(staged.StagingDirectory);
        Throws(() => ColabStaging.Stage(recipe, files, temp, "u@x.invalid", [junction!.Parent!.FullName]), "junction inside trusted root");
    }
    else if (OperatingSystem.IsWindows())
    {
        string junctionTarget = Path.Combine(temp, "junction-target");
        string junctionLink = Path.Combine(temp, "junction-link");
        string innerTarget = Path.Combine(temp, "inner-target");
        string trustedRoot = Path.Combine(junctionLink, "training");
        string innerLink = Path.Combine(junctionTarget, "training", "nested-link");
        Directory.CreateDirectory(Path.Combine(junctionTarget, "training"));
        Directory.CreateDirectory(innerTarget);
        File.WriteAllText(Path.Combine(junctionTarget, "training", "ok.py"), "print('ok')\n");
        File.WriteAllText(Path.Combine(innerTarget, "bad.py"), "print('bad')\n");
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionLink}\" \"{junctionTarget}\"") { CreateNoWindow = true, UseShellExecute = false }))
            p!.WaitForExit();
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{innerLink}\" \"{innerTarget}\"") { CreateNoWindow = true, UseShellExecute = false }))
            p!.WaitForExit();
        string viaJunction = Path.Combine(trustedRoot, "ok.py");
        Throws(() => ColabStaging.Stage(recipe, new Dictionary<string, string> { ["ok.py"] = viaJunction }, Path.Combine(temp, "j-stage-1"), "u@x.invalid"), "junction ancestor rejected without trusted root");
        var jBundle = ColabStaging.Stage(recipe, new Dictionary<string, string> { ["ok.py"] = viaJunction }, Path.Combine(temp, "j-stage-2"), "u@x.invalid", [trustedRoot]);
        Check(jBundle.Preview.FileCount == 1, "Trusted root beneath Windows junction should stage cleanly.");
        ColabStaging.TryDeleteDirectory(jBundle.StagingDirectory);
        string insideLink = Path.Combine(trustedRoot, "nested-link", "bad.py");
        Throws(() => ColabStaging.Stage(recipe, new Dictionary<string, string> { ["bad.py"] = insideLink }, Path.Combine(temp, "j-stage-3"), "u@x.invalid", [trustedRoot]), "junction inside trusted root must still be rejected");
        Directory.Delete(innerLink, recursive: false);
        Directory.Delete(junctionLink, recursive: false);
    }

    var consent = new ColabConsentRegistry();
    var transfer = new FakeTransferRuntime { RecipeId = recipe.RecipeId };
    var worker = new ColabWorker(transfer, ColabRecipeCatalog.Default, consent, clock);
    var bundle = ColabStaging.Stage(recipe, new Dictionary<string, string>
    {
        ["dataset/dataset-manifest.json"] = dsFile,
        ["Train-AutopilotPolicy.py"] = pyFile
    }, Path.Combine(temp, "stage"), "u@x.invalid");
    var policyJob = new ColabJob(1, Guid.NewGuid(), id, ColabWorkload.PolicyTraining, recipe.RecipeId,
        [bundle.Artifact], new(2, TimeSpan.FromMinutes(10)),
        [ColabArtifactKind.ModelBundle, ColabArtifactKind.Metrics], ColabFallback.OfferLocal);
    worker.Register(new(policyJob, bundle, ImmutableDictionary<string, string>.Empty.Add("epochs", "2"),
        Path.Combine(temp, "out"), Path.Combine(temp, "q")));
    Check(!worker.Approved(policyJob, new(ColabAccelerator.T4, 8192)), "Must require upload consent.");
    consent.Grant(id, policyJob.JobId, bundle.Preview.ManifestSha256, recipe.RecipeId);
    Check(worker.Approved(policyJob, new(ColabAccelerator.T4, 8192)), "Consented job approved.");
    var outputs = await worker.RunAsync(policyJob, ColabNativeCli.Name(id), (_, _) => { }, default);
    string expectedPrefix = $"/content/{ColabNativeCli.Name(id)}-job-{policyJob.JobId:N}";
    Check(outputs.Length == 2 && transfer.RemovedPaths.Count == 3 &&
          transfer.RemovedPaths.Contains(expectedPrefix + "-inputs.zip") &&
          transfer.RemovedPaths.Contains(expectedPrefix + "-config.json") &&
          transfer.RemovedPaths.Contains(expectedPrefix + "-outputs.zip") &&
          !Directory.Exists(bundle.StagingDirectory), "Round trip & 3 flat-file cleanups.");

    // Chunked upload splits archives larger than the configured chunk size and removes every remote part on cleanup.
    var chunkTransfer = new FakeTransferRuntime { RecipeId = recipe.RecipeId };
    var chunkWorker = new ColabWorker(chunkTransfer, ColabRecipeCatalog.Default, consent, clock, uploadChunkBytes: 16);
    var chunkBundle = ColabStaging.Stage(recipe, new Dictionary<string, string>
    {
        ["dataset/dataset-manifest.json"] = dsFile,
        ["Train-AutopilotPolicy.py"] = pyFile
    }, Path.Combine(temp, "chunk-stage"), "u@x.invalid");
    var chunkJob = policyJob with { JobId = Guid.NewGuid(), Inputs = [chunkBundle.Artifact] };
    consent.Grant(id, chunkJob.JobId, chunkBundle.Preview.ManifestSha256, recipe.RecipeId);
    chunkWorker.Register(new(chunkJob, chunkBundle, ImmutableDictionary<string, string>.Empty.Add("epochs", "2"),
        Path.Combine(temp, "out"), Path.Combine(temp, "q")));
    await chunkWorker.RunAsync(chunkJob, ColabNativeCli.Name(id), (_, _) => { }, default);
    using (var chunkCfg = JsonDocument.Parse(chunkTransfer.Configuration!))
    {
        var chunkList = chunkCfg.RootElement.GetProperty("inputChunks").EnumerateArray().Select(e => e.GetString()!).ToArray();
        string chunkSha = chunkCfg.RootElement.GetProperty("inputSha256").GetString()!;
        Check(chunkList.Length > 1 && chunkList[0].EndsWith(".part000", StringComparison.Ordinal) &&
              chunkSha == chunkBundle.Artifact.Sha256 &&
              chunkList.All(chunkTransfer.RemovedPaths.Contains),
            "Chunked upload must record chunks/hash and clean up every remote chunk.");
        Check(chunkTransfer.LastConfigBytes is { Length: >= 3 } cb && !(cb[0] == 0xEF && cb[1] == 0xBB && cb[2] == 0xBF),
            "Config JSON must not start with UTF-8 BOM.");
        Check(chunkTransfer.LastScriptBytes is { Length: >= 3 } sb && !(sb[0] == 0xEF && sb[1] == 0xBB && sb[2] == 0xBF),
            "Bootstrap runner script must not start with UTF-8 BOM.");
    }

    // When bootstrap confirms chunk cleanup, redundant per-chunk remote rm calls are skipped.
    var cleanedChunkTransfer = new FakeTransferRuntime { RecipeId = recipe.RecipeId, EmitChunksCleaned = true };
    var cleanedChunkWorker = new ColabWorker(cleanedChunkTransfer, ColabRecipeCatalog.Default, consent, clock, uploadChunkBytes: 16);
    var cleanedChunkBundle = ColabStaging.Stage(recipe, new Dictionary<string, string>
    {
        ["dataset/dataset-manifest.json"] = dsFile,
        ["Train-AutopilotPolicy.py"] = pyFile
    }, Path.Combine(temp, "chunk-cleaned-stage"), "u@x.invalid");
    var cleanedChunkJob = policyJob with { JobId = Guid.NewGuid(), Inputs = [cleanedChunkBundle.Artifact] };
    consent.Grant(id, cleanedChunkJob.JobId, cleanedChunkBundle.Preview.ManifestSha256, recipe.RecipeId);
    cleanedChunkWorker.Register(new(cleanedChunkJob, cleanedChunkBundle, ImmutableDictionary<string, string>.Empty.Add("epochs", "2"),
        Path.Combine(temp, "out"), Path.Combine(temp, "q")));
    await cleanedChunkWorker.RunAsync(cleanedChunkJob, ColabNativeCli.Name(id), (_, _) => { }, default);
    string cleanedPrefix = $"/content/{ColabNativeCli.Name(id)}-job-{cleanedChunkJob.JobId:N}";
    Check(cleanedChunkTransfer.RemovedPaths.Count == 3 &&
          cleanedChunkTransfer.RemovedPaths.Contains(cleanedPrefix + "-inputs.zip") &&
          cleanedChunkTransfer.RemovedPaths.Contains(cleanedPrefix + "-config.json") &&
          cleanedChunkTransfer.RemovedPaths.Contains(cleanedPrefix + "-outputs.zip") &&
          !cleanedChunkTransfer.RemovedPaths.Any(p => p.Contains(".part", StringComparison.Ordinal)),
        "Confirmed remote chunk cleanup must skip per-chunk rm calls.");

    // The ball detector comparisons differ only in fixed trainer settings from the reviewed catalog.
    string ballScript = Path.Combine(src, "Train-BallDetector.py");
    File.WriteAllText(ballScript, "print('synthetic')\n");
    var settings = new List<string>();
    foreach (string ballId in new[] { "ball-detector-train-v1", "ball-detector-more-balls-v1", "ball-detector-three-pictures-v1", "ball-detector-plain-balls-v1", "ball-detector-resnet18-v1", "ball-detector-resnet18-3f-v1" })
    {
        var ball = ColabRecipeCatalog.Default.Find(ballId) ?? throw new InvalidOperationException($"Missing recipe {ballId}.");
        var ballTransfer = new FakeTransferRuntime { RecipeId = ballId };
        var ballWorker = new ColabWorker(ballTransfer, ColabRecipeCatalog.Default, consent, clock);
        var ballBundle = ColabStaging.Stage(ball, new Dictionary<string, string> { ["dataset/labels.json"] = dsFile, ["Train-BallDetector.py"] = ballScript },
            Path.Combine(temp, "stage"), "u@x.invalid");
        var ballJob = policyJob with { JobId = Guid.NewGuid(), Workload = ColabWorkload.VisionTraining, RecipeId = ballId, Inputs = [ballBundle.Artifact] };
        consent.Grant(id, ballJob.JobId, ballBundle.Preview.ManifestSha256, ballId);
        ballWorker.Register(new(ballJob, ballBundle, ImmutableDictionary<string, string>.Empty.Add("epochs", "60"), Path.Combine(temp, "out"), Path.Combine(temp, "q")));
        await ballWorker.RunAsync(ballJob, ColabNativeCli.Name(id), (_, _) => { }, default);
        using var sent = JsonDocument.Parse(ballTransfer.Configuration!);
        settings.Add(string.Join(' ', sent.RootElement.GetProperty("options").EnumerateArray().Select(o => o.GetString())));
    }
    Check(settings.SequenceEqual(["--repeat 4", "--repeat 4 --extra-balls 3", "--repeat 4 --frames 3", "--repeat 4 --no-local", "--repeat 4 --backbone resnet18 --width 96 --extra-balls 3 --rate 0.001", "--repeat 4 --backbone resnet18 --width 96 --frames 3 --extra-balls 3 --rate 0.001"]),
        "Unexpected ball detector settings: " + string.Join(" | ", settings));

    // Tampered hash & OOM no-retry.
    foreach (var (mode, expected) in new[] { ("tamper", ColabFailure.TransferFailed), ("exe", ColabFailure.TransferFailed), ("oom", ColabFailure.AcceleratorUnavailable) })
    {
        var t = new FakeTransferRuntime { RecipeId = recipe.RecipeId, Tamper = mode == "tamper", Exe = mode == "exe", Oom = mode == "oom" };
        var w = new ColabWorker(t, ColabRecipeCatalog.Default, consent, clock);
        var b = ColabStaging.Stage(recipe, new Dictionary<string, string> { ["dataset/dataset-manifest.json"] = dsFile, ["Train-AutopilotPolicy.py"] = pyFile },
            Path.Combine(temp, "stage"), "u@x.invalid");
        var j = policyJob with { JobId = Guid.NewGuid(), Inputs = [b.Artifact] };
        consent.Grant(id, j.JobId, b.Preview.ManifestSha256, recipe.RecipeId);
        w.Register(new(j, b, ImmutableDictionary<string, string>.Empty, Path.Combine(temp, "out"), Path.Combine(temp, "q")));
        try
        {
            await w.RunAsync(j, ColabNativeCli.Name(id), (_, _) => { }, default);
            throw new InvalidOperationException($"Expected {expected} for {mode}");
        }
        catch (ColabException ex)
        {
            Check(ex.Reason == expected, $"{mode}: expected {expected}, got {ex.Reason}");
            if (mode == "oom") Check(t.ExecCount == 1, "OOM must not retry.");
        }
    }

    // 4. End-to-end GoogleColabPlugin: fresh local-only default, connect without GPU, voice strip, overlapping-split audit block, rollback.
    string mp = Path.Combine(temp, "mp");
    string apDir = Path.Combine(mp, "plugins", "nba2k27-autopilot", "training");
    Directory.CreateDirectory(apDir);
    File.WriteAllText(Path.Combine(apDir, "Audit-AutopilotDataset.py"),
        "import argparse, json, pathlib, sys\n" +
        "p = argparse.ArgumentParser(); p.add_argument('--dataset-manifest'); p.add_argument('--out')\n" +
        "a = p.parse_args(); data = json.loads(pathlib.Path(a.dataset_manifest).read_text())\n" +
        "if data.get('overlap'): print('overlapping game ids', file=sys.stderr); sys.exit(2)\n" +
        "pathlib.Path(a.out).write_text(json.dumps({'passed': True}))\n");
    File.WriteAllText(Path.Combine(apDir, "Train-AutopilotPolicy.py"), "print('ok')\n");
    string cleanDs = Path.Combine(mp, "clean-manifest.json");
    string overlapDs = Path.Combine(mp, "overlap-manifest.json");
    File.WriteAllText(cleanDs, """{"schemaVersion":1,"overlap":false}""");
    File.WriteAllText(overlapDs, """{"schemaVersion":1,"overlap":true}""");

    FakeRuntime? fakeRt = null;
    var ctx = new GamePluginContext(temp, Path.Combine(temp, "data")) { DataDirectory = Path.Combine(temp, "data") };
    using (var plugin = new GoogleColabPlugin(ctx, clock, ColabRecipeCatalog.Default, (_, acc) =>
    {
        fakeRt = new FakeRuntime(clock, acc);
        return (fakeRt, fakeRt);
    }))
    {
        Check(plugin.Settings.LocalOnly, "Fresh install must default to local-only.");
        var cfg = JsonSerializer.SerializeToElement(new
        {
            localOnly = false,
            subscriberEmailLabel = "subscriber@example.invalid",
            marketplaceRoot = mp,
            includedAllowanceConfirmed = true,
            includedUnitsAllowance = 20,
            sessionUnitCeiling = 4,
            reserveUnits = 5,
            maxDurationMinutes = 15,
            accelerator = "T4",
            enabledWorkloads = new[] { "PolicyTraining", "XboxAudio" }
        });
        await plugin.InvokeAsync("saveConfig", cfg, default);
        Check(!plugin.Settings.EnabledWorkloads!.Contains("XboxAudio"), "XboxAudio must be stripped.");
        await plugin.InvokeAsync("connect", default, default);
        Check(fakeRt is not null && fakeRt.Allocations == 0 && fakeRt.RefreshCalls >= 1, "Connect must not allocate GPU.");

        // Clean dataset preview passes.
        var prevJson = JsonSerializer.Serialize(await plugin.InvokeAsync("previewUpload", JsonSerializer.SerializeToElement(new
        {
            recipeId = "policy-imitation-v1",
            datasetPath = cleanDs,
            epochs = 2,
            maxDurationMinutes = 10,
            maxComputeUnits = 1.5
        }), default));
        Check(prevJson.Contains("\"auditPassed\":true") && prevJson.Contains("\"candidateOnly\":true"), "Clean preview failed.");

        // Overlapping split blocked.
        bool blockedOverlap = false;
        try
        {
            await plugin.InvokeAsync("previewUpload", JsonSerializer.SerializeToElement(new
            {
                recipeId = "policy-imitation-v1",
                datasetPath = overlapDs,
                epochs = 2,
                maxDurationMinutes = 10,
                maxComputeUnits = 1.5
            }), default);
        }
        catch (InvalidDataException) { blockedOverlap = true; }
        Check(blockedOverlap, "Overlapping split must be rejected.");

        // Raw scriptPath blocked.
        bool blockedRaw = false;
        try
        {
            await plugin.InvokeAsync("previewUpload", JsonSerializer.SerializeToElement(new
            {
                recipeId = "policy-imitation-v1",
                datasetPath = cleanDs,
                scriptPath = "evil.py"
            }), default);
        }
        catch (InvalidDataException) { blockedRaw = true; }
        Check(blockedRaw, "Raw scriptPath must be rejected.");

        // Explicit start + rollback stops only owned session and preserves personal session.
        await plugin.InvokeAsync("start", default, default);
        Check(fakeRt!.Allocations == 1, "Explicit start allocates once.");
        await plugin.InvokeAsync("localOnly", JsonSerializer.SerializeToElement(new { enabled = true }), default);
        Check(fakeRt.Stops == 1 && fakeRt.Sessions.Count == 1 && fakeRt.Sessions[0].Name == "personal", "Rollback preserves personal session.");

        // CollectStageMap stages split files referenced by dataset-manifest.json and Vision .bgra folders.
        string splitDsDir = Path.Combine(mp, "split-ds");
        Directory.CreateDirectory(splitDsDir);
        string splitManifest = Path.Combine(splitDsDir, "dataset-manifest.json");
        File.WriteAllText(Path.Combine(splitDsDir, "train.jsonl"), "{}\n");
        File.WriteAllText(Path.Combine(splitDsDir, "validation.jsonl"), "{}\n");
        File.WriteAllText(Path.Combine(splitDsDir, "test.jsonl"), "{}\n");
        File.WriteAllText(splitManifest, """
            {"schemaVersion":1,"splits":{"train":{"file":"train.jsonl"},"validation":{"file":"validation.jsonl"},"test":{"file":"test.jsonl"}}}
            """);
        var stagedPolicyMap = plugin.CollectStageMap(ColabRecipeCatalog.Default.Find("policy-imitation-v1")!, splitManifest);
        Check(stagedPolicyMap.ContainsKey("dataset/dataset-manifest.json") &&
              stagedPolicyMap.ContainsKey("dataset/train.jsonl") &&
              stagedPolicyMap.ContainsKey("dataset/validation.jsonl") &&
              stagedPolicyMap.ContainsKey("dataset/test.jsonl"), "CollectStageMap must stage referenced split JSONL files.");

        // Vision .bgra staging + local Audit-VisionDataset.py check.
        string visDir = Path.Combine(mp, "plugins", "nba2k27-auto-green", "training");
        Directory.CreateDirectory(visDir);
        File.WriteAllText(Path.Combine(visDir, "Audit-VisionDataset.py"),
            "import argparse, json, pathlib\n" +
            "p = argparse.ArgumentParser(); p.add_argument('--sessions', nargs='+'); p.add_argument('--out')\n" +
            "a = p.parse_args(); pathlib.Path(a.out).mkdir(parents=True, exist_ok=True)\n" +
            "(pathlib.Path(a.out) / 'audit.json').write_text(json.dumps({'passed': True}))\n");
        File.WriteAllText(Path.Combine(visDir, "Train-VisionModel.py"), "print('ok')\n");
        string visDs = Path.Combine(mp, "vision-ds");
        string visTrain = Path.Combine(visDs, "s1");
        string visVal = Path.Combine(visDs, "s2");
        Directory.CreateDirectory(visTrain);
        Directory.CreateDirectory(visVal);
        File.WriteAllText(Path.Combine(visTrain, "session.json"), """{"schemaVersion":1}""");
        File.WriteAllText(Path.Combine(visTrain, "labels.json"), """{"schemaVersion":1,"split":"train"}""");
        File.WriteAllBytes(Path.Combine(visTrain, "frames.bgra"), [1, 2, 3, 4]);
        File.WriteAllText(Path.Combine(visVal, "session.json"), """{"schemaVersion":1}""");
        File.WriteAllText(Path.Combine(visVal, "labels.json"), """{"schemaVersion":1,"split":"validation"}""");
        File.WriteAllBytes(Path.Combine(visVal, "frames.bgra"), [5, 6, 7, 8]);
        var stagedVisMap = plugin.CollectStageMap(ColabRecipeCatalog.Default.Find("vision-train-v1")!, visDs);
        Check(stagedVisMap.ContainsKey("dataset/s1/frames.bgra") && stagedVisMap.ContainsKey("dataset/s2/frames.bgra"),
            "CollectStageMap must include nested Vision .bgra files.");
        var visPrevJson = JsonSerializer.Serialize(await plugin.InvokeAsync("previewUpload", JsonSerializer.SerializeToElement(new
        {
            recipeId = "vision-train-v1",
            datasetPath = visDs,
            epochs = 2,
            maxDurationMinutes = 10,
            maxComputeUnits = 1.5
        }), default));
        Check(visPrevJson.Contains("\"auditPassed\":true") && visPrevJson.Contains("frames.bgra") == false,
            "Vision local audit preview passed without leaking file names.");

        // The ball detector uses the same session layout from its own add-on, inside a game folder.
        string ballDir = Path.Combine(mp, "plugins", "nba2k27", "nba2k27-dribble-moves", "training");
        Directory.CreateDirectory(ballDir);
        File.Copy(Path.Combine(visDir, "Audit-VisionDataset.py"), Path.Combine(ballDir, "Audit-BallDataset.py"));
        File.WriteAllText(Path.Combine(ballDir, "Train-BallDetector.py"), "print('ok')\n");
        File.WriteAllText(Path.Combine(ballDir, "ball_data.py"), "");
        string ballDs = Path.Combine(mp, "ball-ds");
        foreach (string split in new[] { "train", "validation" })
        {
            string folder = Path.Combine(ballDs, split);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "session.json"), """{"schemaVersion":1}""");
            File.WriteAllText(Path.Combine(folder, "labels.json"), $$"""{"schemaVersion":1,"split":"{{split}}"}""");
            File.WriteAllBytes(Path.Combine(folder, "frames.npz"), [1, 2, 3, 4]);
        }
        var ballRecipe = ColabRecipeCatalog.Default.Find("ball-detector-train-v1")!;
        var ballMap = plugin.CollectStageMap(ballRecipe, ballDs);
        Check(ballMap.ContainsKey("Train-BallDetector.py") && ballMap.ContainsKey("ball_data.py") &&
              ballMap.ContainsKey("dataset/train/frames.npz") && ballMap.ContainsKey("dataset/validation/frames.npz"),
            "The ball detector recipe stages its scripts, shared modules and picture archives.");
        var ballPreview = JsonSerializer.Serialize(await plugin.InvokeAsync("previewUpload", JsonSerializer.SerializeToElement(new
        {
            recipeId = ballRecipe.RecipeId, datasetPath = ballDs, epochs = 2, maxDurationMinutes = 10, maxComputeUnits = 1.5
        }), default));
        Check(ballPreview.Contains("\"auditPassed\":true"), "The ball detector dataset passes its own local audit before an upload.");

        // evaluateCandidate rejects path outside candidate folder and parses evaluation report with promotionApproved=false.
        bool blockedOutside = false;
        try
        {
            await plugin.InvokeAsync("evaluateCandidate", JsonSerializer.SerializeToElement(new
            {
                candidateDirectory = mp,
                datasetPath = cleanDs,
                split = "test"
            }), default);
        }
        catch (InvalidDataException) { blockedOutside = true; }
        Check(blockedOutside, "evaluateCandidate must reject paths outside candidate output directory.");

        File.WriteAllText(Path.Combine(apDir, "Evaluate-AutopilotPolicy.py"),
            "import argparse, json, pathlib\n" +
            "p = argparse.ArgumentParser(); p.add_argument('--manifest'); p.add_argument('--dataset-manifest'); p.add_argument('--split'); p.add_argument('--out')\n" +
            "a = p.parse_args(); out = pathlib.Path(a.out); out.mkdir(parents=True, exist_ok=True)\n" +
            "(out / 'evaluation-report.json').write_text(json.dumps({'backend':'onnxruntime','split':a.split,'top1Accuracy':0.85,'baseline':{'top1Accuracy':0.5},'deltaVsBaseline':{'top1AccuracyDelta':0.35},'outOfZoneRequests':0,'illegalMaskedRequests':0,'promotionApproved':False}))\n");
        string fakeCandidate = Path.Combine(temp, "data", "candidates", "candidate-test");
        Directory.CreateDirectory(fakeCandidate);
        File.WriteAllText(Path.Combine(fakeCandidate, "manifest.json"), """{"schemaVersion":1}""");
        var evalJson = JsonSerializer.Serialize(await plugin.InvokeAsync("evaluateCandidate", JsonSerializer.SerializeToElement(new
        {
            candidateDirectory = fakeCandidate,
            datasetPath = cleanDs,
            split = "test"
        }), default));
        Check(evalJson.Contains("\"passed\":true") && evalJson.Contains("\"promotionApproved\":false") &&
              evalJson.Contains("\"top1Accuracy\":0.85") && evalJson.Contains("\"outOfZoneRequests\":0"),
            "evaluateCandidate must return parsed metrics with promotionApproved=false.");
    }

    // 5. One-button in-app Google sign-in & sign-out (zero PowerShell, auto-provision, no code leaked, zero GPU allocated).
    int ensureCalls = 0, logoutCalls = 0;
    bool flowDisposed = false;
    string secretCode = "4/0A-SECRET-AUTH-CODE-987654";
    var signInCtx = new GamePluginContext(temp, Path.Combine(temp, "signin-data")) { DataDirectory = Path.Combine(temp, "signin-data") };
    FakeRuntime? signInRt = null;
    using (var plugin = new GoogleColabPlugin(
        signInCtx,
        clock,
        ColabRecipeCatalog.Default,
        (_, acc) => { signInRt = new FakeRuntime(clock, acc); return (signInRt, signInRt); },
        ensureCli: (_, _) => { ensureCalls++; return Task.FromResult(new ColabCliCheckResult(true, "colab.exe", "Version: 0.8.1")); },
        startSignIn: (_, _) => Task.FromResult<IColabSignInFlow>(new FakeSignInFlow("googleuser@example.invalid", secretCode, () => flowDisposed = true)),
        logoutAction: (_, _) => { logoutCalls++; return Task.CompletedTask; }))
    {
        var beginJson = JsonSerializer.Serialize(await plugin.InvokeAsync("beginSignIn", default, default));
        Check(ensureCalls == 1 && beginJson.Contains("\"pending\":true"), "beginSignIn auto-provisions CLI and awaits code.");

        var doneJson = JsonSerializer.Serialize(await plugin.InvokeAsync("completeSignIn",
            JsonSerializer.SerializeToElement(new { code = secretCode }), default));
        Check(flowDisposed && !doneJson.Contains(secretCode, StringComparison.Ordinal), "Authorization code must never appear in state.");
        Check(plugin.Settings.SubscriberEmailLabel == "googleuser@example.invalid" && !plugin.Settings.LocalOnly,
            "Verified email auto-saved on completeSignIn.");
        Check(signInRt is not null && signInRt.Allocations == 0,
            "completeSignIn must never allocate a GPU.");

        // Read-only balance refresh succeeds without manual included-allowance confirmation, and start uses live balance minus reserve.
        var preConfirmRefresh = JsonSerializer.Serialize(await plugin.InvokeAsync("refresh", default, default));
        Check(preConfirmRefresh.Contains("\"balance\":25") && signInRt is { RefreshCalls: >= 1, Allocations: 0 },
            "Read-only refresh must report balance without allocating a GPU.");
        var insufficientStart = JsonSerializer.Serialize(await plugin.InvokeAsync("start", default, default));
        Check(!insufficientStart.Contains("\"failure\":\"NotApproved\"") && signInRt is { Allocations: 0 or 1 },
            "start must no longer fail with NotApproved when includedAllowanceConfirmed is false.");
        if (insufficientStart.Contains("\"state\":\"Running\""))
            await plugin.InvokeAsync("stop", default, default);

        // Save config with a high reserve to verify balance protection still blocks start.
        await plugin.InvokeAsync("saveConfig", JsonSerializer.SerializeToElement(new
        {
            localOnly = false,
            includedAllowanceConfirmed = false,
            reserveUnits = 30
        }), default);
        var reserveBlocked = JsonSerializer.Serialize(await plugin.InvokeAsync("start", default, default));
        Check(reserveBlocked.Contains("\"failure\":\"InsufficientUnits\""),
            "start must still block when live balance does not exceed reserve units.");
        await plugin.InvokeAsync("saveConfig", JsonSerializer.SerializeToElement(new
        {
            localOnly = false,
            includedAllowanceConfirmed = false,
            reserveUnits = 10
        }), default);
        await plugin.InvokeAsync("refresh", default, default);
        Check(signInRt is { RefreshCalls: >= 1 },
            "refresh reads balance without allocating a GPU.");

        var stateAfter = JsonSerializer.Serialize(await plugin.InvokeAsync("getState", default, default));
        Check(!stateAfter.Contains(secretCode, StringComparison.Ordinal) && !stateAfter.Contains("PowerShell", StringComparison.OrdinalIgnoreCase),
            "State must contain no auth code or PowerShell instruction.");

        await plugin.InvokeAsync("signOut", default, default);
        Check(logoutCalls == 1 && plugin.Settings.LocalOnly && plugin.Settings.SubscriberEmailLabel == "",
            "signOut clears account, calls logout, and restores LocalOnly.");
    }

    // 6. IAiProviderPlugin contract: status, read-only TestConnectionAsync, ListModelsAsync, StreamChatAsync safety + round trip.
    var aiCtx = new GamePluginContext(temp, Path.Combine(temp, "ai-data")) { DataDirectory = Path.Combine(temp, "ai-data") };
    FakeRuntime? aiRt = null;
    using (var plugin = new GoogleColabPlugin(
        aiCtx,
        clock,
        ColabRecipeCatalog.Default,
        (_, acc) => { aiRt = new FakeRuntime(clock, acc); return (aiRt, aiRt); },
        ensureCli: (_, _) => Task.FromResult(new ColabCliCheckResult(true, "colab.exe", "Version: 0.8.1"))))
    {
        IAiProviderPlugin provider = plugin;
        Check(provider.Id == "google-colab" && provider.Name == "Google Colab", "AI provider identity.");
        var models = await provider.ListModelsAsync();
        Check(models.Contains(provider.DefaultModel), "Allowlisted models include default model.");

        var initialStatus = await provider.GetStatusAsync();
        Check(!initialStatus.Available && initialStatus.StatusMessage.Contains("Sign in", StringComparison.OrdinalIgnoreCase),
            "Unsigned status asks user to sign in inside Development.");

        // StreamChatAsync refuses when stopped with zero GPU allocation.
        bool refusedStopped = false;
        try
        {
            await foreach (var _ in provider.StreamChatAsync(new LlmChatRequest([new LlmMessage("user", "hi")]))) { }
        }
        catch (InvalidOperationException) { refusedStopped = true; }
        Check(refusedStopped && (aiRt is null || aiRt.Allocations == 0), "StreamChatAsync must never allocate a GPU.");

        await plugin.InvokeAsync("saveConfig", JsonSerializer.SerializeToElement(new
        {
            localOnly = false,
            subscriberEmailLabel = "subscriber@example.invalid",
            includedAllowanceConfirmed = true,
            includedUnitsAllowance = 20,
            sessionUnitCeiling = 4,
            reserveUnits = 5,
            maxDurationMinutes = 15,
            accelerator = "T4",
            chatModel = "unapproved/paid-model"
        }), default);
        Check(plugin.Settings.ChatModel == GoogleColabPlugin.DefaultChatModel, "Unapproved chat model falls back to allowlist default.");

        var testRes = await provider.TestConnectionAsync();
        Check(testRes.Ok && aiRt is { Allocations: 0 }, "TestConnectionAsync checks balance read-only with zero GPU allocation.");

        await plugin.InvokeAsync("start", default, default);
        var chunks = new List<LlmStreamChunk>();
        await foreach (var chunk in provider.StreamChatAsync(new LlmChatRequest([new LlmMessage("user", "hello colab")])))
            chunks.Add(chunk);
        Check(chunks.Any(c => c.Kind == "text" && c.Text == "synthetic colab reply") &&
              chunks.Any(c => c.Kind == "done") &&
              aiRt!.RemovedChatPaths.Count == 2,
            "StreamChatAsync round-trips reply and cleans up both flat remote chat files.");

        // 5. IAiProviderVoiceOffload (Stage 7: RVC training + TTS via active AI provider).
        IAiProviderVoiceOffload voice = plugin;
        Check(voice.SupportsVoiceTraining && voice.SupportsSpeechSynthesis, "Supports voice training & speech synthesis.");
        var speechModels = voice.ListSpeechModels();
        Check(speechModels.Count == 3 &&
              speechModels.Any(m => m.Id == "colab:chatterbox") &&
              speechModels.Any(m => m.Id == "colab:qwen3-tts-1.7b") &&
              speechModels.Any(m => m.Id == "colab:kokoro-82m"), "3 allowlisted Colab speech models.");
        Check(voice.GetVoiceOffloadStatus().Ready, "Voice offload ready while session is Running.");

        string voiceTmp = Path.Combine(temp, "voice-offload");
        Directory.CreateDirectory(voiceTmp);
        string dummyWav = Path.Combine(voiceTmp, "training.wav");
        string dummyScript = Path.Combine(voiceTmp, "studio_voice.py");
        string rvcOut = Path.Combine(voiceTmp, "rvc-out");
        File.WriteAllBytes(dummyWav, FakeRuntime.MakeMinimalWav(48000, 4800));
        File.WriteAllText(dummyScript, "# synthetic studio_voice.py\n");

        var seenStages = new List<AiVoiceTrainingProgress>();
        await voice.TrainVoiceAsync(new(dummyWav, dummyScript, rvcOut, 20), seenStages.Add);
        Check(File.Exists(Path.Combine(rvcOut, "voice-model.pth")) &&
              File.Exists(Path.Combine(rvcOut, "voice-sounds.npy")) &&
              seenStages.Any(p => p.Stage == "prepare") &&
              seenStages.Any(p => p.Stage == "train") &&
              aiRt!.RemovedRvcPaths.Count == 3,
            "TrainVoiceAsync streams progress, extracts outputs, and removes 3 flat remote files.");

        // Reject unexpected .exe inside RVC archive.
        aiRt!.RvcInjectExe = true;
        bool rejectedRvcExe = false;
        try { await voice.TrainVoiceAsync(new(dummyWav, dummyScript, Path.Combine(voiceTmp, "rvc-bad"), 20), _ => { }); }
        catch (InvalidDataException) { rejectedRvcExe = true; }
        aiRt!.RvcInjectExe = false;
        Check(rejectedRvcExe, "TrainVoiceAsync rejects unexpected .exe entry in output zip.");

        // Reject unknown TTS model.
        bool rejectedUnknownTts = false;
        try { await voice.SynthesizeSpeechWavAsync(new("unapproved:tts", "hello", null, "")); }
        catch (InvalidDataException) { rejectedUnknownTts = true; }
        Check(rejectedUnknownTts, "SynthesizeSpeechWavAsync rejects unapproved model.");

        // Synthesize with saved reference WAV.
        byte[] synthesized = await voice.SynthesizeSpeechWavAsync(new("colab:chatterbox", "Hello from Colab", dummyWav, ""));
        Check(synthesized.Length > 44 &&
              Encoding.ASCII.GetString(synthesized, 0, 4) == "RIFF" &&
              Encoding.ASCII.GetString(synthesized, 8, 4) == "WAVE" &&
              aiRt!.RemovedTtsPaths.Count == 3,
            "SynthesizeSpeechWavAsync returns validated RIFF/WAVE and removes 3 flat remote files.");

        // Stop session and verify voice offload reports not ready and refuses without allocating a GPU.
        int allocBefore = aiRt!.Allocations;
        await plugin.InvokeAsync("stop", default, default);
        Check(!voice.GetVoiceOffloadStatus().Ready, "Voice offload not ready when stopped.");
        bool refusedTrainStopped = false, refusedTtsStopped = false;
        try { await voice.TrainVoiceAsync(new(dummyWav, dummyScript, Path.Combine(voiceTmp, "rvc-stopped"), 20), _ => { }); }
        catch (InvalidOperationException) { refusedTrainStopped = true; }
        try { await voice.SynthesizeSpeechWavAsync(new("colab:kokoro-82m", "hi", null, "")); }
        catch (InvalidOperationException) { refusedTtsStopped = true; }
        Check(refusedTrainStopped && refusedTtsStopped && aiRt!.Allocations == allocBefore,
            "Voice offload must never allocate a GPU when stopped.");
    }

    // 6. IAiProviderTrainingOrchestrator (Stage 11: MCP ML orchestration).
    FakeRuntime? mcpRt = null;
    string mcpMp = Path.Combine(temp, "mcp-mp");
    string mcpApDir = Path.Combine(mcpMp, "plugins", "nba2k27-autopilot", "training");
    Directory.CreateDirectory(mcpApDir);
    File.WriteAllText(Path.Combine(mcpApDir, "Audit-AutopilotDataset.py"),
        "import argparse, json, pathlib\n" +
        "p = argparse.ArgumentParser(); p.add_argument('--dataset-manifest'); p.add_argument('--out')\n" +
        "a = p.parse_args(); pathlib.Path(a.out).write_text(json.dumps({'passed': True}))\n");
    File.WriteAllText(Path.Combine(mcpApDir, "Train-AutopilotPolicy.py"), "print('ok')\n");
    File.WriteAllText(Path.Combine(mcpApDir, "Evaluate-AutopilotPolicy.py"),
        "import argparse, json, pathlib\n" +
        "p = argparse.ArgumentParser()\n" +
        "for k in ('--manifest', '--dataset-manifest', '--split', '--out'): p.add_argument(k)\n" +
        "a = p.parse_args(); d = pathlib.Path(a.out); d.mkdir(parents=True, exist_ok=True)\n" +
        "(d / 'evaluation-report.json').write_text(json.dumps({'backend':'numpy','top1Accuracy':0.8,'baseline':{'top1Accuracy':0.5},'deltaVsBaseline':{'top1AccuracyDelta':0.3},'outOfZoneRequests':0,'illegalMaskedRequests':0}))\n");
    string mcpManifest = Path.Combine(mcpMp, "dataset-manifest.json");
    File.WriteAllText(mcpManifest, """{"schemaVersion":1}""");
    string mcpData = Path.Combine(temp, "mcp-data");
    var mcpCtx = new GamePluginContext(temp, mcpData) { DataDirectory = mcpData };
    using (var plugin = new GoogleColabPlugin(mcpCtx, clock, ColabRecipeCatalog.Default,
        (_, acc) => { mcpRt = new FakeRuntime(clock, acc); return (mcpRt, mcpRt); },
        ensureCli: (_, _) => Task.FromResult(new ColabCliCheckResult(true, "colab.exe", "Version: 0.8.1"))))
    {
        IAiProviderTrainingOrchestrator orch = plugin;
        await plugin.InvokeAsync("saveConfig", JsonSerializer.SerializeToElement(new
        {
            localOnly = false,
            subscriberEmailLabel = "private-user@example.invalid",
            marketplaceRoot = mcpMp,
            includedAllowanceConfirmed = true,
            includedUnitsAllowance = 20,
            sessionUnitCeiling = 3,
            reserveUnits = 5,
            maxDurationMinutes = 15,
            accelerator = "T4",
            enabledWorkloads = new[] { "PolicyTraining" }
        }), default);

        // Read-only status refresh allocates zero GPUs and redacts email & local paths.
        string statusJson = JsonSerializer.Serialize(await orch.GetComputeStatusAsync(refreshBalance: true));
        Check(mcpRt is { Allocations: 0, RefreshCalls: >= 1 } &&
              !statusJson.Contains("private-user@example.invalid", StringComparison.OrdinalIgnoreCase) &&
              !statusJson.Contains("venvDirectory", StringComparison.OrdinalIgnoreCase) &&
              !statusJson.Contains("marketplaceRoot", StringComparison.OrdinalIgnoreCase) &&
              !statusJson.Contains("candidateDirectory", StringComparison.OrdinalIgnoreCase),
            "GetComputeStatusAsync refreshes read-only and redacts PII/paths.");

        var recipes = orch.ListTrainingRecipes();
        Check(recipes.Count >= 4, "ListTrainingRecipes returns typed recipes.");

        // Enforce user-configured CU & duration ceilings.
        bool blockedCu = false, blockedDur = false;
        try
        {
            await orch.PreviewTrainingJobAsync(JsonSerializer.SerializeToElement(new
            {
                recipeId = "policy-imitation-v1", datasetPath = mcpManifest, maxComputeUnits = 9, maxDurationMinutes = 10
            }));
        }
        catch (InvalidDataException) { blockedCu = true; }
        try
        {
            await orch.PreviewTrainingJobAsync(JsonSerializer.SerializeToElement(new
            {
                recipeId = "policy-imitation-v1", datasetPath = mcpManifest, maxComputeUnits = 1, maxDurationMinutes = 45
            }));
        }
        catch (InvalidDataException) { blockedDur = true; }
        Check(blockedCu && blockedDur, "MCP orchestrator must enforce configured CU and duration ceilings.");

        // Start -> Preview (redacted) -> Submit (requires uploadConsent) -> Observe (redacted) -> Cancel -> Stop.
        string startedJson = JsonSerializer.Serialize(await orch.StartComputeSessionAsync());
        Check(mcpRt!.Allocations == 1 && startedJson.Contains("\"state\":\"Running\""), "StartComputeSessionAsync allocates once.");
        string previewJson = JsonSerializer.Serialize(await orch.PreviewTrainingJobAsync(JsonSerializer.SerializeToElement(new
        {
            recipeId = "policy-imitation-v1", datasetPath = mcpManifest, epochs = 2, maxDurationMinutes = 10, maxComputeUnits = 2
        })));
        Check(previewJson.Contains("\"auditPassed\":true") &&
              !previewJson.Contains("private-user@example.invalid", StringComparison.OrdinalIgnoreCase),
            "PreviewTrainingJobAsync audits locally and redacts email.");

        bool blockedNoConsent = false;
        try
        {
            await orch.SubmitTrainingJobAsync(JsonSerializer.SerializeToElement(new
            {
                recipeId = "policy-imitation-v1", datasetPath = mcpManifest, epochs = 2, maxDurationMinutes = 10, maxComputeUnits = 2, uploadConsent = false
            }));
        }
        catch (InvalidDataException) { blockedNoConsent = true; }
        Check(blockedNoConsent, "SubmitTrainingJobAsync requires uploadConsent=true.");

        using var previewDoc = JsonDocument.Parse(previewJson);
        using var submitDoc = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(await orch.SubmitTrainingJobAsync(JsonSerializer.SerializeToElement(new
        {
            manifestSha256 = previewDoc.RootElement.GetProperty("manifestSha256").GetString(),
            recipeId = "policy-imitation-v1", datasetPath = mcpManifest, epochs = 2, maxDurationMinutes = 10, maxComputeUnits = 2, uploadConsent = true
        }))));
        string sid = submitDoc.RootElement.GetProperty("sessionId").GetString()!;
        string jid = submitDoc.RootElement.GetProperty("jobId").GetString()!;
        string obsJson = JsonSerializer.Serialize(await orch.ObserveTrainingJobAsync(JsonSerializer.SerializeToElement(new { sessionId = sid, jobId = jid })));
        Check(!obsJson.Contains("publishedDirectory", StringComparison.OrdinalIgnoreCase), "ObserveTrainingJobAsync must redact raw paths.");
        await orch.CancelTrainingJobAsync(JsonSerializer.SerializeToElement(new { sessionId = sid, jobId = jid }));
        await orch.StopComputeSessionAsync();
        Check(mcpRt.Stops == 1 && mcpRt.Sessions.Count == 1 && mcpRt.Sessions[0].Name == "personal",
            "StopComputeSessionAsync confirms teardown and preserves personal session.");

        // Evaluate candidate by jobId (contained in _outputDir) with redacted reportPath & promotionApproved=false.
        Guid evalJobId = Guid.NewGuid();
        string candDir = Path.Combine(mcpData, "candidates", evalJobId.ToString("N"));
        Directory.CreateDirectory(candDir);
        File.WriteAllText(Path.Combine(candDir, "manifest.json"), """{"schemaVersion":1}""");
        string evalJson = JsonSerializer.Serialize(await orch.EvaluateTrainingCandidateAsync(JsonSerializer.SerializeToElement(new
        {
            jobId = evalJobId.ToString(), datasetPath = mcpManifest, split = "test"
        })));
        Check(evalJson.Contains("\"passed\":true") &&
              evalJson.Contains("\"promotionApproved\":false") &&
              !evalJson.Contains("reportPath", StringComparison.OrdinalIgnoreCase),
            "EvaluateTrainingCandidateAsync resolves contained candidate, sets promotionApproved=false, and redacts reportPath.");
    }

    await RecoveryVerification.RunAsync(temp);
    Console.WriteLine("SUCCESS Google Colab AI provider Core verification passed (native Windows CLI, in-app sign-in, voice offload, MCP orchestrator, zero WSL).");
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    throw;
}
finally
{
    for (int retry = 0; Directory.Exists(temp); retry++)
    {
        try { Directory.Delete(temp, recursive: true); }
        catch (IOException) when (retry < 20) { await Task.Delay(250); }
    }
}

static void Check(bool ok, string reason) { if (!ok) throw new InvalidOperationException(reason); }
static void Throws(Action action, string label)
{
    try { action(); }
    catch (ColabException) { return; }
    throw new InvalidOperationException($"Expected ColabException for {label}");
}

sealed class TestClock : TimeProvider
{
    private long _ticks = TimeSpan.FromMinutes(1).Ticks;
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(_ticks);
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => _ticks;
}

sealed class FakeTransferRuntime : IColabTransferRuntime
{
    internal string RecipeId = "policy-imitation-v1";
    internal bool Tamper, Exe, Oom, EmitChunksCleaned;
    internal int ExecCount;
    internal string? Configuration;
    internal byte[]? LastConfigBytes;
    internal byte[]? LastScriptBytes;
    internal readonly List<string> RemovedPaths = [];

    public Task UploadAsync(Guid id, string localPath, string remotePath, CancellationToken token)
    {
        if (remotePath.EndsWith("-config.json", StringComparison.Ordinal))
        {
            LastConfigBytes = File.ReadAllBytes(localPath);
            Configuration = Encoding.UTF8.GetString(LastConfigBytes);
        }
        return Task.CompletedTask;
    }
    public Task ExecuteFileAsync(Guid id, string localScriptPath, TimeSpan timeout, Action<string>? onProgressLine, CancellationToken token)
    {
        ExecCount++;
        LastScriptBytes = File.ReadAllBytes(localScriptPath);
        if (EmitChunksCleaned) onProgressLine?.Invoke("AR_CHUNKS_CLEANED");
        onProgressLine?.Invoke("PROGRESS 50");
        return Task.CompletedTask;
    }
    public Task DownloadAsync(Guid id, string remotePath, string localPath, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(localPath)!);
        using var fs = new FileStream(localPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);
        var files = new List<object>();
        if (Exe)
        {
            using var w = zip.CreateEntry("bad.exe").Open();
            w.WriteByte(0x4D);
        }
        if (!Oom)
        {
            foreach (var name in new[] { "autopilot-policy.onnx", "manifest.json", "training-run.json" })
            {
                byte[] bytes = name.EndsWith(".onnx")
                    ? Encoding.UTF8.GetBytes("FAKE_ONNX_MODEL_BYTES")
                    : Encoding.UTF8.GetBytes("{}");
                string sha = Tamper ? new string('0', 64) : Convert.ToHexStringLower(SHA256.HashData(bytes));
                using (var w = zip.CreateEntry(name).Open()) w.Write(bytes);
                files.Add(new { path = name, bytes = bytes.Length, sha256 = sha });
            }
        }
        using (var mw = zip.CreateEntry("outputs-manifest.json").Open())
            mw.Write(JsonSerializer.SerializeToUtf8Bytes(new
            {
                schemaVersion = 1,
                recipeId = RecipeId,
                status = Oom ? "failed" : "ok",
                error = Oom ? "OUT_OF_MEMORY" : (string?)null,
                files
            }));
        return Task.CompletedTask;
    }
    public Task RemoveRemoteAsync(Guid id, string remotePath, CancellationToken token)
    {
        RemovedPaths.Add(remotePath);
        return Task.CompletedTask;
    }
}

sealed class FakeRuntime(TestClock clock, Guid account) : IColabRuntime, IColabTransferRuntime
{
    internal static byte[] MakeMinimalWav(int sampleRate, int sampleCount)
    {
        int dataBytes = sampleCount * 2;
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)1); // mono
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);
        bw.Write(new byte[dataBytes]);
        return ms.ToArray();
    }

    internal int Allocations, Stops, RefreshCalls;
    internal bool RvcInjectExe;
    internal List<ColabAssignment> Sessions = [new("personal", "unrelated", "L4")];
    internal List<string> RemovedChatPaths = [];
    internal List<string> RemovedRvcPaths = [];
    internal List<string> RemovedTtsPaths = [];

    public Task<Guid> IdentityAsync(CancellationToken token) => Task.FromResult(account);
    public Task<ColabAccountUsage> UsageAsync(CancellationToken token)
    {
        RefreshCalls++;
        return Task.FromResult(new ColabAccountUsage(25m, 2m, Sessions.Count, clock.GetUtcNow()));
    }
    public Task<ColabAssignment[]> SessionsAsync(CancellationToken token) => Task.FromResult(Sessions.ToArray());
    public Task AllocateAsync(Guid id, ColabAccelerator accelerator, CancellationToken token)
    {
        Allocations++;
        Sessions.Add(new(ColabNativeCli.Name(id), id.ToString("N"), accelerator.ToString()));
        return Task.CompletedTask;
    }
    public Task<ColabDevice> ProbeAsync(Guid id, CancellationToken token) => Task.FromResult(new ColabDevice(ColabAccelerator.T4, 12000));
    public Task StopAsync(Guid id, CancellationToken token)
    {
        Stops++;
        Sessions.RemoveAll(s => s.Name == ColabNativeCli.Name(id));
        return Task.CompletedTask;
    }
    public Task UploadAsync(Guid id, string localPath, string remotePath, CancellationToken token) => Task.CompletedTask;
    public Task DownloadAsync(Guid id, string remotePath, string localPath, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(localPath)!);
        if (remotePath.Contains("-chat-", StringComparison.Ordinal))
        {
            File.WriteAllText(localPath, """{"reply":"synthetic colab reply"}""");
        }
        else if (remotePath.Contains("-rvc-", StringComparison.Ordinal))
        {
            using var fs = new FileStream(localPath, FileMode.Create, FileAccess.Write, FileShare.None);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);
            if (RvcInjectExe)
            {
                using var bw = zip.CreateEntry("bad.exe").Open();
                bw.WriteByte(0x4D);
            }
            using (var mw = zip.CreateEntry("voice-model.pth").Open())
                mw.Write(Encoding.UTF8.GetBytes("FAKE_PTH"));
            using (var sw = zip.CreateEntry("voice-sounds.npy").Open())
                sw.Write(Encoding.UTF8.GetBytes("FAKE_NPY"));
        }
        else if (remotePath.Contains("-tts-", StringComparison.Ordinal))
        {
            File.WriteAllBytes(localPath, MakeMinimalWav(24000, 2400));
        }
        return Task.CompletedTask;
    }
    public Task ExecuteFileAsync(Guid id, string localScriptPath, TimeSpan timeout, Action<string>? onProgressLine, CancellationToken token)
    {
        if (localScriptPath.Contains("colab_rvc_runner", StringComparison.Ordinal))
        {
            onProgressLine?.Invoke("""{"stage":"prepare","done":2,"total":4}""");
            onProgressLine?.Invoke("""{"stage":"train","done":5,"total":10}""");
        }
        return Task.CompletedTask;
    }
    public Task RemoveRemoteAsync(Guid id, string remotePath, CancellationToken token)
    {
        if (remotePath.Contains("-chat-", StringComparison.Ordinal)) RemovedChatPaths.Add(remotePath);
        if (remotePath.Contains("-rvc-", StringComparison.Ordinal)) RemovedRvcPaths.Add(remotePath);
        if (remotePath.Contains("-tts-", StringComparison.Ordinal)) RemovedTtsPaths.Add(remotePath);
        return Task.CompletedTask;
    }
}

sealed class FakeSignInFlow(string email, string expectedCode, Action onDispose) : IColabSignInFlow
{
    public bool WaitingForCode { get; private set; }
    public Task<ColabSignInStartResult> StartAsync(CancellationToken token)
    {
        WaitingForCode = true;
        return Task.FromResult(new ColabSignInStartResult(AlreadySignedIn: false, WaitingForCode: true));
    }
    public Task<string> SubmitCodeAsync(string code, CancellationToken token)
    {
        WaitingForCode = false;
        if (code != expectedCode) throw new ColabException(ColabFailure.SignInRequired);
        return Task.FromResult(email);
    }
    public void ReopenBrowser() { }
    public void Dispose() => onDispose();
}
