namespace TaskDeck;

// “管理任务列表”（REQ-11）：列出扫到的全部任务，打勾的显示在工卡上，去掉勾的隐藏。按“保存”才生效。
// 窗口是非模态打开的（不挡住工卡），所以按钮里要自己关窗口；按钮的 DialogResult 只在模态窗口里才会关窗口。
sealed class TaskListForm : Form
{
    readonly CheckedListBox list = new() { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false, BorderStyle = BorderStyle.None };
    readonly List<string> ids = new();
    readonly HashSet<string> previouslyHidden;
    bool keepStale = true;   // 暂时没扫到的旧隐藏编号是否保留（按“全部显示”后不保留）

    public bool Saved { get; private set; }
    public HashSet<string> Hidden { get; } = new();

    readonly Label note;

    // rescan：点“重新扫描”时调用，扫完把新列表和一句话结果交回来（reload）。
    public TaskListForm(List<(string Id, string Kind, string Name, string Detail)> tasks, IEnumerable<string> hidden,
        Action<Action<List<(string Id, string Kind, string Name, string Detail)>, string>>? rescan = null)
    {
        Text = "管理任务列表";
        StartPosition = FormStartPosition.CenterScreen;
        MinimizeBox = false; MaximizeBox = false;
        ShowInTaskbar = true;
        Font = new Font("Microsoft YaHei UI", 10f);
        // 高分屏上按缩放放大（字号会跟着放大），也可以拖大；任务名太长时横向能滚。
        ClientSize = new Size(LogicalToDeviceUnits(780), LogicalToDeviceUnits(560));
        MinimumSize = new Size(LogicalToDeviceUnits(520), LogicalToDeviceUnits(360));
        list.HorizontalScrollbar = true;
        previouslyHidden = new HashSet<string>(hidden);

        note = new Label
        {
            Dock = DockStyle.Top, Height = LogicalToDeviceUnits(64), Padding = new Padding(12, 8, 12, 0),
            Text = tasks.Count == 0 ? "还没有扫到任务，点“重新扫描”。" : "打勾的任务显示在工卡上，去掉勾的隐藏。新建或暂停了自动任务，点“重新扫描”。",
        };
        Fill(tasks, previouslyHidden);
        var panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 0) };
        panel.Controls.Add(list);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        var cancel = new Button { Text = "取消", AutoSize = true };
        var save = new Button { Text = "保存", AutoSize = true };
        var all = new Button { Text = "全部显示", AutoSize = true };
        save.Click += (_, _) => Save();
        cancel.Click += (_, _) => Close();
        all.Click += (_, _) => { for (int i = 0; i < list.Items.Count; i++) list.SetItemChecked(i, true); keepStale = false; };
        buttons.Controls.AddRange(new Control[] { cancel, save, all });
        if (rescan != null)
        {
            var again = new Button { Text = "重新扫描", AutoSize = true };
            again.Click += (_, _) =>
            {
                again.Enabled = false;
                note.Text = "正在重新扫描本机的自动任务…";
                // 扫描期间改过的勾保留：按当前没打勾的算隐藏。
                var unchecked_ = new HashSet<string>(previouslyHidden.Where(id => !ids.Contains(id)));
                for (int i = 0; i < ids.Count; i++) if (!list.GetItemChecked(i)) unchecked_.Add(ids[i]);
                rescan((fresh, text) =>
                {
                    if (IsDisposed) return;
                    var keep = new HashSet<string>(unchecked_);
                    for (int i = 0; i < ids.Count; i++) if (!list.GetItemChecked(i)) keep.Add(ids[i]);
                    Fill(fresh, keep);
                    note.Text = text + "\n打勾的显示在工卡上，改完点“保存”。";
                    again.Enabled = true;
                });
            };
            buttons.Controls.Add(again);
        }
        AcceptButton = save; CancelButton = cancel;   // Enter 保存，Esc 取消（会触发上面的 Click）

        Controls.Add(panel);
        Controls.Add(buttons);
        Controls.Add(note);
    }

    void Fill(List<(string Id, string Kind, string Name, string Detail)> tasks, HashSet<string> hidden)
    {
        ids.Clear();
        list.Items.Clear();
        foreach (var t in tasks)
        {
            ids.Add(t.Id);
            var line = $"[{t.Kind}] {t.Name}" + (t.Detail.Length > 0 ? $" — {t.Detail}" : "");
            list.Items.Add(line, !hidden.Contains(t.Id));
        }
    }

    void Save()
    {
        Hidden.Clear();
        // 列表里没出现的旧编号（任务暂时没扫到）保留原来的隐藏选择，不悄悄丢掉；按过“全部显示”就清掉。
        if (keepStale) foreach (var id in previouslyHidden) if (!ids.Contains(id)) Hidden.Add(id);
        for (int i = 0; i < ids.Count; i++) if (!list.GetItemChecked(i)) Hidden.Add(ids[i]);
        Saved = true;
        Close();
    }
}
