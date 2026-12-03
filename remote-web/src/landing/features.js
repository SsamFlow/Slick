// 기능 탭 내용. 스크린샷은 public/screens/<os>/<이름>.webp (어두운 모드는 <이름>-dark.webp).
// marks 는 스크린샷 원본 크기에 대한 % 위치(x, y, w, h)예요. OS마다 따로 쟀어요.
//   맥: 설정 1520×1148, QR 680×804, 알림 1040×400 / Windows: 설정 1520×1164, QR 680×828, 알림 1040×400
// 지금 보는 OS의 mark가 없는 단계는 건너뛰어요(예: Keynote 카드는 맥만).
// 한 기능 안에서 같은 OS의 단계들은 크기가 같은 스크린샷만 써야 해요(테두리 %가 첫 그림 기준이라).
const R = (x, y, w, h) => ({ x, y, w, h });

export const FEATURES = [
  {
    id: 'focus',
    tab: '포커스 그대로',
    title: '쓰던 창은 그대로, 슬라이드만 넘어가요',
    desc: '모니터 1에서 글을 쓰거나 검색하던 창을 빼앗지 않아요. 넘길 때마다 작업 화면 구석에 작은 알림이 떠서 청중 몰래 확인해요.',
    steps: [
      { shot: 'settings-display', marks: { mac: R(28.3, 68.6, 68.1, 9.0) } },
      { shot: 'settings-display', marks: { mac: R(28.3, 77.6, 68.1, 9.1) } },
      { shot: 'osd', marks: { windows: R(73.6, 72.8, 23.3, 19.0) } },
    ],
  },
  {
    id: 'apps',
    tab: 'PowerPoint · Keynote · 웹',
    title: 'PowerPoint, Keynote, 웹 슬라이드',
    desc: '구글 슬라이드나 Canva처럼 웹에서 하는 발표도 넘겨요. Keynote는 맥에서 써요.',
    steps: [
      { shot: 'settings-display', marks: { mac: R(28.3, 27.9, 21.8, 10.5), windows: R(28.1, 30.5, 32.0, 8.8) } },
      { shot: 'settings-display', marks: { mac: R(51.5, 27.9, 21.7, 10.5) } },
      { shot: 'settings-display', marks: { mac: R(74.7, 27.9, 21.7, 10.5), windows: R(61.3, 30.5, 33.0, 8.8) } },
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
      { shot: 'settings-display', marks: { mac: R(42.8, 44.6, 38.9, 17.8), windows: R(34.2, 50.5, 53.9, 24.4) } },
      { shot: 'settings-display', marks: { mac: R(86.4, 40.1, 10.5, 3.8), windows: R(82.6, 43.6, 10.8, 4.2) } },
      { shot: 'settings-display', marks: { windows: R(28.1, 77.9, 66.3, 9.8) } },
    ],
  },
  {
    id: 'update',
    tab: '자동 업데이트',
    title: '새 버전은 알아서 받아요',
    desc: '새 버전을 미리 받아 두었다가 발표가 끝나면 바꿔요. 발표 중에는 건드리지 않아요.',
    steps: [
      { shot: 'settings-general', marks: { mac: R(28.3, 61.0, 68.1, 18.3), windows: R(28.1, 26.5, 68.6, 36.6) } },
      { shot: 'settings-general', marks: { mac: R(28.3, 70.2, 68.1, 9.1), windows: R(29.3, 53.3, 66.1, 7.3) } },
    ],
  },
];
