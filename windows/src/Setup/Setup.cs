// TaskDeck 工卡的安装器 / 卸载器（一个源文件，编出两个 exe）。
//   TaskDeck-Setup-<版本>.exe：资源里嵌着 payload.zip（程序文件），双击安装。
//   TaskDeck-Uninstall.exe   ：同一份代码、不嵌 payload，装在程序文件夹里，只会卸载。
// 为什么用 .NET Framework 4 的写法（C# 5，没有 $"" 和 ?.）：
//   这台电脑没有 Inno Setup / WiX，也不许下载；.NET 8 要做“自包含单文件”还得另下运行库包。
//   .NET Framework 4.8 是 Windows 10/11 自带的，用系统自带的 csc.exe 就能编，同事的电脑上不用装任何东西就能运行。
// 不需要管理员权限：只写当前用户的文件夹、开始菜单和 HKCU。
// 参数：/S 静默  /D=<目录> 安装位置  /uninstall 卸载  /LOG=<文件> 把过程写进文件
//       /screenshot=<png> [/state=ready|done] 只把窗口画成一张图（自检用，不安装）
// 测试模式：环境变量 TASKDECK_SETUP_TEST=1 且 TASKDECK_SETUP_TEST_ROOT=<临时文件夹>。
//   开始菜单、注册表、数据文件夹都换成这个临时文件夹下面的假位置；只管装在 /D 目录里的工卡，绝不碰真的那张。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TaskDeckSetup
{
    sealed class Options
    {
        public bool Silent, Uninstall, FromTemp;
        public string Dir, Log, Screenshot, ShotState = "ready";
        public int WaitPid;

        public static Options Parse(string[] args)
        {
            Options o = new Options();
            foreach (string raw in args)
            {
                string a = raw.Trim();
                string low = a.ToLowerInvariant();
                if (low == "/s") o.Silent = true;
                else if (low == "/uninstall") o.Uninstall = true;
                else if (low == "/from-temp") o.FromTemp = true;
                else if (low.StartsWith("/d=")) o.Dir = a.Substring(3).Trim('"');
                else if (low.StartsWith("/log=")) o.Log = a.Substring(5).Trim('"');
                else if (low.StartsWith("/screenshot=")) o.Screenshot = a.Substring(12).Trim('"');
                else if (low.StartsWith("/state=")) o.ShotState = low.Substring(7);
                else if (low.StartsWith("/wait-pid=")) int.TryParse(low.Substring(10), out o.WaitPid);
            }
            return o;
        }
    }

    // 出错时带一个退出码：2 = 工卡没有自己退出；3 = 文件换不上去 / 删不掉；1 = 其他。
    sealed class SetupError : Exception
    {
        public readonly int Code;
        public SetupError(int code, string message) : base(message) { Code = code; }
    }

    // 过程记录：静默安装时打印到标准输出，也可以写进 /LOG 指定的文件（测试脚本读这个文件）。
    static class Logger
    {
        static StreamWriter file;
        public static void Open(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try { file = new StreamWriter(path, true, new UTF8Encoding(false)); file.AutoFlush = true; } catch { }
        }
        public static void Write(string line)
        {
            try { if (file != null) file.WriteLine(line); } catch { }
            try { Console.WriteLine(line); } catch { }
        }
        public static void Close() { try { if (file != null) file.Dispose(); } catch { } file = null; }
    }

    // 安装器要碰的几个位置。测试模式下全部换成临时文件夹里的假位置。
    static class Places
    {
        public const string AppName = "TaskDeck 工卡";
        public const string Publisher = "撸西西 Luxixi";
        public const string LinkName = "TaskDeck 工卡.lnk";
        public const string UninstallLinkName = "卸载 TaskDeck 工卡.lnk";
        public const string UninstallerName = "TaskDeck-Uninstall.exe";
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TaskDeck";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool TestMode;
        public static string TestRoot;

        public static string RealDefaultTarget
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\TaskDeck"); }
        }
        public static string StartMenu
        {
            get { return TestMode ? Path.Combine(TestRoot, "StartMenu") : Environment.GetFolderPath(Environment.SpecialFolder.Programs); }
        }
        public static string[] DataDirs
        {
            get
            {
                if (TestMode) return new string[] { Path.Combine(TestRoot, @"data\Roaming\TaskDeck"), Path.Combine(TestRoot, @"data\Local\TaskDeck") };
                return new string[] {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TaskDeck"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaskDeck") };
            }
        }
        static string FakeUninstallFile { get { return Path.Combine(TestRoot, @"registry\HKCU-Uninstall-TaskDeck.txt"); } }
        static string FakeRunFile { get { return Path.Combine(TestRoot, @"registry\HKCU-Run-TaskDeck.txt"); } }

        // 返回 null 表示可以继续；否则是不能继续的原因。
        public static string Init()
        {
            TestMode = Environment.GetEnvironmentVariable("TASKDECK_SETUP_TEST") == "1";
            if (!TestMode) return null;
            string root = Environment.GetEnvironmentVariable("TASKDECK_SETUP_TEST_ROOT");
            if (string.IsNullOrWhiteSpace(root)) return "测试模式（TASKDECK_SETUP_TEST=1）必须同时带 TASKDECK_SETUP_TEST_ROOT=<临时文件夹>。没有运行。";
            TestRoot = Path.GetFullPath(root).TrimEnd('\\');
            return null;
        }

        public static bool IsUnder(string path, string dir)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(dir)) return false;
            string d = dir.TrimEnd('\\');
            return string.Equals(path.TrimEnd('\\'), d, StringComparison.OrdinalIgnoreCase) || path.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase);
        }

        // 窗口上显示路径时，把“本机用户文件夹”那一段换成 %LOCALAPPDATA% / %APPDATA%：短，也不把用户名印在窗口上。
        public static string Show(string path)
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (IsUnder(path, local)) return "%LOCALAPPDATA%" + path.Substring(local.Length);
            if (IsUnder(path, roaming)) return "%APPDATA%" + path.Substring(roaming.Length);
            return path;
        }

        // “设置 → 应用”里的卸载项。
        public static void WriteUninstallEntry(string target, string version, long bytes)
        {
            string uninstaller = Path.Combine(target, UninstallerName);
            List<KeyValuePair<string, object>> values = new List<KeyValuePair<string, object>>();
            values.Add(new KeyValuePair<string, object>("DisplayName", AppName));
            values.Add(new KeyValuePair<string, object>("DisplayVersion", version));
            values.Add(new KeyValuePair<string, object>("Publisher", Publisher));
            values.Add(new KeyValuePair<string, object>("InstallLocation", target));
            values.Add(new KeyValuePair<string, object>("DisplayIcon", Path.Combine(target, "TaskDeck.exe")));
            values.Add(new KeyValuePair<string, object>("UninstallString", "\"" + uninstaller + "\""));
            values.Add(new KeyValuePair<string, object>("QuietUninstallString", "\"" + uninstaller + "\" /S"));
            values.Add(new KeyValuePair<string, object>("InstallDate", DateTime.Now.ToString("yyyyMMdd")));
            values.Add(new KeyValuePair<string, object>("EstimatedSize", (int)(bytes / 1024)));
            values.Add(new KeyValuePair<string, object>("NoModify", 1));
            values.Add(new KeyValuePair<string, object>("NoRepair", 1));
            if (TestMode)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FakeUninstallFile));
                StringBuilder sb = new StringBuilder();
                foreach (KeyValuePair<string, object> v in values) sb.AppendLine(v.Key + "=" + v.Value);
                File.WriteAllText(FakeUninstallFile, sb.ToString(), new UTF8Encoding(false));
                return;
            }
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                foreach (KeyValuePair<string, object> v in values)
                {
                    if (v.Value is int) key.SetValue(v.Key, v.Value, RegistryValueKind.DWord);
                    else key.SetValue(v.Key, v.Value, RegistryValueKind.String);
                }
            }
        }

        public static void RemoveUninstallEntry()
        {
            if (TestMode) { if (File.Exists(FakeUninstallFile)) File.Delete(FakeUninstallFile); return; }
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        }

        public static string InstalledLocation()
        {
            try
            {
                if (TestMode)
                {
                    if (!File.Exists(FakeUninstallFile)) return null;
                    foreach (string line in File.ReadAllLines(FakeUninstallFile)) if (line.StartsWith("InstallLocation=")) return line.Substring(16);
                    return null;
                }
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(UninstallKey))
                    return key == null ? null : key.GetValue("InstallLocation") as string;
            }
            catch { return null; }
        }

        // 去掉“开机自动打开”，只去掉指向这个安装位置的那一项。
        public static void RemoveAutoStart(string target)
        {
            if (TestMode)
            {
                if (File.Exists(FakeRunFile) && IsUnder(File.ReadAllText(FakeRunFile).Trim().Trim('"'), target)) File.Delete(FakeRunFile);
                return;
            }
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (key == null) return;
                string value = key.GetValue("TaskDeck") as string;
                if (value == null) return;
                string exe = value.Trim();
                // 值的样子是 "C:\...\TaskDeck.exe" 或者后面再带参数：取第一段引号里的路径。
                if (exe.StartsWith("\"")) { int end = exe.IndexOf('"', 1); exe = end > 0 ? exe.Substring(1, end - 1) : exe.Trim('"'); }
                if (IsUnder(exe, target)) key.DeleteValue("TaskDeck", false);
            }
        }

        // WebView2 是 Windows 11 自带的；Windows 10 一般随 Edge 装了。只查不装。
        public static bool HasWebView2()
        {
            const string client = @"Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
            try
            {
                foreach (RegistryView view in new RegistryView[] { RegistryView.Registry32, RegistryView.Registry64 })
                    using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (RegistryKey key = hklm.OpenSubKey(@"SOFTWARE\" + client))
                        if (GoodVersion(key)) return true;
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\" + client))
                    if (GoodVersion(key)) return true;
            }
            catch { return true; }   // 查不了就不吓人
            return false;
        }
        static bool GoodVersion(RegistryKey key)
        {
            if (key == null) return false;
            string pv = key.GetValue("pv") as string;
            return !string.IsNullOrEmpty(pv) && pv != "0.0.0.0";
        }
    }

    // 开始菜单快捷方式。用 Unicode 接口 IShellLinkW：名字和路径里有中文也存得上。
    static class Shortcut
    {
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder f, int c, IntPtr d, int fl);
            void GetIDList(out IntPtr p);
            void SetIDList(IntPtr p);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder n, int c);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string n);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder d, int c);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string d);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder a, int c);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string a);
            void GetHotkey(out short h);
            void SetHotkey(short h);
            void GetShowCmd(out int s);
            void SetShowCmd(int s);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder p, int c, out int i);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string p, int i);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string p, int r);
            void Resolve(IntPtr h, int f);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string f);
        }

        public static void Save(string lnk, string target, string workdir, string description)
        {
            IShellLinkW link = (IShellLinkW)new ShellLink();
            try
            {
                link.SetPath(target);
                link.SetWorkingDirectory(workdir);
                link.SetDescription(description);
                ((IPersistFile)link).Save(lnk, true);
            }
            finally { Marshal.ReleaseComObject(link); }
        }
    }

    // 真正干活的部分：窗口和静默模式共用。Say 报一句话，Progress 报 0~100。
    sealed class Engine
    {
        public Action<string> Say = delegate { };
        public Action<int> Progress = delegate { };
        public readonly List<string> Warnings = new List<string>();

        public static Stream Payload() { return Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"); }
        public static bool HasPayload { get { using (Stream s = Payload()) return s != null; } }
        public static string Version { get { return Assembly.GetExecutingAssembly().GetName().Version.ToString(3); } }

        void Warn(string text) { Warnings.Add(text); Say(text); }

        // 两条都是为了不误伤：测试模式不许碰真的安装位置；任何模式都不往“装着别的东西的文件夹”里装。
        static void Guard(string target, bool explicitDir)
        {
            if (Places.TestMode)
            {
                if (!explicitDir) throw new SetupError(1, "测试模式必须用 /D=<临时文件夹> 指定安装位置。没有运行。");
                if (Places.IsUnder(target, Places.RealDefaultTarget)) throw new SetupError(1, "测试模式不许碰真的安装位置（" + Places.RealDefaultTarget + "）。没有运行。");
            }
            if (Directory.Exists(target) && !File.Exists(Path.Combine(target, "TaskDeck.exe")) && Directory.GetFileSystemEntries(target).Length > 0)
                throw new SetupError(1, "这个文件夹里有别的东西，不是工卡的安装位置：" + target + "。请换一个空文件夹。");
        }

        public void Install(string target, bool explicitDir)
        {
            target = Path.GetFullPath(target).TrimEnd('\\');
            Guard(target, explicitDir);
            string staging = target + ".new", old = target + ".old";
            long bytes = 0;
            try
            {
                // 1. 新程序先解到旁边的临时文件夹，完整了才换上去。
                Say("正在解开程序文件…");
                foreach (string d in new string[] { staging, old }) if (Directory.Exists(d)) Directory.Delete(d, true);
                Directory.CreateDirectory(staging);
                bytes = Extract(staging);

                // 2. 请正在运行的旧工卡自己退出（随手记先存、录音收好）。用新程序去说这句话：旧位置可能还没装过。
                AskDeckToQuit(target, Path.Combine(staging, "TaskDeck.exe"));

                // 3. 换上去。旧文件夹整个换掉，所以旧版本多出来的文件不会留下。出错就把旧版本放回去。
                Say("正在换上新程序…");
                bool hadOld = Directory.Exists(target);
                try
                {
                    if (hadOld) Retry(delegate { Directory.Move(target, old); });
                    Retry(delegate { Directory.Move(staging, target); });
                }
                catch (Exception e)
                {
                    if (!Directory.Exists(target) && Directory.Exists(old)) { try { Directory.Move(old, target); } catch { } }
                    throw new SetupError(3, "没装成：" + e.Message + (hadOld ? " 原来装的版本没动。" : "") + "可能有文件被别的程序占着（比如杀毒软件正在扫描），过一会儿再装一次。");
                }
                if (Directory.Exists(old)) { try { Directory.Delete(old, true); } catch { } }
            }
            catch
            {
                if (Directory.Exists(staging)) { try { Directory.Delete(staging, true); } catch { } }
                throw;
            }
            Progress(92);

            // 4. 开始菜单快捷方式。建不成不算安装失败，程序已经在了。
            try
            {
                Directory.CreateDirectory(Places.StartMenu);
                Shortcut.Save(Path.Combine(Places.StartMenu, Places.LinkName), Path.Combine(target, "TaskDeck.exe"), target, Places.AppName);
                // 卸载的快捷方式工作目录放在临时文件夹：程序文件夹要被整个删掉，不能是“当前文件夹”。
                Shortcut.Save(Path.Combine(Places.StartMenu, Places.UninstallLinkName), Path.Combine(target, Places.UninstallerName), Path.GetTempPath(), "卸载 " + Places.AppName);
            }
            catch (Exception e) { Warn("开始菜单的快捷方式没建成（" + e.Message + "）。程序已经装好，可以直接打开：" + Path.Combine(target, "TaskDeck.exe")); }
            Progress(96);

            // 5. 在“设置 → 应用”里登记，以后可以从那里卸载。
            try { Places.WriteUninstallEntry(target, Version, bytes); }
            catch (Exception e) { Warn("没能登记到“设置 → 应用”（" + e.Message + "）。要卸载可以用开始菜单里的“卸载 TaskDeck 工卡”。"); }

            if (!Places.HasWebView2()) Warn("提醒：没找到微软的 WebView2 组件（Windows 11 自带）。如果工卡打开后是空白，请到微软官网装 WebView2 的“常青版”。");
            Progress(100);
            Say("装好了：" + target);
        }

        long Extract(string staging)
        {
            long total = 0, done = 0;
            using (Stream payload = Payload())
            {
                if (payload == null) throw new SetupError(1, "这个安装包里没有程序文件，可能没下载完整。请重新拿一份。");
                using (ZipArchive zip = new ZipArchive(payload, ZipArchiveMode.Read))
                {
                    foreach (ZipArchiveEntry e in zip.Entries) total += e.Length;
                    byte[] buffer = new byte[1 << 16];
                    foreach (ZipArchiveEntry e in zip.Entries)
                    {
                        string dest = Path.GetFullPath(Path.Combine(staging, e.FullName.Replace('/', '\\')));
                        // 压缩包里的路径只许落在安装文件夹里面。
                        if (!Places.IsUnder(dest, staging)) throw new SetupError(1, "安装包里有不对的路径：" + e.FullName);
                        if (e.FullName.EndsWith("/") || e.FullName.EndsWith("\\")) { Directory.CreateDirectory(dest); continue; }
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        using (Stream from = e.Open())
                        using (FileStream to = new FileStream(dest, FileMode.Create, FileAccess.Write))
                        {
                            int n;
                            while ((n = from.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                to.Write(buffer, 0, n);
                                done += n;
                                if (total > 0) Progress((int)(done * 88 / total));
                            }
                        }
                        try { File.SetLastWriteTime(dest, e.LastWriteTime.DateTime); } catch { }
                    }
                }
            }
            return total;
        }

        // 文件刚被别的进程放开时，改名偶尔还要等一下：最多试 5 秒。
        static void Retry(Action action)
        {
            for (int i = 0; ; i++)
            {
                try { action(); return; }
                catch (IOException) { if (i >= 10) throw; }
                catch (UnauthorizedAccessException) { if (i >= 10) throw; }
                Thread.Sleep(500);
            }
        }

        static string PathOf(Process p)
        {
            try { return p.MainModule.FileName; } catch { return null; }
        }

        static bool Alive(Process p)
        {
            try { p.Refresh(); return !p.HasExited; } catch { return false; }
        }

        // 请工卡自己退出，等它退出；不硬关。装在 target 里的那张等不到就报错（文件被它占着，换不了）。
        void AskDeckToQuit(string target, string quitExe)
        {
            List<Process> running = new List<Process>();
            foreach (Process p in Process.GetProcessesByName("TaskDeck"))
            {
                // 测试模式只管装在测试目录里的工卡，真的那张连看都不看。
                if (Places.TestMode && !Places.IsUnder(PathOf(p), target)) continue;
                running.Add(p);
            }
            if (running.Count == 0) return;

            bool sent = false;
            if (Places.TestMode && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TASKDECK_SUPPORT_DIR")))
                Say("测试模式：没有带 TASKDECK_SUPPORT_DIR，不去请工卡退出（那样会发给真的那张）。");
            else if (File.Exists(quitExe))
            {
                Say("工卡正开着，先让它退出（正在录音的话会停下，已录的部分都保存）…");
                try
                {
                    ProcessStartInfo info = new ProcessStartInfo(quitExe, "--quit");
                    info.UseShellExecute = false; info.CreateNoWindow = true; info.RedirectStandardOutput = true;
                    using (Process q = Process.Start(info))
                    {
                        string answer = q.StandardOutput.ReadToEnd();
                        q.WaitForExit(15000);
                        sent = answer.IndexOf("quit sent", StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                }
                catch (Exception e) { Say("没能通知工卡退出：" + e.Message); }
            }
            if (sent)
            {
                DateTime deadline = DateTime.Now.AddSeconds(20);
                while (DateTime.Now < deadline && running.Exists(Alive)) Thread.Sleep(300);
            }
            bool mine = false, others = false;
            foreach (Process p in running)
            {
                if (!Alive(p)) continue;
                if (Places.IsUnder(PathOf(p), target)) mine = true; else others = true;
            }
            if (mine) throw new SetupError(2, "工卡没有自己退出。请右键工卡点“退出”，再试一次。");
            if (others) Warn("还有一张工卡开着（不是装在这里的那张）。请先右键它点“退出”，再从开始菜单打开新的。");
        }

        public void Uninstall(string target, bool explicitDir)
        {
            target = Path.GetFullPath(target).TrimEnd('\\');
            Guard(target, explicitDir);

            // 1. 请工卡自己退出。
            AskDeckToQuit(target, Path.Combine(target, "TaskDeck.exe"));
            Progress(30);

            // 2. 去掉“开机自动打开”。
            try { Places.RemoveAutoStart(target); } catch (Exception e) { Warn("没能去掉“开机自动打开”：" + e.Message); }

            // 3. 删程序和快捷方式（先删程序：删不掉就别动快捷方式和卸载项，方便再试一次）。
            if (Directory.Exists(target))
            {
                Say("正在删除程序文件…");
                try { Retry(delegate { Directory.Delete(target, true); }); }
                catch (Exception e) { throw new SetupError(3, "程序文件夹没删干净（" + e.Message + "）。可能有文件被别的程序占着，过一会儿再卸载一次。"); }
            }
            Progress(80);
            foreach (string name in new string[] { Places.LinkName, Places.UninstallLinkName })
            {
                string lnk = Path.Combine(Places.StartMenu, name);
                try { if (File.Exists(lnk)) File.Delete(lnk); } catch (Exception e) { Warn("快捷方式没删掉：" + lnk + "（" + e.Message + "）"); }
            }
            try { Places.RemoveUninstallEntry(); } catch (Exception e) { Warn("“设置 → 应用”里的那一项没去掉：" + e.Message); }
            Progress(100);
            Say("程序删掉了。");

            // 4. 用户数据不删，只告诉在哪。
            List<string> kept = new List<string>();
            foreach (string d in Places.DataDirs) if (Directory.Exists(d)) kept.Add(d);
            if (kept.Count > 0) Say("数据留着（" + string.Join("、", kept.ToArray()) + "）。以后重新安装，工卡会接着用这些数据。");
            Say("卸载完成。");
        }
    }

    sealed class SetupForm : Form
    {
        readonly Options options;
        readonly bool uninstall;
        readonly string target;
        readonly Label status = new Label();
        readonly ProgressBar bar = new ProgressBar();
        readonly Button go = new Button(), close = new Button();
        bool done, busy;
        public int ExitCode = 1;   // 没装就关窗口 = 1

        public SetupForm(Options o, string targetDir)
        {
            options = o; uninstall = o.Uninstall; target = targetDir;
            Text = (uninstall ? "卸载 " : "安装 ") + Places.AppName;
            SuspendLayout();
            Font = new Font("Microsoft YaHei UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(560, 440);
            BackColor = Color.White;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Label title = new Label();
            title.Text = Places.AppName; title.Font = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold);
            title.SetBounds(24, 18, 380, 36);
            Label version = new Label();
            version.Text = "版本 " + Engine.Version; version.ForeColor = Color.Gray; version.TextAlign = ContentAlignment.MiddleRight;
            version.SetBounds(424, 26, 112, 22);

            Label body = new Label();
            body.SetBounds(24, 66, 512, 196);
            // 路径里可能有 & ，不关掉的话它会被当成“快捷键下划线”吃掉。
            body.UseMnemonic = false; status.UseMnemonic = false;
            if (uninstall)
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("会删掉程序（" + Places.Show(target) + "）和开始菜单里的快捷方式。正开着的工卡会先自己退出。");
                sb.AppendLine();
                sb.AppendLine("你的数据不会删（随手记、待办、打卡记录、录音、转出的文字、设置、语音模型），它们在：");
                foreach (string d in Places.DataDirs) sb.AppendLine("    " + Places.Show(d));
                sb.Append("以后重新安装，工卡会接着用这些数据。");
                body.Text = sb.ToString();
            }
            else
            {
                body.Text = "安装位置：" + Places.Show(target) + "\r\n"
                    + "在你自己的用户文件夹里，不需要管理员权限。\r\n\r\n"
                    + "以前装过的话：正开着的工卡会先自己退出（正在录音会停下，已录的部分都保存），再换成这个版本。"
                    + "你的数据（随手记、待办、打卡记录、录音、设置）不会动。\r\n\r\n"
                    + "装好后在开始菜单里找“TaskDeck 工卡”。要卸载，到“设置 → 应用”里找它。";
            }

            bar.SetBounds(24, 272, 512, 14);
            bar.Minimum = 0; bar.Maximum = 100;
            status.SetBounds(24, 292, 512, 72);
            status.ForeColor = Color.FromArgb(70, 70, 70);

            Label license = new Label();
            license.Text = "© 2026 " + Places.Publisher + "　AGPL-3.0 许可（全文见安装位置的 LICENSE.txt）";
            license.ForeColor = Color.Gray; license.Font = new Font("Microsoft YaHei UI", 8f);
            license.SetBounds(24, 370, 512, 18);

            go.Text = uninstall ? "卸载" : "安装";
            go.SetBounds(336, 396, 96, 30);
            go.Click += delegate { OnGo(); };
            close.Text = uninstall ? "取消" : "关闭";
            close.SetBounds(440, 396, 96, 30);
            close.Click += delegate { Close(); };
            AcceptButton = go;

            Controls.AddRange(new Control[] { title, version, body, bar, status, license, go, close });
            // 上面的位置都是按 96 DPI 写的。控件全放好以后再声明这一点，窗口才会按屏幕的缩放比例把它们一起放大。
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            ResumeLayout(false);
            PerformLayout();
        }

        // 画成图的时候窗口不抢焦点（不打断正在用电脑的人）。
        protected override bool ShowWithoutActivation { get { return options.Screenshot != null; } }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (busy) e.Cancel = true;   // 换文件换到一半不许关
            base.OnFormClosing(e);
        }

        void OnGo()
        {
            if (done)
            {
                // 安装完成后这个按钮是“打开工卡”。
                if (Places.TestMode) Logger.Write("测试模式：不打开工卡。");
                else { try { Process.Start(Path.Combine(target, "TaskDeck.exe")); } catch (Exception e) { MessageBox.Show(this, "没能打开工卡：" + e.Message, Text); return; } }
                Close();
                return;
            }
            busy = true; go.Enabled = false; close.Enabled = false; status.Text = "";
            Engine engine = new Engine();
            engine.Say = delegate(string s) { Logger.Write(s); Post(delegate { status.Text = s; }); };
            engine.Progress = delegate(int p) { Post(delegate { bar.Value = Math.Max(0, Math.Min(100, p)); }); };
            // 建快捷方式用的是单线程套间的 COM 接口，所以干活的线程设成 STA。
            Thread worker = new Thread(delegate()
            {
                SetupError error = null;
                try { if (uninstall) engine.Uninstall(target, options.Dir != null); else engine.Install(target, options.Dir != null); }
                catch (SetupError e) { error = e; }
                catch (Exception e) { error = new SetupError(1, (uninstall ? "卸载没做完：" : "没装成：") + e.Message); }
                Post(delegate { Finish(engine, error); });
            });
            worker.SetApartmentState(ApartmentState.STA);
            worker.IsBackground = true;
            worker.Start();
        }

        void Post(Action action)
        {
            try { if (IsHandleCreated) BeginInvoke(action); } catch { }
        }

        void Finish(Engine engine, SetupError error)
        {
            busy = false; close.Enabled = true;
            if (error != null)
            {
                Logger.Write(error.Message);
                ExitCode = error.Code; bar.Value = 0;
                status.ForeColor = Color.FromArgb(176, 0, 32); status.Text = error.Message;
                go.Text = "再试一次"; go.Enabled = true;
                return;
            }
            ExitCode = 0;
            ShowDone(engine.Warnings);
        }

        void ShowDone(List<string> warnings)
        {
            done = true; bar.Value = 100; close.Text = "关闭"; close.Enabled = true;
            status.ForeColor = Color.FromArgb(70, 70, 70);
            string extra = warnings.Count > 0 ? "\r\n" + string.Join("\r\n", warnings.ToArray()) : "";
            if (uninstall)
            {
                status.Text = "卸载完成，数据留着。想连数据一起删，可以自己删上面那两个文件夹（删了找不回来，加了密码的随手记也会一起删掉）。" + extra;
                go.Visible = false; AcceptButton = close;
            }
            else
            {
                status.Text = "装好了。第一次打开会先让你做几步设置。" + extra;
                go.Text = "打开工卡"; go.Enabled = true;
            }
        }

        // 自检用：不安装，只把窗口画成一张图。
        public void Shoot(string png, string state)
        {
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-32000, -32000);
            ShowInTaskbar = false;
            Show();
            if (state == "done") ShowDone(new List<string>());
            Application.DoEvents();
            using (Bitmap bmp = new Bitmap(Width, Height))
            {
                DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(png)));
                bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            }
            Close();
        }
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Options o = Options.Parse(args);
            if (!Engine.HasPayload) o.Uninstall = true;   // 装在程序文件夹里的那份没有 payload，只会卸载
            Logger.Open(o.Log);
            try
            {
                string refuse = Places.Init();
                if (refuse != null) return Fail(o, refuse, 1);

                string exePath = Assembly.GetExecutingAssembly().Location;
                string exeDir = Path.GetDirectoryName(exePath);
                string target;
                if (o.Dir != null) target = o.Dir;
                else if (o.Uninstall && File.Exists(Path.Combine(exeDir, "TaskDeck.exe"))) target = exeDir;
                else if (o.Uninstall) target = Places.InstalledLocation() ?? Places.RealDefaultTarget;
                else target = Places.RealDefaultTarget;
                try { target = Path.GetFullPath(target).TrimEnd('\\'); }
                catch (Exception e) { return Fail(o, "安装位置不是有效的路径：" + e.Message, 1); }

                // 卸载器自己就在要删的文件夹里：Windows 不许删正在运行的程序，所以复制一份到临时文件夹，由那一份来删。
                if (o.Uninstall && !o.FromTemp && o.Screenshot == null && Places.IsUnder(exePath, target))
                {
                    string copy = Path.Combine(Path.GetTempPath(), "TaskDeck-Uninstall-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
                    File.Copy(exePath, copy, true);
                    string a = "/uninstall /from-temp /wait-pid=" + Process.GetCurrentProcess().Id + " \"/D=" + target + "\"" + (o.Silent ? " /S" : "") + (o.Log != null ? " \"/LOG=" + o.Log + "\"" : "");
                    Logger.Close();
                    ProcessStartInfo info = new ProcessStartInfo(copy, a);
                    info.UseShellExecute = false; info.WorkingDirectory = Path.GetTempPath();
                    Process.Start(info);
                    return 0;
                }
                if (o.WaitPid > 0) { try { Process.GetProcessById(o.WaitPid).WaitForExit(10000); } catch { } }
                if (o.FromTemp) o.Dir = target;   // 这是原来那份替我们确认过的位置

                if (o.Silent)
                {
                    Engine engine = new Engine();
                    engine.Say = Logger.Write;
                    try { if (o.Uninstall) engine.Uninstall(target, o.Dir != null); else engine.Install(target, o.Dir != null); }
                    catch (SetupError e) { Logger.Write(e.Message); return e.Code; }
                    catch (Exception e) { Logger.Write((o.Uninstall ? "卸载没做完：" : "没装成：") + e.Message); return 1; }
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                SetupForm form = new SetupForm(o, target);
                if (o.Screenshot != null) { form.Shoot(o.Screenshot, o.ShotState); return 0; }
                Application.Run(form);
                return form.ExitCode;
            }
            finally
            {
                Logger.Close();
                if (o.FromTemp) DeleteSelfLater();
            }
        }

        static int Fail(Options o, string message, int code)
        {
            Logger.Write(message);
            if (!o.Silent && o.Screenshot == null) MessageBox.Show(message, Places.AppName);
            return code;
        }

        // 临时文件夹里的那份卸载器用完删掉自己：正在运行删不了，交给一个隐藏的 cmd 等两秒再删。
        static void DeleteSelfLater()
        {
            try
            {
                string me = Assembly.GetExecutingAssembly().Location;
                if (!Places.IsUnder(me, Path.GetTempPath())) return;
                ProcessStartInfo info = new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & del /f /q \"" + me + "\"");
                info.UseShellExecute = false; info.CreateNoWindow = true; info.WorkingDirectory = Path.GetTempPath();
                Process.Start(info);
            }
            catch { }
        }
    }
}
