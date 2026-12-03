#!/bin/zsh
# 自动检查：编译 → 用 tests/sample-status.json 里的样例任务、在一个空的临时“家目录”里离屏出图（不碰你自己的任务、设置和随手记）→ 看有没有报错、内容有没有排不下。
# 用法：zsh check.sh            出的图在 build/check/ 里，可以打开看
set -euo pipefail
here="${0:A:h}"
zsh "$here/build.sh" >/dev/null
out="$here/build/check"
rm -rf "$out"; mkdir -p "$out"
fake_home="$(mktemp -d)"
trap 'rm -rf "$fake_home"' EXIT
bin="$here/build/TaskDeck.app/Contents/MacOS/TaskDeck"
failed=0
for skin in eva apple loopy; do
for state in normal alert fixing waiting paused many boot; do
  # EVA 的图名字不带皮肤（和以前一样）；另外两个皮肤的图叫 apple-normal.png 这样。
  if [[ $skin == eva ]]; then label="$state"; else label="$skin-$state"; fi
  line="$(CFFIXED_USER_HOME="$fake_home" "$bin" --render "$out/$label.png" --skin "$skin" --state "$state" --status "$here/tests/sample-status.json" 2>&1 | grep '^report: ' || true)"
  if [[ -z "$line" ]]; then echo "✗ $label：没有出图"; failed=1; continue; fi
  verdict="$(print -r -- "${line#report: }" | python3 -c '
import json, sys
r = json.load(sys.stdin)
problems = []
if r.get("errors"): problems.append("网页报错 %s" % r["errors"])
for key in ("content_overflow_px", "readouts_overflow_px"):
    if (r.get(key) or 0) > 0: problems.append("%s=%s" % (key, r[key]))
print("; ".join(problems))')"
  if [[ -n "$verdict" ]]; then echo "✗ $label：$verdict"; failed=1; else echo "✓ $label"; fi
done
done
# 程序自带的三个自测（都只写临时目录）：随手记加密、上下班计时、录音回顾（假的转文字和假的 AI）。
for test in notebook attendance recap; do
  dir="$(mktemp -d)"
  if CFFIXED_USER_HOME="$fake_home" "$bin" --$test-selftest "$dir" 2>&1 | grep -q PASS; then echo "✓ $test 自测"; else echo "✗ $test 自测"; failed=1; fi
  rm -rf "$dir"
done
if (( failed )); then echo "有检查没通过"; exit 1; fi
echo "全部通过，图在 $out"
