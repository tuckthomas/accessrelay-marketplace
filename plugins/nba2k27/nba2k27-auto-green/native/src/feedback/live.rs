//! Worker-local feedback state. Typed pixel and text views never outlive the call.
//! Only completed decisions produce a JSON document for Studio's history store.
use super::*;
use crate::live_v3 as v;
use ocr::Crop;

impl From<v::Region> for Crop {
    fn from(r: v::Region) -> Self {
        Self {
            l: r.left,
            t: r.top,
            w: r.width,
            h: r.height,
        }
    }
}
impl From<Crop> for v::Region {
    fn from(c: Crop) -> Self {
        Self {
            left: c.l,
            top: c.t,
            width: c.w,
            height: c.h,
        }
    }
}
pub(crate) struct LivePolicy {
    identity: Value,
    sequence: i64,
    fresh: Option<(i64, i64, Value)>,
    previous: Option<(i64, Value)>,
    open: Option<(i64, u64, bool)>,
}
impl LivePolicy {
    pub(crate) fn new(cfg: &Value) -> Result<Self, i32> {
        let id = &cfg["engine"];
        if s(id, "runId").is_empty()
            || s(id, "profileId") != s(cfg, "id")
            || !id["actionKey"].is_string()
            || s(id, "actionKey").chars().count() > 128
            || s(id, "runId").len() > 128
        {
            return Err(v::INVALID);
        }
        Ok(Self {
            identity: id.clone(),
            sequence: 0,
            fresh: None,
            previous: None,
            open: None,
        })
    }
    pub(crate) fn dispatch(
        &mut self,
        f: &mut Feedback,
        q: &v::PolicyInput,
        pixels: &[u8],
        lines: &[v::Line],
        out: &mut v::PolicyResult,
        record: &mut [u8],
    ) -> Result<(), i32> {
        if q.sequence <= self.sequence {
            return Err(v::STALE);
        }
        self.sequence = q.sequence;
        match q.op {
            v::GRADE_CHANGE => {
                let update: Value = serde_json::from_slice(pixels).map_err(|_| v::INVALID)?;
                if self.open.is_some()
                    || ["profileId", "runId", "actionKey"]
                        .iter()
                        .any(|key| update[*key] != self.identity[*key])
                {
                    return Err(v::STALE);
                }
                let preferences = update
                    .get("pluginAssistance")
                    .filter(|x| x.is_object())
                    .ok_or(v::INVALID)?;
                let mut settings = f.init["settings"].clone();
                if !settings.is_object() {
                    return Err(v::INVALID);
                }
                settings["pluginAssistance"] = preferences.clone();
                f.call(
                    "change",
                    &json!({"settings":settings,"ticks":q.capture}),
                    None,
                )
                .map_err(|_| v::INVALID)?;
            }
            v::GRADE_RESET => {
                self.fresh = None;
                self.previous = None;
                self.open = None;
                f.hud = ocr::Hud::new(&f.init["settings"]["trainingCapture"]["feedbackRegion"]);
                f.monitor = environment::Monitor::new(&f.init, &f.shared);
                f.calibrator = Default::default();
                f.decisions.clear();
            }
            v::GRADE_SEARCH => {
                if !f.init["settings"]["pluginAssistance"].is_null() {
                    out.flags |= v::GRADING;
                }
                out.window_ms = 3000.;
                out.region = f
                    .hud
                    .region((q.elapsed_ms >= 0.).then_some(q.elapsed_ms))
                    .into();
            }
            v::GRADE_READ => {
                let (started, result, heading) =
                    f.hud.read(q.capture, q.cleared, q.region.into(), lines);
                if let Some(h) = heading {
                    out.flags |= v::HEADING;
                    out.heading = h.bounds;
                }
                self.fresh = None;
                if result.is_object() && started > 0 {
                    self.fresh = Some((q.token, q.capture, result));
                    out.flags |= v::RESULT;
                    out.started = started;
                }
            }
            v::ENV_SEARCH => {
                let info = f
                    .call("envInfo", &Value::Null, None)
                    .map_err(|_| v::FAULT)?;
                if b(&info, "usesTextRecognition") {
                    out.flags |= v::OCR_NEEDED;
                }
                out.interval_ms = n(&info, "checkIntervalMs");
                let area = f
                    .call("envSearch", &json!({"ticks":q.capture}), None)
                    .map_err(|_| v::FAULT)?;
                out.region = Crop::read(&area).into();
            }
            v::ENV_READ => {
                let frame = Frame::bgra(
                    q.width as usize,
                    q.height as usize,
                    q.width as usize * 4,
                    pixels,
                );
                if let Some(mode) =
                    f.monitor
                        .observe(q.capture, q.region.into(), Some(&frame), &f.shared, lines)
                {
                    out.control.put("detectedMode")?;
                    out.option.put(mode)?;
                    out.confirmations = 2;
                    out.flags |= v::ENV_CHANGE;
                }
            }
            v::STROKE_GRADE => {
                let (_, _, result) = self
                    .fresh
                    .take()
                    .filter(|(t, at, _)| *t == q.token && *at == q.capture)
                    .ok_or(v::STALE)?;
                let verdict = ocr::verdict(&result);
                out.message.put(s(&verdict, "label"))?;
                if b(&verdict, "accepted") {
                    out.flags |= v::STROKE_ACCEPTED;
                }
            }
            v::EVALUATE | v::REVIEW => {
                let manual = q.op == v::REVIEW;
                if self.open.is_some() {
                    return Err(v::STALE);
                }
                let result = if manual {
                    self.previous
                        .as_ref()
                        .filter(|(token, _)| *token == q.token)
                        .ok_or(v::STALE)?
                        .1
                        .clone()
                } else if q.flags & v::RECOGNIZED != 0 {
                    self.fresh
                        .take()
                        .filter(|(token, at, _)| *token == q.token && *at == q.capture)
                        .ok_or(v::STALE)?
                        .2
                } else {
                    Value::Null
                };
                if !manual && q.flags & v::COMPLETED != 0 {
                    self.previous = Some((q.token, result.clone()));
                }
                let context = self.context(f, q, result)?;
                let plan = f
                    .call(if manual { "review" } else { "evaluate" }, &context, None)
                    .map_err(|_| v::FAULT)?;
                out.decision = plan["id"].as_u64().ok_or(v::FAULT)?;
                if let Some(t) = plan["proposedCorrectionMs"].as_f64() {
                    out.timing_ms = t;
                    out.flags |= v::TIMING;
                }
                if let Some(t) = plan["proposedTempoCorrectionMs"].as_f64() {
                    out.tempo_ms = t;
                    out.flags |= v::TEMPO;
                }
                if b(&plan, "sessionOnly") {
                    out.flags |= v::SESSION_ONLY;
                }
                out.message.put(s(&plan, "message"))?;
                self.open = Some((q.token, out.decision, manual));
            }
            v::COMMIT => {
                let (_, _, manual) = self
                    .open
                    .take()
                    .filter(|(t, id, _)| *t == q.token && *id == q.decision)
                    .ok_or(v::STALE)?;
                out.decision = q.decision;
                let args =
                    json!({"id":q.decision,"applied":q.applied,"status":q.disposition.read()?});
                let saved = if q.flags & v::ACCEPTED != 0 {
                    f.call("accept", &args, None).map_err(|_| v::FAULT)?
                } else {
                    Value::Null
                };
                let entry = f.call("describe", &args, None).map_err(|_| v::FAULT)?;
                let notice = if manual {
                    Value::Null
                } else {
                    f.call("notify", &args, None).map_err(|_| v::FAULT)?
                };
                let document = json!({"entry":entry,"settings":saved,"notice":notice,"review":manual,
                    "profile":self.identity,"token":q.token,"generation":q.generation,
                    "actualStart":q.actual_start,"completed":q.flags & v::COMPLETED != 0,"message":q.disposition.read()?});
                let mut writer = std::io::Cursor::new(record);
                serde_json::to_writer(&mut writer, &document).map_err(|_| v::CAPACITY)?;
                out.bytes = writer.position() as usize;
            }
            _ => return Err(v::INCOMPATIBLE),
        }
        Ok(())
    }
    pub(super) fn context(
        &self,
        f: &Feedback,
        q: &v::PolicyInput,
        result: Value,
    ) -> Result<Value, i32> {
        let has = |flag| q.flags & flag != 0;
        let identity = &self.identity;
        let mut settings = f.init["settings"].clone();
        settings["tempoCorrectionMs"] = json!(q.current_tempo_ms);
        let message = q.disposition.read()?;
        let (flick, reason) = (q.template.read()?, q.cancellation.read()?);
        let receipt = json!({
            "appliedTemplateId":(!flick.is_empty()).then_some(flick),
            "cancellationReason":(!reason.is_empty()).then_some(reason),
            "id":q.token,"shotToken":q.token,"sessionGeneration":q.generation,
            "runId":identity["runId"],"configurationKey":identity["actionKey"],
            "startedTimestamp":q.start,"anchorTimestamp":q.anchor,"completedTimestamp":q.completed,
            "actualStartedTimestamp":q.actual_start,"actualAnchorTimestamp":q.actual_anchor,
            "anchorLatenessMs":(q.actual_anchor>0).then_some(q.lateness_ms),"triggerSample":{"timestamp":q.press,
                "leftX":q.trigger_raw[0],"leftY":q.trigger_raw[1],
                "composedLeftX":q.trigger_composed[0],"composedLeftY":q.trigger_composed[1]},
            "strokeDurationMs":q.duration_ms,"anchorFraction":q.fraction,"outcome":if has(v::COMPLETED){0}else{1},
            "eligibleForFeedback":has(v::ELIGIBLE),"usedCaptureGapTiming":has(v::USED_GAP),"usedTimingBackup":has(v::USED_BACKUP),
            "streamTelemetry":{"canAdapt":has(v::CAN_ADAPT)},"decoderRecoveryMs":q.recovery_ms,
            "forecastTargetTimestamp":(q.target>0).then_some(q.target),"streamDelayAdjustmentMs":q.adjustment_ms,
            "streamDelayChanging":has(v::CHANGING),"correctionMs":q.correction_ms,"tempoCorrectionMs":q.tempo_ms,
            "appliedTimingJitterMs":q.timing_jitter_ms,"appliedTempoJitterMs":q.tempo_jitter_ms,
            "appliedAxisDrift":q.drift,"appliedContextLoad":q.load,"appliedCurve":q.curve,
            "isJitterOutlier":q.outlier!=0,"appliedEndHoldMs":q.end_ms
        });
        Ok(
            json!({"receipt":receipt,"result":result,"captureTicks":q.capture,"processingMs":q.processing_ms,
            "disposition":(!message.is_empty()).then_some(message),"settings":settings,"currentCorrectionMs":q.current_ms,
            "current":has(v::CURRENT)&&has(v::ACTIVE),"assignedTrigger":has(v::ASSIGNED),
            "profileId":identity["profileId"],"profileName":identity["profileName"]}),
        )
    }
}
