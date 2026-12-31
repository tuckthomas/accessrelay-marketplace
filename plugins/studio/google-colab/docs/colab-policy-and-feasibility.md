# Google Colab ML Training — Policy, Feasibility & Architecture Reference

Updated 30 December 2026 for `google-colab@1.0.13` and `google-colab-cli==0.8.1`.

## Native Windows feasibility

AccessRelay's Google Colab integration runs as a standalone native-Windows Marketplace add-on (`plugins/studio/google-colab`), requiring **no WSL, Linux VM, Docker, or BIOS virtualization**.

Source inspection of `google-colab-cli==0.8.1` confirmed:

- **OAuth2 sign-in (`colab_cli/auth.py`):** Uses Google's remote copy-paste InstalledAppFlow (`https://sdk.cloud.google.com/applicationdefaultauthcode.html`, `token_usage=remote`). The add-on spawns `colab.exe --config <dataDir>\sessions.json --auth oauth2 whoami`, opens the returned `https://accounts.google.com/...` URL in the user's default browser, pipes the one-time authorization code directly into `stdin`, and stores no code or token. On first sign-in, `input("Enter the authorization code: ")` prefixes stdout line 0; `ColabNativeCli.ExtractIdentityEmail` strips that exact prefix before matching `Auth provider: oauth2` and `Email:`.
- **Credential storage:** Persists OAuth2 credentials in **Windows Credential Manager** via Python `keyring` (no plaintext token file created). `Sign out` invokes `colab.exe logout` to clear credentials and restores `localOnly: true`.
- **Cross-platform locking (`colab_cli/state.py`):** Uses `filelock.ReadWriteLock`, with zero POSIX-only `termios` or `fcntl` imports on non-interactive commands.
- **File transfers (`colab_cli/contents.py`):** Uses the Jupyter Contents API (`PUT /api/contents/{path}` / `DELETE /api/contents/{path}`). Because nested directories must pre-exist on upload and non-empty directories cannot be deleted via a single `DELETE`, the worker uploads and downloads **flat per-job files** under `/content/` (`/content/ar-<sessionId>-job-<jobId>-inputs.zip`, `-config.json`, `-outputs.zip`) and deletes each file individually in `finally`, while cleaning the temporary extraction folder inside `bootstrap_runner.py`.
- **Stdout advisories (`colab_cli/common.py`, `auto_update.py`):** `ColabNativeCli.FilterAdvisoryLines` ignores only exact known `0.8.1` stale-session pruning and update-notice banners while continuing to reject unknown or malformed lines.
- **Disallowed paths:** Never invokes `colab pay`, `--all`, `drivemount`, `ssh`, Cloud billing, Vertex AI, Colab Enterprise, service accounts, or paid API fallbacks.

## Training lifecycle

A user starts one named runtime and approves a reviewed job in Studio. The private .NET 10 worker owns the allowance journal, job timer, account polling and GPU cleanup. Closing Studio during an admitted training job leaves that worker running. Keep the PC on and connected. Studio reads the latest atomic status when reopened and can cancel the same job without another GPU allocation. Jobs run in the current Windows user session. No network service or system startup task is installed.

A worker interruption leaves the allowance reservation in place. Refresh and reconcile the named runtime before another allocation. The provider verifies the original account, name and endpoint before it will stop a runtime. A mismatch requires manual review. A terminated VM cannot be recovered.

### Resume and archive storage

- The ball detector trainer writes an atomic checkpoint after each epoch. The worker verifies its size and SHA-256 digest before replacing the previous local checkpoint under the private plugin data directory. The transfer can lag the trainer. Completed and validated runs release the resume slot.
- A matching account, input manifest, recipe, scripts and epoch schedule select the last verified checkpoint automatically during preview. Review the resume epoch and size before submitting again. A changed checkpoint or storage choice requires another preview. Resubmission uses the normal time and compute-unit controls.
- Session reuse keeps a content-addressed archive on the owned runtime for the selected idle window. Every reuse verifies the SHA-256 digest. An archive on an expired runtime is gone.
- Optional Drive storage requires separate opt-in per submission and a Drive already connected to that runtime. The provider never mounts Drive, requests credentials or creates shares. Archives persist in `MyDrive/AccessRelay Training` until removed by the user. They contain the audited dataset and reviewed training scripts. Checkpoints remain local to the PC and the active runtime.

## Colab FAQ & Terms compliance

- **Budget boundary:** `$0` beyond the user's existing Google AI subscription included compute units. Balance is treated as pooled; read-only `refresh` shows current balance/rate with zero GPU allocation, and each explicit start enforces the configured CU ceiling, reserve and maximum duration.
- **User-initiated runs only.** Each explicit start uses one owned named runtime (`ar-<guid>`) and one active training job at a time. There are no remote servers, tunnels, proxies, schedules, keepalives or automatic GPU reallocations.
- **Cleanup.** Stop after completion by default. Failed or unconfirmed cleanup persists the owned session reference in `colab-allowance.json`, blocks new allocations, and shows manual cleanup instructions without touching unrelated personal notebooks.

## Stage 7 — Voice training & TTS offload via active AI provider

- **Provider-routed offloading:** RVC voice training (`VoiceTraining`) and text-to-speech (`VoiceCloning`, `ReferenceSpeech`) follow Studio's active AI provider setting (`IAiProviderVoiceOffload`). When **Local** is selected, everything executes locally on the PC. When **Google Colab** is selected and a session is actively running, training and synthesis execute on the Colab GPU and return validated outputs (`voice-model.pth` + `voice-sounds.npy` or 16-bit PCM WAV).
- **Local-only boundaries:** Live 160 ms microphone conversion, live gameplay inference, and Xbox audio remain strictly local so real-time audio has zero network jitter or tunnel dependency.
- **Data handling:** Flat per-run temporary files (`/content/ar-<sessionId>-rvc-*` and `-tts-*`) are removed in `finally`, and downloaded RVC archives reject traversal, symlinks, and unexpected entries.
- **Note on terms:** Consumer Colab terms restrict impersonation/deepfakes and hosted inference services. Only use your own voice or voices you have explicit permission to use, and keep sessions interactive (no servers, tunnels, or unattended jobs).

## Remaining live qualification steps

Offline verification passes for native Windows CLI argument guards, output parsing, flat-file staging/quarantine, split-isolation audits, local candidate evaluation (`promotionApproved: false`), UI polling, and rollback. To complete live qualification:

1. Install or update **Google Colab ML Training** (`google-colab@1.0.13`) from Marketplace in Studio.
2. Open **Colab training** and click **Sign in with Google** (paste the one-time code Google displays; zero GPU allocated).
3. Click **Refresh balance** to inspect the current pooled balance and rate (read-only).
4. Authorize **one short synthetic GPU smoke test** with an explicit CU ceiling to record actual device assignment, round-trip timing, cancellation, verified removal, and balance delta.
