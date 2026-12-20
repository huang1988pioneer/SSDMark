#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
case "$(uname -m)" in
  arm64) rid=osx-arm64 ;;
  x86_64) rid=osx-x64 ;;
  *) echo "Unsupported architecture" >&2; exit 1 ;;
esac
app="$PWD/release/SSDMark.app"
version=$(dotnet msbuild SSDMark/SSDMark.csproj -getProperty:Version)
mkdir -p "$app/Contents/Resources"
dotnet publish SSDMark/SSDMark.csproj -c Release -r "$rid" --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o "$app/Contents/MacOS"
cp SSDMark/Assets/SSDMark.icns "$app/Contents/Resources/"
cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key><string>com.github.huang1988pioneer.SSDMark</string>
  <key>CFBundleName</key><string>SSDMark</string>
  <key>CFBundleExecutable</key><string>SSDMark</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleIconFile</key><string>SSDMark.icns</string>
  <key>CFBundleShortVersionString</key><string>$version</string>
  <key>CFBundleVersion</key><string>$version</string>
  <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
PLIST
plutil -lint "$app/Contents/Info.plist"
codesign --force --sign - "$app"
codesign --verify "$app"
