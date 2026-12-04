// 기능 탭 내용. 스크린샷은 public/screens/<os>/<이름>.webp (어두운 모드는 <이름>-dark.webp).
// marks 는 스크린샷 원본 크기에 대한 % 위치(x, y, w, h)예요. OS마다 따로 쟀어요(12-04 새 렌더 기준).
//   맥: 설정 1520×1148, QR 680×804, 알림 1040×400 / Windows: 설정 1520×1164, QR 680×828, 알림 1040×400
//   맥 «무엇을 넘길까요?»는 2×2 카드, Windows는 카드 3개 한 줄이에요.
// 지금 보는 OS의 mark가 없는 단계는 건너뛰어요(예: Keynote 카드는 맥만).
// 한 기능 안에서 같은 OS의 단계들은 크기가 같은 스크린샷만 써야 해요(테두리 %가 첫 그림 기준이라).
// 단계를 더하거나 빼면 scripts/capture.sh 의 MAC/WIN 단계 수도 같이 고쳐요.
const R = (x, y, w, h) => ({ x, y, w, h });

export const FEATURES = [
  {
    id: 'focus',
    tab: '포커스 그대로',
    title: '쓰던 창은 그대로, 슬라이드만 넘어가요',
    desc: '모니터 1에서 글을 쓰거나 검색하던 창을 빼앗지 않아요. 넘길 때마다 작업 화면 구석에 작은 알림이 떠서 청중 몰래 확인해요.',
    steps: [
      { shot: 'settings-display', marks: { mac: R(28.4, 75.5, 68.0, 8.6) } },
      { shot: 'settings-display', marks: { mac: R(28.4, 84.1, 68.0, 8.6) } },
      { shot: 'osd', marks: { windows: R(73.6, 72.8, 23.3, 19.0) } },
    ],
  },
  {
    id: 'apps',
    tab: '발표 프로그램',
    title: 'PowerPoint, Keynote, 웹 슬라이드',
    desc: 'PowerPoint 슬라이드 쇼를 바로 넘기고, 구글 슬라이드·Canva는 Slick 창에 띄워 넘겨요. Keynote는 맥에서 써요.',
    steps: [
      { shot: 'settings-display', marks: { mac: R(28.4, 28.0, 33.4, 9.2), windows: R(28.1, 30.5, 20.9, 18.1) } },
      { shot: 'settings-display', marks: { mac: R(63.0, 28.0, 33.3, 9.2) } },
      { shot: 'settings-display', marks: { mac: R(28.4, 38.8, 33.4, 9.2), windows: R(50.2, 30.5, 20.9, 18.1) } },
    ],
  },
  {
    id: 'other',
    tab: '다른 프로그램',
    title: 'PDF·Canva·구글 슬라이드를 브라우저에 띄워도 넘겨요',
    desc: '발표 모니터에 띄운 PDF, 브라우저 발표 창에 PageDown·PageUp을 보내요. 쓰던 창은 그대로예요.',
    steps: [
      { shot: 'settings-display', marks: { mac: R(63.0, 38.8, 33.3, 9.2), windows: R(72.4, 30.5, 21.9, 18.1) } },
    ],
  },
  {
    id: 'keys',
    tab: '프리젠터 키',
    title: '쓰던 프리젠터를 그대로 등록해요',
    desc: '«키 추가»를 누른 뒤 프리젠터 버튼을 한 번 누르면 바로 들어가요.',
    steps: [
      { shot: 'settings-keys', marks: { mac: R(28.3, 54.6, 68.1, 6.6), windows: R(28.1, 58.5, 68.6, 6.7) } },
      { shot: 'settings-keys-listening', marks: { mac: R(28.3, 54.6, 68.1, 9.4), windows: R(28.1, 58.5, 68.6, 11.0) } },
    ],
  },
  {
    id: 'phone',
    tab: '휴대폰 리모컨',
    title: 'QR만 찍으면 휴대폰이 리모컨',
    desc: '앱을 깔지 않아도 돼요. 휴대폰 카메라로 QR을 찍으면 리모컨이 열려요.',
    steps: [
      { shot: 'qr', marks: { mac: R(17.8, 13.9, 64.3, 54.5), windows: R(17.8, 14.1, 64.3, 52.9) } },
      { shot: 'qr', marks: { mac: R(31.2, 70.9, 37.6, 6.8), windows: R(31.2, 71.5, 37.4, 6.0) } },
    ],
  },
  {
    id: 'monitor',
    tab: '모니터 지정',
    title: '발표할 모니터를 골라요',
    desc: '모니터 그림을 눌러 발표 화면을 정해요. 웹 슬라이드도 그 모니터에 떠요. «화면 번호 보기»를 누르면 모니터마다 번호가 떠요. Windows에서는 PowerPoint 쇼도 고른 모니터로 옮길 수 있어요.',
    steps: [
      { shot: 'settings-display', marks: { mac: R(46.1, 54.4, 32.6, 14.8), windows: R(34.3, 59.8, 53.8, 24.4) } },
      { shot: 'settings-display', marks: { mac: R(86.6, 50.0, 10.3, 3.5), windows: R(82.8, 53.3, 10.5, 3.6) } },
    ],
  },
  {
    id: 'update',
    tab: '자동 업데이트',
    title: '새 버전은 알아서 받아요',
    desc: '새 버전을 미리 받아 두었다가 발표가 끝나면 바꿔요. 발표 중에는 건드리지 않아요.',
    steps: [
      { shot: 'settings-general', marks: { mac: R(28.4, 58.6, 68.0, 16.4), windows: R(28.1, 26.5, 66.3, 36.6) } },
      { shot: 'settings-general', marks: { mac: R(28.4, 66.8, 68.0, 8.2), windows: R(29.3, 53.4, 63.8, 6.9) } },
    ],
  },
];
