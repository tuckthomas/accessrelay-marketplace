using System.IO.Compression;
using System.Text;
using System.Text.Json;
using AccessRelayStudio.Core;

namespace AccessRelay.GoogleColab;

public sealed partial class GoogleColabPlugin
{
    private const long MaxRvcAudioBytes = 512L * 1024 * 1024;
    private const long MaxRvcOutputArchiveBytes = 512L * 1024 * 1024;
    private const long MaxTtsReferenceBytes = 20L * 1024 * 1024;
    private const int MaxTtsOutputBytes = 20 * 1024 * 1024;
    private const string RvcModelEntry = "voice-model.pth";
    private const string RvcSoundsEntry = "voice-sounds.npy";

    internal static readonly AiProviderVoiceModel[] AllowlistedSpeechModels =
    [
        new("colab:chatterbox", "Chatterbox TTS (Colab GPU)", OwnVoice: true, SavedVoices: true, NeedsWords: false,
            Description: "MIT open-weight TTS supporting stock voice or 1-30 s saved voice cloning on Colab CUDA."),
        new("colab:qwen3-tts-1.7b", "Qwen3-TTS 1.7B (Colab GPU)", OwnVoice: false, SavedVoices: true, NeedsWords: true,
            Description: "Apache-2.0 voice-cloning TTS using a saved voice clip and its transcript on Colab CUDA."),
        new("colab:kokoro-82m", "Kokoro 82M (Colab GPU)", OwnVoice: true, SavedVoices: false, NeedsWords: false,
            Description: "Apache-2.0 fast stock-voice TTS on Colab CUDA.")
    ];

    public bool SupportsVoiceTraining => true;
    public bool SupportsSpeechSynthesis => true;

    public IReadOnlyList<AiProviderVoiceModel> ListSpeechModels() => AllowlistedSpeechModels;

    public AiProviderVoiceStatus GetVoiceOffloadStatus()
    {
        ColabPluginSettings s;
        IColabController? mgr;
        lock (_gate) { s = _settings; mgr = _manager; }
        if (string.IsNullOrWhiteSpace(s.SubscriberEmailLabel))
            return new(false, "Sign in with Google in Development (or switch AI provider to Local in Settings → AI providers).");
        if (s.LocalOnly)
            return new(false, "Google Colab is in local-only mode. Enable remote use in Development (or switch AI provider to Local in Settings → AI providers).");
        var st = mgr?.GetStatus();
        if (st?.ActiveJobId is not null) return new(false, "Colab is training a model.");
        if (st?.State != ColabSessionState.Running || st.SessionId is null)
            return new(false, "Start a Google Colab GPU session in Development before running voice training or speech synthesis (or switch AI provider to Local in Settings → AI providers).");
        return new(true, $"Connected to active Google Colab GPU session ({s.Accelerator}). Live 160 ms mic conversion stays local.");
    }

    public async Task TrainVoiceAsync(AiVoiceTrainingRequest request, Action<AiVoiceTrainingProgress> progress, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);

        var (sid, transfer) = RequireActiveVoiceSession();
        if (request.Epochs is < 1 or > 200)
            throw new InvalidDataException("Training epochs must be between 1 and 200.");
        if (string.IsNullOrWhiteSpace(request.AudioPath) || !File.Exists(request.AudioPath) ||
            !string.Equals(Path.GetExtension(request.AudioPath), ".wav", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Provide an existing 48 kHz mono WAV training recording.");
        long audioBytes = new FileInfo(request.AudioPath).Length;
        if (audioBytes <= 44 || audioBytes > MaxRvcAudioBytes)
            throw new InvalidDataException("Training WAV size is outside allowed bounds.");
        if (string.IsNullOrWhiteSpace(request.ScriptPath) || !File.Exists(request.ScriptPath))
            throw new InvalidDataException("Studio's voice training script (studio_voice.py) was not found.");
        if (string.IsNullOrWhiteSpace(request.OutputDirectory))
            throw new InvalidDataException("An output directory is required.");

        string runId = Guid.NewGuid().ToString("N");
        string remotePrefix = $"/content/{ColabNativeCli.Name(sid)}-rvc-{runId}";
        string remoteAudio = remotePrefix + "-audio.wav";
        string remoteScript = remotePrefix + "-studio_voice.py";
        string remoteOutputs = remotePrefix + "-outputs.zip";
        string localDir = Path.Combine(_stagingDir, "rvc-" + runId);
        string localRunner = Path.Combine(localDir, "colab_rvc_runner.py");
        string localOutputs = Path.Combine(_quarantineDir, "rvc-" + runId + "-outputs.zip");

        try
        {
            Directory.CreateDirectory(localDir);
            Directory.CreateDirectory(Path.GetDirectoryName(localOutputs)!);
            await File.WriteAllTextAsync(localRunner,
                BuildRvcTrainRunnerScript(remoteAudio, remoteScript, remoteOutputs, request.Epochs),
                ColabNativeCli.Utf8NoBom, cancellationToken).ConfigureAwait(false);

            progress(new("prepare", 0));
            await transfer.UploadAsync(sid, request.AudioPath, remoteAudio, cancellationToken).ConfigureAwait(false);
            await transfer.UploadAsync(sid, request.ScriptPath, remoteScript, cancellationToken).ConfigureAwait(false);

            await transfer.ExecuteFileAsync(sid, localRunner, TimeSpan.FromHours(2), line =>
            {
                if (TryParseRvcProgress(line) is { } step) progress(step);
            }, cancellationToken).ConfigureAwait(false);

            await transfer.DownloadAsync(sid, remoteOutputs, localOutputs, cancellationToken).ConfigureAwait(false);
            ExtractValidatedRvcOutputs(localOutputs, request.OutputDirectory);
        }
        finally
        {
            try { await transfer.RemoveRemoteAsync(sid, remoteAudio, CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
            try { await transfer.RemoveRemoteAsync(sid, remoteScript, CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
            try { await transfer.RemoveRemoteAsync(sid, remoteOutputs, CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
            ColabStaging.TryDeleteDirectory(localDir);
            try { if (File.Exists(localOutputs)) File.Delete(localOutputs); } catch (Exception) { }
        }
    }

    public async Task<byte[]> SynthesizeSpeechWavAsync(AiSpeechSynthesisRequest request, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);

        var (sid, transfer) = RequireActiveVoiceSession();
        var model = AllowlistedSpeechModels.FirstOrDefault(m => string.Equals(m.Id, request.ModelId, StringComparison.Ordinal))
            ?? throw new InvalidDataException($"Model '{request.ModelId}' is not in the approved Colab speech model allowlist.");
        if (string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 1000)
            throw new InvalidDataException("Speech text must be between 1 and 1,000 characters.");
        bool hasRef = !string.IsNullOrWhiteSpace(request.ReferenceWavPath);
        if (hasRef)
        {
            if (!File.Exists(request.ReferenceWavPath))
                throw new InvalidDataException("The selected reference voice clip was not found.");
            long refBytes = new FileInfo(request.ReferenceWavPath).Length;
            if (refBytes <= 44 || refBytes > MaxTtsReferenceBytes)
                throw new InvalidDataException("The reference voice clip size is outside allowed bounds.");
            if (!model.SavedVoices)
                throw new InvalidDataException($"Model '{model.Name}' speaks only in its own voice.");
        }
        else if (!model.OwnVoice)
        {
            throw new InvalidDataException($"Model '{model.Name}' requires a saved reference voice clip.");
        }

        string runId = Guid.NewGuid().ToString("N");
        string remotePrefix = $"/content/{ColabNativeCli.Name(sid)}-tts-{runId}";
        string remoteReq = remotePrefix + "-req.json";
        string remoteRef = remotePrefix + "-ref.wav";
        string remoteOut = remotePrefix + "-out.wav";
        string localDir = Path.Combine(_stagingDir, "tts-" + runId);
        string localReq = Path.Combine(localDir, "req.json");
        string localRunner = Path.Combine(localDir, "colab_tts_runner.py");
        string localOut = Path.Combine(localDir, "out.wav");

        try
        {
            Directory.CreateDirectory(localDir);
            var payload = new
            {
                modelId = model.Id,
                text = request.Text,
                referencePath = hasRef ? remoteRef : null,
                referenceTranscript = request.ReferenceTranscript ?? ""
            };
            await File.WriteAllTextAsync(localReq, JsonSerializer.Serialize(payload, Json), ColabNativeCli.Utf8NoBom, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(localRunner, BuildTtsRunnerScript(remoteReq, remoteOut), ColabNativeCli.Utf8NoBom, cancellationToken).ConfigureAwait(false);

            await transfer.UploadAsync(sid, localReq, remoteReq, cancellationToken).ConfigureAwait(false);
            if (hasRef)
                await transfer.UploadAsync(sid, request.ReferenceWavPath!, remoteRef, cancellationToken).ConfigureAwait(false);

            await transfer.ExecuteFileAsync(sid, localRunner, TimeSpan.FromMinutes(10), null, cancellationToken).ConfigureAwait(false);
            await transfer.DownloadAsync(sid, remoteOut, localOut, cancellationToken).ConfigureAwait(false);

            byte[] wav = await File.ReadAllBytesAsync(localOut, cancellationToken).ConfigureAwait(false);
            if (wav.Length <= 44 || wav.Length > MaxTtsOutputBytes ||
                Encoding.ASCII.GetString(wav, 0, 4) != "RIFF" ||
                Encoding.ASCII.GetString(wav, 8, 4) != "WAVE")
                throw new InvalidDataException("Colab TTS runner returned an invalid WAV file.");
            return wav;
        }
        finally
        {
            try { await transfer.RemoveRemoteAsync(sid, remoteReq, CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
            if (hasRef)
            {
                try { await transfer.RemoveRemoteAsync(sid, remoteRef, CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
            }
            try { await transfer.RemoveRemoteAsync(sid, remoteOut, CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
            ColabStaging.TryDeleteDirectory(localDir);
        }
    }

    private (Guid SessionId, IColabTransferRuntime Transfer) RequireActiveVoiceSession()
    {
        IColabController? mgr;
        IColabTransferRuntime? transfer;
        ColabPluginSettings s;
        lock (_gate) { mgr = _manager; transfer = _activeTransfer; s = _settings; }
        var st = mgr?.GetStatus();
        if (st?.ActiveJobId is not null) throw new InvalidOperationException("Colab is training a model.");
        if (s.LocalOnly || st?.State != ColabSessionState.Running || st.SessionId is not Guid sid || transfer is null)
            throw new InvalidOperationException("Start a Google Colab GPU session in Development before running voice training or speech synthesis.");
        return (sid, transfer);
    }

    private static AiVoiceTrainingProgress? TryParseRvcProgress(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("stage", out var stageEl)) return null;
            string? stage = stageEl.GetString();
            if (stage is not ("prepare" or "train")) return null;
            int done = root.GetProperty("done").GetInt32();
            int total = root.GetProperty("total").GetInt32();
            return total > 0 && done >= 0 ? new(stage, (int)Math.Min(100, 100L * done / total)) : null;
        }
        catch (Exception) { return null; }
    }

    private static void ExtractValidatedRvcOutputs(string archivePath, string outputDirectory)
    {
        var info = new FileInfo(archivePath);
        if (!info.Exists || info.Length == 0 || info.Length > MaxRvcOutputArchiveBytes)
            throw new InvalidDataException("Downloaded RVC output archive is missing or oversized.");

        Directory.CreateDirectory(outputDirectory);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        long totalBytes = 0;

        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.Contains("..", StringComparison.Ordinal) || entry.FullName.Contains('/') || entry.FullName.Contains('\\'))
                throw new InvalidDataException($"Rejected unsafe RVC archive entry '{entry.FullName}'.");
            if (entry.FullName is not (RvcModelEntry or RvcSoundsEntry))
                throw new InvalidDataException($"Rejected unexpected RVC archive entry '{entry.FullName}'.");
            if ((entry.ExternalAttributes & (0xF000 << 16)) == (0xA000 << 16))
                throw new InvalidDataException($"Rejected symlink RVC archive entry '{entry.FullName}'.");
            if (entry.Length <= 0)
                throw new InvalidDataException($"RVC output entry '{entry.FullName}' is empty.");
            totalBytes += entry.Length;
            if (totalBytes > MaxRvcOutputArchiveBytes)
                throw new InvalidDataException("Unpacked RVC outputs exceed the maximum allowed size.");
            if (!seen.Add(entry.FullName))
                throw new InvalidDataException($"Duplicate RVC archive entry '{entry.FullName}'.");

            string dest = Path.Combine(outputDirectory, entry.FullName);
            using var src = entry.Open();
            using var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
            src.CopyTo(dst);
        }

        if (!seen.Contains(RvcModelEntry) || !seen.Contains(RvcSoundsEntry))
            throw new InvalidDataException("Colab RVC training archive is missing voice-model.pth or voice-sounds.npy.");
    }

    private static string BuildRvcTrainRunnerScript(string remoteAudio, string remoteScript, string remoteOutputs, int epochs) => $$"""
        import hashlib
        import pathlib
        import shutil
        import subprocess
        import sys
        import tempfile
        import urllib.request
        import zipfile
        import torch

        if not torch.cuda.is_available():
            raise RuntimeError("CUDA_UNAVAILABLE")

        RVC_BASE = "https://raw.githubusercontent.com/RVC-Project/Retrieval-based-Voice-Conversion-WebUI/81eed5e8f68b6bed1789f682fe78cdd324495afc/"
        WEIGHTS_BASE = "https://huggingface.co/lj1995/VoiceConversionWebUI/resolve/e6d0c1a17da07c33557852f9dfa2bd44cc75737d/"
        PINNED_FILES = [
            ("LICENSE", RVC_BASE + "LICENSE", "bec61ed1eb9a3748644ddbc50303aa6978e14eeaba46822e59a006c722b52585"),
            ("configs/config.py", RVC_BASE + "configs/config.py", "f304463184b55898aa256fadeafd50d640ed0f880dbae6f89ad54db358240043"),
            ("configs/v2/48k.json", RVC_BASE + "configs/v2/48k.json", "09462f2a021bb30d130ad977c87dae977393e542e220b3cca7084c08ca8107a7"),
            ("infer/hubert.py", RVC_BASE + "infer/hubert.py", "bbfba54d1d83eae3fb634b2909f8f6bf41e6ffe436200ec246867c5c93ebba26"),
            ("infer/rmvpe.py", RVC_BASE + "infer/rmvpe.py", "074171aec63e4b68f04d8691c62af50a1d99b9bc6dc56c4d6749fad4ba64853a"),
            ("infer/module/attentions.py", RVC_BASE + "infer/module/attentions.py", "8820e6047353d99344fc73fbb6c69d85e4f61066fc498982cc895e9577d4519f"),
            ("infer/module/commons.py", RVC_BASE + "infer/module/commons.py", "132a907eff444907861e63684c04c88ae631d03707470858f7c53f857b0cc5c8"),
            ("infer/module/models.py", RVC_BASE + "infer/module/models.py", "769615b8dbed4775c8083881663a79c0e5ec0b662dd5f0c0a1bc3ccdd9827e99"),
            ("infer/module/modules.py", RVC_BASE + "infer/module/modules.py", "b1aa77b0921468a61492fa89ed1f1212cd22fee3caa551befe44d8ab359fd2f1"),
            ("infer/module/transforms.py", RVC_BASE + "infer/module/transforms.py", "fb0d3320adf32ca0eaa4dd56e8922927f77ec3dd45c775e10c3da1704072c6a"),
            ("tools/cuda_graph.py", RVC_BASE + "tools/cuda_graph.py", "e3b4ce4fc8a33a3a921e70f78ce6965440c770d79d3ce71fb9f215db3a2db1a2"),
            ("tools/file_io.py", RVC_BASE + "tools/file_io.py", "5d62654c16fd3df3e5fdeee8b61d981a861db14b0485b82258d483a572f0be60"),
            ("train/data_utils.py", RVC_BASE + "train/data_utils.py", "161f193b74522d915dae439849b777fc50634548300b8d3e3608bbaed377bce3"),
            ("train/losses.py", RVC_BASE + "train/losses.py", "6eb912eb073b44cf624bac90cced3ff8fa21a3ed1eb5022d0c7d8fefbe1cd075"),
            ("train/mel_processing.py", RVC_BASE + "train/mel_processing.py", "de0d14c7ddd111334e152363e584c66538de881bf9164d9551e6198f9a3575f9"),
            ("train/utils.py", RVC_BASE + "train/utils.py", "43093d5c394ecd9938a565a981450fa388d9ee826a1ae0bd7d38e8f265c4a69d"),
            ("train/dataset/slicer2.py", RVC_BASE + "train/dataset/slicer2.py", "bbf4f77126cf5cf9891fc9382b8e48f7fdbff1cfe6ad09ac190cdec64f216fa8"),
            ("assets/hubert_base/config.json", WEIGHTS_BASE + "hubert_base/config.json", "0346950779dfb7f9316fa74ed846e2b8a22a08eedfdc5387b73f327cb1a4a7cf"),
            ("assets/hubert_base/preprocessor_config.json", WEIGHTS_BASE + "hubert_base/preprocessor_config.json", "7c1976a680fb7acc757cd36fb08eef878fa36c70b4c9d2d595df9c608bbbbf0e"),
            ("assets/hubert_base/pytorch_model.bin", WEIGHTS_BASE + "hubert_base/pytorch_model.bin", "cc8c20f4b90a520757260197a3ff2505705a7adbd20ad9eeaa4e1a9b38442ef5"),
            ("assets/rmvpe/rmvpe.pt", WEIGHTS_BASE + "rmvpe.pt", "6d62215f4306e3ca278246188607209f09af3dc77ed4232efdd069798c4ec193"),
            ("assets/pretrained_v2/f0G48k.pth", WEIGHTS_BASE + "pretrained_v2/f0G48k.pth", "b5d51f589cc3632d4eae36a315b4179397695042edc01d15312e1bddc2b764a4"),
            ("assets/pretrained_v2/f0D48k.pth", WEIGHTS_BASE + "pretrained_v2/f0D48k.pth", "2269b73c7a4cf34da09aea99274dabf99b2ddb8a42cbfb065fb3c0aa9a2fc748"),
        ]

        def sha256_of(path):
            h = hashlib.sha256()
            with open(path, "rb") as f:
                for chunk in iter(lambda: f.read(1 << 20), b""):
                    h.update(chunk)
            return h.hexdigest()

        def ensure_rvc_cache(cache_dir):
            cache_dir.mkdir(parents=True, exist_ok=True)
            for rel, url, expected in PINNED_FILES:
                dst = cache_dir / rel
                if dst.is_file() and sha256_of(dst) == expected:
                    continue
                dst.parent.mkdir(parents=True, exist_ok=True)
                tmp = dst.with_suffix(dst.suffix + ".part")
                urllib.request.urlretrieve(url, tmp)
                actual = sha256_of(tmp)
                if actual != expected:
                    tmp.unlink(missing_ok=True)
                    raise RuntimeError(f"SHA-256 mismatch for {rel}")
                tmp.replace(dst)

        def main():
            rvc_dir = pathlib.Path("/content/ar-rvc-cache")
            ensure_rvc_cache(rvc_dir)
            out_zip = pathlib.Path("{{remoteOutputs}}")
            work = pathlib.Path(tempfile.mkdtemp(prefix="ar-rvc-out-"))
            try:
                cmd = [
                    sys.executable, "{{remoteScript}}", "train",
                    "--rvc", str(rvc_dir),
                    "--audio", "{{remoteAudio}}",
                    "--output", str(work),
                    "--epochs", "{{epochs}}",
                ]
                # Keep stdin open until the child exits so studio_voice.py's stop_with_studio() watcher stays alive.
                proc = subprocess.Popen(cmd, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, bufsize=1)
                try:
                    assert proc.stdout is not None
                    for line in proc.stdout:
                        print(line, end="", flush=True)
                    rc = proc.wait()
                finally:
                    if proc.stdin is not None:
                        try:
                            proc.stdin.close()
                        except Exception:
                            pass
                if rc != 0:
                    raise RuntimeError(f"RVC training exited with code {rc}")
                model_p = work / "voice-model.pth"
                sounds_p = work / "voice-sounds.npy"
                if not model_p.is_file() or not sounds_p.is_file():
                    raise RuntimeError("RVC training finished without voice-model.pth or voice-sounds.npy")
                with zipfile.ZipFile(out_zip, "w", compression=zipfile.ZIP_STORED) as zf:
                    zf.write(model_p, "voice-model.pth")
                    zf.write(sounds_p, "voice-sounds.npy")
            finally:
                shutil.rmtree(work, ignore_errors=True)

        if __name__ == "__main__":
            main()
        """;

    private static string BuildTtsRunnerScript(string remoteReq, string remoteOut) => $$"""
        import json
        import pathlib
        import subprocess
        import sys
        import numpy as np
        import soundfile as sf
        import torch

        REQ_PATH = pathlib.Path("{{remoteReq}}")
        OUT_PATH = pathlib.Path("{{remoteOut}}")

        if "_AR_TTS_MODELS" not in globals():
            _AR_TTS_MODELS = {}

        def ensure_pkg(import_name, pip_spec):
            try:
                __import__(import_name)
            except ImportError:
                subprocess.check_call([sys.executable, "-m", "pip", "install", "-q", pip_spec])

        def main():
            if not torch.cuda.is_available():
                raise RuntimeError("CUDA_UNAVAILABLE")
            req = json.loads(REQ_PATH.read_text(encoding="utf-8-sig"))
            model_id = req["modelId"]
            text = req["text"]
            ref_path = req.get("referencePath")
            ref_text = req.get("referenceTranscript") or ""

            if model_id == "colab:chatterbox":
                ensure_pkg("chatterbox", "chatterbox-tts")
                if model_id not in _AR_TTS_MODELS:
                    from chatterbox.tts import ChatterboxTTS
                    _AR_TTS_MODELS[model_id] = ChatterboxTTS.from_pretrained(device="cuda")
                model = _AR_TTS_MODELS[model_id]
                wav = model.generate(text, audio_prompt_path=ref_path) if ref_path else model.generate(text)
                audio = wav.squeeze().detach().cpu().numpy().astype(np.float32)
                sr = int(model.sr)
            elif model_id == "colab:qwen3-tts-1.7b":
                ensure_pkg("qwen_tts", "qwen-tts")
                if model_id not in _AR_TTS_MODELS:
                    from qwen_tts import Qwen3TTSModel
                    _AR_TTS_MODELS[model_id] = Qwen3TTSModel.from_pretrained(
                        "Qwen/Qwen3-TTS-12Hz-1.7B-Base", device_map="cuda", dtype=torch.bfloat16)
                model = _AR_TTS_MODELS[model_id]
                wavs, sr = model.generate_voice_clone(text=text, ref_audio=ref_path, ref_text=ref_text)
                audio = np.asarray(wavs[0], dtype=np.float32).squeeze()
                sr = int(sr)
            elif model_id == "colab:kokoro-82m":
                ensure_pkg("kokoro", "kokoro")
                if model_id not in _AR_TTS_MODELS:
                    from kokoro import KPipeline
                    _AR_TTS_MODELS[model_id] = KPipeline(lang_code="a")
                pipe = _AR_TTS_MODELS[model_id]
                chunks = [np.asarray(chunk, dtype=np.float32) for _, _, chunk in pipe(text, voice="af_heart")]
                audio = np.concatenate(chunks) if chunks else np.zeros(0, dtype=np.float32)
                sr = 24000
            else:
                raise RuntimeError(f"Unsupported Colab TTS model: {model_id}")

            sf.write(str(OUT_PATH), audio, sr, subtype="PCM_16", format="WAV")

        if __name__ == "__main__":
            main()
        """;
}
