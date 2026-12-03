# Slick

모니터 1에서 다른 작업을 방해받지 않고 모니터 2의 프레젠테이션 슬라이드를 제어하는 Windows 트레이 상주 도구입니다.

## 주요 기능
- **시스템 트레이 상주**: 좌클릭 한 번으로 즉시 `활성 ↔ 일시정지` 전환 (`Ctrl + Alt + P` 전역 단축키 지원)
- **포커스 유지 슬라이드 제어**:
  - **PowerPoint COM 제어**: 활성 창 포커스를 뺏지 않고 슬라이드 쇼 이동 및 블랙스크린 전환
  - **웹 슬라이드 뷰어**: 모니터 2에 포커스 비침투(`WS_EX_NOACTIVATE`) WebView2 창을 띄워 구글 슬라이드·Canva·웹 발표 제어
- **프리젠터 키 매핑 및 연타 방지**: 키 감지 추가, `Ctrl/Alt` 단축키 자동 통과, 디바운스 설정
- **모바일 QR 보조 리모컨**: `ssamflow-relay`를 통해 스마트폰 QR 스캔만으로 실시간 원격 제어

## 설치 및 실행
1. [Releases](https://github.com/SsamFlow/Slick/releases) 페이지에서 `Slick.exe`를 내려받아 실행합니다.
2. 작업 표시줄 트레이 아이콘을 좌클릭해 켜고 끄며, 우클릭 메뉴에서 대상 모드(PowerPoint / 웹 슬라이드), QR 리모컨, 설정을 열 수 있습니다.

## 개발 및 배포 구조
- `desktop/`: C# .NET 8 WPF + WinForms 트레이 + WebView2 Windows 앱 (`GitHub Actions`로 단일 `Slick.exe` 자동 빌드 및 릴리스)
- `remote-web/`: 모바일 QR 리모컨 웹앱 (`Cloudflare Workers` 정적 자산 배포용)
