#!/bin/sh
# 앱 스크린샷(PNG)을 랜딩용 WebP로 바꿔요. 가로 1400px보다 크면 줄여요.
# 사용: sh scripts/convert-screens.sh <PNG 폴더> <mac|windows>
# 예:   sh scripts/convert-screens.sh ../mac/.screens mac
set -eu
src="$1"
os="$2"
out="$(dirname "$0")/../public/screens/$os"
mkdir -p "$out"
for f in "$src"/*.png; do
  name=$(basename "$f" .png)
  width=$(sips -g pixelWidth "$f" | awk '/pixelWidth/ {print $2}')
  if [ "$width" -gt 1400 ]; then
    cwebp -quiet -q 85 -resize 1400 0 "$f" -o "$out/$name.webp"
  else
    cwebp -quiet -q 85 "$f" -o "$out/$name.webp"
  fi
  echo "$out/$name.webp"
done
