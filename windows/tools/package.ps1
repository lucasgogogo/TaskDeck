# 打安装包（REQ-22、REQ-23）。用法：
#   powershell -ExecutionPolicy Bypass -File tools\package.ps1
# 编译到 build\package\TaskDeck（不动正开着的工卡），逐条核对后出两样东西：
#   dist\TaskDeck-Windows-<版本>.zip    解压后双击“安装.bat”的老办法（要对方电脑上有 .NET 8 桌面运行库）
#   dist\TaskDeck-Setup-<版本>.exe      一个安装程序，双击就装（自带 .NET 8 运行库，对方电脑不用装任何东西）
# 只在本机生成，不发给任何人，也不下载任何东西。最后两行打印 zip 和 exe 的路径，或者 FAIL。
$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
$repo = Split-Path $PSScriptRoot
$version = ([xml](Get-Content -Raw (Join-Path $repo "src\TaskDeck\TaskDeck.csproj"))).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$stage = Join-Path $repo "build\package"
$app = Join-Path $stage "TaskDeck"
$utf8 = New-Object Text.UTF8Encoding $false
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $repo "build.ps1") -Out "build\package\TaskDeck" | Out-Null
if ($LASTEXITCODE -ne 0 -or -not (Test-Path (Join-Path $app "TaskDeck.exe"))) { Write-Output "编译失败"; Write-Output "FAIL"; exit 1 }
# 调试符号、WebView2 的开发文档（.xml）不发出去。
Get-ChildItem $app -Recurse -Include *.pdb, *.xml | Remove-Item -Force
$license = Join-Path $repo "package\LICENSE.txt"
if (-not (Test-Path $license) -or (Get-Content $license -TotalCount 1) -notmatch 'GNU AFFERO GENERAL PUBLIC LICENSE') { Write-Output "package\LICENSE.txt 不是 AGPL-3.0 的许可全文"; Write-Output "FAIL"; exit 1 }
foreach ($f in "install.ps1", "uninstall.ps1", "安装.bat", "卸载.bat", "给同事的说明.txt", "LICENSE.txt") { Copy-Item -Force (Join-Path $repo "package\$f") $stage }

# 核对用“白名单”：包里只许有这些，多出任何东西（以后程序往旁边写了文件也一样）都不许打包。
$bad = @()
$allowedTop = @("TaskDeck", "install.ps1", "uninstall.ps1", "安装.bat", "卸载.bat", "给同事的说明.txt", "LICENSE.txt")
Get-ChildItem $stage | Where-Object { $allowedTop -notcontains $_.Name } | ForEach-Object { $bad += "多出来的：$($_.Name)" }
# web\ 里是苹果版的网页原样（工作台、三个脚本、设计和示例数据、皮肤）加上程序自己的设置框 setup.html。
$allowedWeb = 'workbench\.html|setup\.html|deck\.js|deck-soft\.js|page-soft\.js|deck-design\.json|demo-status\.json|sample-status\.json|skins\\[^\\]+\.json|skins\\[^\\]+\\[^\\]+\.(png|jpg)'
$allowed = '^(\\[^\\]+\.(dll|exe)|\\TaskDeck\.(deps|runtimeconfig)\.json|\\web\\(' + $allowedWeb + ')|\\runtimes\\win-x64\\native\\WebView2Loader\.dll)$'
Get-ChildItem $app -Recurse -File | ForEach-Object { $rel = $_.FullName.Substring($app.Length); if ($rel -notmatch $allowed) { $bad += "不在白名单里：$rel" } }
# 该有的不能少：少一个网页文件，工卡打开就是白的。
foreach ($need in "workbench.html", "setup.html", "deck.js", "deck-soft.js", "page-soft.js", "deck-design.json", "demo-status.json", "sample-status.json", "skins") {
    if (-not (Test-Path (Join-Path $app "web\$need"))) { $bad += "web\$need 没有打进来" }
}
# 个人信息：网页文件（连皮肤文件夹里的）不许有原作者的名字和 Mac mini；程序文件里不许有这台电脑的用户路径。
foreach ($w in Get-ChildItem (Join-Path $app "web") -Recurse -File -Include *.html, *.js, *.json) {
    $text = [IO.File]::ReadAllText($w.FullName)
    if ($text -match '(?i)mac ?mini|Lucas|Huen|瑚恩') { $bad += "web$($w.FullName.Substring((Join-Path $app 'web').Length)) 里还有原作者或 Mac mini 的内容" }
}
function Test-HasText([string]$file, [string]$pattern) {
    $bytes = [IO.File]::ReadAllBytes($file)
    return ([Text.Encoding]::ASCII.GetString($bytes) -match $pattern) -or ([Text.Encoding]::Unicode.GetString($bytes) -match $pattern)
}
foreach ($bin in Get-ChildItem $app -Recurse -Include TaskDeck.dll, TaskDeck.exe) {
    if (Test-HasText $bin.FullName ([regex]::Escape($env:USERPROFILE))) { $bad += "$($bin.Name) 里有这台电脑的用户路径" }
}
if ($bad.Count -gt 0) { $bad | ForEach-Object { Write-Output $_ }; Write-Output "FAIL"; exit 1 }
$dist = Join-Path $repo "dist"
New-Item -ItemType Directory -Force $dist | Out-Null
$zip = Join-Path $dist "TaskDeck-Windows-$version.zip"
if (Test-Path $zip) { Remove-Item -Force $zip }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $false, [Text.Encoding]::UTF8)
# 包里的条目清单留一份，方便核对。
function Write-FileList([string]$zipPath, [string]$listPath) {
    $z = [IO.Compression.ZipFile]::OpenRead($zipPath)
    $list = $z.Entries | Where-Object { $_.Length -gt 0 } | ForEach-Object { "{0,10}  {1}" -f $_.Length, $_.FullName }
    $z.Dispose()
    [IO.File]::WriteAllLines($listPath, $list, (New-Object Text.UTF8Encoding $true))
    return @($list).Count
}
$count = Write-FileList $zip (Join-Path $dist "TaskDeck-Windows-$version.files.txt")
Write-Output ("zip：{0} 个文件，{1:0.0} MB" -f $count, ((Get-Item $zip).Length / 1MB))

# ---------- 安装程序 TaskDeck-Setup-<版本>.exe ----------
# 主程序编出来是“依赖运行库”的（build.ps1 用 --self-contained false），同事电脑没装 .NET 8 就打不开。
# 正规做法是 dotnet publish --self-contained，但那要从网上下运行库包，这里不许下载。
# 所以把这台电脑上已经装好的 .NET 8 运行库（和 SDK 在一起的那份）原样放进程序文件夹，
# 再把 runtimeconfig 改成“运行库就在旁边”（includedFrameworks）。启动器看到旁边有 hostfxr.dll 就不去找系统里装的了。
$setupStage = Join-Path $repo "build\package-setup"
$payload = Join-Path $setupStage "TaskDeck"
if (Test-Path $setupStage) { Remove-Item -Recurse -Force $setupStage }
New-Item -ItemType Directory -Force $setupStage | Out-Null
Copy-Item -Recurse $app $payload

$dotnetExe = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"
if (-not (Test-Path $dotnetExe)) { $dotnetExe = (Get-Command dotnet -ErrorAction SilentlyContinue).Source }
$dotnetRoot = if ($dotnetExe) { Split-Path $dotnetExe } else { "" }
$rtVersion = ""
if ($dotnetRoot) {
    $rtVersion = Get-ChildItem (Join-Path $dotnetRoot "shared\Microsoft.WindowsDesktop.App") -Directory -Filter "8.*" -ErrorAction SilentlyContinue |
        Where-Object { (Test-Path (Join-Path $dotnetRoot "shared\Microsoft.NETCore.App\$($_.Name)\coreclr.dll")) -and (Test-Path (Join-Path $dotnetRoot "host\fxr\$($_.Name)\hostfxr.dll")) } |
        Sort-Object { [version]$_.Name } | Select-Object -Last 1 -ExpandProperty Name
}
if (-not $rtVersion) { Write-Output "没找到本机的 .NET 8 桌面运行库（$dotnetRoot\shared），做不了自带运行库的安装程序"; Write-Output "FAIL"; exit 1 }
# 先放基础运行库，再放桌面运行库：两边重名的三个文件（System.Drawing.dll、WindowsBase.dll、Microsoft.VisualBasic.dll）以桌面运行库的为准，
# 和正规的自包含发布一样。界面语言资源只带中文（其余语言用不上，csproj 里程序自己也只留了一种）。
$runtimeNames = @{}
foreach ($fw in "Microsoft.NETCore.App", "Microsoft.WindowsDesktop.App") {
    $dir = Join-Path $dotnetRoot "shared\$fw\$rtVersion"
    foreach ($f in Get-ChildItem $dir -File | Where-Object { $_.Extension -eq ".dll" }) {
        if ((Test-Path (Join-Path $payload $f.Name)) -and -not $runtimeNames.ContainsKey("\" + $f.Name)) { $bad += "运行库的 $($f.Name) 和程序自己的文件重名" }
        Copy-Item -Force $f.FullName $payload; $runtimeNames["\" + $f.Name] = 1
    }
    foreach ($lang in "zh-Hans", "zh-Hant") {
        $ld = Join-Path $dir $lang
        if (Test-Path $ld) {
            New-Item -ItemType Directory -Force (Join-Path $payload $lang) | Out-Null
            foreach ($f in Get-ChildItem $ld -File -Filter *.dll) { Copy-Item -Force $f.FullName (Join-Path $payload $lang); $runtimeNames["\$lang\" + $f.Name] = 1 }
        }
    }
}
Copy-Item -Force (Join-Path $dotnetRoot "host\fxr\$rtVersion\hostfxr.dll") $payload; $runtimeNames["\hostfxr.dll"] = 1
$rcPath = Join-Path $payload "TaskDeck.runtimeconfig.json"
$rc = Get-Content -Raw $rcPath | ConvertFrom-Json
$rc.runtimeOptions.PSObject.Properties.Remove("frameworks")
$rc.runtimeOptions | Add-Member includedFrameworks @(@{ name = "Microsoft.NETCore.App"; version = $rtVersion }, @{ name = "Microsoft.WindowsDesktop.App"; version = $rtVersion })
[IO.File]::WriteAllText($rcPath, ($rc | ConvertTo-Json -Depth 8), $utf8)
# deps.json 里只列了程序自己的几个库。留着它，启动器就只认里面列的文件，找不到旁边的运行库；
# 删掉以后启动器改成“文件夹里的 dll 都算”，正好是这里要的。
Remove-Item -Force (Join-Path $payload "TaskDeck.deps.json")
# 许可和说明。微软运行库的许可文件一起带上。
Copy-Item -Force $license (Join-Path $payload "LICENSE.txt")
Copy-Item -Force (Join-Path $repo "package\说明.txt") (Join-Path $payload "说明.txt")
$extras = @("\LICENSE.txt", "\说明.txt", "\TaskDeck-Uninstall.exe")
foreach ($n in "LICENSE.txt", "ThirdPartyNotices.txt") {
    $src = Join-Path $dotnetRoot $n
    if (Test-Path $src) { Copy-Item -Force $src (Join-Path $payload "dotnet-$n"); $extras += "\dotnet-$n" }
}

# 安装器用 Windows 自带的 .NET Framework 4 编译器编（见 src\Setup\Setup.cs 开头的说明）。同一份源码编两次：
# 不带 payload 的是卸载器（放进程序文件夹），带 payload 的是安装程序。
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe" }
if (-not (Test-Path $csc)) { Write-Output "没找到 Windows 自带的 C# 编译器（$csc）"; Write-Output "FAIL"; exit 1 }
$setupSrc = Join-Path $repo "src\Setup"
$v4 = ([version]$version).ToString(3) + ".0"
$info = Join-Path $setupStage "AssemblyInfo.cs"
[IO.File]::WriteAllText($info, @"
using System.Reflection;
[assembly: AssemblyTitle("TaskDeck 工卡")]
[assembly: AssemblyProduct("TaskDeck 工卡")]
[assembly: AssemblyCompany("撸西西 Luxixi")]
[assembly: AssemblyCopyright("© 2026 撸西西 Luxixi，AGPL-3.0")]
[assembly: AssemblyVersion("$v4")]
[assembly: AssemblyFileVersion("$v4")]
"@, $utf8)
function Invoke-Csc([string]$outExe, [string]$resource) {
    $a = @("/nologo", "/target:winexe", "/optimize+", "/platform:anycpu", "/codepage:65001", "/warn:4",
        "/win32manifest:$(Join-Path $setupSrc 'app.manifest')",
        "/r:System.dll", "/r:System.Core.dll", "/r:System.Drawing.dll", "/r:System.Windows.Forms.dll", "/r:System.IO.Compression.dll",
        "/out:$outExe")
    if ($resource) { $a += "/resource:$resource,payload.zip" }
    $a += (Join-Path $setupSrc "Setup.cs"), $info
    $log = & $csc @a 2>&1 | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $outExe)) { $log | ForEach-Object { Write-Output $_ }; return $false }
    return $true
}
$uninstaller = Join-Path $payload "TaskDeck-Uninstall.exe"
if (-not (Invoke-Csc $uninstaller "")) { Write-Output "卸载器没编过"; Write-Output "FAIL"; exit 1 }

# 安装程序里的东西同样过白名单：程序自己的文件、运行库的文件、许可说明和卸载器，别的都不许有。
Get-ChildItem $payload -Recurse -File | ForEach-Object {
    $rel = $_.FullName.Substring($payload.Length)
    if ($rel -eq "\TaskDeck.deps.json") { $bad += "deps.json 没删掉" }
    elseif (-not ($runtimeNames.ContainsKey($rel) -or $extras -contains $rel -or $rel -match $allowed)) { $bad += "安装程序里不在白名单里：$rel" }
}
foreach ($need in "TaskDeck.exe", "TaskDeck.dll", "coreclr.dll", "hostfxr.dll", "hostpolicy.dll", "System.Windows.Forms.dll", "LICENSE.txt", "说明.txt", "TaskDeck-Uninstall.exe") {
    if (-not (Test-Path (Join-Path $payload $need))) { $bad += "安装程序里少了 $need" }
}
# 安装窗口上的字都在卸载器这个小 exe 里（安装程序是同一份代码）：不许有原作者的名字，也不许有本机用户路径。
if (Test-HasText $uninstaller '(?i)Lucas|Huen|瑚恩') { $bad += "安装器里有原作者的名字" }
if (Test-HasText $uninstaller ([regex]::Escape($env:USERPROFILE))) { $bad += "安装器里有这台电脑的用户路径" }
# 只允许公开源码地址里的仓库账号。两份说明都要核对。
foreach ($guide in @((Join-Path $payload "说明.txt"), (Join-Path $stage "给同事的说明.txt"))) {
    $guideText = [IO.File]::ReadAllText($guide)
    $sourceUrl = 'https://github.com/lucasgogogo/TaskDeck/tree/'
    if (!$guideText.Contains($sourceUrl)) { $bad += "$guide 缺少源码地址" }
    if ($guideText.Replace($sourceUrl, '') -match '(?i)Lucas|Huen|瑚恩') { $bad += "$guide 里有原作者的名字" }
}
# 带上运行库以后还能不能启动：在临时数据文件夹里问一句（不开窗口、不碰真实数据）。
$probe = Join-Path $setupStage "probe-support"
New-Item -ItemType Directory -Force $probe | Out-Null
$keep = $env:TASKDECK_SUPPORT_DIR; $env:TASKDECK_SUPPORT_DIR = $probe
$ErrorActionPreference = "Continue"
$gate = (& (Join-Path $payload "TaskDeck.exe") --check-gate 2>&1 | ForEach-Object { "$_" }) -join " "
$ErrorActionPreference = "Stop"
$env:TASKDECK_SUPPORT_DIR = $keep
if ($gate -notlike "gate ok*") { $bad += "带上运行库的程序启动不了：$gate" }
if ($bad.Count -gt 0) { $bad | ForEach-Object { Write-Output $_ }; Write-Output "FAIL"; exit 1 }

$payloadZip = Join-Path $setupStage "payload.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($payload, $payloadZip, [IO.Compression.CompressionLevel]::Optimal, $false, [Text.Encoding]::UTF8)
$setup = Join-Path $dist "TaskDeck-Setup-$version.exe"
if (Test-Path $setup) { Remove-Item -Force $setup }
if (-not (Invoke-Csc $setup $payloadZip)) { Write-Output "安装程序没编过"; Write-Output "FAIL"; exit 1 }
$count = Write-FileList $payloadZip (Join-Path $dist "TaskDeck-Setup-$version.files.txt")
Write-Output ("安装程序：{0} 个文件，{1:0.0} MB，自带 .NET {2} 运行库" -f $count, ((Get-Item $setup).Length / 1MB), $rtVersion)
Write-Output $zip
Write-Output $setup
