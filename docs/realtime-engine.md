# Native engine integration

The coordinated branch is `feature/rust-realtime-engine`. The baseline uses Marketplace `710950712148b51c784783c645521f8378b3952a` and Studio `a009dfe49444ee32078e3dcfde00efa9dc413784`. See the paired protocol in the sibling Studio checkout at `docs/development/rust-replay.md`.

Keep game-specific processing and fixtures in this repository. Check the engine and plugin ABI together before enabling a live route. Both candidate SHAs and the packaged native binary version must accompany replay evidence. Do not overwrite archived packages or their source hashes for a development build.

## Experimental packages

These builds target the [Studio migration branch](https://github.com/tuckthomas/accessrelay-studio/blob/feature/rust-realtime-engine/docs/development/rust-engine-progress.md#installed-plugins). The feature branch lists the six prereleases in `catalog.json` and `changelogs.json`. Its versioned packages under `packages/` match the manifests verified under `artifacts/packages/`. Both Studio channels currently read the public feed from `main`. Keep these prereleases off that feed until compatible Studio builds and the release order have been verified.

| Package | Source version | Manifest contract |
| --- | --- | ---: |
| `nba2k27-auto-green` | `3.1.2-experimental.1` | 38 |
| `nba2k27-autopilot` | `0.3.31-experimental.1` | 40 |
| `nba2k27-dribble-moves` | `2.1.2-experimental.1` | 36 |
| `nba2k27-lockdown-defender` | `0.3.13-experimental.1` | 36 |
| `gta-vi-deadeye` | `0.1.3-experimental.1` | 32 |
| `gta-vi-legwork` | `0.1.3-experimental.1` | 32 |

- Auto-Green provides the native vision entry point on Studio contract 38 and the live vision table at `0x00030003`.
- Deadeye, Legwork, Dribble Moves, Lockdown Defender and Autopilot each supply a managed factory and `runtime/<pack-id>-motion.dll`. Their motion table is `0x00010003`. Autopilot uses Studio contract 40 for profile persistence. Its three prerequisites must come from the same candidate checkout.
- The Studio and Marketplace source copies of `live_v3.rs` and `motion_v1.rs` must match. Each runtime DLL has a 16 MiB limit. Record the manifest hash and companion hash with the replay.

A sparse checkout needs the pinned `packages/.shared/vision/<sha256>/pose.onnx` selected by `shared/vision/pose.json`. Auto-Green also needs `hand.onnx`, `text-det.onnx` and `text-rec.onnx`. Their hashes and the archived source directory are in its `pack-spec.json`. A matching `--model-cache` can supply those three files instead. For validation, include the exact version directories listed by `catalog.json` and `themes.json`, plus the shared model store. Earlier releases need not be checked out.

Run `python -B tools/validate.py` to check the active packages and current source hashes. With matching Release build outputs, `python -B tools/native_smoke.py --packages packages --sdk ../AccessRelayStudio-Source --abi-only` checks all six versioned DLLs, their declared identity, and two load and unload cycles without supplying frames. Once a version is committed, use a new version for a changed package.

## Isolated rehearsal

Use the paired worktrees on M with the matching toolchain, pnpm dependencies and local caches. From the Marketplace worktree, the following builds the six packages sequentially under `artifacts/packages`. The packager replaces the matching generated version directory on reruns. Retain earlier evidence outside that directory.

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

## Private replay results

The paired Studio checkout loaded all six Experimental packs, resolved a single shared pose store for the five consumers, and accepted Dribble Moves without a pose dependency. After priming the library cache, all five motion companions failed closed when missing or tampered and loaded again after restoration. The staged files included 129 asset references, 125 distinct assets and 11 runtime DLLs. All six native smoke probes passed. The six packages and shared policy crates passed 83 regular Rust tests in total.

Auto-Green ran 61 regular tests plus four opt-in reference checks. The ten diagnostic clips yielded 778 distinct frames. The typed and JSON paths agreed with each other on 33 forecast deadlines. Ten reset, gap and stale probes passed. Against the original session there were 47 recorded forecasts, 31 common forecasts and only 12 within 1 ms. Of 206 recorded acquisitions, 201 overlapped and 198 were within one percentage point. The original session used different conditions. Keep this historical mismatch visible. The older managed oracle at `f38b52a06bba` agreed on 24 identity fields across six synthetic profiles. Neither comparison establishes full historical behavior or hardware parity.

## V2 call costs

From the Auto-Green native crate, run the following on a Windows x64 test machine.

```powershell
cargo test --release --locked --test native_call_metrics -- --ignored --nocapture --test-threads=1
```

After 120 warmups, each synthetic case processed 1,200 frames at 320 × 180 with a simulated 60 Hz input clock. Three runs used a dedicated thread calling the V2 entry points linked from the Rust library. A separate counting pass tracked successful allocations, resizes and frees in that thread. No live model, device, plugin loading or setup costs are included.

| Workload | Calls | Request bytes | Median CPU ms | Allocations | Allocated bytes before resizes |
| --- | ---: | ---: | ---: | ---: | ---: |
| Prediction | 1,200 | 2,371,483 | 62.5 | 230,600 | 27,707,900 |
| Scene | 1,200 | 1,400,636 | 125 | 199,200 | 233,797,200 |
| Tracking | 3,600 | 1,300,053 | 468.75 | 631,881 | 375,300,627–375,300,741 |

All five operations matched the corresponding managed call counts and request lengths. Response lengths also matched except for prediction's variable processing-time field. All three runs ended with zero change in tracked requested bytes after resizes. This does not rule out leaks on other threads or in external libraries. See the [paired Studio results](https://github.com/tuckthomas/accessrelay-studio/blob/feature/rust-realtime-engine/docs/development/rust-verification-results.md#vision-contract).
