import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { GameAddonPage } from './TestHost';
import {clean, csv, recommend, rate, unify} from '../../dist/ui/Performance.js';
import {forecast, loadClips} from '../../dist/ui/Review.js';
import {differences, policyValid, snapshot, validTransfer} from '../../dist/ui/Profiles.js';

afterEach(()=>{cleanup();localStorage.clear();});
const shot={runId:'r',profileId:'p',gameMode:'theater',configurationKey:'cfg',feedbackEligible:true,timing:'early',tempo:'fast',shotType:'rhythm',coverage:'Open'};
const sample=Array.from({length:10},(_,i)=>({...shot,receiptId:i,timestampUtc:new Date(Date.now()+i+10000).toISOString()}));
it('keeps venue, team size and stream measurements together for latency analysis',()=>{
  const [header,line]=csv([{...shot,gameMode:'proving-grounds-2v2',streamTelemetry:{direct:{rttMs:3,rttSource:'LAN',jitterMs:1,decodeMs:4}}}]).split('\r\n');
  const row=Object.fromEntries(header.split(',').map((key,i)=>[key,line.split(',')[i].slice(1,-1)]));
  expect(row).toMatchObject({venue:'proving-grounds',teamSize:'2',pingMs:'3',pingSource:'LAN',streamJitterMs:'1',streamDecodeMs:'4'});
});
it('excludes duplicates, manual reviews, contests, interruptions and stale stream samples',()=>{
  expect(unify([...sample,sample[0],{...shot,manualReview:true}])).toHaveLength(10);
  for(const reason of [{coverage:'Tight'},{contested:true},{feedbackEligible:false},{usedCaptureGapTiming:true},{cancellationReason:'stale'},{streamTelemetry:{canAdapt:false}},{strokeClamped:true},{tempo:'invalid'}])
    expect(clean({...shot,...reason})).toBe(false);
  expect(clean({...shot,tempo:'none'})).toBe(true);
  expect(recommend([{...shot,tempo:'none'}],'tempo').count).toBe(0);
  expect(rate([{...shot,timing:'excellent',tempo:'excellent'},shot,{timing:'none'}])).toBe('50%');
  expect(csv([{profileName:'=SUM(1,2)'}])).toContain("'=SUM(1,2)");
});
it('recommends a bounded step from consistent grades and rejects mixed grades',()=>{
  expect(recommend(sample,'timing')).toMatchObject({confidence:100,change:4});
  expect(recommend(sample,'tempo').change).toBe(2);
  expect(recommend(sample.map((s,i)=>i%2?s:{...s,timing:'late'}),'timing').confidence).toBe(0);
  expect(policyValid({stepMs:8,sessionMs:2})).toBe(false);
  expect(differences({profile:{name:'One'}},{profile:{name:'Two'}})).toHaveLength(1);
});
it('compares forecasts from the same frame measurements and excludes stale frames',async()=>{
  const signal={confidence:.74,uncertaintyMs:5,timeToTargetMs:30,acquired:true};
  const files=[{name:'shot-00001.json',size:150,text:async()=>JSON.stringify({shot:{pressTicks:500},stopwatchFrequency:1000,
    frames:[{captureTicks:503,sourceFresh:false,signal},{captureTicks:510,signal}]})}];
  const [clip]=await loadClips(files);
  expect(forecast(clip,.7,2,12)).toBe(42);
  expect(forecast(clip,.8,2,12)).toBeNull();
  expect(forecast(clip,.7,2,4)).toBeNull();
});
const profile={id:'p',name:'Guard',usesShotMeter:true};
const tab=(name:string)=>fireEvent.click(screen.getByRole('tab',{name}));
function setup(){
  const command=vi.fn().mockResolvedValue(null);
  const page=(history:any[]) => <GameAddonPage command={command} onBack={vi.fn()}
    status={{ocrHistory:history,output:{armed:true},session:{running:true,canArm:true},controllerConnection:{connected:true}}}
    state={{plugins:[{id:'nba2k27-auto-green',name:'NBA 2K27'}],selectedPluginId:'nba2k27-auto-green',profiles:[profile],selectedProfile:profile,
      selectedSourceId:'device',sources:[],models:[],assistance:{key:'cfg',gameSettings:{gameMode:'theater'}},settings:{pluginAssistance:{enabled:true,autoOcrTiming:false}}}}
    addon={{gameId:'nba2k27-auto-green',pluginId:'nba2k27-auto-green',title:'NBA 2K27'}}/>;
  const view=render(page([]));
  return {command,update:(shots:any[])=>view.rerender(page(shots))};
}
it('previews clean calibration for the active mode and applies only after confirmation',async()=>{
  const {command,update}=setup();tab('Calibration');
  fireEvent.click(screen.getByRole('button',{name:'Begin calibration'}));
  update([...sample,{...sample[0],receiptId:44,gameMode:'street-kings'}]);
  expect(screen.getByText(/10 of 10 clean/)).toBeTruthy();
  expect(command).not.toHaveBeenCalled();
  fireEvent.click(screen.getByRole('button',{name:'Apply calibration'}));
  await waitFor(()=>expect(command).toHaveBeenCalledWith('signalConfigure',expect.objectContaining({
    restart:true,configuration:expect.objectContaining({baselines:{theater:{timingMs:4,tempoMs:2}}})})));
});
it('inspects feedback and opens the new tools without changing live assistance',()=>{
  const {command,update}=setup();update(sample);
  tab('Dashboard');expect(screen.getByText('Preflight')).toBeTruthy();
  tab('Analytics');expect(screen.getByText('Daily trend')).toBeTruthy();
  tab('Shot review');expect(screen.getByText('Controller anchor')).toBeTruthy();
  tab('Diagnostics');expect(screen.getByText('Replay and compare recordings')).toBeTruthy();
  tab('Shot profile');expect(screen.getByText('Manage profiles and versions')).toBeTruthy();
  expect(command).not.toHaveBeenCalled();
});

it('round-trips portable profile settings without shared identity, capture regions or training records',()=>{
  const v=snapshot({selectedProfile:{...profile,gamertag:'private'},settings:{
    pluginAssistance:{enabled:true,gamertag:'private',results:[{id:42}],baselines:{theater:{timingMs:5,tempoMs:1}}},
    streamTelemetry:{enabled:true},minimumConfidence:.75,maximumUncertaintyMs:12,correctionMs:4}});
  expect(validTransfer(JSON.parse(JSON.stringify(v)))).toBe(true);
  expect(v.controls.configuration.baselines.theater.timingMs).toBe(5);
  expect(JSON.stringify(v)).not.toContain('private');
  expect(v.controls.streamTelemetry).toBeUndefined();
  expect(v.controls.configuration.results).toBeUndefined();
  v.controls.minimumConfidence=12;
  expect(validTransfer(v)).toBe(false);
});
