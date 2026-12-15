# 安装包测试（REQ-22）。用法：
#   powershell -ExecutionPolicy Bypass -File tools\selftest-package.ps1
# 打包、核对条目，然后分两段测：
#   甲、安装程序 TaskDeck-Setup-<版本>.exe（测试模式）：全新安装、装好的程序能启动能出图、覆盖安装（开着的测试工卡自己退出、
#       旧文件被换掉、多余旧文件清掉）、两种卸载（程序没了、假的用户数据还在）、几条防误伤的守卫、窗口画成图。
#   乙、zip 里的“安装.bat / install.ps1”老办法：装到一个路径里有空格、单引号、中文、& 的临时文件夹，覆盖安装、卸载。
# 安装程序在测试模式下（TASKDECK_SETUP_TEST=1）把开始菜单、注册表、数据文件夹都换成临时文件夹里的假位置；
# 测试工卡用临时数据文件夹（TASKDECK_SUPPORT_DIR）。不碰真的安装位置、真的开始菜单、真的注册表、真的数据，也不会关掉你开着的真工卡。
# 最后一行打印 PASS 或 FAIL。
$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
Import-Module (Join-Path $PSScriptRoot "DeckTest.psm1") -Force
$failed = 0
function Check([string]$name, [bool]$ok, [string]$info = "") {
    if (-not $ok) { $script:failed++ }
    Write-Output ("{0,-52} {1} {2}" -f $name, $(if ($ok) { "ok" } else { "FAIL" }), $info)
}
$realInstall = Join-Path $env:LOCALAPPDATA "Programs\TaskDeck"
$realMenu = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
$realKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\TaskDeck"
# 真东西的指纹：数据、安装文件夹里每个文件、开始菜单里的两个快捷方式、注册表卸载项、开机自启项、正开着的真工卡。测完必须一模一样。
function Get-RealState {
    $files = if (Test-Path $realInstall) { (Get-ChildItem $realInstall -Recurse -File | Sort-Object FullName | ForEach-Object { "$($_.FullName)|$($_.Length)|$($_.LastWriteTimeUtc.Ticks)" }) -join "`n" } else { "absent" }
    $links = foreach ($n in "TaskDeck 工卡.lnk", "卸载 TaskDeck 工卡.lnk") { $p = Join-Path $realMenu $n; if (Test-Path -LiteralPath $p) { (Get-Item -LiteralPath $p).LastWriteTimeUtc.Ticks } else { "none" } }
    $key = if (Test-Path $realKey) { ((Get-ItemProperty $realKey).PSObject.Properties | Where-Object { $_.Name -notlike "PS*" } | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ";" } else { "nokey" }
    $run = (Get-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name TaskDeck -ErrorAction SilentlyContinue).TaskDeck
    $decks = (Get-Process TaskDeck -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($realInstall + "\", [StringComparison]::OrdinalIgnoreCase) } | Sort-Object Id | ForEach-Object { $_.Id }) -join ","
    return "data=$(Get-RealStamp) install=$($files.GetHashCode()) links=$($links -join ',') key=$($key.GetHashCode()) run=$run decks=$decks"
}
$before = Get-RealState

# 1. 打包
$out = & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "package.ps1") 2>&1 | ForEach-Object { "$_" }
$zip = $out | Where-Object { $_ -like "*.zip" } | Select-Object -Last 1
$setup = $out | Where-Object { $_ -like "*TaskDeck-Setup-*.exe" } | Select-Object -Last 1
Check "package built and checked (whitelist, no names)" ($zip -and (Test-Path $zip) -and $setup -and (Test-Path $setup)) (($out | Select-Object -Last 4 | Select-Object -First 2) -join " | ")
if (-not $zip -or -not $setup) { $out | ForEach-Object { Write-Output "  $_" }; Write-Output "selftest-package FAIL"; exit 1 }
$repo = Split-Path $PSScriptRoot
$payload = Join-Path $repo "build\package-setup\TaskDeck"

# 难缠的路径：空格、单引号、中文、&
$root = Join-Path ([IO.Path]::GetTempPath()) ("TaskDeck-pkg " + [guid]::NewGuid().ToString("N").Substring(0, 8) + " O'Neil 张三 & co")
$support = Join-Path $root "测试数据"
New-Item -ItemType Directory -Force $support | Out-Null
$noBom = New-Object System.Text.UTF8Encoding $false
# setup_done：测试工卡要直接开出来。第一次打开的设置框还开着时，程序还没开始听“请退出”（见 Program.cs），那种情况这里不测。
[IO.File]::WriteAllText((Join-Path $support "config.json"), '{"operator_name":"测试","setup_done":true}', $noBom)

$keepEnv = @{}
foreach ($k in "TASKDECK_SUPPORT_DIR", "TASKDECK_UNINSTALL_NOPAUSE", "TASKDECK_SETUP_TEST", "TASKDECK_SETUP_TEST_ROOT") { $keepEnv[$k] = [Environment]::GetEnvironmentVariable($k) }
[Environment]::SetEnvironmentVariable("TASKDECK_SUPPORT_DIR", $support)
[Environment]::SetEnvironmentVariable("TASKDECK_UNINSTALL_NOPAUSE", "1")
try {
    # ================= 甲、安装程序 =================
    $sroot = Join-Path $root "setup-test"          # 假的开始菜单、注册表、数据都在这下面
    $sinst = Join-Path $root "装到这里\TaskDeck"
    $smenu = Join-Path $sroot "StartMenu"
    $sreg = Join-Path $sroot "registry\HKCU-Uninstall-TaskDeck.txt"
    $srun = Join-Path $sroot "registry\HKCU-Run-TaskDeck.txt"
    $sdata = @((Join-Path $sroot "data\Roaming\TaskDeck"), (Join-Path $sroot "data\Local\TaskDeck"))
    New-Item -ItemType Directory -Force $sroot | Out-Null
    [Environment]::SetEnvironmentVariable("TASKDECK_SETUP_TEST", "1")
    [Environment]::SetEnvironmentVariable("TASKDECK_SETUP_TEST_ROOT", $sroot)
    $script:logN = 0
    # 运行安装程序（或卸载器），返回 退出码 和 它记下的过程。
    function Invoke-Setup([string]$exe, [string[]]$a, [int]$seconds = 180) {
        $script:logN++
        $log = Join-Path $sroot "log-$($script:logN).txt"
        $argLine = (@($a) + "/LOG=$log" | ForEach-Object { '"' + $_ + '"' }) -join " "
        $p = Start-Process -FilePath $exe -ArgumentList $argLine -PassThru
        if (-not $p.WaitForExit($seconds * 1000)) { try { $p.Kill() } catch { }; return @{ code = -1; text = "TIMEOUT" } }
        $text = if (Test-Path -LiteralPath $log) { ([IO.File]::ReadAllLines($log, [Text.Encoding]::UTF8)) -join " | " } else { "" }
        return @{ code = $p.ExitCode; text = $text }
    }

    # 守卫：测试模式下不给位置、或者指到真的安装位置，都不许动手。
    $r = Invoke-Setup $setup @("/S")
    Check "setup guard: test mode needs /D" ($r.code -eq 1 -and $r.text -like "*必须用 /D=*") $r.text
    $r = Invoke-Setup $setup @("/S", "/D=$realInstall")
    Check "setup guard: refuses the real install folder" ($r.code -eq 1 -and $r.text -like "*不许碰真的安装位置*") $r.text
    $r = Invoke-Setup $setup @("/uninstall", "/S", "/D=$realInstall")
    Check "setup guard: refuses to uninstall the real one" ($r.code -eq 1 -and $r.text -like "*不许碰真的安装位置*") $r.text
    $foreign = Join-Path $root "别人的文件夹"; New-Item -ItemType Directory -Force $foreign | Out-Null; Set-Content (Join-Path $foreign "重要.txt") "x"
    $r = Invoke-Setup $setup @("/S", "/D=$foreign")
    $r2 = Invoke-Setup $setup @("/uninstall", "/S", "/D=$foreign")
    Check "setup guard: leaves a non-TaskDeck folder alone" ($r.code -eq 1 -and $r2.code -eq 1 -and (Test-Path (Join-Path $foreign "重要.txt")) -and @(Get-ChildItem $foreign).Count -eq 1) $r.text

    # 窗口画成图（不安装）。
    $shots = Join-Path $repo "build\package-setup\shots"
    if (Test-Path $shots) { Remove-Item -Recurse -Force $shots }
    $ok = $true
    foreach ($s in @(@("install-ready", @()), @("install-done", @("/state=done")), @("uninstall-ready", @("/uninstall")), @("uninstall-done", @("/uninstall", "/state=done")))) {
        $png = Join-Path $shots "$($s[0]).png"
        $r = Invoke-Setup $setup (@("/screenshot=$png", "/D=$sinst") + $s[1]) 60
        if ($r.code -ne 0 -or -not (Test-Path $png) -or (Get-Item $png).Length -lt 3000) { $ok = $false }
    }
    Check "setup window drawn to png (4 states)" ($ok -and -not (Test-Path $sinst)) $shots

    # 全新安装
    $r = Invoke-Setup $setup @("/S", "/D=$sinst")
    $have = foreach ($f in "TaskDeck.exe", "TaskDeck.dll", "coreclr.dll", "hostfxr.dll", "web\workbench.html", "web\setup.html", "web\skins\apple.json", "LICENSE.txt", "说明.txt", "TaskDeck-Uninstall.exe") { Test-Path -LiteralPath (Join-Path $sinst $f) }
    Check "setup install: exit 0 and files" ($r.code -eq 0 -and $have -notcontains $false -and $r.text -like "*装好了*") $r.text
    $same = @(Get-ChildItem $payload -Recurse -File).Count -eq @(Get-ChildItem -LiteralPath $sinst -Recurse -File).Count
    Check "setup install: same file count as payload" $same "$(@(Get-ChildItem -LiteralPath $sinst -Recurse -File).Count) files"
    Check "setup install: LICENSE is AGPL-3.0" ((Get-Content -LiteralPath (Join-Path $sinst "LICENSE.txt") -TotalCount 1) -match "GNU AFFERO GENERAL PUBLIC LICENSE")
    $shell = New-Object -ComObject Shell.Application
    $t1 = try { $shell.Namespace($smenu).ParseName("TaskDeck 工卡.lnk").GetLink.Path } catch { "" }
    $t2 = try { $shell.Namespace($smenu).ParseName("卸载 TaskDeck 工卡.lnk").GetLink.Path } catch { "" }
    Check "setup install: shortcuts (in the fake start menu)" ($t1 -eq (Join-Path $sinst "TaskDeck.exe") -and $t2 -eq (Join-Path $sinst "TaskDeck-Uninstall.exe")) "$t1 | $t2"
    $regText = if (Test-Path -LiteralPath $sreg) { [IO.File]::ReadAllText($sreg, [Text.Encoding]::UTF8) } else { "" }
    Check "setup install: uninstall entry (in the fake registry)" ($regText -like "*DisplayName=TaskDeck 工卡*" -and $regText -like "*Publisher=撸西西 Luxixi*" -and $regText -like "*InstallLocation=$sinst*" -and $regText -like "*TaskDeck-Uninstall.exe`" /S*" -and $regText -notmatch "(?i)Huen|瑚恩") (($regText -split "`r?`n" | Select-Object -First 3) -join " | ")

    # 装好的程序能启动、能出图（用的是自带的运行库）。
    $ErrorActionPreference = "Continue"
    # 开始菜单快捷方式的工作目录就是安装目录。从外面启动会漏掉缺少依赖清单的故障。
    Push-Location -LiteralPath $sinst
    try {
        $gate = (& (Join-Path $sinst "TaskDeck.exe") --check-gate 2>&1 | ForEach-Object { "$_" }) -join " "
        $gateCode = $LASTEXITCODE
        $png = Join-Path $root "render-normal.png"
        $render = (& (Join-Path $sinst "TaskDeck.exe") --render $png --state normal 2>&1 | ForEach-Object { "$_" }) -join " "
        $renderCode = $LASTEXITCODE
    } finally { Pop-Location }
    $ErrorActionPreference = "Stop"
    Check "setup install: program runs (--check-gate)" ($gateCode -eq 0 -and $gate -like "gate ok*") $gate
    Check "setup install: program renders a card" ($renderCode -eq 0 -and (Test-Path -LiteralPath $png) -and (Get-Item -LiteralPath $png).Length -gt 5000) ("{0} bytes {1}" -f $(if (Test-Path -LiteralPath $png) { (Get-Item -LiteralPath $png).Length } else { 0 }), $render.Substring(0, [Math]::Min(160, $render.Length)))
    if (Test-Path -LiteralPath $png) { Copy-Item -LiteralPath $png (Join-Path $shots "installed-render-normal.png") -Force }

    # 覆盖安装：先弄脏（多一个旧文件、改坏一个文件），再开一张测试工卡，安装时要它自己退出。
    Set-Content -LiteralPath (Join-Path $sinst "旧版本留下的.dll") "old"
    Set-Content -LiteralPath (Join-Path $sinst "web\deck.js") "// 旧的"
    $sdata | ForEach-Object { New-Item -ItemType Directory -Force $_ | Out-Null; Set-Content (Join-Path $_ "keep.txt") "x" }
    $deck = Start-Process -FilePath (Join-Path $sinst "TaskDeck.exe") -WorkingDirectory $sinst -PassThru
    Start-Sleep -Seconds 8
    $deck.Refresh()
    $clr = try { ($deck.Modules | Where-Object { $_.ModuleName -eq "coreclr.dll" } | Select-Object -First 1).FileName } catch { "" }
    $kids = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($deck.Id)" -ErrorAction SilentlyContinue | Where-Object { $_.Name -eq "msedgewebview2.exe" })
    Check "installed deck: runs on the bundled runtime" (-not $deck.HasExited -and $clr -eq (Join-Path $sinst "coreclr.dll")) $clr
    Check "installed deck: WebView2 started" ($kids.Count -gt 0) "msedgewebview2 children: $($kids.Count)"
    $r = Invoke-Setup $setup @("/S", "/D=$sinst")
    $deck.Refresh()
    Check "setup upgrade: running deck quit by itself" ($r.code -eq 0 -and $deck.HasExited -and $r.text -like "*先让它退出*" -and $r.text -notlike "*没有自己退出*") $r.text
    if (-not $deck.HasExited) { $deck.Kill() }
    $newJs = (Get-FileHash -LiteralPath (Join-Path $sinst "web\deck.js")).Hash -eq (Get-FileHash (Join-Path $payload "web\deck.js")).Hash
    Check "setup upgrade: old file replaced, stale file gone" ($newJs -and -not (Test-Path -LiteralPath (Join-Path $sinst "旧版本留下的.dll")) -and -not (Test-Path -LiteralPath "$sinst.new") -and -not (Test-Path -LiteralPath "$sinst.old"))
    Check "setup upgrade: user data untouched" ((Test-Path (Join-Path $sdata[0] "keep.txt")) -and (Test-Path (Join-Path $sdata[1] "keep.txt")) -and (Test-Path (Join-Path $support "config.json")))

    # 卸载一：用装在程序文件夹里的卸载器（“设置 → 应用”和开始菜单走的就是它）。它会把自己复制到临时文件夹再删，所以要等。
    New-Item -ItemType Directory -Force (Split-Path $srun) | Out-Null
    [IO.File]::WriteAllText($srun, '"' + (Join-Path $sinst "TaskDeck.exe") + '"', $noBom)
    $r = Invoke-Setup (Join-Path $sinst "TaskDeck-Uninstall.exe") @("/S")
    $deadline = (Get-Date).AddSeconds(60)
    while ((Test-Path -LiteralPath $sinst) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
    Start-Sleep -Seconds 2
    $ulog = (Get-ChildItem $sroot -Filter "log-$($script:logN).txt" | ForEach-Object { [IO.File]::ReadAllLines($_.FullName, [Text.Encoding]::UTF8) }) -join " | "
    Check "setup uninstall (installed uninstaller): program gone" ($r.code -eq 0 -and -not (Test-Path -LiteralPath $sinst)) $ulog
    Check "setup uninstall: shortcuts, entry, autostart gone" (-not (Test-Path -LiteralPath (Join-Path $smenu "TaskDeck 工卡.lnk")) -and -not (Test-Path -LiteralPath (Join-Path $smenu "卸载 TaskDeck 工卡.lnk")) -and -not (Test-Path -LiteralPath $sreg) -and -not (Test-Path -LiteralPath $srun))
    Check "setup uninstall: user data kept" ((Test-Path (Join-Path $sdata[0] "keep.txt")) -and (Test-Path (Join-Path $sdata[1] "keep.txt")) -and $ulog -like "*数据留着*")
    Start-Sleep -Seconds 4
    Check "setup uninstall: temp copy of uninstaller removed" (@(Get-ChildItem ([IO.Path]::GetTempPath()) -Filter "TaskDeck-Uninstall-*.exe" -ErrorAction SilentlyContinue).Count -eq 0)

    # 卸载二：再装一次，用安装程序自己的 /uninstall（一步做完，能拿到退出码）。
    $r = Invoke-Setup $setup @("/S", "/D=$sinst")
    $r2 = Invoke-Setup $setup @("/uninstall", "/S", "/D=$sinst")
    Check "setup reinstall + /uninstall: program gone, data kept" ($r.code -eq 0 -and $r2.code -eq 0 -and -not (Test-Path -LiteralPath $sinst) -and -not (Test-Path -LiteralPath $sreg) -and (Test-Path (Join-Path $sdata[0] "keep.txt")) -and (Test-Path (Join-Path $sdata[1] "keep.txt"))) $r2.text
    [Environment]::SetEnvironmentVariable("TASKDECK_SETUP_TEST", $null)
    [Environment]::SetEnvironmentVariable("TASKDECK_SETUP_TEST_ROOT", $null)

    # ================= 乙、zip 老办法 =================
    $unz = Join-Path $root "解压"; $inst = Join-Path $root "Programs\TaskDeck"; $menu = Join-Path $root "StartMenu"
    $data = @((Join-Path $root "data\Roaming\TaskDeck"), (Join-Path $root "data\Local\TaskDeck"))
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $unz)
    Check "zip has install.bat, guide, license" ((Test-Path (Join-Path $unz "安装.bat")) -and (Test-Path (Join-Path $unz "给同事的说明.txt")) -and (Test-Path (Join-Path $unz "LICENSE.txt")) -and (Test-Path (Join-Path $unz "TaskDeck\TaskDeck.exe")))
    # 像从网上下载、解压出来的一样：每个文件都带“来自网络”的标记。
    Get-ChildItem $unz -Recurse -File | ForEach-Object { Set-Content -LiteralPath $_.FullName -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3" }
    function Install-Test { (& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $unz "install.ps1") -Target $inst -StartMenu $menu -NoLaunch 2>&1 | ForEach-Object { "$_" }) -join " | " }

    # 第一次安装
    $t = Install-Test
    Check "install: exit and files" ($LASTEXITCODE -eq 0 -and (Test-Path (Join-Path $inst "TaskDeck.exe")) -and (Test-Path (Join-Path $inst "卸载.bat"))) $t
    $lnk = Join-Path $menu "TaskDeck 工卡.lnk"
    # 用 Shell.Application 读快捷方式（WScript.Shell 会把中文读成问号）。
    $target = try { (New-Object -ComObject Shell.Application).Namespace($menu).ParseName("TaskDeck 工卡.lnk").GetLink.Path } catch { "" }
    Check "install: start menu shortcuts" ((Test-Path -LiteralPath $lnk) -and (Test-Path -LiteralPath (Join-Path $menu "卸载 TaskDeck 工卡.lnk")) -and $target -eq (Join-Path $inst "TaskDeck.exe")) $target
    $marked = @(Get-ChildItem $inst -Recurse -File | Where-Object { Get-Item -LiteralPath $_.FullName -Stream Zone.Identifier -ErrorAction SilentlyContinue })
    Check "install: internet mark removed" ($marked.Count -eq 0) "still marked: $($marked.Count)"
    $ErrorActionPreference = "Continue"
    $gate = (& (Join-Path $inst "TaskDeck.exe") --check-gate 2>&1 | ForEach-Object { "$_" }) -join " "
    $ErrorActionPreference = "Stop"
    Check "installed program runs" ($LASTEXITCODE -eq 0 -and $gate -like "gate ok*") $gate

    # 覆盖安装：先开一张（测试数据文件夹里的）工卡，安装时要它自己退出
    $deck = Start-Process -FilePath (Join-Path $inst "TaskDeck.exe") -PassThru
    Start-Sleep -Seconds 8
    $t = Install-Test
    $deck.Refresh()
    Check "upgrade: running deck quit by itself" ($deck.HasExited -and $t -like "*先让它退出*" -and $t -notlike "*只好直接关掉*") $t
    Check "upgrade: new files in place, no leftovers" ((Test-Path (Join-Path $inst "TaskDeck.exe")) -and -not (Test-Path "$inst.new") -and -not (Test-Path "$inst.old"))
    if (-not $deck.HasExited) { $deck.Kill() }

    # 通过“卸载.bat”卸载，保留数据（它会另开一个窗口运行，等它做完）
    $data | ForEach-Object { New-Item -ItemType Directory -Force $_ | Out-Null; Set-Content (Join-Path $_ "keep.txt") "x" }
    $bat = Join-Path $inst "卸载.bat"
    & cmd /c "`"$bat`" -StartMenu `"$menu`" -DataDirs `"$($data -join ';')`" -DeleteData no" | Out-Null
    $deadline = (Get-Date).AddSeconds(60)
    while ((Test-Path $inst) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
    Start-Sleep -Seconds 2
    Check "uninstall via .bat: program and links gone" (-not (Test-Path $inst) -and -not (Test-Path -LiteralPath $lnk) -and -not (Test-Path -LiteralPath (Join-Path $menu "卸载 TaskDeck 工卡.lnk")))
    Check "uninstall via .bat: data kept" ((Test-Path $data[0]) -and (Test-Path $data[1]))

    # 再装一次，卸载并删数据
    Install-Test | Out-Null
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $inst "uninstall.ps1") -Target $inst -StartMenu $menu -DataDirs ($data -join ";") -DeleteData yes 2>&1 | Out-Null
    Check "uninstall (delete data): everything gone" (-not (Test-Path $inst) -and -not (Test-Path $data[0]) -and -not (Test-Path $data[1]))
} finally {
    foreach ($k in $keepEnv.Keys) { [Environment]::SetEnvironmentVariable($k, $keepEnv[$k]) }
}

$after = Get-RealState
Check "real install, start menu, registry, data, deck unchanged" ($before -eq $after) "before=$before after=$after"
Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
$verdict = if ($failed -eq 0) { "PASS" } else { "FAIL ($failed)" }
Write-Output "selftest-package $verdict"
if ($failed -ne 0) { exit 1 }
