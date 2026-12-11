// TaskDeck：钉在桌面上的自动任务工卡。
// 装在谁的电脑上就显示谁那台电脑上的自动任务；数据只在本机，不联网取数据，不读任何凭证。
// 文件分工：
//   main.swift        窗口、毛玻璃、按外形裁剪、挂孔的点击（钉住/取下）、密码本、读取任务状态。
//   deck.js           网页层：把 workbench.html 的主卡改排成工卡。
//   deck-design.json  外形设计：外轮廓、挂孔、屏幕和底部四格的位置、外壳上的线条装饰。改外形只改这个文件。
// 设置文件：~/Library/Application Support/TaskDeck/config.json（都可不填）
//   operator_name  工卡上的名字（默认用这台电脑的登录用户名）
//   avatar_path    头像图片路径
//   status_file    现成的状态文件（例如别的程序导出的 status.json）；不填就自己扫描本机任务
//   full_page_url  点工卡时打开的网页；不填就在本机窗口里打开完整页面
//   width          工卡宽度（点）；不填就用设计文件里的宽度，填了会等比例放大缩小
//   mail_account   接的邮箱（Mac“邮件”App 里的账户名）；不填就不读邮件
//   mail_mode      all 每封都提醒 / important AI 先读、重要的才提醒（默认）
//   recap_language 录音里说的语言，转文字时用（默认 zh）
// 离屏出图（不动桌面上那张真的工卡，用来检查外形和各种状态）：
//   TaskDeck --render <输出.png> [--design <设计.json>] [--state normal|alert|fixing|paused|waiting|many|boot] [--pinned] [--hover] [--recording] [--status <状态.json>] [--wallpaper <图片>] [--delay 秒] [--scale 倍数]

import Cocoa
import WebKit
import ServiceManagement
import CryptoKit
import CommonCrypto
import CoreImage
import AVFoundation

let home = FileManager.default.homeDirectoryForCurrentUser
// 自检必须用另一个文件夹（TASKDECK_SUPPORT_DIR），绝不碰真实的随手记、待办打勾等文件。
// 2026-11-19 教训：一次随手记自检在真实文件夹里跑，把用户真实的随手记覆盖删掉了。
let selfTestKeys = ["TASKDECK_DUTY_SELFTEST", "TASKDECK_TODO_UNTICK_SELFTEST", "TASKDECK_TODO_ADD_SELFTEST", "TASKDECK_REC_SELFTEST", "TASKDECK_MEMO_FLOW", "TASKDECK_MEMO_SELFTEST", "TASKDECK_TODO_SELFTEST", "TASKDECK_OPEN_TODO", "TASKDECK_OPEN_RECAP", "TASKDECK_OPEN_NOTEBOOK", "TASKDECK_OPEN_DAILY", "TASKDECK_DAILY_DELETE_SELFTEST", "TASKDECK_OPEN_MEETING", "TASKDECK_MEETING_DELETE_SELFTEST", "TASKDECK_SKIN_SWITCH_SELFTEST", "TASKDECK_OPEN_FULL"]
let isSelfTest = selfTestKeys.contains { ProcessInfo.processInfo.environment[$0] != nil }
let supportDir: URL = {
    if let dir = ProcessInfo.processInfo.environment["TASKDECK_SUPPORT_DIR"] { return URL(fileURLWithPath: dir) }
    if isSelfTest { FileHandle.standardError.write(Data("自检必须带 TASKDECK_SUPPORT_DIR=<临时文件夹>，不碰真实文件。没有运行。\n".utf8)); exit(2) }
    return home.appendingPathComponent("Library/Application Support/TaskDeck")
}()
// 自检时可用环境变量 TASKDECK_CONFIG 指到另一份设置文件，模拟“另一位同事的电脑”。
let configURL = ProcessInfo.processInfo.environment["TASKDECK_CONFIG"].map { URL(fileURLWithPath: $0) } ?? supportDir.appendingPathComponent("config.json")

struct Config: Codable {
    var operatorName: String?
    var avatarPath: String?
    var statusFile: String?
    var fullPageUrl: String?
    var width: Double?
    var height: Double?
    var aiEngine: String?     // 背后接的 AI：claude / codex / kimi / deepseek / grok
    var setupDone: Bool?      // 第一次打开的设置框填完了没有
    var mailAccount: String?  // 接的邮箱（“邮件”App 里的账户名）
    var mailMode: String?     // all / important
    var recapLanguage: String? // 录音里说的语言，交给转文字工具（默认 zh）
    var skin: String?         // 皮肤：eva（默认）/ apple / loopy

    static func load() -> Config {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        guard let data = try? Data(contentsOf: configURL), let config = try? decoder.decode(Config.self, from: data) else { return Config() }
        return config
    }

    func save() {
        let encoder = JSONEncoder()
        encoder.keyEncodingStrategy = .convertToSnakeCase
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]
        try? FileManager.default.createDirectory(at: supportDir, withIntermediateDirectories: true)
        if let data = try? encoder.encode(self) { try? data.write(to: configURL, options: .atomic) }
    }
}

func expand(_ path: String) -> String { (path as NSString).expandingTildeInPath }

func shell(_ launchPath: String, _ arguments: [String]) -> String {
    let process = Process()
    process.executableURL = URL(fileURLWithPath: launchPath)
    process.arguments = arguments
    let pipe = Pipe()
    process.standardOutput = pipe
    process.standardError = Pipe()
    do { try process.run() } catch { return "" }
    let data = pipe.fileHandleForReading.readDataToEndOfFile()
    process.waitUntilExit()
    return String(data: data, encoding: .utf8) ?? ""
}

// MARK: - 本机任务扫描（没有现成状态文件时用）

enum Scanner {
    static func isoNow() -> String {
        let formatter = ISO8601DateFormatter()
        formatter.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        return formatter.string(from: Date())
    }

    static func localNow() -> String {
        let formatter = DateFormatter()
        formatter.dateFormat = "yyyy-MM-dd HH:mm"
        return formatter.string(from: Date())
    }

    static func task(id: String, name: String, kind: String, schedule: String, state: String, running: Bool, detail: String) -> [String: Any] {
        ["id": id, "name": name, "kind": kind, "schedule": schedule, "state": state, "running_now": running, "detail": detail,
         "can_pause": false, "can_rerun": false, "can_fix": false, "paused": false, "paused_at": NSNull()]
    }

    // 系统定时任务：只算“命令指向用户自己文件”的那些，软件自带的更新器不算。
    static func launchdTasks() -> [[String: Any]] {
        var loaded: [String: (pid: String, status: String)] = [:]
        for line in shell("/bin/launchctl", ["list"]).split(separator: "\n") {
            let parts = line.split(separator: "\t", omittingEmptySubsequences: false).map(String.init)
            if parts.count == 3 { loaded[parts[2]] = (parts[0], parts[1]) }
        }
        let folder = home.appendingPathComponent("Library/LaunchAgents")
        let files = (try? FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil)) ?? []
        var rows: [[String: Any]] = []
        for file in files.sorted(by: { $0.lastPathComponent < $1.lastPathComponent }) where file.pathExtension == "plist" {
            guard let data = try? Data(contentsOf: file),
                  let plist = try? PropertyListSerialization.propertyList(from: data, format: nil) as? [String: Any],
                  let label = plist["Label"] as? String else { continue }
            var command = (plist["ProgramArguments"] as? [String] ?? []).joined(separator: " ")
            if let program = plist["Program"] as? String { command = program + " " + command }
            if let folder = plist["WorkingDirectory"] as? String { command += " " + folder }
            let homePath = home.path
            let own = command.contains(homePath) && !command.contains(homePath + "/Library/") && !command.contains("/Applications/")
            if !own { continue }
            var schedule = "按需"
            if let seconds = plist["StartInterval"] as? Int { schedule = seconds % 60 == 0 ? "每 \(seconds / 60) 分钟" : "每 \(seconds) 秒" }
            else if plist["StartCalendarInterval"] != nil { schedule = "按固定时间" }
            else if plist["KeepAlive"] != nil { schedule = "常驻" }
            var state = "unknown", detail = "没有加载到系统里", running = false
            if let entry = loaded[label] {
                running = entry.pid != "-"
                if running { state = "ok"; detail = "正在运行" }
                else if entry.status == "0" { state = "ok"; detail = "上一次正常结束" }
                else { state = "bad"; detail = "上一次出错退出（退出码 \(entry.status)）" }
            }
            let name = label.split(separator: ".").last.map(String.init) ?? label
            rows.append(task(id: label, name: name, kind: "本机定时任务", schedule: schedule, state: state, running: running, detail: detail))
        }
        return rows
    }

    static func frontmatter(_ text: String, _ key: String) -> String? {
        for line in text.split(separator: "\n").prefix(12) where line.hasPrefix(key + ":") {
            return line.dropFirst(key.count + 1).trimmingCharacters(in: CharacterSet(charactersIn: " \"'"))
        }
        return nil
    }

    // —— Claude 和 Codex 的任务：列上去就要能看出有没有出问题——
    // 只读，不改这两家的任何文件。读不到就老实写“读不到”，不猜成正常。

    // 5 段式 cron（分 时 日 月 星期），找出 before 之前（含）最近一次该跑的时间。用这台电脑的时区，和 Claude 应用一致。
    static func cronField(_ text: String, _ low: Int, _ high: Int) -> Set<Int>? {
        var values = Set<Int>()
        for part in text.split(separator: ",") {
            let pieces = part.split(separator: "/", maxSplits: 1).map(String.init)
            let step = pieces.count == 2 ? (Int(pieces[1]) ?? 0) : 1
            if step <= 0 { return nil }
            var from = low, to = high
            if pieces[0] != "*" {
                let range = pieces[0].split(separator: "-").map { Int($0) }
                if range.contains(where: { $0 == nil }) || range.isEmpty || range.count > 2 { return nil }
                from = range[0]!; to = range.count == 2 ? range[1]! : (pieces.count == 2 ? high : from)
            }
            if from < low || to > high || from > to { return nil }
            var value = from
            while value <= to { values.insert(value); value += step }
        }
        return values
    }

    static func cronPrevious(_ expression: String, before: Date, calendar: Calendar = .current, lookback: Int = 8 * 24 * 60) -> Date? {
        let parts = expression.split(separator: " ").map(String.init)
        guard parts.count == 5, let minutes = cronField(parts[0], 0, 59), let hours = cronField(parts[1], 0, 23),
              let days = cronField(parts[2], 1, 31), let months = cronField(parts[3], 1, 12), var weekdays = cronField(parts[4], 0, 7) else { return nil }
        if weekdays.contains(7) { weekdays.insert(0) }
        let dayAny = parts[2] == "*", weekAny = parts[4] == "*"
        var moment = calendar.date(bySetting: .second, value: 0, of: before) ?? before
        if moment > before { moment = moment.addingTimeInterval(-60) }
        for _ in 0..<lookback {
            let c = calendar.dateComponents([.minute, .hour, .day, .month, .weekday], from: moment)
            let dayOK = days.contains(c.day!), weekOK = weekdays.contains(c.weekday! - 1)
            let dateOK = dayAny && weekAny ? true : dayAny ? weekOK : weekAny ? dayOK : (dayOK || weekOK)
            if minutes.contains(c.minute!) && hours.contains(c.hour!) && months.contains(c.month!) && dateOK { return moment }
            moment = moment.addingTimeInterval(-60)
        }
        return nil
    }

    static func clockText(_ date: Date) -> String {
        let f = DateFormatter(); f.dateFormat = Calendar.current.isDateInToday(date) ? "HH:mm" : "M月d日 HH:mm"; return f.string(from: date)
    }

    static func isoDate(_ text: String?) -> Date? {
        guard let text else { return nil }
        let f = ISO8601DateFormatter(); f.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        return f.date(from: text) ?? ISO8601DateFormatter().date(from: text)
    }

    // 该跑却没跑：最近一次该跑的时间过了 grace 还没有运行记录。
    static let overdueGrace: TimeInterval = 20 * 60

    // Claude 一次定时运行的结果。summary 是 Claude 应用在每轮结束时写的 postTurnSummary。
    struct ClaudeRun { var startedAt: Date; var lastActivity: Date?; var category: String?; var detail: String?; var needsAction: String? }

    static func classifyClaude(task: [String: Any], lastRun: ClaudeRun?, now: Date) -> (state: String, running: Bool, detail: String)? {
        let enabled = task["enabled"] as? Bool ?? true
        let cron = task["cronExpression"] as? String
        if cron == nil && !enabled { return nil }   // 一次性任务已经跑完：不再列
        if !enabled { return ("paused", false, "在 Claude 应用里是暂停状态") }
        let lastRunAt = isoDate(task["lastRunAt"] as? String)
        if let cron, let due = cronPrevious(cron, before: now.addingTimeInterval(-overdueGrace)) {
            let ranSince = [lastRunAt, lastRun?.startedAt].compactMap { $0 }.contains { $0 >= due.addingTimeInterval(-60) }
            if !ranSince, (task["createdAt"] as? Double).map({ Date(timeIntervalSince1970: $0 / 1000) < due }) ?? true {
                return ("bad", false, "该在 \(clockText(due)) 跑，没有跑（Claude 应用没开、电脑睡着或连不上）")
            }
        }
        let fireAt = (task["fireAt"] as? Double).map { Date(timeIntervalSince1970: $0 / 1000) }
        if cron == nil, let fireAt, lastRun == nil, lastRunAt == nil {
            if fireAt > now.addingTimeInterval(-overdueGrace) { return ("ok", false, "约好 \(clockText(fireAt)) 跑一次") }
            return ("bad", false, "该在 \(clockText(fireAt)) 跑，没有跑（Claude 应用没开、电脑睡着或连不上）")
        }
        guard let run = lastRun else {
            if cron == nil && fireAt == nil && lastRunAt == nil { return ("ok", false, "手动运行的任务，还没用过") }
            return lastRunAt == nil ? ("unknown", false, "还没有运行过") : ("unknown", false, "上次 \(clockText(lastRunAt!)) 跑过，找不到这次的运行记录")
        }
        let when = clockText(run.startedAt)
        switch run.category {
        case "completed", "review_ready": return ("ok", false, "\(when) 跑完" + (run.detail.map { "：" + $0 } ?? ""))
        case "blocked": return ("bad", false, "\(when) 卡住，要人处理" + ((run.needsAction ?? run.detail).map { "：" + $0 } ?? ""))
        case nil:
            if let active = run.lastActivity ?? Optional(run.startedAt), now.timeIntervalSince(active) < 90 * 60 { return ("ok", true, "\(when) 开始，正在跑") }
            return ("bad", false, "\(when) 开始，没有跑完就停了")
        default: return ("unknown", false, "\(when) 跑过，结果是“\(run.category!)”，看不懂这个结果")
        }
    }

    static func claudeTasks(now: Date = Date()) -> [[String: Any]] {
        let base = home.appendingPathComponent("Library/Application Support/Claude/claude-code-sessions")
        let fm = FileManager.default
        var rows: [[String: Any]] = [], seen = Set<String>()
        for account in ((try? fm.contentsOfDirectory(atPath: base.path)) ?? []).sorted() {
            let accountURL = base.appendingPathComponent(account)
            for profile in ((try? fm.contentsOfDirectory(atPath: accountURL.path)) ?? []).sorted() {
                let folder = accountURL.appendingPathComponent(profile)
                guard let data = try? Data(contentsOf: folder.appendingPathComponent("scheduled-tasks.json")),
                      let root = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                      let tasks = root["scheduledTasks"] as? [[String: Any]] else { continue }
                // 每个任务最近一次运行：同一文件夹里的会话记录，带 scheduledTaskId 的就是定时任务跑出来的。只看 9 天内改过的文件。
                var latest: [String: ClaudeRun] = [:]
                let files = (try? fm.contentsOfDirectory(at: folder, includingPropertiesForKeys: [.contentModificationDateKey])) ?? []
                for file in files where file.lastPathComponent.hasPrefix("local_") && file.pathExtension == "json" {
                    if let modified = try? file.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate, now.timeIntervalSince(modified) > 9 * 86400 { continue }
                    guard let sessionData = try? Data(contentsOf: file), let session = try? JSONSerialization.jsonObject(with: sessionData) as? [String: Any],
                          let taskId = session["scheduledTaskId"] as? String, let created = session["createdAt"] as? Double else { continue }
                    let started = Date(timeIntervalSince1970: created / 1000)
                    if let known = latest[taskId], known.startedAt >= started { continue }
                    let summary = session["postTurnSummary"] as? [String: Any]
                    let detail = (summary?["status_detail"] as? String).flatMap { $0.isEmpty ? nil : String($0.prefix(90)) }
                    let need = (summary?["needs_action"] as? String).flatMap { $0.isEmpty ? nil : String($0.prefix(90)) }
                    latest[taskId] = ClaudeRun(startedAt: started, lastActivity: (session["lastActivityAt"] as? Double).map { Date(timeIntervalSince1970: $0 / 1000) },
                                               category: summary?["status_category"] as? String, detail: detail, needsAction: need)
                }
                for entry in tasks {
                    guard let id = entry["id"] as? String, !seen.contains(id), let result = classifyClaude(task: entry, lastRun: latest[id], now: now) else { continue }
                    seen.insert(id)
                    let schedule = (entry["cronExpression"] as? String).map { "cron " + $0 } ?? (entry["fireAt"] != nil ? "一次性" : "手动")
                    rows.append(task(id: "claude:" + id, name: (entry["displayName"] as? String) ?? id, kind: "Claude 定时任务", schedule: schedule,
                                     state: result.state, running: result.running, detail: result.detail))
                }
            }
        }
        return rows.sorted { ($0["name"] as? String ?? "") < ($1["name"] as? String ?? "") }
    }

    // —— Codex ——
    // 任务清单在 ~/.codex/sqlite/codex.db（Codex 应用自己的库，只读打开）；每次运行是一条对话，
    // 这条对话最后一轮是“完成”还是“失败”，用 Codex 官方的 app-server 接口（thread/read）读。
    static func findTool(_ name: String, extra: [String] = []) -> String? {
        let fm = FileManager.default
        let candidates = [home.appendingPathComponent(".local/bin/\(name)").path, "/opt/homebrew/bin/\(name)", "/usr/local/bin/\(name)",
                          home.appendingPathComponent(".npm-global/bin/\(name)").path] + extra
        if let hit = candidates.first(where: { fm.isExecutableFile(atPath: $0) }) { return hit }
        let found = shell("/bin/zsh", ["-lc", "command -v \(name)"]).trimmingCharacters(in: .whitespacesAndNewlines)
        return found.hasPrefix("/") && fm.isExecutableFile(atPath: found) ? found : nil
    }

    static func sqliteRows(_ database: String, _ query: String) -> [[String: Any]]? {
        guard FileManager.default.fileExists(atPath: database) else { return nil }
        let text = shell("/usr/bin/sqlite3", ["-readonly", "-json", database, query])
        if text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { return [] }
        return (try? JSONSerialization.jsonObject(with: Data(text.utf8))) as? [[String: Any]]
    }

    // 启动一次 codex app-server，按顺序读几条对话最后一轮的状态（completed / failed / interrupted / inProgress）。读不到的不放进结果。
    static func codexTurnStatus(threads: [String], timeout: TimeInterval = 25) -> [String: (status: String, at: Date?)] {
        guard !threads.isEmpty, let codex = findTool("codex", extra: ["/Applications/Codex.app/Contents/Resources/codex"]) else { return [:] }
        let process = Process()
        process.executableURL = URL(fileURLWithPath: codex)
        process.arguments = ["app-server"]
        let input = Pipe(), output = Pipe()
        process.standardInput = input; process.standardOutput = output; process.standardError = FileHandle.nullDevice
        do { try process.run() } catch { return [:] }
        var buffer = Data(), replies: [Int: [String: Any]] = [:]
        let lock = NSLock(), signal = DispatchSemaphore(value: 0)
        output.fileHandleForReading.readabilityHandler = { handle in
            let chunk = handle.availableData
            lock.lock(); defer { lock.unlock() }
            if chunk.isEmpty { signal.signal(); return }
            buffer.append(chunk)
            while let newline = buffer.firstIndex(of: 10) {
                let line = buffer.subdata(in: buffer.startIndex..<newline); buffer.removeSubrange(buffer.startIndex...newline)
                if let object = try? JSONSerialization.jsonObject(with: line) as? [String: Any], let id = object["id"] as? Int { replies[id] = object; signal.signal() }
            }
        }
        func send(_ object: [String: Any]) {
            if let data = try? JSONSerialization.data(withJSONObject: object) { input.fileHandleForWriting.write(data + Data([10])) }
        }
        func wait(_ id: Int, until deadline: Date) -> [String: Any]? {
            while Date() < deadline {
                lock.lock(); let reply = replies[id]; lock.unlock()
                if let reply { return reply }
                if !process.isRunning { return nil }
                _ = signal.wait(timeout: .now() + 0.5)
            }
            return nil
        }
        let deadline = Date().addingTimeInterval(timeout)
        defer { output.fileHandleForReading.readabilityHandler = nil; if process.isRunning { process.terminate() } }
        send(["id": 1, "method": "initialize", "params": ["clientInfo": ["name": "taskdeck", "version": "0.1"]]])
        guard wait(1, until: deadline) != nil else { return [:] }
        send(["method": "initialized"])
        var result: [String: (status: String, at: Date?)] = [:]
        for (index, thread) in threads.enumerated() {
            let id = 10 + index
            send(["id": id, "method": "thread/read", "params": ["threadId": thread, "includeTurns": true]])
            guard let reply = wait(id, until: deadline) else { break }
            let turns = ((reply["result"] as? [String: Any])?["thread"] as? [String: Any])?["turns"] as? [[String: Any]] ?? []
            if let last = turns.last, let status = last["status"] as? String {
                let stamp = (last["completedAt"] as? Double) ?? (last["startedAt"] as? Double)
                result[thread] = (status, stamp.map { Date(timeIntervalSince1970: $0) })
            }
        }
        return result
    }

    static func classifyCodex(status: String, nextRunAt: Date?, lastRunAt: Date?, turn: (status: String, at: Date?)?, now: Date) -> (state: String, running: Bool, detail: String) {
        if status.uppercased() == "PAUSED" { return ("paused", false, "在 Codex 里是暂停状态") }
        if let next = nextRunAt, now.timeIntervalSince(next) > overdueGrace {
            return ("bad", false, "该在 \(clockText(next)) 跑，没有跑（Codex 应用没开、电脑睡着或连不上）")
        }
        guard let turn else {
            return lastRunAt == nil ? ("unknown", false, "还没有运行过") : ("unknown", false, "上次 \(clockText(lastRunAt!)) 跑过，读不到这次的结果")
        }
        let when = (turn.at ?? lastRunAt).map { clockText($0) + " " } ?? ""
        switch turn.status {
        case "completed": return ("ok", false, "\(when)跑完")
        case "inProgress": return ("ok", true, "正在跑")
        case "failed": return ("bad", false, "\(when)运行失败")
        case "interrupted": return ("bad", false, "\(when)运行被中断")
        default: return ("unknown", false, "\(when)跑过，结果是“\(turn.status)”，看不懂这个结果")
        }
    }

    // Codex 的自动任务只由 Codex 桌面应用来跑；应用删了，旧记录还留在 ~/.codex 里，但已经不会再跑，不列。
    static var codexAppInstalled: Bool {
        if NSWorkspace.shared.urlForApplication(withBundleIdentifier: "com.openai.codex") != nil { return true }
        return ["/Applications/Codex.app", home.appendingPathComponent("Applications/Codex.app").path].contains { FileManager.default.fileExists(atPath: $0) }
    }

    static func codexTasks(now: Date = Date()) -> [[String: Any]] {
        guard codexAppInstalled else { return [] }
        let database = home.appendingPathComponent(".codex/sqlite/codex.db").path
        guard let automations = sqliteRows(database, "select id, name, status, kind, rrule, next_run_at, last_run_at, target_thread_id from automations order by name") else { return [] }
        let runs = sqliteRows(database, "select automation_id, thread_id, max(created_at) as at from automation_runs group by automation_id") ?? []
        var threadOf: [String: String] = [:]
        for run in runs { if let id = run["automation_id"] as? String, let thread = run["thread_id"] as? String { threadOf[id] = thread } }
        func ms(_ value: Any?) -> Date? { (value as? Double).map { Date(timeIntervalSince1970: $0 > 1e11 ? $0 / 1000 : $0) } }
        var wanted: [String: String] = [:]
        for row in automations where (row["status"] as? String ?? "").uppercased() != "PAUSED" {
            guard let id = row["id"] as? String else { continue }
            let thread = (row["kind"] as? String) == "heartbeat" ? (row["target_thread_id"] as? String) : threadOf[id]
            if let thread { wanted[id] = thread }
        }
        let turns = codexTurnStatus(threads: Array(Set(wanted.values)).sorted())
        return automations.compactMap { row in
            guard let id = row["id"] as? String else { return nil }
            let result = classifyCodex(status: row["status"] as? String ?? "", nextRunAt: ms(row["next_run_at"]), lastRunAt: ms(row["last_run_at"]),
                                       turn: wanted[id].flatMap { turns[$0] }, now: now)
            return task(id: "codex:" + id, name: (row["name"] as? String) ?? id, kind: "Codex 自动任务", schedule: String((row["rrule"] as? String ?? "见 Codex 应用").prefix(60)),
                        state: result.state, running: result.running, detail: result.detail)
        }
    }

    // 自检：只测判断规则，不读任何真实文件。
    static func selfTest() -> Bool {
        var failures: [String] = []
        func check(_ ok: Bool, _ what: String) { if !ok { failures.append(what) } }
        var calendar = Calendar(identifier: .gregorian); calendar.timeZone = TimeZone.current
        let base = calendar.date(from: DateComponents(year: 2026, month: 11, day: 25, hour: 10, minute: 7))!   // 周三
        func at(_ day: Int, _ hour: Int, _ minute: Int) -> Date { calendar.date(from: DateComponents(year: 2026, month: 11, day: day, hour: hour, minute: minute))! }
        check(cronPrevious("0 9,13,17 * * *", before: base, calendar: calendar) == at(25, 9, 0), "cron 列表")
        check(cronPrevious("*/15 * * * *", before: base, calendar: calendar) == at(25, 10, 0), "cron 步长")
        check(cronPrevious("30 18 * * 1-5", before: base, calendar: calendar) == at(24, 18, 30), "cron 工作日")
        check(cronPrevious("0 9 * * 0", before: base, calendar: calendar) == at(22, 9, 0), "cron 周日")
        check(cronPrevious("0 9 * * 7", before: base, calendar: calendar) == at(22, 9, 0), "cron 周日写成 7")
        check(cronPrevious("bad", before: base, calendar: calendar) == nil, "cron 写错")
        let now = Date()
        let iso = ISO8601DateFormatter()
        let fresh: [String: Any] = ["enabled": true, "cronExpression": "* * * * *", "lastRunAt": iso.string(from: now), "createdAt": 0.0]
        check(classifyClaude(task: fresh, lastRun: ClaudeRun(startedAt: now, lastActivity: now, category: "completed", detail: "好", needsAction: nil), now: now)?.state == "ok", "Claude 跑完")
        check(classifyClaude(task: fresh, lastRun: ClaudeRun(startedAt: now, lastActivity: now, category: "blocked", detail: nil, needsAction: "要登录"), now: now)?.state == "bad", "Claude 卡住")
        check(classifyClaude(task: fresh, lastRun: ClaudeRun(startedAt: now.addingTimeInterval(-3 * 3600), lastActivity: now.addingTimeInterval(-3 * 3600), category: nil, detail: nil, needsAction: nil), now: now)?.state == "bad", "Claude 没跑完就停")
        check(classifyClaude(task: fresh, lastRun: ClaudeRun(startedAt: now, lastActivity: now, category: nil, detail: nil, needsAction: nil), now: now)?.running == true, "Claude 正在跑")
        let stale: [String: Any] = ["enabled": true, "cronExpression": "0 * * * *", "lastRunAt": iso.string(from: now.addingTimeInterval(-5 * 3600)), "createdAt": 0.0]
        check(classifyClaude(task: stale, lastRun: nil, now: now)?.state == "bad", "Claude 该跑没跑")
        check(classifyClaude(task: ["enabled": false, "fireAt": 1.0], lastRun: nil, now: now) == nil, "一次性任务跑完不列")
        check(classifyClaude(task: ["enabled": false, "cronExpression": "0 9 * * *"], lastRun: nil, now: now)?.state == "paused", "Claude 暂停")
        check(classifyClaude(task: ["enabled": true, "fireAt": (now.timeIntervalSince1970 + 3600) * 1000], lastRun: nil, now: now)?.state == "ok", "一次性任务还没到点")
        check(classifyClaude(task: ["enabled": true, "fireAt": (now.timeIntervalSince1970 - 3600) * 1000], lastRun: nil, now: now)?.state == "bad", "一次性任务过点没跑")
        check(classifyClaude(task: ["enabled": true], lastRun: nil, now: now)?.state == "ok", "手动任务没用过")
        if let thread = ProcessInfo.processInfo.environment["TASKDECK_CODEX_THREAD"] {   // 可选：真的连一次 codex app-server（只读）
            let turn = codexTurnStatus(threads: [thread])[thread]
            print("codex thread \(thread): \(turn.map { $0.status } ?? "读不到")")
            check(turn != nil, "codex app-server 读对话")
        }
        check(classifyCodex(status: "ACTIVE", nextRunAt: now.addingTimeInterval(600), lastRunAt: now, turn: ("completed", now), now: now).state == "ok", "Codex 跑完")
        check(classifyCodex(status: "ACTIVE", nextRunAt: now.addingTimeInterval(600), lastRunAt: now, turn: ("failed", now), now: now).state == "bad", "Codex 失败")
        check(classifyCodex(status: "ACTIVE", nextRunAt: now.addingTimeInterval(-3600), lastRunAt: now, turn: ("completed", now), now: now).state == "bad", "Codex 该跑没跑")
        check(classifyCodex(status: "PAUSED", nextRunAt: nil, lastRunAt: nil, turn: nil, now: now).state == "paused", "Codex 暂停")
        check(classifyCodex(status: "ACTIVE", nextRunAt: now.addingTimeInterval(600), lastRunAt: now, turn: nil, now: now).state == "unknown", "Codex 读不到结果不算正常")
        if failures.isEmpty { print("scanner selftest: passed") } else { print("scanner selftest: FAILED " + failures.joined(separator: "，")) }
        return failures.isEmpty
    }

    // 接了 AI 的本机版：出问题的任务可以“叫 AI 来修”；修理记录（repairs.json）作为按钮结果一起上报给网页。
    static func withRepairs(_ snap: [String: Any], aiName: String) -> [String: Any] {
        var snap = snap
        let repairs = AI.loadRepairs()
        let running = Set(repairs.filter { $0.status == "running" }.map { $0.task_id })
        var fixing = 0
        if var projects = snap["projects"] as? [[String: Any]] {
            for p in projects.indices {
                guard var tasks = projects[p]["tasks"] as? [[String: Any]] else { continue }
                for t in tasks.indices {
                    let bad = (tasks[t]["state"] as? String) == "bad"
                    tasks[t]["can_fix"] = bad
                    if bad, let id = tasks[t]["id"] as? String, running.contains(id) { tasks[t]["state"] = "fixing"; fixing += 1 }
                }
                projects[p]["tasks"] = tasks
            }
            snap["projects"] = projects
        }
        if var counts = snap["counts"] as? [String: Any] {
            counts["fixing"] = fixing; counts["bad"] = max(0, ((counts["bad"] as? Int) ?? 0) - fixing); snap["counts"] = counts
        }
        snap["requests"] = repairs.map { ["id": $0.id, "task_id": $0.task_id, "action": $0.action, "action_name": $0.action_name, "source": $0.source,
                                          "requested_at": $0.requested_at, "status": $0.status, "message": $0.message, "finished_at": $0.finished_at ?? NSNull(), "note": $0.note ?? NSNull()] as [String: Any] }
        snap["ai_name"] = aiName
        return snap
    }

    static func snapshot() -> [String: Any] {
        let groups: [(String, String, String, [[String: Any]])] = [
            ("local", "本机定时任务", "这台电脑上按时间自动运行的程序", launchdTasks()),
            ("claude", "Claude 定时任务", "Claude 应用里设好的定时任务", claudeTasks()),
            ("codex", "Codex 自动任务", "Codex 应用里设好的自动任务", codexTasks()),
        ]
        var projects: [[String: Any]] = [], all: [[String: Any]] = []
        for (id, name, goal, tasks) in groups where !tasks.isEmpty {
            let states = tasks.compactMap { $0["state"] as? String }
            let state = states.contains("bad") ? "bad" : states.allSatisfy { $0 == "ok" } ? "ok" : "partial"
            projects.append(["id": id, "name": name, "goal": goal, "state": state, "paused_count": states.filter { $0 == "paused" }.count, "tasks": tasks])
            all += tasks
        }
        func count(_ state: String) -> Int { all.filter { ($0["state"] as? String) == state }.count }
        return [
            "schema_version": 1, "checked_at": isoNow(), "checked_at_local": localNow(), "machine": Host.current().localizedName ?? "这台电脑",
            "counts": ["total": all.count, "ok": count("ok"), "bad": count("bad"), "unknown": count("unknown"), "waiting": 0, "unregistered": 0, "paused": count("paused")],
            "requests": [], "unregistered": [], "projects": projects, "waiting": [], "today": [],
        ]
    }
}

// MARK: - 打卡
// 上班 / 下班：工卡名字下面一个按钮，按一下上班、再按一下下班，一天可以打多段。
// 记在 attendance.json（只存本机）。忘了按下班不猜时间：下次按上班时先问“那天几点走的”，说不记得就标成“没打下班卡”。
enum Attendance {
    struct Segment: Codable { var date: String; var start: Date; var end: Date?; var missing: Bool? }
    struct Store: Codable { var segments: [Segment] = [] }
    static var fileURL: URL { supportDir.appendingPathComponent("attendance.json") }
    static let zone = TimeZone.current
    static let staleAfter: TimeInterval = 16 * 3600   // 一段开着超过 16 小时，就当是忘了按下班

    static var calendar: Calendar { var c = Calendar(identifier: .gregorian); c.timeZone = zone; return c }
    static func day(_ date: Date) -> String {
        let f = DateFormatter(); f.timeZone = zone; f.locale = Locale(identifier: "en_US_POSIX"); f.dateFormat = "yyyy-MM-dd"; return f.string(from: date)
    }
    static func clock(_ date: Date) -> String {
        let f = DateFormatter(); f.timeZone = zone; f.locale = Locale(identifier: "en_US_POSIX"); f.dateFormat = "HH:mm"; return f.string(from: date)
    }
    static func coder() -> (JSONEncoder, JSONDecoder) {
        let e = JSONEncoder(); e.dateEncodingStrategy = .iso8601; e.outputFormatting = [.prettyPrinted, .sortedKeys]
        let d = JSONDecoder(); d.dateDecodingStrategy = .iso8601
        return (e, d)
    }
    static func load(_ url: URL = fileURL) -> Store {
        guard let data = try? Data(contentsOf: url), let store = try? coder().1.decode(Store.self, from: data) else { return Store() }
        return store
    }
    // 文件在但读不懂时不覆盖它（免得把记录冲掉），返回 false。
    @discardableResult static func save(_ store: Store, to url: URL = fileURL) -> Bool {
        if let data = try? Data(contentsOf: url), !data.isEmpty, (try? coder().1.decode(Store.self, from: data)) == nil { return false }
        guard let out = try? coder().0.encode(store) else { return false }
        try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        do { try out.write(to: url, options: .atomic); try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path); return true } catch { return false }
    }
    static func openIndex(_ store: Store) -> Int? { store.segments.lastIndex { $0.end == nil && $0.missing != true } }
    // 开着的那一段是不是“忘了按下班”留下的。
    static func staleIndex(_ store: Store, now: Date) -> Int? {
        guard let index = openIndex(store), now.timeIntervalSince(store.segments[index].start) > staleAfter else { return nil }
        return index
    }
    // 按一下按钮：返回 "in"（刚上班）或 "out"（刚下班）。有忘打的段时调用方要先 closeStale。
    static func toggle(_ store: inout Store, now: Date) -> String {
        if let index = openIndex(store) { store.segments[index].end = now; return "out" }
        store.segments.append(Segment(date: day(now), start: now, end: nil, missing: nil))
        return "in"
    }
    // “HH:MM” 换成某一天的那个时刻；写错了给 nil。
    static func moment(_ text: String, on dayText: String) -> Date? {
        let parts = text.trimmingCharacters(in: .whitespaces).replacingOccurrences(of: "：", with: ":").split(separator: ":")
        guard parts.count == 2, let h = Int(parts[0]), let m = Int(parts[1]), (0...23).contains(h), (0...59).contains(m) else { return nil }
        let d = dayText.split(separator: "-").compactMap { Int($0) }
        guard d.count == 3 else { return nil }
        return calendar.date(from: DateComponents(year: d[0], month: d[1], day: d[2], hour: h, minute: m))
    }
    // 补上忘打的下班时间。text 为 nil 是“不记得”：标成没打下班卡，不算时长。时间比上班还早，就当是过了半夜才走。
    static func closeStale(_ store: inout Store, index: Int, text: String?, now: Date) -> Bool {
        guard let text else { store.segments[index].missing = true; return true }
        let segment = store.segments[index]
        guard var end = moment(text, on: segment.date) else { return false }
        if end <= segment.start { end = end.addingTimeInterval(86400) }
        if end > now { return false }
        store.segments[index].end = end
        return true
    }
    // 今天已经结束的各段加起来多少秒，以及正在上班的那一段从几点开始。
    static func today(_ store: Store, now: Date) -> (closed: Int, since: Date?, missing: Bool) {
        let key = day(now)
        var closed = 0
        for segment in store.segments where segment.date == key { if let end = segment.end { closed += max(0, Int(end.timeIntervalSince(segment.start))) } }
        let open = openIndex(store).map { store.segments[$0] }
        if let open, open.date != key { return (0, open.start, false) }   // 过了半夜还没下班：接着算这一段
        return (closed, open?.start, store.segments.contains { $0.date == key && $0.missing == true })
    }
    // 改今天的时间：每行一段 “09:02-12:10”，正在上班的最后一段写 “13:05-”。
    static func editText(_ store: Store, day key: String) -> String {
        store.segments.filter { $0.date == key && $0.missing != true }.map { clock($0.start) + "-" + ($0.end.map { clock($0) } ?? "") }.joined(separator: "\n")
    }
    static func applyEdit(_ store: inout Store, day key: String, text: String, now: Date) -> String? {
        var fresh: [Segment] = []
        let lines = text.split(whereSeparator: \.isNewline).map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
        for (number, line) in lines.enumerated() {
            let parts = line.replacingOccurrences(of: "－", with: "-").replacingOccurrences(of: "~", with: "-").split(separator: "-", omittingEmptySubsequences: false).map(String.init)
            guard parts.count == 2, let start = moment(parts[0], on: key) else { return "第 \(number + 1) 行看不懂：\(line)。要写成 09:02-12:10" }
            var end: Date?
            if !parts[1].trimmingCharacters(in: .whitespaces).isEmpty {
                guard let value = moment(parts[1], on: key), value > start else { return "第 \(number + 1) 行的下班时间要晚于上班时间：\(line)" }
                end = value
            } else if number != lines.count - 1 { return "只有最后一行可以不写下班时间（表示还在上班）" }
            if let last = fresh.last, let lastEnd = last.end, start < lastEnd { return "第 \(number + 1) 行和上一行的时间重叠了" }
            if start > now || (end ?? now) > now { return "第 \(number + 1) 行的时间还没到：\(line)" }
            fresh.append(Segment(date: key, start: start, end: end, missing: nil))
        }
        if fresh.last?.end == nil, !fresh.isEmpty, let open = openIndex(store), store.segments[open].date != key { return "之前还有一段没下班，先把那一段处理掉" }
        store.segments.removeAll { $0.date == key && $0.missing != true }
        store.segments.append(contentsOf: fresh)
        store.segments.sort { $0.start < $1.start }
        return nil
    }
    // 自测：只在给的临时目录里写文件。
    static func selfTest(directory: String) -> Bool {
        let url = URL(fileURLWithPath: directory).appendingPathComponent("attendance.json")
        var ok = true
        func check(_ name: String, _ pass: Bool) { if !pass { ok = false; print("FAIL \(name)") } }
        let t0 = moment("09:00", on: "2026-11-20")!
        var store = Store()
        check("in", toggle(&store, now: t0) == "in")
        check("since", today(store, now: t0.addingTimeInterval(600)).since == t0)
        check("out", toggle(&store, now: t0.addingTimeInterval(3 * 3600)) == "out")
        check("second in", toggle(&store, now: t0.addingTimeInterval(4 * 3600)) == "in")
        check("second out", toggle(&store, now: t0.addingTimeInterval(9 * 3600)) == "out")
        check("total 8h", today(store, now: t0.addingTimeInterval(10 * 3600)).closed == 8 * 3600)
        check("save", save(store, to: url)); check("reload", load(url).segments.count == 2)
        check("edit text", editText(store, day: "2026-11-20") == "09:00-12:00\n13:00-18:00")
        check("edit ok", applyEdit(&store, day: "2026-11-20", text: "09:30-12:00\n13:00-", now: t0.addingTimeInterval(10 * 3600)) == nil && today(store, now: t0.addingTimeInterval(10 * 3600)).closed == 9000)
        check("edit bad", applyEdit(&store, day: "2026-11-20", text: "12:00-09:00", now: t0.addingTimeInterval(10 * 3600)) != nil && store.segments.count == 2)
        // 忘了按下班：第二天早上那一段已经开了 20 小时
        let next = t0.addingTimeInterval(24 * 3600)
        check("stale", staleIndex(store, now: next) == 1 && staleIndex(store, now: t0.addingTimeInterval(12 * 3600)) == nil)
        var a = store
        check("fill", closeStale(&a, index: 1, text: "18:30", now: next) && today(a, now: next).since == nil && a.segments[1].end == moment("18:30", on: "2026-11-20"))
        check("fill bad", !closeStale(&a, index: 1, text: "abc", now: next))
        var b = store
        check("after midnight", closeStale(&b, index: 1, text: "01:00", now: next) && b.segments[1].end == moment("01:00", on: "2026-11-21"))
        var c = store
        check("forgot", closeStale(&c, index: 1, text: nil, now: next) && openIndex(c) == nil && toggle(&c, now: next) == "in" && c.segments.count == 3)
        try? Data("{broken".utf8).write(to: url)
        check("no overwrite", !save(store, to: url) && (try? String(contentsOf: url, encoding: .utf8)) == "{broken")
        return ok
    }
}

// MARK: - 密码本
// 一份只有自己能打开的记事本：像 txt 一样随便记，打开要输入自己设的密码。
// 内容用这个密码加密后才写到硬盘上（AES-256-GCM；钥匙由密码经 PBKDF2-SHA256 推 20 万轮得出）。密码不保存在任何地方，
// 所以忘了密码就再也打不开，没有找回的办法。明文只在窗口开着的时候留在内存里，关窗即清。
enum Notebook {
    static var fileURL: URL {
        ProcessInfo.processInfo.environment["TASKDECK_NOTEBOOK"].map { URL(fileURLWithPath: $0) } ?? supportDir.appendingPathComponent("notebook.enc")
    }
    struct Sealed: Codable { var v: Int; var salt: String; var iterations: Int; var box: String }

    static func key(password: String, salt: Data, iterations: Int) -> SymmetricKey? {
        var derived = [UInt8](repeating: 0, count: 32)
        let saltBytes = [UInt8](salt)
        let status = CCKeyDerivationPBKDF(CCPBKDFAlgorithm(kCCPBKDF2), password, password.utf8.count, saltBytes, saltBytes.count,
                                          CCPseudoRandomAlgorithm(kCCPRFHmacAlgSHA256), UInt32(iterations), &derived, derived.count)
        return status == kCCSuccess ? SymmetricKey(data: Data(derived)) : nil
    }

    static func save(text: String, password: String, to url: URL) -> Bool {
        var salt = Data(count: 16)
        let filled = salt.withUnsafeMutableBytes { SecRandomCopyBytes(kSecRandomDefault, 16, $0.baseAddress!) }
        let iterations = 200_000
        guard filled == errSecSuccess, let key = key(password: password, salt: salt, iterations: iterations),
              let box = try? AES.GCM.seal(Data(text.utf8), using: key), let combined = box.combined,
              let data = try? JSONEncoder().encode(Sealed(v: 1, salt: salt.base64EncodedString(), iterations: iterations, box: combined.base64EncodedString())) else { return false }
        do {
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try data.write(to: url, options: .atomic)
            try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
            return true
        } catch { return false }
    }

    // 密码不对或文件损坏都返回 nil。
    static func open(password: String, from url: URL) -> String? {
        guard let data = try? Data(contentsOf: url), let sealed = try? JSONDecoder().decode(Sealed.self, from: data),
              let salt = Data(base64Encoded: sealed.salt), let combined = Data(base64Encoded: sealed.box),
              let key = key(password: password, salt: salt, iterations: sealed.iterations),
              let box = try? AES.GCM.SealedBox(combined: combined), let plain = try? AES.GCM.open(box, using: key) else { return nil }
        return String(data: plain, encoding: .utf8)
    }

    // 自测：用临时生成的密码和临时文件走一遍“存 → 用对的密码打开 → 用错的密码打不开 → 硬盘上看不到明文”。
    static func selfTest(directory: String) -> Bool {
        let url = URL(fileURLWithPath: directory).appendingPathComponent("selftest-notebook.enc")
        let password = UUID().uuidString, text = "自测内容 hello \(UUID().uuidString)"
        guard save(text: text, password: password, to: url) else { print("FAIL save"); return false }
        let raw = (try? String(contentsOf: url, encoding: .utf8)) ?? ""
        let right = open(password: password, from: url) == text
        let wrong = open(password: password + "x", from: url) == nil
        let hidden = !raw.contains("自测内容") && !raw.contains(password)
        let mode = ((try? FileManager.default.attributesOfItem(atPath: url.path))?[.posixPermissions] as? NSNumber)?.intValue == 0o600
        try? FileManager.default.removeItem(at: url)
        print("right_password_opens=\(right) wrong_password_rejected=\(wrong) plaintext_not_on_disk=\(hidden) file_private=\(mode)")
        return right && wrong && hidden && mode
    }
}

// MARK: - 录音
// 工卡最下面那条上的录音开关：点一下开始录，再点一下停，可以随时中断、随时接着录。
// 录的是这台电脑当前的麦克风。每到整点自动换一个新文件，所以每小时一段，存在本机：
//   ~/Library/Application Support/TaskDeck/recordings/2026-11-18/14-00-00.m4a（文件名是这一段开始的时间）
// 只存在本机，不上传。程序重新打开后默认是“没在录”，必须有人点才会开始——不会在没人知道的时候自己录。
// 这里只负责把声音可靠地录下来；转文字、每小时总结、待办和每日总结在 recap.swift。
final class Recorder: NSObject, AVAudioRecorderDelegate {
    static var folder: URL { supportDir.appendingPathComponent("recordings") }
    private var recorder: AVAudioRecorder?
    private var rollover: Timer?
    private var watchdog: Timer?
    private(set) var startedAt: Date?
    var onChange: ((String?) -> Void)?          // 状态变了就叫一声；带文字说明是出了状况（比如麦克风断了）
    var isRecording: Bool { recorder != nil }

    // 开始录。结果通过 completion 给：nil 是成功，否则是给人看的原因。
    func start(completion: @escaping (String?) -> Void) {
        if isRecording { completion(nil); return }
        switch AVCaptureDevice.authorizationStatus(for: .audio) {
        case .authorized: completion(begin())
        case .notDetermined:
            AVCaptureDevice.requestAccess(for: .audio) { granted in
                DispatchQueue.main.async { completion(granted ? self.begin() : "没有得到使用麦克风的许可，没开始录。") }
            }
        default: completion("系统没有允许 TaskDeck 用麦克风。到“系统设置 → 隐私与安全性 → 麦克风”里把 TaskDeck 打开，再点一次。")
        }
    }

    private func begin() -> String? {
        guard AVCaptureDevice.default(for: .audio) != nil else { return "这台电脑现在没有麦克风（蓝牙耳机没连上也算），没开始录。" }
        if let problem = beginSegment() { return problem }
        startedAt = Date()
        watchdog = Timer.scheduledTimer(withTimeInterval: 5, repeats: true) { [weak self] _ in
            guard let self, let recorder = self.recorder, !recorder.isRecording else { return }
            self.finish(reason: "录音中断了：麦克风可能断开了（比如蓝牙耳机走远或关机）。已经录下的部分都保存了。")
        }
        onChange?(nil)
        return nil
    }

    private func beginSegment() -> String? {
        let now = Date()
        let day = DateFormatter(); day.dateFormat = "yyyy-MM-dd"
        let clock = DateFormatter(); clock.dateFormat = "HH-mm-ss"
        let directory = Recorder.folder.appendingPathComponent(day.string(from: now))
        do {
            try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
            let url = directory.appendingPathComponent(clock.string(from: now) + ".m4a")
            let settings: [String: Any] = [AVFormatIDKey: kAudioFormatMPEG4AAC, AVSampleRateKey: 16000, AVNumberOfChannelsKey: 1, AVEncoderBitRateKey: 32000]
            let next = try AVAudioRecorder(url: url, settings: settings)
            next.delegate = self
            guard next.record() else { return "麦克风没有响应，没开始录。" }
            try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
            recorder = next
        } catch { return "录音文件建不出来：\(error.localizedDescription)" }
        // 到下一个整点换文件。
        let calendar = Calendar.current
        let nextHour = calendar.nextDate(after: now, matching: DateComponents(minute: 0, second: 0), matchingPolicy: .nextTime) ?? now.addingTimeInterval(3600)
        rollover?.invalidate()
        rollover = Timer.scheduledTimer(withTimeInterval: max(1, nextHour.timeIntervalSince(now)), repeats: false) { [weak self] _ in
            guard let self, self.isRecording else { return }
            self.recorder?.stop()
            self.recorder = nil
            if let problem = self.beginSegment() { self.finish(reason: problem) }
        }
        return nil
    }

    func stop() { finish(reason: nil) }

    private func finish(reason: String?) {
        rollover?.invalidate(); rollover = nil
        watchdog?.invalidate(); watchdog = nil
        recorder?.stop()
        recorder = nil
        startedAt = nil
        onChange?(reason)
    }

    func audioRecorderEncodeErrorDidOccur(_ recorder: AVAudioRecorder, error: Error?) {
        finish(reason: "录音出错停了：\(error?.localizedDescription ?? "原因不明")。已经录下的部分都保存了。")
    }
}

// MARK: - 让 AI 做皮肤
enum SkinMaker {
    static func prompt() -> String {
        let app = Bundle.main.bundlePath, res = app + "/Contents/Resources", dir = DeckDesign.userSkinsDir.path
        return """
        帮我给桌面上的 TaskDeck 工卡做一个我自己的皮肤。

        先问我想要什么样子（颜色、风格、想放什么图），问清楚再动手。我说不清楚的地方你给两三个方向让我挑。

        怎么做：
        1. 皮肤是一个 JSON 文件，放在这个文件夹里（没有就新建）：\(dir)
           文件名用英文小写加短横线，比如 night-sky.json，文件名就是皮肤的 id。
        2. 文件内容的写法：
           - "name"：皮肤在菜单里显示的名字。
           - "base"：用哪个自带皮肤做底，"apple"（浅色毛玻璃卡）或 "loopy"（右上角站着一个角色的卡）。没写的项都用底的。
           - "css"：盖在卡片上的样式，改颜色、字体、圆角、每一块的样子都写在这里。卡片上每一块的类名和原来的样式看这个文件：\(res)/deck-soft.js
           - "boardCss"：盖在伸出板（待办、会议纪要、每日总结、回顾、随手记）上的样式；"pageCss"：盖在完整页面上的样式。可以不写。
           - "frost"：{"style": "light" 或 "dark", "tint": [红, 绿, 蓝, 不透明度]}，卡片底下那层毛玻璃。
           - "pin"：{"color": [红, 绿, 蓝]}，钉在最上层时那颗图钉的颜色。数字都是 0 到 1。
           - "images"（只有 base 是 loopy 时有用）：右上角角色在各种状态下的图，键是 ok（都正常）、bad（出错）、fixing（在修）、waiting（有事等我）、off（离开）、mic（录音按钮上的头像）。值写图片文件名，图片放在同一个文件夹里，要透明底的 PNG。
           自带的两个皮肤可以当例子看：\(res)/skins/apple.json、\(res)/skins/loopy.json
        3. 写完后出图自己先看一遍，再把图给我看（这条命令只出图，不会动桌面上的工卡）：
           "\(app)/Contents/MacOS/TaskDeck" --render /tmp/taskdeck-skin.png --design "\(dir)/<文件名>.json" --state alert --status "\(res)/sample-status.json"
           --state 换成 normal、fixing、waiting、paused、many 再各看一张。命令最后一行 report 里的 errors 要是空的，content_overflow_px 要是 0。
        4. 我满意了，告诉我：在工卡上点右键 →“换皮肤”，选这个皮肤的名字。

        规矩：
        - 卡片上的信息一块都不能少、不能藏：名字、同步率、状态、上下班、每个任务的格子、任务个数那行、四个格子（随手记、会议纪要、待办、每日总结）、录音。
        - 字要看得清：字和底的颜色要有足够反差，最小的字不小于 18px。
        - 只在上面那个皮肤文件夹里新建和修改文件，不改 TaskDeck 程序本身，不动别的文件。
        """
    }

    static func open(engineId: String) {
        try? FileManager.default.createDirectory(at: DeckDesign.userSkinsDir, withIntermediateDirectories: true)
        Mail.openReply(prompt: prompt(), engineId: engineId, title: "让 \(AI.engine(engineId)?.name ?? "AI") 做一个皮肤",
                       firstNote: "要做什么样的皮肤，它会先问你。", pasteNote: "要说的话已经复制好了：在下面按 ⌘V 粘贴，再按回车。")
    }
}

// MARK: - 外形设计
// 工卡长什么样由 deck-design.json 决定。同一份文件：这里用来裁窗口、垫毛玻璃、定位挂孔；网页层（deck.js）用来排版和画线。
// 多边形写成 [[x, y, r], ...]：单位是点，原点在左上角，顺时针列出顶点，r 是这个顶点的圆角半径（0 是尖角）。
struct DeckDesign {
    var json = "{}"
    var name = "内置备用外形"
    var width: CGFloat = 280
    var height: CGFloat = 486
    var outline: [[CGFloat]] = [[0, 0, 24], [280, 0, 24], [280, 486, 24], [0, 486, 24]]
    var slot: [[CGFloat]] = []
    var problems: [String] = []
    var skin = "eva"
    var boardTuck: CGFloat = 0             // 伸出板的上沿往工卡背后塞进去多少点（圆角卡用：板子像一张纸从卡背后抽出来）
    var boardInset: CGFloat = 0            // 伸出板左右各比工卡窄多少点
    var boardCss = ""                      // 自己做的皮肤给伸出板加的样式
    var layer = "eva"                      // 网页层：eva 用 deck.js 自己画；soft 再叠一层 deck-soft.js（苹果风、Loopy）
    var frostLight = false                 // 垫在最底下的系统毛玻璃用浅色还是深色
    var frostShape: [[CGFloat]] = []       // 毛玻璃只垫这一块（Loopy 站在卡外面，那一块不垫）；不写就是整个外轮廓
    var frostTint: [CGFloat] = [0.16, 0.16, 0.18, 0.35]   // 出图时盖在模糊壁纸上的颜色，近似系统毛玻璃
    var pinColor: [CGFloat] = [1, 0.48, 0.1]
    var pinRound = false                   // 钉子画成圆的图钉（否则是六角螺栓）

    // 皮肤清单。eva 是原来那张；其余在 Resources/skins/ 里各有一份设计文件。
    static let skins: [(id: String, name: String, note: String)] = [
        ("apple", "苹果风", "浅色毛玻璃，像系统自带的小组件"),
        ("eva", "EVA", "黑橙指挥所风格"),
        ("loopy", "Loopy", "粉色，原版 Loopy 站在卡的右上角"),
    ]
    // 没选过皮肤时用哪个（默认是苹果风）。
    static let defaultSkin = "apple"
    // 这个皮肤是哪一种样子（eva / apple / loopy）：自带的就是它自己；自己做的看它写的 base。设置框跟着它换样子。
    static func look(_ id: String) -> String {
        if skins.contains(where: { $0.id == id }) { return id }
        let file = userSkinsDir.appendingPathComponent(id + ".json")
        if let data = try? Data(contentsOf: file), let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any], let base = object["base"] as? String, skins.contains(where: { $0.id == base }) { return base }
        return defaultSkin
    }
    static func url(skin: String?) -> URL? {
        if let skin, skin != "eva", skins.contains(where: { $0.id == skin }), let url = Bundle.main.url(forResource: skin, withExtension: "json", subdirectory: "skins") { return url }
        if let skin, let mine = userSkins().first(where: { $0.id == skin }) { return userSkinsDir.appendingPathComponent(mine.id + ".json") }
        return Bundle.main.url(forResource: "deck-design", withExtension: "json")
    }

    // 自己做的皮肤：放在 ~/Library/Application Support/TaskDeck/skins/ 里，一个皮肤一个 .json 文件（文件名就是皮肤的 id）。
    // 文件里写 "base"（用哪个自带皮肤做底：apple / loopy / eva）和要改的那几项，没写的都用底的。让 AI 做皮肤时写的就是这种文件。
    static var userSkinsDir: URL { supportDir.appendingPathComponent("skins") }
    static func userSkins() -> [(id: String, name: String, note: String)] {
        let files = ((try? FileManager.default.contentsOfDirectory(atPath: userSkinsDir.path)) ?? []).filter { $0.hasSuffix(".json") }.sorted()
        return files.compactMap { file in
            let id = String(file.dropLast(5))
            guard !skins.contains(where: { $0.id == id }), let data = try? Data(contentsOf: userSkinsDir.appendingPathComponent(file)),
                  let object = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else { return nil }
            return (id, (object["name"] as? String) ?? id, "自己做的")
        }
    }
    static func allSkins() -> [(id: String, name: String, note: String)] { skins + userSkins() }

    // 把“底”和自己写的那几项合起来：最外层逐项覆盖；frost、pin、card、images、board 这几项里面再逐项覆盖。
    // 图片写的是相对路径（相对这个 .json 所在的文件夹）时，读进来变成内嵌的图，网页层才显示得出来。
    static func merged(_ object: [String: Any], from url: URL) -> [String: Any] {
        guard let baseId = object["base"] as? String, let baseURL = baseId == "eva" ? Bundle.main.url(forResource: "deck-design", withExtension: "json") : Bundle.main.url(forResource: baseId, withExtension: "json", subdirectory: "skins"),
              let baseData = try? Data(contentsOf: baseURL), var result = (try? JSONSerialization.jsonObject(with: baseData)) as? [String: Any] else { return object }
        let baseCss = (result["css"] as? String) ?? ""
        for (key, value) in object where key != "base" && key != "skin" && key != "layer" {
            if ["frost", "pin", "card", "images", "board", "star"].contains(key), let mine = value as? [String: Any], var theirs = result[key] as? [String: Any] {
                for (k, v) in mine { theirs[k] = v }
                result[key] = theirs
            } else { result[key] = value }
        }
        if let css = object["css"] as? String { result["css"] = baseCss + "\n" + css }
        if var images = result["images"] as? [String: Any] {
            for (key, value) in images {
                guard let path = value as? String, !path.hasPrefix("data:"), !path.hasPrefix("skins/") else { continue }
                let file = path.hasPrefix("/") ? URL(fileURLWithPath: path) : url.deletingLastPathComponent().appendingPathComponent(path)
                if let data = try? Data(contentsOf: file) { images[key] = "data:image/\(path.lowercased().hasSuffix(".png") ? "png" : "jpeg");base64,\(data.base64EncodedString())" }
            }
            result["images"] = images
        }
        return result
    }

    static func points(_ value: Any?) -> [[CGFloat]] {
        guard let rows = value as? [[Any]] else { return [] }
        return rows.compactMap { row in
            let numbers = row.compactMap { ($0 as? NSNumber).map { CGFloat(truncating: $0) } }
            return numbers.count >= 2 ? [numbers[0], numbers[1], numbers.count > 2 ? numbers[2] : 0] : nil
        }
    }

    static func load(from url: URL?) -> DeckDesign {
        var design = DeckDesign()
        guard let url, let data = try? Data(contentsOf: url) else {
            design.problems.append("没有找到外形设计文件，改用内置备用外形")
            return design
        }
        guard var object = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else {
            design.problems.append("外形设计文件不是合法的 JSON，改用内置备用外形")
            return design
        }
        design.json = String(data: data, encoding: .utf8) ?? "{}"
        if object["base"] != nil {
            object = merged(object, from: url)
            if let whole = try? JSONSerialization.data(withJSONObject: object) { design.json = String(decoding: whole, as: UTF8.self) }
        }
        design.boardCss = (object["boardCss"] as? String) ?? ""
        design.name = (object["name"] as? String) ?? url.lastPathComponent
        if let value = object["width"] as? NSNumber { design.width = CGFloat(truncating: value) }
        if let value = object["height"] as? NSNumber { design.height = CGFloat(truncating: value) }
        let outline = points(object["outline"])
        if outline.count >= 3 { design.outline = outline } else {
            design.problems.append("outline 少于 3 个点，改用整块圆角矩形")
            design.outline = [[0, 0, 24], [design.width, 0, 24], [design.width, design.height, 24], [0, design.height, 24]]
        }
        design.slot = points(object["slot"])
        design.layer = (object["layer"] as? String) ?? "eva"
        design.skin = (object["skin"] as? String) ?? "eva"
        if let board = object["board"] as? [String: Any] {
            design.boardTuck = (board["tuck"] as? NSNumber).map { CGFloat(truncating: $0) } ?? 0
            design.boardInset = (board["inset"] as? NSNumber).map { CGFloat(truncating: $0) } ?? 0
        }
        func numbers(_ value: Any?) -> [CGFloat] { ((value as? [Any]) ?? []).compactMap { ($0 as? NSNumber).map { CGFloat(truncating: $0) } } }
        if let frost = object["frost"] as? [String: Any] {
            design.frostLight = (frost["style"] as? String) == "light"
            design.frostShape = points(frost["shape"])
            if design.frostShape.count < 3 { design.frostShape = [] }
            let tint = numbers(frost["tint"]); if tint.count == 4 { design.frostTint = tint }
        }
        if let pin = object["pin"] as? [String: Any] {
            let color = numbers(pin["color"]); if color.count == 3 { design.pinColor = color }
            design.pinRound = (pin["round"] as? Bool) ?? false
        }
        if design.slot.count < 3 { design.slot = []; design.problems.append("没有 slot（挂孔），“点孔钉住”就没有地方可点") }
        let screen = points((object["screen"] as? [String: Any])?["points"])
        if screen.count < 3 { design.problems.append("没有 screen.points，屏幕会用默认位置") }
        if object["cells"] as? [String: Any] == nil { design.problems.append("没有 cells，底部四格会用默认位置") }
        for (label, polygon) in [("outline", design.outline), ("slot", design.slot), ("screen", screen)] {
            for point in polygon where point[0] < -0.5 || point[1] < -0.5 || point[0] > design.width + 0.5 || point[1] > design.height + 0.5 {
                design.problems.append("\(label) 有点落在窗口外面：(\(point[0]), \(point[1]))，窗口是 \(design.width)×\(design.height)")
            }
        }
        return design
    }
}

enum Geometry {
    // 圆角多边形 → 路径。和 deck.js 里的 polyPath 是同一套算法，窗口的裁剪和网页里画的线才能严丝合缝。
    // map 把设计文件里的点坐标换成目标坐标系（包括上下翻转），scale 是 map 的放大倍数（圆角半径要跟着放大）。
    static func path(_ points: [[CGFloat]], scale: CGFloat, map: (CGFloat, CGFloat) -> CGPoint) -> CGPath {
        let path = CGMutablePath()
        let count = points.count
        guard count >= 3 else { return path }
        var corners: [(tin: CGPoint, vertex: CGPoint, tout: CGPoint, radius: CGFloat)] = []
        for index in 0..<count {
            let p = points[index], a = points[(index + count - 1) % count], b = points[(index + 1) % count]
            var v1 = CGPoint(x: a[0] - p[0], y: a[1] - p[1]), v2 = CGPoint(x: b[0] - p[0], y: b[1] - p[1])
            let l1 = hypot(v1.x, v1.y), l2 = hypot(v2.x, v2.y)
            let vertex = map(p[0], p[1])
            var radius = p.count > 2 ? p[2] : 0
            if l1 < 1e-6 || l2 < 1e-6 || radius <= 0.01 { corners.append((vertex, vertex, vertex, 0)); continue }
            v1.x /= l1; v1.y /= l1; v2.x /= l2; v2.y /= l2
            let angle = acos(max(-1, min(1, v1.x * v2.x + v1.y * v2.y)))
            if angle < 0.02 || angle > .pi - 0.02 { corners.append((vertex, vertex, vertex, 0)); continue }
            var reach = radius / tan(angle / 2)
            let limit = min(l1, l2) / 2
            if reach > limit { reach = limit; radius = reach * tan(angle / 2) }
            corners.append((map(p[0] + v1.x * reach, p[1] + v1.y * reach), vertex, map(p[0] + v2.x * reach, p[1] + v2.y * reach), radius * scale))
        }
        path.move(to: corners[0].tin)
        for (index, corner) in corners.enumerated() {
            if index > 0 { path.addLine(to: corner.tin) }
            if corner.radius > 0 { path.addArc(tangent1End: corner.vertex, tangent2End: corner.tout, radius: corner.radius) }
        }
        path.closeSubpath()
        return path
    }
}

// 离屏出图的参数（命令行 --render）。
struct RenderJob {
    var output = ""
    var designPath: String?
    var skin: String?
    var statusPath: String?
    var wallpaperPath: String?
    var state = "normal"
    var pinned = false
    var hover = false
    var recording = false
    var duty = "on"        // 出图时的打卡样子：on 上班中 / off 离开中（从没上过班）/ done 离开中（今天上过班）
    var delay = 3.5
    var scale: CGFloat = 2

    static func parse(_ arguments: [String]) -> RenderJob? {
        guard let start = arguments.firstIndex(of: "--render"), arguments.count > start + 1 else { return nil }
        var job = RenderJob()
        job.output = arguments[start + 1]
        var index = start + 2
        while index < arguments.count {
            let flag = arguments[index], value = index + 1 < arguments.count ? arguments[index + 1] : ""
            switch flag {
            case "--design": job.designPath = value; index += 1
            case "--skin": job.skin = value; index += 1
            case "--status": job.statusPath = value; index += 1
            case "--wallpaper": job.wallpaperPath = value; index += 1
            case "--state": job.state = value; index += 1
            case "--delay": job.delay = Double(value) ?? job.delay; index += 1
            case "--scale": job.scale = CGFloat(Double(value) ?? 2); index += 1
            case "--pinned": job.pinned = true
            case "--hover": job.hover = true
            case "--recording": job.recording = true
            case "--duty": job.duty = value; index += 1
            default: break
            }
            index += 1
        }
        return job
    }
}

// MARK: - 窗口

// 横条里的网页不接收点击：拖动是挪位置，单击是打开完整工作台。
// 伸出板用的窗口：无边框窗口默认不能接收键盘，随手记要打字，所以放开。
extension NSTextView {
    // ⌘B：选中的字全是粗体就变回常规，否则全变粗体；没选中时，接下来打的字切换粗细。
    func toggleBold() {
        let manager = NSFontManager.shared
        let range = selectedRange()
        guard let storage = textStorage else { return }
        if range.length == 0 {
            let font = (typingAttributes[.font] as? NSFont) ?? self.font ?? NSFont.systemFont(ofSize: 12)
            let bold = manager.traits(of: font).contains(.boldFontMask)
            typingAttributes[.font] = bold ? manager.convert(font, toNotHaveTrait: .boldFontMask) : manager.convert(font, toHaveTrait: .boldFontMask)
            return
        }
        var allBold = true
        storage.enumerateAttribute(.font, in: range) { value, _, _ in
            if let font = value as? NSFont, !manager.traits(of: font).contains(.boldFontMask) { allBold = false }
        }
        guard shouldChangeText(in: range, replacementString: nil) else { return }
        storage.beginEditing()
        storage.enumerateAttribute(.font, in: range) { value, sub, _ in
            let font = (value as? NSFont) ?? self.font ?? NSFont.systemFont(ofSize: 12)
            storage.addAttribute(.font, value: allBold ? manager.convert(font, toNotHaveTrait: .boldFontMask) : manager.convert(font, toHaveTrait: .boldFontMask), range: sub)
        }
        storage.endEditing()
        didChangeText()
    }
}

final class BoardWindow: NSWindow {
    override var canBecomeKey: Bool { true }
    // 工卡是不显示菜单栏的后台小程序，没有“编辑”菜单，⌘V 等快捷键原来没人接。
    // 这里自己接：⌘C 复制、⌘V 粘贴、⌘X 剪切、⌘A 全选、⌘Z 撤销、⇧⌘Z 重做，交给正在打字的那个框。
    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        let flags = event.modifierFlags.intersection(.deviceIndependentFlagsMask)
        if flags.contains(.command), !flags.contains(.control), !flags.contains(.option), let key = event.charactersIgnoringModifiers?.lowercased() {
            let shift = flags.contains(.shift)
            var action: Selector?
            switch key {
            case "v": action = #selector(NSTextView.pasteAsPlainText(_:))
            case "b":
                if let view = firstResponder as? NSTextView, view.isRichText { view.toggleBold(); return true }
            case "c": action = #selector(NSText.copy(_:))
            case "x": action = #selector(NSText.cut(_:))
            case "a": action = #selector(NSText.selectAll(_:))
            case "z": action = shift ? Selector(("redo:")) : Selector(("undo:"))
            default: break
            }
            // 直接交给这块板里正在打字的框（不靠“当前活动窗口”，板子没被系统当成活动窗口时也有效）。
            if let action, let target = firstResponder, target.responds(to: action), NSApp.sendAction(action, to: target, from: self) { return true }
        }
        return super.performKeyEquivalent(with: event)
    }
}

// 板里的网页：第一下点击就生效（不用先点一下“激活”），待办小框一点就勾上。
final class BoardWebView: WKWebView {
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
}

// 随手记左边的一张文件夹签：左边两个角切掉，右边贴着纸。选中的和纸同色、右边没有框线（和纸连成一片），字亮；
// 没选中的更暗、缩进去一点，字暗。
final class MemoTab: NSView {
    var title = ""
    var active = false
    var scale: CGFloat = 1
    var paper = NSColor.black, orange = NSColor.orange, ink = NSColor.white
    var back = NSColor(calibratedRed: 0.03, green: 0.02, blue: 0.02, alpha: 1)   // 没选中的签的底色
    var soft = false                                                             // 苹果风、Loopy：左边两个角是圆的，不是切角
    var onClick: (() -> Void)?
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    override func mouseDown(with event: NSEvent) { onClick?() }
    override func draw(_ dirtyRect: NSRect) {
        let inset: CGFloat = active ? 0 : 4 * scale
        let r = NSRect(x: bounds.minX + inset, y: bounds.minY + 0.5, width: bounds.width - inset, height: bounds.height - 1)
        let cut = 5 * scale
        let shape = NSBezierPath()
        shape.move(to: NSPoint(x: r.maxX, y: r.maxY))
        if soft {
            shape.appendArc(withCenter: NSPoint(x: r.minX + cut, y: r.maxY - cut), radius: cut, startAngle: 90, endAngle: 180)
            shape.appendArc(withCenter: NSPoint(x: r.minX + cut, y: r.minY + cut), radius: cut, startAngle: 180, endAngle: 270)
        } else {
            shape.line(to: NSPoint(x: r.minX + cut, y: r.maxY))
            shape.line(to: NSPoint(x: r.minX, y: r.maxY - cut))
            shape.line(to: NSPoint(x: r.minX, y: r.minY + cut))
            shape.line(to: NSPoint(x: r.minX + cut, y: r.minY))
        }
        shape.line(to: NSPoint(x: r.maxX, y: r.minY))
        let fill = shape.copy() as! NSBezierPath
        fill.close()
        (active ? paper : back).setFill()
        fill.fill()
        if !active {
            // 没选中的签右边也有一道纸的框线，表示它在纸后面。
            let edge = NSBezierPath(); edge.move(to: NSPoint(x: r.maxX - 0.5, y: r.minY)); edge.line(to: NSPoint(x: r.maxX - 0.5, y: r.maxY))
            orange.setStroke(); edge.lineWidth = 1; edge.stroke()
        }
        (active ? orange : orange.withAlphaComponent(0.45)).setStroke()
        shape.lineWidth = 1
        shape.stroke()
        if active {
            // 选中的签左边一道亮条，像插在文件夹上的彩色签头。
            let bar = NSRect(x: r.minX + 1, y: r.minY + cut, width: 2 * scale, height: r.height - cut * 2)
            orange.setFill(); bar.fill()
        }
        let style = NSMutableParagraphStyle(); style.alignment = .center; style.lineBreakMode = .byTruncatingTail
        let attrs: [NSAttributedString.Key: Any] = [.font: NSFont.boldSystemFont(ofSize: 10 * scale), .foregroundColor: active ? ink : orange.withAlphaComponent(0.6), .paragraphStyle: style]
        let size = (title as NSString).size(withAttributes: attrs)
        let textRect = NSRect(x: r.minX + 4 * scale, y: r.midY - size.height / 2, width: r.width - 6 * scale, height: size.height)
        (title as NSString).draw(with: textRect, options: [.usesLineFragmentOrigin, .truncatesLastVisibleLine], attributes: attrs)
    }
}

final class DeckWebView: WKWebView {
    var onClick: (() -> Void)?
    var onWaiting: (() -> Void)?
    var onNotebook: (() -> Void)?
    var onRecord: (() -> Void)?
    var onDuty: (() -> Void)?
    var onTodo: (() -> Void)?
    var onRecap: (() -> Void)?
    var onDaily: (() -> Void)?
    var onMeeting: (() -> Void)?
    var locked = false
    private var dragged = false
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    private var downAt = NSPoint.zero
    override func mouseDown(with event: NSEvent) { dragged = false; downAt = event.locationInWindow }
    override func mouseDragged(with event: NSEvent) {
        // 手抖一两个像素不算拖。
        // 移动超过 4 点才当成拖动工卡。钉住之后挪不动；要挪先点孔取下。
        guard !dragged else { return }
        let dx = event.locationInWindow.x - downAt.x, dy = event.locationInWindow.y - downAt.y
        guard dx * dx + dy * dy > 16 else { return }
        dragged = true
        if !locked { window?.performDrag(with: event) }
    }
    // 单击：点在“随手记”那一格上就伸出随手记板，点“件事等你办”伸出待办板，点“回顾”伸出回顾板，点在最下面的录音开关上就开始/停止录音；只有点在中间那片任务格子或头像上才打开完整工作台，点在别处什么都不做（免得点下班、录音时误点进去）。
    override func mouseUp(with event: NSEvent) {
        if dragged { return }
        let point = convert(event.locationInWindow, from: nil)
        let top = isFlipped ? point.y : bounds.height - point.y
        let zoom = pageZoom
        evaluateJavaScript("(function(){return window.__deckHit?window.__deckHit(\(point.x / zoom),\(top / zoom)):''})()||(function(){var X=\(point.x / zoom),Y=\(top / zoom);var e=document.elementFromPoint(X,Y);if(!e||!e.closest)return '';return e.closest('.deck-rec,.mq-head')?'rec':(e.closest('.deck-notebook')?'notebook':(e.closest('.deck-todo')?'todo':(e.closest('.deck-recap')?'recap':(e.closest('.deck-daily')?'daily':(e.closest('.deck-meeting')?'meeting':(document.elementsFromPoint(X,Y).some(function(n){return n.closest&&n.closest('#wall,.badge-photo,.s-tasks,.s-ava')})?'full':(document.elementsFromPoint(X,Y).some(function(n){return n.closest&&n.closest('.s-status,.title-card,.deck-why')})?(function(){var b=document.getElementById('tc-big');b=b?b.textContent.trim():'';return b==='等你'?'wait':(b==='正常'||!b?'':'full')})():'')))))))})()") { [weak self] value, _ in
            switch value as? String {
            case "duty": self?.onDuty?()
            case "rec": self?.onRecord?()
            case "notebook": self?.onNotebook?()
            case "todo": self?.onTodo?()
            case "recap": self?.onRecap?()
            case "daily": self?.onDaily?()
            case "meeting": self?.onMeeting?()
            case "full": self?.onClick?()
            case "wait": self?.onWaiting?()
            default: break
            }
        }
    }
    // 在工卡上点右键，弹出和菜单栏“L”一样的菜单（菜单栏那个小图标不好找）。
    var menuProvider: (() -> NSMenu?)?
    override func rightMouseDown(with event: NSEvent) {
        if let menu = menuProvider?() { NSMenu.popUpContextMenu(menu, with: event, for: self) }
    }
    override func scrollWheel(with event: NSEvent) {}
}

// 盖在挂孔上的小视图：鼠标移上来提示、点一下钉住或取下；钉住时在孔里画一颗六角螺栓。
final class PinView: NSView {
    var slotPath: CGPath?            // 孔的形状，用这个小视图自己的坐标
    var pinned = false
    var hovering = false
    var onToggle: (() -> Void)?
    var onHover: ((Bool) -> Void)?
    private var area: NSTrackingArea?

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let area { removeTrackingArea(area) }
        let fresh = NSTrackingArea(rect: bounds, options: [.mouseEnteredAndExited, .activeAlways, .cursorUpdate], owner: self, userInfo: nil)
        addTrackingArea(fresh); area = fresh
    }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    override func mouseEntered(with event: NSEvent) { hovering = true; needsDisplay = true; onHover?(true) }
    override func mouseExited(with event: NSEvent) { hovering = false; needsDisplay = true; onHover?(false) }
    override func cursorUpdate(with event: NSEvent) { NSCursor.pointingHand.set() }
    override func mouseDown(with event: NSEvent) {}
    override func mouseUp(with event: NSEvent) { if bounds.contains(convert(event.locationInWindow, from: nil)) { onToggle?() } }

    override func draw(_ dirtyRect: NSRect) {
        guard let slotPath, let context = NSGraphicsContext.current?.cgContext else { return }
        PinView.paint(context, slot: slotPath, pinned: pinned, hovering: hovering)
    }

    // 孔上面画的东西。桌面上的工卡和离屏出图都用这一个函数，保证看到的一样。
    // 钉子的颜色和样子跟着皮肤走（启动时从设计文件读进来）。
    static var tint = NSColor(calibratedRed: 1, green: 0.48, blue: 0.1, alpha: 1)
    static var round = false
    static func paint(_ context: CGContext, slot: CGPath, pinned: Bool, hovering: Bool) {
        let orange = tint
        // 孔里垫一层几乎看不见的底色。完全透明的地方系统会把点击直接穿给后面的桌面，
        // 而“点桌面”在这台电脑上会让所有窗口飞到屏幕边上（系统的“点按墙纸显示桌面”）。垫了这层，点击才落在工卡上。
        context.addPath(slot); context.setFillColor(NSColor(calibratedWhite: 0, alpha: hovering ? 0.22 : 0.12).cgColor); context.fillPath()
        if hovering || pinned {
            context.addPath(slot); context.setStrokeColor(orange.cgColor); context.setLineWidth(hovering ? 2 : 1.2); context.strokePath()
        }
        guard pinned else { return }
        let box = slot.boundingBoxOfPath, center = CGPoint(x: box.midX, y: box.midY), radius = min(box.width, box.height) / 2 - 0.5
        if round {
            // 圆图钉：一颗带高光的彩色圆头，比孔大一圈。
            let r = radius + 2.5
            context.addEllipse(in: CGRect(x: center.x - r, y: center.y - r - 0.8, width: r * 2, height: r * 2))
            context.setFillColor(NSColor(calibratedWhite: 0, alpha: 0.22).cgColor); context.fillPath()
            context.addEllipse(in: CGRect(x: center.x - r, y: center.y - r, width: r * 2, height: r * 2))
            context.setFillColor(orange.cgColor); context.fillPath()
            context.addEllipse(in: CGRect(x: center.x - r * 0.5, y: center.y + r * 0.05, width: r * 0.6, height: r * 0.5))
            context.setFillColor(NSColor(calibratedWhite: 1, alpha: 0.6).cgColor); context.fillPath()
            return
        }
        // 六角螺栓：外圈深色垫片，里面橙色六角头，中间一道一字槽。
        func hexagon(_ r: CGFloat) -> CGPath {
            let path = CGMutablePath()
            for index in 0..<6 {
                let angle = CGFloat(index) * .pi / 3
                let p = CGPoint(x: center.x + cos(angle) * r, y: center.y + sin(angle) * r)
                if index == 0 { path.move(to: p) } else { path.addLine(to: p) }
            }
            path.closeSubpath(); return path
        }
        context.addEllipse(in: CGRect(x: center.x - radius - 1.5, y: center.y - radius - 1.5, width: (radius + 1.5) * 2, height: (radius + 1.5) * 2))
        context.setFillColor(NSColor(calibratedWhite: 0.08, alpha: 0.95).cgColor); context.fillPath()
        context.addPath(hexagon(radius)); context.setFillColor(orange.cgColor); context.fillPath()
        context.addPath(hexagon(radius)); context.setStrokeColor(NSColor(calibratedWhite: 1, alpha: 0.55).cgColor); context.setLineWidth(max(0.8, radius * 0.12)); context.strokePath()
        context.setStrokeColor(NSColor(calibratedWhite: 0.05, alpha: 0.9).cgColor); context.setLineWidth(max(1.6, radius * 0.24))
        context.move(to: CGPoint(x: center.x - radius * 0.55, y: center.y - radius * 0.3)); context.addLine(to: CGPoint(x: center.x + radius * 0.55, y: center.y + radius * 0.3)); context.strokePath()
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate, WKNavigationDelegate, NSWindowDelegate, NSTextViewDelegate, WKScriptMessageHandler, WKScriptMessageHandlerWithReply {
    var config = Config.load()
    var setup: SetupController?
    var deckWindow: NSWindow!
    var deckView: DeckWebView!
    var fullWindow: NSWindow?
    var fullView: WKWebView?
    var statusItem: NSStatusItem!
    var lastPushed = ""
    var maskNote = "mask 未设置"
    var holderView: NSView!
    var pinView: PinView!
    var hintLabel: NSTextField!
    var pinned = UserDefaults.standard.bool(forKey: "deck.pinned")
    var frost: NSVisualEffectView!
    var design = DeckDesign()
    var deckScale: CGFloat = 1                       // 窗口相对设计尺寸的放大倍数
    var deckZoom: CGFloat { 0.5 * deckScale }        // 网页里 2 个 CSS 像素 = 设计文件里的 1 点
    var renderJob: RenderJob?
    let recorder = Recorder()
    // 网页层脚本（deck.js）。和设计文件一样放在程序包的 Resources 里。
    let deckScript = Bundle.main.url(forResource: "deck", withExtension: "js").flatMap { try? String(contentsOf: $0, encoding: .utf8) } ?? ""
    // 第二套网页层（deck-soft.js）：苹果风、Loopy 这类皮肤用，叠在 deck.js 后面。
    let softScript = Bundle.main.url(forResource: "deck-soft", withExtension: "js").flatMap { try? String(contentsOf: $0, encoding: .utf8) } ?? ""
    // 完整页面跟着皮肤走的那一层（page-soft.js）。
    let pageSoftScript = Bundle.main.url(forResource: "page-soft", withExtension: "js").flatMap { try? String(contentsOf: $0, encoding: .utf8) } ?? ""
    var lastScan = Date.distantPast
    var cachedScan = ""
    var scanning = false, scanWanted = false
    var statusDirectoryWatcher: DispatchSourceFileSystemObject?
    var statusWatcher: DispatchSourceFileSystemObject?
    var watchedStatusURL: URL?
    var lastExternalStatus: [String: Any]?
    let pageURL = Bundle.main.url(forResource: "workbench", withExtension: "html")!

    // 网页原本从 Claude 的数据库读数据；这里换成由本程序直接塞数据进去，写入一律拒绝（本机版只看不改）。
    let bridge = """
    (function () {
      var listeners = [], snap = null;
      function wrap(data) { return { exists: true, data: function () { return data; } }; }
      window.__push = function (data) { snap = data; window.__lastSnap = data; listeners.forEach(function (cb) { try { cb(wrap(data)); } catch (error) {} }); };
      window.claude = { use: function () { return Promise.resolve({
        collection: function () { return { onSnapshot: function (cb) { setTimeout(function () { cb({ docs: [] }); }, 0); } }; },
        doc: function (path) { return { __path: path,
          onSnapshot: function (cb) { listeners.push(cb); if (snap) setTimeout(function () { cb(wrap(snap)); }, 0); },
          set: function (data) {
            var path = this.__path || '';
            if (path.indexOf('requests/') === 0 && window.webkit && webkit.messageHandlers && webkit.messageHandlers.taskdeck) {
              webkit.messageHandlers.taskdeck.postMessage({ type: 'request', id: path.slice(9), data: data });
              return Promise.resolve();
            }
            return Promise.reject({ code: '本机版只能看' });
          }
        }; }
      }); } };
    })();
    """

    func makeWebView(deck: Bool) -> WKWebView {
        let configuration = WKWebViewConfiguration()
        configuration.userContentController.addUserScript(WKUserScript(source: bridge, injectionTime: .atDocumentStart, forMainFrameOnly: true))
        configuration.userContentController.add(self, name: "taskdeck")
        if !deck { configuration.userContentController.addScriptMessageHandler(self, contentWorld: .page, name: "taskdeckWaiting") }
        if !deck, design.layer == "soft" {
            configuration.userContentController.addUserScript(WKUserScript(source: "window.DECK_DESIGN = \(design.json);", injectionTime: .atDocumentStart, forMainFrameOnly: true))
            configuration.userContentController.addUserScript(WKUserScript(source: pageSoftScript, injectionTime: .atDocumentEnd, forMainFrameOnly: true))
        }
        if deck {
            configuration.userContentController.addUserScript(WKUserScript(source: "window.DECK_DESIGN = \(design.json);", injectionTime: .atDocumentStart, forMainFrameOnly: true))
            configuration.userContentController.addUserScript(WKUserScript(source: deckScript, injectionTime: .atDocumentEnd, forMainFrameOnly: true))
            if design.layer == "soft" { configuration.userContentController.addUserScript(WKUserScript(source: softScript, injectionTime: .atDocumentEnd, forMainFrameOnly: true)) }
        }
        let view: WKWebView = deck ? DeckWebView(frame: .zero, configuration: configuration) : WKWebView(frame: .zero, configuration: configuration)
        view.navigationDelegate = self
        // 透明底：网页层、网页视图自己的底色、深色模式的默认底色，三处都要关掉，卡片轮廓外才能露出壁纸。
        view.setValue(false, forKey: "drawsBackground")
        if deck {
            view.underPageBackgroundColor = .clear
            view.wantsLayer = true
            view.layer?.backgroundColor = NSColor.clear.cgColor
            view.layer?.isOpaque = false
        }
        view.loadFileURL(pageURL, allowingReadAccessTo: pageURL.deletingLastPathComponent())
        return view
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.setActivationPolicy(.accessory)
        let designURL = (renderJob?.designPath ?? ProcessInfo.processInfo.environment["TASKDECK_DESIGN"]).map { URL(fileURLWithPath: expand($0)) }
        design = DeckDesign.load(from: designURL ?? DeckDesign.url(skin: renderJob?.skin ?? ProcessInfo.processInfo.environment["TASKDECK_SKIN"] ?? config.skin ?? (renderJob == nil ? DeckDesign.defaultSkin : "eva")))
        PinView.tint = NSColor(calibratedRed: design.pinColor[0], green: design.pinColor[1], blue: design.pinColor[2], alpha: 1)
        PinView.round = design.pinRound
        if renderJob != nil { startRender(); return }
        // 第一次打开：先弹设置框，填完才出工卡。接现成状态文件（status_file）的电脑直接记为已设置（默认接 Claude）。
        if config.setupDone != true {
            if config.statusFile != nil || isSelfTest {
                if config.aiEngine == nil { config.aiEngine = "claude" }
                config.setupDone = true
                if !isSelfTest { config.save() }
            } else {
                setup = SetupController()
                setup?.show(config: config) { [weak self] in
                    guard let self else { return }
                    self.config = Config.load(); self.setup = nil
                    self.applicationDidFinishLaunching(notification)
                }
                return
            }
        }
        // 工卡大小固定（来自设计文件），不随任务多少变化。设置里填了 width 就整体等比例放大缩小。
        deckScale = CGFloat(config.width ?? Double(design.width)) / design.width
        let width = design.width * deckScale, height = design.height * deckScale
        let screen = NSScreen.main?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1440, height: 900)
        let defaults = UserDefaults.standard
        var origin = NSPoint(x: screen.maxX - width - 24, y: screen.maxY - height - 24)
        if defaults.object(forKey: "deck.x") != nil { origin = NSPoint(x: defaults.double(forKey: "deck.x"), y: defaults.double(forKey: "deck.top") - Double(height)) }

        deckWindow = NSWindow(contentRect: NSRect(origin: origin, size: NSSize(width: width, height: height)), styleMask: [.borderless], backing: .buffered, defer: false)
        deckWindow.level = NSWindow.Level(rawValue: Int(CGWindowLevelForKey(.desktopIconWindow)) + 1)   // 壁纸和桌面图标之上、所有普通窗口之下
        deckWindow.collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle]
        deckWindow.isOpaque = false
        deckWindow.backgroundColor = .clear
        deckWindow.hasShadow = false
        deckWindow.delegate = self
        deckView = makeWebView(deck: true) as? DeckWebView
        deckView.onClick = { [weak self] in self?.openFull() }
        // 卡片上那块状态写着“N 件事等你处理”时，点它直接到完整页面里等你处理的那一件。
        deckView.onWaiting = { [weak self] in self?.openFull(); self?.showWaiting(tries: 12) }
        deckView.onNotebook = { [weak self] in self?.openNotebook() }
        deckView.onRecord = { [weak self] in self?.toggleRecording() }
        deckView.onDuty = { [weak self] in self?.toggleDuty() }
        Timer.scheduledTimer(withTimeInterval: 60, repeats: true) { [weak self] _ in self?.pushDutyState() }
        deckView.onTodo = { [weak self] in self?.toggleTodoBoard() }
        deckView.onRecap = { [weak self] in self?.toggleRecapBoard() }
        deckView.onDaily = { [weak self] in self?.toggleBoard("daily") }
        deckView.onMeeting = { [weak self] in self?.toggleBoard("meeting") }
        recorder.onChange = { [weak self] reason in self?.recordingChanged(reason) }
        deckView.menuProvider = { [weak self] in self?.rebuildMenu(); return self?.statusItem.menu }
        deckView.pageZoom = deckZoom
        // 网页放进一层容器里，容器按卡片的轮廓裁剪（见 fitMask）。这样无论哪一层画了底色，卡片轮廓以外都露不出来。
        let holder = NSView(frame: NSRect(origin: .zero, size: NSSize(width: width, height: height)))
        holder.wantsLayer = true
        holder.layer?.backgroundColor = NSColor.clear.cgColor
        // 磨砂塑料：最底下垫一层系统的毛玻璃（把卡片后面的壁纸模糊后透上来），网页里的卡面做成半透明盖在上面。
        frost = NSVisualEffectView(frame: holder.bounds)
        frost.autoresizingMask = [.width, .height]
        frost.blendingMode = .behindWindow
        frost.material = design.frostLight ? .popover : .hudWindow
        frost.state = .active
        frost.appearance = NSAppearance(named: design.frostLight ? .vibrantLight : .vibrantDark)
        holder.addSubview(frost)
        deckView.frame = holder.bounds
        deckView.autoresizingMask = [.width, .height]
        holder.addSubview(deckView)
        // 最外层不裁剪：里面是按卡片轮廓裁剪的 holder，上面叠一个只盖住挂孔的小视图，负责悬停提示、点击钉住、画钉子。
        let root = NSView(frame: holder.frame)
        holder.autoresizingMask = [.width, .height]
        root.addSubview(holder)
        pinView = PinView(frame: .zero)
        pinView.onToggle = { [weak self] in self?.togglePin() }
        root.addSubview(pinView)
        hintLabel = NSTextField(labelWithString: "")
        hintLabel.font = NSFont.systemFont(ofSize: 11, weight: .semibold)
        hintLabel.textColor = .white
        hintLabel.drawsBackground = true
        hintLabel.backgroundColor = design.layer == "soft" ? PinView.tint.withAlphaComponent(0.96) : NSColor(calibratedRed: 0.95, green: 0.42, blue: 0.05, alpha: 0.96)
        hintLabel.alignment = .center
        hintLabel.wantsLayer = true
        hintLabel.layer?.cornerRadius = 4
        hintLabel.isHidden = true
        root.addSubview(hintLabel)
        pinView.onHover = { [weak self] inside in self?.showHint(inside) }
        deckWindow.contentView = root
        holderView = holder
        applyShape()
        applyPin(animated: false)
        deckWindow.orderFrontRegardless()

        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        statusItem.button?.image = AppDelegate.menuBarMark()   // 菜单栏图标用 L（作者标记）
        rebuildMenu()

        Timer.scheduledTimer(withTimeInterval: 20, repeats: true) { [weak self] _ in self?.refresh() }
        // 自检用：带 TASKDECK_SETUP_PROBE=<临时文件夹> 启动时，文件夹里出现 full.js 就打开完整页面并在里面运行，结果写进 full-result.txt。平时不启用。
        if let dir = ProcessInfo.processInfo.environment["TASKDECK_SETUP_PROBE"] {
            Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { [weak self] _ in
                let cmd = URL(fileURLWithPath: dir).appendingPathComponent("full.js")
                guard let self, let js = try? String(contentsOf: cmd, encoding: .utf8) else { return }
                try? FileManager.default.removeItem(at: cmd)
                if self.fullView == nil { self.openFull(); DispatchQueue.main.asyncAfter(deadline: .now() + 2) { self.refresh(force: true) } }
                DispatchQueue.main.asyncAfter(deadline: .now() + 4) {
                    self.fullView?.evaluateJavaScript(js) { value, error in
                        try? "\(value ?? error.map { "ERROR \($0)" } ?? "nil")".write(toFile: dir + "/full-result.txt", atomically: true, encoding: .utf8)
                    }
                }
            }
        }
        // 接了邮箱：开机 5 秒后查一次，之后每 10 分钟查一次。
        Timer.scheduledTimer(withTimeInterval: 600, repeats: true) { [weak self] _ in self?.checkMail() }
        DispatchQueue.main.asyncAfter(deadline: .now() + 5) { [weak self] in self?.checkMail() }
        // 录音回顾：每 5 分钟看一次有没有新录完的小时。
        Timer.scheduledTimer(withTimeInterval: 300, repeats: true) { [weak self] _ in self?.runRecap() }
        DispatchQueue.main.asyncAfter(deadline: .now() + 45) { [weak self] in self?.runRecap() }
        // 自检用：带 TASKDECK_OPEN_NOTEBOOK=1 启动，几秒后自己弹出密码本的密码框，方便截图检查。
        // 自检用：带 TASKDECK_SKIN_SWITCH_SELFTEST=<皮肤> 启动，几秒后走一遍“换皮肤”（记下选择、把工卡重开），和菜单里点一下是同一条路。
        if let skin = ProcessInfo.processInfo.environment["TASKDECK_SKIN_SWITCH_SELFTEST"] {
            DispatchQueue.main.asyncAfter(deadline: .now() + 4) { [weak self] in
                let item = NSMenuItem(); item.representedObject = skin
                self?.pickSkin(item)
            }
        }
        // 自检用：带 TASKDECK_OPEN_FULL=1 启动，几秒后自己打开完整页面。
        if let scroll = ProcessInfo.processInfo.environment["TASKDECK_OPEN_FULL"] {
            DispatchQueue.main.asyncAfter(deadline: .now() + 4) { [weak self] in self?.openFull() }
            DispatchQueue.main.asyncAfter(deadline: .now() + 8) { [weak self] in self?.fullView?.evaluateJavaScript("window.scrollTo(0, \(Int(scroll) ?? 0)); true", completionHandler: nil) }
        }
        // 自检用：带 TASKDECK_OPEN_TODO=1 启动，几秒后自己伸出待办板。
        if ProcessInfo.processInfo.environment["TASKDECK_OPEN_TODO"] != nil { DispatchQueue.main.asyncAfter(deadline: .now() + 6) { [weak self] in self?.toggleTodoBoard() } }
        // 自检用：带 TASKDECK_MEMO_FLOW=1 启动，伸出随手记，写草稿 → 保存取名 → 再写草稿，打印标签和存下的文件。
        if ProcessInfo.processInfo.environment["TASKDECK_MEMO_FLOW"] != nil {
            DispatchQueue.main.asyncAfter(deadline: .now() + 6) { [weak self] in self?.toggleBoard("memo") }
            DispatchQueue.main.asyncAfter(deadline: .now() + 8) { [weak self] in
                guard let self else { return }
                self.memoView?.string = "第一条的内容"
                self.memoStartName()
                self.memoNameField?.stringValue = "测试标签"
                self.memoConfirmName()
                let firstButton = NSButton(title: "", target: nil, action: nil); firstButton.tag = 0
                print("memo_flow before_pick current=\(self.memoCurrent) notes=\(self.memoNotes.count) naming=\(self.memoNaming)")
                self.memoPick(firstButton)   // 打开刚存的那条
                let reopened = "\(self.memoCurrent):" + (self.memoView?.string ?? "nil")
                let draftButton = NSButton(title: "", target: nil, action: nil); draftButton.tag = -1
                self.memoPick(draftButton)
                self.memoView?.string = "草稿里的字"
                self.saveMemo()
                var selectAllWorked = false
                if let board = self.memoBoard, let text = self.memoView,
                   let event = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: .command, timestamp: 0, windowNumber: board.windowNumber, context: nil, characters: "a", charactersIgnoringModifiers: "a", isARepeat: false, keyCode: 0) {
                    board.makeFirstResponder(text)
                    _ = board.performKeyEquivalent(with: event)
                    selectAllWorked = text.selectedRange().length == (text.string as NSString).length && text.selectedRange().length > 0
                }
                print("memo_flow shortcut_select_all=\(selectAllWorked)")
                if let board = self.memoBoard, let text = self.memoView,
                   let event = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: .command, timestamp: 0, windowNumber: board.windowNumber, context: nil, characters: "b", charactersIgnoringModifiers: "b", isARepeat: false, keyCode: 11) {
                    text.setSelectedRange(NSRange(location: 0, length: 2))
                    _ = board.performKeyEquivalent(with: event)
                    let font = text.textStorage?.attribute(.font, at: 0, effectiveRange: nil) as? NSFont
                    print("memo_flow bold_first_two=\(font.map { NSFontManager.shared.traits(of: $0).contains(.boldFontMask) } ?? false)")
                    self.saveMemo()
                    // 重新打开草稿，看粗体是不是存住了
                    let draftButton2 = NSButton(title: "", target: nil, action: nil); draftButton2.tag = 0
                    self.memoPick(draftButton2)
                    let back = NSButton(title: "", target: nil, action: nil); back.tag = -1
                    self.memoPick(back)
                    let again = self.memoView?.textStorage?.attribute(.font, at: 0, effectiveRange: nil) as? NSFont
                    print("memo_flow bold_kept_after_reopen=\(again.map { NSFontManager.shared.traits(of: $0).contains(.boldFontMask) } ?? false)")
                }
                let file = (try? String(contentsOf: AppDelegate.memoPlainURL, encoding: .utf8)) ?? "nil"
                print("memo_flow notes=\(self.memoNotes.map { $0.name }) reopened=\(reopened) file=\(file)")
                fflush(stdout)
            }
        }
        // 自检用：带 TASKDECK_REC_SELFTEST=1（和临时文件夹）启动，3 秒后开始录音，用来验证被强行关掉时录音能存好。
        if ProcessInfo.processInfo.environment["TASKDECK_REC_SELFTEST"] != nil {
            DispatchQueue.main.asyncAfter(deadline: .now() + 3) { [weak self] in self?.toggleRecording() }
        }
        // 自检用：带 TASKDECK_MIC_STATUS_FILE=<文件> 启动，把麦克风授权状态写进去（不弹窗）：3 已允许、0 没问过、2 拒绝。
        if let file = ProcessInfo.processInfo.environment["TASKDECK_MIC_STATUS_FILE"] {
            try? String(AVCaptureDevice.authorizationStatus(for: .audio).rawValue).write(toFile: file, atomically: true, encoding: .utf8)
        }
        // 自检用：带 TASKDECK_TODO_UNTICK_SELFTEST=1 启动，伸出待办板，把第一条已打勾的点掉，打印“件事等你办”前后的数字。
        if ProcessInfo.processInfo.environment["TASKDECK_TODO_UNTICK_SELFTEST"] != nil {
            DispatchQueue.main.asyncAfter(deadline: .now() + 6) { [weak self] in self?.toggleTodoBoard() }
            DispatchQueue.main.asyncAfter(deadline: .now() + 8.5) { [weak self] in
                let count = "document.querySelector('#stats > .readout:nth-child(2) .readout-number').textContent"
                self?.deckView.evaluateJavaScript(count) { before, _ in
                    self?.boardView?.evaluateJavaScript("var n=document.querySelector('.todo.done[data-id]'); n && n.click(); n ? 'clicked' : 'none'") { clicked, _ in
                        DispatchQueue.main.asyncAfter(deadline: .now() + 3) {
                            self?.deckView.evaluateJavaScript(count) { after, _ in
                                print("todo_untick_selftest before=\(before ?? "nil") \(clicked ?? "nil") after=\(after ?? "nil")")
                                fflush(stdout)
                            }
                        }
                    }
                }
            }
        }
        // 自检用：带 TASKDECK_DUTY_SELFTEST=1（和临时文件夹）启动：用和真实点击同一个判断，在“离开中”带子正中点一下（上班），
        // 再在“下班”开关正中点一下（下班），打印每一步点到了什么、记录里有几段。
        if ProcessInfo.processInfo.environment["TASKDECK_DUTY_SELFTEST"] != nil {
            func tap(_ selector: String, _ done: @escaping (String) -> Void) {
                // 不直接调 toggleDuty：造一个真的鼠标按下 / 抬起事件交给工卡，走和手点完全一样的路（含坐标换算）。
                deckView.evaluateJavaScript("(function(){var b=document.querySelector('\(selector)');if(!b)return '';var r=b.getBoundingClientRect();return (r.left+r.width/2)+','+(r.top+r.height/2)})()") { [weak self] value, _ in
                    guard let self, let view = self.deckView, let window = view.window else { done("no-window"); return }
                    let parts = (value as? String ?? "").split(separator: ",").compactMap { Double($0) }
                    guard parts.count == 2 else { done("no-element"); return }
                    let zoom = Double(view.pageZoom), top = parts[1] * zoom
                    let local = NSPoint(x: parts[0] * zoom, y: view.isFlipped ? top : Double(view.bounds.height) - top)
                    let spot = view.convert(local, to: nil)
                    let before = Attendance.load().segments.map { $0.end == nil }
                    for type in [NSEvent.EventType.leftMouseDown, .leftMouseUp] {
                        guard let event = NSEvent.mouseEvent(with: type, location: spot, modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime, windowNumber: window.windowNumber, context: nil, eventNumber: 0, clickCount: 1, pressure: 1) else { done("no-event"); return }
                        if type == .leftMouseDown { view.mouseDown(with: event) } else { view.mouseUp(with: event) }
                    }
                    DispatchQueue.main.asyncAfter(deadline: .now() + 1) { done(Attendance.load().segments.map { $0.end == nil } != before ? "duty" : "nothing-recorded") }
                }
            }
            DispatchQueue.main.asyncAfter(deadline: .now() + 6) { [weak self] in
                tap(".duty-band") { first in
                    let afterIn = Attendance.load()
                    let recBefore = self?.recorder.isRecording ?? false
                    DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) {
                        tap(".deck-duty .duty-btn") { second in
                            let afterOut = Attendance.load()
                            let ok = first == "duty" && second == "duty" && afterIn.segments.count == 1 && afterIn.segments[0].end == nil && afterOut.segments.count == 1 && afterOut.segments[0].end != nil
                            print("duty_selftest band=\(first) open_after_in=\(Attendance.openIndex(afterIn) != nil) switch=\(second) closed_after_out=\(afterOut.segments.first?.end != nil) recording_before_out=\(recBefore) recording_after_out=\(self?.recorder.isRecording ?? false) \(ok ? "PASS" : "FAIL")"); fflush(stdout)
                            _ = self
                        }
                    }
                }
            }
        }
        // 自检用：带 TASKDECK_TODO_ADD_SELFTEST=1 启动，伸出待办板，点 ➕、输入一条、回车，打印存下的和板上显示的。
        if ProcessInfo.processInfo.environment["TASKDECK_TODO_ADD_SELFTEST"] != nil {
            DispatchQueue.main.asyncAfter(deadline: .now() + 6) { [weak self] in self?.toggleTodoBoard() }
            DispatchQueue.main.asyncAfter(deadline: .now() + 8.5) { [weak self] in
                self?.boardView?.evaluateJavaScript("document.querySelector('.addbtn').click(); var i=document.getElementById('addin'); i.value='自测加的一条'; i.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter'})); 'rowHidden=' + document.querySelector('.addrow').hidden + ' handler=' + (window.webkit && webkit.messageHandlers && !!webkit.messageHandlers.todo)") { first, error in
                    print("todo_add_selftest step1=\(first ?? "nil") error=\(error.map { String(describing: $0) } ?? "none")")
                    DispatchQueue.main.asyncAfter(deadline: .now() + 2) {
                        self?.boardView?.evaluateJavaScript("Array.from(document.querySelectorAll('.todo span')).map(function(n){return n.textContent}).join(' / ')") { shown, _ in
                            print("todo_add_selftest saved=\(self?.readTodoManual().compactMap { $0["what"] } ?? []) shown=\(shown ?? "nil")")
                            fflush(stdout)
                        }
                    }
                }
            }
        }
        // 自检用：带 TASKDECK_TODO_SELFTEST=1 启动，伸出待办板后在板里点第一条的小框，打印存下的打勾记录。
        if ProcessInfo.processInfo.environment["TASKDECK_TODO_SELFTEST"] != nil {
            DispatchQueue.main.asyncAfter(deadline: .now() + 6) { [weak self] in self?.toggleTodoBoard() }
            DispatchQueue.main.asyncAfter(deadline: .now() + 9) { [weak self] in
                self?.boardView?.evaluateJavaScript("var n=document.querySelector('.todo[data-id]'); n && n.click(); n ? n.querySelector('span').textContent : 'none'") { value, _ in
                    DispatchQueue.main.asyncAfter(deadline: .now() + 1) {
                        print("todo_selftest clicked=\(value ?? "nil") saved=\(self?.readTodoDone().keys.sorted() ?? [])")
                        fflush(stdout)
                    }
                }
            }
        }
        // 每日总结删除自检（只在 TASKDECK_SUPPORT_DIR 临时文件夹里跑）：展开第一天 → 点第一条重点的删除键 → 点第二天的删除键 → 打印板上剩下什么 → 退出。
        if ProcessInfo.processInfo.environment["TASKDECK_DAILY_DELETE_SELFTEST"] != nil {
            DispatchQueue.main.asyncAfter(deadline: .now() + 6) { [weak self] in self?.toggleBoard("daily") }
            DispatchQueue.main.asyncAfter(deadline: .now() + 9) { [weak self] in self?.boardView?.evaluateJavaScript("document.querySelector('.rc.can').click()", completionHandler: nil) }
            DispatchQueue.main.asyncAfter(deadline: .now() + 13) { [weak self] in self?.boardView?.evaluateJavaScript("document.querySelector('.rc ul .del').click()", completionHandler: nil) }
            DispatchQueue.main.asyncAfter(deadline: .now() + 17) { [weak self] in self?.boardView?.evaluateJavaScript("document.querySelectorAll('.rc-head .del')[1].click()", completionHandler: nil) }
            DispatchQueue.main.asyncAfter(deadline: .now() + 21) { [weak self] in
                self?.boardView?.evaluateJavaScript("document.querySelectorAll('.rc,.rq').length+' days, '+document.querySelectorAll('.rc ul li').length+' notes, open='+document.querySelectorAll('.rc.open').length") { shown, _ in
                    print("daily_delete_selftest board=\(shown ?? "nil")"); fflush(stdout); exit(0)
                }
            }
        }
        if ProcessInfo.processInfo.environment["TASKDECK_OPEN_DAILY"] != nil { DispatchQueue.main.asyncAfter(deadline: .now() + 6) { [weak self] in self?.toggleBoard("daily") } }
        if ProcessInfo.processInfo.environment["TASKDECK_OPEN_RECAP"] != nil { DispatchQueue.main.asyncAfter(deadline: .now() + 6) { [weak self] in self?.toggleRecapBoard() } }
        // 会议纪要板：=1 只伸出板；=open 再把第一份点开（出图用）。
        if let mode = ProcessInfo.processInfo.environment["TASKDECK_OPEN_MEETING"] {
            DispatchQueue.main.asyncAfter(deadline: .now() + 6) { [weak self] in self?.toggleBoard("meeting") }
            if mode == "open" { DispatchQueue.main.asyncAfter(deadline: .now() + 9) { [weak self] in self?.boardView?.evaluateJavaScript("document.querySelector('.mt-title').click()", completionHandler: nil) } }
        }
        // 会议纪要删除自检（只在 TASKDECK_SUPPORT_DIR 临时文件夹里跑）：伸出板 → 点第一份的删除键 → 打印剩下几份 → 退出。
        if ProcessInfo.processInfo.environment["TASKDECK_MEETING_DELETE_SELFTEST"] != nil {
            DispatchQueue.main.asyncAfter(deadline: .now() + 6) { [weak self] in self?.toggleBoard("meeting") }
            DispatchQueue.main.asyncAfter(deadline: .now() + 9) { [weak self] in self?.boardView?.evaluateJavaScript("document.querySelector('.mdel').click()", completionHandler: nil) }
            DispatchQueue.main.asyncAfter(deadline: .now() + 13) { [weak self] in
                self?.boardView?.evaluateJavaScript("document.querySelectorAll('.mt').length+' '+document.querySelector('.head b').textContent") { shown, _ in
                    self?.deckView.evaluateJavaScript("document.querySelector('.deck-meeting .readout-number').textContent") { cell, _ in
                        print("meeting_delete_selftest board=\(shown ?? "nil") cell=\(cell ?? "nil") files=\(self?.readMeetings().count ?? -1)"); fflush(stdout); exit(0)
                    }
                }
            }
        }
        if ProcessInfo.processInfo.environment["TASKDECK_OPEN_NOTEBOOK"] != nil { DispatchQueue.main.asyncAfter(deadline: .now() + 6) { [weak self] in self?.openNotebook() } }
    }

    func rebuildMenu() {
        let menu = NSMenu()
        menu.addItem(withTitle: "打开完整工作台", action: #selector(openFull), keyEquivalent: "")
        menu.addItem(withTitle: "打开随手记", action: #selector(openNotebook), keyEquivalent: "")
        menu.addItem(withTitle: Attendance.openIndex(Attendance.load()) == nil ? "上班" : "下班", action: #selector(toggleDuty), keyEquivalent: "")
        menu.addItem(withTitle: "改今天的上下班时间…", action: #selector(editDuty), keyEquivalent: "")
        menu.addItem(withTitle: recorder.isRecording ? "停止录音" : "开始录音", action: #selector(toggleRecording), keyEquivalent: "")
        menu.addItem(withTitle: "打开录音文件夹", action: #selector(openRecordings), keyEquivalent: "")
        menu.addItem(withTitle: "重新扫描任务", action: #selector(forceRefresh), keyEquivalent: "")
        menu.addItem(.separator())
        menu.addItem(withTitle: "设置…（名字、照片、AI、录音、邮箱和提醒方式、皮肤）", action: #selector(changeAI), keyEquivalent: ",")
        let (skinMenu, current) = makeSkinMenu()
        let skinItem = NSMenuItem(title: "换皮肤（现在：\(current.name)）", action: nil, keyEquivalent: "")
        skinItem.submenu = skinMenu
        menu.addItem(skinItem)
        let login = NSMenuItem(title: "开机自动打开", action: #selector(toggleLogin), keyEquivalent: "")
        login.state = SMAppService.mainApp.status == .enabled ? .on : .off
        menu.addItem(login)
        menu.addItem(.separator())
        menu.addItem(withTitle: "退出", action: #selector(quit), keyEquivalent: "")
        for item in menu.items { item.target = self }
        statusItem.menu = menu
    }

    // MARK: 数据

    // 网页上点了“叫 AI 来修”（本机版）：找到这个任务，交给选中的 AI 在后台修。接的是现成状态文件时不在这里修。
    // 菜单栏的 L：粗体几何 L，右上角一个小方块。模板图，跟着菜单栏自动变黑或变白。
    static func menuBarMark() -> NSImage {
        let image = NSImage(size: NSSize(width: 16, height: 16), flipped: false) { _ in
            NSColor.black.setFill()
            NSBezierPath(rect: NSRect(x: 2.5, y: 1.5, width: 3.6, height: 13)).fill()      // 竖
            NSBezierPath(rect: NSRect(x: 2.5, y: 1.5, width: 11, height: 3.6)).fill()      // 横
            NSBezierPath(rect: NSRect(x: 10.6, y: 11.6, width: 2.9, height: 2.9)).fill()   // 小方块
            return true
        }
        image.isTemplate = true
        return image
    }

    // MARK: 录音回顾
    var recapRunning = false
    func recapOptions() -> Recap.Options {
        var options = Recap.Options()
        options.engine = config.aiEngine
        options.language = config.recapLanguage ?? "zh"
        return options
    }
    func runRecap() {
        guard config.statusFile == nil, !recapRunning, renderJob == nil else { return }
        recapRunning = true
        let options = recapOptions()
        DispatchQueue.global(qos: .utility).async { [weak self] in
            let result = Recap.run(options)
            DispatchQueue.main.async { self?.recapRunning = false; if result.processed > 0 || !result.errors.isEmpty { self?.scanWanted = true; self?.refresh() } }
        }
    }

    // MARK: 邮件
    var mailChecking = false
    func checkMail() {
        guard config.statusFile == nil, let account = config.mailAccount, !mailChecking else { return }
        mailChecking = true
        let mode = config.mailMode ?? "important", engine = config.aiEngine
        DispatchQueue.global().async { [weak self] in
            Mail.check(account: account, mode: mode, engineId: engine)
            DispatchQueue.main.async { self?.mailChecking = false; self?.scanWanted = true; self?.refresh() }
        }
    }

    // 网页上点了“去 X 回”：找到这封信，在选好的 AI 里打开写好内容的新对话。
    func openMailReply(_ id: String) {
        guard let account = config.mailAccount, let engine = config.aiEngine,
              let item = (Mail.loadState()["items"] as? [[String: Any]] ?? []).first(where: { ($0["id"] as? String) == id }) else { return }
        DispatchQueue.global().async {
            let prompt = Mail.replyPrompt(item, account: account)
            DispatchQueue.main.async { Mail.openReply(prompt: prompt, engineId: engine) }
        }
    }

    func handleDeckRequest(_ body: [String: Any]) {
        if (body["type"] as? String) == "reply", let id = body["id"] as? String { openMailReply(id); return }
        if (body["type"] as? String) == "settings" { changeAI(); return }
        guard config.statusFile == nil, let engine = config.aiEngine, (body["type"] as? String) == "request",
              let id = body["id"] as? String, let data = body["data"] as? [String: Any], (data["action"] as? String) == "fix",
              let taskId = data["task_id"] as? String,
              let snap = (try? JSONSerialization.jsonObject(with: Data(cachedScan.utf8))) as? [String: Any] else { return }
        let tasks = ((snap["projects"] as? [[String: Any]]) ?? []).flatMap { ($0["tasks"] as? [[String: Any]]) ?? [] }
        guard let task = tasks.first(where: { ($0["id"] as? String) == taskId }) else { return }
        if AI.loadRepairs().contains(where: { $0.task_id == taskId && $0.status == "running" }) { return }
        let note = (data["note"] as? String).map { String($0.trimmingCharacters(in: .whitespacesAndNewlines).prefix(2000)) }.flatMap { $0.isEmpty ? nil : $0 }
        AI.startRepair(id: id, task: task, engineId: engine, note: note) { [weak self] in self?.scanWanted = true; self?.refresh(force: true) }
        scanWanted = true; refresh(force: true)
    }

    func userContentController(_ userContentController: WKUserContentController, didReceive message: WKScriptMessage, replyHandler: @escaping (Any?, String?) -> Void) {
        guard message.name == "taskdeckWaiting", message.frameInfo.isMainFrame, message.webView === fullView,
              let body = message.body as? [String: Any], let id = body["id"] as? String, !id.isEmpty,
              let action = body["action"] as? String, action == "ignore" || action == "done" else {
            replyHandler(nil, "没有读到可处理的事项。"); return
        }
        do {
            try Ignored.add(id, action: action)
            refresh()
            replyHandler(true, nil)
        } catch {
            replyHandler(nil, "没有保存，事项仍在列表里。请再试一次。")
        }
    }

    // 同时监听文件和父文件夹，原地改写和原子替换都能看到。
    func watchStatusFile() {
        let url = config.statusFile.map { URL(fileURLWithPath: expand($0)) }
        if url != watchedStatusURL {
            statusDirectoryWatcher?.cancel()
            statusDirectoryWatcher = nil
            statusWatcher?.cancel()
            statusWatcher = nil
            watchedStatusURL = url
            lastExternalStatus = nil
        }
        guard let url else { return }
        let replaced: DispatchSource.FileSystemEvent = [.rename, .delete]
        if statusDirectoryWatcher == nil {
            statusDirectoryWatcher = watchChanges(at: url.deletingLastPathComponent()) { [weak self] in
                guard let self else { return }
                if let events = self.statusDirectoryWatcher?.data, !events.intersection(replaced).isEmpty {
                    self.statusDirectoryWatcher?.cancel()
                    self.statusDirectoryWatcher = nil
                    self.statusWatcher?.cancel()
                    self.statusWatcher = nil
                }
                self.refresh()
            }
        }
        if statusWatcher == nil {
            statusWatcher = watchChanges(at: url) { [weak self] in
                guard let self else { return }
                if let events = self.statusWatcher?.data, !events.intersection(replaced).isEmpty {
                    self.statusWatcher?.cancel()
                    self.statusWatcher = nil
                }
                self.refresh()
            }
        }
    }

    func watchChanges(at url: URL, onChange: @escaping () -> Void) -> DispatchSourceFileSystemObject? {
        let fd = open(url.path, O_EVTONLY)
        guard fd >= 0 else { return nil }
        let watcher = DispatchSource.makeFileSystemObjectSource(fileDescriptor: fd, eventMask: [.write, .rename, .delete], queue: .main)
        watcher.setEventHandler(handler: onChange)
        watcher.setCancelHandler { close(fd) }
        watcher.resume()
        return watcher
    }

    func visibleSnapshot(_ snap: [String: Any]) -> String {
        let filtered = Ignored.filter(snap)
        return (try? JSONSerialization.data(withJSONObject: filtered, options: [.sortedKeys])).flatMap { String(data: $0, encoding: .utf8) } ?? lastPushed
    }

    func currentSnapshot() -> String {
        if let path = config.statusFile {
            if let data = try? Data(contentsOf: URL(fileURLWithPath: expand(path))),
               let snap = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
               snap["projects"] is [[String: Any]] {
                lastExternalStatus = snap
            }
            return lastExternalStatus.map(visibleSnapshot) ?? ""
        }
        // 扫描要读 Codex（启动 codex app-server）等，可能要十几秒，放到后台，扫完再推一次。
        if !scanning && (Date().timeIntervalSince(lastScan) > 290 || cachedScan.isEmpty || scanWanted) {
            scanning = true; scanWanted = false; lastScan = Date()
            let engine = config.aiEngine, mailAccount = config.mailAccount, recap = recapOptions()
            DispatchQueue.global().async { [weak self] in
                var snap = Scanner.snapshot()
                if let engine, let name = AI.engine(engine)?.name { snap = Scanner.withRepairs(snap, aiName: name) }
                snap = Mail.merge(snap, account: mailAccount)
                snap["recap"] = Recap.board(recap)
                let text = (try? JSONSerialization.data(withJSONObject: snap)).flatMap { String(data: $0, encoding: .utf8) } ?? ""
                DispatchQueue.main.async { guard let self else { return }; self.scanning = false; if !text.isEmpty { self.cachedScan = text; self.refresh() } }
            }
        }
        guard let snap = (try? JSONSerialization.jsonObject(with: Data(cachedScan.utf8))) as? [String: Any] else { return cachedScan }
        return visibleSnapshot(snap)
    }

    func operatorScript() -> String {
        let name = config.operatorName ?? NSFullUserName()
        var script = "window.__aiName=\(jsString(AI.engine(config.aiEngine)?.name ?? "Claude")); var n=document.getElementById('badge-name'); if(n) n.textContent=\(jsString(name));"
        if let path = config.avatarPath, let data = try? Data(contentsOf: URL(fileURLWithPath: expand(path))) {
            let type = path.lowercased().hasSuffix(".png") ? "png" : "jpeg"
            script += "var i=document.getElementById('badge-img'); if(i) i.src='data:image/\(type);base64,\(data.base64EncodedString())';"
        } else if config.statusFile == nil {
            // 没有选头像的新用户：不显示别人的照片，用名字的第一个字。
            script += "var i=document.getElementById('badge-img'); if(i&&i.parentNode){var b=i.parentNode;i.remove();b.style.cssText+='display:flex;align-items:center;justify-content:center;font:900 44px serif;color:#ff7a1a;';b.textContent=\(jsString(String(name.prefix(1))));}"
        }
        return script
    }

    func jsString(_ text: String) -> String {
        let data = (try? JSONSerialization.data(withJSONObject: [text])) ?? Data("[\"\"]".utf8)
        return String(String(data: data, encoding: .utf8)!.dropFirst().dropLast())
    }

    func push(to view: WKWebView?, snapshot: String) {
        guard let view, !snapshot.isEmpty else { return }
        let waitingNote = ""
        view.evaluateJavaScript("window.__push && window.__push(\(snapshot)); \(operatorScript()); \(waitingNote) true", completionHandler: nil)
    }

    func refresh(force: Bool = false) {
        watchStatusFile()
        pushMeetingState()
        let snapshot = currentSnapshot()
        if snapshot == lastPushed && !force { return }
        lastPushed = snapshot
        push(to: deckView, snapshot: snapshot)
        push(to: fullView, snapshot: snapshot)
        // 只刷新待办板和回顾板；随手记板不能跟着刷新，不然正在打的字会被冲掉。
        if todoBoard != nil && boardKind != "memo" { DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) { [weak self] in self?.fillTodoBoard(animate: false) } }
    }

    // MARK: 伸出板
    // 点底下“件事等你办”：从工卡下沿慢慢伸出一块板，列今天录音回顾里的全部待办；点录音条上的“回顾”：同样的板，内容是每小时回顾。
    // 再点同一个就收回去；开着一种时点另一种，板子原地换内容。板是挂在工卡上的子窗口，跟着工卡一起挪。
    // 数据由网页层给（window.__lastSnap.recap，和网页第 03 栏同一份）。
    var boardWindow: NSWindow?
    var boardView: WKWebView?
    var boardKind = ""

    @objc func toggleTodoBoard() { toggleBoard("todo") }
    @objc func toggleRecapBoard() { toggleBoard("recap") }

    func toggleBoard(_ kind: String) {
        if let board = boardWindow {
            let was = boardKind
            if was != kind && was != "memo" && kind != "memo" { boardKind = kind; fillBoard(animate: true); return }
            if was == "memo" { closeMemo() }
            boardWindow = nil; boardKind = ""
            if was != kind { DispatchQueue.main.asyncAfter(deadline: .now() + 0.4) { [weak self] in self?.toggleBoard(kind) } }
            let frame = board.frame
            NSAnimationContext.runAnimationGroup({ context in
                context.duration = 0.35
                context.timingFunction = CAMediaTimingFunction(name: .easeIn)
                board.animator().setFrame(NSRect(x: frame.minX, y: frame.maxY - 1, width: frame.width, height: 1), display: true)
            }, completionHandler: { [weak self] in
                self?.deckWindow.removeChildWindow(board)
                board.orderOut(nil)
                if self?.boardWindow == nil { self?.boardView = nil }
            })
            return
        }
        let board = BoardWindow(contentRect: NSRect(x: 0, y: 0, width: 10, height: 1), styleMask: [.borderless], backing: .buffered, defer: false)
        board.isOpaque = false
        board.backgroundColor = .clear
        board.hasShadow = false
        board.level = deckWindow.level
        board.collectionBehavior = deckWindow.collectionBehavior
        let boardConfig = WKWebViewConfiguration()
        boardConfig.userContentController.add(self, name: "todo")
        let view = BoardWebView(frame: .zero, configuration: boardConfig)
        view.setValue(false, forKey: "drawsBackground")
        view.pageZoom = deckZoom
        board.contentView = NSView(frame: .zero)
        board.contentView?.addSubview(view)
        if kind == "memo" { memoPrepare() }
        boardWindow = board
        boardView = view
        boardKind = kind
        fillBoard(animate: true)
    }

    // 老名字，同步刷新时用。
    func fillTodoBoard(animate: Bool) { fillBoard(animate: animate) }

    func refitBoard() {
        guard let board = boardWindow, let view = boardView, board.parent != nil else { return }
        let maxHeight = min(460 * deckScale, max(160, (deckWindow.screen?.visibleFrame.height ?? 900) - 40))
        view.evaluateJavaScript("document.getElementById('c') ? document.getElementById('c').scrollHeight : 200") { [weak self] measured, _ in
            guard let self, self.boardWindow === board else { return }
            let height = min(maxHeight, CGFloat((measured as? NSNumber)?.doubleValue ?? 200) * self.deckZoom)
            let top = self.deckWindow.frame.minY + 1 + self.design.boardTuck * self.deckScale
            view.frame = NSRect(x: 0, y: 0, width: board.frame.width, height: height)
            NSAnimationContext.runAnimationGroup { context in
                context.duration = 0.3
                context.timingFunction = CAMediaTimingFunction(name: .easeOut)
                board.animator().setFrame(NSRect(x: board.frame.minX, y: top - height, width: board.frame.width, height: height), display: true)
            }
        }
    }
    var todoBoard: NSWindow? { boardWindow }

    func fillBoard(animate: Bool) {
        guard let board = boardWindow, let view = boardView else { return }
        let kind = boardKind
        if kind == "memo" { layoutMemo(board: board, view: view, animate: animate); return }
        deckView.evaluateJavaScript("JSON.stringify((window.__lastSnap||{}).recap||null)") { [weak self] value, _ in
            guard let self, self.boardWindow === board, self.boardKind == kind else { return }
            let recap = ((value as? String).flatMap { try? JSONSerialization.jsonObject(with: Data($0.utf8)) }) as? [String: Any]
            self.boardStill = !animate
            let html = kind == "recap" ? self.recapBoardHTML(recap) : kind == "daily" ? self.dailyBoardHTML(recap) : kind == "meeting" ? self.meetingBoardHTML() : self.todoBoardHTML(recap)
            self.boardStill = false
            // 宽度正好等于工卡最下沿那条边，板子不能比卡片下沿宽。
            let bottomY = self.design.outline.map { $0[1] }.max() ?? self.design.height
            let edge = self.design.outline.filter { abs($0[1] - bottomY) < 0.5 }.map { $0[0] }
            let left = ((edge.min() ?? 12) + self.design.boardInset) * self.deckScale, right = ((edge.max() ?? (self.design.width - 12)) - self.design.boardInset) * self.deckScale
            let width = right - left
            let maxHeight = min(460 * self.deckScale, max(160, (self.deckWindow.screen?.visibleFrame.height ?? 900) - 40))
            view.frame = NSRect(x: 0, y: 0, width: width, height: maxHeight)
            view.loadHTMLString(html, baseURL: nil)
            // 先按最大高度排好版，量出内容真正多高，再伸到那么高；超出最大高度就在板里滚动。
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.25) {
                view.evaluateJavaScript("document.getElementById('c') ? document.getElementById('c').scrollHeight : 200") { measured, _ in
                    guard self.boardWindow === board, self.boardKind == kind else { return }
                    let px = CGFloat((measured as? NSNumber)?.doubleValue ?? 200)
                    let height = min(maxHeight, px * self.deckZoom)
                    view.frame = NSRect(x: 0, y: 0, width: width, height: height)
                    let deck = self.deckWindow.frame
                    let top = deck.minY + 1 + self.design.boardTuck * self.deckScale
                    let target = NSRect(x: deck.minX + left, y: top - height, width: width, height: height)
                    if board.parent == nil {
                        board.setFrame(NSRect(x: target.minX, y: top - 1, width: width, height: 1), display: false)
                        self.deckWindow.addChildWindow(board, ordered: .below)
                        board.orderFront(nil)
                    }
                    guard animate else { board.setFrame(target, display: true); return }
                    NSAnimationContext.runAnimationGroup { context in
                        context.duration = 0.6
                        context.timingFunction = CAMediaTimingFunction(name: .easeOut)
                        board.animator().setFrame(target, display: true)
                    }
                }
            }
        }
    }

    // 板子的左右边：正好等于工卡最下沿那条边。
    func boardEdges() -> (left: CGFloat, width: CGFloat) {
        let bottomY = design.outline.map { $0[1] }.max() ?? design.height
        let edge = design.outline.filter { abs($0[1] - bottomY) < 0.5 }.map { $0[0] }
        let left = ((edge.min() ?? 12) + design.boardInset) * deckScale, right = ((edge.max() ?? (design.width - 12)) - design.boardInset) * deckScale
        return (left, right - left)
    }

    // MARK: 随手记
    // 点“随手记”那一格：从工卡下沿伸出一块板，直接打字，停手 1.5 秒自动保存，收回时也保存。
    // 一块“草稿”加最多 9 条起了名字的随手记：草稿打完点“保存”取个名字，就变成板子最下面的一个标签；点标签打开那一条接着改。
    // 可以选加不加密码（板子右上角的按钮）：不加就存成本机 memos.json；加了就整份加密存 notebook.enc（同原来的密码本），
    // 每次打开先输密码，格子上显示一把锁，收回板子或点“上锁”即上锁（明文从内存清掉）。上锁、解锁、输密码都在板里做，不另弹窗口。
    // 每条除了纯文字，还存一份带格式的（RTF，记住哪些字加粗，⌘B 加粗）。
    struct MemoNote { var name: String; var text: String; var rtf: Data? = nil }
    var memoDraft = ""
    var memoDraftRTF: Data?
    var memoNotes: [MemoNote] = []
    var memoCurrent = -1          // -1 是草稿，0…8 是第几条
    var memoNaming = false        // 正在给草稿取名字
    var memoView: NSTextView?
    var memoNameField: NSTextField?
    static let memoLimit = 9
    static var memoPlainURL: URL { supportDir.appendingPathComponent("memos.json") }
    static var memoLegacyURL: URL { supportDir.appendingPathComponent("memo.txt") }
    var memoLocked: Bool { FileManager.default.fileExists(atPath: Notebook.fileURL.path) }

    var memoMode = "edit"         // edit 打字；unlock 输密码打开；setpw 设密码（输两遍）
    var memoFields: [NSSecureTextField] = []
    var memoMessage: NSTextField?
    var memoHeaderView: WKWebView?
    var memoBoard: NSWindow?
    // 随手记板的四个颜色跟着皮肤走：强调色、字、纸、纸外面的底。
    var memoOrange: NSColor { design.skin == "apple" ? NSColor(calibratedRed: 0, green: 0.478, blue: 1, alpha: 1) : design.skin == "loopy" ? NSColor(calibratedRed: 0.88, green: 0.21, blue: 0.44, alpha: 1) : NSColor(calibratedRed: 1, green: 0.48, blue: 0.10, alpha: 1) }
    var memoInk: NSColor { design.skin == "apple" ? NSColor(calibratedRed: 0.11, green: 0.11, blue: 0.12, alpha: 1) : design.skin == "loopy" ? NSColor(calibratedRed: 0.42, green: 0.13, blue: 0.25, alpha: 1) : NSColor(calibratedRed: 0.96, green: 0.94, blue: 0.90, alpha: 1) }
    var memoPaper: NSColor { design.layer == "soft" ? .white : NSColor(calibratedRed: 0.07, green: 0.06, blue: 0.06, alpha: 1) }
    var memoBack: NSColor { design.skin == "apple" ? NSColor(calibratedRed: 0.93, green: 0.93, blue: 0.95, alpha: 1) : design.skin == "loopy" ? NSColor(calibratedRed: 1, green: 0.89, blue: 0.93, alpha: 1) : .black }
    var memoSoft: Bool { design.layer == "soft" }

    // 整份随手记 ⇄ 文字。老的密码本、老的 memo.txt 里只有一段字，读进来当草稿。
    func memoEncode() -> String {
        var value: [String: Any] = ["v": 2, "draft": memoDraft, "notes": memoNotes.map { note -> [String: Any] in
            var row: [String: Any] = ["name": note.name, "text": note.text]
            if let rtf = note.rtf { row["rtf"] = rtf.base64EncodedString() }
            return row
        }]
        if let rtf = memoDraftRTF { value["draft_rtf"] = rtf.base64EncodedString() }
        return (try? JSONSerialization.data(withJSONObject: value, options: [.sortedKeys])).flatMap { String(data: $0, encoding: .utf8) } ?? ""
    }

    func memoDecode(_ text: String) {
        memoCurrent = -1; memoNaming = false
        if let value = (try? JSONSerialization.jsonObject(with: Data(text.utf8))) as? [String: Any], (value["v"] as? Int) == 2 {
            memoDraft = (value["draft"] as? String) ?? ""
            memoDraftRTF = (value["draft_rtf"] as? String).flatMap { Data(base64Encoded: $0) }
            memoNotes = ((value["notes"] as? [[String: Any]]) ?? []).prefix(AppDelegate.memoLimit).map {
                MemoNote(name: ($0["name"] as? String) ?? "", text: ($0["text"] as? String) ?? "", rtf: ($0["rtf"] as? String).flatMap { Data(base64Encoded: $0) })
            }
        } else { memoDraft = text; memoDraftRTF = nil; memoNotes = [] }
    }

    func memoLoadPlain() {
        if let text = try? String(contentsOf: AppDelegate.memoPlainURL, encoding: .utf8) { memoDecode(text) }
        else { memoDecode((try? String(contentsOf: AppDelegate.memoLegacyURL, encoding: .utf8)) ?? "") }
    }

    func memoPrepare() {
        notePassword = nil
        memoMode = memoLocked ? "unlock" : "edit"
        if memoLocked { memoDraft = ""; memoNotes = []; memoCurrent = -1; memoNaming = false } else { memoLoadPlain() }
    }

    // 打字区里的字收回到草稿或当前那一条。
    func memoCollect() {
        guard let view = memoView else { return }
        let rtf = view.rtf(from: NSRange(location: 0, length: (view.string as NSString).length))
        if memoCurrent >= 0 && memoCurrent < memoNotes.count { memoNotes[memoCurrent].text = view.string; memoNotes[memoCurrent].rtf = rtf }
        else { memoDraft = view.string; memoDraftRTF = rtf }
    }

    func memoWritePlain() -> Bool {
        do {
            try FileManager.default.createDirectory(at: supportDir, withIntermediateDirectories: true)
            try memoEncode().write(to: AppDelegate.memoPlainURL, atomically: true, encoding: .utf8)
            try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: AppDelegate.memoPlainURL.path)
            try? FileManager.default.removeItem(at: AppDelegate.memoLegacyURL)
            return true
        } catch { return false }
    }

    func saveMemo() {
        guard memoMode == "edit" else { return }
        memoCollect()
        if let password = notePassword {
            if !Notebook.save(text: memoEncode(), password: password, to: Notebook.fileURL) { memoSay("没保存成功，先别收起，把内容复制出来") }
        } else if !memoWritePlain() { memoSay("没保存成功，先别收起，把内容复制出来") }
    }

    func closeMemo() {
        noteSaveTimer?.invalidate()
        saveMemo()
        memoView?.string = ""
        memoFields.forEach { $0.stringValue = "" }
        memoDraft = ""; memoNotes = []; memoCurrent = -1; memoNaming = false
        memoView = nil; noteText = nil; notePassword = nil; memoNameField = nil
        memoFields = []; memoBoard = nil; memoHeaderView = nil; memoMode = "edit"
    }

    func pushMemoState() {
        deckView?.evaluateJavaScript("window.__memoLocked = \(memoLocked ? "true" : "false"); window.__memoPaint && window.__memoPaint(); true", completionHandler: nil)
    }

    func layoutMemo(board: NSWindow, view: WKWebView, animate: Bool) {
        let (left, width) = boardEdges()
        let height = 370 * deckScale   // 放得下“草稿”加 9 张签
        view.frame = NSRect(x: 0, y: 0, width: width, height: height)
        memoBoard = board; memoHeaderView = view
        buildMemoPane()
        let deck = deckWindow.frame
        let top = deck.minY + 1 + design.boardTuck * deckScale
        let target = NSRect(x: deck.minX + left, y: top - height, width: width, height: height)
        board.setFrame(NSRect(x: target.minX, y: top - 1, width: width, height: 1), display: false)
        deckWindow.addChildWindow(board, ordered: .below)
        board.orderFront(nil)
        NSAnimationContext.runAnimationGroup({ context in
            context.duration = animate ? 0.6 : 0
            context.timingFunction = CAMediaTimingFunction(name: .easeOut)
            board.animator().setFrame(target, display: true)
        }, completionHandler: { [weak self] in
            // 自检时不抢键盘。
            if ProcessInfo.processInfo.environment["TASKDECK_MEMO_FLOW"] == nil { NSApp.activate(ignoringOtherApps: true); board.makeKey() }
            self?.focusMemo()
        })
    }

    func focusMemo() {
        guard let board = memoBoard else { return }
        if let field = memoNameField { board.makeFirstResponder(field) }
        else if let text = memoView { board.makeFirstResponder(text) }
        else if let field = memoFields.first { board.makeFirstResponder(field) }
    }

    func memoLabel(_ text: String, size: CGFloat, color: NSColor) -> NSTextField {
        let label = NSTextField(wrappingLabelWithString: text)
        label.font = NSFont.systemFont(ofSize: size * deckScale)
        label.textColor = color
        return label
    }

    func memoButton(_ title: String, _ action: Selector, filled: Bool = false, tag: Int = 0) -> NSButton {
        let button = NSButton(title: title, target: self, action: action)
        button.tag = tag
        button.isBordered = false
        button.wantsLayer = true
        button.layer?.borderWidth = 1
        button.layer?.borderColor = memoOrange.cgColor
        button.layer?.backgroundColor = filled ? memoOrange.cgColor : memoBack.cgColor
        if memoSoft { button.layer?.cornerRadius = 6 * deckScale }
        button.attributedTitle = NSAttributedString(string: title, attributes: [.foregroundColor: filled ? (memoSoft ? NSColor.white : NSColor.black) : memoOrange, .font: NSFont.boldSystemFont(ofSize: 10 * deckScale)])
        let size = button.attributedTitle.size()
        button.frame.size = NSSize(width: min(size.width + 14 * deckScale, 110 * deckScale), height: 17 * deckScale)
        button.lineBreakMode = .byTruncatingTail
        return button
    }

    func memoStyleField(_ field: NSTextField, _ placeholder: String) {
        field.placeholderString = placeholder
        field.font = NSFont.systemFont(ofSize: 11 * deckScale)
        field.textColor = memoInk
        field.backgroundColor = memoSoft ? .white : NSColor(calibratedWhite: 0.02, alpha: 1)
        field.drawsBackground = true
        field.isBordered = false
        field.focusRingType = .none
        field.wantsLayer = true
        field.layer?.borderWidth = 1
        field.layer?.borderColor = memoOrange.cgColor
        field.target = self
    }

    func memoField(_ placeholder: String) -> NSSecureTextField {
        let field = NSSecureTextField(frame: .zero)
        memoStyleField(field, placeholder)
        return field
    }

    // 按当前样子重画板里的东西：标题条（网页画）+ 右上角按钮 + 中间的打字区或密码框 + 最下面的标签条。
    func buildMemoPane() {
        guard let board = memoBoard, let header = memoHeaderView, let root = board.contentView else { return }
        let s = deckScale
        let width = header.frame.width, height = header.frame.height
        let head = 28 * s + design.boardTuck * s, pad = 7 * s, gap = 5 * s   // 圆角卡：板子上沿塞在卡背后的那一段不放东西
        root.subviews.filter { $0 !== header }.forEach { $0.removeFromSuperview() }
        memoView = nil; noteText = nil; memoFields = []; memoMessage = nil; memoNameField = nil
        let title: String
        switch memoMode {
        case "unlock": title = "随手记 · 已上锁"
        case "setpw": title = "随手记 · 设密码"
        default: title = memoCurrent >= 0 && memoCurrent < memoNotes.count ? memoNotes[memoCurrent].name : "随手记"
        }
        header.loadHTMLString(boardPage(code: "MEMO", title: boardEsc(title), count: -1, body: ""), baseURL: nil)

        // 标题条右边：加密码 / 上锁、去掉密码。
        var buttons: [NSButton] = []
        if memoMode == "edit" {
            if notePassword != nil { buttons = [memoButton("上锁", #selector(memoRelock), filled: true), memoButton("去掉密码", #selector(memoRemovePassword))] }
            else { buttons = [memoButton("加密码", #selector(memoStartSetPassword))] }
        }
        var x = width - pad
        for button in buttons.reversed() {
            x -= button.frame.width
            button.frame.origin = NSPoint(x: x, y: height - head + (28 * s - button.frame.height) / 2 - 1 * s)   // 放在标题条那 28 点里居中（head 还含塞在卡背后的那一段）
            root.addSubview(button)
            x -= gap
        }

        var area = NSRect(x: pad, y: pad + 4 * s, width: width - pad * 2, height: height - head - pad * 2 - 4 * s)
        if memoMode == "edit" {
            // 左边一列文件夹签：
            // 最上面是“草稿”，下面是存过的随手记（最多 9 条）。选中的那张签和右边的纸连成一片，没选中的暗一些、缩在后面。
            // 右边是“纸”：打字区；纸下面一行是“保存 / 删除这条”和提示，取名字时这一行变成名字框。
            let tabWidth = 58 * s, tabHeight = 22 * s, tabGap = 3 * s, rowHeight = 20 * s
            let paper = NSRect(x: area.minX + tabWidth, y: area.minY + rowHeight + 4 * s, width: area.width - tabWidth, height: area.height - rowHeight - 4 * s)
            let sheet = NSView(frame: paper)
            sheet.wantsLayer = true
            sheet.layer?.backgroundColor = memoPaper.cgColor
            sheet.layer?.borderColor = memoOrange.cgColor
            if memoSoft { sheet.layer?.cornerRadius = 6 * s; sheet.layer?.maskedCorners = [.layerMaxXMinYCorner, .layerMaxXMaxYCorner, .layerMinXMinYCorner] }
            sheet.layer?.borderWidth = 1
            root.addSubview(sheet)
            var titles = ["草稿"] + memoNotes.map { $0.name }
            if titles.count > AppDelegate.memoLimit + 1 { titles = Array(titles.prefix(AppDelegate.memoLimit + 1)) }
            var ty = paper.maxY - 6 * s
            for (offset, title) in titles.enumerated() {
                let index = offset - 1
                ty -= tabHeight
                let tab = MemoTab(frame: NSRect(x: area.minX, y: ty, width: tabWidth + 2, height: tabHeight))
                tab.wantsLayer = true   // 要压在纸的框线上面，选中的签才能盖住那一段框线、和纸连成一片
                tab.title = title
                tab.active = index == memoCurrent
                tab.scale = s
                tab.paper = memoPaper; tab.orange = memoOrange; tab.ink = memoInk
                if memoSoft { tab.back = memoBack; tab.soft = true }
                tab.onClick = { [weak self] in self?.memoSelect(index) }
                root.addSubview(tab)
                ty -= tabGap
            }
            if memoNaming {
                let field = NSTextField(frame: .zero)
                memoStyleField(field, "给这条随手记取个名字，按回车保存")
                field.action = #selector(memoConfirmName)
                let ok = memoButton("保存", #selector(memoConfirmName), filled: true), cancel = memoButton("取消", #selector(memoCancelName))
                let fieldWidth = paper.width - ok.frame.width - cancel.frame.width - gap * 2
                field.frame = NSRect(x: paper.minX, y: area.minY, width: fieldWidth, height: 17 * s)
                ok.frame.origin = NSPoint(x: field.frame.maxX + gap, y: area.minY + 1 * s)
                cancel.frame.origin = NSPoint(x: ok.frame.maxX + gap, y: area.minY + 1 * s)
                [field, ok, cancel].forEach { root.addSubview($0) }
                memoNameField = field
            } else {
                let action = memoCurrent < 0 ? memoButton("保存", #selector(memoStartName)) : memoButton("删除这条", #selector(memoDelete))
                action.frame.origin = NSPoint(x: paper.maxX - action.frame.width, y: area.minY + 2 * s)
                root.addSubview(action)
                let message = memoLabel("", size: 10, color: NSColor(calibratedRed: 1, green: 0.25, blue: 0.25, alpha: 1))
                message.frame = NSRect(x: paper.minX, y: area.minY + 2 * s, width: paper.width - action.frame.width - gap, height: 14 * s)
                root.addSubview(message)
                memoMessage = message
            }
            let scroll = NSTextView.scrollableTextView()
            scroll.frame = paper.insetBy(dx: 5 * s, dy: 4 * s)
            scroll.drawsBackground = false
            scroll.hasVerticalScroller = true
            scroll.scrollerStyle = .overlay
            let text = scroll.documentView as! NSTextView
            text.drawsBackground = false
            text.isRichText = true   // 要能加粗；粘贴一律按纯文字（见 BoardWindow），外面的字体颜色不带进来
            text.font = NSFont.systemFont(ofSize: 12 * s)   // 字放大
            text.textColor = memoInk
            text.insertionPointColor = memoOrange
            text.isAutomaticQuoteSubstitutionEnabled = false
            text.isAutomaticDashSubstitutionEnabled = false
            text.isAutomaticTextReplacementEnabled = false
            text.allowsUndo = true
            let onNote = memoCurrent >= 0 && memoCurrent < memoNotes.count
            let plain = onNote ? memoNotes[memoCurrent].text : memoDraft
            let rich = onNote ? memoNotes[memoCurrent].rtf : memoDraftRTF
            if let rich, let attributed = NSAttributedString(rtf: rich, documentAttributes: nil), attributed.string == plain {
                text.textStorage?.setAttributedString(attributed)
            } else { text.string = plain }
            text.typingAttributes = [.font: NSFont.systemFont(ofSize: 12 * s), .foregroundColor: memoInk]
            text.delegate = self
            root.addSubview(scroll)
            memoView = text; noteText = text
        } else {
            // 密码框那一套：一句说明、一两个密码框、按钮、出错时的一行红字。从上往下排。
            var y = area.maxY
            let prompt = memoMode == "unlock" ? "随手记已上锁。输入密码，按回车打开。" : "给随手记设一个密码，输两遍。以后打开要输它；忘了就再也打不开，没有找回办法。"
            let label = memoLabel(prompt, size: 10, color: memoInk)
            let labelHeight = label.cell!.cellSize(forBounds: NSRect(x: 0, y: 0, width: area.width, height: 1000)).height
            y -= labelHeight; label.frame = NSRect(x: area.minX, y: y, width: area.width, height: labelHeight)
            root.addSubview(label)
            let fieldHeight = 17 * s
            let names = memoMode == "unlock" ? ["密码"] : ["密码（至少 4 位）", "再输一遍"]
            for (index, name) in names.enumerated() {
                y -= fieldHeight + 6 * s
                let field = memoField(name)
                field.frame = NSRect(x: area.minX, y: y, width: area.width, height: fieldHeight)
                field.action = index == names.count - 1 ? (memoMode == "unlock" ? #selector(memoUnlock) : #selector(memoConfirmSetPassword)) : nil
                root.addSubview(field)
                memoFields.append(field)
            }
            if memoFields.count == 2 { memoFields[0].nextKeyView = memoFields[1]; memoFields[1].nextKeyView = memoFields[0] }
            y -= 15 * s + 8 * s
            var bx = area.minX
            let actions: [NSButton] = memoMode == "unlock"
                ? [memoButton("解锁", #selector(memoUnlock), filled: true)]
                : [memoButton("设好了", #selector(memoConfirmSetPassword), filled: true), memoButton("取消", #selector(memoCancelSetPassword))]
            for button in actions { button.frame.origin = NSPoint(x: bx, y: y); root.addSubview(button); bx += button.frame.width + 6 * s }
            let message = memoLabel("", size: 10, color: NSColor(calibratedRed: 1, green: 0.25, blue: 0.25, alpha: 1))
            message.frame = NSRect(x: area.minX, y: y - 18 * s, width: area.width, height: 14 * s)
            root.addSubview(message)
            memoMessage = message
        }
        if board.parent != nil { focusMemo() }
    }

    func memoSay(_ text: String) { memoMessage?.stringValue = text }

    // 点标签：先把正在改的存好，再打开那一条（tag -1 是草稿）。
    @objc func memoPick(_ sender: NSButton) { memoSelect(sender.tag) }

    // 点文件夹签：先把正在改的存好，再打开那一条（-1 是草稿）。
    func memoSelect(_ index: Int) {
        noteSaveTimer?.invalidate()
        saveMemo()
        memoCurrent = index >= 0 && index < memoNotes.count ? index : -1
        buildMemoPane()
    }

    @objc func memoStartName() {
        memoCollect()
        guard !memoDraft.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { memoSay("草稿是空的，先写点东西再保存"); return }
        guard memoNotes.count < AppDelegate.memoLimit else { memoSay("最多 \(AppDelegate.memoLimit) 条，先打开一条点“删除这条”"); return }
        saveMemo()
        memoNaming = true
        buildMemoPane()
    }

    @objc func memoConfirmName() {
        let name = (memoNameField?.stringValue ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty else { return }
        memoCollect()
        memoNotes.append(MemoNote(name: String(name.prefix(20)), text: memoDraft, rtf: memoDraftRTF))
        memoDraft = ""; memoDraftRTF = nil
        memoNaming = false
        memoCurrent = memoNotes.count - 1
        buildMemoPane()
        saveMemo()
    }

    @objc func memoCancelName() {
        memoCollect()
        memoNaming = false
        buildMemoPane()
    }

    @objc func memoDelete() {
        guard memoCurrent >= 0 && memoCurrent < memoNotes.count else { return }
        memoNotes.remove(at: memoCurrent)
        memoCurrent = -1
        memoView = nil
        buildMemoPane()
        saveMemo()
    }

    @objc func memoUnlock() {
        let password = memoFields.first?.stringValue ?? ""
        guard let opened = Notebook.open(password: password, from: Notebook.fileURL) else { memoFields.first?.stringValue = ""; memoSay("密码不对，再试一次"); return }
        notePassword = password
        memoDecode(opened)
        memoMode = "edit"
        buildMemoPane()
    }

    @objc func memoStartSetPassword() {
        saveMemo()
        memoMode = "setpw"
        buildMemoPane()
    }

    @objc func memoCancelSetPassword() {
        memoMode = "edit"
        buildMemoPane()
    }

    @objc func memoConfirmSetPassword() {
        let first = memoFields.first?.stringValue ?? "", second = memoFields.last?.stringValue ?? ""
        guard first.count >= 4 else { memoSay("密码至少 4 位"); return }
        guard first == second else { memoFields.last?.stringValue = ""; memoSay("两次输入的不一样"); return }
        guard Notebook.save(text: memoEncode(), password: first, to: Notebook.fileURL) else { memoSay("没加上密码，原来的内容没动"); return }
        try? FileManager.default.removeItem(at: AppDelegate.memoPlainURL)
        try? FileManager.default.removeItem(at: AppDelegate.memoLegacyURL)
        notePassword = first
        memoMode = "edit"
        buildMemoPane()
        pushMemoState(); rebuildMenu()
    }

    // 上锁：存好、把明文从内存清掉，板子不收，直接变成输密码的样子。
    @objc func memoRelock() {
        noteSaveTimer?.invalidate()
        saveMemo()
        memoView?.string = ""
        memoDraft = ""; memoNotes = []; memoCurrent = -1; memoNaming = false
        notePassword = nil
        memoMode = "unlock"
        buildMemoPane()
    }

    @objc func memoRemovePassword() {
        guard notePassword != nil else { return }
        memoCollect()
        guard memoWritePlain() else { memoSay("没去掉密码，原来的内容没动"); return }
        try? FileManager.default.removeItem(at: Notebook.fileURL)
        notePassword = nil
        buildMemoPane()
        pushMemoState(); rebuildMenu()
    }

    func boardEsc(_ text: String) -> String { text.replacingOccurrences(of: "&", with: "&amp;").replacingOccurrences(of: "<", with: "&lt;").replacingOccurrences(of: ">", with: "&gt;") }

    func todayHours(_ recap: [String: Any]?) -> [[String: Any]] {
        let formatter = DateFormatter()
        formatter.timeZone = TimeZone.current
        formatter.dateFormat = "yyyy-MM-dd"
        guard let recap, (recap["date"] as? String) == formatter.string(from: Date()), let hours = recap["hours"] as? [[String: Any]] else { return [] }
        return hours
    }

    var boardStill = false   // 原地刷新时不再播一遍逐条淡入
    func boardPage(code: String, title: String, count: Int, body: String) -> String {
        let still = boardStill ? "<style>.item{animation:none!important;opacity:1!important;transform:none!important}</style>" : ""
        return """
        <!doctype html><meta charset="utf-8"><style>
        html,body{margin:0;height:100%;background:transparent;overflow:hidden}
        body{font-family:"PingFang SC",sans-serif;color:#f4efe6}
        .board{position:absolute;inset:0;overflow-y:auto;background:rgba(6,6,8,0.985);border:2px solid #ff7a1a;border-top:0;box-sizing:border-box;
          clip-path:polygon(0 0,100% 0,100% calc(100% - 18px),calc(100% - 18px) 100%,18px 100%,0 calc(100% - 18px))}
        .head{position:sticky;top:0;z-index:1;height:52px;display:flex;align-items:center;gap:12px;padding:0 14px 0 0;background:#000;border-bottom:2px solid #ff7a1a;
          font-family:"DIN Condensed","Avenir Next Condensed",sans-serif;font-weight:700;font-size:22px;letter-spacing:.12em;color:#ff7a1a}
        .head i{align-self:stretch;width:46px;background:repeating-linear-gradient(-45deg,#ff7a1a 0 6px,#000 6px 12px);background-size:16.97px 100%;animation:m .6s linear infinite}
        .head b{margin-left:auto;color:#000;background:#ff7a1a;padding:2px 10px;font-variant-numeric:tabular-nums}
        @keyframes m{to{background-position:16.97px 0}}
        .list{margin:0;padding:4px 14px 26px;list-style:none}
        .item{padding:9px 0;border-top:1px dashed rgba(255,122,26,.3);opacity:0;transform:translateY(-6px);animation:in .35s ease-out forwards}
        .item:first-child{border-top:0}
        .todo{display:grid;grid-template-columns:24px 1fr;column-gap:10px}
        .todo i{width:14px;height:14px;margin-top:6px;border:2px solid #ff7a1a}
        .todo span{font-size:20px;line-height:1.35}
        .todo em{grid-column:2;font-style:normal;font-size:18px;color:rgba(244,239,230,.55)}
        .todo{cursor:pointer}
        .addbtn{position:absolute;right:22px;bottom:22px;width:44px;height:44px;border:2px solid #ff7a1a;background:#000;color:#ff7a1a;font:700 34px/38px sans-serif;cursor:pointer;padding:0;z-index:3}
        .addbtn:hover{background:#ff7a1a;color:#000}
        .addrow{position:absolute;left:14px;right:80px;bottom:22px;z-index:3}
        .addrow[hidden]{display:none}
        .tnone{margin:0!important;padding:18px 14px 86px}
        .addrow input{width:100%;box-sizing:border-box;height:44px;padding:0 12px;background:#050505;border:2px solid #ff7a1a;color:#f4efe6;font:20px "PingFang SC",sans-serif;outline:none}
        .list{padding-bottom:76px!important}
        .todo i{position:relative;box-sizing:border-box;width:18px;height:18px;margin-top:4px}
        .todo.done i{background:#ff7a1a}
        .todo.done i::after{content:"";position:absolute;left:4px;top:0;width:5px;height:10px;border:solid #000;border-width:0 3px 3px 0;transform:rotate(45deg)}
        .todo.done span{text-decoration:line-through;color:rgba(244,239,230,.45)}
        .hour h3{margin:0 0 4px;font-family:"DIN Condensed","Avenir Next Condensed",sans-serif;font-size:22px;letter-spacing:.06em;color:#ff7a1a;font-weight:700}
        .hour h3 small{font-size:18px;color:rgba(244,239,230,.55);font-weight:400;margin-left:8px}
        .hour p{margin:0;font-size:19px;line-height:1.45}
        .hour ul{margin:6px 0 0;padding-left:22px;font-size:18px;line-height:1.4;color:rgba(244,239,230,.82)}
        .quiet{font-size:18px;color:rgba(244,239,230,.45)}
        @keyframes in{to{opacity:1;transform:none}}
        .none{margin:16px 14px 26px;font-size:18px;color:rgba(244,239,230,.6)}
        </style><div class="board"><div id="c"><div class="head"><i></i>\(design.layer == "soft" ? "" : code + " · ")\(title)\(count >= 0 ? "<b>\(count)</b>" : "")</div>\(body)</div></div>
        <script>document.querySelectorAll('.item').forEach(function(n,i){n.style.animationDelay=(0.25+i*0.08)+'s'})
        ;(function(){var b=document.querySelector('.addbtn'),r=document.querySelector('.addrow'),i=document.getElementById('addin');if(!b)return;
        b.addEventListener('click',function(){r.hidden=false;try{webkit.messageHandlers.todo.postMessage({focus:1})}catch(e){}setTimeout(function(){i.focus()},60)});
        i.addEventListener('keydown',function(e){if(e.key==='Enter'&&!e.isComposing&&i.value.trim()){try{webkit.messageHandlers.todo.postMessage({add:i.value})}catch(x){}i.value=''}else if(e.key==='Escape'){r.hidden=true}})})();
        document.querySelectorAll('.todo[data-id]').forEach(function(n){n.addEventListener('click',function(){n.classList.toggle('done');try{webkit.messageHandlers.todo.postMessage(JSON.parse(n.getAttribute('data-id'))[0])}catch(e){}})})</script>
        \(still)\(boardSkinStyle)
        """
    }

    // 苹果风、Loopy 皮肤下，伸出的几块板换成同一套样子：浅色底、圆角、系统字或圆体字，强调色换成蓝或粉。
    // 写成一段盖在最后的样式，板子的内容和按钮一处不动。EVA 皮肤返回空。
    var boardSkinStyle: String {
        guard design.layer == "soft" else { return "" }
        let loopy = design.skin == "loopy"
        let vars = loopy
            ? "--bg:#fff3f7;--card:#ffffff;--ink:#6b2140;--muted:#b0557a;--acc:#e0356f;--soft:#ffe3ec;--line:#ffc8d9;--edge:rgba(255,255,255,.95);--font:ui-rounded,\"SF Pro Rounded\",\"PingFang SC\",sans-serif;--r:26px"
            : "--bg:#f5f5f7;--card:#ffffff;--ink:#1d1d1f;--muted:#86868b;--acc:#007aff;--soft:rgba(0,122,255,.12);--line:rgba(0,0,0,.1);--edge:rgba(0,0,0,.12);--font:-apple-system,\"SF Pro Text\",\"PingFang SC\",sans-serif;--r:22px"
        let tuck = Int(design.boardTuck * 2)
        return """
        <style>
        :root{\(vars)}
        body{font-family:var(--font)!important;color:var(--ink)!important;-webkit-font-smoothing:antialiased}
        .board{background:var(--bg)!important;border:\(loopy ? "5px" : "1px") solid var(--edge)!important;border-top:0!important;clip-path:none!important;border-radius:0 0 var(--r) var(--r)!important}
        #c{padding-top:\(tuck)px}
        .head{top:\(tuck)px!important;background:var(--bg)!important;border-bottom:1px solid var(--line)!important;color:var(--ink)!important;font-family:var(--font)!important;font-weight:\(loopy ? "800" : "700")!important;letter-spacing:0!important;font-size:24px!important;padding:0 16px 0 20px!important}
        .head i{display:none!important}
        .head b{background:var(--soft)!important;color:var(--acc)!important;border-radius:999px;padding:2px 14px!important}
        .item{border-top:1px solid var(--line)!important}
        .item:first-child{border-top:0!important}
        .todo i{border:2px solid var(--acc)!important;border-radius:50%!important}
        .todo.done i{background:var(--acc)!important}
        .todo.done i::after{border-color:#fff!important}
        .todo em,.todo.done span,.quiet,.none,.rc-min,.rc-meta,.hour h3 small,.mt-who,.mt-meta,.mt-body small{color:var(--muted)!important}
        .addbtn{border:0!important;background:var(--acc)!important;color:#fff!important;border-radius:50%!important}
        .addrow input{background:#fff!important;border:2px solid var(--acc)!important;color:var(--ink)!important;border-radius:14px!important;font-family:var(--font)!important}
        .hour h3,.rc-code,.rc-pts,.mt-meta span,.mt-body h4{color:var(--acc)!important;font-family:var(--font)!important;letter-spacing:0!important}
        .hour ul,.rc-sum,.rc ul,.mt-title,.mt-sum,.mt-body h5,.mt-body ul{color:var(--ink)!important}
        .list.rc-list::before{background:var(--line)!important}
        .tl{color:var(--acc)!important;font-family:var(--font)!important}
        .tl b{font-size:26px!important;letter-spacing:0!important}
        .tl small{color:var(--muted)!important;letter-spacing:0!important}
        .tl i{background:var(--acc)!important;box-shadow:none!important;border-radius:50%!important;transform:none!important}
        .tl::after{background:var(--acc)!important}
        .rq .tl{color:var(--muted)!important}
        .rq .tl i{background:var(--bg)!important;border-color:var(--muted)!important}
        .rq .tl::after{background:var(--line)!important}
        .rc{border:0!important;background:var(--card)!important;border-radius:18px!important;box-shadow:\(loopy ? "0 5px 0 #ffadc7" : "0 1px 3px rgba(0,0,0,.1)")}
        .rc::after{display:none!important}
        .rc-head{font-family:var(--font)!important;letter-spacing:0!important}
        .rc-tag{background:var(--acc)!important;color:#fff!important;clip-path:none!important;border-radius:999px;padding:2px 14px!important;font-size:21px!important}
        .rc-bars i{border-color:var(--acc)!important;transform:none!important;border-radius:3px}
        .rc-bars i.on{background:var(--acc)!important}
        .rc ul{border-top:1px solid var(--line)!important}
        .rq{border:1px dashed var(--line)!important;border-radius:14px;color:var(--muted)!important;font-family:var(--font)!important;letter-spacing:0!important}
        .rq-tag{border-color:var(--line)!important;color:var(--muted)!important;border-radius:999px}
        .rq > i{display:none!important}
        .del,.mdel{border:0!important;background:var(--soft)!important;color:var(--acc)!important;border-radius:50%!important}
        .del:hover,.mdel:hover{background:var(--acc)!important;color:#fff!important}
        .mt.item{border:0!important;background:var(--card)!important;border-radius:18px;overflow:hidden;box-shadow:\(loopy ? "0 5px 0 #ffadc7" : "0 1px 3px rgba(0,0,0,.1)")}
        .mt-bar{background:var(--soft)!important;color:var(--acc)!important;font-family:var(--font)!important;font-size:21px!important;padding:6px 8px 6px 16px!important}
        .mt-bar b{font-size:23px!important;letter-spacing:0!important;padding-top:0!important}
        .mt-bar i{background:none!important}
        .mt-body{border-top:1px solid var(--line)!important}
        \(design.boardCss)
        </style>
        """
    }

    // MARK: 待办打勾
    // 待办板上点一条前面的小框就打勾，再点取消。记在 recap/todo-done.json（键：日期|小时|待办原文），
    // 工作台上报时带上，网页也显示勾；“件事等你办”只数没打勾的。
    static var todoDoneURL: URL { supportDir.appendingPathComponent("recap").appendingPathComponent("todo-done.json") }

    func readTodoDone() -> [String: String] {
        guard let data = try? Data(contentsOf: AppDelegate.todoDoneURL),
              let value = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return [:] }
        return (value["done"] as? [String: String]) ?? [:]
    }

    // 自己加的待办：存在 recap/todo-manual.json，按日期分，工作台上报时一起带上。
    static var todoManualURL: URL { supportDir.appendingPathComponent("recap").appendingPathComponent("todo-manual.json") }

    func readTodoManual() -> [[String: String]] {
        guard let data = try? Data(contentsOf: AppDelegate.todoManualURL),
              let value = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return [] }
        return (value["items"] as? [[String: String]]) ?? []
    }

    func todayLocal() -> String {
        let formatter = DateFormatter()
        formatter.timeZone = TimeZone.current
        formatter.dateFormat = "yyyy-MM-dd"
        return formatter.string(from: Date())
    }

    func addTodoManual(_ text: String) {
        let what = String(text.trimmingCharacters(in: .whitespacesAndNewlines).prefix(200))
        guard !what.isEmpty else { return }
        var items = readTodoManual()
        let date = todayLocal()
        guard !items.contains(where: { $0["date"] == date && $0["what"] == what }) else { return }
        items.append(["date": date, "what": what, "added_at": ISO8601DateFormatter().string(from: Date())])
        if let data = try? JSONSerialization.data(withJSONObject: ["items": items], options: [.prettyPrinted, .sortedKeys]) {
            try? FileManager.default.createDirectory(at: AppDelegate.todoManualURL.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? data.write(to: AppDelegate.todoManualURL, options: .atomic)
            try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: AppDelegate.todoManualURL.path)
        }
    }

    func userContentController(_ userContentController: WKUserContentController, didReceive message: WKScriptMessage) {
        if message.name == "taskdeck", let body = message.body as? [String: Any] { handleDeckRequest(body); return }
        if message.name == "todo", let body = message.body as? [String: Any] {
            // 点了 ➕：板子要能接键盘，先把它变成当前窗口。
            // 回顾板 / 每日总结板展开或收起一块后，板子跟着变高变矮。
            if body["resize"] != nil { refitBoard(); return }
            if let key = body["meetingOpen"] as? String { if (body["open"] as? Bool) == true { meetingOpen.insert(key) } else { meetingOpen.remove(key) }; return }
            if let del = body["meetingDelete"] as? [String: Any], let date = del["date"] as? String, let from = del["from"] as? String, let title = del["title"] as? String {
                deleteMeeting(date: date, from: from, title: title); return
            }
            if let date = body["dailyOpen"] as? String { if (body["open"] as? Bool) == true { dailyOpenDates.insert(date) } else { dailyOpenDates.remove(date) }; return }
            if let del = body["dailyDelete"] as? [String: Any], let date = del["date"] as? String {
                deleteDaily(date: date, index: (del["index"] as? NSNumber)?.intValue, text: del["text"] as? String); return
            }
            if body["focus"] != nil { NSApp.activate(ignoringOtherApps: true); boardWindow?.makeKey(); return }
            if let text = body["add"] as? String { addTodoManual(text); pushTodoDone(); refresh(force: true); fillTodoBoard(animate: false) }
            return
        }
        guard message.name == "todo", let id = message.body as? String, !id.isEmpty else { return }
        var done = readTodoDone()
        if done[id] != nil { done.removeValue(forKey: id) } else { done[id] = ISO8601DateFormatter().string(from: Date()) }
        if let data = try? JSONSerialization.data(withJSONObject: ["done": done], options: [.prettyPrinted, .sortedKeys]) {
            try? FileManager.default.createDirectory(at: AppDelegate.todoDoneURL.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? data.write(to: AppDelegate.todoDoneURL, options: .atomic)
            try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: AppDelegate.todoDoneURL.path)
        }
        pushTodoDone()
        refresh(force: true)
    }

    func pushTodoDone() {
        let json = (try? JSONSerialization.data(withJSONObject: readTodoDone())).flatMap { String(data: $0, encoding: .utf8) } ?? "{}"
        let today = todayLocal()
        // 带上日期：过了零点，昨天自己加的那条不能算到今天（2026-11-20 工卡零点后显示 01）。
        let manual = readTodoManual().filter { $0["date"] == today }.compactMap { item in item["what"].map { ["date": today, "what": $0] } }
        let manualJSON = (try? JSONSerialization.data(withJSONObject: manual)).flatMap { String(data: $0, encoding: .utf8) } ?? "[]"
        deckView?.evaluateJavaScript("window.__todoDone = \(json); window.__todoManual = \(manualJSON); true", completionHandler: nil)
        fullView?.evaluateJavaScript("window.__todoDone = \(json); window.__todoManual = \(manualJSON); true", completionHandler: nil)
    }

    func todoBoardHTML(_ recap: [String: Any]?) -> String {
        var items: [String] = [], doneItems: [String] = []
        let doneMap = readTodoDone()
        let date = (recap?["date"] as? String) ?? ""
        for hour in todayHours(recap) {
            let label = (hour["from"] as? String) ?? ((hour["hour"] as? String).map { $0 + ":00" } ?? "")
            for todo in (hour["todos"] as? [[String: Any]]) ?? [] {
                guard let what = todo["what"] as? String, !what.isEmpty else { continue }
                let who = (todo["who"] as? String).flatMap { $0 == "未说明" ? nil : $0 } ?? ""
                let when = (todo["when"] as? String).flatMap { $0 == "未说明" ? nil : $0 } ?? ""
                let meta = [who, when, label + " 提到"].filter { !$0.isEmpty }.joined(separator: " · ")
                let id = date + "|" + ((hour["hour"] as? String) ?? "") + "|" + what
                let isDone = doneMap[id] != nil
                let idJSON = String(data: (try? JSONSerialization.data(withJSONObject: [id])) ?? Data("[\"\"]".utf8), encoding: .utf8) ?? "[\"\"]"
                let row = "<li class=\"item todo\(isDone ? " done" : "")\" data-id='\(boardEsc(idJSON).replacingOccurrences(of: "'", with: "&#39;"))'><i></i><span>\(boardEsc(what))</span><em>\(boardEsc(meta))</em></li>"
                if isDone { doneItems.append(row) } else { items.append(row) }
            }
        }
        let today = date.isEmpty ? todayLocal() : date
        for item in readTodoManual() where item["date"] == today {
            guard let what = item["what"], !what.isEmpty else { continue }
            let id = today + "|manual|" + what
            let isDone = doneMap[id] != nil
            let idJSON = String(data: (try? JSONSerialization.data(withJSONObject: [id])) ?? Data("[\"\"]".utf8), encoding: .utf8) ?? "[\"\"]"
            let row = "<li class=\"item todo\(isDone ? " done" : "")\" data-id='\(boardEsc(idJSON).replacingOccurrences(of: "'", with: "&#39;"))'><i></i><span>\(boardEsc(what))</span><em>自己加的</em></li>"
            if isDone { doneItems.append(row) } else { items.append(row) }
        }
        let all = items + doneItems
        let list = all.isEmpty ? "<p class=\"none tnone\">今天还没有待办。<br>点右下角 ＋ 自己加一条。</p>" : "<ol class=\"list\">\(all.joined())</ol>"
        // 右下角 ➕：点了在下面出一行输入框，打完回车就加进来；Esc 收起。
        let add = "<div class=\"addrow\" hidden><input id=\"addin\" maxlength=\"200\" placeholder=\"写一条待办，回车保存\"></div><button class=\"addbtn\" aria-label=\"加一条待办\">＋</button>"
        return boardPage(code: "TODO", title: "今日待办", count: items.count, body: list + add)
    }

    // 回顾板：新的小时在上；有内容的写时段、录了多久、总结、纪要；没内容的小时一行灰字。待办不在这里重复（在待办板）。
    // 回顾板：内容的写法（一句话说事、信息量、安静的一小时），样子用我们自己的指挥所语言：
    // 每小时一块面板，左上一个橙底斜切的钟点牌，旁边英文代号 + 中文状态，右边录了几分钟；中间一句大字；
    // 底下三格信息量刻度 + 重点条数。安静的小时缩成一条虚线细条。点有重点的那块展开重点；待办不在这里重复。
    var recapBoardStyle: String {
        """
        <style>
        .list.rc-list{position:relative;padding:12px 14px 28px 92px;display:flex;flex-direction:column;gap:12px}
        .list.rc-list::before{content:"";position:absolute;left:72px;top:0;bottom:0;width:2px;background:linear-gradient(180deg,#ff7a1a,rgba(255,122,26,.25))}
        .tl{position:absolute;left:-92px;top:8px;width:92px;height:30px;font-family:"DIN Condensed","Avenir Next Condensed",sans-serif;font-weight:700;color:#ff7a1a;font-variant-numeric:tabular-nums}
        .tl b{position:absolute;left:6px;top:0;font-size:32px;line-height:1;letter-spacing:.02em}
        .tl small{position:absolute;left:8px;top:30px;font-size:18px;color:rgba(255,122,26,.6);letter-spacing:.06em}
        .tl i{position:absolute;left:73px;top:10px;width:12px;height:12px;margin-left:-6px;background:#ff7a1a;transform:rotate(45deg);box-shadow:0 0 8px rgba(255,122,26,.8)}
        .tl::after{content:"";position:absolute;left:79px;top:15px;width:13px;height:2px;background:#ff7a1a}
        .rq .tl{top:2px;color:rgba(244,239,230,.4)}
        .rq .tl b{font-size:24px}
        .rq .tl small{display:none}
        .rq .tl i{top:7px;width:10px;height:10px;margin-left:-5px;background:#000;border:2px solid rgba(244,239,230,.4);box-shadow:none;box-sizing:border-box}
        .rq .tl::after{top:11px;background:rgba(244,239,230,.3)}
        .rc{position:relative;border:1px solid rgba(255,122,26,.35);border-left:4px solid #ff7a1a;background:rgba(255,122,26,.05);padding:10px 14px 12px 14px}
        .rc::after{content:"";position:absolute;right:-1px;top:-1px;width:14px;height:14px;border-top:2px solid #ff7a1a;border-right:2px solid #ff7a1a}
        .rc-head{display:flex;align-items:center;gap:10px;font-family:"DIN Condensed","Avenir Next Condensed",sans-serif;font-weight:700;letter-spacing:.12em}
        .rc-tag{background:#ff7a1a;color:#000;font-size:24px;padding:3px 14px 1px 10px;clip-path:polygon(0 0,100% 0,calc(100% - 9px) 100%,0 100%);font-variant-numeric:tabular-nums}
        .rc-code{font-size:18px;color:#ff7a1a}
        .rc-min{margin-left:auto;font-size:18px;color:rgba(244,239,230,.55)}
        .rc-sum{margin:10px 0 0;font-size:26px;line-height:1.45;color:#f4efe6}
        .rc-meta{display:flex;align-items:center;gap:12px;margin-top:10px;font-size:18px;color:rgba(244,239,230,.55)}
        .rc-bars{display:flex;gap:3px}
        .rc-bars i{width:16px;height:9px;border:1px solid #ff7a1a;transform:skewX(-20deg)}
        .rc-bars i.on{background:#ff7a1a}
        .rc-pts{margin-left:auto;color:#ff7a1a;font-family:"DIN Condensed","Avenir Next Condensed",sans-serif;font-weight:700;letter-spacing:.1em}
        .rc-pts b{display:inline-block;transition:transform .2s}
        .rc.open .rc-pts b{transform:rotate(90deg)}
        .rc ul{display:none;margin:10px 0 0;padding:10px 0 0 22px;border-top:1px dashed rgba(255,122,26,.35);font-size:21px;line-height:1.45;color:rgba(244,239,230,.85)}
        .rc.open ul{display:block}
        .rc.can{cursor:pointer}
        .rc,.rq{overflow:visible}
        .rq{position:relative;display:flex;align-items:center;gap:10px;border:1px dashed rgba(244,239,230,.25);padding:6px 10px;font-family:"DIN Condensed","Avenir Next Condensed",sans-serif;font-size:18px;letter-spacing:.1em;color:rgba(244,239,230,.45)}
        .rq-tag{border:1px solid rgba(244,239,230,.35);padding:1px 8px;color:rgba(244,239,230,.6);font-size:20px;font-variant-numeric:tabular-nums}
        .rq i{margin-left:auto;width:60px;align-self:stretch;background:repeating-linear-gradient(-45deg,rgba(244,239,230,.18) 0 5px,transparent 5px 10px)}
        </style>
        <script>document.addEventListener('click',function(e){var n=e.target.closest('.rc.can');if(!n)return;n.classList.toggle('open');try{webkit.messageHandlers.todo.postMessage({resize:1})}catch(x){}})</script>
        """
    }

    // 每日总结的删除键：每天一块右上角一个、展开后每条重点后面一个；涉及隐私，是真删。
    // 点一下直接删，不弹确认（和工卡别的按钮一样）。点删除键不会顺带展开/收起那一天。
    // 每日总结板上哪几天是展开的：删一条后板子重画，展开的那天保持展开，方便接着删。
    var dailyOpenDates = Set<String>()
    var dailyDeleteStyle: String {
        """
        <style>
        .del{flex:none;width:30px;height:30px;padding:0;border:1px solid rgba(255,122,26,.6);background:#000;color:#ff7a1a;font:700 18px/28px sans-serif;cursor:pointer;margin-left:10px}
        .del:hover{background:#ff7a1a;color:#000}
        .rq .del{margin-left:8px}
        .rc ul li{display:flex;align-items:flex-start;gap:8px}
        .rc ul li span{flex:1}
        .del.sm{width:24px;height:24px;font-size:14px;line-height:22px;margin-top:3px}
        .rc-head .rc-code,.rc-head .rc-min{white-space:nowrap}
        .rc-head .rc-code{overflow:hidden;text-overflow:ellipsis;min-width:0}
        .rc-head .rc-min{letter-spacing:.04em}
        </style>
        <script>document.addEventListener('click',function(e){var b=e.target.closest('.del');if(!b)return;e.stopPropagation();e.preventDefault();
        var m={date:b.dataset.date};if(b.dataset.index!=null){m.index=Number(b.dataset.index);try{m.text=JSON.parse(b.dataset.text)[0]}catch(x){return}}
        var li=b.closest('li');if(li)li.style.opacity='.3';try{webkit.messageHandlers.todo.postMessage({dailyDelete:m})}catch(x){}},true)
        document.addEventListener('click',function(e){var n=e.target.closest('.rc.can[data-date]');if(!n)return;try{webkit.messageHandlers.todo.postMessage({dailyOpen:n.dataset.date,open:n.classList.contains('open')})}catch(x){}})</script>
        """
    }

    func readJSON(_ url: URL) -> [String: Any]? { (try? Data(contentsOf: url)).flatMap { try? JSONSerialization.jsonObject(with: $0) as? [String: Any] } }
    func writeJSON(_ value: [String: Any], _ url: URL) {
        guard let data = try? JSONSerialization.data(withJSONObject: value, options: [.prettyPrinted, .sortedKeys]) else { return }
        try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try? data.write(to: url, options: .atomic)
        try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
    }

    // 删完以后让工卡和网页马上跟上。自己扫描的电脑：手里那份数据的 recap 按文件重新算一遍；
    // 接现成状态文件（status_file）的电脑：按 patch 改那份文件里的 recap。然后重画，开着的板子原地刷新。
    func recapChanged(board kind: String, patch: ([String: Any]) -> [String: Any]) {
        if let path = config.statusFile {
            let statusURL = URL(fileURLWithPath: expand(path))
            if var status = readJSON(statusURL), let recap = status["recap"] as? [String: Any] { status["recap"] = patch(recap); writeJSON(status, statusURL) }
        } else if var snap = (try? JSONSerialization.jsonObject(with: Data(cachedScan.utf8))) as? [String: Any] {
            snap["recap"] = Recap.board(recapOptions())
            if let text = (try? JSONSerialization.data(withJSONObject: snap)).flatMap({ String(data: $0, encoding: .utf8) }) { cachedScan = text }
        }
        refresh(force: true)
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.6) { [weak self] in
            guard let self, self.boardKind == kind else { return }
            self.fillBoard(animate: false)
        }
    }

    // 真删（文件怎么改见 Recap.deleteDay）：整天删掉时每日总结清空、只留“已删”记号，这一天的每小时回顾也一起删，之后不再生成；
    // 删一条时从文件里去掉那一条，之后也不再重写这一天。卡上马上消失。
    func deleteDaily(date: String, index: Int?, text: String?) {
        guard Recap.deleteDay(out: supportDir.appendingPathComponent("recap"), date: date, index: index, text: text) else { return }
        recapChanged(board: "daily") { recap in
            var recap = recap
            if let days = recap["days"] as? [[String: Any]] {
                if let i = index {
                    recap["days"] = days.map { day -> [String: Any] in
                        guard (day["date"] as? String) == date, var notes = day["notes"] as? [String], i < notes.count, notes[i] == text else { return day }
                        notes.remove(at: i); var copy = day; copy["notes"] = notes; return copy
                    }
                } else { recap["days"] = days.filter { ($0["date"] as? String) != date } }
            }
            // 整天删掉、而且删的是板上那一天（今天）时，板上的每小时回顾也清空。
            if index == nil, (recap["date"] as? String) == date { recap["hours"] = [[String: Any]]() }
            return recap
        }
    }

    // 每日总结板：样子和回顾板一样，
    // 只是按天：新的一天在上，左边时间线写日期和星期；点一天展开当天重点。数据是 recap.days（每天 23:00 写）。
    func dailyBoardHTML(_ recap: [String: Any]?) -> String {
        let days = ((recap?["days"] as? [[String: Any]]) ?? []).filter { ($0["date"] as? String)?.count == 10 && ($0["status"] as? String) != "deleted" }
            .sorted { (($0["date"] as? String) ?? "") > (($1["date"] as? String) ?? "") }
        let weekday = ["周日", "周一", "周二", "周三", "周四", "周五", "周六"]
        let parser = DateFormatter(); parser.dateFormat = "yyyy-MM-dd"; parser.timeZone = TimeZone.current
        var cal = Calendar(identifier: .gregorian); cal.timeZone = TimeZone.current
        var done = 0
        // 点开时每天都是收起的；最近两天直接写“今日总结 / 昨日总结”，一眼看出是哪天的。
        let today = todayLocal()
        let yesterday = cal.date(byAdding: .day, value: -1, to: parser.date(from: today) ?? Date()).map { parser.string(from: $0) } ?? ""
        let items = days.map { day -> String in
            let date = (day["date"] as? String) ?? ""
            let md = date.split(separator: "-").dropFirst().map { String(Int($0) ?? 0) }.joined(separator: "/")
            let wd = parser.date(from: date).map { weekday[cal.component(.weekday, from: $0) - 1] } ?? ""
            let tl = "<div class=\"tl\"><b>\(boardEsc(md))</b><small>\(wd)</small><i></i></div>"
            let delDay = "<button class=\"del\" data-date=\"\(boardEsc(date))\" aria-label=\"删掉这一天的总结\">✕</button>"
            let status = (day["status"] as? String) ?? ""
            let summary = (day["summary"] as? String) ?? ""
            if status != "ok" || summary.isEmpty {
                return "<li class=\"item rq\">\(tl)<span>NO DATA · 这天没有可总结的录音</span><i></i>\(delDay)</li>"
            }
            done += 1
            let notes = ((day["notes"] as? [Any]) ?? []).compactMap { $0 as? String }.filter { !$0.isEmpty }
            let hours = ((day["hours"] as? [Any]) ?? (day["hours_used"] as? [Any]) ?? []).count
            let list = notes.isEmpty ? "" : "<ul>" + notes.enumerated().map { pair -> String in
                let textJSON = String(data: (try? JSONSerialization.data(withJSONObject: [pair.element])) ?? Data("[\"\"]".utf8), encoding: .utf8) ?? "[\"\"]"
                return "<li><span>\(boardEsc(pair.element))</span><button class=\"del sm\" data-date=\"\(boardEsc(date))\" data-index=\"\(pair.offset)\" data-text='\(boardEsc(textJSON).replacingOccurrences(of: "'", with: "&#39;"))' aria-label=\"删掉这一条\">✕</button></li>"
            }.joined() + "</ul>"
            return "<li class=\"item rc\(notes.isEmpty ? "" : " can")\(!notes.isEmpty && dailyOpenDates.contains(date) ? " open" : "")\" data-date=\"\(boardEsc(date))\">\(tl)<div class=\"rc-head\"><span class=\"rc-code\">\(date == today ? "TODAY · 今日总结" : date == yesterday ? "YESTERDAY · 昨日总结" : "DAILY · 每日总结")</span><span class=\"rc-min\">\(hours) 小时有录音</span>\(delDay)</div>"
                + "<p class=\"rc-sum\">\(boardEsc(summary))</p>"
                + (notes.isEmpty ? "" : "<div class=\"rc-meta\"><span class=\"rc-pts\">重点 \(String(format: "%02d", notes.count)) <b>▸</b></span></div>") + "\(list)</li>"
        }
        let body = days.isEmpty ? "<p class=\"none\">还没有每日总结。每天 23:00 用当天的每小时回顾写一份。</p>" : recapBoardStyle + dailyDeleteStyle + "<ol class=\"list rc-list\">\(items.joined())</ol>"
        return boardPage(code: "DAILY", title: "每日总结", count: done, body: body)
    }

    // MARK: 会议纪要（底下单独一格，排在随手记后面；有了就加进来，写清楚时间，可以删）
    // 直接读 recap/<日期>/meetings.json（录音回顾每小时写），每天的都留着，新的在前。
    func readMeetings() -> [[String: Any]] { Recap.meetings(supportDir.appendingPathComponent("recap")) }

    func pushMeetingState() {
        deckView?.evaluateJavaScript("window.__meetingCount = \(readMeetings().count); window.__meetingPaint && window.__meetingPaint(); true", completionHandler: nil)
    }

    // 真删：从那天的 meetings.json 里去掉这一份，并记下“删改过”，之后不再用那几个小时重写；网页那份也跟着没有。
    func deleteMeeting(date: String, from: String, title: String) {
        guard Recap.deleteMeeting(out: supportDir.appendingPathComponent("recap"), date: date, from: from, title: title) else { return }
        recapChanged(board: "meeting") { recap in
            var recap = recap
            if let meetings = recap["meetings"] as? [[String: Any]] {
                recap["meetings"] = meetings.filter { !(($0["date"] as? String) == date && ($0["title"] as? String) == title && ($0["from"] as? String) == from) }
            }
            return recap
        }
    }

    // 一场会一块：橙底黑字的头写日期、星期、几点几分到几点几分，右边是删除键；点开看定下来的事、会后要做、没定的事和谈了什么。
    var meetingOpen = Set<String>()
    var meetingStyle: String {
        """
        <style>
        .list.mt-list{padding:14px 14px 28px!important;display:flex;flex-direction:column;gap:14px}
        .mt.item{border:2px solid #ff7a1a;padding:0;background:rgba(255,122,26,.08);cursor:pointer}
        .mt-bar{display:flex;align-items:center;gap:12px;background:#ff7a1a;color:#000;padding:4px 6px 4px 12px;font-family:"DIN Condensed","Avenir Next Condensed","PingFang SC",sans-serif;font-weight:700;font-size:23px;line-height:30px;white-space:nowrap;font-variant-numeric:tabular-nums}
        .mt-bar b{font-size:28px;letter-spacing:.02em;padding-top:3px}
        .mt-bar i{flex:1;height:12px;background:repeating-linear-gradient(-45deg,#000 0 6px,transparent 6px 12px);opacity:.7}
        .mdel{flex:none;width:30px;height:30px;padding:0;border:0;background:#000;color:#ff7a1a;font:700 18px/30px sans-serif;cursor:pointer}
        .mdel:hover{background:#fff;color:#000}
        .mt-in{padding:10px 14px 12px}
        .mt-title{margin:0;font-size:29px;line-height:1.35;font-weight:700;color:#fff}
        .mt-who{margin:6px 0 0;font-size:19px;color:rgba(244,239,230,.6)}
        .mt-sum{margin:8px 0 0;font-size:24px;line-height:1.45}
        .mt-meta{display:flex;align-items:center;margin-top:10px;font-size:18px;color:rgba(244,239,230,.55)}
        .mt-meta span{margin-left:auto;color:#ff7a1a;font-weight:700}
        .mt-meta b{display:inline-block;transition:transform .2s}
        .mt.open .mt-meta b{transform:rotate(90deg)}
        .mt-body{display:none;border-top:1px dashed rgba(255,122,26,.5);margin-top:12px;cursor:auto;-webkit-user-select:text;user-select:text}
        .mt.open .mt-body{display:block}
        .mt-body h4{margin:16px 0 4px;font-size:19px;letter-spacing:.06em;color:#ff7a1a}
        .mt-body h5{margin:10px 0 2px;font-size:22px;line-height:1.4;color:#fff}
        .mt-body ul{margin:2px 0 0;padding:0 0 0 22px;font-size:21px;line-height:1.45;color:rgba(244,239,230,.85)}
        .mt-body li{margin:3px 0}
        .mt-body small{display:block;font-size:18px;color:rgba(244,239,230,.55)}
        </style>
        <script>document.addEventListener('click',function(e){var n=e.target.closest('.mt');if(!n||e.target.closest('.mt-body'))return;
        var key=JSON.parse(n.dataset.key),post=function(m){try{webkit.messageHandlers.todo.postMessage(m)}catch(x){}};
        if(e.target.closest('.mdel')){n.style.opacity='.3';post({meetingDelete:{date:key[0],from:key[1],title:key[2]}});return}
        n.classList.toggle('open');post({meetingOpen:n.dataset.key,open:n.classList.contains('open')});post({resize:1})})</script>
        """
    }

    func meetingBoardHTML() -> String {
        func texts(_ value: Any?) -> [String] { ((value as? [Any]) ?? []).compactMap { $0 as? String }.filter { !$0.isEmpty } }
        func list(_ rows: [String]) -> String { "<ul>" + rows.map { "<li>\(boardEsc($0))</li>" }.joined() + "</ul>" }
        let weekday = ["周日", "周一", "周二", "周三", "周四", "周五", "周六"]
        let parser = DateFormatter(); parser.dateFormat = "yyyy-MM-dd"; parser.timeZone = TimeZone.current
        var cal = Calendar(identifier: .gregorian); cal.timeZone = TimeZone.current
        let items = readMeetings().map { meeting -> String in
            let title = (meeting["title"] as? String) ?? "", date = (meeting["date"] as? String) ?? ""
            let from = (meeting["from"] as? String) ?? "", to = (meeting["to"] as? String) ?? ""
            let people = texts(meeting["people"]), decisions = texts(meeting["decisions"]), open = texts(meeting["open"])
            let topics = (meeting["topics"] as? [[String: Any]]) ?? []
            let todos = ((meeting["todos"] as? [[String: Any]]) ?? []).filter { !(($0["what"] as? String) ?? "").isEmpty }
            var body = ""
            if !decisions.isEmpty { body += "<h4>定下来的事</h4>" + list(decisions) }
            if !todos.isEmpty {
                body += "<h4>会后要做</h4><ul>" + todos.map { todo in
                    let meta = [todo["who"] as? String, todo["when"] as? String].compactMap { $0 }.filter { !$0.isEmpty && $0 != "未说明" }.joined(separator: " · ")
                    return "<li>\(boardEsc((todo["what"] as? String) ?? ""))\(meta.isEmpty ? "" : "<small>\(boardEsc(meta))</small>")</li>"
                }.joined() + "</ul>"
            }
            if !open.isEmpty { body += "<h4>还没定的事</h4>" + list(open) }
            if !topics.isEmpty {
                body += "<h4>谈了什么</h4>" + topics.map { "<h5>\(boardEsc(($0["title"] as? String) ?? ""))</h5>" + list(texts($0["points"])) }.joined()
            }
            let counts = [topics.isEmpty ? "" : "议题 \(topics.count)", decisions.isEmpty ? "" : "定了 \(decisions.count)", todos.isEmpty ? "" : "要做 \(todos.count)"].filter { !$0.isEmpty }.joined(separator: " · ")
            let parts = date.split(separator: "-").map { Int($0) ?? 0 }
            let day = (parts.count == 3 ? "\(parts[1]) 月 \(parts[2]) 日 " : "") + (parser.date(from: date).map { weekday[cal.component(.weekday, from: $0) - 1] } ?? "")
            let key = String(data: (try? JSONSerialization.data(withJSONObject: [date, from, title], options: [.withoutEscapingSlashes])) ?? Data("[]".utf8), encoding: .utf8) ?? "[]"
            return "<li class=\"item mt\(meetingOpen.contains(key) ? " open" : "")\" data-key='\(boardEsc(key).replacingOccurrences(of: "'", with: "&#39;"))'>"
                + "<div class=\"mt-bar\"><span>\(day)</span><b>\(boardEsc(from))–\(boardEsc(to))</b><i></i><button class=\"mdel\" aria-label=\"删掉这份会议纪要\">✕</button></div>"
                + "<div class=\"mt-in\"><p class=\"mt-title\">\(boardEsc(title))</p>"
                + (people.count < 2 ? "" : "<p class=\"mt-who\">参加：\(boardEsc(people.joined(separator: "、")))</p>")
                + "<p class=\"mt-sum\">\(boardEsc((meeting["summary"] as? String) ?? ""))</p>"
                + (body.isEmpty ? "" : "<div class=\"mt-meta\">\(counts)<span>全文 <b>▸</b></span></div><div class=\"mt-body\">\(body)</div>") + "</div></li>"
        }
        let body = items.isEmpty ? "<p class=\"none\">还没有会议纪要。录音里有会议时，会自动写好放在这里。</p>" : meetingStyle + "<ol class=\"list mt-list\">\(items.joined())</ol>"
        return boardPage(code: "MEETING", title: "会议纪要", count: items.count, body: body)
    }

    func recapBoardHTML(_ recap: [String: Any]?) -> String {
        let hours = Array(todayHours(recap).reversed())
        var done = 0
        let items = hours.map { hour -> String in
            let from = boardEsc((hour["from"] as? String) ?? "")
            let status = (hour["status"] as? String) ?? ""
            let minutes = (hour["recorded_minutes"] as? NSNumber)?.intValue ?? 0
            let notes = ((hour["notes"] as? [Any]) ?? []).compactMap { $0 as? String }.filter { !$0.isEmpty }
            // 左边的时间线：大号钟点 + 竖线上的菱形节点 + 一根横线连到面板。
            let hh = String(from.prefix(2))
            let tl = "<div class=\"tl\"><b>\(hh)</b><small>:00</small><i></i></div>"
            if status == "pending" {
                return "<li class=\"item rq\">\(tl)<span>SYNC · 整理中，下个整点后出总结</span></li>"
            }
            if status != "ok" {
                return "<li class=\"item rq\">\(tl)<span>\(minutes > 0 ? "SILENT · 安静的一小时" : "NO REC · 没有录音")</span><i></i></li>"
            }
            done += 1
            let density = (hour["density"] as? String) ?? "适中"
            let level = density == "丰富" ? 3 : density == "适中" ? 2 : 1
            let bars = (1...3).map { $0 <= level ? "<i class=\"on\"></i>" : "<i></i>" }.joined()
            let list = notes.isEmpty ? "" : "<ul>" + notes.map { "<li>\(boardEsc($0))</li>" }.joined() + "</ul>"
            return "<li class=\"item rc\(notes.isEmpty ? "" : " can")\">\(tl)<div class=\"rc-head\"><span class=\"rc-code\">LOGGED · 已记录</span><span class=\"rc-min\">\(minutes) MIN</span></div>"
                + "<p class=\"rc-sum\">\(boardEsc((hour["summary"] as? String) ?? ""))</p>"
                + "<div class=\"rc-meta\"><span class=\"rc-bars\">\(bars)</span><span>信息\(boardEsc(density))</span>"
                + (notes.isEmpty ? "" : "<span class=\"rc-pts\">重点 \(String(format: "%02d", notes.count)) <b>▸</b></span>") + "</div>\(list)</li>"
        }
        let style = recapBoardStyle
        let body = hours.isEmpty ? "<p class=\"none\">\(boardEsc((recap?["problem"] as? String) ?? "今天还没有录音回顾。"))</p>" : style + "<ol class=\"list rc-list\">\(items.joined())</ol>"
        return boardPage(code: "RECAP", title: "今日回顾", count: done, body: body)
    }

    // 把窗口内容裁成工卡的外形（外轮廓减去挂孔），并把挂孔上的小视图和提示条摆到位。尺寸全部来自 deck-design.json，
    // 和网页里画的线是同一组数字，所以不会再出现“这一块和那一块没接上”。
    func applyShape() {
        guard let holder = holderView, let layer = holder.layer else { return }
        let total = holder.bounds.height, scale = deckScale
        let map: (CGFloat, CGFloat) -> CGPoint = { x, y in CGPoint(x: x * scale, y: total - y * scale) }
        let outline = Geometry.path(design.outline, scale: scale, map: map)
        let hole = Geometry.path(design.slot, scale: scale, map: map)
        let hasSlot = design.slot.count > 2
        // 孔永远是镂空的；钉子画在孔上面那个小视图里。
        let shapePath = hasSlot ? outline.subtracting(hole) : outline
        let shape = CAShapeLayer()
        shape.frame = holder.bounds
        shape.path = shapePath
        layer.mask = shape
        // 毛玻璃那一层不认上面的裁剪，要单独给它一张同样形状的遮罩图。设计文件另给了毛玻璃的范围时（Loopy 站在卡外面），只垫那一块。
        let frostBase = design.frostShape.isEmpty ? outline : Geometry.path(design.frostShape, scale: scale, map: map)
        let frostPath = hasSlot ? frostBase.subtracting(hole) : frostBase
        frost.maskImage = NSImage(size: holder.bounds.size, flipped: false) { _ in
            guard let context = NSGraphicsContext.current?.cgContext else { return false }
            context.addPath(frostPath); context.setFillColor(NSColor.black.cgColor); context.fillPath()
            return true
        }
        pinView.isHidden = !hasSlot
        if hasSlot {
            let slotBox = hole.boundingBoxOfPath
            pinView.frame = slotBox.insetBy(dx: -4, dy: -4)
            var shift = CGAffineTransform(translationX: -pinView.frame.minX, y: -pinView.frame.minY)
            pinView.slotPath = hole.copy(using: &shift)
            pinView.pinned = pinned
            pinView.needsDisplay = true
            // 提示条放在孔的正下方；孔太靠下放不开时放到孔的上方。左右不超出窗口。
            let labelWidth: CGFloat = 150
            let x = min(max(4, slotBox.midX - labelWidth / 2), holder.bounds.width - labelWidth - 4)
            let below = slotBox.minY - 26
            hintLabel.frame = NSRect(x: x, y: below >= 4 ? below : slotBox.maxY + 6, width: labelWidth, height: 20)
            maskNote = "design=\(design.name) slot=\(slotBox) pinned=\(pinned)"
        } else {
            maskNote = "design=\(design.name) 没有挂孔 pinned=\(pinned)"
        }
    }

    // 钉住 = 浮在所有窗口上面；没钉 = 贴在桌面上、被其他窗口盖住。
    func applyPin(animated: Bool) {
        deckWindow.level = pinned ? .floating : NSWindow.Level(rawValue: Int(CGWindowLevelForKey(.desktopIconWindow)) + 1)
        deckWindow.hasShadow = false
        deckWindow.isMovable = !pinned
        deckView?.locked = pinned
        pinView?.pinned = pinned
        pinView?.needsDisplay = true
        if animated {
            // 钉下去的一下：整张卡往下顿 3 个点再弹回。
            var frame = deckWindow.frame
            let origin = frame.origin
            frame.origin.y -= pinned ? 3 : -3
            deckWindow.setFrame(frame, display: true)
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.09) { [weak self] in
                guard let self else { return }
                var back = self.deckWindow.frame; back.origin = origin
                self.deckWindow.setFrame(back, display: true, animate: true)
            }
        }
        deckWindow.orderFrontRegardless()
    }

    func togglePin() {
        pinned.toggle()
        UserDefaults.standard.set(pinned, forKey: "deck.pinned")
        applyPin(animated: true)
        showHint(true)
    }

    func showHint(_ visible: Bool) {
        hintLabel.stringValue = pinned ? "已钉在最上层 · 点一下取下" : "点一下：钉在最上层"
        hintLabel.isHidden = !visible
    }

    // 自检用：启动时带环境变量 TASKDECK_SNAPSHOT=<png 路径>，就把横条画面存成图片，并在旁边写一份窗口位置说明。
    func selfCheck() {
        guard let path = ProcessInfo.processInfo.environment["TASKDECK_SNAPSHOT"] else { return }
        DispatchQueue.main.asyncAfter(deadline: .now() + 2.5) { [weak self] in
            guard let self else { return }
            self.deckView.takeSnapshot(with: nil) { image, _ in
                guard let tiff = image?.tiffRepresentation, let bitmap = NSBitmapImageRep(data: tiff), let png = bitmap.representation(using: .png, properties: [:]) else { return }
                try? png.write(to: URL(fileURLWithPath: path))
                let corner = bitmap.colorAt(x: 3, y: 3)?.alphaComponent ?? -1
                let note = "\(self.maskNote) cornerAlpha=\(corner) frame=\(self.deckWindow.frame) visible=\(self.deckWindow.isVisible) level=\(self.deckWindow.level.rawValue) onScreen=\(self.deckWindow.occlusionState.contains(.visible))\n"
                try? note.write(toFile: path + ".txt", atomically: true, encoding: .utf8)
            }
        }
    }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.3) { [weak self] in
            guard let self else { return }
            if self.renderJob != nil { self.renderLoaded(); return }
            self.push(to: webView, snapshot: self.currentSnapshot())
            self.lastPushed = self.currentSnapshot()
            self.pushRecordingState()
            self.pushDutyState()
            self.pushMemoState()
            self.pushMeetingState()
            self.pushTodoDone()
            self.refresh(force: true)   // 打勾记录到了以后重画一次，“件事等你办”马上按本机记录算
            DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { self.selfCheck() }
        }
    }

    func windowDidMove(_ notification: Notification) {
        guard renderJob == nil, (notification.object as? NSWindow) === deckWindow else { return }
        UserDefaults.standard.set(Double(deckWindow.frame.minX), forKey: "deck.x")
        UserDefaults.standard.set(Double(deckWindow.frame.maxY), forKey: "deck.top")
    }

    // MARK: 离屏出图
    // 不动桌面上那张真的工卡：另起一个看不见的窗口，把指定的外形设计和指定的状态画出来，存成一张图。
    // 图里把壁纸、毛玻璃、按外形裁剪都模拟出来（毛玻璃是近似的），网页层和挂孔上的螺栓用的是和真工卡同一份代码。

    func startRender() {
        guard let job = renderJob else { return }
        for problem in design.problems { print("design-problem: \(problem)") }
        deckScale = job.scale
        let size = NSSize(width: design.width * job.scale, height: design.height * job.scale)
        let window = NSWindow(contentRect: NSRect(origin: NSPoint(x: -8000, y: -8000), size: size), styleMask: [.borderless], backing: .buffered, defer: false)
        window.isOpaque = false
        window.backgroundColor = .clear
        window.hasShadow = false
        deckView = makeWebView(deck: true) as? DeckWebView
        deckView.pageZoom = deckZoom
        deckView.frame = NSRect(origin: .zero, size: size)
        window.contentView = deckView
        window.orderFrontRegardless()
        deckWindow = window
        DispatchQueue.main.asyncAfter(deadline: .now() + job.delay + 45) { print("render-timeout：网页一直没有画完"); exit(4) }
    }

    // 出图用的状态：以真实状态为底，把所有任务先归成正常，再按要看的情况改几处。
    func renderSnapshot() -> String {
        guard let job = renderJob else { return currentSnapshot() }
        var text = ""
        if let path = job.statusPath { text = (try? String(contentsOfFile: expand(path), encoding: .utf8)) ?? "" }
        if text.isEmpty { text = currentSnapshot() }
        guard let data = text.data(using: .utf8), var root = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else { return text }
        var projects = (root["projects"] as? [[String: Any]]) ?? []
        func eachTask(_ body: (inout [String: Any], Int) -> Void) {
            var number = 0
            for p in projects.indices {
                var tasks = (projects[p]["tasks"] as? [[String: Any]]) ?? []
                for t in tasks.indices { body(&tasks[t], number); number += 1 }
                projects[p]["tasks"] = tasks
            }
        }
        eachTask { task, _ in
            if (task["state"] as? String) != "unknown" { task["state"] = "ok" }
            task["paused"] = false
        }
        let iso = ISO8601DateFormatter()
        iso.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        let now = Date()
        var requests: [[String: Any]] = [], waiting: [[String: Any]] = []
        var badID = ""
        switch job.state {
        case "alert", "fixing":
            eachTask { task, index in
                // 修理中的任务和真实数据一样显示黄色“维修中”（2026-11-19）。
                if index == 8 { task["state"] = job.state == "fixing" ? "fixing" : "bad"; task["detail"] = "状态 failed（出图用的样例）"; badID = (task["id"] as? String) ?? "" }
            }
            if job.state == "fixing" {
                requests = [["id": "render-demo", "task_id": badID, "action": "fix", "action_name": "叫 Claude 来修", "requested_at": iso.string(from: now.addingTimeInterval(-140)), "status": "running", "message": ""]]
            }
        case "paused":
            eachTask { task, index in if index == 4 || index == 6 { task["state"] = "paused"; task["paused"] = true } }
        case "waiting":
            waiting = (1...2).map { ["id": "render-w\($0)", "kind": "decision", "task": "render", "title": "出图用的样例问题 \($0)", "detail": "", "options": [Any](), "status": "open"] }
        case "many":
            if !projects.isEmpty, var tasks = projects[0]["tasks"] as? [[String: Any]], let sample = tasks.first {
                for index in 0..<48 { var extra = sample; extra["id"] = "render-extra-\(index)"; extra["name"] = "样例任务 \(index)"; extra["state"] = "ok"; tasks.append(extra) }
                projects[0]["tasks"] = tasks
            }
        default: break
        }
        var counts: [String: Int] = ["total": 0, "ok": 0, "bad": 0, "unknown": 0, "paused": 0]
        eachTask { task, _ in
            counts["total", default: 0] += 1
            counts[(task["state"] as? String) ?? "unknown", default: 0] += 1
        }
        counts["waiting"] = waiting.count
        counts["unregistered"] = 0
        root["projects"] = projects
        root["counts"] = counts
        root["requests"] = requests
        root["waiting"] = waiting
        root["unregistered"] = [Any]()
        root["today"] = [Any]()
        // 首页总状态以 overall 为准；出图时状态是临时改出来的，去掉真实数据里的 overall，让网页按 counts 自己判断。
        root.removeValue(forKey: "overall")
        root["checked_at"] = iso.string(from: now.addingTimeInterval(-120))
        guard let out = try? JSONSerialization.data(withJSONObject: root), let result = String(data: out, encoding: .utf8) else { return text }
        return result
    }

    func renderLoaded() {
        guard let job = renderJob else { return }
        // 除了专门看刷新动画的那张，其余都不要开场动画挡着。
        if job.state != "boot" {
            deckView.evaluateJavaScript("var s=document.createElement('style');s.textContent='.boot{display:none!important}';document.documentElement.appendChild(s);true", completionHandler: nil)
        }
        push(to: deckView, snapshot: renderSnapshot())
        if job.recording { deckView.evaluateJavaScript("window.__deckRec && window.__deckRec(true, Date.now() - 754000); true", completionHandler: nil) }
        let dutyCall = job.duty == "off" ? "false, 0, 0, false" : (job.duty == "done" ? "false, 29700, 0, false" : "true, 11400, Date.now() - 2520000, false")
        deckView.evaluateJavaScript("window.__deckDuty && window.__deckDuty(\(dutyCall)); true", completionHandler: nil)
        DispatchQueue.main.asyncAfter(deadline: .now() + job.delay) { [weak self] in
            guard let self else { return }
            if job.state == "boot" {
                let freeze = "(function(){var b=document.getElementById('boot');if(!b)return;b.hidden=false;b.removeAttribute('data-done');b.style.transition='none';b.style.opacity='1';"
                    + "var m=document.getElementById('plug-main'),s=document.getElementById('plug-stage');if(m)m.setAttribute('data-step','2');if(s)s.setAttribute('data-step','2');"
                    + "var w=document.getElementById('plug-word'),e=document.getElementById('plug-en');if(w)w.textContent='锁定';if(e)e.textContent='LOCKED';"
                    + "if(window.__plugRate)window.__plugRate(64);if(window.__plugDraw)window.__plugDraw(2.2);})();true"
                self.deckView.evaluateJavaScript(freeze, completionHandler: nil)
            }
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.7) { self.renderFinish() }
        }
    }

    func renderFinish() {
        guard let job = renderJob else { return }
        deckView.evaluateJavaScript("window.__deckReport ? window.__deckReport() : '{\"errors\":[\"deck.js 没有运行\"]}'") { [weak self] value, _ in
            guard let self else { return }
            let report = (value as? String) ?? "{}"
            let configuration = WKSnapshotConfiguration()
            configuration.afterScreenUpdates = true
            self.deckView.takeSnapshot(with: configuration) { image, error in
                guard let image else { print("render-failed：网页层截不到图 \(error?.localizedDescription ?? "")"); exit(5) }
                let scale = job.scale, margin: CGFloat = 20
                let pixels = CGSize(width: (self.design.width + margin * 2) * scale, height: (self.design.height + margin * 2) * scale)
                guard let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: Int(pixels.width), pixelsHigh: Int(pixels.height), bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0),
                      let graphics = NSGraphicsContext(bitmapImageRep: rep) else { print("render-failed：建不出画布"); exit(5) }
                NSGraphicsContext.saveGraphicsState()
                NSGraphicsContext.current = graphics
                let context = graphics.cgContext
                let full = CGRect(origin: .zero, size: pixels)
                let wall = self.wallpaper(pixels: pixels, scale: scale)
                if let wall { context.draw(wall, in: full) }
                let map: (CGFloat, CGFloat) -> CGPoint = { x, y in CGPoint(x: (margin + x) * scale, y: pixels.height - (margin + y) * scale) }
                let outline = Geometry.path(self.design.outline, scale: scale, map: map)
                let hole = Geometry.path(self.design.slot, scale: scale, map: map)
                let hasSlot = self.design.slot.count > 2
                let shape = hasSlot ? outline.subtracting(hole) : outline
                let frostBase = self.design.frostShape.isEmpty ? outline : Geometry.path(self.design.frostShape, scale: scale, map: map)
                context.saveGState()
                context.addPath(hasSlot ? frostBase.subtracting(hole) : frostBase)
                context.clip()
                // 毛玻璃的近似：把壁纸模糊，再压一层颜色（真工卡上是系统的毛玻璃材质，颜色会略有出入）。
                if let wall {
                    let blurred = CIImage(cgImage: wall).clampedToExtent().applyingGaussianBlur(sigma: Double(16 * scale)).cropped(to: full)
                    if let soft = CIContext().createCGImage(blurred, from: full) { context.draw(soft, in: full) }
                }
                let tint = self.design.frostTint
                context.setFillColor(NSColor(calibratedRed: tint[0], green: tint[1], blue: tint[2], alpha: tint[3]).cgColor)
                context.fill(full)
                context.restoreGState()
                context.saveGState()
                context.addPath(shape)
                context.clip()
                image.draw(in: CGRect(x: margin * scale, y: margin * scale, width: self.design.width * scale, height: self.design.height * scale))
                context.restoreGState()
                if hasSlot { PinView.paint(context, slot: hole, pinned: job.pinned, hovering: job.hover) }
                NSGraphicsContext.restoreGraphicsState()
                guard let png = rep.representation(using: .png, properties: [:]) else { print("render-failed：存不成图片"); exit(5) }
                do { try png.write(to: URL(fileURLWithPath: expand(job.output))) } catch { print("render-failed：写不进 \(job.output) \(error.localizedDescription)"); exit(5) }
                print("rendered \(job.output) \(Int(pixels.width))x\(Int(pixels.height)) design=\"\(self.design.name)\" state=\(job.state) pinned=\(job.pinned)")
                print("report: \(report)")
                exit(0)
            }
        }
    }

    // 出图用的壁纸：默认画一块和这台电脑桌面相近的紫色渐变加一道橙粉色斜带；也可以用 --wallpaper 指定一张图。
    func wallpaper(pixels: CGSize, scale: CGFloat) -> CGImage? {
        guard let context = CGContext(data: nil, width: Int(pixels.width), height: Int(pixels.height), bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
        let space = CGColorSpaceCreateDeviceRGB()
        if let path = renderJob?.wallpaperPath, let picture = NSImage(contentsOfFile: expand(path)), let source = picture.cgImage(forProposedRect: nil, context: nil, hints: nil) {
            let fill = max(pixels.width / CGFloat(source.width), pixels.height / CGFloat(source.height))
            let size = CGSize(width: CGFloat(source.width) * fill, height: CGFloat(source.height) * fill)
            context.interpolationQuality = .high
            context.draw(source, in: CGRect(x: (pixels.width - size.width) / 2, y: (pixels.height - size.height) / 2, width: size.width, height: size.height))
            return context.makeImage()
        }
        let base = [CGColor(red: 0.50, green: 0.33, blue: 0.84, alpha: 1), CGColor(red: 0.60, green: 0.36, blue: 0.80, alpha: 1), CGColor(red: 0.34, green: 0.38, blue: 0.86, alpha: 1)] as CFArray
        if let gradient = CGGradient(colorsSpace: space, colors: base, locations: [0, 0.45, 1]) {
            context.drawLinearGradient(gradient, start: CGPoint(x: 0, y: pixels.height), end: CGPoint(x: pixels.width, y: 0), options: [.drawsBeforeStartLocation, .drawsAfterEndLocation])
        }
        let band = [CGColor(red: 0.98, green: 0.52, blue: 0.36, alpha: 0), CGColor(red: 0.98, green: 0.52, blue: 0.36, alpha: 0.92), CGColor(red: 0.93, green: 0.40, blue: 0.62, alpha: 0.85), CGColor(red: 0.93, green: 0.40, blue: 0.62, alpha: 0)] as CFArray
        if let gradient = CGGradient(colorsSpace: space, colors: band, locations: [0, 0.35, 0.7, 1]) {
            context.saveGState()
            context.translateBy(x: pixels.width * 0.5, y: pixels.height * 0.72)
            context.rotate(by: -0.42)
            context.clip(to: CGRect(x: -pixels.width * 1.5, y: -pixels.height * 0.11, width: pixels.width * 3, height: pixels.height * 0.22))
            context.drawLinearGradient(gradient, start: CGPoint(x: 0, y: pixels.height * 0.11), end: CGPoint(x: 0, y: -pixels.height * 0.11), options: [])
            context.restoreGState()
        }
        return context.makeImage()
    }

    // MARK: 动作

    @objc func openFull() {
        if let text = config.fullPageUrl, let url = URL(string: text) { NSWorkspace.shared.open(url); return }
        if fullWindow == nil {
            let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 1100, height: 820), styleMask: [.titled, .closable, .resizable, .miniaturizable], backing: .buffered, defer: false)
            window.title = "自动任务工作台"
            window.isReleasedWhenClosed = false
            window.backgroundColor = design.layer == "soft" ? .white : .black
            window.center()
            fullView = makeWebView(deck: false)
            window.contentView = fullView
            fullWindow = window
        }
        NSApp.activate(ignoringOtherApps: true)
        fullWindow?.makeKeyAndOrderFront(nil)
    }

    // 把完整页面滚到第一件还在等的事，展开它所在的项目，闪一下。页面刚打开时内容还没画完、位置会变，所以隔半秒再对一次，连续对准几次才停。
    func showWaiting(tries: Int, settled: Int = 0) {
        fullView?.evaluateJavaScript("(function(){var all=Array.prototype.slice.call(document.querySelectorAll('article.item[data-wait-id][data-status=\"open\"], #waiting-open > *'));if(!all.length)return false;all.forEach(function(n){var p=n.closest('details');if(p&&!p.open)p.open=true});var e=all.filter(function(n){return n.getClientRects().length>0})[0];if(!e)return false;e.scrollIntoView({block:'center'});if(!e.classList.contains('flash')){e.classList.add('flash');setTimeout(function(){e.classList.remove('flash')},2400)}return true})()") { [weak self] value, _ in
            let found = (value as? Bool) == true
            if tries <= 1 || (found && settled >= 3) { return }
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) { self?.showWaiting(tries: tries - 1, settled: found ? settled + 1 : 0) }
        }
    }

    @objc func forceRefresh() { lastScan = .distantPast; scanWanted = true; checkMail(); refresh(force: true) }

    @objc func askName() {
        NSApp.activate(ignoringOtherApps: true)
        let alert = NSAlert()
        alert.messageText = "工卡上显示的名字"
        let field = NSTextField(frame: NSRect(x: 0, y: 0, width: 240, height: 24))
        field.stringValue = config.operatorName ?? NSFullUserName()
        alert.accessoryView = field
        alert.addButton(withTitle: "保存")
        alert.addButton(withTitle: "取消")
        if alert.runModal() == .alertFirstButtonReturn {
            config.operatorName = field.stringValue.trimmingCharacters(in: .whitespaces)
            config.save(); refresh(force: true)
        }
    }

    // 换 AI：重新打开设置框，填完后重载工卡（按钮上的“叫 X 来修”跟着变）。
    @objc func changeAI() {
        guard setup == nil else { setup?.window.makeKeyAndOrderFront(nil); return }
        setup = SetupController()
        let skinBefore = config.skin ?? DeckDesign.defaultSkin
        setup?.show(config: config) { [weak self] in
            guard let self else { return }
            self.config = Config.load(); self.setup = nil
            // 在设置框里换了皮肤：窗口的形状要跟着变，把工卡重开一次。
            if (self.config.skin ?? DeckDesign.defaultSkin) != skinBefore { self.relaunch(); return }
            self.deckView?.reload(); self.fullView?.reload()
            self.checkMail()
            self.scanWanted = true
            DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { self.refresh(force: true) }
        }
    }

    @objc func pickAvatar() {
        NSApp.activate(ignoringOtherApps: true)
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.jpeg, .png]
        panel.message = "选一张头像图片"
        if panel.runModal() == .OK, let url = panel.url {
            config.avatarPath = url.path
            config.save(); refresh(force: true)
        }
    }

    @objc func toggleLogin() {
        do {
            if SMAppService.mainApp.status == .enabled { try SMAppService.mainApp.unregister() } else { try SMAppService.mainApp.register() }
        } catch {
            let alert = NSAlert()
            alert.messageText = "没有设置成功"
            alert.informativeText = "可以到“系统设置 → 通用 → 登录项”里手动添加这个程序。\n\(error.localizedDescription)"
            alert.runModal()
        }
        rebuildMenu()
    }

    // 退出程序时先把正在录的这一段收好，文件才完整。
    func applicationWillTerminate(_ notification: Notification) {
        if recorder.isRecording { recorder.stop() }
        if memoView != nil { saveMemo() }   // 随手记开着时退出，先把字存好
    }

    // MARK: 打卡
    // 按钮：没上班时按是上班，上班中按是下班。上一段忘了按下班（开了 16 小时以上）时，先问那天几点走的。
    @objc func toggleDuty() {
        var store = Attendance.load()
        let now = Date()
        if let index = Attendance.staleIndex(store, now: now) {
            guard askForgottenEnd(&store, index: index, now: now) else { return }
        }
        let step = Attendance.toggle(&store, now: now)
        // 下班时自动把录音关掉。上班不会自动开录音。
        if step == "out", recorder.isRecording { recorder.stop() }
        if !Attendance.save(store) { NSApp.activate(ignoringOtherApps: true); notice("打卡记录没存上：记录文件读不懂，没有覆盖它。文件在 \(Attendance.fileURL.path)") }
        pushDutyState(); rebuildMenu()
    }

    // 返回 false 是他点了取消，这次什么都不记。
    func askForgottenEnd(_ store: inout Attendance.Store, index: Int, now: Date) -> Bool {
        let segment = store.segments[index]
        let parts = segment.date.split(separator: "-")
        let dayText = parts.count == 3 ? "\(Int(parts[1]) ?? 0)月\(Int(parts[2]) ?? 0)日" : segment.date
        while true {
            NSApp.activate(ignoringOtherApps: true)
            let alert = NSAlert()
            alert.messageText = "\(dayText) 没有按下班"
            alert.informativeText = "那天 \(Attendance.clock(segment.start)) 上的班。几点走的？写成 18:30 这样。"
            let field = NSTextField(frame: NSRect(x: 0, y: 0, width: 120, height: 24))
            field.placeholderString = "18:30"
            alert.accessoryView = field
            alert.addButton(withTitle: "记下，现在上班")
            alert.addButton(withTitle: "不记得了")
            alert.addButton(withTitle: "取消")
            alert.window.initialFirstResponder = field
            switch alert.runModal() {
            case .alertFirstButtonReturn:
                if Attendance.closeStale(&store, index: index, text: field.stringValue, now: now) { return true }
                notice("时间看不懂。写成 18:30 这样，而且不能晚于现在。")
            case .alertSecondButtonReturn:
                return Attendance.closeStale(&store, index: index, text: nil, now: now)
            default: return false
            }
        }
    }

    @objc func editDuty() {
        var store = Attendance.load()
        let now = Date(), key = Attendance.day(now)
        NSApp.activate(ignoringOtherApps: true)
        let alert = NSAlert()
        alert.messageText = "今天的打卡时间"
        alert.informativeText = "每行一段，写成 09:02-12:10。还在上班的最后一段只写 13:05-。全部删掉就是今天没打卡。"
        let scroll = NSScrollView(frame: NSRect(x: 0, y: 0, width: 240, height: 110))
        let text = NSTextView(frame: scroll.bounds)
        text.font = NSFont.monospacedDigitSystemFont(ofSize: 14, weight: .regular)
        text.string = Attendance.editText(store, day: key)
        text.isRichText = false
        scroll.documentView = text; scroll.hasVerticalScroller = true; scroll.borderType = .bezelBorder
        alert.accessoryView = scroll
        alert.addButton(withTitle: "保存")
        alert.addButton(withTitle: "取消")
        alert.window.initialFirstResponder = text
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        if let problem = Attendance.applyEdit(&store, day: key, text: text.string, now: now) { notice(problem + "\n没有改动。"); return }
        if !Attendance.save(store) { notice("没存上：记录文件读不懂，没有覆盖它。") }
        pushDutyState(); rebuildMenu()
    }

    func pushDutyState() {
        let now = Date(), state = Attendance.today(Attendance.load(), now: now)
        let since = state.since.map { String(Int($0.timeIntervalSince1970 * 1000)) } ?? "0"
        deckView?.evaluateJavaScript("window.__deckDuty && window.__deckDuty(\(state.since != nil), \(state.closed), \(since), \(state.missing)); true", completionHandler: nil)
    }

    // MARK: 录音
    @objc func toggleRecording() {
        if recorder.isRecording { recorder.stop(); return }
        recorder.start { [weak self] problem in
            if let problem { NSApp.activate(ignoringOtherApps: true); self?.notice(problem) }
        }
    }

    // 录音状态变了：告诉网页层换样子，菜单换字；是意外中断的话弹一句说明。
    func recordingChanged(_ reason: String?) {
        pushRecordingState()
        rebuildMenu()
        if let reason { NSApp.activate(ignoringOtherApps: true); notice(reason) }
    }

    func pushRecordingState() {
        let since = recorder.startedAt.map { String(Int($0.timeIntervalSince1970 * 1000)) } ?? "0"
        deckView?.evaluateJavaScript("window.__deckRec && window.__deckRec(\(recorder.isRecording ? "true" : "false"), \(since)); true", completionHandler: nil)
    }

    @objc func openRecordings() {
        try? FileManager.default.createDirectory(at: Recorder.folder, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        NSWorkspace.shared.open(Recorder.folder)
    }

    // MARK: 密码本
    var noteWindow: NSWindow?
    var noteText: NSTextView?
    var notePassword: String?
    var noteSaveTimer: Timer?

    // 弹一个只有密码框的对话框。confirm 为 true 时要输两遍（第一次设密码）。返回 nil 表示取消。
    func askPassword(title: String, detail: String, confirm: Bool) -> String? {
        NSApp.activate(ignoringOtherApps: true)
        while true {
            let alert = NSAlert()
            alert.messageText = title
            alert.informativeText = detail
            let first = NSSecureTextField(frame: NSRect(x: 0, y: confirm ? 30 : 0, width: 260, height: 24))
            first.placeholderString = "密码"
            let second = NSSecureTextField(frame: NSRect(x: 0, y: 0, width: 260, height: 24))
            second.placeholderString = "再输一遍"
            let box = NSView(frame: NSRect(x: 0, y: 0, width: 260, height: confirm ? 54 : 24))
            box.addSubview(first)
            if confirm { box.addSubview(second); first.nextKeyView = second }
            alert.accessoryView = box
            alert.addButton(withTitle: confirm ? "设好了" : "打开")
            alert.addButton(withTitle: "取消")
            alert.window.initialFirstResponder = first
            if alert.runModal() != .alertFirstButtonReturn { return nil }
            let value = first.stringValue
            if value.count < 4 { notice("密码至少 4 位"); continue }
            if confirm && value != second.stringValue { notice("两次输入的不一样，再来一次"); continue }
            return value
        }
    }

    func notice(_ text: String) {
        let alert = NSAlert()
        alert.messageText = text
        alert.runModal()
    }

    // 现在是随手记：伸出板子（见“随手记”一节）。下面那个独立窗口的老写法留着不用。
    @objc func openNotebook() { toggleBoard("memo") }

    func openNotebookWindow() {
        if let window = noteWindow { NSApp.activate(ignoringOtherApps: true); window.makeKeyAndOrderFront(nil); return }
        let url = Notebook.fileURL
        var text = ""
        if FileManager.default.fileExists(atPath: url.path) {
            guard let password = askPassword(title: "输入密码，打开密码本", detail: "", confirm: false) else { return }
            guard let opened = Notebook.open(password: password, from: url) else { notice("密码不对，没有打开"); return }
            notePassword = password; text = opened
        } else {
            guard let password = askPassword(title: "第一次用：给密码本设一个密码", detail: "以后每次打开都要输它。忘了这个密码就再也打不开里面的内容，没有找回的办法。", confirm: true) else { return }
            notePassword = password
        }
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 520, height: 560), styleMask: [.titled, .closable, .resizable, .miniaturizable], backing: .buffered, defer: false)
        window.title = "密码本（关掉窗口就自动保存并上锁）"
        window.isReleasedWhenClosed = false
        window.delegate = self
        window.center()
        let scroll = NSTextView.scrollableTextView()
        scroll.frame = window.contentView!.bounds
        scroll.autoresizingMask = [.width, .height]
        let view = scroll.documentView as! NSTextView
        view.isRichText = false
        view.font = NSFont.monospacedSystemFont(ofSize: 14, weight: .regular)
        view.textContainerInset = NSSize(width: 12, height: 12)
        view.isAutomaticQuoteSubstitutionEnabled = false
        view.isAutomaticDashSubstitutionEnabled = false
        view.isAutomaticTextReplacementEnabled = false
        view.string = text
        view.delegate = self
        window.contentView = scroll
        noteWindow = window; noteText = view
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
        window.makeFirstResponder(view)
    }

    func saveNotebook() {
        if memoView != nil { saveMemo(); return }
        guard let password = notePassword, let view = noteText else { return }
        if !Notebook.save(text: view.string, password: password, to: Notebook.fileURL) { notice("密码本没有保存成功。先别关窗口，把内容复制出来。") }
    }

    func textDidChange(_ notification: Notification) {
        noteSaveTimer?.invalidate()
        noteSaveTimer = Timer.scheduledTimer(withTimeInterval: 1.5, repeats: false) { [weak self] _ in self?.saveNotebook() }
    }

    func windowWillClose(_ notification: Notification) {
        guard (notification.object as? NSWindow) === noteWindow else { return }
        noteSaveTimer?.invalidate()
        saveNotebook()
        noteText?.string = ""
        notePassword = nil; noteText = nil; noteWindow = nil
    }

    @objc func quit() { NSApp.terminate(nil) }

    // 皮肤清单：右键菜单的“换皮肤”一栏用它。
    func makeSkinMenu() -> (menu: NSMenu, current: (id: String, name: String, note: String)) {
        let current = DeckDesign.allSkins().first { $0.id == (config.skin ?? DeckDesign.defaultSkin) } ?? DeckDesign.skins[0]
        let skinMenu = NSMenu()
        for skin in DeckDesign.allSkins() {
            let item = NSMenuItem(title: "\(skin.name)　\(skin.note)", action: #selector(pickSkin(_:)), keyEquivalent: "")
            item.representedObject = skin.id; item.target = self
            item.state = skin.id == current.id ? .on : .off
            skinMenu.addItem(item)
        }
        skinMenu.addItem(.separator())
        let make = NSMenuItem(title: "让 \(AI.engine(config.aiEngine)?.name ?? "AI") 帮我做一个自己的皮肤…", action: #selector(makeSkin), keyEquivalent: "")
        make.target = self; skinMenu.addItem(make)
        let folder = NSMenuItem(title: "打开自己做的皮肤的文件夹", action: #selector(openSkinsFolder), keyEquivalent: "")
        folder.target = self; skinMenu.addItem(folder)
        return (skinMenu, current)
    }
    // 换皮肤：记下选的皮肤，然后把工卡重开一次（窗口的大小、形状、毛玻璃都跟着皮肤变）。正在录音时先问一句，因为重开会停下录音。
    @objc func pickSkin(_ sender: NSMenuItem) {
        guard let id = sender.representedObject as? String, id != (config.skin ?? DeckDesign.defaultSkin) else { return }
        if recorder.isRecording {
            let alert = NSAlert()
            alert.messageText = "正在录音"
            alert.informativeText = "换皮肤要把工卡重开一次，录音会先停下并存好。换完后要接着录，再点一次“录音”。"
            alert.addButton(withTitle: "停下录音并换皮肤"); alert.addButton(withTitle: "先不换")
            NSApp.activate(ignoringOtherApps: true)
            guard alert.runModal() == .alertFirstButtonReturn else { return }
        }
        config = Config.load(); config.skin = id; config.save()
        relaunch()
    }

    // 让 AI 做皮肤：在选好的 AI 里开一个写好内容的新对话（和“去 AI 回信”同一条路）。AI 先问你想要什么样子，再写皮肤文件、出图给你看。
    @objc func makeSkin() { SkinMaker.open(engineId: config.aiEngine ?? "claude") }
    @objc func openSkinsFolder() {
        try? FileManager.default.createDirectory(at: DeckDesign.userSkinsDir, withIntermediateDirectories: true)
        NSWorkspace.shared.open(DeckDesign.userSkinsDir)
    }

    func relaunch() {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/bin/sh")
        // 自检时用的环境变量（临时文件夹这些）要带给重开的那一个，否则它会去读真实的设置。“换皮肤自检”这一个不带，免得来回重开。
        var passed: [String] = []
        for (key, value) in ProcessInfo.processInfo.environment where (key.hasPrefix("TASKDECK_") || key == "CFFIXED_USER_HOME") && key != "TASKDECK_SKIN_SWITCH_SELFTEST" {
            passed += ["--env", "\(key)=\(value)"]
        }
        process.arguments = ["-c", "sleep 0.6; exec /usr/bin/open -n \"$0\" \"$@\"", Bundle.main.bundlePath] + passed
        try? process.run()
        NSApp.terminate(nil)
    }
}

// 只读扫一遍本机任务，打印出来（检查 Claude / Codex 的任务判得对不对）。
if CommandLine.arguments.contains("--scan") {
    if let data = try? JSONSerialization.data(withJSONObject: Scanner.snapshot(), options: [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]) { print(String(decoding: data, as: UTF8.self)) }
    exit(0)
}
if CommandLine.arguments.contains("--scan-selftest") { exit(Scanner.selfTest() ? 0 : 1) }
// 打印“让 AI 做皮肤”时交给 AI 的那段话（检查用）。
if CommandLine.arguments.contains("--skin-prompt") { print(SkinMaker.prompt()); exit(0) }
// 自检用：--install-script <AI 的 id | whisper | model> 打印“打开终端安装”会跑的那段脚本，不打开终端。
if let index = CommandLine.arguments.firstIndex(of: "--install-script"), CommandLine.arguments.count > index + 1 {
    let what = CommandLine.arguments[index + 1]
    if what == "whisper" { print(SetupController.terminalScript(Recap.installCommand, title: "安装转文字程序", kind: "whisper")) }
    else if what == "model" { print(SetupController.terminalScript(Recap.modelCommand, title: "下载转文字模型", kind: "model")) }
    else if let engine = AI.engine(what) { print(SetupController.terminalScript(engine.install, title: "\(engine.name) 安装", kind: "install")) }
    exit(0)
}
// 检查“让 AI 做皮肤”会怎么打开 AI：要带 TASKDECK_REPLY_DRYRUN=<文件>，只把将要执行的动作写进那个文件，不真的打开。
if let index = CommandLine.arguments.firstIndex(of: "--skin-open"), CommandLine.arguments.count > index + 1 {
    guard ProcessInfo.processInfo.environment["TASKDECK_REPLY_DRYRUN"] != nil, ProcessInfo.processInfo.environment["TASKDECK_SUPPORT_DIR"] != nil else { print("要带 TASKDECK_REPLY_DRYRUN=<文件> 和 TASKDECK_SUPPORT_DIR=<临时文件夹>"); exit(2) }
    SkinMaker.open(engineId: CommandLine.arguments[index + 1]); exit(0)
}
// 演练修理：扫一遍，找到这个任务，交给选中的 AI 修（和网页上点“叫 X 来修”走同一条路），等修完打印结果。
if let index = CommandLine.arguments.firstIndex(of: "--repair"), CommandLine.arguments.count > index + 1 {
    let taskId = CommandLine.arguments[index + 1]
    let tasks = ((Scanner.snapshot()["projects"] as? [[String: Any]]) ?? []).flatMap { ($0["tasks"] as? [[String: Any]]) ?? [] }
    guard let task = tasks.first(where: { ($0["id"] as? String) == taskId }), let engine = Config.load().aiEngine else { print("找不到任务或没选 AI"); exit(2) }
    print("修理前：\(task["state"] ?? "") \(task["detail"] ?? "")")
    let done = DispatchSemaphore(value: 0), id = "drill-" + UUID().uuidString.prefix(8)
    let noteIndex = CommandLine.arguments.firstIndex(of: "--note")
    let note = noteIndex.flatMap { CommandLine.arguments.count > $0 + 1 ? CommandLine.arguments[$0 + 1] : nil }
    AI.startRepair(id: String(id), task: task, engineId: engine, note: note) { done.signal() }
    while done.wait(timeout: .now() + 0.2) == .timedOut { RunLoop.main.run(until: Date().addingTimeInterval(0.2)) }
    if let record = AI.loadRepairs().first(where: { $0.id == String(id) }) { print("修理结果：\(record.status) \(record.message)") }
    let after = ((Scanner.snapshot()["projects"] as? [[String: Any]]) ?? []).flatMap { ($0["tasks"] as? [[String: Any]]) ?? [] }.first { ($0["id"] as? String) == taskId }
    print("修理后：\(after?["state"] ?? "") \(after?["detail"] ?? "")")
    exit(0)
}
// 用选中的 AI 跑一次（给每小时回顾等后台程序用）：TaskDeck --ai summary|test [--engine 名字]，题目从标准输入读，回答打印到标准输出。
if let index = CommandLine.arguments.firstIndex(of: "--ai"), CommandLine.arguments.count > index + 1, let mode = AIMode(rawValue: CommandLine.arguments[index + 1]) {
    let args = CommandLine.arguments
    let engine = args.firstIndex(of: "--engine").flatMap { args.count > $0 + 1 ? args[$0 + 1] : nil } ?? Config.load().aiEngine ?? ""
    let result: AI.Result
    if mode == .test { result = AI.test(engineId: engine) }
    else {
        let prompt = String(decoding: FileHandle.standardInput.readDataToEndOfFile(), as: UTF8.self)
        result = AI.run(engineId: engine, mode: mode == .repair ? .summary : mode, prompt: prompt)   // 命令行入口不放修理权限
    }
    if !result.text.isEmpty { print(result.text) }
    if let problem = result.problem { FileHandle.standardError.write(Data((problem + "\n").utf8)) }
    exit(result.ok ? 0 : 1)
}
if let index = CommandLine.arguments.firstIndex(of: "--attendance-selftest"), CommandLine.arguments.count > index + 1 {
    let passed = Attendance.selfTest(directory: CommandLine.arguments[index + 1])
    print(passed ? "PASS" : "FAIL")
    exit(passed ? 0 : 1)
}
// 命令行：TaskDeck --mail-accounts               列出“邮件”App 里的邮箱
//         TaskDeck --mail-check <邮箱> <all|important> [AI]   查一次邮件，打印 mail.json（必须带 TASKDECK_SUPPORT_DIR=<临时文件夹>）
if CommandLine.arguments.contains("--mail-accounts") {
    let result = Mail.accounts()
    print(jsonString(["list": result.list, "problem": result.problem ?? ""]))
    exit(result.problem == nil ? 0 : 1)
}
if let index = CommandLine.arguments.firstIndex(of: "--mail-check"), CommandLine.arguments.count > index + 2 {
    guard ProcessInfo.processInfo.environment["TASKDECK_SUPPORT_DIR"] != nil else { print("要带 TASKDECK_SUPPORT_DIR=<临时文件夹>"); exit(2) }
    let args = CommandLine.arguments
    let problem = Mail.check(account: args[index + 1], mode: args[index + 2], engineId: args.count > index + 3 ? args[index + 3] : nil)
    print((try? String(contentsOf: Mail.stateURL, encoding: .utf8)) ?? "")
    if let problem { FileHandle.standardError.write(Data((problem + "\n").utf8)) }
    exit(0)
}
// 录音回顾。自测（假的转文字和 AI）：TaskDeck --recap-selftest <临时目录>
// 真跑一遍：TASKDECK_SUPPORT_DIR=<临时文件夹> TaskDeck --recap [--engine AI] [--now "2026-01-05 23:10"]，读 <临时文件夹>/recordings，写 <临时文件夹>/recap。
if let index = CommandLine.arguments.firstIndex(of: "--recap-selftest"), CommandLine.arguments.count > index + 1 {
    let passed = Recap.selfTest(directory: CommandLine.arguments[index + 1])
    print(passed ? "PASS" : "FAIL")
    exit(passed ? 0 : 1)
}
if CommandLine.arguments.contains("--recap") {
    guard ProcessInfo.processInfo.environment["TASKDECK_SUPPORT_DIR"] != nil else { print("要带 TASKDECK_SUPPORT_DIR=<临时文件夹>"); exit(2) }
    let args = CommandLine.arguments
    func value(_ flag: String) -> String? { args.firstIndex(of: flag).flatMap { args.count > $0 + 1 ? args[$0 + 1] : nil } }
    var options = Recap.Options()
    options.engine = value("--engine") ?? Config.load().aiEngine
    options.language = Config.load().recapLanguage ?? "zh"
    if let text = value("--now") { let f = DateFormatter(); f.dateFormat = "yyyy-MM-dd HH:mm"; if let date = f.date(from: text) { options.now = date } }
    let result = Recap.run(options)
    print(jsonString(["processed": result.processed, "errors": result.errors, "board": Recap.board(options)]))
    exit(result.errors.isEmpty ? 0 : 1)
}
// 命令行自测：TaskDeck --notebook-selftest <临时目录>
if let index = CommandLine.arguments.firstIndex(of: "--notebook-selftest"), CommandLine.arguments.count > index + 1 {
    let passed = Notebook.selfTest(directory: CommandLine.arguments[index + 1])
    print(passed ? "PASS" : "FAIL")
    exit(passed ? 0 : 1)
}

let app = NSApplication.shared
let delegate = AppDelegate()
delegate.renderJob = RenderJob.parse(CommandLine.arguments)
app.delegate = delegate
// 被强行关掉（kill / 系统发 SIGTERM）时也要先把正在录的这一段收好，文件才打得开。
// 2026-11-19 教训：一次重启用了 pkill，正在录的 16:06 那段没封口，文件打不开、救不回来。
signal(SIGTERM, SIG_IGN)
signal(SIGINT, SIG_IGN)
let stopSignals = [SIGTERM, SIGINT].map { number -> DispatchSourceSignal in
    let source = DispatchSource.makeSignalSource(signal: number, queue: .main)
    source.setEventHandler { NSApp.terminate(nil) }
    source.resume()
    return source
}
app.run()
