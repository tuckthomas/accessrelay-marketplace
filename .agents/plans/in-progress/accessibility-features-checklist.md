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
