import { React, Button, Card, MetricGrid, MetricTile, StatusText, useEffect, useState, type VisionWorkspaceProps } from './host.js';

type End = {gameId:string; observedSeconds:number; spanSeconds:number; startedAtZero:boolean; threePointProgress:number; midRangeProgress:number};
type Reward = {gameId:string; vc:number; source:string};
type Bucket = {group:string|null; values:{count:number}};
type History = {games: End[]; rewards: Reward[]; kinds: Bucket[]; shots: Bucket[]; makes: Bucket[]; outcomes: Bucket[]};
const table='AutopilotObservations';

export function pace(games:End[], rewards:Reward[]){
  const timed=games.filter(g=>g.startedAtZero && g.spanSeconds>=60 && g.observedSeconds>=g.spanSeconds*.9
    && g.observedSeconds<=g.spanSeconds && Number.isInteger(g.threePointProgress) && Number.isInteger(g.midRangeProgress));
  const hours=timed.reduce((sum,g)=>sum+g.observedSeconds,0)/3600;
  const verified=timed.flatMap(g=>{
    const hits=rewards.filter(r=>r.gameId===g.gameId && r.source==='repeatedEarnedVc' && Number.isInteger(r.vc) && r.vc>0);
    return hits.length===1?[{seconds:g.observedSeconds,vc:hits[0].vc}]:[];
  });
  const rate=(key:'threePointProgress'|'midRangeProgress')=>timed.length<3?null:timed.reduce((sum,g)=>sum+g[key],0)/hours;
  return {count:timed.length,hours,rewards:verified.length,three:rate('threePointProgress'),mid:rate('midRangeProgress'),
    vc:verified.length<3?null:Math.round(verified.reduce((sum,r)=>sum+r.vc,0)*3600/verified.reduce((sum,r)=>sum+r.seconds,0))};
}
function projection(remaining:number, rate:number|null) {
  if(remaining<=0) return 'Complete';
  if(!rate) return '—';
  return Math.ceil(remaining/rate*60)+' min';
}
export function ProgressHistory({command, profile, mode, enabled, mid, three, running}:{
  command:VisionWorkspaceProps['command'];profile?:string;mode:string;enabled:boolean;mid:number;three:number;running:boolean;
}){
  const [revision,refresh]=useState(0);
  const [history,set]=useState<History>();
  const [message,notify]=useState('');
  const current=React.useRef(command);
  current.current=command;
  useEffect(()=>{
    if(!enabled||!profile)return;
    let active=true;
    const query=async (action:string,group:string,args:Record<string,unknown>,kind?:string)=>{
      const result=await current.current(action,{table,group,where:{all:[
        {field:'profileId',op:'eq',value:profile},{field:'gameMode',op:'eq',value:mode},
        ...(kind?[{field:'kind',op:'eq',value:kind}]:[])
      ]},...args});
      if(!['ready','importing'].includes(result?.state))throw new Error('Gameplay history is unavailable.');
      return result;
    };
    async function read(){
      const totals=async(group:string,groupBy:string,kind?:string)=>
        (await query('historyAggregate',group,{groupBy,measures:[{name:'count',op:'count'}]},kind)).buckets;
      const kinds=await totals('observedKinds','kind');
      if(!active)return;
      const games=(await query('historyPage','observedGames',{limit:50,
        fields:['gameId','observedSeconds','spanSeconds','startedAtZero','threePointProgress','midRangeProgress']},'gameEnd')).items;
      const rewards=(await query('historyPage','observedRewards',{limit:50,fields:['gameId','vc','source']},'reward')).items;
      if(!active)return;
      const shots=await totals('observedZones','zone','attempt'), makes=await totals('scoringZones','zone','make');
      const outcomes=await totals('possessionResults','source','possessionResult');
      if(active)set({games,rewards,kinds,shots,makes,outcomes});
    }
    set(undefined);notify('');
    void read().catch(e=>{if(active)notify(String(e));});
    return ()=>{active=false;};
  },[profile,mode,enabled,revision,running]);
  if(!enabled||!profile)return null;
  const sample=pace(history?.games??[],history?.rewards??[]);
  const count=(kind:string)=>String(history?.kinds.find(b=>b.group===kind)?.values.count??'—');
  const zones=Array.from(new Set([...(history?.shots??[]),...(history?.makes??[])].map(b=>b.group)));
  return <Card title="Gameplay history" description="Observed events for this controller profile and mode. Makes require a confirmed rise in player points.">
    <Button onClick={()=>refresh(n=>n+1)}>Refresh gameplay history</Button>
    {message?<StatusText>{message}</StatusText>:!history?<StatusText>Reading observations…</StatusText>:!history.kinds.length?
      <StatusText>No recorded gameplay yet.</StatusText>:<>
      <MetricGrid>
        <MetricTile label="Shot banners" value={count('attempt')}/>
        <MetricTile label="Confirmed baskets" value={count('make')}/>
        <MetricTile label="Possessions, both teams" value={count('possession')}/>
        <MetricTile label="Turnover notices" value={count('turnover')}/>
      </MetricGrid>
      {history.outcomes.length>0&&<StatusText>Completed possessions on this team · {history.outcomes.map(b=>
        b.values.count+' '+(b.group==='confirmedPlayerPoints'?'with confirmed player scoring':b.group==='turnoverNotice'?'with a turnover notice':'unresolved')).join(' · ')}</StatusText>}
      <StatusText>Possessions with missing clock coverage or conflicting evidence remain unresolved.</StatusText>
      {zones.map(zone=><StatusText key={zone??'unknown'}>{zone??'Unknown zone'} · {history.shots.find(b=>b.group===zone)?.values.count??'—'} attempts · {history.makes.find(b=>b.group===zone)?.values.count??'—'} baskets</StatusText>)}
      <StatusText>Zone counts use separate observations. A missing shot banner cannot establish a missed shot.</StatusText>
      <MetricGrid>
        <MetricTile label="Mid-range time left" value={projection(mid,sample.mid)}/>
        <MetricTile label="Three-point time left" value={projection(three,sample.three)}/>
        <MetricTile label="VC per observed hour" value={String(sample.vc??'—')}/>
      </MetricGrid>
      <StatusText>{sample.count} qualifying games from the latest {history.games.length} completed · {(sample.hours*60).toFixed(1)} observed minutes · {sample.rewards} verified rewards.</StatusText>
      <StatusText>Estimates require three games starting at zero with at least a minute of play and 90% coverage. VC also requires three repeated reward readings from separate games. Menus and unseen time are excluded.</StatusText>
    </>}
  </Card>;
}
