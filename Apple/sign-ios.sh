#!/usr/bin/env bash
# Optional signing on a disposable macOS runner after verifying the device build.
set -euo pipefail
if [[ -z "${IOS_P12_B64:-}${IOS_PROFILE_B64:-}${IOS_P12_PASSWORD:-}" ]]; then
  echo '::notice::No iOS signing configured; the device IPA requires re-signing.'
  exit 0
fi
: "${IOS_P12_B64:?Missing iOS signing certificate}" "${IOS_PROFILE_B64:?Missing device profile}" "${IOS_P12_PASSWORD:?Missing certificate password}"
cd "$(dirname "$0")/../artifacts/apple/dist"
work=$(mktemp -d)
chain="$work/ios.keychain-db"
trap 'security delete-keychain "$chain" 2>/dev/null || true; rm -rf -- "$work"' EXIT
printf '%s' "$IOS_P12_B64" | base64 -D > "$work/sign.p12"
printf '%s' "$IOS_PROFILE_B64" | base64 -D > "$work/profile.mobileprovision"
unset IOS_P12_B64 IOS_PROFILE_B64
pass=$(openssl rand -hex 24)
security create-keychain -p "$pass" "$chain"
security unlock-keychain -p "$pass" "$chain"
security import "$work/sign.p12" -k "$chain" -P "$IOS_P12_PASSWORD" -T /usr/bin/codesign
unset IOS_P12_PASSWORD
security set-key-partition-list -S apple-tool:,apple: -s -k "$pass" "$chain" >/dev/null
security cms -D -i "$work/profile.mobileprovision" > "$work/profile.plist"
ditto -x -k wushiZIP-ios-arm64-UNSIGNED.ipa "$work"
app="$work/Payload/wushiZIP.app"
identity=$(python3 - "$work" "$chain" <<'PY'
import datetime, hashlib, plistlib, subprocess, sys
from pathlib import Path
root = Path(sys.argv[1])
profile = plistlib.loads((root / 'profile.plist').read_bytes())
app = plistlib.loads((root / 'Payload/wushiZIP.app/Info.plist').read_bytes())
ent = profile['Entitlements']
if ent['application-identifier'] != profile['ApplicationIdentifierPrefix'][0] + '.' + app['CFBundleIdentifier']:
    sys.exit('Expected an explicit provisioning profile for the iOS app ID')
if not profile.get('ProvisionedDevices') or profile['ExpirationDate'] <= datetime.datetime.now(datetime.timezone.utc).replace(tzinfo=None):
    sys.exit('Expected an unexpired development or ad hoc device profile')
identities = subprocess.check_output(['security', 'find-identity', '-v', '-p', 'codesigning', sys.argv[2]])
for cert in profile['DeveloperCertificates']:
    fingerprint = hashlib.sha1(cert).hexdigest().upper()
    if fingerprint.encode() in identities:
        print(fingerprint)
        break
else:
    sys.exit('No signing identity matches this provisioning profile')
(root / 'entitlements.plist').write_bytes(plistlib.dumps(ent))
PY
)
cp "$work/profile.mobileprovision" "$app/embedded.mobileprovision"
sign=(codesign --force --keychain "$chain" --sign "$identity" --timestamp=none)
while IFS= read -r -d '' item; do
  "${sign[@]}" "$item"
done < <(find "$app" -depth \( -name '*.dylib' -o -name '*.framework' \) -print0)
"${sign[@]}" --entitlements "$work/entitlements.plist" "$app"
codesign --verify --deep --strict "$app"
ipa="$PWD/wushiZIP-ios-arm64-SIGNED.ipa"
(cd "$work" && ditto -c -k --keepParent Payload "$ipa")
unzip -tq "$ipa"
echo 'signed=true' >> "$GITHUB_OUTPUT"
