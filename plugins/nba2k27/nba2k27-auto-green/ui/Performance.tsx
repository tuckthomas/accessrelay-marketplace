import {React, useState, useEffect, useRef, Button, Card, Disclosure, Field, Input, MetricGrid, MetricTile, Notice,
  Select, SelectOption, StatusText, type VisionWorkspaceProps} from './host.js';
import {ShotDistribution} from './ShotDistribution.js';
import {HistoryAnalytics} from './HistoryAnalytics.js';
import {graded,green,clean,historyEnabled,identity,reportedFields,attempts,useRead,verify,eq,combine,percentage,counts,type Rule} from './History.js';
import {initialConfig, initialTiming, meterArguments, findGameMode} from './ShotProfile.js';


export type Shot = Record<string, any>;
export const finite = (n: unknown): n is number => typeof n === 'number' && Number.isFinite(n);
export const ms = (n: unknown) => finite(n) ? n.toFixed(2) + ' ms' : '—';
export const stamp = (s: Shot) => Date.parse(s.timestampUtc) || 0;
export const date = (s: Shot) => stamp(s) ? new Date(stamp(s)).toLocaleString() : 'Unknown date';
export const session = (s: Shot) => s.sessionId ?? (s.runId ? String(s.runId) + '/' + (s.sessionGeneration ?? '') : 'Unknown session');
export const modeName = (s: Shot) => findGameMode(s.gameMode)?.label || 'Unclassified';
export const ping = (s: Shot) => s.pingMs ?? s.streamTelemetry?.latest?.pingMs ?? s.streamTelemetry?.direct?.rttMs;
export {graded,green,clean} from './History.js';
export function rate(shots: Shot[]) {
  const valid = shots.filter(graded);
  return valid.length ? Math.round(valid.filter(green).length * 100 / valid.length) + '%' : '—';
}
export function group(shots: Shot[], key: (shot: Shot) => string) {
  const grouped = new Map<string, Shot[]>();
  for (const shot of shots) {
    const k = key(shot) || 'Unknown';
    if (!grouped.has(k)) grouped.set(k, []);
    grouped.get(k)!.push(shot);
  }
  return [...grouped.entries()];
}
export function unify(entries: Shot[]) {
  const ids = new Set<string>();
  return entries.filter(s => {
    if (!s || s.manualReview || (!s.timing && !s.cancellationReason && !s.message)) return false;
    const key = identity(s);
    if (ids.has(key)) return false;
    ids.add(key); return true;
  }).sort((a,b) => stamp(b) - stamp(a) || (b.sequence ?? Number.MAX_SAFE_INTEGER) - (a.sequence ?? Number.MAX_SAFE_INTEGER));
}

export function useShots(props:VisionWorkspaceProps, where?:Rule, limit=50) {
  const s=props.status??props.state?.status??{};
  const query={table:attempts,where,fields:reportedFields,limit};
  const read=useRead(props, JSON.stringify(query), async command=>
    verify(await command('historyPage',{...query,group:'recentShots'})));
  const [more, setMore]=useState<{page:any; rows:Shot[]; after?:string}>();
  const [busy, setBusy]=useState(false);
  const [error, warn]=useState('');
  const page=read.data, current=more && more.page===page?more:null;
  const next=current?current.after:page?.next;
  const shots=React.useMemo(()=>{
    const live=Array.isArray(s.ocrHistory)?s.ocrHistory:[];
    return unify([...(page?.items??[]), ...(current?.rows??[]),s.ocrFeedback,...live.slice().reverse()]);
  },[page,current,s.ocrHistory,s.ocrFeedback]);
  async function loadOlder() {
    if (!next || busy) return;
    setBusy(true);
    try {
      const result=verify(await props.command('historyPage',{...query,after:next}));
      setMore({page,rows:[...(current?.rows??[]),...result.items],after:result.next}); warn('');
    } catch(e){warn(String(e));} finally {setBusy(false);}
  }
  return {shots,error:read.error||error,refresh:read.refresh,next,loadOlder,busy};
}

export function recommend(shots: Shot[], axis: 'timing'|'tempo') {
  const scores: Record<string,number> = {early:1,slightlyEarly:.5,late:-1,slightlyLate:-.5,fast:1,slightlyFast:.5,slow:-1,slightlySlow:-.5,excellent:0};
  const sample = shots.filter(clean).map(s=>scores[s[axis]]).filter(finite);
  if (!sample.length) return { change:0, count:0, confidence:0 };
  const mean = sample.reduce((a,b)=>a+b,0)/sample.length;
  const variance = sample.reduce((a,b)=>a+(b-mean)**2,0)/sample.length;
  // A bounded first step, not a claim that an ordinal grade measures milliseconds.
  const confidence = Math.round(100*Math.min(1,sample.length/10)*(1-Math.sqrt(variance)));
  return { change: Math.round(mean*(axis==='timing'?4:2)*10)/10, count:sample.length, confidence };
}
export function download(name:string, content:string, type='application/json') {
  const url=URL.createObjectURL(new Blob([content],{type}));
  const a=document.createElement('a');
  a.href=url; a.download=name; a.click(); setTimeout(()=>URL.revokeObjectURL(url),30000);
}
export function csv(shots:Shot[]) {
  const keys=['timestampUtc','profileName','profileId','gameMode','venue','teamSize','configurationKey','runId','sessionGeneration','receiptId',
    'timing','tempo','coverage','distance','pingMs','pingSource','streamJitterMs','streamDecodeMs','streamDelayAdjustmentMs',
    'sessionOffsetMs','actualReleaseFromPressMs','forecastTargetFromPressMs','previousCorrectionMs',
    'nextCorrectionMs','previousTempoCorrectionMs','nextTempoCorrectionMs','feedbackEligible','message',
    'id','sequence','sessionId','shotType','movingAtPress','actionCorrectionMs','actionTempoCorrectionMs','fillSpeedPxPerMs',
    'streamJoin','streamInterval','contested','strokeClamped','usedTimingBackup','usedCaptureGapTiming','streamCanAdapt',
    'streamDelayChanging','cancellationReason','disposition','adjustmentMethod','backupReason','strokeDurationMs'];
  const cell=(v:any)=> {
    const raw=String(v??'');
    const safe=typeof v==='string' && /^\s*[=+@-]/.test(raw) ? "'"+raw : raw;
    return '"'+safe.replaceAll('"','""')+'"';
  };
  return [keys.join(','), ...shots.map(s=>{
    const mode = findGameMode(s.gameMode);
    const direct = s.streamTelemetry?.direct;
    const row: Shot = { ...s, venue: s.venue ?? mode?.venue ?? s.gameMode,
      teamSize: s.teamSize ?? mode?.teamSize, pingMs: ping(s),
      pingSource: s.pingSource ?? (finite(s.streamTelemetry?.latest?.pingMs) ? 'Stream telemetry' : direct?.rttSource),
      streamJitterMs: s.streamJitterMs ?? direct?.jitterMs, streamDecodeMs: s.streamDecodeMs ?? direct?.decodeMs };
    return keys.map(k=>cell(row[k])).join(',');
  })].join('\r\n');
}

export function Dashboard(props:VisionWorkspaceProps & {checks:[string,boolean][]}) {
  const {state={},status,checks}=props;
  const s=status??state.status??{}, profile=state.selectedProfile, cfg=initialConfig(state.settings,state.assistance);
  const scope=combine(profile?.id?eq('profileId',profile.id):undefined,cfg.gameMode?eq('gameMode',cfg.gameMode):undefined);
  const {shots,error}=useShots(props,combine(scope,{segment:'graded'}));
  const matching=shots.filter(r=>r.profileId===profile?.id && r.gameMode===cfg.gameMode && graded(r));
  const runId=s.lastAction?.runId??s.ocrFeedback?.runId??s.ocrHistory?.at(-1)?.runId;
  const recent=matching.filter(r=>runId && r.runId===runId && s.session?.running && (s.output?.sessionGeneration==null||r.sessionGeneration===s.output.sessionGeneration));
  const liveWhere=combine(scope,runId?eq('runId',runId):undefined);
  const sessionSummary=useRead(props,JSON.stringify([liveWhere,s.output?.sessionGeneration]),async command=>{
    const result=verify(await command('historyAggregate',{table:attempts,group:'currentSession',where:liveWhere,
      groupBy:'sessionGeneration',measures:counts}));
    return result.buckets.find((b:any)=>b.group===s.output?.sessionGeneration)?.values;
  },!!runId && !!profile && !!s.session?.running);
  const tally=sessionSummary.data;
  const telemetry=s.streamTelemetry??s.lastAction?.streamTelemetry;
  return <>
    <Card title="Session overview" description={[profile?.name,findGameMode(cfg.gameMode)?.label].filter(Boolean).join(' · ') || 'Choose a shot profile.'}>
      <MetricGrid>
        <MetricTile label="Assistance" value={s.output?.armed?'On':'Off'}/>
        <MetricTile label="Auto-Tune" value={cfg.policy?.locked?'Locked':s.output?.armed && cfg.autoOcrTiming?'On':'Off'}/>
        <MetricTile label="Session greens" value={tally?percentage(tally.green,tally.graded):rate(recent)}/>
        <MetricTile label="Graded shots" value={String(tally?.graded??recent.filter(graded).length)}/>
        <MetricTile label="Timing" value={ms(s.ocrEffectiveTimingMs??state.assistance?.startingCorrectionMs??state.settings?.correctionMs)}/>
        <MetricTile label="Tempo correction" value={ms(state.settings?.tempoCorrectionMs)}/>
        <MetricTile label="Meter confidence" value={finite(s.signal?.confidence)?Math.round(s.signal.confidence*100)+'%':'—'}/>
        <MetricTile label="Capture" value={s.session?.sourceStale?'Stale':s.session?.running?'Live':'Stopped'}/>
        <MetricTile label="Stream ping" value={ms(ping({streamTelemetry:telemetry}))}/>
      </MetricGrid>
      <StatusText>{telemetry?.message || 'No live stream statistics.'}</StatusText>
    </Card>
    <Card title="Preflight" description="Checked against the active setup. Starting assistance remains a separate action.">
      <div className="ag-checks">{checks.map(([name,ok])=><span key={name}><strong>{ok?'Ready':'Check'}</strong> · {name}</span>)}</div>
    </Card>
    <Card title="Recent results" description="Graded shots for this profile and mode across sessions. A green requires excellent timing and, when graded, excellent tempo.">
      {(error||sessionSummary.error) && <Notice tone="danger">{error||sessionSummary.error}</Notice>}
      <MetricGrid>{[10,25,50].map(n=><MetricTile key={n} label={'Last '+n} value={rate(matching.filter(graded).slice(0,n))}/>)}</MetricGrid>
      {matching.slice(0,5).map((r,i)=><StatusText key={i}>{date(r)} · {r.timing || 'Ungraded'} · {r.tempo || '—'} · {ms(r.actionCorrectionMs)}</StatusText>)}
    </Card>
  </>;
}

function spread(values:number[]){
  const sample=values.filter(finite);
  if(sample.length<2)return '—';
  const mean=sample.reduce((a,b)=>a+b,0)/sample.length;
  return ms(Math.sqrt(sample.reduce((a,b)=>a+(b-mean)**2,0)/sample.length));
}
function Trend({rows}:{rows:Shot[]}) {
  const days=group(rows.filter(s=>stamp(s)&&graded(s)),s=>new Date(stamp(s)).toLocaleDateString()).slice(0,30).reverse();
  if(days.length<2)return null;
  const values=days.map(([,list])=>100*list.filter(green).length/list.length);
  const x=(i:number)=>10+980*i/(days.length-1);
  return <div className="stack">
    <StatusText>Green rate · {days[0][0]} through {days.at(-1)![0]} · {days.length} days played</StatusText>
    <svg className="ag-trace" role="img" aria-label={'Daily green rates from '+Math.round(Math.min(...values))+'% to '+Math.round(Math.max(...values))+'%'} viewBox="0 0 1000 120" preserveAspectRatio="none">
      <path d="M0 10h1000M0 60h1000M0 110h1000" stroke="currentColor" opacity=".2" />
      <polyline points={values.map((v,i)=>x(i)+','+(110-v)).join(' ')} fill="none" stroke="currentColor" strokeWidth="3"/>
      {values.map((v,i)=><circle key={i} cx={x(i)} cy={110-v} r="4" fill="currentColor"><title>{days[i][0]} · {Math.round(v)}% · {days[i][1].length} graded</title></circle>)}
    </svg>
  </div>;
}
function Breakdown({title,rows,by}:{title:string;rows:Shot[];by:(r:Shot)=>string}){
  const [limit,more]=useState(12);
  const groups=group(rows,by);
  return <Disclosure title={title}>
    <div className="ag-scroll"><table><thead><tr>{['Group','Graded','Green','Early','Late','Timing σ','Tempo σ'].map(x=><th key={x}>{x}</th>)}</tr></thead>
      <tbody>{groups.slice(0,limit).map(([k,list])=>{
        const valid=list.filter(graded);
        return <tr key={k}><td>{by===session?date(list.at(-1)!)+' · '+k.slice(0,8):k}</td><td>{valid.length}</td><td>{rate(valid)}</td>
          <td>{valid.filter(x=>/early/i.test(x.timing)).length}</td><td>{valid.filter(x=>/late/i.test(x.timing)).length}</td>
          <td>{spread(valid.map(x=>x.actionCorrectionMs))}</td><td>{spread(valid.map(x=>x.strokeDurationMs))}</td></tr>;
      })}</tbody></table></div>
    {groups.length>limit && <Button onClick={()=>more(limit+25)}>Show more groups</Button>}
  </Disclosure>;
}
export function Analytics(props:VisionWorkspaceProps){
  if (historyEnabled(props)) return <HistoryAnalytics {...props}/>;
  return <LiveAnalytics {...props}/>;
}

function LiveAnalytics(props:VisionWorkspaceProps){
  const {shots,error}=useShots(props);
  const reviews=(props.status?.ocrHistory??[]).filter((s:Shot)=>s.manualReview);
  const [start,from]=useState(''),[end,to]=useState(''),[profile,choose]=useState(''),[mode,venue]=useState(''),[run,select]=useState('');
  const filter=(s:Shot)=>(!start||stamp(s)>=+new Date(start+'T00:00:00'))&&(!end||stamp(s)<=+new Date(end+'T23:59:59.999'))&&(!profile||s.profileId===profile)&&(!mode||modeName(s)===mode);
  const all=shots.filter(filter), rows=all.filter(s=>!run||session(s)===run), valid=rows.filter(graded);
  const changes=unifiedChanges([...rows,...reviews.filter((s:Shot)=>filter(s)&&(!run||session(s)===run))]);
  const s=props.status??props.state?.status??{};
  return <><Card title="Shot analytics" description="Saved history is unavailable. Showing live feedback only. Reviews and unreadable results do not count toward percentages. Timing σ shows correction spread and tempo σ shows stroke duration spread.">
    <div className="meter-game-grid">
      <Field label="From"><Input type="date" value={start} onChange={e=>{from(e.target.value);select('');}}/></Field>
      <Field label="Through"><Input type="date" value={end} onChange={e=>{to(e.target.value);select('');}}/></Field>
      <Field label="Filter profile"><Select value={profile||'*'} onValueChange={v=>{choose(v==='*'?'':v);select('');}}><SelectOption value="*">All profiles</SelectOption>
        {group(shots.filter(s=>s.profileId),s=>s.profileId).map(([id,list])=><SelectOption key={id} value={id}>{list[0].profileName||id}</SelectOption>)}</Select></Field>
      <Field label="Filter mode"><Select value={mode||'*'} onValueChange={v=>{venue(v==='*'?'':v);select('');}}><SelectOption value="*">All modes</SelectOption>
        {group(shots,modeName).map(([m])=><SelectOption key={m} value={m}>{m}</SelectOption>)}</Select></Field>
      <Field label="Session"><Select value={run||'*'} onValueChange={v=>select(v==='*'?'':v)}><SelectOption value="*">All sessions</SelectOption>
        {group(all,session).map(([id,list])=><SelectOption key={id} value={id}>{date(list.at(-1)!)} · {list.length} shots</SelectOption>)}</Select></Field>
    </div>
    {error && <Notice tone="danger">{error}</Notice>}
    <div className="button-group"><Button disabled={!rows.length} onClick={()=>download('Auto-Green.csv',csv(rows),'text/csv')}>Export CSV</Button></div>
    {!rows.length ? <StatusText>No shots in this selection.</StatusText> : <>
      <MetricGrid>
        <MetricTile label="Graded" value={String(valid.length)}/><MetricTile label="Green rate" value={rate(rows)}/>
        <MetricTile label="Early" value={String(valid.filter(x=>/early/i.test(x.timing)).length)}/>
        <MetricTile label="Late" value={String(valid.filter(x=>/late/i.test(x.timing)).length)}/>
        <MetricTile label="Clean samples" value={String(rows.filter(clean).length)}/>
      </MetricGrid>
      <Trend rows={valid}/>
      <Breakdown title="Daily trend" rows={rows} by={s=>stamp(s)?new Date(stamp(s)).toLocaleDateString():'Unknown'}/>
      <Breakdown title="Session history" rows={rows} by={session}/>
      <Breakdown title="By profile" rows={rows} by={s=>(s.profileName||'Unnamed')+' · '+(s.profileId||'').slice(0,8)}/>
      <Breakdown title="By game mode" rows={rows} by={modeName}/>
      <Breakdown title="By coverage" rows={rows} by={s=>s.contested?'Contested':s.coverage}/>
      <Breakdown title="By distance" rows={rows} by={s=>s.distance}/>
      <Breakdown title="By stream latency" rows={rows} by={s=>finite(ping(s))?Math.floor(ping(s)/10)*10+'–'+(Math.floor(ping(s)/10)*10+9)+' ms':'Unknown'}/>
      <Disclosure title="Adjustment history">
        {changes.slice(0,100).map((s,i)=><StatusText key={i}>{date(s)} · {s.manualReview?'Manual review':'Auto-Tune'} · {modeName(s)} · Timing {ms(s.previousCorrectionMs)} → {ms(s.nextCorrectionMs)} · Tempo {ms(s.previousTempoCorrectionMs)} → {ms(s.nextTempoCorrectionMs)} · {s.message}</StatusText>)}
        {!changes.length && <StatusText>No adjustments recorded.</StatusText>}
      </Disclosure>
    </>}
  </Card>
  <ShotDistribution history={s.ocrHistory} historyPath={s.ocrHistoryPath} profileId={props.state?.selectedProfile?.id} shots={rows}/>
  </>;
}
function unifiedChanges(shots: Shot[]) {
  return [...new Map(shots.filter(s=>s.adjusted).map(s=>[s.timestampUtc+'/'+s.receiptId,s])).values()].sort((a,b)=>stamp(b)-stamp(a));
}

export function Calibration(props:VisionWorkspaceProps) {
  const {state={},command,status}=props;
  const s=status??state.status??{}, profile=state.selectedProfile, cfg=initialConfig(state.settings,state.assistance);
  const key=[profile?.id,cfg.gameMode,state.assistance?.key,cfg.autoOcrTiming].join('/');
  const [target,count]=useState(10),[start,begin]=useState(0),[busy,setBusy]=useState(false),[message,notify]=useState('');
  const {shots,error,refresh}=useShots(props,combine(profile?.id?eq('profileId',profile.id):undefined,
    cfg.gameMode?eq('gameMode',cfg.gameMode):undefined,state.assistance?.key?eq('configurationKey',state.assistance.key):undefined,
    start?{field:'timestampUtc',op:'gte',value:new Date(start).toISOString()}:undefined),100);
  useEffect(()=>{begin(0);notify('');},[key]);
  const attempts=start?shots.filter(x=>stamp(x)>=start && x.profileId===profile?.id && x.gameMode===cfg.gameMode &&
    (!state.assistance?.key||x.configurationKey===state.assistance.key)):[];
  const usable=attempts.filter(clean).reverse().slice(0,target);
  const timing=recommend(usable,'timing'),tempo=recommend(usable,'tempo');
  const baseline=cfg.baselines?.[cfg.gameMode];
  const current=state.assistance?.startingCorrectionMs??state.settings?.feedbackTimingCorrections?.[state.assistance?.key]??baseline?.timingMs??0;
  const next={timingMs:Math.min(1000,Math.max(-1000,current+timing.change)),tempoMs:Math.min(100,Math.max(-100,(baseline?.tempoMs??0)+(tempo.confidence>=50?tempo.change:0)))};
  const ready=usable.length===target && timing.confidence>=50;
  const blocked=!profile?.usesShotMeter||!cfg.gameMode||!!s.stopping||!!s.diagnosticRecording?.isRecording||busy;
  async function apply(){
    setBusy(true);
    try{
      await command('signalConfigure',{...meterArguments({...cfg,baselines:{...cfg.baselines,[cfg.gameMode]:next}},initialTiming(state.settings)),restart:!!s.session?.running});
      begin(0);notify('Saved the calibration for '+findGameMode(cfg.gameMode)?.label+'.');
    }catch(e){notify(String(e));}finally{setBusy(false);}
  }
  return <Card title="Guided calibration" description="Choose a profile on Shot Profile, turn on assistance on Shot Stick, and choose a mode in Game Settings. Pause Auto-Tune before collecting practice shots. Stay on this page until finished.">
    <StatusText>{profile?.name || 'No profile'} · {findGameMode(cfg.gameMode)?.label || 'No mode'} · {s.output?.armed?'Assistance on':'Assistance off'} · {cfg.autoOcrTiming?'Auto-Tune on':'Auto-Tune off'}</StatusText>
    <Field label="Practice shots"><Input type="number" min={5} max={50} disabled={!!start} value={target} onChange={e=>count(+e.target.value)}/></Field>
    <div className="button-group">
      {!start?<Button variant="primary" disabled={blocked||!s.output?.armed||cfg.autoOcrTiming||target<5||target>50||!Number.isInteger(target)} onClick={()=>{begin(Date.now());notify('');}}>Begin calibration</Button>
      :<><Button onClick={refresh}>Refresh samples</Button><Button disabled={busy} onClick={()=>begin(0)}>Cancel calibration</Button></>}
    </div>
    {error && <Notice tone="danger">{error}</Notice>}
    {!!start && <>
      <StatusText live>{usable.length} of {target} clean shots · {attempts.filter(x=>!clean(x)).length} excluded. Use open shots with a stable stream and readable grades.</StatusText>
      <MetricGrid><MetricTile label="Timing step" value={ms(timing.change)}/><MetricTile label="Timing confidence" value={timing.confidence+'%'}/>
        <MetricTile label="Tempo step" value={tempo.count?ms(tempo.change):'—'}/><MetricTile label="Tempo confidence" value={tempo.count?tempo.confidence+'%':'—'}/></MetricGrid>
      <StatusText>Proposed mode baseline {ms(current)} → {ms(next.timingMs)}. Tempo offset {ms(baseline?.tempoMs??0)} → {ms(next.tempoMs)}. Confidence reflects sample size and grade consistency. Each axis needs 50% confidence. Missing tempo grades leave tempo unchanged.</StatusText>
      <Button variant="primary" disabled={!ready||blocked||cfg.autoOcrTiming||(!timing.change&&(!tempo.change||tempo.confidence<50))} busy={busy} onClick={()=>void apply()}>Apply calibration</Button>
      {ready&&!timing.change&&(!tempo.change||tempo.confidence<50) && <StatusText>No correction recommended.</StatusText>}
    </>}
    {message && <StatusText live>{message}</StatusText>}
  </Card>;
}
