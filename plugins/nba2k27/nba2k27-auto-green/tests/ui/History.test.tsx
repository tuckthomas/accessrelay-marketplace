import {afterEach, expect, it, vi} from 'vitest';
import {cleanup, fireEvent, render, screen, waitFor} from '@testing-library/react';
import {GameAddonPage} from './TestHost';
import {evaluate} from '../../dist/ui/TimingEvidence.js';
import {emptyFilters, interval, readAll, where, unclassified} from '../../dist/ui/History.js';
import {csv, unify} from '../../dist/ui/Performance.js';

afterEach(()=>{cleanup();localStorage.clear();vi.restoreAllMocks();});
const scope={profileId:'p',configurationKey:'cfg',modeKey:'theater'};
const identity={hostBuild:'host1',gameBuild:'g1',modelHash:'abc',profileRevision:'rev1',pluginVersion:'2.2.17'};
const profile={id:'p',name:'Guard',usesShotMeter:true};
const saved={state:'ready',...identity,revisionToken:'r1',currentMs:1,allowApply:false,allowRollback:false};
const contexts=new Map(Array.from({length:9},(_,i)=>['session/'+i,identity]));
const sample=Array.from({length:9*40},(_,i)=>({
  timestampUtc:new Date(Date.UTC(2026,10,1+Math.floor(i/40),0,0,i%40)).toISOString(),id:'attempt/r/'+(i+1),
  runId:'r',sessionId:'session/'+Math.floor(i/40),sequence:i+1,receiptId:i+1,gameMode:scope.modeKey,
  configurationKey:'cfg',profileId:'p',feedbackEligible:true,shotType:'button',tempo:'none',
  actionCorrectionMs:i%2?1:2,timing:i%2?'late':'excellent',pingMs:4+i%3,fillSpeedPxPerMs:i%5
})).reverse();
const now=Date.UTC(2026,11,29);

it('takes the newest third of whole sessions only for confirmation, blocks drift and requires strong evidence',()=>{
  const result=evaluate(sample,scope,saved,contexts,now);
  expect(result.decision).toMatchObject({action:'apply',sampleCount:360,proposedMs:2});
  expect(result.decision.next.ids.sort()).toEqual(['session/6','session/7','session/8']);
  expect(result.decision.sessionIds).toHaveLength(9);
  expect(evaluate(sample.slice(0,100),scope,saved,contexts,now).decision.action).toBe('observe');
  expect(evaluate(sample,{...scope,modeKey:'rec'},saved,contexts,now).decision.action).toBe('observe');
  expect(evaluate(sample,scope,{...saved,modelHash:'new'},contexts,now).decision.action).toBe('observe');
  expect(evaluate(sample,scope,{...saved,gameBuild:null},contexts,now).decision.action).toBe('observe');
  const unknown=evaluate(sample,scope,{...saved,gameBuild:null},new Map(),now);
  expect(unknown.descriptiveOnly).toBe(true);
  expect(unknown.ping.low.count+unknown.ping.high.count).toBe(360);
  expect(unknown.decision.clean).toBe(0);
  expect(evaluate(sample,scope,{...saved,lastAppliedUtc:new Date(now-1000).toISOString()},contexts,now).decision.action).toBe('observe');
  const drift=sample.map(s=>s.sequence>240?{...s,timing:'late'}:s);
  expect(evaluate(drift,scope,saved,contexts,now).decision.reason).toMatch(/held-out/);
  const excluded=sample.map((s,i)=>i%3===0?{...s,contested:true}:i%3===1?{...s,timing:'unreadable'}:{...s,usedTimingBackup:true});
  expect(evaluate(excluded,scope,saved,contexts,now)).toMatchObject({decision:{action:'observe',clean:0},contested:120,ambiguous:120});
});

it('checks regression only after the recorded application, preserving a later manual correction',()=>{
  const rows=sample.filter(s=>s.sequence<=240?s.actionCorrectionMs===2:s.actionCorrectionMs===1);
  const changed={...saved,previousMs:2,undoId:'change',lastAppliedUtc:new Date(Date.UTC(2026,10,7)).toISOString()};
  expect(evaluate(rows,scope,changed,contexts,now).decision.action).toBe('undo');
  expect(evaluate(rows,scope,{...changed,currentMs:3},contexts,now).decision.action).toBe('observe');
  expect(evaluate(rows,scope,{...changed,undoId:undefined},contexts,now).decision.action).toBe('observe');
});
it('keeps same-time ordering by sequence, preserves fallback keys and merges the committed copy once',()=>{
  const entry=sample[0];
  expect(unify([entry,{...entry,id:undefined,sessionGeneration:99},{...entry,id:undefined,manualReview:true}])).toEqual([entry]);
  const fallback={...entry,runId:'',receiptId:0};
  expect(unify([{...fallback,id:'attempt/import/b',sequence:1},{...fallback,id:'attempt/import/a',sequence:2}]).map(s=>s.id))
    .toEqual(['attempt/import/a','attempt/import/b']);
});
it('uses exclusive local midnight across DST, separates unknown modes and requests only declared columns',()=>{
  const selector=where({...emptyFilters,from:'2026-11-01',through:'2026-11-01',mode:unclassified});
  expect(selector.all[0].value).toBe(new Date(2026,10,1).toISOString());
  expect(selector.all[1]).toEqual({field:'timestampUtc',op:'lt',value:new Date(2026,10,2).toISOString()});
  expect(selector.all[2]).toEqual({field:'gameMode',op:'isNull'});
  expect(interval(10,10)).toBe('72–100%');
  expect(interval(0,0)).toBe('No graded shots');
});
it('exports every cursor page and rejects a repeated cursor',async()=>{
  const cmd=vi.fn(async (_,q)=>({state:'ready',items:q.after?[{pingMs:9}]:[{pingMs:6}],next:q.after?null:'a'}));
  const rows=await readAll(cmd,{table:'ShotAttempts',where:{segment:'graded'}});
  expect(rows).toHaveLength(2);expect(csv(rows)).toContain('"9"');
  expect(cmd.mock.calls[1][1]).toMatchObject({after:'a',limit:500,where:{segment:'graded'}});
  await expect(readAll(async()=>({state:'ready',items:[],next:'a'}),{})).rejects.toThrow('Repeated');
});

function mount(command:any){
  return render(<GameAddonPage command={command} onBack={vi.fn()} status={{history:{state:'ready'},session:{running:false}}}
    state={{plugins:[{id:'nba2k27-auto-green',name:'NBA 2K27'}],selectedPluginId:'other',profiles:[profile],selectedProfile:profile,
      supportsFeedbackHistory:true,sources:[],models:[],assistance:{key:'cfg',gameSettings:{gameMode:'theater'}},
      settings:{pluginAssistance:{enabled:true,autoOcrTiming:false}}}}
    addon={{gameId:'nba2k27-auto-green',pluginId:'nba2k27-auto-green',title:'NBA 2K27'}}/>);
}
const tab=(name:string)=>fireEvent.click(screen.getByRole('tab',{name}));
it('scopes the last 50 before paging and uses global aggregates for analytics without applying a suggestion',async()=>{
  const command=vi.fn(async(action,q)=>{
    if(action==='historyRecommendationStatus')return saved;
    if(action==='historySessionContext')return {state:'ready',...identity,modeKey:'theater',ended:true};
    if(action==='historyPage')return {state:'ready',items:q.table==='ShotAttempts'?sample.slice(0,q.limit):[],total:q.table==='ShotAttempts'?7600:0};
    if(action==='historyAggregate'){
      if(q.group==='recommendationSessions')return {state:'ready',buckets:[...contexts.keys()].map(group=>({group,values:{n:40}}))};
      return {state:'ready',buckets:[{group:q.groupBy?'p':null,startUtc:sample[0].timestampUtc,profileName:'Archived',
        values:{shots:7600,graded:6789,green:2000,early:2001,late:2788,clean:2345}}]};
    }
    return null;
  });
  mount(command);
  tab('Dashboard');
  await waitFor(()=>expect(command).toHaveBeenCalledWith('historyPage',expect.objectContaining({
    table:'ShotAttempts',pluginId:'nba2k27-auto-green',limit:50,where:{all:[
      {all:[{field:'profileId',op:'eq',value:'p'},{field:'gameMode',op:'eq',value:'theater'}]},{segment:'graded'}
    ]}
  })));
  const analyticsStart=performance.now();
  tab('Analytics');
  expect(await screen.findByText('6789',{selector:'strong'},{timeout:6000})).toBeTruthy();
  await screen.findByText('Recorded attempts · 7600',{}, {timeout:6000});
  await screen.findByText('Adjustment history · 0',{}, {timeout:6000});
  console.log('Analytics render in jsdom with synthetic scoped replies (ms)',Math.round(performance.now()-analyticsStart));
  expect(command).not.toHaveBeenCalledWith('feedbackHistoryRead',expect.anything());
  fireEvent.click(screen.getByRole('button',{name:'Review timing evidence'}));
  await screen.findByRole('button',{name:'Apply timing recommendation'},{timeout:6000});
  expect(command.mock.calls.some(([action])=>action==='historyRecommendationApply')).toBe(false);
  expect((screen.getByRole('checkbox',{name:'Automatically apply confirmed corrections'}) as HTMLInputElement).checked).toBe(false);
  expect((screen.getByRole('checkbox',{name:'Automatically undo a regression'}) as HTMLInputElement).checked).toBe(false);
  fireEvent.click(screen.getByRole('button',{name:'Apply timing recommendation'}));
  await waitFor(()=>expect(command).toHaveBeenCalledWith('historyRecommendationApply',expect.objectContaining({
    ...scope,automatic:false,revisionToken:'r1',currentMs:1,proposedMs:2,sampleCount:360,sessionIds:expect.any(Array)
  })));
});

it('displays empty scopes, repeated reviews and a missing recording without opening anything',async()=>{
  const row={...sample[0],streamJoin:'gap'};
  const command=vi.fn(async(action,q)=>{
    switch(action){
      case 'historyAggregate': return {state:'ready',buckets:[]};
      case 'historyPage': return {state:'ready',items:q.table==='ShotAttempts'?[row]:[],total:q.table==='ShotAttempts'?1:0};
      case 'historyDetail': return {state:'ready',row,reviews:[1,2].map(id=>({id,timestampUtc:row.timestampUtc,message:'Review '+id}))};
      case 'historyEvidence':return {state:'ready',items:[{evidenceId:'clip',kind:'shotClip',availability:'missing'}]};
      default:return null;
    }
  });
  mount(command);tab('Analytics');
  await screen.findByText('No shots in this selection.',{}, {timeout:6000});
  fireEvent.click(await screen.findByText('Recorded attempts · 1'));
  fireEvent.click(await screen.findByRole('button',{name:/Inspect shot/}));
  expect(await screen.findByText(/Missing stream interval/)).toBeTruthy();
  expect(screen.getAllByText(/Manual review ·/)).toHaveLength(2);
  const missing=screen.getByRole('button',{name:/shotClip · missing/}) as HTMLButtonElement;
  expect(missing.disabled).toBe(true);
  fireEvent.click(missing);
  expect(command.mock.calls.some(([action])=>action==='historyEvidenceOpen')).toBe(false);
});

it('withholds recommendations when every matching session is partial',async()=>{
  const command=vi.fn(async(action,q)=>{
    if(action==='historyRecommendationStatus')return saved;
    if(action==='historyPage')return {state:'ready',items:q.table==='ShotAttempts'?sample.slice(0,q.limit):[],total:0};
    if(action==='historyAggregate')return {state:'ready',buckets:q.group==='recommendationSessions'
      ?[...contexts.keys()].map(group=>({group,values:{n:41}})):[]};
    return null;
  });
  mount(command);tab('Analytics');
  fireEvent.click(screen.getByRole('button',{name:'Review timing evidence'}));
  expect(await screen.findByText(/At least nine comparable sessions/)).toBeTruthy();
  expect(screen.queryByRole('button',{name:'Apply timing recommendation'})).toBeNull();
  expect(command.mock.calls.some(([action])=>action==='historySessionContext')).toBe(false);
});

it('keeps automatic reversal separate from automatic application and sends the supporting sessions once', async()=>{
  vi.spyOn(Date,'now').mockReturnValue(now);
  const rows=sample.filter(s=>s.sequence<=240?s.actionCorrectionMs===2:s.actionCorrectionMs===1);
  const status={...saved,previousMs:2,undoId:'change',allowRollback:true,lastAppliedUtc:new Date(Date.UTC(2026,10,7)).toISOString()};
  const command=vi.fn(async(action,q)=>{
    if(action==='historyRecommendationStatus')return status;
    if(action==='historyPage')return {state:'ready',items:q.table==='ShotAttempts'?rows.slice(0,q.limit):[],total:rows.length};
    if(action==='historyAggregate')return {state:'ready',buckets:q.group==='recommendationSessions'
      ?[...contexts.keys()].map(group=>({group,values:{n:20}})):[]};
    if(action==='historySessionContext')return {state:'ready',...identity,modeKey:'theater',ended:true};
    if(action==='historyRecommendationUndo')return {state:'badRequest',reason:'revisionToken'};
    return null;
  });
  mount(command);tab('Analytics');
  fireEvent.click(screen.getByRole('button',{name:'Review timing evidence'}));
  expect(await screen.findByText(/setting could not be changed/,{}, {timeout:6500})).toBeTruthy();
  expect(command).toHaveBeenCalledWith('historyRecommendationUndo',expect.objectContaining({
    ...scope,automatic:true,undoId:'change',sampleCount:rows.length,sessionIds:expect.arrayContaining([...contexts.keys()])
  }));
  expect(command.mock.calls.filter(([action])=>action==='historyRecommendationUndo')).toHaveLength(1);
  expect(command.mock.calls.some(([action])=>action==='historyRecommendationApply')).toBe(false);
});
