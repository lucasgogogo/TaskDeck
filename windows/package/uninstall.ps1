# TaskDeck 工卡卸载（REQ-22）。由“卸载.bat”调用（先复制到临时文件夹、在临时文件夹里运行，因为程序文件夹要被整个删掉）。
#   请工卡自己退出、删程序、删开始菜单快捷方式、去掉“开机自动打开”。
#   用户数据（随手记、打卡、录音、设置、语音模型）单独问一句，默认不删。
# 测试时可以用 -Target、-StartMenu、-DataDirs 指到临时文件夹，-DeleteData yes|no 不问。-Pause：做完等回车再关窗口。
param(
    [string]$Target = (Join-Path $env:LOCALAPPDATA "Programs\TaskDeck"),
    [string]$StartMenu = (Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"),
    [string[]]$DataDirs = @((Join-Path $env:APPDATA "TaskDeck"), (Join-Path $env:LOCALAPPDATA "TaskDeck")),
    [ValidateSet("ask", "yes", "no")][string]$DeleteData = "ask",
    [switch]$Pause
)
$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
# 不能站在要删的文件夹里（Windows 不许删“当前文件夹”）。
Set-Location ([IO.Path]::GetTempPath())
$code = 0
try {
    $full = [IO.Path]::GetFullPath($Target).TrimEnd('\')
    $DataDirs = @($DataDirs | ForEach-Object { $_ -split ";" } | Where-Object { $_ })   # 也接受用分号隔开的一串

    # 1. 请工卡自己退出（随手记先存、录音收好）；等不到 20 秒才硬关装在这里的那张。
    $exe = Join-Path $full "TaskDeck.exe"
    if ((Test-Path $exe) -and (Get-Process TaskDeck -ErrorAction SilentlyContinue)) {
        Write-Output "工卡正开着，先让它退出（正在录音的话会停下，已录的部分都保存）…"
        $answer = (& $exe --quit 2>&1 | Out-String)
        $mine = { @(Get-Process TaskDeck -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($full + "\", [StringComparison]::OrdinalIgnoreCase) }) }
        if ($answer -like "*quit sent*") { $deadline = (Get-Date).AddSeconds(20); while ((& $mine).Count -gt 0 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 } }
        $left = & $mine
        if ($left.Count -gt 0) { Write-Output "工卡没有自己退出，只好直接关掉它。"; $left | ForEach-Object { try { $_.Kill(); $_.WaitForExit(5000) | Out-Null } catch { } } }
    }

    # 2. 去掉“开机自动打开”（只去掉指向这里的那一项）
    $run = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
    $value = (Get-ItemProperty $run -Name TaskDeck -ErrorAction SilentlyContinue).TaskDeck
    if ($value -and $value.Trim('"').StartsWith($full + "\", [StringComparison]::OrdinalIgnoreCase)) { Remove-ItemProperty $run -Name TaskDeck }

    # 3. 删程序和快捷方式（先删程序：删不掉就别动快捷方式，方便再试一次）
    if (Test-Path $full) {
        try { Remove-Item -Recurse -Force $full }
        catch { Write-Output "程序文件夹没删干净（$($_.Exception.Message)）。可能有文件被别的程序占着，过一会儿再卸载一次。"; $code = 3; throw }
    }
    foreach ($n in "TaskDeck 工卡.lnk", "卸载 TaskDeck 工卡.lnk") { $p = Join-Path $StartMenu $n; if (Test-Path $p) { Remove-Item -Force $p } }
    Write-Output "程序删掉了。"

    # 4. 用户数据：单独问
    $existing = @($DataDirs | Where-Object { Test-Path $_ })
    if ($existing.Count -gt 0) {
        $answer = $DeleteData
        if ($answer -eq "ask") {
            Write-Output ""
            Write-Output "你的数据还在这里（随手记、待办、打卡记录、录音、转出的文字、设置，还有约 1.6GB 的语音模型，如果下载过）："
            $existing | ForEach-Object { Write-Output "  $_" }
            Write-Output "删了就找不回来了。加了密码的随手记也会一起删掉。"
            $typed = Read-Host "要不要一起删掉？输入 y 删除，直接回车保留"
            $answer = if ($typed.Trim().ToLower() -eq "y") { "yes" } else { "no" }
        }
        if ($answer -eq "yes") {
            foreach ($d in $existing) { try { Remove-Item -Recurse -Force $d } catch { Write-Output "没删干净：$d（$($_.Exception.Message)）"; $code = 4 } }
            if ($code -eq 0) { Write-Output "数据也删掉了。" }
        }
        else { Write-Output "数据留着。以后重新安装，工卡会接着用这些数据。" }
    }
    Write-Output "卸载完成。"
}
catch { if ($code -eq 0) { Write-Output "卸载没做完：$($_.Exception.Message)"; $code = 1 } }
finally {
    if ($Pause -and -not $env:TASKDECK_UNINSTALL_NOPAUSE) { Read-Host "按回车关闭这个窗口" | Out-Null }   # 测试时设这个变量，不停下来等
    # 卸载.bat 复制出来的这份脚本，用完删掉。
    if ($PSCommandPath -and $PSCommandPath.StartsWith([IO.Path]::GetTempPath(), [StringComparison]::OrdinalIgnoreCase) -and (Split-Path $PSCommandPath -Leaf) -eq "TaskDeck-uninstall.ps1") { Remove-Item -Force $PSCommandPath -ErrorAction SilentlyContinue }
}
exit $code
