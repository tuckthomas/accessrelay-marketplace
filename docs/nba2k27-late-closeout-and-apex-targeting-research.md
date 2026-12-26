# NBA 2K27 Late Closeouts, Green-Window Collapse & Apex Targeting Research

**Date:** December 25, 2026  
**Scope:** Read-only code and diagnostic-recording analysis (no code modified)  
**Plugin analyzed:** `accessrelay.nba2k27` (`2.1.71.0`, `2560 × 1440` Curve Large meter)  
**Datasets:**
- Theater: `diagnostic-20261225-201151-0b993dbd` (20 completed rhythm shots) + `diagnostic-20261226-000928-a36ba96c` (24 completed rhythm shots) = **44 shots**
- Theater (earlier): `diagnostic-20261225-171306-28c5c8cc` (10 completed rhythm shots)
- Street Kings (offline/easy): `diagnostic-20261225-045013-36d4a3ac` (26 completed rhythm shots) + `diagnostic-20261225-174141-261603ee` (41 completed rhythm shots)
- MyCourt: `diagnostic-20261225-225645-b0d4478d` (25 completed rhythm shots)

---

## 1. Executive Summary & Verdict

Both your **offline/easy-difficulty observation** and **ChatGPT Codex's 44-shot Theater findings** are **confirmed by the code and diagnostic recordings**, and they describe two halves of the same root behavior:

1. **Fill speed does NOT meaningfully collapse mid-shot on late closeouts.** Across all 44 completed Theater rhythm shots, `d(p^0.65)/dt` late-vs-early ratios stayed near `1.00` (Open median `0.994`, Contested median `1.037`, and all 5 collapsed-green shots between `0.962` and `1.056`). Moreover, the plugin had already committed the upstroke at `48–65%` fill (`126–191 ms` ahead of target) before the green window vanished at `75–85%` fill.
2. **Why offline/easy shots can stop at the beginning of the green bar and then miss on a contest:** Auto-OCR treats **any** `Excellent` grade as confirmation and freezes `CorrectionMs` at `DeltaMs = 0` — **even when the meter clearly stops 6–12+ px below the outer rim (`meterFinish = "short"`).** On wide green bars (easy offline difficulties, Wide Open shots, or after a large negative correction jump), the first `Excellent` locks timing onto the **early/bottom edge** of the green window instead of centering on the apex. When the next shot shrinks the green window via a contest, the exact same stopping height misses `Early`.
3. **The 11.97 px (`~12 px`) landmark offset matters for shot-speed variation, not as a fixed delay.** The predictor targets `Progress = 1.0`, which is geometrically **`11.97 px` (`0.07 × 171 px`) below the outer rim** at `1440p` (~30–32 ms at median speed). On converged sessions, `CorrectionMs` absorbs the *average* offset so `Excellent` shots already peak at `0.0–0.2 px` from the outer rim. Adding a blunt fixed positive delay would push already-rim-centered shots past the apex and **worsen Late misses**. However, because the unmodeled last `11.97 px` is traversed at each shot's actual fill speed, fast vs. slow shots accumulate a **~9.6 ms speed-dependent residual error** that a constant `CorrectionMs` cannot remove.

---

## 2. Independent Verification of Codex's 44 Completed Theater Rhythm Shots

Dataset: `diagnostic-20261225-201151-0b993dbd` (`n = 20`) and `diagnostic-20261226-000928-a36ba96c` (`n = 24`), totaling **44 completed rhythm shots** at `2560 × 1440`.

### 2.1 The 5 Shots Where Visible Green Collapsed by 72–88% Fill

Counting green pixels (configured `Hue(80, 210, 95) ± 30°`, `max ≥ 100`, `chroma ≥ 40`) in the top 35% of the tracked meter bounding box across three progress bands (`12–42%`, `50–65%`, `72–88%`) found **5 shots** where an initially large visible green window (`>190 px`) dropped by `>60%` and fell below `15 px` by `72–88%` fill. **All 5 were graded Early or Late:**

| Session / Shot | Coverage | Grade | `meterFinish` | `closestPx` | `stoppedPx` | Green px (`early → mid → 72–88%`) | Opening `greenRatio` | `corr` (ms) | Late/Early `d(p^0.65)/dt` | Upstroke Committed |
| --- | --- | --- | --- | ---: | ---: | --- | ---: | ---: | ---: | --- |
| `201151 / shot-00015` | Heavy Contest | `early` | `short` | 4.6 | 6.1 | `207.5 → 110 → 0` | `0.446` (Visible) | `-15.5625` | `0.966` | `p = 0.609` (`tau = 136.9 ms`) |
| `201151 / shot-00022` | Heavy Contest | `early` | `short` | 11.1 | 11.3 | `196 → 64 → 10` (min `8`) | `0.410` (Visible) | `-61.5625` | `0.985` | `p = 0.482` (`tau = 190.6 ms`) |
| `201151 / shot-00029` | Solid Contest | `early` | `short` | 5.9 | 6.0 | `228 → 227.5 → 4` | `0.463` (Visible) | `-37.5625` | `1.056` | *(committed prior to saturation)* |
| `000928 / shot-00002` | Solid Contest | `late` | `None` | — | — | `194 → 200.5 → 5` (min `1`) | `0.416` (Visible) | `-21.1875` | `1.010` | `p = 0.647` (`tau = 126.0 ms`) |
| `000928 / shot-00018` | Solid Contest | `late` | `unresolved` | 0.04 | 6.3 | `283.5 → 196.5 → 0` | `0.667` (Visible) | `-21.1875` | `0.962` | `p = 0.635` (`tau = 130.9 ms`) |

> **Note:** One additional shot (`201151 / shot-00016`, `Open`, `late`) started with a very small green window (`32 px → 20 px → 14 px`, opening `greenRatio = 0.085`), so it was already minimal near the opening rather than a large late-closeout collapse.

### 2.2 Fill Velocity Stays Nearly Constant During Closeouts

Measuring the normalized transform velocity `d(p^0.65)/dt` between early (`15–50%` fill) and late (`55–90%` fill) segments across all 44 shots confirms that NBA 2K27 does **not** dramatically speed up or slow down the fill curve during these closeouts:

- **Open shots (`Wide Open`, `Open`, `Semi Open`, `n = 35`):** median late/early ratio = **`0.994`** (`p10 = 0.944`, `p90 = 1.056`).
- **Contested shots (`n = 9`):** median late/early ratio = **`1.037`** (`min = 0.962`, `max = 1.174`).
- **All 5 collapsed-green shots:** ratio between **`0.962` and `1.056`**.

### 2.3 Opening-Only Green Classification Cannot Catch Mid-Shot Closeouts

In `plugins/nba2k27-auto-green/src/NbaShotTiming.cs:260-285` (`ObserveGreen`) and `NbaMeterPredictor.cs:367-377`, the plugin measures cap color on only the **first 3 frames after `Progress ≥ 0.08`**, locking `GreenEvidence` for the rest of the shot. All 5 collapsed-green shots opened with `greenRatio` between `0.410` and `0.667` (far above `GreenThreshold = 15 / (23 × 21) ≈ 0.031`), so all 5 were classified `Visible`.

Importantly, simply re-sampling green at `75–85%` fill **cannot save the current shot** either: by `75%` fill, the right-stick upstroke was already committed and in flight (`126–191 ms` earlier, at `48–65%` fill). That is consistent with `201151 / shot-00015` and `shot-00022` already displaying `"Tracking the rising meter during the upstroke."` / `"Meter fill saturated after the timing anchor; finishing the committed stroke."` throughout `65–90%` fill.

---

## 3. The 12-Pixel Landmark Math & Why a Fixed Delay Worsens Late Shots

### 3.1 Exact Code Definition of `Progress = 1.0`

From the plugin source:

- `plugins/nba2k27-auto-green/src/NbaMeterGeometry.cs:7`:
  ```csharp
  internal const double CurveSpan1440 = 171;
  ```
- `plugins/nba2k27-auto-green/src/NbaMeterShell.cs:13`:
  ```csharp
  internal double Progress => Math.Clamp(((Foot - LeadingEdge) / Span - .01) / .92, 0, 1);
  ```
- `plugins/nba2k27-auto-green/src/NbaMeterEndpoint.cs:265`:
  > *"The timing model's target is a prediction landmark, not the outside edge of the meter."*
- `AccessRelayStudio-Source/src/AccessRelayStudio/Core/ControllerOutputArbiter.cs:962`:
  ```csharp
  double waitMs = prediction.TimeToReleaseMs - VideoDelayMs
      - age - _settings.EstimatedInputDelayMs + _settings.CorrectionMs;
  ```

Solving `Progress = 1.0`:

```
((Foot - LeadingEdge) / Span - 0.01) / 0.92 = 1.0
(Foot - LeadingEdge) / Span                 = 0.93
LeadingEdge - Rim = (1.00 - 0.93) * Span    = 0.07 * 171 px = 11.97 px
```

At `2560 × 1440`, the plugin's `targetProgress = 1.0` sits **`11.97 px` (~12 px) below the outer rim**. At typical recorded fill speeds (`0.37–0.40 px/ms`), `11.97 px` corresponds to **`~30–32 ms`** of remaining travel.

### 3.2 Why a Fixed Positive Delay Worsens Late Shots

When `CorrectionMs` is already tuned, it compensates for the *average* of (`VideoDelayMs + EstimatedInputDelayMs − travel across the final 11.97 px`). In converged sessions, the meter is **already reaching the outer rim** on `Excellent` shots:

| Session | Completed Rhythm Shots | Grades (`Excellent / Early / Late`) | `Excellent` `closestToTopPx` (p50) | `Excellent` `stoppedFromTopPx` (p50) |
| --- | ---: | --- | ---: | ---: |
| `theater-0009` | 24 | **20 / 0 / 4** | **0.2 px** | **1.3 px** |
| `street-kings-1741` | 41 | **32 / 0 / 9** | **0.0 px** | **0.8 px** |
| `theater-1713` | 10 | **5 / 3 / 2** | **0.0 px** | **2.3 px** |

In both `theater-0009` (`0 Early, 4 Late`) and `street-kings-1741` (`0 Early, 9 Late`), **every single miss was already Late**, and `Excellent` shots peaked at `0.0–0.2 px` from the rim. Adding a fixed positive delay (`+X ms`) shifts every shot later — directly increasing Late misses on shots whose rim distance is already near `0 px`.

### 3.3 The Real Cost of the 12-Pixel Gap: Speed-Dependent Residual Error

Even though a constant `CorrectionMs` removes the *mean* `11.97 px` travel time, it **cannot** remove how that travel time changes with shot speed. Across observed Theater fill speeds (`0.32` to `0.43 px/ms`):

- At `0.32 px/ms` (slower shot): `11.97 / 0.32 = 37.4 ms` (**`+5.5 ms` slower / later arrival** relative to `0.375 px/ms` → misses `Early` when window is tight).
- At `0.375 px/ms` (median): `11.97 / 0.375 = 31.9 ms`.
- At `0.43 px/ms` (faster shot): `11.97 / 0.43 = 27.8 ms` (**`−4.1 ms` faster / earlier arrival** relative to `0.375 px/ms` → misses `Late` when window is tight).

That is a **`9.6 ms` peak-to-peak timing spread** built directly into stopping the forecast `11.97 px` short of the outer rim. Notice how this aligns with the recorded `Early`/`Late` mix when the green window collapses: slow shots tend to fall short (`Early`), fast shots tend to overshoot (`Late`).

---

## 4. Why Offline (MyCareer / Easy) Stops Near the Beginning of the Green Bar — And Then Misses on Contest

Your intuition from offline play is **100% backed by both the code and the logs**.

### 4.1 Code Cause: `Excellent` Always Freezes `CorrectionMs`

In `plugins/nba2k27-auto-green/src/ShotFeedbackAnalysis.cs:155-158` and `NbaLiveTiming.cs:217-226`:

- Any `Excellent` grade immediately returns `DeltaMs = 0` with `"Excellent timing confirmed; correction unchanged."` and resets the miss streak.
- `closestToTopPx` and `meterFinish == "short"` are **logged**, **not** used to nudge timing upward toward the apex while shots are still grading `Excellent`.

Therefore, if a wide green bar accepts anything from `0 px` to `12+ px` below the rim, an operating point anywhere inside that band stays frozen wherever it happened to land — even right on the **early/bottom edge**.

### 4.2 Cross-Session Evidence of Short `Excellent`s

| Session | `Excellent` `closestPx` (p25 / p50 / p75 / max) | `Excellent` `stoppedPx` (p25 / p50 / p75 / max) | `Excellent`s Stopping `≥ 3.0 px` Short |
| --- | --- | --- | ---: |
| `street-kings-0450` (offline, `n=13`) | `0.0 / 0.9 / 6.0 / 9.2 px` | `0.5 / 3.3 / 7.0 / 13.1 px` | **5** (up to **9.2 px** short!) |
| `street-kings-1741` (offline, `n=31`) | `0.0 / 0.0 / 0.9 / 3.3 px` | `0.5 / 0.8 / 3.7 / 6.7 px` | **4** (3.1–3.3 px short) |
| `mycourt-2256` (`n=19`) | `0.0 / 0.3 / 0.7 / 3.9 px` | `0.9 / 4.6 / 5.2 / 9.0 px` | **1** (`3.9 px` short) |
| `theater-1713` (`n=5`) | `0.0 / 0.0 / 0.6 / 0.8 px` | `0.4 / 2.3 / 5.1 / 5.2 px` | **0** |
| `theater-2011` (`n=10`) | `0.0 / 0.7 / 2.7 / 10.6 px` | `2.3 / 3.3 / 8.4 / 11.1 px` | **2** (**10.6 px** & **8.7 px** short!) |
| `theater-0009` (`n=20`) | `0.0 / 0.2 / 0.9 / 3.5 px` | `0.5 / 1.3 / 4.8 / 5.4 px` | **2** (3.2–3.5 px short) |

Representative offline examples in `street-kings-0450` (all `Wide Open`, all frozen with `deltaMs = 0`):
- `shot-00002`: `closestPx = 9.2 px`, `stoppedPx = 13.1 px` (`corr = -55.125 ms`) — held unchanged.
- `shot-00004`: `closestPx = 6.4 px`, `stoppedPx = 7.0 px`, `meterFinish = short` (`corr = -47.125 ms`) — held unchanged.
- `shot-00018`: `closestPx = 6.6 px`, `stoppedPx = 6.9 px`, `meterFinish = short` (`corr = -33.125 ms`) — held unchanged.

### 4.3 Textbook Mid-Session Sequence (`theater-201151`, shots 20–23)

This single 4-shot sequence demonstrates the entire mechanism end-to-end:

1. **`shot-20` (`Wide Open`, `late`, `stoppedPx = 27.1 px`):** Large single-shot correction jumped **`−48.0 ms`** (`-13.5625 → -61.5625 ms`).
2. **`shot-21` (`Wide Open`, `-61.5625 ms`):** Fill stopped **`10.6 px` short** (`stoppedPx = 11.1 px`, `meterFinish = short`). Because the Wide Open green bar was large enough to cover `10.6 px` short, 2K graded it **`Excellent`**. Auto-OCR froze at `-61.5625 ms` (`deltaMs = 0`).
3. **`shot-22` (`Heavy Contest`, `-61.5625 ms`):** Fill stopped **`11.1 px` short** (`stoppedPx = 11.3 px` — **within `0.5 px` of `shot-21`!**). Because the Heavy Contest shrank the green window, the exact same release missed **`Early`**.
4. **`shot-23` (`Wide Open`, `-53.5625 ms`):** Fill still stopped **`8.7 px` short** (`meterFinish = short`) → graded `Excellent` → frozen again.

---

## 5. Why Rim-Centered Shots Still Miss Occasionally on Tight Contests

Even when the meter is properly centered (`closestPx ≈ 0.0–0.2 px`, as in `theater-0009` and `street-kings-1741`), a late closeout compresses the green window to only a few milliseconds (or closes it entirely). At that margin:
- The `~9.6 ms` speed-dependent residual from targeting `11.97 px` below the rim,
- `±1–3 ms` frame-cadence / network / decoder jitter, and
- Any enabled humanization jitter (`timingJitterMs = 0.75–1.0 ms` in `theater-1713` and `theater-0009`)
are enough to turn a rim-centered shot into a narrow `Early` or `Late` miss.

Also note one small extra noise source visible in `theater-2011`: `shot-00019` (`plain TIMING`, `late`), `shot-00015`, `shot-00022`, and `shot-00029` had **mixed** `Rhythm` and `Timing` feedback or fast-tempo variance (`tempo = fast`), which can further tighten or distort the effective timing window.

---

## 6. Non-Invasive Future Design Options (No Code Changed)

1. **Option A — Apex-centering nudge on repeated short `Excellent`s:**  
   When **2+ consecutive uncontested `Excellent`s** cleanly settle `meterFinish = "short"` with `closestToTopPx ≥ 3–4 px`, apply a small damped positive trim (e.g., `25–50%` of the measured shortfall toward `~0.5–1.0 px` below the rim) instead of freezing `CorrectionMs` on the early edge of a wide green bar. Stop nudging once `closestToTopPx` sits near the rim (so converged sessions like `theater-0009` are untouched).
2. **Option B — Forecast directly to the `0 px` outer rim (`1.00 × Span`):**  
   Move the forecast landmark from `0.93 × Span` (`11.97 px` short) to `1.00 × Span` (outer rim), paired with a one-time baseline offset migration (`~+30 ms`) or fresh calibration. This makes each shot's measured fill speed automatically scale the final `11.97 px`, removing the **`~9.6 ms` slow-vs-fast residual spread**.
3. **Option C — Guard large single-shot negative jumps:**  
   Clamp or dampen aggressive negative swings (like `shot-20`'s `−48 ms` jump when `stoppedPx` spiked to `27.1 px`) when recent shots were near-rim `Excellent`s, preventing one anomalous bounce/overshoot from dumping timing onto the early edge of the green window.

---

## 7. Appendix — `"Video decoding paused..."` Notification from Your 5:56 PM Session

In `diagnostic-20261225-225645-b0d4478d` (`mycourt`), the notification you saw was:

> `"Video decoding paused for at least 100 ms. Automatic tuning is paused."`  
> *(source: `AccessRelayStudio-Source/src/AccessRelayStudio/Core/StreamTelemetry.cs:106`)*

- **This did NOT cancel your recording or drop frames.** All **30 clips** saved cleanly with the new pre-decode `H264 source` recorder: `copyMs = 0.000 ms` across **5,630 frames**, `0` skipped frames, and `processingMs` p50/p95 `1.28 / 7.25 ms`.
- It is our Stage 1 Priority 6 stream-health gate working as designed: `XboxRemotePlay.log` recorded **3 real `>100 ms` decode gaps** during that session:
  - `17:56:45.992`: **`146.57 ms`** (`no loss/late observed`, right at session start)
  - `17:56:59.989`: **`123.30 ms`** (`no loss/late observed`, during `shot-00003`)
  - `17:58:46.988`: **`137.22 ms`** (`loss/late observed`, during `shot-00026`/`shot-00027`)
- Because those pauses lasted `>100 ms`, `StreamTelemetryWindow.Assess` properly paused automatic tuning on those shots rather than letting a network/decoder freeze corrupt `CorrectionMs`.
