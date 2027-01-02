import {
  React, useEffect, useRef, useState, Badge, Button, Card, DiscardDialog, Disclosure,
  EmptyState, Field, GameplayPreview, Icon, Input, MetricGrid, MetricTile, Notice,
  ProfilePicker, Select, SelectOption, StatusText, Tabs,
  hasUnsavedChanges, type VisionWorkspaceProps,
} from './host.js';
import { MeterAssistance, meterArguments } from './MeterAssistance.js';
import { findGameMode, initialConfig } from './ShotProfile.js';
import { AnchorOverlay, NumberField, areas, categories, fresh, num, type Run } from './VisionShared.js';
import { ProfileEditorModal } from './ProfileEditorModal.js';
import { AutomaticCaptureReview, LayoutEditor } from './CaptureReviewModals.js';
import { ClipReviewPanel } from './ClipReviewPanel.js';
import { nbaPluginStyles } from './pluginStyles.js';

import { ProfileManager, useVersions } from './Profiles.js';
import { Calibration } from './Performance.js';
import { ShotReview } from './Review.js';
import { GameModes } from './GameModes.js';

const tools = [
  { id: 'settings', label: 'Game Settings' },
  { id: 'profile', label: 'Shot Profile' },
  { id: 'meter', label: 'Shot Stick' },
  { id: 'modes', label: 'Game Modes' },
  { id: 'dashboard', label: 'Dashboard' },
  { id: 'calibration', label: 'Calibration' },
  { id: 'feedback', label: 'Analytics' },
  { id: 'review', label: 'Shot Review' },
  { id: 'diagnostics', label: 'Diagnostics' },
];

export function Nba2K27VisionWorkspace(props: VisionWorkspaceProps) {
  const versions = useVersions(props.mode === 'training' ? undefined : props.state);
  const [method, setMethod] = useState('settings');
  const [revision, setRevision] = useState(0);
  const [editor, setEditor] = useState<any>(null);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [copying, setCopying] = useState(false);
  const [pendingAction, setPendingAction] = useState<(() => void) | null>(null);
  const s = props.status ?? props.state?.status ?? {};
  const session = s.session ?? {};
  const profile = props.state?.selectedProfile;
  const activeGameMode = findGameMode(initialConfig(props.state?.settings, props.state?.assistance).gameMode) ?? findGameMode('street-kings')!;
  const diagnostic = s.diagnosticRecording;
  const recordingDiagnostics = !!diagnostic?.isRecording;
  const savingDiagnostics = !!diagnostic && !diagnostic.isRecording && !diagnostic.isFinalized;
  const modalLocked = !!s.stopping || (!!diagnostic && !diagnostic.isFinalized) || !!s.training?.isRecording;
  const profileSwitchBlocked = !!s.stopping || recordingDiagnostics || savingDiagnostics || !!s.training?.isRecording || busy;

  // A tab only shows a tool. It never stops, starts or configures one.
  // Leaving the meter page cancels a start that is still under way, so that one case waits.
  const [starting, setStarting] = useState(false);
  const [waitingTab, setWaitingTab] = useState<string | null>(null);
  useEffect(() => {
    if (starting || waitingTab === null) return;
    openTab(waitingTab); setWaitingTab(null);
  }, [starting, waitingTab]);
  const openTab = (next: string, selected = props.state?.selectedProfile) => {
    if (starting) { setWaitingTab(next); return; }
    setEditor(next === 'profile' ? (selected ? { ...selected } : fresh()) : null);
    setCopying(false);
    setError('');
    setMethod(next);
  };

  const guardDraft = (action: () => void) => {
    if (hasUnsavedChanges()) setPendingAction(() => action);
    else action();
  };

  const savedId = props.state?.selectedProfile?.id;
  useEffect(() => {
    if (method === 'profile' && savedId)
      setEditor(props.state?.selectedProfile);
  }, [savedId]);

  const switchProfile = async (id: string) => {
    if (!id || id === profile?.id) return;
    setBusy(true); setError('');
    try { await props.command('profileSelect', { id, restart: !!session.running }); }
    catch (e) { setError(e instanceof Error ? e.message : String(e)); }
    finally { setBusy(false); }
  };

  const duplicateProfile = async () => {
    if (!profile) return;
    setBusy(true); setError('');
    try {
      await props.command('profileDuplicate', { id: profile.id, name: profile.name, restart: !!session.running });
      setCopying(false);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally { setBusy(false); }
  };

  // Training owns clip recording and review regardless of the selected Live
  // assistance method. Opening training must never configure or enable output.
  if (props.mode === 'training') return <TrainingWorkspace {...props} includeStyles />;

  return <div className="page-stack">
    <style>{nbaPluginStyles}</style>
    <Tabs
      value={method}
      onChange={next => {
        if (busy) return;
        if (next === method) { setWaitingTab(null); return; }
        guardDraft(() => openTab(next));
      }}
      ariaLabel="NBA 2K27 tools"
      items={tools}
    />
    {waitingTab && <StatusText live>Opening {tools.find(tool => tool.id === waitingTab)?.label} when Auto-assistance has started.</StatusText>}
    {method === 'calibration' && <Calibration {...props} />}
    {method === 'review' && <ShotReview {...props} />}
    {method === 'profile' && (
      <>
        <Card title="Profile presets" description="Switch, create, or duplicate presets for different builds, modes, or jump shots.">
          <div className="meter-profile-row">
            <ProfilePicker
              label="Shot profile"
              value={profile?.id ?? ''}
              disabled={profileSwitchBlocked}
              options={[{ id: '', name: 'Choose a shot profile', disabled: true }, ...(props.state?.profiles ?? [])]}
              onSelect={id => guardDraft(() => { void switchProfile(id); })}
              onCreate={() => guardDraft(() => { setCopying(false); setError(''); setEditor(fresh()); })}
            />
            <Button disabled={!profile || profileSwitchBlocked} onClick={() => setCopying(true)}><Icon name="copy" size={16} />Duplicate</Button>
          </div>
          {copying && profile && (
            <div className="meter-profile-row meter-copy-row">
              <p className="subtle">Duplicate <strong>{profile.name}</strong>?</p>
              <Button variant="primary" disabled={profileSwitchBlocked} busy={busy} onClick={() => { void duplicateProfile(); }}>Save copy</Button>
              <Button disabled={busy} onClick={() => setCopying(false)}>Cancel</Button>
            </div>
          )}
          {profile && (
            <p className="subtle meter-profile-summary">{activeGameMode.label} ({activeGameMode.isOnline ? 'Online' : 'Offline'}) · {profile.cameraView} camera · {profile.usesShotMeter ? 'Meter on' : 'Meter off'}</p>
          )}
        </Card>
        <ProfileManager {...props} {...versions} busy={busy} setBusy={setBusy} />
      </>
    )}
    {method === 'modes' && <GameModes {...props} />}
    {method !== 'modes' && method !== 'profile' && method !== 'calibration' && method !== 'review' && (
      <MeterAssistance key={revision} {...props} page={method} onStarting={setStarting} />
    )}
    <DiscardDialog open={pendingAction !== null} onKeep={() => setPendingAction(null)} onDiscard={() => {
      const next = pendingAction; setPendingAction(null); setRevision(value => value + 1); next?.();
    }} />
    {editor && (
      <ProfileEditorModal
        key={editor.id + ":" + (props.state?.selectedFingerprint ?? "")}
        profile={props.state?.selectedProfile?.id === editor.id ? props.state.selectedProfile : editor}
        isSaved={(props.state?.profiles ?? []).some((p: any) => p.id === editor.id)}
        fingerprint={editor.id === props.state?.selectedProfile?.id ? props.state?.selectedFingerprint : ''}
        settings={props.state?.settings}
        status={s}
        command={props.command}
        assistance={props.state?.assistance}
        supportsProfileControls={props.state?.supportsProfileControls}
        page saveControlsOnCreate
        locked={modalLocked}
        busy={busy}
        error={error}
        close={() => { setEditor(props.state?.selectedProfile ? { ...props.state.selectedProfile } : fresh()); setError(''); }}
        run={async (action, args, done) => {
          setBusy(true); setError('');
          try { const result = await props.command(action, args); await done?.(result); return result; }
          catch (e) { setError(e instanceof Error ? e.message : String(e)); }
          finally { setBusy(false); }
        }}
      />
    )}
  </div>;
}

function TrainingWorkspace({ state = {}, status, command, mode, captureWindow, includeStyles = false }: VisionWorkspaceProps & { includeStyles?: boolean }) {
  const [tab, setTab] = useState('capture');
  const [busy, setBusy] = useState('');
  const [error, setError] = useState('');
  const [editor, setEditor] = useState<any>(null);
  const [frozen, setFrozen] = useState<any>(null);
  const [review, setReview] = useState<any>(state?.review);
  const [epochs, setEpochs] = useState(20);
  const [trainingDevice, setTrainingDevice] = useState('cpu');
  const [nextAction, setNextAction] = useState<(() => void) | null>(null);
  const [draftEpoch, setDraftEpoch] = useState(0);
  const savedGamertag = String(state?.assistance?.gameSettings?.gamertag ?? state?.settings?.pluginAssistance?.gamertag ?? state?.selectedProfile?.gamertag ?? '');
  const showsLastName = !!findGameMode(initialConfig(state?.settings, state?.assistance).gameMode)?.showsLastName;
  const [gamertagDraft, setGamertagDraft] = useState(savedGamertag);
  useEffect(() => { setGamertagDraft(savedGamertag); }, [savedGamertag]);

  const transition = (action: () => void) => { if (hasUnsavedChanges()) setNextAction(() => action); else action(); };
  const s = status ?? state?.status ?? {};
  const session = s.session ?? {};
  const direct = (s.xbox ?? state?.xbox)?.direct === true;
  const training = s.training ?? {};
  const profile = state?.selectedProfile;
  const selectedSourceId = s.selectedSourceId ?? state?.selectedSourceId ?? '';
  const locked = !!session.running || !!s.stopping;
  const saving = !!training.hasTake && !training.isFinalized;
  const recording = !!training.isRecording;
  const job = s.trainingJob ?? state.trainingJob ?? {};
  const working = !!busy || !!s.busy || job.state === 'running';
  const context = !!profile && !!selectedSourceId;
  const ready = (s.captureLayoutConfirmed ?? !!state?.settings?.trainingCapture?.configured)
    && (mode !== 'training' || ['automatic', 'anchored'].includes(state?.settings?.trainingCapture?.evidenceMode));
  const recordHint = !profile ? 'Choose a saved shot profile first.'
    : !selectedSourceId ? (s.xbox?.direct ? 'Connect your Xbox first.' : 'Choose a capture source first.')
    : !ready ? 'Detect the NBA capture areas before recording.'
    : saving ? 'The previous clip is finishing.'
    : working ? 'Another vision action is finishing.'
    : 'Save up to 10 seconds of gameplay and controller input.';

  useEffect(() => setReview(state?.review), [state?.review]);
  const seenProposal = useRef('');
  useEffect(() => {
    const proposal = s.captureProposal;
    if (proposal?.token && proposal.token !== seenProposal.current) {
      seenProposal.current = proposal.token;
      setFrozen(proposal);
    }
  }, [s.captureProposal]);

  const run: Run = async (action, args, done) => {
    setError(''); setBusy(action);
    try { const result = await command(action, args); await done?.(result); return result; }
    catch (e) { setError(e instanceof Error ? e.message : String(e)); return undefined; }
    finally { setBusy(''); }
  };

  return <div className="page-stack vision-page">
    {includeStyles && <style>{nbaPluginStyles}</style>}
    {mode === 'training' && (
      <Tabs
        value={tab}
        onChange={next => { if (next !== tab) transition(() => setTab(next)); }}
        ariaLabel="Training workspace"
        items={[
          { id: 'capture', label: 'Record Clips' },
          { id: 'clips', label: 'Clips & Review' },
          { id: 'train', label: 'Train Model' },
        ]}
      />
    )}
    {error && <Notice tone="danger">{error}</Notice>}

    {(tab === 'capture') && (
      <Card title="Your player and game" description="One setup keeps your jump shot and camera together.">
        <div className="vision-context-grid">
          <ProfilePicker
            label="Shot profile"
            value={profile?.id ?? ''}
            disabled={locked || working}
            options={[{ id: '', name: 'Choose a shot profile', disabled: true }, ...(state?.profiles ?? [])]}
            onSelect={id => transition(() => run('profileSelect', { id }))}
            onCreate={() => setEditor(fresh())}
          />
          <Button variant="ghost" disabled={!profile || saving || recording || !!s.stopping || (!!s.diagnosticRecording && !s.diagnosticRecording.isFinalized) || working} onClick={() => setEditor({ ...profile })}>
            <Icon name="pencil" size={16} />Edit
          </Button>
        </div>
        {profile && (
          <div className="vision-summary">
            <span>{profile.isOnline ? 'Online' : 'Offline'}</span>
            {profile.heightInches > 0 && <span>{Math.floor(profile.heightInches / 12)}′ {profile.heightInches % 12}″{profile.wingspanInches && profile.wingspanInches !== profile.heightInches ? ` · ${Math.floor(profile.wingspanInches / 12)}′ ${profile.wingspanInches % 12}″ wingspan` : ''} · {profile.threePointRating} three-point</span>}
            {profile.base && <span>{profile.base}</span>}
            <span>{profile.cameraView} camera</span>
            <Badge tone="mint">{profile.usesShotMeter ? 'Meter on' : 'Meter off'}</Badge>
          </div>
        )}
      </Card>
    )}

    {mode === 'training' && tab === 'capture' && <>
      {s.tracking && <Notice tone={s.tracking.valid ? 'info' : 'warning'}>{s.tracking.message}</Notice>}
      <div className="vision-capture-grid">
        <section className="vision-preview">
          <div className="vision-preview-head">
            <div>
              {direct ? <h2>Xbox recording</h2> : <>
                <p className="eyebrow">Gameplay preview</p>
                <h2>{session.running ? 'Your live view' : 'Check the picture first'}</h2>
              </>}
            </div>
            <div className="vision-preview-actions">
              {locked ? (
                <Button active={!!session.running} aria-pressed={undefined} onClick={() => run('stop')}><Icon name="stop" size={16} />{direct ? 'Stop capture' : 'Stop preview'}</Button>
              ) : (
                <Button active={false} aria-pressed={undefined} disabled={!context || working} busy={busy === 'start'} onClick={() => run('start', { loadModel: false })}>
                  <Icon name="play" size={17} />{direct ? 'Start capture' : 'Start preview'}
                </Button>
              )}
              {recording ? (
                <Button active={true} aria-pressed={undefined} aria-label="Stop training clip recording" onClick={() => run('recordStop')}>
                  <Icon name="stop" size={16} />Stop recording
                </Button>
              ) : (
                <Button active={false} aria-pressed={undefined} disabled={!context || !ready || working || saving} busy={busy === 'recordStart'}
                  title={recordHint} aria-describedby="vision-recording-hint" onClick={() => run('recordStart')}>
                  <Icon name="circle" size={16} />Record training clip
                </Button>
              )}
            </div>
          </div>
          <div className="vision-recording-state" id="vision-recording-hint" role="status">
            <Icon name={recording ? 'circle' : training.isComplete ? 'check' : 'info'} size={16} />
            <span>{recording
              ? `Recording · ${(training.storedFrames ?? 0).toLocaleString()} frames written`
              : saving ? 'Saving your training clip…'
              : training.isComplete ? `Clip saved · ${(training.storedFrames ?? 0).toLocaleString()} frames`
              : ready ? 'Viewing only · Use Record training clip to save footage.'
              : recordHint}</span>
          </div>
          {!direct && <div className="vision-stage">
            {captureWindow?.detached ? (
              <div className="vision-stage-empty">
                <p>Capture is open in a separate window.</p>
                <Button onClick={() => { void captureWindow.attach?.().catch(e => setError(String(e.message))); }}>Bring back</Button>
              </div>
            ) : s.preview?.url ? (
              <>
                <img src={s.preview.url} alt={session.running ? 'Live gameplay capture' : 'Last captured gameplay preview'} />
                {s.tracking && <AnchorOverlay tracking={s.tracking} width={s.preview.sourceWidth} height={s.preview.sourceHeight} />}
              </>
            ) : (
              <div className="vision-stage-empty">
                <span><Icon name="camera" size={40} /></span>
                <h3>Your gameplay belongs here</h3>
                <p>{context ? 'Start a preview to check the picture before recording.' : (s.xbox?.direct ? 'Choose a shot profile and connect your Xbox.' : 'Choose a shot profile and the window showing Remote Play.')}</p>
                {!profile && <Button onClick={() => setEditor(fresh())}>Create a shot profile</Button>}
              </div>
            )}
          </div>}
          <div className="vision-preview-foot">
            <span>{direct ? (session.captureWidth ? session.captureWidth + ' × ' + session.captureHeight : 'Xbox player') : s.preview?.sourceWidth ? `${s.preview.sourceWidth} × ${s.preview.sourceHeight}` : 'Source resolution appears here'}</span>
            <span>{session.frames ? `${session.frames.toLocaleString()} frames viewed` : 'Viewing alone does not save footage'}</span>
          </div>
        </section>

        <div className="vision-aside">
          <Card title="Capture areas" description={state?.settings?.trainingCapture?.configured && state.settings.trainingCapture.evidenceMode === 'anchored'
            ? 'Manual appearance setup; player identity is not verified.'
            : showsLastName
              ? `Detect your player by Last Name (${profile?.lastName || 'add it in Edit profile'}) and body joints.`
              : 'Detect your player by gamertag and body joints.'}>
            <div className="stack">
              <div className="vision-areas">
                {[areas[1], areas[2], areas[4], areas[3]].map(([label, color]) => (
                  <div key={label}><i style={{ background: color }} />{label}<Icon name={ready ? 'check' : 'circle'} size={15} /></div>
                ))}
              </div>
              <Field label="Gamertag">
                <div className="meter-profile-row">
                  <Input value={gamertagDraft} maxLength={32} disabled={!profile || locked || working || saving}
                    placeholder="Your displayed gamertag" onChange={e => setGamertagDraft(e.target.value)} />
                  {gamertagDraft.trim() !== savedGamertag.trim() && (
                    <Button disabled={!profile || locked || working || saving} busy={busy === 'signalConfigure'}
                      onClick={() => run('signalConfigure', {
                        ...meterArguments({
                          ...initialConfig(state?.settings, state?.assistance),
                          enabled: !!profile?.usesShotMeter && !!state?.settings?.pluginAssistance?.enabled,
                          gamertag: gamertagDraft.trim(),
                        }, state?.settings ?? {}),
                        controlsOnly: true, profileId: profile.id, restart: false,
                      })}>
                      Save gamertag
                    </Button>
                  )}
                </div>
              </Field>
              <Button disabled={!context || !savedGamertag.trim() || locked || working || saving} busy={busy === 'detectAreas'}
                onClick={() => run('detectAreas', undefined, result => { if (result?.token) setFrozen(result); })}>
                <Icon name="search" size={17} />Detect capture areas
              </Button>
              <Disclosure title="Manual capture setup">
                <Button disabled={!context || working || saving} onClick={() => run('freeze', { nextShot: !!profile?.usesShotMeter }, result => setFrozen(result))}>
                  Open manual setup
                </Button>
              </Disclosure>
            </div>
          </Card>

          <Card
            title={recording ? 'Recording your clip' : saving ? 'Saving your clip' : training.isComplete ? 'Your last clip is saved' : 'Record evidence'}
            description={recording ? 'Return to Remote Play. Keep playing through the shot feedback.'
              : saving ? 'Images and controller samples are being finalized.'
              : training.isComplete ? `${training.storedFrames?.toLocaleString() ?? 0} synchronized frames saved.`
              : 'Full gameplay and controller input. Up to 10 seconds.'}
          >
            <div className="stack">
              {recording ? (
                <Button active={true} aria-pressed={undefined} onClick={() => run('recordStop')}><Icon name="stop" size={17} />Stop recording</Button>
              ) : (
                <Button active={false} aria-pressed={undefined} disabled={!context || !ready || working || saving} busy={busy === 'recordStart'} onClick={() => run('recordStart')}>
                  <Icon name="circle" size={16} />Record a clip
                </Button>
              )}
              {training.isComplete && (
                <Button disabled={working} onClick={() => run('reviewOpen', { latest: true }, result => { if (result) { setReview(result); setTab('clips'); } })}>
                  <Icon name="eye" size={17} />Review last clip
                </Button>
              )}
              {!!training.droppedFrames && <StatusText>{training.droppedFrames.toLocaleString()} capture frames dropped.</StatusText>}
              {training.hasTake && training.isFinalized && !training.isComplete && (
                <Notice tone="warning">This clip is incomplete. Retained evidence is available in its folder.</Notice>
              )}
              {training.hasTake && <Button variant="ghost" onClick={() => run('openClipFolder')}><Icon name="folder" size={16} />Open clip folder</Button>}
            </div>
          </Card>
        </div>
      </div>
      {s.notice && <StatusText live className="vision-status-line"><Icon name="info" size={17} />{s.notice}</StatusText>}
      <Disclosure title="How clips become training evidence">
        <p className="subtle">Meter-on footage records progression, tempo, and later shot feedback. Meter-off validation uses a separate purpose and the actual meter-off setup.</p>
        <p className="subtle">The full gameplay scene and controller trace are retained. Review player framing, shot coverage, and target phases before training.</p>
      </Disclosure>
    </>}

    {mode === 'training' && tab === 'clips' && <>
      <Card
        title="Find a useful moment"
        description="Review the player, meter, and shot feedback on one timeline."
        actions={<div className="button-group">
          <Button disabled={!training.isComplete || working} onClick={() => transition(() => run('reviewOpen', { latest: true }, result => result && setReview(result)))}>Open last clip</Button>
          <Button variant="primary" disabled={working} onClick={() => transition(() => run('reviewOpen', {}, result => result && setReview(result)))}>
            <Icon name="folder" size={17} />Open a clip
          </Button>
        </div>}
      >
        {review?.preparation && (
          <StatusText>{review.preparation.retainedFrameCount} of {review.preparation.sourceFrameCount} frames have usable player crops. Excluded frames remain in the original clip.</StatusText>
        )}
        {!review && (
          <EmptyState icon="camera" title="Give every shot some context" description="Open a completed clip to inspect its regions, mark shot intervals, and save reviewed labels." />
        )}
      </Card>
      {review && <ClipReviewPanel key={review.token + ':' + draftEpoch} review={review} busy={working} save={labels => run('reviewSave', { token: review.token, labels })} />}
    </>}

    {mode === 'training' && tab === 'train' && (
      <Card title="Train NBA 2K27 model" description={profile ? profile.name : 'Choose a shot profile in Record clips first.'}>
        <div className="stack">
          <div className="form-grid">
            <Field label="Training device">
              <Select value={trainingDevice} disabled={working} onValueChange={setTrainingDevice}>
                <SelectOption value="cpu">CPU</SelectOption>
                <SelectOption value="cuda">NVIDIA GPU · CUDA</SelectOption>
              </Select>
            </Field>
            <NumberField label="Training passes (epochs)" min={1} max={200} value={epochs} disabled={working} onChange={setEpochs} />
          </div>
          <p className="subtle">Use reviewed meter-on training clips, meter-off validation clips, and a separate meter-off clip saved as Configuration reference.</p>
          <div className="button-group">
            {job.state === 'running' ? (
              <Button variant="danger" onClick={() => run('trainingCancel')}>Stop training</Button>
            ) : (
              <Button variant="primary" disabled={locked || working || !profile} onClick={() => run('trainingStart', { epochs, device: trainingDevice })}>Train and validate</Button>
            )}
            {job.result?.trainingSucceeded && <Button disabled={locked || working} onClick={() => run('trainingImport')}>Import candidate for observation</Button>}
            {job.directory && <Button onClick={() => run('trainingOpenFolder')}>Open results folder</Button>}
          </div>
          {job.message && <Notice tone={job.state === 'failed' ? 'danger' : job.state === 'running' ? 'info' : 'success'}>{job.message}</Notice>}
          {job.result?.validationError && <Notice tone="warning">{job.result.validationError}</Notice>}
          {job.result?.metrics && (
            <MetricGrid columns={2}>
              <MetricTile label="Timing error p99" value={num(job.result.metrics.timingP99ms)} unit="ms" />
              <MetricTile label="Target shot coverage" value={num(job.result.metrics.targetShotCoverage * 100)} unit="%" />
            </MetricGrid>
          )}
          {job.result && <p className="subtle">This is an experimental candidate. Held-out evaluation and hardware timing remain separate.</p>}
        </div>
      </Card>
    )}

    {editor && (
      <ProfileEditorModal
        key={editor.id}
        profile={editor}
        isSaved={(state?.profiles ?? []).some((p: any) => p.id === editor.id)}
        fingerprint={editor.id === profile?.id ? state?.selectedFingerprint : ''}
        settings={state?.settings}
        assistance={state?.assistance}
        supportsProfileControls={state?.supportsProfileControls}
        locked={saving || recording || !!s.stopping || (!!s.diagnosticRecording && !s.diagnosticRecording.isFinalized)}
        run={run}
        busy={working}
        error={error}
        close={() => setEditor(null)}
      />
    )}
    {frozen?.automatic && (
      <AutomaticCaptureReview
        frozen={frozen}
        busy={working}
        error={error}
        close={() => run('layoutCancel', undefined, () => setFrozen(null))}
        save={layout => run('layoutSave', { token: frozen.token, layout, player: frozen.player }, () => setFrozen(null))}
      />
    )}
    {frozen && !frozen.automatic && (
      <LayoutEditor
        frozen={frozen}
        profile={profile}
        busy={working}
        error={error}
        close={() => setFrozen(null)}
        save={(layout, player) => run('layoutSave', { token: frozen.token, layout, player }, () => setFrozen(null))}
      />
    )}
    <DiscardDialog open={nextAction !== null} onKeep={() => setNextAction(null)} onDiscard={() => {
      const action = nextAction; setNextAction(null); setDraftEpoch(value => value + 1); action?.();
    }} />
  </div>;
}
