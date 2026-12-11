# 随手记、待办、回顾板、每日总结板测试（REQ-19、REQ-20、REQ-21）。用法：
#   powershell -ExecutionPolicy Bypass -File tools\selftest-boards.ps1 [-Exe <TaskDeck.exe>] [-Out <截图文件夹>]
# 全部在临时数据文件夹里跑。会在桌面最底层短暂出现几张测试工卡和伸出板，每张十几秒后自己关掉。
# 给了 -Out 时把每块板的截图留在那里。最后一行打印 PASS 或 FAIL。
# -Root <文件夹>：临时数据放在这个文件夹下面（不给就放系统临时文件夹）。-SkipRealStamp：不去列真实数据文件夹（真工卡开着时它自己会改文件，比对没有意义）。
param(
    [string]$Exe = (Join-Path $PSScriptRoot "..\build\TaskDeck\TaskDeck.exe"),
    [string]$Out = "",
    [string]$Root = "",
    [switch]$SkipRealStamp
)
$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
if (-not (Test-Path $Exe)) { throw "找不到 $Exe，先运行 build.ps1" }
Import-Module (Join-Path $PSScriptRoot "DeckTest.psm1") -Force
$utf8 = New-Object System.Text.UTF8Encoding $false
$before = if ($SkipRealStamp) { "skipped" } else { Get-RealStamp }
$root = Join-Path $(if ($Root) { $Root } else { [IO.Path]::GetTempPath() }) ("TaskDeck-boards-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $root | Out-Null
if ($Out) { New-Item -ItemType Directory -Force $Out | Out-Null }
$failed = 0
function Check([string]$name, [bool]$ok, [string]$info = "") {
    if (-not $ok) { $script:failed++ }
    Write-Output ("{0,-40} {1} {2}" -f $name, $(if ($ok) { "ok" } else { "FAIL" }), $info)
}
# 每项一个新的临时数据文件夹（名字已设好，不弹引导页）。
function New-Support([string]$name) {
    $d = Join-Path $root $name
    New-Item -ItemType Directory -Force $d | Out-Null
    [IO.File]::WriteAllText((Join-Path $d "config.json"), '{"operator_name":"测试"}', $utf8)
    return $d
}
function Keep-Shot([string]$support, [string]$name) {
    if (-not $Out) { return }
    Get-ChildItem $support -Filter "board-*.png" -ErrorAction SilentlyContinue | ForEach-Object { Copy-Item $_.FullName (Join-Path $Out "$name.png") -Force }
}
function Line([string]$text, [string]$prefix) { (($text -split "`r?`n") | Where-Object { $_ -like "$prefix*" }) -join " " }

# 0. 加密格式（命令行）
$ErrorActionPreference = "Continue"
$nb = (& $Exe --notebook-selftest (Join-Path $root "nb") 2>&1 | ForEach-Object { "$_" }) -join " "
$ErrorActionPreference = "Stop"
Check "notebook encryption" ($nb.Trim().EndsWith("PASS")) $nb.Trim()

# 1. 随手记全流程：打字、取名、换签、粗体、加密码、上锁、输错、输对、去掉密码
$s = New-Support "memo"
$t = Invoke-TestDeck $Exe $s @{ "TASKDECK_MEMO_FLOW" = "1" } 150
$l = Line $t "memo_flow"; if (-not $l) { $l = $t.Trim() }
Check "memo flow" ($l -like "*PASS") $l
Keep-Shot $s "memo"

# 2. 待办：自己加一条
$s = New-Support "todo-add"
$t = Invoke-TestDeck $Exe $s @{ "TASKDECK_TODO_ADD_SELFTEST" = "1" } 90
$l = Line $t "todo_add_selftest"; if (-not $l) { $l = $t.Trim() }
Check "todo add" ($l.Contains("step1=rowHidden=false handler=true") -and $l.Contains("saved=[自测加的一条]") -and $l -match "shown=.*自测加的一条") $l
Keep-Shot $s "todo"

# 3. 待办：打勾（用一份带今天每小时待办的状态文件）
$today = [TimeZoneInfo]::ConvertTime([DateTimeOffset]::Now, [TimeZoneInfo]::FindSystemTimeZoneById("Eastern Standard Time")).ToString("yyyy-MM-dd")
$yesterday = ([DateTime]::ParseExact($today, "yyyy-MM-dd", $null)).AddDays(-1).ToString("yyyy-MM-dd")
$status = Join-Path $root "status.json"
$demo = Get-Content -Raw -Encoding UTF8 (Join-Path (Split-Path $Exe) "web\demo-status.json") | ConvertFrom-Json
$demo.recap.date = $today
$demo.recap.hours = @(
    [pscustomobject]@{ hour = "09"; from = "09:00"; to = "10:00"; status = "ok"; recorded_minutes = 42; summary = "整理了自动任务的清单。"; density = "丰富"; notes = @("清单分成三类", "下周再看一次"); todos = @([pscustomobject]@{ who = "我"; what = "把清单发给同事"; when = "今天" }) },
    [pscustomobject]@{ hour = "10"; from = "10:00"; to = "11:00"; status = "none"; recorded_minutes = 0; summary = ""; density = "适中"; notes = @(); todos = @() }
)
$demo.recap.days = @([pscustomobject]@{ date = $yesterday; status = "ok"; summary = "昨天一句话总结。"; notes = @("重点一"); hours = @("09", "10") })
[IO.File]::WriteAllText($status, ($demo | ConvertTo-Json -Depth 10), $utf8)
$s = New-Support "todo-tick"
$t = Invoke-TestDeck $Exe $s @{ "TASKDECK_TODO_SELFTEST" = "1"; "TASKDECK_STATUS" = $status } 90
$l = Line $t "todo_selftest"; if (-not $l) { $l = $t.Trim() }
Check "todo tick" ($l.Contains("clicked=把清单发给同事") -and $l.Contains("saved=[$today|09|把清单发给同事]")) $l
Keep-Shot $s "todo-ticked"

# 4. 待办：取消勾，“件事等你办”马上加回去（同一个文件夹，接着上一步的勾）
$t = Invoke-TestDeck $Exe $s @{ "TASKDECK_TODO_UNTICK_SELFTEST" = "1"; "TASKDECK_STATUS" = $status } 90
$l = Line $t "todo_untick_selftest"; if (-not $l) { $l = $t.Trim() }
$m = [regex]::Match($l, "before=(\d+) clicked after=(\d+)")
Check "todo untick" ($m.Success -and ([int]$m.Groups[2].Value) -eq ([int]$m.Groups[1].Value) + 1) $l

# 5. 回顾板、每日总结板能打开（截图看样子）
foreach ($k in @(@("recap", "TASKDECK_OPEN_RECAP"), @("daily", "TASKDECK_OPEN_DAILY"), @("meeting", "TASKDECK_OPEN_MEETING"))) {
    $s = New-Support $k[0]
    if ($k[0] -eq "meeting") {
        # 会议纪要板读的是数据文件夹里的 recap\<日期>\meetings.json（和苹果版同一种格式）。
        New-Item -ItemType Directory -Force (Join-Path $s "recap\$today") | Out-Null
        $meetings = [pscustomobject]@{ schema_version = 1; date = $today; groups = @([pscustomobject]@{ signature = "09"; hours = @("09"); written_at = "$($today)T15:00:00Z"; meetings = @(
            [pscustomobject]@{ title = "自动任务清单对一遍"; hours = @("09"); from = "09:05"; to = "09:40"; people = @("我", "同事甲"); summary = "把清单分成三类，定了下周再看一次。"; topics = @([pscustomobject]@{ title = "清单怎么分"; points = @("按来源分三类") }); decisions = @("下周再看一次"); open = @(); todos = @([pscustomobject]@{ who = "我"; what = "把清单发给同事"; when = "今天" }) }) }) }
        [IO.File]::WriteAllText((Join-Path $s "recap\$today\meetings.json"), ($meetings | ConvertTo-Json -Depth 10), $utf8)
    }
    $t = Invoke-TestDeck $Exe $s @{ $k[1] = "1"; "TASKDECK_STATUS" = $status } 90
    $l = Line $t "open_"; if (-not $l) { $l = $t.Trim() }
    Check "open $($k[0]) board" ($l -like "*shown=true*") $l
    Keep-Shot $s $k[0]
}

# 6. 不走网页的几个入口：完整工作台、管理任务列表的“重新扫描”、改上下班时间窗口、托盘左键弹菜单
$s = New-Support "ui"
$t = Invoke-TestDeck $Exe $s @{ "TASKDECK_UI_SELFTEST" = "1" } 150
$l = Line $t "ui_full"; Check "full workbench opens with name" ($l -like "*shown=true*" -and $l -like "*name=测试 expected=测试*" -and $l -like "*shot=True*") $l
$l = Line $t "ui_rescan"; Check "task list rescan button" ($l -like "*button=True done=True*" -and $l -match "items=\d+" -and $l -like "*扫到*") $l
$l = Line $t "ui_editduty"; Check "edit duty window opens" ($l -like "*shown=true*") $l
$l = Line $t "ui_tray"; Check "tray left click + rescan menu item" ($l -like "*method=true*" -and $l -like "*rescan_item=true*") $l
if ($Out) { Get-ChildItem $s -Filter "ui-*.png" -ErrorAction SilentlyContinue | ForEach-Object { Copy-Item $_.FullName (Join-Path $Out $_.Name) -Force } }

$after = if ($SkipRealStamp) { "skipped" } else { Get-RealStamp }
Check "real data dirs unchanged" ($before -eq $after) "before=$before after=$after"
Remove-Item -Recurse -Force $root -ErrorAction SilentlyContinue
$verdict = if ($failed -eq 0) { "PASS" } else { "FAIL ($failed)" }
Write-Output "selftest-boards $verdict"
if ($failed -ne 0) { exit 1 }
