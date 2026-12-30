// @vitest-environment jsdom
import { expect, it } from 'vitest';
import { pace } from '../../dist/ui/ProgressHistory.js';

it('requires matched, well-observed games before projecting challenge completion and VC',()=>{
  const games=[1,2,3].map(id=>({gameId:String(id),observedSeconds:120,spanSeconds:125,startedAtZero:true,midRangeProgress:0,threePointProgress:2}));
  const rewards=games.map(g=>({gameId:g.gameId,vc:100,source:'repeatedEarnedVc'}));
  expect(pace(games,rewards)).toMatchObject({three:60,vc:3000,mid:0});
  expect(pace(games.slice(1),rewards)).toMatchObject({three:null,vc:null});
  expect(pace(games.map(g=>({...g,spanSeconds:180})),rewards)).toMatchObject({three:null,vc:null});
  expect(pace(games.map(g=>({...g,startedAtZero:false})),rewards)).toMatchObject({three:null,vc:null});
  expect(pace(games,[...rewards,rewards[0]])).toMatchObject({three:60,vc:null});
  expect(pace(games,rewards.map(g=>({...g,source:'balance'}))).vc).toBeNull();
});
