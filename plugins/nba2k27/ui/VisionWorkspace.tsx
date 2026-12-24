import {
  React, useEffect, useRef, useState, Badge, Button, Card, DataTable, DiscardDialog, Disclosure,
  EmptyState, Field, GameplayPreview, Icon, Input, MetricGrid, MetricTile, Modal, Notice,
  ProfilePicker, Select, SelectOption, StatusText, Tabs, Toggle, ControllerTrainer,
  hasUnsavedChanges, useUnsavedChanges, type VisionWorkspaceProps,
} from './host.js';
import { MeterAssistance, meterArguments } from './MeterAssistance.js';
import { findGameMode, initialConfig } from './ShotProfile.js';
import { AnchorOverlay, NumberField, areas, categories, fresh, num, type Run } from './VisionShared.js';
import { ProfileEditorModal } from './ProfileEditorModal.js';
import { AutomaticCaptureReview, LayoutEditor } from './CaptureReviewModals.js';
import { DribbleMoves } from './DribbleMoves.js';
import { ClipReviewPanel } from './ClipReviewPanel.js';
import { nbaPluginStyles } from './pluginStyles.js';

const tools = [
  { id: 'meter', label: 'Shot meter' },
  { id: 'animation', label: 'Animation model' },
  { id: 'trainer', label: 'Lua shot trainer' },
  { id: 'dribble', label: 'Dribble moves' },
];

export function Nba2K27VisionWorkspace(props: VisionWorkspaceProps) {
  const [method, setMethod] = useState(props.state?.settings?.pluginAssistance?.enabled === false ? 'animation' : 'meter');
  const [editor, setEditor] = useState<any>(null);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [pendingMethod, setPendingMethod] = useState<string | null>(null);
  const s = props.status ?? props.state?.status ?? {};
  const modalLocked = !!s.stopping || (!!s.diagnosticRecording && !s.diagnosticRecording.isFinalized) || !!s.training?.isRecording;

  // A tab only shows a tool. It never stops, starts or configures one.
  // Leaving the meter page cancels a start that is still under way, so that one case waits.
  const [starting, setStarting] = useState(false);
  const [waitingTab, setWaitingTab] = useState<string | null>(null);
  useEffect(() => {
    if (starting || waitingTab === null) return;
    setMethod(waitingTab); setWaitingTab(null);
  }, [starting, waitingTab]);
  const openTab = (next: string) => { if (starting) setWaitingTab(next); else setMethod(next); };

  // Training owns clip recording and review regardless of the selected Live
  // assistance method. Opening training must never configure or enable output.
  if (props.mode === 'training') return <AnimationWorkspace {...props} includeStyles />;

  return <div className="page-stack">
    <style>{nbaPluginStyles}</style>
    <Tabs
      value={method}
      onChange={next => {
        if (next === method) { setWaitingTab(null); return; }
        if (hasUnsavedChanges()) setPendingMethod(next); else openTab(next);
      }}
      ariaLabel="NBA 2K27 tools"
      items={tools}
    />
    {waitingTab && <StatusText live>Opening {tools.find(tool => tool.id === waitingTab)?.label} when Auto-assistance has started.</StatusText>}
    {error && <Notice tone="danger">{error}</Notice>}
    {method === 'meter' ? (
      <MeterAssistance {...props} onStarting={setStarting} editProfile={profile => setEditor(profile ? { ...profile } : fresh())} />
    ) : method === 'animation' ? (
      <AnimationWorkspace {...props} />
    ) : method === 'dribble' ? (
      <DribbleMoves controller={props.controller} status={s} settings={props.state?.settings} />
    ) : (
      <NbaLuaShotTrainer controller={props.controller} />
    )}
    <DiscardDialog open={pendingMethod !== null} onKeep={() => setPendingMethod(null)} onDiscard={() => {
      const next = pendingMethod; setPendingMethod(null); if (next) openTab(next);
    }} />
    {editor && (
      <ProfileEditorModal
        key={editor.id}
        profile={editor}
        isSaved={(props.state?.profiles ?? []).some((p: any) => p.id === editor.id)}
        fingerprint={editor.id === props.state?.selectedProfile?.id ? props.state?.selectedFingerprint : ''}
        settings={props.state?.settings}
        status={s}
        command={props.command}
        assistance={props.state?.assistance}
        supportsProfileControls={props.state?.supportsProfileControls}
        saveControlsOnCreate={method === 'meter'}
        locked={modalLocked}
        busy={busy}
        error={error}
        close={() => setEditor(null)}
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

function NbaLuaShotTrainer({ controller }: { controller?: VisionWorkspaceProps['controller'] }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [message, setMessage] = useState('');
  if (!controller || !ControllerTrainer) {
    return <Card title="Lua shot trainer"><p className="subtle">Controller scripting integration is unavailable in this host.</p></Card>;
  }
  const packs: any[] = controller.state?.trainerPacks || controller.state?.gamePacks || [];
  const profile = controller.state?.activeProfile;
  const current = profile?.gamePack;
  const trainers = packs.filter(item => item.manifest?.controllerTrainer && (item.manifest?.gameId === 'nba2k27' || item.manifest?.id === 'nba2k27'));
  // A newer package can coexist with recordings pinned to an earlier, verified trainer.
  const pinned = trainers.find(item => current?.id === item.manifest.id && current?.version === item.manifest.version && current?.manifestSha256 === item.manifestSha256);
  const pack = pinned || trainers[0];
  if (!pack) {
    return <Card title="Lua shot trainer"><p className="subtle">Reinstall or refresh the NBA 2K27 add-on to enable the Lua shot trainer.</p></Card>;
  }
  const setup = async () => {
    setBusy(true); setError(''); setMessage('');
    try {
      const result = await controller.command('packCreateSetup', { key: pack.key, values: {} });
      setMessage(result?.message || 'NBA 2K27 controller profile created. Select a shot below to record your baseline.');
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); }
    finally { setBusy(false); }
  };

  return <div className="page-stack">
    {error && <Notice tone="danger">{error}</Notice>}
    {message && <Notice tone="success">{message}</Notice>}
    {!pinned ? (
      <Card title="Lua shot trainer" description="Record Standing Still, Off-Dribble, and Fade-Away physical baselines into standalone Lua scripts and tune timing/tempo from feedback.">
        <div className="stack">
          <p className="subtle">Active controller profile: <strong>{profile?.name || 'None'}</strong>. Creating a trainer profile keeps your existing controller profiles intact.</p>
          <Button variant="primary" busy={busy} onClick={() => void setup()}>Create NBA 2K27 trainer profile</Button>
        </div>
      </Card>
    ) : (
      <ControllerTrainer
        key={pack.key + ':' + profile.id}
        state={controller.state}
        status={controller.status}
        command={controller.command}
        pack={pack}
        actionName="shot"
        recordingHelp="Record one complete shot, then release the shot button or return the right stick to center. Only the selected shot input is recorded and replayed. Move and dribble manually. Other controls stay live during playback. Idle time before and after the shot is removed."
      />
    )}
  </div>;
}

function AnimationWorkspace({ state = {}, status, command, mode, captureWindow, includeStyles = false }: VisionWorkspaceProps & { includeStyles?: boolean }) {
  const [tab, setTab] = useState('capture');
  const [busy, setBusy] = useState('');
  const [error, setError] = useState('');
  const [editor, setEditor] = useState<any>(null);
  const [frozen, setFrozen] = useState<any>(null);
  const [review, setReview] = useState<any>(state?.review);
  const [settings, setSettings] = useState<any>(state?.settings ?? {});
  const [dirty, setDirty] = useState(false);
  const [runName, setRunName] = useState('Vision practice run');
  const [epochs, setEpochs] = useState(20);
  const [trainingDevice, setTrainingDevice] = useState('cpu');
  const [nextAction, setNextAction] = useState<(() => void) | null>(null);
  const [draftEpoch, setDraftEpoch] = useState(0);
  const savedGamertag = String(state?.assistance?.gameSettings?.gamertag ?? state?.settings?.pluginAssistance?.gamertag ?? state?.selectedProfile?.gamertag ?? '');
  const showsLastName = !!findGameMode(initialConfig(state?.settings, state?.assistance).gameMode)?.showsLastName;
  const [gamertagDraft, setGamertagDraft] = useState(savedGamertag);
  useEffect(() => { setGamertagDraft(savedGamertag); }, [savedGamertag]);
  useUnsavedChanges(dirty);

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
  // One method times shots at a time. The shot meter takes over again when Auto-assistance is turned on.
  const meterInUse = mode === 'live' && state?.settings?.pluginAssistance?.enabled === true;
  const ready = (s.captureLayoutConfirmed ?? !!state?.settings?.trainingCapture?.configured)
    && (mode !== 'training' || ['automatic', 'anchored'].includes(state?.settings?.trainingCapture?.evidenceMode));
  const gpuPreparation = settings.preprocessingBackend === 'd3D11Cuda';
  const recordHint = !profile ? 'Choose a saved shot profile first.'
    : !selectedSourceId ? (s.xbox?.direct ? 'Connect your Xbox first.' : 'Choose a capture source first.')
    : !ready ? 'Detect the NBA capture areas before recording.'
    : saving ? 'The previous clip is finishing.'
    : working ? 'Another vision action is finishing.'
    : 'Save up to 10 seconds of gameplay and controller input.';

  useEffect(() => { if (!dirty) setSettings(state?.settings ?? {}); }, [state?.settings, dirty]);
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
  const change = (key: string, value: any) => { setSettings((old: any) => ({ ...old, [key]: value })); setDirty(true); };

  return <div className="page-stack vision-page">
    {includeStyles && <style>{nbaPluginStyles}</style>}
    {mode === 'training' && (
      <Tabs
        value={tab}
        onChange={next => { if (next !== tab) transition(() => setTab(next)); }}
        ariaLabel="Training workspace"
        items={[
          { id: 'capture', label: 'Record clips' },
          { id: 'clips', label: 'Clips & review' },
          { id: 'train', label: 'Train model' },
        ]}
      />
    )}
    {error && <Notice tone="danger">{error}</Notice>}

    {(mode === 'live' || tab === 'capture') && (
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

    {meterInUse && (
      <Card title="The shot meter times your shots" description={locked
        ? 'You can look around here. Stop capture to change it to the animation model.'
        : 'Change it to the animation model to analyze shots here. Auto-assistance changes it back.'}>
        <Button variant="primary" disabled={locked || working || !profile} busy={busy === 'signalConfigure'}
          onClick={() => transition(() => run('signalConfigure', meterArguments({
            ...initialConfig(state?.settings, state?.assistance), enabled: false,
          }, state?.settings ?? {})))}>Use the animation model</Button>
      </Card>
    )}
    {mode === 'live' && <>
      <GameplayPreview status={s} window={captureWindow} onError={setError} actions={locked
        ? <Button active={true} aria-pressed={undefined} disabled={!!s.stopping} onClick={() => run('stop')}><Icon name="stop" size={17} />Stop capture</Button>
        : <Button active={false} aria-pressed={undefined} disabled={!context || working} busy={busy === 'start'} onClick={() => run('start', { loadModel: false })}><Icon name="play" size={17} />Start capture</Button>} />

      <Card
        title="A model for this shot"
        description="Capture and clip review work without a model. Import a compatible package when ready."
        actions={<div className="button-group">
          <Button disabled={locked || working} onClick={() => run('modelRefresh')}><Icon name="refresh" size={16} />Refresh</Button>
          <Button variant="primary" disabled={locked || working} busy={busy === 'modelImport'} onClick={() => run('modelImport')}><Icon name="upload" size={17} />Import model package</Button>
        </div>}
      >
        {state?.models?.length ? (
          <div className="stack">
            <Field label="Installed model">
              <Select value={state.selectedModelId ?? ''} disabled={locked || working} onValueChange={selectionValue => run('modelSelect', { id: selectionValue })}>
                <SelectOption value="">No model · capture only</SelectOption>
                {state.models.map((model: any) => (
                  <SelectOption key={model.id} value={model.id} disabled={!model.compatible}>
                    {model.name} · {model.version}{!model.compatible ? ' · another setup' : ''}
                  </SelectOption>
                ))}
              </Select>
            </Field>
            {state.models.filter((model: any) => model.id === state.selectedModelId).map((model: any) => (
              <StatusText key={model.id} tone={model.evidenceAccepted ? 'success' : 'muted'}>{model.status}</StatusText>
            ))}
          </div>
        ) : (
          <EmptyState icon="folder" title={state?.modelScanComplete === false ? 'Checking your model library' : 'No gameplay model installed'}
            description="Community detectors are possible building blocks. A validated no-meter release model is not bundled with this beta." />
        )}
        {(state?.modelErrors ?? []).map((message: string) => <Notice tone="warning" key={message}>{message}</Notice>)}
      </Card>

      <div className="vision-assistance-grid">
        <Card title="Live analysis" description="Observe the model before enabling release assistance.">
          <div className="stack">
            <div className="button-group">
              <Button active={!meterInUse && !!session.running && !!session.modelReady} aria-pressed={undefined} disabled={!state?.selectedModelId || !context || locked || working || meterInUse} onClick={() => run('start', { loadModel: true })}>
                <Icon name="play" size={17} />Start analysis
              </Button>
              <Button variant="secondary" disabled={!locked} onClick={() => run('stop')}>Stop</Button>
              <Button active={!!s.controllerConnection?.connected} aria-pressed={undefined} disabled={working} onClick={() => run('connectOutput')}>
                {s.controllerConnection?.connected ? 'Controller connected' : 'Connect controller output'}
              </Button>
            </div>
            <Toggle
              label="Automatic release"
              description="Off by default. The model must pass accuracy and hardware timing checks."
              checked={!meterInUse && !!s.output?.armed}
              disabled={meterInUse || gpuPreparation || !session.canArm || working}
              onChange={armed => run('armedSet', { armed })}
            />
            {gpuPreparation && <StatusText tone="warning">Experimental GPU image preparation supports analysis only. Choose CPU image preparation for automatic release. CUDA inference can stay on.</StatusText>}
            <StatusText>{s.output?.message ?? session.message ?? 'Choose the shot profile, source, and model first.'}</StatusText>
          </div>
        </Card>

        <Card title="Timing on this PC" description="Local pipeline measurements. Remote Play’s upstream delay is separate.">
          <div className="stack">
            <MetricGrid columns={2}>
              <MetricTile label="Decision p95" value={num(s.performance?.frameToDecision?.p95Ms)} unit="ms" />
              <MetricTile label="Decision p99" value={num(s.performance?.frameToDecision?.p99Ms)} unit="ms" />
              <MetricTile label="Model decisions" value={s.performance?.totalDecisions ?? 0} />
              <MetricTile label="Missed deadlines" value={s.performance?.missedDeadlines ?? 0} />
            </MetricGrid>
            <StatusText>
              {s.performance?.executionProvider ?? 'No analysis running'}
              {s.performance?.preprocessingBackend === 'd3d11-cuda-rgb-v2-experimental' ? ' · Experimental GPU preparation' : s.performance?.modelManifestHash ? ' · CPU preparation' : ''}
              {session.excludedTimingFrames ? ` · ${session.excludedTimingFrames.toLocaleString()} invalid timing samples excluded` : ''}
            </StatusText>
          </div>
        </Card>
      </div>

      <Disclosure title="Analysis settings & measured calibration">
        <div className="form-grid">
          <Field label="Inference device">
            <Select disabled={locked} value={settings.executionProvider ?? 'cuda'} onValueChange={selectionValue => {
              change('executionProvider', selectionValue);
              if (selectionValue === 'cpu') change('preprocessingBackend', 'cpu');
            }}>
              <SelectOption value="cuda">NVIDIA GPU · CUDA</SelectOption>
              <SelectOption value="cpu">CPU</SelectOption>
            </Select>
          </Field>
          <Field label="Image preparation" hint="This setting applies to the animation model. Live pose detection uses separate image processing.">
            <Select disabled={locked || working} value={settings.preprocessingBackend ?? 'cpu'} onValueChange={selectionValue => change('preprocessingBackend', selectionValue)}>
              <SelectOption value="cpu">CPU · compatible default</SelectOption>
              <SelectOption value="d3D11Cuda" disabled={(settings.executionProvider ?? 'cuda') !== 'cuda'}>GPU · experimental</SelectOption>
            </Select>
          </Field>
          <Field label="Shoot button">
            <Select disabled={locked} value={settings.shootButton ?? 'x'} onValueChange={selectionValue => change('shootButton', selectionValue)}>
              {['x', 'a', 'b', 'y', 'leftBumper', 'rightBumper', 'leftStick', 'rightStick'].map(value => (
                <SelectOption key={value} value={value}>{value.length === 1 ? value.toUpperCase() : value.replace(/([A-Z])/g, ' $1')}</SelectOption>
              ))}
            </Select>
          </Field>
          {([
            ['minimumConfidence', 'Minimum confidence (%)', 0, 100, 0.9, 100],
            ['maximumUncertaintyMs', 'Maximum uncertainty (ms)', 0, 1000, 5, 1],
            ['maximumFrameAgeMs', 'Maximum local frame age (ms)', 1, 1000, 80, 1],
            ['estimatedVideoDelayMs', 'Estimated stream delay (ms)', 0, 1000, 0, 1],
            ['estimatedInputDelayMs', 'Estimated input delay (ms)', 0, 1000, 0, 1],
            ['correctionMs', 'Timing correction (ms)', -1000, 1000, 0, 1],
            ['maximumLatenessMs', 'Maximum lateness (ms)', 0, 100, 5, 1],
          ] as const).map(([key, label, min, max, fallback, scale]) => (
            <NumberField key={key} label={label} value={(settings[key] ?? fallback) * scale} min={min} max={max} disabled={locked}
              onChange={value => change(key, value / scale)} />
          ))}
        </div>
        <div className="button-group">
          <Button variant="primary" disabled={!dirty || locked || working} onClick={() => run('settingsSave', { settings }, () => setDirty(false))}>Save analysis settings</Button>
          <Button disabled={locked || working} onClick={() => run('settingsImport')}>Import settings</Button>
          <Button disabled={locked || working} onClick={() => run('settingsExport')}>Export settings</Button>
        </div>
        <div className="vision-divider" />
        <h3>Use measured calibration</h3>
        <p className="subtle">Calibration uses reviewed, measured millisecond errors.</p>
        <div className="button-group">
          <Button disabled={locked || working || !state?.selectedModelId} onClick={() => run('calibrationExport')}>Export measurement template</Button>
          <Button disabled={locked || working || !state?.selectedModelId} onClick={() => run('calibrationImport')}>Review measured calibration</Button>
        </div>
      </Disclosure>

      <Disclosure title="Performance runs & diagnostics">
        <DataTable
          caption="Stage timing diagnostics"
          headers={['Stage', 'Samples', 'p50', 'p95', 'p99']}
          rows={([
            ['Capture readback + copy', 'captureReadback'],
            ['Receipt to processing start', 'frameAge'],
            ['Receipt to decision', 'frameToDecision'],
            ['All-frame processing', 'processing'],
            ['RGB preparation + sync', 'preprocessing'],
            ['Inference + transfers', 'inferenceWithTransfers'],
            ['Preview/recording readback', 'optionalImageReadback'],
          ] as const).map(([label, key]) => {
            const metric = s.performance?.[key] ?? {};
            return { key, cells: [label, metric.samples ?? 0, `${num(metric.p50Ms)} ms`, `${num(metric.p95Ms)} ms`, `${num(metric.p99Ms)} ms`] };
          })}
        />
        {s.performance?.runtimeLocks && (
          <DataTable
            caption="Controller lock wait diagnostics"
            headers={['Controller path', 'Samples', 'Window', 'p95 wait', 'p99 wait']}
            rows={([
              ['Input polling', 'inputPoll'],
              ['Vision reads', 'visionRead'],
              ['Observation submission', 'visionSubmission'],
              ['Release deadline', 'releaseDeadline'],
            ] as const).map(([label, key]) => {
              const metric = s.performance.runtimeLocks[key] || {};
              return { key, cells: [label, metric.samples ?? 0, `${num(metric.windowSpanMs)} ms`, `${num(metric.p95Ms)} ms`, `${num(metric.p99Ms)} ms`] };
            })}
          />
        )}
        <Field label="Performance run name"><Input value={runName} maxLength={80} onChange={e => setRunName(e.target.value)} /></Field>
        <div className="button-group">
          <Button disabled={working || !session.frames} onClick={() => run('performanceSave', { label: runName })}>Save run</Button>
          <Button disabled={working} onClick={() => run('performanceLoad')}>Load comparison run</Button>
          <Button disabled={working || !session.frames} onClick={() => run('diagnosticsExport')}>Export diagnostics</Button>
        </div>
        {state?.baseline && (
          <div className="vision-baseline">
            <strong>{state.baseline.label}</strong>
            <span>{s.comparison?.message ?? 'Waiting for comparable model decisions.'}</span>
            {s.comparison?.comparable && (
              <span>p95 change {num(s.comparison.frameToDecisionP95ChangeMs)} ms · p99 change {num(s.comparison.frameToDecisionP99ChangeMs)} ms</span>
            )}
            <Button variant="ghost" onClick={() => run('performanceClear')}>Clear comparison</Button>
          </div>
        )}
        <p className="subtle">
          Image readback: {num((s.performance?.windowOptionalImageReadbackBytes ?? 0) / 1048576)} MiB. Freshness metadata: {s.performance?.windowFreshnessReadbackBytes ?? 0} bytes.
        </p>
      </Disclosure>
    </>}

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
    <Modal
      open={!!state?.calibration}
      title="Review measured correction"
      description="These are measured errors from reviewed attempts, not a gameplay accuracy certificate."
      onClose={() => run('calibrationCancel')}
      footer={<>
        <Button onClick={() => run('calibrationCancel')}>Keep current timing</Button>
        <Button variant="primary" disabled={locked || working} onClick={() => run('calibrationApply', { token: state.calibration.token })}>Apply measured correction</Button>
      </>}
    >
      {state?.calibration && (
        <MetricGrid columns={2}>
          <MetricTile label="Reviewed attempts" value={state.calibration.estimate.reviewedAttempts} />
          <MetricTile label="Proposed correction" value={num(state.calibration.estimate.recommendedCorrectionMs)} unit="ms" />
          <MetricTile label="Median error" value={num(state.calibration.estimate.medianSignedErrorMs)} unit="ms" />
          <MetricTile label="Residual p95" value={num(state.calibration.estimate.residualP95Ms)} unit="ms" />
        </MetricGrid>
      )}
    </Modal>
    <DiscardDialog open={nextAction !== null} onKeep={() => setNextAction(null)} onDiscard={() => {
      const action = nextAction; setNextAction(null); setDirty(false); setSettings(state?.settings ?? {}); setDraftEpoch(value => value + 1); action?.();
    }} />
  </div>;
}
