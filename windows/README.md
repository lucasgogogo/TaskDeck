# TaskDeck 工卡 Windows 版

## 安装

到[本版下载页](https://github.com/lucasgogogo/TaskDeck/releases/tag/v2026.12.22)下载 `TaskDeck-Setup-0.2.4.exe`，双击安装。安装程序包含 .NET 8 桌面运行库，不需要管理员权限，程序装在当前用户的目录中。此版没有代码签名，请核对下载地址和发布页列出的校验值。以后的版本都能在[最新版下载页](https://github.com/lucasgogogo/TaskDeck/releases/latest)找到。

也可以下载 `TaskDeck-Windows-0.2.4.zip`，解压后双击“安装.bat”。这种方式需要电脑已装 .NET 8 桌面运行库。Windows 10 若缺少 WebView2，需先安装微软的 WebView2 Runtime。

更新时运行新版安装程序。安装器会先让运行中的工卡退出；录音中的话会先保存已录的部分。程序数据保存在本机 `%APPDATA%\TaskDeck` 和 `%LOCALAPPDATA%\TaskDeck`，升级不会清掉。卸载入口在 Windows“设置 → 应用”或开始菜单。

## 0.2.4 新增窄条模式

点「收起」，工卡就缩成一行。苹果风和 Loopy 的按钮在右下角，EVA 的在顶部。点「展开」恢复完整工卡。

- **看状态**　绿点表示「正常」。红点表示有异常，黄点表示有待处理的事或正在修复，两种情况都显示「有问题」。状态恢复后会自动更新。
- **开关录音**　在窄条上就能开始或停止录音。收起和展开都不会打断录音，也不会自动开始录音。

## 0.2.3 的更新

- **切换助手**　右键点工卡或托盘图标，选择「切换 AI 模型」。勾选的是当前助手，新助手试连成功后自动保存。若设置窗口已打开，请在第 03 项试连并保存。
- **修复任务**　工作台会显示「叫谁来修」，试连期间暂时不能提交新修复。切换也会影响之后的总结和邮件筛选，不会更改本地语音模型。这里选的是助手，具体模型版本由各自的命令行工具决定。
- **减少误报**　同一对话中，手动追问的成功或中断不会覆盖已匹配的 Codex 自动任务结果。找不到对应记录时，详情会说明结果未确认。
- **启动修复**　安装程序带齐运行库依赖清单，修复了从开始菜单或安装目录打开时可能直接退出的问题。

支持 Claude、Codex、Kimi、DeepSeek 和 Grok。工卡可自动识别 Windows 商店版 Codex 自带的命令行。只对信任的任务点修复，部分助手可以直接运行命令或改动文件，执行时不会逐步询问。若使用 Claude 桌面应用，工卡可能打开已填好说明的修复对话，需要你在对话里继续。

## Windows 版的功能

扫描 Windows 计划任务、Claude 定时任务与 Codex 自动任务；可查看状态、切换皮肤、上下班、录音回顾、每日总结、随手记和待办。邮件功能接经典 Outlook。任务后面显示绿色表示已启用，并不保证上一次运行成功；有运行结果的 Windows 计划任务可以进一步区分出错。点击“等你处理”可定位事项；在完整页面点“标为已完成”或“忽略”，保存后工卡数字立即更新。外部状态文件原地改写或替换后也会即时刷新。

录音由用户手动启动，声音留在本机。选好助手并装好转文字工具后，工卡会自动把文字稿交给所选服务生成总结。使用前可在设置中查看说明。

### 录音转文字与旧版升级

在「设置 → 05 录音」下载本机转文字工具。默认语音模型约 1.6 GB，保存在 `%LOCALAPPDATA%\TaskDeck\whisper\models`。下载过程可以关掉设置窗口。新版下载途中退出工卡，重开后会自动继续。主动暂停或网络出错后，回到第 05 项点「继续下载」即可。服务器不支持续传时会重新传输。

从旧版升级时，直接覆盖安装即可。已装好的默认模型通过校验后会直接使用，完整的临时模型会自动恢复。旧版未下完的模型，点一次「继续下载」就能接着下。校验失败时需重新下载。转写失败的录音在修复工具后会自动重试，已转好的片段会保留。

## 从源码构建

需要 Windows x64、.NET 8 SDK、WebView2 Runtime。仓库根目录的 `web/` 是 Mac 原版网页；`windows/vendor/mac/` 是 Windows 构建使用的相同网页副本和测试数据。若更新网页，请同步两处。

```powershell
cd windows
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Out build\dev\TaskDeck
dotnet run --project .\tools\WhisperTests -c Release
powershell -ExecutionPolicy Bypass -File .\tools\selftest-host.ps1 -Exe build\dev\TaskDeck\TaskDeck.exe -Only engine,fix,ignore
powershell -ExecutionPolicy Bypass -File .\tools\selftest-scan.ps1 -Exe build\dev\TaskDeck\TaskDeck.exe
dotnet restore .\src\TaskDeck\TaskDeck.csproj -r win-x64 -p:SelfContained=true
powershell -ExecutionPolicy Bypass -File .\tools\package.ps1
```

模型测试全程离线。如有现成的默认模型，可在测试命令末尾加 `-- "模型文件的完整路径"`，额外验证 6% 退出、重启续传、校验及再次打开。测试只读取指定的模型，另需约 1.7 GB 临时空间。

`tools/package.ps1` 使用本机缓存离线打包。第一次打包前，请在有网络时执行上面的还原命令，备齐依赖。压缩包和自带运行库的安装程序输出到 `windows/dist/`。源码按仓库根目录的 [AGPL-3.0 许可证](../LICENSE)发布。安装程序里附带第三方运行库的许可文件。
