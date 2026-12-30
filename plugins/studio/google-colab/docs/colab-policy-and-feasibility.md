# Google Colab ML Training — Policy, Feasibility & Architecture Reference

**Updated:** 30 December 2026 · **Add-on version:** `google-colab@1.0.6` · **CLI pin:** `google-colab-cli==0.8.1`

## Native Windows feasibility

AccessRelay's Google Colab integration runs as a standalone native-Windows Marketplace add-on (`plugins/studio/google-colab`), requiring **no WSL, Linux VM, Docker, or BIOS virtualization**.

Source inspection of `google-colab-cli==0.8.1` confirmed:

- **OAuth2 sign-in (`colab_cli/auth.py`):** Uses Google's remote copy-paste InstalledAppFlow (`https://sdk.cloud.google.com/applicationdefaultauthcode.html`, `token_usage=remote`). The add-on spawns `colab.exe --config <dataDir>\sessions.json --auth oauth2 whoami`, opens the returned `https://accounts.google.com/...` URL in the user's default browser, pipes the one-time authorization code directly into `stdin`, and stores no code or token. On first sign-in, `input("Enter the authorization code: ")` prefixes stdout line 0; `ColabNativeCli.ExtractIdentityEmail` strips that exact prefix before matching `Auth provider: oauth2` and `Email:`.
- **Credential storage:** Persists OAuth2 credentials in **Windows Credential Manager** via Python `keyring` (no plaintext token file created). `Sign out` invokes `colab.exe logout` to clear credentials and restores `localOnly: true`.
- **Cross-platform locking (`colab_cli/state.py`):** Uses `filelock.ReadWriteLock`, with zero POSIX-only `termios` or `fcntl` imports on non-interactive commands.
- **File transfers (`colab_cli/contents.py`):** Uses the Jupyter Contents API (`PUT /api/contents/{path}` / `DELETE /api/contents/{path}`). Because nested directories must pre-exist on upload and non-empty directories cannot be deleted via a single `DELETE`, the worker uploads and downloads **flat per-job files** under `/content/` (`/content/ar-<sessionId>-job-<jobId>-inputs.zip`, `-config.json`, `-outputs.zip`) and deletes each file individually in `finally`, while cleaning the temporary extraction folder inside `bootstrap_runner.py`.
- **Stdout advisories (`colab_cli/common.py`, `auto_update.py`):** `ColabNativeCli.FilterAdvisoryLines` ignores only exact known `0.8.1` stale-session pruning and update-notice banners while continuing to reject unknown or malformed lines.
- **Disallowed paths:** Never invokes `colab pay`, `--all`, `drivemount`, `ssh`, Cloud billing, Vertex AI, Colab Enterprise, service accounts, or paid API fallbacks.

## Colab FAQ & Terms compliance

- **Budget boundary:** `$0` beyond the user's existing Google AI subscription included compute units. Balance is treated as pooled; read-only `refresh` shows current balance/rate with zero GPU allocation, while `start` remains blocked until the user explicitly confirms included allowance and sets a per-session CU ceiling, reserve, and maximum duration.
- **Interactive runs only:** Explicit start, one owned named runtime (`ar-<guid>`), one active job at a time, no background servers, tunnels, proxies, schedules, keepalives, or automatic GPU reallocation.
- **Cleanup guarantee:** Stop after completion by default; failed or unconfirmed cleanup persists the owned session reference in `colab-allowance.json`, blocks new allocations, and shows manual cleanup instructions without touching unrelated personal notebooks.

## Stage 7 — Voice training & TTS offload via active AI provider

- **Provider-routed offloading:** RVC voice training (`VoiceTraining`) and text-to-speech (`VoiceCloning`, `ReferenceSpeech`) follow Studio's active AI provider setting (`IAiProviderVoiceOffload`). When **Local** is selected, everything executes locally on the PC. When **Google Colab** is selected and a session is actively running, training and synthesis execute on the Colab GPU and return validated outputs (`voice-model.pth` + `voice-sounds.npy` or 16-bit PCM WAV).
- **Local-only boundaries:** Live 160 ms microphone conversion, live gameplay inference, and Xbox audio remain strictly local so real-time audio has zero network jitter or tunnel dependency.
- **Data handling:** Flat per-run temporary files (`/content/ar-<sessionId>-rvc-*` and `-tts-*`) are removed in `finally`, and downloaded RVC archives reject traversal, symlinks, and unexpected entries.
- **Note on terms:** Consumer Colab terms restrict impersonation/deepfakes and hosted inference services. Only use your own voice or voices you have explicit permission to use, and keep sessions interactive (no servers, tunnels, or unattended jobs).

## Remaining live qualification steps

Offline verification passes for native Windows CLI argument guards, output parsing, flat-file staging/quarantine, split-isolation audits, local candidate evaluation (`promotionApproved: false`), UI polling, and rollback. To complete live qualification:

1. Install or update **Google Colab ML Training** (`google-colab@1.0.2`) from Marketplace in Studio.
2. Open **Colab training** and click **Sign in with Google** (paste the one-time code Google displays; zero GPU allocated).
3. Click **Refresh balance** to inspect the current pooled balance and rate (read-only).
4. Confirm the included allowance and authorize **one short synthetic GPU smoke test** with an explicit CU ceiling to record actual device assignment, round-trip timing, cancellation, verified removal, and balance delta.
