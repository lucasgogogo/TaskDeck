namespace TaskDeck;

// 录音的开关、菜单、工卡上的样子（照苹果版 toggleRecording / recordingChanged / pushRecordingState / openRecordings，main.swift 2397~2415）。
sealed partial class DeckForm
{
    readonly Recorder recorder = new();
    bool recorderHooked;

    void HookRecorder()
    {
        if (recorderHooked) return;
        recorderHooked = true;
        recorder.Changed += RecordingChanged;
        OnClockOut += () => { if (recorder.IsRecording) recorder.Stop(); };   // 下班时自动停录音；上班不会自动开
        FormClosed += (_, _) => recorder.Dispose();                           // 退出时把这一段收好
    }

    public void ToggleRecording()
    {
        HookRecorder();
        if (recorder.IsRecording) { recorder.Stop(); return; }
        if (recorder.Start(state.Microphone, text => BeginInvoke(() => Notice.Show(text))) is string problem) Notice.Show(problem);
    }

    // 状态变了：工卡换样子；是意外中断就弹一句说明（自检时只打印，不弹窗挡住）。
    void RecordingChanged(string? reason)
    {
        PushRec();
        if (reason == null) return;
        Diagnostics += "rec_stopped_reason ";
        lastRecReason = reason;
        if (Environment.GetEnvironmentVariable("TASKDECK_REC_SELFTEST") == null) Notice.Show(reason);
    }
    string? lastRecReason;

    void PushRec()
    {
        if (!ready || web.CoreWebView2 == null) return;
        var since = recorder.StartedAt is DateTimeOffset s ? s.ToUnixTimeMilliseconds().ToString() : "0";
        _ = web.CoreWebView2.ExecuteScriptAsync($"window.__deckRec && window.__deckRec({(recorder.IsRecording ? "true" : "false")}, {since}); true");
    }

    void OpenRecordings()
    {
        Directory.CreateDirectory(Recorder.Folder);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Recorder.Folder) { UseShellExecute = true });
    }

    // 菜单：开始录音 / 停止录音、打开录音文件夹、麦克风（选哪个）。
    void AddRecordingMenu(int at)
    {
        HookRecorder();
        var toggle = new ToolStripMenuItem("开始录音");
        toggle.Click += (_, _) => ToggleRecording();
        var folder = new ToolStripMenuItem("打开录音文件夹");
        folder.Click += (_, _) => OpenRecordings();
        var mics = new ToolStripMenuItem("麦克风");
        menu.Items.Insert(at, mics);
        menu.Items.Insert(at, folder);
        menu.Items.Insert(at, toggle);
        menu.Opening += (_, _) =>
        {
            toggle.Text = recorder.IsRecording ? "停止录音" : "开始录音";
            mics.DropDownItems.Clear();
            var list = Recorder.Microphones();
            void Add(string label, string? name)
            {
                var item = new ToolStripMenuItem(label) { Checked = state.Microphone == name || (name == null && state.Microphone != null && !list.Contains(state.Microphone)) };
                item.Click += (_, _) =>
                {
                    state.Microphone = name;
                    SaveState();
                    if (recorder.IsRecording) Notice.Show("换好了。正在录的这一段还用原来的麦克风，停了再开始就用新的。");
                };
                mics.DropDownItems.Add(item);
            }
            Add("系统默认", null);
            foreach (var name in list) Add(name, name);
        };
    }

    // 自检（门禁保证只在临时文件夹里跑）：TASKDECK_REC_SELFTEST=1 录几秒后停；=kill 开始后不停（测试脚本强行结束进程）；
    // =disconnect 模拟麦克风不再送声音，看 5 秒内是否自动停。测试会用真麦克风录几秒，文件在临时文件夹里。
    async Task RecSelfTestAsync()
    {
        var mode = Environment.GetEnvironmentVariable("TASKDECK_REC_SELFTEST");
        if (mode == null) return;
        await Task.Delay(3000);
        bool before = recorder.IsRecording;
        ToggleRecording();
        var file = recorder.CurrentFile;
        var deckShows = Str(await web.CoreWebView2.ExecuteScriptAsync("document.querySelector('.rail-bottom') && document.querySelector('.rail-bottom').hasAttribute('data-rec') ? 'rec' : 'idle'"));
        Cli.Out($"rec_started recording_before={before.ToString().ToLower()} recording={recorder.IsRecording.ToString().ToLower()} deck={deckShows} file={file}");
        if (mode == "kill") return;   // 等测试脚本来结束进程
        if (mode == "disconnect")
        {
            await Task.Delay(1500);
            recorder.SimulateStall = true;
            var t0 = DateTime.UtcNow;
            while (recorder.IsRecording && DateTime.UtcNow - t0 < TimeSpan.FromSeconds(15)) await Task.Delay(250);
            Cli.Out($"rec_disconnect stopped={(!recorder.IsRecording).ToString().ToLower()} after_s={(DateTime.UtcNow - t0).TotalSeconds:0} reason={lastRecReason}");
        }
        else
        {
            await Task.Delay(mode == "rollover" ? 5500 : 4000);
            ToggleRecording();
            var shows = Str(await web.CoreWebView2.ExecuteScriptAsync("document.querySelector('.rail-bottom') && document.querySelector('.rail-bottom').hasAttribute('data-rec') ? 'rec' : 'idle'"));
            Cli.Out($"rec_stopped recording={recorder.IsRecording.ToString().ToLower()} deck={shows}");
        }
        Close();
    }
}
