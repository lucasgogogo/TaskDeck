# 邮件测试。用法：
#   powershell -ExecutionPolicy Bypass -File tools\selftest-mail.ps1 [-Exe <TaskDeck.exe>]
# 全部用假数据，在临时文件夹里跑：TASKDECK_MAIL_FIXTURE 代替 Outlook，TASKDECK_AI_TOOL 换成假的 AI。
# 不连 Outlook、不读任何真实邮件、不调用真实 AI。最后一行打印 PASS 或 FAIL。
param([string]$Exe = (Join-Path $PSScriptRoot "..\build\TaskDeck\TaskDeck.exe"))
$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
if (-not (Test-Path $Exe)) { throw "找不到 $Exe，先运行 build.ps1" }
$Exe = (Resolve-Path $Exe).Path
Import-Module (Join-Path $PSScriptRoot "DeckTest.psm1") -Force
$utf8 = New-Object System.Text.UTF8Encoding $false
$before = Get-RealStamp

$root = Join-Path ([IO.Path]::GetTempPath()) ("TaskDeck-mail-" + [guid]::NewGuid().ToString("N"))
$support = Join-Path $root "support"; $home2 = Join-Path $root "home"; $fake = Join-Path $root "fake"
New-Item -ItemType Directory -Force $support, $home2, $fake | Out-Null
$secret = "BODY-SECRET-7731"   # 只放在“已读”和“太旧”的信的正文里：这两种信的正文不许被取走

$failed = 0
function Check([string]$name, [bool]$ok, [string]$info = "") {
    if (-not $ok) { $script:failed++ }
    Write-Output ("{0,-58} {1} {2}" -f $name, $(if ($ok) { "ok" } else { "FAIL" }), $info)
}

# 假的 AI（当成 claude 用）：题目从标准输入来。每次被叫都记一笔，并把题目存下来。
# 规则：正文里有“广告”的判不重要；别的判重要，给三种回复思路（工卡只该留两种）。FAKE_MODE=fail 出错退出，=garbage 答非所问。
$fakeAi = Join-Path $fake "ai.ps1"
[IO.File]::WriteAllText($fakeAi, @'
[Console]::InputEncoding = [Text.Encoding]::UTF8; $in = [Console]::In.ReadToEnd()
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$n = @(Get-ChildItem $env:FAKE_DIR -Filter "prompt-*.txt").Count + 1
[IO.File]::WriteAllText((Join-Path $env:FAKE_DIR "prompt-$n.txt"), $in, (New-Object Text.UTF8Encoding $false))
if ($env:FAKE_MODE -eq "fail") { [Console]::Error.WriteLine("boom: not logged in"); exit 1 }
if ($env:FAKE_MODE -eq "garbage") { [Console]::Out.Write("我看不懂这些邮件"); exit 0 }
$blocks = [regex]::Split($in, "(?m)^\[\d+\]\r?$") | Select-Object -Skip 1
$rows = @(); $i = 0
foreach ($b in $blocks) {
    $i++
    if ($b.Contains("广告")) { $rows += '{"n":' + $i + ',"important":false,"summary":"一封广告","replies":[]}' }
    else { $rows += '{"n":' + $i + ',"important":true,"summary":"摘要' + $i + '","replies":["好的，今天回复","需要再确认一下","第三种不该出现"]}' }
}
[Console]::Out.Write("好的，结果如下：`n[" + ($rows -join ",") + "]`n以上。")
'@, (New-Object System.Text.UTF8Encoding $true))

function Invoke-Cli([string[]]$Arguments, [hashtable]$Envs = @{}, [string]$Support = $support) {
    $all = @{ "TASKDECK_SUPPORT_DIR" = $Support; "TASKDECK_MAIL_FIXTURE" = $fixtureFile; "TASKDECK_AI_TOOL" = $fakeAi; "FAKE_DIR" = $fake; "FAKE_MODE" = $null
              "TASKDECK_HOME" = $null; "TASKDECK_SCHEDULED_FIXTURE" = $null; "TASKDECK_STATUS" = $null; "TASKDECK_CONFIG" = $null }
    foreach ($k in $Envs.Keys) { $all[$k] = $Envs[$k] }
    $keep = @{}
    foreach ($k in $all.Keys) { $keep[$k] = [Environment]::GetEnvironmentVariable($k); [Environment]::SetEnvironmentVariable($k, $all[$k]) }
    $out = Join-Path $root ("out-" + [guid]::NewGuid().ToString("N") + ".txt"); $err = $out + ".err"
    try {
        $p = Start-Process -FilePath $Exe -ArgumentList $Arguments -PassThru -NoNewWindow -RedirectStandardOutput $out -RedirectStandardError $err
        $null = $p.Handle   # 先拿住进程句柄，不然它退出以后读不到退出码
        if (-not $p.WaitForExit(120000)) { try { $p.Kill() } catch { }; return @{ Code = -1; Out = "TIMEOUT"; Err = "" } }
        return @{ Code = $p.ExitCode; Out = [IO.File]::ReadAllText($out, $utf8); Err = [IO.File]::ReadAllText($err, $utf8) }
    } finally { foreach ($k in $keep.Keys) { [Environment]::SetEnvironmentVariable($k, $keep[$k]) } }
}
function Quote([string]$s) { '"' + $s + '"' }
function Read-Json([string]$file) { [IO.File]::ReadAllText($file, $utf8) | ConvertFrom-Json }
function Calls { @(Get-ChildItem $fake -Filter "prompt-*.txt").Count }

$now = Get-Date
function At([double]$hoursAgo) { $now.AddHours(-$hoursAgo).ToString("yyyy-MM-dd'T'HH:mm:ss") }
$fixtureFile = Join-Path $root "mail-fixture.json"
$messages = New-Object System.Collections.ArrayList
function Add-Mail([string]$id, [string]$sender, [string]$subject, [double]$hoursAgo, [bool]$read, [bool]$replied, [string]$body, [string]$account = "工作邮箱") {
    [void]$messages.Add(@{ account = $account; id = $id; sender = $sender; subject = $subject; received = (At $hoursAgo); read = $read; replied = $replied; body = $body })
}
function Save-Fixture($accounts = @(@{ name = "工作邮箱"; address = "me@example.com" }, @{ name = "私人邮箱"; address = "home@example.org" }), [string]$problem = "") {
    $fx = @{ accounts = @($accounts); messages = @($messages) }
    if ($problem) { $fx.problem = $problem }
    [IO.File]::WriteAllText($fixtureFile, ($fx | ConvertTo-Json -Depth 6), $utf8)
}
Add-Mail "<m1@example.com>" '"张三" <zhang@example.com>' "合同请确认" 1 $false $false "你好，`r`n合同已经改好，   请今天确认一下。`r`n谢谢"
Add-Mail "<m2@example.com>" "商城 <shop@example.com>" "双十二大促" 2 $false $false "广告：全场五折，点这里"
Add-Mail "<m3@example.com>" "李四 <li@example.com>" "已经读过的" 3 $true $false "读过的信 $secret"
Add-Mail "<m4@example.com>" "王五 <wang@example.com>" "已经回过的" 4 $false $true "回过的信"
Add-Mail "<m5@example.com>" "赵六 <zhao@example.com>" "五天前的" 120 $false $false "太旧的信 $secret"
Add-Mail "<m6@example.com>" "boss@example.com" "" 5 $false $false ("很长的正文。" * 200)
Add-Mail "<p1@example.org>" "家人 <fam@example.org>" "周末吃饭" 1 $false $false "周末来吃饭吗" "私人邮箱"
Save-Fixture

# —— 门禁 ——
$r = Invoke-Cli @("--mail-accounts") @{ "TASKDECK_SUPPORT_DIR" = $null; "TASKDECK_AI_TOOL" = $null }
Check "gate: fixture switch without temp dir is refused" ($r.Code -eq 2) "exit=$($r.Code)"

# —— 列账号 ——
$r = Invoke-Cli @("--mail-accounts")
$a = $r.Out | ConvertFrom-Json
Check "accounts: two listed with addresses" ($r.Code -eq 0 -and @($a.list).Count -eq 2 -and $a.list[0].name -eq "工作邮箱" -and $a.list[0].address -eq "me@example.com" -and $a.problem -eq "") $r.Out.Replace("`r`n", " ")
$r = Invoke-Cli @("--mail-probe")
Check "probe: prints only connected + count, no names" ($r.Out.Trim() -eq "outlook: 连上了，2 个邮箱") $r.Out.Trim()
Save-Fixture @()
$r = Invoke-Cli @("--mail-accounts"); $a = $r.Out | ConvertFrom-Json
Check "accounts: none -> says no mailbox yet" ($r.Code -eq 1 -and $a.problem -like "Outlook 里还没有邮箱*") $a.problem
Save-Fixture -problem "经典 Outlook 没有打开。先打开 Outlook，再试一次。"
$r = Invoke-Cli @("--mail-accounts"); $a = $r.Out | ConvertFrom-Json
Check "accounts: Outlook problem is reported, no crash" ($r.Code -eq 1 -and @($a.list).Count -eq 0 -and $a.problem -like "经典 Outlook 没有打开*") $a.problem
$r = Invoke-Cli @("--mail-check", (Quote "工作邮箱"), "important", "claude")
$st = Read-Json (Join-Path $support "mail.json")
Check "check: Outlook problem saved in mail.json" ($st.problem -like "经典 Outlook 没有打开*" -and $st.account -eq "工作邮箱" -and $r.Err -like "*没有打开*" -and (Calls) -eq 0) $st.problem
Save-Fixture

# —— 取信 + AI 判断（important）——
$r = Invoke-Cli @("--mail-check", (Quote "工作邮箱"), "important", "claude")
$st = Read-Json (Join-Path $support "mail.json")
$items = @($st.items)
Check "check: exit 0, no problem, problem cleared" ($r.Code -eq 0 -and $null -eq $st.problem -and $st.mode -eq "important" -and $st.account -eq "工作邮箱" -and $st.checked_at -match "^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$") "problem=$($st.problem) err=$($r.Err.Trim())"
Check "check: AI asked once" ((Calls) -eq 1) "calls=$(Calls)"
$prompt = [IO.File]::ReadAllText((Join-Path $fake "prompt-1.txt"), $utf8)
Check "prompt: same wording as Mac, 3 unread+unreplied mails" ($prompt.StartsWith("下面是 3 封还没读、还没回的邮件。逐封判断：") -and $prompt.Contains('格式：[{"n":1,"important":true,"summary":"…","replies":["…","…"]}]') -and $prompt.Contains("发件人：`"张三`" <zhang@example.com>") -and $prompt.Contains("主题：合同请确认") -and $prompt.Contains("正文开头：你好， 合同已经改好， 请今天确认一下。 谢谢"))
Check "prompt: read / replied / old / other mailbox not sent to AI" (-not $prompt.Contains($secret) -and -not $prompt.Contains("已经回过的") -and -not $prompt.Contains("周末吃饭"))
Check "prompt: body start capped at 800 + ellipsis" ($prompt.Contains(("很长的正文。" * 200).Substring(0, 800) + "…`n") -and -not $prompt.Contains(("很长的正文。" * 200).Substring(0, 801)))
Check "items: only the 2 important ones, newest first" ($items.Count -eq 2 -and $items[0].message_id -eq "<m1@example.com>" -and $items[1].message_id -eq "<m6@example.com>") (($items | ForEach-Object { $_.message_id }) -join ",")
$m1 = $items[0]; $m6 = $items[1]
Check "item: fields as on Mac" ($m1.kind -eq "mail" -and $m1.task -eq "mail" -and $m1.status -eq "open" -and @($m1.options).Count -eq 0 -and $m1.id -match "^mail-[0-9a-f]{10}$" -and $m1.account -eq "工作邮箱" -and $m1.subject -eq "合同请确认" -and $m1.created_at -eq (At 1) -and $m1.sender -eq '"张三" <zhang@example.com>') ($m1 | ConvertTo-Json -Compress)
$sha = [BitConverter]::ToString((New-Object Security.Cryptography.SHA1Managed).ComputeHash($utf8.GetBytes("<m1@example.com>"))).Replace("-", "").ToLower().Substring(0, 10)
Check "item: id = mail- + first 10 hex of SHA1(Message-ID)" ($m1.id -eq "mail-$sha") $m1.id
Check "item: title = sender name + subject" ($m1.title -eq "张三：合同请确认" -and $m6.title -eq "boss@example.com：（没有主题）") "$($m1.title) | $($m6.title)"
Check "item: detail = summary, 2 reply ideas, sender" ($m1.detail -eq "摘要1`n回复思路：①好的，今天回复  ②需要再确认一下`n发件人：`"张三`" <zhang@example.com>") $m1.detail.Replace("`n", "\n")
Check "item: preview is one line, capped at 300" ($m1.preview -eq "你好， 合同已经改好， 请今天确认一下。 谢谢" -and $m6.preview.Length -eq 301 -and $m6.preview.EndsWith("…"))
$judged = Read-Json (Join-Path $support "mail-judged.json")
$jk = @($judged.PSObject.Properties.Name | Sort-Object)
Check "judged: the 3 mails AI read, with verdicts" (($jk -join ",") -eq "<m1@example.com>,<m2@example.com>,<m6@example.com>" -and $judged."<m2@example.com>".important -eq $false -and $judged."<m1@example.com>".important -eq $true -and @($judged."<m1@example.com>".replies).Count -eq 2 -and $judged."<m1@example.com>".summary -eq "摘要1") ($jk -join ",")

# —— 缓存：同样的信第二次不再交给 AI ——
$r = Invoke-Cli @("--mail-check", (Quote "工作邮箱"), "important", "claude")
$st = Read-Json (Join-Path $support "mail.json")
Check "cache: second check does not call AI, same items" ((Calls) -eq 1 -and @($st.items).Count -eq 2) "calls=$(Calls)"

# —— 读过的信消失；新信只把新的那封交给 AI；不在收件箱里的记录清掉 ——
($messages | Where-Object { $_.id -eq "<m1@example.com>" }).read = $true
$messages.Remove(($messages | Where-Object { $_.id -eq "<m2@example.com>" }))
Add-Mail "<m7@example.com>" "客户 <client@example.com>" "报价" 0.2 $false $false "请发一份报价"
Save-Fixture
$r = Invoke-Cli @("--mail-check", (Quote "工作邮箱"), "important", "claude")
$st = Read-Json (Join-Path $support "mail.json"); $ids = (@($st.items) | ForEach-Object { $_.message_id }) -join ","
$prompt = [IO.File]::ReadAllText((Join-Path $fake "prompt-2.txt"), $utf8)
Check "new mail: only the new one sent to AI" ((Calls) -eq 2 -and $prompt.StartsWith("下面是 1 封") -and $prompt.Contains("报价") -and -not $prompt.Contains("合同"))
Check "read mail disappears, new one appears" ($ids -eq "<m7@example.com>,<m6@example.com>") $ids
$judged = Read-Json (Join-Path $support "mail-judged.json"); $jk = @($judged.PSObject.Properties.Name | Sort-Object) -join ","
Check "judged: record of mail no longer in inbox is dropped" ($jk -eq "<m1@example.com>,<m6@example.com>,<m7@example.com>") $jk

# —— AI 出错 / 答非所问：写明问题，已有的照常显示，新信下次再读 ——
Add-Mail "<m8@example.com>" "同事 <mate@example.com>" "周会改时间" 0.1 $false $false "周会改到周四"
Save-Fixture
$r = Invoke-Cli @("--mail-check", (Quote "工作邮箱"), "important", "claude") @{ "FAKE_MODE" = "fail" }
$st = Read-Json (Join-Path $support "mail.json"); $ids = (@($st.items) | ForEach-Object { $_.message_id }) -join ","
Check "AI failed: problem in Chinese, old items stay, new not shown" ($st.problem -like "Claude 这次没读成新邮件，10 分钟后再试。（*）" -and $ids -eq "<m7@example.com>,<m6@example.com>" -and $r.Code -eq 0) $st.problem
$r = Invoke-Cli @("--mail-check", (Quote "工作邮箱"), "important", "claude") @{ "FAKE_MODE" = "garbage" }
$st = Read-Json (Join-Path $support "mail.json")
Check "AI answered nonsense: problem, nothing judged" ($st.problem -eq "Claude 这次没读成新邮件，10 分钟后再试。" -and @($st.items).Count -eq 2) $st.problem
$r = Invoke-Cli @("--mail-check", (Quote "工作邮箱"), "important")
$st = Read-Json (Join-Path $support "mail.json")
Check "no AI chosen: says so" ($st.problem -eq "没有选 AI，读不了新邮件。") $st.problem
$callsBefore = Calls
$r = Invoke-Cli @("--mail-check", (Quote "工作邮箱"), "important", "claude")
$st = Read-Json (Join-Path $support "mail.json"); $ids = (@($st.items) | ForEach-Object { $_.message_id }) -join ","
Check "AI back: the skipped mail is read now, problem cleared" ((Calls) -eq $callsBefore + 1 -and $null -eq $st.problem -and $ids -eq "<m8@example.com>,<m7@example.com>,<m6@example.com>") $ids

# —— 邮箱不在了 ——
$r = Invoke-Cli @("--mail-check", (Quote "不存在的邮箱"), "all") -Support (Join-Path $root "support-x")
$sx = Read-Json (Join-Path $root "support-x\mail.json")
Check "unknown mailbox: clear message" ($sx.problem -like "在 Outlook 里找不到这个邮箱或它的收件箱*") $sx.problem

# —— 每封都提醒（all）：不用 AI ——
$support2 = Join-Path $root "support-all"
$callsBefore = Calls
$r = Invoke-Cli @("--mail-check", (Quote "工作邮箱"), "all", "claude") -Support $support2
$sa = Read-Json (Join-Path $support2 "mail.json"); $ids = (@($sa.items) | ForEach-Object { $_.message_id }) -join ","
Check "mode all: no AI call, every unread+unreplied mail listed" ((Calls) -eq $callsBefore -and $ids -eq "<m8@example.com>,<m7@example.com>,<m6@example.com>" -and $sa.mode -eq "all") $ids
$long = @($sa.items)[2]
Check "mode all: summary = body start (120 + ellipsis), no reply ideas" (@($sa.items)[0].detail -eq "周会改到周四`n发件人：同事 <mate@example.com>" -and $long.detail.StartsWith(("很长的正文。" * 200).Substring(0, 120) + "…`n发件人：")) @($sa.items)[0].detail.Replace("`n", "\n")

# —— 合进推给网页的数据 ——
$emptyTasks = Join-Path $root "scheduled.json"; [IO.File]::WriteAllText($emptyTasks, "[]", $utf8)
$scanEnv = @{ "TASKDECK_HOME" = $home2; "TASKDECK_SCHEDULED_FIXTURE" = $emptyTasks }
[IO.File]::WriteAllText((Join-Path $support "config.json"), '{ "mail_account": "工作邮箱", "mail_mode": "important", "ai_engine": "claude" }', $utf8)
$dump = Join-Path $root "dump1.json"
$r = Invoke-Cli @("--dump-status", (Quote $dump)) $scanEnv
$s = Read-Json $dump
Check "snapshot: mails in waiting, counts.waiting = 3" ($r.Code -eq 0 -and @($s.waiting).Count -eq 3 -and $s.counts.waiting -eq 3 -and @($s.waiting)[0].kind -eq "mail" -and @($s.waiting)[0].title -eq "同事：周会改时间") "waiting=$(@($s.waiting).Count) counts=$($s.counts.waiting)"
Check "snapshot: mail block (account, mode, checked_at, problem)" ($s.mail.account -eq "工作邮箱" -and $s.mail.mode -eq "important" -and $s.mail.checked_at -eq $st.checked_at -and $null -eq $s.mail.problem -and (@($s.mail.PSObject.Properties.Name | Sort-Object) -join ",") -eq "account,checked_at,mode,problem") ($s.mail | ConvertTo-Json -Compress)
[IO.File]::WriteAllText((Join-Path $support "config.json"), '{ "mail_account": "私人邮箱" }', $utf8)
$r = Invoke-Cli @("--dump-status", (Quote $dump)) $scanEnv; $s = Read-Json $dump
Check "snapshot: mails of another mailbox are not merged" (@($s.waiting).Count -eq 0 -and $s.counts.waiting -eq 0 -and $null -eq $s.mail)
[IO.File]::WriteAllText((Join-Path $support "config.json"), '{ }', $utf8)
$r = Invoke-Cli @("--dump-status", (Quote $dump)) $scanEnv; $s = Read-Json $dump
Check "snapshot: no mailbox chosen -> no mail" (@($s.waiting).Count -eq 0 -and $null -eq $s.mail)
[IO.File]::WriteAllText((Join-Path $support "config.json"), '{ "mail_account": "工作邮箱", "mail_mode": "important", "ai_engine": "claude" }', $utf8)

# —— 忽略 ——
$ignoreId = (@($st.items) | Where-Object { $_.message_id -eq "<m7@example.com>" }).id
$r = Invoke-Cli @("--mail-ignore", $ignoreId)
$ig = Read-Json (Join-Path $support "ignored.json")
Check "ignore: id recorded with time in ignored.json" ($r.Code -eq 0 -and $ig.$ignoreId -match "^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$") ($ig | ConvertTo-Json -Compress)
$r = Invoke-Cli @("--dump-status", (Quote $dump)) $scanEnv; $s = Read-Json $dump
$ids = (@($s.waiting) | ForEach-Object { $_.message_id }) -join ","
Check "ignore: gone from waiting, count follows" ($ids -eq "<m8@example.com>,<m6@example.com>" -and $s.counts.waiting -eq 2) "$ids counts=$($s.counts.waiting)"
$r = Invoke-Cli @("--mail-check", (Quote "工作邮箱"), "important", "claude")
$r = Invoke-Cli @("--dump-status", (Quote $dump)) $scanEnv; $s = Read-Json $dump
Check "ignore: stays ignored after the next check" (@($s.waiting).Count -eq 2 -and $s.counts.waiting -eq 2)
# 接现成状态文件时：不合邮件，但忽略照样生效。
$demo = Join-Path (Split-Path $Exe) "web\demo-status.json"
$d0 = Read-Json $demo
if (@($d0.waiting).Count -gt 0) {
    $demoId = @($d0.waiting)[0].id
    $r = Invoke-Cli @("--mail-ignore", $demoId)
    $r = Invoke-Cli @("--dump-status", (Quote $dump)) @{ "TASKDECK_STATUS" = $demo }; $s = Read-Json $dump
    Check "status file: no mail merged, ignored item removed" (@($s.waiting).Count -eq @($d0.waiting).Count - 1 -and $null -eq $s.mail -and -not (@($s.waiting) | Where-Object { $_.id -eq $demoId }) -and $s.counts.waiting -eq $d0.counts.waiting - 1) "waiting=$(@($s.waiting).Count)/$(@($d0.waiting).Count)"
}

# —— 回复：只打开窗口（测试里只记下要打开哪一封），绝不发送 ——
$replyId = (@($st.items) | Where-Object { $_.message_id -eq "<m8@example.com>" }).id
$r = Invoke-Cli @("--mail-reply", $replyId)
$opened = if (Test-Path (Join-Path $support "mail-reply-opened.txt")) { [IO.File]::ReadAllText((Join-Path $support "mail-reply-opened.txt"), $utf8).Trim() } else { "" }
Check "reply: asks to open the reply window of that mail" ($r.Code -eq 0 -and $opened -eq "<m8@example.com>") $opened
$r = Invoke-Cli @("--mail-reply", "mail-0000000000")
Check "reply: unknown id -> message, no crash" ($r.Code -eq 1 -and $r.Err -like "*已经不在*") $r.Err.Trim()

# —— 不带临时文件夹不许查信 ——
$r = Invoke-Cli @("--mail-check", (Quote "工作邮箱"), "all") @{ "TASKDECK_SUPPORT_DIR" = $null; "TASKDECK_MAIL_FIXTURE" = $null; "TASKDECK_AI_TOOL" = $null }
Check "mail-check refuses to run without temp dir" ($r.Code -eq 2) "exit=$($r.Code)"

$after = Get-RealStamp
Check "real data dir unchanged" ($before -eq $after)
Remove-Item -Recurse -Force $root
$verdict = if ($failed -eq 0) { "PASS" } else { "FAIL ($failed)" }
Write-Output "selftest-mail $verdict"
if ($failed -ne 0) { exit 1 }
