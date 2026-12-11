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
            Button(model.paused ? "شروع پایش" : "توقف پایش") { model.pause(!model.paused) }
            Button("خروج") { NSApplication.shared.terminate(nil) }
        }
    }
}

final class DashboardModel: ObservableObject {
    @Published var rows: [ChatRow] = []
    @Published var paused = false
    @Published var trusted = DesktopBridge.trusted
    @Published var status = "در حال یافتن چت‌ها"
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
            status = snapshot.error ?? (paused ? "پایش متوقف است" : snapshot.connected
                ? "\(rows.filter(\.watched).count) چت تحت پایش  /  \(rows.count) چت پیدا شد"
                : "برای بارگیری چت‌ها Antigravity را باز کنید")
        }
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
                Text(model.trusted ? model.status : "برای دیدن چت‌ها، دسترسی Accessibility را فعال کنید")
                    .foregroundStyle(accent)
            }
            HStack {
                TextField("جست‌وجوی عنوان چت", text: $term)
                Spacer(minLength: 10)
                if !model.trusted {
                    Button("دسترسی Accessibility") { DesktopBridge.requestAccess() }.tint(accent)
                }
                Button("تازه‌سازی فهرست", action: model.refresh)
            }
            Table(visible, selection: $selection) {
                TableColumn("پایش") { row in
                    Toggle("پایش \(row.title)", isOn: Binding(get: { row.watched }, set: { model.watch(row, $0) }))
                        .toggleStyle(.checkbox).labelsHidden()
                }.width(55)
                TableColumn("عنوان چت") { row in Text(row.title).lineLimit(1) }.width(min: 155, ideal: 280)
                TableColumn("پاسخ خودکار") { row in
                    Toggle("پاسخ خودکار برای \(row.title)", isOn: Binding(get: { row.autoAnswer }, set: { model.answer(row, $0) }))
                        .toggleStyle(.checkbox).labelsHidden().disabled(!row.watched)
                }.width(95)
                TableColumn("تا ریست") { row in
                    if let reset = row.reset {
                        TimelineView(.periodic(from: .now, by: 1)) { context in
                            Text(countdown(reset, at: context.date)).monospacedDigit().foregroundStyle(accent)
                        }
                    } else { Text("—").foregroundStyle(secondary) }
                }.width(68)
                TableColumn("وضعیت") { row in Text(row.status).lineLimit(1).help(row.status) }.width(min: 110, ideal: 160)
            }
            .frame(minHeight: 230)
            HStack {
                if let selection, let reset = model.rows.first(where: { $0.id == selection })?.reset {
                    Text("ریست سهمیه در " + reset.formatted(date: .numeric, time: .standard))
                } else {
                    Text("با تیک «پایش» چت را انتخاب کنید. «پاسخ خودکار» برای هر چت جداگانه است.")
                }
                Spacer()
                Button(model.paused ? "شروع پایش" : "توقف پایش") { model.pause(!model.paused) }
                    .buttonStyle(.borderedProminent).tint(accent).foregroundStyle(background)
            }.foregroundStyle(secondary)
        }
        .padding(23)
        .foregroundStyle(ink)
        .frame(minWidth: 690, minHeight: 420)
        .background(background)
        .preferredColorScheme(.dark)
    }

    private func countdown(_ reset: Date, at date: Date) -> String {
        let seconds = Int(max(0, reset.timeIntervalSince(date).rounded(.up)))
        return String(format: "%02d:%02d:%02d", seconds / 3600, seconds / 60 % 60, seconds % 60)
    }
}
