using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json.Nodes;

namespace TaskDeck;

// 本机转文字（REQ-17）：whisper.cpp + large-v3-turbo 模型。
// 程序和模型放在 %LOCALAPPDATA%\TaskDeck\whisper\（测试时在临时数据文件夹里），只在用户点了确认以后才下载。
static class Whisper
{
    public const string ModelName = "ggml-large-v3-turbo.bin";
    const string ModelUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo.bin";
    const string ReleasesApi = "https://api.github.com/repos/ggml-org/whisper.cpp/releases?per_page=20";
    static readonly System.Text.RegularExpressions.Regex CudaName = new(@"^whisper-(?:cublas-(?<v>[\d.]+)-bin-x64|bin-win-cuda-(?<v>[\d.]+)-x64)\.zip$");
    public const long ModelBytesAbout = 1_620_000_000;

    public static string Folder => Paths.IsTestDir ? Path.Combine(Paths.SupportDir, "whisper") : Path.Combine(Paths.RealLocalDir, "whisper");
    public static string ModelFile => Path.Combine(Folder, "models", ModelName);
    // 人声检测（VAD）小模型，约 0.9MB，和大模型同一个官方来源。没有也能转，只是安静的时段可能出假字。
    public const string VadName = "ggml-silero-v5.1.2.bin";
    const string VadUrl = "https://huggingface.co/ggml-org/whisper-vad/resolve/main/ggml-silero-v5.1.2.bin";
    public static string VadFile => Path.Combine(Folder, "models", VadName);

    // 测试时 TASKDECK_WHISPER 换成一个假的程序（在门禁名单里，必须带临时数据文件夹）。
    public static string? Exe()
    {
        var custom = Environment.GetEnvironmentVariable("TASKDECK_WHISPER");
        if (!string.IsNullOrWhiteSpace(custom)) return File.Exists(custom) ? custom : null;
        var bin = Path.Combine(Folder, "bin");
        if (!Directory.Exists(bin)) return null;
        return Directory.EnumerateFiles(bin, "whisper-cli.exe", SearchOption.AllDirectories).FirstOrDefault();
    }

    // 用哪个模型：先用默认的 large-v3-turbo；自己放了别的 ggml-*.bin（比如小一点的）也能用（照苹果版）。人声检测的小模型不算。
    public static string? Model()
    {
        if (File.Exists(ModelFile)) return ModelFile;
        try
        {
            var folder = Path.Combine(Folder, "models");
            if (!Directory.Exists(folder)) return null;
            return Directory.GetFiles(folder, "ggml-*.bin").Where(f => !Path.GetFileName(f).Contains("silero", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault();
        }
        catch { return null; }
    }

    public static bool Ready => Exe() != null && (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TASKDECK_WHISPER")) || Model() != null);

    // 有 NVIDIA 显卡就下 CUDA 版（能用显卡），否则下普通版。
    static bool HasNvidia()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (key == null) return false;
            foreach (var name in key.GetSubKeyNames())
            {
                try { using var sub = key.OpenSubKey(name); if ((sub?.GetValue("DriverDesc") as string)?.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) == true) return true; } catch { }
            }
        }
        catch { }
        return false;
    }

    // 下载 whisper 程序和模型。只在用户点了确认以后调用。progress 报告给人看的进度文字。
    public static async Task<string?> DownloadAsync(Action<string> progress, CancellationToken cancel)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromHours(3) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("TaskDeck-Windows");
        try
        {
            if (Exe() == null)
            {
                progress("正在找 whisper 的下载地址…");
                // 官方仓库的“latest”（如 v1.9.5）可能一个包都没有，程序放在 b5907 这种编号版里。
                // 所以看最近 20 个发布，取第一个带 Windows x64 包的。
                var releases = JsonNode.Parse(await http.GetStringAsync(ReleasesApi, cancel)) as JsonArray ?? new JsonArray();
                var release = releases.OfType<JsonObject>().FirstOrDefault(r => r["draft"]?.GetValue<bool>() != true &&
                    (r["assets"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Any(a => (string?)a["name"] == "whisper-bin-x64.zip"));
                var assets = (release?["assets"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                    .Select(a => (Name: (string?)a["name"] ?? "", Url: (string?)a["browser_download_url"] ?? "")).ToList();
                // 只认官方仓库发布页里的 Windows x64 包。显卡版旧名 whisper-cublas-12.4.0-bin-x64.zip，新名 whisper-bin-win-cuda-12.4.0-x64.zip。
                bool gpu = HasNvidia();
                var pick = gpu ? assets.Select(a => (a, M: CudaName.Match(a.Name))).Where(x => x.M.Success && Version.TryParse(x.M.Groups["v"].Value, out _))
                    .OrderByDescending(x => Version.Parse(x.M.Groups["v"].Value)).Select(x => x.a).FirstOrDefault() : default;   // 有几个 CUDA 版时取版本最新的
                if (string.IsNullOrEmpty(pick.Url)) pick = assets.FirstOrDefault(a => a.Name == "whisper-bin-x64.zip");
                if (string.IsNullOrEmpty(pick.Url) || !pick.Url.StartsWith("https://github.com/ggml-org/whisper.cpp/releases/download/")) return "没找到 whisper 的 Windows 版下载地址，没有下载。";
                var zip = Path.Combine(Folder, pick.Name + ".part");
                await FetchAsync(http, pick.Url, zip, $"whisper 程序（{pick.Name}）", progress, cancel);
                // 先解压到临时文件夹，完整了再换上去：解压到一半失败不会留下缺文件的半套程序。
                var bin = Path.Combine(Folder, "bin");
                var staging = bin + ".tmp";
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
                try { ZipFile.ExtractToDirectory(zip, staging); }
                catch { if (Directory.Exists(staging)) Directory.Delete(staging, true); File.Delete(zip); throw; }
                if (Directory.Exists(bin)) Directory.Delete(bin, true);
                Directory.Move(staging, bin);
                File.Delete(zip);
                if (Exe() == null) return "下载的 whisper 包里没有 whisper-cli.exe，没法转文字。";
            }
            if (!File.Exists(ModelFile))
            {
                var part = ModelFile + ".part";
                var expected = await FetchAsync(http, ModelUrl, part, "语音模型（约 1.6GB）", progress, cancel);
                var got = new FileInfo(part).Length;
                if (got < 1_000_000_000 || (expected > 0 && got != expected)) { File.Delete(part); return "模型没下完整，没有用。可以再下一次。"; }
                File.Move(part, ModelFile, true);
            }
            if (!File.Exists(VadFile))
            {
                var part = VadFile + ".part";
                var expected = await FetchAsync(http, VadUrl, part, "人声检测模型（约 1MB）", progress, cancel);
                var got = new FileInfo(part).Length;
                if (got < 100_000 || (expected > 0 && got != expected)) { File.Delete(part); return "人声检测模型没下完整，没有用。可以再下一次。"; }
                File.Move(part, VadFile, true);
            }
            progress("转文字的程序和模型都准备好了。");
            return null;
        }
        catch (OperationCanceledException) { return "下载取消了。"; }
        catch (Exception ex) { return "下载没成功：" + ex.Message; }
    }

    // 返回服务器说的文件大小（不知道就是 -1），调用方拿它核对下完整没有。
    static async Task<long> FetchAsync(HttpClient http, string url, string target, string what, Action<string> progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        long total = response.Content.Headers.ContentLength ?? -1, done = 0, lastReport = 0;
        await using var input = await response.Content.ReadAsStreamAsync(cancel);
        await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        var buffer = new byte[1 << 20];
        int n;
        while ((n = await input.ReadAsync(buffer, cancel)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, n), cancel);
            done += n;
            if (done - lastReport > 50_000_000 || done == total)
            {
                lastReport = done;
                progress(total > 0 ? $"正在下载{what}：{done * 100 / total}%" : $"正在下载{what}：{done / 1_000_000} MB");
            }
        }
        return total;
    }

    // 转一段已经筛过人声的录音（见 Recap.KeepSpeech），返回退出码和带时刻的识别结果，每行是
    // “[00:01:02.300 --> 00:01:05.000]  文字”（和苹果版读到的一样）。退出码 0 是成功，-1 是超时，-2 是程序起不来。
    // 参数照苹果版：-l 语言、-mc 0（不带上文，防止同一句反复重复）、-np（不打印过程）。
    // Windows 上让它把结果写成 .srt 文件再读（文件一定是 UTF-8；从屏幕输出读，中文可能被控制台的编码改坏），没有文件才读屏幕输出。
    // 先用显卡，不行再用处理器。
    public static (int Code, string Output) Timed(string wav, string language)
    {
        var exe = Exe();
        if (exe == null) return (-2, "");
        var output = Path.ChangeExtension(wav, null);   // whisper 会加上 .srt
        // 下的是 CUDA 版才有“先显卡、不行再处理器”；普通版只跑一次。超时了不再重跑（再跑一遍也是超时）。
        bool cuda = Directory.Exists(Path.GetDirectoryName(exe)) && Directory.EnumerateFiles(Path.GetDirectoryName(exe)!, "*cublas*").Any();
        int code = 1;
        foreach (var gpu in cuda ? new[] { true, false } : new[] { false })
        {
            var args = new List<string> { "-m", Model() ?? ModelFile, "-l", string.IsNullOrWhiteSpace(language) ? "zh" : language, "-mc", "0", "-np",
                "-osrt", "-of", output, "-t", Math.Max(1, Environment.ProcessorCount / 2).ToString(), "-f", wav };
            if (!gpu && cuda) args.Add("-ng");
            string screen;
            // 程序被安全软件拦住、文件被锁时 Process.Start 会抛异常：当成这一次没转成，不让整条流水线卡住。
            try { (code, screen) = Run(exe, args, null, TimeSpan.FromMinutes(60), lowPriority: true); }
            catch { return (-2, ""); }
            if (code == -1) return (-1, "");
            if (code != 0) continue;
            try { if (File.Exists(output + ".srt")) return (0, SrtToTimed(File.ReadAllText(output + ".srt"))); } catch { }
            return (0, screen);
        }
        return (code == 0 ? 1 : code, "");
    }

    // .srt 的一块是：序号、一行“00:01:02,300 --> 00:01:05,000”、一行或几行文字、空行。
    static string SrtToTimed(string srt)
    {
        var lines = new List<string>();
        string? stamp = null;
        var text = new List<string>();
        void Flush() { if (stamp != null && text.Count > 0) lines.Add($"[{stamp}]  {string.Join(" ", text)}"); stamp = null; text.Clear(); }
        foreach (var raw in srt.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim().TrimStart('﻿');
            var m = System.Text.RegularExpressions.Regex.Match(line, @"^(\d+:\d{2}:\d{2})[,.](\d+) --> (\d+:\d{2}:\d{2})[,.](\d+)");
            if (m.Success) { Flush(); stamp = $"{m.Groups[1].Value}.{m.Groups[2].Value} --> {m.Groups[3].Value}.{m.Groups[4].Value}"; }
            else if (line.Length == 0) Flush();
            else if (stamp != null) text.Add(line);
        }
        Flush();
        return string.Join("\n", lines);
    }

    // 运行一个命令行程序，返回退出码和标准输出（超时返回 -1）。stdin 可以是 null。不弹黑窗口。总时间不超过 timeout（包括写标准输入）。
    public static (int Code, string Output) Run(string exe, IEnumerable<string> args, string? stdin, TimeSpan timeout, string? workingDirectory = null, bool lowPriority = false)
    {
        var (code, output, _) = RunFull(exe, args, stdin, timeout, workingDirectory, lowPriority);
        return (code, output);
    }

    // 同上，另外给出标准错误（判断 claude 有没有登录时两边都要看）。
    public static (int Code, string Output, string Error) RunFull(string exe, IEnumerable<string> args, string? stdin, TimeSpan timeout, string? workingDirectory = null, bool lowPriority = false)
    {
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = stdin != null,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8,
            WorkingDirectory = workingDirectory ?? Path.GetTempPath(),
        };
        if (stdin != null) info.StandardInputEncoding = new System.Text.UTF8Encoding(false);
        foreach (var a in args) info.ArgumentList.Add(a);
        using var p = Process.Start(info)!;
        if (lowPriority) try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }   // 转文字很久，别抢前台的处理器
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        // 标准输入在后台写：对方不读时，写入不会把整个超时卡住。
        var feed = stdin == null ? Task.CompletedTask : Task.Run(() => { try { p.StandardInput.Write(stdin); p.StandardInput.Close(); } catch { } });
        if (!p.WaitForExit((int)timeout.TotalMilliseconds)) { try { p.Kill(true); } catch { } return (-1, "", ""); }
        // 等输出读完，最多再等 10 秒（有孙进程拿着输出管道时不一直等）。
        Task.WaitAll(new[] { stdout, stderr, feed }, TimeSpan.FromSeconds(10));
        return (p.ExitCode, stdout.IsCompletedSuccessfully ? stdout.Result : "", stderr.IsCompletedSuccessfully ? stderr.Result : "");
    }
}
