# Native engine integration

The coordinated branch is `feature/rust-realtime-engine`. The baseline uses Marketplace `710950712148b51c784783c645521f8378b3952a` and Studio `a009dfe49444ee32078e3dcfde00efa9dc413784`. See the paired protocol in the sibling Studio checkout at `docs/development/rust-replay.md`.

Keep game-specific processing and fixtures in this repository. Check the engine and plugin ABI together before enabling a live route. Both candidate SHAs and the packaged native binary version must accompany replay evidence. Do not overwrite archived packages or their source hashes for a development build.
