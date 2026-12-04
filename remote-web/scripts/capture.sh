#!/bin/sh
# 랜딩 확인 스크린샷과 og.png를 헤드리스 크롬으로 찍어요.
# 사용: cd remote-web && sh scripts/capture.sh            → 페이지 전체 + og.png
#       cd remote-web && sh scripts/capture.sh og         → public/og.png 만
#       cd remote-web && sh scripts/capture.sh features [os-탭] [debug]  → 기능 탭 단계별 강조 위치(맥·Windows, 1440·390)와 설치 안내 창
#       cd remote-web && sh scripts/capture.sh install    → 설치 안내 창만
# CAPTURE_BASE를 지정하면 실행 중인 서버를 써요. preview라면 dist/scripts/에 촬영용 HTML을 복사해 둬요.
# 결과: .shots/landing-1440.png, -768.png, -390.png, -1440-dark.png, remote-390.png, public/og.png
#       features: .shots/feat-<폭>-<os>-<탭>-<단계>.png, .shots/install-<폭>-<windows|portable|mac>[-bottom|-btn].png
set -eu
cd "$(dirname "$0")/.."
CHROME="${CHROME:-/Applications/Google Chrome.app/Contents/MacOS/Google Chrome}"
PORT=5199
BASE="${CAPTURE_BASE:-http://localhost:$PORT}"
mkdir -p .shots

if [ -z "${CAPTURE_BASE:-}" ]; then
  npx vite --port "$PORT" --strictPort >/dev/null 2>&1 &
  SERVER=$!
  trap 'kill "$SERVER" 2>/dev/null || true' EXIT
fi
i=0
until curl -s -o /dev/null "$BASE/"; do
  i=$((i + 1))
  [ "$i" -gt 50 ] && { echo "촬영할 서버에 연결할 수 없어요: $BASE"; exit 1; }
  sleep 0.2
done

shot() { # 폭 높이 주소 파일 [가상 시간(ms)] [추가 옵션]
  # --timeout: 끝나지 않는 연결(리모컨 중계 등)이 있어도 멈추지 않게 해요.
  "$CHROME" --headless=new --disable-gpu --hide-scrollbars --force-device-scale-factor=1 \
    --window-size="$1,$2" --virtual-time-budget="${5:-5000}" --timeout=20000 ${6:-} --screenshot="$4" "$3" >/dev/null 2>&1 || true
  echo "$4"
}

install_shots() {
  # 설치 안내 창: 받기 링크로 연 것(다운로드 문구 포함)·아래쪽 단계, «설치 안내» 단추로 연 것
  for W in 1440 390; do
    [ "$W" = 1440 ] && H=900 || H=844
    shot "$W" "$H" "$BASE/scripts/check.html?w=$W&to=top" ".shots/top-$W.png" 3000
    for K in windows portable mac; do
      shot "$W" "$H" "$BASE/scripts/check.html?w=$W&to=dl&kind=$K" ".shots/install-$W-$K.png" 3500
      shot "$W" "$H" "$BASE/scripts/check.html?w=$W&to=dl&kind=$K&scroll=bottom" ".shots/install-$W-$K-bottom.png" 3500
    done
    shot "$W" "$H" "$BASE/scripts/check.html?w=$W&to=help&btn=install-mac-btn" ".shots/install-$W-mac-btn.png" 3500
  done
}

if [ "${1:-}" = "install" ]; then
  install_shots
  exit 0
fi

if [ "${1:-}" = "features" ]; then
  # 둘째 인자 windows-focus 처럼 주면 그 탭만, 셋째 인자 debug 면 테두리·그림 크기를 화면에 적어요.
  ONLY="${2:-}"
  Q=""; [ "${3:-}" = debug ] && Q="&debug"
  # 단계 수는 features.js 에서 그 OS의 mark가 있는 단계 수와 같아야 해요.
  MAC="focus:2 apps:2 other:3 keys:2 phone:2 monitor:2 update:2"
  WIN="focus:1 apps:1 other:2 keys:2 phone:2 monitor:2 update:2"
  for W in 1440 390; do
    [ "$W" = 1440 ] && H=900 || H=844
    for OS in mac windows; do
      [ "$OS" = mac ] && LIST=$MAC || LIST=$WIN
      for item in $LIST; do
        TAB=${item%%:*}; N=${item##*:}
        [ -n "$ONLY" ] && [ "$ONLY" != "$OS-$TAB" ] && continue
        s=0
        while [ "$s" -lt "$N" ]; do
          # check.html 이 s단계에서 멈추니 가상 시간은 넉넉히 줘요.
          shot "$W" "$H" "$BASE/scripts/check.html?w=$W&os=$OS&tab=$TAB&step=$s$Q" ".shots/feat-$W-$OS-$TAB-$s.png" $((4000 + s * 2000 + 2000))
          s=$((s + 1))
        done
      done
    done
    [ -n "$ONLY" ] && continue
    shot "$W" "$H" "$BASE/scripts/check.html?w=$W&to=howto" ".shots/howto-$W.png" 3500
  done
  [ -z "$ONLY" ] && install_shots
  exit 0
fi

if [ "${1:-}" = "og" ]; then
  shot 1200 630 "$BASE/scripts/og.html" public/og.png
  exit 0
fi

shot 1440 2400 "$BASE/" .shots/landing-1440.png
shot 768 3000 "$BASE/" .shots/landing-768.png
shot 390 3600 "$BASE/" .shots/landing-390.png
shot 1440 2400 "$BASE/" .shots/landing-1440-dark.png 5000 --force-dark-mode
shot 1200 630 "$BASE/scripts/og.html" public/og.png
# 리모컨 화면 촬영은 크롬이 끝나지 않을 때가 있어 맨 뒤에 둬요(멈추면 Ctrl+C).
shot 390 844 "$BASE/remote/?r=test" .shots/remote-390.png
