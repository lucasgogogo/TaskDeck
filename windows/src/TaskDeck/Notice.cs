namespace TaskDeck;

// 提示框。工卡平时压在所有窗口下面，直接弹的提示框可能也掉到别的窗口后面，看上去像卡死了。
// 这里用一个看不见的置顶窗口当主人，提示框一定在最前面。
static class Notice
{
    public static DialogResult Show(string text, string caption = "TaskDeck", MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None)
    {
        using var owner = new Form { TopMost = true, ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, Size = new Size(1, 1), StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        owner.Show();
        owner.Activate();
        return MessageBox.Show(owner, text, caption, buttons, icon);
    }
}