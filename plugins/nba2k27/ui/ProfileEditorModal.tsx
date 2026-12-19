import {
  React, useState, Button, DiscardDialog, Disclosure, Field, Icon, Input, Modal, Notice,
  Select, SelectOption, Slider, Toggle, useUnsavedChanges,
} from './host.js';
import { NumberField, type Run } from './VisionShared.js';
import { suggestedCopyName } from './ShotProfile.js';

export function ProfileEditorModal({ profile, isSaved, fingerprint, run, busy, error, close }: {
  profile: any; isSaved: boolean; fingerprint: string; run: Run; busy: boolean; error: string; close: () => void;
}) {
  const defaultCopyName = suggestedCopyName(profile.name);
  const [p, setP] = useState(profile);
  const [operation, setOperation] = useState<'edit' | 'copy' | 'delete'>('edit');
  const [copyName, setCopyName] = useState(defaultCopyName);
  const [feet, setFeet] = useState(String(Math.floor(profile.heightInches / 12)));
  const [inches, setInches] = useState(String(profile.heightInches % 12));
  const [pending, setPending] = useState<(() => void) | null>(null);

  const changed = JSON.stringify(p) !== JSON.stringify(profile)
    || feet !== String(Math.floor(profile.heightInches / 12))
    || inches !== String(profile.heightInches % 12)
    || (operation === 'copy' && copyName !== defaultCopyName);
  useUnsavedChanges(changed);

  const leave = (action: () => void) => {
    if (busy) return;
    if (changed) setPending(() => action);
    else action();
  };
  const reset = () => {
    setP(profile);
    setFeet(String(Math.floor(profile.heightInches / 12)));
    setInches(String(profile.heightInches % 12));
    setCopyName(defaultCopyName);
  };
  const edit = (key: string, value: any) => setP((old: any) => ({ ...old, [key]: value }));

  return <>
    <Modal
      open
      title={operation === 'delete' ? 'Delete this shot profile?' : operation === 'copy' ? 'Duplicate shot profile' : isSaved ? 'Edit shot profile' : 'Create a shot profile'}
      onClose={() => leave(close)}
      wide={operation === 'edit'}
      description={operation === 'delete' ? 'The saved shot profile will be removed. Recorded clips remain on disk.' : 'Match the player and custom jump shot you use in NBA 2K27.'}
      footer={<>
        <Button disabled={busy} onClick={() => leave(close)}>{operation === 'delete' ? 'Keep profile' : 'Cancel'}</Button>
        <Button variant={operation === 'delete' ? 'danger' : 'primary'} disabled={busy} onClick={() => {
          if (operation === 'delete') void run('profileDelete', { id: p.id }, close);
          else if (operation === 'copy') void run('profileDuplicate', { id: p.id, name: copyName }, close);
          else void run('profileSave', { profile: { ...p, heightInches: feet === '' || inches === '' ? null : +feet * 12 + +inches }, expectedFingerprint: fingerprint }, close);
        }}>
          {operation === 'delete' ? 'Delete profile' : operation === 'copy' ? 'Create copy' : 'Save shot profile'}
        </Button>
      </>}
    >
      <div className="stack">
        {error && <Notice tone="danger">{error}</Notice>}
        {operation === 'delete' ? (
          <p>Delete <strong>{profile.name}</strong> from AccessRelay Studio?</p>
        ) : operation === 'copy' ? (
          <Field label="Copy name"><Input maxLength={80} value={copyName} onChange={e => setCopyName(e.target.value)} /></Field>
        ) : (
          <>
            <Field label="Shot profile name">
              <Input value={p.name} maxLength={80} autoFocus placeholder="For example, Stretch Big" onChange={e => edit('name', e.target.value)} />
            </Field>
            <div className="form-grid">
              <Field label="Camera">
                <Select value={p.cameraView} onValueChange={v => edit('cameraView', v)}>
                  {['2K', '2K Low', '2K Legacy'].map(camera => <SelectOption key={camera} value={camera}>{camera}</SelectOption>)}
                </Select>
              </Field>
            </div>
            <Toggle
              label="Visibility for Shots (shot meter on)"
              description="Live meter assistance requires the shot meter enabled in NBA 2K27. Meter-off evaluation has a separate capture purpose."
              checked={p.usesShotMeter}
              onChange={value => { edit('usesShotMeter', value); if (!value) edit('meterReleaseType', ''); }}
            />
            <Disclosure title="Jump shot &amp; training details (optional)">
              <div className="stack">
                <Field label="Gamertag" hint="Only needed for automatic pose/capture setup. Match the displayed text and capitalization.">
                  <Input value={p.gamertag ?? ''} maxLength={32} onChange={e => edit('gamertag', e.target.value)} />
                </Field>
                <div className="form-grid">
                  <div className="vision-height-fields">
                    <Field label="Height feet"><Input type="number" min={3} max={9} step={1} value={feet} onChange={e => setFeet(e.target.value)} /></Field>
                    <Field label="Height inches"><Input type="number" min={0} max={11} step={1} value={inches} onChange={e => setInches(e.target.value)} /></Field>
                  </div>
                  <NumberField label="Three-point rating" min={0} max={100} value={p.threePointRating} onChange={v => edit('threePointRating', v)} />
                  <Field label="Release Speed">
                    <Select value={p.shotSpeed} onValueChange={v => edit('shotSpeed', +v)}>
                      {[1, 2, 3, 4].map(speed => (
                        <SelectOption key={speed} value={speed}>{speed} / 4{speed === 1 ? ' · slowest' : speed === 4 ? ' · fastest' : ''}</SelectOption>
                      ))}
                    </Select>
                  </Field>
                  {p.usesShotMeter && (
                    <Field label="Shot Timing Visual Cue">
                      <Input value={p.meterReleaseType} maxLength={120} placeholder="Optional (e.g., Push, Set Point, Release)"
                        onChange={e => edit('meterReleaseType', e.target.value)} />
                    </Field>
                  )}
                  {([['base', 'Base'], ['upperRelease1', 'Upper Release 1'], ['upperRelease2', 'Upper Release 2']] as const).map(([key, label]) => (
                    <Field label={label} key={key}><Input value={p[key]} maxLength={120} onChange={e => edit(key, e.target.value)} /></Field>
                  ))}
                  <Field label="Animation Blending" valueText={`${p.release1Percent}% / ${100 - p.release1Percent}%`}>
                    <div className="vision-blend"><span>{p.release1Percent}% release 1</span><span>{100 - p.release1Percent}% release 2</span></div>
                    <Slider aria-label="Upper release 1 allocation" min={0} max={100} value={p.release1Percent}
                      onChange={e => edit('release1Percent', +e.target.value)} />
                  </Field>
                </div>
              </div>
            </Disclosure>
            {isSaved && (
              <div className="vision-profile-tools">
                <Button variant="ghost" disabled={busy} onClick={() => leave(() => setOperation('copy'))}><Icon name="copy" size={16} />Duplicate saved profile</Button>
                <Button variant="danger" disabled={busy} onClick={() => leave(() => setOperation('delete'))}><Icon name="trash" size={16} />Delete saved profile</Button>
              </div>
            )}
          </>
        )}
      </div>
    </Modal>
    <DiscardDialog open={pending !== null} onKeep={() => setPending(null)} onDiscard={() => {
      const action = pending; setPending(null); reset(); action?.();
    }} />
  </>;
}
