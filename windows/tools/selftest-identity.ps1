# 名字和头像测试（REQ-06）。用法：
#   powershell -ExecutionPolicy Bypass -File tools\selftest-identity.ps1 [-Exe <TaskDeck.exe>] [-Out <出图文件夹>]
# 全部在临时数据文件夹里跑（TASKDECK_SUPPORT_DIR），和右键菜单走同一段代码（--set-name / --set-avatar / --clear-avatar）。
# 每次都出三张图（自己的头像、很长的名字、没有头像）检查排版；给了 -Out 就把图留在那里，否则用完删掉。
# 真工卡开着时它的网页缓存（%LOCALAPPDATA%\TaskDeck\WebView2）会变，检查真实文件夹时跳过这个缓存。最后一行打印 PASS 或 FAIL。
param(
    [string]$Exe = (Join-Path $PSScriptRoot "..\build\TaskDeck\TaskDeck.exe"),
    [string]$Out = "",
    [string]$Root = "",
    [switch]$SkipRealStamp
)
$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
if (-not (Test-Path $Exe)) { throw "找不到 $Exe，先运行 build.ps1" }
Add-Type -AssemblyName System.Drawing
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
$before = if ($SkipRealStamp) { "skipped" } else { Get-RealStamp }

$root = Join-Path $(if ($Root) { $Root } else { [IO.Path]::GetTempPath() }) ("TaskDeck-identity-" + [guid]::NewGuid().ToString("N"))
$support = Join-Path $root "support"
New-Item -ItemType Directory -Force $support | Out-Null
$config = Join-Path $support "config.json"
if (-not $Out) { $Out = Join-Path $root "render" }

function New-Picture([string]$path, [int]$w, [int]$h, $format) {
    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::FromArgb(255, 122, 26))
    $g.FillEllipse([System.Drawing.Brushes]::Black, [int]($w / 3), [int]($h / 5), [int]($w / 3), [int]($h * 3 / 5))
    $g.FillRectangle([System.Drawing.Brushes]::White, 0, 0, [int]($w / 4), [int]($h / 7))
    $g.Dispose(); $bmp.Save($path, $format); $bmp.Dispose()
}
$source = Join-Path $root "photo.jpg"; New-Picture $source 1200 800 ([System.Drawing.Imaging.ImageFormat]::Jpeg)
$second = Join-Path $root "small.gif"; New-Picture $second 40 30 ([System.Drawing.Imaging.ImageFormat]::Gif)
$fake = Join-Path $root "not-a-picture.png"; [IO.File]::WriteAllText($fake, "this is text", $utf8)

$failed = 0
function Check([string]$name, [bool]$ok, [string]$info = "") {
    if (-not $ok) { $script:failed++ }
    Write-Output ("{0,-48} {1} {2}" -f $name, $(if ($ok) { "ok" } else { "FAIL" }), $info)
}
function Invoke-Deck([string[]]$arguments, [string]$configFile = $null) {
    $keep = @{}
    foreach ($k in "TASKDECK_SUPPORT_DIR", "TASKDECK_CONFIG", "TASKDECK_STATUS") { $keep[$k] = [Environment]::GetEnvironmentVariable($k) }
    try {
        [Environment]::SetEnvironmentVariable("TASKDECK_SUPPORT_DIR", $support)
        [Environment]::SetEnvironmentVariable("TASKDECK_CONFIG", $(if ($configFile) { $configFile } else { $null }))
        [Environment]::SetEnvironmentVariable("TASKDECK_STATUS", $null)
        $ErrorActionPreference = "Continue"
        # 程序的提示写在标准错误里；只要文字，不让 PowerShell 打出红字。
        $script:lastOutput = (& $Exe @arguments 2>&1 | ForEach-Object { "$_" }) -join "`n"
        $code = $LASTEXITCODE
        $ErrorActionPreference = "Stop"
        return $code
    } finally { foreach ($k in $keep.Keys) { [Environment]::SetEnvironmentVariable($k, $keep[$k]) } }
}
function Read-Config([string]$file = $config) { if (Test-Path $file) { return [IO.File]::ReadAllText($file) | ConvertFrom-Json } return $null }

# 1. 名字。先放几项别的设置，改名字后它们必须还在（包括这个版本不认识的字段）。
[IO.File]::WriteAllText($config, '{ "status_file": null, "width": 400, "full_page_url": "https://example.test/", "height": 700, "future_key": { "a": 1 } }', $utf8)
$code = Invoke-Deck @("--set-name", "  测试员 Huen  ")
$c = Read-Config
Check "set name" ($code -eq 0 -and $c.operator_name -eq "测试员 Huen") "$($c.operator_name)"
Check "other settings kept" ($c.width -eq 400 -and $c.full_page_url -eq "https://example.test/" -and $c.height -eq 700 -and $c.future_key.a -eq 1)
$long = "一二三四五六七八九十一二三四五六七八九十多出来的字"
$code = Invoke-Deck @("--set-name", $long)
Check "long name cut to 20" ($code -eq 0 -and (Read-Config).operator_name -eq $long.Substring(0, 20)) "$((Read-Config).operator_name)"
$code = Invoke-Deck @("--set-name", ("😀" * 25))
Check "emoji name cut by whole characters" ($code -eq 0 -and (Read-Config).operator_name -eq ("😀" * 20))
$family = [char]::ConvertFromUtf32(0x1F468) + [char]0x200D + [char]::ConvertFromUtf32(0x1F469) + [char]0x200D + [char]::ConvertFromUtf32(0x1F467)
$accented = ("e" + [char]0x301) * 19   # 19 个带重音的 e，再加一个一家三口表情，正好 20 个字
$code = Invoke-Deck @("--set-name", ($accented + $family + "xyz"))
Check "combining and ZWJ kept whole" ($code -eq 0 -and (Read-Config).operator_name -eq ($accented + $family))
$code = Invoke-Deck @("--set-name", "   ")
Check "blank name falls back to login name" ($code -eq 0 -and $null -eq (Read-Config).operator_name)

# 2. 设置文件写坏了：不许改，原文件一个字都不动。
$broken = '{ "width": 400, }'
[IO.File]::WriteAllText($config, $broken, $utf8)
$code = Invoke-Deck @("--set-name", "新名字")
Check "broken config refused (exit 5)" ($code -eq 5 -and [IO.File]::ReadAllText($config) -eq $broken) $script:lastOutput.Trim()
Remove-Item $config

# 3. TASKDECK_CONFIG：读哪个文件就写哪个文件，不碰数据文件夹里的 config.json。
$other = Join-Path $root "other.json"
[IO.File]::WriteAllText($other, '{ "width": 333 }', $utf8)
$code = Invoke-Deck @("--set-name", "另一台电脑") $other
Check "TASKDECK_CONFIG read and written" ($code -eq 0 -and (Read-Config $other).operator_name -eq "另一台电脑" -and (Read-Config $other).width -eq 333 -and -not (Test-Path $config))

# 4. 头像
$code = Invoke-Deck @("--set-avatar", $source)
$first = (Read-Config).avatar_path
Check "set avatar" ($code -eq 0 -and $first -and (Test-Path $first) -and (Split-Path $first) -eq $support) "$first"
$img = [System.Drawing.Image]::FromFile($first)
Check "avatar shrunk to 512 on long side" ($img.Width -eq 512 -and $img.Height -eq 341) "$($img.Width)x$($img.Height)"
$img.Dispose()
Remove-Item $source
Check "avatar kept after original deleted" (Test-Path $first)
$code = Invoke-Deck @("--set-avatar", $fake)
Check "non-picture refused (exit 1)" ($code -eq 1) $script:lastOutput.Trim()
Check "non-picture leaves old avatar" ((Read-Config).avatar_path -eq $first -and (Test-Path $first))
$code = Invoke-Deck @("--set-avatar", (Join-Path $root "missing.jpg"))
Check "missing file refused, setting unchanged" ($code -eq 1 -and (Read-Config).avatar_path -eq $first)
$code = Invoke-Deck @("--set-avatar", $second)
$now = (Read-Config).avatar_path
$img = [System.Drawing.Image]::FromFile($now)
Check "gif accepted, small picture not enlarged" ($code -eq 0 -and $img.Width -eq 40 -and $img.Height -eq 30) "$($img.Width)x$($img.Height)"
$img.Dispose()
Check "old avatar file removed after change" ($now -ne $first -and -not (Test-Path $first))
$code = Invoke-Deck @("--set-avatar", $second)   # 回到一张大图，方便出图看
New-Picture (Join-Path $root "photo2.jpg") 1200 800 ([System.Drawing.Imaging.ImageFormat]::Jpeg)
$code = Invoke-Deck @("--set-avatar", (Join-Path $root "photo2.jpg"))
Check "set avatar again" ($code -eq 0)

# 5. 出图：自己的头像、很长的名字、没有头像
New-Item -ItemType Directory -Force $Out | Out-Null
$demo = Join-Path (Split-Path $Exe) "web\demo-status.json"
function Render([string]$name) {
    $png = Join-Path $Out "$name.png"
    $code = Invoke-Deck @("--render", $png, "--state", "normal", "--status", $demo)
    $report = ($script:lastOutput -split "`n" | Where-Object { $_ -like "report: *" } | Select-Object -First 1)
    $r = if ($report) { $report.Substring(8) | ConvertFrom-Json } else { $null }
    Check "render $name" ($code -eq 0 -and $r -and $r.content_overflow_px -eq 0 -and $r.readouts_overflow_px -eq 0 -and @($r.errors).Count -eq 0) "overflow=$($r.content_overflow_px)/$($r.readouts_overflow_px) errors=$(@($r.errors).Count)"
}
Invoke-Deck @("--set-name", "测试员 Huen") | Out-Null
Render "01-avatar"
Invoke-Deck @("--set-name", $long) | Out-Null
Render "02-long-name"
Invoke-Deck @("--set-name", "测试员 Huen") | Out-Null
$last = (Read-Config).avatar_path
$code = Invoke-Deck @("--clear-avatar")
Check "clear avatar" ($code -eq 0 -and $null -eq (Read-Config).avatar_path -and -not (Test-Path $last))
Render "03-no-avatar"

# 6. 编译出来的网页里不再有原作者的照片、名字，也不再说 Mac mini。
$page = [IO.File]::ReadAllText((Join-Path (Split-Path $Exe) "web\workbench.html"))
Check "built page: no Mac mini" (-not ($page -match '(?i)mac ?mini'))
Check "built page: no author name" (-not $page.Contains("瑚恩"))
Check "built page: no embedded photo" (-not ($page -match 'data:image/(jpeg|png|webp);base64,[A-Za-z0-9+/=]{200}'))
# 新版网页原样使用（不再替换文字），开场那一行本来就写“读取本机任务”。
Check "built page: boot text is local" ($page.Contains("bootLine('读取本机任务'"))

$after = if ($SkipRealStamp) { "skipped" } else { Get-RealStamp }
Check "real data dirs unchanged" ($before -eq $after) "before=$before after=$after"
Remove-Item -Recurse -Force $root
$verdict = if ($failed -eq 0) { "PASS" } else { "FAIL ($failed)" }
Write-Output "selftest-identity $verdict"
if ($failed -ne 0) { exit 1 }
