# TaskDeck 工卡 Windows 版

## 安装

到[同一个版本下载页](https://github.com/lucasgogogo/TaskDeck/releases/tag/v2026.12.13)下载 `TaskDeck-Setup-0.2.1.exe`，双击安装。安装程序包含 .NET 8 桌面运行库，不需要管理员权限，程序装在当前用户的目录中。若首次打开时 Windows 提示未识别的应用，请核对下载来源后再选择运行。

也可以下载 `TaskDeck-Windows-0.2.1.zip`，解压后双击“安装.bat”。这种方式需要电脑已装 .NET 8 桌面运行库。Windows 10 若缺少 WebView2，需先安装微软的 WebView2 Runtime。

更新时运行新版安装程序。安装器会先让运行中的工卡退出；录音中的话会先保存已录的部分。程序数据保存在本机 `%APPDATA%\TaskDeck` 和 `%LOCALAPPDATA%\TaskDeck`，升级不会清掉。卸载入口在 Windows“设置 → 应用”或开始菜单。

## Windows 版的功能

扫描 Windows 计划任务、Claude 定时任务与 Codex 自动任务；可查看状态、切换皮肤、上下班、录音回顾、每日总结、随手记和待办。邮件功能接经典 Outlook。任务后面显示绿色表示已启用，并不保证上一次运行成功；有运行结果的 Windows 计划任务可以进一步区分出错。点击“等你处理”可定位事项；在完整页面点“标为已完成”或“忽略”，保存后工卡数字立即更新。外部状态文件原地改写或替换后也会即时刷新。

录音由用户手动启动，声音留在本机。选用 AI 总结时，文字稿会交给你设置的 AI 服务。使用前可在设置中查看说明。

### 录音转文字与旧版升级

在「设置 → 05 录音」下载本机转文字工具。默认语音模型约 1.6 GB，保存在 `%LOCALAPPDATA%\TaskDeck\whisper\models`。下载过程可以关掉设置窗口。新版下载途中退出工卡，重开后会自动继续。主动暂停或网络出错后，回到第 05 项点「继续下载」即可。服务器不支持续传时会重新传输。

从 0.2.0 升级时，直接覆盖安装即可。已装好的默认模型通过校验后会直接使用，完整的临时模型会自动恢复。旧版未下完的模型，点一次「继续下载」就能接着下。校验失败时需重新下载。转写失败的录音在修复工具后会自动重试，已转好的片段会保留。

## 从源码构建

需要 Windows x64、.NET 8 SDK、WebView2 Runtime。仓库根目录的 `web/` 是 Mac 原版网页；`windows/vendor/mac/` 是 Windows 构建使用的相同网页副本和测试数据。若更新网页，请同步两处。

```powershell
cd windows
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Out build\dev\TaskDeck
dotnet run --project .\tools\WhisperTests -c Release
powershell -ExecutionPolicy Bypass -File .\tools\selftest-host.ps1 -Exe build\dev\TaskDeck\TaskDeck.exe -Only ignore
powershell -ExecutionPolicy Bypass -File .\tools\package.ps1
```

模型测试全程离线。如有现成的默认模型，可在测试命令末尾加 `-- "模型文件的完整路径"`，额外验证 6% 退出、重启续传、校验及再次打开。测试只读取指定的模型，另需约 1.7 GB 临时空间。

`tools/package.ps1` 生成压缩包和自带运行库的安装程序，输出到 `windows/dist/`。源码按仓库根目录的 [AGPL-3.0 许可证](../LICENSE)发布。安装程序里附带第三方运行库的许可文件。
