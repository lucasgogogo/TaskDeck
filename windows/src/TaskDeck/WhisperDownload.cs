namespace TaskDeck;

// 整个工卡（包括首次设置、设置窗口、托盘菜单）只持有一个下载。关设置窗口不取消下载。
// 只有用户点过下载、但工卡退出时还没完成，才保留继续下载的授权。失败或主动暂停后由用户重试。
sealed class WhisperDownload : IDisposable
{
    public static readonly WhisperDownload Current = new(new HttpClient { Timeout = Timeout.InfiniteTimeSpan });
    readonly HttpClient http;
    readonly object sync = new();
    static string Pending => Path.Combine(Whisper.Folder, "download.pending");
    CancellationTokenSource? stop;
    Task? worker;
    bool exiting, paused;

    public sealed record Status(bool Busy = false, string Progress = "", string Problem = "");
    volatile Status status = new();
    public Status State => status;
    public event Action? Changed;
    public event Action? Finished;

    internal WhisperDownload(HttpClient client)
    {
        http = client;
        http.DefaultRequestHeaders.UserAgent.ParseAdd("TaskDeck-Windows");
    }

    public WhisperDownload Open(bool allowNetwork = true)
    {
        // 旧版刚写完却还没改名的模型可以直接在本机校验。仅凭临时文件不发起联网。
        bool local = Whisper.SavedBytes == Whisper.ModelBytes && Whisper.Exe() != null;
        if (allowNetwork && CanResume()) Begin(resume: true, offline: false);
        else if (local) Begin(resume: true, offline: true);
        else if (File.Exists(Whisper.ModelFile)) _ = Task.Run(() => Whisper.Model());
        return this;
    }

    public void Start() => Begin(resume: false, offline: false);

    void Begin(bool resume, bool offline)
    {
        lock (sync)
        {
            if (status.Busy || exiting) return;
            if (!resume)
            {
                try
                {
                    Directory.CreateDirectory(Whisper.Folder);
                    File.WriteAllText(Pending, Whisper.ModelName);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    status = new(Problem: "无法保存下载进度，请检查文件夹权限和磁盘空间。");
                    Changed?.Invoke();
                    return;
                }
            }
            paused = false;
            stop = new CancellationTokenSource();
            status = new(true, "正在检查已有文件…");
            worker = Task.Run(() => RunAsync(offline, stop.Token));
        }
        Changed?.Invoke();
    }

    void Report(string message)
    {
        status = new(true, message);
        Changed?.Invoke();
    }

    static bool CanResume()
    {
        try { return File.Exists(Pending) && File.ReadAllText(Pending) == Whisper.ModelName; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    static bool ClearPending()
    {
        try { File.Delete(Pending); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 共享模式可能只禁止删除。使标记内容失效，重启时也不会联网。
            try { File.WriteAllText(Pending, "paused"); return true; }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    async Task RunAsync(bool offline, CancellationToken cancel)
    {
        string error = "";
        try
        {
            if (!Whisper.Ready) await Whisper.InstallAsync(http, Report, cancel, offline);
        }
        catch (OperationCanceledException) { error = cancel.IsCancellationRequested ? "已暂停下载。" : "连接超时，请检查网络后继续。"; }
        catch (HttpRequestException ex) { error = ex.StatusCode is { } code ? $"下载服务器返回 {(int)code}，请稍后重试。" : "下载连接中断，请检查网络后继续。"; }
        catch (Exception ex) { error = "下载没成功：" + ex.Message; }
        lock (sync)
        {
            if ((!exiting || paused || error == "") && !ClearPending() && error != "")
                error += " 无法清除续传标记，重新打开工卡时可能继续下载。";
            stop?.Dispose();
            stop = null;
            status = new(Problem: error);
        }
        Changed?.Invoke();
        Finished?.Invoke();
    }

    public void Pause()
    {
        lock (sync)
        {
            if (stop == null) return;
            paused = true;
            ClearPending();
            stop.Cancel();
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            exiting = true;
            stop?.Cancel();
        }
        // 给文件流留出收尾时间。重启换皮肤时，新实例要等这次退出释放锁。
        try { worker?.Wait(1200); } catch (AggregateException) { }
        http.Dispose();
    }
}
