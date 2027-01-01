// Host 插件离线自测：不依赖 DSH 运行时，验证桥接、许可/提问拦截、委派和消息发送。
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { Readable } from 'node:stream';

const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'dsh-float-test-'));
process.env.LOCALAPPDATA = tmp;
process.env.DSH_FLOAT_WIDGET_EXE = path.join(tmp, 'no-such-widget.exe');
const pluginUrl = new URL('../index.js', import.meta.url).href;
const mod = await import(pluginUrl);

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const disposers = [];
let tool = null;
const handlers = { 'approval/request': [], 'user-questions/request': [], 'session/event': [] };
const routes = new Map();
const prompts = [];
const logs = [];

const agent = {
  id: 's1',
  status: 'idle',
  session: { id: 's1', header: { title: '测试会话' } },
};
const agentsMap = new Map([['s1', agent]]);
const workspaces = [{ id: 'w1', title: '默认工作区', path: 'C:/workspace', sessionIds: ['s1', 's2', 's3', 's4', 's6'] }];
const archivedSessionIds = ['s4'];
const pinnedSessionIds = ['s1'];
const summaryItems = [
  { sessionId: 's1', updatedAt: 100, running: false, blank: true, agentAvailable: true, projections: { kind: 'cached', values: { title: '测试会话', modelSelection: { lastUsed: { provider: 'p1', model: 'm2' }, next: { provider: 'p1', model: 'm2' } } } } },
  { sessionId: 's2', updatedAt: 300, running: false, blank: false, agentAvailable: false, projections: { kind: 'cached', values: { title: '旧会话' } } },
  { sessionId: 's3', updatedAt: 200, running: true, blank: false, agentAvailable: true, projections: { kind: 'cached', values: { title: '正在跑的会话', modelSelection: { lastUsed: { provider: 'p1', model: 'm-default' }, next: { provider: 'p2', model: 'x1' } } } } },
  { sessionId: 's4', updatedAt: 400, running: false, blank: false, agentAvailable: false, projections: { kind: 'cached', values: { title: '已归档会话' } } },
  { sessionId: 's5', updatedAt: 500, running: false, blank: false, agentAvailable: false, projections: { kind: 'cached', values: { title: '别的工作区会话' } } },
  { sessionId: 's6', updatedAt: 600, running: false, blank: true, agentAvailable: false, projections: { kind: 'cached', values: { title: '空白草稿' } } },
];
let sessionListCalls = 0;
let catalogCalls = 0;
let metadataCalls = 0;
const modelMetadataFixture = {
  models: [
    { id: 'm2', name: 'Model Two', score: { value: 61, source: 'Artificial Analysis', date: '2026-12' }, price: { input: 2.8, output: 14 } },
    { id: 'x1', name: 'Model X', price: { input: 0.098, output: 0.49 } },
  ],
};
const selectedModels = [];
let sessionStateRunning = null;
let sessionStateCalls = 0;
const modelCatalog = {
  default: { provider: 'p1', model: 'm-default' },
  routableProviders: ['p1', 'p2'],
  groups: [
    { id: 'p1', name: 'Provider One', models: [{ id: 'm-default', name: 'Model Default' }, { id: 'm2', name: 'Model Two' }] },
    { id: 'p2', name: 'Provider Two', models: [{ id: 'x1', name: 'Model X' }] },
  ],
  failures: [],
};

const ctx = {
  tools: {
    register(t) {
      tool = t;
      return () => { if (tool === t) tool = null; };
    },
  },
  on(name, fn) {
    if (!handlers[name]) handlers[name] = [];
    handlers[name].push(fn);
    return () => { handlers[name] = handlers[name].filter((f) => f !== fn); };
  },
  effect(fn) { disposers.push(fn()); },
  inject(deps, cb) {
    assert.deepEqual(deps, ['webServer']);
    cb({
      effect(fn) { disposers.push(fn()); },
      webServer: {
        register(route) { routes.set(route.path, route); return () => { routes.delete(route.path); }; },
      },
    });
  },
  agents: { get: (id) => agentsMap.get(id), list: () => [...agentsMap.values()] },
  sessionController: {
    async prompt(request, signal) { prompts.push({ request, signal }); return { accepted: true }; },
    async list(request, signal) { sessionListCalls += 1; return { items: summaryItems }; },
    async selectModel(request) {
      selectedModels.push(request);
      return { selected: { provider: request.provider, model: request.model } };
    },
    async state(request) {
      sessionStateCalls += 1;
      const current = agentsMap.get(request.sessionId);
      return {
        active: Boolean(current),
        running: current ? sessionStateRunning ?? current.status === 'running' : false,
        queue: [],
        pendingInput: [],
      };
    },
    async events(request) {
      if (request.address.sessionId === 's2') {
        return {
          hasMore: false,
          records: [
            { type: 'event', event: { type: 'user/message', data: { content: [{ type: 'text', text: '旧问题' }] } } },
            { type: 'event', event: { type: 'assistant/message', data: { message: { content: [{ type: 'reasoning', text: '历史思考草稿' }, { type: 'text', text: '旧回答' }] } } } },
          ],
        };
      }
      return { hasMore: false, records: [] };
    },
  },
  modelController: { async catalog() { catalogCalls += 1; return modelCatalog; } },
  async fetch(url) {
    metadataCalls += 1;
    if (String(url).startsWith('https://custom.test/')) {
      const ok = String(url).endsWith('/price.json');
      return { ok, status: ok ? 200 : 500, async json() { return { data: [{ id: 'm2', price: { input: 1, output: 2 } }] }; } };
    }
    assert.ok(String(url).includes('/api/v1/models'), 'only the model metadata endpoint is fetched');
    return { ok: true, status: 200, async json() { return modelMetadataFixture; } };
  },
  workspaceRegistry: { list: () => workspaces, archivedSessionIds, pinnedSessionIds },
  logger: { warn: (...a) => logs.push(a.join(' ')) },
};

mod.apply(ctx);
assert.equal(mod.name, 'float-widget');
assert.ok(tool && tool.name === 'float_widget');

const bridgeFile = path.join(tmp, 'dsh-float-widget', 'bridge.json');
let bridge = null;
for (let i = 0; i < 60 && !bridge; i += 1) {
  await sleep(50);
  try { bridge = JSON.parse(fs.readFileSync(bridgeFile, 'utf8')); } catch {}
}
assert.ok(bridge?.port > 0 && bridge.token?.length > 0, 'bridge.json should be written');
const base = `http://127.0.0.1:${bridge.port}`;
const auth = { 'x-float-token': bridge.token };

async function getState() {
  const res = await fetch(base + '/state', { headers: auth });
  assert.equal(res.status, 200);
  return res.json();
}
async function post(p, body) {
  const res = await fetch(base + p, { method: 'POST', headers: { ...auth, 'content-type': 'application/json' }, body: JSON.stringify(body) });
  return { status: res.status, body: await res.json() };
}
async function waitPending() {
  for (let i = 0; i < 40; i += 1) {
    const s = await getState();
    if (s.pending) return s;
    await sleep(40);
  }
  throw new Error('pending not observed');
}
function trigger(name, request, next) {
  const fs = handlers[name];
  assert.ok(fs.length > 0, `handler for ${name}`);
  return fs[0](request, next);
}

// 1. 鉴权
assert.equal((await fetch(base + '/state')).status, 401, 'missing token -> 401');
assert.equal((await fetch(base + '/state', { headers: { 'x-float-token': 'wrong' } })).status, 401, 'wrong token -> 401');

// 2. 会话事件与状态
handlers['session/event'][0](agent.session, { type: 'user/message', data: { content: [{ type: 'text', text: '你好 DSH' }] } });
handlers['session/event'][0](agent.session, { type: 'assistant/message', data: { message: { content: [{ type: 'text', text: '你好，我是助手' }] } } });
handlers['session/event'][0](agent.session, {
  type: 'assistant/message',
  data: { message: { content: [
    { type: 'reasoning', text: '内部思考草稿，不应出现在小窗' },
    { type: 'text', text: '只显示这段可见回答' },
    { type: 'tool-call', name: 'bash', input: { command: 'secret' } },
  ] } },
});
let state = await getState();
assert.equal(state.activeSession.id, 's1');
assert.equal(state.activeSession.title, '测试会话');
assert.ok(sessionStateCalls > 0, 'running state reads the rc2 sessionController.state API');
assert.equal(state.sessionState.source, 'sessionController.state');
assert.equal(state.sessionState.running, 'idle');
assert.equal(state.running, 'idle');
assert.deepEqual(state.sessions.map((s) => s.id), ['s1', 's6', 's2', 's3'], 'only non-archived workspace sessions; pinned first then recent');
assert.equal(state.sessions.find((s) => s.id === 's6').title, '空白草稿');
assert.equal(state.sessions.find((s) => s.id === 's2').title, '旧会话');
assert.equal(state.sessions.find((s) => s.id === 's3').running, true);
assert.ok(sessionListCalls > 0, 'session list fetched through sessionController');
assert.deepEqual(state.models.map((m) => m.key), ['p1::m-default', 'p1::m2', 'p2::x1']);
assert.equal(state.models[0].label, 'Model Default');
assert.equal(state.models[0].metaText, '暂无评分 · 暂无价格', 'unknown models still show an explicit missing-data fallback');
assert.equal(state.models[1].metaText, '61分 · ¥2.8/¥14');
assert.equal(state.models[1].detailText, '评分 61 · 输入¥2.8/输出¥14 · 百万tokens');
assert.equal(state.models[2].ratingText, '暂无评分');
assert.equal(state.models[2].priceText, '¥0.098/¥0.49');
assert.equal(state.model.key, 'p1::m2');
assert.equal(state.model.metaText, '61分 · ¥2.8/¥14');
assert.equal(state.model.detailText, '评分 61 · 输入¥2.8/输出¥14 · 百万tokens');
assert.ok(catalogCalls > 0, 'model catalog fetched through modelController');
assert.ok(metadataCalls > 0, 'model pricing/rating metadata fetched from the models endpoint');
assert.equal(mod.modelMetaLabels({ score: { value: 57 }, price: { input: 2.655, output: 7.965 } }).metaText, '57分 · ¥2.655/¥7.965');
assert.equal(mod.modelMetaLabels({ price: { input: 9, output: 9 } }).detailText, '评分 暂无 · 输入¥9/输出¥9 · 百万tokens');
assert.equal(mod.modelMetaLabels(null).metaText, '暂无评分 · 暂无价格');
assert.deepEqual(state.messages.map((m) => [m.role, m.text]), [
  ['user', '你好 DSH'],
  ['assistant', '你好，我是助手'],
  ['assistant', '只显示这段可见回答'],
]);
assert.ok(!JSON.stringify(state.messages).includes('草稿'), 'reasoning text must never reach the widget');

// 2a. DSH 0.4 rc2 passive state is authoritative even if the agent's internal field lags.
sessionStateRunning = true;
state = await getState();
assert.equal(state.sessionState.source, 'sessionController.state');
assert.equal(state.sessionState.running, 'running');
assert.equal(state.running, 'running');
sessionStateRunning = null;

// 2a-fallback. Older hosts without sessionController.state keep the previous behavior.
{
  const stateApi = ctx.sessionController.state;
  ctx.sessionController.state = undefined;
  agent.status = 'running';
  state = await getState();
  assert.equal(state.sessionState.source, 'agent.status');
  assert.equal(state.running, 'running');
  ctx.sessionController.state = stateApi;
  agent.status = 'idle';
}

// 2b. 运行进度：turn/step/tool 事件聚合、完成态短暂停留与异常不误报完成
{
  const emit = (type, data, time) => handlers['session/event'][0](agent.session, { type, data, time });
  const t0 = Date.now() - 50;
  agent.status = 'running';
  emit('turn/start', { turn: 1 }, t0);
  state = await getState();
  assert.equal(state.progress.active, true);
  assert.equal(state.progress.phase, 'thinking');
  assert.equal(state.progress.value, 6);
  emit('step/start', { turn: 1, step: 1 }, t0 + 10);
  emit('tool/call', { turn: 1, step: 1, callId: 'pc1', name: 'bash', arguments: {} }, t0 + 20);
  state = await getState();
  assert.equal(state.progress.phase, 'tool');
  assert.equal(state.progress.tool, 'bash');
  assert.equal(state.progress.toolCount, 1);
  assert.equal(state.progress.toolsStarted, 1);
  assert.equal(state.progress.toolsDone, 0);
  assert.equal(state.progress.value, 16);
  emit('tool/result', { turn: 1, step: 1, message: { toolCallId: 'pc1', source: { kind: 'tool', callId: 'pc1' }, content: [] } }, t0 + 30);
  emit('step/start', { turn: 1, step: 2 }, t0 + 40);
  emit('tool/call', { turn: 1, step: 2, callId: 'pc2', name: 'read', arguments: {} }, t0 + 50);
  state = await getState();
  assert.equal(state.progress.phase, 'tool');
  assert.equal(state.progress.tool, 'read');
  assert.equal(state.progress.step, 2);
  assert.equal(state.progress.toolsStarted, 2);
  assert.equal(state.progress.toolsDone, 1);
  emit('tool/result', { turn: 1, step: 2, message: { toolCallId: 'pc2', content: [] } }, t0 + 60);
  state = await getState();
  assert.equal(state.progress.phase, 'thinking');
  assert.equal(state.progress.tool, null);
  assert.equal(state.progress.toolsDone, 2);
  emit('assistant/message', { turn: 1, step: 2, message: { content: [{ type: 'reasoning', text: '整理中' }] } }, t0 + 70);
  state = await getState();
  assert.equal(state.progress.phase, 'finishing');
  assert.equal(state.progress.value, 92);
  emit('turn/end', { turn: 1, reason: { kind: 'completed' } }, t0 + 80);
  state = await getState();
  assert.equal(state.progress.active, false);
  assert.equal(state.progress.phase, 'done');
  assert.equal(state.progress.value, 100);
  assert.equal(state.messages.length, 3, 'progress-only assistant events must not duplicate transcript');
  await sleep(1700);
  assert.equal((await getState()).progress, null, 'completed progress disappears after linger window');

  agent.status = 'running';
  emit('turn/start', { turn: 2 }, Date.now());
  emit('step/start', { turn: 2, step: 1 }, Date.now());
  emit('turn/end', { turn: 2, reason: { kind: 'error' } }, Date.now());
  assert.equal((await getState()).progress, null, 'failed turn must not be reported as completed');

  agent.status = 'running';
  state = await getState();
  assert.equal(state.progress.active, true, 'running agent without events gets a synthetic indeterminate progress');
  assert.equal(state.progress.value, 6);
  agent.status = 'idle';
  assert.equal((await getState()).progress, null, 'idle agent clears progress');
}

// 2c. 进展汇报：定时汇总、卡住判定、手动汇报、工具等待与完成归档
{
  const emit = (type, data, time) => handlers['session/event'][0](agent.session, { type, data, time });
  const now = Date.now();
  agent.status = 'running';
  emit('turn/start', { turn: 7 }, now - 600000);
  state = await getState();
  assert.equal(state.progressReport.active, true);
  assert.equal(state.progressReport.intervalSeconds, 60, 'default report interval is 1 minute');
  assert.ok(state.progressReport.modelLabel.length > 0, 'report identifies the current model');
  assert.equal(state.progressReport.health, 'stalled');
  assert.match(state.progressReport.title, /疑似卡住/);
  assert.ok(state.progressReport.note.includes('距上次事件'));
  assert.equal(state.progressReport.items[0].kind, 'periodic');
  assert.equal(state.progressReport.items[0].health, 'stalled');
  assert.ok(state.progressReport.items.some(item => item.kind === 'start'));

  emit('step/start', { turn: 7, step: 1 }, now - 595000);
  emit('tool/call', { turn: 7, step: 1, callId: 'rpt1', name: 'bash' }, now - 400000);
  state = await getState();
  assert.equal(state.progressReport.phase, 'tool');
  assert.equal(state.progressReport.tool, 'bash');
  assert.equal(state.progressReport.health, 'stalled');
  assert.ok(state.progressReport.note.includes('距上次事件'));
  assert.ok(state.progressReport.items.some(item => item.kind === 'tool' && item.title.includes('bash')));

  const manual = await post('/report-now', {});
  assert.equal(manual.status, 200);
  assert.equal(manual.body.ok, true);
  assert.equal(manual.body.progressReport.items[0].kind, 'manual');
  emit('tool/result', { turn: 7, step: 1, message: { toolCallId: 'rpt1', content: [] } }, now - 1000);
  state = await getState();
  assert.equal(state.progressReport.phase, 'thinking');
  assert.equal(state.progressReport.health, 'ok');
  assert.equal(state.progressReport.items[0].kind, 'tool');
  assert.ok(state.progressReport.items[0].title.includes('返回'));
  emit('turn/end', { turn: 7, reason: { kind: 'completed' } }, now);
  state = await getState();
  assert.equal(state.progressReport.active, false);
  assert.equal(state.progressReport.health, 'done');
  assert.equal(state.progressReport.items[0].kind, 'final');
  assert.match(state.progressReport.title, /任务完成/);
  agent.status = 'idle';
  state = await getState();
  assert.equal(state.progress.active, false);
  assert.equal(state.progressReport.active, false, 'finished report remains viewable after progress clears');
  assert.equal(state.progressReport.health, 'done');
  const manualIdle = await post('/report-now', {});
  assert.equal(manualIdle.status, 200);
  assert.equal(manualIdle.body.ok, false);
}

// 模拟小窗在线：持续轮询 /state 留下心跳（不启动真实 exe）。
let fakePoll = setInterval(() => { fetch(base + '/state', { headers: { ...auth, 'x-float-client': 'widget' } }).catch(() => {}); }, 450);
await sleep(600);

// 旧设置没有接管字段时，即使客户端在线也直接进入原生链。
async function changePrefs(patch) {
  const req = Readable.from([Buffer.from(JSON.stringify({ action: 'preferences', ...patch }))]);
  req.method = 'POST';
  let out;
  await routes.get('/api/float-widget/action').handler(req, { writeHead(status) { out = { status }; }, end(text) { out.body = JSON.parse(text); } });
  return out;
}
const nativeQuestions = [{ id: 'q', question: '确认？', options: [{ label: 'A' }, { label: 'B' }] }];
const nativeResult = { answers: [{ id: 'q', selected: ['A'] }] };
assert.equal(await trigger('approval/request', { agent }, () => 'rejected'), 'rejected');
assert.deepEqual(await trigger('user-questions/request', { agent, questions: nativeQuestions }, () => nativeResult), nativeResult);
assert.equal((await getState()).pendingCount, 0);
assert.equal((await changePrefs({ takeOverRequests: 'true' })).status, 400);
assert.deepEqual((await changePrefs({ takeOverRequests: true })).body.status.preferences,
  { takeOverRequests: true, showScore: true, showPrice: true });
const waiting = trigger('user-questions/request', { agent, questions: nativeQuestions }, () => nativeResult);
const waitingId = (await waitPending()).pending.id;
await changePrefs({ takeOverRequests: false });
assert.deepEqual(await waiting, nativeResult);
assert.equal((await post('/delegate', { id: waitingId })).status, 404);
await changePrefs({ takeOverRequests: true });

// 3. 许可拦截与作答
let nextCalled = 0;
const approvalPromise = trigger('approval/request', {
  agent, toolName: 'bash', callId: 'call-1', reason: '写入文件', displayReason: { zh: '需要写入文件权限' },
}, async () => { nextCalled += 1; return 'unavailable'; });
state = await waitPending();
assert.equal(state.pending.kind, 'approval');
assert.equal(state.pending.toolName, 'bash');
assert.equal(state.pending.displayReason.zh, '需要写入文件权限');
assert.equal((await post('/approval', { id: state.pending.id, outcome: 'allowed-once' })).status, 200);
assert.equal(await approvalPromise, 'allowed-once');
assert.equal(nextCalled, 0);
assert.equal((await getState()).pending, null);
assert.equal((await post('/approval', { id: 'nope', outcome: 'allowed-once' })).status, 404);

// 4. 提问拦截与作答
const questionPromise = trigger('user-questions/request', {
  agent,
  questions: [{ id: 'q1', header: '选择', question: '选哪个？', detail: '可多选', options: [{ label: 'A' }, { label: 'B' }], multiSelect: true }],
}, async () => ({ answers: [] }));
state = await waitPending();
assert.equal(state.pending.kind, 'question');
assert.equal(state.pending.questions[0].question, '选哪个？');
assert.equal((await post('/answer', { id: state.pending.id, answers: [{ id: 'wrong', selected: ['A'] }] })).status, 400);
assert.equal((await post('/answer', { id: state.pending.id, answers: [{ id: 'q1', selected: ['A', 'B'], custom: '补充' }] })).status, 200);
assert.deepEqual(await questionPromise, { answers: [{ id: 'q1', selected: ['A', 'B'], custom: '补充' }] });

// 5. 委派回 DSH 原生界面
nextCalled = 0;
const delegated = trigger('approval/request', { agent, toolName: 'write_file', reason: '需要许可' }, async () => { nextCalled += 1; return 'unavailable'; });
state = await waitPending();
const handoff = await post('/delegate', { id: state.pending.id });
assert.equal(handoff.status, 200);
assert.equal(handoff.body.sessionId, agent.session.id);
assert.equal(handoff.body.remaining, 0);
assert.equal((await post('/delegate', { id: state.pending.id })).status, 404);
assert.equal(await delegated, 'unavailable');
assert.equal(nextCalled, 1);

// 6. 小窗运行中失联时自动委派：先用假小窗轮询 /state 留下心跳，再停止轮询。
const lost = trigger('approval/request', { agent, toolName: 'lost_test' }, async () => { nextCalled += 1; return 'unavailable'; });
state = await waitPending();
assert.equal(state.pending.toolName, 'lost_test');
clearInterval(fakePoll);
await sleep(6500);
assert.equal(await lost, 'unavailable');
assert.equal(nextCalled, 2);
assert.equal((await getState()).pending, null);

// 后续用例重新模拟小窗在线
fakePoll = setInterval(() => { fetch(base + '/state', { headers: { ...auth, 'x-float-client': 'widget' } }).catch(() => {}); }, 450);
await sleep(600);

// 7. 中止信号
const ac = new AbortController();
const aborted = trigger('approval/request', { agent, toolName: 'abort_test', signal: ac.signal }, async () => 'unavailable');
state = await waitPending();
ac.abort();
assert.equal(await aborted, 'cancelled');
assert.equal((await getState()).pending, null);

// 8. 小窗发消息
state = await getState();
assert.equal(state.command.action, 'show');
assert.ok(state.command.seq >= 1);
const sendRes = await post('/send', { text: '  来自小窗的消息  ' });
assert.equal(sendRes.status, 200);
assert.equal(sendRes.body.ok, true);
assert.equal(prompts.length, 1);
assert.equal(prompts[0].request.sessionId, 's1');
assert.equal(prompts[0].request.mode, 'queue');
assert.deepEqual(prompts[0].request.content, [{ type: 'text', text: '来自小窗的消息' }]);
assert.equal((await post('/send', { text: '   ' })).status, 400);

// 8.5 会话选择：可以选中未激活的冷会话并直接发消息，Host 不再要求 Agent 已在线
const selectRes = await post('/select-session', { sessionId: 's2' });
assert.equal(selectRes.status, 200);
assert.equal(selectRes.body.ok, true);
assert.equal(selectRes.body.state.activeSession.id, 's2');
assert.equal(selectRes.body.state.activeSession.title, '旧会话');
  assert.deepEqual(selectRes.body.state.messages, [
    { role: 'user', text: '旧问题' },
    { role: 'assistant', text: '旧回答' },
  ], 'cold session loads persisted visible history on selection');
state = await getState();
assert.equal(state.activeSession.id, 's2');
const coldSend = await post('/send', { text: '发给冷会话' });
assert.equal(coldSend.status, 200);
assert.equal(prompts.at(-1).request.sessionId, 's2');
assert.equal(prompts.at(-1).request.mode, 'queue');
for (const bad of ['s4', 's5', 'missing', '']) {
  const badRes = await post('/select-session', { sessionId: bad });
  assert.equal(badRes.status, 400, `session ${bad} must be rejected`);
  assert.equal(badRes.body.ok, false);
}
assert.equal((await post('/select-session', { sessionId: 's1' })).status, 200);
state = await getState();
assert.equal(state.activeSession.id, 's1');
assert.equal(state.messages.length, 3, 'switching back restores the first session transcript');
assert.equal(state.model.key, 'p1::m2', 'active session reports its recorded model');
assert.equal((await post('/select-session', { sessionId: 's2' })).body.state.model.key, 'p1::m-default', 'session without a recorded selection falls back to catalog default');
const pendingNext = await post('/select-session', { sessionId: 's3' });
assert.equal(pendingNext.body.state.model.key, 'p2::x1', 'pending next selection wins over lastUsed');
const modelRes = await post('/select-model', { provider: 'p1', model: 'm2' });
assert.equal(modelRes.status, 200);
assert.equal(modelRes.body.ok, true);
assert.equal(modelRes.body.state.model.key, 'p1::m2');
assert.equal(modelRes.body.state.model.label, 'Model Two');
assert.deepEqual(selectedModels.at(-1), { sessionId: 's3', provider: 'p1', model: 'm2' }, 'selectModel delegates to sessionController with the active session');
assert.equal((await getState()).model.key, 'p1::m2', 'successful switch is reflected immediately in subsequent state');
for (const bad of [{ provider: 'nope', model: 'm2' }, { provider: 'p1', model: 'nope' }, { provider: '', model: '' }, {}]) {
  const badModel = await post('/select-model', bad);
  assert.equal(badModel.status, 400, `invalid model ${JSON.stringify(bad)} must be rejected`);
  assert.equal(badModel.body.ok, false);
}
assert.equal((await post('/select-session', { sessionId: 's1' })).status, 200);
state = await getState();
assert.equal(state.activeSession.id, 's1');

// 9. 工具动作与状态
let actionRes = await tool.execute({ action: 'status' });
assert.equal(actionRes.ok, true);
assert.match(actionRes.text, /悬浮窗：/);
// 没有 exe 的测试环境里 show 会失败但不抛异常
actionRes = await tool.execute({ action: 'hide' });
assert.equal(actionRes.ok, true);
actionRes = await tool.execute({ action: 'bogus' });
assert.equal(actionRes.ok, false);

// 10. 已认证侧栏路由（按 WebServer 真实契约调用：resource 仅 GET/HEAD，POST 必须走 handler）
const statusRoute = routes.get('/api/float-widget/status');
assert.equal(statusRoute.auth, 'required');
const routeRes = await statusRoute.resource(new Request('http://x/api/float-widget/status'));
assert.equal(routeRes.status, 200);
const modelsRoute = routes.get('/api/float-widget/models');
assert.equal(modelsRoute.auth, 'required');
const modelsRouteRes = await modelsRoute.resource(new Request('http://x/api/float-widget/models'));
assert.equal(modelsRouteRes.status, 200);
const modelsRouteBody = await modelsRouteRes.json();
assert.equal(modelsRouteBody.ok, true);
assert.equal(modelsRouteBody.source, 'live');
assert.equal(modelsRouteBody.models.find((m) => m.id === 'm2').metaText, '61分 · ¥2.8/¥14');
assert.equal(modelsRouteBody.models.find((m) => m.id === 'm2').score.source, 'Artificial Analysis');
const actionRoute = routes.get('/api/float-widget/action');
assert.equal(actionRoute.auth, 'required');
for (const [showScore, showPrice, expected] of [[false,true,'¥2.8/¥14'],[true,false,'61分'],[false,false,''],[true,true,'61分 · ¥2.8/¥14']]) {
  assert.equal((await changePrefs({ showScore, showPrice })).status, 200);
  const widget = await getState();
  const menu = await (await modelsRoute.resource(new Request('http://x/api/float-widget/models'))).json();
  const item = menu.models.find(m => m.id === 'm2');
  assert.equal(item.metaText, expected);
  assert.equal(widget.models.find(m => m.id === 'm2').metaText, expected);
  assert.equal(widget.settings.takeOverRequests, true);
  assert.equal(menu.missing, [showScore && '暂无评分', showPrice && '暂无价格'].filter(Boolean).join(' · '));
  if (!showScore) { assert.equal(item.score, null); assert.ok(!item.detailText.includes('评分')); }
  if (!showPrice) { assert.equal(item.price, null); assert.ok(!item.detailText.includes('输入')); }
}

// 自定义价格/评分来源
const sourcesRoute = routes.get('/api/float-widget/sources');
assert.equal(sourcesRoute.auth, 'required');
async function callSources(method, body) {
  const req = Readable.from(body ? [Buffer.from(JSON.stringify(body))] : []);
  req.method = method;
  let out;
  await sourcesRoute.handler(req, { writeHead(status) { out = { status }; }, end(text) { out.body = JSON.parse(text); } });
  return out;
}
const metaOf = async (id) => (await (await modelsRoute.resource(new Request('http://x/api/float-widget/models'))).json()).models.find((m) => m.id === id);
assert.equal((await callSources('POST', { priceUrl: 'file:///c:/x.json' })).status, 400);
let saved = await callSources('POST', { priceUrl: 'https://custom.test/price.json', scoreUrl: '' });
assert.deepEqual(saved.body.status.price, { ok: true, count: 1 });
assert.equal((await metaOf('m2')).metaText, '61分 · ¥1/¥2');
assert.equal((await metaOf('x1')).metaText, '暂无评分 · 暂无价格', 'custom price source never mixes in default prices');
saved = await callSources('POST', { priceUrl: '', scoreUrl: 'https://custom.test/broken.json' });
assert.equal(saved.body.status.score.ok, false);
assert.equal((await metaOf('m2')).metaText, '暂无评分 · ¥2.8/¥14');
await callSources('POST', {});
assert.equal((await metaOf('m2')).metaText, '61分 · ¥2.8/¥14');
assert.equal(typeof actionRoute.handler, 'function', 'sidebar action route must use handler');
assert.equal(actionRoute.resource, undefined, 'resource routes reject POST before reaching the plugin');

async function callAction(method, rawBody) {
  const req = Readable.from(rawBody === undefined ? [] : [Buffer.from(rawBody, 'utf8')]);
  req.method = method;
  req.headers = { 'content-type': 'application/json' };
  req.url = '/api/float-widget/action';
  let finish;
  const done = new Promise((resolve) => { finish = resolve; });
  const res = {
    headersSent: false, writableEnded: false, status: 0, headers: {}, body: '',
    writeHead(status, headers) { this.status = status; this.headers = headers || {}; this.headersSent = true; return this; },
    end(chunk) { if (chunk) this.body += chunk.toString(); this.writableEnded = true; finish(); },
  };
  await actionRoute.handler(req, res);
  await done;
  return { status: res.status, headers: res.headers, body: res.body ? JSON.parse(res.body) : null };
}
const badAction = await callAction('POST', JSON.stringify({ action: 'nope' }));
assert.equal(badAction.status, 400);
assert.match(badAction.body.error, /未知操作/);
const badJson = await callAction('POST', '{');
assert.equal(badJson.status, 400);
assert.match(badJson.body.error, /JSON/);
const getAction = await callAction('GET');
assert.equal(getAction.status, 405);
assert.equal(getAction.headers.allow, 'POST');
const statusAction = await callAction('POST', JSON.stringify({ action: 'status' }));
assert.equal(statusAction.status, 200);
assert.equal(statusAction.body.ok, true);
assert.match(statusAction.body.text, /悬浮窗：/);

// 10.5 小窗设置经 Host 持久化（沙箱内小窗自身无法写 LOCALAPPDATA）
const settingsRes = await post('/settings', { x: 123, y: 456, resident: false, locked: true, snapEnabled: false });
assert.equal(settingsRes.status, 200);
assert.deepEqual((await getState()).settings, { takeOverRequests: true, showScore: true, showPrice: true, x: 123, y: 456, resident: false, locked: true, snapEnabled: false });
const settingsFile = JSON.parse(fs.readFileSync(path.join(tmp, 'dsh-float-widget', 'widget.json'), 'utf8'));
assert.deepEqual(settingsFile, { takeOverRequests: true, showScore: true, showPrice: true, x: 123, y: 456, resident: false, locked: true, snapEnabled: false });
await post('/settings', { x: 'bad', resident: 'no', locked: 'no', snapEnabled: 'no' });
assert.deepEqual((await getState()).settings, { takeOverRequests: true, showScore: true, showPrice: true, x: 123, y: 456, resident: false, locked: true, snapEnabled: false });
assert.match((await tool.execute({ action: 'status' })).text, /常驻：关/);
await post('/settings', { resident: true });
assert.equal((await getState()).settings.locked, true);
assert.equal((await getState()).settings.snapEnabled, false);
await post('/settings', { locked: false });
assert.deepEqual((await getState()).settings, { takeOverRequests: true, showScore: true, showPrice: true, x: 123, y: 456, resident: true, locked: false, snapEnabled: false });
await post('/settings', { snapEnabled: true });
assert.deepEqual((await getState()).settings, { takeOverRequests: true, showScore: true, showPrice: true, x: 123, y: 456, resident: true, locked: false, snapEnabled: true });
await post('/settings', { opacity: 84 });
assert.equal((await getState()).settings.opacity, 84);
assert.equal(JSON.parse(fs.readFileSync(path.join(tmp, 'dsh-float-widget', 'widget.json'), 'utf8')).opacity, 84);
await post('/settings', { opacity: 'no', snapEnabled: 'no' });
assert.equal((await getState()).settings.opacity, 84, 'invalid opacity ignored');
await post('/settings', { opacity: 5 });
assert.equal((await getState()).settings.opacity, 45, 'opacity clamped to minimum 45');
await post('/settings', { opacity: 250 });
assert.equal((await getState()).settings.opacity, 100, 'opacity clamped to maximum 100');
await post('/settings', { opacity: 90 });
assert.equal((await getState()).settings.opacity, 90);
await post('/settings', { glass: false });
assert.equal((await getState()).settings.glass, false);
assert.equal((await getState()).settings.glassStrength, 0);
assert.equal(JSON.parse(fs.readFileSync(path.join(tmp, 'dsh-float-widget', 'widget.json'), 'utf8')).glass, false);
await post('/settings', { glass: 'no' });
assert.equal((await getState()).settings.glass, false, 'invalid glass ignored');
await post('/settings', { glass: true });
assert.equal((await getState()).settings.glass, true);
assert.equal((await getState()).settings.glassStrength, 60);
await post('/settings', { glassStrength: 35 });
assert.equal((await getState()).settings.glassStrength, 35);
assert.equal((await getState()).settings.glass, true);
assert.equal(JSON.parse(fs.readFileSync(path.join(tmp, 'dsh-float-widget', 'widget.json'), 'utf8')).glassStrength, 35);
await post('/settings', { glassStrength: 'no' });
assert.equal((await getState()).settings.glassStrength, 35, 'invalid glassStrength ignored');
await post('/settings', { glassStrength: 250 });
assert.equal((await getState()).settings.glassStrength, 100);
await post('/settings', { glassStrength: 12.6 });
assert.equal((await getState()).settings.glassStrength, 13);
await post('/settings', { glassStrength: 0 });
assert.equal((await getState()).settings.glassStrength, 0);
assert.equal((await getState()).settings.glass, false, 'zero strength turns glass off');
await post('/settings', { glassStrength: 70 });
assert.equal((await getState()).settings.glassStrength, 70);
assert.equal((await getState()).settings.glass, true);
const reportIntervalRes = await post('/settings', { reportInterval: 300 });
assert.equal(reportIntervalRes.body.settings.reportInterval, 300, 'report interval saved');
assert.equal(JSON.parse(fs.readFileSync(path.join(tmp, 'dsh-float-widget', 'widget.json'), 'utf8')).reportInterval, 300);
await post('/settings', { reportInterval: 9999 });
assert.equal((await getState()).settings.reportInterval, 3600, 'report interval clamped to 60 minutes');
await post('/settings', { reportInterval: 1 });
assert.equal((await getState()).settings.reportInterval, 60, 'report interval clamped to 1 minute');
await post('/settings', { reportInterval: 150 });
assert.equal((await getState()).settings.reportInterval, 180, 'report interval rounded to whole minutes');
await post('/settings', { reportInterval: 'no' });
assert.equal((await getState()).settings.reportInterval, 180, 'invalid report interval ignored');
assert.equal((await getState()).settings.glassStrength, 70, 'report interval does not disturb other settings');

// 10.6 自定义背景图片：上传即复制托管、原文件可删除；限制类型/内容/大小；可恢复默认
const samplePng = path.join(tmp, 'sample-background.png');
fs.writeFileSync(samplePng, Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Y9Zl1sAAAAASUVORK5CYII=', 'base64'));
const bgRes = await post('/background', { path: samplePng });
assert.equal(bgRes.status, 200);
assert.equal(bgRes.body.ok, true);
const managedBg = path.join(tmp, 'dsh-float-widget', 'background.png');
assert.equal(bgRes.body.backgroundImage, managedBg);
assert.ok(fs.existsSync(managedBg), 'background copied into widget data dir');
assert.equal((await getState()).settings.backgroundImage, managedBg);
assert.equal(JSON.parse(fs.readFileSync(path.join(tmp, 'dsh-float-widget', 'widget.json'), 'utf8')).backgroundImage, managedBg);
fs.rmSync(samplePng, { force: true });
assert.ok(fs.existsSync(managedBg), 'managed background survives original file removal');
await post('/settings', { backgroundImage: 'C:/Windows/win.ini' });
assert.equal((await getState()).settings.backgroundImage, managedBg, 'settings rejects unmanaged background paths');
const txtPath = path.join(tmp, 'not-image.txt');
fs.writeFileSync(txtPath, 'hello');
const bgBadExt = await post('/background', { path: txtPath });
assert.equal(bgBadExt.status, 400);
assert.match(bgBadExt.body.error, /PNG/);
const fakePng = path.join(tmp, 'fake.png');
fs.writeFileSync(fakePng, 'not a real png');
const bgBadMagic = await post('/background', { path: fakePng });
assert.equal(bgBadMagic.status, 400);
assert.match(bgBadMagic.body.error, /损坏|不受支持/);
const clearBgRes = await post('/background', { clear: true });
assert.equal(clearBgRes.status, 200);
assert.equal(clearBgRes.body.backgroundImage, '');
assert.equal(fs.existsSync(managedBg), false, 'managed background removed on clear');
assert.equal((await getState()).settings.backgroundImage, '');

// 11. 释放资源
clearInterval(fakePoll);
for (const d of disposers.reverse()) { try { d?.(); } catch {} }
await sleep(100);
assert.equal(fs.existsSync(bridgeFile), false, 'bridge.json removed on dispose');
fs.rmSync(tmp, { recursive: true, force: true });

// The missing-exe warning below is an expected test fixture; keep it out of packaging output.
const unexpected = logs.filter(line => !line.includes('widget exe missing') && !line.includes('refresh custom score source failed'));
if (unexpected.length) {
  console.error('host-mock-test: unexpected warning output:', unexpected);
  process.exit(1);
}
console.log('host-mock-test: all checks passed (' + logs.length + ' expected fixture warning suppressed)');
