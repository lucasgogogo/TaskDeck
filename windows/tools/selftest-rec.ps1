# 录音测试（REQ-14~16）。用法：
#   powershell -ExecutionPolicy Bypass -File tools\selftest-rec.ps1 [-Exe <TaskDeck.exe>] [-Root <临时文件夹>]
# 全部在临时数据文件夹里跑，会用这台电脑的真麦克风录几秒（每次不超过 6 秒，文件在临时文件夹里，测完删掉）。
# 会在桌面最底层短暂出现几张测试工卡，各自十几秒后关掉。最后一行打印 PASS 或 FAIL。
param([string]$Exe = (Join-Path $PSScriptRoot "..\build\TaskDeck\TaskDeck.exe"), [string]$Root = "")
$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
if (-not (Test-Path $Exe)) { throw "找不到 $Exe，先运行 build.ps1" }
Import-Module (Join-Path $PSScriptRoot "DeckTest.psm1") -Force
$utf8 = New-Object System.Text.UTF8Encoding $false
$bom = New-Object System.Text.UTF8Encoding $true
$before = Get-RealStamp
$base = if ($Root) { $Root } else { [IO.Path]::GetTempPath() }
$root = Join-Path $base ("TaskDeck-rec-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Force $root | Out-Null
$failed = 0
function Check([string]$name, [bool]$ok, [string]$info = "") {
    if (-not $ok) { $script:failed++ }
    Write-Output ("{0,-40} {1} {2}" -f $name, $(if ($ok) { "ok" } else { "FAIL" }), $info)
}
function New-Support([string]$name) {
    $d = Join-Path $root $name
    New-Item -ItemType Directory -Force $d | Out-Null
    [IO.File]::WriteAllText((Join-Path $d "config.json"), '{"operator_name":"测试"}', $utf8)
    return $d
}
function Line([string]$text, [string]$prefix) { (($text -split "`r?`n") | Where-Object { $_ -like "$prefix*" }) -join " " }
# 检查 WAV：头是 16kHz 单声道 16 位，头里写的长度不超过文件实际长度（被强行结束时最后半秒可能还没记进头里）。返回秒数，坏了返回 -1。
function Test-Wav([string]$path) {
    if (-not $path -or -not (Test-Path $path)) { return -1 }
    $b = [IO.File]::ReadAllBytes($path)
    if ($b.Length -lt 44) { return -1 }
    $ok = ([Text.Encoding]::ASCII.GetString($b, 0, 4) -eq "RIFF") -and ([Text.Encoding]::ASCII.GetString($b, 8, 4) -eq "WAVE") `
        -and ([BitConverter]::ToUInt16($b, 22) -eq 1) -and ([BitConverter]::ToUInt32($b, 24) -eq 16000) -and ([BitConverter]::ToUInt16($b, 34) -eq 16) `
        -and ([BitConverter]::ToUInt32($b, 40) -le $b.Length - 44) -and ([BitConverter]::ToUInt32($b, 40) -ge $b.Length - 44 - 16000) -and ([BitConverter]::ToUInt32($b, 4) -eq [BitConverter]::ToUInt32($b, 40) + 36)
    if (-not $ok) { return -1 }
    return [math]::Round(($b.Length - 44) / 32000.0, 1)
}

# 1. 打开工卡不点就不录：跑一张会自己关掉的测试工卡，之后没有录音文件夹。
$s = New-Support "idle"
$t = Invoke-TestDeck $Exe $s @{ "TASKDECK_OPEN_DAILY" = "1" } 90
Check "not recording by default" (-not (Test-Path (Join-Path $s "recordings"))) (Line $t "open_")

# 2. 录几秒再停
$s = New-Support "normal"
$t = Invoke-TestDeck $Exe $s @{ "TASKDECK_REC_SELFTEST" = "1" } 90
$start = Line $t "rec_started"; $stop = Line $t "rec_stopped"
$m = [regex]::Match($start, "file=(.+\.wav)")
$secs = if ($m.Success) { Test-Wav $m.Groups[1].Value } else { -1 }
Check "start recording" ($start -like "*recording_before=false recording=true deck=rec*") $start
Check "stop recording" ($stop -like "*recording=false deck=idle*") $stop
Check "wav file complete (16k mono 16-bit)" ($secs -ge 3) "seconds=$secs"
$today = (Get-Date).ToString("yyyy-MM-dd")
Check "file path recordings\<date>\<HH-mm-ss>.wav" ($m.Success -and $m.Groups[1].Value -match [regex]::Escape("recordings\$today\") + "\d\d-\d\d-\d\d\.wav$") $m.Groups[1].Value

# 2c. 录下来的文件接得上录音回顾：文件名和位置就是回顾要找的样子。用假的 whisper 和假的 AI，“现在”设成明天中午（这一小时算过完了）。
$fakes = Join-Path $root "fakes"; New-Item -ItemType Directory -Force $fakes, (Join-Path $s "home") | Out-Null
[IO.File]::WriteAllText((Join-Path $fakes "whisper.ps1"), ('$of = $null; for ($i = 0; $i -lt $args.Count; $i++) { if ($args[$i] -eq "-of") { $of = $args[$i + 1] } }' + "`r`n" +
    '[IO.File]::WriteAllText("$of.srt", "1`n00:00:00,500 --> 00:00:02,000`n这是录音自检里假的转文字结果，一共有二十多个字。`n", (New-Object System.Text.UTF8Encoding $false))' + "`r`n"), $bom)
[IO.File]::WriteAllText((Join-Path $fakes "whisper.cmd"), "@powershell -NoProfile -ExecutionPolicy Bypass -File `"%~dp0whisper.ps1`" %*`r`n", $utf8)
[IO.File]::WriteAllText((Join-Path $fakes "ai.ps1"), ('[Console]::In.ReadToEnd() | Out-Null; [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false' + "`r`n" +
    'Write-Output ''{"has_content":true,"density":"较少","meeting":false,"summary":"录音自检的假总结","notes":[],"todos":[]}''' + "`r`n"), $bom)
[IO.File]::WriteAllText((Join-Path $fakes "ai.cmd"), "@powershell -NoProfile -ExecutionPolicy Bypass -File `"%~dp0ai.ps1`"`r`n", $utf8)
$keep = @{}; $envs = @{ "TASKDECK_SUPPORT_DIR" = $s; "TASKDECK_HOME" = (Join-Path $s "home"); "TASKDECK_WHISPER" = (Join-Path $fakes "whisper.cmd"); "TASKDECK_AI_TOOL" = (Join-Path $fakes "ai.cmd") }
foreach ($k in $envs.Keys) { $keep[$k] = [Environment]::GetEnvironmentVariable($k); [Environment]::SetEnvironmentVariable($k, $envs[$k]) }
try { $ErrorActionPreference = "Continue"; $rt = (& $Exe --recap --engine claude --now ((Get-Date).AddDays(1).ToString("yyyy-MM-dd") + " 12:00") 2>&1 | ForEach-Object { "$_" }) -join "`n"; $ErrorActionPreference = "Stop" }
finally { foreach ($k in $keep.Keys) { [Environment]::SetEnvironmentVariable($k, $keep[$k]) } }
$recName = if ($m.Success) { Split-Path $m.Groups[1].Value -Leaf } else { "" }
$hourFile = Join-Path $s ("recap\$today\" + $recName.Substring(0, [Math]::Min(2, $recName.Length)) + ".json")
$hj = if (Test-Path $hourFile) { [IO.File]::ReadAllText($hourFile) | ConvertFrom-Json } else { $null }
Check "recording picked up by recap" ($hj -and $hj.segments[0].file -eq $recName -and $hj.segments[0].seconds -ge 3 -and ($hj.status -eq "ok" -or $hj.status -eq "empty")) "status=$($hj.status) file=$($hj.segments[0].file) seconds=$($hj.segments[0].seconds)"

# 2b. 换文件：测试模式下每 2 秒换一次（平时是整点），录 5 秒多应该有 3 个完整的文件，时长加起来不少，工卡计时不中断。
$s = New-Support "rollover"
$t = Invoke-TestDeck $Exe $s @{ "TASKDECK_REC_SELFTEST" = "rollover" } 90
$files = @(Get-ChildItem (Join-Path $s "recordings") -Recurse -Filter *.wav -ErrorAction SilentlyContinue | Sort-Object Name)
$lens = $files | ForEach-Object { Test-Wav $_.FullName }
$total = ($lens | Measure-Object -Sum).Sum
Check "rollover: new file each period" ($files.Count -ge 3 -and -not ($lens -contains -1) -and $total -ge 4) "files=$($files.Count) seconds=$($lens -join ',')"

# 3. 录音中被强行结束：已录的部分仍是完整的 WAV
$s = New-Support "kill"
$keep = @{}
foreach ($k in "TASKDECK_SUPPORT_DIR", "TASKDECK_REC_SELFTEST") { $keep[$k] = [Environment]::GetEnvironmentVariable($k) }
try {
    [Environment]::SetEnvironmentVariable("TASKDECK_SUPPORT_DIR", $s)
    [Environment]::SetEnvironmentVariable("TASKDECK_REC_SELFTEST", "kill")
    $p = Start-Process -FilePath (Resolve-Path $Exe) -PassThru
    # 等到录音文件出现，再录 4 秒就强行结束（不多录）。
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while (-not (Get-ChildItem (Join-Path $s "recordings") -Recurse -Filter *.wav -ErrorAction SilentlyContinue) -and $sw.Elapsed.TotalSeconds -lt 40) { Start-Sleep -Milliseconds 200 }
    Start-Sleep -Milliseconds 4500
    try { $p.Kill(); $p.WaitForExit(5000) | Out-Null } catch { }
} finally { foreach ($k in $keep.Keys) { [Environment]::SetEnvironmentVariable($k, $keep[$k]) } }
$wav = Get-ChildItem (Join-Path $s "recordings") -Recurse -Filter *.wav -ErrorAction SilentlyContinue | Select-Object -First 1
$secs = if ($wav) { Test-Wav $wav.FullName } else { -1 }
Check "killed while recording: wav still complete" ($secs -ge 3) "seconds=$secs"

# 4. 麦克风不再送声音：5 秒左右自动停，并给出说明
$s = New-Support "disconnect"
$t = Invoke-TestDeck $Exe $s @{ "TASKDECK_REC_SELFTEST" = "disconnect" } 90
$d = Line $t "rec_disconnect"
$m = [regex]::Match($d, "after_s=(\d+)")
Check "mic gone: stops by itself" ($d -like "*stopped=true*" -and $m.Success -and [int]$m.Groups[1].Value -le 11 -and $d -like "*麦克风可能断开了*") $d

$after = Get-RealStamp
Check "real data dirs unchanged" ($before -eq $after) "before=$before after=$after"
Remove-Item -Recurse -Force $root -ErrorAction SilentlyContinue
$verdict = if ($failed -eq 0) { "PASS" } else { "FAIL ($failed)" }
Write-Output "selftest-rec $verdict"
if ($failed -ne 0) { exit 1 }
