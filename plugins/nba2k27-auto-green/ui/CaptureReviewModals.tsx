import type { PointerEvent as Pointer } from 'react';
import {
  React, useRef, useState, Button, DiscardDialog, Disclosure, Field, Icon, Input, Modal,
  Notice, Select, SelectOption, SelectableCard, Toggle, useUnsavedChanges,
} from './host.js';
import { AnchorOverlay, areas, categories, full, num, type Box } from './VisionShared.js';

export function AutomaticCaptureReview({ frozen, busy, error, save, close }: {
  frozen: any; busy: boolean; error: string; save: (layout: any) => void; close: () => void;
}) {
  const [layout, setLayout] = useState(frozen.layout);
  const [reviewed, setReviewed] = useState(false);

  return <Modal
    open
    wide
    title="Review detected capture areas"
    onClose={close}
    footer={<>
      <Button disabled={busy} onClick={close}>Cancel</Button>
      <Button variant="primary" disabled={busy || !reviewed || !layout.gameBuild?.trim()} onClick={() => save(layout)}>Use detected areas</Button>
    </>}
  >
    <div className="stack">
      {error && <Notice tone="danger">{error}</Notice>}
      <p>Player: <strong>{frozen.tracking?.identity?.expectedTag}</strong>. Check the joints and body outline, meter, estimated court area, and shot feedback.</p>
      <div className="vision-mark-frame">
        <img src={frozen.url} alt="Automatically detected NBA capture areas" />
        <AnchorOverlay tracking={frozen.tracking} width={frozen.sourceWidth} height={frozen.sourceHeight} />
      </div>
      <div className="form-grid">
        <Field label="Game build / patch">
          <Input required value={layout.gameBuild} maxLength={120} onChange={event => setLayout({ ...layout, gameBuild: event.target.value })} />
        </Field>
        <Field label="Shots in this clip">
          <Select value={layout.shotCategory} onValueChange={value => setLayout({ ...layout, shotCategory: value })}>
            {categories.map(category => <SelectOption key={category} value={category}>{category}</SelectOption>)}
          </Select>
        </Field>
      </div>
      <Toggle label="The detected player and capture areas are correct." checked={reviewed} onChange={setReviewed} />
    </div>
  </Modal>;
}

export function LayoutEditor({ frozen, profile, busy, error, save, close }: {
  frozen: any; profile: any; busy: boolean; error: string; save: (layout: any, player: Box) => void; close: () => void;
}) {
  const original = frozen.layout ?? {};
  const confirmed = !!original.configured && original.sourceWidth === frozen.sourceWidth && original.sourceHeight === frozen.sourceHeight;
  const prior = original.pluginConfiguration ?? {};
  const [boxes, setBoxes] = useState<(Box | null)[]>([
    original.gameplayRegion ?? full,
    prior.player ?? frozen.player ?? null,
    prior.meter ?? original.meterRegion ?? null,
    original.feedbackRegion ?? null,
  ]);
  const [court, setCourt] = useState<{ x: number; y: number }[]>(prior.court ?? []);
  const [marked, setMarked] = useState([
    confirmed,
    confirmed && !!prior.player,
    confirmed && !!prior.meter,
    confirmed && !!original.feedbackRegion,
    confirmed && prior.court?.length === 4,
  ]);
  const [active, setActive] = useState(0);
  const [localError, setLocalError] = useState('');
  const [layout, setLayout] = useState({
    ...original,
    evidenceMode: 'anchored',
    hudName: original.hudName ?? 'My gameplay HUD',
    gameBuild: original.gameBuild ?? '',
    purpose: !confirmed && !profile?.usesShotMeter ? 'meterOffValidation' : original.purpose ?? 'meterSupervisedTraining',
    shotCategory: original.shotCategory ?? categories[0],
  });
  const originalDraft = useRef(JSON.stringify({ boxes, court, marked, layout }));
  const changed = JSON.stringify({ boxes, court, marked, layout }) !== originalDraft.current;
  const [closeRequested, setCloseRequested] = useState(false);
  useUnsavedChanges(changed);

  const requestClose = () => {
    if (!busy) { if (changed) setCloseRequested(true); else close(); }
  };
  const drag = useRef<{ x: number; y: number; before: Box | null; marked: boolean; pointer: number; index: number } | null>(null);
  const needed = layout.purpose === 'meterOffValidation' ? [0, 1, 4, 3] : [0, 1, 2, 4, 3];
  const mismatch = layout.purpose === 'meterSupervisedTraining' ? !profile?.usesShotMeter : !!profile?.usesShotMeter;

  const point = (event: Pointer<HTMLDivElement>) => {
    const rect = event.currentTarget.getBoundingClientRect();
    return {
      x: Math.max(0, Math.min(1, (event.clientX - rect.left) / rect.width)),
      y: Math.max(0, Math.min(1, (event.clientY - rect.top) / rect.height)),
    };
  };
  const update = (index: number, box: Box | null, done: boolean) => {
    setBoxes(old => old.map((value, i) => i === index ? box : value));
    setMarked(old => old.map((value, i) => i === index ? done : value));
  };
  function move(event: Pointer<HTMLDivElement>, finish: boolean) {
    if (!drag.current || drag.current.pointer !== event.pointerId) return;
    const end = point(event);
    const start = drag.current;
    const box = {
      left: Math.min(start.x, end.x),
      top: Math.min(start.y, end.y),
      width: Math.abs(start.x - end.x),
      height: Math.abs(start.y - end.y),
    };
    if (box.width >= 1 / frozen.sourceWidth && box.height >= 1 / frozen.sourceHeight) update(start.index, box, finish);
    else if (finish) { update(start.index, start.before, start.marked); setLocalError('That selection was too small. The previous area was kept.'); }
    if (finish) { drag.current = null; event.currentTarget.releasePointerCapture(event.pointerId); }
  }
  function cancel(event: Pointer<HTMLDivElement>) {
    if (drag.current) {
      const old = drag.current;
      drag.current = null;
      update(old.index, old.before, old.marked);
      if (event.currentTarget.hasPointerCapture?.(event.pointerId)) event.currentTarget.releasePointerCapture(event.pointerId);
    }
  }

  return <>
    <Modal
      open
      wide
      title="Choose what your clip keeps"
      description="Choose an area, then draw its box on this paused frame."
      onClose={requestClose}
      footer={<>
        <span className="vision-layout-count">{needed.filter(index => marked[index]).length} of {needed.length} areas marked</span>
        <Button disabled={busy} onClick={requestClose}>Cancel</Button>
        <Button variant="primary" disabled={busy || mismatch || !layout.gameBuild.trim() || !needed.every(index => marked[index])}
          onClick={() => save({
            ...layout,
            configured: true,
            sourceWidth: frozen.sourceWidth,
            sourceHeight: frozen.sourceHeight,
            gameplayRegion: boxes[0],
            meterRegion: layout.purpose === 'meterSupervisedTraining' ? boxes[2] : null,
            feedbackRegion: boxes[3],
            pluginConfiguration: {
              version: 1,
              camera: profile.cameraView,
              playerAnchor: 'torso-appearance-v1',
              meterAnchor: 'player-relative-region-v1',
              courtAnchor: 'floor-homography-v1',
              player: boxes[1],
              meter: layout.purpose === 'meterSupervisedTraining' ? boxes[2] : null,
              court,
            },
          }, boxes[1]!)}>
          Save capture areas
        </Button>
      </>}
    >
      <div className="stack">
        {(localError || error) && <Notice tone="danger">{localError || error}</Notice>}
        <div className="form-grid">
          <Field label="HUD layout name"><Input value={layout.hudName} maxLength={80} onChange={e => setLayout({ ...layout, hudName: e.target.value })} /></Field>
          <Field label="Clip purpose">
            <Select value={layout.purpose} onValueChange={selectionValue => {
              setLayout({ ...layout, purpose: selectionValue });
              if (active === 2 && selectionValue === 'meterOffValidation') setActive(3);
            }}>
              <SelectOption value="meterSupervisedTraining">Training · meter on</SelectOption>
              <SelectOption value="meterOffValidation">Validation · meter off</SelectOption>
            </Select>
          </Field>
        </div>
        {mismatch && (
          <Notice tone="warning">
            This shot profile has the meter {profile?.usesShotMeter ? 'on' : 'off'}. Match this purpose to the actual game setting, or edit the shot profile first.
          </Notice>
        )}
        <div className="vision-region-steps">
          {needed.map(index => (
            <SelectableCard
              key={index}
              selected={active === index}
              aria-pressed={active === index}
              aria-label={`Mark ${areas[index][0]} area`}
              className="vision-region-step"
              onClick={() => { setActive(index); setLocalError(''); }}
            >
              <span className="vision-region-step-dot" style={{ background: areas[index][1] }}>
                <Icon name={marked[index] ? 'check' : 'circle'} size={14} />
              </span>
              {areas[index][0]}
            </SelectableCard>
          ))}
        </div>
        <p className="vision-area-help"><strong>{areas[active][0]}.</strong> {areas[active][2]}</p>
        {active === 4 && (
          <div className="row">
            <Button onClick={() => { setCourt([]); setMarked(old => old.map((value, index) => index === 4 ? false : value)); }}>Clear court corners</Button>
          </div>
        )}
        <div
          className="vision-mark-frame"
          onPointerDown={event => {
            if (event.button !== 0 || drag.current) return;
            if (active === 4) {
              const next = court.length === 4 ? [point(event)] : [...court, point(event)];
              setCourt(next);
              setMarked(old => old.map((value, index) => index === 4 ? next.length === 4 : value));
              return;
            }
            drag.current = { ...point(event), before: boxes[active], marked: marked[active], pointer: event.pointerId, index: active };
            event.currentTarget.setPointerCapture(event.pointerId);
            setLocalError('');
          }}
          onPointerMove={event => move(event, false)}
          onPointerUp={event => move(event, true)}
          onPointerCancel={cancel}
          onLostPointerCapture={event => { if (drag.current?.pointer === event.pointerId) cancel(event); }}
        >
          <img src={frozen.url} alt="Paused gameplay for marking capture areas" draggable={false} />
          <svg className="vision-anchor-overlay" viewBox={`0 0 ${frozen.sourceWidth} ${frozen.sourceHeight}`} role="img" aria-label="Court anchor outline">
            <polygon points={court.map(p => `${p.x * frozen.sourceWidth},${p.y * frozen.sourceHeight}`).join(' ')} fill="none" stroke="var(--accent)" strokeWidth={3} vectorEffect="non-scaling-stroke" />
            {court.map((p, i) => <circle key={i} cx={p.x * frozen.sourceWidth} cy={p.y * frozen.sourceHeight} r={6} fill="var(--accent)" />)}
          </svg>
          {boxes.map((box, index) => box && needed.includes(index) && (
            <div key={index} className={'vision-region-box' + (index === active ? ' active' : '')}
              style={{ left: box.left * 100 + '%', top: box.top * 100 + '%', width: box.width * 100 + '%', height: box.height * 100 + '%', borderColor: areas[index][1] }}>
              <span style={{ background: areas[index][1] }}>{areas[index][0]}</span>
            </div>
          ))}
        </div>
        <div className="form-grid">
          <Field label="Shots in this clip">
            <Select value={layout.shotCategory} onValueChange={v => setLayout({ ...layout, shotCategory: v })}>
              {categories.map(category => <SelectOption key={category} value={category}>{category}</SelectOption>)}
            </Select>
          </Field>
          <Field label="Game build / patch">
            <Input required value={layout.gameBuild} maxLength={120} onChange={e => setLayout({ ...layout, gameBuild: e.target.value })} />
          </Field>
        </div>
        {active !== 4 ? (
          <Disclosure title="Keyboard / precise coordinates">
            <div className="vision-coordinates">
              {(['left', 'top', 'width', 'height'] as const).map(key => (
                <Field key={key} label={`${key[0].toUpperCase() + key.slice(1)} (%)`}>
                  <Input type="number" aria-label={`${areas[active][0]} ${key} percent`} min={0} max={100} step={0.1}
                    value={num((boxes[active] ?? full)[key] * 100, 2)}
                    onChange={e => update(active, { ...(boxes[active] ?? full), [key]: +e.target.value / 100 }, false)} />
                </Field>
              ))}
            </div>
            <div className="row">
              <Button onClick={() => {
                const box = boxes[active] ?? full;
                if (![box.left, box.top, box.width, box.height].every(Number.isFinite) || box.left < 0 || box.top < 0 || box.width <= 0 || box.height <= 0 || box.left + box.width > 1.000000001 || box.top + box.height > 1.000000001) {
                  setLocalError('Keep a nonempty area inside the picture.');
                } else {
                  update(active, box, true);
                  setLocalError('');
                }
              }}>Use these coordinates</Button>
            </div>
          </Disclosure>
        ) : (
          <Disclosure title="Keyboard / court coordinates">
            {[0, 1, 2, 3].map(index => (
              <div className="form-grid" key={index}>
                {(['x', 'y'] as const).map(axis => (
                  <Field key={axis} label={`Corner ${index + 1} ${axis.toUpperCase()} (%)`}>
                    <Input type="number" min={0} max={100} step={0.1} value={(court[index]?.[axis] ?? 0) * 100}
                      onChange={event => {
                        setCourt(old => {
                          const next = Array.from({ length: 4 }, (_, i) => old[i] ?? { x: 0, y: 0 });
                          next[index] = { ...next[index], [axis]: +event.target.value / 100 };
                          return next;
                        });
                        setMarked(old => old.map((value, i) => i === 4 ? false : value));
                      }} />
                  </Field>
                ))}
              </div>
            ))}
            <div className="row">
              <Button onClick={() => setMarked(old => old.map((value, i) => i === 4 ? court.length === 4 : value))}>Use court corners</Button>
            </div>
          </Disclosure>
        )}
        <p className="subtle">{frozen.sourceWidth} × {frozen.sourceHeight} source. Areas scale with this picture.</p>
      </div>
    </Modal>
    <DiscardDialog open={closeRequested} onKeep={() => setCloseRequested(false)} onDiscard={close} />
  </>;
}
