import { React, useEffect, useRef, useState, Button, Card, DiscardDialog, Field, Icon, Input, ListRow, Select, SelectOption, Slider, StatusText, Toggle, useUnsavedChanges, } from './host.js';
import { num } from './VisionShared.js';
export function ClipReviewPanel({ review, busy, save }) {
    const [frame, setFrame] = useState(0);
    const [renderFrame, setRenderFrame] = useState(0);
    const [region, setRegion] = useState(review.tracking === 'unannotated-scene' ? 'scene' : 'player');
    const [loaded, setLoaded] = useState('');
    const [split, setSplit] = useState(review.labels?.split ?? 'train');
    const [shots, setShots] = useState(review.labels?.shots ?? []);
    const [editing, setEditing] = useState(null);
    const [name, setName] = useState('shot-001');
    const [start, setStart] = useState(0);
    const [end, setEnd] = useState(review.frameCount - 1);
    const [target, setTarget] = useState(null);
    const [isTarget, setIsTarget] = useState(true);
    const [identity, setIdentity] = useState(false);
    const [reviewed, setReviewed] = useState(false);
    const [cropReviewed, setCropReviewed] = useState(false);
    const [message, setMessage] = useState('');
    const form = { editing, name, start, end, target, isTarget, identity, reviewed, cropReviewed };
    const [cleanForm, setCleanForm] = useState(JSON.stringify(form));
    const [savedSplit, setSavedSplit] = useState(split);
    const [pending, setPending] = useState(null);
    const changed = JSON.stringify(form) !== cleanForm || split !== savedSplit;
    useUnsavedChanges(changed);
    const transition = (action) => { if (changed)
        setPending(() => action);
    else
        action(); };
    function applyForm(next) {
        setEditing(next.editing);
        setName(next.name);
        setStart(next.start);
        setEnd(next.end);
        setTarget(next.target);
        setIsTarget(next.isTarget);
        setIdentity(next.identity);
        setReviewed(next.reviewed);
        setCropReviewed(next.cropReviewed);
        setCleanForm(JSON.stringify(next));
    }
    const frames = review.frames ?? [];
    const imageKey = `${review.token}:${region}:${renderFrame}`;
    const canMark = loaded === imageKey && frame === renderFrame;
    const scrub = useRef({ latest: frame, requested: renderFrame, ready: false, failed: '', timer: null });
    scrub.current.latest = frame;
    scrub.current.requested = renderFrame;
    function queueFrame() {
        const current = scrub.current;
        if (!current.ready || current.timer !== null || current.latest === current.requested)
            return;
        current.timer = setTimeout(() => {
            current.timer = null;
            if (!current.ready || current.latest === current.requested)
                return;
            current.ready = false;
            setRenderFrame(current.latest);
        }, 33);
    }
    useEffect(() => { queueFrame(); }, [frame]);
    useEffect(() => { scrub.current.ready = loaded === imageKey || scrub.current.failed === imageKey; queueFrame(); }, [loaded, imageKey]);
    useEffect(() => {
        if (scrub.current.timer !== null)
            clearTimeout(scrub.current.timer);
        scrub.current.timer = null;
        scrub.current.ready = false;
        return () => { if (scrub.current.timer !== null)
            clearTimeout(scrub.current.timer); };
    }, [review.token, region]);
    const time = (index) => index === null ? 'Not marked' : `${num(frames[index]?.timeMs)} ms`;
    async function persist(next, success) {
        const result = await save({ schemaVersion: 1, sessionId: review.sessionId, split, labelTimeBasis: 'captured-target-game-phase', shots: next });
        if (result !== undefined) {
            setShots(next);
            setSavedSplit(split);
            setMessage(success);
            return true;
        }
        return false;
    }
    function newInterval() {
        let next = shots.length + 1;
        while (shots.some(shot => shot.shotId === `shot-${String(next).padStart(3, '0')}`))
            next++;
        applyForm({ editing: null, name: `shot-${String(next).padStart(3, '0')}`, start: renderFrame, end: review.frameCount - 1, target: null, isTarget: true, identity: false, reviewed: false, cropReviewed: false });
        setMessage('');
    }
    function editInterval(shot) {
        const find = (ticks) => Math.max(0, frames.findIndex(item => item.ticks >= ticks));
        applyForm({
            editing: shot.shotId, name: shot.shotId, start: find(shot.startTicks), end: find(shot.endTicks),
            target: shot.targetReleaseTicks == null ? null : find(shot.targetReleaseTicks),
            isTarget: shot.isTargetShot, identity: shot.playerIdentityConfirmed, reviewed: shot.reviewed, cropReviewed: !!shot.playerRegionReviewed,
        });
        setFrame(find(shot.startTicks));
        setMessage('');
    }
    return React.createElement(React.Fragment, null,
        React.createElement("div", { className: "vision-review-grid" },
            React.createElement(Card, { title: "Look before you label", description: `${review.frameCount.toLocaleString()} frames · ${review.enriched ? 'Synchronized evidence clip' : 'Player capture'}` },
                React.createElement("div", { className: "stack" },
                    React.createElement("div", { className: "vision-review-regions" }, (review.regions ?? []).map((item) => (React.createElement(Button, { key: item.name, variant: item.name === region ? 'primary' : 'ghost', onClick: () => setRegion(item.name) }, item.label)))),
                    React.createElement("div", { className: "vision-review-frame" },
                        React.createElement("img", { src: `https://media.accessrelay.test/vision/review/${review.token}/${region}/${renderFrame}`, alt: `${region} capture, frame ${renderFrame + 1}`, onLoad: event => {
                                const expected = `https://media.accessrelay.test/vision/review/${review.token}/${region}/${renderFrame}`;
                                if (!event.currentTarget.currentSrc || event.currentTarget.currentSrc === expected) {
                                    scrub.current.failed = '';
                                    setLoaded(imageKey);
                                }
                            }, onError: () => { setLoaded(''); scrub.current.failed = imageKey; scrub.current.ready = true; queueFrame(); setMessage('This image could not be read. Reopen the clip to check its files.'); } })),
                    React.createElement("div", { className: "vision-review-position" },
                        React.createElement("span", null,
                            "Frame ",
                            renderFrame + 1,
                            " of ",
                            review.frameCount),
                        React.createElement("strong", null,
                            num(frames[renderFrame]?.timeMs),
                            " ms")),
                    React.createElement(Slider, { "aria-label": "Recorded clip frame", min: 0, max: review.frameCount - 1, step: 1, value: frame, onChange: e => setFrame(+e.target.value) }),
                    React.createElement("div", { className: "vision-frame-controls" },
                        React.createElement(Button, { className: "icon-button", "aria-label": "Previous frame", disabled: frame <= 0, onClick: () => setFrame(Math.max(0, frame - 1)) },
                            React.createElement(Icon, { name: "chevronLeft", size: 18 })),
                        React.createElement("span", { className: "subtle" }, "All regions share this timeline."),
                        React.createElement(Button, { className: "icon-button", "aria-label": "Next frame", disabled: frame >= review.frameCount - 1, onClick: () => setFrame(Math.min(review.frameCount - 1, frame + 1)) },
                            React.createElement(Icon, { name: "chevronRight", size: 18 }))),
                    review.enriched && React.createElement("p", { className: "subtle" }, "Review the tracked player crop, meter, court, and feedback before preparing training data."))),
            React.createElement("div", { className: "stack" },
                React.createElement(Card, { title: editing ? 'Edit reviewed shot' : 'Mark a shot', description: "Use a controlled attempt and its feedback to justify the target phase." },
                    React.createElement("div", { className: "stack" },
                        React.createElement(Field, { label: "Shot name" },
                            React.createElement(Input, { maxLength: 80, value: name, onChange: e => { setName(e.target.value); setReviewed(false); } })),
                        React.createElement("div", { className: "vision-marker" },
                            React.createElement("span", null,
                                React.createElement("strong", null, "Start"),
                                time(start)),
                            React.createElement(Button, { "aria-label": "Mark start at current frame", disabled: !canMark, onClick: () => { setStart(renderFrame); setReviewed(false); } }, "Mark here")),
                        React.createElement("div", { className: "vision-marker" },
                            React.createElement("span", null,
                                React.createElement("strong", null, "End"),
                                time(end)),
                            React.createElement(Button, { "aria-label": "Mark end at current frame", disabled: !canMark, onClick: () => { setEnd(renderFrame); setReviewed(false); } }, "Mark here")),
                        React.createElement(Toggle, { label: "Intended-player shooting attempt", checked: isTarget, onChange: value => { setIsTarget(value); if (!value)
                                setTarget(null); setReviewed(false); } }),
                        isTarget && (React.createElement(React.Fragment, null,
                            React.createElement("div", { className: "vision-marker" },
                                React.createElement("span", null,
                                    React.createElement("strong", null, "Target game phase"),
                                    time(target)),
                                React.createElement(Button, { "aria-label": "Mark target game phase at current frame", disabled: !canMark, onClick: () => { setTarget(renderFrame); setReviewed(false); } }, "Mark here")),
                            React.createElement(Toggle, { label: "I confirmed my player throughout this interval.", checked: identity, onChange: value => { setIdentity(value); setReviewed(false); } }))),
                        React.createElement("p", { className: "subtle" }, "Mark the visible target phase justified by the attempt."),
                        React.createElement(Toggle, { label: "I reviewed this interval and its target evidence.", checked: reviewed, onChange: setReviewed }),
                        ['visual-anchors-v1', 'identity-pose-v1'].includes(review.tracking) && (React.createElement(Toggle, { label: "Tracked crop contains my complete player and excludes overlays.", checked: cropReviewed, onChange: value => { setCropReviewed(value); setReviewed(false); } })),
                        React.createElement("div", { className: "button-group" },
                            React.createElement(Button, { variant: "primary", disabled: busy || !reviewed || (['visual-anchors-v1', 'identity-pose-v1'].includes(review.tracking) && !cropReviewed) || (isTarget && (!identity || target === null)), onClick: async () => {
                                    const shot = {
                                        shotId: name.trim(),
                                        startTicks: frames[start]?.ticks,
                                        endTicks: frames[end]?.ticks,
                                        targetReleaseTicks: isTarget && target !== null ? frames[target]?.ticks : null,
                                        isTargetShot: isTarget,
                                        playerIdentityConfirmed: identity,
                                        reviewed,
                                        playerRegionReviewed: cropReviewed,
                                    };
                                    if (shots.some(item => item.shotId === shot.shotId && item.shotId !== editing)) {
                                        setMessage('Choose a unique shot name.');
                                        return;
                                    }
                                    if (await persist([...shots.filter(item => item.shotId !== editing), shot], 'Reviewed label saved with the clip.')) {
                                        setEditing(shot.shotId);
                                        setCleanForm(JSON.stringify({ ...form, editing: shot.shotId }));
                                    }
                                } }, "Save reviewed shot"),
                            React.createElement(Button, { disabled: busy, onClick: () => transition(newInterval) }, "New interval")),
                        message && React.createElement(StatusText, null, message))),
                React.createElement(Card, { title: "Keep this clip in one split", description: "Keep related shots together. Reserve held-out clips for final evaluation." },
                    React.createElement("div", { className: "stack" },
                        React.createElement(Field, { label: "Dataset split" },
                            React.createElement(Select, { value: split, onValueChange: setSplit },
                                React.createElement(SelectOption, { value: "train" }, "Training"),
                                React.createElement(SelectOption, { value: "validation" }, "Validation"),
                                React.createElement(SelectOption, { value: "held-out" }, "Held-out evaluation"),
                                React.createElement(SelectOption, { value: "reference" }, "Configuration reference"))),
                        React.createElement("div", { className: "row" },
                            React.createElement(Button, { disabled: busy, onClick: () => void persist(shots, 'Clip split saved.') }, "Save split")),
                        !!shots.length && (React.createElement("div", { className: "vision-shot-list" }, shots.map(shot => (React.createElement("div", { key: shot.shotId, className: "vision-shot-row" },
                            React.createElement(ListRow, { selected: editing === shot.shotId, trailing: React.createElement("span", { className: "vision-shot-meta" }, shot.isTargetShot ? 'Target shot' : 'Negative'), onClick: () => transition(() => editInterval(shot)) }, shot.shotId),
                            React.createElement(Button, { variant: "ghost", className: "icon-button", disabled: busy, "aria-label": `Delete label ${shot.shotId}`, onClick: () => {
                                    const remove = async () => {
                                        if (await persist(shots.filter(item => item.shotId !== shot.shotId), 'Label removed. Recorded frames are unchanged.') && editing === shot.shotId)
                                            newInterval();
                                    };
                                    if (editing === shot.shotId)
                                        transition(remove);
                                    else
                                        void remove();
                                } },
                                React.createElement(Icon, { name: "trash", size: 17 }))))))))))),
        React.createElement(DiscardDialog, { open: pending !== null, onKeep: () => setPending(null), onDiscard: () => {
                const action = pending;
                setPending(null);
                applyForm(JSON.parse(cleanForm));
                setSplit(savedSplit);
                action?.();
            } }));
}
