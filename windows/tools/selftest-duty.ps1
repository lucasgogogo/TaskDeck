# 上下班测试（REQ-13）。用法：
#   powershell -ExecutionPolicy Bypass -File tools\selftest-duty.ps1 [-Exe <TaskDeck.exe>]
# 两项，都在临时文件夹里跑：
#   1. --attendance-selftest：上下班规则（照苹果版的检查项，外加苹果版文件格式互通、多伦多分日）。
#   2. TASKDECK_DUTY_SELFTEST：打开一张测试工卡，像真人一样点“离开中”上班、再点“下班”开关下班，走真实的点击路径。
#      会在桌面最底层短暂出现一张测试工卡，十几秒后自己关掉。
# 最后一行打印 PASS 或 FAIL。
# -Root <文件夹>：临时数据放在这个文件夹下面（不给就放系统临时文件夹）。-SkipRealStamp：不去列真实数据文件夹（真工卡开着时它自己会改文件，比对没有意义）。
param([string]$Exe = (Join-Path $PSScriptRoot "..\build\TaskDeck\TaskDeck.exe"), [string]$Root = "", [switch]$SkipRealStamp)
$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
if (-not (Test-Path $Exe)) { throw "找不到 $Exe，先运行 build.ps1" }

Import-Module (Join-Path $PSScriptRoot "DeckTest.psm1") -Force
$before = if ($SkipRealStamp) { "skipped" } else { Get-RealStamp }
$root = Join-Path $(if ($Root) { $Root } else { [IO.Path]::GetTempPath() }) ("TaskDeck-duty-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $root | Out-Null
$failed = 0
function Check([string]$name, [bool]$ok, [string]$info = "") {
    if (-not $ok) { $script:failed++ }
    Write-Output ("{0,-40} {1} {2}" -f $name, $(if ($ok) { "ok" } else { "FAIL" }), $info)
}

# 1. 规则
$ErrorActionPreference = "Continue"
$text = (& $Exe --attendance-selftest (Join-Path $root "rules") 2>&1 | ForEach-Object { "$_" }) -join " "
$code = $LASTEXITCODE
$ErrorActionPreference = "Stop"
Check "attendance rules" ($code -eq 0 -and $text.Trim() -eq "PASS") $text.Trim()

# 2. 真实点击
# 三套皮肤各点一遍：EVA 是先点“离开中”斜带、再点“下班”开关；苹果风、Loopy 上班下班是同一个按钮，点两次。
foreach ($skin in "eva", "apple", "loopy") {
    $support = Join-Path $root "deck-$skin"
    New-Item -ItemType Directory -Force $support | Out-Null
    [IO.File]::WriteAllText((Join-Path $support "config.json"), '{"operator_name":"测试"}', (New-Object System.Text.UTF8Encoding $false))
    $text = Invoke-TestDeck $Exe $support @{ "TASKDECK_DUTY_SELFTEST" = "1"; "TASKDECK_SKIN" = $skin } 90
    $line = (($text -split "`r?`n") | Where-Object { $_ -like "duty_selftest*" }) -join " "
    if (-not $line) { $line = $text.Trim() }
    Check "real click ($skin): in, then out" ($line -like "*PASS") $line
}

$after = if ($SkipRealStamp) { "skipped" } else { Get-RealStamp }
Check "real data dir unchanged" ($before -eq $after) "before=$before after=$after"
Remove-Item -Recurse -Force $root -ErrorAction SilentlyContinue
$verdict = if ($failed -eq 0) { "PASS" } else { "FAIL ($failed)" }
Write-Output "selftest-duty $verdict"
if ($failed -ne 0) { exit 1 }
