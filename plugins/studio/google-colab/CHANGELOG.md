# Changelog

## 1.0.9 - 2026-12-30
- Allow staging training scripts and datasets when Studio is installed under a Windows directory junction while still rejecting symlinks inside dataset or training folders.
- Surface exact Colab validation and session errors through Studio MCP instead of generic `requestFailed`.

## 1.0.8 - 2026-12-30
- Add four ball detector training recipes for Dribble Moves and shared vision.

## 1.0.7 - 2026-12-30
- Add MCP ML training orchestration for AI agents via `IAiProviderTrainingOrchestrator`.

## 1.0.6 - 2026-12-30
- Enable Colab GPU offloading for RVC voice training and TTS synthesis when Google Colab is the active AI provider.
