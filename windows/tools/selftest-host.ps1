# 界面这一块的测试：新点击规则、伸出板（待办、回顾、每日总结、会议纪要、随手记）、完整页面、换皮肤、叫 AI 来修、忽略、删除。用法：
#   powershell -ExecutionPolicy Bypass -File tools\selftest-host.ps1 [-Exe <TaskDeck.exe>] [-Root <临时文件夹>] [-Out <存图文件夹>] [-Only tour,fix,...] [-Keep]
# 全部在临时数据文件夹里跑（TASKDECK_SUPPORT_DIR）。点击走浏览器内核的输入接口，不动真的鼠标键盘；“叫 AI 来修”用假的 AI 工具，不调真的 AI。
# 会在桌面最底层短暂出现几张测试工卡、伸出板和完整页面窗口，做完自己关掉。给了 -Out 时把每一步的图留在那里。
# -Only 可选：tour、fix、engine、ignore、delete、open、skin、prompt、gate。最后一行打印 PASS 或 FAIL。
param(
    [string]$Exe = (Join-Path $PSScriptRoot "..\build\TaskDeck\TaskDeck.exe"),
    [string]$Root = "",
    [string]$Out = "",
    [string[]]$Only = @(),
    [switch]$Keep
)
$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
if (-not (Test-Path $Exe)) { throw "找不到 $Exe，先运行 build.ps1" }
$Exe = (Resolve-Path $Exe).Path
$Only = @($Only | ForEach-Object { $_ -split "," } | Where-Object { $_ })   # 用 -File 运行时，逗号隔开的几项会当成一个字符串传进来
Import-Module (Join-Path $PSScriptRoot "DeckTest.psm1") -Force
$utf8 = New-Object System.Text.UTF8Encoding $false
$utf8bom = New-Object System.Text.UTF8Encoding $true
$root = Join-Path $(if ($Root) { $Root } else { [IO.Path]::GetTempPath() }) ("TaskDeck-host-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Force $root | Out-Null
if ($Out) { New-Item -ItemType Directory -Force $Out | Out-Null }
Write-Output "临时文件夹：$root"
$failed = 0
function Check([string]$name, [bool]$ok, [string]$info = "") {
    if (-not $ok) { $script:failed++ }
    Write-Output ("{0,-44} {1} {2}" -f $name, $(if ($ok) { "ok" } else { "FAIL" }), $info)
}
function Want([string]$name) { return ($Only.Count -eq 0) -or ($Only -contains $name) }
function Lines([string]$text, [string]$prefix) { @(($text -split "`r?`n") | Where-Object { $_ -like "$prefix*" }) }
function Keep-Shots([string]$support, [string]$prefix = "") {
    if (-not $Out) { return }
    Get-ChildItem (Join-Path $support "shots") -Filter "*.png" -ErrorAction SilentlyContinue | ForEach-Object { Copy-Item $_.FullName (Join-Path $Out ($prefix + $_.Name)) -Force }
}

$today = [TimeZoneInfo]::ConvertTime([DateTimeOffset]::Now, [TimeZoneInfo]::FindSystemTimeZoneById("Eastern Standard Time")).ToString("yyyy-MM-dd")
function Day-Before([int]$n) { ([DateTime]::ParseExact($today, "yyyy-MM-dd", $null)).AddDays(-$n).ToString("yyyy-MM-dd") }
$yesterday = Day-Before 1
$earlier = Day-Before 2

# 每项一个新的临时数据文件夹：名字已设好（不弹引导页）；一份状态文件（程序自带的 sample-status.json 加上今天的回顾、两天的每日总结、
# 一件“等你处理”的事）；数据文件夹里放好会议纪要和每日总结的文件（和苹果版同一种摆法：recap\<日期>\meetings.json、recap\<日期>\day.json）。
function New-Support([string]$name, [string]$skin = "") {
    $d = Join-Path $root $name
    New-Item -ItemType Directory -Force $d | Out-Null
    # setup_done：已经设置过，不弹第一次打开的设置框。
    $config = if ($skin) { '{"operator_name":"测试员","setup_done":true,"skin":"' + $skin + '"}' } else { '{"operator_name":"测试员","setup_done":true}' }
    [IO.File]::WriteAllText((Join-Path $d "config.json"), $config, $utf8)

    $status = Get-Content -Raw -Encoding UTF8 (Join-Path (Split-Path $Exe) "web\sample-status.json") | ConvertFrom-Json
    $days = @(
        [pscustomobject]@{ date = $yesterday; status = "ok"; summary = "和供应商对完了报价单，下午把自动任务的清单分成了三类。"; notes = @("报价单第三行的单价要改", "清单按来源分成三类", "周三前给出交付计划"); hours = @("09", "10", "14"); generated_at = "$($yesterday)T23:00:00-05:00" },
        [pscustomobject]@{ date = $earlier; status = "ok"; summary = "整理了上周的会议记录，补了两份纪要。"; notes = @("两份纪要已经发给同事"); hours = @("10"); generated_at = "$($earlier)T23:00:00-05:00" }
    )
    $recap = [pscustomobject]@{
        schema_version = 1; generated_at = "$($today)T17:00:00Z"; time_zone = "America/Toronto"; date = $today
        hours = @(
            [pscustomobject]@{ hour = "09"; from = "09:00"; to = "10:00"; status = "ok"; recorded_minutes = 42; summary = "和供应商对了一遍报价单，定了下周交付的批次。"; density = "丰富"; notes = @("报价单第三行的单价要改", "下周三前给出交付计划"); todos = @([pscustomobject]@{ who = "我"; what = "把改好的报价单发给供应商"; when = "今天" }, [pscustomobject]@{ who = "同事甲"; what = "确认仓库下周能收货"; when = "周三前" }); summarized_at = "$($today)T15:05:00Z" },
            [pscustomobject]@{ hour = "10"; from = "10:00"; to = "11:00"; status = "ok"; recorded_minutes = 18; summary = "看了一遍自动任务的运行情况，没有新的问题。"; density = "适中"; notes = @("十三个任务都在跑"); todos = @(); summarized_at = "$($today)T16:05:00Z" },
            [pscustomobject]@{ hour = "11"; from = "11:00"; to = "12:00"; status = "none"; recorded_minutes = 0; summary = ""; density = "适中"; notes = @(); todos = @() }
        )
        manual = @(); attendance = @(); days = $days
    }
    $status | Add-Member -NotePropertyName recap -NotePropertyValue $recap -Force
    $waiting = @([pscustomobject]@{ id = "wait-1"; kind = "decision"; task = $status.projects[0].tasks[0].id; title = "示例：要不要重跑一次？"; detail = "示例背景：昨晚这一项跑到一半停了。"; options = @([pscustomobject]@{ key = "yes"; label = "重跑" }, [pscustomobject]@{ key = "no"; label = "先不" }); status = "open"; created_at = "$($today)T13:00:00Z"; answer = $null; close_note = $null; received_at = $null; started_at = $null; progress_note = $null; closed_at = $null })
    $status | Add-Member -NotePropertyName waiting -NotePropertyValue $waiting -Force
    $status.counts | Add-Member -NotePropertyName waiting -NotePropertyValue 1 -Force
    [IO.File]::WriteAllText((Join-Path $d "status.json"), ($status | ConvertTo-Json -Depth 20), $utf8)

    foreach ($day in $days) {
        New-Item -ItemType Directory -Force (Join-Path $d "recap\$($day.date)") | Out-Null
        $file = [pscustomobject]@{ schema_version = 1; date = $day.date; status = "ok"; summary = $day.summary; notes = $day.notes; hours_used = $day.hours; generated_at = $day.generated_at }
        [IO.File]::WriteAllText((Join-Path $d "recap\$($day.date)\day.json"), ($file | ConvertTo-Json -Depth 10), $utf8)
    }
    New-Item -ItemType Directory -Force (Join-Path $d "recap\$today") | Out-Null
    $m1 = [pscustomobject]@{ schema_version = 1; date = $today; groups = @([pscustomobject]@{ signature = "09"; hours = @("09"); written_at = "$($today)T15:10:00Z"; meetings = @(
        [pscustomobject]@{ title = "和供应商对报价单"; hours = @("09"); from = "09:05"; to = "09:48"; people = @("我", "同事甲", "供应商乙"); summary = "对完了报价单，第三行单价要改；下周交付分两批。"
            topics = @([pscustomobject]@{ title = "报价单"; points = @("第三行单价和合同对不上", "运费单列") }, [pscustomobject]@{ title = "交付"; points = @("分两批，周三第一批") })
            decisions = @("第三行按合同价改", "下周分两批交付"); open = @("第二批的日期还没定")
            todos = @([pscustomobject]@{ who = "我"; what = "把改好的报价单发给供应商"; when = "今天" }, [pscustomobject]@{ who = "同事甲"; what = "确认仓库下周能收货"; when = "周三前" }) }) }) }
    [IO.File]::WriteAllText((Join-Path $d "recap\$today\meetings.json"), ($m1 | ConvertTo-Json -Depth 12), $utf8)
    $m2 = [pscustomobject]@{ schema_version = 1; date = $yesterday; groups = @([pscustomobject]@{ signature = "14"; hours = @("14"); written_at = "$($yesterday)T20:10:00Z"; meetings = @(
        [pscustomobject]@{ title = "自动任务清单对一遍"; hours = @("14"); people = @("我", "同事甲"); summary = "把清单分成三类，定了下周再看一次。"; topics = @(); decisions = @("下周再看一次"); open = @(); todos = @() }) }) }
    [IO.File]::WriteAllText((Join-Path $d "recap\$yesterday\meetings.json"), ($m2 | ConvertTo-Json -Depth 12), $utf8)
    return $d
}

# 假的 AI 工具：读完交给它的话，等几秒，第一次说没修好、第二次说修好了。每次把收到的参数和话存成 call-N.txt。
function New-FakeAi([string]$dir) {
    New-Item -ItemType Directory -Force $dir | Out-Null
    $file = Join-Path $dir "fake-ai.ps1"
    [IO.File]::WriteAllText($file, @'
try { [Console]::InputEncoding = [Text.Encoding]::UTF8; [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }
$said = [Console]::In.ReadToEnd()
$dir = Split-Path $MyInvocation.MyCommand.Path
$n = 1 + @(Get-ChildItem $dir -Filter "call-*.txt").Count
[IO.File]::WriteAllText((Join-Path $dir "call-$n.txt"), (($args -join " ") + "`n" + $said), (New-Object Text.UTF8Encoding $false))
Start-Sleep -Seconds 5
if ($n -eq 1) { "查了这个任务的上次结果，退出码是 1。"; "结果：没修好，脚本文件不在原来的位置了" }
else { "按补充的说明看了日志。"; "结果：已修好，重新登记了任务并试跑通过" }
'@, $utf8bom)
    return $file
}

# ---- 1. 三套皮肤各把工卡上每一格点一遍 ----
if (Want "tour") {
    foreach ($skin in "apple", "eva", "loopy") {
        $s = New-Support "tour-$skin"
        $t = Invoke-TestDeck $Exe $s @{ "TASKDECK_TOUR_SELFTEST" = "1"; "TASKDECK_SKIN" = $skin; "TASKDECK_STATUS" = (Join-Path $s "status.json") } 240
        $tour = Lines $t "tour"
        $tour | ForEach-Object { Write-Output "  [$skin] $_" }
        foreach ($step in "blank", "todo", "recap", "daily", "meeting", "memo", "full", "wait") {
            $l = ($tour | Where-Object { $_ -like "tour_$step *" }) -join " "
            Check "tour $skin : $step" ($l -like "*PASS" -or $l -like "*SKIP*") $(if ($l) { "" } else { $t.Trim() })
        }
        $menu = ($tour | Where-Object { $_ -like "tour_menu *" }) -join " "
        Check "tour $skin : menu has skin list" ($menu -like "*换皮肤（现在：*" -and $menu -like "*帮我做一个自己的皮肤*" -and $menu -like "*打开自己做的皮肤的文件夹*" -and $menu -like "*重新扫描自动任务*" -and $menu -like "*管理任务列表*") ""
        Keep-Shots $s
    }
}

# ---- 2. 叫 AI 来修（假工具）：先没修好，再带补充说明修好 ----
if (Want "engine") {
    $s = New-Support "engine" "eva"
    $home2 = Join-Path $s "home"; New-Item -ItemType Directory -Force (Join-Path $home2 "scripts") | Out-Null
    $cfg = Join-Path $s "config.json"
    [IO.File]::WriteAllText($cfg, '{"operator_name":"测试员","setup_done":true,"skin":"eva","ai_engine":"claude","future_key":123}', $utf8)
    $fixtureFile = Join-Path $s "scheduled.json"
    $jobs = @(@{path="\示例任务";state="ready";last_result=1;actions=@(@{execute="$home2\scripts\job.exe"})},@{path="\正常任务";state="ready";last_result=0;actions=@(@{execute="$home2\scripts\ok.exe"})})
    [IO.File]::WriteAllText($fixtureFile, ($jobs | ConvertTo-Json -Depth 5), $utf8)
    $mail = Join-Path $s "mail-test.json"
    [IO.File]::WriteAllText($mail, '{"accounts":[{"name":"测试邮箱"}],"messages":[]}', $utf8)
    # Windows PowerShell 的 -File 不能接收最后一个独立的 "-"，只把要核对的开关交给替身。
    $fake = Join-Path $s "fake-engine.cmd"
    [IO.File]::WriteAllText($fake, '@powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0fake-engine.ps1" %1 %5 %7', $utf8)
    [IO.File]::WriteAllText((Join-Path $s "fake-engine.ps1"), @'
try { [Console]::InputEncoding = [Text.Encoding]::UTF8; [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }
$said = [Console]::In.ReadToEnd()
if ($args -contains "--no-auto-update") { [IO.File]::WriteAllText("$PSScriptRoot\failed-trial.txt","ok"); exit 2 }
if ($args[0] -ne "exec" -or !($args -contains "-o")) { exit 3 }
if ($said.Contains("TASKDECK-OK") -and $args -contains "--sandbox") { "TASKDECK-OK"; exit 0 }
if ($args -contains "--dangerously-bypass-approvals-and-sandbox" -and $said.Contains("示例任务")) {
    [IO.File]::WriteAllText("$PSScriptRoot\codex-exec.txt","ok")
    Start-Sleep -Seconds 4
    "结果：已修好，模拟任务运行正常"
    exit 0
}
exit 4
'@, $utf8bom)
    foreach ($mode in "switch","reopen") {
        $t = Invoke-TestDeck $Exe $s @{ "TASKDECK_FIX_SELFTEST" = $mode; "TASKDECK_HOME" = $home2; "TASKDECK_SCHEDULED_FIXTURE" = $fixtureFile; "TASKDECK_MAIL_FIXTURE" = $mail; "TASKDECK_AI_TOOL" = $fake } 100
        Write-Output $t
        $end = if ($mode -eq "switch") { "settings-step-03" } else { "codex-repair" }
        Check "engine: $mode" ($t.Contains("engine_$mode $end PASS") -and !$t.Contains("FAIL"))
    }
    $saved = [IO.File]::ReadAllText($cfg) | ConvertFrom-Json
    Check "engine: preserved settings" ($saved.ai_engine -eq "codex" -and $saved.future_key -eq 123 -and $saved.skin -eq "eva")
    Check "engine: failed trial, repair via codex" ((Test-Path "$s\failed-trial.txt") -and (Test-Path "$s\codex-exec.txt"))
    Keep-Shots $s
}

if (Want "fix") {
    $s = New-Support "fix"
    $home2 = Join-Path $s "home"; New-Item -ItemType Directory -Force (Join-Path $home2 "scripts") | Out-Null
    $fixture = @(
        @{ path = "\Mine-Broken"; state = "ready"; last_result = 1; actions = @(@{ execute = "$home2\scripts\job.exe" }) },
        @{ path = "\Mine-Fine"; state = "ready"; last_result = 0; actions = @(@{ execute = "$home2\scripts\ok.exe" }) }
    )
    $fixtureFile = Join-Path $s "scheduled.json"
    [IO.File]::WriteAllText($fixtureFile, ($fixture | ConvertTo-Json -Depth 5), $utf8)
    $fake = New-FakeAi (Join-Path $s "fake")
    $t = Invoke-TestDeck $Exe $s @{ "TASKDECK_FIX_SELFTEST" = "1"; "TASKDECK_HOME" = $home2; "TASKDECK_SCHEDULED_FIXTURE" = $fixtureFile; "TASKDECK_AI_TOOL" = $fake } 240
    Lines $t "fix_" | ForEach-Object { Write-Output "  $_" }
    $l = (Lines $t "fix_selftest") -join " "
    Check "fix: running -> failed, then running -> done" ($l -like "*PASS") $(if ($l) { "" } else { $t.Trim() })
    $rounds = Lines $t "fix_1"
    Check "fix: page shows repair panel while running" (@($rounds | Where-Object { $_ -like "*file=running*panel=1*" }).Count -gt 0) ""
    Check "fix: page shows result after failing" (@($rounds | Where-Object { $_ -like "*file=failed*panel=0*result=?*没修好*" }).Count -gt 0) ""
    $calls = @(Get-ChildItem (Join-Path $s "fake") -Filter "call-*.txt")
    $second = if ($calls.Count -ge 2) { [IO.File]::ReadAllText((Join-Path $s "fake\call-2.txt"), [Text.Encoding]::UTF8) } else { "" }
    Check "fix: fake tool called twice, note passed on" ($calls.Count -eq 2 -and $second.Contains("自检补充：先看日志最后十行") -and $second.Contains("之前修过 1 次没修好")) "calls=$($calls.Count)"
    $saved = if (Test-Path (Join-Path $s "repairs.json")) { [IO.File]::ReadAllText((Join-Path $s "repairs.json"), [Text.Encoding]::UTF8) } else { "" }
    Write-Output "  repairs.json: $saved"
    Keep-Shots $s
}

# ---- 3. 忽略 ----
if (Want "ignore") {
    foreach ($action in "ignore", "done") {
        $s = New-Support "waiting-$action"
        $t = Invoke-TestDeck $Exe $s @{ "TASKDECK_IGNORE_SELFTEST" = $action; "TASKDECK_SKIN" = "loopy"; "TASKDECK_STATUS" = (Join-Path $s "status.json") } 120
        $l = (Lines $t "ignore_selftest") -join " "; Write-Output "  $l"
        $file = if (Test-Path (Join-Path $s "ignored.json")) { [IO.File]::ReadAllText((Join-Path $s "ignored.json"), [Text.Encoding]::UTF8) } else { "" }
        Check "waiting $action saved and removed" ($l -like "*PASS" -and $file.Contains('"wait-1"') -and $file.Contains(" $action")) $(if ($l) { $file -replace "\s+", " " } else { $t.Trim() })
        $watch = (Lines $t "status_watch_selftest") -join " "; Write-Output "  $watch"
        Check "status file replacement refreshes immediately" ($watch -like "*atomic_replace_updated=true*PASS") $watch
        Keep-Shots $s
    }
}

# ---- 4. 删会议纪要、删每日总结 ----
if (Want "delete") {
    $s = New-Support "meeting-delete"
    $t = Invoke-TestDeck $Exe $s @{ "TASKDECK_MEETING_DELETE_SELFTEST" = "1"; "TASKDECK_SKIN" = "apple"; "TASKDECK_STATUS" = (Join-Path $s "status.json") } 120
    $l = (Lines $t "meeting_delete_selftest") -join " "; Write-Output "  $l"
    $file = [IO.File]::ReadAllText((Join-Path $s "recap\$today\meetings.json"), [Text.Encoding]::UTF8)
    Check "meeting delete" ($l -like "*PASS" -and $l -like "*files=2>1*" -and -not $file.Contains("和供应商对报价单") -and $file.Contains("user_edited_at")) $(if ($l) { "" } else { $t.Trim() })
    Keep-Shots $s

    $s = New-Support "daily-delete"
    $t = Invoke-TestDeck $Exe $s @{ "TASKDECK_DAILY_DELETE_SELFTEST" = "1"; "TASKDECK_SKIN" = "eva"; "TASKDECK_STATUS" = (Join-Path $s "status.json") } 120
    $l = (Lines $t "daily_delete_selftest") -join " "; Write-Output "  $l"
    $dayFile = [IO.File]::ReadAllText((Join-Path $s "recap\$yesterday\day.json"), [Text.Encoding]::UTF8)
    $status = [IO.File]::ReadAllText((Join-Path $s "status.json"), [Text.Encoding]::UTF8)
    Check "daily delete: one note, then a whole day" ($l -like "*start=?2 days, 4 notes, open=0?*" -and $l -like "*after_note=?2 days, 3 notes, open=1?*" -and $l -like "*deleted_day=$earlier*" -and $l -like "*after_day=?1 days, 2 notes, open=1?*" -and $l -like "*day_file_status=deleted*") $(if ($l) { "" } else { $t.Trim() })
    Check "daily delete: files follow" (-not $dayFile.Contains("报价单第三行的单价要改") -and $dayFile.Contains("user_edited_at") -and -not $status.Contains("整理了上周的会议记录")) ""
    Keep-Shots $s
}

# ---- 5. 照苹果版的两个开关：点开会议纪要板、打开完整页面 ----
if (Want "open") {
    $s = New-Support "open-meeting"
    $t = Invoke-TestDeck $Exe $s @{ "TASKDECK_OPEN_MEETING" = "open"; "TASKDECK_STATUS" = (Join-Path $s "status.json") } 90
    $l = (Lines $t "open_meeting") -join " "
    Check "TASKDECK_OPEN_MEETING=open" ($l -like "*shown=true*" -and (Test-Path (Join-Path $s "board-meeting.png"))) $(if ($l) { $l } else { $t.Trim() })
    if ($Out -and (Test-Path (Join-Path $s "board-meeting.png"))) { Copy-Item (Join-Path $s "board-meeting.png") (Join-Path $Out "open-meeting-board.png") -Force }

    $s = New-Support "open-full"
    $t = Invoke-TestDeck $Exe $s @{ "TASKDECK_OPEN_FULL" = "400"; "TASKDECK_SKIN" = "loopy"; "TASKDECK_STATUS" = (Join-Path $s "status.json") } 90
    $l = (Lines $t "open_full") -join " "
    Check "TASKDECK_OPEN_FULL" ($l -like "*shown=true*name=测试员*design=loopy*bridge=true*shot=open-full.png*") $(if ($l) { $l } else { $t.Trim() })
    Keep-Shots $s
}

# ---- 6. 换皮肤：记下选择、工卡自己重开 ----
if (Want "skin") {
    $s = New-Support "skin-switch" "eva"
    $t = Invoke-TestDeck $Exe $s @{ "TASKDECK_SKIN_SWITCH_SELFTEST" = "loopy"; "TASKDECK_STATUS" = (Join-Path $s "status.json") } 90
    $l = (Lines $t "skin_switch_selftest") -join " "; Write-Output "  $l"
    # 重开出来的那一张会一直开着：等它把自己的情况写进 diag.txt，再请它退出。
    $diag = Join-Path $s "diag.txt"; $seen = $false
    for ($i = 0; $i -lt 80 -and -not $seen; $i++) { Start-Sleep -Milliseconds 500; if (Test-Path $diag) { $seen = ([IO.File]::ReadAllText($diag, [Text.Encoding]::UTF8)) -match "skin=loopy" } }
    $config = [IO.File]::ReadAllText((Join-Path $s "config.json"), [Text.Encoding]::UTF8) | ConvertFrom-Json
    Check "skin switch: saved, relaunched with new skin" ($l -like "*from=eva pick=loopy*" -and $config.skin -eq "loopy" -and $seen) "config.skin=$($config.skin) relaunched_with_loopy=$seen"
    $keepDir = $env:TASKDECK_SUPPORT_DIR; $env:TASKDECK_SUPPORT_DIR = $s
    try { $ErrorActionPreference = "Continue"; $quit = (& $Exe --quit 2>&1 | ForEach-Object { "$_" }) -join " " } finally { $ErrorActionPreference = "Stop"; $env:TASKDECK_SUPPORT_DIR = $keepDir }
    $left = 1
    for ($i = 0; $i -lt 40 -and $left -gt 0; $i++) { Start-Sleep -Milliseconds 500; $left = @(Get-Process -Name TaskDeck -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $Exe }).Count }
    Check "skin switch: relaunched deck quits when asked" ($quit -like "*quit sent*" -and $left -eq 0) "quit=[$quit] still_running=$left"
}

# ---- 7. 让 AI 做皮肤：交给 AI 的话，和“打开对话”那一步（只演不做） ----
if (Want "prompt") {
    $s = New-Support "skin-maker"
    $fake = New-FakeAi (Join-Path $s "fake")
    $keepEnv = @{}; foreach ($k in "TASKDECK_SUPPORT_DIR", "TASKDECK_REPLY_DRYRUN", "TASKDECK_AI_TOOL") { $keepEnv[$k] = [Environment]::GetEnvironmentVariable($k) }
    try {
        $ErrorActionPreference = "Continue"
        $env:TASKDECK_SUPPORT_DIR = $s
        $prompt = (& $Exe --skin-prompt 2>&1 | ForEach-Object { "$_" }) -join "`n"
        Check "skin prompt: folder, render command, no Mac wording" ($prompt.Contains((Join-Path $s "skins")) -and $prompt.Contains("--render") -and $prompt.Contains("PowerShell") -and $prompt -notmatch "访达|终端|Finder|Library/" -and ($prompt.Replace($env:USERPROFILE, "<用户文件夹>")) -notmatch "Lucas|Huen|瑚恩") "$($prompt.Length) 字"
        & $Exe --skin-open claude 2>&1 | Out-Null
        Check "skin open without dry-run switch refused" ($LASTEXITCODE -eq 2) "exit=$LASTEXITCODE"
        $dry = Join-Path $s "dry-claude.txt"; $env:TASKDECK_REPLY_DRYRUN = $dry
        & $Exe --skin-open claude 2>&1 | Out-Null
        $text = if (Test-Path $dry) { [IO.File]::ReadAllText($dry, [Text.Encoding]::UTF8) } else { "" }
        Check "skin open (claude): dry run" ($text.StartsWith("open claude://code/new?q=") -or $text.StartsWith("terminal powershell.exe")) ($text.Substring(0, [Math]::Min(70, $text.Length)) -replace "\s+", " ")
        $dry = Join-Path $s "dry-codex.txt"; $env:TASKDECK_REPLY_DRYRUN = $dry; $env:TASKDECK_AI_TOOL = $fake
        & $Exe --skin-open codex 2>&1 | Out-Null
        $text = if (Test-Path $dry) { [IO.File]::ReadAllText($dry, [Text.Encoding]::UTF8) } else { "" }
        Check "skin open (codex): PowerShell window, first line" ($text.StartsWith("terminal powershell.exe -NoExit") -and $text.Contains("& '$fake' `$p") -and $text.Contains("它会先问你")) ($text -replace "\s+", " ")
        Check "skin open: nothing really opened" (-not (Test-Path (Join-Path $s "fake\call-1.txt"))) ""
    } finally {
        $ErrorActionPreference = "Stop"
        foreach ($k in $keepEnv.Keys) { [Environment]::SetEnvironmentVariable($k, $keepEnv[$k]) }
    }
}

# ---- 8. 新开关都过门禁：不带临时数据文件夹就不运行 ----
if (Want "gate") {
    foreach ($k in "TASKDECK_TOUR_SELFTEST", "TASKDECK_FIX_SELFTEST", "TASKDECK_IGNORE_SELFTEST", "TASKDECK_OPEN_MEETING", "TASKDECK_MEETING_DELETE_SELFTEST", "TASKDECK_DAILY_DELETE_SELFTEST", "TASKDECK_OPEN_FULL", "TASKDECK_SKIN_SWITCH_SELFTEST", "TASKDECK_REPLY_DRYRUN") {
        $keepKey = [Environment]::GetEnvironmentVariable($k); $keepDir = $env:TASKDECK_SUPPORT_DIR
        try {
            $ErrorActionPreference = "Continue"
            [Environment]::SetEnvironmentVariable($k, "1"); $env:TASKDECK_SUPPORT_DIR = $null
            & $Exe --check-gate 2>&1 | Out-Null
            Check "gate: $k without support dir" ($LASTEXITCODE -eq 2) "exit=$LASTEXITCODE"
        } finally { $ErrorActionPreference = "Stop"; [Environment]::SetEnvironmentVariable($k, $keepKey); $env:TASKDECK_SUPPORT_DIR = $keepDir }
    }
}

if (-not $Keep) { Remove-Item -Recurse -Force $root -ErrorAction SilentlyContinue }
$verdict = if ($failed -eq 0) { "PASS" } else { "FAIL ($failed)" }
Write-Output "selftest-host $verdict"
if ($failed -ne 0) { exit 1 }
