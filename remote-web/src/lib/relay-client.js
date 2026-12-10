// 원본: ssamflow-relay/client/relay-client.js 965151a (수정하지 말고 원본과 같이 유지)
// SsamFlow 공용 중계 서버 클라이언트.
// 각 앱 저장소에 이 파일을 복사해서 쓴다(socket.io-client 4.x 필요).
//
// 중계는 두 곳이다.
// - 주 중계(primary): 오라클 VM의 Socket.IO 서버. 앱 주소의 /__relay(relayUrlFor()).
// - 예비 중계(fallback): SsamFlow 게이트웨이의 Durable Object. 앱 주소의 /__relay2(fallbackUrlFor()). 작은 JSON-WebSocket 규약.
// 주 중계에 붙지 못하면 예비 중계로 넘어가고, 주 중계가 돌아오면 안정된 뒤 되돌아온다.
// 교사(host)는 기본으로 두 곳에 함께 붙어(dual) 학생이 어느 쪽에 있든 만나고, 방 상태도 두 곳에 함께 쓴다.
import { io } from 'socket.io-client';

// id_taken: 이 clientId가 다른 기기 비밀값(memberKey)에 묶여 있다. 새 clientId를 만들어야 들어갈 수 있다.
// rate_limited·server_full은 치명 오류가 아니다(잠시 뒤 다시 시도).
const FATAL_CODES = new Set(['bad_request', 'room_taken', 'kicked', 'room_closed', 'id_taken']);
const SEND_TIMEOUT_MS = 10000;
const PROBE_TIMEOUT_MS = 3000;
const OUTBOX_RETRY_MS = 5000;
// 예비 중계로 넘어가고 돌아오는 시점(opts.failover로 바꿀 수 있다).
const FAILOVER_DEFAULTS = {
  connectMs: 5000, // 주 중계에 이만큼 붙지 못하면(또는 연속 2번 실패하면) 예비 중계를 연다
  stableMs: 8000, // 주 중계가 이만큼 안정적으로 붙어 있어야 되돌아온다(왔다 갔다 막기)
  hostSeekMs: 6000, // (학생) 지금 중계에 교사가 이만큼 없으면 다른 중계에서도 교사를 찾는다
  settleMs: 20000, // 주 중계로 돌아와 이만큼 안정되면 예비 연결을 닫는다
};
// 예비 중계(WebSocket) 연결 확인: 10초마다 'ping', 18초 동안 아무것도 오지 않으면 새로 연결한다.
const WS_PING_MS = 10000;
const WS_DEAD_MS = 18000;
const BINARY_KEY = '$sfb';

const randomId = () => (globalThis.crypto?.randomUUID?.() || `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 10)}`);

function readJson(key) {
  try { return JSON.parse(globalThis.localStorage?.getItem(key) || 'null'); } catch { return null; }
}

function writeJson(key, value) {
  try {
    if (value === null) globalThis.localStorage?.removeItem(key);
    else globalThis.localStorage?.setItem(key, JSON.stringify(value));
  } catch { /* storage unavailable or full */ }
}

// ---------- 예비 중계의 바이너리 처리: ArrayBuffer·TypedArray·Blob은 {"$sfb": base64}로 보내고 ArrayBuffer로 받는다 ----------
const isBinary = (v) => v instanceof ArrayBuffer || ArrayBuffer.isView(v) || (typeof Blob !== 'undefined' && v instanceof Blob);

function hasBinary(value, depth = 0) {
  if (!value || typeof value !== 'object' || depth > 32) return false;
  if (isBinary(value)) return true;
  if (Array.isArray(value)) return value.some((item) => hasBinary(item, depth + 1));
  for (const key in value) if (hasBinary(value[key], depth + 1)) return true;
  return false;
}

function toBase64(bytes) {
  if (globalThis.Buffer) return globalThis.Buffer.from(bytes.buffer, bytes.byteOffset, bytes.byteLength).toString('base64');
  let text = '';
  for (let i = 0; i < bytes.length; i += 0x8000) text += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
  return btoa(text);
}

function fromBase64(text) {
  if (globalThis.Buffer) {
    const buf = globalThis.Buffer.from(text, 'base64');
    return buf.buffer.slice(buf.byteOffset, buf.byteOffset + buf.byteLength);
  }
  const raw = atob(text);
  const bytes = new Uint8Array(raw.length);
  for (let i = 0; i < raw.length; i++) bytes[i] = raw.charCodeAt(i);
  return bytes.buffer;
}

async function packBinary(value, depth = 0) {
  if (!value || typeof value !== 'object' || depth > 32) return value;
  if (value instanceof ArrayBuffer) return { [BINARY_KEY]: toBase64(new Uint8Array(value)) };
  if (ArrayBuffer.isView(value)) return { [BINARY_KEY]: toBase64(new Uint8Array(value.buffer, value.byteOffset, value.byteLength)) };
  if (typeof Blob !== 'undefined' && value instanceof Blob) return { [BINARY_KEY]: toBase64(new Uint8Array(await value.arrayBuffer())) };
  if (Array.isArray(value)) return Promise.all(value.map((item) => packBinary(item, depth + 1)));
  const out = {};
  for (const key of Object.keys(value)) out[key] = await packBinary(value[key], depth + 1);
  return out;
}

const pack = async (value) => (hasBinary(value) ? packBinary(value) : value);

function unpackText(text) {
  if (!text.includes(`"${BINARY_KEY}"`)) return JSON.parse(text);
  return JSON.parse(text, (_key, value) => (value && typeof value === 'object' && !Array.isArray(value)
    && typeof value[BINARY_KEY] === 'string' && Object.keys(value).length === 1 ? fromBase64(value[BINARY_KEY]) : value));
}

// ---------- 주 중계: Socket.IO ----------
// 주 중계로 가는 길은 둘이다.
// - 직통(rt.ssamflow.com): Cloudflare 프록시만 거쳐 오라클 중계로 간다. Worker를 거치지 않아 Workers 요청 한도를 쓰지 않는다.
// - 게이트웨이(앱 주소의 /__relay): Worker가 중계로 넘긴다. 직통이 막힌 학교 와이파이용.
// 앱이 *.ssamflow.com/__relay를 주면 직통부터 해 보고, ROUTE_TRY_MS 안에 붙지 못하면 게이트웨이로 바꾼다.
// 게이트웨이로 실제로 붙었을 때만 그 기기에 ROUTE_MEMORY_MS 동안 기억해, 다음에는 바로 게이트웨이로 간다
// (중계 서버 자체가 죽었을 때 잘못 기억하지 않도록).
const DIRECT_RELAY_ORIGIN = 'https://rt.ssamflow.com';
const ROUTE_TRY_MS = 3000;
const ROUTE_MEMORY_KEY = 'sf-relay-route';
const ROUTE_MEMORY_MS = 24 * 60 * 60 * 1000;
// 붙자마자 끊기기를 되풀이하면(예: 12/1 2초마다 다시 붙기) 간격을 늘린다.
const SHORT_LIVED_MS = 5000; // 이보다 짧게 붙어 있다 끊기면 '짧은 연결'
const SHORT_LIVED_LIMIT = 3; // 짧은 연결이 이만큼 이어지면 기다렸다 다시 붙는다
const LONG_LIVED_MS = 30000; // 이만큼 붙어 있으면 짧은 연결 횟수를 지운다
// 짧은 연결 횟수는 앱·방·역할별로 이 페이지 안에서 함께 센다. 앱이 relay를 닫고 새로 만들어도 이어진다.
const shortLivedStreaks = new Map();

// directUrl: undefined면 자동(*.ssamflow.com/__relay일 때만 rt.ssamflow.com), null이면 직통 안 씀, 문자열이면 그 주소(시험용).
function relayRoutes(url, directUrl) {
  const target = new URL(url);
  const path = target.pathname.replace(/\/+$/, '');
  const given = { kind: path === '/__relay' ? 'gateway' : 'given', origin: target.origin, path: `${path}/socket.io/` };
  if (directUrl === null || path !== '/__relay') return [given];
  const direct = directUrl === undefined ? DIRECT_RELAY_ORIGIN : new URL(directUrl).origin;
  if (directUrl === undefined && !target.hostname.endsWith('.ssamflow.com')) return [given];
  if (target.origin === direct) return [given];
  const memory = readJson(ROUTE_MEMORY_KEY);
  if (memory?.route === 'gateway' && Number(memory.until) > Date.now()) return [given];
  return [{ kind: 'direct', origin: direct, path: '/socket.io/' }, given];
}

function socketIoTransport(url, getAuth, on, extra = {}) {
  // A URL with a path (e.g. https://app.ssamflow.com/__relay) means the relay is
  // reached through that path on the app's own hostname.
  const routes = relayRoutes(url, extra.directUrl);
  let routeIndex = 0;
  let socket = null;
  let stopped = true;
  let manualRetry = 0;
  let manualTimer = 0;
  let routeTimer = 0;
  let everConnected = false;
  let connectedAt = 0;
  const streakKey = () => { const a = getAuth() || {}; return `${a.app}|${a.room}|${a.role}`; };
  const route = () => routes[routeIndex];

  function scheduleManualReconnect(minDelay = 0) {
    if (stopped || manualTimer) return;
    const delay = Math.max(minDelay, Math.min(15000, 1000 * 2 ** Math.min(manualRetry++, 4)) * (0.5 + Math.random()));
    manualTimer = setTimeout(() => { manualTimer = 0; if (!stopped && !socket.connected) socket.connect(); }, delay);
  }

  // 직통으로 ROUTE_TRY_MS 안에 붙지 못하면 게이트웨이로 바꾼다(한 번 붙은 뒤 끊긴 경우도 같다).
  function armRouteTimer() {
    clearTimeout(routeTimer);
    routeTimer = 0;
    if (stopped || routeIndex >= routes.length - 1) return;
    routeTimer = setTimeout(() => { routeTimer = 0; if (!stopped && !socket.connected) switchRoute(); }, ROUTE_TRY_MS);
  }

  function switchRoute() {
    if (routeIndex >= routes.length - 1) return;
    routeIndex += 1;
    const old = socket;
    old.removeAllListeners();
    old.io.removeAllListeners?.();
    old.disconnect();
    clearTimeout(manualTimer);
    manualTimer = 0;
    manualRetry = 0;
    socket = makeSocket(route());
    if (!stopped) socket.connect();
  }

  function makeSocket(r) {
    const s = io(r.origin, {
      path: r.path,
      autoConnect: false,
      reconnectionDelay: 500,
      reconnectionDelayMax: 8000,
      randomizationFactor: 0.5,
      auth: (cb) => cb(getAuth()),
    });
    s.on('connect', () => {
      clearTimeout(routeTimer);
      routeTimer = 0;
      manualRetry = 0;
      everConnected = true;
      connectedAt = Date.now();
      if (r.kind === 'gateway' && routes[0].kind === 'direct') writeJson(ROUTE_MEMORY_KEY, { route: 'gateway', until: Date.now() + ROUTE_MEMORY_MS });
      on.connect();
    });
    s.on('disconnect', (reason) => {
      if (stopped) return;
      const lived = connectedAt ? Date.now() - connectedAt : 0;
      connectedAt = 0;
      const key = streakKey();
      let shortLived = shortLivedStreaks.get(key) || 0;
      if (lived >= LONG_LIVED_MS) shortLived = 0;
      else if (lived < SHORT_LIVED_MS) shortLived += 1;
      if (shortLived) shortLivedStreaks.set(key, shortLived); else shortLivedStreaks.delete(key);
      on.disconnect(reason);
      if (stopped) return;
      if (shortLived >= SHORT_LIVED_LIMIT) {
        // 자동 다시 붙기를 멈추고 점점 길게 기다렸다 붙는다(최대 60초).
        s.disconnect();
        scheduleManualReconnect(Math.min(60000, 2000 * 2 ** Math.min(shortLived - SHORT_LIVED_LIMIT, 5)));
        return;
      }
      if (!s.active) scheduleManualReconnect();
      armRouteTimer();
    });
    s.on('connect_error', (err) => {
      if (stopped) return;
      const code = err?.data?.code || err?.message || 'connect_error';
      on.connectError(code);
      if (stopped) return;
      if (!s.active) scheduleManualReconnect();
    });
    for (const name of ['welcome', 'presence', 'host', 'state', 'kicked', 'room:closed']) s.on(name, (data) => on.event(name, data));
    s.on('msg', (payload, ack) => on.event('msg', payload, typeof ack === 'function' ? () => ack(true) : null));
    return s;
  }

  socket = makeSocket(route());
  return {
    get socket() { return socket; },
    /** 지금 주 중계로 가는 길: 'direct'(rt.ssamflow.com) | 'gateway'(앱 주소 /__relay) | 'given'(그 밖의 주소) */
    get route() { return route().kind; },
    get everConnected() { return everConnected; },
    get connected() { return socket.connected; },
    start() {
      stopped = false;
      const streak = shortLivedStreaks.get(streakKey()) || 0;
      // 같은 방에서 짧은 연결이 이어지던 중이면 새 relay도 기다렸다 붙는다.
      if (streak >= SHORT_LIVED_LIMIT) scheduleManualReconnect(Math.min(60000, 2000 * 2 ** Math.min(streak - SHORT_LIVED_LIMIT, 5)));
      else socket.connect();
      armRouteTimer();
    },
    stop() { stopped = true; clearTimeout(manualTimer); manualTimer = 0; clearTimeout(routeTimer); routeTimer = 0; socket.disconnect(); },
    reconnectNow() {
      clearTimeout(manualTimer);
      manualTimer = 0;
      // connect() alone would wait for the pending reconnection backoff (up to 8s);
      // resetting the manager reconnects right away.
      socket.disconnect();
      socket.connect();
      armRouteTimer();
    },
    request(event, payload, timeoutMs = SEND_TIMEOUT_MS) {
      return new Promise((resolve) => {
        socket.timeout(timeoutMs).emit(event, payload, (err, res) => resolve(err ? { err } : { res }));
      });
    },
  };
}

// ---------- 예비 중계: JSON-WebSocket (게이트웨이 Durable Object) ----------
function webSocketTransport(url, getAuth, on) {
  const base = new URL(url);
  base.protocol = base.protocol === 'http:' ? 'ws:' : 'wss:';
  const prefix = base.pathname.replace(/\/+$/, '');
  let ws = null;
  let stopped = true;
  let connected = false;
  let fatal = false;
  let retry = 0;
  let retryTimer = 0;
  let pingTimer = 0;
  let lastFrame = 0;
  let nextRid = 1;
  const pending = new Map();

  const settleAll = (error) => {
    for (const [rid, item] of pending) { clearTimeout(item.timer); pending.delete(rid); item.resolve({ err: new Error(error) }); }
  };

  function scheduleRetry() {
    if (stopped || fatal || retryTimer) return;
    const delay = Math.min(8000, 500 * 2 ** Math.min(retry++, 4)) * (0.5 + Math.random());
    retryTimer = setTimeout(() => { retryTimer = 0; open(); }, delay);
  }

  function drop(socket) {
    if (!socket) return;
    socket.onopen = socket.onmessage = socket.onerror = socket.onclose = null;
    try { socket.close(); } catch { /* 이미 닫힘 */ }
  }

  function lost(reason) {
    const was = connected;
    connected = false;
    clearInterval(pingTimer);
    settleAll('disconnected');
    drop(ws);
    ws = null;
    if (stopped) return;
    if (was) on.disconnect(reason);
    else if (!fatal) on.connectError(reason);
    scheduleRetry();
  }

  function open() {
    if (stopped) return;
    drop(ws);
    const auth = getAuth();
    const socket = new WebSocket(`${base.origin}${prefix}/ws/${encodeURIComponent(auth.app)}/${encodeURIComponent(auth.room)}`);
    ws = socket;
    lastFrame = Date.now();
    socket.onopen = () => {
      if (ws !== socket) return;
      lastFrame = Date.now();
      socket.send(JSON.stringify({ t: 'hello', ...auth }));
      clearInterval(pingTimer);
      pingTimer = setInterval(() => {
        if (ws !== socket) return;
        if (Date.now() - lastFrame > WS_DEAD_MS) { lost('ping timeout'); return; }
        try { socket.send('ping'); } catch { /* 닫히는 중 */ }
      }, WS_PING_MS);
    };
    socket.onmessage = (event) => {
      if (ws !== socket) return;
      lastFrame = Date.now();
      const text = typeof event.data === 'string' ? event.data : '';
      if (!text || text === 'pong') return;
      let msg;
      try { msg = unpackText(text); } catch { return; }
      const { t, ...data } = msg || {};
      if (t === 'res') {
        const item = pending.get(data.rid);
        if (!item) return;
        pending.delete(data.rid);
        clearTimeout(item.timer);
        const { rid, ...res } = data;
        item.resolve({ res: rid === undefined ? res : res });
        return;
      }
      if (t === 'error') {
        if (FATAL_CODES.has(data.code)) fatal = true;
        on.connectError(data.code || 'connect_error');
        return;
      }
      if (t === 'welcome') {
        retry = 0;
        if (!connected) { connected = true; on.connect(); }
        on.event('welcome', data);
        return;
      }
      if (t === 'msg') {
        const { mid, ...payload } = data;
        on.event('msg', payload, mid ? () => { try { socket.send(JSON.stringify({ t: 'ack', mid })); } catch { /* 닫힘 */ } } : null);
        return;
      }
      if (t) on.event(t, data);
    };
    socket.onerror = () => {};
    socket.onclose = (event) => { if (ws === socket) lost(event?.reason || (connected ? 'transport close' : 'connect_error')); };
  }

  const frames = {
    send: (p) => ({ t: 'send', to: p.to, type: p.type, data: p.data, id: p.id, waitAck: p.waitAck }),
    'state:set': (p) => ({ t: 'state', scope: p.scope, key: p.key, ...(p.value === undefined ? {} : { value: p.value }) }),
    kick: (p) => ({ t: 'kick', clientId: p.clientId }),
    close: () => ({ t: 'close' }),
    'relay:ping': () => ({ t: 'ping' }),
  };

  return {
    get connected() { return connected; },
    start() { stopped = false; fatal = false; open(); },
    stop() {
      stopped = true;
      connected = false;
      clearTimeout(retryTimer);
      retryTimer = 0;
      clearInterval(pingTimer);
      settleAll('stopped');
      drop(ws);
      ws = null;
    },
    reconnectNow() {
      if (stopped) return;
      clearTimeout(retryTimer);
      retryTimer = 0;
      const was = connected;
      connected = false;
      clearInterval(pingTimer);
      settleAll('disconnected');
      drop(ws);
      ws = null;
      if (was) on.disconnect('reconnect');
      open();
    },
    async request(event, payload, timeoutMs = SEND_TIMEOUT_MS) {
      const frame = frames[event](payload || {});
      if ('data' in frame) frame.data = await pack(frame.data);
      if ('value' in frame) frame.value = await pack(frame.value);
      return new Promise((resolve) => {
        const socket = ws;
        if (!socket || !connected) { resolve({ err: new Error('offline') }); return; }
        const rid = nextRid++;
        const timer = setTimeout(() => { pending.delete(rid); resolve({ err: new Error('timeout') }); }, timeoutMs);
        pending.set(rid, { resolve, timer });
        try { socket.send(JSON.stringify({ ...frame, rid })); } catch { clearTimeout(timer); pending.delete(rid); resolve({ err: new Error('offline') }); }
      });
    },
  };
}

/**
 * @param {object} opts
 * @param {string} opts.url       주 중계 주소 (relayUrlFor(), 예: https://classdrop.ssamflow.com/__relay)
 * @param {string} opts.app       앱 이름 (예: 'drawpang')
 * @param {string} opts.room      방 코드
 * @param {'host'|'member'} opts.role
 * @param {string} opts.clientId  기기별 고정 ID (새로고침해도 같은 값)
 * @param {string} [opts.hostKey] 교사용 비밀 키 (16자 이상, 교사 기기에 저장)
 * @param {string} [opts.memberKey] 학생 기기 비밀값(선택, 16자 이상). 주면 서버가 이 clientId를 이 값에 묶어
 *                                   clientId만 아는 다른 기기가 그 학생 행세를 하지 못한다. getOrCreateMemberKey()로 만든다.
 * @param {string} [opts.name]
 * @param {any}    [opts.meta]
 * @param {{memberBroadcast?: boolean}} [opts.options] 방 옵션 (교사가 처음 열 때만 적용)
 * @param {string} [opts.outboxKey] reliable+persist 메시지를 localStorage에 보관할 키
 * @param {string|null} [opts.fallbackUrl] 예비 중계 주소. 기본은 주 중계가 *.ssamflow.com/__relay일 때 같은 주소의 /__relay2,
 *                                   그 밖(개발 환경)에서는 없음. null이면 예비 중계를 쓰지 않는다.
 * @param {boolean} [opts.dual] (교사) 두 중계에 함께 붙는다. 예비 중계가 있으면 교사는 기본 true. false면 학생처럼 한 곳만 쓴다.
 * @param {{connectMs?: number, stableMs?: number, hostSeekMs?: number, settleMs?: number}} [opts.failover] 넘어가고 돌아오는 시점(ms)
 * @param {string|null} [opts.directUrl] 주 중계 직통 주소. 기본은 url이 *.ssamflow.com/__relay일 때 https://rt.ssamflow.com.
 *                                   null이면 직통을 쓰지 않고 url로만 붙는다.
 */
export function createRelay(opts) {
  const { url, app, room, role = 'member', clientId, hostKey, memberKey, options, outboxKey } = opts;
  const fallbackUrl = opts.fallbackUrl === undefined ? defaultFallbackUrl(url) : opts.fallbackUrl;
  const dual = Boolean(fallbackUrl) && role === 'host' && opts.dual !== false;
  const timing = { ...FAILOVER_DEFAULTS, ...(opts.failover || {}) };
  let name = opts.name || '';
  let meta = opts.meta ?? null;
  const listeners = new Map();
  const outbox = new Map();
  let status = 'connecting';
  let stopped = false;
  let detachWindow = () => {};
  let outboxTimer = 0;
  let policyTimer = 0;
  // 두 중계에서 같은 메시지가 오면 한 번만 앱에 넘긴다(from+id).
  const seenMessages = new Map();
  // (교사) 학생이 두 중계에 같은 학생 상태를 올리면 한 번만 넘긴다.
  const lastMemberValue = new Map();
  // 방 닫힘 알림을 받았는지(교사가 closeRoom을 부른 뒤 응답 대신 이 알림만 오는 경우가 있어요)
  let roomClosedSeen = false;

  const fire = (event, ...args) => {
    for (const fn of listeners.get(event) || []) {
      try { fn(...args); } catch (error) { console.error('[relay]', error); }
    }
  };
  const setStatus = (next, detail) => {
    if (status === next && !detail) return;
    status = next;
    fire('status', next, detail);
  };

  if (outboxKey) {
    for (const entry of readJson(outboxKey) || []) outbox.set(entry.id, { ...entry, persist: true, waiters: [] });
  }
  const savePersisted = () => {
    if (!outboxKey) return;
    const items = [...outbox.values()].filter((e) => e.persist).map(({ waiters, inFlight, ...rest }) => rest);
    writeJson(outboxKey, items.length ? items : null);
  };

  const getAuth = () => ({ app, room, role, clientId, hostKey, ...(role === 'member' && memberKey ? { memberKey } : {}), name, meta, options });

  // 중계 하나의 상태
  function makeBackend(kind, endpoint, factory) {
    const b = {
      kind, open: false, disabledUntil: 0, connected: false, welcome: null, hostOnline: false,
      connectedAt: 0, downSince: Date.now(), errors: 0, hostSince: 0, noHostSince: 0,
      roomState: {}, members: new Map(), memberState: {}, pendingState: new Map(), probing: false,
    };
    b.t = factory(endpoint, getAuth, {
      connect: () => onConnect(b),
      disconnect: (reason) => onDisconnect(b, reason),
      connectError: (code) => onConnectError(b, code),
      event: (eventName, data, ack) => onEvent(b, eventName, data, ack),
    }, { directUrl: opts.directUrl });
    return b;
  }
  const primary = makeBackend('primary', url, socketIoTransport);
  const fallback = fallbackUrl ? makeBackend('fallback', fallbackUrl, webSocketTransport) : null;
  const backends = fallback ? [primary, fallback] : [primary];
  let active = primary;

  const other = (b) => (b === primary ? fallback : primary);
  const usable = (b) => Boolean(b && b.open && b.connected);
  // 메시지를 보낼 중계: dual이면 붙어 있는 모든 곳, 아니면 지금 쓰는 곳.
  const sendTargets = () => (dual ? backends.filter(usable) : (usable(active) ? [active] : []));
  // 상태를 쓸 중계: 열어 둔 모든 곳(끊겨 있으면 다시 연결된 뒤 마지막 값만 보낸다).
  const stateTargets = () => backends.filter((b) => b.open);

  function openBackend(b) {
    if (!b || b.open || stopped || Date.now() < b.disabledUntil) return;
    b.open = true;
    b.downSince = Date.now();
    b.errors = 0;
    // 다른 중계에서 아직 못 보낸 상태(예: 막힌 주 중계에 걸린 첫 값)도 새로 연 중계로 보낸다.
    // 이렇게 하지 않으면 그 setState 약속이 끝나지 않아, 값을 차례로 보내는 앱은 뒤의 값까지 모두 멈춘다.
    for (const o of backends) {
      if (o === b) continue;
      for (const [slot, item] of o.pendingState) {
        if (b.pendingState.has(slot) || item.job.done) continue;
        item.job.remaining += 1;
        b.pendingState.set(slot, { scope: item.scope, key: item.key, value: item.value, job: item.job });
      }
    }
    b.t.start();
  }

  function closeBackend(b) {
    if (!b || !b.open) return;
    b.open = false;
    b.connected = false;
    b.welcome = null;
    b.hostOnline = false;
    b.t.stop();
    for (const item of b.pendingState.values()) item.job.fail({ ok: false, error: 'closed' });
    b.pendingState.clear();
  }

  function refreshStatus() {
    if (!stopped && backends.some(usable)) setStatus('connected');
  }

  function stopAll(reason) {
    if (stopped) return;
    stopped = true;
    detachWindow();
    clearInterval(outboxTimer);
    clearInterval(policyTimer);
    for (const b of backends) closeBackend(b);
    setStatus('stopped', reason);
  }

  function onConnect(b) {
    b.connected = true;
    b.connectedAt = Date.now();
    b.errors = 0;
    refreshStatus();
    evaluate();
    flushOutbox();
    flushState(b);
  }

  function onDisconnect(b, reason) {
    b.connected = false;
    b.downSince = Date.now();
    b.hostOnline = false;
    b.hostSince = 0;
    evaluate();
    if (!backends.some(usable)) setStatus('reconnecting', reason);
  }

  function onConnectError(b, code) {
    if (FATAL_CODES.has(code)) {
      // 예비 중계만 거절하면(예: 예비 중계의 오래된 방) 주 중계가 살아 있거나 아직 기다릴 만할 때는 예비 중계만 잠시 쉰다.
      // 주 중계가 거절하거나, 주 중계가 죽은 채 예비 중계도 거절하면 앱에 알린다.
      const primaryHopeful = usable(primary) || (primary.open && Date.now() - primary.downSince < timing.connectMs && primary.errors < 2);
      if (b === fallback && primaryHopeful) {
        b.disabledUntil = Date.now() + 60_000;
        closeBackend(b);
        evaluate();
        return;
      }
      fire('fatal', code);
      stopAll(code);
      return;
    }
    b.connected = false;
    b.errors += 1;
    evaluate();
    if (!backends.some(usable)) setStatus('reconnecting', code);
  }

  // ---------- (교사, dual) 두 중계의 학생 목록·학생 상태 합치기 ----------
  const onlineOn = (b, id) => Boolean(b && b.welcome && b.members.get(id)?.online);
  const mergedOnline = (id) => backends.some((b) => onlineOn(b, id));

  function mergedWelcome(from) {
    const sources = backends.filter((b) => b.welcome);
    const base = (primary.welcome && primary) || from;
    const members = new Map();
    for (const b of [...sources].reverse()) for (const [id, m] of b.members) members.set(id, { ...m });
    for (const [id, m] of members) m.online = mergedOnline(id);
    const memberState = {};
    for (const id of new Set(sources.flatMap((b) => Object.keys(b.memberState)))) {
      const preferFallback = fallback && onlineOn(fallback, id) && !onlineOn(primary, id);
      const order = preferFallback ? [fallback, primary] : [primary, fallback];
      const pick = order.find((b) => b && b.welcome && b.memberState[id]);
      if (pick) memberState[id] = { ...pick.memberState[id] };
    }
    return {
      ...base.welcome,
      hostOnline: true,
      state: { ...base.roomState },
      members: [...members.values()],
      memberState,
      features: [...new Set(sources.flatMap((b) => b.welcome.features || []))],
      backend: sources.length > 1 ? 'both' : from.kind,
    };
  }

  // (교사, dual) 합친 welcome의 방 상태는 주 중계 값이라, 앱이 "welcome에 있는 값은 다시 안 올린다"고 하면
  // 예비 중계(새로 붙었거나 잠들었다 깨어 비어 있음)는 끝내 비어 있다. 주 중계에 있는 방 상태를 예비 중계에 채운다.
  const ownRoomState = new Map();
  const sameValue = (a, b) => a === b || (typeof a === 'object' && typeof b === 'object' && a && b && JSON.stringify(a) === JSON.stringify(b));
  function mirrorRoomState(b) {
    if (!primary.welcome) return;
    let added = false;
    // 주 중계에 있는 값 + 이 기기가 올린 마지막 값(주 중계의 답이 아직 안 왔을 수 있음)
    const source = { ...primary.roomState };
    for (const [key, value] of ownRoomState) { if (value === undefined) delete source[key]; else source[key] = value; }
    for (const [key, value] of Object.entries(source)) {
      const slot = `room:${key}`;
      const waiting = b.pendingState.get(slot);
      if (waiting) {
        // 잠들기 전에 보낸 값의 답은 이제 믿을 수 없으니, 같은 약속으로 다시 보낸다.
        if (waiting.inFlight) { b.pendingState.set(slot, { scope: waiting.scope, key, value: waiting.value, job: waiting.job }); added = true; }
        continue;
      }
      if (sameValue(b.roomState[key], value)) continue;
      b.pendingState.set(slot, { scope: 'room', key, value, job: makeJob([], 1) });
      added = true;
    }
    if (added) flushState(b);
  }

  function synthesizedWelcome(b) {
    if (role === 'host' && dual) return mergedWelcome(b);
    return {
      ...b.welcome,
      hostOnline: role === 'host' ? true : b.hostOnline,
      state: { ...b.roomState },
      ...(role === 'host' ? { members: [...b.members.values()].map((m) => ({ ...m })) } : {}),
      memberState: role === 'host' ? { ...b.memberState } : { ...(b.welcome?.memberState || {}) },
      backend: b.kind,
    };
  }

  function setActive(next) {
    if (next === active) return;
    active = next;
    fire('backend', next.kind);
    if (next.welcome) {
      fire('welcome', synthesizedWelcome(next));
      if (role === 'member') fire('host', { online: next.hostOnline });
    }
    flushOutbox();
  }

  // ---------- 넘어가기·돌아오기 규칙 ----------
  function evaluate() {
    if (stopped || !fallback) return;
    const now = Date.now();
    if (dual) {
      for (const b of backends) openBackend(b);
      return;
    }
    const p = primary;
    const f = fallback;
    const primaryDown = !p.connected && (now - p.downSince >= timing.connectMs || p.errors >= 2);
    const noHostOnPrimary = role === 'member' && p.connected && p.welcome && !p.hostOnline && p.noHostSince && now - p.noHostSince >= timing.hostSeekMs;
    if (primaryDown || noHostOnPrimary) openBackend(f);

    const ready = (b) => usable(b) && b.welcome;
    let next = active;
    if (role === 'member') {
      const pReady = ready(p);
      const fReady = ready(f);
      if (active === f) {
        // 예비 중계에서 주 중계로: 주 중계에 교사가 안정적으로 있을 때, 또는 예비 중계가 끊겼을 때.
        if (!fReady) next = pReady ? p : (p.connected ? p : f);
        else if (pReady && p.hostOnline && now - p.hostSince >= timing.stableMs && (now - p.connectedAt >= timing.stableMs || !f.hostOnline)) next = p;
        else if (pReady && p.hostOnline && !f.hostOnline) next = p;
      } else if (!pReady) {
        if (fReady) next = f;
      } else if (!p.hostOnline && fReady && f.hostOnline) {
        next = f; // 교사가 예비 중계에만 있다
      }
    } else {
      // dual이 아닌 교사: 주 중계 우선, 끊기면 예비 중계, 주 중계가 안정되면 되돌아온다.
      if (active === f) {
        if (ready(p) && (now - p.connectedAt >= timing.stableMs || !ready(f))) next = p;
      } else if (!ready(p) && ready(f)) {
        next = f;
      }
    }
    setActive(next);

    // 주 중계로 돌아와 안정되면 예비 연결을 닫는다(학생은 교사가 주 중계에 안정적으로 있을 때).
    if (active === p && f.open && ready(p)) {
      const steady = role === 'member'
        ? p.hostOnline && now - p.hostSince >= timing.settleMs
        : now - p.connectedAt >= timing.settleMs;
      if (steady) closeBackend(f);
    }
  }

  // ---------- 서버에서 온 이벤트 ----------
  function seenMessage(payload) {
    if (!payload?.id) return false;
    const key = `${payload.from}\u0000${payload.id}`;
    if (seenMessages.has(key)) return true;
    seenMessages.set(key, 1);
    if (seenMessages.size > 1000) seenMessages.delete(seenMessages.keys().next().value);
    return false;
  }

  function onEvent(b, eventName, data, ack) {
    if (stopped) return;
    const isActive = dual || b === active;
    if (eventName === 'welcome') {
      b.welcome = data;
      b.roomState = { ...(data.state || {}) };
      if (role === 'host') {
        b.members = new Map((data.members || []).map((m) => [m.clientId, { ...m }]));
        b.memberState = { ...(data.memberState || {}) };
      }
      setHostOnline(b, Boolean(data.hostOnline));
      if (role === 'host' && dual && b === fallback) mirrorRoomState(b);
      if (isActive) {
        fire('welcome', role === 'host' && dual ? mergedWelcome(b) : data);
        flushOutbox();
      }
      evaluate();
      return;
    }
    if (eventName === 'msg') {
      if (ack) ack();
      if (!seenMessage(data)) fire('message', data);
      return;
    }
    if (eventName === 'presence') {
      if (role !== 'host') return;
      const before = mergedOnline(data.clientId);
      const previous = b.members.get(data.clientId);
      b.members.set(data.clientId, { ...(previous || { clientId: data.clientId }), name: data.name, meta: data.meta, online: data.online, ...(data.online ? {} : { lastSeen: Date.now() }) });
      if (!dual) { if (isActive) fire('presence', data); return; }
      const after = mergedOnline(data.clientId);
      if (before !== after || data.duplicate) fire('presence', { ...data, online: after });
      return;
    }
    if (eventName === 'host') {
      setHostOnline(b, Boolean(data?.online));
      if (isActive) {
        fire('host', data);
        if (data?.online) flushOutbox();
      }
      evaluate();
      return;
    }
    if (eventName === 'state') {
      if (data.scope === 'room') {
        if (data.value === undefined) delete b.roomState[data.key];
        else b.roomState[data.key] = data.value;
        if (isActive) fire('state', data);
        return;
      }
      if (role === 'host') {
        const values = { ...(b.memberState[data.clientId] || {}) };
        if (data.value === undefined) delete values[data.key];
        else values[data.key] = data.value;
        b.memberState[data.clientId] = values;
        if (dual) {
          const slot = `${data.clientId}\u0000${data.key}`;
          if (typeof data.value === 'string' && lastMemberValue.get(slot) === data.value) return;
          lastMemberValue.set(slot, data.value);
          if (lastMemberValue.size > 5000) lastMemberValue.delete(lastMemberValue.keys().next().value);
        }
      }
      if (isActive) fire('state', data);
      return;
    }
    if (eventName === 'kicked') { fire('fatal', 'kicked'); stopAll('kicked'); return; }
    if (eventName === 'room:closed') { roomClosedSeen = true; fire('closed', data); stopAll('room_closed'); }
  }

  function setHostOnline(b, online) {
    if (online && !b.hostOnline) b.hostSince = Date.now();
    if (!online && (b.hostOnline || !b.noHostSince)) b.noHostSince = Date.now();
    if (online) b.noHostSince = 0;
    b.hostOnline = online;
  }

  // ---------- 보내기 ----------
  // 여러 중계에 보낸 결과를 하나로 합친다. 하나라도 받았으면 성공.
  function combine(results, singleTarget) {
    const oks = results.filter((r) => r.res?.ok);
    if (!oks.length) {
      const failed = results.find((r) => r.res);
      return failed ? failed.res : { ok: false, error: results.length ? 'timeout' : 'offline' };
    }
    const delivered = oks.map((r) => r.res.delivered || 0);
    return {
      ...oks[0].res,
      delivered: singleTarget ? Math.max(...delivered) : delivered.reduce((a, c) => a + c, 0),
      ...(oks.some((r) => r.res.duplicate) ? { duplicate: true } : {}),
    };
  }

  const singleTarget = (to) => typeof to === 'string' && to !== 'members' && to !== 'all';

  function flushOutbox() {
    const targets = sendTargets();
    if (!targets.length) return;
    for (const entry of outbox.values()) {
      if (entry.inFlight) continue;
      entry.inFlight = true;
      const { to, type, data, id, waitAck } = entry;
      Promise.all(targets.map((b) => b.t.request('send', { to, type, data, id, waitAck }))).then((results) => {
        entry.inFlight = false;
        if (outbox.get(id) !== entry) return;
        if (results.some((r) => r.err) && !results.some((r) => r.res?.ok && (r.res.duplicate || r.res.delivered > 0))) wake();
        const res = combine(results.filter((r) => r.res), singleTarget(to));
        if (!results.some((r) => r.res)) return;
        if (!res.ok && res.error !== 'rate_limited') {
          outbox.delete(id);
          savePersisted();
          entry.waiters.forEach((resolve) => resolve(res));
          return;
        }
        if (res.ok && (res.duplicate || res.delivered > 0)) {
          outbox.delete(id);
          savePersisted();
          entry.waiters.forEach((resolve) => resolve(res));
          fire('outbox', outbox.size);
        }
      });
    }
  }

  // 상태 한 칸에 대한 약속: 어느 중계든 먼저 받아 주면 끝, 모든 중계가 거절하면 그 오류.
  function makeJob(waiters, count) {
    const job = {
      waiters, remaining: count, done: false,
      ok(res) { if (job.done) return; job.done = true; job.waiters.forEach((resolve) => resolve(res)); },
      fail(res) { if (job.done) return; job.remaining -= 1; if (job.remaining <= 0) { job.done = true; job.waiters.forEach((resolve) => resolve(res)); } },
    };
    return job;
  }

  function flushState(b) {
    if (!b.connected) return;
    for (const [slot, item] of b.pendingState) {
      if (item.inFlight) continue;
      item.inFlight = true;
      b.t.request('state:set', { scope: item.scope, key: item.key, value: item.value }).then(({ err, res }) => {
        item.inFlight = false;
        if (b.pendingState.get(slot) !== item) return; // a newer value replaced it
        if (!err && res) {
          b.pendingState.delete(slot);
          if (res.ok && item.scope === 'room') {
            // 서버는 보낸 기기에 state를 돌려주지 않으므로, 이 중계에 있는 방 상태를 여기서 맞춰 둔다.
            if (item.value === undefined) delete b.roomState[item.key];
            else b.roomState[item.key] = item.value;
          }
          if (res.ok) item.job.ok(res);
          else item.job.fail(res);
        }
      });
    }
  }

  let probingAll = false;
  // When the tab or network comes back the socket may still look connected while the
  // underlying connection is dead. Ask the server; if it does not answer quickly, reconnect.
  function wakeBackend(b) {
    if (stopped || !b.open || b.probing) return;
    if (!b.t.connected) { b.t.reconnectNow(); return; }
    b.probing = true;
    b.t.request('relay:ping', undefined, PROBE_TIMEOUT_MS).then(({ err }) => {
      b.probing = false;
      if (stopped || !b.open) return;
      if (err) {
        if (!backends.some((x) => x !== b && usable(x))) setStatus('reconnecting', 'probe_timeout');
        b.t.reconnectNow();
        return;
      }
      // 잠깐 끊겼다(offline 이벤트) 그대로 살아난 연결: 상태를 '연결됨'으로 되돌려야 앱이 다시 보내요.
      refreshStatus();
      flushOutbox();
      flushState(b);
    });
  }
  const wake = () => {
    if (stopped || probingAll) return;
    probingAll = true;
    try { for (const b of backends) wakeBackend(b); } finally { probingAll = false; }
  };
  if (typeof window !== 'undefined') {
    // 앱이 relay를 닫고 다시 만들 때 이벤트가 쌓이지 않게 닫을 때 뗀다(Sketch-On에서 올라온 고침).
    const onOffline = () => { if (!stopped) setStatus('reconnecting', 'offline'); };
    const onVisible = () => { if (document.visibilityState === 'visible') wake(); };
    window.addEventListener('online', wake);
    window.addEventListener('offline', onOffline);
    window.addEventListener('pageshow', wake);
    document.addEventListener('visibilitychange', onVisible);
    detachWindow = () => {
      window.removeEventListener('online', wake);
      window.removeEventListener('offline', onOffline);
      window.removeEventListener('pageshow', wake);
      document.removeEventListener('visibilitychange', onVisible);
    };
  }
  outboxTimer = setInterval(() => { if (outbox.size) flushOutbox(); }, OUTBOX_RETRY_MS);
  if (fallback) policyTimer = setInterval(evaluate, 1000);
  openBackend(primary);
  if (dual) openBackend(fallback);
  else if (fallback) setTimeout(evaluate, timing.connectMs + 10);

  return {
    // 직통이 막혀 게이트웨이로 바뀌면 소켓도 새것이 된다. 그때그때 relay.socket으로 읽는다.
    get socket() { return primary.t.socket; },
    /** 주 중계로 가는 길: 'direct'(rt.ssamflow.com, Worker 안 거침) | 'gateway'(앱 주소 /__relay) | 'given' */
    get route() { return primary.t.route; },
    clientId,
    get status() { return status; },
    get connected() { return sendTargets().length > 0; },
    get pending() { return outbox.size; },
    /** 지금 쓰는 중계: 'primary' | 'fallback' | 'both'(교사 dual로 두 곳 모두 붙음) */
    get backend() {
      const live = backends.filter(usable).map((b) => b.kind);
      if (dual) return live.length > 1 ? 'both' : (live[0] || null);
      return usable(active) ? active.kind : null;
    },

    /** @returns {() => void} 구독 해제 함수 */
    on(event, fn) {
      if (!listeners.has(event)) listeners.set(event, new Set());
      listeners.get(event).add(fn);
      return () => listeners.get(event)?.delete(fn);
    },

    /**
     * to: 'host' | 'members' | 'all' | clientId | clientId[]
     * reliable: 받는 쪽에 전달될 때까지 보내는 기기에 보관하고 재전송한다(서버는 보관하지 않음).
     *           대상이 하나면 기본으로 받는 기기의 도착 확인(waitAck)까지 기다린다.
     * waitAck: 받는 쪽 기기까지 도착 확인 (단일 대상)
     * persist: reliable 메시지를 localStorage에도 보관 (outboxKey 필요, data는 JSON이어야 함)
     */
    send(to, type, data, { reliable = false, waitAck, persist = false, id } = {}) {
      // Reliable messages to one recipient wait for that device's ack by default,
      // so a half-open recipient socket cannot swallow them.
      if (waitAck === undefined) waitAck = reliable && singleTarget(to);
      if (stopped) return Promise.resolve({ ok: false, error: 'stopped' });
      if (reliable) {
        const entryId = id || randomId();
        return new Promise((resolve) => {
          const existing = outbox.get(entryId);
          if (existing) { existing.waiters.push(resolve); return; }
          outbox.set(entryId, { id: entryId, to, type, data, waitAck, persist: persist && Boolean(outboxKey), waiters: [resolve] });
          savePersisted();
          fire('outbox', outbox.size);
          flushOutbox();
        });
      }
      const targets = sendTargets();
      if (!targets.length) return Promise.resolve({ ok: false, error: 'offline' });
      // 두 중계로 보낼 때는 받는 기기가 한 번만 받도록 id를 붙인다.
      const msgId = id || (targets.length > 1 ? randomId() : undefined);
      return Promise.all(targets.map((b) => b.t.request('send', { to, type, data, id: msgId, waitAck }))).then((results) => {
        if (targets.length === 1) return results[0].err ? { ok: false, error: 'timeout' } : results[0].res;
        return combine(results.filter((r) => r.res), singleTarget(to));
      });
    },

    /** scope: 교사는 'room', 학생은 'member'. value를 undefined로 주면 삭제. 연결이 끊겨 있으면 다시 연결된 뒤 마지막 값만 보낸다. */
    setState(scope, key, value) {
      if (stopped) return Promise.resolve({ ok: false, error: 'stopped' });
      return new Promise((resolve) => {
        const slot = `${scope}:${key}`;
        if (scope === 'room' && role === 'host') ownRoomState.set(key, value);
        const targets = stateTargets();
        // 같은 칸의 앞선 값이 아직 안 갔으면 그 약속도 이 값의 결과로 끝낸다.
        const waiters = [resolve];
        for (const b of backends) {
          const previous = b.pendingState.get(slot);
          if (previous && !previous.job.done) {
            for (const w of previous.job.waiters) if (!waiters.includes(w)) waiters.unshift(w);
            previous.job.done = true;
          }
        }
        const job = makeJob(waiters, targets.length);
        for (const b of targets) {
          b.pendingState.set(slot, { scope, key, value, job });
          flushState(b);
        }
      });
    },

    /** 다음 재연결부터 적용될 이름/메타 정보 변경 */
    updateProfile(next = {}) {
      if (typeof next.name === 'string') name = next.name;
      if ('meta' in next) meta = next.meta;
    },

    kick(targetClientId) {
      const targets = backends.filter(usable);
      if (!targets.length) return primary.t.request('kick', { clientId: targetClientId }).then(({ err, res }) => (err ? { ok: false, error: 'timeout' } : res));
      return Promise.all(targets.map((b) => b.t.request('kick', { clientId: targetClientId })))
        .then((results) => combine(results.filter((r) => r.res), true));
    },

    closeRoom() {
      const targets = backends.filter(usable);
      const list = targets.length ? targets : [primary];
      return Promise.all(list.map((b) => b.t.request('close', {}))).then((results) => {
        stopAll('room_closed');
        // 서버는 방을 닫으며 교사에게도 room:closed를 먼저 보내고, 그때 연결이 끊겨 응답이 오지 않아요.
        // 그 알림을 받았으면 '닫힘 성공'으로 봐요.
        if (!results.some((r) => r.res?.ok) && roomClosedSeen) return { ok: true };
        return results.length === 1
          ? (results[0].err ? { ok: false, error: 'timeout' } : results[0].res)
          : combine(results.filter((r) => r.res), true);
      });
    },

    close() { stopAll('closed'); },

    reconnect: wake,
  };
}

/**
 * 앱이 쓸 중계 주소. *.ssamflow.com에서는 앱 자기 주소의 /__relay 경로를 쓴다.
 * 일부 학교 학생 와이파이가 relay.ssamflow.com은 막고 앱 주소는 열어 주기 때문이다
 * (SsamFlow 게이트웨이가 이 경로를 중계 서버로 넘긴다). 그 밖(개발 환경 등)에서는 중계 서버에 바로 붙는다.
 * 이 주소를 createRelay에 주면 클라이언트가 먼저 직통(rt.ssamflow.com, Cloudflare 프록시만, Worker 안 거침)으로
 * 붙어 보고, 안 되면 이 /__relay로 바꾼다. 앱은 이 주소를 그대로 주면 된다.
 */
export function relayUrlFor(location = globalThis.location) {
  const host = location?.hostname || '';
  if (host.endsWith('.ssamflow.com') && host !== 'relay.ssamflow.com') return `${location.origin}/__relay`;
  return 'https://relay.ssamflow.com';
}

/**
 * 예비 중계 주소(오라클 중계가 닿지 않을 때). *.ssamflow.com에서는 앱 자기 주소의 /__relay2
 * (SsamFlow 게이트웨이의 Durable Object). 그 밖(개발 환경 등)에서는 null(예비 중계 없음).
 */
export function fallbackUrlFor(location = globalThis.location) {
  const host = location?.hostname || '';
  if (host.endsWith('.ssamflow.com') && host !== 'relay.ssamflow.com') return `${location.origin}/__relay2`;
  return null;
}

// 앱 전체 기본값. 처리방침에 예비 중계(Cloudflare Durable Object)가 없는 앱은 시작할 때
// setRelayDefaults({ fallback: false })를 불러 예비 중계를 끈다(직통 rt·게이트웨이만 쓴다).
const relayDefaults = { fallback: true };

/** 앱 전체 기본값을 정한다. 앱이 시작할 때 한 번, createRelay보다 먼저 부른다. @param {{fallback?: boolean}} next */
export function setRelayDefaults(next = {}) {
  if (typeof next.fallback === 'boolean') relayDefaults.fallback = next.fallback;
}

// opts.fallbackUrl을 주지 않았을 때: 주 중계가 앱 주소의 /__relay면 같은 주소의 /__relay2.
function defaultFallbackUrl(url) {
  if (!relayDefaults.fallback) return null;
  try {
    const target = new URL(url);
    if (target.pathname.replace(/\/+$/, '') !== '/__relay') return null;
    return fallbackUrlFor(target);
  } catch {
    return null;
  }
}

/** 교사용 비밀 키를 기기에 저장해 두고 재사용한다. */
export function getOrCreateHostKey(storageKey) {
  let key = null;
  try { key = globalThis.localStorage?.getItem(storageKey); } catch { /* ignore */ }
  if (!key || key.length < 16) {
    const bytes = new Uint8Array(24);
    globalThis.crypto.getRandomValues(bytes);
    key = [...bytes].map((b) => b.toString(16).padStart(2, '0')).join('');
    try { globalThis.localStorage?.setItem(storageKey, key); } catch { /* ignore */ }
  }
  return key;
}

/** 학생 기기 비밀값(memberKey)을 기기에 저장해 두고 재사용한다. 예: getOrCreateMemberKey('drawpang:memberKey') */
export const getOrCreateMemberKey = (storageKey) => getOrCreateHostKey(storageKey);

/** 학생 기기 ID를 저장해 두고 재사용한다(새로고침해도 같은 학생으로 인식). */
export function getOrCreateClientId(storageKey) {
  let id = null;
  try { id = globalThis.localStorage?.getItem(storageKey); } catch { /* ignore */ }
  if (!id) {
    id = randomId().replace(/[^A-Za-z0-9_-]/g, '').slice(0, 40);
    try { globalThis.localStorage?.setItem(storageKey, id); } catch { /* ignore */ }
  }
  return id;
}
