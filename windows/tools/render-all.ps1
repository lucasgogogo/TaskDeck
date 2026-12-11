# 一次出全部状态的工卡图，并检查排版报告。用法：
#   powershell -ExecutionPolicy Bypass -File tools\render-all.ps1 -Out evidence\TASK-xxx [-Exe <TaskDeck.exe>] [-Status <状态.json>]
# 不给 -Out 时放进 build\render\（不会写进已归档 Task 的证据文件夹）。每张图都要满足：退出码 0、content_overflow_px=0、readouts_overflow_px=0、errors 为空。
# 最后一行打印 PASS 或 FAIL。出图不碰真实数据文件夹，也不动桌面上的真工卡。
# 除最后一张 16-scan（本机扫描）外，都用程序自带的示例数据（-Status），每次出的图一样，方便对照。
param(
    [string]$Out = (Join-Path $PSScriptRoot "..\build\render"),
    [string]$Exe = (Join-Path $PSScriptRoot "..\build\TaskDeck\TaskDeck.exe"),
    [string]$Status = ""
)
$ErrorActionPreference = "Stop"
# 没有控制台的环境（比如 ISE）设不了编码，不影响测试。
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
if (-not (Test-Path $Exe)) { throw "找不到 $Exe，先运行 build.ps1" }
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path

$jobs = @(
    @{ name = "01-normal";    args = @("--state", "normal") },
    @{ name = "02-alert";     args = @("--state", "alert") },
    @{ name = "03-fixing";    args = @("--state", "fixing") },
    @{ name = "04-waiting";   args = @("--state", "waiting") },
    @{ name = "05-paused";    args = @("--state", "paused") },
    @{ name = "06-many";      args = @("--state", "many") },
    @{ name = "07-boot";      args = @("--state", "boot") },
    @{ name = "08-recording"; args = @("--state", "normal", "--recording") },
    @{ name = "09-duty-on";   args = @("--state", "normal", "--duty", "on") },
    @{ name = "10-duty-off";  args = @("--state", "normal", "--duty", "off") },
    @{ name = "11-pinned";    args = @("--state", "normal", "--pinned") },
    @{ name = "12-duty-done"; args = @("--state", "normal", "--duty", "done") },
    @{ name = "13-hover";     args = @("--state", "normal", "--hover") },
    @{ name = "15-unknown";   args = @("--state", "unknown") }
)
# 换一张壁纸看毛玻璃：用 Windows 自带的壁纸（有就出，没有就跳过）。
$sysWall = Join-Path $env:WINDIR "Web\Wallpaper\Windows\img0.jpg"
if (Test-Path $sysWall) { $jobs += @{ name = "14-wallpaper"; args = @("--state", "normal", "--pinned", "--wallpaper", $sysWall) } }
if (-not $Status) { $Status = Join-Path (Split-Path $Exe) "web\demo-status.json" }
foreach ($job in $jobs) { $job.args += @("--status", $Status) }
# 本机扫描：以这台电脑上真实扫到的任务为底（不带 --status），看真实数据画出来对不对。
$jobs += @{ name = "16-scan"; args = @("--state", "real") }

$failed = 0
$lines = @()
foreach ($job in $jobs) {
    $png = Join-Path $Out ($job.name + ".png")
    # 用管道接输出，PowerShell 才会等这个窗口程序跑完，并拿到它的退出码。
    $ErrorActionPreference = "Continue"   # 程序的报错写在标准错误里，只要文字，不当成脚本错误
    $output = & $Exe --render $png @($job.args) 2>&1 | Out-String
    $ErrorActionPreference = "Stop"
    $code = $LASTEXITCODE
    $report = ($output -split "`r?`n" | Where-Object { $_ -like "report: *" } | Select-Object -First 1)
    $ok = $false
    $r = $null
    $summary = "no report"
    if ($code -eq 0 -and $report) {
        try { $r = $report.Substring(8) | ConvertFrom-Json } catch { $r = $null }
    }
    if ($r) {
        # 报告里没有 errors 字段时 @($null).Count 是 1，按不合格算（宁严勿松）。
        $ok = ($r.content_overflow_px -eq 0) -and ($r.readouts_overflow_px -eq 0) -and (@($r.errors).Count -eq 0)
        $summary = "content_overflow_px=$($r.content_overflow_px) readouts_overflow_px=$($r.readouts_overflow_px) errors=$(@($r.errors).Count) honeycomb=$($r.honeycomb.rows)x$($r.honeycomb.per)/$($r.honeycomb.total)"
    }
    if (-not $ok) { $failed++ }
    $line = "{0,-13} exit={1} {2} {3}" -f $job.name, $code, $summary, $(if ($ok) { "ok" } else { "FAIL" })
    Write-Output $line
    $lines += $line
    if (-not $ok) { Write-Output $output }
}
$verdict = if ($failed -eq 0) { "PASS" } else { "FAIL ($failed)" }
$lines += "render-all $verdict"
Set-Content -Path (Join-Path $Out "render-report.txt") -Value $lines -Encoding UTF8
Write-Output "render-all $verdict"
if ($failed -ne 0) { exit 1 }
