namespace TaskDeck;

// 第一次打开工卡时的引导页（REQ-06，苹果版没有）：选头像、填名字。按“开始使用”保存，按“以后再说”什么都不改。
// 不管按哪个，以后都不再弹；右键菜单随时可以改。
sealed class WelcomeForm : Form
{
    readonly Config config;
    readonly PictureBox photo = new() { Size = new Size(156, 184), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.FromArgb(23, 18, 12), Cursor = Cursors.Hand };
    readonly Label letter = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.FromArgb(255, 122, 26), Font = new Font("Georgia", 48f, FontStyle.Bold), Cursor = Cursors.Hand };
    readonly TextBox name = new() { Width = 260, MaxLength = 60 };
    readonly Label problem = new() { AutoSize = true, ForeColor = Color.FromArgb(200, 40, 40) };
    // REQ-18：引导页要写明，打开“总结”后转出来的文字会发给 Anthropic。默认不勾。
    readonly CheckBox summary = new() { AutoSize = true, Text = "录音转出文字后，用 claude 写每小时总结\n（打开后，从现在起转出来的文字会发给 Anthropic）" };
    string? chosenAvatar;
    readonly string initialName;
    bool previewFailed;

    public WelcomeForm(Config config)
    {
        this.config = config;
        DialogLayout.Setup(this, "欢迎使用工卡");
        ShowInTaskbar = true;

        // 自动排版（随字号和屏幕缩放撑开）：左边头像，右边名字和说明，最下面按钮。
        var title = new Label { Text = "先设置工卡上显示的名字和头像", Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold), AutoSize = true, Margin = new Padding(0, 0, 0, 12) };
        photo.Size = new Size(LogicalToDeviceUnits(156), LogicalToDeviceUnits(184));
        photo.Controls.Add(letter);
        var pick = new Button { Text = "选择头像…", AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        var left = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 20, 0) };
        left.Controls.AddRange(new Control[] { photo, pick });
        var nameLabel = new Label { Text = "名字（最多 20 个字）", AutoSize = true };
        name.Width = LogicalToDeviceUnits(260);
        name.Text = initialName = Identity.CurrentName(config);
        var hint = new Label { Text = "不设头像时，工卡上显示名字的第一个字。\n以后右键工卡，随时可以改。", AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(0, 10, 0, 10) };
        summary.Text = "录音转出文字后，用 claude 写每小时总结\n（打开后，今天起转出来的文字会发给 Anthropic）";
        summary.Checked = Summaries.Enabled(config);
        var right = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        right.Controls.AddRange(new Control[] { nameLabel, name, hint, summary, problem });
        var middle = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        middle.Controls.AddRange(new Control[] { left, right });
        var start = new Button { Text = "开始使用" };
        var later = new Button { Text = "以后再说" };
        Controls.Add(DialogLayout.Column(title, middle, DialogLayout.Buttons(start, later)));
        AcceptButton = start; CancelButton = later;

        pick.Click += (_, _) => Choose();
        photo.Click += (_, _) => Choose();
        letter.Click += (_, _) => Choose();
        name.TextChanged += (_, _) => ShowPreview();
        start.Click += (_, _) => Finish();
        later.Click += (_, _) => Close();
        ShowPreview();
    }

    void ShowPreview()
    {
        if (chosenAvatar != null || (config.AvatarPath is string p && File.Exists(p)))
        {
            letter.Visible = false;
            if (photo.Image == null && !previewFailed)   // 读不出来只试一次，不在每次打字时重读
                try { photo.Image = Identity.Load(chosenAvatar ?? config.AvatarPath!); } catch { previewFailed = true; }
            return;
        }
        var text = name.Text.Trim();
        letter.Text = text.Length == 0 ? Identity.DefaultName[..Math.Min(1, Identity.DefaultName.Length)] : System.Globalization.StringInfo.GetNextTextElement(text);
        letter.Visible = true;
    }

    void Choose()
    {
        var file = AvatarPicker.Ask(this);
        if (file == null) return;
        try
        {
            var image = Identity.Load(file);
            photo.Image?.Dispose();
            photo.Image = image;
            chosenAvatar = file;
            problem.Text = "";
            ShowPreview();
        }
        catch { problem.Text = "这个文件不是能打开的图片"; }
    }

    void Finish()
    {
        try
        {
            // 名字没动过就不写：不把电脑登录名定死进设置，也不覆盖引导页开着时从右键菜单改的名字。
            if (name.Text.Trim() != initialName) Identity.SetName(config, name.Text);
            if (chosenAvatar != null && Identity.SetAvatar(config, chosenAvatar) is string error) { problem.Text = error; return; }
            if (summary.Checked != Summaries.Enabled(config))
            {
                var (old, oldAt) = (config.SummaryEnabled, config.SummaryEnabledAt);
                config.SummaryEnabled = summary.Checked ? true : null;
                config.SummaryEnabledAt = summary.Checked ? DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture) : null;
                try { config.Save(); } catch { (config.SummaryEnabled, config.SummaryEnabledAt) = (old, oldAt); throw; }
            }
        }
        catch (Exception ex) { problem.Text = "没有存进去：" + ex.Message; return; }
        Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        photo.Image?.Dispose();
        base.OnFormClosed(e);
    }
}

// 选头像的文件对话框（引导页和右键菜单共用）。
static class AvatarPicker
{
    public static string? Ask(IWin32Window? owner)
    {
        using var dialog = new OpenFileDialog
        {
            Title = "选一张头像图片",
            Filter = "图片（*.png;*.jpg;*.jpeg;*.bmp;*.gif）|*.png;*.jpg;*.jpeg;*.bmp;*.gif",
            Multiselect = false,
        };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null;
    }
}

// “设置名字…”的小窗口。
sealed class NameForm : Form
{
    readonly TextBox box = new() { Width = 300, MaxLength = 60 };

    public string Value => box.Text;

    public NameForm(string current)
    {
        DialogLayout.Setup(this, "工卡上显示的名字");
        var label = new Label { Text = "名字（最多 20 个字，空着就用电脑账户名）", AutoSize = true };
        box.Width = LogicalToDeviceUnits(320);
        box.Text = current;
        var save = new Button { Text = "保存", DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel };
        Controls.Add(DialogLayout.Column(label, box, DialogLayout.Buttons(save, cancel)));
        AcceptButton = save; CancelButton = cancel;
    }
}
