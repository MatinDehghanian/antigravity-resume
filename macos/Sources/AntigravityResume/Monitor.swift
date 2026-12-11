import Foundation
import ResumeCore

struct Watch: Codable {
    var title: String
    var autoAnswer = false
    var model: String?
    var error: String?
    var reset: Date?
    var resumed: String?
    var answered: String?
    var prepared: String?
    var submittedAt: Date?
    var pending: Bool { error != nil && error != resumed }
}

struct Preferences: Codable {
    var paused = false
    var watches: [String: Watch] = [:]
    var quotaReset: Date?
    var quotaAbsolute: Bool?

    mutating func observeReset(absolute: Date?, relative: Date?, now: Date, newCycle: Bool) -> Bool {
        if let absolute {
            if quotaReset == nil || (absolute > now && (quotaAbsolute != true || absolute > quotaReset!)) {
                quotaReset = absolute
                quotaAbsolute = true
                return true
            }
        } else if let relative, quotaReset == nil || (newCycle && quotaReset! <= now) {
            quotaReset = relative
            quotaAbsolute = false
            return true
        }
        return false
    }
}

struct ChatRow: Identifiable {
    let id: String
    let title: String
    let watched: Bool
    let autoAnswer: Bool
    let reset: Date?
    let status: String
}

struct MonitorSnapshot {
    let rows: [ChatRow]
    let connected: Bool
    let trusted: Bool
    let paused: Bool
    let error: String?
    let quotaReset: Date?
}

final class Monitor {
    private let queue = DispatchQueue(label: "AntigravityResume.Monitor")
    private let commandsLock = NSLock()
    private let bridge = RemoteBridge()
    private var commands: [(inout Preferences) -> Void] = []
    private var file = FileManager.default.homeDirectoryForCurrentUser
        .appendingPathComponent("Library/Application Support/AntigravityResume/chats.json")
    private var preferences = Preferences()
    private var known: [String: String] = [:]
    private var status: [String: String] = [:]
    private var lastChecked: [String: Date] = [:]
    private var lastNavigation = Date.distantPast
    private var loadingError: String?

    init() {
        do {
            if FileManager.default.fileExists(atPath: file.path) {
                preferences = try JSONDecoder().decode(Preferences.self, from: Data(contentsOf: file))
                if preferences.quotaReset == nil {
                    preferences.quotaReset = preferences.watches.values.compactMap(\.reset).max()
                }
            }
        } catch { loadingError = "Could not read saved settings" }
    }

    func setPaused(_ value: Bool) { enqueue { $0.paused = value } }
    func watch(_ row: ChatRow, value: Bool) {
        enqueue { settings in
            if value { settings.watches[row.id] = settings.watches[row.id] ?? Watch(title: row.title) }
            else { settings.watches.removeValue(forKey: row.id) }
        }
    }
    func answer(_ row: ChatRow, value: Bool) {
        enqueue { $0.watches[row.id]?.autoAnswer = value }
    }

    private func enqueue(_ change: @escaping (inout Preferences) -> Void) {
        commandsLock.lock()
        commands.append(change)
        commandsLock.unlock()
    }

    func poll(_ completion: @escaping (MonitorSnapshot) -> Void) {
        queue.async {
            let result = self.check()
            DispatchQueue.main.async { completion(result) }
        }
    }

    private func save() throws {
        try FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
        try JSONEncoder().encode(preferences).write(to: file, options: .atomic)
    }

    private func check() -> MonitorSnapshot {
        var windows: [DesktopConversation] = []
        var problem = loadingError
        do {
            if loadingError == nil {
                commandsLock.lock()
                let updates = commands
                commands.removeAll()
                commandsLock.unlock()
                if !updates.isEmpty {
                    for update in updates { update(&preferences) }
                    try save()
                }
                windows = DesktopBridge.readAll()
                bridge.refresh()
                for window in windows {
                    for link in window.links.values { known[link.id] = link.title }
                    if let id = window.id, !window.title.isEmpty { known[id] = window.title }
                }
                let wallTime = Date()
                let baseline = windows.compactMap { QuotaPolicy.reset(in: $0.baseline, now: wallTime) }.max()
                if preferences.observeReset(absolute: baseline, relative: nil, now: wallTime, newCycle: false) {
                    try save()
                }
                if !preferences.paused {
                    let now = Date()
                    for window in windows {
                        guard let id = window.id, preferences.watches[id] != nil else { continue }
                        lastChecked[id] = now
                        status[id] = try examine(window, id: id, now: now)
                    }
                    if canAct, now.timeIntervalSince(lastNavigation) >= 12 {
                        nextConversation(windows, now: now)
                    }
                }
                bridge.process(windows, paused: !canAct)
            }
        } catch { problem = "Could not save settings" }
        var all = known
        for (id, value) in preferences.watches where all[id] == nil { all[id] = value.title }
        var rows: [ChatRow] = []
        for (id, title) in all {
            let watch = preferences.watches[id]
            let message: String
            if watch == nil { message = "" }
            else if preferences.paused { message = "Monitoring paused" }
            else if windows.isEmpty { message = "Waiting for Antigravity" }
            else { message = status[id] ?? "Waiting to check" }
            let reset: Date? = watch?.pending == true ? preferences.quotaReset : nil
            rows.append(ChatRow(id: id, title: title, watched: watch != nil, autoAnswer: watch?.autoAnswer ?? false,
                                reset: reset, status: message))
        }
        rows.sort { a, b in
            if a.watched != b.watched { return a.watched }
            return a.title.localizedStandardCompare(b.title) == .orderedAscending
        }
        bridge.publish(windows, rows: rows, reset: preferences.quotaReset)
        return MonitorSnapshot(rows: rows, connected: !windows.isEmpty, trusted: DesktopBridge.trusted,
                               paused: preferences.paused, error: problem, quotaReset: preferences.quotaReset)
    }

    private var canAct: Bool {
        commandsLock.lock()
        defer { commandsLock.unlock() }
        return commands.isEmpty && !preferences.paused
    }

    private func nextConversation(_ windows: [DesktopConversation], now: Date) {
        for window in windows {
            if let id = window.id, bridge.watched.contains(id) { lastChecked[id] = now }
        }
        let candidates = Set(preferences.watches.keys).union(bridge.watched).sorted {
            lastChecked[$0, default: .distantPast] < lastChecked[$1, default: .distantPast]
        }
        for id in candidates {
            guard !windows.contains(where: { $0.id == id }),
                  now.timeIntervalSince(lastChecked[id, default: .distantPast]) >= 25,
                  let window = windows.first(where: { $0.links[id] != nil }),
                  let link = window.links[id],
                  !window.app.isActive || DesktopBridge.idle,
                  window.draft?.isEmpty != false else { continue }
            lastNavigation = now
            lastChecked[id] = now
            if canAct, link.control.press() { status[id] = "Opening conversation…" }
            break
        }
    }

    private func examine(_ view: DesktopConversation, id: String, now: Date) throws -> String {
        guard var chat = preferences.watches[id] else { return "Waiting to check" }
        if view.permission { return "Antigravity is waiting for approval" }
        guard let error = view.errorKey else {
            if view.composer != nil, chat.error != nil {
                chat.error = nil
                chat.reset = nil
                if chat.prepared?.hasPrefix("question:") != true { chat.prepared = nil }
                try update(chat, id: id)
            }
            if view.questionCard || view.textQuestionKey != nil {
                let waitingForRemote = bridge.deferAnswers && bridge.watched.contains(id)
                return chat.autoAnswer && !waitingForRemote ? try answer(view, id: id, chat: chat) : "Waiting for your answer"
            }
            return view.busy ? "Antigravity is working" : "Watching"
        }
        if chat.resumed == error { return "Resume requested" }
        let baseline = QuotaPolicy.reset(in: view.baseline, now: now)
        let changedError = chat.error != error
        let newCycle = changedError && (preferences.quotaReset.map { deadline in
            chat.submittedAt.map { $0 >= deadline } ?? false
        } ?? false)
        let relative = changedError ? QuotaPolicy.reset(in: view.error, now: now) : nil
        let resetChanged = preferences.observeReset(absolute: baseline, relative: relative, now: now, newCycle: newCycle)
        if changedError {
            chat.prepared = nil
            chat.model = view.model
            chat.error = error
        }
        if changedError || resetChanged { try update(chat, id: id) }
        guard let reset = preferences.quotaReset else { return "Waiting for the reset time" }
        guard now.timeIntervalSince(reset) >= 15 else { return "Waiting for quota reset" }
        guard !view.busy, canAct, !view.model.isEmpty, view.model == chat.model else { return "Ready to resume" }
        if view.retry != nil, let fresh = DesktopBridge.read(app: view.app, window: view.window),
           matchesQuota(fresh, id: id, chat: chat), let retry = fresh.retry {
            let previous = chat
            chat.resumed = error
            chat.submittedAt = Date()
            try update(chat, id: id)
            if canAct, retry.press() { return "Retry requested" }
            chat = previous
            try update(chat, id: id)
        }
        return try send(view, id: id, chat: chat, key: error, text: "Continue", isQuestion: false)
    }

    private func answer(_ view: DesktopConversation, id: String, chat: Watch) throws -> String {
        guard canAct else { return "Answer queued" }
        if let native = view.question {
            if chat.answered == native.key { return "Auto-answer sent" }
            guard let fresh = DesktopBridge.read(app: view.app, window: view.window), fresh.id == id,
                  let prompt = fresh.question, prompt.key == native.key, canAct else { return "Checking question…" }
            guard let option = prompt.option else { return "Waiting for your answer" }
            if !option.selected {
                guard option.press() else { return "Waiting for your answer" }
                Thread.sleep(forTimeInterval: 0.25)
            }
            guard let confirmed = DesktopBridge.read(app: view.app, window: view.window), confirmed.id == id,
                  let choice = confirmed.question, choice.key == native.key, choice.option?.selected == true, canAct
            else { return "Checking recommended option…" }
            var updated = chat
            updated.answered = prompt.key
            try update(updated, id: id)
            if canAct, choice.submit.press() { return "Recommended option submitted" }
            try update(chat, id: id)
            return "Waiting for your answer"
        }
        guard let key = view.textQuestionKey else { return "Waiting for your answer" }
        return try send(view, id: id, chat: chat, key: "question:" + key,
                        text: ConversationPolicy.recommendedReply, isQuestion: true)
    }

    private func send(_ view: DesktopConversation, id: String, chat original: Watch,
                      key: String, text: String, isQuestion: Bool) throws -> String {
        var chat = original
        if isQuestion, chat.answered == key { return "Auto-answer sent" }
        func matches(_ candidate: DesktopConversation) -> Bool {
            if !isQuestion { return matchesQuota(candidate, id: id, chat: chat) }
            return candidate.id == id && !candidate.permission && !candidate.busy && !candidate.questionCard &&
                candidate.errorKey == nil && candidate.textQuestionKey.map { "question:" + $0 } == key
        }
        guard canAct, let fresh = DesktopBridge.read(app: view.app, window: view.window), matches(fresh)
        else { return "Checking conversation…" }
        if chat.prepared != key {
            guard fresh.draft == "" else { return "Waiting for an empty composer" }
            guard canAct, DesktopBridge.enter(text, in: fresh) else { return "Waiting for the composer" }
            chat.prepared = key
            try update(chat, id: id)
            Thread.sleep(forTimeInterval: 0.3)
        }
        guard let verified = DesktopBridge.read(app: view.app, window: view.window), matches(verified),
              verified.draft == text, let button = verified.send, canAct else { return "Waiting for Send" }
        let before = chat
        if isQuestion { chat.answered = key } else { chat.resumed = key; chat.submittedAt = Date() }
        try update(chat, id: id)
        if canAct, button.press() { return isQuestion ? "Answer sent" : "Continue sent" }
        try update(before, id: id)
        return "Waiting for Send"
    }

    private func matchesQuota(_ view: DesktopConversation, id: String, chat: Watch) -> Bool {
        guard view.id == id, !view.busy, !view.permission, !view.questionCard,
              view.errorKey == chat.error, view.model == chat.model else { return false }
        return QuotaPolicy.reset(in: view.baseline, now: Date()).map { Date().timeIntervalSince($0) >= 15 } ?? true
    }

    private func update(_ chat: Watch, id: String) throws {
        let previous = preferences.watches.updateValue(chat, forKey: id)
        do { try save() }
        catch {
            preferences.watches[id] = previous
            throw error
        }
    }
}
