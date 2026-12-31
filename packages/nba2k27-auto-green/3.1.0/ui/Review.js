import { React, useRef, useState, useEffect, Button, Card, Field, Input, MetricGrid, MetricTile, Notice, Select, SelectOption, StatusText } from './host.js';
import { useShots, unify, ms, finite, date, modeName, green, download } from './Performance.js';
export function pickFiles(accept, multiple = false) {
    return new Promise(resolve => {
        const picker = document.createElement('input');
        picker.type = 'file';
        picker.accept = accept;
        picker.multiple = multiple;
        picker.onchange = () => resolve(Array.from(picker.files ?? []));
        picker.oncancel = () => resolve([]);
        picker.click();
    });
}
export async function loadClips(files) {
    const reports = files.filter(f => /\.json$/i.test(f.name) && !/^diagnostic\.json$/i.test(f.name));
    if (!reports.length || reports.length > 100 || reports.reduce((n, f) => n + f.size, 0) > 64000000)
        throw Error('Select 1–100 shot JSON reports, up to 64 MB total. Include their matching MP4 files for video.');
    const result = [];
    for (const file of reports) {
        const report = JSON.parse(await file.text());
        const { frames, stopwatchFrequency: frequency, videoStartTicks: start } = report;
        if (!Array.isArray(frames) || !frames.length || frames.length > 20000 || !finite(frequency) || frequency <= 0 || !frames.every(f => finite(f?.captureTicks)))
            throw Error('Invalid diagnostic frames in ' + file.name);
        const press = report.shot?.pressTicks ?? report.trigger?.timestamp;
        if (!finite(press))
            throw Error('No shot trigger in ' + file.name);
        const name = file.name.slice(0, -5);
        if (result.some(r => r.name === name))
            throw Error('Choose one recording folder at a time.');
        result.push({ frames, frequency, start: start ?? frames[0].captureTicks, press, name, feedback: report.feedback && typeof report.feedback.timestampUtc === 'string' ? report.feedback : undefined, video: files.find(f => f.name === name + '.mp4') });
    }
    return result;
}
function Playback({ clip }) {
    const video = useRef(null);
    const [index, show] = useState(0), [error, fail] = useState('');
    const f = clip.frames[index] ?? clip.frames[0], sig = f.signal ?? {}, region = sig.region;
    const time = (i) => (clip.frames[i].captureTicks - clip.start) / clip.frequency;
    function seek(i) {
        show(i);
        if (video.current) {
            video.current.pause();
            video.current.currentTime = Math.max(0, time(i) + Math.min(.002, ((i + 1 < clip.frames.length ? time(i + 1) : time(i) + .016) - time(i)) / 2));
        }
    }
    useEffect(() => {
        if (!video.current || !clip.video)
            return;
        show(0);
        fail('');
        const url = URL.createObjectURL(clip.video);
        video.current.src = url;
        return () => URL.revokeObjectURL(url);
    }, [clip]);
    const points = clip.frames.map((x, i) => finite(x.signal?.progress) ? [1000 * i / Math.max(1, clip.frames.length - 1), 100 - 100 * x.signal.progress].join(',') : '').join(' ');
    return React.createElement("div", { className: "stack" },
        clip.video ? React.createElement("div", { className: "ag-video" },
            React.createElement("video", { ref: video, controls: true, muted: true, onError: () => fail('Unable to decode this clip.'), onTimeUpdate: e => {
                    const v = e.currentTarget;
                    if (v.paused)
                        return;
                    let i = 0;
                    while (i + 1 < clip.frames.length && time(i + 1) <= v.currentTime)
                        i++;
                    show(i);
                } }),
            region && f.imageStatus === 'encoded' && React.createElement("svg", { viewBox: "0 0 1000 1000", preserveAspectRatio: "none", "aria-label": "Meter boundary" },
                React.createElement("rect", { x: region.left * 1000, y: region.top * 1000, width: region.width * 1000, height: region.height * 1000, fill: "none", stroke: "currentColor", strokeWidth: "3" }))) : React.createElement(StatusText, null, "Choose the matching MP4 with this report to see video."),
        error && React.createElement(Notice, { tone: "danger" }, error),
        f.imageStatus !== 'encoded' && React.createElement(StatusText, null, "No image for this frame. Only the measurements are available."),
        React.createElement("div", { className: "button-group" },
            React.createElement(Button, { disabled: !index, onClick: () => seek(index - 1) }, "Previous frame"),
            React.createElement(Button, { disabled: index === clip.frames.length - 1, onClick: () => seek(index + 1) }, "Next frame"),
            React.createElement(StatusText, null,
                "Frame ",
                index + 1,
                " / ",
                clip.frames.length,
                " \u00B7 ",
                ms((f.captureTicks - clip.press) * 1000 / clip.frequency),
                " from press")),
        React.createElement(Field, { label: "Frame" },
            React.createElement(Input, { type: "range", min: 0, max: clip.frames.length - 1, value: index, onChange: e => seek(+e.target.value) })),
        React.createElement("svg", { className: "ag-trace", role: "img", "aria-label": "Meter fill by frame", viewBox: "0 0 1000 100", preserveAspectRatio: "none" },
            React.createElement("polyline", { points: points, fill: "none", stroke: "currentColor", strokeWidth: "3" }),
            React.createElement("path", { d: 'M' + 1000 * index / Math.max(1, clip.frames.length - 1) + ' 0v100', stroke: "currentColor", strokeWidth: "2" })),
        React.createElement(MetricGrid, null,
            React.createElement(MetricTile, { label: "Meter fill", value: finite(sig.progress) ? (sig.progress * 100).toFixed(1) + '%' : '—' }),
            React.createElement(MetricTile, { label: "Confidence", value: finite(sig.confidence) ? sig.confidence.toFixed(3) : '—' }),
            React.createElement(MetricTile, { label: "Forecast from frame", value: ms(sig.timeToTargetMs) }),
            React.createElement(MetricTile, { label: "Uncertainty", value: ms(sig.uncertaintyMs) })));
}
export function ShotReview(props) {
    const { shots: history, error, refresh, next, loadOlder, busy } = useShots(props);
    const [id, choose] = useState(''), [clips, set] = useState([]), [message, warn] = useState('');
    const withReports = (list) => unify([...list.flatMap(c => c.feedback ? [{ ...c.feedback, triggerSample: { timestamp: c.press } }] : []), ...history]);
    const shots = React.useMemo(() => withReports(clips), [clips, history]);
    const key = (s) => [s.runId, s.receiptId, s.timestampUtc].join('/');
    const shot = shots.find(s => key(s) === id) ?? shots[0];
    const clip = clips.find(c => c.press === shot?.triggerSample?.timestamp);
    const [limit, more] = useState(100);
    return React.createElement(Card, { title: "Shot review", description: "Load matching shot JSON reports and MP4 clips from a diagnostic recording. Press timestamps link frames to feedback." },
        React.createElement("div", { className: "button-group" },
            React.createElement(Button, { onClick: async () => {
                    const files = await pickFiles('.json,.mp4', true);
                    if (!files.length)
                        return;
                    try {
                        const loaded = await loadClips(files);
                        set(loaded);
                        warn('');
                        const match = withReports(loaded).find(s => loaded.some(c => c.press === s.triggerSample?.timestamp));
                        if (match)
                            choose(key(match));
                        else
                            warn('No matching shot in history. Open these files under Diagnostics to inspect the recording independently.');
                    }
                    catch (e) {
                        warn(String(e));
                    }
                } }, "Load shot clips"),
            React.createElement(Button, { onClick: refresh }, "Refresh history")),
        (message || error) && React.createElement(Notice, null, message || error),
        !shot ? React.createElement(StatusText, null, "No shot feedback yet.") : React.createElement(React.Fragment, null,
            React.createElement(Field, { label: "Recorded shot" },
                React.createElement(Select, { value: key(shot), onValueChange: choose }, shots.slice(0, Math.max(limit, shots.indexOf(shot) + 1)).map(s => React.createElement(SelectOption, { key: key(s), value: key(s) },
                    date(s),
                    " \u00B7 ",
                    s.profileName,
                    " \u00B7 ",
                    modeName(s),
                    " \u00B7 ",
                    s.timing || 'Ungraded')))),
            (shots.length > limit || next) && React.createElement(Button, { busy: busy, onClick: () => { more(limit + 100); if (shots.length <= limit)
                    void loadOlder(); } }, "Load older shots"),
            React.createElement(MetricGrid, null, Object.entries({ 'Predicted target': shot.forecastTargetFromPressMs, 'Controller anchor': shot.actualReleaseFromPressMs ?? (finite(shot.triggerToStrokeStartMs) && finite(shot.actualPreAnchorMs) ? shot.triggerToStrokeStartMs + shot.actualPreAnchorMs : null), 'Timing applied': shot.actionCorrectionMs, 'Tempo applied': shot.actionTempoCorrectionMs, 'Anchor lateness': shot.anchorLatenessMs, 'Stream adjustment': shot.streamDelayAdjustmentMs }).map(([label, value]) => React.createElement(MetricTile, { key: label, label: label, value: ms(value) }))),
            React.createElement(StatusText, null, [shot.shotType, shot.timing, shot.tempo, shot.distance, shot.coverage].filter(Boolean).join(' · ')),
            React.createElement(StatusText, null, shot.rawText),
            React.createElement(StatusText, null, shot.cancellationReason || shot.disposition || shot.message),
            !green(shot) && !shot.backupReason && !shot.cancellationReason && React.createElement(StatusText, null, shot.strokeClamped ? 'The controller stroke was shortened.' : shot.usedTimingBackup ? 'Live prediction was unavailable. The backup timing was used.' : shot.contested ? 'The pose detector flagged a contest.' : shot.anchorLatenessMs > 5 ? 'The controller anchor ran more than 5 ms late.' : shot.streamDelayChanging ? 'The delay estimate was unsettled at the trigger.' : 'No additional cause established.'),
            clip ? React.createElement(Playback, { key: clip.name + clip.press, clip: clip }) : React.createElement(StatusText, null, "No matching clip loaded for this shot.")));
}
export function forecast(clip, confidence, correction, uncertainty) {
    const frame = clip.frames.find(f => f.captureTicks >= clip.press && f.sourceFresh !== false && f.signal?.acquired && !f.signal.invalidateAttempt &&
        !f.signal.continueCommittedAction && f.signal.confidence >= confidence && f.signal.uncertaintyMs <= uncertainty && finite(f.signal.timeToTargetMs));
    return frame ? (frame.captureTicks - clip.press) * 1000 / clip.frequency + frame.signal.timeToTargetMs + correction : null;
}
export function OfflineTests({ state = {} }) {
    const [clips, set] = useState([]), [message, warn] = useState(''), [index, select] = useState(0);
    const saved = state.settings ?? {}, confidence = saved.minimumConfidence ?? .65, correction = saved.correctionMs ?? 0, uncertainty = saved.maximumUncertaintyMs ?? 12;
    const [threshold, change] = useState(confidence), [offset, adjust] = useState(correction), [labels, label] = useState({});
    const [prior, compare] = useState(null);
    const results = clips.map(c => {
        const current = forecast(c, confidence, correction, uncertainty), candidate = forecast(c, threshold, offset, uncertainty);
        const grade = (n) => !labels[c.name] ? 'Unlabeled' : labels[c.name] === 'yes' ? (n == null ? 'Miss' : 'Hit') : (n == null ? 'Clear' : 'False positive');
        return { clip: c.name, press: c.press, expected: labels[c.name], current, candidate, before: grade(current), after: grade(candidate) };
    });
    const active = clips[index];
    const correct = (k) => results.filter(r => ['Hit', 'Clear'].includes(r[k])).length;
    const total = results.filter(r => r.expected).length;
    return React.createElement(Card, { title: "Offline testing", description: "Replay saved frame measurements with two confidence and timing settings. Compare the first qualifying forecast from press, before stream and input delays. No controller output or live changes." },
        React.createElement(Button, { onClick: async () => {
                const files = await pickFiles('.json,.mp4', true);
                if (!files.length)
                    return;
                try {
                    set(await loadClips(files));
                    select(0);
                    label({});
                    compare(null);
                    warn('');
                }
                catch (e) {
                    warn(String(e));
                }
            } }, "Load diagnostic reports"),
        message && React.createElement(Notice, { tone: "danger" }, message),
        active && React.createElement(React.Fragment, null,
            React.createElement(Field, { label: "Test clip" },
                React.createElement(Select, { value: String(index), onValueChange: v => select(+v) }, clips.map((c, i) => React.createElement(SelectOption, { key: i, value: String(i) }, c.name)))),
            React.createElement(Playback, { clip: active, key: active.press }),
            React.createElement("div", { className: "meter-game-grid" },
                React.createElement(Field, { label: "Expected forecast" },
                    React.createElement(Select, { value: labels[active.name] || 'unknown', onValueChange: v => label({ ...labels, [active.name]: v === 'unknown' ? '' : v }) },
                        React.createElement(SelectOption, { value: "unknown" }, "Unlabeled"),
                        React.createElement(SelectOption, { value: "yes" }, "Shot"),
                        React.createElement(SelectOption, { value: "no" }, "No shot"))),
                React.createElement(Field, { label: "Candidate confidence" },
                    React.createElement(Input, { type: "number", min: 0, max: 1, step: .01, value: threshold, onChange: e => change(Math.max(0, Math.min(1, +e.target.value))) })),
                React.createElement(Field, { label: "Candidate timing (ms)" },
                    React.createElement(Input, { type: "number", value: offset, onChange: e => adjust(+e.target.value) }))),
            React.createElement(StatusText, null,
                "Current threshold ",
                confidence,
                " \u00B7 correction ",
                ms(correction),
                " \u00B7 uncertainty limit ",
                ms(uncertainty),
                ". ",
                total ? 'Correct classifications ' + correct('before') + ' → ' + correct('after') + ' of ' + total + '.' : 'Label clips to measure accuracy.'),
            React.createElement("div", { className: "ag-scroll" },
                React.createElement("table", null,
                    React.createElement("thead", null,
                        React.createElement("tr", null,
                            React.createElement("th", null, "Clip"),
                            React.createElement("th", null, "Current"),
                            React.createElement("th", null, "Candidate"),
                            React.createElement("th", null, "Classification"))),
                    React.createElement("tbody", null, results.map(r => React.createElement("tr", { key: r.clip },
                        React.createElement("td", null, r.clip),
                        React.createElement("td", null, ms(r.current)),
                        React.createElement("td", null, ms(r.candidate)),
                        React.createElement("td", null,
                            r.before,
                            " \u2192 ",
                            r.after)))))),
            React.createElement(Button, { onClick: async () => {
                    const [file] = await pickFiles('.json');
                    if (!file)
                        return;
                    try {
                        if (file.size > 2000000)
                            throw Error('Choose a saved test result.');
                        const saved = JSON.parse(await file.text());
                        if (!Array.isArray(saved?.results) || !saved.results.every((r) => r?.clip && clips.some(c => c.name === r.clip && c.press === r.press)))
                            throw Error('Choose results from the same recording.');
                        label(Object.fromEntries(saved.results.map((r) => [r.clip, r.expected === 'yes' || r.expected === 'no' ? r.expected : ''])));
                        compare(saved);
                        warn('');
                    }
                    catch (e) {
                        warn(String(e));
                    }
                } }, "Compare saved run"),
            prior && React.createElement(StatusText, null,
                "Previous candidate ",
                ms(prior.offset),
                " at confidence ",
                prior.threshold,
                ". ",
                results.filter(r => prior.results.some((p) => p.clip === r.clip && p.candidate !== r.candidate)).length,
                " changed forecasts."),
            React.createElement(Button, { onClick: () => download('Auto-Green-regression.json', JSON.stringify({ confidence, correction, threshold, offset, uncertainty, results }, null, 2)) }, "Export test results")));
}
