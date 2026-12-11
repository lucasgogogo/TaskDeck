namespace TaskDeck;

// 上下班的两个小窗口，文字照苹果版（main.swift 2341~2389）。
// 用自动排版（随字号和屏幕缩放撑开），高分屏上字不会被截断。

static class DialogLayout
{
    // 竖着排：每个控件一行，窗口按内容自动撑开。
    public static TableLayoutPanel Column(params Control[] rows)
    {
        var table = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Dock = DockStyle.Fill, Padding = new Padding(16, 14, 16, 12) };
        foreach (var row in rows) { row.Margin = new Padding(0, 0, 0, 10); table.Controls.Add(row); }
        return table;
    }

    public static FlowLayoutPanel Buttons(params Button[] buttons)
    {
        var flow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0) };
        foreach (var b in buttons) { b.AutoSize = true; b.Padding = new Padding(8, 2, 8, 2); flow.Controls.Add(b); }
        return flow;
    }

    public static void Setup(Form f, string title)
    {
        f.Text = title;
        f.StartPosition = FormStartPosition.CenterScreen;
        f.FormBorderStyle = FormBorderStyle.FixedDialog;
        f.MinimizeBox = false; f.MaximizeBox = false; f.TopMost = true;
        f.Font = new Font("Microsoft YaHei UI", 10f);
        f.AutoSize = true; f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
    }
}

// “X月X日 没有按下班”：问那天几点走的。
sealed class ForgottenEndForm : Form
{
    readonly TextBox field = new() { Width = 160, PlaceholderText = "18:30" };
    public enum Choice { Cancel, Fill, Forgot }
    public Choice Result { get; private set; } = Choice.Cancel;
    public string Value => field.Text;

    public ForgottenEndForm(string dayText, string startClock)
    {
        DialogLayout.Setup(this, "TaskDeck");
        var title = new Label { Text = $"{dayText} 没有按下班", Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold), AutoSize = true };
        var info = new Label { Text = $"那天 {startClock} 上的班。几点走的？写成 18:30 这样。", AutoSize = true };
        var fill = new Button { Text = "记下，现在上班" };
        var forgot = new Button { Text = "不记得了" };
        var cancel = new Button { Text = "取消" };
        fill.Click += (_, _) => { Result = Choice.Fill; Close(); };
        forgot.Click += (_, _) => { Result = Choice.Forgot; Close(); };
        cancel.Click += (_, _) => { Result = Choice.Cancel; Close(); };
        Controls.Add(DialogLayout.Column(title, info, field, DialogLayout.Buttons(fill, forgot, cancel)));
        AcceptButton = fill; CancelButton = cancel;
        Shown += (_, _) => field.Focus();
    }
}

// “今天的打卡时间”：每行一段。
sealed class EditDutyForm : Form
{
    readonly TextBox box = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true, Font = new Font("Consolas", 12f) };
    public string Value => box.Text;

    public EditDutyForm(string text)
    {
        DialogLayout.Setup(this, "今天的打卡时间");
        var info = new Label { Text = "每行一段，写成 09:02-12:10。还在上班的最后一段只写 13:05-。\n全部删掉就是今天没打卡。", AutoSize = true };
        // 输入框大小跟着字号算：大约 6 行、22 个字宽。
        var line = TextRenderer.MeasureText("09:02-12:10", box.Font);
        box.Size = new Size(line.Width * 2, line.Height * 6);
        box.Text = text.Replace("\n", "\r\n");
        var save = new Button { Text = "保存", DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel };
        Controls.Add(DialogLayout.Column(info, box, DialogLayout.Buttons(save, cancel)));
        CancelButton = cancel;   // 不设 AcceptButton：多行输入框里按回车是换行
        Shown += (_, _) => { box.Focus(); box.SelectionStart = box.TextLength; };
    }
}
