# AccessRelay Marketplace

This repository owns scripts, controller profiles and game/training implementations.
Studio's generic engine, plugin host and shared UI live in
[accessrelay-studio](https://github.com/tuckthomas/accessrelay-studio).

In Studio, open **Add-Ons** to filter by game or package type, review the publisher and install or update a package. Use **Open** on the game card to access its tools. Standalone controller packs appear in **Controller → Plugins**. Installed training workflows appear in **Model Training**. Installation leaves recording, inference and output stopped.

## [NBA 2K27](plugins/nba2k27)

The current package is **2.1.21**. It owns the shot profiles, camera choices, meter and player tracking, shot feedback recognition, automatic timing corrections, Lua practice and training workflows. The package includes the licensed pose and OCR capture models. It includes no trained shot-release model.

**NBA 2K27 shot profiles** save player height, three-point rating, base and upper releases, meter-specific release type, four shot-speed levels, a linked 100% release blend and camera view (**2K**, **2K Low**, **2K Legacy**). In **Add-Ons → NBA 2K27**, choose the profile for your current camera. A camera change invalidates the previous model and calibration association.

Start a practice trial once. The add-on reads and saves eligible feedback for each new shot, adjusts the next trial and stops re-arming at three matching Excellent results. If the reader misses a shot, you can retry without typing a grade. Manual entry remains optional.

Update the add-on when upgrading Studio. Existing profiles, clips, calibrated data and user Lua stay local. Keep any prior package version used by a linked controller profile. The trainer checks its exact manifest before editing it. See the [setup and calibration guide](plugins/nba2k27/README.md), [controller recording guide](plugins/nba2k27/docs/controller-shot-trainer.md) and [first real-footage candidate report](docs/nba2k27-first-candidate.md).

## Package contracts

Schema/API 1 uses sandboxed Lua/declarative tuning. Schema/API 2 loads .NET, UI and
workflow code with the user's permissions; it is trusted code, not a sandbox.
Listings declare nativeCode: true. Review source before installing. Every asset
has a checked path, size and SHA-256. Older enabling-only manifests remain in history;
new Studio versions require an actual implementation package.

## Build and verify

Use a sibling `AccessRelayStudio-Source` checkout of [Studio main](https://github.com/tuckthomas/accessrelay-studio) for the shared SDK and controls. Run the following in this repository.

    pnpm --dir ../AccessRelayStudio-Source/src/AccessRelayStudio/DesktopUi install --frozen-lockfile
    pnpm install --frozen-lockfile
    dotnet build plugins/nba2k27/accessrelay.nba2k27.csproj -c Release
    pnpm --dir plugins/nba2k27 build
    dotnet run --project plugins/nba2k27/tests/Core/PluginVerification.csproj -c Release
    pnpm --dir plugins/nba2k27 test
    python -S -m unittest discover -s plugins/nba2k27/tests/python -p "test_*.py"
    python tools/validate.py

Use ACCESSRELAY_SDK_ROOT for UI/tests and -p:HostSdkRoot=<path> for .NET with a
custom checkout path. The optional tools/Install-NbaCaptureModels.ps1 populates a
development cache from pinned upstream URLs; Studio does not run it.

Contributions add packages/<id>/<version>/pack.json, declared resources, source,
licenses and a catalog entry with the exact manifest SHA-256. Published versions
are immutable: use a new version for changes. tools/validate.py checks identities,
resource hashes and implementation source provenance without executing the package.
Earlier sample packages remain unlisted.

To publish a change, increment the plugin version, then run tools/package_nba.py
with --model-cache pointing to a verified capture-model directory. The packager
refuses to rewrite a version already committed to Git.

Source-only development branches can validate the existing published catalog with
`python tools/validate.py --catalog-only`. This still verifies every manifest and
asset hash. The default command also compares package provenance with current
plugin sources and is required after building a new package. Historical packages
are not rewritten to match unpublished development changes.
