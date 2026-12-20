#!/bin/zsh
# Compile Claudio.app (Swift natif, sans Xcode projet).  Usage : ./build.sh [--install]
set -e
cd "$(dirname "$0")"
APP=build/Claudio.app
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"

swiftc -O -swift-version 5 -parse-as-library -target arm64-apple-macos15.0 \
  Sources/*.swift -o "$APP/Contents/MacOS/Claudio"

cat > "$APP/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleName</key><string>Claudio</string>
  <key>CFBundleDisplayName</key><string>Claudio</string>
  <key>CFBundleIdentifier</key><string>local.sacha.claudio</string>
  <key>CFBundleExecutable</key><string>Claudio</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>1.0</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>LSMinimumSystemVersion</key><string>15.0</string>
  <key>LSUIElement</key><true/>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSMicrophoneUsageDescription</key><string>Claudio t'écoute pour que tu pilotes ton Mac à la voix.</string>
  <key>NSSpeechRecognitionUsageDescription</key><string>Claudio transcrit ta voix sur l'appareil.</string>
  <key>NSScreenCaptureUsageDescription</key><string>Claudio regarde l'écran pour t'aider à utiliser ton Mac.</string>
</dict></plist>
PLIST

# Certificat local stable « Claudio Local » si présent (les autorisations macOS survivent aux recompilations)
ID=$(security find-identity -p codesigning 2>/dev/null | awk '/"Claudio Local"/{print $2; exit}')
codesign --force --sign "${ID:--}" "$APP" >/dev/null
echo "OK → $APP"
if [[ "$1" == "--install" ]]; then
  rm -rf /Applications/Claudio.app && cp -R "$APP" /Applications/ && echo "Installé dans /Applications"
fi
