# Desktop integration checks

Use sibling Studio and Marketplace checkouts. Run commands from the Studio root after building the matching Studio verification tools and installing UI dependencies. Use isolated test directories and the trusted published package. A synthetic session provides no evidence of in-game timing or physical controller latency.

```powershell
$test = (Resolve-Path ../AccessRelayMarketplace-Source/plugins/nba2k27/tests/desktop).Path
$env:ACCESSRELAY_GAME_FIXTURE = Join-Path $test 'game-fixture.json'
$addonTest = Join-Path $test 'Verify-GameAddon.cjs'
$env:ACCESSRELAY_SDK_ROOT = $PWD.Path
$package = (Resolve-Path ../AccessRelayMarketplace-Source/packages/nba2k27/2.1.19/pack.json).Path
```

The JSON contains the synthetic profile and expected release blend and camera view. Studio’s bridge, HD playback, minimal-install and rollback checks read this file. The [Studio benchmark instructions](https://github.com/tuckthomas/accessrelay-studio/blob/main/tools/desktop/Benchmarks/README.md) describe the fixture-only host and source helper.

For the add-on handoff check, supply the same fixture and a trusted test script to the Studio test harness.

```powershell
./tools/desktop/Verify-PlayerHandoff.ps1 -Studio $hostFile -GStreamerRoot $gst -Cases models,addon -GamePacks "$release/InstalledPacks" -GameAddonTest $addonTest
```

For the controller trainer, prepare a new isolated root and start the verification desktop using that root. Connect the test script to its loopback WebView2 debugging endpoint.

```powershell
dotnet run --project src/AccessRelayStudio/Verification -c Release -- --controller-trainer-fixture $fixture $package
node "$test/Verify-ControllerTrainer.cjs" --endpoint $endpoint --data-root $fixture
```

The add-on checks verify version selection, profile editing, live capture, recovery and neutral output. The controller checks verify independent shot recordings, feedback and manual changes, baseline protection, assignment conflicts and custom Lua edit protection.

The optional `probe_xinput_stroke.py` utility measures the add-on’s practice gesture on a virtual controller. Its `--validate-gesture` path only checks the recorded file. Read its usage and disconnect Remote Play before any output test. This utility ships with the test sources and is never part of a Studio install or automatic check.
