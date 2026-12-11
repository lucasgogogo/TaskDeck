# TaskDeck 工卡 Windows 版

## 安装

到[同一个版本下载页](https://github.com/lucasgogogo/TaskDeck/releases/tag/v2026.12.11.1)下载 `TaskDeck-Setup-0.2.0.exe`，双击安装。安装程序包含 .NET 8 桌面运行库，不需要管理员权限，程序装在当前用户的目录中。若首次打开时 Windows 提示未识别的应用，请核对下载来源后再选择运行。

也可以下载 `TaskDeck-Windows-0.2.0.zip`，解压后双击“安装.bat”。这种方式需要电脑已装 .NET 8 桌面运行库。Windows 10 若缺少 WebView2，需先安装微软的 WebView2 Runtime。

更新时运行新版安装程序。安装器会先让运行中的工卡退出；录音中的话会先保存已录的部分。程序数据保存在本机 `%APPDATA%\TaskDeck` 和 `%LOCALAPPDATA%\TaskDeck`，升级不会清掉。卸载入口在 Windows“设置 → 应用”或开始菜单。

## Windows 版的功能

扫描 Windows 计划任务、Claude 定时任务与 Codex 自动任务；可查看状态、切换皮肤、上下班、录音回顾、每日总结、随手记和待办。邮件功能接经典 Outlook。任务后面显示绿色表示已启用，并不保证上一次运行成功；有运行结果的 Windows 计划任务可以进一步区分出错。点击“等你处理”可定位事项；在完整页面点“标为已完成”或“忽略”，保存后工卡数字立即更新。外部状态文件原地改写或替换后也会即时刷新。

录音由用户手动启动，声音留在本机。选用 AI 总结时，文字稿会交给你设置的 AI 服务。使用前可在设置中查看说明。

## 从源码构建

需要 Windows x64、.NET 8 SDK、WebView2 Runtime。仓库根目录的 `web/` 是 Mac 原版网页；`windows/vendor/mac/` 是 Windows 构建使用的相同网页副本和测试数据。若更新网页，请同步两处。

```powershell
cd windows
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Out build\dev\TaskDeck
powershell -ExecutionPolicy Bypass -File .\tools\selftest-host.ps1 -Exe build\dev\TaskDeck\TaskDeck.exe -Only ignore
powershell -ExecutionPolicy Bypass -File .\tools\package.ps1
```

`tools/package.ps1` 生成压缩包和自带运行库的安装程序，输出到 `windows/dist/`。源码按仓库根目录的 [AGPL-3.0 许可证](../LICENSE)发布；安装程序里附带第三方运行库的许可文件。
