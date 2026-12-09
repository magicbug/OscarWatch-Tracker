#!/usr/bin/env bash
# Turn a self-contained macOS publish folder into a signed OscarWatch.app inside a
# disk image. The disk image is what gets notarised, stapled, and handed out.
# Sending the .app folder itself breaks the signature.
#
# GitHub Actions secrets (repository → Settings → Secrets and variables → Actions):
#   APPLE_CERTIFICATE_P12_BASE64   Developer ID Application .p12, base64
#   APPLE_CERTIFICATE_PASSWORD     password for that .p12
#   APPLE_ID                       Apple ID used with notarytool
#   APPLE_APP_SPECIFIC_PASSWORD    app-specific password from appleid.apple.com
# Optional:
#   APPLE_TEAM_ID                  10-character team id (taken from the certificate when omitted)
#   APPLE_SIGNING_IDENTITY         defaults to the Developer ID Application identity
#
# On this Mac the Developer ID certificate can already be in the login keychain, and
# notarisation can use the keychain profile from `notarytool store-credentials`:
#   APPLE_NOTARY_KEYCHAIN_PROFILE=oscarwatch-notary
#
# OSCARWATCH_SKIP_NOTARIZE=1 signs the app and skips upload to Apple. Release builds
# on GitHub must not set that.

set -euo pipefail

publish=""
version=""
bundle_version=""
output_dmg=""
rid=""

while [[ $# -gt 0 ]]; do
  case "$1" in
    --publish-dir) publish="$2"; shift 2 ;;
    --version) version="$2"; shift 2 ;;
    --bundle-version) bundle_version="$2"; shift 2 ;;
    --output-dmg) output_dmg="$2"; shift 2 ;;
    --rid) rid="$2"; shift 2 ;;
    *)
      echo "Unknown argument: $1" >&2
      exit 1
      ;;
  esac
done

if [[ -z "$publish" || -z "$version" || -z "$bundle_version" || -z "$output_dmg" ]]; then
  echo "Usage: package-macos-app.sh --publish-dir DIR --version VER --bundle-version NUM --output-dmg FILE.dmg [--rid osx-x64|osx-arm64]" >&2
  exit 1
fi

clang_arch_from_rid() {
  case "$1" in
    osx-x64) printf '%s\n' x86_64 ;;
    osx-arm64) printf '%s\n' arm64 ;;
    *)
      echo "Invalid --rid: $1 (expected osx-x64 or osx-arm64)" >&2
      exit 1
      ;;
  esac
}

# lipo -verify_arch exits 1 for the thin signed apphost dotnet publish produces,
# on the current GitHub macOS image, even when the binary is the architecture
# we asked for. lipo -info still names it ("Non-fat file: ... is architecture: arm64").
macho_info() {
  local file="$1"
  lipo -info "$file" 2>/dev/null || lipo "$file" -info 2>/dev/null
}

macho_has_arch() {
  local file="$1"
  local arch="$2"
  local info archs
  info="$(macho_info "$file" || true)"
  [[ -n "$info" ]] || return 1
  if [[ "$info" == "Non-fat file:"*" is architecture: ${arch}" ]]; then
    return 0
  fi
  if [[ "$info" == "Architectures in the fat file:"*" are:"* ]]; then
    archs="${info##* are: }"
    case " ${archs} " in
      *" ${arch} "*) return 0 ;;
    esac
  fi
  return 1
}

detect_rid_from_publish() {
  local exe="$1"
  local has_x64=0 has_arm=0
  if macho_has_arch "$exe" x86_64; then
    has_x64=1
  fi
  if macho_has_arch "$exe" arm64; then
    has_arm=1
  fi
  if [[ "$has_x64" -eq 1 && "$has_arm" -eq 1 ]]; then
    echo "Published OscarWatch is universal; pass --rid osx-x64 or osx-arm64." >&2
    exit 1
  fi
  if [[ "$has_x64" -eq 1 ]]; then
    printf '%s\n' osx-x64
    return
  fi
  if [[ "$has_arm" -eq 1 ]]; then
    printf '%s\n' osx-arm64
    return
  fi
  echo "Cannot determine CPU architecture for $exe" >&2
  macho_info "$exe" >&2 || file "$exe" >&2
  exit 1
}

require_macho_arch() {
  local file="$1"
  local arch="$2"
  local label="$3"
  if ! macho_has_arch "$file" "$arch"; then
    echo "$label must be $arch: $file" >&2
    macho_info "$file" >&2 || file "$file" >&2
    exit 1
  fi
}

if [[ ! -d "$publish" ]]; then
  echo "Publish directory not found: $publish" >&2
  exit 1
fi
if [[ ! -f "$publish/OscarWatch" ]]; then
  echo "Publish directory has no OscarWatch executable: $publish" >&2
  exit 1
fi

if [[ -z "$rid" ]]; then
  rid="$(detect_rid_from_publish "$publish/OscarWatch")"
fi
clang_arch="$(clang_arch_from_rid "$rid")"
echo "Packaging for $rid ($clang_arch)"

root="$(cd "$(dirname "$0")/.." && pwd)"
plist_template="$root/OscarWatch/Platform/macOS/Info.plist"
entitlements="$root/OscarWatch/Platform/macOS/OscarWatch.entitlements"
icon_png="$root/OscarWatch/icons/OscarWatch-Icon.png"

for required in "$plist_template" "$entitlements" "$icon_png"; do
  if [[ ! -f "$required" ]]; then
    echo "Missing $required" >&2
    exit 1
  fi
done

numeric_version() {
  local value="$1"
  if [[ "$value" =~ ^[0-9]+(\.[0-9]+){1,3}$ ]]; then
    printf '%s\n' "$value"
  else
    printf '%s\n' "0.0.0"
  fi
}

short_version="$(numeric_version "$version")"
bundle_version="$(numeric_version "$bundle_version")"

if [[ -n "${CI:-}" ]]; then
  missing=0
  for name in APPLE_CERTIFICATE_P12_BASE64 APPLE_CERTIFICATE_PASSWORD APPLE_ID APPLE_APP_SPECIFIC_PASSWORD; do
    if [[ -z "${!name:-}" ]]; then
      echo "Missing GitHub Actions secret: $name" >&2
      missing=1
    fi
  done
  if [[ "$missing" -ne 0 ]]; then
    echo "Add the Developer ID certificate and the notarytool Apple ID to the repository secrets." >&2
    echo "APPLE_TEAM_ID and APPLE_SIGNING_IDENTITY are optional." >&2
    exit 1
  fi
fi

WORK_DIR=""
KEYCHAIN_PATH=""
ORIGINAL_KEYCHAINS=()
MOUNTPOINT=""

# security list-keychains prints indented quoted paths. Strip both before storing them.
save_keychain_list() {
  ORIGINAL_KEYCHAINS=()
  local line
  while IFS= read -r line; do
    line="$(printf '%s' "$line" | sed -e 's/^[[:space:]]*//' -e 's/[[:space:]]*$//' -e 's/^"//' -e 's/"$//')"
    if [[ -n "$line" ]]; then
      ORIGINAL_KEYCHAINS+=("$line")
    fi
  done < <(security list-keychains -d user)
}

cleanup() {
  if [[ -n "$MOUNTPOINT" ]]; then
    hdiutil detach "$MOUNTPOINT" -quiet >/dev/null 2>&1 || true
  fi
  if [[ -n "$KEYCHAIN_PATH" ]]; then
    security delete-keychain "$KEYCHAIN_PATH" >/dev/null 2>&1 || true
    if [[ ${#ORIGINAL_KEYCHAINS[@]} -gt 0 ]]; then
      security list-keychains -d user -s "${ORIGINAL_KEYCHAINS[@]}" >/dev/null 2>&1 || true
    fi
  fi
  if [[ -n "$WORK_DIR" && -d "$WORK_DIR" ]]; then
    rm -rf "$WORK_DIR"
  fi
}
trap cleanup EXIT

import_certificate() {
  local cert_path keychain_password
  cert_path="$(mktemp)"
  KEYCHAIN_PATH="${TMPDIR:-/tmp}/oscarwatch-signing.keychain-db"
  keychain_password="$(openssl rand -base64 24)"
  security delete-keychain "$KEYCHAIN_PATH" >/dev/null 2>&1 || true
  printf '%s' "$APPLE_CERTIFICATE_P12_BASE64" | tr -d '\n\r ' | base64 -D > "$cert_path"
  security create-keychain -p "$keychain_password" "$KEYCHAIN_PATH"
  security set-keychain-settings -lut 21600 "$KEYCHAIN_PATH"
  security unlock-keychain -p "$keychain_password" "$KEYCHAIN_PATH"
  security import "$cert_path" -P "$APPLE_CERTIFICATE_PASSWORD" -A -t cert -f pkcs12 -k "$KEYCHAIN_PATH"
  security set-key-partition-list -S apple-tool:,apple:,codesign: -s -k "$keychain_password" "$KEYCHAIN_PATH" >/dev/null
  rm -f "$cert_path"
  save_keychain_list
  security list-keychains -d user -s "$KEYCHAIN_PATH" "${ORIGINAL_KEYCHAINS[@]}"
}

if [[ -n "${APPLE_CERTIFICATE_P12_BASE64:-}" ]]; then
  import_certificate
fi

keychain_args=()
identity_search=()
if [[ -n "$KEYCHAIN_PATH" ]]; then
  keychain_args=(--keychain "$KEYCHAIN_PATH")
  identity_search=("$KEYCHAIN_PATH")
fi

identity="${APPLE_SIGNING_IDENTITY:-}"
if [[ -z "$identity" ]]; then
  if [[ ${#identity_search[@]} -gt 0 ]]; then
    identity="$(security find-identity -v -p codesigning "${identity_search[@]}" \
      | sed -n 's/.*"\(Developer ID Application:.*\)"/\1/p' \
      | head -n 1)"
  else
    identity="$(security find-identity -v -p codesigning \
      | sed -n 's/.*"\(Developer ID Application:.*\)"/\1/p' \
      | head -n 1)"
  fi
fi
if [[ -z "$identity" ]]; then
  echo "No Developer ID Application certificate found." >&2
  echo "Export it from Keychain Access as a .p12 and set APPLE_CERTIFICATE_P12_BASE64." >&2
  exit 1
fi
echo "Signing identity: $identity"

if [[ -z "${APPLE_TEAM_ID:-}" ]]; then
  APPLE_TEAM_ID="$(printf '%s' "$identity" | sed -n 's/.*(\([A-Z0-9]\{10\}\))$/\1/p')"
fi

WORK_DIR="$(mktemp -d)"
app="$WORK_DIR/OscarWatch.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"

# The published files must not sit in Contents/MacOS. codesign treats every
# library beside the bundle executable as nested code and rejects the managed dlls.
payload="$app/Contents/Resources/publish"
mkdir -p "$payload"
ditto --norsrc "$publish" "$payload"
chmod +x "$payload/OscarWatch"
if [[ ! -x "$payload/OscarWatch" ]]; then
  echo "Published OscarWatch executable is missing." >&2
  exit 1
fi
require_macho_arch "$payload/OscarWatch" "$clang_arch" "Published OscarWatch"

launcher_src="$root/OscarWatch/Platform/macOS/launcher.c"
clang -O2 -arch "$clang_arch" -mmacosx-version-min=14.0 \
  -o "$app/Contents/MacOS/OscarWatch" "$launcher_src"
chmod +x "$app/Contents/MacOS/OscarWatch"

sed \
  -e "s/__SHORT_VERSION__/${short_version}/g" \
  -e "s/__BUNDLE_VERSION__/${bundle_version}/g" \
  "$plist_template" > "$app/Contents/Info.plist"
printf 'APPL????' > "$app/Contents/PkgInfo"

iconset="$(mktemp -d)/OscarWatch.iconset"
mkdir -p "$iconset"
make_icon() {
  local size="$1"
  local name="$2"
  sips -z "$size" "$size" "$icon_png" --out "$iconset/$name" >/dev/null
}
make_icon 16 icon_16x16.png
make_icon 32 icon_16x16@2x.png
make_icon 32 icon_32x32.png
make_icon 64 icon_32x32@2x.png
make_icon 128 icon_128x128.png
make_icon 256 icon_128x128@2x.png
make_icon 256 icon_256x256.png
make_icon 512 icon_256x256@2x.png
make_icon 512 icon_512x512.png
make_icon 1024 icon_512x512@2x.png
iconutil -c icns "$iconset" -o "$app/Contents/Resources/OscarWatch.icns"
rm -rf "$(dirname "$iconset")"

xattr -cr "$app" 2>/dev/null || true

# dotnet publish marks every file executable. codesign then treats those
# managed libraries as nested code when it signs the app executable.
while IFS= read -r -d '' file; do
  if ! file -b "$file" | grep -q "Mach-O"; then
    chmod a-x "$file"
  fi
done < <(find "$app" -type f -print0)

sign_file() {
  local file="$1"
  local kind
  kind="$(file -b "$file")"
  echo "Signing ${file#"$app"/}"
  local cmd=(codesign --force --options runtime --timestamp)
  if [[ ${#keychain_args[@]} -gt 0 ]]; then
    cmd+=("${keychain_args[@]}")
  fi
  if [[ "$kind" == *"executable"* ]]; then
    cmd+=(--entitlements "$entitlements")
  fi
  cmd+=(--sign "$identity" "$file")
  "${cmd[@]}"
}

sign_list="$(mktemp)"
while IFS= read -r -d '' file; do
  if file -b "$file" | grep -q "Mach-O"; then
    depth="$(awk -F/ '{print NF}' <<< "$file")"
    printf '%s\t%s\n' "$depth" "$file" >> "$sign_list"
  fi
done < <(find "$app/Contents" -type f -print0)

while IFS=$'\t' read -r _depth file; do
  # The bundle signature below signs the main executable. Signing it here
  # makes codesign walk every file beside it and reject the managed libraries.
  if [[ "$file" == "$app/Contents/MacOS/OscarWatch" ]]; then
    continue
  fi
  sign_file "$file"
done < <(sort -nr "$sign_list")
rm -f "$sign_list"

echo "Signing OscarWatch.app"
bundle_cmd=(codesign --force --options runtime --timestamp)
if [[ ${#keychain_args[@]} -gt 0 ]]; then
  bundle_cmd+=("${keychain_args[@]}")
fi
bundle_cmd+=(--entitlements "$entitlements" --sign "$identity" "$app")
"${bundle_cmd[@]}"

codesign --verify --deep --strict --verbose=2 "$app"
require_macho_arch "$app/Contents/MacOS/OscarWatch" "$clang_arch" "OscarWatch launcher"

# Operators run this when OscarWatch itself will not open. It stays beside
# OscarWatch.app and starts the troubleshooter that already lives in that app.
if [[ ! -x "$payload/OscarWatch.Troubleshoot" ]]; then
  echo "Publish directory has no OscarWatch.Troubleshoot executable." >&2
  exit 1
fi
trouble_plist="$root/OscarWatch/Platform/macOS/Troubleshoot-Info.plist"
if [[ ! -f "$trouble_plist" ]]; then
  echo "Missing $trouble_plist" >&2
  exit 1
fi
trouble="$WORK_DIR/OscarWatch Troubleshooter.app"
mkdir -p "$trouble/Contents/MacOS" "$trouble/Contents/Resources"
clang -O2 -arch "$clang_arch" -mmacosx-version-min=14.0 \
  -DOSCARWATCH_PAYLOAD='"../../../OscarWatch.app/Contents/Resources/publish/OscarWatch.Troubleshoot"' \
  -DOSCARWATCH_MISSING='"Keep OscarWatch Troubleshooter in the same folder as OscarWatch.\n"' \
  -o "$trouble/Contents/MacOS/Troubleshoot" "$launcher_src"
chmod +x "$trouble/Contents/MacOS/Troubleshoot"
sed \
  -e "s/__SHORT_VERSION__/${short_version}/g" \
  -e "s/__BUNDLE_VERSION__/${bundle_version}/g" \
  "$trouble_plist" > "$trouble/Contents/Info.plist"
printf 'APPL????' > "$trouble/Contents/PkgInfo"
cp "$app/Contents/Resources/OscarWatch.icns" "$trouble/Contents/Resources/OscarWatch.icns"
xattr -cr "$trouble" 2>/dev/null || true

echo "Signing OscarWatch Troubleshooter.app"
trouble_cmd=(codesign --force --options runtime --timestamp)
if [[ ${#keychain_args[@]} -gt 0 ]]; then
  trouble_cmd+=("${keychain_args[@]}")
fi
trouble_cmd+=(--entitlements "$entitlements" --sign "$identity" "$trouble")
"${trouble_cmd[@]}"
codesign --verify --deep --strict --verbose=2 "$trouble"
require_macho_arch "$trouble/Contents/MacOS/Troubleshoot" "$clang_arch" "Troubleshooter launcher"

# One file to send. The alias is the drag target operators expect.
# The volume icon is stored inside the image, so the .dmg keeps the logo after download.
stage="$WORK_DIR/dmg-root"
mkdir -p "$stage"
ditto "$app" "$stage/OscarWatch.app"
ditto "$trouble" "$stage/OscarWatch Troubleshooter.app"
ln -s /Applications "$stage/Applications"
cp "$app/Contents/Resources/OscarWatch.icns" "$stage/.VolumeIcon.icns"

rw_dmg="$WORK_DIR/OscarWatch-rw.dmg"
hdiutil create -volname "OscarWatch" -srcfolder "$stage" -ov -format UDRW "$rw_dmg"
MOUNTPOINT="$WORK_DIR/dmg-mount"
mkdir -p "$MOUNTPOINT"
hdiutil attach "$rw_dmg" -mountpoint "$MOUNTPOINT" -nobrowse -noverify -noautoopen
if command -v SetFile >/dev/null 2>&1; then
  SetFile -a C "$MOUNTPOINT"
  SetFile -a V "$MOUNTPOINT/.VolumeIcon.icns"
else
  xattr -wx com.apple.FinderInfo \
    "0000000000000000040000000000000000000000000000000000000000000000" \
    "$MOUNTPOINT"
  xattr -wx com.apple.FinderInfo \
    "0000000000000000400000000000000000000000000000000000000000000000" \
    "$MOUNTPOINT/.VolumeIcon.icns"
  chflags hidden "$MOUNTPOINT/.VolumeIcon.icns" || true
fi
hdiutil detach "$MOUNTPOINT" -quiet
MOUNTPOINT=""

mkdir -p "$(dirname "$output_dmg")"
rm -f "$output_dmg"
hdiutil convert "$rw_dmg" -format ULFO -ov -o "$output_dmg"

echo "Signing $(basename "$output_dmg")"
dmg_cmd=(codesign --force --timestamp)
if [[ ${#keychain_args[@]} -gt 0 ]]; then
  dmg_cmd+=("${keychain_args[@]}")
fi
dmg_cmd+=(--sign "$identity" "$output_dmg")
"${dmg_cmd[@]}"
codesign --verify --verbose=2 "$output_dmg"

if [[ "${OSCARWATCH_SKIP_NOTARIZE:-}" == "1" ]]; then
  echo "OSCARWATCH_SKIP_NOTARIZE=1, so the disk image is signed and not notarised."
else
  if [[ -n "${APPLE_NOTARY_KEYCHAIN_PROFILE:-}" ]]; then
    notary_args=(--keychain-profile "$APPLE_NOTARY_KEYCHAIN_PROFILE")
  else
    if [[ -z "${APPLE_ID:-}" || -z "${APPLE_APP_SPECIFIC_PASSWORD:-}" || -z "${APPLE_TEAM_ID:-}" ]]; then
      echo "Notarisation needs APPLE_ID, APPLE_APP_SPECIFIC_PASSWORD, and APPLE_TEAM_ID." >&2
      echo "On this Mac you can set APPLE_NOTARY_KEYCHAIN_PROFILE instead." >&2
      exit 1
    fi
    notary_args=(
      --apple-id "$APPLE_ID"
      --password "$APPLE_APP_SPECIFIC_PASSWORD"
      --team-id "$APPLE_TEAM_ID"
    )
  fi

  # Apple's first scan of this app sat In Progress for more than 30 minutes.
  xcrun notarytool submit "$output_dmg" "${notary_args[@]}" --wait --timeout 2h
  xcrun stapler staple "$output_dmg"
  spctl --assess --type open --context context:primary-signature --verbose=4 "$output_dmg"
fi

echo "Wrote $output_dmg"
