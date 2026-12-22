# 自检门禁测试（REQ-24）。用法：
#   powershell -ExecutionPolicy Bypass -File tools\selftest-gate.ps1 [-Exe <TaskDeck.exe>]
# 检查三件事，最后一行打印 PASS 或 FAIL：
#   1. 每个自检开关在没有 TASKDECK_SUPPORT_DIR 时，程序退出码 2，不运行；
#   2. TASKDECK_SUPPORT_DIR 指向真实数据文件夹（或它里面）时，退出码也是 2；
#   3. 指向临时文件夹时门禁放行（用 --check-gate，只检查门禁，不打开工卡）。
# 测试前后都确认真实数据文件夹 %APPDATA%\TaskDeck 没有被新建或改动。
param([string]$Exe = (Join-Path $PSScriptRoot "..\build\TaskDeck\TaskDeck.exe"), [string]$Root = "", [switch]$SkipRealStamp)
# -Root <文件夹>：临时数据放在这个文件夹下面。-SkipRealStamp：不去列真实数据文件夹（真工卡开着时它自己会改文件，比对没有意义）。
$ErrorActionPreference = "Stop"
# 没有控制台的环境（比如 ISE）设不了编码，不影响测试。
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
if (-not (Test-Path $Exe)) { throw "找不到 $Exe，先运行 build.ps1" }

$keys = @("TASKDECK_DUTY_SELFTEST", "TASKDECK_TODO_UNTICK_SELFTEST", "TASKDECK_TODO_ADD_SELFTEST", "TASKDECK_REC_SELFTEST",
          "TASKDECK_MEMO_FLOW", "TASKDECK_MEMO_SELFTEST", "TASKDECK_TODO_SELFTEST",
          "TASKDECK_OPEN_TODO", "TASKDECK_OPEN_RECAP", "TASKDECK_OPEN_NOTEBOOK", "TASKDECK_OPEN_DAILY",
          "TASKDECK_HOME", "TASKDECK_SCHEDULED_FIXTURE", "TASKDECK_CONFIG",
          "TASKDECK_WHISPER", "TASKDECK_CLAUDE", "TASKDECK_NOTEBOOK", "TASKDECK_MAIL_FIXTURE", "TASKDECK_AI_TOOL", "TASKDECK_UI_SELFTEST",
          "TASKDECK_OPEN_MEETING", "TASKDECK_MEETING_DELETE_SELFTEST", "TASKDECK_DAILY_DELETE_SELFTEST", "TASKDECK_OPEN_FULL",
          "TASKDECK_SKIN_SWITCH_SELFTEST", "TASKDECK_REPLY_DRYRUN", "TASKDECK_TOUR_SELFTEST", "TASKDECK_FIX_SELFTEST", "TASKDECK_IGNORE_SELFTEST", "TASKDECK_COMPACT_SELFTEST")
$real = Join-Path $env:APPDATA "TaskDeck"
$realLocal = Join-Path $env:LOCALAPPDATA "TaskDeck"
# 真实数据文件夹的“指纹”：每个文件的路径、大小、修改时间。测试前后必须一样。
# 注意：测试期间不要开着真工卡，它挪动或钉住时会改 state.json，这里会报 FAIL。
function Get-RealStamp {
    if (-not (Test-Path $real)) { return "absent" }
    $items = Get-ChildItem $real -Recurse -Force | Sort-Object FullName | ForEach-Object { "$($_.FullName)|$($_.Length)|$($_.LastWriteTimeUtc.Ticks)" }
    $text = ($items -join "`n")
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $hash = [BitConverter]::ToString($sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($text))).Replace("-", "").Substring(0, 16)
    return "$(@($items).Count) items $hash"
}
$before = if ($SkipRealStamp) { "skipped" } else { Get-RealStamp }
$temp = Join-Path $(if ($Root) { $Root } else { [IO.Path]::GetTempPath() }) ("TaskDeck-gate-" + [guid]::NewGuid().ToString("N"))
$failed = 0

# 在干净的环境变量里跑一次程序，返回退出码。
function Invoke-Deck([hashtable]$envs, [string[]]$extra) {
    $saved = @{}
    # PowerShell 7 传 $null 会留下空字符串，程序仍然能读到这个自检开关。
    foreach ($k in $keys + @("TASKDECK_SUPPORT_DIR")) { $saved[$k] = [Environment]::GetEnvironmentVariable($k); [Environment]::SetEnvironmentVariable($k, [NullString]::Value) }
    foreach ($k in $envs.Keys) { [Environment]::SetEnvironmentVariable($k, $envs[$k]) }
    try {
        # 程序往标准错误写说明；PowerShell 5.1 会把它当成错误，这里只要文字和退出码。
        $ErrorActionPreference = "Continue"
        $script:lastOutput = & $Exe @extra 2>&1 | Out-String
        return $LASTEXITCODE
    } finally {
        foreach ($k in $saved.Keys) {
            if ($null -eq $saved[$k]) { [Environment]::SetEnvironmentVariable($k, [NullString]::Value) }
            else { [Environment]::SetEnvironmentVariable($k, $saved[$k]) }
        }
    }
}

function Test-Case([string]$name, [int]$expect, [hashtable]$envs, [string[]]$extra) {
    $code = Invoke-Deck $envs $extra
    $ok = $code -eq $expect
    if (-not $ok) { $script:failed++ }
    Write-Output ("{0,-52} exit={1} expect={2} {3}" -f $name, $code, $expect, $(if ($ok) { "ok" } else { "FAIL" }))
    if (-not $ok) { Write-Output $script:lastOutput }
}

# 1. 没有临时文件夹。--check-gate 保证万一门禁失效也只是打印一行就退出，不会真的打开工卡。
foreach ($k in $keys) { Test-Case "no support dir: $k" 2 @{ $k = "1" } @("--check-gate") }
Test-Case "blank support dir: TASKDECK_MEMO_SELFTEST" 2 @{ "TASKDECK_MEMO_SELFTEST" = "1"; "TASKDECK_SUPPORT_DIR" = "   " } @("--check-gate")
# 2. 指向真实数据文件夹或它里面。
Test-Case "real support dir: TASKDECK_MEMO_SELFTEST" 2 @{ "TASKDECK_MEMO_SELFTEST" = "1"; "TASKDECK_SUPPORT_DIR" = $real } @("--check-gate")
Test-Case "inside real support dir: TASKDECK_TODO_SELFTEST" 2 @{ "TASKDECK_TODO_SELFTEST" = "1"; "TASKDECK_SUPPORT_DIR" = (Join-Path $real "sub") } @("--check-gate")
# 换个写法也不能绕过：结尾斜杠、大小写、正斜杠、长路径前缀、上级文件夹、本地缓存文件夹、写坏的路径。
Test-Case "real dir with trailing slash" 2 @{ "TASKDECK_MEMO_SELFTEST" = "1"; "TASKDECK_SUPPORT_DIR" = ($real + "\") } @("--check-gate")
Test-Case "real dir upper case" 2 @{ "TASKDECK_MEMO_SELFTEST" = "1"; "TASKDECK_SUPPORT_DIR" = $real.ToUpperInvariant() } @("--check-gate")
Test-Case "real dir forward slashes" 2 @{ "TASKDECK_MEMO_SELFTEST" = "1"; "TASKDECK_SUPPORT_DIR" = $real.Replace("\", "/") } @("--check-gate")
Test-Case "real dir long-path prefix" 2 @{ "TASKDECK_MEMO_SELFTEST" = "1"; "TASKDECK_SUPPORT_DIR" = ("\\?\" + $real) } @("--check-gate")
Test-Case "parent of real dir (APPDATA)" 2 @{ "TASKDECK_MEMO_SELFTEST" = "1"; "TASKDECK_SUPPORT_DIR" = $env:APPDATA } @("--check-gate")
Test-Case "LOCALAPPDATA TaskDeck" 2 @{ "TASKDECK_MEMO_SELFTEST" = "1"; "TASKDECK_SUPPORT_DIR" = $realLocal } @("--check-gate")
Test-Case "malformed path" 2 @{ "TASKDECK_MEMO_SELFTEST" = "1"; "TASKDECK_SUPPORT_DIR" = "C:\a\b:c:d" } @("--check-gate")
# 3. 临时文件夹：放行。
Test-Case "compact without fixture" 2 @{ "TASKDECK_COMPACT_SELFTEST" = "1"; "TASKDECK_SUPPORT_DIR" = $temp } @("--check-gate")
Test-Case "temp support dir: TASKDECK_MEMO_SELFTEST" 0 @{ "TASKDECK_MEMO_SELFTEST" = "1"; "TASKDECK_SUPPORT_DIR" = $temp } @("--check-gate")

$after = if ($SkipRealStamp) { "skipped" } else { Get-RealStamp }
$realOk = $before -eq $after
if (-not $realOk) { $failed++ }
Write-Output ("real data dir before={0} after={1} {2}" -f $before, $after, $(if ($realOk) { "ok" } else { "FAIL" }))
if (Test-Path $temp) { Remove-Item -Recurse -Force $temp }
$verdict = if ($failed -eq 0) { "PASS" } else { "FAIL ($failed)" }
Write-Output "selftest-gate $verdict"
if ($failed -ne 0) { exit 1 }
