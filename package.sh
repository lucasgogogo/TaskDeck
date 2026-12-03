#!/bin/zsh
# 打安装包（Mac 版）：一个 .dmg（双击打开，把 TaskDeck 拖进“应用程序”）和一个源码压缩包，放到 dist/。
# 用法：zsh package.sh            日期默认是今天，也可以 zsh package.sh 2026-12-03
set -euo pipefail
here="${0:A:h}"
day="${1:-$(date +%Y-%m-%d)}"
dist="$here/dist"
mkdir -p "$dist"
zsh "$here/build.sh"

# 窗口里的底图：一支箭头和一句话。
stage="$(mktemp -d)"
mkdir "$stage/.background"
python3 "$here/assets/dmg-background.py" "$stage/.background/bg.png"
cp -R "$here/build/TaskDeck.app" "$stage/TaskDeck.app"
ln -s /Applications "$stage/Applications"

dmg="$dist/TaskDeck-mac-$day.dmg"
tmp="$(mktemp -d)/rw.dmg"
hdiutil create -quiet -volname "TaskDeck" -srcfolder "$stage" -fs HFS+ -format UDRW -ov "$tmp"
mount="$(hdiutil attach -readwrite -noverify -noautoopen "$tmp" | awk -F'\t' '/\/Volumes\//{print $NF}' | tail -1)"
# 摆好图标位置。访达不让摆（没给权限）也不影响安装，只是窗口不那么整齐。
osascript <<OSA >/dev/null 2>&1 || echo "（没能摆图标位置，安装包照常能用）"
tell application "Finder"
  tell disk "TaskDeck"
    open
    set current view of container window to icon view
    set toolbar visible of container window to false
    set statusbar visible of container window to false
    set bounds of container window to {200, 160, 840, 580}
    set opts to icon view options of container window
    set arrangement of opts to not arranged
    set icon size of opts to 120
    set background picture of opts to file ".background:bg.png"
    set position of item "TaskDeck.app" of container window to {170, 200}
    set position of item "Applications" of container window to {470, 200}
    update without registering applications
    delay 1
    close
  end tell
end tell
OSA
sync
hdiutil detach -quiet "$mount"
rm -f "$dmg"
hdiutil convert -quiet "$tmp" -format UDZO -imagekey zlib-level=9 -o "$dmg"

# 源码压缩包：和 Git 最新快照一致。
if git -C "$here" rev-parse HEAD >/dev/null 2>&1; then
  git -C "$here" archive --format=zip --prefix="TaskDeck-mac-source-$day/" -o "$dist/TaskDeck-mac-source-$day.zip" HEAD
fi
ls -la "$dist"
