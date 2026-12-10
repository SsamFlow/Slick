// 히어로 장면: 모니터 1에서 글이 계속 쳐지는 동안 프리젠터·휴대폰 버튼으로 모니터 2 슬라이드가 넘어가요.
// 타이밍은 여기 한곳에 모아 둬요.
const TIMING = {
  typeMs: 85, // 글자 하나 치는 간격
  lineGapMs: 380, // 줄 바뀔 때 쉬는 시간
  pressEveryMs: 3000, // 버튼 누르는 간격
  pressHoldMs: 260, // 버튼이 눌려 있는 시간
  slideDelayMs: 160, // 누른 뒤 슬라이드가 넘어가기까지
  osdMs: 1300, // 넘김 알림이 떠 있는 시간
};

const LINES = [
  '3교시 과학 실험 준비',
  '- 비커, 스포이트, 리트머스 종이',
  '- 모둠별 관찰지 나눠 주기',
  '숙제 확인하고 다음 주 공지',
];

export function initScene(root, { animate = true } = {}) {
  const doc = root.querySelector('#doc');
  const deck = root.querySelector('#deck');
  const slides = Array.from(deck.children);
  const osd = root.querySelector('#osd');
  const osdNum = root.querySelector('#osd-num');
  const devices = [root.querySelector('#clicker'), root.querySelector('#phone')];

  const lineEls = LINES.map(() => {
    const p = document.createElement('p');
    doc.append(p);
    return p;
  });
  const caret = document.createElement('span');
  caret.className = 'caret';

  let slide = 0;
  let line = 0;
  let char = 0;
  let pressCount = 0;
  let typeTimer = 0;
  let pressTimer = 0;
  let running = false;
  const pending = new Set();

  function later(fn, ms) {
    const id = setTimeout(() => {
      pending.delete(id);
      fn();
    }, ms);
    pending.add(id);
  }

  function showSlide(index, direction = 1) {
    slides.forEach((el, i) => {
      el.classList.toggle('on', i === index);
      el.classList.toggle('before', direction > 0 ? i < index : i > index);
    });
    osdNum.textContent = `${index + 1} / ${slides.length}`;
  }

  function renderStatic() {
    lineEls.forEach((p, i) => (p.textContent = LINES[i]));
    lineEls[lineEls.length - 1].append(caret);
    slide = 1;
    showSlide(slide);
    osd.classList.add('on');
    root.classList.add('static');
  }

  function typeStep() {
    if (line >= LINES.length) {
      lineEls.forEach((p) => (p.textContent = ''));
      line = 0;
      char = 0;
    }
    char += 1;
    lineEls[line].textContent = LINES[line].slice(0, char);
    lineEls[line].append(caret);
    let wait = TIMING.typeMs;
    if (char >= LINES[line].length) {
      line += 1;
      char = 0;
      wait = line >= LINES.length ? TIMING.lineGapMs * 4 : TIMING.lineGapMs;
    }
    typeTimer = setTimeout(typeStep, wait);
  }

  function press() {
    const device = devices[pressCount % devices.length];
    pressCount += 1;
    device.classList.add('press');
    later(() => device.classList.remove('press'), TIMING.pressHoldMs);
    later(() => {
      slide = (slide + 1) % slides.length;
      showSlide(slide, slide === 0 ? -1 : 1);
      osd.classList.remove('on');
      void osd.offsetWidth; // 알림 애니메이션을 처음부터 다시 시작
      osd.classList.add('on');
      later(() => osd.classList.remove('on'), TIMING.osdMs);
    }, TIMING.slideDelayMs);
  }

  function start() {
    if (running) return;
    running = true;
    if (root.classList.contains('static')) {
      root.classList.remove('static');
      osd.classList.remove('on');
      lineEls.forEach((p) => (p.textContent = ''));
      line = 0;
      char = 0;
    }
    typeStep();
    pressTimer = setInterval(press, TIMING.pressEveryMs);
  }

  function stop() {
    running = false;
    clearTimeout(typeTimer);
    clearInterval(pressTimer);
    pending.forEach(clearTimeout);
    pending.clear();
    devices.forEach((d) => d.classList.remove('press'));
  }

  function freeze() {
    stop();
    renderStatic();
  }

  if (animate) showSlide(0);
  else renderStatic();
  return { start, stop, freeze };
}
