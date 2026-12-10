import { FEATURES } from './features.js';
import { initScene } from './scene.js';

/* global __SCREENS__ */
const SCREENS = __SCREENS__;
const STEP_MS = 2000;

const reduceMotion = window.matchMedia('(prefers-reduced-motion: reduce)');
const prefersDark = window.matchMedia('(prefers-color-scheme: dark)');

/* ---------- 방문자 운영체제 ---------- */
function detectOs() {
  const platform = (navigator.userAgentData?.platform || navigator.platform || '').toLowerCase();
  const ua = navigator.userAgent.toLowerCase();
  const touch = navigator.maxTouchPoints > 1;
  if (/android|iphone|ipad|ipod/.test(ua) || (touch && /mac/.test(platform + ua))) return 'mobile';
  if (/win/.test(platform) || /windows/.test(ua)) return 'windows';
  if (/mac/.test(platform) || /mac os/.test(ua)) return 'mac';
  return 'other';
}
const visitorOs = detectOs();

const dlHint = document.getElementById('dl-hint');
for (const link of document.querySelectorAll('.dl')) {
  const primary = link.dataset.os === visitorOs;
  link.classList.toggle('primary', primary);
  if (primary) link.parentElement.prepend(link);
}
if (visitorOs === 'mobile') {
  dlHint.textContent = 'PC에서 받아 설치해요 · 휴대폰은 리모컨으로 써요';
}

/* ---------- 히어로 장면 ---------- */
const sceneEl = document.getElementById('scene');
const scene = initScene(sceneEl, { animate: !reduceMotion.matches });
let sceneVisible = true;
function syncScene() {
  if (reduceMotion.matches) return scene.freeze();
  if (sceneVisible && !document.hidden) scene.start();
  else scene.stop();
}
new IntersectionObserver(([entry]) => {
  sceneVisible = entry.isIntersecting;
  syncScene();
}).observe(sceneEl);
document.addEventListener('visibilitychange', () => {
  syncScene();
  syncSteps();
});
reduceMotion.addEventListener('change', () => {
  syncScene();
  syncSteps();
});

/* ---------- 스크린샷 ---------- */
const hasWindows = SCREENS.windows.length > 0;
let shotOs = hasWindows && visitorOs === 'windows' ? 'windows' : 'mac';

function shotSources(name, os = shotOs) {
  const list = SCREENS[os];
  if (!list.includes(name)) os = 'mac';
  const base = `/screens/${os}/${name}`;
  const dark = SCREENS[os].includes(`${name}-dark`) ? `${base}-dark.webp` : null;
  return { light: `${base}.webp`, dark };
}

function pictureHtml(name, index) {
  const { light, dark } = shotSources(name);
  return `<picture class="shot-pic" data-index="${index}">${
    dark ? `<source media="(prefers-color-scheme: dark)" srcset="${dark}">` : ''
  }<img src="${light}" alt="" loading="lazy" decoding="async"></picture>`;
}

/* ---------- 기능 탭 ---------- */
const tabsEl = document.getElementById('tabs');
const panelsEl = document.getElementById('panels');

const CURSOR_SVG =
  '<svg class="fake-cursor" viewBox="0 0 24 24" aria-hidden="true"><path d="M5 3v16l4.2-4 2.7 6 2.6-1.1-2.7-6H18z"/></svg>';

// 지금 보는 OS에 강조 위치가 있는 단계만 돌려요.
function stepsFor(feature) {
  return feature.steps.filter((s) => s.marks?.[shotOs]);
}

function shotNames(feature) {
  return [...new Set(stepsFor(feature).map((s) => s.shot))];
}

function panelVisual(feature) {
  const names = shotNames(feature);
  return `<button type="button" class="shot" aria-label="«${feature.title}» 화면 크게 보기">
      <span class="shot-stack">${names.map(pictureHtml).join('')}
        <span class="mark" aria-hidden="true"></span>${CURSOR_SVG}
      </span>
      <span class="zoom-hint" aria-hidden="true"><svg viewBox="0 0 24 24"><path d="M15 3h6v6M9 21H3v-6M21 3l-7 7M3 21l7-7"/></svg></span>
    </button>`;
}

FEATURES.forEach((f, i) => {
  const tab = document.createElement('button');
  tab.type = 'button';
  tab.setAttribute('role', 'tab');
  tab.id = `tab-${f.id}`;
  tab.className = 'tab';
  tab.textContent = f.tab;
  tab.setAttribute('aria-controls', `panel-${f.id}`);
  tab.setAttribute('aria-selected', String(i === 0));
  tab.tabIndex = i === 0 ? 0 : -1;
  tabsEl.append(tab);

  const panel = document.createElement('div');
  panel.setAttribute('role', 'tabpanel');
  panel.id = `panel-${f.id}`;
  panel.className = 'panel';
  panel.setAttribute('aria-labelledby', tab.id);
  panel.hidden = i !== 0;
  panel.innerHTML = `<div class="panel-text"><h3>${f.title}</h3><p>${f.desc}</p></div>
    <div class="panel-visual">${panelVisual(f)}</div>`;
  panelsEl.append(panel);
});

const tabs = Array.from(tabsEl.children);
let activeIndex = 0;
let stepIndex = 0;
let stepTimer = 0;
let featuresVisible = false;

function activePanel() {
  return panelsEl.children[activeIndex];
}

function applyStep(animate) {
  const feature = FEATURES[activeIndex];
  const panel = activePanel();
  const steps = stepsFor(feature);
  if (!steps.length) return;
  const step = steps[stepIndex % steps.length];
  const names = shotNames(feature);
  panel.querySelectorAll('.shot-pic').forEach((pic) => {
    pic.classList.toggle('on', names[Number(pic.dataset.index)] === step.shot);
  });
  const mark = panel.querySelector('.mark');
  const cursor = panel.querySelector('.fake-cursor');
  const rect = step.marks?.[shotOs];
  mark.classList.toggle('on', Boolean(rect));
  cursor.classList.toggle('on', Boolean(rect) && animate);
  if (!rect) return;
  mark.style.left = `${rect.x}%`;
  mark.style.top = `${rect.y}%`;
  mark.style.width = `${rect.w}%`;
  mark.style.height = `${rect.h}%`;
  cursor.style.left = `${rect.x + rect.w * 0.62}%`;
  cursor.style.top = `${rect.y + rect.h * 0.55}%`;
  if (animate) {
    mark.classList.remove('pulse');
    cursor.classList.remove('click');
    void mark.offsetWidth;
    mark.classList.add('pulse');
    setTimeout(() => cursor.classList.add('click'), 650);
  }
}

function syncSteps() {
  clearInterval(stepTimer);
  const animate = !reduceMotion.matches && featuresVisible && !document.hidden;
  if (reduceMotion.matches) stepIndex = 0;
  applyStep(animate);
  if (animate && stepsFor(FEATURES[activeIndex]).length > 1) {
    stepTimer = setInterval(() => {
      stepIndex += 1;
      applyStep(true);
    }, STEP_MS);
  }
}

function selectTab(index, focus = false) {
  tabs[activeIndex].setAttribute('aria-selected', 'false');
  tabs[activeIndex].tabIndex = -1;
  activePanel().hidden = true;
  activeIndex = index;
  stepIndex = 0;
  tabs[index].setAttribute('aria-selected', 'true');
  tabs[index].tabIndex = 0;
  activePanel().hidden = false;
  if (focus) tabs[index].focus();
  tabs[index].scrollIntoView({ block: 'nearest', inline: 'nearest', behavior: reduceMotion.matches ? 'auto' : 'smooth' });
  syncSteps();
}

tabsEl.addEventListener('click', (e) => {
  const index = tabs.indexOf(e.target.closest('.tab'));
  if (index >= 0) selectTab(index);
});
tabsEl.addEventListener('keydown', (e) => {
  const keys = { ArrowRight: 1, ArrowLeft: -1, Home: 'first', End: 'last' };
  if (!(e.key in keys)) return;
  e.preventDefault();
  const k = keys[e.key];
  const next = k === 'first' ? 0 : k === 'last' ? tabs.length - 1 : (activeIndex + k + tabs.length) % tabs.length;
  selectTab(next, true);
});

new IntersectionObserver(([entry]) => {
  featuresVisible = entry.isIntersecting;
  syncSteps();
}).observe(panelsEl);

/* ---------- 맥/Windows 스크린샷 전환 ---------- */
const osSwitch = document.getElementById('os-switch');
osSwitch.hidden = !hasWindows;
function renderShots() {
  FEATURES.forEach((f, i) => {
    const stack = panelsEl.children[i].querySelector('.shot-stack');
    stack.querySelectorAll('.shot-pic').forEach((p) => p.remove());
    stack.insertAdjacentHTML('afterbegin', shotNames(f).map(pictureHtml).join(''));
  });
  for (const b of osSwitch.querySelectorAll('button')) {
    b.setAttribute('aria-checked', String(b.dataset.shotOs === shotOs));
  }
  // 그림이 통째로 바뀌니 테두리·커서는 미끄러지지 않고 바로 새 자리로 가요.
  const moving = panelsEl.querySelectorAll('.mark, .fake-cursor');
  moving.forEach((el) => (el.style.transition = 'none'));
  syncSteps();
  void panelsEl.offsetWidth;
  moving.forEach((el) => (el.style.transition = ''));
}
osSwitch.addEventListener('click', (e) => {
  const os = e.target.closest('button')?.dataset.shotOs;
  if (!os || os === shotOs) return;
  shotOs = os;
  stepIndex = 0;
  renderShots();
});
if (shotOs !== 'mac') renderShots();
else syncSteps();

/* ---------- 모달 ---------- */
const FOCUSABLE = 'a[href], button:not([disabled]), [tabindex]:not([tabindex="-1"])';

function setupDialog(dialog) {
  let opener = null;
  dialog.addEventListener('close', () => opener?.focus());
  // 포커스 가두기: Tab이 창 밖(브라우저 주소창 포함)으로 나가지 않고 창 안에서 돌아요.
  dialog.addEventListener('keydown', (e) => {
    if (e.key !== 'Tab') return;
    const items = [...dialog.querySelectorAll(FOCUSABLE)].filter((el) => el.getClientRects().length > 0);
    if (!items.length) return;
    const first = items[0];
    const last = items[items.length - 1];
    const at = document.activeElement;
    if (e.shiftKey && (at === first || at === dialog || !dialog.contains(at))) {
      e.preventDefault();
      last.focus();
    } else if (!e.shiftKey && document.activeElement === last) {
      e.preventDefault();
      first.focus();
    }
  });
  dialog.addEventListener('click', (e) => {
    if (e.target.closest('[data-close]')) dialog.close();
  });
  if (!('closedBy' in HTMLDialogElement.prototype)) {
    const outside = (e) => {
      const r = dialog.getBoundingClientRect();
      return e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom;
    };
    let pressedOutside = false;
    dialog.addEventListener('pointerdown', (e) => (pressedOutside = outside(e)));
    dialog.addEventListener('pointerup', (e) => {
      if (pressedOutside && outside(e)) dialog.close();
    });
  }
  return (from) => {
    opener = from;
    dialog.showModal();
  };
}

const lightbox = document.getElementById('lightbox');
const lightboxImg = document.getElementById('lightbox-img');
const lightboxTitle = document.getElementById('lightbox-title');
const openLightbox = setupDialog(lightbox);
panelsEl.addEventListener('click', (e) => {
  const button = e.target.closest('.shot');
  if (!button) return;
  const pic = button.querySelector('.shot-pic.on img') || button.querySelector('img');
  const feature = FEATURES[activeIndex];
  lightboxImg.src = pic.currentSrc || pic.src;
  lightboxImg.alt = `${feature.title} — Slick ${shotOs === 'windows' ? 'Windows' : '맥'} 화면`;
  lightboxTitle.textContent = feature.title;
  openLightbox(button);
});

/* ---------- 설치 안내 ---------- */
// 받기 단추·포터블 링크는 다운로드를 그대로 시작하고(기본 동작을 막지 않음) 같은 때 안내 창을 열어요.
const install = document.getElementById('install');
const openInstallDialog = setupDialog(install);
const installBody = install.querySelector('.install-body');
const dlStarted = document.getElementById('dl-started');
const guideTabs = Array.from(document.querySelectorAll('#guide-tabs [role="tab"]'));
const GUIDE_TITLES = { windows: 'Windows 설치 안내', portable: '포터블 안내', mac: '맥 설치 안내' };

function showGuide(kind, focus = false) {
  for (const tab of guideTabs) {
    const on = tab.dataset.guide === kind;
    tab.setAttribute('aria-selected', String(on));
    tab.tabIndex = on ? 0 : -1;
    document.getElementById(`guide-${tab.dataset.guide}`).hidden = !on;
    if (on && focus) tab.focus();
  }
  document.getElementById('install-title').textContent = GUIDE_TITLES[kind];
  installBody.scrollTop = 0;
}

document.getElementById('guide-tabs').addEventListener('click', (e) => {
  const tab = e.target.closest('[role="tab"]');
  if (tab) showGuide(tab.dataset.guide);
});
document.getElementById('guide-tabs').addEventListener('keydown', (e) => {
  const step = { ArrowRight: 1, ArrowLeft: -1 }[e.key];
  if (!step) return;
  e.preventDefault();
  const i = guideTabs.findIndex((t) => t.getAttribute('aria-selected') === 'true');
  showGuide(guideTabs[(i + step + guideTabs.length) % guideTabs.length].dataset.guide, true);
});

for (const el of document.querySelectorAll('[data-install]')) {
  el.addEventListener('click', (e) => {
    const isLink = el.tagName === 'A';
    // 새 탭·창으로 여는 클릭은 그대로 둬요.
    if (isLink && (e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey)) return;
    dlStarted.hidden = !isLink;
    showGuide(el.dataset.install);
    openInstallDialog(el);
    // 닫기 단추에 굵은 포커스 테두리가 먼저 보이지 않게 창 자체에 포커스를 둬요(Tab을 누르면 닫기 단추부터).
    install.focus();
  });
}

// 방문자 OS의 안내 단추를 앞에 둬요.
if (visitorOs === 'mac') {
  const helpBtns = document.getElementById('help-btns');
  helpBtns.prepend(document.getElementById('install-mac-btn'));
}

// 어두운 모드가 바뀌면 열린 큰 그림도 맞춰요.
prefersDark.addEventListener('change', () => {
  if (!lightbox.open) return;
  const pic = activePanel().querySelector('.shot-pic.on img');
  if (pic) requestAnimationFrame(() => (lightboxImg.src = pic.currentSrc || pic.src));
});
