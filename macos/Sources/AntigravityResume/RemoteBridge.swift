import CoreFoundation
import Foundation
import ResumeCore

final class RemoteBridge {
    private struct Lease: Decodable { let expires: Int64; let watched: [String]; let deferAnswers: Bool? }
    private struct Request: Decodable {
        let id: String
        let chat: String
        let kind: String
        let question: String?
        let text: String?
        let expires: Int64
    }

    static let folder = FileManager.default.homeDirectoryForCurrentUser
        .appendingPathComponent("Library/Application Support/AntigravityResume/bridge")
    private var live: [String: [String: Any]] = [:]
    private(set) var watched: Set<String> = []
    private(set) var online = false
    private(set) var deferAnswers = false

    func refresh() {
        let lease = (try? Data(contentsOf: Self.folder.appendingPathComponent("lease.json")))
            .flatMap { try? JSONDecoder().decode(Lease.self, from: $0) }
        online = lease.map { $0.expires > Self.now } ?? false
        deferAnswers = online && lease?.deferAnswers == true
        watched = online ? Set(lease?.watched.compactMap { UUID(uuidString: $0)?.uuidString.lowercased() } ?? []) : []
        live = live.filter { watched.contains($0.key) }
    }

    func publish(_ windows: [DesktopConversation], rows: [ChatRow], reset: Date?) {
        guard online else { return }
        for window in windows {
            guard let id = window.id, watched.contains(id) else { continue }
            let question: [String: Any]? = key(window).map { id in
                let recommendation = window.question?.option?.name ??
                    (window.textQuestionKey != nil ? "Use the agent’s recommendation" : nil)
                return ["id": id, "text": window.question?.text ?? window.latestAgentText,
                        "recommendation": recommendation as Any? ?? NSNull()]
            }
            live[id] = [
                "observed": Self.now, "busy": window.busy,
                "messages": window.agentMessages.suffix(60).map { ["id": ConversationPolicy.key($0), "text": $0] },
                "question": question as Any? ?? NSNull()
            ]
        }
        write("snapshot.json", [
            "updated": Self.now, "connected": !windows.isEmpty,
            "reset": reset.map { Int64($0.timeIntervalSince1970 * 1000) } ?? 0,
            "chats": rows.map { ["id": $0.id, "title": $0.title, "localWatch": $0.watched,
                                 "autoAnswer": $0.autoAnswer, "status": $0.status] },
            "live": live
        ])
    }

    func process(_ windows: [DesktopConversation], paused: Bool) {
        guard online else { return }
        let inbox = Self.folder.appendingPathComponent("inbox")
        let files = (try? FileManager.default.contentsOfDirectory(at: inbox, includingPropertiesForKeys: nil)) ?? []
        for path in files.lazy.filter({ $0.pathExtension == "json" }).prefix(32) {
            guard let data = try? Data(contentsOf: path), let request = try? JSONDecoder().decode(Request.self, from: data),
                  UUID(uuidString: request.id) != nil, request.id == path.deletingPathExtension().lastPathComponent else { continue }
            let view = windows.first { $0.id == request.chat }
            var error: String?
            if paused { error = "Desktop monitoring is paused." }
            else if !watched.contains(request.chat) { error = "This conversation is not shared with Remote Control." }
            else if request.expires <= Self.now { error = "The reply expired." }
            else if view == nil || (view?.busy == true && view?.questionCard != true) { continue }
            let claimed = path.deletingPathExtension().appendingPathExtension("claimed")
            do { try FileManager.default.moveItem(at: path, to: claimed) }
            catch { continue }
            if error == nil, let view { error = deliver(request, to: view) }
            write("outbox/\(request.id).json", ["ok": error == nil, "error": error as Any? ?? NSNull()])
            try? FileManager.default.removeItem(at: claimed)
        }
    }

    private func key(_ window: DesktopConversation) -> String? {
        window.permission ? nil : window.question?.key ?? window.remoteQuestionKey
    }

    private func deliver(_ request: Request, to initial: DesktopConversation) -> String? {
        func read() -> DesktopConversation? {
            guard let candidate = DesktopBridge.read(app: initial.app, window: initial.window),
                  candidate.id == request.chat, !candidate.permission,
                  request.question == nil || key(candidate) == request.question else { return nil }
            return candidate
        }
        guard let view = read() else { return "The conversation or question is no longer available." }
        if request.kind == "recommend", let question = view.question {
            guard let option = question.option, option.selected || option.press() else {
                return "The recommended option requires the desktop."
            }
            Thread.sleep(forTimeInterval: 0.25)
            guard let verified = read()?.question, verified.option?.selected == true, verified.submit.press() else {
                return "The recommended option needs confirmation on the desktop."
            }
            return nil
        }
        let message = request.kind == "recommend" && view.textQuestionKey != nil
            ? ConversationPolicy.recommendedReply : request.kind == "reply" ? request.text : nil
        guard let message, !message.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
              message.utf16.count <= 4000 else { return "Send a text reply of up to 4,000 characters." }
        if view.questionCard {
            guard let other = view.question?.other, other.set("AXValue", message as CFString), other.value == message,
                  let verified = read()?.question, verified.submit.press()
            else { return "The question’s text field could not be submitted. Check Antigravity." }
            return nil
        }
        guard !view.busy, view.errorKey == nil, view.draft == "", DesktopBridge.enter(message, in: view) else {
            return "The conversation is busy, out of quota, or already has a draft."
        }
        Thread.sleep(forTimeInterval: 0.25)
        guard let verified = read(), verified.draft == message, verified.send?.press() == true else {
            return "The draft could not be submitted. Check Antigravity before retrying."
        }
        return nil
    }

    private func write(_ name: String, _ value: [String: Any]) {
        let target = Self.folder.appendingPathComponent(name)
        do {
            try FileManager.default.createDirectory(at: target.deletingLastPathComponent(), withIntermediateDirectories: true)
            try JSONSerialization.data(withJSONObject: value).write(to: target, options: .atomic)
        } catch { }
    }

    private static var now: Int64 { Int64(Date().timeIntervalSince1970 * 1000) }
}
