using System.Text.Json.Nodes;

namespace TaskDeck;

sealed partial class DeckForm
{
    // tools/selftest-compact.ps1 在独立桌面里运行，使用临时状态和模拟音源。
    async Task CompactSelfTestAsync()
    {
        static void Check(bool value, string detail)
        {
            if (!value) throw new InvalidOperationException(detail);
        }
        async Task Click(string selector, string action)
        {
            string hit = await ClickDeckAsync(selector);
            Check(hit == action, selector + " hit=" + hit);
            await Task.Delay(450);
        }
        async Task Shot(string name)
        {
            Check(await SaveSceneAsync(name) == name + ".png", "截图失败 " + name);
            Out($"compact {name} bounds={Bounds} pinned={state.Pinned} pin={pin.Visible} recording={recorder.IsRecording}");
        }
        async Task Expect(string label, string rec)
        {
            string actual = "";
            for (int i = 0; i < 50; i++)
            {
                actual = Str(await web.CoreWebView2.ExecuteScriptAsync(
                    "document.querySelector('#td-health').innerText + '/' + document.querySelector('#td-compact-rec').innerText"));
                if (actual == label + "/" + rec) return;
                await Task.Delay(100);
            }
            throw new InvalidOperationException("窄条状态不符 " + actual);
        }
        try
        {
            var fixture = Path.Combine(Paths.SupportDir, "compact-status.json");
            Check(Paths.IsTestDir && TestEnv("TASKDECK_STATUS") == fixture && File.Exists(fixture), "需要独立的示例状态文件");
            var failed = JsonNode.Parse(File.ReadAllText(fixture))!.AsObject();
            failed["checked_at"] = DateTimeOffset.UtcNow;
            Scanner.Recount(failed);
            var ok = failed.ToJsonString();
            File.WriteAllText(fixture, ok);
            failed["projects"]![0]!["tasks"]![0]!["state"] = "bad";
            Scanner.Recount(failed);
            await Task.Delay(5600);
            var original = Bounds;
            bool pinned = state.Pinned;
            Check(!compact && !recorder.IsRecording && pin.Visible, "启动状态");
            await Click(design.Layer == "soft" ? "#soft .duty-btn" : ".duty-band", "duty");
            Check(Attendance.OpenIndex(Attendance.Load()) != null && !recorder.IsRecording, "上班不应自动录音");
            await Task.Delay(700);
            await Shot("01-full");
            await Click("#td-collapse", "collapse");
            Check(compact && !pin.Visible && Width == original.Width && Height < original.Height / 6 && !recorder.IsRecording, "没有收成一行");
            await Expect("正常", "录音");
            await Shot("02-bar");
            await Click("#td-health", "");
            Check(compact && !recorder.IsRecording && full == null && board == null, "窄条点击穿透");
            File.WriteAllText(fixture, failed.ToJsonString());
            await Expect("有问题", "录音");
            await Shot("03-alert");
            File.WriteAllText(fixture, ok);
            await Expect("正常", "录音");
            File.WriteAllText(fixture, "{");
            await Task.Delay(600);
            await Expect("正常", "录音");
            await Expect("有问题", "录音");
            File.WriteAllText(fixture, ok);
            await Expect("正常", "录音");
            await Click("#td-compact-rec", "compact-rec");
            await Expect("正常", "停止录音");
            var path = recorder.CurrentFile!;
            var start = recorder.StartedAt;
            var firstSize = new FileInfo(path).Length;
            Check(firstSize > 44, "模拟音源未写入");
            await Shot("04-recording");
            await Click("#td-expand", "expand");
            Check(!compact && pin.Visible && Bounds == original && state.Pinned == pinned, "展开位置或钉住状态");
            Check(recorder.IsRecording && recorder.StartedAt == start, "展开打断录音");
            await Shot("05-restored");
            await Click("#td-collapse", "collapse");
            await Expect("正常", "停止录音");
            Check(recorder.CurrentFile == path && recorder.StartedAt == start && new FileInfo(path).Length > firstSize, "收起打断录音");
            await Click("#td-compact-rec", "compact-rec");
            await Expect("正常", "录音");
            Check(!recorder.IsRecording, "录音未停止");
            long end = new FileInfo(path).Length;
            await Click("#td-expand", "expand");
            Check(!recorder.IsRecording && new FileInfo(path).Length == end, "停止后又启动录音");
            await Click(".deck-notebook", "notebook");
            Check(await WaitBoardAsync("memo"), "展开后随手记没打开");
            await BoardJsAsync("document.getElementById('paper').focus(); document.execCommand('insertText',false,'窄条自检'); 'ok'");
            await Click("#td-collapse", "collapse");
            Check(await WaitBoardAsync(null) && compact && Memo.LoadPlain()?.Draft.Text == "窄条自检", "收起时保存随手记");
            await Click("#td-expand", "expand");
            Check(!compact && Bounds == original && !recorder.IsRecording, "重复切换");
            await Click(design.Layer == "soft" ? "#soft .deck-rec" : ".mq-head", "rec");
            Check(recorder.IsRecording, "原卡开始录音");
            await Click("#td-collapse", "collapse");
            await Expect("正常", "停止录音");
            await Click("#td-expand", "expand");
            await Click(design.Layer == "soft" ? "#soft .deck-rec" : ".mq-head", "rec");
            Check(!recorder.IsRecording, "原卡停止录音");
            await Click("#td-collapse", "collapse");
            await Expect("正常", "录音");
            var screen = Screen.FromControl(this).WorkingArea;
            Location = new Point(screen.Left, screen.Bottom - Height);
            await Click("#td-expand", "expand");
            Check(Top >= screen.Top && (Bottom <= screen.Bottom || Height > screen.Height), "从屏幕底部展开");
            await Click(".deck-todo", "todo");
            Check(await WaitBoardAsync("todo"), "待办打开");
            await BoardJsAsync("document.querySelector('.addbtn').click(); document.getElementById('addin').value='未提交的待办'; 'ok'");
            await Click("#td-collapse", "collapse");
            Check(compact && board?.Visible == false, "待办未藏好");
            File.WriteAllText(fixture, failed.ToJsonString());
            await Expect("有问题", "录音");
            await Task.Delay(800);
            Check(board?.Visible == false, "刷新时待办弹出");
            await Click("#td-expand", "expand");
            File.WriteAllText(fixture, ok);
            await Task.Delay(950);
            Check(board?.Visible == true && await BoardJsAsync("document.getElementById('addin').value") == "未提交的待办", "待办输入丢失");
            var stalled = new MemoController(_ => new TaskCompletionSource<string>().Task, () => { });
            Check(!await stalled.CloseAsync() && stalled.Mode == "edit", "随手记保存超时应保留编辑器");
            Out($"compact_selftest skin={design.Skin} bytes={firstSize}->{end} PASS");
        }
        catch (Exception ex)
        {
            Out("compact_selftest FAIL " + ex.Message);
            await SaveSceneAsync("failure");
        }
        Close();
    }
}
