# Changelog

## 1.0.14 - 2027-01-01
- Add two ball detector recipes that start from a pretrained ResNet-18, with one or three pictures as input.

## 1.0.13 - 2026-12-30

- A private .NET 10 worker runs approved training jobs after Studio closes. Reopening Studio restores progress, cancellation controls and the latest result. The worker keeps the account, session, time and spending checks active and stops the owned GPU after training or the configured idle window.
- Resume interrupted ball detector runs from a verified local checkpoint after reviewing the matching dataset, code, epoch count and destination account. Resume uploads use chunks of at most 8 MiB.
- Reuse a verified archive on the same GPU when session reuse is enabled. Optional persistence across VMs requires explicit approval and a Drive already connected to the runtime.
- Reuse the pinned Colab CLI in separate processes for transfers and account checks to keep long uploads from blocking spending checks.

## 1.0.12 - 2026-12-30
- Cache the pinned `colab.exe version` check per session client and remove the duplicate account verification inside job submission.
- Increase Windows CLI pre-submit, status refresh, cleanup, and idle-session timeouts (`SubmitCheckLimit` 90s, `RefreshLimit` 60s, `Cleanup` 120s, default idle limit 5 min) so slow Python startup on Windows no longer triggers false `TimedOut` rejections during job submission or cleanup.

## 1.0.11 - 2026-12-30
- Write remote Colab runner scripts and JSON payloads as UTF-8 without BOM so `colab exec --file` no longer fails with `SyntaxError: invalid non-printable character U+FEFF`.
- Skip redundant per-chunk remote deletes after the bootstrap runner confirms chunk cleanup, preserve sanitized remote stderr details on execution failure, and allow long stderr output during `ExecFile`.
- Allow `-rvc-` and `-tts-` remote paths in `SafeRemotePath`.

## 1.0.10 - 2026-12-30
- Upload large dataset archives in 8 MiB chunks with SHA-256 reassembly and full remote cleanup so 400+ MB vision datasets transfer reliably through `google-colab-cli`.
- Store already-compressed dataset files (such as `.npz`) without redundant re-compression during upload staging.
- Remove the manual included-units confirmation gate in favor of live Colab balance, session unit ceiling, and reserve unit limits.

## 1.0.9 - 2026-12-30
- Allow staging training scripts and datasets when Studio is installed under a Windows directory junction while still rejecting symlinks inside dataset or training folders.
- Surface exact Colab validation and session errors through Studio MCP instead of generic `requestFailed`.

## 1.0.8 - 2026-12-30
- Add four ball detector training recipes for Dribble Moves and shared vision.

## 1.0.7 - 2026-12-30
- Add MCP ML training orchestration for AI agents via `IAiProviderTrainingOrchestrator`.

## 1.0.6 - 2026-12-30
- Enable Colab GPU offloading for RVC voice training and TTS synthesis when Google Colab is the active AI provider.
