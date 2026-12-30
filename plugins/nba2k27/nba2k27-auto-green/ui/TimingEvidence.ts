import {clean,graded,green,limits,type Row} from './History.js';

// Freeze these rules before running the held-out replay. See docs/history-evaluation.md.
export const policy = Object.freeze({sessions:9, minimum:30, perArm:2, gain:.10, regression:.10, step:2, cooldown:86400000});
export type Scope = {profileId:string;configurationKey:string;modeKey:string};
export type Context = {hostBuild?:string;pluginVersion?:string;gameBuild?:string;modelHash?:string;profileRevision?:string};
export type PolicyStatus = Context & {revisionToken:string;allowApply:boolean;allowRollback:boolean;currentMs:number;
  undoId?:string;lastAppliedUtc?:string;previousMs?:number};
const versions:(keyof Context)[]=['hostBuild','pluginVersion','gameBuild','modelHash','profileRevision'];
export const comparable=(a:Context,b?:Context)=>!!b&&versions.every(key=>!!a[key]&&a[key]===b[key]);

function outcome(rows:Row[]) {
  const count=rows.length,good=rows.filter(green).length;
  const ids=[...new Set<string>(rows.map(r=>r.sessionId))];
  const [low,high]=limits(good,count);
  return {count,good,low,high,rate:count?good/count:0,ids};
}
type Outcome=ReturnType<typeof outcome>;
export type Evidence={action:'apply'|'undo'|'observe';reason:string;excluded:number;clean:number;
  sessionIds:readonly string[];sampleCount:number;prior?:Outcome;next?:Outcome;proposedMs?:number};
const qualified=(arm:Outcome)=>arm.count>=policy.minimum && arm.ids.length>=policy.perArm;
const better=(a:Outcome,b:Outcome,threshold:number)=>qualified(a)&&qualified(b)&&b.rate-a.rate>=threshold&&b.low>a.high;
function split(rows:Row[],field:string){
  const eligible=rows.filter(s=>Number.isFinite(s[field])).sort((a,b)=>a[field]-b[field]);
  const boundary=eligible.length?eligible[Math.floor((eligible.length-1)/2)][field]:null;
  return {boundary,low:outcome(eligible.filter(s=>s[field]<=boundary)),high:outcome(eligible.filter(s=>s[field]>boundary))};
}

export function evaluate(rows:Row[],scope:Scope,status:PolicyStatus,contexts:Map<string,Context>,now:number) {
  const scoped=rows.filter(r=>r.profileId===scope.profileId&&r.gameMode===scope.modeKey&&r.configurationKey===scope.configurationKey);
  const matched=scoped.filter(r=>r.sessionId && comparable(status,contexts.get(r.sessionId)));
  const uncontested=(r:Row)=>graded(r)&&!r.contested&&(!r.coverage||['Open','Wide Open'].includes(r.coverage));
  // Legacy rows can describe this selection. They never enter a recommendation without verified identities.
  const descriptiveOnly=!comparable(status,status);
  const observations=descriptiveOnly?scoped:matched;
  const measured=observations.filter(clean),certain=observations.filter(uncontested);
  const usable=matched.filter(r=>clean(r)&&Number.isFinite(r.actionCorrectionMs));
  const order=[...new Set<string>(usable.slice().sort((a,b)=>Date.parse(a.timestampUtc)-Date.parse(b.timestampUtc)).map(r=>r.sessionId))];
  const reserved=new Set(order.slice(-Math.ceil(order.length/3)));
  const discovery=usable.filter(r=>!reserved.has(r.sessionId));
  const confirm=usable.filter(r=>reserved.has(r.sessionId));
  const observation:Evidence={action:'observe',reason:'',clean:usable.length,excluded:rows.length-usable.length,
    sessionIds:[],sampleCount:0};
  const result=(reason:string,proposal?:Partial<Evidence>)=>({
    decision:{...observation,reason,...proposal},
    sessions:order.length,
    unmatched:rows.length-matched.length,ambiguous:matched.filter(r=>!graded(r)).length,
    contested:matched.filter(r=>graded(r)&&!uncontested(r)).length,descriptiveOnly,
    fill:split(measured,'fillSpeedPxPerMs'),ping:split(measured,'pingMs'),correction:split(measured,'actionCorrectionMs'),
    backup:outcome(certain.filter(r=>r.usedTimingBackup===true)),regular:outcome(certain.filter(r=>r.usedTimingBackup===false))
  });
  const candidate=(action:'apply'|'undo',prior:Outcome,next:Outcome,proposedMs:number):Partial<Evidence>=>({
    action,prior,next,proposedMs,sampleCount:prior.count+next.count,sessionIds:Object.freeze([...new Set([...prior.ids,...next.ids])])
  });
  if (!Number.isFinite(status.currentMs)||!status.revisionToken||!comparable(status,status))
    return result('No change. Current build, profile or model identity is incomplete.');
  const changed=status.lastAppliedUtc?Date.parse(status.lastAppliedUtc):null;
  if(changed!==null&&(!Number.isFinite(changed)||now-changed<policy.cooldown))return result('No change during the 24-hour cooldown.');
  if(status.undoId){
    if(changed!==null&&typeof status.previousMs==='number'&&status.previousMs!==status.currentMs){
      const before=outcome(usable.filter(s=>s.actionCorrectionMs===status.previousMs&&Date.parse(s.timestampUtc)<changed));
      const after=outcome(usable.filter(s=>s.actionCorrectionMs===status.currentMs&&Date.parse(s.timestampUtc)>=changed));
      if(better(after,before,policy.regression)&&!after.ids.some(id=>before.ids.includes(id)))
        return result('The newer correction regressed across separate sessions.',candidate('undo',after,before,status.previousMs));
    }
    return result('No change. Monitoring the last adjustment for regression.');
  }
  if(order.length<policy.sessions)return result('No change. At least nine comparable sessions are needed.');
  const arm=(set:Row[],ms:number)=>outcome(set.filter(r=>r.actionCorrectionMs===ms));
  const prior=arm(discovery,status.currentMs);
  const alternatives=[...new Set<number>(discovery.map(r=>r.actionCorrectionMs))]
    .filter(ms=>ms!==status.currentMs&&Math.abs(ms-status.currentMs)<=policy.step)
    .map(ms=>({ms,stats:arm(discovery,ms)})).filter(a=>better(prior,a.stats,policy.gain))
    .sort((a,b)=>b.stats.rate-a.stats.rate||b.stats.count-a.stats.count||Math.abs(a.ms-status.currentMs)-Math.abs(b.ms-status.currentMs));
  const pick=alternatives[0];
  if(!pick)return result('No change. No comparable correction reached the discovery threshold.');
  const baseline=arm(confirm,status.currentMs),test=arm(confirm,pick.ms);
  if(!better(baseline,test,policy.gain))return result('No change. The held-out results did not confirm an improvement.');
  const support=candidate('apply',baseline,test,pick.ms);
  support.sessionIds=Object.freeze([...new Set([...prior.ids,...pick.stats.ids,...support.sessionIds!])]);
  support.sampleCount!+=prior.count+pick.stats.count;
  return result('One previously observed release setting improved both comparisons.',support);
}
