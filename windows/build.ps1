# 编译 TaskDeck Windows 版。
# 用法：powershell -ExecutionPolicy Bypass -File build.ps1 [-Out build\dev\TaskDeck]
# 产物：build\TaskDeck\TaskDeck.exe（旁边的 web\ 里是网页三件套和示例数据）
param([string]$Out = '', [switch]$Offline)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }
# 默认编进 build\TaskDeck（正式用的那份）；开发中可以 -Out build\dev\TaskDeck，不动正开着的工卡。
$out = if ($Out) { [IO.Path]::GetFullPath((Join-Path $here $Out)) } else { Join-Path $here 'build\TaskDeck' }
$web = Join-Path $out 'web'
$vendor = Join-Path $here 'vendor\mac'

# 网页文件先查一遍：设计文件、皮肤文件和示例数据必须是合法 JSON，三个脚本语法要对，有错就不往下编。
$jsonFiles = @('deck-design.json', 'demo-status.json', 'sample-status.json') + (Get-ChildItem (Join-Path $vendor 'skins') -Filter *.json | ForEach-Object { "skins\$($_.Name)" })
foreach ($name in $jsonFiles) { Get-Content -Raw -Encoding UTF8 (Join-Path $vendor $name) | ConvertFrom-Json | Out-Null }
$scripts = 'deck.js', 'deck-soft.js', 'page-soft.js'
if (Get-Command node -ErrorAction SilentlyContinue) {
    foreach ($name in $scripts) {
        & node --check (Join-Path $vendor $name)
        if ($LASTEXITCODE -ne 0) { throw "$name 语法检查没过" }
    }
}
# 工卡开着时程序文件被占用，删到一半会失败，留下一个缺文件的版本（2026-11-22 出过一次）。先检查，开着就不动。
$running = Get-Process TaskDeck -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($out, [StringComparison]::OrdinalIgnoreCase) }
if ($running) { throw '工卡正开着（用的就是这次要替换的程序），先右键工卡点“退出”，再编译。' }
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
$restore = @()
if ($Offline) {
    $cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
    $restore = @('--source', $cache, '-p:NuGetAudit=false')
}
& $dotnet publish (Join-Path $here 'src\TaskDeck\TaskDeck.csproj') -c Release -r win-x64 --self-contained false -o $out -nologo @restore
if ($LASTEXITCODE -ne 0) { throw '编译失败' }

New-Item -ItemType Directory -Force $web | Out-Null
# 网页文件本身没有声明文字编码（苹果版 build.sh 也是这样补的），本机打开要补上，否则中文是乱码。
# vendor\mac 保持原样。仅在 Windows 输出里修正写死的维修提示，不改任务来源、历史操作名或用户内容。
$page = Get-Content -Raw -Encoding UTF8 (Join-Path $vendor 'workbench.html')
# 单条维修用发起时记录的助手。汇总可能同时有几家在修，统一写“正在修复”。
$page = $page.Replace("isFix ? 'Claude 正在修'", "isFix ? window.__repairText(latest.action_name)")
$page = $page.Replace("Claude 正在修", "正在修复").Replace("Claude 维修中", "维修中")
# 试连时不允许发起新修复，包括带补充说明的重试。
$page = $page.Replace("text: ACTION_NAME.fix }", "text: window.__checkingEngine ? '正在试连 ' + window.__checkingEngine + '…' : ACTION_NAME.fix }")
foreach ($button in 'fix','again') {
    $page = $page.Replace("$button.disabled = !database", "$button.disabled = !!window.__checkingEngine || !database")
}
$wrapped = '<!doctype html><html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"></head><body>' + $page + '</body></html>'
$utf8 = New-Object Text.UTF8Encoding $false
[IO.File]::WriteAllText((Join-Path $web 'workbench.html'), $wrapped, $utf8)
foreach ($name in $scripts + 'deck-design.json', 'demo-status.json', 'sample-status.json') { Copy-Item (Join-Path $vendor $name) $web }
$card = Join-Path $web 'deck.js'
$code = [IO.File]::ReadAllText($card).Replace("working ? 'Claude 正在修'", "working ? window.__repairText(row.action_name)")
[IO.File]::WriteAllText($card, $code, $utf8)
Copy-Item (Join-Path $vendor 'skins') $web -Recurse
# 程序自己的网页（设置框）和打包进来的字体。
$own = Join-Path $here 'src\web'
if (Test-Path $own) { Copy-Item (Join-Path $own '*') $web -Recurse -Force }
foreach ($file in Get-ChildItem $web -Recurse -Include *.html, *.js, *.json) {
    if ((Get-Content -Raw -Encoding UTF8 $file.FullName) -match 'Lucas|Huen|瑚恩') { throw "web\$($file.Name) 里有原作者的名字" }
}
Write-Host "built: $out\TaskDeck.exe"
