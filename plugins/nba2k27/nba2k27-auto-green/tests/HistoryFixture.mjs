// Run after node build-ui.mjs. Only the synthetic fixture is read. No profile or gameplay paths.
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {join} from 'node:path';
import {clean, emptyFilters, graded, green, identity, readAll, where} from '../dist/ui/History.js';
import {csv, rate, unify} from '../dist/ui/Performance.js';

const dir=process.argv[2];
if(!dir)throw new Error('Pass the scripts/database-fixture/data directory.');
const read=name=>readFileSync(join(dir,name),'utf8');
const {shotHistory:expected,queries}=JSON.parse(read('expected-results.json'));
const source=read('shot-feedback-history.jsonl').trimEnd().split(/\r?\n/).map((line,i)=>({...JSON.parse(line),sequence:i+1}));
assert.equal(source.length,expected.totalLines);
const attempts=unify(source);
assert.equal(source.length-attempts.length,expected.reviews);
const totals=expected.overallSegments;
const counts={total:attempts.length,graded:attempts.filter(graded).length,clean:attempts.filter(clean).length,
  green:attempts.filter(green).length,early:attempts.filter(s=>graded(s)&&/early$/i.test(s.timing)).length,
  late:attempts.filter(s=>graded(s)&&/late$/i.test(s.timing)).length};
for(const [name,val] of Object.entries(counts))assert.equal(val,totals[name],name);
assert.equal(rate(attempts),Math.round(totals.greenShare*100)+'%');
const ref=queries.q1_last50_P1_rec;
const old=s=>!s.manualReview&&s.profileId===ref.profileId&&s.gameMode===ref.gameMode&&graded(s);
assert.equal(source.slice(-5000).some(old),false);
const matching=attempts.filter(old);
assert.equal(matching.length,ref.totalMatchingGraded);
const scope=where({...emptyFilters,profile:ref.profileId,mode:ref.gameMode});
assert.deepEqual(scope.all,[{field:'profileId',op:'eq',value:ref.profileId},{field:'gameMode',op:'eq',value:ref.gameMode}]);
const filtered=await readAll(async(name,request)=>{
  assert.equal(name,'historyPage');
  assert.equal(request.where,scope);
  const items=attempts.filter(s=>request.where.all.every(rule=>s[rule.field]===rule.value))
    .map(s=>({...s,id:identity(s)}));
  return {state:'ready',items,next:null};
},{table:'ShotAttempts',where:scope});
const exported=csv(filtered).split('\r\n').slice(1);
assert.equal(exported.length,source.filter(s=>!s.manualReview&&s.profileId===ref.profileId&&s.gameMode===ref.gameMode).length);
assert.equal(filtered.filter(graded).length,ref.totalMatchingGraded);
for(const line of exported)assert.ok(line.includes('"'+ref.profileId+'"')&&line.includes('"'+ref.gameMode+'"'));
const first=matching.slice(0,ref.limit);
assert.deepEqual(first.slice(0,5).map(identity),ref.top5Ids);
assert.equal(identity(first.at(-1)),ref.lastId);
const tie=queries.q2_tiedUtcAndAsOf;
assert.deepEqual(attempts.filter(s=>tie.tiedIdsOrderedDesc.includes(identity(s))).map(identity),tie.tiedIdsOrderedDesc);
const dst=queries.q4_dstAggregations;
process.env.TZ=dst.timeZone;
for(const b of dst.dailyBuckets){
  const [from,through]=where({...emptyFilters,from:b.localDay,through:b.localDay}).all;
  assert.equal(from.value,b.startUtc);assert.equal(through.value,b.endUtc);
  const day=attempts.filter(s=>s.timestampUtc>=from.value&&s.timestampUtc<through.value);
  assert.equal(day.filter(graded).length,b.graded);
  assert.equal(day.filter(green).length,b.green);
}
let pages=0;
const rows=await readAll(async(name,{limit,after})=>{
  assert.equal(name,'historyPage');assert.equal(limit,500);
  const offset=Number(after||0);
  pages++;
  return {state:'ready',items:attempts.slice(offset,offset+limit).map(s=>({...s,id:identity(s)})),
    next:offset+limit<attempts.length?String(offset+limit):null};
},{table:'ShotAttempts'});
const data=csv(rows);
assert.equal(data.includes(expected.discardProbe.sentinel),false);
const [header,...lines]=data.split('\r\n');
assert.equal(lines.length,expected.attempts);
assert.equal(header.includes('rawText'),false);
for(const [index,line] of lines.entries())assert.ok(line.includes('"'+identity(attempts[index])+'"'));
console.log('History UI fixture PASS',JSON.stringify({...counts,oldProfileGraded:matching.length,last50:first.length,
  exported:lines.length,filtered:exported.length,pages,dstDays:dst.dailyBuckets.length}));
