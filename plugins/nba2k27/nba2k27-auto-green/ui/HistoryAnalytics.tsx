import { React, Button, Card, DataTable, Disclosure, Field, Input, MetricGrid, MetricTile, Notice, Select, SelectOption,
  StatusText, useEffect, useRef, useState, type VisionWorkspaceProps } from './host.js';
import { attempts, combine, counts, emptyFilters, eq, interval, percentage, readAll, reportedFields, unclassified, useRead,
  verify, where, type Bucket, type Command, type Filters, type Row, type Rule } from './History.js';
import { csv, date, download, ms } from './Performance.js';
import { findGameMode } from './ShotProfile.js';
import { ShotDistribution } from './ShotDistribution.js';
import { TimingRecommendations } from './TimingRecommendations.js';

const timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone;
const day = {unit:'day',timeZone};
const displayTime = (raw:string) => new Date(raw).toLocaleString();
const recent = (a:Bucket,b:Bucket)=>Date.parse(b.lastUtc)-Date.parse(a.lastUtc);
const modeLabel = (id?:string) => findGameMode(id)?.label ?? id ?? 'Unclassified';
const fields = ['profileId','profileName','gameMode','configurationKey','sessionId','timing','tempo','coverage','actionCorrectionMs',
  'shotType','movingAtPress','strokeDurationMs','streamJoin','streamInterval','pingMs'];
const summary = [...counts,{name:'timingSpread',op:'stdev',field:'actionCorrectionMs'},
  {name:'tempoSpread',op:'stdev',field:'strokeDurationMs'}];
const groupings = [
  ['day','Day'], ['sessionId','Session'], ['timing','Timing grade'], ['tempo','Tempo grade'], ['profileId','Profile'],
  ['gameMode','Game mode'], ['configurationKey','Configuration'], ['shotType','Shot type'], ['movingAtPress','Movement'],
  ['coverage','Coverage'], ['distance','Distance'], ['pingMs','Stream latency'], ['streamJoin','Stream coverage']
];

function caption(bucket:Bucket,by:string) {
  if(by==='day') return new Date(bucket.startUtc!).toLocaleDateString();
  if(bucket.group==null) return 'Unclassified';
  if(by==='sessionId') return displayTime(bucket.firstUtc);
  if(by==='profileId') return bucket.profileName || String(bucket.group);
  if(by==='gameMode') return modeLabel(String(bucket.group));
  if(by==='movingAtPress') return bucket.group?'Moving':'Set';
  if(by==='pingMs') return ms(bucket.group);
  return String(bucket.group);
}
async function aggregate(command:Command, group:string, filter?:Rule, by?:string, measures=counts as Row[]):Promise<Bucket[]> {
  const options=by==='day'?{bucket:day}:by?{groupBy:by}:{};
  return verify(await command('historyAggregate',{table:attempts,where:filter,group,measures,...options})).buckets;
}
function Choice({label,selected,rows,by,onChange}:{label:string;selected:string;rows:Bucket[];by:string;onChange:(s:string)=>void}) {
  return <Field label={label}><Select value={selected||'*'} onValueChange={v=>onChange(v==='*'?'':v)}>
    <SelectOption value="*">All</SelectOption>
    {rows.map(b=>{
      const value=String(b.group??unclassified);
      return <SelectOption key={value} value={value}>{caption(b,by)} · {b.values.shots} shots</SelectOption>;
    })}
  </Select></Field>;
}
function Rates({data}:{data?:Bucket}){
  const v=data?.values, valid=v?.graded??0, early=v?.early??0, late=v?.late??0, green=v?.green??0;
  return <><MetricGrid>
    <MetricTile label="Attempts" value={String(v?.shots??0)}/>
    <MetricTile label="Graded" value={String(valid)}/>
    <MetricTile label="Green rate" value={percentage(green,valid)} detail={valid?'95% interval '+interval(green,valid):'No graded shots'}/>
    <MetricTile label="Early" value={String(early)}/>
    <MetricTile label="Late" value={String(late)}/>
    <MetricTile label="Timing bias" value={valid?(early===late?'Balanced':percentage(Math.abs(early-late),valid)+(early>late?' early':' late')):'—'}/>
    <MetricTile label="Clean samples" value={String(v?.clean??0)}/>
  </MetricGrid><StatusText>Green rate uses graded attempts. The interval estimates sampling uncertainty. Bias is the difference between early and late counts divided by graded attempts.</StatusText></>;
}
function Trends({props,filter}:{props:VisionWorkspaceProps;filter:Filters}) {
  const [by,choose]=useState('day'),[limit,more]=useState(12);
  const read=useRead(props,JSON.stringify([by,filter]),cmd=>aggregate(cmd,'trend',where(filter),by,summary));
  const rows=(read.data??[]).slice().sort(recent);
  return <Card title="Trends and grades">
    <Field label="Group results by"><Select value={by} onValueChange={v=>{choose(v);more(12);}}>
      {groupings.map(([value,name])=><SelectOption key={value} value={value}>{name}</SelectOption>)}
    </Select></Field>
    {read.error?<Notice tone="danger">{read.error}</Notice>:!rows.length?<StatusText>{read.data?'No matching results.':'Loading history…'}</StatusText>:
      <DataTable caption={by==='day'?'Daily trend · '+timeZone:'Grades by '+groupings.find(g=>g[0]===by)?.[1].toLowerCase()}
        headers={['Group','Graded','Green','Early','Late','Clean','Timing σ','Tempo σ']}
        rows={rows.slice(0,limit).map((b,i)=>({key:String(i),cells:[
          caption(b,by),b.values.graded,percentage(b.values.green??0,b.values.graded??0),b.values.early,b.values.late,
          b.values.clean,ms(b.values.timingSpread),ms(b.values.tempoSpread)
        ]}))}/>}
    {rows.length>limit&&<Button onClick={()=>more(limit+25)}>Show more groups</Button>}
    <StatusText>Timing σ measures correction spread. Tempo σ measures stroke duration spread.</StatusText>
  </Card>;
}

function Exports({props,filter}:{props:VisionWorkspaceProps;filter:Filters}){
  const [busy,working]=useState(false),[message,report]=useState('');
  const generation=useRef(0);
  useEffect(()=>()=>{generation.current++;},[]);
  async function exportRows(format:'CSV'|'JSONL'){
    const id=++generation.current;
    const args={table:attempts,where:where(filter),fields:reportedFields,group:'shotExport'};
    working(true);report('');
    try {
      if(format==='JSONL'){
        const result=verify(await props.command('historyExport',args));
        if(generation.current===id) report('Exported '+result.count+' attempts to '+result.fileName+'.');
      }else{
        const rows=await readAll(props.command,args,()=>generation.current===id);
        if(generation.current!==id)return;
        download('Auto-Green.csv',csv(rows),'text/csv');
        report('Exported '+rows.length+' attempts.');
      }
    } catch(e){if(generation.current===id)report(String(e));}
    finally {if(generation.current===id)working(false);}
  }
  return <><div className="button-group">
    <Button disabled={busy} onClick={()=>void exportRows('CSV')}>Export CSV</Button>
    <Button disabled={busy} onClick={()=>void exportRows('JSONL')}>Export JSONL</Button>
  </div><StatusText live>{busy?'Exporting the complete selection…':message}</StatusText></>;
}
function Evidence({props,id}:{props:VisionWorkspaceProps;id:string}) {
  const [hint,notify]=useState('');
  const read=useRead(props,id,async cmd=>{
    const detail=verify(await cmd('historyDetail',{table:attempts,id}));
    const evidence=verify(await cmd('historyEvidence',{id}));
    return {detail,items:evidence.items as Row[]};
  });
  async function open(e:Row){
    try {
      const result=verify(await props.command('historyEvidenceOpen',{evidenceId:e.evidenceId,as:e.kind==='shotClip'?'player':'folder'}));
      notify(result.opened?'Opened recording.':'Evidence is '+result.availability+'.');
    } catch {notify('Evidence is no longer available. Refresh history to check again.');}
  }
  if(read.error) return <Notice>{read.error}</Notice>;
  if(!read.data) return <StatusText>Loading shot…</StatusText>;
  const {detail,items}=read.data, row=detail.row;
  return <div className="stack">
    <StatusText>{date(row)} · {row.profileName} · {modeLabel(row.gameMode)} · {row.message}</StatusText>
    <StatusText>Correction {ms(row.actionCorrectionMs)} · Fill speed {row.fillSpeedPxPerMs??'—'} px/ms · Ping {ms(row.pingMs)} · {row.streamJoin==='matched'?'Stream interval '+row.streamInterval:row.streamJoin==='gap'?'Missing stream interval':'No linked stream'}</StatusText>
    {detail.reviews.map((r:Row)=><StatusText key={r.id}>Manual review · {date(r)} · {r.message}</StatusText>)}
    {items.length?items.map(e=><Button key={e.evidenceId} disabled={!['local','archived'].includes(e.availability)} onClick={()=>void open(e)}>{e.kind} · {e.availability}</Button>):<StatusText>No linked recording.</StatusText>}
    {hint&&<StatusText live>{hint}</StatusText>}
  </div>;
}

function Comparison({props,pair}:{props:VisionWorkspaceProps;pair:[string,string]}) {
  const read=useRead(props,JSON.stringify(pair),async command=>{
    return Promise.all(pair.map(async (sessionId,i)=>{
      const context=verify(await command('historySessionContext',{sessionId}));
      const list=await aggregate(command,'comparison'+i,eq('sessionId',sessionId),'configurationKey');
      const profiles=await aggregate(command,'compareProfile'+i,eq('sessionId',sessionId),'profileId');
      return {context,profile:profiles.length===1?profiles[0].group:null,config:list.length===1?list[0].group:null,values:list[0]?.values};
    }));
  });
  if(read.error) return <Notice>{read.error}</Notice>;
  if(!read.data) return <StatusText>Loading session context…</StatusText>;
  const [a,b]=read.data;
  if(!a.profile||!a.config||!a.context.modeKey||a.profile!==b.profile||a.config!==b.config||a.context.modeKey!==b.context.modeKey||
    a.context.profileRevision!==b.context.profileRevision) return <StatusText>Choose two sessions with the same profile, mode and configuration.</StatusText>;
  return <><DataTable caption="Comparable sessions" headers={['Session','Game build','Studio','Add-on','Graded','Green','Clean']}
    rows={read.data.map(({context,values:v},i)=>({key:String(i),cells:[i?'After':'Before',context.gameBuild??'Unknown',context.hostBuild??'Unknown',context.pluginVersion??'Unknown',
      v.graded,percentage(v.green??0,v.graded??0),v.clean]}))}/>
    <StatusText>Session comparisons describe observed changes. Unknown build information limits attribution.</StatusText></>;
}

function ChangeComparison({props,change}:{props:VisionWorkspaceProps;change:Row}){
  const read=useRead(props,change.id,async command=>{
    const base=combine(eq('profileId',change.profileId),eq('gameMode',change.modeKey),eq('configurationKey',change.configurationKey),
      eq('sessionId',change.sessionId),{segment:'clean'});
    return Promise.all(['lt','gte'].map(async op=>(await aggregate(command,'change'+op,
      combine(base,{field:'timestampUtc',op,value:change.timestampUtc})))[0]?.values));
  });
  if(read.error) return <Notice>{read.error}</Notice>;
  if(!read.data) return <StatusText>Loading comparison…</StatusText>;
  return <StatusText>{read.data.map((v,i)=>(i?'From change':'Before')+' · '+(v?.clean??0)+' clean · '+percentage(v?.green??0,v?.graded??0)+' green').join(' / ')} · Same session, profile, configuration and mode.</StatusText>;
}
function Records({props,filter,table}:{props:VisionWorkspaceProps;filter:Filters;table:string}) {
  const isShot=table===attempts, review=table==='ShotReviews';
  const [stack,setStack]=useState<string[]>([]),[selected,select]=useState<Row>();
  const after=stack.at(-1);
  const read=useRead(props,JSON.stringify([filter,table,after]),async command=>verify(await command('historyPage',{
    table,group:'rows'+table,where:where(filter,table),...(isShot?{fields}:review?{
      fields:['profileId','gameMode','attemptId','previousCorrectionMs','nextCorrectionMs','message']
    }:{}),limit:50,withTotal:true,...(after?{after}:{})
  })));
  const page=read.data;
  const title=isShot?'Recorded attempts':review?'Manual reviews':'Adjustment history';
  return <Disclosure title={title+(page?' · '+page.total:'')}>
    {read.error?<Notice tone="danger">{read.error}</Notice>:!page?<StatusText>Reading history…</StatusText>:!page.items.length?
      <StatusText>No records in this selection.</StatusText>:<>
      {review && filter.config && <StatusText>Reviews use the selected profile, mode, session and dates. The configuration is recorded on their linked attempt.</StatusText>}
      {page.items.map((r:Row)=>{
        const detail=isShot?r.id:r.attemptId;
        const comparable=!isShot&&!review&&r.profileId&&r.modeKey&&r.sessionId&&r.configurationKey;
        return <div className="stack" key={r.id}>
          <StatusText>{date(r)} · {modeLabel(isShot?r.gameMode:r.modeKey??r.gameMode)} · {isShot?
            [r.profileName,r.shotType,r.timing||'Ungraded',r.tempo,ms(r.actionCorrectionMs)].filter(Boolean).join(' · '):
            review?[r.profileId,r.message,ms(r.previousCorrectionMs)+' → '+ms(r.nextCorrectionMs)].filter(Boolean).join(' · '):
            [r.profileId,r.actor||'Unknown actor',r.setting,ms(r.oldValueMs)+' → '+ms(r.newValueMs),
              r.appliedValueMs!=null?'Applied '+ms(r.appliedValueMs):'',
              ({persisted:'Saved',sessionOnly:'Session only',saveFailed:'Save failed',rejected:'Rejected'} as Row)[r.saveOutcome]??'Save unknown',r.reason].filter(Boolean).join(' · ')}</StatusText>
          {(detail||comparable)&&<Button variant="ghost" aria-expanded={selected?.id===r.id}
            onClick={()=>select(selected?.id===r.id?undefined:r)}>{detail?'Inspect shot':'Compare clean grades'} · {date(r)}</Button>}
          {selected?.id===r.id&&(detail?<Evidence props={props} id={detail}/>:<ChangeComparison props={props} change={r}/>)}
        </div>;
      })}
      <div className="button-group">
        {after&&<Button onClick={()=>{setStack(stack.slice(0,-1));select(undefined);}}>Newer records</Button>}
        {page.next&&<Button onClick={()=>{setStack([...stack,page.next]);select(undefined);}}>Older records</Button>}
      </div>
    </>}
  </Disclosure>;
}

export function HistoryAnalytics(props:VisionWorkspaceProps){
  const [filter,set]=useState<Filters>(emptyFilters);
  const [compare,other]=useState('');
  const [revision,refresh]=useState(0);
  const change=(key:keyof Filters,value:string)=>{set({...filter,[key]:value,...(key==='session'?{}:{session:''})});other('');};
  const key=JSON.stringify([filter,revision]);
  const query=where(filter);
  const selection=useRead(props,String(revision),async cmd=>{
    const profile=await aggregate(cmd,'profileOptions',undefined,'profileId');
    const mode=await aggregate(cmd,'modeOptions',undefined,'gameMode');
    const config=await aggregate(cmd,'configOptions',undefined,'configurationKey');
    return {profile,mode,config};
  });
  const sessions=useRead(props,JSON.stringify([{...filter,session:''},revision]),async cmd=>
    (await aggregate(cmd,'sessionOptions',where({...filter,session:''}),'sessionId')).sort(recent));
  const totals=useRead(props,key,async cmd=>(await aggregate(cmd,'totals',query))[0]??null);
  const message=totals.error||sessions.error||selection.error;
  const pair=[filter.session,compare].map(id=>sessions.data?.find(b=>b.group===id)).filter((x):x is Bucket=>!!x).sort((a,b)=>recent(b,a));
  const s=props.status??props.state?.status??{};
  return <>
    <Card title="Shot analytics" description="All saved attempts in the selection. Manual reviews and unreadable grades are excluded from the green rate.">
      <div className="meter-game-grid">
        <Field label="From"><Input type="date" value={filter.from} onChange={e=>change('from',e.target.value)}/></Field>
        <Field label="Through"><Input type="date" value={filter.through} onChange={e=>change('through',e.target.value)}/></Field>
        <Choice label="Filter profile" selected={filter.profile} rows={selection.data?.profile??[]} by="profileId" onChange={v=>change('profile',v)}/>
        <Choice label="Filter mode" selected={filter.mode} rows={selection.data?.mode??[]} by="gameMode" onChange={v=>change('mode',v)}/>
        <Choice label="Configuration" selected={filter.config} rows={selection.data?.config??[]} by="configurationKey" onChange={v=>change('config',v)}/>
        <Choice label="Session" selected={filter.session} rows={sessions.data??[]} by="sessionId" onChange={v=>change('session',v)}/>
        {filter.session&&filter.session!==unclassified&&<Choice label="Compare session" selected={compare} by="sessionId"
          rows={(sessions.data??[]).filter(b=>b.group&&b.group!==filter.session)} onChange={other}/>}
      </div>
      <div className="button-group">
        <Button onClick={()=>refresh(n=>n+1)}>Refresh history</Button>
        <Button onClick={()=>{set(emptyFilters);other('');}}>Clear filters</Button>
      </div>
      {message && <Notice tone="danger">{message}</Notice>}
      {s.history?.state==='importing'&&<StatusText live>Import in progress. Totals may change.</StatusText>}
      {totals.data===undefined?!totals.error&&<StatusText live>Loading history…</StatusText>:totals.data?
        <><Rates data={totals.data}/><Exports key={key} props={props} filter={filter}/></>:<StatusText>No shots in this selection.</StatusText>}
      {pair.length===2 && <Comparison props={props} pair={[String(pair[0].group),String(pair[1].group)]}/>}
    </Card>
    <Trends key={key} props={props} filter={filter}/>
    <TimingRecommendations {...props}/>
    <Card title="Attempts and corrections" description="Each correction shows the proposed value and its save outcome. A failed save may still affect the current session.">
      {[attempts,'ShotReviews','CalibrationHistory'].map(table=><Records key={key+table} props={props} filter={filter} table={table}/>)}
    </Card>
    {Array.isArray(s.ocrHistory)&&s.ocrHistory.length>0&&<Disclosure title="Live controller measurements">
      <StatusText>These detailed measurements use the live feedback buffer independently of the history filters.</StatusText>
      <ShotDistribution history={s.ocrHistory} profileId={props.state?.selectedProfile?.id} shots={s.ocrHistory.filter((r:Row)=>!r.manualReview)}/>
    </Disclosure>}
  </>;
}
