using System.Diagnostics;
using System.Security.Cryptography;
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
    // ggerganov/whisper.cpp 的 LFS 对象，更新默认模型时三个值一起更新。
    public const long ModelBytes = 1_624_555_275;
    const string ModelHash = "1FC70F774D38EB169993AC391EEA357EF47C88757EF72EE5943879B7E8E2BC69";

    public static string Folder => Paths.IsTestDir ? Path.Combine(Paths.SupportDir, "whisper") : Path.Combine(Paths.RealLocalDir, "whisper");
    public static string ModelFile => Path.Combine(Folder, "models", ModelName);
    public static string ModelPart => ModelFile + ".part";
    public static long SavedBytes
    {
        get { try { var n = new FileInfo(ModelPart).Length; return n <= ModelBytes ? n : 0; } catch { return 0; } }
    }

    // 测试时 TASKDECK_WHISPER 换成一个假的程序（在门禁名单里，必须带临时数据文件夹）。
    public static string? Exe()
    {
        var custom = Environment.GetEnvironmentVariable("TASKDECK_WHISPER");
        if (!string.IsNullOrWhiteSpace(custom)) return File.Exists(custom) ? custom : null;
        var bin = Path.Combine(Folder, "bin");
        if (!Directory.Exists(bin)) return null;
        try { return Directory.EnumerateFiles(bin, "whisper-cli.exe", SearchOption.AllDirectories).FirstOrDefault(IsProgram); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    static bool IsProgram(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
            var headers = pe.PEHeaders;
            return headers.PEHeader != null && headers.CoffHeader.Machine == System.Reflection.PortableExecutable.Machine.Amd64 &&
                headers.SectionHeaders.Length > 0 && headers.SectionHeaders.All(s => s.PointerToRawData + (long)s.SizeOfRawData <= stream.Length);
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException) { return false; }
    }

    static readonly object modelLock = new();
    static (DateTime Modified, bool Ok)? checkedModel;

    // 旧版只看文件是否存在，可能把截断的文件当成已安装。每个进程只校验一次未变动的默认模型。
    static bool DefaultReady()
    {
        lock (modelLock)
        {
            var info = new FileInfo(ModelFile);
            if (!info.Exists || info.Length != ModelBytes) return false;
            if (checkedModel is { } cached && cached.Modified == info.LastWriteTimeUtc) return cached.Ok;
            using var f = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
            var ok = Convert.ToHexString(SHA256.HashData(f)) == ModelHash;
            checkedModel = (info.LastWriteTimeUtc, ok);
            return ok;
        }
    }

    // 自备的 ggml 模型没有固定摘要，检查格式和最小体积，排除检测模型、下载指针和临时文件。
    static bool OtherModel(string path)
    {
        if (path.Equals(ModelFile, StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(path).Contains("silero", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var f = File.OpenRead(path);
            using var reader = new BinaryReader(f);
            if (f.Length < 10_000_000 || reader.ReadUInt32() != 0x67676d6c) return false;
            int vocab = reader.ReadInt32(), context = reader.ReadInt32(), audio = reader.ReadInt32();
            reader.ReadInt32(); // 音频注意力头数
            int layers = reader.ReadInt32(), textContext = reader.ReadInt32(), text = reader.ReadInt32();
            reader.ReadInt32();
            int decoder = reader.ReadInt32(), mels = reader.ReadInt32();
            if (vocab is < 50000 or > 60000 || context != 1500 || textContext != 448 ||
                audio != text || text is < 384 or > 1280 || mels is not (80 or 128) ||
                layers is < 4 or > 32 || decoder is < 2 or > 32) return false;
            // 即使每个权重只占 4 位，也至少要装得下词嵌入与编解码层。
            return f.Length >= ((long)vocab * text + (12L * layers + 16L * decoder) * text * text) / 2;
        }
        catch { return false; }
    }

    public static string? Model()
    {
        try { if (DefaultReady()) return ModelFile; } catch (IOException) { } catch (UnauthorizedAccessException) { }
        try
        {
            var folder = Path.Combine(Folder, "models");
            return Directory.Exists(folder) ? Directory.GetFiles(folder, "ggml-*.bin")
                .OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault(OtherModel) : null;
        }
        catch { return null; }
    }

    public static bool HasModel => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TASKDECK_WHISPER")) || Model() != null;
    public static bool Ready => Exe() != null && HasModel;

    public static string Revision()
    {
        static string Stamp(string? path)
        {
            try { return path == null ? "-" : new FileInfo(path).LastWriteTimeUtc.Ticks.ToString(); }
            catch { return "-"; }
        }
        return "2/" + Stamp(Exe()) + "/" + Stamp(Model());
    }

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

    public static async Task InstallAsync(HttpClient http, Action<string> progress, CancellationToken cancel, bool offline = false)
    {
        if (Exe() == null)
        {
            if (offline) return;
            progress("正在找 whisper 的下载地址…");
            // 官方仓库的“latest”（如 v1.9.5）可能一个包都没有，程序放在 b5907 这种编号版里。
            // 所以看最近 20 个发布，取第一个带 Windows x64 包的。
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            var releases = JsonNode.Parse(await http.GetStringAsync(ReleasesApi, timeout.Token)) as JsonArray ?? new JsonArray();
            var release = releases.OfType<JsonObject>().FirstOrDefault(r => r["draft"]?.GetValue<bool>() != true &&
                (r["assets"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Any(a => (string?)a["name"] == "whisper-bin-x64.zip"));
            var assets = (release?["assets"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                .Select(a => (Name: (string?)a["name"] ?? "", Url: (string?)a["browser_download_url"] ?? "",
                    Size: (long?)a["size"] ?? 0, Hash: (string?)a["digest"] ?? "")).ToList();
            // 只认官方仓库发布页里的 Windows x64 包。显卡版旧名 whisper-cublas-12.4.0-bin-x64.zip，新名 whisper-bin-win-cuda-12.4.0-x64.zip。
            bool gpu = HasNvidia();
            var pick = gpu ? assets.Select(a => (a, M: CudaName.Match(a.Name))).Where(x => x.M.Success && Version.TryParse(x.M.Groups["v"].Value, out _))
                .OrderByDescending(x => Version.Parse(x.M.Groups["v"].Value)).Select(x => x.a).FirstOrDefault() : default;   // 有几个 CUDA 版时取版本最新的
            if (string.IsNullOrEmpty(pick.Url)) pick = assets.FirstOrDefault(a => a.Name == "whisper-bin-x64.zip");
            if (string.IsNullOrEmpty(pick.Url) || !pick.Url.StartsWith("https://github.com/ggml-org/whisper.cpp/releases/download/", StringComparison.Ordinal)
                || pick.Hash.Length != 71 || !pick.Hash.StartsWith("sha256:", StringComparison.Ordinal) || !pick.Hash[7..].All(Uri.IsHexDigit))
                throw new InvalidDataException("没找到可校验的 Windows 转文字程序。");
            var zip = Path.Combine(Folder, pick.Name + "." + pick.Hash[7..19] + ".part");
            var legacy = Path.Combine(Folder, pick.Name + ".part");
            if (!File.Exists(zip) && File.Exists(legacy)) File.Move(legacy, zip);
            await WhisperTransfer.ReceiveAsync(http, pick.Url, zip, pick.Size, pick.Hash[7..], "转文字程序", progress, cancel);
            progress("正在安装转文字程序…");
            var bin = Path.Combine(Folder, "bin");
            var staging = bin + "." + Guid.NewGuid().ToString("N");
            try
            {
                ZipFile.ExtractToDirectory(zip, staging);
                if (!Directory.EnumerateFiles(staging, "whisper-cli.exe", SearchOption.AllDirectories).Any(IsProgram))
                    throw new InvalidDataException("下载的包中缺少转文字程序。");
                cancel.ThrowIfCancellationRequested();
                if (Directory.Exists(bin)) Directory.Move(bin, staging + ".old");
                Directory.Move(staging, bin);
                File.Delete(zip);
            }
            finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
        }
        if (!HasModel)
        {
            await WhisperTransfer.ReceiveAsync(http, ModelUrl, ModelPart, ModelBytes, ModelHash, "语音模型", progress, cancel, offline);
            cancel.ThrowIfCancellationRequested();
            lock (modelLock)
            {
                File.Move(ModelPart, ModelFile, true);
                checkedModel = (File.GetLastWriteTimeUtc(ModelFile), true);
            }
        }
        if (!Ready) throw new IOException("暂时无法读取转文字程序或模型，请检查文件权限。");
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
        // 部分 Windows 构建用窄字符解析命令行，中文用户名会变成问号。
        // 由系统设置工作目录，传给程序的三个路径都相对此目录。
        var work = Path.GetDirectoryName(wav)!;
        var model = Path.GetRelativePath(work, Model() ?? ModelFile);
        // 下的是 CUDA 版才有“先显卡、不行再处理器”；普通版只跑一次。超时了不再重跑（再跑一遍也是超时）。
        bool cuda = Directory.Exists(Path.GetDirectoryName(exe)) && Directory.EnumerateFiles(Path.GetDirectoryName(exe)!, "*cublas*").Any();
        int code = 1;
        foreach (var gpu in cuda ? new[] { true, false } : new[] { false })
        {
            var args = new List<string> { "-m", model, "-l", string.IsNullOrWhiteSpace(language) ? "zh" : language, "-mc", "0", "-np",
                "-osrt", "-of", Path.GetFileName(output), "-t", Math.Max(1, Environment.ProcessorCount / 2).ToString(), "-f", Path.GetFileName(wav) };
            if (!gpu && cuda) args.Add("-ng");
            string screen;
            // 程序被安全软件拦住、文件被锁时 Process.Start 会抛异常：当成这一次没转成，不让整条流水线卡住。
            try { (code, screen) = Run(exe, args, null, TimeSpan.FromMinutes(60), work, lowPriority: true); }
            catch { return (-2, ""); }
            if (code == -1) return (-1, "");
            if (code != 0) continue;
            try
            {
                if (File.Exists(output + ".srt"))
                {
                    var timed = SrtToTimed(File.ReadAllText(output + ".srt"));
                    if (!string.IsNullOrWhiteSpace(timed)) return (0, timed);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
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
