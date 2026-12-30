import { useEffect, useRef, useState, type VisionWorkspaceProps } from './host.js';

export type Row = Record<string, any>;
export type Command = VisionWorkspaceProps['command'];
export type Rule = {field: string; op: string; value?: string | number | boolean | null}
  | {segment: string} | {all: Rule[]} | {any: Rule[]};
export type Filters = {from: string; through: string; profile: string; mode: string; session: string; config: string};
export type Bucket = { group: string | number | null; startUtc?: string; firstUtc: string; lastUtc: string;
  profileName?: string; values: Record<string, number | null> };
export const attempts = 'ShotAttempts';
export const unclassified = '(unknown)';
export const emptyFilters: Filters = {from:'', through:'', profile:'', mode:'', session:'', config:''};
export const reportedFields = ['profileId','profileName','gameMode','configurationKey','sessionId','runId','sessionGeneration',
  'receiptId','shotType','timing','tempo','coverage','distance','feedbackEligible','cancellationReason','disposition',
  'contested','strokeClamped','usedTimingBackup','usedCaptureGapTiming','streamDelayChanging','streamCanAdapt',
  'actionCorrectionMs','actionTempoCorrectionMs','previousCorrectionMs','nextCorrectionMs','previousTempoCorrectionMs',
  'nextTempoCorrectionMs','sessionOffsetMs','strokeDurationMs','actualReleaseFromPressMs','forecastTargetFromPressMs',
  'pingMs','pingSource','streamJitterMs','streamDecodeMs','streamDelayAdjustmentMs','movingAtPress','backupReason',
  'fillSpeedPxPerMs','adjustmentMethod','message','streamJoin','streamInterval','venue','teamSize'];
export const counts = [{name:'shots',op:'count'}, ...['graded','green','early','late','clean'].map(segment => ({name:segment,op:'count',segment}))];
export const eq = (field:string, value:string):Rule => value === unclassified
  ? {field,op:'isNull'} : {field,op:'eq',value};
export const combine = (...parts: (Rule | undefined)[]):Rule | undefined => {
  const all = parts.filter((p):p is Rule => !!p);
  return all.length ? (all.length === 1 ? all[0] : {all}) : undefined;
};
// Local calendar dates can span 23 or 25 hours. Use the next local midnight as an exclusive upper bound.
export function where(f:Filters, table = attempts):Rule | undefined {
  const conditions:Rule[]=[];
  if (f.from) conditions.push({field:'timestampUtc',op:'gte',value:new Date(f.from+'T00:00:00').toISOString()});
  if (f.through) {
    const end = new Date(f.through+'T00:00:00');
    end.setDate(end.getDate()+1);
    conditions.push({field:'timestampUtc',op:'lt',value:end.toISOString()});
  }
  if (f.profile) conditions.push(eq('profileId',f.profile));
  if (f.mode) conditions.push(eq(table==='CalibrationHistory'?'modeKey':'gameMode',f.mode));
  if (f.session) conditions.push(eq('sessionId',f.session));
  if (f.config && table!=='ShotReviews') conditions.push(eq('configurationKey',f.config));
  return combine(...conditions);
}
export const percentage = (n:number, d:number) => d ? Math.round(100*n/d)+'%' : '—';
export function limits(green:number, graded:number):[number,number] {
  if (!graded) return [0,1];
  // Wilson score interval, 95%, binomial sampling only.
  const p=green/graded, z=1.96, k=z*z/graded, center=(p+k/2)/(1+k);
  const half=z*Math.sqrt((p*(1-p)+k/4)/graded)/(1+k);
  return [Math.max(0,center-half),Math.min(1,center+half)];
}
export function interval(green:number, graded:number) {
  if (!graded) return 'No graded shots';
  const [lo,hi]=limits(green,graded);
  return Math.floor(lo*100)+'–'+Math.ceil(hi*100)+'%';
}
export function historyEnabled(props:VisionWorkspaceProps) {
  const s=props.status??props.state?.status;
  return !!props.state?.supportsFeedbackHistory && ['ready','importing'].includes(s?.history?.state);
}
export function verify(response:any) {
  if (response?.state === 'superseded') throw new Error('Request superseded');
  if (!['ready','importing'].includes(response?.state))
    throw new Error('History unavailable'+(response?.reason?' ('+response.reason+')':'')+'.');
  return response;
}
export async function readAll(command:Command,args:Row, active:()=>boolean=()=>true):Promise<Row[]> {
  let after:string | null=null;
  const rows:Row[]=[];
  const seen=new Set<string>();
  do {
    if (!active()) throw new Error('Request superseded');
    const page=verify(await command('historyPage',{...args,limit:500,...(after?{after}:{})}));
    if (!Array.isArray(page.items)) throw new Error('Incomplete history response.');
    rows.push(...page.items);
    after=page.next;
    if (after && seen.has(after)) throw new Error('Repeated history cursor.');
    if (after) seen.add(after);
  } while (after);
  return rows;
}
export function useRead<T>(props:VisionWorkspaceProps, key:string, load:(command:Command, active:()=>boolean)=>Promise<T>, enabled=true) {
  const work=useRef(load), command=useRef(props.command);
  command.current=props.command; work.current=load;
  const [reply, set]=useState<{key:string; data?:T; error?:string}>();
  const [revision,refresh]=useState(0);
  const on=enabled&&historyEnabled(props);
  const status=props.status??props.state?.status;
  // A stream counter also advances the database sequence. Only refresh the shot panel on new feedback or import completion.
  const change = [status?.ocrFeedback?.timestampUtc,status?.history?.state,revision].join('/');
  useEffect(()=>{
    if (!on) {set(undefined);return;}
    let active=true;
    const read=async()=>{
      try {
        const data=await work.current(command.current,()=>active);
        if (active) set({key,data});
      } catch(e) { if(active) set({key,error:e instanceof Error?e.message:String(e)}); }
    };
    void read();
    return ()=>{active=false;};
  },[key,on,change]);
  return {data:on&&reply?.key===key?reply.data:undefined,error:on&&reply?.key===key?reply.error:'',refresh:()=>refresh(n=>n+1)};
}

export function validIdentity(s:Row) {
  return typeof s.runId==='string' && /[^\p{White_Space}\uFEFF]/u.test(s.runId)
    && Number.isSafeInteger(s.receiptId) && s.receiptId>0;
}
export function identity(s:Row) {
  return s.id ?? (validIdentity(s) ? 'attempt/'+s.runId+'/'+s.receiptId :
    JSON.stringify([s.timestampUtc,s.profileId,s.receiptId,s.shotToken,s.captureTicks]));
}

export const graded = (s: Row) => /^(early|slightlyEarly|excellent|slightlyLate|late)$/.test(s.timing) && !s.cancellationReason && !s.disposition;
export const green = (s: Row) => graded(s) && s.timing === 'excellent' && (!s.tempo || ['none','excellent'].includes(s.tempo));
export const clean = (s: Row) => graded(s) && s.feedbackEligible === true && !s.contested && !s.strokeClamped &&
  !s.usedTimingBackup && !s.usedCaptureGapTiming && !s.streamDelayChanging && (s.streamCanAdapt ?? s.streamTelemetry?.canAdapt) !== false &&
  (!s.coverage || /^(wide )?open$/i.test(s.coverage)) && (s.shotType !== 'rhythm' || /^(none|excellent|fast|slow|slightlyFast|slightlySlow)$/.test(s.tempo));
