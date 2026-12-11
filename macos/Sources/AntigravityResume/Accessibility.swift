import AppKit
import ApplicationServices
import CoreGraphics
import ResumeCore

struct AXNode {
    let element: AXUIElement

    func attribute(_ name: String) -> CFTypeRef? {
        var result: CFTypeRef?
        return AXUIElementCopyAttributeValue(element, name as CFString, &result) == .success ? result : nil
    }

    func string(_ name: String) -> String {
        if let value = attribute(name) as? String { return value }
        if let value = attribute(name) as? URL { return value.absoluteString }
        return ""
    }

    var title: String { string("AXTitle") }
    var description: String { string("AXDescription") }
    var value: String { string("AXValue") }
    var role: String { string("AXRole") }
    var url: String { string("AXURL") }
    var name: String { [title, description, value].first { !$0.isEmpty } ?? "" }
    var enabled: Bool { attribute("AXEnabled") as? Bool ?? true }
    var selected: Bool {
        attribute("AXSelected") as? Bool == true || (attribute("AXValue") as? NSNumber)?.intValue == 1
    }
    var children: [AXNode] { (attribute("AXChildren") as? [AXUIElement] ?? []).map(AXNode.init) }
    var parent: AXNode? {
        guard let raw = attribute("AXParent"), CFGetTypeID(raw) == AXUIElementGetTypeID() else { return nil }
        return AXNode(element: raw as! AXUIElement)
    }

    func same(as other: AXNode) -> Bool { CFEqual(element, other.element) }

    func press() -> Bool {
        enabled && AXUIElementPerformAction(element, "AXPress" as CFString) == .success
    }

    func set(_ name: String, _ value: CFTypeRef) -> Bool {
        AXUIElementSetAttributeValue(element, name as CFString, value) == .success
    }

    func descendants(limit: Int) -> [AXNode] {
        var result: [AXNode] = []
        var remaining = Array(children.reversed())
        while let node = remaining.popLast(), result.count < limit {
            result.append(node)
            remaining.append(contentsOf: node.children.reversed())
        }
        return result
    }
}

struct DesktopLink {
    let id: String
    let title: String
    let control: AXNode
}

struct DesktopQuestion {
    let key: String
    let text: String
    let option: AXNode?
    let other: AXNode?
    let submit: AXNode
}

struct DesktopConversation {
    let app: NSRunningApplication
    let window: AXNode
    let id: String?
    var title = ""
    var links: [String: DesktopLink] = [:]
    var model = ""
    var error: String?
    var errorKey: String?
    var baseline: String?
    var busy = false
    var permission = false
    var questionCard = false
    var question: DesktopQuestion?
    var textQuestionKey: String?
    var remoteQuestionKey: String?
    var latestAgentText = ""
    var agentMessages: [String] = []
    var composer: AXNode?
    var draft: String?
    var retry: AXNode?
    var send: AXNode?

    init(app: NSRunningApplication, window: AXNode, document: AXNode) {
        self.app = app
        self.window = window
        id = ConversationPolicy.id(in: document.url)
        read(document)
    }

    private mutating func read(_ document: AXNode) {
        var lastAgent = false
        var lastTurn = -1
        var latestError = -1
        var latestRetry: (Int, AXNode)?
        var skip: (Int, AXNode)?
        var submit: (Int, AXNode)?
        var latestPermission = -1
        var heading = -1
        var composerIndex = -1
        var response: [String] = []
        var gathering = false
        var scanned = 0
        var remaining = Array(document.children.reversed())
        while let node = remaining.popLast(), scanned < 4500 {
            let index = scanned
            scanned += 1
            let role = node.role
            if role == "AXWebArea" { continue }
            let leaves = ["AXButton", "AXLink", "AXStaticText", "AXHeading", "AXTextField", "AXTextArea", "AXComboBox"]
            if leaves.contains(role) {
                let name = node.name
                if role == "AXLink", heading < 0, let target = ConversationPolicy.id(in: node.url),
                   !name.isEmpty, links[target] == nil {
                    links[target] = DesktopLink(id: target, title: name, control: node)
                }
                if role == "AXButton", name.hasPrefix("Conversation: ") {
                    title = String(name.dropFirst("Conversation: ".count))
                    heading = index
                }
                if heading >= 0 {
                    if composer == nil {
                        if name == "Agent said" || name == "You said" {
                            if lastAgent, !response.isEmpty { agentMessages.append(response.joined(separator: "\n")) }
                            lastTurn = index
                            lastAgent = name == "Agent said"
                            gathering = lastAgent
                            response = []
                        } else if role == "AXButton" {
                            if name == "Copy" { gathering = false }
                            if name.hasPrefix("Error ") || name.hasPrefix("Error:") {
                                latestError = index
                                error = QuotaPolicy.isQuotaError(name) ? name : nil
                                errorKey = error
                            }
                            if ["Retry", "Resume", "Retry response", "Resume task"].contains(name), node.enabled {
                                latestRetry = (index, node)
                            }
                            if name == "Skip" { skip = (index, node) }
                            if name == "Submit" { submit = (index, node) }
                            if ["Allow once", "Always allow", "Proceed", "Approve", "Allow for this conversation", "Deny"]
                                .contains(name) { latestPermission = index }
                        } else if role == "AXStaticText" {
                            if name.localizedCaseInsensitiveContains("baseline quota will refresh") { baseline = name }
                            if latestError >= 0, index - latestError < 15, error != nil,
                               name.range(of: #"^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}(?:-\d+)?$"#,
                                          options: [.regularExpression, .caseInsensitive]) != nil { errorKey = name }
                            if gathering { response.append(node.value.isEmpty ? name : node.value) }
                        }
                        if ["AXTextArea", "AXTextField", "AXComboBox"].contains(role),
                           [node.title, node.description].contains("Message input") {
                            composer = node
                            composerIndex = index
                            draft = readDraft(node)
                        }
                    } else if role == "AXButton" {
                        if name.hasPrefix("Select model, current: ") {
                            model = String(name.dropFirst("Select model, current: ".count))
                        }
                        if ["Stop", "Stop generating", "Stop agent", "Cancel generation"].contains(name) { busy = true }
                        if ["Send message", "Send"].contains(name), node.enabled { send = node }
                        if ["Start Voice mode", "Artifact Viewer", "New tab"].contains(name) { break }
                    }
                }
            }
            remaining.append(contentsOf: node.children.reversed())
        }
        if lastAgent, !response.isEmpty { agentMessages.append(response.joined(separator: "\n")) }
        permission = latestPermission > max(heading, lastTurn)
        if let skip, let submit, skip.0 > max(heading, lastTurn), submit.0 > skip.0, composerIndex > submit.0 {
            questionCard = true
            if !permission { question = findQuestion(skip: skip.1, submit: submit.1) }
        }
        if !lastAgent || latestError <= lastTurn || composer == nil {
            error = nil
            errorKey = nil
        } else if let latestRetry, latestRetry.0 > latestError {
            retry = latestRetry.1
        }
        if !questionCard, !permission, !busy, lastAgent, errorKey == nil {
            let message = response.joined(separator: "\n")
            latestAgentText = message
            if ConversationPolicy.isQuestion(message) { remoteQuestionKey = "question:" + ConversationPolicy.key(message) }
            if ConversationPolicy.isDirectedQuestion(message) { textQuestionKey = ConversationPolicy.key(message) }
        }
    }

    private func readDraft(_ node: AXNode) -> String? {
        if let value = node.attribute("AXValue") as? String {
            if value == "Ask anything, @ to mention, / for actions",
               node.string("AXPlaceholderValue") == value { return "" }
            return value.trimmingCharacters(in: CharacterSet.whitespacesAndNewlines.union(
                CharacterSet(charactersIn: "\u{200b}\u{feff}")))
        }
        if node.string("AXPlaceholderValue") == "Ask anything, @ to mention, / for actions" { return "" }
        return nil
    }

    private func findQuestion(skip: AXNode, submit: AXNode) -> DesktopQuestion? {
        var current = skip
        for _ in 0..<5 {
            guard let parent = current.parent, parent.role != "AXWebArea" else { return nil }
            current = parent
            let items = parent.descendants(limit: 66)
            guard items.count < 66 else { return nil }
            guard items.contains(where: { $0.same(as: submit) }) else { continue }
            let card = items.map(\.name).joined(separator: "\n")
            guard card.localizedCaseInsensitiveContains("Other") else { continue }
            guard !ConversationPolicy.containsSensitiveAction(card) else { return nil }
            let controls = items.filter { ["AXButton", "AXRadioButton", "AXCheckBox"].contains($0.role) }
            let recommended = controls.filter { node in
                ConversationPolicy.isRecommendedLabel(node.name) ||
                    node.descendants(limit: 12).contains { ConversationPolicy.isRecommendedLabel($0.name) }
            }
            let option = recommended.count == 1 ? recommended.first : nil
            let anotherPicked = controls.contains { node in option.map { !node.same(as: $0) && node.selected } ?? false }
            let otherTyped = items.contains { ["AXTextField", "AXTextArea"].contains($0.role) &&
                !$0.value.isEmpty && $0.value != $0.string("AXPlaceholderValue") }
            let other = items.first { ["AXTextField", "AXTextArea"].contains($0.role) &&
                $0.name.localizedCaseInsensitiveContains("Other") }
            return DesktopQuestion(key: "question:" + ConversationPolicy.key((id ?? "") + "\n" + card),
                                   text: card, option: anotherPicked || otherTyped ? nil : option,
                                   other: otherTyped ? nil : other, submit: submit)
        }
        return nil
    }
}

enum DesktopBridge {
    static var trusted: Bool { AXIsProcessTrusted() }

    static func requestAccess() {
        let key = kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String
        _ = AXIsProcessTrustedWithOptions([key: true] as CFDictionary)
    }

    static func readAll() -> [DesktopConversation] {
        guard trusted else { return [] }
        return NSWorkspace.shared.runningApplications.filter {
            $0.localizedName == "Antigravity" && $0.bundleURL?.lastPathComponent == "Antigravity.app"
        }.flatMap { app -> [DesktopConversation] in
            let element = AXUIElementCreateApplication(app.processIdentifier)
            AXUIElementSetMessagingTimeout(element, 1.5)
            let application = AXNode(element: element)
            let windows = application.attribute("AXWindows") as? [AXUIElement] ?? []
            return windows.compactMap { read(app: app, window: AXNode(element: $0)) }
        }
    }

    static func read(app: NSRunningApplication, window: AXNode) -> DesktopConversation? {
        var remaining = Array(window.children.reversed())
        var scanned = 0
        while let node = remaining.popLast(), scanned < 220 {
            scanned += 1
            if node.role == "AXWebArea" {
                // Embedded previews may also run on localhost. Use Antigravity's origin and document title.
                let fromLocalApp = URL(string: node.url).map {
                    ["127.0.0.1", "localhost"].contains($0.host ?? "") && $0.scheme == "https"
                } ?? false
                if fromLocalApp, node.name == "Antigravity" || node.name.hasSuffix(" - Antigravity") ||
                    ConversationPolicy.id(in: node.url) != nil {
                    return DesktopConversation(app: app, window: window, document: node)
                }
                continue
            }
            remaining.append(contentsOf: node.children.reversed())
        }
        return nil
    }

    static var idle: Bool {
        let activity: [CGEventType] = [.keyDown, .mouseMoved, .leftMouseDown, .rightMouseDown, .scrollWheel]
        return activity.allSatisfy {
            CGEventSource.secondsSinceLastEventType(.combinedSessionState, eventType: $0) >= 45
        }
    }

    static func enter(_ message: String, in view: DesktopConversation) -> Bool {
        guard let composer = view.composer, composer.enabled, view.draft == "" else { return false }
        if composer.set("AXValue", message as CFString) {
            if let fresh = read(app: view.app, window: view.window), fresh.id == view.id, fresh.draft == message {
                return true
            }
            guard let fresh = read(app: view.app, window: view.window), fresh.id == view.id, fresh.draft == "" else {
                return false
            }
        }
        if !view.app.isActive {
            guard idle else { return false }
            view.app.activate(options: [])
        }
        guard view.app.isActive, composer.set("AXFocused", kCFBooleanTrue) else { return false }
        let application = AXNode(element: AXUIElementCreateApplication(view.app.processIdentifier))
        guard let focused = application.attribute("AXFocusedUIElement"),
              CFEqual(focused, composer.element), view.app.isActive else { return false }
        let units = Array(message.utf16)
        for start in stride(from: 0, to: units.count, by: 12) {
            guard view.app.isActive, let event = CGEvent(keyboardEventSource: nil, virtualKey: 0, keyDown: true)
            else { return false }
            let part = Array(units[start..<min(start + 12, units.count)])
            part.withUnsafeBufferPointer {
                event.keyboardSetUnicodeString(stringLength: $0.count, unicodeString: $0.baseAddress!)
            }
            event.postToPid(view.app.processIdentifier)
        }
        return true
    }
}
