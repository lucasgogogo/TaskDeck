// 第一次打开的设置框。
// 从上往下八步：01 名字、02 照片（可不选）、03 背后接哪个 AI、04 这台电脑上的自动任务（只看）、05 录音和转文字工具（可以不开）、
// 06 接哪个邮箱（可以不接）、07 邮件怎么提醒（选了邮箱才有）、08 皮肤。
// 左边一直有一块“安装进度”：现在到第几步、哪几步做完了、哪几步可以跳过；点哪一步就跳到哪一步。
// 选了 AI 要先装好它的命令行工具、登录，并试连成功，才能点“完成”。以后从菜单栏再打开时，原来那家 AI 算已连通，不用再试。
// 设置框是一个普通窗口里的网页，样子和工卡一致；按钮通过 webkit.messageHandlers.setup 叫本程序做事。

import Cocoa
import WebKit
import UniformTypeIdentifiers
import AVFoundation

final class SetupController: NSObject, WKScriptMessageHandler, NSWindowDelegate {
    var window: NSWindow!
    var web: WKWebView!
    var onFinish: (() -> Void)?
    var tested: [String: Bool] = [:]          // 哪家 AI 试连成功了
    var avatarPath: String?

    func show(config: Config, onFinish: @escaping () -> Void) {
        self.onFinish = onFinish
        avatarPath = config.avatarPath
        if config.setupDone == true, let engine = config.aiEngine { tested[engine] = true }
        let configuration = WKWebViewConfiguration()
        configuration.userContentController.add(self, name: "setup")
        web = WKWebView(frame: NSRect(x: 0, y: 0, width: 880, height: 820), configuration: configuration)
        web.setValue(false, forKey: "drawsBackground")
        window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 880, height: 820), styleMask: [.titled, .fullSizeContentView], backing: .buffered, defer: false)
        window.titlebarAppearsTransparent = true
        window.titleVisibility = .hidden
        window.backgroundColor = .black
        window.isMovableByWindowBackground = true
        window.contentView = web
        window.delegate = self
        window.center()
        let engines = AI.engines.map { ["id": $0.id, "name": $0.name, "note": $0.note, "install": $0.install, "login": $0.login] }
        let initial: [String: Any] = ["name": config.operatorName ?? NSFullUserName(), "engine": config.aiEngine ?? "", "engines": engines,
                                      "avatar": avatarPath.flatMap { SetupController.dataURL($0) } ?? "",
                                      "mic": SetupController.micState(), "whisper": SetupController.whisperState(), "mailAccount": config.mailAccount ?? "", "mailMode": config.mailMode ?? "important",
                                      "tested": tested.filter { $0.value }.map { $0.key },
                                      "skin": config.skin ?? DeckDesign.defaultSkin, "settings": config.setupDone == true,
                                      "skins": DeckDesign.allSkins().map { ["id": $0.id, "name": $0.name, "note": $0.note, "look": DeckDesign.look($0.id), "preview": SetupController.preview($0.id)] }]
        let json = (try? JSONSerialization.data(withJSONObject: initial)).map { String(decoding: $0, as: UTF8.self) } ?? "{}"
        web.loadHTMLString(SetupController.page.replacingOccurrences(of: "__INITIAL__", with: json), baseURL: nil)
        NSApp.setActivationPolicy(.regular)
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
        startProbe()
    }

    // 自检用：带 TASKDECK_SETUP_PROBE=<临时文件夹> 启动时，每秒看一次文件夹里有没有 cmd.js，有就在设置框里运行，
    // 结果写进 result.txt，再把设置框截图存成 shot.png。用来不动鼠标地走一遍设置流程。平时不启用。
    func startProbe() {
        guard let dir = ProcessInfo.processInfo.environment["TASKDECK_SETUP_PROBE"] else { return }
        Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { [weak self] _ in
            guard let self, self.window.isVisible else { return }
            let cmd = URL(fileURLWithPath: dir).appendingPathComponent("cmd.js")
            guard let js = try? String(contentsOf: cmd, encoding: .utf8) else { return }
            try? FileManager.default.removeItem(at: cmd)
            self.web.evaluateJavaScript(js) { value, error in
                try? "\(value ?? error.map { "ERROR \($0)" } ?? "nil")".write(toFile: dir + "/result.txt", atomically: true, encoding: .utf8)
                let config = WKSnapshotConfiguration()
                config.rect = CGRect(x: 0, y: 0, width: self.web.bounds.width, height: self.web.bounds.height)
                self.web.takeSnapshot(with: config) { image, _ in
                    guard let image, let tiff = image.tiffRepresentation, let rep = NSBitmapImageRep(data: tiff),
                          let png = rep.representation(using: .png, properties: [:]) else { return }
                    try? png.write(to: URL(fileURLWithPath: dir + "/shot.png"))
                }
            }
        }
    }

    static func whisperState() -> [String: Any] {
        ["bin": Recap.whisperBin() != nil, "model": Recap.whisperModel() != nil, "install": Recap.installCommand, "modelCommand": Recap.modelCommand]
    }

    static func micState() -> String {
        switch AVCaptureDevice.authorizationStatus(for: .audio) {
        case .authorized: return "granted"
        case .denied, .restricted: return "denied"
        default: return "ask"
        }
    }

    // 第 04 步：马上扫一遍这台电脑上的三类任务，只给名字和数量。
    func scanTasks() {
        DispatchQueue.global().async {
            let groups: [(String, [[String: Any]], Bool)] = [
                ("本机定时任务", Scanner.launchdTasks(), true),
                ("Claude 定时任务", Scanner.claudeTasks(), false),
                ("Codex 自动任务", Scanner.codexTasks(), false),
            ]
            let rows = groups.map { group -> [String: Any] in
                ["name": group.0, "count": group.1.count, "canTell": group.2, "tasks": group.1.compactMap { $0["name"] as? String }]
            }
            DispatchQueue.main.async { self.call("window.onTasks(\(jsonString(rows)))") }
        }
    }

    // 第 08 步每个皮肤的小样图（程序包里 skins/previews/ 下，是用真程序出的图缩小的）。
    static func preview(_ skin: String) -> String {
        guard let url = Bundle.main.url(forResource: skin, withExtension: "jpg", subdirectory: "skins/previews"), let data = try? Data(contentsOf: url) else { return "" }
        return "data:image/jpeg;base64,\(data.base64EncodedString())"
    }

    static func dataURL(_ path: String) -> String? {
        guard let data = try? Data(contentsOf: URL(fileURLWithPath: expand(path))) else { return nil }
        return "data:image/\(path.lowercased().hasSuffix(".png") ? "png" : "jpeg");base64,\(data.base64EncodedString())"
    }

    func call(_ script: String) { web.evaluateJavaScript(script, completionHandler: nil) }

    func userContentController(_ userContentController: WKUserContentController, didReceive message: WKScriptMessage) {
        guard let body = message.body as? [String: Any], let action = body["action"] as? String else { return }
        let engineId = body["engine"] as? String ?? ""
        switch action {
        case "check":
            // 看这家 AI 的命令行工具装了没有
            let engine = AI.engine(engineId)
            DispatchQueue.global().async {
                let path = engine.flatMap { AI.locate($0) }
                DispatchQueue.main.async { self.call("window.onCheck(\(jsonString(["engine": engineId, "installed": path != nil, "tested": self.tested[engineId] == true])))") }
            }
        case "install", "login":
            guard let engine = AI.engine(engineId) else { return }
            // 登录时用找到的那个程序的完整路径：装在 ~/.local/bin 这类位置时，终端里不一定能直接找到它。
            var login = engine.login
            if action == "login", let path = AI.locate(engine), login.hasPrefix(engine.tool) { login = "'\(path)'" + login.dropFirst(engine.tool.count) }
            openTerminal(action == "install" ? engine.install : login, title: "\(engine.name) \(action == "install" ? "安装" : "登录")", kind: action)
        case "copy":
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(body["text"] as? String ?? "", forType: .string)
        case "test":
            tested[engineId] = false
            DispatchQueue.global().async {
                let result = AI.test(engineId: engineId)
                DispatchQueue.main.async {
                    self.tested[engineId] = result.ok
                    self.call("window.onTest(\(jsonString(["engine": engineId, "ok": result.ok, "problem": result.problem ?? ""])))")
                }
            }
        case "photo":
            let panel = NSOpenPanel()
            panel.allowedContentTypes = [.jpeg, .png]
            panel.message = "选一张照片放在工卡上"
            panel.beginSheetModal(for: window) { response in
                guard response == .OK, let url = panel.url else { return }
                // 拷一份到工卡自己的文件夹，原图挪走了也不影响。
                let target = supportDir.appendingPathComponent("avatar." + (url.pathExtension.lowercased() == "png" ? "png" : "jpg"))
                try? FileManager.default.createDirectory(at: supportDir, withIntermediateDirectories: true)
                try? FileManager.default.removeItem(at: target)
                do { try FileManager.default.copyItem(at: url, to: target) } catch { return }
                self.avatarPath = target.path
                self.call("window.onPhoto(\(jsonString(["src": SetupController.dataURL(target.path) ?? ""])))")
            }
        case "finish":
            let name = (body["name"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            guard !name.isEmpty, tested[engineId] == true else { return }   // 页面上也挡着；这里再挡一次
            var config = Config.load()
            config.operatorName = name
            config.avatarPath = avatarPath
            config.aiEngine = engineId
            let account = (body["mailAccount"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            config.mailAccount = account.isEmpty ? nil : account
            config.mailMode = account.isEmpty ? nil : ((body["mailMode"] as? String) == "all" ? "all" : "important")
            if let skin = body["skin"] as? String, DeckDesign.allSkins().contains(where: { $0.id == skin }) { config.skin = skin }
            config.setupDone = true
            config.save()
            window.orderOut(nil)
            NSApp.setActivationPolicy(.accessory)
            onFinish?()
        case "look":
            // 设置框换了样子：窗口底色跟着换（标题栏那一条是窗口自己的颜色）。
            switch body["look"] as? String {
            case "apple": window.backgroundColor = NSColor(calibratedRed: 0.93, green: 0.93, blue: 0.96, alpha: 1); window.appearance = NSAppearance(named: .aqua)
            case "loopy": window.backgroundColor = NSColor(calibratedRed: 1.0, green: 0.86, blue: 0.91, alpha: 1); window.appearance = NSAppearance(named: .aqua)
            default: window.backgroundColor = .black; window.appearance = NSAppearance(named: .darkAqua)
            }
        case "scan":
            scanTasks()
        case "makeSkin":
            // 第 08 步：在选好的 AI 里开一个写好内容的新对话，让它帮着做皮肤。
            guard tested[engineId] == true else { return }
            SkinMaker.open(engineId: engineId)
        case "skins":
            let list = DeckDesign.allSkins().map { ["id": $0.id, "name": $0.name, "note": $0.note, "look": DeckDesign.look($0.id), "preview": SetupController.preview($0.id)] }
            call("window.onSkins(\(jsonString(list)))")
        case "mic":
            // 第 05 步：现在就弹 macOS 的麦克风授权。之前拒绝过的，系统不会再弹，只能去系统设置里打开。
            if AVCaptureDevice.authorizationStatus(for: .audio) == .notDetermined {
                AVCaptureDevice.requestAccess(for: .audio) { _ in DispatchQueue.main.async { self.call("window.onMic(\(jsonString(SetupController.micState())))") } }
            } else {
                call("window.onMic(\(jsonString(SetupController.micState())))")
            }
        case "wInstall": openTerminal(Recap.installCommand, title: "安装转文字程序", kind: "whisper")
        case "wModel": openTerminal(Recap.modelCommand, title: "下载转文字模型", kind: "model")
        case "wCheck": call("window.onWhisper(\(jsonString(SetupController.whisperState())))")
        case "micSettings":
            NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Microphone")!)
        case "mailboxes":
            // 第 06 步：读“邮件”App 里的邮箱。第一次读时 macOS 会问要不要让 TaskDeck 控制“邮件”。
            DispatchQueue.global().async {
                let result = Mail.accounts()
                DispatchQueue.main.async { self.call("window.onMailboxes(\(jsonString(["list": result.list, "problem": result.problem ?? ""])))") }
            }
        case "automationSettings":
            NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Automation")!)
        case "quit":
            NSApp.terminate(nil)
        case "cancel":
            // 装好以后再打开是“设置”：点“取消”只关掉这个框，什么都不改，工卡照常开着。
            window.orderOut(nil)
            NSApp.setActivationPolicy(.accessory)
            onFinish?()
        default: break
        }
    }

    // 在“终端”里打开一条命令：用户自己看着它装、自己在里面登录。本程序不经手任何密码。
    func openTerminal(_ command: String, title: String, kind: String) {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("taskdeck-\(UUID().uuidString.prefix(8)).command")
        try? SetupController.terminalScript(command, title: title, kind: kind).write(to: file, atomically: true, encoding: .utf8)
        try? FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: file.path)
        NSWorkspace.shared.open([file], withApplicationAt: URL(fileURLWithPath: "/System/Applications/Utilities/Terminal.app"), configuration: NSWorkspace.OpenConfiguration())
    }

    // 终端里跑的那段脚本。kind：install（装 AI 工具）、login（登录）、whisper（装转文字程序）、model（下载转文字模型）。
    // 全新的电脑上没有 npm、没有 Homebrew：命令要用到哪个，就先把哪个装上，再跑命令；跑完明说成了还是没成、下一步点哪里。
    static func terminalScript(_ command: String, title: String, kind: String) -> String {
        func quote(_ text: String) -> String { "'" + text.replacingOccurrences(of: "'", with: "'\\''") + "'" }
        var lines = ["#!/bin/zsh -l", "export PATH=\"$HOME/.local/bin:$HOME/.local/node/bin:$PATH\"", "echo \(quote("— \(title) —"))"]
        if command.hasPrefix("npm ") {
            // Node.js 官方包，解到个人文件夹里，不用密码；下载完对一遍官方给的校验值。
            lines.append(#"""
if ! command -v npm >/dev/null 2>&1; then
  echo "这台电脑还没有 Node.js（npm 是它带的）。先装一份到你的个人文件夹，不用密码，约 50 MB……"
  arch="$(uname -m)"; [ "$arch" = "arm64" ] || arch="x64"
  base="https://nodejs.org/dist/latest-v24.x"
  line="$(curl -fsSL "$base/SHASUMS256.txt" | grep "darwin-$arch.tar.gz$" | head -1)"
  want="${line%% *}"; name="${line##* }"
  tmp="$(mktemp -d)"
  if [ -n "$name" ] && curl -fL --progress-bar -o "$tmp/$name" "$base/$name" && [ "$(shasum -a 256 "$tmp/$name" | awk '{print $1}')" = "$want" ]; then
    mkdir -p "$HOME/.local/node" && tar -xzf "$tmp/$name" -C "$HOME/.local/node" --strip-components 1 && echo "✓ Node.js 装好了。"
  else
    echo "✗ Node.js 没下载成，多半是网络问题。"
  fi
  rm -rf "$tmp"; rehash
fi
"""#)
        }
        if command.hasPrefix("brew ") {
            lines.append(#"""
[ -x /opt/homebrew/bin/brew ] && eval "$(/opt/homebrew/bin/brew shellenv)"
[ -x /usr/local/bin/brew ] && eval "$(/usr/local/bin/brew shellenv)"
if ! command -v brew >/dev/null 2>&1; then
  echo "这台电脑还没有 Homebrew（装转文字程序要用它）。现在先装 Homebrew："
  echo "· 会问一次这台电脑的开机密码，输入时屏幕上不显示，输完按回车。"
  echo "· 第一次要几分钟，中间按提示按一次回车。"
  /bin/bash -c "$(curl -fsSL https://raw.githubusercontent.com/Homebrew/install/HEAD/install.sh)"
  [ -x /opt/homebrew/bin/brew ] && eval "$(/opt/homebrew/bin/brew shellenv)"
  [ -x /usr/local/bin/brew ] && eval "$(/usr/local/bin/brew shellenv)"
fi
"""#)
        }
        lines.append("echo \(quote(command))")
        if kind == "login" {
            lines += [command, "echo", "echo \(quote("登录完，回到工卡的设置框，点“试连”。"))"]
        } else {
            let next = kind == "install" ? "回到工卡的设置框，点“试连”。" : "回到工卡的设置框，点“重新检查”。"
            lines += ["if \(command); then", "  echo; echo \(quote("✓ 装好了。" + next))", "else",
                      "  echo; echo \(quote(kind == "install" ? "✗ 没装成。把上面最后几行报错发给给你这个工卡的人。" : "✗ 没装成。不装也能用工卡和录音，只是暂时没有文字回顾；可以把上面最后几行报错发给给你这个工卡的人。"))", "fi"]
        }
        lines.append("exec /bin/zsh -l")
        return lines.joined(separator: "\n") + "\n"
    }

    static let page = #"""
<!doctype html><html lang="zh-CN"><head><meta charset="utf-8"><style>
:root { --orange: #ff7a1a; --orange-dim: rgba(255,122,26,0.35); --green: #3dff7a; --red: #ff3b30; --fg: #f4efe6; --muted: #9c9284; }
* { box-sizing: border-box; }
html, body { margin: 0; background: #000; color: var(--fg); font-family: "PingFang SC", -apple-system, sans-serif; -webkit-user-select: none; }
.stripe { height: 14px; background: repeating-linear-gradient(-45deg, var(--orange) 0 10px, #000 10px 20px); background-size: 28.28px 100%; animation: march 0.8s linear infinite; }
@keyframes march { to { background-position: 28.28px 0; } }
.wrap { padding: 34px 34px 24px; }
.code { font: 700 12px/1 "Barlow Condensed", "Helvetica Neue", sans-serif; letter-spacing: 0.24em; color: var(--orange); }
h1 { margin: 8px 0 4px; font: 900 44px/1 "Songti SC", serif; letter-spacing: -0.03em; }
.lead { color: var(--muted); font-size: 14px; margin: 0 0 22px; }
.step { border: 1px solid var(--orange-dim); padding: 16px 18px; margin-bottom: 14px; position: relative; }
.step > .num { position: absolute; right: 14px; top: 10px; font: 800 30px/1 "Barlow Condensed", "Helvetica Neue", sans-serif; color: var(--orange-dim); }
.step h2 { margin: 0 0 12px; font-size: 17px; font-weight: 700; color: var(--orange); letter-spacing: 0.04em; }
input[type=text] { width: 100%; background: #0b0907; border: 1px solid var(--orange-dim); color: var(--fg); font-size: 22px; font-weight: 700; padding: 10px 12px; outline: none; -webkit-user-select: text; }
input[type=text]:focus { border-color: var(--orange); }
.photo { display: flex; align-items: center; gap: 16px; }
.photo .pic { width: 84px; height: 84px; border: 1px solid var(--orange); background: #0b0907 center/cover no-repeat; display: flex; align-items: center; justify-content: center; font: 900 38px serif; color: var(--orange); }
button { font: 700 14px "PingFang SC", sans-serif; letter-spacing: 0.06em; padding: 9px 16px; border: 1px solid var(--orange); background: transparent; color: var(--orange); cursor: pointer; }
button:hover { background: rgba(255,122,26,0.12); }
button.primary { background: var(--orange); color: #000; }
button:disabled { opacity: 0.35; cursor: default; }
.engines { display: grid; grid-template-columns: repeat(5, 1fr); gap: 6px; margin-bottom: 12px; }
.engine { padding: 12px 4px; text-align: center; border: 1px solid var(--orange-dim); cursor: pointer; font-weight: 700; font-size: 15px; color: var(--fg); position: relative; }
.engine[data-on] { border-color: var(--orange); background: var(--orange); color: #000; }
.engine[data-ok]::after { content: "●"; position: absolute; right: 5px; top: 3px; font-size: 9px; color: var(--green); }
.status { min-height: 92px; font-size: 13.5px; line-height: 1.6; color: var(--muted); }
.status b { color: var(--fg); }
.status .ok { color: var(--green); font-weight: 700; }
.status .bad { color: var(--red); font-weight: 700; }
.cmd { display: flex; gap: 6px; margin: 8px 0; }
.cmd code { flex: 1; background: #0b0907; border: 1px dashed var(--orange-dim); padding: 8px 10px; font: 12.5px Menlo, monospace; color: var(--fg); overflow-x: auto; white-space: nowrap; -webkit-user-select: text; }
.row { display: flex; gap: 8px; flex-wrap: wrap; margin-top: 8px; }
.foot { display: flex; justify-content: space-between; align-items: center; margin-top: 18px; }
.foot .why { color: var(--muted); font-size: 13px; }
.quit { border: none; color: var(--muted); padding: 0; font-weight: 400; letter-spacing: 0; }
.quit:hover { background: none; color: var(--fg); }
.foot { position: sticky; bottom: 0; background: #000; padding: 12px 0 14px; margin-top: 4px; border-top: 1px solid var(--orange-dim); }
.groups { display: flex; flex-direction: column; gap: 8px; font-size: 14px; }
.group { display: grid; grid-template-columns: 9em 3em 1fr; gap: 8px; align-items: baseline; }
.group b { color: var(--fg); }
.group .n { font: 800 22px/1 "Barlow Condensed", "Helvetica Neue", sans-serif; color: var(--orange); }
.group .names { color: var(--muted); font-size: 12.5px; line-height: 1.5; }
.note { color: var(--muted); font-size: 13px; line-height: 1.6; margin: 10px 0 0; }
.note b { color: var(--fg); }
.picks { display: flex; flex-direction: column; gap: 6px; margin-bottom: 8px; }
.pick { display: flex; gap: 10px; align-items: flex-start; padding: 10px 12px; border: 1px solid var(--orange-dim); cursor: pointer; font-size: 14.5px; line-height: 1.45; }
.pick i { flex: none; width: 14px; height: 14px; margin-top: 3px; border: 2px solid var(--orange); border-radius: 50%; box-sizing: border-box; }
.pick[data-on] { border-color: var(--orange); background: rgba(255,122,26,0.10); }
.pick[data-on] i { background: var(--orange); box-shadow: inset 0 0 0 2px #000; }
.pick small { display: block; color: var(--muted); font-size: 12.5px; }
.dots::after { content: ""; animation: dots 1.2s steps(4) infinite; }
/* 左边的安装进度 */
.shell { display: flex; align-items: flex-start; }
.side { flex: none; width: 240px; position: sticky; top: 0; height: calc(100vh - 14px); padding: 34px 0 24px 26px; display: flex; flex-direction: column; }
.side .code { margin-bottom: 14px; }
.side .at { font: 900 34px/1 "Songti SC", serif; letter-spacing: -0.02em; }
.side .at small { font: 700 14px "PingFang SC", sans-serif; color: var(--muted); letter-spacing: 0.04em; margin-left: 6px; }
.side .now { margin: 10px 0 12px; min-height: 40px; font-size: 13.5px; line-height: 1.5; color: var(--fg); }
.side .now b { color: var(--orange); }
.side .bar { height: 10px; border: 1px solid var(--orange-dim); padding: 2px; display: flex; gap: 2px; margin-bottom: 16px; }
.side .bar i { flex: 1; background: rgba(255,122,26,0.12); }
.side .bar i[data-s="done"] { background: var(--green); }
.side .bar i[data-s="now"] { background: var(--orange); animation: blinkbar 1s steps(2, jump-none) infinite; }
.side .bar i[data-s="skip"] { background: rgba(255,122,26,0.4); }
@keyframes blinkbar { 50% { opacity: 0.35; } }
.side ol { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 4px; }
.side li { display: grid; grid-template-columns: 26px 1fr; align-items: center; padding: 8px 8px 8px 0; cursor: pointer; border-left: 3px solid transparent; padding-left: 9px; }
.side li:hover { background: rgba(255,122,26,0.08); }
.side li .n { font: 800 17px/1 "Barlow Condensed", "Helvetica Neue", sans-serif; color: var(--orange-dim); }
.side li .t { font-size: 14.5px; font-weight: 700; color: var(--muted); }
.side li .s { grid-column: 2; font-size: 12px; color: var(--muted); margin-top: 1px; }
.side li[data-s="done"] .n, .side li[data-s="done"] .s { color: var(--green); }
.side li[data-s="done"] .t { color: var(--fg); }
.side li[data-s="now"] { border-left-color: var(--orange); background: rgba(255,122,26,0.12); }
.side li[data-s="now"] .n, .side li[data-s="now"] .t, .side li[data-s="now"] .s { color: var(--orange); }
.side li[data-s="off"] { opacity: 0.4; }
.main { flex: 1 1 0; min-width: 0; }
.step[data-now] { border-color: var(--orange); box-shadow: 0 0 0 1px var(--orange); }
/* 08 皮肤 */
.skins { display: grid; grid-template-columns: repeat(3, 1fr); gap: 10px; }
.skin { border: 1px solid var(--orange-dim); padding: 10px 10px 12px; cursor: pointer; text-align: center; }
.skin .shot { height: 210px; display: flex; align-items: flex-end; justify-content: center; margin-bottom: 10px; }
.skin img { max-width: 100%; max-height: 210px; display: block; }
.skin .shot:empty::before { content: "自己做的"; align-self: center; color: var(--orange-dim); font-weight: 700; }
.skins { grid-template-columns: repeat(3, minmax(0, 1fr)); }
.skin b { display: block; font-size: 15px; color: var(--fg); }
.skin small { display: block; font-size: 12px; color: var(--muted); line-height: 1.45; margin-top: 3px; }
.skin[data-on] { border-color: var(--orange); background: rgba(255,122,26,0.12); box-shadow: 0 0 0 1px var(--orange); }
.skin[data-on] b { color: var(--orange); }
@keyframes dots { 0% { content: ""; } 25% { content: "."; } 50% { content: ".."; } 75% { content: "..."; } }
/* —— 设置框跟着皮肤换样子：苹果风、Loopy 共用一套圆角浅色的写法，各自只换颜色 —— */
html[data-look="apple"] { --orange: #007aff; --orange-dim: rgba(60,60,67,0.16); --green: #28a745; --red: #ff3b30; --fg: #1d1d1f; --muted: #6e6e73; --tint: rgba(0,122,255,0.10); --card: rgba(255,255,255,0.78); --field: #fff; --page: linear-gradient(160deg, #eef0f7 0%, #e9e6f5 55%, #f3ecf1 100%); --foot: rgba(238,238,246,0.92); --on: #fff; }
html[data-look="loopy"] { --orange: #f0447f; --orange-dim: rgba(240,68,127,0.24); --green: #159a5c; --red: #e02d50; --fg: #5a1f3b; --muted: #a8607f; --tint: rgba(240,68,127,0.12); --card: rgba(255,255,255,0.72); --field: #fff; --page: linear-gradient(160deg, #ffe6ef 0%, #ffd3e3 60%, #ffdce9 100%); --foot: rgba(255,222,234,0.94); --on: #fff; }
html[data-look="apple"], html[data-look="apple"] body, html[data-look="loopy"], html[data-look="loopy"] body { background: transparent; }
html[data-look="apple"] body, html[data-look="loopy"] body { background: var(--page); background-attachment: fixed; min-height: 100vh; font-family: -apple-system, "SF Pro Text", "PingFang SC", sans-serif; }
html[data-look="apple"] .stripe, html[data-look="loopy"] .stripe { height: 28px; background: none; animation: none; }
html[data-look="apple"] .code, html[data-look="loopy"] .code { font: 600 12px/1 -apple-system, "PingFang SC", sans-serif; letter-spacing: 0.08em; }
html[data-look="apple"] h1, html[data-look="loopy"] h1 { font: 800 38px/1.1 -apple-system, "SF Pro Display", "PingFang SC", sans-serif; letter-spacing: -0.02em; }
html[data-look="apple"] .step, html[data-look="loopy"] .step { border: 1px solid transparent; border-radius: 20px; background: var(--card); box-shadow: 0 1px 2px rgba(0,0,0,0.04), 0 8px 24px rgba(0,0,0,0.05); padding: 18px 20px; }
html[data-look="apple"] .step[data-now], html[data-look="loopy"] .step[data-now] { border-color: var(--orange); box-shadow: 0 0 0 3px var(--tint), 0 8px 24px rgba(0,0,0,0.06); }
html[data-look="apple"] .step > .num, html[data-look="loopy"] .step > .num { font: 800 26px/1 -apple-system, "SF Pro Rounded", sans-serif; }
html[data-look="apple"] .step h2, html[data-look="loopy"] .step h2 { letter-spacing: 0; color: var(--fg); }
html[data-look="apple"] input[type=text], html[data-look="loopy"] input[type=text] { background: var(--field); border-radius: 12px; }
html[data-look="apple"] .photo .pic, html[data-look="loopy"] .photo .pic { border-radius: 50%; background-color: var(--tint); border-color: transparent; font: 800 36px -apple-system, "PingFang SC", sans-serif; }
html[data-look="apple"] button, html[data-look="loopy"] button { border-radius: 999px; letter-spacing: 0; font-family: -apple-system, "PingFang SC", sans-serif; }
html[data-look="apple"] button:hover, html[data-look="loopy"] button:hover { background: var(--tint); }
html[data-look="apple"] button.primary, html[data-look="loopy"] button.primary { color: var(--on); }
html[data-look="apple"] button.primary:hover, html[data-look="loopy"] button.primary:hover { background: var(--orange); filter: brightness(1.06); }
html[data-look="apple"] .quit, html[data-look="loopy"] .quit, html[data-look="apple"] .quit:hover, html[data-look="loopy"] .quit:hover { background: none; }
html[data-look="apple"] .engine, html[data-look="loopy"] .engine { border-radius: 12px; background: var(--field); }
html[data-look="apple"] .engine[data-on], html[data-look="loopy"] .engine[data-on] { background: var(--orange); color: var(--on); }
html[data-look="apple"] .cmd code, html[data-look="loopy"] .cmd code { background: var(--field); border-style: solid; border-radius: 10px; }
html[data-look="apple"] .foot, html[data-look="loopy"] .foot { background: var(--foot); -webkit-backdrop-filter: blur(18px); margin: 4px -34px 0; padding: 12px 34px 14px; }
html[data-look="apple"] .group .n, html[data-look="loopy"] .group .n { font: 800 20px/1 -apple-system, "SF Pro Rounded", sans-serif; }
html[data-look="apple"] .pick, html[data-look="loopy"] .pick { border-radius: 14px; background: var(--field); }
html[data-look="apple"] .pick[data-on], html[data-look="loopy"] .pick[data-on] { background: var(--tint); }
html[data-look="apple"] .pick[data-on] i, html[data-look="loopy"] .pick[data-on] i { box-shadow: inset 0 0 0 2px #fff; }
html[data-look="apple"] .side .at, html[data-look="loopy"] .side .at { font: 800 30px/1 -apple-system, "SF Pro Display", "PingFang SC", sans-serif; }
html[data-look="apple"] .side .bar, html[data-look="loopy"] .side .bar { border: 0; padding: 0; height: 8px; gap: 3px; }
html[data-look="apple"] .side .bar i, html[data-look="loopy"] .side .bar i { border-radius: 999px; background: var(--orange-dim); }
html[data-look="apple"] .side .bar i[data-s="skip"], html[data-look="loopy"] .side .bar i[data-s="skip"] { background: var(--orange-dim); }
html[data-look="apple"] .side .bar i[data-s="done"], html[data-look="loopy"] .side .bar i[data-s="done"] { background: var(--green); }
html[data-look="apple"] .side .bar i[data-s="now"], html[data-look="loopy"] .side .bar i[data-s="now"] { background: var(--orange); }
html[data-look="apple"] .side li, html[data-look="loopy"] .side li { border-left: 0; border-radius: 12px; padding-left: 12px; }
html[data-look="apple"] .side li:hover, html[data-look="loopy"] .side li:hover { background: var(--tint); }
html[data-look="apple"] .side li .n, html[data-look="loopy"] .side li .n { font: 700 15px/1 -apple-system, "SF Pro Rounded", sans-serif; color: var(--muted); }
html[data-look="apple"] .side li[data-s="now"], html[data-look="loopy"] .side li[data-s="now"] { background: var(--tint); }
html[data-look="apple"] .skin, html[data-look="loopy"] .skin { border-radius: 16px; background: var(--field); }
html[data-look="apple"] .skin[data-on], html[data-look="loopy"] .skin[data-on] { background: var(--tint); box-shadow: 0 0 0 2px var(--orange); }
html[data-look="loopy"] h1, html[data-look="loopy"] .side .at { font-weight: 900; }
html[data-look="loopy"] .step { border-radius: 26px; }
</style></head><body>
<div class="stripe"></div>
<div class="shell">
<aside class="side">
  <div class="code">PROGRESS / 安装进度</div>
  <div class="at"><span id="side-at">第 1 步</span><small>共 8 步</small></div>
  <div class="now" id="side-now"></div>
  <div class="bar" id="side-bar"></div>
  <ol id="side-list"></ol>
</aside>
<div class="main">
<div class="wrap">
  <div class="code">TASKDECK · FIRST BOOT / 初次设置</div>
  <h1>设置你的工卡</h1>
  <p class="lead">从上往下填，带“可以不”的可以跳过，左边能看到现在到第几步。以后要改，点屏幕右上角菜单栏的 L 图标。</p>

  <div class="step"><span class="num">01</span><h2>名字</h2>
    <input type="text" id="name" maxlength="20" placeholder="工卡上显示的名字"></div>

  <div class="step"><span class="num">02</span><h2>照片（可以不选）</h2>
    <div class="photo"><div class="pic" id="pic"></div><div><button id="photo">选照片</button><div class="lead" style="margin:8px 0 0">不选就用名字的第一个字。</div></div></div></div>

  <div class="step"><span class="num">03</span><h2>背后接哪个 AI</h2>
    <div class="engines" id="engines"></div>
    <div class="status" id="status">选一家。修理出问题的任务、读邮件、帮你回信，都用它。</div></div>

  <div class="step"><span class="num">04</span><h2>这台电脑上的自动任务</h2>
    <div class="groups" id="groups"><span class="dots">正在找</span></div>
    <p class="note" id="groups-note">工卡每 5 分钟重新找一遍，以后新建的任务会自己出现。只有<b>本机定时任务</b>能看出上次跑成了还是出错；Claude 定时任务和 Codex 自动任务只能列出来。</p></div>

  <div class="step"><span class="num">05</span><h2>录音（可以不开）</h2>
    <div id="mic"></div>
    <p class="note">录音只存在这台电脑上。每过完一个小时，工卡在本机把这一小时的录音转成文字，再让第 03 步选的 AI 写成一句总结、几条纪要和待办；每天 23:00 以后写一份每日总结。声音不出这台电脑，交给 AI 的只有文字稿。现在跳过也行，以后第一次点工卡上的“录音”时会再问。</p>
    <div class="status" id="whisper" style="min-height:0;margin-top:12px"></div></div>

  <div class="step"><span class="num">06</span><h2>接哪个邮箱（可以不接）</h2>
    <div class="picks" id="boxes"></div>
    <div id="box-status" class="note"></div></div>

  <div class="step" id="step7"><span class="num">07</span><h2>邮件怎么提醒</h2>
    <div class="picks" id="modes"></div>
    <p class="note">读过或回过的信会自己消失。每 10 分钟查一次，只看最近 3 天收件箱里的信。工卡只读不发，回信都在你选的 AI 里完成，你说发它才发。</p></div>

  <div class="step"><span class="num">08</span><h2>皮肤</h2>
    <div class="skins" id="skins"></div>
    <p class="note">每个皮肤上的信息一样多，只是样子不同。以后想换：在工卡上点右键，选“换皮肤”。</p>
    <div class="row"><button id="make-skin">让 AI 帮我做一个自己的皮肤</button><button id="reload-skins">重新读皮肤</button></div>
    <p class="note" id="make-note">点了会在第 03 步选的 AI 里打开一个新对话，要说的话已经写好。它先问你想要什么样子，做好后回来点“重新读皮肤”，新皮肤就出现在上面。</p></div>

  <div class="foot"><button class="quit" id="quit">退出</button><span class="why" id="why"></span><button class="primary" id="finish" disabled>完成</button></div>
</div>
</div>
</div>
<script>
(function () {
  var S = __INITIAL__, state = {}, post = function (o) { webkit.messageHandlers.setup.postMessage(o); };
  var $ = function (id) { return document.getElementById(id); };
  var esc = function (t) { return String(t).replace(/[&<>"]/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]; }); };
  $('name').value = S.name || '';
  function setPic(src) { var p = $('pic'); if (src) { p.style.backgroundImage = 'url(' + src + ')'; p.textContent = ''; } else { p.style.backgroundImage = ''; p.textContent = ($('name').value.trim() || '?').slice(0, 1); } }
  setPic(S.avatar);
  S.engines.forEach(function (e) {
    var b = document.createElement('div'); b.className = 'engine'; b.textContent = e.name; b.dataset.id = e.id;
    b.addEventListener('click', function () { choose(e.id); }); $('engines').appendChild(b);
  });
  function engineOf(id) { return S.engines.filter(function (e) { return e.id === id; })[0]; }
  function choose(id) {
    S.engine = id;
    Array.prototype.forEach.call(document.querySelectorAll('.engine'), function (n) { if (n.dataset.id === id) n.setAttribute('data-on', ''); else n.removeAttribute('data-on'); });
    $('status').innerHTML = '<span class="dots">正在看 ' + esc(engineOf(id).name) + ' 装了没有</span>';
    post({ action: 'check', engine: id }); check();
  }
  function cmdRow(label, text, action) {
    return '<div class="cmd"><code>' + esc(text) + '</code><button data-copy="' + esc(text) + '">复制</button><button data-run="' + action + '">' + label + '</button></div>';
  }
  window.onCheck = function (r) {
    if (r.engine !== S.engine) return;
    var e = engineOf(r.engine); state[r.engine] = state[r.engine] || {}; state[r.engine].installed = r.installed; if (r.tested) state[r.engine].ok = true;
    var html = '<b>' + esc(e.name) + '</b>：' + esc(e.note) + '<br>';
    if (!r.installed) html += '<span class="bad">还没装。</span>在“终端”里运行下面这条命令安装（点右边按钮会替你打开终端）：' + cmdRow('打开终端安装', e.install, 'install') + '装好后点<b>重新检查</b>。<div class="row"><button data-run="check">重新检查</button></div>';
    else if (state[r.engine].ok) html += '<span class="ok">已装好，已连通。</span>';
    else html += '<span class="ok">已装好。</span>没登录过的话先登录，再点<b>试连</b>（会真的问它一句话，约半分钟）：' + cmdRow('打开终端登录', e.login, 'login') + '<div class="row"><button data-run="test">试连</button></div>';
    $('status').innerHTML = html; check();
  };
  window.onTest = function (r) {
    if (r.engine !== S.engine) return;
    state[r.engine] = state[r.engine] || {}; state[r.engine].ok = r.ok;
    Array.prototype.forEach.call(document.querySelectorAll('.engine'), function (n) { if (state[n.dataset.id] && state[n.dataset.id].ok) n.setAttribute('data-ok', ''); else n.removeAttribute('data-ok'); });
    if (r.ok) window.onCheck({ engine: r.engine, installed: true, tested: true });
    else { var e = engineOf(r.engine); $('status').innerHTML = '<span class="bad">没连通：</span>' + esc(r.problem) + '<br>多半是还没登录。' + cmdRow('打开终端登录', e.login, 'login') + '<div class="row"><button data-run="test">再试一次</button></div>'; }
    check();
  };
  window.onPhoto = function (r) { setPic(r.src); };
  document.addEventListener('click', function (ev) {
    var t = ev.target;
    if (t.dataset.copy) { post({ action: 'copy', text: t.dataset.copy }); t.textContent = '已复制'; setTimeout(function () { t.textContent = '复制'; }, 1500); }
    if (t.dataset.run === 'install' || t.dataset.run === 'login') post({ action: t.dataset.run, engine: S.engine });
    if (t.dataset.run === 'check') choose(S.engine);
    if (t.dataset.run === 'test') { $('status').innerHTML = '<span class="dots">正在试连 ' + esc(engineOf(S.engine).name) + '，问它一句话</span>'; post({ action: 'test', engine: S.engine }); }
  });
  function check() {
    var name = $('name').value.trim(), ok = S.engine && state[S.engine] && state[S.engine].ok;
    $('finish').disabled = !(name && ok);
    $('why').textContent = !name ? '先填名字' : !S.engine ? '再选一家 AI' : !ok ? '选的 AI 试连成功后才能完成' : '';
    if (!$('pic').style.backgroundImage) setPic('');
  }
  $('name').addEventListener('input', check);
  $('photo').addEventListener('click', function () { post({ action: 'photo' }); });
  $('quit').addEventListener('click', function () { post({ action: S.settings ? 'cancel' : 'quit' }); });
  // 装好以后再打开，这个框就是“设置”：每一项都能改，改完点“保存”；点“取消”什么都不改。
  if (S.settings) {
    document.querySelector('.wrap > .code').textContent = 'TASKDECK · SETTINGS / 设置';
    document.querySelector('.wrap > h1').textContent = '设置';
    document.querySelector('.wrap > .lead').textContent = '每一项都能改，改完点右下角的“保存”。点左边哪一项就跳到哪一项。';
    document.querySelector('.side > .code').textContent = 'SETTINGS / 设置';
    $('quit').textContent = '取消'; $('finish').textContent = '保存';
    document.querySelector('.side .at small').textContent = '共 8 项';
  }
  $('finish').addEventListener('click', function () { if (!$('finish').disabled) post({ action: 'finish', name: $('name').value, engine: S.engine, mailAccount: S.mailAccount || '', mailMode: S.mailMode || 'important', skin: S.skin || 'eva' }); });
  // —— 04 自动任务 ——
  window.onTasks = function (groups) {
    var total = 0;
    $('groups').innerHTML = groups.map(function (g) {
      total += g.count;
      var names = g.tasks.slice(0, 8).map(esc).join('、') + (g.tasks.length > 8 ? ' 等' : '');
      return '<div class="group"><b>' + esc(g.name) + '</b><span class="n">' + g.count + '</span><span class="names">' + (g.count ? names : '没有') + '</span></div>';
    }).join('');
    if (total === 0) $('groups').innerHTML = '<div class="note" style="margin:0">这台电脑上还没有自动任务，以后建了会自动出现。</div>';
  };
  post({ action: 'scan' });
  // —— 05 录音 ——
  window.onMic = function (state) {
    S.mic = state;
    $('mic').innerHTML = state === 'granted' ? '<span class="status"><span class="ok">已允许用麦克风。</span></span>'
      : state === 'denied' ? '<div class="note" style="margin:0 0 8px"><span class="bad" style="color:var(--red);font-weight:700">之前点过“不允许”。</span>系统不会再弹窗，要在“系统设置 → 隐私与安全性 → 麦克风”里打开 TaskDeck。</div><button data-run="micSettings">打开系统设置</button>'
      : '<button data-run="mic">允许用麦克风</button><span class="note" style="margin-left:10px">点了会弹出 macOS 的询问，点“允许”。</span>';
  };
  window.onMic(S.mic);
  // 转文字工具：没装也能录，录音先留着，装好后自动补上。
  window.onWhisper = function (w) {
    var html = '<b>转文字工具</b>：';
    if (w.bin && w.model) html += '<span class="ok">已装好。</span>';
    else {
      html += '<span class="bad">还没装' + (w.bin ? '模型' : w.model ? '程序' : '') + '。</span>没装也能录，录音先留着，装好后自动补上。用的是开源的 whisper.cpp，在本机运行。';
      if (!w.bin) html += '<br>装程序（电脑上没有 Homebrew 的话会先装它，要输一次开机密码）：' + cmdRow('打开终端安装', w.install, 'wInstall');
      if (!w.model) html += (w.bin ? '<br>' : '') + '下载模型（约 1.6 GB）：' + cmdRow('打开终端下载', w.modelCommand, 'wModel');
      html += '装好后点<b>重新检查</b>。<div class="row"><button data-run="wCheck">重新检查</button></div>';
    }
    $('whisper').innerHTML = html;
  };
  window.onWhisper(S.whisper);
  // —— 06 邮箱、07 提醒方式 ——
  var boxes = S.mailAccount ? [{ name: S.mailAccount, address: '' }] : [], boxesRead = false;
  function pick(id, title, small, on) { return '<div class="pick" data-pick="' + esc(id) + '"' + (on ? ' data-on' : '') + '><i></i><div>' + esc(title) + (small ? '<small>' + esc(small) + '</small>' : '') + '</div></div>'; }
  function drawBoxes() {
    $('boxes').innerHTML = pick('box:', '不接邮箱', '', !S.mailAccount) + boxes.map(function (b) { return pick('box:' + b.name, b.name, b.address, S.mailAccount === b.name); }).join('');
    if (!boxesRead) $('box-status').innerHTML = '工卡读的是 Mac 自带“邮件”App 里的邮箱。<div class="row"><button data-run="mailboxes">读取“邮件”里的邮箱</button></div>第一次读时 macOS 会问“TaskDeck 想要控制‘邮件’”，点“好”。';
    $('step7').style.display = S.mailAccount ? '' : 'none';
    $('modes').innerHTML = pick('mode:all', '每封都提醒', '没读、没回的信都放进“等你处理”', S.mailMode === 'all')
      + pick('mode:important', 'AI 先读一遍，重要的才提醒', '用第 03 步选的 AI 读，广告、通知、群发的不提醒；每封写一句摘要和两种回复思路', S.mailMode !== 'all');
  }
  window.onMailboxes = function (r) {
    if (r.problem) {
      $('box-status').innerHTML = '<span style="color:var(--red);font-weight:700">' + esc(r.problem) + '</span><div class="row"><button data-run="mailboxes">再读一次</button>' + (r.problem.indexOf('自动化') >= 0 ? '<button data-run="automationSettings">打开系统设置</button>' : '') + '</div>';
      return;
    }
    boxesRead = true; boxes = r.list;
    if (S.mailAccount && !boxes.some(function (b) { return b.name === S.mailAccount; })) S.mailAccount = '';
    $('box-status').innerHTML = '找到 ' + boxes.length + ' 个邮箱，选一个。';
    drawBoxes();
  };
  drawBoxes();
  document.addEventListener('click', function (ev) {
    var node = ev.target.closest && ev.target.closest('[data-pick]');
    if (node) {
      var v = node.getAttribute('data-pick');
      if (v.indexOf('box:') === 0) S.mailAccount = v.slice(4); else S.mailMode = v.slice(5);
      drawBoxes(); return;
    }
    var run = ev.target.dataset && ev.target.dataset.run;
    if (run === 'mic' || run === 'micSettings' || run === 'automationSettings' || run === 'wInstall' || run === 'wModel' || run === 'wCheck') post({ action: run });
    if (run === 'mailboxes') { $('box-status').innerHTML = '<span class="dots">正在读“邮件”里的邮箱</span>'; post({ action: 'mailboxes' }); }
  });
  // —— 08 皮肤 ——
  function drawSkins() {
    $('skins').innerHTML = (S.skins || []).map(function (k) {
      return '<div class="skin" data-skin="' + esc(k.id) + '"' + (k.id === (S.skin || 'apple') ? ' data-on' : '') + '><div class="shot">' + (k.preview ? '<img alt="" src="' + k.preview + '">' : '') + '</div><b>' + esc(k.name) + '</b><small>' + esc(k.note) + '</small></div>';
    }).join('');
  }
  // 设置框自己也跟着选的皮肤换样子：一点皮肤，整个框马上变。
  function applyLook() {
    var k = (S.skins || []).filter(function (x) { return x.id === (S.skin || 'apple'); })[0], look = (k && k.look) || 'apple';
    if (document.documentElement.getAttribute('data-look') === look) return;
    document.documentElement.setAttribute('data-look', look); post({ action: 'look', look: look });
  }
  drawSkins(); applyLook();
  window.onSkins = function (list) { S.skins = list; if (!list.some(function (k) { return k.id === S.skin; })) S.skin = 'apple'; drawSkins(); applyLook(); progress(); };
  $('reload-skins').addEventListener('click', function () { post({ action: 'skins' }); });
  $('make-skin').addEventListener('click', function () {
    var ok = S.engine && state[S.engine] && state[S.engine].ok;
    if (!ok) { $('make-note').innerHTML = '<span style="color:var(--red);font-weight:700">先做完第 03 步：选一家 AI 并试连成功。</span>'; return; }
    post({ action: 'makeSkin', engine: S.engine });
    $('make-note').textContent = '已经在 ' + engineOf(S.engine).name + ' 里打开了新对话。做好后回来点“重新读皮肤”。';
  });
  document.addEventListener('click', function (ev) {
    var node = ev.target.closest && ev.target.closest('[data-skin]');
    if (node) { S.skin = node.getAttribute('data-skin'); drawSkins(); applyLook(); progress(); }
  });
  // —— 左边的安装进度 ——
  // 每一步的状态：done 做完了；skip 可以跳过、现在没做；todo 必须做、还没做；off 这一步现在用不上（没接邮箱时的 07）。
  // “现在到第几步”= 从上往下第一个必须做、还没做的；都做完了就是可以点“完成”。
  var scanned = false, STEPS = ['名字', '照片', '背后接哪个 AI', '这台电脑上的自动任务', '录音', '接哪个邮箱', '邮件怎么提醒', '皮肤'];
  function stepStates() {
    var aiOk = !!(S.engine && state[S.engine] && state[S.engine].ok), skinName = ((S.skins || []).filter(function (k) { return k.id === (S.skin || 'apple'); })[0] || {}).name || 'EVA';
    var recReady = S.mic === 'granted' && S.whisper && S.whisper.bin && S.whisper.model;
    return [
      $('name').value.trim() ? ['done', '已填'] : ['todo', '要填'],
      $('pic').style.backgroundImage ? ['done', '已选'] : ['skip', '可以不选'],
      aiOk ? ['done', '已连通'] : ['todo', !S.engine ? '要选一家' : !(state[S.engine] && state[S.engine].installed) ? '要先装好' : '要试连成功'],
      scanned ? ['done', '已找过'] : ['skip', '正在找'],
      recReady ? ['done', '麦克风和转文字都好了'] : ['skip', S.mic === 'granted' ? '可以录，转文字工具没装' : '可以不开'],
      S.mailAccount ? ['done', '已接'] : ['skip', '可以不接'],
      S.mailAccount ? ['done', S.mailMode === 'all' ? '每封都提醒' : '重要的才提醒'] : ['off', '没接邮箱，不用选'],
      ['done', skinName],
    ];
  }
  function progress() {
    var states = stepStates(), now = -1;
    states.forEach(function (st, i) { if (now < 0 && st[0] === 'todo') now = i; });
    var done = states.filter(function (st) { return st[0] === 'done'; }).length;
    $('side-at').textContent = now < 0 ? (S.settings ? '全部设置' : '可以完成了') : '第 ' + (now + 1) + ' 步';
    $('side-now').innerHTML = now < 0 ? (S.settings ? '点哪一项就跳到哪一项。改完点右下角的<b>保存</b>。' : '必须做的都做完了，点右下角的<b>完成</b>。') : '现在该做：<b>' + esc(STEPS[now]) + '</b>（' + esc(states[now][1]) + '）。已做完 ' + done + ' 步。';
    $('side-bar').innerHTML = states.map(function (st, i) { return '<i data-s="' + (i === now ? 'now' : st[0]) + '"></i>'; }).join('');
    $('side-list').innerHTML = states.map(function (st, i) {
      var s = i === now ? 'now' : st[0], mark = st[0] === 'done' ? '✓ ' : i === now ? '▶ ' : '';
      return '<li data-go="' + i + '" data-s="' + s + '"><span class="n">' + String(i + 1).padStart(2, '0') + '</span><span class="t">' + esc(STEPS[i]) + '</span><span class="s">' + mark + esc(st[1]) + '</span></li>';
    }).join('');
    Array.prototype.forEach.call(document.querySelectorAll('.main .step'), function (node, i) { if (i === now) node.setAttribute('data-now', ''); else node.removeAttribute('data-now'); });
    return JSON.stringify({ now: now + 1, done: done, states: states.map(function (st) { return st[0]; }) });
  }
  window.__progress = progress;
  $('side-list').addEventListener('click', function (ev) {
    var li = ev.target.closest && ev.target.closest('[data-go]');
    if (li) document.querySelectorAll('.main .step')[Number(li.getAttribute('data-go'))].scrollIntoView({ behavior: 'smooth', block: 'center' });
  });
  var oldTasks = window.onTasks; window.onTasks = function (groups) { scanned = true; oldTasks(groups); progress(); };
  ['onCheck', 'onTest', 'onPhoto', 'onMic', 'onWhisper', 'onMailboxes'].forEach(function (name) {
    var old = window[name]; window[name] = function (r) { if (name === 'onWhisper') S.whisper = r; old(r); progress(); };
  });
  $('name').addEventListener('input', progress);
  document.addEventListener('click', function () { setTimeout(progress, 0); });
  (S.tested || []).forEach(function (id) { state[id] = { ok: true }; });
  if (S.engine) choose(S.engine); else check();
  progress();
  $('name').focus();
})();
</script></body></html>
"""#
}

func jsonString(_ value: Any) -> String {
    (try? JSONSerialization.data(withJSONObject: value)).map { String(decoding: $0, as: UTF8.self) } ?? "null"
}
