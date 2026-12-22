# 使用新建的临时目录和独立桌面，绝不切换用户桌面。进程只用示例状态和模拟音源。
param([Parameter(Mandatory)][string]$Exe,
      [ValidateSet('apple','loopy','eva')][string[]]$Skin=@('apple','eva','loopy'),
      [int]$Width=280)
$ErrorActionPreference='Stop'
$Exe=(Resolve-Path -LiteralPath $Exe).Path
$folder=Split-Path $Exe -Parent
$root=Join-Path ([IO.Path]::GetTempPath()) ("TaskDeck-compact-"+[Guid]::NewGuid().ToString("N"))
[void](New-Item -ItemType Directory -Path $root)
Write-Output $root
if (-not ('TestDeckDesktop' -as [type])) {
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.ComponentModel;
public static class TestDeckDesktop {
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Startup {
        public int size;
        public string reserved,desktop,title;
        public int x,y,w,h,cols,rows,fill,flags;
        public short show,unused;
        public IntPtr reserved2,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo { public IntPtr process,thread; public int pid,tid; }
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateDesktop(string name,IntPtr device,IntPtr mode,uint flags,uint access,IntPtr security);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool CreateProcess(string exe,string args,IntPtr procAttrs,IntPtr threadAttrs,bool inherit,uint flags,IntPtr env,string cwd,ref Startup si,out ProcessInfo pi);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h,uint millis);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr h,uint code);
    public static void Run(string exe,string cwd) {
        string name="DeckTest"+Guid.NewGuid().ToString("N");
        IntPtr d=CreateDesktop(name,IntPtr.Zero,IntPtr.Zero,0,0x1ff,IntPtr.Zero);
        if(d==IntPtr.Zero) throw new Win32Exception();
        try {
            var si=new Startup {size=Marshal.SizeOf(typeof(Startup)),desktop=name};
            ProcessInfo pi;
            if(!CreateProcess(exe,null,IntPtr.Zero,IntPtr.Zero,false,0,IntPtr.Zero,cwd,ref si,out pi)) throw new Win32Exception();
            CloseHandle(pi.thread);
            try {
                if(WaitForSingleObject(pi.process,60000)!=0) { TerminateProcess(pi.process,1); throw new TimeoutException("仅终止了本次超时的测试进程。"); }
            } finally { CloseHandle(pi.process); }
        } finally { CloseDesktop(d); }
    }
}
'@
}
$utf8=[Text.UTF8Encoding]::new($false)
$old=@(Get-ChildItem Env: | Where-Object { $_.Name -like 'TASKDECK_*' -or $_.Name -like 'WEBVIEW2_*' })
function Clear-DeckTestEnvironment {
    foreach ($key in (Get-ChildItem Env: | Where-Object { $_.Name -like 'TASKDECK_*' -or $_.Name -like 'WEBVIEW2_*' })) {
        [Environment]::SetEnvironmentVariable($key.Name,[NullString]::Value,'Process')
    }
}
try {
    Clear-DeckTestEnvironment
    foreach($id in $Skin) {
        $dir=Join-Path $root $id
        [void](New-Item -ItemType Directory -Path $dir)
        $env:TASKDECK_SUPPORT_DIR=$dir
        $env:TASKDECK_HOME=$dir
        # 测试桌面底色与自检的截图底色一致，透明边缘不会透出用户当前壁纸。
        $env:TASKDECK_WALLPAPER=Join-Path $dir 'blank.bmp'
        Add-Type -AssemblyName System.Drawing
        $blank=[Drawing.Bitmap]::new(256,256)
        $g=[Drawing.Graphics]::FromImage($blank)
        try { $g.Clear([Drawing.Color]::Gray);$blank.Save($env:TASKDECK_WALLPAPER,[Drawing.Imaging.ImageFormat]::Bmp) }
        finally { $g.Dispose();$blank.Dispose() }
        $env:TASKDECK_STATUS=Join-Path $dir 'compact-status.json'
        $env:TASKDECK_COMPACT_SELFTEST='1'
        $env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS='--disable-background-networking --host-resolver-rules="MAP * ~NOTFOUND, EXCLUDE deck.taskdeck"'
        Copy-Item -LiteralPath (Join-Path $folder 'web\sample-status.json') -Destination $env:TASKDECK_STATUS
        $config=@{skin=$id;operator_name='小明';width=$Width;setup_done=$true;ai_engine='codex'} | ConvertTo-Json
        [IO.File]::WriteAllText((Join-Path $dir 'config.json'),$config,$utf8)
        $state=@{x=35;top=35;pinned=($id -ne 'eva')} | ConvertTo-Json
        [IO.File]::WriteAllText((Join-Path $dir 'state.json'),$state,$utf8)
        [TestDeckDesktop]::Run($Exe,$dir)
        $result=Get-Content -LiteralPath (Join-Path $dir 'diag.txt') -Encoding UTF8 | Where-Object { $_ -match '^compact' }
        $result
        if ((Test-Path -LiteralPath (Join-Path $dir 'errors.txt')) -or !($result -match "^compact_selftest skin=$id .* PASS$")) {
            throw "窄条自检失败 $id"
        }
    }
} finally {
    Clear-DeckTestEnvironment
    foreach ($entry in $old) { [Environment]::SetEnvironmentVariable($entry.Name,$entry.Value,'Process') }
}
