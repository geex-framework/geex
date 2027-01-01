import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { countCases, digest } from '../practice-receipts.mjs';
import { inputDigest } from '../practice-stage.mjs';

const schema = fileURLToPath(new URL('../schemas/practices-evidence.schema.json', import.meta.url));
const stamp = n => '2026-01-01T00:' + String(n).padStart(2,'0') + ':00Z';
const baselineId = 'synthetic-only', schemaRef = 'schema.json', scopeId = 'fixture-only';
const json = value => JSON.stringify(value)+'\n';
const lines = values => values.map(json).join('');
const save = (dir, name, bytes) => writeFileSync(join(dir, name), bytes, { flag:'wx' });

export function stageSample(parent, missing) {
  const root = join(parent, 'synthetic-stage');
  mkdirSync(root);
  const plan = {
    runId: 'synthetic-stage', candidateId: baselineId, scopeId, scope: 'scope.jsonl', schemaRef,
    artifactIndexRef: 'artifacts.jsonl', baselineRef: 'baseline.json', independentReview: 'review.json',
    runIds: ['first', 'repeat', 'desktop'], plannedInstanceIds: ['a','b','ui'],
    requiredSpecials: ['concurrent','deployment','load'], adjustedSpecials: ['load']
  };
  function store(dir, runId, artifacts, path, content, extra = {}) {
    if (path === missing && path === 'review.json') return;
    if (path !== missing) save(dir, path, content);
    artifacts.push({ recordType:'artifact', schemaRef, artifactId:path, runId, level:'run', category:path, path,
      createdAt: stamp(20), sizeBytes: Buffer.byteLength(content), sha256:digest(content),
      mediaType:'text/plain', redaction:'synthetic', ...extra });
  }
  const common = [], runs = [];
  const put = (path, content) => store(root, plan.runId, common, path, content);
  put(schemaRef, readFileSync(schema));
  put(plan.baselineRef, json({ baselineId }));
  put('implementation.jsonl', lines([...plan.plannedInstanceIds, 'excluded'].map(instanceId => ({ instanceId, ref:'fixture' }))));
  for (const p of ['spec','approval','version','fix','visual','live','concurrent','deployment']) put(p, 'Synthetic '+p);
  const scope = [...plan.plannedInstanceIds, 'excluded'].map(instanceId => ({
    recordType:'scope', schemaRef, scopeId, caseId:instanceId, instanceId, flowId:'synthetic',
    ruleIds:['synthetic'], testType:instanceId==='ui'?'browser':'regression', role:'operator', scenario:instanceId,
    parameters:{}, browser:instanceId==='ui'?'firefox':null, viewport:instanceId==='ui'?{width:1280,height:720}:null,
    preconditions:[], operations:'synthetic', expectedRef:'spec', implementationRef:'implementation.jsonl#'+instanceId,
    applicability:instanceId==='excluded'?'NOT_APPLICABLE':'APPLICABLE', requiredStages:['ACCEPTANCE'],
    applicabilityReason:'fixture scope', confirmationRef:'approval', evidenceRequirements:['readback'], expected:'read back'
  }));
  save(root, plan.scope, lines(scope));
  plan.scopeDigest = digest(lines(scope));
  save(root, 'stage.json', json(plan));
  for (const [i, runId] of plan.runIds.entries()) {
    const browser = runId === 'desktop', dir = join(root, runId), sourceDir = 'synthetic-source-'+runId;
    const source = join(parent, sourceDir);
    mkdirSync(dir); mkdirSync(source);
    const cases = [], commands = [], artifacts = [];
    const local = (p, bytes, extra) => store(dir, runId, artifacts, p, bytes, extra);
    const raw = (p, bytes) => store(source, runId, artifacts, p, bytes, { sourceDir });
    const batch = { runId, sourceDir, frozenAt:stamp(0), candidateId:baselineId, scopeDigest:plan.scopeDigest,
      plannedInstanceIds: browser ? ['ui'] : ['a','b'], suites:[] };
    local('report','Synthetic report only');
    const start = 1+i*5;
    for (const [attemptIndex, invocationId] of (browser?['ui1','ui2']:['execute']).entries()) {
      const time = start+attemptIndex*2, startedAt=stamp(time), endedAt=stamp(time+1);
      const exitCode = i===0 || browser && !attemptIndex ? 1 : 0;
      const suite = { name:browser?'browser':'backup', invocationId, format:browser?'tap':'trx', tests:[] };
      batch.suites.push(suite);
      let xml = '';
      const log = browser ? 'TAP version 13\n# Subtest: read back\n'+(exitCode?'not ':'')+'ok 1 - read back\n'+
        "  ---\n  duration_ms: 1\n  type: 'test'\n  ...\n1..1\n# tests 1\n# pass "+(1-exitCode)+
        '\n# fail '+exitCode+'\n# cancelled 0\n# skipped 0\n# todo 0\n' : 'Synthetic run '+runId;
      const cmd = { invocationId,name:invocationId, executable:'synthetic', arguments:[], workingDirectory:'.',
        outputDirectory:'.',logRef:invocationId+'.log',commandRef:invocationId+'.json',
        startedAt,endedAt,exitCode,sha256:digest(log) };
      commands.push(cmd);
      raw(cmd.logRef,log); raw(cmd.commandRef,json(cmd));
      for (const instanceId of batch.plannedInstanceIds) {
        const executionId = browser?invocationId:runId+'-'+instanceId;
        const failed = !!exitCode && instanceId!=='a', status = failed?'FAIL':'PASS';
        const rawRunnerStatus = browser ? failed?'not ok':'ok' : failed?'Failed':'Passed';
        const nativeKey = digest(JSON.stringify(browser ? ['read back'] : [instanceId,'Test '+instanceId]));
        suite.tests.push({ instanceId, key:nativeKey });
        xml += '<UnitTestResult testName="Test '+instanceId+'" testId="'+instanceId+'" executionId="'+executionId+
          '" outcome="'+rawRunnerStatus+'" startTime="'+startedAt+'" endTime="'+endedAt+'"/>';
        const link = { instanceId,executionId,level:'attempt',attemptId:attemptIndex+1 };
        const proof = 'readback-'+executionId;
        local(proof,'Synthetic observation '+status, { ...link,category:'readback' });
        const artifactIds = [proof];
        if(browser) {
          const png = proof+'.png';
          local(png,Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+Xg3UAAAAASUVORK5CYII=','base64'),
            { ...link,mediaType:'image/png' });
          artifactIds.push(png);
        }
        const state = { status,evidenceStatus:'COMPLETE',assertionSummary:'Synthetic '+status,artifactIds,
          defectRefs:failed?['fix']:[], blockerRefs:[] };
        const attempt = { ...state,executionId,attemptId:attemptIndex+1,baselineId,invocationId,invocationIds:[invocationId],
          rawRunnerStatus,startedAt,endedAt,stoppedAt:'readback',
          retryOf: executionId==='repeat-b'?'first-b':executionId==='ui2'?'ui1':null };
        let c = cases.find(x=>x.instanceId===instanceId);
        if(!c) {
          c={recordType:'case',schemaRef,runId,instanceId,scopeRef:plan.scope+'#'+instanceId,attempts:[]};
          cases.push(c);
        }
        c.attempts.push(attempt);
        Object.assign(c,state,{finalExecutionId:executionId});
      }
      if (!browser) {
        suite.reportRef = 'run.trx';
        raw(suite.reportRef,'<TestRun><Results>'+xml+'</Results><ResultSummary outcome="'+(exitCode?'Failed':'Completed')+
          '"><Counters total="2" passed="'+(2-exitCode)+'"/></ResultSummary></TestRun>');
      }
    }
    const manifest = {recordType:'manifest',schemaVersion:'1.0',schemaRef,runId,stage:'ACCEPTANCE',baselineId,
      startedAt:stamp(start),endedAt:stamp(start+4),executor:{identity:'runner',role:'run'},acceptor:{identity:'qa',role:'accept'},
      planRef:'plan.json',independentReview:plan.independentReview,scopeId,scopeRef:plan.scope,scopeDigest:plan.scopeDigest,
      scopeSummary:'Synthetic only',plannedInstanceIds:batch.plannedInstanceIds,repository:{},baselineRef:plan.baselineRef,
      testCodeRef:'version',productIdentity:[],environment:{},dependenciesRef:'version',configurationRef:'version',
      datasetRef:'version',commands,counts:countCases(cases),evidenceStatus:'COMPLETE',reportRef:'report',
      gateResultRef:'gate-result.json',artifactIndexRef:'artifacts.jsonl',fullProjectAcceptance:false};
    save(dir,manifest.planRef,json(batch));
    save(dir,'manifest.json',json(manifest));
    save(dir,'cases.jsonl',lines(cases));
    save(dir,manifest.artifactIndexRef,lines(artifacts));
    runs.push({manifest,plan:batch,cases,artifacts});
  }
  const review = {
    baselineId,versionMatch:true,versionRef:'version',identity:'qa',independent:true,unresolved:[],
    inputDigest:inputDigest({plan,runs,artifacts:common}),
    effectiveResults:[{instanceId:'a',runId:'first',executionId:'first-a'},
      {instanceId:'b',runId:'repeat',executionId:'repeat-b'},
      {instanceId:'ui',runId:'desktop',executionId:'ui2',visualRef:'visual',liveRef:'live'}],
    closures:[{failed:'first-b',retested:'repeat-b',reasonRef:'fix'},{failed:'ui1',retested:'ui2',reasonRef:'fix'}],
    commandClosures:[
      {failed:{runId:'first',invocationId:'execute'},retested:{runId:'repeat',invocationId:'execute'},reasonRef:'fix'},
      {failed:{runId:'desktop',invocationId:'ui1'},retested:{runId:'desktop',invocationId:'ui2'},reasonRef:'fix'}
    ], concurrent:true,deployment:true,specials:[
      {name:'concurrent',status:'PASS',evidenceRef:'concurrent'},
      {name:'deployment',status:'PASS',evidenceRef:'deployment'},
      {name:'load',status:'WAIVED',reason:'Synthetic adjustment',confirmationRef:'approval'}
    ]
  };
  put(plan.independentReview,json(review));
  save(root,plan.artifactIndexRef,lines(common));
  return root;
}
