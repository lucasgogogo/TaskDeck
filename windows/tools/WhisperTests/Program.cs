using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using TaskDeck;

// 离线回归：只使用新建的临时文件夹。可传一个已经下载过的默认模型作为只读数据源。
Environment.SetEnvironmentVariable("TASKDECK_WHISPER", null);
var root = Paths.SupportDir;
try
{
    const string url = "https://example.invalid/model";
    var bytes = new byte[900000];
    new Random(1).NextBytes(bytes);
    string part = Path.Combine(root, "test.part"), digest = Convert.ToHexString(SHA256.HashData(bytes));
    const int start = 54231;
    var prefix = bytes[..start];
    async Task Fetch(Func<HttpRequestMessage, HttpResponseMessage> reply)
    {
        using var http = new HttpClient(new Fake(reply));
        await WhisperTransfer.ReceiveAsync(http, url, part, bytes.Length, digest, "测试", _ => { }, default);
    }
    HttpResponseMessage Tail(int offset) => new(HttpStatusCode.PartialContent)
    {
        Content = new ByteArrayContent(bytes[start..])
        {
            Headers = { ContentRange = new ContentRangeHeaderValue(offset, bytes.Length - 1, bytes.Length) }
        }
    };
    File.WriteAllBytes(part, prefix);
    await Fetch(r => { Check(Offset(r) == start, "按已保存字节数续传"); return Tail(start); });
    Check(File.ReadAllBytes(part).SequenceEqual(bytes), "分段下载内容一致");
    await Fetch(_ => throw new Exception("完整临时文件不应联网"));
    File.WriteAllBytes(part, new byte[start]);
    await Fetch(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
    Check(File.ReadAllBytes(part).SequenceEqual(bytes), "服务器忽略续传时可覆盖损坏的前缀");
    File.WriteAllBytes(part, prefix);
    await Fetch(r => Offset(r) == start ? new(HttpStatusCode.RequestedRangeNotSatisfiable)
                                        : new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
    Check(File.ReadAllBytes(part).SequenceEqual(bytes), "416 后安全重试");
    File.WriteAllBytes(part, prefix);
    try { await Fetch(_ => Tail(start - 1)); throw new Exception("未拒绝错误偏移"); }
    catch (InvalidDataException) { Check(File.ReadAllBytes(part).SequenceEqual(prefix), "错误偏移保留原文件"); }
    try { await Fetch(_ => new(HttpStatusCode.ServiceUnavailable)); throw new Exception("未拒绝错误响应"); }
    catch (HttpRequestException) { Check(File.ReadAllBytes(part).SequenceEqual(prefix), "断网保留原文件"); }
    File.WriteAllBytes(part, new byte[bytes.Length]);
    try { await Fetch(_ => throw new Exception("不应联网")); throw new Exception("未拒绝损坏文件"); }
    catch (InvalidDataException) { Check(!File.Exists(part), "长度正确但校验失败的临时文件不会被安装"); }

    var exe = Path.Combine(Whisper.Folder, "bin", "whisper-cli.exe");
    Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
    Directory.CreateDirectory(Path.GetDirectoryName(Whisper.ModelFile)!);
    File.WriteAllBytes(exe, []);
    File.WriteAllBytes(Whisper.ModelFile, prefix);
    Check(Whisper.Exe() == null && Whisper.Model() == null, "排除空程序和截断模型");
    File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), exe, true); // 仅用于校验 PE 格式，不执行
    Check(Whisper.Exe() != null, "能识别完整的 x64 程序");
    string pending = Path.Combine(Whisper.Folder, "download.pending");
    File.WriteAllText(pending, Whisper.ModelName);
    using (var isolated = new WhisperDownload(new HttpClient(new Fake(_ => throw new Exception("禁止联网")))))
    {
        isolated.Open(allowNetwork: false);
        Check(!isolated.State.Busy && File.Exists(pending), "自检目录即使有标记也不联网");
    }
    File.Delete(pending);
    using (var paused = new WhisperDownload(new HttpClient(new Fake(_ => new(HttpStatusCode.ServiceUnavailable)))))
    {
        paused.Open();
        Check(!paused.State.Busy, "新用户未点下载不联网");
        paused.Start();
        paused.Pause();
        Check(!File.Exists(pending), "暂停后立即退出不恢复联网");
    }

    if (args.Length > 0)
    {
        var source = Path.GetFullPath(args[0]);
        Check(new FileInfo(source).Length == Whisper.ModelBytes, "本机只读测试样本大小匹配");
        var requests = new List<long>();
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        WhisperDownload Window() => new(new HttpClient(new Fake(r =>
        {
            long from = Offset(r);
            requests.Add(from);
            var data = new Sample(source, blocked) { Position = from };
            var content = new StreamContent(data);
            content.Headers.ContentLength = data.Length - from;
            if (from > 0) content.Headers.ContentRange = new ContentRangeHeaderValue(from, data.Length - 1, data.Length);
            return new(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = content };
        })));
        using (var first = Window().Open())
        {
            first.Start();
            first.Start();
            await blocked.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Check(requests.Count == 1 && first.State.Busy, "两个入口同时点击只启动一次");
        }
        long saved = Whisper.SavedBytes;
        Check(File.Exists(pending) && saved * 100 / Whisper.ModelBytes == 6, "下载到 6% 退出保留进度");
        using (var next = Window().Open())
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            while (next.State.Busy) await Task.Delay(100, timeout.Token);
            Check(next.State.Problem == "" && requests.SequenceEqual(new[] { 0L, saved }), "重开自动从第一个缺失字节继续 " + next.State.Problem);
            Check(Whisper.Ready && !File.Exists(pending) && !File.Exists(Whisper.ModelPart), "下载校验并改名，清理标记");
        }
        using (var last = Window().Open())
            Check(!last.State.Busy && requests.Count == 2 && Whisper.Ready, "再开一次无下载");
    }
    Console.WriteLine("PASS");
}
finally
{
    if (Directory.GetParent(root)?.FullName == Path.TrimEndingDirectorySeparator(Path.GetTempPath()) &&
        Path.GetFileName(root).StartsWith("TaskDeck-Whisper-")) Directory.Delete(root, true);
}

static void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label);
    Console.WriteLine("通过 " + label);
}
static long Offset(HttpRequestMessage r) => r.Headers.Range?.Ranges.Single().From ?? 0;

sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken cancel) =>
        Task.FromResult(respond(r));
}

sealed class Sample(string path, TaskCompletionSource blocked) : FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
{
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
    {
        if (Position * 100 / Length >= 6 && blocked.TrySetResult()) await Task.Delay(Timeout.Infinite, cancel);
        return await base.ReadAsync(buffer, cancel);
    }
}

static class Paths
{
    public static bool IsTestDir => true;
    public static string RealLocalDir => throw new Exception("禁止访问真实文件夹");
    public static string SupportDir { get; } = Directory.CreateTempSubdirectory("TaskDeck-Whisper-").FullName;
}
