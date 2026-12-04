// 기능 탭 내용. 스크린샷은 public/screens/<os>/<이름>.webp (어두운 모드는 <이름>-dark.webp).
// marks 는 스크린샷 원본 크기에 대한 % 위치(x, y, w, h)예요. OS마다 따로 쟀어요(12-04 새 렌더 기준).
//   맥: 설정 1520×1148, QR 680×804, 알림 1040×400 / Windows: 설정 1520×1164, QR 680×834, 알림 1040×400
//   발표 대상은 맥에서 3개(PowerPoint·Keynote·다른 프로그램), Windows에서 2개(PowerPoint·다른 프로그램)예요.
// 지금 보는 OS의 mark가 없는 단계는 건너뛰어요(예: Keynote 카드는 맥만).
// 한 기능 안에서 같은 OS의 단계들은 크기가 같은 스크린샷만 써야 해요(테두리 %가 첫 그림 기준이라).
// 단계를 더하거나 빼면 scripts/capture.sh 의 MAC/WIN 단계 수도 같이 고쳐요.
const R = (x, y, w, h) => ({ x, y, w, h });

export const FEATURES = [
  {
    id: 'focus',
    tab: '포커스 그대로',
    title: '쓰던 창은 그대로, 슬라이드만 넘어가요',
    desc: 'PowerPoint·Keynote를 넘길 때 글을 쓰거나 검색하던 창의 포커스를 유지해요. 넘길 때마다 작업 화면 구석에 작은 알림이 떠요.',
    steps: [
      { shot: 'settings-display', marks: { mac: R(28.3, 75.4, 68.2, 9.1) } },
      { shot: 'settings-display', marks: { mac: R(28.3, 84.5, 68.2, 8.9) } },
      { shot: 'osd', marks: { windows: R(73.5, 72.5, 23.6, 19.8) } },
    ],
  },
  {
    id: 'apps',
    tab: '발표 프로그램',
    title: 'PowerPoint · Keynote',
    desc: 'Windows와 맥에서 PowerPoint 슬라이드 쇼를 바로 넘겨요. 맥에서는 Keynote 발표도 넘길 수 있어요.',
    steps: [
      { shot: 'settings-display', marks: { mac: R(28.2, 27.7, 33.8, 9.8), windows: R(28.0, 30.4, 32.1, 18.2) } },
      { shot: 'settings-display', marks: { mac: R(62.9, 27.9, 33.6, 9.4) } },
    ],
  },
  {
    id: 'other',
    tab: '다른 프로그램',
    title: 'PDF·Canva·구글 슬라이드도 넘겨요',
    desc: 'PDF나 브라우저 발표 창에 PageDown·PageUp을 보내요. 기본값인 «확실하게»는 발표 창으로 포커스를 잠깐 옮겼다가 되돌려요. «조용히»를 쓰면 작업 창의 포커스를 유지해요.<br>주소만 넣어 Slick 창에 띄울 수도 있어요.',
    steps: [
      { shot: 'settings-display-other', marks: { mac: R(28.2, 38.5, 68.4, 9.8), windows: R(61.2, 30.4, 33.2, 18.2) } },
      { shot: 'settings-display-other', marks: { mac: R(28.3, 72.0, 68.2, 8.4), windows: R(29.1, 88.9, 64.2, 6.2) } },
      { shot: 'settings-display-other', marks: { mac: R(28.3, 88.6, 68.2, 8.9) } },
    ],
  },
  {
    id: 'keys',
    tab: '프리젠터 키',
    title: '쓰던 프리젠터를 그대로 등록해요',
    desc: '«키 추가»를 누른 뒤 프리젠터 버튼을 한 번 누르면 바로 들어가요.',
    steps: [
      { shot: 'settings-keys', marks: { mac: R(28.3, 54.5, 68.2, 6.8), windows: R(28.0, 58.4, 68.7, 6.9) } },
      { shot: 'settings-keys-listening', marks: { mac: R(28.3, 54.5, 68.2, 9.6), windows: R(28.0, 58.4, 68.7, 11.2) } },
    ],
  },
  {
    id: 'phone',
    tab: '휴대폰 리모컨',
    title: 'QR만 찍으면 휴대폰이 리모컨',
    desc: 'PC에서 QR 창을 처음 열 때 연결을 시작해요. 휴대폰 카메라로 QR을 찍으면 앱 설치 없이 리모컨이 열려요.',
    steps: [
      { shot: 'qr', marks: { mac: R(17.6, 13.8, 64.7, 54.7), windows: R(17.6, 13.9, 64.7, 52.8) } },
      { shot: 'qr', marks: { mac: R(27.2, 71.5, 45.7, 5.8), windows: R(26.8, 71.0, 46.5, 6.7) } },
    ],
  },
  {
    id: 'monitor',
    tab: '모니터 지정',
    title: '발표할 모니터를 골라요',
    desc: '모니터 그림을 눌러 발표 화면을 정해요. «주소로 직접 띄우기»로 연 발표 창도 그 모니터에 떠요. «화면 번호 보기»를 누르면 모니터마다 번호가 떠요. Windows에서는 PowerPoint 쇼도 고른 모니터로 옮길 수 있어요.',
    steps: [
      { shot: 'settings-display', marks: { mac: R(46.2, 54.4, 32.3, 14.8), windows: R(34.3, 59.8, 53.8, 24.4) } },
      { shot: 'settings-display', marks: { mac: R(86.7, 49.2, 10.3, 4.8), windows: R(82.8, 52.7, 10.6, 4.9) } },
    ],
  },
  {
    id: 'update',
    tab: '자동 업데이트',
    title: '새 버전은 알아서 받아요',
    desc: '새 버전을 미리 받아 두었다가 발표가 끝나면 바꿔요. 발표 중에는 건드리지 않아요.',
    steps: [
      { shot: 'settings-general', marks: { mac: R(28.3, 61.0, 68.2, 9.2), windows: R(28.0, 39.5, 66.4, 36.8) } },
      { shot: 'settings-general', marks: { mac: R(28.3, 70.1, 68.2, 9.1), windows: R(29.9, 67.1, 62.4, 5.7) } },
    ],
  },
];
