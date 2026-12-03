// 원본: ssamflow-relay/client/relay-client.js (수정하지 말고 원본과 같이 유지)
// SsamFlow 공용 중계 서버 클라이언트.
// 각 앱 저장소에 이 파일을 복사해서 쓴다(socket.io-client 4.x 필요).
import { io } from 'socket.io-client';

const FATAL_CODES = new Set(['bad_request', 'room_taken', 'kicked', 'room_closed']);
const SEND_TIMEOUT_MS = 10000;
const PROBE_TIMEOUT_MS = 3000;
const OUTBOX_RETRY_MS = 5000;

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

/**
 * @param {object} opts
 * @param {string} opts.url       중계 서버 주소 (예: https://relay.ssamflow.com)
 * @param {string} opts.app       앱 이름 (예: 'drawpang')
 * @param {string} opts.room      방 코드
 * @param {'host'|'member'} opts.role
 * @param {string} opts.clientId  기기별 고정 ID (새로고침해도 같은 값)
 * @param {string} [opts.hostKey] 교사용 비밀 키 (16자 이상, 교사 기기에 저장)
 * @param {string} [opts.name]
 * @param {any}    [opts.meta]
 * @param {{memberBroadcast?: boolean}} [opts.options] 방 옵션 (교사가 처음 열 때만 적용)
 * @param {string} [opts.outboxKey] reliable+persist 메시지를 localStorage에 보관할 키
 */
export function createRelay(opts) {
  const { url, app, room, role = 'member', clientId, hostKey, options, outboxKey } = opts;
  let name = opts.name || '';
  let meta = opts.meta ?? null;
  const listeners = new Map();
  const outbox = new Map();
  const pendingState = new Map();
  let status = 'connecting';
  let stopped = false;
  let manualRetry = 0;
  let manualTimer = 0;
  let outboxTimer = 0;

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
    const items = [...outbox.values()].filter((e) => e.persist).map(({ waiters, ...rest }) => rest);
    writeJson(outboxKey, items.length ? items : null);
  };

  // A URL with a path (e.g. https://app.ssamflow.com/__relay) means the relay is
  // reached through that path on the app's own hostname.
  const target = new URL(url);
  const socket = io(target.origin, {
    path: `${target.pathname.replace(/\/+$/, '')}/socket.io/`,
    autoConnect: false,
    reconnectionDelay: 500,
    reconnectionDelayMax: 8000,
    randomizationFactor: 0.5,
    auth: (cb) => cb({ app, room, role, clientId, hostKey, name, meta, options }),
  });

  function scheduleManualReconnect() {
    if (stopped || manualTimer) return;
    const delay = Math.min(15000, 1000 * 2 ** Math.min(manualRetry++, 4)) * (0.5 + Math.random());
    manualTimer = setTimeout(() => { manualTimer = 0; if (!stopped && !socket.connected) socket.connect(); }, delay);
  }

  function stop(reason) {
    stopped = true;
    clearTimeout(manualTimer);
    clearInterval(outboxTimer);
    socket.disconnect();
    setStatus('stopped', reason);
  }

  function flushOutbox() {
    if (!socket.connected) return;
    for (const entry of outbox.values()) {
      if (entry.inFlight) continue;
      entry.inFlight = true;
      const { to, type, data, id, waitAck } = entry;
      socket.timeout(SEND_TIMEOUT_MS).emit('send', { to, type, data, id, waitAck }, (err, res) => {
        entry.inFlight = false;
        if (err) { wake(); return; }
        if (!res) return;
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

  function flushState() {
    if (!socket.connected) return;
    for (const [slot, item] of pendingState) {
      if (item.inFlight) continue;
      item.inFlight = true;
      socket.timeout(SEND_TIMEOUT_MS).emit('state:set', { scope: item.scope, key: item.key, value: item.value }, (err, res) => {
        item.inFlight = false;
        if (pendingState.get(slot) !== item) return; // a newer value replaced it
        if (!err && res) {
          pendingState.delete(slot);
          item.waiters.forEach((resolve) => resolve(res));
        }
      });
    }
  }

  socket.on('connect', () => {
    manualRetry = 0;
    setStatus('connected');
    flushOutbox();
    flushState();
  });
  socket.on('disconnect', (reason) => {
    if (stopped) return;
    setStatus('reconnecting', reason);
    if (!socket.active) scheduleManualReconnect();
  });
  socket.on('connect_error', (err) => {
    const code = err?.data?.code || err?.message || 'connect_error';
    if (FATAL_CODES.has(code)) {
      fire('fatal', code);
      stop(code);
      return;
    }
    setStatus('reconnecting', code);
    if (!socket.active) scheduleManualReconnect();
  });
  socket.on('welcome', (welcome) => { fire('welcome', welcome); flushOutbox(); });
  socket.on('msg', (payload, ack) => {
    fire('message', payload);
    if (typeof ack === 'function') ack(true);
  });
  socket.on('presence', (presence) => fire('presence', presence));
  socket.on('host', (host) => { fire('host', host); if (host.online) flushOutbox(); });
  socket.on('state', (change) => fire('state', change));
  socket.on('kicked', () => { fire('fatal', 'kicked'); stop('kicked'); });
  socket.on('room:closed', (info) => { fire('closed', info); stop('room_closed'); });

  const reconnectNow = () => {
    clearTimeout(manualTimer);
    manualTimer = 0;
    // connect() alone would wait for the pending reconnection backoff (up to 8s);
    // resetting the manager reconnects right away.
    socket.disconnect();
    socket.connect();
  };
  let probing = false;
  // When the tab or network comes back the socket may still look connected while the
  // underlying connection is dead. Ask the server; if it does not answer quickly, reconnect.
  const wake = () => {
    if (stopped || probing) return;
    if (!socket.connected) { reconnectNow(); return; }
    probing = true;
    socket.timeout(PROBE_TIMEOUT_MS).emit('relay:ping', (err) => {
      probing = false;
      if (stopped) return;
      if (err) {
        setStatus('reconnecting', 'probe_timeout');
        reconnectNow();
        return;
      }
      flushOutbox();
      flushState();
    });
  };
  if (typeof window !== 'undefined') {
    window.addEventListener('online', wake);
    window.addEventListener('offline', () => { if (!stopped) setStatus('reconnecting', 'offline'); });
    window.addEventListener('pageshow', wake);
    document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'visible') wake(); });
  }
  outboxTimer = setInterval(() => { if (outbox.size) flushOutbox(); }, OUTBOX_RETRY_MS);
  socket.connect();

  return {
    socket,
    clientId,
    get status() { return status; },
    get connected() { return socket.connected; },
    get pending() { return outbox.size; },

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
      if (waitAck === undefined) waitAck = reliable && typeof to === 'string' && to !== 'members' && to !== 'all';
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
      if (!socket.connected) return Promise.resolve({ ok: false, error: 'offline' });
      return new Promise((resolve) => {
        socket.timeout(SEND_TIMEOUT_MS).emit('send', { to, type, data, id, waitAck }, (err, res) => {
          resolve(err ? { ok: false, error: 'timeout' } : res);
        });
      });
    },

    /** scope: 교사는 'room', 학생은 'member'. value를 undefined로 주면 삭제. 연결이 끊겨 있으면 다시 연결된 뒤 마지막 값만 보낸다. */
    setState(scope, key, value) {
      if (stopped) return Promise.resolve({ ok: false, error: 'stopped' });
      return new Promise((resolve) => {
        const slot = `${scope}:${key}`;
        const previous = pendingState.get(slot);
        const waiters = previous ? previous.waiters : [];
        waiters.push(resolve);
        pendingState.set(slot, { scope, key, value, waiters });
        flushState();
      });
    },

    /** 다음 재연결부터 적용될 이름/메타 정보 변경 */
    updateProfile(next = {}) {
      if (typeof next.name === 'string') name = next.name;
      if ('meta' in next) meta = next.meta;
    },

    kick(targetClientId) {
      return new Promise((resolve) => socket.timeout(SEND_TIMEOUT_MS).emit('kick', { clientId: targetClientId }, (err, res) => resolve(err ? { ok: false, error: 'timeout' } : res)));
    },

    closeRoom() {
      return new Promise((resolve) => socket.timeout(SEND_TIMEOUT_MS).emit('close', {}, (err, res) => {
        stop('room_closed');
        resolve(err ? { ok: false, error: 'timeout' } : res);
      }));
    },

    close() { stop('closed'); },

    reconnect: wake,
  };
}

/**
 * 앱이 쓸 중계 주소. *.ssamflow.com에서는 앱 자기 주소의 /__relay 경로를 쓴다.
 * 일부 학교 학생 와이파이가 relay.ssamflow.com은 막고 앱 주소는 열어 주기 때문이다
 * (SsamFlow 게이트웨이가 이 경로를 중계 서버로 넘긴다). 그 밖(개발 환경 등)에서는 중계 서버에 바로 붙는다.
 */
export function relayUrlFor(location = globalThis.location) {
  const host = location?.hostname || '';
  if (host.endsWith('.ssamflow.com') && host !== 'relay.ssamflow.com') return `${location.origin}/__relay`;
  return 'https://relay.ssamflow.com';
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
