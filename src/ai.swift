// 工卡背后接的 AI。
// 五家都用各自官方的命令行工具，一次性跑一个任务：
//   Claude    claude -p                         https://docs.claude.com/en/docs/claude-code
//   Codex     codex exec                        codex exec --help
//   Kimi      kimi -p                           https://www.kimi.com/code/docs/en/kimi-code-cli/reference/kimi-command.html
//   DeepSeek  dsh --profile headless            https://github.com/deepseek-ai/deepseek-harness/blob/master/docs/cli-help.md
//   Grok      grok -p                           https://docs.x.ai/build/cli/headless-scripting
// 总结：只要文字，不让它动文件。修理：允许改文件、跑命令（不弹确认），因为没人在电脑前点确认。

import Foundation

enum AIMode: String { case summary, repair, test }

struct AIEngine {
    let id: String
    let name: String
    let tool: String              // 命令名
    let install: String           // 官方安装命令（设置框里给用户复制）
    let login: String             // 登录命令（在“终端”里打开）
    let note: String              // 设置框里的一句说明
    var extraPaths: [String] = []
}

enum AI {
    static let engines: [AIEngine] = [
        AIEngine(id: "claude", name: "Claude", tool: "claude", install: "curl -fsSL https://claude.ai/install.sh | bash", login: "claude", note: "Anthropic 的 Claude Code。装好后在终端里运行一次 claude，按提示登录。"),
        AIEngine(id: "codex", name: "Codex", tool: "codex", install: "npm install -g --prefix ~/.local @openai/codex", login: "codex login", note: "OpenAI 的 Codex 命令行工具。", extraPaths: ["/Applications/Codex.app/Contents/Resources/codex"]),
        AIEngine(id: "kimi", name: "Kimi", tool: "kimi", install: "curl -fsSL https://code.kimi.com/kimi-code/install.sh | bash", login: "kimi login", note: "Moonshot 的 Kimi Code 命令行工具。"),
        AIEngine(id: "deepseek", name: "DeepSeek", tool: "dsh", install: "npm install -g --prefix ~/.local --cache \"$TMPDIR/dsh-npm-cache\" @deepseek-ai/dsh", login: "dsh web", note: "DeepSeek 官方的 DeepSeek Harness，还在早期测试，以后可能有大改动。"),
        AIEngine(id: "grok", name: "Grok", tool: "grok", install: "curl -fsSL https://x.ai/cli/install.sh | bash", login: "grok login", note: "xAI 的 Grok Build 命令行工具，需要 Grok 付费会员。"),
    ]

    static func engine(_ id: String?) -> AIEngine? { engines.first { $0.id == id } }

    // 图形程序启动时拿不到终端里的 PATH，常见的安装位置都补上。
    static var searchPath: String {
        let extra = [home.appendingPathComponent(".local/bin").path, home.appendingPathComponent(".local/node/bin").path, "/opt/homebrew/bin", "/usr/local/bin", home.appendingPathComponent(".npm-global/bin").path,
                     home.appendingPathComponent(".bun/bin").path, home.appendingPathComponent(".grok/bin").path, home.appendingPathComponent(".kimi-code/bin").path]
        return (extra + [ProcessInfo.processInfo.environment["PATH"] ?? "/usr/bin:/bin"]).joined(separator: ":")
    }

    static func locate(_ engine: AIEngine) -> String? {
        let fm = FileManager.default
        for folder in searchPath.split(separator: ":") {
            let candidate = "\(folder)/\(engine.tool)"
            if fm.isExecutableFile(atPath: candidate) { return candidate }
        }
        if let hit = engine.extraPaths.first(where: { fm.isExecutableFile(atPath: $0) }) { return hit }
        let found = shell("/bin/zsh", ["-lc", "command -v \(engine.tool)"]).trimmingCharacters(in: .whitespacesAndNewlines)
        return found.hasPrefix("/") && fm.isExecutableFile(atPath: found) ? found : nil
    }

    // 每家的参数。outFile 只有 Codex 用（它把最后一句回答写进文件，屏幕输出里夹着过程）。
    static func arguments(_ engine: AIEngine, mode: AIMode, prompt: String, cwd: String, outFile: String) -> [String] {
        let repair = mode == .repair
        switch engine.id {
        case "claude":
            return repair ? ["-p", prompt, "--dangerously-skip-permissions", "--output-format", "text"]
                          : ["-p", prompt, "--tools", "", "--no-session-persistence", "--output-format", "text"]
        case "codex":
            return ["exec", "--skip-git-repo-check", "-C", cwd, "-o", outFile] + (repair ? ["--dangerously-bypass-approvals-and-sandbox"] : ["--sandbox", "read-only", "--ephemeral"]) + [prompt]
        case "kimi":
            return ["-p", prompt]   // 官方：-p 模式本来就自动放行，不能再加 --yolo
        case "deepseek":
            return ["--profile", "headless", "--patch", deepseekPatch(), "--approval-policy", "never", prompt]
        case "grok":
            return ["--no-auto-update", "-p", prompt, "--cwd", cwd] + (repair ? ["--always-approve"] : [])
        default:
            return [prompt]
        }
    }

    // DeepSeek 的无人值守模式默认关掉了登录服务，只认环境变量里的 API 密钥。
    // 用户多半是在 dsh web 里登录的（账号登录或存了密钥），这里加一层覆盖把登录服务打开；
    // 存的是账号登录，就让它用账号。不改用户自己的 DeepSeek 设置文件。
    static func deepseekPatch() -> String {
        let env = ProcessInfo.processInfo.environment
        let dshHome = env["DSH_HOME"] ?? ((env["HOME"] ?? home.path) + "/.dsh")
        let stored = (try? String(contentsOfFile: dshHome + "/.credentials.yaml", encoding: .utf8)) ?? ""
        var yaml = """
        - id: authorization
          name: "@deepseek-ai/dsh-authorization"
          disabled: false
        - id: deepseek-account
          name: "@deepseek-ai/dsh-deepseek-account"
          disabled: false
        - id: credentials
          name: "@deepseek-ai/dsh-credentials-local"
          disabled: false

        """
        if stored.contains("deepseek-account-platform") && env["DEEPSEEK_API_KEY"] == nil {
            yaml += """
            - id: agent-default-model
              name: "@deepseek-ai/dsh-agent-default-model"
              config:
                provider: deepseek-account
                model: deepseek-flash

            """
        }
        let file = supportDir.appendingPathComponent("deepseek-headless.yml")
        try? FileManager.default.createDirectory(at: supportDir, withIntermediateDirectories: true)
        try? yaml.write(to: file, atomically: true, encoding: .utf8)
        return file.path
    }

    // Kimi 出错时屏幕上只说“failed”，真正原因（比如会员没开通）写在它最新一次会话的日志里。
    static func kimiReason() -> String? {
        let root = ((ProcessInfo.processInfo.environment["HOME"] ?? home.path) as NSString).appendingPathComponent(".kimi-code/sessions")
        guard let walker = FileManager.default.enumerator(atPath: root) else { return nil }
        var newest: (Date, String)?
        for case let path as String in walker where path.hasSuffix("logs/kimi-code.log") {
            let full = root + "/" + path
            if let date = (try? FileManager.default.attributesOfItem(atPath: full))?[.modificationDate] as? Date, newest == nil || date > newest!.0 { newest = (date, full) }
        }
        guard let file = newest?.1, Date().timeIntervalSince(newest!.0) < 600, let log = try? String(contentsOfFile: file, encoding: .utf8),
              let line = log.split(separator: "\n").last(where: { $0.contains("errorMessage=") }),
              let start = line.range(of: "errorMessage=\"") else { return nil }
        let rest = line[start.upperBound...]
        let message = String(rest.prefix { $0 != "\"" })
        if message.lowercased().contains("subscription") { return "这个 Kimi 账号没开通 Kimi Code 会员，要在 kimi.com/code 开通后才能用（官方原话：\(message.prefix(120))）" }
        return message.isEmpty ? nil : String(message.prefix(200))
    }

    struct Result { var ok: Bool; var text: String; var problem: String? }

    // 跑一次。超时就结束进程。不打印、不保存任何登录信息。
    // Codex：用户自己的设置里指定了账号用不了的模型时（会报 model … not supported），不改他的设置，这一次改用 Codex 默认设置再跑一遍。
    static func run(engineId: String, mode: AIMode, prompt: String, cwd: String? = nil, timeout: TimeInterval? = nil) -> Result {
        let first = runOnce(engineId: engineId, mode: mode, prompt: prompt, cwd: cwd, timeout: timeout, plain: false)
        if engineId == "codex", !first.ok, let problem = first.problem, problem.lowercased().contains("model"), problem.lowercased().contains("not supported") {
            return runOnce(engineId: engineId, mode: mode, prompt: prompt, cwd: cwd, timeout: timeout, plain: true)
        }
        return first
    }

    static func runOnce(engineId: String, mode: AIMode, prompt: String, cwd: String?, timeout: TimeInterval?, plain: Bool) -> Result {
        guard let engine = engine(engineId) else { return Result(ok: false, text: "", problem: "没有选 AI") }
        guard let tool = locate(engine) else { return Result(ok: false, text: "", problem: "没找到 \(engine.tool) 命令，先装 \(engine.name) 的命令行工具") }
        let folder = cwd ?? (mode == .repair ? home.path : FileManager.default.temporaryDirectory.path)
        let outFile = FileManager.default.temporaryDirectory.appendingPathComponent("taskdeck-ai-\(UUID().uuidString).txt").path
        defer { try? FileManager.default.removeItem(atPath: outFile) }
        let process = Process()
        process.executableURL = URL(fileURLWithPath: tool)
        var args = arguments(engine, mode: mode, prompt: prompt, cwd: folder, outFile: outFile)
        if plain && engine.id == "codex" { args.insert("--ignore-user-config", at: 1) }
        process.arguments = args
        process.currentDirectoryURL = URL(fileURLWithPath: folder)
        var env = ProcessInfo.processInfo.environment
        for name in ["CLAUDECODE", "CLAUDE_CODE_ENTRYPOINT"] { env.removeValue(forKey: name) }
        env["PATH"] = searchPath
        process.environment = env
        let output = Pipe(), errors = Pipe()
        process.standardOutput = output; process.standardError = errors; process.standardInput = FileHandle.nullDevice
        var outData = Data(), errData = Data()
        let group = DispatchGroup()
        group.enter(); DispatchQueue.global().async { outData = output.fileHandleForReading.readDataToEndOfFile(); group.leave() }
        group.enter(); DispatchQueue.global().async { errData = errors.fileHandleForReading.readDataToEndOfFile(); group.leave() }
        do { try process.run() } catch { return Result(ok: false, text: "", problem: "\(engine.name) 启动失败：\(error.localizedDescription)") }
        let limit = timeout ?? (mode == .repair ? 30 * 60 : mode == .test ? 180 : 10 * 60)
        let killer = DispatchWorkItem { if process.isRunning { process.terminate() } }
        DispatchQueue.global().asyncAfter(deadline: .now() + limit, execute: killer)
        process.waitUntilExit(); killer.cancel(); group.wait()
        var text = String(decoding: outData, as: UTF8.self)
        if engine.id == "codex", let saved = try? String(contentsOfFile: outFile, encoding: .utf8), !saved.isEmpty { text = saved }
        if engine.id == "kimi" { text = text.split(separator: "\n", omittingEmptySubsequences: false).map { $0.hasPrefix("• ") ? String($0.dropFirst(2)) : String($0) }.joined(separator: "\n") }
        text = text.trimmingCharacters(in: .whitespacesAndNewlines)
        if process.terminationReason == .uncaughtSignal { return Result(ok: false, text: text, problem: "\(engine.name) 超过 \(Int(limit / 60)) 分钟没跑完，已停下") }
        if process.terminationStatus != 0 {
            let tail = String(decoding: errData, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines).split(separator: "\n").suffix(2).joined(separator: " ")
            if engine.id == "kimi", let reason = kimiReason() { return Result(ok: false, text: text, problem: "Kimi 用不了：\(reason)") }
            let hint = tail.lowercased().contains("login") || tail.lowercased().contains("auth") || tail.contains("登录") ? "（看起来没登录）" : ""
            return Result(ok: false, text: text, problem: "\(engine.name) 出错退出（退出码 \(process.terminationStatus)）\(hint)：\(String(tail.prefix(160)))")
        }
        return Result(ok: !text.isEmpty, text: text, problem: text.isEmpty ? "\(engine.name) 没有回答" : nil)
    }

    // 试连：让它只回一个词。用来确认装好了、登录了。
    static func test(engineId: String) -> Result {
        var result = run(engineId: engineId, mode: .test, prompt: "Reply with exactly the word TASKDECK-OK and nothing else.")
        if result.ok && !result.text.uppercased().contains("TASKDECK-OK") { result.ok = false; result.problem = "连上了，但回答不对：\(String(result.text.prefix(80)))" }
        return result
    }

    // —— 修理 ——
    // 网页上点“叫 AI 来修”：交给选中的 AI，在后台跑，结果记在 repairs.json，下次上报时显示在网页上。
    struct Repair: Codable { var id: String; var task_id: String; var action: String; var action_name: String; var source: String; var requested_at: String; var status: String; var message: String; var finished_at: String?; var note: String? = nil }
    static var repairsURL: URL { supportDir.appendingPathComponent("repairs.json") }
    static let repairLock = NSLock()

    static func loadRepairs() -> [Repair] {
        guard let data = try? Data(contentsOf: repairsURL), let rows = try? JSONDecoder().decode([Repair].self, from: data) else { return [] }
        return rows
    }

    static func saveRepair(_ repair: Repair) {
        repairLock.lock(); defer { repairLock.unlock() }
        var rows = loadRepairs().filter { $0.id != repair.id }
        rows.append(repair)
        rows = Array(rows.suffix(60))
        try? FileManager.default.createDirectory(at: supportDir, withIntermediateDirectories: true)
        if let data = try? JSONEncoder().encode(rows) { try? data.write(to: repairsURL, options: .atomic) }
    }

    static func repairPrompt(task: [String: Any], note: String? = nil, earlier: [Repair] = []) -> String {
        let id = task["id"] as? String ?? "", name = task["name"] as? String ?? id, kind = task["kind"] as? String ?? ""
        var whereText = ""
        if id.hasPrefix("claude:") { whereText = "这是 Claude 应用里的定时任务，任务说明在 \(home.path)/.claude/scheduled-tasks/\(id.dropFirst(7))/SKILL.md，运行记录在 \(home.path)/Library/Application Support/Claude/claude-code-sessions/ 下带 scheduledTaskId 的会话文件里。" }
        else if id.hasPrefix("codex:") { whereText = "这是 Codex 应用里的自动任务（id \(id.dropFirst(6))），任务说明在 \(home.path)/.codex/automations/\(id.dropFirst(6))/automation.toml。" }
        else {
            let agents = home.appendingPathComponent("Library/LaunchAgents")
            let plist = ((try? FileManager.default.contentsOfDirectory(atPath: agents.path)) ?? []).map { agents.appendingPathComponent($0).path }
                .first { (NSDictionary(contentsOfFile: $0)?["Label"] as? String) == id } ?? agents.appendingPathComponent("\(id).plist").path
            whereText = "这是 macOS 的 launchd 定时任务（Label \(id)），配置文件是 \(plist)，可以用 launchctl print gui/$(id -u)/\(id) 看状态，用 launchctl kickstart -k gui/$(id -u)/\(id) 重跑。"
        }
        return """
        你是这台电脑上自动任务的维修员。下面这个自动任务出问题了，请查清原因并修好它。
        任务名：\(name)
        类型：\(kind)
        计划：\(task["schedule"] as? String ?? "")
        现在的问题：\(task["detail"] as? String ?? "")
        \(whereText)
        \(earlier.isEmpty ? "" : "之前修过 \(earlier.count) 次没修好，当时的结果：" + earlier.map { $0.message + ($0.note.map { "（用户当时补充：\($0)）" } ?? "") }.joined(separator: "；") + "。别再走同一条没走通的路。")
        \(note.map { "用户这次补充的说明（以这个为准，照着查和修）：\($0)" } ?? "")
        规矩：只恢复它原来的功能；不新增功能、不改别的任务；不删除用户数据；不读取、不打印密码和密钥；不对外发送任何消息。
        修完后确认它能正常运行。最后一行只写一句结果，用这个格式：结果：已修好，<一句话>  或  结果：没修好，<原因>
        """
    }

    static func startRepair(id: String, task: [String: Any], engineId: String, note: String? = nil, onDone: @escaping () -> Void) {
        let name = engine(engineId)?.name ?? engineId
        let iso = ISO8601DateFormatter()
        var record = Repair(id: id, task_id: task["id"] as? String ?? "", action: "fix", action_name: "叫 \(name) 来修", source: "taskdeck",
                            requested_at: iso.string(from: Date()), status: "running", message: "\(name) 正在查原因", finished_at: nil, note: note)
        let taskId = task["id"] as? String ?? "", dayAgo = iso.string(from: Date().addingTimeInterval(-86_400))
        let earlier = loadRepairs().filter { $0.task_id == taskId && $0.status == "failed" && $0.requested_at >= dayAgo }.suffix(3)
        saveRepair(record)
        DispatchQueue.global().async {
            let result = run(engineId: engineId, mode: .repair, prompt: repairPrompt(task: task, note: note, earlier: Array(earlier)))
            let last = result.text.split(separator: "\n").last(where: { $0.contains("结果：") }).map(String.init)
            record.finished_at = iso.string(from: Date())
            if !result.ok { record.status = "failed"; record.message = result.problem ?? "没修好" }
            else if let last, last.contains("已修好") { record.status = "done"; record.message = String(last.prefix(160)) }
            else { record.status = "failed"; record.message = String((last ?? "没有说修好没有").prefix(160)) }
            saveRepair(record)
            DispatchQueue.main.async(execute: onDone)
        }
    }
}
