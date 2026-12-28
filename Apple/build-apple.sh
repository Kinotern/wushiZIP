#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
if [[ "$(uname -s)" != Darwin ]]; then
  echo 'Apple 原生打包需要 macOS 和 Xcode。' >&2
  exit 2
fi
xcodebuild -version
xcrun --find clang
dotnet --version
ROOT="$(cd .. && pwd)"
OUT="$ROOT/artifacts/apple/dist"
mkdir -p "$OUT"
APP='WushiZip.App/WushiZip.App.csproj'
verify_assets() {
  test -s "$1/cover.mp4"
  test -s "$1/cover.mkv"
  test -s "$1/licenses/LPAQ.txt"
  test -s "$1/licenses/BouncyCastle.txt"
  echo "711c41754b12e60d8e9dcf403c3d747173a07493abafffe97e60d99dc598fbba  $1/7z.sfx" | shasum -a 256 -c -
}
python3 ../scripts/build/restore_inputs.py apple
platform="${1:-all}"
case "$platform" in
  macos) targets=(maccatalyst-arm64 maccatalyst-x64) ;;
  ios) targets=(ios-arm64) ;;
  all) targets=(maccatalyst-arm64 maccatalyst-x64 iossimulator-arm64 ios-arm64) ;;
  *) echo 'Usage: build-apple.sh [macos|ios|all]' >&2; exit 2 ;;
esac
for RID in "${targets[@]}"; do
  python3 ../scripts/build/portable.py "$RID" "$ROOT/artifacts/apple/native/$RID/libwzportable.a"
done
dotnet restore "$APP" -p:NuGetAudit=false
if [[ "$platform" != ios ]]; then
for RID in maccatalyst-arm64 maccatalyst-x64; do
  dotnet publish "$APP" -c Release -f net11.0-maccatalyst -r "$RID" \
    -p:EnableCodeSigning=false -p:CreatePackage=false -p:NuGetAudit=false -p:AppleTargetFramework=net11.0-maccatalyst
  APP_BUNDLE="$(find "$ROOT/artifacts/apple/WushiZip.App/bin/Release/net11.0-maccatalyst/$RID" -maxdepth 2 -name '*.app' -type d -print -quit)"
  test -n "$APP_BUNDLE"
  test -f "$APP_BUNDLE/Contents/Info.plist"
  verify_assets "$APP_BUNDLE/Contents/Resources"
  EXECUTABLE="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleExecutable' "$APP_BUNDLE/Contents/Info.plist")"
  file "$APP_BUNDLE/Contents/MacOS/$EXECUTABLE" | grep 'Mach-O'
  codesign --force --deep --sign - "$APP_BUNDLE"
  codesign --verify --deep --strict "$APP_BUNDLE"
  ditto -c -k --sequesterRsrc --keepParent "$APP_BUNDLE" "$OUT/wushiZIP-$RID.zip"
  STAGE="$(mktemp -d)"
  ditto "$APP_BUNDLE" "$STAGE/wushiZIP.app"
  ln -s /Applications "$STAGE/Applications"
  hdiutil create -volname wushiZIP -srcfolder "$STAGE" -format UDZO -ov "$OUT/wushiZIP-$RID.dmg"
done
fi
if [[ "$platform" == all ]]; then
dotnet build "$APP" -c Release -f net11.0-ios -r iossimulator-arm64 -p:AppleTargetFramework=net11.0-ios -p:EnableCodeSigning=false -p:NuGetAudit=false
SIMULATOR="$(find "$ROOT/artifacts/apple/WushiZip.App/bin/Release/net11.0-ios/iossimulator-arm64" -maxdepth 2 -name '*.app' -type d -print -quit)"
test -n "$SIMULATOR"
verify_assets "$SIMULATOR"
ditto -c -k --sequesterRsrc --keepParent "$SIMULATOR" "$OUT/wushiZIP-ios-simulator-arm64.zip"
fi
if [[ "$platform" != macos ]]; then
# Device-target code still needs the owner's Apple signing identity for installation.
dotnet publish "$APP" -c Release -f net11.0-ios -r ios-arm64 -p:AppleTargetFramework=net11.0-ios -p:EnableCodeSigning=false -p:BuildIpa=false -p:ArchiveOnBuild=false -p:NuGetAudit=false
DEVICE="$(find "$ROOT/artifacts/apple/WushiZip.App/bin/Release/net11.0-ios/ios-arm64" -maxdepth 2 -name '*.app' -type d -print -quit)"
test -n "$DEVICE"
verify_assets "$DEVICE"
python3 - "$DEVICE/Info.plist" <<'PY'
import plistlib, sys
with open(sys.argv[1], 'rb') as stream:
    info = plistlib.load(stream)
if not {1, 2}.issubset(info.get('UIDeviceFamily', [])) or not info.get('LSSupportsOpeningDocumentsInPlace'):
    sys.exit('Expected a universal iPhone/iPad app with open-in-place enabled')
PY
IPA_STAGE="$(mktemp -d)"
mkdir -p "$IPA_STAGE/Payload"
ditto "$DEVICE" "$IPA_STAGE/Payload/wushiZIP.app"
(cd "$IPA_STAGE" && ditto -c -k --sequesterRsrc --keepParent Payload "$OUT/wushiZIP-ios-arm64-UNSIGNED.ipa")
fi
cat > "$OUT/安装说明.txt" <<'EOF'
Mac：DMG 内拖动 wushiZIP.app 到 Applications。当前为本地 ad-hoc 签名，尚未 Apple 公证。
iOS Simulator：仅在 Apple Silicon Mac 的模拟器中安装，不适用于 iPhone。
ios-arm64-UNSIGNED.ipa：真机架构的未签名包，需要自己的 Apple 证书与设备描述文件重新签名后安装，不能直接当作已签名安装包。
EOF
(cd "$OUT" && shopt -s nullglob && shasum -a 256 ./*.zip ./*.dmg ./*.ipa > SHA256SUMS.txt)
echo "Apple bundles ready: $OUT"
