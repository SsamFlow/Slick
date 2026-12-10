import { createRelay, getOrCreateClientId, relayUrlFor, setRelayDefaults } from './lib/relay-client.js';

// 이 앱 처리방침에는 예비 중계(Cloudflare Durable Object)가 아직 없어 직통 rt·게이트웨이만 쓴다.
setRelayDefaults({ fallback: false });

const APP_ID = 'slick';
const STORAGE_ROOM_KEY = 'slick:lastRoom';
const RELAY_URL = import.meta.env.VITE_RELAY_URL || relayUrlFor();

const statusDot = document.getElementById('status-dot');
const statusText = document.getElementById('status-text');
const slideInfo = document.getElementById('slide-info');
const reconnectBtn = document.getElementById('reconnect-btn');
const roomBtn = document.getElementById('room-btn');
const roomDialog = document.getElementById('room-dialog');
const roomForm = document.getElementById('room-form');
const roomInput = document.getElementById('room-input');
const dialogCancel = document.getElementById('dialog-cancel');
const blackBtn = document.getElementById('btn-black');
const toggleBtn = document.getElementById('btn-toggle');
const actionButtons = Array.from(document.querySelectorAll('[data-action]'));

const devYear = 2026;
const currentYear = new Date().getFullYear();
const yearSpan = document.getElementById('current-year');
if (yearSpan && currentYear > devYear) {
  yearSpan.textContent = `–${currentYear}`;
}

if (!('closedBy' in HTMLDialogElement.prototype)) {
  const outside = (e, dialog) => {
    const r = dialog.getBoundingClientRect();
    return e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom;
  };
  let pressedOutside = false;
  roomDialog.addEventListener('pointerdown', (e) => { pressedOutside = outside(e, roomDialog); });
  roomDialog.addEventListener('pointerup', (e) => {
    if (pressedOutside && outside(e, roomDialog)) roomDialog.close();
  });
}

let relay = null;
let hostOnline = false;
let currentRoom = resolveInitialRoom();

function resolveInitialRoom() {
  // 예전 버전이 휴대폰에 계속 남겨 두던 방 코드는 지워요.
  try { localStorage.removeItem(STORAGE_ROOM_KEY); } catch {}
  const hashParams = new URLSearchParams(window.location.hash.slice(1));
  const fromUrl = (hashParams.get('r') || new URLSearchParams(window.location.search).get('r'))?.trim();
  if (fromUrl) {
    sessionStorage.setItem(STORAGE_ROOM_KEY, fromUrl);
    return fromUrl;
  }
  return sessionStorage.getItem(STORAGE_ROOM_KEY) || '';
}

function setButtonsEnabled(enabled) {
  for (const btn of actionButtons) {
    btn.disabled = !enabled;
  }
}

function applyRoomStatus(status) {
  if (!status) {
    slideInfo.textContent = hostOnline ? 'PC 연결됨' : 'PC 연결 대기';
    return;
  }
  const modeLabel = { webslide: '웹 슬라이드', other: '다른 프로그램', keynote: 'Keynote' }[status.mode] || 'PowerPoint';
  const activeLabel = status.active === false ? '일시정지' : '활성';
  const slideLabel = status.slide ? ` · ${status.slide}` : '';
  slideInfo.textContent = `${modeLabel} (${activeLabel})${slideLabel}`;

  blackBtn.classList.toggle('active', Boolean(status.isBlack));
  toggleBtn.classList.toggle('active', status.active === false);
  toggleBtn.textContent = status.active === false ? '재개하기' : '일시정지';
}

function updateBadge(connStatus) {
  statusDot.classList.remove('online', 'error');

  if (!currentRoom) {
    statusText.textContent = '연결 코드 필요';
    slideInfo.textContent = 'QR 코드를 스캔하거나 코드를 입력하세요';
    setButtonsEnabled(false);
    return;
  }

  if (connStatus === 'connected') {
    if (hostOnline) {
      statusDot.classList.add('online');
      statusText.textContent = '연결됨';
      setButtonsEnabled(true);
    } else {
      statusText.textContent = 'PC 대기 중';
      setButtonsEnabled(false);
    }
    return;
  }

  if (connStatus === 'stopped') {
    statusDot.classList.add('error');
    statusText.textContent = '연결 종료됨';
    setButtonsEnabled(false);
    return;
  }

  statusText.textContent = '다시 연결 중...';
  setButtonsEnabled(false);
}

function connectToRoom(room) {
  if (relay) {
    relay.close();
    relay = null;
  }

  currentRoom = room.trim();
  if (!currentRoom) {
    updateBadge('stopped');
    roomDialog.showModal();
    return;
  }

  sessionStorage.setItem(STORAGE_ROOM_KEY, currentRoom);
  const nextUrl = new URL(window.location.href);
  nextUrl.searchParams.delete('r');
  nextUrl.hash = 'r=' + encodeURIComponent(currentRoom);
  window.history.replaceState({}, '', nextUrl);

  hostOnline = false;
  updateBadge('connecting');

  relay = createRelay({
    url: RELAY_URL,
    app: APP_ID,
    room: currentRoom,
    role: 'member',
    clientId: getOrCreateClientId(`${APP_ID}:remote`),
    name: '모바일 리모컨',
  });

  relay.on('status', (s) => updateBadge(s));
  relay.on('welcome', (w) => {
    hostOnline = Boolean(w.hostOnline);
    applyRoomStatus(w.state?.status);
    updateBadge(relay.status);
  });
  relay.on('host', (h) => {
    hostOnline = Boolean(h.online);
    updateBadge(relay.status);
  });
  relay.on('state', (change) => {
    if (change.scope === 'room' && change.key === 'status') {
      applyRoomStatus(change.value);
    }
  });
  relay.on('fatal', () => updateBadge('stopped'));
}

async function sendAction(action) {
  if (!relay || !hostOnline) return;
  if (navigator.vibrate) navigator.vibrate(20);
  await relay.send('host', 'cmd', { action }, { waitAck: true });
}

for (const btn of actionButtons) {
  btn.addEventListener('click', () => {
    const action = btn.dataset.action;
    if (action) sendAction(action);
  });
}

reconnectBtn.addEventListener('click', () => {
  if (relay) relay.reconnect();
  else if (currentRoom) connectToRoom(currentRoom);
});

roomBtn.addEventListener('click', () => {
  roomInput.value = currentRoom;
  roomDialog.showModal();
});

dialogCancel.addEventListener('click', () => roomDialog.close());

roomForm.addEventListener('submit', () => {
  const code = roomInput.value.trim();
  if (code) connectToRoom(code);
});

connectToRoom(currentRoom);
