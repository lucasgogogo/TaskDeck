namespace TaskDeck;

// 录音回顾在后台跑（照苹果版 runRecap）：工卡开着时每 5 分钟看一次有没有新录完的小时，打开后 45 秒先看一次。
// 转文字、每小时总结、会议纪要、每日总结都在 Recap.Run 里一口气做完；这里只管什么时候跑、跑完刷新工卡，和下载转文字工具的菜单。
sealed partial class DeckForm
{
    readonly System.Windows.Forms.Timer recapTimer = new() { Interval = 300_000 };
    readonly System.Windows.Forms.Timer recapFirst = new() { Interval = 45_000 };
    bool recapRunning, askedDownload, downloading;
    volatile string downloadStatus = "";
    CancellationTokenSource? downloadCancel;

    Recap.Options RecapOptions()
    {
        var options = Recap.OptionsFor(config);
        var rec = recorder;
        options.RecordingNow = () => rec.IsRecording ? rec.CurrentFile : null;   // 正在录的那个文件不碰
        return options;
    }

    void StartRecapPipeline()
    {
        recapTimer.Tick += (_, _) => RunRecap();
        recapTimer.Start();
        recapFirst.Tick += (_, _) => { recapFirst.Stop(); RunRecap(); };
        recapFirst.Start();
        FormClosed += (_, _) => { downloadCancel?.Cancel(); recapTimer.Stop(); recapFirst.Stop(); };
    }

    // 安全地回到界面线程：窗口已经关了就不做。
    void OnUi(Action action)
    {
        try { if (!IsDisposed && IsHandleCreated) BeginInvoke(action); } catch (InvalidOperationException) { }
    }

    // 接了现成状态文件的电脑不自己整理（那份数据是别的电脑导出的）。同一时间只跑一遍。
    void RunRecap()
    {
        if (Snapshot.UsesStatusFile(config) || recapRunning || !IsHandleCreated) return;
        var options = RecapOptions();
        MaybeAskDownload(options);
        recapRunning = true;
        _ = Task.Run(() =>
        {
            try { return Recap.Run(options); }
            catch (Exception ex) { return (0, new List<string> { "整理录音时出错：" + ex.Message }); }
        }).ContinueWith(t => OnUi(() =>
        {
            recapRunning = false;
            if (t.Result.Item1 > 0 || t.Result.Item2.Count > 0) Push(true);
        }));
    }

    // 有录完的小时等着转文字、本机还没有转文字的程序：每次打开工卡问一次要不要下载（菜单里随时可以再下）。
    void MaybeAskDownload(Recap.Options options)
    {
        if (askedDownload || downloading || Whisper.Ready || Paths.IsTestDir) return;
        if (Recap.WaitingHours(options) == 0) return;
        askedDownload = true;
        OnUi(() => AskDownload(first: true));
    }

    void AskDownload(bool first)
    {
        if (downloading) { Notice.Show("正在下载，下好了会提示。" + downloadStatus); return; }
        if (Whisper.Ready) { Notice.Show("转文字的程序和模型已经准备好了。"); return; }
        var text = (first ? "有录音在等着转文字，但这台电脑上还没有转文字的程序和模型。\n\n" : "") +
                   "要下载吗？\n· whisper.cpp 程序（从官方 GitHub 发布页，几十 MB）\n· 语音模型 large-v3-turbo（从官方 Hugging Face 仓库，约 1.6GB）\n\n" +
                   $"下载到 {Whisper.Folder}。下好以后转文字都在这台电脑上做，录音不上传。";
        if (Notice.Show(text, "TaskDeck", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        downloading = true;
        downloadStatus = "正在准备下载…";
        downloadCancel = new CancellationTokenSource();
        tray.ShowBalloonTip(4000, "TaskDeck", "开始下载转文字的程序和模型，在后台进行。右键 → 转文字和总结 里能看到进度。", ToolTipIcon.Info);
        var cancel = downloadCancel.Token;
        _ = Task.Run(() => Whisper.DownloadAsync(p => downloadStatus = p, cancel))
            .ContinueWith(t => OnUi(() =>
            {
                downloading = false;
                var problem = t.IsFaulted ? t.Exception?.GetBaseException().Message : t.Result;
                downloadStatus = problem ?? "";
                if (problem == null) { tray.ShowBalloonTip(4000, "TaskDeck", "转文字的程序和模型准备好了，开始转录音。", ToolTipIcon.Info); RunRecap(); }
                else if (problem != "下载取消了。") Notice.Show(problem);
            }));
    }

    // 菜单：转文字和总结 ▸ 下载转文字模型…、取消下载、每小时总结（开/关，只在设置里还没选 AI 时出现）、现在整理一遍、状态。
    void AddRecapMenu(int at)
    {
        var root = new ToolStripMenuItem("转文字和总结");
        var download = new ToolStripMenuItem("下载转文字模型（约 1.6GB）…");
        download.Click += (_, _) => AskDownload(first: false);
        var cancel = new ToolStripMenuItem("取消下载");
        cancel.Click += (_, _) => downloadCancel?.Cancel();
        var summary = new ToolStripMenuItem("每小时总结（转出的文字会交给 Claude）");
        summary.Click += (_, _) => ToggleSummary();
        var now = new ToolStripMenuItem("现在整理一遍");
        now.Click += (_, _) => RunRecap();
        var status = new ToolStripMenuItem("") { Enabled = false };
        root.DropDownItems.AddRange(new ToolStripItem[] { download, cancel, summary, now, new ToolStripSeparator(), status });
        menu.Items.Insert(at, root);
        menu.Opening += (_, _) =>
        {
            // 设置里选了 AI 的，总结就交给那一家（和苹果版一样，没有单独的开关）；还没选的，留着旧版的开关。
            bool chosen = Ai.Engine(config.AiEngine) != null;
            summary.Visible = !chosen;
            summary.Checked = Summaries.Enabled(config);
            download.Enabled = !Whisper.Ready && !downloading;
            cancel.Visible = downloading;
            var engine = Ai.Engine(Recap.EngineFor(config));
            status.Text = downloading ? downloadStatus : Whisper.Ready ? "转文字：已准备好" : "转文字：还没下载程序和模型";
            status.Text += engine == null ? "；总结：还没选 AI" : Ai.Locate(engine) == null ? $"；总结：没找到 {engine.Tool} 命令" : $"；总结：交给 {engine.Name}";
            // 上次整理的情况（recap\health.json）：有没写成的，把原因写出来。
            if (!downloading && Recap.Health() is { } health && (string?)health["status"] == "failed" && (string?)health["detail"] is { Length: > 0 } detail)
                status.Text += "；" + (detail.Length > 120 ? detail[..120] + "…" : detail);
        };
    }

    void ToggleSummary()
    {
        bool turnOn = !Summaries.Enabled(config);
        if (turnOn && Notice.Show("打开以后，每小时录音转出来的文字，会交给这台电脑上的 claude 命令写总结，文字会发给 Anthropic。\n已经转出、还没总结的文字也会补上总结。录音本身不上传。\n\n要打开吗？", "TaskDeck", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        var (oldOn, oldAt) = (config.SummaryEnabled, config.SummaryEnabledAt);
        config.SummaryEnabled = turnOn ? true : null;
        config.SummaryEnabledAt = turnOn ? DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture) : null;
        try { config.Save(); }
        catch (Exception ex) { (config.SummaryEnabled, config.SummaryEnabledAt) = (oldOn, oldAt); Notice.Show("没有存进去：" + ex.Message); return; }
        if (turnOn) RunRecap();
    }
}
