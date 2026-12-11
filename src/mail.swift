// 接邮箱：读 Mac 自带“邮件”App 里用户选的那个邮箱，把还没读、还没回的邮件放进“等你处理”。
// 只读不发：工卡自己不回信、不标已读、不删信。要回信时点“去 X 回”，在选好的 AI 里打开一个写好内容的新对话，用户看过再让它发。
// 每 10 分钟查一次，只看最近 3 天收件箱里的信。读过或回过的信下一次查的时候就消失。
// 两种提醒方式（设置框第 07 步选）：
//   all        每封都提醒
//   important  先交给选好的 AI 读一遍，它判断重要的才提醒，并写一句摘要和两种回复思路
// 读邮件用 osascript 跑 AppleScript。第一次读时 macOS 会问“TaskDeck 想要控制‘邮件’”，要用户点“好”。
// 文件（都在 ~/Library/Application Support/TaskDeck）：
//   mail.json         最近一次查的结果：要提醒的信、出的问题
//   mail-judged.json  每封信读过的结果（摘要、重不重要），同一封不重复交给 AI

import Foundation
import AppKit
import CryptoKit

enum Mail {
    static let maxDays = 3
    static var stateURL: URL { supportDir.appendingPathComponent("mail.json") }
    static var judgedURL: URL { supportDir.appendingPathComponent("mail-judged.json") }
    static let RS = "\u{1E}", US = "\u{1F}"

    struct Message { var id: String; var sender: String; var subject: String; var received: String; var read: Bool; var replied: Bool }
    struct Judged: Codable { var important: Bool; var summary: String; var replies: [String]; var preview: String; var at: String }

    // —— 跑 AppleScript ——
    static func osascript(_ source: String, _ args: [String] = [], timeout: TimeInterval = 120) -> (ok: Bool, out: String, err: String) {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("taskdeck-mail-\(UUID().uuidString.prefix(8)).applescript")
        try? source.write(to: file, atomically: true, encoding: .utf8)
        defer { try? FileManager.default.removeItem(at: file) }
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/osascript")
        process.arguments = [file.path] + args
        let out = Pipe(), err = Pipe()
        process.standardOutput = out; process.standardError = err; process.standardInput = FileHandle.nullDevice
        var outData = Data(), errData = Data()
        let group = DispatchGroup()
        group.enter(); DispatchQueue.global().async { outData = out.fileHandleForReading.readDataToEndOfFile(); group.leave() }
        group.enter(); DispatchQueue.global().async { errData = err.fileHandleForReading.readDataToEndOfFile(); group.leave() }
        do { try process.run() } catch { return (false, "", error.localizedDescription) }
        let killer = DispatchWorkItem { if process.isRunning { process.terminate() } }
        DispatchQueue.global().asyncAfter(deadline: .now() + timeout, execute: killer)
        process.waitUntilExit(); killer.cancel(); group.wait()
        let text = String(decoding: outData, as: UTF8.self).trimmingCharacters(in: .newlines)
        let problem = String(decoding: errData, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
        return (process.terminationStatus == 0, text, problem)
    }

    // 把 AppleScript 的报错翻成人话。
    static func explain(_ err: String) -> String {
        if err.contains("-1743") { return "还没允许 TaskDeck 读“邮件”。去“系统设置 → 隐私与安全性 → 自动化”，在 TaskDeck 下面打开“邮件”，再试一次。" }
        if err.contains("-1728") || err.contains("-1719") { return "在“邮件”里找不到这个邮箱或它的收件箱。打开“邮件”看看这个邮箱还在不在。" }
        if err.contains("-600") || err.contains("-609") { return "“邮件”App 没有响应。打开一次“邮件”再试。" }
        if err.contains("-1712") { return "“邮件”App 太久没回应（邮件很多时会这样），下次再查。" }
        return "读“邮件”出错：\(String(err.prefix(160)))"
    }

    // —— 设置框第 06 步：列出“邮件”App 里的邮箱 ——
    static func accounts() -> (list: [[String: String]], problem: String?) {
        let script = """
        set RS to character id 30
        set US to character id 31
        set out to ""
        tell application "Mail"
          repeat with a in (every account)
            set addr to ""
            try
              set addr to item 1 of (email addresses of a)
            end try
            set out to out & (name of a) & US & addr & RS
          end repeat
        end tell
        return out
        """
        let result = osascript(script, timeout: 60)
        guard result.ok else { return ([], explain(result.err)) }
        let list = result.out.components(separatedBy: RS).compactMap { row -> [String: String]? in
            let parts = row.components(separatedBy: US)
            guard parts.count >= 2, !parts[0].trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return nil }
            return ["name": parts[0].trimmingCharacters(in: .whitespacesAndNewlines), "address": parts[1].trimmingCharacters(in: .whitespacesAndNewlines)]
        }
        return (list, list.isEmpty ? "“邮件”App 里还没有邮箱。先在“邮件”里登录你的邮箱，再点一次。" : nil)
    }

    // 收件箱：邮箱里叫 INBOX / 收件箱 的那个（AppleScript 比较时不分大小写）。
    static let findInbox = """
    on findInbox(acct)
      tell application "Mail"
        repeat with mb in (every mailbox of acct)
          set n to name of mb
          if n is "INBOX" or n is "收件箱" then return mb
        end repeat
      end tell
      return missing value
    end findInbox
    """

    // 最近 3 天收件箱里的信（最多 200 封）。
    static func fetch(account: String) -> (messages: [Message], problem: String?) {
        let script = findInbox + """

        on run argv
          set RS to character id 30
          set US to character id 31
          set cutoff to (current date) - (\(maxDays) * days)
          set out to ""
          tell application "Mail"
            set box to my findInbox(account (item 1 of argv))
            if box is missing value then return "NOINBOX"
            set msgs to (messages of box whose date received > cutoff)
            set k to 0
            repeat with m in msgs
              set k to k + 1
              if k > 200 then exit repeat
              set d to (date received of m) as «class isot» as string
              set out to out & (message id of m) & US & (sender of m) & US & (subject of m) & US & d & US & ((read status of m) as string) & US & ((was replied to of m) as string) & RS
            end repeat
          end tell
          return out
        end run
        """
        let result = osascript(script, [account])
        guard result.ok else { return ([], explain(result.err)) }
        if result.out == "NOINBOX" { return ([], "在“\(account)”里找不到收件箱。") }
        let rows = result.out.components(separatedBy: RS).compactMap { row -> Message? in
            let p = row.components(separatedBy: US)
            guard p.count >= 6, !p[0].isEmpty else { return nil }
            return Message(id: p[0], sender: p[1], subject: p[2], received: p[3], read: p[4] == "true", replied: p[5] == "true")
        }
        return (rows, nil)
    }

    // 一封信的正文开头。
    static func content(account: String, id: String, limit: Int = 2500) -> String {
        let script = findInbox + """

        on run argv
          tell application "Mail"
            set box to my findInbox(account (item 1 of argv))
            if box is missing value then return ""
            set hits to (messages of box whose message id is (item 2 of argv))
            if (count of hits) is 0 then return ""
            set c to content of item 1 of hits
            if length of c > \(limit) then set c to text 1 thru \(limit) of c
            return c
          end tell
        end run
        """
        let result = osascript(script, [account, id], timeout: 60)
        return result.ok ? result.out : ""
    }

    // —— 保存 ——
    static func loadJudged() -> [String: Judged] {
        guard let data = try? Data(contentsOf: judgedURL), let rows = try? JSONDecoder().decode([String: Judged].self, from: data) else { return [:] }
        return rows
    }
    static func saveJSON(_ object: Any, to url: URL) {
        try? FileManager.default.createDirectory(at: supportDir, withIntermediateDirectories: true)
        if let data = try? JSONSerialization.data(withJSONObject: object, options: [.prettyPrinted, .sortedKeys]) {
            try? data.write(to: url, options: .atomic)
            try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
        }
    }
    static func loadState() -> [String: Any] {
        guard let data = try? Data(contentsOf: stateURL), let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return [:] }
        return object
    }

    static func itemId(_ messageId: String) -> String {
        "mail-" + Insecure.SHA1.hash(data: Data(messageId.utf8)).map { String(format: "%02x", $0) }.joined().prefix(10)
    }
    static func senderName(_ sender: String) -> String {
        // "张三 <a@b.com>" → 张三；只有地址时用地址。
        if let lt = sender.firstIndex(of: "<") {
            let name = sender[..<lt].trimmingCharacters(in: CharacterSet(charactersIn: " \""))
            if !name.isEmpty { return name }
        }
        return sender.trimmingCharacters(in: CharacterSet(charactersIn: " <>"))
    }
    static func oneLine(_ text: String, _ limit: Int) -> String {
        let flat = text.replacingOccurrences(of: "\u{FFFC}", with: " ").split(whereSeparator: { $0.isWhitespace }).joined(separator: " ")
        return flat.count > limit ? String(flat.prefix(limit)) + "…" : flat
    }

    // —— 交给 AI 判断重要性 ——
    static func judgePrompt(_ rows: [(Message, String)]) -> String {
        var text = """
        下面是 \(rows.count) 封还没读、还没回的邮件。逐封判断：是不是需要收信人本人回复或处理的重要邮件。广告、促销、订阅通讯、系统通知、群发、自动发送的都不算重要。
        每封给出：important（true 或 false）；summary（一句中文摘要，40 字以内）；replies（只有重要的才给，两种回复思路，每种 20 字以内，不重要的给空数组）。
        只输出一个 JSON 数组，不要任何别的文字，格式：[{"n":1,"important":true,"summary":"…","replies":["…","…"]}]

        """
        for (index, row) in rows.enumerated() {
            text += "\n[\(index + 1)]\n发件人：\(row.0.sender)\n主题：\(row.0.subject)\n时间：\(row.0.received)\n正文开头：\(oneLine(row.1, 800))\n"
        }
        return text
    }

    static func parseJudgement(_ text: String) -> [Int: (Bool, String, [String])]? {
        guard let start = text.firstIndex(of: "["), let end = text.lastIndex(of: "]"), start < end,
              let rows = try? JSONSerialization.jsonObject(with: Data(text[start...end].utf8)) as? [[String: Any]] else { return nil }
        var out: [Int: (Bool, String, [String])] = [:]
        for row in rows {
            guard let n = (row["n"] as? NSNumber)?.intValue else { continue }
            out[n] = ((row["important"] as? Bool) ?? false, row["summary"] as? String ?? "", (row["replies"] as? [String]) ?? [])
        }
        return out
    }

    // —— 查一次（在后台线程跑）——
    // 返回出的问题（没有就是 nil）。结果写进 mail.json。
    @discardableResult
    static func check(account: String, mode: String, engineId: String?) -> String? {
        let iso = ISO8601DateFormatter()
        let fetched = fetch(account: account)
        if let problem = fetched.problem {
            var state = loadState()
            state["problem"] = problem; state["checked_at"] = iso.string(from: Date()); state["account"] = account
            saveJSON(state, to: stateURL)
            return problem
        }
        var judged = loadJudged()
        let pending = fetched.messages.filter { !$0.read && !$0.replied }
        var problem: String?
        // 没读过的新信：先取正文开头（每次最多 30 封，剩下的下次再取）。
        let fresh = pending.filter { judged[$0.id] == nil }.prefix(30)
        var bodies: [(Message, String)] = fresh.map { ($0, content(account: account, id: $0.id)) }
        if mode == "important", !bodies.isEmpty {
            if let engineId {
                let result = AI.run(engineId: engineId, mode: .summary, prompt: judgePrompt(bodies))
                if result.ok, let parsed = parseJudgement(result.text) {
                    for (index, row) in bodies.enumerated() {
                        guard let verdict = parsed[index + 1] else { continue }
                        judged[row.0.id] = Judged(important: verdict.0, summary: verdict.1, replies: Array(verdict.2.prefix(2)), preview: oneLine(row.1, 300), at: iso.string(from: Date()))
                    }
                } else {
                    problem = "\(AI.engine(engineId)?.name ?? "AI") 这次没读成新邮件，10 分钟后再试。\(result.problem.map { "（\($0)）" } ?? "")"
                }
            } else {
                problem = "没有选 AI，读不了新邮件。"
            }
            bodies = []
        }
        // 每封都提醒：不用 AI，摘要就是正文开头。
        for row in bodies { judged[row.0.id] = Judged(important: true, summary: oneLine(row.1, 120), replies: [], preview: oneLine(row.1, 300), at: iso.string(from: Date())) }
        // 只留最近 3 天还在收件箱里的信的记录。
        let seen = Set(fetched.messages.map { $0.id })
        judged = judged.filter { seen.contains($0.key) }
        if let data = try? JSONEncoder().encode(judged) {
            try? FileManager.default.createDirectory(at: supportDir, withIntermediateDirectories: true)
            try? data.write(to: judgedURL, options: .atomic)
            try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: judgedURL.path)
        }
        var items: [[String: Any]] = []
        for message in pending {
            guard let verdict = judged[message.id] else { continue }
            if mode == "important" && !verdict.important { continue }
            var detail = verdict.summary
            if !verdict.replies.isEmpty { detail += "\n回复思路：" + verdict.replies.enumerated().map { ["①", "②", "③"][min($0.offset, 2)] + $0.element }.joined(separator: "  ") }
            detail += "\n发件人：\(message.sender)"
            items.append(["id": itemId(message.id), "kind": "mail", "task": "mail", "status": "open", "options": [Any](),
                          "title": "\(senderName(message.sender))：\(message.subject.isEmpty ? "（没有主题）" : message.subject)",
                          "detail": detail, "created_at": message.received,
                          "message_id": message.id, "account": account, "sender": message.sender, "subject": message.subject, "preview": verdict.preview])
        }
        items.sort { ($0["created_at"] as? String ?? "") > ($1["created_at"] as? String ?? "") }
        saveJSON(["account": account, "mode": mode, "checked_at": iso.string(from: Date()), "problem": problem.map { $0 as Any } ?? NSNull(), "items": items], to: stateURL)
        return problem
    }

    // 把要提醒的信放进状态数据，“等你 N”跟着变。只放当前选的邮箱的信。
    static func merge(_ snap: [String: Any], account: String?) -> [String: Any] {
        guard let account else { return snap }
        let state = loadState()
        guard (state["account"] as? String) == account else { return snap }
        let items = state["items"] as? [[String: Any]] ?? []
        var snap = snap
        snap["waiting"] = ((snap["waiting"] as? [[String: Any]]) ?? []) + items
        if var counts = snap["counts"] as? [String: Any] { counts["waiting"] = ((counts["waiting"] as? Int) ?? 0) + items.count; snap["counts"] = counts }
        snap["mail"] = ["account": account, "mode": state["mode"] ?? NSNull(), "checked_at": state["checked_at"] ?? NSNull(), "problem": state["problem"] ?? NSNull()]
        return snap
    }

    // —— 去 AI 回信 ——
    static func replyPrompt(_ item: [String: Any], account: String) -> String {
        let id = item["message_id"] as? String ?? ""
        let body = content(account: account, id: id).replacingOccurrences(of: "\u{FFFC}", with: "").trimmingCharacters(in: .whitespacesAndNewlines)
        return """
        帮我回一封邮件。
        邮箱：Mac“邮件”App 里的“\(account)”
        发件人：\(item["sender"] as? String ?? "")
        主题：\(item["subject"] as? String ?? "")
        收到时间：\(item["created_at"] as? String ?? "")
        Message-ID：\(id)
        正文（开头部分）：
        \(body.isEmpty ? (item["preview"] as? String ?? "") : body)

        先给我回复建议和草稿。我说“发”之前不要发。要发的时候用“邮件”App 回复这封信（在“\(account)”的收件箱里按上面的 Message-ID 找到它），发完告诉我。
        """
    }

    // 在选好的 AI 里打开一个写好内容的新对话。
    // Claude：装了 Claude 桌面应用就开它的新对话（内容在输入框里，用户自己按发送）；没装就在“终端”里开 claude。
    // Codex：在“终端”里开 codex，内容作为第一句。其他三家：在“终端”里开它，内容先复制好，用户粘贴。
    static func openReply(prompt: String, engineId: String, title: String? = nil, firstNote: String = "内容已经写进第一句，看过再让它发。", pasteNote: String = "回信内容已经复制好了：在下面按 ⌘V 粘贴，再按回车。") {
        let dry = ProcessInfo.processInfo.environment["TASKDECK_REPLY_DRYRUN"]
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("taskdeck-reply-\(UUID().uuidString.prefix(8)).txt")
        try? prompt.write(to: file, atomically: true, encoding: .utf8)
        let engine = AI.engine(engineId)
        if engineId == "claude", var url = URLComponents(string: "claude://code/new") {
            url.queryItems = [URLQueryItem(name: "q", value: prompt), URLQueryItem(name: "folder", value: home.path)]
            if let link = url.url, NSWorkspace.shared.urlForApplication(toOpen: link) != nil {
                if let dry { try? ("open " + link.absoluteString).write(toFile: dry, atomically: true, encoding: .utf8) } else { NSWorkspace.shared.open(link) }
                return
            }
        }
        let tool = engine.flatMap { AI.locate($0) }.map { "'\($0)'" } ?? (engine?.tool ?? "claude")
        var command: String, note: String
        switch engineId {
        case "claude", "codex":
            command = "cd ~ && \(tool) \"$(cat '\(file.path)')\""
            note = firstNote
        default:
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(prompt, forType: .string)
            command = "cd ~ && \(tool)"
            note = pasteNote
        }
        if let dry { try? ("terminal " + command + "\n" + note).write(toFile: dry, atomically: true, encoding: .utf8); return }
        Terminal.open(command, title: title ?? "去 \(engine?.name ?? "AI") 回邮件", before: note)
    }
}

// “等你处理”里被忽略或标为完成的事，沿用本机已有的事项登记。
enum Ignored {
    static var fileURL: URL { supportDir.appendingPathComponent("ignored.json") }
    static func load() -> [String: String] {
        guard let data = try? Data(contentsOf: fileURL), let object = try? JSONSerialization.jsonObject(with: data) as? [String: String] else { return [:] }
        return object
    }
    static func add(_ id: String, action: String) throws {
        var all: [String: String]
        do {
            all = try JSONDecoder().decode([String: String].self, from: Data(contentsOf: fileURL))
        } catch let error as CocoaError where error.code == .fileReadNoSuchFile {
            all = [:]
        }
        if all[id] != nil { return }
        all[id] = ISO8601DateFormatter().string(from: Date()) + " " + action
        // 只留最近 2000 条，免得文件一直长。
        if all.count > 2000 { all = Dictionary(uniqueKeysWithValues: all.sorted { $0.value > $1.value }.prefix(2000).map { ($0.key, $0.value) }) }
        try FileManager.default.createDirectory(at: supportDir, withIntermediateDirectories: true)
        try JSONEncoder().encode(all).write(to: fileURL, options: .atomic)
        try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: fileURL.path)
    }
    static func filter(_ snap: [String: Any]) -> [String: Any] {
        let ignored = load()
        guard !ignored.isEmpty, let waiting = snap["waiting"] as? [[String: Any]] else { return snap }
        let kept = waiting.filter { ignored[($0["id"] as? String) ?? ""] == nil }
        guard kept.count != waiting.count else { return snap }
        var snap = snap
        snap["waiting"] = kept
        let open = kept.filter { ($0["status"] as? String) == "open" }
        var counts = snap["counts"] as? [String: Any] ?? [:]
        counts["waiting"] = open.count
        snap["counts"] = counts
        if var overall = snap["overall"] as? [String: Any] {
            let reasons = (overall["reasons"] as? [[String: Any]] ?? []).filter { ($0["kind"] as? String) != "waiting" }
            let newWaiting = open.map { item -> [String: Any] in
                ["kind": "waiting", "item_id": item["id"] ?? "", "task_id": item["task"] ?? "",
                 "title": item["title"] ?? "", "detail": item["detail"] ?? ""]
            }
            overall["reasons"] = reasons + newWaiting
            if (overall["state"] as? String) == "waiting" {
                overall["state"] = open.isEmpty ? "ok" : "waiting"
                overall["headline"] = open.isEmpty ? "全部正常" : "有 \(open.count) 件事等你处理。"
            } else {
                // 等待事项减少时，保留任务本身的异常或维修状态。
                overall.removeValue(forKey: "headline")
            }
            snap["overall"] = overall
        }
        return snap
    }
}

// 在“终端”里打开一条命令：用户看得见它在做什么，也能接着打字。
enum Terminal {
    static func open(_ command: String, title: String, before: String = "", after: String = "") {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("taskdeck-\(UUID().uuidString.prefix(8)).command")
        func quote(_ text: String) -> String { "'" + text.replacingOccurrences(of: "'", with: "'\\''") + "'" }
        var script = "#!/bin/zsh -l\necho \(quote("— \(title) —"))\n"
        if !before.isEmpty { script += "echo \(quote(before))\n" }
        script += "\(command)\n"
        if !after.isEmpty { script += "echo\necho \(quote(after))\n" }
        script += "exec /bin/zsh -l\n"
        try? script.write(to: file, atomically: true, encoding: .utf8)
        try? FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: file.path)
        NSWorkspace.shared.open([file], withApplicationAt: URL(fileURLWithPath: "/System/Applications/Utilities/Terminal.app"), configuration: NSWorkspace.OpenConfiguration())
    }
}
