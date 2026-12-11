import AppKit
import SwiftUI

@main
struct AntigravityResumeApp: App {
    @StateObject private var model = DashboardModel()

    var body: some Scene {
        WindowGroup("Antigravity Resume") { Dashboard(model: model) }
            .defaultSize(width: 825, height: 565)
        MenuBarExtra("Antigravity Resume", systemImage: "timer") {
            Text(model.status)
            Button(model.paused ? "Resume monitoring" : "Pause monitoring") { model.pause(!model.paused) }
            Button("Quit") { NSApplication.shared.terminate(nil) }
        }
    }
}

final class DashboardModel: ObservableObject {
    @Published var rows: [ChatRow] = []
    @Published var paused = false
    @Published var trusted = DesktopBridge.trusted
    @Published var status = "Discovering chats…"
    @Published var quotaReset: Date?
    @Published var remoteUnavailable = false
    private let monitor = Monitor()
    private var running = false
    private var refreshAgain = false
    private var timer: Timer?

    init() {
        timer = Timer.scheduledTimer(withTimeInterval: 5, repeats: true) { [weak self] _ in self?.refresh() }
        refresh()
    }

    deinit { timer?.invalidate() }

    func pause(_ value: Bool) {
        paused = value
        monitor.setPaused(value)
        refresh()
    }

    func watch(_ row: ChatRow, _ value: Bool) {
        monitor.watch(row, value: value)
        refresh()
    }

    func answer(_ row: ChatRow, _ value: Bool) {
        monitor.answer(row, value: value)
        refresh()
    }

    func refresh() {
        guard !running else { refreshAgain = true; return }
        refreshAgain = false
        running = true
        monitor.poll { [weak self] snapshot in
            guard let self else { return }
            running = false
            if refreshAgain { refresh(); return }
            rows = snapshot.rows
            trusted = snapshot.trusted
            paused = snapshot.paused
            quotaReset = snapshot.quotaReset
            status = snapshot.error ?? (paused ? "Monitoring paused" : snapshot.connected
                ? "\(rows.filter(\.watched).count) watched · \(rows.count) available"
                : "Open Antigravity to discover conversations")
        }
    }

    func openRemote() {
        let file = RemoteBridge.folder.appendingPathComponent("dashboard.url")
        guard let address = try? String(contentsOf: file, encoding: .utf8).trimmingCharacters(in: .whitespacesAndNewlines),
              let url = URL(string: address), url.scheme == "http", url.host == "127.0.0.1", url.path == "/" else {
            remoteUnavailable = true
            return
        }
        NSWorkspace.shared.open(url)
    }
}

struct Dashboard: View {
    @ObservedObject var model: DashboardModel
    @State private var term = ""
    @State private var selection: String?
    private let ink = Color(red: 0.91, green: 0.95, blue: 0.99)
    private let secondary = Color(red: 0.62, green: 0.70, blue: 0.79)
    private let accent = Color(red: 0.41, green: 0.87, blue: 0.76)
    private let background = Color(red: 0.05, green: 0.09, blue: 0.14)
    private var visible: [ChatRow] {
        term.isEmpty ? model.rows : model.rows.filter { $0.title.localizedCaseInsensitiveContains(term) }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            VStack(alignment: .leading, spacing: 4) {
                Text("Antigravity Resume").font(.system(size: 32, weight: .semibold))
                Text(model.trusted ? model.status : "Grant Accessibility access to discover Antigravity conversations")
                    .foregroundStyle(accent)
            }
            HStack {
                Label("Shared quota reset", systemImage: "timer")
                Spacer()
                if let reset = model.quotaReset {
                    TimelineView(.periodic(from: .now, by: 1)) { context in
                        Text(countdown(reset, at: context.date)).monospacedDigit()
                    }
                } else { Text("—") }
            }.padding(12).background(accent.opacity(0.10), in: RoundedRectangle(cornerRadius: 9))
            HStack {
                TextField("Search chats", text: $term)
                Spacer(minLength: 10)
                if !model.trusted {
                    Button("Grant Accessibility access") { DesktopBridge.requestAccess() }.tint(accent)
                }
                Button("Refresh", action: model.refresh)
            }
            Table(visible, selection: $selection) {
                TableColumn("Watch") { row in
                    Toggle("Watch \(row.title)", isOn: Binding(get: { row.watched }, set: { model.watch(row, $0) }))
                        .toggleStyle(.checkbox).labelsHidden()
                }.width(55)
                TableColumn("Conversation") { row in Text(row.title).lineLimit(1) }.width(min: 155, ideal: 280)
                TableColumn("Auto-answer") { row in
                    Toggle("Auto-answer for \(row.title)", isOn: Binding(get: { row.autoAnswer }, set: { model.answer(row, $0) }))
                        .toggleStyle(.checkbox).labelsHidden().disabled(!row.watched)
                }.width(95)
                TableColumn("Status") { row in Text(row.status).lineLimit(1).help(row.status) }.width(min: 110, ideal: 160)
            }
            .frame(minHeight: 230)
            HStack {
                if let reset = model.quotaReset {
                    Text("Quota resets at " + reset.formatted(date: .numeric, time: .standard))
                } else {
                    Text("Choose which chats to watch and which can auto-answer.")
                }
                Spacer()
                Button("Remote Control", action: model.openRemote)
                Button(model.paused ? "Resume monitoring" : "Pause monitoring") { model.pause(!model.paused) }
                    .buttonStyle(.borderedProminent).tint(accent).foregroundStyle(background)
            }.foregroundStyle(secondary)
        }
        .padding(23)
        .foregroundStyle(ink)
        .frame(minWidth: 690, minHeight: 420)
        .background(background)
        .preferredColorScheme(.dark)
        .alert("Remote Control is offline", isPresented: $model.remoteUnavailable) {
            Button("OK", role: .cancel) {}
        } message: {
            Text("Start the Remote Control service from the remote folder with npm start, then open its dashboard.")
        }
    }

    private func countdown(_ reset: Date, at date: Date) -> String {
        let seconds = Int(max(0, reset.timeIntervalSince(date).rounded(.up)))
        return String(format: "%02d:%02d:%02d", seconds / 3600, seconds / 60 % 60, seconds % 60)
    }
}
