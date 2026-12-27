#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
[[ $(uname -m) == x86_64 && $(uname -s) == Linux ]]
version=$(dotnet msbuild Linux/WushiZip.Linux.csproj -getProperty:Version)
base="$PWD/artifacts/linux"
mkdir -p "$base"
stage=$(mktemp -d "$base/stage.XXXXXXXX")
app="$stage/opt/wushizip"
dotnet publish Linux/WushiZip.Linux.csproj -c Release -r linux-x64 --self-contained true -o "$app" -p:DebugType=None
python3 scripts/build/portable.py host "$base/libwzportable.so"
install -m 755 "$base/libwzportable.so" "$app/"
python3 tests/portable/checksums.py "$app/libwzportable.so"
install -d "$stage/DEBIAN" "$stage/usr/bin" "$stage/usr/share/applications" "$stage/usr/share/pixmaps" "$app/licenses"
ln -s /opt/wushizip/wushizip "$stage/usr/bin/wushizip"
install -m 644 "$app/wushizip.png" "$stage/usr/share/pixmaps/"
python3 - "$app/licenses" <<'PY'
from pathlib import Path
import shutil, sys, xml.etree.ElementTree as ET
project=Path('Apple/WushiZip.App/WushiZip.App.csproj')
for node in ET.parse(project).iter('MauiAsset'):
    name=node.get('LogicalName')
    if name.startswith('licenses/'):
        shutil.copyfile(project.parent/node.get('Include'),Path(sys.argv[1])/Path(name).name)
PY
cat > "$stage/usr/share/applications/wushizip.desktop" <<'EOF'
[Desktop Entry]
Type=Application
Name=wushiZIP
Comment=Search files, create and extract archives
Comment[zh_CN]=查找文件、压缩、解压与校验
Exec=/usr/bin/wushizip %F
Icon=wushizip
Terminal=false
Categories=Utility;Archiving;Compression;
MimeType=application/zip;application/x-7z-compressed;application/x-tar;application/vnd.rar;
EOF
cat > "$stage/DEBIAN/control" <<EOF
Package: wushizip
Version: $version
Architecture: amd64
Maintainer: wushiZIP <Wugitshi@users.noreply.github.com>
Depends: libc6 (>= 2.35), libgcc-s1, libstdc++6, libx11-6, libice6, libsm6, libxrandr2, libxi6, libxcursor1, libxext6, libxrender1, libfontconfig1, libfreetype6, libglib2.0-0, libicu70 | libicu72 | libicu74 | libicu76 | libicu78, libssl3 | libssl3t64, zlib1g, xdg-utils
Recommends: fonts-noto-cjk, xdg-desktop-portal-gtk
Description: wushiZIP desktop archive manager and file search
EOF
chmod 755 "$stage" "$stage/DEBIAN"
dpkg-deb --root-owner-group -Zxz -z4 --build "$stage" "$base/wushizip_${version}_amd64.deb"
