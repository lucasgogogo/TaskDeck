# 扫描测试（REQ-09~12）。用法：
#   powershell -ExecutionPolicy Bypass -File tools\selftest-scan.ps1 [-Exe <TaskDeck.exe>]
# 全部在临时文件夹里跑：用 TASKDECK_HOME 换掉用户文件夹，用 TASKDECK_SCHEDULED_FIXTURE 代替系统计划任务。
# 不新建、不修改、不运行任何系统计划任务。最后一行打印 PASS 或 FAIL。
param([string]$Exe = (Join-Path $PSScriptRoot "..\build\TaskDeck\TaskDeck.exe"))
$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
if (-not (Test-Path $Exe)) { throw "找不到 $Exe，先运行 build.ps1" }
$utf8 = New-Object System.Text.UTF8Encoding $false

$realDirs = @((Join-Path $env:APPDATA "TaskDeck"), (Join-Path $env:LOCALAPPDATA "TaskDeck"))
function Get-RealStamp {
    $parts = foreach ($real in $realDirs) {
        if (-not (Test-Path $real)) { "absent"; continue }
        $items = Get-ChildItem $real -Recurse -Force | Where-Object { $_.FullName -notlike "*\TaskDeck\WebView2*" } | Sort-Object FullName | ForEach-Object { "$($_.FullName)|$($_.Length)|$($_.LastWriteTimeUtc.Ticks)" }
        "$(@($items).Count) items " + (($items -join "`n").GetHashCode())
    }
    return ($parts -join " / ")
}
$before = Get-RealStamp

$root = Join-Path ([IO.Path]::GetTempPath()) ("TaskDeck-scan-" + [guid]::NewGuid().ToString("N"))
$home2 = Join-Path $root "home"
$support = Join-Path $root "support"
New-Item -ItemType Directory -Force $home2, $support | Out-Null
$secret = "SECRET-TOKEN-0451"   # 放进参数和 prompt 里，输出里不许出现

# Codex：一个开着（prompt 是多行字符串，里面故意写了像键的行），一个暂停。
$codexA = Join-Path $home2 ".codex\automations\alpha"; New-Item -ItemType Directory -Force $codexA | Out-Null
[IO.File]::WriteAllText((Join-Path $codexA "automation.toml"), @"
version = 1
name = "测试任务甲"
prompt = """
name = "假名字"
status = "PAUSED"
token = $secret
"""
status = "ACTIVE"
rrule = "FREQ=DAILY;BYHOUR=9;BYMINUTE=15;BYSECOND=0"
"@, $utf8)
$codexB = Join-Path $home2 ".codex\automations\beta"; New-Item -ItemType Directory -Force $codexB | Out-Null
[IO.File]::WriteAllText((Join-Path $codexB "automation.toml"), "name = `"测试任务乙`"`nstatus = `"PAUSED`"`nrrule = `"FREQ=MINUTELY;INTERVAL=15`"`n", $utf8)
New-Item -ItemType Directory -Force (Join-Path $home2 ".codex\automations\.hidden-salt") | Out-Null
# prompt 里有转义的 \"""、以 [ 开头的行，后面跟着像键的行：都不许被当成任务的值。
$codexC = Join-Path $home2 ".codex\automations\gamma"; New-Item -ItemType Directory -Force $codexC | Out-Null
[IO.File]::WriteAllText((Join-Path $codexC "automation.toml"), @"
name = "测试任务丙"
prompt = """
use \""" quotes
name = "LEAK-$secret"
[not-a-table]
"""
status = "ACTIVE"
rrule = "rrule:freq=weekly;interval=2;byday=mo;freq=weekly"
"@, $utf8)
# 单引号多行字符串（没有转义）。
$codexD = Join-Path $home2 ".codex\automations\delta"; New-Item -ItemType Directory -Force $codexD | Out-Null
[IO.File]::WriteAllText((Join-Path $codexD "automation.toml"), "name = 'delta 任务'`nprompt = '''`nstatus = `"PAUSED`"`nname = `"LEAK2-$secret`"`n'''`nstatus = `"ACTIVE`"`nrrule = `"DTSTART:20260101T000000Z\nRRULE:FREQ=MONTHLY;BYMONTHDAY=1`"`n", $utf8)

# Claude：一个正常的定时任务；一个没有开头信息块的（正文里的 description 不许显示）。
$claude = Join-Path $home2 ".claude\scheduled-tasks\daily-check"; New-Item -ItemType Directory -Force $claude | Out-Null
[IO.File]::WriteAllText((Join-Path $claude "SKILL.md"), "---`nname: daily-check`ndescription: 每天检查一遍`n---`n正文里的 $secret 不许读出来`n", $utf8)
$claude2 = Join-Path $home2 ".claude\scheduled-tasks\no-frontmatter"; New-Item -ItemType Directory -Force $claude2 | Out-Null
[IO.File]::WriteAllText((Join-Path $claude2 "SKILL.md"), "# no frontmatter`ndescription: BODY-$secret`n", $utf8)

# —— Claude 的运行记录（照新版苹果版的规则）——
# 假的 %APPDATA%\Claude\claude-code-sessions\<账号>\<组织>\：scheduled-tasks.json 是任务清单，local_*.json 是每次运行的会话文件。
$now = Get-Date
$epoch = [DateTime]::new(1970, 1, 1, 0, 0, 0, [DateTimeKind]::Utc)
function Ms([DateTime]$d) { [long]($d.ToUniversalTime() - $epoch).TotalMilliseconds }
function Iso([DateTime]$d) { $d.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'") }
$sessions = Join-Path $home2 "AppData\Roaming\Claude\claude-code-sessions\acct-1\org-1"; New-Item -ItemType Directory -Force $sessions | Out-Null
$soon = $now.AddMinutes(-10)   # 10 分钟前该跑：还在 20 分钟宽限期里
$late = $now.AddMinutes(-30)   # 30 分钟前该跑：过了宽限期
$claudeTasks = @(
    @{ id = "ran-ok";    displayName = "按时跑了";   enabled = $true;  cronExpression = "* * * * *"; lastRunAt = (Iso $now.AddMinutes(-5)); createdAt = 0 },
    @{ id = "missed";    displayName = "超时没跑";   enabled = $true;  cronExpression = "0 * * * *"; lastRunAt = (Iso $now.AddHours(-5));   createdAt = 0 },
    @{ id = "failed";    displayName = "跑了但卡住"; enabled = $true;  cronExpression = "* * * * *"; lastRunAt = (Iso $now.AddMinutes(-3)); createdAt = 0 },
    @{ id = "paused";    displayName = "暂停的";     enabled = $false; cronExpression = "0 9 * * *"; createdAt = 0 },
    @{ id = "grace";     displayName = "宽限期内";   enabled = $true;  cronExpression = "$($soon.Minute) $($soon.Hour) * * *"; lastRunAt = (Iso $soon.AddDays(-1)); createdAt = 0 },
    @{ id = "late";      displayName = "过了宽限期"; enabled = $true;  cronExpression = "$($late.Minute) $($late.Hour) * * *"; lastRunAt = (Iso $late.AddDays(-1)); createdAt = 0 },
    @{ id = "running";   displayName = "正在跑";     enabled = $true;  cronExpression = "* * * * *"; lastRunAt = (Iso $now.AddMinutes(-2)); createdAt = 0 },
    @{ id = "stopped";   displayName = "没跑完就停"; enabled = $true;  cronExpression = "0 0 29 2 *"; lastRunAt = (Iso $now.AddHours(-3)); createdAt = 0 },
    @{ id = "oldrun";    displayName = "记录太旧";   enabled = $true;  cronExpression = "0 0 29 2 *"; lastRunAt = (Iso $now.AddDays(-10)); createdAt = 0 },
    @{ id = "done-once"; displayName = "一次性跑完"; enabled = $false; fireAt = (Ms $now.AddDays(-1)); createdAt = 0 }
)
[IO.File]::WriteAllText((Join-Path $sessions "scheduled-tasks.json"), (@{ scheduledTasks = $claudeTasks; recordedSkips = @() } | ConvertTo-Json -Depth 5), $utf8)
function New-Session([string]$name, [string]$taskId, [DateTime]$started, $category, [string]$detail = "", [string]$need = "", $activity = $null) {
    # title 和 transcript 是会话里的对话内容：工卡不许读出来。
    $s = @{ sessionId = $name; scheduledTaskId = $taskId; createdAt = (Ms $started); title = "TITLE-$secret"; transcript = "对话内容 $secret" }
    if ($activity) { $s.lastActivityAt = (Ms $activity) }
    if ($category) { $s.postTurnSummary = @{ status_category = $category; status_detail = $detail; needs_action = $need } }
    $file = Join-Path $sessions "local_$name.json"
    [IO.File]::WriteAllText($file, ($s | ConvertTo-Json -Depth 5), $utf8)
    return $file
}
New-Session "a1" "ran-ok"  $now.AddMinutes(-5) "completed" "一切正常" | Out-Null
New-Session "a0" "ran-ok"  $now.AddHours(-2)   "blocked"   "旧的一次，不该被用上" | Out-Null   # 只看最近一次
New-Session "b1" "failed"  $now.AddMinutes(-3) "blocked"   "卡在登录" "要重新登录" | Out-Null
New-Session "c1" "grace"   $soon.AddDays(-1)   "completed" "" | Out-Null
New-Session "d1" "late"    $late.AddDays(-1)   "completed" "" | Out-Null
New-Session "e1" "running" $now.AddMinutes(-2) $null "" "" $now.AddMinutes(-1) | Out-Null
New-Session "f1" "stopped" $now.AddHours(-3)   $null "" "" $now.AddHours(-3) | Out-Null
$oldFile = New-Session "g1" "oldrun" $now.AddDays(-10) "completed" "太旧的记录"
(Get-Item $oldFile).LastWriteTime = $now.AddDays(-10)   # 9 天前改的会话文件不看
[IO.File]::WriteAllText((Join-Path $sessions "local_broken.json"), "{ not json", $utf8)   # 坏的会话文件：跳过，不影响别的

# —— Codex 的运行记录 ——
# 假的 ~\.codex\sqlite\codex.db（用 Windows 自带的 winsqlite3.dll 建），加一个假的 codex app-server（只回答 thread/read）。
Add-Type -Namespace TaskDeckTest -Name Sq -MemberDefinition @"
[System.Runtime.InteropServices.DllImport("winsqlite3")] public static extern int sqlite3_open(byte[] file, out System.IntPtr db);
[System.Runtime.InteropServices.DllImport("winsqlite3")] public static extern int sqlite3_exec(System.IntPtr db, byte[] sql, System.IntPtr callback, System.IntPtr arg, System.IntPtr error);
[System.Runtime.InteropServices.DllImport("winsqlite3")] public static extern int sqlite3_close(System.IntPtr db);
"@
function Sec([DateTime]$d) { [long]($d.ToUniversalTime() - $epoch).TotalSeconds }
$dbDir = Join-Path $home2 ".codex\sqlite"; New-Item -ItemType Directory -Force $dbDir | Out-Null
$dbFile = Join-Path $dbDir "codex.db"
# 模拟同一对话的多次定时触发。固定时分秒，避免整分附近秒与毫秒取整不同。
$dailyStart = $now.Date.AddDays(-1).AddHours(9).AddMinutes(3).AddSeconds(15)
$cutStart = $dailyStart.AddMinutes(-30)
$unconfirmed = 'stale', 'unmarked', 'no-start', 'ambiguous', 'different'
$missingRows = foreach ($id in $unconfirmed) {
    "insert into automations values ('$id', '$id', 'ACTIVE', 'heartbeat', 'FREQ=DAILY', null, $(Ms $dailyStart), 't-shared', null);"
}
$sql = @"
create table automations (id text primary key, name text, status text, kind text, rrule text, next_run_at integer, last_run_at integer, target_thread_id text, prompt text);
create table automation_runs (automation_id text, thread_id text, created_at integer);
create table active_chat_turns (thread_id text);
insert into active_chat_turns values ('t-live'), ('t-shared');
insert into automations values ('live', '尚未收尾', 'ACTIVE', 'heartbeat', 'FREQ=DAILY', null, $(Ms $dailyStart), 't-live', null);
insert into automations values ('halt', '确实中断', 'ACTIVE', 'heartbeat', 'FREQ=DAILY', null, $(Ms $dailyStart), 't-halt', null);
insert into automations values ('alpha', null, 'ACTIVE', 'cron', null, $(Ms $now.AddMinutes(10)), $(Sec $now.AddHours(-1)), null, 'PROMPT-$secret');
insert into automations values ('beta', '测试任务乙', 'PAUSED', 'cron', null, null, null, null, null);
insert into automations values ('gamma', null, 'ACTIVE', 'cron', null, $(Ms $now.AddMinutes(10)), $(Sec $now.AddHours(-2)), null, null);
insert into automations values ('epsilon', '库里才有：超时没跑', 'ACTIVE', 'cron', 'FREQ=HOURLY', $(Ms $now.AddHours(-1)), $(Sec $now.AddHours(-2)), null, null);
insert into automations values ('zeta', '库里才有：正在跑', 'ACTIVE', 'heartbeat', 'FREQ=HOURLY', $(Ms $now.AddMinutes(-10)), $(Sec $now.AddHours(-1)), 't-zeta', null);
insert into automations values ('eta', '库里才有：没跑过', 'ACTIVE', 'cron', 'FREQ=DAILY;BYHOUR=9', $(Ms $now.AddHours(1)), null, null, null);
insert into automations values ('daily', '定时完成', 'ACTIVE', 'heartbeat', 'FREQ=DAILY', null, $(Ms $dailyStart), 't-shared', null);
insert into automations values ('cut', '定时中断', 'ACTIVE', 'heartbeat', 'FREQ=DAILY', null, $(Sec $cutStart), 't-shared', null);
insert into automations values ('old-cron', '只剩旧记录', 'ACTIVE', 'cron', null, null, $(Ms $dailyStart), null, null);
$($missingRows -join "`n")
insert into automation_runs values ('alpha', 't-old', $(Sec $now.AddDays(-2))), ('alpha', 't-alpha', $(Ms $now.AddHours(-1))),
    ('gamma', 't-gamma', $(Sec $now.AddHours(-2))), ('beta', 't-beta', 5), ('old-cron', 't-stale', $(Ms $dailyStart.AddDays(-1)));
"@
$db = [IntPtr]::Zero
$rc = [TaskDeckTest.Sq]::sqlite3_open($utf8.GetBytes($dbFile + "`0"), [ref]$db)
$rc2 = [TaskDeckTest.Sq]::sqlite3_exec($db, $utf8.GetBytes($sql + "`0"), [IntPtr]::Zero, [IntPtr]::Zero, [IntPtr]::Zero)
[void][TaskDeckTest.Sq]::sqlite3_close($db)
if ($rc -ne 0 -or $rc2 -ne 0) { throw "建测试库失败 open=$rc exec=$rc2" }
$fakeCodex = Join-Path $root "fake-codex.ps1"
$codexLog = Join-Path $root "fake-codex.log"
function New-HeartbeatTurn([string]$id, [DateTime]$start, [string]$status) {
    $output = "<heartbeat>`r`n  <automation_id>$id</automation_id>`r`n  <current_time_iso>$(Iso $start)</current_time_iso>`r`n  <instructions>$secret</instructions>`r`n</heartbeat>"
    return @{ status = $status; startedAt = (Sec $start); items = @(
        @{ type = 'functionCallOutput'; namespace = 'agent'; name = 'automation_run'; output = $output }
    ) }
}
$done = New-HeartbeatTurn 'daily' $dailyStart 'completed'
$done.completedAt = Ms $dailyStart.AddMinutes(7)
$cut = New-HeartbeatTurn 'cut' $cutStart 'interrupted'
$cut.startedAt = Ms $cutStart.AddSeconds(1)
$noStart = New-HeartbeatTurn 'no-start' $dailyStart 'failed'
$noStart.Remove('startedAt')
$noStart.completedAt = Sec $dailyStart
$manual = New-HeartbeatTurn 'unmarked' $dailyStart 'interrupted'
# 即使手动消息引用了完整标记，也不能算自动触发。
$manual.items = @(@{ type = 'userMessage'; content = @(@{ type = 'text'; text = $manual.items[0].output }) })
$threads = @{
    't-alpha' = @(
        @{ status = 'completed'; startedAt = (Sec $now.AddHours(-1)) }
        @{ status = 'interrupted'; startedAt = (Sec $now.AddMinutes(-15)) }
    )
    't-gamma' = @(
        @{ status = 'failed'; startedAt = (Ms $now.AddHours(-2)) }
        @{ status = 'completed'; startedAt = (Sec $now.AddMinutes(-5)) }
    )
    't-stale' = @(@{ status = 'failed'; startedAt = (Ms $dailyStart.AddDays(-1)) })
    't-zeta' = @(New-HeartbeatTurn 'zeta' $now.AddHours(-1) 'inProgress')
    't-live' = @(New-HeartbeatTurn 'live' $dailyStart 'interrupted')
    't-halt' = @(New-HeartbeatTurn 'halt' $dailyStart 'interrupted')
    't-shared' = @(
        New-HeartbeatTurn 'stale' $dailyStart.AddDays(-1) 'failed'
        $cut
        @{ status = 'completed'; startedAt = (Sec $cutStart.AddMinutes(3)); items = @(@{ type = 'userMessage' }) }
        New-HeartbeatTurn 'other-id' $dailyStart 'failed'
        $manual
        $noStart
        New-HeartbeatTurn 'ambiguous' $dailyStart 'failed'
        New-HeartbeatTurn 'ambiguous' $dailyStart 'interrupted'
        $done
        @{ status = 'interrupted'; startedAt = (Sec $dailyStart.AddMinutes(40)); items = @(@{ type = 'userMessage' }) }
    )
}
[IO.File]::WriteAllText((Join-Path $root 'turns.json'), ($threads | ConvertTo-Json -Depth 12 -Compress), $utf8)
[IO.File]::WriteAllText($fakeCodex, @"
# 模拟接口返回每条对话的所有轮次。
if (`$args[0] -ne 'app-server') { exit 3 }
`$threads = [IO.File]::ReadAllText((Join-Path `$PSScriptRoot 'turns.json')) | ConvertFrom-Json
while ((`$line = [Console]::In.ReadLine()) -ne `$null) {
    try { `$m = `$line | ConvertFrom-Json } catch { continue }
    Add-Content -LiteralPath '$codexLog' -Value ("{0} {1}" -f `$m.method, `$m.params.threadId)
    if (`$m.method -eq 'initialize') { [Console]::Out.WriteLine('{"id":' + `$m.id + ',"result":{}}') }
    elseif (`$m.method -eq 'thread/read') {
        `$reply = @{ id = `$m.id; result = @{ thread = @{ turns = `$threads.(`$m.params.threadId) } } }
        [Console]::Out.WriteLine((ConvertTo-Json -InputObject `$reply -Depth 12 -Compress))
    }
    [Console]::Out.Flush()
}
"@, $utf8)

# 计划任务（测试文件代替系统）。
$h = $home2
$fixture = @(
    @{ path = "\Mine-Broken";   state = "ready";    last_result = 1;      actions = @(@{ execute = "$h\scripts\job.exe"; arguments = "--key $secret" }) },
    @{ path = "\Mine-Disabled"; state = "disabled"; last_result = 0;      actions = @(@{ execute = "$h\scripts\job2.cmd" }) },
    @{ path = "\Mine-Running";  state = "running";  last_result = 267009; actions = @(@{ execute = "C:\Windows\System32\wscript.exe"; arguments = "`"$h\OneDrive\run.vbs`"" }) },
    @{ path = "\Mine-NeverRun"; state = "ready";    last_result = 267011; actions = @(@{ execute = "pythonw.exe"; working_directory = "$h\work" }) },
    @{ path = "\Mine-Python";   state = "ready";    last_result = 0;      actions = @(@{ execute = "$h\AppData\Local\Programs\Python\pythonw.exe"; arguments = "$h\work\a.py" }) },
    @{ path = "\Updater-InAppData"; state = "ready"; last_result = 0;     actions = @(@{ execute = "$h\AppData\Roaming\Zoom\bin\Zoom.exe"; arguments = "--update" }) },
    @{ path = "\Updater-ProgramFiles"; state = "ready"; last_result = 1;  actions = @(@{ execute = "C:\Program Files\Vendor\update.exe" }) },
    @{ path = "\Updater-PF-UserArg"; state = "ready"; last_result = 1;    actions = @(@{ execute = "`"$env:ProgramFiles\Vendor\update.exe`""; arguments = "/log $h\Documents\x.log" }) },
    @{ path = "\Mine-Terminated"; state = "ready"; last_result = 267014;  actions = @(@{ execute = "$h\scripts\long.exe" }) },
    @{ path = "\Mine-NoSchedule"; state = "ready"; last_result = 267013;  actions = @(@{ execute = "$h\scripts\once.exe" }) },
    @{ path = "\Mine-Shutdown";   state = "ready"; last_result = -1073741510; actions = @(@{ execute = "$h\scripts\svc.exe" }) }
)
$fixtureFile = Join-Path $root "scheduled.json"
[IO.File]::WriteAllText($fixtureFile, ($fixture | ConvertTo-Json -Depth 5), $utf8)

$failed = 0
function Check([string]$name, [bool]$ok, [string]$info = "") {
    if (-not $ok) { $script:failed++ }
    Write-Output ("{0,-48} {1} {2}" -f $name, $(if ($ok) { "ok" } else { "FAIL" }), $info)
}

function Invoke-Dump([string]$out, [string]$fixturePath = $fixtureFile, [string]$statusFile = $null) {
    $keep = @{}
    foreach ($k in "TASKDECK_SUPPORT_DIR", "TASKDECK_HOME", "TASKDECK_SCHEDULED_FIXTURE", "TASKDECK_STATUS", "TASKDECK_CONFIG", "TASKDECK_AI_TOOL") { $keep[$k] = [Environment]::GetEnvironmentVariable($k) }
    try {
        [Environment]::SetEnvironmentVariable("TASKDECK_STATUS", $(if ($statusFile) { $statusFile } else { $null }))
        [Environment]::SetEnvironmentVariable("TASKDECK_CONFIG", $null)
        [Environment]::SetEnvironmentVariable("TASKDECK_SUPPORT_DIR", $support)
        [Environment]::SetEnvironmentVariable("TASKDECK_HOME", $home2)
        [Environment]::SetEnvironmentVariable("TASKDECK_AI_TOOL", $fakeCodex)   # 假的 codex，只用来读对话状态
        [Environment]::SetEnvironmentVariable("TASKDECK_SCHEDULED_FIXTURE", $fixturePath)
        $ErrorActionPreference = "Continue"
        $text = & $Exe --dump-status $out 2>&1 | Out-String
        $code = $LASTEXITCODE
        $ErrorActionPreference = "Stop"
        if ($code -ne 0) { Write-Output $text }
        return $code
    } finally { foreach ($k in $keep.Keys) { [Environment]::SetEnvironmentVariable($k, $keep[$k]) } }
}

function Find-Task($snap, [string]$id) { foreach ($p in $snap.projects) { foreach ($t in $p.tasks) { if ($t.id -eq $id) { return $t } } }; return $null }

# 1. 不隐藏任何任务。
$out1 = Join-Path $root "out1.json"
$code = Invoke-Dump $out1
Check "dump exit code" ($code -eq 0) "exit=$code"
$raw1 = [IO.File]::ReadAllText($out1)
$s1 = $raw1 | ConvertFrom-Json
$local = $s1.projects | Where-Object { $_.id -eq "local" }
Check "broken task is bad" ((Find-Task $s1 "win:\Mine-Broken").state -eq "bad") (Find-Task $s1 "win:\Mine-Broken").detail
Check "bad task turns its group red" ($local.state -eq "bad")
# 异常的：计划任务 2 个，Claude 4 个，Codex 3 个（一次失败、两次中断）。
Check "counts.bad = 9 (card turns red)" ($s1.counts.bad -eq 9) "bad=$($s1.counts.bad)"
Check "disabled task is paused" ((Find-Task $s1 "win:\Mine-Disabled").state -eq "paused")
Check "running task is ok" ((Find-Task $s1 "win:\Mine-Running").state -eq "ok")
Check "never-run task is unknown (grey)" ((Find-Task $s1 "win:\Mine-NeverRun").state -eq "unknown")
Check "python in AppData + own script is kept" ($null -ne (Find-Task $s1 "win:\Mine-Python"))
Check "AppData updater excluded" ($null -eq (Find-Task $s1 "win:\Updater-InAppData"))
Check "Program Files updater excluded" ($null -eq (Find-Task $s1 "win:\Updater-ProgramFiles"))
$alpha = Find-Task $s1 "codex:alpha"
Check "独立任务完成后，手动中断不影响结果" ($alpha.state -eq "ok" -and $alpha.detail -like "*跑完" -and -not $alpha.running_now) $alpha.detail
Check "codex name not taken from prompt" ($alpha.name -eq "测试任务甲") $alpha.name
Check "codex schedule in Chinese" ($alpha.schedule -eq "每天 09:15") $alpha.schedule
Check "codex PAUSED is paused" ((Find-Task $s1 "codex:beta").state -eq "paused")
Check "codex dot-folder skipped" ($null -eq (Find-Task $s1 "codex:.hidden-salt"))
Check "claude task is unknown (grey)" ((Find-Task $s1 "claude:daily-check").state -eq "unknown")
Check "claude description from frontmatter" ((Find-Task $s1 "claude:daily-check").detail -eq "每天检查一遍")
Check "Program Files exe + user arg excluded" ($null -eq (Find-Task $s1 "win:\Updater-PF-UserArg"))
Check "0x41306 terminated is bad" ((Find-Task $s1 "win:\Mine-Terminated").state -eq "bad")
Check "0x41305 no schedule is unknown" ((Find-Task $s1 "win:\Mine-NoSchedule").state -eq "unknown")
Check "0xC000013A shutdown is ok" ((Find-Task $s1 "win:\Mine-Shutdown").state -eq "ok")
$gamma = Find-Task $s1 "codex:gamma"
Check 'escaped triple quote in prompt does not leak' ($gamma.name -eq "测试任务丙") "$($gamma.name)"
Check "独立任务失败后，手动成功不能掩盖失败" ($gamma.state -eq "bad" -and $gamma.detail -like "*运行失败") $gamma.detail
Check "lowercase / duplicate rrule keys" ($gamma.schedule -eq "每 2 周（周一）") $gamma.schedule
$delta = Find-Task $s1 "codex:delta"
Check "''' literal prompt does not leak" ($delta.name -eq "delta 任务") "$($delta.name)"
Check "codex: task missing from run records defaults to green" ($delta.state -eq "ok") $delta.detail
$eps = Find-Task $s1 "codex:epsilon"
Check "codex: overdue alone stays green" ($eps.state -eq "ok" -and $eps.detail -like "*未确认运行结果") $eps.detail
$zeta = Find-Task $s1 "codex:zeta"
Check "codex: 10 min late is within grace, heartbeat thread running" ($zeta.state -eq "ok" -and $zeta.running_now -eq $true) $zeta.detail
$eta = Find-Task $s1 "codex:eta"
Check "codex: never ran defaults to green" ($eta.state -eq "ok" -and $eta.detail -eq "还没有运行过" -and $eta.schedule -eq "每天 09:00") "$($eta.detail) / $($eta.schedule)"
$daily = Find-Task $s1 "codex:daily"
Check "09:10 定时完成后 09:43 手动中断，保留完成时间" ($daily.state -eq "ok" -and $daily.detail -like "*09:10 跑完" -and -not $daily.running_now) $daily.detail
$cut = Find-Task $s1 "codex:cut"
Check "定时中断后手动成功，仍显示原中断时间" ($cut.state -eq "bad" -and $cut.detail -like "*08:33 运行被中断") $cut.detail
$live = Find-Task $s1 "codex:live"
$halt = Find-Task $s1 "codex:halt"
Check "末轮仍在执行时不提前报中断" ($live.state -eq "ok" -and $live.detail -like "*未确认运行结果" -and -not $live.can_fix) $live.detail
Check "末轮已中断且不在执行时仍可修复" ($halt.state -eq "bad" -and $halt.detail -like "*09:03 运行被中断" -and $halt.can_fix) $halt.detail
foreach ($id in ($unconfirmed + 'old-cron')) {
    $t = Find-Task $s1 "codex:$id"
    Check "缺少可靠的本轮证据，保持绿色并注明未确认 $id" ($t.state -eq "ok" -and -not $t.running_now -and $t.detail -match '读不到|未确认') $t.detail
}
$asked = @(Get-Content $codexLog -Encoding UTF8)
Check "接口只读，共用对话只查一次，跳过暂停任务" (($asked -join "|") -eq 'initialize |initialized |thread/read t-alpha|thread/read t-gamma|thread/read t-halt|thread/read t-live|thread/read t-shared|thread/read t-zeta') ($asked -join "|")
# Claude 的运行记录
$t = Find-Task $s1 "claude:ran-ok"
Check "claude: ran on time is ok" ($t.state -eq "ok" -and $t.detail -like "*跑完：一切正常" -and $t.name -eq "按时跑了" -and -not $t.running_now) $t.detail
$t = Find-Task $s1 "claude:missed"
Check "claude: overdue is bad" ($t.state -eq "bad" -and $t.detail -like "该在*跑，没有跑*") $t.detail
$t = Find-Task $s1 "claude:failed"
Check "claude: ran but blocked is bad" ($t.state -eq "bad" -and $t.detail -like "*卡住，要人处理：要重新登录") $t.detail
$t = Find-Task $s1 "claude:paused"
Check "claude: disabled is paused" ($t.state -eq "paused" -and $t.paused -eq $true -and $t.schedule -eq "每天 09:00") "$($t.detail) / $($t.schedule)"
$t = Find-Task $s1 "claude:grace"
Check "claude: due 10 min ago is still within grace" ($t.state -eq "ok" -and $t.detail -like "*跑完") $t.detail
$t = Find-Task $s1 "claude:late"
Check "claude: due 30 min ago, past grace, is bad" ($t.state -eq "bad" -and $t.detail -like "该在*跑，没有跑*") $t.detail
$t = Find-Task $s1 "claude:running"
Check "claude: no result yet, active 1 min ago = running" ($t.state -eq "ok" -and $t.running_now -eq $true) $t.detail
$t = Find-Task $s1 "claude:stopped"
Check "claude: no result, silent for 3h (>90 min) is bad" ($t.state -eq "bad" -and $t.detail -like "*没有跑完就停了") $t.detail
$t = Find-Task $s1 "claude:oldrun"
Check "claude: session file older than 9 days not used" ($t.state -eq "unknown" -and $t.detail -like "*找不到这次的运行记录") $t.detail
Check "claude: finished one-off task not listed" ($null -eq (Find-Task $s1 "claude:done-once"))
$fields = @((Find-Task $s1 "claude:ran-ok").PSObject.Properties.Name | Sort-Object) -join ","
Check "task fields same as before" ($fields -eq "can_fix,can_pause,can_rerun,detail,id,kind,name,paused,paused_at,running_now,schedule,state") $fields
Check "DTSTART + RRULE, BYMONTHDAY" ($delta.schedule -eq "每月 1 日") $delta.schedule
Check "SKILL.md without frontmatter shows no body" ((Find-Task $s1 "claude:no-frontmatter").detail -eq "运行记录在 Claude 应用里")
Check "no scan problems" ($null -eq $s1.scan_problems -and $null -eq $s1.overall)
Check "secret never appears in output" (-not $raw1.Contains($secret) -and -not $raw1.Contains("LEAK"))
# 计划任务 8 + Claude 11（清单里 9 个 + 只有说明文件的 2 个）+ Codex 17。
Check "total = 36" ($s1.counts.total -eq 36) "total=$($s1.counts.total)"

# 2. 隐藏两个任务（写进测试文件夹的 state.json，等于“保存后重启程序”）。
[IO.File]::WriteAllText((Join-Path $support "state.json"), '{ "pinned": false, "hidden_tasks": ["win:\\Mine-Broken", "codex:beta"] }', $utf8)
$out2 = Join-Path $root "out2.json"
$code = Invoke-Dump $out2
$s2 = [IO.File]::ReadAllText($out2) | ConvertFrom-Json
Check "dump exit code (hidden)" ($code -eq 0)
Check "hidden task gone" ($null -eq (Find-Task $s2 "win:\Mine-Broken") -and $null -eq (Find-Task $s2 "codex:beta"))
Check "total = 34 after hiding" ($s2.counts.total -eq 34) "total=$($s2.counts.total)"
# 隐藏了一个异常任务，所以只少 1 个。
Check "bad count drops after hiding the broken task" ($s2.counts.bad -eq 8) "bad=$($s2.counts.bad)"
Remove-Item (Join-Path $support "state.json")

# 3. 计划任务读取失败（测试文件坏了）：这一类显示“扫描失败”，另外两类照样在，卡片变成异常而不是“正常”。
$badFixture = Join-Path $root "broken.json"
[IO.File]::WriteAllText($badFixture, "{ not json", $utf8)
$out3 = Join-Path $root "out3.json"
$code = Invoke-Dump $out3 $badFixture
$s3 = [IO.File]::ReadAllText($out3) | ConvertFrom-Json
Check "broken fixture: dump still works" ($code -eq 0)
Check "broken fixture: failure row shown grey" ((Find-Task $s3 "scan-failed:local").state -eq "unknown")
Check "broken fixture: codex and claude still there" ($null -ne (Find-Task $s3 "codex:alpha") -and $null -ne (Find-Task $s3 "claude:daily-check"))
Check "broken fixture: overall is bad, not ok" ($s3.overall.state -eq "bad" -and @($s3.scan_problems).Count -eq 1) "$($s3.overall.headline)"

# 4. 设置了 status_file（这里用 TASKDECK_STATUS）：直接用那个文件，不扫描。
$demo = Join-Path (Split-Path $Exe) "web\demo-status.json"
$out4 = Join-Path $root "out4.json"
$code = Invoke-Dump $out4 $fixtureFile $demo
$s4 = [IO.File]::ReadAllText($out4) | ConvertFrom-Json
Check "status_file wins, no scan" ($code -eq 0 -and $s4.machine -eq "DEMO-PC" -and $null -eq (Find-Task $s4 "codex:alpha"))

$after = Get-RealStamp
Check "real data dir unchanged" ($before -eq $after) "before=$before after=$after"
Remove-Item -Recurse -Force $root
$verdict = if ($failed -eq 0) { "PASS" } else { "FAIL ($failed)" }
Write-Output "selftest-scan $verdict"
if ($failed -ne 0) { exit 1 }
