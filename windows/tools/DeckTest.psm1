# 测试脚本共用的小工具。
# Invoke-TestDeck：带着几个环境变量在临时数据文件夹里打开一张测试工卡，等它自己做完自检退出，返回它打印的文字。
# 超过时限（默认 120 秒）还没退出就结束它，返回 "TIMEOUT"，测试判不合格，脚本不会挂住。

function Invoke-TestDeck([string]$Exe, [string]$Support, [hashtable]$Envs, [int]$Seconds = 120) {
    $keep = @{}
    $all = @{ "TASKDECK_SUPPORT_DIR" = $Support } + $Envs
    foreach ($k in $all.Keys) { $keep[$k] = [Environment]::GetEnvironmentVariable($k); [Environment]::SetEnvironmentVariable($k, $all[$k]) }
    $out = Join-Path $Support ("stdout-" + [guid]::NewGuid().ToString("N") + ".txt")
    try {
        $p = Start-Process -FilePath (Resolve-Path $Exe) -PassThru -NoNewWindow -RedirectStandardOutput $out
        if (-not $p.WaitForExit($Seconds * 1000)) { try { $p.Kill() } catch { }; return "TIMEOUT" }
        if (Test-Path $out) { return [IO.File]::ReadAllText($out, [Text.Encoding]::UTF8) }
        return ""
    } finally {
        foreach ($k in $keep.Keys) { [Environment]::SetEnvironmentVariable($k, $keep[$k]) }
        Remove-Item $out -ErrorAction SilentlyContinue
    }
}

# 真实数据文件夹的指纹（路径、大小、修改时间）。真工卡开着时它的网页缓存会变，跳过缓存文件夹。
function Get-RealStamp {
    $parts = foreach ($real in @((Join-Path $env:APPDATA "TaskDeck"), (Join-Path $env:LOCALAPPDATA "TaskDeck"))) {
        if (-not (Test-Path $real)) { "absent"; continue }
        $items = Get-ChildItem $real -Recurse -Force | Where-Object { $_.FullName -notlike "*\TaskDeck\WebView2*" } | Sort-Object FullName | ForEach-Object { "$($_.FullName)|$($_.Length)|$($_.LastWriteTimeUtc.Ticks)" }
        "$(@($items).Count) items " + (($items -join "`n").GetHashCode())
    }
    return ($parts -join " / ")
}

Export-ModuleMember -Function Invoke-TestDeck, Get-RealStamp
