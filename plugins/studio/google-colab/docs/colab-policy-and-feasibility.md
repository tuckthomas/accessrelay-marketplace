# Google Colab ML Training — Policy, Feasibility & Architecture Reference

**Updated:** 29 December 2026 · **Add-on version:** `google-colab@1.0.2` · **CLI pin:** `google-colab-cli==0.8.1`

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

## Stage 7 — Voice cloning & live audio local-only policy

- **Strict classification:** `VoiceCloning`, `ReferenceSpeech`, `VoiceTraining`, `LiveConversion`, `VoiceCommands`, `GameplayInference`, and `XboxAudio` are permanently marked local-only in `ColabPolicy` and stripped from saved host settings — even under renamed preset recipe IDs.
- **Service restrictions:** Consumer Colab terms restrict deepfake/synthetic impersonation and unrelated hosted inference services. **User consent alone does not resolve service restrictions.** Any future proposal to offload authorized self-voice workflows requires a separate policy review and code change.
- **Local preservation:** Voice samples, speaker embeddings, trained RVC weights, microphone buffers, consent guidance, effects, and Xbox audio routing never enter the Colab staging or transfer pipeline.
- **Deferred benchmark:** Live 160 ms audio block throughput/latency benchmarking remains deferred under the ML-first scope (no live audio is ever transmitted).

## Remaining live qualification steps

Offline verification passes for native Windows CLI argument guards, output parsing, flat-file staging/quarantine, split-isolation audits, local candidate evaluation (`promotionApproved: false`), UI polling, and rollback. To complete live qualification:

1. Install or update **Google Colab ML Training** (`google-colab@1.0.2`) from Marketplace in Studio.
2. Open **Colab training** and click **Sign in with Google** (paste the one-time code Google displays; zero GPU allocated).
3. Click **Refresh balance** to inspect the current pooled balance and rate (read-only).
4. Confirm the included allowance and authorize **one short synthetic GPU smoke test** with an explicit CU ceiling to record actual device assignment, round-trip timing, cancellation, verified removal, and balance delta.
