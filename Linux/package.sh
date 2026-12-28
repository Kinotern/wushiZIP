#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
[[ $(uname -m) == x86_64 && $(uname -s) == Linux ]]
version=$(dotnet msbuild Linux/WushiZip.Linux.csproj -getProperty:Version)
base="$PWD/artifacts/linux"
mkdir -p "$base"
stage=$(mktemp -d "$base/stage.XXXXXXXX")
app="$stage/opt/wushizip"
python3 scripts/build/restore_inputs.py apple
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
install -m 644 Linux/wushizip.desktop "$stage/usr/share/applications/"
sed "s/[$]version/$version/" Linux/control.in > "$stage/DEBIAN/control"
chmod 755 "$stage" "$stage/DEBIAN"
dpkg-deb --root-owner-group -Zxz -z4 --build "$stage" "$base/wushizip_${version}_amd64.deb"
