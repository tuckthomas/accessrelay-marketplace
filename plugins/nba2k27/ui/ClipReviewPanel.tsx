import {
  React, useEffect, useRef, useState, Button, Card, DiscardDialog, Field, Icon, Input,
  ListRow, Select, SelectOption, Slider, StatusText, Toggle, useUnsavedChanges,
} from './host.js';
import { num } from './VisionShared.js';

export function ClipReviewPanel({ review, busy, save }: { review: any; busy: boolean; save: (labels: any) => Promise<any> }) {
  const [frame, setFrame] = useState(0);
  const [renderFrame, setRenderFrame] = useState(0);
  const [region, setRegion] = useState(review.tracking === 'unannotated-scene' ? 'scene' : 'player');
  const [loaded, setLoaded] = useState('');
  const [split, setSplit] = useState(review.labels?.split ?? 'train');
  const [shots, setShots] = useState<any[]>(review.labels?.shots ?? []);
  const [editing, setEditing] = useState<string | null>(null);
  const [name, setName] = useState('shot-001');
  const [start, setStart] = useState(0);
  const [end, setEnd] = useState(review.frameCount - 1);
  const [target, setTarget] = useState<number | null>(null);
  const [isTarget, setIsTarget] = useState(true);
  const [identity, setIdentity] = useState(false);
  const [reviewed, setReviewed] = useState(false);
  const [cropReviewed, setCropReviewed] = useState(false);
  const [message, setMessage] = useState('');

  const form = { editing, name, start, end, target, isTarget, identity, reviewed, cropReviewed };
  const [cleanForm, setCleanForm] = useState(JSON.stringify(form));
  const [savedSplit, setSavedSplit] = useState(split);
  const [pending, setPending] = useState<(() => void) | null>(null);
  const changed = JSON.stringify(form) !== cleanForm || split !== savedSplit;
  useUnsavedChanges(changed);
  const transition = (action: () => void) => { if (changed) setPending(() => action); else action(); };

  function applyForm(next: typeof form) {
    setEditing(next.editing); setName(next.name); setStart(next.start); setEnd(next.end); setTarget(next.target);
    setIsTarget(next.isTarget); setIdentity(next.identity); setReviewed(next.reviewed); setCropReviewed(next.cropReviewed);
    setCleanForm(JSON.stringify(next));
  }

  const frames: any[] = review.frames ?? [];
  const imageKey = `${review.token}:${region}:${renderFrame}`;
  const canMark = loaded === imageKey && frame === renderFrame;
  const scrub = useRef({ latest: frame, requested: renderFrame, ready: false, failed: '', timer: null as ReturnType<typeof setTimeout> | null });
  scrub.current.latest = frame;
  scrub.current.requested = renderFrame;

  function queueFrame() {
    const current = scrub.current;
    if (!current.ready || current.timer !== null || current.latest === current.requested) return;
    current.timer = setTimeout(() => {
      current.timer = null;
      if (!current.ready || current.latest === current.requested) return;
      current.ready = false;
      setRenderFrame(current.latest);
    }, 33);
  }
  useEffect(() => { queueFrame(); }, [frame]);
  useEffect(() => { scrub.current.ready = loaded === imageKey || scrub.current.failed === imageKey; queueFrame(); }, [loaded, imageKey]);
  useEffect(() => {
    if (scrub.current.timer !== null) clearTimeout(scrub.current.timer);
    scrub.current.timer = null;
    scrub.current.ready = false;
    return () => { if (scrub.current.timer !== null) clearTimeout(scrub.current.timer); };
  }, [review.token, region]);

  const time = (index: number | null) => index === null ? 'Not marked' : `${num(frames[index]?.timeMs)} ms`;
  async function persist(next: any[], success: string) {
    const result = await save({ schemaVersion: 1, sessionId: review.sessionId, split, labelTimeBasis: 'captured-target-game-phase', shots: next });
    if (result !== undefined) { setShots(next); setSavedSplit(split); setMessage(success); return true; }
    return false;
  }
  function newInterval() {
    let next = shots.length + 1;
    while (shots.some(shot => shot.shotId === `shot-${String(next).padStart(3, '0')}`)) next++;
    applyForm({ editing: null, name: `shot-${String(next).padStart(3, '0')}`, start: renderFrame, end: review.frameCount - 1, target: null, isTarget: true, identity: false, reviewed: false, cropReviewed: false });
    setMessage('');
  }
  function editInterval(shot: any) {
    const find = (ticks: number) => Math.max(0, frames.findIndex(item => item.ticks >= ticks));
    applyForm({
      editing: shot.shotId, name: shot.shotId, start: find(shot.startTicks), end: find(shot.endTicks),
      target: shot.targetReleaseTicks == null ? null : find(shot.targetReleaseTicks),
      isTarget: shot.isTargetShot, identity: shot.playerIdentityConfirmed, reviewed: shot.reviewed, cropReviewed: !!shot.playerRegionReviewed,
    });
    setFrame(find(shot.startTicks));
    setMessage('');
  }

  return <>
    <div className="vision-review-grid">
      <Card title="Look before you label" description={`${review.frameCount.toLocaleString()} frames · ${review.enriched ? 'Synchronized evidence clip' : 'Player capture'}`}>
        <div className="stack">
          <div className="vision-review-regions">
            {(review.regions ?? []).map((item: any) => (
              <Button key={item.name} variant={item.name === region ? 'primary' : 'ghost'} onClick={() => setRegion(item.name)}>{item.label}</Button>
            ))}
          </div>
          <div className="vision-review-frame">
            <img src={`https://media.accessrelay.test/vision/review/${review.token}/${region}/${renderFrame}`} alt={`${region} capture, frame ${renderFrame + 1}`}
              onLoad={event => {
                const expected = `https://media.accessrelay.test/vision/review/${review.token}/${region}/${renderFrame}`;
                if (!event.currentTarget.currentSrc || event.currentTarget.currentSrc === expected) { scrub.current.failed = ''; setLoaded(imageKey); }
              }}
              onError={() => { setLoaded(''); scrub.current.failed = imageKey; scrub.current.ready = true; queueFrame(); setMessage('This image could not be read. Reopen the clip to check its files.'); }}
            />
          </div>
          <div className="vision-review-position">
            <span>Frame {renderFrame + 1} of {review.frameCount}</span>
            <strong>{num(frames[renderFrame]?.timeMs)} ms</strong>
          </div>
          <Slider aria-label="Recorded clip frame" min={0} max={review.frameCount - 1} step={1} value={frame} onChange={e => setFrame(+e.target.value)} />
          <div className="vision-frame-controls">
            <Button className="icon-button" aria-label="Previous frame" disabled={frame <= 0} onClick={() => setFrame(Math.max(0, frame - 1))}><Icon name="chevronLeft" size={18} /></Button>
            <span className="subtle">All regions share this timeline.</span>
            <Button className="icon-button" aria-label="Next frame" disabled={frame >= review.frameCount - 1} onClick={() => setFrame(Math.min(review.frameCount - 1, frame + 1))}><Icon name="chevronRight" size={18} /></Button>
          </div>
          {review.enriched && <p className="subtle">Review the tracked player crop, meter, court, and feedback before preparing training data.</p>}
        </div>
      </Card>

      <div className="stack">
        <Card title={editing ? 'Edit reviewed shot' : 'Mark a shot'} description="Use a controlled attempt and its feedback to justify the target phase.">
          <div className="stack">
            <Field label="Shot name"><Input maxLength={80} value={name} onChange={e => { setName(e.target.value); setReviewed(false); }} /></Field>
            <div className="vision-marker"><span><strong>Start</strong>{time(start)}</span><Button aria-label="Mark start at current frame" disabled={!canMark} onClick={() => { setStart(renderFrame); setReviewed(false); }}>Mark here</Button></div>
            <div className="vision-marker"><span><strong>End</strong>{time(end)}</span><Button aria-label="Mark end at current frame" disabled={!canMark} onClick={() => { setEnd(renderFrame); setReviewed(false); }}>Mark here</Button></div>
            <Toggle label="Intended-player shooting attempt" checked={isTarget} onChange={value => { setIsTarget(value); if (!value) setTarget(null); setReviewed(false); }} />
            {isTarget && (
              <>
                <div className="vision-marker"><span><strong>Target game phase</strong>{time(target)}</span><Button aria-label="Mark target game phase at current frame" disabled={!canMark} onClick={() => { setTarget(renderFrame); setReviewed(false); }}>Mark here</Button></div>
                <Toggle label="I confirmed my player throughout this interval." checked={identity} onChange={value => { setIdentity(value); setReviewed(false); }} />
              </>
            )}
            <p className="subtle">Mark the visible target phase justified by the attempt.</p>
            <Toggle label="I reviewed this interval and its target evidence." checked={reviewed} onChange={setReviewed} />
            {['visual-anchors-v1', 'identity-pose-v1'].includes(review.tracking) && (
              <Toggle label="Tracked crop contains my complete player and excludes overlays." checked={cropReviewed}
                onChange={value => { setCropReviewed(value); setReviewed(false); }} />
            )}
            <div className="button-group">
              <Button variant="primary" disabled={busy || !reviewed || (['visual-anchors-v1', 'identity-pose-v1'].includes(review.tracking) && !cropReviewed) || (isTarget && (!identity || target === null))}
                onClick={async () => {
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
                  if (shots.some(item => item.shotId === shot.shotId && item.shotId !== editing)) { setMessage('Choose a unique shot name.'); return; }
                  if (await persist([...shots.filter(item => item.shotId !== editing), shot], 'Reviewed label saved with the clip.')) {
                    setEditing(shot.shotId);
                    setCleanForm(JSON.stringify({ ...form, editing: shot.shotId }));
                  }
                }}>Save reviewed shot</Button>
              <Button disabled={busy} onClick={() => transition(newInterval)}>New interval</Button>
            </div>
            {message && <StatusText>{message}</StatusText>}
          </div>
        </Card>

        <Card title="Keep this clip in one split" description="Keep related shots together. Reserve held-out clips for final evaluation.">
          <div className="stack">
            <Field label="Dataset split">
              <Select value={split} onValueChange={setSplit}>
                <SelectOption value="train">Training</SelectOption>
                <SelectOption value="validation">Validation</SelectOption>
                <SelectOption value="held-out">Held-out evaluation</SelectOption>
                <SelectOption value="reference">Configuration reference</SelectOption>
              </Select>
            </Field>
            <div className="row">
              <Button disabled={busy} onClick={() => void persist(shots, 'Clip split saved.')}>Save split</Button>
            </div>
            {!!shots.length && (
              <div className="vision-shot-list">
                {shots.map(shot => (
                  <div key={shot.shotId} className="vision-shot-row">
                    <ListRow selected={editing === shot.shotId} trailing={<span className="vision-shot-meta">{shot.isTargetShot ? 'Target shot' : 'Negative'}</span>}
                      onClick={() => transition(() => editInterval(shot))}>
                      {shot.shotId}
                    </ListRow>
                    <Button variant="ghost" className="icon-button" disabled={busy} aria-label={`Delete label ${shot.shotId}`}
                      onClick={() => {
                        const remove = async () => {
                          if (await persist(shots.filter(item => item.shotId !== shot.shotId), 'Label removed. Recorded frames are unchanged.') && editing === shot.shotId) newInterval();
                        };
                        if (editing === shot.shotId) transition(remove);
                        else void remove();
                      }}>
                      <Icon name="trash" size={17} />
                    </Button>
                  </div>
                ))}
              </div>
            )}
          </div>
        </Card>
      </div>
    </div>
    <DiscardDialog open={pending !== null} onKeep={() => setPending(null)} onDiscard={() => {
      const action = pending; setPending(null); applyForm(JSON.parse(cleanForm)); setSplit(savedSplit); action?.();
    }} />
  </>;
}
