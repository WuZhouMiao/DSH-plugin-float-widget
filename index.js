// DSH 桌面悬浮窗 Host 插件
//
// 设计要点：
// 1. 默认直接走 DSH 原生处理链，仅在用户明确开启接管后才唤起小窗。
// 2. 小窗未运行、启动失败或中途消失时，立即把请求交还给 DSH 原本的界面（next()），不会卡死任务。
// 3. Host 开一个仅绑定 127.0.0.1 的临时端口，用随机令牌保护；端口与令牌写入
//    %LOCALAPPDATA%\dsh-float-widget\bridge.json，小窗进程自己读取，不经过命令行。
// 4. 用户发消息走 sessionController.prompt，和 DSH 内输入完全同一条链路。
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import { spawn } from 'node:child_process';
import { randomBytes, randomUUID } from 'node:crypto';
import { fileURLToPath } from 'node:url';

export const name = 'float-widget';
export const inject = ['tools', 'approval', 'userQuestions', 'agents', 'sessionController', 'workspaceRegistry', 'modelController'];

const PLUGIN_DIR = path.dirname(fileURLToPath(import.meta.url));
const WIDGET_EXE = process.env.DSH_FLOAT_WIDGET_EXE || path.join(PLUGIN_DIR, 'bin', 'DshFloatWidget.exe');
const DATA_DIR = path.join(process.env.LOCALAPPDATA || os.homedir(), 'dsh-float-widget');
const BRIDGE_FILE = path.join(DATA_DIR, 'bridge.json');
const SETTINGS_FILE = path.join(DATA_DIR, 'widget.json');
const MAX_BODY = 64 * 1024;
const MAX_SEND_BODY = 12 * 1024 * 1024; // 带截图的发送请求
const BACKGROUND_MAX_BYTES = 10 * 1024 * 1024;
const BACKGROUND_EXTS = new Set(['.png', '.jpg', '.jpeg', '.bmp', '.gif']);
const MAX_TRANSCRIPT = 30;
const HEARTBEAT_TIMEOUT_MS = 2500;
const HEARTBEAT_LOST_MS = 5000;
const SESSION_REFRESH_MS = 2500;
const SESSION_LIST_TIMEOUT_MS = 3000;
const MODEL_CATALOG_TTL_MS = 30000;
const MODEL_CATALOG_TIMEOUT_MS = 3500;
const MODEL_METADATA_URL = 'https://api.lumdatech.com/api/v1/models';
const MODEL_METADATA_TTL_MS = 10 * 60 * 1000;
const MODEL_METADATA_TIMEOUT_MS = 3500;
const CUSTOM_SOURCE_TIMEOUT_MS = 10000;
const REPORT_INTERVAL_MIN_SECONDS = 60;
const REPORT_INTERVAL_MAX_SECONDS = 3600;
const REPORT_INTERVAL_DEFAULT_SECONDS = 60;
const MAX_REPORT_ITEMS = 20;
const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

function removeBackgroundFiles() {
  try {
    for (const name of fs.readdirSync(DATA_DIR)) {
      if (/^background\.(png|jpe?g|bmp|gif)$/i.test(name)) {
        try { fs.rmSync(path.join(DATA_DIR, name), { force: true }); } catch { /* ignore */ }
      }
    }
  } catch { /* data dir not created yet */ }
}

function imageSignatureMatches(file, ext) {
  let fd;
  try {
    fd = fs.openSync(file, 'r');
    const buf = Buffer.alloc(8);
    const n = fs.readSync(fd, buf, 0, 8, 0);
    if (ext === '.png') return n >= 8 && buf[0] === 0x89 && buf[1] === 0x50 && buf[2] === 0x4e && buf[3] === 0x47;
    if (ext === '.jpg' || ext === '.jpeg') return n >= 3 && buf[0] === 0xff && buf[1] === 0xd8 && buf[2] === 0xff;
    if (ext === '.bmp') return n >= 2 && buf[0] === 0x42 && buf[1] === 0x4d;
    if (ext === '.gif') return n >= 6 && buf.slice(0, 6).toString('ascii').startsWith('GIF8');
    return false;
  } catch {
    return false;
  } finally {
    if (fd !== undefined) { try { fs.closeSync(fd); } catch { /* ignore */ } }
  }
}

function normalizeSelection(raw) {
  if (!raw || typeof raw !== 'object') return null;
  const provider = typeof raw.provider === 'string' ? raw.provider.trim() : '';
  const model = typeof raw.model === 'string' ? raw.model.trim() : '';
  if (!provider || !model) return null;
  const selection = { provider, model };
  if (typeof raw.reasoningEffort === 'string' && raw.reasoningEffort.trim()) selection.reasoningEffort = raw.reasoningEffort.trim();
  return selection;
}

function toFiniteNumber(value) {
  if (typeof value === 'number') return Number.isFinite(value) ? value : null;
  if (typeof value === 'string' && value.trim()) {
    const parsed = Number(value);
    return Number.isFinite(parsed) ? parsed : null;
  }
  return null;
}

function normalizeModelMetadata(raw) {
  const list = Array.isArray(raw) ? raw : (Array.isArray(raw?.models) ? raw.models : (Array.isArray(raw?.data) ? raw.data : []));
  const map = new Map();
  for (const item of list) {
    if (!item || typeof item !== 'object') continue;
    const id = typeof item.id === 'string' ? item.id.trim() : '';
    if (!id) continue;
    const scoreValue = toFiniteNumber(item.score?.value ?? item.score ?? null);
    const input = toFiniteNumber(item.price?.input ?? null);
    const output = toFiniteNumber(item.price?.output ?? null);
    map.set(id, {
      score: scoreValue === null ? null : {
        value: scoreValue,
        source: typeof item.score?.source === 'string' ? item.score.source : null,
        date: typeof item.score?.date === 'string' ? item.score.date : null,
      },
      price: (input === null && output === null) ? null : { input, output, ...(item.price?.currency === 'USD' ? { currency: 'USD' } : {}) },
    });
  }
  return map;
}

// 不同站点对同一模型的写法不同（vendor/claude-opus-5.6、Claude Opus 5.6、claude-opus-5-6），统一后再匹配。
function modelKey(id) {
  return String(id ?? '').toLowerCase().replace(/\([^)]*\)/g, '').trim().replace(/^.*\//, '').replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '');
}

function findModelMetadata(map, id) {
  const exact = map.get(id);
  if (exact) return exact;
  const key = modelKey(id);
  for (const [other, meta] of map) if (modelKey(other) === key) return meta;
  return null;
}

// apiprice.app 的 /data/prices.json：同一模型有多个渠道，优先国内官方价，其次国际官方价，最后 OpenRouter。
function parseApiPrice(raw) {
  const channels = ['official_cn', 'official_intl'];
  const rank = (row) => (row.retired ? 10 : 0) + (channels.includes(row.channel) ? channels.indexOf(row.channel) : channels.length);
  const models = new Map();
  for (const row of [...(raw?.prices ?? [])].sort((a, b) => rank(a) - rank(b))) {
    if (!row?.model_id || models.has(row.model_id)) continue;
    if (toFiniteNumber(row.input_per_1m) === null && toFiniteNumber(row.output_per_1m) === null) continue;
    models.set(row.model_id, { id: row.model_id, price: { input: row.input_per_1m, output: row.output_per_1m, currency: row.currency } });
  }
  return normalizeModelMetadata([...models.values()]);
}

// price.ailatest.org：价格来自 /api/models（美元），评分来自 /api/arena-all 的文本总榜。
function parseAiLatest(prices, arena) {
  const models = new Map();
  for (const row of prices?.rows ?? []) {
    const key = modelKey(row?.id);
    if (key && !models.has(key)) models.set(key, { id: key, price: { input: row.i, output: row.o, currency: 'USD' } });
  }
  const board = arena?.boards?.['text/overall'];
  for (const row of board?.rows ?? []) {
    const key = modelKey(row?.m);
    if (!key) continue;
    const entry = models.get(key) ?? { id: key };
    entry.score ??= { value: row.s, source: 'Arena', date: board.date };
    models.set(key, entry);
  }
  return normalizeModelMetadata([...models.values()]);
}

// 网页里的价格表：按表头找“模型 / 输入 / 输出 / 评分”列。
function parseHtmlTables(html) {
  const text = (part) => String(part ?? '').replace(/<!--[\s\S]*?-->/g, '').replace(/<[^>]*>/g, ' ').replace(/&nbsp;/g, ' ').replace(/&amp;/g, '&').replace(/\s+/g, ' ').trim();
  const cells = (row) => [...row.matchAll(/<t[hd][\s>][\s\S]*?<\/t[hd]>/gi)].map((m) => m[0]);
  // 名称格里常混着厂商、名次等小字，优先取其中的链接或加粗文字。
  const nameOf = (cell) => [...String(cell ?? '').matchAll(/<(a|strong|b)[\s>][\s\S]*?<\/\1>/gi)].map((m) => text(m[0])).find((t) => /[a-z]/i.test(t)) ?? text(cell);
  const number = (text) => toFiniteNumber(/\d+(\.\d+)?/.exec(String(text ?? '').replace(/,/g, ''))?.[0] ?? null);
  const currencyOf = (text) => (/[¥￥]|人民币|CNY|RMB|\d\s*元/i.test(text) ? 'CNY' : /\$|USD|美元/i.test(text) ? 'USD' : null);
  const unitOf = (text) => {
    const found = [...String(text).matchAll(/(?:\/|每|per)\s*(?:1\s*)?(百万|千|M(?![a-z])|K(?![a-z])|million|thousand)/gi)].pop()?.[1];
    return !found ? null : /^(千|k|thousand)$/i.test(found) ? 1000 : 1;
  };
  const models = new Map();
  const page = String(html).replace(/<(script|style)[\s>][\s\S]*?<\/\1>/gi, '');
  for (const match of page.matchAll(/<table[\s>][\s\S]*?<\/table>/gi)) {
    const [table] = match;
    // 表格前的标题、说明和表内 caption 常写着币种与单位。
    const caption = /<caption[\s\S]*?<\/caption>/i.exec(table)?.[0] ?? '';
    const context = `${page.slice(Math.max(0, match.index - 600), match.index).split(/<\/table>/i).pop()} ${caption}`.replace(/<[^>]*>/g, ' ');
    const [headCells, ...rows] = [...table.matchAll(/<tr[\s>][\s\S]*?<\/tr>/gi)].map((m) => cells(m[0]));
    if (!headCells) continue;
    const head = headCells.map(text);
    const column = (pattern) => head.findIndex((text) => pattern.test(text) && !/cache|缓存|batch|批量/i.test(text));
    const name = column(/^(模型|model)/i);
    const input = column(/input|输入/i);
    const output = column(/output|输出/i);
    const score = column(/评分|score/i);
    if (name < 0 || (input < 0 && output < 0 && score < 0)) continue;
    const header = `${head[input] ?? ''} ${head[output] ?? ''}`;
    for (const row of rows) {
      const id = modelKey(nameOf(row[name]));
      if (!id || models.has(id)) continue;
      // 评分格里若还写着价格等内容，取“评分”二字后面的数字。
      const scoreText = text(row[score]);
      const value = number(/(?:评分|score)\s*[:：]?\s*(\d+(?:\.\d+)?)/i.exec(scoreText)?.[1] ?? scoreText);
      const inputText = text(row[input]);
      const outputText = text(row[output]);
      const prices = `${inputText} ${outputText}`;
      const currency = currencyOf(prices) ?? currencyOf(header) ?? currencyOf(context) ?? 'CNY';
      const scale = unitOf(prices) ?? unitOf(header) ?? unitOf(context) ?? 1;
      const price = (text) => { const n = number(text); return n === null ? null : Number((n * scale).toPrecision(10)); };
      models.set(id, { id, score: value === null ? null : { value }, price: { input: price(inputText), output: price(outputText), currency } });
    }
  }
  return normalizeModelMetadata([...models.values()]);
}

// 把自定义来源的某一项（price 或 score）合并进 base，按统一后的模型名对齐。
function mergeSourceField(base, data, field) {
  const byKey = new Map();
  for (const [id, meta] of data ?? []) byKey.set(modelKey(id), meta);
  const used = new Set();
  for (const [id, meta] of base) {
    const key = modelKey(id);
    used.add(key);
    base.set(id, { ...meta, [field]: byKey.get(key)?.[field] ?? null });
  }
  for (const [id, meta] of data ?? []) {
    if (!used.has(modelKey(id))) base.set(id, { score: null, price: null, [field]: meta[field] });
  }
}

function compactNumber(value) {
  return value === null || value === undefined ? null : String(Number(Number(value).toFixed(4)));
}

// 自定义来源链接：只接受 http(s)；空串表示用默认来源。
export function normalizeSourceUrl(value) {
  const text = typeof value === 'string' ? value.trim() : '';
  if (!text) return '';
  let url;
  try { url = new URL(text); } catch { throw new Error(`链接格式不正确：${text}`); }
  if (url.protocol !== 'http:' && url.protocol !== 'https:') throw new Error('链接只支持 http 或 https');
  return url.href;
}

function preferences(data) {
  return { takeOverRequests: data.takeOverRequests === true, showScore: data.showScore !== false, showPrice: data.showPrice !== false };
}

export function modelMetaLabels(metadata, { showScore = true, showPrice = true } = {}) {
  const score = metadata?.score?.value;
  const hasScore = typeof score === 'number' && Number.isFinite(score);
  const ratingText = hasScore ? `${compactNumber(score)}分` : '暂无评分';
  const input = metadata?.price?.input ?? null;
  const output = metadata?.price?.output ?? null;
  let priceText = '暂无价格';
  const unit = metadata?.price?.currency === 'USD' ? '$' : '¥';
  if (input !== null && output !== null) priceText = `${unit}${compactNumber(input)}/${unit}${compactNumber(output)}`;
  else if (input !== null) priceText = `输入 ${unit}${compactNumber(input)}`;
  else if (output !== null) priceText = `输出 ${unit}${compactNumber(output)}`;
  const metaText = [showScore && ratingText, showPrice && priceText].filter(Boolean).join(' · ');
  const detailParts = [];
  if (input !== null) detailParts.push(`输入${unit}${compactNumber(input)}`);
  if (output !== null) detailParts.push(`输出${unit}${compactNumber(output)}`);
  const priceDetail = detailParts.length ? `${detailParts.join('/')} · 百万tokens` : '暂无价格';
  const detailText = [showScore && `评分 ${hasScore ? compactNumber(score) : '暂无'}`, showPrice && priceDetail].filter(Boolean).join(' · ');
  return {
    ratingText: showScore ? ratingText : '',
    priceText: showPrice ? priceText : '',
    metaText,
    detailText,
    score: showScore && hasScore ? metadata.score : null,
    price: showPrice ? metadata?.price ?? null : null,
  };
}

function loadBundledModelMetadata() {
  try {
    const raw = JSON.parse(fs.readFileSync(path.join(PLUGIN_DIR, 'model-pricing.json'), 'utf8'));
    return normalizeModelMetadata(raw);
  } catch {
    return new Map();
  }
}

function decorateModelChoice(entry, metadataMap) {
  return { ...entry, ...modelMetaLabels(findModelMetadata(metadataMap, entry.id)) };
}

function writeJson(res, status, body) {
  const text = JSON.stringify(body);
  res.writeHead(status, {
    'content-type': 'application/json; charset=utf-8',
    'content-length': Buffer.byteLength(text),
    'cache-control': 'no-store',
  });
  res.end(text);
}

function readBody(req, limit = MAX_BODY) {
  return new Promise((resolve, reject) => {
    let size = 0;
    const chunks = [];
    req.on('data', (chunk) => {
      size += chunk.length;
      if (size > limit) {
        reject(new Error('请求体过大'));
        req.destroy();
        return;
      }
      chunks.push(chunk);
    });
    req.on('end', () => {
      try {
        const raw = Buffer.concat(chunks).toString('utf8');
        resolve(raw ? JSON.parse(raw) : {});
      } catch {
        reject(new Error('请求体不是有效的 JSON'));
      }
    });
    req.on('error', reject);
  });
}

function contentText(content) {
  if (typeof content === 'string') return content.trim();
  if (!Array.isArray(content)) return '';
  const parts = [];
  for (const part of content) {
    if (typeof part === 'string') { parts.push(part); continue; }
    if (!part || typeof part !== 'object') continue;
    const type = typeof part.type === 'string' ? part.type : '';
    if ((type === 'text' || type === 'input_text' || type === 'output_text') && typeof part.text === 'string') { parts.push(part.text); continue; }
    // 只显示真正可见的文本；reasoning / thinking / tool-call 等草稿或内部内容绝不进小窗。
    if (type === 'reasoning' || type === 'thinking' || type === 'redacted_reasoning' || type === 'tool-call' || type === 'tool_use' || type === 'tool-result' || type === 'tool_result') continue;
    if (part.type === 'image' || part.type === 'image_url' || part.type === 'input_image') { parts.push('[图片]'); continue; }
  }
  return parts.join('').trim();
}

function truncate(text, max) {
  const s = String(text ?? '');
  return s.length > max ? s.slice(0, max - 1) + '…' : s;
}

function formatDuration(ms) {
  const total = Math.max(0, Math.round((Number(ms) || 0) / 1000));
  if (total < 60) return `${total} 秒`;
  const minutes = Math.floor(total / 60);
  const seconds = total % 60;
  if (minutes < 60) return seconds ? `${minutes} 分 ${seconds} 秒` : `${minutes} 分钟`;
  const hours = Math.floor(minutes / 60);
  const restMinutes = minutes % 60;
  return restMinutes ? `${hours} 小时 ${restMinutes} 分` : `${hours} 小时`;
}

function clampReportInterval(value) {
  const number = toFiniteNumber(value);
  if (number === null) return REPORT_INTERVAL_DEFAULT_SECONDS;
  const clamped = Math.max(REPORT_INTERVAL_MIN_SECONDS, Math.min(REPORT_INTERVAL_MAX_SECONDS, number));
  return Math.round(clamped / 60) * 60;
}

function isSystemUserText(text) {
  const value = String(text ?? '').trimStart();
  return value.startsWith('<system-reminder>')
    || value.startsWith('===== 长期记忆 =====')
    || value.startsWith('<available_skills>');
}

function sanitizeQuestions(questions) {
  if (!Array.isArray(questions)) return [];
  return questions.map((q) => {
    const item = {
      id: String(q?.id ?? ''),
      question: String(q?.question ?? ''),
    };
    if (typeof q?.detail === 'string' && q.detail) item.detail = truncate(q.detail, 4000);
    if (typeof q?.header === 'string' && q.header) item.header = truncate(q.header, 120);
    if (Array.isArray(q?.options)) {
      item.options = q.options.map((o) => {
        const opt = { label: String(o?.label ?? '') };
        if (typeof o?.description === 'string' && o.description) opt.description = truncate(o.description, 400);
        return opt;
      }).filter((o) => o.label.length > 0);
    }
    if (q?.multiSelect === true) item.multiSelect = true;
    return item;
  }).filter((q) => q.id.length > 0 && q.question.length > 0);
}

function subagentSession(session) {
  if (!session || typeof session !== 'object') return false;
  const header = session.header && typeof session.header === 'object' ? session.header : {};
  const origin = header.origin ?? session.origin;
  if (header.parentSession != null || session.parentSession != null) return true;
  return origin === 'subagent' || origin === 'delegation' || origin === 'child';
}

function sessionTitleOf(agent) {
  const session = agent?.session;
  const id = session?.id ?? agent?.id ?? '';
  const title = session?.header?.title ?? session?.title ?? session?.meta?.title;
  if (typeof title === 'string' && title.trim()) return truncate(title.trim(), 40);
  return '未命名会话';
}

class FloatRuntime {
  constructor(ctx) {
    this.ctx = ctx;
    this.disposed = false;
    this.pending = new Map();
    this.transcripts = new Map();
    this.activeSessionId = null;
    this.lastWidgetSeen = 0;
    this.commandSeq = 0;
    this.lastCommand = { seq: 0, action: null, at: 0 };
    this.child = null;
    this.server = null;
    this.port = null;
    this.token = null;
    this.ready = null;
    this.resolveReady = null;
    this.watchdog = null;
    this.startTimer = null;
    this.lastSpawnAttempt = 0;
    this.startedAt = Date.now();
    this.childExitedAt = 0;
    this.sessions = [];
    this.sessionsRefreshedAt = 0;
    this.sessionsRefresh = null;
    this.historyLoaded = new Set();
    this.models = [];
    this.modelsSignature = '';
    this.modelsRefreshedAt = 0;
    this.modelsRefresh = null;
    this.modelMetadata = new Map();
    this.bundledModelMetadata = new Map();
    this.modelMetadataLoaded = false;
    this.modelMetadataRefreshedAt = 0;
    this.modelMetadataRefresh = null;
    this.modelMetadataSource = 'bundled';
    this.customSourceCache = new Map(); // url -> 最近一次成功拉到的数据
    this.sourceStatus = { price: null, score: null };
    this.defaultModel = null;
    this.sessionModels = new Map();
    this.sessionModelOverrides = new Map();
    this.progressBySession = new Map();
    this.reportsBySession = new Map();
  }

  log(message, error) {
    try {
      const logger = this.ctx?.logger ?? this.ctx?.get?.('logger');
      const line = `[float-widget] ${message}${error ? ': ' + (error?.message ?? error) : ''}`;
      if (logger?.warn) logger.warn(error ? line : `[float-widget] ${message}`);
      else if (error) console.warn(line);
    } catch { /* 日志失败不影响功能 */ }
  }

  // ---------- 生命周期 ----------
  start() {
    try { fs.mkdirSync(DATA_DIR, { recursive: true }); } catch (error) { this.log('create data dir failed', error); }
    this.token = randomBytes(24).toString('hex');
    this.ready = new Promise((resolve) => { this.resolveReady = resolve; });
    this.server = http.createServer((req, res) => {
      this.handleHttp(req, res).catch((error) => {
        if (!res.headersSent) writeJson(res, 500, { ok: false, error: error?.message ?? String(error) });
        else try { res.end(); } catch { /* ignore */ }
      });
    });
    this.server.on('error', (error) => this.log('bridge server error', error));
    this.server.listen(0, '127.0.0.1', () => {
      if (this.disposed) { try { this.server.close(); } catch { /* ignore */ } return; }
      this.port = this.server.address().port;
      try {
        const text = JSON.stringify({ port: this.port, token: this.token, pid: process.pid, version: 1, startedAt: Date.now() });
        const tmp = BRIDGE_FILE + '.tmp';
        fs.writeFileSync(tmp, text, 'utf8');
        try { fs.renameSync(tmp, BRIDGE_FILE); }
        catch { fs.writeFileSync(BRIDGE_FILE, text, 'utf8'); try { fs.unlinkSync(tmp); } catch { /* ignore */ } }
      } catch (error) { this.log('write bridge file failed', error); }
      if (this.resolveReady) this.resolveReady();
      this.startTimer = setTimeout(() => {
        if (this.disposed) return;
        if (!this.widgetAlive() && this.readResident()) this.spawnWidget('hidden');
      }, 1200);
    });
    this.watchdog = setInterval(() => this.tick(), 1000);
  }

  dispose() {
    if (this.disposed) return;
    this.disposed = true;
    try { clearInterval(this.watchdog); } catch { /* ignore */ }
    try { clearTimeout(this.startTimer); } catch { /* ignore */ }
    for (const entry of [...this.pending.values()]) {
      this.pending.delete(entry.id);
      try { entry.cleanup?.(); } catch { /* ignore */ }
      try {
        if (entry.kind === 'approval') entry.resolve('cancelled');
        else entry.reject(new Error('float-widget plugin disposed'));
      } catch { /* ignore */ }
    }
    try { this.server?.close(); } catch { /* ignore */ }
    try { if (fs.existsSync(BRIDGE_FILE)) fs.unlinkSync(BRIDGE_FILE); } catch { /* ignore */ }
    try { if (this.child && this.child.exitCode === null) this.child.kill(); } catch { /* ignore */ }
    this.child = null;
    if (this.resolveReady) { this.resolveReady(); this.resolveReady = null; }
  }

  tick() {
    if (this.disposed) return;
    if (this.pending.size > 0 && (!this.lastWidgetSeen || Date.now() - this.lastWidgetSeen > HEARTBEAT_LOST_MS)) {
      // 小窗被关闭或失联：把尚未回答的许可/问题交还给 DSH 原生界面，避免任务挂起。
      this.delegateAll();
    }
    // 常驻模式的自愈：小窗崩溃，或 Host 重启时旧小窗还占着单实例锁，稍后重试拉起。
    const now = Date.now();
    if (!this.widgetAlive() && now - this.startedAt > 2000 && now - this.lastSpawnAttempt > 4000 && this.readResident()) {
      this.killWidgetChild();
      this.spawnWidget('hidden');
    }
  }

  widgetAlive() {
    if (this.child && this.child.exitCode !== null) return false;
    return this.lastWidgetSeen > 0 && Date.now() - this.lastWidgetSeen < HEARTBEAT_TIMEOUT_MS;
  }

  killWidgetChild() {
    const child = this.child;
    if (!child || child.exitCode !== null) return;
    try { child.kill(); } catch { /* ignore */ }
  }

  readSettings() {
    try {
      const data = JSON.parse(fs.readFileSync(SETTINGS_FILE, 'utf8'));
      return data && typeof data === 'object' && !Array.isArray(data) ? data : {};
    } catch { /* 首次运行没有设置文件 */ }
    return {};
  }

  saveSettings(patch) {
    const next = { ...this.readSettings() };
    for (const key of ['takeOverRequests', 'showScore', 'showPrice']) {
      if (typeof patch?.[key] === 'boolean') next[key] = patch[key];
    }
    for (const key of ['x', 'y']) {
      const value = Number(patch?.[key]);
      if (Number.isFinite(value) && Math.abs(value) < 100000) next[key] = Math.round(value);
    }
    if (typeof patch?.resident === 'boolean') next.resident = patch.resident;
    if (typeof patch?.locked === 'boolean') next.locked = patch.locked;
    for (const key of ['priceSourceUrl', 'scoreSourceUrl']) {
      if (patch?.[key] === '') delete next[key]; // 空串 = 恢复默认来源
      else if (typeof patch?.[key] === 'string') next[key] = patch[key];
    }
    if (typeof patch?.snapEnabled === 'boolean') next.snapEnabled = patch.snapEnabled;
    if (patch && typeof patch === 'object' && Object.prototype.hasOwnProperty.call(patch, 'reportInterval')) {
      const reportInterval = toFiniteNumber(patch.reportInterval);
      if (reportInterval !== null) next.reportInterval = clampReportInterval(reportInterval);
    }
    // 截图页独立的吸附 / 透明度 / 毛玻璃设置。
    if (typeof patch?.shotSnap === 'boolean') next.shotSnap = patch.shotSnap;
    for (const [key, min] of [['shotOpacity', 45], ['shotGlass', 0]]) {
      const value = Number(patch?.[key] ?? NaN);
      if (Number.isFinite(value)) next[key] = Math.max(min, Math.min(100, Math.round(value)));
    }
    if (typeof patch?.glass === 'boolean') {
      next.glass = patch.glass;
      if (!patch.glass) next.glassStrength = 0;
      else if (typeof next.glassStrength !== 'number' || next.glassStrength <= 0) next.glassStrength = 60;
    }
    if (patch && typeof patch === 'object' && Object.prototype.hasOwnProperty.call(patch, 'glassStrength')) {
      const strength = Number(patch.glassStrength);
      if (Number.isFinite(strength)) {
        next.glassStrength = Math.max(0, Math.min(100, Math.round(strength)));
        next.glass = next.glassStrength > 0;
      }
    }
    if (patch && typeof patch === 'object' && Object.prototype.hasOwnProperty.call(patch, 'opacity')) {
      const opacity = Number(patch.opacity);
      if (Number.isFinite(opacity)) next.opacity = Math.max(45, Math.min(100, Math.round(opacity)));
    }
    if (typeof patch?.backgroundImage === 'string') {
      const value = patch.backgroundImage;
      if (value === '') next.backgroundImage = '';
      else {
        const resolved = path.resolve(value);
        const managed = path.dirname(resolved).toLowerCase() === path.resolve(DATA_DIR).toLowerCase()
          && /^background\.(png|jpe?g|bmp|gif)$/i.test(path.basename(resolved));
        if (managed) next.backgroundImage = resolved;
      }
    }
    try {
      fs.mkdirSync(DATA_DIR, { recursive: true });
      fs.writeFileSync(SETTINGS_FILE, JSON.stringify(next), 'utf8');
      if (patch?.takeOverRequests === false) this.delegateAll();
    } catch (error) {
      this.log('save settings failed', error);
    }
    return next;
  }

  readResident() {
    const data = this.readSettings();
    return typeof data.resident === 'boolean' ? data.resident : true;
  }

  async ensureWidget(showNow = false) {
    if (this.disposed) return false;
    try { await Promise.race([this.ready, sleep(1500)]); } catch { /* ignore */ }
    if (this.disposed) return false;
    if (!this.widgetAlive()) {
      if (!fs.existsSync(WIDGET_EXE)) {
        this.log(`widget exe missing: ${WIDGET_EXE}`);
        return false;
      }
      // 进程还在但不心跳（隐藏后卡死/失联）：先结束它，避免单实例互斥锁挡住新窗口。
      if (this.child && this.child.exitCode === null) {
        this.killWidgetChild();
        await sleep(180);
      }
      this.spawnWidget(showNow ? 'open' : 'hidden');
      const deadline = Date.now() + (showNow ? 4000 : 1400);
      while (Date.now() < deadline) {
        if (this.widgetAlive()) break;
        await sleep(120);
      }
    }
    if (!this.widgetAlive()) return false;
    if (showNow) this.command('show');
    return true;
  }

  spawnWidget(mode) {
    if (this.disposed) return false;
    this.lastSpawnAttempt = Date.now();
    try {
      if (!fs.existsSync(WIDGET_EXE)) { this.log(`widget exe missing: ${WIDGET_EXE}`); return false; }
      const args = ['--bridge', BRIDGE_FILE, mode === 'open' ? '--open' : '--hidden'];
      const child = spawn(WIDGET_EXE, args, { detached: true, stdio: 'ignore', windowsHide: true });
      if (!child || !child.pid) return false;
      child.on('error', (error) => { this.log('spawn widget failed', error); if (this.child === child) this.child = null; });
      child.on('exit', () => {
        if (this.child === child) {
          this.child = null;
          this.lastWidgetSeen = 0;
          this.childExitedAt = Date.now();
          this.delegateAll();
        }
      });
      child.unref();
      this.child = child;
      return true;
    } catch (error) {
      this.log('spawn widget threw', error);
      return false;
    }
  }

  command(action) {
    this.commandSeq += 1;
    this.lastCommand = { seq: this.commandSeq, action, at: Date.now() };
  }

  // ---------- 会话与消息 ----------
  transcriptFor(sessionId) {
    if (!sessionId) return [];
    let list = this.transcripts.get(sessionId);
    if (!list) { list = []; this.transcripts.set(sessionId, list); }
    return list;
  }

  addMessage(sessionId, role, text) {
    const clean = truncate(String(text ?? '').trim(), 4000);
    if (!sessionId || !clean) return;
    const list = this.transcriptFor(sessionId);
    const last = list[list.length - 1];
    if (last && last.role === role && last.text === clean) return;
    list.push({ role, text: clean });
    while (list.length > MAX_TRANSCRIPT) list.shift();
  }

  pickActiveSessionId() {
    // 用户在小窗里选中的会话可能尚未激活；保持选择，交给 sessionController.prompt 按需恢复。
    if (this.activeSessionId) return this.activeSessionId;
    const list = this.ctx.agents?.list?.() ?? [];
    let fallback = null;
    for (let i = list.length - 1; i >= 0; i -= 1) {
      const agent = list[i];
      const id = agent?.session?.id ?? agent?.id;
      if (!id) continue;
      if (!fallback) fallback = id;
      if (!subagentSession(agent.session)) return id;
    }
    return fallback;
  }

  setActiveFromAgent(agent) {
    if (!agent) return;
    if (subagentSession(agent.session)) return;
    const id = agent.session?.id ?? agent.id;
    if (id && id !== this.activeSessionId) {
      this.activeSessionId = id;
      this.sessionsRefreshedAt = 0;
    }
  }

  onSessionEvent(session, event) {
    const sessionId = session?.id;
    if (!sessionId || !event || this.disposed) return;
    const sub = subagentSession(session);
    if (!sub) this.onProgressEvent(sessionId, event);
    if (!sub && (event.type === 'turn/start' || event.type === 'user/message') && sessionId !== this.activeSessionId) {
      this.activeSessionId = sessionId;
      this.sessionsRefreshedAt = 0;
    }
    const data = event.data;
    if (!data) return;
    if (event.type === 'user/message') {
      const text = contentText(data.content);
      if (text && !isSystemUserText(text)) this.addMessage(sessionId, 'user', text);
    } else if (event.type === 'assistant/message') {
      const text = contentText(data.message?.content ?? data.content);
      if (text) this.addMessage(sessionId, 'assistant', text);
    }
  }

  // ---------- 运行进度 ----------
  progressEntry(sessionId, now) {
    let entry = this.progressBySession.get(sessionId);
    if (!entry) {
      entry = {
        active: false, phase: 'thinking', turn: 0, step: 0,
        toolsStarted: 0, toolsDone: 0, pendingTools: new Map(),
        startedAt: now, lastEventAt: now, finishedAt: 0, done: false, value: 0,
      };
      this.progressBySession.set(sessionId, entry);
    }
    return entry;
  }

  onProgressEvent(sessionId, event) {
    const type = event?.type;
    const data = event.data && typeof event.data === 'object' ? event.data : {};
    const now = Number.isFinite(event.time) ? event.time : Date.now();
    const existing = this.progressBySession.get(sessionId);
    if (type !== 'turn/start' && existing && !existing.active && existing.finishedAt && now <= existing.finishedAt) return;

    if (type === 'turn/start') {
      const p = this.progressEntry(sessionId, now);
      p.active = true;
      p.phase = 'thinking';
      p.turn = Number(data.turn ?? p.turn ?? 0) || 0;
      p.step = 0;
      p.toolsStarted = 0;
      p.toolsDone = 0;
      p.pendingTools.clear();
      p.startedAt = now;
      p.lastEventAt = now;
      p.finishedAt = 0;
      p.done = false;
      p.value = 6;
      this.recordProgressMilestone(sessionId, p, type, data, now);
      return;
    }

    if (type === 'step/start') {
      const p = this.progressEntry(sessionId, now);
      p.active = true;
      p.phase = 'thinking';
      p.turn = Number(data.turn ?? p.turn ?? 0) || 0;
      p.step = Number(data.step ?? (p.step + 1)) || (p.step + 1);
      p.pendingTools.clear();
      p.lastEventAt = now;
      p.finishedAt = 0;
      p.done = false;
      if (!p.startedAt) p.startedAt = now;
      const base = Math.min(72, 10 + Math.max(0, p.step - 1) * 7);
      p.value = Math.max(p.value, base);
      this.recordProgressMilestone(sessionId, p, type, data, now);
      return;
    }

    if (type === 'tool/call') {
      let p = existing;
      if (!p || (!p.active && p.done)) {
        p = this.progressEntry(sessionId, now);
        p.active = true;
        p.startedAt = now;
        p.turn = Number(data.turn ?? 0) || 0;
        p.step = Number(data.step ?? 1) || 1;
        p.toolsStarted = 0;
        p.toolsDone = 0;
        p.pendingTools.clear();
        p.finishedAt = 0;
        p.done = false;
        p.value = 10;
      }
      const callId = String(data.callId ?? data.id ?? '');
      const name = String(data.name ?? data.toolName ?? '工具');
      const key = callId || `call-${now}-${p.pendingTools.size}`;
      if (!p.pendingTools.has(key)) {
        p.pendingTools.set(key, { name, startedAt: now, step: p.step || 0 });
        p.toolsStarted += 1;
      }
      p.phase = 'tool';
      p.turn = Number(data.turn ?? p.turn ?? 0) || 0;
      p.step = Number(data.step ?? p.step ?? 0) || 0;
      p.lastEventAt = now;
      const base = Math.min(72, 10 + Math.max(0, p.step - 1) * 7);
      p.value = Math.min(86, Math.max(p.value, base + 6 + Math.min(6, p.toolsDone * 2)));
      this.recordProgressMilestone(sessionId, p, type, data, now, { toolName: name });
      return;
    }

    if (type === 'tool/result') {
      const p = existing;
      if (!p || !p.active) return;
      const callId = String(data.message?.toolCallId ?? data.message?.source?.callId ?? data.callId ?? '');
      let removed = false;
      let removedName = '';
      if (callId && p.pendingTools.has(callId)) {
        removedName = p.pendingTools.get(callId)?.name ?? '';
        p.pendingTools.delete(callId);
        removed = true;
      } else if (p.pendingTools.size > 0) {
        const firstKey = p.pendingTools.keys().next().value;
        removedName = p.pendingTools.get(firstKey)?.name ?? '';
        p.pendingTools.delete(firstKey);
        removed = true;
      }
      if (removed) p.toolsDone += 1;
      p.turn = Number(data.turn ?? p.turn ?? 0) || 0;
      p.step = Number(data.step ?? p.step ?? 0) || 0;
      p.lastEventAt = now;
      const base = Math.min(72, 10 + Math.max(0, p.step - 1) * 7);
      if (p.pendingTools.size === 0) {
        p.phase = 'thinking';
        p.value = Math.min(90, Math.max(p.value, base + 6 + Math.min(8, p.toolsDone * 2)));
      } else {
        p.value = Math.min(90, Math.max(p.value, base + 6 + Math.min(8, p.toolsDone * 2)));
      }
      this.recordProgressMilestone(sessionId, p, type, data, now, { toolName: removedName, removed });
      return;
    }

    if (type === 'assistant/message') {
      const p = existing;
      if (!p || !p.active || p.pendingTools.size > 0) return;
      const blocks = Array.isArray(data.message?.content) ? data.message.content : [];
      const hasToolCall = blocks.some((block) => block && (
        block.type === 'tool-call' || block.type === 'toolCall' || block.type === 'tool_use' || block.type === 'toolUse'
      ));
      p.lastEventAt = now;
      if (!hasToolCall) {
        p.phase = 'finishing';
        p.value = Math.max(p.value, 92);
      } else {
        p.phase = 'thinking';
      }
      this.recordProgressMilestone(sessionId, p, type, data, now, { hasToolCall });
      return;
    }

    if (type === 'turn/end') {
      const p = existing;
      if (!p) return;
      const kind = String(data.reason?.kind ?? data.reason ?? '');
      p.active = false;
      p.pendingTools.clear();
      p.lastEventAt = now;
      if (kind === 'completed') {
        p.done = true;
        p.phase = 'done';
        p.value = 100;
        p.finishedAt = now;
      } else {
        p.done = false;
        p.finishedAt = now;
      }
      this.recordProgressMilestone(sessionId, p, type, data, now, { kind });
    }
  }

  snapshotProgress(p, now) {
    const pending = [...p.pendingTools.values()];
    const names = pending.map((item) => typeof item === 'string' ? item : String(item?.name ?? '工具'));
    const startedAt = pending.length ? Math.min(...pending.map((item) => Number(item?.startedAt) || now)) : 0;
    const lastEventAt = Number(p.lastEventAt) || now;
    return {
      active: p.active === true,
      phase: p.phase || 'thinking',
      turn: Number(p.turn) || 0,
      step: Number(p.step) || 0,
      toolsStarted: Number(p.toolsStarted) || 0,
      toolsDone: Number(p.toolsDone) || 0,
      tool: names.length ? names[names.length - 1] : null,
      toolCount: names.length,
      value: Math.max(0, Math.min(100, Math.round(Number(p.value) || 0))),
      startedAt: Number(p.startedAt) || now,
      elapsedMs: Math.max(0, now - (Number(p.startedAt) || now)),
      lastEventAt,
      idleMs: Math.max(0, now - lastEventAt),
      toolStartedAt: startedAt,
      toolElapsedMs: startedAt ? Math.max(0, now - startedAt) : 0,
    };
  }

  progressFor(sessionId, agent, now = Date.now()) {
    if (!sessionId) return null;
    const p = this.progressBySession.get(sessionId);
    if (p && !p.active) {
      if (p.done && p.finishedAt && now - p.finishedAt <= 1600) return this.snapshotProgress(p, now);
      this.progressBySession.delete(sessionId);
      return null;
    }
    const running = String(agent?.status ?? '') === 'running';
    if (!running) {
      if (p && p.active) {
        p.active = false;
        p.pendingTools.clear();
        p.done = false;
        p.finishedAt = now;
      }
      return null;
    }
    let entry = p;
    if (!entry) {
      entry = {
        active: true, phase: 'thinking', turn: 0, step: 0,
        toolsStarted: 0, toolsDone: 0, pendingTools: new Map(),
        startedAt: now, lastEventAt: now, finishedAt: 0, done: false, value: 6,
      };
      this.progressBySession.set(sessionId, entry);
    }
    return this.snapshotProgress(entry, now);
  }

  // ---------- 进展汇报 ----------
  reportIntervalSeconds() {
    return clampReportInterval(this.readSettings().reportInterval);
  }

  phaseLabel(phase) {
    if (phase === 'thinking') return '思考中';
    if (phase === 'tool') return '执行工具';
    if (phase === 'finishing') return '收尾输出';
    if (phase === 'done') return '已完成';
    return phase ? String(phase) : '处理中';
  }

  healthForSnapshot(snap, now, intervalSeconds) {
    const intervalMs = clampReportInterval(intervalSeconds) * 1000;
    const isTool = snap?.phase === 'tool';
    const warnAfterMs = isTool ? Math.max(30000, intervalMs * 2) : Math.max(20000, intervalMs);
    const stallAfterMs = isTool ? Math.max(90000, intervalMs * 6) : Math.max(60000, intervalMs * 4);
    const idleMs = Math.max(0, Number(snap?.idleMs) || 0);
    if (idleMs >= stallAfterMs) return { health: 'stalled', healthText: '疑似卡住', warnAfterMs, stallAfterMs, idleMs };
    if (idleMs >= warnAfterMs) return { health: 'slow', healthText: '较久未更新', warnAfterMs, stallAfterMs, idleMs };
    return { health: 'ok', healthText: '运行正常', warnAfterMs, stallAfterMs, idleMs };
  }

  reportLiveText(snap, healthInfo, intervalSeconds) {
    const phase = this.phaseLabel(snap?.phase);
    const step = Number(snap?.step) || 0;
    const turn = Number(snap?.turn) || 0;
    const elapsed = formatDuration(snap?.elapsedMs || 0);
    const idle = formatDuration(healthInfo.idleMs || 0);
    const tool = snap?.tool || '';
    const toolCount = Number(snap?.toolCount) || 0;
    const stepText = step > 0 ? `第 ${step} 步` : '当前步骤';
    const turnText = turn > 0 ? `（第 ${turn} 轮）` : '';
    let detail;
    if (snap?.phase === 'tool') {
      const parallel = toolCount > 1 ? ` 等 ${toolCount} 个并行工具` : '';
      detail = `${stepText}${turnText}正在执行 ${tool || '工具'}${parallel}，已等待 ${formatDuration(snap?.toolElapsedMs || 0)}。`;
    } else if (snap?.phase === 'thinking') {
      detail = `${stepText}${turnText}正在思考，累计已运行 ${elapsed}。`;
    } else if (snap?.phase === 'finishing') {
      detail = `模型正在整理最终回复，累计已运行 ${elapsed}。`;
    } else if (snap?.phase === 'done') {
      detail = `本轮任务已完成，累计用时 ${elapsed}。`;
    } else {
      detail = `${phase}，累计已运行 ${elapsed}。`;
    }
    if (healthInfo.health === 'stalled') {
      return {
        title: `疑似卡住 · ${phase}`,
        detail,
        note: `距上次事件 ${idle}，超过 ${formatDuration(healthInfo.stallAfterMs)} 未更新，可能卡在“${phase}”；请查看下方最近汇报，或回到 DSH 确认。`,
      };
    }
    if (healthInfo.health === 'slow') {
      return {
        title: `响应较慢 · ${phase}`,
        detail,
        note: `距上次事件 ${idle}，超过 ${formatDuration(healthInfo.warnAfterMs)} 未更新；若持续无变化，可能正在等待耗时工具或已卡住。`,
      };
    }
    return {
      title: `运行正常 · ${phase}`,
      detail,
      note: `距上次事件 ${idle} · 已运行 ${elapsed} · 工具 ${Number(snap?.toolsDone) || 0}/${Number(snap?.toolsStarted) || 0} 完成`,
    };
  }

  appendReportItem(rs, at, kind, title, detail, note, health = 'ok', healthText = '运行正常', phase = '') {
    rs.seq += 1;
    rs.items.unshift({
      seq: rs.seq,
      at,
      kind,
      phase,
      health,
      healthText,
      title,
      detail,
      note: note || '',
    });
    if (rs.items.length > MAX_REPORT_ITEMS) rs.items.length = MAX_REPORT_ITEMS;
  }

  ensureActiveReport(sessionId, snap, now, modelKey = '', modelLabel = '') {
    let rs = this.reportsBySession.get(sessionId);
    if (rs && rs.active) return rs;
    rs = {
      active: true,
      sessionId,
      startedAt: Number(snap?.startedAt) || now,
      modelKey: modelKey || rs?.modelKey || '',
      modelLabel: modelLabel || rs?.modelLabel || '',
      seq: 0,
      items: [],
      lastReportAt: now,
      lastSnapshot: snap || null,
      final: null,
    };
    this.reportsBySession.set(sessionId, rs);
    this.appendReportItem(rs, now, 'start', '开始执行任务', `第 ${Number(snap?.turn) || 1} 轮开始，模型正在思考。`, '定期汇报会记录当前步骤、正在执行的工具与等待时长。', 'ok', '运行正常', snap?.phase || 'thinking');
    return rs;
  }

  appendPeriodicReport(rs, snap, now, intervalSeconds, kind = 'periodic') {
    const healthInfo = this.healthForSnapshot(snap, now, intervalSeconds);
    const live = this.reportLiveText(snap, healthInfo, intervalSeconds);
    const prefix = kind === 'manual' ? '手动汇报' : '';
    const title = prefix ? `${prefix} · ${live.title}` : live.title;
    const toolSummary = `工具 ${Number(snap?.toolsDone) || 0}/${Number(snap?.toolsStarted) || 0} 完成`;
    const note = `已运行 ${formatDuration(snap?.elapsedMs || 0)} · 距上次事件 ${formatDuration(healthInfo.idleMs)} · ${toolSummary}`;
    this.appendReportItem(rs, now, kind, title, live.detail, note, healthInfo.health, healthInfo.healthText, snap?.phase || '');
  }

  recordProgressMilestone(sessionId, p, type, data, now, extra = {}) {
    let rs = this.reportsBySession.get(sessionId);
    if (type === 'turn/start') {
      const snap = this.snapshotProgress(p, now);
      rs = {
        active: true,
        sessionId,
        startedAt: snap.startedAt,
        modelKey: rs?.modelKey || '',
        modelLabel: rs?.modelLabel || '',
        seq: 0,
        items: [],
        lastReportAt: now,
        lastSnapshot: snap,
        final: null,
      };
      this.reportsBySession.set(sessionId, rs);
      this.appendReportItem(rs, now, 'start', '开始执行任务', `第 ${snap.turn || 1} 轮开始，模型正在思考。`, '定期汇报会记录当前步骤、正在执行的工具与等待时长。', 'ok', '运行正常', snap.phase);
      return;
    }
    const snap = this.snapshotProgress(p, now);
    if (!rs || !rs.active) rs = this.ensureActiveReport(sessionId, snap, now);
    rs.lastSnapshot = snap;
    if (type === 'step/start') {
      const step = Number(p.step) || snap.step || 1;
      this.appendReportItem(rs, now, 'step', `进入第 ${step} 步`, `模型开始第 ${step} 步思考${snap.turn ? `（第 ${snap.turn} 轮）` : ''}。`, `已运行 ${formatDuration(snap.elapsedMs)}。`, 'ok', '运行正常', snap.phase);
      return;
    }
    if (type === 'tool/call') {
      const name = String(extra.toolName || snap.tool || '工具');
      const names = [...p.pendingTools.values()].map((item) => typeof item === 'string' ? item : String(item?.name ?? '工具'));
      this.appendReportItem(rs, now, 'tool', `调用工具 ${name}`, `第 ${snap.step || '?'} 步 · 已调用 ${snap.toolsStarted} 个工具，正在等待 ${snap.toolCount} 个返回。`, names.length ? `等待中：${truncate(names.join('、'), 80)}` : '', 'ok', '运行正常', snap.phase);
      return;
    }
    if (type === 'tool/result') {
      const name = String(extra.toolName || '');
      const title = name ? `工具 ${name} 返回` : '工具返回';
      const detail = extra.removed
        ? `已完成 ${snap.toolsDone}/${snap.toolsStarted} 个工具调用，模型继续处理。`
        : `收到工具结果，已完成 ${snap.toolsDone}/${snap.toolsStarted} 个工具调用。`;
      const names = [...p.pendingTools.values()].map((item) => typeof item === 'string' ? item : String(item?.name ?? '工具'));
      const note = names.length ? `仍在等待 ${names.length} 个工具：${truncate(names.join('、'), 80)}` : '当前没有等待中的工具，模型继续思考。';
      this.appendReportItem(rs, now, 'tool', title, detail, note, 'ok', '运行正常', snap.phase);
      return;
    }
    if (type === 'assistant/message') {
      if (!extra.hasToolCall) {
        this.appendReportItem(rs, now, 'milestone', '模型正在收尾', '已生成回复内容，正在整理最终输出。', `已运行 ${formatDuration(snap.elapsedMs)}。`, 'ok', '运行正常', snap.phase);
      }
      return;
    }
    if (type === 'turn/end') {
      const kind = String(extra.kind ?? '');
      const elapsed = formatDuration(now - (Number(p.startedAt) || now));
      const final = kind === 'completed'
        ? { health: 'done', healthText: '已完成', title: '任务完成', detail: `共调用 ${p.toolsStarted} 个工具，完成 ${p.toolsDone} 个，用时 ${elapsed}。`, note: `最后阶段：${this.phaseLabel(p.phase)}` }
        : { health: 'ended', healthText: '未完成', title: '任务未正常完成', detail: `结束原因：${kind || '未知'} · 用时 ${elapsed} · 最后阶段：${this.phaseLabel(p.phase)}。`, note: '建议回到 DSH 查看具体错误或重新发起任务。' };
      this.appendReportItem(rs, now, 'final', final.title, final.detail, final.note, final.health, final.healthText, p.phase);
      rs.active = false;
      rs.final = { ...final, at: now, phase: p.phase, snapshot: snap };
      rs.lastSnapshot = snap;
    }
  }

  updateProgressReport(sessionId, agent, progress, now, modelInfo, currentModel) {
    const intervalSeconds = this.reportIntervalSeconds();
    const modelKey = currentModel ? `${currentModel.provider}::${currentModel.model}` : '';
    const modelLabel = modelInfo?.name ?? currentModel?.model ?? '';
    let rs = sessionId ? this.reportsBySession.get(sessionId) : null;
    if (progress && progress.active) {
      if (!rs || !rs.active) rs = this.ensureActiveReport(sessionId, progress, now, modelKey, modelLabel);
      else {
        if (modelKey) rs.modelKey = modelKey;
        if (modelLabel) rs.modelLabel = modelLabel;
      }
      rs.lastSnapshot = progress;
      const healthInfo = this.healthForSnapshot(progress, now, intervalSeconds);
      if (now - rs.lastReportAt >= intervalSeconds * 1000) {
        this.appendPeriodicReport(rs, progress, now, intervalSeconds, 'periodic');
        rs.lastReportAt = now;
      }
      const live = this.reportLiveText(progress, healthInfo, intervalSeconds);
      return {
        active: true,
        sessionId,
        sessionTitle: this.sessionTitleFor(sessionId, agent),
        modelKey: rs.modelKey,
        modelLabel: rs.modelLabel,
        intervalSeconds,
        updatedAt: now,
        phase: progress.phase,
        phaseLabel: this.phaseLabel(progress.phase),
        step: progress.step,
        turn: progress.turn,
        tool: progress.tool,
        toolCount: progress.toolCount,
        toolElapsedMs: progress.toolElapsedMs,
        toolsStarted: progress.toolsStarted,
        toolsDone: progress.toolsDone,
        value: progress.value,
        startedAt: rs.startedAt,
        elapsedMs: progress.elapsedMs,
        idleMs: healthInfo.idleMs,
        health: healthInfo.health,
        healthText: healthInfo.healthText,
        warnAfterMs: healthInfo.warnAfterMs,
        stallAfterMs: healthInfo.stallAfterMs,
        title: live.title,
        detail: live.detail,
        note: live.note,
        items: rs.items,
      };
    }
    if (rs && rs.active) {
      // 正常结束会由 turn/end 落一条 final；这里兜底处理事件丢失或托管进程中断。
      const final = {
        health: 'ended', healthText: '未完成', title: '任务已停止',
        detail: '未收到 turn/end 完成事件，任务可能被中断或已结束。',
        note: '请回到 DSH 查看会话结果。',
      };
      this.appendReportItem(rs, now, 'final', final.title, final.detail, final.note, final.health, final.healthText, '');
      rs.active = false;
      rs.final = { ...final, at: now, phase: '' };
    }
    const base = { sessionId, modelKey: rs?.modelKey || modelKey, modelLabel: rs?.modelLabel || modelLabel, intervalSeconds, updatedAt: now };
    if (rs && rs.final) {
      return { ...base, active: false, phase: rs.final.phase || 'done', phaseLabel: this.phaseLabel(rs.final.phase), health: rs.final.health, healthText: rs.final.healthText, title: rs.final.title, detail: rs.final.detail, note: rs.final.note || '', elapsedMs: rs.final.snapshot?.elapsedMs ?? rs.lastSnapshot?.elapsedMs ?? 0, idleMs: 0, value: rs.final.health === 'done' ? 100 : Number(rs.final.snapshot?.value) || 0, items: rs.items };
    }
    return {
      ...base, active: false, phase: 'idle', phaseLabel: '空闲', health: 'idle', healthText: '空闲',
      title: '暂无进展汇报', detail: '当前没有正在执行的任务。在 DSH 中开始对话后，这里会显示模型的实时状态与定期汇报。',
      note: '', elapsedMs: 0, idleMs: 0, value: 0, items: rs?.items ?? [],
    };
  }

  forceProgressReport(sessionId, agent, now, currentModel, modelInfo) {
    const progress = this.progressFor(sessionId, agent, now);
    const rs = sessionId ? this.reportsBySession.get(sessionId) : null;
    if (!progress || !progress.active || !rs || !rs.active) return { ok: false, error: '当前没有正在执行的任务。', progressReport: this.updateProgressReport(sessionId, agent, progress, now, modelInfo, currentModel) };
    rs.lastSnapshot = progress;
    const intervalSeconds = this.reportIntervalSeconds();
    this.appendPeriodicReport(rs, progress, now, intervalSeconds, 'manual');
    rs.lastReportAt = now;
    return { ok: true, progressReport: this.updateProgressReport(sessionId, agent, progress, now, modelInfo, currentModel) };
  }

  async sendMessage(rawText, image) {
    const text = String(rawText ?? '').trim();
    if (!text) throw new Error('消息内容不能为空。');
    if (text.length > 8000) throw new Error('消息内容过长（最多 8000 字）。');
    const sessionId = this.pickActiveSessionId();
    if (!sessionId) throw new Error('还没有活动会话，请先在 DSH 中打开或新建一个会话。');
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), 15000);
    try {
      await this.ctx.sessionController.prompt({
        requestId: randomUUID(),
        sessionId,
        mode: 'queue',
        content: [
          { type: 'text', text },
          ...(image ? [{ type: 'image', mediaType: String(image.mediaType), data: String(image.data), name: String(image.name ?? 'screenshot.jpg') }] : []),
        ],
      }, controller.signal);
    } catch (error) {
      throw new Error('消息发送失败：' + (error?.message ?? String(error)));
    } finally {
      clearTimeout(timer);
    }
    this.activeSessionId = sessionId;
    return sessionId;
  }

  async refreshSessions(force = false) {
    if (this.disposed) return this.sessions;
    const now = Date.now();
    if (!force && now - this.sessionsRefreshedAt < SESSION_REFRESH_MS) return this.sessions;
    if (this.sessionsRefresh) return this.sessionsRefresh;
    this.sessionsRefresh = (async () => {
      try {
        const registry = this.ctx.workspaceRegistry ?? this.ctx.get?.('workspaceRegistry');
        const workspaces = registry?.list?.() ?? [];
        const archived = new Set(registry?.archivedSessionIds ?? []);
        const pinned = registry?.pinnedSessionIds ?? [];
        const workspaceBySession = new Map();
        for (const ws of workspaces) {
          for (const id of ws.sessionIds ?? []) {
            const sid = String(id);
            if (!archived.has(sid)) workspaceBySession.set(sid, ws);
          }
        }
        let items = [];
        if (workspaceBySession.size > 0) {
          const result = await this.ctx.sessionController.list({}, AbortSignal.timeout(SESSION_LIST_TIMEOUT_MS));
          items = Array.isArray(result?.items) ? result.items : [];
        }
        const rows = [];
        for (const item of items) {
          const id = String(item?.sessionId ?? item?.id ?? '');
          const ws = workspaceBySession.get(id);
          if (!id || !ws) continue;
          const projected = item.projections?.values?.title;
          const projectedModel = normalizeSelection(item.projections?.values?.modelSelection?.next ?? item.projections?.values?.modelSelection?.lastUsed);
          const live = this.ctx.agents?.get?.(id);
          const liveTitle = live ? sessionTitleOf(live) : '';
          const liveModel = normalizeSelection(live?.model?.current?.());
          let selection = liveModel ?? projectedModel;
          const override = this.sessionModelOverrides.get(id);
          if (override) {
            if (selection && selection.provider === override.provider && selection.model === override.model) {
              this.sessionModelOverrides.delete(id);
            } else if (Date.now() <= override.at + 8000) {
              // 切换模型后会话列表投影可能晚几百毫秒才刷新；短时间内以刚确认的选择为准。
              selection = normalizeSelection(override);
            } else {
              this.sessionModelOverrides.delete(id);
            }
          }
          if (selection) this.sessionModels.set(id, selection);
          else this.sessionModels.delete(id);
          const title = truncate(
            (typeof projected === 'string' && projected.trim()) ||
            (liveTitle && liveTitle !== '未命名会话' ? liveTitle : '') ||
            '未命名会话',
            64,
          );
          rows.push({
            id,
            title,
            workspaceId: ws.id,
            workspaceTitle: ws.title,
            updatedAt: Number(item.updatedAt) || 0,
            running: Boolean(item.running),
            live: Boolean(live),
            pinned: pinned.includes(id),
          });
        }
        const pinIndex = (id) => {
          const index = pinned.indexOf(id);
          return index === -1 ? Number.MAX_SAFE_INTEGER : index;
        };
        rows.sort((a, b) => pinIndex(a.id) - pinIndex(b.id) || b.updatedAt - a.updatedAt || a.title.localeCompare(b.title, 'zh-CN'));
        this.sessions = rows;
        if (!this.activeSessionId) {
          const preferred = rows.find((row) => row.pinned && row.running)
            || rows.find((row) => row.pinned)
            || rows.find((row) => row.running)
            || rows[0];
          if (preferred) this.activeSessionId = preferred.id;
        }
        this.sessionsRefreshedAt = Date.now();
        return this.sessions;
      } catch (error) {
        this.log('refresh sessions failed', error);
        this.sessionsRefreshedAt = Date.now();
        return this.sessions;
      } finally {
        this.sessionsRefresh = null;
      }
    })();
    return this.sessionsRefresh;
  }

  async refreshModels(force = false) {
    if (this.disposed) return this.models;
    const now = Date.now();
    if (!force && now - this.modelsRefreshedAt < MODEL_CATALOG_TTL_MS) return this.models;
    if (this.modelsRefresh) return this.modelsRefresh;
    this.modelsRefresh = (async () => {
      try {
        const controller = this.ctx.modelController ?? this.ctx.get?.('modelController');
        if (typeof controller?.catalog !== 'function') return this.models;
        const catalog = await Promise.race([
          controller.catalog(),
          sleep(MODEL_CATALOG_TIMEOUT_MS).then(() => { throw new Error('模型目录读取超时'); }),
        ]);
        if (!this.modelMetadataLoaded) {
          this.bundledModelMetadata = loadBundledModelMetadata();
          this.modelMetadata = new Map(this.bundledModelMetadata);
          this.modelMetadataLoaded = true;
        }
        await this.refreshModelMetadata(force);
        const seen = new Set();
        const next = [];
        for (const group of Array.isArray(catalog?.groups) ? catalog.groups : []) {
          const provider = String(group?.id ?? '').trim();
          if (!provider) continue;
          const providerName = String(group?.name ?? provider).trim() || provider;
          for (const model of Array.isArray(group?.models) ? group.models : []) {
            const id = String(model?.id ?? '').trim();
            if (!id) continue;
            const key = `${provider}::${id}`;
            if (seen.has(key)) continue;
            seen.add(key);
            const name = String(model?.name ?? id).trim() || id;
            next.push({
              key,
              provider,
              providerName,
              id,
              name,
              label: name,
              ...modelMetaLabels(findModelMetadata(this.modelMetadata, id)),
            });
          }
        }
        const nameCounts = new Map();
        for (const entry of next) nameCounts.set(entry.name, (nameCounts.get(entry.name) ?? 0) + 1);
        for (const entry of next) {
          if (nameCounts.get(entry.name) > 1 && entry.providerName) entry.label = `${entry.name} · ${entry.providerName}`;
        }
        const signature = JSON.stringify(next);
        if (signature !== this.modelsSignature) {
          this.models = next;
          this.modelsSignature = signature;
        }
        this.defaultModel = normalizeSelection(catalog?.default);
        this.modelsRefreshedAt = Date.now();
        return this.models;
      } catch (error) {
        this.log('refresh model catalog failed', error);
        this.modelsRefreshedAt = Date.now();
        return this.models;
      } finally {
        this.modelsRefresh = null;
      }
    })();
    return this.modelsRefresh;
  }

  async refreshModelMetadata(force = false) {
    if (this.disposed) return this.modelMetadata;
    if (!this.modelMetadataLoaded) {
      this.bundledModelMetadata = loadBundledModelMetadata();
      this.modelMetadata = new Map(this.bundledModelMetadata);
      this.modelMetadataLoaded = true;
    }
    const now = Date.now();
    if (!force && this.modelMetadataRefreshedAt > 0 && now - this.modelMetadataRefreshedAt < MODEL_METADATA_TTL_MS) return this.modelMetadata;
    if (this.modelMetadataRefresh) return this.modelMetadataRefresh;
    this.modelMetadataRefresh = (async () => {
      try {
        const urls = this.readSourceUrls();
        let base = new Map();
        if (!urls.price || !urls.score) {
          try {
            const live = await this.fetchMetadata(MODEL_METADATA_URL);
            base = new Map(this.bundledModelMetadata);
            for (const [id, meta] of live) base.set(id, meta);
            this.modelMetadataSource = 'live';
          } catch (error) {
            base = new Map(this.bundledModelMetadata);
            this.modelMetadataSource = 'bundled';
            this.log('refresh model metadata failed; using bundled metadata', error);
          }
        }
        for (const field of ['price', 'score']) {
          const url = urls[field];
          if (!url) { this.sourceStatus[field] = null; continue; }
          let data = this.customSourceCache.get(url);
          try {
            const fresh = await this.fetchMetadata(url);
            const count = [...fresh.values()].filter((meta) => meta[field]).length;
            if (!count) throw new Error(`没有读到任何${field === 'price' ? '价格' : '评分'}数据，请检查 JSON 格式`);
            data = fresh;
            this.customSourceCache.set(url, data);
            this.sourceStatus[field] = { ok: true, count };
          } catch (error) {
            this.sourceStatus[field] = { ok: false, error: error?.message ?? String(error) };
            this.log(`refresh custom ${field} source failed`, error);
          }
          mergeSourceField(base, data, field);
        }
        this.modelMetadata = base;
        if (urls.price || urls.score) this.modelMetadataSource = 'custom';
      } finally {
        this.modelMetadataRefreshedAt = Date.now();
        this.modelMetadataRefresh = null;
      }
      return this.modelMetadata;
    })();
    return this.modelMetadataRefresh;
  }

  async fetchMetadata(url) {
    // cordis 的 ctx 访问未注入的属性会直接抛错（cannot get property "fetch" without inject），不能只做类型判断。
    let fetchImpl = globalThis.fetch;
    try {
      if (typeof this.ctx?.fetch === 'function') fetchImpl = this.ctx.fetch;
    } catch { /* 宿主没有提供 ctx.fetch */ }
    const controller = new AbortController();
    const custom = url !== MODEL_METADATA_URL;
    const timer = setTimeout(() => controller.abort(), custom ? CUSTOM_SOURCE_TIMEOUT_MS : MODEL_METADATA_TIMEOUT_MS);
    const get = async (target) => {
      const response = await fetchImpl(target, { headers: { accept: 'application/json, text/html', 'user-agent': 'dsh-float-widget' }, signal: controller.signal });
      if (!response?.ok) throw new Error(`HTTP ${response?.status ?? 'error'}`);
      if (typeof response.text !== 'function') return response.json();
      const text = await response.text();
      try { return JSON.parse(text); } catch { return text; }
    };
    try {
      const host = new URL(url).hostname.replace(/^www\./, '');
      let data;
      if (host === 'price.ailatest.org') {
        const origin = new URL(url).origin;
        const [prices, arena] = await Promise.all([get(`${origin}/api/models`), get(`${origin}/api/arena-all`)]);
        data = parseAiLatest(prices, arena);
      } else {
        const body = await get(host === 'apiprice.app' ? 'https://apiprice.app/data/prices.json' : url);
        if (typeof body === 'string') data = parseHtmlTables(body);
        else data = Array.isArray(body?.prices) ? parseApiPrice(body) : normalizeModelMetadata(body);
      }
      if (data.size === 0) throw new Error('没有识别出数据：需要 JSON，或带“模型 / 输入 / 输出”表头的网页表格');
      return data;
    } finally {
      clearTimeout(timer);
    }
  }

  readSourceUrls() {
    const data = this.readSettings();
    const read = (value) => { try { return normalizeSourceUrl(value); } catch { return ''; } };
    return { price: read(data.priceSourceUrl), score: read(data.scoreSourceUrl) };
  }

  sourcesPayload() {
    return { ok: true, defaultUrl: MODEL_METADATA_URL, urls: this.readSourceUrls(), status: this.sourceStatus };
  }

  async saveSources(body) {
    // 两个链接都校验通过后才落盘。
    this.saveSettings({ priceSourceUrl: normalizeSourceUrl(body?.priceUrl), scoreSourceUrl: normalizeSourceUrl(body?.scoreUrl) });
    await this.modelMetadataRefresh;
    await this.refreshModelMetadata(true);
    this.modelsRefreshedAt = 0; // 小窗下一次轮询即重建模型列表
    return this.sourcesPayload();
  }

  modelMetadataPayload() {
    const prefs = preferences(this.readSettings());
    const models = [];
    for (const [id, metadata] of this.modelMetadata) {
      models.push({ id, ...modelMetaLabels(metadata, prefs) });
    }
    return {
      ok: true,
      missing: modelMetaLabels(null, prefs).metaText,
      source: this.modelMetadataSource,
      updatedAt: this.modelMetadataRefreshedAt,
      models,
    };
  }

  currentSelectionFor(sessionId) {
    if (!sessionId) return null;
    const recorded = this.sessionModels.get(sessionId);
    if (recorded) return recorded;
    const live = normalizeSelection(this.ctx.agents?.get?.(sessionId)?.model?.current?.());
    if (live) {
      this.sessionModels.set(sessionId, live);
      return live;
    }
    return this.defaultModel;
  }

  async selectModel(rawProvider, rawModel) {
    const provider = String(rawProvider ?? '').trim();
    const model = String(rawModel ?? '').trim();
    if (!provider || !model) throw new Error('请选择一个模型。');
    if (this.models.length === 0) await this.refreshModels(true);
    if (!this.models.some((choice) => choice.provider === provider && choice.id === model)) {
      throw new Error('该模型不在当前可用模型列表中。');
    }
    const sessionId = this.pickActiveSessionId();
    if (!sessionId) throw new Error('还没有活动会话，请先在 DSH 中打开或新建一个会话。');
    let result;
    try {
      result = await this.ctx.sessionController.selectModel({ sessionId, provider, model });
    } catch (error) {
      throw new Error('切换模型失败：' + (error?.message ?? String(error)));
    }
    const selected = normalizeSelection(result?.selected) ?? { provider, model };
    this.sessionModels.set(sessionId, selected);
    this.sessionModelOverrides.set(sessionId, { ...selected, at: Date.now() });
    this.sessionsRefreshedAt = 0;
    if (sessionId) this.activeSessionId = sessionId;
    return { sessionId, selected };
  }

  async selectSession(rawId) {
    const id = String(rawId ?? '').trim();
    if (!id) throw new Error('请选择一个会话。');
    await this.refreshSessions(true);
    if (!this.sessions.some((item) => item.id === id)) {
      throw new Error('该会话不在当前工作区中或已归档。');
    }
    this.activeSessionId = id;
    this.sessionsRefreshedAt = 0;
    await this.loadHistory(id, true);
    return id;
  }

  async loadHistory(sessionId, force = false) {
    if (!sessionId || this.disposed) return;
    if (!force && this.historyLoaded.has(sessionId)) return;
    const controller = this.ctx.sessionController;
    if (typeof controller?.events !== 'function') return;
    try {
      const page = await controller.events({
        address: { kind: 'session', sessionId },
        maxMessages: MAX_TRANSCRIPT,
      }, AbortSignal.timeout(SESSION_LIST_TIMEOUT_MS));
      const loaded = [];
      for (const record of Array.isArray(page?.records) ? page.records : []) {
        if (!record || record.type !== 'event' || !record.event) continue;
        const { type, data } = record.event;
        if (!data) continue;
        let role = null;
        let text = '';
        if (type === 'user/message') {
          const visible = contentText(data.content);
          if (visible && !isSystemUserText(visible)) { role = 'user'; text = visible; }
        }
        else if (type === 'assistant/message') { role = 'assistant'; text = contentText(data.message?.content ?? data.content); }
        if (role && text) loaded.push({ role, text: truncate(text, 4000) });
      }
      if (loaded.length) {
        // 历史页覆盖了持久化消息；用它刷新本地缓存，让切到旧会话时也能看到之前的对话。
        this.transcripts.set(sessionId, loaded.slice(-MAX_TRANSCRIPT));
      }
      this.historyLoaded.add(sessionId);
    } catch (error) {
      this.log(`读取会话 ${String(sessionId).slice(0, 8)} 历史失败`, error);
    }
  }

  sessionTitleFor(sessionId, agent) {
    const meta = this.sessions.find((item) => item.id === sessionId);
    if (meta?.title) return truncate(meta.title, 40);
    const live = agent ?? this.ctx.agents?.get?.(sessionId);
    if (live) return sessionTitleOf(live);
    return String(sessionId ?? '').slice(0, 8);
  }

  // ---------- 许可 / 提问拦截 ----------
  makeEntry(kind, agent, request) {
    const id = randomUUID();
    const sessionId = agent?.session?.id ?? agent?.id ?? '';
    const entry = {
      id, kind, createdAt: Date.now(), sessionId,
      sessionTitle: sessionTitleOf(agent),
      cleanup: () => {},
      resolve: () => {}, reject: () => {}, next: async () => { throw new Error('no next handler'); },
    };
    if (kind === 'approval') {
      entry.toolName = String(request.toolName ?? '未知工具');
      if (typeof request.callId === 'string') entry.callId = request.callId;
      if (typeof request.reason === 'string') entry.reason = truncate(request.reason, 800);
      const dr = request.displayReason;
      if (dr && typeof dr === 'object') {
        entry.displayReason = {};
        for (const [lang, value] of Object.entries(dr)) {
          if (typeof value === 'string' && value.trim()) entry.displayReason[lang] = truncate(value, 800);
        }
      }
    } else {
      entry.questions = sanitizeQuestions(request.questions);
    }
    return entry;
  }

  async onApproval(request, next) {
    if (this.disposed || !request?.agent || this.readSettings().takeOverRequests !== true) return next();
    const ready = await this.ensureWidget(true);
    if (!ready || this.disposed || this.readSettings().takeOverRequests !== true) return next();
    this.setActiveFromAgent(request.agent);
    if (request.signal?.aborted) return 'cancelled';
    return await new Promise((resolve, reject) => {
      const entry = this.makeEntry('approval', request.agent, request);
      entry.resolve = resolve;
      entry.reject = reject;
      entry.next = next;
      this.pending.set(entry.id, entry);
      if (request.signal) {
        const onAbort = () => {
          if (this.pending.delete(entry.id)) {
            try { entry.cleanup?.(); } catch { /* ignore */ }
            resolve('cancelled');
          }
        };
        request.signal.addEventListener('abort', onAbort, { once: true });
        entry.cleanup = () => { try { request.signal.removeEventListener('abort', onAbort); } catch { /* ignore */ } };
      }
    });
  }

  async onQuestion(request, next) {
    if (this.disposed || !request?.agent || this.readSettings().takeOverRequests !== true) return next();
    const questions = sanitizeQuestions(request.questions);
    if (questions.length === 0) return next();
    const ready = await this.ensureWidget(true);
    if (!ready || this.disposed || this.readSettings().takeOverRequests !== true) return next();
    this.setActiveFromAgent(request.agent);
    if (request.signal?.aborted) throw request.signal.reason ?? new Error('aborted');
    return await new Promise((resolve, reject) => {
      const entry = this.makeEntry('question', request.agent, request);
      entry.resolve = resolve;
      entry.reject = reject;
      entry.next = next;
      this.pending.set(entry.id, entry);
      if (request.signal) {
        const onAbort = () => {
          if (this.pending.delete(entry.id)) {
            try { entry.cleanup?.(); } catch { /* ignore */ }
            reject(request.signal.reason ?? new Error('aborted'));
          }
        };
        request.signal.addEventListener('abort', onAbort, { once: true });
        entry.cleanup = () => { try { request.signal.removeEventListener('abort', onAbort); } catch { /* ignore */ } };
      }
    });
  }

  settleApproval(id, outcome) {
    const entry = this.pending.get(id);
    if (!entry || entry.kind !== 'approval') return false;
    this.pending.delete(id);
    try { entry.cleanup?.(); } catch { /* ignore */ }
    entry.resolve(outcome);
    return true;
  }

  settleQuestion(id, answers) {
    const entry = this.pending.get(id);
    if (!entry || entry.kind !== 'question') return false;
    this.pending.delete(id);
    try { entry.cleanup?.(); } catch { /* ignore */ }
    entry.resolve({ answers });
    return true;
  }

  delegateAll() {
    for (const entry of [...this.pending.values()]) {
      try { this.delegateEntry(entry); } catch (error) { this.log('delegate failed', error); }
    }
  }

  delegateEntry(entry) {
    if (this.pending.get(entry.id) !== entry) return;
    this.pending.delete(entry.id);
    try { entry.cleanup?.(); } catch { /* ignore */ }
    // 先调用下游，再确认转交。不能等待用户在主界面的最终决定才响应 HTTP。
    try { Promise.resolve(entry.next()).then(entry.resolve, entry.reject); }
    catch (error) { entry.reject(error); throw error; }
  }

  // ---------- HTTP 桥接 ----------
  // DSH 0.4 exposes passive execution state through sessionController.state().
  // Keep the old agent.status read only as a fallback for older hosts / partial mocks.
  async readSessionState(sessionId, agent) {
    if (!sessionId) {
      return { active: false, running: null, queued: 0, pendingInput: [], source: 'none' };
    }
    const controller = this.ctx.sessionController;
    if (typeof controller?.state === 'function') {
      let timer;
      try {
        const read = controller.state({ sessionId }, AbortSignal.timeout(1200));
        // A misbehaving/older host bridge must never hold up the /state polling loop.
        const value = await new Promise((resolve, reject) => {
          timer = setTimeout(() => reject(new Error('会话状态读取超时')), 1600);
          Promise.resolve(read).then(resolve, reject);
        });
        if (!value || typeof value.running !== 'boolean') {
          throw new Error('sessionController.state 返回了无效状态');
        }
        return {
          active: value.active === true,
          running: value.running ? 'running' : 'idle',
          queued: Array.isArray(value.queue) ? value.queue.length : 0,
          pendingInput: Array.isArray(value.pendingInput) ? value.pendingInput.map(String) : [],
          source: 'sessionController.state',
        };
      } catch (error) {
        this.log('read session state failed; falling back to agent.status', error);
      } finally {
        clearTimeout(timer);
      }
    }
    if (!agent) return { active: false, running: null, queued: 0, pendingInput: [], source: 'none' };
    return {
      active: true,
      running: String(agent.status ?? ''),
      queued: 0,
      pendingInput: [],
      source: 'agent.status',
    };
  }

  async buildState() {
    const activeId = this.pickActiveSessionId();
    if (activeId) this.activeSessionId = activeId;
    const agent = activeId ? this.ctx.agents?.get?.(activeId) : null;
    const sessionState = await this.readSessionState(activeId, agent);
    const now = Date.now();
    const currentModel = this.currentSelectionFor(activeId);
    const modelInfo = currentModel ? this.models.find((choice) => choice.provider === currentModel.provider && choice.id === currentModel.model) : null;
    const settings = this.readSettings();
    const prefs = preferences(settings);
    const models = prefs.showScore && prefs.showPrice ? this.models : this.models.map(choice => ({
      ...choice, ...modelMetaLabels(choice, prefs),
    }));
    const modelLabels = modelInfo ? modelMetaLabels(findModelMetadata(this.modelMetadata, modelInfo.id), prefs) : null;
    const progress = this.progressFor(activeId, agent, now);
    const progressReport = this.updateProgressReport(activeId, agent, progress, now, modelInfo, currentModel);
    const messages = activeId ? [...(this.transcripts.get(activeId) ?? [])].slice(-14) : [];
    const first = this.pending.values().next().value;
    let pending = null;
    if (first) {
      pending = { id: first.id, kind: first.kind, createdAt: first.createdAt, sessionId: first.sessionId, sessionTitle: first.sessionTitle };
      if (first.kind === 'approval') {
        pending.toolName = first.toolName;
        if (first.callId) pending.callId = first.callId;
        if (first.reason) pending.reason = first.reason;
        if (first.displayReason) pending.displayReason = first.displayReason;
      } else {
        pending.questions = first.questions;
      }
    }
    return {
      ok: true,
      now,
      activeSession: activeId ? { id: activeId, title: this.sessionTitleFor(activeId, agent) } : null,
      running: sessionState.running,
      sessionState,
      progress,
      progressReport,
      pending,
      pendingCount: this.pending.size,
      messages,
      sessions: this.sessions,
      models,
      model: currentModel ? {
        key: `${currentModel.provider}::${currentModel.model}`,
        provider: currentModel.provider,
        model: currentModel.model,
        name: modelInfo?.name ?? currentModel.model,
        label: modelInfo?.label ?? `${currentModel.provider} · ${currentModel.model}`,
        metaText: modelLabels?.metaText ?? '',
        detailText: modelLabels?.detailText ?? '',
      } : null,
      command: this.lastCommand,
      settings,
    };
  }

  status() {
    const activeId = this.pickActiveSessionId();
    const agent = activeId ? this.ctx.agents?.get?.(activeId) : null;
    const now = Date.now();
    const progress = this.progressFor(activeId, agent, now);
    const currentModel = this.currentSelectionFor(activeId);
    const modelInfo = currentModel ? this.models.find((choice) => choice.provider === currentModel.provider && choice.id === currentModel.model) : null;
    return {
      ok: true,
      running: this.widgetAlive(),
      preferences: preferences(this.readSettings()),
      resident: this.readResident(),
      pending: this.pending.size,
      activeSession: activeId ? { id: activeId, title: this.sessionTitleFor(activeId, agent) } : null,
      progress,
      progressReport: this.updateProgressReport(activeId, agent, progress, now, modelInfo, currentModel),
    };
  }

  async performAction(rawAction, agent) {
    const action = String(rawAction ?? '');
    if (agent) this.setActiveFromAgent(agent);
      if (action === 'show') {
        const ok = await this.ensureWidget(true);
        const text = ok ? '悬浮窗已打开，可直接在小窗里对话。' : '悬浮窗启动失败，请确认插件 bin 目录下的 DshFloatWidget.exe 存在。';
        return { ok, action, text, ...(ok ? {} : { error: text }), status: this.status() };
    }
    if (action === 'hide') {
      const running = this.widgetAlive();
      this.delegateAll();
      if (running) this.command('hide');
      return { ok: true, action, text: running ? '悬浮窗已隐藏。' : '悬浮窗当前未运行。', status: this.status() };
    }
    if (action === 'quit') {
      const running = this.widgetAlive();
      this.delegateAll();
      if (running) this.command('quit');
      return { ok: true, action, text: running ? '悬浮窗已退出。' : '悬浮窗当前未运行。', status: this.status() };
    }
    if (action === 'status') {
      const s = this.status();
      const active = s.activeSession ? `${s.activeSession.title}（${s.activeSession.id}）` : '无';
      const text = `悬浮窗：${s.running ? '运行中' : '未运行'}；常驻：${s.resident ? '开' : '关'}；待处理请求：${s.pending}；当前会话：${active}。`;
      return { ok: true, action, text, status: s };
    }
      return { ok: false, action, text: '未知操作，仅支持 show / hide / quit / status。', error: '未知操作，仅支持 show / hide / quit / status。', status: this.status() };
  }

  async handleHttp(req, res) {
    const url = new URL(req.url ?? '/', 'http://127.0.0.1');
    const headerToken = req.headers['x-float-token'];
    if (typeof headerToken !== 'string' || headerToken.length !== this.token.length || headerToken !== this.token) {
      writeJson(res, 401, { ok: false, error: 'unauthorized' });
      return;
    }
    // 只把悬浮窗自己的请求当作心跳；Web 面板/脚本查询状态不能把"已退出"误报成"运行中"。
    if (req.headers['x-float-client'] === 'widget') this.lastWidgetSeen = Date.now();
    if (req.method === 'GET' && url.pathname === '/state') {
      await Promise.all([this.refreshSessions(), this.refreshModels()]);
      const activeId = this.pickActiveSessionId();
      if (activeId) {
        this.activeSessionId = activeId;
        await this.loadHistory(activeId);
      }
      writeJson(res, 200, await this.buildState());
      return;
    }
    if (req.method !== 'POST') { writeJson(res, 405, { ok: false, error: 'method not allowed' }); return; }
    let body;
    try { body = await readBody(req, url.pathname === '/send' ? MAX_SEND_BODY : MAX_BODY); }
    catch (error) { writeJson(res, 400, { ok: false, error: error?.message ?? 'bad request' }); return; }
    if (url.pathname === '/settings') {
      // 悬浮窗进程运行在 DSH 沙箱内，未必能直接写 %LOCALAPPDATA%；设置统一交给 Host 落盘。
      writeJson(res, 200, { ok: true, settings: this.saveSettings(body) });
      return;
    }
    if (url.pathname === '/report-now') {
      const activeId = this.pickActiveSessionId();
      const agent = activeId ? this.ctx.agents?.get?.(activeId) : null;
      const currentModel = activeId ? this.currentSelectionFor(activeId) : null;
      const modelInfo = currentModel ? this.models.find((choice) => choice.provider === currentModel.provider && choice.id === currentModel.model) : null;
      const result = this.forceProgressReport(activeId, agent, Date.now(), currentModel, modelInfo);
      writeJson(res, 200, result);
      return;
    }
    if (url.pathname === '/background') {
      // 用户在小窗里选择图片 -> Host 校验并复制到自己的数据目录，小窗重启/原文件移动后仍可用。
      try {
        if (body?.clear === true) {
          removeBackgroundFiles();
          this.saveSettings({ backgroundImage: '' });
          writeJson(res, 200, { ok: true, backgroundImage: '' });
          return;
        }
        const source = path.resolve(String(body?.path ?? ''));
        const ext = path.extname(source).toLowerCase();
        if (!BACKGROUND_EXTS.has(ext)) throw new Error('仅支持 PNG、JPG、BMP、GIF 图片');
        let stat;
        try { stat = fs.statSync(source); } catch { throw new Error('找不到所选图片文件'); }
        if (!stat.isFile()) throw new Error('所选路径不是图片文件');
        if (stat.size <= 0 || stat.size > BACKGROUND_MAX_BYTES) throw new Error('图片大小需在 10 MB 以内');
        if (!imageSignatureMatches(source, ext)) throw new Error('图片文件损坏或格式不受支持');
        removeBackgroundFiles();
        fs.mkdirSync(DATA_DIR, { recursive: true });
        const dest = path.join(DATA_DIR, 'background' + ext);
        fs.copyFileSync(source, dest);
        this.saveSettings({ backgroundImage: dest });
        writeJson(res, 200, { ok: true, backgroundImage: dest });
      } catch (error) {
        writeJson(res, 400, { ok: false, error: error?.message ?? String(error) });
      }
      return;
    }
    if (url.pathname === '/send') {
      try {
        const sessionId = await this.sendMessage(body?.text, body?.image);
        writeJson(res, 200, { ok: true, sessionId });
      } catch (error) {
        writeJson(res, 400, { ok: false, error: error?.message ?? String(error) });
      }
      return;
    }
    if (url.pathname === '/select-session') {
      try {
        const sessionId = await this.selectSession(body?.sessionId);
        writeJson(res, 200, { ok: true, sessionId, state: await this.buildState() });
      } catch (error) {
        writeJson(res, 400, { ok: false, error: error?.message ?? String(error) });
      }
      return;
    }
    if (url.pathname === '/select-model') {
      try {
        const { sessionId, selected } = await this.selectModel(body?.provider, body?.model);
        writeJson(res, 200, { ok: true, sessionId, selected, state: await this.buildState() });
      } catch (error) {
        writeJson(res, 400, { ok: false, error: error?.message ?? String(error) });
      }
      return;
    }
    if (url.pathname === '/approval') {
      const outcomes = new Set(['allowed-once', 'rejected', 'cancelled']);
      const outcome = String(body?.outcome ?? '');
      if (!outcomes.has(outcome)) { writeJson(res, 400, { ok: false, error: 'invalid outcome' }); return; }
      const ok = this.settleApproval(String(body?.id ?? ''), outcome);
      writeJson(res, ok ? 200 : 404, ok ? { ok: true } : { ok: false, error: 'pending approval not found' });
      return;
    }
    if (url.pathname === '/answer') {
      const id = String(body?.id ?? '');
      const entry = this.pending.get(id);
      if (!entry || entry.kind !== 'question') { writeJson(res, 404, { ok: false, error: 'pending question not found' }); return; }
      if (!Array.isArray(body?.answers)) { writeJson(res, 400, { ok: false, error: 'answers must be an array' }); return; }
      const normalized = [];
      for (const question of entry.questions) {
        const found = body.answers.find((a) => a && String(a.id) === question.id);
        if (!found) { writeJson(res, 400, { ok: false, error: `missing answer for question ${question.id}` }); return; }
        const selected = Array.isArray(found.selected) ? found.selected.filter((x) => typeof x === 'string').map(String) : [];
        const answer = { id: question.id, selected };
        if (typeof found.custom === 'string' && found.custom.length > 0) answer.custom = found.custom;
        normalized.push(answer);
      }
      const ok = this.settleQuestion(id, normalized);
      writeJson(res, ok ? 200 : 404, ok ? { ok: true } : { ok: false, error: 'pending question not found' });
      return;
    }
    if (url.pathname === '/delegate') {
      const entry = this.pending.get(String(body?.id ?? ''));
      if (!entry) { writeJson(res, 404, { ok: false, error: 'pending request not found' }); return; }
      try { this.delegateEntry(entry); }
      catch (error) { this.log('delegate failed', error); writeJson(res, 500, { ok: false, error: 'DSH 转交失败' }); return; }
      writeJson(res, 200, { ok: true, remaining: this.pending.size, sessionTitle: entry.sessionTitle, sessionId: entry.sessionId, hostPid: process.pid, parentPid: process.ppid });
      return;
    }
    writeJson(res, 404, { ok: false, error: 'not found' });
  }
}

function makeTool(ctx, runtime) {
  return {
    name: 'float_widget',
    description:
      '控制 DSH 桌面悬浮小窗。审批与提问默认由 DSH 处理，开启接管后才自动弹出小窗。action: show=打开/展开悬浮窗；hide=隐藏到托盘（常驻开启时）；quit=退出悬浮窗进程；status=查看悬浮窗状态。用户说“打开/显示悬浮窗”“收起/隐藏悬浮窗”“关闭悬浮窗”时调用。',
    parameters: {
      type: 'object',
      properties: {
        action: {
          type: 'string',
          enum: ['show', 'hide', 'quit', 'status'],
          description: 'show 打开并展开悬浮窗；hide 隐藏到托盘；quit 退出悬浮窗；status 查询运行状态。',
        },
      },
      required: ['action'],
      additionalProperties: false,
    },
    output: {
      schema: { type: 'object' },
      render(_args, value) {
        return [{ type: 'text', text: String(value?.text ?? '') }];
      },
    },
    async execute(args = {}, exec = {}) {
      return runtime.performAction(args.action, exec?.agent);
    },
  };
}

function jsonResponse(status, body) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json; charset=utf-8', 'cache-control': 'no-store' },
  });
}

export function apply(ctx) {
  const runtime = new FloatRuntime(ctx);
  ctx.effect(() => {
    const disposeTool = ctx.tools.register(makeTool(ctx, runtime));
    const disposeApproval = ctx.on('approval/request', (request, next) => runtime.onApproval(request, next), { prepend: true, global: true });
    const disposeQuestion = ctx.on('user-questions/request', (request, next) => runtime.onQuestion(request, next), { prepend: true, global: true });
    const disposeEvents = ctx.on('session/event', (session, event) => runtime.onSessionEvent(session, event), { global: true });
    runtime.start();
    return () => {
      try { disposeEvents(); } catch { /* ignore */ }
      try { disposeApproval(); } catch { /* ignore */ }
      try { disposeQuestion(); } catch { /* ignore */ }
      try { disposeTool?.(); } catch { /* ignore */ }
      runtime.dispose();
    };
  });

  ctx.inject(['webServer'], (webCtx) => {
    webCtx.effect(() => {
      const statusRoute = {
        kind: 'exact',
        path: '/api/float-widget/status',
        auth: 'required',
        resource: async (request) => {
          if (request.method !== 'GET') return jsonResponse(405, { ok: false, error: '仅支持 GET 请求。' });
          return jsonResponse(200, runtime.status());
        },
      };
        const actionRoute = {
          kind: 'exact',
          path: '/api/float-widget/action',
          auth: 'required',
          // WebServer reserves `resource` for GET/HEAD (POST gets a bare 405 before
          // the function runs). The sidebar button POSTs, so own the Node response.
          handler: async (req, res) => {
            if (req.method !== 'POST') {
              res.writeHead(405, { 'content-type': 'application/json; charset=utf-8', 'cache-control': 'no-store', allow: 'POST' });
              res.end(JSON.stringify({ ok: false, error: '仅支持 POST 请求。' }));
              return;
            }
            let body;
            try { body = await readBody(req); }
            catch (error) {
              const message = error?.message || '请求体不是有效的 JSON。';
              writeJson(res, message === '请求体过大' ? 413 : 400, { ok: false, error: message });
              return;
            }
            const action = String(body?.action ?? '');
            if (action === 'preferences') {
              const patch = {};
              for (const key of ['takeOverRequests', 'showScore', 'showPrice']) {
                if (typeof body[key] === 'boolean') patch[key] = body[key];
              }
              if (!Object.keys(patch).length) return writeJson(res, 400, { ok: false, error: '没有有效的开关设置' });
              runtime.saveSettings(patch);
              const status = runtime.status();
              if (Object.keys(patch).some(key => status.preferences[key] !== patch[key])) {
                return writeJson(res, 500, { ok: false, error: '偏好设置未保存，请检查目录权限。' });
              }
              return writeJson(res, 200, { ok: true, status });
            }
            if (!['show', 'hide', 'quit', 'status'].includes(action)) {
              writeJson(res, 400, { ok: false, error: '未知操作，仅支持 show / hide / quit / status。' });
              return;
            }
            try {
              writeJson(res, 200, await runtime.performAction(action));
            } catch (error) {
              runtime.log('sidebar action failed', error);
              if (!res.headersSent) writeJson(res, 500, { ok: false, error: `悬浮窗操作失败：${error?.message || String(error)}` });
              else if (!res.writableEnded) res.end();
            }
          },
        };
      const modelsRoute = {
        kind: 'exact',
        path: '/api/float-widget/models',
        auth: 'required',
        resource: async (request) => {
          if (request.method !== 'GET' && request.method !== 'HEAD') return jsonResponse(405, { ok: false, error: '仅支持 GET 请求。' });
          await runtime.refreshModelMetadata(false);
          return jsonResponse(200, runtime.modelMetadataPayload());
        },
      };
      const sourcesRoute = {
        kind: 'exact',
        path: '/api/float-widget/sources',
        auth: 'required',
        // GET 与 POST 同一路径，所以和 action 路由一样自行处理响应。
        handler: async (req, res) => {
          try {
            if (req.method === 'GET') {
              await runtime.refreshModelMetadata(false);
              writeJson(res, 200, runtime.sourcesPayload());
            } else if (req.method === 'POST') {
              writeJson(res, 200, await runtime.saveSources(await readBody(req)));
            } else {
              writeJson(res, 405, { ok: false, error: '仅支持 GET 和 POST 请求。' });
            }
          } catch (error) {
            writeJson(res, 400, { ok: false, error: error?.message ?? String(error) });
          }
        },
      };
      const disposeStatus = webCtx.webServer.register(statusRoute);
      let disposeAction;
      let disposeModels;
      let disposeSources;
      try {
        disposeAction = webCtx.webServer.register(actionRoute);
        disposeModels = webCtx.webServer.register(modelsRoute);
        disposeSources = webCtx.webServer.register(sourcesRoute);
      } catch (error) {
        try { disposeModels?.(); } catch { /* ignore */ }
        try { disposeAction?.(); } catch { /* ignore */ }
        disposeStatus();
        throw error;
      }
      return () => {
        try { disposeSources(); } catch { /* ignore */ }
        try { disposeModels(); } finally { try { disposeAction(); } finally { disposeStatus(); } }
      };
    });
  });
}
// refreshed model labels
