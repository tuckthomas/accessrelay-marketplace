# Native engine integration

The coordinated branch is `feature/rust-realtime-engine`. The baseline uses Marketplace `710950712148b51c784783c645521f8378b3952a` and Studio `a009dfe49444ee32078e3dcfde00efa9dc413784`. See the paired protocol in the sibling Studio checkout at `docs/development/rust-replay.md`.

Keep game-specific processing and fixtures in this repository. Check the engine and plugin ABI together before enabling a live route. Both candidate SHAs and the packaged native binary version must accompany replay evidence. Do not overwrite archived packages or their source hashes for a development build.

## Experimental packages

The [paired Studio inventory](https://github.com/tuckthomas/accessrelay-studio/blob/feature/rust-realtime-engine/docs/development/rust-engine-progress.md#experimental-package-versions) lists the six source versions and manifest contracts. The `-experimental.1` versions are reserved for a local rehearsal. No candidate packages have been published. The current catalog and its installed packages belong to Stable.

- Auto-Green provides the native vision entry point on Studio contract 38 and the live vision table at `0x00030003`.
- Deadeye, Legwork, Dribble Moves, Lockdown Defender and Autopilot each supply a managed factory and `runtime/<pack-id>-motion.dll`. Their motion table is `0x00010003`. Autopilot uses Studio contract 40 for profile persistence. Its three prerequisites must come from the same candidate checkout.
- The Studio and Marketplace source copies of `live_v3.rs` and `motion_v1.rs` must match. Each runtime DLL has a 16 MiB limit. Record the manifest hash and companion hash with the replay.

A sparse checkout needs the pinned `packages/.shared/vision/<sha256>/pose.onnx` selected by `shared/vision/pose.json`. Auto-Green also needs `hand.onnx`, `text-det.onnx` and `text-rec.onnx`. Their hashes and the archived source directory are in its `pack-spec.json`. A matching `--model-cache` can supply those three files instead. Full catalog validation requires the complete package archive.

## Isolated rehearsal

Builds and testing are on hold. After authorization, use the paired worktrees on M with the matching toolchain, pnpm dependencies and local caches. From the Marketplace worktree, the following builds the six packages sequentially under `artifacts/packages`. The packager replaces the matching generated version directory on reruns. Retain earlier evidence outside that directory.

```powershell
$sdk = (Resolve-Path -LiteralPath '../AccessRelayStudio-Source').Path
$packs = 'nba2k27-auto-green', 'nba2k27-dribble-moves', 'nba2k27-lockdown-defender',
         'nba2k27-autopilot', 'gta-vi-deadeye', 'gta-vi-legwork'
foreach ($pack in $packs) {
    python tools/package_plugin.py $pack --sdk $sdk --artifacts-only
    if ($LASTEXITCODE -ne 0) { throw "Packaging failed for $pack." }
}
```

Keep the generated `packages` tree intact so Studio can resolve its shared pose store. Import the candidate manifests only into the isolated Experimental library. Verify dependency resolution, plugin identity, rejection of an absent or incorrect companion, and offline replay before any device work. See the [verification guide](https://github.com/tuckthomas/accessrelay-studio/blob/feature/rust-realtime-engine/docs/development/rust-verification.md) for the remaining cases.
