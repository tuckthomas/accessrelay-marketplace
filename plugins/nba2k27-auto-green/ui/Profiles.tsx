import {React,useEffect,useState,Button,Card,Disclosure,Field,Input,Notice,Select,SelectOption,StatusText,Toggle,hasUnsavedChanges,type VisionWorkspaceProps} from './host.js';
import {GAME_MODES,initialConfig,initialTiming,meterArguments} from './ShotProfile.js';
import {download,ms,finite} from './Performance.js';
import {pickFiles} from './Review.js';

const historyKey='nba2k27-auto-green.versions.1';
const policyDefaults={locked:false,limits:false,filter:false,rollback:false,stepMs:4,sessionMs:12,profileMs:80};
type Version={time:number;source:string;profile:any;controls:any};
function versions():Version[]{
  const data=JSON.parse(localStorage.getItem(historyKey)??'[]');
  return Array.isArray(data)?data:[];
}
const keys=['name','heightInches','threePointRating','base','upperRelease1','upperRelease2','usesShotMeter','meterReleaseType','shotSpeed','release1Percent','cameraView','isOnline','wingspanInches','buildType','goatBuild','position','nickname','lastName'];
export function snapshot(state:any):Version{
  const profile=Object.fromEntries(['id',...keys].map(k=>[k,state.selectedProfile?.[k]]));
  const cfg=initialConfig(state.settings,state.assistance);
  const configuration=Object.fromEntries(Object.keys(cfg).filter(k=>!['controlChanges','results','confirmed','timingPresets','shotGroupDeltas','gamertag','calibratedWidth','calibratedHeight'].includes(k)).map(k=>[k,cfg[k]]));
  configuration.enabled=!!state.selectedProfile?.usesShotMeter && !!state.settings?.pluginAssistance?.enabled;
  const {streamTelemetry,...controls}=meterArguments(configuration,initialTiming(state.settings));
  return JSON.parse(JSON.stringify({time:Date.now(),source:'Initial snapshot',profile,controls,notices:state.assistance?.gameSettings?.shotNotices}));
}
function fields(v:any,path='',out:Record<string,string>={}){
  if(v && typeof v==='object'&&!Array.isArray(v))for(const [k,val] of Object.entries(v)){
    if(!path && ['time','source'].includes(k))continue;
    fields(val,path?path+'.'+k:k,out);
  }else out[path]=JSON.stringify(v)??'—';
  return out;
}
export function differences(a:Version,b:Version){
  const before=fields(a),after=fields(b);
  return [...new Set([...Object.keys(before),...Object.keys(after)])].filter(k=>before[k]!==after[k]).map(k=>[k,before[k]??'—',after[k]??'—']);
}
export function useVersions(state:any){
  const [error,warn]=useState('');
  const [list,set]=useState<Version[]>([]);
  useEffect(()=>{
    if(!state?.selectedProfile?.id||!state.settings||state.settingsProfileId&&state.settingsProfileId!==state.selectedProfile.id)return;
    try{
      const next=snapshot(state),old=versions(),last=old.find(v=>v.profile.id===next.profile.id);
      if(last){
        const diff=differences(last,next);
        if(!diff.length){set(current=>current[0]?.time===old[0]?.time?current:old);return;}
        const config=next.controls.configuration;
        next.source=diff.some(([k])=>k.endsWith('.gameMode')) && config.modeDetected?'Automatic mode detection':
          diff.every(([k])=>k.endsWith('tempoCorrectionMs'))?'Timing update':'Manual settings';
      }
      const seen=new Map<string,number>();
      const all=[next,...old].filter(v=>{
        const n=(seen.get(v.profile.id)??0)+1;
        seen.set(v.profile.id,n);return n<=30;
      });
      while(all.length>1 && JSON.stringify(all).length>1800000)all.pop();
      localStorage.setItem(historyKey,JSON.stringify(all));set(all);warn('');
    }catch{warn('Local version storage is unavailable. Export a copy before editing.');}
  },[state?.selectedProfile,state?.settings,state?.assistance?.gameSettings,state?.settingsProfileId]);
  return {list,error};
}
export function validTransfer(v:any){
  const controls=v?.controls;
  if(typeof v?.profile?.name!=='string'||!controls?.configuration||!policyValid(controls.configuration.policy))return false;
  return Object.entries({videoDelayMs:[0,1000],inputDelayMs:[0,1000],correctionMs:[-1000,1000],
    tempoCorrectionMs:[-200,200],minimumConfidence:[0,1],maximumUncertaintyMs:[0,1000]}).every(([key,[lo,hi]])=>
      finite(controls[key])&&controls[key]>=lo&&controls[key]<=hi);
}
export function policyValid(policy:any){
  const p={...policyDefaults,...policy};
  return [p.stepMs,p.sessionMs,p.profileMs].every(finite)&&p.stepMs>=.1&&p.stepMs<=100&&p.stepMs<=p.sessionMs&&p.sessionMs<=p.profileMs&&p.profileMs<=1000;
}
export function Guardrails({config,edit,disabled}:{config:any;edit:(key:string,val:any)=>void;disabled:boolean}){
  const p:any={...policyDefaults,...config.policy};
  const update=(k:string,v:any)=>{edit('policy',{...p,[k]:v});if(k==='locked'&&v)edit('autoOcrTiming',false);};
  return <Disclosure title="Auto-Tune safeguards">
    <Toggle label="Lock profile timing" checked={p.locked} disabled={disabled} onChange={v=>update('locked',v)} description="Turn off Auto-Tune and prevent automated changes until unlocked."/>
    <Toggle label="Clean shots only" checked={p.filter} disabled={disabled} onChange={v=>update('filter',v)} description="Exclude contests, capture gaps, unstable delay, shortened strokes and unreliable feedback."/>
    <Toggle label="Automatic rollback" checked={p.rollback} disabled={disabled} onChange={v=>update('rollback',v)} description="If greens fall from at least 8 of 10 to 4 or fewer of the next 10 clean standing shots, return to an earlier successful correction within your limits."/>
    <Toggle label="Limit automatic corrections" checked={p.limits} disabled={disabled} onChange={v=>update('limits',v)}/>
    {p.limits&&<div className="meter-game-grid">{[['stepMs','Per shot'],['sessionMs','From session start'],['profileMs','Absolute correction']].map(([k,label])=>
      <Field key={k} label={label+' (ms)'}><Input type="number" min={.1} max={k==='stepMs'?100:1000} step={.1} value={p[k]??''} disabled={disabled} onChange={e=>update(k,e.target.value===''?null:+e.target.value)}/></Field>)}</div>}
    {!policyValid(p)&&<Notice tone="danger">Use positive limits in increasing order. Keep the shot limit at or below 100 ms and the profile limit at or below 1,000 ms.</Notice>}
  </Disclosure>;
}
function Comparison({before,after}:{before:Version;after:Version}){
  const changes=differences(before,after);
  return changes.length?<div className="ag-scroll"><table><thead><tr><th>Setting</th><th>Before</th><th>After</th></tr></thead>
    <tbody>{changes.map(([key,a,b])=><tr key={key}><td>{key.replace('controls.configuration.','')}</td><td>{a.slice(0,140)}</td><td>{b.slice(0,140)}</td></tr>)}</tbody></table></div>:<StatusText>No differences.</StatusText>;
}
export function ProfileManager({state={},status,command,list,error,busy,setBusy}:VisionWorkspaceProps & {list:Version[];error:string;busy:boolean;setBusy:(v:boolean)=>void}){
  const [opened,expand]=useState(false);
  const [choice,choose]=useState(''),[message,note]=useState(''),[pending,preview]=useState<Version|null>(null);
  const [source,from]=useState(''),[target,to]=useState(''),[timing,copyTime]=useState(true),[tempo,copyTempo]=useState(true);
  const s=status??state.status??{},profile=state.selectedProfile,active=s.session?.running||s.stopping||s.diagnosticRecording?.isRecording;
  const now=snapshot(state),cfg=initialConfig(state.settings,state.assistance),baselines=cfg.baselines??{};
  const prior=list.filter(v=>v.profile.id===profile?.id);
  const saved=list.filter(v=>v!==prior[0]);
  const unvisited=(state.profiles??[]).filter((p:any)=>p.id!==profile?.id&&!list.some(v=>v.profile.id===p.id));
  const comparisons=[...saved,...unvisited.map((p:any,i:number)=>({profile:p,time:-1-i,source:'Profile only',controls:now.controls}))];
  const other=comparisons.find((v:Version)=>String(v.time)===choice);
  const available=GAME_MODES.filter(m=>baselines[m.id]||finite(state.assistance?.gameSettings?.modeTimingOffsets?.[m.id]));
  const origin=baselines[source]??{timingMs:state.assistance?.gameSettings?.modeTimingOffsets?.[source],tempoMs:0};
  const destination=baselines[target]??{timingMs:state.assistance?.gameSettings?.modeTimingOffsets?.[target]??0,tempoMs:0};
  const copied={...destination,...(timing?{timingMs:origin.timingMs}:{}),...(tempo?{tempoMs:origin.tempoMs}:{})};
  async function run(task:()=>Promise<void>){
    if(hasUnsavedChanges()){note('Save or discard the shot profile edits first.');return;}
    setBusy(true);note('');
    try{await task();}catch(e){note(String(e));}finally{setBusy(false);}
  }
  async function apply(version:Version,create:boolean){
    if(!validTransfer(version))throw Error('Invalid timing or delay in this profile.');
    const data=version.controls;
    const configuration={...data.configuration,modeDetected:cfg.modeDetected,gamertag:cfg.gamertag,gameMode:cfg.gameMode,shotMeterSize:cfg.shotMeterSize,shotMeterGraphic:cfg.shotMeterGraphic,shotMeterPlacement:cfg.shotMeterPlacement};
    const id=create?crypto.randomUUID():profile.id;
    const draft=Object.fromEntries(keys.map(k=>[k,version.profile[k]]));
    const controls={...meterArguments(configuration,{
      estimatedVideoDelayMs:data.videoDelayMs,estimatedInputDelayMs:data.inputDelayMs,correctionMs:data.correctionMs,
      tempoCorrectionMs:data.tempoCorrectionMs,minimumConfidence:data.minimumConfidence,
      maximumUncertaintyMs:data.maximumUncertaintyMs,shootButton:data.shootButton
    }),initialize:true};
    const result=await command('profileSave',{profile:{...draft,id},expectedFingerprint:create?'':state.selectedFingerprint,controls});
    if(result?.id!==id)throw Error('Profile selection changed. Reopen the profile to check the saved setup.');
    try{
      await command('signalConfigure',{...controls,streamTelemetry:state.settings?.streamTelemetry,restart:false,profileId:id});
    }catch(e){throw Error('Profile and controls saved. Timing settings could not be applied. '+String(e));}
    preview(null);note(create?'Imported as a new shot profile.':'Saved profile version restored.');
  }
  return <Disclosure title="Manage profiles and versions" onToggle={expand}>
    {opened&&<>
    <StatusText>Snapshots are saved locally when Auto-Green observes changes. Up to 30 per profile, subject to storage space. Shared game settings, footage and learned shot history stay separate.</StatusText>
    {error&&<Notice tone="danger">{error}</Notice>}
    {active&&<StatusText>Stop capture before restoring, importing or copying settings.</StatusText>}
    <div className="button-group">
      <Button disabled={!profile||busy} onClick={()=>download('Auto-Green-profile.json',JSON.stringify({format:'auto-green/1',version:now},null,2))}>Export shot profile</Button>
      <Button disabled={busy||!!active} onClick={async()=>{
        const [file]=await pickFiles('.json');if(!file)return;
        try{
          if(file.size>2000000)throw Error('Profile exceeds 2 MB.');
          const data=JSON.parse(await file.text()),v=data?.version;
          if(data?.format!=='auto-green/1'||!validTransfer(v))throw Error('Choose a valid Auto-Green profile export.');
          preview(v);note('');
        }catch(e){preview(null);note(String(e));}
      }}>Import shot profile</Button>
      <Button disabled={busy||!!active||!profile} onClick={()=>void run(async()=>{await command('profileDuplicate',{id:profile.id,name:profile.name+' copy'});note('Profile duplicated.');})}>Duplicate current profile</Button>
    </div>
    {pending&&<Card title="Import preview" description={pending.profile.name}>
      <Comparison before={now} after={pending}/>
      <Button disabled={busy||!!active} onClick={()=>void run(()=>apply(pending,true))}>Save as new profile</Button><Button onClick={()=>preview(null)}>Cancel import</Button>
    </Card>}
    {profile&&<>
      {comparisons.length>0&&<Field label="Compare with saved setup"><Select value={choice||'*'} onValueChange={choose}>
        <SelectOption value="*">Choose a profile or version</SelectOption>
        {comparisons.map((v:Version)=><SelectOption key={v.time} value={String(v.time)}>{v.profile.name} · {v.time<0?"Profile only":new Date(v.time).toLocaleString()}</SelectOption>)}
      </Select></Field>}
      {other&&<><Comparison before={now} after={other.time<0?{...now,profile:other.profile}:other}/>
        {other.profile.id===profile.id&&<Button disabled={busy||!!active} onClick={()=>void run(()=>apply(other,false))}>Restore this version</Button>}</>}
      <Disclosure title="Configuration change log">
        {(cfg.controlChanges??[]).length>0&&<Disclosure title="Player and tuning controls">
          {cfg.controlChanges.map((change:any,i:number)=><StatusText key={i}>{new Date(change.time).toLocaleString()} · {change.source} · {change.setting} · {change.before||'Default'} → {change.after}</StatusText>)}
        </Disclosure>}
        {prior.map((v,i)=><Disclosure key={v.time} title={new Date(v.time).toLocaleString()+' · '+v.source}>
          {prior[i+1]?<Comparison before={prior[i+1]} after={v}/>:<StatusText>Oldest retained snapshot.</StatusText>}
        </Disclosure>)}
        <StatusText>See Analytics for each recorded Auto-Tune and manual review adjustment.</StatusText>
      </Disclosure>
      <Disclosure title="Copy game mode calibration">
        {!available.length?<StatusText>Calibrate a mode or record a learned mode baseline first.</StatusText>:<>
          <div className="meter-game-grid">
            <Field label="Copy from mode"><Select value={source||'*'} onValueChange={from}><SelectOption value="*">Choose source</SelectOption>{available.map(m=><SelectOption key={m.id} value={m.id}>{m.label}</SelectOption>)}</Select></Field>
            <Field label="Copy to mode"><Select value={target||'*'} onValueChange={to}><SelectOption value="*">Choose destination</SelectOption>{GAME_MODES.map(m=><SelectOption key={m.id} value={m.id}>{m.label}</SelectOption>)}</Select></Field>
          </div>
          <Toggle label="Copy release timing" checked={timing} onChange={copyTime}/>
          <Toggle label="Copy tempo offset" checked={tempo} onChange={copyTempo}/>
          {source&&target&&<StatusText>Timing {ms(destination.timingMs)} → {ms(copied.timingMs)} · Tempo {ms(destination.tempoMs)} → {ms(copied.tempoMs)}</StatusText>}
          <Button disabled={busy||!!active||!finite(origin.timingMs)||!GAME_MODES.some(m=>m.id===target)||source===target||(!timing&&!tempo)} onClick={()=>void run(async()=>{
            await command('signalConfigure',{...meterArguments({...cfg,baselines:{...baselines,[target]:copied}},initialTiming(state.settings)),restart:false});note('Mode calibration copied.');
          })}>Copy selected settings</Button>
        </>}
      </Disclosure>
    </>}
    {message&&<StatusText live>{message}</StatusText>}
    </>}
  </Disclosure>;
}
