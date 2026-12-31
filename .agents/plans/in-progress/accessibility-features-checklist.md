# AccessRelay Marketplace — New accessibility features

Planning only · 2026-12-31 · All work remains open.

Related plans · [Other workstream](ui-accessibility-ada-checklist.md) · [Studio counterpart](https://github.com/tuckthomas/accessrelay-studio/blob/main/.agents/plans/in-progress/accessibility-features-checklist.md)

These are proposed capabilities and working names. Prefer extending an existing package when it already supplies the required detections. Studio owns profiles, device arbitration, accessible outputs and emergency controls. Phase 1 UI work is tracked separately.

## Phases 2–3 · Provider integration

- [ ] Agree on the Studio event contract before implementing providers. Declare input capabilities, supported devices, model license, resource needs, permissions, offline availability and dependencies.
- [ ] Use shared capture, tracking and inference. Publish timestamped observations with confidence, source, coordinates and expiry. Suppress stale predictions and release resources on unload, disconnect or Stop All.
- [ ] **Accessibility Coach** — Recommend calibration exercises and per-game mappings from the user's Studio profile. Respect skipped exercises, left or right hand, fatigue settings and available controls. Preview changes before saving.
- [ ] Separate passive cues, recommendations and explicitly enabled input assistance. Describe online restrictions and offline-only functions per package. Ensure informational modes work with controller output disabled.

## Phases 4–7 · Universal providers

- [ ] **Eye Control** — Support webcam and dedicated trackers. Validate gaze accuracy, dwell, recentering and lost tracking.
- [ ] **Face Control** — Provide head pose, blink, brow, smile, cheek and jaw signals. Test natural expressions against intentional actions.
- [ ] **Body Control** — Reuse pose models for selectable joints, seated positions and partial ranges of motion. Measure occlusion and reacquisition.
- [ ] **HUD Reader** — Supply regions, layout anchors, OCR and menu selection models. Check multiple resolutions, display scaling, languages and HUD configurations.
- [ ] **Scene Narrator** — Supply local vision-language descriptions on demand. Prefer validated OCR for exact values. Test ambiguous scenes and stale frames.
- [ ] **Braille Bridge** — Integrate refreshable displays for menu selection, dialogue and status. Check paging, routing keys and reconnection.
- [ ] **Sound Compass** — Classify footsteps, alarms, vehicles, gunfire and whistles. Estimate direction and intensity from channel-preserving audio. With mono input, report the event without invented direction.
- [ ] **Haptic Bridge** — Map events to controller and external wristband, vest or belt channels. Preview patterns and test intensity limits, simultaneous cues and cancellation.
- [ ] **Speech Clarity** — Evaluate personalized dysarthric speech recognition, optional disfluency reduction and speech restoration with consented samples. Verify intended wording before transmission.
- [ ] **Sign Connect** — Start with a declared gesture vocabulary and supported language. Produce editable text or confirmed speech. Test unfamiliar signs and reject uncertain matches.

## Phase 8 · NBA 2K27

- [ ] Share court calibration, possession, ball, hoop, teammates, opponents, player assignment, shot meter and clock detections across Auto-Green, Autopilot, Lockdown Defender and new subscribers. Measure duplicate inference and event latency.
- [ ] **Court Narrator** — Announce possession changes, ball location, player positioning, score, shot clock and open teammates with configurable priority.
- [ ] **Spatial Court Audio** — Place the hoop, ball, teammates and defenders in player-relative audio space. Verify orientation after camera changes and possession reversals.
- [ ] **Haptic Shot Meter** — Encode acquisition, fill and release cues using distinguishable patterns. Measure end-to-end delay against recorded frames and physical output.
- [ ] **Defensive Awareness** — Signal screens, switches, missed assignments and approaching opponents. Suppress uncertain or repeated warnings.
- [ ] **Accessible Play Calling** — Translate play diagrams into sequential spoken instructions with repeat and advance controls.
- [ ] **One-Handed Basketball** — Switch mappings by confirmed possession. Announce transitions, release held actions and provide manual layer selection.
- [ ] **Accessible Box Score** — Extract player statistics, teammate grades and feedback into navigable text and on-demand speech.
- [ ] Replay a five-second shot-clock crossing. Verify one event drives speech, visual emphasis, vibration and Braille without duplicate inference. Test clock resets and missing frames.

## Phase 8 · GTA VI

- [ ] Reuse available pose and scene outputs from existing packages where suitable. Validate camera orientation, HUD visibility and transitions between walking and driving.
- [ ] **Accessible GPS** — Speak upcoming turns, intersections, distance and rerouting cues. Suppress obsolete instructions.
- [ ] **Pedestrian Navigation** — Signal nearby obstacles, direction and objective proximity. Indicate loss of reliable tracking.
- [ ] **Driving Assistance** — Provide separately enabled steering stabilization, lane guidance and braking support with immediate manual override.
- [ ] **Environmental Narrator** — Describe nearby vehicles, buildings, characters and interactive objects on request.
- [ ] **Accessible Interaction** — Announce interaction prompts and the user's actual mapped input, including hold or timing requirements.
- [ ] **Mission Assistant** — Track objectives, simplify instructions, repeat steps and restore context after a break.
- [ ] **Directional Awareness** — Combine environmental audio and visual observations into prioritized directional and tactile cues. Test conflicting sources.

## Phases 9–10 · Experimental providers

- [ ] **Muscle Control** — Evaluate surface EMG hardware for attempted finger movement and forearm, wrist, shoulder or jaw contractions. Compare personalized thresholds with learned classifications at rest and under fatigue.
- [ ] Evaluate tongue tracking, wearable navigation, partial-motion prediction and multimodal intent recognition. Measure improvement over the most reliable individual input and return uncertainty to Studio.
- [ ] Investigate BCI selection, silent speech and voluntary attention or neurofeedback models as separate feasibility studies. Document hardware access, consent, signal quality and go or defer decisions before live use.

## Acceptance per provider

- [ ] Use the [vision plugin guide](../../../docs/creating-a-vision-plugin.md) and [authoring skill](../../../skills/create-vision-plugin/SKILL.md) where applicable. Keep package IDs aligned with grouped source directories and flat versioned package paths.
- [ ] Record model and dataset provenance, device permissions, local retention, deletion behavior, download size, CPU and GPU use, p50/p95 latency, accuracy, missed cues and unintended activations. Compare concurrent and standalone runs.
- [ ] Test consented replay fixtures, supported hardware and player workflows. Validate missing models, disabled providers, loss of input, reconnect, manual takeover and Stop All.
- [ ] Document limitations, prerequisites and tested modes in the catalog. Complete the companion UI checklist and verify package integrity before any future release.

## SDK and lifecycle checks from the source review

Baseline [Marketplace 4df56a7](https://github.com/tuckthomas/accessrelay-marketplace/tree/4df56a71923717f9a7a6268bcd5bf017ad50cd66). Use the [Studio extension contracts](https://github.com/tuckthomas/accessrelay-studio/blob/35a1fa52545bea51d74388bc64de1572bd635cf9/docs/extensions/installed-game-plugins.md) to distinguish available services from proposed additions.

### Phases 2–3 · Dependencies and data boundaries

- [ ] Map every proposed provider to a supported factory, package kind and runtime capability. Inventory versions from pack-spec.json separately from UI API 1. Record missing sensor, communication and tactile interfaces in Studio before packaging. Exercise unsupported-host and missing-capability messages.
- [ ] Test the real [Autopilot prerequisite chain](../../../plugins/nba2k27/nba2k27-autopilot/pack-spec.json) with Auto-Green, Lockdown Defender and Dribble Moves individually unavailable. Define which passive features need a model, an observation provider or an active movement service. Keep passive features independent of controller activation.
- [ ] Verify shared pose and object assets by pinned hash, including offline standalone imports, absent weights, corrupt downloads and removing one consumer while another remains. Distinguish sharing model files from sharing inference. Count worker instances and per-frame calls under concurrent subscribers.
- [ ] Verify install, upgrade, rollback and removal preserve existing profile links, calibrated regions, model pins and user data. Revoke camera, microphone and wearable access on unload. Ensure an updated provider cannot resume control without the appropriate permission.
- [ ] Keep training and remote compute optional. Test local inference without Workshop or Colab. Require explicit dataset review, destination, cost and consent before any remote training. Exclude raw voiceprints, private chat, camera footage and sensor traces from routine package diagnostics.

### Phases 4–8 · Live and replay behavior

- [ ] Use the existing guide contract where applicable. Compare manual MeasureGuides output with shared IVisionGuideSession analysis during automation. Preserve frame dimensions, normalized coordinates, timestamps and estimated state. Supply equivalent semantic observations for nonvisual outputs.
- [ ] In coordinated movement, resolve declared prerequisites after activation. Keep observation data separate from movement decisions. Reset trackers on ownership changes, honor physical override and test lost tracking, conflicting stick ownership and cancellation without stuck triggers.
- [ ] For timing cues, distinguish frame timestamps, button timestamps and delivery time. Contract 33 forecasts already incorporate stream delay. Test variable delay, jitter, duplicate frames and reconnects to prevent double compensation, late release cues and repeated countdown events.
- [ ] Use [shot history](../../../plugins/nba2k27/nba2k27-auto-green/docs/shot-history.md) and Autopilot history as references for optional event storage. Keep attempt and review records distinct from live cues. Test schema evolution, filtering, deletion and replay without reissuing controller actions or outgoing chat.
- [ ] Replay camera cuts, substitutions, possession turnovers, unknown assignments and hidden scoreboards. Verify narrator, spatial and haptic outputs agree on the same observation and withdraw uncertain guidance. Test unavailable map data and walking-to-driving transitions separately.
- [ ] Test cue priority when navigation, captions, team communication and warnings overlap. Allow per-channel muting, repeat and interruption. Confirm that disabling one provider leaves the others operational and that no private announcement reaches game chat.
- [ ] For experimental devices, record calibration drift across sessions, false activations at rest, participant-defined stop conditions and fallback access after sensor loss. Advance only after comparison against that participant's preferred existing control method.
