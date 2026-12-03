# Slick

모니터 1에서 다른 작업을 방해받지 않고 모니터 2의 프레젠테이션 슬라이드를 제어하는 Windows 트레이 및 macOS 메뉴 막대 도구입니다.

## 주요 기능
- **시스템 트레이 상주**: 좌클릭 한 번으로 즉시 `활성 ↔ 일시정지` 전환 (`Ctrl + Alt + P` 전역 단축키 지원)
- **포커스 유지 슬라이드 제어**:
  - **PowerPoint COM 제어**: 활성 창 포커스를 뺏지 않고 슬라이드 쇼 이동 및 블랙스크린 전환
  - **웹 슬라이드 뷰어**: 모니터 2에 포커스 비침투(`WS_EX_NOACTIVATE`) WebView2 창을 띄워 구글 슬라이드·Canva·웹 발표 제어
- **프리젠터 키 매핑 및 연타 방지**: 키 감지 추가, `Ctrl/Alt` 단축키 자동 통과, 디바운스 설정
- **모바일 QR 보조 리모컨**: `ssamflow-relay`를 통해 스마트폰 QR 스캔만으로 실시간 원격 제어

## 설치 및 실행

### Windows

1. [Releases](https://github.com/SsamFlow/Slick/releases) 페이지에서 `Slick.exe`를 내려받아 실행합니다.
2. 작업 표시줄 트레이 아이콘을 좌클릭해 켜고 끄며, 우클릭 메뉴에서 대상 모드(PowerPoint / 웹 슬라이드), QR 리모컨, 설정을 열 수 있습니다.

### macOS 13 이상

1. [Releases](https://github.com/SsamFlow/Slick/releases)에서 `Slick-mac.dmg`를 열어 Slick을 응용 프로그램 폴더로 옮기거나 `Slick-mac.zip`을 풉니다.
2. 임시 서명 앱의 첫 실행이 차단되면, 실행을 한 번 시도한 뒤 **시스템 설정 → 개인정보 보호 및 보안 → 그래도 열기**를 선택합니다. 해당 메뉴를 제공하는 macOS에서는 Slick을 Control-클릭하고 **열기**를 선택할 수 있습니다.
3. Slick의 안내에 따라 **손쉬운 사용**을 허용합니다. PowerPoint 또는 Keynote의 슬라이드 쇼를 처음 제어할 때는 **자동화**를 허용합니다.
4. 메뉴 막대의 Slick 아이콘을 클릭해 발표 대상을 고릅니다. **⌃⌥P**로 켜고 끌 수 있고, **휴대폰 리모컨…**에서 QR을 엽니다.

## 개발 및 배포 구조
- `desktop/`: C# .NET 8 WPF + WinForms 트레이 + WebView2 Windows 앱 (`GitHub Actions`로 단일 `Slick.exe` 자동 빌드 및 릴리스)
- `mac/`: Swift Package Manager 기반 메뉴 막대 앱. `swift build --package-path mac`으로 빌드하고 `mac/scripts/package.sh`로 앱 및 배포 파일을 만듭니다.
- `remote-web/`: 모바일 QR 리모컨 웹앱 (`Cloudflare Workers` 정적 자산 배포용)
