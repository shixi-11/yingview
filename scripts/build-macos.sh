#!/bin/bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
PACKAGE="$ROOT/src/YingView.macOS"
VERSION="$(python3 -c 'import xml.etree.ElementTree as E,sys;print(E.parse(sys.argv[1]).findtext("PropertyGroup/Version"))' "$ROOT/src/YingView/YingView.csproj")"
SOURCE="$(git -C "$ROOT" rev-parse HEAD)"
MINIMUM="$(python3 -c 'import plistlib,sys;print(plistlib.load(open(sys.argv[1],"rb"))["LSMinimumSystemVersion"])' "$PACKAGE/Info.plist")"
SDK="$(xcrun --sdk macosx --show-sdk-version)"
# XCTest ships with Xcode only. Set TEST_DEVELOPER_DIR to an Xcode when packaging with the Command Line Tools.
env ${TEST_DEVELOPER_DIR:+DEVELOPER_DIR="$TEST_DEVELOPER_DIR"} swift test --package-path "$PACKAGE" --scratch-path "$PACKAGE/.build/tests"
BIN="$PACKAGE/.build/universal"
mkdir -p "$BIN"
SLICES=()
for ARCH in arm64 x86_64; do
  # Newer Xcode versions record the deployment target as the SDK version, and macOS then opens two windows for one file.
  BUILD=(swift build --package-path "$PACKAGE" --scratch-path "$PACKAGE/.build/$ARCH" -c release --arch "$ARCH" -Xlinker -platform_version -Xlinker macos -Xlinker "$MINIMUM" -Xlinker "$SDK")
  "${BUILD[@]}"
  SLICES+=("$("${BUILD[@]}" --show-bin-path)/YingView")
done
lipo -create "${SLICES[@]}" -output "$BIN/YingView"
for ARCH in arm64 x86_64; do
  # Newer Xcode versions accept a single architecture per -verify_arch call.
  lipo "$BIN/YingView" -verify_arch "$ARCH"
  RECORDED="$(vtool -arch "$ARCH" -show-build "$BIN/YingView" | awk '$1=="minos"||$1=="sdk"{printf "%s ",$2}')"
  [ "$RECORDED" = "$MINIMUM $SDK " ] || { echo "Unexpected minimum macOS and SDK versions for $ARCH: $RECORDED"; exit 1; }
done
for LANGUAGE in zh-CN en-US; do
  NAME="YingView"; [ "$LANGUAGE" != zh-CN ] || NAME="映窗"
  DEST="$ROOT/dist/macOS-$LANGUAGE"
  APP="$DEST/$NAME.app"
  mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
  cp "$BIN/YingView" "$APP/Contents/MacOS/YingView"
  cp "$PACKAGE/Info.plist" "$APP/Contents/Info.plist"
  python3 - "$APP/Contents/Info.plist" "$NAME" "$LANGUAGE" "$VERSION" "$SOURCE" "$ROOT" <<'PY'
import plistlib,sys,struct,pathlib,shutil
path,name,language,version,source,root=sys.argv[1:]
with open(path,'rb') as f: info=plistlib.load(f)
info.update(CFBundleDisplayName=name,CFBundleName=name,CFBundleExecutable='YingView',CFBundleShortVersionString=version,
    CFBundleVersion='1',ClientLanguage=language,SourceRevision=source,CFBundleIconFile='AppIcon',
    CFBundleDevelopmentRegion='zh-Hans' if language=='zh-CN' else 'en',CFBundleLocalizations=['zh-Hans' if language=='zh-CN' else 'en'],NSHighResolutionCapable=True,
    NSHumanReadableCopyright='版权所有 © 2026 光之十一' if language=='zh-CN' else 'Copyright © 2026 Shixi Lin')
with open(path,'wb') as f: plistlib.dump(info,f)
icon=pathlib.Path(root)/'src'/'YingView'/'Assets'/'app-icon.png'
data=icon.read_bytes()
if data[:8] != b'\x89PNG\r\n\x1a\n': raise SystemExit(f'Invalid PNG icon: {icon}')
width,height=struct.unpack_from('>II',data,16)
bit_depth,color_type=data[24],data[25]
if (width,height,bit_depth,color_type) != (1024,1024,8,6):
    raise SystemExit(f'Expected a 1024x1024 8-bit RGBA PNG icon, got {width}x{height}, bit depth {bit_depth}, color type {color_type}: {icon}')
shutil.copyfile(icon,pathlib.Path(path).parent/'Resources'/'icon-source.png')
PY
  ICONSET="$DEST/AppIcon.iconset"; mkdir -p "$ICONSET"
  for SIZE in 16 32 128 256 512; do
    sips -z "$SIZE" "$SIZE" "$APP/Contents/Resources/icon-source.png" --out "$ICONSET/icon_${SIZE}x${SIZE}.png" >/dev/null
    DOUBLE=$((SIZE*2))
    sips -z "$DOUBLE" "$DOUBLE" "$APP/Contents/Resources/icon-source.png" --out "$ICONSET/icon_${SIZE}x${SIZE}@2x.png" >/dev/null
  done
  iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/AppIcon.icns"
  cp "$ROOT/LICENSE" "$ROOT/NOTICE" \
    "$ROOT/CLIENT-LICENSE.txt" "$ROOT/CLIENT-LICENSE.zh-CN.txt" "$ROOT/LICENSING.md" \
    "$APP/Contents/Resources/"
  codesign --force --sign - "$APP"
  codesign --verify --deep --strict "$APP"
  # UDRO is an uncompressed, read-only installer disk image, not a ZIP archive.
  hdiutil create -volname "$NAME" -srcfolder "$APP" -format UDRO -ov "$DEST/$NAME.dmg"
  hdiutil verify "$DEST/$NAME.dmg"
done
