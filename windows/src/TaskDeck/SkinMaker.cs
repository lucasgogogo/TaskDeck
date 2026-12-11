using System.Diagnostics;
using System.Text;

namespace TaskDeck;

// 让 AI 做皮肤（照苹果版 SkinMaker）：在选好的 AI 里开一个写好内容的新对话。AI 先问你想要什么样子，再写皮肤文件、出图给你看。
// 不是在后台悄悄跑：要来回说几句，所以开的是看得见的对话。
static class SkinMaker
{
    // 交给 AI 的话。文件位置、出图命令按 Windows 上的实际位置写。
    public static string Prompt()
    {
        string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "TaskDeck.exe"), web = Paths.WebDir, dir = DeckDesign.UserSkinsDir;
        return $$"""
        帮我给桌面上的 TaskDeck 工卡做一个我自己的皮肤。

        先问我想要什么样子（颜色、风格、想放什么图），问清楚再动手。我说不清楚的地方你给两三个方向让我挑。

        怎么做：
        1. 皮肤是一个 JSON 文件，放在这个文件夹里（没有就新建）：{{dir}}
           文件名用英文小写加短横线，比如 night-sky.json，文件名就是皮肤的 id。
        2. 文件内容的写法：
           - "name"：皮肤在菜单里显示的名字。
           - "base"：用哪个自带皮肤做底，"apple"（浅色毛玻璃卡）或 "loopy"（右上角站着一个角色的卡）。没写的项都用底的。
           - "css"：盖在卡片上的样式，改颜色、字体、圆角、每一块的样子都写在这里。卡片上每一块的类名和原来的样式看这个文件：{{web}}\deck-soft.js
           - "boardCss"：盖在伸出板（待办、会议纪要、每日总结、回顾、随手记）上的样式；"pageCss"：盖在完整页面上的样式。可以不写。
           - "frost"：{"style": "light" 或 "dark", "tint": [红, 绿, 蓝, 不透明度]}，卡片底下那层毛玻璃。
           - "pin"：{"color": [红, 绿, 蓝]}，钉在最上层时那颗图钉的颜色。数字都是 0 到 1。
           - "images"（只有 base 是 loopy 时有用）：右上角角色在各种状态下的图，键是 ok（都正常）、bad（出错）、fixing（在修）、waiting（有事等我）、off（离开）、mic（录音按钮上的头像）。值写图片文件名，图片放在同一个文件夹里，要透明底的 PNG。
           自带的两个皮肤可以当例子看：{{web}}\skins\apple.json、{{web}}\skins\loopy.json
        3. 写完后出图自己先看一遍，再把图给我看（这条命令在 PowerShell 里运行，只出图，不会动桌面上的工卡）：
           & "{{exe}}" --render "$env:TEMP\taskdeck-skin.png" --design "{{dir}}\<文件名>.json" --state alert --status "{{web}}\sample-status.json"
           --state 换成 normal、fixing、waiting、paused、many 再各看一张。命令最后一行 report 里的 errors 要是空的，content_overflow_px 要是 0。
        4. 我满意了，告诉我：在工卡上点右键 →“换皮肤”，选这个皮肤的名字。

        规矩：
        - 卡片上的信息一块都不能少、不能藏：名字、同步率、状态、上下班、每个任务的格子、任务个数那行、四个格子（随手记、会议纪要、待办、每日总结）、录音。
        - 字要看得清：字和底的颜色要有足够反差，最小的字不小于 18px。
        - 只在上面那个皮肤文件夹里新建和修改文件，不改 TaskDeck 程序本身，不动别的文件。
        """;
    }

    // want：设置框第 08 步里用户先写好的“想要的样子”（菜单里那一项没有这句），一起交给 AI，它就不用从头问。
    public static void Open(string engineId, string? want = null)
    {
        try { Directory.CreateDirectory(DeckDesign.UserSkinsDir); } catch { }
        var prompt = Prompt() + (string.IsNullOrWhiteSpace(want) ? "" : "\n\n我想要的样子：" + want.Trim());
        AiChat.Open(prompt, engineId, $"让 {Ai.Engine(engineId)?.Name ?? "AI"} 做一个皮肤",
            "要做什么样的皮肤，它会先问你。", "要说的话已经复制好了：在下面按 Ctrl+V 粘贴，再按回车。");
    }
}

// 在选好的 AI 里打开一个写好内容的新对话（照苹果版 Mail.openReply，换成 Windows 的做法）。
// Claude：装了 Claude 桌面应用（登记了 claude:// 链接）就开它的新对话，内容在输入框里，用户自己按发送；没装就在 PowerShell 窗口里开 claude。
// Claude、Codex 的命令行工具是 .exe 时，内容作为第一句交给它；其余情况（另外三家，或工具是 npm 装的 .cmd 外壳——
// 经过 cmd 的话多行内容和引号会被改坏）先把内容复制好，用户在窗口里粘贴。
// 测试：带 TASKDECK_REPLY_DRYRUN=<文件> 时只把将要做的动作写进那个文件，不打开任何东西，也不动剪贴板。
static class AiChat
{
    public static bool ProtocolRegistered(string scheme)
    {
        try { using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(scheme); return key?.GetValue("URL Protocol") != null; }
        catch { return false; }
    }

    public static void Open(string prompt, string engineId, string? title = null, string firstNote = "内容已经写进第一句，看过再让它发。", string pasteNote = "内容已经复制好了：在下面按 Ctrl+V 粘贴，再按回车。")
    {
        var dry = Environment.GetEnvironmentVariable("TASKDECK_REPLY_DRYRUN");
        var engine = Ai.Engine(engineId);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (engineId == "claude" && ProtocolRegistered("claude"))
        {
            var link = "claude://code/new?q=" + Uri.EscapeDataString(prompt) + "&folder=" + Uri.EscapeDataString(home);
            // 链接太长系统不收（Windows 一条命令最多三万多字），那就走下面的 PowerShell 窗口。
            if (link.Length < 30000)
            {
                if (dry != null) { WriteDry(dry, "open " + link); return; }
                try { Process.Start(new ProcessStartInfo(link) { UseShellExecute = true })?.Dispose(); return; } catch { }
            }
        }
        var tool = (engine != null ? Ai.Locate(engine) : null) ?? engine?.Tool ?? "claude";
        var id = Guid.NewGuid().ToString("N")[..8];
        var file = Path.Combine(Path.GetTempPath(), $"taskdeck-reply-{id}.txt");
        var script = Path.Combine(Path.GetTempPath(), $"taskdeck-{id}.ps1");
        bool asFirstLine = engineId is "claude" or "codex" && !tool.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) && !tool.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
        static string Quote(string text) => "'" + text.Replace("'", "''") + "'";
        var lines = new List<string>
        {
            "$Host.UI.RawUI.WindowTitle = " + Quote(title ?? $"去 {engine?.Name ?? "AI"} 回邮件"),
            "Write-Host " + Quote($"— {title ?? $"去 {engine?.Name ?? "AI"} 回邮件"} —"),
            "Write-Host " + Quote(asFirstLine ? firstNote : pasteNote),
            "Set-Location $HOME",
        };
        if (asFirstLine)
        {
            // Windows PowerShell 把带引号的内容交给程序时不会替引号加反斜杠，这里先加好（引号前的反斜杠、结尾的反斜杠也要翻倍），内容才原样到得了。
            lines.Add("$p = [IO.File]::ReadAllText(" + Quote(file) + ", [Text.Encoding]::UTF8)");
            lines.Add("$p = ($p -replace '(\\\\*)\"', '$1$1\\\"') -replace '(\\\\+)$', '$1$1'");
            lines.Add("& " + Quote(tool) + " $p");
        }
        else lines.Add("& " + Quote(tool));
        var command = $"powershell.exe -NoExit -ExecutionPolicy Bypass -File \"{script}\"";
        if (dry != null) { WriteDry(dry, "terminal " + command + "\n" + string.Join("\n", lines) + "\n" + (asFirstLine ? firstNote : pasteNote)); return; }
        try
        {
            File.WriteAllText(file, prompt, new UTF8Encoding(false));
            File.WriteAllText(script, string.Join("\r\n", lines) + "\r\n", new UTF8Encoding(true));   // 带 BOM，Windows PowerShell 才按 UTF-8 读中文
            if (!asFirstLine) Clipboard.SetText(prompt);
            var info = new ProcessStartInfo("powershell.exe") { UseShellExecute = true };
            foreach (var a in new[] { "-NoExit", "-ExecutionPolicy", "Bypass", "-File", script }) info.ArgumentList.Add(a);
            Process.Start(info)?.Dispose();
        }
        catch (Exception ex) { Notice.Show($"没能打开 {engine?.Name ?? "AI"}：{ex.Message}"); }
    }

    static void WriteDry(string file, string text)
    {
        try { File.WriteAllText(file, text, new UTF8Encoding(false)); } catch { }
    }
}
