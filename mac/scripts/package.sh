#!/bin/bash
set -euo pipefail

repo="$(cd "$(dirname "$0")/../.." && pwd)"
cd "$repo/mac"
scratch="$repo/mac/.build"
output="$repo/publish/mac"
mkdir -p "$scratch" "$output"
export CLANG_MODULE_CACHE_PATH="${CLANG_MODULE_CACHE_PATH:-$scratch/clang-cache}"
build=(swift build -c release --scratch-path "$scratch")
arch=(--arch arm64 --arch x86_64)

if [[ "${CI:-}" == true ]] || { xcode-select -p | grep -q '/Contents/Developer$'; }; then
    "${build[@]}" "${arch[@]}"
else
    if ! "${build[@]}" "${arch[@]}"; then
        echo "이 환경에서 유니버설 빌드가 실패해 arm64 빌드를 시도해요." >&2
        arch=(--arch arm64)
        "${build[@]}" "${arch[@]}"
    fi
fi
bin="$("${build[@]}" "${arch[@]}" --show-bin-path)"
app="$output/Slick.app"
if [[ ! -x "$bin/Slick" || ! -d "$bin/Slick_Slick.bundle" ]]; then
    echo "Slick 실행 파일 또는 SwiftPM 리소스 번들을 찾을 수 없어요. $bin" >&2
    exit 1
fi
if [[ "${#arch[@]}" == 4 ]]; then
    slices=" $(lipo -archs "$bin/Slick") "
    if [[ "$slices" != *" arm64 "* || "$slices" != *" x86_64 "* ]]; then
        echo "유니버설 실행 파일에 필요한 아키텍처가 없어요.${slices}" >&2
        exit 1
    fi
fi

stage="$(mktemp -d "$scratch/package.XXXXXX")"
trap 'rm -rf "$stage"' EXIT
staged_app="$stage/Slick.app"
mkdir -p "$staged_app/Contents/MacOS" "$staged_app/Contents/Resources"
cp "$bin/Slick" "$staged_app/Contents/MacOS/"
ditto "$bin/Slick_Slick.bundle" "$staged_app/Contents/Resources/Slick_Slick.bundle"
cp "$repo/mac/scripts/Info.plist" "$staged_app/Contents/Info.plist"
if [[ -n "${APP_VERSION:-}" ]]; then
    plutil -replace CFBundleShortVersionString -string "$APP_VERSION" "$staged_app/Contents/Info.plist"
    plutil -replace CFBundleVersion -string "$APP_VERSION" "$staged_app/Contents/Info.plist"
fi
plutil -lint "$staged_app/Contents/Info.plist"

iconset="$stage/Slick.iconset"
mkdir -p "$iconset"
icon="$repo/desktop/Assets/slick-icon.png"
for size in 16 32 128 256 512; do
    sips -z "$size" "$size" "$icon" --out "$iconset/icon_${size}x${size}.png" >/dev/null
    retina=$((size * 2))
    sips -z "$retina" "$retina" "$icon" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
done
icns="$staged_app/Contents/Resources/Slick.icns"
if ! iconutil -c icns "$iconset" -o "$icns"; then
    # 그래픽 서비스가 없는 환경에서는 같은 PNG를 ICNS 컨테이너에 담아요.
    /usr/bin/perl - "$iconset" "$icns" <<'PERL'
use strict;
use warnings;

my ($iconset, $output) = @ARGV;
my @sizes = (16, 32, 128, 256, 512);
my @types = qw(icp4 ic11 icp5 ic12 ic07 ic13 ic08 ic14 ic09 ic10);
my $chunks = "";
for my $size (@sizes) {
    for my $scale ("", '@2x') {
        open my $png, '<:raw', "$iconset/icon_${size}x${size}$scale.png" or die $!;
        local $/;
        my $bytes = <$png>;
        $chunks .= pack('a4N', shift(@types), length($bytes) + 8) . $bytes;
    }
}
open my $icon, '>:raw', $output or die $!;
print {$icon} pack('a4N', 'icns', length($chunks) + 8), $chunks;
close $icon or die $!;
PERL
fi

codesign --force --sign - "$staged_app"
codesign --verify --deep --strict "$staged_app"
rm -rf "$app"
mv "$staged_app" "$app"

ditto -c -k --keepParent "$app" "$stage/Slick-mac.zip"
mv -f "$stage/Slick-mac.zip" "$output/Slick-mac.zip"
mkdir "$stage/disk"
ditto "$app" "$stage/disk/Slick.app"
ln -s /Applications "$stage/disk/Applications"
if ! hdiutil create -ov -volname Slick -srcfolder "$stage/disk" -format UDZO "$stage/Slick-mac.dmg"; then
    rm -f "$stage/Slick-mac.dmg"
    hdiutil makehybrid -hfs -hfs-volume-name Slick -o "$stage/Slick-mac.dmg" "$stage/disk"
fi
mv -f "$stage/Slick-mac.dmg" "$output/Slick-mac.dmg"
