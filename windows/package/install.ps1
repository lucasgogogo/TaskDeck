# TaskDeck 工卡安装（REQ-22）。由“安装.bat”调用，不需要管理员权限。
#   装到 %LOCALAPPDATA%\Programs\TaskDeck，建开始菜单快捷方式，装好后打开工卡。
#   已经装过就先请正在运行的工卡自己退出（随手记先存、录音收好），再换新程序；用户数据（%APPDATA%\TaskDeck、%LOCALAPPDATA%\TaskDeck）不动。
#   新程序先复制到旁边的临时文件夹，完整了才换上去；换的时候出错就保留旧版本。
# 测试时可以用 -Target、-StartMenu 装到临时文件夹，-NoLaunch 不打开工卡。
param(
    [string]$Target = (Join-Path $env:LOCALAPPDATA "Programs\TaskDeck"),
    [string]$StartMenu = (Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"),
    [switch]$NoLaunch
)
$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
$source = Join-Path $PSScriptRoot "TaskDeck"
if (-not (Test-Path (Join-Path $source "TaskDeck.exe"))) { Write-Output "没找到 TaskDeck\TaskDeck.exe。请先把整个压缩包解压，再双击解压出来的“安装.bat”。"; exit 1 }
$Target = [IO.Path]::GetFullPath($Target)

# 1. 运行库：.NET 8 桌面运行库（64 位，必须有）、WebView2（Windows 11 自带）。没有就说清楚，不自动下载。
#    32 位的 PowerShell 里 ProgramFiles 指向 (x86)，所以用 ProgramW6432；也看 DOTNET_ROOT(_X64) 和系统登记的安装位置。
function Test-DesktopRuntime {
    $roots = @($env:DOTNET_ROOT_X64, $env:DOTNET_ROOT)
    try { $roots += (Get-ItemProperty "HKLM:\SOFTWARE\dotnet\Setup\InstalledVersions\x64" -Name InstallLocation -ErrorAction Stop).InstallLocation } catch { }
    try { $roots += (Get-ItemProperty "HKLM:\SOFTWARE\WOW6432Node\dotnet\Setup\InstalledVersions\x64" -Name InstallLocation -ErrorAction Stop).InstallLocation } catch { }
    $pf = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
    $roots += (Join-Path $pf "dotnet"), (Join-Path $pf "dotnet\x64")
    foreach ($r in $roots | Where-Object { $_ }) { if (Get-ChildItem (Join-Path $r "shared\Microsoft.WindowsDesktop.App") -Directory -Filter "8.*" -ErrorAction SilentlyContinue) { return $true } }
    return $false
}
if (-not (Test-DesktopRuntime)) {
    Write-Output "这台电脑还没有装“.NET 8 桌面运行库”，工卡需要它。"
    Write-Output "请打开微软官网 https://dotnet.microsoft.com/download/dotnet/8.0 ，在“.NET 桌面运行时 8”那一栏下载 Windows x64 版装好，再双击一次“安装.bat”。"
    exit 2
}
$webview = @("HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}", "HKCU:\SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}") |
    Where-Object { $v = (Get-ItemProperty $_ -Name pv -ErrorAction SilentlyContinue).pv; $v -and $v -ne "0.0.0.0" }
if (-not $webview) { Write-Output "提醒：没找到微软的 WebView2 组件（Windows 11 自带）。如果工卡打开后是空白，请到 https://developer.microsoft.com/microsoft-edge/webview2/ 装“常青版”。" }

# 2. 请正在运行的工卡自己退出：它会先存好随手记、收好正在录的那段录音。等不到 20 秒才硬关，并说明。
$running = @(Get-Process TaskDeck -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) {
    Write-Output "工卡正开着，先让它退出（正在录音的话会停下，已录的部分都保存）…"
    $answer = (& (Join-Path $source "TaskDeck.exe") --quit 2>&1 | Out-String)
    if ($answer -like "*quit sent*") {
        $deadline = (Get-Date).AddSeconds(20)
        while ((Get-Process -Id ($running.Id) -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
    }
    $left = @(Get-Process TaskDeck -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($Target + "\", [StringComparison]::OrdinalIgnoreCase) })
    if ($left.Count -gt 0) { Write-Output "工卡没有自己退出，只好直接关掉它。"; $left | ForEach-Object { try { $_.Kill(); $_.WaitForExit(5000) | Out-Null } catch { } } }
    if (Get-Process TaskDeck -ErrorAction SilentlyContinue) { Write-Output "还有一张工卡开着（不是装在这里的那张）。装好后请先右键它点“退出”，再从开始菜单打开新的。" }
}

# 3. 先复制到旁边的临时文件夹，完整了再换上去；出错就保留旧版本。
$staging = "$Target.new"; $old = "$Target.old"
try {
    foreach ($d in $staging, $old) { if (Test-Path $d) { Remove-Item -Recurse -Force $d } }
    New-Item -ItemType Directory -Force $staging | Out-Null
    Copy-Item -Recurse -Force (Join-Path $source "*") $staging
    foreach ($f in "uninstall.ps1", "卸载.bat", "给同事的说明.txt") { $p = Join-Path $PSScriptRoot $f; if (Test-Path $p) { Copy-Item -Force $p $staging } }
    # 压缩包从网上、邮件来的，解压出来的文件都带着“来自网络”的标记；用户已经决定安装了，装好的程序不再带这个标记。
    Get-ChildItem $staging -Recurse -File | Unblock-File
    if (Test-Path $Target) { Rename-Item $Target $old }
    Rename-Item $staging $Target
    if (Test-Path $old) { Remove-Item -Recurse -Force $old -ErrorAction SilentlyContinue }
} catch {
    if (-not (Test-Path $Target) -and (Test-Path $old)) { Rename-Item $old $Target }
    if (Test-Path $staging) { Remove-Item -Recurse -Force $staging -ErrorAction SilentlyContinue }
    Write-Output "没装成：$($_.Exception.Message)"
    Write-Output "原来装的版本没动。可能有文件被别的程序占着（比如杀毒软件正在扫描），过一会儿再双击一次“安装.bat”。"
    exit 3
}

# 4. 开始菜单快捷方式。用 Windows 的 Unicode 快捷方式接口（IShellLinkW）：
#    WScript.Shell 只认本地代码页，快捷方式名字、目标路径里有中文（比如“卸载.bat”，或者用户名是中文）就存不上。
try {
    Add-Type -TypeDefinition @"
using System; using System.Runtime.InteropServices; using System.Runtime.InteropServices.ComTypes; using System.Text;
public static class TaskDeckShortcut {
  [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink { }
  [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
  interface IShellLinkW {
    void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder f, int c, IntPtr d, int fl); void GetIDList(out IntPtr p); void SetIDList(IntPtr p);
    void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder n, int c); void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string n);
    void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder d, int c); void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string d);
    void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder a, int c); void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string a);
    void GetHotkey(out short h); void SetHotkey(short h); void GetShowCmd(out int s); void SetShowCmd(int s);
    void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder p, int c, out int i); void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string p, int i);
    void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string p, int r); void Resolve(IntPtr h, int f); void SetPath([MarshalAs(UnmanagedType.LPWStr)] string f);
  }
  public static void Save(string lnk, string target, string workdir, string description) {
    var link = (IShellLinkW)new ShellLink();
    try { link.SetPath(target); link.SetWorkingDirectory(workdir); link.SetDescription(description); ((IPersistFile)link).Save(lnk, true); }
    finally { Marshal.ReleaseComObject(link); }
  }
}
"@
    New-Item -ItemType Directory -Force $StartMenu | Out-Null
    [TaskDeckShortcut]::Save((Join-Path $StartMenu "TaskDeck 工卡.lnk"), (Join-Path $Target "TaskDeck.exe"), $Target, "TaskDeck 工卡")
    # 卸载的快捷方式工作目录设在临时文件夹：程序文件夹要被整个删掉，不能是“当前文件夹”。
    [TaskDeckShortcut]::Save((Join-Path $StartMenu "卸载 TaskDeck 工卡.lnk"), (Join-Path $Target "卸载.bat"), $env:TEMP, "卸载 TaskDeck 工卡")
} catch {
    Write-Output "开始菜单的快捷方式没建成（$($_.Exception.Message)）。程序已经装好，可以直接打开：$Target\TaskDeck.exe"
    Write-Output "公司电脑如果限制了 PowerShell，会出现这种情况，可以找电脑管理员帮忙。"
}

Write-Output "装好了：$Target"
Write-Output "开始菜单里有“TaskDeck 工卡”和“卸载 TaskDeck 工卡”。"
if (-not $NoLaunch) {
    Write-Output "现在打开工卡。第一次打开会先让你设名字和头像。"
    Start-Process (Join-Path $Target "TaskDeck.exe")
}
exit 0
