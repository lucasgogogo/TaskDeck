#!/bin/zsh
# 编译 TaskDeck。只用 macOS 自带的开发工具（Xcode 或 Command Line Tools），不下载任何东西。
# 用法：zsh build.sh
# 产物：build/TaskDeck.app（苹果芯片和英特尔芯片都能用）
set -euo pipefail
here="${0:A:h}"
bundle_id="${TASKDECK_BUNDLE_ID:-io.github.taskdeck}"
app="$here/build/TaskDeck.app"
work="$here/build/obj"
rm -rf "$app" "$work"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$work"

command -v swiftc >/dev/null 2>&1 || { echo "没有找到 swiftc。先在终端运行 xcode-select --install 装好开发工具，再运行一次。" >&2; exit 1; }

# 网页文件本身没有声明文字编码，这里补上，否则中文是乱码。
{ print -r -- '<!doctype html><html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"></head><body>'; cat "$here/web/workbench.html"; print -r -- '</body></html>'; } > "$app/Contents/Resources/workbench.html"
# 网页层脚本和外形设计文件跟着程序走。先查一遍语法，有错就不往下编。
if command -v node >/dev/null 2>&1; then node --check "$here/web/deck.js"; node --check "$here/web/deck-soft.js"; node --check "$here/web/page-soft.js"; fi
python3 -m json.tool "$here/web/deck-design.json" >/dev/null
cp "$here/web/deck.js" "$here/web/deck-soft.js" "$here/web/page-soft.js" "$here/web/deck-design.json" "$app/Contents/Resources/"
# 样例任务：让 AI 做皮肤时用它出图看效果，不用碰真实任务。
cp "$here/tests/sample-status.json" "$app/Contents/Resources/sample-status.json"
# 其余皮肤（苹果风、Loopy）：各一份设计文件，加上它们用的图。
for skin in "$here"/web/skins/*.json; do python3 -m json.tool "$skin" >/dev/null; done
cp -R "$here/web/skins" "$app/Contents/Resources/skins"
# 程序图标。
cp "$here/assets/TaskDeck.icns" "$app/Contents/Resources/TaskDeck.icns"

cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleIconFile</key><string>TaskDeck</string>
  <key>CFBundleIdentifier</key><string>$bundle_id</string>
  <key>CFBundleName</key><string>TaskDeck</string>
  <key>CFBundleDisplayName</key><string>TaskDeck</string>
  <key>CFBundleExecutable</key><string>TaskDeck</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>0.1.0</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
  <key>LSUIElement</key><true/>
  <key>NSMicrophoneUsageDescription</key><string>工卡上的录音开关要用麦克风。只有你点了“录音”才会录，录音只存在这台电脑上。</string>
  <key>NSAppleEventsUsageDescription</key><string>接了邮箱时，工卡要读 Mac“邮件”App 里这个邮箱收件箱的信，把没读、没回的信放进“等你处理”。只读，不发信、不改信。</string>
  <key>NSHighResolutionCapable</key><true/>
</dict></plist>
PLIST

# 两种芯片各编一份，再合成一个程序。
for arch in arm64 x86_64; do
  swiftc -swift-version 5 -O -target "$arch-apple-macosx13.0" \
    -framework Cocoa -framework WebKit -framework ServiceManagement -framework AVFoundation \
    "$here/src/main.swift" "$here/src/ai.swift" "$here/src/setup.swift" "$here/src/mail.swift" "$here/src/recap.swift" -o "$work/TaskDeck-$arch"
done
lipo -create "$work/TaskDeck-arm64" "$work/TaskDeck-x86_64" -output "$app/Contents/MacOS/TaskDeck"
rm -rf "$work"

# 固定“身份”签名：默认的临时签名每次编译都不一样，系统会当成新程序，麦克风授权就作废了。
# 这里写明“认程序标识”，重新编译后授权还在。没有开发者证书，所以别人第一次打开时 macOS 会拦一下，见 README。
codesign --force --sign - -r="designated => identifier \"$bundle_id\"" "$app" >/dev/null 2>&1
echo "built: $app"
