use super::decision::{
    Calibrator, Decision, backup_ok, can_adjust, completed, grade_name, held, no_meter,
};
use super::*;
use crate::profiles::notice_enabled;
fn copy(out: &mut Value, source: &Value, fields: &str) {
    for field in fields.split_whitespace() {
        out[field] = source[field].clone();
    }
}
fn venue(mode: &str) -> (&str, Option<i32>) {
    for venue in ["theater", "proving-grounds", "park"] {
        if mode == venue {
            return (venue, Some(1));
        }
        if mode.starts_with(venue) {
            if mode.ends_with("-2v2") {
                return (venue, Some(2));
            }
            if mode.ends_with("-3v3") {
                return (venue, Some(3));
            }
        }
    }
    (mode, None)
}
fn from_press(r: &Value, key: &str, hz: f64) -> Option<f64> {
    let press = r["triggerSample"]["timestamp"].as_i64()?;
    let time = r[key].as_i64()?;
    (key == "forecastTargetTimestamp"
        || time > press
        || key == "actualStartedTimestamp" && time == press)
        .then(|| ms(press, time, hz))
}
fn notice_grade(grade: &str, f: &Value) -> String {
    let w = n(f, "capWidthPx");
    let Some(z) = f["stoppedPx"].as_f64().filter(|z| *z >= 0.0) else {
        return grade.to_string();
    };
    if b(f, "inferredCap") || b(f, "conflicting") || w < 5.0 || i(f, "samples") < 6 {
        return grade.to_string();
    }
    if b(f, "verifiedTop") {
        format!("{grade}, at the top")
    } else {
        let pixels = num((z * 10.0).round_ties_even() / 10.0);
        format!("{grade}, settled {pixels} px below the top")
    }
}
impl Decision {
    pub fn notify(&self, init: &Value, applied: f64, status: &str) -> Value {
        let p = &self.p;
        let r = &p["receipt"];
        let prefs = init
            .get("shotNotices")
            .unwrap_or(&init["profile"]["shotNotices"]);
        if self.manual || !b(p, "current") || !notice_enabled(prefs, "enabled") {
            return Value::Null;
        }
        if !completed(r) {
            if !notice_enabled(prefs, "cancelled") {
                return Value::Null;
            }
            let detail = s(r, "cancellationReason").trim();
            return json!(if no_meter(detail) {
                format!("{detail} No stroke started.")
            } else if detail.is_empty() {
                "Shot cancelled before release.".to_string()
            } else {
                format!("Shot cancelled. {detail}")
            });
        }
        let grade = s(&p["result"], "timing");
        let Some(name) = grade_name(grade) else {
            if b(p, "assignedTrigger") && notice_enabled(prefs, "ungraded") {
                return json!("Shot finished without a confirmed grade. Timing unchanged.");
            }
            return Value::Null;
        };
        if !p["disposition"].is_null() {
            return Value::Null;
        }
        let backup = b(r, "usedTimingBackup");
        let current = n(p, "currentCorrectionMs");
        let problem = status != self.message;
        let tempo = self.proposed_tempo.filter(|_| !problem && !backup);
        let changed = tempo.is_some()
            || if backup {
                self.backup_delta != 0.0
            } else {
                applied != current
            };
        let key = match (grade == "excellent", changed) {
            (true, true) => "excellentAdjusted",
            (true, false) => "excellentHeld",
            (false, true) => "missAdjusted",
            (false, false) => "missHeld",
        };
        if !notice_enabled(prefs, key) {
            return Value::Null;
        }
        let lead = notice_grade(name, &self.finish);
        let mut detail = if problem || backup {
            status.to_string()
        } else if applied != current {
            format!(
                "Timing {} ms {} ({} to {} ms).",
                num((applied - current).abs()),
                if applied > current {
                    "later"
                } else {
                    "earlier"
                },
                signed(current),
                signed(applied)
            )
        } else if !self.auto {
            format!("Auto-tuning is off. {}", held(applied))
        } else {
            self.blocked
                .as_deref()
                .or(self.held.as_deref())
                .unwrap_or(status)
                .to_string()
        };
        if !problem && !backup {
            if matches!(self.step.method, Some("grade" | "conservative")) && applied != current {
                detail.push_str(" Small adjustment for uncertain fill.");
            }
            if let Some(next) = tempo {
                let old = n(&p["settings"], "tempoCorrectionMs");
                detail.push_str(&format!(" Tempo {} to {} ms.", signed(old), signed(next)));
            }
        }
        json!(format!("{lead}. {detail}"))
    }

    pub fn describe(
        &mut self,
        model: &mut Calibrator,
        init: &Value,
        applied: f64,
        status: &str,
    ) -> Value {
        if let Some(entry) = &self.entry {
            return entry.clone();
        }
        model.applied(self, applied);
        let hz = tick_freq(init);
        let p = &self.p;
        let r = &p["receipt"];
        let result = &p["result"];
        let f = &self.finish;
        let opening = &self.opening;
        let shell = &f["strokeShell"];
        let previous = n(p, "currentCorrectionMs");
        let prev_tempo = n(&p["settings"], "tempoCorrectionMs");
        let requested = self.proposed.is_some() || self.proposed_tempo.is_some();
        let outcome = requested.then_some(if status == self.message {
            "persisted"
        } else if status.starts_with(&self.message) {
            "saveFailed"
        } else {
            "rejected"
        });
        let next_tempo = self
            .proposed_tempo
            .filter(|_| outcome != Some("rejected"))
            .unwrap_or(prev_tempo);
        let backup = b(r, "usedTimingBackup");
        let timing = result["timing"].as_str().unwrap_or("none");
        let kind = result["shotType"].as_str().unwrap_or("unrecognized");
        let (venue, size) = venue(&self.mode);
        let current = completed(r)
            && b(r, "eligibleForFeedback")
            && b(&r["streamTelemetry"], "canAdapt")
            && !backup
            && !b(r, "usedCaptureGapTiming");
        let eligible = !self.manual
            && self.blocked.is_none()
            && p["disposition"].is_null()
            && kind != "unrecognized"
            && self.effective != "unresolved"
            && current;
        let pose_verified = eligible
            && kind == "rhythm"
            && !self.clamped
            && !b(opening, "postFade")
            && b(&opening["gather"], "reliable")
            && can_adjust(p)
            && i(f, "samples") >= 6
            && grade_name(&self.effective).is_some();
        let at = time::OffsetDateTime::now_utc()
            .format(&time::format_description::well_known::Rfc3339)
            .unwrap_or_default();
        let grade = |dir: i32| match dir.cmp(&0) {
            std::cmp::Ordering::Less => Some("late"),
            std::cmp::Ordering::Greater => Some("early"),
            _ => None,
        };
        let run = if self.proposed.unwrap_or(previous) == applied {
            self.streak
        } else {
            0
        };
        let pending = if run.abs() < self.required { run } else { 0 };
        let trigger = &r["triggerSample"];
        let moving = opening["moving"].as_bool().unwrap_or_else(|| {
            let x = n(trigger, "composedLeftX");
            let y = n(trigger, "composedLeftY");
            x * x + y * y >= 16384.0 * 16384.0
        });
        let group = opening["forecastGroup"].as_str().unwrap_or(if moving {
            "moving"
        } else {
            "stationary"
        });
        let green = match opening["greenEvidence"].as_i64() {
            Some(0) => json!("Unknown"),
            Some(1) => json!("Minimal"),
            Some(2) => json!("Ambiguous"),
            Some(3) => json!("Visible"),
            _ => opening["greenEvidence"].clone(),
        };
        let context = [
            Some(kind),
            result["distance"].as_str(),
            result["coverage"].as_str(),
        ]
        .into_iter()
        .flatten()
        .collect::<Vec<_>>()
        .join(" / ");
        let curve = match r["appliedCurve"].as_i64() {
            Some(0) => "linear",
            Some(1) => "smoothstep",
            Some(2) => "cubicEaseInOut",
            Some(3) => "cubicBezier",
            Some(4) => "smootherstep",
            _ => s(r, "appliedCurve"),
        };
        let mut out = json!({
            "timestampUtc":at,"gameMode":self.mode,"venue":venue,"teamSize":size,"contested":b(&opening["gather"],"contest"),
            "actualReleaseFromPressMs":from_press(r,"actualAnchorTimestamp",hz),"autoTuneEnabled":self.auto,"manualReview":self.manual,
            "profileId":s(p,"profileId"),"profileName":s(p,"profileName"),"receiptId":r["id"],"shotType":kind,"timing":timing,
            "normalTiming":{"correctionMs":applied,"pendingDirection":grade(pending),"pendingCount":pending.abs(),"requiredCount":self.required,
                "consecutiveMisses":run.abs(),"missDirection":grade(run)},
            "tempo":result["tempo"].as_str().unwrap_or("none"),"rawText":s(result,"rawText"),"effectiveTiming":self.effective,
            "meterFinish":f["measuredPosition"],"ribbonFinish":f["position"],"closestToTopPx":f["closestPx"],"stoppedFromTopPx":f["stoppedPx"],
            "meterCapWidthPx":f["capWidthPx"],"meterSamples":f["samples"],"inferredMeterCap":f["inferredCap"],"backupAdjustmentMs":self.backup_adjust,
            "backupDeltaMs":self.backup_delta,"fillTrajectory":f["fill"],"fillTurn":f["turn"],"anchorFromHalfMs":f["anchorFromHalfMs"].as_f64().zip(r["anchorLatenessMs"].as_f64()).map(|(x,y)|x+y),
            "releaseResponse":self.response,"fillSpeedPxPerMs":f["fillSpeedPxPerMs"].as_f64().or_else(||f["approachSpeedPxPerMs"].as_f64()),
            "fillSpeedSource":if f["fillSpeedPxPerMs"].is_number(){Some("endpoint")}else if f["approachSpeedPxPerMs"].is_number(){Some("approach")}else{None},
            "adjustmentSpeedSource":self.step.calc.and_then(|m|m.source),"adjustmentMethod":self.step.method,"measuredShots":self.step.samples.gaps,
            "timedShots":self.step.samples.timed,"confirmedMagnitudeMs":self.step.magnitude,"fillErrorPx":self.step.calc.map(|m|m.gap),
            "fillTravelMs":self.step.calc.and_then(|m|m.travel),"calculatedFillDeltaMs":self.step.calc.map(|m|m.delta),"strokeProgress":shell["progress"],
            "savedCorrectionBeforeMs":self.saved,"sessionOffsetMs":n(r,"correctionMs")-self.saved,"verifiedTops":self.verified,"baselineFinishes":self.baselines,
            "bracketDecision":self.step.bracket,"timingSaveRequested":requested,"combinedCorrectionMs":(!backup).then(||n(r,"correctionMs")+n(r,"decoderRecoveryMs")-n(r,"streamDelayAdjustmentMs")),
            "forecastTargetFromPressMs":from_press(r,"forecastTargetTimestamp",hz),"strokeRimY":shell["rim"],"strokeFootY":shell["foot"],
            "strokeRailWidthPx":shell["width"],"strokeCurvature":shell["curvature"],"strokeFillY":shell["leadingEdge"],"strokeParkedLineY":shell["parkedLine"],
            "backupReason":self.backup["description"],"backupUncertaintyMs":self.backup["uncertaintyMs"],"backupUncertaintyLimitMs":self.backup["limitMs"],
            "backupOutputValidated":backup.then(||backup_ok(p)),"outcome":if completed(r){"completed"}else{"cancelled"},
            "actionCorrectionMs":r["correctionMs"],"actionTempoCorrectionMs":r["tempoCorrectionMs"],
            "timingGroup":group,"forecastGroup":group,"movingAtPress":opening["movingAtPress"].as_bool().unwrap_or(moving),
            "competitive":b(opening,"competitive"),"poseGroup":if b(opening,"postFade"){Value::Null}else{opening["variant"].clone()},
            "gatherPose":opening["gather"],"poseOptions":opening["pose"],"poseLabelVerified":pose_verified,
            "greenRatioSamples":arr(&opening["ratios"]),"greenRatioThreshold":15.0/483.0,"greenEvidence":green,"greenRatioMargin":opening["greenMargin"],
            "effectiveCorrectionMs":r["correctionMs"],"sharedDeltaMs":applied-previous,"feedbackEligible":eligible,"feedbackContext":context,
            "triggerToStrokeStartMs":from_press(r,"actualStartedTimestamp",hz),"effectiveTimingJitterMs":self.variation.timing,"effectiveTempoJitterMs":self.variation.tempo,
            "releaseShiftMs":self.variation.shift,"motionUncertaintyMs":self.variation.uncertainty,"appliedCurve":curve,
            "expectedPreAnchorMs":self.expected,"actualPreAnchorMs":self.actual,"strokeClamped":self.clamped,
            "adjusted":applied!=previous||next_tempo!=prev_tempo,"adjustedTiming":applied!=previous,"adjustedTempo":next_tempo!=prev_tempo,
            "previousCorrectionMs":previous,"nextCorrectionMs":applied,"deltaMs":applied-previous,"previousTempoCorrectionMs":prev_tempo,
            "nextTempoCorrectionMs":next_tempo,"tempoDeltaMs":next_tempo-prev_tempo,"proposedCorrectionMs":self.proposed,
            "proposedTempoCorrectionMs":self.proposed_tempo,"saveOutcome":outcome,"suggestedPracticeTempoMs":self.suggestion,"message":status
        });
        copy(
            &mut out,
            r,
            "sessionGeneration configurationKey runId shotToken decoderRecoveryMs streamDelayAdjustmentMs streamDelayChanging usedCaptureGapTiming usedTimingBackup cancellationReason actualStartedTimestamp actualAnchorTimestamp anchorLatenessMs eligibleForFeedback streamTelemetry triggerSample strokeDurationMs appliedTimingJitterMs appliedTempoJitterMs appliedAxisDrift appliedContextLoad isJitterOutlier",
        );
        copy(&mut out, p, "captureTicks disposition processingMs");
        copy(&mut out, result, "distance coverage");
        copy(
            &mut out,
            f,
            "fillRetreatPx retractionSpeedPxPerMs discontinuousRise peakSplitRows settledSolidRows capRetreat capContactSamples settledCapContacts settledNearRim closestFromAnchorMs whiteLineSamples firstWhiteLinePx lastWhiteLinePx closestWhiteLinePx whiteLineClosestMs",
        );
        copy(
            &mut out,
            opening,
            "leftTriggerHeld postFade movement greenRatio openingProgress",
        );
        self.entry = Some(out.clone());
        out
    }
}
