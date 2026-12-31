# AccessRelay Marketplace — UI accessibility and ADA compliance review

Planning only · 2026-12-31 · All work remains open.

Related plans · [Other workstream](accessibility-features-checklist.md) · [Studio counterpart](https://github.com/tuckthomas/accessrelay-studio/blob/main/.agents/plans/in-progress/ui-accessibility-ada-checklist.md)

Phase 1 covers every add-on, workspace extension, theme and authoring template. Studio owns the shared controls, native shell, general audit skill and host test harness.

## Baseline and ownership

- [ ] Inventory catalog entries, themes and unpublished plugin UIs. Cover Auto-Green, Autopilot, Lockdown Defender, Dribble Moves, Deadeye, Legwork, Development Workshop, YouTube audio and Google Colab configuration where present.
- [ ] Exercise discovery, prerequisites, install, update, configuration, enable, disable, removal and failure recovery in Studio. Route host defects to Studio and content defects to the package owner.
- [ ] Review `plugins/nba2k27/nba2k27-autopilot/ui/CourtOverlay.tsx`. Supplement generic SVG names with equivalent player, ball, court position and change information. Provide an on-demand summary and configurable announcements without reading every frame.
- [ ] Verify roving focus and panel associations in `GameModeTabs.tsx`. Test clip review, charts, meters, diagnostics, overlays and training progress with text or table equivalents and nonvisual controls.
- [ ] Check model downloads, account connections, long-running jobs, cancellation, retries and permission prompts for accessible progress, recovery and privacy.

## Standards and evidence

- [ ] Inventory user journeys, assign a reviewer and map applicable [WCAG 2.2 A and AA criteria](https://www.w3.org/TR/WCAG22/) to each surface. Apply [WCAG2ICT](https://www.w3.org/TR/wcag2ict/) to desktop behavior and the [Xbox Accessibility Guidelines](https://learn.microsoft.com/gaming/accessibility/guidelines) to gaming workflows.
- [ ] Review ADA applicability by product, distribution channel and customer with qualified counsel. Track Section 508 and EN 301 549 separately for procurement and applicable markets. Document scope and rationale for exclusions.
- [ ] Record criterion, version, environment, reproduction steps, expected and observed behavior, user impact, owner, fix, retest and residual barriers. Distinguish automated, manual, assistive technology and player evidence. Reserve legal conclusions for qualified review.

## Interaction checklist for every surface

- [ ] Complete each journey independently by keyboard, controller and single switch. Repeat with two switches. Provide alternatives to dragging, hover, timed responses, simultaneous presses and precision pointing.
- [ ] Verify names, roles, values, descriptions, landmarks, headings, grouping, selected states, tooltip access, instructions and error recovery with Narrator and NVDA.
- [ ] Check logical focus order, visible unobscured focus, dialog containment, Escape, focus restoration, tab navigation, scan order and absence of keyboard traps. Keep Stop All reachable during failures.
- [ ] Announce meaningful status changes once. Suppress repeated telemetry, avoid duplicate narration and prevent focus theft or layout shifts during updates.
- [ ] Check light, dark, custom and forced colors. Require text contrast of 4.5:1 for ordinary text and 3:1 for large text, with 3:1 for applicable non-text indicators. Pair color with text, shape or sound.
- [ ] Check 200% text enlargement, Windows scaling, narrow layouts and applicable 320 CSS pixel reflow. Verify minimum 24 × 24 CSS pixel targets or documented WCAG exceptions. Test reduced motion, flashing, pause and timeout controls.
- [ ] Test with disabled players using their own devices. Record blocked tasks separately from usability friction and verify corrections on the affected setup.

## Authoring and publication controls

- [ ] Adopt Studio's accessibility skill and evidence format in the plugin authoring guide, `skills/create-vision-plugin/SKILL.md` and vision template. Evaluate Community Access and Microsoft HVE reviews against representative packages.
- [ ] Enforce `GameUiHost.apiVersion === 1`, Studio's single React instance, shared primitives, token colors, minimum 14px fonts and `ui/pluginStyles.ts`. Retain package guardrails against raw interactive elements and clickable containers.
- [ ] Extend package Vitest guardrails with accessible queries, state changes and keyboard tests. Use axe-core and Playwright in the host harness across default, custom, forced-color, narrow and scaled layouts.
- [ ] Define `audit-themes.mjs` to check every foreground/background pair including hover, focus, disabled and selected states. Flag applicable contrast failures and review screenshots against host tokens.
- [ ] Define `audit-plugins.mjs` to enumerate packages, mount representative fixtures, check shared UI contracts and surface unresolved manual criteria. Include third-party submissions.
- [ ] Test integrated packages with FlaUI, NVDA, Narrator, controllers and physical switches. Confirm unload, crash and update return focus to Studio without losing Stop All.
- [ ] Plan GitHub Actions reports per package and theme. Block new accessibility regressions, track exceptions with owner and expiry, and require manual evidence for critical workflows.
- [ ] For future UI changes, follow the repository sequence of UI build, Vitest, package generation and catalog validation. Tie audit evidence to the tested package version and hash. Verify published accessibility descriptions match tested capabilities.

## Package-specific acceptance matrix

Baseline [Marketplace 4df56a7](https://github.com/tuckthomas/accessrelay-marketplace/tree/4df56a71923717f9a7a6268bcd5bf017ad50cd66). The [catalog](../../../catalog.json) contains nine packages, seven with a UI entry and two hosted through other surfaces. Discover future entries dynamically. Treat these as test scenarios pending runtime verification.

- [ ] **Development Workshop** — Exercise sidebar entry, tab changes, local model loading, project path entry, provider switching, job cancellation and focus return. Check editing without a pointer, keyboard escape from editors and readable logs that preserve the user's position.
- [ ] **Google Colab** — Its AI provider has no independent UI entry. Exercise [ColabProviderPanel](../../../plugins/studio/development-workshop/ui/ColabProviderPanel.tsx) in Workshop. Test browser sign-in and return, refresh, budget information, disabled reasons, start, stop, pending cleanup and error recovery without issuing live paid jobs.
- [ ] **YouTube audio** — Its audio source has no independent UI entry. Test through Voice and Soundboard with fixtures for paste, invalid URL, first-use dependency downloads, progress, failure, cancellation and retry. Ensure private source URLs are excluded from announcements and reports.
- [ ] **Auto-Green** — In [clip review](../../../plugins/nba2k27/nba2k27-auto-green/ui/ClipReviewPanel.tsx), compare the zero-based slider with one-based frame labels. Verify previous and next boundaries, region changes, loading errors and a text equivalent of the relevant observation beyond region and frame number.
- [ ] **Lockdown Defender** — In [replay review](../../../plugins/nba2k27/nba2k27-lockdown-defender/ui/VisionWorkspace.tsx), load valid, empty and invalid JSON. Check scan time, index, status, both distances and the direction to the suggested position without the court graphic. Verify rapid stepping never announces a stale scan.
- [ ] **Autopilot and Dribble Moves** — Exercise arrow wrapping, Home, End, selection and locked mode changes in GameModeTabs. Verify each logo tab has a stable textual name. Confirm hidden Moves and Quick Stops controls leave the scan sequence and focus returns after a mode change.
- [ ] **Deadeye and Legwork** — Compare Field-derived slider names with explicit labels in the rendered accessibility tree. Verify percentage units, steps, bounds, shots per target, busy states, disabled explanations and focus after re-enabling. Test keyboard and switch adjustment without starting gameplay.
- [ ] **Sauron and future themes** — Resolve [theme overrides](../../../themes/sauron/theme.json) against the declared base, composite translucent colors on each rendered surface and check charts, overlays, focus rings and selected controls. Verify uninstall and forced-color behavior. Keep theme discovery separate from plugin discovery.
- [ ] **Notifications and guides** — Test keyed replacement, withdrawal, page navigation from the bell, accessible alternatives for transient player messages and focus restoration. Confirm guide toggles in the player and workspace agree without activating controller output.
- [ ] **Coverage accounting** — Classify each artifact as standalone UI, hosted provider or theme. Fail on an unclassified or untested entry. Supplement source-pattern guardrails with rendered tests of the packaged UI using Studio's actual shared components. Keep catalog integrity checks separate from executable interaction tests.
